using AICutPro.Core;

internal static class WorkspaceRulerChecks
{
    internal static void Run()
    {
        static void Require(bool expected, string message)
        {
            if (!expected) throw new Exception("Workspace ruler failed: " + message);
        }

        var horizontal = WorkspaceRuler.Visible(3000, 0.15, 66, 54, 530, 55);
        var vertical = WorkspaceRuler.Visible(1500, 0.15, 39, 27, 370, 28);
        Require(horizontal[0] == new WorkspaceRulerTick(0, 66) &&
            horizontal[^1] == new WorkspaceRulerTick(3000, 516), "horizontal 0…300 cm");
        Require(vertical[0] == new WorkspaceRulerTick(0, 39) &&
            vertical[^1] == new WorkspaceRulerTick(1500, 264), "vertical 0…150 cm");
        var zoomed = WorkspaceRuler.Visible(3000, 0.4, -246, 54, 530, 55);
        Require(zoomed.Count > 1 && zoomed[0].Millimetres > 0 &&
            zoomed.All(t => t.Pixel is >= 54 and <= 530 &&
            Math.Abs(t.Pixel - (-246 + t.Millimetres * 0.4)) < 1e-10),
            "zoom and pan do not change physical coordinates");
        var fractional = WorkspaceRuler.Visible(2875, 0.14, 66, 54, 530, 55);
        Require(fractional[^1].Millimetres == 2875 &&
            fractional.Zip(fractional.Skip(1), (a, b) => b.Pixel - a.Pixel).All(x => x >= 55 - 1e-10),
            "real endpoint is exact and does not crowd adjacent labels");
        Require(WorkspaceRuler.Visible(3000, 0, 66, 54, 530, 55).Count == 0 &&
            WorkspaceRuler.Visible(3000, 0.15, 66, 800, 900, 55).Count == 0,
            "invalid and off-screen views add no marks");
        Console.WriteLine("Workspace rulers PASS: scaled table, clipped axis, exact visible ends, no overlaps");
    }
}
