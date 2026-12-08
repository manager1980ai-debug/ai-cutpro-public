namespace AICutPro.Core;

public readonly record struct WorkspaceRulerTick(double Millimetres, double Pixel);

/// <summary>Project only the visible tick marks of a finite table axis; does not change model coordinates.</summary>
public static class WorkspaceRuler
{
    public static IReadOnlyList<WorkspaceRulerTick> Visible(
        double extentMm, double pixelsPerMm, double originPixel,
        double firstPixel, double lastPixel, double minimumSpacing)
    {
        if (!double.IsFinite(extentMm) || extentMm <= 0 ||
            !double.IsFinite(pixelsPerMm) || pixelsPerMm <= 0 ||
            !double.IsFinite(originPixel) || !double.IsFinite(firstPixel) ||
            !double.IsFinite(lastPixel) || lastPixel < firstPixel ||
            !double.IsFinite(minimumSpacing) || minimumSpacing <= 0) return [];

        var low = Math.Max(0, (firstPixel - originPixel) / pixelsPerMm);
        var high = Math.Min(extentMm, (lastPixel - originPixel) / pixelsPerMm);
        if (!double.IsFinite(low) || !double.IsFinite(high) || high < low) return [];
        var rawStep = Math.Max(1, minimumSpacing / pixelsPerMm);
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(rawStep)));
        var step = new[] { 1d, 2, 5, 10 }.Select(f => f * magnitude)
            .FirstOrDefault(candidate => candidate >= rawStep);
        if (!double.IsFinite(step) || step <= 0) return [];
        var ticks = new List<WorkspaceRulerTick>();
        var firstIndex = Math.Ceiling(low / step);
        for (var i = 0; i < 128; i++)
        {
            var mm = (firstIndex + i) * step;
            if (mm > high) break;
            ticks.Add(new(mm, originPixel + mm * pixelsPerMm));
        }
        // Give the physical table edge the label even if not a whole tick,
        // preferring it to the last regular label when they would overlap.
        var endPixel = originPixel + extentMm * pixelsPerMm;
        if (endPixel >= firstPixel && endPixel <= lastPixel &&
            (ticks.Count == 0 || ticks[^1].Millimetres < extentMm))
        {
            if (ticks.Count > 0 && endPixel - ticks[^1].Pixel < minimumSpacing)
            {
                if (ticks[^1].Millimetres == 0) return ticks;
                ticks.RemoveAt(ticks.Count - 1);
            }
            ticks.Add(new(extentMm, endPixel));
        }
        return ticks;
    }
}
