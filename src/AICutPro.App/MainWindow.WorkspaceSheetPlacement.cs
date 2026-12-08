using System.Globalization;
using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using AICutPro.Core;

namespace AICutPro.App;

public partial class MainWindow
{
    private WorkspaceSheetPlacement _sheetOffset;
    private bool _sheetPositionDirty;
    private WorkspaceSheetPlacement CommittedSheetOffset => _sheetDrag?.Initial ?? _sheetOffset;
    private SheetDrag? _sheetDrag;
    private sealed record SheetDrag(IPointer Pointer, Point Start, double Scale,
        double OriginX, double OriginY, WorkspaceGeometry Workspace, WorkspaceSheetPlacement Initial);
    private WorkspaceSheetPlacement VisibleSheetOffset => _dxfPreview is null ? _sheetOffset : default;
    private double SheetX(double x) => ScreenX(VisibleSheetOffset.Xmm + x);
    private double SheetY(double y) => ScreenY(VisibleSheetOffset.Ymm + y);

    private bool BeginSheetDrag(PointerPressedEventArgs e, Point pt)
    {
        if (pt.X < TableRulerLeft || pt.Y < TableRulerTop ||
            pt.X < SheetX(0) || pt.X > SheetX(_result.Sheet.WidthMm) ||
            pt.Y < SheetY(0) || pt.Y > SheetY(_result.Sheet.HeightMm))
            return false;
        _sheetDrag = new(e.Pointer, pt, _viewScale, _viewOx, _viewOy, _workspace, _sheetOffset);
        e.Pointer.Capture(SheetCanvas);
        return true;
    }

    private void LiveSheetDrag(SheetDrag drag, Point pt)
    {
        if (_dxfPreview is not null || drag.Workspace != _workspace ||
            drag.Scale != _viewScale || drag.OriginX != _viewOx || drag.OriginY != _viewOy)
        {
            _sheetOffset = drag.Initial;
            return;
        }
        var delta = pt - drag.Start;
        if (delta.X * delta.X + delta.Y * delta.Y < 16)
            _sheetOffset = drag.Initial;
        else
            _sheetOffset = drag.Initial.Drag(_workspace, delta.X / drag.Scale, delta.Y / drag.Scale);
    }

    private void CancelSheetDrag()
    {
        if (_sheetDrag is not { } drag) return;
        _sheetDrag = null;
        _sheetOffset = drag.Initial;
        ShowSheetPosition();
        RenderSheet();
    }

    private void ShowSheetPosition()
    {
        SheetPositionXBox.Text = _sheetOffset.Xmm.ToString("R", CultureInfo.CurrentCulture);
        SheetPositionYBox.Text = _sheetOffset.Ymm.ToString("R", CultureInfo.CurrentCulture);
        SheetPositionLabel.Text = $"Лист: X {SheetPositionXBox.Text}; Y {SheetPositionYBox.Text} мм";
    }

    private void MoveSheetOnTableClicked(object? sender, RoutedEventArgs e)
    {
        if (_dxfPreview is not null)
        {
            StatusText.Text = "Положение листа меняется только в экранном виде стола, не в чертеже DXF.";
            return;
        }
        if (!ProjectNumber(SheetPositionXBox.Text, out var x) ||
            !ProjectNumber(SheetPositionYBox.Text, out var y) ||
            !WorkspaceSheetPlacement.TrySet(_workspace, x, y, out var placement))
        {
            StatusText.Text = $"Лист должен целиком помещаться на столе. X: 0–{_workspace.Table.WidthMm - _workspace.MaterialSheet.WidthMm:0.###}; Y: 0–{_workspace.Table.HeightMm - _workspace.MaterialSheet.HeightMm:0.###} мм.";
            return;
        }
        _sheetPositionDirty |= _sheetOffset != placement;
        _sheetOffset = placement;
        ShowSheetPosition();
        StatusText.Text = "Лист перемещён только на экране. Детали на листе не изменились.";
        RenderSheet();
    }
}
