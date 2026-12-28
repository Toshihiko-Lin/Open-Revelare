using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    private CancellationTokenSource? _frameAutoBatch;

    public async Task AutoInvertFramesInRollAsync()
    {
        if (!CanMutateCalibration()) return;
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
            long projectRevision = _projectSession.Revision;
            var frames = Frames.ToArray();
            var pipelineVersion = _colorPipelineVersion;
            var inputAssumption = _tiffInputAssumption;
            var results = new List<PendingFrameAutoResult>();
            var referenceCuts = new Dictionary<RollFrame, MeasuredReferenceCut>();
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
                    var crop = box is { } b && SplitRectOf(frame) is { } rect
                        ? Relative(rect, b) : UnorientRect(p.CropRect, p);
                    var entry = await PreviewAsync(frame.Path, box, pipelineVersion, inputAssumption).WaitAsync(ct);
                    // Match the single-frame board measurement. The middle and last source
                    // references recur, so measure each of those only once for the batch.
                    var samples = p.SprocketEnabled ? [] : BoardCutSampleFrames(frame)
                        .Select(sample => (Frame: sample, Measure: ReferenceEquals(sample, frame) || !referenceCuts.ContainsKey(sample)
                            ? PrepareBoardCutMeasurement(sample, useLivePreview: false) : null)).ToArray();
                    var pending = await Task.Run(() =>
                    {
                        entry.Source?.RequireCurrent();
                        ImageBuffer raw = entry.Working.Pixels;
                        double? cut = p.SprocketEnabled ? p.SprocketThreshold ?? 0.9 : null;
                        var referenceSources = new List<SourceStamp>(2);
                        foreach (var (sample, measure) in samples)
                        {
                            ct.ThrowIfCancellationRequested();
                            double? sampleCut;
                            if (ReferenceEquals(sample, frame))
                            {
                                sampleCut = referenceCuts.TryGetValue(sample, out var cached)
                                    && cached.Source is { IsCurrent: true } source && source == entry.Source
                                    ? cached.Cut : measure!(raw);
                            }
                            else
                            {
                                if (!referenceCuts.TryGetValue(sample, out var reference))
                                    referenceCuts[sample] = reference = TryMeasureBoardReference(sample.Path, measure!);
                                if (reference.Source is { } stamp) referenceSources.Add(stamp);
                                sampleCut = reference.Cut;
                            }
                            if (sampleCut is { } value && (cut is null || value > cut)) cut = value;
                        }
                        ct.ThrowIfCancellationRequested();
                        ImageBuffer values = Stage1Source(raw, p);
                        var (baseTransmittance, physicalBase) = EstimateFrameBase(raw,
                            ReferenceEquals(raw, values) ? null : values, cut, useMode: true, allowNeutralCarrier: p.Monochrome);
                        double[] dMin = TBaseToDensity(baseTransmittance);
                        ImageBuffer mask = crop is { } c ? Geometry.ApplyCrop(raw, c) : raw;
                        ImageBuffer keptValues = crop is { } r ? Geometry.ApplyCrop(values, r) : values;
                        var (span, estimate) = EstimateFrameHighlight(mask, keptValues, dMin, cut,
                            HighlightEndpointPolicy.DomainOf(p.DecoupleMatrix, p.IsPositiveFilm), positiveWithBorder: false);
                        if (span is null) throw new InvalidOperationException(Loc.T("这一帧测不到可用的高光。"));
                        var result = new FrameAutoResult(dMin, AddDMin(span, dMin), physicalBase, estimate);
                        return new PendingFrameAutoResult(frame, entry.Source, referenceSources, p, result);
                    }, ct);
                    results.Add(pending);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { lastFailure = $"{frame.FileName} · {ex.Message}"; }
            }

            ct.ThrowIfCancellationRequested();
            if (_disposed || !ReferenceEquals(_roll, roll)) return;
            if (editVersion != _editVersion || projectRevision != _projectSession.Revision || !frames.SequenceEqual(Frames))
            {
                StatusText = Loc.T("校准期间底片设置已改变，逐张校准结果未应用。");
                return;
            }

            for (int i = results.Count - 1; i >= 0; i--)
            {
                var pending = results[i];
                try
                {
                    pending.Source?.RequireCurrent();
                    foreach (var reference in pending.ReferenceSources) reference.RequireCurrent();
                    CalibrationSources.RequireCurrent(pending.SnapshotParams);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    lastFailure = $"{pending.Frame.FileName} · {ex.Message}";
                    results.RemoveAt(i);
                }
            }

            if (!CanMutateCalibration()) return;
            if (results.Count > 0)
            {
                CommitUndo();
                _rollBaseCalibration = null;
                foreach (var (frame, _, _, _, result) in results)
                {
                    FrameParams p = frame.Params.Clone();
                    p.DMinPerChannel = result.DMin;
                    p.DMaxPerChannel = result.DMax;
                    if (CanChooseRenderWorkflow) p.CalibrationOverride = Rescue(p, "per_frame_auto");
                    else
                    {
                        p.BlackPoint = WbMath.BlackSliderToPoint(0);
                        p.WhitePoint = WbMath.WhiteSliderToPoint(0);
                    }
                    frame.Params = p;
                    InvalidatePositiveThumbnail(frame);
                    if (ReferenceEquals(frame, CurrentFrame) && _paramsLoaded) ApplyCurrentFrameAutoResult(result);
                }
                NotifyCalibrationState();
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

    private static MeasuredReferenceCut TryMeasureBoardReference(string path, Func<ImageBuffer?, double?> measure)
    {
        try
        {
            if (SourceStamp.TryCapture(path) is not { } stamp) return default;
            double? cut = measure(null);
            stamp.RequireCurrent();
            return new(cut, stamp);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not AccessViolationException)
        {
            return default;
        }
    }

    private void ApplyCurrentFrameAutoResult(FrameAutoResult result)
    {
        _suppressRender = true;
        try
        {
            DMinPerChannel = result.DMin;
            DMaxPerChannel = result.DMax;
            if (CanChooseRenderWorkflow) _currentCalibrationOverride = CurrentFrame?.Params.CalibrationOverride?.Clone();
            else { Black = 0; White = 0; }
        }
        finally { _suppressRender = false; }
        _filmBaseSampled = true;
        _calibrationDiagnosticsRollWide = false;
        FilmBaseText = result.PhysicalBase ? "" : Loc.T("⚠ 未测到裸露片基——自动结果只是画面最亮处，建议手动【片基采样】");
        UpdateHighlightConfidence(result.Highlight, usedFallback: result.Highlight is null, rollWide: false);
        SetSmartCastFeedback(null);
    }

    private readonly record struct MeasuredReferenceCut(double? Cut, SourceStamp? Source);

    private sealed record PendingFrameAutoResult(RollFrame Frame, SourceStamp? Source,
        IReadOnlyList<SourceStamp> ReferenceSources, FrameParams SnapshotParams, FrameAutoResult Result);

    private sealed record FrameAutoResult(double[] DMin, double[] DMax, bool PhysicalBase,
        HighlightEndpointEstimate? Highlight);
}
