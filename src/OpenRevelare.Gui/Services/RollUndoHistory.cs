using OpenRevelare.Core;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.Services;

internal readonly record struct RollState(bool LccEnabled, ImageBuffer? LccField, string? LccPath,
    double Margin, RollCalibration Calibration, RenderWorkflowMode Workflow,
    FilmSystemProfile? FilmSystemProfile = null, bool NeedsRecalibration = false);

/// <summary>Stable frame identities, detached parameter values, and roll settings at one undo step.</summary>
internal sealed class RollSnapshot
{
    internal RollFrame[] Frames { get; }
    internal int Index { get; }
    internal RollState State { get; }
    private readonly FrameParams[] _parameters;
    private readonly bool[] _selection;
    private readonly string[] _physicalFrameIds;

    internal RollSnapshot(IList<RollFrame> frames, RollFrame? owner, RollState state, RollSnapshot? reuse)
    {
        Index = owner is null ? 0 : frames.IndexOf(owner);
        State = state with { Calibration = state.Calibration.Clone() };
        bool share = reuse is not null && owner is not null && Index >= 0 && frames.SequenceEqual(reuse.Frames);
        Frames = share ? reuse!.Frames : frames.ToArray();
        _parameters = new FrameParams[Frames.Length];
        _selection = new bool[Frames.Length];
        _physicalFrameIds = new string[Frames.Length];
        for (int i = 0; i < Frames.Length; i++)
        {
            var frame = Frames[i];
            _parameters[i] = share && frame != owner ? reuse!._parameters[i] : frame.Params.Clone();
            _selection[i] = frame.IsSelected;
            _physicalFrameIds[i] = frame.PhysicalFrameId;
        }
    }

    internal bool SharesParametersWith(RollSnapshot other, int index) =>
        ReferenceEquals(_parameters[index], other._parameters[index]);

    internal void RestoreFrames()
    {
        for (int i = 0; i < Frames.Length; i++)
        {
            Frames[i].PhysicalFrameId = _physicalFrameIds[i];
            Frames[i].Params = _parameters[i].Clone();
            Frames[i].IsSelected = _selection[i];
        }
    }
}

// History advances the same generation that asynchronous tools check before publication.
internal delegate ref int EditGeneration();

/// <summary>UI-thread history. Only explicitly frame-local edits may share an earlier grade.
/// All other writes, including mixed coalescing windows, use a detached full capture.</summary>
internal sealed class RollUndoHistory(IList<RollFrame> frames, Func<RollFrame?> currentFrame,
    Action<RollFrame?> commitLive, Func<RollState> readState, Action<RollSnapshot> restore,
    Action<bool, bool> stateChanged, EditGeneration generation, Action markDirty) : IDisposable
{
    private const int UndoDepth = 80;
    private readonly List<RollSnapshot> _undo = [];
    private readonly List<RollSnapshot> _redo = [];
    private ref int EditVersion => ref generation();
    private int _committedVersion;
    private CancellationTokenSource? _pending;
    private RollFrame? _singleDirty;
    private bool _requireFullCapture;
    private bool _restoring;

    internal RollSnapshot? Committed { get; private set; }
    internal IReadOnlyCollection<RollSnapshot> UndoSteps => _undo.AsReadOnly();
    internal int UndoCount => _undo.Count;
    internal int RedoCount => _redo.Count;

    private RollSnapshot CaptureSnapshot(RollFrame? liveOwner = null, bool allowSharing = false)
    {
        var owner = liveOwner ?? currentFrame();
        commitLive(owner);
        var reuse = allowSharing && !_requireFullCapture && owner == _singleDirty ? Committed : null;
        return new(frames, owner, readState(), reuse);
    }

    private void SetCommitted(RollSnapshot? snapshot)
    {
        Committed = snapshot;
        _committedVersion = EditVersion;
        _singleDirty = null;
        _requireFullCapture = false;
    }

    internal void Clear()
    {
        CancelPending();
        _undo.Clear();
        _redo.Clear();
        SetCommitted(null);
        NotifyState();
    }

    internal void SetUndoBaseline()
    {
        CancelPending();
        SetCommitted(CaptureSnapshot());
    }

    internal void AdvanceVersion() => EditVersion++;

    // Also covers out-of-band writes, e.g. analysis completing on a background frame.
    internal void InvalidateSharing() => _requireFullCapture = true;

    internal void MarkEdit(bool interacting, RollFrame? singleDirtyFrame = null)
    {
        if (_restoring) return;
        if (singleDirtyFrame is null || (_singleDirty is not null && _singleDirty != singleDirtyFrame))
            InvalidateSharing();
        _singleDirty = singleDirtyFrame;
        AdvanceVersion();
        CancelPending();
        if (!interacting) ScheduleUndoCommit();
        markDirty();
    }

    private void CancelPending()
    {
        var pending = _pending;
        _pending = null;
        pending?.Cancel();
    }

    private async void ScheduleUndoCommit()
    {
        using var pending = new CancellationTokenSource();
        _pending = pending;
        try { await Task.Delay(500, pending.Token); }
        catch (OperationCanceledException) { return; }
        if (_pending != pending) return;
        _pending = null;
        CommitUndo();
    }

    private void PushUndo(RollSnapshot snapshot)
    {
        _undo.Add(snapshot);
        if (_undo.Count > UndoDepth) _undo.RemoveAt(0);
    }

    private void NotifyState() => stateChanged(_undo.Count > 0, _redo.Count > 0);

    internal void CommitUndo(RollFrame? liveOwner = null)
    {
        if (_restoring) return;
        if (Committed is null) { SetUndoBaseline(); return; }
        if (EditVersion == _committedVersion) return;
        CancelPending();
        var next = CaptureSnapshot(liveOwner, allowSharing: true);
        PushUndo(Committed);
        _redo.Clear();
        SetCommitted(next);
        NotifyState();
    }

    internal void BeginStructuralEdit()
    {
        CommitUndo();
        CancelPending();
        PushUndo(CaptureSnapshot());
        _redo.Clear();
    }

    internal void ResetUndoAfterStructural()
    {
        SetUndoBaseline();
        NotifyState();
        markDirty();
    }

    internal bool Undo()
    {
        CommitUndo();
        if (_undo.Count == 0) return false;
        _redo.Add(CaptureSnapshot());
        RestoreLast(_undo);
        return true;
    }

    internal bool Redo()
    {
        if (_redo.Count == 0) return false;
        PushUndo(CaptureSnapshot());
        RestoreLast(_redo);
        return true;
    }

    private void RestoreLast(List<RollSnapshot> steps)
    {
        CancelPending();
        var snapshot = steps[^1];
        steps.RemoveAt(steps.Count - 1);
        _restoring = true;
        try
        {
            AdvanceVersion();
            restore(snapshot);
        }
        finally { _restoring = false; }
        SetCommitted(snapshot);
        markDirty();
        NotifyState();
    }

    public void Dispose() => CancelPending();
}
