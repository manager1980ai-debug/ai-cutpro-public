using System.IO;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using AICutPro.Core;
using SkiaSharp;

namespace AICutPro.App;

public partial class MainWindow
{
    private bool _readingScan;

    private async void OpenScanSketchClicked(object? sender, RoutedEventArgs e)
    {
        if (_readingScan) return;
        _readingScan = true;
        try
        {
            var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Выбрать скан или фото эскиза",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Скан или фото (PNG, JPEG)")
                {
                    Patterns = ["*.png", "*.jpg", "*.jpeg"]
                }]
            });
            if (picked.Count == 0) return;
            await using var scan = await picked[0].OpenReadAsync();
            await ReviewScanSketch(scan, picked[0].Name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or InvalidOperationException)
        {
            StatusText.Text = "Не удалось открыть скан: " + ex.Message;
        }
        finally { _readingScan = false; }
    }

    private async System.Threading.Tasks.Task ReviewScanSketch(Stream input, string name)
    {
        const int maxBytes = 20 * 1024 * 1024;
        using var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        while (true)
        {
            var count = await input.ReadAsync(chunk.AsMemory());
            if (count == 0) break;
            if (buffer.Length + count > maxBytes)
                throw new FormatException("Размер файла превышает 20 МБ.");
            buffer.Write(chunk, 0, count);
        }
        buffer.Position = 0;
        SKImageInfo info;
        using (var codec = SKCodec.Create(new SKManagedStream(buffer, false)))
        {
            if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg))
                throw new FormatException("Нужен читаемый файл PNG или JPEG.");
            info = codec.Info;
        }
        if (info.Width < 1 || info.Height < 1 || info.Width > 8000 || info.Height > 8000 ||
            (long)info.Width * info.Height > 25_000_000)
            throw new FormatException("Изображение слишком большое: до 8000 px по стороне и до 25 Мп.");
        // Keep the picture legible even for a tall portrait scan, without decoding it at full size.
        var ratio = Math.Min(1, 2000.0 / Math.Max(info.Width, info.Height));
        buffer.Position = 0;
        using var bitmap = Bitmap.DecodeToWidth(buffer, Math.Max(1, (int)Math.Round(info.Width * ratio)));
        using var normalized = new MemoryStream();
        bitmap.Save(normalized);
        var imageBytes = normalized.ToArray();
        var suggestions = await System.Threading.Tasks.Task.Run(() => SuggestScanContours(imageBytes));
        var bundled = Path.Combine(AppContext.BaseDirectory, "ocr", "tesseract.exe");
        var modelPath = Path.Combine(AppContext.BaseDirectory, "ocr", "tessdata");
        var useBundle = OperatingSystem.IsWindows() && File.Exists(bundled)
            && File.Exists(Path.Combine(modelPath, "eng.traineddata"));
        var reader = useBundle ? bundled : LocalScanNumberReader.FindExecutable();
        var dialog = new ScanReviewWindow(name, bitmap, suggestions,
            region => SuggestScanContours(imageBytes, region),
            reader is null ? null : region => LocalScanNumberReader.ReadAsync(reader, imageBytes, region, useBundle ? modelPath : null));
        var drawing = await dialog.ShowDialog<DxfImportResult?>(this);
        if (drawing is null) return;

        // A separate window gives the scan-derived drawing its own undo history.
        // Never replace an already open DXF or project in the source window.
        var editor = new MainWindow(openCommandLine: false)
        {
            Title = "AI CutPro | Чертёж по скану"
        };
        editor._dxfHistory = new DxfPreviewHistory(drawing);
        editor._dxfPreview = editor._dxfHistory.Current;
        editor.PanelTitle.Text = "2D-чертёж по подтверждённым размерам";
        editor.StatusText.Text = "Чертёж открыт отдельно. Круглое отверстие можно выбрать и перетащить.";
        editor.UpdateSummary();
        editor.Show();
    }
    private static ScanContourSuggestions? SuggestScanContours(byte[] imageBytes, ScanImageRegion? region = null)
    {
        using var pixels = SKBitmap.Decode(imageBytes);
        if (pixels is null) return null;
        var area = region?.ToPixels(pixels.Width, pixels.Height);
        if (region is not null && area is null) return null;
        var (left, top, areaWidth, areaHeight) = area ?? (0, 0, pixels.Width, pixels.Height);
        var ratio = Math.Min(1, 960.0 / Math.Max(areaWidth, areaHeight));
        var width = Math.Max(1, (int)Math.Round(areaWidth * ratio));
        var height = Math.Max(1, (int)Math.Round(areaHeight * ratio));
        var mask = new byte[width * height];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var c = pixels.GetPixel(left + x * areaWidth / width, top + y * areaHeight / height);
            mask[y * width + x] = (byte)(c.Alpha > 128 &&
                (299 * c.Red + 587 * c.Green + 114 * c.Blue) < 150_000 ? 1 : 0);
        }
        return ScanContourDetector.Detect(mask, width, height);
    }

}

internal sealed class ScanReviewWindow : Window
{
    private readonly TextBox _width = Field("ScanPlateWidth", "Ширина детали, мм");
    private readonly TextBox _height = Field("ScanPlateHeight", "Высота детали, мм");
    private readonly CheckBox _confirm = new() { Content = Label("Сверил размеры и все отверстия со сканом") };
    private readonly TextBlock _error = Label("");
    private readonly StackPanel _holes = new() { Spacing = 6 };
    private readonly List<(StackPanel Row, TextBox X, TextBox Y, TextBox D)> _rows = [];

    public ScanReviewWindow(string name, Bitmap bitmap, ScanContourSuggestions? suggestions,
        Func<ScanImageRegion, ScanContourSuggestions?> suggestFromRegion,
        Func<ScanImageRegion, System.Threading.Tasks.Task<ScanNumberCandidate?>>? readNumber)
    {
        Title = "AI CutPro | Размеры со скана";
        Width = 1040;
        Height = 680;
        MinWidth = 680;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var image = new ScanImageSelection(bitmap);
        var photo = new DockPanel { Margin = new Thickness(12) };
        var caption = Label(name);
        DockPanel.SetDock(caption, Dock.Top);
        photo.Children.Add(caption);
        photo.Children.Add(image);

        var fields = new StackPanel { Spacing = 8, Margin = new Thickness(12) };
        fields.Children.Add(Label("Прямоугольная деталь с круглыми отверстиями"));
        fields.Children.Add(Label("Все поля в миллиметрах. Значения можно ввести вручную или сверить предложенное число с оригиналом. X отсчитывается вправо, Y вверх от нижнего левого угла детали."));
        fields.Children.Add(Label("Ширина детали, мм"));
        fields.Children.Add(_width);
        fields.Children.Add(Label("Высота детали, мм"));
        fields.Children.Add(_height);
        fields.Children.Add(Label("Если на листе несколько видов, зажмите мышь и обведите рамкой один вид целиком. Оставьте небольшой отступ вокруг контура детали."));
        ScanContourSuggestions? active = suggestions;
        var hint = Label("");
        AutomationProperties.SetAutomationId(hint, "ScanSelectionStatus");
        var apply = new Button { Content = "Подставить примерные отверстия" };
        AutomationProperties.SetAutomationId(apply, "ScanSuggestHoles");
        apply.Click += (_, _) => { if (active is not null) ApplySuggestions(active); };
        void UpdateHint(string message, ScanContourSuggestions? value)
        {
            active = value;
            hint.Text = message;
            apply.IsVisible = value is not null;
        }
        void ShowResult(string area, ScanContourSuggestions? value) =>
            UpdateHint(value is null
                ? $"{area}: уверенной подсказки нет. Отверстия можно ввести вручную."
                : $"{area}: возможных отверстий {value.Holes.Count}. Подсказка по контуру, не по цифрам.", value);
        ScanImageRegion? currentSelection = null;
        ScanNumberCandidate? number = null;
        var readingNumber = false;
        var numberHint = Label(readNumber is null
            ? "Распознавание недоступно в этой установке. Размеры можно ввести вручную."
            : "Для считывания обведите одно напечатанное число без обозначений. Проверьте, что размер на листе в миллиметрах.");
        AutomationProperties.SetAutomationId(numberHint, "ScanReadNumberStatus");
        var read = new Button { Content = "Прочитать выделенное число", IsEnabled = false };
        AutomationProperties.SetAutomationId(read, "ScanReadNumber");
        var widthFromScan = new Button { Content = "Подставить в ширину", IsVisible = false };
        var heightFromScan = new Button { Content = "Подставить в высоту", IsVisible = false };
        AutomationProperties.SetAutomationId(widthFromScan, "ScanApplyReadWidth");
        AutomationProperties.SetAutomationId(heightFromScan, "ScanApplyReadHeight");
        void ClearNumber()
        {
            number = null;
            widthFromScan.IsVisible = heightFromScan.IsVisible = false;
        }
        void ApplyReadNumber(TextBox field)
        {
            if (number is { } value)
            {
                field.Text = value.Millimetres.ToString("0.###", CultureInfo.CurrentCulture);
                InvalidateReview();
                ClearNumber();
            }
        }
        widthFromScan.Click += (_, _) => ApplyReadNumber(_width);
        heightFromScan.Click += (_, _) => ApplyReadNumber(_height);
        var selectionRevision = 0;
        read.Click += async (_, _) =>
        {
            if (readingNumber || readNumber is null || currentSelection is not { } selected) return;
            var revision = selectionRevision;
            ClearNumber();
            readingNumber = true;
            read.IsEnabled = false;
            numberHint.Text = "Читаю выделенное число…";
            try
            {
                var detected = await System.Threading.Tasks.Task.Run(() => readNumber(selected));
                if (revision != selectionRevision) return;
                number = detected;
                widthFromScan.IsVisible = heightFromScan.IsVisible = detected is not null;
                numberHint.Text = detected is { } value
                    ? $"Предложено: {value.Millimetres:0.###} мм. Проверьте число на изображении."
                    : "Одно надёжно читаемое число не найдено. Уточните рамку или введите размер вручную.";
            }
            finally
            {
                readingNumber = false;
                read.IsEnabled = currentSelection.HasValue;
            }
        };
        image.SelectionChanged += async region =>
        {
            var revision = ++selectionRevision;
            currentSelection = region;
            ClearNumber();
            if (readNumber is not null)
            {
                read.IsEnabled = region.HasValue && !readingNumber;
                numberHint.Text = region.HasValue ? "Для чтения в рамке должно быть только одно число." :
                    "Обведите одно напечатанное число без обозначений.";
            }
            InvalidateReview();
            if (region is not { } selected) { ShowResult("Весь лист", suggestions); return; }
            UpdateHint("Проверяю выбранную область…", null);
            var found = await System.Threading.Tasks.Task.Run(() => suggestFromRegion(selected));
            if (revision == selectionRevision) ShowResult("Выбранная область", found);
        };
        var reset = new Button { Content = "Снять выделение" };
        AutomationProperties.SetAutomationId(reset, "ScanClearSelection");
        reset.Click += (_, _) => image.ClearSelection();
        fields.Children.Add(hint);
        fields.Children.Add(reset);
        fields.Children.Add(apply);
        fields.Children.Add(numberHint);
        if (readNumber is not null)
        {
            fields.Children.Add(read);
            fields.Children.Add(widthFromScan);
            fields.Children.Add(heightFromScan);
        }
        ShowResult("Весь лист", suggestions);
        fields.Children.Add(_holes);
        var add = new Button { Content = "Добавить отверстие" };
        AutomationProperties.SetAutomationId(add, "ScanAddHole");
        add.Click += (_, _) => AddHole();
        fields.Children.Add(add);
        AutomationProperties.SetAutomationId(_confirm, "ScanConfirmValues");
        fields.Children.Add(_confirm);
        _error.Foreground = Brushes.OrangeRed;
        AutomationProperties.SetAutomationId(_error, "ScanValidationMessage");
        fields.Children.Add(_error);
        var build = new Button { Content = "Открыть редактируемый чертёж" };
        AutomationProperties.SetAutomationId(build, "ScanBuildDrawing");
        build.Click += (_, _) => BuildDrawing();
        fields.Children.Add(build);
        var close = new Button { Content = "Отмена" };
        close.Click += (_, _) => Close();
        fields.Children.Add(close);
        var scroll = new ScrollViewer { Content = fields };
        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,350") };
        Grid.SetColumn(scroll, 1);
        layout.Children.Add(photo);
        layout.Children.Add(scroll);
        Content = layout;

        _width.TextChanged += InvalidateReview;
        _height.TextChanged += InvalidateReview;
    }

    private void ApplySuggestions(ScanContourSuggestions suggestions)
    {
        try
        {
            if (_rows.Count > 0)
                throw new FormatException("Сначала уберите существующие строки. Подсказка не заменяет введённые отверстия.");
            var width = Value(_width, "ширина детали");
            var height = Value(_height, "высота детали");
            var proposed = suggestions.Convert(width, height);
            _ = ConfirmedScanPlate.Build(width, height, proposed, true);
            foreach (var item in proposed)
            {
                AddHole();
                var row = _rows[^1];
                row.Row.Children.OfType<TextBlock>().First().Text = "Отверстие: проверьте предложенные размеры";
                row.X.Text = item.Xmm.ToString("0.###", CultureInfo.CurrentCulture);
                row.Y.Text = item.Ymm.ToString("0.###", CultureInfo.CurrentCulture);
                row.D.Text = item.DiameterMm.ToString("0.###", CultureInfo.CurrentCulture);
            }
            _confirm.IsChecked = false;
        }
        catch (FormatException ex) { _error.Text = ex.Message; }
    }

    private void AddHole()
    {
        if (_rows.Count >= ConfirmedScanPlate.MaximumHoles)
        {
            _error.Text = "Можно указать не больше 100 отверстий.";
            return;
        }
        var x = Field("ScanHoleX", "Центр X, мм");
        var y = Field("ScanHoleY", "Центр Y, мм");
        var d = Field("ScanHoleDiameter", "Диаметр, мм");
        var row = new StackPanel { Spacing = 4 };
        row.Children.Add(Label("Отверстие"));
        row.Children.Add(x);
        row.Children.Add(y);
        row.Children.Add(d);
        var remove = new Button { Content = "Убрать это отверстие" };
        remove.Click += (_, _) =>
        {
            _rows.RemoveAll(item => item.Row == row);
            _holes.Children.Remove(row);
            InvalidateReview();
        };
        row.Children.Add(remove);
        _rows.Add((row, x, y, d));
        _holes.Children.Add(row);
        x.TextChanged += InvalidateReview;
        y.TextChanged += InvalidateReview;
        d.TextChanged += InvalidateReview;
        InvalidateReview();
    }

    private void InvalidateReview(object? sender = null, TextChangedEventArgs? e = null)
    {
        _confirm.IsChecked = false;
        _error.Text = "";
    }

    private void BuildDrawing()
    {
        try
        {
            if (_confirm.IsChecked != true)
                throw new FormatException("Сначала сверьте размеры и отверстия со сканом.");
            var width = Value(_width, "ширина детали");
            var height = Value(_height, "высота детали");
            var holes = _rows.Select((r, i) => new ScanHoleDimensions(
                Value(r.X, $"центр X отверстия №{i + 1}"),
                Value(r.Y, $"центр Y отверстия №{i + 1}"),
                Value(r.D, $"диаметр отверстия №{i + 1}"))).ToArray();
            Close(ConfirmedScanPlate.Build(width, height, holes, true));
        }
        catch (FormatException ex) { _error.Text = ex.Message; }
    }

    private static double Value(TextBox box, string label)
    {
        if (!(double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) ||
              double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) ||
            !double.IsFinite(value))
            throw new FormatException("Проверьте поле: " + label + ".");
        return value;
    }

    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private static TextBox Field(string id, string label)
    {
        var box = new TextBox { Watermark = label };
        AutomationProperties.SetAutomationId(box, id);
        AutomationProperties.SetName(box, label);
        return box;
    }
}
