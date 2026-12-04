namespace AICutPro.Core;

/// <summary>
/// Counts whole visible rings of a verified DXF preview. No timing model,
/// kinematics, links or controller instructions; the UI owns its display timer.
/// </summary>
public sealed class DxfContourScreenPlayback
{
    public int Total { get; }
    public int VisibleCount { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool IsComplete => Total > 0 && VisibleCount == Total;

    public DxfContourScreenPlayback(DxfVirtualContourResult preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        Total = preview.IsReadyForDisplay ? preview.Frames.Count : 0;
        VisibleCount = Total;
    }

    public void ShowAll()
    {
        Pause();
        VisibleCount = Total;
    }

    public void Reset()
    {
        Pause();
        VisibleCount = 0;
    }

    public void Play()
    {
        if (Total == 0) return;
        if (IsComplete) VisibleCount = 0;
        IsPlaying = true;
    }

    public void Pause() => IsPlaying = false;

    public void Step()
    {
        Pause();
        Advance();
    }

    public void AdvancePlayingFrame()
    {
        if (IsPlaying) Advance();
    }

    private void Advance()
    {
        if (VisibleCount < Total) VisibleCount++;
        if (IsComplete) Pause();
    }
}
