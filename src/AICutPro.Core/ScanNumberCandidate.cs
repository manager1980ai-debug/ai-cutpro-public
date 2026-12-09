using System.Globalization;
using System.Text.RegularExpressions;

namespace AICutPro.Core;

public readonly record struct ScanNumberCandidate(double Millimetres, double Confidence)
{
    /// <summary>A single visible positive millimetre label; no inferred units or joins.</summary>
    public static ScanNumberCandidate? FromTesseractTsv(string tsv)
    {
        if (tsv.Length > 65536) return null;
        ScanNumberCandidate? number = null;
        foreach (var line in tsv.Split('\n'))
        {
            var cells = line.TrimEnd('\r').Split('\t', 12);
            if (cells.Length != 12 || cells[0] != "5" || string.IsNullOrWhiteSpace(cells[11]))
                continue;
            var text = cells[11].Trim();
            if (number.HasValue || !Regex.IsMatch(text, @"\A[0-9]{1,6}(?:[.,][0-9]{1,3})?\z",
                    RegexOptions.CultureInvariant) ||
                !double.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var value) ||
                value <= 0.02 || value > 100_000 ||
                !double.TryParse(cells[10], NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var confidence) || !double.IsFinite(confidence) || confidence < 80 || confidence > 100)
                return null;
            number = new(value, confidence);
        }
        return number;
    }
}
