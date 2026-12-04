namespace AICutPro.Core;

public sealed record LineGapRepair(DxfImportResult Document, DxfLine AddedLine,
    double GapMm, double NetAreaMm2);

/// <summary>Proposes an explicit, reversible closure of one verified open LINE chain.
/// The caller must ask the operator whether it is intended to be a closed contour.</summary>
public static class PreviewLineGapRepair
{
    public static LineGapRepair Propose(DxfImportResult source, double maximumGapMm, double toleranceMm)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!double.IsFinite(toleranceMm) || toleranceMm is < 0.0001 or > 1)
            throw new ArgumentOutOfRangeException(nameof(toleranceMm));
        if (!double.IsFinite(maximumGapMm) || maximumGapMm is <= 0 or > 1 ||
            maximumGapMm <= 2 * toleranceMm)
            throw new FormatException("Задайте предел разрыва до 1 мм и больше удвоенного допуска стыковки.");
        if (source.ReadAudit is not { DiagnosticOnly: false } audit ||
            audit.PreviewEntities != source.Shapes.Count || source.InsUnits != 4 ||
            source.Warnings.Count != 0 || source.Shapes.Count is < 3 or > 999 ||
            source.Shapes.Any(x => x is not DxfLine))
            throw new FormatException("Нужен полностью прочитанный отдельный DXF в мм только из LINE без предупреждений (3–999 объектов).");

        var lines = source.Shapes.Cast<DxfLine>().ToArray();
        var layer = lines[0].Layer;
        var neighbors = new Dictionary<Point2, List<Point2>>();
        var seen = new HashSet<(Point2, Point2)>();
        void Link(Point2 from, Point2 to)
        {
            if (!neighbors.TryGetValue(from, out var adjacent))
                neighbors.Add(from, adjacent = []);
            adjacent.Add(to);
            if (adjacent.Count > 2)
                throw new FormatException("Есть развилка; обратитесь к ручному редактированию.");
        }
        foreach (var line in lines)
        {
            var (a, b) = (line.Start, line.End);
            if (line.Layer != layer || a == b || !Valid(a) || !Valid(b) ||
                seen.Contains((b, a)) || !seen.Add((a, b)))
                throw new FormatException("Допустима только одна цепь на одном слое без дублей и вырожденных отрезков.");
            Link(a, b);
            Link(b, a);
        }

        var ends = neighbors.Where(pair => pair.Value.Count == 1).Select(pair => pair.Key)
            .OrderBy(x => x.X).ThenBy(x => x.Y).ToArray();
        if (ends.Length != 2)
            throw new FormatException("Нужны ровно два свободных конца одного открытого контура.");
        var visited = new HashSet<Point2>();
        var pending = new Stack<Point2>();
        pending.Push(ends[0]);
        while (pending.TryPop(out var point))
            if (visited.Add(point))
                foreach (var neighbor in neighbors[point])
                    pending.Push(neighbor);
        if (visited.Count != neighbors.Count)
            throw new FormatException("Найдено несколько компонентов; соединение не предлагается.");

        var dx = ends[1].X - ends[0].X;
        var dy = ends[1].Y - ends[0].Y;
        var gap = Math.Sqrt(dx * dx + dy * dy);
        if (gap <= 2 * toleranceMm || gap > maximumGapMm)
            throw new FormatException("Измеренный разрыв вне заданного диапазона; ни одна вершина не будет перемещена.");

        var added = new DxfLine(layer, ends[0], ends[1]);
        var shapes = lines.Append(added).ToArray();
        var candidate = source with
        {
            Shapes = shapes,
            ReadAudit = new DxfReadAudit(shapes.Length, 0, false)
        };
        var rings = PreviewDxfExporter.ValidateDocument(candidate, toleranceMm);
        if (rings.Count != 1 || rings[0].Segments.Count != shapes.Length)
            throw new FormatException("Соединение должно дать ровно один проверенный контур без потери рёбер.");
        var topology = PreviewContourTopology.Analyze(rings, toleranceMm);
        if (!topology.IsValid || topology.Rings.Count != 1 || topology.Rings[0].Depth != 0)
            throw new FormatException("Внешний контур после соединения не подтверждён.");
        _ = CutProjectDxfWorkspaceCodec.SerializeEditedDocument(candidate);
        var exported = PreviewDxfExporter.Export(rings, toleranceMm);
        PreviewDxfRoundTripVerifier.Verify(rings, exported, toleranceMm);
        return new(candidate, added, gap, topology.NetAreaMm2);

        static bool Valid(Point2 point) =>
            double.IsFinite(point.X) && Math.Abs(point.X) <= 1e6 &&
            double.IsFinite(point.Y) && Math.Abs(point.Y) <= 1e6;
    }
}
