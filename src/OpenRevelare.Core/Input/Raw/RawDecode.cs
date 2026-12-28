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

    /// <summary>The actual runtime decoder version, including the upstream release suffix.</summary>
    public static string LibRawVersion => Native.Version;

    public static string NativeBuildInfo => RawMetadataReader.NativeBuildInfo;

    /// <summary>Configure the host services used by Adobe DNG conversion. Null restores the defaults.</summary>
    public static void ConfigureHost(RawDecodeHostOptions? options) => RawDngBackend.ConfigureHost(options);

    /// <inheritdoc cref="RawLibRawSession.ClearSourceCache"/>
    public static void ClearSourceCache() => RawLibRawSession.ClearSourceCache();

    public static (long ResidentBytes, int Entries, long Hits, long Misses, long Joins) SourceCacheStatistics()
        => RawLibRawSession.SourceCacheStatistics();

    /// <inheritdoc cref="RawFormatProbe.EstimateDecodePixels"/>
    public static (long Pixels, bool CanHalfSize) EstimateDecodeInfo(string path) => RawFormatProbe.EstimateDecodeInfo(path);
    public static long EffectiveSourceCacheCapacity => RawLibRawSession.EffectiveSourceCacheCapacity;
    public static void SetSourceCacheCapacity(long bytes) => RawLibRawSession.ApplyLimit(bytes);

    public static long EstimateDecodePixels(string path) => RawFormatProbe.EstimateDecodePixels(path);

    /// <inheritdoc cref="RawFormatProbe.IsRawExtension"/>
    public static bool IsRawExtension(string path) => RawFormatProbe.IsRawExtension(path);

    /// <inheritdoc cref="RawFormatProbe.LooksLikeFullColorTiff"/>
    public static bool LooksLikeFullColorTiff(string path) => RawFormatProbe.LooksLikeFullColorTiff(path);

    /// <inheritdoc cref="RawFormatProbe.ReadNefCompression"/>
    public static int? ReadNefCompression(string path) => RawFormatProbe.ReadNefCompression(path);

    /// <inheritdoc cref="RawFormatProbe.UnsupportedRawReason"/>
    public static string? UnsupportedRawReason(string path) => RawFormatProbe.UnsupportedRawReason(path);

    /// <inheritdoc cref="RawFormatProbe.RawExtensions"/>
    public static IReadOnlyCollection<string> RawExtensions => RawFormatProbe.RawExtensions;

    /// <inheritdoc cref="RawFormatProbe.HasRawExtension"/>
    public static bool HasRawExtension(string path) => RawFormatProbe.HasRawExtension(path);

    internal static (int Width, int Height) ClampedRawFrameSize(
        int width, int height, System.Drawing.Rectangle? crop)
        => RawLibRawSession.ClampedRawFrameSize(width, height, crop);

    /// <summary>Decode a RAW file to a linear-light, camera-native, UniWB float32 image.
    /// <paramref name="fbdd"/> = pre-demosaic chroma noise reduction (default off, as before).</summary>
    public static ImageBuffer DecodeRaw(string path, FbddMode fbdd = FbddMode.Off)
        => RawRegionDecoder.DecodeLibRaw(path, fbdd, halfSize: false);

    /// <inheritdoc cref="RawMetadataReader.CameraToSrgbMatrix(string)"/>
    public static double[,]? CameraToSrgbMatrix(string path) => RawMetadataReader.CameraToSrgbMatrix(path);

    /// <inheritdoc cref="RawMetadataReader.CameraToSrgbMatrix(string, out string)"/>
    public static double[,]? CameraToSrgbMatrix(string path, out string diagnosis)
        => RawMetadataReader.CameraToSrgbMatrix(path, out diagnosis);

    /// <inheritdoc cref="RawMetadataReader.ReadColorMetadata"/>
    public static RawColorMetadata ReadColorMetadata(string path) => RawMetadataReader.ReadColorMetadata(path);

    /// <inheritdoc cref="RawMetadataReader.CameraWhiteBalance"/>
    public static double[]? CameraWhiteBalance(string path) => RawMetadataReader.CameraWhiteBalance(path);

    internal static int ComputeRawMemoryLimitMb(long pixels, long? availableBytes)
        => RawLibRawSession.ComputeRawMemoryLimitMb(pixels, availableBytes);

    /// <inheritdoc cref="RawRegionDecoder.RoiMeanProbe"/>
    public static double[] RoiMeanProbe(string path) => RawRegionDecoder.RoiMeanProbe(path);

    /// <inheritdoc cref="RawRegionDecoder.DecodeRawWithPreview(string, RawBackend, FbddMode, int, Action{ImageBuffer, int, int})"/>
    public static (ImageBuffer Full, ImageBuffer Preview, int SourceWidth, int SourceHeight) DecodeRawWithPreview(
        string path, RawBackend backend, FbddMode fbdd, int maxEdge,
        Action<ImageBuffer, int, int>? previewReady = null)
        => RawRegionDecoder.DecodeRawWithPreview(path, backend, fbdd, maxEdge, previewReady);

    public static (ImageBuffer Full, ImageBuffer Preview, int SourceWidth, int SourceHeight) DecodeRawWithPreview(
        string path, RawBackend backend, FbddMode fbdd, int maxEdge, out bool dngFellBack,
        Action<ImageBuffer, int, int>? previewReady = null)
        => RawRegionDecoder.DecodeRawWithPreview(path, backend, fbdd, maxEdge, out dngFellBack, previewReady);

    /// <inheritdoc cref="RawRegionDecoder.DecodeRawRegion"/>
    public static (ImageBuffer Slice, int X0, int Y0)? DecodeRawRegion(
        string path, RawBackend backend, FbddMode fbdd,
        int x, int y, int width, int height, int frameWidth, int frameHeight,
        Demosaic demosaic = Demosaic.Full, int whiteLevel = 0)
        => RawRegionDecoder.DecodeRawRegion(path, backend, fbdd, x, y, width, height, frameWidth, frameHeight, demosaic, whiteLevel);

    /// <inheritdoc cref="RawRegionDecoder.DecodeRawRegionExact"/>
    public static (ImageBuffer Pixels, SourceRegion Region) DecodeRawRegionExact(
        string path, RawBackend backend, FbddMode fbdd, (double X, double Y, double W, double H) rect,
        out bool dngFellBack)
        => RawRegionDecoder.DecodeRawRegionExact(path, backend, fbdd, rect, out dngFellBack);

    /// <inheritdoc cref="RawRegionDecoder.DecodeRawDownsampled(string, FbddMode, IReadOnlyList{int}, Demosaic)"/>
    public static (ImageBuffer[] Previews, int SourceWidth, int SourceHeight) DecodeRawDownsampled(
        string path, FbddMode fbdd, IReadOnlyList<int> maxEdges, Demosaic demosaic = Demosaic.Full)
        => RawRegionDecoder.DecodeRawDownsampled(path, fbdd, maxEdges, demosaic);

    /// <inheritdoc cref="RawRegionDecoder.DecodeRawRegionDownsampled"/>
    public static (ImageBuffer Preview, int SourceWidth, int SourceHeight) DecodeRawRegionDownsampled(
        string path, RawBackend backend, FbddMode fbdd,
        (double X, double Y, double W, double H) rect, int maxEdge)
        => RawRegionDecoder.DecodeRawRegionDownsampled(path, backend, fbdd, rect, maxEdge);

    internal static (ImageBuffer Preview, int SourceWidth, int SourceHeight) DecodeRawRegionPreview(
        string path, FbddMode fbdd, (double X, double Y, double W, double H) rect, int maxEdge)
        => RawRegionDecoder.DecodeRawRegionPreview(path, fbdd, rect, maxEdge);

    /// <inheritdoc cref="RawRegionDecoder.DecodeRawPreviewBatch"/>
    public static (ImageBuffer Preview, int SourceWidth, int SourceHeight)[] DecodeRawPreviewBatch(
        string path, RawBackend backend, FbddMode fbdd,
        (double X, double Y, double W, double H)?[] rects, int maxEdge)
        => RawRegionDecoder.DecodeRawPreviewBatch(path, backend, fbdd, rects, maxEdge);

    /// <inheritdoc cref="RawDngBackend.RoiMeanFull"/>
    public static double[] RoiMeanFull(string path, RawBackend backend, FbddMode fbdd)
        => RawDngBackend.RoiMeanFull(path, backend, fbdd);

    /// <inheritdoc cref="RawDngBackend.FindDngConverter"/>
    public static string? FindDngConverter() => RawDngBackend.FindDngConverter();

    /// <inheritdoc cref="RawDngBackend.IsDngConverterAvailable"/>
    public static bool IsDngConverterAvailable() => RawDngBackend.IsDngConverterAvailable();

    internal static string LinearDngCompressionFlag(long sourceBytes, long pixels)
        => RawDngBackend.LinearDngCompressionFlag(sourceBytes, pixels);

    internal static T WithBackend<T>(string path, RawBackend backend, Func<string, T> read, out bool dngFellBack,
                                     Func<string, Func<string, T>, T> readViaDng, Func<bool> canRescue)
        => RawDngBackend.WithBackend(path, backend, read, out dngFellBack, readViaDng, canRescue);

    /// <inheritdoc cref="RawDngBackend.DecodeRaw"/>
    public static ImageBuffer DecodeRaw(string path, RawBackend backend, FbddMode fbdd, out bool dngFellBack)
        => RawDngBackend.DecodeRaw(path, backend, fbdd, out dngFellBack);

    /// <inheritdoc cref="RawDngBackend.DecodeRawWorking"/>
    public static WorkingFrame DecodeRawWorking(string path, RawBackend backend, FbddMode fbdd, out bool dngFellBack)
        => RawDngBackend.DecodeRawWorking(path, backend, fbdd, out dngFellBack);

    /// <inheritdoc cref="RawDngBackend.AdmitRawWorking"/>
    public static WorkingFrame AdmitRawWorking(
        ImageBuffer pixels, string path, string backendName, FbddMode fbdd, string decodeKind)
        => RawDngBackend.AdmitRawWorking(pixels, path, backendName, fbdd, decodeKind);

    /// <inheritdoc cref="RawDngBackend.DecodeRawDownsampled"/>
    public static (ImageBuffer[] Previews, int SourceWidth, int SourceHeight) DecodeRawDownsampled(
        string path, RawBackend backend, FbddMode fbdd, IReadOnlyList<int> maxEdges,
        Demosaic demosaic = Demosaic.Full)
        => RawDngBackend.DecodeRawDownsampled(path, backend, fbdd, maxEdges, demosaic);
}
