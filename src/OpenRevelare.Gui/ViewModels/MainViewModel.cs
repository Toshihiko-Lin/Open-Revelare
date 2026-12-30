using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenRevelare.Application;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Interop;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Presentation;

namespace OpenRevelare.Gui.ViewModels;

/// <summary>
/// Single-frame workflow: import a RAW/TIFF negative, calibrate the density-domain
/// inversion (Stage 1: film base / WB / d_max / grade), adjust the positive
/// (Stage 2: WB / exposure / tone / levels), and export.
///
/// Control mappings mirror Python's <c>gui/frame_edit_panel.py</c> +
/// <c>gui/roll_cal_panel.py</c> exactly (see <see cref="WbMath"/>): 色温/色调 are
/// log-space geomean-1 gains, 黑场/白场 are symmetric ±1 sliders, 反差 has paper-grade
/// presets with a d_max-linked pivot, and Stage-1 偏移 (scan_ev) is separate from
/// Stage-2 曝光 (exposure_ev). Rendering is debounced and off the UI thread.
///
/// MainViewModel 分布在 22 个 partial 文件中（含本文件）。主要职责包括
/// Roll、Project、Export、Render、ColorPresentation、AutoCrop、Sync、Thumbnails、
/// PureNeg、LensCorrection、Tasks、Reliability、Scopes 和 Report。
///
/// <c>docs/refactoring-roadmap.md</c> 的 Phase 2 将工作流提取到应用服务，
/// 作为后续拆分的方向。
/// </summary>
public partial class MainViewModel : ViewModelBase, IDisposable
{
    private const int PreviewMaxEdge = 1600;
    // Roll calibration is statistical: its estimators use regions, quantiles and agreement
    // across frames, not one-pixel detail.  Keeping 900 px copies made the v1.8.2 background
    // pass retain as many as four ~9.7 MB float buffers per frame (raw/value, cropped/uncropped).
    // A 36-frame roll could therefore pin well over a gigabyte after the decoder and preview
    // cache had taken their share.  macOS unified-memory machines may be jetsam-terminated under
    // that pressure, which looks like an exception-free intermittent crash.  512 px still gives
    // every estimator tens of thousands of samples while cutting retained analysis pixels by 68%.
    private const int AnalysisMaxEdge = 512;
    // Decode admission is memory-gated, but the Stage-1/crop buffers made after a decode are not.
    // Bound that unaccounted allocation fan-out independently of the decode worker preference.
    private const int AnalysisWorkers = 2;

    // The editor keeps the typed admission/profile identity with the pixels. Existing image math
    // can continue to consume the convenience view without reopening an untyped colour boundary.
    private WorkingFrame? _previewWorking;
    private ImageBuffer? _previewLinear => _previewWorking?.Pixels;
    private CancellationTokenSource? _renderCts;
    private readonly Lazy<IColorManagementEngine> _colorManagement = new(
        static () => new LittleCmsEngine(),
        LazyThreadSafetyMode.ExecutionAndPublication);
    private volatile bool _disposed;

    private IColorManagementEngine ColorManagement => _colorManagement.Value;

    // The Windows display-contract probe must validate the active monitor ICC through this exact
    // application engine. The host borrows it; MainViewModel remains its sole owner.
    internal IColorManagementEngine PresentationColorManagement => ColorManagement;

    /// <summary>Decoded previews for the whole roll, keyed by source path — a frame switch is a
    /// dictionary lookup, not a decode. See <see cref="PreviewCache"/> for the memory model.</summary>
    private readonly PreviewCache _previews;
    private readonly CachePressureCoordinator _cachePressure;

    /// <summary>In-flight decodes, keyed by path. A frame switch and the roll warm-up routinely
    /// want the same file at the same instant (the roll warms from the current frame outward, and
    /// that is exactly the frame being switched to); without this they would each decode it.</summary>
    private readonly Dictionary<string, (long Generation, Task<PreviewCache.Entry> Task)> _decoding =
        new(StringComparer.Ordinal);

    /// <summary>
    /// How much slack the region decode leaves around a split frame, as a fraction of the frame's
    /// own size on each side.
    ///
    /// The split is a coarse first guess and routinely clips into the picture, so the crop tool has
    /// to be able to push an edge back OUT. Decoding the frame exactly would make that impossible:
    /// there would be no pixels beyond the edge to reveal. Decoding the WHOLE strip instead is the
    /// other extreme — it spends the preview budget on the neighbours (a strip cut six ways leaves
    /// each frame ~265 of 1600 px, visibly soft) which is what the region decode existed to fix.
    ///
    /// 15% each side is the default compromise: it costs ~30% linear resolution against an exact
    /// cut and still leaves each frame far sharper than its share of a whole-strip preview, while
    /// covering the misdetections that actually happen (the split lands on a bright band INSIDE the
    /// frame, off by a fraction of a frame, not by a whole one).
    ///
    /// Set from the split dialog, where the user is deciding how much to trust these dividers in
    /// the first place — a clean strip wants 0 and the full resolution back, a strip the detector
    /// kept clipping wants room to drag into. Raising it is not free (the frame keeps a 1/(1+2m)
    /// share of the preview budget), which is why that dialog states the cost rather than
    /// presenting the choice as neutral. A miss bigger than the margin is a bad split rather than a
    /// bad crop, and re-splitting is the tool for that.
    /// </summary>
    [ObservableProperty] private double _splitMargin = 0.15;

    /// <summary>
    /// A new margin changes the current preview and every split tile. The preview LRU
    /// keys by region, so previous decodes remain valid if the margin is restored.
    /// </summary>
    partial void OnSplitMarginChanged(double value)
    {
        if (_splitPaths.Count == 0) return;   // nothing on this roll decodes by region
        ClearTiles();
        foreach (RollFrame f in Frames.Where(IsFrameSplit)) ClearThumbnail(f);
        if (CurrentFrame is null) return;
        if (!ResyncSplitPreview()) ScheduleRender();
        RestartThumbnails();
    }

    /// <summary>The margin box actually decoded for the current frame, in SOURCE-FILE coordinates,
    /// or null when <see cref="_previewLinear"/> is a plain whole-file preview. Paired with
    /// <see cref="_previewFrameRect"/>, which locates the frame inside it.</summary>
    private (double X, double Y, double W, double H)? _previewMargin;

    /// <summary>
    /// Where the frame sits inside <see cref="_previewLinear"/>, normalised against that buffer, or
    /// null when the buffer is not a margin decode.
    ///
    /// Raw-space crop for preview sampling and a fallback for renders while the region reloads.
    /// </summary>
    private (double X, double Y, double W, double H)? _previewFrameRect;

    /// <summary>
    /// Expand a frame's rect by <see cref="SplitMargin"/> on each side, clamped to the file.
    ///
    /// Clamping is why the margin cannot be assumed symmetric: the first and last frame of a strip
    /// sit against the file edge and get slack on one side only. Everything downstream therefore
    /// derives the frame's position from the two rects rather than assuming a fixed inset.
    /// </summary>
    private (double X, double Y, double W, double H) WithMargin(
        (double X, double Y, double W, double H) r)
    {
        double mx = r.W * SplitMargin, my = r.H * SplitMargin;
        double x0 = Math.Max(0.0, r.X - mx), y0 = Math.Max(0.0, r.Y - my);
        double x1 = Math.Min(1.0, r.X + r.W + mx), y1 = Math.Min(1.0, r.Y + r.H + my);
        return (x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>
    /// Re-express <paramref name="inner"/> (normalised against the whole file) relative to
    /// <paramref name="box"/> (likewise), i.e. as a rect of the decoded margin buffer.
    /// </summary>
    private static (double X, double Y, double W, double H) Relative(
        (double X, double Y, double W, double H) inner,
        (double X, double Y, double W, double H) box)
        => ((inner.X - box.X) / box.W, (inner.Y - box.Y) / box.H, inner.W / box.W, inner.H / box.H);

    private static (double X, double Y, double W, double H)? IntersectRelative(
        (double X, double Y, double W, double H) rawRect,
        (double X, double Y, double W, double H) box)
        => CropRebase.TryNormalizeUnit(Relative(rawRect, box), out var clean) ? clean : null;

    /// <summary>The inverse of <see cref="Relative"/>: a rect of the margin buffer back to
    /// whole-file coordinates. This is how a crop drawn on screen becomes a storable rect.</summary>
    private static (double X, double Y, double W, double H) Absolute(
        (double X, double Y, double W, double H) inner,
        (double X, double Y, double W, double H) box)
        => (box.X + inner.X * box.W, box.Y + inner.Y * box.H, inner.W * box.W, inner.H * box.H);

    /// <summary>
    /// Params as they should be run against <see cref="_previewLinear"/> (or anything derived from
    /// it, such as the drag-resolution copy).
    ///
    /// On a split frame the decoder cut a MARGIN BOX out of the strip — the frame plus ~15% slack
    /// on each side — so the buffer is neither the whole scan (which the stored rect is normalised
    /// against) nor the frame itself. The rect is therefore rewritten into the buffer's own
    /// coordinates rather than dropped: dropping it would show the slack as part of the picture,
    /// and leaving it alone would cut a fraction of a fraction.
    ///
    /// While the crop tool is open the rect is suppressed entirely, which is what puts the slack on
    /// screen and lets a clipped edge be dragged back out.
    ///
    /// EVERY path that feeds _previewLinear to the pipeline goes through here. The rule lived
    /// inline in the debounced render for a while and the interactive drag path did not have it,
    /// so moving a slider re-cropped the preview while the settled render did not.
    /// </summary>
    private FrameParams ForPreview(FrameParams p)
    {
        SetSlideCameraWhiteBalance(p, CurrentFrame?.Path);
        if (_previewMargin is not { } box) return p;           // plain whole-file preview
        p = p.Clone();
        if (p.DustSpots.Count > 0)
            p.DustSpots = DustSpotsRelativeTo(p.DustSpots, box, CurrentPreviewFullSize);
        p.AutomaticDustMask = p.AutomaticDustMask?.RelativeTo(box);
        if (_cropEditing)
        {
            p.CropRect = null;
            return p;
        }
        if (UnorientRect(p.CropRect, p) is { } raw && IntersectRelative(raw, box) is { } relative)
        {
            p.CropRect = OrientRect(relative, p);
            return p;
        }
        if (p.CropRect is null && _previewFrameRect is null) return p;
        p.CropRect = OrientRect(_previewFrameRect, p);
        return p;
    }

    /// <summary>
    /// Carry a raw-space rect through the orientation the pipeline will have applied by the time it
    /// crops, so the two agree.
    ///
    /// <see cref="Pipeline.ProcessFrame"/> orients first and crops second, and a quarter turn swaps
    /// the buffer's axes underneath the rect. The straighten rotation is not applied here: it
    /// preserves the buffer's size, so a normalised rect survives it unchanged — the same reason
    /// <see cref="CropFrameSize"/> ignores it.
    /// </summary>
    private static (double X, double Y, double W, double H)? OrientRect(
        (double X, double Y, double W, double H)? rect, FrameParams p)
    {
        if (rect is not { } r) return null;
        for (int i = 0; i < (((p.QuarterTurns % 4) + 4) % 4); i++) r = RotateCropCw(r);
        if (p.FlipH) r = FlipCropH(r);
        if (p.FlipV) r = FlipCropV(r);
        return r;
    }

    /// <summary>
    /// <see cref="ForPreview"/> for an ARBITRARY frame rendered off a region decode of its own —
    /// the film strip, the sheet tiles, the contact sheet. Same rule, but the frame's position in
    /// its box is derived from the arguments instead of the current-frame fields.
    /// </summary>
    /// <param name="margin">The box that was decoded, in file coordinates, or null for a whole-file
    /// buffer (in which case the params are already right and come back untouched).</param>
    private FrameParams ForRegion(FrameParams p, RollFrame f,
        (double X, double Y, double W, double H)? margin, ImageBuffer? pixels = null)
    {
        SetSlideCameraWhiteBalance(p, f.Path);
        if (margin is not { } box) return p;
        var size = p.DustSpots.Count == 0 ? default
            : RegionFullSize(PreviewKey(f.Path, box), box, pixels);
        return ForBox(p, box, size);
    }

    // Keep the source dimensions alongside split tiles even after the larger preview
    // is evicted. A downsampled tile may have lost pixels on either axis to truncation.
    private readonly Dictionary<string, (double W, double H)> _regionSizes = new();

    private (double W, double H) RegionFullSize(string? key,
        (double X, double Y, double W, double H) box, ImageBuffer? pixels)
    {
        if (key is not null)
        {
            lock (_tiles)
                if (_regionSizes.TryGetValue(key, out var size)) return size;
            if (_previews.Get(key, promote: false) is { } entry)
                return (entry.SourceWidth / box.W, entry.SourceHeight / box.H);
        }
        return pixels is null ? default : (pixels.Width / box.W, pixels.Height / box.H);
    }

    private (double W, double H)? _previewStripSize;
    private (double W, double H) CurrentPreviewFullSize =>
        _previewMargin is { } box ? _previewStripSize ?? RegionFullSize(_previewKey, box, _previewLinear)
        : _previewLinear is { } raw ? (raw.Width, raw.Height) : default;

    private static List<DustSpot> DustSpotsRelativeTo(IReadOnlyList<DustSpot> spots,
        (double X, double Y, double W, double H) box, (double W, double H) fullSize) =>
        DustOverlayGeometry.RelativeTo(spots, box, fullSize);

    /// <summary>The inverse of <see cref="OrientRect"/>: an oriented-frame rect back into the raw
    /// file's axes. Undoes the flips first, then the turns, because the forward order is turns
    /// then flips.</summary>
    private static (double X, double Y, double W, double H)? UnorientRect(
        (double X, double Y, double W, double H)? rect, FrameParams p)
    {
        if (rect is not { } r) return null;
        if (p.FlipV) r = FlipCropV(r);
        if (p.FlipH) r = FlipCropH(r);
        for (int i = 0; i < (((p.QuarterTurns % 4) + 4) % 4); i++) r = RotateCropCcw(r);
        return r;
    }

    /// <summary>True once <see cref="LoadParams"/> has pushed the current frame's params into the
    /// UI, i.e. once <see cref="_cropRect"/> describes the CURRENT frame rather than the one being
    /// switched away from. <see cref="SplitCropOf"/> needs the distinction.</summary>
    private bool _paramsLoaded;

    /// <summary>
    /// Fold edits into the frame that owns the controls. During a switch they still describe
    /// the previous frame until LoadParams finishes. Writing them early erases split crops.
    /// </summary>
    private void CommitLiveParams(RollFrame? frame)
    {
        if (frame is null || !_paramsLoaded) return;
        // Through LiveParams.ForStorage, never raw: BuildParams suppresses the crop while the
        // tool is open — a statement about the PREVIEW — and stored, that null says "this frame
        // has no crop", which is permanent.
        //
        // Every way out of a frame arrives here, so with the tool left armed all three lost the
        // crop: creating a virtual copy (CreateVirtualCopies commits the parent, then
        // CLONES it, so one click erased both frames' crops), stepping to the next frame
        // (OnCurrentFrameChanged), and the idle autosave or the close (BuildProjectData). Nothing
        // looks wrong at the time — the tool is open, so the preview is uncropped anyway — and the
        // loss only shows on the next open.
        frame.Params = CurrentParamsForStorage();
    }

    /// <summary>
    /// The frame's own rect within its source file, or null when the frame owns the whole file.
    /// Split frames only — on an ordinary frame the file IS the frame.
    ///
    /// UN-oriented on the way out. CropRect is stored against the ORIENTED frame (that is what
    /// makes RotateCropCw and friends correct, and the whole reason the crop travels with a quarter
    /// turn), but the region decoder addresses the raw file. The two coincide at import, when
    /// orientation is identity — which is why this went unnoticed — and diverge the moment the user
    /// rotates a split frame: the decoder would then cut a sideways box out of the strip.
    /// </summary>
    private (double X, double Y, double W, double H)? SplitRectOf(RollFrame frame)
    {
        if (!IsFrameSplit(frame)) return null;
        // The current frame's crop lives in _cropRect and is only written back to Params when the
        // frame is left, so a crop the user just committed is not in Params yet — the resync that
        // follows SetCrop would re-bake the region the user just replaced. Read the live rect, but
        // only once _paramsLoaded says _cropRect actually belongs to this frame: during a frame
        // SWITCH it still holds the outgoing frame's crop.
        bool current = ReferenceEquals(frame, CurrentFrame) && _paramsLoaded;
        var live = current ? _cropRect : frame.Params.CropRect;
        if (live is not { } rect) return null;
        // A full-frame rect gains nothing from the region path and would only bypass the cache
        // entry the rest of the roll shares. Checked before un-orienting: a turn permutes the
        // rect's components but not its full-frame-ness.
        if (rect.W >= 0.999 && rect.H >= 0.999) return null;
        // The live orientation for the current frame, the stored one otherwise — matching whichever
        // rect was just read, since the two travel together.
        return UnorientRect(rect, current
            ? new FrameParams { QuarterTurns = _quarterTurns, FlipH = _flipH, FlipV = _flipV }
            : frame.Params);
    }

    private (double X, double Y, double W, double H)? SplitCellOf(RollFrame frame)
    {
        return frame.Params.SplitCell is { W: > 0, H: > 0 } cell ? cell : null;
    }

    private static (double X, double Y, double W, double H) UnionRect(
        (double X, double Y, double W, double H) a, (double X, double Y, double W, double H) b)
    {
        double x0 = Math.Min(a.X, b.X), y0 = Math.Min(a.Y, b.Y);
        double x1 = Math.Max(a.X + a.W, b.X + b.W), y1 = Math.Max(a.Y + a.H, b.Y + b.H);
        return (x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>The region to decode before downsampling. Keep the original cell and any
    /// crop extending beyond it available in the crop tool, with optional slack on each side.
    /// A null region decodes the whole file.</summary>
    private (double X, double Y, double W, double H)? SplitCropOf(RollFrame frame)
    {
        if (SplitRectOf(frame) is not { } rect) return null;
        var region = SplitCellOf(frame) is { } cell ? UnionRect(rect, cell) : rect;
        return region.W >= 0.999 && region.H >= 0.999 ? null : WithMargin(region);
    }

    private static bool IsFrameSplit(RollFrame frame) => frame.Params.IsSplitFrame;

    /// <summary>Sources with split cells. Whole-source crop evidence from these paths is
    /// excluded from roll references, since a strip can contain more than one negative.</summary>
    private readonly HashSet<string> _splitPaths = new(StringComparer.OrdinalIgnoreCase);

    internal StripSource StripSource => new(_colorPipelineVersion, PresentationColorManagement, _tiffInputAssumption);

    internal RollFrame[] SourceFrames(string path) => Frames
        .Where(f => StringComparer.OrdinalIgnoreCase.Equals(path, f.Path)).OrderBy(f => f.IsVirtual).ToArray();

    internal FrameParams[] ExistingStripParams(string path)
    {
        CommitLiveParams(CurrentFrame);
        return SourceFrames(path).Select(f => f.Params.Clone()).ToArray();
    }

    internal void ReplaceStrip(string path, IReadOnlyList<SplitFrameSpec>? specs, double margin)
    {
        var previous = SourceFrames(path);
        if (previous.Length == 0 || specs is { Count: 0 }) return;
        CommitLiveParams(CurrentFrame);
        var old = previous.Select(f => f.Params).ToArray();
        IReadOnlyList<FrameParams> next = specs is null ? [StripReconciler.RestoreWholeFrame(old)]
            : StripReconciler.Reconcile(old, specs, margin, InitialCrop);
        int anchor = previous.Min(Frames.IndexOf);
        BeginStructuralEdit();
        _thumbnails.CancelPasses(); CancelRollAnalysis();
        _renderCts?.Cancel(); _patchCts?.Cancel(); _switchToken++;
        _prevFrame = null;
        _paramsLoaded = false;
        _reordering = true;
        try
        {
            foreach (var f in previous) { ClearThumbnail(f); Frames.Remove(f); }
            for (int i = 0; i < next.Count; i++)
                Frames.Insert(anchor + i, new RollFrame(path, i > 0)
                    { Params = next[i], SourceFingerprint = previous[0].SourceFingerprint });
            CurrentFrame = null;
        }
        finally { _reordering = false; }
        string fullPath = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) fullPath = fullPath.ToUpperInvariant();
        lock (_tiles)
        {
            _previews.InvalidateSource(fullPath);
            _tiles.InvalidateSource(fullPath);
            foreach (string key in _regionSizes.Keys.Where(k => k.StartsWith(fullPath + "|", StringComparison.Ordinal)).ToArray())
                _regionSizes.Remove(key);
        }
        _preparedPreviews.Clear();
        _filmPreviews.Clear();
        ClearZoomSlots();
        SplitMargin = margin;
        CurrentFrame = Frames[anchor];
        ResetUndoAfterStructural();
        RestartThumbnails();
        if (!_thumbnails.IsRollWarm) StartRollWarmUp();
    }

    private void RefreshSplitPaths()
    {
        _splitPaths.Clear();
        foreach (var frame in Frames)
            if (IsFrameSplit(frame)) _splitPaths.Add(frame.Path);
    }

    /// <summary>
    /// Cache identity of one decoded image: the file, plus the region of it that was decoded.
    ///
    /// The rect has to be in the key because a split scan is several DIFFERENT images inside one
    /// file — keying on the path alone hands every frame of the strip whichever slice was decoded
    /// first. Virtual copies of a whole frame carry no rect and so keep sharing one entry, which
    /// is what they should do: they really are the same pixels.
    /// </summary>
    private string PreviewKey(string path, (double X, double Y, double W, double H)? preCrop)
        => PreviewKey(path, preCrop, _colorPipelineVersion, _tiffInputAssumption);

    private static string PreviewKey(
        string path,
        (double X, double Y, double W, double H)? preCrop,
        ColorPipelineVersion pipelineVersion,
        TiffInputAssumption tiffInputAssumption, SourceStamp? stamp = null)
    {
        string revision = (stamp ?? SourceStamp.TryCapture(path))?.Key ?? $"missing:{path}";
        string source = preCrop is { } pc
            ? FormattableString.Invariant($"{revision}|{pc.X:R},{pc.Y:R},{pc.W:R},{pc.H:R}")
            : revision;
        return $"{source}|color-pipeline:{(int)pipelineVersion}|tiff-input:{(int)tiffInputAssumption}";
    }

    /// <summary>
    /// As above, but for a frame that owns only part of its source file.
    ///
    /// A split scan holds several negatives, and previewing one by downsampling the whole strip
    /// and cropping a slice out of it spends the preview budget on the other frames: a strip cut
    /// six ways leaves each frame about 260 px of the 1600, which is visibly soft. When
    /// <paramref name="preCrop"/> is given the region is cut from the source FIRST and
    /// downsampled after, so the frame gets the whole budget. Such previews are cached under a
    /// key that includes the rect — six frames of one file are six different images, and sharing
    /// one entry between them (which is right for virtual copies of a whole frame) would serve
    /// each of them the first one's pixels.
    /// </summary>
    private Task<PreviewCache.Entry> PreviewAsync(string path,
                                                  (double X, double Y, double W, double H)? preCrop)
    {
        ColorPipelineVersion pipelineVersion = _colorPipelineVersion;
        TiffInputAssumption tiffInputAssumption = _tiffInputAssumption;
        return PreviewAsync(path, preCrop, pipelineVersion, tiffInputAssumption);
    }

    private Task<PreviewCache.Entry> PreviewAsync(
        string path,
        (double X, double Y, double W, double H)? preCrop,
        ColorPipelineVersion pipelineVersion,
        TiffInputAssumption tiffInputAssumption)
    {
        SourceStamp stamp;
        try { stamp = SourceStamp.Capture(path); }
        catch (Exception ex) { return Task.FromException<PreviewCache.Entry>(ex); }
        string key = PreviewKey(path, preCrop, pipelineVersion, tiffInputAssumption, stamp);
        long generation = _previews.Generation;

        if (_previews.Get(key) is { } hit)
        {
            RenderTrace.Count("decode.preview.hit");
            CaptureTile(key, hit.Working, generation, stamp);
            return Task.FromResult(hit);
        }
        lock (_decoding)
        {
            if (_decoding.TryGetValue(key, out var running) && running.Generation == generation)
            {
                RenderTrace.Count("decode.preview.join");
                return running.Task;
            }
            RenderTrace.Count("decode.preview.miss");
            Task<PreviewCache.Entry> task = Task.Run(() =>
            {
                using var decodeTrace = RenderTrace.Scope("decode.preview");
                // Straight to preview size: the full-resolution float frame this used to decode
                // and immediately throw away is the biggest allocation in the program.
                var (preview, srcW, srcH) = preCrop is { } rect
                    ? ImageIo.LoadWorkingPreviewRegion(
                        path,
                        rect,
                        PreviewMaxEdge,
                        pipelineVersion,
                        ColorManagement,
                        tiffInputAssumption)
                    : ImageIo.LoadWorkingPreview(
                        path,
                        PreviewMaxEdge,
                        pipelineVersion,
                        ColorManagement,
                        tiffInputAssumption);
                if (preCrop is { } box)
                    RememberRegionSize(key, box, srcW, srcH, generation,
                        RawDecode.IsRawExtension(path) ? null : RasterInput.ReadSize(path));
                stamp.RequireCurrent();
                DecodedSources.Track(preview, stamp);
                var e = new PreviewCache.Entry(preview, srcW, srcH) { Source = stamp };
                if (_previews.PutIfCurrent(key, e.Working, e.SourceWidth, e.SourceHeight, generation, stamp))
                    CaptureTile(key, e.Working, generation, stamp);
                return e;
            });
            _decoding[key] = (generation, task);
            _ = task.ContinueWith(completed =>
                {
                    lock (_decoding)
                    {
                        if (_decoding.TryGetValue(key, out var current) &&
                            ReferenceEquals(current.Task, completed))
                            _decoding.Remove(key);
                    }
                },
                                  TaskScheduler.Default);
            return task;
        }
    }

    // Called with bounded source groups by preview loaders. Every cell is registered in
    // _decoding before work begins, so foreground preview requests join the same batch.
    private Task<PreviewCache.Entry[]> PreviewBatchAsync(
        string path,
        (double X, double Y, double W, double H)?[] rects,
        ColorPipelineVersion pipelineVersion,
        TiffInputAssumption inputAssumption)
    {
        SourceStamp stamp;
        try { stamp = SourceStamp.Capture(path); }
        catch (Exception ex) { return Task.FromException<PreviewCache.Entry[]>(ex); }
        long generation = _previews.Generation;
        var tasks = new Task<PreviewCache.Entry>[rects.Length];
        var pending = new List<(string Key, (double X, double Y, double W, double H)? Rect,
            TaskCompletionSource<PreviewCache.Entry> Completion)>();
        lock (_decoding)
        {
            for (int i = 0; i < rects.Length; i++)
            {
                string key = PreviewKey(path, rects[i], pipelineVersion, inputAssumption, stamp);
                if (_previews.Get(key) is { } hit)
                {
                    CaptureTile(key, hit.Working, generation, stamp);
                    tasks[i] = Task.FromResult(hit);
                }
                else if (_decoding.TryGetValue(key, out var running) && running.Generation == generation)
                    tasks[i] = running.Task;
                else
                {
                    var completion = new TaskCompletionSource<PreviewCache.Entry>(TaskCreationOptions.RunContinuationsAsynchronously);
                    tasks[i] = completion.Task;
                    pending.Add((key, rects[i], completion));
                    _decoding[key] = (generation, completion.Task);
                }
            }
            if (pending.Count > 0)
                _ = Task.Run(() =>
                {
                    try
                    {
                        using var trace = RenderTrace.Scope("decode.preview.source-batch");
                        var decoded = ImageIo.LoadWorkingPreviewBatch(path, pending.Select(p => p.Rect).ToArray(),
                            PreviewMaxEdge, pipelineVersion, ColorManagement, inputAssumption);
                        (int W, int H)? rasterSize = !RawDecode.IsRawExtension(path) && pending.Any(p => p.Rect.HasValue)
                            ? RasterInput.ReadSize(path) : null;
                        stamp.RequireCurrent();
                        for (int i = 0; i < pending.Count; i++)
                        {
                            var item = pending[i];
                            var (working, width, height) = decoded[i];
                            if (item.Rect is { } box)
                                RememberRegionSize(item.Key, box, width, height, generation, rasterSize);
                            DecodedSources.Track(working, stamp);
                            var entry = new PreviewCache.Entry(working, width, height) { Source = stamp };
                            if (_previews.PutIfCurrent(item.Key, working, width, height, generation, stamp))
                                CaptureTile(item.Key, working, generation, stamp);
                            item.Completion.TrySetResult(entry);
                        }
                    }
                    catch (Exception ex)
                    {
                        foreach (var item in pending) item.Completion.TrySetException(ex);
                    }
                    finally
                    {
                        lock (_decoding)
                            foreach (var item in pending)
                                if (_decoding.TryGetValue(item.Key, out var current)
                                    && ReferenceEquals(current.Task, item.Completion.Task))
                                    _decoding.Remove(item.Key);
                    }
                });
        }
        return Task.WhenAll(tasks);
    }

    // ── Sheet tiles: one small LINEAR negative per source file, resident for the whole roll ─────
    //
    // The roll's cover contact sheet has to stay current as frames are edited, and re-deriving it
    // from the preview cache would not do: previews are ~20 MB each and get evicted, so a sheet
    // rebuild after a long session would re-decode the roll (60 MP × 36 ≈ 28 s). These tiles are
    // ~0.8 MB each — a 36-frame roll is ~29 MB, which is nothing against the preview budget — so
    // they simply stay for as long as the roll is open, and ANY parameter change re-renders the
    // affected cells with zero decoding. The film strip's thumbnails are re-rendered from them
    // too, which is what stops 「应用标定到整卷」 from triggering a decode pass.
    //
    // LINEAR negatives, deliberately: the pipeline still has to run per frame, because that is
    // what a params change changes.
    //
    // Keyed by PREVIEW KEY, not by source path — a split scan's six negatives are six tiles. Under
    // a path key the first slice decoded claimed the entry for the whole strip (CaptureTile returns
    // early when the key is present), so the other five frames drew their thumbnail from frame 1's
    // pixels and then cropped THAT by their own rect: a slice of the wrong slice, at whatever
    // aspect the double crop produced. Virtual copies of a whole frame have no rect in their key
    // and still share one tile, which is correct.
    private const int TileMaxEdge = 320;   // ≈ the cell width of a 2048 px sheet at 6 columns
    private readonly RollTileCache _tiles;

    private void RememberRegionSize(string key, (double X, double Y, double W, double H) box,
        int sourceWidth, int sourceHeight, long generation, (int W, int H)? rasterSize)
    {
        // Raster headers give the exact file size even when the box edges round to
        // different pixels. RAW preview decodes report the full-resolution region.
        (double W, double H) size = rasterSize is { } full
            ? full : (sourceWidth / box.W, sourceHeight / box.H);
        lock (_tiles)
            if (generation == _previews.Generation) _regionSizes[key] = size;
    }

    private void CaptureTile(string key, WorkingFrame preview, long generation, SourceStamp stamp)
    {
        // File attributes and resampling can take much longer than a dictionary lookup.
        // ClearPreviewCaches can invalidate the generation while this tile is prepared.
        long tileGeneration = _tiles.Generation;
        if (_previews.Generation != generation || !stamp.IsCurrent || _tiles.Contains(key)) return;
        WorkingFrame tile = DecodedSources.Track(
            preview.WithPixels(Resample.Box(preview.Pixels, TileMaxEdge)), stamp);
        lock (_tiles)
        {
            if (_previews.Generation != generation) return;
            _tiles.Put(key, tile, stamp, tileGeneration);
        }
    }

    private void ClearTiles() { lock (_tiles) _tiles.Clear(); }

    private void ClearPreviewCaches() => _cachePressure.ClearAll();

    private void ClearPreviewCacheLayers()
    {
        ImageIo.ClearParentDecode();
        RawDecode.ClearSourceCache();
        _negativeCameraTransforms.Clear();
        _previewWarmup.Cancel();
        _preparedPreviews.Clear();
        _filmPreviews.Clear();
        // Keep cache invalidation and tile insertion under one gate: a decode from the previous
        // roll must never repopulate either cache after a switch.
        lock (_tiles)
        {
            _previews.Clear();
            _tiles.Clear();
            _regionSizes.Clear();
        }
    }

    private void ProtectNearbyPreviews(RollFrame frame)
    {
        int index = Frames.IndexOf(frame);
        if (index < 0) return;
        var keys = new List<string>(3);
        for (int offset = -1; offset <= 1; offset++)
        {
            int neighbour = index + offset;
            if (neighbour < 0 || neighbour >= Frames.Count) continue;
            RollFrame candidate = Frames[neighbour];
            keys.Add(PreviewKey(candidate.Path, SplitCropOf(candidate)));
        }
        string currentKey = PreviewKey(frame.Path, SplitCropOf(frame));
        _previews.Protect(keys, currentKey);
        _tiles.Protect(keys, currentKey);
    }

    /// <summary>One full-resolution buffer for sharp patches and dust analysis. Photo export
    /// releases this slot so it does not retain a second full-size source.</summary>
    /// <remarks>A record CLASS, not a tuple: it is written from a decode worker and read
    /// on the UI thread, and only a reference assignment is atomic.</remarks>
    private sealed record FullSlot(
        string Path,
        ColorPipelineVersion PipelineVersion,
        TiffInputAssumption TiffInputAssumption,
        WorkingFrame Working,
        SourceStamp Source,
        (double X, double Y, double W, double H)? Box,
        RawDecode.RawBackend Backend, RawDecode.FbddMode Fbdd);
    private volatile FullSlot? _fullSlot;

    [ObservableProperty] private Bitmap? _previewImage;

    // ── Bitmap lifetime ─────────────────────────────────────────────────────────
    //
    // Every displayed bitmap owns an UNMANAGED framebuffer behind a tiny managed object — a
    // 1600 px preview is ~6.8 MB of pixels the GC cannot see and never feels pressure from. The
    // render path mints a fresh one per frame, so dragging one slider for a minute leaks a
    // gigabyte and a full editing session reached 7 GB resident. They have to be disposed.
    //
    // They cannot be disposed AT the moment they are displaced, though: the compositor may still
    // be drawing the outgoing frame on the render thread, and freeing its pixels there is an
    // access violation rather than a leak. So disposal is delayed by a grace period — long enough
    // that no in-flight pass can still hold the buffer, short enough that the backlog stays a
    // handful of frames. The count cap covers bursts (a roll-wide thumbnail rebuild retires the
    // whole film strip at once) where waiting on the clock alone would let the backlog grow.
    private const int RetireGraceMs = 500;
    private const int RetireMaxHeld = 12;
    private readonly Queue<(Bitmap Bmp, long Stamp)> _retired = new();

    /// <summary>Hand a no-longer-displayed bitmap to the delayed-disposal queue, and drain whatever
    /// has since aged out. Null-safe; never retires the negative-view stash, which
    /// <see cref="ShowPositiveView"/> still owns.</summary>
    internal void Retire(Bitmap? displaced)
    {
        if (displaced is not null && !ReferenceEquals(displaced, _savedPositive))
            _retired.Enqueue((displaced, Environment.TickCount64));
        long now = Environment.TickCount64;
        while (_retired.Count > 0
               && (_retired.Count > RetireMaxHeld || now - _retired.Peek().Stamp > RetireGraceMs))
            _retired.Dequeue().Bmp.Dispose();
    }

    partial void OnPreviewImageChanging(Bitmap? oldValue, Bitmap? newValue)
    {
        if (!ReferenceEquals(oldValue, newValue)) Retire(oldValue);
        if (newValue is null) ClearPreviewPresentation();
    }

    partial void OnSprocketMaskOverlayChanging(Bitmap? oldValue, Bitmap? newValue)
    {
        if (!ReferenceEquals(oldValue, newValue)) Retire(oldValue);
    }

    partial void OnDustMaskOverlayChanging(Bitmap? oldValue, Bitmap? newValue)
    {
        if (!ReferenceEquals(oldValue, newValue)) Retire(oldValue);
    }

    private void InvalidatePositiveThumbnail(RollFrame frame) => _thumbnails.InvalidatePositive(frame);
    private void ClearThumbnail(RollFrame frame) => _thumbnails.Clear(frame);

    // Batch paste and auto-crop can change the grade alone, or also reorient
    // the negative. An ordinary inner crop does not affect the negative.
    private void ApplyThumbnailEdit(RollFrame frame, FrameParams next)
    {
        var old = frame.Params;
        var margin = SplitCropOf(frame);
        frame.Params = next;
        if (old.IsPositiveFilm != next.IsPositiveFilm || old.QuarterTurns != next.QuarterTurns
            || old.FlipH != next.FlipH || old.FlipV != next.FlipV || old.Rotation != next.Rotation
            || margin != SplitCropOf(frame))
            ClearThumbnail(frame);
        else InvalidatePositiveThumbnail(frame);
    }

    /// <summary>Reclaim bulk-operation buffers without forcing a compacting, stop-the-world GC
    /// on the UI thread. Background collection leaves the preview and input loop responsive.</summary>
    private static void ReleaseBulkBuffers()
    {
        ImageIo.ClearParentDecode();
        using var trace = RenderTrace.Scope("bulk.release-buffers");
        GC.Collect(2, GCCollectionMode.Forced, blocking: false, compacting: false);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayStatus), nameof(TaskCenterForegroundText), nameof(TaskCenterSummary))]
    private string _statusText = EmptyRollPrompt;
    private static string EmptyRollPrompt => Loc.T("打开一张负片（RAW 或 TIFF）开始。");
    /// <summary>Which background stage is running (识别校正图 / 解耦矩阵 / 色度补偿 / 后台解码).
    /// Empty when idle. Shown in the status bar beside <see cref="StatusText"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTaskCenterContent), nameof(TaskCenterBackgroundText), nameof(TaskCenterSummary), nameof(RollProgressDetail))]
    private string _backgroundStatus = "";
    /// <summary>
    /// True while the roll-wide auto-inversion is still pooling frames — i.e. while what is on
    /// screen comes from stage 1's SINGLE-frame measurement broadcast to the whole roll.
    ///
    /// Drives a dismissible notice over the preview. The provisional state is not a defect worth
    /// hiding, but it is indistinguishable from the finished result by eye: the opening frame's
    /// solve stands in for the roll, and on a roll whose first frame is unrepresentative (roll 21
    /// opens on P8060012, whose kept area holds no highlight) every thumbnail is visibly off until
    /// stage 2 lands and the strip jumps. Saying so is what stops that reading as "this tool is
    /// broken" during the seconds before the real answer arrives.
    ///
    /// Set alongside stage 1's broadcast and cleared by <see cref="FinishAutoInvert"/>, so it
    /// tracks the analysis rather than a timer.
    /// </summary>
    [ObservableProperty] private bool _rollAnalysisPending;

    /// <summary>
    /// Set when the user dismisses the <see cref="RollAnalysisPending"/> notice, so it stays down
    /// for the rest of THIS analysis. Cleared when a new one starts — a dismissal is about the
    /// notice in front of them, not a permanent preference.
    /// </summary>
    [ObservableProperty] private bool _rollAnalysisNoticeDismissed;

    /// <summary>Whether the notice is actually on screen: pending AND not dismissed.</summary>
    public bool ShowRollAnalysisNotice => RollAnalysisPending && !RollAnalysisNoticeDismissed;

    partial void OnRollAnalysisPendingChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowRollAnalysisNotice));
        NotifyRollBroadcastHints();
    }

    partial void OnRollAnalysisNoticeDismissedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowRollAnalysisNotice));
        OnPropertyChanged(nameof(ShowRollProgressBanner));
    }

    /// <summary>Dismiss the roll-analysis notice. The analysis itself keeps running.</summary>
    public void DismissRollAnalysisNotice() => RollAnalysisNoticeDismissed = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowProgress), nameof(HasTaskCenterContent), nameof(TaskCenterForegroundText), nameof(TaskCenterSummary))]
    [NotifyPropertyChangedFor(nameof(CanEditLensCorrection))]
    [NotifyPropertyChangedFor(nameof(CanAutoCrop), nameof(CanAutoCropCurrent), nameof(CanAutoCropBatch))]
    [NotifyPropertyChangedFor(nameof(CanResetCropToSplitCell))]
    [NotifyPropertyChangedFor(nameof(CanSyncReferenceCrop))]
    private bool _isBusy;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditLensCorrection))]
    [NotifyPropertyChangedFor(nameof(CanAutoCrop), nameof(CanAutoCropCurrent), nameof(CanAutoCropBatch))]
    [NotifyPropertyChangedFor(nameof(CanResetCropToSplitCell), nameof(ShowAutoCropSplitHint))]
    [NotifyPropertyChangedFor(nameof(CanSyncReferenceCrop))]
    [NotifyPropertyChangedFor(nameof(CanToggleLogView))]
    [NotifyPropertyChangedFor(nameof(CanToggleHdrInWorkspace))]
    [NotifyPropertyChangedFor(nameof(DisplayStatus))]
    [NotifyPropertyChangedFor(nameof(HasPreviewAccuracyStatus))]
    private bool _hasImage;
    [ObservableProperty] private string _fileName = "";
    [ObservableProperty] private HistogramData? _histogram;   // RGB histogram of the rendered positive

    partial void OnHistogramChanged(HistogramData? value) => OnPropertyChanged(nameof(HistogramTooltip));

    // ══ Roll (multi-frame) ══════════════════════════════════════════════════════
    public string ArchivalSummary
    {
        get
        {
            static string Line(params string[] values) => string.Join(" · ",
                values.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()));
            var n = Notes;
            string[] lines = [Line(n.FilmStock, n.Format, string.IsNullOrWhiteSpace(n.FilmIso) ? "" : $"ISO {n.FilmIso.Trim()}"),
                Line(n.CameraBody, n.DevProcess, n.DevDate), Line(n.DevLab, n.Location, n.RollNumber, n.RollNote)];
            string summary = string.Join(Environment.NewLine, lines.Where(line => line.Length > 0));
            return summary.Length == 0 ? Loc.T("未填写卷信息") : summary;
        }
    }

    public RollNotes Notes { get; } = new();
    public ObservableCollection<RollFrame> Frames { get; } = new();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSplitCell), nameof(CanResetCropToSplitCell))]
    [NotifyPropertyChangedFor(nameof(IsCurrentFrameSplit), nameof(CanAutoCropCurrent))]
    [NotifyPropertyChangedFor(nameof(ShowAutoCropSplitHint), nameof(AutoCropSplitHintText))]
    private RollFrame? _currentFrame;
    private RollFrame? _prevFrame;
    private int _switchToken;
    private bool _suppressRender;
    private bool _configLoad;   // true while LoadRollWithConfigAsync drives LoadRollAsync (keeps roll ops)

    /// <summary>Raised after a frame's params load into the UI, so the view can sync the curve editor.</summary>
    public event Action<FrameParams>? FrameParamsLoaded;

    /// <summary>Raised once after a NEW roll's first frame is ready, so the view can prompt sprocket confirm.</summary>
    public event Action? RollImported;
    private bool _pendingSprocketPrompt;

    partial void OnCurrentFrameChanging(RollFrame? value)
    {
        if (!_reordering && IsDiNodeTapActive) Observe(PreviewObservationMode.Normal);
        CancelDarkroomRotationEdit();
        CancelDarkroomOpticalCropEdit();
    }

    partial void OnCurrentFrameChanged(RollFrame? value)
    {
        FilmstripSelection.SetCurrent(value);
        NotifyCalibrationState();
        _lensCorrectionGeneration++;
        LensCorrectionStatusText = "";
        NotifyRollBroadcastHints();
        // A reorder pulls the selected frame out of Frames and puts it back, which the strip's
        // SelectedItem binding reports as null-then-reselect. Nothing about the frame changed, so
        // neither half of that is a real switch: folding params against the null would run with no
        // outgoing frame, and the re-select would re-render a frame already on screen.
        if (_reordering) return;

        CancelAccurateSettle();
        ClearAccurateSource();
        _cinemaNodePreviews.Clear();
        CloseAllDarkroomFloatingWindows();
        SetSmartCastFeedback(null);

        // Persist the outgoing frame's live edits before swapping in the new one.
        // Skipped during a restore switch — the frames already hold the restored params.
        // _paramsLoaded (inside CommitLiveParams) is the load-in-flight half of this guard, and it
        // is the half that matters on import: HasImage stays true from the PREVIOUS roll, so on its
        // own it lets the incoming roll's first frame be overwritten with the old roll's controls.
        if (_prevFrame is not null && HasImage && !_restoring && _paramsLoaded)
        {
            CommitLiveParams(_prevFrame);
            CommitUndo(_prevFrame);   // flush any pending edit on the outgoing frame
            _thumbnails.OutgoingTask = EnqueueOutgoingThumbnailRefresh(_prevFrame);
        }
        _prevFrame = value;
        NotifyCalibrationInfo();
        if (value is not null)
        {
            ImageIo.SwitchParentSource(value.Path);
            _ = SwitchFrameAsync(value);
        }
    }

    /// <summary>True while <see cref="Reorder"/> is shuffling Frames — see the guard above.</summary>
    private bool _reordering;
    internal bool IsReorderingFrames => _reordering;

    // ══ Undo / redo ═══════════════════════════════════════════════════════════
    private readonly RollUndoHistory _history;
    // Read-only depth view for existing diagnostics. Async tools also observe the edit generation.
    private readonly IReadOnlyCollection<RollSnapshot> _undo;
    private int _editVersion;
    private bool _restoring;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanUndoActiveEdit))] private bool _canUndo;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanRedoActiveEdit))] private bool _canRedo;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanUndoActiveEdit), nameof(CanRedoActiveEdit))]
    private (bool CanUndo, bool CanRedo)? _dustHistory;

    public bool CanUndoActiveEdit => DustHistory?.CanUndo ?? CanUndo;
    public bool CanRedoActiveEdit => DustHistory?.CanRedo ?? CanRedo;

    private void SetUndoBaseline() => _history.SetUndoBaseline();
    private void MarkEdit() => _history.MarkEdit(_interacting);
    private void CommitUndo(RollFrame? liveOwner = null)
    {
        if (!_restoring) _history.CommitUndo(liveOwner);
    }

    public void Undo()
    {
        CancelRingAroundSession();
        StatusText = _history.Undo() ? Loc.F($"已撤销（剩余 {_history.UndoCount} 步）") : Loc.T("没有可撤销的操作");
    }

    public void Redo() =>
        StatusText = _history.Redo() ? Loc.F($"已重做（剩余 {_history.RedoCount} 步）") : Loc.T("没有可重做的操作");

    private void RestoreSnapshot(RollSnapshot snap)
    {
        _restoring = true;
        try
        {
            var state = snap.State;
            _rollCalibration = state.Calibration.Clone();
            if (_renderWorkflow != state.Workflow) CloseAllDarkroomFloatingWindows();
            _renderWorkflow = state.Workflow;
            bool structureChanged = !Frames.SequenceEqual(snap.Frames);
            if (structureChanged)
            {
                _thumbnails.CancelPasses(); CancelRollAnalysis();
                _renderCts?.Cancel(); _patchCts?.Cancel(); _switchToken++;
                _reordering = true;
                try
                {
                    foreach (RollFrame f in Frames) ClearThumbnail(f);
                    Frames.Clear();
                    foreach (RollFrame f in snap.Frames) Frames.Add(f);
                    CurrentFrame = null;
                }
                finally { _reordering = false; }
                _prevFrame = null;
                _paramsLoaded = false;
            }
            snap.RestoreFrames();
            if (_filmSystemProfile != state.FilmSystemProfile)
            {
                CancelRollAnalysis();
                _filmSystemProfile = state.FilmSystemProfile;
                NeedsRecalibration = state.NeedsRecalibration;
                ClearGreyCard();
                foreach (var frame in Frames) InvalidatePositiveThumbnail(frame);
                NotifyCalibrationInfo();
            }
            NotifyCalibrationState();
            RefreshSplitPaths();
            SplitMargin = state.Margin;
            int idx = Math.Clamp(snap.Index, 0, Math.Max(0, Frames.Count - 1));
            _lccFlatField = state.LccField;
            _lccSourcePath = state.LccPath;
            LccAvailable = state.LccField is not null;
            LccEnabled = state.LccEnabled;
            NotifyProjectDependencies();
            if (idx < Frames.Count && ReferenceEquals(Frames[idx], CurrentFrame))
                LoadParams(CurrentFrame!.Params);   // same frame → reload UI from restored params
            else if (idx < Frames.Count)
                CurrentFrame = Frames[idx];          // different frame → switch reloads params
            RestartThumbnails();
        }
        finally { _restoring = false; }
    }

    // ══ Stage 1 — 整卷校准 (FilmBase, density domain) ═══════════════════════════

    /// <summary>
    /// The camera's own colour matrix for this roll, read once at import. Roll-level like
    /// <see cref="_decoupleMatrix"/> and for the same reason: it is a property of the capture
    /// device, identical for every frame, and re-reading it per frame would only cost time.
    ///
    /// Null for scans (their ICC path already characterises them) and for cameras LibRaw does
    /// not know, which is the historical uncharacterised behaviour.
    /// </summary>

    // Path A 分光解耦（卷级；导入时从 R/G/B 校正图算出，应用到整卷）
    private double[,]? _decoupleMatrix;
    // NOT accompanied by a DecoupleChromaAmp, deliberately. Inversion treats amp and the chroma
    // matrix as mutually EXCLUSIVE paths, not as two layers: with a matrix present it multiplies
    // by the bare chroma_grade and never reads amp (Inversion.cs, the useMatrix branch). The
    // matrix is the better of the two — ChromaAxisCompensationMatrix already carries 1/amp per
    // chroma AXIS (yellow-blue, red-green), where amp is one scalar per RGB channel — so the
    // roll carries the matrix alone. The CLI computes both only because --decouple-chroma-amp
    // exists as a fallback for callers that have no matrix. Setting one here would be dead state.
    private double[,]? _decoupleChromaMatrix;

    // Roll-level calibration SOURCE paths retained for .ncproj save (matrices/field are
    // recomputed from these on project load — the project file never stores the matrix itself).
    private string? _calSourceDir;      // Path-A calibration directory
    private string[]? _calRgbPaths;     // resolved [R, G, B] cal files
    private string? _lccSourcePath;     // LCC flat-field reference file

    // LCC 参考与启用选择均为卷级；FrameParams 携带该卷当前有效的运行时引用。
    private ImageBuffer? _lccFlatField;
    [ObservableProperty] private bool _lccAvailable;
    [ObservableProperty] private bool _lccEnabled;
    [ObservableProperty] private string _lccStatus = Loc.T("未载入平场校正");
    partial void OnLccEnabledChanged(bool value)
    {
        if (value && LccAvailable && !_restoring && !_configLoad && !_suppressRender
            && (_lensCorrectionHasVignette || Frames.Any(f => !ReferenceEquals(f, CurrentFrame) && f.Params.LensCorrectionHasVignette)))
        {
            _lccEnabled = false;
            OnPropertyChanged(nameof(LccEnabled));
            StatusText = Loc.T("仍有元数据暗角校正：请先重置整卷滑块，再启用 LCC。");
            return;
        }
        NotifyLensfunInfo();
        NotifyCalibrationInfo();
        foreach (RollFrame frame in Frames)
            frame.Params.LccFlatField = value && LccAvailable ? _lccFlatField : null;
        InvalidateOpticalCalibration();
        NotifyProjectDependencies();
        if (_roll is not null && _paramsLoaded && !_configLoad && !_restoring)
        {
            foreach (RollFrame frame in Frames) InvalidatePositiveThumbnail(frame);
            RestartThumbnails();
        }
    }

    /// <summary>Load a flat-field reference (RAW/TIFF) → mean-normalised LCC field, roll-level.</summary>
    public async Task LoadLccAsync(string path)
    {
        try
        {
            long generation = _previews.Generation;
            ColorPipelineVersion pipeline = _colorPipelineVersion;
            TiffInputAssumption input = _tiffInputAssumption;
            bool raw = RollIsRaw;
            ImageBuffer ff = await Task.Run(() => LoadLccField(
                path, pipeline, input, raw));
            if (generation != _previews.Generation) return;
            _lccFlatField = ff;
            _lccSourcePath = path;
            LccAvailable = true;
            bool wasEnabled = LccEnabled;
            LccEnabled = true;   // triggers render
            foreach (RollFrame frame in Frames) frame.Params.LccFlatField = LccEnabled ? ff : null;
            // Replacing an already-enabled field does not change the boolean property, but it
            // still changes the optical domain the stored endpoints were measured in.
            if (wasEnabled)
                InvalidateOpticalCalibration();
            LccStatus = Loc.T("已载入平场：") + Path.GetFileName(path);
            NotifyProjectDependencies();
            MarkRollDirty();
            RestartThumbnails();
        }
        catch (Exception ex) { LccStatus = Loc.T("平场载入失败：") + ex.Message; }
    }

    /// <summary>Decode an LCC reference through the same typed input contract as its roll.
    /// RAW remains camera-native UniWB; TIFF follows the roll's exact ICC/fallback decision.</summary>
    private ImageBuffer LoadLccField(string path, ColorPipelineVersion pipelineVersion,
                                     TiffInputAssumption tiffInputAssumption,
                                     bool expectedRaw, CaptureWorkflowRun? capture = null)
        => DecodeLccField(path, pipelineVersion, tiffInputAssumption, expectedRaw, capture, ColorManagement);

    internal static ImageBuffer DecodeLccField(string path, ColorPipelineVersion pipelineVersion,
        TiffInputAssumption tiffInputAssumption, bool expectedRaw, CaptureWorkflowRun? capture,
        IColorManagementEngine engine)
    {
        var sources = new SourceSnapshot(new[] { path });
        bool lccIsRaw = RawDecode.IsRawExtension(path);
        // A registered TIFF can supply spatial illumination, but its RGB primaries cannot be
        // multiplied into native camera channels. Use an achromatic linear field in this case.
        bool brightnessOnly = expectedRaw && !lccIsRaw
            && capture?.Mode is CaptureWorkflowMode.CameraFlatField or CaptureWorkflowMode.CameraRgbLight
            && Path.GetExtension(path).ToLowerInvariant() is ".tif" or ".tiff";
        if (lccIsRaw != expectedRaw && !brightnessOnly)
            throw new InvalidOperationException(expectedRaw
                ? Loc.T("RAW 卷必须使用 RAW 平场参考图；TIFF 平场可能已经过色彩矩阵，不能安全地乘回相机原生通道。")
                : Loc.T("TIFF 卷必须使用 TIFF 平场参考图；RAW 平场仍在相机原生通道，不能安全地乘到已表征的扫描 RGB。"));
        var (previews, _, _) = ImageIo.LoadWorkingPreviews(
            path, pipelineVersion, engine, tiffInputAssumption, Lcc.MaxEdge);
        var decoded = previews[0].Pixels;
        if (brightnessOnly)
        {
            var gray = new ImageBuffer(decoded.Width, decoded.Height);
            for (int i = 0; i < gray.Data.Length; i += 3)
                gray.Data[i] = gray.Data[i + 1] = gray.Data[i + 2] =
                    (decoded.Data[i] + decoded.Data[i + 1] + decoded.Data[i + 2]) / 3;
            decoded = gray;
        }
        ImageBuffer field = Lcc.FromDecoded(decoded);
        sources.RequireCurrent();
        return CalibrationSources.Track(field, sources);
    }

    // 镜头校正（预反相线性域，不依赖镜头库）：手动畸变 + 手动暗角
    [ObservableProperty] private double _distortionK1;              // 畸变 k1（-0.5..0.5，负=修桶形）
    [ObservableProperty] private double _vignetteAmount;           // 暗角强度（-1..2，正=提亮四角）
    [ObservableProperty] private double _vignetteFalloff = 2.5;    // 暗角范围（1..6，大=只提最外圈）
    // Distortion is geometric; Stage1Source deliberately does not apply it to calibration values.
    partial void OnDistortionK1Changed(double value) => ScheduleRender();
    partial void OnVignetteAmountChanged(double value) => InvalidateOpticalCalibration();
    partial void OnVignetteFalloffChanged(double value) => InvalidateOpticalCalibration();

    /// <summary>
    /// LCC and vignette correction run before every film-base/highlight measurement. Changing
    /// either invalidates the endpoints already measured in the old optical domain; keep showing
    /// the reversible preview, but say that the roll must be analysed again. Loading/switching a
    /// project is excluded because its stored endpoints already belong to the stored correction.
    /// </summary>
    private void InvalidateOpticalCalibration()
    {
        if (_roll is not null && _paramsLoaded && !_configLoad && !_suppressRender && !_restoring)
        {
            NeedsRecalibration = true;
            if (_calibrationDiagnosticsRollWide)
            {
                _calibrationDiagnosticsRollWide = false;
                _rollBaseCalibration = null;
                _rollHighlightCalibration = null;
                _rollUsedFallbackHighlight = false;
                FilmBaseText = Loc.T("片基：光学校正或遮罩已更改 · 原自动置信度已失效，请重新运行自动标定");
                HighlightConfidenceText = Loc.T("高光：光学校正或遮罩已更改 · 原端点诊断已失效");
            }
        }
        ScheduleRender();
    }

    // 齿孔遮罩（反相后把遮罩像素填白）
    [ObservableProperty] private bool _sprocketEnabled;
    [ObservableProperty] private double _sprocketThreshold = 0.9;  // 绝对亮度切（0.5..1.0）
    [ObservableProperty] private bool _showSprocketMask;          // 预览上叠加红色遮罩（诊断）
    [ObservableProperty] private Bitmap? _sprocketMaskOverlay;
    [ObservableProperty] private Bitmap? _dustMaskOverlay;
    private bool _sprocketOverlayDirty = true;
    partial void OnSprocketEnabledChanged(bool oldValue, bool newValue)
    {
        if (!CanMutateCalibration()) { _sprocketEnabled = oldValue; OnPropertyChanged(nameof(SprocketEnabled)); return; }
        SprocketEdited();
        _sprocketOverlayDirty = true;
        InvalidateOpticalCalibration();
    }
    partial void OnSprocketThresholdChanged(double oldValue, double newValue)
    {
        if (!CanMutateCalibration()) { _sprocketThreshold = oldValue; OnPropertyChanged(nameof(SprocketThreshold)); return; }
        SprocketEdited();
        _sprocketOverlayDirty = true;
        // An inactive fill threshold is not a change to the calibration's sampling domain.
        if (SprocketEnabled) InvalidateOpticalCalibration();
        else ScheduleRender();
    }
    partial void OnShowSprocketMaskChanged(bool value)
    {
        NotifyZoomDetailStatusChanged();
        _sprocketOverlayDirty = true;
        UpdatePresentation(() =>
        {
            UpdateSprocketOverlay();
            // The scene can remain null on either side of the toggle; visibility itself is still
            // part of the canonical presentation generation.
            InvalidatePresentation();
        });
    }

    // Dust repair is a spatial source-domain layer. The live list is cloned into FrameParams so
    // undo/autosave never observes a collection being edited underneath it.
    [ObservableProperty] private bool _dustEnabled;
    [ObservableProperty] private bool _showDustMask;
    internal const double DustBrushSizeMin = 0.001d;
    internal const double DustBrushSizeMax = 0.03d;
    internal const double DefaultDustBrushSize = 0.006d;

    [ObservableProperty] private double _dustBrushSize = ClampDustBrushSize(Settings.Current.DustBrushSize);
    private List<DustSpot> _dustSpots = new();
    private DustMask? _automaticDustMask;

    internal static double ClampDustBrushSize(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, DustBrushSizeMin, DustBrushSizeMax) : DefaultDustBrushSize;

    partial void OnDustBrushSizeChanged(double value)
    {
        double clamped = ClampDustBrushSize(value);
        if (!double.IsFinite(value) || Math.Abs(value - clamped) > 1e-12)
        {
            DustBrushSize = clamped;
            return;
        }

        if (!double.IsFinite(Settings.Current.DustBrushSize) ||
            Math.Abs(Settings.Current.DustBrushSize - clamped) > 1e-9)
        {
            Settings.Current.DustBrushSize = clamped;
            Settings.Save();
        }
    }

    public int DustSpotCount => _dustSpots.Count;
    public bool HasAutomaticDust => _automaticDustMask is not null;

    partial void OnDustEnabledChanged(bool value) => DustChanged(render: true);
    partial void OnShowDustMaskChanged(bool value)
    {
        UpdateDustOverlay();
        InvalidatePresentation();
    }

    private void DustChanged(bool render)
    {
        OnPropertyChanged(nameof(DustSpotCount));
        OnPropertyChanged(nameof(HasAutomaticDust));
        UpdateDustOverlay();
        if (render) ScheduleRender(singleFrameEdit: true);
    }

    public void AddDustSpot(double displayedX, double displayedY)
    {
        if (PaintDustAt(displayedX, displayedY, erase: false)) CommitDustStroke(added: true);
    }

    public void EraseDustSpot(double displayedX, double displayedY)
    {
        if (PaintDustAt(displayedX, displayedY, erase: true)) CommitDustStroke(added: false);
    }

    /// <summary>Apply one sample of a continuous brush stroke without rendering or creating an
    /// undo checkpoint. The view interpolates samples; the complete gesture is committed once on
    /// pointer release so a long stroke remains one edit.</summary>
    public bool PaintDustAt(double displayedX, double displayedY, bool erase)
    {
        if (DisplayPointToDustSource(displayedX, displayedY) is not { } p) return false;
        if (erase)
        {
            var brush = new ManualDustController();
            brush.SetSize(DustSourceSize);
            int removed = _dustSpots.RemoveAll(s =>
                brush.DistanceToSpot(s, p) <= DustBrushSize + s.Radius * 0.5);
            return removed > 0;
        }

        // Adjacent interpolated discs overlap deliberately, but do not let high-frequency pointer
        // events create hundreds of effectively identical repairs at the same location.
        bool covered = _dustSpots.Any(s =>
            PhysicalSourceDistance(p, (s.X, s.Y)) < Math.Min(DustBrushSize, s.Radius) * 0.45);
        if (covered) return false;
        _dustSpots.Add(new DustSpot(p.X, p.Y, DustBrushSize, Automatic: false));
        return true;
    }

    public void CommitDustStroke(bool added)
    {
        if (added && !DustEnabled) DustEnabled = true;
        else DustChanged(render: true);
        CommitUndo();
    }

    /// <summary>Brush radius in local overlay pixels at a displayed point. Mapping two one-pixel
    /// probes back into the source handles crop, orientation, straightening and split scans, so the
    /// cursor ring describes the repair disc rather than merely echoing the slider value.</summary>
    public double DustBrushRadiusOnDisplay(
        double displayedX, double displayedY, double displayedWidth, double displayedHeight)
    {
        if (displayedWidth <= 0 || displayedHeight <= 0 ||
            DisplayPointToDustSource(displayedX, displayedY) is not { } center)
            return 0;

        double stepX = 1.0 / displayedWidth, stepY = 1.0 / displayedHeight;
        double probeX = displayedX <= 0.5 ? displayedX + stepX : displayedX - stepX;
        double probeY = displayedY <= 0.5 ? displayedY + stepY : displayedY - stepY;
        var horizontal = DisplayPointToDustSource(Math.Clamp(probeX, 0, 1), displayedY);
        var vertical = DisplayPointToDustSource(displayedX, Math.Clamp(probeY, 0, 1));
        if (horizontal is null || vertical is null) return 0;
        double sourceUnitsPerPixel = (PhysicalSourceDistance(center, horizontal.Value)
                                    + PhysicalSourceDistance(center, vertical.Value)) * 0.5;
        return sourceUnitsPerPixel > 1e-9
            ? Math.Clamp(DustBrushSize / sourceUnitsPerPixel, 1.5, 512.0)
            : 0;
    }

    private double PhysicalSourceDistance((double X, double Y) a, (double X, double Y) b)
    {
        if (_previewWorking is null) return double.MaxValue;
        var (width, height) = CurrentPreviewFullSize;
        double min = Math.Max(1, Math.Min(width, height));
        double dx = (a.X - b.X) * width / min;
        double dy = (a.Y - b.Y) * height / min;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    public void ClearAllDust()
    {
        if (_dustSpots.Count == 0 && !HasAutomaticDust) return;
        _dustSpots.Clear();
        _automaticDustMask = null;
        MarkEdit();
        DustChanged(render: true);
    }

    public void ClearAutomaticDust()
    {
        if (!HasAutomaticDust) return;
        _automaticDustMask = null;
        MarkEdit();
        DustChanged(render: true);
    }

    internal ImageBuffer? DustPositive => _previewRenderedFrame?.Pixels;
    internal IReadOnlyList<DustSpot> ManualSpots => _dustSpots;
    internal (double W, double H) DustSourceSize => CurrentPreviewFullSize;
    internal DustOverlayGeometry? DustGeometry => CurrentDustReviewGeometry() is { } key ? new(key) : null;
    private (double X, double Y)? DisplayPointToDustSource(double x, double y) => DustGeometry?.Source(x, y);

    internal void EraseManualDust(ManualDustController tool, IEnumerable<(double X, double Y)> points)
    {
        CommitUndo();
        bool removed = false;
        foreach (var point in points)
            removed |= _dustSpots.RemoveAll(s => tool.DistanceToSpot(s, point) <= DustBrushSize + s.Radius * .5) > 0;
        if (removed) CommitDustStroke(added: false);
    }

    internal void EditManualDust(ManualDustController tool, DustSpot? add, bool delete = false)
    {
        CommitUndo();
        if (add is { } spot) _dustSpots.Add(spot);
        else if (!delete || !tool.DeleteSelected(_dustSpots)) return;
        CommitDustStroke(added: add.HasValue);
    }

    /// <summary>
    /// Rebuild the red diagnostic overlay showing which pixels the sprocket threshold catches.
    ///
    /// The mask is measured on the NEGATIVE — sprocket holes and the light board are the brightest
    /// raw pixels, which is the whole basis of the threshold — but it is displayed stretched over
    /// the finished preview, and that preview has been through the geometry stage. So the mask has
    /// to make the same journey: orient, straighten, crop. Skipping it lines a whole-strip mask up
    /// against a single cropped frame, and every hole sits somewhere it does not belong. The
    /// mismatch is worst on a split scan, where the preview is one sixth of what the mask covers,
    /// but a plain rotation or crop misplaces it just as surely.
    /// </summary>
    private void UpdateSprocketOverlay()
    {
        if (IsPositiveFilm || !ShowSprocketMask || _previewLinear is null)
        {
            SprocketMaskOverlay = null;
            SprocketMaskScene = null;
            _sprocketOverlayDirty = false;
            return;
        }

        // Carry the mask as an image so the existing geometry operators can move it: they resample
        // pixels, and a bool[] has no resampler. 1 = masked.
        var flags = new ImageBuffer(_previewLinear.Width, _previewLinear.Height);
        bool[] raw = Sprocket.MakeMask(_previewLinear.Data, _previewLinear.PixelCount,
                                       (float)SprocketThreshold);
        for (int p = 0; p < raw.Length; p++)
        {
            if (!raw[p]) continue;
            int b = p * 3;
            flags.Data[b] = flags.Data[b + 1] = flags.Data[b + 2] = 1.0f;
        }

        if (_quarterTurns != 0 || _flipH || _flipV)
            flags = Geometry.ApplyOrientation(flags, _quarterTurns, _flipH, _flipV);
        if (Rotation != 0.0)
            flags = Geometry.ApplyRotation(flags, Rotation, fill: 0.0f);   // rotated-in corners are not mask
        // Exactly the crop the PICTURE gets, taken from the same place the picture takes it: on a
        // split frame that is the frame's box-relative rect, not the stored whole-scan one, and
        // while the crop tool is open it is no crop at all. Deriving it independently here is how
        // the mask and the picture drift apart.
        if (ForPreview(BuildParams()).CropRect is { } rect)
        {
            try { flags = Geometry.ApplyCrop(flags, rect); }
            catch (ArgumentException) { SprocketMaskOverlay = null; SprocketMaskScene = null; return; }
        }

        flags = AlignPreviewMask(flags);
        var shaped = new bool[flags.PixelCount];
        for (int p = 0; p < shaped.Length; p++) shaped[p] = flags.Data[p * 3] > 0.5f;
        SprocketMaskOverlay = BitmapConvert.ToMaskOverlay(shaped, flags.Width, flags.Height);
        SprocketMaskScene = BuildMaskPresentationScene(
            shaped,
            flags.Width,
            flags.Height,
            red: 230,
            green: 0,
            blue: 0,
            alpha: 140);
        _sprocketOverlayDirty = false;
    }

    // The masks describe normalized positions on the proxy. Match the published
    // grid exactly so rounding of the short edge cannot move the letterbox.
    private ImageBuffer AlignPreviewMask(ImageBuffer flags)
    {
        if (_previewRenderedFrame?.Pixels is not { } target ||
            (flags.Width == target.Width && flags.Height == target.Height)) return flags;
        var aligned = new ImageBuffer(target.Width, target.Height);
        for (int y = 0; y < target.Height; y++)
        {
            int sy = (int)((y + .5) * flags.Height / target.Height);
            for (int x = 0; x < target.Width; x++)
            {
                int sx = (int)((x + .5) * flags.Width / target.Width);
                aligned.Data[(y * target.Width + x) * 3] = flags.Data[(sy * flags.Width + sx) * 3];
            }
        }
        return aligned;
    }

    private void UpdateDustOverlay()
    {
        if (!ShowDustMask || _previewLinear is null || (_dustSpots.Count == 0 && !HasAutomaticDust))
        {
            DustMaskOverlay = null;
            DustMaskScene = null;
            return;
        }

        FrameParams p = ForPreview(BuildParams());
        bool[] raw = DustRemoval.MakeMask(_previewLinear.Width, _previewLinear.Height, p.DustSpots);
        var flags = new ImageBuffer(_previewLinear.Width, _previewLinear.Height);
        if (p.AutomaticDustMask is { } automatic)
        {
            var mask = DustMaskDisplay.Coverage(automatic, flags.Width, flags.Height);
            for (int i = 0; i < mask.Length; i++)
                flags.Data[i * 3] = flags.Data[i * 3 + 1] = flags.Data[i * 3 + 2] = mask[i];
            flags = LensCorrections.ApplyGeometry(flags, p);
        }
        for (int i = 0; i < raw.Length; i++)
        {
            if (!raw[i]) continue;
            int b = i * 3;
            flags.Data[b] = flags.Data[b + 1] = flags.Data[b + 2] = 1f;
        }
        if (p.QuarterTurns != 0 || p.FlipH || p.FlipV)
            flags = Geometry.ApplyOrientation(flags, p.QuarterTurns, p.FlipH, p.FlipV);
        if (p.Rotation != 0.0)
            flags = Geometry.ApplyRotation(flags, p.Rotation, fill: 0f);
        if (p.CropRect is { } crop)
        {
            try { flags = Geometry.ApplyCrop(flags, crop); }
            catch (ArgumentException) { DustMaskOverlay = null; DustMaskScene = null; return; }
        }

        flags = AlignPreviewMask(flags);
        var rgba = new byte[checked(flags.PixelCount * 4)];
        for (int i = 0; i < flags.PixelCount; i++)
            DustMaskDisplay.WritePixel(rgba, i, flags.Data[i * 3]);
        DustMaskOverlay = BitmapConvert.ToRgbaOverlay(rgba, flags.Width, flags.Height);
        DustMaskScene = PresentationSceneFactory.FromSrgbRgba8(rgba,
            new PixelSize(flags.Width, flags.Height), CanonicalPreviewReferenceWhiteScale);
    }

    // 输出意图不再是胶卷级模式：预览恒为完整渲染，"线性" 是单次导出的属性
    // （导出弹窗的「导出为场景线性 ACEScg」勾选框），见 ForExport。

    // ══ 反相：两端各三个绝对密度，就这六个数 ═══════════════════════════════════
    //
    // 渲染消费 scale[3]+offset[3]，这里就存六个数，一一对应。历史上这里曾有十余个参数描述
    // 同样的六个自由度（grade/pivot、wb_high、wb_offset、d_max、scan_ev），每一个多余的都
    // 表现为「两个滑块做同一件事」，且迟早被同时写入、把一个校正做两遍。
    //
    // 用户想调的三件事都是这六个数的不同读法，**不需要额外字段**：
    //
    //   两端拉近/拉远  → 反差    实测 ±23%
    //   通道间差       → 色偏    展开三个分量各自调整
    //
    // 没有「亮度」：两端同向移动虽然保住跨度，却会让各通道 offset 变得不一样多（实测 R/B
    // 偏 ±3.5%），不是零色偏的亮度。真正零色偏的亮度是线性域乘常数 = 曝光，在 Stage 2。
    //
    // 所以界面上没有「亮度」「反差」「色温」这些字段——它们是 D_min / D_max 两个标量与其
    // 展开分量的派生读数，任何为它们单独立字段的做法都是在重新制造上面那个局面。

    /// <summary>
    /// 密度参考透射率。**中性 1,1,1**，与 <see cref="FrameParams.TBase"/> 的约定一致：密度的参考点
    /// 是「完全透光」，片基由黑端（D_min）承载，两个端点是同量纲的绝对密度。
    ///
    /// 这里曾经硬编码成 0.82 / 0.51 / 0.29 —— 一个 C-41 橙色片基的典型值。任何在
    /// <see cref="LoadParams"/> 之前走到的测量（手动采样就是最典型的一条）都会拿这个幻影片基
    /// 当参考，于是三个通道各被减去约 0.09 / 0.29 / 0.54 的密度：黑端悄悄带上色偏，灰卡采样
    /// 甚至直接失败（有一条通道的密度被减成负数，"采样区不比黑端浓"）。正片尤其致命——
    /// 它根本没有色罩，任何非中性的参考都是错的。
    /// </summary>
    [ObservableProperty] private double _tBaseR = 1.0;
    [ObservableProperty] private double _tBaseG = 1.0;
    [ObservableProperty] private double _tBaseB = 1.0;
    partial void OnTBaseRChanged(double oldValue, double newValue)
    {
        if (!CanMutateCalibration()) { _tBaseR = oldValue; OnPropertyChanged(nameof(TBaseR)); return; }
        CalibrationEdited();
        InvalidateBaseEndpointDiagnostics(); ScheduleRender();
    }
    partial void OnTBaseGChanged(double oldValue, double newValue)
    {
        if (!CanMutateCalibration()) { _tBaseG = oldValue; OnPropertyChanged(nameof(TBaseG)); return; }
        CalibrationEdited();
        InvalidateBaseEndpointDiagnostics(); ScheduleRender();
    }
    partial void OnTBaseBChanged(double oldValue, double newValue)
    {
        if (!CanMutateCalibration()) { _tBaseB = oldValue; OnPropertyChanged(nameof(TBaseB)); return; }
        CalibrationEdited();
        InvalidateBaseEndpointDiagnostics(); ScheduleRender();
    }

    /// <summary>暗端：逐通道黑点密度（对 T=1 的绝对值）。橙色片基必然 R&lt;G&lt;B。</summary>
    [ObservableProperty] private double _dMinR;
    [ObservableProperty] private double _dMinG;
    [ObservableProperty] private double _dMinB;
    partial void OnDMinRChanged(double oldValue, double newValue)
    {
        if (!CanMutateCalibration()) { _dMinR = oldValue; OnPropertyChanged(nameof(DMinR)); return; }
        CalibrationEdited();
        MarkSlideCalibration(true); InvalidateBaseEndpointDiagnostics(); SyncScalarsFromEndpoints(); ScheduleRender();
    }
    partial void OnDMinGChanged(double oldValue, double newValue)
    {
        if (!CanMutateCalibration()) { _dMinG = oldValue; OnPropertyChanged(nameof(DMinG)); return; }
        CalibrationEdited();
        MarkSlideCalibration(true); InvalidateBaseEndpointDiagnostics(); SyncScalarsFromEndpoints(); ScheduleRender();
    }
    partial void OnDMinBChanged(double oldValue, double newValue)
    {
        if (!CanMutateCalibration()) { _dMinB = oldValue; OnPropertyChanged(nameof(DMinB)); return; }
        CalibrationEdited();
        MarkSlideCalibration(true); InvalidateBaseEndpointDiagnostics(); SyncScalarsFromEndpoints(); ScheduleRender();
    }

    /// <summary>亮端：逐通道白点密度（典型 1.8–2.4）。高光白平衡就是这三个数。</summary>
    [ObservableProperty] private double _dMaxR = 2.0;
    [ObservableProperty] private double _dMaxG = 2.0;
    [ObservableProperty] private double _dMaxB = 2.0;
    partial void OnDMaxRChanged(double oldValue, double newValue)
    {
        if (!CanMutateCalibration()) { _dMaxR = oldValue; OnPropertyChanged(nameof(DMaxR)); return; }
        CalibrationEdited();
        MarkSlideCalibration(false); InvalidateHighlightEndpointDiagnostics(); SyncScalarsFromEndpoints(); ScheduleRender();
    }
    partial void OnDMaxGChanged(double oldValue, double newValue)
    {
        if (!CanMutateCalibration()) { _dMaxG = oldValue; OnPropertyChanged(nameof(DMaxG)); return; }
        CalibrationEdited();
        MarkSlideCalibration(false); InvalidateHighlightEndpointDiagnostics(); SyncScalarsFromEndpoints(); ScheduleRender();
    }
    partial void OnDMaxBChanged(double oldValue, double newValue)
    {
        if (!CanMutateCalibration()) { _dMaxB = oldValue; OnPropertyChanged(nameof(DMaxB)); return; }
        CalibrationEdited();
        MarkSlideCalibration(false); InvalidateHighlightEndpointDiagnostics(); SyncScalarsFromEndpoints(); ScheduleRender();
    }

    /// <summary>暗端三个分量的数组视图。同一份数据，不是第二个字段。</summary>
    public double[] DMinPerChannel
    {
        get => new[] { DMinR, DMinG, DMinB };
        set { if (value is { Length: 3 }) { DMinR = value[0]; DMinG = value[1]; DMinB = value[2]; } }
    }

    /// <summary>亮端三个分量的数组视图。</summary>
    public double[] DMaxPerChannel
    {
        get => new[] { DMaxR, DMaxG, DMaxB };
        set { if (value is { Length: 3 }) { DMaxR = value[0]; DMaxG = value[1]; DMaxB = value[2]; } }
    }

    // ── 两个标量：D_min / D_max ────────────────────────────────────────────────
    //
    // 每个标量是那一端的**算术均值**，展开的三个分量是它的明细。父子关系：拖标量 = 三个
    // 分量同步平移（加性，严格保住通道间差 = 色偏不变）；改分量 = 只动色偏，标量不变。
    //
    // 加性而非乘性：加性平移的通道间差逐位保持，乘性缩放则会让差值按比例变化。而且暗端
    // 常态就在 0，几何均值在那里没有定义。

    private bool _syncingEndpointView;

    /// <summary>暗端位置（三个暗端密度的均值）。</summary>
    [ObservableProperty] private double _dMinLevel;
    /// <summary>亮端位置（三个亮端密度的均值）。与 D_min 的距离即反差。</summary>
    [ObservableProperty] private double _dMaxLevel = 2.0;

    partial void OnDMinLevelChanged(double oldValue, double newValue)
    {
        if (!CanMutateCalibration()) { _dMinLevel = oldValue; OnPropertyChanged(nameof(DMinLevel)); return; }
        if (!_syncingEndpointView) InvalidateBaseEndpointDiagnostics();
        PushLevel(shadow: true);
    }
    partial void OnDMaxLevelChanged(double oldValue, double newValue)
    {
        if (!CanMutateCalibration()) { _dMaxLevel = oldValue; OnPropertyChanged(nameof(DMaxLevel)); return; }
        if (!_syncingEndpointView) InvalidateHighlightEndpointDiagnostics();
        PushLevel(shadow: false);
    }

    /// <summary>Automatic confidence describes the exact endpoint it measured. Once a user moves
    /// that endpoint, retaining the old percentage or clipping verdict would attach evidence to
    /// numbers the detector never produced. Programmatic loads suppress this; sampling/automatic
    /// commands replace the temporary message with their own provenance after the assignment.</summary>
    private void InvalidateBaseEndpointDiagnostics()
    {
        if (_suppressRender || !_paramsLoaded) return;
        SetSmartCastFeedback(null);
        _calibrationDiagnosticsRollWide = false;
        _rollBaseCalibration = null;
        _rollHighlightCalibration = null;
        _rollUsedFallbackHighlight = false;
        FilmBaseText = Loc.T("片基/黑端：已手动调整 · 原自动片基置信度不再适用于当前端点");
        HighlightConfidenceText = Loc.T("高光：跨度已受手动黑端调整 · 原置信度与裁切风险诊断失效");
    }

    private void InvalidateHighlightEndpointDiagnostics()
    {
        if (_suppressRender || !_paramsLoaded) return;
        SetSmartCastFeedback(null);
        _calibrationDiagnosticsRollWide = false;
        _rollHighlightCalibration = null;
        _rollUsedFallbackHighlight = false;
        HighlightConfidenceText = Loc.T("高光：已手动调整端点 · 当前端点无自动置信度或裁切风险诊断");
    }

    /// <summary>某一端的标量 → 该端三个分量同步平移，保住通道间差。</summary>
    private void PushLevel(bool shadow)
    {
        if (_syncingEndpointView) return;
        MarkSlideCalibration(shadow);
        _syncingEndpointView = true;
        // 三个分量的 setter 各自会 ScheduleRender，而拖动中的渲染是同步的：不压住的话，
        // 拖一下 D_max 会先画"只有 R 动了"、再画"R G 动了"两帧中间态才画到位——预览
        // 红蓝乱闪，且每步渲染四遍。压住，三个分量写完再渲染一次。
        bool wasSuppressed = _suppressRender;
        _suppressRender = true;
        try
        {
            if (shadow)
            {
                double d = DMinLevel - Mean(DMinPerChannel);
                DMinR += d; DMinG += d; DMinB += d;
            }
            else
            {
                double[] dMin = DMinPerChannel;
                double[] dMax = DMaxPerChannel;
                double meanMin = Mean(dMin);
                double meanMax = Mean(dMax);
                double meanSpan = meanMax - meanMin;
                if (meanSpan > 1e-9 && DMaxLevel > meanMin)
                {
                    // Scale all three density spans by one common factor. Adding the same
                    // density to each D_max changes channels with different D_min values by
                    // different relative amounts, which becomes a highlight cast after the
                    // endpoint affine. A common span factor is a shared exposure move.
                    double factor = (DMaxLevel - meanMin) / meanSpan;
                    DMaxR = dMin[0] + (dMax[0] - dMin[0]) * factor;
                    DMaxG = dMin[1] + (dMax[1] - dMin[1]) * factor;
                    DMaxB = dMin[2] + (dMax[2] - dMin[2]) * factor;
                }
            }
        }
        finally
        {
            _syncingEndpointView = false;
            _suppressRender = wasSuppressed;
        }
        CalibrationEdited();
        ScheduleRender();
    }

    /// <summary>六个分量 → 三个标量读数。采样、自动标定、载入工程后都要刷新。</summary>
    private void SyncScalarsFromEndpoints()
    {
        if (_syncingEndpointView) return;
        _syncingEndpointView = true;
        try
        {
            DMinLevel = Mean(DMinPerChannel);
            DMaxLevel = Mean(DMaxPerChannel);
            OnPropertyChanged(nameof(EndpointTemp));
            OnPropertyChanged(nameof(EndpointTint));
        }
        finally { _syncingEndpointView = false; }
    }

    private static double Mean(double[] v) => (v[0] + v[1] + v[2]) / 3.0;

    /// <summary>两端的标量读数一起刷新。载入工程 / 重置 / 整卷标定后调用。</summary>
    private void SyncEndpointViews() => SyncScalarsFromEndpoints();

    /// <summary>
    /// Whether the endpoints need remeasurement. The reason is tracked separately: only a
    /// loaded project missing the current endpoint representation is a legacy calibration;
    /// an optical/mask edit must never be described as an old-model project.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecalibrationNoticeText))]
    private bool _needsRecalibration;
    private bool _legacyCalibration;

    public string RecalibrationNoticeText => IsPositiveFilm
        ? Loc.T("正片可分别采样光源与未曝光片基。")
        : _legacyCalibration
        ? Loc.T("这一卷的标定来自旧版模型，画面与保存时不同。请点下面的【自动（整卷）】重跑一次。")
        : Loc.T("光学校正、遮罩或片型已更改，请运行【自动（整卷）】更新标定。");

    // ══ Stage 2 — 帧编辑 (SceneBase, positive domain, geomean-1 WB) ═════════════
    // Older projects can carry a linear Stage 2 and arbitrary gains, including a common
    // brightness factor that the two chromaticity sliders cannot represent.
    private bool _displayReferredStage2 = true;
    private double[]? _loadedWbGains;
    [ObservableProperty] private double _temp;                     // 色温（±250，log 空间）
    [ObservableProperty] private double _tint;                     // 色调（±250，log 空间）
    [ObservableProperty] private double _exposureEv;               // 曝光（±3，output×2^EV）
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DarkroomFinishingCount), nameof(HasDarkroomFinishing))]
    private double _black;                    // 黑场（±1，0=透传）
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DarkroomFinishingCount), nameof(HasDarkroomFinishing))]
    private double _white;                    // 白场（±1，0=透传）
    [ObservableProperty] private double _contrast;                 // 反差（±1）
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DarkroomFinishingCount), nameof(HasDarkroomFinishing))]
    private double _highlights;               // 高光（±1）
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DarkroomFinishingCount), nameof(HasDarkroomFinishing))]
    private double _shadows;                  // 阴影（±1）
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DarkroomFinishingCount), nameof(HasDarkroomFinishing))]
    private double _saturation;               // 饱和度（±1）
    partial void OnTempChanged(double value) { _loadedWbGains = null; ScheduleRender(singleFrameEdit: true); }
    partial void OnTintChanged(double value) { _loadedWbGains = null; ScheduleRender(singleFrameEdit: true); }
    partial void OnExposureEvChanged(double value) => ScheduleRender(singleFrameEdit: true);
    partial void OnBlackChanged(double value) => ScheduleRender(singleFrameEdit: true);
    partial void OnWhiteChanged(double value) => ScheduleRender(singleFrameEdit: true);
    partial void OnContrastChanged(double value) => ScheduleRender(singleFrameEdit: true);
    partial void OnHighlightsChanged(double value) => ScheduleRender(singleFrameEdit: true);
    partial void OnShadowsChanged(double value) => ScheduleRender(singleFrameEdit: true);
    partial void OnSaturationChanged(double value) => ScheduleRender(singleFrameEdit: true);

    // ── 过曝/欠曝指示（纯视图诊断，不存工程） ──────────────────────────────────
    [ObservableProperty] private bool _showClipping;
    [ObservableProperty] private Bitmap? _clippingOverlay;

    /// <summary>
    /// The two ends of the overlay, as percentages of display luma. They belong to the PERSON, not
    /// to the roll — "clipped" is a judgement about where the file is going, and the same negative
    /// is judged differently for a screen JPEG and for a print — so they live in settings and
    /// persist across rolls rather than in the project.
    /// </summary>
    [ObservableProperty] private double _clipShadowPercent = Settings.Current.ClipShadowThreshold * 100d;

    /// <inheritdoc cref="ClipShadowPercent"/>
    [ObservableProperty] private double _clipHighlightPercent = Settings.Current.ClipHighlightThreshold * 100d;

    partial void OnClipShadowPercentChanged(double value) => ApplyClipThresholds();
    partial void OnClipHighlightPercentChanged(double value) => ApplyClipThresholds();

    /// <summary>Shadow end, in [0, 0.5]: past half the range it stops being a shadow warning.</summary>
    private float ClipShadowLevel => (float)Math.Clamp(ClipShadowPercent / 100d, 0d, 0.5d);

    /// <summary>Highlight end, always at least a percent above the shadow end — crossed thresholds
    /// would paint every pixel both colours and mean nothing.</summary>
    private float ClipHighlightLevel =>
        (float)Math.Clamp(ClipHighlightPercent / 100d, ClipShadowLevel + 0.01d, 1d);

    private void ApplyClipThresholds()
    {
        Settings.Current.ClipShadowThreshold = ClipShadowLevel;
        Settings.Current.ClipHighlightThreshold = ClipHighlightLevel;
        Settings.Save();
        // Same one-generation rebuild as the toggle itself: the overlay is a diagnostic of pixels
        // that are already on screen, so moving a threshold must not cost a render.
        if (ShowClipping) OnShowClippingChanged(true);
    }

    partial void OnShowClippingChanged(bool value)
    {
        NotifyZoomDetailStatusChanged();
        UpdatePresentation(() =>
        {
            if (value && _previewRenderedFrame is { } rendered)
            {
                // Clipping is a diagnostic of the pixels already on screen. Rebuilding it from
                // the retained typed frame makes the toggle one complete generation; asking the
                // render queue for identical pixels would briefly publish "enabled, no mask".
                ClippingMasks masks = DetectClipping(rendered.Pixels);
                ClippingOverlay = BuildClippingOverlay(rendered.Pixels, masks);
                ClippingScene = BuildClippingPresentationScene(rendered.Pixels, masks);
            }
            else
            {
                ClippingOverlay = null;
                ClippingScene = null;
            }
            // Visibility itself is presentation state even when there is no frame yet, or when
            // the generated scene happens to compare equal to the previous one.
            InvalidatePresentation();
        });
    }

    partial void OnClippingOverlayChanging(Bitmap? oldValue, Bitmap? newValue)
    {
        if (!ReferenceEquals(oldValue, newValue)) Retire(oldValue);
    }

    private readonly record struct ClippingMasks(bool[] Shadows, bool[] Highlights);

    private ClippingMasks DetectClipping(ImageBuffer image)
    {
        ClippingDetect.Detect(image.Data, image.PixelCount,
                              ClipShadowLevel, ClipHighlightLevel,
                              out bool[] shadows, out bool[] highlights);
        return new ClippingMasks(shadows, highlights);
    }

    private WriteableBitmap BuildClippingOverlay(ImageBuffer image, ClippingMasks masks)
    {
        return BitmapConvert.ToClippingOverlay(
            masks.Shadows, masks.Highlights, image.Width, image.Height);
    }

    // ══ Geometry (Core applies: orientation → straighten → crop) ════════════════
    [ObservableProperty] private double _rotation;                 // 拉直角度（CW）
    private int _quarterTurns;
    private bool _flipH, _flipV;
    private (double X, double Y, double W, double H)? _cropRect;

    /// <summary>The current frame's <see cref="FrameParams.SplitCell"/>, carried alongside
    /// <see cref="_cropRect"/> so <see cref="BuildParams"/> can put it back.
    ///
    /// No control edits this — it is fixed at import and only ever read. It has to be held live
    /// all the same, because BuildParams rebuilds the whole params object from these fields and
    /// anything not listed there is DROPPED: leaving it out would erase the current frame's cell
    /// on the next commit, and the crop broadcast would be back to collapsing the copies for
    /// whichever frame the user had been looking at.</summary>
    private (double X, double Y, double W, double H)? _splitCell;
    private bool _isSplitFrame;

    partial void OnRotationChanged(double value)
    {
        _sprocketOverlayDirty = true;
        ScheduleRender(markEdit: !_rotationEditing, singleFrameEdit: true);
    }

    // ── Orientation, and the crop that has to travel with it ────────────────────
    //
    // CropRect is normalised against the ORIENTED frame, so a quarter turn swaps that frame's
    // width and height underneath it. Leaving the numbers alone silently reshapes the crop: a
    // 4:3 selection came back as 0.59:1 after one turn instead of 3:4. The rect therefore gets
    // the same transform the pixels do.
    //
    // Only the incremental operation is applied, not the whole orientation. Mirrors also
    // conjugate the later straighten angle (see FlipDisplayedFrame). For a QUARTER TURN the
    // incremental orientation holds only when the mirrors compose to a
    // rotation, i.e. zero or two of them: a single mirror CONJUGATES the turn into its inverse,
    // because Geometry.ApplyOrientation runs the turns FIRST and the flips after.
    //
    //   displayed = F ∘ R^k,  so  k → k+1  moves the picture by  F ∘ R ∘ F⁻¹
    //     F = identity or 180°  →  R      (clockwise, as advertised)
    //     F = a single mirror   →  R⁻¹    (counter-clockwise — the button lies)
    //
    // That is a real user-visible bug, not a technicality: 顺时针 90° turned a horizontally
    // flipped scan the other way, and the crop rect — transformed the way the button CLAIMED —
    // then travelled opposite to the pixels and framed a different part of the picture.
    //
    // Fixed by keeping the SCREEN as the contract: the rect always gets the transform the button
    // names, and the stored quarter turn absorbs the mirror parity so the pixels agree.

    /// <summary>Normalised rect under a 90° CW frame turn: (u,v) → (1-v, u).</summary>
    public static (double X, double Y, double W, double H) RotateCropCw(
        (double X, double Y, double W, double H) c) => (1 - (c.Y + c.H), c.X, c.H, c.W);

    /// <summary>The inverse: (u,v) → (v, 1-u).</summary>
    public static (double X, double Y, double W, double H) RotateCropCcw(
        (double X, double Y, double W, double H) c) => (c.Y, 1 - (c.X + c.W), c.H, c.W);

    public static (double X, double Y, double W, double H) FlipCropH(
        (double X, double Y, double W, double H) c) => (1 - (c.X + c.W), c.Y, c.W, c.H);

    public static (double X, double Y, double W, double H) FlipCropV(
        (double X, double Y, double W, double H) c) => (c.X, 1 - (c.Y + c.H), c.W, c.H);

    /// <summary>Orientation changes said out loud, including where the crop ended up. They
    /// used to report nothing at all, which made a turn indistinguishable from a no-op — and
    /// hid the fact that the crop travels with the frame.</summary>
    private string OrientationStatus(string what)
        => _cropRect is { } c
            ? Loc.F($"{what}（裁切已同步：{c.X:F2},{c.Y:F2},{c.W:F2},{c.H:F2}）")
            : what;

    /// <summary>An odd number of mirrors is in the chain, so a stored quarter turn reads BACKWARDS
    /// on screen — see the note above.</summary>
    private bool Mirrored => _flipH ^ _flipV;

    public void RotateCw() => RotateCw(null);
    public void RotateCcw() => RotateCcw(null);

    public (double X, double Y, double W, double H)? RotateCw(
        (double X, double Y, double W, double H)? draft) => RotateDisplayedFrame(clockwise: true, draft);

    public (double X, double Y, double W, double H)? RotateCcw(
        (double X, double Y, double W, double H)? draft) => RotateDisplayedFrame(clockwise: false, draft);

    private (double X, double Y, double W, double H)? RotateDisplayedFrame(bool clockwise,
        (double X, double Y, double W, double H)? draft)
    {
        var storedDraft = draft is { } d ? FromDisplay(d) : ((double X, double Y, double W, double H)?)null;
        (double X, double Y, double W, double H) Turn((double X, double Y, double W, double H) r)
            => clockwise ? RotateCropCw(r) : RotateCropCcw(r);

        _sprocketOverlayDirty = true;
        _quarterTurns = (_quarterTurns + (clockwise ^ Mirrored ? 1 : 3)) & 3;
        if (_cropRect is { } c) _cropRect = Turn(c);
        SyncPreviewFrameRect();
        var rotatedDraft = storedDraft is { } r ? ToDisplay(Turn(r)) : null;
        StatusText = OrientationStatus(Loc.T(clockwise ? "顺时针 90°" : "逆时针 90°"));
        ScheduleRender(singleFrameEdit: true);
        return rotatedDraft;
    }

    public void FlipHorizontal() => FlipHorizontal(null);
    public void FlipVertical() => FlipVertical(null);

    public (double X, double Y, double W, double H)? FlipHorizontal(
        (double X, double Y, double W, double H)? draft) => FlipDisplayedFrame(horizontal: true, draft);

    public (double X, double Y, double W, double H)? FlipVertical(
        (double X, double Y, double W, double H)? draft) => FlipDisplayedFrame(horizontal: false, draft);

    private (double X, double Y, double W, double H)? FlipDisplayedFrame(bool horizontal,
        (double X, double Y, double W, double H)? draft)
    {
        // The draft has not been applied: carry it through whole-frame coordinates without
        // committing it, so Cancel still discards it and split previews retain their own box.
        var storedDraft = draft is { } d ? FromDisplay(d) : ((double X, double Y, double W, double H)?)null;
        (double X, double Y, double W, double H) Mirror((double X, double Y, double W, double H) r)
            => horizontal ? FlipCropH(r) : FlipCropV(r);
        _sprocketOverlayDirty = true;
        if (horizontal) _flipH = !_flipH; else _flipV = !_flipV;
        if (_cropRect is { } c) _cropRect = Mirror(c);
        SyncPreviewFrameRect();
        // Core stores mirrors BEFORE straightening. F R(angle) = R(-angle) F, so the
        // angle must change sign to mirror the already-rotated, cropped picture on screen.
        // Keep the angle binding notified, but render only after all geometry is ready.
        bool wasSuppressed = _suppressRender;
        _suppressRender = true;
        try { Rotation = -Rotation; }
        finally { _suppressRender = wasSuppressed; }
        var mirroredDraft = storedDraft is { } r ? ToDisplay(Mirror(r)) : null;
        StatusText = OrientationStatus(Loc.T(horizontal ? "水平翻转" : "竖直翻转"));
        ScheduleRender(singleFrameEdit: true);
        return mirroredDraft;
    }
    /// <summary>
    /// Pixel dimensions the crop rect is normalised against: the frame AFTER orientation (and
    /// straighten, which preserves size) but BEFORE crop — exactly what
    /// <see cref="Geometry.ApplyCrop"/> is handed.
    ///
    /// The view needs this to build an aspect-ratio crop. It must NOT measure the displayed
    /// bitmap: that one is already cropped, so a rect derived from it describes a region of the
    /// crop while <see cref="SetCrop"/> stores a region of the whole frame. Switching presets
    /// then compounds the mismatch — measured 0.39x to 2.86x off the requested ratio by the
    /// third switch.
    ///
    /// Uses the SOURCE dimensions rather than the preview's: the preview's integer box factor
    /// truncates, so its aspect can differ slightly from what the export will actually be.
    /// </summary>
    /// <remarks>
    /// The cache is consulted under the SAME key the current preview was decoded under, not the
    /// bare path — on a split frame the file holds the whole strip while the buffer on screen is
    /// this frame's margin box, and it is the box the view's rect is normalised against (see the
    /// coordinate-bridge note above <see cref="CurrentCrop"/>). Reading the bare path would hand an
    /// aspect-ratio preset the strip's ≈6:1 while the user is looking at a single 3:2 negative.
    /// </remarks>
    public (int W, int H)? CropFrameSize
    {
        get
        {
            int w, h;
            if (CurrentFrame is { } f && _previews.Get(PreviewKey(f.Path, SplitCropOf(f))) is { } e)
                (w, h) = (e.SourceWidth, e.SourceHeight);
            else if (_previewLinear is { } p) (w, h) = (p.Width, p.Height);
            else return null;
            return (((_quarterTurns % 4) + 4) % 4) % 2 == 1 ? (h, w) : (w, h);
        }
    }

    /// <summary>
    /// While true the preview renders the frame UNCROPPED, whatever crop is stored.
    ///
    /// The crop frame is positioned by dragging it over the picture, so the user has to be able
    /// to see what is currently being excluded — and the draft rectangle is normalised against
    /// the un-cropped frame, which is only the same space the overlay is drawn in if the preview
    /// is showing that frame. Rendering the crop while editing it would mean drawing the handles
    /// in one coordinate space and storing them in another, which is the same class of mistake
    /// that made the presets drift.
    ///
    /// A RENDER flag, and only that. <see cref="BuildParams"/> honours it because almost every
    /// caller is a render — but <see cref="CommitLiveParams"/>, the one caller that WRITES, undoes
    /// it first. Anything else that comes to persist a <see cref="BuildParams"/> result has to do
    /// the same, or it stores "the tool was open" as "there is no crop".
    /// </summary>
    private bool _cropEditing;

    /// <summary>
    /// Opening the tool reveals the decoded slack; closing it hides it again.
    ///
    /// No decode either way: the margin box is already in <see cref="_previewLinear"/>, so this is
    /// a pure render toggle — <see cref="ForPreview"/> stops applying the frame rect and the ~15%
    /// beyond each edge comes into view, which is exactly the material a too-tight split needs to
    /// be dragged back over. That is the whole reason the slack is decoded up front rather than
    /// fetched on entry: a re-decode here would stall the start of every crop.
    /// </summary>
    public bool CropEditing
    {
        get => _cropEditing;
        set
        {
            if (_cropEditing == value) return;
            _sprocketOverlayDirty = true;
            _cropEditing = value;
            OnPropertyChanged(nameof(CropFrameSize));   // the space the rect is normalised against
            ScheduleRender(markEdit: false); // Only committing a crop changes the roll.
        }
    }

    /// <summary>
    /// Re-decode when the current frame's REGION changes — a committed crop moves the margin box,
    /// so the buffer on hand no longer covers the right part of the strip. Returns whether a reload
    /// was started (the caller renders itself if not).
    ///
    /// Comparing against the key the current buffer was loaded under makes it a no-op in every
    /// other case, so it is safe to call on any crop change.
    /// </summary>
    private bool ResyncSplitPreview(bool markEdit = true)
    {
        if (CurrentFrame is not { } f || !IsFrameSplit(f)) return false;
        var pre = SplitCropOf(f);
        string want = PreviewKey(f.Path, pre);
        if (want == _previewKey)
        {
            _regionReloadToken++; // The edit may have returned to the box already on screen.
            return false;
        }
        // Record the edit before the decode so Undo can see it immediately and a reload
        // started by Undo/Redo cannot create a new history entry when it completes.
        if (markEdit && !_restoring && !_suppressRender && _previewLinear is not null) MarkEdit();
        _ = ReloadRegionAsync(f, pre, want, markEdit: false);
        return true;
    }

    /// <summary>The preview-cache key <see cref="_previewLinear"/> was loaded under, so a resync can
    /// tell whether the buffer on hand is already the right region.</summary>
    private string? _previewKey;
    private SourceStamp? _previewStamp;
    private int _regionReloadToken;

    private bool EnsureCurrentPreviewSource()
    {
        if (_previewStamp is null || _previewStamp.IsCurrent) return true;
        if (CurrentFrame is { } frame)
        {
            StatusText = Loc.F($"原片已改变，正在重新载入：{frame.FileName}");
            var pre = SplitCropOf(frame);
            _ = ReloadRegionAsync(frame, pre, PreviewKey(frame.Path, pre), markEdit: true);
        }
        return false;
    }

    /// <summary>
    /// Point <see cref="_previewLinear"/> at a different region of the same file.
    ///
    /// A frame switch or a newer crop can supersede the decode while it is in flight.
    /// </summary>
    private async Task ReloadRegionAsync(RollFrame frame,
        (double X, double Y, double W, double H)? pre, string key, bool markEdit)
    {
        int tok = _switchToken;
        int reload = ++_regionReloadToken;
        try
        {
            PreviewCache.Entry entry = await PreviewAsync(frame.Path, pre);
            if (tok != _switchToken || reload != _regionReloadToken) return;
            AdoptPreview(frame, entry, pre, key);
            if (_cropEditing) OnPropertyChanged(nameof(CurrentCrop));
            ProtectNearbyPreviews(frame);
            _renderCts?.Cancel();            // a drag's downsample belongs to the old buffer
            OnPropertyChanged(nameof(CropFrameSize));
            ScheduleRender(markEdit);
        }
        catch (Exception ex) { if (tok == _switchToken && reload == _regionReloadToken) ReportRenderFailure(ex); }
    }

    private void SyncPreviewFrameRect()
    {
        NotifyOpticalCrop();
        if (_previewMargin is not { } box || CurrentFrame is not { } frame)
        {
            _previewFrameRect = null;
            return;
        }
        _previewFrameRect = SplitRectOf(frame) is { } rect
            ? IntersectRelative(rect, box) ?? _previewFrameRect
            : null;
    }

    /// <summary>Install a decoded preview and record its file-space region.</summary>
    private void AdoptPreview(RollFrame frame, PreviewCache.Entry entry,
                              (double X, double Y, double W, double H)? margin, string key)
    {
        entry.Source?.RequireCurrent();
        _sprocketOverlayDirty = true;
        if (!ReferenceEquals(_previewWorking, entry.Working))
        {
            _dragSmall = _dragSource = null;
            _darkroomTools.Cancel();
        }
        _previewSourceSize = (entry.SourceWidth, entry.SourceHeight);
        _previewWorking = entry.Working;
        _previewStamp = entry.Source;
        _calibrationInfoFramePath = frame.Path;
        NotifyCalibrationInfo();
        _previewMargin = margin;
        _previewStripSize = margin is { } box ? RegionFullSize(key, box, entry.Preview) : null;
        _previewFrameRect = null;
        SyncPreviewFrameRect();
        _previewKey = key;
    }

    // Stored crops and display drafts are both oriented, but the decoded margin box is in
    // raw file coordinates. Clip in that space before reorienting and snap again after flips.
    private (double X, double Y, double W, double H)? ToDisplay(
        (double X, double Y, double W, double H)? rect)
    {
        if (_previewMargin is { } box && rect is { } r)
        {
            FrameParams p = BuildParams();
            rect = OrientRect(IntersectRelative(UnorientRect(r, p)!.Value, box), p);
        }
        return rect is { } c && CropRebase.TryNormalizeUnit(c, out var clean) ? clean : null;
    }

    // Invert ToDisplay, including its final orientation: the pipeline crops AFTER orientation.
    private (double X, double Y, double W, double H)? FromDisplay(
        (double X, double Y, double W, double H) rect)
    {
        if (!CropRebase.TryNormalizeUnit(rect, out var valid)) return null;
        if (_previewMargin is not { } box) return valid;
        FrameParams p = BuildParams();
        var stored = OrientRect(Absolute(UnorientRect(valid, p)!.Value, box), p)!.Value;
        return CropRebase.TryNormalizeUnit(stored, out var clean) ? clean : null;
    }

    /// <summary>The stored crop, so re-entering the crop tool ADJUSTS the existing frame instead
    /// of starting over. In the view's coordinates — on a split frame the stored rect describes the
    /// whole scan, but the tool is drawing over the margin box.</summary>
    public (double X, double Y, double W, double H)? CurrentCrop => ToDisplay(_cropRect);

    public bool HasSplitCell => CurrentFrame is { } frame && SplitCellOf(frame) is not null;
    public bool CanResetCropToSplitCell => HasImage && HasSplitCell && !IsBusy;

    public void ResetCropToSplitCell()
    {
        if (!CanResetCropToSplitCell || !_paramsLoaded || CurrentFrame is not { } frame
            || SplitCellOf(frame) is not { } cell) return;

        var oriented = OrientRect(cell, new FrameParams
        {
            QuarterTurns = _quarterTurns, FlipH = _flipH, FlipV = _flipV,
        });
        if (_cropRect != oriented || HasAutoCropReview)
        {
            CommitUndo();
            _sprocketOverlayDirty = true;
            _paperChoice = null;
            _cropRect = oriented;
            SyncPreviewFrameRect();
            ClearAutoCropReviewAfterManualEdit();
            OnPropertyChanged(nameof(CanSyncReferenceCrop));
            OnPropertyChanged(nameof(CanResetCropToSplitCell));
            MarkEdit();
            if (!ResyncSplitPreview(markEdit: false)) ScheduleRender(markEdit: false);
            CommitUndo();
        }
        StatusText = Loc.T("已恢复到原始分割画格");
    }

    public void SetCrop((double X, double Y, double W, double H) rect) => ApplyCrop(rect, finishEditing: false);

    public void CommitCrop((double X, double Y, double W, double H) rect) => ApplyCrop(rect, finishEditing: true);

    private void ApplyCrop((double X, double Y, double W, double H) rect, bool finishEditing)
    {
        if (FromDisplay(rect) is not { } stored)
        {
            if (finishEditing) CropEditing = false;
            return;
        }
        _sprocketOverlayDirty = true;
        _paperChoice = null;
        _cropRect = stored;
        SyncPreviewFrameRect();
        if (finishEditing && _cropEditing)
        {
            _cropEditing = false;
            OnPropertyChanged(nameof(CropFrameSize));
        }
        ClearAutoCropReviewAfterManualEdit();
        OnPropertyChanged(nameof(CanSyncReferenceCrop));
        OnPropertyChanged(nameof(CanResetCropToSplitCell));
        StatusText = Loc.F($"裁切 {stored.X:F2},{stored.Y:F2},{stored.W:F2},{stored.H:F2}");
        // Expanding beyond the cell can require a larger decode. Edits within the cell reuse it.
        if (!ResyncSplitPreview()) ScheduleRender();
    }
    public void ClearCrop()
    {
        _sprocketOverlayDirty = true;
        _paperChoice = null;
        _cropRect = null;
        SyncPreviewFrameRect();
        ClearAutoCropReviewAfterManualEdit();
        OnPropertyChanged(nameof(CanSyncReferenceCrop));
        OnPropertyChanged(nameof(CanResetCropToSplitCell));
        StatusText = Loc.T("已清除裁切");
        // Clearing a split frame's crop means it now owns the WHOLE scan — back to the strip.
        if (!ResyncSplitPreview()) ScheduleRender();
    }

    /// <summary>The 拉直 slider's range, and therefore the ceiling on a straighten measurement.</summary>
    public const double StraightenLimit = 15.0;

    /// <summary>
    /// Fold a drawn reference line's correction into 拉直.
    ///
    /// The angle is ADDED to the current rotation, not assigned: the preview the line was drawn on
    /// is ALREADY rotated by the current value, so the measurement is a residual, not an absolute.
    /// That is also what makes the tool repeatable — draw, look, draw again on what is left — and
    /// what lets it compose with the slider instead of fighting it.
    /// </summary>
    public void ApplyStraightenAngle(double deltaDeg)
    {
        double wanted = Rotation + deltaDeg;
        Rotation = Math.Clamp(wanted, -StraightenLimit, StraightenLimit);
        string measured = Loc.F($"拉线取直 {deltaDeg:+0.0;-0.0}° → 拉直 {Rotation:F1}°");
        StatusText = Math.Abs(wanted - Rotation) > 1e-9
            ? measured + Loc.F($"（已到 ±{StraightenLimit:F0}° 上限，如需更多请先用 90° 旋转）")
            : measured;
    }

    // ── Sampling state ──────────────────────────────────────────────────────────
    private Bitmap? _savedPositive;                   // positive stashed while showing negative
    private PresentationScene? _savedPositiveScene;

    /// <summary>
    /// True while the preview is showing the UN-INVERTED negative (film-base sampling).
    ///
    /// The sharp patch used to be rendered through the full pipeline unconditionally, so zooming
    /// past the patch threshold while picking the film base pasted the finished positive — masked
    /// and inverted — over the negative it was meant to be sampled from. The patch now renders in
    /// the same un-inverted form as the view around it (RegionRender's negative mode), so
    /// pixel-peeping a film-base sample shows real grain instead of the wrong picture.
    ///
    /// The two views differ ONLY in photometry. Framing — orientation, straighten, crop — is
    /// shared, so the toggle changes what the pixels mean and never where they are; the zoom and
    /// pan ride on one transform over the whole preview stack and stay put across it. See
    /// <see cref="GeometryForNegative"/> for the chain and what it costs.
    /// </summary>
    private bool _showingNegative;

    /// <summary>
    /// Per-source-file camera as-shot white balance, green-normalised — the DISPLAY gain that
    /// makes the negative view look like film on a light table instead of a green cast.
    ///
    /// Cached because the negative view is re-drawn on every turn of the frame while it is up,
    /// and because a null answer (TIFF scan, a camera with no as-shot record) must be remembered
    /// too — otherwise every redraw re-opens the file to learn nothing again. Hence the nullable
    /// VALUE in the dictionary rather than "absent means unknown".
    ///
    /// Keyed by PATH, like the preview cache, so a split scan's frames and any virtual copies
    /// share the one probe. Cleared with the roll.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, double[]?> _negativeWb = new(StringComparer.Ordinal);

    /// <summary>
    /// The display white balance for the frame on screen, probing the file at most once.
    ///
    /// Null — meaning "show the UniWB decode as-is" — for a TIFF (a scanner's output is already
    /// balanced; there is no camera and no as-shot record to undo) and for any RAW whose
    /// coefficients cannot be read. Deliberately NOT a fallback guess: inventing gains would put
    /// an invented colour under a tool whose whole job is judging colour by eye.
    /// </summary>
    private double[]? CurrentNegativeWb() => CurrentFrame is { } f ? NegativeWb(f.Path) : null;

    private double[]? NegativeWb(string path)
    {
        SourceStamp stamp = SourceStamp.Capture(path);
        string key = stamp.Key;
        if (_negativeWb.TryGetValue(key, out double[]? cached)) return cached;

        double[]? wb = RawDecode.IsRawExtension(path) ? RawDecode.CameraWhiteBalance(path) : null;
        stamp.RequireCurrent();
        _negativeWb[key] = wb;
        return wb;
    }

    public void RefreshViewingPreferences()
    {
        ClearSharpPatch();
        if (_showingNegative) RefreshNegativeView();
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, double[,]?> _negativeCameraTransforms = new(StringComparer.Ordinal);

    private double[,]? CurrentNegativeCameraTransform() => CurrentFrame is { } f ? NegativeTransform(f.Path) : null;

    private double[,]? NegativeTransform(string path) =>
        NegativeTransform(path, Settings.Current.CharacterizeRawNegativeView);

    private double[,]? NegativeTransform(string path, bool characterize)
    {
        if (!characterize || !RawDecode.IsRawExtension(path)) return null;
        SourceStamp stamp = SourceStamp.Capture(path);
        if (_negativeCameraTransforms.TryGetValue(stamp.Key, out var hit)) return hit;
        var matrix = CameraCharacterization.ToWorking(RawDecode.CameraToSrgbMatrix(path));
        stamp.RequireCurrent();
        _negativeCameraTransforms[stamp.Key] = matrix;
        return matrix;
    }

    /// <summary>
    /// True while the preview is showing the positive WITHOUT Stage-2 edits (before/after compare).
    ///
    /// Unlike the negative view this one has no patch: it strips Stage 2 out of the middle of a
    /// chain <see cref="RegionRender"/> applies as a whole, and the compare is a momentary hold
    /// rather than something to pixel-peep. The preview stands in, softer but truthful.
    /// </summary>
    private bool _showingBeforeEdits;
    /// <summary>
    /// Automatic base provenance and confidence. Empty until an automatic measurement exists.
    /// D_min remains the editable value; this line explains what evidence produced it.
    /// </summary>
    [ObservableProperty] private string _filmBaseText = "";

    /// <summary>Scene-derived highlight proxy confidence and clipping/quantisation diagnostics.</summary>
    [ObservableProperty] private string _highlightConfidenceText = "";

    /// <summary>True only when the displayed diagnostics describe the shared roll calibration.</summary>
    private bool _calibrationDiagnosticsRollWide;
    private FilmBaseEstimate? _rollBaseCalibration;
    private HighlightEndpointEstimate? _rollHighlightCalibration;
    private bool _rollUsedFallbackHighlight;

    /// <summary>片基是否已经采过样。语言切换时用来决定是否重译告警文案。</summary>
    private bool _filmBaseSampled;
    private bool _positiveCalibrated;
    private bool _positiveWhiteReferenceSet;
    private bool _positiveBlackReferenceSet;

    [RelayCommand]
    public void ResetSlideLightReference()
    {
        if (!IsPositiveFilm) return;
        bool wasSuppressed = _suppressRender;
        _suppressRender = true;
        try
        {
            DMinPerChannel = new[] { 0d, 0d, 0d };
            _positiveWhiteReferenceSet = false;
            _positiveCalibrated = _positiveBlackReferenceSet;
            _filmBaseSampled = false;
            FilmBaseText = "";
        }
        finally { _suppressRender = wasSuppressed; }
        ScheduleRender();
    }

    [RelayCommand]
    public void ResetSlideFilmBaseReference()
    {
        if (!IsPositiveFilm || !_positiveBlackReferenceSet) return;
        _positiveBlackReferenceSet = false;
        _positiveCalibrated = _positiveWhiteReferenceSet;
        StatusText = Loc.T("已清除片基参考");
        OnPropertyChanged(nameof(SlideFilmBaseStatus));
        ScheduleRender();
    }

    public string SlideFilmBaseStatus => _positiveBlackReferenceSet
        ? Loc.T("片基：已采样")
        : Loc.T("片基：未采样");
    private void MarkSlideCalibration(bool white)
    {
        if (!IsPositiveFilm || !_paramsLoaded || _suppressRender) return;
        _positiveCalibrated = true;
        if (white) _positiveWhiteReferenceSet = true;
        else { _positiveBlackReferenceSet = true; }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<double[]?>> SlideCameraWb = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<double[,]?>> SlideCameraMatrix = new();
    private static void SetSlideCameraWhiteBalance(FrameParams p, string? path)
    {
        if (!p.IsPositiveFilm || path is null || !File.Exists(path)) return;
        if (!RawDecode.IsRawExtension(path)) return;
        SourceStamp stamp = SourceStamp.Capture(path);
        p.PositiveCameraWhiteBalance = SlideCameraWb.GetOrAdd(stamp.Key,
            _ => new Lazy<double[]?>(() => RawDecode.CameraWhiteBalance(path))).Value;
        p.PositiveCameraToWorking = SlideCameraMatrix.GetOrAdd(stamp.Key,
            _ => new Lazy<double[,]?>(() => CameraCharacterization.ToWorking(RawDecode.CameraToSrgbMatrix(path)))).Value;
        stamp.RequireCurrent();
    }


    /// <summary>Whether the last single-frame auto calibration took the positive white end from
    /// the perforations rather than from the picture's bright end. Only used to say which route
    /// the completion status took.</summary>
    private bool _whiteEndFromPerforations;

    /// <summary>Whether the last single-frame auto calibration took the positive black end from
    /// the unexposed perforation band rather than from the picture's dark end.</summary>
    private bool _blackEndFromPerforations;

    // ── Tone curves (gamma-2.2 domain; set by the CurveEditor via SetCurves) ─────
    private List<(double X, double Y)> _curveM = new(), _curveR = new(), _curveG = new(), _curveB = new();
    private bool _curvePreserveHue = true;

    /// <summary>
    /// The live curves carry their own endpoints (see <see cref="FrameParams.CurveHasEndpoints"/>).
    ///
    /// True for anything the editor has touched — it materialises both ends on first click — and
    /// false for a curve loaded from a project written before endpoints were draggable, which has
    /// interior points only and must keep ramping into the corners.
    /// </summary>
    private bool _curveHasEndpoints;

    /// <summary>Push the four channel curves + hue-preserve flag from the editor and re-render.</summary>
    public void SetCurves(IReadOnlyList<(double X, double Y)> m, IReadOnlyList<(double X, double Y)> r,
                          IReadOnlyList<(double X, double Y)> g, IReadOnlyList<(double X, double Y)> b,
                          bool preserveHue, bool hasEndpoints = true)
    {
        _curveHasEndpoints = hasEndpoints;
        _curveM = new List<(double, double)>(m);
        _curveR = new List<(double, double)>(r);
        _curveG = new List<(double, double)>(g);
        _curveB = new List<(double, double)>(b);
        _curvePreserveHue = preserveHue;
        OnPropertyChanged(nameof(HasDiCurveEdits));
        ScheduleRender(singleFrameEdit: true);
    }

    /// <summary>
    /// The density reference the samplers and the render use.
    ///
    /// NEUTRAL FOR A POSITIVE, always. T_base is a legacy field: it used to BE the film base, and
    /// a project written by an older build restores whatever it stored (Project.Load reads it
    /// back, and the code has always said so). On a negative that stale value is at least a
    /// meaningful quantity — a mask colour — but on a positive there is no mask at all, so any
    /// non-neutral reference only subtracts a per-channel constant from every measurement:
    /// measured on a synthetic slide with a stored (0.82, 0.51, 0.29), the black end came back
    /// 1.613 / 1.407 / 1.161 for a patch whose true density is 1.699 in all three channels, and
    /// the grey card failed outright with one channel reading -0.015 D.
    /// </summary>
    private double[] TBaseArr() => IsPositiveFilm
        ? new[] { 1.0, 1.0, 1.0 }
        : new[] { TBaseR, TBaseG, TBaseB };

    /// <summary>The render snapshot, for tests that check what the pickers feed the pipeline.</summary>
    internal FrameParams RenderParamsForTest() => BuildParams();

    // Kept with the live controls so switching frames commits the outgoing frame's own grade.
    private double _printExposureEv;
    private double[] _printerLights = new double[3];

    public bool HasDiPreLutControls => IsCinemaDiWorkflow;
    public bool HasDiPrinterLights => HasDiPreLutControls && IsColourRoll;
    public bool HasNonNeutralDiPrintGrade =>
        Math.Abs(_printContrast) > 1e-6 ||
        Math.Abs(_printExposureEv) > 1e-6 || _printerLights.Any(v => Math.Abs(v) > 1e-6);

    private int _uiBatchDepth;
    internal bool IsUiBatchActive => _uiBatchDepth != 0;
    internal event Action? UiBatchCompleted;

    private readonly struct UiBatch(MainViewModel owner) : IDisposable
    {
        public void Dispose()
        {
            if (--owner._uiBatchDepth == 0) owner.UiBatchCompleted?.Invoke();
        }
    }

    private UiBatch BeginUiBatch()
    {
        _uiBatchDepth++;
        return new(this);
    }

    private void NotifyDiControls()
    {
        using var batch = BeginUiBatch();
        NotifyCalibrationState();
        NotifyDarkroomWorkflow();
        OnPropertyChanged(nameof(IsModernWorkflow));
        OnPropertyChanged(nameof(FinishingTabTitle));
        OnPropertyChanged(nameof(CanToggleLogView));
        OnPropertyChanged(nameof(RenderWorkflow));
        OnPropertyChanged(nameof(RenderWorkflowIndex));
        OnPropertyChanged(nameof(CanChooseRenderWorkflow));
        OnPropertyChanged(nameof(IsCinemaDiWorkflow));
        OnPropertyChanged(nameof(IsFilmPrint));
        OnPropertyChanged(nameof(ShowDigitalInfo));
        OnPropertyChanged(nameof(ShowAces2Controls));
        OnPropertyChanged(nameof(Aces2Reference));
        OnPropertyChanged(nameof(IsAces2ModernDisplay));
        OnPropertyChanged(nameof(IsAces2CinemaReference));
        OnPropertyChanged(nameof(ShowStockCards));
        OnPropertyChanged(nameof(CinemaBranch));
        OnPropertyChanged(nameof(ShowLegacyDigitalNotice));
        NotifyCreativeLook();
        OnPropertyChanged(nameof(ShowPrintLutPicker));
        OnPropertyChanged(nameof(PrintLutHint));
        OnPropertyChanged(nameof(RenderSettingsSummary));
        OnPropertyChanged(nameof(OutputTargetSummary));
        OnPropertyChanged(nameof(ColorPipelineDiagnostic));
        NotifyPrintLutContract();
        OnPropertyChanged(nameof(HasDiPreLutControls));
        OnPropertyChanged(nameof(HasDiPrinterLights));
        NotifyRollBroadcastHints();
    }

    private double _printContrast, _vibrance;
    public double Vibrance
    {
        get => _vibrance;
        set { if (double.IsFinite(value) && SetProperty(ref _vibrance, Math.Clamp(value, -1, 1))) ScheduleRender(singleFrameEdit: true); }
    }
    public double PrintContrast
    {
        get => _printContrast;
        set => SetPrintValue(ref _printContrast, value, 1, nameof(PrintContrast));
    }
    public void SetPrinterLightsAtomic(double r, double g, double b)
    {
        if (!HasDiPrinterLights || !double.IsFinite(r) || !double.IsFinite(g) || !double.IsFinite(b)) return;
        var next = (Math.Clamp(r, -24, 24), Math.Clamp(g, -24, 24), Math.Clamp(b, -24, 24));
        if (next == (PrinterLightR, PrinterLightG, PrinterLightB)) return;
        (_printerLights[0], _printerLights[1], _printerLights[2]) = next;
        OnPropertyChanged(nameof(PrinterLightR));
        OnPropertyChanged(nameof(PrinterLightG));
        OnPropertyChanged(nameof(PrinterLightB));
        OnPropertyChanged(nameof(HasNonNeutralDiPrintGrade));
        ScheduleRender(singleFrameEdit: true);
    }

    public void StepPrinterLight(int channel, double deltaPts)
    {
        if (channel is < 0 or > 2 || !HasDiPrinterLights || !double.IsFinite(deltaPts)) return;
        double next = Math.Clamp(_printerLights[channel] + deltaPts, -24, 24);
        if (_printerLights[channel] == next) return;
        CommitUndo();
        _printerLights[channel] = next;
        LoadDiPrintGrade(_printExposureEv, _printerLights, _printContrast);
        MarkEdit();
        CommitUndo();
        ScheduleRender(markEdit: false);
    }

    public double PrintExposureEv
    {
        get => _printExposureEv;
        set => SetPrintValue(ref _printExposureEv, value, 3, nameof(PrintExposureEv));
    }

    public double PrinterLightR
    {
        get => _printerLights[0];
        set => SetPrintValue(ref _printerLights[0], value, 24, nameof(PrinterLightR));
    }

    public double PrinterLightG
    {
        get => _printerLights[1];
        set => SetPrintValue(ref _printerLights[1], value, 24, nameof(PrinterLightG));
    }

    public double PrinterLightB
    {
        get => _printerLights[2];
        set => SetPrintValue(ref _printerLights[2], value, 24, nameof(PrinterLightB));
    }

    private void SetPrintValue(ref double field, double value, double limit, string property)
    {
        if (!double.IsFinite(value) || !SetProperty(ref field, Math.Clamp(value, -limit, limit), property)) return;
        OnPropertyChanged(nameof(HasNonNeutralDiPrintGrade));
        ScheduleRender(singleFrameEdit: true);
    }

    // Preserve stored precision and values outside the interactive slider range on load.
    private void LoadDiPrintGrade(double exposure, double[] lights, double contrast = 0)
    {
        _printContrast = contrast;
        OnPropertyChanged(nameof(PrintContrast));
        _printExposureEv = exposure;
        _printerLights = (double[])lights.Clone();
        OnPropertyChanged(nameof(PrintExposureEv));
        OnPropertyChanged(nameof(PrinterLightR));
        OnPropertyChanged(nameof(PrinterLightG));
        OnPropertyChanged(nameof(PrinterLightB));
        OnPropertyChanged(nameof(HasNonNeutralDiPrintGrade));
    }

    public void ResetDiPrintGrade()
    {
        if (!HasNonNeutralDiPrintGrade) return;
        CommitUndo();
        LoadDiPrintGrade(0, [0, 0, 0], 0);
        ScheduleRender(singleFrameEdit: true);
        CommitUndo();
    }

    private FinishAdjustments LiveFinish() => new()
    {
        BlackPoint = WbMath.BlackSliderToPoint(Black),
        WhitePoint = WbMath.WhiteSliderToPoint(White),
        Highlights = Highlights,
        Shadows = Shadows,
        Saturation = Saturation,
        ColorBalanceShadows = IsCinemaDiWorkflow ? [.. _diBalanceShadows] : [0, 0],
        ColorBalanceMidtones = IsCinemaDiWorkflow ? [.. _diBalanceMidtones] : [0, 0],
        ColorBalanceHighlights = IsCinemaDiWorkflow ? [.. _diBalanceHighlights] : [0, 0],
        CurvePointsM = [.. _curveM], CurvePointsR = [.. _curveR],
        CurvePointsG = [.. _curveG], CurvePointsB = [.. _curveB],
        CurvePreserveHue = _curvePreserveHue,
        CurveHasEndpoints = _curveHasEndpoints,
        // Geometry
    };

    /// <summary>Snapshot the current state into a FrameParams for a render/export.</summary>
    private FrameParams BuildParams() => new()
    {
        NegativeCameraToWorking = _showingNegative ? CurrentNegativeCameraTransform() : null,
        // Always BASIC. The intent stopped being a roll-level mode when the output space became
        // one: "linear" is a property of a particular EXPORT (hand this file to a colourist),
        // not of how the roll is being worked on. The preview is therefore always the full
        // render, which is what makes the output-space picker mean what it says.
        OutputIntent = OutputIntent.Basic,
        // Step-4 target: the space Stage 2 runs in and the file is written in.
        OutputSpace = OutputSpaces[_outputSpaceIndex].Name,
        // Whether step 4 keeps anything above diffuse white. Same reason as the output space for
        // living in this snapshot rather than being read off the frame: the picker's state is what
        // the preview, the thumbnails and an export all have to agree on.
        HdrPeakNits = HdrPeakNits,
        RenderWorkflow = _renderWorkflow,
        ModernSettings = IsCinemaDiWorkflow || IsDarkroomWorkflow ? _modernSettings.Clone() : new ModernModeSettings
        {
            WbGains = _loadedWbGains is { } gains ? [.. gains] : WbMath.TempTintToGains(Temp, Tint),
            ExposureEv = ExposureEv, Contrast = Contrast, Vibrance = Vibrance,
            ColorBalanceShadows = [.. _modernSettings.ColorBalanceShadows],
            ColorBalanceMidtones = [.. _modernSettings.ColorBalanceMidtones],
            ColorBalanceHighlights = [.. _modernSettings.ColorBalanceHighlights],
            Finish = LiveFinish(),
        },
        CinemaDiSettings = LiveCinemaSettings(),
        DarkroomSettings = LiveDarkroomSettings(),
        CalibrationOverride = _currentCalibrationOverride?.Clone(),
        ChromaChannelScale = [ChromaScaleR, ChromaScaleG, ChromaScaleB],
        UseC41Crosstalk = _useC41Crosstalk,
        // Stage 1 — lens corrections (pre-inversion, linear domain)
        DistortionK1 = DistortionK1,
        LensCorrectionDiagnostic = _lensCorrectionDiagnostic,
        EmbeddedLens = _embeddedLens,
        Lensfun = _lensfunCalibration,
        LensfunEnabled = LensfunEnabled,
        LensCorrectionOrigin = _lensCorrectionOrigin,
        LensCorrectionHasVignette = _lensCorrectionHasVignette,
        VignetteAmount = VignetteAmount,
        VignetteFalloff = VignetteFalloff,
        LccFlatField = LccEnabled && LccAvailable ? _lccFlatField : null,
        InputPrimaries = _filmSystemProfile?.InputPrimaries,
        InputWhitePoint = _filmSystemProfile?.InputWhitePoint,
        SystemDensityMatrix = _filmSystemProfile?.DensityChromaMatrix,
        DecoupleMatrix = _decoupleMatrix,
        DecoupleMode = DecoupleMode.Linear,
        DecoupleChromaMatrix = _decoupleChromaMatrix,
        SprocketEnabled = SprocketEnabled,
        SprocketThreshold = SprocketThreshold,
        DustEnabled = DustEnabled,
        DustSpots = new List<DustSpot>(_dustSpots),
        AutomaticDustMask = _automaticDustMask,
        Monochrome = Monochrome,
        IsPositiveFilm = IsPositiveFilm,
        PositiveCalibrated = _positiveCalibrated,
        PositiveWhiteReferenceSet = _positiveWhiteReferenceSet,
        PositiveBlackReferenceSet = _positiveBlackReferenceSet,
        // Stage 1 — 反相的全部自由度：片基 + 两端各三个绝对密度
        TBase = TBaseArr(),
        DMinPerChannel = DMinPerChannel,
        DMaxPerChannel = DMaxPerChannel,
        // Stage 2 — 色温/色调 → geomean-1 gains; 黑/白场 → levels
        DisplayReferredStage2 = _displayReferredStage2,
        Rotation = Rotation,
        QuarterTurns = _quarterTurns,
        FlipH = _flipH,
        FlipV = _flipV,
        // Suppressed while the crop frame is being positioned — see CropEditing. This is a RENDER
        // value; CommitLiveParams puts the real rect back before anything is STORED.
        AutoCropReviewReason = _autoCropReviewReason,
        AutoCropRecovery = _autoCropRecovery,
        CropRect = _cropEditing ? null : _cropRect,
        // Not suppressed with the crop above: the cell is where this frame's negative sits in the
        // strip, which does not stop being true while the crop tool is open.
        SplitCell = _splitCell,
        IsSplitFrame = _isSplitFrame,
    };

    // ── Sampling view: show the NEGATIVE while picking the film base ─────────────
    private void RunSynchronousRender(Action render)
    {
        try { render(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ReportRenderFailure(ex); }
    }

    public void ShowNegativeView() => RunSynchronousRender(() =>
    {
        _previewWarmup.Cancel();
        _renderCts?.Cancel();
        if (!EnsureCurrentPreviewSource()) return;
        if (_previewLinear is not { } negative) return;
        if (_showingNegative) { RefreshNegativeView(); return; }
        bool savePositive = ObservationMode == PreviewObservationMode.Normal;
        Observe(PreviewObservationMode.Negative);
        PreparedPreview preview = PrepareNegativePreview(negative);
        UpdatePresentation(() =>
        {
            // The patch on screen holds POSITIVE pixels, so it goes; the flag makes the NEXT one
            // render as a negative instead. Dropping it without the flag is not enough, because
            // zooming in here asks for another one immediately.
            ClearSharpPatch();
            if (savePositive)
            {
                _savedPositive = PreviewImage;
                _savedPositiveScene = PreviewScene;
                _savedPositiveRenderedFrame = _previewRenderedFrame;
            }
            PublishCompletePreview(preview, refreshSprocketMask: true);
        });
    });

    /// <summary>
    /// (Re)draw the negative into <see cref="PreviewImage"/>.
    ///
    /// Split out from <see cref="ShowNegativeView"/> because the view is not static: turning the
    /// frame while it is up has to move the negative with it, and that arrives through
    /// <see cref="ScheduleRender"/> rather than through arming the tool again. Only the drawing is
    /// shared — the flag, the saved positive and the patch are entry-time concerns.
    /// </summary>
    private void RefreshNegativeView() => RunSynchronousRender(() =>
    {
        if (_previewLinear is not { } neg) return;
        PreparedPreview preview = PrepareNegativePreview(neg);
        UpdatePresentation(() =>
        {
            ClearSharpPatch();
            PublishCompletePreview(preview, refreshSprocketMask: true);
        });
    });

    private PreparedPreview PrepareNegativePreview(ImageBuffer neg)
    {
        FrameParams parameters = ForPreview(BuildParams());
        if (IsDarkroomWorkflow) parameters.CropRect = null;
        // The buffer is scene-linear ACEScg (pre-inversion). Step 4 takes it to the roll's output
        // space, which is the space BitmapConvert is expecting — applying a bare sRGB gamma here
        // would encode the right curve onto the wrong primaries.
        var disp = new ImageBuffer(neg.Width, neg.Height, (float[])neg.Data.Clone());
        // FRAMED exactly like the positive that was just on screen. Everything PHOTOMETRIC in the
        // pipeline is deliberately skipped here (that is the point of the view), but geometry is
        // not photometry — it is which part of the scan the user is looking at, and they have
        // already answered that. Skipping it meant the picture jumped on every toggle: a rotated
        // scan flopped back onto its side, a straightened one went crooked again, and a cropped
        // one snapped out to the whole strip, all under a zoom and pan that stayed put.
        disp = GeometryForNegative(disp, parameters);
        // The camera's own white balance, applied for VIEWING ONLY. The buffer underneath stays
        // UniWB — every Stage-1 sampler reads _previewLinear, not this copy — but a UniWB negative
        // shown raw reads GREEN, because a Bayer sensor's green channel has about twice the
        // response of red and blue. That is exactly the wrong thing under a tool that asks the
        // user to point at "the brightest ORANGE film base": the base does not look orange, and
        // the highlight sampler's "darkest part of the negative" is judged through a cast too.
        // Null for a scanner TIFF or a camera with no as-shot record, in which case this is a
        // no-op and the view is what it always was.
        NegativeView.Prepare(disp.Data, CurrentNegativeWb(),
            parameters.IsPositiveFilm ? parameters.PositiveCameraToWorking : parameters.NegativeCameraToWorking);
        // A VIEWER transform — primaries + encoding curve only. NOT step 4: that carries the
        // Cineon encode and its display rendering, which describe a calibrated positive, while
        // this buffer is raw scene-linear film that nothing has inverted or calibrated. Running it
        // through step 4 encoded the frame wherever its exposure happened to sit and blew the
        // picture out; see NegativeView.ToDisplay. The negative now reads the way it does in any
        // image viewer, which is what it is being compared against.
        //
        // Never the roll's print-film emulation either: a print stock renders positives.
        NegativeView.ToDisplay(disp.Data, parameters.ResolvedOutputSpace);
        RenderedFrame rendered = RegionRender.DescribeNegativeViewerPixels(
            disp,
            parameters,
            _colorPipelineVersion);
        return PreparePreview(rendered, ShowClipping);
    }

    /// <summary>
    /// The WHOLE geometry chain — orientation → straighten → crop — applied to a negative-view
    /// buffer, in the order and with the operators <see cref="Pipeline.ProcessFrame"/> uses.
    ///
    /// The point is that the negative and the positive are the same rectangle of the same frame:
    /// toggling between them changes what the pixels MEAN, never where they are. The view keeps
    /// the zoom and pan across the toggle (they live on one transform over the whole preview
    /// stack), so any framing difference reads as the picture jumping under a stationary viewport.
    ///
    /// The crop comes from <see cref="ForPreview"/>-shaped params rather than <c>_cropRect</c>
    /// directly, for the reason that method exists: on a split scan <c>_previewLinear</c> is
    /// already the margin box, so the stored rect is measured against the wrong buffer. While the
    /// crop tool is open the rect is suppressed there, which is what puts the slack back on screen
    /// — and that suppression has to reach this view too, or arming a sampler mid-crop would show
    /// a tighter negative than the positive behind it.
    ///
    /// COST OF DOING THIS: on a cropped frame the film base is gone from the picture, because
    /// cropping is the step that removes it. Sampling it means taking the crop off first. That is
    /// the deliberate trade for the two views agreeing — a negative framed differently from the
    /// positive is wrong every time it is on screen, while the film base is sampled once per roll
    /// and normally before any crop exists.
    /// </summary>
    private ImageBuffer GeometryForNegative(ImageBuffer img, FrameParams? parameters = null)
    {
        FrameParams p = parameters ?? ForPreview(BuildParams());
        if (p.QuarterTurns % 4 != 0 || p.FlipH || p.FlipV)
            img = Geometry.ApplyOrientation(img, p.QuarterTurns, p.FlipH, p.FlipV);
        if (p.Rotation != 0.0)
            img = Geometry.ApplyRotation(img, p.Rotation);
        if (p.CropRect is { } c)
            img = Geometry.ApplyCrop(img, c);
        return img;
    }

    /// <summary>
    /// A rect drawn on the negative view, mapped back into the raw preview buffer's own axes —
    /// which is where every Stage-1 sampler reads.
    ///
    /// <see cref="ShowNegativeView"/> puts the frame on screen through the WHOLE geometry chain
    /// (see <see cref="GeometryForNegative"/>); the samplers do not follow it, because
    /// <see cref="Stage1Source"/> works on <see cref="_previewLinear"/> as decoded. So the
    /// selection has to come back the other way — undo the crop, then the straighten, then the
    /// orientation, the reverse of the forward order — or picking the orange base in the corner of
    /// an upright scan would average a rectangle from the opposite corner of the strip.
    ///
    /// The straighten step maps a rect to a rotated QUAD, and what comes back is that quad's
    /// axis-aligned bounding box. Exact would need the samplers to take a polygon; the error is a
    /// thin wedge at the corners, which on the small uniform patches these tools ask for (bare
    /// film base, the darkest highlight) moves a mean by nothing measurable. Straighten angles are
    /// clamped to ±<see cref="StraightenLimit"/>° anyway, so the wedge stays small.
    ///
    /// CALLED FROM THE VIEW, at pointer-release, and deliberately NOT from inside each sampler:
    /// the release handler runs <c>ExitMode</c> — which restores the positive view and clears
    /// <see cref="_showingNegative"/> — BEFORE dispatching to the sampler, so a flag check made
    /// inside the sampler always sees false and skips the turn. The question "was this drawn on
    /// the negative?" can only be asked while that view is still up.
    ///
    /// A no-op in the positive view: those rects are already corrected on that path.
    /// </summary>
    public (double X, double Y, double W, double H) UnorientNegativeSampleRect(
        (double X, double Y, double W, double H) rect)
    {
        if (!_showingNegative) return rect;
        FrameParams p = ForPreview(BuildParams());
        if (IsDarkroomWorkflow) p.CropRect = null;

        // ── undo the crop: the rect is normalised against the CROPPED picture ────
        if (p.CropRect is { } c)
            rect = (c.X + rect.X * c.W, c.Y + rect.Y * c.H, rect.W * c.W, rect.H * c.H);

        // ── undo the straighten, about the ORIENTED frame's centre ──────────────
        if (p.Rotation != 0.0 && CropFrameSize is { } size)
            rect = UnrotateRect(rect, p.Rotation, size.W, size.H);

        // ── undo the orientation ────────────────────────────────────────────────
        if (p.FlipV) rect = FlipCropV(rect);
        if (p.FlipH) rect = FlipCropH(rect);
        for (int i = 0; i < (((p.QuarterTurns % 4) + 4) % 4); i++) rect = RotateCropCcw(rect);
        return rect;
    }

    /// <summary>
    /// A normalised rect on the STRAIGHTENED frame, back onto the frame before straightening —
    /// the bounding box of the rotated quad, clamped to [0,1].
    ///
    /// Uses <see cref="Geometry.ApplyRotation"/>'s own output→input map, sign flip and all (it
    /// rotates in the (row, col) plane, not (x, y) — see the trap noted there), so this and the
    /// pixels agree. Aspect enters through <paramref name="w"/>/<paramref name="h"/>: normalised
    /// coordinates are anisotropic, and rotating in them without de-normalising first skews the
    /// rect on any frame that is not square.
    /// </summary>
    private static (double X, double Y, double W, double H) UnrotateRect(
        (double X, double Y, double W, double H) r, double degrees, int w, int h)
    {
        double cx = (w - 1) / 2.0, cy = (h - 1) / 2.0;
        double th = degrees * Math.PI / 180.0;
        double cos = Math.Cos(th), sin = Math.Sin(th);

        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var (u, v) in new[] { (r.X, r.Y), (r.X + r.W, r.Y),
                                       (r.X, r.Y + r.H), (r.X + r.W, r.Y + r.H) })
        {
            double dx = u * w - cx, dy = v * h - cy;
            double xi = cx + dx * cos + dy * sin;
            double yi = cy - dx * sin + dy * cos;
            if (xi < minX) minX = xi; if (xi > maxX) maxX = xi;
            if (yi < minY) minY = yi; if (yi > maxY) maxY = yi;
        }

        double x0 = Math.Clamp(minX / w, 0.0, 1.0), y0 = Math.Clamp(minY / h, 0.0, 1.0);
        double x1 = Math.Clamp(maxX / w, 0.0, 1.0), y1 = Math.Clamp(maxY / h, 0.0, 1.0);
        return (x0, y0, Math.Max(x1 - x0, 1e-6), Math.Max(y1 - y0, 1e-6));
    }

    public void ShowPositiveView()
    {
        if (!_showingNegative) return;
        PreparedPreview? saved = null;
        if (_savedPositive is { } fallback &&
            _savedPositiveScene is { } scene &&
            _savedPositiveRenderedFrame is { } rendered)
        {
            // Histogram and clipping belong to the pixels being restored, never to the
            // negative viewer that happens to be on screen at this instant.
            saved = PreparePreview(rendered, ShowClipping, scene, fallback);
        }

        UpdatePresentation(() =>
        {
            Observe(PreviewObservationMode.Normal);
            // The patch up now belongs to the negative view being left.
            ClearSharpPatch();
            if (saved is not null)
                PublishCompletePreview(saved, refreshSprocketMask: true);
            _savedPositive = null;
            _savedPositiveScene = null;
            _savedPositiveRenderedFrame = null;
        });
        ScheduleRender(markEdit: false);
    }

    // ── Before/after compare: show the positive WITHOUT Stage-2 (scene) edits ─────
    public void ShowBeforeEdits() => RunSynchronousRender(() =>
    {
        _previewWarmup.Cancel();
        _renderCts?.Cancel();
        if (!EnsureCurrentPreviewSource()) return;
        if (_previewWorking is null) return;
        Observe(PreviewObservationMode.BeforeEdits);
        FrameParams p = BuildParams();
        RollFrame.ResetScene(p);   // strip every Stage-2 adjustment
        RenderedFrame rendered = Pipeline.Render(
            _previewWorking,
            ForPreview(p),
            _colorPipelineVersion,
            ColorManagement);
        PreparedPreview preview = PreparePreview(rendered, ShowClipping);
        UpdatePresentation(() =>
        {
            ClearSharpPatch();   // patch was rendered WITH the Stage-2 edits this view strips
            PublishCompletePreview(preview, refreshSprocketMask: true);
        });
    });

    public void ShowAfterEdits()
    {
        if (!_showingBeforeEdits) return;
        Observe(PreviewObservationMode.Normal);
        ScheduleRender(markEdit: false);
    }

    // ══ Stage-1 sampling (reads the linear negative) ═══════════════════════════
    //
    // RESOLUTION: every sampler reads the PREVIEW, never a full-res decode — the same choice the
    // Python GUI makes (_sampling_source → _oriented_raw → the _raw_cache preview). These are all
    // rect means over a blurred patch, and box-downsampling is itself a local mean, so the numbers
    // barely move; holding a ~288 MB full-res buffer resident just to average a rectangle is what
    // used to force a multi-second re-decode on every frame selection.
    /// <summary>
    /// The negative in the pipeline's Stage-1 sampling domain — i.e. exactly the buffer that
    /// <see cref="Pipeline.ProcessFrame"/> hands to the density inversion. On Path A that is the
    /// DECOUPLED image, and the decoupled image is the START of every measurement: the pipeline
    /// runs LCC → vignette → decouple BEFORE dividing by t_base and applying wb_offset / wb_high /
    /// d_max, so a sample taken any earlier sits in a colour basis the renderer never produces and
    /// the positive drifts (magenta / WB cast).
    ///
    /// EVERY value sampler — t_base, wb_offset, wb_high, d_max, scan_ev, the film-base bright
    /// reference, Deep-WB's highlight density — must read this. Only the MASK/THRESHOLD family
    /// (sprocket luma cuts, dark valley) stays on the raw negative, where those thresholds are
    /// calibrated and where <see cref="Pipeline.ProcessFrame"/> also builds its runtime mask;
    /// that split is the <c>images</c> / <c>valueImages</c> contract in <see cref="FilmBase"/>.
    ///
    /// Distortion is deliberately NOT applied: it is geometric, and sampling rects arrive in the
    /// coordinates of the displayed (already-distortion-corrected) preview.
    /// </summary>
    private ImageBuffer? Stage1Source(ImageBuffer? neg)
    {
        if (neg is null) return null;
        if (ReferenceEquals(neg, _previewLinear)) _previewStamp?.RequireCurrent();
        return Stage1Source(neg, BuildParams());
    }

    internal static ImageBuffer Stage1Source(ImageBuffer neg, FrameParams p)
    {
        CalibrationSources.RequireCurrent(p);
        ImageBuffer? lcc = p.LccFlatField;
        bool lensfunVignette = p.LensfunEnabled && p.Lensfun is { IsUsable: true, Vignetting: not null } && lcc is null;
        // Path-A decoupling is C-41 correction: it undoes the orange mask's cross-channel
        // contamination of three dye layers. A positive has no such mask, and Pipeline.ProcessFrame
        // therefore SKIPS the matrix on a slide roll. This method's contract is "the buffer the
        // density inversion is handed", so it has to skip it too — otherwise every automatic and
        // sampled endpoint on a slide roll is measured in a domain the render never uses. The
        // numbers still come back plausible, which is what made it silent: the white end lands a
        // few codes and a visible cast away from Cineon 1032 instead of on it, and the per-channel
        // differences that are supposed to be the highlight balance are the matrix's instead.
        // On a negative the two paths agree (both apply it), which is why this only showed up
        // after switching a roll to positive.
        bool decouple = HighlightEndpointPolicy.DomainOf(p.DecoupleMatrix, p.IsPositiveFilm) == CaptureValueDomain.DecoupledPathA;
        var inputMatrix = p.IsPositiveFilm ? null : InputTransform.ToWorking(p.InputPrimaries, p.InputWhitePoint);
        if (inputMatrix is null && lcc is null && p.EmbeddedLens is not { HasVignette: true } && !lensfunVignette && p.VignetteAmount == 0.0 && !decouple && !p.Monochrome) return neg;

        var src = new ImageBuffer(neg.Width, neg.Height, (float[])neg.Data.Clone())
            .InheritSourceFrom(neg);
        if (lcc is not null)
            Lcc.Apply(src.Data, src.Width, src.Height, lcc);
        else if (p.EmbeddedLens is { HasVignette: true } embedded)
            EmbeddedLensCorrections.ApplyVignetting(src, embedded);
        else if (lensfunVignette)
            LensfunCorrections.ApplyVignetting(src, p.Lensfun!);
        if (p.VignetteAmount != 0.0)
            LensCorrections.ApplyVignette(src.Data, src.Width, src.Height, p.VignetteAmount, p.VignetteFalloff);
        if (inputMatrix != null) InputTransform.Apply(src.Data, inputMatrix);
        if (decouple)
            Decouple.Apply(src.Data, p.DecoupleMatrix!, p.DecoupleMode);
        // The fold belongs here for the same reason decouple does: this method's contract is "the
        // buffer the density inversion is handed", and on a black-and-white roll that buffer is
        // folded. Measuring the unfolded channels and then rendering the folded one would put every
        // endpoint out by the difference between green and the luminance mix — around 0.08 D on a
        // copy light that is not neutral, which lands squarely in the shadows.
        // Fully qualified: the view model's own Monochrome property shadows the Core type's name.
        if (p.Monochrome) OpenRevelare.Core.Monochrome.FoldInPlace(src.Data);
        return src;
    }

    /// <summary>
    /// Run a rect sampler, turning a rejected selection into a status message.
    ///
    /// The FilmBase samplers throw ArgumentException on a region they cannot use (density ≤ 0,
    /// non-positive T_base). These run straight off a pointer-released handler, so an escaping
    /// exception unwinds through Avalonia's event dispatch and terminates the process — picking a
    /// slightly wrong rectangle must cost a message, not the whole session and every unsaved edit.
    /// </summary>
    private void TrySample(string what, Action sample)
    {
        try { sample(); }
        catch (Exception ex) { StatusText = Loc.F($"{what}失败：{ex.Message}"); }
    }

    /// <summary>
    /// 片基采样：量出裸片基的**绝对密度**，写进黑端。
    ///
    /// 密度对 T=1 而言（TBase 恒为 1,1,1），所以量到的就是 −log10(片基透射率)。C-41 的橙色
    /// 片基必然 R&lt;G&lt;B，典型 ~0.09/0.29/0.54——这三个数是可验证的物理量。
    ///
    /// 曾经这里写的是 t_base（除数），黑端则恒为 0,0,0。那样片基信息藏在一个没有滑块的字段
    /// 里，界面上看不到黑端的任何客观数值，用户无从判断自动标定对不对。两种写法渲染逐位相同
    /// （把片基从除数移到减数是同一个仿射变换），所以改成显示绝对值没有代价。
    /// </summary>
    public void SampleFilmBase((double X, double Y, double W, double H) rect) => TrySample(FilmBaseBtnText, () =>
    {
        if (!CanMutateCalibration()) return;
        if (Stage1Source(_previewLinear) is not { } src) return;
        double[] tb = FilmBase.SampleTBase(src, rect);
        if (IsPositiveFilm) { _positiveCalibrated = true; _positiveWhiteReferenceSet = true; }
        _calibrationDiagnosticsRollWide = false;
        _filmBaseSampled = true;
        // 亮端不动：它已经是对 T=1 的绝对密度，与这次采样无关。只有黑端被重新定义。
        DMinPerChannel = TBaseToDensity(tb);
        if (IsPositiveFilm)
        {
            FilmBaseText = Loc.T("光源：已手动采样");
            StatusText = FilmBaseText;
            ScheduleRender();
            return;
        }
        // Sanity gate: the film base is the most transmissive part of a negative, so a t_base far
        // below the frame's p99.9 almost certainly missed it.
        //
        // The reference MUST come from the same buffer the t_base did — i.e. the Stage-1
        // (decoupled) domain. Comparing a decoupled t_base against a raw p99.9 is a domain
        // mismatch that fires this warning on perfectly good Path A picks. Reusing `src` is also
        // what keeps it cheap: deriving it separately cloned the whole preview a second time and
        // re-ran LCC → vignette → decouple over it — ~20 MB and a full photometric pass for one
        // 0.4× comparison. Measuring on the preview rather than full-res is fine; the gate is a
        // loose heuristic and box-downsampling barely moves a 99.9th percentile.
        // Compared on TOTAL transmission against a LOW threshold — both halves matter.
        //
        // Per channel was wrong because the base is orange: a real C-41 base at UniWB reads about
        // (0.21, 0.18, 0.06), blue at 30% of red, while the frame's p99.9 comes from bare light
        // panel and sprocket holes that carry no mask at all and are green-dominant on top of it.
        // Testing channel-by-channel asks the mask's most-absorbed channel to rival an unfiltered
        // one, which no correctly sampled base can do.
        //
        // 0.4 was wrong because the mask is DENSE (~0.5–0.8 D). Such a base transmits well under
        // half of bare-panel light by construction, so demanding 40% demanded that the mask barely
        // absorb. What actually separates "found the base" from "missed it" is that picture
        // content is denser still: measured ratios run 0.19–0.61 for real bases against 0.05–0.11
        // for a rect that landed on the picture or a shadow. 0.08 sits below the former and under
        // the latter with room to spare.
        double[] br = ImageIo.BrightReference(src);
        double tbSum = tb[0] + tb[1] + tb[2];
        double brSum = br[0] + br[1] + br[2];
        if (tbSum < brSum * 0.08)
        {
            FilmBaseText = IsPositiveFilm
                ? Loc.T("⚠ 采样区偏暗，可能不是高光/透光片基——请对准最亮的高光或透明片基重采")
                : Loc.T("⚠ 采样区偏暗，可能不是片基——请在负片视图中对准最亮的橙色片基重采");
            StatusText = FilmBaseText;
        }
        else
        {
            FilmBaseText = IsPositiveFilm
                ? Loc.T("白端：手动物理采样 · 用户确认区域")
                : Loc.T("片基：手动物理采样 · 用户确认区域");
            StatusText = IsPositiveFilm
                ? Loc.F($"白端采样 → 白端 {DMinR:F3} / {DMinG:F3} / {DMinB:F3}")
                : Loc.F($"片基采样 → 黑端 {DMinR:F3} / {DMinG:F3} / {DMinB:F3}");
        }
    });

    /// <summary>
    /// 透射率 → 对 T=1 的绝对密度。片基采样与自动片基共用，保证两条路写出同一个量。
    /// </summary>
    private static double[] TBaseToDensity(double[] t)
    {
        var d = new double[3];
        for (int c = 0; c < 3; c++) d[c] = -Math.Log10(Math.Max(t[c], 1e-10));
        return d;
    }

    /// <summary>
    /// <see cref="TBaseToDensity"/> 的逆：黑端的绝对密度 → 片基透射率，给高光估计器当参考。
    /// 估计器于是在「相对片基」的密度（= 跨度）上选帧、抬升，结果再由 <see cref="AddDMin"/>
    /// 变回绝对密度写入亮端。为什么必须这样，见 AutoInvertRollAsync 第二阶段的说明。
    /// </summary>
    private static double[] TBaseFromDensity(double[] dMin)
    {
        var t = new double[3];
        for (int c = 0; c < 3; c++) t[c] = Math.Pow(10.0, -dMin[c]);
        return t;
    }

    /// <summary>相对片基的高光密度（跨度）→ 对 T=1 的绝对密度，即 <c>span + D_min</c>。</summary>
    private static double[] AddDMin(double[] span, double[] dMin)
    {
        var d = new double[3];
        for (int c = 0; c < 3; c++) d[c] = span[c] + dMin[c];
        return d;
    }

    /// <summary>
    /// 高光采样：框负片上最浓的区域（= 正片高光），测出亮端三个密度。
    ///
    /// 这里曾有两个按钮——「框选亮部」解白平衡、「框选 D_max」定端点——它们测的是同一个量，
    /// 只是一个把结果normalise成比例、一个保留绝对值。高光白平衡与高光端点本就是一件事，
    /// 所以合并成一个。
    /// </summary>
    public void SampleDMax((double X, double Y, double W, double H) rect) => TrySample(DMaxBtnText, () =>
    {
        if (!CanMutateCalibration()) return;
        if (Stage1Source(_previewLinear) is not { } src) return;
        if (IsPositiveFilm)
        {
            double[] sample = FilmBase.SampleTransmission(src, rect);
            double[] density = TBaseToDensity(sample);
            _positiveCalibrated = true;
            _positiveBlackReferenceSet = true;
            DMaxPerChannel = density;
            StatusText = SlideFilmBaseStatus;
            OnPropertyChanged(nameof(SlideFilmBaseStatus));
            ScheduleRender();
            return;
        }
        double[] hi = FilmBase.SampleDMaxPerChannelFromRect(src, rect, TBaseArr());
        _calibrationDiagnosticsRollWide = false;
        DMaxPerChannel = hi;
        HighlightConfidenceText = Loc.T("高光：手动采样端点 · 用户确认区域");
        StatusText = Loc.F($"高光采样 → 亮端 {DMaxLevel:F3}（逐通道 {hi[0]:F3} / {hi[1]:F3} / {hi[2]:F3}）");
    });

    /// <summary>面板上常驻的灰卡读数；没采过时为空，换卷清空。</summary>
    [ObservableProperty] private string _greyCardText = "";

    /// <summary>
    /// 中性灰采样：框负片上拍到的灰卡，量出三个绝对密度，解出让它成为 Cineon 标准灰的亮端——
    /// 三通道都落在码值 470（<see cref="FrameParams.CineonGreyCode"/>）。灰卡于是同时决定色偏
    /// 和曝光位置：这是 LAD 式的绝对锚点，一卷里唯一有资格定曝光的输入，因为它是对场景的测量
    /// 而不是网络的推测。
    ///
    /// 这是「高光采样」的同一个测量挪到中间调：高光采样断言框内区域在 1032 处中性，这里断言
    /// 它在 470 处中性。黑端由片基钉住后每通道只剩一个自由度，所以两者是替代关系——后采的赢。
    /// 有灰卡时它替代「智能色偏修正」。
    ///
    /// 状态栏报亮度较采样前的标定放置动了几档：每码 0.002 密度、经 0.6 印片响应。标定本来就
    /// 把灰卡放在 470 附近时这个数接近 0，画面看不出变化是预期的，不是没生效。
    /// </summary>
    public void SampleNeutralGrey((double X, double Y, double W, double H) rect) => TrySample(Loc.T("中性灰采样"), () =>
    {
        if (!CanMutateCalibration()) return;
        if (IsPositiveFilm) return;
        if (Stage1Source(_previewLinear) is not { } src) return;
        // 同一个 RectMeanDensity、同一个 T=1 参考：与高光采样、片基采样写出同一量纲的绝对密度。
        double[] grey = FilmBase.SampleDMaxPerChannelFromRect(src, rect, TBaseArr());
        double[] dMin = DMinPerChannel, before = DMaxPerChannel;
        double[] hi = DensityEndpoints.HighlightFromNeutralAtCode(grey, dMin, FrameParams.CineonGreyCode,
            isPositiveFilm: IsPositiveFilm, version: _colorPipelineVersion);
        if (IsPositiveFilm) _positiveCalibrated = true;
        _calibrationDiagnosticsRollWide = false;
        DMaxPerChannel = hi;
        HighlightConfidenceText = IsPositiveFilm
            ? Loc.T("暗端：灰卡物理锚点 · Cineon 470 · 用户确认区域")
            : Loc.T("高光：灰卡物理锚点 · Cineon 470 · 用户确认区域");

        double CardCode(double[] dMax)
        {
            var ep = DensityEndpoints.FromMeasured(dMax, FrameParams.OutputRangeFor(_colorPipelineVersion), dMin, isPositiveFilm: IsPositiveFilm);
            return (ep.CodeOf(0, grey[0], _colorPipelineVersion) + ep.CodeOf(1, grey[1], _colorPipelineVersion)
                + ep.CodeOf(2, grey[2], _colorPipelineVersion)) / 3.0;
        }
        double stops = (FrameParams.CineonGreyCode - CardCode(before)) * FrameParams.CineonDensityPerCode
                       / ColorPipeline.ResponseGamma / Math.Log10(2.0);
        GreyCardText = Loc.F($"灰卡 D {grey[0]:F3} / {grey[1]:F3} / {grey[2]:F3} → Cineon 标准灰 {FrameParams.CineonGreyCode:F0}");
        StatusText = IsPositiveFilm
            ? Loc.F($"中性灰采样 → 灰卡为 Cineon 标准灰 {FrameParams.CineonGreyCode:F0} · 亮度较标定 {stops:+0.00;-0.00} 档 · 黑端 {DMaxLevel:F3}（逐通道 {hi[0]:F3} / {hi[1]:F3} / {hi[2]:F3}）")
            : Loc.F($"中性灰采样 → 灰卡为 Cineon 标准灰 {FrameParams.CineonGreyCode:F0} · 亮度较标定 {stops:+0.00;-0.00} 档 · 亮端 {DMaxLevel:F3}（逐通道 {hi[0]:F3} / {hi[1]:F3} / {hi[2]:F3}）");
    });

    /// <summary>换卷时清掉上一卷的灰卡读数：它是那一卷那个光源下的测量。</summary>
    private void ClearGreyCard() => GreyCardText = "";

    /// <summary>
    /// Seed a suggested threshold on import, but leave mask filling off until the user opts in.
    /// A bright histogram population alone cannot prove that a scan contains sprocket holes.
    /// Automatic calibration still derives its own statistics mask independently of this toggle.
    /// </summary>
    public async Task PrepareImportedRollAsync()
    {
        if (Frames.Count == 0 || !CanMutateCalibration()) return;
        if (!CanChooseRenderWorkflow) SprocketEnabled = false;
        if (!_cfgAutoInvert || IsPositiveFilm) { StartRollWarmUp(); return; }

        RollFrame[] importedFrames = Frames.ToArray();
        var progressOwner = new object();
        _rollProgressOwner = progressOwner;
        RollAnalysisNoticeDismissed = false;
        RollAnalysisProgress = Loc.T("正在检测齿孔 …");
        using var cts = new CancellationTokenSource();
        _autoInvertCts?.Cancel();
        _autoInvertCts = cts;
        bool warmupStarted = false;
        int warmupQueued = 0;
        bool overlap = BoardCutAnalysis.CanOverlapPreviews(ImageIo.PreviewWorkers,
            SystemMemory.TryGetAvailableBytes(out long free) ? free : null);
        void PreviewReady()
        {
            if (!overlap || Interlocked.Exchange(ref warmupQueued, 1) != 0) return;
            // A board job already holds its decode admission and has published its preview.
            // Start the roll only after this checkpoint so preview jobs cannot claim every
            // slot ahead of the full-resolution samples. Small-memory imports stay staged.
            Dispatcher.UIThread.Post(() =>
            {
                if (warmupStarted || cts.IsCancellationRequested
                    || !ReferenceEquals(_rollProgressOwner, progressOwner) || !Frames.SequenceEqual(importedFrames)) return;
                warmupStarted = true;
                StartRollWarmUp();
                RenderTrace.Count("import.board-cut.preview-overlap");
            });
        }
        try
        {
            using var trace = RenderTrace.Scope("import.board-cut.full-resolution");
            double? threshold = await MeasureBoardCutAsync(cts.Token, (done, total) =>
            {
                void Publish()
                {
                    if (!ReferenceEquals(_rollProgressOwner, progressOwner) || cts.IsCancellationRequested) return;
                    RollAnalysisProgress = Loc.F($"齿孔检测 {done}/{total} …");
                }
                if (Dispatcher.UIThread.CheckAccess()) Publish();
                else Dispatcher.UIThread.Post(Publish);
            }, previewReady: PreviewReady);
            cts.Token.ThrowIfCancellationRequested();
            if (!Frames.SequenceEqual(importedFrames)) return;

            if (!CanMutateCalibration()) return;
            if (CanChooseRenderWorkflow)
            {
                var baseline = _rollCalibration.Baseline.Clone();
                baseline.SprocketEnabled = false;
                baseline.SprocketThreshold = threshold ?? .9;
                if (!IsCurrentFrameCalibrationOverridden)
                {
                    _suppressRender = true;
                    try { SprocketEnabled = false; SprocketThreshold = baseline.SprocketThreshold.Value; }
                    finally { _suppressRender = false; }
                }
                SetBaseline(baseline, "import");
            }
            else
            {
                SprocketThreshold = threshold ?? 0.9;
                foreach (RollFrame f in Frames)
                {
                    f.Params.SprocketEnabled = false;
                    f.Params.SprocketThreshold = SprocketThreshold;
                }
            }

            if (!warmupStarted)
            {
                _thumbnails.CancelWarmup();
                WarmupProgress = "";
                _thumbnails.IsRollWarm = false;
            }
            AutoInvertOnImportRun(new BoardCutResult(threshold), warmPreviews: !warmupStarted);
            UpdateSprocketOverlay();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_rollProgressOwner, progressOwner)) return;
            StatusText = Loc.T("整卷分析失败：") + ex.Message;
            StartRollWarmUp();
        }
        finally
        {
            if (ReferenceEquals(_autoInvertCts, cts)) _autoInvertCts = null;
            if (ReferenceEquals(_rollProgressOwner, progressOwner))
            {
                _rollProgressOwner = null;
                RollAnalysisProgress = "";
            }
        }
    }

    /// <summary>
    /// The import-time run of <see cref="AutoInvertRollAsync"/>, gated on the import dialog's
    /// checkbox (<see cref="ImportConfig.AutoInvert"/>).
    ///
    /// Unchecked means NOTHING is measured — not even the film base. The roll opens on pipeline
    /// defaults and every value is the user's to set. An earlier version still auto-detected the
    /// base here on the theory that a roll with no base at all is useless, but that makes the
    /// checkbox lie: someone who unticks "自动整卷分析去色罩" is saying they intend to calibrate
    /// this roll by hand, and silently seeding t_base both overwrites the starting point they
    /// wanted and hides that anything happened.
    /// </summary>
    private void AutoInvertOnImportRun(BoardCutResult measuredBoardCut, bool warmPreviews)
    {
        if (_cfgAutoInvert && !IsPositiveFilm) _ = AutoInvertRollAsync(measuredBoardCut, warmPreviews);
    }

    /// <summary>
    /// This import's auto-inversion choice, taken from the import dialog's checkbox.
    ///
    /// Held as a field because the decision is made in <see cref="LoadRollWithConfigAsync"/> but
    /// acted on later, in <see cref="PrepareImportedRollAsync"/> — the chain has to wait for the
    /// sprocket threshold. Defaults true so a roll opened by any other route (a saved project, the
    /// catalog) still behaves as before.
    /// </summary>
    private bool _cfgAutoInvert = true;

    /// <summary>Estimate T_base excluding the light-board (given the sprocket threshold) → all frames.</summary>
    /// <param name="useMode">
    /// True → measure the base as the brightest dense luma MODE
    /// (<see cref="FilmBase.EstimateTBaseByMode"/>), which is what the auto chain wants: on a
    /// copy-stand negative the board's transition shoulder survives the board cut and owns every
    /// bright tail, so a percentile lands on the shoulder rather than on the base. Falls back to
    /// the roll estimator when no mode clears the density floor.
    /// </param>
    /// <returns>True if a base was estimated; false if the estimator rejected the frame.</returns>
    private bool AutoFilmBaseFromRoll(double? sprocketThreshold, bool useMode = false,
                                      bool broadcastToRoll = true)
    {
        if (_previewLinear is null) return false;
        bool ok = false;
        bool whiteFromPerforations = false;
        _whiteEndFromPerforations = false;
        try
        {
            // Path A: t_base must live in the DECOUPLED domain (the pipeline decouples BEFORE
            // dividing by t_base). Sample values from the decoupled negative; masks stay on the raw
            // (its luma is where the sprocket threshold was calibrated). Mirrors Python's valueImages.
            ImageBuffer? dec = Stage1Source(_previewLinear);
            ImageBuffer? values = ReferenceEquals(dec, _previewLinear) ? null : dec;
            var (tb, physicalCandidate) = EstimateFrameBase(_previewLinear, values, sprocketThreshold,
                useMode, allowNeutralCarrier: Monochrome || IsPositiveFilm);
            // A POSITIVE's white end is the brightest material in the frame — the picture's own
            // highlight or the light table. The base estimators above were written for a negative,
            // where the brightest material is the bare orange base, so on a slide they can place
            // the cut below the film's clear areas and report a dense interior as "the base".
            // That puts the white end INSIDE the picture: everything above it clips, i.e. the
            // overexposure this clamp exists to prevent. See FilmBase.KeepWhiteEndAtBrightEnd.
            if (IsPositiveFilm)
            {
                // The white end is the light through the PERFORATIONS, not the picture's own
                // highlight: the holes are clear film, so the light there saw no dye, and every
                // frame of a roll saw the same lamp through them. This has to be measured on the
                // UNCROPPED preview — a 3:2 crop cuts the holes off entirely — which is why it
                // reads `values` (the whole frame after Stage 1) rather than AutoRegionStage1().
                ImageBuffer whiteSource = values ?? _previewLinear;
                if (FilmBase.EstimateWhiteEndFromPerforations(new[] { whiteSource }) is { } holeWhite)
                {
                    tb = holeWhite;
                    whiteFromPerforations = true;
                }
                else
                {
                    // No perforations in view (a cropped scan, or a holder that hid the edges):
                    // fall back to the picture's own bright end, which is what this path used
                    // before. Without a crop the whole preview is all we have, and the bright-end
                    // clamp below still bounds it.
                    ImageBuffer picture = AutoRegionStage1() ?? whiteSource;
                    tb = FilmBase.EstimatePositiveWhiteEndFromRoll(new[] { picture })
                         ?? FilmBase.KeepWhiteEndAtBrightEnd(tb, picture);
                }
            }
            // 片基/透光端的绝对密度进 D_min；TBase 保持中性 1,1,1（参考点是完全透光）。
            DMinPerChannel = TBaseToDensity(tb);
            // Only broadcast to the whole roll when invoked from the roll-wide chain. Per-frame
            // buttons (自动黑点/自动白点, 自动单张) pass broadcastToRoll: false so the other frames keep
            // whatever they already hold — overwriting their d_min is the bug those callers fix.
        if (broadcastToRoll && !CanChooseRenderWorkflow)
            {
                double[] dmin = DMinPerChannel;
                foreach (RollFrame f in Frames) f.Params.DMinPerChannel = (double[])dmin.Clone();
            }
            _filmBaseSampled = true;
            _whiteEndFromPerforations = whiteFromPerforations;
            ok = true;

            // Provenance, not channel order, decides whether this was a physical carrier pick.
            // Camera-native RAW under a non-neutral copy light can legitimately read G > R even
            // through an orange mask (measured on the ORF sample roll), so R>G>B is not a valid
            // gate before the light/sensor has been characterised. Mode and edge topology are
            // actual evidence; the bright-tail fallback is explicitly content inference.
            if (physicalCandidate || whiteFromPerforations)
            {
                // A successful single-frame pick needs no persistent diagnostic line: the status
                // already reports the action, and one frame cannot support the roll-style
                // confidence wording. Keep the provisional message only while the roll pass is
                // actually going to replace this first-frame answer with pooled evidence.
                FilmBaseText = whiteFromPerforations
                    ? (broadcastToRoll
                        ? Loc.T("白端：齿孔透光 · 整卷分析完成后给出置信度")
                        : "")
                    : broadcastToRoll
                        ? IsPositiveFilm
                            ? Loc.T("白端：当前帧透光高光候选 · 整卷分析完成后给出置信度")
                            : Monochrome
                                ? Loc.T("片基：当前帧无色载体候选 · 整卷分析完成后给出置信度")
                                : Loc.T("片基：当前帧物理片基候选 · 整卷分析完成后给出置信度")
                        : "";
                StatusText = whiteFromPerforations
                    ? Loc.T("已自动检测正片白端（齿孔透光）")
                    : IsPositiveFilm
                        ? Loc.T("已自动检测正片白端（画面高光）") + (sprocketThreshold is null ? Loc.T("（无齿孔模式）") : Loc.T("与齿孔阈值"))
                        : Loc.T("已自动检测片基") + (sprocketThreshold is null ? Loc.T("（无齿孔模式）") : Loc.T("与齿孔阈值"));
            }
            else
            {
                FilmBaseText = IsPositiveFilm
                    ? Loc.T("⚠ 未测到高光边缘——自动结果只是画面最亮处，建议手动【白端采样】")
                    : Loc.T("⚠ 未测到裸露片基——自动结果只是画面最亮处，请手动【片基采样】");
                StatusText = IsPositiveFilm
                    ? Loc.T("⚠ 未测到边缘透光区：这一卷可能已裁掉边缘，自动结果仅供参考——请用【白端采样】手动标定")
                    : Loc.T("⚠ 未测到裸露片基：这一卷可能已裁掉片基区域，自动结果仅供参考——请用【片基采样】手动标定");
            }
        }
        catch (Exception ex)
        {
            StatusText = (IsPositiveFilm ? Loc.T("自动正片白端检测失败：") : Loc.T("自动片基检测失败：")) + ex.Message;
        }
        // When broadcasting, every frame just took new d_min so all thumbnails are stale — drop
        // them before restarting. For per-frame calls only the current frame needs refresh;
        // the caller handles that.
        if (ok && broadcastToRoll)
        {
            foreach (RollFrame f in Frames) InvalidatePositiveThumbnail(f);
            RestartThumbnails();
        }
        return ok;
    }

    private static (double[] Transmittance, bool PhysicalCandidate) EstimateFrameBase(
        ImageBuffer raw, ImageBuffer? values, double? cut, bool useMode, bool allowNeutralCarrier)
    {
        double[]? physical = useMode ? FilmBase.EstimateTBaseByMode(raw, cut, values) : null;
        physical ??= FilmBase.EstimateTBaseFromEdgeSliver(raw, values, allowNeutralCarrier, upperLumaCut: cut);
        return physical is not null
            ? (physical, true)
            : (FilmBase.EstimateTBaseFromRoll(new[] { raw }, cut,
                valueImages: values is null ? null : new[] { values }), false);
    }

    /// <summary>
    /// The light-board cut the auto chain should use, measured from the frame rather than taken
    /// from the sprocket dialog.
    ///
    /// The dialog cannot be trusted as the only source here. 跳过 leaves SprocketEnabled false
    /// with no threshold, and the chain would then estimate the base in pure-brightness mode with
    /// the board fully included — the board IS the brightest thing in frame, so it becomes the
    /// "base", and t_base comes back near-clipped and neutral instead of orange. On a measured
    /// sample that failure returned (0.568, 0.987, 0.591) — G highest of the three, which no
    /// C-41 base can be — against a hand-sampled (0.200, 0.175, 0.060).
    ///
    /// A user-set threshold still wins: an enabled 齿孔遮罩 means the cut was looked at on the real
    /// frame, and the estimator is a heuristic. Only when there is no user value does this measure
    /// one — which since the import dialog was removed is also the import-time path, and
    /// <see cref="Sprocket.EstimateSprocketThreshold"/> reports <see cref="Sprocket.NoBoard"/>
    /// on a frame that genuinely has no board, which maps back to null (pure-brightness mode).
    /// </summary>
    private double? AutoBoardCut()
    {
        if (IsPositiveFilm) return null;
        if (SprocketEnabled) return SprocketThreshold;
        return MeasureBoardCut();
    }

    /// <summary>
    /// The light-board cut, measured at FULL RESOLUTION on a few frames spread through the roll —
    /// null when none of them has a board (<see cref="Sprocket.NoBoard"/>).
    ///
    /// Full resolution is load-bearing, and this is the only estimator in the program for which
    /// that is true. Everything else here samples a population — a percentile, a channel mean, a
    /// mode — and a box-downsampled preview is a fair sample of a population. This one looks for a
    /// GAP between two populations, and downsampling is precisely the operation that fills gaps in:
    /// every sprocket-hole edge pixel becomes a blend of hole and film, at a luma that exists
    /// nowhere in the original, and those blends land in the valley the estimator is trying to
    /// find.
    ///
    /// Measured on the 蓝凤凰 roll (12 frames, 105 MP): the board↔base valley sits at luma 0.607
    /// full-resolution and the board peak at 0.725, a separation of 0.117 that clears
    /// MinBoardSeparation's 0.10. On the 1600 px preview the same frame's valley floor is dragged
    /// up to 0.635 — separation 0.090 — and every frame in the roll is rejected as boardless. That
    /// is not a threshold that wants loosening: raising the preview to 2400 or 3200 px does NOT
    /// recover it (separations 0.082 and 0.086, no better than 1600), because the blended pixels
    /// scale with the hole PERIMETER and never go away. Only the undownsampled histogram has the
    /// gap in it.
    ///
    /// The roll had been getting 齿孔遮罩 = off on import with no indication why, and the whole
    /// roll's statistics were then taken with the board included. It is the most demanding case
    /// seen so far — a CLEAR base transmits nearly as much as the bare board above it, putting its
    /// board/base ratio at 1.98-2.11 against the 2.85-4.38 of the colour rolls, whose orange mask
    /// costs the base most of a stop; so it has the least margin anywhere to give — but it is not the
    /// only one affected: on the rolls that DID detect at preview size, the preview's answer
    /// disagreed with the full-resolution one by up to 0.27 (富士Superia200 DSC_9234), and one
    /// frame (DSC_9239) was a preview-only false positive. Those rolls' gaps were simply wide
    /// enough to survive a cut placed in the wrong part of them.
    ///
    /// A FEW frames, not one and not the roll. The cut is applied roll-wide — a roll is one strip
    /// of one film over one light board — and this used to be measured on the current frame alone
    /// on the argument that the board↔base gap does not vary between frames. It does not, when the
    /// frame HAS a base: on 09-Alien2460 the first two frames were fogged during loading, so their
    /// film is dense everywhere and the base tone (0.38) is simply absent from them; the estimator
    /// duly read the fogged picture's top (0.26) as "the film" and cut at 0.32 — under the base of
    /// the other thirty-eight frames, which then had their base painted white as board. No
    /// estimator can find a base in a frame that has none, so the fix is to look at frames that
    /// do: the first, the middle and the last (a fogged leader sits at one end of the roll, not in
    /// its middle), each decoded at full resolution.
    ///
    /// Combined by taking the HIGHEST cut, not the median. The base is the thinnest — brightest —
    /// thing on the film, and the board's foot is the same on every frame, so a frame that shows
    /// its base reports the cut as high as it can go and a frame that does not can only report it
    /// lower; the highest answer is therefore the one from the frame that saw the most base, and
    /// one such frame in three is enough. A median would have needed two.
    ///
    /// Each frame is decoded transiently and dropped: none of them is put in the preview cache,
    /// whose entries are preview-sized on purpose (see PreviewAsync — the full-resolution float
    /// frame is the biggest allocation in the program).
    /// RAW samples may seed that cache with a normal half-size preview from the same unpack;
    /// the full-resolution pixels remain transient and are never stored there.
    /// </summary>
    private double? MeasureBoardCut()
    {
        if (CurrentFrame is not { } current) return null;

        double? best = null;
        foreach (RollFrame frame in BoardCutSampleFrames(current))
        {
            if (BoardCutMeasurement(frame)() is { } cut && (best is null || cut > best)) best = cut;
        }
        return best;
    }

    // Snapshot every input before leaving the UI thread. The worker never reads live frame,
    // crop or pipeline state, including when the user switches frames during a RAW decode.
    private Task<double?> MeasureBoardCutAsync(CancellationToken ct = default, Action<int, int>? progress = null,
        Action? previewReady = null)
    {
        Func<double?>[] samples = CurrentFrame is { } current
            ? BoardCutSampleFrames(current).Select(frame => BoardCutMeasurement(frame, previewReady)).ToArray()
            : Array.Empty<Func<double?>>();
        long? free = SystemMemory.TryGetAvailableBytes(out long available) ? available : null;
        int workers = BoardCutAnalysis.RecommendedWorkers(ImageIo.PreviewWorkers, samples.Length, free);
        return BoardCutAnalysis.MeasureAsync(samples, ct, maxWorkers: workers, progress: progress);
    }

    // The wrapper distinguishes an already-measured "no board" from "not measured yet".
    private sealed record BoardCutResult(double? Threshold);

    /// <summary>
    /// The frames <see cref="MeasureBoardCut"/> decodes: the current frame plus the middle and last
    /// of the roll, by DISTINCT SOURCE FILE — the virtual copies of a split scan are windows on one
    /// file and would only measure the same negative twice.
    /// </summary>
    private IEnumerable<RollFrame> BoardCutSampleFrames(RollFrame current)
    {
        var picked = new List<RollFrame> { current };
        var seen = new HashSet<string> { current.Path };
        // One representative per file, in roll order.
        var files = new List<RollFrame>();
        var filesSeen = new HashSet<string>();
        foreach (RollFrame f in Frames) if (filesSeen.Add(f.Path)) files.Add(f);
        if (files.Count == 0) return picked;
        foreach (RollFrame f in new[] { files[files.Count / 2], files[^1] })
            if (seen.Add(f.Path)) picked.Add(f);
        return picked;
    }

    /// <summary>One frame's board cut at full resolution, or null when it has no board.</summary>
    private Func<double?> BoardCutMeasurement(RollFrame frame, Action? previewReady = null)
    {
        ImageBuffer? preview = ReferenceEquals(frame, CurrentFrame) ? _previewLinear : null;
        var measure = PrepareBoardCutMeasurement(frame, previewReady);
        return () => measure(preview);
    }

    private Func<ImageBuffer?, double?> PrepareBoardCutMeasurement(
        RollFrame frame, Action? previewReady = null, bool useLivePreview = true)
    {
        bool isCurrent = useLivePreview && ReferenceEquals(frame, CurrentFrame);

        // Reproduce the preview's own framing on the full decode. A margin decode is a window
        // onto a file holding several negatives, so it goes on first; the crop is expressed
        // against whichever buffer the preview is (the frame's rect within the box when there is
        // one, the file otherwise), which is exactly what applying the box first leaves behind.
        // Without this a strip scan would be measured with its neighbouring negatives included.
        // The current frame's framing is the live one (AutoCrop); the others' is rebuilt from
        // their stored rects the same way AdoptPreview would.
        (double X, double Y, double W, double H)? box = isCurrent ? _previewMargin : SplitCropOf(frame);
        (double X, double Y, double W, double H)? crop = isCurrent
            ? AutoCrop
            : box is { } b && SplitRectOf(frame) is { } rect
                ? Relative(rect, b) : UnorientRect(frame.Params.CropRect, frame.Params);

        string path = frame.Path;
        ColorPipelineVersion pipelineVersion = _colorPipelineVersion;
        TiffInputAssumption assumption = _tiffInputAssumption;
        IColorManagementEngine colorManagement = ColorManagement;
        SourceStamp? capturedStamp = useLivePreview ? SourceStamp.Capture(path) : SourceStamp.TryCapture(path);
        long previewGeneration = _previews.Generation;

        return preview =>
        {
            SourceStamp stamp = capturedStamp ?? SourceStamp.Capture(path);
            stamp.RequireCurrent();

            ImageBuffer region;
            try
            {
                using var decodeTrace = RenderTrace.Scope("import.board-cut.decode");
                // Split RAWs and scans share the same source-grid contract and bounded parent.
                region = box is { } bx
                    ? ImageIo.LoadWorkingRegionFull(path, bx, pipelineVersion, colorManagement, assumption).Working.Pixels
                    : RawDecode.IsRawExtension(path)
                        ? LoadBoardRawWithPreview(path, pipelineVersion, colorManagement, assumption, stamp, previewGeneration, previewReady)
                        : ImageIo.LoadWorking(path, pipelineVersion, colorManagement, assumption).Pixels;
            }
            // Batch reference reads report failures to the batch so they are not cached as a successful no-board measurement.
            catch (Exception ex) when ((preview is not null || useLivePreview)
                                       && ex is (IOException or NotSupportedException or InvalidOperationException
                                           or OutOfMemoryException))
            {
                // A file the full decoder cannot open is not a reason to lose the estimate entirely —
                // for the current frame the preview is already in hand and its answer, while placed
                // less well, is the one this code used to give. The other frames have no preview yet.
                //
                // OutOfMemory is in the list on purpose. This is the one decode on the import path
                // that is allowed to be full resolution, and a 190 MP Flextight strip is 2.3 GB of
                // float — on an 8 GB machine, with the thumbnail warm-up decoding alongside, it is
                // exactly the allocation that fails. Letting it escape does not merely lose the cut:
                // it escapes through PrepareImportedRollAsync BEFORE AutoInvertOnImportRun is reached,
                // so the whole auto chain never starts and the roll sits on pipeline defaults
                // (t_base 1, D_min 0, D_max 2 — a blown-white negative) with nothing to say why.
                // The preview answer is second best; no answer at all was the bug.
                if (preview is null) return null;
                stamp.RequireCurrent();
                ImageBuffer fallback = crop is { } fallbackCrop ? Geometry.ApplyCrop(preview, fallbackCrop) : preview;
                double fallbackThreshold = Sprocket.EstimateSprocketThreshold(fallback);
                return fallbackThreshold >= Sprocket.NoBoard ? null : fallbackThreshold;
            }
            if (crop is { } c) region = Geometry.ApplyCrop(region, c);

            double thr = RenderTrace.Measure("import.board-cut.detect", () => Sprocket.EstimateSprocketThreshold(region));
            stamp.RequireCurrent();
            return thr >= Sprocket.NoBoard ? null : thr;
        };
    }

    // Reserve the normal preview's in-flight key before unpacking. Foreground switches and
    // roll warm-up join this work; a cached/already-running preview keeps its existing owner.
    private ImageBuffer LoadBoardRawWithPreview(string path, ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement, TiffInputAssumption assumption, SourceStamp stamp, long generation,
        Action? previewReady = null)
    {
        string key = PreviewKey(path, null, pipelineVersion, assumption, stamp);
        TaskCompletionSource<PreviewCache.Entry>? owner = null;
        lock (_decoding)
        {
            if (_previews.Generation == generation && _previews.Get(key) is null
                && !(_decoding.TryGetValue(key, out var running) && running.Generation == generation))
            {
                owner = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _decoding[key] = (generation, owner.Task);
            }
        }
        if (owner is null) return ImageIo.LoadWorking(path, pipelineVersion, colorManagement, assumption).Pixels;
        try
        {
            bool published = false;
            void Publish(WorkingFrame preview, int width, int height)
            {
                if (published) return;
                stamp.RequireCurrent();
                DecodedSources.Track(preview, stamp);
                var entry = new PreviewCache.Entry(preview, width, height) { Source = stamp };
                if (_previews.PutIfCurrent(key, preview, width, height, generation, stamp))
                    CaptureTile(key, preview, generation, stamp);
                owner.TrySetResult(entry);
                published = true;
                RenderTrace.Count("import.board-cut.preview-shared");
                previewReady?.Invoke();
            }
            var (full, preview, width, height) = ImageIo.LoadWorkingWithPreview(
                path, PreviewMaxEdge, pipelineVersion, colorManagement, assumption, Publish);
            stamp.RequireCurrent();
            Publish(preview, width, height);
            return full.Pixels;
        }
        catch (Exception ex)
        {
            owner.TrySetException(ex);
            _ = owner.Task.Exception; // Observe failures even when no foreground request joined.
            throw;
        }
        finally
        {
            lock (_decoding)
                if (_decoding.TryGetValue(key, out var current) && ReferenceEquals(current.Task, owner.Task))
                    _decoding.Remove(key);
        }
    }

    /// <summary>
    /// Auto inversion over the WHOLE ROLL: decode every frame, measure each one, reduce the
    /// measurements to ONE set of parameters, apply that set to every frame. This is the NexFilm
    /// import flow (its 自动反相 runs <c>compute_auto_base</c> → crosstalk → per-channel
    /// <c>compute_auto_color_limits</c>) expressed in this pipeline's terms.
    ///
    /// Roll-wide and not per-frame, deliberately. A roll is one strip of one film developed in one
    /// batch, and the two endpoint triples here describe THAT, not any individual scene — so the frames
    /// are repeated measurements of a shared quantity, and pooling them is what makes the estimate
    /// better than any single frame's. It also means the roll stays visually of a piece, which a
    /// per-frame solve cannot promise: it would silently colour-correct away a sunset or a tungsten
    /// interior, because to a single-frame estimator those are indistinguishable from a cast.
    /// Per-frame differences remain the user's to make afterwards, on top of a consistent base.
    ///
    /// How the two ends are pooled differs, because their semantics differ. The film base is one
    /// physical material, so its per-frame measurements are reduced by median into DMin. The
    /// highlight endpoint is one co-sited RGB density triple: the primary detector chooses a frame
    /// by cross-frame colour consensus and then lifts the whole triple uniformly for roll headroom;
    /// <see cref="FilmBase.AutoWbHighFromRoll"/> supplies the same quantity as a fallback. There is
    /// no separate wb_high or scalar D-max left — DMaxPerChannel is both the measured white end and
    /// the highlight colour balance.
    ///
    /// Runs on import, from <see cref="AutoInvertOnImportRun"/>, and on demand from the 自动（整卷）
    /// button via <see cref="AutoInvertRollCommandAsync"/>. Every step it performs is also its own
    /// button in the 整卷校准 panel, so the chain button IS a second way to do the same thing —
    /// that redundancy is the point: the individual buttons document the physics, while the chain
    /// is the path for someone who just wants the roll inverted. Note that re-running it over a
    /// half-graded roll replaces the user's two endpoint triples and resets black/white level
    /// offsets to neutral, which is why it is only ever reached by an explicit press.
    ///
    /// The ORDER is the part that is not obvious:
    ///
    ///  1. Measure the film base first and write its absolute density into DMin. Every highlight
    ///     candidate downstream is measured as −log10(T / filmBase), so a stale base would make
    ///     both its depth and its channel ratios wrong.
    ///  2. Measure one co-sited highlight triple relative to that base, add DMin back, and write the
    ///     resulting absolute densities into DMax. This one triple sets both white-end placement
    ///     and highlight balance; applying a second WB solve would double the correction.
    ///  3. Leave Black and White at zero. The endpoint map and Cineon display rendering already
    ///     place black, diffuse white and the shoulder; an automatic output-percentile stretch
    ///     would override that placement and push the rolled highlight back toward clipping.
    ///
    /// Diverges from NexFilm on one point on purpose: it does NOT stretch the three channels to
    /// independent output percentiles. The measured endpoint triple corrects the film's mask and
    /// highlight balance, but no per-frame output neutralisation follows it, so a scene's own cast
    /// survives.
    ///
    /// The current frame is measured and applied FIRST, before the background pass over the rest:
    /// the user gets a usable picture immediately, and the roll-wide refinement lands after. The
    /// two-stage shape is why this is async and why the status line reports twice.
    /// </summary>
    private async Task AutoInvertRollAsync(BoardCutResult? measuredBoardCut = null, bool warmPreviews = false)
    {
        if (!CanMutateCalibration()) return;
        if (IsPositiveFilm) return;
        var progressOwner = new object();
        _rollProgressOwner = progressOwner;
        RollAnalysisNoticeDismissed = false;
        RollAnalysisProgress = Loc.T("正在测量片基与高光 …");
        try
        {
            await AutoInvertRollCoreAsync(measuredBoardCut, warmPreviews);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ReportBackground("");
            RollAnalysisPending = false;
            StatusText = Loc.T("整卷分析失败：") + ex.Message;
            RestartThumbnails();
        }
        finally
        {
            if (ReferenceEquals(_rollProgressOwner, progressOwner))
            {
                _rollProgressOwner = null;
                RollAnalysisProgress = "";
                if (warmPreviews && !_thumbnails.IsRollWarm && !_disposed) StartRollWarmUp();
            }
            ReleaseBulkBuffers();
        }
    }

    private async Task AutoInvertRollCoreAsync(BoardCutResult? measuredBoardCut, bool warmPreviews)
    {
        if (_previewLinear is null) return;
        _previewStamp?.RequireCurrent();

        // Cancellation must cover stage 1 as well as the roll-wide pass. Creating the token
        // only after stage 1 allowed a roll switch to receive stale endpoints from the old roll.
        var cts = new CancellationTokenSource();
        _autoInvertCts?.Cancel();
        _autoInvertCts = cts;
        CancellationToken ct = cts.Token;
        // Paint the banner before synchronous current-frame measurements start.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        ct.ThrowIfCancellationRequested();

        // ── Stage 1: the current frame alone, so there is something to look at at once ──────
        //
        // This must measure BOTH endpoint triples, not just the base. Estimating DMin and stopping
        // leaves DMax at its previous value, so the preview is mask-referenced but its white end and
        // highlight balance are still uncalibrated. The highlight solve is cheap here because it
        // measures the already-decoded current frame; output levels deliberately remain neutral.
        //
        // Stage 1's answer is broadcast to the whole roll and is provisional by construction: it
        // is ONE frame's measurement standing in for the roll until stage 2 pools every frame. On
        // a roll whose opening frame is unrepresentative — roll 21 starts on P8060012, a boundary
        // frame with no highlight in its kept area — the whole strip is visibly off until stage 2
        // lands. That is why <see cref="RollAnalysisPending"/> exists: the provisional state is
        // announced rather than left to look like the finished result.
        double? cut = measuredBoardCut is { } measured ? measured.Threshold
            : IsPositiveFilm ? null : SprocketEnabled ? SprocketThreshold : await MeasureBoardCutAsync(ct);
        if (ct.IsCancellationRequested)
        {
            if (ReferenceEquals(_autoInvertCts, cts)) _autoInvertCts = null;
            return;
        }
        if (!CanMutateCalibration()) return;
        if (CanChooseRenderWorkflow) _suppressRender = true;
        bool measuredBase;
        try { measuredBase = AutoFilmBaseFromRoll(cut, useMode: true); }
        finally { _suppressRender = false; }
        if (!measuredBase)
        {
            if (ReferenceEquals(_autoInvertCts, cts)) _autoInvertCts = null;
            return;   // AutoFilmBaseFromRoll already reported why; a base-less chain is meaningless
        }

        _suppressRender = true;
        try
        {
            // Neutral start: both level sliders are OFFSETS from the untouched endpoints, so
            // neutral is 0 for each. The highlight endpoint needs no such reset — AutoDetectDMax
            // overwrites all three channels of it outright.
            // LEVELS ARE LEFT NEUTRAL — the display rendering already places both ends.
            // CineonToDisplay normalises the film base at code 95 to display black and rolls the
            // latitude above 685 off toward white, so the picture arrives with its endpoints
            // already set. Measuring percentiles off that render and stretching them to 0..1
            // re-does the black end (a no-op now — the base reads 0.000, so the black slider
            // always solved to 0) and OVERRIDES the white end, pushing the highlights the shoulder
            // just rolled off back up against the clip. Same objection as under a print-film cube,
            // whose toe and shoulder are its look: a rendering that has placed its own ends should
            // not then be renormalised. The 自动色阶 button stays available for a scan that really
            // does need it.
            if (!CanChooseRenderWorkflow) { Black = 0.0; White = 0.0; }
            // Reuse the full-resolution board measurement made above. Measuring it again here
            // decoded the same three roll samples a second time before highlight detection even
            // began; on a 60 MP roll that was the longest part of the provisional pass and also
            // doubled its transient decoder pressure.
            AutoDetectDMax(cut);
        }
        finally { _suppressRender = false; }

        if (ct.IsCancellationRequested)
        {
            if (ReferenceEquals(_autoInvertCts, cts)) _autoInvertCts = null;
            return;
        }

        ApplyAutoChainToRoll();
        ScheduleRender();
        // Thumbnails are already stale at this point — every frame just took the current frame's
        // parameters — so drop them now rather than only at the end of stage 2. Otherwise the
        // strip shows raw negatives for the whole length of the roll analysis.
        if (!CanChooseRenderWorkflow) foreach (RollFrame f in Frames) InvalidatePositiveThumbnail(f);
        StatusText = IsPositiveFilm
            ? Loc.T("正片校准（当前帧）完成，正在分析整卷 …")
            : Loc.T("去色罩（当前帧）完成，正在分析整卷 …");

        // ── Stage 2: pool the whole roll ───────────────────────────────────────────────────
        List<RollFrame> frames = Frames.ToList();
        if (frames.Count <= 1)
        {
            if (warmPreviews) _thumbnails.IsRollWarm = true;
            FinishAutoInvert(cts);
            return;
        }

        // Everything on screen is now one frame's answer standing in for the roll. Say so, and
        // let the notice be dismissed — a user who already knows should not have to keep reading
        // it. Raised here rather than at the top of the method because a single-frame roll (the
        // early return above) never has a provisional stage to warn about.
        RollAnalysisPending = true;

        try
        {
            // Vote once per source crop. Copies share its decoded pixels, while each
            // thumbnail uses the copy's own framing and grade.
            int start = Math.Max(0, CurrentFrame is { } cur ? frames.IndexOf(cur) : 0);
            var order = new List<(int RollIndex, string Path,
                (double X, double Y, double W, double H)? Pre, RollFrame Frame, string Key)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var thumbnailTargets = warmPreviews ? new Dictionary<string, List<RollFrame>>(StringComparer.OrdinalIgnoreCase) : null;
            var analysisSources = new SourceSnapshot(frames.Select(f => f.Path)
                .Concat(_calRgbPaths ?? Array.Empty<string>())
                .Concat(_lccSourcePath is { } lccPath ? new[] { lccPath } : Array.Empty<string>()));
            for (int i = 0; i < frames.Count; i++)
            {
                int rollIndex = (start + i) % frames.Count;
                RollFrame f = frames[rollIndex];
                var pre = SplitCropOf(f);
                string key = PreviewKey(f.Path, pre);
                if (seen.Add(key)) order.Add((rollIndex, f.Path, pre, f, key));
                if (thumbnailTargets is not null)
                {
                    if (!thumbnailTargets.TryGetValue(key, out var targets)) thumbnailTargets[key] = targets = [];
                    targets.Add(f);
                }
            }

            // Decode completion order is deliberately NOT analysis order. The old concurrent
            // append made the medoid's RepresentativeFrame mean "the Nth task to finish", not
            // the film-strip frame, and made exact tie breaks depend on scheduling. Collect with
            // identity, then restore roll order after the parallel pass.
            var completed = new List<(int RollIndex, ImageBuffer Mask, ImageBuffer Value,
                ImageBuffer BaseMask, ImageBuffer BaseValue)>();
            var gate = new object();
            int done = 0;
            // Frames whose decode threw, and what the last one said. They do not vote, but they
            // must not vanish either — see the catch below.
            int failed = 0;
            string? failReason = null;
            ReportRollAnalysisProgress(cts, Loc.F($"整卷分析 0/{order.Count} …"));
            var pipelineVersion = _colorPipelineVersion;
            var inputAssumption = _tiffInputAssumption;
            var batches = DecodeBatchPlan.Create(order, item => item.Path);
            await Parallel.ForEachAsync(batches, new ParallelOptions
            {
                CancellationToken = ct,
                // The shared pass replaces two sets of in-flight preview requests. Keep
                // its analysis and thumbnail buffers bounded while the decode gate weighs RAWs.
                MaxDegreeOfParallelism = Math.Min(ImageIo.PreviewWorkers, warmPreviews
                    ? Math.Min(Math.Max(1, Memory.Limits.RollWarmWorkers), 2 * AnalysisWorkers) : AnalysisWorkers),
            }, async (batch, token) =>
            {
                PreviewCache.Entry[]? batchEntries = null;
                if (batch.Length > 1)
                {
                    try { batchEntries = await PreviewBatchAsync(batch[0].Path, batch.Select(item => item.Pre).ToArray(),
                        pipelineVersion, inputAssumption).WaitAsync(token); }
                    catch (OperationCanceledException) { throw; }
                    catch { /* Preserve per-frame error handling below. */ }
                }
                for (int j = 0; j < batch.Length; j++)
                {
                    token.ThrowIfCancellationRequested();
                    var (rollIndex, path, pre, frame, key) = batch[j];
                    WorkingFrame working;
                    try { working = (batchEntries is not null ? batchEntries[j] : await PreviewAsync(path, pre, pipelineVersion, inputAssumption).WaitAsync(token)).Working; }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        // Undecodable frame → it does not vote. It is COUNTED, though, and the roll
                        // is told at the end. This used to be a bare swallow, and on an 8 GB machine
                        // splitting a Flextight strip it swallowed OutOfMemoryException: a split
                        // scan's cells each decode the whole file (2.3 GB of float for a 190 MP
                        // strip) and run PreviewWorkers wide, so some cells failed to allocate and
                        // silently dropped out. The roll then took wb_high from whichever cells
                        // survived — a different answer on every import, and no hint that the vote
                        // was short. The pooled result is still the best available; the silence was
                        // the bug.
                        Interlocked.Increment(ref failed);
                        failReason = ex is OutOfMemoryException ? Loc.T("内存不足") : ex.Message;
                        ReportRollAnalysisProgress(cts, Loc.F($"整卷分析 {Interlocked.Increment(ref done)}/{order.Count} …"));
                        continue;
                    }

                    if (thumbnailTargets is not null)
                    {
                        await _thumbnails.PublishWarmThumbnailsAsync(working, thumbnailTargets[key], pre, token);
                        token.ThrowIfCancellationRequested();
                        RenderTrace.Count("import.analysis.preview-reused");
                    }
                    ImageBuffer raw = Resample.Box(working.Pixels, AnalysisMaxEdge);

                    // Restrict to the KEPT PICTURE before measuring anything — the same rule
                    // AutoRegion states for the single-frame path. What PreviewAsync returns is the
                    // whole file (single-frame scans get no region decode, so `pre` is null), and a
                    // scan's black surround and film edges are denser than any real tone: leaving
                    // them in hands D_max the border instead of the scene's highlight, and drags the
                    // roll's D-max reduction with it. On a region decode the buffer is already the
                    // margin box, so the frame's own rect is relative to that box, not to the file.
                    // Un-oriented throughout: this is the raw sampling domain, before the geometry
                    // stage, which is the same domain AutoRegion works in.
                    var stored = UnorientRect(frame.Params.CropRect, frame.Params);
                    var crop = pre is { } box && stored is { } inner ? Relative(inner, box) : stored;
                    if (crop is { } c && (c.W >= 0.999 && c.H >= 0.999)) crop = null;

                    // Same two-buffer contract the single-frame path uses: masks key off the RAW
                    // luma (where the board cut is calibrated), values come from the Stage-1
                    // (decoupled) domain the inversion actually divides.
                    //
                    // Stage 1 runs on the FULL buffer and the crop is applied AFTER, exactly as
                    // AutoRegionStage1 does: vignette correction is radial about the frame centre, so
                    // correcting an already-cropped buffer would centre the falloff on the wrong point.
                    ImageBuffer? dec = Stage1Source(raw);
                    ImageBuffer val = ReferenceEquals(dec, raw) || dec is null ? raw : dec;

                    // The UNCROPPED buffer is kept alongside the cropped one, because t_base is the
                    // one measurement that must NOT see the crop.
                    //
                    // Every other statistic here wants the kept picture: D-max and the highlight pick
                    // are about the scene, so the border must go. The film base is the opposite — it
                    // is bare rebate at the frame's edge, which is exactly what a crop removes. Stage
                    // 1 measures the whole frame and finds it; stage 2 was cropping first, so the
                    // sliver estimator had nothing left to find and fell through to the bright-tail
                    // fallback, which reports picture highlights instead. That is why a roll opened
                    // with a correct base drifted the moment the roll-wide pass finished, and why
                    // re-running it on one frame could not recover: measured on 图像 001a, a 2% crop
                    // cut the sliver's vote count from 7/8 frames to 3/8 and a 5% crop to 0/8, at
                    // which point t_base jumped from (0.397, 0.272, 0.155) to the tail's answer.
                    ImageBuffer baseMask = raw;
                    ImageBuffer baseValue = val;

                    if (crop is { } cc)
                    {
                        bool shared = ReferenceEquals(val, raw);
                        raw = Geometry.ApplyCrop(raw, cc);
                        val = shared ? raw : Geometry.ApplyCrop(val, cc);
                    }
                    lock (gate)
                    {
                        completed.Add((rollIndex, raw, val, baseMask, baseValue));
                    }
                    ReportRollAnalysisProgress(cts, Loc.F($"整卷分析 {Interlocked.Increment(ref done)}/{order.Count} …"));
                }
            });
            ReportRollAnalysisProgress(cts, "");
            ct.ThrowIfCancellationRequested();
            if (warmPreviews)
            {
                _thumbnails.IsRollWarm = true;
                MarkSheetDirty();
            }
            completed.Sort((a, b) => a.RollIndex.CompareTo(b.RollIndex));
            var masks = new List<ImageBuffer>(completed.Count);
            var values = new List<ImageBuffer>(completed.Count);
            // Uncropped mask/value counterparts for the film-base estimators only. Path A needs
            // raw luma for board rejection but post-decouple values for the actual base colour.
            var baseMasks = new List<ImageBuffer>(completed.Count);
            var baseValues = new List<ImageBuffer>(completed.Count);
            var sourceRollIndices = new List<int>(completed.Count);
            foreach (var item in completed)
            {
                sourceRollIndices.Add(item.RollIndex);
                masks.Add(item.Mask); values.Add(item.Value);
                baseMasks.Add(item.BaseMask); baseValues.Add(item.BaseValue);
            }
            if (masks.Count == 0)
            {
                // Nothing voted at all: stage 1's single-frame answer stays, and the user is told
                // why the roll pass had nothing to add rather than shown a completed-looking
                // status line over a provisional result.
                RollAnalysisPending = false;
                StatusText = failed > 0
                    ? Loc.F($"整卷分析未完成：{failed} 帧解码失败（{failReason}），保留当前帧的结果")
                    : Loc.T("整卷分析未完成：没有可用的帧，保留当前帧的结果");
                RestartThumbnails();
                return;
            }


            bool sameDomain = masks.Count == values.Count
                              && !masks.Where((m, i) => !ReferenceEquals(m, values[i])).Any();
            IReadOnlyList<ImageBuffer>? valueList = sameDomain ? null : values;

            // t_base is measured on the UNCROPPED frames — the base lives in the margin a crop
            // removes, so cropping first is what made this diverge from stage 1. Everything after
            // it (wb_high, D-max, the endpoints) still uses the cropped buffers, because those
            // are measurements of the SCENE and the border would corrupt them.
            IReadOnlyList<ImageBuffer> baseMaskList =
                baseMasks.Count == masks.Count ? baseMasks : masks;
            IReadOnlyList<ImageBuffer> baseValueBuffers =
                baseValues.Count == baseMaskList.Count ? baseValues : baseMaskList;
            bool sameBaseDomain = baseMaskList.Count == baseValueBuffers.Count
                               && !baseMaskList.Where((m, i) => !ReferenceEquals(m, baseValueBuffers[i])).Any();
            IReadOnlyList<ImageBuffer>? baseValueList = sameBaseDomain ? null : baseValueBuffers;

            FilmBaseEstimate baseEstimate = await Task.Run(
                () => FilmBase.EstimateTBaseFromRollDetailed(
                    baseMaskList, cut, baseValueList, allowNeutralCarrier: Monochrome || IsPositiveFilm), ct);
            // A detector can only judge frames it received. If decoding dropped part of the roll,
            // its internal agreement remains real but is less representative of the requested
            // roll. Report the attempted denominator and apply a smooth missingness penalty;
            // otherwise six perfect survivors out of thirty-six failures could still claim high
            // roll confidence. Square root is deliberately gentler than a linear penalty: a few
            // corrupt files do not erase strong physical evidence from the rest.
            double decodeReliability = Math.Sqrt(baseMaskList.Count / (double)order.Count);
            if (failed > 0)
                baseEstimate = baseEstimate with
                {
                    Confidence = Math.Max(0.05, baseEstimate.Confidence * decodeReliability),
                    TotalFrames = order.Count,
                };
            double[] rollBase = baseEstimate.TBase;
            bool whiteFromPerforations = false;
            // A POSITIVE's white reference is the light through the clear PERFORATIONS, which is
            // the lamp itself: no dye sits in the hole, so every frame of the roll saw the same
            // white through the same holes. That is why it is measured on the UNCROPPED buffers
            // (baseValueBuffers) — a 3:2 crop removes the holes, exactly as it removes the margin
            // a negative's base lives in. It also stops the answer depending on picture content:
            // a white wall or a specular highlight is not a colour reference, and it changes from
            // frame to frame.
            //
            // When no frame shows a perforation pair (a cropped scan, or a holder that hid the
            // edges) this falls back to the picture's own bright end — the previous behaviour —
            // pooled across the CROPPED buffers the scene endpoints use.
            if (IsPositiveFilm)
            {
                if (FilmBase.EstimateWhiteEndFromPerforations(baseValueBuffers) is { } holeWhite)
                {
                    rollBase = holeWhite;
                    whiteFromPerforations = true;
                }
                else
                {
                    var pictures = values.Count > 0 ? (IReadOnlyList<ImageBuffer>)values : masks;
                    if (FilmBase.EstimatePositiveWhiteEndFromRoll(pictures) is { } rollWhite)
                        rollBase = rollWhite;
                }
            }

            // 估计器传**片基**做参考，让它们在「相对片基」的密度上工作——那正是反相消费的量：
            // 跨度 = D_max − D_min，颜色平衡是三通道跨度之比（DensityEndpoints.FromMeasured）。
            // 选帧、抬升都只在跨度上才成立；传中性参考得到的是绝对密度，每通道各带一个 D_min，
            // 抬升 k 倍后跨度多出 (k−1)·D_min——这是片基色的逐通道偏置，整卷因此偏红
            // （实测诺日士1089：k=1.549，跨度 R/G 从 0.866 掉到 0.767）。
            // 写回 DMaxPerChannel 时再加回 D_min，两端仍然是同一基准的绝对密度——
            // 早先「传 rollBase 会让两端基准不一致」的问题，出在没加回，不在传什么。
            double[] dMin = TBaseToDensity(rollBase);
            // The physical black reference: the unexposed film inside the perforation band. Same
            // uncropped Stage-1 buffers as the white end, so both live in the domain the inversion
            // uses. Null when no frame had a trustworthy edge (a cropped scan, a clear/negative
            // edge, or an edge lifted by stray light); the scene detector decides then.
            double[]? edgeBlackSpan = IsPositiveFilm
                ? FilmBase.EstimateBlackSpanFromPerforations(baseValueBuffers)
                : null;
            bool blackFromPerforations = edgeBlackSpan is not null;
            double[] AbsoluteFrom(double[] span) => AddDMin(span, dMin);

            double[]? rollWbHigh = null;
            try
            {
                rollWbHigh = AbsoluteFrom(await Task.Run(
                    () => FilmBase.AutoWbHighFromRoll(
                        masks, rollBase, cut, valueList,
                        edgeInset: IsPositiveFilm && AutoCrop is null
                            ? FilmBase.WideBorderInsetForMeasurement : FilmBase.TightBorderInsetForMeasurement), ct));
            }
            catch (OperationCanceledException) { throw; }
            catch { /* no usable highlight across the roll — keep the current-frame solve */ }

            // Roll-wide highlight endpoints. Masked with the same two cuts the t_base estimator
            // uses: an opaque film-edge line would inflate the channels unequally and show up as
            // a colour cast.
            HighlightEndpointEstimate? highlightEstimate = await Task.Run(
                () => FilmBase.DetectDMaxPerChannelResolvingBorderInset(
                    values, rollBase, 90.0, masks, cut,
                    protectIndependentChannelExtrema: HighlightEndpointPolicy.Resolve(
                        HighlightEndpointPolicy.DomainOf(_decoupleMatrix, IsPositiveFilm), IsPositiveFilm),
                    positiveFilm: IsPositiveFilm && AutoCrop is null), ct);
            if (highlightEstimate is { } indexedHighlight
                && indexedHighlight.RepresentativeFrame >= 0
                && indexedHighlight.RepresentativeFrame < sourceRollIndices.Count)
                highlightEstimate = indexedHighlight with
                {
                    RepresentativeFrame = sourceRollIndices[indexedHighlight.RepresentativeFrame],
                };
            if (failed > 0 && highlightEstimate is { } decodedHighlight)
                highlightEstimate = decodedHighlight with
                {
                    Confidence = Math.Max(0.05,
                        decodedHighlight.Confidence * decodeReliability),
                    TotalFrames = order.Count,
                };
            double[]? rollDMaxPerCh = highlightEstimate is null
                ? null
                : AbsoluteFrom(highlightEstimate.Density);

            ct.ThrowIfCancellationRequested();
            analysisSources.RequireCurrent();
            CalibrationSources.RequireCurrent(BuildParams());

        if (!CanMutateCalibration()) return;
            _suppressRender = true;
            try
            {
                // 片基的绝对密度就是黑端本身。
                DMinPerChannel = dMin;

                // The highlight endpoint, from whichever measurement is available. Both estimators
                // return the same quantity — three densities against the base, made absolute
                // above — so there is nothing to reconcile and no second field left to contradict
                // them. The per-channel D-max detector is preferred: it picks the frame the roll
                // agrees on, where AutoWbHighFromRoll takes the single densest frame's highlight.
                double[]? rollHighlight = rollDMaxPerCh ?? rollWbHigh;
                // The physical black reference wins when the perforation band provided one: the
                // unexposed edge IS D_max, while the scene detector can be dragged by frame gaps
                // and the black surround. edgeBlackSpan is relative to the white end, the same
                // unit rollDMaxPerCh already is.
                if (IsPositiveFilm && edgeBlackSpan is not null)
                    rollHighlight = AddDMin(edgeBlackSpan, dMin);
                if (rollHighlight is not null)
                    // 正片没有色罩：颜色只由白端（透明片基）承担，黑端只定深度。见
                    // DensityEndpoints.SharedSpanEndpoints —— 逐个通道的反差会把片边/染料
                    // 的差异当成色偏，实测能整张偏蓝。
                    DMaxPerChannel = DensityEndpoints.SharedSpanEndpoints(rollHighlight, dMin, IsPositiveFilm);
                // The detector's endpoints ARE the placement — both the channels' relative spans
                // (the colour balance) and where the picture sits.
                // Levels stay neutral — the display rendering has already placed both ends; see
                // the note in AutoInvertRollAsync's stage 1.
                if (!CanChooseRenderWorkflow) { Black = 0.0; White = 0.0; }
            }
            finally { _suppressRender = false; }

            // Same plausibility check the single-frame path applies — the roll-pooled base is no
            // more guaranteed to be a real film base than a single frame's, and reporting it as a
            // plain measurement here would silently overwrite the warning stage 1 just raised.
            UpdateCalibrationConfidence(baseEstimate, highlightEstimate, rollDMaxPerCh is null && rollWbHigh is not null);
            // Say which reference the white end actually came from. UpdateCalibrationConfidence
            // describes the negative-base estimator's evidence, which is not what measured this
            // roll once the perforation path answered; replacing the line (rather than appending)
            // keeps it from claiming "lamp board" for a hole measurement.
            if (IsPositiveFilm)
                FilmBaseText = whiteFromPerforations
                    ? Loc.T("白端：齿孔透光（整卷）")
                    : FilmBaseText + Loc.T(" · 齿孔未检出（画面高光）");
            if (IsPositiveFilm)
                HighlightConfidenceText = blackFromPerforations
                    ? Loc.T("黑端：片边未曝光黑（整卷）")
                    : HighlightConfidenceText + Loc.T(" · 片边黑未检出（画面暗部）");
            ApplyAutoChainToRoll();
            FinishAutoInvert(cts, masks.Count, failed, failReason);
        }
        // Both failure paths clear the notice as well as the progress line. A cancelled or failed
        // analysis is exactly the case where "正在分析" must stop being displayed: the roll is
        // staying on stage 1's provisional numbers, and a notice promising a result that is no
        // longer coming would sit there for the rest of the session.
        catch (OperationCanceledException)
        {
            ReportRollAnalysisProgress(cts, "");
            RollAnalysisPending = false;
            if (ReferenceEquals(_autoInvertCts, cts)) _autoInvertCts = null;
        }
        catch (Exception ex)
        {
            ReportRollAnalysisProgress(cts, "");
            RollAnalysisPending = false;
            StatusText = Loc.T("整卷分析去色罩失败：") + ex.Message;
            RestartThumbnails();
        }
    }

    /// <summary>The in-flight <see cref="AutoInvertRollAsync"/>, if any — cancelled by
    /// <see cref="CancelRollAnalysis"/> when the roll is replaced.</summary>
    private CancellationTokenSource? _autoInvertCts;

    /// <summary>
    /// Stop a roll-wide analysis that belongs to the roll being LEFT. Its stage 2 finishes on the
    /// live controls and then broadcasts to <see cref="Frames"/> — whatever roll those happen to
    /// be by then. Nothing cancelled it on a roll switch (only the next analysis did), so the
    /// import-time pass of the previous roll could land its pooled base and endpoints on a roll
    /// opened seconds later, and dirty it.
    /// </summary>
    private void CancelRollAnalysis()
    {
        CancelAutoCrop();
        _frameAutoBatch?.Cancel();
        _autoInvertCts?.Cancel();
        _autoInvertCts = null;
        _rollProgressOwner = null;
        RollAnalysisProgress = "";
        ThumbnailProgress = "";
        WarmupProgress = "";
        RollAnalysisPending = false;
    }

    /// <summary>
    /// Push the four auto-chain parameters onto EVERY frame.
    ///
    /// Without this the chain would only ever reach the frame that happens to be selected: the
    /// sliders are committed to <c>CurrentFrame.Params</c> on frame switch, so frames 2..N would
    /// keep pipeline defaults and the roll would come out inconsistent. t_base was already being
    /// distributed this way by <see cref="AutoFilmBaseFromRoll"/>; the other three were not, which
    /// was a straightforward bug.
    ///
    /// Only the four values the chain sets are written. Anything else a frame carries — crop,
    /// rotation, per-frame Stage-2 grading — is left alone.
    /// </summary>
    private void ApplyAutoChainToRoll()
    {
        if (CanChooseRenderWorkflow)
        {
            if (!CanMutateCalibration()) return;
            var baseline = _rollCalibration.Baseline.Clone();
            baseline.TBase = TBaseArr();
            baseline.DMinPerChannel = DMinPerChannel;
            baseline.DMaxPerChannel = DMaxPerChannel;
            SetBaseline(baseline, "roll_auto");
            if (IsCurrentFrameCalibrationOverridden && _currentCalibrationOverride is { } rescue)
            {
                _suppressRender = true;
                try
                {
                    DMinPerChannel = rescue.Calibration.DMinPerChannel;
                    DMaxPerChannel = rescue.Calibration.DMaxPerChannel;
                }
                finally { _suppressRender = false; }
            }
            MarkRollDirty();
            return;
        }
        double[] tb = TBaseArr(), dmc = DMaxPerChannel, dmn = DMinPerChannel;
        double black = WbMath.BlackSliderToPoint(Black), white = WbMath.WhiteSliderToPoint(White);
        foreach (RollFrame f in Frames)
        {
            f.Params.TBase = (double[])tb.Clone();
            // Roll-uniform: the endpoints were measured across the roll, so a single flat-lit
            // frame is not normalised on its own.
            f.Params.DMaxPerChannel = (double[])dmc.Clone();
            f.Params.DMinPerChannel = (double[])dmn.Clone();
            f.Params.BlackPoint = black;
            f.Params.WhitePoint = white;
        }
        // The current frame's params are rebuilt from the sliders on switch anyway, but the loop
        // above has just overwritten them with the same values, so nothing is lost either way —
        // including when CommitLiveParams declines because a frame switch is still in flight, in
        // which case the loop's direct write is already the whole answer for that frame.
        CommitLiveParams(CurrentFrame);

        // The loop above mutated every OTHER frame's params directly, and nothing else notices
        // that: autosave is driven by the slider bindings, which only fire for the frame on
        // screen. Without this the broadcast lives in memory and dies with the session — the
        // saved .ncproj keeps whatever the other frames had before, so reopening the roll shows
        // it un-broadcast and the button looks like it did nothing.
        MarkRollDirty();
    }

    private void UpdateCalibrationConfidence(
        FilmBaseEstimate baseEstimate,
        HighlightEndpointEstimate? highlightEstimate,
        bool usedFallbackHighlight,
        bool? monochromeOverride = null)
    {
        _calibrationDiagnosticsRollWide = true;
        _rollBaseCalibration = baseEstimate;
        bool isMonochrome = monochromeOverride ?? Monochrome;
        static string Confidence(double value) => value >= 0.75 ? Loc.T("可靠")
            : value >= 0.50 ? Loc.T("参考") : Loc.T("需确认");
        FilmBaseText = baseEstimate.Evidence switch
        {
            FilmBaseEvidence.PhysicalMode =>
                IsPositiveFilm
                    ? Loc.F($"白端：{Confidence(baseEstimate.Confidence)} · 灯板透光")
                    : isMonochrome
                        ? Loc.F($"片基：{Confidence(baseEstimate.Confidence)} · 灯板片基")
                        : Loc.F($"片基：{Confidence(baseEstimate.Confidence)} · 灯板色罩"),
            FilmBaseEvidence.PhysicalEdgeSliver =>
                IsPositiveFilm
                    ? Loc.F($"白端：{Confidence(baseEstimate.Confidence)} · 边缘透光")
                    : Loc.F($"片基：{Confidence(baseEstimate.Confidence)} · 边缘片基"),
            _ =>
                IsPositiveFilm
                    ? Loc.T("⚠ 白端：需确认 · 内容推断，建议白端采样")
                    : Loc.T("⚠ 片基：需确认 · 内容推断，建议片基采样"),
        };

        UpdateHighlightConfidence(highlightEstimate, usedFallbackHighlight);
    }

    private void UpdateHighlightConfidence(
        HighlightEndpointEstimate? highlightEstimate,
        bool usedFallback,
        bool rollWide = true)
    {
        _rollHighlightCalibration = highlightEstimate;
        _rollUsedFallbackHighlight = usedFallback;
        static string Confidence(double value) => value >= 0.75 ? Loc.T("可靠")
            : value >= 0.50 ? Loc.T("参考") : Loc.T("需确认");

        if (highlightEstimate is { } high)
        {
            if (!rollWide)
            {
                // A normal single-frame solve has no useful confidence story beyond "it found a
                // highlight", which the completion status already says. Surface only conditions
                // the user can act on instead of leaving permanent method/provenance chatter.
                HighlightConfidenceText = high.ClippingRisk || high.QuantizationRisk
                    ? (IsPositiveFilm ? Loc.T("⚠ 黑端接近裁切或量化边界，建议人工检查") : Loc.T("⚠ 高光接近裁切或量化边界，建议人工检查"))
                    : "";
            }
            else
            {
                string warning = high.ClippingRisk || high.QuantizationRisk
                    ? Loc.T(" · 建议人工检查")
                    : "";
                HighlightConfidenceText = IsPositiveFilm
                    ? Loc.F($"黑端：{Confidence(high.Confidence)} · 多帧场景暗部{warning}")
                    : Loc.F($"高光：{Confidence(high.Confidence)} · 多帧场景高光{warning}");
            }
        }
        else if (usedFallback)
        {
            HighlightConfidenceText = rollWide
                ? (IsPositiveFilm ? Loc.T("⚠ 黑端：需确认 · 使用了备用估计，建议黑端采样") : Loc.T("⚠ 高光：需确认 · 使用了备用估计，建议高光采样"))
                : Loc.T("⚠ 依据较弱，建议人工检查或手动采样");
        }
        else
        {
            HighlightConfidenceText = IsPositiveFilm
                ? Loc.T("⚠ 黑端：未获得可靠估计，建议黑端采样")
                : Loc.T("⚠ 高光：未获得可靠估计，建议高光采样");
        }
    }

    private void FinishAutoInvert(CancellationTokenSource owner, int voted = 1, int failed = 0,
                                  string? failReason = null)
    {
        _legacyCalibration = false;
        NeedsRecalibration = false;
        if (ReferenceEquals(_autoInvertCts, owner)) _autoInvertCts = null;
        // The roll-wide numbers are in: what is on screen is no longer provisional.
        RollAnalysisPending = false;
        // A short vote is reported as such. The numbers are still applied — they are the best
        // the roll could give — but "N 帧参与" alone read as complete when cells had been dropped.
        string voteText = failed > 0
            ? Loc.F($"{voted} 帧参与，{failed} 帧解码失败：{failReason}")
            : Loc.F($"{voted} 帧参与");
        StatusText = (IsPositiveFilm
            ? Loc.F($"正片整卷校准完成（{voteText}）· 白端 {DMinR:F3}, {DMinG:F3}, {DMinB:F3} · 黑端 {DMaxR:F3}, {DMaxG:F3}, {DMaxB:F3}")
            : Loc.F($"整卷去色罩完成（{voteText}）· 黑端（片基密度）{DMinR:F3}, {DMinG:F3}, {DMinB:F3} · 亮端 {DMaxR:F3}, {DMaxG:F3}, {DMaxB:F3}"))
                   + (string.IsNullOrEmpty(FilmBaseText) ? "" : " · " + FilmBaseText)
                   + (string.IsNullOrEmpty(HighlightConfidenceText) ? "" : " · " + HighlightConfidenceText);
        ScheduleRender();
        // Hide provisional positives while the final roll calibration is rendered.
        if (!CanChooseRenderWorkflow) foreach (RollFrame f in Frames) InvalidatePositiveThumbnail(f);
        RestartThumbnails();
    }

    /// <summary>
    /// The crop that isolates the kept picture inside <see cref="_previewLinear"/>.
    ///
    /// On a split frame the buffer is the margin box, so the frame sits at
    /// <see cref="_previewFrameRect"/> within it — the stored rect describes the whole scan and
    /// would select a sliver, skewing every auto-detection on a split scan. NOT oriented: the
    /// callers work in the raw sampling domain, before the geometry stage.
    /// </summary>
    private (double X, double Y, double W, double H)? AutoCrop
        => _previewMargin is not null ? _previewFrameRect
            : UnorientRect(_cropRect, new FrameParams { QuarterTurns = _quarterTurns, FlipH = _flipH, FlipV = _flipV });

    /// <summary>The RAW preview restricted to the current crop (else the whole frame) — auto-detections
    /// analyse only the kept picture so sprockets / film edges / borders don't skew D-max or WB.
    /// This is the MASK domain; for measured values use <see cref="AutoRegionStage1"/>.</summary>
    private ImageBuffer? AutoRegion()
        => _previewLinear is { } prev && AutoCrop is { } c ? Geometry.ApplyCrop(prev, c) : _previewLinear;

    /// <summary>The same region in the Stage-1 sampling domain (decoupled under Path A). The
    /// photometric chain runs on the FULL preview before cropping — vignette is radial about the
    /// frame centre, so correcting a crop in isolation would centre the falloff on the wrong point.</summary>
    private ImageBuffer? AutoRegionStage1()
    {
        if (Stage1Source(_previewLinear) is not { } s) return null;
        return AutoCrop is { } c ? Geometry.ApplyCrop(s, c) : s;
    }

    /// <summary>
    /// Whether the last <see cref="AutoDetectDMax"/> actually solved the highlight end.
    ///
    /// A field rather than a return value because <see cref="AutoDetectDMax"/> is also a command
    /// bound straight to a button, and because the caller that needs the answer —
    /// <see cref="AutoInvertCurrentFrame"/> — reads it several steps later, after other steps have
    /// rewritten StatusText. Inspecting the status text instead would tie control flow to a
    /// translated string.
    /// </summary>
    private bool _lastHighlightMeasured;

    /// <summary>Auto-detect D-max = 99.9th density percentile of the T_norm (T / t_base) frame.</summary>
    public void AutoDetectDMax() { if (CanMutateCalibration()) AutoDetectDMax(AutoBoardCut()); }

    /// <summary>Highlight solve with an already-resolved board cut. A null value here is a real
    /// "no board detected" result, not a request to measure again; this distinction lets the
    /// automatic single-frame and roll chains reuse their full-resolution board pass.</summary>
    private void AutoDetectDMax(double? cut)
    {
        if (IsPositiveFilm) return;
        _blackEndFromPerforations = false;
        ImageBuffer? src = AutoRegionStage1();
        if (src is null) return;
        // 估计器按当前黑端归一化（参考 = 10^−D_min），在跨度上测量，结果加回 D_min——见下。
        //
        // Masked on the RAW region: both valleys are calibrated on raw luma. Without this the
        // light board and — far more damaging — the opaque blocking card sit inside the
        // percentile, and the card, being denser than any exposed area, simply becomes D-max.
        ImageBuffer? mask = AutoRegion();
        // BOTH ends, not just the scalar.
        //
        // The scalar is the output RANGE — where white lands. The white END is the per-channel
        // endpoint set, and the inversion divides by it. Setting only the scalar therefore
        // calibrates the black end (t_base) and leaves the white end wherever it happened to be:
        // on a fresh roll that is the neutral default, so the roll inverts through endpoints that
        // were never measured. Measured on 图像 001a that put the midtone red/blue ratio at 0.529
        // against 1.174 once the endpoints were measured — the picture was visibly wrong, and no
        // amount of re-running 单张 could fix it because 单张 was the thing not measuring them.
        // Same TWO estimators, in the same order, as the roll pass's `rollDMaxPerCh ?? rollWbHigh`.
        //
        // The per-channel detector is preferred but it can decline — it returns null when no frame
        // yielded a usable triplet, e.g. every kept pixel hit the density ceiling or the keep mask
        // left nothing. The roll pass has a second estimator behind it for exactly that case; this
        // path had none, so a decline left the highlight endpoint at whatever it happened to hold
        // — the neutral default on a fresh roll — while the status line below still printed those
        // stale numbers as though they had just been measured. That is the "单张没把高光段测上"
        // gap: not a wrong measurement but a missing one, reported as success.
        // Measured against the CURRENT black end, the same way the roll chain measures against
        // the roll base: the estimators then work on spans, which is what the no-clip lift has
        // to preserve, and D_min is added back so the endpoint stays absolute. See the roll
        // chain's stage 2 for the cast that measuring absolute densities produced.
        double[] dMin = DMinPerChannel;
        // The physical black reference, measured on the UNCROPPED preview: a 3:2 crop removes the
        // perforation band. Failure is allowed and means the scene estimator below decides.
        ImageBuffer full = Stage1Source(_previewLinear) ?? _previewLinear!;
        double[]? edgeBlackSpan = IsPositiveFilm
            ? FilmBase.EstimateBlackSpanFromPerforations(new[] { full })
            : null;
        bool blackFromPerforations = edgeBlackSpan is not null;
        _blackEndFromPerforations = blackFromPerforations;
        _calibrationDiagnosticsRollWide = false;
        var (highlight, highlightEstimate) = EstimateFrameHighlight(mask, src, dMin, cut,
            HighlightEndpointPolicy.DomainOf(_decoupleMatrix, IsPositiveFilm),
            positiveWithBorder: IsPositiveFilm && AutoCrop is null);

        // The unexposed edge wins when it is valid: it is the film's true D_max, while the scene
        // solve can be dragged by frame gaps and the black surround. Same relative-density unit
        // as the scene answer, so SharedSpanEndpoints below handles both unchanged.
        if (edgeBlackSpan is not null) highlight = edgeBlackSpan;

        if (highlight is not null)
            DMaxPerChannel = DensityEndpoints.SharedSpanEndpoints(AddDMin(highlight, dMin), dMin, IsPositiveFilm);
        _lastHighlightMeasured = highlight is not null;
        UpdateHighlightConfidence(
            highlightEstimate,
            usedFallback: highlightEstimate is null && highlight is not null,
            rollWide: false);

        StatusText = highlight is not null
            ? (IsPositiveFilm
                ? Loc.F($"自动暗部 → 黑端 {DMaxLevel:F3}（逐通道 {DMaxR:F3} / {DMaxG:F3} / {DMaxB:F3}）")
                  + (blackFromPerforations ? Loc.T(" · 片边未曝光黑") : Loc.T(" · 画面暗部"))
                : Loc.F($"自动高光 → 亮端 {DMaxLevel:F3}（逐通道 {DMaxR:F3} / {DMaxG:F3} / {DMaxB:F3}）"))
            : (IsPositiveFilm
                ? Loc.T("⚠ 这一帧测不到暗部——黑端保持原值，请用【黑端采样】手动标定或改用【自动整卷（正片）】")
                : Loc.T("⚠ 这一帧测不到高光——亮端保持原值，请用【高光采样】手动标定或改用【自动（整卷）】"));
    }

    internal static (double[]? Span, HighlightEndpointEstimate? Estimate) EstimateFrameHighlight(
        ImageBuffer? mask, ImageBuffer values, double[] dMin, double? cut, CaptureValueDomain domain, bool positiveWithBorder)
    {
        if (mask is null) return (null, null);
        double[] tBase = TBaseFromDensity(dMin);
        var estimate = FilmBase.DetectDMaxPerChannelResolvingBorderInset(
            new[] { values }, tBase, 90.0, new[] { mask }, cut,
            protectIndependentChannelExtrema: HighlightEndpointPolicy.Resolve(domain, positiveWithBorder), positiveFilm: positiveWithBorder);
        if (estimate is not null) return (estimate.Density, estimate);

        try
        {
            return (FilmBase.AutoWbHighFromRoll(new[] { mask }, tBase, cut,
                valueImages: ReferenceEquals(mask, values) ? null : new[] { values },
                edgeInset: positiveWithBorder
                    ? FilmBase.WideBorderInsetForMeasurement : FilmBase.TightBorderInsetForMeasurement), null);
        }
        catch { /* The fallback can reject a frame with no usable highlight. */ return (null, null); }
    }

    /// <summary>
    /// The 自动（单张）button: geometry + the full inversion chain, for the CURRENT frame only.
    ///
    /// Same four photometric steps as <see cref="AutoInvertRollAsync"/>'s stage 1, in the same
    /// order and for the same reasons (see that method's remarks — t_base must precede
    /// everything, levels must come last).
    ///
    /// Deliberately does NOT touch the other frames. That is the whole distinction from the
    /// roll button: this one is the escape hatch for the frame the roll-wide solve got wrong —
    /// a lone tungsten interior, a frame shot on a different light source — so writing its
    /// result outward would defeat its purpose.
    /// </summary>
    public void AutoInvertCurrentFrame()
    {
        if (!CanMutateCalibration()) return;
        if (IsPositiveFilm || _frameAutoBatch is not null) return;
        if (_previewLinear is null) return;

        // The base step mutates the live controls before the highlight step can know whether the
        // frame contains a usable endpoint. Keep the whole operation transactional: a missing
        // highlight must not leave a new black end paired with an old white end, nor silently
        // clear the user's black/white offsets.
        if (CanChooseRenderWorkflow) CommitUndo();
        var before = new SingleFrameAutoSnapshot(
            DMinPerChannel, DMaxPerChannel, Black, White,
            FilmBaseText, HighlightConfidenceText,
            _filmBaseSampled, _calibrationDiagnosticsRollWide,
            _rollBaseCalibration, _rollHighlightCalibration, _rollUsedFallbackHighlight,
            _lastHighlightMeasured);

        bool baseMeasured = false;
        bool highlightMeasured = false;
        bool committed = false;
        _suppressRender = true;
        try
        {
            double? cut = AutoBoardCut();
            committed = SingleFrameAutoTransaction.Run(
                () => baseMeasured = AutoFilmBaseFromRoll(
                    cut, useMode: true, broadcastToRoll: false),
                () =>
                {
                    // Neutral start, for the reasons given in AutoInvertRollAsync: stale levels
                    // would clip the positive the meter reads. These values become real only if
                    // the highlight endpoint is measured too.
                    if (!CanChooseRenderWorkflow) { Black = 0.0; White = 0.0; }
                    AutoDetectDMax(cut);
                    return highlightMeasured = _lastHighlightMeasured;
                },
                () => RestoreSingleFrameAutoSnapshot(before));
        }
        catch (Exception ex)
        {
            StatusText = Loc.T("单张去色罩未应用：") + ex.Message;
            return;
        }
        finally { _suppressRender = false; }

        if (!committed)
        {
            if (baseMeasured && !highlightMeasured)
                StatusText = IsPositiveFilm
                    ? Loc.T("⚠ 单张正片校准未应用：这一帧测不到暗部，已恢复原参数。请用【黑端采样】手动标定或改用【自动整卷（正片）】")
                    : Loc.T("⚠ 单张去色罩未应用：这一帧测不到高光，已恢复原参数。请用【高光采样】手动标定或改用【自动（整卷）】");
            return;
        }

        if (CanChooseRenderWorkflow && CurrentFrame is { } target) SetCurrentRescue(target, "single_frame_auto");
        CommitLiveParams(CurrentFrame);
        MarkRollDirty();

        ScheduleRender();
        if (CanChooseRenderWorkflow) CommitUndo();
        // Only this frame's thumbnail changed — the other frames were untouched.
        if (CurrentFrame is not null) { InvalidatePositiveThumbnail(CurrentFrame); RestartThumbnails(); }
        StatusText = IsPositiveFilm
            ? Loc.F($"单张正片校准完成 · 白端 {DMinR:F3}, {DMinG:F3}, {DMinB:F3} · 黑端 {DMaxR:F3}, {DMaxG:F3}, {DMaxB:F3}")
              + (_whiteEndFromPerforations ? Loc.T(" · 白端取自齿孔透光") : Loc.T(" · 白端取自画面高光"))
              + (_blackEndFromPerforations ? Loc.T(" · 黑端取自片边未曝光黑") : Loc.T(" · 黑端取自画面暗部"))
            : Loc.F($"单张去色罩完成 · 黑端（片基密度）{DMinR:F3}, {DMinG:F3}, {DMinB:F3} · 亮端 {DMaxR:F3}, {DMaxG:F3}, {DMaxB:F3}");
    }

    private sealed record SingleFrameAutoSnapshot(
        double[] DMin, double[] DMax, double Black, double White,
        string FilmBaseText, string HighlightConfidenceText,
        bool FilmBaseSampled, bool CalibrationDiagnosticsRollWide,
        FilmBaseEstimate? RollBaseCalibration,
        HighlightEndpointEstimate? RollHighlightCalibration,
        bool RollUsedFallbackHighlight, bool LastHighlightMeasured);

    private void RestoreSingleFrameAutoSnapshot(SingleFrameAutoSnapshot snapshot)
    {
        DMinPerChannel = snapshot.DMin;
        DMaxPerChannel = snapshot.DMax;
        Black = snapshot.Black;
        White = snapshot.White;
        _filmBaseSampled = snapshot.FilmBaseSampled;
        _calibrationDiagnosticsRollWide = snapshot.CalibrationDiagnosticsRollWide;
        _rollBaseCalibration = snapshot.RollBaseCalibration;
        _rollHighlightCalibration = snapshot.RollHighlightCalibration;
        _rollUsedFallbackHighlight = snapshot.RollUsedFallbackHighlight;
        _lastHighlightMeasured = snapshot.LastHighlightMeasured;
        FilmBaseText = snapshot.FilmBaseText;
        HighlightConfidenceText = snapshot.HighlightConfidenceText;
    }

    /// <summary>
    /// The 自动（整卷）button: re-run the roll-wide auto-inversion on demand.
    ///
    /// Exposed as a button now, against the original note on <see cref="AutoInvertRollAsync"/>
    /// that a chain button would duplicate the individual step buttons. That reasoning held while
    /// the chain was import-only, but it left the automation invisible: the one control that does
    /// the whole job lived in a checkbox in the import dialog, and a user who unticked it, or who
    /// opened an existing roll, had no way back to it short of re-importing.
    ///
    /// It does overwrite wb_high and the levels across the roll, which is why it is a distinct,
    /// explicitly-pressed button rather than something that re-runs on its own.
    /// </summary>
    public Task AutoInvertRollCommandAsync() => _frameAutoBatch is null ? AutoInvertRollAsync() : Task.CompletedTask;

    /// <summary>
    /// A normalised (x,y,w,h) selection turned into half-open pixel bounds on <paramref name="img"/>.
    ///
    /// One definition for every rect sampler. The clamping is fiddly in a way that is easy to get
    /// subtly different when it is written out three times: the origin is clamped so it stays a
    /// valid index, and each far edge is clamped to at least origin+1 so a selection that rounds
    /// to nothing still yields one pixel instead of an empty (or inverted) loop.
    /// </summary>
    private static (int X0, int Y0, int X1, int Y1) PixelBounds(
        ImageBuffer img, (double X, double Y, double W, double H) rect)
    {
        return PixelBounds(img.Width, img.Height, rect);
    }

    private static (int X0, int Y0, int X1, int Y1) PixelBounds(
        int w, int h, (double X, double Y, double W, double H) rect)
    {
        int x0 = Math.Clamp((int)(rect.X * w), 0, w - 1), y0 = Math.Clamp((int)(rect.Y * h), 0, h - 1);
        int x1 = Math.Clamp((int)((rect.X + rect.W) * w), x0 + 1, w);
        int y1 = Math.Clamp((int)((rect.Y + rect.H) * h), y0 + 1, h);
        return (x0, y0, x1, y1);
    }

    // Stage-2 grey-point WB is gone along with the 色偏修正 group it fed. Colour balance is the
    // inversion's white end — one place, in 整卷校准 → 亮端 — and a second set of temp/tint on
    // top of the rendered positive could only mask what the endpoint already said.

    /// <summary>
    /// 自动黑点：自动找出裸露片基并写入暗端——【自动白点】在黑端的对称件。
    ///
    /// 估计器一直存在（自动链的第一步就是它），只是没有按钮，于是两端不对称：亮端有手动+两个
    /// 自动，黑端只有手动。三级回退与自动链完全相同：灯板下的片基峰 → 边缘裸片基窄带 → 亮端
    /// 分位（此时结果不是真片基，会告警）。
    /// </summary>
    public void AutoFilmBase()
    {
        if (!CanMutateCalibration()) return;
        if (IsPositiveFilm) return;
        if (_previewLinear is null) return;
        if (!AutoFilmBaseFromRoll(AutoBoardCut(), useMode: true, broadcastToRoll: false)) return;
        CommitLiveParams(CurrentFrame);
        MarkRollDirty();
        if (CurrentFrame is not null) { InvalidatePositiveThumbnail(CurrentFrame); RestartThumbnails(); }
        ScheduleRender();
    }

    /// <summary>
    /// 最亮点白 (Stage 1, NegativeConvert way): find the frame's brightest neutral scene point and
    /// treat it as pure white → the per-channel HIGHLIGHT ENDPOINT, landing on the 亮端 sliders.
    /// Ports Python's 自动（寻找最亮点并视为纯白）via <see cref="FilmBase.AutoWbHighFromRoll"/>
    /// on the single current frame.
    ///
    /// It writes the endpoint because that is where the inversion reads the white end from. It
    /// previously wrote a separate wb_high multiplier, which the endpoint model had already
    /// stopped consuming — so this button rendered nothing at all.
    /// </summary>
    public void AutoWbHigh()
    {
        if (!CanMutateCalibration()) return;
        if (IsPositiveFilm) return;
        // Two-buffer contract (same as AutoFilmBaseFromRoll): the luma masks — sprocket/light-board
        // cut and dark valley — key off the RAW region, which is where those thresholds are
        // calibrated and where the pipeline builds its own mask; the sampled VALUES come from the
        // decoupled region. Previously this handed the decoupled buffer in as `images`, so the
        // valley ran in an uncalibrated domain, and it never forwarded SprocketThreshold at all —
        // the light-board cut was dead even on rolls with sprockets.
        ImageBuffer? raw = AutoRegion();
        ImageBuffer? val = AutoRegionStage1();
        if (raw is null || val is null) return;

        // 参考取当前黑端换算的片基透射率，与【自动（整卷）】和【自动高光】完全一致：估计器在
        // 跨度上工作，结果加回 D_min 写成绝对密度。三条「自动白端」路径必须同一基准，否则
        // 同一张片子给出不同的亮端。
        //
        // 参考不能是 TBaseArr()：新工程的 TBase 恒为 1,1,1，旧工程会从文件读回非中性值，两者
        // 都不是黑端所在的位置；也不能是中性 1,1,1——那样得到的是绝对密度，抬升系数会把片基色
        // 掺进跨度，见整卷链第二阶段。
        double[] dMin = DMinPerChannel;
        double[] tBase = TBaseFromDensity(dMin);
        IReadOnlyList<ImageBuffer>? values = ReferenceEquals(raw, val) ? null : new[] { val };
        double? cut = AutoBoardCut();

        // 同样的两个估计器、同样的顺序，与 AutoDetectDMax 和整卷链一致：逐通道端点优先，
        // 它弃权时才回退到最浓高光解。此前这里只有后者，于是三条「自动白端」路径在同一张片子
        // 上可能给出两个不同的答案。
        double[]? highlight = null;
        try
        {
            highlight = FilmBase.DetectDMaxPerChannelResolvingBorderInset(
                new[] { val }, tBase, 90.0, new[] { raw }, cut,
                protectIndependentChannelExtrema: HighlightEndpointPolicy.Resolve(
                    HighlightEndpointPolicy.DomainOf(_decoupleMatrix, IsPositiveFilm), IsPositiveFilm),
                positiveFilm: IsPositiveFilm && AutoCrop is null)?.Density;
        }
        catch { /* 逐通道端点弃权——下面的回退还有机会 */ }

        if (highlight is null)
        {
            try
            {
                highlight = FilmBase.AutoWbHighFromRoll(
                    new[] { raw }, tBase, cut, values,
                    edgeInset: IsPositiveFilm && AutoCrop is null
                        ? FilmBase.WideBorderInsetForMeasurement : FilmBase.TightBorderInsetForMeasurement);
            }
            catch (Exception ex)
            {
                StatusText = Loc.T("自动白平衡失败：") + ex.Message;
                return;
            }
        }

        if (highlight is null)
        {
            StatusText = Loc.T("⚠ 这一帧测不到高光——亮端保持原值，请用【高光采样】手动标定或改用【自动（整卷）】");
            return;
        }

        DMaxPerChannel = DensityEndpoints.SharedSpanEndpoints(AddDMin(highlight, dMin), dMin, IsPositiveFilm);
        StatusText = Loc.F($"自动白点 → 亮端 {DMaxLevel:F3}（逐通道 {DMaxR:F3} / {DMaxG:F3} / {DMaxB:F3}）");
    }

    // ── Smart WB (Deep-WB net → affine wb_high/wb_offset) ───────────────────────
    //
    // One shared session for the process: loading net_awb.onnx costs real time and the weights
    // are ~17 MB, so a per-click session would be both slow and wasteful.
    //
    // This is OpenRevelare.DeepWb.Onnx's corrector — the SAME one the CLI's --print-awb parity
    // harness drives. The GUI used to have a private copy that resized with plain bilinear and
    // skipped the uint8 quantisation, so the pixels the net judged here were not the pixels the
    // reference was checked against. The optional model is installed in the user data directory,
    // or supplied beside the app for offline use: onnxruntime maps it directly instead of the GUI
    // inflating it through a MemoryStream into a 17 MB managed array first.
    private IDeepWbCorrector? _deepWb;

    private readonly object _deepWbGate = new();
    private int _deepWbUsers;

    private void DisposeDeepWb()
    {
        (_deepWb as IDisposable)?.Dispose();
        _deepWb = null;
    }

    private (ImageBuffer Input, ImageBuffer Output) CorrectDeepWb(ImageBuffer source)
    {
        IDeepWbCorrector corrector;
        lock (_deepWbGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            corrector = _deepWb ??= new OpenRevelare.DeepWb.Onnx.OnnxDeepWbCorrector();
            _deepWbUsers++;
        }
        try { return corrector.CorrectOnce(source); }
        finally
        {
            lock (_deepWbGate)
                if (--_deepWbUsers == 0 && _disposed) DisposeDeepWb();
        }
    }

    /// <summary>Stage-1 render params for the Deep-WB net input: BASIC (colour-restored, sRGB, no
    /// print LUT), current calibration with the trial highlight endpoint, Stage-2 reset to defaults
    /// so the net judges an un-graded neutral picture (port of the worker's nn_cal). The output
    /// range is the Cineon constant like everywhere else — it used to take a per-round "adaptive
    /// d_max" too, which nothing consumed once the range stopped being a parameter.</summary>
    private FrameParams BuildDeepWbRenderParams(double[] highlight) => new()
    {
        OutputIntent = OutputIntent.Basic,
        TBase = TBaseArr(),
        DMinPerChannel = DMinPerChannel,
        // The trial highlight endpoint for THIS round. It is the quantity being solved, so it must
        // be what the render uses; everything else here matches BuildParams, because the net judges
        // a rendered positive and that render has to be the one the user is looking at.
        DMaxPerChannel = (double[])highlight.Clone(),
        DistortionK1 = DistortionK1, VignetteAmount = VignetteAmount, VignetteFalloff = VignetteFalloff,
        LensCorrectionDiagnostic = _lensCorrectionDiagnostic,
        EmbeddedLens = _embeddedLens,
        Lensfun = _lensfunCalibration, LensfunEnabled = LensfunEnabled,
        LensCorrectionOrigin = _lensCorrectionOrigin,
        LensCorrectionHasVignette = _lensCorrectionHasVignette,
        LccFlatField = LccEnabled && LccAvailable ? _lccFlatField : null,
        // Path A decoupling — MUST match BuildParams. The net judges a rendered positive and its
        // gains are folded straight into the highlight endpoint, which is then applied to a
        // pipeline that DOES decouple; iterating on an un-decoupled render solves the endpoint in
        // the wrong colour basis and lands magenta. d_highlight is measured on the decoupled
        // negative for the same reason, and rawDelta divides the net's log-gains BY that
        // d_highlight — so if these two disagree the mismatch is baked into every iteration. The
        // input characterisation is here for the same reason: the net judges colour, so it must
        // judge it in the space the export uses.
        InputPrimaries = _filmSystemProfile?.InputPrimaries,
        InputWhitePoint = _filmSystemProfile?.InputWhitePoint,
        SystemDensityMatrix = _filmSystemProfile?.DensityChromaMatrix,
        DecoupleMatrix = _decoupleMatrix,
        DecoupleMode = DecoupleMode.Linear,
        DecoupleChromaMatrix = _decoupleChromaMatrix,
        SprocketEnabled = SprocketEnabled, SprocketThreshold = SprocketThreshold,
        // AutoCrop, not _cropRect: this renders _previewLinear, which on a split frame is the
        // margin box, and the stored rect would have the net judge a sliver of the negative.
        // Oriented, because ProcessFrame crops after the geometry stage.
        CropRect = OrientRect(AutoCrop, new FrameParams
        {
            QuarterTurns = _quarterTurns, FlipH = _flipH, FlipV = _flipV,
        }),
        Rotation = Rotation, QuarterTurns = _quarterTurns, FlipH = _flipH, FlipV = _flipV,
        // Stage 2 reset to defaults (the WB decision must not be polluted by artistic edits).
    };

    // null: no current result; false: stable; true: the user should inspect the result. This
    // describes only the frame and endpoints that were analysed, so frame/endpoint changes clear it.
    private bool? _smartCastNeedsReview;
    public bool HasSmartCastFeedback => _smartCastNeedsReview.HasValue;
    public bool SmartCastNeedsReview => _smartCastNeedsReview == true;
    public string SmartCastFeedbackText => _smartCastNeedsReview switch
    {
        false => Loc.T("色偏已修正。可对比前后效果，或撤销。"),
        true => Loc.T("结果不稳定。请检查画面；不合适可撤销，或改用灰卡采样。"),
        null => "",
    };

    private void SetSmartCastFeedback(bool? needsReview)
    {
        if (_smartCastNeedsReview == needsReview) return;
        _smartCastNeedsReview = needsReview;
        OnPropertyChanged(nameof(HasSmartCastFeedback));
        OnPropertyChanged(nameof(SmartCastNeedsReview));
        OnPropertyChanged(nameof(SmartCastFeedbackText));
    }

    public Func<Task<bool>>? ConfirmDeepWbDownload;

    /// <summary>
    /// Smart white balance (Beta) — the Deep-WB net closed over the per-channel HIGHLIGHT
    /// ENDPOINT. Descends from the source worker (gui/main_window.py _AutoWBAffineWorker +
    /// white_balance.nn_wb_high_step), rederived for the endpoint model.
    ///
    /// Each round renders a BASIC positive under the trial endpoint, runs the net once, measures
    /// its per-channel gains over the highlight band (<see cref="MeanLinearHighlight"/>), and
    /// takes one chroma-only step of the endpoint SPANS (<see cref="WhiteBalance.HighlightSpanStep"/>).
    /// The step is the Newton step for the render the net actually sees — the 0.6 print response
    /// of <see cref="ColorPipeline.CineonToDisplay"/> — so a frame settles in a few rounds rather
    /// than oscillating through fifty, and it holds <c>mean(1/span)</c> exactly every round, so
    /// the picture's brightness is the calibration's from the first round to the last and no
    /// pin is needed afterwards.
    ///
    /// The net decides BALANCE; placement is the calibration's job and stays its job. The net is
    /// a learned prior over what a well-balanced picture looks like, not a measurement — with a
    /// grey card in the roll, <see cref="SampleNeutralGrey"/> is the measurement and should be
    /// used instead.
    ///
    /// The result is the BEST round (lowest residual), not the last: the net is noisy, and the
    /// loop stops as soon as a round fails to improve on the previous one, keeping what it had.
    /// </summary>
    public async Task AutoWbAiAsync()
    {
        if (CanChooseRenderWorkflow)
        {
            if (IsFilmCalibrationOpen) await AutoRollSlopeAiAsync();
            else if (IsCinemaDiWorkflow) await AutoDiPrinterLightsAiAsync();
            else if (IsDarkroomWorkflow) await AutoDarkroomFilterAiAsync();
            else await AutoModernWbAiAsync();
            return;
        }
        // This solver assumes the negative print response; a slide must use measured references.
        if (!CanUseDeepWb) return;
        RefreshDeepWbAvailability();
        if (!IsDeepWbInstalled && !await InstallDeepWbAsync()) return;
        if (_previewWorking is null) return;
        SourceStamp? analysisSource = _previewStamp;
        long analysisGeneration = _previews.Generation;
        if (!TryBeginLongTask(Loc.T("智能色偏修正分析中 …"), out var owner)) return;
        SetSmartCastFeedback(null);
        CancellationToken ct = owner.Token;
        try
        {
            // Two thresholds on max |chroma log10 gain|, because stopping and judging are different
            // questions. Tol is where the loop STOPS trying: 0.005 is a 1.2% channel ratio, about one
            // 8-bit code in a highlight, and the net's own round-to-round noise sits around there —
            // so once a round fails to beat the previous residual by Plateau, the loop ends on the
            // best round so far rather than chasing noise. Accept is what counts as CONVERGED for
            // the user: 0.01 (2.3%) is under what the eye picks up, and a frame that plateaus at
            // 0.007 is a frame the net could not judge any finer, not a failed solve — flagging it
            // "unconverged" would only teach people to distrust a good answer. MaxRounds is the
            // safety cap; a normal frame is done in 4–8 with the exact step.
            const double Tol = 0.005, Accept = 0.01, Plateau = 3e-4;
            const int MaxRounds = 30;

            double[] dMin = DMinPerChannel, tBase = TBaseArr();
            // raw — the pipeline decouples internally, which only holds because
            // BuildDeepWbRenderParams carries DecoupleMatrix. Do not drop it there.
            WorkingFrame previewWorking = _previewWorking;
            ImageBuffer neg = previewWorking.Pixels;
            ColorPipelineVersion pipelineVersion = _colorPipelineVersion;
            // The highlight anchor is measured the same way 自动亮部 WB measures it: masks off the
            // RAW region (where the sprocket cut and the dark valley are calibrated), values off the
            // decoupled one (where t_base/wb_high live and where the render below lands).
            ImageBuffer? anchorRaw = AutoRegion();
            ImageBuffer? anchorVal = AutoRegionStage1();
            if (anchorRaw is null || anchorVal is null) return;
            // The calibrated highlight endpoint — the roll's, already no-clip rescaled. Read on the
            // UI thread and cloned, because the observable properties behind it are not safe to
            // touch from the worker below.
            double[] calibratedEp = DMaxPerChannel;
            double? boardCut = AutoBoardCut();
            var targetFrame = CurrentFrame;
            FrameParams renderTemplate = BuildDeepWbRenderParams(calibratedEp).Clone();

            var (wbHigh, converged, rounds, residual) = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();

                // d_highlight: the density of the roll's ONE brightest real picture point — where
                // the band the net's gains are measured over sits, and therefore the density the
                // step's sensitivity is evaluated at. It must be a SAME-SOURCE pick — R, G and B
                // read off the same physical pixel. A private per-channel percentile draws the
                // three channels from three different pixels, and on a Path A decouple roll the
                // matrix systematically lifts one channel's density, so that channel's independent
                // extreme is inflated. FilmBase.HighlightDensityFromRoll gets this right (and masks
                // the light board / opaque edges).
                double[] dHigh = FilmBase.HighlightDensityFromRoll(
                    new[] { anchorRaw }, tBase,
                    boardCut,
                    valueImages: ReferenceEquals(anchorRaw, anchorVal) ? null : new[] { anchorVal });

                // Everything below works on SPANS above the black end: that is the one degree of
                // freedom per channel the endpoint model leaves for white balance, and it is what
                // makes the brightness invariant exact (see HighlightSpanStep).
                var span = new double[3];
                var xHigh = new double[3];
                for (int c = 0; c < 3; c++)
                {
                    span[c] = Math.Max(calibratedEp[c] - dMin[c], 1e-3);
                    xHigh[c] = Math.Max(dHigh[c] - dMin[c], 0.05);
                }
                // Start from the CALIBRATED endpoint, not from dHigh: the calibration is the same
                // co-sited pick pooled across the roll and lifted by the no-clip rescale, so it sits
                // higher, and seeding from the single frame's raw tail is what once over-exposed
                // every frame before the net ran a single round.
                double targetSlope = (1.0 / span[0] + 1.0 / span[1] + 1.0 / span[2]) / 3.0;
                Debug.WriteLine($"[AIWB] d_highlight={dHigh[0]:F4},{dHigh[1]:F4},{dHigh[2]:F4} " +
                                $"start={calibratedEp[0]:F4},{calibratedEp[1]:F4},{calibratedEp[2]:F4}");

                double[] best = (double[])span.Clone();
                double bestDev = double.PositiveInfinity, prevDev = double.PositiveInfinity;
                int it = 0;
                for (it = 1; it <= MaxRounds; it++)
                {
                    ct.ThrowIfCancellationRequested();
                    var ep = new double[3];
                    for (int c = 0; c < 3; c++) ep[c] = dMin[c] + span[c];

                    FrameParams renderParams = renderTemplate.Clone();
                    renderParams.DMaxPerChannel = ep;

                    ImageBuffer pos = Pipeline.Render(
                        previewWorking.WithPixels(neg),
                        renderParams,
                        pipelineVersion,
                        ColorManagement).Pixels;
                    var (inp, outp) = CorrectDeepWb(pos);
                    var (li, lo) = MeanLinearHighlight(inp, outp);

                    var logGains = new double[3];
                    for (int c = 0; c < 3; c++)
                        logGains[c] = Math.Log10(Math.Max(Math.Max(lo[c], 1e-8) / Math.Max(li[c], 1e-8), 1e-8));
                    double meanLog = (logGains[0] + logGains[1] + logGains[2]) / 3.0;
                    double dev = 0;
                    for (int c = 0; c < 3; c++) dev = Math.Max(dev, Math.Abs(logGains[c] - meanLog));

                    Debug.WriteLine($"[AIWB] iter {it}: log_gains={logGains[0]:F4},{logGains[1]:F4},{logGains[2]:F4} " +
                                    $"dev={dev:F4} endpoint={ep[0]:F4},{ep[1]:F4},{ep[2]:F4}");
                    int round = it;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (ReferenceEquals(_longTaskCts, owner))
                            ReportLongTask(Loc.F($"正在分析色偏（{round}/{MaxRounds}）…"));
                    });

                    if (dev < bestDev) { bestDev = dev; best = (double[])span.Clone(); }
                    if (dev < Tol) break;
                    // Not improving: the net's residual noise floor, or a step that overshot. Either
                    // way another round only drifts; keep the best and stop.
                    if (prevDev - dev < Plateau) break;
                    prevDev = dev;

                    span = WhiteBalance.HighlightSpanStep(span, xHigh, logGains,
                                                          ColorPipeline.ResponseGamma, targetSlope, pipelineVersion);
                }

                var result = new double[3];
                for (int c = 0; c < 3; c++) result[c] = dMin[c] + best[c];
                Debug.WriteLine($"[AIWB] final: ep={result[0]:F4},{result[1]:F4},{result[2]:F4} " +
                                $"bestDev={bestDev:F4} rounds={Math.Min(it, MaxRounds)}");
                return (result, bestDev < Accept, Math.Min(it, MaxRounds), bestDev);
            });
            ct.ThrowIfCancellationRequested();

            // Finish on the frame that was analysed, even when the editor now shows another one.
            analysisSource?.RequireCurrent();
            if (analysisGeneration != _previews.Generation) return;
            if (targetFrame is not null && (CurrentFrame != targetFrame || !_paramsLoaded))
            {
                targetFrame.Params.DMaxPerChannel = wbHigh;
                if (Frames.Contains(targetFrame))
                {
                    InvalidatePositiveThumbnail(targetFrame);
                    MarkRollDirty();
                    RestartThumbnails();
                }
                StatusText = Loc.F($"智能色偏修正完成：{targetFrame.FileName}");
                return;
            }

            // The net's decision, on the field the inversion reads. Writing the three densities
            // drives the endpoint sync through the property setters, so the user sees WHAT it
            // decided in the same units they would have dialled by hand, and can carry on from there.
            DMaxPerChannel = wbHigh;
            _calibrationDiagnosticsRollWide = false;
            HighlightConfidenceText = Loc.F($"高光：神经网络场景推断 · 非物理 D-max · 残差 {residual:F4}");
            SetSmartCastFeedback(!converged);
            // The residual is reported so the noise floor is visible next to the verdict.
            StatusText = converged
                ? Loc.T("智能色偏修正已应用；可用撤销恢复。")
                : Loc.T("智能色偏修正已应用，但结果不稳定；请检查画面，必要时撤销。");
        }
        catch (OperationCanceledException) { StatusText = Loc.T("智能色偏修正已取消"); }
        catch (Exception ex) { StatusText = Loc.T("智能色偏修正失败：") + ex.Message; }
        finally { EndLongTask(owner); }
    }

    /// <summary>Per-channel mean of the sRGB-decoded LINEAR values of an sRGB positive.</summary>
    private static double[] MeanLinear(ImageBuffer srgb)
    {
        double r = 0, g = 0, b = 0; int n = srgb.PixelCount;
        float[] s = srgb.Data;
        for (int p = 0; p < n; p++) { r += ToLin(s[p * 3]); g += ToLin(s[p * 3 + 1]); b += ToLin(s[p * 3 + 2]); }
        return new[] { r / n, g / n, b / n };
    }

    private static double ToLin(float c) => c <= 0.04045f ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    /// <summary>
    /// The net's correction measured over the HIGHLIGHT BAND of its input, per channel, linear.
    ///
    /// This is the feedback signal the endpoint iteration closes its loop on, and the band matters
    /// more than anything else in the loop. The highlight endpoint is a highlight-end control: the
    /// span step derived from these gains (<see cref="WhiteBalance.HighlightSpanStep"/>) is sized
    /// to land EXACTLY at the highlight density and lands proportionally short everywhere darker.
    /// Measuring the gains
    /// as a whole-image mean (what this did before, following Python) therefore closes the loop on
    /// the wrong statistic: the loop only stops once the net is happy with the picture's OVERALL
    /// cast, and reaching that through a highlight-anchored control means the highlight itself has
    /// been pushed past neutral by roughly d_highlight/d_mean. On a frame with real white in it —
    /// clouds — the geometric baseline already had that white neutral, and the whole-image loop
    /// then walked it off into a cast (the reported yellow). Measuring where the control acts makes
    /// the loop consistent: a frame whose highlight is already white gets log_gains ≈ 0 on round 1,
    /// converges immediately, and keeps the geometric answer, while a frame with no true white
    /// still follows the net.
    ///
    /// Clipped pixels are excluded from BOTH frames: the render's shoulder is asymptotic to 1.0, so
    /// the very top of the band carries no recoverable chroma and its ratio would read as a
    /// spurious 1.0. Falls back to the whole image when the band is too
    /// thin to be a statistic (a nearly-uniform or fully blown frame).
    /// </summary>
    private static (double[] In, double[] Out) MeanLinearHighlight(ImageBuffer inp, ImageBuffer outp)
    {
        const float Clip = 0.99f;       // treat as blown; no usable colour left
        const double BandPct = 98.0;    // top 2% of unclipped luma = "the highlight"
        const int MinPixels = 64;

        int n = inp.PixelCount;
        float[] a = inp.Data, b = outp.Data;

        var luma = new List<double>(n / 8);
        var eligible = new bool[n];
        for (int p = 0; p < n; p++)
        {
            int i = p * 3;
            if (a[i] >= Clip || a[i + 1] >= Clip || a[i + 2] >= Clip) continue;
            if (b[i] >= Clip || b[i + 1] >= Clip || b[i + 2] >= Clip) continue;
            eligible[p] = true;
            luma.Add(((double)a[i] + a[i + 1] + a[i + 2]) / 3.0);
        }

        if (luma.Count >= MinPixels)
        {
            luma.Sort();
            double thresh = luma[Math.Clamp((int)(BandPct / 100.0 * (luma.Count - 1)), 0, luma.Count - 1)];
            var si = new double[3];
            var so = new double[3];
            int k = 0;
            for (int p = 0; p < n; p++)
            {
                if (!eligible[p]) continue;
                int i = p * 3;
                if (((double)a[i] + a[i + 1] + a[i + 2]) / 3.0 < thresh) continue;
                for (int c = 0; c < 3; c++) { si[c] += ToLin(a[i + c]); so[c] += ToLin(b[i + c]); }
                k++;
            }
            if (k >= MinPixels)
            {
                for (int c = 0; c < 3; c++) { si[c] /= k; so[c] /= k; }
                return (si, so);
            }
        }
        return (MeanLinear(inp), MeanLinear(outp));
    }

    // ── Black / white eyedropper (levels endpoints on the rendered positive) ─────
    // ── Neutral eyedropper (Display white balance: 色温 / 色调) ──────────────────
    /// <summary>
    /// Sample something that ought to be neutral → the 色温 / 色调 sliders.
    ///
    /// DELIBERATELY A DISPLAY TOOL, NOT A CINEON ONE. The Cineon side already owns the film's
    /// colour balance — it IS the difference between the two ends' per-channel densities — and
    /// giving a second control authority over the same degree of freedom is what the endpoint model
    /// was introduced to stop. What this does instead is the ordinary darkroom move on the FINISHED
    /// print: this wall was grey, make it grey. It moves two sliders the user can see, undo and
    /// reason about, and it leaves the physical reconstruction exactly where it was.
    ///
    /// WHY IT MEASURES A RE-RENDER RATHER THAN THE PICTURE ON SCREEN. The gains are step 1 of
    /// Stage 2, applied to LINEAR values before levels, contrast, the tone ops and the curves. The
    /// picture on screen has all of those in it, so solving against it would answer a different
    /// question and land beside the mark. Rendering the frame with the scene reset puts the
    /// measurement exactly where the gains act — after the print LUT, which is also where it
    /// belongs, since a stock's own cast is part of what the eyedropper is asked to neutralise.
    /// </summary>
    public void SampleDisplayNeutral((double X, double Y, double W, double H) rect) =>
        TrySample(Loc.T("白平衡吸管"), () =>
        {
            if (CanChooseRenderWorkflow)
            {
                if (IsDarkroomWorkflow) SampleDarkroomGrey(rect.X, rect.Y, rect.W, rect.H);
                else if (IsCinemaDiWorkflow) SampleDiNeutral(rect);
                else SampleFilmNeutral(rect, di: false);
                return;
            }
            if (_previewWorking is null) return;
            FrameParams p = BuildParams();
            StripReconciler.ResetStage2(p);    // measure at Stage 2's door: the gains are its first op
            ImageBuffer positive = Pipeline.Render(
                _previewWorking,
                ForPreview(p),
                _colorPipelineVersion,
                ColorManagement).Pixels;

            var (x0, y0, x1, y1) = PixelBounds(positive, rect);
            int width = positive.Width;
            float[] d = positive.Data;
            int n = Math.Max(0, (x1 - x0) * (y1 - y0));
            if (n == 0) { StatusText = Loc.T("白平衡吸管：取样区域为空"); return; }

            // Copied out and decoded in one call, through the same curve the render encoded with:
            // the gains multiply LINEAR light, and OutputRender.Decode is the inverse of the exact
            // encode this buffer went through, whichever space the roll outputs in.
            var patch = new float[n * 3];
            int at = 0;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int i = (y * width + x) * 3;
                    patch[at++] = d[i]; patch[at++] = d[i + 1]; patch[at++] = d[i + 2];
                }
            if (NeutralPatch.MeanOfUnclipped(patch, CurrentOutputSpace) is not { } reading)
            {
                StatusText = Loc.T("白平衡吸管：取样区域几乎全是溢出像素（高光或齿孔填白），换一块有层次的中性面");
                return;
            }
            double[] mean = reading.Mean;
            int clipped = reading.Clipped;
            const double Floor = 1e-5;   // a patch this dark carries no colour to read
            if (mean[0] < Floor || mean[1] < Floor || mean[2] < Floor)
            {
                StatusText = Loc.T("白平衡吸管：取样区域太暗，换一块亮一些的中性面");
                return;
            }

            // Gains that take the patch to its own geometric mean: neutral, and no brighter or
            // darker than it was — brightness belongs to 曝光, which this must not disturb.
            double geomean = Math.Cbrt(mean[0] * mean[1] * mean[2]);
            double[] gains = { geomean / mean[0], geomean / mean[1], geomean / mean[2] };
            var (temp, tint, _) = WbMath.GainsToTempTint(gains);

            double clampedTemp = Math.Clamp(temp, -WbMath.WbRange, WbMath.WbRange);
            double clampedTint = Math.Clamp(tint, -WbMath.WbRange, WbMath.WbRange);
            _loadedWbGains = null;
            Temp = clampedTemp;
            Tint = clampedTint;

            bool atLimit = Math.Abs(temp - clampedTemp) > 0.5 || Math.Abs(tint - clampedTint) > 0.5;
            string dropped = clipped > 0
                ? Loc.F($"（已跳过 {clipped * 100.0 / n:F0}% 的溢出像素）")
                : "";
            StatusText = atLimit
                ? Loc.F($"白平衡吸管 → 色温 {clampedTemp:F0} / 色调 {clampedTint:F0}（已到滑条尽头，偏色超出两条滑条能表达的范围，余下的请回【整卷校准】的两端）")
                : Loc.F($"白平衡吸管 → 色温 {clampedTemp:F0} / 色调 {clampedTint:F0}") + dropped;
        });

    /// <summary>Sample the darkest luma in a rect → 黑场 slider.</summary>
    public void SampleBlack((double X, double Y, double W, double H) rect)
    {
        var mm = MinMaxLumaOfRenderedPositive(rect);
        if (mm is null) return;
        Black = WbMath.BlackPointToSlider(Math.Clamp(mm.Value.Min, 0.0, 0.5));
        StatusText = Loc.F($"黑场采样 → {Black:F2}");
    }

    /// <summary>Sample the brightest luma in a rect → 白场 slider.</summary>
    public void SampleWhite((double X, double Y, double W, double H) rect)
    {
        var mm = MinMaxLumaOfRenderedPositive(rect);
        if (mm is null) return;
        White = WbMath.WhitePointToSlider(Math.Clamp(mm.Value.Max, 0.5, 1.0));
        StatusText = Loc.F($"白场采样 → {White:F2}");
    }

    /// <summary>Auto black/white points from the 0.1 / 99.9 percentiles across all channels of the
    /// ungraded positive (port of Python levels.auto_levels) → 黑场 / 白场 sliders.</summary>
    /// <summary>
    /// Measure the rendered positive's ends and normalise to them.
    ///
    /// RUNS UNDER A PRINT-FILM LUT TOO. It was briefly blocked there, on the reasoning that a
    /// stock's toe and shoulder ARE its look and stretching them back to 0 and 1 flattens it —
    /// which is true, and is why it is not automatic on that path (see ApplyPrintLut, which leaves
    /// levels neutral when a cube is selected). But blocking the BUTTON took the judgement away
    /// from the user as well, and a scan whose highlight simply does not reach the stock's shoulder
    /// has a real gap that levels is the right tool for. So the default is neutral and the control
    /// stays available: not applied behind the user's back, not withheld from them either.
    /// </summary>
    public void AutoLevels()
    {
        if (IsPositiveFilm) return;
        if (_previewWorking is null) return;
        FrameParams p = ForPreview(BuildParams());
        p.BlackPoint = 0.0; p.WhitePoint = 1.0;   // measure the positive WITHOUT the current levels
        ImageBuffer pos = Pipeline.Render(_previewWorking, p, _colorPipelineVersion, ColorManagement).Pixels;
        bool[] keep = AutoLevelsKeepMask(_previewWorking.Pixels, p);
        var (black, white) = LevelsPercentiles(pos.Data, 0.001, 0.999, keep);
        if (white - black < 1e-6) white = black + 1e-6;
        Black = WbMath.BlackPointToSlider(Math.Clamp(black, 0.0, 0.5));
        White = WbMath.WhitePointToSlider(Math.Clamp(white, 0.5, 1.0));
        StatusText = Loc.F($"自动色阶 → 黑场 {Black:F2} / 白场 {White:F2}");
    }

    private bool[] AutoLevelsKeepMask(ImageBuffer source, FrameParams p)
    {
        // Keep the raw luma domain, but resample it onto the positive's exact pixel grid
        // before measuring the valleys. This also preserves crop-local threshold estimates.
        ImageBuffer raw = GeometryForNegative(LensCorrections.ApplyGeometry(source, p), p);
        return FilmBase.HighDensityKeepMask(raw, AutoBoardCut());
    }

    /// <summary>
    /// Low/high percentiles over all RGB samples via a 4096-bin histogram on [0,1], with a spike
    /// guard on each end.
    ///
    /// Ported from NexFilm's <c>density_histogram_extremes</c>, which skips any bin holding more
    /// than 10% of the samples while under 20% accumulated. Without it a large flat region — a
    /// blown sky, a scanner's black surround, a clipped border left in the crop — piles into one
    /// bin, that single bin alone clears the 0.1% target, and the black or white point lands on
    /// the artefact instead of on the picture. Real picture tone carries grain and gradient, so
    /// it spreads across bins and survives the skip.
    ///
    /// Each end is scanned from its own side (the black point up from 0, the white point down
    /// from 1) so "accumulated so far" means distance into that end's own tail, which is what
    /// the 20% release threshold is measured against. The single forward pass this replaced
    /// could only have guarded the low end.
    /// </summary>
    /// <param name="keep">Per-PIXEL admission mask (not per sample), or null for every pixel. The
    /// board and the blocking card both survive the inversion as huge flat blocks — the board
    /// inverts to crushed black, the card to blown white — so on a frame that shows either, the
    /// two ends of this histogram are set by things that are not the photograph.</param>
    private static (double Black, double White) LevelsPercentiles(float[] data, double lowPct,
                                                                  double highPct, bool[]? keep = null)
    {
        const int bins = 4096;
        var hist = new int[bins];
        long n = 0;
        for (int p = 0; p * 3 + 2 < data.Length; p++)
        {
            if (keep is not null && p < keep.Length && !keep[p]) continue;
            for (int c = 0; c < 3; c++)
            {
                int b = (int)(data[p * 3 + c] * bins);
                hist[b < 0 ? 0 : b >= bins ? bins - 1 : b]++;
                n++;
            }
        }
        // Everything masked out (or an empty buffer): fall back to measuring the whole frame
        // rather than returning a degenerate 0..1 range that would flatten the picture.
        if (n == 0 && keep is not null) return LevelsPercentiles(data, lowPct, highPct, null);
        double spike = n * 0.10, guard = n * 0.20;

        // Walk one end of the histogram inward, skipping spike bins, and stop at `target`.
        double Scan(long target, bool ascending)
        {
            long acc = 0;
            for (int i = 0; i < bins; i++)
            {
                int b = ascending ? i : bins - 1 - i;
                if (hist[b] > spike && acc < guard) continue;
                acc += hist[b];
                if (acc >= target) return (b + 0.5) / bins;
            }
            return ascending ? 0.0 : 1.0;
        }

        return (Scan((long)(n * lowPct), ascending: true),
                Scan((long)(n * (1.0 - highPct)), ascending: false));
    }

    // ForPreview: the rect this is handed is normalised against the frame ON SCREEN, so it has to
    // measure the buffer that is on screen. Cropping again would both shrink the image and move
    // the sampled region off the spot the user clicked.
    private (double Min, double Max)? MinMaxLumaOfRenderedPositive((double X, double Y, double W, double H) rect)
    {
        if (_previewWorking is null) return null;
        ImageBuffer pos = Pipeline.Render(
            _previewWorking,
            ForPreview(BuildParams()),
            _colorPipelineVersion,
            ColorManagement).Pixels;
        var (x0, y0, x1, y1) = PixelBounds(pos, rect);
        int w = pos.Width;
        float[] d = pos.Data;
        double min = double.MaxValue, max = double.MinValue;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = (y * w + x) * 3;
                double luma = 0.2126 * d[i] + 0.7152 * d[i + 1] + 0.0722 * d[i + 2];
                if (luma < min) min = luma;
                if (luma > max) max = luma;
            }
        return (min, max);
    }

    /// <summary>Reset finishing in one undo step without changing calibration, crop or repairs.</summary>
    public void ResetAdjustments()
    {
        if (!HasImage || CurrentFrame is null || !_paramsLoaded || IsBusy || HasLongTask) return;
        CancelRingAroundSession();
        var current = CurrentParamsForStorage();
        var reset = current.Clone();
        if (IsModernWorkflow) reset.ModernSettings = new();
        else if (IsCinemaDiWorkflow)
        {
            reset.PrintContrast = reset.PrintExposureEv = 0;
            reset.PrinterLights = [0, 0, 0];
            reset.ActiveFinish.Reset();
        }
        else if (IsDarkroomWorkflow) reset.DarkroomSettings = new()
        {
            PaperStock = current.DarkroomSettings.PaperStock, PaperSurfaceMatte = current.DarkroomSettings.PaperSurfaceMatte,
            BlackPointMode = current.DarkroomSettings.BlackPointMode,
        };
        else StripReconciler.ResetStage2(reset);
        if (PreviewParametersKey.Render(current, _colorPipelineVersion) == PreviewParametersKey.Render(reset, _colorPipelineVersion)) return;
        if (CanChooseRenderWorkflow)
        {
            CommitUndo();
            CurrentFrame.Params = reset;
            LoadParams(reset);
            MarkEdit();
            CommitUndo();
            return;
        }
        CommitUndo();
        _renderCts?.Cancel();
        bool suppressed = _suppressRender;
        _suppressRender = true;
        try
        {
            if (HasDiPreLutControls) LoadDiPrintGrade(0, [0, 0, 0], 0);
            _loadedWbGains = null;
            Temp = 0; Tint = 0; ExposureEv = 0;
            _modernSettings.ResetColorBalance();
            NotifyBalance();
            Black = 0; White = 0; Contrast = 0; Highlights = 0; Shadows = 0; Saturation = 0;
            _curveM = new(); _curveR = new(); _curveG = new(); _curveB = new();
            _curvePreserveHue = true; _curveHasEndpoints = false;
        }
        finally { _suppressRender = suppressed; }
        MarkEdit(); CommitUndo();
        FrameParamsLoaded?.Invoke(CurrentFrame.Params);
        ScheduleRender(markEdit: false);
    }

    // ══ Catalog: the open roll's index entry + debounced autosave ═══════════════
    //
    // A roll is registered in the catalog the moment it is imported, and its .ncproj is written
    // beside the source images from then on without the user asking. There is no "save project"
    // step to forget: the file on disk is the roll, and the catalog is only an index pointing at
    // it (see Services/Catalog.cs for why that split matters).

    private Catalog.Roll? _roll;
    private readonly RollAutoSave _autoSave;
    private readonly ProjectSession _projectSession = new();
    // Store the active roll's version separately from the new-roll default. Autosave must
    // preserve both v1 and v2 unless the user explicitly migrates the project.
    private const ColorPipelineVersion NewRollPipeline = ColorPipelineVersion.DiV3;
    private ColorPipelineVersion _colorPipelineVersion = NewRollPipeline;
    private bool _useRelativeProjectPaths;
    // One assumption for the whole TIFF roll. It participates in every decode cache key; changing
    // it can never reuse pixels admitted under a different transfer/profile claim.
    private TiffInputAssumption _tiffInputAssumption =
        TiffInputAssumption.LegacyByBitDepthCompatibility;

    public MainViewModel() : this(null) { }

    internal MainViewModel(Func<long?>? previewAvailableBytes)
    {
        _history = new(Frames, () => CurrentFrame, CommitLiveParams,
            () => new(LccEnabled, _lccFlatField, _lccSourcePath, SplitMargin, _rollCalibration, _renderWorkflow,
                _filmSystemProfile, NeedsRecalibration),
            RestoreSnapshot, (undo, redo) => (CanUndo, CanRedo) = (undo, redo),
            () => ref _editVersion, MarkProjectDirty);
        _undo = _history.UndoSteps;
        _thumbnails = new(_colorManagement, BuildFallbackBitmap, CreateNegativeThumbnail, Retire,
            RenderThumbnailAsync, (text, warmup) =>
            {
                if (warmup) WarmupProgress = text;
                else ThumbnailProgress = text;
            }, ReportBackground);
        _scopes = new(() => ShowLogView, PublishScopes, ReportRenderFailure);
        _cinemaGallery = new(_colorManagement, BuildFallbackBitmap, path => PrefillOutput(path, null),
            source => !_disposed && !_interacting && ReferenceEquals(source, _previewWorking),
            () => OnPropertyChanged(nameof(CinemaLutPreviews)));
        _cinemaNodePreviews = new(_colorManagement, BuildFallbackBitmap,
            source => !_disposed && !_interacting && IsCinemaDiWorkflow && IsDevelopOpen && _paramsLoaded
                && ReferenceEquals(source, _previewWorking),
            () => OnPropertyChanged(nameof(CinemaNodePreviews)));
        PropertyChanged += TrackDiSignal;
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ArchivalSummary) or nameof(CurrentOutputSpace) or nameof(CurrentFrame)
                or nameof(FilmTypeIndex) or nameof(CalibrationRevision) or nameof(NeedsRecalibration)
                or nameof(SlideFilmBaseStatus) or nameof(IsCurrentFrameCalibrationOverridden))
                OnPropertyChanged(nameof(StandardContextSummary));
            if (e.PropertyName is nameof(CurrentFrame) or nameof(CalibrationRevision) or nameof(NeedsRecalibration)
                or nameof(IsCurrentFrameCalibrationOverridden) or nameof(CalibrationLocked)
                or nameof(RollAnalysisProgress) or nameof(LongTaskStatus) or nameof(HasLongTask))
                OnPropertyChanged(nameof(CalibrationFooterStatusText));
        };
        FilmstripSelection = new(Frames, frame => CurrentFrame = frame);
        _hasCustomMemoryProbe = previewAvailableBytes is not null;
        _previewAvailableBytes = previewAvailableBytes ?? (() =>
            SystemMemory.TryGetAvailableBytes(out long free) ? free : null);
        _previews = new PreviewCache(_previewAvailableBytes);
        long tileBudget = Memory.Limits.TileRamBytes;
        _tiles = new RollTileCache(tileBudget, _previewAvailableBytes);
        _preparedPreviews = new PreparedPreviewCache(availableBytes: _previewAvailableBytes);
        _filmPreviews = new FilmPreviewCache(_previewAvailableBytes);
        _darkroomTools = new(_filmPreviews, _colorManagement, source => source == _previewWorking,
            Retire, () => OnPropertyChanged(nameof(TestStripSteps)), ReportRenderFailure);
        _previewWarmup = new(Frames, _preparedPreviews, _previewRenderLane, _previewAvailableBytes,
            () => MayWarmPreview ? CurrentFrame : null, () => _switchToken, PreviewNeighbour,
            (request, ct) => PrepareDisplayData(request.Source, request.Parameters, request.Key.Pipeline, ct));
        _cachePressure = new CachePressureCoordinator(
            clearAll: ClearPreviewCacheLayers,
            trimForPressure: Memory.PreLargeDecodeTrim,
            availableMemoryBytes: _previewAvailableBytes);
        Frames.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(OverriddenFrameCount));
            RefreshSplitPaths();
            RefreshScopeSubscriptions();
            NotifyRollBroadcastHints();
            OnPropertyChanged(nameof(CanAutoCropBatch));
            OnPropertyChanged(nameof(ShowAutoCropSplitHint));
            OnPropertyChanged(nameof(AutoCropSplitHintText));
        };
        // The existing scope subscriptions report both checkbox changes and frame list changes.
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SelectedFrameCount)) return;
            OnPropertyChanged(nameof(CanAutoCropBatch));
            OnPropertyChanged(nameof(ShowAutoCropSplitHint));
            OnPropertyChanged(nameof(AutoCropSplitHintText));
        };
        Sync.PropertyChanged += (_, _) => NotifyRollBroadcastHints();
        _presentationRevisions.Published += revision => PresentationRevision = revision;
        _autoSave = new RollAutoSave(AutoSaveAsync);
        _projectSession.StateChanged += OnProjectSaveStateChanged;
        // The library edits roll info straight from a card. When that card IS the open roll, it
        // has to go through these live notes — the editor owns the project file meanwhile.
        Library.LiveNotesFor = id => _roll?.Id == id ? Notes : null;
        // Roll notes feed both the .ncproj and the roll list's subtitle, so editing them in the
        // contact-sheet dialog has to dirty the roll like any other change.
        Notes.PropertyChanged += (_, _) => { MarkRollDirty(); OnPropertyChanged(nameof(ArchivalSummary)); };
        Loc.Changed += RetranslateText;
        _memoryRegistration = _hasCustomMemoryProbe ? null : Memory.Register(this);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _memoryRegistration?.Dispose();
        _patchIdleCts?.Cancel();
        _patchCts?.Cancel();
        ClearZoomSlots();
        lock (_deepWbGate)
            if (_deepWbUsers == 0) DisposeDeepWb();
        _dragSmall = _dragSource = null;
        CancelMeter();
        _darkroomTools.Dispose();
        _history.Dispose();
        _scopes.Dispose();
        _cinemaGallery.Dispose();
        _cinemaNodePreviews.Dispose();
        DisposeScopeSubscriptions();
        CancelAutoCrop();
        _frameAutoBatch?.Cancel();
        _previewWarmup.Dispose();
        _preparedPreviews.Clear();
        _filmPreviews.Clear();
        RenderTrace.SaveSummary();
        _renderCts?.Cancel();
        _thumbnails.Dispose();
        ClearThumbnails();
        while (_retired.TryDequeue(out var retired)) retired.Bmp.Dispose();
        ImageIo.ClearParentDecode();
        _tiles.Dispose();
        _autoSave.Discard();
        Loc.Changed -= RetranslateText;
        if (_colorManagement.IsValueCreated)
            _colorManagement.Value.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Re-resolve this view model's text after a language switch. One of these exists per run, so
    /// the static subscription in the constructor never needs unhooking.
    ///
    /// Only the IDLE text moves. A status line that reports something — 「已导出 12 帧」,
    /// 「自动 D-max = 2.031」, an exception message — describes an event that happened while the
    /// old language was in effect; restating it in the new one would be rewriting history, and
    /// half of these carry a number or a file name that no longer has a source to be rebuilt
    /// from. What must follow the switch is the text that is merely sitting there saying nothing
    /// has happened yet: those three labels are on screen from launch until the user acts, and in
    /// the empty-editor state they are most of what the window says.
    /// </summary>
    private void RetranslateText()
    {
        OnPropertyChanged(nameof(PreviewAccuracyStatusText));
        OnPropertyChanged(nameof(PreviewAccuracyToolTip));
        OnPropertyChanged(nameof(StandardContextSummary));
        OnPropertyChanged(nameof(CompareBeforeHint));
        OnPropertyChanged(nameof(ExposureTrackLabel));
        NotifyZoomDetailStatusChanged();
        OnPropertyChanged(nameof(AutoCropOutputHint));
        OnPropertyChanged(nameof(AutoCropSplitHintText));
        OnPropertyChanged(nameof(CropBatchDetectionLabel));
        NotifyAutoCropFailure();
        NotifyLensfunInfo();
        NotifyRollBroadcastHints();
        OnPropertyChanged(nameof(SmartCastFeedbackText));
        OnPropertyChanged(nameof(DeepWbInstallHint));
        OnPropertyChanged(nameof(SmartActionHint));
        OnPropertyChanged(nameof(RecalibrationNoticeText));
        NotifyCalibrationInfo();
        if (Frames.Count == 0) StatusText = EmptyRollPrompt;
        if (!LccAvailable) LccStatus = Loc.T("未载入平场校正");
        if (_calibrationDiagnosticsRollWide && _rollBaseCalibration is { } baseCalibration)
            UpdateCalibrationConfidence(
                baseCalibration, _rollHighlightCalibration, _rollUsedFallbackHighlight);
        else if (_calibrationDiagnosticsRollWide
                 && (_rollHighlightCalibration is not null || _rollUsedFallbackHighlight))
            UpdateHighlightConfidence(_rollHighlightCalibration, _rollUsedFallbackHighlight);
        else if (!_filmBaseSampled)
        {
            FilmBaseText = "";
            HighlightConfidenceText = "";
        }
        foreach (RollFrame f in Frames) f.RefreshText();
        NotifyHdrText();
        OnPropertyChanged(nameof(SaveStatusText));
        OnPropertyChanged(nameof(SaveStatusDetail));
        NotifyProjectDependencies();
        OnPropertyChanged(nameof(LegacyColorPipelineNotice));
        OnPropertyChanged(nameof(MigrationDialogText));
        OnPropertyChanged(nameof(PrintLutTargetNote));
    }

    /// <summary>The catalog entry for the open roll; null until something is imported.</summary>
    public Catalog.Roll? CurrentRoll => _roll;

    /// <summary>The 图库 module's state. Held here so both modules share one DataContext — they
    /// are two views of one session, not two windows.</summary>
    public LibraryViewModel Library { get; } = new();

    /// <summary>
    /// True = 图库 (the roll wall); false = 修片 (the editing view). Starts on the WALL: that is
    /// where a session begins — you pick a roll, or make one from the tile that leads it. Opening
    /// straight into an editing view with nothing loaded shows a set of controls that do nothing.
    /// Set to true up front rather than switched after the window appears, so there is no flash
    /// of the empty editor on the way in.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleHdrInWorkspace))]
    private bool _isLibraryMode = true;

    /// <summary>Show the roll wall. Flushes first: the wall is drawn from the catalog and the
    /// covers on disk, so a pending edit has to have landed before it is read back.</summary>
    public async Task EnterLibraryAsync()
    {
        await FlushRollAsync();
        await Library.RefreshAsync();
        IsLibraryMode = true;
    }

    /// <summary>Back to editing. Refuses when there is nothing open — an empty editing view with
    /// no roll is a dead end the user cannot get out of except by importing.</summary>
    public void EnterDevelop()
    {
        if (Frames.Count > 0) ActiveWorkbenchView = WorkbenchView.Develop;
    }

    /// <summary>Something about the open roll changed — schedule the write. The cover is derived
    /// from the same state, so it goes with it.</summary>
    private void MarkRollDirty()
    {
        _history.InvalidateSharing();
        MarkProjectDirty();
    }

    private void MarkProjectDirty()
    {
        if (_roll is null) return;
        _projectSession.MarkProjectDirty();
        _autoSave.MarkDirty();
    }

    /// <summary>
    /// The printed look or page proportion changed (印样窗口). Redraws the OPEN roll's cover; the other
    /// rolls' covers keep the look they were saved with until those rolls are next opened —
    /// re-covering the whole catalog would mean decoding every roll in it.
    /// </summary>
    public void OnSheetLayoutChanged() => MarkSheetDirty();

    /// <summary>Only the cover needs redrawing (more frames finished decoding).</summary>
    private void MarkSheetDirty()
    {
        if (_roll is null) return;
        _projectSession.MarkSheetDirty();
        _autoSave.MarkDirty();
    }

    /// <summary>Register a freshly loaded roll in the catalog and give it a project file. Titled
    /// after its source folder — the roll number is deliberately NOT used, because notes carry
    /// over between imports and a new roll would inherit the previous roll's number.</summary>
    private void RegisterRoll(IReadOnlyList<string> paths)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(paths[0])) ?? "";
        string title = dir.Length > 0 ? new DirectoryInfo(dir).Name : "";
        if (string.IsNullOrWhiteSpace(title)) title = Loc.T("未命名卷");

        _roll = new Catalog.Roll { Title = title, ProjectPath = Catalog.NewProjectPath(dir, title) };
        SyncRollEntry();
        _roll.ImportedAt = _roll.LastOpenedAt = DateTime.Now;
        Catalog.Upsert(_roll);
        _projectSession.BeginNewProject();
        NotifyProjectDependencies();
        _autoSave.MarkDirty();   // the first .ncproj lands on the next idle pause
    }

    /// <summary>Refresh the index entry's cached copy of what the roll list displays.</summary>
    private void SyncRollEntry()
    {
        if (_roll is null) return;
        _roll.RollNumber = Notes.RollNumber;
        _roll.FilmStock = Notes.FilmStock;
        _roll.CameraBody = Notes.CameraBody;
        _roll.DevDate = Notes.DevDate;
        _roll.FilmIso = Notes.FilmIso;
        _roll.DevLab = Notes.DevLab;
        _roll.DevProcess = Notes.DevProcess;
        _roll.Location = Notes.Location;
        _roll.Format = Notes.Format;
        _roll.FrameCount = Frames.Count;
        _roll.RenderWorkflow = CanChooseRenderWorkflow ? RenderWorkflow.ToString() : null;
        _roll.CalibrationLocked = CanChooseRenderWorkflow ? CalibrationLocked : null;
        _roll.HasCalibration = Frames.Count > 0 && Frames.All(frame => frame.HasCalibration);
        _roll.OverriddenFrameCount = CanChooseRenderWorkflow ? OverriddenFrameCount : null;
        _roll.ModifiedAt = DateTime.Now;
    }

    /// <summary>
    /// Snapshot the whole roll as a serialisable project. Runs on the UI thread — it folds the
    /// live control values into the current frame — and CLONES every frame's params, so the
    /// caller can hand the result to a background writer while editing continues.
    /// </summary>
    private Project.Data BuildProjectData()
    {
        CommitLiveParams(CurrentFrame);
        var data = new Project.Data
        {
            LoadedFormatVersion = _loadedFormatVersion,
            UseRelativePaths = _useRelativeProjectPaths,
            ColorPipelineVersion = _colorPipelineVersion,
            Meta = new Project.RollMeta
            {
                RollWorkflow = CanChooseRenderWorkflow ? _renderWorkflow : null,
                RollCalibration = CanChooseRenderWorkflow ? _rollCalibration.Clone() : null,
                CaptureWorkflow = _captureWorkflow,
                FilmSystemProfile = _filmSystemProfile,
                OpticalCalibrationStale = NeedsRecalibration && !_legacyCalibration,
                InputType = RollIsRaw ? "raw" : "tiff",
                SourcePath = _declaredPathA ? "A" : "B",
                TiffIsLinear = RollIsRaw
                    ? null
                    : TiffInputAssumptionPolicy.ToPersistedLinearFlag(_tiffInputAssumption),
                CalSourcePath = _calSourceDir,
                CalRgbPaths = _calRgbPaths is { Length: 3 } r
                    ? new Dictionary<string, string> { ["R"] = r[0], ["G"] = r[1], ["B"] = r[2] }
                    : null,
                LccPath = _lccSourcePath,
                LccEnabled = LccEnabled,
                BaseCalibration = _calibrationDiagnosticsRollWide && _rollBaseCalibration is { } bc
                    ? bc with { TBase = (double[])bc.TBase.Clone() }
                    : null,
                HighlightCalibration = _calibrationDiagnosticsRollWide && _rollHighlightCalibration is { } hc
                    ? hc with { Density = (double[])hc.Density.Clone() }
                    : null,
                UsedFallbackHighlight = _calibrationDiagnosticsRollWide && _rollUsedFallbackHighlight,
                CameraBody = Notes.CameraBody, FilmStock = Notes.FilmStock, FilmIso = Notes.FilmIso,
                RollNumber = Notes.RollNumber, DevLab = Notes.DevLab, DevProcess = Notes.DevProcess,
                DevDate = Notes.DevDate, Location = Notes.Location, RollNote = Notes.RollNote,
                Format = Notes.Format,
            },
        };
        foreach (RollFrame f in Frames)
            data.Frames.Add(new Project.Frame
            {
                SourcePath = f.Path, IsVirtual = f.IsVirtual, Params = f.Params.Clone(),
                PhysicalFrameId = f.PhysicalFrameId,
                CalibrationOverride = CanChooseRenderWorkflow ? f.Params.CalibrationOverride?.Clone() : null,
                SourceFingerprint = f.SourceFingerprint,
            });
        return data;
    }

    internal Func<string, Project.Data, string?, Task<string>> ProjectWriterAsync { get; set; }
        = (path, data, revision) => FileProjectStore.Instance.SaveIfUnchangedAsync(path, data, revision);

    /// <summary>Persist whatever went stale: the project file, the cover sheet, or both.</summary>
    private async Task AutoSaveAsync()
    {
        if (_roll is null || Frames.Count == 0) return;

        try
        {
            await _projectSession.SaveIfDirtyAsync(_roll.ProjectPath, BuildProjectData, ProjectWriterAsync, data =>
            {
                SyncRollEntry();
                Catalog.Upsert(_roll);
                RememberSourceFingerprints(data);
            });
        }
        catch (Exception ex)
        {
            StatusText = Loc.T("自动保存失败：") + ex.Message;
            throw;
        }

        if (_projectSession.TryBeginSheetUpdate())
        {
            // A cover is never worth failing the save over — but a silent failure means the roll
            // list quietly shows nothing, so say what happened.
            try { if (!await UpdateRollSheetAsync()) _projectSession.MarkSheetRetryNeeded(); }
            catch (Exception ex)
            {
                _projectSession.MarkSheetRetryNeeded();
                StatusText = Loc.T("印样封面更新失败：") + ex.Message;
                Console.Error.WriteLine("[sheet] " + ex);
            }
        }
    }

    /// <summary>
    /// Redraw the roll's cover contact sheet from the cached tiles and store it.
    ///
    /// Every frame is re-rendered, not just the edited one: a tile is ~320 px, so the whole roll
    /// costs a few milliseconds per frame on a worker, and tracking which cell went stale would
    /// buy nothing but a way to get it wrong. What must NOT happen here is a decode — hence tiles
    /// rather than <see cref="BuildContactThumbsAsync"/>, which walks the roll through
    /// <see cref="PreviewAsync"/> and re-decodes anything the preview cache has since evicted.
    ///
    /// Frames still waiting on their first decode get a flat placeholder cell; the warm-up marks
    /// the sheet dirty again as they land, so the cover completes itself.
    ///
    /// Returns false when the redraw was refused as a downgrade (see <see cref="MayWriteCover"/>) —
    /// the caller has to leave the sheet dirty so it is tried again once the roll is warm.
    /// </summary>
    private async Task<bool> UpdateRollSheetAsync()
    {
        var sources = new SourceSnapshot(Frames.Select(f => f.Path));
        if (BuildSheetCells() is not { } snapshot) return false;
        string rollId = _roll!.Id;
        if (!MayWriteCover(rollId)) return false;
        var opt = new SheetComposer.Options
        {
            Style = Settings.Current.SheetStyle, Aspect = Settings.Current.SheetAspect,
            Orientation = Settings.Current.SheetOrientation,
        };

        ColorPipelineVersion pipelineVersion = _colorPipelineVersion;
        List<ImageBuffer>? thumbs = await Task.Run(() => RenderSheetCells(snapshot.Cells, snapshot.Generation, pipelineVersion));
        if (thumbs is null) return false;
        SheetComposer.Grid grid = await Task.Run(() => SheetComposer.BuildGrid(thumbs, SheetLong(thumbs, opt), opt));
        if (snapshot.Generation != _tiles.Generation) return false;
        using RenderTargetBitmap composed = SheetComposer.Compose(grid, Notes, opt);   // UI thread
        ImageBuffer sheet = SheetComposer.ToBuffer(composed);

        sources.RequireCurrent();
        await Task.Run(() => SheetStore.Save(rollId, sheet));
        return true;
    }

    /// <summary>The same redraw, start to finish on the calling (UI) thread — for window close,
    /// where there is no time left to hop threads. ~150 ms for a 36-frame roll, which is the cost
    /// of not leaving yesterday's cover on the wall after an edit.</summary>
    private bool UpdateRollSheetNow()
    {
        if (BuildSheetCells() is not { } snapshot) return false;
        if (!MayWriteCover(_roll!.Id)) return false;
        var opt = new SheetComposer.Options
        {
            Style = Settings.Current.SheetStyle, Aspect = Settings.Current.SheetAspect,
            Orientation = Settings.Current.SheetOrientation,
        };
        List<ImageBuffer>? thumbs = RenderSheetCells(snapshot.Cells, snapshot.Generation, _colorPipelineVersion);
        if (thumbs is null) return false;
        SheetComposer.Grid grid = SheetComposer.BuildGrid(thumbs, SheetLong(thumbs, opt), opt);
        using RenderTargetBitmap composed = SheetComposer.Compose(grid, Notes, opt);
        SheetStore.Save(_roll!.Id, SheetComposer.ToBuffer(composed));
        return true;
    }

    /// <summary>
    /// A cover drawn while the roll is still decoding is full of placeholder cells. That is fine
    /// for a roll that has no cover yet — a fresh import fills its card in progressively — but it
    /// must never REPLACE a finished cover: reopening an untouched old project re-decodes the whole
    /// roll (tiles are session-local), and stepping back into 图库 during those seconds used to flush a
    /// half-empty sheet over the good one, blanking the bottom of the card.
    ///
    /// Refusing here costs nothing: the warm-up marks the sheet dirty when it finishes, so an edit
    /// made mid-decode still reaches the cover — just at the end of the decode instead of during it.
    /// </summary>
    private bool MayWriteCover(string rollId) => _thumbnails.IsRollWarm || !SheetStore.Exists(rollId);

    /// <summary>Snapshot tile keys and params on the UI thread. The render loads one tile at a time.</summary>
    private (List<(string? Key, FrameParams Params)> Cells, long Generation)? BuildSheetCells()
    {
        if (_roll is null || Frames.Count == 0) return null;
        long generation = _tiles.Generation;
        var cells = new List<(string? Key, FrameParams Params)>(Frames.Count);
        foreach (RollFrame f in Frames)
        {
            // A split frame's tile was cut from the source as that frame's region PLUS its margin,
            // so the stored whole-scan rect does not describe it — re-expressed against the box, or
            // the cover gets a crop of a crop. Same rule as RenderPreviewAsync / RenderThumbnailAsync.
            var margin = SplitCropOf(f);
            string key = PreviewKey(f.Path, margin);
            cells.Add((_tiles.Contains(key) ? key : null, ForRegion(f.Params.Clone(), f, margin)));
        }
        return cells.Any(c => c.Key is not null) ? (cells, generation) : null;
    }

    private List<ImageBuffer>? RenderSheetCells(
        List<(string? Key, FrameParams Params)> cells, long generation,
        ColorPipelineVersion pipelineVersion)
    {
        // Placeholder cells borrow a real tile's dimensions so the grid geometry (median aspect)
        // is the one the finished sheet will have.
        string sampleKey = cells.First(c => c.Key is not null).Key!;
        if (_tiles.Get(sampleKey, generation, promote: false) is not { } sampleTile) return null;
        ImageBuffer sample = sampleTile.Pixels;
        ImageBuffer? placeholder = null;
        var list = new List<ImageBuffer>(cells.Count);
        // The cover is an sRGB JPEG on an SDR card, so an HDR roll's cells are its SDR rendition
        // (D-031) — the extended render's numbers are linear and unbounded, and read as pixels
        // they would print a dark, clipped sheet.
        foreach (var (key, p) in cells)
        {
            if (key is null)
            {
                list.Add(placeholder ??= Placeholder(sample.Width, sample.Height));
                continue;
            }
            // A tile present in the snapshot must still be readable. Retain the old cover if
            // this generation was invalidated or if reading the temporary file failed.
            var tile = key == sampleKey ? sampleTile : _tiles.Get(key, generation, promote: false);
            if (tile is null) return null;
            list.Add(Pipeline.RenderSdrRendition(tile, p, pipelineVersion, ColorManagement).Pixels);
        }
        return list;
    }

    /// <summary>
    /// Never upscale a tile. The grid is ceil(sqrt(n)) columns wide, so a full 36-frame roll lands
    /// at roughly tile resolution at 2048 — but a SHORT roll would stretch 320 px cells to a
    /// thousand and print a blurry cover. Capping at cols × tile width gives a smaller cover at
    /// native sharpness, which is the right trade for a card.
    /// </summary>
    private static int SheetLong(IReadOnlyList<ImageBuffer> thumbs, SheetComposer.Options opt)
    {
        // Planned at the ceiling to learn the column count, then capped by it. The gaps scale
        // with maxLong, so which column count wins is all but scale-invariant — planning once at
        // the top and re-planning inside BuildGrid at the cap agree.
        int cols = SheetComposer.Plan(thumbs, SheetStore.MaxLong, opt).Cols;
        return Math.Min(SheetStore.MaxLong, cols * TileMaxEdge);
    }

    /// <summary>A cell for a frame that has not been decoded yet — flat, in the sheet's own
    /// gap colour, so it reads as an empty slot rather than a black frame.</summary>
    private static ImageBuffer Placeholder(int w, int h)
    {
        float[] gap = SheetTheme.For(Settings.Current.SheetStyle).GapRgb;
        var buf = new ImageBuffer(w, h, new float[w * h * 3]);
        for (int i = 0; i < buf.Data.Length; i += 3)
        {
            buf.Data[i] = gap[0]; buf.Data[i + 1] = gap[1]; buf.Data[i + 2] = gap[2];
        }
        return buf;
    }

    /// <summary>Write a pending edit out right now (roll switch, export, shutdown). False when
    /// the write failed and the roll is still dirty — a caller about to REPLACE the roll's state
    /// must then keep it, or the unsaved edits are gone with nothing on disk to show for them.</summary>
    public Task<bool> FlushRollAsync() => _autoSave.FlushAsync();

    /// <summary>
    /// The flush before a roll is replaced. A failed write is reported and the switch is refused:
    /// the edits are only in memory, and the load about to happen throws memory away.
    /// </summary>
    private async Task<bool> FlushBeforeSwitchAsync()
    {
        if (await FlushRollAsync()) return true;
        // AutoSaveAsync has just put the reason on the status line; add what it means here.
        StatusText += Loc.T("——未切换卷，以免丢失这些修改");
        return false;
    }

    /// <summary>
    /// Asked when a project's negatives are not where it left them: gets the number of missing
    /// frames and the first missing file's name, returns a folder to look in, or null to open the
    /// roll as-is. Supplied by the window — this is a file picker, which a view model has no
    /// business owning.
    /// </summary>
    public Func<int, string, Task<string?>>? AskRelinkFolder;
    public Func<int, Task<bool>>? ConfirmUnverifiedRelink;

    private async Task<bool> ApproveRelinkAsync(Project.Data data, string folder)
    {
        int unverified = data.Frames.Where(f => !f.IsVirtual && f.SourceFingerprint is null &&
                !File.Exists(f.SourcePath) && File.Exists(Path.Combine(folder, Path.GetFileName(f.SourcePath))))
            .Select(f => f.SourcePath).Distinct().Count();
        return unverified == 0 || (ConfirmUnverifiedRelink is { } confirm && await confirm(unverified));
    }

    /// <summary>Ask where the negatives went, and re-point the project at them. The matching
    /// itself is <see cref="Project.Relink"/> — data surgery, testable without a file picker.
    /// Returns true when paths changed: that is the ONE thing a load may write back.</summary>
    private async Task<bool> RelinkIfMissingAsync(Project.Data data)
    {
        IReadOnlyList<string> missing = Project.MissingSources(data);
        if (missing.Count == 0 || AskRelinkFolder is null) return false;

        string? folder = await AskRelinkFolder(missing.Count, Path.GetFileName(missing[0]));
        if (string.IsNullOrEmpty(folder)) return false;
        if (!await ApproveRelinkAsync(data, folder)) return false;

        int found = Project.Relink(data, folder);
        if (found == 0) { StatusText = Loc.T("没有找到内容指纹匹配的底片，请检查所选目录。"); return false; }

        StatusText = Loc.F($"已重新定位 {found}/{missing.Count} 个源文件");
        return true;   // the new paths have to be written back, or the fix is lost on exit
    }

    /// <summary>Reopen a roll from the catalog.</summary>
    public async Task OpenRollAsync(Catalog.Roll roll)
    {
        if (roll.Missing)
        {
            StatusText = Loc.F($"工程文件不存在：{roll.ProjectPath}");
            return;
        }
        // The roll that is already open is not reloaded — it is on screen, warm, and its edits
        // are in memory. Reading the file back would replace all of that with whatever the last
        // write managed to capture: stepping out to 图库 and straight back in used to throw away
        // every edit since the previous idle-pause save (and re-decode the whole roll to do it).
        // The flush still runs, so the file catches up with the screen.
        if (_roll is { } open && open.Id == roll.Id && Frames.Count > 0)
        {
            await FlushRollAsync();
            return;
        }
        await OpenProjectAsync(roll.ProjectPath);
    }

    /// <summary>Point the autosave at <paramref name="path"/>, reusing that project's existing
    /// catalog entry if it has one and registering it if it does not — opening a .ncproj from
    /// anywhere is how a roll gets adopted into the catalog.</summary>
    private void AdoptProject(string path)
    {
        _roll = Catalog.ByProjectPath(path) ?? new Catalog.Roll
        {
            Title = Path.GetFileNameWithoutExtension(path),
            ProjectPath = Path.GetFullPath(path),
            ImportedAt = DateTime.Now,
        };
        SyncRollEntry();
        _roll.LastOpenedAt = DateTime.Now;
        Catalog.Upsert(_roll);
    }
}
