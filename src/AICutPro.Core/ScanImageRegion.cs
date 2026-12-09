namespace AICutPro.Core;

/// <summary>Normalized selection in the displayed source image; does not rewrite it.</summary>
public readonly record struct ScanImageRegion(double Left, double Top, double Right, double Bottom)
{
    public (int X, int Y, int Width, int Height)? ToPixels(int width, int height)
    {
        if (width <= 0 || height <= 0 || !double.IsFinite(Left) || !double.IsFinite(Top) ||
            !double.IsFinite(Right) || !double.IsFinite(Bottom) ||
            Left < 0 || Top < 0 || Right > 1 || Bottom > 1 || Left >= Right || Top >= Bottom)
            return null;
        var x = (int)Math.Floor(Left * width);
        var y = (int)Math.Floor(Top * height);
        var w = (int)Math.Ceiling(Right * width) - x;
        var h = (int)Math.Ceiling(Bottom * height) - y;
        return w >= 32 && h >= 32 ? (x, y, w, h) : null;
    }
}
