using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    private CancellationTokenSource? _frameAutoBatch;

    public async Task AutoInvertFramesInRollAsync()
    {
        if (IsPositiveFilm || !HasImage || !_paramsLoaded || CurrentFrame is null || Frames.Count == 0) return;
        if (RollAnalysisProgress.Length > 0)
        {
            StatusText = Loc.T("请等整卷分析完成后再运行逐张校准。");
            return;
        }
        if (!TryBeginLongTask(Loc.T("正在逐张校准整卷 …"), out var owner)) return;

        _frameAutoBatch = owner;
        var ct = owner.Token;
        var roll = _roll;
        try
        {
            CommitLiveParams(CurrentFrame);
            int editVersion = _editVersion;
            long projectRevision = _projectRevision;
            var frames = Frames.ToArray();
            var pipelineVersion = _colorPipelineVersion;
            var inputAssumption = _tiffInputAssumption;
            var results = new List<(RollFrame Frame, SourceStamp? Source, FrameAutoResult Result)>();
            var boardMeasurements = new Dictionary<RollFrame, Func<ImageBuffer?, double?>>();
            var referenceCuts = new Dictionary<RollFrame, Lazy<double?>>();
            string? lastFailure = null;

            for (int i = 0; i < frames.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var frame = frames[i];
                ReportLongTask(Loc.F($"逐张校准 {i + 1}/{frames.Length} · {frame.FileName}"));
                try
                {
                    FrameParams p = frame.Params.Clone();
                    var box = SplitCropOf(frame);
                    var crop = box is { } b && SplitRectOf(frame) is { } rect ? Relative(rect, b) : p.CropRect;
                    var entry = await PreviewAsync(frame.Path, box, pipelineVersion, inputAssumption).WaitAsync(ct);
                    // Match the single-frame board measurement. The middle and last source
                    // references recur, so measure each of those only once for the batch.
                    Func<ImageBuffer?, double?>[] samples = p.SprocketEnabled ? [] : BoardCutSampleFrames(frame)
                        .Select(sample =>
                        {
                            if (!boardMeasurements.TryGetValue(sample, out var measure))
                                boardMeasurements[sample] = measure = PrepareBoardCutMeasurement(sample, useLivePreview: false);
                            if (ReferenceEquals(sample, frame)) return measure;
                            if (!referenceCuts.TryGetValue(sample, out var cut))
                                referenceCuts[sample] = cut = new(() => TryMeasureBoardReference(measure));
                            return _ => cut.Value;
                        }).ToArray();
                    var result = await Task.Run(() =>
                    {
                        entry.Source?.RequireCurrent();
                        ImageBuffer raw = entry.Working.Pixels;
                        double? cut = p.SprocketEnabled ? p.SprocketThreshold ?? 0.9 : null;
                        foreach (var measure in samples)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (measure(raw) is { } value && (cut is null || value > cut)) cut = value;
                        }
                        ct.ThrowIfCancellationRequested();
                        ImageBuffer values = Stage1Source(raw, p);
                        var (baseTransmittance, physicalBase) = EstimateFrameBase(raw,
                            ReferenceEquals(raw, values) ? null : values, cut, useMode: true, allowNeutralCarrier: p.Monochrome);
                        double[] dMin = TBaseToDensity(baseTransmittance);
                        ImageBuffer mask = crop is { } c ? Geometry.ApplyCrop(raw, c) : raw;
                        ImageBuffer keptValues = crop is { } r ? Geometry.ApplyCrop(values, r) : values;
                        var (span, estimate) = EstimateFrameHighlight(mask, keptValues, dMin, cut, positiveWithBorder: false);
                        if (span is null) throw new InvalidOperationException(Loc.T("这一帧测不到可用的高光。"));
                        return new FrameAutoResult(dMin, AddDMin(span, dMin), physicalBase, estimate);
                    }, ct);
                    results.Add((frame, entry.Source, result));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { lastFailure = $"{frame.FileName} · {ex.Message}"; }
            }

            ct.ThrowIfCancellationRequested();
            if (_disposed || !ReferenceEquals(_roll, roll)) return;
            if (editVersion != _editVersion || projectRevision != _projectRevision || !frames.SequenceEqual(Frames))
            {
                StatusText = Loc.T("校准期间底片设置已改变，逐张校准结果未应用。");
                return;
            }

            for (int i = results.Count - 1; i >= 0; i--)
            {
                var (frame, source, _) = results[i];
                if (source is null || source.IsCurrent) continue;
                lastFailure = Loc.F($"处理期间原片已改变，请重试：{frame.FileName}");
                results.RemoveAt(i);
            }

            if (results.Count > 0)
            {
                CommitUndo();
                foreach (var (frame, _, result) in results)
                {
                    FrameParams p = frame.Params.Clone();
                    p.DMinPerChannel = result.DMin;
                    p.DMaxPerChannel = result.DMax;
                    p.BlackPoint = WbMath.BlackSliderToPoint(0);
                    p.WhitePoint = WbMath.WhiteSliderToPoint(0);
                    frame.Params = p;
                    SetThumbnail(frame, null);
                    if (ReferenceEquals(frame, CurrentFrame)) ApplyCurrentFrameAutoResult(result);
                }
                MarkEdit();
                CommitUndo();
                ScheduleRender(markEdit: false);
                RestartThumbnails();
            }

            int failed = frames.Length - results.Count;
            StatusText = failed == 0
                ? Loc.F($"逐张校准完成（{results.Count} 帧）")
                : Loc.F($"逐张校准完成（{results.Count} 帧成功，{failed} 帧保留原参数）：{lastFailure}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (!_disposed && ReferenceEquals(_roll, roll)) StatusText = Loc.T("逐张校准已取消，未应用结果。");
        }
        catch (Exception ex) { StatusText = Loc.F($"逐张校准失败：{ex.Message}"); }
        finally
        {
            _frameAutoBatch = null;
            EndLongTask(owner);
        }
    }

    private static double? TryMeasureBoardReference(Func<ImageBuffer?, double?> measure)
    {
        try { return measure(null); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private void ApplyCurrentFrameAutoResult(FrameAutoResult result)
    {
        _suppressRender = true;
        try
        {
            DMinPerChannel = result.DMin;
            DMaxPerChannel = result.DMax;
            Black = 0;
            White = 0;
        }
        finally { _suppressRender = false; }
        _filmBaseSampled = true;
        _calibrationDiagnosticsRollWide = false;
        _rollBaseCalibration = null;
        FilmBaseText = result.PhysicalBase ? "" : Loc.T("⚠ 未测到裸露片基——自动结果只是画面最亮处，建议手动【片基采样】");
        UpdateHighlightConfidence(result.Highlight, usedFallback: result.Highlight is null, rollWide: false);
        SetSmartCastFeedback(null);
    }

    private sealed record FrameAutoResult(double[] DMin, double[] DMax, bool PhysicalBase,
        HighlightEndpointEstimate? Highlight);
}
