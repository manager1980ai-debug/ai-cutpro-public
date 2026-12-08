using System.Text.Json.Serialization;

namespace AICutPro.Core;

/// <summary>Screen-only sheet offset, measured from the virtual table's upper-left corner.</summary>
public readonly record struct WorkspaceSheetPlacement(
    [property: JsonRequired] double Xmm, [property: JsonRequired] double Ymm)
{
    public PreviewPoint Display(double x, double y) => new(x + Xmm, y + Ymm);

    public static bool TrySet(WorkspaceGeometry workspace, double x, double y,
        out WorkspaceSheetPlacement placement)
    {
        placement = default;
        if (!double.IsFinite(x) || !double.IsFinite(y) || x < 0 || y < 0 ||
            x > workspace.Table.WidthMm - workspace.MaterialSheet.WidthMm ||
            y > workspace.Table.HeightMm - workspace.MaterialSheet.HeightMm)
            return false;
        placement = new(x, y);
        return true;
    }

    public WorkspaceSheetPlacement Drag(WorkspaceGeometry workspace, double dx, double dy)
    {
        if (!double.IsFinite(dx) || !double.IsFinite(dy)) return this;
        return new(Math.Clamp(Xmm + dx, 0,
                       Math.Max(0, workspace.Table.WidthMm - workspace.MaterialSheet.WidthMm)),
                   Math.Clamp(Ymm + dy, 0,
                       Math.Max(0, workspace.Table.HeightMm - workspace.MaterialSheet.HeightMm)));
    }
}
