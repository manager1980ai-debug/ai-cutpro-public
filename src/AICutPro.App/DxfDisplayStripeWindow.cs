using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using AICutPro.Core;

namespace AICutPro.App;

/// <summary>A bounded, independent ruler for a DXF display annotation; never changes CAD geometry.</summary>
public sealed class DxfDisplayStripeWindow : Window
{
    public DxfDisplayStripeWindow(double lengthMm, DxfDisplayStripePattern? previous)
    {
        Title = "AI CutPro | Экранные интервалы DXF";
        Width = 580;
        Height = 410;
        MinWidth = 540;
        MinHeight = 365;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var mark = Box(previous?.MarkMm ?? 3, "DxfStripeMarkMm");
        var blank = Box(previous?.BlankMm ?? 2, "DxfStripeBlankMm");
        var beginsBlank = new CheckBox { Content = "Начать с паузы", IsChecked = previous?.BeginWithBlank ?? false };
        AutomationProperties.SetAutomationId(beginsBlank, "DxfStripeBeginBlank");
        var ruler = new Canvas { Width = 456, Height = 30, Background = Brush.Parse("#142335") };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 44 };
        var apply = new Button { Content = "Применить экранную аннотацию" };
        var cancel = new Button { Content = "Отменить настройку" };

        DxfDisplayStripePattern? candidate = null;
        void Refresh()
        {
            candidate = null;
            ruler.Children.Clear();
            apply.IsEnabled = false;
            if (!ReadNumber(mark.Text, out var markMm) || !ReadNumber(blank.Text, out var blankMm))
            {
                status.Text = "Введите обе длины в миллиметрах.";
                return;
            }
            try
            {
                var proposed = new DxfDisplayStripePattern(markMm, blankMm, beginsBlank.IsChecked == true);
                var spans = proposed.Describe(lengthMm);
                foreach (var span in spans)
                {
                    var x = ruler.Width * (span.FromMm / lengthMm);
                    var width = ruler.Width * ((span.ToMm - span.FromMm) / lengthMm);
                    var tile = new Rectangle
                    {
                        Width = width, Height = 20,
                        Fill = span.Marked ? Brush.Parse("#32CBAC") : Brush.Parse("#B4BBC7"),
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(tile, x);
                    Canvas.SetTop(tile, 5);
                    ruler.Children.Add(tile);
                }
                status.Text = $"Экранные интервалы: {spans.Count}. " +
                    FormattableString.Invariant($"Длина цепочки: {lengthMm:0.###} мм. ") +
                    (proposed.BeginWithBlank ? "Сначала пауза." : "Сначала метка.");
                candidate = proposed;
                apply.IsEnabled = true;
            }
            catch (FormatException error) { status.Text = "Настройка отклонена: " + error.Message; }
        }

        mark.TextChanged += (_, _) => Refresh();
        blank.TextChanged += (_, _) => Refresh();
        beginsBlank.IsCheckedChanged += (_, _) => Refresh();
        apply.Click += (_, _) => { if (candidate is not null) Close(candidate); };
        cancel.Click += (_, _) => Close(null);
        var headings = new TextBlock
        {
            Text = "Линейная шкала аннотации: зелёная метка, серая пауза. " +
                "Она не изменяет DXF и не задаёт путь или команды оборудованию.",
            TextWrapping = TextWrapping.Wrap
        };
        var panel = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 8,
            Children =
            {
                headings, new TextBlock { Text = "Длина метки, мм" }, mark,
                new TextBlock { Text = "Длина паузы, мм" }, blank, beginsBlank, ruler, status,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { apply, cancel } }
            }
        };
        Content = new ScrollViewer { Content = panel };
        Refresh();
    }

    private static TextBox Box(double value, string id)
    {
        var box = new TextBox
        {
            Text = value.ToString("R", CultureInfo.InvariantCulture), Width = 152,
            HorizontalAlignment = HorizontalAlignment.Left, MaxLength = 24
        };
        AutomationProperties.SetAutomationId(box, id);
        return box;
    }

    private static bool ReadNumber(string? raw, out double value) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
