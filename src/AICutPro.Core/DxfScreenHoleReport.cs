using System.Globalization;
using System.Text;

namespace AICutPro.Core;

/// <summary>Text of the displayed one- or two-hole inspection, not a CNC or layout file.</summary>
public static class DxfScreenHoleReport
{
    public static string Describe(DxfDisplaySelection part, int firstRing, int? secondRing = null)
    {
        ArgumentNullException.ThrowIfNull(part);
        var first = part.RoundCutouts.FirstOrDefault(hole => hole.RingNumber == firstRing)
            ?? throw new ArgumentException("Выберите круглое отверстие в этой детали.", nameof(firstRing));
        var second = secondRing is null ? null : part.RoundCutouts.FirstOrDefault(hole => hole.RingNumber == secondRing);
        if (secondRing is not null && (second is null || secondRing == firstRing))
            throw new ArgumentException("Выберите два разных круглых отверстия в этой детали.", nameof(secondRing));

        var report = new StringBuilder();
        void Line(string text) => report.Append(text).Append('\n');
        static string Number(double value) => (value == 0 ? 0 : value).ToString("R", CultureInfo.InvariantCulture);
        void Hole(string label, DxfDisplayRoundCutout hole)
        {
            Line($"{label}: контур №{hole.RingNumber}; диаметр {Number(hole.DiameterMm)} мм.");
            Line($"Центр: X {Number(hole.SheetCenter.X)}; Y {Number(hole.SheetCenter.Y)} мм.");
            var gap = hole.GapToEnclosingOutlineMm is { } mm ? $"{Number(mm)} мм" : "не определено";
            Line($"От края отверстия до окружающего контура детали: {gap}.");
        }

        Line("AI CutPro: измерения круглых отверстий на экранном листе");
        Line("Только визуальная проверка. Не координаты станка, не команды и не производственные допуски.");
        Line($"Размещение №{part.Copy.Number}; источник №{part.Copy.SourceNumber}; поворот {(part.Copy.QuarterTurn ? 90 : 0)}° на экране.");
        Line("Начало координат: левый нижний угол экранного листа; X вправо, Y вверх, единицы мм.");
        Hole("Первое отверстие", first);
        if (second is not null)
        {
            Hole("Второе отверстие", second);
            var distance = part.CenterDistanceMm(first.RingNumber, second.RingNumber);
            Line("Между центрами: " + (distance is { } value ? $"{Number(value)} мм." : "не определено."));
        }
        return report.ToString();
    }
}
