using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AICutPro.Core;

public sealed record OfflineActivationRequest(Guid InstallationId, Guid RequestId);

/// <summary>Privacy-minimal unsigned request. It does not purchase, prove identity, or activate a license.</summary>
public static class OfflineActivationRequestFile
{
    private const string Product = "AI-CutPro";
    private const int Version = 1;
    public const int MaxBytes = 1_024;

    public static OfflineActivationRequest Create(Guid installationId)
    {
        if (installationId == Guid.Empty)
            throw new ArgumentException("ID установки не задан.", nameof(installationId));
        return new(installationId, Guid.NewGuid());
    }

    public static byte[] Serialize(OfflineActivationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.InstallationId == Guid.Empty || request.RequestId == Guid.Empty)
            throw new FormatException("Не задан ID установки или запроса.");
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            product = Product, schema = Version, installationId = request.InstallationId.ToString("D"),
            requestId = request.RequestId.ToString("D")
        });
    }

    public static OfflineActivationRequest Deserialize(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length is < 1 or > MaxBytes)
            throw new FormatException("Недопустимый размер файла запроса активации.");
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 2 });
            var root = doc.RootElement;
            RequireFields(root, "product", "schema", "installationId", "requestId");
            if (root.GetProperty("product").GetString() != Product || root.GetProperty("schema").GetInt32() != Version)
                throw new FormatException("Неизвестный продукт или формат запроса активации.");
            return new(ReadId(root.GetProperty("installationId")), ReadId(root.GetProperty("requestId")));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new FormatException("Некорректный файл запроса активации.", ex);
        }
    }

    public static OfflineActivationRequest Read(string path) =>
        Deserialize(ActivationLocalFile.ReadBounded(ActivationLocalFile.FullJsonPath(path), MaxBytes));

    public static void SaveNew(string path, OfflineActivationRequest request) =>
        ActivationLocalFile.PublishNew(ActivationLocalFile.FullJsonPath(path), Serialize(request));

    internal static void RequireFields(JsonElement root, params string[] exact)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new FormatException("Ожидается объект JSON.");
        var missing = new HashSet<string>(exact, StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
            if (!missing.Remove(property.Name)) throw new FormatException("Лишнее или повторное поле JSON.");
        if (missing.Count != 0) throw new FormatException("Не хватает обязательного поля JSON.");
    }

    internal static Guid ReadId(JsonElement field)
    {
        var str = field.GetString();
        if (!Guid.TryParseExact(str, "D", out var value) || value == Guid.Empty || value.ToString("D") != str)
            throw new FormatException("Некорректный идентификатор.");
        return value;
    }
}

/// <summary>One randomly generated identifier for a caller-selected local installation file, not a hardware fingerprint.</summary>
public static class LocalInstallationIdentity
{
    private const int MaxBytes = 256;

    public static Guid GetOrCreate(string path)
    {
        var full = ActivationLocalFile.FullJsonPath(path);
        try { return ReadExisting(full); }
        catch (FileNotFoundException) { }
        var id = Guid.NewGuid();
        var content = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, installationId = id.ToString("D") });
        try
        {
            ActivationLocalFile.PublishNew(full, content);
            return id;
        }
        catch (IOException) when (File.Exists(full))
        {
            // Another launch won the non-overwriting move. Never replace its ID.
            return ReadExisting(full);
        }
    }

    private static Guid ReadExisting(string full)
    {
        var bytes = ActivationLocalFile.ReadBounded(full, MaxBytes);
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 2 });
            var root = doc.RootElement;
            OfflineActivationRequestFile.RequireFields(root, "schema", "installationId");
            if (root.GetProperty("schema").GetInt32() != 1)
                throw new FormatException("Неизвестный формат ID установки.");
            return OfflineActivationRequestFile.ReadId(root.GetProperty("installationId"));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new FormatException("Некорректный файл ID установки. Он не был заменён.", ex);
        }
    }
}

internal static class ActivationLocalFile
{
    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int LinkLinux([MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath);

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "link", SetLastError = true)]
    private static extern int LinkMacOS([MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath);

    internal static string FullJsonPath(string path)
    {
        var full = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(full), ".json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Для активации нужен отдельный файл JSON.", nameof(path));
        return full;
    }

    internal static byte[] ReadBounded(string path, int maxBytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var buffer = new byte[maxBytes + 1];
        var read = stream.ReadAtLeast(buffer, buffer.Length, false);
        if (read is 0 || read > maxBytes)
            throw new FormatException("Недопустимый размер файла активации.");
        return buffer.AsSpan(0, read).ToArray();
    }

    internal static void PublishNew(string full, ReadOnlySpan<byte> bytes)
    {
        if (File.Exists(full) || Directory.Exists(full))
            throw new IOException("Файл или папка с этим именем уже существует.");
        var directory = Path.GetDirectoryName(full) ?? throw new IOException("Не найдена папка для файла активации.");
        var stage = Path.Combine(directory, $".aicutpro-activation-{Guid.NewGuid():N}.tmp");
        var ownsStage = false;
        try
        {
            using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsStage = true;
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            if (OperatingSystem.IsWindows())
            {
                File.Move(stage, full, overwrite: false);
                ownsStage = false;
            }
            else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                // A plain POSIX rename can overwrite a winner between a separate
                // existence test and rename. link() creates the final name only
                // if absent, atomically, on the same local filesystem.
                var result = OperatingSystem.IsMacOS() ? LinkMacOS(stage, full) : LinkLinux(stage, full);
                if (result != 0)
                    throw new IOException("Не удалось создать новый файл без перезаписи.",
                        new Win32Exception(Marshal.GetLastPInvokeError()));
                // Both names point at the complete content; finally drops the temp name.
            }
            else
                throw new PlatformNotSupportedException("Нет безопасной публикации файла на этой ОС.");
        }
        finally
        {
            if (ownsStage) File.Delete(stage);
        }
    }
}
