using BitMiracle.LibTiff.Classic;
using OpenRevelare.ColorManagement;

namespace OpenRevelare.Core;

/// <summary>
/// TIFF load/export via BitMiracle.LibTiff.NET (BSD license — clean for a
/// proprietary product; guaranteed correct 16-bit output, which ImageSharp's TIFF
/// encoder silently downgrades to 8-bit). Phase-1 stand-in for tifffile.
///
/// Load: 8/16-bit unsigned or 32-bit IEEE-float, chunky (CONTIG) RGB or grey TIFF
/// -&gt; linear-light f32 image.
/// <c>inputIsSrgb</c> linearises a display-gamma scan; otherwise the
/// encoding comes from the embedded ICC profile, and failing that from the bit
/// depth (see <c>UntaggedTransform</c>): 8-bit untagged is sRGB by convention,
/// 16-bit untagged is treated as already linear.
/// Export: normalized frames -&gt; 16-bit RGB TIFF; extended frames -&gt; 32-bit float RGB TIFF.
/// The pipeline hands us data already in the target encoding.
/// </summary>
public static class TiffIO
{
    /// <summary>Value of the Software tag (305) on everything we write.</summary>
    public const string SoftwareTag = "OpenRevelare";

    /// <summary>
    /// One rectangle of a TIFF, box-averaged to one or more sizes — what a preview or a split
    /// cell asks for. Several sizes cost one pass over the file (see <see cref="TiffRegionDecoder.ReadWindows"/>).
    /// </summary>
    /// <param name="Rect">Normalised (x, y, w, h) of the full image, origin top-left.</param>
    /// <param name="MaxEdges">Long edge of each result; 0 or less keeps full resolution.</param>
    public readonly record struct RegionRequest(
        (double X, double Y, double W, double H) Rect,
        int[] MaxEdges)
    {
        public RegionRequest((double X, double Y, double W, double H) rect, int maxEdge)
            : this(rect, new[] { maxEdge }) { }
    }

    /// <summary>Compression choice for integer and floating-point TIFF export.</summary>
    public enum CompressionMode { None, Lzw, Deflate }

    /// <summary>Probe the same IFD as the region decoder, including scanner DNGs.</summary>
    public static bool IsCompressed(string path)
    {
        using var tif = OpenInput(path) ?? throw new IOException($"Cannot open TIFF: {path}");
        return TiffRuntime.CompressionOf(tif) != Compression.NONE;
    }

    /// <summary>Directory-only estimate of the simultaneous scanline readers, including compressed input.</summary>
    public static (long MaxStripBytes, long ReaderBytes) EstimateDecodeInfo(string path)
    {
        using var tif = OpenInput(path) ?? throw new IOException($"Cannot open TIFF: {path}");
        int rows = tif.GetField(TiffTag.IMAGELENGTH)[0].ToInt();
        int width = tif.GetField(TiffTag.IMAGEWIDTH)[0].ToInt();
        int stripRows = TiffRuntime.RowsPerStrip(tif);
        bool compressed = TiffRuntime.CompressionOf(tif) != Compression.NONE;
        long maxStrip = 0;
        if (compressed)
        {
            var tag = tif.IsTiled() ? TiffTag.TILEBYTECOUNTS : TiffTag.STRIPBYTECOUNTS;
            var counts = tif.GetField(tag)?[0].TolongArray();
            long length = new FileInfo(path).Length;
            maxStrip = counts is { Length: > 0 } ? counts.Max() : length;
            if (maxStrip <= 0 || maxStrip > length) maxStrip = length;
        }
        long scanline = tif.ScanlineSize();
        int bands = TiffRegionDecoder.ParallelBands(rows, compressed, stripRows);
        long decoded = compressed ? checked(scanline * stripRows) : 0;
        return (maxStrip, checked(bands * (scanline + 18L * width + maxStrip + decoded)));
    }

    internal static Tiff? OpenRead(string path)
        => TiffRuntime.OpenRead(path);

    /// <inheritdoc cref="TiffRuntime.OpenInput"/>
    internal static Tiff? OpenInput(string path)
        => TiffRuntime.OpenInput(path);

    /// <inheritdoc cref="TiffRuntime.ReadIccBytes"/>
    public static byte[]? ReadIccBytes(Tiff tif)
        => TiffRuntime.ReadIccBytes(tif);

    internal static string TiffOpenWriteMode(int width, int height, int bytesPerSample, int channels = 3)
        => TiffRuntime.TiffOpenWriteMode(width, height, bytesPerSample, channels);

    internal static string ToAsciiSafe(string s)
        => TiffRuntime.ToAsciiSafe(s);

    /// <inheritdoc cref="TiffColorTransform.MeasureSourceStep"/>
    internal static double MeasureSourceStep(IColorTransformLease transform, float codeStep, string path)
        => TiffColorTransform.MeasureSourceStep(transform, codeStep, path);

    /// <inheritdoc cref="TiffManagedReader.LoadWithScannerInputProfile"/>
    public static WorkingFrame LoadWithScannerInputProfile(string path, ColorProfileRef profile,
        IColorManagementEngine colorManagement)
        => TiffManagedReader.LoadWithScannerInputProfile(path, profile, colorManagement);

    /// <inheritdoc cref="TiffReader.LoadWorkingFrame(string, bool)"/>
    public static WorkingFrame LoadWorkingFrame(string path, bool inputIsSrgb)
        => TiffReader.LoadWorkingFrame(path, inputIsSrgb);

    /// <inheritdoc cref="TiffReader.LoadWorkingFrame(string, bool, ColorPipelineVersion, IColorManagementEngine)"/>
    public static WorkingFrame LoadWorkingFrame(
        string path,
        bool inputIsSrgb,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement)
        => TiffReader.LoadWorkingFrame(path, inputIsSrgb, pipelineVersion, colorManagement);

    /// <inheritdoc cref="TiffReader.LoadWorkingFrame(string, TiffInputAssumption, ColorPipelineVersion, IColorManagementEngine)"/>
    public static WorkingFrame LoadWorkingFrame(
        string path,
        TiffInputAssumption inputAssumption,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement)
        => TiffReader.LoadWorkingFrame(path, inputAssumption, pipelineVersion, colorManagement);

    /// <inheritdoc cref="TiffReader.LoadWorkingRegion"/>
    public static WorkingFrame LoadWorkingRegion(
        string path,
        (double X, double Y, double W, double H) rect,
        int maxEdge,
        TiffInputAssumption inputAssumption,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement,
        TransformPrecision precision = TransformPrecision.Exact)
        => TiffReader.LoadWorkingRegion(
            path, rect, maxEdge, inputAssumption, pipelineVersion, colorManagement, precision);

    /// <inheritdoc cref="TiffReader.LoadWorkingRegions"/>
    public static WorkingFrame[] LoadWorkingRegions(
        string path,
        (double X, double Y, double W, double H) rect,
        int[] maxEdges,
        TiffInputAssumption inputAssumption,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement,
        TransformPrecision precision = TransformPrecision.Exact)
        => TiffReader.LoadWorkingRegions(
            path, rect, maxEdges, inputAssumption, pipelineVersion, colorManagement, precision);

    /// <inheritdoc cref="TiffReader.LoadWorkingRegionBatch"/>
    public static WorkingFrame[] LoadWorkingRegionBatch(
        string path,
        IReadOnlyList<RegionRequest> requests,
        TiffInputAssumption inputAssumption,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement,
        TransformPrecision precision = TransformPrecision.Exact)
        => TiffReader.LoadWorkingRegionBatch(
            path, requests, inputAssumption, pipelineVersion, colorManagement, precision);

    /// <inheritdoc cref="TiffReader.LoadTiff(string, bool)"/>
    public static ImageBuffer LoadTiff(string path, bool inputIsSrgb)
        => TiffReader.LoadTiff(path, inputIsSrgb);

    /// <inheritdoc cref="TiffReader.LoadScannerMeasurementTiff"/>
    public static ImageBuffer LoadScannerMeasurementTiff(string path)
        => TiffReader.LoadScannerMeasurementTiff(path);

    /// <inheritdoc cref="TiffReader.LoadTiffRegionExact"/>
    public static ImageBuffer LoadTiffRegionExact(string path, bool inputIsSrgb, (int X, int Y, int W, int H) px)
        => TiffReader.LoadTiffRegionExact(path, inputIsSrgb, px);

    /// <inheritdoc cref="TiffReader.LoadTiffPreviews"/>
    public static ImageBuffer[] LoadTiffPreviews(string path, bool inputIsSrgb, int[] maxEdges)
        => TiffReader.LoadTiffPreviews(path, inputIsSrgb, maxEdges);

    /// <inheritdoc cref="TiffReader.ReadTiffSize"/>
    public static (int Width, int Height) ReadTiffSize(string path)
        => TiffReader.ReadTiffSize(path);

    /// <inheritdoc cref="TiffReader.LoadTiffRegion"/>
    public static ImageBuffer LoadTiffRegion(string path, (double X, double Y, double W, double H) rect,
                                             bool inputIsSrgb, int maxEdge)
        => TiffReader.LoadTiffRegion(path, rect, inputIsSrgb, maxEdge);

    /// <inheritdoc cref="TiffWriter.ExportCaptureIntermediate"/>
    public static void ExportCaptureIntermediate(ImageBuffer pixels, string path, bool linearAcesCg, string description)
        => TiffWriter.ExportCaptureIntermediate(pixels, path, linearAcesCg, description);

    /// <inheritdoc cref="TiffWriter.ExportTiff16(ImageBuffer, string, CompressionMode, ColorSpace?, string)"/>
    public static void ExportTiff16(ImageBuffer img, string path, CompressionMode mode = CompressionMode.Lzw,
                                    ColorSpace? iccSpace = null, string? description = null)
        => TiffWriter.ExportTiff16(img, path, mode, iccSpace, description);

    /// <inheritdoc cref="TiffWriter.ExportTiff16(ImageBuffer, string, CompressionMode, ColorSpaceDef?, string)"/>
    public static void ExportTiff16(ImageBuffer img, string path, CompressionMode mode,
                                    ColorSpaceDef? iccSpace, string? description = null)
        => TiffWriter.ExportTiff16(img, path, mode, iccSpace, description);

    /// <summary>Uncompressed TIFF16 from successive bands of linear working pixels.</summary>
    public static void ExportTiff16(string path, int width, int height, Func<int, int, WorkingFrame> readRows)
        => TiffWriter.ExportTiff16(path, width, height, readRows);

    /// <inheritdoc cref="TiffWriter.ExportTiff"/>
    public static void ExportTiff(
        RenderedFrame frame,
        string path,
        CompressionMode mode = CompressionMode.Lzw,
        string? description = null,
        ExportProfilePolicy profilePolicy = ExportProfilePolicy.EmbedExact,
        SourceExif? sourceExif = null)
        => TiffWriter.ExportTiff(frame, path, mode, description, profilePolicy, sourceExif);

    /// <inheritdoc cref="TiffWriter.ExportTiff16(RenderedFrame, string, CompressionMode, string, ExportProfilePolicy, SourceExif)"/>
    public static void ExportTiff16(
        RenderedFrame frame,
        string path,
        CompressionMode mode = CompressionMode.Lzw,
        string? description = null,
        ExportProfilePolicy profilePolicy = ExportProfilePolicy.EmbedExact,
        SourceExif? sourceExif = null)
        => TiffWriter.ExportTiff16(frame, path, mode, description, profilePolicy, sourceExif);

    /// <inheritdoc cref="TiffWriter.ExportTiffFloat32"/>
    public static void ExportTiffFloat32(
        RenderedFrame frame,
        string path,
        CompressionMode mode = CompressionMode.Lzw,
        string? description = null,
        ExportProfilePolicy profilePolicy = ExportProfilePolicy.EmbedExact,
        SourceExif? sourceExif = null)
        => TiffWriter.ExportTiffFloat32(frame, path, mode, description, profilePolicy, sourceExif);

    /// <inheritdoc cref="TiffWriter.Legacy"/>
    internal static ColorSpaceDef Legacy(ColorSpace c)
        => TiffWriter.Legacy(c);
}
