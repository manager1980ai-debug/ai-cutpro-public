using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using AICutPro.Core;

namespace AICutPro.App;

public partial class MainWindow
{
    private const double TableRulerLeft = 52;
    private const double TableRulerTop = 25;

    private void RenderWorkspaceRulers()
    {
        var width = SheetCanvas.Bounds.Width;
        var height = SheetCanvas.Bounds.Height;
        if (width < TableRulerLeft + 100 || height < TableRulerTop + 60) return;
        var background = Brush.Parse("#14263B");
        var stroke = Brush.Parse("#7990A7");
        var foreground = Brush.Parse("#E8F4FF");

        void Cover(double x, double y, double w, double h)
        {
            var box = new Rectangle { Width = w, Height = h, Fill = background, IsHitTestVisible = false };
            Canvas.SetLeft(box, x);
            Canvas.SetTop(box, y);
            SheetCanvas.Children.Add(box);
        }
        void Mark(double x1, double y1, double x2, double y2)
        {
            SheetCanvas.Children.Add(new Line
            {
                StartPoint = new Point(x1, y1), EndPoint = new Point(x2, y2),
                Stroke = stroke, StrokeThickness = 1, IsHitTestVisible = false
            });
        }
        void Label(string text, double x, double y, double maximumWidth, string? id = null)
        {
            var caption = new TextBlock
            {
                Text = text, Foreground = foreground, FontSize = 11,
                MaxWidth = maximumWidth, TextWrapping = TextWrapping.NoWrap,
                IsHitTestVisible = false
            };
            if (id is not null) AutomationProperties.SetAutomationId(caption, id);
            Canvas.SetLeft(caption, x);
            Canvas.SetTop(caption, y);
            SheetCanvas.Children.Add(caption);
        }

        Cover(0, 0, width, TableRulerTop);
        Cover(0, TableRulerTop, TableRulerLeft, height - TableRulerTop);
        Mark(TableRulerLeft, 0, TableRulerLeft, height);
        Mark(0, TableRulerTop, width, TableRulerTop);
        Label("X / Y, см", 3, 5, TableRulerLeft - 4, "WorkspaceRulerUnits");

        var top = WorkspaceRuler.Visible(_workspace.Table.WidthMm, _viewScale, ScreenX(0),
            TableRulerLeft + 4, width - 11, 64);
        foreach (var tick in top)
        {
            Mark(tick.Pixel, TableRulerTop - 5, tick.Pixel, TableRulerTop);
            var labelX = Math.Clamp(tick.Pixel - 18, TableRulerLeft + 2, width - 54);
            Label($"{tick.Millimetres / 10:0.##}", labelX, 2, 53,
                tick.Millimetres == _workspace.Table.WidthMm ? "WorkspaceRulerXEnd" : null);
        }
        var left = WorkspaceRuler.Visible(_workspace.Table.HeightMm, _viewScale, ScreenY(0),
            TableRulerTop + 4, height - 11, 32);
        foreach (var tick in left)
        {
            Mark(TableRulerLeft - 6, tick.Pixel, TableRulerLeft, tick.Pixel);
            Label($"{tick.Millimetres / 10:0.##}", 3, tick.Pixel - 7, TableRulerLeft - 10,
                tick.Millimetres == _workspace.Table.HeightMm ? "WorkspaceRulerYEnd" : null);
        }
    }
}
