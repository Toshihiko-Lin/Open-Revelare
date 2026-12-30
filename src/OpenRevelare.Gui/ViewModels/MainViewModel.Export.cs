using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Core;
using OpenRevelare.Gui.Interop;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Presentation;

namespace OpenRevelare.Gui.ViewModels;

/// <summary>
/// <see cref="MainViewModel"/> —— 全分辨率导出。
/// </summary>
public partial class MainViewModel
{
    // ── Export (full resolution) ────────────────────────────────────────────────
    public async Task ExportAsync(string path, ExportOptions opt)
    {
        if (CurrentFrame is not { } frame || !HasImage) return;
        if (!CanExportProject([frame], opt)) return;
        if (!TryBeginLongTask(Loc.T("正在导出 …"), out var owner)) return;
        CancellationToken ct = owner.Token;
        try
        {
            opt = opt.Clone();
            opt.IsDiNegativeHandoff = CanChooseRenderWorkflow;
            opt.RenderWorkflow = RenderWorkflow;
            FrameParams p = BuildParams();
            string srcPath = frame.Path;
            // Overwrite stays the rule for a single export: the save dialog already asked, and the
            // format came from the options dialog rather than being guessed from the extension.
            FrameParams ep = ForExport(p, opt);
            ColorPipelineVersion pipelineVersion = _colorPipelineVersion;
            TiffInputAssumption tiffInputAssumption = _tiffInputAssumption;
            var exportBox = SplitCropOf(frame);
            await PreparePhotoExportAsync();
            JpegIO.JpegFit? fit = await Task.Run(() =>
            {
                if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } outDir) ExportFile.CleanupStale(outDir);
                return ExportPhoto(srcPath, exportBox, ep, path, opt, pipelineVersion, tiffInputAssumption, ct);
            }, ct);
            StatusText = Loc.F($"已导出：{Path.GetFileName(path)} · {opt.Summary()}") + DescribeFit(fit);
        }
        catch (OperationCanceledException) { StatusText = Loc.T("导出已取消"); }
        catch (Exception ex)
        {
            StatusText = Loc.T("导出失败：") + ex.Message;
        }
        finally { EndPhotoExport(owner); }
    }

    private bool _photoExportActive;
    private TaskCompletionSource? _patchExportWait;

    private async Task PreparePhotoExportAsync()
    {
        _photoExportActive = true;
        CancelAccurateSettle();
        ClearAccurateSource();
        _patchIdleCts?.Cancel();
        _patchCts?.Cancel();
        _patchQueued = null;
        if (_patchRunning)
        {
            _patchExportWait = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await _patchExportWait.Task;
            _patchExportWait = null;
        }
        await _accurateSettleLane.WaitAsync();
        _accurateSettleLane.Release();
        _patchDirty = false;
        ClearZoomSlots();
    }

    private void EndPhotoExport(CancellationTokenSource owner)
    {
        _photoExportActive = false;
        EndLongTask(owner);
        ReleaseBulkBuffers();
    }

    // ══ Sharp patch (local full-resolution zoom) ════════════════════════════════
    //
    // The cached preview is box-downsampled 6× on a 60 MP frame, so zooming magnifies preview
    // pixels and invents nothing — focus, grain and sharpness are simply not visible in the GUI.
    // Past a zoom threshold the view asks for the visible slice to be re-rendered from the
    // ORIGINAL pixels (RegionRender), and blits it over the corresponding part of the preview.
    //
    // Ported from the Python GUI's _HiresWorker, including the two things that make it feel
    // right rather than merely correct: the request carries a pan margin so small movements
    // reuse the patch, and the RESULT carries the rectangle it actually covers — the request is
    // rounded to whole displayed pixels, and blitting against the asked-for rect instead of the
    // realised one lands the patch fractionally off, where it shimmers against the preview.

    /// <summary>A rendered patch and the normalised rect of the displayed frame it covers.</summary>
    public sealed record SharpPatch(
        Bitmap Image,
        RenderedFrame Frame,
        PresentationScene Scene,
        double X,
        double Y,
        double W,
        double H);

    // Property is `Patch`, not `SharpPatch` — a generated property may not share its name
    // with the type it holds.
    [ObservableProperty] private SharpPatch? _patch;

    partial void OnPatchChanging(SharpPatch? oldValue, SharpPatch? newValue)
    {
        if (!ReferenceEquals(oldValue?.Image, newValue?.Image)) Retire(oldValue?.Image);
    }

    public bool IsSharpPatchLoading => _patchRunning;
    public void RefreshPrintLuts() => RefreshPrintLuts(_lutFolder ?? Settings.LutDir);
    internal void RefreshPrintLuts(string folder)
    {
        if (!ShowPrintLutPicker)
        {
            ScanLutLibrary(folder);
            _printLutListDirty = true;
            NotifyLutCategories();
            return;
        }
        RebuildPrintLutList(IsCinemaDiWorkflow && !IsFilmPrint ? "" : _storedPrintLut, true, folder);
        if (IsCinemaDiWorkflow)
        {
            ClearGallery();
            NotifyCreativeLook();
        }
    }
    public bool HasZoomDetailStatus => _patchRunning || (Patch is not null && ShouldPresentSharpPatch(ShowClipping, ShowSprocketMask));
    public string ZoomDetailStatusText => _patchRunning ? Loc.T("加载原图…") : (Patch is not null && ShouldPresentSharpPatch(ShowClipping, ShowSprocketMask) ? Loc.T("原图细节") : "");
    private void NotifyZoomDetailStatusChanged()
    {
        OnPropertyChanged(nameof(IsSharpPatchLoading));
        OnPropertyChanged(nameof(HasZoomDetailStatus));
        OnPropertyChanged(nameof(ZoomDetailStatusText));
    }
    partial void OnPatchChanged(SharpPatch? value) { InvalidatePresentation(); NotifyZoomDetailStatusChanged(); }

    /// <summary>
    /// Preview-resolution diagnostic masks cannot truthfully describe the full-resolution patch.
    /// Keep the typed patch cached, but do not composite it until those diagnostics are hidden.
    /// </summary>
    internal static bool ShouldPresentSharpPatch(bool showClipping, bool showSprocketMask) =>
        !showClipping && !showSprocketMask;

    /// <summary>The most a patch may be grown past what is visible, per side. Beyond this the
    /// extra pixels stop buying seam-free pans and start being render time nobody sees.</summary>
    private const double MaxRoiGrowth = 1.7;

    /// <summary>
    /// Grow <paramref name="roi"/> about its centre to use up <see cref="RegionRender.MaxSourcePixels"/>,
    /// given that it currently costs <paramref name="cost"/> source pixels. Clamped to the frame
    /// and to <see cref="MaxRoiGrowth"/>; never shrinks.
    /// </summary>
    internal static RegionRender.Roi GrowRoiIntoBudget(RegionRender.Roi roi, long cost)
    {
        if (cost <= 0) return roi;
        double linear = Math.Min(MaxRoiGrowth, Math.Sqrt(RegionRender.MaxSourcePixels / (double)cost));
        if (linear <= 1.0) return roi;

        double w = Math.Min(1.0, roi.W * linear), h = Math.Min(1.0, roi.H * linear);
        double cx = roi.X + roi.W / 2, cy = roi.Y + roi.H / 2;
        // Centred, then slid back inside the frame — which is what keeps a patch near an edge as
        // wide as one in the middle rather than losing the half that fell outside.
        double x = Math.Clamp(cx - w / 2, 0, 1 - w);
        double y = Math.Clamp(cy - h / 2, 0, 1 - h);
        return new RegionRender.Roi(x, y, w, h);
    }

    private CancellationTokenSource? _patchCts;
    private int _patchToken;

    // Single-flight, with a trailing re-fire — the same shape as the source's _hires_pending.
    //
    // A wheel gesture is a dozen notches in a second and each one asks for a patch. Cancelling
    // the previous request is not enough: cancellation is only observed BETWEEN steps, so
    // several requests sail into the full-resolution decode together, and before the lock in
    // LoadFullLinear they each decoded their own ~690 MB copy. Measured: the process reached
    // 3.8 GB after one wheel gesture.
    //
    // So at most one render runs. Anything asked for while it does is remembered as the LATEST
    // wanted region and fired once, when the running one finishes — the intermediate zoom levels
    // the wheel passed through are never worth rendering anyway.
    private volatile bool _patchRunning;
    private RegionRender.Roi? _patchQueued;

    /// <summary>The decoded source rectangle the last patches were built from, kept so a small
    /// pan does not re-decode. Frame-space origin + the pixels.</summary>
    private sealed record RegionSlot(
        string Path,
        ColorPipelineVersion PipelineVersion,
        TiffInputAssumption TiffInputAssumption,
        WorkingFrame Working,
        int X0,
        int Y0,
        int X1,
        int Y1,
        SourceStamp Source);
    private volatile RegionSlot? _regionSlot;

    /// <summary>
    /// How much bigger than the strictly-needed rectangle to decode, as a fraction of its size
    /// on each side — the FLOOR, before <see cref="RegionSlotMaxPixels"/> grows it further. Pure
    /// pan buffer: the decode's unpack stage is whole-file and irreducible (~1.07 s of a 1.14 s
    /// region decode on a 60 MP ARW), so re-decoding for every nudge is what would make panning
    /// unusable — whereas the extra pixels cost almost nothing.
    /// </summary>
    private const double RegionPanMargin = 0.35;

    /// <summary>
    /// Ceiling on the decoded slice, in source pixels — and, because of where the time goes, the
    /// thing that decides how often pixel-peeping has to wait at all.
    ///
    /// A region decode is ~94% unpack, which is whole-file and cannot be narrowed: the crop box
    /// only saves demosaic and output. So the box costs almost the same whatever size it is, and
    /// decoding the SMALLEST box that satisfies the request is the worst of both — the same
    /// second of unpack, and a cache that the next pan or zoom-out immediately misses, buying
    /// another second. Decoding the LARGEST box the memory budget allows costs the same second
    /// once and then answers every subsequent request in the area for free.
    ///
    /// 16 MP is ~190 MB as float RGB, on the order of the full-resolution slot the export path
    /// already holds, and it only exists while the user is zoomed in. On a frame at or below it
    /// the whole file is taken in one go and nothing in that frame ever decodes twice.
    /// </summary>
    private const long RegionSlotMaxPixels = 16_000_000;

    /// <summary>
    /// Grow <paramref name="need"/> about its own centre to fill <see cref="RegionSlotMaxPixels"/>,
    /// clamped to the frame. Keeps the need's aspect so the slack is spread the way a pan is
    /// likely to use it, and never shrinks the request.
    /// </summary>
    internal static (int X0, int Y0, int X1, int Y1) ExpandToSlotBudget(
        (int X0, int Y0, int X1, int Y1) need, int frameW, int frameH)
    {
        long frame = (long)frameW * frameH;
        if (frame <= RegionSlotMaxPixels) return (0, 0, frameW, frameH);   // take it whole

        double w = Math.Max(1, need.X1 - need.X0), h = Math.Max(1, need.Y1 - need.Y0);
        // Area scales with the square of a linear factor applied to both sides.
        double grow = Math.Sqrt(RegionSlotMaxPixels / (w * h));
        if (grow <= 1.0) return need;

        double cx = (need.X0 + need.X1) / 2.0, cy = (need.Y0 + need.Y1) / 2.0;
        double hw = w * grow / 2.0, hh = h * grow / 2.0;
        int x0 = (int)Math.Max(0, Math.Floor(cx - hw)), y0 = (int)Math.Max(0, Math.Floor(cy - hh));
        int x1 = (int)Math.Min(frameW, Math.Ceiling(cx + hw)), y1 = (int)Math.Min(frameH, Math.Ceiling(cy + hh));
        // Clamping at one edge frees budget the other side can use, which is what keeps a patch
        // near a border as well cached as one in the middle.
        return (Math.Min(x0, need.X0), Math.Min(y0, need.Y0),
                Math.Max(x1, need.X1), Math.Max(y1, need.Y1));
    }

    /// <summary>
    /// The decoded slice covering <paramref name="need"/>, from the cache when it already does.
    /// Null means this source cannot be region-decoded and the caller should fall back.
    /// Runs on the patch worker thread; the slot is only touched from there and from the
    /// UI-thread invalidation points, which never overlap because patches are single-flight.
    /// </summary>
    private RegionSlot? RegionSliceFor(
        string path,
        (int X0, int Y0, int X1, int Y1) need,
        int frameW,
        int frameH,
        ColorPipelineVersion pipelineVersion,
        TiffInputAssumption tiffInputAssumption,
        int rawWhiteLevel)
    {
        using var regionTrace = RenderTrace.Scope("zoom.region-read");
        SourceStamp stamp = SourceStamp.Capture(path);
        if (_regionSlot is { } s && string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase)
            && s.Source == stamp
            && s.PipelineVersion == pipelineVersion
            && s.TiffInputAssumption == tiffInputAssumption
            && s.Working.Pixels.RawWhiteLevel == rawWhiteLevel
            && s.X0 <= need.X0 && s.Y0 <= need.Y0 && s.X1 >= need.X1 && s.Y1 >= need.Y1)
            return s;

        // A full-resolution decode may already be resident from dust analysis or a source that
        // cannot be region-decoded. Reuse it for requests covered by the same source grid.
        FullSlot? full;
        lock (_fullSlotGate) full = _fullSlot;
        if (full is { Box: null }
            && full.Source == stamp
            && string.Equals(full.Path, path, StringComparison.OrdinalIgnoreCase)
            && full.PipelineVersion == pipelineVersion
            && full.TiffInputAssumption == tiffInputAssumption
            && full.Working.Pixels.RawWhiteLevel == rawWhiteLevel
            // A split RAW preview may estimate the full-file grid from its region dimensions.
            // Reuse the full slot only when its dimensions agree with the requested grid.
            && full.Working.Pixels.Width == frameW
            && full.Working.Pixels.Height == frameH)
        {
            return _regionSlot = new RegionSlot(
                path, pipelineVersion, tiffInputAssumption, full.Working,
                0, 0, full.Working.Pixels.Width, full.Working.Pixels.Height, stamp);
        }

        int mw = (int)((need.X1 - need.X0) * RegionPanMargin);
        int mh = (int)((need.Y1 - need.Y0) * RegionPanMargin);
        int x0 = Math.Max(0, need.X0 - mw), y0 = Math.Max(0, need.Y0 - mh);
        int x1 = Math.Min(frameW, need.X1 + mw), y1 = Math.Min(frameH, need.Y1 + mh);
        // Then out to the memory budget: see RegionSlotMaxPixels for why bigger is cheaper here.
        (x0, y0, x1, y1) = ExpandToSlotBudget((x0, y0, x1, y1), frameW, frameH);

        var decoded = ImageIo.LoadWorkingRegion(
            path,
            x0,
            y0,
            x1 - x0,
            y1 - y0,
            frameW,
            frameH,
            pipelineVersion,
            ColorManagement,
            tiffInputAssumption,
            rawWhiteLevel);
        if (decoded is not ({ } working, int gx, int gy)) return null;
        stamp.RequireCurrent();
        DecodedSources.Track(working, stamp);
        return _regionSlot = new RegionSlot(
            path,
            pipelineVersion,
            tiffInputAssumption,
            working,
            gx,
            gy,
            gx + working.Pixels.Width,
            gy + working.Pixels.Height, stamp);
    }

    // True once a patch has actually been rendered, i.e. there is something to clean up. Editing
    // without ever zooming in must not trigger a compacting collection on every pause.
    private bool _patchDirty;
    private CancellationTokenSource? _patchIdleCts;

    /// <summary>
    /// Debounced tidy-up after the user stops pixel-peeping.
    ///
    /// Runs from EVERY exit of the patch path — a completed render, a request declined by the
    /// budget, and the patch being cleared — because they are not interchangeable. Compacting
    /// only at the end of a successful render missed the most common case entirely: zooming back
    /// OUT ends in requests the budget refuses, which return before the try/finally ever runs, so
    /// the garbage from the way in was never handed back (measured: 1.1 GB → 1.86 GB and stuck).
    ///
    /// Also drops the full-resolution frame itself once no patch is on screen. That is 690 MB for
    /// a 60 MP source, held purely so a NEXT patch or export need not decode again — worth
    /// keeping while zoomed in, not worth keeping while composing at fit. An export that follows
    /// simply decodes once more.
    /// </summary>
    private async void SchedulePatchCleanup()
    {
        if (_disposed || _photoExportActive || !_patchDirty) return;
        _patchIdleCts?.Cancel();
        var cts = new CancellationTokenSource();
        _patchIdleCts = cts;
        try { await Task.Delay(1500, cts.Token); } catch (OperationCanceledException) { return; }
        if (_disposed || cts != _patchIdleCts || _patchRunning || _patchQueued is not null || !_patchDirty) return;

        _patchDirty = false;
        if (Patch is null)
        {
            _regionSlot = null;
            lock (_fullSlotGate) _fullSlot = null;
        }
        ReleaseBulkBuffers();
    }

    /// <summary>Drop the patch — the preview underneath is authoritative again. Called whenever
    /// the render changes (any edit) or the user zooms back out.</summary>
    public void ClearSharpPatch()
    {
        _patchCts?.Cancel();
        _patchToken++;
        _patchQueued = null;   // whatever was waiting is for a view/render that no longer exists
        if (Patch is not null) Patch = null;
        if (_fullSlot is not null || _regionSlot is not null) _patchDirty = true;
        SchedulePatchCleanup();
    }

    /// <summary>
    /// Request a sharp patch covering <paramref name="roi"/> (normalised, in displayed-frame
    /// coordinates). Cheap to call repeatedly: a superseded request is cancelled, and one that
    /// would cost more than <see cref="RegionRender.MaxSourcePixels"/> is declined outright so
    /// the preview keeps standing in rather than the app stalling on a near-full-frame render.
    /// </summary>
    public async Task RequestSharpPatchAsync(RegionRender.Roi roi)
    {
        using var patchTrace = RenderTrace.Scope("zoom.patch.total");
        if (_photoExportActive || CurrentFrame is not { } frame || !HasImage) return;
        // The before-edits view strips Stage 2 from a chain the region renderer applies whole, so
        // there is no matching patch to render and the (soft) preview stands in. The NEGATIVE view
        // does have one — see the negative flag threaded below.
        // A full-grade region must never cover a bypassed monitor image.
        if (_showingBeforeEdits || ShowLogView || IsDiNodeTapActive || PreviewBypass != default) return;
        bool negative = _showingNegative;
        // Read on the UI thread, where CurrentFrame is safe to touch, and captured for the
        // background render — the patch must carry the same gain as the preview it lands on.
        double[]? negativeWb = negative ? CurrentNegativeWb() : null;

        var previewMargin = _previewMargin;
        FrameParams p = DiagnosticPreviewParams(WithDustReviewPreview(BuildParams()));
        if (previewMargin is not null) p = ForPreview(p).Clone();
        if (negative && IsDarkroomWorkflow) p.CropRect = null;
        string srcPath = frame.Path;
        int rawWhiteLevel = _previewLinear?.RawWhiteLevel ?? 0;
        int fullW, fullH;

        // Read dimensions before decoding so a wide ROI can be rejected cheaply. The TIFF
        // header gives the full size when only the split region is in the preview cache.
        if (_previews.Get(PreviewKey(srcPath, null)) is { } full)
            (fullW, fullH) = (full.SourceWidth, full.SourceHeight);
        else if (previewMargin is not null && !RawDecode.IsRawExtension(srcPath))
        {
            try { (fullW, fullH) = RasterInput.ReadSize(srcPath); }
            catch (Exception ex) { ReportRenderFailure(ex); return; }
        }
        else if ((previewMargin ?? SplitCropOf(frame)) is { } sp && _previews.Get(PreviewKey(srcPath, sp)) is { } part)
            (fullW, fullH) = ((int)Math.Round(part.SourceWidth / Math.Max(sp.W, 1e-9)),
                              (int)Math.Round(part.SourceHeight / Math.Max(sp.H, 1e-9)));
        else return;

        // Match the split decoder's rounded edges. Geometry, including the straighten pivot,
        // is local to this box and only the source read addresses the full-file grid.
        int boxX0 = 0, boxY0 = 0, frameW = fullW, frameH = fullH;
        if (previewMargin is { } margin)
        {
            boxX0 = Math.Max(0, (int)Math.Round(margin.X * fullW));
            boxY0 = Math.Max(0, (int)Math.Round(margin.Y * fullH));
            int boxX1 = Math.Min(fullW, (int)Math.Round((margin.X + margin.W) * fullW));
            int boxY1 = Math.Min(fullH, (int)Math.Round((margin.Y + margin.H) * fullH));
            frameW = boxX1 - boxX0;
            frameH = boxY1 - boxY0;
            if (frameW <= 0 || frameH <= 0) return;
        }
        long cost = RegionRender.SourcePixelsFor(frameW, frameH, p, roi);
        if (cost > RegionRender.MaxSourcePixels)
        {
            ClearSharpPatch();
            return;
        }
        // Spend whatever budget the visible area did not use on a WIDER patch. The patch's edge
        // is where the sharp render meets the soft preview, and that seam is visible: zoom out or
        // pan a little and the old patch no longer reaches the edge of the view, leaving a ring
        // of preview around a rectangle of real pixels. Pushing the edge off-screen is worth more
        // than the pixels cost, and at the deep zooms where a patch matters most the visible area
        // is a fraction of the ceiling — so the margin is widest exactly where the seam would
        // otherwise be most obvious.
        roi = GrowRoiIntoBudget(roi, cost);

        // One at a time; the newest request wins the queue slot.
        if (_patchRunning) { _patchQueued = roi; return; }
        _patchRunning = true;
        NotifyZoomDetailStatusChanged();

        _patchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _patchCts = cts;
        int tok = ++_patchToken;

        ColorPipelineVersion pipelineVersion = _colorPipelineVersion;
        TiffInputAssumption tiffInputAssumption = _tiffInputAssumption;
        var cachedFull = _fullSlot;
        bool needsDecode = cachedFull is null || cachedFull.Box is not null
                           || cachedFull.PipelineVersion != pipelineVersion
                           || cachedFull.TiffInputAssumption != tiffInputAssumption
                           || !string.Equals(cachedFull.Path, srcPath, StringComparison.OrdinalIgnoreCase);
        if (needsDecode) ReportBackground(Loc.T("载入全分辨率 …"));
        try
        {
            SourceStamp patchSource = SourceStamp.Capture(srcPath);
            var result = await Task.Run(() =>
            {
                RenderedRegion region;
                // Same bounds either way — the two views now share a geometry chain, so they
                // read the same rectangle of the same file. Kept as the named call because it
                // states which view is being asked for, and because getting this wrong is silent:
                // a region decode sized off the other view hands back a patch of somewhere else.
                var needBox = negative
                    ? RegionRender.RequiredSourceBoundsNegative(frameW, frameH, p, roi)
                    : RegionRender.RequiredSourceBounds(frameW, frameH, p, roi);
                var needFile = (X0: boxX0 + needBox.X0, Y0: boxY0 + needBox.Y0,
                                X1: boxX0 + needBox.X1, Y1: boxY0 + needBox.Y1);
                RegionSlot? slice = RegionSliceFor(
                    srcPath,
                    needFile,
                    fullW,
                    fullH,
                    pipelineVersion,
                    tiffInputAssumption,
                    rawWhiteLevel);
                cts.Token.ThrowIfCancellationRequested();
                if (slice is not null)
                {
                    region = RegionRender.RenderFromSlice(
                        slice.Working,
                        slice.X0 - boxX0,
                        slice.Y0 - boxY0,
                        frameW,
                        frameH,
                        p,
                        roi,
                        pipelineVersion,
                        ColorManagement,
                        negative,
                        negativeWb);
                }
                else
                {
                    // The DNG-Converter backend cannot region-decode. Fall back to the whole
                    // frame, which is what this path always used to do.
                    WorkingFrame full = LoadFullWorking(
                        srcPath,
                        pipelineVersion,
                        tiffInputAssumption);
                    cts.Token.ThrowIfCancellationRequested();
                    if (rawWhiteLevel > 0 && full.Pixels.RawWhiteLevel != rawWhiteLevel) return null;
                    if (previewMargin is null)
                    {
                        region = RegionRender.Render(full, p, roi, pipelineVersion, ColorManagement,
                            negative, negativeWb);
                    }
                    else
                    {
                        ImageBuffer pixels = full.Pixels;
                        int x0 = Math.Clamp(needFile.X0, 0, pixels.Width);
                        int y0 = Math.Clamp(needFile.Y0, 0, pixels.Height);
                        int width = Math.Min(needFile.X1, pixels.Width) - x0;
                        int height = Math.Min(needFile.Y1, pixels.Height) - y0;
                        if (width <= 0 || height <= 0) return null;
                        var cropped = new ImageBuffer(width, height).InheritSourceFrom(pixels);
                        for (int y = 0; y < height; y++)
                            Array.Copy(pixels.Data, ((y0 + y) * pixels.Width + x0) * 3,
                                cropped.Data, y * width * 3, width * 3);
                        region = RegionRender.RenderFromSlice(full.WithPixels(cropped),
                            needBox.X0, needBox.Y0, frameW, frameH, p, roi,
                            pipelineVersion, ColorManagement, negative, negativeWb);
                    }
                }
                cts.Token.ThrowIfCancellationRequested();
                PresentationScene scene = ConvertPreviewScene(region.Frame);
                RegionRender.Roi realised = region.Realised;
                return new SharpPatch(
                    BuildFallbackBitmap(region.Frame, scene),
                    region.Frame,
                    scene,
                    realised.X,
                    realised.Y,
                    realised.W,
                    realised.H);
            }, cts.Token);

            if (tok != _patchToken || cts.IsCancellationRequested || !ReferenceEquals(CurrentFrame, frame) || !patchSource.IsCurrent)
            { result?.Image.Dispose(); return; }
            if (result is not null) { Patch = result; _patchDirty = true; }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { StatusText = Loc.T("局部全分辨率渲染失败：") + ex.Message; }
        finally
        {
            _patchRunning = false;
            if (_disposed) ClearZoomSlots();
            else if (Patch is null && (_regionSlot is not null || _fullSlot is not null)) _patchDirty = true;
            NotifyZoomDetailStatusChanged();
            _patchExportWait?.TrySetResult();
            if (needsDecode) ReportBackground("");

            if (_patchQueued is { } next)
            {
                // Fire the newest region that arrived while this one was busy. AFTER
                // _patchRunning is cleared, so the re-entry takes the normal path. No compaction
                // mid-burst — the next render would only re-dirty the heap.
                _patchQueued = null;
                _ = RequestSharpPatchAsync(next);
            }
            else
            {
                // Burst over — tidy up once the user has actually stopped moving. A patch
                // allowed the full MaxSourcePixels budget allocates a few hundred megabytes of
                // intermediates (source slice, distortion copy, inverted frame, output), all
                // dead once the bitmap exists and all on a heap the runtime never compacts by
                // itself: three zoom cycles walked the process from 1.3 GB to 2.1 GB.
                SchedulePatchCleanup();
            }
        }
    }

}
