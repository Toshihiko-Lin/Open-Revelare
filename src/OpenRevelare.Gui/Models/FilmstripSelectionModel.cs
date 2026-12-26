using System.Collections.ObjectModel;

namespace OpenRevelare.Gui.Models;

public sealed class FilmstripSelectionModel(ObservableCollection<RollFrame> frames, Action<RollFrame>? activate = null)
{
    private RollFrame? _anchor;
    public int AnchorIndex => _anchor is null ? -1 : frames.IndexOf(_anchor);
    public RollFrame? CurrentFrame { get; private set; }
    public IReadOnlyList<RollFrame> CheckedFrames => frames.Where(f => f.IsSelected).ToArray();
    public int CheckedCount => frames.Count(f => f.IsSelected);
    public bool HasChecks => frames.Any(f => f.IsSelected);

    internal void SetCurrent(RollFrame? frame) => CurrentFrame = _anchor = frame;
    public void SelectSingle(RollFrame frame)
    {
        if (!frames.Contains(frame)) return;
        SetCurrent(frame);
        activate?.Invoke(frame);
    }

    public void ToggleCheck(RollFrame frame)
    {
        if (!frames.Contains(frame)) return;
        frame.IsSelected = !frame.IsSelected;
        _anchor = frame;
    }

    public void SelectRangeTo(RollFrame frame, bool clearOthers = false)
    {
        int end = frames.IndexOf(frame);
        if (end < 0) return;
        if (AnchorIndex < 0) _anchor = frame;
        int start = AnchorIndex;
        if (clearOthers) ClearChecks();
        for (int i = Math.Min(start, end); i <= Math.Max(start, end); ++i) frames[i].IsSelected = true;
    }

    public void SelectAll() { foreach (var frame in frames) frame.IsSelected = true; }
    public void ClearChecks() { foreach (var frame in frames) frame.IsSelected = false; }
    public int ComputeInsertionGap(int targetIndex, bool insertAfter) =>
        Math.Clamp(targetIndex + (insertAfter ? 1 : 0), 0, frames.Count);
}
