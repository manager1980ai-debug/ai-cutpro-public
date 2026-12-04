using System.Text;

namespace AICutPro.Core;

/// <summary>Atomically publishes already verified drawing text only at a new local .dxf path.</summary>
public static class PreviewDxfFile
{
    public static async Task SaveNewAsync(string path, string geometryText, Action? ensureCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(geometryText);
        path = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(path), ".dxf", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Выберите отдельный локальный файл с расширением .dxf.", nameof(path));
        if (File.Exists(path) || Directory.Exists(path))
            throw new IOException("Файл уже существует. Выберите новое имя DXF.");
        var parent = Path.GetDirectoryName(path) ?? throw new IOException("Не найдена папка для DXF.");
        var temp = Path.Combine(parent, $".aicutpro-dxf-{Guid.NewGuid():N}.tmp");
        bool ownsTemp = false;
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                ownsTemp = true;
                var encoded = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                    .GetBytes(geometryText);
                await stream.WriteAsync(encoded);
                await stream.FlushAsync();
            }
            // Recheck the UI snapshot at commit time, after asynchronous I/O.
            ensureCurrent?.Invoke();
            try { File.Move(temp, path, overwrite: false); }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path))
            {
                throw new IOException("Файл уже существует. Выберите новое имя DXF.");
            }
            ownsTemp = false;
        }
        finally
        {
            if (ownsTemp)
                File.Delete(temp);
        }
    }
}
