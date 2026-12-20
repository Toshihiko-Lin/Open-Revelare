using OpenRevelare.Core.NativeRaw;
using OpenRevelare.ColorManagement;
using System.Diagnostics;
using System.Drawing;

namespace OpenRevelare.Core;

/// <summary>A half-open crop on the full, oriented source grid, before user edits.</summary>
public readonly record struct SourceRegion(Rectangle Pixels, int FullWidth, int FullHeight)
{
    public (double X, double Y, double W, double H) Bounds =>
        ((double)Pixels.X / FullWidth, (double)Pixels.Y / FullHeight,
         (double)Pixels.Width / FullWidth, (double)Pixels.Height / FullHeight);

    public static SourceRegion Resolve((double X, double Y, double W, double H) rect, int width, int height)
    {
        // Match Geometry.ApplyCrop and TiffIO.SampleWindow: round both edges independently.
        int x0 = Math.Max(0, (int)Math.Round(rect.X * width));
        int y0 = Math.Max(0, (int)Math.Round(rect.Y * height));
        int x1 = Math.Min(width, (int)Math.Round((rect.X + rect.W) * width));
        int y1 = Math.Min(height, (int)Math.Round((rect.Y + rect.H) * height));
        if (x1 <= x0 || y1 <= y0)
            throw new ArgumentException($"crop rect {rect} yields empty region for {width}×{height}");
        return new(Rectangle.FromLTRB(x0, y0, x1, y1), width, height);
    }
}

/// <summary>
/// Camera RAW decoder via the application-owned LibRaw 0.22.3 binding. Port of the core
/// <c>negative/raw_decode.py::_decode_rawpy</c> path.
///
/// Returns a linear-light float32 (H,W,3) array in CAMERA-NATIVE colour — the
/// UniWB baseline: no white balance, no tone curve, no colour matrix, no
/// histogram stretch. White balance is applied later in the positive domain.
/// This is the shared entry line for both the white-light and RGB-decouple paths.
///
/// The Adobe DNG Converter quality path (Windows-only, raw_decode.py) is a later
/// optional add-on; this is the cross-platform core every backend falls back to.
/// </summary>
public static class RawDecode
{
    /// <summary>Opt-in phase timing; emits no file names or image content.</summary>
    internal const string DiagnosticsSourceName = "OpenRevelare.RawDecode";
    public static readonly ActivitySource Diagnostics = new(DiagnosticsSourceName);
    internal const long BufferedReadMaxBytes = 256L << 20;
    private const int DefaultRawMemoryMb = 2048;
    private static readonly RawSourceCache SourceBytes = new(BufferedReadMaxBytes,
        () => PhysicalMemory.TryGetAvailableBytes(out long free) ? free : null);

    /// <summary>Release retained source bytes without interrupting active native decoders.</summary>
    public static void ClearSourceCache() => SourceBytes.Clear();

    public static (long ResidentBytes, int Entries, long Hits, long Misses, long Joins) SourceCacheStatistics()
        => SourceBytes.Snapshot();

    private static readonly Dictionary<RawSourceCache.Revision, long> DecodePixelEstimates = new();
    private const int DecodePixelEstimateLimit = 512;

    /// <summary>Sensor size from the header, without unpacking or demosaicing the RAW.</summary>
    public static long EstimateDecodePixels(string path)
    {
        var revision = RawSourceCache.Revision.Capture(path);
        lock (DecodePixelEstimates)
            if (DecodePixelEstimates.TryGetValue(revision, out long cached)) return cached;

        long pixels;
        try
        {
            using var raw = RawContext.OpenFile(path);
            pixels = Math.Max((long)raw.RawWidth * raw.RawHeight, (long)raw.Width * raw.Height);
        }
        catch (Exception ex) when (ex is LibRawException or DllNotFoundException or EntryPointNotFoundException
            or BadImageFormatException or NotSupportedException)
        {
            // The selected decoder may still be able to read the file (e.g. DNG Converter).
            return 0;
        }

        if (pixels <= 0 || RawSourceCache.Revision.Capture(path) != revision) return 0;
        // The same original may be queued for preflight, preview, calibration and crop
        // thumbnails. Keep only its dimensions so repeated estimates need no file handle.
        lock (DecodePixelEstimates)
        {
            if (DecodePixelEstimates.Count >= DecodePixelEstimateLimit)
                DecodePixelEstimates.Remove(DecodePixelEstimates.Keys.First());
            DecodePixelEstimates[revision] = pixels;
        }
        return pixels;
    }
    // Camera RAW extensions, as a ROUTING HINT ONLY — this decides whether a file is handed to
    // LibRaw or to TiffIO, nothing more. LibRaw itself dispatches on file CONTENT, not on the
    // name: a file with a RAW extension that is not actually RAW is rejected by the decoder
    // (verified: LibRawFileUnsupportedError), so a too-generous entry here cannot make LibRaw
    // misparse anything. A too-narrow list is the damaging direction — an unlisted RAW goes to
    // TiffIO, and since most RAW formats ARE TIFF containers it may not fail cleanly but decode
    // to a wrong image. Hence: err towards listing.
    //
    // WHAT THAT REASONING MISSED: "LibRaw rejects it cleanly" is only harmless when the file has
    // nowhere else to go. For .fff it does — a Flextight scanner export is a plain RGB TIFF that
    // TiffIO reads perfectly — so listing it here turned a readable file into a failed import
    // rather than into a caught error. Extensions with that split live in ContentSniffExts below
    // and are routed by content; the "err towards listing" rule still holds for everything else.
    private static readonly HashSet<string> RawExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".arw", ".srf", ".sr2",                                  // Sony
        ".nef", ".nrw",                                          // Nikon
        ".cr2", ".cr3", ".crw",                                  // Canon
        ".raf",                                                  // Fujifilm
        ".rw2",                                                  // Panasonic
        ".orf",                                                  // Olympus
        ".pef", ".dng",                                          // Pentax / Adobe + DJI, Leica, Sigma
        ".srw",                                                  // Samsung
        ".dcr", ".kdc",                                          // Kodak
        ".mrw",                                                  // Minolta
        ".3fr", ".fff",                                          // Hasselblad / Imacon
        ".iiq", ".cap", ".eip",                                  // Phase One
        ".mos",                                                  // Leaf
        ".x3f",                                                  // Sigma Foveon
        ".erf",                                                  // Epson
        ".mef",                                                  // Mamiya
        ".rwl", ".raw",                                          // Leica
        ".bay",                                                  // Casio
    };

    /// <summary>Extensions where the name alone does NOT settle the routing, because one vendor
    /// spends it on two unrelated things. <c>.fff</c> is both an Imacon/Hasselblad digital-back
    /// RAW and a Flextight SCANNER export — and the scanner's is an ordinary uncompressed 16-bit
    /// RGB TIFF with no CFA to demosaic. LibRaw rejects that outright (verified against 0.21.5: <c>-2 Unsupported file format or not RAW file</c>), so routing
    /// it by extension made a perfectly readable file fail to import. These get
    /// <see cref="LooksLikeFullColorTiff"/> asked of them instead.</summary>
    private static readonly HashSet<string> ContentSniffExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".fff",
    };

    /// <summary>
    /// True when the file should be handed to LibRaw rather than to TiffIO.
    ///
    /// Extension decides it for everything except <see cref="ContentSniffExts"/>, where the same
    /// extension covers both a real RAW and a finished RGB raster and only the CONTENT separates
    /// them. Sniffing is deliberately confined to that short list: it costs a file open, and for
    /// every other extension the name is already unambiguous.
    /// </summary>
    public static bool IsRawExtension(string path)
    {
        string ext = Path.GetExtension(path);
        if (!RawExts.Contains(ext)) return false;
        if (ScannerDng.IsScannerDng(path)) return false;
        if (!ContentSniffExts.Contains(ext)) return true;
        return !LooksLikeFullColorTiff(path);
    }

    /// <summary>
    /// True when <paramref name="path"/> is a baseline TIFF already carrying full per-pixel RGB —
    /// i.e. nothing for a RAW decoder to do.
    ///
    /// Reads IFD0 only. The test is PhotometricInterpretation == RGB(2) with SamplesPerPixel == 3,
    /// which a Bayer RAW can never satisfy: CFA files declare photometric 32803 (CFA) or 34892
    /// (LinearRaw) and one sample per pixel. Most camera RAWs are TIFF containers, so "parses as
    /// TIFF" alone would be far too weak a signal — the photometric tag is the discriminating one.
    ///
    /// Anything unreadable, unexpected or ambiguous returns FALSE, i.e. falls back to the RAW
    /// path. That direction is the safe one: LibRaw rejects a non-RAW cleanly, whereas TiffIO
    /// handed a Bayer file would decode it to a wrong image without erroring.
    /// </summary>
    public static bool LooksLikeFullColorTiff(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> head = stackalloc byte[8];
            if (fs.Read(head) != 8) return false;

            bool big = head[0] == 'M' && head[1] == 'M';
            if (!big && !(head[0] == 'I' && head[1] == 'I')) return false;
            if (ReadU16(head[2..4], big) != 42) return false;       // 43 == BigTIFF, not handled here

            long ifd = ReadU32(head[4..8], big);
            if (ifd < 8 || ifd >= fs.Length) return false;
            fs.Seek(ifd, SeekOrigin.Begin);

            Span<byte> buf = stackalloc byte[12];
            if (fs.Read(buf[..2]) != 2) return false;
            int count = ReadU16(buf[..2], big);
            if (count is <= 0 or > 512) return false;

            if (fs.Length - fs.Position < count * 12L + 4) return false;
            int photometric = -1, samples = -1;
            for (int i = 0; i < count; i++)
            {
                if (fs.Read(buf) != 12) return false;
                int tag = ReadU16(buf[..2], big);
                if (tag is not (262 or 277)) continue;

                // Both are SHORT(3) or LONG(4), count 1, so the value sits inline in the last
                // four bytes — left-aligned, hence the leading two bytes for a SHORT.
                if (ReadU32(buf[4..8], big) != 1) return false;
                int type = ReadU16(buf[2..4], big);
                int v = type switch
                {
                    3 => ReadU16(buf[8..10], big),
                    4 => (int)ReadU32(buf[8..12], big),
                    _ => -1,
                };
                if (tag == 262) photometric = v; else samples = v;
            }

            return photometric == 2 && samples == 3;
        }
        catch (Exception)
        {
            return false;   // unreadable → RAW path, where LibRaw reports the real problem
        }
    }

    private static int ReadU16(ReadOnlySpan<byte> b, bool big) =>
        big ? (b[0] << 8) | b[1] : (b[1] << 8) | b[0];

    private static uint ReadU32(ReadOnlySpan<byte> b, bool big) => big
        ? ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3]
        : ((uint)b[3] << 24) | ((uint)b[2] << 16) | ((uint)b[1] << 8) | b[0];

    /// <summary>
    /// Nikon's <c>NEFCompression</c> (MakerNote tag 0x0093), or null when the file is not a NEF
    /// whose MakerNote could be read.
    ///
    /// Only two of its values matter here: 13 (High Efficiency) and 14 (High Efficiency*), the
    /// Z-series' TicoRAW-derived codecs. The public LibRaw cannot decode either — the entitlement
    /// is Nikon-SDK-only — and it does not FAIL on them: it reports "Data corrupted at ..." on
    /// stderr and hands back a garbage frame of horizontal colour bars, which every stage after it
    /// then treats as pixels. The embedded JPEG is fine, so the import thumbnail looks correct and
    /// only the workbench shows the damage, which reads as "my NEF is corrupt" rather than "this
    /// compression is unsupported". Hence a metadata probe ahead of the decode: the file itself
    /// states the codec, so there is no reason to guess from the output.
    /// </summary>
    public static int? ReadNefCompression(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!ReadTiffHeader(fs, out bool big, out long ifd0)) return null;

            // IFD0 → Exif IFD → MakerNote. The Exif pointer is a LONG offset; the MakerNote is an
            // UNDEFINED blob far longer than four bytes, so its entry holds an offset too.
            if (!FindIfdEntry(fs, ifd0, big, 0x8769, out _, out _, out uint exifIfd)) return null;
            if (!FindIfdEntry(fs, exifIfd, big, 0x927C, out _, out _, out uint maker)) return null;

            // Nikon's MakerNote is a TIFF inside the TIFF: the signature "Nikon\0", a two-byte
            // version, two pad bytes, and then a complete TIFF header at +10 whose IFD offsets are
            // relative to THAT header rather than to the file. Anything not in this form is left
            // alone — the pre-Z "no header" variants cannot carry a High Efficiency frame anyway,
            // and a wrong parse here would reject a file that decodes perfectly.
            Span<byte> sig = stackalloc byte[10];
            fs.Seek(maker, SeekOrigin.Begin);
            if (fs.Read(sig) != 10) return null;
            if (!sig[..6].SequenceEqual("Nikon\0"u8)) return null;

            long baseOffset = maker + 10;
            fs.Seek(baseOffset, SeekOrigin.Begin);
            if (!ReadTiffHeader(fs, out bool makerBig, out long makerIfd, baseOffset)) return null;

            return FindIfdEntry(fs, makerIfd, makerBig, 0x0093, out int type, out _, out uint value)
                   && type == 3                       // SHORT; anything else is not this tag
                ? (int)value
                : null;
        }
        catch (Exception)
        {
            return null;   // a probe never decides anything by failing
        }
    }

    /// <summary>
    /// The reason this file cannot be decoded CORRECTLY, or null when nothing is known against it.
    ///
    /// Distinct from "LibRaw refuses to open it", which reports itself. This is for the narrower
    /// and more damaging case: a file the decoder accepts and then gets wrong. Checked before
    /// every LibRaw open (see <see cref="OpenAndProcess"/>) rather than at import alone, so a
    /// project carrying such a frame from an older version says the same thing.
    /// </summary>
    public static string? UnsupportedRawReason(string path)
    {
        string ext = Path.GetExtension(path);
        if (!ext.Equals(".nef", StringComparison.OrdinalIgnoreCase)
            && !ext.Equals(".nrw", StringComparison.OrdinalIgnoreCase)) return null;

        return ReadNefCompression(path) switch
        {
            13 or 14 => CoreText.T("此 NEF 使用 LibRaw 尚不支持的尼康 High Efficiency 压缩（HE / HE★）。请先转为 16 位 TIFF，或改用无损压缩 NEF 拍摄。"),
            _ => null,
        };
    }

    /// <summary>
    /// The 8-byte TIFF header at the stream's current position: byte order, magic 42, and the
    /// offset of the first IFD. <paramref name="baseOffset"/> is what that offset is relative to —
    /// 0 for a file, the MakerNote's own header position for a maker note.
    /// </summary>
    private static bool ReadTiffHeader(FileStream fs, out bool big, out long firstIfd,
                                       long baseOffset = 0)
    {
        big = false;
        firstIfd = 0;

        Span<byte> head = stackalloc byte[8];
        if (fs.Read(head) != 8) return false;

        big = head[0] == 'M' && head[1] == 'M';
        if (!big && !(head[0] == 'I' && head[1] == 'I')) return false;
        if (ReadU16(head[2..4], big) != 42) return false;        // 43 == BigTIFF, not handled here

        firstIfd = baseOffset + ReadU32(head[4..8], big);
        return firstIfd >= 8 && firstIfd < fs.Length;
    }

    /// <summary>
    /// Finds one tag in the IFD at <paramref name="ifdOffset"/>. <paramref name="value"/> is the
    /// entry's four value bytes read as its own type — an inline value for a SHORT, otherwise the
    /// offset the value sits at, which is the same thing the caller needs in both of the shapes
    /// used here.
    /// </summary>
    private static bool FindIfdEntry(FileStream fs, long ifdOffset, bool big, int wanted,
                                     out int type, out uint count, out uint value)
    {
        type = -1; count = 0; value = 0;
        if (ifdOffset < 8 || ifdOffset >= fs.Length) return false;
        fs.Seek(ifdOffset, SeekOrigin.Begin);

        Span<byte> buf = stackalloc byte[12];
        if (fs.Read(buf[..2]) != 2) return false;
        int entries = ReadU16(buf[..2], big);
        if (entries is <= 0 or > 512) return false;

        for (int i = 0; i < entries; i++)
        {
            if (fs.Read(buf) != 12) return false;
            if (ReadU16(buf[..2], big) != wanted) continue;

            type = ReadU16(buf[2..4], big);
            count = ReadU32(buf[4..8], big);
            value = type == 3 ? (uint)ReadU16(buf[8..10], big) : ReadU32(buf[8..12], big);
            return true;
        }
        return false;
    }

    /// <summary>The RAW extensions above, for callers that build file-dialog filters or scan a
    /// folder. Exposed so the GUI's lists derive from this one rather than restating it — three
    /// hand-copied lists is how <c>.3fr</c> ended up decodable but unselectable.</summary>
    public static IReadOnlyCollection<string> RawExtensions => RawExts;

    /// <summary>
    /// True when the path's extension is on the RAW list, WITHOUT looking at the file's content.
    ///
    /// Distinct from <see cref="IsRawExtension"/>, which additionally sniffs the sniff-list
    /// extensions and is the one routing should use. This is for callers that need to know
    /// "could this extension have been RAW?" — notably telling a scanner export apart from a file
    /// that was never a RAW candidate at all. Exposed because <see cref="RawExtensions"/> is an
    /// <c>IReadOnlyCollection</c>, so <c>Contains</c> on it is a case-SENSITIVE linear scan, and
    /// cameras write the upper-case form constantly.
    /// </summary>
    public static bool HasRawExtension(string path) => RawExts.Contains(Path.GetExtension(path));

    /// <summary>FBDD Bayer-domain chroma noise reduction (pre-demosaic). Port of raw_decode.py's
    /// FBDD_OFF/LIGHT/FULL. Values match LibRaw's fbdd_noiserd (0/1/2).</summary>
    public enum FbddMode { Off = 0, Light = 1, Full = 2 }

    /// <summary>RAW decode backend. Port of raw_decode.py BACKEND_AUTO/RAWPY/DNG.</summary>
    public enum RawBackend { Auto, LibRaw, Dng }

    /// <summary>
    /// Which demosaic to spend time on.
    ///
    /// <see cref="Demosaic.Full"/> is AHD — the reference, and what the rawpy parity baseline
    /// was measured against. Everything whose VALUES matter uses it: the export, and the Path A
    /// calibration ROI means the whole colour basis rests on.
    ///
    /// <see cref="Demosaic.Preview"/> is LibRaw's <c>half_size</c>: no demosaic at all — each
    /// 2×2 Bayer quad becomes one RGB pixel (R, mean of the two greens, B), the way darktable's
    /// preview pipe does it. It is for buffers that get box-downsampled by 3–7× on their way to
    /// a 1600 px preview, where a demosaic's interpolated detail is averaged away long before
    /// anyone sees it — and the binning IS a 2× box average, so it is the same operation the
    /// preview was about to apply anyway. Measured on an 80 MP ORF: the process step drops from
    /// 946 ms (PPG) to 235 ms, the output buffer from 480 MB to 120 MB, and a whole preview
    /// decode from 3.2 s to 2.2 s (the remaining 1.9 s is LibRaw's single-threaded Olympus
    /// unpack, which nothing here can shorten). The smaller peak is what lets more decodes run
    /// side by side during an import.
    ///
    /// The choice is NOT free of consequences and the split is deliberate: measured on real
    /// frames, half-size vs PPG previews move the aggregate statistics Stage 1 reads by
    /// ~0.03–0.05% (per-channel mean and p99.9) — the same order as the PPG-vs-AHD gap this
    /// path already accepted (~0.016%). So: fine for anything reduced to a mean or a
    /// percentile, not for the export itself. FBDD does not apply under half-size (LibRaw only
    /// runs it ahead of a demosaic), which for a 2×2-binned preview is moot.
    ///
    /// LibRaw ignores <c>half_size</c> for a source that has no CFA — the DNG backend's linear
    /// DNGs come back at full size — so a caller must size its downsample from the buffer it
    /// actually got, never from the flag.
    /// </summary>
    public enum Demosaic { Full, Preview }


    /// <summary>Read the vendor inset through the native bridge compiled against LibRaw's
    /// headers. No reflection or assumptions about libraw_data_t offsets are needed.</summary>
    private static Rectangle? CameraInsetCrop(RawContext ctx)
        => ctx.InsetCrop is { } c && c.X >= 0 && c.Y >= 0 && c.X < ctx.Width && c.Y < ctx.Height
            ? c : null;

    internal static (int Width, int Height) ClampedRawFrameSize(
        int width, int height, System.Drawing.Rectangle? crop)
    {
        if (crop is not { } c || c.X < 0 || c.Y < 0 || c.X >= width || c.Y >= height
            || c.Width <= 0 || c.Height <= 0) return (width, height);
        // The camera's crop may be valid against the sensor but extend past LibRaw's visible area.
        // LibRaw clips that crop before halving the pixels. Comparing against the unclipped size
        // then mistakes a half-size preview for the full frame and shifts every sharp patch.
        return (Math.Min(c.Width, width - c.X), Math.Min(c.Height, height - c.Y));
    }

    private static Rectangle SensorFrame(RawGeometry geometry, Rectangle? crop)
    {
        if (crop is { } c)
        {
            // raw2image_ex rounds these origins down before clipping the size.
            // Ordinary Bayer instead adjusts its filter pattern for the crop origin.
            int period = geometry.Filters switch { 9 => 6, 1 => 16, _ => 1 };
            crop = new Rectangle(c.X / period * period, c.Y / period * period, c.Width, c.Height);
        }
        var (width, height) = ClampedRawFrameSize(geometry.Width, geometry.Height, crop);
        return new Rectangle(crop?.X ?? 0, crop?.Y ?? 0, width, height);
    }

    // LibRaw's flip_index transposes the output coordinates, then reflects the
    // sensor axes. Use half-open bounds so a reflection also accounts for slice size.
    private static Rectangle Orient(Rectangle rect, int width, int height, int flip, bool inverse = false)
    {
        bool transpose = (flip & 4) != 0;
        if (inverse && transpose) rect = Transpose(rect);
        if ((flip & 1) != 0) rect.X = width - rect.Right;
        if ((flip & 2) != 0) rect.Y = height - rect.Bottom;
        return !inverse && transpose ? Transpose(rect) : rect;

        static Rectangle Transpose(Rectangle r) => new(r.Y, r.X, r.Height, r.Width);
    }

    /// <summary>The actual runtime decoder version, including the upstream release suffix.</summary>
    public static string LibRawVersion => Native.Version;

    /// <summary>Decode a RAW file to a linear-light, camera-native, UniWB float32 image.
    /// <paramref name="fbdd"/> = pre-demosaic chroma noise reduction (default off, as before).</summary>
    public static ImageBuffer DecodeRaw(string path, FbddMode fbdd = FbddMode.Off)
        => DecodeLibRaw(path, fbdd, halfSize: false);

    /// <summary>
    /// The camera's own colour matrix: linear camera-native RGB → linear sRGB, row-major 3×3.
    /// Null when the file is not a RAW we can open, or the camera is not in LibRaw's database.
    ///
    /// This is the piece that makes the pipeline's colour input KNOWN rather than assumed.
    /// <see cref="DecodeRaw(string, FbddMode)"/> decodes camera-native on purpose — the density
    /// maths wants the sensor's own numbers, undisturbed — but that leaves the result in a space
    /// whose primaries nothing had recorded. Calling the result "sRGB" was a label of
    /// convenience, and it is precisely the gap chroma_grade grew into: with no characterised
    /// input there was no conversion to perform, so a scalar was the only lever left.
    ///
    /// LibRaw derives this from the camera's published colorimetry (its cam_xyz, composed with
    /// XYZ→sRGB). Rows sum to 1, so a neutral in camera space stays neutral in sRGB — the
    /// conversion changes chromaticity, never the grey axis, which is what makes it safe to
    /// apply after t_base normalisation has already set the white.
    /// </summary>
    public static double[,]? CameraToSrgbMatrix(string path) => CameraToSrgbMatrix(path, out _);

    /// <summary>
    /// As above, reporting WHY the matrix is unavailable. The reason matters to the user: "this
    /// camera is not in LibRaw's database" and "the file could not be opened at all" call for
    /// completely different responses, and a single "no colour data" message conflates them.
    /// </summary>
    public static double[,]? CameraToSrgbMatrix(string path, out string diagnosis)
    {
        diagnosis = "";
        try
        {
            // OpenFile alone is enough: the colour matrix comes from the camera's metadata, which
            // the header parse already has. Calling Unpack() first would decode the entire raw
            // frame to read nine numbers — measured at 3.5 s per file against 14 ms without it.
            using RawContext ctx = RawContext.OpenFile(path);

            return ReadCameraMatrix(ctx, out diagnosis);
        }
        catch (Exception ex)
        {
            // A colour probe must never break opening a file — but it must not hide why either.
            diagnosis = CoreText.F($"读取失败：{ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static double[,]? ReadCameraMatrix(RawContext ctx, out string diagnosis)
    {
        diagnosis = "";
        var m = ctx.RgbCamera;
        if (Enumerable.Range(0, 3).Any(r => !float.IsFinite(m[r,3]) || Math.Abs(m[r,3]) > 1e-6))
        {
            diagnosis = "Four-colour camera matrix requires a four-channel transform";
            return null;
        }
        var result = new double[3, 3];
        double sum = 0;
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
            {
                result[r, c] = m[r, c];
                if (!double.IsFinite(result[r, c]))
                {
                    diagnosis = "Invalid non-finite camera matrix";
                    return null;
                }
                sum += Math.Abs(result[r, c]);
            }

        // An unknown camera leaves the matrix all-zero; an identity means LibRaw had nothing
        // to say either. Both are "no characterisation available", not a usable transform.
        if (sum < 1e-6)
        {
            diagnosis = CoreText.F($"矩阵全零（{ctx.ImageParams.Make} {ctx.ImageParams.Model}）");
            return null;
        }

        bool identity = true;
        for (int r = 0; r < 3 && identity; r++)
            for (int c = 0; c < 3; c++)
                if (Math.Abs(result[r, c] - (r == c ? 1.0 : 0.0)) > 1e-6) { identity = false; break; }

        if (identity)
        {
            // LibRaw parsed the file but has no colorimetry for this body — its camera table
            // stops before the newer ones. Try the hand-maintained fallback before giving up.
            string make = ctx.ImageParams.Make, model = ctx.ImageParams.Model;
            double[,]? fb = CameraMatrixFallback.CameraToSrgb(make, model);
            if (fb is not null)
            {
                diagnosis = CoreText.F($"内置后备矩阵（{make} {model}）");
                return fb;
            }
            diagnosis = CoreText.F($"LibRaw 与内置后备表都没有这台相机（{make} {model}）");
            return null;
        }

        diagnosis = CoreText.F($"LibRaw 的相机矩阵（{ctx.ImageParams.Make} {ctx.ImageParams.Model}）");
        return result;
    }

    /// <summary>File/decoder evidence only; does not infer a film stock or illuminant.</summary>
    public static RawColorMetadata ReadColorMetadata(string path)
    {
        using RawContext ctx = RawContext.OpenFile(path);
        var (make, model) = ctx.ImageParams;
        double[,]? matrix = ReadCameraMatrix(ctx, out string evidence);
        double[][]? rows = matrix is null ? null : Enumerable.Range(0, 3)
            .Select(r => Enumerable.Range(0, 3).Select(c => matrix[r,c]).ToArray()).ToArray();
        float[] wb = ctx.CameraMultipler;
        double[]? gains = wb.Take(3).All(v => float.IsFinite(v) && v > 0)
            ? new[] { (double)wb[0] / wb[1], 1d, (double)wb[2] / wb[1] } : null;
        return new(make, model, gains, rows, evidence, ctx.Levels, Native.BuildInfo);
    }

    public static string NativeBuildInfo
    {
        get
        {
            try { return Native.BuildInfo; }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException)
            { return $"RAW decoder unavailable: {ex.GetType().Name}"; }
        }
    }

    /// <summary>
    /// The camera's AS-SHOT white balance, normalised to unit gain on green — the multipliers
    /// that turn a UniWB decode back into what the camera itself would have called neutral.
    /// Null when the file is not a RAW we can open, or carries no usable as-shot coefficients.
    ///
    /// STRICTLY A VIEWING AID, and the reason it is not part of any decode: the pipeline decodes
    /// UniWB on purpose (see <see cref="OpenAndProcess"/>), because the density maths wants the
    /// sensor's own untouched numbers and t_base normalisation sets the white itself. But UniWB
    /// pixels shown raw are not what the negative looks like — a Bayer sensor's green channel
    /// has roughly twice the response of red and blue, so an un-inverted frame displayed at unit
    /// gain reads GREEN, and the orange film base the user is being asked to point at does not
    /// look orange. Applying these gains for display only makes the negative on screen look like
    /// the negative on the light table, while every number Stage 1 measures still comes off the
    /// UniWB buffer underneath.
    ///
    /// GREEN-NORMALISED rather than raw cam_mul so the vector has a defined scale at all: cam_mul's
    /// own is not dependable (green is typically 1.0 already, but some bodies report 256-based
    /// integers), and a consumer should not have to guess which convention it was handed.
    ///
    /// THIS DIVISION IS NOT WHAT HOLDS THE BRIGHTNESS, and was once mistaken for it. Pinning green
    /// at unit gain leaves red and blue free to rise — as-shot coefficients run roughly 2.2 / 1.0
    /// / 1.5 under daylight — which lifts the picture by about a third of a stop. The absolute
    /// level genuinely is not ours to set, and <see cref="NegativeView.ApplyWhiteBalance"/> is
    /// where that is enforced: it renormalises this vector onto constant luminance before it
    /// touches a pixel. Only the RATIOS here are meaningful, and they are all it reads.
    /// </summary>
    public static double[]? CameraWhiteBalance(string path)
    {
        try
        {
            // Header parse only, like CameraToSrgbMatrix: cam_mul comes from metadata, and
            // Unpack() here would cost seconds to read three numbers.
            using RawContext ctx = RawContext.OpenFile(path);

            // cam_mul is (R, G1, B, G2). G2 is 0 on three-multiplier bodies, so G1 is the green
            // reference either way.
            double r = ctx.CameraMultipler[0], g = ctx.CameraMultipler[1], b = ctx.CameraMultipler[2];

            // No as-shot record (all zero), or a green of zero we cannot normalise against:
            // "unknown", not "unit gain" — the caller shows the UniWB frame rather than
            // scaling by garbage.
            if (!(g > 0) || !(r > 0) || !(b > 0)) return null;
            if (!double.IsFinite(r) || !double.IsFinite(g) || !double.IsFinite(b)) return null;

            return new[] { r / g, 1.0, b / g };
        }
        catch
        {
            return null;   // a metadata probe must never break the view it decorates
        }
    }

    // NOTE: there is deliberately no public half-size FULL-FRAME decode entry point
    // (raw_decode.py::decode_raw_fast has no live C# counterpart). Half-size is reached only
    // through <see cref="Demosaic.Preview"/> — every preview decode takes it, so whether the
    // warm-up or a frame switch got there first cannot change which pixels a Stage-1
    // measurement is taken on — and inside RoiMeanProbe, whose result feeds nothing but an
    // argmax.

    /// <summary>
    /// An opened LibRaw context together with the file bytes it is reading from.
    ///
    /// For files up to the source-cache capacity, LibRaw is handed a pinned buffer. Its own file stream reads
    /// in 4 KB pieces, and on a DRAM-less SATA SSD that pattern ran at 9 MB/s on a file the OS
    /// had not cached yet — an 80 MP ORF took 17.5 s to unpack cold against 1.9 s warm, and a
    /// 487 MB linear DNG 50 s against 1.8 s. One sequential read of the file goes at the
    /// drive's real speed (the same ORF: 190 ms), after which the unpack is pure CPU. So the
    /// import pays the disk once, at full bandwidth, instead of per 4 KB.
    ///
    /// <c>libraw_open_buffer</c> keeps a pointer into the buffer and reads from it during unpack,
    /// so the array is allocated on the pinned heap and held here for as long as the context
    /// lives. Larger files use LibRaw's file stream with no managed source buffer.
    /// </summary>
    private sealed class RawSession(
        RawContext context, byte[]? bytes, Rectangle frame, bool halfSize, Rectangle? region,
        double sourceQuantisationStep, double rawQuantisationStep, Rectangle? sourceCrop)
        : IDisposable
    {
        public RawContext Context { get; } = context;
        public Rectangle Frame { get; } = frame;
        public bool HalfSize { get; } = halfSize;
        public Rectangle? Region { get; } = region;
        public double SourceQuantisationStep { get; } = sourceQuantisationStep;
        public double RawQuantisationStep { get; } = rawQuantisationStep;
        public System.Drawing.Rectangle? SourceCrop { get; } = sourceCrop;
        private byte[]? _bytes = bytes;   // kept alive, and pinned, until the context is gone

        public void Dispose()
        {
            Context.Dispose();
            _bytes = null;
        }
    }

    /// <summary>The whole file, in one sequential read, on the pinned object heap (see
    /// <see cref="RawSession"/>).</summary>
    private static byte[] ReadFilePinned(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                                      bufferSize: 1, FileOptions.SequentialScan);
        long length = fs.Length;
        if (length > BufferedReadMaxBytes)
            throw new IOException("The RAW exceeds the 256 MiB buffered-read limit. Retry to open it directly from disk.");
        byte[] bytes = GC.AllocateUninitializedArray<byte>((int)length, pinned: true);
        int read = 0;
        while (read < bytes.Length)
        {
            int n = fs.Read(bytes, read, bytes.Length - read);
            if (n <= 0) throw new EndOfStreamException(path);
            read += n;
        }
        return bytes;
    }

    internal static int ComputeRawMemoryLimitMb(long pixels, long? availableBytes)
    {
        const long mib = 1L << 20;
        const int bytesPerPixel = 10, headroomMb = 512, maxMb = 6144;
        ArgumentOutOfRangeException.ThrowIfNegative(pixels);
        if (pixels > (maxMb - headroomMb) * mib / bytesPerPixel)
            throw new OutOfMemoryException($"LibRaw unpack exceeds the supported {maxMb} MiB memory budget. Use a smaller source.");
        long requiredMb = (pixels * bytesPerPixel + mib - 1) / mib + headroomMb;
        if (requiredMb <= DefaultRawMemoryMb) return DefaultRawMemoryMb;
        if (availableBytes is null || availableBytes < requiredMb * mib)
            throw new OutOfMemoryException($"LibRaw needs {requiredMb} MiB of available memory to unpack this RAW. Free memory and retry.");
        return (int)requiredMb;
    }

    /// <summary>Open + unpack + dcraw_process on the shared UniWB baseline. The caller owns
    /// the returned session and pulls the processed image out of its context.</summary>
    private static RawSession OpenAndProcess(string path, FbddMode fbdd, bool halfSize, bool requireSourceFrame = true)
        => TryOpenAndProcess(path, fbdd, halfSize, requireSourceFrame: requireSourceFrame)
            ?? throw new InvalidOperationException("LibRaw did not process a full-frame request.");

    private static RawSession? TryOpenAndProcess(string path, FbddMode fbdd, bool halfSize,
                                                Rectangle? region = null, int whiteLevel = 0,
                                                bool requireSourceFrame = true)
    {
        // Ahead of the read, not after it: a file LibRaw would silently get wrong must not reach
        // the decoder at all (see UnsupportedRawReason).
        if (UnsupportedRawReason(path) is { } unsupported) throw new NotSupportedException(unsupported);

        var revision = RawSourceCache.Revision.Capture(path);
        byte[]? bytes = null;
        using (var trace = Diagnostics.StartActivity("raw.read"))
        {
            string status = "direct";
            if (revision.Length <= BufferedReadMaxBytes)
                bytes = SourceBytes.Read(revision, path, ReadFilePinned, out status);
            else
                SourceBytes.DiscardOtherRevisions(revision);
            trace?.SetTag("raw.source-cache", status);
            trace?.SetTag("raw.source-bytes", revision.Length);
        }
        RawContext ctx;
        using (Diagnostics.StartActivity("raw.open"))
            ctx = bytes is null ? RawContext.OpenFile(path) : RawContext.FromBuffer(bytes);
        bool transferred = false;
        try
        {
            if (bytes is null) revision.RequireCurrent(path);
            long pixels = Math.Max((long)ctx.RawWidth * ctx.RawHeight, (long)ctx.Width * ctx.Height);
            int limitMb = ComputeRawMemoryLimitMb(pixels,
                PhysicalMemory.TryGetAvailableBytes(out long free) ? free : null);
            if (limitMb > DefaultRawMemoryMb && !ctx.TrySetMaxMemoryMb(limitMb))
                throw new NotSupportedException("This RAW needs a higher unpack memory limit. Update the OpenRevelare native RAW bridge and retry.");
            using (Diagnostics.StartActivity("raw.unpack")) ctx.Unpack();
            if (bytes is null) revision.RequireCurrent(path);

            // Preserve the SENSOR lattice before dcraw_process scales it into a 16-bit output.
            // Use native per-channel black/white evidence when the extended bridge exposes it;
            // the most coarsely sampled channel bounds the source lattice. This records precision,
            // not an extra black subtraction: dcraw_process already performs that correction.
            int rawMaximum = ctx.ColorMaximum;
            RawLevelMetadata? levels = ctx.Levels;
            double sourceQuantisationStep = levels is { QuantisationStep: > 0 }
                ? levels.QuantisationStep
                : rawMaximum > 0 ? 1.0 / rawMaximum : 1.0 / 65535.0;
            using (var levelTrace = Diagnostics.StartActivity("raw.levels"))
            {
                levelTrace?.SetTag("raw.black", levels?.Black);
                levelTrace?.SetTag("raw.white", levels?.White);
                levelTrace?.SetTag("raw.source-step", sourceQuantisationStep);
                levelTrace?.SetTag("raw.warnings", levels?.Warnings);
                levelTrace?.SetTag("raw.levels-available", levels is not null);
                if (levels is not null)
                {
                    levelTrace?.SetTag("raw.maximum-adjustment-threshold", levels.MaximumAdjustmentThreshold);
                    levelTrace?.SetTag("raw.highlight-mode", levels.HighlightMode);
                    levelTrace?.SetTag("raw.black-pattern-max", levels.PatternMaximum);
                    for (int c = 0; c < 4; c++)
                    {
                        levelTrace?.SetTag($"raw.channel-black.{c}", levels.ChannelBlack[c]);
                        levelTrace?.SetTag($"raw.channel-white.{c}", levels.ChannelWhite[c]);
                    }
                }
            }

            // The inset crop is applied under half-size too. LibRaw takes params.cropbox in
            // full-resolution sensor coordinates whatever the shrink, and halves it itself:
            // verified on an 80 MP ORF that a half-size decode with the crop is bit-identical
            // to the uncropped half-size decode shifted by half the crop origin (0 of 60 M
            // samples differ). So a preview covers exactly the frame the export covers, at
            // half the pixels — which is what the crop overlay and the sharp patch assume.
            Rectangle? cropbox = CameraInsetCrop(ctx);
            RawGeometry? geometry = ctx.Geometry;
            Rectangle frame = default;
            Rectangle sensorFrame = default;
            bool rectangular = geometry is { Rectangular: true, Orientation: >= 0 and <= 7 };
            if (rectangular && geometry is { } sizes)
            {
                sensorFrame = SensorFrame(sizes, cropbox);
                frame = Orient(new Rectangle(Point.Empty, sensorFrame.Size),
                    sensorFrame.Width, sensorFrame.Height, sizes.Orientation);
            }
            // Linear RAW already comes back at full resolution. Mark it accordingly so
            // the shared preview/full path can derive both outputs from one processed image.
            halfSize &= geometry is not { Filters: 0 } && (rectangular || !requireSourceFrame);
            if (region is { } requested)
            {
                if (!rectangular || geometry is not { } before || !frame.Contains(requested)) return null;
                var unrotated = Orient(requested, sensorFrame.Width, sensorFrame.Height, before.Orientation, inverse: true);
                int period = before.Filters switch { 0 => 1, 1 => 16, 9 => 6, >= 1000 => 2, _ => 0 };
                int minimum = before.MinimumCropSize;
                if (period == 0 || sensorFrame.Width < minimum || sensorFrame.Height < minimum) return null;
                // X-Trans interpolation requires at least a full native tile per axis.
                // Near the far edge, move the aligned origin back to make room for it.
                int left = Math.Min(unrotated.X, sensorFrame.Width - minimum) / period * period;
                int top = Math.Min(unrotated.Y, sensorFrame.Height - minimum) / period * period;
                cropbox = new Rectangle(sensorFrame.X + left, sensorFrame.Y + top,
                    Math.Max(minimum, unrotated.Right - left), Math.Max(minimum, unrotated.Bottom - top));
            }

            // Mirror rawpy.postprocess(..) from _decode_rawpy: UniWB, raw colour,
            // linear gamma, 16-bit, no auto-bright, AHD demosaic, FBDD per preference.
            double rawQuantisationStep = sourceQuantisationStep;
            using (Diagnostics.StartActivity(halfSize ? "raw.process.preview" : "raw.process.full"))
                if (!ctx.TryProcess((int)fbdd, halfSize, cropbox, whiteLevel)) return null;

            Rectangle? actual = null;
            if (region is { } required && geometry is { } original)
            {
                if (ctx.Geometry is not { Rectangular: true } applied || applied.Orientation != original.Orientation
                    || applied.Width != applied.IWidth || applied.Height != applied.IHeight) return null;
                var sensorRegion = new Rectangle(applied.LeftMargin - original.LeftMargin - sensorFrame.X,
                    applied.TopMargin - original.TopMargin - sensorFrame.Y, applied.Width, applied.Height);
                Rectangle oriented = Orient(sensorRegion, sensorFrame.Width, sensorFrame.Height, original.Orientation);
                if (!frame.Contains(oriented) || !oriented.Contains(required)) return null;
                actual = oriented;
            }
            // Maximum adjustment can change the scale after unpack. Keep the precision bound
            // conservative against that effective normalization too, without touching pixels.
            var after = ctx.Levels;
            if (after is { White: > 0 }) sourceQuantisationStep = Math.Max(sourceQuantisationStep, 1d / after.White);
            if (Diagnostics.HasListeners())
            {
                using var processed = Diagnostics.StartActivity("raw.levels.processed");
                processed?.SetTag("raw.black", after?.Black);
                processed?.SetTag("raw.white", after?.White);
                processed?.SetTag("raw.data-maximum", after?.DataMaximum);
                processed?.SetTag("raw.source-step", sourceQuantisationStep);
                processed?.SetTag("raw.warnings", after?.Warnings);
            }
            var session = new RawSession(ctx, bytes, frame, halfSize, actual,
                sourceQuantisationStep, rawQuantisationStep, cropbox);
            transferred = true;
            return session;
        }
        finally { if (!transferred) ctx.Dispose(); }
    }

    /// <summary>
    /// Centre-ROI (40–60%) channel means of a RAW file, on the same UniWB baseline as
    /// <see cref="DecodeRaw(string, FbddMode)"/> but decoded half-size and accumulated
    /// straight off LibRaw's buffer — no full-frame float image is ever materialised.
    ///
    /// This is a *probe*, not a decode: it exists for cheap content classification (which
    /// calibration frame is red / green / blue), where only the relative ordering of the
    /// three means matters. Half-size changes the per-channel values slightly versus a full
    /// AHD decode, so never feed this into the decouple matrix — that still wants
    /// <see cref="DecoupleCalibration.RoiMean"/> over a full <see cref="DecodeRaw(string, FbddMode)"/>.
    /// </summary>
    public static double[] RoiMeanProbe(string path)
    {
        using RawSession session = OpenAndProcess(path, FbddMode.Off, halfSize: true, requireSourceFrame: false);
        using ProcessedImage img = session.Context.MakeDcrawMemoryImage();
        if (img.Bits != 16)
            throw new NotSupportedException($"expected 16-bit RAW output, got {img.Bits}-bit");

        int w = img.Width, h = img.Height, ch = img.Channels;
        int r0 = (int)(h * 0.4), r1 = (int)(h * 0.6);
        int c0 = (int)(w * 0.4), c1 = (int)(w * 0.6);
        if (r0 >= r1 || c0 >= c1) { r0 = 0; r1 = h; c0 = 0; c1 = w; }

        ReadOnlySpan<ushort> span = img.AsSpan<ushort>();
        double s0 = 0, s1 = 0, s2 = 0;
        for (int y = r0; y < r1; y++)
        {
            int row = checked(y * w * ch);
            for (int x = c0; x < c1; x++)
            {
                int i = row + x * ch;
                if (ch == 1) { double v = span[i]; s0 += v; s1 += v; s2 += v; }
                else { s0 += span[i]; s1 += span[i + 1]; s2 += span[i + 2]; }
            }
        }

        double n = (double)(r1 - r0) * (c1 - c0) * 65535.0;
        return new[] { s0 / n, s1 / n, s2 / n };
    }

    /// <summary>
    /// The finished 16-bit image plus the size of the full-resolution frame it was decoded from.
    /// The two differ under half-size, where the image is the frame at half the pixels, and on
    /// the DNG backend's linear sources, where LibRaw ignores the half-size request.
    /// </summary>
    private readonly struct Decoded(
        ProcessedImage image, int frameWidth, int frameHeight, double sourceQuantisationStep, int whiteLevel,
        Rectangle? region)
        : IDisposable
    {
        public ProcessedImage Image { get; } = image;
        public int FrameWidth { get; } = frameWidth;
        public int FrameHeight { get; } = frameHeight;
        public double SourceQuantisationStep { get; } = sourceQuantisationStep;
        public int WhiteLevel { get; } = whiteLevel;
        public Rectangle? Region { get; } = region;
        public void Dispose() => Image.Dispose();
    }

    /// <summary>
    /// Run the decode and hand back ONLY the finished 16-bit image, with the LibRaw context already
    /// torn down.
    ///
    /// The context holds its own copies of the frame — the file bytes, the unpacked Bayer data
    /// plus the demosaiced 4-channel working image, together roughly twice the size of the result
    /// — and <c>MakeDcrawMemoryImage</c> returns an independently allocated buffer that outlives
    /// it. So disposing here, BEFORE the caller allocates its output, keeps those from being
    /// resident at the same time. With several decodes in flight during an import that ordering
    /// is worth hundreds of megabytes of peak.
    /// </summary>
    private static Decoded Process(string path, FbddMode fbdd, bool halfSize,
                                   Demosaic demosaic = Demosaic.Full)
    {
        using RawSession session = OpenAndProcess(path, fbdd, halfSize || demosaic == Demosaic.Preview);
        return CopyDecoded(session);
    }

    private static Decoded? TryProcessRegion(string path, FbddMode fbdd, Rectangle requested,
                                             int frameWidth, int frameHeight, int whiteLevel = 0)
    {
        try
        {
            using RawSession? session = TryOpenAndProcess(path, fbdd, halfSize: false, requested, whiteLevel);
            if (session?.Region is not { } actual || session.Frame.Width != frameWidth || session.Frame.Height != frameHeight)
                return null;
            Decoded decoded = CopyDecoded(session);
            if (decoded.Image.Width == actual.Width && decoded.Image.Height == actual.Height
                && (whiteLevel <= 0 || decoded.WhiteLevel == whiteLevel)) return decoded;
            decoded.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is LibRawException or NotSupportedException) { return null; }
    }

    private static Decoded CopyDecoded(RawSession session)
    {
        int white = session.Context.ColorMaximum;
        using var trace = Diagnostics.StartActivity("raw.output-copy");
        ProcessedImage image = session.Context.MakeDcrawMemoryImage();
        bool useSourceFrame = session.HalfSize || session.Region is not null;
        return new Decoded(image, useSourceFrame ? session.Frame.Width : image.Width,
            useSourceFrame ? session.Frame.Height : image.Height, session.SourceQuantisationStep, white, session.Region);
    }

    private static ImageBuffer DecodeLibRaw(string path, FbddMode fbdd, bool halfSize)
    {
        using Decoded decoded = Process(path, fbdd, halfSize);
        using var conversionTrace = Diagnostics.StartActivity("raw.rgb-float");
        ProcessedImage img = decoded.Image;
        int w = img.Width, h = img.Height;

        float[] data = ConvertRawPixels(img);

        return new ImageBuffer(w, h, data)
        {
            SourceQuantisationStep = decoded.SourceQuantisationStep,
            RawWhiteLevel = decoded.WhiteLevel,
        };
    }

    /// <summary>Produce the normal half-size preview and full AHD image from one unpack.
    /// The context is private to this operation and is released before full float conversion.</summary>
    public static (ImageBuffer Full, ImageBuffer Preview, int SourceWidth, int SourceHeight) DecodeRawWithPreview(
        string path, RawBackend backend, FbddMode fbdd, int maxEdge,
        Action<ImageBuffer, int, int>? previewReady = null)
        => DecodeRawWithPreview(path, backend, fbdd, maxEdge, out _, previewReady);

    public static (ImageBuffer Full, ImageBuffer Preview, int SourceWidth, int SourceHeight) DecodeRawWithPreview(
        string path, RawBackend backend, FbddMode fbdd, int maxEdge, out bool dngFellBack,
        Action<ImageBuffer, int, int>? previewReady = null)
    {
        if (maxEdge <= 0) throw new ArgumentOutOfRangeException(nameof(maxEdge));
        var result = WithBackend(path, backend, p => DecodeLibRawWithPreview(p, fbdd, maxEdge,
            backend == RawBackend.Dng ? null : previewReady), out dngFellBack);
        // An explicit Adobe conversion may fall back to LibRaw. Publish only the chosen
        // backend's pixels, after that decision is final.
        if (backend == RawBackend.Dng) previewReady?.Invoke(result.Preview, result.SourceWidth, result.SourceHeight);
        return result;
    }

    private static (ImageBuffer Full, ImageBuffer Preview, int SourceWidth, int SourceHeight) DecodeLibRawWithPreview(
        string path, FbddMode fbdd, int maxEdge, Action<ImageBuffer, int, int>? previewReady)
    {
        ImageBuffer? preview = null;
        ProcessedImage fullNative;
        double fullStep;
        int fullWhite;
        try
        {
            using (RawSession session = OpenAndProcess(path, fbdd, halfSize: true))
            {
                if (session.HalfSize)
                {
                    using ProcessedImage half = session.Context.MakeDcrawMemoryImage();
                    preview = BoxFromRaw(half, half.Width, half.Height, half.Channels,
                        Resample.BoxFactor(half.Width, half.Height, maxEdge), session.SourceQuantisationStep);
                    preview.RawWhiteLevel = session.Context.ColorMaximum;
                    previewReady?.Invoke(preview, session.Frame.Width, session.Frame.Height);
                    // raw2image_start restores the unpacked sensor geometry for the full pass.
                    using (Diagnostics.StartActivity("raw.process.full"))
                        session.Context.Process((int)fbdd, halfSize: false, session.SourceCrop);
                }
                fullStep = session.RawQuantisationStep;
                fullWhite = session.Context.ColorMaximum;
                if (session.Context.Levels is { White: > 0 } levels) fullStep = Math.Max(fullStep, 1d / levels.White);
                using (Diagnostics.StartActivity("raw.output-copy")) fullNative = session.Context.MakeDcrawMemoryImage();
            }
        }
        catch (LibRawException) when (preview is not null)
        {
            // Some decoder types may decline a second process. The preview is still valid;
            // preserve the normal full-quality route rather than losing board analysis.
            var independent = DecodeLibRaw(path, fbdd, halfSize: false);
            return (independent, preview, independent.Width, independent.Height);
        }
        using (fullNative)
        {
            if (preview is null)
            {
                preview = BoxFromRaw(fullNative, fullNative.Width, fullNative.Height, fullNative.Channels,
                    Resample.BoxFactor(fullNative.Width, fullNative.Height, maxEdge), fullStep);
                preview.RawWhiteLevel = fullWhite;
                previewReady?.Invoke(preview, fullNative.Width, fullNative.Height);
            }
            using var conversion = Diagnostics.StartActivity("raw.rgb-float");
            var full = new ImageBuffer(fullNative.Width, fullNative.Height, ConvertRawPixels(fullNative))
                { SourceQuantisationStep = fullStep, RawWhiteLevel = fullWhite };
            return (full, preview, full.Width, full.Height);
        }
    }

    private static float[] ConvertRawPixels(ProcessedImage image)
    {
        int pixels = checked(image.Width * image.Height);
        int channels = image.Channels;
        var data = new float[checked(pixels * 3)];
        const float scale = 1f / 65535f;
        ParallelSweep.Over(pixels, (from, to) =>
        {
            ReadOnlySpan<ushort> source = image.AsSpan<ushort>();
            if (channels == 3)
            {
                SampleConversion.ToFloat(source.Slice(from * 3, (to - from) * 3),
                    data.AsSpan(from * 3, (to - from) * 3), scale);
                return;
            }
            for (int p = from; p < to; p++)
            {
                int si = p * channels, di = p * 3;
                if (channels == 1)
                    data[di] = data[di + 1] = data[di + 2] = source[si] * scale;
                else
                {
                    data[di] = source[si] * scale;
                    data[di + 1] = source[si + 1] * scale;
                    data[di + 2] = source[si + 2] * scale;
                }
            }
        });
        return data;
    }

    /// <summary>
    /// Demosaic needs neighbours, and a cropped decode has none at its edges. Measured on a
    /// 60 MP ARW against the same region cut out of a full decode: with this border discarded
    /// the interior is BIT-IDENTICAL (0 differing samples out of 2.5 M), while the border itself
    /// reaches 1119 levels of difference. LibRaw handles the CFA phase for odd offsets by
    /// itself, so no alignment is required — only the margin.
    /// </summary>
    private const int RegionDemosaicMargin = 48;

    /// <summary>
    /// Decode ONE RECTANGLE of a RAW at full resolution, without ever materialising the whole
    /// frame — the sharp-patch path.
    ///
    /// The rectangle is in the coordinates of the inset-cropped frame (what
    /// <see cref="DecodeRaw(string, RawBackend, FbddMode, out bool)"/> would return), and is
    /// grown by <see cref="RegionDemosaicMargin"/> before being handed to LibRaw so the pixels
    /// the caller asked for are all interior. Measured on a 60 MP ARW: 137 MB and 1.14 s for a
    /// 1200x800 patch, against 989 MB and 3.03 s for the whole frame.
    ///
    /// The unpack stage is whole-file and irreducible (~1.07 s of that 1.14 s) — only the
    /// demosaic and output shrink. So this is worth caching, not repeating per pan.
    /// </summary>
    /// <param name="frameWidth">Inset-cropped frame width, for clamping.</param>
    /// <param name="frameHeight">Inset-cropped frame height, for clamping.</param>
    /// <returns>The slice plus the frame-space origin it actually starts at — the request is
    /// clamped at the frame edges, so the caller must use what came back, not what it asked
    /// for. Null when the backend cannot do a region decode (see remarks).</returns>
    /// <remarks>
    /// Works on the DNG-Converter backend too, by cropping the CONVERTED linear DNG. That file's
    /// geometry is Adobe's rather than the sensor's — but so is the geometry of the preview and
    /// the export on that backend, because they all go through the same conversion and the same
    /// <see cref="CameraInsetCrop"/> applied to the same file. The frame coordinates therefore
    /// line up as long as the caller's frame size came from the same backend, which it does (it
    /// comes from the decoded preview). Only worth doing because
    /// <see cref="LinearDngCache"/> keeps that conversion off the per-decode path.
    /// The slice uses full demosaicing even when the source preview used half-size processing.
    /// </remarks>
    public static (ImageBuffer Slice, int X0, int Y0)? DecodeRawRegion(
        string path, RawBackend backend, FbddMode fbdd,
        int x, int y, int width, int height, int frameWidth, int frameHeight,
        Demosaic demosaic = Demosaic.Full, int whiteLevel = 0)
        => WithBackend(path, backend,
                       p => DecodeRegionLibRaw(p, fbdd, x, y, width, height, frameWidth, frameHeight, whiteLevel),
                       out _);

    /// <summary>Full-quality split cell, excluding the native demosaic guard band.</summary>
    public static (ImageBuffer Pixels, SourceRegion Region) DecodeRawRegionExact(
        string path, RawBackend backend, FbddMode fbdd, (double X, double Y, double W, double H) rect,
        out bool dngFellBack)
        => WithBackend(path, backend, p =>
        {
            // A highlight outside the cell can change LibRaw's automatic white. Measure it
            // on the same inset-cropped, oriented frame as preview, on the chosen backend.
            SourceRegion region;
            int white;
            using (var session = OpenAndProcess(p, fbdd, halfSize: true))
            {
                if (!session.HalfSize)
                {
                    // Linear RAW and unsupported half-size geometries are already full quality.
                    using var full = CopyDecoded(session);
                    return CropNative(full);
                }
                region = SourceRegion.Resolve(rect, session.Frame.Width, session.Frame.Height);
                white = session.Context.ColorMaximum;
            }

            var r = region.Pixels;
            if (DecodeRegionLibRaw(p, fbdd, r.X, r.Y, r.Width, r.Height,
                region.FullWidth, region.FullHeight, white) is { } decoded)
            {
                var slice = decoded.Slice;
                var local = new SourceRegion(new Rectangle(r.X - decoded.X0, r.Y - decoded.Y0,
                    r.Width, r.Height), slice.Width, slice.Height);
                return (Geometry.ApplyCrop(slice, local.Bounds), region);
            }

            using var fallback = Process(p, fbdd, halfSize: false);
            return CropNative(fallback);

            (ImageBuffer, SourceRegion) CropNative(Decoded full)
            {
                var img = full.Image;
                var window = SourceRegion.Resolve(rect, img.Width, img.Height);
                var pixels = BoxFromRaw(img, img.Width, img.Height, img.Channels, 1,
                    full.SourceQuantisationStep, window.Pixels);
                pixels.RawWhiteLevel = full.WhiteLevel;
                return (pixels, window);
            }
        }, out dngFellBack);

    private static (ImageBuffer Slice, int X0, int Y0)? DecodeRegionLibRaw(
        string path, FbddMode fbdd,
        int x, int y, int width, int height, int frameWidth, int frameHeight, int whiteLevel)
    {
        int left = Math.Max(0, x), top = Math.Max(0, y);
        long right = Math.Min(frameWidth, (long)x + width), bottom = Math.Min(frameHeight, (long)y + height);
        if (right <= left || bottom <= top) return null;
        var requested = Rectangle.FromLTRB(Math.Max(0, left - RegionDemosaicMargin),
            Math.Max(0, top - RegionDemosaicMargin),
            (int)Math.Min(frameWidth, right + RegionDemosaicMargin),
            (int)Math.Min(frameHeight, bottom + RegionDemosaicMargin));

        if (TryProcessRegion(path, fbdd, requested, frameWidth, frameHeight, whiteLevel) is not { } decoded)
            return null;
        using (decoded)
        {
            using var conversionTrace = Diagnostics.StartActivity("raw.region-rgb-float");
            Rectangle actual = decoded.Region!.Value;
            var buf = new ImageBuffer(actual.Width, actual.Height, ConvertRawPixels(decoded.Image))
            {
                SourceQuantisationStep = decoded.SourceQuantisationStep,
                RawWhiteLevel = decoded.WhiteLevel,
            };
            return (buf, actual.X, actual.Y);
        }
    }

    /// <summary>
    /// Decode a RAW straight to one or more BOX-DOWNSAMPLED buffers, never materialising the
    /// full-resolution float frame.
    ///
    /// Same UniWB baseline and same camera crop as <see cref="DecodeRaw(string, FbddMode)"/>, but
    /// the box average is accumulated off LibRaw's 16-bit buffer. The per-sample arithmetic and
    /// summation order match <see cref="Resample.Box"/> exactly (each sample scaled to float by
    /// 1/65535 first, then summed, then divided by factor²). Under <see cref="Demosaic.Full"/>
    /// the result is therefore bit-identical to a frame decoded whole and downsampled afterwards;
    /// under <see cref="Demosaic.Preview"/> the first 2× of the reduction is LibRaw's own quad
    /// binning and the box factor is chosen from the half-size buffer, so the total reduction
    /// rounds up to an even factor (an 80 MP frame lands at 1296 px instead of 1481 for a
    /// 1600 px request). Every preview takes the same route, so all Stage-1 measurements are
    /// still taken on the same pixels.
    ///
    /// Several edges in one call because the import needs two sizes of the same frame (the cached
    /// preview and a smaller chroma-measurement buffer). RGB16 output shares conversion and
    /// box accumulation in cache-sized tiles when all box grids permit parallel bands; other
    /// layouts and incompatible grids keep independent output-row-parallel boxing.
    /// </summary>
    /// <returns>One buffer per entry of <paramref name="maxEdges"/>, plus the FULL-RESOLUTION
    /// frame dimensions — what a full decode would produce, whatever size the buffer LibRaw
    /// handed back — so crop overlays and region requests keep working in frame pixels.</returns>
    public static (ImageBuffer[] Previews, int SourceWidth, int SourceHeight) DecodeRawDownsampled(
        string path, FbddMode fbdd, IReadOnlyList<int> maxEdges, Demosaic demosaic = Demosaic.Full)
    {
        ArgumentNullException.ThrowIfNull(maxEdges);
        if (maxEdges.Count == 0) throw new ArgumentException("At least one preview edge is required.", nameof(maxEdges));
        if (maxEdges.Any(edge => edge <= 0)) throw new ArgumentOutOfRangeException(nameof(maxEdges), "Preview edges must be positive.");
        using Decoded decoded = Process(path, fbdd, halfSize: false, demosaic);
        ProcessedImage img = decoded.Image;
        int w = img.Width, h = img.Height, ch = img.Channels;

        int[] factors = maxEdges.Select(edge => Resample.BoxFactor(w, h, edge)).ToArray();
        if (factors.Length > 1)
        {
            using var trace = Diagnostics.StartActivity("raw.preview-box-shared");
            ImageBuffer[]? shared = RawPreviewResampler.TryBoxMany(img.AsSpan<ushort>, w, h, ch,
                factors, decoded.SourceQuantisationStep);
            if (shared is not null)
            {
                foreach (var image in shared) image.RawWhiteLevel = decoded.WhiteLevel;
                return (shared, decoded.FrameWidth, decoded.FrameHeight);
            }
        }
        var outs = new ImageBuffer[maxEdges.Count];
        for (int e = 0; e < maxEdges.Count; e++)
        {
            outs[e] = BoxFromRaw(
                img, w, h, ch, factors[e],
                decoded.SourceQuantisationStep);
            outs[e].RawWhiteLevel = decoded.WhiteLevel;
        }
        return (outs, decoded.FrameWidth, decoded.FrameHeight);
    }

    /// <summary>Preview one file-space region, cropped before box averaging. Source dimensions
    /// describe the region at full resolution, even when LibRaw uses half-size demosaicing.</summary>
    public static (ImageBuffer Preview, int SourceWidth, int SourceHeight) DecodeRawRegionDownsampled(
        string path, RawBackend backend, FbddMode fbdd,
        (double X, double Y, double W, double H) rect, int maxEdge)
        => WithBackend(path, backend, p => DecodeRawRegionPreview(p, fbdd, rect, maxEdge), out _);

    private static (ImageBuffer Preview, int SourceWidth, int SourceHeight) DecodeRawRegionPreview(
        string path, FbddMode fbdd, (double X, double Y, double W, double H) rect, int maxEdge)
    {
        using Decoded decoded = Process(path, fbdd, halfSize: false, Demosaic.Preview);
        return RegionPreview(decoded, rect, maxEdge);
    }

    /// <summary>Decode a shared RAW source once for several independent preview crops.</summary>
    public static (ImageBuffer Preview, int SourceWidth, int SourceHeight)[] DecodeRawPreviewBatch(
        string path, RawBackend backend, FbddMode fbdd,
        (double X, double Y, double W, double H)?[] rects, int maxEdge)
    {
        ArgumentNullException.ThrowIfNull(rects);
        if (rects.Length == 0) throw new ArgumentException("At least one crop is required.", nameof(rects));
        if (maxEdge <= 0) throw new ArgumentOutOfRangeException(nameof(maxEdge));
        // Snapshot requests before backend conversion or native decoding begins.
        var requests = rects.ToArray();
        return WithBackend(path, backend, p =>
        {
            using Decoded decoded = Process(p, fbdd, halfSize: false, Demosaic.Preview);
            var results = new (ImageBuffer, int, int)[requests.Length];
            for (int i = 0; i < requests.Length; i++)
                results[i] = RegionPreview(decoded, requests[i] ?? (0, 0, 1, 1), maxEdge);
            return results;
        }, out _);
    }

    private static (ImageBuffer Preview, int SourceWidth, int SourceHeight) RegionPreview(
        Decoded decoded, (double X, double Y, double W, double H) rect, int maxEdge)
    {
        ProcessedImage img = decoded.Image;
        var region = SourceRegion.Resolve(rect, img.Width, img.Height).Pixels;
        var source = SourceRegion.Resolve(rect, decoded.FrameWidth, decoded.FrameHeight).Pixels;
        var preview = BoxFromRaw(img, img.Width, img.Height, img.Channels,
            Resample.BoxFactor(region.Width, region.Height, maxEdge), decoded.SourceQuantisationStep, region);
        preview.RawWhiteLevel = decoded.WhiteLevel;
        return (preview, source.Width, source.Height);
    }

    /// <summary>Box-average LibRaw's 16-bit output into a linear float buffer.</summary>
    private static ImageBuffer BoxFromRaw(
        ProcessedImage img, int w, int h, int ch, int factor,
        double sourceQuantisationStep, System.Drawing.Rectangle? region = null)
    {
        using var conversionTrace = Diagnostics.StartActivity("raw.preview-box");
        const float Inv = 1.0f / 65535.0f;
        int strideWidth = w;
        int x0 = region?.X ?? 0, y0 = region?.Y ?? 0;
        w = region?.Width ?? w;
        h = region?.Height ?? h;
        int ow = w / factor, oh = h / factor;
        var dst = new ImageBuffer(ow, oh)
        {
            SourceQuantisationStep = sourceQuantisationStep,
        };
        float[] d = dst.Data;
        float invN = 1.0f / (factor * factor);

        Parallel.For(0, oh, oy =>
        {
            // Re-acquired per row: a span cannot be hoisted into a lambda, and the view is a
            // pointer + length over LibRaw's unmanaged buffer, so this is free.
            ReadOnlySpan<ushort> s = img.AsSpan<ushort>();
            if (factor == 1 && ch == 3)
            {
                SampleConversion.ToFloat(s.Slice(checked(((y0 + oy) * strideWidth + x0) * 3), ow * 3),
                    d.AsSpan(checked(oy * ow * 3), ow * 3), Inv);
                return;
            }
            for (int ox = 0; ox < ow; ox++)
            {
                float r = 0f, g = 0f, b = 0f;
                for (int fy = 0; fy < factor; fy++)
                {
                    int sy = y0 + oy * factor + fy;
                    int rowBase = checked((sy * strideWidth + x0 + ox * factor) * ch);
                    for (int fx = 0; fx < factor; fx++)
                    {
                        int i = rowBase + fx * ch;
                        if (ch == 1) { float v = s[i] * Inv; r += v; g += v; b += v; }
                        else { r += s[i] * Inv; g += s[i + 1] * Inv; b += s[i + 2] * Inv; }
                    }
                }
                int di = (oy * ow + ox) * 3;
                d[di] = r * invN; d[di + 1] = g * invN; d[di + 2] = b * invN;
            }
        });
        return dst;
    }

    /// <summary>
    /// The centre-ROI (40–60%) channel mean of a full-quality decode, accumulated straight off
    /// LibRaw's buffer — the Path A calibration frames' only contribution to the roll.
    ///
    /// Distinct from <see cref="RoiMeanProbe"/>, which decodes HALF-SIZE and is explicitly unfit
    /// for the decouple matrix. This is the full AHD decode <see cref="DecoupleCalibration.RoiMean"/>
    /// wants, summed in float32 in the same row-major order, so the mean is identical — it just
    /// never allocates the ~300–500 MB float frame that mean was being extracted from.
    /// </summary>
    public static double[] RoiMeanFull(string path, RawBackend backend, FbddMode fbdd)
        => WithBackend(path, backend, p => RoiMeanFullLibRaw(p, fbdd), out _);

    private static double[] RoiMeanFullLibRaw(string path, FbddMode fbdd)
    {
        // Matrix calibration consumes only the central 40–60% rectangle. Demosaic that
        // rectangle with the same guard band as the sharp-patch path instead of spending
        // AHD and a 16-bit output allocation on the other 96% of a high-resolution scan.
        int fullW = 0, fullH = 0;
        using (RawContext probe = RawContext.OpenFile(path))
        {
            if (probe.Geometry is { Rectangular: true, Orientation: >= 0 and <= 7 } sizes)
            {
                Rectangle sensor = SensorFrame(sizes, CameraInsetCrop(probe));
                (fullW, fullH) = (sizes.Orientation & 4) != 0
                    ? (sensor.Height, sensor.Width) : (sensor.Width, sensor.Height);
            }
        }
        int wantedX0 = (int)(fullW * 0.4), wantedX1 = (int)(fullW * 0.6);
        int wantedY0 = (int)(fullH * 0.4), wantedY1 = (int)(fullH * 0.6);
        int x0 = Math.Max(0, wantedX0 - RegionDemosaicMargin);
        int y0 = Math.Max(0, wantedY0 - RegionDemosaicMargin);
        int x1 = Math.Min(fullW, wantedX1 + RegionDemosaicMargin);
        int y1 = Math.Min(fullH, wantedY1 + RegionDemosaicMargin);
        // Retain the established full-image noise-reduction context when FBDD is requested.
        bool canCrop = fbdd == FbddMode.Off && wantedX1 > wantedX0 && wantedY1 > wantedY0
                       && (x1 - x0 < fullW || y1 - y0 < fullH);
        Decoded? region = canCrop
            ? TryProcessRegion(path, fbdd, Rectangle.FromLTRB(x0, y0, x1, y1), fullW, fullH)
            : null;
        using Decoded decoded = region ?? Process(path, fbdd, halfSize: false);
        ProcessedImage img = decoded.Image;
        int w = img.Width, h = img.Height, ch = img.Channels;
        const float Inv = 1.0f / 65535.0f;

        var (c0, r0, c1, r1) = decoded.Region is { } actual
            ? (wantedX0 - actual.X, wantedY0 - actual.Y, wantedX1 - actual.X, wantedY1 - actual.Y)
            : ((int)(w * 0.4), (int)(h * 0.4), (int)(w * 0.6), (int)(h * 0.6));
        if (r0 >= r1 || c0 >= c1) { r0 = 0; r1 = h; c0 = 0; c1 = w; }

        ReadOnlySpan<ushort> s = img.AsSpan<ushort>();
        float s0 = 0, s1 = 0, s2 = 0;
        int n = 0;
        for (int y = r0; y < r1; y++)          // row-major, matching DecoupleCalibration.RoiMean
        {
            int row = checked(y * w * ch);
            for (int x = c0; x < c1; x++)
            {
                int i = row + x * ch;
                if (ch == 1) { float v = s[i] * Inv; s0 += v; s1 += v; s2 += v; }
                else { s0 += s[i] * Inv; s1 += s[i + 1] * Inv; s2 += s[i + 2] * Inv; }
                n++;
            }
        }
        return new double[] { s0 / (float)n, s1 / (float)n, s2 / (float)n };
    }

    // ── Adobe DNG Converter path (Windows; higher-quality Adobe demosaic) ─────────
    private static readonly string[] DngConverterCandidates =
    {
        @"C:\Program Files\Adobe\Adobe DNG Converter\Adobe DNG Converter.exe",
        @"C:\Program Files (x86)\Adobe\Adobe DNG Converter\Adobe DNG Converter.exe",
    };

    /// <summary>Locate Adobe DNG Converter.exe (Windows), or null.</summary>
    public static string? FindDngConverter()
    {
        foreach (string c in DngConverterCandidates)
            if (File.Exists(c)) return c;
        return null;
    }

    /// <summary>True when Adobe DNG Converter is installed and reachable.</summary>
    public static bool IsDngConverterAvailable() => FindDngConverter() is not null;

    /// <summary>
    /// Optional supplier of an already-converted linear DNG, so the ~3.5 s Adobe round trip is
    /// paid once per frame instead of once per decode.
    ///
    /// A hook rather than a direct dependency because the cache is a GUI concern (it needs the
    /// user's directory preference and a session lifetime) and Core must stay free of that.
    /// Given the source path and a delegate that writes a linear DNG to a destination, it
    /// returns the path to use — or null to fall back to a throwaway temp conversion.
    /// </summary>
    public static Func<string, Action<string>, string?>? LinearDngCache { get; set; }

    /// <summary>Optional host-owned workspace for Adobe DNG Converter intermediates.</summary>
    public static Func<string, DirectoryInfo>? TempDirectoryFactory { get; set; }

    /// <summary>Two-pass Adobe conversion (RAW → mosaic DNG → linear DNG), landing the result at
    /// <paramref name="destPath"/>. The intermediate lives in a temp directory that is always
    /// removed; only the linear DNG survives, for the caller to keep or discard.</summary>
    private static void ConvertToLinearDng(string sourcePath, string destPath)
        => WithConvertedLinearDng(sourcePath, linearDng =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            File.Move(linearDng, destPath, overwrite: true);
            return true;
        });

    internal static string LinearDngCompressionFlag(long sourceBytes, long pixels)
    {
        const long maxUncompressedBytes = 1536L << 20;
        return sourceBytes > BufferedReadMaxBytes || pixels > maxUncompressedBytes / (3 * sizeof(ushort))
            ? "-c" : "-u";
    }

    private static T WithConvertedLinearDng<T>(string sourcePath, Func<string, T> read)
    {
        string converter = FindDngConverter()
            ?? throw new FileNotFoundException(CoreText.T("未找到 Adobe DNG Converter，请安装或改用 LibRaw 后端。"));

        long sourceBytes = new FileInfo(sourcePath).Length;
        string compression = LinearDngCompressionFlag(sourceBytes,
            sourceBytes > BufferedReadMaxBytes ? 0 : EstimateDecodePixels(sourcePath));
        string stem = Path.GetFileNameWithoutExtension(sourcePath);
        string tmpDir = (TempDirectoryFactory?.Invoke("dng") ?? Directory.CreateTempSubdirectory("revelare_dng_")).FullName;
        try
        {
            string preDng = Path.Combine(tmpDir, stem + "_pre.dng");
            string linearDng = Path.Combine(tmpDir, stem + ".dng");
            RunConverter(converter, new[] { compression, "-p0", "-cr5.4", "-d", tmpDir, "-o", Path.GetFileName(preDng), sourcePath });
            if (!File.Exists(preDng)) throw new InvalidOperationException(CoreText.T("DNG Converter 第一步失败"));
            RunConverter(converter, new[] { compression, "-l", "-p0", "-dng1.1", "-d", tmpDir, "-o", Path.GetFileName(linearDng), preDng });
            if (!File.Exists(linearDng)) throw new InvalidOperationException(CoreText.T("DNG Converter 第二步失败"));
            return read(linearDng);
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { /* temp cleanup best-effort */ }
        }
    }

    /// <summary>Run <paramref name="read"/> on this source's linear DNG — from
    /// <see cref="LinearDngCache"/> when one is available, else a temp conversion that is
    /// deleted afterwards. Port of raw_decode.py::_decode_dng_converter, with the READ left to
    /// the caller so the full-frame and downsampling decodes can share one conversion.</summary>
    private static T WithDngLinear<T>(string path, Func<string, T> read)
    {
        if (LinearDngCache?.Invoke(path, dest => ConvertToLinearDng(path, dest)) is { } cached)
            return read(cached);
        return WithConvertedLinearDng(path, read);
    }

    /// <summary>
    /// Whether a decode should START on the DNG Converter: only when the user chose it outright.
    ///
    /// AUTO used to mean "DNG Converter whenever it is installed", inherited from the Python
    /// version. That made every preview decode two Adobe subprocess launches plus a 487 MB
    /// linear DNG written and read back — 8.7 s a frame on an 80 MP ORF against 2.2 s through
    /// LibRaw directly — and the 5 GB cache holds eleven such files, so a 41-file roll re-paid
    /// the conversion on every later pass. Neither Lightroom nor darktable converts anything
    /// on import, and that gap was the whole of why import felt slow. AUTO now means LibRaw,
    /// with the converter kept as a rescue for a file LibRaw cannot open (see
    /// <see cref="DngRescues"/>); a user who wants Adobe's demosaic for every frame still has
    /// <see cref="RawBackend.Dng"/>.
    /// </summary>
    private static bool UseDngBackend(RawBackend backend) => backend == RawBackend.Dng;

    /// <summary>Whether a LibRaw failure under AUTO may be retried through the converter.</summary>
    private static bool DngRescues(RawBackend backend)
        => backend == RawBackend.Auto && OperatingSystem.IsWindows() && IsDngConverterAvailable();

    /// <summary>
    /// Run a LibRaw read on <paramref name="path"/> under the backend preference: DNG first when
    /// chosen (falling back to LibRaw when the converter fails), else LibRaw, with the converter
    /// as a rescue under AUTO when LibRaw itself rejects the file — a body its 0.21 camera table
    /// does not know, typically. <paramref name="dngFellBack"/> is true only for the first case,
    /// where a requested DNG decode silently became a LibRaw one.
    /// </summary>
    private static T WithBackend<T>(string path, RawBackend backend, Func<string, T> read, out bool dngFellBack)
        => WithBackend(path, backend, read, out dngFellBack, WithDngLinear,
            () => DngRescues(backend));

    internal static T WithBackend<T>(string path, RawBackend backend, Func<string, T> read, out bool dngFellBack,
                                     Func<string, Func<string, T>, T> readViaDng, Func<bool> canRescue)
    {
        dngFellBack = false;
        if (UseDngBackend(backend))
        {
            try { return readViaDng(path, read); }
            catch (Exception ex) when (ex is InvalidOperationException or FileNotFoundException or TimeoutException)
            {
                dngFellBack = true;
                return read(path);
            }
        }
        try { return read(path); }
        catch (LibRawException first) when (backend == RawBackend.Auto && canRescue())
        {
            try { return readViaDng(path, read); }
            catch (Exception fallback)
            {
                throw new InvalidOperationException(
                    $"LibRaw decode failed: {first.Message}\nAdobe DNG fallback failed: {fallback.Message}",
                    new AggregateException(first, fallback));
            }
        }
    }

    private static void RunConverter(string exe, string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var proc = System.Diagnostics.Process.Start(psi)
            ?? throw new InvalidOperationException(CoreText.T("无法启动 DNG Converter"));
        if (!proc.WaitForExit(120_000)) { try { proc.Kill(true); } catch { } throw new TimeoutException(CoreText.T("DNG Converter 超时")); }
        if (proc.ExitCode != 0) throw new InvalidOperationException(CoreText.F($"DNG Converter 退出码 {proc.ExitCode}"));
    }

    /// <summary>Decode honouring a backend preference — see <see cref="UseDngBackend"/> for what
    /// AUTO means. <paramref name="dngFellBack"/> reports when a requested DNG decode silently
    /// fell back to LibRaw. Port of raw_decode.py::decode_raw.</summary>
    public static ImageBuffer DecodeRaw(string path, RawBackend backend, FbddMode fbdd, out bool dngFellBack)
        => WithBackend(path, backend, p => DecodeLibRaw(p, fbdd, halfSize: false), out dngFellBack);

    /// <summary>
    /// M1 typed RAW boundary. The v1 pipeline admits camera-native numbers for compatibility, but
    /// the source stays explicitly Uncharacterized instead of being mislabeled as sRGB or ACEScg.
    /// M2 may attach a user-selected/input characterization without changing this source record.
    /// </summary>
    public static WorkingFrame DecodeRawWorking(
        string path,
        RawBackend backend,
        FbddMode fbdd,
        out bool dngFellBack)
    {
        ImageBuffer pixels = DecodeRaw(path, backend, fbdd, out dngFellBack);
        string backendName = dngFellBack ? $"{backend}->LibRaw fallback" : backend.ToString();
        return AdmitRawWorking(pixels, path, backendName, fbdd, "full-quality decode");
    }

    /// <summary>
    /// Carries an optimized RAW preview/region decode across the same typed admission boundary as
    /// <see cref="DecodeRawWorking"/>. The optimized decoders intentionally return pixels only;
    /// callers must use this helper rather than silently relabeling those camera-native numbers as
    /// characterized ACEScg.
    /// </summary>
    public static WorkingFrame AdmitRawWorking(
        ImageBuffer pixels,
        string path,
        string backendName,
        FbddMode fbdd,
        string decodeKind)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(backendName);
        ArgumentException.ThrowIfNullOrWhiteSpace(decodeKind);
        string stableId = FrameSourceIds.ForPath(path);
        var original = new UncharacterizedPixelEncoding(
            CaptureKind.RawCameraNative,
            stableId,
            CompatibilityPolicy.LegacyTreatNumbersAsWorking,
            TransferState.LinearInCaptureChannels,
            NumericRange.Normalized);
        var source = new SourceDescriptor(
            stableId,
            Path.GetFileName(path),
            original,
            $"linear camera-native UniWB; backend={backendName}; fbdd={fbdd}; {decodeKind}");
        return new WorkingFrame(
            pixels,
            WorkingSpaceId.LinearAcesCgV1,
            WorkingAdmission.LegacyUncharacterizedPassthrough,
            source);
    }

    /// <summary>Backend-honouring <see cref="DecodeRawDownsampled(string, FbddMode, IReadOnlyList{int})"/>.
    /// A DNG-Converter failure falls back to LibRaw, as the full decode does.</summary>
    public static (ImageBuffer[] Previews, int SourceWidth, int SourceHeight) DecodeRawDownsampled(
        string path, RawBackend backend, FbddMode fbdd, IReadOnlyList<int> maxEdges,
        Demosaic demosaic = Demosaic.Full)
        // The DNG path hands LibRaw an ALREADY-DEMOSAICED linear DNG, so the half-size request is
        // ignored there — Adobe did the demosaic, and the buffer comes back full size. The
        // Preview choice only bites on the LibRaw path.
        => WithBackend(path, backend, p => DecodeRawDownsampled(p, fbdd, maxEdges, demosaic), out _);
}
