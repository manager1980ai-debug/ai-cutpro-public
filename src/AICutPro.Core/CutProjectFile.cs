using System.Text;

namespace AICutPro.Core;

/// <summary>
/// Local project-file persistence. A complete validated JSON snapshot is written
/// to a sibling temporary file before replacing the destination. Never truncate
/// an existing project to prepare a write. No CAM or machine commands.
/// </summary>
public static class CutProjectFile
{
    public static void Save(string path, CutProject project)
    {
        // Validation precedes any filesystem modification.
        WriteSnapshot(path, CutProjectSerializer.Serialize(project), overwrite: true);
    }

    internal static void WriteSnapshot(string path, string json, bool overwrite)
    {
        var fullPath = Path.GetFullPath(path);
        var folder = Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("Project destination requires a directory.", nameof(path));
        var temporaryPath = Path.Combine(folder,
            ".aicutpro-" + Guid.NewGuid().ToString("N") + ".tmp");
        var ownsTemporaryFile = false;
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew,
                       FileAccess.Write, FileShare.None))
            {
                ownsTemporaryFile = true;
                using (var writer = new StreamWriter(stream,
                           new UTF8Encoding(false, true), 8192, leaveOpen: true))
                {
                    writer.Write(json);
                    writer.Flush();
                }
                stream.Flush(flushToDisk: true);
            }

            if (overwrite)
            {
                // Explicit Save/Save As may replace the destination; staging
                // stays in its own directory to avoid copy or truncation.
                File.Move(temporaryPath, fullPath, overwrite: true);
                ownsTemporaryFile = false;
            }
            else
                ownsTemporaryFile = !LocalAtomicFile.PublishStagedNew(temporaryPath, fullPath);
        }
        finally
        {
            if (ownsTemporaryFile)
            {
                try { File.Delete(temporaryPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
