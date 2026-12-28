using Margin = (double X, double Y, double W, double H);
using System.Diagnostics;
using Avalonia.Threading;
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
    private async Task DecodeThumbnailAsync(RollFrame f, CancellationToken ct)
    {
        // Join the shared preview decode, keyed by this frame's region on a split scan.
        var stamp = await Task.Run(() => SourceStamp.Capture(f.Path), ct);
        if (ct.IsCancellationRequested) return;
        var pre = SplitCropOf(f);
        if (f.Thumbnail is not null && f.NegativeThumbnail is not null
            && ThumbnailKeys(stamp, pre, ThumbnailParams(f, pre)) ==
               (f.PositiveThumbnailKey, f.NegativeThumbnailKey)) return;
        string key = PreviewKey(f.Path, pre, _colorPipelineVersion, _tiffInputAssumption, stamp);
        long generation = _tiles.Generation;
        // A sheet tile has already discarded the detail needed for an inner crop.
        WorkingFrame source = (f.Params.CropRect is null && f != CurrentFrame && _tiles.Contains(key)
                                  ? await Task.Run(() => _tiles.Get(key, generation, promote: false), ct) : null)
                              ?? _previews.Get(key, promote: false)?.Working
                              ?? (await PreviewAsync(f.Path, pre).WaitAsync(ct)).Working;
        await RenderThumbnailAsync(f, source, pre, ct);
    }

    private readonly ThumbnailCoordinator _thumbnails;
    internal Task OutgoingThumbnailTask => _thumbnails.OutgoingTask;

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
        return _thumbnails.Queue(frame, preview, stamp, p, version, space, characterize, keys, owner, finished,
            () => !_disposed && Frames.Contains(frame) && SplitCropOf(frame) == margin
                && ThumbnailKeys(stamp, margin, ThumbnailParams(frame, margin, preview.Pixels)) == keys);
    }

    private void RestartThumbnails()
    {
        ThumbnailProgress = "";
        _ = _thumbnails.RefreshAsync(Frames.ToArray(), DecodeThumbnailAsync);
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
        WarmupProgress = "";
        var version = _colorPipelineVersion;
        var assumption = _tiffInputAssumption;
        _ = _thumbnails.WarmRollAsync(Frames.ToList(), CurrentFrame, SplitCropOf, PreviewKey,
            (path, crops) => PreviewBatchAsync(path, crops, version, assumption),
            (path, crop) => PreviewAsync(path, crop, version, assumption), MarkSheetDirty);
    }

}
