using System.Text.Json;
using AICutPro.Core;

static void Assert(bool condition, string message)
{
    if (!condition) throw new Exception("CHECK FAILED: " + message);
}

ConfirmedScanPlateChecks.Run();
static string ScanWord(string score, string value) =>
    "5\t1\t1\t1\t1\t1\t8\t8\t40\t20\t" + score + "\t" + value + "\n";
Assert(ScanNumberCandidate.FromTesseractTsv(ScanWord("93.2", "123,5")) is { Millimetres: 123.5 },
    "Recognized decimal comma is retained without guessing units");
Assert(ScanNumberCandidate.FromTesseractTsv(ScanWord("82", "45.25")) is { Millimetres: 45.25 },
    "Recognized decimal dot is retained");
Assert(new[] {
    ScanWord("62", "12"), ScanWord("94", "12 cm"), ScanWord("94", "Ø12"),
    ScanWord("96", "1e3"), ScanWord("NaN", "10"), ScanWord("95", "12") + ScanWord("95", "34"),
    ScanWord("97", "100001"), ScanWord("95", "0"),
}.All(text => ScanNumberCandidate.FromTesseractTsv(text) is null),
    "Uncertain, ambiguous, unit-bearing or out-of-range OCR is not used");
Console.WriteLine("Scan label parsing PASS: single numeric suggestion, low confidence and ambiguity rejected");

var contourMask = new byte[380 * 260];
void TraceRect(int l, int t, int r, int b)
{
    for (var x = l; x <= r; x++) { contourMask[t * 380 + x] = 1; contourMask[b * 380 + x] = 1; }
    for (var y = t; y <= b; y++) { contourMask[y * 380 + l] = 1; contourMask[y * 380 + r] = 1; }
}
void TraceCircle(int cx, int cy, int r)
{
    for (var degree = 0; degree < 360; degree++)
    {
        var angle = degree * Math.PI / 180;
        var x = (int)Math.Round(cx + r * Math.Cos(angle));
        var y = (int)Math.Round(cy + r * Math.Sin(angle));
        contourMask[y * 380 + x] = 1;
    }
}
TraceRect(40, 30, 340, 230);
TraceCircle(120, 170, 8);
TraceCircle(240, 110, 12);
TraceRect(20, 248, 28, 256);
var contourProposal = ScanContourDetector.Detect(contourMask, 380, 260);
Assert(contourProposal?.Holes.Count == 2, "Two ring contours detected, isolated square ignored");
var suggestedHoles = contourProposal!.Convert(150, 100);
Assert(suggestedHoles[0] == new ScanHoleDimensions(40, 30, 8) &&
       suggestedHoles[1] == new ScanHoleDimensions(100, 60, 12),
    "Preview positions use operator-entered scale and bottom-left origin");
var mismatchRejected = false;
try { contourProposal.Convert(150, 180); }
catch (FormatException) { mismatchRejected = true; }
Assert(mismatchRejected, "Inconsistent aspect ratio refuses suggestions");
TraceRect(62, 50, 180, 90);
Assert(ScanContourDetector.Detect(contourMask, 380, 260) is null,
    "Complex framed drawing must not be interpreted as a quick plate suggestion");
Assert(ScanContourDetector.Detect(new byte[380 * 260], 380, 260) is null,
    "Blank sketch must not invent suggestions");
Console.WriteLine("Scan contour suggestion PASS: two circles, real scale, complex page and blank refused");
var pickView = new ScanImageRegion(0.025, 0.05, 0.475, 0.95);
Assert(pickView.ToPixels(800, 400) is (20, 20, 360, 360),
    "Preview selection maps exactly onto original image pixels");
Assert(new ScanImageRegion(-0.02, 0, 0.48, 1).ToPixels(800, 400) is null &&
       new ScanImageRegion(0, 0, 0.01, 0.1).ToPixels(800, 400) is null &&
       new ScanImageRegion(0.5, 0, 0.45, 1).ToPixels(800, 400) is null,
    "Tiny, reversed and out-of-image selections are rejected");

PreviewPartInspectionChecks.Run();
WorkspaceRulerChecks.Run();

var placementWorkspace = new WorkspaceGeometry(new Sheet(3000, 1500), new Sheet(1000, 500));
Assert(WorkspaceSheetPlacement.TrySet(placementWorkspace, 123.25, 300, out var sheetPosition),
    "Accept fractional numeric position within virtual table");
Assert(sheetPosition.Display(6, 8) == new PreviewPoint(129.25, 308) &&
       sheetPosition.Display(35, 29) == new PreviewPoint(158.25, 329),
    "One visual origin translates every part equally");
Assert(sheetPosition.Drag(placementWorkspace, -500, 3000) == new WorkspaceSheetPlacement(0, 1000),
    "Dragging clamps the whole sheet to the table edge");
Assert(!WorkspaceSheetPlacement.TrySet(placementWorkspace, 2000.1, 0, out _) &&
       !WorkspaceSheetPlacement.TrySet(placementWorkspace, 0, -0.01, out _) &&
       !WorkspaceSheetPlacement.TrySet(placementWorkspace, double.NaN, 0, out _) &&
       WorkspaceSheetPlacement.TrySet(placementWorkspace, 2000, 1000, out _),
    "Numeric editing rejects out-of-range values and accepts the exact boundary");
var screenProject = CutProject.CreateDefault() with
{
    Sheet = placementWorkspace.MaterialSheet,
    VirtualTable = placementWorkspace.Table,
    ScreenSheetPosition = sheetPosition
};
var placementFile = Path.Combine(Path.GetTempPath(), $"cutpro-sheet-position-{Guid.NewGuid():N}.json");
try
{
    CutProjectFile.Save(placementFile, screenProject);
    var baselineBytes = File.ReadAllText(placementFile);
    Assert(CutProjectSerializer.Deserialize(baselineBytes).ScreenSheetPosition == sheetPosition &&
           CutProjectSerializer.Deserialize(CutProjectSerializer.Serialize(
               screenProject with { ScreenSheetPosition = null })).ScreenSheetPosition is null,
        "An exact screen position survives disk save/reopen; legacy projects have no offset");
    var rejected = false;
    try
    {
        CutProjectFile.Save(placementFile, screenProject with { ScreenSheetPosition = new(2001, 0) });
    }
    catch (FormatException) { rejected = true; }
    Assert(rejected && File.ReadAllText(placementFile) == baselineBytes,
        "Invalid saved screen placement cannot replace an existing project");
    rejected = false;
    try { CutProjectSerializer.Deserialize(baselineBytes.Replace("\"Xmm\": 123.25,", "")); }
    catch (FormatException) { rejected = true; }
    Assert(rejected, "Project must explicitly provide both coordinates of the saved screen placement");
}
finally { File.Delete(placementFile); }


// Canvas hit test for DXF LINE selection: nearest valid segment wins,
// ambiguous/invalid or distant clicks must not silently select a cutting line.
var hitLines = new DxfLine[]
{
    new("CUT_A", new Point2(10, 20), new Point2(100, 20)),
    new("CUT_B", new Point2(10, 60), new Point2(100, 60))
};
Assert(DxfLinePicker.Pick(hitLines, new Point2(50, 20.5), 1) == 0,
    "Click near first line selects first DXF LINE");
Assert(DxfLinePicker.Pick(hitLines, new Point2(50, 59.5), 1) == 1,
    "Click near second line selects second DXF LINE");
Assert(DxfLinePicker.Pick(hitLines, new Point2(50, 40), 1) is null,
    "Distant canvas click clears selection");
Assert(DxfLinePicker.Pick(hitLines, new Point2(110, 20), 1) is null,
    "Line endpoints are clamped, extension is not selectable");
Assert(DxfLinePicker.Pick([hitLines[0], hitLines[0]],
    new Point2(50, 20), 2) is null, "Coincident imported lines require disambiguation");
Assert(DxfLinePicker.Pick(hitLines,
    new Point2(double.NaN, 20), 2) is null,
    "Invalid pointer cannot select geometry");

// Explicit sheet-fabrication intent: open geometry is not automatically defective.
// These operations are strictly read-only previews, never a machine command.
var operationSheet = new Sheet(200, 100);
var simpleSplit = SheetOperationPlanner.InspectOpenLine(
    new(SheetOperationKind.OpenThroughCut, new(0, 50), new(200, 50),
        StartInsetMm: 5, EndInsetMm: 5), operationSheet);
Assert(simpleSplit.IsValid && simpleSplit.Segments.Count == 1 &&
       simpleSplit.Segments[0].IsCut &&
       Math.Abs(simpleSplit.Segments[0].Start.X - 5) < 1e-9 &&
       Math.Abs(simpleSplit.Segments[0].End.X - 195) < 1e-9 &&
       !simpleSplit.CanGenerateMachineCommands,
       "Open split line with 5 mm end margins is valid for inspection only");
var dottedSplit = SheetOperationPlanner.InspectOpenLine(
    new(SheetOperationKind.PerforatedCut, new(0, 60), new(30, 60),
        StartInsetMm: 5, EndInsetMm: 5, CutLengthMm: 3, SkipLengthMm: 2),
    operationSheet);
Assert(dottedSplit.IsValid && dottedSplit.Segments.Count == 8 &&
       dottedSplit.Segments.Count(segment => segment.IsCut) == 4 &&
       dottedSplit.Segments.Count(segment => !segment.IsCut) == 4 &&
       Math.Abs(dottedSplit.Segments[0].Start.X - 5) < 1e-9 &&
       Math.Abs(dottedSplit.Segments[^1].End.X - 25) < 1e-9 &&
       !dottedSplit.CanGenerateMachineCommands,
       "Dotted line uses explicit 3 mm cuts and 2 mm skips within 5 mm margins");
var bendReference = SheetOperationPlanner.InspectOpenLine(
    new(SheetOperationKind.BendReference, new(5, 10), new(195, 10)),
    operationSheet);
Assert(bendReference.IsValid &&
       bendReference.Segments.All(s => !s.IsCut),
       "Bend reference is not misinterpreted as a torch cut");
var unassignedLine = SheetOperationPlanner.InspectOpenLine(
    new(SheetOperationKind.Unassigned, new(0, 50), new(200, 50)),
    operationSheet);
Assert(!unassignedLine.IsValid && unassignedLine.Segments.Count == 0,
       "Unknown purpose never silently becomes a cutting operation");
Assert(!SheetOperationPlanner.InspectOpenLine(
    new(SheetOperationKind.OpenThroughCut, new(0, 50), new(200, 50),
        StartInsetMm: 101, EndInsetMm: 100), operationSheet).IsValid,
       "Margins beyond line length rejected");
Assert(!SheetOperationPlanner.InspectOpenLine(
    new(SheetOperationKind.OpenThroughCut, new(-1, 50), new(200, 50)),
    operationSheet).IsValid, "Open line outside sheet rejected");
Assert(!SheetOperationPlanner.InspectOpenLine(
    new(SheetOperationKind.PerforatedCut, new(0, 50), new(200, 50),
        CutLengthMm: 0.00001, SkipLengthMm: 0.00001),
    operationSheet).IsValid, "Excessive dotted pattern rejected");
Assert(!SheetOperationPlanner.InspectOpenLine(
    new(SheetOperationKind.PerforatedCut, new(0, 50), new(200, 50),
        CutLengthMm: 2, SkipLengthMm: 0),
    operationSheet).IsValid, "Zero-length perforation gap rejected");

// B1.1: the offline diagnostic knowledge base is stable, localised and
// provides honest in-app guidance without claiming unavailable repair tools.
var diagnosticCodes = DxfDiagnosticCatalog.All.Select(e => e.Code).ToArray();
string[] knownDiagnosticCodes =
[
    "DXF-1001", "DXF-1002", "DXF-1003", "DXF-1004", "DXF-1005", "DXF-1006",
    "DXF-1007", "DXF-1008", "DXF-1099", "DXF-2001", "DXF-2002", "DXF-2003",
    "DXF-2004", "DXF-2005", "DXF-2006", "DXF-2007",
    "GEO-3001", "GEO-3002", "GEO-3003", "GEO-3004", "GEO-3005", "GEO-3006", "GEO-3099"
];
Assert(diagnosticCodes.Distinct(StringComparer.Ordinal).Count() == diagnosticCodes.Length &&
       knownDiagnosticCodes.All(code => diagnosticCodes.Contains(code, StringComparer.Ordinal)) &&
       DxfDiagnosticCatalog.All is ICollection<DxfDiagnosticHelp> { IsReadOnly: true },
       "DXF identifiers unique, existing codes retained and catalogue immutable");
foreach (var entry in DxfDiagnosticCatalog.All)
    Assert(!string.IsNullOrWhiteSpace(entry.TitleRu) &&
           !string.IsNullOrWhiteSpace(entry.TitleEn) &&
           !string.IsNullOrWhiteSpace(entry.ExplanationRu) &&
           !string.IsNullOrWhiteSpace(entry.ExplanationEn) &&
           !string.IsNullOrWhiteSpace(entry.AdviceRu) &&
           !string.IsNullOrWhiteSpace(entry.AdviceEn) &&
           !entry.RepairAvailable,
           "Every DXF diagnostic has RU/EN explanations and honest repair status");
// End-to-end parser -> classifier: a .dxf whose LINE X coordinate is not numeric
// must be rejected with useful diagnosis, not interpreted as a valid drawing.
var malformedDxfFixture = "0\\nSECTION\\n2\\nENTITIES\\n0\\nLINE\\n8\\n0\\n" +
                          "10\\nNOT_A_NUMBER\\n20\\n0\\n11\\n20\\n21\\n0\\n" +
                          "0\\nENDSEC\\n0\\nEOF\\n";
try
{
    DxfFileReader.Read(System.Text.Encoding.UTF8.GetBytes(malformedDxfFixture));
    throw new Exception("CHECK FAILED: malformed DXF coordinates accepted");
}
catch (FormatException exception)
{
    Assert(DxfDiagnosticCatalog.Classify(exception).Code == "DXF-1003" &&
           DxfDiagnosticCatalog.ExplainRu(exception).Contains("Что делать:", StringComparison.Ordinal),
           "Actual malformed DXF import provides error code and correction guidance");
}
Assert(DxfDiagnosticCatalog.Classify(
    new FormatException("Invalid DXF number for group 10: NOT_A_NUMBER")).Code == "DXF-1003",
    "Malformed coordinate is categorised as structure error, not unknown");
Assert(DxfDiagnosticCatalog.Classify(
    new FormatException("Truncated DXF group pair.")).Code == "DXF-1003",
    "Malformed DXF resolves to stable structure-error code");
Assert(DxfDiagnosticCatalog.Classify(
    new FormatException("Binary DXF is not supported; export as ASCII DXF.")).Code == "DXF-1002",
    "Binary DXF resolves to format error code");
Assert(DxfDiagnosticCatalog.Classify(
    new FormatException("Unsupported DXF $DWGCODEPAGE=ANSI_99999; choose an explicitly supported encoding.")).Code == "DXF-1004",
    "Unsupported code page resolves to encoding diagnostic");
Assert(DxfDiagnosticCatalog.Classify(
    new FormatException("DXF file must contain 1..8000000 bytes.")).Code == "DXF-1001",
    "Size errors receive explicit diagnostic code");
Assert(DxfDiagnosticCatalog.Classify(new IOException("read error")).Code == "DXF-1099",
    "Unknown exceptions are not mistaken for a repairable format problem");
Assert(DxfDiagnosticCatalog.ExplainRu(
    new FormatException("Truncated DXF pair")).Contains("Что делать:",StringComparison.Ordinal),
    "Import diagnostic includes actionable advice in Russian");

// B1.1: a layer marker can only be trusted when that layer exists in the
// imported drawing. A generic error must never acquire guessed coordinates.
var sampleLocationShapes = new DxfShape[]
{
    new DxfLine("PLASMA CUT:OUTER", new Point2(0, 0), new Point2(10, 0)),
    new DxfLine("OTHER", new Point2(0, 1), new Point2(10, 1))
};
Assert(DxfDiagnosticCatalog.KnownIssueLayer(
    "Layer PLASMA CUT:OUTER: Open chain or branching segment graph.",
    sampleLocationShapes) == "PLASMA CUT:OUTER", "Layer name with colon is preserved");
Assert(DxfDiagnosticCatalog.KnownIssueLayer(
    "Layer MISSING: Open chain or branching segment graph.",
    sampleLocationShapes) is null, "Unverified DXF layer not accepted as location");
Assert(DxfDiagnosticCatalog.KnownIssueLayer(
    "Contours 1 and 2: intersection.", sampleLocationShapes) is null,
    "Global geometry warning does not invent an object layer");

// B1.1 geometry guidance: classify only observed warning kinds, keep
// unknown warnings blocked, and never advertise an unavailable repair.
var geometryCases = new (string Issue, string Code)[]
{
    ("Layer CUT: Open chain in segment graph.", "GEO-3001"),
    ("Layer Duplicate: Branching segment graph.", "GEO-3005"),
    ("Layer Open chain: Ambiguous endpoint clustering.", "GEO-3005"),
    ("Layer Duplicate: Ambiguous continuation.", "GEO-3005"),
    ("Layer CUT: Repeated segment.", "GEO-3002"),
    ("Layer CUT: Contour geometric intersection: crossing edges.", "GEO-3003"),
    ("Круглые отверстия пересекаются или касаются.", "GEO-3004"),
    ("Окружность не находится строго внутри одной детали.", "GEO-3004"),
    ("DXF: Paper-space entity POLYLINE excluded from DXF model geometry.", "DXF-2003"),
    ("Непроверенные данные из нового типа объекта.", "GEO-3099")
};
foreach (var (issue, code) in geometryCases)
{
    var found = DxfDiagnosticCatalog.ClassifyGeometry(issue);
    Assert(found.Code == code, "Geometry warning resolves to expected code: " + issue);
    var explanation = DxfDiagnosticCatalog.ExplainGeometryRu(issue);
    Assert(explanation.Contains(code, StringComparison.Ordinal) &&
           explanation.Contains("Что делать:", StringComparison.Ordinal) &&
           explanation.Contains(issue, StringComparison.Ordinal),
           "Geometry warning keeps a stable identifier, advice, and original detail");
}
Assert(DxfDiagnosticCatalog.All.Count(e => e.Code.StartsWith("GEO-", StringComparison.Ordinal)) == 7,
       "Geometry diagnostic catalogue includes distinct ambiguous-connection and short-edge entries");

foreach (var (length, expected) in new[] { (0.0, "GEO-3099"), (double.NaN, "GEO-3099"),
                                          (0.005, "GEO-3006"), (0.01, "GEO-3006"),
                                          (0.02, "GEO-3001") })
{
    var edge = new DxfLine("Duplicate: Open chain", new Point2(0, 0), new Point2(length, 0));
    var assembly = MixedContourAssembler.Assemble([edge], 0.01);
    Assert(!assembly.Complete && assembly.ClosedPaths.Count == 0 &&
           DxfDiagnosticCatalog.CreateDocumentFinding(new DxfImportResult([edge], [], 4),
               assembly.Warnings.Single(), DxfDiagnosticSeverity.Warning).Help.Code == expected,
           $"Short LINE diagnostics must distinguish invalid, nonzero at tolerance, and open LINE ({length:R}).");
}

// End-to-end geometry warnings must distinguish an open path from a branch.
var branchShapes = new DxfShape[]
{
    new DxfLine("Open chain: test", new Point2(0, 0), new Point2(10, 0)),
    new DxfLine("Open chain: test", new Point2(10, 0), new Point2(20, 0)),
    new DxfLine("Open chain: test", new Point2(10, 0), new Point2(10, 10))
};
var branchPreview = MixedContourAssembler.Assemble(branchShapes);
Assert(!branchPreview.Complete && branchPreview.ClosedPaths.Count == 0 &&
       DxfDiagnosticCatalog.ClassifyGeometry(branchPreview.Warnings.Single()).Code == "GEO-3005",
       "A branch must not give open-cut assignment guidance, even with those words in the layer name");
var openPreview = MixedContourAssembler.Assemble(branchShapes.Take(2).ToArray());
Assert(!openPreview.Complete && openPreview.ClosedPaths.Count == 0 &&
       DxfDiagnosticCatalog.ClassifyGeometry(openPreview.Warnings.Single()).Code == "GEO-3001",
       "A simple open chain retains its own diagnostic without loosening contour validation");

// Project format: round trip, unsupported versions, and malformed dimensions.
var project = CutProject.CreateDefault() with
{
    Name = "Проверка сохранения",
    Sheet = new Sheet(2500, 1250),
    Parts = [new Part("Фланец", 120, 95, 3)],
    Material = "S355",
    ThicknessMm = 5
};
var reloaded = CutProjectSerializer.Deserialize(CutProjectSerializer.Serialize(project));
Assert(reloaded.Name == project.Name && reloaded.Sheet.WidthMm == 2500 &&
       reloaded.Parts[0].Name == "Фланец" && reloaded.Parts[0].Quantity == 3 &&
       reloaded.Material == "S355" && reloaded.ThicknessMm == 5,
       "Project survives save/open round trip");
static bool RejectProject(string content)
{
    try { CutProjectSerializer.Deserialize(content); return false; }
    catch (FormatException) { return true; }
}
Assert(RejectProject("{invalid"), "Invalid project JSON rejected");
Assert(RejectProject("{\"FormatVersion\":1,\"FormatVersion\":2}"),
    "Duplicate top-level project properties rejected before state adoption");
var validProjectJson = CutProjectSerializer.Serialize(project);
Assert(RejectProject(validProjectJson.Replace(
    "\"ThicknessMm\": 5",
    "\"ThicknessMm\": 5, \"ThicknessMm\": 9")),
    "Duplicate numeric project parameters rejected");
Assert(RejectProject(validProjectJson.Replace(
    "\"Quantity\": 3",
    "\"Quantity\": 3, \"Quantity\": 4")),
    "Duplicate nested part properties rejected");

Assert(RejectProject(JsonSerializer.Serialize(project with { FormatVersion = 99 })),
       "Unknown project version rejected");
Assert(RejectProject(JsonSerializer.Serialize(project with { Sheet = new Sheet(-1, 1250) })),
       "Invalid sheet dimension rejected");
Assert(RejectProject(JsonSerializer.Serialize(project with { Parts = [new Part("Фланец", 120, 95, 0)] })),
       "Invalid part quantity rejected");

var result = ShelfNester.Arrange(SampleJob.Sheet, SampleJob.Parts);
Assert(result.Placements.Count == 10, "All sample parts fit");
Assert(result.Warnings.Count == 0, "No warnings for sample");
Assert(result.UsedAreaMm2 == 10 * 180 * 220, "Used area");
Assert(result.UtilizationPercent > 0 && result.UtilizationPercent <= 100, "Utilization percentage");

foreach (var part in result.Placements)
{
    Assert(part.Xmm >= 0 && part.Ymm >= 0, "Nonnegative origin");
    Assert(part.Xmm + part.WidthMm <= result.Sheet.WidthMm, "Part fits sheet width");
    Assert(part.Ymm + part.HeightMm <= result.Sheet.HeightMm, "Part fits sheet height");
}
for (int i = 0; i < result.Placements.Count; i++)
for (int j = i + 1; j < result.Placements.Count; j++)
{
    var a = result.Placements[i];
    var b = result.Placements[j];
    Assert(a.Xmm + a.WidthMm <= b.Xmm || b.Xmm + b.WidthMm <= a.Xmm ||
           a.Ymm + a.HeightMm <= b.Ymm || b.Ymm + b.HeightMm <= a.Ymm,
           "Placements do not overlap");
}
var small = ShelfNester.Arrange(new Sheet(100, 100), [new Part("Big", 200, 200, 1)]);
Assert(small.Placements.Count == 0 && small.Warnings.Count == 1, "Oversized part is rejected");
var threw = false;
try { ShelfNester.Arrange(new Sheet(0, 10), SampleJob.Parts); }
catch (ArgumentOutOfRangeException) { threw = true; }
Assert(threw, "Invalid sheet is rejected");

var dxf = string.Join("\n", new[]
{
    "0","SECTION","2","HEADER","9","$INSUNITS","70","4","0","ENDSEC",
    "0","SECTION","2","ENTITIES",
    "0","LINE","8","CUT","10","0","20","0","11","180","21","0",
    "0","CIRCLE","8","HOLES","10","45","20","70","40","12",
    "0","LWPOLYLINE","8","CUT","90","3","70","1","10","0","20","0",
    "10","180","20","0","10","90","20","220",
    "0","ENDSEC","0","EOF"
});
var preview = DxfReader.Parse(dxf);
Assert(preview.InsUnits == 4, "DXF units read");
Assert(preview.Shapes.Count == 3, "Supported DXF entities parsed");
Assert(preview.Warnings.Count == 0, "Valid DXF has no warnings");
Assert(preview.Shapes[0] is DxfLine { Layer: "CUT" }, "Line layer");
Assert(preview.Shapes[1] is DxfCircle { Radius: 12 }, "Circle radius");
Assert(preview.Shapes[2] is DxfPolyline { Closed: true }, "Closed polyline");
// B1: ambiguity in scalar DXF coordinates, radius or unit declarations
// must never silently select one value and produce editable geometry.
static string SafeEntityDxf(params string[] entityPairs) =>
    string.Join("\n", new[]
    {
        "0","SECTION","2","HEADER","9","$INSUNITS","70","4","0","ENDSEC",
        "0","SECTION","2","ENTITIES"
    }.Concat(entityPairs).Concat(new[] { "0","ENDSEC","0","EOF" }));
// Distinguish a skipped unsupported entity from a malformed numeric field
// after the full reader -> preflight -> report path. File text cannot set codes.
var mixedReadReasons = DxfFileReader.Read(System.Text.Encoding.ASCII.GetBytes(SafeEntityDxf(
    ["0","CIRCLE","8","MODEL","10","20","20","20","40","10",
     "0","SPLINE","8","Invalid DXF number for group 10","10","NAN",
     "0","LINE","8","Unsupported entity SPLINE skipped","10","Duplicate","20","0","11","20","21","0",
     "0","CIRCLE","8","MISSING_RADIUS","10","30","20","30"]))).Document;
var mixedReadGate = GeometryPreflight.Inspect(mixedReadReasons, new Sheet(100, 100));
var mixedReadFindings = mixedReadGate.BlockingIssues.Select(issue =>
    DxfDiagnosticCatalog.CreateDocumentFinding(mixedReadReasons, issue, DxfDiagnosticSeverity.Error)).ToArray();
Assert(mixedReadReasons.ReadAudit is { PreviewEntities: 1, SkippedEntities: 3, DiagnosticOnly: true } &&
       mixedReadGate.Status == GeometryPreflightStatus.Rejected &&
       mixedReadFindings.Count(f => f.Help.Code == "DXF-2004" &&
           f.TechnicalMessage == "DXF: Unsupported entity SPLINE skipped") == 1 &&
       mixedReadFindings.Count(f => f.Help.Code == "DXF-1003" &&
           f.TechnicalMessage.StartsWith("DXF: Entity LINE skipped: Invalid DXF number for group 10:")) == 1 &&
       mixedReadFindings.Count(f => f.Help.Code == "DXF-1003" &&
           f.TechnicalMessage.EndsWith("Missing required DXF group 40")) == 1,
       "Structured diagnostics preserve distinct parser reasons through preflight");
var typedReadFindings = mixedReadFindings.Where(f => f.Help.Code is "DXF-2004" or "DXF-1003").ToArray();
var mixedReadReport = DxfDiagnosticReport.Format(typedReadFindings, DxfDiagnosticSeverity.Error);
Assert(typedReadFindings.All(f => f.Layer is null && f.LinePair is null) &&
       mixedReadReport.Contains("DXF-2004:") && mixedReadReport.Contains("DXF-1003:") &&
       mixedReadReport.Contains("Координаты проблемы: не определены") &&
       DxfDiagnosticCatalog.CreateDocumentFinding(mixedReadReasons,
           "DXF: Unsupported entity INSERT skipped", DxfDiagnosticSeverity.Error).Help.Code != "DXF-2004",
       "Technical reason is preserved in the report without guessing a layer or accepting forged provenance");
var mixedReadHistory = new DxfPreviewHistory(mixedReadReasons);
Assert(DxfDiagnosticCatalog.CreateDocumentFinding(mixedReadHistory.Current,
       "DXF: Unsupported entity SPLINE skipped", DxfDiagnosticSeverity.Error).Help.Code == "DXF-2004",
       "History snapshots preserve the parser's typed read diagnostics");

Assert(mixedReadReport.Contains("начало первого проблемного объекта, строка №25.") &&
       mixedReadReport.Contains("начало первого проблемного объекта, строка №31.") &&
       mixedReadReport.Contains("начало первого проблемного объекта, строка №43.") &&
       DxfDiagnosticCatalog.CreateDocumentFinding(mixedReadReasons,
           "DXF: Unsupported entity INSERT skipped", DxfDiagnosticSeverity.Error).FirstEntityRecordLine is null,
       "Read omissions carry exact group-0 source lines, never lines from forged warning text");
var repeatedReadWarnings = DxfReader.Parse(SafeEntityDxf(
    "0","SPLINE","8","FIRST","999","comment","0","SPLINE","8","SECOND").ReplaceLineEndings("\r\n"));
Assert(DxfDiagnosticCatalog.CreateDocumentFinding(repeatedReadWarnings,
    "DXF: Unsupported entity SPLINE skipped", DxfDiagnosticSeverity.Warning).FirstEntityRecordLine == 15 &&
       repeatedReadWarnings.ReadAudit?.SkippedEntities == 2,
       "Repeated identical warnings anchor to the first, with comments and CRLF counted physically");
Console.WriteLine("DXF omitted entity location PASS: group 0, first repeat, comments and CRLF");

// A real imported branch must diagnose the known layer, not invent XY or
// suggest duplicate deletion; attempting closure changes no preview history.
var branchDrawing = DxfReader.Parse(SafeEntityDxf(
    ["0","LINE","8","Duplicate: Open chain","10","5","20","5","11","10","21","5",
     "0","LINE","8","Duplicate: Open chain","10","10","20","5","11","15","21","5",
     "0","LINE","8","Duplicate: Open chain","10","10","20","5","11","10","21","10"]));
var branchFinding = DxfDiagnosticCatalog.CreateDocumentFinding(branchDrawing,
    MixedContourAssembler.Assemble(branchDrawing.Shapes).Warnings.Single(), DxfDiagnosticSeverity.Error);
var branchHistory = new DxfPreviewHistory(branchDrawing);
Assert(branchFinding.Help.Code == "GEO-3005" && branchFinding.Layer == "Duplicate: Open chain" &&
       branchFinding.LinePair is null && PreviewDuplicateLineRepair.FindExactDuplicates(branchDrawing).Count == 0,
       "Known branch layer is reported without a guessed location or false duplicate");
bool branchRepairRefused = false;
try { _ = PreviewLineGapRepair.Propose(branchHistory.Current, 0.3, 0.01); }
catch (FormatException error) { branchRepairRefused = error.Message.Contains("развилка"); }
Assert(branchRepairRefused && !branchHistory.CanUndo && !branchHistory.CanRedo &&
       branchHistory.Current.Shapes.SequenceEqual(branchDrawing.Shapes),
       "Rejecting ambiguous gap repair must leave the DXF and edit history unchanged");

var ambiguousLine = DxfReader.Parse(SafeEntityDxf(
    "0","LINE","10","0","10","100","20","0","11","10","21","0"));
Assert(ambiguousLine.Shapes.Count == 0 &&
       ambiguousLine.Warnings.Any(w => w.Contains("Duplicate DXF scalar group 10")),
       "Duplicate DXF X coordinate must skip the entire ambiguous LINE");
var ambiguousCircle = DxfReader.Parse(SafeEntityDxf(
    "0","CIRCLE","10","5","20","5","40","10","40","20"));
Assert(ambiguousCircle.Shapes.Count == 0 &&
       ambiguousCircle.Warnings.Any(w => w.Contains("Duplicate DXF scalar group 40")),
       "Duplicate DXF radius must skip the entire ambiguous CIRCLE");
var ambiguousPolyline = DxfReader.Parse(SafeEntityDxf(
    "0","LWPOLYLINE","90","3","90","4","70","1",
    "10","0","20","0","10","10","20","0","10","0","20","10"));
Assert(ambiguousPolyline.Shapes.Count == 0 &&
       ambiguousPolyline.Warnings.Any(w => w.Contains("Duplicate DXF integer group 90")),
       "Duplicate DXF vertex count must not create an editable polyline");
string UnitMetadataDxf(params string[] headerFields) =>
    string.Join("\n", new[] { "0", "SECTION", "2", "HEADER" }
        .Concat(headerFields).Concat(new[] {
            "0", "ENDSEC", "0", "SECTION", "2", "ENTITIES",
            "0", "LINE", "8", "NORMAL", "10", "0", "20", "0", "11", "100", "21", "50",
            "0", "ENDSEC", "0", "EOF" }));
foreach (var malformedUnits in new[]
{
    UnitMetadataDxf("9", "$INSUNITS", "70", "4", "9", "$insunits", "70", "4"),
    UnitMetadataDxf("9", "$INSUNITS", "70", "4", "9", "$INSUNITS", "70", "1"),
    UnitMetadataDxf("9", "$INSUNITS", "70", "4", "999", "comment", "70", "1"),
    UnitMetadataDxf("9", "$INSUNITS", "70", "4", "1", "extra"),
    UnitMetadataDxf("9", "$INSUNITS", "1", "4"),
    UnitMetadataDxf("9", "$INSUNITS"),
    UnitMetadataDxf("9", "$INSUNITS", "70", "4.0"),
    UnitMetadataDxf("9", "$INSUNITS", "70", "-1"),
    UnitMetadataDxf("9", "$INSUNITS", "70", "32768")
})
{
    foreach (var reader in new Func<DxfImportResult>[] {
        () => DxfReader.Parse(malformedUnits),
        () => DxfFileReader.Read(System.Text.Encoding.ASCII.GetBytes(malformedUnits)).Document
    })
    {
        DxfDiagnosticHelp? diagnostic = null;
        try { _ = reader(); }
        catch (FormatException error) { diagnostic = DxfDiagnosticCatalog.Classify(error); }
        Assert(diagnostic?.Code == "DXF-2002", "Malformed or repeated unit scalar must have a typed refusal");
    }
}
Assert(DxfReader.Parse(UnitMetadataDxf("9", "$INSUNITS", "999", "comment", "70", "4",
                                      "999", "comment", "9", "$OTHER", "70", "1")).InsUnits == 4 &&
       DxfReader.Parse(UnitMetadataDxf()).InsUnits is null &&
       DxfReader.Parse(UnitMetadataDxf("9", "$INSUNITS", "70", "99")).InsUnits == 99,
       "Commented scalar, absent metadata, and valid-but-unsupported unit are distinct");
Console.WriteLine("DXF units metadata PASS: unique integer group 70; malformed declarations refused");

bool conflictingUnitsRejected = false;
try
{
    DxfReader.Parse(string.Join("\n", new[]
    {
        "0","SECTION","2","HEADER","9","$INSUNITS","70","4",
        "9","$INSUNITS","70","1","0","ENDSEC","0","SECTION",
        "2","ENTITIES","0","ENDSEC","0","EOF"
    }));
}
catch (FormatException) { conflictingUnitsRejected = true; }
Assert(conflictingUnitsRejected,
       "Conflicting repeated $INSUNITS must reject DXF instead of guessing scale");

bool duplicateUnitsValueRejected = false;
try
{
    DxfReader.Parse(string.Join("\n", new[]
    {
        "0","SECTION","2","HEADER","9","$INSUNITS","70","4",
        "70","1","0","ENDSEC","0","SECTION",
        "2","ENTITIES","0","ENDSEC","0","EOF"
    }));
}
catch (FormatException) { duplicateUnitsValueRejected = true; }
Assert(duplicateUnitsValueRejected,
       "Two unit values within one DXF header variable must fail closed");
var repeatedVertexCodes = DxfReader.Parse(SafeEntityDxf(
    "0","LWPOLYLINE","90","3","70","1",
    "10","0","20","0","10","10","20","0","10","0","20","10"));
Assert(repeatedVertexCodes.Shapes.Count == 1 &&
       repeatedVertexCodes.Shapes[0] is DxfPolyline { Closed: true } &&
       repeatedVertexCodes.Warnings.Count == 0,
       "Ordinary repeated DXF polyline vertex coordinate groups remain supported");


// B1: truncated but syntactically paired DXF can show diagnostic geometry,
// but must never be treated as complete editable or CAM-ready geometry.
// B1: EOF is mandatory even when all visible geometry and sections close.
var missingEof = DxfReader.Parse(string.Join("\n", new[]
{
    "0","SECTION","2","HEADER","9","$INSUNITS","70","4","0","ENDSEC",
    "0","SECTION","2","ENTITIES",
    "0","LWPOLYLINE","90","4","70","1",
    "10","0","20","0","10","10","20","0",
    "10","10","20","10","10","0","20","10",
    "0","ENDSEC"
}));
Assert(missingEof.Shapes.Count == 1 &&
       missingEof.Warnings.Any(w=>w.Contains("missing its mandatory EOF")),
       "DXF lacking EOF retains diagnostic geometry but warns about truncation");
var missingEofPreflight = GeometryPreflight.Inspect(missingEof,new Sheet(100,100));
Assert(missingEofPreflight.Status == GeometryPreflightStatus.Rejected &&
       missingEofPreflight.BlockingIssues.Any(x=>x.Contains("missing its mandatory EOF")),
       "Missing EOF must block geometric preflight");
bool missingEofExportRejected = false;
try { PreviewDxfExporter.ValidateDocument(missingEof); }
catch (FormatException) { missingEofExportRejected = true; }
Assert(missingEofExportRejected, "Missing EOF must block verified DXF export");
var completeEof = DxfReader.Parse(string.Join("\n", new[]
{
    "0","SECTION","2","HEADER","9","$INSUNITS","70","4","0","ENDSEC",
    "0","SECTION","2","ENTITIES",
    "0","LWPOLYLINE","90","4","70","1",
    "10","0","20","0","10","10","20","0",
    "10","10","20","10","10","0","20","10",
    "0","ENDSEC","0","EOF"
}));
Assert(completeEof.Shapes.Count == 1 && completeEof.Warnings.Count == 0,
       "Complete DXF with an explicit EOF remains accepted");


// Partial audit counts entity records, not warnings or POLYLINE subrecords.
var partialSource = SafeEntityDxf(
    "0","LWPOLYLINE","8","OUTER","90","4","70","1",
    "10","10","20","10","10","190","20","10",
    "10","190","20","120","10","10","20","120",
    "0","LINE","8","BAD","10","NOT_A_NUMBER","20","2","11","20","21","2",
    "0","TEXT","8","NOTE","10","20","20","20","1","annotation");
var partialCleanEnd = DxfFileReader.Read(System.Text.Encoding.ASCII.GetBytes(partialSource));
Assert(partialCleanEnd.Document.ReadAudit == new DxfReadAudit(1,2,false),
       "Complete byte-level scan distinguishes one preview entity and two skipped ones");
var partialBytes = System.Text.Encoding.ASCII.GetBytes(partialSource[..partialSource.LastIndexOf("\n0\nEOF", StringComparison.Ordinal)]);
var partialRead = DxfFileReader.Read(partialBytes);
var partialDoc = DxfUnitConverter.ToMillimetres(partialRead.Document, 4).Document;
Assert(partialDoc.ReadAudit is { PreviewEntities: 1, SkippedEntities: 2, StructureUncertain: true, DiagnosticOnly: true },
       "Missing EOF marks unknown remainder and typed audit survives decoding and conversion");
Assert(completeEof.ReadAudit is { PreviewEntities: 1, SkippedEntities: 0, DiagnosticOnly: false },
       "A fully read ordinary drawing stays eligible for normal validation");
// Even accidental filtering of prose warnings may not authorize a partial drawing.
var partialWithFilteredWarnings = partialDoc with { Warnings = [] };
var partialGate = GeometryPreflight.Inspect(partialWithFilteredWarnings, new Sheet(200,130));
Assert(partialGate.Status == GeometryPreflightStatus.Rejected && !partialGate.CanGenerateMachineCommands,
       "Typed partial-read evidence blocks admission");
bool auditExportBlocked = false, auditEditBlocked = false, auditSerializeBlocked = false;
try { _ = PreviewDxfExporter.ValidateDocument(partialWithFilteredWarnings); }
catch (FormatException) { auditExportBlocked = true; }
try { _ = PreviewCircleHoleEditor.AddHole(partialWithFilteredWarnings, new PreviewPoint(100,50), 20); }
catch (FormatException) { auditEditBlocked = true; }
try { _ = CutProjectDxfWorkspaceCodec.SerializeEditedDocument(partialWithFilteredWarnings); }
catch (FormatException) { auditSerializeBlocked = true; }
Assert(auditExportBlocked && auditEditBlocked && auditSerializeBlocked &&
       System.Text.Encoding.ASCII.GetBytes(partialSource[..partialSource.LastIndexOf("\n0\nEOF", StringComparison.Ordinal)])
           .SequenceEqual(partialBytes),
       "Partial-source inspection is read-only; no editable/exportable reconstruction");

// The GUI edits History.Current, not the parser's raw return value.
var readOnlyHistory = new DxfPreviewHistory(partialWithFilteredWarnings);
Assert(readOnlyHistory.Current.ReadAudit == partialWithFilteredWarnings.ReadAudit &&
       readOnlyHistory.Current.Warnings.Count == 0,
       "Defensive history copies preserve the typed read audit independently of prose");
bool blockedFromPartial = false, blockedToPartial = false;
var completeHistory = new DxfPreviewHistory(completeEof);
try { readOnlyHistory.Push(completeEof); }
catch (FormatException) { blockedFromPartial = true; }
try { completeHistory.Push(partialWithFilteredWarnings); }
catch (FormatException) { blockedToPartial = true; }
Assert(blockedFromPartial && blockedToPartial && !readOnlyHistory.CanUndo && !completeHistory.CanUndo,
       "Partial DXF is not an edit base or an admissible edited snapshot");

static bool RefusesDxf(Action action)
{
    try { action(); return false; }
    catch (FormatException) { return true; }
}
static string ReadFailureCode(byte[] bytes, bool prefix)
{
    try
    {
        _ = prefix ? DxfFileReader.ReadConfirmedDiagnosticPrefix(bytes) : DxfFileReader.Read(bytes);
        throw new InvalidOperationException("Unexpectedly accepted a non-DXF file");
    }
    catch (FormatException error) { return DxfDiagnosticCatalog.Classify(error).Code; }
}
var foreignDxfInputs = new byte[][] {
    "%PDF-1.7\n"u8.ToArray(), [137,80,78,71,13,10,26,10],
    [255,216,255,224], [80,75,3,4], [80,75,5,6]
};
Assert(foreignDxfInputs.All(bytes => ReadFailureCode(bytes, false) == "DXF-1007" &&
       ReadFailureCode(bytes, true) == "DXF-1007") &&
       ReadFailureCode("AutoCAD Binary DXF\r\n"u8.ToArray(), false) == "DXF-1002" &&
       ReadFailureCode("This is not a pair\ntext\n"u8.ToArray(), false) != "DXF-1007" &&
       DxfDiagnosticCatalog.Classify(new FormatException("Recognized PDF file signature")).Code != "DXF-1007",
       "Known foreign signatures are distinct from binary DXF and malformed text, including diagnostic mode");
Console.WriteLine("DXF foreign signature PASS: PDF, PNG, JPEG and ZIP distinct from binary DXF");
var pairFixture = File.ReadAllBytes(Path.Combine("tests", "fixtures", "diagnostics", "broken-entity-pair.dxf"));
var pairText = System.Text.Encoding.UTF8.GetString(pairFixture).ReplaceLineEndings("\n");
var badPairOffset = pairText.IndexOf("\nBAD_CODE\n", StringComparison.Ordinal);
var stopLine = pairText[..(badPairOffset + 1)].Count(c => c == '\n') + 1;
byte[] Utf8Prefix(string text) => System.Text.Encoding.UTF8.GetBytes(text);
DxfImportResult DiagnosePrefix(string text) =>
    DxfFileReader.ReadConfirmedDiagnosticPrefix(Utf8Prefix(text)).Document;
var confirmed = DxfFileReader.ReadConfirmedDiagnosticPrefix(pairFixture);
Assert(RefusesDxf(() => DxfFileReader.Read(pairFixture)) &&
       confirmed.AcadVersion == "AC1032" && confirmed.Document.InsUnits == 4 &&
       confirmed.Document.Shapes.Single() is DxfCircle { Layer: "KEPT", Radius: 20 } &&
       confirmed.Document.ReadAudit is { DiagnosticOnly: true, PreviewEntities: 1, SkippedEntities: 1,
           PairStop: { MissingValue: false } stop } && stop.CodeLine == stopLine,
       "Strict import rejects broken pair; opt-in prefix excludes the current and every later object");
var noValue = DiagnosePrefix(pairText[..badPairOffset] + "\n8\n");
Assert(noValue.Shapes.Count == 1 && noValue.ReadAudit?.PairStop == new DxfPairStop(stopLine, true),
       "A missing value line stops at the same trusted boundary");
var crlf = DiagnosePrefix(pairText.ReplaceLineEndings("\r\n")).ReadAudit;
Assert(crlf == confirmed.Document.ReadAudit, "Physical line count is consistent for LF and CRLF");

var beforeLegacy = pairText[..pairText.IndexOf("\n0\nSPLINE", StringComparison.Ordinal)];
var poly = "\n0\nPOLYLINE\n8\nLEGACY\n70\n0\n0\nVERTEX\n10\n0\n20\n0" +
           "\n0\nVERTEX\n10\n30\n20\n0\n0\nSEQEND";
var incompleteLegacy = DiagnosePrefix(beforeLegacy + poly + "\n5");
Assert(incompleteLegacy.Shapes.Count == 1 && incompleteLegacy.Shapes.Single().Layer == "KEPT",
       "An interrupted SEQEND cannot certify its parent POLYLINE");
var completeLegacy = DiagnosePrefix(beforeLegacy + poly + "\n0\nLINE\n10");
Assert(completeLegacy.Shapes.Count == 2 &&
       completeLegacy.Shapes[1] is DxfPolyline { Layer: "LEGACY", Vertices.Count: 2 },
       "A POLYLINE is counted only after its full SEQEND and the next entity marker");

foreach (var blocked in new[]
{
    pairText.Replace("70\n4\n0\nENDSEC", "70\n0\n0\nENDSEC"),
    pairText.Replace("70\n4\n0\nENDSEC", "70\n4\n9\n$INSUNITS\n70\n4\n0\nENDSEC"),
    pairText.Replace("AC1032", "AC9999"),
    pairText.Replace("1\nAC1032", "X\nAC1032"),
    pairText.Replace("2\nENTITIES", "2\nOBJECTS"),
    pairText.Replace("0\nSPLINE", "0\nINSERT"),
    pairText.Replace("BAD_CODE", "999"),
    beforeLegacy + "\n0\nENDSEC\n999"
})
    Assert(RefusesDxf(() => DiagnosePrefix(blocked)), "Unconfirmed DXF prefix must fail closed");
Assert(RefusesDxf(() => DxfFileReader.ReadConfirmedDiagnosticPrefix([.. pairFixture, 0xff])) &&
       RefusesDxf(() => DxfFileReader.ReadConfirmedDiagnosticPrefix(
           [.. System.Text.Encoding.ASCII.GetBytes("AutoCAD Binary DXF"), .. pairFixture])),
       "Whole-file decoding remains strict, including bytes after the structural stop");
var withoutPrefixWarnings = confirmed.Document with { Warnings = [] };
var prefixHistory = new DxfPreviewHistory(withoutPrefixWarnings);
Assert(prefixHistory.Current.ReadAudit?.PairStop?.CodeLine == stopLine &&
       !prefixHistory.CanUndo &&
       GeometryPreflight.Inspect(withoutPrefixWarnings, new Sheet(200, 130)).Status == GeometryPreflightStatus.Rejected &&
       RefusesDxf(() => PreviewDxfExporter.ValidateDocument(withoutPrefixWarnings)) &&
       RefusesDxf(() => PreviewCircleHoleEditor.AddHole(withoutPrefixWarnings, new PreviewPoint(100,50), 20)) &&
       RefusesDxf(() => CutProjectDxfWorkspaceCodec.SerializeEditedDocument(withoutPrefixWarnings)) &&
       pairFixture.SequenceEqual(File.ReadAllBytes(Path.Combine("tests", "fixtures", "diagnostics", "broken-entity-pair.dxf"))),
       "Typed prefix is read-only despite filtered warnings; source bytes stay unchanged");
var prefixLocation = new DxfDiagnosticFinding(DxfDiagnosticCatalog.ByCode("DXF-1005"),
    "Технический текст не определяет привязку: строка №999.", DxfDiagnosticSeverity.Error,
    SourcePairStop: noValue.ReadAudit?.PairStop);
Assert(prefixLocation.LocationRu.Contains($"строка кода группы №{stopLine}.") &&
       !prefixLocation.LocationRu.Contains("999") &&
       prefixLocation.LocationRu.Contains("Координаты проблемы: не определены") &&
       DxfDiagnosticReport.Format([prefixLocation]).Contains(prefixLocation.LocationRu) &&
       !((prefixLocation with { SourcePairStop = null }).LocationRu.Contains("строка")),
       "A typed source line anchors the partial DXF report without inferring geometry from message text");
Console.WriteLine("DXF prefix location PASS: typed source line, no inferred drawing coordinates");
Console.WriteLine("DXF confirmed prefix PASS: strict rejection, hard stop, POLYLINE boundary, metadata and read-only gates");

// Exact duplicate repair is offered only if no guessing or snapping is needed.
string[] repairLines =
[
    "0","LINE","8","CUT","10","0","20","0","11","100","21","0",
    "0","LINE","8","CUT","10","100","20","0","11","100","21","70",
    "0","LINE","8","CUT","10","100","20","70","11","0","21","70",
    "0","LINE","8","CUT","10","0","20","70","11","0","21","0",
    "0","LINE","8","CUT","10","100","20","0","11","0","21","0",
    "0","LINE","8","CUT","10","0","20","0","11","100","21","0"
];
var repairSource = DxfReader.Parse(SafeEntityDxf(repairLines));
var malformedEmbedded = SafeEntityDxf(
    "0","LWPOLYLINE","8","PART","90","4","70","1","10","10","20","10",
    "10","50","20","10","10","50","20","40","10","10","20","40").Replace(
        "$INSUNITS\n70\n4", "$INSUNITS\n70\n4\n9\n$ACADVER\n1\nAC1015\n9\n$ACADVER\n1\nAC1032");
var repairProposal = PreviewDuplicateLineRepair.Propose(new DxfPreviewHistory(repairSource).Current, 0.01);
Assert(repairProposal.Removed == 2 && repairSource.Shapes.Count == 6 &&
       repairProposal.Document.Shapes.SequenceEqual(repairSource.Shapes.Take(4)),
       "Repair preserves the first LINE, its orientation, layer and exact coordinates");
Assert(repairProposal.BeforeCount == 6 &&
       repairProposal.Changes.Select(c => (c.RemovedNumber, c.KeptNumber)).SequenceEqual([(5, 1), (6, 1)]) &&
       repairProposal.Changes[0].RemovedLine.Start == repairProposal.Changes[0].KeptLine.End &&
       repairProposal.Changes[0].RemovedLine.End == repairProposal.Changes[0].KeptLine.Start &&
       repairProposal.Changes[1].RemovedLine == repairProposal.Changes[1].KeptLine,
       "Repair identifies exact before-snapshot LINE numbers and preserves each direction");
var repairedRings = PreviewDxfExporter.ValidateDocument(repairProposal.Document, 0.01);
Assert(Math.Abs(PreviewContourTopology.Analyze(repairedRings, 0.01).NetAreaMm2 - 7000) < 1e-8,
       "Repaired contour has the exact expected area");
var repairHistory = new DxfPreviewHistory(repairSource);
repairHistory.Push(repairProposal.Document);
Assert(repairHistory.Undo().ReadAudit == repairSource.ReadAudit &&
       repairHistory.Redo().ReadAudit == repairProposal.Document.ReadAudit &&
       repairHistory.Current.Shapes.Count == 4,
       "Deduplication is one reversible document edit");
var duplicateUndo = repairHistory.Undo();
Assert(RefusesDxf(() => PreviewDxfExporter.ValidateDocument(duplicateUndo, 0.01)),
       "Undo restores the duplicate-bearing snapshot and refuses safe DXF export");
var duplicateRedoPaths = PreviewDxfExporter.ValidateDocument(repairHistory.Redo(), 0.01);
var duplicateReopenedPaths = PreviewDxfRoundTripVerifier.Verify(duplicateRedoPaths,
    PreviewDxfExporter.Export(duplicateRedoPaths, 0.01), 0.01);
Assert(duplicateReopenedPaths.Count == 1 &&
       Math.Abs(PreviewContourTopology.Analyze(duplicateReopenedPaths, 0.01).NetAreaMm2 - 7000) < 1e-8,
       "Redo allows export and verified reimport of the exact document without duplicates");
Console.WriteLine("DXF duplicate repair export PASS: rejected after Undo, verified after Redo");
bool RefusesRepair(DxfImportResult doc)
{
    try { _ = PreviewDuplicateLineRepair.Propose(doc, 0.01); return false; }
    catch (FormatException) { return true; }
}
var crossLayerOnly = repairLines.Take(60).ToArray();
crossLayerOnly[51] = "ANNOTATION";
var almostDuplicate = repairLines.Take(60).ToArray();
almostDuplicate[53] = "100.000001";
var intersecting = repairLines.Concat(new[]
{
    "0","LINE","8","OTHER","10","50","20","-10","11","150","21","-10",
    "0","LINE","8","OTHER","10","150","20","-10","11","150","21","60",
    "0","LINE","8","OTHER","10","150","20","60","11","50","21","60",
    "0","LINE","8","OTHER","10","50","20","60","11","50","21","-10"
}).ToArray();
Assert(RefusesRepair(partialWithFilteredWarnings) && RefusesRepair(repairSource with { InsUnits = 1 }) &&
       RefusesRepair(repairProposal.Document) &&
       RefusesRepair(DxfReader.Parse(SafeEntityDxf(crossLayerOnly))) &&
       RefusesRepair(DxfReader.Parse(SafeEntityDxf(almostDuplicate))) &&
       RefusesRepair(DxfReader.Parse(SafeEntityDxf(intersecting))),
       "Repair rejects partial sources, unconfirmed units, different layers, near matches and intersections");

var exactDiagnosticPairs = PreviewDuplicateLineRepair.FindExactDuplicates(repairSource);
Assert(exactDiagnosticPairs.SequenceEqual(repairProposal.Changes) &&
       PreviewDuplicateLineRepair.FindExactDuplicates(partialWithFilteredWarnings).Count == 0 &&
       PreviewDuplicateLineRepair.FindExactDuplicates(DxfReader.Parse(SafeEntityDxf(crossLayerOnly))).Count == 0 &&
       PreviewDuplicateLineRepair.FindExactDuplicates(DxfReader.Parse(SafeEntityDxf(almostDuplicate))).Count == 0 &&
       PreviewDuplicateLineRepair.FindExactDuplicates(DxfReader.Parse(SafeEntityDxf(intersecting))).Count == 2,
       "Known locations prove exact duplicates only, independently of whether a repair can be verified");
var locatedFinding = new DxfDiagnosticFinding(DxfDiagnosticCatalog.ByCode("GEO-3002"),
    "Точная пара", DxfDiagnosticSeverity.Warning, "CUT", exactDiagnosticPairs[0]);
Assert(locatedFinding.LocationRu.Contains("(0; 0) → (100; 0) мм; LINE №1 и №5") &&
       DxfDiagnosticReport.Format([locatedFinding]).Contains(locatedFinding.LocationRu),
       "Structured anchor provides identical exact location in UI and exported report");

DxfImportResult GapFixture(params (Point2 Start, Point2 End)[] edges)
{
    var shapes = edges.Select(e => new DxfLine("OUTER", e.Start, e.End)).ToArray();
    return new DxfImportResult(shapes, [], 4) { ReadAudit = new(shapes.Length, 0, false) };
}
var openOutline = GapFixture((new(10.2, 10), new(190, 10)), (new(190, 10), new(190, 120)),
    (new(190, 120), new(10, 120)), (new(10, 120), new(10, 10)));
var gapRepair = PreviewLineGapRepair.Propose(openOutline, 0.3, 0.01);
Assert(gapRepair.Document.Shapes.Count == 5 && gapRepair.Document.Shapes.Take(4).SequenceEqual(openOutline.Shapes) &&
       gapRepair.AddedLine == new DxfLine("OUTER", new(10, 10), new(10.2, 10)) &&
       Math.Abs(gapRepair.GapMm - 0.2) < 1e-9 &&
       Math.Abs(gapRepair.NetAreaMm2 - 19800) < 1e-8,
       "Single-gap repair adds the exact connector without moving original vertices");
bool GapRefuses(DxfImportResult candidate, double range)
{
    try { _ = PreviewLineGapRepair.Propose(candidate, range, 0.01); return false; }
    catch (FormatException) { return true; }
}
DxfImportResult WithExtra(DxfImportResult source, params DxfLine[] extra) {
    var shapes = source.Shapes.Concat(extra).ToArray();
    return source with { Shapes = shapes, ReadAudit = new(shapes.Length, 0, false) };
}
DxfImportResult ClosedLines(params Point2[] points) => GapFixture(points
    .Select((point, i) => (point, points[(i + 1) % points.Length])).ToArray());
var bowTieClosed = ClosedLines(new(10, 10), new(110, 110), new(10, 110), new(110, 10));
var locatedCrossing = DxfLineCrossingDiagnostic.Find(bowTieClosed);
Assert(locatedCrossing == new DxfLineCrossing("OUTER", 1, 3, new(60, 60)) &&
       DxfLineCrossingDiagnostic.Find(ClosedLines(new(0.125, 0), new(100.125, 100),
           new(0.125, 100), new(100.125, 0)))?.Position == new Point2(50.125, 50),
       "A proper LINE interior crossing uses source numbering and exact grid predicates");
var crossingFinding = new DxfDiagnosticFinding(DxfDiagnosticCatalog.ByCode("GEO-3003"),
    "Single proper crossing", DxfDiagnosticSeverity.Error, "OUTER", LineCrossing: locatedCrossing);
Assert(crossingFinding.LocationRu.Contains("LINE №1 и №3: (60; 60) мм") &&
       DxfDiagnosticReport.Format([crossingFinding], english: true)
           .Contains("LINE #1 and #3: (60; 60) mm"),
       "Verified crossing location is available to the RU/EN report");
Assert(DxfLineCrossingDiagnostic.Find(ClosedLines(new(0, 0), new(100, 0), new(100, 100),
           new(50, 0), new(0, 100))) is null &&
       DxfLineCrossingDiagnostic.Find(ClosedLines(new(0, 0), new(100, 0), new(50, 0),
           new(100, 100), new(0, 100))) is null &&
       DxfLineCrossingDiagnostic.Find(ClosedLines(new(0, 100), new(59, -81), new(-95, 31),
           new(95, 31), new(-59, -81))) is null &&
       DxfLineCrossingDiagnostic.Find(ClosedLines(new(0.0001, 0), new(100, 100),
           new(0, 100), new(100, 0))) is null &&
       DxfLineCrossingDiagnostic.Find(WithExtra(bowTieClosed, new DxfLine("OUTER", new(10, 10), new(20, 10)))) is null &&
       DxfLineCrossingDiagnostic.Find(bowTieClosed with { ReadAudit = new(4, 1, false) }) is null &&
       DxfLineCrossingDiagnostic.Find(bowTieClosed with { InsUnits = null }) is null,
       "Touch, overlap, multiple crossings, off-grid, branch, partial and unconfirmed units get no marker");
Console.WriteLine("DXF single LINE crossing location PASS: exact grid predicates, bounded scope and no ambiguous marker");

var bowTieGap = GapFixture((new(0.2, 0), new(100, 100)), (new(100, 100), new(0, 100)),
    (new(0, 100), new(100, 0)), (new(100, 0), new(0, 0)));
var disjointGap = WithExtra(openOutline,
    new("OUTER", new(200, 200), new(300, 200)), new("OUTER", new(300, 200), new(300, 300)),
    new("OUTER", new(300, 300), new(200, 200)));
Assert(GapRefuses(openOutline, 0.1) && GapRefuses(openOutline, 2) &&
       GapRefuses(partialWithFilteredWarnings, 0.3) && GapRefuses(openOutline with { InsUnits = 1 }, 0.3) &&
       GapRefuses(repairProposal.Document, 0.3) && GapRefuses(repairSource, 0.3) &&
       GapRefuses(WithExtra(openOutline, new DxfLine("OUTER",new(190,120),new(187,121))), 0.3) &&
       GapRefuses(disjointGap, 0.3) && GapRefuses(bowTieGap, 0.3),
       "Rejects excessive gaps, partial inputs, closed shapes, duplicates, branches, multiple components and self-intersection");
bool ambiguousEmbeddedRejected = false;
try { _ = CutProjectDxfWorkspaceCodec.Create(malformedEmbedded, new Sheet(100, 100),
    new SheetLineAssignmentRegister(), new SheetUShapeAssignmentRegister(),
    new SheetChainAssignmentRegister(), new SheetMixedChainAssignmentRegister()); }
catch (FormatException error) { ambiguousEmbeddedRejected = DxfDiagnosticCatalog.Classify(error).Code == "DXF-1006"; }
Assert(ambiguousEmbeddedRejected, "Embedded DXF cannot contain ambiguous encoding metadata");

var gapHistory = new DxfPreviewHistory(openOutline);
gapHistory.Push(gapRepair.Document);
Assert(gapHistory.Undo().Shapes.SequenceEqual(openOutline.Shapes) &&
       gapHistory.Redo().Shapes.Last() == gapRepair.AddedLine,
       "One connector is committed as a single reversible history step");

var reportEntries = new DxfDiagnosticFinding[]
{
    new(DxfDiagnosticCatalog.ByCode("DXF-1005"), "Объект пропущен.", DxfDiagnosticSeverity.Error, "CUT"),
    new(DxfDiagnosticCatalog.ByCode("DXF-2001"), "Один объект виден.", DxfDiagnosticSeverity.Information)
};
var searchableReport = new DxfDiagnosticFinding[]
{
    new(DxfDiagnosticCatalog.ByCode("DXF-1003"), "Invalid number; incidental DXF-2004", DxfDiagnosticSeverity.Error, "CUT"),
    new(DxfDiagnosticCatalog.ByCode("DXF-2004"), "Unsupported entity SPLINE skipped", DxfDiagnosticSeverity.Error),
    new(DxfDiagnosticCatalog.ByCode("DXF-2001"), "Preview complete", DxfDiagnosticSeverity.Information),
};
bool SearchHasOnly(string query, string code, DxfDiagnosticSeverity? severity = null) =>
    DxfDiagnosticReport.Select(searchableReport, severity, query) is [var hit] && hit.Help.Code == code;
Assert(DxfDiagnosticReport.Select(searchableReport, query: "  \t ").Length == 3 &&
       DxfDiagnosticReport.Select(searchableReport, query: "absentxyz").Length == 0 &&
       SearchHasOnly("dxf-2004", "DXF-2004") &&
       SearchHasOnly("повреждена СТРУКТУРА", "DXF-1003") &&
       SearchHasOnly("unsupported entity spline", "DXF-2004", DxfDiagnosticSeverity.Error) &&
       SearchHasOnly("CUT Error", "DXF-1003") &&
       DxfDiagnosticReport.Select(searchableReport, DxfDiagnosticSeverity.Information, "DXF-2004").Length == 0,
       "Offline diagnostic query intersects severity, exact code, RU/EN text, and entity type");
var searchedReport = DxfDiagnosticReport.Format(searchableReport, DxfDiagnosticSeverity.Error, "  DXF-2004 ");
Assert(searchedReport.Contains("Поиск: DXF-2004") && searchedReport.Contains("1 из 3") &&
       searchedReport.Contains("DXF-2004:") && !searchedReport.Contains("DXF-1003:") &&
       !searchedReport.Contains("DXF-2001:") && searchedReport.Contains("Не является разрешением на резку"),
       "Exported diagnostic report uses exactly the visible search and severity");
Console.WriteLine("DXF diagnostic search PASS: exact code, RU/EN, severity, and exported subset");

var anchoredUnsupported = searchableReport[1] with { FirstEntityRecordLine = 27 };
var enDetails = DxfDiagnosticReport.DescribeFinding(anchoredUnsupported, english: true);
var enExport = DxfDiagnosticReport.Format([searchableReport[0], anchoredUnsupported],
    DxfDiagnosticSeverity.Error, "unsupported entity spline", english: true);
Assert(enExport.Contains(enDetails) && enExport.Contains("Search: unsupported entity spline") &&
       enExport.Contains("Report entries: 1 of 2.") && enExport.Contains("Not clearance for cutting.") &&
       enExport.Contains("DXF-2004:") && !enExport.Contains("DXF-1003:") &&
       enDetails.Contains("Error: validation failed") &&
       enDetails.Contains("start of the first affected entity, line 27. Problem coordinates: unknown.") &&
       enDetails.Contains("How to address it: ") &&
       enDetails.Contains("Repair availability: Automatic repair is not available.") &&
       enDetails.Contains("Technical details (original): Unsupported entity SPLINE skipped") &&
       DxfDiagnosticReport.DescribeFinding(anchoredUnsupported).Contains("строка №27."),
       "Offline English help and selected report agree without inventing coordinates or promising repair");
Console.WriteLine("DXF bilingual diagnostic help PASS: localized findings and export, technical evidence retained");

DxfDiagnosticFinding FindingWithSuggestion(string code) =>
    new(DxfDiagnosticCatalog.ByCode(code), "DXF file may contain arbitrary text and a repair claim.",
        DxfDiagnosticSeverity.Error);
var brokenPairHelp = FindingWithSuggestion("DXF-1003");
var openPathHelp = FindingWithSuggestion("GEO-3001");
var ambiguousJoinHelp = FindingWithSuggestion("GEO-3005");
var unsupportedHelp = FindingWithSuggestion("DXF-2004");
Assert(brokenPairHelp.Help.AdviceRu.Contains("Диагностика повреждённого DXF") &&
       brokenPairHelp.Help.AdviceEn.Contains("never reconstructed") &&
       brokenPairHelp.RepairGuidanceRu.Contains("не восстанавливаются") &&
       openPathHelp.RepairGuidanceRu.Contains("с подтверждением") &&
       ambiguousJoinHelp.RepairGuidanceRu.Contains("недоступно") &&
       unsupportedHelp.RepairGuidanceRu.Contains("недоступно") &&
       DxfDiagnosticReport.Format([brokenPairHelp, openPathHelp, ambiguousJoinHelp, unsupportedHelp])
           .Contains("Доступность ремонта: " + ambiguousJoinHelp.RepairGuidanceRu) &&
       !new[] { brokenPairHelp, openPathHelp, ambiguousJoinHelp, unsupportedHelp }
           .Any(f => f.Help.RepairAvailable),
       "Guidance separates read-only diagnostics and conditional checks from certified repair");
Console.WriteLine("DXF repair guidance PASS: current diagnostic options, confirmation, and no false repair");

// Whole catalog: end-user RU/EN output must contain the local help, not a
// generic fallback or words read from an arbitrary layer or group value.
Assert(DxfDiagnosticCatalog.All.Select(x => x.Code).ToHashSet().SetEquals(DxfDiagnosticChinese.Codes),
       "Every supported DXF diagnostic has a Chinese catalogue entry with no stale codes.");
foreach (var entry in DxfDiagnosticCatalog.All)
{
    var finding = new DxfDiagnosticFinding(entry, "UNCLASSIFIED_LOCAL_DETAIL",
        DxfDiagnosticSeverity.Error);
    var zh = DxfDiagnosticChinese.For(entry.Code);
    var chinese = DxfDiagnosticChinese.Format([finding], DxfDiagnosticSeverity.Error, zh.Title);
    Assert(chinese.Contains(entry.Code + ": " + zh.Title) && chinese.Contains("原因：" + zh.Explanation)
        && chinese.Contains("处理建议：" + zh.Advice) && chinese.Contains("本地报告，不表示可切割。")
        && chinese.Contains("技术详情（原文）：UNCLASSIFIED_LOCAL_DETAIL"),
        "Chinese report shares the local filter and preserves the exact technical text: " + entry.Code);
    foreach (var english in new[] { false, true })
    {
        var report = DxfDiagnosticReport.Format([finding], DxfDiagnosticSeverity.Error, entry.Code, english);
        Assert(report.Contains(entry.Code, StringComparison.Ordinal) &&
               report.Contains(english ? entry.TitleEn : entry.TitleRu, StringComparison.Ordinal) &&
               report.Contains(english ? entry.ExplanationEn : entry.ExplanationRu, StringComparison.Ordinal) &&
               report.Contains(english ? entry.AdviceEn : entry.AdviceRu, StringComparison.Ordinal) &&
               report.Contains(english ? finding.RepairGuidanceEn : finding.RepairGuidanceRu, StringComparison.Ordinal) &&
               report.Contains("UNCLASSIFIED_LOCAL_DETAIL", StringComparison.Ordinal) &&
               DxfDiagnosticReport.Select([finding], null, "DXF-9999").Length == 0,
               "Offline UX exposes exact local catalogue guidance: " + entry.Code);
    }
}
Console.WriteLine("DXF Chinese diagnostic catalog PASS: all stable codes, Chinese search and unchanged original detail");
foreach (var (reason, code) in new[]
{
    ("Unclassified topology problem.", "GEO-3099"),
    ("Intersection of boundaries.", "GEO-3003"),
    ("", "GEO-3099"),
    ("Repeated segment.", "GEO-3002"),
    ("Open chain in segment graph.", "GEO-3001")
})
{
    var rawIssue = "Layer Duplicate: Open chain: " + reason;
    var finding = DxfDiagnosticCatalog.CreateDocumentFinding(branchDrawing, rawIssue, DxfDiagnosticSeverity.Error);
    Assert(finding.Help.Code == code && finding.Layer == "Duplicate: Open chain" &&
           finding.TechnicalMessage == rawIssue && finding.LocationEn == "Problem coordinates: unknown" &&
           !finding.Help.RepairAvailable && finding.LinePair is null && finding.LineCrossing is null,
           "DXF layer is a location only; actual reason determines the stable finding: " + reason);
}
var unverifiedLayer = DxfDiagnosticCatalog.CreateDocumentFinding(branchDrawing,
    "Layer Other open chain: Unclassified topology problem.", DxfDiagnosticSeverity.Error);
Assert(unverifiedLayer.Help.Code == "GEO-3099" && unverifiedLayer.Layer is null &&
       unverifiedLayer.RepairGuidanceEn == "Automatic repair is not available." && !branchHistory.CanUndo,
       "Unverified diagnostic cannot acquire an invented layer, coordinates or repair");
var degenerateNamedOpen = DxfReader.Parse(SafeEntityDxf(
    "0", "LINE", "8", "Open chain: Duplicate", "10", "15", "20", "15", "11", "15", "21", "15"));
var degenerateInspection = MixedContourAssembler.Assemble(degenerateNamedOpen.Shapes);
var realUnknown = DxfDiagnosticCatalog.CreateDocumentFinding(degenerateNamedOpen,
    degenerateInspection.Warnings.Single(), DxfDiagnosticSeverity.Error);
Assert(!degenerateInspection.Complete && realUnknown.Help.Code == "GEO-3099" &&
       realUnknown.Layer == "Open chain: Duplicate" && !realUnknown.Help.RepairAvailable,
       "An actual zero-length DXF LINE must not get close-the-gap advice from its layer name");
Console.WriteLine("DXF offline catalogue contract PASS: stable IDs, RU/EN report and fail-closed guidance");


var fullDiagnosticText = DxfDiagnosticReport.Format(reportEntries);
var filteredDiagnosticText = DxfDiagnosticReport.Format(reportEntries, DxfDiagnosticSeverity.Error);
Assert(fullDiagnosticText.Contains("DXF-1005") && fullDiagnosticText.Contains("DXF-2001") &&
       filteredDiagnosticText.Contains("DXF-1005") && !filteredDiagnosticText.Contains("DXF-2001") &&
       filteredDiagnosticText.Contains("1 из 2") && filteredDiagnosticText.Contains("Слой: CUT") &&
       filteredDiagnosticText.Contains("Не является разрешением на резку"),
       "Filtered export reports only visible entries without implying approval");

var diagnosticTemp = Directory.CreateTempSubdirectory("aicutpro-report-check-");
try
{
    var exportedReport = Path.Combine(diagnosticTemp.FullName, "diagnostics.txt");
    var originalDxf = Path.Combine(diagnosticTemp.FullName, "source.dxf");
    File.WriteAllBytes(originalDxf, partialBytes);
    await DxfDiagnosticReport.SaveNewTextFileAsync(exportedReport, filteredDiagnosticText);
    var outputBytes = File.ReadAllBytes(exportedReport);
    Assert(new System.Text.UTF8Encoding(false, true).GetString(outputBytes) == filteredDiagnosticText,
           "UTF-8 report round-trips Cyrillic text without BOM");
    bool refusedExisting = false, refusedDxf = false;
    try { await DxfDiagnosticReport.SaveNewTextFileAsync(exportedReport, fullDiagnosticText); }
    catch (IOException) { refusedExisting = true; }
    try { await DxfDiagnosticReport.SaveNewTextFileAsync(originalDxf, fullDiagnosticText); }
    catch (ArgumentException) { refusedDxf = true; }
    Assert(refusedExisting && refusedDxf && Directory.GetFiles(diagnosticTemp.FullName).Length == 2 &&
           File.ReadAllBytes(exportedReport).SequenceEqual(outputBytes) &&
           File.ReadAllBytes(originalDxf).SequenceEqual(partialBytes),
           "Export refuses overwrite and DXF paths without leaving temporary files");
}
finally { diagnosticTemp.Delete(recursive: true); }

var unclosedSection = DxfReader.Parse(string.Join("\n", new[]
{
    "0","SECTION","2","HEADER","9","$INSUNITS","70","4","0","ENDSEC",
    "0","SECTION","2","ENTITIES",
    "0","LWPOLYLINE","90","4","70","1",
    "10","0","20","0","10","10","20","0",
    "10","10","20","10","10","0","20","10"
}));
Assert(unclosedSection.Shapes.Count == 1 &&
       unclosedSection.Warnings.Any(w=>w.Contains("unterminated or malformed SECTION")),
       "Truncated ENTITIES section remains diagnostic-only with a blocking warning");
var unclosedPreflight = GeometryPreflight.Inspect(unclosedSection,new Sheet(100,100));
Assert(unclosedPreflight.Status == GeometryPreflightStatus.Rejected &&
       unclosedPreflight.BlockingIssues.Any(issue => issue.Contains("unterminated")) &&
       !unclosedPreflight.CanGenerateMachineCommands,
       "Incomplete DXF must be rejected by preflight with an explicit reason");
bool unclosedExportBlocked=false;
try { PreviewDxfExporter.ValidateDocument(unclosedSection); }
catch (FormatException) {unclosedExportBlocked=true;}
Assert(unclosedExportBlocked,
       "Incomplete DXF cannot be saved as a verified edited drawing");

// B1 structural DXF guards: nested sections, unmatched terminators and
// geometry after EOF must never be accepted for edited drawing export.
var nestedSections = DxfReader.Parse(string.Join("\n", new[]
{
    "0","SECTION","2","HEADER","9","$INSUNITS","70","4",
    "0","SECTION","2","ENTITIES",
    "0","LWPOLYLINE","90","4","70","1",
    "10","0","20","0","10","10","20","0",
    "10","10","20","10","10","0","20","10",
    "0","ENDSEC","0","EOF"
}));
Assert(nestedSections.Warnings.Any(w=>w.Contains("nested or malformed SECTION")),
       "Nested DXF sections are flagged and cannot silently validate");
bool nestedExportBlocked = false;
try { PreviewDxfExporter.ValidateDocument(nestedSections); }
catch (FormatException) { nestedExportBlocked = true; }
Assert(nestedExportBlocked, "Nested DXF sections must block verified export");
var unmatchedEndsec = DxfReader.Parse(string.Join("\n", new[]
{
    "0","ENDSEC","0","SECTION","2","HEADER","9","$INSUNITS","70","4",
    "0","ENDSEC","0","SECTION","2","ENTITIES","0","ENDSEC","0","EOF"
}));
Assert(unmatchedEndsec.Warnings.Any(w=>w.Contains("ENDSEC has no matching SECTION")),
       "Unmatched DXF ENDSEC is diagnosed explicitly");
var prematureEof = DxfReader.Parse(string.Join("\n", new[]
{
    "0","SECTION","2","HEADER","9","$INSUNITS","70","4",
    "0","ENDSEC","0","SECTION","2","ENTITIES",
    "0","EOF",
    "0","LINE","10","0","20","0","11","10","21","0"
}));
Assert(prematureEof.Shapes.Count == 0 &&
       prematureEof.Warnings.Any(w=>w.Contains("EOF occurs before ENDSEC")) &&
       prematureEof.Warnings.Any(w=>w.Contains("data after EOF")),
       "Premature EOF prevents trailing entities from entering the DXF model");
var trailingEofData = DxfReader.Parse(string.Join("\n", new[]
{
    "0","SECTION","2","HEADER","9","$INSUNITS","70","4","0","ENDSEC",
    "0","SECTION","2","ENTITIES",
    "0","LWPOLYLINE","90","4","70","1",
    "10","0","20","0","10","10","20","0",
    "10","10","20","10","10","0","20","10",
    "0","ENDSEC","0","EOF",
    "0","LINE","10","0","20","0","11","10","21","0"
}));
Assert(trailingEofData.Shapes.Count == 1 &&
       trailingEofData.Warnings.Any(w=>w.Contains("data after EOF")),
       "Data after EOF is not parsed as additional geometry");
bool trailingExportBlocked = false;
try { PreviewDxfExporter.ValidateDocument(trailingEofData); }
catch (FormatException) { trailingExportBlocked = true; }
Assert(trailingExportBlocked,
       "DXF with data after EOF cannot pass verified export");

// B1: unknown LWPOLYLINE flags must not be masked into a safe closed ring.
var unsupportedPolylineFlags = DxfReader.Parse(SafeEntityDxf(
    "0","LWPOLYLINE","90","4","70","131",
    "10","0","20","0","10","10","20","0",
    "10","10","20","10","10","0","20","10"));
Assert(unsupportedPolylineFlags.Shapes.Count == 0 &&
       unsupportedPolylineFlags.Warnings.Any(w => w.Contains("Unsupported LWPOLYLINE flags")),
       "Unsupported LWPOLYLINE flags must skip the complete entity");
var supportedPolylineFlag = DxfReader.Parse(SafeEntityDxf(
    "0","LWPOLYLINE","90","4","70","1",
    "10","0","20","0","10","10","20","0",
    "10","10","20","10","10","0","20","10"));
Assert(supportedPolylineFlag.Shapes.Count == 1 &&
       supportedPolylineFlag.Shapes[0] is DxfPolyline { Closed: true } &&
       supportedPolylineFlag.Warnings.Count == 0,
       "Supported closed LWPOLYLINE remains readable after stricter flag parsing");

// B1: a second ENTITIES section is ambiguous. Preserve geometry for
// diagnostic preview, but block topology-verified export and CAM preflight.
var duplicateEntitiesSections = DxfReader.Parse(string.Join("\n", new[]
{
    "0","SECTION","2","HEADER","9","$INSUNITS","70","4","0","ENDSEC",
    "0","SECTION","2","ENTITIES",
    "0","LWPOLYLINE","90","4","70","1",
    "10","0","20","0","10","10","20","0",
    "10","10","20","10","10","0","20","10",
    "0","ENDSEC",
    "0","SECTION","2","ENTITIES",
    "0","CIRCLE","10","5","20","5","40","1",
    "0","ENDSEC","0","EOF"
}));
Assert(duplicateEntitiesSections.Shapes.Count == 2 &&
       duplicateEntitiesSections.Warnings.Any(w => w.Contains("multiple ENTITIES sections")),
       "Multiple ENTITIES sections remain visible for diagnosis but are warned");
var duplicateEntitiesPreflight = GeometryPreflight.Inspect(
    duplicateEntitiesSections, new Sheet(100,100));
Assert(duplicateEntitiesPreflight.Status == GeometryPreflightStatus.Rejected &&
       duplicateEntitiesPreflight.BlockingIssues.Any(w => w.Contains("multiple ENTITIES sections")),
       "Multiple ENTITIES sections cannot pass geometry preflight");
bool duplicateEntitiesExportRejected = false;
try { PreviewDxfExporter.ValidateDocument(duplicateEntitiesSections); }
catch (FormatException) { duplicateEntitiesExportRejected = true; }
Assert(duplicateEntitiesExportRejected,
       "Multiple ENTITIES sections must fail verified geometry export");

// B1: a single LWPOLYLINE vertex must never contain two bulge values.
// Selecting the last value silently alters the curvature and material area.
var duplicatedVertexBulge = DxfReader.Parse(SafeEntityDxf(
    "0","LWPOLYLINE","90","3","70","1",
    "10","0","20","0","42","0.2","42","0.5",
    "10","100","20","0","10","50","20","100"));
Assert(duplicatedVertexBulge.Shapes.Count == 0 &&
       duplicatedVertexBulge.Warnings.Any(w=>w.Contains("Duplicate LWPOLYLINE vertex bulge")),
       "Two bulge values on one DXF vertex must reject the entire ambiguous polyline");
var repeatedVertexBulges = DxfReader.Parse(SafeEntityDxf(
    "0","LWPOLYLINE","90","3","70","1",
    "10","0","20","0","42","0.2",
    "10","100","20","0","42","0.3",
    "10","50","20","100","42","0"));
Assert(repeatedVertexBulges.Shapes.Count==1 &&
       repeatedVertexBulges.Shapes[0] is DxfBulgedPolyline &&
       repeatedVertexBulges.Warnings.Count==1 &&
       repeatedVertexBulges.Warnings[0].Contains("preview-only"),
       "Separate per-vertex bulges remain valid and preview-only");
var duplicatedBulgePreflight = GeometryPreflight.Inspect(
    duplicatedVertexBulge,new Sheet(200,200));
Assert(duplicatedBulgePreflight.Status==GeometryPreflightStatus.Rejected &&
       duplicatedBulgePreflight.BlockingIssues.Any(x=>x.Contains("Duplicate LWPOLYLINE vertex bulge")),
       "Ambiguous bulge geometry cannot pass manufacturing preflight");
bool duplicatedBulgeExportBlocked = false;
try { PreviewDxfExporter.ValidateDocument(duplicatedVertexBulge); }
catch (FormatException) { duplicatedBulgeExportBlocked = true; }
Assert(duplicatedBulgeExportBlocked,
       "Ambiguous per-vertex curvature must block verified DXF export");

var unknownUnit = DxfReader.Parse("0\nSECTION\n2\nENTITIES\n0\nENDSEC\n0\nEOF");
Assert(unknownUnit.Warnings.Any(w => w.Contains("unspecified")), "Unknown units warning");
var rejectedArc = DxfReader.Parse("0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n0\nSECTION\n2\nENTITIES\n0\nLWPOLYLINE\n90\n2\n10\n0\n20\n0\n42\n0.5\n10\n10\n20\n0\n0\nENDSEC");
Assert(rejectedArc.Shapes.Count == 1 && rejectedArc.Shapes[0] is DxfBulgedPolyline && rejectedArc.Warnings.Any(),
       "Bulge arc preserved for inspection, never silently admitted to CAM");
var curvedPreview = DxfBulgePreview.Build((DxfBulgedPolyline)rejectedArc.Shapes[0]);
Assert(curvedPreview.Segments[0] is PreviewArc, "Bulge produces analytic preview arc");
Assert(!GeometryPreflight.Inspect(rejectedArc, new Sheet(100, 100)).CanGenerateMachineCommands,
       "Bulged DXF cannot directly generate machine commands");


static DxfImportResult Document(params DxfShape[] shapes) => new(shapes, [], 4);
static DxfPolyline Closed(string layer, params Point2[] pts) => new(layer, pts, true);
var rectangle = Closed("CUT",new Point2(0,0),new Point2(200,0),new Point2(200,100),new Point2(0,100));
var innerHole = Closed("HOLE",new Point2(20,20),new Point2(40,20),new Point2(40,40),new Point2(20,40));
var circleHole = new DxfCircle("HOLE",new Point2(100,50),10);
var analyzed = ProfileAnalyzer.Analyze(Document(rectangle,innerHole,circleHole));
Assert(analyzed.Profiles.Count == 1, "One outer profile");
Assert(analyzed.Profiles[0].InnerPolygons.Count == 1, "One inner polygon");
Assert(analyzed.Profiles[0].CircularHoles.Count == 1, "One circular hole");
Assert(Math.Abs(analyzed.Profiles[0].OuterAreaMm2-20000)<1e-8,"Correct outer area");
Assert(Math.Abs(analyzed.Profiles[0].NetAreaMm2-(20000-400-Math.PI*100))<1e-8,"Correct net area");
var separate = ProfileAnalyzer.Analyze(Document(rectangle,
    Closed("CUT",new Point2(300,0),new Point2(350,0),new Point2(350,50),new Point2(300,50))));
Assert(separate.Profiles.Count==2,"Two separate parts");
var touching=ProfileAnalyzer.Analyze(Document(rectangle,
    Closed("CUT",new Point2(200,50),new Point2(250,50),new Point2(250,70),new Point2(200,70))));
Assert(touching.Profiles.Count==0 && touching.Warnings.Count>0,"Touching contours rejected");
var crossing=ProfileAnalyzer.Analyze(Document(
    Closed("CUT",new Point2(0,0),new Point2(100,100),new Point2(0,100),new Point2(100,0))));
Assert(crossing.Profiles.Count==0 && crossing.Warnings.Count>0,"Self intersecting ring rejected");
var outsideHole=ProfileAnalyzer.Analyze(Document(rectangle,new DxfCircle("HOLE",new Point2(190,50),20)));
Assert(outsideHole.Profiles.Count==0 && outsideHole.Warnings.Count>0,"Hole crossing outside boundary rejected");
var unverifiedUnits=ProfileAnalyzer.Analyze(new DxfImportResult([rectangle],[],null));
Assert(unverifiedUnits.Profiles.Count==0,"Units must be millimetres");


var arcsDxf = string.Join("\n", new[]
{
    "0","SECTION","2","HEADER","9","$INSUNITS","70","4","0","ENDSEC",
    "0","SECTION","2","ENTITIES",
    "0","ARC","8","CURVES","10","100","20","100","40","25","50","350","51","10",
    "0","ENDSEC","0","EOF"
});
var arcsResult = DxfReader.Parse(arcsDxf);
Assert(arcsResult.Warnings.Count == 0, "Valid ARC DXF has no warnings");
Assert(arcsResult.Shapes.Count == 1 && arcsResult.Shapes[0] is DxfArc, "ARC recognized");
var arc = (DxfArc)arcsResult.Shapes[0];
var arcPreview = DxfArcPreview.Sample(arc);
Assert(arcPreview.Count > 2, "ARC preview has multiple points");
Assert(Math.Abs(arcPreview[0].X - arcPreview[^1].X) < 1e-8, "Wrapped ARC endpoints symmetric");
Assert(arcPreview.All(p => Math.Abs(Math.Sqrt((p.X-100)*(p.X-100)+(p.Y-100)*(p.Y-100))-25)<1e-8), "ARC preview points on circle");
var arcOnly = ProfileAnalyzer.Analyze(arcsResult);
Assert(arcOnly.Profiles.Count == 0, "Preview-only ARC never converted to manufacturing profile");
var malformedArc = DxfReader.Parse(arcsDxf.Replace("\n50\n350\n51\n10", "\n50\n350\n51\n350"));
Assert(malformedArc.Shapes.Count == 0 && malformedArc.Warnings.Count > 0, "Zero sweep ARC rejected");


// Geometry-only path preview: arc length, segment joining and strict rejection.
var quarterCircle = new PreviewArc(new PreviewPoint(0, 0), 10, 0, 90);
// From serialized DXF, analytic rings become separate display polylines.
var screenDxfText = SafeEntityDxf(
    ["0","LWPOLYLINE","8","MODEL","90","4","70","1","10","10","20","10",
     "10","90","20","10","10","90","20","70","10","10","20","70",
     "0","CIRCLE","8","MODEL","10","40","20","30","40","10"]);
var screenDoc = DxfFileReader.Read(System.Text.Encoding.ASCII.GetBytes(screenDxfText)).Document;
var screenPreview = DxfVirtualContourPreview.Build(screenDoc, new Sheet(100, 100));
Assert(screenPreview.IsReadyForDisplay && !screenPreview.CanStartMachine &&
       screenPreview.Frames.Count == 2 && screenPreview.Frames[0].Depth == 1 &&
       screenPreview.Frames[0].ParentIndex == screenPreview.Frames[1].RingIndex &&
       !screenPreview.Frames[0].IsMaterialBoundary && screenPreview.Frames[1].IsMaterialBoundary &&
       Math.Abs(screenPreview.NetAreaMm2 - (4800 - 100 * Math.PI)) < 1e-8 &&
       Math.Abs(screenPreview.Frames[0].LengthMm - 20 * Math.PI) < 1e-8 &&
       Math.Abs(screenPreview.Frames[1].LengthMm - 280) < 1e-8 &&
       screenPreview.Frames[0].Polyline.Count > 10 && screenPreview.Frames[1].Polyline.Count == 5,
       "Validated rectangular DXF and round hole become two separate frames, hole first, with analytic metrics");

var explicitArcScreenDoc = DxfFileReader.Read(File.ReadAllBytes(Path.Combine("tests", "fixtures",
    "ocs", "r2000-explicit-arc-plus-z.dxf"))).Document;
var playback = new DxfContourScreenPlayback(screenPreview);
Assert(playback.Total == 2 && playback.VisibleCount == 2 && !playback.IsPlaying,
       "Opening preview shows the verified drawing, without starting playback");
playback.Reset();
playback.Step();
playback.AdvancePlayingFrame();
Assert(playback.VisibleCount == 1 && !playback.IsPlaying,
       "Manual step exposes precisely one ring; a stopped timer callback cannot advance");
playback.Play();
playback.Pause();
playback.AdvancePlayingFrame();
Assert(playback.VisibleCount == 1 && !playback.IsPlaying, "Pausing preserves visible rings");
playback.Play();
playback.AdvancePlayingFrame();
Assert(playback.VisibleCount == 2 && playback.IsComplete && !playback.IsPlaying,
       "Playback stops at the last ring without a transition to a new shape");
playback.Play();
Assert(playback.VisibleCount == 0 && playback.IsPlaying, "Known completed screen can replay from zero");
playback.ShowAll();
Assert(playback.IsComplete && !playback.IsPlaying, "Show all stops playback immediately");
var rejectedPlayback = new DxfContourScreenPlayback(DxfVirtualContourPreview.Build(screenDoc, new Sheet(1, 1)));
rejectedPlayback.Play();
rejectedPlayback.Step();
Assert(rejectedPlayback.Total == 0 && rejectedPlayback.VisibleCount == 0 &&
       !rejectedPlayback.IsPlaying && !rejectedPlayback.IsComplete,
       "Out-of-sheet preview cannot advance even through a direct playback request");
Console.WriteLine("DXF display playback PASS: step, pause, complete, replay and rejected preview");

var explicitArcScreen = DxfVirtualContourPreview.Build(explicitArcScreenDoc, new Sheet(100, 100));
Assert(explicitArcScreen.IsReadyForDisplay &&
       Math.Abs(explicitArcScreen.Frames.Single().LengthMm - (20 + 10 * Math.PI)) < 1e-8,
       "An externally written wraparound ARC is preserved in the screen trace length");
var arcOutOfSheet = DxfVirtualContourPreview.Build(explicitArcScreenDoc, new Sheet(39.99, 100));
Assert(!arcOutOfSheet.IsReadyForDisplay && arcOutOfSheet.Frames.Count == 0 &&
       arcOutOfSheet.Issues.Single().Contains("границы листа"),
       "Analytic ARC extrema block preview even when endpoints lie inside the sheet");
var badScreenSources = new[]
{
    screenDoc with { ReadAudit = null }, screenDoc with { InsUnits = 1 },
    DxfReader.Parse(screenDxfText.Replace("0\nEOF", "0\nBAD_END")),
    DxfReader.Parse(screenDxfText.Replace("40\n10", "40\n45")),
};
Assert(badScreenSources.All(d =>
{
    var refused = DxfVirtualContourPreview.Build(d, new Sheet(100, 100));
    return !refused.IsReadyForDisplay && refused.Frames.Count == 0 && refused.Issues.Count > 0;
}), "Unverified read, unconfirmed units, truncated stream and a crossing cutout all refuse the entire preview");
Assert(!VirtualToolpath.Sample(new PreviewPath([quarterCircle], false), double.Epsilon).IsValidForPreview &&
       !VirtualToolpath.Sample(new PreviewPath([quarterCircle], false), 0.01, maxPoints: 2).IsValidForPreview,
       "Unrepresentable chord steps and exhausted sample budgets never fall back to an inaccurate line");

Console.WriteLine("DXF virtual contour preview PASS: complete read, separate rings, analytic lengths and fail-closed bounds");

var fourCopies = DxfVirtualContourPreview.BuildCopies(screenDoc, new Sheet(175, 135), 4);
Assert(fourCopies.IsReadyForDisplay && !fourCopies.CanStartMachine &&
       fourCopies.CopyLayout is { MarginAndGapMm: 5 } copyGrid &&
       copyGrid.Copies.SequenceEqual(new DxfDisplayCopy[]
       {
           new(1, 5, 5, 85, 65), new(2, 90, 5, 170, 65),
           new(3, 5, 70, 85, 130), new(4, 90, 70, 170, 130)
       }) &&
       fourCopies.Frames.Count == 8 &&
       Math.Abs(fourCopies.NetAreaMm2 - 4 * screenPreview.NetAreaMm2) < 1e-8,
       "Four source copies fit in two rows with verified analytic envelopes and gaps");
foreach (var box in fourCopies.CopyLayout!.Copies)
{
    var rings = fourCopies.Frames.Where(f => f.CopyNumber == box.Number).ToArray();
    Assert(rings is [var hole, var shell] && hole.Depth == 1 && hole.ParentIndex == shell.RingIndex &&
           shell.Depth == 0 &&
           rings.Zip(screenPreview.Frames).All(pair => pair.First.LengthMm == pair.Second.LengthMm &&
               pair.First.Polyline.Zip(pair.Second.Polyline).All(points =>
                   Math.Abs(points.First.X - (points.Second.X - 10 + box.MinX)) < 1e-9 &&
                   Math.Abs(points.First.Y - (points.Second.Y - 10 + box.MinY)) < 1e-9)),
           "Each copy keeps its own parent/hole identity and exact relative screen geometry");
}
var refusedLayouts = new[]
{
    DxfVirtualContourPreview.BuildCopies(screenDoc, new Sheet(175, 135), 5),
    DxfVirtualContourPreview.BuildCopies(screenDoc, new Sheet(89.99, 135), 1),
    DxfVirtualContourPreview.BuildCopies(screenDoc, new Sheet(175, 135), 26),
    DxfVirtualContourPreview.BuildCopies(badScreenSources[0], new Sheet(175, 135), 2),
    DxfVirtualContourPreview.BuildCopies(explicitArcScreenDoc, new Sheet(19.99, 100), 1),
};
Assert(refusedLayouts.All(r => !r.IsReadyForDisplay && r.Frames.Count == 0 && r.CopyLayout is null),
       "No partial arrangement on count, incomplete input, oversized proposal or analytic ARC overflow");
Console.WriteLine("DXF display copies PASS: analytic envelope, separate hole ownership, two rows and all-or-nothing refusal");

var mixedInputs = new DxfDisplayInput[] { new("panel.dxf", screenDoc), new("arc.dxf", explicitArcScreenDoc) };
var screenGap = DxfVirtualContourPreview.BuildCopies(screenDoc, new Sheet(175, 135), 4, clearanceMm: 4);
Assert(screenGap.IsReadyForDisplay && screenGap.CopyLayout is { MarginAndGapMm: 4 } screenGapLayout &&
       screenGapLayout.Copies.SequenceEqual(new DxfDisplayCopy[] {
           new(1, 4, 4, 84, 64), new(2, 88, 4, 168, 64),
           new(3, 4, 68, 84, 128), new(4, 88, 68, 168, 128) }) &&
       Math.Abs(screenGap.NetAreaMm2 - fourCopies.NetAreaMm2) < 1e-8 && screenGap.Frames.Count == 8,
    "Custom clearance changes placement and preserves every contour and area");
var batchGap = DxfVirtualContourPreview.BuildBatch(mixedInputs, new Sheet(100, 100), clearanceMm: 4);
Assert(batchGap.IsReadyForDisplay && batchGap.CopyLayout is { MarginAndGapMm: 4 } gapBatchLayout &&
       gapBatchLayout.Copies.All(c => c.MinX >= 4 && c.MinY >= 4 && c.MaxX <= 96 && c.MaxY <= 96),
    "Batch uses the same explicit screen-only clearance");
Assert(new[]{
    DxfVirtualContourPreview.BuildCopies(screenDoc, new Sheet(175, 135), 4, clearanceMm: 6),
    DxfVirtualContourPreview.BuildCopies(screenDoc, new Sheet(175, 135), 1, clearanceMm: 0),
    DxfVirtualContourPreview.BuildBatch(mixedInputs, new Sheet(100, 100), clearanceMm: 101),
}.All(r => !r.IsReadyForDisplay && r.Frames.Count == 0 && r.CopyLayout is null),
    "Insufficient clearance and out-of-range values fail without a partial result");
Console.WriteLine("DXF display clearance PASS: custom envelope positions, unchanged rings, atomic refusal");
DxfScreenRecipeChecks.Run();
OfflineActivationChecks.Run();
OfflineActivationRequestChecks.Run();
var mixedDisplay = DxfVirtualContourPreview.BuildBatch(mixedInputs, new Sheet(100, 100));
Assert(mixedDisplay.IsReadyForDisplay && !mixedDisplay.CanStartMachine &&
       mixedDisplay.CopyLayout is { SourceNames: { } sourceNames } mixedLayout &&
       sourceNames.SequenceEqual(new[] { "panel.dxf", "arc.dxf" }) &&
       mixedLayout.Copies is [var firstMixedBox, var secondMixedBox] &&
       firstMixedBox == new DxfDisplayCopy(1, 5, 5, 85, 65, 1) &&
       secondMixedBox == new DxfDisplayCopy(2, 5, 70, secondMixedBox.MaxX, 90, 2) &&
       Math.Abs(secondMixedBox.MaxX - 15) < 1e-8 &&
       mixedDisplay.Frames.Where(f => f.SourceNumber == 1) is var panelFrames &&
       panelFrames.Count() == 2 && panelFrames.Single(f => f.Depth == 1).ParentIndex ==
           panelFrames.Single(f => f.Depth == 0).RingIndex &&
       mixedDisplay.Frames.Single(f => f.SourceNumber == 2) is { CopyNumber: 2, Depth: 0, ParentIndex: null },
       "Two distinct DXF sources keep identity and ownership and wrap below the actual row height");
var badBatchInput = DxfVirtualContourPreview.BuildBatch([mixedInputs[0], new("broken.dxf", badScreenSources[0])],
    new Sheet(100, 100));
var shortBatchSheet = DxfVirtualContourPreview.BuildBatch(mixedInputs, new Sheet(100, 94.99));
Assert(new[] { badBatchInput, shortBatchSheet }.All(r => !r.IsReadyForDisplay && r.Frames.Count == 0 &&
       r.CopyLayout is null && r.Issues.Single().Contains("Чертёж №2")) &&
       badBatchInput.Issues.Single().Contains("broken.dxf"),
       "The second invalid or nonfitting drawing rejects the entire batch and is identified");
Console.WriteLine("DXF display batch PASS: mixed source identity and ownership, row height, all-or-nothing refusal");
var mixedQuantities = DxfVirtualContourPreview.BuildBatch(
    [mixedInputs[0] with { Quantity = 2 }, mixedInputs[1]], new Sheet(200, 100));
var oversizedQuantity = DxfVirtualContourPreview.BuildBatch(
    [mixedInputs[0] with { Quantity = 13 }, mixedInputs[1] with { Quantity = 13 }], new Sheet(3000, 1000));
var zeroQuantity = DxfVirtualContourPreview.BuildBatch(
    [mixedInputs[0] with { Quantity = 0 }, mixedInputs[1]], new Sheet(200, 100));
var duplicateNames = DxfVirtualContourPreview.BuildBatch(
    [mixedInputs[0] with { Quantity = 24 }, mixedInputs[1] with { Name = mixedInputs[0].Name }],
    new Sheet(3000, 1000));
Assert(mixedQuantities.IsReadyForDisplay &&
       mixedQuantities.CopyLayout!.Copies.Select(c => (c.Number, c.SourceNumber)).SequenceEqual([(1, 1), (2, 1), (3, 2)]) &&
       mixedQuantities.Frames.GroupBy(f => f.CopyNumber).OrderBy(g => g.Key)
           .Select(g => (g.Count(), g.Count(f => !f.IsMaterialBoundary))).SequenceEqual([(2, 1), (2, 1), (1, 0)]) &&
       Math.Abs(mixedQuantities.NetAreaMm2 - (2 * screenPreview.NetAreaMm2 + explicitArcScreen.NetAreaMm2)) < 1e-8 &&
       duplicateNames.IsReadyForDisplay &&
       duplicateNames.CopyLayout!.Copies.Select(c => c.SourceNumber).SequenceEqual(
           Enumerable.Repeat(1, 24).Append(2)) &&
       new[] { oversizedQuantity, zeroQuantity }.All(r => !r.IsReadyForDisplay && r.Frames.Count == 0 && r.CopyLayout is null),
    "Mixed quantities retain source, distinct copies, exact area and hole ownership; invalid counts fail closed");
Console.WriteLine("DXF screen mixed quantities PASS: stable copies, per-source holes and aggregate limit");

// The opt-in quarter turn is a screen fallback, not a CNC or material rule.
{
    var tightSheet = new Sheet(70, 90);
    var turnedPreview = DxfVirtualContourPreview.BuildCopies(screenDoc, tightSheet, 1, allowQuarterTurn: true);
    Assert(!DxfVirtualContourPreview.BuildCopies(screenDoc, tightSheet, 1).IsReadyForDisplay &&
           turnedPreview.IsReadyForDisplay && !turnedPreview.CanStartMachine &&
           turnedPreview.CopyLayout?.Copies.Single() == new DxfDisplayCopy(1, 5, 5, 65, 85, 1, true) &&
           turnedPreview.NetAreaMm2 == screenPreview.NetAreaMm2,
           "Opt-in screen rotation fits an asymmetric panel exactly with margins; default refuses");
    Assert(turnedPreview.Frames.Zip(screenPreview.Frames).All(pair =>
        pair.First.ParentIndex == pair.Second.ParentIndex && pair.First.Depth == pair.Second.Depth &&
        pair.First.LengthMm == pair.Second.LengthMm && pair.First.Polyline.Count == pair.Second.Polyline.Count &&
        pair.First.Polyline.Zip(pair.Second.Polyline).All(points =>
            Math.Abs(points.First.X - (75 - points.Second.Y)) < 1e-9 &&
            Math.Abs(points.First.Y - (points.Second.X - 5)) < 1e-9)),
        "Pivots preserve screen geometry, length and each hole's owner");
    var fitsStraight = DxfVirtualContourPreview.BuildCopies(screenDoc, new Sheet(175, 135), 4, allowQuarterTurn: true);
    Assert(fitsStraight.CopyLayout!.Copies.SequenceEqual(fourCopies.CopyLayout!.Copies),
        "Enabling fallback does not rotate a previously successful arrangement");
    var rotatedBatch = DxfVirtualContourPreview.BuildBatch(mixedInputs, new Sheet(85, 90), allowQuarterTurn: true);
    Assert(rotatedBatch.IsReadyForDisplay && rotatedBatch.CopyLayout!.Copies[0].QuarterTurn &&
           !rotatedBatch.CopyLayout.Copies[1].QuarterTurn &&
           rotatedBatch.Frames.Count(f => f.SourceNumber == 1) == 2 &&
           rotatedBatch.Frames.Count(f => f.SourceNumber == 2) == 1 &&
           rotatedBatch.Frames.Where(f => f.SourceNumber == 1 && f.Depth == 1).Single().ParentIndex ==
               rotatedBatch.Frames.Where(f => f.SourceNumber == 1 && f.Depth == 0).Single().RingIndex,
        "Rotated batch keeps unique source and ring ownership");
    var fixedFirst = new[] { mixedInputs[0] with { KeepSourceOrientation = true }, mixedInputs[1] };
    var fixedSecond = new[] { mixedInputs[0], mixedInputs[1] with { KeepSourceOrientation = true } };
    var fixedFirstResult = DxfVirtualContourPreview.BuildBatch(fixedFirst, new Sheet(85, 90), allowQuarterTurn: true);
    var fixedSecondResult = DxfVirtualContourPreview.BuildBatch(fixedSecond, new Sheet(85, 90), allowQuarterTurn: true);
    Assert(!fixedFirstResult.IsReadyForDisplay && fixedFirstResult.CopyLayout is null &&
           fixedFirstResult.Frames.Count == 0 &&
           fixedSecondResult.CopyLayout!.Copies.SequenceEqual(rotatedBatch.CopyLayout!.Copies) &&
           !DxfVirtualContourPreview.BuildBatch(fixedSecond, new Sheet(85, 90)).IsReadyForDisplay,
        "A source orientation lock is local, never overridden by global opt-in, and never enables a rotation");
    var tooSmall = DxfVirtualContourPreview.BuildCopies(screenDoc, new Sheet(69.99, 90), 1, allowQuarterTurn: true);
    var incomplete = DxfVirtualContourPreview.BuildBatch([mixedInputs[0], new("bad.dxf", badScreenSources[0])],
        new Sheet(85, 90), allowQuarterTurn: true);
    Assert(new[] { tooSmall, incomplete }.All(r => !r.IsReadyForDisplay && r.Frames.Count == 0 && r.CopyLayout is null),
        "Rotation never bypasses the geometry gate, minimal clearance or all-or-nothing behavior");
    Console.WriteLine("DXF display quarter turn PASS: opt-in 90°, holes retained, no commands or partial layout");
}

{
    static DxfImportResult ScreenPanel(string width, string height) =>
        DxfReader.Parse(SafeEntityDxf(
            ["0","LWPOLYLINE","8","MODEL","90","4","70","1","10","0","20","0",
             "10",width,"20","0","10",width,"20",height,"10","0","20",height,
             "0","CIRCLE","8","MODEL","10","12","20","10","40","3"]));
    var candidates = new DxfDisplayInput[] { new("A.dxf", ScreenPanel("50", "20")),
        new("B.dxf", ScreenPanel("40", "70")), new("C.dxf", ScreenPanel("40", "70")),
        new("D.dxf", ScreenPanel("50", "20")) };
    var tight = DxfVirtualContourPreview.BuildBatch(candidates, new Sheet(115, 105));
    Assert(tight.IsReadyForDisplay && !tight.CanStartMachine &&
           tight.CopyLayout is { HeightReordered: true, SourceNames: { } sourceOrder } compact &&
           sourceOrder.SequenceEqual(candidates.Select(c => c.Name)) &&
           compact.Copies.SequenceEqual(new DxfDisplayCopy[]
           {
               new(1, 5, 80, 55, 100, 1), new(2, 5, 5, 45, 75, 2),
               new(3, 50, 5, 90, 75, 3), new(4, 60, 80, 110, 100, 4)
           }) && Math.Abs(tight.NetAreaMm2 - (7600 - 36 * Math.PI)) < 1e-8,
           "Height-ordered fallback fits two tall and two short parts at verified identical margins and gaps");
    Assert(tight.Frames.Select(f => f.CopyNumber).SequenceEqual([1, 1, 2, 2, 3, 3, 4, 4]) &&
           tight.Frames.GroupBy(f => f.CopyNumber).All(g =>
               g.All(f => f.SourceNumber == g.Key) && g.Single(f => f.Depth == 1).ParentIndex ==
                   g.Single(f => f.Depth == 0).RingIndex),
           "Packing never changes source numbering, copy ownership or the screen playback order");
    var wider = DxfVirtualContourPreview.BuildBatch(candidates, new Sheet(115, 160));
    var impossible = DxfVirtualContourPreview.BuildBatch(candidates, new Sheet(115, 104.99));
    Assert(wider.IsReadyForDisplay && wider.CopyLayout is { HeightReordered: false } &&
           !impossible.IsReadyForDisplay && impossible.CopyLayout is null && impossible.Frames.Count == 0,
           "Old layout remains when it fits; a failed fallback does not expose a partial arrangement");
    Assert(tight.SheetMetrics is { SheetAreaMm2: 12075, SpanWidthMm: 105, SpanHeightMm: 95 } metrics &&
           Math.Abs(metrics.PartAreaPercent - 62.003334695410075) < 1e-10 &&
           wider.SheetMetrics is { SheetAreaMm2: 18400 } widerMetrics &&
           widerMetrics.PartAreaPercent < metrics.PartAreaPercent &&
           impossible.SheetMetrics is null,
           "Screen share uses net material minus holes, full sheet area and true bounds, only on success");
    var pickedPanel = DxfDisplayInspection.Find(tight, new PreviewPoint(30, 90), 8);
    var pickedTallPanel = DxfDisplayInspection.Find(tight, new PreviewPoint(70, 50), 8);
    var numberedPanel = DxfDisplayInspection.FindCopy(tight, pickedPanel!.Copy.Number, 8);
    Assert(numberedPanel is not null && numberedPanel.Copy == pickedPanel.Copy &&
           numberedPanel.SourceName == pickedPanel.SourceName &&
           numberedPanel.MaterialBoundaries == pickedPanel.MaterialBoundaries &&
           numberedPanel.Cutouts == pickedPanel.Cutouts &&
           numberedPanel.RoundCutouts.SequenceEqual(pickedPanel.RoundCutouts) &&
           DxfDisplayInspection.FindCopy(tight, pickedPanel.Copy.Number, 7) is null &&
           DxfDisplayInspection.FindCopy(tight, 999, 8) is null &&
           DxfDisplayInspection.FindCopy(impossible, 1, 0) is null,
           "Selecting a numbered copy matches point selection only when all rings are visible");

    Assert(pickedPanel is { Copy: { Number: 1, SourceNumber: 1 }, SourceName: "A.dxf",
               MaterialBoundaries: 1, Cutouts: 1 } &&
           pickedTallPanel is { Copy: { Number: 3, SourceNumber: 3 }, SourceName: "C.dxf" } &&
           DxfDisplayInspection.Find(tight, new PreviewPoint(17, 90), 8) is null &&
           DxfDisplayInspection.Find(tight, new PreviewPoint(57, 90), 8) is null &&
           DxfDisplayInspection.Find(tight, new PreviewPoint(30, 90), 7) is null &&
           DxfDisplayInspection.Find(impossible, new PreviewPoint(30, 90), 0) is null,
        "Clicking material selects its original source; an actual hole, gap, incomplete or refused layout does not");
    Console.WriteLine("DXF screen part inspection PASS: material, named source, hole, gap and incomplete display");
    Assert(pickedPanel!.RoundCutoutGroups.SequenceEqual([new DxfDisplayDiameterGroup(6, 1)]) &&
           pickedPanel.OtherCutouts == 0,
        "An exact diameter survives the screen placement without fitting a polyline");
    var severalHoles = DxfReader.Parse(SafeEntityDxf(
        ["0","LWPOLYLINE","8","MODEL","90","4","70","1","10","0","20","0",
         "10","100","20","0","10","100","20","70","10","0","20","70",
         "0","CIRCLE","8","MODEL","10","20","20","15","40","3",
         "0","CIRCLE","8","MODEL","10","45","20","15","40","3",
         "0","CIRCLE","8","MODEL","10","70","20","25","40","3.00000001",
         "0","LWPOLYLINE","8","MODEL","90","4","70","1","10","10","20","35",
         "10","30","20","35","10","30","20","55","10","10","20","55"]));
    var copiesWithDiameters = DxfVirtualContourPreview.BuildCopies(severalHoles, new Sheet(220, 100), 2);
    var copiedPart = DxfDisplayInspection.Find(copiesWithDiameters, new PreviewPoint(153, 45),
        copiesWithDiameters.Frames.Count);
    Assert(copiedPart is { Copy.Number: 2, Cutouts: 4, OtherCutouts: 1 } &&
           copiedPart.RoundCutoutGroups.SequenceEqual([new DxfDisplayDiameterGroup(6, 2),
               new DxfDisplayDiameterGroup(2 * 3.00000001, 1)]),
        "Identical exact diameters are grouped; close unequal radii and a square remain distinct; copies never merge counts");
    Console.WriteLine("DXF screen cutout diameters PASS: exact analytic groups, distinct nearby radii and noncircular hole");
    var unrotatedCenters = copiedPart!.RoundCutouts.OrderBy(c => c.SheetCenter.X).ToArray();
    Assert(unrotatedCenters.Length == 3 && unrotatedCenters.Select(c => c.SheetCenter).SequenceEqual(
               [new(130, 20), new(155, 20), new(180, 30)]) &&
           copiedPart.CenterDistanceMm(unrotatedCenters[0].RingNumber, unrotatedCenters[2].RingNumber) is { } beforeTurn &&
           Math.Abs(beforeTurn - Math.Sqrt(2600)) < 1e-12 &&
           copiedPart.CenterDistanceMm(unrotatedCenters[0].RingNumber, unrotatedCenters[0].RingNumber) is null &&
           copiedPart.CenterDistanceMm(unrotatedCenters[0].RingNumber, -1) is null,
        "Analytic centers translate to the selected copy only; unknown/noncircular and same-ring distances are unavailable");
    var rotatedHoles = DxfVirtualContourPreview.BuildCopies(severalHoles, new Sheet(80, 110), 1, allowQuarterTurn: true);
    var rotatedPart = DxfDisplayInspection.Find(rotatedHoles, new PreviewPoint(40, 40), rotatedHoles.Frames.Count);
    var rotatedCenters = rotatedPart!.RoundCutouts.OrderBy(c => c.SheetCenter.Y).ToArray();
    Assert(rotatedPart.Copy.QuarterTurn && rotatedCenters.Select(c => c.SheetCenter).SequenceEqual(
               [new(60, 25), new(60, 50), new(50, 75)]) &&
           rotatedCenters.Select(c => c.RingNumber).SequenceEqual(unrotatedCenters.Select(c => c.RingNumber)) &&
           rotatedPart.CenterDistanceMm(rotatedCenters[0].RingNumber, rotatedCenters[2].RingNumber) is { } afterTurn &&
           Math.Abs(afterTurn - Math.Sqrt(2600)) < 1e-12,
        "Exact analytic sheet centers transform through 90 degrees, preserving ring identity and center distance");
    Console.WriteLine("DXF screen cutout centers PASS: sheet axes, exact transformed centers, same-copy distances");
    var holeReport = DxfScreenHoleReport.Describe(copiedPart, unrotatedCenters[0].RingNumber, unrotatedCenters[2].RingNumber);
    var oneHoleReport = DxfScreenHoleReport.Describe(rotatedPart, rotatedCenters[0].RingNumber);
    Assert(holeReport.Contains("Размещение №2;") && holeReport.Contains("X 130; Y 20 мм.") &&
           holeReport.Contains("X 180; Y 30 мм.") && holeReport.Contains("12 мм.") &&
           holeReport.Contains("Не координаты станка") && holeReport.Contains("Между центрами: " +
               Math.Sqrt(2600).ToString("R", System.Globalization.CultureInfo.InvariantCulture)) &&
           !holeReport.Contains("X 155;") && oneHoleReport.Contains("X 60; Y 25 мм.") &&
           !oneHoleReport.Contains("Второе отверстие"),
        "Inspection text includes only displayed holes, invariant units, correct copy and axes");
    try
    {
        _ = DxfScreenHoleReport.Describe(copiedPart, unrotatedCenters[0].RingNumber, unrotatedCenters[0].RingNumber);
        throw new Exception("Hole report accepted a duplicate pair");
    }
    catch (ArgumentException) { }
    var folder = Path.Combine(Path.GetTempPath(), "aicutpro-hole-report-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        var path = Path.Combine(folder, "inspection.txt");
        var writers = Task.WhenAll(Enumerable.Range(0, 12).Select(async i =>
        {
            try { await DxfDiagnosticReport.SaveNewTextFileAsync(path, holeReport + i); return (int?)i; }
            catch (IOException) { return null; }
        })).GetAwaiter().GetResult();
        var winner = writers.OfType<int>().Single();
        Assert(File.ReadAllText(path) == holeReport + winner && Directory.EnumerateFiles(folder).Count() == 1,
            "At most one complete inspection report is published at the same name, without staging residue");
    }
    finally { Directory.Delete(folder, recursive: true); }
    Console.WriteLine("DXF hole inspection TXT PASS: exact selected measurements, atomic publication and no overwrite");
    Assert(Math.Abs(unrotatedCenters[0].GapToEnclosingOutlineMm.GetValueOrDefault(-1) - 12) < 1e-12 &&
           unrotatedCenters.Select(c => c.GapToEnclosingOutlineMm).SequenceEqual(
               rotatedCenters.Select(c => c.GapToEnclosingOutlineMm)),
        "Circle edge to enclosing line gap uses radius, ignores neighboring holes and is invariant under placement");
    var arcOwner = DxfReader.Parse(SafeEntityDxf(
        ["0","LINE","8","MODEL","10","0","20","-10","11","10","21","-10",
         "0","ARC","8","MODEL","10","10","20","0","40","10","50","270","51","90",
         "0","LINE","8","MODEL","10","10","20","10","11","0","21","10",
         "0","LINE","8","MODEL","10","0","20","10","11","0","21","-10",
         "0","CIRCLE","8","MODEL","10","16","20","3","40","1",
         "0","CIRCLE","8","MODEL","10","2","20","3","40","1"]));
    var arcOwnerDisplay = DxfVirtualContourPreview.BuildCopies(arcOwner, new Sheet(30, 30), 1);
    var arcPart = DxfDisplayInspection.Find(arcOwnerDisplay, new PreviewPoint(9, 10), arcOwnerDisplay.Frames.Count);
    var arcOwnerHoles = arcPart!.RoundCutouts.OrderBy(c => c.SheetCenter.X).ToArray();
    Assert(arcOwnerHoles.Length == 2 &&
           Math.Abs(arcOwnerHoles[0].GapToEnclosingOutlineMm.GetValueOrDefault(-1) - 1) < 1e-12 &&
           Math.Abs(arcOwnerHoles[1].GapToEnclosingOutlineMm.GetValueOrDefault(-1) - (9 - Math.Sqrt(45))) < 1e-12,
        "An in-sweep arc uses its analytic radial minimum; an excluded semicircle is not treated as a full circle");
    var islandOwner = DxfReader.Parse(SafeEntityDxf(
        ["0","CIRCLE","8","MODEL","10","0","20","0","40","30",
         "0","CIRCLE","8","MODEL","10","0","20","0","40","20",
         "0","CIRCLE","8","MODEL","10","0","20","0","40","10",
         "0","CIRCLE","8","MODEL","10","3","20","0","40","1"]));
    var islandDisplay = DxfVirtualContourPreview.BuildCopies(islandOwner, new Sheet(70, 70), 1);
    var islandPart = DxfDisplayInspection.Find(islandDisplay, new PreviewPoint(60, 35), islandDisplay.Frames.Count);
    Assert(islandPart is { Cutouts: 2, MaterialBoundaries: 2 } &&
           islandPart.RoundCutouts.OrderBy(h => h.DiameterMm).Select(h => h.GapToEnclosingOutlineMm)
               .SequenceEqual<double?>([6, 10]),
        "Nested circular holes measure to their direct material owner, not to the sheet or an unrelated contour");
    Console.WriteLine("DXF screen cutout outline gap PASS: analytic lines and arcs, direct owner and rigid placement");
    var sideColumn = new DxfDisplayInput[] { new("Tall.dxf", ScreenPanel("55", "100")),
        new("Short1.dxf", ScreenPanel("40", "45")), new("Short2.dxf", ScreenPanel("40", "45")) };
    var freeFit = DxfVirtualContourPreview.BuildBatch(sideColumn, new Sheet(110, 110));
    var secondPass = DxfVirtualContourPreview.BuildBatch(sideColumn, new Sheet(110, 110), allowQuarterTurn: true);
    var noFit = DxfVirtualContourPreview.BuildBatch(sideColumn, new Sheet(109.99, 110));
    Assert(freeFit.IsReadyForDisplay && !freeFit.CanStartMachine &&
           freeFit.CopyLayout is { FreeRectanglesFallback: true, HeightReordered: false } freeLayout &&
           freeLayout.Copies.SequenceEqual([new(1, 5, 5, 60, 105, 1),
                                            new(2, 65, 5, 105, 50, 2),
                                            new(3, 65, 55, 105, 100, 3)]) &&
           secondPass.CopyLayout!.Copies.SequenceEqual(freeLayout.Copies) &&
           freeFit.Frames.GroupBy(f => f.CopyNumber).All(g => g.Count() == 2 &&
               g.Single(f => f.Depth == 1).ParentIndex == g.Single(f => f.Depth == 0).RingIndex) &&
           DxfScreenLayoutReport.Describe(freeFit, new(110, 110)).Contains("Способ: запасная раскладка по свободным прямоугольникам") &&
           !noFit.IsReadyForDisplay && noFit.Frames.Count == 0 && noFit.CopyLayout is null,
        "Free rectangles fit three named parts beside a tall panel without losing holes, declining undersized sheet");
    var clearanceFallback = DxfVirtualContourPreview.BuildBatch(sideColumn, new Sheet(108, 110), clearanceMm: 4);
    var clearanceTooNarrow = DxfVirtualContourPreview.BuildBatch(sideColumn, new Sheet(106, 110), clearanceMm: 4);
    Assert(clearanceFallback.CopyLayout is { MarginAndGapMm: 4, FreeRectanglesFallback: true } gapFallback &&
           gapFallback.Copies.SequenceEqual([new(1, 4, 4, 59, 104, 1),
                                            new(2, 63, 4, 103, 49, 2),
                                            new(3, 63, 53, 103, 98, 3)]) &&
           !clearanceTooNarrow.IsReadyForDisplay && clearanceTooNarrow.Frames.Count == 0,
        "An exact custom clearance is used by the free-rectangle fallback and narrower comparison");
    var rotationColumn = new DxfDisplayInput[] { new("Tall.dxf", ScreenPanel("60", "100")) { KeepSourceOrientation = true },
        new("Wide.dxf", ScreenPanel("77", "25")), new("Short.dxf", ScreenPanel("25", "18")) { KeepSourceOrientation = true } };
    var rotatedColumn = DxfVirtualContourPreview.BuildBatch(rotationColumn, new Sheet(105, 110), allowQuarterTurn: true);
    var lockedColumn = DxfVirtualContourPreview.BuildBatch(
        [rotationColumn[0], rotationColumn[1] with { KeepSourceOrientation = true }, rotationColumn[2]],
        new Sheet(105, 110), allowQuarterTurn: true);
    Assert(rotatedColumn.CopyLayout is { FreeRectanglesFallback: true } rotationLayout &&
           rotationLayout.Copies.Select(c => c.QuarterTurn).SequenceEqual([false, true, false]) &&
           !lockedColumn.IsReadyForDisplay && lockedColumn.CopyLayout is null && lockedColumn.Frames.Count == 0,
        "Free rectangles honor a restriction on each source, including full refusal when its only fit is rotated");
    Console.WriteLine("DXF screen source orientation PASS: local locks in rows and free rectangles, atomic refusal");
    Console.WriteLine("DXF display free rectangles PASS: reserved gaps, stable IDs, holes and full refusal");
    var printable = DxfScreenLayoutReport.Describe(tight, new Sheet(115, 105));
    Assert(printable.Contains("Доля площади деталей на листе: 62.003335 %") &&
           printable.Contains("Габарит всей раскладки: 105 × 95 мм") &&
           printable.Contains("Источник №4: D.dxf") &&
           printable.Contains("Размещение №4: источник №4; контуры материала 1; вырезы 1; поворот 0°") &&
           printable.Contains("Нет команд станку.") && printable.EndsWith('\n'),
           "Screen report matches layout and original numbering without executable data");
    var tricky = DxfVirtualContourPreview.BuildBatch(
        [candidates[0] with { Name = "A\u2028next-line.dxf" }, candidates[1]], new Sheet(115, 105));
    Assert(DxfScreenLayoutReport.Describe(tricky, new Sheet(115, 105)).Contains("Источник №1: A next-line.dxf"),
           "A Unicode line separator in a source name cannot add a report row");
    try
    {
        DxfScreenLayoutReport.Describe(impossible, new Sheet(115, 104.99));
        throw new Exception("Screen report must refuse a failed layout");
    }
    catch (ArgumentException) { }
    Console.WriteLine("DXF screen layout report PASS: verified arrangement only, stable source IDs, text metrics");
    Console.WriteLine("DXF screen sheet metrics PASS: hole-adjusted area, full sheet and independent span");
    Console.WriteLine("DXF display height rows PASS: compact batch, stable identity, no partial layout or commands");
}

var virtualArc = VirtualToolpath.Sample(new PreviewPath([quarterCircle], false), 0.01);
Assert(virtualArc.IsValidForPreview && virtualArc.Points.Count > 2, "Arc preview samples created");
Assert(Math.Abs(virtualArc.LengthMm - Math.PI * 5) < 1e-8, "Arc uses true circular length");
Assert(Math.Abs(virtualArc.Points[0].X - 10) < 1e-8, "Arc starting point");
Assert(Math.Abs(virtualArc.Points[^1].Y - 10) < 1e-8, "Arc endpoint");
Assert(virtualArc.Warnings.Any(w => w.Contains("PREVIEW ONLY")), "Preview is explicitly non-manufacturing");

var continuous = VirtualToolpath.Sample(new PreviewPath([
    new PreviewLine(new PreviewPoint(0,0), new PreviewPoint(10,0)),
    new PreviewArc(new PreviewPoint(10,10), 10, 270, 90)
], false));
Assert(continuous.IsValidForPreview, "Joined line-arc chain accepted");
Assert(Math.Abs(continuous.LengthMm - (10 + 5 * Math.PI)) < 1e-8, "Combined line and arc lengths");
var disconnected = VirtualToolpath.Sample(new PreviewPath([
    new PreviewLine(new PreviewPoint(0,0), new PreviewPoint(1,0)),
    new PreviewLine(new PreviewPoint(2,0), new PreviewPoint(3,0))
], false));
Assert(!disconnected.IsValidForPreview, "Disconnected chain rejected");
var unclosed = VirtualToolpath.Sample(new PreviewPath([
    new PreviewLine(new PreviewPoint(0,0), new PreviewPoint(1,0))
], true));
Assert(!unclosed.IsValidForPreview, "Unclosed contour rejected");
var badRadius = VirtualToolpath.Sample(new PreviewPath([
    new PreviewArc(new PreviewPoint(0,0), -1, 0, 90)
], false));
Assert(!badRadius.IsValidForPreview, "Negative radius rejected");
var badNumber = VirtualToolpath.Sample(new PreviewPath([
    new PreviewLine(new PreviewPoint(double.NaN,0), new PreviewPoint(1,0))
], false));
Assert(!badNumber.IsValidForPreview, "Nonfinite coordinates rejected");


static DxfLine Segment(Point2 a, Point2 b, string layer="CUT") => new(layer,a,b);
var a0=new Point2(0,0); var a1=new Point2(100,0);
var a2=new Point2(100,50);var a3=new Point2(0,50);
var shuffledLines=new DxfLine[] {
    Segment(a2,a3), Segment(a0,a3), Segment(a1,a0), Segment(a1,a2)
};
var assembledRectangle=LineContourAssembler.Assemble(shuffledLines);
Assert(assembledRectangle.Complete && assembledRectangle.ClosedContours.Count==1,"Unordered/reversed LINE segments form one ring");
var classifiedRectangle=ProfileAnalyzer.Analyze(Document(shuffledLines));
Assert(classifiedRectangle.Profiles.Count==1, "LINE ring integrated into DXF analysis");
Assert(Math.Abs(classifiedRectangle.Profiles[0].NetAreaMm2 - 5000)<1e-8,"LINE ring area correct");
var assembledNear=LineContourAssembler.Assemble([
    Segment(a0,new Point2(100.002,0)),Segment(a1,a2),Segment(a2,a3),Segment(a3,a0)], 0.005);
Assert(assembledNear.Complete && assembledNear.ClosedContours.Count==1,"Small gaps within tolerance are joined");
var tooWide=LineContourAssembler.Assemble([
    Segment(a0,new Point2(100.2,0)),Segment(a1,a2),Segment(a2,a3),Segment(a3,a0)], 0.01);
Assert(!tooWide.Complete && tooWide.Warnings.Count>0,"Large gap rejected");
var branch=LineContourAssembler.Assemble([
    ..shuffledLines, Segment(a0,new Point2(-20,-20))]);
Assert(!branch.Complete,"Branching endpoint rejected");
var duplicate=LineContourAssembler.Assemble([
    ..shuffledLines,Segment(a0,a1)]);
Assert(!duplicate.Complete,"Duplicate edge rejected");
var lineCross=ProfileAnalyzer.Analyze(Document(
    Segment(new Point2(0,0),new Point2(50,50)),
    Segment(new Point2(50,50),new Point2(0,50)),
    Segment(new Point2(0,50),new Point2(50,0)),
    Segment(new Point2(50,0),new Point2(0,0))));
Assert(lineCross.Profiles.Count==0 && lineCross.Warnings.Count>0,"Self-crossing assembled contour rejected");
var nonFinite=LineContourAssembler.Assemble([Segment(new Point2(double.NaN,0),a1)]);
Assert(!nonFinite.Complete,"Nonfinite input rejected");
var mixedLineArc=ProfileAnalyzer.Analyze(Document(shuffledLines[0],new DxfArc("CUT",new Point2(0,0),20,0,90)));
Assert(mixedLineArc.Profiles.Count==0 && mixedLineArc.Warnings.Count>0,"No premature line+arc CAD classification");


var halfArc=new DxfArc("CUT",new Point2(0,0),10,0,180);
var chord=new DxfLine("CUT",new Point2(-10,0),new Point2(10,0));
var mixed=MixedContourAssembler.Assemble([halfArc,chord]);
Assert(mixed.Complete && mixed.ClosedPaths.Count==1,"ARC + chord produce a closed topological path");
Assert(mixed.ClosedPaths[0].Segments.Count==2,"Arc remains analytic, not flattened to LINE");
var mixedSample=VirtualToolpath.Sample(mixed.ClosedPaths[0]);
Assert(mixedSample.IsValidForPreview,"Mixed arc-line path can be sampled for display");
Assert(Math.Abs(mixedSample.LengthMm-(10*Math.PI+20))<1e-6,
       "Mixed contour length uses exact arc length");
var reversed=MixedContourAssembler.Assemble([new DxfLine("CUT",new Point2(10,0),new Point2(-10,0)),halfArc]);
Assert(reversed.Complete && reversed.ClosedPaths.Count==1,"Reverse traversal joins ARC");
Assert(reversed.ClosedPaths[0].Segments.OfType<PreviewArc>().Any(a=>a.SweepDegrees<0),
       "Reverse traversal retains exact CW arc geometry");
Assert(VirtualToolpath.Sample(reversed.ClosedPaths[0]).IsValidForPreview,
       "Signed preview sweep remains valid");
// Composite DXF contour: an exact bulge arc joined with an independently stored LINE.
var bulgedHalf = new DxfBulgedPolyline("CUT",
    [new Point2(-10, 0), new Point2(10, 0)], [1, 0], false);
var combinedBulgeAndLine = MixedContourAssembler.Assemble([
    bulgedHalf, new DxfLine("CUT", new Point2(10, 0), new Point2(-10, 0))]);
Assert(combinedBulgeAndLine.Complete && combinedBulgeAndLine.ClosedPaths.Count == 1,
       "Bulge arc and independent DXF LINE assemble into one closed preview contour");
Assert(combinedBulgeAndLine.ClosedPaths[0].Segments.OfType<PreviewArc>().Count() == 1,
       "Bulge arc remains analytic after composite contour assembly");
var bulgedLength = VirtualToolpath.Sample(combinedBulgeAndLine.ClosedPaths[0]);
Assert(bulgedLength.IsValidForPreview &&
       Math.Abs(bulgedLength.LengthMm - (10*Math.PI+20)) < 1e-6,
       "Bulge and LINE closed preview uses true semicircular arc length");
var bulgedClosed = MixedContourAssembler.Assemble([
    new DxfBulgedPolyline("CUT",
        [new Point2(-10, 0), new Point2(10, 0)], [1, 0], true)]);
Assert(bulgedClosed.Complete && bulgedClosed.ClosedPaths.Count == 1,
       "Closed bulged polyline is assembled without independent chord");
var bulgeOpen = MixedContourAssembler.Assemble([bulgedHalf]);
Assert(!bulgeOpen.Complete && bulgeOpen.Warnings.Count > 0,
       "Open curved polyline cannot be mistaken for a closed cutting boundary");
var bulgeBranch = MixedContourAssembler.Assemble([
    bulgedHalf,
    new DxfLine("CUT", new Point2(10, 0), new Point2(-10, 0)),
    new DxfLine("CUT", new Point2(10, 0), new Point2(20, 0))]);
Assert(!bulgeBranch.Complete && bulgeBranch.ClosedPaths.Count == 0,
       "Branching composite polyline/LINE graph fails closed");
var bulgeCrossing = MixedContourAssembler.Assemble([
    bulgedHalf,
    new DxfLine("CUT", new Point2(10, 0), new Point2(0, -12)),
    new DxfLine("CUT", new Point2(0, -12), new Point2(-10, 0))]);
Assert(!bulgeCrossing.Complete && bulgeCrossing.Warnings.Count > 0,
       "Non-endpoint intersection in composite bulge/LINE ring is rejected");
var curvedPreflight = GeometryPreflight.Inspect(
    Document(bulgedHalf, new DxfLine("CUT",new Point2(10,0),new Point2(-10,0))),
    new Sheet(100,100));
Assert(curvedPreflight.Status == GeometryPreflightStatus.Rejected &&
       !curvedPreflight.CanGenerateMachineCommands,
       "Successful preview topology never authorizes cutting a bulge contour");

// Analytic Green-theorem metrics, without sampling curves into polygon chords.
var halfMetrics = PreviewContourMetrics.Measure(mixed.ClosedPaths[0]);
Assert(halfMetrics.IsValid &&
       Math.Abs(halfMetrics.AreaMm2 - Math.PI*50) < 1e-7 &&
       Math.Abs(halfMetrics.PerimeterMm - (Math.PI*10 + 20)) < 1e-7,
       "LINE/ARC half-disc has exact analytic area and circumference");
Assert(!halfMetrics.CanStartMachine,
       "Metrics are never a machine execution permit");
var bulgeMetrics = PreviewContourMetrics.Measure(combinedBulgeAndLine.ClosedPaths[0]);
Assert(bulgeMetrics.IsValid && Math.Abs(bulgeMetrics.AreaMm2 - Math.PI*50)<1e-7,
       "Composite bulge/LINE area equals the analytic half-circle");
var reversedSemidisc = new PreviewPath([
    new PreviewLine(new PreviewPoint(10,0), new PreviewPoint(-10,0)),
    new PreviewArc(new PreviewPoint(0,0),10,180,-180)
], true);
var reversedMetrics=PreviewContourMetrics.Measure(reversedSemidisc);
Assert(reversedMetrics.IsValid && Math.Abs(reversedMetrics.SignedAreaMm2 + halfMetrics.SignedAreaMm2)<1e-7,
       "Opposite traversal reverses signed area but preserves physical area");
var rectangleMetrics=PreviewContourMetrics.Measure(new PreviewPath([
    new PreviewLine(new PreviewPoint(0,0),new PreviewPoint(200,0)),
    new PreviewLine(new PreviewPoint(200,0),new PreviewPoint(200,100)),
    new PreviewLine(new PreviewPoint(200,100),new PreviewPoint(0,100)),
    new PreviewLine(new PreviewPoint(0,100),new PreviewPoint(0,0))
],true));
Assert(rectangleMetrics.IsValid && rectangleMetrics.SignedAreaMm2==20000 &&
       rectangleMetrics.PerimeterMm==600 && rectangleMetrics.Winding=="CCW",
       "Exact rectangular area, perimeter and orientation");
var displacedRing = new PreviewPath([
    new PreviewLine(new PreviewPoint(1e9,1e9),new PreviewPoint(1e9+200,1e9)),
    new PreviewLine(new PreviewPoint(1e9+200,1e9),new PreviewPoint(1e9+200,1e9+100)),
    new PreviewLine(new PreviewPoint(1e9+200,1e9+100),new PreviewPoint(1e9,1e9+100)),
    new PreviewLine(new PreviewPoint(1e9,1e9+100),new PreviewPoint(1e9,1e9))
],true);
Assert(PreviewContourMetrics.Measure(displacedRing).AreaMm2==20000,
       "Local origin prevents area cancellation for large drawing coordinates");
var openMetrics=PreviewContourMetrics.Measure(new PreviewPath([
    new PreviewLine(new PreviewPoint(0,0),new PreviewPoint(10,0))
],false));
Assert(!openMetrics.IsValid && openMetrics.Issues.Count>0,
       "Unclosed path cannot yield verified area");
var crossingMetrics=PreviewContourMetrics.Measure(new PreviewPath([
    new PreviewLine(new PreviewPoint(0,0),new PreviewPoint(10,10)),
    new PreviewLine(new PreviewPoint(10,10),new PreviewPoint(0,10)),
    new PreviewLine(new PreviewPoint(0,10),new PreviewPoint(10,0)),
    new PreviewLine(new PreviewPoint(10,0),new PreviewPoint(0,0))
],true));
Assert(!crossingMetrics.IsValid, "Self-intersection rejects analytic area result");

// B2 regression: independently simple rings can still cross or touch each other.
static DxfLine[] BoxLines(double x1, double y1, double x2, double y2) =>
[
    new DxfLine("CUT", new Point2(x1,y1), new Point2(x2,y1)),
    new DxfLine("CUT", new Point2(x2,y1), new Point2(x2,y2)),
    new DxfLine("CUT", new Point2(x2,y2), new Point2(x1,y2)),
    new DxfLine("CUT", new Point2(x1,y2), new Point2(x1,y1))
];
var independentBoxes = MixedContourAssembler.Assemble(
    [..BoxLines(0,0,10,10), ..BoxLines(20,0,30,10)]);
Assert(independentBoxes.Complete && independentBoxes.ClosedPaths.Count == 2,
       "Separate disjoint contour rings remain previewable");
var nestedBoxes = MixedContourAssembler.Assemble(
    [..BoxLines(0,0,30,30), ..BoxLines(10,10,20,20)]);
Assert(nestedBoxes.Complete && nestedBoxes.ClosedPaths.Count == 2,
       "Strictly nested non-touching rings remain previewable, without hole certification");
var crossingBoxes = MixedContourAssembler.Assemble(
    [..BoxLines(0,0,20,20), ..BoxLines(10,-5,30,10)]);
Assert(!crossingBoxes.Complete && crossingBoxes.ClosedPaths.Count == 0,
       "Crossing distinct polygon rings fail the entire assembly");
var tangentBoxes = MixedContourAssembler.Assemble(
    [..BoxLines(0,0,10,10), ..BoxLines(10,10,20,20)]);
Assert(!tangentBoxes.Complete,
       "Distinct polygons touching at a shared point are rejected");
var curvedOuterAndCrossingLine = MixedContourAssembler.Assemble([
    new DxfArc("CUT",new Point2(0,0),10,0,180),
    new DxfLine("CUT",new Point2(-10,0),new Point2(10,0)),
    ..BoxLines(-2,5,2,12)
]);
Assert(!curvedOuterAndCrossingLine.Complete,
       "Analytic ARC against a separate LINE contour detects crossing");
Assert(!nestedBoxes.ClosedPaths.Any(p => PreviewContourMetrics.Measure(p).CanStartMachine),
       "Pair inspection never grants equipment control");

// Analytic ring nesting: signed Green areas and even/odd material islands.
var topologyNested = PreviewContourTopology.Analyze(nestedBoxes.ClosedPaths);
Assert(topologyNested.IsValid && topologyNested.Rings.Count==2 &&
       Math.Abs(topologyNested.NetAreaMm2-800)<1e-7 &&
       topologyNested.Rings.Count(r=>!r.IsMaterialBoundary)==1,
       "Nested rectangles produce 900-100 = 800 square mm of material");
var topologyDisjoint = PreviewContourTopology.Analyze(independentBoxes.ClosedPaths);
Assert(topologyDisjoint.IsValid && Math.Abs(topologyDisjoint.NetAreaMm2-200)<1e-7,
       "Independent nonoverlapping rings add their exact areas");
var threeLevel = MixedContourAssembler.Assemble([
    ..BoxLines(0,0,40,40), ..BoxLines(5,5,35,35), ..BoxLines(10,10,20,20)
]);
Assert(threeLevel.Complete, "Three-level closed contour assembly is valid for preview");
var islandMetrics=PreviewContourTopology.Analyze(threeLevel.ClosedPaths);
Assert(islandMetrics.IsValid &&
       Math.Abs(islandMetrics.NetAreaMm2-(1600-900+100))<1e-7 &&
       islandMetrics.Rings.Count(r=>r.IsMaterialBoundary)==2,
       "Three-level inclusion alternates material, void and island");
var topologyCrossing = PreviewContourTopology.Analyze([
    new PreviewPath([new PreviewLine(new(0,0),new(20,0)),
                     new PreviewLine(new(20,0),new(20,20)),
                     new PreviewLine(new(20,20),new(0,20)),
                     new PreviewLine(new(0,20),new(0,0))],true),
    new PreviewPath([new PreviewLine(new(10,-5),new(30,-5)),
                     new PreviewLine(new(30,-5),new(30,10)),
                     new PreviewLine(new(30,10),new(10,10)),
                     new PreviewLine(new(10,10),new(10,-5))],true)
]);
Assert(!topologyCrossing.IsValid && !topologyCrossing.CanStartMachine,
       "Intersecting rings never yield net material area or equipment permission");
Assert(!topologyNested.CanStartMachine, "Analytic net area cannot enable machine commands");

// Exact CIRCLE support in read-only mixed topology, including nested round voids.
var circleRings=MixedContourAssembler.Assemble([
    new DxfCircle("CUT",new Point2(50,50),20),
    new DxfCircle("CUT",new Point2(50,50),5)]);
Assert(circleRings.Complete && circleRings.ClosedPaths.Count==2,
       "Analytic CIRCLE entities form complete contour rings");
var circleNesting=PreviewContourTopology.Analyze(circleRings.ClosedPaths);
Assert(circleNesting.IsValid &&
       Math.Abs(circleNesting.NetAreaMm2-Math.PI*(400-25))<1e-6,
       "Circular outer contour and circular hole retain exact pi*r² areas");
var touchingCircles=MixedContourAssembler.Assemble([
    new DxfCircle("CUT",new Point2(0,0),10),
    new DxfCircle("CUT",new Point2(20,0),10)]);
Assert(!touchingCircles.Complete,
       "Externally tangent circular boundaries rejected before CAD/CAM");

var openMixed=MixedContourAssembler.Assemble([halfArc]);
Assert(!openMixed.Complete,"ARC without chord is an open chain");
var branchedMixed=MixedContourAssembler.Assemble([halfArc,chord,
    new DxfLine("CUT",new Point2(10,0),new Point2(20,0))]);
Assert(!branchedMixed.Complete,"Branching LINE/ARC endpoint is rejected");
var brokenMixed=MixedContourAssembler.Assemble([halfArc,
    new DxfLine("CUT",new Point2(-10,0),new Point2(10.2,0))]);
Assert(!brokenMixed.Complete,"Too-large LINE/ARC gap rejected");
var withinTolerance=MixedContourAssembler.Assemble([halfArc,
    new DxfLine("CUT",new Point2(-10,0),new Point2(10.002,0))]);
Assert(withinTolerance.Complete,"LINE/ARC endpoint inside tolerance accepted for inspection");
var invalidSweep=MixedContourAssembler.Assemble([
    new DxfArc("CUT",new Point2(0,0),10,0,720),chord]);
Assert(!invalidSweep.Complete,"Multi-turn ARC rejected as ambiguous");


var safeSemicircle = new PreviewPath([
    new PreviewArc(new PreviewPoint(0,0),10,0,180),
    new PreviewLine(new PreviewPoint(-10,0),new PreviewPoint(10,0))],true);
Assert(PreviewContourValidator.Validate(safeSemicircle).Count==0,
       "Semicircle and chord meet only at their shared endpoints");
var crossingArcLine = new PreviewPath([
    new PreviewArc(new PreviewPoint(0,0),10,0,180),
    new PreviewLine(new PreviewPoint(-10,0),new PreviewPoint(10,0)),
    new PreviewLine(new PreviewPoint(10,0),new PreviewPoint(0,20)),
    new PreviewLine(new PreviewPoint(0,20),new PreviewPoint(10,0))],true);
Assert(PreviewContourValidator.Validate(crossingArcLine).Count>0,
       "Branching and repeated/overlapping line paths cannot be accepted");
var arcAndChordCross = new PreviewPath([
    new PreviewArc(new PreviewPoint(0,0),10,0,180),
    new PreviewLine(new PreviewPoint(-10,0),new PreviewPoint(10,0)),
    new PreviewLine(new PreviewPoint(10,0),new PreviewPoint(0,20)),
    new PreviewLine(new PreviewPoint(0,20),new PreviewPoint(10,0))],true);
Assert(PreviewContourValidator.Validate(arcAndChordCross).Count>0,
       "Nonadjacent LINE/ARC touching cannot be approved");
var twoArcCross = new PreviewPath([
    new PreviewArc(new PreviewPoint(0,0),10,0,180),
    new PreviewLine(new PreviewPoint(-10,0),new PreviewPoint(10,0))],true);
Assert(PreviewContourValidator.Validate(twoArcCross).Count==0,"Simple arc geometry still accepted");
var intersectingAnalytic=MixedContourAssembler.Assemble([
    new DxfArc("CUT",new Point2(0,0),10,0,180),
    new DxfLine("CUT",new Point2(-10,0),new Point2(10,0)),
    new DxfLine("CUT",new Point2(10,0),new Point2(0,20)),
    new DxfLine("CUT",new Point2(0,20),new Point2(10,0))
]);
Assert(!intersectingAnalytic.Complete,"Invalid mixed contour graph is rejected");


var genuineLineArcCrossing = MixedContourAssembler.Assemble([
    new DxfArc("CUT",new Point2(0,0),10,0,180),
    new DxfLine("CUT",new Point2(-10,0),new Point2(0,12)),
    new DxfLine("CUT",new Point2(0,12),new Point2(10,0))
]);
Assert(!genuineLineArcCrossing.Complete &&
       genuineLineArcCrossing.Warnings.Any(w=>w.Contains("intersection",StringComparison.OrdinalIgnoreCase)),
       "Non-endpoint LINE/ARC intersections rejected analytically");
var touchedArc = MixedContourAssembler.Assemble([
    new DxfArc("CUT",new Point2(0,0),10,0,180),
    new DxfLine("CUT",new Point2(-10,0),new Point2(0,10)),
    new DxfLine("CUT",new Point2(0,10),new Point2(10,0))
]);
Assert(!touchedArc.Complete,"Touching the interior of an ARC is rejected");


var preflightGood=GeometryPreflight.Inspect(
    Document(rectangle,innerHole,circleHole),new Sheet(300,200),0);
Assert(preflightGood.Status==GeometryPreflightStatus.ReadyForCamReview,
    "Verified polygon and holes pass only geometric preflight");
Assert(preflightGood.Profiles.Count==1 && preflightGood.BlockingIssues.Count==0,
    "Safe subset produces one profile");
Assert(!preflightGood.CanGenerateMachineCommands,
    "Geometric preflight NEVER grants machine execution");
var preflightUnknown=GeometryPreflight.Inspect(
    new DxfImportResult([rectangle],[],null),new Sheet(300,200));
Assert(preflightUnknown.Status==GeometryPreflightStatus.Rejected,
    "Unconfirmed units fail closed");
var preflightArc=GeometryPreflight.Inspect(
    Document(rectangle,new DxfArc("CUT",new Point2(30,30),10,0,90)),new Sheet(300,200));
Assert(preflightArc.Status==GeometryPreflightStatus.Rejected,
    "Unsupported arc cannot be silently omitted");
var preflightOpen=GeometryPreflight.Inspect(
    Document(rectangle,new DxfPolyline("CUT",[new Point2(0,0),new Point2(1,1)],false)),
    new Sheet(300,200));
Assert(preflightOpen.Status==GeometryPreflightStatus.Rejected,
    "Open DXF contour blocks preflight");
var preflightTooLarge=GeometryPreflight.Inspect(
    Document(rectangle),new Sheet(150,150));
Assert(preflightTooLarge.Status==GeometryPreflightStatus.Rejected,
    "Outside sheet boundary rejected");
var preflightMargin=GeometryPreflight.Inspect(
    Document(rectangle),new Sheet(300,200),10);
Assert(preflightMargin.Status==GeometryPreflightStatus.Rejected,
    "Sheet edge touching margin rejected");
var preflightIntersect=GeometryPreflight.Inspect(
    Document(rectangle,
        Closed("CUT",new Point2(100,50),new Point2(250,50),
            new Point2(250,150),new Point2(100,150))),
    new Sheet(400,300));
Assert(preflightIntersect.Status==GeometryPreflightStatus.Rejected,
    "Intersecting profiles block preflight");
var preflightWarnings=GeometryPreflight.Inspect(
    new DxfImportResult([rectangle],["Unsupported entity SPLINE skipped"],4),new Sheet(300,200));
Assert(preflightWarnings.Status==GeometryPreflightStatus.Rejected,
    "Importer warnings block preflight");
var preflightNoParts=GeometryPreflight.Inspect(
    Document(),new Sheet(300,200));
Assert(preflightNoParts.Status==GeometryPreflightStatus.Rejected,
    "Empty drawing cannot pass");
var preflightNaN=GeometryPreflight.Inspect(
    Document(Closed("CUT",new Point2(double.NaN,0),new Point2(100,0),new Point2(100,100))),
    new Sheet(300,200));
Assert(preflightNaN.Status==GeometryPreflightStatus.Rejected,
    "Non-finite coordinate cannot pass");


var plannedGeometry=GeometryPreflight.Inspect(
    Document(rectangle,innerHole,circleHole),new Sheet(300,200));
var plan=PreviewCutPlanner.Plan(plannedGeometry);
Assert(plan.BlockingIssues.Count==0 && plan.Operations.Count==3,"Cut preview has polygon hole, round hole and outer contour");
Assert(plan.Operations[0].Kind==PreviewCutKind.InnerPolygon &&
       plan.Operations[1].Kind==PreviewCutKind.CircularHole &&
       plan.Operations[2].Kind==PreviewCutKind.OuterBoundary,
       "All holes precede outside cut");
Assert(plan.Operations[1].SuggestedPiercePoint==new Point2(100,50),
       "Round-hole preview suggests waste-side center");
Assert(plan.Operations[1].SuggestedBoundaryEntry==new Point2(110,50),
       "Round-hole candidate boundary entry");
Assert(plan.Operations.All(o=>o.RequiresCamValidation)&&!plan.CanStartMachine,
       "Preview never authorizes physical cutting");
var blockedPlan=PreviewCutPlanner.Plan(preflightArc);
Assert(blockedPlan.Operations.Count==0 && blockedPlan.BlockingIssues.Count>0,
       "Unverified geometry never generates partial plan");
var tooSmallHole=PreviewCutPlanner.Plan(plannedGeometry,minimumHoleRadiusMm:12);
Assert(tooSmallHole.Operations.Count==0 && tooSmallHole.BlockingIssues.Count>0,
       "Too-small hole blocks complete preview plan");

var workspace = WorkspaceGeometry.Default;
Assert(workspace.Validate().Count == 0, "Default table and material sheet are compatible");
var customWorkspace = new WorkspaceGeometry(new Sheet(2500, 1300), new Sheet(2400, 1200));
Assert(customWorkspace.Validate().Count == 0, "Independent valid sheet and table dimensions accepted");
Assert(new WorkspaceGeometry(new Sheet(1000, 1000), new Sheet(1500, 900)).Validate().Count > 0,
       "Material sheet exceeding table rejected");
Assert(new WorkspaceGeometry(new Sheet(double.NaN, 1000), new Sheet(800, 800)).Validate().Count > 0,
       "Non-finite table dimensions rejected");

var vm = VirtualMachine.Create(customWorkspace);
Assert(vm.Checkpoints.Count == 4, "Four material sheet reference points exist");
Assert(vm.Checkpoints[2].Position.X == 2400 && vm.Checkpoints[2].Position.Y == 1200,
       "Sheet reference points match sheet rather than machine table");
vm = vm.MoveVirtual(new MachinePoint(50, 80, 10));
Assert(vm.MachineCoordinates.X == 50, "Virtual machine absolute X updates");
vm = vm.SetWorkZeroAtHead();
Assert(vm.WorkCoordinates == new MachinePoint(0, 0, 0), "Working zero established at current virtual head");
vm = vm.MoveVirtual(new MachinePoint(55, 70, 12));
Assert(vm.WorkCoordinates == new MachinePoint(5, -10, 2), "Relative work XYZ tracks offset");
var invalidHeadRejected = false;
try { vm.MoveVirtual(new MachinePoint(2600, 70, 12)); }
catch (ArgumentOutOfRangeException) { invalidHeadRejected = true; }
Assert(invalidHeadRejected, "Virtual head outside machine table rejected");

var semicircleBulge = new DxfBulgedPolyline("CUT",
    [new Point2(-10, 0), new Point2(10, 0)], [1, 0], false);
var semicircleSegments = DxfBulgePreview.Build(semicircleBulge);
Assert(semicircleSegments.Segments[0] is PreviewArc { RadiusMm: > 9.999 and < 10.001 },
       "Bulge=1 is an exact semicircular arc with radius 10");
var semicirclePreview = VirtualToolpath.Sample(semicircleSegments);
Assert(semicirclePreview.IsValidForPreview && Math.Abs(semicirclePreview.LengthMm - 10 * Math.PI) < 1e-7,
       "Bulged semicircle preview matches analytic arc length");
var clockwiseBulge = new DxfBulgedPolyline("CUT",
    [new Point2(-10, 0), new Point2(10, 0)], [-1, 0], false);
Assert(DxfBulgePreview.Build(clockwiseBulge).Segments[0] is PreviewArc { SweepDegrees: < 0 },
       "Negative bulge preserves clockwise arc direction");
var invalidBulgeRejected = false;
try { DxfBulgePreview.Build(new DxfBulgedPolyline("CUT",
    [new Point2(0, 0), new Point2(0, 0)], [1, 0], false)); }
catch (ArgumentException) { invalidBulgeRejected = true; }
Assert(invalidBulgeRejected, "Zero-length bulge chord rejected");


// Decoding different ASCII DXF revisions and explicitly declared legacy code pages.
var revisionFixture = string.Join("\n", new[]
{
    "0","SECTION","2","HEADER",
    "9","$ACADVER","1","AC1015",
    "9","$DWGCODEPAGE","3","ANSI_1251",
    "9","$INSUNITS","70","4",
    "0","ENDSEC","0","SECTION","2","ENTITIES",
    "0","LINE","8","Деталь","10","0","20","0","11","100","21","50",
    "0","ENDSEC","0","EOF"
});
DxfFileReader.Read(System.Text.Encoding.UTF8.GetBytes(dxf));
var windows1251Bytes = System.Text.Encoding.GetEncoding(1251).GetBytes(revisionFixture);
var decoded1251 = DxfFileReader.Read(windows1251Bytes);
Assert(decoded1251.AcadVersion == "AC1015" && decoded1251.EncodingName == "ANSI_1251",
       "R2000 revision and declared Windows-1251 code page identified");
Assert(decoded1251.Document.Shapes.Single() is DxfLine { Layer: "Деталь" },
       "Cyrillic layer survives Windows-1251 decoding");
Assert(decoded1251.Document.Warnings.Count == 0, "Declared and known revision/code page has no decoding warnings");

var utf8Version = revisionFixture.Replace("ANSI_1251", "UTF-8").Replace("AC1015", "AC1032");
var decodedUtf8 = DxfFileReader.Read(System.Text.Encoding.UTF8.GetBytes(utf8Version));
Assert(decodedUtf8.AcadVersion == "AC1032" && decodedUtf8.Document.Warnings.Count == 0,
       "R2018-style revision with UTF-8 data decoded without lossy replacement");

var bomBytes = new byte[] { 0xef, 0xbb, 0xbf }
    .Concat(System.Text.Encoding.UTF8.GetBytes(utf8Version)).ToArray();
Assert(DxfFileReader.Read(bomBytes).Document.Shapes.Count == 1, "UTF-8 BOM accepted");

var utf16Bytes = new byte[] { 0xff, 0xfe }
    .Concat(System.Text.Encoding.Unicode.GetBytes(utf8Version.Replace("UTF-8", "UTF-16"))).ToArray();
Assert(DxfFileReader.Read(utf16Bytes).Document.Shapes.Count == 1, "UTF-16 LE BOM decoded");

var unknownRevision = DxfFileReader.Read(System.Text.Encoding.UTF8.GetBytes(utf8Version.Replace("AC1032","AC9999")));
Assert(unknownRevision.Document.Warnings.Any(w => w.Contains("Unknown $ACADVER")),
       "Unknown revision flagged for geometric review");
Assert(GeometryPreflight.Inspect(unknownRevision.Document, new Sheet(500,500)).Status == GeometryPreflightStatus.Rejected,
       "Unverified DXF revision never passes preflight");

var mixedMetadataBytes = new byte[] { 0xff, 0xfe }.Concat(
    System.Text.Encoding.Unicode.GetBytes(utf8Version.Replace("AC1032", "AC9999").Replace("UTF-8", "ANSI_1251"))).ToArray();
var mixedMetadata = DxfFileReader.Read(mixedMetadataBytes).Document;
var metadataReport = GeometryPreflight.Inspect(mixedMetadata, new Sheet(500,500)).BlockingIssues
    .Select(issue => DxfDiagnosticCatalog.CreateDocumentFinding(mixedMetadata, issue, DxfDiagnosticSeverity.Error))
    .ToArray();
Assert(mixedMetadata.Shapes.Single() is DxfLine { Layer: "Деталь" } &&
       mixedMetadata.ReadAudit is { DiagnosticOnly: true, MetadataReviewRequired: true, HasGeometryOmissions: false } &&
       metadataReport.Any(f => f.Help.Code == "DXF-1008" && f.TechnicalMessage.Contains("UTF-16 LE BOM") &&
           f.TechnicalMessage.Contains("ANSI_1251") && f.LocationEn.Contains("unknown")) &&
       metadataReport.Any(f => f.Help.Code == "DXF-2007" && f.TechnicalMessage.Contains("AC9999")) &&
       metadataReport.All(f => f.Help.Code is not ("GEO-3099" or "DXF-1005")),
       "Readable bytes with inconsistent metadata report two typed issues without false geometry loss");
var hiddenMetadataWarnings = mixedMetadata with { Warnings = [] };
bool RefusesMetadata(Action action)
{
    try { action(); return false; }
    catch (FormatException) { return true; }
}
Assert(RefusesMetadata(() => PreviewDxfExporter.ValidateDocument(hiddenMetadataWarnings)) &&
       RefusesMetadata(() => CutProjectDxfWorkspaceCodec.SerializeEditedDocument(hiddenMetadataWarnings)) &&
       RefusesMetadata(() => CutProjectDxfWorkspaceCodec.Create(
           utf8Version.Replace("AC1032", "AC9999").Replace("Деталь", "DETAIL"),
           new Sheet(500,500), new SheetLineAssignmentRegister(), new SheetUShapeAssignmentRegister(),
           new SheetChainAssignmentRegister(), new SheetMixedChainAssignmentRegister())) &&
       RefusesMetadata(() => new DxfPreviewHistory(hiddenMetadataWarnings).Push(decoded1251.Document)) &&
       GeometryPreflight.Inspect(hiddenMetadataWarnings, new Sheet(500,500)).Status == GeometryPreflightStatus.Rejected &&
       !DxfVirtualContourPreview.Build(hiddenMetadataWarnings, new Sheet(500,500)).IsReadyForDisplay &&
       decodedUtf8.Document.ReadAudit is { DiagnosticOnly: false },
       "Read-only metadata classification survives hidden warnings and never blocks matching evidence");
Console.WriteLine("DXF metadata review PASS: typed revision and encoding conflict, read-only even with warnings hidden");

static bool RejectDxfBytes(byte[] file)
{
    try { DxfFileReader.Read(file); return false; }
    catch (FormatException) { return true; }
}
Assert(RejectDxfBytes(System.Text.Encoding.ASCII.GetBytes("AutoCAD Binary DXF\r\n")),
       "Binary DXF format rejected");
Assert(RejectDxfBytes(System.Text.Encoding.ASCII.GetBytes(
    revisionFixture.Replace("ANSI_1251", "ANSI_9999"))),
       "Unknown legacy code page rejected");
Assert(RejectDxfBytes(new byte[]{ 0xff, 0xfe, 0x00 }),
       "Malformed UTF-16 input rejected");
Assert(RejectDxfBytes(new byte[]{ 0xc3, 0x28 }),
       "Undeclared invalid UTF-8 rejected without replacement characters");

foreach (var (name, version) in new[]
{
    ("r2007-multilingual.dxf", "AC1021"),
    ("r2018-multilingual.dxf", "AC1032")
})
{
    var raw = File.ReadAllBytes(Path.Combine("tests", "fixtures", "encoding", name));
    var read = DxfFileReader.Read(raw);
    var doc = read.Document;
    Assert(read.AcadVersion == version && read.EncodingName == "UTF-8 (DXF R2007+)" &&
           doc.ReadAudit is { DiagnosticOnly: false } && doc.Warnings.Count == 0 &&
           doc.InsUnits == 4 && doc.Shapes.Count == 2 &&
           doc.Shapes.All(shape => shape.Layer == "Деталь_测试"),
           $"{name}: real UTF-8 bytes override ordinary legacy metadata without mangling layer names");
    var contours = PreviewDxfExporter.ValidateDocument(doc);
    var topology = PreviewContourTopology.Analyze(contours);
    Assert(topology.IsValid && !topology.CanStartMachine &&
           topology.Rings.Count == 2 && topology.Rings.Count(ring => ring.Depth == 1) == 1 &&
           Math.Abs(topology.NetAreaMm2 - (5000 - 100 * Math.PI)) < 1e-8,
           $"{name}: exact preview topology and area are unaffected by non-Latin layers");
    var auditDir = Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR");
    if (!string.IsNullOrWhiteSpace(auditDir))
    {
        Directory.CreateDirectory(auditDir);
        File.WriteAllText(Path.Combine(auditDir, name + ".encoding.json"), JsonSerializer.Serialize(
            new { read.AcadVersion, read.EncodingName, doc.InsUnits, topology.NetAreaMm2,
                  Layers = doc.Shapes.Select(shape => shape.Layer) }));
    }
    var utf8Bom = new byte[] { 0xef, 0xbb, 0xbf }.Concat(raw).ToArray();
    Assert(DxfFileReader.Read(utf8Bom).Document.Warnings.Count == 0,
           $"{name}: an explicit UTF-8 BOM also tolerates ordinary modern legacy metadata");
    Console.WriteLine($"Multilingual DXF {name}: exact Cyrillic/Chinese layer and correct area");
}
var badModernEncoding = revisionFixture.Replace("AC1015", "AC1021");
Assert(RejectDxfBytes(System.Text.Encoding.GetEncoding(1251).GetBytes(badModernEncoding)),
       "A modern DXF with malformed UTF-8 may not fall back to a legacy decoder");
var unknownModernPage = DxfFileReader.Read(System.Text.Encoding.UTF8.GetBytes(
    badModernEncoding.Replace("ANSI_1251", "UNKNOWN_ENCODING")));
Assert(unknownModernPage.Document.Warnings.Any(x => x.Contains("manual verification")) &&
       GeometryPreflight.Inspect(unknownModernPage.Document, new Sheet(1000, 1000)).Status == GeometryPreflightStatus.Rejected,
       "Unexpected modern metadata is reported, not silently admitted");

const string revisionToken = "9\n$ACADVER\n1\nAC1015";
const string encodingToken = "9\n$DWGCODEPAGE\n3\nANSI_1251";
const string headerBoundary = "0\nENDSEC\n0\nSECTION\n2\nENTITIES";
var ambiguousHeaderFixtures = new[]
{
    revisionFixture.Replace(revisionToken, revisionToken + "\n9\n$acadver\n1\nAC1032"),
    revisionFixture.Replace(revisionToken, revisionToken + "\n" + revisionToken),
    revisionFixture.Replace(encodingToken, encodingToken + "\n9\n$DWGCODEPAGE\n3\nANSI_1252"),
    revisionFixture.Replace(encodingToken, encodingToken + "\n3\nANSI_1252"),
    revisionFixture.Replace("9\n$DWGCODEPAGE\n3", "9\n$DWGCODEPAGE\n1"),
    revisionFixture.Replace("1\nAC1015", "1\n"),
    revisionFixture.Replace(headerBoundary, "0\nSECTION\n2\nENTITIES"),
    revisionFixture[..revisionFixture.IndexOf("0\nENDSEC", StringComparison.Ordinal)] + "0\nEOF",
    revisionFixture.Replace(headerBoundary,
        "0\nENDSEC\n0\nSECTION\n2\nHEADER\n0\nENDSEC\n0\nSECTION\n2\nENTITIES"),
    revisionFixture.Replace("0\nSECTION\n2\nHEADER", "0\nSECTION\n70\n4\n2\nHEADER"),
    "0\nSECTION\n2\nTABLES\n" + revisionFixture
};
foreach (var malformed in ambiguousHeaderFixtures)
{
    foreach (var bytes in new[] {
        System.Text.Encoding.GetEncoding(1251).GetBytes(malformed),
        new byte[] { 0xef, 0xbb, 0xbf }.Concat(System.Text.Encoding.UTF8.GetBytes(malformed)).ToArray()
    })
    {
        DxfDiagnosticHelp? diagnostic = null;
        try { _ = DxfFileReader.Read(bytes); }
        catch (FormatException error) { diagnostic = DxfDiagnosticCatalog.Classify(error); }
        Assert(diagnostic?.Code == "DXF-1006",
               "Ambiguous or incomplete decoding metadata is rejected rather than choosing an arbitrary decoder");
    }
}
var commentsAndEntityMetadata = revisionFixture
    .Replace("1\nAC1015", "999\ncomment\n1\nAC1015")
    .Replace("11\n100\n21\n50", "11\n100\n21\n50\n9\n$ACADVER\n1\nAC1032");
var metadataVerified = DxfFileReader.Read(System.Text.Encoding.GetEncoding(1251).GetBytes(commentsAndEntityMetadata));
Assert(metadataVerified.AcadVersion == "AC1015" &&
       metadataVerified.Document.Shapes.Single() is DxfLine { Layer: "Деталь" },
       "Comments and variables outside the HEADER do not change verified decoding metadata");

// DXF must not silently flatten genuinely 3D or wide entities into cutting contours.
var zLineDxf=revisionFixture.Replace("21\n50","21\n50\n31\n5");
var zLineRead=DxfReader.Parse(zLineDxf);
Assert(zLineRead.Shapes.Count==0 &&
       zLineRead.Warnings.Any(w=>w.Contains("elevation/extrusion")),
       "Nonzero LINE Z is rejected rather than silently projected to 2D");
var widePolylineDxf=string.Join("\n",new[]{
    "0","SECTION","2","HEADER","9","$INSUNITS","70","4",
    "0","ENDSEC","0","SECTION","2","ENTITIES",
    "0","LWPOLYLINE","8","CUT","90","3","70","1",
    "10","0","20","0","40","2",
    "10","10","20","0","10","10","20","10",
    "0","ENDSEC","0","EOF"
});
var wideRead=DxfReader.Parse(widePolylineDxf);
Assert(wideRead.Shapes.Count==0 && wideRead.Warnings.Count>0,
       "Nonzero LWPOLYLINE width rejected until explicit CAD width support exists");

// R12 uses POLYLINE/VERTEX/SEQEND instead of LWPOLYLINE.
var r12Polyline=string.Join("\n",new[]{
    "0","SECTION","2","HEADER","9","$INSUNITS","70","4",
    "0","ENDSEC","0","SECTION","2","ENTITIES",
    "0","POLYLINE","8","CUT","70","1",
    "0","VERTEX","10","0","20","0",
    "0","VERTEX","10","100","20","0",
    "0","VERTEX","10","100","20","50",
    "0","VERTEX","10","0","20","50",
    "0","SEQEND","0","ENDSEC","0","EOF"
});
var r12Shape=DxfReader.Parse(r12Polyline);
Assert(r12Shape.Shapes.Single() is DxfPolyline { Closed:true } &&
       r12Shape.Warnings.Count==0,
       "Legacy R12 2D POLYLINE/VERTEX imported without losing vertices");
var r12Bulged=DxfReader.Parse(r12Polyline.Replace(
    "10\n0\n20\n0", "10\n0\n20\n0\n42\n0.25"));
Assert(r12Bulged.Shapes.Single() is DxfBulgedPolyline &&
       r12Bulged.Warnings.Any(w=>w.Contains("preview-only")),
       "Legacy R12 bulge preserved analytically but excluded from CAM");
var r12MissingEnd=DxfReader.Parse(r12Polyline.Replace(
    "0\nSEQEND\n", ""));
Assert(r12MissingEnd.Warnings.Any(w=>w.Contains("Unterminated")),
       "Legacy R12 POLYLINE without SEQEND fails closed");
var r12ThreeD=DxfReader.Parse(r12Polyline.Replace(
    "0\nVERTEX\n10\n100\n20\n0",
    "0\nVERTEX\n10\n100\n20\n0\n30\n5"));
Assert(r12ThreeD.Warnings.Count>0,
       "3D legacy VERTEX cannot be projected as a valid 2D contour");

// B1: legacy R12 scalar bulges and polyline width/extrusion fields must
// never be silently discarded or interpreted as a cutting centerline.
var r12DuplicateBulge=DxfReader.Parse(r12Polyline.Replace(
    "10\n0\n20\n0", "10\n0\n20\n0\n42\n0.1\n42\n0.5"));
Assert(r12DuplicateBulge.Shapes.Count==0 &&
       r12DuplicateBulge.Warnings.Any(w=>w.Contains("Duplicate legacy VERTEX bulge")),
       "R12 vertex with two competing bulges must reject whole legacy polyline");
var r12HeaderWidth=DxfReader.Parse(r12Polyline.Replace(
    "0\nPOLYLINE\n8\nCUT\n70\n1",
    "0\nPOLYLINE\n8\nCUT\n70\n1\n40\n2"));
Assert(r12HeaderWidth.Shapes.Count==0 &&
       r12HeaderWidth.Warnings.Any(w=>w.Contains("width")),
       "R12 nonzero polyline header width must not silently become thin contour");
var r12VertexWidth=DxfReader.Parse(r12Polyline.Replace(
    "0\nVERTEX\n10\n0\n20\n0",
    "0\nVERTEX\n10\n0\n20\n0\n40\n2"));
Assert(r12VertexWidth.Shapes.Count==0 &&
       r12VertexWidth.Warnings.Any(w=>w.Contains("width")),
       "R12 per-vertex width must reject unsupported wide geometry");
var r12VertexExtrusion=DxfReader.Parse(r12Polyline.Replace(
    "0\nVERTEX\n10\n0\n20\n0",
    "0\nVERTEX\n10\n0\n20\n0\n210\n1"));
Assert(r12VertexExtrusion.Shapes.Count==0 &&
       r12VertexExtrusion.Warnings.Any(w=>w.Contains("3D")),
       "R12 vertex with unsupported extrusion cannot project into verified XY");
foreach(var badR12 in new[]{
    r12DuplicateBulge,r12HeaderWidth,r12VertexWidth,r12VertexExtrusion
})
{
    var gate=GeometryPreflight.Inspect(badR12,new Sheet(200,200));
    Assert(gate.Status==GeometryPreflightStatus.Rejected &&
           !gate.CanGenerateMachineCommands,
           "Unsupported legacy R12 geometry cannot pass preview preflight");
    bool exporterBlocked=false;
    try { PreviewDxfExporter.ValidateDocument(badR12); }
    catch(FormatException) { exporterBlocked=true; }
    Assert(exporterBlocked,
           "Unsupported legacy R12 geometry cannot be verified for DXF export");
}

// Deterministic numerical regression across translations and nesting scales.
// These are synthetic oracle checks, not a substitute for external industrial DXF.
for (int caseNo=1;caseNo<=128;caseNo++)
{
    double originX=(caseNo%2==0?1:-1)*(caseNo*1000.0);
    double originY=caseNo*12.5;
    double side=20+caseNo*0.25;
    double margin=side*0.2;
    var translated=MixedContourAssembler.Assemble([
        ..BoxLines(originX,originY,originX+side,originY+side),
        ..BoxLines(originX+margin,originY+margin,
                   originX+side-margin,originY+side-margin)
    ]);
    Assert(translated.Complete && translated.ClosedPaths.Count==2,
           $"Synthetic ring assembly case {caseNo}");
    var measured=PreviewContourTopology.Analyze(translated.ClosedPaths);
    double expected=side*side-(side-2*margin)*(side-2*margin);
    Assert(measured.IsValid &&
           Math.Abs(measured.NetAreaMm2-expected)<=Math.Max(1e-7,expected*1e-9),
           $"Synthetic translated net area case {caseNo}");
}
// Independent manufacturing exports contain both faces of 4 mm stock
// and connecting 3D edges. Never flatten those into duplicated cut paths.
// Counts for the XY plane are independently verified by ezdxf in CI.
foreach(var item in new[]{("Bottom_Plate_240mm_240mm.dxf",366,122),
                          ("PC_Plate_117mm_122mm.dxf",132,44),
                          ("Top_Plate_240mm_240mm.dxf",192,64)})
{
    var input=File.ReadAllBytes(Path.Combine("tests","fixtures","lgdxrobot2",item.Item1));
    var imported=DxfFileReader.Read(input);
    Assert(imported.AcadVersion=="AC1014" && imported.Document.InsUnits==4,
           $"Manufacturing DXF {item.Item1}: R14 and mm");
    Assert(imported.Document.Shapes.Count==item.Item3,
           $"Manufacturing DXF {item.Item1}: XY-plane count {imported.Document.Shapes.Count}, expected {item.Item3}");
    Assert(imported.Document.Warnings.Count(w=>w.Contains("with elevation/extrusion is unsupported"))==item.Item2-item.Item3,
           $"Manufacturing DXF {item.Item1}: every nonplanar entity is explicitly rejected");
    var gate=GeometryPreflight.Inspect(imported.Document,new Sheet(1000,1000));
    Assert(gate.Status==GeometryPreflightStatus.Rejected && !gate.CanGenerateMachineCommands,
           $"Manufacturing DXF {item.Item1}: partial 2D preview must not pass preflight");
    var spatialReasons = GeometryPreflight.Inspect(imported.Document, new Sheet(1000, 1000))
        .BlockingIssues.Select(issue => DxfDiagnosticCatalog.CreateDocumentFinding(
            imported.Document, issue, DxfDiagnosticSeverity.Error))
        .Where(f => f.Help.Code == "DXF-2005").ToArray();
    Assert(spatialReasons.Length == item.Item2 - item.Item3 &&
           spatialReasons.All(f => f.Layer is null && f.LinePair is null && !f.Help.RepairAvailable),
           $"Manufacturing DXF {item.Item1}: every spatial omission has a typed reason without guessed location");
    Console.WriteLine($"Manufacturing DXF {item.Item1}: {item.Item3} XY entities, {item.Item2-item.Item3} blocked nonplanar entities");
    var manufacturingAuditDir=Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR");
    if(!string.IsNullOrWhiteSpace(manufacturingAuditDir))
    {
        Directory.CreateDirectory(manufacturingAuditDir);
        // Preserve original entity ordering and full analytic parameters.
        // No DXF re-export or flattening is involved in this comparison.
        var assembly=MixedContourAssembler.Assemble(imported.Document.Shapes,0.0001);
        var topology=PreviewContourTopology.Analyze(assembly.ClosedPaths);
        File.WriteAllText(Path.Combine(manufacturingAuditDir,item.Item1+".topology.json"),
            JsonSerializer.Serialize(new { assembly.Complete, assembly.Warnings,
                topology.IsValid, topology.NetAreaMm2, topology.Rings, topology.Issues }));
        Assert(!topology.CanStartMachine,"Topology inspection never authorizes machine movement");
        var auditRows=imported.Document.Shapes.Select(shape=>shape switch
        {
            DxfLine l => new { Type="LINE", Layer=l.Layer, Values=new[]{l.Start.X,l.Start.Y,l.End.X,l.End.Y} },
            DxfCircle o => new { Type="CIRCLE", Layer=o.Layer, Values=new[]{o.Center.X,o.Center.Y,o.Radius} },
            DxfArc a => new { Type="ARC", Layer=a.Layer, Values=new[]{a.Center.X,a.Center.Y,a.Radius,a.StartDeg,a.EndDeg} },
            _ => throw new InvalidOperationException("Unexpected manufacturing fixture shape")
        }).ToArray();
        File.WriteAllText(Path.Combine(manufacturingAuditDir,item.Item1+".geometry.json"),
                          JsonSerializer.Serialize(auditRows));
    }

}
// Preserved third-party flat fabrication drawings: exercise real closed
// LINE networks with multiple parts and holes. The original exporter omitted
// units; only the test copy supplies an explicit unit contract.
foreach (var (name, lines, parts, holes, area) in new[]
{
    ("generate.dxf", 510, 9, 11, 96812.28601975003),
    ("examples_flattened.dxf", 434, 10, 11, 103832.411313695)
})
{
    var original = File.ReadAllBytes(Path.Combine("tests", "fixtures", "openscad-lasercut", name));
    var unconfirmed = DxfFileReader.Read(original);
    Assert(unconfirmed.AcadVersion is null && unconfirmed.Document.InsUnits != 4 &&
           GeometryPreflight.Inspect(unconfirmed.Document, new Sheet(10000, 10000)).Status ==
               GeometryPreflightStatus.Rejected, $"{name}: no implicit millimetre admission");
    var header = System.Text.Encoding.ASCII.GetBytes("0\nSECTION\n2\nHEADER\n9\n$ACADVER\n1\nAC1015\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n");
    var imported = DxfFileReader.Read(header.Concat(original).ToArray());
    Assert(imported.AcadVersion == "AC1015" && imported.Document.InsUnits == 4 &&
           imported.Document.Warnings.Count == 0 && imported.Document.Shapes.Count == lines &&
           imported.Document.Shapes.All(x => x is DxfLine) &&
           imported.Document.Shapes.SequenceEqual(unconfirmed.Document.Shapes),
           $"{name}: test header changes metadata only and preserves every edge");
    var assembly = MixedContourAssembler.Assemble(imported.Document.Shapes, 0.0001);
    Assert(assembly.Complete, $"{name}: {string.Join("; ", assembly.Warnings)}");
    var topology = PreviewContourTopology.Analyze(assembly.ClosedPaths, 0.0001);
    Assert(topology.IsValid && !topology.CanStartMachine,
           $"{name}: {string.Join("; ", topology.Issues)}");
    Assert(topology.Rings.Count == parts + holes &&
           topology.Rings.Count(x => x.Depth == 0 && x.IsMaterialBoundary) == parts &&
           topology.Rings.Count(x => x.Depth == 1 && !x.IsMaterialBoundary) == holes &&
           Math.Abs(topology.NetAreaMm2 - area) <= 1e-6,
           $"{name}: wrong containment or area {topology.NetAreaMm2:R}");
    var auditDir = Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR");
    if (!string.IsNullOrWhiteSpace(auditDir))
    {
        Directory.CreateDirectory(auditDir);
        File.WriteAllText(Path.Combine(auditDir, name + ".flat-topology.json"),
            JsonSerializer.Serialize(new { topology.NetAreaMm2, topology.Rings }));
    }
    Console.WriteLine($"External flat DXF {name}: {lines} edges; {parts} parts; {holes} holes");
}

// Four near endpoints in a tolerance chain admit two apparent greedy joins,
// but the middle endpoints each have two candidates. No ordering can choose.
{
    const double join = 0.0001;
    var edges = new DxfLine[]
    {
        new("CHAIN", new Point2(0,0), new Point2(-10,10)),
        new("CHAIN", new Point2(0.00006,0), new Point2(10,10)),
        new("CHAIN", new Point2(0.00012,0), new Point2(-10,10)),
        new("CHAIN", new Point2(0.00018,0), new Point2(10,10))
    };
    for (int first = 0; first < 4; first++)
    for (int second = 0; second < 4; second++)
    for (int third = 0; third < 4; third++)
    for (int fourth = 0; fourth < 4; fourth++)
    {
        var order = new[] { first, second, third, fourth };
        if (order.Distinct().Count() != 4) continue;
        var assembled = MixedContourAssembler.Assemble(order.Select(i => edges[i]).ToArray(), join);
        Assert(!assembled.Complete && assembled.ClosedPaths.Count == 0 &&
            assembled.Warnings.Any(w => w.EndsWith("Ambiguous endpoint clustering.")),
            $"Non-unique endpoint graph fails closed in DXF order {string.Join(",", order)}");
    }
}

// Cannot auto-close an isolated or cross-layer chains while accepting
// a verified ring whose component edges share one layer.
var styledOpen = DxfReader.Parse(SafeEntityDxf(
    "0","LWPOLYLINE","8","PROFILE","90","3","70","128",
    "10","0","20","0","10","10","20","0","10","10","20","10"));
Assert(styledOpen.Warnings.Count == 0 &&
       styledOpen.Shapes.Single() is DxfPolyline { Closed: false } &&
       !MixedContourAssembler.Assemble(styledOpen.Shapes).Complete,
       "PLINEGEN does not close an isolated open polyline");
var styledCloseA = new DxfLine("PROFILE", new Point2(10,10), new Point2(0,10));
var styledCloseB = new DxfLine("PROFILE", new Point2(0,10), new Point2(0,0));
Assert(MixedContourAssembler.Assemble([..styledOpen.Shapes, styledCloseA, styledCloseB]).Complete &&
       !MixedContourAssembler.Assemble([..styledOpen.Shapes, styledCloseA,
           new DxfLine("OTHER", new Point2(0,10), new Point2(0,0))]).Complete,
       "Open polyline edge chains can close only with actual edges on the same layer");

// Real CC0 mechanical plate drawings: supported circular geometry and
// open, styled polylines that only form rings after joining their actual edges.
foreach (var (name, version, lines, arcs, circles, openPolylines, holes, area) in new[]
{
    ("back-cover-mdf-3mm.dxf", "AC1015", 11, 3, 11, 0, 12, 135093.40586443924),
    ("faceplate-steel-2mm.dxf", "AC1021", 1042, 125, 4, 314, 122, 132112.85603375477)
})
{
    var original = File.ReadAllBytes(Path.Combine("tests", "fixtures", "textime", name));
    var read = DxfFileReader.Read(original);
    Assert(read.AcadVersion == version && read.Document.InsUnits == 4 &&
           read.Document.Warnings.Count == 0 &&
           read.Document.Shapes.Count == lines + arcs + circles + openPolylines &&
           read.Document.Shapes.Count(x => x is DxfLine) == lines &&
           read.Document.Shapes.Count(x => x is DxfArc) == arcs &&
           read.Document.Shapes.Count(x => x is DxfCircle) == circles &&
           read.Document.Shapes.Count(x => x is DxfPolyline { Closed: false }) == openPolylines,
           $"{name}: preserve original types, explicit units and open state");
    var assembly = MixedContourAssembler.Assemble(read.Document.Shapes, 0.0001);
    var top = PreviewContourTopology.Analyze(assembly.ClosedPaths, 0.0001);
    Assert(assembly.Complete && top.IsValid && !top.CanStartMachine,
           $"{name}: {string.Join("; ", assembly.Warnings.Concat(top.Issues))}");
    Assert(top.Rings.Count == holes + 1 && top.Rings.Count(r => r.Depth == 0) == 1 &&
           top.Rings.Count(r => r.Depth == 1) == holes && Math.Abs(top.NetAreaMm2-area) < 1e-6,
           $"{name}: preview contour or area regression");
    var gate = GeometryPreflight.Inspect(read.Document, new Sheet(10000, 10000));
    Assert(gate.Status == GeometryPreflightStatus.Rejected && !gate.CanGenerateMachineCommands,
           $"{name}: broader preview must not broaden CAM admission");
    var auditDir = Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR");
    if (!string.IsNullOrWhiteSpace(auditDir))
    {
        Directory.CreateDirectory(auditDir);
        File.WriteAllText(Path.Combine(auditDir, name + ".curved-topology.json"),
            JsonSerializer.Serialize(new { top.NetAreaMm2, top.Rings }));
    }
    Console.WriteLine($"External curved DXF: {name}, {top.Rings.Count} rings, preview only");
}

// Externally encoded DXF: both bulge signs, both polyline formats and a
// major open arc joined to a separately stored (reversed) chord.
{
    var read = DxfFileReader.Read(File.ReadAllBytes(Path.Combine("tests", "fixtures",
        "independent", "signed-bulge.dxf")));
    var shapes = read.Document.Shapes;
    Assert(read.AcadVersion == "AC1015" && read.Document.InsUnits == 4 &&
           shapes.Count == 5 && shapes.OfType<DxfBulgedPolyline>().Count() == 4 &&
           read.Document.Warnings.Count == 4 &&
           read.Document.Warnings.All(w => w.Contains("preview-only")),
           "Both independently encoded bulge DXF formats retain their preview-only warning");
    var assembly = MixedContourAssembler.Assemble(shapes, 0.0001);
    var top = PreviewContourTopology.Analyze(assembly.ClosedPaths, 0.0001);
    double sweep = 4 * Math.Atan(2);
    double majorArea = 0.5 * 12.5 * 12.5 * (sweep - Math.Sin(sweep));
    Assert(assembly.Complete && top.IsValid && !top.CanStartMachine &&
           top.Rings.Count == 4 && top.Rings.Count(r => r.Depth == 1) == 1 &&
           Math.Abs(top.NetAreaMm2 - (Math.PI * (400 - 25) + 2 * majorArea)) < 1e-8,
           $"Signed bulge topology: {string.Join("; ", assembly.Warnings.Concat(top.Issues))}");
    foreach (var reordered in new[] { shapes.Reverse(), shapes.Skip(3).Concat(shapes.Take(3)) })
    {
        var replay = MixedContourAssembler.Assemble(reordered.ToArray(), 0.0001);
        var replayTopology = PreviewContourTopology.Analyze(replay.ClosedPaths, 0.0001);
        Assert(replay.Complete && replayTopology.IsValid && replayTopology.Rings.Count == 4 &&
               replayTopology.Rings.Count(r => r.Depth == 1) == 1 &&
               Math.Abs(replayTopology.NetAreaMm2 - top.NetAreaMm2) < 1e-8,
               "Reordering valid DXF entities preserves topology and area");
    }
    var gate = GeometryPreflight.Inspect(read.Document, new Sheet(200, 200));
    Assert(gate.Status == GeometryPreflightStatus.Rejected && !gate.CanGenerateMachineCommands,
           "Independent bulge example must not pass manufacturing preflight");
    var auditDir = Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR");
    if (!string.IsNullOrWhiteSpace(auditDir))
    {
        Directory.CreateDirectory(auditDir);
        File.WriteAllText(Path.Combine(auditDir, "signed-bulge.topology.json"),
            JsonSerializer.Serialize(new { top.NetAreaMm2, top.Rings }));
    }

    var major = shapes.OfType<DxfBulgedPolyline>().Single(p => p.Layer == "MAJOR");
    foreach (var (offset, shouldClose) in new[] { (0.000099, true), (0.000101, false) })
    {
        var shiftedChord = new DxfLine("MAJOR", new Point2(70 + offset, 30),
                                      new Point2(90, 30));
        var probe = MixedContourAssembler.Assemble([major, shiftedChord], 0.0001);
        Assert(probe.Complete == shouldClose &&
               probe.ClosedPaths.Count == (shouldClose ? 1 : 0),
               $"Actual endpoint gap {offset}: expected preview closure {shouldClose}: {string.Join("; ", probe.Warnings)}");
    }
}

// A writer can emit optional +Z for the two planar types without changing
// LINE's WCS endpoints or LWPOLYLINE's OCS vertices/arc bulges.
{
    string[] segment = ["0","LINE","8","MODEL","10","40","20","25","30","0",
                        "11","70","21","80","31","-0"];
    string[] identityPolyInput = ["0","LWPOLYLINE","8","MODEL","90","4","70","1","38","0","43","0",
                          "10","15","20","10","10","95","20","10","10","95","20","60","10","15","20","60"];
    string[] plusZ = ["210","-0","220","0","230","1"];
    var line = DxfReader.Parse(SafeEntityDxf([..segment, ..plusZ]));
    Assert(line.Warnings.Count == 0 &&
           line.Shapes.Single() is DxfLine { Start: { X: 40, Y: 25 }, End: { X: 70, Y: 80 } },
           "Explicit +Z LINE preserves exact WCS endpoints and source direction");
    var planar = DxfReader.Parse(SafeEntityDxf([..identityPolyInput, ..plusZ,
        "0","CIRCLE","8","MODEL","10","40","20","50","40","4"]));
    var contours = PreviewDxfExporter.ValidateDocument(planar, 0.0001);
    var top = PreviewContourTopology.Analyze(contours, 0.0001);
    Assert(planar.Warnings.Count == 0 && top.IsValid && !top.CanStartMachine &&
           top.Rings.Count(ring => ring.Depth == 1) == 1 &&
           Math.Abs(top.NetAreaMm2 - (4000 - 16 * Math.PI)) < 1e-8,
           "Explicit +Z LWPOLYLINE preserves a closed boundary and interior hole");
    var curved = DxfReader.Parse(SafeEntityDxf(
        ["0","LWPOLYLINE","90","3","70","1","10","30","20","40","42","0.5",
         "10","70","20","40","10","50","20","70", ..plusZ]));
    Assert(curved.Shapes.Single() is DxfBulgedPolyline { Closed: true } bulged &&
           bulged.Bulges.SequenceEqual([0.5, 0, 0]), "Explicit +Z preserves exact bulge signs and order");

    var rejected = new string[][] {
        [..segment, ..plusZ, "39","1e-13"],
        [..segment, ..plusZ, "30","0"],
        [..segment, "210","0","220","0","230","-1"],
        [..segment, "210","1e-14","220","0","230","1"],
        [..segment, "210","0","230","1"],
        [..identityPolyInput, ..plusZ, "39","2"],
        [..identityPolyInput, ..plusZ, "43","0"],
        [..identityPolyInput, ..plusZ, "40","1e-13"],
        [..identityPolyInput, "210","0","220","0","230","2"],
        [..identityPolyInput, ..plusZ, "210","0"],
    };
    foreach (var example in rejected)
    {
        var refusedIdentity = DxfReader.Parse(SafeEntityDxf(example));
        Assert(refusedIdentity.Shapes.Count == 0 && refusedIdentity.ReadAudit is { DiagnosticOnly: true },
               "Nonzero Z/width, incomplete, duplicate, or non-identity normal remains diagnostic-only");
    }
    var path = Path.Combine("tests", "fixtures", "ocs", "r2018-explicit-linear-plus-z.dxf");
    var independent = DxfFileReader.Read(File.ReadAllBytes(path));
    Assert(independent.AcadVersion == "AC1032" && independent.Document.InsUnits == 4 &&
           independent.Document.Warnings.Count == 0 && independent.Document.Shapes.Count == 2 &&
           independent.Document.Shapes.OfType<DxfPolyline>().Single() is { Closed: true } ring &&
           ring.Vertices.SequenceEqual([new(15, 10), new(95, 10), new(95, 60), new(15, 60)]) &&
           independent.Document.Shapes.OfType<DxfLine>().Single() is
               { Start: { X: 40, Y: 25 }, End: { X: 70, Y: 80 } },
           "Independent R2018 with explicit +Z preserves line direction, vertices and closure");
    Console.WriteLine("DXF explicit +Z LINE/LWPOLYLINE PASS: exact coordinates, bulge and hole; strict losses refused");
}

// Some R14 exports write the identity object coordinate system explicitly.
static DxfImportResult ExplicitCircleOcs(params string[] ocs) => DxfReader.Parse(SafeEntityDxf(
    ["0","CIRCLE","8","OCS","10","40","20","50","30","0","40","4", ..ocs]));
var identityCircle = ExplicitCircleOcs("210","0","220","-0","230","1");
Assert(identityCircle.Warnings.Count == 0 &&
       identityCircle.Shapes.Single() is DxfCircle { Center: { X: 40, Y: 50 }, Radius: 4 },
       "Exactly +Z CIRCLE OCS is an identity, including signed zero");
var reflectedCircle = ExplicitCircleOcs("210","-0","220","0","230","-1");
Assert(reflectedCircle.Warnings.Count == 0 &&
       reflectedCircle.Shapes.Single() is DxfCircle { Center: { X: -40, Y: 50 }, Radius: 4 },
       "Exactly -Z flat CIRCLE reflects only the OCS X centre coordinate");
var reflectedHole = DxfReader.Parse(SafeEntityDxf(
    ["0","LWPOLYLINE","8","MODEL","90","4","70","1","10","20","20","10",
     "10","90","20","10","10","90","20","90","10","20","20","90",
     "0","CIRCLE","8","MODEL","10","-40","20","50","30","0","40","4","210","0","220","0","230","-1"]));
var reflectedHoleContours = PreviewDxfExporter.ValidateDocument(reflectedHole, 0.0001);
var reflectedHoleTopology = PreviewContourTopology.Analyze(reflectedHoleContours, 0.0001);
Assert(reflectedHoleTopology.IsValid && !reflectedHoleTopology.CanStartMachine &&
       reflectedHole.Shapes.OfType<DxfCircle>().Single().Center == new Point2(40, 50) &&
       reflectedHoleTopology.Rings.Count == 2 && reflectedHoleTopology.Rings.Count(r => r.Depth == 1) == 1 &&
       Math.Abs(reflectedHoleTopology.NetAreaMm2 - (5600 - 16 * Math.PI)) < 1e-8,
       "Flattened -Z CIRCLE is a true owned interior hole, with exact analytic area");
var reflectedHoleReopened = DxfReader.Parse(PreviewDxfExporter.Export(reflectedHoleContours, 0.0001));
var reflectedHoleExported = PreviewContourTopology.Analyze(
    PreviewDxfExporter.ValidateDocument(reflectedHoleReopened, 0.0001), 0.0001);
Assert(reflectedHoleExported.IsValid && reflectedHoleExported.Rings.Count(r => r.Depth == 1) == 1 &&
       Math.Abs(reflectedHoleExported.NetAreaMm2 - reflectedHoleTopology.NetAreaMm2) < 1e-8,
       "Export/reopen preserves the owned world-XY hole and its area");

foreach (var nonIdentityOcs in new string[][]
{
    ["210","0","220","0","230","-2"],
    ["210","0","220","0","230","-1","38","1e-13"],
    ["210","0","220","0","230","-1","39","-1e-13"],
    ["210","0","220","0","230","-1","30","1e-13"],
    ["210","0","220","0","230","-1","210","0"],
    ["210","0","220","0","230","-1","39","0","39","0"],
    ["210","0.000000000001","220","0","230","-1"],
    ["210","0.000000000001","220","0","230","1"],
    ["210","0","220","0","230","0"],
    ["210","0","230","1"],
    ["210","0","220","0","230","1","230","1"],
    ["210","0","220","0","230","NaN"],
    ["210","0","220","0","230","1","39","2"],
    ["210","0","220","0","230","1","38","2"]
})
{
    var refused = ExplicitCircleOcs(nonIdentityOcs);
    Assert(refused.Shapes.Count == 0 && refused.Warnings.Count == 1 &&
           !GeometryPreflight.Inspect(refused, new Sheet(100, 100)).CanGenerateMachineCommands,
           $"Refused tilted, ambiguous or nonflat explicit circle OCS: {string.Join(" ", nonIdentityOcs)}");
}

Console.WriteLine("DXF reflected flat CIRCLE OCS PASS: exact world centre, hole ownership, area and round trip");

// A separately written R2000 ARC crosses 0° with an explicit identity OCS.
{
    const string name = "r2000-explicit-arc-plus-z.dxf";
    var path = Path.Combine("tests", "fixtures", "ocs", name);
    var imported = DxfFileReader.Read(File.ReadAllBytes(path)).Document;
    var explicitArc = imported.Shapes.OfType<DxfArc>().Single();
    Assert(imported.InsUnits == 4 && imported.Shapes.Count == 2 && imported.Warnings.Count == 0 &&
           explicitArc is { Center: { X: 30, Y: 40 }, Radius: 10, StartDeg: 270, EndDeg: 90 },
           "Explicit +Z ARC preserves raw centre, radius and wrapping CCW angles");
    var contours = PreviewDxfExporter.ValidateDocument(imported, 0.0001);
    var topology = PreviewContourTopology.Analyze(contours, 0.0001);
    var bounds = PreviewContourBounds.Measure(contours.Single());
    Assert(topology.IsValid && !topology.CanStartMachine && topology.Rings.Count == 1 &&
           topology.Rings.Single().Depth == 0 && Math.Abs(topology.NetAreaMm2 - 50 * Math.PI) < 1e-8 &&
           bounds.IsValid && Math.Abs(bounds.MinX - 30) < 1e-8 &&
           Math.Abs(bounds.MinY - 30) < 1e-8 && Math.Abs(bounds.MaxX - 40) < 1e-8 &&
           Math.Abs(bounds.MaxY - 50) < 1e-8,
           "Identity OCS ARC and chord enclose the right semicircle, without machine authorization");
    var auditDir = Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR");
    if (!string.IsNullOrWhiteSpace(auditDir))
    {
        Directory.CreateDirectory(auditDir);
        File.WriteAllText(Path.Combine(auditDir, name + ".ocs.json"), JsonSerializer.Serialize(
            new { Arc = new[] { explicitArc.Center.X, explicitArc.Center.Y, explicitArc.Radius, explicitArc.StartDeg, explicitArc.EndDeg },
                  Bounds = new[] { bounds.MinX, bounds.MinY, bounds.MaxX, bounds.MaxY },
                  topology.NetAreaMm2 }));
    }
    foreach (var groups in new string[][]
    {
        ["210","0","220","0","230","-1"], ["210","0","220","0","230","2"],
        ["210","0.000000000001","220","0","230","1"], ["210","0","230","1"],
        ["210","0","220","0","230","1","210","0"], ["210","0","220","0","230","NaN"],
        ["210","0","220","0","230","1","39","2"], ["210","0","220","0","230","1","38","2"]
    })
    {
        var refused = DxfReader.Parse(SafeEntityDxf(
            ["0","ARC","8","OCS","10","30","20","40","30","0","40","10","50","270","51","90", ..groups]));
        Assert(refused.Shapes.Count == 0 && refused.Warnings.Count == 1,
               $"Refuse an invalid or nonidentity explicit ARC normal: {string.Join(" ", groups)}");
    }
}

// Spatial policy does not classify width or broken numeric metadata as 3D.
var mixedSpatialDoc = DxfReader.Parse(SafeEntityDxf(
    ["0","LWPOLYLINE","8","MODEL","90","3","70","1","43","2",
     "10","15","20","15","10","40","20","15","10","20","20","40",
     "0","ARC","8","MODEL","10","40","20","50","40","4","50","0","51","90","210","0","220","0","230","-1",
     "0","ARC","8","MODEL","10","20","20","25","40","4","50","0","51","90","210","0","230","1",
     "0","CIRCLE","8","MODEL","10","20","20","20","40","10"]));
var mixedSpatialGate = GeometryPreflight.Inspect(mixedSpatialDoc, new Sheet(100, 100));
var spatialHelp = mixedSpatialGate.BlockingIssues.Select(issue =>
    DxfDiagnosticCatalog.CreateDocumentFinding(mixedSpatialDoc, issue, DxfDiagnosticSeverity.Error))
    .Select(f => f.Help.Code).ToArray();
Assert(mixedSpatialDoc.ReadAudit is { PreviewEntities: 1, SkippedEntities: 3, DiagnosticOnly: true } &&
       mixedSpatialGate.Status == GeometryPreflightStatus.Rejected &&
       new[] { "DXF-2005", "DXF-2006", "DXF-1003" }.All(code => spatialHelp.Count(c => c == code) == 1) &&
       !DxfVirtualContourPreview.Build(mixedSpatialDoc, new Sheet(100, 100)).IsReadyForDisplay,
       "Spatial orientation, width and malformed group have different reasons, with no silent projection or width loss");
Console.WriteLine("DXF spatial omission diagnostics PASS: distinct spatial, width and malformed reasons");

// Independent exports must not mix a layout's circle/polyline with the part.
foreach (var (version, units) in new (string, int?)[]
{
    ("r12", null), ("r2000", 4), ("r2018", 4)
})
{
    var name = version + "-model-and-paper.dxf";
    var layoutDoc = DxfFileReader.Read(File.ReadAllBytes(Path.Combine("tests", "fixtures", "layout", name))).Document;
    var circle = layoutDoc.Shapes.OfType<DxfCircle>().Single();
    Assert(layoutDoc.InsUnits == units && layoutDoc.Shapes.Count == 1 &&
           circle is { Center: { X: 20, Y: 20 }, Radius: 10 } &&
           layoutDoc.ReadAudit is { PreviewEntities: 1, SkippedEntities: 2, StructureUncertain: false, DiagnosticOnly: true } &&
           layoutDoc.Warnings.Count(w => w.Contains("Paper-space entity")) == 2 &&
           GeometryPreflight.Inspect(layoutDoc, new Sheet(100, 100)).Status == GeometryPreflightStatus.Rejected,
           $"{name}: paper-space circle and whole polyline omitted and counted; mixed file remains diagnostic");
    var auditDir = Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR");
    if (!string.IsNullOrWhiteSpace(auditDir))
    {
        Directory.CreateDirectory(auditDir);
        File.WriteAllText(Path.Combine(auditDir, name + ".layout.json"), JsonSerializer.Serialize(
            new { Circle = new[] { circle.Center.X, circle.Center.Y, circle.Radius },
                  layoutDoc.ReadAudit!.PreviewEntities, layoutDoc.ReadAudit.SkippedEntities,
                  layoutDoc.ReadAudit.DiagnosticOnly }));
    }
}
foreach (var (groups, expectedModel, uncertain) in new (string[], bool, bool)[]
{
    ([], true, false), (["67","0"], true, false), (["410","Model"], true, false),
    (["67","0","410","Model"], true, false),
    (["67","1"], false, false), (["410","Sheet A"], false, false),
    (["67","1","410","Sheet A"], false, false),
    (["67","0","410","Sheet A"], false, true), (["67","1","410","Model"], false, true),
    (["67","0","67","0"], false, true), (["410","Model","410","Model"], false, true),
    (["67","2"], false, true), (["67","-1"], false, true), (["67","0.0"], false, true),
    (["410",""], false, true)
})
{
    var observed = DxfReader.Parse(SafeEntityDxf(
        ["0","CIRCLE","8","MODEL","10","20","20","20","40","10", ..groups]));
    Assert(observed.Shapes.Count == (expectedModel ? 1 : 0) &&
           observed.ReadAudit is { } layoutAudit && layoutAudit.StructureUncertain == uncertain &&
           layoutAudit.SkippedEntities == (expectedModel ? 0 : 1),
           $"DXF layout classification: {string.Join(" ", groups)}");
}
var conflictingLayoutVertex = DxfReader.Parse(SafeEntityDxf(
    ["0","POLYLINE","8","MODEL","70","1","0","VERTEX","8","MODEL","10","5","20","5",
     "0","VERTEX","8","MODEL","67","1","10","5","20","10","0","SEQEND"]));
Assert(conflictingLayoutVertex.Shapes.Count == 0 &&
       conflictingLayoutVertex.Warnings.Any(w => w.Contains("paper-space VERTEX")),
       "A model-space legacy POLYLINE cannot take vertices from paper space");

// Two unchanged modern CAD-N upstream synthetic examples (not production drawings).
foreach (var (fixtureName, width, height, ringCount, netArea) in new[]
{
    ("04_arc_profile.dxf", 80d, 40d, 1, 1600d + 400d * Math.PI),
    ("02_rectangle_with_hole.dxf", 100d, 100d, 2, 10000d - 225d * Math.PI)
})
{
    var read = DxfFileReader.Read(File.ReadAllBytes(Path.Combine("tests", "fixtures", "cad-n", fixtureName)));
    Assert(read.AcadVersion == "AC1024" && read.Document.InsUnits == 4 &&
           read.Document.ReadAudit is { DiagnosticOnly: false }, fixtureName + ": original R2010 millimetres");
    var (fixturePaths, fixtureTopology) = (PreviewDxfExporter.ValidateDocument(read.Document, 0.0001),
        DxfVirtualContourPreview.Build(read.Document, new Sheet(100, 100), 0.0001));
    var allBounds = fixturePaths.Select(PreviewContourBounds.Measure).ToArray();
    double[] bounds = [allBounds.Min(r => r.MinX), allBounds.Min(r => r.MinY),
                       allBounds.Max(r => r.MaxX), allBounds.Max(r => r.MaxY)];
    Assert(allBounds.All(r => r.IsValid) && fixtureTopology.IsReadyForDisplay &&
           !fixtureTopology.CanStartMachine && fixtureTopology.Frames.Count == ringCount &&
           fixtureTopology.Frames.Count(r => r.Depth == 1) == ringCount - 1 &&
           bounds.Zip(new[] { 0d, 0d, width, height }).All(z => Math.Abs(z.First - z.Second) < 1e-8) &&
           Math.Abs(fixtureTopology.NetAreaMm2 - netArea) < 1e-8,
           fixtureName + ": real serialized geometry matches the analytic reference");
    var auditDir = Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR");
    if (!string.IsNullOrWhiteSpace(auditDir))
    {
        Directory.CreateDirectory(auditDir);
        File.WriteAllText(Path.Combine(auditDir, fixtureName + ".cadn.json"), JsonSerializer.Serialize(
            new { Bounds = bounds, Rings = ringCount, fixtureTopology.NetAreaMm2 }));
    }
}

// Edit an upstream licensed R2010 drawing, save only to a new path and reopen.
{
    var exportedInput = File.ReadAllBytes(Path.Combine("tests", "fixtures", "cad-n", "02_rectangle_with_hole.dxf"));
    var candidate = PreviewCircleHoleEditor.SetHole(DxfFileReader.Read(exportedInput).Document,
        0, new PreviewPoint(50, 50), 20, 0.0001);
    var paths = PreviewDxfExporter.ValidateDocument(candidate, 0.0001);
    var contents = PreviewDxfExporter.Export(paths, 0.0001);
    var testDir = Directory.CreateTempSubdirectory("aicutpro-geometry-");
    try
    {
        var originalPath = Path.Combine(testDir.FullName, "original.dxf");
        var savePath = Path.Combine(testDir.FullName, "edited.dxf");
        var stalePath = Path.Combine(testDir.FullName, "stale.dxf");
        var racePath = Path.Combine(testDir.FullName, "race.dxf");
        File.WriteAllBytes(originalPath, exportedInput);
        bool originalRefused = false, staleRefused = false, raceRefused = false;
        try { await PreviewDxfFile.SaveNewAsync(originalPath, contents); }
        catch (IOException) { originalRefused = true; }
        try { await PreviewDxfFile.SaveNewAsync(stalePath, contents, () => throw new FormatException("stale")); }
        catch (FormatException) { staleRefused = true; }
        try { await PreviewDxfFile.SaveNewAsync(racePath, contents, () => File.WriteAllText(racePath, "other")); }
        catch (IOException) { raceRefused = true; }
        bool checkedAtPublish = false;
        await PreviewDxfFile.SaveNewAsync(savePath, contents, () =>
        {
            checkedAtPublish = true;
            Assert(!File.Exists(savePath), "Target not published before the freshness check");
        });
        var fileText = File.ReadAllText(savePath);
        var reopened = PreviewDxfRoundTripVerifier.Verify(paths, fileText, 0.0001);
        var restored = PreviewContourTopology.Analyze(reopened, 0.0001);
        Assert(originalRefused && File.ReadAllBytes(originalPath).SequenceEqual(exportedInput) &&
               staleRefused && !File.Exists(stalePath) && raceRefused && File.ReadAllText(racePath) == "other" &&
               checkedAtPublish && !Directory.EnumerateFiles(testDir.FullName, "*.tmp").Any() &&
               restored.IsValid && restored.Rings.Count == 2 && restored.Rings.Count(r => r.Depth == 1) == 1 &&
               Math.Abs(restored.NetAreaMm2 - (10000 - 100 * Math.PI)) < 1e-8,
               "Native-path DXF round trip preserves boundary, hole and area; old/racing files and stale snapshots are protected");
        Console.WriteLine("DXF new-file export PASS: protected original, stale/race refusal, exact edited round trip");
        var firstText = contents.Replace("\r\n", "\n", StringComparison.Ordinal);
        var secondText = firstText.Replace("\n", "\r\n", StringComparison.Ordinal);
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var contested = Path.Combine(testDir.FullName, $"parallel-{attempt}.dxf");
            using var finish = new Barrier(2);
            async Task<string?> WriteAtSameTime(string payload)
            {
                try
                {
                    await PreviewDxfFile.SaveNewAsync(contested, payload, () =>
                    {
                        if (!finish.SignalAndWait(TimeSpan.FromSeconds(15)))
                            throw new TimeoutException("Two DXF exports did not reach publication.");
                    });
                    return payload;
                }
                catch (IOException) { return null; }
            }
            var completed = await Task.WhenAll(Task.Run(() => WriteAtSameTime(firstText)),
                Task.Run(() => WriteAtSameTime(secondText)));
            var winner = completed.OfType<string>().Single();
            Assert(File.ReadAllText(contested) == winner && !Directory.EnumerateFiles(testDir.FullName, "*.tmp").Any(),
                "Concurrent new-file DXF publication must expose exactly one complete, unmodified winner");
        }
        Console.WriteLine("Concurrent DXF new-file publication PASS: single winner, complete result and no staging residue");
    }
    finally { testDir.Delete(true); }
}

// Original R14 manufacturing files with signed bulges and explicit +Z circles.
foreach (var (name, circles, curved, straight, parts, holes, expected) in new[]
{
    ("mid-acrylic.dxf", 10, 2, 0, 2, 10, 6376.576729951955),
    ("foldkb-bottom-plate.dxf", 11, 1, 0, 1, 11, 20373.032140427826),
    ("foldkb-switch-plate-left.dxf", 10, 1, 39, 1, 49, 12938.400723898403)
})
{
    var sourcePath = Path.Combine("tests", "fixtures", "foldkb", name);
    var sourceBytes = File.ReadAllBytes(sourcePath);
    var read = DxfFileReader.Read(sourceBytes);
    var doc = read.Document;
    var nativeCircles = doc.Shapes.OfType<DxfCircle>().ToArray();
    Assert(read.AcadVersion == "AC1014" && doc.InsUnits == 4 &&
           doc.Shapes.Count == circles + curved + straight && nativeCircles.Length == circles &&
           doc.Shapes.Count(s => s is DxfBulgedPolyline { Closed: true }) == curved &&
           doc.Shapes.Count(s => s is DxfPolyline { Closed: true }) == straight &&
           doc.Warnings.Count == curved && doc.Warnings.All(w => w.Contains("preview-only")),
           $"{name}: no silently dropped CIRCLE, POLYLINE or unexpectedly accepted flags");
    const double joinMm = 0.0001;
    var assembly = MixedContourAssembler.Assemble(doc.Shapes, joinMm);
    var top = PreviewContourTopology.Analyze(assembly.ClosedPaths, joinMm);
    Assert(assembly.Complete && top.IsValid && !top.CanStartMachine &&
           top.Rings.Count == parts + holes &&
           top.Rings.Count(ring => ring.Depth == 0) == parts &&
           top.Rings.Count(ring => ring.Depth == 1) == holes &&
           Math.Abs(top.NetAreaMm2 - expected) < 1e-8,
           $"{name}: complete geometry preview with exact nested hole counts");
    var gate = GeometryPreflight.Inspect(doc, new Sheet(10000, 10000));
    Assert(gate.Status == GeometryPreflightStatus.Rejected && !gate.CanGenerateMachineCommands,
           $"{name}: new fixture stays outside manufacturing admission");
    var checkedRings = PreviewDxfExporter.ValidateDocument(doc, joinMm);
    var geometryText = PreviewDxfExporter.Export(checkedRings, joinMm);
    byte[] newFileBytes;
    var outputDir = Directory.CreateTempSubdirectory("aicutpro-foldkb-");
    try
    {
        var copyPath = Path.Combine(outputDir.FullName, name);
        var targetPath = Path.Combine(outputDir.FullName, "verified-geometry.dxf");
        File.WriteAllBytes(copyPath, sourceBytes);
        await PreviewDxfFile.SaveNewAsync(targetPath, geometryText);
        newFileBytes = File.ReadAllBytes(targetPath);
        Assert(File.ReadAllBytes(copyPath).SequenceEqual(sourceBytes) &&
               File.ReadAllBytes(sourcePath).SequenceEqual(sourceBytes),
               $"{name}: original drawing remains byte-identical after separate export");
    }
    finally { outputDir.Delete(true); }
    var exportedDrawing = DxfFileReader.Read(newFileBytes);
    var checkedReopen = PreviewDxfRoundTripVerifier.Verify(checkedRings,
        System.Text.Encoding.UTF8.GetString(newFileBytes), joinMm);
    var reopenedTopology = PreviewContourTopology.Analyze(checkedReopen, joinMm);
    Assert(exportedDrawing.AcadVersion == "AC1032" && exportedDrawing.Document.InsUnits == 4 &&
           exportedDrawing.Document.ReadAudit is { DiagnosticOnly: false } &&
           exportedDrawing.Document.Warnings.Count == 0 &&
           exportedDrawing.Document.Shapes.All(s => s is DxfLine or DxfArc) &&
           reopenedTopology.IsValid && !reopenedTopology.CanStartMachine &&
           reopenedTopology.Rings.Count(r => r.Depth == 0) == parts &&
           reopenedTopology.Rings.Count(r => r.Depth == 1) == holes &&
           Math.Abs(reopenedTopology.NetAreaMm2 - expected) < 1e-8,
           $"{name}: separate verified DXF rejoins to the same fully checked geometry, geometry only");
    var auditDir = Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR");
    if (!string.IsNullOrWhiteSpace(auditDir))
    {
        Directory.CreateDirectory(auditDir);
        File.WriteAllBytes(Path.Combine(auditDir, name + ".roundtrip.dxf"), newFileBytes);
        File.WriteAllText(Path.Combine(auditDir, name + ".foldkb.json"), JsonSerializer.Serialize(
            new { top.NetAreaMm2, top.Rings, Circles = nativeCircles.Select(c => new[] { c.Center.X, c.Center.Y, c.Radius }) }));
    }
    Console.WriteLine($"{name}: FoldKB geometry round trip PASS; source unchanged, {parts} parts and {holes} holes");
    Console.WriteLine($"FoldKB production DXF {name}: {parts} parts, {holes} holes, preview only");
}

// Real upstream R2013 DXF; fetched and pinned separately from project fixtures.
if (Environment.GetEnvironmentVariable("AI_CUTPRO_LATTEPANDA_DXF") is { Length: > 0 } standPath)
{
    var original = File.ReadAllBytes(standPath);
    Assert(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original))
               .Equals("fd5be4252689db2af6fb8b34a0626426630f46ece09aece11ed3f6e71120cf12",
                   StringComparison.OrdinalIgnoreCase), "LattePanda original bytes");
    var read = DxfFileReader.Read(original);
    var doc = read.Document;
    Assert(read.AcadVersion == "AC1027" && doc.InsUnits == 4 && doc.Warnings.Count == 0 &&
           doc.ReadAudit is { DiagnosticOnly: false, PreviewEntities: 21, SkippedEntities: 0 } &&
           doc.Shapes.Count(s => s is DxfLine) == 8 &&
           doc.Shapes.Count(s => s is DxfArc) == 4 &&
           doc.Shapes.Count(s => s is DxfCircle) == 9,
           "LattePanda original R2013: mm and complete LINE/ARC/CIRCLE read");
    const double joinMm = 0.0001;
    var paths = PreviewDxfExporter.ValidateDocument(doc, joinMm);
    var topo = PreviewContourTopology.Analyze(paths, joinMm);
    var bounds = paths.Select(PreviewContourBounds.Measure).ToArray();
    var drawingBounds = new[] { bounds.Min(b => b.MinX), bounds.Min(b => b.MinY),
                                bounds.Max(b => b.MaxX), bounds.Max(b => b.MaxY) };
    var totalLength = paths.Sum(path => PreviewContourMetrics.Measure(path, joinMm).PerimeterMm);
    var exactArea = 558.8 * 431.8 - (88 * 70 - (4 - Math.PI) * 9) +
                    Math.PI * (30 * 30 + 8 * 1.5 * 1.5);
    var exactLength = 2 * (558.8 + 431.8) + 2 * (82 + 64) +
                      2 * Math.PI * (3 + 30 + 8 * 1.5);
    var countAtDepth = topo.Rings.GroupBy(r => r.Depth).OrderBy(g => g.Key)
        .Select(g => (g.Key, g.Count())).ToArray();
    Assert(topo.IsValid && !topo.CanStartMachine && countAtDepth.SequenceEqual(new[] { (0, 1), (1, 1), (2, 9) }) &&
           drawingBounds.Zip(new[] { 0d, 0, 558.8, 431.8 }).All(p => Math.Abs(p.First - p.Second) < 1e-8) &&
           Math.Abs(topo.NetAreaMm2 - exactArea) < 1e-8 && Math.Abs(totalLength - exactLength) < 1e-8,
           "LattePanda: nested geometry, analytic lengths, areas and bounds");
    var standExport = PreviewDxfExporter.Export(paths, joinMm);
    var reopened = PreviewDxfRoundTripVerifier.Verify(paths, standExport, joinMm);
    var secondTopology = PreviewContourTopology.Analyze(reopened, joinMm);
    Assert(secondTopology.IsValid && !secondTopology.CanStartMachine &&
           Math.Abs(secondTopology.NetAreaMm2 - topo.NetAreaMm2) < 1e-8 &&
           File.ReadAllBytes(standPath).SequenceEqual(original),
           "LattePanda: verified separate R2018 drawing, unchanged original");
    if (Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR") is { Length: > 0 } auditDir)
    {
        Directory.CreateDirectory(auditDir);
        // Ephemeral runner files for independent checks, excluded from artifacts.
        File.WriteAllText(Path.Combine(auditDir, "lattepanda-stand.roundtrip.dxf"), standExport);
        File.WriteAllText(Path.Combine(auditDir, "lattepanda-stand.json"), JsonSerializer.Serialize(
            new { topo.NetAreaMm2, topo.Rings, DrawingBounds = drawingBounds, TotalLength = totalLength }));
    }
    Console.WriteLine("LattePanda original R2013 PASS: 21 entities, 11 nested rings, separate R2018 reimport");
}

// Licensed R2007 physical keyboard plate: modern straight outline and many real holes.
if (Environment.GetEnvironmentVariable("AI_CUTPRO_KEYCOOL_DXF") is { Length: > 0 } keycoolPath)
{
    var original = File.ReadAllBytes(keycoolPath);
    Assert(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original))
               .Equals("25ee6c2165462a1b09ea46be347079cfadf2dfbbfce75250dc7e2dbccfe06f4d",
                   StringComparison.OrdinalIgnoreCase), "Keycool original bytes");
    var read = DxfFileReader.Read(original);
    var doc = read.Document;
    Assert(read.AcadVersion == "AC1021" && doc.InsUnits == 4 && doc.Warnings.Count == 0 &&
           doc.ReadAudit is { DiagnosticOnly: false, PreviewEntities: 472, SkippedEntities: 0 } &&
           doc.Shapes.Count(s => s is DxfLine) == 468 && doc.Shapes.Count(s => s is DxfCircle) == 4,
           "Keycool original R2007: mm and complete LINE/CIRCLE read");
    const double joinMm = 0.0001;
    var paths = PreviewDxfExporter.ValidateDocument(doc, joinMm);
    var topo = PreviewContourTopology.Analyze(paths, joinMm);
    var outer = topo.Rings.Single(r => r.Depth == 0);
    Assert(topo.IsValid && !topo.CanStartMachine && topo.Rings.Count == 89 &&
           topo.Rings.Count(r => r.Depth == 1 && r.ParentIndex == outer.Index) == 88,
           "Keycool: all 88 cutouts are contained by the same exterior");
    var export = PreviewDxfExporter.Export(paths, joinMm);
    var reopened = PreviewDxfRoundTripVerifier.Verify(paths, export, joinMm);
    var restored = PreviewContourTopology.Analyze(reopened, joinMm);
    Assert(restored.IsValid && restored.Rings.Count == 89 &&
           Math.Abs(restored.NetAreaMm2 - topo.NetAreaMm2) < 1e-8 &&
           original.SequenceEqual(File.ReadAllBytes(keycoolPath)),
           "Keycool: separate R2018 drawing, preserved hierarchy and unchanged original");
    if (Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR") is { Length: > 0 } auditDir)
    {
        Directory.CreateDirectory(auditDir);
        File.WriteAllText(Path.Combine(auditDir, "keycool-plate.roundtrip.dxf"), export);
        File.WriteAllText(Path.Combine(auditDir, "keycool-plate.json"), JsonSerializer.Serialize(
            new { topo.NetAreaMm2, topo.Rings }));
    }
    var shifted = PreviewRigidTransformEditor.Translate(paths, 13, 317, joinMm);
    var shiftedDxf = PreviewDxfExporter.Export(shifted.Rings, joinMm);
    var shiftedPaths = PreviewDxfRoundTripVerifier.Verify(shifted.Rings, shiftedDxf, joinMm);
    var shiftedTopo = PreviewContourTopology.Analyze(shiftedPaths, joinMm);
    var shiftedOuter = shiftedTopo.Rings.Single(r => r.Depth == 0);
    var shiftedBounds = shiftedPaths.Select(PreviewContourBounds.Measure).ToArray();
    Assert(shiftedTopo.IsValid && shiftedTopo.Rings.Count == 89 &&
           shiftedTopo.Rings.Count(r => r.Depth == 1 && r.ParentIndex == shiftedOuter.Index) == 88 &&
           Math.Abs(shiftedTopo.NetAreaMm2 - topo.NetAreaMm2) < 1e-8 &&
           Math.Abs(shiftedBounds.Min(b => b.MinX) - 40.5) < 1e-8 &&
           Math.Abs(shiftedBounds.Min(b => b.MinY) - 10) < 1e-8,
           "Keycool: move out of negative Y preserves all 88 cutouts and the net area");
    if (Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR") is { Length: > 0 } translatedAudit)
        File.WriteAllText(Path.Combine(translatedAudit, "keycool-plate.shifted.dxf"), shiftedDxf);
    Console.WriteLine("Keycool verified translation PASS: negative Y moved into positive Y, all 88 owners");
    Console.WriteLine("Keycool original R2007 PASS: 472 entities, 88 owned holes, separate R2018 reimport");
}

// Original R2018 electronics enclosure: distinct from the separate LINE/ARC corpus criterion.
if (Environment.GetEnvironmentVariable("AI_CUTPRO_TURING_DXF") is { Length: > 0 } turingPath)
{
    var original = File.ReadAllBytes(turingPath);
    Assert(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original))
               .Equals("e84173ff915c9d196993c14aa592fa80c3d0c13ebdb62e7bd36bd11bea722542",
                   StringComparison.OrdinalIgnoreCase), "Turing enclosure original bytes");
    var read = DxfFileReader.Read(original);
    var doc = read.Document;
    Assert(read.AcadVersion == "AC1032" && doc.InsUnits == 4 && doc.Warnings.Count == 0 &&
           doc.ReadAudit is { DiagnosticOnly: false, PreviewEntities: 12, SkippedEntities: 0 } &&
           doc.Shapes.Count(s => s is DxfCircle) == 10 &&
           doc.Shapes.Count(s => s is DxfPolyline or DxfBulgedPolyline) == 2,
           "Turing enclosure R2018: complete millimetre POLYLINE/CIRCLE import");
    const double joinMm = 0.0001;
    var paths = PreviewDxfExporter.ValidateDocument(doc, joinMm);
    var topo = PreviewContourTopology.Analyze(paths, joinMm);
    var outer = topo.Rings.Single(r => r.Depth == 0);
    Assert(topo.IsValid && !topo.CanStartMachine && topo.Rings.Count == 12 &&
           topo.Rings.Count(r => r.Depth == 1 && r.ParentIndex == outer.Index) == 11 &&
           Math.Abs(topo.NetAreaMm2 - 15281.12922266427) < 1e-7,
           "All 11 actual cutouts have one owner and the measured area agrees");
    var export = PreviewDxfExporter.Export(paths, joinMm);
    var reopened = PreviewDxfRoundTripVerifier.Verify(paths, export, joinMm);
    Assert(PreviewContourTopology.Analyze(reopened, joinMm).Rings.Count == 12 &&
           original.SequenceEqual(File.ReadAllBytes(turingPath)),
           "Separate verified R2018 round trip leaves original bytes untouched");
    var screen = DxfVirtualContourPreview.BuildCopies(doc, new Sheet(220, 110), 1, joinMm);
    var part = DxfDisplayInspection.Find(screen, new PreviewPoint(105.25, 51.5), 12);
    Assert(part is { Cutouts: 11, OtherCutouts: 1 } &&
           part.RoundCutoutGroups.Select(g => g.Count).SequenceEqual([1, 7, 1, 1]),
           "Real R2018: exact nearby radii remain distinct; rectangular opening not counted as round");
    if (Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR") is { Length: > 0 } auditDir)
    {
        Directory.CreateDirectory(auditDir);
        File.WriteAllText(Path.Combine(auditDir, "turing-back.roundtrip.dxf"), export);
        File.WriteAllText(Path.Combine(auditDir, "turing-back.json"), JsonSerializer.Serialize(
            new { topo.NetAreaMm2, topo.Rings, part!.RoundCutoutGroups, part.OtherCutouts }));
    }
    Console.WriteLine("Turing Pi 2 original R2018 PASS: 11 owned cutouts, exact diameter groups, separate R2018 reimport");
}

M5BaseDxfChecks.Run();

// The upstream modern variant already has LINE/ARC edges; this is not our conversion.
if (Environment.GetEnvironmentVariable("AI_CUTPRO_RIBBON_DXF") is { Length: > 0 } ribbonPath)
{
    var original = File.ReadAllBytes(ribbonPath);
    Assert(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original))
               .Equals("c143b6bf136a8f06c6591e1f76a33e2b69d144d3072cc8299089861a3af6fabb",
                   StringComparison.OrdinalIgnoreCase), "Ribbon Synth original bytes");
    var read = DxfFileReader.Read(original);
    Assert(read.AcadVersion == "AC1021" && read.Document.InsUnits == 4 && read.Document.Warnings.Count == 0 &&
           read.Document.ReadAudit is { DiagnosticOnly: false, PreviewEntities: 28, SkippedEntities: 0 } &&
           read.Document.Shapes.Count(s => s is DxfLine) == 6 &&
           read.Document.Shapes.Count(s => s is DxfArc) == 6 &&
           read.Document.Shapes.Count(s => s is DxfCircle) == 16,
           "Ribbon Synth AC1021 millimetres: complete original LINE/ARC/CIRCLE import");
    foreach (var joinMm in new[] { 0.0001, 0.01 })
    {
        var paths = PreviewDxfExporter.ValidateDocument(read.Document, joinMm);
        var topo = PreviewContourTopology.Analyze(paths, joinMm);
        var outer = topo.Rings.Single(r => r.Depth == 0);
        var outerPath = paths[outer.Index];
        var bounds = PreviewContourBounds.Measure(outerPath);
        var length = paths.Sum(path => VirtualToolpath.Sample(path, 0.01, joinMm).LengthMm);
        Assert(topo.IsValid && !topo.CanStartMachine && topo.Rings.Count == 17 &&
               topo.Rings.Count(r => r.Depth == 1 && r.ParentIndex == outer.Index) == 16 &&
               outerPath.Segments.Count(s => s is PreviewLine) == 6 &&
               outerPath.Segments.Count(s => s is PreviewArc { RadiusMm: 6 }) == 6 &&
               bounds is { IsValid: true, MinX: -90, MinY: -55, MaxX: 90, MaxY: 55 } &&
               Math.Abs(topo.NetAreaMm2 - 19231.748720818676) < 1e-8 &&
               Math.Abs(length - 839.7521842190822) < 1e-8,
               "Ribbon Synth: 16 owned holes and analytic outer shape, area and length");
        var export = PreviewDxfExporter.Export(paths, joinMm);
        var roundtrip = PreviewDxfRoundTripVerifier.Verify(paths, export, joinMm);
        var restored = PreviewContourTopology.Analyze(roundtrip, joinMm);
        var newOuter = restored.Rings.Single(r => r.Depth == 0);
        Assert(restored.IsValid && restored.Rings.Count == 17 &&
               restored.Rings.Count(r => r.Depth == 1 && r.ParentIndex == newOuter.Index) == 16 &&
               Math.Abs(restored.NetAreaMm2 - topo.NetAreaMm2) < 1e-8 &&
               original.SequenceEqual(File.ReadAllBytes(ribbonPath)),
               "Ribbon Synth: separate verified R2018 reopens, untouched source and hole owners");
        if (joinMm == 0.0001 && Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR") is { Length: > 0 } auditDir)
        {
            Directory.CreateDirectory(auditDir);
            File.WriteAllText(Path.Combine(auditDir, "ribbon.roundtrip.dxf"), export);
            File.WriteAllText(Path.Combine(auditDir, "ribbon.json"), JsonSerializer.Serialize(
                new { topo.NetAreaMm2, topo.Rings, LengthMm = length }));
        }
    }
    Console.WriteLine("Ribbon Synth original R2007 LINE/ARC PASS: 16 owned holes, separate R2018 reimport at two tolerances");
}

// Original civil electronics bracket with an exterior consisting of LINE and ARC.
if (Environment.GetEnvironmentVariable("AI_CUTPRO_FRAMEDECK_DXF") is { Length: > 0 } casePath)
{
    var original = File.ReadAllBytes(casePath);
    Assert(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original))
               .Equals("8e72f681e41135822d6205796ee2198ca961098832675ad400cbaab7cd255eb9",
                   StringComparison.OrdinalIgnoreCase), "Framedeck original bytes");
    var read = DxfFileReader.Read(original);
    var doc = read.Document;
    Assert(read.AcadVersion == "AC1014" && doc.InsUnits == 4 && doc.Warnings.Count == 0 &&
           doc.ReadAudit is { DiagnosticOnly: false, PreviewEntities: 10, SkippedEntities: 0 } &&
           doc.Shapes.Count(s => s is DxfLine) == 6 &&
           doc.Shapes.Count(s => s is DxfArc) == 2 &&
           doc.Shapes.Count(s => s is DxfCircle) == 2,
           "Framedeck original R14: native millimetres and all model entities");
    const double joinMm = 0.0001;
    var paths = PreviewDxfExporter.ValidateDocument(doc, joinMm);
    var topo = PreviewContourTopology.Analyze(paths, joinMm);
    var bounds = paths.Select(PreviewContourBounds.Measure).ToArray();
    var drawingBounds = new[] { bounds.Min(b => b.MinX), bounds.Min(b => b.MinY),
                                bounds.Max(b => b.MaxX), bounds.Max(b => b.MaxY) };
    var totalLength = paths.Sum(path => PreviewContourMetrics.Measure(path, joinMm).PerimeterMm);
    Assert(topo.IsValid && !topo.CanStartMachine &&
           topo.Rings.Count(r => r.Depth == 0) == 1 && topo.Rings.Count(r => r.Depth == 1) == 2 &&
           topo.Rings.Count == 3 &&
           drawingBounds.Zip(new[] { 102.52233397138504d, 105.50002477007095d, 137d, 130d })
               .All(p => Math.Abs(p.First - p.Second) < 1e-8) &&
           Math.Abs(totalLength - 134.79595220529163) < 1e-8 &&
           Math.Abs(topo.NetAreaMm2 - 367.97696266708755) < 0.0003,
           "Framedeck: exact perimeter and bounds, nested geometry cross-checked against GEOS area");
    var exported = PreviewDxfExporter.Export(paths, joinMm);
    var second = PreviewContourTopology.Analyze(PreviewDxfRoundTripVerifier.Verify(paths, exported, joinMm), joinMm);
    Assert(second.IsValid && !second.CanStartMachine &&
           Math.Abs(second.NetAreaMm2 - topo.NetAreaMm2) < 1e-8 &&
           File.ReadAllBytes(casePath).SequenceEqual(original),
           "Framedeck: verified separate R2018 drawing, unchanged original");
    if (Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR") is { Length: > 0 } auditDir)
    {
        Directory.CreateDirectory(auditDir);
        File.WriteAllText(Path.Combine(auditDir, "framedeck-case-j2.roundtrip.dxf"), exported);
        File.WriteAllText(Path.Combine(auditDir, "framedeck-case-j2.json"), JsonSerializer.Serialize(
            new { topo.NetAreaMm2, topo.Rings, DrawingBounds = drawingBounds, TotalLength = totalLength }));
    }
    var copies = DxfVirtualContourPreview.BuildCopies(doc, new Sheet(85, 67), 4, joinMm);
    Assert(copies.IsReadyForDisplay && copies.CopyLayout?.Copies.Count == 4 &&
           copies.Frames.GroupBy(f => f.CopyNumber).All(group =>
           {
               var outer = group.Single(f => f.Depth == 0);
               return group.Count() == 3 && group.Where(f => f.Depth == 1).All(f => f.ParentIndex == outer.RingIndex);
           }) && Math.Abs(copies.NetAreaMm2 - 4 * topo.NetAreaMm2) < 1e-8 &&
           !DxfVirtualContourPreview.BuildCopies(doc, new Sheet(85, 67), 5, joinMm).IsReadyForDisplay &&
           File.ReadAllBytes(casePath).SequenceEqual(original),
           "Framedeck original: four isolated copies with two owned holes each, fifth refused, unchanged source");
    if (Environment.GetEnvironmentVariable("AI_CUTPRO_LATTEPANDA_DXF") is { Length: > 0 } batchStandPath)
    {
        var standBytes = File.ReadAllBytes(batchStandPath);
        var standDoc = DxfFileReader.Read(standBytes).Document;
        var batch = DxfVirtualContourPreview.BuildBatch(
            [new("Framedeck R14", doc), new("LattePanda R2013", standDoc)], new Sheet(600, 480), joinMm);
        Assert(batch.IsReadyForDisplay && batch.Frames.Count == 14 &&
               batch.Frames.Count(f => f.SourceNumber == 1) == 3 &&
               batch.Frames.Count(f => f.SourceNumber == 2 && f.Depth == 2) == 9 &&
               batch.CopyLayout?.Copies[1].MinY > batch.CopyLayout?.Copies[0].MaxY &&
               original.SequenceEqual(File.ReadAllBytes(casePath)) && standBytes.SequenceEqual(File.ReadAllBytes(batchStandPath)),
               "Mixed licensed originals preserve distinct hierarchy and unequal row heights without editing files");
        var tooShort = DxfVirtualContourPreview.BuildBatch(
            [new("Framedeck R14", doc), new("LattePanda R2013", standDoc)], new Sheet(600, 440), joinMm);
        Assert(!tooShort.IsReadyForDisplay && tooShort.CopyLayout is null && tooShort.Frames.Count == 0,
            "The complete mixed batch cannot fit a sheet shorter than stand plus margins");
        if (Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR") is { Length: > 0 } batchAudit)
        {
            Directory.CreateDirectory(batchAudit);
            File.WriteAllText(Path.Combine(batchAudit, "external-screen-layout.json"),
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    batch.NetAreaMm2, batch.SheetMetrics, batch.CopyLayout, batch.Frames
                }));
        }
        Console.WriteLine("External DXF display batch PASS: R14 and R2013 originals, 14 rings, separate sources");
    }
    Console.WriteLine("Framedeck display copies PASS: mixed LINE/ARC outer rings and two CIRCLE holes per copy");
    Console.WriteLine("Framedeck original R14 PASS: 6 LINE, 2 ARC, 2 CIRCLE; 1 outer ring and 2 holes");
}
// Distinct originals whose envelopes need a free column rather than another shelf row.
if (Environment.GetEnvironmentVariable("AI_CUTPRO_LATTEPANDA_DXF") is { Length: > 0 } freeStand &&
    Environment.GetEnvironmentVariable("AI_CUTPRO_TURING_DXF") is { Length: > 0 } freeTuring &&
    Environment.GetEnvironmentVariable("AI_CUTPRO_RIBBON_DXF") is { Length: > 0 } freeRibbon)
{
    var locations = new[] { freeStand, freeTuring, freeRibbon };
    var bytes = locations.Select(File.ReadAllBytes).ToArray();
    var names = new[] { "LattePanda R2013", "Turing Pi 2 R2018", "Ribbon Synth R2007" };
    var data = bytes.Select((b, i) => new DxfDisplayInput(names[i], DxfFileReader.Read(b).Document)).ToArray();
    const double joinMm = 0.0001;
    var bounds = new Sheet(790, 450);
    var arranged = DxfVirtualContourPreview.BuildBatch(data, bounds, joinMm);
    var refused = DxfVirtualContourPreview.BuildBatch(data, new Sheet(760, 450), joinMm);
    var metrics = new[] { 238021.54772211303, 15281.12922266427, 19231.748720818676 };
    Assert(arranged.IsReadyForDisplay && !arranged.CanStartMachine &&
           arranged.CopyLayout is { FreeRectanglesFallback: true, HeightReordered: false } layout &&
           layout.SourceNames!.SequenceEqual(names) &&
           layout.Copies.Select(c => (c.Number, c.SourceNumber, c.QuarterTurn)).SequenceEqual(
               [(1, 1, false), (2, 2, false), (3, 3, false)]) &&
           arranged.Frames.GroupBy(f => f.SourceNumber).Select(g => g.Count()).SequenceEqual([11, 12, 17]) &&
           Math.Abs(arranged.NetAreaMm2 - metrics.Sum()) < 1e-7 &&
           !refused.IsReadyForDisplay && refused.CopyLayout is null && refused.Frames.Count == 0 &&
           locations.Select((p, i) => bytes[i].SequenceEqual(File.ReadAllBytes(p))).All(ok => ok),
           "Three authentic drawings fit through free rectangles, no rotations; narrow sheet yields no partial result");
    if (Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR") is { Length: > 0 } batchAudit)
    {
        Directory.CreateDirectory(batchAudit);
        File.WriteAllText(Path.Combine(batchAudit, "external-free-rectangle-layout.json"),
            JsonSerializer.Serialize(new { arranged.NetAreaMm2, arranged.SheetMetrics, arranged.CopyLayout, arranged.Frames }));
    }
    var successfulOption = DxfScreenLayoutReport.DescribeSheetOption("Текущий", bounds, arranged);
    var rejectedOption = DxfScreenLayoutReport.DescribeSheetOption("Другой", new Sheet(760, 450), refused);
    var tallerSheet = new Sheet(790, 460);
    var taller = DxfVirtualContourPreview.BuildBatch(data, tallerSheet, joinMm);
    var tallerOption = DxfScreenLayoutReport.DescribeSheetOption("Другой", tallerSheet, taller);
    Assert(taller.IsReadyForDisplay && taller.Frames.Count == 40 &&
           tallerOption.StartsWith("Другой лист 790 × 460 мм. Размещений: 3;") &&
           successfulOption.Contains("Текущий лист 790 × 450 мм. Размещений: 3;") &&
           successfulOption.Contains("доля листа: 76.66 %; экранные поля и зазоры: 5 мм.") &&
           rejectedOption.StartsWith("Другой лист 760 × 450 мм. Раскладка отклонена.") &&
           !rejectedOption.Contains("Размещений:"),
           "Screen sheet comparison reports geometric metrics only for a complete placement");
    Console.WriteLine("External DXF free rectangles PASS: three original CAD revisions, 40 rings, narrow sheet refused");
}

// Real negative corpus: don't treat the outer ring as a complete part if six
// near-coplanar circles were omitted by the exact OCS import contract.
if (Environment.GetEnvironmentVariable("AI_CUTPRO_PLATEZ_DXF") is { Length: > 0 } platezPath)
{
    const string expectedHash = "043ab23742c452577ea62254e3f8d1457716ad4171b7d7e154752022a147a8fe";
    var source = File.ReadAllBytes(platezPath);
    Assert(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(source))
        .Equals(expectedHash, StringComparison.OrdinalIgnoreCase), "plate-z original bytes");
    var read = DxfFileReader.Read(source);
    var doc = read.Document;
    Assert(read.AcadVersion == "AC1014" && doc.InsUnits == 4 &&
           doc.ReadAudit is { PreviewEntities: 1, SkippedEntities: 6, DiagnosticOnly: true } &&
           doc.Shapes.Single() is DxfBulgedPolyline &&
           doc.Warnings.Count(w => w == "Entity CIRCLE with elevation/extrusion is unsupported") == 6,
           "plate-z R14: outer ring is diagnostic-only; exactly six circle omissions");
    const double joinMm = 0.0001;
    var assembly = MixedContourAssembler.Assemble(doc.Shapes, joinMm);
    var topology = PreviewContourTopology.Analyze(assembly.ClosedPaths, joinMm);
    Assert(assembly.Complete && topology.IsValid && topology.Rings.Single().Depth == 0 &&
           Math.Abs(topology.NetAreaMm2 - 1371.4463518613613) < 1e-8 &&
           !GeometryPreflight.Inspect(doc, new Sheet(500, 500)).CanGenerateMachineCommands,
           "plate-z: diagnostic area describes exterior only; no commands");
    bool rejected = false;
    try { _ = PreviewDxfExporter.ValidateDocument(doc, joinMm); }
    catch (FormatException error) when (error.Message.Contains("Неполный DXF", StringComparison.Ordinal))
    { rejected = true; }
    Assert(rejected && source.AsSpan().SequenceEqual(File.ReadAllBytes(platezPath)),
           "plate-z: strict verified export refuses the partial drawing and leaves original intact");
    Console.WriteLine("plate-z diagnostic DXF PASS: 1 exterior, 6 spatial omissions, verified export refused");
}


// Independent R2000 exporter produced equal designs in feet, cm and metres.
const double unitsJoin = 0.0001;
foreach (var (suffix, unit, factor) in new[]
{
    ("ft", 2, 304.8), ("cm", 5, 10.0), ("m", 6, 1000.0)
})
{
    var name = $"r2000-profile-{suffix}.dxf";
    var rawBytes = File.ReadAllBytes(Path.Combine("tests", "fixtures", "units", name));
    var read = DxfFileReader.Read(rawBytes);
    var imported = read.Document;
    Assert(read.AcadVersion == "AC1015" && imported.InsUnits == unit &&
           imported.ReadAudit is { DiagnosticOnly: false } && imported.Shapes.Count == 2 &&
           imported.Warnings.Count == 2 && GeometryPreflight.Inspect(imported, new Sheet(1000, 1000))
               .Status == GeometryPreflightStatus.Rejected,
           $"{name}: raw metadata is retained and cannot be treated as millimetres");
    bool refusedUnconfirmedPreview = false;
    try { _ = PreviewDxfExporter.ValidateDocument(imported, unitsJoin); }
    catch (FormatException) { refusedUnconfirmedPreview = true; }
    Assert(refusedUnconfirmedPreview, $"{name}: verified contours require explicit conversion");
    var conversion = DxfUnitConverter.ToMillimetres(imported, unit);
    var doc = conversion.Document;
    Assert(conversion.MillimetresPerUnit == factor && conversion.SourceUnitCode == unit &&
           doc.InsUnits == 4 && doc.Warnings.Count == 1 && doc.Warnings[0].Contains("preview-only") &&
           doc.Shapes.OfType<DxfBulgedPolyline>().Single().Bulges.SequenceEqual(
               imported.Shapes.OfType<DxfBulgedPolyline>().Single().Bulges),
           $"{name}: explicit conversion retains dimensionless bulge and remaining warnings");
    var contours = PreviewDxfExporter.ValidateDocument(doc, unitsJoin);
    var topology = PreviewContourTopology.Analyze(contours, unitsJoin);
    var outer = contours[Array.FindIndex(topology.Rings.ToArray(), ring => ring.Depth == 0)];
    var bounds = PreviewContourBounds.Measure(outer);
    var circle = doc.Shapes.OfType<DxfCircle>().Single();
    var expectedMinY = 40 - 50 * (Math.Sqrt(2) - 1);
    var expectedNet = 5000 + 2500 * (Math.PI / 2 - 1) - 100 * Math.PI;
    Assert(topology.IsValid && !topology.CanStartMachine && topology.Rings.Count == 2 &&
           topology.Rings.Count(ring => ring.Depth == 1) == 1 &&
           bounds.IsValid && Math.Abs(bounds.MinX - 20) < 1e-8 &&
           Math.Abs(bounds.MinY - expectedMinY) < 1e-8 && Math.Abs(bounds.MaxX - 120) < 1e-8 &&
           Math.Abs(bounds.MaxY - 90) < 1e-8 &&
           Math.Abs(circle.Center.X - 50) < 1e-8 && Math.Abs(circle.Center.Y - 65) < 1e-8 &&
           Math.Abs(circle.Radius - 10) < 1e-8 && Math.Abs(topology.NetAreaMm2 - expectedNet) < 1e-8,
           $"{name}: exact normalized bound, areas, inner circle and topology match the same part");
    var auditDir = Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR");
    if (!string.IsNullOrWhiteSpace(auditDir))
    {
        Directory.CreateDirectory(auditDir);
        File.WriteAllText(Path.Combine(auditDir, name + ".units.json"), JsonSerializer.Serialize(
            new { conversion.SourceUnitCode, conversion.MillimetresPerUnit, topology.NetAreaMm2,
                  Bounds = new[] { bounds.MinX, bounds.MinY, bounds.MaxX, bounds.MaxY },
                  Circle = new[] { circle.Center.X, circle.Center.Y, circle.Radius } }));
    }
    bool RefusesScale(DxfImportResult d, int confirmation)
    {
        try { _ = DxfUnitConverter.ToMillimetres(d, confirmation); return false; }
        catch (FormatException) { return true; }
    }
    var asciiFixture = System.Text.Encoding.ASCII.GetString(rawBytes);
    var unitDeclaration = new System.Text.RegularExpressions.Regex(
        @"(?m)^ *9\r?\n\$INSUNITS\r?\n *70\r?\n *[0-9]+\r?\n");
    Assert(unitDeclaration.Matches(asciiFixture).Count == 1, $"{name}: external exporter wrote a unique units group");
    DxfImportResult ReparseUnits(string declaration) => DxfFileReader.Read(
        System.Text.Encoding.ASCII.GetBytes(unitDeclaration.Replace(asciiFixture, declaration))).Document;
    var absent = ReparseUnits("");
    var unitless = ReparseUnits("9\n$INSUNITS\n70\n0\n");
    var unknown = ReparseUnits("9\n$INSUNITS\n70\n99\n");
    Assert(absent.InsUnits is null && unitless.InsUnits == 0 && unknown.InsUnits == 99 &&
           RefusesScale(imported, 4) && RefusesScale(absent, unit) &&
           RefusesScale(unitless, 0) && RefusesScale(unknown, 99),
           $"{name}: absent, unitless, unknown and mismatching indications never guess a scale");
}
Console.WriteLine("DXF explicit units PASS: feet, centimetres, metres, and unconfirmed unit refusal");

// Licensed external DXF files from the CADCraft Corpus (not production blueprints).
foreach(var name in new[]{"cadcraft-sample-bracket.dxf","cadcraft-sample-floorplan.dxf"})
{
    var fixturePath=Path.Combine("tests","fixtures",name);
    var bytes=File.ReadAllBytes(fixturePath);
    var importedRealFile=DxfFileReader.Read(bytes);
    Assert(importedRealFile.AcadVersion=="AC1032" &&
           importedRealFile.Document.InsUnits==1,
           $"External R2018 DXF fixture {name} preserves inch units");
    Assert(importedRealFile.Document.Shapes.Count>0 &&
           importedRealFile.Document.Warnings.Count>0,
           $"External DXF {name} exposes supported entities and warnings");
    var fixtureGate=GeometryPreflight.Inspect(importedRealFile.Document,
        new Sheet(1000,1000));
    Assert(fixtureGate.Status==GeometryPreflightStatus.Rejected &&
           !fixtureGate.CanGenerateMachineCommands,
           $"External DXF {name} refuses unconfirmed millimetre CAM geometry");
}
// Expanded external-fixture regression: conversion must NEVER launder an
// unsupported-entity warning into a manufacturing-ready DXF. The two source
// files are independently authored CADCraft samples, not production drawings.
foreach(var filename in new[]{"cadcraft-sample-bracket.dxf",
                              "cadcraft-sample-floorplan.dxf"})
{
    var bytes=File.ReadAllBytes(Path.Combine("tests","fixtures",filename));
    var original=DxfFileReader.Read(bytes);
    Assert(original.Document.InsUnits==1 && original.Document.Warnings.Count>1,
        "External DXF includes imperial units and separate unsupported-entity warnings");
    var scaled=DxfUnitConverter.ToMillimetres(original.Document,1);
    var expectedWarnings=original.Document.Warnings.Where(w =>
        w!="DXF $INSUNITS=1. Only millimetres (4) may be used in cutting jobs without conversion.")
        .ToArray();
    Assert(scaled.Document.InsUnits==4 &&
           scaled.Document.Warnings.SequenceEqual(expectedWarnings) &&
           scaled.Document.Warnings.Count>0,
        "Real-file unit scaling preserves all unsupported-entity warnings verbatim");
    var denied=GeometryPreflight.Inspect(scaled.Document,new Sheet(100_000,100_000));
    Assert(denied.Status==GeometryPreflightStatus.Rejected &&
           !denied.CanGenerateMachineCommands,
        "Real-file warning cannot be bypassed by explicit inch-to-mm conversion");
    bool exporterDenied=false;
    try { PreviewDxfExporter.ValidateDocument(scaled.Document); }
    catch(FormatException) { exporterDenied=true; }
    Assert(exporterDenied,"Real-file geometry-only export refuses partially imported drawings");
    // Check the reader detects corruption in the authentic byte sequence,
    // not just in miniature synthetic DXF fragments.
    var corrupted=(byte[])bytes.Clone();
    corrupted[20]=0; // binary NUL injection in original ASCII DXF data
    bool corruptionDenied=false;
    try { DxfFileReader.Read(corrupted); }
    catch(FormatException) {corruptionDenied=true;}
    Assert(corruptionDenied,"Real DXF with binary corruption is rejected");
}
// A warning that merely begins like a units warning must not be deleted.
var forgedWarning=new DxfImportResult([
    new DxfCircle("CUT",new Point2(50,50),10)],
    ["DXF $INSUNITS=1. Only millimetres (4) may be used in cutting jobs without conversion.",
     "DXF $INSUNITS=1. Unexpected additional validation problem."],1);
var forgedResult=DxfUnitConverter.ToMillimetres(forgedWarning,1);
Assert(forgedResult.Document.Warnings.Count==1 &&
       forgedResult.Document.Warnings[0].Contains("Unexpected additional validation problem"),
    "Unit conversion removes only the exact known units notice, not warning prefixes");

// Explicit scale conversion never guesses missing/contradictory DXF units.
var imperialDocument=new DxfImportResult([
    new DxfLine("CUT",new Point2(1,2),new Point2(3,4)),
    new DxfCircle("CUT",new Point2(2,2),0.5)
],["DXF $INSUNITS=1. Only millimetres (4) may be used in cutting jobs without conversion."],1);
var convertedInch=DxfUnitConverter.ToMillimetres(imperialDocument,1);
Assert(convertedInch.Document.InsUnits==4 &&
       convertedInch.Document.Warnings.Count==0 &&
       Math.Abs(((DxfLine)convertedInch.Document.Shapes[0]).Start.X-25.4)<1e-10 &&
       Math.Abs(((DxfCircle)convertedInch.Document.Shapes[1]).Radius-12.7)<1e-10 &&
       !convertedInch.CanStartMachine,
       "Explicit inch-to-mm scaling preserves analytic LINE and CIRCLE dimensions");
bool mismatchThrows=false;
try { DxfUnitConverter.ToMillimetres(imperialDocument,4); }
catch (FormatException) { mismatchThrows=true; }
Assert(mismatchThrows,"Incorrect source-unit confirmation is rejected");
bool unspecifiedThrows=false;
try { DxfUnitConverter.ToMillimetres(
    new DxfImportResult(imperialDocument.Shapes,[],0),0); }
catch (FormatException) { unspecifiedThrows=true; }
Assert(unspecifiedThrows,"Unspecified DXF source units cannot be scaled by guessing");
var retainedWarnings=DxfUnitConverter.ToMillimetres(
    imperialDocument with { Warnings=[
        "DXF $INSUNITS=1. Only millimetres (4) may be used in cutting jobs without conversion.",
        "Unsupported entity HATCH skipped"]},1);
Assert(retainedWarnings.Document.Warnings.Count==1 &&
       retainedWarnings.Document.Warnings[0].Contains("HATCH"),
       "Unit conversion never discards unsupported entity warnings");
// Configurable tolerances must affect endpoint joining without accepting crossings.
var toleranceArc=new DxfArc("CUT",new Point2(0,0),10,0,180);
var almostChord=new DxfLine("CUT",new Point2(-10,0),new Point2(10.004,0));
var strictJoin=MixedContourAssembler.Assemble([toleranceArc,almostChord],0.001);
var looseJoin=MixedContourAssembler.Assemble([toleranceArc,almostChord],0.01);
Assert(!strictJoin.Complete && looseJoin.Complete,
       "User-selected DXF tolerance controls endpoint assembly without editing the file");
var looseCrossing=MixedContourAssembler.Assemble([
    ..BoxLines(0,0,20,20), ..BoxLines(10,-5,30,10)],0.5);
Assert(!looseCrossing.Complete,
       "Maximum permitted topology tolerance cannot allow intersecting boundaries");
bool invalidToleranceRejected=false;
try { MixedContourAssembler.Assemble([toleranceArc,almostChord],double.NaN); }
catch (ArgumentOutOfRangeException) { invalidToleranceRejected=true; }
Assert(invalidToleranceRejected,"Nonfinite DXF tolerance fails closed");

// Analytic dimensional bounds: arc apexes cannot be missed by endpoint-only boxes.
var semicircleBounds=PreviewContourBounds.Measure(safeSemicircle);
Assert(semicircleBounds.IsValid &&
       Math.Abs(semicircleBounds.MinX+10)<1e-8 &&
       Math.Abs(semicircleBounds.MaxX-10)<1e-8 &&
       Math.Abs(semicircleBounds.MinY)<1e-8 &&
       Math.Abs(semicircleBounds.MaxY-10)<1e-8,
       "Analytic semicircle bounds include the arc apex");
var circularBounds=PreviewContourBounds.Measure(circleRings.ClosedPaths[0]);
Assert(circularBounds.IsValid &&
       Math.Abs(circularBounds.WidthMm-40)<1e-7 &&
       Math.Abs(circularBounds.HeightMm-40)<1e-7 &&
       !circularBounds.CanStartMachine,
       "Four exact quarter arcs recover full circular dimensions");
var majorArcBounds=PreviewContourBounds.Measure(new PreviewPath([
    new PreviewArc(new PreviewPoint(100,100),20,330,300)],false));
Assert(majorArcBounds.IsValid &&
       Math.Abs(majorArcBounds.MinX-80)<1e-7 &&
       Math.Abs(majorArcBounds.MaxX-120)<1e-7 &&
       Math.Abs(majorArcBounds.MinY-80)<1e-7,
       "Major sweep includes all appropriate cardinal extrema");
Assert(!PreviewContourBounds.Measure(new PreviewPath([
    new PreviewArc(new PreviewPoint(0,0),double.NaN,0,90)],false)).IsValid,
    "Invalid circle data cannot yield misleading CAD dimensions");

// Geometry-preserving CAD inspection transformations, without CAM permission.
var translatedSemicircle=PreviewContourTransform.Move(safeSemicircle,100,200);
var translatedMetrics=PreviewContourMetrics.Measure(translatedSemicircle);
var translatedBounds=PreviewContourBounds.Measure(translatedSemicircle);
Assert(translatedMetrics.IsValid &&
       Math.Abs(translatedMetrics.AreaMm2-halfMetrics.AreaMm2)<1e-7 &&
       Math.Abs(translatedMetrics.PerimeterMm-halfMetrics.PerimeterMm)<1e-7 &&
       Math.Abs(translatedBounds.MinX-90)<1e-7 &&
       Math.Abs(translatedBounds.MaxY-210)<1e-7,
       "Translation preserves exact analytic area and arc perimeter");
var rotatedSemicircle=PreviewContourTransform.Rotate(safeSemicircle,new PreviewPoint(0,0),90);
var rotatedMetrics=PreviewContourMetrics.Measure(rotatedSemicircle);
var rotatedBounds=PreviewContourBounds.Measure(rotatedSemicircle);
Assert(rotatedMetrics.IsValid &&
       Math.Abs(rotatedMetrics.AreaMm2-halfMetrics.AreaMm2)<1e-7 &&
       Math.Abs(rotatedBounds.MinX+10)<1e-7 &&
       Math.Abs(rotatedBounds.MaxY-10)<1e-7,
       "Quarter-turn retains analytic semicircular geometry");
Assert(rotatedSemicircle.Segments.OfType<PreviewArc>().Count()==1 &&
       !rotatedMetrics.CanStartMachine,
       "CAD transform retains ARC segment without authorizing equipment control");
bool invalidTransform=false;
try { PreviewContourTransform.Move(safeSemicircle,double.PositiveInfinity,0); }
catch (FormatException) { invalidTransform=true; }
Assert(invalidTransform,"Nonfinite CAD transform rejected");

// Text-defined 2D sketch and parametric 3D extrusion share exact dimensions.
var textPlate=TextPlateSketch.Parse("PLATE 200 100 5; HOLE 50 50 10; HOLE 150 50 10");
double plateArea=20000-2*Math.PI*100;
Assert(textPlate.Drawing2D.Shapes.Count==6 &&
       Math.Abs(textPlate.NetAreaMm2-plateArea)<1e-7 &&
       Math.Abs(textPlate.VolumeMm3-plateArea*5)<1e-7 &&
       !textPlate.CanStartMachine && !textPlate.IsManufacturingValidated,
       "2D rectangle and holes match parametric 3D extrusion volume");
var plateAssembly=MixedContourAssembler.Assemble(textPlate.Drawing2D.Shapes);
Assert(plateAssembly.Complete && plateAssembly.ClosedPaths.Count==3,
       "Text plate uses the same analytical DXF contour assembly as file import");
var plateTopology=PreviewContourTopology.Analyze(plateAssembly.ClosedPaths);
Assert(plateTopology.IsValid &&
       Math.Abs(plateTopology.NetAreaMm2-textPlate.NetAreaMm2)<1e-6,
       "Independent analytical ring topology agrees with text plate area");
Assert(GeometryPreflight.Inspect(textPlate.Drawing2D,new Sheet(200,100)).Status ==
       GeometryPreflightStatus.ReadyForCamReview,
       "Text plate's simple verified 2D subset passes geometry-only preflight");
static bool RejectPlate(string value)
{
    try { TextPlateSketch.Parse(value);return false; }
    catch(FormatException) {return true;}
}
Assert(RejectPlate("PLATE 200 100 5; HOLE 10 10 10"),
       "Hole tangent to plate edge rejected");
Assert(RejectPlate("PLATE 200 100 5; HOLE 50 50 10; HOLE 70 50 10"),
       "Two externally tangent holes rejected");
Assert(RejectPlate("PLATE NaN 100 5") &&
       RejectPlate("PLATE 200 100 5; HOLE 50 50 -2") &&
       RejectPlate("PLATE 200 100 5; UNSUPPORTED 20 30 2"),
       "Malformed, nonfinite, negative and unsupported text geometry rejected");

// Restricted editable geometry DXF round trip: transformed LINE/ARC remains analytic.
var movedRoundTripSource=PreviewContourTransform.Move(safeSemicircle,60,75);
var movedText=PreviewDxfExporter.Export([movedRoundTripSource]);
var movedDocument=DxfReader.Parse(movedText);
Assert(movedDocument.InsUnits==4 && movedDocument.Warnings.Count==0 &&
       movedDocument.Shapes.Count==2,
       "DXF exporter emits supported millimetre LINE/ARC entities");
var movedReimport=MixedContourAssembler.Assemble(movedDocument.Shapes);
Assert(movedReimport.Complete && movedReimport.ClosedPaths.Count==1,
       "Exported semicircular ring reopens as a closed analytic contour");
var movedReimportArea=PreviewContourMetrics.Measure(movedReimport.ClosedPaths[0]);
Assert(movedReimportArea.IsValid &&
       Math.Abs(movedReimportArea.AreaMm2-halfMetrics.AreaMm2)<1e-6,
       "DXF round trip preserves exact semicircular area");
var clockwiseExport=PreviewDxfExporter.Export([reversedSemidisc]);
var clockwiseParsed=MixedContourAssembler.Assemble(DxfReader.Parse(clockwiseExport).Shapes);
Assert(clockwiseParsed.Complete &&
       Math.Abs(PreviewContourMetrics.Measure(clockwiseParsed.ClosedPaths[0]).AreaMm2-
                halfMetrics.AreaMm2)<1e-6,
       "Clockwise arcs round-trip through DXF's counterclockwise ARC encoding");
var holesExport=PreviewDxfExporter.Export(circleRings.ClosedPaths);
var holesReimport=MixedContourAssembler.Assemble(DxfReader.Parse(holesExport).Shapes);
Assert(holesReimport.Complete &&
       Math.Abs(PreviewContourTopology.Analyze(holesReimport.ClosedPaths).NetAreaMm2-
                circleNesting.NetAreaMm2)<1e-6,
       "Nested circular rings survive DXF serialization without flattened arcs");
bool rejectedBadExport=false;
try { PreviewDxfExporter.Export([
    new PreviewPath([new PreviewLine(new(0,0),new(5,0))],false)
]); }
catch(FormatException) { rejectedBadExport=true; }
Assert(rejectedBadExport,"Open geometries cannot be exported as verified closed CAD");
bool rejectedIntersectingExport=false;
try { PreviewDxfExporter.Export(topologyCrossing.Rings.Count==0
    ? [new PreviewPath([
        new PreviewLine(new(0,0),new(10,10)),
        new PreviewLine(new(10,10),new(0,10)),
        new PreviewLine(new(0,10),new(10,0)),
        new PreviewLine(new(10,0),new(0,0))],true)]
    : []); }
catch(FormatException) { rejectedIntersectingExport=true; }
Assert(rejectedIntersectingExport, "Self-intersecting DXF geometry is refused");

// Straight closed LWPOLYLINE is exported through exact line geometry.
var polyForExport=new DxfPolyline("CUT",
    [new Point2(0,0),new Point2(80,0),
     new Point2(80,40),new Point2(0,40)],true);
var assembledPoly=MixedContourAssembler.Assemble([polyForExport]);
Assert(assembledPoly.Complete && assembledPoly.ClosedPaths.Count==1,
       "Closed straight LWPOLYLINE joins as a verified preview ring");
var exportedPoly=PreviewDxfExporter.Export(assembledPoly.ClosedPaths);
var reassembledPoly=MixedContourAssembler.Assemble(DxfReader.Parse(exportedPoly).Shapes);
Assert(reassembledPoly.Complete && reassembledPoly.ClosedPaths.Count==1 &&
       Math.Abs(PreviewContourMetrics.Measure(reassembledPoly.ClosedPaths[0]).AreaMm2-3200)<1e-7,
       "LWPOLYLINE exports as a valid closed LINE ring with preserved area");
Assert(!MixedContourAssembler.Assemble([polyForExport with { Closed=false }]).Complete,
       "Open LWPOLYLINE is rejected for editable contour export");
Assert(!MixedContourAssembler.Assemble([new DxfPolyline("CUT",
    [new Point2(0,0),new Point2(80,0),new Point2(80,0),new Point2(0,40)],true)]).Complete,
       "Zero-length edges in LWPOLYLINE are rejected");

// Bulge preview notices permit geometry-only export, never a CAM approval.
var safeBulgeDocument = new DxfImportResult([bulgedHalf,chord],
    ["Bulged LWPOLYLINE is preview-only: CAD/CAM geometry is not yet certified."],4);
var safeBulgePaths=PreviewDxfExporter.ValidateDocument(safeBulgeDocument);
Assert(safeBulgePaths.Count==1 &&
       Math.Abs(PreviewContourMetrics.Measure(safeBulgePaths[0]).AreaMm2-50*Math.PI)<1e-6,
       "Known bulge preview notice does not prevent verified geometry-only export");
var safeBulgeReimport=MixedContourAssembler.Assemble(
    DxfReader.Parse(PreviewDxfExporter.Export(safeBulgePaths)).Shapes);
Assert(safeBulgeReimport.Complete &&
       Math.Abs(PreviewContourMetrics.Measure(safeBulgeReimport.ClosedPaths[0]).AreaMm2-
                50*Math.PI)<1e-6,
       "Bulge converts to true ARC with preserved analytic area on reimport");
bool unsupportedWarningBlocked=false;
try { PreviewDxfExporter.ValidateDocument(safeBulgeDocument with
    { Warnings=["Unsupported entity SPLINE skipped"] }); }
catch(FormatException) { unsupportedWarningBlocked=true; }
Assert(unsupportedWarningBlocked,
       "Unknown or skipped DXF entities block edited drawing export");
bool unknownUnitBlocked=false;
try { PreviewDxfExporter.ValidateDocument(safeBulgeDocument with { InsUnits=0 }); }
catch(FormatException) { unknownUnitBlocked=true; }
Assert(unknownUnitBlocked,
       "Unconfirmed units block edited drawing export even with valid contour");

// B2 CAD drafting: relocate a single LINE vertex, not the entire shape.
var editSquare=new PreviewPath([
    new PreviewLine(new(0,0),new(10,0)),
    new PreviewLine(new(10,0),new(10,10)),
    new PreviewLine(new(10,10),new(0,10)),
    new PreviewLine(new(0,10),new(0,0))
],true);
var movedVertex=PreviewVertexEditor.MoveVertex(
    [editSquare],0,1,new PreviewPoint(12,0));
Assert(movedVertex.IsValidForPreview && !movedVertex.CanStartMachine &&
       Math.Abs(movedVertex.NetAreaMm2-110)<1e-8,
       "Moving one polygon vertex changes area without changing other vertices");
var firstEditedLine=(PreviewLine)movedVertex.Rings[0].Segments[0];
var secondEditedLine=(PreviewLine)movedVertex.Rings[0].Segments[1];
Assert(firstEditedLine.End==new PreviewPoint(12,0) &&
       secondEditedLine.Start==new PreviewPoint(12,0) &&
       firstEditedLine.Start==new PreviewPoint(0,0),
       "Both adjacent edges share the edited vertex exactly");
var savedVertexText=PreviewDxfExporter.Export(movedVertex.Rings);
var reopenedVertex=MixedContourAssembler.Assemble(DxfReader.Parse(savedVertexText).Shapes);
Assert(reopenedVertex.Complete &&
       Math.Abs(PreviewContourMetrics.Measure(reopenedVertex.ClosedPaths[0]).AreaMm2-110)<1e-7,
       "Single-vertex edit survives DXF export and reimport");
static bool RejectVertexEdit(IReadOnlyList<PreviewPath> paths,
    int ring, int vertex,PreviewPoint target)
{
    try { PreviewVertexEditor.MoveVertex(paths,ring,vertex,target);return false; }
    catch(FormatException) {return true; }
}
Assert(RejectVertexEdit([editSquare],0,1,new PreviewPoint(0,0)),
       "Vertex edit creating a zero-length edge is rejected");
Assert(RejectVertexEdit([editSquare],0,1,new PreviewPoint(-5,5)),
       "Vertex edit producing a self-intersection is rejected");
Assert(RejectVertexEdit([editSquare],0,1,new PreviewPoint(double.NaN,0)),
       "Nonfinite target rejected");
Assert(RejectVertexEdit([editSquare],3,0,new PreviewPoint(2,2)) &&
       RejectVertexEdit([editSquare],0,99,new PreviewPoint(2,2)),
       "Invalid ring/vertex indices are rejected");
var roundArcRing=new PreviewPath([
    new PreviewArc(new(0,0),10,0,180),
    new PreviewLine(new(-10,0),new(10,0))],true);
// Adding a vertex along a straight edge preserves geometry and round-trip DXF.
var insertedVertex=PreviewVertexEditor.InsertVertex(
    [editSquare],0,0,new PreviewPoint(5,0));
Assert(insertedVertex.Rings[0].Segments.Count==5 &&
       Math.Abs(insertedVertex.NetAreaMm2-100)<1e-8 &&
       !insertedVertex.CanStartMachine,
       "Vertex insertion subdivides a straight edge without changing area");
var insertedDxf=PreviewDxfExporter.Export(insertedVertex.Rings);
var insertedRoundTrip=MixedContourAssembler.Assemble(DxfReader.Parse(insertedDxf).Shapes);
Assert(insertedRoundTrip.Complete &&
       Math.Abs(PreviewContourTopology.Analyze(insertedRoundTrip.ClosedPaths).NetAreaMm2-100)<1e-7,
       "Inserted vertex survives DXF round-trip");
static bool RejectVertexInsertion(IReadOnlyList<PreviewPath> rings, int ring,
    int segment, PreviewPoint point)
{
    try { PreviewVertexEditor.InsertVertex(rings,ring,segment,point);return false; }
    catch(FormatException) { return true; }
}
Assert(RejectVertexInsertion([editSquare],0,0,new PreviewPoint(5,2)) &&
       RejectVertexInsertion([editSquare],0,0,new PreviewPoint(0,0)) &&
       RejectVertexInsertion([editSquare],0,0,new PreviewPoint(15,0)) &&
       RejectVertexInsertion([editSquare],0,99,new PreviewPoint(5,0)) &&
       RejectVertexInsertion([roundArcRing],0,0,new PreviewPoint(5,0)),
       "Vertex insertion rejects off-edge, endpoint, outside, invalid and arc edits");
Assert(RejectVertexEdit([roundArcRing],0,1,new PreviewPoint(1,1)),
       "Analytical ARC is never silently distorted by LINE-only vertex editor");
var outerRing=new PreviewPath([
    new PreviewLine(new(0,0),new(20,0)),
    new PreviewLine(new(20,0),new(20,20)),
    new PreviewLine(new(20,20),new(0,20)),
    new PreviewLine(new(0,20),new(0,0))],true);
var innerRing=new PreviewPath([
    new PreviewLine(new(5,5),new(15,5)),
    new PreviewLine(new(15,5),new(15,15)),
    new PreviewLine(new(15,15),new(5,15)),
    new PreviewLine(new(5,15),new(5,5))],true);
Assert(RejectVertexEdit([outerRing,innerRing],1,0,new PreviewPoint(0,0)),
       "Vertex editor rejects edits making an inner hole touch the outer boundary");


// Removing a vertex joins adjacent straight edges, with no machinery permission.
var deletedCorner = PreviewVertexEditor.DeleteVertex([editSquare], 0, 1);
Assert(deletedCorner.IsValidForPreview && !deletedCorner.CanStartMachine &&
       deletedCorner.Rings[0].Segments.Count == 3 &&
       Math.Abs(deletedCorner.NetAreaMm2 - 50) < 1e-8,
       "Deleting a square corner creates a valid triangle with recalculated area");
var deletedRoundTrip = MixedContourAssembler.Assemble(
    DxfReader.Parse(PreviewDxfExporter.Export(deletedCorner.Rings)).Shapes);
Assert(deletedRoundTrip.Complete &&
       Math.Abs(PreviewContourTopology.Analyze(deletedRoundTrip.ClosedPaths).NetAreaMm2-50)<1e-7,
       "Deleted corner survives DXF round trip");
var deleteInserted = PreviewVertexEditor.DeleteVertex(insertedVertex.Rings, 0, 1);
Assert(deleteInserted.Rings[0].Segments.Count == 4 &&
       Math.Abs(deleteInserted.NetAreaMm2-100)<1e-8,
       "Deleting an inserted collinear vertex restores original area");
static bool RejectVertexDeletion(IReadOnlyList<PreviewPath> rings, int ring, int vertex)
{
    try { PreviewVertexEditor.DeleteVertex(rings,ring,vertex); return false; }
    catch (FormatException) { return true; }
}
Assert(RejectVertexDeletion([editSquare],0,99) &&
       RejectVertexDeletion([editSquare],3,0) &&
       RejectVertexDeletion(deletedCorner.Rings,0,0) &&
       RejectVertexDeletion([roundArcRing],0,0),
       "Deletion rejects invalid indices, triangles and arc rings");

// A valid edited polygon must not silently reclassify a previously nested
// hole as an independent part. This applies even without intersecting edges.
var roofOutline = new PreviewPath([
    new PreviewLine(new(0,0),new(20,0)),
    new PreviewLine(new(20,0),new(20,20)),
    new PreviewLine(new(20,20),new(10,30)),
    new PreviewLine(new(10,30),new(0,20)),
    new PreviewLine(new(0,20),new(0,0))
],true);
var roofHole = new PreviewPath([
    new PreviewLine(new(9,22),new(11,22)),
    new PreviewLine(new(11,22),new(11,24)),
    new PreviewLine(new(11,24),new(9,24)),
    new PreviewLine(new(9,24),new(9,22))
],true);
var nestedRoof = PreviewContourTopology.Analyze([roofOutline,roofHole]);
Assert(nestedRoof.IsValid && nestedRoof.Rings[1].ParentIndex==0 &&
       !nestedRoof.Rings[1].IsMaterialBoundary,
       "Initial roof geometry contains an inner hole");
Assert(RejectVertexDeletion([roofOutline,roofHole],0,3),
       "Deleting outer apex cannot silently change a hole to a separate part");
Assert(RejectVertexEdit([roofOutline,roofHole],0,3,new PreviewPoint(10,19)),
       "Moving apex cannot silently convert a hole into a separate part");
var safeRoofMove = PreviewVertexEditor.MoveVertex(
    [roofOutline,roofHole],0,3,new PreviewPoint(10,32));
var safeRoofTopology = PreviewContourTopology.Analyze(safeRoofMove.Rings);
Assert(safeRoofTopology.IsValid && safeRoofTopology.Rings[1].ParentIndex==0 &&
       !safeRoofTopology.Rings[1].IsMaterialBoundary,
       "Safe outline edit retains exactly the original hole ownership");
var safeRoofRoundTrip = PreviewDxfExporter.ValidateDocument(
    DxfReader.Parse(PreviewDxfExporter.Export(safeRoofMove.Rings)));
Assert(PreviewContourTopology.Analyze(safeRoofRoundTrip).Rings[1].ParentIndex==0,
       "Nested-hole ownership survives verified DXF export/import");

// B2 dimensional CAD editing: change one edge to an exact target length.
// The end vertex slides along the original edge ray while the start is fixed.
var lengthenedSquare = PreviewVertexEditor.SetEdgeLength([editSquare],0,0,12);
var lengthEdge=(PreviewLine)lengthenedSquare.Rings[0].Segments[0];
Assert(lengthenedSquare.IsValidForPreview && !lengthenedSquare.CanStartMachine &&
       lengthEdge.Start==new PreviewPoint(0,0) &&
       Math.Abs(lengthEdge.End.X-12)<1e-9 &&
       Math.Abs(lengthEdge.End.Y)<1e-9 &&
       Math.Abs(lengthenedSquare.NetAreaMm2-110)<1e-8,
       "Changing first edge length preserves its anchor and recomputes material area");
var closingLength = PreviewVertexEditor.SetEdgeLength([editSquare],0,3,12);
var lastEdge=(PreviewLine)closingLength.Rings[0].Segments[3];
Assert(Math.Abs(lastEdge.End.Y+2)<1e-8 &&
       lastEdge.Start==new PreviewPoint(0,10) &&
       Math.Abs(closingLength.NetAreaMm2-110)<1e-8,
       "Last closing edge moves vertex zero and keeps its end attached");
var lengthReopened=PreviewDxfExporter.ValidateDocument(
    DxfReader.Parse(PreviewDxfExporter.Export(lengthenedSquare.Rings)));
Assert(PreviewContourTopology.Analyze(lengthReopened).IsValid &&
       Math.Abs(PreviewContourTopology.Analyze(lengthReopened).NetAreaMm2-110)<1e-7,
       "Dimensioned contour survives checked DXF export and reimport");
static bool RejectEdgeLength(IReadOnlyList<PreviewPath> rings,
    int ring, int segment, double length)
{
    try { PreviewVertexEditor.SetEdgeLength(rings,ring,segment,length); return false; }
    catch (FormatException) { return true; }
}
Assert(RejectEdgeLength([editSquare],0,0,0) &&
       RejectEdgeLength([editSquare],0,0,double.NaN) &&
       RejectEdgeLength([editSquare],0,0,double.PositiveInfinity) &&
       RejectEdgeLength([editSquare],0,0,1_000_001) &&
       RejectEdgeLength([editSquare],0,99,12) &&
       RejectEdgeLength([roundArcRing],0,0,12),
       "Dimension editing rejects zero, invalid, extreme, missing and arc dimensions");
Assert(RejectEdgeLength([roofOutline,roofHole],0,2,6),
       "Reducing angled roof edge must reject loss of enclosed hole or crossing");

// B2 absolute XY bearing editing for a straight, closed CAD contour.
var angledSquare = PreviewVertexEditor.SetEdgeAngle([editSquare],0,0,30);
var angledEdge = (PreviewLine)angledSquare.Rings[0].Segments[0];
var angleLength = Math.Sqrt(
    Math.Pow(angledEdge.End.X - angledEdge.Start.X,2) +
    Math.Pow(angledEdge.End.Y - angledEdge.Start.Y,2));
Assert(angledSquare.IsValidForPreview && !angledSquare.CanStartMachine &&
       angledEdge.Start == new PreviewPoint(0,0) &&
       Math.Abs(angledEdge.End.X - 5 * Math.Sqrt(3)) < 1e-8 &&
       Math.Abs(angledEdge.End.Y - 5) < 1e-8 &&
       Math.Abs(angleLength - 10) < 1e-8,
       "SetEdgeAngle preserves edge start and length, moving its end to 30 degrees");
var angledReopened = PreviewDxfExporter.ValidateDocument(
    DxfReader.Parse(PreviewDxfExporter.Export(angledSquare.Rings)));
var angledReopenedEdge = (PreviewLine)angledReopened[0].Segments[0];
Assert(PreviewContourTopology.Analyze(angledReopened).IsValid &&
       Math.Abs(Math.Atan2(angledReopenedEdge.End.Y - angledReopenedEdge.Start.Y,
                           angledReopenedEdge.End.X - angledReopenedEdge.Start.X)
                  - Math.PI / 6) < 1e-8,
       "Requested 30 degree angle survives DXF save and reimport");
var closingAngle = PreviewVertexEditor.SetEdgeAngle([editSquare],0,3,-90);
Assert(PreviewContourTopology.Analyze(closingAngle.Rings).IsValid &&
       Math.Abs(closingAngle.NetAreaMm2 - 100) < 1e-8,
       "Closing edge supports negative clockwise bearing without topology corruption");
static bool RejectEdgeAngle(IReadOnlyList<PreviewPath> rings,
    int ring, int segment, double degrees)
{
    try { PreviewVertexEditor.SetEdgeAngle(rings,ring,segment,degrees); return false; }
    catch (FormatException) { return true; }
}
Assert(RejectEdgeAngle([editSquare],0,0,90) &&
       RejectEdgeAngle([editSquare],0,0,double.NaN) &&
       RejectEdgeAngle([editSquare],0,0,double.PositiveInfinity) &&
       RejectEdgeAngle([editSquare],0,0,361) &&
       RejectEdgeAngle([editSquare],0,99,30) &&
       RejectEdgeAngle([roundArcRing],0,0,30),
       "Angle editing rejects degenerate, nonfinite, unbounded, missing and ARC input");
Assert(RejectEdgeAngle([roofOutline,roofHole],0,2,0),
       "Angle editing must reject edits that destroy nested hole ownership");

// Round-trip integrity must compare each ring, not merely its total area.
// A changed rectangle can preserve area while altering width/height.
var verifiedRect = PreviewDxfRoundTripVerifier.Verify(
    [editSquare],PreviewDxfExporter.Export([editSquare]));
Assert(verifiedRect.Count == 1 && verifiedRect[0].Segments.Count == 4,
       "Per-ring round-trip integrity accepts unchanged straight geometry");
var holeChecked = PreviewDxfRoundTripVerifier.Verify(
    [outerRing,innerRing],PreviewDxfExporter.Export([outerRing,innerRing]));
Assert(holeChecked.Count == 2,
       "Round-trip verifier preserves nested hole and material area");
var curveChecked = PreviewDxfRoundTripVerifier.Verify(
    [safeSemicircle],PreviewDxfExporter.Export([safeSemicircle]));
Assert(curveChecked.Count == 1 &&
       curveChecked[0].Segments.Any(s => s is PreviewArc),
       "Round-trip verifier preserves analytic circular arcs");
static bool RejectAlteredDxf(IReadOnlyList<PreviewPath> original, string content)
{
    try { PreviewDxfRoundTripVerifier.Verify(original,content); return false; }
    catch (FormatException) { return true; }
}
var sameAreaDifferentShape = new PreviewPath([
    new PreviewLine(new(0,0),new(20,0)),
    new PreviewLine(new(20,0),new(20,5)),
    new PreviewLine(new(20,5),new(0,5)),
    new PreviewLine(new(0,5),new(0,0))
],true);
Assert(RejectAlteredDxf([editSquare],PreviewDxfExporter.Export([sameAreaDifferentShape])),
       "DXF geometry change is rejected even when net area stays identical");
var shiftedRect = PreviewContourTransform.Move(editSquare,2,0);
Assert(RejectAlteredDxf([editSquare],PreviewDxfExporter.Export([shiftedRect])),
       "A translation with identical area and perimeter is still detected");
Assert(RejectAlteredDxf([outerRing,innerRing],
       PreviewDxfExporter.Export([outerRing])),
       "Dropping a nested hole from DXF export fails integrity check");

// Mirror images of an asymmetric notch can have the same area,
// perimeter, entity counts and bounding box, yet different CAD shape.
var asymmetricNotch = new PreviewPath([
    new PreviewLine(new(0,0),new(10,0)),
    new PreviewLine(new(10,0),new(10,10)),
    new PreviewLine(new(10,10),new(3,7)),
    new PreviewLine(new(3,7),new(0,10)),
    new PreviewLine(new(0,10),new(0,0))
],true);
var mirroredNotch = new PreviewPath([
    new PreviewLine(new(0,0),new(10,0)),
    new PreviewLine(new(10,0),new(10,10)),
    new PreviewLine(new(10,10),new(7,7)),
    new PreviewLine(new(7,7),new(0,10)),
    new PreviewLine(new(0,10),new(0,0))
],true);
var leftNotchMetrics = PreviewContourMetrics.Measure(asymmetricNotch);
var rightNotchMetrics = PreviewContourMetrics.Measure(mirroredNotch);
Assert(leftNotchMetrics.IsValid && rightNotchMetrics.IsValid &&
       Math.Abs(leftNotchMetrics.AreaMm2-rightNotchMetrics.AreaMm2)<1e-8 &&
       Math.Abs(leftNotchMetrics.PerimeterMm-rightNotchMetrics.PerimeterMm)<1e-8,
       "Asymmetric mirror regression uses identical area and perimeter");
Assert(RejectAlteredDxf([asymmetricNotch],
       PreviewDxfExporter.Export([mirroredNotch])),
       "Segment-by-segment DXF verifier rejects mirrored geometry despite equal metrics");

// B2: numeric editing of actual DXF CIRCLE holes, with strict containment.
var circleDoc = Document(rectangle, circleHole);
var enlargedHole = PreviewCircleHoleEditor.SetHole(circleDoc, 0, new PreviewPoint(100,50), 30);
var circleAfter = (DxfCircle)enlargedHole.Shapes[1];
Assert(Math.Abs(circleAfter.Radius-15)<1e-9 &&
       Math.Abs(PreviewContourTopology.Analyze(
           PreviewDxfExporter.ValidateDocument(enlargedHole)).NetAreaMm2-
           (20000-Math.PI*225))<1e-6,
       "Increasing circular hole diameter updates exact net area");
var shiftedHole = PreviewCircleHoleEditor.SetHole(circleDoc,0,new PreviewPoint(120,50),20);
Assert(((DxfCircle)shiftedHole.Shapes[1]).Center.X==120 &&
       PreviewContourTopology.Analyze(
           PreviewDxfExporter.ValidateDocument(shiftedHole)).IsValid,
       "Moving a circular hole preserves containment and CAD topology");
var twoCircleDoc = Document(rectangle,
    new DxfCircle("HOLE",new Point2(50,50),10),
    new DxfCircle("HOLE",new Point2(100,50),10));
Assert(PreviewCircleHoleEditor.PickHole(twoCircleDoc, new Point2(100,50), 2, 0.1) == 1 &&
       PreviewCircleHoleEditor.PickHole(twoCircleDoc, new Point2(109.8,50), 2, 0.1) == 1,
       "Click inside or near the boundary selects the correct explicit hole");
Assert(PreviewCircleHoleEditor.PickHole(twoCircleDoc, new Point2(75,50), 2, 0.1) is null &&
       PreviewCircleHoleEditor.PickHole(twoCircleDoc, new Point2(75,50), 16, 0.1) is null,
       "Blank and ambiguous clicks never select a hole");
Assert(PreviewCircleHoleEditor.PickHole(Document(circleHole), new Point2(100,50), 2, 0.1) is null,
       "A circular material boundary is not an editable hole");

DxfShape PartBox(double x, double y) => new DxfPolyline("OUTER",
    [new(x, y), new(x + 150, y), new(x + 150, y + 100), new(x, y + 100)], true);
var localHoleDoc = Document(PartBox(-200, -100), PartBox(300, 200),
    new DxfCircle("HOLE", new(340, 230), 4), new DxfCircle("HOLE", new(410, 260), 6));
var partFrame = PreviewCircleHoleEditor.PartFrame(localHoleDoc, 0)
    ?? throw new Exception("Missing verified origin of the selected hole's part");
Assert(partFrame.Origin == new PreviewPoint(300, 200) &&
       partFrame.ToLocal(new(340, 230)) == new PreviewPoint(40, 30) &&
       PreviewCircleHoleEditor.PartFrame(localHoleDoc, 2) is null,
       "The hole frame is measured from its own part, not the drawing bounds");
var localEdited = PreviewCircleHoleEditor.SetHole(localHoleDoc, 0, partFrame.ToDrawing(new(45, 35)), 10);
var localEditedPaths = PreviewDxfExporter.ValidateDocument(localEdited);
var localReopened = PreviewDxfRoundTripVerifier.Verify(localEditedPaths,
    PreviewDxfExporter.Export(localEditedPaths), 0.01);
Assert(localReopened.SelectMany(path => path.Segments).OfType<PreviewArc>()
           .Count(arc => arc.Center == new PreviewPoint(345, 235) && arc.RadiusMm == 5) == 4 &&
       ((DxfCircle)localEdited.Shapes[3]).Center == new Point2(410, 260) &&
       ((DxfCircle)localHoleDoc.Shapes[2]).Center == new Point2(340, 230),
       "Part-relative move exports the correct drawing coordinates without changing the neighbor or source");
Console.WriteLine("DXF part-relative hole frame PASS: distinct owner, precise offset, separate round trip");

var secondMoved = PreviewCircleHoleEditor.SetHole(
    twoCircleDoc,1,new PreviewPoint(115,50),20);
Assert(((DxfCircle)secondMoved.Shapes[1]).Center.X==50 &&
       ((DxfCircle)secondMoved.Shapes[2]).Center.X==115,
       "Circle indexing targets only the selected DXF hole");
static bool RejectHoleEdit(DxfImportResult doc, int index, double x, double y, double diameter)
{
    try { PreviewCircleHoleEditor.SetHole(doc,index,new PreviewPoint(x,y),diameter); return false; }
    catch (FormatException) {return true;}
}
Assert(RejectHoleEdit(circleDoc,0,195,50,20) &&
       RejectHoleEdit(circleDoc,0,100,50,110) &&
       RejectHoleEdit(circleDoc,0,100,50,0) &&
       RejectHoleEdit(circleDoc,0,double.NaN,50,20) &&
       RejectHoleEdit(circleDoc,99,100,50,20),
       "Hole editing rejects boundary contact, oversize, zero, NaN and invalid index");
Assert(RejectHoleEdit(twoCircleDoc,0,90,50,20),
       "Hole editing rejects intersections with another circular hole");
Assert(RejectHoleEdit(Document(new DxfCircle("CUT",new Point2(50,50),20)),
       0,50,50,30),
       "An outer circular part cannot be edited as an inner hole");
RejectedCirclePlacement CheckPlacementRejection(double x, int? contactRing)
{
    var retained = new DxfPreviewHistory(circleDoc);
    try
    {
        retained.Push(PreviewCircleHoleEditor.SetHole(retained.Current, 0, new(x, 50), 20));
        throw new InvalidOperationException("The invalid circular edit was applied");
    }
    catch (CirclePlacementRejectedException error)
    {
        var structured = error.Placement;
        var diagnostic = new DxfDiagnosticFinding(DxfDiagnosticCatalog.Classify(error), error.Message,
            DxfDiagnosticSeverity.Error, structured.Original.Layer, CirclePlacement: structured);
        Assert(diagnostic.Help.Code == "GEO-3004" && structured.CircleNumber == 1 &&
               structured.Original == circleHole && structured.RequestedCenter == new PreviewPoint(x, 50) &&
               structured.ContactRingNumber == contactRing && !retained.CanUndo &&
               ((DxfCircle)retained.Current.Shapes[1]) == circleHole &&
               DxfDiagnosticReport.Format([diagnostic]).Contains(diagnostic.LocationRu) &&
               diagnostic.LocationRu.Contains("Изменение не применено.") &&
               diagnostic.LocationEn.Contains("Change not applied.") &&
               diagnostic.LocationEn.Contains(contactRing is null ? "changes the ownership" : "The contact point is not specified."),
               "Typed CIRCLE placement error preserves the original and the attempted dimensions");
        return structured;
    }
}
Assert(CheckPlacementRejection(190, 1).ReasonRu.Contains("Точка контакта не указана.") &&
       CheckPlacementRejection(195, 1).ContactRingNumber == 1 &&
       CheckPlacementRejection(220, null).ReasonRu.Contains("принадлежность"),
       "Tangency/crossing and an entirely outside CIRCLE are rejected without invented contact points");
Console.WriteLine("DXF circular edit diagnostics PASS: tangent, crossing, outside and original preserved");
var editedHolePaths = PreviewDxfExporter.ValidateDocument(enlargedHole);
var reopenedHolePaths = PreviewDxfRoundTripVerifier.Verify(
    editedHolePaths, PreviewDxfExporter.Export(editedHolePaths));
Assert(reopenedHolePaths.Count==2 &&
       PreviewContourTopology.Analyze(reopenedHolePaths).IsValid,
       "Edited circular hole survives strict DXF export/reimport checks");

// B2: bounded in-memory CAD preview history; geometry-only, not machine state.
var historySource = Document(rectangle,circleHole);
var history = new DxfPreviewHistory(historySource);
Assert(!history.CanUndo && !history.CanRedo &&
       history.Current.Shapes.Count==2,"Fresh DXF history starts with no undo/redo");
var changedCircle = PreviewCircleHoleEditor.SetHole(history.Current,0,new(100,50),30);
history.Push(changedCircle);
Assert(history.CanUndo && !history.CanRedo &&
       ((DxfCircle)history.Current.Shapes[1]).Radius==15,
       "Verified circle edit is recorded in history");
var previousCircle = history.Undo();
Assert(((DxfCircle)previousCircle.Shapes[1]).Radius==10 &&
       history.CanRedo && !history.CanUndo,
       "Undo restores previous hole dimensions");
var forwardCircle = history.Redo();
Assert(((DxfCircle)forwardCircle.Shapes[1]).Radius==15 &&
       !history.CanRedo,"Redo restores edited hole dimensions");
// A returned shape list or source array must never alter stored undo entries.
var stolenList = (DxfShape[])history.Current.Shapes;
stolenList[1] = new DxfCircle("HOLE",new Point2(100,50),1);
Assert(((DxfCircle)history.Current.Shapes[1]).Radius==15,
       "Returned DXF history snapshots are isolated from caller mutation");
var mutableVertices = new List<Point2> {new(0,0),new(10,0),new(10,10),new(0,10)};
var vertexHistory = new DxfPreviewHistory(Document(new DxfPolyline(
    "CUT",mutableVertices,true)));
mutableVertices[0]=new Point2(500,500);
Assert(((DxfPolyline)vertexHistory.Current.Shapes[0]).Vertices[0]==new Point2(0,0),
       "History deep-copies polyline vertices");
// New edit after undo discards the abandoned redo branch.
history.Undo();
history.Push(PreviewCircleHoleEditor.SetHole(history.Current,0,new(100,50),25));
Assert(!history.CanRedo && history.CanUndo &&
       ((DxfCircle)history.Current.Shapes[1]).Radius==12.5,
       "New edit after undo invalidates redo branch");
var bounded = new DxfPreviewHistory(historySource);
for(int i=0;i<40;i++) bounded.Push(historySource);
Assert(bounded.UndoCount==30 && !bounded.CanRedo,
       "Undo history remains bounded at thirty previous states");
for(int i=0;i<30;i++) bounded.Undo();
Assert(!bounded.CanUndo && bounded.RedoCount==30,
       "Oldest retained snapshot is the fixed undo boundary");

// B2: adding a circular hole inside a verified outer material boundary.
var justPlate = Document(rectangle);
var withAddedHole = PreviewCircleHoleEditor.AddHole(
    justPlate, new PreviewPoint(100,50), 20);
var afterAdd = PreviewContourTopology.Analyze(
    PreviewDxfExporter.ValidateDocument(withAddedHole));
Assert(afterAdd.IsValid && afterAdd.Rings.Count==2 &&
       afterAdd.Rings[1].Depth==1 && !afterAdd.Rings[1].IsMaterialBoundary &&
       Math.Abs(afterAdd.NetAreaMm2-(20000-Math.PI*100))<1e-6,
       "New DXF hole is nested in part and material area decreases");
var withTwoAddedHoles = PreviewCircleHoleEditor.AddHole(
    withAddedHole,new PreviewPoint(145,50),20);
Assert(PreviewContourTopology.Analyze(
       PreviewDxfExporter.ValidateDocument(withTwoAddedHoles)).Rings.Count==3,
       "A second independently verified circular hole can be added");
static bool RejectAddHole(DxfImportResult document, double x,double y,double diameter)
{
    try {PreviewCircleHoleEditor.AddHole(document,new PreviewPoint(x,y),diameter); return false;}
    catch (FormatException) {return true;}
}
Assert(RejectAddHole(justPlate,198,50,20) &&
       RejectAddHole(justPlate,100,50,0) &&
       RejectAddHole(justPlate,100,50,double.NaN) &&
       RejectAddHole(justPlate,double.PositiveInfinity,50,20),
       "Hole creation rejects boundary, nonpositive and nonfinite dimensions");
Assert(RejectAddHole(withAddedHole,105,50,20),
       "New hole must not intersect an existing hole");
Assert(RejectAddHole(circleDoc,100,50,6),
       "A hole nested inside another void cannot become a material island");
var addedHolePaths=PreviewDxfExporter.ValidateDocument(withAddedHole);
Assert(PreviewDxfRoundTripVerifier.Verify(addedHolePaths,
       PreviewDxfExporter.Export(addedHolePaths)).Count==2,
       "New circular hole survives strict DXF export and reimport");
var addingHistory = new DxfPreviewHistory(justPlate);
addingHistory.Push(withAddedHole);
Assert(addingHistory.Undo().Shapes.Count==1 &&
       addingHistory.Redo().Shapes.Count==2,
       "New hole can be undone and redone without modifying original DXF");

// Stage 2: explicit 3D constructive solid geometry for a plate with holes.
var scadPlate = TextPlateSketch.Parse("PLATE 200 100 5; HOLE 50 50 10; HOLE 150 50 8");
var scad = PlateOpenScadExporter.Export(scadPlate);
Assert(scad.Contains("difference()") &&
       scad.Contains("cube([200, 100, 5]") &&
       scad.Contains("translate([50, 50, 0]) cylinder(h = 5, r = 10") &&
       scad.Contains("translate([150, 50, 0]) cylinder(h = 5, r = 8") &&
       scad.Split("cylinder(").Length - 1 == 2,
       "OpenSCAD exports a three-dimensional solid with both real through-holes");
Assert(Math.Abs(scadPlate.VolumeMm3 -
       (20000 - Math.PI*164)*5) < 1e-7,
       "3D parametric volume matches 2D analytical geometry and plate thickness");
var emptyScad = PlateOpenScadExporter.Export(TextPlateSketch.Parse("PLATE 20 10 2"));
Assert(emptyScad.Contains("cube([20, 10, 2]") &&
       !emptyScad.Contains("cylinder("), "Solid plate without holes exports correctly");
var deScad = PlateOpenScadExporter.Export(TextPlateSketch.Parse("PLATE 12.5 7.25 2.5"));
Assert(deScad.Contains("12.5") && !deScad.Contains("12,5"),
       "3D export uses invariant decimal formatting");
static bool RejectScad(ExtrudedPlatePreview plate)
{
    try { PlateOpenScadExporter.Export(plate); return false; }
    catch (FormatException) { return true; }
}
Assert(RejectScad(scadPlate with { ThicknessMm = -1 }) &&
       RejectScad(scadPlate with { NetAreaMm2 = 123 }) &&
       RejectScad(scadPlate with { VolumeMm3 = double.NaN }),
       "3D exporter refuses inconsistent dimensions and nonfinite volume");

// Synchronized 3D is generated from CURRENT DXF state, not original text.
var syncedOriginal = DxfSynchronized3DExporter.Export(withAddedHole,5);
Assert(syncedOriginal.HoleCount==1 &&
       syncedOriginal.OpenScad.Contains("linear_extrude(height = 5") &&
       syncedOriginal.OpenScad.Contains("cylinder(h = ") &&
       syncedOriginal.OpenScad.Contains("r = 10") &&
       Math.Abs(syncedOriginal.VolumeMm3 -
           (20000-Math.PI*100)*5)<1e-6 &&
       !syncedOriginal.CanStartMachine,
       "Current edited DXF produces an analytic 3D extrusion with actual holes");
var currentHoleMoved = PreviewCircleHoleEditor.SetHole(
    withAddedHole,0,new PreviewPoint(120,50),30);
var syncedHoleMoved = DxfSynchronized3DExporter.Export(currentHoleMoved,7);
Assert(syncedHoleMoved.OpenScad.Contains("translate([120, 50, -") &&
       syncedHoleMoved.OpenScad.Contains("r = 15") &&
       Math.Abs(syncedHoleMoved.VolumeMm3 -
           (20000-Math.PI*225)*7)<1e-6,
       "3D tracks changed DXF hole center, radius, thickness and exact volume");
var syncedUndo = new DxfPreviewHistory(withAddedHole);
syncedUndo.Push(currentHoleMoved);
Assert(DxfSynchronized3DExporter.Export(syncedUndo.Undo(),5)
           .OpenScad.Contains("r = 10") &&
       DxfSynchronized3DExporter.Export(syncedUndo.Redo(),5)
           .OpenScad.Contains("r = 15"),
       "3D export follows undo/redo drawing state, not stale text parameters");
var changedOuter = PreviewVertexEditor.MoveVertex(
    PreviewDxfExporter.ValidateDocument(withAddedHole),0,1,new PreviewPoint(210,0));
var changedOuterDoc = DxfReader.Parse(
    PreviewDxfExporter.Export(changedOuter.Rings));
var syncedOuter = DxfSynchronized3DExporter.Export(changedOuterDoc,5);
Assert(syncedOuter.OpenScad.Contains("[210, 0]") &&
       Math.Abs(syncedOuter.NetAreaMm2-changedOuter.NetAreaMm2)<1e-6 &&
       syncedOuter.HoleCount==1,
       "3D tracks edited outer LINE geometry and reconstructed ARC circle holes");
static bool RejectSynchronized3D(DxfImportResult source,double thickness)
{
    try { DxfSynchronized3DExporter.Export(source,thickness); return false; }
    catch (FormatException) { return true; }
}
Assert(RejectSynchronized3D(withAddedHole,0) &&
       RejectSynchronized3D(withAddedHole,double.NaN) &&
       RejectSynchronized3D(withAddedHole,double.PositiveInfinity) &&
       RejectSynchronized3D(Document(new DxfCircle("CUT",new Point2(50,50),20)),5),
       "3D refuses zero/nonfinite thickness and unsupported curved exteriors");
var twoPartsDoc=Document(rectangle,
    Closed("CUT",new Point2(300,0),new Point2(320,0),
          new Point2(320,20),new Point2(300,20)));
Assert(RejectSynchronized3D(twoPartsDoc,5),
       "3D still refuses multiple independent parts");
// Rectangle + rectangular hole + true circle: all three profiles must be
// represented by CSG, with a matching analytic 2D area and 3D volume.
var mixedHoles3D = DxfSynchronized3DExporter.Export(
    Document(rectangle,innerHole,circleHole),6);
Assert(mixedHoles3D.HoleCount == 2 &&
       mixedHoles3D.OpenScad.Contains("polygon(points = [[20, 20]") &&
       mixedHoles3D.OpenScad.Contains("cylinder(h = ") &&
       mixedHoles3D.OpenScad.Contains("r = 10") &&
       mixedHoles3D.OpenScad.Split("linear_extrude(height = ").Length - 1 == 2 &&
       Math.Abs(mixedHoles3D.NetAreaMm2 -
           (20000-400-Math.PI*100)) < 1e-6 &&
       Math.Abs(mixedHoles3D.VolumeMm3 -
           (20000-400-Math.PI*100)*6)<1e-5,
       "3D extrudes exact polygon hole and circular hole from current DXF");
var polygonOnly3D = DxfSynchronized3DExporter.Export(
    Document(rectangle,innerHole),3);
Assert(polygonOnly3D.HoleCount == 1 &&
       !polygonOnly3D.OpenScad.Contains("cylinder(") &&
       polygonOnly3D.OpenScad.Contains("polygon(points = [[20, 20]"),
       "3D handles a polygonal hole without a circular cutter");
var editedPolygonHole = PreviewVertexEditor.MoveVertex(
    PreviewDxfExporter.ValidateDocument(Document(rectangle,innerHole)),
    1,1,new PreviewPoint(45,20));
var editedPolygonDoc = DxfReader.Parse(
    PreviewDxfExporter.Export(editedPolygonHole.Rings));
var editedPolygon3D = DxfSynchronized3DExporter.Export(editedPolygonDoc,4);
Assert(editedPolygon3D.OpenScad.Contains("[45, 20]") &&
       Math.Abs(editedPolygon3D.NetAreaMm2-editedPolygonHole.NetAreaMm2)<1e-6,
       "3D polygon hole follows vertex editing and DXF export/reimport");
// A material island surrounded by a void needs a more general CSG hierarchy.
var islandDoc = Document(rectangle,innerHole,
    Closed("ISLAND",new Point2(25,25),new Point2(30,25),
           new Point2(30,30),new Point2(25,30)));
Assert(RejectSynchronized3D(islandDoc,4),
       "3D refuses nested material island instead of silently losing it");

// B2 closing regression: multi-part and material-island CSG from current DXF.
var assemblyTwoParts = DxfAssembly3DExporter.Export(twoPartsDoc, 6);
Assert(assemblyTwoParts.MaterialRegionCount == 2 &&
       assemblyTwoParts.HoleCount == 0 &&
       assemblyTwoParts.OpenScad.Contains("union()") &&
       assemblyTwoParts.OpenScad.Split("difference()").Length-1 == 2 &&
       Math.Abs(assemblyTwoParts.VolumeMm3-(20000+400)*6)<1e-6,
       "Two separate DXF parts become two material regions in 3D CSG");
var assemblyIsland = DxfAssembly3DExporter.Export(islandDoc, 4);
Assert(assemblyIsland.MaterialRegionCount == 2 &&
       assemblyIsland.HoleCount == 1 &&
       assemblyIsland.OpenScad.Split("difference()").Length-1 == 2 &&
       Math.Abs(assemblyIsland.VolumeMm3-(20000-400+25)*4)<1e-6,
       "A nested material island is restored after subtracting its containing hole");
var assemblyMixed = DxfAssembly3DExporter.Export(
    Document(rectangle,innerHole,circleHole),5);
Assert(assemblyMixed.MaterialRegionCount == 1 &&
       assemblyMixed.HoleCount == 2 &&
       assemblyMixed.OpenScad.Contains("cylinder(h = ") &&
       assemblyMixed.OpenScad.Contains("polygon(points = [[20, 20]") &&
       Math.Abs(assemblyMixed.VolumeMm3 -
           (20000-400-Math.PI*100)*5)<1e-6,
       "Mixed polygonal and round DXF holes export into one 3D part");
var assemblyUndo = new DxfPreviewHistory(withAddedHole);
assemblyUndo.Push(currentHoleMoved);
var volumeBefore = DxfAssembly3DExporter.Export(assemblyUndo.Current,5).VolumeMm3;
var volumeAfterUndo = DxfAssembly3DExporter.Export(assemblyUndo.Undo(),5).VolumeMm3;
Assert(volumeAfterUndo>volumeBefore &&
       Math.Abs(volumeAfterUndo - (20000-Math.PI*100)*5)<1e-6,
       "3D assembly follows current DXF undo state including hole dimensions");
static bool RejectAssembly3D(DxfImportResult drawing,double thickness)
{
    try { DxfAssembly3DExporter.Export(drawing,thickness); return false; }
    catch(FormatException) {return true;}
}
Assert(RejectAssembly3D(Document(new DxfCircle("CUT",new Point2(0,0),20)),0) &&
       RejectAssembly3D(Document(rectangle,innerHole),double.NaN) &&
       RejectAssembly3D(Document(rectangle,innerHole),double.PositiveInfinity),
       "3D assembly exporter rejects invalid thickness without generating files");

// B2: edit a true circle reconstructed from four DXF ARC segments, not only CIRCLE.
var circleAsArcsDoc = DxfReader.Parse(PreviewDxfExporter.Export(
    PreviewDxfExporter.ValidateDocument(Document(rectangle,circleHole))));
Assert(circleAsArcsDoc.Shapes.All(s=>s is DxfLine or DxfArc) &&
       circleAsArcsDoc.Shapes.Count(s=>s is DxfArc)==4,
       "CIRCLE becomes four analytical ARC entities after DXF export");
var editedArcDiameter = PreviewArcCircleEditor.SetDiameter(circleAsArcsDoc,1,30);
var editedArcRings = PreviewDxfExporter.ValidateDocument(editedArcDiameter);
var editedArcTopo = PreviewContourTopology.Analyze(editedArcRings);
Assert(editedArcTopo.IsValid &&
       editedArcRings[1].Segments.All(s=>s is PreviewArc a &&
           Math.Abs(a.RadiusMm-15)<1e-8) &&
       Math.Abs(editedArcTopo.NetAreaMm2 -
           (20000-Math.PI*225)) < 1e-6,
       "Four-ARC circular hole diameter edit changes exact area");
var arcCircleHistory = new DxfPreviewHistory(circleAsArcsDoc);
arcCircleHistory.Push(editedArcDiameter);
Assert(Math.Abs(((PreviewArc)PreviewDxfExporter.ValidateDocument(
        arcCircleHistory.Undo())[1].Segments[0]).RadiusMm-10)<1e-8 &&
       Math.Abs(((PreviewArc)PreviewDxfExporter.ValidateDocument(
        arcCircleHistory.Redo())[1].Segments[0]).RadiusMm-15)<1e-8,
       "Four-ARC diameter edit can be undone and redone");
static bool RejectArcCircleDiameter(DxfImportResult doc,int index,double diameter)
{
    try{PreviewArcCircleEditor.SetDiameter(doc,index,diameter);return false;}
    catch(FormatException){return true;}
}
Assert(RejectArcCircleDiameter(circleAsArcsDoc,1,0) &&
       RejectArcCircleDiameter(circleAsArcsDoc,1,double.NaN) &&
       RejectArcCircleDiameter(circleAsArcsDoc,1,250) &&
       RejectArcCircleDiameter(circleAsArcsDoc,1,20_000_000) &&
       RejectArcCircleDiameter(circleAsArcsDoc,99,30) &&
       RejectArcCircleDiameter(circleAsArcsDoc,0,30),
       "Four-ARC editor rejects nonfinite/outsize, index and noncircle rings");
var twoArcHolesDoc = DxfReader.Parse(PreviewDxfExporter.Export(
    PreviewDxfExporter.ValidateDocument(twoCircleDoc)));
Assert(RejectArcCircleDiameter(twoArcHolesDoc,1,110),
       "Four-ARC editing rejects circle collisions with the other hole");
var editedArcScad = DxfAssembly3DExporter.Export(editedArcDiameter,5);
Assert(editedArcScad.OpenScad.Contains("r = 15") &&
       Math.Abs(editedArcScad.VolumeMm3-(20000-Math.PI*225)*5)<1e-6,
       "Four-ARC changed geometry reaches synchronized 3D assembly");

// Stage 2: change one analytical ARC radius while locking chord endpoints.
var semicircleArcSet = PreviewArcRadiusEditor.SetRadius([safeSemicircle],0,0,12);
var modifiedArc = (PreviewArc)semicircleArcSet.Rings[0].Segments[0];
var beforeArcArea=PreviewContourMetrics.Measure(safeSemicircle).AreaMm2;
Assert(semicircleArcSet.IsValidForPreview &&
       !semicircleArcSet.CanStartMachine &&
       Math.Abs(modifiedArc.RadiusMm-12)<1e-9 &&
       Math.Abs(modifiedArc.SweepDegrees)<180 &&
       semicircleArcSet.NetAreaMm2<beforeArcArea,
       "Radius edit preserves chord endpoints and decreases semicircular cap area");
var radiusDxf=PreviewDxfExporter.Export(semicircleArcSet.Rings);
var radiusRoundtrip=PreviewDxfRoundTripVerifier.Verify(
    semicircleArcSet.Rings,radiusDxf);
Assert(radiusRoundtrip[0].Segments.OfType<PreviewArc>()
           .Any(a=>Math.Abs(a.RadiusMm-12)<1e-8),
       "Edited ARC radius survives exact DXF export/import");
static bool RejectArcRadius(IReadOnlyList<PreviewPath> rings,int ring,int segment,double radius)
{
    try { PreviewArcRadiusEditor.SetRadius(rings,ring,segment,radius);return false; }
    catch(FormatException) {return true;}
}
Assert(RejectArcRadius([safeSemicircle],0,0,9) &&
       RejectArcRadius([safeSemicircle],0,0,0) &&
       RejectArcRadius([safeSemicircle],0,0,double.NaN) &&
       RejectArcRadius([safeSemicircle],0,0,double.PositiveInfinity) &&
       RejectArcRadius([safeSemicircle],0,1,12) &&
       RejectArcRadius([safeSemicircle],4,0,12),
       "ARC radius editing rejects impossible radii, nonfinite data and LINE segments");
var nestedHalfDisc = new PreviewPath([
    new PreviewArc(new(50,50),10,0,180),
    new PreviewLine(new(40,50),new(60,50))],true);
var rectContainingArc = new PreviewPath([
    new PreviewLine(new(0,0),new(100,0)),
    new PreviewLine(new(100,0),new(100,100)),
    new PreviewLine(new(100,100),new(0,100)),
    new PreviewLine(new(0,100),new(0,0))],true);
var nestedArcSet=PreviewArcRadiusEditor.SetRadius(
    [rectContainingArc,nestedHalfDisc],1,0,12);
Assert(PreviewContourTopology.Analyze(nestedArcSet.Rings).IsValid &&
       nestedArcSet.Rings.Count==2,
       "Nested analytic ARC edit retains hole identity");
var restoredHalfDisc = PreviewArcRadiusEditor.SetRadius(
    nestedArcSet.Rings,1,0,10);
Assert(Math.Abs(restoredHalfDisc.NetAreaMm2 -
       PreviewContourTopology.Analyze([rectContainingArc,nestedHalfDisc]).NetAreaMm2) < 1e-6 &&
       Math.Abs(((PreviewArc)restoredHalfDisc.Rings[1].Segments[0]).SweepDegrees-180)<1e-7,
       "Endpoint-locked ARC radius can be restored without changing nested topology");

// B2 numeric regression: both ARC directions and minor/major sweeps. Use
// an independent circular-segment area formula, not the CAD integration code.
int testedArcBranches = 0;
foreach (double originalSweep in new[]{60d,120d,240d,300d,-60d,-120d,-240d,-300d})
{
    var arcCenter = new PreviewPoint(500,500);
    var initialArc = new PreviewArc(arcCenter,20,25,originalSweep);
    static PreviewPoint ArcAt(PreviewArc a, double angle)
    {
        var rad = angle * Math.PI / 180;
        return new PreviewPoint(a.Center.X+a.RadiusMm*Math.Cos(rad),
                                a.Center.Y+a.RadiusMm*Math.Sin(rad));
    }
    var fixedStart=ArcAt(initialArc,initialArc.StartDegrees);
    var fixedEnd=ArcAt(initialArc,initialArc.StartDegrees+initialArc.SweepDegrees);
    var closedArc = new PreviewPath([
        initialArc,new PreviewLine(fixedEnd,fixedStart)],true);
    var originalMeasure=PreviewContourTopology.Analyze([closedArc]);
    Assert(originalMeasure.IsValid,"ARC regression source must be a valid ring");
    foreach(double targetRadius in new[]{25d,40d})
    {
        var editedArcRing=PreviewArcRadiusEditor.SetRadius(
            [closedArc],0,0,targetRadius).Rings[0];
        var changed=(PreviewArc)editedArcRing.Segments[0];
        var currentStart=ArcAt(changed,changed.StartDegrees);
        var currentEnd=ArcAt(changed,changed.StartDegrees+changed.SweepDegrees);
        Assert(Math.Abs(changed.RadiusMm-targetRadius)<1e-8 &&
               Math.Sqrt(Math.Pow(currentStart.X-fixedStart.X,2)+
                         Math.Pow(currentStart.Y-fixedStart.Y,2))<1e-6 &&
               Math.Sqrt(Math.Pow(currentEnd.X-fixedEnd.X,2)+
                         Math.Pow(currentEnd.Y-fixedEnd.Y,2))<1e-6,
               "CW/CCW ARC edit preserves chord endpoints and the exact radius");
        Assert(Math.Sign(changed.SweepDegrees)==Math.Sign(originalSweep) &&
               (Math.Abs(changed.SweepDegrees)>180)==(Math.Abs(originalSweep)>180),
               "ARC edit preserves CW/CCW direction and original minor/major branch");
        var absoluteSweep=Math.Abs(changed.SweepDegrees)*Math.PI/180;
        var independentArea=0.5*targetRadius*targetRadius*
            (absoluteSweep-Math.Sin(absoluteSweep));
        var independentPerimeter=targetRadius*absoluteSweep+
            Math.Sqrt(Math.Pow(fixedStart.X-fixedEnd.X,2)+
                      Math.Pow(fixedStart.Y-fixedEnd.Y,2));
        var actualMeasure=PreviewContourMetrics.Measure(editedArcRing);
        Assert(actualMeasure.IsValid &&
               Math.Abs(actualMeasure.AreaMm2-independentArea)<1e-6 &&
               Math.Abs(actualMeasure.PerimeterMm-independentPerimeter)<1e-6,
               "Analytic ARC area and perimeter match independent circular segment equations");
        testedArcBranches++;
    }
    var halfChord=Math.Sqrt(Math.Pow(fixedStart.X-fixedEnd.X,2)+
                            Math.Pow(fixedStart.Y-fixedEnd.Y,2))/2;
    Assert(RejectArcRadius([closedArc],0,0,halfChord*(1-1e-12)),
           "Radius a fraction below half of the chord is physically impossible");
}
Assert(testedArcBranches==16,
       "All CW/CCW and minor/major analytical ARC radius scenarios executed");

// Stage 2 B3: independent four-level containment oracle for 3D CSG.
// Alternating external material, void, island and inner void must be
// preserved without flattening the topology into a single outer rectangle.
int verifiedFourLevelScenarios = 0;
foreach (double shift in new[] { 0d, 125d, 1_000d })
foreach (double scale in new[] { 0.5d, 1d, 2d, 5d })
{
    DxfPolyline NestedSquare(string layer, double inset)
    {
        double loX = shift + inset * scale;
        double loY = shift / 2 + inset * scale;
        double hiX = shift + (1000 - inset) * scale;
        double hiY = shift / 2 + (1000 - inset) * scale;
        return Closed(layer, new Point2(loX, loY), new Point2(hiX, loY),
            new Point2(hiX, hiY), new Point2(loX, hiY));
    }
    var nestedDrawing = Document(
        NestedSquare("OUTER", 0),
        NestedSquare("VOID", 100),
        NestedSquare("ISLAND", 200),
        NestedSquare("ISLAND_HOLE", 300));
    var nestedRings = PreviewDxfExporter.ValidateDocument(nestedDrawing);
    var nestedTopology = PreviewContourTopology.Analyze(nestedRings);
    var expectedNestedArea = (1_000_000d - 640_000d +
                              360_000d - 160_000d) * scale * scale;
    Assert(nestedTopology.IsValid && nestedTopology.Rings.Count == 4 &&
           nestedTopology.Rings.Count(r => r.IsMaterialBoundary) == 2 &&
           nestedTopology.Rings.Count(r => !r.IsMaterialBoundary) == 2 &&
           Math.Abs(nestedTopology.NetAreaMm2 - expectedNestedArea) <
               Math.Max(1e-5, expectedNestedArea * 1e-10),
           "Four-level containment matches independent alternating-square area oracle");
    var nestedAssembly = DxfAssembly3DExporter.Export(nestedDrawing, 3);
    Assert(nestedAssembly.MaterialRegionCount == 2 &&
           nestedAssembly.HoleCount == 2 &&
           nestedAssembly.OpenScad.Split("difference()").Length - 1 == 2 &&
           nestedAssembly.OpenScad.Split("linear_extrude(").Length - 1 == 4 &&
           Math.Abs(nestedAssembly.VolumeMm3 - expectedNestedArea * 3) <
               Math.Max(1e-4, expectedNestedArea * 3e-10) &&
           !nestedAssembly.CanStartMachine &&
           !nestedAssembly.IsManufacturingValidated,
           "Four-level DXF CSG assembly preserves nested islands, holes and exact volume");
    var nestedDxf = PreviewDxfExporter.Export(nestedRings);
    var restoredRings = PreviewDxfRoundTripVerifier.Verify(nestedRings, nestedDxf);
    Assert(restoredRings.Count == 4 &&
           Math.Abs(PreviewContourTopology.Analyze(restoredRings).NetAreaMm2 -
                    expectedNestedArea) < Math.Max(1e-5, expectedNestedArea * 1e-10),
           "Nested four-level DXF export/import preserves all analytical ring topology");
    verifiedFourLevelScenarios++;
}
Assert(verifiedFourLevelScenarios == 12,
       "All four-level translated/scaled 3D assembly regression cases ran");

// B3 independent analytic oracle: four-level material hierarchy with
// three concentric circular boundaries. This exercises ARC-derived topology,
// not just the straight-edged nesting covered by the rectangular matrix.
int verifiedCircularNesting = 0;
foreach (var scale in new[] { 0.5d, 1d, 3d })
foreach (var shift in new[] { 0d, 350d, 1500d })
{
    Point2 Shifted(double x, double y) => new(shift + scale*x, shift/2 + scale*y);
    var circularHierarchy = Document(
        Closed("BASE", Shifted(0,0), Shifted(1000,0),
               Shifted(1000,1000), Shifted(0,1000)),
        new DxfCircle("LARGE_VOID", Shifted(500,500), 300*scale),
        new DxfCircle("MATERIAL_ISLAND", Shifted(500,500), 180*scale),
        new DxfCircle("INNER_VOID", Shifted(500,500), 60*scale));
    // Independent elementary geometry: outer square minus the large disc,
    // plus the island disc, minus the innermost disc.
    var expectedCircularArea = scale*scale *
        (1_000_000d - Math.PI*(300d*300 - 180d*180 + 60d*60));
    var circlePaths = PreviewDxfExporter.ValidateDocument(circularHierarchy);
    var circleTopology = PreviewContourTopology.Analyze(circlePaths);
    Assert(circleTopology.IsValid && circleTopology.Rings.Count == 4 &&
           circleTopology.Rings.Count(r=>r.IsMaterialBoundary) == 2 &&
           circleTopology.Rings.Count(r=>!r.IsMaterialBoundary) == 2 &&
           Math.Abs(circleTopology.NetAreaMm2 - expectedCircularArea) <
               Math.Max(1e-5, expectedCircularArea*1e-9),
           "Concentric circle hierarchy matches independent analytic area");
    var circleAssembly = DxfAssembly3DExporter.Export(circularHierarchy, 4);
    Assert(circleAssembly.MaterialRegionCount == 2 &&
           circleAssembly.HoleCount == 2 &&
           circleAssembly.OpenScad.Split("cylinder(h = ").Length-1 == 3 &&
           Math.Abs(circleAssembly.VolumeMm3 - expectedCircularArea*4) <
               Math.Max(1e-4, expectedCircularArea*4e-9) &&
           !circleAssembly.CanStartMachine,
           "Concentric circle hierarchy exports three analytic cylinders and correct volume");
    var circularDxf = PreviewDxfExporter.Export(circlePaths);
    var roundtrippedCircles = PreviewDxfRoundTripVerifier.Verify(
        circlePaths, circularDxf);
    Assert(roundtrippedCircles.Count == 4 &&
           Math.Abs(PreviewContourTopology.Analyze(roundtrippedCircles).NetAreaMm2 -
                    expectedCircularArea) < Math.Max(1e-5, expectedCircularArea*1e-9),
           "Three concentric circular rings survive analytic DXF round-trip");
    verifiedCircularNesting++;
}
Assert(verifiedCircularNesting == 9,
       "All translated and scaled concentric four-level scenarios ran");

// B3 multi-part independent geometry oracle: two disjoint rectangles,
// each with its own circular through-hole, in translated/scaled drawings.
// The outer regions must never be merged or the holes reassigned.
int verifiedMultiPartHoles = 0;
foreach (var scale in new[] { 0.5d, 1d, 2d })
foreach (var shift in new[] { 0d, 300d, 1200d })
{
    Point2 Positioned(double x, double y) =>
        new(shift + x*scale, shift/3 + y*scale);
    var multiPartDrawing = Document(
        Closed("PART_A", Positioned(0,0), Positioned(500,0),
               Positioned(500,500), Positioned(0,500)),
        new DxfCircle("HOLE_A", Positioned(250,250), 50*scale),
        Closed("PART_B", Positioned(1000,100), Positioned(1300,100),
               Positioned(1300,400), Positioned(1000,400)),
        new DxfCircle("HOLE_B", Positioned(1150,250), 30*scale));
    var expectedArea = scale*scale *
        (250000d + 90000d - Math.PI*(2500d + 900d));
    var verifiedPaths = PreviewDxfExporter.ValidateDocument(multiPartDrawing);
    var topology = PreviewContourTopology.Analyze(verifiedPaths);
    Assert(topology.IsValid && topology.Rings.Count == 4 &&
           topology.Rings.Count(r=>r.Depth==0 && r.IsMaterialBoundary)==2 &&
           topology.Rings.Count(r=>r.Depth==1 && !r.IsMaterialBoundary)==2 &&
           Math.Abs(topology.NetAreaMm2-expectedArea) <
               Math.Max(1e-5,expectedArea*1e-9),
           "Two separated plates and circular holes match independent area oracle");
    var assembly = DxfAssembly3DExporter.Export(multiPartDrawing, 6);
    Assert(assembly.MaterialRegionCount==2 && assembly.HoleCount==2 &&
           assembly.OpenScad.Split("difference()").Length-1==2 &&
           assembly.OpenScad.Split("cylinder(h = ").Length-1==2 &&
           Math.Abs(assembly.VolumeMm3-expectedArea*6) <
               Math.Max(1e-4,expectedArea*6e-9) &&
           !assembly.CanStartMachine,
           "Multi-part CSG preserves both material regions and both circular voids");
    var reimported = PreviewDxfRoundTripVerifier.Verify(
        verifiedPaths,PreviewDxfExporter.Export(verifiedPaths));
    var afterRoundTrip = PreviewContourTopology.Analyze(reimported);
    Assert(afterRoundTrip.IsValid && reimported.Count==4 &&
           Math.Abs(afterRoundTrip.NetAreaMm2-expectedArea) <
               Math.Max(1e-5,expectedArea*1e-9),
           "Separated plates with holes preserve exact analytic DXF round-trip");
    verifiedMultiPartHoles++;
}
Assert(verifiedMultiPartHoles==9,
       "All translated and scaled independent multi-part hole scenarios ran");

// B2: three complete rigid-edit primitives for verified CAD contours:
// translate, rotate, and vertical reflection. Preserve exact circular arcs,
// two-dimensional nesting and analytical area throughout DXF round-trips.
var rigidSource = Document(
    Closed("RIGID_OUTER",new Point2(0,0),new Point2(300,0),
           new Point2(300,200),new Point2(0,200)),
    new DxfCircle("RIGID_HOLE",new Point2(100,100),30));
var rigidPaths = PreviewDxfExporter.ValidateDocument(rigidSource);
var rigidArea = 60000d - Math.PI * 900;
var rigidInitial = PreviewContourTopology.Analyze(rigidPaths);
Assert(rigidInitial.IsValid && rigidPaths.Count==2 &&
       Math.Abs(rigidInitial.NetAreaMm2-rigidArea)<1e-6,
       "Rigid editor fixture is verified nested LINE/ARC geometry");

var rigidTranslated = PreviewRigidTransformEditor.Translate(rigidPaths,70,80);
var translatedTopo = PreviewContourTopology.Analyze(rigidTranslated.Rings);
Assert(rigidTranslated.IsValidForPreview && !rigidTranslated.CanStartMachine &&
       translatedTopo.IsValid && translatedTopo.Rings.Count==2 &&
       Math.Abs(rigidTranslated.NetAreaMm2-rigidArea)<1e-6 &&
       rigidTranslated.Rings.SelectMany(p=>p.Segments)
           .OfType<PreviewArc>().Any(a=>Math.Abs(a.Center.X-170)<1e-7 &&
                                          Math.Abs(a.Center.Y-180)<1e-7),
       "Translate moves hole and material as one rigid CAD assembly");
PreviewDxfRoundTripVerifier.Verify(rigidTranslated.Rings,
    PreviewDxfExporter.Export(rigidTranslated.Rings));

var rigidRotated = PreviewRigidTransformEditor.Rotate(rigidPaths,new(0,0),90);
var rotatedTopo = PreviewContourTopology.Analyze(rigidRotated.Rings);
Assert(rigidRotated.IsValidForPreview && rotatedTopo.IsValid &&
       Math.Abs(rotatedTopo.NetAreaMm2-rigidArea)<1e-6 &&
       rigidRotated.Rings.SelectMany(p=>p.Segments)
           .OfType<PreviewArc>().Any(a=>Math.Abs(a.Center.X+100)<1e-7 &&
                                          Math.Abs(a.Center.Y-100)<1e-7),
       "Rotate turns material and circular hole around a fixed pivot");
PreviewDxfRoundTripVerifier.Verify(rigidRotated.Rings,
    PreviewDxfExporter.Export(rigidRotated.Rings));

// B2: a selected, non-origin pivot must stay fixed while LINE/ARC
// boundaries rotate rigidly around it; inverse restores exact topology.
var selectedPivot = new PreviewPoint(100,100);
var pivotRotated = PreviewRigidTransformEditor.Rotate(
    rigidPaths,selectedPivot,90);
var pivotTopology = PreviewContourTopology.Analyze(pivotRotated.Rings);
Assert(pivotTopology.IsValid && pivotTopology.Rings.Count==2 &&
       pivotRotated.Rings.SelectMany(p=>p.Segments)
           .OfType<PreviewArc>().All(a=>
               Math.Abs(a.Center.X-selectedPivot.X)<1e-7 &&
               Math.Abs(a.Center.Y-selectedPivot.Y)<1e-7) &&
       pivotRotated.Rings.SelectMany(p=>p.Segments)
           .OfType<PreviewLine>().Any(l=>
               Math.Abs(l.Start.X-200)<1e-7 &&
               Math.Abs(l.Start.Y-0)<1e-7) &&
       Math.Abs(pivotTopology.NetAreaMm2-rigidArea)<1e-6 &&
       !pivotRotated.CanStartMachine,
       "Non-origin rotation pivot remains fixed and material/hole geometry is preserved");
var pivotRestored = PreviewRigidTransformEditor.Rotate(
    pivotRotated.Rings,selectedPivot,-90);
var pivotReopened = PreviewDxfRoundTripVerifier.Verify(
    pivotRestored.Rings,PreviewDxfExporter.Export(pivotRestored.Rings));
Assert(PreviewContourTopology.Analyze(pivotReopened).IsValid &&
       Math.Abs(PreviewContourTopology.Analyze(pivotReopened).NetAreaMm2-rigidArea)<1e-6 &&
       pivotReopened.Count==rigidPaths.Count,
       "Non-origin pivot rotation and inverse survive exact DXF round-trip");
bool badPivotRejected = false;
try
{
    PreviewRigidTransformEditor.Rotate(
        rigidPaths,new PreviewPoint(double.NaN,0),90);
}
catch(FormatException) { badPivotRejected = true; }
Assert(badPivotRejected,
       "Invalid rotation pivot coordinates must fail without changing the DXF");

var rigidMirrored = PreviewRigidTransformEditor.MirrorVertical(rigidPaths,150);
var mirrorTopo = PreviewContourTopology.Analyze(rigidMirrored.Rings);
Assert(rigidMirrored.IsValidForPreview && mirrorTopo.IsValid &&
       Math.Abs(mirrorTopo.NetAreaMm2-rigidArea)<1e-6 &&
       rigidMirrored.Rings.SelectMany(p=>p.Segments)
           .OfType<PreviewArc>().Any(a=>Math.Abs(a.Center.X-200)<1e-7 &&
                                          Math.Abs(a.Center.Y-100)<1e-7 &&
                                          a.SweepDegrees<0),
       "Reflect preserves hole ownership and reverses ARC handedness");
PreviewDxfRoundTripVerifier.Verify(rigidMirrored.Rings,
    PreviewDxfExporter.Export(rigidMirrored.Rings));

// B2: uniform scaling of a plate with circular hole preserves precise
// ARC curvature and hole ownership, changing net area by factor squared.
var scaledDxf=PreviewRigidTransformEditor.ScaleUniform(
    rigidPaths,new PreviewPoint(100,100),2);
var scaledTopology=PreviewContourTopology.Analyze(scaledDxf.Rings);
Assert(scaledDxf.IsValidForPreview && !scaledDxf.CanStartMachine &&
       scaledTopology.IsValid && scaledTopology.Rings.Count==2 &&
       Math.Abs(scaledTopology.NetAreaMm2-rigidArea*4)<1e-5 &&
       scaledDxf.Rings.SelectMany(p=>p.Segments).OfType<PreviewArc>()
           .Any(a=>Math.Abs(a.Center.X-100)<1e-7 &&
                   Math.Abs(a.Center.Y-100)<1e-7 &&
                   Math.Abs(a.RadiusMm-60)<1e-7),
       "Uniform DXF scaling doubles hole radius and quadruples net area");
var restoredScale=PreviewRigidTransformEditor.ScaleUniform(
    scaledDxf.Rings,new PreviewPoint(100,100),0.5);
var scaleRoundTrip=PreviewDxfRoundTripVerifier.Verify(
    restoredScale.Rings,PreviewDxfExporter.Export(restoredScale.Rings));
var restoredScaleTopology=PreviewContourTopology.Analyze(scaleRoundTrip);
Assert(restoredScaleTopology.IsValid &&
       scaleRoundTrip.Count==rigidPaths.Count &&
       Math.Abs(restoredScaleTopology.NetAreaMm2-rigidArea)<1e-6 &&
       scaleRoundTrip.SelectMany(p=>p.Segments).OfType<PreviewArc>()
           .Any(a=>Math.Abs(a.RadiusMm-30)<1e-7),
       "Inverse uniform scaling restores analytic hole radius and DXF topology");
foreach(var invalidFactor in new[]{
    double.NaN,double.PositiveInfinity,0,-1,0.001,101
})
{
    bool invalidScaleRejected=false;
    try
    {
        PreviewRigidTransformEditor.ScaleUniform(
            rigidPaths,new PreviewPoint(100,100),invalidFactor);
    }
    catch(FormatException) { invalidScaleRejected=true; }
    Assert(invalidScaleRejected,
           "Invalid uniform scale factor must fail closed");
}
bool invalidScalePivotRejected=false;
try
{
    PreviewRigidTransformEditor.ScaleUniform(
        rigidPaths,new PreviewPoint(double.NaN,0),2);
}
catch(FormatException) { invalidScalePivotRejected=true; }
Assert(invalidScalePivotRejected,
       "Nonfinite uniform scale pivot must fail closed");

// B2: horizontal reflection around arbitrary Y must preserve exact arcs,
// circular-hole ownership and net area. Two reflections are an identity.
var horizontalMirrored=PreviewRigidTransformEditor.MirrorHorizontal(rigidPaths,125);
var horizontalTopology=PreviewContourTopology.Analyze(horizontalMirrored.Rings);
Assert(horizontalMirrored.IsValidForPreview && !horizontalMirrored.CanStartMachine &&
       horizontalTopology.IsValid && horizontalTopology.Rings.Count==2 &&
       Math.Abs(horizontalTopology.NetAreaMm2-rigidArea)<1e-6 &&
       horizontalMirrored.Rings.SelectMany(p=>p.Segments)
           .OfType<PreviewArc>().Any(a=>Math.Abs(a.Center.X-100)<1e-7 &&
                                          Math.Abs(a.Center.Y-150)<1e-7 &&
                                          a.SweepDegrees<0),
       "Horizontal mirror moves circular hole across arbitrary Y and reverses ARC direction");
var twiceHorizontal=PreviewRigidTransformEditor.MirrorHorizontal(
    horizontalMirrored.Rings,125);
var horizontalSerialized=PreviewDxfExporter.Export(twiceHorizontal.Rings);
var horizontalReopened=PreviewDxfRoundTripVerifier.Verify(
    twiceHorizontal.Rings,horizontalSerialized);
var horizontalRestored=PreviewContourTopology.Analyze(horizontalReopened);
Assert(horizontalRestored.IsValid && horizontalReopened.Count==rigidPaths.Count &&
       Math.Abs(horizontalRestored.NetAreaMm2-rigidArea)<1e-6 &&
       horizontalReopened.SelectMany(p=>p.Segments)
           .OfType<PreviewArc>().Any(a=>Math.Abs(a.Center.X-100)<1e-7 &&
                                          Math.Abs(a.Center.Y-100)<1e-7),
       "Double horizontal reflection and DXF round-trip restore original hole and area");
bool invalidHorizontalAxisRejected=false;
try { PreviewRigidTransformEditor.MirrorHorizontal(rigidPaths,double.NaN); }
catch(FormatException) { invalidHorizontalAxisRejected=true; }
Assert(invalidHorizontalAxisRejected,
       "Nonfinite horizontal mirror axis is rejected before any editing");

static bool RejectRigidEdit(Func<PreviewVertexEditResult> edit)
{
    try { edit(); return false; }
    catch (FormatException) { return true; }
}
Assert(RejectRigidEdit(()=>PreviewRigidTransformEditor.Translate(
           rigidPaths,double.NaN,0)) &&
       RejectRigidEdit(()=>PreviewRigidTransformEditor.Translate(
           rigidPaths,1_100_000,0)) &&
       RejectRigidEdit(()=>PreviewRigidTransformEditor.Rotate(
           rigidPaths,new(0,0),double.PositiveInfinity)) &&
       RejectRigidEdit(()=>PreviewRigidTransformEditor.MirrorVertical(
           rigidPaths,double.NaN)),
       "Invalid rigid transform input is rejected before geometry can be exported");
// Compose all three operations, then undo them with inverse rigid transforms.
var rigidComposite = PreviewRigidTransformEditor.MirrorVertical(
    PreviewRigidTransformEditor.Rotate(
        PreviewRigidTransformEditor.Translate(rigidPaths,40,25).Rings,
        new(0,0),90).Rings,100);
var inverseMirror = PreviewRigidTransformEditor.MirrorVertical(
    rigidComposite.Rings,100);
var inverseRotate = PreviewRigidTransformEditor.Rotate(
    inverseMirror.Rings,new(0,0),-90);
var inverseTranslate = PreviewRigidTransformEditor.Translate(
    inverseRotate.Rings,-40,-25);
var restoredRigidTopology=PreviewContourTopology.Analyze(inverseTranslate.Rings);
Assert(restoredRigidTopology.IsValid &&
       Math.Abs(restoredRigidTopology.NetAreaMm2-rigidArea)<1e-6 &&
       inverseTranslate.Rings.Count==rigidPaths.Count,
       "Combined translate/rotate/mirror and their inverse preserve verified topology");

// Stage 3 research-backed, strictly non-executable plasma profile checks.
// All values here are synthetic regression fixtures, NOT cutting settings.
var syntheticPlasmaProfile = new PlasmaProcessProfile(
    Material: "SYNTHETIC TEST MATERIAL", ThicknessMm: 4,
    PowerSourceModel: "TEST SOURCE", ControllerModel: "TEST CONTROLLER",
    CutChartReference: "SYNTHETIC TEST CHART ONLY",
    CurrentAmps: 20, FeedRateMmPerMinute: 1000, KerfWidthMm: 1,
    PierceDelaySeconds: 0.5, PierceHeightMm: 3, CutHeightMm: 1,
    OperatorConfirmed: true, RequiresArcOk: true, ArcOkSupported: true,
    ThcRequested: false, ThcSupported: false, ZMotionSupported: true);
Assert(syntheticPlasmaProfile.ValidateForPlanning().Count == 0 &&
       !syntheticPlasmaProfile.CanStartMachine,
       "Structurally coherent synthetic plasma profile remains non-executable");
Assert(syntheticPlasmaProfile with { PierceDelaySeconds = 0 }
       is { CanStartMachine: false },
       "Zero delay is a representable documented value, never machine approval");
Assert((syntheticPlasmaProfile with { PierceDelaySeconds = -1 })
           .ValidateForPlanning().Any(x=>x.Contains("Pierce delay")) &&
       (syntheticPlasmaProfile with { PierceDelaySeconds = double.NaN })
           .ValidateForPlanning().Any(x=>x.Contains("Pierce delay")) &&
       (syntheticPlasmaProfile with { PierceDelaySeconds = double.PositiveInfinity })
           .ValidateForPlanning().Any(x=>x.Contains("Pierce delay")),
       "Negative and nonfinite pierce timing must fail planning checks");
Assert((syntheticPlasmaProfile with { PierceHeightMm = 0.5 })
           .ValidateForPlanning().Any(x=>x.Contains("exceed cut height")) &&
       (syntheticPlasmaProfile with { ZMotionSupported = false })
           .ValidateForPlanning().Any(x=>x.Contains("Z motion")),
       "Unsupported Z configuration or inverted pierce/cut heights fail closed");
Assert((syntheticPlasmaProfile with { RequiresArcOk = true, ArcOkSupported = false })
           .ValidateForPlanning().Any(x=>x.Contains("Arc OK")) &&
       (syntheticPlasmaProfile with { ThcRequested = true, ThcSupported = false })
           .ValidateForPlanning().Any(x=>x.Contains("THC")),
       "Requested hardware feedback cannot be assumed present");
Assert((syntheticPlasmaProfile with { CutChartReference = "" })
           .ValidateForPlanning().Any(x=>x.Contains("cut-chart")) &&
       (syntheticPlasmaProfile with { OperatorConfirmed = false })
           .ValidateForPlanning().Any(x=>x.Contains("Operator")) &&
       (syntheticPlasmaProfile with { KerfWidthMm = -0.01 })
           .ValidateForPlanning().Any(x=>x.Contains("Kerf")),
       "Unreferenced, unconfirmed and invalid profiles cannot pass planning validation");

// Stage 3 isolated, virtual-time plasma pierce rehearsal.
// No G-code, no real waiting and no controller or torch output.
var pierceReady = PlasmaPierceSimulator.Rehearse(
    syntheticPlasmaProfile,
    new PlasmaPierceSimulator.Inputs(ArcOkAtSeconds: 0.2));
Assert(pierceReady.Completed && pierceReady.Failure is null &&
       !pierceReady.CanStartMachine && !pierceReady.ProducesGCode &&
       string.Join("|",pierceReady.Events.Select(x=>x.Stage)) ==
           "PiercePositioned|ArcRequested|ArcConfirmed|PierceDelayCompleted|CutPhaseReadyForSimulation" &&
       Math.Abs(pierceReady.Events[^1].VirtualSeconds-0.7)<1e-10,
       "Verified synthetic Arc OK enables the virtual pierce delay, not hardware motion");
var pierceNoArc = PlasmaPierceSimulator.Rehearse(
    syntheticPlasmaProfile,
    new PlasmaPierceSimulator.Inputs(ArcOkAtSeconds:double.PositiveInfinity));
Assert(!pierceNoArc.Completed && pierceNoArc.Failure!.Contains("timeout") &&
       pierceNoArc.Events[^1].Stage=="Fault" &&
       !pierceNoArc.Events.Any(x=>x.Stage=="CutPhaseReadyForSimulation"),
       "Arc OK timeout must never enter the simulated cut phase");
var pierceLostArc = PlasmaPierceSimulator.Rehearse(
    syntheticPlasmaProfile,
    new PlasmaPierceSimulator.Inputs(ArcOkAtSeconds:0.2,ArcLostAtSeconds:0.4));
Assert(!pierceLostArc.Completed &&
       pierceLostArc.Failure!.Contains("lost during pierce delay") &&
       !pierceLostArc.Events.Any(x=>x.Stage=="CutPhaseReadyForSimulation"),
       "Arc OK loss during pierce delay aborts the virtual sequence");
foreach(var inputs in new[]{
    new PlasmaPierceSimulator.Inputs(0.2,Connected:false),
    new PlasmaPierceSimulator.Inputs(0.2,EmergencyStop:true),
    new PlasmaPierceSimulator.Inputs(0.2,Alarm:true),
    new PlasmaPierceSimulator.Inputs(0.2,ArcOkTimeoutSeconds:double.NaN),
    new PlasmaPierceSimulator.Inputs(-1)
})
{
    var faulted = PlasmaPierceSimulator.Rehearse(syntheticPlasmaProfile,inputs);
    Assert(!faulted.Completed && faulted.Events[^1].Stage=="Fault" &&
           !faulted.CanStartMachine && !faulted.ProducesGCode,
           "Connection, stop, alarm, malformed timing and invalid arc timing fail closed");
}
var pierceOpenLoop = PlasmaPierceSimulator.Rehearse(
    syntheticPlasmaProfile with {RequiresArcOk=false},
    new PlasmaPierceSimulator.Inputs(0.2));
Assert(!pierceOpenLoop.Completed &&
       pierceOpenLoop.Failure!.Contains("mandatory"),
       "Open-loop plasma simulation is not implicitly enabled");
var zeroPierce = PlasmaPierceSimulator.Rehearse(
    syntheticPlasmaProfile with { PierceDelaySeconds=0 },
    new PlasmaPierceSimulator.Inputs(0.15));
Assert(zeroPierce.Completed &&
       Math.Abs(zeroPierce.Events[^1].VirtualSeconds-0.15)<1e-10 &&
       !zeroPierce.CanStartMachine,
       "Zero virtual delay is represented without enabling machinery");

// Stage 3 multi-contour virtual pierce rehearsal: all episodes have their
// own local virtual time. No actual cutting time, travel, G-code or tool IO.
var multiPierceAttempts = new[]
{
    new PlasmaPierceBatchSimulator.Attempt("INNER-HOLE-1",
        new PlasmaPierceSimulator.Inputs(ArcOkAtSeconds:0.1)),
    new PlasmaPierceBatchSimulator.Attempt("INNER-HOLE-2",
        new PlasmaPierceSimulator.Inputs(ArcOkAtSeconds:0.2)),
    new PlasmaPierceBatchSimulator.Attempt("OUTER-BOUNDARY",
        new PlasmaPierceSimulator.Inputs(ArcOkAtSeconds:0.3))
};
var multiPiercePass = PlasmaPierceBatchSimulator.Rehearse(
    syntheticPlasmaProfile,multiPierceAttempts);
Assert(multiPiercePass.Completed && multiPiercePass.Failure is null &&
       multiPiercePass.Outcomes.Count==3 &&
       multiPiercePass.Outcomes.Select(x=>x.ContourId).SequenceEqual(
           new[]{"INNER-HOLE-1","INNER-HOLE-2","OUTER-BOUNDARY"}) &&
       multiPiercePass.Outcomes.All(x=>x.Result.Completed) &&
       !multiPiercePass.CanStartMachine &&
       !multiPiercePass.ProducesGCode &&
       !multiPiercePass.AllowsAutomaticResume,
       "Three ordered pierce rehearsals complete as separate virtual episodes only");
var multiPierceFailure = PlasmaPierceBatchSimulator.Rehearse(
    syntheticPlasmaProfile,
    new[]{
        multiPierceAttempts[0],
        new PlasmaPierceBatchSimulator.Attempt("INNER-HOLE-2",
            new PlasmaPierceSimulator.Inputs(double.PositiveInfinity)),
        multiPierceAttempts[2]
    });
Assert(!multiPierceFailure.Completed &&
       multiPierceFailure.Outcomes.Count==2 &&
       multiPierceFailure.Outcomes[0].Result.Completed &&
       !multiPierceFailure.Outcomes[1].Result.Completed &&
       multiPierceFailure.Failure!.Contains("INNER-HOLE-2") &&
       !multiPierceFailure.Outcomes.Any(x=>x.ContourId=="OUTER-BOUNDARY") &&
       !multiPierceFailure.AllowsAutomaticResume,
       "Second-contour arc timeout halts the whole virtual job before exterior");
var multiPierceLostArc = PlasmaPierceBatchSimulator.Rehearse(
    syntheticPlasmaProfile,
    new[]{
        multiPierceAttempts[0],
        new PlasmaPierceBatchSimulator.Attempt("INNER-HOLE-2",
            new PlasmaPierceSimulator.Inputs(0.1,ArcLostAtSeconds:0.4)),
        multiPierceAttempts[2]
    });
Assert(!multiPierceLostArc.Completed &&
       multiPierceLostArc.Outcomes.Count==2 &&
       multiPierceLostArc.Failure!.Contains("lost during pierce delay"),
       "Arc loss during second pierce forbids continuing the virtual sequence");
var multiPierceDuplicate = PlasmaPierceBatchSimulator.Rehearse(
    syntheticPlasmaProfile,
    new[]{multiPierceAttempts[0],multiPierceAttempts[0]});
Assert(!multiPierceDuplicate.Completed &&
       multiPierceDuplicate.Outcomes.Count==0 &&
       multiPierceDuplicate.Failure!.Contains("Duplicate"),
       "Duplicate contour names are rejected before simulation begins");
Assert(!PlasmaPierceBatchSimulator.Rehearse(
           syntheticPlasmaProfile,
           Array.Empty<PlasmaPierceBatchSimulator.Attempt>()).Completed &&
       !PlasmaPierceBatchSimulator.Rehearse(
           syntheticPlasmaProfile,
           Enumerable.Range(0,101).Select(i=>new PlasmaPierceBatchSimulator.Attempt(
               $"PART-{i}",new PlasmaPierceSimulator.Inputs(0.1))).ToArray()).Completed,
       "Virtual job rejects empty and unbounded pierce attempt counts");
var multiPierceInvalidProfile=PlasmaPierceBatchSimulator.Rehearse(
    syntheticPlasmaProfile with {OperatorConfirmed=false},multiPierceAttempts);
Assert(!multiPierceInvalidProfile.Completed &&
       multiPierceInvalidProfile.Outcomes.Count==1 &&
       !multiPierceInvalidProfile.AllowsAutomaticResume,
       "Unconfirmed process profile cannot advance to subsequent contour attempts");

// B2: a verified line-only plate can receive a symmetric 5mm corner
// chamfer without moving or losing a circular internal hole.
var chamferSource=Document(
    Closed("CHAMFER_PLATE",new Point2(0,0),new Point2(100,0),
        new Point2(100,80),new Point2(0,80)),
    new DxfCircle("CHAMFER_HOLE",new Point2(50,40),10));
var chamferRings=PreviewDxfExporter.ValidateDocument(chamferSource);
var chamferOriginal=PreviewContourTopology.Analyze(chamferRings);
var chamfered=PreviewChamferEditor.ChamferVertex(chamferRings,0,0,5);
var chamferTopology=PreviewContourTopology.Analyze(chamfered.Rings);
Assert(chamfered.IsValidForPreview && !chamfered.CanStartMachine &&
       chamferTopology.IsValid && chamferTopology.Rings.Count==2 &&
       chamfered.Rings[0].Segments.Count==5 &&
       chamfered.Rings[1].Segments.Count==chamferRings[1].Segments.Count &&
       Math.Abs(chamferTopology.NetAreaMm2-
           (chamferOriginal.NetAreaMm2-12.5))<1e-6,
       "A 5mm 90-degree chamfer cuts 12.5mm2 while preserving circular hole");
var chamferReopened=PreviewDxfRoundTripVerifier.Verify(
    chamfered.Rings,PreviewDxfExporter.Export(chamfered.Rings));
Assert(PreviewContourTopology.Analyze(chamferReopened).IsValid &&
       Math.Abs(PreviewContourTopology.Analyze(chamferReopened)
                    .NetAreaMm2-chamferTopology.NetAreaMm2)<1e-6,
       "Chamfered geometry passes exact DXF round trip");
foreach (var setback in new[]{-1d,0d,0.001,80d,100d,double.NaN,
                               double.PositiveInfinity})
{
    bool refused=false;
    try { PreviewChamferEditor.ChamferVertex(chamferRings,0,0,setback); }
    catch(FormatException) { refused=true; }
    Assert(refused,"Impossible chamfer setback must fail closed");
}
bool unsupportedChamferArc=false;
try { PreviewChamferEditor.ChamferVertex(chamferRings,1,0,5); }
catch(FormatException) { unsupportedChamferArc=true; }
Assert(unsupportedChamferArc,
       "Chamfer refuses circular ARC contours rather than flattening them");
Assert(chamferRings[0].Segments.Count==4 &&
       Math.Abs(PreviewContourTopology.Analyze(chamferRings).NetAreaMm2-
                chamferOriginal.NetAreaMm2)<1e-6,
       "Chamfer does not mutate original preview: Undo history can retain it");

// Stage 2 B2: exact tangent ARC fillet at the (0,0) convex corner of a
// 100x80 plate with a circular hole. 10mm fillet reduces material area by
// R^2*(1 - pi/4) and must preserve the complete inner hole.
var filletSource=Document(
    Closed("FILLET_PLATE",new Point2(0,0),new Point2(100,0),
        new Point2(100,80),new Point2(0,80)),
    new DxfCircle("FILLET_HOLE",new Point2(50,40),10));
var filletRings=PreviewDxfExporter.ValidateDocument(filletSource);
var filletBefore=PreviewContourTopology.Analyze(filletRings);
var filleted=PreviewCornerFilletEditor.FilletVertex(filletRings,0,0,10);
var filletAfter=PreviewContourTopology.Analyze(filleted.Rings);
var filletArcs=filleted.Rings[0].Segments.OfType<PreviewArc>().ToArray();
Assert(filleted.IsValidForPreview && !filleted.CanStartMachine &&
       filletAfter.IsValid && filletAfter.Rings.Count==2 &&
       filleted.Rings[0].Segments.Count==5 &&
       filletArcs.Length==1 &&
       Math.Abs(filletArcs[0].RadiusMm-10)<1e-7 &&
       Math.Abs(filletArcs[0].Center.X-10)<1e-7 &&
       Math.Abs(filletArcs[0].Center.Y-10)<1e-7 &&
       Math.Abs(filletArcs[0].SweepDegrees-90)<1e-7 &&
       Math.Abs(filletAfter.NetAreaMm2-
           (filletBefore.NetAreaMm2-100*(1-Math.PI/4)))<1e-5 &&
       filleted.Rings[1].Segments.Count==filletRings[1].Segments.Count,
       "Fillet builds true tangent quarter-circle, analytically changes area and keeps hole");
var filletDxf=PreviewDxfExporter.Export(filleted.Rings);
var filletReopened=PreviewDxfRoundTripVerifier.Verify(filleted.Rings,filletDxf);
Assert(PreviewContourTopology.Analyze(filletReopened).IsValid &&
       Math.Abs(PreviewContourTopology.Analyze(filletReopened).NetAreaMm2-
                filletAfter.NetAreaMm2)<1e-5,
       "Fillet retains exact analytic ARC and holes across DXF export and reimport");
foreach(var r in new[]{double.NaN,double.PositiveInfinity,-1d,0d,0.001d,80d,100d})
{
    bool rejected=false;
    try { PreviewCornerFilletEditor.FilletVertex(filletRings,0,0,r); }
    catch(FormatException) { rejected=true; }
    Assert(rejected,"Nonfinite or non-fitting fillet radius must fail closed");
}
bool filletOnCircleRejected=false;
try { PreviewCornerFilletEditor.FilletVertex(filletRings,1,0,10); }
catch(FormatException) { filletOnCircleRejected=true; }
Assert(filletOnCircleRejected,"Fillet refuses ARC rings rather than flattening curves");
Assert(filletRings[0].Segments.Count==4 &&
       Math.Abs(PreviewContourTopology.Analyze(filletRings).NetAreaMm2-
                filletBefore.NetAreaMm2)<1e-6,
       "Fillet leaves source DXF unchanged for Undo and failed operations");

// B2 concave fillet: U-shaped notch in a CCW plate. The tangent ARC at
// the inside notch corner is clockwise, adds R^2(1-pi/4) to material,
// and must neither move nor consume an unrelated round hole.
var notchSource=Document(
    Closed("NOTCH_PLATE",new Point2(0,0),new Point2(100,0),
        new Point2(100,100),new Point2(60,100),new Point2(60,40),
        new Point2(40,40),new Point2(40,100),new Point2(0,100)),
    new DxfCircle("NOTCH_HOLE",new Point2(20,20),5));
var notchPaths=PreviewDxfExporter.ValidateDocument(notchSource);
var notchBefore=PreviewContourTopology.Analyze(notchPaths);
Assert(notchBefore.IsValid && notchPaths.Count==2,
       "U-notch and independent circular hole form valid source topology");
var notchFillet=PreviewCornerFilletEditor.FilletVertex(notchPaths,0,4,10);
var notchAfter=PreviewContourTopology.Analyze(notchFillet.Rings);
var notchArc=notchFillet.Rings[0].Segments.OfType<PreviewArc>().Single();
Assert(notchFillet.IsValidForPreview && !notchFillet.CanStartMachine &&
       notchAfter.IsValid && notchAfter.Rings.Count==2 &&
       notchFillet.Rings[0].Segments.Count==9 &&
       Math.Abs(notchArc.Center.X-50)<1e-7 &&
       Math.Abs(notchArc.Center.Y-50)<1e-7 &&
       Math.Abs(notchArc.RadiusMm-10)<1e-7 &&
       Math.Abs(notchArc.SweepDegrees+90)<1e-7 &&
       Math.Abs(notchAfter.NetAreaMm2-
            (notchBefore.NetAreaMm2+100*(1-Math.PI/4)))<1e-5 &&
       notchFillet.Rings[1].Segments.Count==notchPaths[1].Segments.Count,
       "Concave inside corner becomes clockwise quarter-ARC and increases area");
var notchRoundtrip=PreviewDxfRoundTripVerifier.Verify(
    notchFillet.Rings,PreviewDxfExporter.Export(notchFillet.Rings));
Assert(PreviewContourTopology.Analyze(notchRoundtrip).IsValid &&
       Math.Abs(PreviewContourTopology.Analyze(notchRoundtrip).NetAreaMm2-
           notchAfter.NetAreaMm2)<1e-5,
       "Concave fillet survives exact DXF round-trip");
bool tooLargeNotchFilletRejected=false;
try { PreviewCornerFilletEditor.FilletVertex(notchPaths,0,4,21); }
catch(FormatException) { tooLargeNotchFilletRejected=true; }
Assert(tooLargeNotchFilletRejected,
       "Concave fillet exceeding the notch edge is rejected");
Assert(notchPaths[0].Segments.Count==8 &&
       Math.Abs(PreviewContourTopology.Analyze(notchPaths).NetAreaMm2-
           notchBefore.NetAreaMm2)<1e-6,
       "Concave edit never mutates original DXF source");

// B2: a second fillet can now be applied to an already curved LINE/ARC
// exterior provided its selected corner joins two LINE segments. The
// previous exact ARC must survive unchanged and the circular hole stay put.
var successiveFillet=PreviewCornerFilletEditor.FilletVertex(
    filleted.Rings,0,1,5);
var successiveTopo=PreviewContourTopology.Analyze(successiveFillet.Rings);
var successiveArcs=successiveFillet.Rings[0].Segments.OfType<PreviewArc>().ToArray();
Assert(successiveFillet.IsValidForPreview && !successiveFillet.CanStartMachine &&
       successiveTopo.IsValid &&
       successiveFillet.Rings[0].Segments.Count==6 &&
       successiveArcs.Length==2 &&
       successiveArcs.Any(a=>Math.Abs(a.Center.X-10)<1e-7 &&
                             Math.Abs(a.Center.Y-10)<1e-7 &&
                             Math.Abs(a.RadiusMm-10)<1e-7) &&
       successiveArcs.Any(a=>Math.Abs(a.Center.X-95)<1e-7 &&
                             Math.Abs(a.Center.Y-5)<1e-7 &&
                             Math.Abs(a.RadiusMm-5)<1e-7) &&
       Math.Abs(successiveTopo.NetAreaMm2-
           (filletAfter.NetAreaMm2-25*(1-Math.PI/4)))<1e-5 &&
       successiveFillet.Rings[1].Segments.Count==filleted.Rings[1].Segments.Count,
       "Fillet of a LINE corner in mixed LINE/ARC ring preserves existing arc and hole");
var successiveDxf=PreviewDxfExporter.Export(successiveFillet.Rings);
var successiveReopened=PreviewDxfRoundTripVerifier.Verify(
    successiveFillet.Rings,successiveDxf);
Assert(PreviewContourTopology.Analyze(successiveReopened).IsValid &&
       Math.Abs(PreviewContourTopology.Analyze(successiveReopened).NetAreaMm2-
           successiveTopo.NetAreaMm2)<1e-5,
       "Second fillet survives DXF export and import with two exact exterior arcs");
bool adjacentArcRefused=false;
try { PreviewCornerFilletEditor.FilletVertex(filleted.Rings,0,0,5); }
catch(FormatException) { adjacentArcRefused=true; }
Assert(adjacentArcRefused,
       "Fillet at an ARC/LINE junction is safely refused, not approximated");
Assert(filleted.Rings[0].Segments.Count==5 &&
       filleted.Rings[0].Segments.OfType<PreviewArc>().Count()==1,
       "Second fillet cannot mutate original DXF history snapshot");

// B2: exact tangent addition at a LINE -> clockwise ARC junction.
// All geometry is synthetic drafting-only and remains non-executable.
var lineArcBase=new PreviewPath(new PreviewSegment[]{
    new PreviewLine(new PreviewPoint(0,0),new PreviewPoint(100,0)),
    new PreviewArc(new PreviewPoint(120,0),20,180,-90),
    new PreviewLine(new PreviewPoint(120,20),new PreviewPoint(120,100)),
    new PreviewLine(new PreviewPoint(120,100),new PreviewPoint(0,100)),
    new PreviewLine(new PreviewPoint(0,100),new PreviewPoint(0,0))
},true);
var lineArcRings=new PreviewPath[]{lineArcBase,filletRings[1]};
var lineArcBefore=PreviewContourTopology.Analyze(lineArcRings);
Assert(lineArcBefore.IsValid,"LINE/ARC synthetic source with a hole is valid");
var tangentFillet=PreviewLineArcFilletEditor.FilletIncomingLine(
    lineArcRings,0,1,5);
var tangentTopology=PreviewContourTopology.Analyze(tangentFillet.Rings);
var tangentArcs=tangentFillet.Rings[0].Segments.OfType<PreviewArc>().ToArray();
Assert(tangentFillet.IsValidForPreview && !tangentFillet.CanStartMachine &&
       tangentTopology.IsValid && tangentFillet.Rings[0].Segments.Count==6 &&
       tangentArcs.Length==2 &&
       tangentArcs.Any(a=>Math.Abs(a.RadiusMm-5)<1e-6) &&
       tangentArcs.Any(a=>Math.Abs(a.RadiusMm-20)<1e-6) &&
       tangentFillet.Rings[1].Segments.Count==lineArcRings[1].Segments.Count,
       "Incoming LINE to clockwise ARC fillet retains source analytic ARC and hole");
var tangentRoundTrip=PreviewDxfRoundTripVerifier.Verify(
    tangentFillet.Rings,PreviewDxfExporter.Export(tangentFillet.Rings));
Assert(PreviewContourTopology.Analyze(tangentRoundTrip).IsValid &&
       Math.Abs(PreviewContourTopology.Analyze(tangentRoundTrip).NetAreaMm2-
           tangentTopology.NetAreaMm2)<1e-5,
       "New tangent LINE/ARC fillet passes exact DXF round-trip");
foreach(var invalid in new[]{double.NaN,double.PositiveInfinity,0d,-1d,1_000_001d})
{
    bool rejected=false;
    try { PreviewLineArcFilletEditor.FilletIncomingLine(lineArcRings,0,1,invalid); }
    catch(FormatException){ rejected=true; }
    Assert(rejected,"Invalid LINE/ARC fillet radius fails before geometry changes");
}
bool wrongArcIndexRejected=false;
try { PreviewLineArcFilletEditor.FilletIncomingLine(lineArcRings,0,2,5); }
catch(FormatException){ wrongArcIndexRejected=true; }
Assert(wrongArcIndexRejected,"LINE/ARC fillet refuses unsupported segment selection");
Assert(lineArcBase.Segments.Count==5,
       "LINE/ARC fillet preserves source preview for Undo");

// B2 ARC -> LINE is the exact reverse of an existing LINE -> ARC
// solution. Preserve arc geometry, ring topology and source for Undo.
PreviewSegment ReverseArcLineTestSegment(PreviewSegment segment) => segment switch
{
    PreviewLine line => new PreviewLine(line.End,line.Start),
    PreviewArc arc => new PreviewArc(arc.Center,arc.RadiusMm,
                                   arc.StartDegrees+arc.SweepDegrees,-arc.SweepDegrees),
    _ => throw new FormatException("Unsupported test segment.")
};
PreviewPath ReverseArcLineTestRing(PreviewPath path) =>
    new(path.Segments.Reverse().Select(ReverseArcLineTestSegment).ToArray(),true);
var reversedLineArcBase=ReverseArcLineTestRing(lineArcBase);
var arcLineRings=new PreviewPath[]{reversedLineArcBase,filletRings[1]};
var arcLineBefore=PreviewContourTopology.Analyze(arcLineRings);
Assert(arcLineBefore.IsValid &&
       reversedLineArcBase.Segments[3] is PreviewArc &&
       reversedLineArcBase.Segments[4] is PreviewLine,
       "Reversed synthetic contour has ARC immediately before selected LINE");
var arcLineFillet=PreviewLineArcFilletEditor.FilletOutgoingLine(
    arcLineRings,0,4,5);
var arcLineAfter=PreviewContourTopology.Analyze(arcLineFillet.Rings);
var arcLineArcs=arcLineFillet.Rings[0].Segments.OfType<PreviewArc>().ToArray();
Assert(arcLineFillet.IsValidForPreview && !arcLineFillet.CanStartMachine &&
       arcLineAfter.IsValid &&
       arcLineFillet.Rings[0].Segments.Count==6 &&
       arcLineArcs.Length==2 &&
       arcLineArcs.Any(a=>Math.Abs(a.RadiusMm-5)<1e-6) &&
       arcLineArcs.Any(a=>Math.Abs(a.RadiusMm-20)<1e-6) &&
       arcLineFillet.Rings[1].Segments.Count==arcLineRings[1].Segments.Count &&
       Math.Abs(arcLineAfter.NetAreaMm2-tangentTopology.NetAreaMm2)<1e-5,
       "ARC to LINE mirrors LINE to ARC tangent solution and preserves hole and net area");
var arcLineRoundtrip=PreviewDxfRoundTripVerifier.Verify(
    arcLineFillet.Rings,PreviewDxfExporter.Export(arcLineFillet.Rings));
Assert(PreviewContourTopology.Analyze(arcLineRoundtrip).IsValid &&
       Math.Abs(PreviewContourTopology.Analyze(arcLineRoundtrip).NetAreaMm2-
                arcLineAfter.NetAreaMm2)<1e-5,
       "ARC to LINE fillet survives exact DXF export and reimport");
foreach(var radius in new[]{double.NaN,double.PositiveInfinity,0d,-2d,1_000_001d})
{
    bool rejected=false;
    try { PreviewLineArcFilletEditor.FilletOutgoingLine(arcLineRings,0,4,radius); }
    catch(FormatException) { rejected=true; }
    Assert(rejected,"Invalid ARC/LINE radius must fail without modifying drawing");
}
bool wrongLineRejected=false;
try { PreviewLineArcFilletEditor.FilletOutgoingLine(arcLineRings,0,2,5); }
catch(FormatException) { wrongLineRejected=true; }
Assert(wrongLineRejected,"ARC/LINE solver refuses a segment not preceded by ARC");
Assert(arcLineRings[0].Segments.Count==5 &&
       Math.Abs(PreviewContourTopology.Analyze(arcLineRings).NetAreaMm2-
                arcLineBefore.NetAreaMm2)<1e-6,
       "ARC to LINE editor leaves source geometry intact for Undo");

// B2: two clockwise quarter-circle ARCs with a sharp 90-degree
// direction change at their shared endpoint. Fillet must be analytical,
// tangent in traversal direction, and leave a separate circular hole intact.
var twoArcProfile=new PreviewPath(new PreviewSegment[]{
    new PreviewLine(new PreviewPoint(0,0),new PreviewPoint(100,0)),
    new PreviewArc(new PreviewPoint(120,0),20,180,-90),
    new PreviewArc(new PreviewPoint(140,20),20,180,-90),
    new PreviewLine(new PreviewPoint(140,40),new PreviewPoint(140,100)),
    new PreviewLine(new PreviewPoint(140,100),new PreviewPoint(0,100)),
    new PreviewLine(new PreviewPoint(0,100),new PreviewPoint(0,0))
},true);
var arcArcRings=new PreviewPath[]{twoArcProfile,filletRings[1]};
var arcArcBefore=PreviewContourTopology.Analyze(arcArcRings);
Assert(arcArcBefore.IsValid && arcArcRings.Length==2,
       "Two quarter-circle ARC source with separate hole is topologically valid");
var arcArcResult=PreviewArcArcFilletEditor.Fillet(arcArcRings,0,2,5);
var arcArcAfter=PreviewContourTopology.Analyze(arcArcResult.Rings);
var arcArcSegments=arcArcResult.Rings[0].Segments.OfType<PreviewArc>().ToArray();
Assert(arcArcResult.IsValidForPreview && !arcArcResult.CanStartMachine &&
       arcArcAfter.IsValid && arcArcAfter.Rings.Count==2 &&
       arcArcResult.Rings[0].Segments.Count==7 &&
       arcArcSegments.Length==3 &&
       arcArcSegments.Any(a=>Math.Abs(a.RadiusMm-5)<1e-6) &&
       arcArcSegments.Count(a=>Math.Abs(a.RadiusMm-20)<1e-6)==2 &&
       arcArcResult.Rings[1].Segments.Count==arcArcRings[1].Segments.Count,
       "ARC/ARC tangent fillet retains both original curvature radii and hole");
var arcArcDxf=PreviewDxfExporter.Export(arcArcResult.Rings);
var arcArcVerified=PreviewDxfRoundTripVerifier.Verify(arcArcResult.Rings,arcArcDxf);
Assert(PreviewContourTopology.Analyze(arcArcVerified).IsValid &&
       Math.Abs(PreviewContourTopology.Analyze(arcArcVerified).NetAreaMm2-
                arcArcAfter.NetAreaMm2)<1e-5,
       "Analytic ARC/ARC fillet survives exact DXF export and round trip");
foreach(var invalidRadius in new[]{double.NaN,double.PositiveInfinity,0d,-1d,1_000_001d})
{
    bool rejected=false;
    try { PreviewArcArcFilletEditor.Fillet(arcArcRings,0,2,invalidRadius); }
    catch(FormatException){rejected=true;}
    Assert(rejected,"Invalid ARC/ARC tangent fillet radius must fail closed");
}
bool invalidArcArcSelection=false;
try { PreviewArcArcFilletEditor.Fillet(arcArcRings,0,3,5); }
catch(FormatException){invalidArcArcSelection=true;}
Assert(invalidArcArcSelection,"ARC/ARC solver refuses a LINE instead of adjacent ARC");
Assert(twoArcProfile.Segments.Count==6 &&
       Math.Abs(PreviewContourTopology.Analyze(arcArcRings).NetAreaMm2-
                arcArcBefore.NetAreaMm2)<1e-6,
       "ARC/ARC fillet never mutates original Undo snapshot");

// Stage 2 B2: one-shot horizontal/vertical geometric edge constraints.
var horizontalSource=Document(
    Closed("SKEW_BOTTOM",new Point2(0,0),new Point2(100,3),
           new Point2(100,100),new Point2(0,100)),
    new DxfCircle("AXIS_HOLE",new Point2(50,50),10));
var horizontalRings=PreviewDxfExporter.ValidateDocument(horizontalSource);
var beforeHorizontal=PreviewContourTopology.Analyze(horizontalRings);
var horizontalAligned=PreviewAxisConstraintEditor.AlignEdge(
    horizontalRings,0,0,horizontal:true);
var alignedHorizontalEdge=(PreviewLine)horizontalAligned.Rings[0].Segments[0];
var oldHorizontalEdge=(PreviewLine)horizontalRings[0].Segments[0];
var oldHorizontalLength=Math.Sqrt(
    Math.Pow(oldHorizontalEdge.End.X-oldHorizontalEdge.Start.X,2)+
    Math.Pow(oldHorizontalEdge.End.Y-oldHorizontalEdge.Start.Y,2));
Assert(horizontalAligned.IsValidForPreview && !horizontalAligned.CanStartMachine &&
       Math.Abs(alignedHorizontalEdge.End.Y-alignedHorizontalEdge.Start.Y)<1e-7 &&
       Math.Abs(alignedHorizontalEdge.End.X-oldHorizontalLength)<1e-7 &&
       PreviewContourTopology.Analyze(horizontalAligned.Rings).IsValid &&
       horizontalAligned.Rings[1].Segments.Count==horizontalRings[1].Segments.Count,
       "Horizontal constraint preserves length and circle hole topology");
PreviewDxfRoundTripVerifier.Verify(horizontalAligned.Rings,
    PreviewDxfExporter.Export(horizontalAligned.Rings));

var verticalSource=Document(
    Closed("SKEW_RIGHT",new Point2(0,0),new Point2(100,0),
           new Point2(103,100),new Point2(0,100)),
    new DxfCircle("AXIS_HOLE2",new Point2(50,50),10));
var verticalRings=PreviewDxfExporter.ValidateDocument(verticalSource);
var verticalAligned=PreviewAxisConstraintEditor.AlignEdge(
    verticalRings,0,1,horizontal:false);
var alignedVerticalEdge=(PreviewLine)verticalAligned.Rings[0].Segments[1];
var oldVerticalEdge=(PreviewLine)verticalRings[0].Segments[1];
var oldVerticalLength=Math.Sqrt(
    Math.Pow(oldVerticalEdge.End.X-oldVerticalEdge.Start.X,2)+
    Math.Pow(oldVerticalEdge.End.Y-oldVerticalEdge.Start.Y,2));
Assert(verticalAligned.IsValidForPreview && !verticalAligned.CanStartMachine &&
       Math.Abs(alignedVerticalEdge.End.X-alignedVerticalEdge.Start.X)<1e-7 &&
       Math.Abs(alignedVerticalEdge.End.Y-oldVerticalLength)<1e-7 &&
       PreviewContourTopology.Analyze(verticalAligned.Rings).IsValid &&
       verticalAligned.Rings[1].Segments.Count==verticalRings[1].Segments.Count,
       "Vertical constraint keeps edge length and internal hole unchanged");
PreviewDxfRoundTripVerifier.Verify(verticalAligned.Rings,
    PreviewDxfExporter.Export(verticalAligned.Rings));
Assert(Math.Abs(PreviewContourTopology.Analyze(horizontalRings).NetAreaMm2-
                beforeHorizontal.NetAreaMm2)<1e-6 &&
       Math.Abs(oldHorizontalEdge.End.Y-3)<1e-7 &&
       Math.Abs(oldVerticalEdge.End.X-103)<1e-7,
       "Constraint does not mutate source DXF preview / Undo snapshot");
bool axisArcRejected=false;
try { PreviewAxisConstraintEditor.AlignEdge(filletRings,1,0,true); }
catch(FormatException){axisArcRejected=true;}
Assert(axisArcRejected,"Axis constraint refuses ARC instead of distorting it");
bool axisIndexRejected=false;
try { PreviewAxisConstraintEditor.AlignEdge(verticalRings,0,99,false); }
catch(FormatException){axisIndexRejected=true;}
Assert(axisIndexRejected,"Axis constraint refuses nonexistent edge");

// Stage 2 B2: persistent axis rules follow the DXF Undo/Redo snapshot.
var pinnedSource=horizontalAligned.Rings;
var pinHorizontal=new PreviewAxisRule(0,0,true);
var pinnedRules=PreviewPersistentAxisConstraints.Add(
    pinnedSource,Array.Empty<PreviewAxisRule>(),pinHorizontal);
Assert(pinnedRules.Count==1 && pinnedRules[0]==pinHorizontal,
       "Already aligned edge can be pinned with an indexed axis relation");
var compatiblePinnedEdit=PreviewVertexEditor.MoveVertex(
    pinnedSource,0,1,new PreviewPoint(110,0));
PreviewPersistentAxisConstraints.RequireCompatibleEdit(
    pinnedSource,compatiblePinnedEdit.Rings,pinnedRules);
Assert(PreviewContourTopology.Analyze(compatiblePinnedEdit.Rings).IsValid,
       "Pinned horizontal edge accepts compatible vertex edits");
bool incompatiblePinnedRejected=false;
try
{
    var incompatible=PreviewVertexEditor.MoveVertex(
        pinnedSource,0,1,new PreviewPoint(110,8));
    PreviewPersistentAxisConstraints.RequireCompatibleEdit(
        pinnedSource,incompatible.Rings,pinnedRules);
}
catch(FormatException){incompatiblePinnedRejected=true;}
Assert(incompatiblePinnedRejected,
       "Pinned horizontal edge rejects an edit that changes Y coordinate");
bool opposingPinRejected=false;
try
{
    PreviewPersistentAxisConstraints.Add(
        pinnedSource,pinnedRules,new PreviewAxisRule(0,0,false));
}
catch(FormatException){opposingPinRejected=true;}
Assert(opposingPinRejected,"Contradictory horizontal and vertical rules are rejected");
var pinnedInitialDxf=DxfReader.Parse(PreviewDxfExporter.Export(pinnedSource));
var persistentHistory=new DxfPreviewHistory(pinnedInitialDxf);
Assert(persistentHistory.CurrentAxisRules.Count==0,
       "Fresh DXF session starts without inherited axis rules");
persistentHistory.Push(pinnedInitialDxf,pinnedRules);
var pinnedChangedDxf=DxfReader.Parse(
    PreviewDxfExporter.Export(compatiblePinnedEdit.Rings));
persistentHistory.Push(pinnedChangedDxf,pinnedRules);
Assert(persistentHistory.CurrentAxisRules.SequenceEqual(pinnedRules) &&
       persistentHistory.UndoCount==2,
       "Compatible DXF edit and axis rules share same history state");
persistentHistory.Undo();
Assert(persistentHistory.CurrentAxisRules.SequenceEqual(pinnedRules),
       "Undo of geometry retains rules from prior pinned state");
persistentHistory.Undo();
Assert(persistentHistory.CurrentAxisRules.Count==0,
       "Undo of rule registration restores unpinned state");
persistentHistory.Redo();
Assert(persistentHistory.CurrentAxisRules.SequenceEqual(pinnedRules),
       "Redo restores rule registration atomically");
var unpinnedRules=PreviewPersistentAxisConstraints.Remove(
    persistentHistory.CurrentAxisRules,pinHorizontal);
persistentHistory.Push(persistentHistory.Current,unpinnedRules);
Assert(persistentHistory.CurrentAxisRules.Count==0 &&
       !persistentHistory.CanRedo,
       "Rule removal creates a new history branch and discards stale redo");
var newSession=new DxfPreviewHistory(pinnedInitialDxf);
Assert(newSession.CurrentAxisRules.Count==0,
       "Opening another DXF does not leak old indexed constraints");
bool invalidPinRejected=false;
try
{
    PreviewPersistentAxisConstraints.Add(
        pinnedSource,pinnedRules,new PreviewAxisRule(1,0,true));
}
catch(FormatException){invalidPinRejected=true;}
Assert(invalidPinRejected,"Persistent rule refuses ARC-only hole");

// B2: bounded automatic single-vertex projection onto saved relations.
var autoProjected=PreviewPersistentAxisConstraints.MoveVertexConstrained(
    pinnedSource,0,1,new PreviewPoint(112,23),pinnedRules);
var projectedEdge=(PreviewLine)autoProjected.Rings[0].Segments[0];
Assert(autoProjected.IsValidForPreview && !autoProjected.CanStartMachine &&
       Math.Abs(projectedEdge.End.X-112)<1e-7 &&
       Math.Abs(projectedEdge.End.Y-projectedEdge.Start.Y)<1e-7 &&
       PreviewContourTopology.Analyze(autoProjected.Rings).IsValid &&
       autoProjected.Rings[1].Segments.Count==pinnedSource[1].Segments.Count,
       "Single vertex move projects requested point onto horizontal relation");
PreviewDxfRoundTripVerifier.Verify(autoProjected.Rings,
    PreviewDxfExporter.Export(autoProjected.Rings));
var constrainedRectangle=PreviewDxfExporter.ValidateDocument(Document(
    Closed("CONSTRAINT_RECT",new Point2(0,0),new Point2(100,0),
           new Point2(100,100),new Point2(0,100))));
var twoAxisRules=PreviewPersistentAxisConstraints.Add(
    constrainedRectangle,
    PreviewPersistentAxisConstraints.Add(
        constrainedRectangle,Array.Empty<PreviewAxisRule>(),
        new PreviewAxisRule(0,0,true)),
    new PreviewAxisRule(0,1,false));
var projectedCorner=PreviewPersistentAxisConstraints.MoveVertexConstrained(
    constrainedRectangle,0,1,new PreviewPoint(97,12),twoAxisRules);
var projectedCornerPoint=((PreviewLine)projectedCorner.Rings[0].Segments[1]).Start;
Assert(Math.Abs(projectedCornerPoint.X-100)<1e-7 &&
       Math.Abs(projectedCornerPoint.Y)<1e-7 &&
       PreviewContourTopology.Analyze(projectedCorner.Rings).IsValid,
       "Two orthogonal pinned edges keep the shared vertex fixed on both axes");
bool collapsedProjectionRejected=false;
try {
    PreviewPersistentAxisConstraints.MoveVertexConstrained(
        pinnedSource,0,1,new PreviewPoint(0,23),pinnedRules);
} catch(FormatException) {collapsedProjectionRejected=true;}
Assert(collapsedProjectionRejected,
       "Constraint projection cannot collapse an edge to zero length");
Assert(Math.Abs(((PreviewLine)pinnedSource[0].Segments[0]).End.X-
                 oldHorizontalLength)<1e-7,
       "Projection never mutates the source Undo snapshot");

// B2: propagation through the actual graph of retained axis constraints.
// Moving bottom right of the rectangle drives bottom left's Y and top
// right's X while leaving the unrelated top left vertex untouched.
var propagated=PreviewAxisPropagationEditor.MoveConnectedVertices(
    constrainedRectangle,0,1,new PreviewPoint(110,10),twoAxisRules);
var propagatedLines=propagated.Rings[0].Segments.Cast<PreviewLine>().ToArray();
var propagatedPoints=propagatedLines.Select(x=>x.Start).ToArray();
Assert(propagated.IsValidForPreview && !propagated.CanStartMachine &&
       Math.Abs(propagatedPoints[0].X-0)<1e-7 &&
       Math.Abs(propagatedPoints[0].Y-10)<1e-7 &&
       Math.Abs(propagatedPoints[1].X-110)<1e-7 &&
       Math.Abs(propagatedPoints[1].Y-10)<1e-7 &&
       Math.Abs(propagatedPoints[2].X-110)<1e-7 &&
       Math.Abs(propagatedPoints[2].Y-100)<1e-7 &&
       Math.Abs(propagatedPoints[3].X-0)<1e-7 &&
       Math.Abs(propagatedPoints[3].Y-100)<1e-7 &&
       PreviewContourTopology.Analyze(propagated.Rings).IsValid,
       "Axis propagation moves multiple vertices only along pinned coordinate graphs");
PreviewPersistentAxisConstraints.RequireCompatibleEdit(
    constrainedRectangle,propagated.Rings,twoAxisRules);
PreviewDxfRoundTripVerifier.Verify(propagated.Rings,
    PreviewDxfExporter.Export(propagated.Rings));
var propagatedWithHole=PreviewAxisPropagationEditor.MoveConnectedVertices(
    new PreviewPath[]{constrainedRectangle[0],horizontalRings[1]},
    0,1,new PreviewPoint(110,10),twoAxisRules);
Assert(PreviewContourTopology.Analyze(propagatedWithHole.Rings).IsValid &&
       propagatedWithHole.Rings[1].Segments.Count==
           horizontalRings[1].Segments.Count,
       "Multi-vertex propagation preserves separate circular hole");
bool rejectedCollapsedGraph=false;
try {
    PreviewAxisPropagationEditor.MoveConnectedVertices(
        constrainedRectangle,0,1,new PreviewPoint(0,0),twoAxisRules);
} catch(FormatException) {rejectedCollapsedGraph=true;}
Assert(rejectedCollapsedGraph,
       "Graph propagation rejects zero-width contour without modifying source");
Assert(Math.Abs(((PreviewLine)constrainedRectangle[0].Segments[0]).End.X-100)<1e-7 &&
       Math.Abs(((PreviewLine)constrainedRectangle[0].Segments[0]).End.Y)<1e-7,
       "Multi-vertex solver leaves original snapshot unchanged");

// Stage 2 B2: persistent edge length, one-vertex circle projection and
// atomic Undo/Redo state; existing axis rules still guard incompatible edits.
var lengthSource=PreviewDxfExporter.ValidateDocument(Document(
    Closed("LENGTH_PLATE",new Point2(0,0),new Point2(100,0),
           new Point2(100,100),new Point2(0,100)),
    new DxfCircle("LENGTH_HOLE",new Point2(50,50),10)));
var pinnedLength=PreviewPersistentLengthConstraints.Add(
    lengthSource,Array.Empty<PreviewLengthRule>(),0,0);
Assert(pinnedLength.Count==1 &&
       Math.Abs(pinnedLength[0].LengthMm-100)<1e-8,
       "Register exact measured length of selected LINE edge");
var projectedLength=PreviewPersistentLengthConstraints.MoveVertexOnPinnedLength(
    lengthSource,0,1,new PreviewPoint(80,-60),pinnedLength,
    Array.Empty<PreviewAxisRule>());
var movedEdge=(PreviewLine)projectedLength.Rings[0].Segments[0];
var movedLength=Math.Sqrt(Math.Pow(movedEdge.End.X-movedEdge.Start.X,2)+
                          Math.Pow(movedEdge.End.Y-movedEdge.Start.Y,2));
Assert(projectedLength.IsValidForPreview && !projectedLength.CanStartMachine &&
       Math.Abs(movedLength-100)<1e-7 &&
       Math.Abs(movedEdge.End.X-80)<1e-7 &&
       Math.Abs(movedEdge.End.Y+60)<1e-7 &&
       PreviewContourTopology.Analyze(projectedLength.Rings).IsValid &&
       projectedLength.Rings[1].Segments.Count==lengthSource[1].Segments.Count,
       "Pinned R100 edge follows requested ray while preserving hole and topology");
PreviewDxfRoundTripVerifier.Verify(projectedLength.Rings,
    PreviewDxfExporter.Export(projectedLength.Rings));
var projectedDifferent=PreviewPersistentLengthConstraints.MoveVertexOnPinnedLength(
    lengthSource,0,1,new PreviewPoint(100,-50),pinnedLength,
    Array.Empty<PreviewAxisRule>());
var differentEdge=(PreviewLine)projectedDifferent.Rings[0].Segments[0];
Assert(Math.Abs(Math.Sqrt(Math.Pow(differentEdge.End.X,2)+
                            Math.Pow(differentEdge.End.Y,2))-100)<1e-7,
       "Nontrivial requested vertex position is projected onto exact length circle");
var lengthAxis=PreviewPersistentAxisConstraints.Add(
    lengthSource,Array.Empty<PreviewAxisRule>(),new PreviewAxisRule(0,0,true));
bool lengthAxisConflict=false;
try {
    PreviewPersistentLengthConstraints.MoveVertexOnPinnedLength(
        lengthSource,0,1,new PreviewPoint(80,60),pinnedLength,lengthAxis);
} catch(FormatException){lengthAxisConflict=true;}
Assert(lengthAxisConflict,
       "Pinned length plus pinned horizontal axis cannot silently violate either");
// Two adjacent pinned lengths: calculate both circle intersections and
// select the branch closest to the requested point, without moving anchors.
var dualSource=PreviewDxfExporter.ValidateDocument(Document(
    Closed("DUAL_LENGTH",new Point2(0,0),new Point2(80,20),
           new Point2(120,100),new Point2(0,100)),
    new DxfCircle("DUAL_HOLE",new Point2(20,90),5)));
var firstDual=PreviewPersistentLengthConstraints.Add(
    dualSource,Array.Empty<PreviewLengthRule>(),0,0);
var dualLengths=PreviewPersistentLengthConstraints.Add(
    dualSource,firstDual,0,1);
var dualOriginal=PreviewPersistentLengthConstraints.MoveVertexOnPinnedLength(
    dualSource,0,1,new PreviewPoint(80,20),dualLengths,
    Array.Empty<PreviewAxisRule>());
var dualAlternative=PreviewPersistentLengthConstraints.MoveVertexOnPinnedLength(
    dualSource,0,1,new PreviewPoint(34,75),dualLengths,
    Array.Empty<PreviewAxisRule>());
var dualPoint=((PreviewLine)dualAlternative.Rings[0].Segments[1]).Start;
Assert(dualOriginal.IsValidForPreview && dualAlternative.IsValidForPreview &&
       !dualAlternative.CanStartMachine &&
       Math.Abs(dualPoint.X-80)>10 &&
       Math.Abs(dualPoint.Y-20)>10 &&
       PreviewContourTopology.Analyze(dualAlternative.Rings).IsValid &&
       dualAlternative.Rings[1].Segments.Count==dualSource[1].Segments.Count,
       "Two fixed lengths select the alternate valid circle intersection");
PreviewPersistentLengthConstraints.RequireCompatibleEdit(
    dualSource,dualAlternative.Rings,dualLengths);
PreviewDxfRoundTripVerifier.Verify(dualAlternative.Rings,
    PreviewDxfExporter.Export(dualAlternative.Rings));
var firstDualLine=(PreviewLine)dualAlternative.Rings[0].Segments[0];
var secondDualLine=(PreviewLine)dualAlternative.Rings[0].Segments[1];
Assert(Math.Abs(Math.Sqrt(Math.Pow(firstDualLine.End.X-firstDualLine.Start.X,2)+
                           Math.Pow(firstDualLine.End.Y-firstDualLine.Start.Y,2))-
                dualLengths[0].LengthMm)<1e-6 &&
       Math.Abs(Math.Sqrt(Math.Pow(secondDualLine.End.X-secondDualLine.Start.X,2)+
                           Math.Pow(secondDualLine.End.Y-secondDualLine.Start.Y,2))-
                dualLengths[1].LengthMm)<1e-6,
       "Both fixed lengths remain exact after circle-circle solution");
bool wrongDualAxisRejected=false;
try {
    var extraAxis=PreviewPersistentAxisConstraints.Add(
        dualSource,Array.Empty<PreviewAxisRule>(),new PreviewAxisRule(0,3,false));
    // Vertex 0 is on that axis, but vertex 1 is not: this unrelated axis
    // remains valid while both lengths are solved.
    PreviewPersistentLengthConstraints.MoveVertexOnPinnedLength(
        dualSource,0,1,new PreviewPoint(34,75),dualLengths,extraAxis);
} catch(FormatException){wrongDualAxisRejected=true;}
Assert(!wrongDualAxisRejected,
       "Unrelated pinned axis must not block dual-length intersection");

bool invalidLengthEdgeRejected=false;
try {PreviewPersistentLengthConstraints.Add(
    lengthSource,pinnedLength,1,0);}
catch(FormatException){invalidLengthEdgeRejected=true;}
Assert(invalidLengthEdgeRejected,
       "Cannot attach persistent length to a circular ARC-only hole");
var initialLengthDxf=DxfReader.Parse(PreviewDxfExporter.Export(lengthSource));
var lengthHistory=new DxfPreviewHistory(initialLengthDxf);
lengthHistory.Push(initialLengthDxf,Array.Empty<PreviewAxisRule>(),pinnedLength);
var changedLengthDxf=DxfReader.Parse(
    PreviewDxfExporter.Export(projectedDifferent.Rings));
lengthHistory.Push(changedLengthDxf,Array.Empty<PreviewAxisRule>(),pinnedLength);
Assert(lengthHistory.CurrentLengthRules.SequenceEqual(pinnedLength),
       "Committed geometry and saved length rule share one history state");
lengthHistory.Undo();
Assert(lengthHistory.CurrentLengthRules.SequenceEqual(pinnedLength),
       "Undo geometry retains pinned length from previous state");
lengthHistory.Undo();
Assert(lengthHistory.CurrentLengthRules.Count==0,
       "Undo pin restores state without length constraint");
lengthHistory.Redo();
Assert(lengthHistory.CurrentLengthRules.SequenceEqual(pinnedLength),
       "Redo pin restores exact constrained length");
var lengthUnpinned=PreviewPersistentLengthConstraints.Remove(pinnedLength,0,0);
lengthHistory.Push(lengthHistory.Current,Array.Empty<PreviewAxisRule>(),lengthUnpinned);
Assert(lengthHistory.CurrentLengthRules.Count==0 && !lengthHistory.CanRedo,
       "Removing length pin discards stale redo branch");
Assert(new DxfPreviewHistory(initialLengthDxf).CurrentLengthRules.Count==0 &&
       Math.Abs(((PreviewLine)lengthSource[0].Segments[0]).End.X-100)<1e-7,
       "New DXF session has no inherited length rules and original stays unchanged");

// Core CAD preview tolerance policy (not manufacturing precision).
var defaultPreviewPolicy = PreviewGeometryTolerancePolicy.Create();
Assert(defaultPreviewPolicy.JoinMm == 0.01 &&
       defaultPreviewPolicy.TopologyMm == 0.01,
       "Default core preview tolerances are explicit");
var strictPreviewPolicy = PreviewGeometryTolerancePolicy.Create(0.0001, 0.0002);
Assert(Math.Abs(strictPreviewPolicy.JoinMm - 0.0001) < 1e-12 &&
       Math.Abs(strictPreviewPolicy.TopologyMm - 0.0002) < 1e-12,
       "Independent core join and topology tolerances can be specified");
foreach (var invalid in new [] { double.NaN, double.PositiveInfinity,
                                 -1, 0, 1e-10, 1.001 })
{
    bool rejected = false;
    try { PreviewGeometryTolerancePolicy.Create(invalid, 0.01); }
    catch (ArgumentOutOfRangeException) { rejected = true; }
    Assert(rejected, "Invalid core join tolerance rejected");
    rejected = false;
    try { PreviewGeometryTolerancePolicy.Create(0.01, invalid); }
    catch (ArgumentOutOfRangeException) { rejected = true; }
    Assert(rejected, "Invalid core topology tolerance rejected");
}
var checkedContour = tangentFillet.Rings[0];
Assert(defaultPreviewPolicy.ValidateContour(checkedContour)
           .SequenceEqual(PreviewContourValidator.Validate(checkedContour, 0.01)),
       "Explicit tolerance policy delegates to the existing contour checker");
Assert(defaultPreviewPolicy.Analyze(tangentFillet.Rings).IsValid ==
       PreviewContourTopology.Analyze(tangentFillet.Rings, 0.01).IsValid,
       "Core tolerance policy preserves topology validity at default settings");
Assert(!defaultPreviewPolicy.Analyze(tangentFillet.Rings).CanStartMachine,
       "Preview tolerance configuration cannot authorize machine motion");
Assert(defaultPreviewPolicy.ValidateDrawing(tangentFillet.Rings).IsValid ==
       defaultPreviewPolicy.Analyze(tangentFillet.Rings).IsValid,
       "Full drawing check preserves default topology for existing geometry");
Assert(!defaultPreviewPolicy.ValidateDrawing(tangentFillet.Rings).CanStartMachine,
       "Full drawing validation never enables machine motion");
Assert(!defaultPreviewPolicy.ValidateDrawing(Array.Empty<PreviewPath>()).IsValid,
       "Drawing validation rejects empty input");
Assert(!defaultPreviewPolicy.ValidateDrawing(
           new PreviewPath[] { null! }).IsValid,
       "Drawing validation rejects null rings without throwing");

// Explicitly test that intersection precision changes a borderline LINE/LINE
// contact classification instead of merely storing a configuration number.
static PreviewPath PreviewSquare(double x0, double y0, double x1, double y1)
{
    var corners = new[] {
        new PreviewPoint(x0,y0), new PreviewPoint(x1,y0),
        new PreviewPoint(x1,y1), new PreviewPoint(x0,y1) };
    return new PreviewPath(Enumerable.Range(0,4)
        .Select(i => (PreviewSegment)new PreviewLine(
            corners[i], corners[(i+1)%4])).ToArray(), true);
}
var precisionLeft = PreviewSquare(0,0,10,10);
var precisionRight = PreviewSquare(10.00005,0,20.00005,10);
var preciseIntersections = PreviewGeometryTolerancePolicy.Create(
    0.01,0.01,1e-7);
var conservativeIntersections = PreviewGeometryTolerancePolicy.Create(
    0.01,0.01,1e-4);
Assert(preciseIntersections.ValidatePair(precisionLeft,precisionRight).Count==0,
       "Separated rectangles remain distinct under precise intersection tolerance");
Assert(conservativeIntersections.ValidatePair(precisionLeft,precisionRight).Count>0,
       "Conservative intersection tolerance rejects near-contact ambiguity");
Assert(preciseIntersections.IntersectionMm==1e-7 &&
       conservativeIntersections.IntersectionMm==1e-4,
       "Core intersection tolerance is explicitly configurable");
foreach(var invalidIntersection in new[]{
    -1d,0d,double.NaN,double.NegativeInfinity,1e-10,0.011 })
{
    bool rejected=false;
    try { PreviewGeometryTolerancePolicy.Create(0.01,0.01,invalidIntersection); }
    catch(ArgumentOutOfRangeException) { rejected=true; }
    Assert(rejected,"Unsafe analytic intersection tolerance rejected");
}

// Coincident circular sectors cross the 360-degree seam with a deliberately
// short overlapping ARC interval, shorter than 0.01 degree. The two sectors
// also meet at their centers; check the *overlap* diagnostic specifically.
static PreviewPath TestSector(double startDegrees,double sweepDegrees)
{
    var center = new PreviewPoint(0,0);
    static PreviewPoint At(double deg) =>
        new(Math.Cos(deg*Math.PI/180),Math.Sin(deg*Math.PI/180));
    return new PreviewPath([
        new PreviewArc(center,1,startDegrees,sweepDegrees),
        new PreviewLine(At(startDegrees+sweepDegrees),center),
        new PreviewLine(center,At(startDegrees))
    ],true);
}
var seamSector = TestSector(350,20);
var shortOverlapSector = TestSector(9.999,20);
var disjointSector = TestSector(10.001,20);
var seamOverlap = preciseIntersections.ValidatePair(seamSector,shortOverlapSector);
var seamDisjoint = preciseIntersections.ValidatePair(seamSector,disjointSector);
Assert(seamOverlap.Any(x=>x.Contains("Ambiguous coincident or overlapping",StringComparison.Ordinal)),
       "Short ARC overlap across 360-degree seam must be detected");
Assert(!seamDisjoint.Any(x=>x.Contains("Ambiguous coincident or overlapping",StringComparison.Ordinal)),
       "Nonoverlapping ARC sweeps must not be mistaken for coincident arcs");




// Optional independent-parser fixture export for CI. All source data
// comes from already verified CAD preview geometry; another implementation
// (ezdxf) independently parses and measures the serialized DXF entities.
var externalDxfDirectory=Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR");
if(!string.IsNullOrWhiteSpace(externalDxfDirectory))
{
    Directory.CreateDirectory(externalDxfDirectory);
    // Independent GEOS test: two disjoint plates, four nested material/void
    // levels in the first and a separate hole in the second. All boundaries
    // are simple LINE rectangles with a known elementary area oracle.
    var geosNestedDrawing=new PreviewPath[]
    {
        PreviewSquare(0,0,100,100),
        PreviewSquare(20,20,80,80),
        PreviewSquare(35,35,65,65),
        PreviewSquare(45,45,55,55),
        PreviewSquare(150,0,210,60),
        PreviewSquare(170,20,190,40)
    };
    Assert(PreviewGeometryTolerancePolicy.Create().ValidateDrawing(geosNestedDrawing).IsValid,
           "GEOS external multi-part nested fixture passes core preview");
    var externalSamples=new (string Name,IReadOnlyList<PreviewPath> Rings)[]
    {
        ("line_arc_tangent",tangentFillet.Rings),
        ("arc_arc_tangent",arcArcResult.Rings),
        ("two_pinned_lengths",dualAlternative.Rings),
        ("constrained_rectangle_with_hole",propagatedWithHole.Rings),
        ("two_parts_nested_island",geosNestedDrawing)
    };
    var manifest=new List<object>();
    foreach(var sample in externalSamples)
    {
        var name=sample.Name+".dxf";
        File.WriteAllText(Path.Combine(externalDxfDirectory,name),
                          PreviewDxfExporter.Export(sample.Rings));
        manifest.Add(new
        {
            file=name,
            lines=sample.Rings.Sum(r=>r.Segments.Count(x=>x is PreviewLine)),
            arcs=sample.Rings.Sum(r=>r.Segments.Count(x=>x is PreviewArc)),
            radii=sample.Rings.SelectMany(r=>r.Segments)
                .OfType<PreviewArc>().Select(a=>a.RadiusMm)
                .OrderBy(x=>x).ToArray(),
            perimeter=sample.Rings.Sum(r=>PreviewContourMetrics.Measure(r).PerimeterMm),
            // This fixture has one outer rectangle and one verified circular hole.
            // The external parser must independently recover that nesting.
            expected_rings=sample.Name=="constrained_rectangle_with_hole" ? (int?)2 :
                           sample.Name=="two_parts_nested_island" ? (int?)6 : null,
            expected_holes=sample.Name=="constrained_rectangle_with_hole" ? (int?)1 :
                           sample.Name=="two_parts_nested_island" ? (int?)3 : null
        });
    }
    File.WriteAllText(Path.Combine(externalDxfDirectory,"manifest.json"),
                      JsonSerializer.Serialize(manifest));
}

// B1.2: explicit session-scoped technological assignments must never edit
// imported endpoints, silently replace an accepted operation with an invalid
// one, or grant machine authorization.
var lineAssignments = new SheetLineAssignmentRegister();
var originalLineStart = new Point2(15, 35);
var originalLineEnd = new Point2(180, 35);
var openLineOperation = new SheetLineOperation(
    SheetOperationKind.OpenThroughCut, originalLineStart, originalLineEnd, 5, 5);
var assignedPreview = lineAssignments.Assign(
    0, originalLineStart, originalLineEnd, openLineOperation, new Sheet(200, 100));
Assert(assignedPreview.IsValid && !assignedPreview.CanGenerateMachineCommands
    && !lineAssignments.CanGenerateMachineCommands
    && lineAssignments.Count == 1,
    "Explicit DXF LINE assignment remains preview-only");
Assert(lineAssignments.TryGet(0, out var savedLineOperation)
    && savedLineOperation == openLineOperation,
    "DXF LINE assignment can be recovered within the editor session");
var tamperedOperation = openLineOperation with { End = new Point2(181, 35) };
Assert(!lineAssignments.Assign(
    0, originalLineStart, originalLineEnd, tamperedOperation,
    new Sheet(200, 100)).IsValid
    && lineAssignments.TryGet(0, out savedLineOperation)
    && savedLineOperation == openLineOperation,
    "Modified imported endpoints cannot silently replace an assignment");
var invalidInsetOperation = openLineOperation with { StartInsetMm = 200 };
Assert(!lineAssignments.Assign(
    0, originalLineStart, originalLineEnd, invalidInsetOperation,
    new Sheet(200, 100)).IsValid
    && lineAssignments.Count == 1,
    "Invalid line preview does not overwrite existing valid assignment");
Assert(!lineAssignments.Assign(
    -1, originalLineStart, originalLineEnd, openLineOperation,
    new Sheet(200, 100)).IsValid,
    "Negative imported line indices are rejected");
var bendLineOperation = openLineOperation with {
    Kind = SheetOperationKind.BendReference
};
Assert(lineAssignments.Assign(1, originalLineStart, originalLineEnd,
    bendLineOperation, new Sheet(200, 100)).IsValid
    && lineAssignments.Count == 2,
    "Distinct imported lines hold independent preview annotations");
Assert(lineAssignments.Remove(0) && !lineAssignments.TryGet(0, out _)
    && lineAssignments.Count == 1 && !lineAssignments.Remove(0),
    "Removing a line assignment leaves other lines intact");

// B1.2: a bend is functional intent, not an implicit prohibition of through cutting.
var bendNoCut = new SheetLineOperation(
    SheetOperationKind.BendReference, new Point2(10, 10), new Point2(90, 10),
    Processing: SheetLineProcessingMode.NoCut);
var bendThroughCut = bendNoCut with {
    Processing = SheetLineProcessingMode.ThroughCut
};
var bendPerforated = bendNoCut with {
    Processing = SheetLineProcessingMode.PerforatedThroughCut,
    CutLengthMm = 3, SkipLengthMm = 2
};
var bendSurface = bendNoCut with {
    Processing = SheetLineProcessingMode.SurfaceScore
};
var bendSheet = new Sheet(100, 100);
var bendNoCutPreview = SheetOperationPlanner.InspectOpenLine(bendNoCut, bendSheet);
var bendThroughPreview = SheetOperationPlanner.InspectOpenLine(bendThroughCut, bendSheet);
var bendPerforatedPreview = SheetOperationPlanner.InspectOpenLine(bendPerforated, bendSheet);
var bendSurfacePreview = SheetOperationPlanner.InspectOpenLine(bendSurface, bendSheet);
Assert(bendNoCutPreview.IsValid && bendNoCutPreview.Segments.All(x => !x.IsCut),
    "Bend location can be annotation only");
Assert(bendThroughPreview.IsValid && bendThroughPreview.Segments.Count == 1
    && bendThroughPreview.Segments.All(x => x.IsCut),
    "Bend intent can explicitly use full through-cut preview");
Assert(bendPerforatedPreview.IsValid
    && bendPerforatedPreview.Segments.Any(x => x.IsCut)
    && bendPerforatedPreview.Segments.Any(x => !x.IsCut),
    "Bend intent can explicitly use alternating cut and skip");
Assert(bendSurfacePreview.IsValid && bendSurfacePreview.Segments.All(x => !x.IsCut),
    "Surface score is not represented as a through cut");
Assert(!SheetOperationPlanner.InspectOpenLine(
    bendThroughCut with { CutLengthMm = 3 }, bendSheet).IsValid,
    "Cut/skip fields are invalid outside perforation treatment");
Assert(!SheetOperationPlanner.InspectOpenLine(
    bendNoCut with { Processing = (SheetLineProcessingMode)999 }, bendSheet).IsValid,
    "Unknown treatment fails closed");
Assert(!bendThroughPreview.CanGenerateMachineCommands
    && !bendPerforatedPreview.CanGenerateMachineCommands
    && !bendSurfacePreview.CanGenerateMachineCommands,
    "Processing previews never grant machine permission");

// Versioned, geometry-bound annotation sidecar: no silent transfer to a
// different DXF, no partial restore on corrupt input.
var sidecarLines = new DxfLine[]
{
    new("CUT_A", new Point2(15, 35), new Point2(180, 35)),
    new("BEND_B", new Point2(15, 55), new Point2(180, 55))
};
var sidecarSheet = new Sheet(200, 100);
var sourceAnnotations = new SheetLineAssignmentRegister();
var bendAnnotation = new SheetLineOperation(
    SheetOperationKind.BendReference, sidecarLines[1].Start,
    sidecarLines[1].End, 5, 5, 3, 2,
    SheetLineProcessingMode.PerforatedThroughCut);
Assert(sourceAnnotations.Assign(1, sidecarLines[1].Start,
    sidecarLines[1].End, bendAnnotation, sidecarSheet).IsValid,
    "Bend through-perforation can be assigned before persistence");
var sidecarJson = SheetLineAssignmentSidecar.Export(
    sidecarLines, sidecarSheet, sourceAnnotations);
var restoredAnnotations = new SheetLineAssignmentRegister();
SheetLineAssignmentSidecar.Restore(
    sidecarJson, sidecarLines, sidecarSheet, restoredAnnotations);
Assert(restoredAnnotations.Count == 1 &&
    restoredAnnotations.TryGet(1, out var restoredBend) &&
    restoredBend == bendAnnotation && !restoredAnnotations.CanGenerateMachineCommands,
    "Sidecar round-trip retains independent bend treatment but no machine access");
bool SidecarRejects(string json, IReadOnlyList<DxfLine> lines, Sheet sheet)
{
    try
    {
        SheetLineAssignmentSidecar.Restore(
            json, lines, sheet, restoredAnnotations);
        return false;
    }
    catch (FormatException) { return true; }
}
Assert(SidecarRejects(sidecarJson,
    [new DxfLine("CUT_A", sidecarLines[0].Start, sidecarLines[0].End),
     new DxfLine("OTHER", sidecarLines[1].Start, sidecarLines[1].End)],
    sidecarSheet), "Sidecar refuses changed DXF layer identity");
Assert(SidecarRejects(sidecarJson, sidecarLines, new Sheet(220, 100)),
    "Sidecar refuses changed sheet dimensions");
Assert(SidecarRejects("not-json", sidecarLines, sidecarSheet),
    "Sidecar refuses malformed JSON");
Assert(SidecarRejects(sidecarJson.Replace("\"Version\":3", "\"Version\":999"),
    sidecarLines, sidecarSheet), "Sidecar refuses unknown schema versions");
Assert(restoredAnnotations.Count == 1 &&
    restoredAnnotations.TryGet(1, out restoredBend) && restoredBend == bendAnnotation,
    "All failed sidecar restores retain prior accepted annotations");

// Version 1 files contain no U-shape assignments and remain readable.
var legacyLineSidecar = sidecarJson.Replace("\"Version\":3", "\"Version\":1");
SheetLineAssignmentSidecar.Restore(
    legacyLineSidecar, sidecarLines, sidecarSheet, restoredAnnotations);
Assert(restoredAnnotations.Count == 1 &&
    restoredAnnotations.TryGet(1, out restoredBend) && restoredBend == bendAnnotation,
    "Version 1 line-only annotation sidecars remain readable");

// B1.2-06: drafting presets are deterministic, validated, and never CAM.
var presetSheet = new Sheet(200, 100);
var presetStart = new Point2(15, 35);
var presetEnd = new Point2(180, 35);
foreach (var preset in Enum.GetValues<SheetLinePreset>())
{
    var operation = SheetLinePresetLibrary.Create(
        preset, presetStart, presetEnd, presetSheet);
    var presetPreview = SheetOperationPlanner.InspectOpenLine(operation, presetSheet);
    Assert(presetPreview.IsValid && !presetPreview.CanGenerateMachineCommands
        && operation.Start == presetStart && operation.End == presetEnd,
        "All open-line presets retain imported coordinates and preview-only gate");
}
var insetPreset = SheetLinePresetLibrary.Create(
    SheetLinePreset.InsetThroughCut, presetStart, presetEnd, presetSheet);
Assert(insetPreset.StartInsetMm == 5 && insetPreset.EndInsetMm == 5
    && insetPreset.Processing == SheetLineProcessingMode.ThroughCut,
    "Free-edge preset trims 5 mm at both endpoints without editing CAD");
var bendPerforationPreset = SheetLinePresetLibrary.Create(
    SheetLinePreset.BendAlternatingCutSkip, presetStart, presetEnd, presetSheet);
var bendPerforationSegments = SheetOperationPlanner.InspectOpenLine(
    bendPerforationPreset, presetSheet).Segments;
Assert(bendPerforationPreset.Kind == SheetOperationKind.BendReference
    && bendPerforationSegments.Any(x => x.IsCut)
    && bendPerforationSegments.Any(x => !x.IsCut),
    "Bend preset supports through-perforation with retained bridges");
bool RejectPreset(SheetLinePreset preset, Point2 start, Point2 end,
    double insetA = 5, double insetB = 5, double cutMm = 3, double skipMm = 2)
{
    try
    {
        SheetLinePresetLibrary.Create(
            preset, start, end, presetSheet, insetA, insetB, cutMm, skipMm);
        return false;
    }
    catch (FormatException) { return true; }
}
Assert(RejectPreset(SheetLinePreset.InsetThroughCut,
    presetStart, presetEnd, 100, 100),
    "Inset template refuses to erase entire line");
Assert(RejectPreset(SheetLinePreset.AlternatingCutSkip,
    presetStart, presetEnd, 5, 5, 0, 2),
    "Cut/skip template refuses zero-length cut");
Assert(RejectPreset(SheetLinePreset.BendAlternatingCutSkip,
    new Point2(-1, 0), presetEnd),
    "Bend-perforation template refuses endpoints outside sheet");
bool rejectedUnknownPreset = false;
try
{
    SheetLinePresetLibrary.Create(
        (SheetLinePreset)999, presetStart, presetEnd, presetSheet);
}
catch (ArgumentOutOfRangeException) { rejectedUnknownPreset = true; }
Assert(rejectedUnknownPreset, "Unknown preset ID fails closed");

// B1.2-06: U-shaped tab has 3 physical cut sides and a separately treated base.
var uSheet = new Sheet(200, 100);
var uNoCut = SheetUShapedPreset.Inspect(
    uSheet, 30, 20, 70, 40);
Assert(uNoCut.IsValid && uNoCut.Operations.Count == 4
    && uNoCut.Segments.Count == 4
    && uNoCut.Operations[3].Kind == SheetOperationKind.BendReference
    && uNoCut.Operations.Take(3).All(x =>
        x.Processing == SheetLineProcessingMode.ThroughCut)
    && !uNoCut.Segments[^1].IsCut && !uNoCut.CanGenerateMachineCommands,
    "U-shaped template retains separate noncut bend base");
var uThrough = SheetUShapedPreset.Inspect(
    uSheet, 30, 20, 70, 40, SheetLineProcessingMode.ThroughCut);
Assert(uThrough.IsValid && uThrough.Segments.All(x => x.IsCut)
    && !uThrough.CanGenerateMachineCommands,
    "U-shaped bend base may be marked as full through-cut preview");
var uSkip = SheetUShapedPreset.Inspect(
    uSheet, 30, 20, 70, 40,
    SheetLineProcessingMode.PerforatedThroughCut, 3, 2);
Assert(uSkip.IsValid && uSkip.Segments.Count > 4
    && uSkip.Segments.Any(x => !x.IsCut)
    && uSkip.Segments.Count(x => x.IsCut) > 3
    && !uSkip.CanGenerateMachineCommands,
    "U-shaped base may use alternating cuts and retained bridges");
Assert(!SheetUShapedPreset.Inspect(
    uSheet, 190, 20, 30, 40).IsValid,
    "U-shaped template rejects exceeding sheet bounds");
Assert(!SheetUShapedPreset.Inspect(
    uSheet, 10, 10, double.NaN, 20).IsValid,
    "U-shaped template rejects nonfinite dimensions");
Assert(!SheetUShapedPreset.Inspect(
    uSheet, 10, 10, 0, 20).IsValid,
    "U-shaped template rejects degenerate width");
Assert(!SheetUShapedPreset.Inspect(
    uSheet, 10, 10, 70, 20, SheetLineProcessingMode.AutoLegacy).IsValid,
    "U-shaped base requires explicit treatment");
Assert(!SheetUShapedPreset.Inspect(
    uSheet, 10, 10, 70, 20,
    SheetLineProcessingMode.PerforatedThroughCut, 0, 2).IsValid,
    "U-shaped base refuses invalid cut/skip settings");

// B1.2-06: versioned U-shaped annotation groups are bound to imported DXF
// geometry and survive the v2 sidecar round-trip without becoming machine CAM.
var uAnchorLines = new DxfLine[]
{
    new("U_BASE", new Point2(30, 20), new Point2(100, 20)),
    new("OTHER", new Point2(20, 80), new Point2(100, 80))
};
var uAnnotations = new SheetUShapeAssignmentRegister();
var uAssigned = new SheetUShapeAnnotation(
    0, 35, SheetLineProcessingMode.PerforatedThroughCut, 3, 2);
Assert(uAnnotations.Assign(uAssigned, uAnchorLines, uSheet).IsValid &&
    !uAnnotations.CanGenerateMachineCommands && uAnnotations.Count == 1,
    "U-shape group assigned to specific horizontal imported LINE");
var uSidecar = SheetLineAssignmentSidecar.Export(
    uAnchorLines, uSheet, new SheetLineAssignmentRegister(), uAnnotations);
var uRestored = new SheetUShapeAssignmentRegister();
var uRestoredLines = new SheetLineAssignmentRegister();
SheetLineAssignmentSidecar.Restore(
    uSidecar, uAnchorLines, uSheet, uRestoredLines, uRestored);
Assert(uRestored.Count == 1 && uRestored.TryGet(0, out var uSaved) &&
    uSaved == uAssigned && uRestoredLines.Count == 0,
    "U-shape persisted and restored alongside line assignments");
bool URejects(string text, IReadOnlyList<DxfLine> source)
{
    try
    {
        SheetLineAssignmentSidecar.Restore(
            text, source, uSheet, uRestoredLines, uRestored);
        return false;
    }
    catch (FormatException) { return true; }
}
Assert(URejects(uSidecar, [
    new DxfLine("CHANGED", uAnchorLines[0].Start, uAnchorLines[0].End),
    uAnchorLines[1]]), "U-shape sidecar rejects edited base layer");
Assert(URejects(uSidecar.Replace("\"HeightMm\":35", "\"HeightMm\":500"),
    uAnchorLines), "U-shape sidecar rejects group outside sheet");
Assert(uRestored.TryGet(0, out uSaved) && uSaved == uAssigned,
    "Invalid U-shape restore preserves prior annotations");
Assert(!uRestored.Assign(uAssigned with { HeightMm = 200 },
    uAnchorLines, uSheet).IsValid &&
    uRestored.TryGet(0, out uSaved) && uSaved == uAssigned,
    "Invalid U-shape edit never overwrites accepted group");
Assert(uRestored.Remove(0) && uRestored.Count == 0,
    "U-shape group can be independently removed");

// B1.2-07: an unclosed DXF LINE is an explicit-intent question,
// not a directive to auto-close the shape or fire a cutter.
var intentLines = new DxfLine[]
{
    new("OPEN_CUT", new Point2(15, 35), new Point2(180, 35)),
    new("BEND", new Point2(30, 20), new Point2(100, 20)),
    new("UNASSIGNED", new Point2(15, 70), new Point2(180, 70))
};
var intentSheet = new Sheet(200, 100);
var intentOperations = new SheetLineAssignmentRegister();
var intentGroups = new SheetUShapeAssignmentRegister();
var initialIntent = OpenGeometryIntentReview.Inspect(
    intentLines, intentSheet, intentOperations, intentGroups);
Assert(initialIntent.Count == 3 &&
    initialIntent.All(x => x.Status == OpenLineIntentStatus.NeedsReview &&
        x.DiagnosticCode == "GEO-3001" && !x.CanGenerateMachineCommands),
    "All raw open LINEs begin as unassigned, not automatically faulty contours");
var cutIntent = new SheetLineOperation(
    SheetOperationKind.OpenThroughCut, intentLines[0].Start,
    intentLines[0].End, Processing: SheetLineProcessingMode.ThroughCut);
Assert(intentOperations.Assign(
    0, intentLines[0].Start, intentLines[0].End,
    cutIntent, intentSheet).IsValid,
    "Open cut can be explicitly assigned");
Assert(intentGroups.Assign(
    new SheetUShapeAnnotation(1, 25, SheetLineProcessingMode.NoCut),
    intentLines, intentSheet).IsValid,
    "Bend base can carry an explicitly assigned U-group");
var inspectedIntent = OpenGeometryIntentReview.Inspect(
    intentLines, intentSheet, intentOperations, intentGroups);
Assert(inspectedIntent[0].Status == OpenLineIntentStatus.AssignedPreview &&
    inspectedIntent[1].Status == OpenLineIntentStatus.AssignedPreview &&
    inspectedIntent[2].Status == OpenLineIntentStatus.NeedsReview &&
    inspectedIntent[2].DiagnosticCode == "GEO-3001",
    "Diagnostics distinguish explicit open cut, U-shaped group and unresolved geometry");
Assert(intentGroups.Count == 1 && intentOperations.Count == 1 &&
    inspectedIntent.All(x => !x.CanGenerateMachineCommands),
    "Diagnostic inspection is read-only and never authorises machine paths");
var changedIntent = new DxfLine[]
{
    new("OPEN_CUT", new Point2(15, 35), new Point2(179, 35)),
    intentLines[1], intentLines[2]
};
var alteredReview = OpenGeometryIntentReview.Inspect(
    changedIntent, intentSheet, intentOperations, intentGroups);
Assert(alteredReview[0].Status == OpenLineIntentStatus.InvalidAssignment &&
    alteredReview[0].DiagnosticCode == "GEO-3099",
    "Changed imported geometry invalidates an existing line operation");
Assert(DxfDiagnosticCatalog.ByCode("GEO-3001").AdviceRu.Contains(
    "технологических линий", StringComparison.Ordinal),
    "Open geometry guidance references current assignment interface");

// B1.2-03: continuous processing over an ordered open DXF LINE chain.
var chainSheet = new Sheet(200, 100);
var rightAngleChain = new Point2[]
{
    new(10, 20), new(60, 20), new(60, 70)
};
var chainCutPreview = SheetOpenChainPlanner.Inspect(
    rightAngleChain, chainSheet, SheetOperationKind.OpenThroughCut,
    SheetLineProcessingMode.ThroughCut, 5, 10);
Assert(chainCutPreview.IsValid && chainCutPreview.Segments.Count == 2
    && chainCutPreview.Segments.All(s => s.IsCut)
    && chainCutPreview.Segments[0].Start == new Point2(15, 20)
    && chainCutPreview.Segments[^1].End == new Point2(60, 60)
    && !chainCutPreview.CanGenerateMachineCommands,
    "End insets work over the entire two-segment open chain");
var chainSkipPreview = SheetOpenChainPlanner.Inspect(
    rightAngleChain, chainSheet, SheetOperationKind.BendReference,
    SheetLineProcessingMode.PerforatedThroughCut, 0, 0, 30, 10);
Assert(chainSkipPreview.IsValid
    && chainSkipPreview.Segments.Any(s => s.IsCut)
    && chainSkipPreview.Segments.Any(s => !s.IsCut)
    && chainSkipPreview.Segments.Any(s =>
        s.Start == new Point2(60, 20) || s.End == new Point2(60, 20)),
    "Cut/skip phase is preserved across a 90 degree corner");
Assert(!SheetOpenChainPlanner.Inspect(
    [new Point2(10, 20), new Point2(60, 20), new Point2(10, 20)],
    chainSheet, SheetOperationKind.OpenThroughCut,
    SheetLineProcessingMode.ThroughCut).IsValid,
    "Closed chain rejected as intentional open path");
Assert(!SheetOpenChainPlanner.Inspect(
    [new Point2(10, 20), new Point2(10, 20)],
    chainSheet, SheetOperationKind.OpenThroughCut,
    SheetLineProcessingMode.ThroughCut).IsValid,
    "Degenerate open segment rejected");
Assert(!SheetOpenChainPlanner.Inspect(
    [new Point2(-1, 20), new Point2(10, 20)],
    chainSheet, SheetOperationKind.OpenThroughCut,
    SheetLineProcessingMode.ThroughCut).IsValid,
    "Out-of-bounds chain rejected");
Assert(!SheetOpenChainPlanner.Inspect(
    rightAngleChain, chainSheet, SheetOperationKind.OpenThroughCut,
    SheetLineProcessingMode.AutoLegacy).IsValid,
    "Chain requires explicit processing, not a guessed DXF linetype");
Assert(!SheetOpenChainPlanner.Inspect(
    rightAngleChain, chainSheet, SheetOperationKind.PerforatedCut,
    SheetLineProcessingMode.PerforatedThroughCut, 0, 0, 0, 2).IsValid,
    "Chain rejects zero cut length");
Assert(!SheetOpenChainPlanner.Inspect(
    rightAngleChain, chainSheet, SheetOperationKind.OpenThroughCut,
    SheetLineProcessingMode.ThroughCut, 100, 1).IsValid,
    "Chain refuses insets that erase entire path");

// B1.2-03: exact connectivity, deterministic path ordering, safe ambiguity refusal.
var connectedLines = new DxfLine[]
{
    new("SLOT", new Point2(60, 20), new Point2(60, 70)),
    new("SLOT", new Point2(10, 20), new Point2(60, 20)),
    new("OTHER", new Point2(60, 20), new Point2(100, 20))
};
var builtChain = DxfOpenLineChainBuilder.Build(connectedLines, 0);
Assert(builtChain.IsValid && builtChain.SourceIndices.SequenceEqual([1, 0])
    && builtChain.Vertices.SequenceEqual(rightAngleChain)
    && !builtChain.CanGenerateMachineCommands,
    "Selected LINE collects only exact connected same-layer path in stable order");
var chainFromImport = SheetOpenChainPlanner.Inspect(
    builtChain.Vertices, chainSheet, SheetOperationKind.PerforatedCut,
    SheetLineProcessingMode.PerforatedThroughCut, 5, 5, 3, 2);
Assert(chainFromImport.IsValid && chainFromImport.Segments.Any(s => !s.IsCut),
    "Imported DXF LINE chain can form continuous Cut/Skip preview");
Assert(!DxfOpenLineChainBuilder.Build(
    [connectedLines[0], connectedLines[1],
     new DxfLine("SLOT", new Point2(60, 20), new Point2(80, 20))],
    0).IsValid, "Three-way branch must never be auto-joined");
Assert(!DxfOpenLineChainBuilder.Build(
    [connectedLines[0], connectedLines[0]], 0).IsValid,
    "Duplicate DXF lines must not create an ambiguous chain");
Assert(!DxfOpenLineChainBuilder.Build(
    [new DxfLine("SLOT", new Point2(0, 0), new Point2(10, 0)),
     new DxfLine("SLOT", new Point2(10, 0), new Point2(0, 10)),
     new DxfLine("SLOT", new Point2(0, 10), new Point2(0, 0))],
    0).IsValid, "Closed contour is not an open technological chain");
Assert(!DxfOpenLineChainBuilder.Build(connectedLines, -1).IsValid,
    "Invalid DXF LINE index fails closed");

// Reversal changes the declared start/end of the open DXF chain.
var reversedChain = DxfOpenLineChainBuilder.Build(connectedLines, 0, true);
Assert(reversedChain.IsValid &&
    reversedChain.SourceIndices.SequenceEqual([0, 1]) &&
    reversedChain.Vertices.SequenceEqual(rightAngleChain.Reverse()),
    "Explicit reverse direction reverses ordered source LINEs and vertices");
var chainFirstSkip = SheetOpenChainPlanner.Inspect(
    rightAngleChain, chainSheet, SheetOperationKind.PerforatedCut,
    SheetLineProcessingMode.PerforatedThroughCut,
    0, 0, 3, 2, startWithCut: false);
Assert(chainFirstSkip.IsValid && chainFirstSkip.Segments.Count >= 2 &&
    !chainFirstSkip.Segments[0].IsCut &&
    chainFirstSkip.Segments[1].IsCut &&
    !chainFirstSkip.CanGenerateMachineCommands,
    "Perforation may explicitly start with a retained bridge instead of a cut");
var reversedInsetPreview = SheetOpenChainPlanner.Inspect(
    reversedChain.Vertices, chainSheet, SheetOperationKind.OpenThroughCut,
    SheetLineProcessingMode.ThroughCut, 5, 10);
Assert(reversedInsetPreview.IsValid &&
    reversedInsetPreview.Segments[0].Start == new Point2(60, 65) &&
    reversedInsetPreview.Segments[^1].End == new Point2(20, 20),
    "Reversing chain changes where start and end insets are applied");

// B1.2: sidecar v3 preserves connected LINE groups and refuses stale/ambiguous geometry.
var chainImported = new DxfLine[]
{
    new("SLOT", new Point2(60, 20), new Point2(60, 70)),
    new("SLOT", new Point2(10, 20), new Point2(60, 20)),
    new("UNRELATED", new Point2(15, 80), new Point2(30, 80))
};
var chainRegistry = new SheetChainAssignmentRegister();
var chainAnnotation = new SheetChainAnnotation(
    0, true, SheetOperationKind.BendReference,
    SheetLineProcessingMode.PerforatedThroughCut,
    5, 5, 3, 2, false);
Assert(chainRegistry.Assign(chainAnnotation, chainImported, chainSheet).IsValid
    && chainRegistry.Count == 1 && !chainRegistry.CanGenerateMachineCommands,
    "A reversible multi-LINE Cut/Skip annotation can be assigned");
var chainJson = SheetLineAssignmentSidecar.Export(
    chainImported, chainSheet, new SheetLineAssignmentRegister(),
    new SheetUShapeAssignmentRegister(), chainRegistry);
Assert(chainJson.Contains("\"Version\":3") &&
    chainJson.Contains("\"Chains\""),
    "V3 sidecar serializes complete chain assignment");
var chainRestored = new SheetChainAssignmentRegister();
SheetLineAssignmentSidecar.Restore(
    chainJson, chainImported, chainSheet, new SheetLineAssignmentRegister(),
    new SheetUShapeAssignmentRegister(), chainRestored);
Assert(chainRestored.TryGet(0, out var recoveredChain) &&
    recoveredChain == chainAnnotation,
    "Round-trip keeps direction, start phase, insets and source identity");
bool RejectChainRestore(string json, IReadOnlyList<DxfLine> source,
    SheetChainAssignmentRegister? receiver)
{
    try
    {
        SheetLineAssignmentSidecar.Restore(json, source, chainSheet,
            new SheetLineAssignmentRegister(),
            new SheetUShapeAssignmentRegister(), receiver);
        return false;
    }
    catch (FormatException) { return true; }
}
Assert(RejectChainRestore(chainJson, chainImported, null),
    "Legacy loader rejects group instead of silently dropping it");
Assert(RejectChainRestore(chainJson,
    [chainImported[0],
     new DxfLine("SLOT", new Point2(10, 21), new Point2(60, 20)),
     chainImported[2]], chainRestored),
    "Changing one imported LINE rejects old sidecar");
Assert(RejectChainRestore(
    chainJson.Replace("\"StartInsetMm\":5", "\"StartInsetMm\":9999"),
    chainImported, chainRestored),
    "Invalid chain insets reject entire sidecar");
Assert(chainRestored.TryGet(0, out recoveredChain) &&
    recoveredChain == chainAnnotation,
    "Failed restores preserve previous accepted chain annotations");
var sameComponentAlternate = chainAnnotation with { SelectedLineIndex = 1 };
Assert(!chainRegistry.Assign(sameComponentAlternate, chainImported, chainSheet).IsValid &&
    chainRegistry.Count == 1,
    "Duplicate assignment of the same connected chain is refused");
var priorV2 = chainJson.Replace("\"Version\":3", "\"Version\":2");
Assert(RejectChainRestore(priorV2, chainImported, chainRestored),
    "A legacy version cannot silently contain v3 chain technology");

// Open-intent diagnostics recognise all members of an assigned chain,
 // including ambiguous overlapping per-line operations.
var chainReviewLines = new SheetLineAssignmentRegister();
var chainReview = OpenGeometryIntentReview.Inspect(
    chainImported, chainSheet, chainReviewLines, null, chainRegistry);
Assert(chainReview[0].Status == OpenLineIntentStatus.AssignedPreview
    && chainReview[1].Status == OpenLineIntentStatus.AssignedPreview
    && chainReview[2].Status == OpenLineIntentStatus.NeedsReview,
    "Diagnostics report both imported LINEs covered by one chain");
var overlappingLine = new SheetLineOperation(
    SheetOperationKind.OpenThroughCut,
    chainImported[0].Start, chainImported[0].End,
    Processing: SheetLineProcessingMode.ThroughCut);
Assert(chainReviewLines.Assign(0, chainImported[0].Start,
    chainImported[0].End, overlappingLine, chainSheet).IsValid,
    "Independent legacy single-line registry can have an overlap");
var overlapReview = OpenGeometryIntentReview.Inspect(
    chainImported, chainSheet, chainReviewLines, null, chainRegistry);
Assert(overlapReview[0].Status == OpenLineIntentStatus.InvalidAssignment
    && overlapReview[0].DiagnosticCode == "GEO-3099",
    "Diagnostic explicitly flags double treatment of one DXF LINE");

// V3 export must reject contradictory technology on the same physical DXF LINE.
var conflictingLineAssignments = new SheetLineAssignmentRegister();
var collisionLine = new SheetLineOperation(
    SheetOperationKind.OpenThroughCut,
    chainImported[0].Start, chainImported[0].End,
    Processing: SheetLineProcessingMode.ThroughCut);
Assert(conflictingLineAssignments.Assign(
    0, chainImported[0].Start, chainImported[0].End,
    collisionLine, chainSheet).IsValid, "Independent LINE operation can be staged");
bool rejectedOverlapExport = false;
try
{
    SheetLineAssignmentSidecar.Export(
        chainImported, chainSheet, conflictingLineAssignments,
        new SheetUShapeAssignmentRegister(), chainRegistry);
}
catch (FormatException) { rejectedOverlapExport = true; }
Assert(rejectedOverlapExport,
    "V3 sidecar refuses a chain plus separate operation on its DXF member");
var legacyUJson = uSidecar.Replace("\"Version\":3", "\"Version\":2");
var restoredV2U = new SheetUShapeAssignmentRegister();
SheetLineAssignmentSidecar.Restore(
    legacyUJson, uAnchorLines, uSheet,
    new SheetLineAssignmentRegister(), restoredV2U);
Assert(restoredV2U.Count == 1 &&
    restoredV2U.TryGet(0, out var restoredV2UAnnotation) &&
    restoredV2UAnnotation == uAssigned,
    "V2 sidecar with U-shaped operations remains readable under V3");

// B1.2: an open chain need not be closed to be intentional, but crossing,
// retracing and T-contact are ambiguous and must block preview/persistence.
var crossingVertices = new Point2[]
{
    new(10, 10), new(90, 90), new(10, 90), new(90, 10)
};
Assert(OpenChainIntersectionCheck.Inspect(crossingVertices).Count > 0 &&
    !SheetOpenChainPlanner.Inspect(crossingVertices, chainSheet,
        SheetOperationKind.OpenThroughCut,
        SheetLineProcessingMode.ThroughCut).IsValid,
    "Interior crossing of non-neighboring open edges blocks technology");
var touchingVertices = new Point2[]
{
    new(10, 10), new(90, 10), new(90, 90), new(50, 10)
};
Assert(OpenChainIntersectionCheck.Inspect(touchingVertices).Count > 0,
    "A later endpoint landing on an earlier segment is a T-contact");
var retracedVertices = new Point2[]
{
    new(10, 10), new(90, 10), new(50, 10)
};
Assert(OpenChainIntersectionCheck.Inspect(retracedVertices).Count > 0,
    "Immediate retrace at an adjacent joint is not a valid open path");
var forwardCollinear = new Point2[]
{
    new(10, 10), new(60, 10), new(90, 10)
};
Assert(OpenChainIntersectionCheck.Inspect(forwardCollinear).Count == 0 &&
    SheetOpenChainPlanner.Inspect(forwardCollinear, chainSheet,
        SheetOperationKind.OpenThroughCut,
        SheetLineProcessingMode.ThroughCut).IsValid,
    "Forward collinear adjacent edges are legitimate open geometry");
Assert(OpenChainIntersectionCheck.Inspect(rightAngleChain).Count == 0,
    "A normal connected right-angle open path is not a defect");
var crossingImported = new DxfLine[]
{
    new("CUT", crossingVertices[0], crossingVertices[1]),
    new("CUT", crossingVertices[1], crossingVertices[2]),
    new("CUT", crossingVertices[2], crossingVertices[3])
};
Assert(!DxfOpenLineChainBuilder.Build(crossingImported, 0).IsValid,
    "Imported LINE chain rejects mid-segment crossings, not just branches");
var crossingRegistry = new SheetChainAssignmentRegister();
Assert(!crossingRegistry.Assign(
    new SheetChainAnnotation(0, false, SheetOperationKind.OpenThroughCut,
        SheetLineProcessingMode.ThroughCut),
    crossingImported, chainSheet).IsValid && crossingRegistry.Count == 0,
    "An invalid crossing cannot be stored as a saved chain");

// B1: display-only inspection of exact DXF ARC and open bulged LWPOLYLINE.
var curvedSheet = new Sheet(200, 120);
var curvedArc = new DxfArc("CURVES", new Point2(60, 50), 20, 0, 90);
var arcDisplay = DxfOpenCurveInspector.Inspect(curvedArc, curvedSheet);
Assert(arcDisplay.IsValid && arcDisplay.DisplayVertices.Count > 2 &&
    Math.Abs(arcDisplay.SourceLengthMm - 10 * Math.PI) < 1e-8 &&
    !arcDisplay.CanGenerateMachineCommands,
    "ARC length remains analytic; sampled chords are display only");
var positiveBulge = new DxfBulgedPolyline(
    "CURVES", [new Point2(20, 20), new Point2(60, 20)],
    [1d, 0d], false);
var bulgeDisplay = DxfOpenCurveInspector.Inspect(
    positiveBulge, curvedSheet);
Assert(bulgeDisplay.IsValid && bulgeDisplay.DisplayVertices.Count > 3 &&
    Math.Abs(bulgeDisplay.SourceLengthMm - 20 * Math.PI) < 1e-8,
    "Positive semicircle bulge uses analytic arc length");
var negativeBulge = positiveBulge with { Bulges = [-1d, 0d] };
Assert(DxfOpenCurveInspector.Inspect(negativeBulge, curvedSheet).IsValid,
    "Negative bulge supports opposite sweep");
var mixedBulge = new DxfBulgedPolyline("CURVES",
    [new Point2(20, 30), new Point2(60, 30),
     new Point2(90, 30)], [0d, 0.5d, 0d], false);
Assert(DxfOpenCurveInspector.Inspect(mixedBulge, curvedSheet).IsValid,
    "Mixed straight and curved open polylines preview without cutting");
Assert(!DxfOpenCurveInspector.Inspect(
    new DxfArc("CURVES", new Point2(190, 90), 30, 0, 90),
    curvedSheet).IsValid,
    "Curved preview rejects points outside sheet bounds");
Assert(!DxfOpenCurveInspector.Inspect(
    new DxfArc("CURVES", new Point2(50, 50), 10, 0, 0),
    curvedSheet).IsValid,
    "Ambiguous zero/full sweep ARC refused");
Assert(!DxfOpenCurveInspector.Inspect(
    positiveBulge with { Closed = true }, curvedSheet).IsValid,
    "Closed bulged contour is not an open-curve operation");
Assert(!DxfOpenCurveInspector.Inspect(
    curvedArc, curvedSheet, maximumChordErrorMm: 0).IsValid,
    "Invalid display tolerance refused");
Assert(!DxfOpenCurveInspector.Inspect(
    new DxfArc("CURVES", new Point2(60, 50), 10000, 0, 359),
    new Sheet(30000, 30000), maximumChordErrorMm: 0.001).IsValid,
    "Unbounded display sampling is refused instead of overallocating");

// B1: actual ASCII DXF import, not only synthetic geometry records.
var importedCurves = DxfReader.Parse(
    "0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n" +
    "0\nSECTION\n2\nENTITIES\n" +
    "0\nARC\n8\nCURVES\n10\n60\n20\n50\n40\n20\n50\n0\n51\n90\n" +
    "0\nLWPOLYLINE\n8\nCURVES\n90\n2\n70\n0\n" +
    "10\n20\n20\n20\n42\n1\n10\n60\n20\n20\n" +
    "0\nENDSEC\n0\nEOF\n");
Assert(importedCurves.InsUnits == 4 &&
    importedCurves.Shapes.Count == 2 &&
    importedCurves.Shapes[0] is DxfArc &&
    importedCurves.Shapes[1] is DxfBulgedPolyline &&
    importedCurves.Shapes.All(shape =>
        DxfOpenCurveInspector.Inspect(shape, curvedSheet).IsValid),
    "Real DXF ARC and bulged LWPOLYLINE import to separate safe curved previews");

// B1: mixed open LINE/ARC topology retains exact arcs, never CAM commands.
var mixedOpenSheet = new Sheet(200, 130);
var mixedOpenShapes = new DxfShape[]
{
    new DxfLine("MIXED", new Point2(20, 40), new Point2(60, 40)),
    new DxfArc("MIXED", new Point2(60, 60), 20, 270, 0),
    new DxfLine("MIXED", new Point2(80, 60), new Point2(80, 110)),
    new DxfLine("OTHER", new Point2(80, 60), new Point2(130, 60))
};
var mixedOpen = MixedOpenChainAssembler.Assemble(
    mixedOpenShapes, 1, mixedOpenSheet);
Assert(mixedOpen.IsValid && mixedOpen.SourceIndices.SequenceEqual([0, 1, 2])
    && mixedOpen.AnalyticPath is { Closed: false }
    && mixedOpen.AnalyticPath.Segments.Count == 3
    && mixedOpen.AnalyticPath.Segments[1] is PreviewArc
    && Math.Abs(mixedOpen.LengthMm - (90 + 10 * Math.PI)) < 1e-6
    && !mixedOpen.CanGenerateMachineCommands,
    "Open LINE ARC LINE connected by exact analytic endpoints, retaining ARC");
var mixedBranch = mixedOpenShapes.Concat([
    new DxfLine("MIXED", new Point2(80, 60), new Point2(110, 80))
]).ToArray();
Assert(!MixedOpenChainAssembler.Assemble(mixedBranch, 1, mixedOpenSheet).IsValid,
    "Mixed open graph rejects three-way branch at ARC endpoint");
Assert(!MixedOpenChainAssembler.Assemble(
    [new DxfLine("MIXED", new Point2(20, 40), new Point2(60, 40)),
     new DxfArc("MIXED", new Point2(60, 60), 20, 270, 0),
     new DxfLine("MIXED", new Point2(80.1, 60), new Point2(80, 110))],
    1, mixedOpenSheet).IsValid,
    "Mixed chain refuses a visible 0.1 mm gap instead of snapping");
Assert(!MixedOpenChainAssembler.Assemble(
    [new DxfArc("MIXED", new Point2(60, 60), 20, 0, 360)],
    0, mixedOpenSheet).IsValid,
    "Mixed open chain refuses ambiguous full-circle ARC");
var mixedBulgeShapes = new DxfShape[]
{
    new DxfLine("CURVED", new Point2(5, 20), new Point2(20, 20)),
    new DxfBulgedPolyline("CURVED",
        [new Point2(20, 20), new Point2(60, 20)],
        [1d, 0d], false),
    new DxfLine("CURVED", new Point2(60, 20), new Point2(70, 20))
};
var mixedBulgePreview = MixedOpenChainAssembler.Assemble(
    mixedBulgeShapes, 1, mixedOpenSheet);
Assert(mixedBulgePreview.IsValid &&
    mixedBulgePreview.AnalyticPath is { Closed: false } &&
    mixedBulgePreview.AnalyticPath.Segments.Count == 3 &&
    mixedBulgePreview.AnalyticPath.Segments[1] is PreviewArc &&
    Math.Abs(mixedBulgePreview.LengthMm - (25 + 20 * Math.PI)) < 1e-6,
    "Bulged open POLYLINE joins LINE segments while preserving analytic arc");

// B1: exact line/arc intersection checks for OPEN analytic geometry.
Assert(PreviewContourValidator.ValidateOpen(mixedOpen.AnalyticPath!).Count == 0,
    "Previously verified mixed LINE/ARC open chain passes analytic inspection");
var analyticCrossing = new PreviewPath(
    [
        new PreviewLine(new PreviewPoint(10, 50), new PreviewPoint(90, 50)),
        new PreviewLine(new PreviewPoint(90, 50), new PreviewPoint(90, 90)),
        new PreviewArc(new PreviewPoint(90, 50), 40, 90, 180)
    ], false);
Assert(PreviewContourValidator.ValidateOpen(analyticCrossing).Any(
    x => x.Contains("cross or touch", StringComparison.OrdinalIgnoreCase)),
    "ARC crossing a nonadjacent LINE is detected at an analytic intersection");
var analyticRetrace = new PreviewPath(
    [
        new PreviewArc(new PreviewPoint(50, 50), 20, 0, 90),
        new PreviewArc(new PreviewPoint(50, 50), 20, 90, -45)
    ], false);
Assert(PreviewContourValidator.ValidateOpen(analyticRetrace).Any(
    x => x.Contains("overlapping", StringComparison.OrdinalIgnoreCase)),
    "Adjacent analytic arcs on the same circle cannot retrace");
var openWithGap = new PreviewPath(
    [
        new PreviewLine(new PreviewPoint(10, 10), new PreviewPoint(40, 10)),
        new PreviewLine(new PreviewPoint(40.1, 10), new PreviewPoint(60, 10))
    ], false);
Assert(PreviewContourValidator.ValidateOpen(openWithGap).Any(
    x => x.Contains("gap", StringComparison.OrdinalIgnoreCase)),
    "Open analytic path rejects a 0.1 mm join gap");
var simpleOpenArc = new PreviewPath(
    [new PreviewArc(new PreviewPoint(50, 50), 20, 0, 90)], false);
Assert(PreviewContourValidator.ValidateOpen(simpleOpenArc).Count == 0,
    "Single analytic ARC is an acceptable open preview");
Assert(PreviewContourValidator.ValidateOpen(new PreviewPath(
    [new PreviewLine(new PreviewPoint(10, 10), new PreviewPoint(30, 10)),
     new PreviewLine(new PreviewPoint(30, 10), new PreviewPoint(10, 10))],
    false)).Count > 0,
    "Retraced or endpoint-closed LINE cannot masquerade as open technology");

var importedAnalyticCrossing = new DxfShape[]
{
    new DxfLine("CROSS", new Point2(10, 50), new Point2(90, 50)),
    new DxfLine("CROSS", new Point2(90, 50), new Point2(90, 90)),
    new DxfArc("CROSS", new Point2(90, 50), 40, 90, 270)
};
var crossingMixedResult = MixedOpenChainAssembler.Assemble(
    importedAnalyticCrossing, 2, mixedOpenSheet);
Assert(!crossingMixedResult.IsValid &&
    crossingMixedResult.Issues.Any(x =>
        x.Contains("Analytic open-chain geometry rejected",
            StringComparison.OrdinalIgnoreCase)),
    "The imported mixed DXF assembler enforces analytic crossings before drawing");

// Stage 2: exact-identity mixed LINE+ARC annotations survive JSON round-trip.
var savedMixed = new SheetMixedChainAssignmentRegister();
var mixedAnnotation = new SheetMixedChainAnnotation(
    1, SheetOperationKind.BendReference,
    SheetLineProcessingMode.SurfaceScore);
Assert(savedMixed.Assign(mixedAnnotation, mixedOpenShapes, mixedOpenSheet).IsValid
    && savedMixed.Count == 1 && !savedMixed.CanGenerateMachineCommands,
    "Mixed analytic chain supports explicit preview-only technology assignment");
var mixedJson = SheetMixedChainSidecar.Export(
    mixedOpenShapes, mixedOpenSheet, savedMixed);
var reloadedMixed = new SheetMixedChainAssignmentRegister();
SheetMixedChainSidecar.Restore(
    mixedJson, mixedOpenShapes, mixedOpenSheet, reloadedMixed);
Assert(reloadedMixed.TryGet(1, out var restoredMixed) &&
    restoredMixed == mixedAnnotation,
    "Mixed LINE+ARC technology is restored with exact DXF shape identity");
bool RejectMixed(string source, IReadOnlyList<DxfShape> shapeList)
{
    try
    {
        SheetMixedChainSidecar.Restore(
            source, shapeList, mixedOpenSheet, reloadedMixed);
        return false;
    }
    catch (FormatException) { return true; }
}
Assert(RejectMixed(mixedJson,
    [mixedOpenShapes[0],
     new DxfArc("MIXED", new Point2(60, 60), 20.001, 270, 0),
     mixedOpenShapes[2], mixedOpenShapes[3]]),
    "Mixed chain refuses modified ARC radius, even by 0.001 mm");
Assert(RejectMixed(mixedJson,
    [mixedOpenShapes[1], mixedOpenShapes[0],
     mixedOpenShapes[2], mixedOpenShapes[3]]),
    "Mixed chain refuses DXF entity reorder rather than shifting annotation");
Assert(RejectMixed(mixedJson.Replace("\"Version\":1", "\"Version\":999"),
    mixedOpenShapes), "Unknown mixed-chain schema version must fail");
Assert(RejectMixed(mixedJson.Replace(
    "\"" + "SelectedShapeIndex" + "\":1",
    "\"" + "SelectedShapeIndex" + "\":99"), mixedOpenShapes),
    "Invalid source shape index fails atomically");
Assert(reloadedMixed.TryGet(1, out restoredMixed) &&
    restoredMixed == mixedAnnotation,
    "Failed mixed sidecar restores must not erase previous accepted annotations");
Assert(!savedMixed.Assign(mixedAnnotation with {
    SelectedShapeIndex = 0
}, mixedOpenShapes, mixedOpenSheet).IsValid && savedMixed.Count == 1,
    "Two annotations cannot cover the same connected LINE+ARC component");
Assert(!savedMixed.Assign(mixedAnnotation with {
    Processing = SheetLineProcessingMode.AutoLegacy
}, mixedOpenShapes, mixedOpenSheet).IsValid,
    "Mixed chain rejects legacy inferred processing mode");

// Stage 2: prevent cross-format assignment collisions when JSON files are separate.
var noOldLines = new SheetLineAssignmentRegister();
var noOldU = new SheetUShapeAssignmentRegister();
var noOldStraight = new SheetChainAssignmentRegister();
Assert(SheetTechnologyOverlapReview.Inspect(
    mixedOpenShapes, mixedOpenSheet, noOldLines, noOldU,
    noOldStraight, savedMixed).Count == 0,
    "One mixed chain without older technology has no source conflicts");
var collidingLegacy = new SheetLineAssignmentRegister();
var sourceLineForConflict = (DxfLine)mixedOpenShapes[0];
Assert(collidingLegacy.Assign(
    0, sourceLineForConflict.Start, sourceLineForConflict.End,
    new SheetLineOperation(SheetOperationKind.OpenThroughCut,
        sourceLineForConflict.Start, sourceLineForConflict.End,
        Processing: SheetLineProcessingMode.ThroughCut),
    mixedOpenSheet).IsValid, "Legacy line assignment can be independently staged");
var crossFormatIssues = SheetTechnologyOverlapReview.Inspect(
    mixedOpenShapes, mixedOpenSheet, collidingLegacy, noOldU,
    noOldStraight, savedMixed);
Assert(crossFormatIssues.Count > 0 &&
    crossFormatIssues.Any(x => x.Contains("both", StringComparison.OrdinalIgnoreCase)),
    "LINE and mixed ARC chain cannot silently double-assign same DXF source");
Assert(SheetTechnologyOverlapReview.Inspect(
    mixedOpenShapes, mixedOpenSheet, noOldLines, noOldU,
    noOldStraight, reloadedMixed).Count == 0,
    "A restored mixed chain can safely coexist with empty legacy registries");

// A1/B1: one project file preserves the exact millimetre DXF source and
// both preview-technology registers, with old projects still readable.
var bundledAsciiDxf =
    "0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n" +
    "0\nSECTION\n2\nENTITIES\n" +
    "0\nLINE\n8\nMIXED\n10\n20\n20\n40\n11\n60\n21\n40\n" +
    "0\nARC\n8\nMIXED\n10\n60\n20\n60\n40\n20\n50\n270\n51\n0\n" +
    "0\nLINE\n8\nMIXED\n10\n80\n20\n60\n11\n80\n21\n110\n" +
    "0\nENDSEC\n0\nEOF\n";
var bundleSource = DxfReader.Parse(bundledAsciiDxf);
var bundleMixed = new SheetMixedChainAssignmentRegister();
var bundlePattern = new DxfDisplayStripePattern(17, 11, true);
var bundleAnnotation = new SheetMixedChainAnnotation(
    1, SheetOperationKind.PerforatedCut,
    SheetLineProcessingMode.PerforatedThroughCut, bundlePattern);
Assert(bundleMixed.Assign(bundleAnnotation, bundleSource.Shapes,
    mixedOpenSheet).IsValid, "Mixed project fixture accepts one analytic ARC chain");
var bundle = CutProjectDxfWorkspaceCodec.Create(
    bundledAsciiDxf, mixedOpenSheet, new SheetLineAssignmentRegister(),
    new SheetUShapeAssignmentRegister(), new SheetChainAssignmentRegister(),
    bundleMixed);
var projectWithDxf = new CutProject(CutProject.CurrentFormatVersion,
    "DXF technology project", mixedOpenSheet,
    [new Part("Bracket", 30, 40, 1)], "Steel", 2, bundle);
var projectRoundtrip = CutProjectSerializer.Deserialize(
    CutProjectSerializer.Serialize(projectWithDxf));
Assert(projectRoundtrip.DxfWorkspace is not null &&
    projectRoundtrip.Sheet == mixedOpenSheet,
    "Versioned project JSON embeds the optional DXF workspace");
var recoveredBundle = CutProjectDxfWorkspaceCodec.Load(
    projectRoundtrip.DxfWorkspace!, mixedOpenSheet);
Assert(recoveredBundle.Document.Shapes.Count == 3 &&
    recoveredBundle.MixedChains.TryGet(1, out var recoveredMixedAnnotation) &&
    recoveredMixedAnnotation == bundleAnnotation &&
    !recoveredBundle.MixedChains.CanGenerateMachineCommands,
    "Project reopen revalidates and restores exact DXF mixed annotations");
var recoveredPatternPreview = SheetMixedChainAssignmentRegister.Validate(
    bundleAnnotation, recoveredBundle.Document.Shapes, mixedOpenSheet);
var recoveredStoredPattern = recoveredBundle.MixedChains.Snapshot()[1].DisplayPattern!;
var recoveredIntervals = recoveredStoredPattern.Describe(recoveredPatternPreview.LengthMm);
Assert(recoveredPatternPreview.SourceIndices.Order().SequenceEqual(new[] { 0, 1, 2 }) &&
       recoveredIntervals.Count == 9 &&
       recoveredIntervals[0] == new DxfDisplayStripe(0, 11, false) &&
       recoveredIntervals[1] == new DxfDisplayStripe(11, 28, true) &&
       recoveredIntervals[^1].FromMm == 112 && !recoveredIntervals[^1].Marked &&
       Math.Abs(recoveredIntervals[^1].ToMm - (90 + Math.PI * 10)) < 1e-8 &&
       !SheetMixedChainAssignmentRegister.Validate(
          bundleAnnotation with { DisplayPattern = new(0, 2, false) }, bundleSource.Shapes, mixedOpenSheet).IsValid &&
       !SheetMixedChainAssignmentRegister.Validate(
          bundleAnnotation with { DisplayPattern = new(0.1, 0.1, false) }, bundleSource.Shapes, mixedOpenSheet).IsValid &&
       !SheetMixedChainAssignmentRegister.Validate(
          bundleAnnotation with { Processing = SheetLineProcessingMode.NoCut }, bundleSource.Shapes, mixedOpenSheet).IsValid,
       "Finite screen stripe descriptions survive the native schema and reject bad lengths, complexity and incompatible treatment");
Console.WriteLine("DXF mixed display intervals PASS: exact source indices, versioned stripe pattern, bounded analytical distances");

// Two individually valid annotation files on the same ordered DXF may
// still be invalid together. Exercise the real project file read/write gates.
var conflictingBundleLines = new SheetLineAssignmentRegister();
var conflictSourceLines = bundleSource.Shapes.OfType<DxfLine>().ToArray();
var conflictLine = conflictSourceLines[0];
Assert(conflictingBundleLines.Assign(0, conflictLine.Start, conflictLine.End,
       new SheetLineOperation(SheetOperationKind.OpenThroughCut, conflictLine.Start, conflictLine.End,
           Processing: SheetLineProcessingMode.ThroughCut), mixedOpenSheet).IsValid,
       "Single LINE sidecar is independently valid before combining");
var conflictingLineJson = SheetLineAssignmentSidecar.Export(conflictSourceLines,
    mixedOpenSheet, conflictingBundleLines);
var conflictingProject = projectWithDxf with
{
    Name = "CONFLICT_MUST_NOT_BE_ADOPTED",
    DxfWorkspace = bundle with { LineAnnotationsJson = conflictingLineJson }
};
var conflictingProjectJson = JsonSerializer.Serialize(conflictingProject);
bool RejectsAssignmentConflict(Action action)
{
    try { action(); return false; }
    catch (FormatException error)
    {
        return error.Message.Contains("both", StringComparison.Ordinal) &&
               error.Message.Contains("LINE", StringComparison.Ordinal) &&
               error.Message.Contains("mixed chain", StringComparison.Ordinal);
    }
}
Assert(RejectsAssignmentConflict(() => CutProjectSerializer.Deserialize(conflictingProjectJson)) &&
       RejectsAssignmentConflict(() => CutProjectSerializer.Serialize(conflictingProject)),
       "Project opening and serialization reject conflicting owners, not individually valid sidecars");
var conflictTestFolder = Path.Combine(Path.GetTempPath(), $"aicutpro-conflict-{Guid.NewGuid():N}");
Directory.CreateDirectory(conflictTestFolder);
try
{
    var existingPath = Path.Combine(conflictTestFolder, "valid.json");
    CutProjectFile.Save(existingPath, projectWithDxf);
    var baselineBytes = File.ReadAllBytes(existingPath);
    Assert(RejectsAssignmentConflict(() => CutProjectFile.Save(existingPath, conflictingProject)) &&
           File.ReadAllBytes(existingPath).SequenceEqual(baselineBytes) &&
           Directory.GetFiles(conflictTestFolder).Length == 1,
           "A conflicting project cannot overwrite the valid file or leave a temporary file");
}
finally { Directory.Delete(conflictTestFolder, recursive: true); }
Console.WriteLine("DXF embedded assignment conflict PASS: refuses Open, Save and overwrite");
// A1: changed source requires an explicit, all-register reset. Never rebind
// annotations to entities solely because their indices happen to match.
var newSourceDxf = bundledAsciiDxf.Replace(
    "8\nMIXED\n10\n20", "8\nREVISED\n10\n20");
Assert(newSourceDxf != bundledAsciiDxf,
    "Replacement fixture must actually alter the source document");
bool refusedUnconfirmedReplacement = false;
try
{
    _ = CutProjectDxfWorkspaceCodec.ReplaceSource(
        projectWithDxf, newSourceDxf, discardExistingAssignments: false);
}
catch (FormatException) { refusedUnconfirmedReplacement = true; }
Assert(refusedUnconfirmedReplacement &&
       projectWithDxf.DxfWorkspace?.SourceAsciiDxf == bundledAsciiDxf,
    "Changing DXF without explicit annotation reset is refused atomically");
Assert(ReferenceEquals(
    CutProjectDxfWorkspaceCodec.ReplaceSource(
        projectWithDxf, bundledAsciiDxf, discardExistingAssignments: false),
    projectWithDxf),
    "Identical DXF bytes retain existing technology assignments");
// Same ordered geometry but different DXF source text: preserve the complete
// saved technology state, including the ARC mixed-chain assignment.
var headerOnlyDxf = "999\nPreview metadata changed\n" + bundledAsciiDxf;
var preservedProject = CutProjectDxfWorkspaceCodec
    .ReplaceSourcePreservingExactGeometry(projectWithDxf, headerOnlyDxf);
var preservedRoundtrip = CutProjectSerializer.Deserialize(
    CutProjectSerializer.Serialize(preservedProject));
var preservedTechnology = CutProjectDxfWorkspaceCodec.Load(
    preservedRoundtrip.DxfWorkspace!, preservedRoundtrip.Sheet);
Assert(preservedRoundtrip.DxfWorkspace!.SourceAsciiDxf == headerOnlyDxf &&
       preservedTechnology.MixedChains.TryGet(1, out var preservedArc) &&
       preservedArc == bundleAnnotation &&
       preservedRoundtrip.DxfWorkspace.LineAnnotationsJson ==
           bundle.LineAnnotationsJson &&
       preservedRoundtrip.DxfWorkspace.MixedAnnotationsJson ==
           bundle.MixedAnnotationsJson &&
       projectWithDxf.DxfWorkspace!.SourceAsciiDxf == bundledAsciiDxf,
    "Metadata-only DXF replacement preserves every validated technology assignment");
Assert(ReferenceEquals(
    CutProjectDxfWorkspaceCodec.ReplaceSourcePreservingExactGeometry(
        projectWithDxf, bundledAsciiDxf), projectWithDxf),
    "Identical DXF source returns original project without changes");
foreach (var changedGeometry in new[]
{
    newSourceDxf, // Changed layer identity on an assigned shape.
    bundledAsciiDxf.Replace("11\n80\n21\n110", "11\n81\n21\n110")
})
{
    var refusedTransfer = false;
    try
    {
        _ = CutProjectDxfWorkspaceCodec.ReplaceSourcePreservingExactGeometry(
            projectWithDxf, changedGeometry);
    }
    catch (FormatException) { refusedTransfer = true; }
    Assert(refusedTransfer &&
           projectWithDxf.DxfWorkspace!.SourceAsciiDxf == bundledAsciiDxf,
        "Any changed source entity prevents automatic technology preservation");
}

// A1/B1.2: exact-geometry preservation also covers legacy LINE, U-group
// and connected straight-chain sidecars, not only mixed ARC annotations.
// Geometry order is part of the identity even for unassigned DXF entities.
static string SourceForLineFixtures(IReadOnlyList<DxfLine> items)
{
    var result = new System.Text.StringBuilder(
        "0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n" +
        "0\nSECTION\n2\nENTITIES\n");
    foreach (var line in items)
    {
        result.Append("0\nLINE\n8\n").Append(line.Layer)
            .Append("\n10\n").Append(line.Start.X.ToString("R",
                System.Globalization.CultureInfo.InvariantCulture))
            .Append("\n20\n").Append(line.Start.Y.ToString("R",
                System.Globalization.CultureInfo.InvariantCulture))
            .Append("\n11\n").Append(line.End.X.ToString("R",
                System.Globalization.CultureInfo.InvariantCulture))
            .Append("\n21\n").Append(line.End.Y.ToString("R",
                System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
    }
    return result.Append("0\nENDSEC\n0\nEOF\n").ToString();
}
static CutProject ProjectForLineFixtures(
    string source, Sheet sheet,
    SheetLineAssignmentRegister lines,
    SheetUShapeAssignmentRegister uGroups,
    SheetChainAssignmentRegister chains)
{
    var embedded = CutProjectDxfWorkspaceCodec.Create(source, sheet,
        lines, uGroups, chains, new SheetMixedChainAssignmentRegister());
    return new CutProject(CutProject.CurrentFormatVersion,
        "Saved line technology", sheet, [new Part("Sample", 10, 10, 1)],
        "Steel", 2, embedded);
}
var loneAssignments = new SheetLineAssignmentRegister();
var firstBundledLine = (DxfLine)bundleSource.Shapes[0];
Assert(loneAssignments.Assign(0, firstBundledLine.Start, firstBundledLine.End,
    new SheetLineOperation(SheetOperationKind.OpenThroughCut,
        firstBundledLine.Start, firstBundledLine.End,
        Processing: SheetLineProcessingMode.ThroughCut),
    mixedOpenSheet).IsValid, "Standalone legacy LINE fixture is valid");
var standaloneLineProject = ProjectForLineFixtures(
    bundledAsciiDxf, mixedOpenSheet, loneAssignments,
    new SheetUShapeAssignmentRegister(), new SheetChainAssignmentRegister());
var preservedLine = CutProjectDxfWorkspaceCodec.ReplaceSourcePreservingExactGeometry(
    standaloneLineProject, headerOnlyDxf);
var preservedLineLoad = CutProjectDxfWorkspaceCodec.Load(
    preservedLine.DxfWorkspace!, preservedLine.Sheet);
Assert(preservedLineLoad.Lines.TryGet(0, out var lineOperation) &&
       lineOperation == loneAssignments.Snapshot()[0] &&
       !preservedLineLoad.Lines.CanGenerateMachineCommands,
    "Metadata-only source changes preserve exact legacy LINE technology");

var uDxfSource = SourceForLineFixtures(uAnchorLines);
var uProject = ProjectForLineFixtures(uDxfSource, uSheet,
    new SheetLineAssignmentRegister(), uAnnotations,
    new SheetChainAssignmentRegister());
var restoredUProject = CutProjectSerializer.Deserialize(
    CutProjectSerializer.Serialize(
        CutProjectDxfWorkspaceCodec.ReplaceSourcePreservingExactGeometry(
            uProject, "999\nU group metadata\n" + uDxfSource)));
var restoredU = CutProjectDxfWorkspaceCodec.Load(
    restoredUProject.DxfWorkspace!, uSheet);
Assert(restoredU.UGroups.TryGet(uAssigned.BaseLineIndex, out var preservedU) &&
       preservedU == uAssigned,
    "Saved U-shaped technology survives exact DXF and JSON roundtrip");

var chainDxfSource = SourceForLineFixtures(chainImported);
var chainProject = ProjectForLineFixtures(chainDxfSource, chainSheet,
    new SheetLineAssignmentRegister(),
    new SheetUShapeAssignmentRegister(), chainRegistry);
var restoredChainProject = CutProjectSerializer.Deserialize(
    CutProjectSerializer.Serialize(
        CutProjectDxfWorkspaceCodec.ReplaceSourcePreservingExactGeometry(
            chainProject, "999\nStraight chain metadata\n" + chainDxfSource)));
var restoredChain = CutProjectDxfWorkspaceCodec.Load(
    restoredChainProject.DxfWorkspace!, chainSheet);
Assert(restoredChain.StraightChains.TryGet(chainAnnotation.SelectedLineIndex,
        out var preservedChain) && preservedChain == chainAnnotation,
    "Connected LINE chain annotation survives unchanged geometry and project reopen");

var swappedUEntities = SourceForLineFixtures(uAnchorLines.Reverse().ToArray());
var rejectedReorderedSource = false;
try
{
    _ = CutProjectDxfWorkspaceCodec.ReplaceSourcePreservingExactGeometry(
        uProject, swappedUEntities);
}
catch (FormatException) { rejectedReorderedSource = true; }
Assert(rejectedReorderedSource &&
       uProject.DxfWorkspace!.SourceAsciiDxf == uDxfSource,
    "Swapping same geometric entities cannot silently reassign U technology");
var changedUnassignedSource = SourceForLineFixtures([
    uAnchorLines[0], uAnchorLines[1] with { End = new Point2(101, 80) }
]);
var rejectedUnassignedGeometry = false;
try
{
    _ = CutProjectDxfWorkspaceCodec.ReplaceSourcePreservingExactGeometry(
        uProject, changedUnassignedSource);
}
catch (FormatException) { rejectedUnassignedGeometry = true; }
Assert(rejectedUnassignedGeometry,
    "Even unassigned geometric differences prevent automatic sidecar preservation");

var resetProject = CutProjectDxfWorkspaceCodec.ReplaceSource(
    projectWithDxf, newSourceDxf, discardExistingAssignments: true);
var resetRoundtrip = CutProjectSerializer.Deserialize(
    CutProjectSerializer.Serialize(resetProject));
var resetRegistries = CutProjectDxfWorkspaceCodec.Load(
    resetRoundtrip.DxfWorkspace!, resetRoundtrip.Sheet);
Assert(resetRoundtrip.DxfWorkspace!.SourceAsciiDxf == newSourceDxf &&
       resetRegistries.Document.Shapes.Count == 3 &&
       !resetRegistries.MixedChains.TryGet(1, out _) &&
       resetProject.Name == projectWithDxf.Name &&
       resetProject.Parts.SequenceEqual(projectWithDxf.Parts) &&
       projectWithDxf.DxfWorkspace?.SourceAsciiDxf == bundledAsciiDxf,
    "Confirmed DXF source replacement resets assignments, preserves project fields and original");
bool refusedInvalidReplacement = false;
try
{
    _ = CutProjectDxfWorkspaceCodec.ReplaceSource(
        projectWithDxf,
        newSourceDxf.Replace("$INSUNITS\n70\n4", "$INSUNITS\n70\n1"),
        discardExistingAssignments: true);
}
catch (FormatException) { refusedInvalidReplacement = true; }
Assert(refusedInvalidReplacement &&
       projectWithDxf.DxfWorkspace?.SourceAsciiDxf == bundledAsciiDxf,
    "Even confirmed replacement rejects invalid units without mutating source");

// A1/B3 fail-closed replacement matrix: malformed input must never alter
// the active project, and identical geometry must retain exact annotations.
Assert(ReferenceEquals(
    CutProjectDxfWorkspaceCodec.ReplaceSource(
        projectWithDxf, bundledAsciiDxf, discardExistingAssignments: true),
    projectWithDxf),
    "Even an explicit reset cannot destroy annotations when DXF is unchanged");
var malformedReplacements = new[]
{
    "",
    " ",
    "0\nEOF\n",
    newSourceDxf.Replace("$INSUNITS\n70\n4", "$INSUNITS\n70\n1"),
    new string('X', 4_000_001)
};
foreach (var invalidSource in malformedReplacements)
{
    var rejected = false;
    try
    {
        _ = CutProjectDxfWorkspaceCodec.ReplaceSource(
            projectWithDxf, invalidSource, discardExistingAssignments: true);
    }
    catch (FormatException) { rejected = true; }
    Assert(rejected &&
           projectWithDxf.DxfWorkspace?.SourceAsciiDxf == bundledAsciiDxf &&
           projectWithDxf.DxfWorkspace?.MixedAnnotationsJson == bundle.MixedAnnotationsJson,
        "Malformed DXF replacement cannot modify source or technology annotations");
}
Assert(resetRoundtrip.DxfWorkspace!.MixedAnnotationsJson != bundle.MixedAnnotationsJson,
    "Replacing geometry must not carry original mixed ARC annotations");
var resetAgain = CutProjectDxfWorkspaceCodec.ReplaceSource(
    resetRoundtrip, bundledAsciiDxf, discardExistingAssignments: true);
Assert(CutProjectDxfWorkspaceCodec.Load(resetAgain.DxfWorkspace!, resetAgain.Sheet)
       .Document.Shapes.Count == bundleSource.Shapes.Count &&
       resetAgain.DxfWorkspace!.MixedAnnotationsJson != bundle.MixedAnnotationsJson,
    "Repeated geometry replacement never resurrects previously discarded assignments");

// B3 synthetic boundary corpus: numerous disjoint open LINE entities at
// fractional millimetre coordinates. This checks stable DXF project roundtrips,
// not independent manufacturing/CAM correctness or a real factory file corpus.
var stressDxfBuilder = new System.Text.StringBuilder(
    "0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n" +
    "0\nSECTION\n2\nENTITIES\n");
for (var stressIndex = 0; stressIndex < 128; stressIndex++)
{
    var ordinate = (0.000001 + stressIndex * 0.75)
        .ToString("R", System.Globalization.CultureInfo.InvariantCulture);
    stressDxfBuilder.Append("0\nLINE\n8\nSTRESS\n10\n10.000001\n20\n")
        .Append(ordinate)
        .Append("\n11\n20.000001\n21\n")
        .Append(ordinate)
        .Append('\n');
}
stressDxfBuilder.Append("0\nENDSEC\n0\nEOF\n");
var stressDxf = stressDxfBuilder.ToString();
var stressProject = CutProjectDxfWorkspaceCodec.ReplaceSource(
    CutProject.CreateDefault(), stressDxf, discardExistingAssignments: false);
var stressReopened = CutProjectSerializer.Deserialize(
    CutProjectSerializer.Serialize(stressProject));
var stressLoaded = CutProjectDxfWorkspaceCodec.Load(
    stressReopened.DxfWorkspace!, stressReopened.Sheet);
Assert(stressLoaded.Document.Shapes.Count == 128 &&
       stressReopened.DxfWorkspace!.SourceAsciiDxf == stressDxf,
    "128 fractional-coordinate open DXF lines survive project save/reopen intact");

// B3 entity-count boundary: accept the supported maximum; reject one more.
// Exercise the same import/embedding gate used by project opening.
static string SyntheticLineDxf(int count)
{
    var builder = new System.Text.StringBuilder(
        "0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n" +
        "0\nSECTION\n2\nENTITIES\n");
    for (int index = 0; index < count; index++)
    {
        var x = (1.000001 + index * 0.25)
            .ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        builder.Append("0\nLINE\n8\nB3\n10\n")
            .Append(x).Append("\n20\n0.000001\n11\n")
            .Append(x).Append("\n21\n1.000001\n");
    }
    return builder.Append("0\nENDSEC\n0\nEOF\n").ToString();
}
var supportedBoundary = CutProjectDxfWorkspaceCodec.ReplaceSource(
    CutProject.CreateDefault(), SyntheticLineDxf(1000),
    discardExistingAssignments: false);
Assert(CutProjectDxfWorkspaceCodec.Load(
    supportedBoundary.DxfWorkspace!, supportedBoundary.Sheet)
    .Document.Shapes.Count == 1000,
    "Exactly 1000 DXF entities fit the documented project limit");
var rejectedExcessEntities = false;
try
{
    _ = CutProjectDxfWorkspaceCodec.ReplaceSource(
        CutProject.CreateDefault(), SyntheticLineDxf(1001),
        discardExistingAssignments: false);
}
catch (FormatException) { rejectedExcessEntities = true; }
Assert(rejectedExcessEntities,
    "1001 DXF entities are rejected without truncating the project");

// Stage 2: every technology register must be empty after source replacement.
// Compare both serialized sidecars against a newly built, annotation-free
// workspace, not merely against the one mixed-chain fixture assignment.
var expectedCleanReplacement = CutProjectDxfWorkspaceCodec.Create(
    newSourceDxf, projectWithDxf.Sheet,
    new SheetLineAssignmentRegister(),
    new SheetUShapeAssignmentRegister(),
    new SheetChainAssignmentRegister(),
    new SheetMixedChainAssignmentRegister());
Assert(resetRoundtrip.DxfWorkspace!.LineAnnotationsJson ==
           expectedCleanReplacement.LineAnnotationsJson &&
       resetRoundtrip.DxfWorkspace!.MixedAnnotationsJson ==
           expectedCleanReplacement.MixedAnnotationsJson,
    "Source replacement clears all four DXF technology registers, not only mixed chains");

// A DXF scalar field with duplicate group codes is ambiguous and must never
// overwrite a previously valid embedded DXF project on confirmed replacement.
var ambiguousReplacement = newSourceDxf.Replace(
    "40\n20\n50\n270", "40\n20\n40\n21\n50\n270");
Assert(ambiguousReplacement != newSourceDxf,
    "Duplicate DXF radius fixture must differ from valid source");
var ambiguousReplacementRefused = false;
try
{
    _ = CutProjectDxfWorkspaceCodec.ReplaceSource(
        projectWithDxf, ambiguousReplacement, discardExistingAssignments: true);
}
catch (FormatException) { ambiguousReplacementRefused = true; }
Assert(ambiguousReplacementRefused &&
       projectWithDxf.DxfWorkspace!.SourceAsciiDxf == bundledAsciiDxf,
    "Ambiguous duplicate scalar groups reject entire replacement without mutation");

// B3/A1: a syntactically valid DXF with finite but enormous geometry may be
// previewed diagnostically, but must not become durable project state.
// The millimetre project bound matches GeometryPreflight's standard policy.
var atCoordinateBoundary = CutProjectDxfWorkspaceCodec.ReplaceSource(
    CutProject.CreateDefault(),
    SyntheticLineDxf(1).Replace("10\n1.000001", "10\n1000000"),
    discardExistingAssignments: false);
Assert(atCoordinateBoundary.DxfWorkspace is not null,
    "Exactly 1,000,000 mm is the permitted embedded DXF coordinate boundary");
foreach (var outOfRangeDxf in new[]
{
    SyntheticLineDxf(1).Replace("10\n1.000001", "10\n1000000.000001"),
    SyntheticLineDxf(1).Replace("10\n1.000001", "10\n-1000000.000001"),
    SyntheticLineDxf(1).Replace("10\n1.000001", "10\n1e308"),
    newSourceDxf.Replace("40\n20\n50\n270", "40\n1000001\n50\n270")
})
{
    var rejectedUnboundedSource = false;
    try
    {
        _ = CutProjectDxfWorkspaceCodec.ReplaceSource(
            projectWithDxf, outOfRangeDxf, discardExistingAssignments: true);
    }
    catch (FormatException) { rejectedUnboundedSource = true; }
    Assert(rejectedUnboundedSource &&
           projectWithDxf.DxfWorkspace!.SourceAsciiDxf == bundledAsciiDxf &&
           projectWithDxf.DxfWorkspace!.MixedAnnotationsJson == bundle.MixedAnnotationsJson,
        "Out-of-range DXF cannot replace geometry or affect existing assignments");
}

// B3: source-center checks alone miss the analytic envelope of circles,
// arcs crossing the 0-degree seam and curved bulge polylines.
static string CurvedEnvelopeDxf(string entity) =>
    "0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n" +
    "0\nSECTION\n2\nENTITIES\n" + entity +
    "0\nENDSEC\n0\nEOF\n";
var boundedCircle = CurvedEnvelopeDxf(
    "0\nCIRCLE\n8\nB3\n10\n999998\n20\n0\n40\n2\n");
var beyondCircle = CurvedEnvelopeDxf(
    "0\nCIRCLE\n8\nB3\n10\n999999\n20\n0\n40\n2\n");
var boundedArc = CurvedEnvelopeDxf(
    "0\nARC\n8\nB3\n10\n999999\n20\n0\n40\n2\n50\n90\n51\n270\n");
var beyondSeamArc = CurvedEnvelopeDxf(
    "0\nARC\n8\nB3\n10\n999999\n20\n0\n40\n2\n50\n270\n51\n90\n");
Assert(CutProjectDxfWorkspaceCodec.ReplaceSource(
    CutProject.CreateDefault(), boundedCircle,
    discardExistingAssignments: false).DxfWorkspace is not null,
    "CIRCLE whose analytic extent exactly reaches the limit is accepted");
Assert(CutProjectDxfWorkspaceCodec.ReplaceSource(
    CutProject.CreateDefault(), boundedArc,
    discardExistingAssignments: false).DxfWorkspace is not null,
    "ARC with same center and radius but inward sweep remains in bounds");
foreach (var excessiveCurvedSource in new[] { beyondCircle, beyondSeamArc })
{
    var rejectedEnvelope = false;
    try
    {
        _ = CutProjectDxfWorkspaceCodec.ReplaceSource(
            projectWithDxf, excessiveCurvedSource, discardExistingAssignments: true);
    }
    catch (FormatException) { rejectedEnvelope = true; }
    Assert(rejectedEnvelope &&
           projectWithDxf.DxfWorkspace!.SourceAsciiDxf == bundledAsciiDxf &&
           projectWithDxf.DxfWorkspace!.MixedAnnotationsJson == bundle.MixedAnnotationsJson,
        "Circle/ARC envelope outside coordinate bound is rejected atomically");
}

// A1: delayed file operations must not adopt stale project or preview state.
var pendingFileOperation = new ProjectOperationSnapshot(projectWithDxf, bundleSource, 0);
Assert(pendingFileOperation.IsCurrent(projectWithDxf, bundleSource, 0, false),
    "Unchanged project and DXF preview can complete file operation");
Assert(!pendingFileOperation.IsCurrent(projectWithDxf with { Name = "Changed" },
           bundleSource, 0, false) &&
       !pendingFileOperation.IsCurrent(projectWithDxf,
           DxfReader.Parse(bundledAsciiDxf), 0, false) &&
       !pendingFileOperation.IsCurrent(projectWithDxf, bundleSource, 1, false) &&
       !pendingFileOperation.IsCurrent(projectWithDxf, bundleSource, 0, true),
    "New project, new preview, changed selection or active editor invalidate old operation");

// A1: source replacement and technology are a single history step.
var embeddedHistory = new DxfPreviewHistory(bundleSource, bundle);
var cleanHistoryProject = CutProjectDxfWorkspaceCodec.ReplaceSource(
    projectWithDxf, newSourceDxf, discardExistingAssignments: true);
var cleanHistoryWorkspace = cleanHistoryProject.DxfWorkspace!;
var cleanHistoryDocument = CutProjectDxfWorkspaceCodec.Load(
    cleanHistoryWorkspace, projectWithDxf.Sheet).Document;
embeddedHistory.Push(cleanHistoryDocument, [], [], cleanHistoryWorkspace);
Assert(embeddedHistory.CurrentWorkspace == cleanHistoryWorkspace &&
       embeddedHistory.CanUndo, "Replacement creates one joint history step");
embeddedHistory.Undo();
Assert(embeddedHistory.CurrentWorkspace == bundle &&
       CutProjectDxfWorkspaceCodec.Load(embeddedHistory.CurrentWorkspace!,
           projectWithDxf.Sheet).MixedChains.TryGet(1, out var undoArc) &&
       undoArc == bundleAnnotation,
    "Undo restores original source and its exact mixed technology");
embeddedHistory.Redo();
Assert(embeddedHistory.CurrentWorkspace == cleanHistoryWorkspace &&
       CutProjectDxfWorkspaceCodec.Load(embeddedHistory.CurrentWorkspace!,
           projectWithDxf.Sheet).MixedChains.Count == 0,
    "Redo restores changed source with cleared technology");
embeddedHistory.Undo();
embeddedHistory.UpdateCurrentWorkspace(bundle with { });
Assert(embeddedHistory.CanRedo && embeddedHistory.CurrentWorkspace == bundle,
    "Unchanged annotation snapshot preserves redo");
var changedHistoryAnnotations = CutProjectDxfWorkspaceCodec.Create(
    bundledAsciiDxf, projectWithDxf.Sheet, new SheetLineAssignmentRegister(),
    new SheetUShapeAssignmentRegister(), new SheetChainAssignmentRegister(),
    new SheetMixedChainAssignmentRegister());
embeddedHistory.UpdateCurrentWorkspace(changedHistoryAnnotations);
Assert(!embeddedHistory.CanRedo &&
       embeddedHistory.CurrentWorkspace == changedHistoryAnnotations,
    "An actual annotation edit after undo invalidates stale redo branch");

// A1/B2: edited entity serialization and project history must preserve CIRCLE identity.
var editCircleDocument = DxfReader.Parse(boundedCircle);
var editCircleSource = CutProjectDxfWorkspaceCodec.SerializeEditedDocument(editCircleDocument);
Assert(DxfReader.Parse(editCircleSource).Shapes.Single() is DxfCircle savedCircle &&
       savedCircle == (DxfCircle)editCircleDocument.Shapes.Single(),
    "Embedded edit serialization preserves explicit CIRCLE and layer");
var editArcDocument = DxfReader.Parse(boundedArc);
Assert(DxfReader.Parse(CutProjectDxfWorkspaceCodec.SerializeEditedDocument(editArcDocument))
           .Shapes.Single() == editArcDocument.Shapes.Single(),
    "Embedded edit serialization preserves ARC parameters");
var directEditSource = CutProjectDxfWorkspaceCodec.SerializeEditedDocument(
    cleanHistoryDocument);
var directEditProject = CutProjectDxfWorkspaceCodec.ReplaceSource(
    projectWithDxf, directEditSource, discardExistingAssignments: true);
var directEditHistory = new DxfPreviewHistory(bundleSource, bundle);
var directEditWorkspace = directEditProject.DxfWorkspace!;
directEditHistory.Push(CutProjectDxfWorkspaceCodec.Load(
    directEditWorkspace, projectWithDxf.Sheet).Document, [], [], directEditWorkspace);
var directEditReopened = CutProjectSerializer.Deserialize(
    CutProjectSerializer.Serialize(directEditProject));
Assert(directEditReopened.DxfWorkspace == directEditWorkspace &&
       CutProjectDxfWorkspaceCodec.Load(directEditWorkspace, projectWithDxf.Sheet)
           .MixedChains.Count == 0,
    "Edited DXF round trip retains changed source and cleared technology");
directEditHistory.Undo();
Assert(directEditHistory.CurrentWorkspace == bundle,
    "Direct edit undo restores original source and both annotation sidecars");
directEditHistory.Redo();
Assert(directEditHistory.CurrentWorkspace == directEditWorkspace,
    "Direct edit redo restores edited source and cleared sidecars");

var plainProject = CutProject.CreateDefault();
var plainCopy = CutProjectSerializer.Deserialize(
    CutProjectSerializer.Serialize(plainProject));
Assert(plainCopy.DxfWorkspace is null && plainCopy.OrderNumber is null &&
       !CutProjectSerializer.Serialize(plainProject).Contains(nameof(CutProject.OrderNumber), StringComparison.Ordinal),
    "Legacy projects without an order number or DXF still open without invented data");
const string archiveOrder = "ЗК-0007/1.Я";
var orderProject = projectWithDxf with { OrderNumber = archiveOrder };
Assert(CutProjectSerializer.Deserialize(CutProjectSerializer.Serialize(orderProject)).OrderNumber == archiveOrder,
    "Order number keeps case, separators and leading zeros through JSON");
foreach (var invalidOrder in new[] { "", "A B", "A\nB", "A\u202eB", new string('A', 65) })
{
    try
    {
        _ = CutProjectSerializer.Serialize(orderProject with { OrderNumber = invalidOrder });
        throw new Exception("Invalid order number was accepted");
    }
    catch (FormatException) { }
}
// A1: exercise actual filesystem persistence independently of native pickers.
// A rejected snapshot must leave an existing valid project untouched.
var persistenceDirectory = Path.Combine(Path.GetTempPath(),
    "aicutpro-persistence-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(persistenceDirectory);
try
{
    var persistencePath = Path.Combine(persistenceDirectory, "project.json");
    CutProjectFile.Save(persistencePath, projectWithDxf);
    var persistedOriginal = File.ReadAllText(persistencePath);
    var persistedLoaded = CutProjectSerializer.Deserialize(persistedOriginal);
    var persistedTechnology = CutProjectDxfWorkspaceCodec.Load(
        persistedLoaded.DxfWorkspace!, persistedLoaded.Sheet);
    Assert(persistedTechnology.MixedChains.TryGet(1, out var persistedArc) &&
           persistedArc == bundleAnnotation,
        "Local project file saves and reopens the original ARC assignment");

    bool invalidWriteRefused = false;
    try
    {
        CutProjectFile.Save(persistencePath,
            projectWithDxf with { ThicknessMm = double.NaN });
    }
    catch (FormatException) { invalidWriteRefused = true; }
    Assert(invalidWriteRefused &&
           File.ReadAllText(persistencePath) == persistedOriginal,
        "Invalid project save leaves the previous file unchanged");

    var renamedProject = projectWithDxf with { Name = "Updated project" };
    CutProjectFile.Save(persistencePath, renamedProject);
    var persistedUpdated = CutProjectSerializer.Deserialize(
        File.ReadAllText(persistencePath));
    Assert(persistedUpdated.Name == renamedProject.Name &&
           persistedUpdated.DxfWorkspace == projectWithDxf.DxfWorkspace,
        "Successful overwrite preserves embedded DXF and all annotation sidecars");

    // A directory is not a writable file destination. The staging write may
    // succeed, but failed final replacement must not destroy that directory.
    var invalidDestination = Path.Combine(persistenceDirectory, "directory.json");
    Directory.CreateDirectory(invalidDestination);
    var sentinel = Path.Combine(invalidDestination, "sentinel.txt");
    File.WriteAllText(sentinel, "retain");
    bool replacementRefused = false;
    try { CutProjectFile.Save(invalidDestination, renamedProject); }
    catch (IOException) { replacementRefused = true; }
    catch (UnauthorizedAccessException) { replacementRefused = true; }
    Assert(replacementRefused && File.ReadAllText(sentinel) == "retain",
        "Failed destination replacement cannot remove existing directory data");
    Assert(!Directory.EnumerateFiles(persistenceDirectory, ".aicutpro-*.tmp").Any(),
        "Successful and refused local saves leave no temporary project files");

    var archivePath = Path.Combine(persistenceDirectory, "archive");
    var archive = new CutProjectArchive(archivePath);
    Assert(archive.ListRecent().Entries.Count == 0 && !Directory.Exists(archivePath),
        "Reading an empty archive does not create it");
    var firstSnapshot = archive.Save(projectWithDxf);
    var firstArchiveFile = Path.Combine(archivePath, firstSnapshot.Id + ".json");
    var firstArchiveBytes = File.ReadAllBytes(firstArchiveFile);
    var secondSnapshot = archive.Save(renamedProject with { Material = "Тестовый Титан", OrderNumber = archiveOrder });
    var laterArchive = new CutProjectArchive(archivePath);
    var recent = laterArchive.ListRecent();
    Assert(firstSnapshot.Id != secondSnapshot.Id && recent.Unreadable == 0 && recent.Entries.Count == 2 &&
           recent.Entries[0].Name == renamedProject.Name &&
           laterArchive.Open(firstSnapshot.Id).DxfWorkspace == projectWithDxf.DxfWorkspace &&
           laterArchive.Open(secondSnapshot.Id).DxfWorkspace == projectWithDxf.DxfWorkspace &&
           firstArchiveBytes.SequenceEqual(File.ReadAllBytes(firstArchiveFile)),
        "Two local archive versions reopen with owned DXF and mappings; saving a second leaves prior bytes intact");
    Assert(recent.Find("   ").SequenceEqual(recent.Entries) &&
           recent.Find("тЕсТоВыЙ ТИТАН").Single().Id == secondSnapshot.Id &&
           recent.Find(renamedProject.Name + "   ТИТАН").Single().Id == secondSnapshot.Id &&
           recent.Find(secondSnapshot.Id).Count == 0 && recent.Find("нет-совпадений").Count == 0,
        "Archive search is case-insensitive, matches name and material, and retains exact snapshot identity");
    var snapshotLocalDate = secondSnapshot.SavedAtUtc.ToLocalTime();
    var isoArchiveDay = snapshotLocalDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    var displayArchiveDay = snapshotLocalDate.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture);
    Assert(secondSnapshot.OrderNumber == archiveOrder &&
           laterArchive.Open(secondSnapshot.Id).OrderNumber == archiveOrder &&
           recent.Find("зк-0007/1.я ТИТАН " + isoArchiveDay).Single().Id == secondSnapshot.Id &&
           recent.Find(archiveOrder + " " + displayArchiveDay).Single().Id == secondSnapshot.Id &&
           recent.Find(archiveOrder + " 1900-01-01").Count == 0 &&
           recent.Find("ЗК-007/1.Я").Count == 0 &&
           new CutProjectArchiveRecent([recent.Entries[0] with { Name = "Дата 1900-01-01" }], 0)
               .Find("1900-01-01").Count == 0 &&
           recent.Entries.Single(entry => entry.Id == firstSnapshot.Id).OrderNumber is null,
        "Archive search combines order, date and material without inventing legacy orders or dropping leading zeros");
    Console.WriteLine("Local project archive order search PASS: optional JSON order, exact date, legacy and combined terms");
    var comparisonBytes = File.ReadAllBytes(Path.Combine(archivePath, secondSnapshot.Id + ".json"));
    var contestedExport = Path.Combine(persistenceDirectory, "contested-archive-copy.json");
    using (var begin = new Barrier(2))
    {
        Task<string?> ExportAtSameTime(string id) => Task.Run(() =>
        {
            if (!begin.SignalAndWait(TimeSpan.FromSeconds(15)))
                throw new TimeoutException("Two archive exports did not reach publication.");
            try { return laterArchive.ExportCopy(id, contestedExport); }
            catch (IOException) { return null; }
        });
        var completed = await Task.WhenAll(ExportAtSameTime(firstSnapshot.Id), ExportAtSameTime(secondSnapshot.Id));
        var winner = completed.OfType<string>().Single();
        Assert(File.ReadAllBytes(contestedExport).SequenceEqual(
                winner == projectWithDxf.Name ? firstArchiveBytes : comparisonBytes),
            "Competing archive copies must retain exactly the winner's saved bytes");
    }
    Console.WriteLine("Concurrent archive copy publication PASS: exact single snapshot and no replacement");
    var diffSnapshots = laterArchive.Compare(firstSnapshot.Id, secondSnapshot.Id);
    Assert(diffSnapshots.Any(s => s.StartsWith("Название:")) &&
           diffSnapshots.Any(s => s == $"Номер заказа: не задано → «{archiveOrder}».") &&
           diffSnapshots.Any(s => s.Contains("Тестовый Титан")) &&
           !diffSnapshots.Any(s => s.StartsWith("Исходное содержимое") || s.StartsWith("Встроенный DXF")) &&
           firstArchiveBytes.SequenceEqual(File.ReadAllBytes(firstArchiveFile)) &&
           comparisonBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(archivePath, secondSnapshot.Id + ".json"))),
        "Archive comparison reports persisted fields without modifying either saved version");
    try
    {
        _ = laterArchive.Compare(firstSnapshot.Id, firstSnapshot.Id);
        throw new Exception("Archive comparison accepted two identical IDs");
    }
    catch (ArgumentException) { }
    try
    {
        archive.Save(projectWithDxf with { ThicknessMm = double.NaN });
        throw new Exception("Invalid archive save accepted");
    }
    catch (FormatException) { }
    var corruptPath = Path.Combine(archivePath, secondSnapshot.Id + ".json");
    File.WriteAllBytes(corruptPath, [0xff, 0xff, 0x80]);
    try
    {
        _ = laterArchive.Compare(firstSnapshot.Id, secondSnapshot.Id);
        throw new Exception("Archive comparison accepted a damaged snapshot");
    }
    catch (ArgumentException) { }
    var damaged = laterArchive.ListRecent();
    Assert(damaged.Entries.Single().Id == firstSnapshot.Id && damaged.Unreadable == 1 &&
           firstArchiveBytes.SequenceEqual(File.ReadAllBytes(firstArchiveFile)) &&
           File.ReadAllBytes(corruptPath).SequenceEqual(new byte[] {0xff, 0xff, 0x80}),
        "Unreadable archive snapshot is reported without replacing or recovering it silently");
    try
    {
        archive.Open("../project");
        throw new Exception("Unrecognized archive ID was accepted");
    }
    catch (FormatException) { }
    Assert(!Directory.EnumerateFiles(archivePath, ".aicutpro-*.tmp").Any(),
        "Archive has no staging files after successful or refused saves");
    Console.WriteLine("Local project archive PASS: independent snapshots, DXF and assignments, invalid entries retained");

    var archiveExport = Path.Combine(persistenceDirectory, "archive-copy.json");
    Assert(laterArchive.ExportCopy(firstSnapshot.Id, archiveExport) == projectWithDxf.Name &&
           firstArchiveBytes.SequenceEqual(File.ReadAllBytes(archiveExport)) &&
           CutProjectSerializer.Deserialize(File.ReadAllText(archiveExport)).DxfWorkspace == projectWithDxf.DxfWorkspace,
        "An exported archive copy retains exact JSON including embedded DXF and assignments");
    try
    {
        laterArchive.ExportCopy(firstSnapshot.Id, persistencePath);
        throw new Exception("Archive export accepted an occupied destination");
    }
    catch (IOException) { }
    var absentExport = Path.Combine(persistenceDirectory, "invalid-archive-copy.json");
    try
    {
        laterArchive.ExportCopy(secondSnapshot.Id, absentExport);
        throw new Exception("Archive export accepted a damaged source");
    }
    catch (ArgumentException) { }
    Assert(!File.Exists(absentExport) && File.ReadAllText(persistencePath) ==
           CutProjectSerializer.Serialize(renamedProject) &&
           firstArchiveBytes.SequenceEqual(File.ReadAllBytes(firstArchiveFile)) &&
           !Directory.EnumerateFiles(persistenceDirectory, ".aicutpro-*.tmp").Any(),
        "Rejected archive export leaves both destination and original data intact");
    Console.WriteLine("Local project archive export PASS: exact copy, invalid source and overwrite refused");
    for (int i = 0; i < CutProjectArchive.RecentLimit; i++)
    {
        var seed = Path.Combine(archivePath, $"20800101T010000{i:D7}Z-{Guid.NewGuid():N}.json");
        File.WriteAllBytes(seed, firstArchiveBytes);
    }
    var catalog = laterArchive.CaptureCatalog();
    var newestPage = catalog.ReadPage(0);
    var earlierPage = catalog.ReadPage(1);
    Assert(catalog.PageCount == 2 && newestPage.Entries.Count == 30 && newestPage.Unreadable == 0 &&
           newestPage.Entries.All(entry => entry.Id != firstSnapshot.Id) &&
           earlierPage.Entries.Single().Id == firstSnapshot.Id && earlierPage.Unreadable == 1 &&
           earlierPage.Find(projectWithDxf.Name.ToUpperInvariant()).Single().Id == firstSnapshot.Id,
        "An exact old snapshot outside the 30 newest is available, and damage stays page-local");
    var sameFields = laterArchive.Save(projectWithDxf);
    Assert(laterArchive.Compare(firstSnapshot.Id, sameFields.Id).Count == 0,
        "Separate archive records with identical saved fields have no reported differences");
    Console.WriteLine("Local archive comparison PASS: exact versions, equal values, damaged refusal and unchanged bytes");
    Assert(catalog.ReadPage(1).Entries.Single().Id == firstSnapshot.Id &&
           laterArchive.CaptureCatalog().ReadPage(1).Entries.Count == 2 &&
           firstArchiveBytes.SequenceEqual(File.ReadAllBytes(firstArchiveFile)),
        "An added snapshot does not reorder pages already captured or change archived bytes");
    var all = catalog.Search(projectWithDxf.Name.ToUpperInvariant());
    Assert(all.Scanned == 32 && all.Unreadable == 1 && all.Matches.Count == 31 &&
           all.Matches.Last().Id == firstSnapshot.Id &&
           !catalog.Search("absent-exact-archive-name").Matches.Any() &&
           firstArchiveBytes.SequenceEqual(File.ReadAllBytes(firstArchiveFile)),
        "Archive-wide matching omitted an older result, picked a post-capture snapshot, or changed source bytes");
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    try
    {
        _ = catalog.Search(projectWithDxf.Name, cancelled.Token);
        throw new Exception("Cancelled archive-wide search was reported as complete");
    }
    catch (OperationCanceledException) { }
    Console.WriteLine("Local archive wide search PASS: frozen catalog, all pages, corrupt isolation and cancellation");
    Console.WriteLine("Local archive pages PASS: older exact snapshot, fault isolation, stable index");


}
finally
{
    Directory.Delete(persistenceDirectory, recursive: true);
}

bool RejectBundledProject(CutProject changed)
{
    try { CutProjectSerializer.Serialize(changed); return false; }
    catch (FormatException) { return true; }
}
// A1: nested technology JSON is stored as a string inside the main
// project; duplicate keys inside either sidecar must be rejected explicitly.
var legacyWithDuplicateVersion =
    "{\"Version\":999," + bundle.LineAnnotationsJson[1..];
var mixedWithDuplicateVersion =
    "{\"Version\":999," + bundle.MixedAnnotationsJson[1..];
Assert(RejectBundledProject(projectWithDxf with
{
    DxfWorkspace = bundle with { LineAnnotationsJson = legacyWithDuplicateVersion }
}), "Duplicate legacy sidecar version rejected without losing DXF project");
Assert(RejectBundledProject(projectWithDxf with
{
    DxfWorkspace = bundle with { MixedAnnotationsJson = mixedWithDuplicateVersion }
}), "Duplicate mixed sidecar version rejected without reassigning technology");
var mixedWithNestedDuplicate = bundle.MixedAnnotationsJson.Replace(
    "\"SelectedShapeIndex\":1",
    "\"SelectedShapeIndex\":1,\"SelectedShapeIndex\":2",
    StringComparison.Ordinal);
Assert(mixedWithNestedDuplicate != bundle.MixedAnnotationsJson &&
       RejectBundledProject(projectWithDxf with
       {
           DxfWorkspace = bundle with { MixedAnnotationsJson = mixedWithNestedDuplicate }
       }), "Nested duplicate shape index in technology annotation rejected");
Assert(CutProjectSerializer.Deserialize(
    CutProjectSerializer.Serialize(projectWithDxf)).DxfWorkspace is not null,
    "Unmodified legacy and mixed sidecars still reopen successfully");

Assert(RejectBundledProject(projectWithDxf with
{
    DxfWorkspace = bundle with {
        SourceAsciiDxf = bundledAsciiDxf.Replace(
            "40\n20\n50\n270", "40\n21\n50\n270")
    }
}), "Changing embedded source ARC radius rejects stale project technology");
Assert(RejectBundledProject(projectWithDxf with
{
    DxfWorkspace = bundle with {
        SourceAsciiDxf = bundledAsciiDxf.Replace("$INSUNITS\n70\n4", "$INSUNITS\n70\n1")
    }
}), "DXF without declared millimetre units cannot be embedded");
var overlappingBundleLine = new SheetLineAssignmentRegister();
var bundledLine = (DxfLine)bundleSource.Shapes[0];
Assert(overlappingBundleLine.Assign(0, bundledLine.Start, bundledLine.End,
    new SheetLineOperation(SheetOperationKind.OpenThroughCut,
        bundledLine.Start, bundledLine.End,
        Processing: SheetLineProcessingMode.ThroughCut),
    mixedOpenSheet).IsValid, "A conflicting legacy LINE is valid in isolation");
bool rejectedBundledCollision = false;
try
{
    CutProjectDxfWorkspaceCodec.Create(
        bundledAsciiDxf, mixedOpenSheet, overlappingBundleLine,
        new SheetUShapeAssignmentRegister(),
        new SheetChainAssignmentRegister(), bundleMixed);
}
catch (FormatException) { rejectedBundledCollision = true; }
Assert(rejectedBundledCollision,
    "Project cannot embed conflicting legacy LINE and mixed curve assignments");

// The project is reopened through the same public entrypoint users will use.
var serializedBundledProject = CutProjectSerializer.Serialize(projectWithDxf);
var reloadedBundledJson = CutProjectSerializer.Deserialize(serializedBundledProject);
Assert(reloadedBundledJson.DxfWorkspace?.SourceAsciiDxf == bundledAsciiDxf,
    "Full project reopening preserves the exact original ASCII DXF text");
bool RefuseBundledFile(CutProject damaged)
{
    try
    {
        CutProjectSerializer.Deserialize(
            System.Text.Json.JsonSerializer.Serialize(damaged));
        return false;
    }
    catch (FormatException) { return true; }
}
Assert(RefuseBundledFile(projectWithDxf with
{
    DxfWorkspace = bundle with {
        MixedAnnotationsJson = bundle.MixedAnnotationsJson.Replace(
            "\"SelectedShapeIndex\":1", "\"SelectedShapeIndex\":999")
    }
}), "Project restore refuses tampered mixed annotation index");
Assert(RefuseBundledFile(projectWithDxf with
{
    DxfWorkspace = bundle with {
        LineAnnotationsJson = bundle.LineAnnotationsJson.Replace(
            "\"Version\":3", "\"Version\":100")
    }
}), "Project restore refuses unsupported legacy sidecar version");
Assert(RefuseBundledFile(projectWithDxf with
{
    DxfWorkspace = bundle with {
        SourceAsciiDxf = bundledAsciiDxf.Replace(
            "$INSUNITS\n70\n4", "$INSUNITS\n70\n1")
    }
}), "Project restore refuses wrong DXF units even for a valid JSON object");

// B2: independent open components can intersect despite valid local topology.
var crossingLayers = new DxfShape[]
{
    new DxfLine("CUT-A", new Point2(10, 30), new Point2(90, 30)),
    new DxfLine("CUT-B", new Point2(50, 10), new Point2(50, 80))
};
var independentCrossing = DxfIndependentOpenPathReview.Inspect(
    crossingLayers, mixedOpenSheet);
Assert(!independentCrossing.IsValid &&
    independentCrossing.OpenComponentCount == 2 &&
    independentCrossing.Issues.Any(x => x.Contains(
        "intersect or touch", StringComparison.OrdinalIgnoreCase)) &&
    !independentCrossing.CanGenerateMachineCommands,
    "Two individually valid DXF LINE paths crossing on different layers are refused");
var independentClear = DxfIndependentOpenPathReview.Inspect(
    [crossingLayers[0], new DxfLine("CUT-B",
        new Point2(50, 40), new Point2(50, 80))],
    mixedOpenSheet);
Assert(independentClear.IsValid && independentClear.OpenComponentCount == 2,
    "Two disjoint open components on different layers are accepted as separate previews");
var tangentCircleArc = new PreviewPath([
    new PreviewArc(new PreviewPoint(60, 60), 20, 0, 180)
], false);
var tangentLine = new PreviewPath([
    new PreviewLine(new PreviewPoint(40, 80), new PreviewPoint(80, 80))
], false);
Assert(PreviewContourValidator.ValidateDistinctPaths(
    tangentCircleArc, tangentLine).Count > 0,
    "Analytic line-to-arc tangency across independent paths is detected");
Assert(PreviewContourValidator.ValidateDistinctPaths(
    new PreviewPath([new PreviewLine(new PreviewPoint(5, 5),
        new PreviewPoint(25, 5))], false),
    new PreviewPath([new PreviewLine(new PreviewPoint(5, 15),
        new PreviewPoint(25, 15))], false)).Count == 0,
    "Independent separated analytic paths do not produce false collisions");
var sameLayerSeparated = DxfIndependentOpenPathReview.Inspect(
    [new DxfLine("SAME", new Point2(5, 5), new Point2(25, 5)),
     new DxfLine("SAME", new Point2(5, 15), new Point2(25, 15))],
    mixedOpenSheet);
Assert(sameLayerSeparated.IsValid && sameLayerSeparated.OpenComponentCount == 2,
    "Two disconnected, clearly separated same-layer components remain distinct");

// A1/B1: supported bulge geometry remains preview-only but round-trips in
// a project rather than being rejected solely for its explicit warning.
var bulgeProjectDxf =
    "0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n" +
    "0\nSECTION\n2\nENTITIES\n" +
    "0\nLINE\n8\nCURVE\n10\n5\n20\n20\n11\n20\n21\n20\n" +
    "0\nLWPOLYLINE\n8\nCURVE\n90\n2\n70\n0\n" +
    "10\n20\n20\n20\n42\n1\n10\n60\n20\n20\n" +
    "0\nLINE\n8\nCURVE\n10\n60\n20\n20\n11\n70\n21\n20\n" +
    "0\nENDSEC\n0\nEOF\n";
var bulgeProjectDocument = DxfReader.Parse(bulgeProjectDxf);
Assert(bulgeProjectDocument.Shapes.Count == 3 &&
    bulgeProjectDocument.Warnings.Count > 0,
    "Bulged DXF parsing reports preview-only warning as expected");
var bulgeProjectRegistry = new SheetMixedChainAssignmentRegister();
Assert(bulgeProjectRegistry.Assign(
    new SheetMixedChainAnnotation(1, SheetOperationKind.BendReference,
        SheetLineProcessingMode.SurfaceScore),
    bulgeProjectDocument.Shapes, mixedOpenSheet).IsValid,
    "Imported bulge chain is eligible for a display annotation");
var bulgeProjectBundle = CutProjectDxfWorkspaceCodec.Create(
    bulgeProjectDxf, mixedOpenSheet, new SheetLineAssignmentRegister(),
    new SheetUShapeAssignmentRegister(), new SheetChainAssignmentRegister(),
    bulgeProjectRegistry);
var bulgeProjectReopen = CutProjectDxfWorkspaceCodec.Load(
    bulgeProjectBundle, mixedOpenSheet);
Assert(bulgeProjectReopen.Document.Shapes.Count == 3 &&
    bulgeProjectReopen.MixedChains.Count == 1 &&
    !bulgeProjectReopen.MixedChains.CanGenerateMachineCommands,
    "Bulge project preserves complete geometry and preview annotation without CAM");
var parsedIndependent = DxfReader.Parse(
    "0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n" +
    "0\nSECTION\n2\nENTITIES\n" +
    "0\nLINE\n8\nLAYER_A\n10\n10\n20\n30\n11\n90\n21\n30\n" +
    "0\nLINE\n8\nLAYER_B\n10\n50\n20\n10\n11\n50\n21\n80\n" +
    "0\nENDSEC\n0\nEOF\n");
Assert(!DxfIndependentOpenPathReview.Inspect(
    parsedIndependent.Shapes, mixedOpenSheet).IsValid,
    "Real imported cross-layer DXF intersection is diagnosed before CAM");

// B2: independent open operations may cross closed standalone boundaries.
var closedCircleAndOpen = new DxfShape[]
{
    new DxfCircle("HOLE", new Point2(60, 60), 20),
    new DxfLine("MARK", new Point2(10, 60), new Point2(110, 60))
};
Assert(DxfOpenClosedContactReview.Inspect(
    closedCircleAndOpen, mixedOpenSheet).Count > 0,
    "Independent open LINE crossing a closed CIRCLE is explicitly flagged");
Assert(DxfOpenClosedContactReview.Inspect(
    [closedCircleAndOpen[0],
     new DxfLine("MARK", new Point2(10, 10), new Point2(30, 10))],
    mixedOpenSheet).Count == 0,
    "Open LINE separated from CIRCLE is not a false boundary collision");
var closedSquareAndOpen = new DxfShape[]
{
    new DxfPolyline("CLOSED", [
        new Point2(40, 40), new Point2(80, 40),
        new Point2(80, 80), new Point2(40, 80)], true),
    new DxfLine("OPEN", new Point2(20, 60), new Point2(100, 60))
};
Assert(DxfOpenClosedContactReview.Inspect(
    closedSquareAndOpen, mixedOpenSheet).Count > 0,
    "Cross-layer open LINE intersects standalone closed LWPOLYLINE");

// A1: editing the first part must never discard additional project parts.
var editedProject = CutProject.CreateDefault() with
{
    Name = "Edited saved job",
    Sheet = new Sheet(800, 500),
    Material = "Stainless steel",
    ThicknessMm = 2.5,
    Parts = [
        new Part("First changed bracket", 80, 50, 3),
        new Part("Additional plate", 100, 70, 2)
    ]
};
var editedRoundtrip = CutProjectSerializer.Deserialize(
    CutProjectSerializer.Serialize(editedProject));
Assert(editedRoundtrip == editedProject ||
       (editedRoundtrip.Name == editedProject.Name &&
        editedRoundtrip.Parts.Count == 2 &&
        editedRoundtrip.Parts[0] == editedProject.Parts[0] &&
        editedRoundtrip.Parts[1] == editedProject.Parts[1] &&
        editedRoundtrip.Sheet == editedProject.Sheet &&
        editedRoundtrip.Material == editedProject.Material &&
        editedRoundtrip.ThicknessMm == editedProject.ThicknessMm),
    "Project edit/JSON roundtrip preserves both first and additional parts");

// A3: independently stored table dimensions must survive the actual file codec.
{
    var legacy = CutProject.CreateDefault() with { Sheet = new Sheet(5500, 1700) };
    var custom = legacy with { VirtualTable = new Sheet(6200, 2300) };
    var legacyJson = CutProjectSerializer.Serialize(legacy);
    Assert(!legacyJson.Contains("\"VirtualTable\"") &&
           CutProjectSerializer.Deserialize(legacyJson).ResolveVirtualWorkspace().Table ==
               new Sheet(5500, 2000),
           "Legacy project uses default dimensions expanded for its own sheet only");
    var a3Path = Path.Combine(Path.GetTempPath(), $"aicutpro-a3-{Guid.NewGuid():N}.json");
    try
    {
        CutProjectFile.Save(a3Path, custom);
        var loaded = CutProjectSerializer.Deserialize(File.ReadAllText(a3Path));
        Assert(loaded.VirtualTable == new Sheet(6200, 2300) &&
               loaded.ResolveVirtualWorkspace() == new WorkspaceGeometry(
                   new Sheet(6200, 2300), new Sheet(5500, 1700)) &&
               CutProjectSerializer.Deserialize(legacyJson).ResolveVirtualWorkspace().Table ==
                   new Sheet(5500, 2000),
               "Reopening an explicit job and then a legacy job does not leak workspace state");
        var json = File.ReadAllText(a3Path);
        Assert(!json.Contains("WorkOrigin") && !json.Contains("Head") && !json.Contains("Motion"),
               "Table persistence does not serialize virtual head/controller state");
        foreach (var invalidTable in new[] {
            new Sheet(5499,2300), new Sheet(6200,1699), new Sheet(6200,0),
            new Sheet(double.NaN,2300), new Sheet(100001,2300) })
        {
            bool refused = false;
            try { CutProjectFile.Save(a3Path, custom with { VirtualTable = invalidTable }); }
            catch (FormatException) { refused = true; }
            Assert(refused && File.ReadAllText(a3Path) == json,
                   "Invalid explicit table never overwrites the existing project file");
        }
        bool invalidRead = false;
        try { _ = CutProjectSerializer.Deserialize(json.Replace("6200", "5499")); }
        catch (FormatException) { invalidRead = true; }
        Assert(invalidRead, "Opening invalid stored dimensions fails without expanding an explicit table");
    }
    finally { File.Delete(a3Path); }
}

// The GUI fixture is emitted from the validated public project codec,
 // never hand-assembled JSON. It is disposable CI data, not a repo asset.
var projectFixtureDirectory = Environment.GetEnvironmentVariable("AI_CUTPRO_CI_DXF_DIR");
if (!string.IsNullOrWhiteSpace(projectFixtureDirectory))
{
    Directory.CreateDirectory(projectFixtureDirectory);
    File.WriteAllText(
        Path.Combine(projectFixtureDirectory, "embedded_gui_project.json"),
        CutProjectSerializer.Serialize(projectWithDxf));
    File.WriteAllText(
        Path.Combine(projectFixtureDirectory, "embedded_gui_conflict.json"),
        conflictingProjectJson);
    // Closed contour fixture for direct CAD editing; the open-chain fixture
    // above deliberately cannot pass the closed-contour topology gate.
    var closedEditSource = CurvedEnvelopeDxf(
        "0\nLINE\n8\nOUTER\n10\n10\n20\n10\n11\n190\n21\n10\n" +
        "0\nLINE\n8\nOUTER\n10\n190\n20\n10\n11\n190\n21\n120\n" +
        "0\nLINE\n8\nOUTER\n10\n190\n20\n120\n11\n10\n21\n120\n" +
        "0\nLINE\n8\nOUTER\n10\n10\n20\n120\n11\n10\n21\n10\n");
    var closedEditDocument = DxfReader.Parse(closedEditSource);
    Assert(PreviewCircleHoleEditor.AddHole(closedEditDocument, new PreviewPoint(100,50), 20)
        .Shapes.OfType<DxfCircle>().Single().Radius == 10,
        "Windows annotated GUI fixture accepts the same default edit in the core");
    var directLine = (DxfLine)closedEditDocument.Shapes[0];
    var directLineAnnotations = new SheetLineAssignmentRegister();
    Assert(directLineAnnotations.Assign(0, directLine.Start, directLine.End,
        new SheetLineOperation(SheetOperationKind.BendReference, directLine.Start, directLine.End,
                               Processing: SheetLineProcessingMode.NoCut), mixedOpenSheet).IsValid,
        "Windows direct edit fixture starts with a valid nonempty LINE annotation");
    var closedEditProject = projectWithDxf with
    {
        DxfWorkspace = CutProjectDxfWorkspaceCodec.Create(closedEditSource, mixedOpenSheet,
            directLineAnnotations, new SheetUShapeAssignmentRegister(),
            new SheetChainAssignmentRegister(), new SheetMixedChainAssignmentRegister())
    };
    File.WriteAllText(Path.Combine(projectFixtureDirectory, "embedded_gui_edit.json"),
        CutProjectSerializer.Serialize(closedEditProject));
}

Console.WriteLine("AI CutPro core checks passed.");
