namespace AICutPro.Core;

public sealed record DxfVirtualContourFrame(int RingIndex, int? ParentIndex, int Depth,
    IReadOnlyList<PreviewPoint> Polyline, double LengthMm, int CopyNumber = 1, int SourceNumber = 1,
    double? ExactRoundCutoutDiameterMm = null)
{
    public bool IsMaterialBoundary => Depth % 2 == 0;
    public PreviewPoint? ExactRoundCutoutCenter { get; init; }
    internal DxfScreenOutlineDistance? RoundCutoutOutline { get; init; }
}

public sealed record DxfDisplayCopy(int Number, double MinX, double MinY, double MaxX, double MaxY,
    int SourceNumber = 1, bool QuarterTurn = false);

public sealed record DxfDisplayInput(string Name, DxfImportResult Document, int Quantity = 1)
{
    /// <summary>Keep every copy in its original orientation even if the batch permits rotation.</summary>
    public bool KeepSourceOrientation { get; init; }
}

public sealed record DxfDisplayCopyLayout(IReadOnlyList<DxfDisplayCopy> Copies, double MarginAndGapMm,
    IReadOnlyList<string>? SourceNames = null, bool HeightReordered = false, bool FreeRectanglesFallback = false);

/// <summary>Geometric screen metrics only; excluded area is not a reusable offcut estimate.</summary>
public sealed record DxfDisplaySheetMetrics(double SheetAreaMm2, double PartAreaPercent,
    double SpanWidthMm, double SpanHeightMm);

public sealed record DxfVirtualContourResult(IReadOnlyList<DxfVirtualContourFrame> Frames,
    double NetAreaMm2, IReadOnlyList<string> Issues, DxfDisplayCopyLayout? CopyLayout = null,
    DxfDisplaySheetMetrics? SheetMetrics = null)
{
    public bool IsReadyForDisplay => Frames.Count > 0 && Issues.Count == 0;
    public bool CanStartMachine => false;
}

public sealed record DxfDisplayDiameterGroup(double DiameterMm, int Count);

/// <summary>Analytic circle in the virtual sheet frame, not a work or machine coordinate.</summary>
public sealed record DxfDisplayRoundCutout(int RingNumber, double DiameterMm, PreviewPoint SheetCenter)
{
    internal DxfScreenOutlineDistance? SourceOutline { get; init; }
    public double? GapToEnclosingOutlineMm => SourceOutline?.GapFromCircle(DiameterMm / 2);
}

public sealed record DxfDisplaySelection(DxfDisplayCopy Copy, string? SourceName,
    int MaterialBoundaries, int Cutouts)
{
    public IReadOnlyList<DxfDisplayDiameterGroup> RoundCutoutGroups { get; init; } = [];
    public IReadOnlyList<DxfDisplayRoundCutout> RoundCutouts { get; init; } = [];

    public double? CenterDistanceMm(int firstRingNumber, int secondRingNumber)
    {
        if (firstRingNumber == secondRingNumber) return null;
        var first = RoundCutouts.FirstOrDefault(cutout => cutout.RingNumber == firstRingNumber);
        var second = RoundCutouts.FirstOrDefault(cutout => cutout.RingNumber == secondRingNumber);
        if (first is null || second is null) return null;
        var distance = double.Hypot(first.SheetCenter.X - second.SheetCenter.X,
            first.SheetCenter.Y - second.SheetCenter.Y);
        return double.IsFinite(distance) ? distance : null;
    }

    public int OtherCutouts => Cutouts - RoundCutoutGroups.Sum(group => group.Count);
}

/// <summary>Selects screen geometry only; nothing is changed or exported.</summary>
public static class DxfDisplayInspection
{
    public static DxfDisplaySelection? Find(DxfVirtualContourResult preview, PreviewPoint location, int visibleCount)
    {
        if (!preview.IsReadyForDisplay || visibleCount != preview.Frames.Count ||
            preview.CopyLayout is not { } layout || !double.IsFinite(location.X) || !double.IsFinite(location.Y))
            return null;
        var copy = layout.Copies.FirstOrDefault(b => location.X >= b.MinX && location.X <= b.MaxX &&
            location.Y >= b.MinY && location.Y <= b.MaxY);
        if (copy is null) return null;
        var rings = preview.Frames.Where(frame => frame.CopyNumber == copy.Number &&
            frame.SourceNumber == copy.SourceNumber).ToArray();
        // XOR across nested visible rings: a point in a hole is not on material,
        // and a material island inside a hole is selectable again.
        if (rings.Count(r => Contains(r.Polyline, location)) % 2 == 0) return null;
        return Describe(layout, copy, rings);
    }

    /// <summary>Selects a numbered copy without approximating a point on screen.</summary>
    public static DxfDisplaySelection? FindCopy(DxfVirtualContourResult preview, int copyNumber, int visibleCount)
    {
        if (!preview.IsReadyForDisplay || visibleCount != preview.Frames.Count ||
            preview.CopyLayout is not { } layout)
            return null;
        var copy = layout.Copies.FirstOrDefault(b => b.Number == copyNumber);
        if (copy is null) return null;
        var rings = preview.Frames.Where(frame => frame.CopyNumber == copy.Number &&
            frame.SourceNumber == copy.SourceNumber).ToArray();
        return rings.Length == 0 ? null : Describe(layout, copy, rings);
    }

    private static DxfDisplaySelection Describe(DxfDisplayCopyLayout layout, DxfDisplayCopy copy,
        DxfVirtualContourFrame[] rings)
    {
        var source = layout.SourceNames is { } names && copy.SourceNumber >= 1 && copy.SourceNumber <= names.Count
            ? names[copy.SourceNumber - 1] : null;
        var roundGroups = rings.Where(r => !r.IsMaterialBoundary && r.ExactRoundCutoutDiameterMm.HasValue)
            .GroupBy(r => r.ExactRoundCutoutDiameterMm!.Value).OrderBy(g => g.Key)
            .Select(g => new DxfDisplayDiameterGroup(g.Key, g.Count())).ToArray();
        var roundCutouts = rings.Where(r => !r.IsMaterialBoundary &&
                r.ExactRoundCutoutCenter.HasValue && r.ExactRoundCutoutDiameterMm.HasValue)
            .OrderBy(r => r.RingIndex).Select(r => new DxfDisplayRoundCutout(r.RingIndex + 1,
                r.ExactRoundCutoutDiameterMm!.Value, r.ExactRoundCutoutCenter!.Value)
                { SourceOutline = r.RoundCutoutOutline }).ToArray();
        return new(copy, source, rings.Count(r => r.IsMaterialBoundary), rings.Count(r => !r.IsMaterialBoundary))
        {
            RoundCutoutGroups = Array.AsReadOnly(roundGroups),
            RoundCutouts = Array.AsReadOnly(roundCutouts)
        };
    }

    private static bool Contains(IReadOnlyList<PreviewPoint> polygon, PreviewPoint point)
    {
        if (polygon.Count < 3) return false;
        var inside = false;
        for (var i = 0; i < polygon.Count; i++)
        {
            var a = polygon[i];
            var b = polygon[i == 0 ? polygon.Count - 1 : i - 1];
            if ((a.Y > point.Y) != (b.Y > point.Y) &&
                point.X < a.X + ((point.Y - a.Y) / (b.Y - a.Y)) * (b.X - a.X))
                inside = !inside;
        }
        return inside;
    }
}

/// <summary>Analytically checked, read-only screen polylines. Display order is not manufacturing order.</summary>
public static class DxfVirtualContourPreview
{
    private const int MaxPoints = 200_000;
    public const int DefaultDisplayClearanceMm = 5;
    public const int MinDisplayClearanceMm = 1;
    public const int MaxDisplayClearanceMm = 100;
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
        int copies, double toleranceMm = 0.01, bool allowQuarterTurn = false,
        int clearanceMm = DefaultDisplayClearanceMm)
    {
        if (copies is < 1 or > MaxDisplayCopies)
            return Refuse($"Для раскладки укажите число копий от 1 до {MaxDisplayCopies}.");
        return BuildPlaced([new("", document, copies)], sheet, toleranceMm, false, allowQuarterTurn, clearanceMm);
    }

    /// <summary>
    /// Place whole drawings in envelope rows, optionally trying a 90° screen fallback.
    /// No leads, common edges, methods of cutting, motion or machine output.
    /// </summary>
    public static DxfVirtualContourResult BuildBatch(IReadOnlyList<DxfDisplayInput> inputs, Sheet sheet,
        double toleranceMm = 0.01, bool allowQuarterTurn = false,
        int clearanceMm = DefaultDisplayClearanceMm)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count is < 2 or > MaxDisplaySources)
            return Refuse($"Выберите от 2 до {MaxDisplaySources} чертежей.");
        return BuildPlaced(inputs, sheet, toleranceMm, true, allowQuarterTurn, clearanceMm);
    }

    private static DxfVirtualContourResult BuildPlaced(IReadOnlyList<DxfDisplayInput> inputs, Sheet sheet,
        double toleranceMm, bool batch, bool allowQuarterTurn, int clearanceMm)
    {
        if (!ValidSheet(sheet, toleranceMm))
            return Refuse("Размер листа для предпросмотра не подтверждён.");
        if (clearanceMm is < MinDisplayClearanceMm or > MaxDisplayClearanceMm)
            return Refuse($"Укажите целые экранные поля и зазоры от {MinDisplayClearanceMm} до {MaxDisplayClearanceMm} мм.");
        if (inputs.Any(input => input.Quantity is < 1 or > MaxDisplayCopies) ||
            inputs.Sum(input => input.Quantity) > MaxDisplayCopies)
            return Refuse($"В экранной раскладке допускается от 1 до {MaxDisplayCopies} копий всего.");

        var sources = new Prepared[inputs.Count];
        var turnAllowed = inputs.Select(input => allowQuarterTurn && !input.KeepSourceOrientation).ToArray();
        var hasRotatableSource = turnAllowed.Any(allowed => allowed);
        var names = inputs.Select((input, i) => ScreenName(input.Name, i + 1)).ToArray();
        DxfVirtualContourResult SourceError(int i, string problem) =>
            Refuse(batch ? $"Чертёж №{i + 1} ({names[i]}): {problem}" : problem);
        for (var i = 0; i < inputs.Count; i++)
        {
            try { sources[i] = Prepare(inputs[i].Document, toleranceMm); }
            catch (FormatException error) { return SourceError(i, error.Message); }
        }

        double gap = clearanceMm;
        var rightLimit = sheet.WidthMm - gap;
        var topLimit = sheet.HeightMm - gap;
        var originalOrder = inputs.SelectMany((input, i) => Enumerable.Repeat(i, input.Quantity))
            .Select((source, i) => (Source: source, Number: i + 1)).ToArray();
        (List<DxfDisplayCopy> Copies, int ErrorIndex, string? Error) Place(
            (int Source, int Number)[] order, bool mayTurn)
        {
            var copies = new List<DxfDisplayCopy>();
            double x = gap, y = gap, rowHeight = 0;
            foreach (var job in order)
            {
                var i = job.Source;
                var mayTurnSource = mayTurn && turnAllowed[i];
                var width = sources[i].Width;
                var height = sources[i].Height;
                bool FitsAt(double left, double bottom, double w, double h) =>
                    left + w <= rightLimit && bottom + h <= topLimit;
                if (width <= 0 || height <= 0 ||
                    (!FitsAt(gap, gap, width, height) && !(mayTurnSource && FitsAt(gap, gap, height, width))))
                    return (copies, i, "Габариты чертежа с полями не помещаются на листе.");
                bool Choose(out bool turned)
                {
                    turned = false;
                    if (FitsAt(x, y, width, height))
                        return true;
                    turned = mayTurnSource && FitsAt(x, y, height, width);
                    return turned;
                }
                if (!Choose(out var turn))
                {
                    x = gap;
                    y += rowHeight + gap;
                    rowHeight = 0;
                    if (!Choose(out turn))
                        return (copies, i, batch ? "Все чертежи не помещаются в текущей экранной раскладке."
                            : $"Запрошенные копии ({inputs[i].Quantity}) не помещаются на листе с полями и зазорами {gap:0} мм.");
                }
                var w = turn ? height : width;
                var h = turn ? width : height;
                copies.Add(new(job.Number, x, y, x + w, y + h, i + 1, turn));
                x = copies[^1].MaxX + gap;
                rowHeight = Math.Max(rowHeight, h);
            }
            return (copies, -1, null);
        }

        // Preserve the original arrangement when it works. Otherwise a batch
        // may try tall parts together, leaving identity and playback order
        // fixed. A failed trial is never exposed.
        var attempt = Place(originalOrder, false);
        if (attempt.Error is not null && hasRotatableSource)
            attempt = Place(originalOrder, true);
        bool heightReordered = false;
        if (attempt.Error is not null && batch)
        {
            var byHeight = originalOrder.OrderByDescending(job => sources[job.Source].Height)
                .ThenByDescending(job => sources[job.Source].Width).ThenBy(job => job.Number).ToArray();
            if (!byHeight.SequenceEqual(originalOrder))
            {
                var backup = Place(byHeight, false);
                if (backup.Error is not null && hasRotatableSource)
                    backup = Place(byHeight, true);
                if (backup.Error is null)
                {
                    attempt = backup;
                    heightReordered = true;
                }
            }
        }
        bool freeRectangles = false;
        if (attempt.Error is not null && batch)
        {
            var byArea = originalOrder.OrderByDescending(job => sources[job.Source].Width * sources[job.Source].Height)
                .ThenByDescending(job => Math.Max(sources[job.Source].Width, sources[job.Source].Height))
                .ThenBy(job => job.Number).ToArray();
            List<DxfDisplayCopy>? fallback = null;
            // Keep the existing arrangements when they work. Only then try
            // bounded free-rectangle splits; first all attempts without a turn.
            foreach (var rotate in hasRotatableSource ? new[] { false, true } : new[] { false })
            {
                foreach (var splitVertically in new[] { true, false })
                {
                    fallback = PlaceInFreeRectangles(sources, byArea, sheet, gap, rotate, splitVertically, turnAllowed);
                    if (fallback is not null) break;
                }
                if (fallback is not null) break;
            }
            if (fallback is not null)
            {
                attempt = (fallback, -1, null);
                freeRectangles = true;
            }
        }
        if (attempt.Error is { } problem)
            return SourceError(attempt.ErrorIndex, problem);
        var placements = attempt.Copies.OrderBy(copy => copy.Number).ToList();
        if (placements.Any(copy => copy.QuarterTurn && !turnAllowed[copy.SourceNumber - 1]))
            return Refuse("Экранная раскладка нарушает ограничение ориентации исходника.");

        var frames = new List<DxfVirtualContourFrame>();
        var pointBudget = MaxPoints;
        var totalArea = 0d;
        for (var i = 0; i < sources.Length; i++)
        {
            var source = sources[i];
            var sourceX = source.MinX;
            var sourceY = source.MinY;
            var sourceTop = source.Bounds.Max(box => box.MaxY);
            List<DxfVirtualContourFrame> sampled;
            try { sampled = Sample(source, toleranceMm, pointBudget / inputs[i].Quantity); }
            catch (FormatException error) { return SourceError(i, error.Message); }

            pointBudget -= sampled.Sum(f => f.Polyline.Count) * inputs[i].Quantity;
            totalArea += source.Topology.NetAreaMm2 * inputs[i].Quantity;
            foreach (var copy in placements.Where(p => p.SourceNumber == i + 1))
            foreach (var frame in sampled)
            {
                PreviewPoint ToSheet(PreviewPoint p) => copy.QuarterTurn
                    ? new((sourceTop - p.Y) + copy.MinX, (p.X - sourceX) + copy.MinY)
                    : new((p.X - sourceX) + copy.MinX, (p.Y - sourceY) + copy.MinY);
                var points = frame.Polyline.Select(ToSheet).ToArray();
                frames.Add(frame with
                {
                    CopyNumber = copy.Number, SourceNumber = i + 1, Polyline = Array.AsReadOnly(points),
                    ExactRoundCutoutCenter = frame.ExactRoundCutoutCenter is { } center ? ToSheet(center) : null
                });
            }
        }
        var sheetArea = sheet.WidthMm * sheet.HeightMm;
        var metrics = new DxfDisplaySheetMetrics(sheetArea, 100 * (totalArea / sheetArea),
            placements.Max(p => p.MaxX) - placements.Min(p => p.MinX),
            placements.Max(p => p.MaxY) - placements.Min(p => p.MinY));
        return new(frames.AsReadOnly(), totalArea, [], new(placements.AsReadOnly(), gap,
            batch ? Array.AsReadOnly(names) : null, heightReordered, freeRectangles), metrics);
    }

    private readonly record struct FreeRectangle(double X, double Y, double Right, double Top)
    {
        public double Width => Right - X;
        public double Height => Top - Y;
    }

    private static List<DxfDisplayCopy>? PlaceInFreeRectangles(Prepared[] sources,
        (int Source, int Number)[] jobs, Sheet sheet, double gap, bool allowTurn, bool splitVertically,
        IReadOnlyList<bool> turnAllowed)
    {
        // Add one trailing gap to each envelope. The virtual space reaches the
        // right/top sheet edges so the same gap also becomes the outer margin.
        var free = new List<FreeRectangle> { new(gap, gap, sheet.WidthMm, sheet.HeightMm) };
        var placed = new List<DxfDisplayCopy>();
        foreach (var job in jobs)
        {
            var source = sources[job.Source];
            var slot = -1;
            var turn = false;
            (double Y, double X, double Slack, int Turn) best = default;
            for (int i = 0; i < free.Count; i++)
            for (int rotate = 0; rotate <= (allowTurn && turnAllowed[job.Source] ? 1 : 0); rotate++)
            {
                var cell = free[i];
                var w = rotate == 0 ? source.Width : source.Height;
                var h = rotate == 0 ? source.Height : source.Width;
                if (w <= 0 || h <= 0 || cell.X + w + gap > cell.Right || cell.Y + h + gap > cell.Top)
                    continue;
                var score = (cell.Y, cell.X, Math.Min(cell.Width - w - gap, cell.Height - h - gap), rotate);
                if (slot < 0 || score.CompareTo(best) < 0)
                {
                    slot = i;
                    best = score;
                    turn = rotate == 1;
                }
            }
            if (slot < 0) return null;
            var chosen = free[slot];
            free.RemoveAt(slot);
            var copy = new DxfDisplayCopy(job.Number, chosen.X, chosen.Y,
                chosen.X + (turn ? source.Height : source.Width),
                chosen.Y + (turn ? source.Width : source.Height), job.Source + 1, turn);
            var right = copy.MaxX + gap;
            var top = copy.MaxY + gap;
            void Add(FreeRectangle cell)
            {
                if (cell.Width > gap && cell.Height > gap) free.Add(cell);
            }
            if (splitVertically)
            {
                Add(new(right, chosen.Y, chosen.Right, chosen.Top));
                Add(new(chosen.X, top, right, chosen.Top));
            }
            else
            {
                Add(new(right, chosen.Y, chosen.Right, top));
                Add(new(chosen.X, top, chosen.Right, chosen.Top));
            }
            placed.Add(copy);
        }

        // Recheck actual displayed envelopes without relying on the splitter.
        for (int i = 0; i < placed.Count; i++)
        {
            var a = placed[i];
            if (a.MinX < gap || a.MinY < gap || a.MaxX + gap > sheet.WidthMm || a.MaxY + gap > sheet.HeightMm)
                return null;
            for (int j = 0; j < i; j++)
            {
                var b = placed[j];
                if (!(a.MaxX + gap <= b.MinX || b.MaxX + gap <= a.MinX ||
                      a.MaxY + gap <= b.MinY || b.MaxY + gap <= a.MinY))
                    return null;
            }
        }
        return placed;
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
            var path = source.Paths[ring.Index];
            var sampled = VirtualToolpath.Sample(path, ScreenChordErrorMm, toleranceMm, pointBudget);
            if (!sampled.IsValidForPreview)
                throw new FormatException($"Контур {ring.Index + 1}: {string.Join("; ", sampled.Warnings)}");
            pointBudget -= sampled.Points.Count;
            var circle = ring.Depth % 2 == 1 ? ExactCircle(path) : null;
            frames.Add(new(ring.Index, ring.ParentIndex, ring.Depth,
                Array.AsReadOnly(sampled.Points.ToArray()), sampled.LengthMm,
                ExactRoundCutoutDiameterMm: circle?.DiameterMm)
            {
                ExactRoundCutoutCenter = circle?.Center,
                // The validated nesting parent is the immediately enclosing material contour.
                RoundCutoutOutline = circle is { } exact && ring.ParentIndex is { } parent
                    ? new(exact.Center, source.Paths[parent]) : null
            });
        }
        return frames;
    }

    internal static (double DiameterMm, PreviewPoint Center)? ExactCircle(PreviewPath path)
    {
        if (!path.Closed || path.Segments.Count == 0 || path.Segments[0] is not PreviewArc first)
            return null;
        double sweep = 0;
        foreach (var segment in path.Segments)
        {
            // Use exact analytic radii and centres, never a fit to screen chords.
            if (segment is not PreviewArc arc || arc.Center != first.Center || arc.RadiusMm != first.RadiusMm ||
                Math.Sign(arc.SweepDegrees) != Math.Sign(first.SweepDegrees))
                return null;
            sweep += arc.SweepDegrees;
        }
        // Only exact full turns in an already topology-checked ring are eligible.
        return Math.Abs(sweep) == 360 ? (2 * first.RadiusMm, first.Center) : null;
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
