using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation.Peers;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using AICutPro.Core;

namespace AICutPro.App;

/// <summary>One read-only screen snapshot; no controller or CAM integration.</summary>
public sealed class DxfContourScreenWindow : Window
{
    public DxfContourScreenWindow(DxfVirtualContourResult preview, Sheet sheet,
        Func<Sheet, System.Threading.Tasks.Task<DxfVirtualContourResult>>? compareSheet = null,
        Func<System.Threading.Tasks.Task<DxfScreenRecipe>>? createRecipe = null, Func<bool>? stillCurrent = null,
        bool offerLinkToProject = false, bool replacesProjectRecipe = false, bool savedSheet = false)
    {
        Title = "AI CutPro | Экранные контуры DXF";
        Width = 850;
        Height = 620;
        MinWidth = 540;
        MinHeight = 430;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var header = new StackPanel { Spacing = 6 };
        header.Children.Add(new TextBlock
        {
            Text = "Экранный просмотр DXF. Без CAM и команд станку.",
            FontSize = 19, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap
        });
        header.Children.Add(new TextBlock
        {
            Text = $"Лист {sheet.WidthMm:0.###} × {sheet.HeightMm:0.###} мм. " +
                $"Материальные контуры: {preview.Frames.Count(f => f.IsMaterialBoundary)}; " +
                $"вырезы: {preview.Frames.Count(f => !f.IsMaterialBoundary)}. " +
                $"Чистая площадь: {preview.NetAreaMm2:0.###} мм².",
            TextWrapping = TextWrapping.Wrap
        });
        if (preview.SheetMetrics is { } metrics)
            header.Children.Add(new TextBlock
            {
                Text = $"Доля площади деталей на листе: {metrics.PartAreaPercent:0.00} %. " +
                    $"Габарит всей раскладки: {metrics.SpanWidthMm:0.###} × {metrics.SpanHeightMm:0.###} мм. " +
                    "Без учёта реза; остаток не рассчитан.",
                TextWrapping = TextWrapping.Wrap
            });
        header.Children.Add(new TextBlock
        {
            Text = "Голубой: материал. Розовый: вырезы. Кольца показаны отдельно, без линий перехода.",
            TextWrapping = TextWrapping.Wrap
        });
        header.Children.Add(new TextBlock
        {
            Text = "Порядок и скорость появления колец относятся только к экрану, не к резке.",
            TextWrapping = TextWrapping.Wrap
        });
        if (preview.CopyLayout is { } layout)
        {
            var sources = layout.SourceNames;
            var turned = layout.Copies.Count(copy => copy.QuarterTurn);
            header.Children.Add(new TextBlock
            {
                Text = (sources is null
                    ? $"Экранная раскладка. Копий чертежа: {layout.Copies.Count}."
                    : $"Экранная раскладка. Источников: {sources.Count}; размещений: {layout.Copies.Count}.") +
                    $" Поля и зазоры {layout.MarginAndGapMm:0} мм." +
                    (layout.FreeRectanglesFallback ? " Запасная раскладка по свободным прямоугольникам. Номера DXF сохранены."
                        : layout.HeightReordered ? " Ряды подобраны по высоте. Номера DXF сохранены." : "") +
                    (turned == 0 ? (layout.HeightReordered || layout.FreeRectanglesFallback ? " Без поворота; это не технологические параметры."
                        : " Без поворота и оптимизации; это не технологические параметры.")
                        : $" Поворот 90°: {turned}. Только экран, без учёта направления материала."),
                TextWrapping = TextWrapping.Wrap
            });
            if (sources is not null)
                header.Children.Add(new ScrollViewer
                {
                    MaxHeight = 68,
                    Content = new TextBlock
                    {
                        Text = string.Join("  •  ", sources.Select((name, i) => $"№{i + 1}: {name}")),
                        TextWrapping = TextWrapping.Wrap
                    }
                });
        }
        var progress = new TextBlock { TextWrapping = TextWrapping.Wrap };
        header.Children.Add(progress);
        var close = new Button { Content = "Закрыть контуры" };
        close.Click += (_, _) => Close();
        var body = new Grid { Margin = new Thickness(16), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Grid.SetRow(header, 0);
        body.Children.Add(header);
        var drawing = new ContourDrawing(preview, sheet) { Margin = new Thickness(0, 10), ClipToBounds = true };
        Grid.SetRow(drawing, 1);
        body.Children.Add(drawing);
        var zoomRow = new WrapPanel();
        var zoomIn = new Button { Content = "+", Margin = new Thickness(0, 0, 6, 0) };
        var zoomOut = new Button { Content = "−", Margin = new Thickness(0, 0, 6, 0) };
        var zoomReset = new Button { Content = "Вписать лист", Margin = new Thickness(0, 0, 8, 0) };
        Avalonia.Automation.AutomationProperties.SetName(zoomIn, "Увеличить вид");
        Avalonia.Automation.AutomationProperties.SetName(zoomOut, "Уменьшить вид");
        ToolTip.SetTip(zoomIn, "Увеличить вид");
        ToolTip.SetTip(zoomOut, "Уменьшить вид");
        var zoomLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        foreach (var control in new Control[] { zoomIn, zoomOut, zoomReset, zoomLabel }) zoomRow.Children.Add(control);
        void RefreshZoom()
        {
            zoomLabel.Text = $"Масштаб: {drawing.Zoom * 100:0} %. Колесо: масштаб; средняя или правая кнопка: сдвиг.";
            zoomIn.IsEnabled = drawing.Zoom < 8;
            zoomOut.IsEnabled = zoomReset.IsEnabled = drawing.Zoom > 1;
        }
        drawing.ZoomChanged += RefreshZoom;
        zoomIn.Click += (_, _) => drawing.ZoomBy(1.25);
        zoomOut.Click += (_, _) => drawing.ZoomBy(1 / 1.25);
        zoomReset.Click += (_, _) => drawing.FitView();
        header.Children.Add(zoomRow);
        RefreshZoom();
        var playback = new DxfContourScreenPlayback(preview);
        const string inspectPrompt = "Нажмите на материал детали, чтобы посмотреть её параметры.";
        var inspection = new TextBlock { Text = inspectPrompt, TextWrapping = TextWrapping.Wrap };
        var diameterDetails = new Button { Content = "Все диаметры", IsVisible = false };
        var centerDetails = new Button { Content = "Центры отверстий", IsVisible = false };
        var focus = new Button { Content = "Показать только эту копию", IsVisible = preview.CopyLayout is not null,
            IsEnabled = false };
        var pickCopy = new Button { Content = "Выбрать размещение из списка", IsVisible = preview.CopyLayout is not null };
        DxfDisplaySelection? inspectedPart = null;
        string DiameterLabel(DxfDisplayDiameterGroup group) =>
            $"Ø{group.DiameterMm:R} × {group.Count}";
        if (preview.CopyLayout is { } copyLayout)
        {
            header.Children.Add(inspection);
            pickCopy.Click += async (_, _) =>
            {
                if (!pickCopy.IsEnabled) return;
                var copy = await PickCopyAsync(copyLayout, inspectedPart?.Copy.Number);
                if (copy is { } number) drawing.SelectCopy(number);
            };
            diameterDetails.Click += async (_, _) =>
            {
                if (inspectedPart is not { } part) return;
                await ShowDiameterDetailsAsync(part, DiameterLabel);
            };
            centerDetails.Click += async (_, _) =>
            {
                if (inspectedPart is { RoundCutouts.Count: > 0 } part)
                    await ShowCutoutCentersAsync(part);
            };
            drawing.PartSelected += selected =>
            {
                inspectedPart = selected;
                focus.IsEnabled = selected is not null;
                diameterDetails.IsVisible = selected is { RoundCutoutGroups.Count: > 0 };
                centerDetails.IsVisible = selected is { RoundCutouts.Count: > 0 };
                if (selected is not { } part)
                {
                    inspection.Text = inspectPrompt;
                    return;
                }
                var copy = part.Copy;
                var source = part.SourceName is { } name ? $" ({name})" : "";
                inspection.Text = $"Размещение №{copy.Number}. Источник №{copy.SourceNumber}{source}. " +
                    $"Габарит {(copy.MaxX - copy.MinX):0.###} × {(copy.MaxY - copy.MinY):0.###} мм. " +
                    $"Контуры: {part.MaterialBoundaries}; вырезы: {part.Cutouts}; " +
                    $"поворот {(copy.QuarterTurn ? 90 : 0)}°. " +
                    (part.RoundCutoutGroups.Count == 0 ? "Точные диаметры не определены."
                        : "Круглые: " + string.Join("; ", part.RoundCutoutGroups.Take(3).Select(DiameterLabel)) +
                            (part.RoundCutoutGroups.Count > 3 ? "; …" : ".")) +
                    (part.OtherCutouts > 0 ? $" Прочие вырезы: {part.OtherCutouts}." : "");
            };
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(850) };
        var play = new Button { Content = "Воспроизвести контуры" };
        var pause = new Button { Content = "Пауза экрана" };
        var reset = new Button { Content = "Сначала" };
        var step = new Button { Content = "Следующее кольцо" };
        var all = new Button { Content = "Показать все" };

        void Refresh()
        {
            drawing.ShowRings(playback.VisibleCount);
            pickCopy.IsEnabled = playback.IsComplete && drawing.FocusedCopy is null;
            focus.Content = drawing.FocusedCopy is null ? "Показать только эту копию" : "Вернуть всю раскладку";
            progress.Text = drawing.FocusedCopy is { } copy && inspectedPart is { } part
                ? $"Только размещение №{copy}: {part.MaterialBoundaries + part.Cutouts} из {playback.Total} колец на листе."
                : $"На экране: {playback.VisibleCount} из {playback.Total} колец. " +
                    (playback.IsPlaying ? "Воспроизведение экрана." : "Экран остановлен.");
            play.IsEnabled = playback.Total > 0 && !playback.IsPlaying;
            pause.IsEnabled = playback.IsPlaying;
            step.IsEnabled = playback.VisibleCount < playback.Total;
            if (playback.IsPlaying)
            {
                if (!timer.IsEnabled) timer.Start();
            }
            else timer.Stop();
        }

        timer.Tick += (_, _) => { playback.AdvancePlayingFrame(); Refresh(); };
        play.Click += (_, _) => { playback.Play(); Refresh(); };
        pause.Click += (_, _) => { playback.Pause(); Refresh(); };
        reset.Click += (_, _) => { playback.Reset(); Refresh(); };
        step.Click += (_, _) => { playback.Step(); Refresh(); };
        all.Click += (_, _) => { drawing.ClearFocus(); playback.ShowAll(); Refresh(); };
        focus.Click += (_, _) => { drawing.ToggleFocus(); Refresh(); };
        Closed += (_, _) => { playback.Pause(); timer.Stop(); };
        var commands = new WrapPanel();
        foreach (var button in new[] { play, pause, reset, step, all, close, diameterDetails, centerDetails, focus, pickCopy })
        {
            button.Margin = new Thickness(0, 0, 8, 6);
            commands.Children.Add(button);
        }
        if (preview.SheetMetrics is not null)
        {
            var export = new Button { Content = "Сохранить отчёт раскладки", Margin = close.Margin };
            var exportStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
            header.Children.Add(exportStatus);
            export.Click += async (_, _) =>
            {
                if (!export.IsEnabled) return;
                export.IsEnabled = false;
                exportStatus.IsVisible = false;
                try
                {
                    var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                    {
                        Title = "Сохранить отчёт экранной раскладки",
                        SuggestedFileName = "AICutPro-screen-layout.txt",
                        DefaultExtension = "txt",
                        FileTypeChoices = [new FilePickerFileType("Текст UTF-8") { Patterns = ["*.txt"] }]
                    });
                    if (target is null)
                    {
                        exportStatus.Text = "Сохранение отчёта отменено.";
                        return;
                    }
                    var path = target.TryGetLocalPath() ??
                        throw new System.IO.IOException("Выберите локальный файл .txt.");
                    await DxfDiagnosticReport.SaveNewTextFileAsync(path, DxfScreenLayoutReport.Describe(preview, sheet));
                    exportStatus.Text = "Отчёт раскладки сохранён: " + System.IO.Path.GetFileName(path);
                }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException
                    or ArgumentException or NotSupportedException)
                {
                    exportStatus.Text = "Отчёт не сохранён. Выберите новое имя .txt. " + ex.Message;
                }
                finally
                {
                    exportStatus.IsVisible = true;
                    export.IsEnabled = true;
                }
            };
            commands.Children.Add(export);
            var snapshot = new Button { Content = "Сохранить снимок PNG", Margin = close.Margin };
            snapshot.Click += async (_, _) =>
            {
                if (!snapshot.IsEnabled) return;
                snapshot.IsEnabled = false;
                exportStatus.IsVisible = false;
                try
                {
                    var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                    {
                        Title = "Сохранить снимок экранной раскладки",
                        SuggestedFileName = "AICutPro-screen-layout.png",
                        DefaultExtension = "png",
                        FileTypeChoices = [new FilePickerFileType("Изображение PNG") { Patterns = ["*.png"] }]
                    });
                    if (target is null)
                    {
                        exportStatus.Text = "Сохранение снимка отменено.";
                        return;
                    }
                    var path = target.TryGetLocalPath() ??
                        throw new System.IO.IOException("Выберите локальный файл .png.");
                    await System.Threading.Tasks.Task.Run(() => DxfScreenLayoutPng.SaveNew(path, preview, sheet));
                    exportStatus.Text = "Снимок раскладки сохранён: " + System.IO.Path.GetFileName(path);
                }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException
                    or ArgumentException or NotSupportedException)
                {
                    exportStatus.Text = "Снимок не сохранён. Выберите новое имя .png. " + ex.Message;
                }
                finally
                {
                    exportStatus.IsVisible = true;
                    snapshot.IsEnabled = true;
                }
            };
            commands.Children.Add(snapshot);
        }
        if (createRecipe is not null)
        {
            var save = new Button { Content = "Сохранить настройки раскладки", Margin = close.Margin };
            var saveStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
            header.Children.Add(saveStatus);
            save.Click += async (_, _) =>
            {
                if (!save.IsEnabled) return;
                save.IsEnabled = false;
                saveStatus.IsVisible = false;
                void EnsureCurrent()
                {
                    if (!IsVisible || stillCurrent?.Invoke() == false)
                        throw new InvalidOperationException("Экранная раскладка уже не актуальна.");
                }
                try
                {
                    var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                    {
                        Title = "Сохранить настройки экранной раскладки",
                        SuggestedFileName = "AICutPro-screen-layout.json",
                        DefaultExtension = "json",
                        FileTypeChoices = [new FilePickerFileType("Настройки только для экрана (JSON)")
                            { Patterns = ["*.json"] }]
                    });
                    if (target is null)
                    {
                        saveStatus.Text = "Сохранение настроек раскладки отменено.";
                        return;
                    }
                    EnsureCurrent();
                    var path = target.TryGetLocalPath() ??
                        throw new System.IO.IOException("Выберите отдельный локальный файл .json.");
                    var recipe = await createRecipe();
                    EnsureCurrent();
                    await DxfScreenRecipeCodec.SaveNewAsync(path, recipe, EnsureCurrent);
                    saveStatus.Text = "Настройки экранной раскладки сохранены: " + System.IO.Path.GetFileName(path);
                }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException
                    or FormatException or ArgumentException or NotSupportedException or InvalidOperationException)
                {
                    saveStatus.Text = "Настройки раскладки не сохранены. " + ex.Message;
                }
                finally
                {
                    saveStatus.IsVisible = true;
                    save.IsEnabled = true;
                }
            };
            commands.Children.Add(save);
            if (offerLinkToProject)
            {
                var link = new Button
                {
                    Content = replacesProjectRecipe ? "Заменить раскладку проекта" : "Связать с проектом",
                    Margin = close.Margin
                };
                link.Click += async (_, _) =>
                {
                    if (!link.IsEnabled || !save.IsEnabled) return;
                    link.IsEnabled = save.IsEnabled = false;
                    saveStatus.IsVisible = false;
                    try
                    {
                        var recipe = await createRecipe();
                        if (!IsVisible || stillCurrent?.Invoke() == false) return;
                        _ = DxfScreenRecipeCodec.Serialize(recipe);
                        Close(recipe);
                    }
                    catch (Exception ex) when (ex is System.IO.IOException or FormatException or ArgumentException
                        or InvalidOperationException or NotSupportedException)
                    {
                        saveStatus.Text = "Раскладка не связана с проектом. " + ex.Message;
                        saveStatus.IsVisible = true;
                    }
                    finally { link.IsEnabled = save.IsEnabled = true; }
                };
                commands.Children.Add(link);
            }
        }
        if (compareSheet is not null)
        {
            var compare = new Button { Content = "Сравнить размеры листа", Margin = close.Margin };
            compare.Click += async (_, _) => await CompareSheetAsync(preview, sheet, compareSheet, savedSheet);
            commands.Children.Add(compare);
        }
        Grid.SetRow(commands, 2);
        body.Children.Add(commands);
        Refresh();
        Content = body;
    }

    private async System.Threading.Tasks.Task CompareSheetAsync(DxfVirtualContourResult original, Sheet sheet,
        Func<Sheet, System.Threading.Tasks.Task<DxfVirtualContourResult>> evaluate, bool savedSheet)
    {
        var dialog = new Window
        {
            Title = "AI CutPro | Сравнение листов", Width = 670, Height = 615,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var body = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        var instruction = new TextBlock
        {
            Text = "Сравнение того же набора DXF. Количество копий, допуск и разрешения поворота не меняются. " +
                "Это оценка экранной раскладки, не оптимальный раскрой. Проект не изменяется.",
            TextWrapping = TextWrapping.Wrap
        };
        var current = new TextBlock { Text = DxfScreenLayoutReport.DescribeSheetOption(
            savedSheet ? "Сохранённый" : "Текущий", sheet, original),
            TextWrapping = TextWrapping.Wrap };
        var width = new TextBox { Text = Fmt(sheet.WidthMm), MaxLength = 24 };
        var height = new TextBox { Text = Fmt(sheet.HeightMm), MaxLength = 24 };
        string Fmt(double value) => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        Avalonia.Automation.AutomationProperties.SetAutomationId(width, "DxfCompareSheetWidth");
        Avalonia.Automation.AutomationProperties.SetAutomationId(height, "DxfCompareSheetHeight");
        Avalonia.Automation.AutomationProperties.SetName(width, "Ширина другого листа, мм");
        Avalonia.Automation.AutomationProperties.SetName(height, "Высота другого листа, мм");

        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var alternatives = new DxfScreenSheetComparison(sheet, original);
        var historyTitle = new TextBlock { FontWeight = FontWeight.SemiBold };
        var smallest = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var history = new StackPanel { Spacing = 6 };
        var reset = new Button { Content = "Очистить варианты", IsEnabled = false };
        void RefreshAlternatives()
        {
            historyTitle.Text = $"Проверенные варианты: {alternatives.Count} из {DxfScreenSheetComparison.MaxAlternatives}.";
            history.Children.Clear();
            foreach (var description in alternatives.Descriptions)
                history.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap });
            var best = alternatives.SmallestComplete();
            smallest.Text = best is null ? "Нет листа, на котором поместился весь набор."
                : $"Наименьший по площади из проверенных листов: {Fmt(best.WidthMm)} × {Fmt(best.HeightMm)} мм"
                    + (best == sheet ? " (исходный)." : ".");
            reset.IsEnabled = alternatives.Count > 0;
        }
        reset.Click += (_, _) =>
        {
            alternatives.Clear();
            summary.Text = "";
            RefreshAlternatives();
        };
        RefreshAlternatives();
        var check = new Button { Content = "Проверить другой лист" };
        var close = new Button { Content = "Закрыть сравнение" };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(check);
        buttons.Children.Add(close);
        buttons.Children.Add(reset);
        bool dismissed = false;
        dialog.Closed += (_, _) => dismissed = true;
        close.Click += (_, _) => dialog.Close();

        static bool Dimension(string? text, out double value)
        {
            const System.Globalization.NumberStyles style = System.Globalization.NumberStyles.Float;
            return (double.TryParse(text, style, System.Globalization.CultureInfo.CurrentCulture, out value)
                 || double.TryParse(text, style, System.Globalization.CultureInfo.InvariantCulture, out value))
                && double.IsFinite(value) && value is > 0 and <= 100_000;
        }
        check.Click += async (_, _) =>
        {
            if (!check.IsEnabled) return;
            if (!Dimension(width.Text, out var w) || !Dimension(height.Text, out var h))
            {
                summary.Text = "Введите два положительных размера в миллиметрах, не больше 100000.";
                return;
            }
            var alternative = new Sheet(w, h);
            if (!alternatives.CanCheck(alternative))
            {
                summary.Text = "Проверено восемь других размеров. Очистите список, чтобы проверить новые.";
                return;
            }
            check.IsEnabled = width.IsEnabled = height.IsEnabled = reset.IsEnabled = false;
            summary.Text = "Проверяю другой размер листа.";
            try
            {
                var result = alternative == sheet ? original : await evaluate(alternative);
                if (!dismissed)
                {
                    alternatives.Record(alternative, result);
                    RefreshAlternatives();
                    summary.Text = alternative == sheet
                        ? "Это исходный размер; он уже показан выше."
                        : "Результат добавлен в список проверенных вариантов.";
                }
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException)
            {
                if (!dismissed) summary.Text = "Не удалось сравнить листы: " + ex.Message;
            }
            finally
            {
                if (!dismissed)
                {
                    check.IsEnabled = width.IsEnabled = height.IsEnabled = true;
                    reset.IsEnabled = alternatives.Count > 0;
                }
            }
        };
        width.TextChanged += (_, _) => summary.Text = "";
        height.TextChanged += (_, _) => summary.Text = "";
        body.Children.Add(instruction);
        body.Children.Add(current);
        body.Children.Add(new TextBlock { Text = "Ширина другого листа, мм" });
        body.Children.Add(width);
        body.Children.Add(new TextBlock { Text = "Высота другого листа, мм" });
        body.Children.Add(height);
        body.Children.Add(summary);
        body.Children.Add(buttons);
        body.Children.Add(historyTitle);
        body.Children.Add(smallest);
        body.Children.Add(history);
        dialog.Content = new ScrollViewer { Content = body };
        await dialog.ShowDialog(this);
    }

    private async System.Threading.Tasks.Task<int?> PickCopyAsync(DxfDisplayCopyLayout layout, int? current)
    {
        var dialog = new Window
        {
            Title = "AI CutPro | Размещения на экранном листе", Width = 480, Height = 365,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var body = new Grid { Margin = new Thickness(14), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        var hint = new TextBlock { Text = "Выберите копию по номеру и исходному файлу.", TextWrapping = TextWrapping.Wrap };
        var copies = layout.Copies.OrderBy(copy => copy.Number).ToArray();
        var rows = copies.Select(copy =>
        {
            var name = layout.SourceNames is { } names && copy.SourceNumber > 0 && copy.SourceNumber <= names.Count
                ? names[copy.SourceNumber - 1] : null;
            return $"Размещение №{copy.Number} · источник №{copy.SourceNumber}" +
                (name is null ? "" : $" · {name}");
        }).ToArray();
        var list = new ListBox { ItemsSource = rows, SelectedIndex = current is null ? 0 :
            Array.FindIndex(copies, copy => copy.Number == current.Value), Margin = new Thickness(0, 8) };
        Avalonia.Automation.AutomationProperties.SetAutomationId(list, "DxfPlacementList");
        Avalonia.Automation.AutomationProperties.SetName(list, "Размещения на экранном листе");
        var selectedLabel = new TextBlock { Margin = new Thickness(0, 0, 0, 8) };
        var choose = new Button { Content = "Выбрать копию" };
        var cancel = new Button { Content = "Отмена" };
        var footer = new StackPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        footer.Children.Add(selectedLabel);
        footer.Children.Add(buttons);
        buttons.Children.Add(choose);
        buttons.Children.Add(cancel);

        void RefreshChoice()
        {
            var index = list.SelectedIndex;
            choose.IsEnabled = index >= 0 && index < copies.Length;
            selectedLabel.Text = choose.IsEnabled ? $"Выбрано размещение №{copies[index].Number}." : "Копия не выбрана.";
        }
        void Confirm()
        {
            var index = list.SelectedIndex;
            if (index >= 0 && index < copies.Length) dialog.Close(copies[index].Number);
        }
        list.SelectionChanged += (_, _) => RefreshChoice();
        choose.Click += (_, _) => Confirm();
        cancel.Click += (_, _) => dialog.Close(0);
        // Keep navigation explicit even when the native window gives initial
        // focus to a dialog button instead of a generated ListBox item.
        dialog.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                dialog.Close(0);
                return;
            }
            if (copies.Length == 0) return;
            var index = e.Key switch
            {
                Key.Home => 0,
                Key.End => copies.Length - 1,
                Key.Down => Math.Min(list.SelectedIndex + 1, copies.Length - 1),
                Key.Up => Math.Max(list.SelectedIndex - 1, 0),
                _ => -1
            };
            if (index < 0) return;
            e.Handled = true;
            list.SelectedIndex = index;
            list.ScrollIntoView(index);
        }, RoutingStrategies.Tunnel);
        dialog.Opened += (_, _) => Dispatcher.UIThread.Post(() => list.Focus(), DispatcherPriority.Input);
        Grid.SetRow(list, 1);
        Grid.SetRow(footer, 2);
        foreach (var control in new Control[] { hint, list, footer }) body.Children.Add(control);
        dialog.Content = body;
        RefreshChoice();
        var selected = await dialog.ShowDialog<int>(this);
        return selected > 0 ? selected : null;
    }

    private async System.Threading.Tasks.Task ShowDiameterDetailsAsync(
        DxfDisplaySelection part, Func<DxfDisplayDiameterGroup, string> label)
    {
        var dialog = new Window
        {
            Title = "AI CutPro | Диаметры круглых вырезов", Width = 430, Height = 355,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var body = new Grid { Margin = new Thickness(14), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        var description = new TextBlock
        {
            Text = $"Размещение №{part.Copy.Number}. Диаметры из геометрии DXF, мм. " +
                $"Прочие вырезы: {part.OtherCutouts}.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8)
        };
        var list = new ListBox { ItemsSource = part.RoundCutoutGroups.Select(label).ToArray() };
        Grid.SetRow(list, 1);
        var close = new Button { Content = "Закрыть диаметры", Margin = new Thickness(0, 8, 0, 0) };
        close.Click += (_, _) => dialog.Close();
        Grid.SetRow(close, 2);
        foreach (var control in new Control[] { description, list, close }) body.Children.Add(control);
        dialog.Content = body;
        await dialog.ShowDialog(this);
    }

    private async System.Threading.Tasks.Task ShowCutoutCentersAsync(DxfDisplaySelection part)
    {
        var dialog = new Window
        {
            Title = "AI CutPro | Центры круглых отверстий", Width = 560, Height = 455,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var body = new StackPanel { Margin = new Thickness(14), Spacing = 10 };
        body.Children.Add(new TextBlock
        {
            Text = $"Размещение №{part.Copy.Number}. Координаты в мм от левого нижнего угла экранного листа: " +
                "X вправо, Y вверх. Не координаты станка. Показаны только аналитически круглые отверстия.",
            TextWrapping = TextWrapping.Wrap
        });
        var labels = part.RoundCutouts.Select(h => $"Контур №{h.RingNumber} · Ø{h.DiameterMm:R} мм").ToArray();
        ComboBox Pick(string automationId, int selected)
        {
            var choice = new ComboBox
            {
                ItemsSource = labels, SelectedIndex = selected,
                HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 220
            };
            Avalonia.Automation.AutomationProperties.SetAutomationId(choice, automationId);
            return choice;
        }

        body.Children.Add(new TextBlock { Text = "Первое отверстие" });
        var first = Pick("DxfCenterFirst", 0);
        body.Children.Add(first);
        var firstCenter = new TextBlock { TextWrapping = TextWrapping.Wrap };
        body.Children.Add(firstCenter);
        var secondCenter = new TextBlock { TextWrapping = TextWrapping.Wrap };
        ComboBox? second = null;
        if (labels.Length >= 2)
        {
            body.Children.Add(new TextBlock { Text = "Второе отверстие" });
            second = Pick("DxfCenterSecond", 1);
            body.Children.Add(second);
            body.Children.Add(secondCenter);
        }
        var distance = new TextBlock { TextWrapping = TextWrapping.Wrap };
        body.Children.Add(distance);
        string Coordinates(DxfDisplayRoundCutout h)
        {
            var gap = h.GapToEnclosingOutlineMm;
            var text = gap is null ? "не определено"
                : gap.Value < 0.001 ? $"меньше {0.001:0.###} мм" : $"{gap.Value:0.###} мм";
            return $"X {h.SheetCenter.X:0.###}; Y {h.SheetCenter.Y:0.###} мм. " +
                $"От края отверстия до окружающего контура детали: {text}.";
        }
        void UpdateReadout()
        {
            var firstIndex = first.SelectedIndex;
            firstCenter.Text = firstIndex < 0 ? "" : "Первый центр: " + Coordinates(part.RoundCutouts[firstIndex]);
            if (second is null)
            {
                distance.Text = "В этой детали только одно аналитически круглое отверстие.";
                return;
            }
            var otherIndex = second.SelectedIndex;
            secondCenter.Text = otherIndex < 0 ? "" : "Второй центр: " + Coordinates(part.RoundCutouts[otherIndex]);
            var value = firstIndex < 0 || otherIndex < 0 ? null
                : part.CenterDistanceMm(part.RoundCutouts[firstIndex].RingNumber, part.RoundCutouts[otherIndex].RingNumber);
            distance.Text = value is { } mm ? $"Между центрами: {mm:0.###} мм."
                : "Выберите два разных отверстия.";
        }
        var save = new Button { Content = "Сохранить измерения отверстий" };
        var saveStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
        bool saving = false;
        int? Ring(ComboBox selector) => selector.SelectedIndex >= 0
            ? part.RoundCutouts[selector.SelectedIndex].RingNumber : null;
        void EnableSave() => save.IsEnabled = !saving && Ring(first) is { } selected &&
            (second is null || Ring(second) is { } other && selected != other);
        void Changed()
        {
            UpdateReadout();
            EnableSave();
            saveStatus.Text = "";
        }
        first.SelectionChanged += (_, _) => Changed();
        if (second is not null) second.SelectionChanged += (_, _) => Changed();
        Changed();
        save.Click += async (_, _) =>
        {
            if (!save.IsEnabled || Ring(first) is not { } firstRing) return;
            var secondRing = second is null ? null : Ring(second);
            saving = true;
            EnableSave();
            try
            {
                var report = DxfScreenHoleReport.Describe(part, firstRing, secondRing);
                var target = await dialog.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Сохранить измерения круглых отверстий",
                    SuggestedFileName = "AICutPro-hole-inspection.txt",
                    DefaultExtension = "txt",
                    FileTypeChoices = [new FilePickerFileType("Текст UTF-8") { Patterns = ["*.txt"] }]
                });
                if (target is null)
                {
                    saveStatus.Text = "Сохранение измерений отменено.";
                    return;
                }
                var path = target.TryGetLocalPath() ?? throw new System.IO.IOException("Выберите локальный файл .txt.");
                await DxfDiagnosticReport.SaveNewTextFileAsync(path, report);
                saveStatus.Text = "Измерения сохранены: " + System.IO.Path.GetFileName(path);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                saveStatus.Text = "Измерения не сохранены. Выберите новое имя .txt. " + ex.Message;
            }
            finally
            {
                saving = false;
                EnableSave();
            }
        };
        var close = new Button { Content = "Закрыть центры" };
        close.Click += (_, _) => dialog.Close();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(save);
        actions.Children.Add(close);
        body.Children.Add(actions);
        body.Children.Add(saveStatus);
        dialog.Content = new ScrollViewer { Content = body };
        await dialog.ShowDialog(this);
    }

    private sealed class ContourDrawing(DxfVirtualContourResult preview, Sheet sheet) : Control
    {
        private static readonly IBrush BackgroundBrush = new SolidColorBrush(Color.FromRgb(16, 25, 38));
        private static readonly IBrush SheetBrush = new SolidColorBrush(Color.FromRgb(25, 42, 59));
        private static readonly Pen BorderPen = new(new SolidColorBrush(Color.FromRgb(92, 113, 139)), 1.5);
        private static readonly Pen MaterialPen = new(new SolidColorBrush(Color.FromRgb(75, 213, 244)), 3);
        private static readonly Pen HolePen = new(new SolidColorBrush(Color.FromRgb(247, 126, 187)), 3);

        private static readonly Pen SelectedPen = new(new SolidColorBrush(Color.FromRgb(255, 206, 105)), 2);
        private int _visibleCount;
        private DxfDisplaySelection? _selection;
        private Vector _pan;
        private IPointer? _drag;
        private Point _lastDrag;
        public double Zoom { get; private set; } = 1;
        public event Action? ZoomChanged;
        public int? FocusedCopy { get; private set; }

        public void ToggleFocus()
        {
            if (_visibleCount != preview.Frames.Count || _selection is not { } part) return;
            if (FocusedCopy is not null) { ClearFocus(); return; }
            FocusedCopy = part.Copy.Number;
            InvalidateVisual();
        }

        public void ClearFocus()
        {
            if (FocusedCopy is null) return;
            FocusedCopy = null;
            InvalidateVisual();
        }
        public event Action<DxfDisplaySelection?>? PartSelected;

        protected override AutomationPeer OnCreateAutomationPeer() => new DrawingPeer(this);

        private sealed class DrawingPeer(ContourDrawing owner) : ControlAutomationPeer(owner)
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
            protected override string GetNameCore() => "Поле экранной раскладки DXF";
            protected override string GetAutomationIdCore() => "DxfScreenDrawing";
        }

        private Point Center => new(Bounds.Width / 2, Bounds.Height / 2);
        private double FitScale => Math.Max(0, Math.Min((Bounds.Width - 36) / sheet.WidthMm,
            (Bounds.Height - 36) / sheet.HeightMm));

        private (double Scale, double Left, double Top, double Height) Viewport()
        {
            var scale = FitScale * Zoom;
            var height = scale * sheet.HeightMm;
            var offset = BoundedPan(_pan, scale);
            return (scale, (Bounds.Width - scale * sheet.WidthMm) / 2 + offset.X,
                (Bounds.Height - height) / 2 + offset.Y, height);
        }

        private Vector BoundedPan(Vector offset, double scale)
        {
            if (Zoom <= 1 || scale <= 0) return default;
            static double Limit(double view, double size) => Math.Max(0, (view + size) / 2 - Math.Min(60, Math.Min(view, size) / 2));
            return new(Math.Clamp(offset.X, -Limit(Bounds.Width, scale * sheet.WidthMm), Limit(Bounds.Width, scale * sheet.WidthMm)),
                Math.Clamp(offset.Y, -Limit(Bounds.Height, scale * sheet.HeightMm), Limit(Bounds.Height, scale * sheet.HeightMm)));
        }

        public void ZoomBy(double factor, Point? at = null)
        {
            var next = Math.Clamp(Zoom * factor, 1, 8);
            if (Math.Abs(next - Zoom) < 1e-8) return;
            if (next <= 1) { FitView(); return; }
            var oldOffset = BoundedPan(_pan, FitScale * Zoom);
            var anchor = (at ?? Center) - Center;
            var ratio = next / Zoom;
            Zoom = next;
            _pan = BoundedPan((oldOffset * ratio) + (anchor * (1 - ratio)), FitScale * Zoom);
            ZoomChanged?.Invoke();
            InvalidateVisual();
        }

        public void FitView()
        {
            Zoom = 1;
            _pan = default;
            ZoomChanged?.Invoke();
            InvalidateVisual();
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (e.Delta.Y == 0) return;
            ZoomBy(e.Delta.Y > 0 ? 1.25 : 1 / 1.25, e.GetPosition(this));
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (e.Pointer != _drag) return;
            var position = e.GetPosition(this);
            var scale = FitScale * Zoom;
            _pan = BoundedPan(BoundedPan(_pan, scale) + (position - _lastDrag), scale);
            _lastDrag = position;
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (e.Pointer != _drag) return;
            _drag = null;
            e.Pointer.Capture(null);
            e.Handled = true;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            if (e.Pointer == _drag) _drag = null;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var state = e.GetCurrentPoint(this);
            if (Zoom > 1 && (state.Properties.IsMiddleButtonPressed || state.Properties.IsRightButtonPressed))
            {
                _drag = e.Pointer;
                _lastDrag = state.Position;
                e.Pointer.Capture(this);
                e.Handled = true;
                return;
            }
            if (!state.Properties.IsLeftButtonPressed || preview.CopyLayout is null || FocusedCopy is not null)
                return;
            var (scale, left, top, height) = Viewport();
            if (scale <= 0) return;
            var point = e.GetPosition(this);
            SetSelection(DxfDisplayInspection.Find(preview,
                new((point.X - left) / scale, (top + height - point.Y) / scale), _visibleCount));
        }

        public void SelectCopy(int number)
        {
            if (FocusedCopy is not null) return;
            if (DxfDisplayInspection.FindCopy(preview, number, _visibleCount) is { } selection)
                SetSelection(selection);
        }

        private void SetSelection(DxfDisplaySelection? selection)
        {
            if (_selection == selection) return;
            _selection = selection;
            PartSelected?.Invoke(selection);
            InvalidateVisual();
        }

        public void ShowRings(int count)
        {
            if (_visibleCount == count) return;
            _visibleCount = count;
            if (count != preview.Frames.Count)
            {
                ClearFocus();
                SetSelection(null);
            }
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (Bounds.Width <= 36 || Bounds.Height <= 36)
                return;
            context.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, Bounds.Width, Bounds.Height));
            var (scale, left, top, height) = Viewport();
            var width = scale * sheet.WidthMm;
            context.DrawRectangle(SheetBrush, BorderPen, new Rect(left, top, width, height));

            Point Project(PreviewPoint p) => new(left + p.X * scale, top + height - p.Y * scale);
            if (preview.CopyLayout is { } layout)
                foreach (var box in layout.Copies)
                {
                    if (FocusedCopy is { } focused && box.Number != focused) continue;
                    var p = Project(new PreviewPoint(box.MinX, box.MaxY));
                    var q = Project(new PreviewPoint(box.MaxX, box.MinY));
                    context.DrawRectangle(null, _selection?.Copy.Number == box.Number ? SelectedPen : BorderPen, new Rect(p, q));
                }
            foreach (var frame in preview.Frames.Take(_visibleCount))
            {
                if (frame.Polyline.Count < 2 || (FocusedCopy is { } focused && frame.CopyNumber != focused))
                    continue;
                var geometry = new StreamGeometry();
                using (var path = geometry.Open())
                {
                    path.BeginFigure(Project(frame.Polyline[0]), false);
                    for (int i = 1; i < frame.Polyline.Count; i++)
                        path.LineTo(Project(frame.Polyline[i]));
                    // Do not add a synthetic closure or a line between rings.
                    path.EndFigure(false);
                }
                context.DrawGeometry(null, frame.IsMaterialBoundary ? MaterialPen : HolePen, geometry);
            }
        }
    }
}
