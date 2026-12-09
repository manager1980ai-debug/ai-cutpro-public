namespace AICutPro.Core;

public readonly record struct ScanPixelHole(double X, double Y, double Diameter);
public sealed record ScanContourSuggestions(int Width, int Height, IReadOnlyList<ScanPixelHole> Holes)
{
    public IReadOnlyList<ScanHoleDimensions> Convert(double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) ||
            width <= 0.02 || height <= 0.02 || width > 100_000 || height > 100_000)
            throw new FormatException("Сначала укажите ширину и высоту по подписи на эскизе.");
        var sx = width / Width;
        var sy = height / Height;
        if (Math.Max(sx, sy) > 1.15 * Math.Min(sx, sy))
            throw new FormatException("Пропорции эскиза не совпадают с размерами. Введите отверстия вручную.");
        return Holes.Select(h => new ScanHoleDimensions(
            Math.Round(h.X * sx, 3), Math.Round(h.Y * sy, 3),
            Math.Round(h.Diameter * (sx + sy) / 2, 3))).ToArray();
    }
}

/// <summary>Conservative hypotheses for dark strokes on a clear, straight, single-plate sketch.
/// Dimensions printed on the image are not read. User review is mandatory.</summary>
public static class ScanContourDetector
{
    private sealed record Component(int Left, int Top, int Right, int Bottom, List<int> Pixels)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    public static ScanContourSuggestions? Detect(byte[] ink, int width, int height)
    {
        if (width < 32 || height < 32 || width > 1000 || height > 1000 ||
            ink.Length != width * height) return null;
        var seen = new bool[ink.Length];
        var components = new List<Component>();
        for (var start = 0; start < ink.Length; start++)
        {
            if (ink[start] == 0 || seen[start]) continue;
            var pixels = new List<int> { start };
            seen[start] = true;
            var l = start % width; var r = l; var t = start / width; var b = t;
            for (var k = 0; k < pixels.Count; k++)
            {
                var idx = pixels[k]; var x = idx % width; var y = idx / width;
                l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); b = Math.Max(b, y);
                for (var ny = Math.Max(0, y - 1); ny <= Math.Min(height - 1, y + 1); ny++)
                for (var nx = Math.Max(0, x - 1); nx <= Math.Min(width - 1, x + 1); nx++)
                {
                    var n = ny * width + nx;
                    if (seen[n] || ink[n] == 0) continue;
                    seen[n] = true; pixels.Add(n);
                }
            }
            if (r - l >= 7 && b - t >= 7)
                components.Add(new(l, t, r, b, pixels));
        }
        var plates = components.Where(IsRectangle).Take(2).ToArray();
        if (plates.Length != 1) return null;
        var p = plates[0];
        var interior = components.Where(c => c.Left > p.Left + 2 && c.Right < p.Right - 2 &&
            c.Top > p.Top + 2 && c.Bottom < p.Bottom - 2).ToArray();
        // A page frame often surrounds large non-circular drawing views.
        // Do not mistake such a frame for the part.
        if (interior.Any(c => (c.Width > 0.30 * p.Width || c.Height > 0.30 * p.Height) && !IsCircle(c)))
            return null;
        var holes = interior.Where(IsCircle)
            .OrderBy(c => c.Left).ThenBy(c => c.Top)
            .Select(c => new ScanPixelHole((c.Left + c.Right) / 2.0 - p.Left,
                                          p.Bottom - (c.Top + c.Bottom) / 2.0,
                                          (c.Width + c.Height) / 2.0))
            .Take(21).ToArray();
        return holes.Length is > 0 and <= 20 ? new(p.Width, p.Height, holes) : null;

        bool IsRectangle(Component c)
        {
            if (c.Width < Math.Max(48, width / 4) || c.Height < Math.Max(34, height / 5) ||
                c.Left <= 1 || c.Top <= 1 || c.Right >= width - 2 || c.Bottom >= height - 2)
                return false;
            var margin = Math.Max(2, Math.Min(c.Width, c.Height) / 40);
            var upper = new bool[c.Width + 1]; var lower = new bool[c.Width + 1];
            var left = new bool[c.Height + 1]; var right = new bool[c.Height + 1];
            var onEdge = 0;
            foreach (var idx in c.Pixels)
            {
                var x = idx % width - c.Left; var y = idx / width - c.Top;
                var near = false;
                if (y <= margin) { upper[x] = true; near = true; }
                if (c.Height - y <= margin) { lower[x] = true; near = true; }
                if (x <= margin) { left[y] = true; near = true; }
                if (c.Width - x <= margin) { right[y] = true; near = true; }
                if (near) onEdge++;
            }
            return onEdge >= c.Pixels.Count * 0.94 &&
                new[] { upper, lower, left, right }.All(side => side.Count(z => z) >= side.Length * 0.88);
        }

        bool IsCircle(Component c)
        {
            if (Math.Max(c.Width, c.Height) > 1.2 * Math.Min(c.Width, c.Height)) return false;
            var rx = c.Width / 2.0; var ry = c.Height / 2.0;
            var bins = new bool[12];
            var ring = 0;
            foreach (var idx in c.Pixels)
            {
                var x = (idx % width - c.Left - rx) / rx;
                var y = (idx / width - c.Top - ry) / ry;
                var d = x * x + y * y;
                if (d < 0.58 || d > 1.38) continue;
                ring++;
                var angle = (Math.Atan2(y, x) + Math.PI) / (2 * Math.PI);
                bins[Math.Min(11, (int)(angle * 12))] = true;
            }
            return ring >= 0.85 * c.Pixels.Count && bins.Count(z => z) == bins.Length;
        }
    }
}
