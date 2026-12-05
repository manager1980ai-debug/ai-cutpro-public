namespace AICutPro.Core;

/// <summary>Read-only comparison of validated archive records, without claiming equivalent geometry.</summary>
public static class CutProjectArchiveComparison
{
    internal static IReadOnlyList<string> Describe(CutProject baseline, CutProject candidate)
    {
        var lines = new List<string>();
        static string Number(double n) => n.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        static string Size(Sheet sheet) => $"{Number(sheet.WidthMm)} × {Number(sheet.HeightMm)} мм";
        static string Text(string? text) => text is null ? "не задано" : "«" +
            new string(text.Select(c => char.IsControl(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator or System.Globalization.UnicodeCategory.Format ? ' ' : c).ToArray()) + "»";
        void Diff<T>(string label, T left, T right, Func<T, string> format)
        {
            if (!EqualityComparer<T>.Default.Equals(left, right))
                lines.Add($"{label}: {format(left)} → {format(right)}.");
        }
        Diff("Название", baseline.Name, candidate.Name, Text);
        Diff("Номер заказа", baseline.OrderNumber, candidate.OrderNumber, Text);
        Diff("Материал", baseline.Material, candidate.Material, Text);
        Diff("Толщина, мм", baseline.ThicknessMm, candidate.ThicknessMm, Number);
        Diff("Лист", baseline.Sheet, candidate.Sheet, Size);
        Diff("Виртуальный стол", baseline.VirtualTable, candidate.VirtualTable,
            table => table is null ? "не задан явно" : Size(table));
        var last = Math.Max(baseline.Parts.Count, candidate.Parts.Count);
        var changed = 0;
        for (var i = 0; i < last; i++)
        {
            var left = i < baseline.Parts.Count ? baseline.Parts[i] : null;
            var right = i < candidate.Parts.Count ? candidate.Parts[i] : null;
            if (left == right) continue;
            changed++;
            if (changed <= 10)
            {
                static string PartText(Part? part) => part is null ? "нет" :
                    $"{Text(part.Name)}, {Number(part.WidthMm)} × {Number(part.HeightMm)} мм, {part.Quantity} шт.";
                lines.Add($"Деталь №{i + 1}: {PartText(left)} → {PartText(right)}");
            }
        }
        if (changed > 10) lines.Add($"Других изменённых позиций деталей: {changed - 10}.");

        var oldDxf = baseline.DxfWorkspace;
        var newDxf = candidate.DxfWorkspace;
        if ((oldDxf is null) != (newDxf is null))
            lines.Add(newDxf is null ? "Встроенный DXF удалён." : "Встроенный DXF добавлен.");
        else if (oldDxf is not null && newDxf is not null)
        {
            if (oldDxf.SourceAsciiDxf != newDxf.SourceAsciiDxf)
                lines.Add("Исходное содержимое встроенного DXF различается; равенство геометрии не проверялось.");
            if (oldDxf.LineAnnotationsJson != newDxf.LineAnnotationsJson)
                lines.Add("Записи назначений LINE, U или прямых цепей различаются.");
            if (oldDxf.MixedAnnotationsJson != newDxf.MixedAnnotationsJson)
                lines.Add("Записи назначений смешанных цепей различаются.");
        }

        var oldRecipe = baseline.ScreenLayoutRecipe;
        var newRecipe = candidate.ScreenLayoutRecipe;
        if ((oldRecipe is null) != (newRecipe is null))
            lines.Add(newRecipe is null ? "Связь с экранной раскладкой снята." : "Связь с экранной раскладкой добавлена.");
        else if (oldRecipe is not null && newRecipe is not null
            && !DxfScreenRecipeCodec.Serialize(oldRecipe).AsSpan().SequenceEqual(DxfScreenRecipeCodec.Serialize(newRecipe)))
            lines.Add("Сохранённые данные экранной раскладки различаются.");

        return lines.AsReadOnly();
    }
}
