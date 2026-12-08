namespace AICutPro.Core;

public sealed record RejectedCirclePlacement(int CircleNumber, DxfCircle Original,
    PreviewPoint RequestedCenter, double RequestedDiameterMm, int? ContactRingNumber)
{
    public string LocationRu => FormattableString.Invariant(
        $"Исходная CIRCLE №{CircleNumber}: центр ({Original.Center.X:G17}; {Original.Center.Y:G17}) мм, Ø{2 * Original.Radius:G17} мм. Предложено: центр ({RequestedCenter.X:G17}; {RequestedCenter.Y:G17}) мм, Ø{RequestedDiameterMm:G17} мм. Изменение не применено.");

    public string LocationEn => FormattableString.Invariant(
        $"Original CIRCLE #{CircleNumber}: center ({Original.Center.X:G17}; {Original.Center.Y:G17}) mm, Ø{2 * Original.Radius:G17} mm. Requested: center ({RequestedCenter.X:G17}; {RequestedCenter.Y:G17}) mm, Ø{RequestedDiameterMm:G17} mm. Change not applied.");

    public string ReasonEn => ContactRingNumber is int ring
        ? FormattableString.Invariant($"The proposed circle touches or crosses verified contour #{ring}. The contact point is not specified.")
        : "The proposed circle changes the ownership of a hole or nested contour.";

    public string ReasonRu => ContactRingNumber is int ring
        ? FormattableString.Invariant($"Предложенная окружность касается или пересекает проверенный контур №{ring}. Точка контакта не указана.")
        : "Предложенная окружность меняет принадлежность отверстия или вложенного контура.";
}

public sealed class CirclePlacementRejectedException(RejectedCirclePlacement placement, Exception? inner = null)
    : FormatException(placement.ReasonRu, inner)
{
    public RejectedCirclePlacement Placement { get; } = placement;
}

/// <summary>Drawing position of the lower left of the owning contour's exact bounds.</summary>
public readonly record struct PreviewHoleFrame(PreviewPoint Origin)
{
    public PreviewPoint ToLocal(PreviewPoint point) => new(point.X - Origin.X, point.Y - Origin.Y);
    public PreviewPoint ToDrawing(PreviewPoint point) => new(point.X + Origin.X, point.Y + Origin.Y);
}

/// <summary>
/// Edits one explicitly imported DXF CIRCLE representing a nested hole.
/// Fail-closed on unsupported DXF content, ambiguous circle identity,
/// topology changes and touching/crossing boundaries. Preview only.
/// </summary>
public static class PreviewCircleHoleEditor
{
    /// <summary>
    /// Adds an explicit circular void strictly within an existing material
    /// boundary. The resulting hole must be a new depth-one child of an
    /// existing outer part, never a cut through an island or an old hole.
    /// Geometry is preview only; no CAM or machine authorization.
    /// </summary>
    public static DxfImportResult AddHole(
        DxfImportResult document, PreviewPoint center,
        double diameterMm, double toleranceMm = 0.01)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!double.IsFinite(toleranceMm) || toleranceMm < 0.0001 || toleranceMm > 1)
            throw new ArgumentOutOfRangeException(nameof(toleranceMm));
        if (!double.IsFinite(center.X) || !double.IsFinite(center.Y) ||
            Math.Abs(center.X) > 1_000_000 || Math.Abs(center.Y) > 1_000_000 ||
            !double.IsFinite(diameterMm) || diameterMm <= 2 * toleranceMm ||
            diameterMm > 1_000_000)
            throw new FormatException("Invalid hole center or diameter.");
        var sourcePaths = PreviewDxfExporter.ValidateDocument(document, toleranceMm);
        var original = PreviewContourTopology.Analyze(sourcePaths, toleranceMm);
        if (!original.IsValid)
            throw new FormatException("Original contour topology is invalid.");
        if (document.Shapes.Count >= 10000)
            throw new FormatException("DXF entity count limit reached.");
        var newShape = new DxfCircle("HOLE",
            new Point2(center.X, center.Y), diameterMm / 2);
        var updated = document with {
            Shapes = document.Shapes.Concat(new DxfShape[] { newShape }).ToArray()
        };
        var afterPaths = PreviewDxfExporter.ValidateDocument(updated, toleranceMm);
        var after = PreviewContourTopology.Analyze(afterPaths, toleranceMm);
        if (!after.IsValid || after.Rings.Count != original.Rings.Count + 1)
            throw new FormatException("Adding the circle did not create one verified contour.");
        for (int i = 0; i < original.Rings.Count; i++)
        {
            if (original.Rings[i].ParentIndex != after.Rings[i].ParentIndex ||
                original.Rings[i].Depth != after.Rings[i].Depth ||
                original.Rings[i].IsMaterialBoundary != after.Rings[i].IsMaterialBoundary)
                throw new FormatException("Adding a circle changed existing contour ownership.");
        }
        var inserted = after.Rings.Count - 1;
        if (!CircleRing(afterPaths[inserted], newShape, toleranceMm) ||
            after.Rings[inserted].Depth != 1 ||
            after.Rings[inserted].IsMaterialBoundary ||
            after.Rings[inserted].ParentIndex is not int parent ||
            !after.Rings[parent].IsMaterialBoundary ||
            after.Rings[parent].Depth != 0)
            throw new FormatException("New circle must be a hole strictly inside an outer part.");
        var expectedArea = original.NetAreaMm2 - Math.PI * newShape.Radius * newShape.Radius;
        if (Math.Abs(after.NetAreaMm2 - expectedArea) >
            Math.Max(1e-6, Math.Abs(expectedArea) * 1e-9))
            throw new FormatException("Unexpected material area after adding hole.");
        var serialized = PreviewDxfExporter.Export(afterPaths, toleranceMm);
        PreviewDxfRoundTripVerifier.Verify(afterPaths, serialized, toleranceMm);
        return updated;
    }

    public static DxfImportResult SetHole(
        DxfImportResult document, int circleIndex,
        PreviewPoint center, double diameterMm, double toleranceMm = 0.01)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!double.IsFinite(toleranceMm) || toleranceMm < 0.0001 || toleranceMm > 1)
            throw new ArgumentOutOfRangeException(nameof(toleranceMm));
        if (!double.IsFinite(center.X) || !double.IsFinite(center.Y) ||
            Math.Abs(center.X) > 1_000_000 || Math.Abs(center.Y) > 1_000_000 ||
            !double.IsFinite(diameterMm) || diameterMm <= 2 * toleranceMm ||
            diameterMm > 1_000_000)
            throw new FormatException("Invalid circle position or diameter.");
        var originalRings = PreviewDxfExporter.ValidateDocument(document, toleranceMm);
        var before = PreviewContourTopology.Analyze(originalRings, toleranceMm);
        var circles = document.Shapes.OfType<DxfCircle>().ToArray();
        if (circleIndex < 0 || circleIndex >= circles.Length)
            throw new FormatException("Invalid DXF CIRCLE index.");
        var originalCircle = circles[circleIndex];
        var ringIndex = FindVerifiedHoleRing(originalRings, before, originalCircle, toleranceMm);
        if (ringIndex is null)
            throw new FormatException("Selected CIRCLE must be a verified inner hole.");

        var editedShapes = document.Shapes.ToArray();
        var circleNumber = 0;
        var replaced = false;
        for (int i = 0; i < editedShapes.Length; i++)
        {
            if (editedShapes[i] is not DxfCircle circle) continue;
            if (circleNumber++ != circleIndex) continue;
            editedShapes[i] = circle with
            {
                Center = new Point2(center.X, center.Y),
                Radius = diameterMm / 2
            };
            replaced = true;
            break;
        }
        if (!replaced) throw new FormatException("Circle not found.");
        var editedDocument = document with { Shapes = editedShapes };
        IReadOnlyList<PreviewPath> changedRings;
        try { changedRings = PreviewDxfExporter.ValidateDocument(editedDocument, toleranceMm); }
        catch (FormatException error)
        {
            // Derive a contact only from an already-verified source ring and
            // the actual proposed circle. Do not invent a contact coordinate.
            var requested = new PreviewPath(
                Enumerable.Range(0, 4).Select(k =>
                    (PreviewSegment)new PreviewArc(center, diameterMm / 2, k * 90, 90)).ToArray(), true);
            for (var i = 0; i < originalRings.Count; i++)
                if (i != ringIndex.Value &&
                    PreviewContourValidator.ValidatePair(requested, originalRings[i], toleranceMm).Count > 0)
                    throw new CirclePlacementRejectedException(
                        new(circleIndex + 1, originalCircle, center, diameterMm, i + 1), error);
            throw;
        }
        var after = PreviewContourTopology.Analyze(changedRings, toleranceMm);
        if (!after.IsValid || before.Rings.Count != after.Rings.Count)
            throw new FormatException("Circle edit changed contour count or topology.");
        // The assembler processes source entities in deterministic order. If that
        // changes, reject rather than silently reassign hole/part identity.
        for (int i = 0; i < before.Rings.Count; i++)
            if (before.Rings[i].ParentIndex != after.Rings[i].ParentIndex ||
                before.Rings[i].Depth != after.Rings[i].Depth ||
                before.Rings[i].IsMaterialBoundary != after.Rings[i].IsMaterialBoundary)
                throw new CirclePlacementRejectedException(
                    new(circleIndex + 1, originalCircle, center, diameterMm, null));
        if (!CircleRing(changedRings[ringIndex.Value],
                originalCircle with { Center = new Point2(center.X, center.Y),
                                      Radius = diameterMm / 2 }, toleranceMm))
            throw new FormatException("Edited circular geometry cannot be confirmed.");
        var exported = PreviewDxfExporter.Export(changedRings, toleranceMm);
        PreviewDxfRoundTripVerifier.Verify(changedRings, exported, toleranceMm);
        return editedDocument;
    }

    /// <summary>Find one selectable, verified CIRCLE hole; never mutates the document.</summary>
    public static int? PickHole(DxfImportResult document, Point2 point,
        double edgeToleranceMm, double ambiguityToleranceMm, double topologyToleranceMm = 0.01)
    {
        if (document.ReadAudit is { DiagnosticOnly: true } ||
            !double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
            !double.IsFinite(edgeToleranceMm) || edgeToleranceMm < 0 ||
            !double.IsFinite(ambiguityToleranceMm) || ambiguityToleranceMm < 0)
            return null;
        var circles = document.Shapes.OfType<DxfCircle>().ToArray();
        var hits = new List<(int Index, double EdgeDistance, bool Inside)>();
        for (var i = 0; i < circles.Length; ++i)
        {
            var c = circles[i];
            var dx = point.X - c.Center.X;
            var dy = point.Y - c.Center.Y;
            var distance = Math.Sqrt(dx * dx + dy * dy);
            var edge = Math.Abs(distance - c.Radius);
            if (c.Radius > 0 && (distance < c.Radius || edge <= edgeToleranceMm))
                hits.Add((i, edge, distance < c.Radius));
        }
        if (hits.Count == 0) return null;
        try
        {
            var rings = PreviewDxfExporter.ValidateDocument(document, topologyToleranceMm);
            var topology = PreviewContourTopology.Analyze(rings, topologyToleranceMm);
            if (!topology.IsValid) return null;
            var verified = hits.Where(h => FindVerifiedHoleRing(
                rings, topology, circles[h.Index], topologyToleranceMm) is not null).ToArray();
            var edges = verified.Where(h => h.EdgeDistance <= edgeToleranceMm)
                .OrderBy(h => h.EdgeDistance).ToArray();
            if (edges.Length > 0)
                return edges.Length == 1 || edges[1].EdgeDistance - edges[0].EdgeDistance > ambiguityToleranceMm
                    ? edges[0].Index : null;
            var interiors = verified.Where(h => h.Inside).ToArray();
            return interiors.Length == 1 ? interiors[0].Index : null;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Look up the selected hole's verified material owner, not the whole sheet.</summary>
    public static PreviewHoleFrame? PartFrame(DxfImportResult document, int circleIndex, double toleranceMm = 0.01)
    {
        if (document.ReadAudit is { DiagnosticOnly: true } || circleIndex < 0 ||
            document.Shapes.OfType<DxfCircle>().ElementAtOrDefault(circleIndex) is not { } circle)
            return null;
        try
        {
            var rings = PreviewDxfExporter.ValidateDocument(document, toleranceMm);
            var topology = PreviewContourTopology.Analyze(rings, toleranceMm);
            if (!topology.IsValid ||
                FindVerifiedHoleRing(rings, topology, circle, toleranceMm) is not int inner ||
                topology.Rings[inner].ParentIndex is not int owner ||
                !topology.Rings[owner].IsMaterialBoundary) return null;
            var bounds = PreviewContourBounds.Measure(rings[owner]);
            return bounds.IsValid ? new PreviewHoleFrame(new(bounds.MinX, bounds.MinY)) : null;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            return null;
        }
    }

    private static int? FindVerifiedHoleRing(IReadOnlyList<PreviewPath> rings,
        PreviewTopologyResult topology, DxfCircle circle, double toleranceMm)
    {
        int? hit = null;
        for (var i = 0; i < rings.Count; ++i)
        {
            if (!CircleRing(rings[i], circle, toleranceMm)) continue;
            if (hit is not null) return null;
            hit = i;
        }
        return hit is int index && topology.Rings[index].ParentIndex is not null &&
            !topology.Rings[index].IsMaterialBoundary ? hit : null;
    }

    private static bool CircleRing(PreviewPath path, DxfCircle circle, double tolerance)
    {
        if (!path.Closed || path.Segments.Count != 4 ||
            path.Segments.Any(s => s is not PreviewArc)) return false;
        var arcs = path.Segments.Cast<PreviewArc>();
        var coordTol = Math.Max(1e-8, tolerance * 0.0001);
        return arcs.All(a =>
            Math.Abs(a.Center.X-circle.Center.X)<coordTol &&
            Math.Abs(a.Center.Y-circle.Center.Y)<coordTol &&
            Math.Abs(a.RadiusMm-circle.Radius)<coordTol &&
            Math.Abs(Math.Abs(a.SweepDegrees)-90)<1e-8);
    }
}
