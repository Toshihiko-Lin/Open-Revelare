using Margin = (double X, double Y, double W, double H);
using OpenRevelare.Application;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.Services;

/// <summary>One pending grade per frame, shared by warm-up, preview and frame switches.
/// The job owns both bitmaps until their individual UI publications succeed.</summary>
internal sealed class ThumbnailCoordinator(
    Lazy<IColorManagementEngine> colorManagement, Func<RenderedFrame, Bitmap> buildBitmap,
    Func<ImageBuffer, FrameParams, string, int, string, bool, Bitmap> createNegative,
    Action<Bitmap?> retire, Func<RollFrame, WorkingFrame, Margin?, CancellationToken, Task> renderThumbnail,
    Action<string, bool> progress, Action<string> reportBackground) : IDisposable
{
    private volatile bool _disposed;
    private volatile int _warmWorkers = RuntimeMemoryCoordinator.Shared.Limits.RollWarmWorkers;

    internal void ApplyLimits(MemoryLimits limits)
    {
        int previous = _warmWorkers;
        _warmWorkers = limits.RollWarmWorkers;
        if (_warmWorkers == 0) TrimForPressure();
        else if (_warmWorkers < previous && _warmup is { } warmup)
        {
            CancelPass(warmup);
            Dispatcher.UIThread.Post(() => { if (!_disposed && warmup == _warmup) progress("", true); });
        }
    }

    internal void TrimForPressure()
    {
        var refresh = Volatile.Read(ref _refresh);
        var warmup = Volatile.Read(ref _warmup);
        CancelPass(refresh);
        CancelPass(warmup);
        if (refresh is null && warmup is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            if (refresh is not null && refresh == _refresh) progress("", false);
            if (warmup is not null && warmup == _warmup) progress("", true);
        });
    }

    internal int Snapshot()
    {
        lock (_jobs) return _jobs.Count;
    }
    private sealed class ThumbnailJob((string Positive, string Negative) keys, CancellationToken owner)
    {
        internal readonly (string Positive, string Negative) Keys = keys;
        internal readonly CancellationTokenSource Cancellation = CancellationTokenSource.CreateLinkedTokenSource(owner);
        internal Task Completion = Task.CompletedTask;
    }

    private readonly Dictionary<RollFrame, ThumbnailJob> _jobs = new();
    internal Task OutgoingTask { get; set; } = Task.CompletedTask;

    internal void Cancel(RollFrame frame)
    {
        lock (_jobs)
            if (_jobs.Remove(frame, out var job)) job.Cancellation.Cancel();
    }

    internal void CancelAll()
    {
        lock (_jobs)
        {
            foreach (var job in _jobs.Values) job.Cancellation.Cancel();
            _jobs.Clear();
        }
    }

    private void SetPositiveThumbnail(RollFrame frame, Bitmap? bitmap, string? key = null)
    {
        var old = frame.Thumbnail;
        frame.PositiveThumbnailKey = key;
        frame.Thumbnail = bitmap;
        if (!ReferenceEquals(old, bitmap)) retire(old);
    }

    private void SetNegativeThumbnail(RollFrame frame, Bitmap? bitmap, string? key = null)
    {
        var old = frame.NegativeThumbnail;
        frame.NegativeThumbnailKey = key;
        frame.NegativeThumbnail = bitmap;
        if (!ReferenceEquals(old, bitmap)) retire(old);
    }

    internal void InvalidatePositive(RollFrame frame)
    {
        Cancel(frame);
        SetPositiveThumbnail(frame, null);
    }

    internal void Clear(RollFrame frame)
    {
        InvalidatePositive(frame);
        SetNegativeThumbnail(frame, null);
    }

    internal Task Queue(RollFrame frame, WorkingFrame preview, SourceStamp stamp, FrameParams p,
        ColorPipelineVersion version, string space, bool characterize, (string Positive, string Negative) keys,
        CancellationToken owner, RenderedFrame? finished, Func<bool> stillCurrent)
    {
        lock (_jobs)
        {
            if (_disposed || owner.IsCancellationRequested) return Task.CompletedTask;
            bool positive = frame.Thumbnail is null || frame.PositiveThumbnailKey != keys.Positive;
            bool negative = frame.NegativeThumbnail is null || frame.NegativeThumbnailKey != keys.Negative;
            if (!positive && !negative)
            {
                // Reverting to the displayed grade can also supersede a pending edit.
                Cancel(frame);
                return Task.CompletedTask;
            }
            if (_jobs.TryGetValue(frame, out var current))
            {
                if (current.Keys == keys && !current.Cancellation.IsCancellationRequested)
                    return current.Completion;
                current.Cancellation.Cancel();
            }
            var job = new ThumbnailJob(keys, owner);
            _jobs[frame] = job;
            return job.Completion = RunAsync(job, positive, negative);
        }

        async Task RunAsync(ThumbnailJob job, bool positive, bool negative)
        {
            var ct = job.Cancellation.Token;
            Bitmap? bitmap = null, film = null;
            try
            {
                await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    stamp.RequireCurrent();
                    if (positive)
                    {
                        // HDR needs the matched SDR rendition. SDR previews can reuse
                        // their completed grade without a second inversion.
                        var result = finished is null || finished.Encoding.Range == NumericRange.Extended
                            ? ThumbnailRenderer.Render(preview, p, version, colorManagement.Value)
                            : finished.WithPixels(p.CropRect is null
                                ? Resample.Box(finished.Pixels, ThumbnailRenderer.MaxEdge)
                                : Resample.ToLongEdge(finished.Pixels, ThumbnailRenderer.MaxEdge, false));
                        ct.ThrowIfCancellationRequested();
                        bitmap = buildBitmap(result);
                    }
                    ct.ThrowIfCancellationRequested();
                    if (negative)
                        film = createNegative(preview.Pixels, p, frame.Path,
                            ThumbnailRenderer.NegativeEdge, space, characterize);
                }, ct).ConfigureAwait(false);

                void Publish()
                {
                    if (_disposed || ct.IsCancellationRequested || !stamp.IsCurrent || !stillCurrent()) return;
                    if (bitmap is not null)
                    {
                        SetPositiveThumbnail(frame, bitmap, keys.Positive);
                        bitmap = null;
                    }
                    if (film is not null && !_disposed && !ct.IsCancellationRequested)
                    {
                        SetNegativeThumbnail(frame, film, keys.Negative);
                        film = null;
                    }
                }
                if (_disposed || ct.IsCancellationRequested) return;
                if (Dispatcher.UIThread.CheckAccess()) Publish();
                else await Dispatcher.UIThread.InvokeAsync(Publish, DispatcherPriority.Background, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Debug.WriteLine($"Keeping previous thumbnail: {ex}");
            }
            finally
            {
                bitmap?.Dispose();
                film?.Dispose();
                lock (_jobs)
                {
                    if (_jobs.GetValueOrDefault(frame) == job) _jobs.Remove(frame);
                    job.Cancellation.Dispose();
                }
            }
        }
    }

    // Refreshes follow grade edits. Warm-up must keep running across those restarts.
    private CancellationTokenSource? _refresh, _warmup;
    internal bool IsRollWarm { get; set; }

    private static CancellationToken Restart(ref CancellationTokenSource? owner)
    {
        var next = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref owner, next);
        CancelPass(previous);
        previous?.Dispose();
        return next.Token;
    }

    private static void CancelPass(CancellationTokenSource? source)
    {
        try { source?.Cancel(); }
        catch (ObjectDisposedException) { } // A concurrent restart retired this pass.
    }

    internal void CancelWarmup() => CancelPass(Volatile.Read(ref _warmup));

    internal void CancelPasses()
    {
        CancelPass(Volatile.Read(ref _refresh));
        CancelWarmup();
    }

    private void ReportPreviewProgress(CancellationToken ct, string text, bool warmup = false)
    {
        if (_disposed || ct.IsCancellationRequested) return;
        void Publish()
        {
            if (_disposed || ct.IsCancellationRequested) return;
            var owner = warmup ? _warmup : _refresh;
            if (owner is null || owner.Token != ct) return;
            progress(text, warmup);
        }
        if (Dispatcher.UIThread.CheckAccess()) Publish();
        else Dispatcher.UIThread.Post(Publish);
    }

    internal async Task RefreshAsync(RollFrame[] pending, Func<RollFrame, CancellationToken, Task> decode)
    {
        if (_disposed || _warmWorkers == 0) return;
        var ct = Restart(ref _refresh);
        // A restart can also follow undo, which restores parameters in place. Check
        // identities before fetching pixels, even when both old bitmaps still exist.
        int done = 0;
        if (pending.Length > 0) ReportPreviewProgress(ct, Loc.F($"缩略图解码 {done}/{pending.Length} …"));
        try
        {
            foreach (RollFrame f in pending)
            {
                if (ct.IsCancellationRequested) return;
                try
                {
                    await decode(f, ct);
                }
                catch (OperationCanceledException) { return; }
                catch { /* skip undecodable frame */ }
                finally
                {
                    ReportPreviewProgress(ct, Loc.F($"缩略图解码 {++done}/{pending.Length} …"));
                }
            }
        }
        finally { ReportPreviewProgress(ct, ""); }
    }

    internal async Task PublishWarmThumbnailsAsync(WorkingFrame source, List<RollFrame> candidates,
        Margin? margin, CancellationToken ct)
    {
        foreach (var frame in candidates)
        {
            if (_disposed || ct.IsCancellationRequested) return;
            try
            {
                await Dispatcher.UIThread.InvokeAsync(() => renderThumbnail(frame, source, margin, ct));
            }
            catch (OperationCanceledException) { return; }
            catch { /* one bad thumbnail must not stop the roll */ }
        }
    }

    internal async Task WarmRollAsync(List<RollFrame> frames, RollFrame? currentFrame,
        Func<RollFrame, Margin?> splitCrop, Func<string, Margin?, string> previewKey,
        Func<string, Margin?[], Task<PreviewCache.Entry[]>> batchPreview,
        Func<string, Margin?, Task<PreviewCache.Entry>> preview, Action markSheetDirty)
    {
        int workers = _warmWorkers;
        if (_disposed || workers == 0) return;
        IsRollWarm = false;
        var ct = Restart(ref _warmup);
        // Start at the current frame and alternate right/left neighbours. The adjacent frames
        // become ready first in both directions, matching how people browse a film strip.
        if (frames.Count == 0) return;
        int start = Math.Max(0, currentFrame is { } cur ? frames.IndexOf(cur) : 0);

        // One work item per distinct IMAGE, not per file. Virtual copies of a whole frame share
        // their parent's path and no rect, so they still collapse to one decode; a split scan's
        // negatives each carry their own rect and are decoded separately, which is the point —
        // deduping those by path gave every frame of the strip the first one's pixels.
        var order = new List<(string Path, Margin? Pre, string Key)>();
        var targetsByKey = new Dictionary<string, List<RollFrame>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < frames.Count; i++)
        {
            int offset = (i & 1) == 0 ? -(i / 2) : (i + 1) / 2;
            RollFrame f = frames[(start + offset + frames.Count) % frames.Count];
            var pre = splitCrop(f);
            string key = previewKey(f.Path, pre);
            if (!targetsByKey.TryGetValue(key, out var targets))
            {
                targetsByKey[key] = targets = new List<RollFrame>();
                order.Add((f.Path, pre, key));
            }
            targets.Add(f);
        }

        // Most of the cores, not a fixed few: LibRaw unpacks one file on one thread, so the
        // roll only gets faster by running files side by side, and ImageIo's memory gate is
        // what keeps that many in-flight decodes from outrunning free memory — this is how
        // many are ASKING, not how many run. Two cores stay free for the UI.
        var opts = new ParallelOptions
        {
            CancellationToken = ct,
            MaxDegreeOfParallelism = Math.Min(workers, ImageIo.PreviewWorkers),
        };

        try
        {
            int done = 0, total = order.Count;
            reportBackground(Loc.F($"后台解码 0/{total} …"));
            ReportPreviewProgress(ct, Loc.F($"缩略图解码 0/{total} …"), warmup: true);
            var batches = DecodeBatchPlan.Create(order, item => item.Path);
            await Parallel.ForEachAsync(batches, opts, async (batch, token) =>
            {
                PreviewCache.Entry[]? batchEntries = null;
                if (batch.Length > 1)
                {
                    try { batchEntries = await batchPreview(batch[0].Path, batch.Select(item => item.Pre).ToArray()).WaitAsync(token); }
                    catch (OperationCanceledException) { throw; }
                    catch { /* Retry cells independently: a bad crop must not hide its siblings. */ }
                }
                for (int j = 0; j < batch.Length; j++)
                {
                    token.ThrowIfCancellationRequested();
                    var (path, pre, key) = batch[j];
                    PreviewCache.Entry entry;
                    try { entry = batchEntries is not null ? batchEntries[j] : await preview(path, pre).WaitAsync(token); }
                    catch (OperationCanceledException) { throw; }
                    catch { Interlocked.Increment(ref done); continue; }   // undecodable → skip, keep going

                    await PublishWarmThumbnailsAsync(entry.Working, targetsByKey[key], pre, token);
                    token.ThrowIfCancellationRequested();

                    int n = Interlocked.Increment(ref done);
                    reportBackground(n >= total ? "" : Loc.F($"后台解码 {n}/{total} …"));
                    ReportPreviewProgress(ct, n >= total ? "" : Loc.F($"缩略图解码 {n}/{total} …"), warmup: true);
                    if (_disposed || token.IsCancellationRequested) return;
                    // Each landed decode leaves one more tile behind, so the cover can fill in.
                    await Dispatcher.UIThread.InvokeAsync(markSheetDirty);
                }
            });
            if (_disposed || ct.IsCancellationRequested) return;
            reportBackground("");
            // The roll is as decoded as it will get (frames that failed above stay tile-less, and
            // waiting for them would mean never). Mark once more: a cover redraw that was refused
            // while the roll was half-decoded is now allowed, and this is what asks for it again.
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;
                IsRollWarm = true;
                markSheetDirty();
            });
        }
        catch (OperationCanceledException) { /* roll changed under us */ }
        finally
        {
            ReportPreviewProgress(ct, "", warmup: true);
            if (!ct.IsCancellationRequested) reportBackground("");
        }
    }

    public void Dispose()
    {
        _disposed = true;
        CancelPasses();
        CancelAll();
        _refresh?.Dispose();
        _warmup?.Dispose();
        _refresh = _warmup = null;
    }
}
