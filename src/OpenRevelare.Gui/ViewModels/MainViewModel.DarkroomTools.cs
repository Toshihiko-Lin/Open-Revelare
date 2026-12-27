using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Core;
using OpenRevelare.Gui.Interop;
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
    private double[]? _ringAroundOriginalU;
    public ObservableCollection<DarkroomRingAroundTileVm> RingAroundTiles { get; } = [];
    public ObservableCollection<DarkroomStripTileVm> TestStripTiles { get; } = [];
    public ObservableCollection<DarkroomStripTileVm> GradeStripTiles { get; } = [];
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
        else CancelRingAroundSession();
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
        if (_ringAroundOriginalU == null || (uint)index >= RingAroundTiles.Count) return;
        if (index == 0) return;
        _ringOffsets[(index - 1) / 2] += index % 2 == 1 ? RingAroundStepCc : -RingAroundStepCc;
        OnPropertyChanged(nameof(RingOffsets));
        _darkroomSettings.EnlargerLogExposure = [.. RingAroundTiles[index].EnlargerLogExposure];
        NotifyPaper();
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
        else if (RingAroundTiles.Count > 0) ClearRing();
        if (original == null || original.SequenceEqual(ExposureU)) return;
        _darkroomSettings.EnlargerLogExposure = original;
        NotifyPaper();
        ScheduleRender(markEdit: false);
    }
    public void ApplyTestStripStep(DarkroomTestStripStep step) => DarkroomAction(() => EnlargerExposureStops = step.ExposureStops);
    public void SelectGradeStripGrade(double grade)
    {
        if (IsDarkroomMonochromePaper) DarkroomAction(() => SetDarkroomPaperGrade(grade));
    }

    private void ClearRing()
    {
        foreach (var tile in RingAroundTiles) tile.Thumbnail?.Dispose();
        RingAroundTiles.Clear();
    }
    private static void ClearStrip(ObservableCollection<DarkroomStripTileVm> strip)
    {
        foreach (var tile in strip) tile.Thumbnail.Dispose();
        strip.Clear();
    }

    private void RefreshDarkroomTools()
    {
        if (!IsTestStripOpen && TestStripTiles.Count > 0) ClearStrip(TestStripTiles);
        if (!IsGradeStripOpen && GradeStripTiles.Count > 0) ClearStrip(GradeStripTiles);
        if (!HasAnyDarkroomFloatingWindow || _suppressRender || _disposed) return;
        if (IsHdCurveOpen) HdPlotData = DarkroomPreviewHelpers.SampleHdCurve(_darkroomSettings, Monochrome);
        if (_interacting || !_paramsLoaded || !(IsRingAroundOpen || IsTestStripOpen || IsGradeStripOpen)) return;
        RunSynchronousRender(RenderDarkroomTiles);
    }

    private RenderCacheKey? _lastTileKey;
    private void RefreshChangedTiles(FrameParams rendered)
    {
        if (HasAnyDarkroomFloatingWindow && (IsRingAroundOpen || IsTestStripOpen || IsGradeStripOpen)
            && _lastTileKey != PreviewParametersKey.Render(rendered, _colorPipelineVersion))
            RefreshDarkroomTools();
    }

    private void RenderDarkroomTiles()
    {
        var p = ForPreview(BuildParams());
        if (CurrentFilm(p) is not { } film) return;
        p.HdrPeakNits = 0;
        _lastTileKey = PreviewParametersKey.Render(p, _colorPipelineVersion);
        p.OutputSpace = "sRGB";
        WriteableBitmap Tile((double X, double Y, double W, double H)? roi) => BitmapConvert.ToBitmap(
            DarkroomPreviewHelpers.RenderPreparedTile(film, p, ColorManagement, roi, 160).Pixels);
        if (IsRingAroundOpen)
        {
            ClearRing();
            foreach (var candidate in DarkroomPreviewHelpers.BuildRingAroundCandidates(ExposureU, RingAroundStepCc))
            {
                p.DarkroomSettings.EnlargerLogExposure = candidate.EnlargerLogExposure;
                RingAroundTiles.Add(new(candidate.Label, candidate.EnlargerLogExposure, Tile(_darkroomRoi), candidate.Label == "0"));
            }
        }
        if (IsTestStripOpen)
        {
            ClearStrip(TestStripTiles);
            OnPropertyChanged(nameof(TestStripSteps));
            var steps = TestStripSteps;
            var (x, y, w, h) = _darkroomRoi ?? (0d, 0d, 1d, 1d);
            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                var roi = TestStripSameRoiMode ? _darkroomRoi ?? (.32, .15, .36, .7)
                    : (x + i * w / steps.Count, y, Math.Min(w / steps.Count, 1 - (x + i * w / steps.Count)), h);
                p.DarkroomSettings.EnlargerLogExposure = FromHead(Head with { ExposureStops = step.ExposureStops });
                string offset = step.OffsetStops == 0 ? Loc.T("当前")
                    : FormattableString.Invariant($"{step.OffsetStops:+0.##;-0.##}").Replace("0.5", "½").Replace("0.25", "¼").Replace("0.75", "¾");
                var label = FormattableString.Invariant($"{offset}{Environment.NewLine}{step.TimerSeconds:0.0} s");
                TestStripTiles.Add(new(label, Tile(roi), step.OffsetStops == 0, step));
            }
        }
        if (IsGradeStripOpen)
        {
            ClearStrip(GradeStripTiles);
            p.DarkroomSettings.EnlargerLogExposure = ExposureU;
            for (int grade = -1; grade <= 5; grade++)
            {
                p.DarkroomSettings.PaperGrade = grade;
                GradeStripTiles.Add(new(GradeLabel(grade), Tile(_darkroomRoi), DarkroomPaperGrade == grade, Grade: grade));
            }
        }
    }
}
