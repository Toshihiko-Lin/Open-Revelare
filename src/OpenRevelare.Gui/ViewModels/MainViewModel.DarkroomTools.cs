using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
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
    private readonly WallCollection<DarkroomRingAroundTileVm> _ringTiles = [];
    private readonly WallCollection<DarkroomStripTileVm> _testTiles = [], _gradeTiles = [];
    public ObservableCollection<DarkroomRingAroundTileVm> RingAroundTiles => _ringTiles;
    public ObservableCollection<DarkroomStripTileVm> TestStripTiles => _testTiles;
    public ObservableCollection<DarkroomStripTileVm> GradeStripTiles => _gradeTiles;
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
        else if (RingAroundTiles.Count > 0) ClearRing();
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

    private enum ProofTool { Ring, Test, Grade }
    private sealed record TileKey(WorkingFrame Source, SourceStamp? Stamp,
        (double X, double Y, double W, double H)? Roi, ProofTool Tool, RenderCacheKey Render,
        double RingStep, int StepCount, double StepStops, bool SameRoi, double PaperGrade);
    private TileKey? _lastTileKey, _pendingTileKey;
    private CancellationTokenSource? _darkroomToolsCts;
    internal Task DarkroomToolsTask { get; private set; } = Task.CompletedTask;
    internal Action<WriteableBitmap>? DarkroomTileRenderedForTest { get; set; }

    private void CancelDarkroomTools()
    {
        _darkroomToolsCts?.Cancel();
        _darkroomToolsCts = null;
        _pendingTileKey = null;
    }

    private void ClearRing()
    {
        if (_lastTileKey?.Tool == ProofTool.Ring) _lastTileKey = null;
        foreach (var tile in RingAroundTiles) Retire(tile.Thumbnail);
        RingAroundTiles.Clear();
    }

    private void ClearStrip(ObservableCollection<DarkroomStripTileVm> strip)
    {
        if (_lastTileKey?.Tool == (strip == TestStripTiles ? ProofTool.Test : ProofTool.Grade)) _lastTileKey = null;
        foreach (var tile in strip) Retire(tile.Thumbnail);
        strip.Clear();
    }

    private void RefreshChangedTiles(FrameParams rendered)
    {
        if (HasAnyDarkroomFloatingWindow && !IsHdCurveOpen)
            RefreshDarkroomTools(rendered);
    }

    private void RefreshDarkroomTools(FrameParams? rendered = null)
    {
        if (!IsTestStripOpen && TestStripTiles.Count > 0) ClearStrip(TestStripTiles);
        if (!IsGradeStripOpen && GradeStripTiles.Count > 0) ClearStrip(GradeStripTiles);
        if (IsHdCurveOpen && IsDarkroomWorkflow && !_suppressRender && !_disposed)
            HdPlotData = DarkroomPreviewHelpers.SampleHdCurve(_darkroomSettings, Monochrome);
        if (!HasAnyDarkroomFloatingWindow || _suppressRender || _disposed || _interacting || !_paramsLoaded ||
            _previewWorking is not { } source || !(IsRingAroundOpen || IsTestStripOpen || IsGradeStripOpen))
        {
            CancelDarkroomTools();
            return;
        }

        var p = rendered ?? ForPreview(BuildParams());
        p.HdrPeakNits = 0;
        var tool = IsRingAroundOpen ? ProofTool.Ring : IsTestStripOpen ? ProofTool.Test : ProofTool.Grade;
        var key = new TileKey(source, _previewStamp, _darkroomRoi, tool, PreviewParametersKey.Render(p, _colorPipelineVersion),
            RingAroundStepCc, TestStripStepCount, TestStripStepStops, TestStripSameRoiMode, DarkroomPaperGrade);
        if (_pendingTileKey == key) return;
        CancelDarkroomTools();
        if (_lastTileKey == key) return;
        _pendingTileKey = key;
        _darkroomToolsCts = new();
        DarkroomToolsTask = RenderDarkroomToolsAsync(key, p.Clone(), _darkroomToolsCts);
    }

    private async Task RenderDarkroomToolsAsync(TileKey key, FrameParams p, CancellationTokenSource generation)
    {
        var ct = generation.Token;
        var ring = new List<DarkroomRingAroundTileVm>();
        var strip = new List<DarkroomStripTileVm>();
        bool published = false;
        try
        {
            await Task.Delay(50, ct);
            await Task.Run(() => RenderDarkroomTiles(key, p, ring, strip, ct), ct);
            ct.ThrowIfCancellationRequested();
            void Publish()
            {
                if (_disposed || generation != _darkroomToolsCts || ct.IsCancellationRequested ||
                    !ReferenceEquals(key.Source, _previewWorking) || key.Stamp is { IsCurrent: false }) return;
                _lastTileKey = key;
                published = true;
                if (key.Tool == ProofTool.Ring)
                {
                    foreach (var tile in _ringTiles) Retire(tile.Thumbnail);
                    _ringTiles.Replace(ring);
                }
                else
                {
                    var target = key.Tool == ProofTool.Test ? _testTiles : _gradeTiles;
                    foreach (var tile in target) Retire(tile.Thumbnail);
                    target.Replace(strip);
                    if (key.Tool == ProofTool.Test) OnPropertyChanged(nameof(TestStripSteps));
                }
            }
            if (Dispatcher.UIThread.CheckAccess()) Publish();
            else await Dispatcher.UIThread.InvokeAsync(Publish);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (!_disposed && generation == _darkroomToolsCts) ReportRenderFailure(ex); }
        finally
        {
            if (!published)
            {
                foreach (var tile in ring) tile.Thumbnail?.Dispose();
                foreach (var tile in strip) tile.Thumbnail.Dispose();
            }
            if (_darkroomToolsCts == generation)
            {
                _darkroomToolsCts = null;
                _pendingTileKey = null;
            }
            generation.Dispose();
        }
    }

    private void RenderDarkroomTiles(TileKey key, FrameParams p, List<DarkroomRingAroundTileVm> ring,
        List<DarkroomStripTileVm> strip, CancellationToken ct)
    {
        var film = _filmPreviews.GetOrPrepareFilm(key.Source, p, key.Render.Film.Version, ct, key.Stamp)!;
        p.OutputSpace = "sRGB";
        WriteableBitmap Tile((double X, double Y, double W, double H)? roi)
        {
            ct.ThrowIfCancellationRequested();
            var rendered = DarkroomPreviewHelpers.RenderPreparedTile(film, p, ColorManagement, roi, 160);
            ct.ThrowIfCancellationRequested();
            return BitmapConvert.ToBitmap(rendered.Pixels);
        }

        var center = p.DarkroomSettings.EnlargerLogExposure;
        if (key.Tool == ProofTool.Ring)
        {
            foreach (var candidate in DarkroomPreviewHelpers.BuildRingAroundCandidates(center, key.RingStep))
            {
                p.DarkroomSettings.EnlargerLogExposure = candidate.EnlargerLogExposure;
                ring.Add(new(candidate.Label, candidate.EnlargerLogExposure, Tile(key.Roi), candidate.Label == "0"));
                DarkroomTileRenderedForTest?.Invoke(ring[^1].Thumbnail!);
            }
        }
        else if (key.Tool == ProofTool.Test)
        {
            var head = DarkroomEnlargerMath.ToSubtractiveYmc(center);
            var steps = DarkroomPreviewHelpers.BuildTestStripSteps(head.ExposureStops, key.StepCount, key.StepStops);
            var (x, y, w, h) = key.Roi ?? (0d, 0d, 1d, 1d);
            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                var roi = key.SameRoi ? key.Roi ?? (.32, .15, .36, .7)
                    : (x + i * w / steps.Count, y, Math.Min(w / steps.Count, 1 - (x + i * w / steps.Count)), h);
                p.DarkroomSettings.EnlargerLogExposure = FromHead(head with { ExposureStops = step.ExposureStops });
                string offset = step.OffsetStops == 0 ? Loc.T("当前")
                    : FormattableString.Invariant($"{step.OffsetStops:+0.##;-0.##}").Replace("0.5", "½").Replace("0.25", "¼").Replace("0.75", "¾");
                var label = FormattableString.Invariant($"{offset}{Environment.NewLine}{step.TimerSeconds:0.0} s");
                strip.Add(new(label, Tile(roi), step.OffsetStops == 0, step));
                DarkroomTileRenderedForTest?.Invoke(strip[^1].Thumbnail);
            }
        }
        else
        {
            for (int grade = -1; grade <= 5; grade++)
            {
                p.DarkroomSettings.PaperGrade = grade;
                strip.Add(new(GradeLabel(grade), Tile(key.Roi), key.PaperGrade == grade, Grade: grade));
                DarkroomTileRenderedForTest?.Invoke(strip[^1].Thumbnail);
            }
        }
    }
}
