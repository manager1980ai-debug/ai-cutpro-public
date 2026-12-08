using AICutPro.Core;

internal static class ConfirmedScanPlateChecks
{
    internal static void Run()
    {
        static void Require(bool expected, string message)
        {
            if (!expected) throw new Exception("Scan check failed: " + message);
        }
        static bool Reject(Action operation)
        {
            try { operation(); return false; }
            catch (FormatException) { return true; }
        }

        ScanHoleDimensions[] holes = [new(40, 30, 8), new(110, 75, 12)];
        Require(Reject(() => ConfirmedScanPlate.Build(150, 100, holes, false)), "unconfirmed");
        Require(Reject(() => ConfirmedScanPlate.Build(double.NaN, 100, holes, true)), "no guessed width");
        Require(Reject(() => ConfirmedScanPlate.Build(150, 100, [new(3, 30, 8)], true)), "outside");
        Require(Reject(() => ConfirmedScanPlate.Build(150, 100, [holes[0], new(50, 30, 12)], true)), "tangent holes");

        var drawing = ConfirmedScanPlate.Build(150, 100, holes, true);
        Require(drawing.InsUnits == 4 && drawing.Shapes.Count == 6, "millimetre contour and two holes");
        Require(PreviewCircleHoleEditor.PickHole(drawing, new Point2(40, 30), 0.1, 0.01) == 0, "picked hole");
        var edited = PreviewCircleHoleEditor.SetHole(drawing, 0, new(45, 35), 10);
        var rings = PreviewDxfExporter.ValidateDocument(edited);
        var reopened = PreviewDxfRoundTripVerifier.Verify(rings, PreviewDxfExporter.Export(rings), 0.01);
        Require(reopened.SelectMany(r => r.Segments).OfType<PreviewArc>().Count(a =>
                    a.Center == new PreviewPoint(45, 35) && a.RadiusMm == 5) == 4,
                "Ø10 edited hole preserved in separate DXF");
        Require(drawing.Shapes.OfType<DxfCircle>().First().Radius == 4 &&
                edited.Shapes.OfType<DxfCircle>().Last() == drawing.Shapes.OfType<DxfCircle>().Last(),
                "source and neighbour unchanged");
        Console.WriteLine("DXF confirmed scan dimensions PASS: no default values, exact editable geometry, separate round trip");
    }
}
