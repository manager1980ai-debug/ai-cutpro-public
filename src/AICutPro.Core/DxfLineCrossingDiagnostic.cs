namespace AICutPro.Core;

public sealed record DxfLineCrossing(string Layer, int FirstNumber, int SecondNumber, Point2 Position);

/// <summary>Read-only location for one proper crossing in a single closed chain of source LINEs.</summary>
public static class DxfLineCrossingDiagnostic
{
    // Exact orientation on a bounded 1 µm grid; do not snap the input to it.
    // The limit keeps determinant arithmetic well within Int64.
    private readonly record struct Tick(long X, long Y);

    public static DxfLineCrossing? Find(DxfImportResult document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.InsUnits != 4 ||
            document.ReadAudit is not { DiagnosticOnly: false, SkippedEntities: 0 } audit ||
            audit.PreviewEntities != document.Shapes.Count ||
            document.Warnings.Count != 0 || document.Shapes.Count is < 4 or > 256 ||
            document.Shapes[0] is not DxfLine first)
            return null;

        var edges = new (Tick A, Tick B)[document.Shapes.Count];
        var adjacent = new Dictionary<Tick, List<Tick>>();
        void Link(Tick vertex, Tick neighbor)
        {
            if (!adjacent.TryGetValue(vertex, out var neighbors))
                adjacent.Add(vertex, neighbors = []);
            neighbors.Add(neighbor);
        }
        for (var i = 0; i < edges.Length; i++)
        {
            if (document.Shapes[i] is not DxfLine line || line.Layer != first.Layer ||
                !TryGrid(line.Start, out var a) || !TryGrid(line.End, out var b) || a == b)
                return null;
            edges[i] = (a, b);
            Link(a, b);
            Link(b, a);
        }
        if (adjacent.Any(pair => pair.Value.Count != 2 || pair.Value[0] == pair.Value[1]))
            return null;
        var seen = new HashSet<Tick>();
        var pending = new Stack<Tick>();
        pending.Push(edges[0].A);
        while (pending.TryPop(out var point))
            if (seen.Add(point))
                foreach (var neighbor in adjacent[point])
                    pending.Push(neighbor);
        if (seen.Count != adjacent.Count)
            return null;

        DxfLineCrossing? location = null;
        for (var i = 0; i < edges.Length; i++)
        {
            var (a, b) = edges[i];
            for (var j = i + 1; j < edges.Length; j++)
            {
                var (c, d) = edges[j];
                if (a == c || a == d || b == c || b == d)
                {
                    var joint = a == c || a == d ? a : b;
                    var u = a == joint ? b : a;
                    var v = c == joint ? d : c;
                    if (Orient(joint, u, v) == 0 &&
                        (u.X - joint.X) * (v.X - joint.X) + (u.Y - joint.Y) * (v.Y - joint.Y) > 0)
                        return null; // adjacent edges overlap on the same ray
                    continue;
                }

                if (!Overlap(a.X, b.X, c.X, d.X) || !Overlap(a.Y, b.Y, c.Y, d.Y))
                    continue;
                var sideC = Orient(a, b, c);
                var sideD = Orient(a, b, d);
                var sideA = Orient(c, d, a);
                var sideB = Orient(c, d, b);
                if (sideC == 0 || sideD == 0 || sideA == 0 || sideB == 0)
                    return null; // no unique marker for possible touches or overlap
                if (Math.Sign(sideC) == Math.Sign(sideD) || Math.Sign(sideA) == Math.Sign(sideB))
                    continue;
                if (location is not null)
                    return null; // multiple genuine crossings are not a single diagnosis
                var t = (double)sideA / (sideA - sideB);
                location = new(first.Layer, i + 1, j + 1,
                    new Point2((a.X + (b.X - a.X) * t) / 1000, (a.Y + (b.Y - a.Y) * t) / 1000));
            }
        }
        return location;
    }

    private static long Orient(Tick a, Tick b, Tick c) =>
        (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    private static bool Overlap(long a, long b, long c, long d) =>
        Math.Max(Math.Min(a, b), Math.Min(c, d)) <= Math.Min(Math.Max(a, b), Math.Max(c, d));

    private static bool TryGrid(Point2 p, out Tick tick)
    {
        tick = default;
        if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) ||
            Math.Abs(p.X) > 100_000 || Math.Abs(p.Y) > 100_000)
            return false;
        tick = new((long)Math.Round(p.X * 1000), (long)Math.Round(p.Y * 1000));
        return tick.X / 1000d == p.X && tick.Y / 1000d == p.Y;
    }
}
