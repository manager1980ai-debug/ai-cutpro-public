using AICutPro.App;
using AICutPro.Core;

// Synthetic diagram label fixture only: "125.5" followed by "30" on the same row.
var source = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "printed-sizes.png"));
var executable = LocalScanNumberReader.FindExecutable()
    ?? throw new InvalidOperationException("The test runner must install local Tesseract with eng.");
var one = await LocalScanNumberReader.ReadAsync(executable, source, new ScanImageRegion(0, 0, 0.6, 1));
if (one?.Millimetres != 125.5)
    throw new InvalidOperationException($"Expected 125.5 from the boxed printed dimension; got {one}.");
if (await LocalScanNumberReader.ReadAsync(executable, source, new ScanImageRegion(0, 0, 1, 1)) is not null)
    throw new InvalidOperationException("The reader must refuse a box with two printed dimensions.");
Console.WriteLine("Local scan OCR PASS: cropped 125.5 recognized; the two-label box refused.");
