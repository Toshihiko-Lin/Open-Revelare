using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Core;
using ProofTool = OpenRevelare.Gui.Services.DarkroomToolsCoordinator.ProofTool;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public sealed record DarkroomRingAroundTileVm(string Label, double[] EnlargerLogExposure, WriteableBitmap? Thumbnail, bool IsCenter);
public sealed record DarkroomStripTileVm(string Label, WriteableBitmap Thumbnail, bool IsActive,
    DarkroomTestStripStep? Step = null, double Grade = 2);

public partial class MainViewModel
{
    [ObservableProperty] private bool _isRingAroundOpen, _isTestStripOpen, _isGradeStripOpen, _isHdCurveOpen;
    [ObservableProperty] private double _ringAroundStepCc = 20;
    [ObservableProperty] private int _testStripStepCount = 5;
    [ObservableProperty] private double _testStripStepStops = .25;
    [ObservableProperty] private bool _testStripSameRoiMode;
    public string HdMin => HdPlotData is { } d ? $"Dmin {d.PaperBaseReflectance.Average(v => -Math.Log10(v)):0.00}" : "";
    public string HdMax => HdPlotData is { } d ? $"Dmax {d.DMax.Average():0.00}" : "";
    public string HdMatte => HdPlotData is { } d ? $"Dmatte {d.MatteFloorDensity.Average():0.00}" : "";
    [NotifyPropertyChangedFor(nameof(HdMin), nameof(HdMax), nameof(HdMatte))]
    [ObservableProperty] private DarkroomHdPlotData? _hdPlotData;
    public bool HasAnyDarkroomFloatingWindow => IsDarkroomWorkflow &&
        (IsRingAroundOpen || IsTestStripOpen || IsGradeStripOpen || IsHdCurveOpen);
    public enum MeterStep { Idle, Grey, Shadow, Review }
    [ObservableProperty] private MeterStep _meterState;
    [ObservableProperty] private int _meterTargetIndex = 1;
    [ObservableProperty] private bool _allowMeterSlope;
    [ObservableProperty] private bool _filterMeterGrey;
    [ObservableProperty] private bool _extendMeterSlope;
    private string _meterConclusion = "", _meterTechnicalDetails = "";
    [ObservableProperty] private bool _meterCanApply;
    [ObservableProperty] private double[]? _meterMarkers;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMeterComparison))]
    private Bitmap? _meterBefore, _meterAfter;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMeterRois))]
    private Bitmap? _greyRoi, _shadowRoi;
    private MeterPatch _meterGrey, _meterShadow;
    private PaperFitResult? _meterFit;
    private RenderCacheKey _meterKey;
    private int _meterFrame;
    public bool ReviewingMeter => MeterState == MeterStep.Review;
    public bool IsMeterActive => MeterState != MeterStep.Idle;
    public bool IsMeterGreyStep => MeterState == MeterStep.Grey;
    public bool IsMeterShadowStep => MeterState == MeterStep.Shadow;
    public bool HasMeterComparison => MeterBefore != null || MeterAfter != null;
    public bool HasMeterRois => GreyRoi != null || ShadowRoi != null;
    public bool HasMeterTechnicalDetails => MeterTechnicalDetails.Length != 0;
    public string MeterReport => HasMeterTechnicalDetails ? MeterConclusion + "\n" + MeterTechnicalDetails : MeterConclusion;
    public string MeterConclusion
    {
        get => _meterConclusion;
        private set
        {
            if (SetProperty(ref _meterConclusion, value)) OnPropertyChanged(nameof(MeterReport));
        }
    }
    public string MeterTechnicalDetails
    {
        get => _meterTechnicalDetails;
        private set
        {
            if (!SetProperty(ref _meterTechnicalDetails, value)) return;
            OnPropertyChanged(nameof(HasMeterTechnicalDetails));
            OnPropertyChanged(nameof(MeterReport));
        }
    }

    partial void OnMeterStateChanged(MeterStep value)
    {
        OnPropertyChanged(nameof(ReviewingMeter));
        OnPropertyChanged(nameof(IsMeterActive));
        OnPropertyChanged(nameof(IsMeterGreyStep));
        OnPropertyChanged(nameof(IsMeterShadowStep));
    }
    partial void OnMeterTargetIndexChanged(int value) => ReviewMeter();
    partial void OnAllowMeterSlopeChanged(bool value) => ReviewMeter();
    partial void OnExtendMeterSlopeChanged(bool value) => ReviewMeter();
    partial void OnFilterMeterGreyChanged(bool value) => ReviewMeter();

    public void CancelMeter()
    {
        if (MeterState == MeterStep.Idle) return;
        MeterState = MeterStep.Idle;
        MeterCanApply = false;
        _meterFit = null;
        MeterConclusion = MeterTechnicalDetails = "";
        MeterMarkers = null;
        Retire(MeterBefore); Retire(MeterAfter); Retire(GreyRoi); Retire(ShadowRoi);
        MeterBefore = MeterAfter = GreyRoi = ShadowRoi = null;
        AllowMeterSlope = FilterMeterGrey = ExtendMeterSlope = false;
        if (IsHdCurveOpen && !_disposed) HdPlotData = DarkroomPreviewHelpers.SampleHdCurve(_darkroomSettings, Monochrome);
    }

    public void StartMeter()
    {
        CancelMeter();
        if (!IsDarkroomWorkflow || !_paramsLoaded) return;
        CancelRingAroundSession();
        _meterFrame = _switchToken;
        _meterKey = PreviewParametersKey.Render(ForPreview(BuildParams()), _colorPipelineVersion);
        MeterState = MeterStep.Grey;
        MeterConclusion = Loc.T("框选中性灰");
    }

    private bool CheckMeter()
    {
        if (IsDarkroomWorkflow && _meterFrame == _switchToken && _previewStamp?.IsCurrent != false &&
            _meterKey == PreviewParametersKey.Render(ForPreview(BuildParams()), _colorPipelineVersion)) return true;
        CancelMeter();
        StatusText = Loc.T("画面已更改，请重新测光。");
        return false;
    }

    public void SampleMeter((double X,double Y,double W,double H) rect, bool shadow)
    {
        if (!CheckMeter() || MeterState != (shadow ? MeterStep.Shadow : MeterStep.Grey)) return;
        var p = ForPreview(BuildParams());
        if (CurrentFilm(p) is not { } film) return;
        var patch = CineonPlacement.Meter(film, rect, ActivePaper.IsMonochrome, Monochrome);
        if (patch.Count < 25) { MeterConclusion = Loc.T("至少需要 25 个有效像素"); return; }
        var tile = BuildFallbackBitmap(DarkroomPreviewHelpers.RenderPreparedTile(film,p,ColorManagement,rect,80));
        if (!shadow)
        {
            _meterGrey = patch;
            GreyRoi = tile;
            MeterState = MeterStep.Shadow;
            MeterConclusion = Loc.T("框选接近黑色的暗部");
            return;
        }
        _meterShadow = patch;
        ShadowRoi = tile;
        MeterState = MeterStep.Review;
        ReviewMeter();
    }

    public void ReselectMeterShadow()
    {
        if (!ReviewingMeter || !CheckMeter()) return;
        Retire(MeterBefore); Retire(MeterAfter); Retire(ShadowRoi);
        MeterBefore = MeterAfter = ShadowRoi = null;
        MeterCanApply = false;
        MeterMarkers = null;
        _meterFit = null;
        MeterState = MeterStep.Shadow;
        MeterTechnicalDetails = "";
        MeterConclusion = Loc.T("框选接近黑色的暗部");
        if (IsHdCurveOpen) HdPlotData = DarkroomPreviewHelpers.SampleHdCurve(_darkroomSettings, Monochrome);
    }

    private void ReviewMeter()
    {
        if (!ReviewingMeter || !CheckMeter()) return;
        MeterCanApply = false;
        var p = ForPreview(BuildParams());
        if (CurrentFilm(p) is not { } film) return;
        var policy = AllowMeterSlope ? PaperFitPolicy.AllowDigitalSlope : PaperFitPolicy.PreferPhysicalGrade;
        var request = new PaperFitRequest(_meterGrey,_meterShadow,.18,
            MeterTargetIndex switch { 0 => .90, 2 => .99, _ => .95 }, policy, Monochrome, ExtendMeterSlope ? 3 : 2)
            { ProofSamples = CineonPlacement.ProofSamples(film), FilterNeutral = FilterMeterGrey };
        var fit = _meterFit = DarkroomEnlargerMath.SolveGreyShadow(request,ActivePaper,_darkroomSettings);
        Retire(MeterBefore); Retire(MeterAfter);
        MeterBefore = MeterAfter = null;
        MeterMarkers = null;
        MeterTechnicalDetails = "";
        string warnings = string.Join(" · ", fit.Warnings.Select(Loc.T));
        MeterConclusion = warnings;
        if (fit.GreyRgb.Length == 0) return;
        var head = DarkroomEnlargerMath.ToSubtractiveYmc(fit.U);
        MeterCanApply = fit.CanApply && Math.Abs(head.ExposureStops) <= 4 &&
            Math.Max(Math.Abs(head.YellowCc),Math.Max(Math.Abs(head.MagentaCc),Math.Abs(head.CyanCc))) <= 100;
        if (fit.CanApply && !MeterCanApply)
            warnings = string.Join(" · ", new[] { warnings, Loc.T("超出范围") }.Where(w => w.Length != 0));
        MeterConclusion = Loc.F($"{ActivePaper.Info.DisplayName} · 号数 {fit.Grade:0.#} · {head.TimerSeconds:F2} s · Y/M/C {head.YellowCc:F1}/{head.MagentaCc:F1}/{head.CyanCc:F1} · K {fit.Slope:F2} · 高光裁切 {fit.HighlightAfter:P1}")
            + (warnings.Length == 0 ? "" : "\n" + warnings);
        MeterTechnicalDetails =
            $"log H {_meterGrey.G:F3} → {_meterShadow.G:F3} · Δ {_meterShadow.G-_meterGrey.G:F3}\n" +
            $"C {1023-500*_meterGrey.G:F1} → {1023-500*_meterShadow.G:F1}\n" +
            $"MAD {_meterGrey.Mad:F3} / {_meterShadow.Mad:F3} · n {_meterGrey.Count} / {_meterShadow.Count}\n" +
            $"K {fit.Slope:F3} / {Loc.T("所需")} {fit.RequiredSlope:F3} · D/Dmax " +
            string.Join(" / ",fit.ShadowDensityFraction.Select(x => $"{x:P2}")) +
            $"\n{Loc.T("高光裁切变化")} ≈ {fit.HighlightBefore:P2} → {fit.HighlightAfter:P2}";
        MeterBefore = BuildFallbackBitmap(DarkroomPreviewHelpers.RenderPreparedTile(film,p,ColorManagement,maxLongEdge:180));
        SetFit(p.DarkroomSettings,fit);
        MeterAfter = BuildFallbackBitmap(DarkroomPreviewHelpers.RenderPreparedTile(film,p,ColorManagement,maxLongEdge:180));
        const double pivot = (1023-470)*.002;
        double Mark(double h) => pivot + fit.Slope*(h-pivot) + fit.U[1];
        MeterMarkers = [Mark(_meterGrey.G),Mark(_meterShadow.G)];
        if (IsHdCurveOpen) HdPlotData = DarkroomPreviewHelpers.SampleHdCurve(p.DarkroomSettings,Monochrome);
    }

    private static void SetFit(DarkroomModeSettings settings, PaperFitResult fit)
    {
        settings.PaperGrade = fit.Grade;
        settings.PrePaperContrast = fit.Slope;
        settings.EnlargerLogExposure = [.. fit.U];
    }

    public void ApplyMeter()
    {
        if (!ReviewingMeter || !MeterCanApply || !CheckMeter() || _meterFit is not { } fit) return;
        DarkroomAction(() => ChangePaper(s => SetFit(s,fit)));
    }

    private double[]? _ringAroundOriginalU;
    private readonly DarkroomToolsCoordinator _darkroomTools;
    internal Task DarkroomToolsTask => _darkroomTools.CurrentTask;
    internal Action<WriteableBitmap>? DarkroomTileRenderedForTest
    {
        get => _darkroomTools.TileRenderedForTest;
        set => _darkroomTools.TileRenderedForTest = value;
    }
    public ObservableCollection<DarkroomRingAroundTileVm> RingAroundTiles => _darkroomTools.RingAroundTiles;
    public ObservableCollection<DarkroomStripTileVm> TestStripTiles => _darkroomTools.TestStripTiles;
    public ObservableCollection<DarkroomStripTileVm> GradeStripTiles => _darkroomTools.GradeStripTiles;
    public IReadOnlyList<DarkroomTestStripStep> TestStripSteps => DarkroomPreviewHelpers.BuildTestStripSteps(
        EnlargerExposureStops, TestStripStepCount, TestStripStepStops);
    private (double X, double Y, double W, double H)? _darkroomRoi;
    internal void SetDarkroomViewport((double X, double Y, double W, double H)? roi)
    {
        if (_darkroomRoi == roi) return;
        _darkroomRoi = roi;
        RefreshDarkroomTools();
    }

    // Switch after the new property is set so a detached host stays open during a switch.
    private void SelectProof(string active)
    {
        if (active != nameof(IsRingAroundOpen)) IsRingAroundOpen = false;
        if (active != nameof(IsTestStripOpen)) IsTestStripOpen = false;
        if (active != nameof(IsGradeStripOpen)) IsGradeStripOpen = false;
        if (active != nameof(IsHdCurveOpen)) IsHdCurveOpen = false;
    }

    private readonly double[] _ringOffsets = new double[3];
    public string RingOffsets => $"Y {_ringOffsets[0]:+0;-0;0} · M {_ringOffsets[1]:+0;-0;0} · C {_ringOffsets[2]:+0;-0;0}";

    partial void OnIsRingAroundOpenChanged(bool value)
    {
        if (value)
        {
            SelectProof(nameof(IsRingAroundOpen));
            BeginRingAroundSession();
        }
        else
        {
            CancelRingAroundSession();
            RefreshDarkroomTools();
        }
        OnPropertyChanged(nameof(HasAnyDarkroomFloatingWindow));
    }
    partial void OnIsTestStripOpenChanged(bool value) => ProofChanged(value, nameof(IsTestStripOpen));
    partial void OnIsGradeStripOpenChanged(bool value) => ProofChanged(value, nameof(IsGradeStripOpen));
    partial void OnIsHdCurveOpenChanged(bool value) => ProofChanged(value, nameof(IsHdCurveOpen));
    private void ProofChanged(bool open, string name)
    {
        if (open) SelectProof(name);
        OnPropertyChanged(nameof(HasAnyDarkroomFloatingWindow));
        RefreshDarkroomTools();
    }
    partial void OnRingAroundStepCcChanged(double value) => RefreshDarkroomTools();
    partial void OnTestStripStepCountChanged(int value) => RefreshDarkroomTools();
    partial void OnTestStripStepStopsChanged(double value) => RefreshDarkroomTools();
    partial void OnTestStripSameRoiModeChanged(bool value) => RefreshDarkroomTools();

    public void CloseAllDarkroomFloatingWindows(bool cancelRingAround = true)
    {
        if (cancelRingAround) CancelRingAroundSession(); else CommitRingAroundSession();
        IsTestStripOpen = IsGradeStripOpen = IsHdCurveOpen = false;
    }

    public void BeginRingAroundSession()
    {
        if (!IsDarkroomColorPaper || !_paramsLoaded) { IsRingAroundOpen = false; return; }
        if (!IsRingAroundOpen) { IsRingAroundOpen = true; return; }
        if (_ringAroundOriginalU != null) return;
        CommitUndo();
        _ringAroundOriginalU = [.. ExposureU];
        Array.Clear(_ringOffsets);
        OnPropertyChanged(nameof(RingOffsets));
        RefreshDarkroomTools();
    }
    public void StepRingAroundCandidate(int index)
    {
        if (_ringAroundOriginalU == null || index is < 1 or > 6) return;
        // A second click may arrive before the previous candidate's tiles. Apply
        // the filter delta to the live center, never to a stale thumbnail.
        var candidates = DarkroomPreviewHelpers.BuildRingAroundCandidates(ExposureU, RingAroundStepCc);
        _ringOffsets[(index - 1) / 2] += index % 2 == 1 ? RingAroundStepCc : -RingAroundStepCc;
        OnPropertyChanged(nameof(RingOffsets));
        _darkroomSettings.EnlargerLogExposure = candidates[index].EnlargerLogExposure;
        NotifyExposure();
        ScheduleRender(markEdit: false);
    }
    public void StepRingAroundCandidate(DarkroomRingAroundTileVm tile) => StepRingAroundCandidate(RingAroundTiles.IndexOf(tile));
    public void CommitRingAroundSession()
    {
        if (_ringAroundOriginalU is not { } original) return;
        var final = ExposureU;
        _ringAroundOriginalU = null;
        _darkroomSettings.EnlargerLogExposure = original;
        IsRingAroundOpen = false;
        DarkroomAction(() => SetExposure(final));
    }
    public void CancelRingAroundSession()
    {
        var original = _ringAroundOriginalU;
        _ringAroundOriginalU = null;
        if (IsRingAroundOpen) IsRingAroundOpen = false;
        else if (RingAroundTiles.Count > 0) _darkroomTools.ClearRing();
        if (original == null || original.SequenceEqual(ExposureU)) return;
        _darkroomSettings.EnlargerLogExposure = original;
        NotifyExposure();
        ScheduleRender(markEdit: false);
    }
    public void ApplyTestStripStep(DarkroomTestStripStep step) => DarkroomAction(() => EnlargerExposureStops = step.ExposureStops);
    public void SelectGradeStripGrade(double grade)
    {
        if (IsDarkroomMonochromePaper) DarkroomAction(() => SetDarkroomPaperGrade(grade));
    }

    private void RefreshChangedTiles(FrameParams rendered)
    {
        if (HasAnyDarkroomFloatingWindow && !IsHdCurveOpen)
            RefreshDarkroomTools(rendered);
    }

    private void RefreshDarkroomTools(FrameParams? rendered = null)
    {
        if (!IsTestStripOpen && TestStripTiles.Count > 0) _darkroomTools.ClearStrip(TestStripTiles);
        if (!IsGradeStripOpen && GradeStripTiles.Count > 0) _darkroomTools.ClearStrip(GradeStripTiles);
        if (IsHdCurveOpen && IsDarkroomWorkflow && !_suppressRender && !_disposed)
        {
            var settings = _darkroomSettings.Clone();
            if (ReviewingMeter && _meterFit is { GreyRgb.Length: 3 } fit) SetFit(settings,fit);
            HdPlotData = DarkroomPreviewHelpers.SampleHdCurve(settings, Monochrome);
        }
        if (!HasAnyDarkroomFloatingWindow || _suppressRender || _disposed || _interacting || !_paramsLoaded ||
            _previewWorking is not { } source || !(IsRingAroundOpen || IsTestStripOpen || IsGradeStripOpen))
        {
            _darkroomTools.Cancel();
            return;
        }

        var p = rendered ?? ForPreview(BuildParams());
        var tool = IsRingAroundOpen ? ProofTool.Ring : IsTestStripOpen ? ProofTool.Test : ProofTool.Grade;
        _darkroomTools.Schedule(source, _previewStamp, p, _colorPipelineVersion, _darkroomRoi, tool,
            RingAroundStepCc, TestStripStepCount, TestStripStepStops, TestStripSameRoiMode, DarkroomPaperGrade);
    }
}
