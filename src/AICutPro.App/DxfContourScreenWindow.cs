using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using AICutPro.Core;

namespace AICutPro.App;

/// <summary>One read-only screen snapshot; no controller or CAM integration.</summary>
public sealed class DxfContourScreenWindow : Window
{
    public DxfContourScreenWindow(DxfVirtualContourResult preview, Sheet sheet)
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
        header.Children.Add(new TextBlock
        {
            Text = "Голубой: материал. Розовый: вырезы. Кольца показаны отдельно, без линий перехода.",
            TextWrapping = TextWrapping.Wrap
        });
        var close = new Button { Content = "Закрыть контуры", HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Close();
        var body = new Grid { Margin = new Thickness(16), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Grid.SetRow(header, 0);
        body.Children.Add(header);
        var drawing = new ContourDrawing(preview, sheet) { Margin = new Thickness(0, 10), ClipToBounds = true };
        Grid.SetRow(drawing, 1);
        body.Children.Add(drawing);
        Grid.SetRow(close, 2);
        body.Children.Add(close);
        Content = body;
    }

    private sealed class ContourDrawing(DxfVirtualContourResult preview, Sheet sheet) : Control
    {
        private static readonly IBrush BackgroundBrush = new SolidColorBrush(Color.FromRgb(16, 25, 38));
        private static readonly IBrush SheetBrush = new SolidColorBrush(Color.FromRgb(25, 42, 59));
        private static readonly Pen BorderPen = new(new SolidColorBrush(Color.FromRgb(92, 113, 139)), 1.5);
        private static readonly Pen MaterialPen = new(new SolidColorBrush(Color.FromRgb(75, 213, 244)), 3);
        private static readonly Pen HolePen = new(new SolidColorBrush(Color.FromRgb(247, 126, 187)), 3);

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (Bounds.Width <= 36 || Bounds.Height <= 36)
                return;
            context.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, Bounds.Width, Bounds.Height));
            var scale = Math.Min((Bounds.Width - 36) / sheet.WidthMm, (Bounds.Height - 36) / sheet.HeightMm);
            var width = scale * sheet.WidthMm;
            var height = scale * sheet.HeightMm;
            var left = (Bounds.Width - width) / 2;
            var top = (Bounds.Height - height) / 2;
            context.DrawRectangle(SheetBrush, BorderPen, new Rect(left, top, width, height));

            Point Project(PreviewPoint p) => new(left + p.X * scale, top + height - p.Y * scale);
            foreach (var frame in preview.Frames)
            {
                if (frame.Polyline.Count < 2)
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
