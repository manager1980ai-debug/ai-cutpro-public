using System.Security.Cryptography;
using System.Text.Json;
using AICutPro.Core;

internal static class M5BaseDxfChecks
{
    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("AI_CUTPRO_M5_BASE_DXF") is not { Length: > 0 } path)
            return;

        static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }
        static void CheckHierarchy(PreviewTopologyResult topology)
        {
            var shells = topology.Rings.Where(r => r.Depth == 0).ToArray();
            Assert(topology.IsValid && !topology.CanStartMachine && topology.Rings.Count == 8 &&
                   shells.Length == 2 && shells.All(shell => topology.Rings.Count(
                       r => r.Depth == 1 && r.ParentIndex == shell.Index) == 3),
                "M5Stack BaseX: two disjoint shells must own three holes each.");
        }

        var original = File.ReadAllBytes(path);
        Assert(Convert.ToHexString(SHA256.HashData(original)).Equals(
            "a060de7fcae050a20add211bd4e5d863afaceb8badb7782d8e3d61ee3b248d7d", StringComparison.OrdinalIgnoreCase),
            "M5Stack BaseX original bytes changed.");
        var loaded = DxfFileReader.Read(original);
        var doc = loaded.Document;
        Assert(loaded.AcadVersion == "AC1018" && loaded.EncodingName == "ANSI_936" && doc.InsUnits == 4 &&
               doc.Warnings.Count == 0 &&
               doc.ReadAudit is { DiagnosticOnly: false, PreviewEntities: 58, SkippedEntities: 0 } &&
               doc.Shapes.Count(s => s is DxfLine) == 30 && doc.Shapes.Count(s => s is DxfArc) == 24 &&
               doc.Shapes.Count(s => s is DxfCircle { Radius: 1.55 }) == 4 &&
               !GeometryPreflight.Inspect(doc, new Sheet(600, 500)).CanGenerateMachineCommands,
            "M5Stack BaseX: exact source revision, encoding declaration, units, entity counts and no machine authorization.");
        try
        {
            _ = PreviewDxfExporter.ValidateDocument(doc, 0.01);
            throw new Exception("Two very short original edges were accepted at the default join tolerance.");
        }
        catch (DxfShortLineToleranceException error)
        {
            Assert(error.Layer == "0" && error.EntityNumber > 0 &&
                   doc.Shapes[error.EntityNumber - 1] is DxfLine line && line.Layer == "0" &&
                   Math.Abs(error.LengthMm - 0.01) < 1e-10 && error.LengthMm <= error.ToleranceMm &&
                   error.ToleranceMm == 0.01 && DxfDiagnosticCatalog.Classify(error).Code == "GEO-3006",
                "M5Stack BaseX default refusal must identify the nonzero edge and tolerance.");
        }
        foreach (var tolerance in new[] { 0.0001, 0.001 })
        {
            var paths = PreviewDxfExporter.ValidateDocument(doc, tolerance);
            var topology = PreviewContourTopology.Analyze(paths, tolerance);
            CheckHierarchy(topology);
            double length = topology.Rings.Sum(r => r.PerimeterMm);
            Assert(Math.Abs(topology.NetAreaMm2 - 1224.5105136811487) < 0.00005 &&
                   Math.Abs(length - 376.90232397750174) < 1e-8,
                "M5Stack BaseX: independent net area and perimeter must match.");
            var exported = PreviewDxfExporter.Export(paths, tolerance);
            var reopened = PreviewDxfRoundTripVerifier.Verify(paths, exported, tolerance);
            CheckHierarchy(PreviewContourTopology.Analyze(reopened, tolerance));
            Assert(original.SequenceEqual(File.ReadAllBytes(path)), "M5Stack BaseX input changed after analysis.");
            if (tolerance == 0.0001 &&
                Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR") is { Length: > 0 } folder)
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "m5-base.roundtrip.dxf"), exported);
                File.WriteAllText(Path.Combine(folder, "m5-base.json"), JsonSerializer.Serialize(
                    new { topology.NetAreaMm2, topology.Rings, LengthMm = length }));
            }
        }
        Console.WriteLine("M5Stack BaseX original R2004 PASS: 58 entities, two shells, six owned holes, separate R2018");
    }
}
