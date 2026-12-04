using System.Globalization;
using AICutPro.Core;
using SkiaSharp;

namespace AICutPro.App;

/// <summary>A bounded, raster-only review of the entire verified screen arrangement.</summary>
public static class DxfScreenLayoutPng
{
    private const int Width = 1200, Height = 820;
    private const float Margin = 56, DrawingTop = 137, DrawingHeight = 600;
    private static readonly SKColor Material = new(75, 213, 244);
    private static readonly SKColor Cutout = new(247, 126, 187);
    private static readonly SKColor FrameColor = new(125, 150, 178);

    public static void SaveNew(string path, DxfVirtualContourResult preview, Sheet sheet)
    {
        if (!preview.IsReadyForDisplay || preview.CopyLayout is not { } layout || preview.SheetMetrics is null ||
            !double.IsFinite(sheet.WidthMm) || !double.IsFinite(sheet.HeightMm) ||
            sheet.WidthMm <= 0 || sheet.HeightMm <= 0)
            throw new ArgumentException("Для снимка нужна успешная экранная раскладка.", nameof(preview));
        path = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Для снимка нужен отдельный файл .png.", nameof(path));

        using var bitmap = new SKBitmap(Width, Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bitmap);
        using var typeface = SKTypeface.FromFamilyName("Arial");
        using var paint = new SKPaint { IsAntialias = true, Typeface = typeface, StrokeWidth = 2.4f };
        canvas.Clear(new SKColor(16, 25, 38));

        void Text(string content, float x, float y, float size, SKColor color)
        {
            paint.Style = SKPaintStyle.Fill;
            paint.TextSize = size;
            paint.Color = color;
            canvas.DrawText(content, x, y, paint);
        }

        Text("AI CutPro: экранная раскладка DXF", Margin, 48, 30, SKColors.White);
        Text("Только для просмотра. Не программа резки.", Margin, 82, 23, new SKColor(255, 206, 105));
        var sheetLabel = string.Create(CultureInfo.InvariantCulture,
            $"Лист {sheet.WidthMm:0.###} × {sheet.HeightMm:0.###} мм · размещений: {layout.Copies.Count} · колец: {preview.Frames.Count}");
        Text(sheetLabel, Margin, 112, 20, SKColors.White);

        var scale = Math.Min((Width - 2 * Margin) / sheet.WidthMm, DrawingHeight / sheet.HeightMm);
        var left = (Width - sheet.WidthMm * scale) / 2;
        var top = DrawingTop + (DrawingHeight - sheet.HeightMm * scale) / 2;
        SKPoint Project(double x, double y) => new((float)(left + x * scale),
            (float)(top + (sheet.HeightMm - y) * scale));
        SKRect Rect(double minX, double minY, double maxX, double maxY)
        {
            var a = Project(minX, maxY);
            var b = Project(maxX, minY);
            return new SKRect(a.X, a.Y, b.X, b.Y);
        }
        var sheetBounds = Rect(0, 0, sheet.WidthMm, sheet.HeightMm);
        paint.Color = new SKColor(25, 42, 59);
        canvas.DrawRect(sheetBounds, paint);
        paint.Style = SKPaintStyle.Stroke;
        paint.Color = FrameColor;
        canvas.DrawRect(sheetBounds, paint);

        canvas.Save();
        canvas.ClipRect(sheetBounds);
        paint.StrokeWidth = 1;
        foreach (var copy in layout.Copies)
            canvas.DrawRect(Rect(copy.MinX, copy.MinY, copy.MaxX, copy.MaxY), paint);
        paint.StrokeWidth = 2.4f;
        foreach (var frame in preview.Frames)
        {
            if (frame.Polyline.Count < 2) continue;
            using var outline = new SKPath();
            var first = frame.Polyline[0];
            outline.MoveTo(Project(first.X, first.Y));
            for (int i = 1; i < frame.Polyline.Count; i++)
            {
                var point = frame.Polyline[i];
                outline.LineTo(Project(point.X, point.Y));
            }
            paint.Color = frame.IsMaterialBoundary ? Material : Cutout;
            canvas.DrawPath(outline, paint);
        }
        canvas.Restore();
        Text("Голубой: материал", Margin, 780, 20, Material);
        Text("Розовый: вырезы", 290, 780, 20, Cutout);

        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100) ??
            throw new IOException("Не удалось создать PNG.");
        var directory = Path.GetDirectoryName(path) ?? throw new IOException("Не найдена папка для снимка.");
        var temp = Path.Combine(directory, $".aicutpro-screen-{Guid.NewGuid():N}.tmp");
        var ownsTemp = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemp = true;
                encoded.SaveTo(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: false);
            ownsTemp = false;
        }
        finally
        {
            if (ownsTemp)
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
