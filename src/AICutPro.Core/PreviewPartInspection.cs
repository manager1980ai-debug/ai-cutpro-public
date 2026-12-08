namespace AICutPro.Core;

public sealed record PreviewPartDetails(PreviewPath Outline, PreviewContourBoundsResult Bounds,
    int Cutouts, IReadOnlyList<DxfDisplayDiameterGroup> RoundCutoutGroups);

/// <summary>Inspect the material under a point in the unscaled drawing; never changes the drawing.</summary>
public sealed class PreviewPartInspection
{
    private readonly IReadOnlyList<PreviewPath> _paths;
    private readonly PreviewTopologyResult _topology;
    private readonly PreviewContourBoundsResult[] _bounds;
    private readonly double _tolerance;

    private PreviewPartInspection(IReadOnlyList<PreviewPath> paths,
        PreviewTopologyResult topology, double tolerance)
    {
        _paths = paths;
        _topology = topology;
        _bounds = paths.Select(PreviewContourBounds.Measure).ToArray();
        _tolerance = tolerance;
    }

    public static PreviewPartInspection? Create(DxfImportResult drawing, double tolerance)
    {
        if (drawing.ReadAudit is { DiagnosticOnly: true }) return null;
        try
        {
            var paths = PreviewDxfExporter.ValidateDocument(drawing, tolerance);
            var topology = PreviewContourTopology.Analyze(paths, tolerance);
            return topology.IsValid ? new(paths, topology, tolerance) : null;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException) { return null; }
    }

    public PreviewPartDetails? Find(PreviewPoint point)
    {
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y)) return null;
        PreviewRingInfo? innermost = null;
        foreach (var ring in _topology.Rings)
        {
            var b = _bounds[ring.Index];
            if (!b.IsValid || point.X < b.MinX - _tolerance || point.X > b.MaxX + _tolerance ||
                point.Y < b.MinY - _tolerance || point.Y > b.MaxY + _tolerance) continue;
            var inside = PreviewContourTopology.Contains(_paths[ring.Index], point, _tolerance);
            if (inside is null) return null;
            if (inside.Value && (innermost is null || ring.Depth > innermost.Depth))
                innermost = ring;
        }
        if (innermost is not { IsMaterialBoundary: true } owner) return null;
        var cutouts = _topology.Rings.Where(r => r.ParentIndex == owner.Index && !r.IsMaterialBoundary).ToArray();
        var groups = cutouts.Select(r => DxfVirtualContourPreview.ExactCircle(_paths[r.Index])?.DiameterMm)
            .OfType<double>().GroupBy(d => d).OrderBy(g => g.Key)
            .Select(g => new DxfDisplayDiameterGroup(g.Key, g.Count())).ToArray();
        return new(_paths[owner.Index], _bounds[owner.Index], cutouts.Length, Array.AsReadOnly(groups));
    }
}
