using OpenRevelare.Application;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    private ImageBuffer? _previewLogRaw;
    public PreviewObservationMode ObservationMode { get; private set; }
    public bool CanToggleLogView => CanChooseRenderWorkflow && HasImage;
    public bool ShowLogView => ObservationMode == PreviewObservationMode.CineonLog;

    public DiNodeId DiMonitorNode { get; private set; } = DiNodeId.OutputTrim;
    public bool IsDiNodeTapActive => IsCinemaDiWorkflow && DiMonitorNode != DiNodeId.OutputTrim;
    public bool CanMonitorDi => IsCinemaDiWorkflow && !IsFilmCalibrationOpen && HasImage;
    public bool CanStepDiBack => CanMonitorDi && DiMonitorNode > DiNodeId.FilmCal;
    public bool CanStepDiForward => CanMonitorDi && DiMonitorNode < DiNodeId.OutputTrim;

    public void StepDiBack()
    {
        if (CanStepDiBack) SetDiMonitorNode(DiMonitorNode - 1);
    }

    public void StepDiForward()
    {
        if (CanStepDiForward) SetDiMonitorNode(DiMonitorNode + 1);
    }

    public void ToggleDiNodeTap(int nodeIndex)
    {
        var node = (DiNodeId)nodeIndex;
        SetDiMonitorNode(node == DiMonitorNode ? DiNodeId.OutputTrim : node);
    }

    public void SetDiMonitorNode(DiNodeId node)
    {
        if (!CanMonitorDi || !Enum.IsDefined(node) || !EnsureCurrentPreviewSource()) return;
        Observe(node <= DiNodeId.PrinterLights ? PreviewObservationMode.CineonLog : PreviewObservationMode.Normal, node);
        if (_interacting) RenderInteractive();
        else RenderNow();
    }

    private void NotifyDiMonitor()
    {
        OnPropertyChanged(nameof(IsDiNodeTapActive));
        OnPropertyChanged(nameof(CanMonitorDi));
        OnPropertyChanged(nameof(CanStepDiBack));
        OnPropertyChanged(nameof(CanStepDiForward));
    }

    private void Observe(PreviewObservationMode mode, DiNodeId node = DiNodeId.OutputTrim)
    {
        bool modeChanged = ObservationMode != mode;
        bool nodeChanged = DiMonitorNode != node;
        if (!modeChanged && !nodeChanged) return;
        DiMonitorNode = node;
        if (_showingNegative && mode != PreviewObservationMode.Normal)
        {
            _savedPositive = null;
            _savedPositiveScene = null;
            _savedPositiveRenderedFrame = null;
        }
        ObservationMode = mode;
        _showingNegative = mode == PreviewObservationMode.Negative;
        _showingBeforeEdits = mode == PreviewObservationMode.BeforeEdits;
        if (!ShowLogView)
        {
            _previewLogRaw = null;
            _logUnderflow = _logOverflow = 0;
            if (Waveform?.IsCineonLog == true) Waveform = null;
        }
        if (nodeChanged)
        {
            OnPropertyChanged(nameof(DiMonitorNode));
            NotifyDiMonitor();
        }
        if (!modeChanged) return;
        OnPropertyChanged(nameof(ObservationMode));
        OnPropertyChanged(nameof(IsCalibrationDiagnosticNeutralPreview));
        OnPropertyChanged(nameof(ShowLogView));
        NotifyLogSignal();
    }

    public void ToggleLogView()
    {
        if (CanMonitorDi)
            SetDiMonitorNode(DiMonitorNode == DiNodeId.PrinterLights ? DiNodeId.OutputTrim : DiNodeId.PrinterLights);
        else if (ShowLogView) HideCineonLogView();
        else ShowCineonLogView();
    }

    public void ShowCineonLogView()
    {
        if (CanMonitorDi) { SetDiMonitorNode(DiNodeId.PrinterLights); return; }
        if (!CanToggleLogView || !EnsureCurrentPreviewSource()) return;
        Observe(PreviewObservationMode.CineonLog);
        if (_interacting) RenderInteractive();
        else RenderNow();
    }

    public void HideCineonLogView()
    {
        if (!ShowLogView) return;
        Observe(PreviewObservationMode.Normal);
        ScheduleRender(markEdit: false);
    }

    private PreparedFilmFrame? CurrentFilm(FrameParams p) => _previewWorking is { } source
        ? _filmPreviews.GetOrPrepareFilm(source, p, _colorPipelineVersion, CancellationToken.None, _previewStamp) : null;

    private sealed record LogMonitor(ImageBuffer Raw, float Underflow, float Overflow);

    private (CachedPreviewData, LogMonitor) PrepareLogView(WorkingFrame source, FrameParams p,
        ColorPipelineVersion version, SourceStamp? stamp, bool applyLights, CancellationToken ct)
    {
        var film = _filmPreviews.GetOrPrepareFilm(source, p, version, ct, stamp)!;
        var raw = new ImageBuffer(film.Width, film.Height, film.Density.ToArray());
        LogEncoding.ToCineonDi(raw.Data, applyLights ? p : null);
        ct.ThrowIfCancellationRequested();
        var proxy = new ImageBuffer(raw.Width, raw.Height);
        int under = 0, over = 0, total = 0;
        Parallel.For(0, raw.Height, new ParallelOptions { CancellationToken = ct }, y =>
        {
            int low = 0, high = 0, finite = 0;
            int end = (y + 1) * raw.Width * 3;
            for (int i = y * raw.Width * 3; i < end; i++)
            {
                float v = raw.Data[i];
                proxy.Data[i] = Math.Clamp(v, 0, 1);
                if (!float.IsFinite(v)) continue;
                finite++;
                if (v < 0) low++;
                if (v > 1) high++;
            }
            Interlocked.Add(ref under, low);
            Interlocked.Add(ref over, high);
            Interlocked.Add(ref total, finite);
        });
        float Percent(int count) => total > 0 ? count * 100f / total : 0;
        var profile = BuiltInColorProfiles.For(ColorSpaces.Srgb, ProfileRole.Output);
        var encoding = new CharacterizedPixelEncoding(profile, ColorReference.DisplayReferred,
            TransferState.ProfileEncoded, NumericRange.Normalized);
        var recipe = new OutputRecipe(version, profile, RenderingIntent.RelativeColorimetric,
            false, "Cineon diagnostic SDR proxy", string.Empty, false) { SignalKind = RenderSignalKind.DisplayReferred };
        var rendered = new RenderedFrame(proxy, encoding, recipe,
            new RenderFingerprint.Unavailable(FingerprintUnavailableReason.TransientPreview));
        var scene = ConvertPreviewScene(rendered);
        ct.ThrowIfCancellationRequested();
        return (new(rendered, scene, HistogramData.FromFrame(rendered, 1)),
            new(raw, Percent(under), Percent(over)));
    }

    public void SampleDiNeutral((double X, double Y, double W, double H) rect)
    {
        if (IsCinemaDiWorkflow) TrySample(Loc.T("中性印片光"), () => SampleFilmNeutral(rect, di: true));
    }

    private void SampleFilmNeutral((double X, double Y, double W, double H) rect, bool di)
    {
        if (Monochrome) { StatusText = Loc.T("黑白胶片无需白平衡。"); return; }
        if (CurrentFilm(ForPreview(BuildParams())) is not { } film) return;
        var (x0, y0, x1, y1) = PixelBounds(film.Width, film.Height, rect);
        var mean = new double[3];
        int count = 0;
        var density = film.Density;
        var fill = film.FillMask;
        static double Read(float v, bool log) => log
            ? 1023d + Math.Log10(v) / FrameParams.CineonDensityPerCode
            : ColorPipeline.DecodeSceneLinearFromDensity(v);
        for (int y = y0; y < y1; y++)
        for (int x = x0; x < x1; x++)
        {
            int pixel = y * film.Width + x;
            if (!fill.IsEmpty && fill[pixel]) continue;
            int i = pixel * 3;
            double r = Read(density[i], di), green = Read(density[i + 1], di), b = Read(density[i + 2], di);
            if (!double.IsFinite(r + green + b) || (!di && Math.Min(r, Math.Min(green, b)) <= 0)) continue;
            mean[0] += r; mean[1] += green; mean[2] += b;
            count++;
        }
        if (count < 3 || (!di && mean.Min() / count < 1e-6))
        {
            StatusText = Loc.T("有效像素不足，请选择更大的中性区域。");
            return;
        }
        for (int c = 0; c < 3; ++c) mean[c] /= count;
        CommitUndo();
        if (di)
        {
            double target = Mean(mean);
            var points = mean.Select(q => (target - q) / FrameParams.CineonCodesPerPrinterPoint).ToArray();
            bool limited = BoundLights(points);
            LoadDiPrintGrade(_printExposureEv, points, _printContrast);
            StatusText = limited ? Loc.T("印片光达到 ±24 点，仍有残余色偏。") : Loc.T("印片光已中和。");
        }
        else
        {
            double neutral = Math.Cbrt(mean[0] * mean[1] * mean[2]);
            var (temp, tint, limited) = BalanceSliders(mean.Select(v => neutral / v).ToArray());
            SetBalance(temp, tint);
            StatusText = limited ? Loc.T("白平衡达到 ±250，仍有残余色偏。") : Loc.T("场景线性白平衡已中和。");
        }
        MarkEdit();
        CommitUndo();
        ScheduleRender(markEdit: false);
    }

    private static bool BoundLights(double[] points)
    {
        double offset = Mean(points);
        for (int c = 0; c < 3; ++c) points[c] -= offset;
        double peak = points.Max(v => Math.Abs(v));
        if (peak <= 24) return false;
        for (int c = 0; c < 3; ++c) points[c] = points[c] / peak * 24;
        return true;
    }

    private static (double Temp, double Tint, bool Limited) BalanceSliders(double[] gains)
    {
        var (t, h, _) = WbMath.GainsToTempTint(gains);
        double range = WbMath.WbRange;
        return (Math.Clamp(t, -range, range), Math.Clamp(h, -range, range), Math.Max(Math.Abs(t), Math.Abs(h)) > range);
    }

    private void SetBalance(double temp, double tint)
    {
        bool previous = _suppressRender;
        _suppressRender = true;
        try { Temp = temp; Tint = tint; _loadedWbGains = null; }
        finally { _suppressRender = previous; }
    }
}
