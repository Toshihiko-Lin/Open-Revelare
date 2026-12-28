using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    internal Func<ImageBuffer, (ImageBuffer Input, ImageBuffer Output)>? DeepWbRunnerOverride { get; set; }

    private async Task<bool> EnsureBalanceRunnerAsync()
    {
        if (DeepWbRunnerOverride != null) return true;
        RefreshDeepWbAvailability();
        return IsDeepWbInstalled || await InstallDeepWbAsync();
    }

    private static void Center(double[] values)
    {
        double average = Mean(values);
        for (int c = 0; c < 3; ++c) values[c] -= average;
    }

    private double[] ChromaStep(ImageBuffer proxy)
    {
        var (input, output) = DeepWbRunnerOverride is { } run ? run(proxy) : GetDeepWb().CorrectOnce(proxy);
        var (before, after) = MeanLinearHighlight(input, output);
        var delta = new double[3];
        for (int c = 0; c < 3; ++c)
        {
            delta[c] = Math.Log10(Math.Max(after[c], 1e-8) / Math.Max(before[c], 1e-8));
            if (!double.IsFinite(delta[c])) throw new InvalidDataException(Loc.T("模型返回无效色彩。"));
        }
        Center(delta);
        return delta;
    }

    // Target the analytic response only. Never neutralize a print stock or the user's finish.
    private static void NeutralProxy(FrameParams p, bool di)
    {
        p.RenderWorkflow = di ? RenderWorkflowMode.CinemaDi : RenderWorkflowMode.Modern;
        p.OutputIntent = OutputIntent.Basic;
        p.OutputSpace = "sRGB";
        p.HdrPeakNits = 0;
        p.ModernSettings = new();
        p.CinemaDiSettings = di ? new() { PrintExposureEv = p.PrintExposureEv, PrintContrast = p.PrintContrast } : new();
    }

    public Task AutoModernWbAiAsync() => BalanceFrameAsync(di: false);
    public Task AutoDiPrinterLightsAiAsync() => BalanceFrameAsync(di: true);

    public void SampleDarkroomGrey(double x, double y, double w, double h, bool anchorMidGrey = false)
    {
        if (!IsDarkroomColorPaper || !_paramsLoaded) return;
        TrySample(Loc.T("灰条吸管"), () =>
        {
            if (CurrentFilm(ForPreview(BuildParams())) is not { } film) return;
            var (left, top, right, bottom) = PixelBounds(film.Width, film.Height, (x, y, w, h));
            var sample = new double[3];
            int count = 0;
            for (int row = top; row < bottom; row++)
            for (int col = left; col < right; col++)
            {
                int i = row * film.Width + col;
                if (!film.FillMask.IsEmpty && film.FillMask[i]) continue;
                var v = film.Density.Slice(3 * i, 3);
                if (!float.IsFinite(v[0] + v[1] + v[2])) continue;
                for (int c = 0; c < 3; c++) sample[c] += v[c];
                count++;
            }
            if (count < 3) { StatusText = Loc.T("有效像素不足，请选择更大的中性区域。"); return; }
            for (int c = 0; c < 3; c++) sample[c] /= count;
            DarkroomAction(() => SetExposure(DarkroomEnlargerMath.SolveNeutralGreyFilter(
                sample, _darkroomSettings, ActivePaper, anchorMidGrey)));
        });
    }

    public async Task AutoDarkroomFilterAiAsync()
    {
        if (!IsDarkroomColorPaper || Monochrome || !_paramsLoaded || CurrentFrame is not { } target ||
            _previewWorking is not { } source) return;
        CancelRingAroundSession();
        var roll = _roll;
        var targetId = target.FrameId;
        var stamp = _previewStamp;
        int edit = _editVersion, frameToken = _switchToken;
        var p = ForPreview(BuildParams());
        var paper = ActivePaper;
        if (!await EnsureBalanceRunnerAsync() || !TryBeginLongTask(Loc.T("正在分析色偏 …"), out var owner)) return;
        try
        {
            var ct = owner.Token;
            var next = await Task.Run(() =>
            {
                var film = _filmPreviews.GetOrPrepareFilm(source, p, ColorPipelineVersion.DiV3, ct, stamp)
                    ?? throw new InvalidOperationException(Loc.T("底片预览不可用。"));
                p.OutputSpace = "sRGB";
                p.HdrPeakNits = 0;
                p.DarkroomSettings.Finish = new();
                var u = p.DarkroomSettings.EnlargerLogExposure;
                double previous = double.PositiveInfinity;
                for (int round = 0; round < 8; round++)
                {
                    ct.ThrowIfCancellationRequested();
                    var proxy = DarkroomPreviewHelpers.RenderPreparedTile(film, p, ColorManagement, maxLongEdge: 512).Pixels;
                    var (input, output) = DeepWbRunnerOverride is { } run ? run(proxy) : GetDeepWb().CorrectOnce(proxy);
                    var delta = DarkroomEnlargerMath.ComputeSmartFilterDeltaFromSrgbPair(
                        input.Data, output.Data, p.DarkroomSettings, paper);
                    double peak = delta.Max(v => Math.Abs(v));
                    if (peak < .001 || previous - peak < .0003) break;
                    previous = peak;
                    for (int c = 0; c < 3; c++) u[c] += delta[c];
                }
                return u;
            }, ct);
            ct.ThrowIfCancellationRequested();
            if (_disposed || !ReferenceEquals(roll, _roll) || edit != _editVersion || frameToken != _switchToken ||
                !IsDarkroomColorPaper || CurrentFrame?.FrameId != targetId || stamp != _previewStamp ||
                stamp is { IsCurrent: false } || IsRingAroundOpen || !ReferenceEquals(source, _previewWorking))
            {
                StatusText = Loc.T("照片或调整已改变，已丢弃分析结果。");
                return;
            }
            DarkroomAction(() => SetExposure(next));
            StatusText = Loc.T("智能滤色完成。");
        }
        catch (OperationCanceledException) { StatusText = Loc.T("分析已取消。"); }
        catch (Exception ex) { StatusText = Loc.T("智能色偏修正失败：") + ex.Message; }
        finally { EndLongTask(owner); }
    }

    private async Task BalanceFrameAsync(bool di)
    {
        if (!(di ? IsCinemaDiWorkflow : IsModernWorkflow) || Monochrome || !_paramsLoaded ||
            CurrentFrame is not { } target || _previewWorking is not { } source) return;
        var roll = _roll;
        var targetId = target.FrameId;
        int edit = _editVersion;
        var workflow = _renderWorkflow;
        var stamp = _previewStamp;
        var p = ForPreview(BuildParams());
        if (!await EnsureBalanceRunnerAsync() || !TryBeginLongTask(Loc.T("正在分析色偏 …"), out var owner)) return;
        try
        {
            var ct = owner.Token;
            var result = await Task.Run(() =>
            {
                var film = _filmPreviews.GetOrPrepareFilm(source, p, ColorPipelineVersion.DiV3, ct, stamp)
                    ?? throw new InvalidOperationException(Loc.T("底片预览不可用。"));
                return SolveBalance(film, p, di, ct);
            }, ct);
            ct.ThrowIfCancellationRequested();
            if (_disposed || !ReferenceEquals(roll, _roll) || edit != _editVersion || workflow != _renderWorkflow ||
                !CanChooseRenderWorkflow || Monochrome || !Frames.Any(f => f.FrameId == targetId) || stamp is { IsCurrent: false })
            {
                StatusText = Loc.T("照片或调整已改变，已丢弃分析结果。");
                return;
            }
            CommitUndo();
            bool live = CurrentFrame == target && _paramsLoaded;
            bool limited = result.Limited;
            if (di)
            {
                if (live) LoadDiPrintGrade(p.PrintExposureEv, result.Best, p.PrintContrast);
                else target.Params.PrinterLights = result.Best;
            }
            else
            {
                var (temp, tint, clamped) = BalanceSliders(result.Best);
                limited = clamped;
                if (live) SetBalance(temp, tint);
                else target.Params.WbGains = WbMath.TempTintToGains(temp, tint);
            }
            InvalidatePositiveThumbnail(target);
            MarkEdit();
            CommitUndo();
            if (live) ScheduleRender(markEdit: false);
            else RestartThumbnails();
            StatusText = Loc.F($"{target.FileName} · {result.Rounds} 轮 · 残差 {result.Deviation:F4}")
                + (result.Deviation < .01 ? Loc.T(" · 已收敛") : Loc.T(" · 未完全收敛"))
                + (limited ? di ? Loc.T(" · 已限制到 ±24 点") : Loc.T(" · 已限制到 ±250") : "");
        }
        catch (OperationCanceledException) { StatusText = Loc.T("分析已取消。"); }
        catch (Exception ex) { StatusText = Loc.T("智能色偏修正失败：") + ex.Message; }
        finally { EndLongTask(owner); }
    }

    private (double[] Best, double Deviation, int Rounds, bool Limited) SolveBalance(
        PreparedFilmFrame film, FrameParams p, bool di, CancellationToken ct)
    {
        double[] trial = di ? p.PrinterLights : p.WbGains;
        bool limited = di && BoundLights(trial);
        if (!di) NormalizeGains(trial);
        NeutralProxy(p, di);
        double slope = ColorPipeline.ResponseGamma / (Math.Pow(2, p.PrintContrast) *
            FrameParams.CineonCodesPerPrinterPoint * FrameParams.CineonDensityPerCode);
        double previous = double.PositiveInfinity, minimum = previous;
        double[] best = [.. trial];
        int rounds = 0;
        while (rounds < 12)
        {
            ct.ThrowIfCancellationRequested();
            rounds++;
            if (di) p.PrinterLights = trial;
            else p.WbGains = trial;
            var image = Pipeline.RenderPreparedFilm(film, p, ColorPipelineVersion.DiV3, ColorManagement).Pixels;
            var delta = ChromaStep(image);
            double deviation = delta.Max(v => Math.Abs(v));
            if (deviation <= minimum) { minimum = deviation; best = [.. trial]; }
            if (deviation < .005 || previous - deviation < .0003) break;
            previous = deviation;
            for (int c = 0; c < 3; c++)
                trial[c] = di ? trial[c] + delta[c] * slope : trial[c] * Math.Pow(10, delta[c]);
            if (di) limited |= BoundLights(trial);
            else NormalizeGains(trial);
        }
        return (best, minimum, rounds, limited);

        static void NormalizeGains(double[] gains)
        {
            double scale = Math.Cbrt(gains[0] * gains[1] * gains[2]);
            if (!(scale > 0) || !double.IsFinite(scale)) throw new InvalidDataException(Loc.T("白平衡增益无效。"));
            for (int c = 0; c < 3; c++) gains[c] /= scale;
        }
    }

    internal static RollFrame[] SlopeSamples(IEnumerable<RollFrame> frames)
    {
        var unique = frames.DistinctBy(f => f.PhysicalFrameId).ToArray();
        if (unique.Length <= 8) return unique;
        return Enumerable.Range(0, 8).Select(i => unique[(int)Math.Round(i * (unique.Length - 1) / 7d)]).ToArray();
    }

    public async Task AutoRollSlopeAiAsync()
    {
        if (!CanMutateCalibration("智能整卷斜率标定") || !CanChooseRenderWorkflow || Monochrome || Frames.Count == 0) return;
        var roll = _roll;
        int revision = CalibrationRevision, edit = _editVersion;
        var project = _projectSession.Revision;
        var baseline = _rollCalibration.Baseline.Clone();
        var samples = SlopeSamples(Frames);
        var assumption = _tiffInputAssumption;
        if (!await EnsureBalanceRunnerAsync() || !TryBeginLongTask(Loc.T("智能整卷斜率标定 …"), out var owner)) return;
        try
        {
            var ct = owner.Token;
            var estimates = new List<double[]>();
            var stamps = new List<SourceStamp>();
            foreach (var frame in samples)
            {
                ct.ThrowIfCancellationRequested();
                var box = SplitCropOf(frame);
                var p = frame == CurrentFrame && _paramsLoaded ? CurrentParamsForStorage() : frame.Params.Clone();
                p.CalibrationOverride = null;
                baseline.ApplyTo(p);
                NeutralProxy(p, false);
                try
                {
                    var entry = await PreviewAsync(frame.Path, box, ColorPipelineVersion.DiV3, assumption).WaitAsync(ct);
                    var regional = ForRegion(p, frame, box, entry.Working.Pixels);
                    var estimate = await Task.Run(() => MeasureSlope(entry.Working, regional, ct), ct);
                    if (estimate == null) continue;
                    if (entry.Source is { } stamp) stamps.Add(stamp);
                    estimates.Add(estimate);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
                {
                    System.Diagnostics.Debug.WriteLine(ex.Message);
                }
            }
            ct.ThrowIfCancellationRequested();
            if (_disposed || !ReferenceEquals(_roll, roll) || !CanChooseRenderWorkflow || CalibrationLocked ||
                CalibrationRevision != revision || _projectSession.Revision != project || _editVersion != edit ||
                !samples.SequenceEqual(SlopeSamples(Frames)) || stamps.Any(s => !s.IsCurrent))
            {
                StatusText = Loc.T("胶卷或校准已改变，已丢弃分析结果。");
                return;
            }
            var (delta, count, confidence) = AggregateSlopes(estimates, samples.Length);
            if (count < Math.Min(2, samples.Length) || confidence < .40)
            {
                StatusText = Loc.F($"有效样本不足（{count}/{samples.Length}），未修改整卷校准。");
                return;
            }
            for (int c = 0; c < 3; c++)
            {
                double min = baseline.DMinPerChannel[c], span = baseline.DMaxPerChannel[c] - min;
                baseline.DMaxPerChannel[c] = min + 1 / Math.Max(1 / span + delta[c], .001);
            }
            CommitUndo();
            CommitLiveParams(CurrentFrame);
            _rollCalibration.HealthSummary = Loc.F($"智能斜率标定 · {count}/{samples.Length} 帧 · 置信度 {confidence:P0}");
            SetBaseline(baseline, "deep_wb_roll_slope");
            if (CurrentFrame is { } current && !current.HasFrameOverride) LoadParams(current.Params);
            MarkEdit();
            CommitUndo();
            RestartThumbnails();
            StatusText = CalibrationHealthSummary;
        }
        catch (OperationCanceledException) { StatusText = Loc.T("分析已取消。"); }
        catch (Exception ex) { StatusText = Loc.T("智能斜率标定失败：") + ex.Message; }
        finally { EndLongTask(owner); }
    }

    private double[]? MeasureSlope(WorkingFrame working, FrameParams p, CancellationToken ct)
    {
        var raw = working.Pixels;
        var values = Stage1Source(raw, p);
        if (UnorientRect(p.CropRect, p) is { } crop)
        {
            raw = Geometry.ApplyCrop(raw, crop);
            values = Geometry.ApplyCrop(values, crop);
        }
        var high = FilmBase.HighlightDensityFromRoll([raw], p.TBase, p.SprocketEnabled ? p.SprocketThreshold : null, valueImages: [values]);
        var x = high.Select((d, c) => Math.Max(d - p.DMinPerChannel[c], .05)).ToArray();
        if (x.Max() < .08 || !x.All(double.IsFinite)) return null;
        var proxy = Pipeline.Render(working, p, ColorPipelineVersion.DiV3, ColorManagement).Pixels;
        int valid = 0;
        double sum = 0, squares = 0, sumG = 0;
        for (int i = 0; i < proxy.Data.Length; i += 3)
        {
            float r = proxy.Data[i], g = proxy.Data[i + 1], b = proxy.Data[i + 2];
            if (!(Math.Max(r, Math.Max(g, b)) < .99 && Math.Min(r, Math.Min(g, b)) > .005)) continue;
            valid++;
            sum += r - b; sumG += g - b;
            squares += (r - b) * (r - b) + (g - b) * (g - b);
        }
        if (valid < .15 * proxy.PixelCount || squares / valid - (sum * sum + sumG * sumG) / (valid * (double)valid) < 1e-8) return null;
        ct.ThrowIfCancellationRequested();
        var delta = ChromaStep(proxy);
        for (int c = 0; c < 3; c++) delta[c] *= ColorPipeline.ResponseGamma / (FrameParams.DiOutputRange * x[c]);
        Center(delta);
        return delta;
    }

    internal static (double[] Delta, int Count, double Confidence) AggregateSlopes(List<double[]> estimates, int sampled)
    {
        static double Median(IEnumerable<double> values)
        {
            var a = values.Order().ToArray();
            return a.Length == 0 ? 0 : (a[a.Length / 2] + a[(a.Length - 1) / 2]) / 2;
        }
        int[] channels = [0, 1, 2];
        var med = channels.Select(c => Median(estimates.Select(x => x[c]))).ToArray();
        var mad = channels.Select(c => Median(estimates.Select(x => Math.Abs(x[c] - med[c])))).ToArray();
        var kept = estimates.Where(x => channels.All(c => Math.Abs(x[c] - med[c]) <= Math.Max(3 * 1.4826 * mad[c], .05))).ToArray();
        var delta = channels.Select(c => Median(kept.Select(x => x[c]))).ToArray();
        Center(delta);
        return (delta, kept.Length, kept.Length / (double)Math.Max(1, sampled) / (1 + mad.Max()));
    }
}
