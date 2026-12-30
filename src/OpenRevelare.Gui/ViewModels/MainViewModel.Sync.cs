using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Core;
using OpenRevelare.Gui.Interop;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

/// <summary>
/// <see cref="MainViewModel"/> —— 参数广播 / 复制粘贴（按 <see cref="Models.SyncOptions"/> 过滤字段）。
/// </summary>
public partial class MainViewModel
{
    // ── Broadcast / copy-paste (fields gated by SyncOptions) ────────────────────
    public SyncOptions Sync { get; } = new();
    private FrameParams? _calClipboard;
    private (FrameParams Params, RenderWorkflowMode Workflow, ColorPipelineVersion Pipeline)? _sceneClipboardEntry;
    [ObservableProperty] private bool _hasCalClipboard;
    [ObservableProperty] private bool _hasSceneClipboard;

    /// <summary>Context for roll-wide actions, shown before the user applies either one.</summary>
    private string RollBroadcastHint => CurrentFrame is { } source
        ? HasFrameSelection
            ? Loc.F($"来自 {source.FileName} → 勾选 {ContextTargetCount} 帧 · 可撤销")
            : Loc.F($"来自 {source.FileName} → 其余 {ContextTargetCount} 帧 · 可撤销")
        : "";
    public string CalibrationBroadcastHint => ContextTargetsUnavailableHint ??
        RollBroadcastHint + "\n" + Loc.T("同步：") + string.Join("、", new[]
        {
            Sync.CalFilmBase ? Loc.T("片基与端点") : "",
            Sync.CalChroma ? Loc.T("色度") : "",
            Sync.CalLens ? Loc.T("镜头与平场") : "",
            Loc.T("整卷输出意图"),
        }.Where(s => s.Length > 0));
    public string SceneBroadcastHint => ContextTargetsUnavailableHint ??
        RollBroadcastHint + "\n" + Loc.T("同步：") + (string.Join("、", new[]
        {
            SyncDiPrintGrade ? Loc.T("印片调光（LUT 前 · DI）") : "",
            IsDarkroomWorkflow && Sync.DarkroomPaper ? Loc.T("相纸与纸面") : "",
            IsDarkroomWorkflow && Sync.DarkroomEnlarger ? Loc.T("放大机曝光与滤色") : "",
            IsCinemaDiWorkflow && Sync.DiPrintLut ? Loc.T("印片 LUT") : "",
            ShowStandardFinish && Sync.SceneWb ? Loc.T("白平衡") : "",
            ShowStandardFinish && Sync.SceneExposure ? Loc.T("曝光") : "",
            Sync.SceneTone ? Loc.T("影调") : "",
            Sync.SceneCurves ? Loc.T("曲线") : "",
        }.Where(s => s.Length > 0)) is { Length: > 0 } selected ? selected : Loc.T("未选择同步项"));

    private void NotifyRollBroadcastHints()
    {
        OnPropertyChanged(nameof(DarkroomCarrierText));
        OnPropertyChanged(nameof(ApplyPaperLabel));
        OnPropertyChanged(nameof(CalibrationBroadcastHint));
        OnPropertyChanged(nameof(SceneBroadcastHint));
        foreach (string property in new[] { nameof(CurrentFrameIdentity), nameof(CurrentFramePosition),
            nameof(SelectedFrameCount), nameof(HasFrameSelection), nameof(SelectionContext), nameof(FrameCountText),
            nameof(HasOtherFrames), nameof(CanApplySceneToRoll), nameof(ContextTargetCount),
            nameof(CanApplyContextTargets), nameof(ContextTargetsUnavailableHint), nameof(BroadcastSourceText), nameof(BroadcastTargetText),
            nameof(CalibrationApplyLabel), nameof(SceneApplyLabel), nameof(CompositionTargetLabel), nameof(SyncControllerLabel),
            nameof(CropBatchDetectionLabel), nameof(CanSyncReferenceCrop), nameof(CropSyncLabel), nameof(GeometrySyncLabel), nameof(SprocketSyncLabel) }) OnPropertyChanged(property);
    }
    private bool SyncDiPrintGrade => HasDiPreLutControls && Sync.DiPrintGrade;
    private bool HasSceneSyncGroups => Sync.SceneTone || Sync.SceneCurves ||
        (IsDarkroomWorkflow ? Sync.DarkroomPaper || Sync.DarkroomEnlarger :
         IsCinemaDiWorkflow ? Sync.DiPrintGrade || Sync.DiPrintLut : Sync.SceneWb || Sync.SceneExposure);

    private bool CanPaste(bool cal)
    {
        if (cal) return CanMutateCalibration();
        if (!CanChooseRenderWorkflow || _sceneClipboardEntry is not { } entry || entry.Workflow == RenderWorkflow) return true;
        StatusText = Loc.T("剪贴板来自其他渲染模式，请切换到原模式后粘贴。");
        return false;
    }
    private bool CheckSceneSyncGroups(bool scene)
    {
        if (!scene || HasSceneSyncGroups) return true;
        StatusText = Loc.T("未选择成片调整同步项，请在编辑菜单中选择。");
        return false;
    }

    /// <summary>Copy Stage-1 calibration (per SyncOptions) from the current frame to every other frame.</summary>
    public void ApplyCalibrationToRoll() => Broadcast(cal: true, scene: false, onlySelected: false, Loc.T("标定"));

    /// <summary>Copy Stage-2 scene adjustments (per SyncOptions) from the current frame to every other frame.</summary>
    public void ApplySceneToRoll() => Broadcast(cal: false, scene: true, onlySelected: false, Loc.T("场景"));

    /// <summary>The visible inspector footer follows the explicit checked-frame context; the
    /// File/Edit menu's “整卷” commands above remain truly roll-wide.</summary>
    public void ApplyCalibrationToTargets() =>
        Broadcast(cal: true, scene: false, onlySelected: HasFrameSelection, Loc.T("标定"));

    public void ApplySceneToTargets() =>
        Broadcast(cal: false, scene: true, onlySelected: HasFrameSelection, Loc.T("场景"));

    /// <summary>Explicit mask broadcast; never part of Cineon or Display copy/paste.</summary>
    public void ApplySprocketToFrames()
    {
        if (!CanMutateCalibration()) return;
        if (CurrentFrame is null) return;
        bool hadSelection = Frames.Any(f => f.IsSelected);
        FrameParams source = CurrentParamsForStorage();
        var targets = FrameScope.OtherFrames(Frames, CurrentFrame, hadSelection);
        if (!TryApplyBatch(targets, d =>
        {
            d.SprocketEnabled = source.SprocketEnabled;
            d.SprocketThreshold = source.SprocketThreshold;
            SyncTargetCalibration(d);
        }, CurrentFrame)) return;
        if (hadSelection) ClearStripSelection();
        StatusText = hadSelection
            ? Loc.F($"已把齿孔遮罩应用到勾选的 {targets.Count} 帧")
            : Loc.F($"已把齿孔遮罩应用到整卷（{targets.Count} 帧）");
        RestartThumbnails();
    }

    public void CopyCalibration() { _calClipboard = CurrentParamsForStorage(); HasCalClipboard = true; StatusText = Loc.T("已复制底片校准"); }
    public void CopyScene()
    {
        _sceneClipboardEntry = (CurrentParamsForStorage(), RenderWorkflow, _colorPipelineVersion);
        HasSceneClipboard = true;
        StatusText = Loc.T("已复制成片调整");
    }

    /// <summary>Paste the copied calibration onto the ticked frames.</summary>
    public void PasteCalibrationToSelected() => Paste(_calClipboard, cal: true, scene: false, Loc.T("标定"));
    public void PasteSceneToSelected() => Paste(_sceneClipboardEntry?.Params, cal: false, scene: true, Loc.T("场景"));

    /// <summary>
    /// Paste onto the CURRENT frame only — the one-to-one case the roll-wide broadcasts could not
    /// express. Matching one frame to another is a matter of ticking it in the strip and pasting
    /// to "selected"; successful batch actions clear their one-shot selection themselves.
    /// </summary>
    public void PasteCalibrationToCurrent() => PasteToCurrent(_calClipboard, cal: true, scene: false, Loc.T("标定"));
    public void PasteSceneToCurrent() => PasteToCurrent(_sceneClipboardEntry?.Params, cal: false, scene: true, Loc.T("场景"));

    private void PasteToCurrent(FrameParams? clip, bool cal, bool scene, string what)
    {
        if (!CanPaste(cal)) return;
        if (CurrentFrame is null) return;
        if (clip is null) { StatusText = Loc.F($"尚未复制{what}"); return; }
        if (!CheckSceneSyncGroups(scene)) return;
        CommitUndo();   // close the previous edit as its own undo step

        // Through the live controls, not the stored params: the live values are the truth for
        // the frame on screen, and pasting must not silently discard an uncommitted tweak to a
        // group the paste does not cover. Restore render-only suppressions before storing.
        FrameParams target = CurrentParamsForStorage();
        CopyGroups(clip, target, cal, scene);
        if (cal && CanChooseRenderWorkflow)
        {
            if (target.CalibrationOverride is null) SetBaseline(FilmCalibrationSnapshot.From(target), "paste");
            else target.CalibrationOverride.Calibration = FilmCalibrationSnapshot.From(target);
        }
        CurrentFrame.Params = target;
        InvalidatePositiveThumbnail(CurrentFrame);
        LoadParams(target);          // push the result back into the controls
        StatusText = Loc.F($"已粘贴{what}到当前帧");
        MarkEdit();
        CommitUndo();
        NotifyProjectDependencies();
        RestartThumbnails();
    }

    /// <summary>
    /// Snapshot the current controls for a parameter operation that writes a frame or clipboard.
    /// The crop tool deliberately suppresses the crop in render params so its frame can be placed
    /// over the excluded pixels; that suppression must never leak into copy/paste storage.
    /// </summary>
    private FrameParams CurrentParamsForStorage()
    {
        var stored = LiveParams.ForStorage(BuildParams(), _cropEditing, _cropRect);
        if (_ringAroundOriginalU is { } original) stored.DarkroomSettings.EnlargerLogExposure = [.. original];
        return stored;
    }

    /// <summary>
    /// The 几何 panel's own broadcast: the current frame's orientation and straighten angle onto
    /// the ticked frames, or the whole roll when none are ticked. Deliberately ignores the 同步项
    /// geometry ticks — those default to off; this button IS the request.
    ///
    /// The crop is NOT carried: a crop is a composition drawn on one picture, and a roll that was
    /// shot sideways needs the turn on every frame but the framing on none of them. Crops travel
    /// through 同步项 → 裁切 with the paste commands, where asking for it is explicit.
    /// </summary>
    public void ApplyGeometryToFrames()
    {
        if (CurrentFrame is null) return;
        bool hadSelection = Frames.Any(f => f.IsSelected);
        // Through ForStorage: with the crop tool open BuildParams suppresses the crop for the
        // render, and stored (here, and on every target) that null would erase it.
        FrameParams src = LiveParams.ForStorage(BuildParams(), _cropEditing, _cropRect);
        bool onlySelected = hadSelection;
        var targets = FrameScope.OtherFrames(Frames, CurrentFrame, onlySelected);
        if (!TryApplyBatch(targets, d =>
        {
            d.QuarterTurns = src.QuarterTurns; d.FlipH = src.FlipH; d.FlipV = src.FlipV;
            d.Rotation = src.Rotation;
        }, CurrentFrame)) return;
        int n = targets.Count;
        StatusText = onlySelected
            ? Loc.F($"已把旋转 / 翻转和拉直应用到勾选的 {n} 帧")
            : Loc.F($"已把旋转 / 翻转和拉直应用到整卷（{n} 帧）");
        if (hadSelection) ClearStripSelection();
        RestartThumbnails();
    }

    /// <summary>Broadcast the current crop as an explicit framing operation.</summary>
    public void ApplyCropToFrames()
    {
        if (CurrentFrame is null || IsBusy || !_paramsLoaded) return;
        if (CurrentCrop is null)
        {
            StatusText = Loc.T("请先拖框设定本帧裁切，再同步参考框。");
            return;
        }
        bool hadSelection = Frames.Any(f => f.IsSelected);
        FrameParams source = LiveParams.ForStorage(BuildParams(), _cropEditing, _cropRect);
        var targets = FrameScope.OtherFrames(Frames, CurrentFrame, hadSelection);
        if (!TryApplyBatch(targets, d => d.CropRect = RebaseCrop(source, d), CurrentFrame)) return;
        if (hadSelection) ClearStripSelection();
        StatusText = hadSelection
            ? Loc.F($"已把裁切应用到勾选的 {targets.Count} 帧")
            : Loc.F($"已把裁切应用到整卷（{targets.Count} 帧）");
        RestartThumbnails();
    }

    private void Broadcast(bool cal, bool scene, bool onlySelected, string what)
    {
        if (cal && !CanMutateCalibration()) return;
        if (CurrentFrame is null) return;
        if (!CheckSceneSyncGroups(scene)) return;
        FrameParams src = LiveParams.ForStorage(BuildParams(), _cropEditing, _cropRect);   // never store a suppressed crop
        var targets = FrameScope.OtherFrames(Frames, CurrentFrame, onlySelected);
        if (!TryApplyBatch(targets, d =>
        {
            CopyGroups(src, d, cal, scene);
            if (cal) SyncTargetCalibration(d);
        }, CurrentFrame)) return;
        int n = targets.Count;
        StatusText = onlySelected ? Loc.F($"已把{what}应用到选中 {n} 帧") : Loc.F($"已应用{what}到整卷（{n} 帧）");
        RestartThumbnails();
    }

    private void Paste(FrameParams? clip, bool cal, bool scene, string what)
    {
        if (!CanPaste(cal)) return;
        if (clip is null) { StatusText = Loc.F($"尚未复制{what}"); return; }
        if (!CheckSceneSyncGroups(scene)) return;
        var targets = FrameScope.OtherFrames(Frames, CurrentFrame, selectedOnly: true);
        if (!TryApplyBatch(targets, d =>
        {
            CopyGroups(clip, d, cal, scene);
            if (cal) SyncTargetCalibration(d);
        })) return;
        int n = targets.Count;
        StatusText = n == 0 ? Loc.F($"没有选中的目标帧（在胶片条勾选帧）") : Loc.F($"已把{what}粘贴到 {n} 帧");
        if (n > 0) ClearStripSelection();
        RestartThumbnails();
    }

    private bool TryApplyBatch(IReadOnlyList<RollFrame> targets, Action<FrameParams> edit,
        RollFrame? source = null)
    {
        if (targets.Count == 0)
        {
            StatusText = Loc.T("没有选中的目标帧（在胶片条勾选帧）");
            return false;
        }
        IReadOnlyList<(RollFrame Frame, FrameParams Params)> prepared;
        try { prepared = BatchParameterEdit.Prepare(targets, edit, source); }
        catch (Exception ex)
        {
            StatusText = Loc.F($"批量操作未应用：{ex.Message}");
            return false;
        }

        // Preparation has no side effects. Publish only on this UI-thread turn, after all
        // targets succeeded; commit both boundaries so the next slider edit is a separate undo.
        CommitUndo();
        foreach (var (frame, next) in prepared)
            ApplyThumbnailEdit(frame, next);
        NotifyCalibrationState();
        NotifyProjectDependencies();
        MarkEdit();
        CommitUndo();
        return true;
    }

    // A subset paste must survive baseline resolution at the next project load.
    private void SyncTargetCalibration(FrameParams target)
    {
        if (!CanChooseRenderWorkflow) return;
        if (target.CalibrationOverride is { } rescue) rescue.Calibration = FilmCalibrationSnapshot.From(target);
        else if (DiffersFromBaseline(target)) target.CalibrationOverride = Rescue(target, "sync");
    }

    private bool DiffersFromBaseline(FrameParams target)
    {
        var b = _rollCalibration.Baseline;
        return !b.TBase.SequenceEqual(target.TBase) || !b.DMinPerChannel.SequenceEqual(target.DMinPerChannel) ||
            !b.DMaxPerChannel.SequenceEqual(target.DMaxPerChannel) || !b.ChromaChannelScale.SequenceEqual(target.ChromaChannelScale) ||
            b.UseC41Crosstalk != target.UseC41Crosstalk || b.SprocketEnabled != target.SprocketEnabled ||
            (b.SprocketThreshold ?? .9) != (target.SprocketThreshold ?? .9);
    }

    // Layer 2 belongs to the destination roll and must never travel on a frame clipboard.
    private void BakeSystemProfile(FrameParams p)
    {
        p.InputPrimaries = (double[,]?)_filmSystemProfile?.InputPrimaries.Clone();
        p.InputWhitePoint = (double[]?)_filmSystemProfile?.InputWhitePoint.Clone();
        p.SystemDensityMatrix = (double[,]?)_filmSystemProfile?.DensityChromaMatrix?.Clone();
    }

    public void ApplyFilmSystemProfile(FilmSystemProfile? profile)
        => TryApplyFilmSystemProfile(profile, unlockIfLocked: false);

    public bool TryApplyFilmSystemProfile(FilmSystemProfile? profile, bool unlockIfLocked = false)
    {
        profile?.Validate();
        if (_filmSystemProfile == profile) return true;
        if (CalibrationLocked && !unlockIfLocked)
        {
            CanMutateCalibration();
            return false;
        }
        CommitUndo();
        CancelRollAnalysis();
        _rollCalibration.CalibrationLocked = false;
        _filmSystemProfile = profile;
        foreach (var frame in Frames) BakeSystemProfile(frame.Params);
        ClearGreyCard();
        InvalidateOpticalCalibration(); // Also schedules the new preview.
        RebuildThumbnails();
        MarkEdit();
        CommitUndo();
        NotifyCalibrationState();
        NotifyCalibrationInfo();
        return true;
    }

    /// <summary>Copy only the enabled groups, preserving dormant workflow settings.</summary>
    private void CopyGroups(FrameParams s, FrameParams d, bool cal, bool scene)
    {
        if (cal)
        {
            // 片基与两端一起走，没有单独的「白平衡」开关。两端端点就是白平衡（通道间差即
            // 色偏），而它们又是相对片基测的密度——分成两个开关就必然出现「只勾一个」的
            // 半套标定：换了片基却不换端点，等于让目标帧拿一把新尺子去量旧刻度。
            if (Sync.CalFilmBase)
            {
                d.TBase = (double[])s.TBase.Clone();
                d.DMinPerChannel = (double[])s.DMinPerChannel.Clone();
                d.PositiveCalibrated = s.PositiveCalibrated;
                d.PositiveWhiteReferenceSet = s.PositiveWhiteReferenceSet;
                d.PositiveBlackReferenceSet = s.PositiveBlackReferenceSet;
                d.DMaxPerChannel = (double[])s.DMaxPerChannel.Clone();
            }
            if (Sync.CalChroma) { d.ChromaChannelScale = (double[])s.ChromaChannelScale.Clone(); }
            if (CanChooseRenderWorkflow && Sync.CalChroma) d.UseC41Crosstalk = s.UseC41Crosstalk;
            if (Sync.CalLens) { d.LensCorrectionDiagnostic = s.LensCorrectionDiagnostic; d.EmbeddedLens = s.EmbeddedLens?.Copy(); d.LensCorrectionOrigin = s.LensCorrectionOrigin; d.LensCorrectionHasVignette = s.LensCorrectionHasVignette; d.DistortionK1 = s.DistortionK1; d.VignetteAmount = s.VignetteAmount; d.VignetteFalloff = s.VignetteFalloff; d.LccFlatField = s.LccFlatField; d.Lensfun = s.Lensfun; d.LensfunEnabled = s.LensfunEnabled; }
            d.OutputIntent = s.OutputIntent;   // intent is roll-uniform
        }
        if (scene)
        {
            if (SyncDiPrintGrade)
            {
                d.PrintExposureEv = s.PrintExposureEv;
                d.PrinterLights = (double[])s.PrinterLights.Clone();
                d.PrintContrast = s.PrintContrast;
            }
            if (IsDarkroomWorkflow)
            {
                if (Sync.DarkroomPaper) CopyPaper(s.DarkroomSettings, d.DarkroomSettings);
                if (Sync.DarkroomEnlarger)
                {
                    d.DarkroomSettings.EnlargerLogExposure = [.. s.DarkroomSettings.EnlargerLogExposure];
                    d.DarkroomSettings.PrePaperContrast = s.DarkroomSettings.PrePaperContrast;
                }
            }
            if (IsCinemaDiWorkflow && Sync.DiPrintLut)
            {
                CopyBranch(s.CinemaDiSettings, d.CinemaDiSettings);
            }
            if (ShowStandardFinish && Sync.SceneWb) d.WbGains = [.. s.WbGains];
            if (ShowStandardFinish && Sync.SceneExposure) d.ExposureEv = s.ExposureEv;
            if (Sync.SceneTone)
            {
                d.BlackPoint = s.BlackPoint; d.WhitePoint = s.WhitePoint;
                if (ShowStandardFinish) d.Contrast = s.Contrast;
                if (IsModernWorkflow) d.Vibrance = s.Vibrance;
                if (ShowStandardFinish && IsColourRoll)
                {
                    d.ColorBalanceShadows = [.. s.ColorBalanceShadows];
                    d.ColorBalanceMidtones = [.. s.ColorBalanceMidtones];
                    d.ColorBalanceHighlights = [.. s.ColorBalanceHighlights];
                }
                if (IsCinemaDiWorkflow && IsColourRoll)
                {
                    var sourceFinish = s.ActiveFinish;
                    var targetFinish = d.ActiveFinish;
                    targetFinish.ColorBalanceShadows = [.. sourceFinish.ColorBalanceShadows];
                    targetFinish.ColorBalanceMidtones = [.. sourceFinish.ColorBalanceMidtones];
                    targetFinish.ColorBalanceHighlights = [.. sourceFinish.ColorBalanceHighlights];
                }
                d.Highlights = s.Highlights; d.Shadows = s.Shadows; d.Saturation = s.Saturation;
            }
            if (Sync.SceneCurves)
            {
                d.CurvePointsM = new List<(double, double)>(s.CurvePointsM);
                d.CurvePointsR = new List<(double, double)>(s.CurvePointsR);
                d.CurvePointsG = new List<(double, double)>(s.CurvePointsG);
                d.CurvePointsB = new List<(double, double)>(s.CurvePointsB);
                d.CurvePreserveHue = s.CurvePreserveHue;
                // Travels WITH the points — the flag says how to read them, so copying one
                // without the other would re-anchor the curve on the receiving frames.
                d.CurveHasEndpoints = s.CurveHasEndpoints;
            }
        }
    }

    /// <summary>
    /// The source frame's crop, expressed against the TARGET frame's own negative.
    ///
    /// The algebra is <see cref="CropRebase"/>'s; what this adds is the orientation round trip.
    /// The cells are FILE-space rects while the crop is stored ORIENTED, so this takes the same
    /// three steps <see cref="ForRegion"/> does: down to file space, across, back out to the
    /// TARGET's orientation — which may differ from the source's, and by this point in
    /// <see cref="CopyGroups"/> is already whatever the sync left it.
    /// </summary>
    private static (double X, double Y, double W, double H)? RebaseCrop(FrameParams s, FrameParams d)
    {
        if (s.CropRect is not { } rect) return null;   // "no crop" travels as-is
        return OrientRect(CropRebase.Rebase(UnorientRect(rect, s)!.Value, s.SplitCell, d.SplitCell), d);
    }

}
