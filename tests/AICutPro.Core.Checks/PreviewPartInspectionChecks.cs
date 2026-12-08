using AICutPro.Core;

internal static class PreviewPartInspectionChecks
{
    internal static void Run()
    {
        static void Require(bool expected, string message)
        {
            if (!expected) throw new Exception("Part inspection failed: " + message);
        }
        var a = ConfirmedScanPlate.Build(150, 100, [new(40, 30, 8), new(110, 75, 12)], true);
        DxfShape[] b =
        [
            new DxfPolyline("OUTER", [new(300,200),new(390,200),new(390,260),new(300,260)], true),
            new DxfCircle("HOLES",new(330,230),4),
            new DxfPolyline("HOLES", [new(360,220),new(370,220),new(370,240),new(360,240)], true)
        ];
        var drawing = a with { Shapes = a.Shapes.Concat(b).ToArray() };
        var inspection = PreviewPartInspection.Create(drawing, 0.01)
            ?? throw new Exception("Part outlines not verified");
        var first = inspection.Find(new(85, 55));
        var second = inspection.Find(new(347, 239));
        Require(first is { Bounds.WidthMm: 150, Bounds.HeightMm: 100, Cutouts: 2 } &&
                first.RoundCutoutGroups.Select(g => g.DiameterMm).SequenceEqual([8d, 12d]), "first part");
        Require(second is { Bounds.WidthMm: 90, Bounds.HeightMm: 60, Cutouts: 2 } &&
                second.RoundCutoutGroups.Count == 1 && second.RoundCutoutGroups[0].DiameterMm == 8,
                "second part counts a noncircular cutout without guessing a diameter");
        Require(inspection.Find(new(365, 229)) is null && inspection.Find(new(220, 100)) is null &&
                inspection.Find(new(300, 235)) is null && inspection.Find(new(40, 29)) is null,
                "holes, blank area and ambiguous boundary are not material");
        Console.WriteLine("DXF part inspection PASS: disjoint parts, exact dimensions, grouped holes and safe empty clicks");
    }
}
