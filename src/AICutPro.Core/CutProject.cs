using System.Text.Json;
using System.Text.Json.Serialization;

namespace AICutPro.Core;

/// <summary>
/// Editable project data in millimetres. This is not a machine program.
/// </summary>
public sealed record CutProject(
    int FormatVersion,
    string Name,
    Sheet Sheet,
    List<Part> Parts,
    string Material,
    double ThicknessMm,
    CutProjectDxfWorkspace? DxfWorkspace = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Sheet? VirtualTable = null)
{
    public const int CurrentFormatVersion = 1;
    public const int MaxOrderNumberLength = 64;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OrderNumber { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(EmbeddedScreenRecipeConverter))]
    public DxfScreenRecipe? ScreenLayoutRecipe { get; init; }

    /// <summary>Optional presentation offset only; never a physical work or machine origin.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkspaceSheetPlacement? ScreenSheetPosition { get; init; }

    public static CutProject CreateDefault() =>
        new(CurrentFormatVersion, "Новый проект", new Sheet(3000, 1500),
            [new Part("Кронштейн", 180, 220, 10)], "Не задан", 1);

    /// <summary>
    /// Legacy projects never inherit another job's table. If necessary,
    /// expand the default to fit the legacy sheet, not a stored explicit table.
    /// No head position, work origin or controller state is serialized.
    /// </summary>
    public WorkspaceGeometry ResolveVirtualWorkspace()
    {
        var defaultTable = WorkspaceGeometry.Default.Table;
        var table = VirtualTable ?? new Sheet(Math.Max(defaultTable.WidthMm, Sheet.WidthMm),
                                               Math.Max(defaultTable.HeightMm, Sheet.HeightMm));
        return new WorkspaceGeometry(table, Sheet);
    }

}

/// <summary>Strict, versioned project interchange. Malformed projects are rejected rather than silently repaired.</summary>
public static class CutProjectSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = false,
        WriteIndented = true
    };

    public static string Serialize(CutProject project)
    {
        Validate(project);
        var serialized = JsonSerializer.Serialize(project, Options);
        if (serialized.Length > 20_000_000)
            throw new FormatException("Файл проекта превышает допустимый размер.");
        return serialized;
    }

    public static CutProject Deserialize(string json)
    {
        if (json is { Length: > 20_000_000 })
            throw new FormatException("Файл проекта превышает допустимый размер.");
        if (string.IsNullOrWhiteSpace(json)) throw new FormatException("Файл проекта пуст.");
        CutProject? result;
        try
        {
            // Duplicate keys are ambiguous across JSON readers. Reject them at
            // every level, including parts and embedded DXF annotations, before
            // any project state can be adopted by the editor.
            using var document = JsonDocument.Parse(json);
            RejectDuplicateProperties(document.RootElement);
            result = JsonSerializer.Deserialize<CutProject>(json, Options);
        }
        catch (JsonException ex) { throw new FormatException("Некорректный JSON проекта.", ex); }
        if (result is null) throw new FormatException("Файл проекта не содержит объект.");
        Validate(result);
        return result;
    }

    public static void Validate(CutProject? project)
    {
        if (project is null) throw new FormatException("Проект отсутствует.");
        if (project.FormatVersion != CutProject.CurrentFormatVersion)
            throw new FormatException("Неподдерживаемая версия файла проекта.");
        if (string.IsNullOrWhiteSpace(project.Name) || project.Name.Length > 200)
            throw new FormatException("Некорректное название проекта.");
        if (project.OrderNumber is { } order &&
            (order.Length is < 1 or > CutProject.MaxOrderNumberLength ||
             !order.All(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or '/' or '.')))
            throw new FormatException("Номер заказа: от 1 до 64 символов, только буквы, цифры и знаки - _ / .");
        if (project.Sheet is null || !Positive(project.Sheet.WidthMm) || !Positive(project.Sheet.HeightMm))
            throw new FormatException("Некорректный размер листа.");
        if (project.Parts is null || project.Parts.Count is < 1 or > 10000)
            throw new FormatException("Список деталей должен содержать от 1 до 10000 записей.");
        if (project.Parts.Any(p => p is null || string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 200 ||
            !Positive(p.WidthMm) || !Positive(p.HeightMm) || p.Quantity is < 1 or > 100000))
            throw new FormatException("Некорректные параметры детали.");
        if (project.Parts.Sum(p => (long)p.Quantity) > 100000)
            throw new FormatException("Слишком много деталей в проекте.");
        if (string.IsNullOrWhiteSpace(project.Material) || project.Material.Length > 200 ||
            !Positive(project.ThicknessMm))
            throw new FormatException("Некорректные параметры материала.");
        if (project.VirtualTable is not null && project.ResolveVirtualWorkspace().Validate().Count > 0)
            throw new FormatException("Некорректный виртуальный стол или лист не помещается на столе.");
        if (project.ScreenSheetPosition is { } position &&
            !WorkspaceSheetPlacement.TrySet(project.ResolveVirtualWorkspace(), position.Xmm, position.Ymm, out _))
            throw new FormatException("Сохранённое положение листа выходит за границы виртуального стола.");
        if (project.ScreenLayoutRecipe is not null)
            _ = DxfScreenRecipeCodec.Serialize(project.ScreenLayoutRecipe);
        if (project.DxfWorkspace is not null)
            CutProjectDxfWorkspaceCodec.Validate(project.DxfWorkspace, project.Sheet);
    }

    private static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new FormatException("Повторяющееся имя поля в JSON проекта: " + property.Name);
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                RejectDuplicateProperties(item);
        }
    }

    private static bool Positive(double value) => double.IsFinite(value) && value > 0;
}
