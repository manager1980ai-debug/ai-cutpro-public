namespace AICutPro.Core;

/// <summary>Source drawing geometry only. Rigid screen placement does not change this distance.</summary>
internal sealed record DxfScreenOutlineDistance(PreviewPoint Center, PreviewPath Outline)
{
    internal double? GapFromCircle(double radius)
    {
        if (!Outline.Closed || Outline.Segments.Count is < 1 or > 10000 ||
            !double.IsFinite(radius) || radius <= 0) return null;
        var centerDistance = double.PositiveInfinity;
        foreach (var segment in Outline.Segments)
        {
            var next = segment switch
            {
                PreviewLine line => ToLine(Center, line),
                PreviewArc arc => ToArc(Center, arc),
                _ => double.NaN
            };
            if (!double.IsFinite(next)) return null;
            centerDistance = Math.Min(centerDistance, next);
        }
        // Never manufacture a clearance when exact source geometry cannot prove it is positive.
        return centerDistance > radius ? centerDistance - radius : null;
    }

    private static double ToLine(PreviewPoint point, PreviewLine line)
    {
        var dx = line.End.X - line.Start.X;
        var dy = line.End.Y - line.Start.Y;
        var length = double.Hypot(dx, dy);
        if (!double.IsFinite(length) || length <= 0) return double.NaN;
        var ux = dx / length;
        var uy = dy / length;
        var px = point.X - line.Start.X;
        var py = point.Y - line.Start.Y;
        var along = px * ux + py * uy;
        if (!double.IsFinite(along)) return double.NaN;
        if (along <= 0) return double.Hypot(px, py);
        if (along >= length) return double.Hypot(point.X - line.End.X, point.Y - line.End.Y);
        return Math.Abs(px * uy - py * ux);
    }

    private static double ToArc(PreviewPoint point, PreviewArc arc)
    {
        var dx = point.X - arc.Center.X;
        var dy = point.Y - arc.Center.Y;
        var distance = double.Hypot(dx, dy);
        if (!double.IsFinite(distance)) return double.NaN;
        if (distance == 0) return arc.RadiusMm;
        var angle = Math.Atan2(dy, dx) * 180 / Math.PI;
        var sweep = arc.SweepDegrees;
        var offset = ((Math.Sign(sweep) * (angle - arc.StartDegrees)) % 360 + 360) % 360;
        if (offset <= Math.Abs(sweep)) return Math.Abs(distance - arc.RadiusMm);
        double FromEnd(double degrees)
        {
            var phi = degrees * Math.PI / 180;
            return double.Hypot(dx - arc.RadiusMm * Math.Cos(phi), dy - arc.RadiusMm * Math.Sin(phi));
        }
        return Math.Min(FromEnd(arc.StartDegrees), FromEnd(arc.StartDegrees + sweep));
    }
}
