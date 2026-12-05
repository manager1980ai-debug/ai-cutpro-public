using System.ComponentModel;
using System.Runtime.InteropServices;

namespace AICutPro.Core;

/// <summary>Publish complete bytes only at a new path; no replacement fallback.</summary>
internal static class LocalAtomicFile
{
    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int LinkLinux([MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath);

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "link", SetLastError = true)]
    private static extern int LinkMacOS([MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath);

    internal static void PublishNew(string full, ReadOnlySpan<byte> bytes)
    {
        if (File.Exists(full) || Directory.Exists(full))
            throw new IOException("Файл или папка с этим именем уже существует.");
        var directory = Path.GetDirectoryName(full) ?? throw new IOException("Не найдена папка для нового файла.");
        var stage = Path.Combine(directory, $".aicutpro-new-file-{Guid.NewGuid():N}.tmp");
        var ownsStage = false;
        try
        {
            using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsStage = true;
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            ownsStage = !PublishStagedNew(stage, full);
        }
        finally
        {
            if (ownsStage) File.Delete(stage);
        }
    }

    /// <summary>
    /// Publish a complete, closed sibling staging file to an unoccupied destination.
    /// Returns true if staging was moved, false if the caller still owns its staging name.
    /// </summary>
    internal static bool PublishStagedNew(string stage, string full)
    {
        if (OperatingSystem.IsWindows())
        {
            File.Move(stage, full, overwrite: false);
            return true;
        }
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("Нет безопасной публикации файла на этой ОС.");

        // A separate POSIX existence test followed by rename can overwrite a winner.
        // link() atomically reserves the destination only if absent.
        var result = OperatingSystem.IsMacOS() ? LinkMacOS(stage, full) : LinkLinux(stage, full);
        if (result != 0)
            throw new IOException("Не удалось создать новый файл без перезаписи.",
                new Win32Exception(Marshal.GetLastPInvokeError()));
        return false;
    }

}
