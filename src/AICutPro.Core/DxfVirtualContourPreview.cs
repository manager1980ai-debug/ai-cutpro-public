namespace AICutPro.Core;

public sealed record DxfVirtualContourFrame(int RingIndex, int? ParentIndex, int Depth,
    IReadOnlyList<PreviewPoint> Polyline, double LengthMm)
{
    public bool IsMaterialBoundary => Depth % 2 == 0;
}

public sealed record DxfVirtualContourResult(IReadOnlyList<DxfVirtualContourFrame> Frames,
    double NetAreaMm2, IReadOnlyList<string> Issues)
{
    public bool IsReadyForDisplay => Frames.Count > 0 && Issues.Count == 0;
    public bool CanStartMachine => false;
}

/// <summary>
/// Connects fully read, analytically checked DXF to separate screen polylines.
/// Does not create leads, links between rings, offsets, motion, or machine output.
/// Display sequence is deepest rings first and is not manufacturing order.
/// </summary>
public static class DxfVirtualContourPreview
{
    private const int MaxPoints = 200_000;
    private const double ScreenChordErrorMm = 0.1;

    public static DxfVirtualContourResult Build(DxfImportResult document, Sheet sheet, double toleranceMm = 0.01)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(sheet);
        if (!double.IsFinite(toleranceMm) || toleranceMm is < 0.0001 or > 1)
            throw new ArgumentOutOfRangeException(nameof(toleranceMm));
        if (!double.IsFinite(sheet.WidthMm) || !double.IsFinite(sheet.HeightMm) ||
            sheet.WidthMm is <= 0 or > 1_000_000 || sheet.HeightMm is <= 0 or > 1_000_000)
            return Refuse("Размер листа для предпросмотра не подтверждён.");
        if (document.ReadAudit is not { DiagnosticOnly: false } audit ||
            audit.PreviewEntities != document.Shapes.Count)
            return Refuse("Полное чтение DXF не подтверждено; экранный маршрут недоступен.");

        IReadOnlyList<PreviewPath> paths;
        PreviewTopologyResult topology;
        try
        {
            (paths, topology) = PreviewDxfExporter.ValidateDocumentWithTopology(document, toleranceMm);
        }
        catch (FormatException error)
        {
            return Refuse(error.Message);
        }

        // Check the whole drawing before producing even the first frame.
        // Use the analytic extrema, not the sampled polyline, for sheet limits.
        foreach (var ring in topology.Rings)
        {
            var bounds = PreviewContourBounds.Measure(paths[ring.Index]);
            if (!bounds.IsValid)
                return Refuse($"Контур {ring.Index + 1}: {string.Join("; ", bounds.Issues)}");
            if (bounds.MinX < 0 || bounds.MinY < 0 ||
                bounds.MaxX > sheet.WidthMm || bounds.MaxY > sheet.HeightMm)
                return Refuse($"Контур {ring.Index + 1} выходит за границы листа.");
        }

        var frames = new List<DxfVirtualContourFrame>(paths.Count);
        var pointCount = 0;
        foreach (var ring in topology.Rings.OrderByDescending(r => r.Depth).ThenBy(r => r.Index))
        {
            var remaining = MaxPoints - pointCount;
            if (remaining < 2)
                return Refuse("Чертёж превышает лимит точек экранного предпросмотра.");
            var sampled = VirtualToolpath.Sample(paths[ring.Index], ScreenChordErrorMm, toleranceMm, remaining);
            if (!sampled.IsValidForPreview)
                return Refuse($"Контур {ring.Index + 1}: {string.Join("; ", sampled.Warnings)}");
            pointCount += sampled.Points.Count;
            frames.Add(new(ring.Index, ring.ParentIndex, ring.Depth,
                Array.AsReadOnly(sampled.Points.ToArray()), sampled.LengthMm));
        }
        return new(frames.AsReadOnly(), topology.NetAreaMm2, []);

        static DxfVirtualContourResult Refuse(string reason) => new([], 0, [reason]);
    }
}
