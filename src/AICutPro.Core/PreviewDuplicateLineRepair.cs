namespace AICutPro.Core;

public sealed record DuplicateLineRepair(DxfImportResult Document, int Removed);

/// <summary>
/// Removes geometrically identical LINE records in a verified 2D preview,
/// retaining the first occurrence, its direction and its exact layer name.
/// </summary>
public static class PreviewDuplicateLineRepair
{
    public static DuplicateLineRepair Propose(DxfImportResult source, double toleranceMm)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!double.IsFinite(toleranceMm) || toleranceMm is < 0.0001 or > 1)
            throw new ArgumentOutOfRangeException(nameof(toleranceMm));
        if (source.ReadAudit is not { DiagnosticOnly: false } audit ||
            audit.PreviewEntities != source.Shapes.Count ||
            source.InsUnits != 4 || source.Warnings.Count != 0 ||
            source.Shapes.Count is < 4 or > 1000 ||
            source.Shapes.Any(x => x is not DxfLine))
            throw new FormatException("Нужен полностью прочитанный DXF в миллиметрах только из LINE, без предупреждений (4–1000 объектов).");

        var kept = new List<DxfShape>();
        var endpointDegree = new Dictionary<(string, Point2), int>();
        var seen = new HashSet<(string, Point2, Point2)>();
        foreach (var line in source.Shapes.Cast<DxfLine>())
        {
            var (a, b) = (line.Start, line.End);
            if (!double.IsFinite(a.X) || !double.IsFinite(a.Y) ||
                !double.IsFinite(b.X) || !double.IsFinite(b.Y) || a == b)
                throw new FormatException("Нулевой или некорректный отрезок не исправляется удалением дублей.");
            if (seen.Contains((line.Layer, b, a)) || !seen.Add((line.Layer, a, b)))
                continue;
            kept.Add(line);
            foreach (var endpoint in new[] { a, b })
            {
                var key = (line.Layer, endpoint);
                endpointDegree[key] = endpointDegree.GetValueOrDefault(key) + 1;
            }
        }
        var removed = source.Shapes.Count - kept.Count;
        if (removed == 0)
            throw new FormatException("Точных дубликатов LINE на одном слое не найдено.");
        if (endpointDegree.Values.Any(v => v != 2))
            throw new FormatException("После удаления дублей остаются разрывы или развилки. Координаты не меняются.");

        var candidate = source with
        {
            Shapes = kept.ToArray(),
            ReadAudit = new DxfReadAudit(kept.Count, 0, false)
        };
        var rings = PreviewDxfExporter.ValidateDocument(candidate, toleranceMm);
        // Verify both entity-preserving serialization (including layers) and
        // the independently reconstructed closed-ring export.
        _ = CutProjectDxfWorkspaceCodec.SerializeEditedDocument(candidate);
        var exported = PreviewDxfExporter.Export(rings, toleranceMm);
        PreviewDxfRoundTripVerifier.Verify(rings, exported, toleranceMm);
        return new DuplicateLineRepair(candidate, removed);
    }
}
