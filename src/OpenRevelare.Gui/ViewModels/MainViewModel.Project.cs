using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui.Interop;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

/// <summary>
/// <see cref="MainViewModel"/> —— 工程存取（.ncproj）。
///
/// 拆分自 MainViewModel.cs，见该文件顶部关于拆分理由的说明。此处只有工程文件的读写：
/// schema 与 Python 版兼容，所以这一块的任何改动都要考虑「旧工程还读不读得回来」。
/// </summary>
public partial class MainViewModel
{
    public bool UsesLegacyColorPipeline =>
        _colorPipelineVersion == ColorPipelineVersion.LegacyV1;

    public ColorPipelineVersion CurrentPipelineVersion => _colorPipelineVersion;
    public bool CanMigrateToDiV3 =>
        _colorPipelineVersion is ColorPipelineVersion.LegacyV1 or ColorPipelineVersion.ManagedV2;

    private bool _legacyNoticeDismissed;

    /// <summary>
    /// The banner is informational, so it must be closable — it was the ONLY notice in the window
    /// that was not. A user who deliberately keeps old rolls on v1 (which D-013 exists to let them
    /// do) had this bar occupying the top of the preview for the life of the project, with no way
    /// to acknowledge it. Dismissal is per roll and per session, exactly like
    /// <see cref="ShowTiffInputNotice"/>: reopening the roll offers the migration again, so
    /// closing it forfeits nothing.
    /// </summary>
    public bool ShowLegacyColorPipelineNotice =>
        CanMigrateToDiV3 && !_legacyNoticeDismissed;

    public void DismissLegacyColorPipelineNotice()
    {
        if (_legacyNoticeDismissed) return;
        _legacyNoticeDismissed = true;
        OnPropertyChanged(nameof(ShowLegacyColorPipelineNotice));
    }

    public string MigrationDialogText => !CanMigrateToDiV3 ? "" :
        (UsesLegacyColorPipeline
            ? Loc.T("从 v1 迁移到 DI v3 会修正 TIFF 和印片 LUT 的 ICC 转换，并让第 2 阶段在目标编码中处理曲线、保留浮点余量。")
            : Loc.T("从 v2 迁移到 DI v3 会改变负片的渲染方式。不迁移时，工程继续保留 v2 的观感。"))
        + "\n\n" + Loc.T("迁移后，使用 LUT 或印片调光的负片卷进入「电影 DI」，其余负片卷进入「标准」。切换时保留设置。两种方式均可导出不含 ICC 的 Cineon 对数浮点 TIFF。")
        + "\n\n" + Loc.T("画面和导出可能变化。保存后不会自动回退，建议先另存工程副本。");

    public string LegacyColorPipelineNotice => !CanMigrateToDiV3 ? "" : UsesLegacyColorPipeline
        ? Loc.T("此工程保留 v1 观感。迁移到 DI v3 可修正 ICC 和第 2 阶段处理，并启用印片调光。")
        : Loc.T("此工程保留 v2 观感。迁移到 DI v3 可启用标准 Cineon 印片调光和单调 HDR 影调。");

    public string ColorPipelineDiagnostic =>
        (_colorPipelineVersion == ColorPipelineVersion.LegacyV1
            ? "LegacyV1 (explicit compatibility)"
            : _colorPipelineVersion == ColorPipelineVersion.DiV3
                ? IsPositiveFilm ? "DiV3 (positive)" : IsCinemaDiWorkflow ? "DiV3 (cinema DI)"
                : IsDarkroomWorkflow ? "DiV3 (darkroom SDR)" : "DiV3 (native optical)"
            : "ManagedV2 (exact ICC)") + $" · TIFF input={DescribeTiffInput()}";

    /// <summary>
    /// "Unspecified" is an implementation word for "the user set no override", which is the normal
    /// state now that files are read rather than interrogated. The diagnostic says what actually
    /// happened instead, including the evidence when detection has run.
    /// </summary>
    private string DescribeTiffInput()
    {
        if (_tiffInputAssumption != TiffInputAssumption.Unspecified)
            return _tiffInputAssumption.ToString();
        return _tiffInputDetection is { } detection
            ? $"auto({detection.Evidence} -> {detection.Assumption})"
            : "auto";
    }

    /// <summary>Detection for the open roll, refreshed whenever the roll or the override changes.</summary>
    private TiffInputDetection? _tiffInputDetection;

    private bool _tiffInputNoticeDismissed;

    /// <summary>
    /// Shown only when detection had to fall back on convention — that is, when the answer was NOT
    /// read out of the file. A file that declared itself needs no prompt, and nagging about those
    /// would train the user to dismiss the one case that matters.
    /// </summary>
    public bool ShowTiffInputNotice =>
        _colorPipelineVersion is ColorPipelineVersion.ManagedV2 or ColorPipelineVersion.DiV3
        && _tiffInputAssumption == TiffInputAssumption.Unspecified
        && _tiffInputDetection is { IsConclusive: false }
        && !_tiffInputNoticeDismissed;

    public string TiffInputNoticeText => _tiffInputDetection is { } detection
        ? Loc.F($"这卷 TIFF 没有可用的色彩声明，已按 sRGB 处理。{detection.Diagnostic}。看着不对就改为线性。")
        : string.Empty;

    public void DismissTiffInputNotice()
    {
        if (_tiffInputNoticeDismissed) return;
        _tiffInputNoticeDismissed = true;
        OnPropertyChanged(nameof(ShowTiffInputNotice));
    }

    /// <summary>
    /// Re-reads the open roll's first frame and republishes the notice. Cheap: one file open for
    /// tags only, no pixels. RAW rolls and legacy projects short-circuit to no detection at all.
    /// </summary>
    private void RefreshTiffInputDetection()
    {
        TiffInputDetection? detection = null;
        if (_colorPipelineVersion is ColorPipelineVersion.ManagedV2 or ColorPipelineVersion.DiV3
            && _tiffInputAssumption == TiffInputAssumption.Unspecified)
        {
            string? path = Frames
                .FirstOrDefault(frame => !frame.IsVirtual && !RasterInput.IsPhoto(frame.Path) && !RawDecode.IsRawExtension(frame.Path))
                ?.Path;
            if (path is not null && File.Exists(path))
                detection = TiffInputDetector.Detect(path);
        }

        _tiffInputDetection = detection;
        OnPropertyChanged(nameof(ShowTiffInputNotice));
        OnPropertyChanged(nameof(TiffInputNoticeText));
        OnPropertyChanged(nameof(ColorPipelineDiagnostic));
    }

    /// <summary>
    /// Applies a roll-level override after the fact — the correction path that replaces the old
    /// upfront question. The user is deciding here with the picture in front of them, which is the
    /// only point at which "linear or sRGB" is answerable by looking.
    /// </summary>
    public async Task SetTiffInputAssumptionAsync(TiffInputAssumption assumption)
    {
        if (assumption is not (TiffInputAssumption.Linear or TiffInputAssumption.Srgb))
            throw new ArgumentOutOfRangeException(nameof(assumption), assumption, null);
        if (_tiffInputAssumption == assumption) return;

        CommitLiveParams(CurrentFrame);
        SetTiffInputAssumption(assumption);
        _tiffInputNoticeDismissed = false;
        await InvalidateColourStateAndReloadAsync();
        RefreshTiffInputDetection();
        string label = assumption == TiffInputAssumption.Linear ? Loc.T("线性") : "sRGB";
        StatusText = Loc.F($"整卷 TIFF 输入已改为 {label}，全卷已重新解码。");
    }


    private void SetColorPipelineVersion(ColorPipelineVersion value)
    {
        if (_colorPipelineVersion == value) return;
        _colorPipelineVersion = value;
        OnPropertyChanged(nameof(CurrentPipelineVersion));
        OnPropertyChanged(nameof(CanMigrateToDiV3));
        OnPropertyChanged(nameof(MigrationDialogText));
        NotifyDiControls();
        OnPropertyChanged(nameof(UsesLegacyColorPipeline));
        OnPropertyChanged(nameof(CanChooseHdrPeak));
        NotifyHdrText();
        OnPropertyChanged(nameof(ShowLegacyColorPipelineNotice));
        OnPropertyChanged(nameof(LegacyColorPipelineNotice));
    }

    private void SetTiffInputAssumption(TiffInputAssumption value)
    {
        if (!Enum.IsDefined(value))
            throw new ArgumentOutOfRangeException(nameof(value), value, null);
        if (_tiffInputAssumption == value) return;
        _tiffInputAssumption = value;
        OnPropertyChanged(nameof(ColorPipelineDiagnostic));
    }

    /// <summary>
    /// Explicit L2 opt-in migration. The old project is never changed by load/save alone; this
    /// interaction invalidates every decode/render cache whose meaning depends on the pipeline
    /// version, then re-decodes the current frame before publishing v2 pixels.
    /// </summary>
    public async Task MigrateColorPipelineToV2Async()
    {
        if (!UsesLegacyColorPipeline) return;

        CommitLiveParams(CurrentFrame);
        Project.Data migration = BuildProjectData();
        Project.MigrateColorPipelineToV2(migration);

        SetColorPipelineVersion(migration.ColorPipelineVersion);
        await InvalidateColourStateAndReloadAsync();
        RefreshTiffInputDetection();
        StatusText = Loc.T("已迁移到色彩管理版（v2）；工程将以新版本保存，外观变化不会自动回退。");
    }

    public async Task MigrateColorPipelineToV3Async()
    {
        if (!CanMigrateToDiV3) return;

        CommitLiveParams(CurrentFrame);
        Project.Data migration = BuildProjectData();
        Project.MigrateColorPipelineToV3(migration);
        _renderWorkflow = migration.Frames.FirstOrDefault()?.Params.RenderWorkflow ?? RenderWorkflowMode.Native;
        _rollCalibration = migration.Meta.RollCalibration?.Clone() ?? new()
        { Baseline = FilmCalibrationSnapshot.From(Frames[0].Params) };
        foreach (RollFrame frame in Frames) frame.Params.RenderWorkflow = _renderWorkflow;
        SetColorPipelineVersion(migration.ColorPipelineVersion);
        // A missing v1 override now means auto-detect, just as it will on reopening the v3 file.
        SetTiffInputAssumption(TiffInputAssumptionPolicy.FromPersistedLinearFlag(
            migration.Meta.TiffIsLinear, migration.ColorPipelineVersion));
        await InvalidateColourStateAndReloadAsync();
        RefreshTiffInputDetection();
        StatusText = Loc.T("已迁移到 DI 管线（v3），工程将以 v3 保存。");
    }

    /// <summary>
    /// Drops every decoded artefact whose meaning depends on the colour admission, then re-decodes
    /// the current frame and restarts the roll's background work. Shared by the pipeline migration
    /// and by a roll-level TIFF input change: both invalidate exactly the same things, and letting
    /// them drift apart would leave one of the two showing pixels from the previous admission.
    /// </summary>
    private async Task InvalidateColourStateAndReloadAsync()
    {
        _renderCts?.Cancel();
        _thumbnails.CancelPasses();
        _patchCts?.Cancel();
        _switchToken++;
        ClearSharpPatch();

        ClearPreviewCaches();
        _negativeWb.Clear();
        lock (_decoding) _decoding.Clear();
        ClearZoomSlots();
        _previewWorking = _dragSmall = _dragSource = null;
        _darkroomTools.Cancel();
        _calibrationInfoFramePath = null;
        NotifyCalibrationInfo();
        _previewMargin = null;
        foreach (RollFrame frame in Frames) ClearThumbnail(frame);
        PreviewImage = null;
        HasImage = false;
        MarkRollDirty();

        RollFrame? current = CurrentFrame;
        if (current is not null)
            await SwitchFrameAsync(current);

        RestartThumbnails();
        StartRollWarmUp();
    }

    // ── Project save / load (.ncproj, schema-compatible with Python) ────────────
    /// <summary>Write a COPY of the roll to an arbitrary path (「另存工程副本」). The open roll
    /// keeps autosaving to its own project file — this is for handing a roll to someone else or
    /// parking a variant, not for saving your work.</summary>
    public async Task<bool> SaveProjectAsync(string path)
    {
        if (Frames.Count == 0) return false;
        // The copy picker can be pointed at the open project's own path. In that case use the
        // guarded autosave, otherwise a stale editor could bypass the conflict check.
        if (ProjectSession.IsSameProjectPath(_roll?.ProjectPath, path))
            return await FlushRollAsync();
        Project.Data data = BuildProjectData();
        try
        {
            await _projectSession.SaveCopyAsync(path, data);
            RememberSourceFingerprints(data);
            StatusText = Loc.T("工程副本已保存：") + Path.GetFileName(path);
            return true;
        }
        catch (Exception ex) { StatusText = Loc.T("工程保存失败：") + ex.Message; return false; }
    }

    /// <summary>Open a .ncproj: recompute roll-level ops from the stored calibration source paths,
    /// rebuild every frame (real + virtual copies) with its saved params, and show the first.</summary>
    public async Task OpenProjectAsync(string path)
    {
        // The outgoing roll's pending edit, before anything is replaced.
        if (!await FlushBeforeSwitchAsync()) return;
        IsBusy = true;
        StatusText = Loc.T("正在打开工程 …");
        Project.Data data;
        string loadedRevision;
        try { (data, loadedRevision) = await _projectSession.LoadWithRevisionAsync(path); }
        catch (Exception ex) { StatusText = Loc.T("打开工程失败：") + ex.Message; IsBusy = false; return; }
        if (data.Frames.Count == 0) { StatusText = Loc.T("工程为空"); IsBusy = false; return; }
        InferLegacySplitCells(data.Frames);

        // Keep every incoming colour/calibration value local until all potentially long-running
        // preparation is over. The roll currently on screen remains editable while the busy
        // indicator is up; installing these values early would let its autosave serialize the
        // new project's semantics into the old project's file.
        ColorPipelineVersion incomingPipelineVersion = data.ColorPipelineVersion;
        TiffInputAssumption incomingTiffInputAssumption =
            TiffInputAssumptionPolicy.FromPersistedLinearFlag(
                data.Meta.TiffIsLinear, incomingPipelineVersion);
        string? incomingCalSourceDir = data.Meta.CalSourcePath;
        string[]? incomingCalRgbPaths = data.Meta.CalRgbPaths is { } r && r.ContainsKey("R")
            ? new[] { r["R"], r.GetValueOrDefault("G", ""), r.GetValueOrDefault("B", "") }
            : null;
        string? incomingLccSourcePath = data.Meta.LccPath;
        bool incomingLccEnabled = data.Meta.LccEnabled ?? data.Frames[0].LccEnabled
            ?? !string.IsNullOrEmpty(incomingLccSourcePath);

        // Before anything reads pixels: the negatives may have moved since this was saved.
        bool relinked = await RelinkIfMissingAsync(data);

        // Recompute the roll-level ops (never stored in the file) from their source paths.
        double[,]? dm = null, cm = null; ImageBuffer? lcc = null;
        string? calibrationWarning = null, lccWarning = null;
        var contentPaths = data.Frames.Where(f => !f.IsVirtual).Select(f => f.SourcePath).ToList();
        await Task.Run(() =>
        {
            try
            {
                if (!string.IsNullOrEmpty(incomingLccSourcePath)
                    && File.Exists(incomingLccSourcePath))
                {
                    ReportBackground(Loc.T("载入平场校正 …"));
                    lcc = LoadLccField(
                        incomingLccSourcePath, incomingPipelineVersion, incomingTiffInputAssumption,
                        contentPaths.Count > 0 && RawDecode.IsRawExtension(contentPaths[0]), data.Meta.CaptureWorkflow);
                }
                else if (!string.IsNullOrEmpty(incomingLccSourcePath))
                    lccWarning = Loc.T("参考文件缺失：") + incomingLccSourcePath;
            }
            catch (Exception ex)
            {
                lcc = null;
                lccWarning = ex.Message;
            }

            try
            {
                string[]? rgb = incomingCalRgbPaths is { Length: 3 } p && p.All(File.Exists)
                    ? incomingCalRgbPaths
                    : null;
                if (rgb is null
                    && !string.IsNullOrEmpty(incomingCalSourceDir)
                    && Directory.Exists(incomingCalSourceDir))
                {
                    var (rp, gp, bp) = DecoupleCalibration.FindRgbCalFiles(incomingCalSourceDir);
                    rgb = new[] { rp, gp, bp };
                    incomingCalRgbPaths = rgb;
                }
                if (data.Meta.SourcePath == "A" && rgb is null)
                    calibrationWarning = Loc.T("RGB 校正参考缺失，请重新定位参考后重新打开工程。");
                if (data.Meta.SourcePath == "A" && rgb is not null)
                    (dm, cm) = CalibratePathA(
                        rgb,
                        contentPaths,
                        incomingPipelineVersion,
                        incomingTiffInputAssumption,
                        cachePreviews: false,
                        incomingLccEnabled ? lcc : null,
                        lensfun: data.Frames.FirstOrDefault()?.Params is { LensfunEnabled: true } first ? first.Lensfun : null);
            }
            catch (Exception ex)
            {
                dm = null; cm = null;
                calibrationWarning = ex.Message;
            }

            finally { ReportBackground(""); }
        });

        // Relink/calibration can leave the dialog up for a long time. Capture any edits made to
        // the outgoing roll during that interval while all of its own state is still installed.
        if (!await FlushBeforeSwitchAsync()) { IsBusy = false; return; }

        _thumbnails.CancelPasses();
        CancelRollAnalysis();
        ClearPreviewCaches(); _negativeWb.Clear(); ClearZoomSlots();
        lock (_decoding) _decoding.Clear();

        // Detach from the outgoing roll BEFORE its state is replaced — same reason as in
        // LoadRollAsync. Assigning the notes below fires Notes.PropertyChanged → MarkRollDirty,
        // which would dirty the roll being LEFT and then carry that flag into the one being
        // opened, so that merely looking at an old roll rewrote its .ncproj and bumped its
        // 修改时间. Opening is not an edit; the relink above is the only change a load can make.
        Observe(PreviewObservationMode.Normal);
        _roll = null;
        _autoSave.Discard();
        _projectSession.Reset();

        SetColorPipelineVersion(incomingPipelineVersion);
        _loadedFormatVersion = data.LoadedFormatVersion;
        _useRelativeProjectPaths = data.UseRelativePaths;
        SetTiffInputAssumption(incomingTiffInputAssumption);
        _captureWorkflow = data.Meta.CaptureWorkflow;
        _filmSystemProfile = data.Meta.FilmSystemProfile;
        // 旧模型的工程载入后画面会变——面板顶部据此提示重跑标定。
        _legacyCalibration = data.NeedsRecalibration;
        NeedsRecalibration = data.NeedsRecalibration || data.Meta.OpticalCalibrationStale;
        OnPropertyChanged(nameof(RecalibrationNoticeText));
        _calSourceDir = incomingCalSourceDir;
        _declaredPathA = data.Meta.SourcePath == "A";
        _calRgbPaths = incomingCalRgbPaths;
        _lccSourcePath = incomingLccSourcePath;
        _decoupleMatrix = dm; _decoupleChromaMatrix = cm;
        if (lcc is not null) { _lccFlatField = lcc; LccAvailable = true; LccStatus = Loc.T("已载入平场（工程）"); }
        else
        {
            _lccFlatField = null; LccAvailable = false;
            LccStatus = lccWarning is null
                ? Loc.T("未载入平场校正")
                : Loc.T("平场载入失败：") + lccWarning;
        }

        // Roll notes.
        Notes.CameraBody = data.Meta.CameraBody; Notes.FilmStock = data.Meta.FilmStock;
        Notes.FilmIso = data.Meta.FilmIso; Notes.RollNumber = data.Meta.RollNumber;
        Notes.DevLab = data.Meta.DevLab; Notes.DevProcess = data.Meta.DevProcess;
        Notes.DevDate = data.Meta.DevDate; Notes.Location = data.Meta.Location;
        Notes.RollNote = data.Meta.RollNote; Notes.Format = data.Meta.Format;

        // Rebuild under the incoming colour state. Preparation deliberately did not populate
        // shared caches, so no outgoing decode can be mistaken for one of these frames.
        _prevFrame = null;
        // Same guard LoadRollAsync raises, and for the same reason: rebuilding Frames pushes the
        // strip's two-way SelectedItem binding back into CurrentFrame, re-entering
        // OnCurrentFrameChanged while the controls still hold the OUTGOING roll's state. Clearing
        // _prevFrame is not enough — the binding's own null-then-reselect sets it again, and the
        // reselect's fold then stamps the incoming frame 1 with the old roll's _cropRect (null on
        // an ordinary roll). On a reopened SPLIT scan that is frame 1's pre-crop, erased before it
        // is ever applied. This flag is the half of the guard that covers it (see CommitLiveParams).
        _paramsLoaded = false;
        _pendingSprocketPrompt = false;
        _history.Clear();
        ClearThumbnails();
        ClearGreyCard();   // and its grey card — a measurement of that roll under that light
        FilmBaseText = "";
        HighlightConfidenceText = "";
        _calibrationDiagnosticsRollWide = false;
        _rollBaseCalibration = null;
        _rollHighlightCalibration = null;
        _rollUsedFallbackHighlight = false;
        if (data.Meta.BaseCalibration is { } savedBase)
        {
            UpdateCalibrationConfidence(
                savedBase, data.Meta.HighlightCalibration, data.Meta.UsedFallbackHighlight,
                monochromeOverride: data.Frames.Count > 0 && data.Frames[0].Params.Monochrome);
        }
        else if (data.Meta.HighlightCalibration is not null || data.Meta.UsedFallbackHighlight)
        {
            _calibrationDiagnosticsRollWide = true;
            UpdateHighlightConfidence(
                data.Meta.HighlightCalibration, data.Meta.UsedFallbackHighlight);
        }
        // Rebuild under the reorder guard so the strip's SelectedItem binding cannot decode
        // frame 1 before the new roll is installed. Reset the selection before explicitly
        // switching to frame 1 in case the ListBox already selected it during the rebuild.
        _reordering = true;
        try
        {
            // Reopening is an explicit reload of external colour references. A normal frame
            // switch never does this: it must keep the last admitted LUT until the user acts.
            foreach (string lut in data.Frames.SelectMany(f => new[] { f.Params.PrintLut, f.Params.CinemaDiSettings.DigitalCreativeLut }).Distinct())
                if (!string.IsNullOrEmpty(lut) && !PrintLuts.IsBuiltin(lut)) PrintLuts.Forget(lut);
            Frames.Clear();
            _renderWorkflow = data.Meta.RollWorkflow ?? data.Frames[0].Params.RenderWorkflow;
            bool isolated = incomingPipelineVersion == ColorPipelineVersion.DiV3 && !data.Frames[0].Params.IsPositiveFilm;
            var first = data.Frames.FirstOrDefault(f => f.CalibrationOverride is null && f.Params.CalibrationOverride is null);
            _rollCalibration = !isolated ? new() : data.Meta.RollCalibration?.Clone() ?? new()
            { Baseline = FilmCalibrationSnapshot.From((first ?? data.Frames[0]).Params) };
            foreach (Project.Frame pf in data.Frames)
            {
                FrameParams fp = pf.Params;
                if (isolated)
                {
                    fp.RenderWorkflow = _renderWorkflow;
                    fp.CalibrationOverride = pf.CalibrationOverride?.Clone() ?? fp.CalibrationOverride?.Clone();
                    if (fp.CalibrationOverride != null || data.Meta.RollCalibration != null)
                        Project.ResolveEffectiveCalibration(data.Meta, pf).ApplyTo(fp);
                    else if (DiffersFromBaseline(fp))
                        fp.CalibrationOverride = Rescue(fp, "pre_baseline");
                }
                if (_filmSystemProfile != null) BakeSystemProfile(fp);
                fp.DecoupleMatrix = dm; fp.DecoupleMode = DecoupleMode.Linear; fp.DecoupleChromaMatrix = cm;
                fp.LccFlatField = incomingLccEnabled ? lcc : null;
                Frames.Add(new RollFrame(pf.SourcePath, pf.IsVirtual, pf.PhysicalFrameId)
                    { Params = fp, SourceFingerprint = pf.SourceFingerprint });
            }
            CurrentFrame = null;   // so the assignment below is a real change, not a no-op
        }
        finally { _reordering = false; }
        LccEnabled = incomingLccEnabled;
        NotifyCalibrationInfo();
        IsBusy = false;
        CurrentFrame = Frames[0];   // triggers SwitchFrameAsync → decode + LoadParams + render

        // Autosave now tracks THIS project file. Adopted after the frames are in place so the
        // entry's frame count is the real one.
        AdoptProject(path);
        bool recoveredBatch = RestoreBatchJob(path);
        _projectSession.AdoptLoaded(loadedRevision, File.GetLastWriteTime(path));
        NotifyProjectDependencies();
        if (relinked) MarkRollDirty();   // the repaired paths, written back on the next idle pause

        // Opening a DIFFERENT project must offer its own migration again — the dismissal is about
        // one roll, not about the session. (This is the path a legacy project actually arrives by;
        // LoadRollAsync only ever creates DiV3 rolls, which have no banner to dismiss.)
        _legacyNoticeDismissed = false;
        OnPropertyChanged(nameof(ShowLegacyColorPipelineNotice));

        RefreshTiffInputDetection();
        StatusText = Loc.F($"工程已打开：{Path.GetFileName(path)}（{Frames.Count} 帧）");
        if (recoveredBatch)
            StatusText += LastBatchExportJob?.RecoveryBlockedReason.Length > 0
                ? Loc.T(" · 上次批量导出需检查（文件 → 查看上次批量导出结果）")
                : Loc.T(" · 上次批量导出可查看或重试（文件 → 查看上次批量导出结果）");
        if (calibrationWarning is not null)
            StatusText += Loc.T(" · Path A 标定重算失败，已按无解耦打开：") + calibrationWarning;
        if (lccWarning is not null)
            StatusText += Loc.T(" · LCC 未应用：") + lccWarning;
        StartRollWarmUp();
        ReleaseBulkBuffers();   // the calibration/import full-res decodes are dead; uncommit them
        await Task.CompletedTask;
    }

    /// <summary>Open a roll from the import dialog: compute Path-A decouple + LCC (roll-level), then load.</summary>
    public Task LoadRollWithConfigAsync(ImportConfig cfg)
        => RunImportStageAsync(() => LoadRollWithConfigCoreAsync(cfg));

    private async Task LoadRollWithConfigCoreAsync(ImportConfig cfg)
    {
        if (cfg.Paths.Count == 0) return;
        cfg.FilmSystemProfile?.Validate();

        // No admission gate here any more. A TIFF that carries no usable ICC is resolved by
        // TiffInputDetector from the colorimetry the file itself declares, and only falls back to a
        // labelled convention when it declares none. Demanding an upfront Linear/sRGB answer taxed
        // every import to cover a minority of files, and asked at the one moment the user cannot
        // judge it — before a single pixel is on screen. cfg.TiffInputAssumption still carries an
        // explicit override when the user set one; the roll can also be re-decided afterwards.

        // Save the outgoing roll while all of its own colour state is still installed. The
        // incoming assumption is adopted only after preparation succeeds, so a bad calibration
        // file cannot alter either the saved project or the live caches of the roll on screen.
        if (!await FlushBeforeSwitchAsync()) return;
        IsBusy = true;
        StatusText = Loc.T("正在准备导入 …");

        double[,]? dm = null, cm = null;
        ImageBuffer? lccField = null; string lccName = "";
        string[]? calRgb = null;
        var preparedPreviews = new List<(string Path, WorkingFrame Working, int Width, int Height, SourceStamp Stamp)>();
        try
        {
            await Task.Run(() =>
            {
                if (cfg.LccEnabled && !string.IsNullOrWhiteSpace(cfg.LccPath))
                {
                    ReportBackground(Loc.T("载入平场校正 …"));
                    lccField = LoadLccField(
                        cfg.LccPath, NewRollPipeline, cfg.TiffInputAssumption,
                        RawDecode.IsRawExtension(cfg.Paths[0]), cfg.CaptureWorkflow);
                    lccName = Path.GetFileName(cfg.LccPath);
                }
                if (cfg.PathA && !cfg.IsPositiveFilm && (cfg.CalRgbPaths is { Length: 3 } || !string.IsNullOrWhiteSpace(cfg.CalDir)))
                {
                    ReportBackground(Loc.T("识别 R/G/B 校正图 …"));
                    bool identifyFromMeans = false;
                    if (cfg.CalRgbPaths is { Length: 3 } registered) calRgb = registered.ToArray();
                    else
                    {
                        string[] candidates = Directory.EnumerateFiles(cfg.CalDir!)
                            .Where(RawDecode.IsRawExtension).OrderBy(path => path, StringComparer.Ordinal).ToArray();
                        identifyFromMeans = candidates.Length == 3;
                        if (identifyFromMeans) calRgb = candidates;
                        else
                        {
                            var (rp, gp, bp) = DecoupleCalibration.FindRgbCalFiles(cfg.CalDir!);
                            calRgb = [rp, gp, bp];
                        }
                    }

                    (dm, cm) = CalibratePathA(
                        calRgb,
                        cfg.Paths,
                        NewRollPipeline,
                        cfg.TiffInputAssumption,
                        cachePreviews: false,
                        lccField,
                        previewReady: (path, working, width, height, stamp) =>
                        {
                            lock (preparedPreviews) preparedPreviews.Add((path, working, width, height, stamp));
                        },
                        identifyRgbFromMeans: identifyFromMeans,
                        lensfun: cfg.LensfunEnabled ? cfg.Lensfun : null, autoLens: true);
                }
                ReportBackground("");
            });
        }
        catch (Exception ex)
        {
            StatusText = Loc.T("导入准备失败：") + ex.Message;
            ReportBackground(""); IsBusy = false; return;
        }

        // Preparation may be long and the busy indicator does not lock the old roll's controls.
        // Flush once more while its pipeline/assumption are still installed, so edits made during
        // calibration cannot be lost when adoption detaches it below.
        if (!await FlushBeforeSwitchAsync()) { ReportBackground(""); IsBusy = false; return; }

        // Preparation was side-effect free. From this point onward the incoming roll is being
        // adopted, so retire every cache whose pixels were decoded under the outgoing contract.
        ClearPreviewCaches(); _negativeWb.Clear(); ClearZoomSlots();
        lock (_decoding) _decoding.Clear();

        // Retain calibration SOURCE paths so a saved .ncproj can recompute matrices on load.
        _calSourceDir = cfg.PathA && !cfg.IsPositiveFilm ? cfg.CalDir : null;
        _captureWorkflow = cfg.CaptureWorkflow;
        _filmSystemProfile = cfg.FilmSystemProfile;
        _declaredPathA = cfg.PathA && !cfg.IsPositiveFilm;
        _calRgbPaths = calRgb;
        _lccSourcePath = (cfg.LccEnabled && !string.IsNullOrWhiteSpace(cfg.LccPath)) ? cfg.LccPath : null;

        // Set roll-level ops BEFORE loading so the sprocket estimate + auto film-base (which run
        // during LoadRollAsync) sample t_base in the DECOUPLED domain and the first render decouples.
        // The auto-inversion choice rides along for the same reason: PrepareImportedRollAsync acts on it
        // partway through the load.
        _cfgAutoInvert = cfg.AutoInvert && !cfg.IsPositiveFilm;
        _decoupleMatrix = dm; _decoupleChromaMatrix = cm;
        _lccFlatField = lccField;
        LccAvailable = lccField is not null;
        // Must be settled BEFORE LoadRollAsync: import-time auto inversion runs inside that call
        // and Stage1Source follows this switch. Explicitly writing false also prevents the prior
        // roll's LCC from leaking into an incoming config that has no flat field.
        bool wasConfigLoad = _configLoad;
        _configLoad = true;  // adopting incoming optical state is not an edit to the outgoing roll
        try
        {
            LccEnabled = lccField is not null;
            AdoptLensfun(cfg.Lensfun, cfg.LensfunEnabled);
        }
        finally { _configLoad = wasConfigLoad; }
        NotifyCalibrationInfo();
        LccStatus = lccField is not null
            ? Loc.T("已载入平场：") + lccName
            : Loc.T("未载入平场校正");
        SetTiffInputAssumption(cfg.TiffInputAssumption);
        // Preparation must not populate the OUTGOING roll's live cache. Adopt its decoded
        // samples only after success and cache retirement, so the first view/warm-up/analysis
        // can reuse them instead of decoding up to six 80+ MP RAW files again.
        long preparedGeneration = _previews.Generation;
        foreach (var prepared in preparedPreviews)
        {
            prepared.Stamp.RequireCurrent();
            string key = PreviewKey(prepared.Path, null, NewRollPipeline, cfg.TiffInputAssumption);
            DecodedSources.Track(prepared.Working, prepared.Stamp);
            if (_previews.PutIfCurrent(key, prepared.Working, prepared.Width, prepared.Height,
                preparedGeneration, prepared.Stamp))
                CaptureTile(key, prepared.Working, preparedGeneration, prepared.Stamp);
        }
        preparedPreviews.Clear();
        IsBusy = false;

        _configLoad = true;
        try { await LoadRollAsync(cfg.Paths, cfg.IsPositiveFilm, cfg.Monochrome); }
        finally { _configLoad = false; }

        // Detection is not repeated here: LoadRollAsync above owns it for every entry point, and
        // SetTiffInputAssumption ran before the load, so it has already seen this roll's choice.

        // After the load, not before: a new roll resets its notes, which would wipe whatever the
        // import dialog just collected. Blank fields are left alone rather than written through,
        // so an untouched dialog cannot clear anything the roll already had.
        if (cfg.Notes.CameraBody is { Length: > 0 } camera) Notes.CameraBody = camera;
        if (cfg.Notes.FilmStock is { Length: > 0 } film) Notes.FilmStock = film;
        if (cfg.Notes.FilmIso is { Length: > 0 } iso) Notes.FilmIso = iso;
        if (cfg.Notes.RollNumber is { Length: > 0 } rollNumber) Notes.RollNumber = rollNumber;
        if (cfg.Notes.DevLab is { Length: > 0 } lab) Notes.DevLab = lab;
        if (cfg.Notes.DevProcess is { Length: > 0 } process) Notes.DevProcess = process;
        if (cfg.Notes.DevDate is { Length: > 0 } date) Notes.DevDate = date;
        if (cfg.Notes.Location is { Length: > 0 } location) Notes.Location = location;
        if (cfg.Notes.RollNote is { Length: > 0 } note) Notes.RollNote = note;
        if (cfg.Notes.Format is { Length: > 0 } format) Notes.Format = format;

        // Bake into every frame's stored params so export / thumbnails carry them.
        foreach (RollFrame f in Frames)
        {
            // Lens selection was resolved per frame in LoadRollAsync; retain that choice.
            f.Params.DecoupleMatrix = dm;
            f.Params.DecoupleMode = DecoupleMode.Linear;
            f.Params.DecoupleChromaMatrix = cm;
            if (lccField is not null) f.Params.LccFlatField = lccField;
        }
        ScheduleRender();
        RestartThumbnails();
        StatusText = Loc.F($"导入完成（{Frames.Count} 帧") +
                     (dm is not null ? Loc.T("，Path A 分光解耦") : "") + (lccField is not null ? Loc.T("，LCC 平场") : "") + "）";
    }

    /// <summary>
    /// Path A calibration: the decouple matrix plus the axis-accurate chroma compensation matrix
    /// (port of Python's compute_matrix_from_paths + _measure_chroma_amp).
    ///
    /// Returns the MATRIX and not a chroma_amp triple, though DecoupleCalibration can measure
    /// both and the CLI prints both. They are alternatives, not layers: Inversion multiplies by
    /// the bare chroma_grade whenever a chroma matrix is present and never looks at amp, so a
    /// roll carrying both would silently ignore the amp. The matrix wins because it compensates
    /// per chroma AXIS (it is built from 1/ampYb and 1/ampRg) rather than per RGB channel.
    ///
    /// When LCC is present, its correction is applied before both the calibration ROI reduction
    /// and the content-frame chroma measurement, matching Pipeline's LCC → decouple order. The
    /// calibration images are uniform fields, so dividing their centre means by the flat field's
    /// centre mean is the exact reduction of the same spatial correction under that model.
    ///
    /// This is the longest wait before the first frame can appear, so the two things it needs —
    /// the 3 calibration frames and six evenly spaced content frames — are decoded in ONE parallel
    /// pass rather than as two sequential stages. Only the chroma MEASUREMENT depends on the
    /// matrix; the decodes it feeds on do not.
    ///
    /// Each decode releases its full buffer immediately: the calibration frames collapse to a
    /// centre-ROI mean, and the content frames to a 720 px sample buffer plus a cached preview.
    /// Keeping nine ~288 MB buffers alive at once is what a naive "decode everything first" would
    /// cost; this way the peak is only what is in flight.
    /// </summary>
    private (double[,] Dm, double[,] Cm) CalibratePathA(
        string[] calRgb,
        IReadOnlyList<string> paths,
        ColorPipelineVersion pipelineVersion,
        TiffInputAssumption tiffInputAssumption,
        bool cachePreviews,
        ImageBuffer? lccField = null,
        Action<string, WorkingFrame, int, int, SourceStamp>? previewReady = null,
        bool identifyRgbFromMeans = false,
        LensfunCalibration? lensfun = null, bool autoLens = false)
    {
        int nF = Math.Min(6, paths.Count);
        string[] samplePaths = EvenlySpacedPaths(paths, nF);
        var sourceSnapshot = new SourceSnapshot(calRgb.Concat(samplePaths));
        var roi = new double[3][];                 // calibration ROI means
        var negs = new ImageBuffer[nF];            // content frames at 720, pre-decouple
        double[]? lccCentre = lccField is null ? null : DecoupleCalibration.RoiMean(lccField);
        int done = 0, total = 3 + nF;
        long cacheGeneration = _previews.Generation;

        ReportBackground(Loc.F($"解码校正图与内容帧 0/{total} …"));
        // Same worker count as every other roll-wide pass; ImageIo's gate weighs the three
        // full-quality decodes and the six previews against free memory as they arrive.
        var opts = new ParallelOptions { MaxDegreeOfParallelism = ImageIo.PreviewWorkers };
        Parallel.For(0, total, opts, i =>
        {
            if (i < 3)
            {
                // Full-quality decode: ComputeDecoupleMatrix only wants the centre-ROI mean, but
                // that mean is what the entire Path A colour basis rests on — its precision is not
                // negotiable. Streamed off the decoder, so the precision costs nothing in memory.
                roi[i] = ImageIo.RoiMeanFull(
                    calRgb[i],
                    pipelineVersion,
                    ColorManagement,
                    tiffInputAssumption);
            }
            else
            {
                int fi = i - 3;
                SourceStamp stamp = SourceStamp.Capture(samplePaths[fi]);
                // Both sizes off ONE decode, neither of them via a full-resolution frame. The
                // evenly spaced previews go into the cache, so reaching them later costs no second
                // decode.
                var (outs, srcW, srcH) = ImageIo.LoadWorkingPreviews(
                    samplePaths[fi],
                    pipelineVersion,
                    ColorManagement,
                    tiffInputAssumption,
                    PreviewMaxEdge,
                    720);
                stamp.RequireCurrent();
                previewReady?.Invoke(samplePaths[fi], outs[0], srcW, srcH, stamp);
                if (cachePreviews)
                {
                    string previewKey = PreviewKey(
                        samplePaths[fi],
                        preCrop: null,
                        pipelineVersion,
                        tiffInputAssumption);
                    stamp.RequireCurrent();
                    DecodedSources.Track(outs[0], stamp);
                    if (_previews.PutIfCurrent(previewKey, outs[0], srcW, srcH, cacheGeneration, stamp))
                        CaptureTile(previewKey, outs[0], cacheGeneration, stamp);
                }
                negs[fi] = outs[1].Pixels;
            }
            ReportBackground(Loc.F($"解码校正图与内容帧 {Interlocked.Increment(ref done)}/{total} …"));
        });

        ReportBackground(Loc.T("计算解耦矩阵与色度补偿 …"));
        // For the normal three-reference import, the full-quality ROI means already contain
        // everything the earlier half-size classification probe needed. Identify once from
        // those same means, before LCC changes their per-channel scale, and retain RGB order
        // for project persistence. Larger candidate folders keep the existing discovery path.
        if (identifyRgbFromMeans)
        {
            var (r, g, b) = DecoupleCalibration.IdentifyRgbIndices(roi);
            string[] orderedPaths = { calRgb[r], calRgb[g], calRgb[b] };
            roi = new[] { roi[r], roi[g], roi[b] };
            Array.Copy(orderedPaths, calRgb, 3);
        }
        if (lccCentre is not null)
            foreach (double[] mean in roi)
                for (int c = 0; c < 3; c++) mean[c] /= Math.Max(lccCentre[c], 1e-6);
        double[,] dm = DecoupleCalibration.DecoupleMatrixFromRoiMeans(roi[0], roi[1], roi[2]);

        // Keep the old total sampling budget (~200k pixels), but measure every selected frame on
        // its own and reduce the axis gains by median. A strongly coloured opening scene can no
        // longer dominate a pixel-concatenated variance, and selecting frames evenly across the
        // roll removes the old dependence on its first six pictures without decoding any more.
        const int TotalSampleBudget = 200_000;
        int perFrameBudget = Math.Max(1, TotalSampleBudget / Math.Max(nF, 1));
        var amplifications = new List<ChromaAxisAmplificationEstimate>();
        for (int fi = 0; fi < nF; fi++)
        {
            ImageBuffer neg = negs[fi];
            if (neg is null) continue;
            if (lccField is not null)
                Lcc.Apply(neg.Data, neg.Width, neg.Height, lccField);
            else if (autoLens)
            {
                var embedded = LensMetadata.EstimateCorrections(samplePaths[fi]);
                var choice = AutoLensCorrection.Select(embedded, AutoLensCorrection.IsUsable(embedded) ? null
                    : AutoLensCorrection.MatchLensfun(samplePaths[fi]));
                if (choice.Embedded is { Native.HasVignette: true } e)
                    EmbeddedLensCorrections.ApplyVignetting(neg, e.Native);
                else if (choice.Embedded is { HasVignette: true } e2)
                    LensCorrections.ApplyVignette(neg.Data, neg.Width, neg.Height, e2.VignetteAmount, e2.VignetteFalloff);
                else if (choice.Lensfun is { } c) LensfunCorrections.ApplyVignetting(neg, c);
            }
            else if (lensfun is { IsUsable: true })
                LensfunCorrections.ApplyVignetting(neg, lensfun);
            var dec = new ImageBuffer(neg.Width, neg.Height, (float[])neg.Data.Clone());
            Decouple.Apply(dec.Data, dm, DecoupleMode.Linear);   // SAME (gamut-mapped) decouple the pipeline uses
            var (preSample, postSample) = PairedSamples(neg, dec, perFrameBudget);
            amplifications.Add(
                DecoupleCalibration.ChromaAxisAmplificationDetailed(preSample, postSample));
        }
        double[,] cm = DecoupleCalibration.ChromaAxisCompensationMatrixFromEstimates(amplifications);
        sourceSnapshot.RequireCurrent();
        CalibrationSources.Track(dm, sourceSnapshot);
        CalibrationSources.Track(cm, sourceSnapshot);
        return (dm, cm);
    }

    /// <summary>At most <paramref name="count"/> paths spanning the whole roll, including both
    /// ends. Same decode count as the former first-N selection; only representativeness changes.</summary>
    private static string[] EvenlySpacedPaths(IReadOnlyList<string> paths, int count)
    {
        if (count <= 0) return Array.Empty<string>();
        if (count >= paths.Count) return paths.ToArray();
        if (count == 1) return new[] { paths[paths.Count / 2] };

        var result = new string[count];
        for (int i = 0; i < count; i++)
        {
            int index = (int)Math.Round(i * (paths.Count - 1.0) / (count - 1),
                                        MidpointRounding.ToEven);
            result[i] = paths[index];
        }
        return result;
    }

    /// <summary>Index-identical uniform samples from a pre/post pair, capped to a shared budget.
    /// The old path concatenated then reduced to roughly the same total; this keeps runtime flat.</summary>
    internal static (ImageBuffer Pre, ImageBuffer Post) PairedSamples(
        ImageBuffer pre, ImageBuffer post, int budget)
    {
        int pixels = Math.Min(pre.PixelCount, post.PixelCount);
        int step = Math.Max(1, (int)Math.Ceiling((double)pixels / Math.Max(budget, 1)));
        int count = (pixels + step - 1) / step;
        var a = new float[count * 3];
        var b = new float[count * 3];
        int k = 0;
        for (int p = 0; p < pixels; p += step)
        {
            int src = p * 3, dst = k++ * 3;
            a[dst] = pre.Data[src]; a[dst + 1] = pre.Data[src + 1]; a[dst + 2] = pre.Data[src + 2];
            b[dst] = post.Data[src]; b[dst + 1] = post.Data[src + 1]; b[dst + 2] = post.Data[src + 2];
        }
        return (new ImageBuffer(k, 1, a), new ImageBuffer(k, 1, b));
    }

    /// <summary>Open a roll: build a frame per file, show the first, decode thumbnails in the background.</summary>
    public async Task LoadRollAsync(IReadOnlyList<string> paths, bool isPositiveFilm = false, bool monochrome = false)
    {
        if (paths.Count == 0) return;
        // Config imports flush before their potentially-failing preparation, while the outgoing
        // roll's assumption is still active. Direct callers still flush here.
        if (!_configLoad && !await FlushBeforeSwitchAsync()) return;
        _autoSave.Discard();
        // Detach from the outgoing roll BEFORE its frames are replaced: anything that dirties the
        // roll between here and RegisterRoll would otherwise be pointed at the old entry.
        Observe(PreviewObservationMode.Normal);
        _roll = null;
        _rollCalibration = new();
        NotifyCalibrationState();
        _renderWorkflow = RenderWorkflowMode.Native;
        SetColorPipelineVersion(NewRollPipeline);
        _loadedFormatVersion = isPositiveFilm ? 0 : 7;
        _useRelativeProjectPaths = false;
        _projectSession.Reset();
        // Startup/automation can call this lower-level entry without the import dialog. It may
        // open a profiled TIFF, but an untagged one must fail closed instead of inheriting the
        // previous roll's choice. LoadRollWithConfigAsync sets the deliberate choice first.
        if (!_configLoad) SetTiffInputAssumption(TiffInputAssumption.Unspecified);
        Notes.Reset();            // notes are per-roll; a new roll starts blank
        _thumbnails.CancelPasses();
        CancelRollAnalysis();
        _prevFrame = null;
        // The controls still show the OUTGOING roll, and they stay that way until the incoming
        // first frame finishes decoding and LoadParams runs. Say so before Frames is touched:
        // rebuilding the collection pushes the strip's two-way SelectedItem binding back into
        // CurrentFrame, and every write-back that lands in that window is gated on this flag (see
        // CommitLiveParams). Without it the first frame of the new roll is stamped with the old
        // roll's controls — on a split import that means its pre-crop is replaced by null.
        _paramsLoaded = false;
        _pendingSprocketPrompt = true;
        if (!_configLoad)   // config path pre-sets roll-level ops before this call; don't wipe them
        {
            _captureWorkflow = null;
            _filmSystemProfile = null;
            _declaredPathA = false;
            _decoupleMatrix = null; _decoupleChromaMatrix = null;
            _calSourceDir = null; _calRgbPaths = null; _lccSourcePath = null;
            _lccFlatField = null; LccAvailable = false; LccEnabled = false;
            AdoptLensfun(null, false);
            NotifyCalibrationInfo();
        }
        _history.Clear();
        if (!_configLoad)   // the config path already cleared, and has since cached real work
        {
            ClearPreviewCaches(); _negativeWb.Clear(); ClearZoomSlots();   // never serve the previous roll's pixels
            lock (_decoding) _decoding.Clear();
        }
        ClearThumbnails();
        ClearGreyCard();   // and its grey card — a measurement of that roll under that light
        FilmBaseText = "";
        HighlightConfidenceText = "";
        _legacyCalibration = false;
        NeedsRecalibration = false;
        _calibrationDiagnosticsRollWide = false;
        _rollBaseCalibration = null;
        _rollHighlightCalibration = null;
        _rollUsedFallbackHighlight = false;
        Frames.Clear();
        // File-name order, not the order the paths arrived in. A folder import is already sorted,
        // but a hand-picked selection comes back in whatever order the platform picker chose, and
        // a roll assembled from several adds arrives in add order — the strip would then read as
        // the order the files were TOUCHED rather than the order they were shot. Sorting the paths
        // rather than the finished frames keeps each split scan's virtual copies next to their
        // parent, since they are all contributed by one path.
        foreach (string p in SortedByName(paths))
            foreach (var frame in FramesForPath(p)) Frames.Add(frame);
        _splitPlans.Clear();
        // Film type must precede frame selection: selection starts the first render and analysis.
        foreach (RollFrame frame in Frames)
        {
            if (!isPositiveFilm && NewRollPipeline == ColorPipelineVersion.DiV3)
            {
                frame.Params.DarkroomSettings = DarkroomModeSettings.ForNewRoll();
                frame.Params.CinemaDiSettings = new();
            }
            BakeSystemProfile(frame.Params);
            frame.Params.IsPositiveFilm = isPositiveFilm;
            frame.Params.Monochrome = monochrome;
        }
        SyncFilmType(isPositiveFilm, monochrome);
        // Select per source before the first decode, inversion, thumbnail, or project registration.
        var incomingFrames = Frames.ToArray();
        long lensGeneration = _previews.Generation;
        var choices = new Dictionary<string, AutoLensCorrection>();
        foreach (string path in incomingFrames.Select(f => f.Path).Distinct())
        {
            var embedded = await _readLensCorrectionAsync(path);
            var calibration = AutoLensCorrection.IsUsable(embedded) ? null : await _matchLensfunAsync(path);
            choices[path] = AutoLensCorrection.Select(embedded, calibration);
            if (lensGeneration != _previews.Generation || !incomingFrames.SequenceEqual(Frames)) return;
        }
        foreach (var frame in incomingFrames)
            choices[frame.Path].Apply(frame.Params, LccEnabled && LccAvailable);
        // D-027: a new roll starts at the HDR tier this display shows in full. Seeded on the
        // frames BEFORE the first switch, so LoadParams adopts it like any stored value, and
        // before RegisterRoll, so the first .ncproj carries it — a default that lived only in the
        // picker would evaporate when the roll is reopened elsewhere, which is exactly the drift
        // I5 forbids. OpenProjectAsync never comes through here: an existing roll keeps its own.
        double newRollPeak = DefaultHdrPeakNitsForNewRoll();
        foreach (RollFrame f in Frames) f.Params.HdrPeakNits = newRollPeak;
        LoadingImportedPreview = true;
        CurrentFrame = Frames[0];   // triggers SwitchFrameAsync (decode + render)
        RegisterRoll(paths);        // new roll → new catalog entry + project file

        // HERE, not in the callers. Every way of opening a roll lands in this method, and the
        // detection is the ONLY thing that tells a user their untagged TIFF was assumed sRGB —
        // the forced import question that used to ask it is gone. It lived in
        // LoadRollWithConfigAsync alone, so the import dialog disclosed and the two paths that
        // bypass it (command line, double-click, 添加图像) silently did not: the roll was assumed
        // sRGB with no notice and no way to correct it. The dismissal resets with the roll for the
        // same reason — dismissing one roll's notice must not suppress the next roll's.
        //
        // Frames must already be populated: the detector reads the first non-virtual, non-RAW
        // frame off disk. Cheap — header tags only, no pixels.
        _tiffInputNoticeDismissed = false;
        _legacyNoticeDismissed = false;
        RefreshTiffInputDetection();

        // Fire and forget: the import must return as soon as frame 1 is on screen. Awaiting the
        // roll here is what made importing feel like it hung — it did not come back until every
        // frame in the roll had been decoded.
        if (!_cfgAutoInvert || RollImported is null) StartRollWarmUp();
        ReleaseBulkBuffers();   // the calibration/import full-res decodes are dead; uncommit them
        await Task.CompletedTask;
    }

    /// <summary>Source paths in film-strip order — by file name, numerically aware.</summary>
    private static List<string> SortedByName(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        list.Sort(NaturalOrder.Instance);
        return list;
    }

    private static void InferLegacySplitCells(IEnumerable<Project.Frame> frames)
    {
        foreach (var group in frames.GroupBy(f => f.SourcePath, StringComparer.OrdinalIgnoreCase))
        {
            // Old split imports only recorded their crops. A source with any explicit split
            // metadata already has a saved identity, including an explicit null cell.
            if (!group.All(f => f.AllowLegacySplitInference)
                || !group.Select(f => f.Params.CropRect).Distinct().Skip(1).Any()) continue;

            foreach (var frame in group)
            {
                var p = frame.Params;
                p.SplitCell = UnorientRect(p.CropRect, p);
                p.IsSplitFrame = true;
            }
        }
    }

    private readonly Dictionary<string, IReadOnlyList<SplitFrameSpec>> _splitPlans = new(StringComparer.OrdinalIgnoreCase);

    public void SetSplitPlans(IEnumerable<(string Path, IReadOnlyList<(double X, double Y, double W, double H)> Rects)> plans)
        => SetSplitPlans(plans.Select(p => (p.Path, (IReadOnlyList<SplitFrameSpec>)p.Rects.Select(r => new SplitFrameSpec(r)).ToArray())));

    public void SetSplitPlans(IEnumerable<(string Path, IReadOnlyList<SplitFrameSpec> Specs)> plans)
    {
        _splitPlans.Clear();
        foreach (var (path, specs) in plans) _splitPlans[path] = specs;
    }

    private static (double X, double Y, double W, double H) InitialCrop(FrameParams p) =>
        OrientRect(p.SplitCell, p)!.Value;

    private int _loadedFormatVersion;

    private IEnumerable<RollFrame> FramesForPath(string path, FrameParams? template = null)
    {
        if (!_splitPlans.TryGetValue(path, out var specs) || specs.Count == 0)
            return [new RollFrame(path) { Params = template ?? new() }];
        return StripReconciler.Reconcile(template is null ? [] : [template], specs, SplitMargin, InitialCrop)
            .Select((p, i) => new RollFrame(path, i > 0) { Params = p });
    }

    /// <summary>Decode the selected frame, load its params into the UI, render.</summary>
    private async Task SwitchFrameAsync(RollFrame frame)
    {
        using var switchTrace = RenderTrace.Scope("frame.switch.decode-and-load");
        _frameSwitchTrace = RenderTrace.Start();
        _previewWarmup.Cancel();
        _renderCts?.Cancel();
        IsBusy = true;
        StatusText = Loc.F($"正在解码 {frame.FileName} …");
        int tok = ++_switchToken;
        // _cropRect still belongs to the frame being left, so until LoadParams runs below the
        // controls describe no frame in particular. SplitCropOf reads this to know which rect to
        // trust, and CommitLiveParams refuses to write the controls back onto a frame while it is
        // false — the decode below is awaited, and everything that fires meanwhile (the strip's
        // SelectedItem binding, autosave, the auto-invert chain) would otherwise stamp the
        // incoming frame with the outgoing frame's state.
        _paramsLoaded = false;
        ProtectNearbyPreviews(frame);
        try
        {
            // Cache hit → no decode at all; otherwise join whoever is already decoding this file.
            // Re-selecting a frame (or a virtual copy, which shares its parent's path) must never
            // pay for LibRaw again.
            // A frame that owns only part of its file gets its region cut from the source before
            // the downsample, so it keeps the full preview budget instead of the fraction its
            // share of the strip would leave it. What comes back is the frame PLUS the split
            // margin, so the render still crops — but against the box, not the whole scan. See
            // ForPreview.
            var pre = SplitCropOf(frame);
            PreviewCache.Entry entry = await PreviewAsync(frame.Path, pre);
            if (tok != _switchToken) return;   // superseded by a newer switch
            AdoptPreview(frame, entry, pre, PreviewKey(frame.Path, pre));
            // Release the export buffer when we leave its frame: it is ~288 MB at 24 MP and close
            // to a gigabyte at 80 MP, and nothing but an export of THAT frame will ever read it.
            // Staying on one frame still exports → tweak → re-exports on a single decode.
            lock (_fullSlotGate)
            {
                if (_fullSlot is { } slot && !string.Equals(slot.Path, frame.Path, StringComparison.OrdinalIgnoreCase))
                    _fullSlot = null;
                if (_pendingFull is { } pending && !string.Equals(pending.Key.Stamp.Path, frame.Path, StringComparison.OrdinalIgnoreCase))
                    _pendingFull = null;
            }
            if (_regionSlot is { } rs &&
                !string.Equals(rs.Path, frame.Path, StringComparison.OrdinalIgnoreCase))
                _regionSlot = null;
            FileName = frame.FileName;
            HasImage = true;
            LoadParams(frame.Params);          // sets UI (suppressed) + renders
            _paramsLoaded = true;              // _cropRect now describes THIS frame
            ScheduleCinemaNodePreviews();
            ProtectNearbyPreviews(frame);
            SchedulePreviewWarmup();
            int idx = Frames.IndexOf(frame);
            StatusText = $"{FileName} — {entry.SourceWidth}×{entry.SourceHeight}（{idx + 1}/{Frames.Count}）";
            if (!_restoring) SetUndoBaseline();   // new frame's state is the fresh undo baseline
            UpdateSprocketOverlay();              // refresh the mask overlay for the new frame
            if (_pendingSprocketPrompt) { _pendingSprocketPrompt = false; RollImported?.Invoke(); }
        }
        catch (Exception ex)
        {
            if (tok == _switchToken) { StatusText = Loc.T("打开失败：") + ex.Message; HasImage = false; }
        }
        finally { if (tok == _switchToken) { IsBusy = false; LoadingImportedPreview = false; } }
    }

    /// <summary>Push a frame's stored FrameParams into all the UI controls (suppressing renders).</summary>
    private void LoadParams(FrameParams p)
    {
        CancelMeter();
        using var batch = BeginUiBatch();
        CancelRingAroundSession();
        CancelLutImport();
        _modernSettings = p.ModernSettings.Clone();
        _cinemaDiSettings = p.CinemaDiSettings.Clone();
        _darkroomSettings = p.DarkroomSettings.Clone();
        _currentCalibrationOverride = p.CalibrationOverride?.Clone();
        _positiveCalibrated = p.PositiveCalibrated;
        _positiveWhiteReferenceSet = p.PositiveWhiteReferenceSet;
        _positiveBlackReferenceSet = p.PositiveBlackReferenceSet;
        OnPropertyChanged(nameof(SlideFilmBaseStatus));
        LoadAutoCropReview(p);
        _suppressRender = true;
        AdoptLensfun(p.Lensfun, p.LensfunEnabled);
        // Stage 1 — lens / sprocket / intent
        _lensCorrectionDiagnostic = p.LensCorrectionDiagnostic;
        _embeddedLens = p.EmbeddedLens;
        _lensCorrectionOrigin = p.LensCorrectionOrigin;
        _lensCorrectionHasVignette = p.LensCorrectionHasVignette;
        LensCorrectionStatusText = LensOriginText();
        DistortionK1 = p.DistortionK1; VignetteAmount = p.VignetteAmount; VignetteFalloff = p.VignetteFalloff;
        // A missing runtime buffer must not erase the roll's declared enable choice.
        SprocketEnabled = p.SprocketEnabled; SprocketThreshold = p.SprocketThreshold ?? 0.9;
        DustEnabled = p.DustEnabled;
        _dustSpots = new List<DustSpot>(p.DustSpots);
        _automaticDustMask = p.AutomaticDustMask;
        OnPropertyChanged(nameof(DustSpotCount));
        OnPropertyChanged(nameof(HasAutomaticDust));
        UpdateDustOverlay();
        // Adopted through the field, not the property: the property is the USER's switch and
        // rebuilds every thumbnail, which is not what loading a roll that was always black and
        // white or positive should do.
        _renderWorkflow = p.RenderWorkflow;
        SyncFilmType(p.IsPositiveFilm, p.Monochrome);
        // p.OutputIntent is deliberately NOT adopted: a roll saved with the old NONE intent would
        // otherwise load with a blank-looking preview and no control left to change it back.
        // The preview is always the full render now; linear is an export-time choice.
        // Adopt the roll's saved step-4 target without writing it back or dirtying the roll —
        // this is loading, not choosing.
        SyncOutputSpace(p.ResolvedOutputSpace.Name);
        SyncHdrPeak(p.HdrPeakNits);
        _storedPrintLut = p.PrintLut;
        _storedPrintLutOutput = p.PrintLutOutput;
        if (ShowPrintLutPicker) SyncPrintLut(p);
        else if (!HasPrintLut || _printLutPaths[_printLutIndex] != _storedPrintLut) _printLutIndex = 0;
        NotifyDiControls();
        // Stage 1 — film base
        ChromaScaleR = p.ChromaChannelScale[0];
        ChromaScaleG = p.ChromaChannelScale[1];
        ChromaScaleB = p.ChromaChannelScale[2];
        _useC41Crosstalk = p.UseC41Crosstalk;
        TBaseR = p.TBase[0]; TBaseG = p.TBase[1]; TBaseB = p.TBase[2];
        DMinPerChannel = (double[])p.DMinPerChannel.Clone();
        DMaxPerChannel = (double[])p.DMaxPerChannel.Clone();
        // 存下来的 wb_gains 照常载入、照常参与渲染，并回显到 Display 的色温/色调滑块——旧工程的
        // 观感逐位不变。
        //
        // 不折进亮端端点。看上去两者都是逐通道的对数域操作，实际不是：Stage-2 增益是线性域的
        // 【乘法】，等价于给密度【加】一个常数；而端点决定的是【斜率】。加常数与改斜率只能在
        // 某一个密度值上重合，不可能对所有像素等价。实测把 (色温70/色调-30) 折进端点后，
        // R/B 比在薄部偏 -18%、中间调 +4%、浓部 +53%——旧卷会明显变色。
        //
        // 所以旧卷保留它已有的那一层增益，新卷则一律是 1,1,1（没有控件能再写它），色偏统一
        // 由亮端端点承担。这是唯一既不改旧观感、又不留下第二处色偏来源的做法。
        var (temp, tint, _) = WbMath.GainsToTempTint(p.WbGains);
        Temp = Math.Clamp(temp, -WbMath.WbRange, WbMath.WbRange);
        Tint = Math.Clamp(tint, -WbMath.WbRange, WbMath.WbRange);
        _loadedWbGains = (double[])p.WbGains.Clone();
        _displayReferredStage2 = p.DisplayReferredStage2;
        Vibrance = p.Vibrance;
        NotifyBalance();
        LoadDiPrintGrade(p.PrintExposureEv, p.PrinterLights, p.PrintContrast);
        ExposureEv = p.ExposureEv;
        var finish = CanChooseRenderWorkflow ? p.ActiveFinish : p.ModernSettings.Finish;
        Black = WbMath.BlackPointToSlider(finish.BlackPoint);
        White = WbMath.WhitePointToSlider(finish.WhitePoint);
        Contrast = p.Contrast; Highlights = finish.Highlights; Shadows = finish.Shadows; Saturation = finish.Saturation;
        _curveM = new List<(double, double)>(finish.CurvePointsM);
        _curveR = new List<(double, double)>(finish.CurvePointsR);
        _curveG = new List<(double, double)>(finish.CurvePointsG);
        _curveB = new List<(double, double)>(finish.CurvePointsB);
        _curvePreserveHue = finish.CurvePreserveHue;
        // Carried, not assumed: a legacy curve stays legacy until the user edits it.
        _curveHasEndpoints = finish.CurveHasEndpoints;
        LoadDiColorBalance(p.CinemaDiSettings.ActiveFinish);
        // Geometry
        Rotation = p.Rotation; _quarterTurns = p.QuarterTurns; _flipH = p.FlipH; _flipV = p.FlipV;
        _cropRect = p.CropRect is { } r && CropRebase.TryNormalizeUnit(r, out var clean) ? clean : null;
        _paperChoice = null;
        NotifyOpticalCrop();
        OnPropertyChanged(nameof(CanSyncReferenceCrop));
        _splitCell = p.SplitCell;
        _isSplitFrame = p.IsSplitFrame;
        OnPropertyChanged(nameof(HasSplitCell));
        OnPropertyChanged(nameof(CanResetCropToSplitCell));
        if (!_calibrationDiagnosticsRollWide)
        {
            FilmBaseText = "";
            HighlightConfidenceText = "";
        }
        _filmBaseSampled = true;
        SyncEndpointViews();            // 亮度/色温/色调/黑场 读数跟上刚载入的六个端点
        _suppressRender = false;
        if (IsDarkroomWorkflow)
        {
            if (!IsDarkroomMonochromePaper) IsGradeStripOpen = false;
            RefreshDarkroomTools();
        }
        SyncPreviewFrameRect();

        FrameParamsLoaded?.Invoke(p);   // view syncs the curve editor
        if (!_paramsLoaded || !ResyncSplitPreview()) ScheduleRender(markEdit: false);
    }

}
