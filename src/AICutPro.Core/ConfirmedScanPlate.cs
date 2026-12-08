namespace AICutPro.Core;

public readonly record struct ScanHoleDimensions(double Xmm, double Ymm, double DiameterMm);

/// <summary>Builds only verified 2D preview geometry from explicitly reviewed millimetre values.</summary>
public static class ConfirmedScanPlate
{
    public const int MaximumHoles = 100;

    public static DxfImportResult Build(double widthMm, double heightMm,
        IReadOnlyList<ScanHoleDimensions> holes, bool confirmed)
    {
        if (!confirmed) throw new FormatException("Сначала сверьте размеры и отверстия со сканом.");
        if (!double.IsFinite(widthMm) || !double.IsFinite(heightMm) ||
            widthMm <= 0.02 || heightMm <= 0.02 || widthMm > 100_000 || heightMm > 100_000)
            throw new FormatException("Укажите допустимую ширину и высоту детали в миллиметрах.");
        if (holes.Count > MaximumHoles) throw new FormatException("Слишком много отверстий.");

        var shapes = new List<DxfShape>
        {
            new DxfLine("OUTLINE", new(0,0), new(widthMm,0)),
            new DxfLine("OUTLINE", new(widthMm,0), new(widthMm,heightMm)),
            new DxfLine("OUTLINE", new(widthMm,heightMm), new(0,heightMm)),
            new DxfLine("OUTLINE", new(0,heightMm), new(0,0))
        };

        for (var i = 0; i < holes.Count; ++i)
        {
            var hole = holes[i];
            var radius = hole.DiameterMm / 2;
            if (!double.IsFinite(hole.DiameterMm) || radius <= 0.01 ||
                !double.IsFinite(hole.Xmm) || !double.IsFinite(hole.Ymm) ||
                hole.Xmm <= radius || hole.Ymm <= radius ||
                hole.Xmm >= widthMm - radius || hole.Ymm >= heightMm - radius)
                throw new FormatException($"Проверьте отверстие №{i + 1}: оно должно быть целиком внутри детали.");
            for (var j = 0; j < i; ++j)
            {
                var other = holes[j];
                var dx = hole.Xmm - other.Xmm;
                var dy = hole.Ymm - other.Ymm;
                var minDistance = radius + other.DiameterMm / 2 + 0.01;
                if (dx * dx + dy * dy <= minDistance * minDistance)
                    throw new FormatException($"Отверстия №{j + 1} и №{i + 1} пересекаются или слишком близки.");
            }
            shapes.Add(new DxfCircle("HOLES", new(hole.Xmm, hole.Ymm), radius));
        }

        var drawing = new DxfImportResult(shapes.AsReadOnly(), [], 4);
        var rings = PreviewDxfExporter.ValidateDocument(drawing);
        var topology = PreviewContourTopology.Analyze(rings, 0.01);
        if (!topology.IsValid || rings.Count != holes.Count + 1 ||
            topology.Rings.Count(r => r.IsMaterialBoundary) != 1)
            throw new FormatException("Не удалось подтвердить контуры детали и отверстий.");
        return drawing;
    }
}
