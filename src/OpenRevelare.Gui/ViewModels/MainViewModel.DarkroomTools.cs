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
            HdPlotData = DarkroomPreviewHelpers.SampleHdCurve(_darkroomSettings, Monochrome);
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
