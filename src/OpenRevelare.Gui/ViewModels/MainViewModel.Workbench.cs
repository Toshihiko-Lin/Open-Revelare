using OpenRevelare.Application;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTimelineIndexStrip))]
    private double _timelineStageSize = 56;
    public bool IsTimelineIndexStrip => TimelineStageSize < 32;
    [ObservableProperty] private double _timelineStageWidth = 96;
    internal bool HasDiCurveEdits => _curveM.Count + _curveR.Count + _curveG.Count + _curveB.Count > 0 || !_curvePreserveHue;
    public FilmstripSelectionModel FilmstripSelection { get; }
    [ObservableProperty] private InspectorSection _activeInspectorSection;
    private WorkbenchView _activeWorkbenchView = WorkbenchView.Library;
    public WorkbenchView ActiveWorkbenchView
    {
        get => _activeWorkbenchView;
        set
        {
            bool wasCalibrating = IsFilmCalibrationOpen;
            if (!SetProperty(ref _activeWorkbenchView, value)) return;
            if (!IsDevelopOpen) CloseAllDarkroomFloatingWindows();
            IsLibraryMode = ShowLibrary;
            OnPropertyChanged(nameof(ShowLibrary));
            OnPropertyChanged(nameof(IsFilmCalibrationOpen));
            OnPropertyChanged(nameof(IsDevelopOpen));
            OnPropertyChanged(nameof(ActiveEditScope));
            if (wasCalibrating != IsFilmCalibrationOpen)
            {
                Observe(PreviewObservationMode.Normal);
                ShowSprocketMask = false;
                ClearSharpPatch();
                OnPropertyChanged(nameof(IsCalibrationDiagnosticNeutralPreview));
                ScheduleRender(markEdit: false);
            }
        }
    }
    public bool ShowLibrary
    {
        get => ActiveWorkbenchView == WorkbenchView.Library;
        set { if (value != ShowLibrary) ActiveWorkbenchView = value ? WorkbenchView.Library : WorkbenchView.Develop; }
    }
    partial void OnIsLibraryModeChanged(bool value) => ShowLibrary = value;
    public bool IsFilmCalibrationOpen => ActiveWorkbenchView == WorkbenchView.FilmCalibration;
    public bool IsDevelopOpen => ActiveWorkbenchView == WorkbenchView.Develop;
    public EditScope ActiveEditScope => IsFilmCalibrationOpen ? EditScope.Calibration : EditScope.ActiveWorkflow;
    public CalibrationScope ActiveCalibrationScope => IsCurrentFrameCalibrationOverridden ? CalibrationScope.FrameRescue : CalibrationScope.RollBaseline;
    public void EnterAfterNewImport()
    {
        if (Frames.Count == 0) return;
        // The first frame may still be decoding when the import returns.
        if (CanChooseRenderWorkflow) ActiveWorkbenchView = WorkbenchView.FilmCalibration;
        else EnterDevelop();
    }

    public void EnterFilmCalibration()
    {
        if (CanChooseRenderWorkflow && HasImage && Frames.Count > 0) ActiveWorkbenchView = WorkbenchView.FilmCalibration;
    }
    public void ExitFilmCalibration(bool lockCalibration = false)
    {
        if (lockCalibration && CanChooseRenderWorkflow) LockCalibration();
        ActiveWorkbenchView = WorkbenchView.Develop;
    }

    public bool IsCalibrationDiagnosticNeutralPreview => IsFilmCalibrationOpen &&
        ObservationMode == PreviewObservationMode.Normal;

    // Only the viewport and zoom patches consume this copy.
    internal FrameParams DiagnosticPreviewParams(FrameParams source)
    {
        if (!IsCalibrationDiagnosticNeutralPreview) return source;
        var preview = source.Clone();
        preview.RenderWorkflow = RenderWorkflowMode.Modern;
        preview.ModernSettings = new();
        preview.CinemaDiSettings = new();
        preview.DarkroomSettings = new();
        return preview;
    }

    public enum OrientationAction { Horizontal, Vertical, Left, Right }

    public void ApplyOrientationActionToScope(OrientationAction action)
    {
        if (!IsFilmCalibrationOpen || !CanChooseRenderWorkflow || !CanMutateCalibration() ||
            CurrentFrame is not { } current || !Enum.IsDefined(action)) return;
        CommitLiveParams(current);
        BeginStructuralEdit();
        bool rescue = ActiveCalibrationScope == CalibrationScope.FrameRescue;
        foreach (var frame in Frames)
        {
            if (rescue && frame != current) continue;
            var p = frame.Params.Clone();
            switch (action)
            {
                case OrientationAction.Horizontal: p.FlipH = !p.FlipH; break;
                case OrientationAction.Vertical: p.FlipV = !p.FlipV; break;
                default:
                    bool clockwise = action == OrientationAction.Right;
                    p.QuarterTurns = (p.QuarterTurns + ((clockwise ^ p.FlipH ^ p.FlipV) ? 1 : 3)) & 3;
                    break;
            }
            if (p.CropRect is { } rect) p.CropRect = action switch
            {
                OrientationAction.Horizontal => FlipCropH(rect),
                OrientationAction.Vertical => FlipCropV(rect),
                OrientationAction.Left => RotateCropCcw(rect),
                _ => RotateCropCw(rect),
            };
            frame.Params = p;
            ClearThumbnail(frame);
        }
        LoadParams(current.Params);
        SyncPreviewFrameRect();
        RestartThumbnails();
        ResetUndoAfterStructural();
    }

    private RollCalibration _rollCalibration = new();
    private FrameCalibrationOverride? _currentCalibrationOverride;
    private ModernModeSettings _modernSettings = new();
    private CinemaDiModeSettings _cinemaDiSettings = new();
    private DarkroomModeSettings _darkroomSettings = new();
    public bool CalibrationLocked
    {
        get => CanChooseRenderWorkflow && _rollCalibration.CalibrationLocked;
        set
        {
            if (!CanChooseRenderWorkflow || value == CalibrationLocked) return;
            CommitUndo();
            if (value) _autoInvertCts?.Cancel();
            _rollCalibration.CalibrationLocked = value;
            MarkEdit();
            CommitUndo();
            NotifyCalibrationState();
        }
    }
    public bool CanEditCalibration => !CalibrationLocked;
    public int CalibrationRevision => _rollCalibration.Revision;
    // The other rows already show the fallback evidence used by CalibrationHealthSummary.
    public string CalibrationEvidence => _rollCalibration.HealthSummary ?? string.Empty;
    public string CalibrationHealthSummary => string.IsNullOrEmpty(_rollCalibration.HealthSummary)
        ? string.Join(" · ", new[] { FilmBaseText, HighlightConfidenceText }.Where(x => !string.IsNullOrEmpty(x)))
        : _rollCalibration.HealthSummary;
    public string CalibrationStatusSummary => (CalibrationLocked ? Loc.T("已锁定") : Loc.T("可编辑")) + " · " + CalibrationHealthSummary;
    public bool IsCurrentFrameCalibrationOverridden => CanChooseRenderWorkflow && CurrentFrame?.HasFrameOverride == true;
    public int OverriddenFrameCount => CanChooseRenderWorkflow ? Frames.Count(f => f.HasFrameOverride) : 0;
    public void ToggleCalibrationLock() => CalibrationLocked = !CalibrationLocked;
    public void LockCalibration() => CalibrationLocked = true;
    public void UnlockCalibration() => CalibrationLocked = false;

    private bool CanMutateCalibration(string? action = null, bool reportStatus = true)
    {
        if (_suppressRender || _restoring || CanEditCalibration) return true;
        if (reportStatus) StatusText = Loc.T("底片校准已锁定，请先解锁后再修改。");
        return false;
    }

    private void NotifyCalibrationState()
    {
        foreach (var name in new[] { nameof(CalibrationLocked), nameof(CanEditCalibration), nameof(CalibrationRevision),
            nameof(CalibrationEvidence), nameof(CalibrationHealthSummary), nameof(CalibrationStatusSummary), nameof(ActiveCalibrationScope),
            nameof(IsCurrentFrameCalibrationOverridden), nameof(OverriddenFrameCount) }) OnPropertyChanged(name);
    }

    private FrameCalibrationOverride Rescue(FrameParams p, string reason) => new()
    {
        Calibration = FilmCalibrationSnapshot.From(p), Reason = reason, BaseRevision = CalibrationRevision,
    };

    private void SetBaseline(FilmCalibrationSnapshot calibration, string source)
    {
        if (source != "deep_wb_roll_slope") _rollCalibration.HealthSummary = "";
        _history.InvalidateSharing();
        calibration.Source = source;
        _rollCalibration.Baseline = calibration;
        _rollCalibration.Revision++;
        foreach (var frame in Frames)
        {
            if (frame.HasFrameOverride) continue;
            calibration.ApplyTo(frame.Params);
            frame.NotifyCalibrationStateChanged();
            InvalidatePositiveThumbnail(frame);
        }
        NotifyCalibrationState();
    }

    // The existing Develop mask editor has an explicit sync command. Persist a local
    // mask as a rescue so reloading the baseline cannot erase it.
    private void SprocketEdited()
    {
        if (_suppressRender || _restoring || !CanChooseRenderWorkflow || !_paramsLoaded) return;
        if (!IsFilmCalibrationOpen && _currentCalibrationOverride == null && CurrentFrame is { } frame)
            SetCurrentRescue(frame, "sprocket");
        else CalibrationEdited();
    }

    private void CalibrationEdited()
    {
        if (_suppressRender || _restoring || !CanChooseRenderWorkflow || CurrentFrame is not { } frame) return;
        var snapshot = new FilmCalibrationSnapshot
        {
            TBase = TBaseArr(), DMinPerChannel = DMinPerChannel, DMaxPerChannel = DMaxPerChannel,
            ChromaChannelScale = [ChromaScaleR, ChromaScaleG, ChromaScaleB], UseC41Crosstalk = _useC41Crosstalk,
            SprocketEnabled = SprocketEnabled, SprocketThreshold = SprocketThreshold,
        };
        if (_currentCalibrationOverride is { } rescue)
        {
            rescue.Calibration = snapshot;
            frame.Params.CalibrationOverride = rescue.Clone();
            snapshot.ApplyTo(frame.Params);
            frame.NotifyCalibrationStateChanged();
            InvalidatePositiveThumbnail(frame);
        }
        else SetBaseline(snapshot, "manual");
    }

    public void EnableFrameCalibrationOverride(string reason = "frame_rescue")
    {
        if (!CanMutateCalibration() || !CanChooseRenderWorkflow || CurrentFrame is not { } frame || frame.HasFrameOverride) return;
        CommitUndo();
        SetCurrentRescue(frame, reason);
        MarkEdit();
        CommitUndo();
    }

    private void SetCurrentRescue(RollFrame frame, string reason)
    {
        _currentCalibrationOverride = Rescue(CurrentParamsForStorage(), reason);
        frame.Params.CalibrationOverride = _currentCalibrationOverride.Clone();
        _currentCalibrationOverride.Calibration.ApplyTo(frame.Params);
        frame.NotifyCalibrationStateChanged();
        NotifyCalibrationState();
    }

    public void RestoreCurrentFrameToRollBaseline()
    {
        if (!CanMutateCalibration() || !IsCurrentFrameCalibrationOverridden || CurrentFrame is not { } frame) return;
        CommitUndo();
        CommitLiveParams(frame);
        frame.Params.CalibrationOverride = null;
        _rollCalibration.Baseline.ApplyTo(frame.Params);
        frame.NotifyCalibrationStateChanged();
        InvalidatePositiveThumbnail(frame);
        LoadParams(frame.Params);
        MarkEdit();
        CommitUndo();
    }

    public void ApplyCurrentCalibrationToRollBaseline()
    {
        if (!CanMutateCalibration() || !CanChooseRenderWorkflow || CurrentFrame is null) return;
        CommitUndo();
        SetBaseline(FilmCalibrationSnapshot.From(CurrentParamsForStorage()), "manual");
        MarkEdit();
        CommitUndo();
        RestartThumbnails();
    }

    private double _chromaScaleR = 1, _chromaScaleG = 1, _chromaScaleB = 1;
    private bool _useC41Crosstalk;
    public double ChromaScaleR { get => _chromaScaleR; set => SetChroma(ref _chromaScaleR, value, nameof(ChromaScaleR)); }
    public double ChromaScaleG { get => _chromaScaleG; set => SetChroma(ref _chromaScaleG, value, nameof(ChromaScaleG)); }
    public double ChromaScaleB { get => _chromaScaleB; set => SetChroma(ref _chromaScaleB, value, nameof(ChromaScaleB)); }
    private void SetChroma(ref double field, double value, string name)
    {
        if (!CanMutateCalibration() || !double.IsFinite(value)) { OnPropertyChanged(name); return; }
        if (!SetProperty(ref field, value, name)) return;
        CalibrationEdited();
        ScheduleRender();
    }

    private double[] EndpointSpans => [Math.Max(.001, DMaxR - DMinR), Math.Max(.001, DMaxG - DMinG), Math.Max(.001, DMaxB - DMinB)];
    public double EndpointTemp
    {
        get => WbMath.GainsToTempTint(EndpointSpans).Temp;
        set => SetEndpointBalance(value, EndpointTint);
    }
    public double EndpointTint
    {
        get => WbMath.GainsToTempTint(EndpointSpans).Tint;
        set => SetEndpointBalance(EndpointTemp, value);
    }
    private void SetEndpointBalance(double temp, double tint)
    {
        if (!CanMutateCalibration() || !double.IsFinite(temp + tint))
        {
            OnPropertyChanged(nameof(EndpointTemp));
            OnPropertyChanged(nameof(EndpointTint));
            return;
        }
        var spans = WbMath.TempTintToGains(temp, tint);
        double scale = Mean(EndpointSpans) / Mean(spans);
        DMaxPerChannel = [DMinR + spans[0] * scale, DMinG + spans[1] * scale, DMinB + spans[2] * scale];
    }
}
