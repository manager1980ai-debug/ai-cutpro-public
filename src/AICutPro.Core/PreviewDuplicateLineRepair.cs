namespace AICutPro.Core;

/// <summary>One-based indices in the original preview, before any deletion.</summary>
public sealed record DuplicateLineChange(int RemovedNumber, DxfLine RemovedLine,
    int KeptNumber, DxfLine KeptLine);

public sealed record DuplicateLineRepair(DxfImportResult Document, int BeforeCount,
    IReadOnlyList<DuplicateLineChange> Changes)
{
    public int Removed => Changes.Count;
}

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

        var lines = source.Shapes.Cast<DxfLine>().ToArray();
        if (lines.Any(line => !ValidLine(line)))
            throw new FormatException("Нулевой или некорректный отрезок не исправляется удалением дублей.");
        var changes = FindExactDuplicates(source);
        var removedNumbers = changes.Select(c => c.RemovedNumber).ToHashSet();
        var kept = lines.Where((_, i) => !removedNumbers.Contains(i + 1)).ToArray();
        var endpointDegree = new Dictionary<(string, Point2), int>();
        foreach (var line in kept)
            foreach (var endpoint in new[] { line.Start, line.End })
            {
                var key = (line.Layer, endpoint);
                endpointDegree[key] = endpointDegree.GetValueOrDefault(key) + 1;
            }
        if (changes.Count == 0)
            throw new FormatException("Точных дубликатов LINE на одном слое не найдено.");
        if (endpointDegree.Values.Any(v => v != 2))
            throw new FormatException("После удаления дублей остаются разрывы или развилки. Координаты не меняются.");

        var candidate = source with
        {
            Shapes = kept,
            ReadAudit = new DxfReadAudit(kept.Length, 0, false)
        };
        var rings = PreviewDxfExporter.ValidateDocument(candidate, toleranceMm);
        // Verify both entity-preserving serialization (including layers) and
        // the independently reconstructed closed-ring export.
        _ = CutProjectDxfWorkspaceCodec.SerializeEditedDocument(candidate);
        var exported = PreviewDxfExporter.Export(rings, toleranceMm);
        PreviewDxfRoundTripVerifier.Verify(rings, exported, toleranceMm);
        return new DuplicateLineRepair(candidate, source.Shapes.Count, changes);
    }

    /// <summary>Read-only location evidence. Does not verify whether repair is possible.</summary>
    public static IReadOnlyList<DuplicateLineChange> FindExactDuplicates(DxfImportResult source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.ReadAudit is not { DiagnosticOnly: false } audit ||
            audit.PreviewEntities != source.Shapes.Count || source.InsUnits != 4 ||
            source.Shapes.Count > 1000)
            return [];

        var seen = new Dictionary<(string, Point2, Point2), (int Number, DxfLine Line)>();
        var changes = new List<DuplicateLineChange>();
        for (int i = 0; i < source.Shapes.Count; i++)
        {
            if (source.Shapes[i] is not DxfLine line || !ValidLine(line))
                continue;
            var (a, b) = (line.Start, line.End);
            if (seen.TryGetValue((line.Layer, a, b), out var first) ||
                seen.TryGetValue((line.Layer, b, a), out first))
            {
                changes.Add(new(i + 1, line, first.Number, first.Line));
                continue;
            }
            seen.Add((line.Layer, a, b), (i + 1, line));
        }
        return changes.AsReadOnly();
    }

    private static bool ValidLine(DxfLine line) =>
        double.IsFinite(line.Start.X) && double.IsFinite(line.Start.Y) &&
        double.IsFinite(line.End.X) && double.IsFinite(line.End.Y) && line.Start != line.End;
}
