using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using AICutPro.Core;

namespace AICutPro.App;

internal sealed class ScanImageSelection : Grid
{
    private readonly PixelSize _sourceSize;
    private readonly Rectangle _frame = new()
    {
        IsHitTestVisible = false, IsVisible = false,
        Stroke = Brushes.DeepSkyBlue, StrokeThickness = 2,
        Fill = new SolidColorBrush(Color.FromArgb(32, 0, 149, 255))
    };
    private IPointer? _pointer;
    private Point _start;
    private ScanImageRegion? _region;

    public event Action<ScanImageRegion?>? SelectionChanged;

    public ScanImageSelection(Bitmap bitmap)
    {
        _sourceSize = bitmap.PixelSize;
        Background = Brushes.Transparent;
        ClipToBounds = true;
        AutomationProperties.SetAutomationId(this, "ScanSelectionSurface");
        AutomationProperties.SetName(this, "Область выбора на эскизе");
        var image = new Image { Source = bitmap, Stretch = Stretch.Uniform, IsHitTestVisible = false };
        AutomationProperties.SetAutomationId(image, "ScanOriginalImage");
        AutomationProperties.SetName(image, "Исходный скан");
        Children.Add(image);
        var overlay = new Canvas { IsHitTestVisible = false };
        overlay.Children.Add(_frame);
        Children.Add(overlay);
        SizeChanged += (_, _) => Render(_region);
        PointerPressed += (_, e) =>
        {
            var p = e.GetCurrentPoint(this);
            if (_pointer is not null || p.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
                !ImageBounds.Contains(p.Position)) return;
            _pointer = e.Pointer;
            _start = Normalize(p.Position);
            _pointer.Capture(this);
            Render(null);
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            if (_pointer != e.Pointer) return;
            Render(FromPoints(_start, Normalize(e.GetPosition(this))));
            e.Handled = true;
        };
        PointerReleased += (_, e) =>
        {
            if (_pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
            var region = FromPoints(_start, Normalize(e.GetPosition(this)));
            _pointer = null;
            e.Pointer.Capture(null);
            if (region.ToPixels(_sourceSize.Width, _sourceSize.Height) is not null)
            {
                _region = region;
                SelectionChanged?.Invoke(_region);
            }
            Render(_region);
            e.Handled = true;
        };
        PointerCaptureLost += (_, e) =>
        {
            if (_pointer != e.Pointer) return;
            _pointer = null;
            Render(_region);
        };
    }

    public void ClearSelection()
    {
        _region = null;
        Render(null);
        SelectionChanged?.Invoke(null);
    }

    private Rect ImageBounds
    {
        get
        {
            var scale = Math.Min(Bounds.Width / _sourceSize.Width, Bounds.Height / _sourceSize.Height);
            var width = _sourceSize.Width * scale;
            var height = _sourceSize.Height * scale;
            return new Rect((Bounds.Width - width) / 2, (Bounds.Height - height) / 2, width, height);
        }
    }

    private Point Normalize(Point p)
    {
        var b = ImageBounds;
        if (b.Width <= 0 || b.Height <= 0) return default;
        return new Point(Math.Clamp((p.X - b.X) / b.Width, 0, 1),
                         Math.Clamp((p.Y - b.Y) / b.Height, 0, 1));
    }

    private static ScanImageRegion FromPoints(Point a, Point b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    private void Render(ScanImageRegion? region)
    {
        _frame.IsVisible = region is not null;
        if (region is not { } r) return;
        var b = ImageBounds;
        Canvas.SetLeft(_frame, b.X + r.Left * b.Width);
        Canvas.SetTop(_frame, b.Y + r.Top * b.Height);
        _frame.Width = (r.Right - r.Left) * b.Width;
        _frame.Height = (r.Bottom - r.Top) * b.Height;
    }
}
