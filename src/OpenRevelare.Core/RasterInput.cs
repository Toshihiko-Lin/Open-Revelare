using OpenRevelare.ColorManagement;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace OpenRevelare.Core;

/// <summary>Non-RAW source dispatch. TIFF-family scans retain their dedicated streaming decoder.</summary>
public static class RasterInput
{
    private static readonly HashSet<string> PhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".jpe", ".jfif", ".bmp", ".png", ".webp", ".gif" };

    public static IReadOnlyList<string> SupportedExtensions { get; } = Array.AsReadOnly(
        RawDecode.RawExtensions.Concat(new[] { ".tif", ".tiff" }).Concat(PhotoExtensions)
            .OrderBy(e => e, StringComparer.Ordinal).ToArray());

    public static bool IsPhoto(string path) => PhotoExtensions.Contains(Path.GetExtension(path));

    // Restrict content sniffing as well as picker admission: a renamed TIFF must never
    // enter ImageSharp's TIFF decoder. Only the primary image belongs to a film frame.
    private static readonly DecoderOptions Options = new()
    {
        Configuration = new Configuration(new JpegConfigurationModule(), new BmpConfigurationModule(),
            new PngConfigurationModule(), new WebpConfigurationModule(), new GifConfigurationModule()),
        MaxFrames = 1,
    };

    public static (int Width, int Height) ReadSize(string path)
    {
        if (!IsPhoto(path)) return TiffIO.ReadTiffSize(path);
        ImageInfo info = Image.Identify(Options, path);
        return info.Metadata.ExifProfile?.TryGetValue(ExifTag.Orientation, out var orientation) == true
            && orientation.Value is >= 5 and <= 8 ? (info.Height, info.Width) : (info.Width, info.Height);
    }

    public static ImageBuffer LoadLinear(string path, bool inputIsSrgb)
    {
        if (!IsPhoto(path)) return TiffIO.LoadTiff(path, inputIsSrgb);
        using var engine = new LittleCmsEngine();
        return DecodePhoto(path, engine, TransformPrecision.Exact).Pixels;
    }

    public static WorkingFrame LoadWorkingFrame(string path, TiffInputAssumption assumption,
        ColorPipelineVersion version, IColorManagementEngine engine) => IsPhoto(path)
        ? DecodePhoto(path, engine, TransformPrecision.Exact)
        : TiffIO.LoadWorkingFrame(path, assumption, version, engine);

    public static WorkingFrame LoadWorkingRegion(string path, (double X, double Y, double W, double H) rect,
        int maxEdge, TiffInputAssumption assumption, ColorPipelineVersion version, IColorManagementEngine engine,
        TransformPrecision precision = TransformPrecision.Exact) =>
        LoadWorkingRegionBatch(path, [new(rect, maxEdge)], assumption, version, engine, precision)[0];

    public static WorkingFrame[] LoadWorkingRegionBatch(string path, IReadOnlyList<TiffIO.RegionRequest> requests,
        TiffInputAssumption assumption, ColorPipelineVersion version, IColorManagementEngine engine,
        TransformPrecision precision = TransformPrecision.Exact)
    {
        if (!IsPhoto(path))
            return TiffIO.LoadWorkingRegionBatch(path, requests, assumption, version, engine, precision);
        WorkingFrame full = DecodePhoto(path, engine, precision);
        var frames = new List<WorkingFrame>();
        foreach (var request in requests)
        {
            ImageBuffer crop = request.Rect == (0, 0, 1, 1) ? full.Pixels : Geometry.ApplyCrop(full.Pixels, request.Rect);
            foreach (int edge in request.MaxEdges)
                frames.Add(full.WithPixels(edge > 0 ? Resample.Box(crop, edge) : crop));
        }
        return frames.ToArray();
    }

    private static WorkingFrame DecodePhoto(string path, IColorManagementEngine engine, TransformPrecision precision)
    {
        using Image<Rgb24> image = Image.Load<Rgb24>(Options, path);
        if (image.Metadata.DecodedImageFormat == PngFormat.Instance && image.Metadata.GetPngMetadata().BitDepth == PngBitDepth.Bit16)
            throw new NotSupportedException("16-bit PNG input is not supported. Use 16-bit TIFF to preserve the original samples.");
        image.Mutate(op => op.AutoOrient());
        string id = FrameSourceIds.ForPath(path);
        string format = image.Metadata.DecodedImageFormat!.Name;
        var embedded = image.Metadata.IccProfile;
        ColorProfileRef profile = embedded is null ? BuiltInColorProfiles.Srgb(ProfileRole.Input)
            : ColorProfileRef.Create(embedded.ToByteArray(), $"Embedded {format} profile", ProfileRole.Input,
                new ProfileSource.Embedded(id, format));
        using var transform = engine.Lease(new ColorTransformRequest(profile, BuiltInColorProfiles.LinearAcesCg(ProfileRole.Working),
            TransformPurpose.InputToWorking, precision: precision));
        var pixels = new ImageBuffer(image.Width, image.Height)
        {
            SourceQuantisationStep = TiffIO.MeasureSourceStep(transform, 1f / 255, path),
        };
        image.ProcessPixelRows(rows =>
        {
            for (int y = 0; y < rows.Height; y++)
            {
                var src = rows.GetRowSpan(y);
                var dst = pixels.Data.AsSpan(y * image.Width * 3, image.Width * 3);
                for (int x = 0; x < src.Length; x++)
                {
                    dst[3 * x] = src[x].R / 255f;
                    dst[3 * x + 1] = src[x].G / 255f;
                    dst[3 * x + 2] = src[x].B / 255f;
                }
                transform.Apply(dst, dst, src.Length);
            }
        });
        var encoding = new CharacterizedPixelEncoding(profile, ColorReference.DisplayReferred,
            TransferState.ProfileEncoded, NumericRange.Normalized);
        var source = new SourceDescriptor(id, Path.GetFileName(path), encoding,
            $"{format} {(embedded is null ? "assumed sRGB" : "embedded ICC")} -> linear ACEScg ({precision})");
        return new WorkingFrame(pixels, WorkingSpaceId.LinearAcesCgV1, WorkingAdmission.ConvertedFromCharacterized, source);
    }
}
