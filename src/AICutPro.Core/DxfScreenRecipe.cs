using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AICutPro.Core;

public sealed record DxfScreenRecipeSelection(string Name, ReadOnlyMemory<byte> Bytes,
    int Quantity = 1, bool KeepSourceOrientation = false);

public sealed record DxfScreenRecipeSource(
    [property: JsonRequired] string Name,
    [property: JsonRequired] string Sha256,
    [property: JsonRequired] int Quantity,
    [property: JsonRequired] bool KeepSourceOrientation);

/// <summary>Local, non-executable recipe. Does not contain source paths or DXF bytes.</summary>
public sealed record DxfScreenRecipe(
    [property: JsonRequired] string Kind,
    [property: JsonRequired] int Version,
    [property: JsonRequired] double WidthMm,
    [property: JsonRequired] double HeightMm,
    [property: JsonRequired] double ToleranceMm,
    [property: JsonRequired] int ClearanceMm,
    [property: JsonRequired] bool AllowQuarterTurn,
    [property: JsonRequired] IReadOnlyList<DxfScreenRecipeSource> Sources,
    [property: JsonRequired] string LayoutSha256);

/// <summary>Embedded projects use the same strict JSON recipe as the standalone file.</summary>
public sealed class EmbeddedScreenRecipeConverter : JsonConverter<DxfScreenRecipe>
{
    public override DxfScreenRecipe Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var raw = document.RootElement.GetRawText();
        if (raw.Length > DxfScreenRecipeCodec.MaxRecipeBytes)
            throw new FormatException("Файл настроек экранной раскладки не может быть больше 32 КБ.");
        return DxfScreenRecipeCodec.Deserialize(System.Text.Encoding.UTF8.GetBytes(raw));
    }

    public override void Write(Utf8JsonWriter writer, DxfScreenRecipe value, JsonSerializerOptions options)
    {
        using var document = JsonDocument.Parse(DxfScreenRecipeCodec.Serialize(value));
        document.RootElement.WriteTo(writer);
    }
}

public static class DxfScreenRecipeCodec
{
    private const string RecipeKind = "ai-cutpro-screen-layout";
    private const int Version = 1;
    public const int MaxRecipeBytes = 32_768;
    public const int MaxSourceBytes = 8_000_000;
    public const int MaxBatchBytes = 24_000_000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8,
        WriteIndented = true,
    };

    public static (DxfScreenRecipe Recipe, DxfVirtualContourResult Preview) Capture(
        IReadOnlyList<DxfScreenRecipeSelection> selections, Sheet sheet, double toleranceMm,
        int clearanceMm, bool allowQuarterTurn)
    {
        ArgumentNullException.ThrowIfNull(selections);
        ArgumentNullException.ThrowIfNull(sheet);
        ValidateCount(selections.Count);
        if (selections.Any(s => s is null))
            throw new FormatException("Не задан один из источников экранной раскладки.");
        var supplied = Snapshot(selections.Select(s => s.Bytes).ToArray());
        var sources = selections.Select((source, i) => new DxfScreenRecipeSource(
            source.Name, supplied[i].Digest, source.Quantity, source.KeepSourceOrientation)).ToArray();
        var recipe = new DxfScreenRecipe(RecipeKind, Version, sheet.WidthMm, sheet.HeightMm,
            toleranceMm, clearanceMm, allowQuarterTurn, Array.AsReadOnly(sources), new string('0', 64));
        Validate(recipe);
        var preview = BuildBaseline(recipe, ReadInputs(recipe, supplied.Select(s => s.Bytes).ToArray()));
        return (recipe with { LayoutSha256 = Fingerprint(preview) }, preview);
    }

    /// <summary>Rebuilds from explicitly selected bytes, in saved order even if picked out of order.</summary>
    public static DxfVirtualContourResult Replay(DxfScreenRecipe recipe,
        IReadOnlyList<ReadOnlyMemory<byte>> selectedSources) => PrepareReplay(recipe, selectedSources).Preview;

    /// <summary>
    /// After source and saved placement verification, compares alternate sizes with the same in-memory
    /// documents, quantity, orientation and clearance. It does not update the recipe.
    /// </summary>
    public static (DxfVirtualContourResult Preview, Func<Sheet, DxfVirtualContourResult> Compare)
        PrepareReplay(DxfScreenRecipe recipe, IReadOnlyList<ReadOnlyMemory<byte>> selectedSources)
    {
        Validate(recipe);
        ArgumentNullException.ThrowIfNull(selectedSources);
        if (selectedSources.Count != recipe.Sources.Count)
            throw new FormatException("Выберите все исходные DXF из сохранённого набора.");
        var supplied = Snapshot(selectedSources).GroupBy(source => source.Digest, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => new Queue<byte[]>(group.Select(item => item.Bytes)),
                StringComparer.Ordinal);
        var ordered = new List<byte[]>(recipe.Sources.Count);
        foreach (var source in recipe.Sources)
        {
            if (!supplied.TryGetValue(source.Sha256, out var matches) || !matches.TryDequeue(out var content))
                throw new FormatException($"Изменён или не выбран исходный DXF «{source.Name}».");
            ordered.Add(content);
        }
        var inputs = ReadInputs(recipe, ordered);
        var preview = BuildBaseline(recipe, inputs);
        if (!string.Equals(Fingerprint(preview), recipe.LayoutSha256, StringComparison.Ordinal))
            throw new FormatException("Раскладка отличается от сохранённой. Постройте и проверьте новую раскладку.");
        var tolerance = recipe.ToleranceMm;
        var turn = recipe.AllowQuarterTurn;
        var clearance = recipe.ClearanceMm;
        return (preview, alternate => DxfVirtualContourPreview.BuildBatch(inputs, alternate, tolerance, turn, clearance));
    }

    public static byte[] Serialize(DxfScreenRecipe recipe)
    {
        Validate(recipe);
        var result = JsonSerializer.SerializeToUtf8Bytes(recipe, JsonOptions);
        if (result.Length > MaxRecipeBytes)
            throw new FormatException("Файл настроек экранной раскладки слишком большой.");
        return result;
    }

    public static async Task SaveNewAsync(string path, DxfScreenRecipe recipe, Action? ensureCurrent = null)
    {
        var bytes = Serialize(recipe);
        path = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Для настроек экранной раскладки нужен отдельный файл .json.", nameof(path));
        var parent = Path.GetDirectoryName(path) ?? throw new IOException("Не найдена папка для настроек раскладки.");
        if (File.Exists(path) || Directory.Exists(path))
            throw new IOException("Файл уже существует. Выберите новое имя для настроек раскладки.");
        var temp = Path.Combine(parent, $".aicutpro-recipe-{Guid.NewGuid():N}.tmp");
        bool ownsTemp = false;
        try
        {
            ensureCurrent?.Invoke();
            await using (var stream = new FileStream(temp, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                ownsTemp = true;
                await stream.WriteAsync(bytes);
                await stream.FlushAsync();
            }
            ensureCurrent?.Invoke();
            try { File.Move(temp, path, overwrite: false); }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path))
            {
                throw new IOException("Файл уже существует. Выберите новое имя для настроек раскладки.");
            }
            ownsTemp = false;
        }
        finally
        {
            if (ownsTemp) File.Delete(temp);
        }
    }

    public static DxfScreenRecipe Deserialize(ReadOnlyMemory<byte> json)
    {
        if (json.Length is < 1 or > MaxRecipeBytes)
            throw new FormatException("Недопустимый размер файла настроек экранной раскладки.");
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            RequireUniqueMembers(document.RootElement);
            var parsed = document.RootElement.Deserialize<DxfScreenRecipe>(JsonOptions);
            if (parsed is null)
                throw new FormatException("В файле нет настроек экранной раскладки.");
            Validate(parsed);
            return parsed with { Sources = Array.AsReadOnly(parsed.Sources.ToArray()) };
        }
        catch (JsonException ex)
        {
            throw new FormatException("Не удалось прочитать файл настроек экранной раскладки.", ex);
        }
    }

    private static void RequireUniqueMembers(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in node.EnumerateObject())
            {
                if (!names.Add(member.Name))
                    throw new FormatException("В настройках экранной раскладки повторяется поле.");
                RequireUniqueMembers(member.Value);
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
            foreach (var entry in node.EnumerateArray())
                RequireUniqueMembers(entry);
    }

    private static void ValidateCount(int count)
    {
        if (count is < 2 or > DxfVirtualContourPreview.MaxDisplaySources)
            throw new FormatException("Недопустимое число исходных DXF в настройках экранной раскладки.");
    }

    private static void Validate(DxfScreenRecipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        if (recipe.Kind != RecipeKind || recipe.Version != Version)
            throw new FormatException("Неизвестный тип или версия файла настроек экранной раскладки.");
        if (!IsDimension(recipe.WidthMm) || !IsDimension(recipe.HeightMm) ||
            !double.IsFinite(recipe.ToleranceMm) || recipe.ToleranceMm is < 0.0001 or > 1 ||
            recipe.ClearanceMm is < DxfVirtualContourPreview.MinDisplayClearanceMm
                or > DxfVirtualContourPreview.MaxDisplayClearanceMm || !IsDigest(recipe.LayoutSha256))
            throw new FormatException("Недопустимые параметры сохранённой экранной раскладки.");
        if (recipe.Sources is null)
            throw new FormatException("В файле нет списка исходных DXF.");
        ValidateCount(recipe.Sources.Count);
        if (recipe.Sources.Any(source => source is null || !IsSourceName(source.Name) ||
            !IsDigest(source.Sha256) || source.Quantity is < 1 or > DxfVirtualContourPreview.MaxDisplayCopies) ||
            recipe.Sources.Sum(source => source.Quantity) > DxfVirtualContourPreview.MaxDisplayCopies)
            throw new FormatException("Недопустимое имя, контрольная сумма или количество исходных DXF.");
    }

    private static bool IsDimension(double value) => double.IsFinite(value) && value is > 0 and <= 100_000;
    private static bool IsDigest(string? hash) => hash is { Length: 64 } &&
        hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static bool IsSourceName(string? name) => !string.IsNullOrWhiteSpace(name) &&
        name.Length <= 255 && name.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase) &&
        !name.Any(c => c is '/' or '\\' or ':' || char.IsControl(c) ||
                      char.GetUnicodeCategory(c) == UnicodeCategory.Format);

    private static (string Digest, byte[] Bytes)[] Snapshot(IReadOnlyList<ReadOnlyMemory<byte>> originals)
    {
        ValidateCount(originals.Count);
        if (originals.Any(bytes => bytes.Length is < 1 or > MaxSourceBytes) ||
            originals.Sum(bytes => (long)bytes.Length) > MaxBatchBytes)
            throw new FormatException("Лимит: 8 МБ на DXF, 24 МБ на весь набор.");
        return originals.Select(memory =>
        {
            var bytes = memory.ToArray();
            return (Hash(bytes), bytes);
        }).ToArray();
    }

    private static DxfDisplayInput[] ReadInputs(DxfScreenRecipe recipe, IReadOnlyList<byte[]> originals) =>
        recipe.Sources.Select((source, i) => new DxfDisplayInput(source.Name,
            DxfFileReader.Read(originals[i]).Document, source.Quantity)
            { KeepSourceOrientation = source.KeepSourceOrientation }).ToArray();

    private static DxfVirtualContourResult BuildBaseline(DxfScreenRecipe recipe, DxfDisplayInput[] inputs)
    {
        var preview = DxfVirtualContourPreview.BuildBatch(inputs, new Sheet(recipe.WidthMm, recipe.HeightMm),
            recipe.ToleranceMm, recipe.AllowQuarterTurn, recipe.ClearanceMm);
        if (!preview.IsReadyForDisplay || preview.CanStartMachine || preview.CopyLayout is null)
            throw new FormatException("Экранная раскладка не подтверждена. " + string.Join("; ", preview.Issues));
        return preview;
    }

    private static string Fingerprint(DxfVirtualContourResult preview)
    {
        static double Rounded(double value) => Math.Round(value, 6, MidpointRounding.ToEven);
        // Tie recipe version 1 to ordered screen envelopes at 0.000001 mm and to
        // their ring ownership. Raw vertices are reverified from the digests.
        var layout = preview.CopyLayout!;
        return Hash(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Copies = layout.Copies.Select(c => new { c.Number, c.SourceNumber, c.QuarterTurn,
                MinX = Rounded(c.MinX), MinY = Rounded(c.MinY), MaxX = Rounded(c.MaxX), MaxY = Rounded(c.MaxY) }),
            Rings = preview.Frames.Select(f => new { f.CopyNumber, f.SourceNumber, f.RingIndex, f.ParentIndex, f.Depth }),
        }));
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
