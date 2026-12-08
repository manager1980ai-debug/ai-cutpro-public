using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Avalonia.Platform.Storage;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using AICutPro.Core;

namespace AICutPro.App;

public partial class MainWindow : Window
{
    // One fail-closed, preview-only policy for DXF edits and exported geometry.
    // This does not grant a CAM or equipment-motion authorization.
    private static PreviewTopologyResult ValidatePreviewDrawing(
        IReadOnlyList<PreviewPath> rings, double toleranceMm = 0.01) =>
        PreviewGeometryTolerancePolicy.Create(toleranceMm, toleranceMm)
            .ValidateDrawing(rings);

    private NestingResult _result = ShelfNester.Arrange(SampleJob.Sheet, SampleJob.Parts);
    private int _step;
    private CutProject _project = CutProject.CreateDefault();
    private bool _screenRecipeDirty;
    private int _selectedProjectPart;
    private bool _refreshingProjectParts;
    private WorkspaceGeometry _workspace = WorkspaceGeometry.Default;
    private VirtualMachine _virtualMachine = VirtualMachine.Create(WorkspaceGeometry.Default);
    private DxfImportResult? _dxfPreview;
    private DxfImportResult? _dxfContourScreenRejectedDocument;
    private bool _dxfContourScreenBusy;
    private SheetOperationsWindow? _activeOperationsEditor;
    private DxfPreviewHistory? _dxfHistory;
    private IReadOnlyList<DxfDiagnosticFinding> _dxfDiagnostics = [];
    private int? _selectedPlacement;
    private int? _selectedDxfLine;
    private (DxfImportResult Document, int Index)? _selectedCircularHole;
    private PreviewHoleFrame? _holeFrame;
    private (DxfImportResult Document, PreviewPartDetails Details)? _selectedDxfPart;
    private (DxfImportResult Document, double Tolerance, PreviewPartInspection? Inspector)? _partInspection;

    private PreviewPartDetails? ActiveDxfPart =>
        _selectedDxfPart is { } selected && ReferenceEquals(selected.Document, _dxfPreview) &&
        _partInspection is { } inspected && TryParseGeometryTolerance(DxfToleranceBox.Text, out var tolerance) &&
        tolerance == inspected.Tolerance ? selected.Details : null;

    private int? ActiveCircularHoleIndex =>
        _selectedCircularHole is { } selected && ReferenceEquals(selected.Document, _dxfPreview)
            ? selected.Index : null;
    private (DxfImportResult Document, DxfLine Line)? _diagnosticLineHighlight;
    private (DxfImportResult Document, IReadOnlyList<DxfDiagnosticFinding> Report, Point2 Point)? _diagnosticCrossingHighlight;
    private double _zoom = 1;
    private double _panX, _panY;
    private double _viewScale, _viewOx, _viewOy;
    private bool _viewInvertsY;
    private double _viewMaxY;
    private bool _panning;
    private Avalonia.Point _lastPointer;
    private sealed record HoleDrag(IPointer Pointer, DxfImportResult Document, int Index,
        DxfCircle Hole, Point Start, double Scale, double OriginX, double OriginY, bool InvertsY);
    private HoleDrag? _holeDrag;
    private Ellipse? _holeDragGuide;
    private const double HoleDragThreshold = 4;


    public MainWindow() : this(openCommandLine: true) { }

    private MainWindow(bool openCommandLine)
    {
        InitializeComponent();
        ShowProjectFields(_project);
        SheetCanvas.PointerWheelChanged += CanvasPointerWheelChanged;
        SheetCanvas.PointerPressed += CanvasPointerPressed;
        SheetCanvas.PointerMoved += CanvasPointerMoved;
        SheetCanvas.PointerReleased += CanvasPointerReleased;
        SheetCanvas.PointerCaptureLost += (_, e) =>
        {
            if (_holeDrag?.Pointer == e.Pointer) ClearHoleDrag();
            if (_sheetDrag?.Pointer == e.Pointer) CancelSheetDrag();
            _panning = false;
        };
        UpdateSummary();
        if (!openCommandLine) return;
        // Open a DXF directly from the command line, without a file-picker.
        // This is also useful for file associations and UI acceptance tests.
        Opened += (_, _) =>
        {
            var args = Environment.GetCommandLineArgs();
            if (args.Length != 3) return;
            if (args[1] == "--open-project")
            {
                try
                {
                    var file = new FileInfo(args[2]);
                    if (file.Length is <= 0 or > 20_000_000)
                        throw new FormatException("Project file size is invalid.");
                    var candidate = CutProjectSerializer.Deserialize(
                        File.ReadAllText(file.FullName));
                    _selectedProjectPart = 0;
                    AdoptProject(candidate);
                    StatusText.Text = $"Проект «{candidate.Name}» открыт: " +
                        $"{candidate.Parts.Count} деталей, лист " +
                        $"{candidate.Sheet.WidthMm:0.###} × {candidate.Sheet.HeightMm:0.###} мм.";
                }
                catch (Exception ex) when (ex is IOException or FormatException or
                                           UnauthorizedAccessException or ArgumentException)
                {
                    StatusText.Text = "Открытие проекта отклонено: " + ex.Message;
                }
                return;
            }
            if (args[1] is not ("--open-dxf" or "--diagnose-dxf-prefix")) return;
            try
            {
                var file = new FileInfo(args[2]);
                if (file.Length is <= 0 or > 8_000_000)
                    throw new FormatException("DXF file must contain 1..8000000 bytes.");
                ImportDxfBytes(File.ReadAllBytes(file.FullName), args[1] == "--diagnose-dxf-prefix");
            }
            catch (Exception ex) { ReportDxfImportFailure(ex); }
        };
    }

    private void UpdateSummary()
    {
        WorkspaceText.Text = $"Стол: {_workspace.Table.WidthMm:0.###} × {_workspace.Table.HeightMm:0.###} мм\\nЛист: {_workspace.MaterialSheet.WidthMm:0.###} × {_workspace.MaterialSheet.HeightMm:0.###} мм".Replace("\\n", "\n");
        PartsText.Text = $"Деталей на листе: {_result.Placements.Count}";
        UtilizationText.Text = $"Использовано: {_result.UtilizationPercent:F1} %";
        WasteText.Text = $"Свободно: {_result.WasteAreaMm2 / 1_000_000:F2} м²";
        UpdatePartCard();
        UpdateHoleSummary();
        UpdateMachineCard();
        RenderSheet();
    }

    private void UpdateMachineCard()
    {
        var head = _virtualMachine.MachineCoordinates;
        var relative = _virtualMachine.WorkCoordinates;
        CoordinatesText.Text = $"Машинные: X {head.X:0.###}, Y {head.Y:0.###}, Z {head.Z:0.###} мм\n" +
            $"Рабочие: X {relative.X:0.###}, Y {relative.Y:0.###}, Z {relative.Z:0.###} мм";
        CheckpointText.Text = "Точки листа:\n" + string.Join("\n",
            _virtualMachine.Checkpoints.Select(p => $"{p.Name}: X {p.Position.X:0.###}, Y {p.Position.Y:0.###}"));
    }

    private void UpdatePartCard()
    {
        if (ActiveCircularHoleIndex is null && _holeFrame is not null)
        {
            _holeFrame = null;
            HoleFrameText.Text = "Центр в координатах чертежа, мм";
            HoleCenterXBox.Text = HoleCenterYBox.Text = HoleDiameterBox.Text = "";
        }
        if (_dxfPreview is not null)
        {
            if (ActiveCircularHoleIndex is int holeIndex &&
                _dxfPreview.Shapes.OfType<DxfCircle>().ElementAtOrDefault(holeIndex) is { } hole)
            {
                var center = DisplayHoleCenter(hole);
                var reference = _holeFrame is null ? "на чертеже" : "от метки 0 детали";
                SelectedPartText.Text = $"Круглое отверстие: Ø {2 * hole.Radius:0.###} мм\n" +
                    $"Центр {reference}: X {center.X:0.###}, Y {center.Y:0.###} мм\n" +
                    "Перетащите отверстие или измените значения слева и нажмите «Изменить круглое отверстие».";
                return;
            }
            if (ActiveDxfPart is { } part)
            {
                var other = part.Cutouts - part.RoundCutoutGroups.Sum(g => g.Count);
                var groups = string.Join(", ", part.RoundCutoutGroups.Take(6)
                    .Select(g => $"Ø{g.DiameterMm:0.###} мм ({g.Count})"));
                if (part.RoundCutoutGroups.Count > 6) groups += ", …";
                SelectedPartText.Text = $"Выбрана деталь: {part.Bounds.WidthMm:0.###} × {part.Bounds.HeightMm:0.###} мм\n" +
                    $"Отверстий и вырезов: {part.Cutouts}" +
                    (groups.Length > 0 ? $"\nКруглые: {groups}" : "") +
                    (other > 0 ? $"\nДругие вырезы: {other}" : "");
                return;
            }
            var lines = _dxfPreview.Shapes.OfType<DxfLine>().ToArray();
            if (_selectedDxfLine is int lineIndex && lineIndex >= 0 && lineIndex < lines.Length)
            {
                var line = lines[lineIndex];
                SelectedPartText.Text = $"DXF LINE №{lineIndex + 1}, слой {line.Layer}\\n" +
                    $"Начало X {line.Start.X:0.###}, Y {line.Start.Y:0.###} мм\\n" +
                    $"Конец X {line.End.X:0.###}, Y {line.End.Y:0.###} мм\\n" +
                    "Выберите «Технологические линии (предпросмотр)» для назначения операции; резка запрещена.";
            }
            else
                SelectedPartText.Text = "DXF: щёлкните по прямой LINE, чтобы выбрать её. " +
                    "Щёлкните внутри детали, чтобы увидеть размеры, или по круглому отверстию, чтобы его изменить.";
            return;
        }
        if (_selectedPlacement is not int index || index < 0 || index >= _result.Placements.Count)
        {
            SelectedPartText.Text = "Не выбрана. Щёлкните по прямоугольнику на листе.";
            return;
        }
        var p = _result.Placements[index];
        SelectedPartText.Text = $"{p.Name} №{p.Index + 1}\nРазмер: {p.WidthMm:0.###} × {p.HeightMm:0.###} мм\nX: {p.Xmm:0.###} мм; Y: {p.Ymm:0.###} мм\nПоворот: {(p.Rotated ? "90°" : "нет")}\nГеометрия: демонстрационный прямоугольник";
    }

    private void UpdateHoleSummary()
    {
        if (_dxfPreview is null)
        {
            HoleSummaryText.Text = "Демонстрация: отверстия не заданы.";
            return;
        }
        var circles = _dxfPreview.Shapes.OfType<DxfCircle>().ToArray();
        if (circles.Length == 0)
        {
            HoleSummaryText.Text = "Круговых элементов нет.";
            return;
        }
        HoleSummaryText.Text = string.Join("\n", circles
            .GroupBy(circle => Math.Round(circle.Radius * 2, 3))
            .OrderBy(group => group.Key)
            .Select(group => $"Ø {group.Key:0.###} мм: {group.Count()} шт."))
            + "\nЭто сводка всех CIRCLE в DXF, классификация отверстий требует проверки.";
    }

    private void SetView(double minX, double minY, double maxX, double maxY, bool invertY,
        double insetX = 14, double insetY = 14)
    {
        var width = Math.Max(1, maxX - minX);
        var height = Math.Max(1, maxY - minY);
        var fit = Math.Min(Math.Max(1, SheetCanvas.Bounds.Width - insetX - 14) / width,
                           Math.Max(1, SheetCanvas.Bounds.Height - insetY - 14) / height);
        _viewScale = fit * _zoom;
        _viewOx = insetX - minX * _viewScale + _panX;
        _viewOy = insetY + (invertY ? maxY : -minY) * _viewScale + _panY;
        _viewInvertsY = invertY;
        _viewMaxY = maxY;
    }

    private double ScreenX(double x) => _viewOx + x * _viewScale;
    private double ScreenY(double y) => _viewOy + (_viewInvertsY ? -y : y) * _viewScale;

    private void RenderSheet()
    {
        if (_diagnosticLineHighlight is { } focus && !ReferenceEquals(focus.Document, _dxfPreview))
            _diagnosticLineHighlight = null;
        if (_diagnosticCrossingHighlight is { } crossing &&
            (!ReferenceEquals(crossing.Document, _dxfPreview) || !ReferenceEquals(crossing.Report, _dxfDiagnostics)))
            _diagnosticCrossingHighlight = null;
        if (SheetCanvas.Bounds.Width < 40 || SheetCanvas.Bounds.Height < 40) return;
        SheetCanvas.Children.Clear();
        if (_dxfPreview is not null) { RenderDxf(); return; }
        SetView(0, 0, _workspace.Table.WidthMm, _workspace.Table.HeightMm, false,
            TableRulerLeft + 14, TableRulerTop + 14);
        var table = new Rectangle
        {
            Width = _workspace.Table.WidthMm * _viewScale,
            Height = _workspace.Table.HeightMm * _viewScale,
            Stroke = Brush.Parse("#A6B6C7"), StrokeThickness = 2,
            Fill = Brush.Parse("#101D2A")
        };
        Canvas.SetLeft(table, ScreenX(0));
        Canvas.SetTop(table, ScreenY(0));
        SheetCanvas.Children.Add(table);
        var sheet = new Rectangle
        {
            Width = _result.Sheet.WidthMm * _viewScale,
            Height = _result.Sheet.HeightMm * _viewScale,
            Stroke = Brush.Parse("#2EA5FF"), StrokeThickness = 2,
            Fill = Brush.Parse("#1D344D")
        };
        Canvas.SetLeft(sheet, SheetX(0));
        Canvas.SetTop(sheet, SheetY(0));
        SheetCanvas.Children.Add(sheet);
        if (_sheetDrag is null && _sheetOffset == default)
        {
            foreach (var checkpoint in _virtualMachine.Checkpoints)
            {
                var px = ScreenX(checkpoint.Position.X);
                var py = ScreenY(checkpoint.Position.Y);
                SheetCanvas.Children.Add(new Line
                {
                    StartPoint = new Avalonia.Point(px - 5, py),
                    EndPoint = new Avalonia.Point(px + 5, py),
                    Stroke = Brush.Parse("#FFD36B"), StrokeThickness = 2
                });
                SheetCanvas.Children.Add(new Line
                {
                    StartPoint = new Avalonia.Point(px, py - 5),
                    EndPoint = new Avalonia.Point(px, py + 5),
                    Stroke = Brush.Parse("#FFD36B"), StrokeThickness = 2
                });
            }
            var headPos = _virtualMachine.Head;
            var headMarker = new Ellipse
            {
                Width = 10, Height = 10, Stroke = Brush.Parse("#FFFFFF"),
                StrokeThickness = 2, Fill = Brush.Parse("#F27067")
            };
            Canvas.SetLeft(headMarker, ScreenX(headPos.X) - 5);
            Canvas.SetTop(headMarker, ScreenY(headPos.Y) - 5);
            SheetCanvas.Children.Add(headMarker);
        }
        foreach (var (item, index) in _result.Placements.Select((p, i) => (p, i)))
        {
            var selected = _selectedPlacement == index;
            var rect = new Rectangle
            {
                Width = item.WidthMm * _viewScale, Height = item.HeightMm * _viewScale,
                RadiusX = 4, RadiusY = 4,
                Stroke = Brush.Parse(selected ? "#FFD36B" : "#71D1FF"),
                StrokeThickness = selected ? 3 : 1.5,
                Fill = Brush.Parse(index < _step ? "#42AD89" : "#557A9D")
            };
            Canvas.SetLeft(rect, SheetX(item.Xmm));
            Canvas.SetTop(rect, SheetY(item.Ymm));
            SheetCanvas.Children.Add(rect);
        }
        RenderWorkspaceRulers();
    }

    private void ResetView()
    {
        _zoom = 1;
        _panX = _panY = 0;
        _selectedPlacement = null;
        _selectedDxfLine = null;
        _selectedDxfPart = null;
    }

    private void CanvasPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_holeDrag is not null || _sheetDrag is not null)
        {
            e.Handled = true;
            return;
        }
        var pointer = e.GetPosition(SheetCanvas);
        var factor = e.Delta.Y > 0 ? 1.15 : 1 / 1.15;
        var newZoom = Math.Clamp(_zoom * factor, 0.2, 40);
        if (Math.Abs(newZoom - _zoom) < 1e-9) return;
        var ratio = newZoom / _zoom;
        var insetX = _dxfPreview is null ? TableRulerLeft + 14 : 14;
        var insetY = _dxfPreview is null ? TableRulerTop + 14 : 14;
        _panX = (pointer.X - insetX) * (1 - ratio) + _panX * ratio;
        _panY = (pointer.Y - insetY) * (1 - ratio) + _panY * ratio;
        _zoom = newZoom;
        RenderSheet();
        e.Handled = true;
    }

    private void CanvasPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_holeDrag is not null || _sheetDrag is not null) return;
        var current = e.GetCurrentPoint(SheetCanvas);
        if (current.Properties.IsRightButtonPressed || current.Properties.IsMiddleButtonPressed)
        {
            _panning = true;
            _lastPointer = current.Position;
            e.Pointer.Capture(SheetCanvas);
            e.Handled = true;
            return;
        }
        if (!current.Properties.IsLeftButtonPressed) return;
        if (_dxfPreview is not null)
        {
            var lines = _dxfPreview.Shapes.OfType<DxfLine>().ToArray();
            // Screen coordinates use the current zoom/pan and DXF Y direction.
            // Selection is conservative: no click near a line means no hit.
            var canvasPoint = current.Position;
            if (!double.IsFinite(_viewScale) || _viewScale <= 0) return;
            var modelX = (canvasPoint.X - _viewOx) / _viewScale;
            var modelY = (canvasPoint.Y - _viewOy) / (_viewInvertsY ? -_viewScale : _viewScale);
            var modelPoint = new Point2(modelX, modelY);
            _selectedDxfPart = null;
            if (TryParseGeometryTolerance(DxfToleranceBox.Text, out var toleranceMm) &&
                PreviewCircleHoleEditor.PickHole(_dxfPreview, modelPoint,
                    5.0 / _viewScale, 1.0 / _viewScale, toleranceMm) is int holeIndex)
            {
                SelectCircularHole(_dxfPreview, holeIndex);
                StatusText.Text = "Отверстие выбрано. Чертёж не изменён.";
                RenderSheet();
                if (current.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
                {
                    _holeDrag = new HoleDrag(e.Pointer, _dxfPreview, holeIndex,
                        _dxfPreview.Shapes.OfType<DxfCircle>().ElementAt(holeIndex),
                        canvasPoint, _viewScale, _viewOx, _viewOy, _viewInvertsY);
                    e.Pointer.Capture(SheetCanvas);
                }
                e.Handled = true;
                return;
            }
            _selectedCircularHole = null;
            _selectedDxfLine = DxfLinePicker.Pick(
                lines, modelPoint, 7.0 / _viewScale,
                ambiguityToleranceMm: 1.0 / _viewScale);
            if (_selectedDxfLine is null && TryParseGeometryTolerance(DxfToleranceBox.Text, out var partTolerance))
            {
                if (_partInspection is not { } entry || !ReferenceEquals(entry.Document, _dxfPreview) ||
                    entry.Tolerance != partTolerance)
                    _partInspection = (_dxfPreview, partTolerance, PreviewPartInspection.Create(_dxfPreview, partTolerance));
                if (_partInspection.Value.Inspector?.Find(new(modelX, modelY)) is { } part)
                    _selectedDxfPart = (_dxfPreview, part);
            }
            UpdatePartCard();
            StatusText.Text = _selectedDxfLine is int hit
                ? $"Выбрана DXF LINE №{hit + 1}, слой {lines[hit].Layer}. Редактирование исходного файла не выполнялось."
                : ActiveDxfPart is not null ? "Деталь выбрана. Чертёж не изменён."
                : "Деталь или линия не выбрана. Щёлкните внутри детали или ближе к одной прямой.";
            RenderSheet();
            e.Handled = true;
            return;
        }
        var pt = current.Position;
        _selectedPlacement = null;
        for (var i = _result.Placements.Count - 1; i >= 0; i--)
        {
            var p = _result.Placements[i];
            if (pt.X >= SheetX(p.Xmm) && pt.X <= SheetX(p.Xmm + p.WidthMm) &&
                pt.Y >= SheetY(p.Ymm) && pt.Y <= SheetY(p.Ymm + p.HeightMm))
            {
                _selectedPlacement = i;
                break;
            }
        }
        if (_selectedPlacement is null) BeginSheetDrag(e, pt);
        UpdatePartCard();
        RenderSheet();
        e.Handled = true;
    }

    private PreviewPoint DisplayHoleCenter(DxfCircle hole)
    {
        var center = new PreviewPoint(hole.Center.X, hole.Center.Y);
        return _holeFrame?.ToLocal(center) ?? center;
    }

    private void SelectCircularHole(DxfImportResult document, int index)
    {
        var hole = document.Shapes.OfType<DxfCircle>().ElementAt(index);
        _selectedCircularHole = (document, index);
        _holeFrame = TryParseGeometryTolerance(DxfToleranceBox.Text, out var tolerance)
            ? PreviewCircleHoleEditor.PartFrame(document, index, tolerance) : null;
        var center = DisplayHoleCenter(hole);
        HoleFrameText.Text = _holeFrame is null
            ? "Центр в координатах чертежа, мм"
            : "Центр от метки 0 детали, мм: X вправо, Y вверх";
        _selectedDxfLine = null;
        HoleCircleIndexBox.Text = (index + 1).ToString(CultureInfo.InvariantCulture);
        HoleCenterXBox.Text = center.X.ToString("G17", CultureInfo.CurrentCulture);
        HoleCenterYBox.Text = center.Y.ToString("G17", CultureInfo.CurrentCulture);
        HoleDiameterBox.Text = (hole.Radius * 2).ToString("G17", CultureInfo.CurrentCulture);
        DxfGeometrySection.IsChecked = true;
        UpdatePartCard();
    }

    private void CanvasPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_sheetDrag is { } sheetDrag && sheetDrag.Pointer == e.Pointer)
        {
            LiveSheetDrag(sheetDrag, e.GetPosition(SheetCanvas));
            ShowSheetPosition();
            RenderSheet();
            e.Handled = true;
            return;
        }
        if (_holeDrag is { } drag && drag.Pointer == e.Pointer)
        {
            var position = e.GetPosition(SheetCanvas);
            if (TryHoleDragCenter(drag, position, out var center))
            {
                if (_holeDragGuide is null)
                {
                    _holeDragGuide = new Ellipse
                    {
                        Width = 2 * drag.Hole.Radius * drag.Scale,
                        Height = 2 * drag.Hole.Radius * drag.Scale,
                        Stroke = Brush.Parse("#FFD36B"),
                        StrokeThickness = 2,
                        StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 4, 3 },
                        IsHitTestVisible = false
                    };
                }
                if (!SheetCanvas.Children.Contains(_holeDragGuide))
                    SheetCanvas.Children.Add(_holeDragGuide);
                Canvas.SetLeft(_holeDragGuide, drag.OriginX + (center.X - drag.Hole.Radius) * drag.Scale);
                Canvas.SetTop(_holeDragGuide, drag.OriginY + (drag.InvertsY ? -center.Y : center.Y) *
                    drag.Scale - drag.Hole.Radius * drag.Scale);
            }
            else if (_holeDragGuide is not null)
                SheetCanvas.Children.Remove(_holeDragGuide);
            e.Handled = true;
            return;
        }
        if (!_panning) return;
        var pt = e.GetPosition(SheetCanvas);
        _panX += pt.X - _lastPointer.X;
        _panY += pt.Y - _lastPointer.Y;
        _lastPointer = pt;
        RenderSheet();
    }

    private bool TryHoleDragCenter(HoleDrag drag, Point position, out PreviewPoint center)
    {
        center = default;
        if (!ReferenceEquals(drag.Document, _dxfPreview) || ActiveCircularHoleIndex != drag.Index ||
            drag.Scale != _viewScale || drag.OriginX != _viewOx || drag.OriginY != _viewOy ||
            drag.InvertsY != _viewInvertsY) return false;
        var dx = position.X - drag.Start.X;
        var dy = position.Y - drag.Start.Y;
        if (dx * dx + dy * dy < HoleDragThreshold * HoleDragThreshold) return false;
        center = new PreviewPoint(drag.Hole.Center.X + dx / drag.Scale,
            drag.Hole.Center.Y + dy / (drag.InvertsY ? -drag.Scale : drag.Scale));
        return true;
    }

    private void ClearHoleDrag()
    {
        _holeDrag = null;
        if (_holeDragGuide is not null) SheetCanvas.Children.Remove(_holeDragGuide);
        _holeDragGuide = null;
    }

    private async void CanvasPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_sheetDrag is { } sheetDrag && sheetDrag.Pointer == e.Pointer &&
            e.InitialPressMouseButton == MouseButton.Left)
        {
            LiveSheetDrag(sheetDrag, e.GetPosition(SheetCanvas));
            _sheetDrag = null;
            e.Pointer.Capture(null);
            ShowSheetPosition();
            if (_sheetOffset != sheetDrag.Initial)
            {
                _sheetPositionDirty = true;
                StatusText.Text = "Лист перемещён только на экране. Детали на листе не изменились.";
            }
            RenderSheet();
            e.Handled = true;
            return;
        }
        if (_holeDrag is { } drag && drag.Pointer == e.Pointer)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            var move = TryHoleDragCenter(drag, e.GetPosition(SheetCanvas), out var center);
            ClearHoleDrag();
            e.Pointer.Capture(null);
            e.Handled = true;
            if (move)
                await ApplyCircleHoleEdit(drag.Document, drag.Index, center, drag.Hole.Radius * 2,
                    preserveView: true);
            return;
        }
        if (!_panning) return;
        _panning = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void RenderDxf()
    {
        if (_dxfPreview == null) return;
        var points = new List<Point2>();
        foreach (var shape in _dxfPreview.Shapes)
        {
            switch (shape)
            {
                case DxfLine line:
                    points.Add(line.Start); points.Add(line.End);
                    break;
                case DxfArc arc:
                    points.AddRange(DxfArcPreview.Sample(arc));
                    break;
                case DxfCircle circle:
                    points.Add(new Point2(circle.Center.X - circle.Radius, circle.Center.Y - circle.Radius));
                    points.Add(new Point2(circle.Center.X + circle.Radius, circle.Center.Y + circle.Radius));
                    break;
                case DxfPolyline poly:
                    points.AddRange(poly.Vertices);
                    break;
                case DxfBulgedPolyline curved:
                    var curvedPoints = VirtualToolpath.Sample(DxfBulgePreview.Build(curved));
                    points.AddRange(curvedPoints.Points.Select(p => new Point2(p.X, p.Y)));
                    break;
            }
        }
        if (points.Count == 0) return;
        var minX = points.Min(p => p.X);
        var maxX = points.Max(p => p.X);
        var minY = points.Min(p => p.Y);
        var maxY = points.Max(p => p.Y);
        SetView(minX, minY, maxX, maxY, true);
        var scale = _viewScale;
        if (!double.IsFinite(scale) || scale <= 0) return;
        double X(double x) => ScreenX(x);
        double Y(double y) => ScreenY(y);
        var stroke = Brush.Parse("#75D2FF");
        void AddLine(Point2 a, Point2 b, bool selected = false)
        {
            SheetCanvas.Children.Add(new Line
            {
                StartPoint = new Avalonia.Point(X(a.X), Y(a.Y)),
                EndPoint = new Avalonia.Point(X(b.X), Y(b.Y)),
                Stroke = selected ? Brush.Parse("#FFD36B") : stroke,
                StrokeThickness = selected ? 4 : 1.6
            });
        }
        var currentLineIndex = 0;
        var currentCircleIndex = 0;
        foreach (var shape in _dxfPreview.Shapes)
        {
            switch (shape)
            {
                case DxfLine line:
                    AddLine(line.Start, line.End, _selectedDxfLine == currentLineIndex);
                    currentLineIndex++;
                    break;
                case DxfArc arc:
                    var arcPoints = DxfArcPreview.Sample(arc);
                    for (var i = 1; i < arcPoints.Count; i++) AddLine(arcPoints[i-1], arcPoints[i]);
                    break;
                case DxfCircle circle:
                    var selectedHole = ActiveCircularHoleIndex == currentCircleIndex++;
                    var ellipse = new Ellipse
                    {
                        Width = 2 * circle.Radius * scale,
                        Height = 2 * circle.Radius * scale,
                        Stroke = selectedHole ? Brush.Parse("#FFD36B") : stroke,
                        StrokeThickness = selectedHole ? 4 : 1.6
                    };
                    Canvas.SetLeft(ellipse, X(circle.Center.X - circle.Radius));
                    Canvas.SetTop(ellipse, Y(circle.Center.Y + circle.Radius));
                    SheetCanvas.Children.Add(ellipse);
                    break;
                case DxfPolyline poly:
                    for (var i = 1; i < poly.Vertices.Count; i++) AddLine(poly.Vertices[i - 1], poly.Vertices[i]);
                    if (poly.Closed) AddLine(poly.Vertices[^1], poly.Vertices[0]);
                    break;
                case DxfBulgedPolyline curved:
                    var curvedSample = VirtualToolpath.Sample(DxfBulgePreview.Build(curved));
                    for (var i = 1; i < curvedSample.Points.Count; i++)
                        AddLine(new Point2(curvedSample.Points[i - 1].X, curvedSample.Points[i - 1].Y),
                                new Point2(curvedSample.Points[i].X, curvedSample.Points[i].Y));
                    break;
            }
        }
        if (ActiveDxfPart is { } part)
        {
            var outline = VirtualToolpath.Sample(part.Outline);
            for (var i = 1; i < outline.Points.Count; ++i)
            {
                var a = outline.Points[i - 1];
                var b = outline.Points[i];
                AddLine(new(a.X, a.Y), new(b.X, b.Y), selected: true);
            }
        }
        if (ActiveCircularHoleIndex is not null && _holeFrame is { } frame)
        {
            var anchor = new Point(X(frame.Origin.X), Y(frame.Origin.Y));
            var color = Brush.Parse("#FFD36B");
            var cross = new Ellipse
            {
                Width = 8, Height = 8, Stroke = color, StrokeThickness = 2,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(cross, anchor.X - 4);
            Canvas.SetTop(cross, anchor.Y - 4);
            SheetCanvas.Children.Add(cross);
            var label = new TextBlock { Text = "0 детали", Foreground = color, IsHitTestVisible = false };
            Canvas.SetLeft(label, anchor.X + 8);
            Canvas.SetTop(label, anchor.Y - 18);
            SheetCanvas.Children.Add(label);
        }
        if (_diagnosticLineHighlight is { } highlighted &&
            ReferenceEquals(highlighted.Document, _dxfPreview))
        {
            var line = highlighted.Line;
            SheetCanvas.Children.Add(new Line
            {
                StartPoint = new Avalonia.Point(X(line.Start.X), Y(line.Start.Y)),
                EndPoint = new Avalonia.Point(X(line.End.X), Y(line.End.Y)),
                Stroke = Brush.Parse("#F662C4"), StrokeThickness = 5, IsHitTestVisible = false
            });
        }
        if (_diagnosticCrossingHighlight is { } crossing)
        {
            var dot = new Ellipse
            {
                Width = 12, Height = 12, Fill = Brush.Parse("#4DF4A5"),
                Stroke = Brush.Parse("#101D2A"), StrokeThickness = 2, IsHitTestVisible = false
            };
            Canvas.SetLeft(dot, X(crossing.Point.X) - 6);
            Canvas.SetTop(dot, Y(crossing.Point.Y) - 6);
            SheetCanvas.Children.Add(dot);
        }

    }

    private void ShowSheetOperationsClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_activeOperationsEditor is { IsVisible: true })
        {
            _activeOperationsEditor.Activate();
            StatusText.Text = "Редактор технологических операций уже открыт.";
            return;
        }
        try
        {
            if (_dxfPreview?.ReadAudit is { DiagnosticOnly: true } readAudit)
                throw new FormatException(readAudit.DiagnosticBlockRu);
            var editor = new SheetOperationsWindow(
                _dxfPreview, _workspace.MaterialSheet, _selectedDxfLine,
                _project.DxfWorkspace);
            _activeOperationsEditor = editor;
            editor.Closed += (_, _) =>
            {
                if (_project.DxfWorkspace is { } embedded)
                {
                    try
                    {
                        var snapshot = editor.ExportEmbeddedWorkspace(embedded.SourceAsciiDxf);
                        // Fail closed: the project is changed only on successful
                        // exact-geometry validation of all technology registers.
                        _dxfHistory?.UpdateCurrentWorkspace(snapshot);
                        _project = _project with { DxfWorkspace = snapshot };
                        StatusText.Text = "Назначения DXF сохранены в текущем проекте (в памяти). Запишите JSON.";
                    }
                    catch (Exception ex) when (ex is FormatException or ArgumentException)
                    {
                        StatusText.Text = "Не удалось принять назначения DXF: " + ex.Message;
                    }
                }
                if (ReferenceEquals(_activeOperationsEditor, editor))
                    _activeOperationsEditor = null;
            };
            editor.Show();
            StatusText.Text = _project.DxfWorkspace is not null
                ? "DXF и технологические назначения загружены из проекта. Управление станком запрещено."
                : "Открыт предпросмотр технологических линий. CAM и резка запрещены.";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            StatusText.Text = "Редактор DXF не открыт: " + ex.Message;
        }
    }

    private void ShowDxfDiagnosticsClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var report = _dxfDiagnostics;
        var document = _dxfPreview;
        var diagnostics = new DxfDiagnosticsWindow(report, pair =>
        {
            if (document is null || !ReferenceEquals(document, _dxfPreview) ||
                !ReferenceEquals(report, _dxfDiagnostics) ||
                pair.KeptNumber < 1 || pair.KeptNumber > document.Shapes.Count ||
                pair.RemovedNumber < 1 || pair.RemovedNumber > document.Shapes.Count ||
                !Equals(document.Shapes[pair.KeptNumber - 1], pair.KeptLine) ||
                !Equals(document.Shapes[pair.RemovedNumber - 1], pair.RemovedLine))
                return false;
            _diagnosticCrossingHighlight = null;
            _diagnosticLineHighlight = (document, pair.KeptLine);
            ResetView();
            RenderSheet();
            StatusText.Text = $"На чертеже выделены совпадающие LINE №{pair.KeptNumber} и №{pair.RemovedNumber}. Геометрия не изменена.";
            Activate();
            return true;
        }, crossing =>
        {
            if (document is null || !ReferenceEquals(document, _dxfPreview) ||
                !ReferenceEquals(report, _dxfDiagnostics))
                return false;
            _diagnosticLineHighlight = null;
            _diagnosticCrossingHighlight = (document, report, crossing.Position);
            ResetView();
            RenderSheet();
            StatusText.Text = $"На чертеже отмечено пересечение LINE №{crossing.FirstNumber} и №{crossing.SecondNumber}. Геометрия не изменена.";
            Activate();
            return true;
        });
        diagnostics.Show();
        StatusText.Text = $"Открыта диагностика DXF: {_dxfDiagnostics.Count} замечаний. CAM и резка запрещены.";
    }

    private async void ShowDxfContourScreenClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await ShowDxfContourScreenAsync(null);

    private async void ShowDxfCopiesScreenClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!int.TryParse(DxfDisplayCopiesBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var copies) ||
            copies is < 1 or > DxfVirtualContourPreview.MaxDisplayCopies)
        {
            StatusText.Text = $"Экранная раскладка: укажите число копий от 1 до {DxfVirtualContourPreview.MaxDisplayCopies}.";
            return;
        }
        await ShowDxfContourScreenAsync(copies);
    }

    private bool TryGetScreenClearance(out int clearanceMm) =>
        int.TryParse(DxfDisplayClearanceBox.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture,
            out clearanceMm) && clearanceMm is >= DxfVirtualContourPreview.MinDisplayClearanceMm
            and <= DxfVirtualContourPreview.MaxDisplayClearanceMm;

    private void RejectScreenClearance() =>
        StatusText.Text = $"Экранная раскладка: укажите целые поля и зазоры от " +
            $"{DxfVirtualContourPreview.MinDisplayClearanceMm} до {DxfVirtualContourPreview.MaxDisplayClearanceMm} мм.";

    private async System.Threading.Tasks.Task ShowDxfContourScreenAsync(int? copies)
    {
        if (_dxfContourScreenBusy)
            return;
        var document = _dxfPreview;
        if (document is null || ReferenceEquals(document, _dxfContourScreenRejectedDocument))
        {
            StatusText.Text = "Экранные контуры DXF недоступны: откройте корректный DXF.";
            return;
        }
        if (!TryParseGeometryTolerance(DxfToleranceBox.Text, out var tolerance))
        {
            StatusText.Text = "Экранные контуры DXF недоступны: проверьте допуск стыковки.";
            return;
        }
        int clearance = DxfVirtualContourPreview.DefaultDisplayClearanceMm;
        if (copies is not null && !TryGetScreenClearance(out clearance))
        {
            RejectScreenClearance();
            return;
        }
        var sheet = _workspace.MaterialSheet;
        var allowQuarterTurn = DxfDisplayQuarterTurnBox.IsChecked == true;
        bool StillCurrent() => ReferenceEquals(document, _dxfPreview) &&
            !ReferenceEquals(document, _dxfContourScreenRejectedDocument) && sheet == _workspace.MaterialSheet &&
            TryParseGeometryTolerance(DxfToleranceBox.Text, out var activeTolerance) && activeTolerance == tolerance &&
            (copies is null || (allowQuarterTurn == (DxfDisplayQuarterTurnBox.IsChecked == true) &&
                TryGetScreenClearance(out var activeClearance) && activeClearance == clearance &&
                int.TryParse(DxfDisplayCopiesBox.Text, NumberStyles.None,
                CultureInfo.InvariantCulture, out var activeCopies) && activeCopies == copies));

        _dxfContourScreenBusy = true;
        try
        {
            StatusText.Text = "Проверяю экранные контуры DXF.";
            var result = await System.Threading.Tasks.Task.Run(() => copies is { } count
                ? DxfVirtualContourPreview.BuildCopies(document, sheet, count, tolerance, allowQuarterTurn, clearance)
                : DxfVirtualContourPreview.Build(document, sheet, tolerance));
            if (!StillCurrent())
                return;
            if (!result.IsReadyForDisplay)
            {
                StatusText.Text = "Экранные контуры DXF недоступны: " + string.Join("; ", result.Issues);
                return;
            }
            StatusText.Text = "Экранные контуры DXF построены. CAM и резка запрещены.";
            await ShowGuardedDxfScreenAsync(result, sheet, StillCurrent);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
        {
            if (StillCurrent())
                StatusText.Text = "Экранные контуры DXF недоступны: " + ex.Message;
        }
        finally { _dxfContourScreenBusy = false; }
    }

    private async System.Threading.Tasks.Task ShowGuardedDxfScreenAsync(
        DxfVirtualContourResult result, Sheet sheet, Func<bool> stillCurrent,
        Func<Sheet, System.Threading.Tasks.Task<DxfVirtualContourResult>>? compareSheet = null,
        Func<System.Threading.Tasks.Task<DxfScreenRecipe>>? createRecipe = null,
        bool offerLinkToProject = false, bool savedSheet = false)
    {
        var window = new DxfContourScreenWindow(result, sheet, compareSheet, createRecipe, stillCurrent,
            offerLinkToProject, _project.ScreenLayoutRecipe is not null, savedSheet);
        // A pending file operation may complete even when the owner is modal.
        var guard = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        guard.Tick += (_, _) =>
        {
            if (!stillCurrent())
                window.Close();
        };
        guard.Start();
        try
        {
            var linked = await window.ShowDialog<DxfScreenRecipe?>(this);
            if (linked is not null && stillCurrent())
            {
                _project = _project with { ScreenLayoutRecipe = linked };
                _screenRecipeDirty = true;
                StatusText.Text = "Раскладка связана с рабочим проектом. Сохраните проект, чтобы записать связь. " +
                    "Исходные DXF не встроены.";
            }
        }
        finally { guard.Stop(); }
    }

    private async void ShowDxfBatchScreenClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await ShowDxfBatchScreenAsync(configureQuantities: false);

    private async void ShowDxfBatchQuantitiesScreenClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await ShowDxfBatchScreenAsync(configureQuantities: true);

    private async System.Threading.Tasks.Task ShowDxfBatchScreenAsync(bool configureQuantities)
    {
        if (_dxfContourScreenBusy)
            return;
        if (!TryParseGeometryTolerance(DxfToleranceBox.Text, out var tolerance))
        {
            StatusText.Text = "Экранная раскладка DXF: проверьте допуск стыковки.";
            return;
        }
        if (!TryGetScreenClearance(out var clearance))
        {
            RejectScreenClearance();
            return;
        }
        var workspace = _workspace;
        var sheet = workspace.MaterialSheet;
        var allowQuarterTurn = DxfDisplayQuarterTurnBox.IsChecked == true;
        var project = _project;
        var activeDocument = _dxfPreview;
        bool StillCurrent() => workspace == _workspace && ReferenceEquals(project, _project) &&
            ReferenceEquals(activeDocument, _dxfPreview) &&
            allowQuarterTurn == (DxfDisplayQuarterTurnBox.IsChecked == true) &&
            TryGetScreenClearance(out var activeClearance) && activeClearance == clearance &&
            TryParseGeometryTolerance(DxfToleranceBox.Text, out var activeTolerance) && activeTolerance == tolerance;
        var sourceNumber = 0;
        _dxfContourScreenBusy = true;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Выбрать DXF для экранной раскладки",
                AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("DXF") { Patterns = ["*.dxf"] }]
            });
            if (files.Count == 0 || !StillCurrent()) return;
            if (files.Count is < 2 or > DxfVirtualContourPreview.MaxDisplaySources)
                throw new FormatException($"Выберите от 2 до {DxfVirtualContourPreview.MaxDisplaySources} файлов.");
            var inputs = new List<DxfDisplayInput>(files.Count);
            var sourceBytes = new List<ReadOnlyMemory<byte>>(files.Count);
            var buffer = new byte[81920];
            long totalBytes = 0;
            StatusText.Text = "Проверяю все выбранные DXF для экранной раскладки.";
            foreach (var file in files)
            {
                sourceNumber++;
                await using var stream = await file.OpenReadAsync();
                using var data = new MemoryStream();
                int count;
                while ((count = await stream.ReadAsync(buffer.AsMemory())) > 0)
                {
                    totalBytes += count;
                    if (data.Length + count > 8_000_000 || totalBytes > 24_000_000)
                        throw new FormatException("Лимит: 8 МБ на файл, 24 МБ на весь набор.");
                    data.Write(buffer, 0, count);
                }
                var bytes = data.ToArray();
                var document = await System.Threading.Tasks.Task.Run(() => DxfFileReader.Read(bytes).Document);
                if (!StillCurrent()) return;
                inputs.Add(new(file.Name, document));
                sourceBytes.Add(bytes);
            }
            sourceNumber = 0;
            if (allowQuarterTurn || configureQuantities)
            {
                var options = await ChooseDxfScreenSourcesAsync(inputs, allowQuarterTurn, configureQuantities);
                if (!StillCurrent()) return;
                if (options is null)
                {
                    StatusText.Text = "Экранная раскладка DXF отменена. Активный чертёж и проект не изменены.";
                    return;
                }
                for (var i = 0; i < inputs.Count; i++)
                    inputs[i] = inputs[i] with
                    {
                        KeepSourceOrientation = !options[i].MayTurn,
                        Quantity = options[i].Quantity
                    };
            }
            var result = await System.Threading.Tasks.Task.Run(() =>
                DxfVirtualContourPreview.BuildBatch(inputs, sheet, tolerance, allowQuarterTurn, clearance));
            if (!StillCurrent()) return;
            if (!result.IsReadyForDisplay)
            {
                StatusText.Text = "Экранная раскладка DXF отклонена. " + string.Join("; ", result.Issues) +
                    (allowQuarterTurn && inputs.Any(input => input.KeepSourceOrientation)
                        ? " Для некоторых файлов поворот на 90° не разрешён." : "");
                return;
            }
            StatusText.Text = "Экранная раскладка DXF построена. Активный чертёж и проект не изменены.";
            var comparedInputs = inputs.ToArray();
            var recipeSelections = comparedInputs.Select((item, index) => new DxfScreenRecipeSelection(
                item.Name, sourceBytes[index], item.Quantity, item.KeepSourceOrientation)).ToArray();
            await ShowGuardedDxfScreenAsync(result, sheet, StillCurrent, alternate =>
                System.Threading.Tasks.Task.Run(() =>
                {
                    if (alternate.WidthMm > workspace.Table.WidthMm || alternate.HeightMm > workspace.Table.HeightMm)
                        return new DxfVirtualContourResult([], 0, ["Лист выходит за границы текущего виртуального стола."]);
                    return DxfVirtualContourPreview.BuildBatch(comparedInputs, alternate, tolerance, allowQuarterTurn, clearance);
                }), () => System.Threading.Tasks.Task.Run(() => DxfScreenRecipeCodec.Capture(recipeSelections,
                    sheet, tolerance, clearance, allowQuarterTurn).Recipe), offerLinkToProject: true);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException
            or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            if (StillCurrent())
                StatusText.Text = "Экранная раскладка DXF отклонена. " +
                    (sourceNumber > 0 ? $"Файл №{sourceNumber}: " : "") + ex.Message;
        }
        finally { _dxfContourScreenBusy = false; }
    }

    private static async System.Threading.Tasks.Task<byte[]> ReadChosenScreenFileAsync(IStorageFile file,
        int limit, string limitMessage)
    {
        await using var stream = await file.OpenReadAsync();
        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        int count;
        while ((count = await stream.ReadAsync(chunk.AsMemory())) > 0)
        {
            if (buffer.Length + count > limit) throw new FormatException(limitMessage);
            buffer.Write(chunk, 0, count);
        }
        if (buffer.Length == 0) throw new FormatException("Выбран пустой файл.");
        return buffer.ToArray();
    }

    private async void ReplayDxfScreenRecipeClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await ReplayDxfScreenRecipeAsync(fromProject: false);

    private async void ReplayProjectDxfScreenRecipeClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await ReplayDxfScreenRecipeAsync(fromProject: true);

    private void RemoveProjectDxfScreenRecipeClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_dxfContourScreenBusy) return;
        if (_project.ScreenLayoutRecipe is null)
        {
            StatusText.Text = "С проектом не связана экранная раскладка.";
            return;
        }
        _project = _project with { ScreenLayoutRecipe = null };
        _screenRecipeDirty = true;
        StatusText.Text = "Раскладка отвязана от рабочего проекта. Сохраните проект, чтобы записать изменение. " +
            "Исходники и сохранённые копии не изменены.";
    }

    private async System.Threading.Tasks.Task ReplayDxfScreenRecipeAsync(bool fromProject)
    {
        if (_dxfContourScreenBusy) return;
        var workspace = _workspace;
        var project = _project;
        var activeDocument = _dxfPreview;
        bool StillCurrent() => workspace == _workspace && ReferenceEquals(project, _project) &&
            ReferenceEquals(activeDocument, _dxfPreview);
        _dxfContourScreenBusy = true;
        try
        {
            DxfScreenRecipe recipe;
            if (fromProject)
            {
                if (project.ScreenLayoutRecipe is not { } linked)
                {
                    StatusText.Text = "С проектом не связана экранная раскладка.";
                    return;
                }
                recipe = linked;
            }
            else
            {
                var chosen = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Открыть настройки экранной раскладки",
                    AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType("Настройки только для экрана (JSON)")
                        { Patterns = ["*.json"] }]
                });
                if (!StillCurrent()) return;
                if (chosen.Count == 0)
                {
                    StatusText.Text = "Открытие настроек раскладки отменено.";
                    return;
                }
                if (chosen.Count != 1) throw new FormatException("Выберите один файл настроек раскладки.");
                var json = await ReadChosenScreenFileAsync(chosen[0], DxfScreenRecipeCodec.MaxRecipeBytes,
                    "Файл настроек экранной раскладки не может быть больше 32 КБ.");
                recipe = await System.Threading.Tasks.Task.Run(() => DxfScreenRecipeCodec.Deserialize(json));
                if (!StillCurrent()) return;
            }
            if (recipe.WidthMm > workspace.Table.WidthMm || recipe.HeightMm > workspace.Table.HeightMm)
                throw new FormatException("Сохранённый лист выходит за границы текущего виртуального стола.");
            StatusText.Text = $"Выберите {recipe.Sources.Count} исходных DXF. " +
                "Порядок выбора не важен; программа сверит содержимое каждого файла.";
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Выбрать исходные DXF для повтора",
                AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("DXF") { Patterns = ["*.dxf"] }]
            });
            if (!StillCurrent()) return;
            if (files.Count == 0)
            {
                StatusText.Text = "Выбор исходных DXF отменён. Проект не изменён.";
                return;
            }
            if (files.Count != recipe.Sources.Count)
                throw new FormatException($"Для повтора нужны все {recipe.Sources.Count} исходных DXF.");
            var originals = new List<ReadOnlyMemory<byte>>(files.Count);
            long total = 0;
            const string limit = "Лимит: 8 МБ на файл, 24 МБ на весь набор.";
            foreach (var file in files)
            {
                var bytes = await ReadChosenScreenFileAsync(file, DxfScreenRecipeCodec.MaxSourceBytes, limit);
                total += bytes.Length;
                if (total > DxfScreenRecipeCodec.MaxBatchBytes)
                    throw new FormatException(limit);
                if (!StillCurrent()) return;
                originals.Add(bytes);
            }
            var (replay, compare) = await System.Threading.Tasks.Task.Run(() =>
                DxfScreenRecipeCodec.PrepareReplay(recipe, originals));
            if (!StillCurrent()) return;
            StatusText.Text = "Экранная раскладка повторена. Активный чертёж, лист и проект не изменены.";
            await ShowGuardedDxfScreenAsync(replay, new Sheet(recipe.WidthMm, recipe.HeightMm), StillCurrent,
                alternate => System.Threading.Tasks.Task.Run(() =>
                {
                    if (alternate.WidthMm > workspace.Table.WidthMm || alternate.HeightMm > workspace.Table.HeightMm)
                        return new DxfVirtualContourResult([], 0, ["Лист выходит за границы текущего виртуального стола."]);
                    return compare(alternate);
                }),
                createRecipe: () => System.Threading.Tasks.Task.FromResult(recipe),
                offerLinkToProject: !fromProject, savedSheet: true);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException
            or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            if (StillCurrent()) StatusText.Text = "Повтор экранной раскладки отклонён. " + ex.Message;
        }
        finally { _dxfContourScreenBusy = false; }
    }

    private sealed record DxfScreenSourceChoice(int Quantity, bool MayTurn);

    private async System.Threading.Tasks.Task<DxfScreenSourceChoice[]?> ChooseDxfScreenSourcesAsync(
        IReadOnlyList<DxfDisplayInput> inputs, bool allowQuarterTurn, bool configureQuantities)
    {
        var dialog = new Window
        {
            Title = configureQuantities ? "AI CutPro | Количество деталей DXF" : "AI CutPro | Ориентация файлов DXF",
            Width = 580,
            SizeToContent = SizeToContent.Height,
            MaxHeight = 560,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var body = new StackPanel { Margin = new Thickness(18), Spacing = 12 };
        body.Children.Add(new TextBlock
        {
            Text = (configureQuantities
                    ? $"Укажите количество копий для каждого файла. Всего не больше {DxfVirtualContourPreview.MaxDisplayCopies}. "
                    : "") +
                   (allowQuarterTurn ? "Отметьте файлы, которые можно поворачивать на 90°. Остальные сохранят исходную ориентацию. " : "") +
                   "Это влияет только на экранную раскладку.",
            TextWrapping = TextWrapping.Wrap
        });
        var options = new StackPanel { Spacing = 5 };
        var choices = new List<CheckBox>(inputs.Count);
        var quantities = new List<TextBox>(inputs.Count);
        for (var i = 0; i < inputs.Count; i++)
        {
            var name = new string(inputs[i].Name.Where(c => !char.IsControl(c) && !char.IsSurrogate(c) &&
                char.GetUnicodeCategory(c) != UnicodeCategory.Format).Take(120).ToArray()).Trim();
            if (name.Length == 0) name = "DXF";
            var label = $"№{i + 1}: {name}";
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), MinHeight = 32 };
            if (allowQuarterTurn)
            {
                var choice = new CheckBox { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap } };
                Avalonia.Automation.AutomationProperties.SetName(choice, label);
                Avalonia.Automation.AutomationProperties.SetAutomationId(choice, $"DxfOrientationSource{i + 1}");
                choices.Add(choice);
                row.Children.Add(choice);
            }
            else
                row.Children.Add(new TextBlock
                {
                    Text = label, TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                });
            if (configureQuantities)
            {
                var quantity = new TextBox { Text = "1", Width = 75, Margin = new Thickness(8, 0, 0, 0) };
                Avalonia.Automation.AutomationProperties.SetName(quantity, $"Количество копий, {label}");
                Avalonia.Automation.AutomationProperties.SetAutomationId(quantity, $"DxfQuantitySource{i + 1}");
                quantities.Add(quantity);
                Grid.SetColumn(quantity, 1);
                row.Children.Add(quantity);
            }
            options.Children.Add(row);
        }
        body.Children.Add(new ScrollViewer { MaxHeight = 340, Content = options });
        var actions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10 };
        var cancel = new Button { Content = "Отменить раскладку" };
        cancel.Click += (_, _) => dialog.Close(null);
        var warning = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        if (configureQuantities) body.Children.Add(warning);
        void Warn(string message)
        {
            warning.Text = message;
            warning.IsVisible = true;
        }
        var apply = new Button { Content = "Построить раскладку" };
        apply.Click += (_, _) =>
        {
            var max = DxfVirtualContourPreview.MaxDisplayCopies;
            var result = new DxfScreenSourceChoice[inputs.Count];
            var total = 0;
            for (var i = 0; i < inputs.Count; i++)
            {
                var quantity = 1;
                if (configureQuantities && (!int.TryParse(quantities[i].Text?.Trim(), NumberStyles.None,
                        CultureInfo.InvariantCulture, out quantity) || quantity < 1 || quantity > max))
                {
                    Warn($"Файл №{i + 1}: введите целое количество от 1 до {max}.");
                    quantities[i].Focus();
                    return;
                }
                total += quantity;
                result[i] = new(quantity, allowQuarterTurn && choices[i].IsChecked == true);
            }
            if (total > max)
            {
                Warn($"Всего не больше {max} копий. Сейчас: {total}.");
                return;
            }
            dialog.Close(result);
        };
        actions.Children.Add(cancel);
        actions.Children.Add(apply);
        body.Children.Add(actions);
        dialog.Content = body;
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            dialog.Close(null);
        };
        return await dialog.ShowDialog<DxfScreenSourceChoice[]?>(this);
    }

    private async void ImportDxfClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await PickDxfAsync(diagnosticPrefix: false);

    private async void DiagnoseDxfPrefixClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await PickDxfAsync(diagnosticPrefix: true);

    private async System.Threading.Tasks.Task PickDxfAsync(bool diagnosticPrefix)
    {
        try
        {
            var selected = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = diagnosticPrefix ? "Диагностика повреждённого DXF" : "Открыть DXF для просмотра",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("DXF") { Patterns = ["*.dxf"] }]
            });
            if (selected.Count == 0) return;
            _dxfDiagnostics = []; // A new attempt must not show stale findings.
            await using var stream = await selected[0].OpenReadAsync();
            using var data = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory())) > 0)
            {
                if (data.Length + read > 8_000_000)
                    throw new FormatException("DXF exceeds maximum supported size (8 MB).");
                data.Write(buffer, 0, read);
            }
            ImportDxfBytes(data.ToArray(), diagnosticPrefix);
        }
        catch (Exception ex) { ReportDxfImportFailure(ex); }
    }

    private ProjectOperationSnapshot CaptureProjectOperation() =>
        new(_project, _dxfPreview, _selectedProjectPart);

    private void RequireCurrentProjectOperation(ProjectOperationSnapshot snapshot)
    {
        if (!snapshot.IsCurrent(_project, _dxfPreview, _selectedProjectPart,
                _activeOperationsEditor is { IsVisible: true }))
            throw new FormatException(
                "Проект изменился во время файловой операции. Повторите действие.");
    }

    private async void ReplaceProjectDxfClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_project.DxfWorkspace is null)
                throw new FormatException("Сначала откройте проект со встроенным DXF.");
            if (_activeOperationsEditor is { IsVisible: true })
                throw new FormatException("Закройте редактор назначений перед заменой DXF.");

            var snapshot = CaptureProjectOperation();
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Выбрать новый исходный DXF проекта (миллиметры)",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("ASCII DXF") { Patterns = ["*.dxf"] }]
            });
            if (files.Count != 1) return;

            await using var stream = await files[0].OpenReadAsync();
            using var data = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory())) > 0)
            {
                if (data.Length + read > 4_000_000)
                    throw new FormatException("Новый DXF превышает лимит 4 МБ для проекта.");
                data.Write(buffer, 0, read);
            }
            var bytes = data.ToArray();
            if (bytes.Length == 0 || bytes.Any(b => b > 127))
                throw new FormatException(
                    "Для безопасной замены поддерживается только непустой ASCII DXF с явными миллиметрами.");
            RequireCurrentProjectOperation(snapshot);
            var source = System.Text.Encoding.ASCII.GetString(bytes);
            if (string.Equals(_project.DxfWorkspace.SourceAsciiDxf, source, StringComparison.Ordinal))
            {
                StatusText.Text = "DXF не изменился. Все назначения сохранены.";
                return;
            }

            // Preserve all assignments only if BOTH sidecar identities match
            // every ordered DXF shape exactly. Cosmetic/header-only source
            // changes must not force users to rebuild valid technology.
            CutProject? preserved = null;
            try
            {
                preserved = CutProjectDxfWorkspaceCodec
                    .ReplaceSourcePreservingExactGeometry(_project, source);
            }
            catch (FormatException)
            {
                // Any difference or malformed source falls through to the
                // existing explicit full-reset flow (which validates again).
            }
            if (preserved is not null)
            {
                CommitEmbeddedReplacement(preserved);
                StatusText.Text =
                    "Текст DXF обновлён: геометрия проверена по всем объектам, " +
                    "технологические назначения сохранены. Запишите проект в JSON.";
                return;
            }

            // Source geometry differs: validate first, then request the
            // operator's explicit consent to clear every assignment.

            var existing = CutProjectDxfWorkspaceCodec.Load(
                _project.DxfWorkspace, _project.Sheet);
            var candidate = CutProjectDxfWorkspaceCodec.ReplaceSource(
                _project, source, discardExistingAssignments: true);
            var replacement = CutProjectDxfWorkspaceCodec.Load(
                candidate.DxfWorkspace!, candidate.Sheet);
            var dialog = new Window
            {
                Title = "AI CutPro | Замена DXF и сброс назначений",
                Width = 490,
                Height = 220,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var panel = new StackPanel { Spacing = 12, Margin = new Thickness(18) };
            panel.Children.Add(new TextBlock
            {
                Text = $"Сейчас: {existing.Document.Shapes.Count} DXF-объектов. " +
                       $"После замены: {replacement.Document.Shapes.Count} DXF-объектов. " +
                       "Исходная геометрия DXF изменится. ВСЕ прежние технологические " +
                       "назначения LINE/U/цепочек и дуг будут удалены. " +
                       "Новый DXF уже проверен, но назначать операции придётся заново. " +
                       "Продолжить? Сначала сохраните резервную копию проекта, если она нужна.",
                TextWrapping = TextWrapping.Wrap
            });
            var actions = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 10
            };
            var cancel = new Button { Content = "Отменить замену" };
            cancel.Click += (_, _) => dialog.Close(false);
            var confirm = new Button { Content = "Заменить DXF и сбросить ВСЕ назначения" };
            confirm.Click += (_, _) => dialog.Close(true);
            actions.Children.Add(cancel);
            actions.Children.Add(confirm);
            panel.Children.Add(actions);
            dialog.Content = panel;

            if (!await dialog.ShowDialog<bool>(this))
            {
                StatusText.Text = "Замена отменена. Исходный DXF и назначения не изменены.";
                return;
            }
            RequireCurrentProjectOperation(snapshot);
            CommitEmbeddedReplacement(candidate);
            StatusText.Text = "DXF заменён, все прежние назначения сброшены. " +
                              "Сохраните проект в JSON. CAM и резка запрещены.";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException
                                   or UnauthorizedAccessException or NotSupportedException)
        {
            StatusText.Text = "Замена DXF отклонена без изменения проекта: " + ex.Message;
        }
    }

    private void CommitEmbeddedReplacement(CutProject candidate)
    {
        if (_dxfHistory is null || candidate.DxfWorkspace is null)
            throw new FormatException("Нет истории встроенного DXF.");
        var loaded = CutProjectDxfWorkspaceCodec.Load(candidate.DxfWorkspace, candidate.Sheet);
        // A source replacement clears drafting constraints but keeps the old
        // source and its annotations in the undo snapshot.
        _dxfHistory.Push(loaded.Document, [], [], candidate.DxfWorkspace);
        _project = candidate;
        _dxfPreview = _dxfHistory.Current;
        _selectedDxfLine = null;
        _dxfDiagnostics = [];
        ResetView();
        UpdatePartCard();
        UpdateHoleSummary();
        RenderSheet();
    }

    private void ImportDxfBytes(byte[] bytes, bool diagnosticPrefix)
    {
        try
        {
            if (_project.DxfWorkspace is not null ||
                _activeOperationsEditor is { IsVisible: true })
                throw new FormatException(
                    "Импорт не должен заменять DXF и назначения открытого проекта.");
            _dxfDiagnostics = [];
            if (_diagnosticCrossingHighlight is not null)
                RenderSheet();
            if (bytes.Length is <= 0 or > 8_000_000)
                throw new FormatException("DXF file must contain 1..8000000 bytes.");
            var loaded = diagnosticPrefix
                ? DxfFileReader.ReadConfirmedDiagnosticPrefix(bytes)
                : DxfFileReader.Read(bytes);
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text, out var toleranceMm))
            {
                StatusText.Text = "Укажите допуск DXF от 0,0001 до 1 мм. Импорт отклонён.";
                return;
            }
            var imported = loaded.Document;
            var conversionNote = "";
            var confirmedUnits = DxfUnitsBox.Text?.Trim();
            if (!string.IsNullOrEmpty(confirmedUnits))
            {
                if (!int.TryParse(confirmedUnits, NumberStyles.None, CultureInfo.InvariantCulture,
                                  out var unitCode))
                {
                    StatusText.Text = "Единицы DXF: используйте код 1, 2, 4, 5 или 6.";
                    return;
                }
                var conversion = DxfUnitConverter.ToMillimetres(imported, unitCode);
                imported = conversion.Document;
                conversionNote = $" Подтверждены исходные единицы {unitCode}; масштаб ×{conversion.MillimetresPerUnit:0.####} в мм.";
            }
            var partialAudit = imported.ReadAudit is { DiagnosticOnly: true } audit ? audit : null;
            var mixedTopology = partialAudit is not null
                ? new MixedContourAssembly([], [], false)
                : imported.InsUnits == 4
                ? MixedContourAssembler.Assemble(imported.Shapes, toleranceMm)
                : new MixedContourAssembly([], ["Единицы не подтверждены как миллиметры."], false);
            var gate = GeometryPreflight.Inspect(imported, _workspace.MaterialSheet);
            var fullDiagnosticIssues = new List<string>();
            fullDiagnosticIssues.AddRange(gate.BlockingIssues);
            fullDiagnosticIssues.AddRange(mixedTopology.Warnings);
            // Cross-layer open components are not caught by per-path or
            // closed-ring-only topology checks. This is diagnostics, not CAM.
            if (partialAudit is null && imported.InsUnits == 4 &&
                imported.Shapes.Count is > 0 and <= 100 &&
                imported.Shapes.Any(shape => shape is DxfLine or DxfArc or
                    DxfPolyline { Closed: false } or
                    DxfBulgedPolyline { Closed: false }))
            {
                var independent = DxfIndependentOpenPathReview.Inspect(
                    imported.Shapes, _workspace.MaterialSheet);
                if (!independent.IsValid)
                    fullDiagnosticIssues.AddRange(independent.Issues);
                // Standalone circles and closed polyline boundaries can also
                // be crossed by independently valid open drawing operations.
                fullDiagnosticIssues.AddRange(DxfOpenClosedContactReview.Inspect(
                    imported.Shapes, _workspace.MaterialSheet));
            }
            var contourMeasurements = mixedTopology.Complete
                ? mixedTopology.ClosedPaths.Select(path => PreviewContourMetrics.Measure(path, toleranceMm)).ToArray()
                : [];
            var contourNote = contourMeasurements.Length > 0 &&
                              contourMeasurements.All(m => m.IsValid)
                ? " Контуры LINE/ARC/bulge: " +
                  string.Join("; ", contourMeasurements.Take(3).Select((m, i) =>
                      $"№{i + 1}: {m.AreaMm2:0.###} мм², {m.PerimeterMm:0.###} мм, {m.Winding}")) +
                  (contourMeasurements.Length > 3 ? "; ..." : "") +
                  ". Только отдельные площади контуров, не чистая площадь детали."
                : "";
            if (mixedTopology.Complete && mixedTopology.ClosedPaths.Count > 0)
            {
                var bounds = mixedTopology.ClosedPaths
                    .Select(PreviewContourBounds.Measure).ToArray();
                if (bounds.All(b => b.IsValid))
                {
                    var left=bounds.Min(b=>b.MinX);
                    var bottom=bounds.Min(b=>b.MinY);
                    var right=bounds.Max(b=>b.MaxX);
                    var top=bounds.Max(b=>b.MaxY);
                    contourNote += $" Аналитический габарит контуров: " +
                        $"{right-left:0.###} × {top-bottom:0.###} мм " +
                        $"(X {left:0.###}…{right:0.###}; Y {bottom:0.###}…{top:0.###}).";
                }
                else contourNote += " Габариты не подтверждены: " +
                    string.Join("; ",bounds.Where(b=>!b.IsValid)
                        .SelectMany(b=>b.Issues).Take(2));
            }
            // Separate read-only analytic nesting inspection. Do not confuse it with
            // the stricter manufacturing preflight or a cutting permit.
            if (mixedTopology.Complete && mixedTopology.ClosedPaths.Count > 0)
            {
                var policy = PreviewGeometryTolerancePolicy.Create(toleranceMm, toleranceMm);
                var nested = policy.ValidateDrawing(mixedTopology.ClosedPaths);
                if (!nested.IsValid)
                    fullDiagnosticIssues.AddRange(nested.Issues);
                contourNote += nested.IsValid
                    ? $" Аналитическая вложенность: {nested.Rings.Count} контур(ов), " +
                      $"площадь с учётом внутренних контуров {nested.NetAreaMm2:0.###} мм². " +
                      "Не является допуском CAD/CAM."
                    : " Аналитическая вложенность не подтверждена: " +
                      string.Join("; ", nested.Issues.Take(2));
            }
            _dxfHistory = new DxfPreviewHistory(imported);
            _dxfPreview = _dxfHistory.Current;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text = diagnosticPrefix
                ? "Повреждённый DXF: диагностика, не редактируется"
                : partialAudit is { MetadataReviewRequired: true, HasGeometryOmissions: false }
                    ? "Метаданные DXF: диагностика, не редактируется"
                    : "DXF: только просмотр контуров, не для резки";
            var encodingNote = $"DXF: {loaded.EncodingName}; версия: {loaded.AcadVersion ?? "не указана"}. Допуск {toleranceMm:0.####} мм." + conversionNote + " ";
            var issues = gate.BlockingIssues.Take(2).ToArray();
            StatusText.Text = encodingNote + (gate.Status == GeometryPreflightStatus.Rejected
                ? $"DXF: проверка геометрии НЕ пройдена. {string.Join("; ", issues)}. Резка запрещена."
                : $"DXF: {gate.Profiles.Count} деталь(ей), чистая площадь {gate.NetAreaMm2 / 1_000_000:F3} м². " +
                  $"Геометрия прошла предварительную проверку; ещё требуется CAM и проверка станка. Резка запрещена.");
            if (partialAudit is not null)
                StatusText.Text += " " + partialAudit.DescribeRu();
            StatusText.Text += contourNote;
            // Preview remains visible even for rejected geometry. Surface a
            // stable, offline diagnostic with a repair explanation; do not
            // mistake a readable DXF for an approved manufacturing profile.
            var geometryIssues = fullDiagnosticIssues
                .Distinct(StringComparer.Ordinal).ToArray();
            var blocking = gate.BlockingIssues.ToHashSet(StringComparer.Ordinal);
            var findings = geometryIssues.Select(issue => DxfDiagnosticCatalog.CreateDocumentFinding(
                imported, issue, blocking.Contains(issue) ? DxfDiagnosticSeverity.Error : DxfDiagnosticSeverity.Warning)).ToList();
            if (loaded.Document.InsUnits == 4 && DxfLineCrossingDiagnostic.Find(imported) is { } crossing)
                findings.Insert(0, new DxfDiagnosticFinding(
                    DxfDiagnosticCatalog.ByCode("GEO-3003"),
                    "Single proper interior crossing between source LINE entities; no repair applied.",
                    DxfDiagnosticSeverity.Error, crossing.Layer, LineCrossing: crossing));
            if (partialAudit is { HasGeometryOmissions: true })
                findings.Insert(0, new DxfDiagnosticFinding(
                    DxfDiagnosticCatalog.ByCode("DXF-1005"), partialAudit.DescribeRu(),
                    DxfDiagnosticSeverity.Error, SourcePairStop: partialAudit.PairStop));
            foreach (var pair in PreviewDuplicateLineRepair.FindExactDuplicates(imported))
                findings.Add(new DxfDiagnosticFinding(
                    DxfDiagnosticCatalog.ByCode("GEO-3002"),
                    "Найдены две LINE на одном слое с точно совпадающими концами. Наличие дубля не подтверждает возможность ремонта.",
                    DxfDiagnosticSeverity.Warning, pair.KeptLine.Layer, pair));
            findings.Add(new DxfDiagnosticFinding(
                DxfDiagnosticCatalog.ByCode("DXF-2001"),
                encodingNote.Trim() + $" Объектов в предпросмотре: {imported.Shapes.Count}.",
                DxfDiagnosticSeverity.Information));
            _dxfDiagnostics = findings;
            if (geometryIssues.Length > 0)
            {
                StatusText.Text += " Диагностика: " +
                    string.Join(" | ", geometryIssues.Take(3)
                        .Select(issue => DxfDiagnosticCatalog.ExplainGeometryRu(issue, imported)));
                if (geometryIssues.Length > 3)
                    StatusText.Text += $" (ещё {geometryIssues.Length - 3} замечаний; см. панель диагностики).";
            }
            RenderSheet();
        }
        catch (Exception ex)
        {
            ReportDxfImportFailure(ex);
            if (diagnosticPrefix)
                StatusText.Text = "Подтверждённый фрагмент не получен. " + StatusText.Text;
        }
    }

    private void ReportDxfImportFailure(Exception ex)
    {
        _dxfContourScreenRejectedDocument = _dxfPreview;
        _dxfDiagnostics =
        [
            new DxfDiagnosticFinding(DxfDiagnosticCatalog.Classify(ex), ex.Message,
                DxfDiagnosticSeverity.Error)
        ];
        if (_diagnosticCrossingHighlight is not null)
            RenderSheet(); // The attempted import invalidated the previous report even if the drawing remains visible.
        StatusText.Text = "Не удалось прочитать DXF. " + DxfDiagnosticCatalog.ExplainRu(ex) +
                          " Откройте «Диагностика DXF (все замечания)» для подробностей.";
    }

    // Only call after an edit has completed its existing topology and DXF
    // round-trip checks. Commit both the preview and its undo snapshot together.
    private async System.Threading.Tasks.Task<bool> CommitDxfPreview(DxfImportResult verified)
    {
        if (_activeOperationsEditor is { IsVisible: true })
            throw new FormatException("Закройте редактор назначений перед изменением DXF.");
        if (_dxfPreview?.ReadAudit is { DiagnosticOnly: true } readAudit)
            throw new FormatException(readAudit.DiagnosticBlockRu);
        if (_dxfHistory is null)
            throw new InvalidOperationException("No active DXF editing session.");
        var rules=_dxfHistory.CurrentAxisRules;
        if(rules.Count>0)
        {
            if(_dxfPreview is null)
                throw new FormatException("No source drawing for pinned constraints.");
            if(!TryParseGeometryTolerance(DxfToleranceBox.Text,out var toleranceMm))
                throw new FormatException("Invalid geometric tolerance.");
            var before=PreviewDxfExporter.ValidateDocument(_dxfPreview,toleranceMm);
            var after=PreviewDxfExporter.ValidateDocument(verified,toleranceMm);
            PreviewPersistentAxisConstraints.RequireCompatibleEdit(
                before,after,rules,toleranceMm);
        }
        var lengths=_dxfHistory.CurrentLengthRules;
        if(lengths.Count>0)
        {
            if(_dxfPreview is null)
                throw new FormatException("No source drawing for pinned lengths.");
            if(!TryParseGeometryTolerance(DxfToleranceBox.Text,out var toleranceMm))
                throw new FormatException("Invalid geometric tolerance.");
            var before=PreviewDxfExporter.ValidateDocument(_dxfPreview,toleranceMm);
            var after=PreviewDxfExporter.ValidateDocument(verified,toleranceMm);
            PreviewPersistentLengthConstraints.RequireCompatibleEdit(
                before,after,lengths,toleranceMm);
        }
        if (_project.DxfWorkspace is not null)
        {
            var snapshot = CaptureProjectOperation();
            var source = CutProjectDxfWorkspaceCodec.SerializeEditedDocument(verified);
            var candidate = CutProjectDxfWorkspaceCodec.ReplaceSource(
                _project, source, discardExistingAssignments: true);
            if (ReferenceEquals(candidate, _project))
                return true;
            var loaded = CutProjectDxfWorkspaceCodec.Load(candidate.DxfWorkspace!, candidate.Sheet);
            var dialog = new Window
            {
                Title = "AI CutPro | Изменение DXF",
                Width = 540, Height = 230, CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var panel = new StackPanel { Spacing = 12, Margin = new Thickness(18) };
            panel.Children.Add(new TextBlock
            {
                Text = "Геометрия изменится. Все прежние технологические назначения будут сброшены. Undo восстановит прежнюю геометрию и назначения. Продолжить?",
                TextWrapping = TextWrapping.Wrap
            });
            var cancel = new Button { Content = "Отмена" };
            cancel.Click += (_, _) => dialog.Close(false);
            var confirm = new Button { Content = "Применить и сбросить назначения" };
            confirm.Click += (_, _) => dialog.Close(true);
            panel.Children.Add(cancel);
            panel.Children.Add(confirm);
            dialog.Content = panel;
            if (!await dialog.ShowDialog<bool>(this))
            {
                StatusText.Text = "Правка отменена. Проект и назначения не изменены.";
                return false;
            }
            RequireCurrentProjectOperation(snapshot);
            _dxfHistory.Push(loaded.Document, rules, lengths, candidate.DxfWorkspace);
            _project = candidate;
            _selectedDxfLine = null;
            _dxfDiagnostics = [];
        }
        else
        {
            _dxfHistory.Push(verified,rules,lengths);
            _dxfDiagnostics = _dxfDiagnostics.Where(f => f.CirclePlacement is null).ToArray();
        }
        _dxfPreview = _dxfHistory.Current;
        return true;
    }

    private void TranslateWholeDxfClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e) =>
        ApplyRigidDxfEdit("перенос");

    private void RotateWholeDxfClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e) =>
        ApplyRigidDxfEdit("поворот");

    private void MirrorWholeDxfClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e) =>
        ApplyRigidDxfEdit("зеркало");

    private void MirrorHorizontalDxfClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e) =>
        ApplyRigidDxfEdit("горизонтальное зеркало");

    private void ScaleWholeDxfClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e) =>
        ApplyRigidDxfEdit("масштабирование");

    private async void ApplyRigidDxfEdit(string operation)
    {
        try
        {
            if (_dxfPreview is null)
                throw new FormatException("Сначала откройте DXF или создайте 2D-эскиз.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text, out var toleranceMm))
                throw new FormatException("Неверный геометрический допуск.");
            static bool ParseValue(string? value, out double result) =>
                (double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out result) ||
                 double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result)) &&
                double.IsFinite(result) && Math.Abs(result) <= 1_000_000;

            var before = PreviewDxfExporter.ValidateDocument(_dxfPreview,toleranceMm);
            PreviewVertexEditResult edited;
            switch (operation)
            {
                case "перенос":
                    if (!ParseValue(ExportMoveXBox.Text,out var dx) ||
                        !ParseValue(ExportMoveYBox.Text,out var dy))
                        throw new FormatException("Неверные значения переноса X/Y.");
                    edited = PreviewRigidTransformEditor.Translate(before,dx,dy,toleranceMm);
                    break;
                case "поворот":
                    if (!ParseValue(ExportRotationBox.Text,out var angle) ||
                        Math.Abs(angle)>360_000)
                        throw new FormatException("Неверный угол поворота.");
                    if (!ParseValue(RotationPivotXBox.Text,out var pivotX) ||
                        !ParseValue(RotationPivotYBox.Text,out var pivotY))
                        throw new FormatException("Неверные координаты центра поворота X/Y.");
                    edited = PreviewRigidTransformEditor.Rotate(
                        before,new PreviewPoint(pivotX,pivotY),angle,toleranceMm);
                    break;
                case "зеркало":
                    if (!ParseValue(MirrorAxisXBox.Text,out var axisX))
                        throw new FormatException("Неверная вертикальная ось зеркала.");
                    edited = PreviewRigidTransformEditor.MirrorVertical(
                        before,axisX,toleranceMm);
                    break;
                case "горизонтальное зеркало":
                    if (!ParseValue(MirrorAxisYBox.Text,out var axisY))
                        throw new FormatException("Неверная горизонтальная ось зеркала.");
                    edited = PreviewRigidTransformEditor.MirrorHorizontal(
                        before,axisY,toleranceMm);
                    break;
                case "масштабирование":
                    if (!ParseValue(ScaleFactorBox.Text,out var factor) ||
                        factor < 0.01 || factor > 100 ||
                        !ParseValue(ScalePivotXBox.Text,out var scalePivotX) ||
                        !ParseValue(ScalePivotYBox.Text,out var scalePivotY))
                        throw new FormatException("Неверный масштаб или центр X/Y.");
                    edited = PreviewRigidTransformEditor.ScaleUniform(
                        before,new PreviewPoint(scalePivotX,scalePivotY),
                        factor,toleranceMm);
                    break;
                default:
                    throw new FormatException("Неизвестное геометрическое преобразование.");
            }
            var serialized=PreviewDxfExporter.Export(edited.Rings,toleranceMm);
            var imported=DxfReader.Parse(serialized);
            if (imported.Warnings.Count>0)
                throw new FormatException("Повторно импортированный DXF содержит предупреждения.");
            var reopened=PreviewDxfRoundTripVerifier.Verify(
                edited.Rings,serialized,toleranceMm);
            var topology=ValidatePreviewDrawing(reopened,toleranceMm);
            if (!topology.IsValid || reopened.Count!=edited.Rings.Count ||
                Math.Abs(topology.NetAreaMm2-edited.NetAreaMm2)>
                    Math.Max(1e-6,edited.NetAreaMm2*1e-9))
                throw new FormatException("Преобразование не прошло повторную проверку DXF.");
            if (!await CommitDxfPreview(imported)) return;
            // Export uses these same controls for optional output-only transforms.
            // Clear parameters already applied to the active drawing so saving
            // cannot accidentally repeat the move or rotation.
            if (operation == "перенос")
                ExportMoveXBox.Text = ExportMoveYBox.Text = "0";
            else if (operation == "поворот")
                ExportRotationBox.Text = "0";
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text="DXF: "+operation+" всех контуров, только предпросмотр";
            StatusText.Text=$"Преобразование «{operation}» применено. " +
                $"Контуров: {reopened.Count}; площадь {topology.NetAreaMm2:0.###} мм². " +
                "Доступны Undo/Redo и сохранение DXF. CAM и резка запрещены.";
            RenderSheet();
        }
        catch(Exception ex) when(ex is FormatException or ArgumentException)
        {
            StatusText.Text="Преобразование DXF отклонено: "+ex.Message;
        }
    }

    private void UndoDxfClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_dxfHistory is null || !_dxfHistory.CanUndo)
        {
            StatusText.Text = "Нет изменений DXF для отмены.";
            return;
        }
        if (_activeOperationsEditor is { IsVisible: true })
        {
            StatusText.Text = "Закройте редактор назначений перед изменением истории DXF.";
            return;
        }
        _dxfPreview = _dxfHistory.Undo();
        if (_project.DxfWorkspace is not null)
            _project = _project with { DxfWorkspace = _dxfHistory.CurrentWorkspace };
        _selectedDxfLine = null;
        _dxfDiagnostics = [];
        ResetView();
        UpdatePartCard();
        UpdateHoleSummary();
        PanelTitle.Text = "DXF: отмена изменения, только предпросмотр";
        StatusText.Text = $"Изменение отменено. Доступно отмен: {_dxfHistory.UndoCount}, повторов: {_dxfHistory.RedoCount}. CAM и резка запрещены.";
        RenderSheet();
    }

    private void RedoDxfClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_dxfHistory is null || !_dxfHistory.CanRedo)
        {
            StatusText.Text = "Нет изменений DXF для повтора.";
            return;
        }
        if (_activeOperationsEditor is { IsVisible: true })
        {
            StatusText.Text = "Закройте редактор назначений перед изменением истории DXF.";
            return;
        }
        _dxfPreview = _dxfHistory.Redo();
        if (_project.DxfWorkspace is not null)
            _project = _project with { DxfWorkspace = _dxfHistory.CurrentWorkspace };
        _selectedDxfLine = null;
        _dxfDiagnostics = [];
        ResetView();
        UpdatePartCard();
        UpdateHoleSummary();
        PanelTitle.Text = "DXF: повтор изменения, только предпросмотр";
        StatusText.Text = $"Изменение повторено. Доступно отмен: {_dxfHistory.UndoCount}, повторов: {_dxfHistory.RedoCount}. CAM и резка запрещены.";
        RenderSheet();
    }

    private async void EditDxfVertexClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_dxfPreview is null)
                throw new FormatException("Сначала откройте DXF или создайте 2D-эскиз.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text, out var toleranceMm))
                throw new FormatException("Некорректный допуск DXF.");
            if (!int.TryParse(EditRingIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var ringNumber) ||
                !int.TryParse(EditVertexIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var vertexNumber) ||
                ringNumber < 1 || vertexNumber < 1)
                throw new FormatException("Номер контура и вершины должен быть положительным.");
            static bool Number(string? raw,out double value) =>
                (double.TryParse(raw,NumberStyles.Float,CultureInfo.CurrentCulture,out value) ||
                 double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out value)) &&
                double.IsFinite(value);
            if (!Number(EditVertexXBox.Text,out var x) ||
                !Number(EditVertexYBox.Text,out var y))
                throw new FormatException("Неверные координаты вершины.");
            var verified=PreviewDxfExporter.ValidateDocument(_dxfPreview,toleranceMm);
            var rules=_dxfHistory?.CurrentAxisRules ?? Array.Empty<PreviewAxisRule>();
            var lengths=_dxfHistory?.CurrentLengthRules ??
                Array.Empty<PreviewLengthRule>();
            var selectedVertex=vertexNumber-1;
            var selectedRing=ringNumber-1;
            if(selectedRing<0||selectedRing>=verified.Count ||
               selectedVertex<0||selectedVertex>=verified[selectedRing].Segments.Count)
                throw new FormatException("Номер контура или вершины вне диапазона.");
            var n=verified[selectedRing].Segments.Count;
            var touchingLength=lengths.Any(rule=>rule.RingIndex==selectedRing &&
                (rule.SegmentIndex==selectedVertex ||
                 rule.SegmentIndex==(selectedVertex+n-1)%n));
            var edited=touchingLength
                ? PreviewPersistentLengthConstraints.MoveVertexOnPinnedLength(
                    verified,selectedRing,selectedVertex,new PreviewPoint(x,y),
                    lengths,rules,toleranceMm)
                : PreviewPersistentAxisConstraints.MoveVertexConstrained(
                    verified,selectedRing,selectedVertex,new PreviewPoint(x,y),
                    rules,toleranceMm);
            // Reimport the proposed drawing before replacing current preview.
            var serialized=PreviewDxfExporter.Export(edited.Rings,toleranceMm);
            var imported=DxfReader.Parse(serialized);
            var reopened=PreviewDxfRoundTripVerifier.Verify(edited.Rings,serialized,toleranceMm);
            var checkedTopology=ValidatePreviewDrawing(reopened,toleranceMm);
            if (!checkedTopology.IsValid || reopened.Count != edited.Rings.Count ||
                Math.Abs(checkedTopology.NetAreaMm2-edited.NetAreaMm2)>
                    Math.Max(1e-6,edited.NetAreaMm2*1e-9))
                throw new FormatException("Изменённый DXF не прошёл повторную проверку.");
            if (!await CommitDxfPreview(imported)) return;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text="DXF: проверенное изменение вершины, только предпросмотр";
            var actualVertex=((PreviewLine)edited.Rings[ringNumber-1].Segments[vertexNumber-1]).Start;
            StatusText.Text=$"Контур №{ringNumber}, вершина №{vertexNumber}: " +
                $"X {actualVertex.X:0.###}, Y {actualVertex.Y:0.###} мм; " +
                $"чистая площадь {checkedTopology.NetAreaMm2:0.###} мм². " +
                "Изменение готово к отдельному сохранению DXF, CAM и резка запрещены.";
            RenderSheet();
        }
        catch(Exception ex) when (ex is FormatException or ArgumentException)
        {
            StatusText.Text="Редактирование вершины отклонено: "+ex.Message;
        }
    }

    private async void PropagateConstrainedVerticesClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if(_dxfPreview is null||_dxfHistory is null)
                throw new FormatException("Сначала откройте DXF.");
            if(!TryParseGeometryTolerance(DxfToleranceBox.Text,out var toleranceMm))
                throw new FormatException("Неверный допуск DXF.");
            if(!int.TryParse(EditRingIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var ringNumber)||
               !int.TryParse(EditVertexIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var vertexNumber)||
               ringNumber<1||vertexNumber<1)
                throw new FormatException("Номера контура и вершины должны быть положительными.");
            static bool Number(string? raw,out double value)=>
                (double.TryParse(raw,NumberStyles.Float,CultureInfo.CurrentCulture,out value)||
                 double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out value))&&
                double.IsFinite(value);
            if(!Number(EditVertexXBox.Text,out var x)||
               !Number(EditVertexYBox.Text,out var y))
                throw new FormatException("Некорректные координаты вершины.");
            var original=PreviewDxfExporter.ValidateDocument(_dxfPreview,toleranceMm);
            var rules=_dxfHistory.CurrentAxisRules;
            var updated=PreviewAxisPropagationEditor.MoveConnectedVertices(
                original,ringNumber-1,vertexNumber-1,new PreviewPoint(x,y),
                rules,toleranceMm);
            var serialized=PreviewDxfExporter.Export(updated.Rings,toleranceMm);
            var candidate=DxfReader.Parse(serialized);
            if(candidate.Warnings.Count>0)
                throw new FormatException("DXF содержит предупреждения после правки.");
            var reopened=PreviewDxfRoundTripVerifier.Verify(
                updated.Rings,serialized,toleranceMm);
            PreviewPersistentAxisConstraints.RequireCompatibleEdit(
                original,reopened,rules,toleranceMm);
            var topology=ValidatePreviewDrawing(reopened,toleranceMm);
            if(!topology.IsValid||reopened.Count!=updated.Rings.Count||
               Math.Abs(topology.NetAreaMm2-updated.NetAreaMm2)>
                   Math.Max(1e-6,Math.Abs(updated.NetAreaMm2)*1e-9))
                throw new FormatException("Пересчёт не прошёл проверку DXF.");
            if (!await CommitDxfPreview(candidate)) return;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text="DXF: пересчёт связанных вершин по ограничениям";
            StatusText.Text=$"Контур №{ringNumber}, вершина №{vertexNumber}: "+
                $"X {x:0.###}, Y {y:0.###} мм; "+
                $"площадь {topology.NetAreaMm2:0.###} мм². "+
                "Связанные координаты обновлены; Undo/Redo доступны. Резка запрещена.";
            RenderSheet();
        }
        catch(Exception ex) when(ex is FormatException or ArgumentException)
        {
            StatusText.Text="Пересчёт связанных вершин отклонён: "+ex.Message;
        }
    }

    private async void ChamferDxfVertexClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_dxfPreview is null)
                throw new FormatException("Сначала откройте DXF или создайте эскиз.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text,out var toleranceMm))
                throw new FormatException("Неверный допуск DXF.");
            if (!int.TryParse(EditRingIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var ringNumber) ||
                !int.TryParse(EditVertexIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var vertexNumber) ||
                ringNumber<1 || vertexNumber<1)
                throw new FormatException("Номера контура и вершины должны быть положительными.");
            if (!(double.TryParse(ChamferSetbackBox.Text,NumberStyles.Float,
                    CultureInfo.CurrentCulture,out var setback) ||
                  double.TryParse(ChamferSetbackBox.Text,NumberStyles.Float,
                    CultureInfo.InvariantCulture,out setback)) ||
                !double.IsFinite(setback))
                throw new FormatException("Неверный отступ фаски.");
            var before=PreviewDxfExporter.ValidateDocument(_dxfPreview,toleranceMm);
            var edited=PreviewChamferEditor.ChamferVertex(
                before,ringNumber-1,vertexNumber-1,setback,toleranceMm);
            var serialized=PreviewDxfExporter.Export(edited.Rings,toleranceMm);
            var imported=DxfReader.Parse(serialized);
            if (imported.Warnings.Count>0)
                throw new FormatException("DXF после фаски содержит предупреждения.");
            var reopened=PreviewDxfRoundTripVerifier.Verify(
                edited.Rings,serialized,toleranceMm);
            var topology=ValidatePreviewDrawing(reopened,toleranceMm);
            if (!topology.IsValid || reopened.Count!=edited.Rings.Count ||
                Math.Abs(topology.NetAreaMm2-edited.NetAreaMm2)>
                    Math.Max(1e-6,Math.Abs(edited.NetAreaMm2)*1e-9))
                throw new FormatException("Фаска не прошла независимый повторный импорт DXF.");
            if (!await CommitDxfPreview(imported)) return;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text="DXF: фаска выбранного угла, только предпросмотр";
            StatusText.Text=$"Фаска: контур №{ringNumber}, вершина №{vertexNumber}, "+
                $"отступ {setback:0.###} мм; площадь {topology.NetAreaMm2:0.###} мм². "+
                "Undo/Redo доступны, CAM и резка запрещены.";
            RenderSheet();
        }
        catch(Exception ex) when(ex is FormatException or ArgumentException)
        {
            StatusText.Text="Создание фаски отклонено: "+ex.Message;
        }
    }

    private async void FilletDxfVertexClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_dxfPreview is null)
                throw new FormatException("Сначала откройте DXF или создайте эскиз.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text,out var toleranceMm))
                throw new FormatException("Неверный допуск DXF.");
            if (!int.TryParse(EditRingIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var ringNumber) ||
                !int.TryParse(EditVertexIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var vertexNumber) ||
                ringNumber<1 || vertexNumber<1)
                throw new FormatException("Номера контура и вершины должны быть положительными.");
            if (!(double.TryParse(FilletRadiusBox.Text,NumberStyles.Float,
                    CultureInfo.CurrentCulture,out var radius) ||
                  double.TryParse(FilletRadiusBox.Text,NumberStyles.Float,
                    CultureInfo.InvariantCulture,out radius)) ||
                !double.IsFinite(radius))
                throw new FormatException("Неверный радиус скругления.");
            var before=PreviewDxfExporter.ValidateDocument(_dxfPreview,toleranceMm);
            var edited=PreviewCornerFilletEditor.FilletVertex(
                before,ringNumber-1,vertexNumber-1,radius,toleranceMm);
            var serialized=PreviewDxfExporter.Export(edited.Rings,toleranceMm);
            var imported=DxfReader.Parse(serialized);
            if (imported.Warnings.Count>0)
                throw new FormatException("DXF после скругления содержит предупреждения.");
            var reopened=PreviewDxfRoundTripVerifier.Verify(
                edited.Rings,serialized,toleranceMm);
            var topology=ValidatePreviewDrawing(reopened,toleranceMm);
            if (!topology.IsValid || reopened.Count!=edited.Rings.Count ||
                Math.Abs(topology.NetAreaMm2-edited.NetAreaMm2)>
                    Math.Max(1e-6,Math.Abs(edited.NetAreaMm2)*1e-9))
                throw new FormatException("Скругление не прошло повторную проверку DXF.");
            if (!await CommitDxfPreview(imported)) return;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text="DXF: точное скругление ARC, только предпросмотр";
            StatusText.Text=$"Скругление: контур №{ringNumber}, вершина №{vertexNumber}, "+
                $"R {radius:0.###} мм; площадь {topology.NetAreaMm2:0.###} мм². "+
                "Undo/Redo доступны, CAM и резка запрещены.";
            RenderSheet();
        }
        catch(Exception ex) when(ex is FormatException or ArgumentException)
        {
            StatusText.Text="Скругление угла отклонено: "+ex.Message;
        }
    }

    private void FilletLineArcClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e) =>
        ApplyLineArcFillet(reverse:false);

    private void FilletArcLineClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e) =>
        ApplyLineArcFillet(reverse:true);

    private async void ApplyLineArcFillet(bool reverse)
    {
        try
        {
            if (_dxfPreview is null)
                throw new FormatException("Сначала откройте DXF или создайте эскиз.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text,out var toleranceMm))
                throw new FormatException("Неверный допуск DXF.");
            if (!int.TryParse(EditRingIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var ringNumber) ||
                !int.TryParse(EditVertexIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var segmentNumber) ||
                ringNumber<1 || segmentNumber<1)
                throw new FormatException("Номера контура и ARC-сегмента должны быть положительными.");
            if (!(double.TryParse(LineArcFilletRadiusBox.Text,NumberStyles.Float,
                    CultureInfo.CurrentCulture,out var radius) ||
                  double.TryParse(LineArcFilletRadiusBox.Text,NumberStyles.Float,
                    CultureInfo.InvariantCulture,out radius)) ||
                !double.IsFinite(radius))
                throw new FormatException("Неверный радиус LINE/ARC сопряжения.");
            var before=PreviewDxfExporter.ValidateDocument(_dxfPreview,toleranceMm);
            var edited=reverse
                ? PreviewLineArcFilletEditor.FilletOutgoingLine(
                    before,ringNumber-1,segmentNumber-1,radius,toleranceMm)
                : PreviewLineArcFilletEditor.FilletIncomingLine(
                    before,ringNumber-1,segmentNumber-1,radius,toleranceMm);
            var serialized=PreviewDxfExporter.Export(edited.Rings,toleranceMm);
            var imported=DxfReader.Parse(serialized);
            if (imported.Warnings.Count>0)
                throw new FormatException("DXF содержит неподдерживаемые данные.");
            var reopened=PreviewDxfRoundTripVerifier.Verify(
                edited.Rings,serialized,toleranceMm);
            var topology=ValidatePreviewDrawing(reopened,toleranceMm);
            if(!topology.IsValid||reopened.Count!=edited.Rings.Count)
                throw new FormatException("LINE/ARC сопряжение не прошло проверку.");
            if (!await CommitDxfPreview(imported)) return;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text=reverse
                ? "DXF: точное касательное ARC/LINE сопряжение"
                : "DXF: точное касательное LINE/ARC сопряжение";
            StatusText.Text=$"{(reverse?"ARC/LINE":"LINE/ARC")}: контур №{ringNumber}, сегмент №{segmentNumber}, "+
                $"R {radius:0.###} мм; площадь {topology.NetAreaMm2:0.###} мм². "+
                "Undo/Redo доступны. CAM и резка запрещены.";
            RenderSheet();
        }
        catch(Exception ex) when(ex is FormatException or ArgumentException)
        {
            StatusText.Text="LINE/ARC сопряжение отклонено: "+ex.Message;
        }
    }

    private async void FilletArcArcClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_dxfPreview is null)
                throw new FormatException("Сначала откройте DXF или создайте эскиз.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text,out var toleranceMm))
                throw new FormatException("Неверный геометрический допуск.");
            if (!int.TryParse(EditRingIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var ringNumber) ||
                !int.TryParse(EditVertexIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var segmentNumber) ||
                ringNumber<1 || segmentNumber<1)
                throw new FormatException("Номера контура и второй ARC должны быть положительными.");
            if (!(double.TryParse(ArcArcFilletRadiusBox.Text,NumberStyles.Float,
                    CultureInfo.CurrentCulture,out var radius) ||
                  double.TryParse(ArcArcFilletRadiusBox.Text,NumberStyles.Float,
                    CultureInfo.InvariantCulture,out radius)) ||
                !double.IsFinite(radius))
                throw new FormatException("Неверный радиус ARC/ARC сопряжения.");
            var before=PreviewDxfExporter.ValidateDocument(_dxfPreview,toleranceMm);
            var edited=PreviewArcArcFilletEditor.Fillet(
                before,ringNumber-1,segmentNumber-1,radius,toleranceMm);
            var serialized=PreviewDxfExporter.Export(edited.Rings,toleranceMm);
            var imported=DxfReader.Parse(serialized);
            if(imported.Warnings.Count>0)
                throw new FormatException("ARC/ARC DXF содержит предупреждения.");
            var reopened=PreviewDxfRoundTripVerifier.Verify(
                edited.Rings,serialized,toleranceMm);
            var topology=ValidatePreviewDrawing(reopened,toleranceMm);
            if(!topology.IsValid||reopened.Count!=edited.Rings.Count ||
               Math.Abs(topology.NetAreaMm2-edited.NetAreaMm2)>
                   Math.Max(1e-6,Math.Abs(edited.NetAreaMm2)*1e-9))
                throw new FormatException("ARC/ARC не прошло повторную проверку DXF.");
            if (!await CommitDxfPreview(imported)) return;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text="DXF: точное касательное ARC/ARC сопряжение";
            StatusText.Text=$"ARC/ARC: контур №{ringNumber}, сегмент №{segmentNumber}, "+
                $"R {radius:0.###} мм; площадь {topology.NetAreaMm2:0.###} мм². "+
                "Undo/Redo доступны. CAM и резка запрещены.";
            RenderSheet();
        }
        catch(Exception ex) when(ex is FormatException or ArgumentException)
        {
            StatusText.Text="ARC/ARC сопряжение отклонено: "+ex.Message;
        }
    }

    // Numbered segment and vertex editing is deliberately restricted to
    // fully verified, closed straight-line rings. Nothing is sent to a machine.
    private void InsertDxfVertexClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e) =>
        ApplyLineVertexChange(insert: true);

    private void DeleteDxfVertexClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e) =>
        ApplyLineVertexChange(insert: false);

    private async void ApplyLineVertexChange(bool insert)
    {
        try
        {
            if (_dxfPreview is null)
                throw new FormatException("Сначала откройте DXF или создайте 2D-эскиз.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text, out var toleranceMm))
                throw new FormatException("Некорректный допуск DXF.");
            if (!int.TryParse(EditRingIndexBox.Text, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var ringNumber) ||
                !int.TryParse(EditVertexIndexBox.Text, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var vertexNumber) ||
                ringNumber < 1 || vertexNumber < 1)
                throw new FormatException("Номер контура и вершины должен быть положительным.");

            var verified = PreviewDxfExporter.ValidateDocument(_dxfPreview, toleranceMm);
            PreviewVertexEditResult edited;
            if (insert)
            {
                static bool ParseCoordinate(string? raw, out double value) =>
                    (double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
                     double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) &&
                    double.IsFinite(value) && Math.Abs(value) <= 1_000_000;
                if (!ParseCoordinate(EditVertexXBox.Text, out var x) ||
                    !ParseCoordinate(EditVertexYBox.Text, out var y))
                    throw new FormatException("Неверные координаты новой вершины.");
                edited = PreviewVertexEditor.InsertVertex(
                    verified, ringNumber - 1, vertexNumber - 1, new PreviewPoint(x,y), toleranceMm);
            }
            else
            {
                edited = PreviewVertexEditor.DeleteVertex(
                    verified, ringNumber - 1, vertexNumber - 1, toleranceMm);
            }
            // Round trip before any UI state mutation. An error leaves the
            // original imported drawing untouched.
            var contents = PreviewDxfExporter.Export(edited.Rings, toleranceMm);
            var candidate = DxfReader.Parse(contents);
            var reopened = PreviewDxfRoundTripVerifier.Verify(edited.Rings, contents, toleranceMm);
            var topology = ValidatePreviewDrawing(reopened, toleranceMm);
            if (!topology.IsValid || reopened.Count != edited.Rings.Count ||
                Math.Abs(topology.NetAreaMm2 - edited.NetAreaMm2) >
                    Math.Max(1e-6, Math.Abs(edited.NetAreaMm2) * 1e-9))
                throw new FormatException("Изменённый контур не прошёл DXF-проверку.");
            if (!await CommitDxfPreview(candidate)) return;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text = "DXF: редактирование прямого контура, только предпросмотр";
            StatusText.Text = $"Контур №{ringNumber}: вершина №{vertexNumber} " +
                (insert ? "вставлена" : "удалена") +
                $"; чистая площадь {topology.NetAreaMm2:0.###} мм². " +
                "Сохраните отдельно в DXF; CAM и резка запрещены.";
            RenderSheet();
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            StatusText.Text = "Изменение вершины отклонено: " + ex.Message;
        }
    }

    private async void SetDxfEdgeLengthClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_dxfPreview is null)
                throw new FormatException("Сначала откройте DXF или создайте 2D-эскиз.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text, out var toleranceMm))
                throw new FormatException("Некорректный допуск DXF.");
            if (!int.TryParse(EditRingIndexBox.Text, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var ringNumber) ||
                !int.TryParse(EditVertexIndexBox.Text, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var edgeNumber) ||
                ringNumber < 1 || edgeNumber < 1)
                throw new FormatException("Номер контура и ребра должен быть положительным.");
            if (!(double.TryParse(EditEdgeLengthBox.Text, NumberStyles.Float,
                     CultureInfo.CurrentCulture, out var lengthMm) ||
                  double.TryParse(EditEdgeLengthBox.Text, NumberStyles.Float,
                     CultureInfo.InvariantCulture, out lengthMm)) ||
                !double.IsFinite(lengthMm))
                throw new FormatException("Неверный размер ребра.");

            var originalRings = PreviewDxfExporter.ValidateDocument(_dxfPreview, toleranceMm);
            var updated = PreviewVertexEditor.SetEdgeLength(
                originalRings, ringNumber - 1, edgeNumber - 1, lengthMm, toleranceMm);
            var serialized = PreviewDxfExporter.Export(updated.Rings, toleranceMm);
            var candidate = DxfReader.Parse(serialized);
            var reopened = PreviewDxfRoundTripVerifier.Verify(updated.Rings, serialized, toleranceMm);
            var verifiedTopology = ValidatePreviewDrawing(reopened, toleranceMm);
            if (!verifiedTopology.IsValid || reopened.Count != updated.Rings.Count ||
                Math.Abs(verifiedTopology.NetAreaMm2 - updated.NetAreaMm2) >
                    Math.Max(1e-6, Math.Abs(updated.NetAreaMm2) * 1e-9))
                throw new FormatException("Размерный DXF не прошёл повторную проверку.");
            if (reopened[ringNumber - 1].Segments[edgeNumber - 1] is not PreviewLine edge)
                throw new FormatException("Редактируемое ребро больше не прямолинейное.");
            var dx = edge.End.X - edge.Start.X;
            var dy = edge.End.Y - edge.Start.Y;
            var actualLength = Math.Sqrt(dx * dx + dy * dy);
            if (Math.Abs(actualLength - lengthMm) >
                Math.Max(1e-6, Math.Abs(lengthMm) * 1e-9))
                throw new FormatException("Повторно открытый DXF изменил заданный размер.");

            if (!await CommitDxfPreview(candidate)) return;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text = "DXF: размерное редактирование, только предпросмотр";
            StatusText.Text = $"Контур №{ringNumber}, ребро №{edgeNumber}: " +
                $"длина {actualLength:0.###} мм, чистая площадь " +
                $"{verifiedTopology.NetAreaMm2:0.###} мм². " +
                "Геометрия проверена; CAM и резка запрещены.";
            RenderSheet();
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            StatusText.Text = "Изменение размера отклонено: " + ex.Message;
        }
    }

    private async void EditSingleArcRadiusClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_dxfPreview is null)
                throw new FormatException("Сначала откройте DXF.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text,out var toleranceMm))
                throw new FormatException("Укажите допустимый геометрический допуск.");
            if (!int.TryParse(EditRingIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var ringNumber) ||
                !int.TryParse(EditVertexIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var segmentNumber) ||
                ringNumber<1 || segmentNumber<1)
                throw new FormatException("Номера контура и ARC-сегмента должны быть положительными.");
            if (!(double.TryParse(EditArcRadiusBox.Text,NumberStyles.Float,
                    CultureInfo.CurrentCulture,out var radiusMm) ||
                  double.TryParse(EditArcRadiusBox.Text,NumberStyles.Float,
                    CultureInfo.InvariantCulture,out radiusMm)) ||
                !double.IsFinite(radiusMm))
                throw new FormatException("Неверный радиус дуги.");
            var before=PreviewDxfExporter.ValidateDocument(_dxfPreview,toleranceMm);
            var changed=PreviewArcRadiusEditor.SetRadius(
                before,ringNumber-1,segmentNumber-1,radiusMm,toleranceMm);
            var serialized=PreviewDxfExporter.Export(changed.Rings,toleranceMm);
            var checkedRings=PreviewDxfRoundTripVerifier.Verify(
                changed.Rings,serialized,toleranceMm);
            var topology=ValidatePreviewDrawing(checkedRings,toleranceMm);
            if(!topology.IsValid)
                throw new FormatException("Топология изменённой дуги не прошла проверку.");
            var candidate=DxfReader.Parse(serialized);
            if (!await CommitDxfPreview(candidate)) return;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text="DXF: точная правка радиуса ARC, только предпросмотр";
            StatusText.Text=$"Контур №{ringNumber}, ARC №{segmentNumber}, R={radiusMm:0.###} мм; "+
                $"площадь {topology.NetAreaMm2:0.###} мм². "+
                "Undo/Redo доступны. CAM и резка запрещены.";
            RenderSheet();
        }
        catch(Exception ex) when(ex is FormatException or ArgumentException)
        {
            StatusText.Text="Правка радиуса ARC отклонена: "+ex.Message;
        }
    }

    private async void SetDxfEdgeAngleClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_dxfPreview is null)
                throw new FormatException("Сначала откройте DXF или создайте 2D-эскиз.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text, out var toleranceMm))
                throw new FormatException("Некорректный допуск DXF.");
            if (!int.TryParse(EditRingIndexBox.Text, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var ringNumber) ||
                !int.TryParse(EditVertexIndexBox.Text, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var edgeNumber) ||
                ringNumber < 1 || edgeNumber < 1)
                throw new FormatException("Номер контура и ребра должен быть положительным.");
            if (!(double.TryParse(EditEdgeAngleBox.Text, NumberStyles.Float,
                      CultureInfo.CurrentCulture, out var degrees) ||
                  double.TryParse(EditEdgeAngleBox.Text, NumberStyles.Float,
                      CultureInfo.InvariantCulture, out degrees)) ||
                !double.IsFinite(degrees))
                throw new FormatException("Некорректный угол ребра.");

            var before = PreviewDxfExporter.ValidateDocument(_dxfPreview, toleranceMm);
            var changed = PreviewVertexEditor.SetEdgeAngle(
                before, ringNumber - 1, edgeNumber - 1, degrees, toleranceMm);
            var serialized = PreviewDxfExporter.Export(changed.Rings, toleranceMm);
            var candidate = DxfReader.Parse(serialized);
            var reopened = PreviewDxfRoundTripVerifier.Verify(changed.Rings, serialized, toleranceMm);
            var topology = ValidatePreviewDrawing(reopened, toleranceMm);
            if (!topology.IsValid || reopened.Count != changed.Rings.Count ||
                Math.Abs(topology.NetAreaMm2 - changed.NetAreaMm2) >
                    Math.Max(1e-6, Math.Abs(changed.NetAreaMm2) * 1e-9))
                throw new FormatException("Угловой DXF не прошёл повторную проверку.");
            if (reopened[ringNumber - 1].Segments[edgeNumber - 1] is not PreviewLine edge)
                throw new FormatException("Редактируемое ребро больше не прямолинейное.");
            var actual = Math.Atan2(edge.End.Y - edge.Start.Y,
                                    edge.End.X - edge.Start.X);
            var expected = degrees * Math.PI / 180;
            var angularError = Math.Atan2(
                Math.Sin(actual - expected), Math.Cos(actual - expected));
            if (Math.Abs(angularError) > 1e-8)
                throw new FormatException("Повторно открытый DXF изменил заданный угол.");

            if (!await CommitDxfPreview(candidate)) return;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text = "DXF: угловое редактирование, только предпросмотр";
            StatusText.Text = $"Контур №{ringNumber}, ребро №{edgeNumber}: " +
                $"угол {degrees:0.###}°, чистая площадь " +
                $"{topology.NetAreaMm2:0.###} мм². " +
                "Геометрия проверена; CAM и резка запрещены.";
            RenderSheet();
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            StatusText.Text = "Изменение угла отклонено: " + ex.Message;
        }
    }

    private void PinEdgeLengthClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e) => ChangeLengthRule(add:true);

    private void UnpinEdgeLengthClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e) => ChangeLengthRule(add:false);

    private void ChangeLengthRule(bool add)
    {
        try
        {
            if(_dxfPreview is null||_dxfHistory is null)
                throw new FormatException("Сначала откройте DXF.");
            if(!TryParseGeometryTolerance(DxfToleranceBox.Text,out var toleranceMm))
                throw new FormatException("Неверный допуск DXF.");
            if(!int.TryParse(EditRingIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var ringNumber)||
               !int.TryParse(EditVertexIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var edgeNumber)||
               ringNumber<1||edgeNumber<1)
                throw new FormatException("Номера контура и ребра должны быть положительными.");
            var before=PreviewDxfExporter.ValidateDocument(_dxfPreview,toleranceMm);
            var rules=add
                ? PreviewPersistentLengthConstraints.Add(
                    before,_dxfHistory.CurrentLengthRules,
                    ringNumber-1,edgeNumber-1,toleranceMm)
                : PreviewPersistentLengthConstraints.Remove(
                    _dxfHistory.CurrentLengthRules,ringNumber-1,edgeNumber-1);
            PreviewPersistentLengthConstraints.Verify(before,rules,toleranceMm);
            _dxfHistory.Push(_dxfPreview,_dxfHistory.CurrentAxisRules,rules);
            _dxfPreview=_dxfHistory.Current;
            StatusText.Text=add
                ? $"Длина ребра №{edgeNumber} контура №{ringNumber} закреплена. Undo/Redo доступны."
                : $"Ограничение длины ребра №{edgeNumber} снято. Undo/Redo доступны.";
            StatusText.Text+=" CAM и резка запрещены.";
        }
        catch(Exception ex) when(ex is FormatException or ArgumentException)
        {
            StatusText.Text="Ограничение длины отклонено: "+ex.Message;
        }
    }

    private void PinAxisConstraintClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e) => ChangeAxisRule(add:true);

    private void UnpinAxisConstraintClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e) => ChangeAxisRule(add:false);

    private void ChangeAxisRule(bool add)
    {
        try
        {
            if(_dxfPreview is null || _dxfHistory is null)
                throw new FormatException("Сначала откройте DXF.");
            if(!TryParseGeometryTolerance(DxfToleranceBox.Text,out var toleranceMm))
                throw new FormatException("Неверный допуск DXF.");
            if(!int.TryParse(EditRingIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var ringNumber) ||
               !int.TryParse(EditVertexIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var edgeNumber) ||
               ringNumber<1 || edgeNumber<1)
                throw new FormatException("Номера контура и ребра должны быть положительными.");
            var horizontal=AxisConstraintDirectionBox.SelectedIndex==0;
            var rule=new PreviewAxisRule(ringNumber-1,edgeNumber-1,horizontal);
            var before=PreviewDxfExporter.ValidateDocument(_dxfPreview,toleranceMm);
            var rules=add
                ? PreviewPersistentAxisConstraints.Add(
                    before,_dxfHistory.CurrentAxisRules,rule,toleranceMm)
                : PreviewPersistentAxisConstraints.Remove(
                    _dxfHistory.CurrentAxisRules,rule);
            PreviewPersistentAxisConstraints.Verify(before,rules,toleranceMm);
            // A constraint-only edit is still one atomic Undo/Redo snapshot.
            _dxfHistory.Push(_dxfPreview,rules);
            _dxfPreview=_dxfHistory.Current;
            StatusText.Text=add
                ? $"Ограничение {(horizontal?"горизонтали":"вертикали")} закреплено: контур №{ringNumber}, ребро №{edgeNumber}. Undo/Redo доступны."
                : $"Ограничение снято: контур №{ringNumber}, ребро №{edgeNumber}. Undo/Redo доступны.";
            StatusText.Text+=" CAM и резка запрещены.";
        }
        catch(Exception ex) when(ex is FormatException or ArgumentException)
        {
            StatusText.Text="Изменение сохраняемого ограничения отклонено: "+ex.Message;
        }
    }

    private void ConstrainEdgeHorizontalClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e) =>
        ApplyEdgeAxisConstraint(horizontal:true);

    private void ConstrainEdgeVerticalClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e) =>
        ApplyEdgeAxisConstraint(horizontal:false);

    private async void ApplyEdgeAxisConstraint(bool horizontal)
    {
        try
        {
            if (_dxfPreview is null)
                throw new FormatException("Сначала откройте DXF или создайте эскиз.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text,out var toleranceMm))
                throw new FormatException("Неверный допуск DXF.");
            if (!int.TryParse(EditRingIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var ringNumber) ||
                !int.TryParse(EditVertexIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var edgeNumber) ||
                ringNumber<1 || edgeNumber<1)
                throw new FormatException("Номера контура и ребра должны быть положительными.");
            var before=PreviewDxfExporter.ValidateDocument(_dxfPreview,toleranceMm);
            var edited=PreviewAxisConstraintEditor.AlignEdge(
                before,ringNumber-1,edgeNumber-1,horizontal,toleranceMm);
            var serialized=PreviewDxfExporter.Export(edited.Rings,toleranceMm);
            var imported=DxfReader.Parse(serialized);
            if (imported.Warnings.Count>0)
                throw new FormatException("Результат DXF содержит неподдерживаемые данные.");
            var reopened=PreviewDxfRoundTripVerifier.Verify(
                edited.Rings,serialized,toleranceMm);
            var topology=ValidatePreviewDrawing(reopened,toleranceMm);
            if(!topology.IsValid || reopened.Count!=edited.Rings.Count ||
                Math.Abs(topology.NetAreaMm2-edited.NetAreaMm2)>
                    Math.Max(1e-6,Math.Abs(edited.NetAreaMm2)*1e-9))
                throw new FormatException("Ограничение не прошло повторную проверку DXF.");
            if(reopened[ringNumber-1].Segments[edgeNumber-1] is not PreviewLine edge ||
               (horizontal ? Math.Abs(edge.Start.Y-edge.End.Y)>1e-7
                           : Math.Abs(edge.Start.X-edge.End.X)>1e-7))
                throw new FormatException("Геометрическое ограничение потеряно при экспорте.");
            if (!await CommitDxfPreview(imported)) return;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text="DXF: "+(horizontal?"горизонтальное":"вертикальное")+
                " выравнивание ребра";
            StatusText.Text=$"Контур №{ringNumber}, ребро №{edgeNumber}: "+
                (horizontal?"горизонтально":"вертикально")+
                $"; площадь {topology.NetAreaMm2:0.###} мм². "+
                "Undo/Redo доступны. CAM и резка запрещены.";
            RenderSheet();
        }
        catch(Exception ex) when(ex is FormatException or ArgumentException)
        {
            StatusText.Text="Выравнивание ребра отклонено: "+ex.Message;
        }
    }

    // Display only the two measured source vertices and short portions of their
    // adjacent edges. The proposed connector is not presented as existing geometry.
    private static Canvas BuildGapCloseup(DxfImportResult source, DxfLine gap, double gapMm)
    {
        const double width = 520, height = 140, magnifiedDistance = 116;
        var panel = new Canvas
        {
            Width = width, Height = height, ClipToBounds = true,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Background = Brush.Parse("#101D2A"),
            IsHitTestVisible = false
        };
        var midX = (gap.Start.X + gap.End.X) / 2;
        var midY = (gap.Start.Y + gap.End.Y) / 2;
        var scale = magnifiedDistance / gapMm;
        Avalonia.Point Map(Point2 p) =>
            new(width / 2 + (p.X - midX) * scale, height / 2 - (p.Y - midY) * scale);

        void DrawEndpoint(Point2 endpoint, string color, string label)
        {
            // The repair validator proved sole adjacency at both distinct ends.
            var edge = source.Shapes.OfType<DxfLine>()
                .Single(x => x.Start == endpoint || x.End == endpoint);
            var p = Map(endpoint);
            var other = Map(edge.Start == endpoint ? edge.End : edge.Start);
            var vx = other.X - p.X;
            var vy = other.Y - p.Y;
            var factor = Math.Min(1, 44 / Math.Sqrt(vx * vx + vy * vy));
            panel.Children.Add(new Line
            {
                StartPoint = p, EndPoint = new Avalonia.Point(p.X + vx * factor, p.Y + vy * factor),
                Stroke = Brush.Parse("#A6B6C7"), StrokeThickness = 2,
                IsHitTestVisible = false
            });
            var dot = new Ellipse { Width = 12, Height = 12, Fill = Brush.Parse(color) };
            Canvas.SetLeft(dot, p.X - 6);
            Canvas.SetTop(dot, p.Y - 6);
            panel.Children.Add(dot);
            var caption = new TextBlock { Text = label, Foreground = Brush.Parse(color), FontWeight = FontWeight.Bold };
            Canvas.SetLeft(caption, p.X + 8);
            Canvas.SetTop(caption, p.Y - 20);
            panel.Children.Add(caption);
        }
        DrawEndpoint(gap.Start, "#49DCC2", "A");
        DrawEndpoint(gap.End, "#FFCA61", "B");
        return panel;
    }

    private async void ReviewSingleLineGapClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_dxfPreview is not { } source || _dxfHistory is not { } history ||
                _project.DxfWorkspace is not null || _activeOperationsEditor is { IsVisible: true })
                throw new FormatException("Откройте отдельный DXF и закройте редактор назначений.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text, out var toleranceMm) ||
                !ProjectNumber(GapRepairLimitBox.Text, out var maximumGapMm))
                throw new FormatException("Введите предел разрыва в мм и проверьте допуск стыковки.");
            var repair = PreviewLineGapRepair.Propose(source, maximumGapMm, toleranceMm);
            var line = repair.AddedLine;
            var dialog = new Window
            {
                Title = "AI CutPro | Один разрыв LINE", Width = 620, Height = 480,
                CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var content = new StackPanel { Spacing = 12, Margin = new Thickness(18) };
            content.Children.Add(new TextBlock
            {
                Text = FormattableString.Invariant(
                    $"Разрыв: {repair.GapMm:0.#########} мм. Слой {line.Layer}. Добавить LINE ({line.Start.X:G17}; {line.Start.Y:G17}) → ({line.End.X:G17}; {line.End.Y:G17}) мм.") +
                    "\n" + FormattableString.Invariant(
                    $"Отрезков до: {source.Shapes.Count}; после: {repair.Document.Shapes.Count}. Проверенная площадь после: {repair.NetAreaMm2:0.######} мм².") +
                    "\nПодтвердите только если это внешний контур, который нужно замкнуть. " +
                    "Не соединяйте намеренный открытый разрез, сгиб или разметку. Исходный файл не изменится.",
                TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(BuildGapCloseup(source, line, repair.GapMm));
            content.Children.Add(new TextBlock
            {
                Text = "Увеличенный вид: A и B — исходные концы. Серым показаны участки соседних рёбер, соединитель не нарисован.",
                TextWrapping = TextWrapping.Wrap
            });
            var cancel = new Button { Content = "Оставить разрыв" };
            cancel.Click += (_, _) => dialog.Close(false);
            var confirm = new Button { Content = "Это внешний контур: соединить" };
            confirm.Click += (_, _) => dialog.Close(true);
            content.Children.Add(cancel);
            content.Children.Add(confirm);
            dialog.Content = content;
            if (!await dialog.ShowDialog<bool>(this))
            {
                StatusText.Text = "Соединение отменено. DXF не изменён.";
                return;
            }
            if (!ReferenceEquals(_dxfPreview, source) || !ReferenceEquals(_dxfHistory, history) ||
                !TryParseGeometryTolerance(DxfToleranceBox.Text, out var currentTolerance) ||
                !ProjectNumber(GapRepairLimitBox.Text, out var currentMaximum) ||
                toleranceMm != currentTolerance || maximumGapMm != currentMaximum)
                throw new FormatException("Исходный DXF или параметры изменились; повторите проверку.");
            if (!await CommitDxfPreview(repair.Document)) return;
            _dxfDiagnostics = [];
            _selectedDxfLine = null;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text = "DXF: один разрыв LINE соединён в предпросмотре";
            StatusText.Text = "Добавлен один соединительный LINE. Исходные координаты и файл не изменены. " +
                "Undo/Redo доступны. CAM и резка запрещены.";
            RenderSheet();
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            StatusText.Text = "Соединение разрыва отклонено: " + ex.Message;
        }
    }

    private async void ReviewDuplicateLinesClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_dxfPreview is not { } source || _dxfHistory is not { } history)
                throw new FormatException("Сначала откройте DXF.");
            if (_project.DxfWorkspace is not null)
                throw new FormatException("Ремонт доступен только для отдельного DXF без назначений.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text, out var toleranceMm))
                throw new FormatException("Некорректный допуск DXF.");
            var repair = PreviewDuplicateLineRepair.Propose(source, toleranceMm);
            var dialog = new Window
            {
                Title = "AI CutPro | Точные дубли LINE", Width = 780, Height = 440,
                MinWidth = 540, MinHeight = 380, WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var content = new StackPanel { Spacing = 12, Margin = new Thickness(18) };
            content.Children.Add(new TextBlock
            {
                Text = $"Можно удалить точных дублей LINE: {repair.Removed}. " +
                       "На каждом слое сохранится первый совпадающий отрезок. " +
                       "Замкнутость, вложенность и повторное открытие DXF проверены. " +
                       "Изменится только предпросмотр, исходный файл сохранится. Доступны Undo/Redo.",
                TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(new TextBlock
            {
                Text = $"Отрезков до: {repair.BeforeCount}; после: {repair.Document.Shapes.Count}. " +
                       "Номера относятся к исходному предпросмотру, координаты в мм.",
                TextWrapping = TextWrapping.Wrap
            });
            static string Coordinates(DxfLine line) => FormattableString.Invariant(
                $"({line.Start.X:G17}; {line.Start.Y:G17}) → ({line.End.X:G17}; {line.End.Y:G17})");
            content.Children.Add(new ListBox
            {
                Height = 130,
                ItemsSource = repair.Changes.Select(change => new ListBoxItem
                {
                    Content = $"Слой {change.KeptLine.Layer}: удалить №{change.RemovedNumber} {Coordinates(change.RemovedLine)}; " +
                              $"оставить №{change.KeptNumber} {Coordinates(change.KeptLine)}."
                }).ToArray()
            });
            var cancel = new Button { Content = "Оставить без изменений" };
            cancel.Click += (_, _) => dialog.Close(false);
            var confirm = new Button { Content = "Удалить точные дубли" };
            confirm.Click += (_, _) => dialog.Close(true);
            content.Children.Add(cancel);
            content.Children.Add(confirm);
            dialog.Content = content;
            if (!await dialog.ShowDialog<bool>(this))
            {
                StatusText.Text = "Удаление дублей отменено. DXF не изменён.";
                return;
            }
            if (!ReferenceEquals(_dxfPreview, source) || !ReferenceEquals(_dxfHistory, history) ||
                !TryParseGeometryTolerance(DxfToleranceBox.Text, out var currentTolerance) ||
                toleranceMm != currentTolerance)
                throw new FormatException("Исходный DXF или допуск изменился; повторите проверку.");
            if (!await CommitDxfPreview(repair.Document)) return;
            _dxfDiagnostics = [];
            _selectedDxfLine = null;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text = "DXF: точные дубли LINE удалены из предпросмотра";
            StatusText.Text = $"Удалено точных дублей LINE: {repair.Removed}. " +
                "Исходный файл не изменён. Undo/Redo доступны. CAM и резка запрещены.";
            RenderSheet();
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            StatusText.Text = "Удаление дублей отклонено: " + ex.Message;
        }
    }

    private async void AddCircleHoleClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_dxfPreview is null)
                throw new FormatException("Сначала откройте DXF или создайте эскиз.");
            if (_dxfPreview.ReadAudit is { DiagnosticOnly: true } readAudit)
                throw new FormatException(readAudit.DiagnosticBlockRu);
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text, out var toleranceMm))
                throw new FormatException("Некорректный допуск DXF.");
            static bool Coordinate(string? raw, out double value) =>
                (double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
                 double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) &&
                double.IsFinite(value);
            if (!Coordinate(HoleCenterXBox.Text, out var cx) ||
                !Coordinate(HoleCenterYBox.Text, out var cy) ||
                !Coordinate(HoleDiameterBox.Text, out var diameter))
                throw new FormatException("Неверные координаты или диаметр отверстия.");
            var center = ToDrawingHoleCenter(new(cx, cy), toleranceMm);
            var updated = PreviewCircleHoleEditor.AddHole(_dxfPreview, center, diameter, toleranceMm);
            // The verified result remains a document with an explicit CIRCLE,
            // allowing subsequent numeric edits and undo/redo.
            if (!await CommitDxfPreview(updated)) return;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text = "DXF: добавление круглого отверстия, только предпросмотр";
            StatusText.Text = $"Новое отверстие: центр ({cx:0.###}; {cy:0.###}) мм, " +
                $"Ø{diameter:0.###} мм. Отмена доступна. " +
                "CAM и управление станком запрещены.";
            RenderSheet();
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            StatusText.Text = "Добавление отверстия отклонено: " + ex.Message;
        }
    }

    private async void EditArcCircleDiameterClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_dxfPreview is null)
                throw new FormatException("Сначала откройте DXF.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text,out var toleranceMm))
                throw new FormatException("Некорректный допуск DXF.");
            if (!int.TryParse(EditRingIndexBox.Text,NumberStyles.Integer,
                    CultureInfo.InvariantCulture,out var ringNumber) || ringNumber<1)
                throw new FormatException("Номер контура должен быть положительным.");
            if (!(double.TryParse(HoleDiameterBox.Text,NumberStyles.Float,
                      CultureInfo.CurrentCulture,out var diameter) ||
                  double.TryParse(HoleDiameterBox.Text,NumberStyles.Float,
                      CultureInfo.InvariantCulture,out diameter)) ||
                !double.IsFinite(diameter))
                throw new FormatException("Неверный диаметр окружности.");

            var updated=PreviewArcCircleEditor.SetDiameter(
                _dxfPreview,ringNumber-1,diameter,toleranceMm);
            var rings=PreviewDxfExporter.ValidateDocument(updated,toleranceMm);
            var topology=ValidatePreviewDrawing(rings,toleranceMm);
            if(!topology.IsValid)
                throw new FormatException("Изменённый ARC-DXF не прошёл проверку.");
            if (!await CommitDxfPreview(updated)) return;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text="DXF: изменение диаметра окружности из ARC";
            StatusText.Text=$"Контур №{ringNumber}, диаметр Ø{diameter:0.###} мм; " +
                $"площадь {topology.NetAreaMm2:0.###} мм². " +
                "Undo/Redo доступны, CAM и резка запрещены.";
            RenderSheet();
        }
        catch (Exception ex) when(ex is FormatException or ArgumentException)
        {
            StatusText.Text="Изменение ARC-окружности отклонено: "+ex.Message;
        }
    }

    private PreviewPoint ToDrawingHoleCenter(PreviewPoint center, double toleranceMm, int? editIndex = null)
    {
        if (_holeFrame is not { } frame) return center;
        if (_dxfPreview is null || ActiveCircularHoleIndex is not int current ||
            (editIndex is int index && index != current) ||
            PreviewCircleHoleEditor.PartFrame(_dxfPreview, current, toleranceMm) != frame)
            throw new FormatException("Точка отсчёта изменилась. Выберите отверстие на чертеже заново.");
        return frame.ToDrawing(center);
    }

    private async void EditCircleHoleClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_dxfPreview is null)
                throw new FormatException("Сначала откройте DXF.");
            if (!int.TryParse(HoleCircleIndexBox.Text, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var circleNumber) || circleNumber < 1)
                throw new FormatException("Номер отверстия CIRCLE должен быть положительным.");
            static bool Coordinate(string? raw, out double value) =>
                (double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
                 double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) &&
                double.IsFinite(value);
            if (!Coordinate(HoleCenterXBox.Text, out var cx) ||
                !Coordinate(HoleCenterYBox.Text, out var cy) ||
                !Coordinate(HoleDiameterBox.Text, out var diameter))
                throw new FormatException("Неверные координаты или диаметр отверстия.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text, out var toleranceMm))
                throw new FormatException("Некорректный допуск DXF.");
            var center = ToDrawingHoleCenter(new(cx, cy), toleranceMm, circleNumber - 1);
            await ApplyCircleHoleEdit(_dxfPreview, circleNumber - 1, center, diameter, preserveView: false);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            StatusText.Text = "Изменение отверстия отклонено: " + ex.Message;
        }
    }

    private async System.Threading.Tasks.Task ApplyCircleHoleEdit(
        DxfImportResult document, int index, PreviewPoint center, double diameter, bool preserveView)
    {
        _dxfDiagnostics = _dxfDiagnostics.Where(f => f.CirclePlacement is null).ToArray();
        try
        {
            if (!ReferenceEquals(document, _dxfPreview))
                throw new FormatException("Чертёж изменился. Выберите отверстие заново.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text, out var toleranceMm))
                throw new FormatException("Некорректный допуск DXF.");
            var updated = PreviewCircleHoleEditor.SetHole(
                document, index, center,
                diameter, toleranceMm);
            var paths = PreviewDxfExporter.ValidateDocument(updated, toleranceMm);
            var exported = PreviewDxfExporter.Export(paths, toleranceMm);
            var reopened = PreviewDxfRoundTripVerifier.Verify(paths, exported, toleranceMm);
            var topology = ValidatePreviewDrawing(reopened, toleranceMm);
            if (!topology.IsValid)
                throw new FormatException("DXF с изменённым отверстием не проверен.");

            // Preserve the actual CIRCLE entity for subsequent edits. Mutate the
            // preview only after all topology and serialization checks succeed.
            var keepSelection = ActiveCircularHoleIndex == index;
            if (!await CommitDxfPreview(updated)) return;
            if (keepSelection && _dxfPreview is { } edited)
                SelectCircularHole(edited, index);
            if (!preserveView) ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text = "DXF: редактирование круглого отверстия, только предпросмотр";
            StatusText.Text = (preserveView ? "Отверстие перемещено: " : $"Отверстие CIRCLE №{index + 1}: ") +
                $"центр ({center.X:0.###}; {center.Y:0.###}), Ø{diameter:0.###} мм; " +
                $"чистая площадь {topology.NetAreaMm2:0.###} мм². " +
                "CAM и резка запрещены.";
            RenderSheet();
        }
        catch (CirclePlacementRejectedException ex)
        {
            var help = DxfDiagnosticCatalog.Classify(ex);
            _dxfDiagnostics = [
                new DxfDiagnosticFinding(help, ex.Message, DxfDiagnosticSeverity.Error,
                    ex.Placement.Original.Layer, CirclePlacement: ex.Placement),
                .. _dxfDiagnostics
            ];
            StatusText.Text = $"Изменение отверстия отклонено: {help.Code}. {ex.Message}";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            StatusText.Text = "Изменение отверстия отклонено: " + ex.Message;
        }
    }

    private async void ExportEditedDxfClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            var document = _dxfPreview;
            if (document is null || ReferenceEquals(document, _dxfContourScreenRejectedDocument))
                throw new FormatException("Нет открытой проверяемой DXF-геометрии.");
            var snapshot = CaptureProjectOperation();
            RequireCurrentProjectOperation(snapshot);
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text, out var toleranceMm))
                throw new FormatException("Неверный геометрический допуск.");
            static bool ParseOffset(string? raw, out double result) =>
                (double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out result) ||
                 double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out result)) &&
                double.IsFinite(result) && Math.Abs(result) <= 1_000_000;
            if (!ParseOffset(ExportMoveXBox.Text, out var dx) ||
                !ParseOffset(ExportMoveYBox.Text, out var dy) ||
                !ParseOffset(ExportRotationBox.Text, out var degrees) ||
                Math.Abs(degrees) > 360_000)
                throw new FormatException("Неверные параметры смещения или поворота.");
            // All document warnings and geometric shapes are verified centrally.
            // Preview-only bulge notices do not prevent safe drawing export.
            var verifiedPaths = PreviewDxfExporter.ValidateDocument(document,toleranceMm);
            var transformed = verifiedPaths.Select(path =>
                PreviewContourTransform.Move(
                    PreviewContourTransform.Rotate(path,new PreviewPoint(0,0),degrees),
                    dx,dy)).ToArray();
            var contents = PreviewDxfExporter.Export(transformed,toleranceMm);
            // Match boundaries and nesting, not only total area and count.
            var reopened = PreviewDxfRoundTripVerifier.Verify(transformed, contents, toleranceMm);
            var reopenedTopology = ValidatePreviewDrawing(reopened, toleranceMm);
            if (!reopenedTopology.IsValid)
                throw new FormatException("Повторная геометрическая проверка DXF не прошла.");

            void RequireFreshExport()
            {
                RequireCurrentProjectOperation(snapshot);
                if (ReferenceEquals(document, _dxfContourScreenRejectedDocument) ||
                    !TryParseGeometryTolerance(DxfToleranceBox.Text, out var currentTolerance) ||
                    currentTolerance != toleranceMm ||
                    !ParseOffset(ExportMoveXBox.Text, out var currentX) || currentX != dx ||
                    !ParseOffset(ExportMoveYBox.Text, out var currentY) || currentY != dy ||
                    !ParseOffset(ExportRotationBox.Text, out var currentAngle) || currentAngle != degrees)
                    throw new FormatException("Исходный DXF или параметры экспорта изменились. Повторите сохранение.");
            }
            var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Сохранить аналитические DXF-контуры",
                SuggestedFileName = "AI-CutPro-edited.dxf",
                DefaultExtension = "dxf",
                FileTypeChoices = [new FilePickerFileType("DXF") { Patterns = ["*.dxf"] }]
            });
            if (target is null)
            {
                StatusText.Text = "Сохранение DXF отменено.";
                return;
            }
            RequireFreshExport();
            var localPath = target.TryGetLocalPath()
                ?? throw new IOException("Для безопасного экспорта нужен новый локальный файл .dxf.");
            await PreviewDxfFile.SaveNewAsync(localPath, contents, RequireFreshExport);
            StatusText.Text = $"DXF сохранён: {transformed.Length} контур(ов), " +
                $"площадь {reopenedTopology.NetAreaMm2:0.###} мм². Файл: {System.IO.Path.GetFileName(localPath)}. " +
                "Только геометрия, без CAM и допуска к резке.";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "Сохранение DXF отклонено: " +
                (ex is DxfShortLineToleranceException shortLine
                    ? $"GEO-3006. Объект №{shortLine.EntityNumber} (LINE), слой «{shortLine.Layer}»: " +
                      $"длина {shortLine.LengthMm:R} мм при допуске {shortLine.ToleranceMm:R} мм. " +
                      DxfDiagnosticCatalog.ByCode("GEO-3006").AdviceRu
                    : ex.Message);
        }
    }

    private async void ExportCurrentDxf3DClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_dxfPreview is null)
                throw new FormatException("Сначала откройте или создайте DXF.");
            if (!ParsePositiveDimension(Current3DThicknessBox.Text,out var thicknessMm))
                throw new FormatException("Неверная толщина 3D-модели, мм.");
            if (!TryParseGeometryTolerance(DxfToleranceBox.Text,out var toleranceMm))
                throw new FormatException("Неверный геометрический допуск DXF.");
            var model = DxfAssembly3DExporter.Export(
                _dxfPreview,thicknessMm,toleranceMm);
            var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "3D из текущего отредактированного DXF",
                SuggestedFileName = "AI-CutPro-current-DXF-3D.scad",
                DefaultExtension = "scad",
                FileTypeChoices =
                [
                    new FilePickerFileType("OpenSCAD CAD model")
                    {
                        Patterns = ["*.scad"],
                        MimeTypes = ["text/plain"]
                    }
                ]
            });
            if (target is null)
            {
                StatusText.Text = "Сохранение текущей 3D-модели отменено.";
                return;
            }
            await using var stream = await target.OpenWriteAsync();
            using var writer = new StreamWriter(stream);
            await writer.WriteAsync(model.OpenScad);
            await writer.FlushAsync();
            StatusText.Text = $"Текущий DXF экспортирован в OpenSCAD: " +
                $"толщина {model.ThicknessMm:0.###} мм, " +
                $"материальных областей {model.MaterialRegionCount}, отверстий {model.HoleCount}, " +
                $"объём {model.VolumeMm3:0.###} мм³. " +
                "Состояние учитывает Undo/Redo. CAM и резка запрещены.";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException)
        {
            StatusText.Text = "3D-экспорт текущего DXF отклонён: " + ex.Message;
        }
    }

    private async void ExportPlate3DClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            // Always regenerate from the text parameters. Later DXF edits do
            // not implicitly mutate the 3D model or claim a synced B-rep.
            var plate = TextPlateSketch.Parse(TextSketchBox.Text ?? "");
            var scad = PlateOpenScadExporter.Export(plate);
            var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Сохранить параметрическую 3D-модель OpenSCAD",
                SuggestedFileName = "AI-CutPro-plate-3d.scad",
                DefaultExtension = "scad",
                FileTypeChoices =
                [
                    new FilePickerFileType("OpenSCAD CAD model")
                    {
                        Patterns = ["*.scad"],
                        MimeTypes = ["text/plain"]
                    }
                ]
            });
            if (target is null)
            {
                StatusText.Text = "Сохранение 3D-модели отменено.";
                return;
            }
            await using var stream = await target.OpenWriteAsync();
            using var writer = new StreamWriter(stream);
            await writer.WriteAsync(scad);
            await writer.FlushAsync();
            StatusText.Text = $"3D-модель сохранена: {plate.WidthMm:0.###} × " +
                $"{plate.HeightMm:0.###} × {plate.ThicknessMm:0.###} мм, " +
                $"отверстий {plate.Holes.Count}, объём {plate.VolumeMm3:0.###} мм³. " +
                "OpenSCAD F6 для построения тела; это не программа станка.";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException)
        {
            StatusText.Text = "Не удалось экспортировать 3D-модель: " + ex.Message;
        }
    }

    private void BuildTextSketchClicked(object? sender,
        Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            var model=TextPlateSketch.Parse(TextSketchBox.Text ?? "");
            // This is a geometry-only preview and is never translated into
            // cutting commands or a fabricated 3D mesh.
            var topology=MixedContourAssembler.Assemble(model.Drawing2D.Shapes);
            if(!topology.Complete)
                throw new FormatException("Contours cannot be verified: " +
                    string.Join("; ",topology.Warnings));
            var measured=ValidatePreviewDrawing(topology.ClosedPaths);
            if(!measured.IsValid ||
               Math.Abs(measured.NetAreaMm2-model.NetAreaMm2)>
                   Math.Max(1e-6,model.NetAreaMm2*1e-9))
                throw new FormatException("Analytical area mismatch in text sketch.");
            _dxfHistory = new DxfPreviewHistory(model.Drawing2D);
            _dxfPreview = _dxfHistory.Current;
            ResetView();
            UpdatePartCard();
            UpdateHoleSummary();
            PanelTitle.Text="Текстовый 2D-эскиз и параметрический 3D-объём";
            StatusText.Text=$"Пластина: {model.WidthMm:0.###} × {model.HeightMm:0.###} × " +
                $"{model.ThicknessMm:0.###} мм; отверстий: {model.Holes.Count}; " +
                $"чистая площадь: {model.NetAreaMm2:0.###} мм²; " +
                $"параметрический объём: {model.VolumeMm3:0.###} мм³. " +
                "Это не полноценный 3D-CAD и не допуск к резке.";
            RenderSheet();
        }
        catch(Exception ex) when(ex is FormatException or ArgumentException)
        {
            StatusText.Text="Эскиз отклонён: "+ex.Message;
        }
    }

    private static bool TryParseGeometryTolerance(string? text, out double toleranceMm)
    {
        return (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out toleranceMm) ||
                double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out toleranceMm)) &&
               double.IsFinite(toleranceMm) && toleranceMm >= 0.0001 && toleranceMm <= 1;
    }

    private static bool ParsePositiveDimension(string? text, out double value)
    {
        return (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
                double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) &&
               double.IsFinite(value) && value > 0 && value <= 100000;
    }

    private void ApplyWorkspaceClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_project.DxfWorkspace is not null ||
            _activeOperationsEditor is { IsVisible: true })
        {
            StatusText.Text = "Габариты DXF-проекта с сохранёнными назначениями нельзя менять отдельно от проекта.";
            return;
        }
        if (!ParsePositiveDimension(TableWidthBox.Text, out var tableWidth) ||
            !ParsePositiveDimension(TableHeightBox.Text, out var tableHeight) ||
            !ParsePositiveDimension(SheetWidthBox.Text, out var sheetWidth) ||
            !ParsePositiveDimension(SheetHeightBox.Text, out var sheetHeight))
        {
            StatusText.Text = "Ошибка: укажите положительные размеры в миллиметрах (не более 100000).";
            return;
        }
        var requested = new WorkspaceGeometry(new Sheet(tableWidth, tableHeight),
                                              new Sheet(sheetWidth, sheetHeight));
        var errors = requested.Validate();
        if (errors.Count > 0)
        {
            StatusText.Text = "Размеры не приняты: лист должен помещаться на столе станка.";
            return;
        }
        var current = CommittedSheetOffset;
        WorkspaceSheetPlacement.TrySet(requested, current.Xmm, current.Ymm, out var fitting);
        _sheetPositionDirty |= fitting != current;
        _project = _project with
        {
            Sheet = requested.MaterialSheet, VirtualTable = requested.Table,
            ScreenSheetPosition = fitting == default ? null : fitting
        };
        _workspace = requested;
        _sheetOffset = fitting;
        ShowSheetPosition();
        _virtualMachine = VirtualMachine.Create(requested);
        HeadXBox.Text = HeadYBox.Text = HeadZBox.Text = "0";
        _step = 0;
        ResetView();
        _result = ShelfNester.Arrange(requested.MaterialSheet, _project.Parts);
        PanelTitle.Text = $"Раскрой листа {sheetWidth:0.###} × {sheetHeight:0.###} мм";
        StatusText.Text = "Размеры стола и листа обновлены независимо. Это виртуальные параметры.";
        UpdateSummary();
    }

    private void MoveVirtualHeadClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!double.TryParse(HeadXBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var x) &&
            !double.TryParse(HeadXBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out x) ||
            !double.TryParse(HeadYBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var y) &&
            !double.TryParse(HeadYBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out y) ||
            !double.TryParse(HeadZBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var z) &&
            !double.TryParse(HeadZBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out z))
        {
            StatusText.Text = "Неверные координаты X/Y/Z.";
            return;
        }
        try
        {
            _virtualMachine = _virtualMachine.MoveVirtual(new MachinePoint(x, y, z));
            UpdateMachineCard();
            RenderSheet();
            StatusText.Text = "Только виртуальное перемещение: физический станок не подключён.";
        }
        catch (ArgumentOutOfRangeException)
        {
            StatusText.Text = "Координаты выходят за пределы стола либо Z вне диапазона 0–1000 мм.";
        }
    }

    private void SetWorkZeroClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _virtualMachine = _virtualMachine.SetWorkZeroAtHead();
        UpdateMachineCard();
        StatusText.Text = "Рабочий ноль установлен в текущей ВИРТУАЛЬНОЙ точке. Реальные координаты станка не изменены.";
    }

    private void CanvasSizeChanged(object? sender, SizeChangedEventArgs e) => RenderSheet();
    private void NewLayoutClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_project.DxfWorkspace is not null ||
            _activeOperationsEditor is { IsVisible: true })
        {
            StatusText.Text = "Новый раскрой не заменяет DXF-проект с назначениями. Сначала сохраните проект.";
            return;
        }
        _step = 0;
        _dxfPreview = null;
        _dxfHistory = null;
        ResetView();
        PanelTitle.Text = $"Раскрой листа {_workspace.MaterialSheet.WidthMm:0.###} × {_workspace.MaterialSheet.HeightMm:0.###} мм";
        _result = ShelfNester.Arrange(_workspace.MaterialSheet, _project.Parts);
        StatusText.Text = "Раскладка пересчитана";
        UpdateSummary();
    }
    private void SimulateClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_dxfPreview is not null) { StatusText.Text = "DXF доступен только для просмотра; сначала создайте новое демонстрационное задание."; return; }
        _step = (_step + 1) % (_result.Placements.Count + 1);
        StatusText.Text = $"Виртуальная симуляция: {_step} / {_result.Placements.Count} деталей (не траектория резки)";
        RenderSheet();
    }
    private void ManualClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => StatusText.Text = "Ручное управление X/Y/Z: следующий этап, движение станка невозможно";
    private static bool ProjectNumber(string? source, out double value)
    {
        return double.TryParse(source, NumberStyles.Float,
                   CultureInfo.CurrentCulture, out value) ||
               double.TryParse(source, NumberStyles.Float,
                   CultureInfo.InvariantCulture, out value);
    }

    private void ShowProjectFields(CutProject project)
    {
        _sheetOffset = project.ScreenSheetPosition ?? default;
        ShowSheetPosition();
        ProjectNameBox.Text = project.Name;
        ProjectOrderBox.Text = project.OrderNumber ?? "";
        ProjectMaterialBox.Text = project.Material;
        ProjectThicknessBox.Text = project.ThicknessMm.ToString("R", CultureInfo.InvariantCulture);
        _refreshingProjectParts = true;
        _selectedProjectPart = Math.Clamp(_selectedProjectPart, 0, project.Parts.Count - 1);
        ProjectPartsBox.ItemsSource = project.Parts.Select((part, index) =>
            $"{index + 1}. {part.Name} × {part.Quantity}").ToArray();
        ProjectPartsBox.SelectedIndex = _selectedProjectPart;
        ShowSelectedPartFields(project.Parts[_selectedProjectPart]);
        _refreshingProjectParts = false;
        SheetWidthBox.Text = project.Sheet.WidthMm.ToString("R", CultureInfo.InvariantCulture);
        SheetHeightBox.Text = project.Sheet.HeightMm.ToString("R", CultureInfo.InvariantCulture);
    }

    private void ShowSelectedPartFields(Part part)
    {
        ProjectPartNameBox.Text = part.Name;
        ProjectPartWidthBox.Text = part.WidthMm.ToString("R", CultureInfo.InvariantCulture);
        ProjectPartHeightBox.Text = part.HeightMm.ToString("R", CultureInfo.InvariantCulture);
        ProjectPartQuantityBox.Text = part.Quantity.ToString(CultureInfo.InvariantCulture);
    }

    private void ProjectPartSelected(object? sender, Avalonia.Controls.SelectionChangedEventArgs e)
    {
        if (_refreshingProjectParts || _project.Parts.Count == 0)
            return;
        var selected = ProjectPartsBox.SelectedIndex;
        if (selected < 0 || selected >= _project.Parts.Count)
            return;
        // Switching rows never implicitly discards an uncommitted edit.
        if (_selectedProjectPart != selected &&
            (ProjectPartNameBox.Text != _project.Parts[_selectedProjectPart].Name ||
             !ProjectNumber(ProjectPartWidthBox.Text, out var width) ||
             width != _project.Parts[_selectedProjectPart].WidthMm ||
             !ProjectNumber(ProjectPartHeightBox.Text, out var height) ||
             height != _project.Parts[_selectedProjectPart].HeightMm ||
             !int.TryParse(ProjectPartQuantityBox.Text, out var quantity) ||
             quantity != _project.Parts[_selectedProjectPart].Quantity))
        {
            _refreshingProjectParts = true;
            ProjectPartsBox.SelectedIndex = _selectedProjectPart;
            _refreshingProjectParts = false;
            StatusText.Text = "Сначала примените параметры текущей детали, затем переключайтесь.";
            return;
        }
        _selectedProjectPart = selected;
        ShowSelectedPartFields(_project.Parts[selected]);
        StatusText.Text = $"Выбрана деталь №{selected + 1} из {_project.Parts.Count}.";
    }

    private void AddProjectPartClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_dxfPreview is not null || _project.DxfWorkspace is not null)
                throw new FormatException("Для DXF-проекта изменение списка деталей пока запрещено.");
            var candidate = ReadProjectFields();
            var parts = candidate.Parts.ToList();
            if (parts.Count >= 10000)
                throw new FormatException("Достигнут лимит количества деталей проекта.");
            parts.Add(new Part($"Деталь {parts.Count + 1}", 100, 100, 1));
            candidate = candidate with { Parts = parts };
            CutProjectSerializer.Validate(candidate);
            _selectedProjectPart = parts.Count - 1;
            AdoptProject(candidate);
            StatusText.Text = $"Добавлена деталь №{parts.Count}. Всего: {parts.Count}.";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            StatusText.Text = "Добавление детали отклонено: " + ex.Message;
        }
    }

    private void RemoveProjectPartClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_dxfPreview is not null || _project.DxfWorkspace is not null)
                throw new FormatException("Для DXF-проекта изменение списка деталей пока запрещено.");
            var candidate = ReadProjectFields();
            if (candidate.Parts.Count <= 1)
                throw new FormatException("Последнюю деталь удалять нельзя.");
            var parts = candidate.Parts.ToList();
            parts.RemoveAt(_selectedProjectPart);
            candidate = candidate with { Parts = parts };
            CutProjectSerializer.Validate(candidate);
            _selectedProjectPart = Math.Min(_selectedProjectPart, parts.Count - 1);
            AdoptProject(candidate);
            StatusText.Text = $"Деталь удалена. Осталось: {parts.Count}.";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            StatusText.Text = "Удаление детали отклонено: " + ex.Message;
        }
    }

    private CutProject ReadProjectFields()
    {
        if (!ProjectNumber(ProjectThicknessBox.Text, out var thickness) ||
            !ProjectNumber(ProjectPartWidthBox.Text, out var width) ||
            !ProjectNumber(ProjectPartHeightBox.Text, out var height) ||
            !ProjectNumber(SheetWidthBox.Text, out var sheetWidth) ||
            !ProjectNumber(SheetHeightBox.Text, out var sheetHeight) ||
            !int.TryParse(ProjectPartQuantityBox.Text, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var quantity))
            throw new FormatException("Проверьте числовые размеры, толщину и количество.");
        // Edit the selected row; all other parts retain their exact values.
        var parts = _project.Parts.ToList();
        parts[_selectedProjectPart] = new Part(ProjectPartNameBox.Text?.Trim() ?? "",
            width, height, quantity);
        var order = ProjectOrderBox.Text?.Trim();
        var candidate = _project with
        {
            Name = ProjectNameBox.Text?.Trim() ?? "",
            OrderNumber = string.IsNullOrEmpty(order) ? null : order,
            Material = ProjectMaterialBox.Text?.Trim() ?? "",
            ThicknessMm = thickness,
            Sheet = new Sheet(sheetWidth, sheetHeight),
            ScreenSheetPosition = CommittedSheetOffset == default ? null : CommittedSheetOffset,
            Parts = parts
        };
        CutProjectSerializer.Validate(candidate);
        return candidate;
    }

    private void AdoptProject(CutProject candidate)
    {
        // Commit only after both project and workspace checks succeed.
        CutProjectSerializer.Validate(candidate);
        var workspace = candidate.ResolveVirtualWorkspace();
        if (workspace.Validate().Count > 0)
            throw new FormatException("Размер листа не помещается в виртуальном столе.");
        var preview = ShelfNester.Arrange(candidate.Sheet, candidate.Parts);
        // Parse and validate the embedded project BEFORE mutating any UI state.
        var restoredDxf = candidate.DxfWorkspace is null ? null :
            CutProjectDxfWorkspaceCodec.Load(candidate.DxfWorkspace, candidate.Sheet).Document;
        _project = candidate;
        _workspace = workspace;
        _virtualMachine = VirtualMachine.Create(workspace);
        _result = preview;
        _step = 0;
        _selectedPlacement = null;
        _selectedDxfLine = null;
        _dxfPreview = restoredDxf;
        _dxfHistory = restoredDxf is null ? null : new DxfPreviewHistory(restoredDxf, candidate.DxfWorkspace);
        _dxfDiagnostics = [];
        ShowProjectFields(candidate);
        TableWidthBox.Text = workspace.Table.WidthMm.ToString("R", CultureInfo.InvariantCulture);
        TableHeightBox.Text = workspace.Table.HeightMm.ToString("R", CultureInfo.InvariantCulture);
        HeadXBox.Text = HeadYBox.Text = HeadZBox.Text = "0";
        ResetView();
        UpdateSummary();
    }

    private void ApplyProjectClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_dxfPreview is not null || _activeOperationsEditor is { IsVisible: true })
                throw new FormatException("Закройте DXF и редактор назначений перед изменением структуры проекта.");
            var candidate = ReadProjectFields();
            if (candidate.DxfWorkspace is not null)
                throw new FormatException("Изменение структуры DXF-проекта пока недоступно.");
            AdoptProject(candidate);
            StatusText.Text = "Параметры проекта применены. Сохраните JSON для постоянного хранения.";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            StatusText.Text = "Параметры проекта не приняты: " + ex.Message;
        }
    }

    private async System.Threading.Tasks.Task<bool> ConfirmReplaceActiveDxfProjectAsync(bool alwaysConfirm = false)
    {
        if (_activeOperationsEditor is { IsVisible: true })
        {
            StatusText.Text = "Закройте редактор назначений DXF перед сменой проекта.";
            return false;
        }
        if (!alwaysConfirm && _dxfPreview is null && !_screenRecipeDirty && !_sheetPositionDirty)
            return true;
        var dialog = new Window
        {
            Title = "AI CutPro | Подтверждение смены проекта",
            Width = 440,
            Height = 190,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var content = new StackPanel { Spacing = 12, Margin = new Thickness(18) };
        content.Children.Add(new TextBlock
        {
            Text = "Текущий проект может содержать несохранённые изменения. " +
                   "Продолжить без сохранения текущих изменений?",
            TextWrapping = TextWrapping.Wrap
        });
        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 10
        };
        var cancel = new Button { Content = "Остаться в текущем проекте" };
        cancel.Click += (_, _) => dialog.Close(false);
        var proceed = new Button { Content = "Продолжить без сохранения" };
        proceed.Click += (_, _) => dialog.Close(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(proceed);
        content.Children.Add(buttons);
        dialog.Content = content;
        return await dialog.ShowDialog<bool>(this);
    }

    private void NewProjectClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_activeOperationsEditor is { IsVisible: true })
        {
            StatusText.Text = "Закройте редактор DXF перед созданием другого проекта.";
            return;
        }
        if (_dxfPreview is not null || _screenRecipeDirty || _sheetPositionDirty)
        {
            ProjectReplacePanel.IsVisible = true;
            StatusText.Text = "Подтвердите создание нового проекта или отмените переход.";
            return;
        }
        CreateNewProjectAfterConfirmation();
    }

    private void CancelNewProjectClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ProjectReplacePanel.IsVisible = false;
        StatusText.Text = "Смена проекта отменена. Текущий проект не изменён.";
    }

    private void ConfirmNewProjectClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!ProjectReplacePanel.IsVisible) return;
        if (_activeOperationsEditor is { IsVisible: true })
        {
            StatusText.Text = "Закройте редактор DXF перед сменой проекта.";
            return;
        }
        ProjectReplacePanel.IsVisible = false;
        CreateNewProjectAfterConfirmation();
    }

    private void CreateNewProjectAfterConfirmation()
    {
        try
        {
            _selectedProjectPart = 0;
            AdoptProject(CutProject.CreateDefault());
            _screenRecipeDirty = false;
            _sheetPositionDirty = false;
            StatusText.Text = "Создан новый редактируемый проект. CAM и резка не доступны.";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            StatusText.Text = "Не удалось создать проект: " + ex.Message;
        }
    }

    private async void SaveProjectClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_activeOperationsEditor is { IsVisible: true })
                throw new FormatException("Закройте редактор технологических назначений перед сохранением проекта.");
            if (_dxfPreview is not null && _project.DxfWorkspace is null)
                throw new FormatException("Импортированный DXF ещё не включён в проект. Сохранение остановлено во избежание потери чертежа.");
            var snapshot = CaptureProjectOperation();
            var candidate = ReadProjectFields();
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Сохранить рабочий проект AI CutPro",
                SuggestedFileName = "AI-CutPro-project.json",
                DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType("Проект AI CutPro")
                    { Patterns = ["*.json"] }]
            });
            if (file is null) return;
            RequireCurrentProjectOperation(snapshot);
            // A storage provider without a local path cannot guarantee a
            // same-directory replacement. Refuse rather than truncate it.
            if (!file.Path.IsFile)
                throw new NotSupportedException(
                    "Для безопасной записи выберите локальный файл проекта.");
            var localPath = file.Path.LocalPath;
            await System.Threading.Tasks.Task.Run(() =>
                CutProjectFile.Save(localPath, candidate));
            if (!snapshot.IsCurrent(_project, _dxfPreview, _selectedProjectPart,
                    _activeOperationsEditor is { IsVisible: true }))
            {
                StatusText.Text = "Выбранный снимок сохранён в файл. " +
                    "Текущий проект изменился и не был заменён старым снимком.";
                return;
            }
            // Saving a snapshot must not overwrite the live model with stale
            // form values entered before asynchronous file selection.
            var currentFields = ReadProjectFields();
            if (CutProjectSerializer.Serialize(currentFields) !=
                CutProjectSerializer.Serialize(candidate))
            {
                StatusText.Text = "Снимок проекта сохранён. Новые изменения формы не сохранены.";
                return;
            }
            _project = candidate;
            _screenRecipeDirty = false;
            _sheetPositionDirty = false;
            StatusText.Text = candidate.DxfWorkspace is null
                ? "Проект сохранён в JSON без DXF. Команд станку нет."
                : "Проект, исходный DXF и назначения сохранены в одном JSON. Команд станку нет.";
            StatusText.Text += "\nФайл: " + System.IO.Path.GetFullPath(localPath);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException
                                   or UnauthorizedAccessException or NotSupportedException)
        {
            StatusText.Text = "Сохранение проекта отклонено: " + ex.Message;
        }
    }

    private async void OpenProjectClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            var snapshot = CaptureProjectOperation();
            if (!await ConfirmReplaceActiveDxfProjectAsync())
                return;
            RequireCurrentProjectOperation(snapshot);
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Открыть рабочий проект AI CutPro",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Проект AI CutPro")
                    { Patterns = ["*.json"] }]
            });
            if (files.Count != 1) return;
            await using var stream = await files[0].OpenReadAsync();
            if (stream.CanSeek && stream.Length > 20_000_000)
                throw new FormatException("Файл проекта слишком большой.");
            using var reader = new StreamReader(stream);
            var buffer = new char[20_000_001];
            var read = 0;
            while (read < buffer.Length)
            {
                var n = await reader.ReadAsync(buffer.AsMemory(read));
                if (n == 0) break;
                read += n;
            }
            if (read > 20_000_000) throw new FormatException("Файл проекта слишком большой.");
            var loaded = CutProjectSerializer.Deserialize(new string(buffer, 0, read));
            RequireCurrentProjectOperation(snapshot);
            _selectedProjectPart = 0;
            AdoptProject(loaded);
            _screenRecipeDirty = false;
            _sheetPositionDirty = false;
            StatusText.Text = $"Проект «{loaded.Name}» открыт: {loaded.Parts.Count} деталей, лист {loaded.Sheet.WidthMm:0.###} × {loaded.Sheet.HeightMm:0.###} мм.";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException
                                   or UnauthorizedAccessException or NotSupportedException)
        {
            StatusText.Text = "Открытие проекта отклонено: " + ex.Message;
        }
    }

    private bool _archiveBusy;

    private static CutProjectArchive LocalArchive()
    {
        var location = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(location))
            throw new IOException("Локальная папка данных приложения недоступна.");
        return new CutProjectArchive(System.IO.Path.Combine(location, "AI CutPro", "ProjectArchive"));
    }

    private async void SaveClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_archiveBusy) return;
        _archiveBusy = true;
        try
        {
            if (_activeOperationsEditor is { IsVisible: true })
                throw new FormatException("Закройте редактор назначений перед сохранением проекта.");
            if (_dxfPreview is not null && _project.DxfWorkspace is null)
                throw new FormatException("Импортированный DXF ещё не включён в проект. Сохранение остановлено во избежание потери чертежа.");
            var candidate = ReadProjectFields();
            var archive = LocalArchive();
            var workingProject = _project;
            var saved = await System.Threading.Tasks.Task.Run(() => archive.Save(candidate));
            if (ReferenceEquals(workingProject, _project))
            {
                _screenRecipeDirty = false;
                if ((candidate.ScreenSheetPosition ?? default) == CommittedSheetOffset)
                    _sheetPositionDirty = false;
            }
            StatusText.Text = $"Снимок проекта «{saved.Name}» сохранён в локальном архиве. " +
                "Предыдущие снимки не заменены. Команд станку нет.";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException
                                   or UnauthorizedAccessException or NotSupportedException)
        {
            StatusText.Text = "Сохранение в архив отклонено: " + ex.Message;
        }
        finally { _archiveBusy = false; }
    }

    private async void ArchiveClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_archiveBusy) return;
        _archiveBusy = true;
        try
        {
            var snapshot = CaptureProjectOperation();
            var archive = LocalArchive();
            var catalog = await System.Threading.Tasks.Task.Run(archive.CaptureCatalog);
            var recent = await System.Threading.Tasks.Task.Run(() => catalog.ReadPage(0));
            var dialog = new Window
            {
                Title = "AI CutPro | Локальный архив проектов", Width = 690, Height = 575,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var search = new TextBox { Name = "ArchiveSearchBox", MaxLength = 200,
                Watermark = "Название, материал, номер заказа или дата" };
            Avalonia.Automation.AutomationProperties.SetName(search, "Поиск по названию, материалу, номеру заказа или дате");
            Avalonia.Automation.AutomationProperties.SetAutomationId(search, "ArchiveSearchBox");
            var list = new ListBox { Height = 230 };
            var summary = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var pageLabel = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            var open = new Button { Content = "Открыть копию проекта", IsEnabled = false };
            var export = new Button { Content = "Сохранить копию в файл", IsEnabled = false };
            var pin = new Button { Content = "Выбрать базовый снимок", IsEnabled = false };
            var compare = new Button { Content = "Сравнить с базовым", IsEnabled = false };
            var unpin = new Button { Content = "Снять выбор", IsEnabled = false };
            var pinnedLabel = new TextBlock { Text = "Базовый снимок не выбран.", TextWrapping = TextWrapping.Wrap };
            CutProjectArchiveEntry? pinned = null;
            var newer = new Button { Content = "Более новые" };
            var older = new Button { Content = "Более старые" };
            var searchAll = new Button { Content = "Искать по всему архиву", Margin = new Thickness(8, 0, 0, 0) };
            IReadOnlyList<CutProjectArchiveEntry> visible = [];
            CutProjectArchiveSearch? searchResult = null;
            int page = 0, resultPage = 0;
            bool loading = false, dismissed = false;
            System.Threading.CancellationTokenSource? searchCancellation = null;
            dialog.Closed += (_, _) =>
            {
                dismissed = true;
                searchCancellation?.Cancel();
            };

            int ActivePage() => searchResult is null ? page : resultPage;
            int ActivePageCount() => searchResult is { } result
                ? Math.Max(1, (result.Matches.Count + CutProjectArchive.RecentLimit - 1) / CutProjectArchive.RecentLimit)
                : catalog.PageCount;
            CutProjectArchiveEntry? SelectedEntry() => list.SelectedIndex >= 0 && list.SelectedIndex < visible.Count
                ? visible[list.SelectedIndex] : null;
            void UpdateSelection()
            {
                var selectedEntry = SelectedEntry();
                open.IsEnabled = export.IsEnabled = pin.IsEnabled = !loading && selectedEntry is not null;
                compare.IsEnabled = !loading && pinned is not null && selectedEntry is not null && pinned.Id != selectedEntry.Id;
                unpin.IsEnabled = !loading && pinned is not null;
            }
            static string Identify(CutProjectArchiveEntry entry) => entry.Name + " · " +
                entry.SavedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture) + " · ID " + entry.Id;
            pin.Click += (_, _) =>
            {
                if (loading || SelectedEntry() is not { } entry) return;
                pinned = entry;
                pinnedLabel.Text = "Базовый снимок: " + Identify(entry);
                UpdateSelection();
            };
            unpin.Click += (_, _) =>
            {
                pinned = null;
                pinnedLabel.Text = "Базовый снимок не выбран.";
                UpdateSelection();
            };
            compare.Click += async (_, _) =>
            {
                if (loading || pinned is not { } baseline || SelectedEntry() is not { } target || baseline.Id == target.Id) return;
                var prior = summary.Text;
                loading = true;
                list.IsEnabled = search.IsEnabled = false;
                UpdateSelection();
                UpdateNavigation();
                summary.Text = "Перечитываю оба архивных снимка…";
                try
                {
                    var differences = await System.Threading.Tasks.Task.Run(() => archive.Compare(baseline.Id, target.Id));
                    if (dismissed) return;
                    var comparison = new Window
                    {
                        Title = "AI CutPro | Различия архивных снимков", Width = 670, Height = 470,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner
                    };
                    var details = new StackPanel { Margin = new Thickness(14), Spacing = 8 };
                    void AddText(string text) => details.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
                    AddText("Базовый: " + Identify(baseline));
                    AddText("Выбранный: " + Identify(target));
                    AddText("Сравнение сохранённых данных. Ни один снимок не открыт и не изменён.");
                    if (differences.Count == 0) AddText("Различий в сохранённых полях проекта не найдено.");
                    foreach (var difference in differences) AddText(difference);
                    var closeComparison = new Button { Content = "Закрыть сравнение снимков" };
                    closeComparison.Click += (_, _) => comparison.Close();
                    details.Children.Add(closeComparison);
                    comparison.Content = new ScrollViewer { Content = details };
                    await comparison.ShowDialog(dialog);
                    summary.Text = prior;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
                {
                    if (!dismissed) summary.Text = "Сравнение отклонено: " + ex.Message;
                }
                finally
                {
                    loading = false;
                    if (!dismissed)
                    {
                        search.IsEnabled = list.IsEnabled = true;
                        UpdateSelection();
                        UpdateNavigation();
                    }
                }
            };
            void UpdateNavigation()
            {
                pageLabel.Text = $"Страница {ActivePage() + 1} из {ActivePageCount()}";
                newer.IsEnabled = !loading && ActivePage() > 0;
                older.IsEnabled = !loading && ActivePage() + 1 < ActivePageCount();
                searchAll.IsEnabled = searchCancellation is not null ||
                    (!loading && !string.IsNullOrWhiteSpace(search.Text));
            }
            void Refresh()
            {
                list.SelectedIndex = -1;
                UpdateSelection();
                visible = searchResult is { } result
                    ? result.Matches.Skip(resultPage * CutProjectArchive.RecentLimit)
                        .Take(CutProjectArchive.RecentLimit).ToArray()
                    : recent.Find(search.Text);
                list.ItemsSource = visible.Select(item =>
                    item.SavedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture) +
                    $"   {item.Name}   ·   {item.Material}" +
                    (item.OrderNumber is { } orderNumber ? $"   ·   Заказ {orderNumber}" : "")).ToArray();
                var message = searchResult is { } all
                    ? $"Совпадений во всём архиве: {all.Matches.Count}. Проверено файлов: {all.Scanned}."
                    : recent.Entries.Count == 0 ? "Нет читаемых снимков." :
                        visible.Count == 0 ? "Нет совпадений на этой странице." :
                        $"Показано снимков: {visible.Count} из {recent.Entries.Count}.";
                var unreadable = searchResult?.Unreadable ?? recent.Unreadable;
                summary.Text = message + (unreadable > 0 ? $" Не удалось прочитать: {unreadable}." : "");
            }
            async System.Threading.Tasks.Task ChangePage(int requested)
            {
                if (loading || requested == ActivePage() || requested < 0 || requested >= ActivePageCount())
                    return;
                if (searchResult is not null)
                {
                    resultPage = requested;
                    Refresh();
                    UpdateNavigation();
                    return;
                }
                loading = true;
                list.SelectedIndex = -1;
                UpdateSelection();
                list.IsEnabled = false;
                search.IsEnabled = false;
                summary.Text = "Читаю страницу архива…";
                UpdateNavigation();
                try
                {
                    recent = await System.Threading.Tasks.Task.Run(() => catalog.ReadPage(requested));
                    page = requested;
                    Refresh();
                }
                finally
                {
                    loading = false;
                    list.IsEnabled = true;
                    search.IsEnabled = true;
                    UpdateNavigation();
                }
            }
            search.TextChanged += (_, _) =>
            {
                if (loading) return;
                searchResult = null;
                resultPage = 0;
                Refresh();
                UpdateNavigation();
            };
            searchAll.Click += async (_, _) =>
            {
                if (searchCancellation is { } pending)
                {
                    pending.Cancel();
                    return;
                }
                if (loading || search.Text is not { } query || string.IsNullOrWhiteSpace(query)) return;
                using var cancellation = new System.Threading.CancellationTokenSource();
                searchCancellation = cancellation;
                searchAll.Content = "Отменить поиск";
                loading = true;
                search.IsEnabled = list.IsEnabled = false;
                list.SelectedIndex = -1;
                UpdateSelection();
                UpdateNavigation();
                summary.Text = "Ищу во всём локальном архиве…";
                string? outcome = null;
                try
                {
                    var found = await System.Threading.Tasks.Task.Run(() => catalog.Search(query, cancellation.Token));
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (!dismissed)
                    {
                        searchResult = found;
                        resultPage = 0;
                    }
                }
                catch (OperationCanceledException) { outcome = "Поиск отменён."; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
                {
                    outcome = "Поиск по архиву отклонён. " + ex.Message;
                }
                finally
                {
                    searchCancellation = null;
                    loading = false;
                    if (!dismissed)
                    {
                        searchAll.Content = "Искать по всему архиву";
                        search.IsEnabled = list.IsEnabled = true;
                        Refresh();
                        UpdateNavigation();
                        if (outcome is not null) summary.Text = outcome + " " + summary.Text;
                    }
                }
            };
            list.SelectionChanged += (_, _) => UpdateSelection();
            void ChooseSnapshot(bool exportOnly)
            {
                var index = list.SelectedIndex;
                if (!loading && index >= 0 && index < visible.Count)
                    dialog.Close((visible[index], exportOnly));
            }
            open.Click += (_, _) => ChooseSnapshot(false);
            export.Click += (_, _) => ChooseSnapshot(true);
            newer.Click += async (_, _) => await ChangePage(ActivePage() - 1);
            older.Click += async (_, _) => await ChangePage(ActivePage() + 1);
            Refresh();
            UpdateNavigation();
            var close = new Button { Content = "Закрыть архив" };
            close.Click += (_, _) => dialog.Close(null);
            var content = new StackPanel { Spacing = 8, Margin = new Thickness(14) };
            content.Children.Add(new TextBlock { Text = "Поиск на текущей странице. Дата: ДД.ММ.ГГГГ или ГГГГ-ММ-ДД." });
            var searchRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            searchRow.Children.Add(search);
            Grid.SetColumn(searchAll, 1);
            searchRow.Children.Add(searchAll);
            content.Children.Add(searchRow);
            content.Children.Add(summary);
            content.Children.Add(list);
            var navigation = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
            navigation.Children.Add(newer); navigation.Children.Add(pageLabel); navigation.Children.Add(older);
            content.Children.Add(navigation);
            var actions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
            actions.Children.Add(open); actions.Children.Add(export); actions.Children.Add(close);
            content.Children.Add(actions);
            var comparisonActions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
            comparisonActions.Children.Add(pin); comparisonActions.Children.Add(compare); comparisonActions.Children.Add(unpin);
            content.Children.Add(comparisonActions);
            content.Children.Add(pinnedLabel);
            dialog.Content = new ScrollViewer { Content = content };
            var selected = await dialog.ShowDialog<(CutProjectArchiveEntry Entry, bool ExportOnly)?>(this);
            if (selected is not { } choice) return;
            if (choice.ExportOnly)
            {
                await ExportArchiveCopyAsync(archive, choice.Entry);
                return;
            }
            var loaded = await System.Threading.Tasks.Task.Run(() => archive.Open(choice.Entry.Id));
            RequireCurrentProjectOperation(snapshot);
            if (!await ConfirmReplaceActiveDxfProjectAsync(alwaysConfirm: true)) return;
            RequireCurrentProjectOperation(snapshot);
            _selectedProjectPart = 0;
            AdoptProject(loaded);
            _screenRecipeDirty = false;
            _sheetPositionDirty = false;
            StatusText.Text = $"Открыта копия проекта «{loaded.Name}». Архивный снимок не изменён.";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException
                                   or UnauthorizedAccessException or NotSupportedException)
        {
            StatusText.Text = "Открытие из архива отклонено: " + ex.Message;
        }
        finally { _archiveBusy = false; }
    }

    private async System.Threading.Tasks.Task ExportArchiveCopyAsync(
        CutProjectArchive archive, CutProjectArchiveEntry entry)
    {
        try
        {
            var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Сохранить копию архивного проекта",
                SuggestedFileName = "AI-CutPro-archive-copy.json",
                DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType("Проект AI CutPro") { Patterns = ["*.json"] }]
            });
            if (target is null)
            {
                StatusText.Text = "Сохранение копии архива отменено.";
                return;
            }
            var path = target.TryGetLocalPath()
                ?? throw new IOException("Для копии архива нужен новый локальный файл .json.");
            var name = await System.Threading.Tasks.Task.Run(() => archive.ExportCopy(entry.Id, path));
            StatusText.Text = $"Копия архивного проекта «{name}» сохранена. Текущий проект и архив не изменены.";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException
                                   or UnauthorizedAccessException or NotSupportedException)
        {
            StatusText.Text = "Сохранение копии архива отклонено: " + ex.Message;
        }
    }

    private async void AboutBuildClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var metadata = typeof(MainWindow).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToArray();
        string? ReadMetadata(string key)
        {
            var values = metadata.Where(item => item.Key == key).Select(item => item.Value).ToArray();
            return values.Length == 1 ? values[0] : null;
        }
        var runNumber = ReadMetadata("AICutProBuildNumber");
        var commit = ReadMetadata("AICutProBuildCommit");
        var published = runNumber is { Length: > 0 and <= 12 } && runNumber[0] != '0' &&
            runNumber.All(char.IsAsciiDigit) &&
            commit is { Length: 40 } && commit.All(c => char.IsAsciiHexDigitLower(c));
        var title = "AI CutPro | О сборке";
        var panel = new StackPanel { Margin = new Thickness(18), Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = published ? $"Сборка №{runNumber}" : "Локальная сборка без номера публикации"
        });
        if (published)
        {
            panel.Children.Add(new TextBlock { Text = "Ревизия исходного кода (Git SHA)" });
            var revision = new TextBox { IsReadOnly = true, Text = commit };
            Avalonia.Automation.AutomationProperties.SetAutomationId(revision, "BuildRevisionBox");
            Avalonia.Automation.AutomationProperties.SetName(revision, "Ревизия исходного кода");
            panel.Children.Add(revision);
        }
        panel.Children.Add(new TextBlock { Text = "Preview: без подключения к станку и без допуска к резке." });
        panel.Children.Add(new TextBlock
        {
            Text = "Пробный запрос сохраняется локально. Он не отправляется и не активирует программу.",
            TextWrapping = TextWrapping.Wrap
        });
        var export = new Button { Content = "Сохранить пробный запрос активации" };
        var exportStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(export);
        panel.Children.Add(exportStatus);
        var close = new Button { Content = "Закрыть" };
        panel.Children.Add(close);
        var dialog = new Window
        {
            Title = title, Width = 480, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel
        };
        close.Click += (_, _) => dialog.Close();
        export.Click += async (_, _) =>
        {
            if (!export.IsEnabled) return;
            export.IsEnabled = false;
            exportStatus.Text = "";
            try
            {
                var target = await dialog.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Сохранить пробный офлайн-запрос",
                    SuggestedFileName = "AI-CutPro-preview-request.json",
                    DefaultExtension = "json",
                    FileTypeChoices = [new FilePickerFileType("Пробный офлайн-запрос (JSON)")
                        { Patterns = ["*.json"] }]
                });
                if (!dialog.IsVisible) return;
                if (target is null)
                {
                    exportStatus.Text = "Сохранение пробного запроса отменено.";
                    return;
                }
                var path = target.TryGetLocalPath() ??
                    throw new NotSupportedException("Выберите отдельный локальный файл JSON.");
                var dataHome = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(dataHome))
                    throw new IOException("Недоступна локальная папка данных пользователя.");
                var identityDirectory = System.IO.Path.Combine(dataHome, "AI CutPro", "PreviewActivation");
                var identityPath = System.IO.Path.Combine(identityDirectory, "installation.json");
                var chosenName = System.IO.Path.GetFullPath(path);
                if (string.Equals(chosenName, identityPath, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Выберите отдельный файл, не файл ID установки.");
                await System.Threading.Tasks.Task.Run(() =>
                {
                    if (!string.Equals(System.IO.Path.GetExtension(chosenName), ".json", StringComparison.OrdinalIgnoreCase))
                        throw new FormatException("Для запроса нужен отдельный файл .json.");
                    if (File.Exists(chosenName) || Directory.Exists(chosenName))
                        throw new IOException("Файл уже существует. Выберите новое имя.");
                    Directory.CreateDirectory(identityDirectory);
                    var id = LocalInstallationIdentity.GetOrCreate(identityPath);
                    OfflineActivationRequestFile.SaveNew(chosenName, OfflineActivationRequestFile.Create(id));
                });
                if (dialog.IsVisible)
                    exportStatus.Text = "Пробный запрос сохранён. Ничего не отправлено. Preview не активирован.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException
                or ArgumentException or NotSupportedException or InvalidOperationException)
            {
                if (dialog.IsVisible)
                    exportStatus.Text = "Запрос не сохранён. " + ex.Message;
            }
            finally
            {
                if (dialog.IsVisible) export.IsEnabled = true;
            }
        };
        await dialog.ShowDialog(this);
    }

    private void TabClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var tab = (sender as Button)?.Tag?.ToString() ?? "Раскрой";
        PanelTitle.Text = tab;
        StatusText.Text = tab == "Раскрой" ? "Рабочий прототип раскроя" : $"Раздел «{tab}»: интерфейс подготовлен, функции ещё в разработке";
    }
}
