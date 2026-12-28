using Margin = (double X, double Y, double W, double H);
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OpenRevelare.Application;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

/// <summary>
/// <see cref="MainViewModel"/> —— 片夹缩略图。
/// </summary>
public partial class MainViewModel
{
    // ── Film-strip thumbnails ───────────────────────────────────────────────────

    /// <summary>
    /// Regenerate missing thumbnails. Decodes ONLY for frames that have neither a resident sheet
    /// tile nor a cached preview — after the roll warm-up that is none of them, so a parameter
    /// broadcast re-renders the strip instead of re-decoding the whole roll (it used to pay a RAW
    /// decode per frame, every single time anything was applied to the roll).
    ///
    /// The small tile is tried first. The roll's temporary cache keeps it available after the
    /// larger editing preview has been evicted.
    /// </summary>
    private async Task DecodeThumbnailsAsync(CancellationToken ct)
    {
        RollFrame[] pending = Frames.ToArray();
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
                    // Join the SHARED decode rather than starting a private one. This loop runs
                    // during import, at the same time as the roll warm-up, on the same files, and a
                    // private decode would not go through PreviewAsync's in-flight table — the roll
                    // used to be decoded twice over, with both halves competing for the same decode
                    // slots. Awaiting PreviewAsync joins whatever is already running (returning
                    // immediately on a cache hit) and caches the result for everyone else.
                    // Every one of these three resolves THIS frame's region, never the bare file: on a
                    // split scan the file holds several negatives, and the path-keyed lookups used to
                    // hand each frame the strip's first slice.
                    var stamp = await Task.Run(() => SourceStamp.Capture(f.Path), ct);
                    if (ct.IsCancellationRequested) return;
                    var pre = SplitCropOf(f);
                    if (f.Thumbnail is not null && f.NegativeThumbnail is not null
                        && ThumbnailKeys(stamp, pre, ThumbnailParams(f, pre)) ==
                           (f.PositiveThumbnailKey, f.NegativeThumbnailKey)) continue;
                    string key = PreviewKey(f.Path, pre, _colorPipelineVersion, _tiffInputAssumption, stamp);
                    long generation = _tiles.Generation;
                    // A sheet tile has already discarded the detail needed for an inner crop.
                    WorkingFrame source = (f.Params.CropRect is null && f != CurrentFrame && _tiles.Contains(key)
                                              ? await Task.Run(() => _tiles.Get(key, generation, promote: false), ct) : null)
                                          ?? _previews.Get(key, promote: false)?.Working
                                          ?? (await PreviewAsync(f.Path, pre).WaitAsync(ct)).Working;
                    await RenderThumbnailAsync(f, source, pre, ct);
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

    private sealed class ThumbnailJob((string Positive, string Negative) keys, CancellationToken owner)
    {
        internal readonly (string Positive, string Negative) Keys = keys;
        internal readonly CancellationTokenSource Cancellation = CancellationTokenSource.CreateLinkedTokenSource(owner);
        internal Task Completion = Task.CompletedTask;
    }

    private readonly Dictionary<RollFrame, ThumbnailJob> _thumbnailJobs = new();
    internal Task OutgoingThumbnailTask { get; private set; } = Task.CompletedTask;

    private void CancelThumbnail(RollFrame frame)
    {
        lock (_thumbnailJobs)
            if (_thumbnailJobs.Remove(frame, out var job)) job.Cancellation.Cancel();
    }

    private void CancelAllThumbnails()
    {
        lock (_thumbnailJobs)
        {
            foreach (var job in _thumbnailJobs.Values) job.Cancellation.Cancel();
            _thumbnailJobs.Clear();
        }
    }

    private FrameParams ThumbnailParams(RollFrame frame, Margin? margin, ImageBuffer? pixels = null)
    {
        // Stored controls lag live edits until the frame is left. A warm decode must
        // never replace a settled preview with that older grade.
        var p = frame == CurrentFrame && _paramsLoaded ? CurrentParamsForStorage() : frame.Params.Clone();
        return ForRegion(p, frame, margin, pixels);
    }

    private (string Positive, string Negative) ThumbnailKeys(SourceStamp stamp, Margin? margin, FrameParams p) =>
        PreviewParametersKey.Thumbnails(stamp, margin, _tiffInputAssumption, p, _colorPipelineVersion,
            CurrentOutputSpace.Name, Settings.Current.CharacterizeRawNegativeView);

    // Capture the outgoing buffer before SwitchFrameAsync replaces preview state.
    // Only snapshotting and key checks run inline, including on a cache hit.
    private Task EnqueueOutgoingThumbnailRefresh(RollFrame frame)
    {
        try
        {
            if (_previewWorking is not { } preview || _disposed || !Frames.Contains(frame))
                return Task.CompletedTask;
            var margin = _previewMargin;
            var stamp = _previewStamp ?? DecodedSources.For(preview) ?? SourceStamp.Capture(frame.Path);
            var p = ForRegion(frame.Params.Clone(), frame, margin, preview.Pixels);
            return QueueThumbnail(frame, preview, stamp, margin, p, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"Keeping previous thumbnail: {ex}");
            return Task.CompletedTask;
        }
    }

    private Task RenderThumbnailAsync(RollFrame frame, WorkingFrame preview, Margin? margin, CancellationToken ct)
    {
        if (_disposed || ct.IsCancellationRequested || !Frames.Contains(frame) || SplitCropOf(frame) != margin)
            return Task.CompletedTask;
        var stamp = DecodedSources.For(preview) ?? SourceStamp.Capture(frame.Path);
        return QueueThumbnail(frame, preview, stamp, margin, ThumbnailParams(frame, margin, preview.Pixels), ct);
    }

    // Called on the UI thread. All producers share the same slot, including a settled
    // preview that can supply already rendered SDR pixels for the positive half.
    private Task QueueThumbnail(RollFrame frame, WorkingFrame preview, SourceStamp stamp, Margin? margin,
        FrameParams p, CancellationToken owner, RenderedFrame? finished = null)
    {
        var version = _colorPipelineVersion;
        var space = CurrentOutputSpace.Name;
        bool characterize = Settings.Current.CharacterizeRawNegativeView;
        var keys = PreviewParametersKey.Thumbnails(stamp, margin, _tiffInputAssumption, p, version, space, characterize);
        lock (_thumbnailJobs)
        {
            if (_disposed || owner.IsCancellationRequested) return Task.CompletedTask;
            bool positive = frame.Thumbnail is null || frame.PositiveThumbnailKey != keys.Positive;
            bool negative = frame.NegativeThumbnail is null || frame.NegativeThumbnailKey != keys.Negative;
            if (!positive && !negative)
            {
                // Reverting to the displayed grade can also supersede a pending edit.
                CancelThumbnail(frame);
                return Task.CompletedTask;
            }
            if (_thumbnailJobs.TryGetValue(frame, out var current))
            {
                if (current.Keys == keys && !current.Cancellation.IsCancellationRequested)
                    return current.Completion;
                current.Cancellation.Cancel();
            }
            var job = new ThumbnailJob(keys, owner);
            _thumbnailJobs[frame] = job;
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
                            ? ThumbnailRenderer.Render(preview, p, version, ColorManagement)
                            : finished.WithPixels(p.CropRect is null
                                ? Resample.Box(finished.Pixels, ThumbnailRenderer.MaxEdge)
                                : Resample.ToLongEdge(finished.Pixels, ThumbnailRenderer.MaxEdge, false));
                        ct.ThrowIfCancellationRequested();
                        bitmap = BuildFallbackBitmap(result);
                    }
                    ct.ThrowIfCancellationRequested();
                    if (negative)
                        film = CreateNegativeThumbnail(preview.Pixels, p, frame.Path,
                            ThumbnailRenderer.NegativeEdge, space, characterize);
                }, ct).ConfigureAwait(false);

                void Publish()
                {
                    if (_disposed || ct.IsCancellationRequested || !Frames.Contains(frame) || !stamp.IsCurrent
                        || SplitCropOf(frame) != margin
                        || ThumbnailKeys(stamp, margin, ThumbnailParams(frame, margin, preview.Pixels)) != keys) return;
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
                lock (_thumbnailJobs)
                {
                    if (_thumbnailJobs.GetValueOrDefault(frame) == job) _thumbnailJobs.Remove(frame);
                    job.Cancellation.Dispose();
                }
            }
        }
    }

    private void RestartThumbnails()
    {
        _thumbCts?.Cancel();
        ThumbnailProgress = "";
        _thumbCts = new CancellationTokenSource();
        _ = DecodeThumbnailsAsync(_thumbCts.Token);
    }

    private async Task PublishWarmThumbnailsAsync(WorkingFrame source, List<RollFrame> candidates,
        Margin? margin, CancellationToken ct)
    {
        foreach (var frame in candidates)
        {
            if (_disposed || ct.IsCancellationRequested) return;
            try
            {
                await Dispatcher.UIThread.InvokeAsync(() => RenderThumbnailAsync(frame, source, margin, ct));
            }
            catch (OperationCanceledException) { return; }
            catch { /* one bad thumbnail must not stop the roll */ }
        }
    }

    /// <summary>
    /// ONE background pass per roll: decode each unique source once, cache its preview, and build
    /// the thumbnails from that same preview. Mirrors the Python GUI's _UpgradeWorker.
    ///
    /// It is one pass on purpose. Decoding the roll twice — half-size for the strip, full for the
    /// preview cache — is what made import crawl, and the thumbnails come out better this way
    /// (1600 px box-downsampled to 256 beats a half-size decode downsampled to 256).
    ///
    /// Uses the same full <see cref="ImageIo.LoadLinear"/> as <see cref="SwitchFrameAsync"/>, NOT
    /// the half-size thumbnail decode: whether the warm-up or the switch got there first must not
    /// change which pixels you see, or the preview (and everything sampled off it) becomes a race.
    /// </summary>
    private async Task WarmRollAsync(CancellationToken ct)
    {
        // Start at the current frame and alternate right/left neighbours. The adjacent frames
        // become ready first in both directions, matching how people browse a film strip.
        List<RollFrame> frames = Frames.ToList();
        if (frames.Count == 0) return;
        int start = Math.Max(0, CurrentFrame is { } cur ? frames.IndexOf(cur) : 0);

        // One work item per distinct IMAGE, not per file. Virtual copies of a whole frame share
        // their parent's path and no rect, so they still collapse to one decode; a split scan's
        // negatives each carry their own rect and are decoded separately, which is the point —
        // deduping those by path gave every frame of the strip the first one's pixels.
        var order = new List<(string Path, (double X, double Y, double W, double H)? Pre, string Key)>();
        var targetsByKey = new Dictionary<string, List<RollFrame>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < frames.Count; i++)
        {
            int offset = (i & 1) == 0 ? -(i / 2) : (i + 1) / 2;
            RollFrame f = frames[(start + offset + frames.Count) % frames.Count];
            var pre = SplitCropOf(f);
            string key = PreviewKey(f.Path, pre);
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
            MaxDegreeOfParallelism = ImageIo.PreviewWorkers,
        };

        try
        {
            int done = 0, total = order.Count;
            ReportBackground(Loc.F($"后台解码 0/{total} …"));
            ReportPreviewProgress(ct, Loc.F($"缩略图解码 0/{total} …"), warmup: true);
            var pipelineVersion = _colorPipelineVersion;
            var inputAssumption = _tiffInputAssumption;
            var batches = DecodeBatchPlan.Create(order, item => item.Path);
            await Parallel.ForEachAsync(batches, opts, async (batch, token) =>
            {
                PreviewCache.Entry[]? batchEntries = null;
                if (batch.Length > 1)
                {
                    try { batchEntries = await PreviewBatchAsync(batch[0].Path, batch.Select(item => item.Pre).ToArray(),
                        pipelineVersion, inputAssumption).WaitAsync(token); }
                    catch (OperationCanceledException) { throw; }
                    catch { /* Retry cells independently: a bad crop must not hide its siblings. */ }
                }
                for (int j = 0; j < batch.Length; j++)
                {
                    token.ThrowIfCancellationRequested();
                    var (path, pre, key) = batch[j];
                    PreviewCache.Entry entry;
                    try { entry = batchEntries is not null ? batchEntries[j] : await PreviewAsync(path, pre, pipelineVersion, inputAssumption).WaitAsync(token); }
                    catch (OperationCanceledException) { throw; }
                    catch { Interlocked.Increment(ref done); continue; }   // undecodable → skip, keep going

                    await PublishWarmThumbnailsAsync(entry.Working, targetsByKey[key], pre, token);
                    token.ThrowIfCancellationRequested();

                    int n = Interlocked.Increment(ref done);
                    ReportBackground(n >= total ? "" : Loc.F($"后台解码 {n}/{total} …"));
                    ReportPreviewProgress(ct, n >= total ? "" : Loc.F($"缩略图解码 {n}/{total} …"), warmup: true);
                    if (_disposed || token.IsCancellationRequested) return;
                    // Each landed decode leaves one more tile behind, so the cover can fill in.
                    await Dispatcher.UIThread.InvokeAsync(MarkSheetDirty);
                }
            });
            if (_disposed || ct.IsCancellationRequested) return;
            ReportBackground("");
            // The roll is as decoded as it will get (frames that failed above stay tile-less, and
            // waiting for them would mean never). Mark once more: a cover redraw that was refused
            // while the roll was half-decoded is now allowed, and this is what asks for it again.
            await Dispatcher.UIThread.InvokeAsync(() => { _rollWarm = true; MarkSheetDirty(); });
        }
        catch (OperationCanceledException) { /* roll changed under us */ }
        finally
        {
            ReportPreviewProgress(ct, "", warmup: true);
            if (!ct.IsCancellationRequested) ReportBackground("");
        }
    }

    /// <summary>Set <see cref="BackgroundStatus"/> from any thread. Separate from
    /// <see cref="StatusText"/> on purpose: progress must not overwrite the frame name, and the
    /// frame name must not overwrite progress.</summary>
    private void ReportBackground(string text)
    {
        if (_disposed) return;
        if (Dispatcher.UIThread.CheckAccess()) BackgroundStatus = text;
        else Dispatcher.UIThread.Post(() => BackgroundStatus = text);
    }

    /// <summary>Kick off (or restart) the roll warm-up. Its own CTS: <see cref="RestartThumbnails"/>
    /// fires on every roll-wide parameter change, and sharing a token with it used to cancel the
    /// warm-up mid-import — the sprocket dialog alone was enough to kill it permanently.</summary>
    private void StartRollWarmUp()
    {
        _rollWarm = false;
        _warmCts?.Cancel();
        WarmupProgress = "";
        _warmCts = new CancellationTokenSource();
        _ = WarmRollAsync(_warmCts.Token);
    }

}
