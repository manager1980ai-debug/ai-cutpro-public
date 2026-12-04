namespace AICutPro.Core;

public sealed record DxfVirtualContourFrame(int RingIndex, int? ParentIndex, int Depth,
    IReadOnlyList<PreviewPoint> Polyline, double LengthMm, int CopyNumber = 1, int SourceNumber = 1)
{
    public bool IsMaterialBoundary => Depth % 2 == 0;
}

public sealed record DxfDisplayCopy(int Number, double MinX, double MinY, double MaxX, double MaxY,
    int SourceNumber = 1);

public sealed record DxfDisplayInput(string Name, DxfImportResult Document, int Quantity = 1);

public sealed record DxfDisplayCopyLayout(IReadOnlyList<DxfDisplayCopy> Copies, double MarginAndGapMm,
    IReadOnlyList<string>? SourceNames = null);

public sealed record DxfVirtualContourResult(IReadOnlyList<DxfVirtualContourFrame> Frames,
    double NetAreaMm2, IReadOnlyList<string> Issues, DxfDisplayCopyLayout? CopyLayout = null)
{
    public bool IsReadyForDisplay => Frames.Count > 0 && Issues.Count == 0;
    public bool CanStartMachine => false;
}

/// <summary>Analytically checked, read-only screen polylines. Display order is not manufacturing order.</summary>
public static class DxfVirtualContourPreview
{
    private const int MaxPoints = 200_000;
    private const double DisplayClearanceMm = 5;
    public const int MaxDisplayCopies = 25;
    public const int MaxDisplaySources = 8;
    private const double ScreenChordErrorMm = 0.1;

    private sealed record Prepared(IReadOnlyList<PreviewPath> Paths, PreviewTopologyResult Topology,
        IReadOnlyList<PreviewContourBoundsResult> Bounds)
    {
        public double MinX => Bounds.Min(b => b.MinX);
        public double MinY => Bounds.Min(b => b.MinY);
        public double Width => Bounds.Max(b => b.MaxX) - MinX;
        public double Height => Bounds.Max(b => b.MaxY) - MinY;
    }

    public static DxfVirtualContourResult Build(DxfImportResult document, Sheet sheet, double toleranceMm = 0.01)
    {
        if (!ValidSheet(sheet, toleranceMm))
            return Refuse("Размер листа для предпросмотра не подтверждён.");
        try
        {
            var source = Prepare(document, toleranceMm);
            // Use analytic extrema, not the sampled polyline, for sheet limits.
            foreach (var ring in source.Topology.Rings)
            {
                var box = source.Bounds[ring.Index];
                if (box.MinX < 0 || box.MinY < 0 || box.MaxX > sheet.WidthMm || box.MaxY > sheet.HeightMm)
                    return Refuse($"Контур {ring.Index + 1} выходит за границы листа.");
            }
            return new(Sample(source, toleranceMm, MaxPoints).AsReadOnly(), source.Topology.NetAreaMm2, []);
        }
        catch (FormatException error) { return Refuse(error.Message); }
    }

    public static DxfVirtualContourResult BuildCopies(DxfImportResult document, Sheet sheet,
        int copies, double toleranceMm = 0.01)
    {
        if (copies is < 1 or > MaxDisplayCopies)
            return Refuse($"Для раскладки укажите число копий от 1 до {MaxDisplayCopies}.");
        return BuildPlaced([new("", document, copies)], sheet, toleranceMm, false);
    }

    /// <summary>
    /// Place whole drawings using unrotated envelope rows, all or nothing.
    /// No leads, common edges, methods of cutting, motion or machine output.
    /// </summary>
    public static DxfVirtualContourResult BuildBatch(IReadOnlyList<DxfDisplayInput> inputs, Sheet sheet,
        double toleranceMm = 0.01)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count is < 2 or > MaxDisplaySources)
            return Refuse($"Выберите от 2 до {MaxDisplaySources} чертежей.");
        return BuildPlaced(inputs, sheet, toleranceMm, true);
    }

    private static DxfVirtualContourResult BuildPlaced(IReadOnlyList<DxfDisplayInput> inputs, Sheet sheet,
        double toleranceMm, bool batch)
    {
        if (!ValidSheet(sheet, toleranceMm))
            return Refuse("Размер листа для предпросмотра не подтверждён.");
        if (inputs.Any(input => input.Quantity is < 1 or > MaxDisplayCopies) ||
            inputs.Sum(input => input.Quantity) > MaxDisplayCopies)
            return Refuse($"В экранной раскладке допускается от 1 до {MaxDisplayCopies} копий всего.");

        var sources = new Prepared[inputs.Count];
        var names = inputs.Select((input, i) => ScreenName(input.Name, i + 1)).ToArray();
        DxfVirtualContourResult SourceError(int i, string problem) =>
            Refuse(batch ? $"Чертёж №{i + 1} ({names[i]}): {problem}" : problem);
        for (var i = 0; i < inputs.Count; i++)
        {
            try { sources[i] = Prepare(inputs[i].Document, toleranceMm); }
            catch (FormatException error) { return SourceError(i, error.Message); }
        }

        const double gap = DisplayClearanceMm;
        var rightLimit = sheet.WidthMm - gap;
        var topLimit = sheet.HeightMm - gap;
        var placements = new List<DxfDisplayCopy>();
        double x = gap, y = gap, rowHeight = 0;
        for (var i = 0; i < inputs.Count; i++)
        {
            var width = sources[i].Width;
            var height = sources[i].Height;
            if (width <= 0 || height <= 0 || gap + width > rightLimit || gap + height > topLimit)
                return SourceError(i, "Габариты чертежа с полями не помещаются на листе.");
            for (var n = 0; n < inputs[i].Quantity; n++)
            {
                if (x + width > rightLimit)
                {
                    x = gap;
                    y += rowHeight + gap;
                    rowHeight = 0;
                }
                if (y + height > topLimit)
                    return SourceError(i, batch ? "Все чертежи не помещаются в текущей экранной раскладке."
                        : $"Запрошенные копии ({inputs[i].Quantity}) не помещаются на листе с полями и зазорами {gap:0} мм.");
                placements.Add(new(placements.Count + 1, x, y, x + width, y + height, i + 1));
                x = placements[^1].MaxX + gap;
                rowHeight = Math.Max(rowHeight, height);
            }
        }

        var frames = new List<DxfVirtualContourFrame>();
        var pointBudget = MaxPoints;
        var totalArea = 0d;
        for (var i = 0; i < sources.Length; i++)
        {
            var source = sources[i];
            var sourceX = source.MinX;
            var sourceY = source.MinY;
            List<DxfVirtualContourFrame> sampled;
            try { sampled = Sample(source, toleranceMm, pointBudget / inputs[i].Quantity); }
            catch (FormatException error) { return SourceError(i, error.Message); }

            pointBudget -= sampled.Sum(f => f.Polyline.Count) * inputs[i].Quantity;
            totalArea += source.Topology.NetAreaMm2 * inputs[i].Quantity;
            foreach (var copy in placements.Where(p => p.SourceNumber == i + 1))
            foreach (var frame in sampled)
            {
                var points = frame.Polyline.Select(p => new PreviewPoint(
                    (p.X - sourceX) + copy.MinX, (p.Y - sourceY) + copy.MinY)).ToArray();
                frames.Add(frame with
                {
                    CopyNumber = copy.Number, SourceNumber = i + 1, Polyline = Array.AsReadOnly(points)
                });
            }
        }
        return new(frames.AsReadOnly(), totalArea, [], new(placements.AsReadOnly(), gap,
            batch ? Array.AsReadOnly(names) : null));
    }

    private static Prepared Prepare(DxfImportResult document, double toleranceMm)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.ReadAudit is not { DiagnosticOnly: false } audit ||
            audit.PreviewEntities != document.Shapes.Count)
            throw new FormatException("Полное чтение DXF не подтверждено; экранный маршрут недоступен.");
        var (paths, topology) = PreviewDxfExporter.ValidateDocumentWithTopology(document, toleranceMm);
        var bounds = paths.Select(PreviewContourBounds.Measure).ToArray();
        foreach (var ring in topology.Rings)
            if (!bounds[ring.Index].IsValid)
                throw new FormatException($"Контур {ring.Index + 1}: {string.Join("; ", bounds[ring.Index].Issues)}");
        return new(paths, topology, bounds);
    }

    private static List<DxfVirtualContourFrame> Sample(Prepared source, double toleranceMm, int pointBudget)
    {
        var frames = new List<DxfVirtualContourFrame>(source.Paths.Count);
        foreach (var ring in source.Topology.Rings.OrderByDescending(r => r.Depth).ThenBy(r => r.Index))
        {
            if (pointBudget < 2)
                throw new FormatException("Чертёж превышает лимит точек экранного предпросмотра.");
            var sampled = VirtualToolpath.Sample(source.Paths[ring.Index], ScreenChordErrorMm, toleranceMm, pointBudget);
            if (!sampled.IsValidForPreview)
                throw new FormatException($"Контур {ring.Index + 1}: {string.Join("; ", sampled.Warnings)}");
            pointBudget -= sampled.Points.Count;
            frames.Add(new(ring.Index, ring.ParentIndex, ring.Depth,
                Array.AsReadOnly(sampled.Points.ToArray()), sampled.LengthMm));
        }
        return frames;
    }

    private static string ScreenName(string name, int number)
    {
        var text = new string(name.Where(c => !char.IsControl(c) && !char.IsSurrogate(c) &&
            char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).Take(45).ToArray()).Trim();
        return text.Length == 0 ? $"DXF {number}" : text;
    }

    private static bool ValidSheet(Sheet sheet, double toleranceMm)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        if (!double.IsFinite(toleranceMm) || toleranceMm is < 0.0001 or > 1)
            throw new ArgumentOutOfRangeException(nameof(toleranceMm));
        return double.IsFinite(sheet.WidthMm) && double.IsFinite(sheet.HeightMm) &&
            sheet.WidthMm is > 0 and <= 1_000_000 && sheet.HeightMm is > 0 and <= 1_000_000;
    }

    private static DxfVirtualContourResult Refuse(string reason) => new([], 0, [reason]);
}
