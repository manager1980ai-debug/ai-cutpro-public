namespace AICutPro.Core;

/// <summary>
/// Stable, offline, localised explanations for errors detected while opening DXF.
/// Entries describe only actions AI CutPro can presently perform, or clearly
/// identify a future recovery feature. No CAM or cutting authorisation.
/// </summary>
public sealed record DxfDiagnosticHelp(
    string Code, string TitleRu, string TitleEn,
    string ExplanationRu, string ExplanationEn,
    string AdviceRu, string AdviceEn, bool RepairAvailable);

public static class DxfDiagnosticCatalog
{
    private static readonly IReadOnlyList<DxfDiagnosticHelp> Entries = Array.AsReadOnly<DxfDiagnosticHelp>(
    [
        new("DXF-1001", "Файл пуст или слишком велик", "Empty or oversized file",
            "Допустимый размер DXF для предпросмотра: от 1 байта до 8 МБ.",
            "Preview DXF size must be between 1 byte and 8 MB.",
            "Проверьте файл и загрузите исходные DXF-данные размером не более 8 МБ. Не переименовывайте другой формат в DXF.",
            "Check the source data and load a DXF of at most 8 MB; renaming another format does not convert it.", false),
        new("DXF-1002", "Двоичный или неподдерживаемый формат DXF", "Binary or unsupported DXF format",
            "Текущий импорт поддерживает текстовые DXF. Двоичные файлы не читаются.",
            "The current importer supports text DXF, not binary files.",
            "Не меняйте расширение файла вручную. Конвертация бинарного DXF внутри AI CutPro пока не реализована; импорт заблокирован.",
            "Do not rename the extension; internal binary-DXF conversion is not yet implemented, so import is blocked.", false),
        new("DXF-1007", "Файл другого формата вместо DXF", "File format is not DXF",
            "По заголовку распознан другой формат. Расширение .dxf не превращает файл в чертёж DXF.",
            "The file has a recognized non-DXF signature. Changing the extension does not convert it.",
            "Для CAD-проверки выберите исходный текстовый DXF. Этот файл не изменён и не подходит для восстановления DXF.",
            "Select the original text DXF for CAD validation. This file is unchanged and is not eligible for DXF recovery.", false),
        new("DXF-1003", "Повреждена структура DXF", "Malformed DXF structure",
            "Данные обрезаны, нарушены пары групп или отсутствуют обязательные координаты.",
            "The file is truncated, DXF group pairs are invalid, or required coordinates are missing.",
            "Сохраните оригинал. При обрыве пары внутри ENTITIES используйте «Диагностика повреждённого DXF»: только полностью прочитанные объекты до повреждения. Пропущенные координаты и геометрия не восстанавливаются.",
            "Keep the original. For a broken pair inside ENTITIES, try Damaged DXF diagnostics: it shows only complete entities before the break. Missing coordinates and geometry are never reconstructed.", false),
        new("DXF-1004", "Некорректная кодировка", "Invalid DXF text encoding",
            "Текст DXF содержит недопустимые байты или неподдерживаемую кодовую страницу.",
            "DXF text has invalid bytes or an unsupported code page.",
            "Проверьте сведения о кодировке файла. Автоматический подбор неподтверждённой кодировки запрещён, чтобы не повредить данные.",
            "Check the file's encoding declaration. Guessing an unverified encoding is disabled to protect data.", false),
        new("DXF-1008", "Объявленная и фактическая кодировки не совпадают", "Declared and actual encodings differ",
            "Байты прочитаны по метке BOM или правилам версии, но объявление кодировки в заголовке DXF противоречит этому чтению. Отображение не означает, что исходный текст подтверждён.",
            "The bytes were decoded using the BOM or the revision rules, but the DXF encoding declaration conflicts with that decoding. Preview does not verify the source text.",
            "Сохраните исходник. Получите отдельный текстовый DXF с согласованным заголовком и кодировкой, затем повторно откройте его. Не переименовывайте и не перекодируйте оригинал наугад.",
            "Keep the original. Obtain a separate text DXF with matching header and encoding, then reopen it. Do not rename or recode the original by guessing.", false),
        new("DXF-2007", "Версия DXF не подтверждена", "DXF version not verified",
            "Номер $ACADVER не входит в перечень распознаваемых версий. Читаемая геометрия показана только для диагностики.",
            "The $ACADVER value is not a recognized revision. Readable geometry is available for diagnostics only.",
            "Получите отдельный текстовый DXF из исходной CAD-программы в проверенной версии. Не заменяйте номер $ACADVER вручную.",
            "Obtain a separate text DXF in a verified revision from the source CAD program. Do not change the $ACADVER stamp by hand.", false),
        new("DXF-2001", "Сведения о предпросмотре", "Preview information",
            "Импорт показал распознанные объекты. Эта запись не подтверждает полноту или пригодность для резки.",
            "The import displayed recognized objects. This entry does not certify completeness or fabrication readiness.",
            "Проверьте остальные записи, размер и единицы чертежа.",
            "Review the other findings, dimensions and drawing units.", false),
        new("DXF-2002", "Некорректные единицы DXF", "Invalid DXF units declaration",
            "Переменная $INSUNITS повторена или не содержит единственного целого числа в группе 70. Масштаб нельзя проверить.",
            "$INSUNITS is repeated or does not contain one integer in group 70. The drawing scale cannot be verified.",
            "Задайте единицы в исходной CAD-программе и экспортируйте DXF заново. Не выбирайте масштаб наугад.",
            "Set the drawing units in the source CAD program and export again. Do not guess its scale.", false),
        new("DXF-2003", "Объект оформления листа исключён", "Paper-space entity excluded",
            "Объект относится к оформлению листа, а не к геометрии модели. Он не добавлен в предпросмотр детали.",
            "The object belongs to a paper layout, not to the model. It was not added to the part preview.",
            "Проверьте вкладку «Модель» в исходном чертеже и выгрузите отдельный DXF только с нужной геометрией. Этот файл доступен только для диагностики.",
            "Check the Model tab in the source drawing and export a separate DXF with the intended geometry only. This file is diagnostic-only.", false),
        new("DXF-2004", "Тип объекта DXF не поддерживается", "Unsupported DXF entity type",
            "Тип объекта не входит в набор поддерживаемых данным импортом. Объект не добавлен в предпросмотр; это не доказывает повреждение файла.",
            "This importer does not support the entity type. It was omitted from preview; this does not prove that the file is damaged.",
            "Проверьте тип объекта в подробностях и экспортируйте отдельную копию с поддерживаемыми 2D-объектами. Не дорисовывайте пропущенную геометрию по предпросмотру.",
            "Check the entity type in Technical Details and export a separate copy with supported 2D entities. Do not reconstruct omitted geometry from the preview.", false),
        new("DXF-2005", "Не подтверждена плоская геометрия", "Planar geometry not verified",
            "Импорт не поддерживает заданную высоту, толщину либо ориентацию объекта в пространстве. Он исключён; проекция на XY не выполнялась.",
            "The importer does not support the entity elevation, thickness or orientation. It was omitted and not projected onto XY.",
            "В исходном CAD проверьте плоскость модели. Если нужна именно плоская деталь, подготовьте её отдельный 2D DXF и проверьте размеры; не используйте частичный предпросмотр вместо модели.",
            "Check the model plane in the source CAD. If a planar part is intended, prepare a separate 2D DXF and verify dimensions. Do not use the partial preview as the model.", false),
        new("DXF-2006", "Полилиния с шириной исключена", "Polyline with width omitted",
            "У полилинии задана ненулевая ширина. Импорт не подменяет её границы осевой линией.",
            "The polyline has nonzero width. The importer will not replace its boundary with a centerline.",
            "Уточните, что является границей детали, и выгрузите отдельный DXF с явными плоскими контурами. Ширина не сбрасывается автоматически.",
            "Confirm the intended boundary and export a separate DXF with explicit planar outlines. Width is not dropped automatically.", false),
        new("GEO-3001", "Открытая геометрия: требуется назначение", "Open geometry: intent required",
            "Незамкнутая линия может быть намеренным сквозным резом, прерывистым резом, разрезом под отгиб или повреждённым контуром детали. Без назначения операция не определена.",
            "An open path may be an intentional cut, perforation, bend relief or a broken part outline. Its purpose must be assigned.",
            "Если линия открыта намеренно, назначьте операцию в предпросмотре технологических линий. Если это внешний контур отдельного DXF из LINE в мм, запустите «Проверить один разрыв LINE», задайте предел и подтвердите замыкание только после проверки результата.",
            "If the line is intentionally open, assign its preview operation. For the outer boundary of a standalone millimetre LINE drawing, run the single LINE gap check, set a limit and confirm closure only after reviewing the result.", false),
        new("GEO-3002", "Повторяющиеся сегменты", "Repeated segments",
            "При разборе контура обнаружены повторяющиеся сегменты. Возможность удалить точный дубль проверяется отдельно.",
            "Repeated segments were detected in the contour. Exact duplicate removal is verified separately.",
            "Проверьте совпадающие рёбра и вершины в предпросмотре. В отдельном DXF с замкнутыми LINE-контурами проверьте кнопку «Проверить точные дубли LINE». Остальные совпадения не исправляются автоматически.",
            "Review coincident edges and vertices. For a standalone DXF with closed LINE contours, use the exact LINE duplicate check. Other coincidences are not automatically repaired.", false),
        new("GEO-3003", "Пересечение контуров", "Intersecting contours",
            "Границы пересекаются, касаются или имеют самопересечение.",
            "Boundaries intersect, touch or self-intersect.",
            "Проверьте контуры и отверстия в предпросмотре. Не используйте чертёж для резки: исправление пересечений ещё не автоматизировано.",
            "Inspect contours and holes in preview. Do not cut; intersection repair is not automated.", false),
        new("GEO-3004", "Неверное положение отверстия", "Invalid hole placement",
            "Отверстие не находится строго внутри одной детали или касается другого отверстия.",
            "A hole is not strictly within one part or touches another hole.",
            "Проверьте положение и размеры отверстий. Встроенные операции редактирования отдельных окружностей доступны только для проверенной геометрии.",
            "Review hole position and dimensions. In-app circle editing works only with verified geometry.", false),
        new("GEO-3005", "Неоднозначная стыковка контура", "Ambiguous contour connection",
            "В контуре есть развилка или несколько вариантов стыковки. Это не доказывает, что какой-либо отрезок лишний.",
            "The contour branches or has multiple possible connections. This does not prove that any segment is redundant.",
            "Проверьте указанный слой и определите нужные соединения. Не удаляйте отрезки как дубли и не замыкайте контур автоматически: для ремонта нужна однозначная геометрия.",
            "Check the reported layer and establish the intended connections. Do not remove segments as duplicates or auto-close the contour; repair needs unambiguous geometry.", false),
        new("GEO-3006", "Длина отрезка не превышает допуск стыковки", "LINE length does not exceed join tolerance",
            "Концы отрезка различаются, но при выбранном допуске стыковки программа не может подтвердить его как отдельное ребро.",
            "The endpoints differ, but this join tolerance cannot verify the LINE as a separate edge.",
            "Сверьте длину отрезка в исходном чертеже и проверьте выбранный допуск. Геометрия и настройки не изменены.",
            "Review the source LINE length and the selected tolerance. Geometry and settings were not changed.", false),
        new("GEO-3099", "Геометрия не прошла проверку", "Geometry preflight rejected",
            "Проверка не смогла подтвердить корректность геометрии для дальнейшей обработки.",
            "The preflight could not establish that geometry is valid for further processing.",
            "Изучите техническое сообщение и исходный DXF в режиме просмотра. CAM и резка остаются заблокированными.",
            "Inspect the technical message and source DXF in preview. CAM and cutting remain blocked.", false),
        new("DXF-1005", "Неполное чтение DXF", "Partial DXF read",
            "Показаны только доступные объекты. Отсутствующая геометрия не восстанавливается автоматически.",
            "Only readable entities are shown. Missing geometry is not automatically reconstructed.",
            "Проверьте исходный файл или получите полный DXF. Не используйте этот просмотр для производства.",
            "Check the source or obtain a complete DXF. Do not use this diagnostic preview for production.", false),
        new("DXF-1006", "Неоднозначный заголовок DXF", "Ambiguous DXF header",
            "Заголовок не завершён или содержит конфликтующие, повторные либо неверно записанные сведения о версии и кодировке.",
            "The header is incomplete or contains conflicting, repeated, or malformed version and code-page declarations.",
            "Заново экспортируйте DXF с одним завершённым разделом HEADER. Кодировка не будет угадываться.",
            "Re-export the DXF with one complete HEADER section. The encoding will not be guessed.", false),
        new("DXF-1099", "Ошибка чтения DXF", "DXF read error",
            "Возникла ошибка, которая пока не имеет отдельного диагностического кода.",
            "An import error does not yet have a more specific diagnostic code.",
            "Сохраните исходный файл и техническое сообщение. Не используйте этот чертёж для резки до проверки.",
            "Keep the original and technical message; do not use the drawing for cutting until verified.", false)
    ]);

    public static IReadOnlyList<DxfDiagnosticHelp> All => Entries;

    public static DxfDiagnosticHelp ByCode(string code) =>
        Entries.FirstOrDefault(e => e.Code == code) ??
        throw new ArgumentOutOfRangeException(nameof(code), "Unknown DXF diagnostic code.");

    public static DxfDiagnosticHelp Classify(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (error is DxfShortLineToleranceException)
            return ByCode("GEO-3006");
        if (error is CirclePlacementRejectedException)
            return ByCode("GEO-3004");
        if (error is DxfForeignFormatException)
            return ByCode("DXF-1007");
        if (error is DxfHeaderMetadataException)
            return ByCode("DXF-1006");
        if (error is DxfUnitMetadataException)
            return ByCode("DXF-2002");
        var message = error.Message;
        if (message.Contains("1..8000000 bytes", StringComparison.Ordinal) ||
            message.Contains("exceeds maximum supported size", StringComparison.Ordinal) ||
            message.Contains("preview size limit", StringComparison.Ordinal))
            return ByCode("DXF-1001");
        if (message.Contains("Binary DXF", StringComparison.Ordinal) ||
            message.Contains("Unexpected NUL bytes", StringComparison.Ordinal) ||
            message.Contains("NUL characters", StringComparison.Ordinal))
            return ByCode("DXF-1002");
        if (error.InnerException is System.Text.DecoderFallbackException ||
            error is System.Text.DecoderFallbackException ||
            message.Contains("code page", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("DWGCODEPAGE", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("malformed text bytes", StringComparison.Ordinal))
            return ByCode("DXF-1004");
        if (error is FormatException &&
            (message.Contains("Truncated", StringComparison.OrdinalIgnoreCase) ||
             message.Contains("DXF group", StringComparison.OrdinalIgnoreCase) ||
             message.Contains("Invalid DXF number", StringComparison.OrdinalIgnoreCase) ||
             message.Contains("Invalid DXF integer", StringComparison.OrdinalIgnoreCase) ||
             message.Contains("Invalid DXF group code", StringComparison.OrdinalIgnoreCase) ||
             message.Contains("Missing required", StringComparison.OrdinalIgnoreCase) ||
             message.Contains("Invalid $INSUNITS", StringComparison.Ordinal) ||
             message.Contains("Conflicting DXF", StringComparison.Ordinal)))
            return ByCode("DXF-1003");
        return ByCode("DXF-1099");
    }

    /// <summary>
    /// Conservative mapping from existing geometry warnings to stable help
    /// entries. Unrecognised warnings must never be silently treated as safe.
    /// </summary>
    public static DxfDiagnosticHelp ClassifyGeometry(string issue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(issue);
        if (issue.StartsWith("DXF: Paper-space entity ", StringComparison.Ordinal) ||
            issue.StartsWith("Paper-space entity ", StringComparison.Ordinal))
            return ByCode("DXF-2003");
        // The contour assembler appends these fixed reasons after the layer
        // name. Classify them before scanning words that may occur in that name.
        if (issue.EndsWith(": nonzero LINE at or below join tolerance.", StringComparison.Ordinal))
            return ByCode("GEO-3006");
        if (issue.EndsWith("Branching segment graph.", StringComparison.OrdinalIgnoreCase) ||
            issue.EndsWith("Ambiguous endpoint clustering.", StringComparison.OrdinalIgnoreCase) ||
            issue.EndsWith("Ambiguous continuation.", StringComparison.OrdinalIgnoreCase))
            return ByCode("GEO-3005");
        if (issue.EndsWith("Open chain in segment graph.", StringComparison.Ordinal))
            return ByCode("GEO-3001");
        if (issue.Contains("Open chain", StringComparison.OrdinalIgnoreCase) ||
            issue.Contains("Incomplete contour", StringComparison.OrdinalIgnoreCase) ||
            issue.Contains("Open, degenerate", StringComparison.OrdinalIgnoreCase) ||
            issue.Contains("незамкнут", StringComparison.OrdinalIgnoreCase) ||
            issue.Contains("Открытая полилиния", StringComparison.OrdinalIgnoreCase))
            return ByCode("GEO-3001");
        if (issue.EndsWith("Repeated segment.", StringComparison.OrdinalIgnoreCase) ||
            issue.EndsWith("Duplicate LINE segment.", StringComparison.OrdinalIgnoreCase) ||
            issue.Contains("Duplicate", StringComparison.OrdinalIgnoreCase))
            return ByCode("GEO-3002");
        if (issue.Contains("отверсти", StringComparison.OrdinalIgnoreCase) ||
            issue.Contains("Окружность не находится", StringComparison.OrdinalIgnoreCase) ||
            issue.Contains("Круглые отверстия", StringComparison.OrdinalIgnoreCase))
            return ByCode("GEO-3004");
        if (issue.Contains("intersection", StringComparison.OrdinalIgnoreCase) ||
            issue.Contains("пересека", StringComparison.OrdinalIgnoreCase) ||
            issue.Contains("касаются", StringComparison.OrdinalIgnoreCase) ||
            issue.Contains("Самопересечение", StringComparison.OrdinalIgnoreCase))
            return ByCode("GEO-3003");
        return ByCode("GEO-3099");
    }

    /// <summary>
    /// Resolve a layer only when the existing contour assembler explicitly
    /// names that exact layer. Never guess a physical X/Y point from text.
    /// Match the full prefix to preserve layer names containing spaces/colon.
    /// </summary>
    public static string? KnownIssueLayer(
        string issue, IReadOnlyList<DxfShape> importedShapes)
    {
        ArgumentNullException.ThrowIfNull(issue);
        ArgumentNullException.ThrowIfNull(importedShapes);
        foreach (var layer in importedShapes.Select(shape => shape.Layer)
                     .Where(layer => !string.IsNullOrWhiteSpace(layer))
                     .Distinct(StringComparer.Ordinal)
                     .OrderByDescending(layer => layer.Length))
        {
            if (issue.StartsWith("Layer " + layer + ": ", StringComparison.Ordinal))
                return layer;
        }
        return null;
    }

    public static DxfDiagnosticFinding CreateDocumentFinding(DxfImportResult document,
        string issue, DxfDiagnosticSeverity severity)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (issue.StartsWith("DXF: ", StringComparison.Ordinal) &&
            document.MetadataIssues?.TryGetValue(issue[5..], out var metadata) == true)
        {
            var code = metadata switch
            {
                DxfMetadataIssue.UnknownRevision => "DXF-2007",
                DxfMetadataIssue.EncodingDeclarationMismatch => "DXF-1008",
                _ => throw new ArgumentOutOfRangeException(nameof(metadata))
            };
            return new(ByCode(code), issue, severity);
        }
        if (issue.StartsWith("DXF: ", StringComparison.Ordinal) &&
            document.ReadIssues?.TryGetValue(issue[5..], out var readIssue) == true)
        {
            var code = readIssue.Kind switch
            {
                DxfReadIssueKind.UnsupportedEntity => "DXF-2004",
                DxfReadIssueKind.InvalidNumericGroup => "DXF-1003",
                DxfReadIssueKind.UnsupportedSpatialGeometry => "DXF-2005",
                DxfReadIssueKind.UnsupportedPolylineWidth => "DXF-2006",
                _ => throw new ArgumentOutOfRangeException(nameof(readIssue))
            };
            return new(ByCode(code), issue, severity, FirstEntityRecordLine: readIssue.FirstEntityRecordLine);
        }
        // A user-supplied layer name is evidence about location, not the
        // geometry message. For example, "Open chain" in the layer label
        // must never turn an unknown failure into actionable gap guidance.
        var layer = KnownIssueLayer(issue, document.Shapes);
        if (layer is not null)
        {
            var reason = issue[("Layer ".Length + layer.Length + ": ".Length)..];
            var help = string.IsNullOrWhiteSpace(reason) ? ByCode("GEO-3099") : ClassifyGeometry(reason);
            return new(help, issue, severity, layer);
        }
        if (issue.StartsWith("Layer ", StringComparison.Ordinal))
            return new(ByCode("GEO-3099"), issue, severity);
        return new(ClassifyGeometry(issue), issue, severity);
    }

    public static string ExplainGeometryRu(string issue, DxfImportResult? document = null)
    {
        var help = document is null ? ClassifyGeometry(issue)
            : CreateDocumentFinding(document, issue, DxfDiagnosticSeverity.Error).Help;
        return $"{help.Code}: {help.TitleRu}. {help.ExplanationRu} " +
               $"Что делать: {help.AdviceRu} Технические подробности: {issue}";
    }

    public static string ExplainRu(Exception error)
    {
        var help = Classify(error);
        return $"{help.Code}: {help.TitleRu}. {help.ExplanationRu} " +
               $"Что делать: {help.AdviceRu} Технические подробности: {error.Message}";
    }
}
