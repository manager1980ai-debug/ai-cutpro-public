using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AICutPro.Core;
using SkiaSharp;

namespace AICutPro.App;

internal static class LocalScanNumberReader
{
    internal static string? FindExecutable()
    {
        // Never resolve an executable from a scan's folder or arbitrary PATH entries.
        var candidates = OperatingSystem.IsWindows()
            ? new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                      Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }
                .Where(x => !string.IsNullOrEmpty(x))
                .Select(x => Path.Combine(x, "Tesseract-OCR", "tesseract.exe"))
            : new[] { "/usr/bin/tesseract", "/usr/local/bin/tesseract", "/opt/homebrew/bin/tesseract" };
        return candidates.FirstOrDefault(File.Exists);
    }

    internal static async Task<ScanNumberCandidate?> ReadAsync(
        string executable, byte[] scan, ScanImageRegion region, string? tessdataPath = null)
    {
        using var bitmap = SKBitmap.Decode(scan);
        if (bitmap is null || region.ToPixels(bitmap.Width, bitmap.Height) is not { } pixels ||
            pixels.Width > 800 || pixels.Height > 350)
            return null;
        // White margin and a little scale help with tightly cropped small labels.
        var ratio = Math.Clamp(72.0 / pixels.Height, 1, 3);
        var width = (int)Math.Ceiling(pixels.Width * ratio);
        var height = (int)Math.Ceiling(pixels.Height * ratio);
        using var canvasBitmap = new SKBitmap(width + 24, height + 24);
        using (var canvas = new SKCanvas(canvasBitmap))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(bitmap, new SKRect(pixels.X, pixels.Y,
                pixels.X + pixels.Width, pixels.Y + pixels.Height),
                new SKRect(12, 12, 12 + width, 12 + height));
        }
        using var encoded = canvasBitmap.Encode(SKEncodedImageFormat.Png, 100);
        if (encoded is null) return null;
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(executable)!
            }
        };
        foreach (var arg in new[] { "stdin", "stdout", "-l", "eng", "--psm", "7" })
            process.StartInfo.ArgumentList.Add(arg);
        if (tessdataPath is not null)
        {
            process.StartInfo.ArgumentList.Add("--tessdata-dir");
            // Windows starts the child with a Unicode working directory. Pass the
            // bundled model folder as an ASCII relative argument so the native
            // CLI does not have to decode the user's installation/profile name.
            var bundledData = Path.Combine(process.StartInfo.WorkingDirectory, "tessdata");
            var useRelative = OperatingSystem.IsWindows() && string.Equals(
                Path.GetFullPath(tessdataPath), bundledData, StringComparison.OrdinalIgnoreCase);
            process.StartInfo.ArgumentList.Add(useRelative ? "tessdata" : tessdataPath);
        }
        process.StartInfo.ArgumentList.Add("-c");
        process.StartInfo.ArgumentList.Add("tessedit_create_tsv=1");
        // Use the system installation's own language assets, not an inherited user directory.
        process.StartInfo.Environment.Remove("TESSDATA_PREFIX");
        try
        {
            if (!process.Start()) return null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(encoded.ToArray(), timeout.Token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(timeout.Token);
                await stderr;
                var output = await stdout;
                return process.ExitCode == 0 ? ScanNumberCandidate.FromTesseractTsv(output) : null;
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or
            InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }
}
