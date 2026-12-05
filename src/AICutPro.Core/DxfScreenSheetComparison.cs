namespace AICutPro.Core;

/// <summary>Session-only summaries of explicitly checked sheet sizes. No placement frames are retained.</summary>
public sealed class DxfScreenSheetComparison(Sheet baseline, DxfVirtualContourResult original)
{
    public const int MaxAlternatives = 8;
    private readonly Dictionary<Sheet, (string Description, bool Fits)> _alternatives = [];
    private readonly int _required = original.CopyLayout?.Copies.Count ?? 0;
    private readonly bool _baselineFits = IsComplete(original, original.CopyLayout?.Copies.Count ?? 0);

    public int Count => _alternatives.Count;
    public bool CanCheck(Sheet sheet) =>
        sheet.WidthMm is > 0 and <= 100_000 && sheet.HeightMm is > 0 and <= 100_000
        && (sheet == baseline || Count < MaxAlternatives || _alternatives.ContainsKey(sheet));

    public void Record(Sheet sheet, DxfVirtualContourResult result)
    {
        if (!CanCheck(sheet))
            throw new ArgumentOutOfRangeException(nameof(sheet), "Допустимы не более восьми других размеров.");
        if (sheet == baseline) return;
        var fits = IsComplete(result, _required);
        _alternatives[sheet] = (result.IsReadyForDisplay && !fits
            ? FormattableString.Invariant($"Другой лист {sheet.WidthMm:R} × {sheet.HeightMm:R} мм. Результат несопоставим: другой набор размещений.")
            : DxfScreenLayoutReport.DescribeSheetOption("Другой", sheet, result), fits);
    }

    public IReadOnlyList<string> Descriptions => _alternatives.Values.Select(result => result.Description).ToArray();

    public Sheet? SmallestComplete()
    {
        var candidates = _alternatives.Where(entry => entry.Value.Fits).Select(entry => entry.Key);
        if (_baselineFits) candidates = candidates.Append(baseline);
        return candidates.OrderBy(sheet => sheet.WidthMm * sheet.HeightMm)
            .ThenBy(sheet => sheet.WidthMm).ThenBy(sheet => sheet.HeightMm).FirstOrDefault();
    }

    public void Clear() => _alternatives.Clear();

    private static bool IsComplete(DxfVirtualContourResult result, int required) =>
        required > 0 && result.IsReadyForDisplay && result.SheetMetrics is not null &&
        result.CopyLayout?.Copies.Count == required;
}
