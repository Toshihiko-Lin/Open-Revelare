using System.ComponentModel;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    private readonly HashSet<RollFrame> _scopeFrames = new();
    public string CurrentFrameIdentity => CurrentFrame?.Label ?? Loc.T("未选择底片");
    public string CurrentFramePosition => CurrentFrame is { } frame ? $"{Frames.IndexOf(frame) + 1:00} / {Frames.Count:00}" : "";
    public int SelectedFrameCount => FilmstripSelection.CheckedCount;
    public bool HasFrameSelection => FilmstripSelection.HasChecks;
    public string SelectionContext => HasFrameSelection ? Loc.F($"已选 {SelectedFrameCount} 帧") : "";
    public string FrameCountText => Frames.Count == 1 ? Loc.T("共 1 帧") : Loc.F($"共 {Frames.Count} 帧");
    public bool HasOtherFrames => CurrentFrame is not null && Frames.Count > 1;
    public bool CanApplySceneToRoll => HasOtherFrames && HasSceneSyncGroups;
    public int ContextTargetCount => FrameScope.OtherFrames(Frames, CurrentFrame, HasFrameSelection).Count;
    public bool CanApplyContextTargets => ContextTargetCount > 0;
    public string? ContextTargetsUnavailableHint => CanApplyContextTargets ? null
        : HasOtherFrames ? Loc.T("请勾选至少一张其他帧，或清除勾选以同步到其余帧。")
        : Loc.T("卷中至少需要两帧才能同步。");
    public string BroadcastSourceText => CurrentFrame is { } source ? Loc.F($"来源：{source.FileName}") : "";
    public string BroadcastTargetText => HasFrameSelection
        ? Loc.F($"目标：勾选 {ContextTargetCount} 帧")
        : Loc.F($"目标：其余 {ContextTargetCount} 帧");
    public string CalibrationApplyLabel => (IsPositiveFilm, ContextTargetCount) switch
    {
        (true, 0) => Loc.T("应用翻拍校准"),
        (false, 0) => Loc.T("应用底片校准"),
        (true, var count) => Loc.F($"应用翻拍校准到 {count} 帧"),
        (false, var count) => Loc.F($"应用底片校准到 {count} 帧"),
    };
    public string SceneApplyLabel => ContextTargetCount switch
    {
        0 => Loc.T("应用成片调整"),
        var count => Loc.F($"应用成片调整到 {count} 帧"),
    };
    public string CompositionTargetLabel => HasFrameSelection
        ? Loc.F($"勾选 {ContextTargetCount} 帧")
        : Loc.F($"其余 {ContextTargetCount} 帧");
    public string SyncControllerLabel => CanApplyContextTargets ? Loc.F($"同步到{CompositionTargetLabel}") : Loc.T("同步…");
    public string CropSyncLabel => Loc.F($"同步本帧裁切到{CompositionTargetLabel}");
    public bool CanSyncReferenceCrop => HasImage && !IsBusy && CurrentCrop is not null
        && FrameScope.OtherFrames(Frames,CurrentFrame,Frames.Any(f=>f.IsSelected)).Count > 0;
    public string GeometrySyncLabel => Loc.F($"同步旋转、翻转和拉直到{CompositionTargetLabel}");
    public string SprocketSyncLabel => Loc.F($"同步齿孔遮罩到{CompositionTargetLabel}");

    private void RefreshScopeSubscriptions()
    {
        foreach (var old in _scopeFrames.Where(f => !Frames.Contains(f)).ToArray())
        { old.PropertyChanged -= OnScopeFrameChanged; _scopeFrames.Remove(old); }
        foreach (var frame in Frames)
            if (_scopeFrames.Add(frame)) frame.PropertyChanged += OnScopeFrameChanged;
    }

    private void OnScopeFrameChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender == CurrentFrame && e.PropertyName == nameof(RollFrame.HasCalibration))
            OnPropertyChanged(nameof(StandardContextSummary));
        if (e.PropertyName == nameof(RollFrame.IsSelected)
            || e.PropertyName == nameof(RollFrame.Params)
            || e.PropertyName == nameof(RollFrame.HasCalibration)
            || e.PropertyName == nameof(RollFrame.HasSceneEdits))
            NotifyRollBroadcastHints();
    }

    private void DisposeScopeSubscriptions()
    {
        foreach (var frame in _scopeFrames) frame.PropertyChanged -= OnScopeFrameChanged;
        _scopeFrames.Clear();
    }
}
