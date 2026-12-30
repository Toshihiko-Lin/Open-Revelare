using OpenRevelare.Application;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Services;

/// <summary>
/// Image load + preview-downsample helpers for the GUI, all in the linear-light
/// domain Core works in. Load dispatch mirrors the CLI's <c>LoadLinear</c>: RAW
/// files go through LibRaw (UniWB); raster inputs are converted to linear light.
/// </summary>
public static class ImageIo
{
    /// <summary>
    /// File dialog filter patterns for all supported RAW and raster inputs.
    ///
    /// Each extension is listed in BOTH cases, because the dialog's matching is not
    /// case-insensitive everywhere: Win32 and GTK fold case for us, but macOS hands these to
    /// NSOpenPanel, which does NOT. Cameras write the upper-case form constantly (Canon .CR2,
    /// Nikon .NEF, Hasselblad .3FR), so the lower-case-only list left mac users looking at
    /// their own negatives greyed out — while <see cref="RawDecode.IsRawExtension"/>, which
    /// compares OrdinalIgnoreCase, would have decoded them happily. A file the decoder accepts
    /// must never be a file the picker refuses to show.
    /// </summary>
    public static readonly string[] OpenPatterns =
        RasterInput.SupportedExtensions
            .SelectMany(e => new[] { "*" + e, "*" + e.ToUpperInvariant() })
            .ToArray();

    // Import warm-up, calibration, thumbnails, and export share the same memory budget.
    private static readonly RuntimeMemoryCoordinator Memory = RuntimeMemoryCoordinator.Shared;
    private static readonly DecodeScheduler Scheduler = new(() => Settings.Current.DecodeConcurrency,
        policyProvider: () => Memory.Limits,
        preTrim: bytes => Memory.PreLargeDecodeTrim(bytes, Memory.Limits.DecodeReserveBytes));

    private static readonly ParentDecodeCache Parents = new();

    // One process-wide pool, independent of how many editor windows are open.
    static ImageIo() => Memory.Register(new DecodePools());

    private sealed class DecodePools : IRuntimeMemoryParticipant
    {
        public void ApplyLimits(MemoryLimits limits) => Parents.ApplyLimit(limits.ParentBytes);
        public void TrimForPressure() => Parents.TrimForPressure();
        public void ReleaseRuntimeCaches() => Parents.Clear();
        public RuntimePoolSnapshot Snapshot()
        {
            var running = Scheduler.Snapshot();
            return new(Parent: Parents.Snapshot().ResidentBytes, InFlightDecodeCount: running.Count,
                InFlightDecodeBytes: running.Bytes);
        }
    }
    internal static void ClearParentDecode() => Parents.Clear();
    internal static void SwitchParentSource(string path) => Parents.SwitchSource(path);

    // Only consider a parent if the header fits the budget. Large TIFFs stay on streaming
    // scanlines, and large RAWs keep the decoder's native region path.
    private static ParentDecodeCache.Parent? ParentFor(string path, int maxEdge, ColorPipelineVersion version,
        IColorManagementEngine engine, TiffInputAssumption assumption)
    {
        if (Parents.Limit == 0) return null;
        Parents.SwitchSource(path);
        bool raw = RawDecode.IsRawExtension(path);
        long pixels;
        if (raw) pixels = RawDecode.EstimateDecodePixels(path);
        else
        {
            if (!RasterInput.IsPhoto(path) && !TiffIO.IsCompressed(path))
            {
                Parents.Clear();
                return null;
            }
            var size = RasterInput.ReadSize(path);
            pixels = (long)size.Width * size.Height;
        }
        var settings = Settings.Current;
        var key = new ParentDecodeCache.Key(SourceStamp.Capture(path), version, assumption,
            settings.DecodeBackend, settings.FbddMode, maxEdge);
        long bytes = checked(pixels * 12);
        if (bytes <= 0 || bytes > Parents.Limit) { Parents.Clear(); return null; }
        // Take the scheduler slot before joining a pending decode. An exclusive export must
        // never wait on a lazy factory that is itself waiting for the export to release.
        return Gated(raw ? RawDecodeBytes(path, maxEdge == 0 || key.Backend == RawDecode.RawBackend.Dng, bytes) : RasterFullBytes(path),
            () => Parents.GetOrDecode(key, bytes, () =>
        {
            WorkingFrame frame;
            if (raw && maxEdge > 0)
            {
                var (images, w, h) = RawDecode.DecodeRawDownsampled(path, key.Backend, key.Fbdd,
                    [int.MaxValue], RawDecode.Demosaic.Preview);
                frame = RawDecode.AdmitRawWorking(images[0], path, key.Backend.ToString(), key.Fbdd, "strip preview");
                return new ParentDecodeCache.Parent(frame, w, h);
            }
            frame = raw ? RawDecode.DecodeRawWorking(path, key.Backend, key.Fbdd, out _)
                : RasterInput.LoadWorkingRegion(path, (0, 0, 1, 1), 0, assumption, version, engine,
                    maxEdge > 0 ? TransformPrecision.Preview : TransformPrecision.Exact);
            return new ParentDecodeCache.Parent(frame, frame.Pixels.Width, frame.Pixels.Height);
        }));
    }

    public static int PreviewWorkers => Scheduler.PreviewWorkers;

    public static (int AutoPreview, int AutoFull, long? FreeBytes) AutoConcurrencyInfo() =>
        Scheduler.AutoConcurrencyInfo();

    private static T Gated<T>(long slotBytes, Func<T> decode) => Scheduler.RunDecode(slotBytes, decode);

    internal static bool CanShareDecodeSlot(int running, int limit, long runningBytes, long required, long budget) =>
        DecodeScheduler.CanShareDecodeSlot(running, limit, runningBytes, required, budget);

    internal static T RunPhotoExport<T>(CancellationToken ct, Func<T> export) =>
        Scheduler.RunExclusiveExport(ct, export);

    /// <summary>
    /// A full-quality decode of <paramref name="path"/>: the RAW slot for RAW, the file's own
    /// size for a raster — see <see cref="RasterFullBytes"/> for why the fixed slot could not stand
    /// in for it.
    /// </summary>
    private static T GatedFull<T>(string path, Func<T> decode, long outputBytes = 0)
    {
        Parents.SwitchSource(path);
        return SourceStamp.ReadStable(path, () =>
            Gated(RawDecode.IsRawExtension(path) ? RawDecodeBytes(path, full: true, outputBytes) : RasterFullBytes(path), decode));
    }

    /// <summary>Bill all requested outputs plus the decoder workspace for this source layout.</summary>
    private static T GatedPreview<T>(string path, int[] maxEdges, Func<T> decode)
        => SourceStamp.ReadStable(path, () =>
        {
            Parents.SwitchSource(path);
            long outputBytes = maxEdges.Sum(edge => checked(12L * Math.Max(0, edge) * Math.Max(0, edge)));
            bool raw = RawDecode.IsRawExtension(path);
            if (maxEdges.Any(edge => edge <= 0))
            {
                long pixels;
                if (raw) pixels = RawDecode.EstimateDecodePixels(path);
                else
                {
                    var (width, height) = RasterInput.ReadSize(path);
                    pixels = (long)width * height;
                }
                outputBytes = checked(outputBytes + 12 * pixels * maxEdges.Count(edge => edge <= 0));
            }
            long bytes = raw
                ? RawDecodeBytes(path, Settings.Current.DecodeBackend == RawDecode.RawBackend.Dng, outputBytes)
                : RasterInput.IsPhoto(path) ? checked(RasterFullBytes(path) + outputBytes)
                : EstimateTiffDecodeBytes(path, outputBytes);
            return Gated(bytes, decode);
        });

    private static long RawDecodeBytes(string path, bool full, long outputBytes = 0)
    {
        try
        {
            var (pixels, canHalfSize) = RawDecode.EstimateDecodeInfo(path);
            return EstimateRawDecodeBytes(pixels, new FileInfo(path).Length, full, outputBytes,
                canHalfSize, RawDecode.EffectiveSourceCacheCapacity);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leave source failures to the decoder, which owns the error message.
            return EstimateRawDecodeBytes(0, 0, full, outputBytes);
        }
    }

    internal static long EstimateRawDecodeBytes(long pixels, long sourceBytes, bool full, long outputBytes,
        bool canHalfSize = false, long effectiveRawCacheCap = 256L << 20)
    {
        long buffered = effectiveRawCacheCap > 0 && sourceBytes <= effectiveRawCacheCap ? sourceBytes : 0;
        bool half = !full && canHalfSize && pixels is > 0 and < 160_000_000;
        long native = pixels > 0 ? checked(pixels * (half ? 8 : 26))
            : sourceBytes is >= 0 and < (1L << 20) ? 0 : DecodeScheduler.FullSlotBytes;
        return checked((64L << 20) + buffered + native + outputBytes);
    }

    internal static long EstimateTiffDecodeBytes(string path, long outputBytes) =>
        checked((64L << 20) + outputBytes + TiffIO.EstimateDecodeInfo(path).ReaderBytes);

    /// <summary>
    /// A full-resolution decode of one rectangle of <paramref name="path"/>: its share of the
    /// frame, since a TIFF window streams and holds only its own pixels.
    /// </summary>
    private static T GatedTiffRegion<T>(string path, (double X, double Y, double W, double H) rect,
        Func<T> decode, CancellationToken ct = default)
    {
        return SourceStamp.ReadStable(path, () =>
        {
            if (RasterInput.IsPhoto(path)) return Gated(RasterFullBytes(path), decode);
            var (width, height) = RasterInput.ReadSize(path);
            var region = SourceRegion.Resolve(rect, width, height).Pixels;
            return Scheduler.RunDecode(EstimateTiffDecodeBytes(path, checked(12L * region.Width * region.Height)), decode, ct);
        });
    }

    // Bypass ParentFor even for compressed TIFFs. The source window is already snapped
    // to file pixels and no parent decode should outlive the band.
    internal static WorkingFrame LoadWorkingTiffPixelRectExact(string path, int x, int y, int w, int h,
        int fileWidth, int fileHeight, ColorPipelineVersion version, IColorManagementEngine engine,
        TiffInputAssumption assumption, CancellationToken ct)
    {
        var rect = Normalised((x, y, w, h), fileWidth, fileHeight);
        return GatedTiffRegion(path, rect, () => RasterInput.LoadWorkingRegion(path, rect, 0,
            assumption, version, engine, TransformPrecision.Exact), ct);
    }

    // RAW and photo inputs require a full decode. Take a cancellable scheduler slot
    // without inserting a second full-resolution copy into the parent cache.
    internal static (WorkingFrame Working, SourceRegion Region) LoadExactPreviewSource(string path,
        (double X, double Y, double W, double H)? box, ColorPipelineVersion version, IColorManagementEngine engine,
        TiffInputAssumption assumption, RawDecode.RawBackend backend, RawDecode.FbddMode fbdd,
        long estimatedBytes, CancellationToken ct)
    {
        bool raw = RawDecode.IsRawExtension(path);
        long bytes = Math.Max(estimatedBytes, raw ? RawDecodeBytes(path, full: true) : RasterFullBytes(path));
        return SourceStamp.ReadStable(path, () => Scheduler.RunDecode(bytes, () =>
        {
            ct.ThrowIfCancellationRequested();
            if (raw && box is { } crop)
            {
                var (pixels, region) = RawDecode.DecodeRawRegionExact(path, backend, fbdd, crop, out bool fallback);
                return (RawDecode.AdmitRawWorking(pixels, path, fallback ? $"{backend}->LibRaw fallback" :
                    backend.ToString(), fbdd, "full-quality region decode"), region);
            }
            var full = raw ? RawDecode.DecodeRawWorking(path, backend, fbdd, out _)
                : RasterInput.LoadWorkingFrame(path, assumption, version, engine);
            ct.ThrowIfCancellationRequested();
            var window = SourceRegion.Resolve(box ?? (0, 0, 1, 1), full.Pixels.Width, full.Pixels.Height);
            return (box is null ? full : full.WithPixels(Geometry.ApplyCrop(full.Pixels, window.Bounds)), window);
        }, ct));
    }

    private static long RasterFullBytes(string path)
    {
        var (w, h) = RasterInput.ReadSize(path);
        return RasterInput.IsPhoto(path) ? checked((64L << 20) + 24L * w * h)
            : EstimateTiffDecodeBytes(path, checked(12L * w * h));
    }

    /// <summary>Load any supported file into a linear ImageBuffer (RAW → LibRaw/UniWB,
    /// otherwise a raster decoded to linear light). RAW honours the user's backend + FBDD preferences.</summary>
    public static ImageBuffer LoadLinear(string path) => GatedFull(path, () =>
    {
        if (!RawDecode.IsRawExtension(path)) return RasterInput.LoadLinear(path, inputIsSrgb: false);
        var s = Settings.Current;
        return RawDecode.DecodeRaw(path, s.DecodeBackend, s.FbddMode, out _);
    });

    /// <summary>
    /// Versioned, typed decode boundary used by the editor/export pipeline. TIFF input honours the
    /// exact embedded ICC through the app-owned CMM in ManagedV2; RAW remains explicitly
    /// uncharacterized because no camera characterization has been selected.
    /// </summary>
    public static WorkingFrame LoadWorking(
        string path,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement,
        TiffInputAssumption tiffInputAssumption) => GatedFull(path, () =>
    {
        RequirePipelineVersion(pipelineVersion);
        ArgumentNullException.ThrowIfNull(colorManagement);
        if (!RawDecode.IsRawExtension(path))
        {
            return RasterInput.LoadWorkingFrame(
                path,
                tiffInputAssumption,
                pipelineVersion,
                colorManagement);
        }

        var settings = Settings.Current;
        return RawDecode.DecodeRawWorking(
            path,
            settings.DecodeBackend,
            settings.FbddMode,
            out _);
    });

    /// <summary>Board measurement and preview share source reading/unpacking, with independent
    /// full AHD and half-size processing. Both outputs retain their established pixel recipes.</summary>
    internal static (WorkingFrame Full, WorkingFrame Preview, int SourceWidth, int SourceHeight) LoadWorkingWithPreview(
        string path, int maxEdge, ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement, TiffInputAssumption tiffInputAssumption,
        Action<WorkingFrame, int, int>? previewReady = null) => GatedFull(path, () =>
    {
        RequirePipelineVersion(pipelineVersion);
        ArgumentNullException.ThrowIfNull(colorManagement);
        if (!RawDecode.IsRawExtension(path)) throw new NotSupportedException("Shared unpack requires a RAW source.");
        var settings = Settings.Current;
        var backend = settings.DecodeBackend;
        var fbdd = settings.FbddMode;
        WorkingFrame? admitted = null;
        var (full, preview, width, height) = RawDecode.DecodeRawWithPreview(path, backend, fbdd, maxEdge, out bool fellBack, (pixels, w, h) =>
        {
            admitted = RawDecode.AdmitRawWorking(pixels, path, backend.ToString(), fbdd, $"preview decode; max-edge={maxEdge}");
            previewReady?.Invoke(admitted, w, h);
        });
        string fullBackend = fellBack ? $"{backend}->LibRaw fallback" : backend.ToString();
        return (RawDecode.AdmitRawWorking(full, path, fullBackend, fbdd, "full-quality decode"),
            admitted ?? RawDecode.AdmitRawWorking(preview, path, backend.ToString(), fbdd, $"preview decode; max-edge={maxEdge}"),
            width, height);
    }, checked(12L * maxEdge * maxEdge));

    /// <summary>
    /// Centre-ROI channel mean of a full-quality decode — the Path A calibration frames' entire
    /// contribution. Streams off the decoder rather than decoding to a full float frame and then
    /// averaging a fifth of it; the mean is identical (see <see cref="RawDecode.RoiMeanFull"/>).
    /// </summary>
    public static double[] RoiMeanFull(string path)
    {
        if (RasterInput.IsPhoto(path)) return DecoupleCalibration.RoiMean(LoadLinear(path));
        if (!RawDecode.IsRawExtension(path))
        {
            // Only the ROI is decoded — the same pixels RoiMean would have read out of the whole
            // frame, summed in the same order — so the TIFF is never resident in full.
            var (w, h) = TiffIO.ReadTiffSize(path);
            var (rect, whole) = RoiPixels(w, h);
            return whole
                ? GatedFull(path, () => DecoupleCalibration.RoiMean(TiffIO.LoadTiff(path, inputIsSrgb: false)))
                : GatedTiffRegion(path, Normalised(rect, w, h), () => DecoupleCalibration.MeanAll(
                    TiffIO.LoadTiffRegionExact(path, inputIsSrgb: false, rect)));
        }
        return GatedFull(path, () =>
        {
            var s = Settings.Current;
            return RawDecode.RoiMeanFull(path, s.DecodeBackend, s.FbddMode);
        });
    }

    /// <summary>
    /// The pixel rectangle <see cref="DecoupleCalibration.RoiMean"/> averages — the central
    /// 40–60% by the same truncating arithmetic — or the whole frame when that would be empty.
    /// </summary>
    private static ((int X, int Y, int W, int H) Rect, bool Whole) RoiPixels(int w, int h)
    {
        int r0 = (int)(h * 0.4), r1 = (int)(h * 0.6);
        int c0 = (int)(w * 0.4), c1 = (int)(w * 0.6);
        if (r0 >= r1 || c0 >= c1) return ((0, 0, w, h), true);
        return ((c0, r0, c1 - c0, r1 - r0), false);
    }

    private static (double X, double Y, double W, double H) Normalised((int X, int Y, int W, int H) px, int w, int h)
        => ((double)px.X / w, (double)px.Y / h, (double)px.W / w, (double)px.H / h);

    /// <summary>Versioned counterpart used by calibration so profiled TIFF samples are measured
    /// in the same linear working domain as their content frames.</summary>
    public static double[] RoiMeanFull(
        string path,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement,
        TiffInputAssumption tiffInputAssumption)
    {
        RequirePipelineVersion(pipelineVersion);
        ArgumentNullException.ThrowIfNull(colorManagement);
        if (!RawDecode.IsRawExtension(path))
        {
            // As above: the ROI alone, off the typed decoder.
            var (w, h) = RasterInput.ReadSize(path);
            var (rect, whole) = RoiPixels(w, h);
            if (whole)
            {
                return GatedFull(path, () => DecoupleCalibration.RoiMean(RasterInput.LoadWorkingFrame(
                    path, tiffInputAssumption, pipelineVersion, colorManagement).Pixels));
            }
            var slice = LoadWorkingRegion(
                path, rect.X, rect.Y, rect.W, rect.H, w, h, pipelineVersion, colorManagement, tiffInputAssumption)
                ?? throw new InvalidOperationException($"could not region-decode TIFF: {path}");
            return DecoupleCalibration.MeanAll(slice.Slice.Pixels);
        }

        return GatedFull(path, () =>
        {
            var settings = Settings.Current;
            return RawDecode.RoiMeanFull(path, settings.DecodeBackend, settings.FbddMode);
        });
    }

    /// <summary>
    /// Per-channel high percentile (default 99.9%) via a 1024-bin histogram over [0,1].
    /// Used as a "brightest region" reference: the film base is the most transmissive
    /// part of a negative, so a t_base sample far below this almost certainly missed it.
    /// </summary>
    public static double[] BrightReference(ImageBuffer img, double pct = 0.999)
    {
        const int bins = 1024;
        var hist = new int[3, bins];
        float[] d = img.Data;
        int n = img.PixelCount;
        for (int p = 0; p < n; p++)
            for (int c = 0; c < 3; c++)
            {
                int b = (int)(d[p * 3 + c] * bins);
                if (b < 0) b = 0; else if (b >= bins) b = bins - 1;
                hist[c, b]++;
            }
        var refv = new double[3];
        long target = (long)(n * (1.0 - pct));
        for (int c = 0; c < 3; c++)
        {
            long acc = 0; int bin = bins - 1;
            for (; bin > 0; bin--) { acc += hist[c, bin]; if (acc >= target) break; }
            refv[c] = (bin + 0.5) / bins;
        }
        return refv;
    }

    /// <summary>
    /// Load a file straight to preview size, at the requested long edges (one decode, one buffer
    /// per edge), plus the SOURCE dimensions.
    ///
    /// This exists instead of "decode, then downsample" because the intermediate full-resolution
    /// float frame is the single largest allocation the application makes — 288 MB at 24 MP, over
    /// 500 MB at 42 MP — and on the import path several of those are in flight at once. For RAW it
    /// is never materialised: the box average is taken directly off LibRaw's 16-bit output, which
    /// is bit-identical to averaging the float frame (same order, same arithmetic) while cutting
    /// the per-decode peak by that whole buffer.
    ///
    /// A TIFF is streamed the same way: the box average is taken scanline by scanline off the
    /// decoder (<see cref="TiffIO.LoadTiffPreviews"/>), bit-identical to boxing the full frame,
    /// which is never allocated. A whole Flextight strip is 1.5–2.3 GB as float; that WAS the
    /// case that ran an 8 GB machine out of memory.
    /// </summary>
    public static (ImageBuffer[] Previews, int SourceWidth, int SourceHeight) LoadPreviews(
        string path, params int[] maxEdges) => GatedPreview(path, maxEdges, () =>
    {
        if (RasterInput.IsPhoto(path))
        {
            var full = RasterInput.LoadLinear(path, inputIsSrgb: false);
            return (maxEdges.Select(edge => edge > 0 ? Resample.Box(full, edge) : full).ToArray(), full.Width, full.Height);
        }
        if (!RawDecode.IsRawExtension(path))
        {
            var (fullW, fullH) = TiffIO.ReadTiffSize(path);
            ImageBuffer[] outs = TiffIO.LoadTiffPreviews(path, inputIsSrgb: false, maxEdges);
            return (outs, fullW, fullH);
        }
        var s = Settings.Current;
        // Half-size, not a demosaic. Everything this produces is on its way through a box
        // downsample to a 1600 px preview, and a box average is exactly the operation that
        // destroys the detail a demosaic exists to protect. The export path (LoadLinear) and the
        // Path A calibration ROI (RoiMeanFull) stay on full AHD — see RawDecode.Demosaic for the
        // measured impact on the Stage-1 numbers.
        return RawDecode.DecodeRawDownsampled(path, s.DecodeBackend, s.FbddMode, maxEdges,
                                              RawDecode.Demosaic.Preview);
    });

    /// <summary>Typed/versioned preview decode. Every returned downsample keeps the exact source
    /// admission and profile identity of the full working frame.</summary>
    public static (WorkingFrame[] Previews, int SourceWidth, int SourceHeight) LoadWorkingPreviews(
        string path,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement,
        TiffInputAssumption tiffInputAssumption,
        params int[] maxEdges) => GatedPreview(path, maxEdges, () =>
    {
        RequirePipelineVersion(pipelineVersion);
        ArgumentNullException.ThrowIfNull(colorManagement);
        if (maxEdges.Length == 0)
            throw new ArgumentException("At least one preview edge is required.", nameof(maxEdges));

        if (!RawDecode.IsRawExtension(path))
        {
            // Streamed: every size off one pass, none of them via the full-resolution frame.
            // PREVIEW precision: these pixels are looked at and measured, never written out, so
            // a profiled file takes the CMM's fast 16-bit path (~4x on a matrix-shaper profile)
            // and agrees with the exact decode to ~1e-4 — see TransformPrecision.
            var (fullW, fullH) = RasterInput.ReadSize(path);
            WorkingFrame[] previews = RasterInput.LoadWorkingRegionBatch(
                path,
                [new((0, 0, 1, 1), maxEdges)],
                tiffInputAssumption,
                pipelineVersion,
                colorManagement,
                TransformPrecision.Preview);
            return (previews, fullW, fullH);
        }

        var settings = Settings.Current;
        var (pixels, width, height) = RawDecode.DecodeRawDownsampled(
            path,
            settings.DecodeBackend,
            settings.FbddMode,
            maxEdges,
            RawDecode.Demosaic.Preview);
        var typed = new WorkingFrame[pixels.Length];
        for (int index = 0; index < pixels.Length; index++)
        {
            typed[index] = RawDecode.AdmitRawWorking(
                pixels[index],
                path,
                settings.DecodeBackend.ToString(),
                settings.FbddMode,
                $"preview decode; max-edge={maxEdges[index]}");
        }
        return (typed, width, height);
    });

    /// <summary>
    /// Decode ONE RECTANGLE of a source at full resolution — the sharp-patch path.
    ///
    /// Null when this source cannot be region-decoded (a TIFF). Both RAW backends work: the
    /// DNG one crops the cached linear DNG. Goes through the same admission gate as every other
    /// decode — far cheaper than a full frame, but still holds LibRaw buffers.
    /// </summary>
    public static (ImageBuffer Slice, int X0, int Y0)? LoadRegion(
        string path, int x, int y, int w, int h, int frameW, int frameH)
    {
        if (!RawDecode.IsRawExtension(path)) return null;
        var s = Settings.Current;
        return GatedFull(path, () => RawDecode.DecodeRawRegion(path, s.DecodeBackend, s.FbddMode,
                                                     x, y, w, h, frameW, frameH));
    }

    /// <summary>
    /// Typed counterpart of <see cref="LoadRegion"/>. A TIFF answers too: the rectangle is
    /// streamed at full resolution (<see cref="TiffIO.LoadWorkingRegion"/>), the same pixels as
    /// the whole decode cut to that rectangle, holding only the rectangle — so the sharp patch
    /// on a scan no longer needs the whole file resident. Null only for the DNG-Converter
    /// backend, whose linear sources come back whole.
    /// </summary>
    public static (WorkingFrame Slice, int X0, int Y0)? LoadWorkingRegion(
        string path,
        int x,
        int y,
        int width,
        int height,
        int frameWidth,
        int frameHeight,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement,
        TiffInputAssumption tiffInputAssumption, int rawWhiteLevel = 0)
    {
        RequirePipelineVersion(pipelineVersion);
        ArgumentNullException.ThrowIfNull(colorManagement);
        if (frameWidth <= 0 || frameHeight <= 0 || width <= 0 || height <= 0) return null;
        var bounds = Normalised((x, y, width, height), frameWidth, frameHeight);
        var cached = SourceStamp.ReadStable(path, () => ParentFor(path, 0, pipelineVersion, colorManagement, tiffInputAssumption));
        if (cached is not null && cached.FullWidth == frameWidth && cached.FullHeight == frameHeight &&
            (rawWhiteLevel == 0 || rawWhiteLevel == cached.Frame.Pixels.RawWhiteLevel) &&
            x >= 0 && y >= 0 && x < frameWidth && y < frameHeight)
            return (cached.Slice(bounds, 0).Working, x, y);
        if (!RawDecode.IsRawExtension(path))
        {
            WorkingFrame slice = GatedTiffRegion(path, bounds, () => RasterInput.LoadWorkingRegion(
                path,
                bounds,
                maxEdge: 0,
                tiffInputAssumption,
                pipelineVersion,
                colorManagement));
            return (slice, x, y);
        }
        var settings = Settings.Current;
        return GatedFull<(WorkingFrame Slice, int X0, int Y0)?>(path, () =>
        {
            var decoded = RawDecode.DecodeRawRegion(
                path,
                settings.DecodeBackend,
                settings.FbddMode,
                x,
                y,
                width,
                height,
                frameWidth,
                frameHeight,
                whiteLevel: rawWhiteLevel);
            if (decoded is not { } region) return null;
            return (
                RawDecode.AdmitRawWorking(
                    region.Slice,
                    path,
                    settings.DecodeBackend.ToString(),
                    settings.FbddMode,
                    "sharp-region decode"),
                region.X0,
                region.Y0);
        });
    }

    /// <summary>Single-edge <see cref="LoadPreviews"/>.</summary>
    public static (ImageBuffer Preview, int SourceWidth, int SourceHeight) LoadPreview(string path, int maxEdge)
    {
        var (outs, w, h) = LoadPreviews(path, maxEdge);
        return (outs[0], w, h);
    }

    public static (WorkingFrame Preview, int SourceWidth, int SourceHeight) LoadWorkingPreview(
        string path,
        int maxEdge,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement,
        TiffInputAssumption tiffInputAssumption)
    {
        var (previews, width, height) = LoadWorkingPreviews(
            path,
            pipelineVersion,
            colorManagement,
            tiffInputAssumption,
            maxEdge);
        return (previews[0], width, height);
    }

    /// <summary>
    /// Preview of ONE normalised sub-rectangle, cropped from the source BEFORE downsampling —
    /// what a frame that shares its file with other negatives needs to look sharp on screen.
    ///
    /// The reported source size is the RECTANGLE's size in source pixels, not the file's: it is
    /// what the caller means by "how big is this frame really", and the crop-overlay maths reads
    /// it that way.
    /// </summary>
    public static (ImageBuffer Preview, int SourceWidth, int SourceHeight) LoadPreviewRegion(
        string path, (double X, double Y, double W, double H) rect, int maxEdge) => GatedPreview(path, [maxEdge], () =>
    {
        if (RawDecode.IsRawExtension(path))
        {
            // Virtual copies with different crops use region previews for RAW too. The caller
            // rebases its crop into this region, so returning the whole file here misframes it.
            var settings = Settings.Current;
            return RawDecode.DecodeRawRegionDownsampled(
                path, settings.DecodeBackend, settings.FbddMode, rect, maxEdge);
        }

        if (RasterInput.IsPhoto(path))
        {
            var photo = RasterInput.LoadLinear(path, inputIsSrgb: false);
            var area = SourceRegion.Resolve(rect, photo.Width, photo.Height).Pixels;
            return (Resample.BoxRegion(photo, rect, maxEdge), area.Width, area.Height);
        }
        ImageBuffer region = TiffIO.LoadTiffRegion(path, rect, inputIsSrgb: false, maxEdge);
        // Taken from the file's own dimensions rather than back-computed from the returned
        // buffer: the box factor truncates, so that route loses up to a factor's worth of pixels.
        var (fullW, fullH) = TiffIO.ReadTiffSize(path);
        var window = SourceRegion.Resolve(rect, fullW, fullH).Pixels;
        return (region, window.Width, window.Height);
    });

    /// <summary>
    /// Region previews crop before box reduction. Uncompressed scans stream rows. Compressed
    /// and camera sources can share a bounded parent with the same colour and decode recipe.
    /// </summary>
    public static (WorkingFrame Preview, int SourceWidth, int SourceHeight) LoadWorkingPreviewRegion(
        string path,
        (double X, double Y, double W, double H) rect,
        int maxEdge,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement,
        TiffInputAssumption tiffInputAssumption) => SourceStamp.ReadStable(path, () =>
    {
        RequirePipelineVersion(pipelineVersion);
        ArgumentNullException.ThrowIfNull(colorManagement);
        if (ParentFor(path, maxEdge, pipelineVersion, colorManagement, tiffInputAssumption) is { } parent)
        {
            return SlicePreview(parent, path, rect, maxEdge);
        }
        return GatedPreview(path, [maxEdge], () =>
        {
            if (RawDecode.IsRawExtension(path))
            {
                var settings = Settings.Current;
                var (pixels, regionWidth, regionHeight) = RawDecode.DecodeRawRegionDownsampled(
                    path,
                    settings.DecodeBackend,
                    settings.FbddMode,
                    rect,
                    maxEdge);
                WorkingFrame working = RawDecode.AdmitRawWorking(
                    pixels,
                    path,
                    settings.DecodeBackend.ToString(),
                    settings.FbddMode,
                    $"region preview {rect}; max-edge={maxEdge}");
                return (working, regionWidth, regionHeight);
            }

            var (fullW, fullH) = RasterInput.ReadSize(path);
            WorkingFrame preview = RasterInput.LoadWorkingRegion(
                path,
                rect,
                maxEdge,
                tiffInputAssumption,
                pipelineVersion,
                colorManagement,
                TransformPrecision.Preview);   // looked at and measured, never written — see above
            // The file's own dimensions rather than back-computed from the returned buffer: the box
            // factor truncates, so that route loses up to a factor's worth of pixels.
            var window = SourceRegion.Resolve(rect, fullW, fullH).Pixels;
            return (preview, window.Width, window.Height);
        });
    });

    private static (WorkingFrame Preview, int SourceWidth, int SourceHeight) SlicePreview(
        ParentDecodeCache.Parent parent, string path, (double X, double Y, double W, double H) rect, int maxEdge)
    {
        var (slice, source) = parent.Slice(rect, maxEdge);
        if (RawDecode.IsRawExtension(path))
            slice = RawDecode.AdmitRawWorking(slice.Pixels, path, Settings.Current.DecodeBackend.ToString(),
                Settings.Current.FbddMode, $"region preview {rect}; max-edge={maxEdge}");
        return (slice, source.Pixels.Width, source.Pixels.Height);
    }

    /// <summary>Several cells share RAW decoding or TIFF colour conversion. The memory gate
    /// accounts for every output, including narrow crops that cannot be box-reduced.</summary>
    internal static (WorkingFrame Preview, int SourceWidth, int SourceHeight)[] LoadWorkingPreviewBatch(
        string path,
        (double X, double Y, double W, double H)?[] rects,
        int maxEdge,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement,
        TiffInputAssumption tiffInputAssumption)
    {
        ArgumentNullException.ThrowIfNull(rects);
        ArgumentNullException.ThrowIfNull(colorManagement);
        RequirePipelineVersion(pipelineVersion);
        if (maxEdge <= 0) throw new ArgumentOutOfRangeException(nameof(maxEdge));
        Parents.SwitchSource(path);
        if (rects.Length == 0) throw new ArgumentException("At least one crop is required.", nameof(rects));
        // Warm-up submits adjacent cells in small batches. Retain the same parent across
        // batches and foreground reads, leaving whole-file requests on the regular path.
        if (rects.All(r => r.HasValue))
        {
            var slices = SourceStamp.ReadStable(path, () =>
            {
                var parent = ParentFor(path, maxEdge, pipelineVersion, colorManagement, tiffInputAssumption);
                if (parent is null) return null;
                long bytes = checked((long)maxEdge * maxEdge * 12 * rects.Length + parent.Frame.Pixels.Data.LongLength * 4);
                return Gated(bytes, () => rects.Select(r => SlicePreview(parent, path, r!.Value, maxEdge)).ToArray());
            });
            if (slices is not null) return slices;
        }
        if (!RawDecode.IsRawExtension(path))
            return LoadWorkingTiffPreviewBatch(path, rects, maxEdge, pipelineVersion, colorManagement, tiffInputAssumption);

        var settings = Settings.Current;
        var backend = settings.DecodeBackend;
        var fbdd = settings.FbddMode;
        long outputBytes = checked((long)maxEdge * maxEdge * 12 * rects.Length);
        return SourceStamp.ReadStable(path, () => Gated(
            RawDecodeBytes(path, backend == RawDecode.RawBackend.Dng, outputBytes), () =>
        {
            var decoded = RawDecode.DecodeRawPreviewBatch(path, backend, fbdd, rects, maxEdge);
            var results = new (WorkingFrame, int, int)[decoded.Length];
            for (int i = 0; i < decoded.Length; i++)
            {
                var (pixels, width, height) = decoded[i];
                string kind = rects[i] is { } rect
                    ? $"region preview {rect}; max-edge={maxEdge}" : $"preview decode; max-edge={maxEdge}";
                results[i] = (RawDecode.AdmitRawWorking(pixels, path, backend.ToString(), fbdd, kind), width, height);
            }
            return results;
        }));
    }

    /// <summary>Stream several TIFF crops through the same decoder and colour transform.</summary>
    internal static (WorkingFrame Preview, int SourceWidth, int SourceHeight)[] LoadWorkingTiffPreviewBatch(
        string path,
        (double X, double Y, double W, double H)?[] rects,
        int maxEdge,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement,
        TiffInputAssumption tiffInputAssumption)
    {
        ArgumentNullException.ThrowIfNull(rects);
        ArgumentNullException.ThrowIfNull(colorManagement);
        RequirePipelineVersion(pipelineVersion);
        if (maxEdge <= 0) throw new ArgumentOutOfRangeException(nameof(maxEdge));
        Parents.SwitchSource(path);
        if (rects.Length == 0) throw new ArgumentException("At least one crop is required.", nameof(rects));
        if (RawDecode.IsRawExtension(path)) throw new NotSupportedException("TIFF batches require a raster source.");
        return SourceStamp.ReadStable(path, () =>
        {
            var (width, height) = RasterInput.ReadSize(path);
            var requests = new TiffIO.RegionRequest[rects.Length];
            var windows = new System.Drawing.Rectangle[rects.Length];
            long bytes = RasterInput.IsPhoto(path) ? checked((long)width * height * 24 + (64L << 20))
                : EstimateTiffDecodeBytes(path, 0);
            for (int i = 0; i < rects.Length; i++)
            {
                var rect = rects[i] ?? (0, 0, 1, 1);
                windows[i] = SourceRegion.Resolve(rect, width, height).Pixels;
                int w = windows[i].Width, h = windows[i].Height;
                int factor = Resample.BoxFactor(w, h, maxEdge);
                bytes = checked(bytes + (long)(w / factor) * (h / factor) * 12);
                requests[i] = new TiffIO.RegionRequest(rect, maxEdge);
            }
            return Gated(bytes, () =>
            {
                WorkingFrame[] frames = RasterInput.LoadWorkingRegionBatch(path, requests, tiffInputAssumption,
                    pipelineVersion, colorManagement, TransformPrecision.Preview);
                var result = new (WorkingFrame, int, int)[frames.Length];
                for (int i = 0; i < frames.Length; i++)
                    result[i] = (frames[i], windows[i].Width, windows[i].Height);
                return result;
            });
        });
    }

    /// <summary>
    /// One rectangle of a TIFF at FULL resolution, typed — what <see cref="LoadWorking"/> then
    /// <see cref="Geometry.ApplyCrop"/> would give, pixel for pixel, holding only the rectangle.
    /// Null for RAW, which has its own region decoder (<see cref="LoadWorkingRegion"/>).
    /// </summary>
    public static WorkingFrame? LoadWorkingTiffRegionFull(
        string path,
        (double X, double Y, double W, double H) rect,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement,
        TiffInputAssumption tiffInputAssumption)
    {
        RequirePipelineVersion(pipelineVersion);
        ArgumentNullException.ThrowIfNull(colorManagement);
        if (RawDecode.IsRawExtension(path)) return null;
        return GatedTiffRegion(path, rect, () => RasterInput.LoadWorkingRegion(
            path,
            rect,
            maxEdge: 0,
            tiffInputAssumption,
            pipelineVersion,
            colorManagement));
    }

    /// <summary>Decode a split cell and report the exact file-space window occupied by its pixels.</summary>
    public static (WorkingFrame Working, int FullWidth, int FullHeight,
        (double X, double Y, double W, double H) ActualBounds) LoadWorkingRegionFull(
        string path, (double X, double Y, double W, double H) rect, ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement, TiffInputAssumption tiffInputAssumption)
    {
        RequirePipelineVersion(pipelineVersion);
        ArgumentNullException.ThrowIfNull(colorManagement);
        var parent = SourceStamp.ReadStable(path, () => ParentFor(path, 0, pipelineVersion, colorManagement, tiffInputAssumption));
        if (parent is not null)
        {
            var (slice, region) = parent.Slice(rect, 0);
            return (slice, region.FullWidth, region.FullHeight, region.Bounds);
        }
        return DecodeStripRegion(path, rect, pipelineVersion, colorManagement, tiffInputAssumption);
    }

    // Direct TIFF export must never promote a region request to a full-strip allocation.
    internal static (WorkingFrame Working, int FullWidth, int FullHeight,
        (double X, double Y, double W, double H) ActualBounds) DecodeStripRegion(
        string path, (double X, double Y, double W, double H) rect, ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement, TiffInputAssumption tiffInputAssumption)
    {
        if (!RawDecode.IsRawExtension(path))
            return SourceStamp.ReadStable(path, () =>
            {
                var (width, height) = RasterInput.ReadSize(path);
                var region = SourceRegion.Resolve(rect, width, height);
                var working = LoadWorkingTiffRegionFull(path, rect, pipelineVersion, colorManagement, tiffInputAssumption)
                    ?? throw new IOException("Source changed during region decode.");
                return (working, width, height, region.Bounds);
            });

        return GatedFull(path, () =>
        {
            var backend = Settings.Current.DecodeBackend;
            var fbdd = Settings.Current.FbddMode;
            var (pixels, region) = RawDecode.DecodeRawRegionExact(path, backend, fbdd, rect, out bool fellBack);
            var working = RawDecode.AdmitRawWorking(pixels, path,
                fellBack ? $"{backend}->LibRaw fallback" : backend.ToString(), fbdd, "full-quality region decode");
            return (working, region.FullWidth, region.FullHeight, region.Bounds);
        });
    }

    private static void RequirePipelineVersion(ColorPipelineVersion version)
    {
        if (!Enum.IsDefined(version))
            throw new ArgumentOutOfRangeException(nameof(version), version, "Unknown colour pipeline version.");
    }
}
