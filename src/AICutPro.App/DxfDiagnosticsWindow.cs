using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using AICutPro.Core;

namespace AICutPro.App;

/// <summary>
/// Read-only, offline diagnostic report for the last DXF import attempt.
/// No automatic repair or cutting approval is exposed by this window.
/// </summary>
public sealed class DxfDiagnosticsWindow : Window
{
    private readonly TextBlock _details;
    private enum HelpLanguage { Russian, English, Chinese }

    public DxfDiagnosticsWindow(IReadOnlyList<DxfDiagnosticFinding> findings,
        Func<DuplicateLineChange, bool>? showOnDrawing = null,
        Func<DxfLineCrossing, bool>? showCrossing = null)
    {
        Title = "AI CutPro | Диагностика DXF";
        Width = 940;
        Height = 600;
        MinWidth = 700;
        MinHeight = 440;

        var title = new TextBlock
        {
            Text = $"Диагностика DXF: {findings.Count} замечаний",
            FontSize = 21,
            FontWeight = Avalonia.Media.FontWeight.Bold
        };
        var safety = new TextBlock
        {
            Text = "Диагностика и советы работают без ИИ и интернета. Исправления не применяются автоматически. Резка запрещена.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        };
        _details = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var list = new ListBox();
        var helpLanguage = HelpLanguage.Russian;
        var language = new Button { Content = "Справка и отчёт: RU" };
        AutomationProperties.SetAutomationId(language, "DxfDiagnosticHelpLanguage");
        var counts = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var search = new TextBox { Watermark = "Поиск по коду, тексту или типу (RU/EN/中文)", MaxLength = 120 };
        AutomationProperties.SetAutomationId(search, "DxfDiagnosticSearchBox");
        DxfDiagnosticSeverity? currentFilter = null;
        var exportBusy = false;
        var saveStatus = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var export = new Button { Content = "Сохранить показанный отчёт (.txt)" };
        var showLine = new Button { Content = "Показать точный дубль на чертеже", IsEnabled = false };
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };

        void UpdateMarkerButton(DxfDiagnosticFinding? finding)
        {
            var crossing = finding?.LineCrossing is not null;
            showLine.Content = crossing ? "Показать пересечение на чертеже" : "Показать точный дубль на чертеже";
            showLine.IsEnabled = crossing ? showCrossing is not null : showOnDrawing is not null && finding?.LinePair is not null;
        }

        void SetFilter(DxfDiagnosticSeverity? severity, DxfDiagnosticFinding? keep = null)
        {
            currentFilter = severity;
            var visible = DxfDiagnosticReport.Select(findings, currentFilter, search.Text);
            list.ItemsSource = visible.Select(f => new ListBoxItem
            {
                Content = f.LinePair is { } pair
                    ? helpLanguage == HelpLanguage.Chinese
                        ? $"{f.Help.Code}: LINE #{pair.KeptNumber} 与 #{pair.RemovedNumber} ({f.Layer})"
                        : $"{f.Help.Code}: LINE №{pair.KeptNumber} и №{pair.RemovedNumber} ({f.Layer})"
                    : $"{f.Help.Code}: " + (helpLanguage switch
                    {
                        HelpLanguage.English => f.Help.TitleEn + (f.Layer is null ? "" : $" (layer {f.Layer})"),
                        HelpLanguage.Chinese => DxfDiagnosticChinese.For(f.Help.Code).Title + (f.Layer is null ? "" : $"（图层：{f.Layer}）"),
                        _ => f.Help.TitleRu + (f.Layer is null ? "" : $" (слой {f.Layer})")
                    }),
                Tag = f
            }).ToArray();
            export.IsEnabled = !exportBusy && visible.Length > 0;
            UpdateMarkerButton(visible.FirstOrDefault());
            counts.Text = $"Показано: {visible.Length} из {findings.Count}.";
            if (visible.Length > 0)
            {
                var index = keep is null ? 0 : Math.Max(0, Array.IndexOf(visible, keep));
                list.SelectedIndex = index;
                ShowDetails(visible[index], helpLanguage);
                UpdateMarkerButton(visible[index]);
            }
            else
                _details.Text = findings.Count == 0
                    ? "Пока нет диагностических записей. Откройте DXF для проверки. " +
                      "Отсутствие сообщений само по себе не означает допуска к резке."
                    : !string.IsNullOrWhiteSpace(search.Text)
                        ? "По этому запросу в выбранной категории ничего не найдено."
                        : "В выбранной категории нет записей. Откройте «Все», чтобы увидеть полный отчёт.";
        }
        void AddFilter(string label, DxfDiagnosticSeverity? severity)
        {
            var count = severity is null ? findings.Count : findings.Count(x => x.Severity == severity);
            var button = new Button { Content = $"{label} ({count})" };
            button.Click += (_, _) => SetFilter(severity);
            filters.Children.Add(button);
        }
        AddFilter("Все", null);
        AddFilter("Ошибки", DxfDiagnosticSeverity.Error);
        AddFilter("Предупреждения", DxfDiagnosticSeverity.Warning);
        AddFilter("Сведения", DxfDiagnosticSeverity.Information);
        filters.Children.Add(language);
        language.Click += (_, _) =>
        {
            var selected = (list.SelectedItem as ListBoxItem)?.Tag as DxfDiagnosticFinding;
            helpLanguage = helpLanguage switch
            {
                HelpLanguage.Russian => HelpLanguage.English,
                HelpLanguage.English => HelpLanguage.Chinese,
                _ => HelpLanguage.Russian
            };
            language.Content = helpLanguage switch
            {
                HelpLanguage.English => "Справка и отчёт: EN",
                HelpLanguage.Chinese => "Справка и отчёт: 中文",
                _ => "Справка и отчёт: RU"
            };
            SetFilter(currentFilter, selected);
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("300,*")
        };
        Grid.SetColumn(list, 0);
        grid.Children.Add(list);

        var right = new ScrollViewer { Content = _details, Margin = new Thickness(16, 0, 0, 0) };
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);

        var close = new Button { Content = "Закрыть", HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Close();

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(export);
        actions.Children.Add(showLine);
        actions.Children.Add(close);
        showLine.Click += (_, _) =>
        {
            if (list.SelectedItem is not ListBoxItem { Tag: DxfDiagnosticFinding finding })
                return;
            var shown = finding.LineCrossing is { } crossing ? showCrossing?.Invoke(crossing)
                : finding.LinePair is { } pair ? showOnDrawing?.Invoke(pair) : false;
            if (shown == true)
                Close();
            else
                saveStatus.Text = "Чертёж изменился. Откройте свежий отчёт.";
        };
        var footer = new StackPanel { Spacing = 5 };
        footer.Children.Add(saveStatus);
        footer.Children.Add(actions);
        export.Click += async (_, _) =>
        {
            if (exportBusy) return;
            exportBusy = true;
            var filter = currentFilter;
            var query = search.Text;
            var reportLanguage = helpLanguage;
            export.IsEnabled = false;
            try
            {
                var report = reportLanguage == HelpLanguage.Chinese
                    ? DxfDiagnosticChinese.Format(findings, filter, query)
                    : DxfDiagnosticReport.Format(findings, filter, query, reportLanguage == HelpLanguage.English);
                var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Сохранить отчёт диагностики AI CutPro",
                    SuggestedFileName = "AICutPro-DXF-diagnostics.txt",
                    DefaultExtension = "txt",
                    FileTypeChoices = [new FilePickerFileType("Текст UTF-8") { Patterns = ["*.txt"] }]
                });
                if (target is null)
                {
                    saveStatus.Text = "Сохранение отчёта отменено.";
                    return;
                }
                var path = target.TryGetLocalPath();
                if (path is null)
                    throw new System.IO.IOException("Выберите локальный файл .txt.");
                await DxfDiagnosticReport.SaveNewTextFileAsync(path, report);
                saveStatus.Text = "Отчёт сохранён: " + System.IO.Path.GetFileName(path);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException)
            {
                saveStatus.Text = "Отчёт не сохранён. Выберите новое имя .txt. " + ex.Message;
            }
            finally
            {
                exportBusy = false;
                export.IsEnabled = DxfDiagnosticReport.Select(findings, currentFilter, search.Text).Length > 0;
            }
        };

        var panel = new DockPanel { LastChildFill = true, Margin = new Thickness(18) };
        var heading = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 16) };
        heading.Children.Add(title);
        heading.Children.Add(safety);
        heading.Children.Add(filters);
        heading.Children.Add(search);
        heading.Children.Add(counts);
        DockPanel.SetDock(heading, Dock.Top);
        panel.Children.Add(heading);
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(footer);
        panel.Children.Add(grid);
        Content = panel;

        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is ListBoxItem { Tag: DxfDiagnosticFinding finding })
            {
                ShowDetails(finding, helpLanguage);
                UpdateMarkerButton(finding);
            }
            else
                UpdateMarkerButton(null);
        };
        search.TextChanged += (_, _) => SetFilter(currentFilter);
        SetFilter(null);
    }

    private void ShowDetails(DxfDiagnosticFinding finding, HelpLanguage language)
    {
        var help = finding.Help;
        if (language == HelpLanguage.Chinese)
        {
            _details.Text = $"代码：{help.Code}\n问题：{DxfDiagnosticChinese.For(help.Code).Title}\n" +
                DxfDiagnosticChinese.Describe(finding) +
                "\n\n请保留原始 DXF。未验证的几何不得用于切割。";
            return;
        }
        _details.Text = language == HelpLanguage.English
            ? $"Code: {help.Code}\nProblem: {help.TitleEn}\n" +
              DxfDiagnosticReport.DescribeFinding(finding, true) +
              "\n\nKeep the original DXF. Unverified geometry is not cleared for cutting."
            : $"Код: {help.Code}\nПроблема: {help.TitleRu}\n" +
              DxfDiagnosticReport.DescribeFinding(finding) +
              "\n\nСохраняйте исходный DXF. Непроверенная геометрия не допускается к резке.";
    }
}
