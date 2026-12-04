using System.Text;

namespace AICutPro.Core;

public enum DxfDiagnosticSeverity { Error, Warning, Information }

public sealed record DxfDiagnosticFinding(DxfDiagnosticHelp Help, string TechnicalMessage,
    DxfDiagnosticSeverity Severity, string? Layer = null, DuplicateLineChange? LinePair = null)
{
    public string LocationRu => LinePair is { } pair
        ? FormattableString.Invariant(
            $"Координаты проблемы: ({pair.KeptLine.Start.X:G17}; {pair.KeptLine.Start.Y:G17}) → ({pair.KeptLine.End.X:G17}; {pair.KeptLine.End.Y:G17}) мм; LINE №{pair.KeptNumber} и №{pair.RemovedNumber}.")
        : "Координаты проблемы: не определены";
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

    public static string Format(IReadOnlyList<DxfDiagnosticFinding> findings,
        DxfDiagnosticSeverity? filter = null)
    {
        ArgumentNullException.ThrowIfNull(findings);
        var selected = findings.Where(x => filter is null || x.Severity == filter).ToArray();
        var report = new StringBuilder("AI CutPro | Диагностика DXF\n");
        report.AppendLine("Локальный отчёт. Не является разрешением на резку.");
        report.Append("Категория: ").AppendLine(filter is { } severity ? DescribeSeverity(severity) : "Все");
        report.AppendLine(FormattableString.Invariant($"Записей в отчёте: {selected.Length} из {findings.Count}."));
        foreach (var item in selected)
        {
            report.AppendLine().Append(item.Help.Code).Append(": ").AppendLine(item.Help.TitleRu);
            report.Append("Категория: ").AppendLine(DescribeSeverity(item.Severity));
            report.Append("Слой: ").AppendLine(item.Layer ?? "не установлен");
            report.AppendLine(item.LocationRu);
            report.Append("Что произошло: ").AppendLine(item.Help.ExplanationRu);
            report.Append("Как исправить: ").AppendLine(item.Help.AdviceRu);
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
