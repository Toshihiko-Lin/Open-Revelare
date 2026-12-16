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

    // ── Decode admission control ────────────────────────────────────────────────
    //
    // A single decode in flight costs several times the finished frame: the file bytes LibRaw
    // reads from, its unpacked Bayer data, its demosaiced working image, the 16-bit result, and
    // whatever the caller builds from it. Measured on a 60 MP Sony ARW at full quality that is
    // ~129 MB Bayer + ~518 MB demosaic workspace + ~388 MB result ≈ 1.0 GB resident at the
    // peak, hence <see cref="FullSlotBytes"/>. A PREVIEW decode is a different animal: it is
    // half-size (2×2 binning, no demosaic workspace), so an 80 MP ORF peaks around 500 MB and
    // a 24 MP frame well under 200 MB — <see cref="PreviewSlotBytes"/>. The gate weighs each
    // decode by which it is, because the import is all previews and sizing those as if they
    // were exports left two thirds of the machine idle.
    //
    // ONE gate shared by every entry point here — import warm-up, calibration, thumbnails and
    // export all draw on the same physical memory, so counting them separately is how you get
    // three "safe" limits multiplying into an unsafe total.
    //
    // The budget is RE-EVALUATED as work arrives rather than fixed at startup, and it is sized
    // from memory that is actually FREE, not from total RAM. Those are different questions: a
    // 48 GB workstation with a browser, a game and Lightroom open may have 4 GB left, and the
    // old rule — a fixed three slots chosen once from TotalAvailableMemoryBytes — would happily
    // start three 1 GB decodes into it. Re-checking also means a long import backs off when
    // something else on the machine grows, and opens back up when it exits.
    //
    // The defaults below are for unknown RAW dimensions. Recognized files are charged for the
    // source bytes, sensor grid and outputs. Full-size TIFFs use their own header as well.
    private const long FullSlotBytes = 1_200L << 20;     // ~1.2 GB per in-flight full-quality RAW decode
    private const long PreviewSlotBytes = 512L << 20;    // ~0.5 GB per in-flight half-size preview
    private const long ReserveBytes = 2L << 30;          // leave the OS and the rest of the app room
    private const int HardCap = 8;                       // beyond this, decode is not the bottleneck
    private const int LimitRefreshMs = 1500;

    private static readonly object GateLock = new();
    private static int _inFlight;
    private static long _inFlightBytes;
    private static int _waitingExports;
    private static bool _exportActive;
    [ThreadStatic] private static bool _ownsExport;
    private static long _cachedBudget;   // bytes available to decodes; see the guard below
    private static bool _budgetKnown;
    private static long _budgetStamp;

    /// <summary>
    /// How many decode workers a roll-wide pass should run: the user's override, else most of
    /// the cores. LibRaw's unpack is single-threaded per file, so the roll only gets faster by
    /// running files side by side — measured on a 6-core/12-thread machine with 80 MP ORFs,
    /// 2 workers gave 1.28 s a frame and 8 gave 0.46 s. Two cores are left for the UI and the
    /// downsample's own parallel loop. This is the number of workers ASKING; the memory gate
    /// below still decides how many are admitted at once.
    /// </summary>
    public static int PreviewWorkers
    {
        get
        {
            int manual = Settings.Current.DecodeConcurrency;
            return manual > 0
                ? Math.Clamp(manual, 1, HardCap)
                : Math.Clamp(Environment.ProcessorCount * 2 / 3, 2, HardCap);
        }
    }

    /// <summary>The user's fixed concurrency, or 0 for automatic.</summary>
    private static int ManualLimit() => Math.Clamp(Settings.Current.DecodeConcurrency, 0, HardCap);

    /// <summary>Bytes the gate may hand out in total right now, refreshed briefly — this is
    /// consulted on every decode and, on Windows, each probe is a syscall.</summary>
    /// <remarks>
    /// <c>_budgetKnown</c> is load-bearing, not a nicety: relying on the timestamp alone to
    /// catch the first call does not work, because any sentinel far in the past makes
    /// <c>now - _budgetStamp</c> overflow, which wraps NEGATIVE and reads as "cache is fresh".
    /// </remarks>
    private static long CurrentBudget()
    {
        long now = Environment.TickCount64;
        if (_budgetKnown && now - _budgetStamp < LimitRefreshMs) return _cachedBudget;
        long budget = AutoBudget(_inFlightBytes);
        // Start each wave with a sample taken before its first allocation. In-flight estimates
        // approximate memory already consumed on later samples, so they can lower this ceiling
        // but cannot expand it while decodes may still be allocating.
        _cachedBudget = _budgetKnown ? Math.Min(_cachedBudget, budget) : budget;
        _budgetKnown = true;
        _budgetStamp = now;
        return _cachedBudget;
    }

    /// <summary>Free memory less a reserve, with the decodes already in flight added back — they
    /// have themselves consumed free memory, so the probe is self-correcting and the figure
    /// describes total concurrency rather than "how much MORE fits".</summary>
    private static long AutoBudget(long runningBytes = 0)
    {
        if (SystemMemory.TryGetAvailableBytes(out long free))
            return free + runningBytes - ReserveBytes;

        // No free-memory API (macOS): fall back to the old total-based rule, expressed in
        // full-quality slots so it stays as conservative as it was.
        double gb = SystemMemory.TotalBytes() / (1024.0 * 1024 * 1024);
        int slots = Math.Clamp(Math.Min(gb < 12 ? 1 : gb < 24 ? 2 : 3, Environment.ProcessorCount), 1, HardCap);
        return slots * FullSlotBytes;
    }

    /// <summary>For 偏好设置: how many preview decodes and how many full-quality ones 自动 would
    /// admit right now, and the free memory it read to decide (null when the platform cannot
    /// report it and the total-based fallback is in use).</summary>
    public static (int AutoPreview, int AutoFull, long? FreeBytes) AutoConcurrencyInfo()
    {
        long budget = AutoBudget();
        int cap = Math.Min(Environment.ProcessorCount, HardCap);
        int preview = (int)Math.Clamp(budget / PreviewSlotBytes, 1, cap);
        int full = (int)Math.Clamp(budget / FullSlotBytes, 1, cap);
        return (preview, full, SystemMemory.TryGetAvailableBytes(out long f) ? f : null);
    }

    /// <summary>Run <paramref name="decode"/> once the gate admits a decode of
    /// <paramref name="slotBytes"/>. Free memory limits concurrency even with a manual count.
    /// A single decode can proceed so an oversized estimate cannot strand a small machine.</summary>
    private static T Gated<T>(long slotBytes, Func<T> decode)
    {
        // The synchronous export worker already reserved the gate for its entire frame.
        if (_ownsExport) return decode();
        lock (GateLock)
        {
            // Pressure can stop admissions without cancelling work already running.
            while (!Admits(slotBytes)) Monitor.Wait(GateLock, 250);
            _inFlight++;
            _inFlightBytes += slotBytes;
        }
        try { return decode(); }
        finally
        {
            lock (GateLock) { _inFlight--; _inFlightBytes -= slotBytes; Monitor.PulseAll(GateLock); }
        }
    }

    private static bool Admits(long slotBytes)
    {
        if (_exportActive || _waitingExports > 0) return false;
        if (_inFlight == 0)
        {
            _budgetKnown = false;
            _ = CurrentBudget();
            return true;
        }
        int limit = ManualLimit();
        if (limit == 0) limit = Math.Min(Environment.ProcessorCount, HardCap);
        return CanShareDecodeSlot(_inFlight, limit, _inFlightBytes, slotBytes, CurrentBudget());
    }

    internal static bool CanShareDecodeSlot(int running, int limit, long runningBytes, long required, long budget) =>
        running < limit && required <= budget - runningBytes;

    /// <summary>Drain active decodes and reserve their memory headroom through rendering and
    /// encoding. New background decodes wait even when manual concurrency is configured.</summary>
    internal static T RunPhotoExport<T>(CancellationToken ct, Func<T> export)
    {
        lock (GateLock)
        {
            _waitingExports++;
            try
            {
                while (_exportActive || _inFlight != 0)
                {
                    ct.ThrowIfCancellationRequested();
                    Monitor.Wait(GateLock, 100);
                }
                ct.ThrowIfCancellationRequested();
                _exportActive = true;
            }
            finally
            {
                _waitingExports--;
                Monitor.PulseAll(GateLock);
            }
        }

        _ownsExport = true;
        try { return export(); }
        finally
        {
            _ownsExport = false;
            lock (GateLock)
            {
                _exportActive = false;
                _budgetKnown = false;
                Monitor.PulseAll(GateLock);
            }
        }
    }

    /// <summary>
    /// A full-quality decode of <paramref name="path"/>: the RAW slot for RAW, the file's own
    /// size for a raster — see <see cref="RasterFullBytes"/> for why the fixed slot could not stand
    /// in for it.
    /// </summary>
    private static T GatedFull<T>(string path, Func<T> decode)
        => SourceStamp.ReadStable(path, () => _ownsExport ? decode() :
            Gated(RawDecode.IsRawExtension(path) ? RawDecodeBytes(path, full: true) : RasterFullBytes(path), decode));

    /// <summary>A preview decode's weight — light when it is a half-size LibRaw decode or a
    /// TIFF window (which streams: the output plus one scanline, whatever the file's size — see
    /// <see cref="TiffIO.LoadWorkingRegion"/>); full when the DNG backend's linear sources come
    /// back full size whatever was asked.</summary>
    private static T GatedPreview<T>(string path, int[] maxEdges, Func<T> decode)
        => SourceStamp.ReadStable(path, () =>
        {
            long outputBytes = maxEdges.Sum(edge => (long)Math.Max(0, edge) * Math.Max(0, edge) * 12);
            long bytes = RawDecode.IsRawExtension(path)
                ? RawDecodeBytes(path, Settings.Current.DecodeBackend == RawDecode.RawBackend.Dng, outputBytes)
                : RasterInput.IsPhoto(path) ? checked(RasterFullBytes(path) + outputBytes)
                : Math.Max(PreviewSlotBytes, (64L << 20) + outputBytes);
            return Gated(bytes, decode);
        });

    private static long RawDecodeBytes(string path, bool full, long outputBytes = 0)
    {
        try
        {
            long pixels = RawDecode.EstimateDecodePixels(path);
            // Auto may rescue an unrecognized file with the full-size DNG backend.
            bool fullSize = full || pixels == 0 && Settings.Current.DecodeBackend == RawDecode.RawBackend.Auto;
            return EstimateRawDecodeBytes(pixels, new FileInfo(path).Length, fullSize, outputBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leave source failures to the decoder, which owns the error message.
            return EstimateRawDecodeBytes(0, 0, full, outputBytes);
        }
    }

    internal static long EstimateRawDecodeBytes(long pixels, long sourceBytes, bool full, long outputBytes)
    {
        // Estimated from the existing 60 MP full and 80 MP half-size decode baselines.
        // A native context owns one sensor grid even when multiple crop outputs are requested.
        // Budget ultra-high-resolution sources as full-size because a linear pixel-shift
        // DNG needs the full unpack and processed bitmap even when producing a small preview.
        bool fullFootprint = full || pixels >= 160_000_000;
        long native = pixels > 0
            ? checked(pixels * (fullFootprint ? 20 : 6))
            : full ? FullSlotBytes : PreviewSlotBytes;
        return Math.Max(64L << 20, checked(native + sourceBytes + outputBytes));
    }

    /// <summary>
    /// A full-resolution decode of one rectangle of <paramref name="path"/>: its share of the
    /// frame, since a TIFF window streams and holds only its own pixels.
    /// </summary>
    private static T GatedTiffRegion<T>(string path, (double X, double Y, double W, double H) rect, Func<T> decode)
    {
        double share = Math.Clamp(rect.W, 0.0, 1.0) * Math.Clamp(rect.H, 0.0, 1.0);
        long fullBytes = RasterFullBytes(path);
        long bytes = RasterInput.IsPhoto(path) ? fullBytes : Math.Max((long)(fullBytes * share), 64L << 20);
        return Gated(bytes, () => SourceStamp.ReadStable(path, decode));
    }

    /// <summary>
    /// What a TIFF decode will hold resident, from its header: the float frame (12 bytes a
    /// pixel) plus a quarter for the crop or box that every caller builds from it before
    /// letting it go.
    ///
    /// Read from the file rather than assumed, because a TIFF has no typical size. The RAW slot
    /// is measured on a camera frame and a 60 MP camera frame is the large end of that range;
    /// a scanner file is not on the same scale at all — a Flextight strip scanned whole is
    /// 127–190 MP, 1.5–2.3 GB of float, and charging it as 1.2 GB let an 8 GB machine admit
    /// two of them side by side and swap or fail on the allocation. A gate that does not know
    /// what it is admitting is not a gate. Falls back to the RAW slot only when the header
    /// cannot be read; the decode itself will then report the file properly.
    /// </summary>
    private static long RasterFullBytes(string path)
    {
        try
        {
            var (w, h) = RasterInput.ReadSize(path);
            long frame = checked((long)w * h * 12);
            if (RasterInput.IsPhoto(path)) return Math.Max(checked(frame * 2), 64L << 20);
            return Math.Max(frame + frame / 4, 64L << 20);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A gate probe must never be what stops a decode; the decode reports the file.
            return FullSlotBytes;
        }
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
    });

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
        if (!RawDecode.IsRawExtension(path))
        {
            if (frameWidth <= 0 || frameHeight <= 0 || width <= 0 || height <= 0) return null;
            // Pixel bounds as a normalised rect. SampleWindow rounds rect × size back to the
            // nearest integer, and x/W × W lands within an ulp or two of x, so the window is
            // exactly the pixels asked for.
            var rect = ((double)x / frameWidth, (double)y / frameHeight,
                        (double)width / frameWidth, (double)height / frameHeight);
            WorkingFrame slice = GatedTiffRegion(path, rect, () => RasterInput.LoadWorkingRegion(
                path,
                rect,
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
            ImageBuffer crop = Geometry.ApplyCrop(RasterInput.LoadLinear(path, inputIsSrgb: false), rect);
            return (maxEdge > 0 ? Resample.Box(crop, maxEdge) : crop, crop.Width, crop.Height);
        }
        ImageBuffer region = TiffIO.LoadTiffRegion(path, rect, inputIsSrgb: false, maxEdge);
        // Taken from the file's own dimensions rather than back-computed from the returned
        // buffer: the box factor truncates, so that route loses up to a factor's worth of pixels.
        var (fullW, fullH) = TiffIO.ReadTiffSize(path);
        var window = SourceRegion.Resolve(rect, fullW, fullH).Pixels;
        return (region, window.Width, window.Height);
    });

    /// <summary>
    /// Versioned typed region preview. Streamed: the window is decoded, converted and boxed
    /// scanline by scanline (<see cref="TiffIO.LoadWorkingRegion"/>), bit-identical to decoding
    /// the whole frame and cropping it, on every route including the exact-ICC one — a split scan
    /// still never takes a partial ICC path — but the frame itself is never allocated. This used
    /// to decode the whole file per cell: eight cells of a 190 MP Flextight strip were eight
    /// 2.3 GB decodes, which is what put 8 GB machines into swap and dropped cells from the
    /// roll-wide vote.
    /// </summary>
    public static (WorkingFrame Preview, int SourceWidth, int SourceHeight) LoadWorkingPreviewRegion(
        string path,
        (double X, double Y, double W, double H) rect,
        int maxEdge,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement,
        TiffInputAssumption tiffInputAssumption) => GatedPreview(path, [maxEdge], () =>
    {
        RequirePipelineVersion(pipelineVersion);
        ArgumentNullException.ThrowIfNull(colorManagement);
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
        if (rects.Length == 0) throw new ArgumentException("At least one crop is required.", nameof(rects));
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
        if (rects.Length == 0) throw new ArgumentException("At least one crop is required.", nameof(rects));
        if (RawDecode.IsRawExtension(path)) throw new NotSupportedException("TIFF batches require a raster source.");
        return SourceStamp.ReadStable(path, () =>
        {
            var (width, height) = RasterInput.ReadSize(path);
            var requests = new TiffIO.RegionRequest[rects.Length];
            var windows = new System.Drawing.Rectangle[rects.Length];
            long bytes = RasterInput.IsPhoto(path) ? checked((long)width * height * 24 + (64L << 20)) : 64L << 20;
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
        if (version is not ColorPipelineVersion.LegacyV1 and not ColorPipelineVersion.ManagedV2)
            throw new ArgumentOutOfRangeException(nameof(version), version, "Unknown colour pipeline version.");
    }
}
