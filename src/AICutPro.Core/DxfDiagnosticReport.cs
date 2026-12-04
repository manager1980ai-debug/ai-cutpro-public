using System.Text;

namespace AICutPro.Core;

public enum DxfDiagnosticSeverity { Error, Warning, Information }

public sealed record DxfDiagnosticFinding(DxfDiagnosticHelp Help, string TechnicalMessage,
    DxfDiagnosticSeverity Severity, string? Layer = null, DuplicateLineChange? LinePair = null,
    DxfPairStop? SourcePairStop = null, int? FirstEntityRecordLine = null,
    RejectedCirclePlacement? CirclePlacement = null)
{
    public string LocationRu => CirclePlacement?.LocationRu ?? (LinePair is { } pair
        ? FormattableString.Invariant(
            $"Координаты проблемы: ({pair.KeptLine.Start.X:G17}; {pair.KeptLine.Start.Y:G17}) → ({pair.KeptLine.End.X:G17}; {pair.KeptLine.End.Y:G17}) мм; LINE №{pair.KeptNumber} и №{pair.RemovedNumber}.")
        : SourcePairStop is { CodeLine: > 0 } stop
            ? FormattableString.Invariant($"Место в исходном DXF: строка кода группы №{stop.CodeLine}. Координаты проблемы: не определены.")
            : FirstEntityRecordLine is > 0
                ? FormattableString.Invariant($"Место в исходном DXF: начало первого проблемного объекта, строка №{FirstEntityRecordLine}. Координаты проблемы: не определены.")
                : "Координаты проблемы: не определены");

    // A suggested check is not a decision that this drawing can be edited.
    // Applicability remains in the repair tool, after full geometry validation.
    public string RepairGuidanceRu => Help.Code switch
    {
        "DXF-1003" => "Только диагностический просмотр при обрыве пары; утраченные данные не восстанавливаются.",
        "DXF-1005" => "Редактирование и DXF-экспорт неполного чертежа недоступны.",
        "DXF-1007" => "Восстановление DXF не применяется к другому формату.",
        "GEO-3001" => "Проверка одного разрыва возможна только для однозначного внешнего контура и с подтверждением.",
        "GEO-3002" when LinePair is not null =>
            "Точный дубль найден. Возможность удаления нужно отдельно проверить по топологии и подтвердить.",
        "GEO-3004" when CirclePlacement is not null =>
            "Подберите другое положение или диаметр и повторите проверку. Автоматическая коррекция не выполнялась.",
        "GEO-3005" => "Автоматическое исправление недоступно: сначала определите нужное соединение.",
        _ => "Автоматическое исправление пока недоступно."
    };
}

/// <summary>Local text report only: no CAD output, edits, commands or network requests.</summary>
public static class DxfDiagnosticReport
{
    public static string DescribeSeverity(DxfDiagnosticSeverity severity) => severity switch
    {
        DxfDiagnosticSeverity.Error => "Ошибка: проверка не пройдена",
        DxfDiagnosticSeverity.Warning => "Предупреждение",
        DxfDiagnosticSeverity.Information => "Сведения, не разрешение на резку",
        _ => throw new ArgumentOutOfRangeException(nameof(severity))
    };

    private static string[] Terms(string? query) =>
        (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>One offline selection rule for the visible list and text export.</summary>
    public static DxfDiagnosticFinding[] Select(IReadOnlyList<DxfDiagnosticFinding> findings,
        DxfDiagnosticSeverity? filter = null, string? query = null)
    {
        ArgumentNullException.ThrowIfNull(findings);
        var terms = Terms(query);
        return findings.Where(f => (filter is null || f.Severity == filter) &&
            terms.All(term => Matches(f, term))).ToArray();
    }

    private static bool Matches(DxfDiagnosticFinding finding, string term)
    {
        var help = finding.Help;
        static bool Has(string? value, string needle) =>
            value?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true;
        // A complete diagnostic code never matches incidental text in the
        // imported drawing or technical details of a different finding.
        if (term.Length == 8 && term[3] == '-' &&
            char.IsAsciiDigit(term[4]) && char.IsAsciiDigit(term[5]) &&
            char.IsAsciiDigit(term[6]) && char.IsAsciiDigit(term[7]) &&
            (term.StartsWith("DXF-", StringComparison.OrdinalIgnoreCase) ||
             term.StartsWith("GEO-", StringComparison.OrdinalIgnoreCase) ||
             term.StartsWith("CAD-", StringComparison.OrdinalIgnoreCase) ||
             term.StartsWith("EXP-", StringComparison.OrdinalIgnoreCase)))
            return string.Equals(help.Code, term, StringComparison.OrdinalIgnoreCase);
        return Has(help.Code, term) || Has(help.TitleRu, term) || Has(help.TitleEn, term) ||
            Has(help.ExplanationRu, term) || Has(help.ExplanationEn, term) ||
            Has(help.AdviceRu, term) || Has(help.AdviceEn, term) ||
            Has(finding.Layer, term) || Has(finding.TechnicalMessage, term) ||
            Has(DescribeSeverity(finding.Severity), term) || Has(finding.Severity.ToString(), term);
    }

    public static string Format(IReadOnlyList<DxfDiagnosticFinding> findings,
        DxfDiagnosticSeverity? filter = null, string? query = null)
    {
        var selected = Select(findings, filter, query);
        var report = new StringBuilder("AI CutPro | Диагностика DXF\n");
        report.AppendLine("Локальный отчёт. Не является разрешением на резку.");
        report.Append("Категория: ").AppendLine(filter is { } severity ? DescribeSeverity(severity) : "Все");
        var normalizedQuery = string.Join(" ", Terms(query));
        if (normalizedQuery.Length > 0)
            report.Append("Поиск: ").AppendLine(normalizedQuery);
        report.AppendLine(FormattableString.Invariant($"Записей в отчёте: {selected.Length} из {findings.Count}."));
        foreach (var item in selected)
        {
            report.AppendLine().Append(item.Help.Code).Append(": ").AppendLine(item.Help.TitleRu);
            report.Append("Категория: ").AppendLine(DescribeSeverity(item.Severity));
            report.Append("Слой: ").AppendLine(item.Layer ?? "не установлен");
            report.AppendLine(item.LocationRu);
            report.Append("Что произошло: ").AppendLine(item.Help.ExplanationRu);
            report.Append("Как исправить: ").AppendLine(item.Help.AdviceRu);
            report.Append("Доступность ремонта: ").AppendLine(item.RepairGuidanceRu);
            report.Append("Технические подробности: ").AppendLine(item.TechnicalMessage);
        }
        return report.ToString();
    }

    public static async Task SaveNewTextFileAsync(string path, string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        path = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Для отчёта нужен отдельный файл с расширением .txt.", nameof(path));
        var parent = Path.GetDirectoryName(path) ?? throw new IOException("Не найдена папка для отчёта.");
        var temp = Path.Combine(parent, $".aicutpro-report-{Guid.NewGuid():N}.tmp");
        bool ownsTemp = false;
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                ownsTemp = true;
                var encoded = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                    .GetBytes(content);
                await stream.WriteAsync(encoded);
                await stream.FlushAsync();
            }
            File.Move(temp, path, overwrite: false);
            ownsTemp = false;
        }
        finally
        {
            if (ownsTemp)
                File.Delete(temp);
        }
    }
}
