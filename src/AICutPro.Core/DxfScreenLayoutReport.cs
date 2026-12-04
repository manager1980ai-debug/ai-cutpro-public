using System.Globalization;
using System.Text;

namespace AICutPro.Core;

/// <summary>A text snapshot of a successful screen arrangement, never a manufacturing plan.</summary>
public static class DxfScreenLayoutReport
{
    public static string DescribeSheetOption(string label, Sheet sheet, DxfVirtualContourResult preview)
    {
        var title = FormattableString.Invariant($"{label} лист {sheet.WidthMm:0.######} × {sheet.HeightMm:0.######} мм.");
        if (!preview.IsReadyForDisplay || preview.CopyLayout is not { } layout || preview.SheetMetrics is not { } metrics)
            return $"{title} Раскладка отклонена. {string.Join(" ", preview.Issues)}";
        return title + FormattableString.Invariant(
            $" Размещений: {layout.Copies.Count}; площадь деталей: {preview.NetAreaMm2:0.######} мм²; доля листа: {metrics.PartAreaPercent:0.00} %; экранные поля и зазоры: {layout.MarginAndGapMm:0.######} мм.");
    }

    public static string Describe(DxfVirtualContourResult preview, Sheet sheet)
    {
        if (!preview.IsReadyForDisplay || preview.CopyLayout is not { } layout ||
            preview.SheetMetrics is not { } metrics)
            throw new ArgumentException("Для отчёта нужна успешная экранная раскладка.", nameof(preview));

        static string Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
        static string SingleLine(string name) => new(name.Select(c =>
            char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Format ? ' ' : c).ToArray());
        var report = new StringBuilder();
        void Line(string text) => report.Append(text).Append('\n');
        Line("AI CutPro: отчёт экранной раскладки DXF");
        Line("Только для просмотра. Не программа резки. Нет команд станку.");
        Line($"Лист: {Number(sheet.WidthMm)} × {Number(sheet.HeightMm)} мм");
        Line($"Чистая площадь деталей: {Number(preview.NetAreaMm2)} мм²");
        Line($"Доля площади деталей на листе: {Number(metrics.PartAreaPercent)} %");
        Line($"Габарит всей раскладки: {Number(metrics.SpanWidthMm)} × {Number(metrics.SpanHeightMm)} мм");
        Line("Ширина реза не учитывается; остаток материала не рассчитан.");
        Line($"Поля и зазоры: {Number(layout.MarginAndGapMm)} мм (только экран)");
        Line(layout.FreeRectanglesFallback ? "Способ: запасная раскладка по свободным прямоугольникам"
            : layout.HeightReordered ? "Способ: ряды по высоте" : "Способ: ряды в исходном порядке");
        Line($"Размещений: {layout.Copies.Count}");
        if (layout.SourceNames is { } sources)
            for (int i = 0; i < sources.Count; i++)
                Line($"Источник №{i + 1}: {SingleLine(sources[i])}");
        foreach (var copy in layout.Copies)
        {
            var rings = preview.Frames.Where(frame => frame.CopyNumber == copy.Number).ToArray();
            Line($"Размещение №{copy.Number}: источник №{copy.SourceNumber}; " +
                $"контуры материала {rings.Count(f => f.IsMaterialBoundary)}; вырезы {rings.Count(f => !f.IsMaterialBoundary)}; " +
                $"поворот {(copy.QuarterTurn ? 90 : 0)}° (экран)");
        }
        return report.ToString();
    }
}
