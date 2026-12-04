namespace AICutPro.Core;

public sealed record DxfVirtualContourFrame(int RingIndex, int? ParentIndex, int Depth,
    IReadOnlyList<PreviewPoint> Polyline, double LengthMm, int CopyNumber = 1)
{
    public bool IsMaterialBoundary => Depth % 2 == 0;
}

public sealed record DxfDisplayCopy(int Number, double MinX, double MinY, double MaxX, double MaxY);

public sealed record DxfDisplayCopyLayout(IReadOnlyList<DxfDisplayCopy> Copies, double MarginAndGapMm);

public sealed record DxfVirtualContourResult(IReadOnlyList<DxfVirtualContourFrame> Frames,
    double NetAreaMm2, IReadOnlyList<string> Issues, DxfDisplayCopyLayout? CopyLayout = null)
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
    private const double DisplayClearanceMm = 5;
    public const int MaxDisplayCopies = 25;
    private const double ScreenChordErrorMm = 0.1;

    public static DxfVirtualContourResult Build(DxfImportResult document, Sheet sheet, double toleranceMm = 0.01) =>
        BuildScreen(document, sheet, toleranceMm, null);

    /// <summary>
    /// Fit repeated, unrotated copies of the entire drawing in display rows.
    /// The fixed clearance is screen-only, with no CAM or process interpretation.
    /// A failed fit never emits partial rows.
    /// </summary>
    public static DxfVirtualContourResult BuildCopies(DxfImportResult document, Sheet sheet,
        int copies, double toleranceMm = 0.01)
    {
        if (copies is < 1 or > MaxDisplayCopies)
            return Refuse($"Для раскладки укажите число копий от 1 до {MaxDisplayCopies}.");
        return BuildScreen(document, sheet, toleranceMm, copies);
    }

    private static DxfVirtualContourResult BuildScreen(DxfImportResult document, Sheet sheet,
        double toleranceMm, int? copies)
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
        var bounds = paths.Select(PreviewContourBounds.Measure).ToArray();
        foreach (var ring in topology.Rings)
        {
            var box = bounds[ring.Index];
            if (!box.IsValid)
                return Refuse($"Контур {ring.Index + 1}: {string.Join("; ", box.Issues)}");
            if (copies is null && (box.MinX < 0 || box.MinY < 0 ||
                box.MaxX > sheet.WidthMm || box.MaxY > sheet.HeightMm))
                return Refuse($"Контур {ring.Index + 1} выходит за границы листа.");
        }
        var copyCount = copies ?? 1;
        var sourceX = bounds.Min(b => b.MinX);
        var sourceY = bounds.Min(b => b.MinY);
        DxfDisplayCopyLayout? layout = null;
        if (copies is not null)
        {
            var width = bounds.Max(b => b.MaxX) - sourceX;
            var height = bounds.Max(b => b.MaxY) - sourceY;
            const double gap = DisplayClearanceMm;
            var rightLimit = sheet.WidthMm - gap;
            var topLimit = sheet.HeightMm - gap;
            if (width <= 0 || height <= 0 || gap + width > rightLimit || gap + height > topLimit)
                return Refuse("Габариты чертежа с полями не помещаются на листе.");
            var boxes = new List<DxfDisplayCopy>(copyCount);
            double x = gap, y = gap;
            for (var i = 1; i <= copyCount; i++)
            {
                if (x + width > rightLimit)
                {
                    x = gap;
                    y = boxes[^1].MaxY + gap;
                }
                if (y + height > topLimit)
                    return Refuse($"Запрошенные копии ({copyCount}) не помещаются на листе с полями и зазорами {gap:0} мм.");
                boxes.Add(new(i, x, y, x + width, y + height));
                x = boxes[^1].MaxX + gap;
            }
            layout = new(boxes.AsReadOnly(), gap);
        }

        var frames = new List<DxfVirtualContourFrame>(paths.Count);
        var pointCount = 0;
        var sourcePointBudget = MaxPoints / copyCount;
        foreach (var ring in topology.Rings.OrderByDescending(r => r.Depth).ThenBy(r => r.Index))
        {
            var remaining = sourcePointBudget - pointCount;
            if (remaining < 2)
                return Refuse("Чертёж превышает лимит точек экранного предпросмотра.");
            var sampled = VirtualToolpath.Sample(paths[ring.Index], ScreenChordErrorMm, toleranceMm, remaining);
            if (!sampled.IsValidForPreview)
                return Refuse($"Контур {ring.Index + 1}: {string.Join("; ", sampled.Warnings)}");
            pointCount += sampled.Points.Count;
            frames.Add(new(ring.Index, ring.ParentIndex, ring.Depth,
                Array.AsReadOnly(sampled.Points.ToArray()), sampled.LengthMm));
        }
        if (layout is null)
            return new(frames.AsReadOnly(), topology.NetAreaMm2, []);
        var placed = new List<DxfVirtualContourFrame>(frames.Count * copyCount);
        foreach (var copy in layout.Copies)
        foreach (var frame in frames)
        {
            var points = frame.Polyline.Select(p => new PreviewPoint(
                (p.X - sourceX) + copy.MinX, (p.Y - sourceY) + copy.MinY)).ToArray();
            placed.Add(frame with { CopyNumber = copy.Number, Polyline = Array.AsReadOnly(points) });
        }
        return new(placed.AsReadOnly(), topology.NetAreaMm2 * copyCount, [], layout);
    }

    private static DxfVirtualContourResult Refuse(string reason) => new([], 0, [reason]);
}
