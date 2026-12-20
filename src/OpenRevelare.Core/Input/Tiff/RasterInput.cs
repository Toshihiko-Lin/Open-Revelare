using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using OpenRevelare.ColorManagement;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace OpenRevelare.Core;

/// <summary>Non-RAW source dispatch. TIFF-family scans retain their dedicated streaming decoder.</summary>
public static class RasterInput
{
    private const long MaxPhotoPixels = 100_000_000;
    // Three float channels, RGB24 storage, and headroom for decoder and orientation buffers.
    private const long PhotoBytesPerPixel = 24;
    private const int MaxPngIccBytes = 8 * 1024 * 1024; // Matches ImageSharp's decoded ancillary chunk limit.
    private const string RgbInputHelp = "Convert the scan to 8-bit RGB with a valid embedded RGB ICC profile or untagged sRGB, or save it as 16-bit RGB TIFF.";

    private static readonly HashSet<string> PhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".jpe", ".jfif", ".bmp", ".png" };

    public static IReadOnlyList<string> SupportedExtensions { get; } = Array.AsReadOnly(
        RawDecode.RawExtensions.Concat(new[] { ".tif", ".tiff" }).Concat(PhotoExtensions)
            .OrderBy(e => e, StringComparer.Ordinal).ToArray());

    public static bool IsPhoto(string path) => PhotoExtensions.Contains(Path.GetExtension(path));

    // Restrict content sniffing as well as picker admission: a renamed TIFF must never
    // enter ImageSharp's TIFF decoder. Only the primary image belongs to a film frame.
    private static readonly DecoderOptions Options = new()
    {
        Configuration = new Configuration(new JpegConfigurationModule(), new BmpConfigurationModule(),
            new PngConfigurationModule()),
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
        ColorPipelineVersion version, IColorManagementEngine engine)
    {
        if (!IsPhoto(path)) return TiffIO.LoadWorkingFrame(path, assumption, version, engine);
        RequirePipelineVersion(version);
        return DecodePhoto(path, engine, TransformPrecision.Exact);
    }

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
        RequirePipelineVersion(version);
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

    private static void RequirePipelineVersion(ColorPipelineVersion version)
    {
        if (version is not (ColorPipelineVersion.LegacyV1 or ColorPipelineVersion.ManagedV2))
            throw new ArgumentOutOfRangeException(nameof(version), version, "Unknown colour pipeline version.");
    }

    internal static void ValidatePhotoBudget(int width, int height, string path,
        long? maxPixels = null, long? availableBytes = null)
    {
        long pixels = (long)width * height;
        long limit = maxPixels ?? MaxPhotoPixels;
        if (width <= 0 || height <= 0)
            throw new NotSupportedException($"Invalid photo dimensions {width} x {height} in '{path}'. Re-save the image and try again.");
        if (pixels > Array.MaxLength / 3 || pixels > limit)
            throw new NotSupportedException($"Photo '{path}' ({width} x {height}) exceeds the decode size limit. " +
                $"Resize it to at most {Math.Min(limit, Array.MaxLength / 3):N0} pixels or use a 16-bit TIFF for streaming region reads.");
        if (availableBytes is null && PhysicalMemory.TryGetAvailableBytes(out long freeBytes))
            availableBytes = freeBytes;
        long required = pixels * PhotoBytesPerPixel;
        if (availableBytes is long available && required > available)
            throw new NotSupportedException($"Photo '{path}' ({width} x {height}) needs about {required / 1048576.0:N0} MiB to decode, " +
                $"but only {available / 1048576.0:N0} MiB is available. Close other images or applications, resize it, or use a 16-bit TIFF for streaming region reads.");
    }

    private static WorkingFrame DecodePhoto(string path, IColorManagementEngine engine, TransformPrecision precision)
    {
        ArgumentNullException.ThrowIfNull(engine);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        ImageInfo info = Image.Identify(Options, stream);
        var format = info.Metadata.DecodedImageFormat!;
        if (format == PngFormat.Instance && info.Metadata.GetPngMetadata().BitDepth == PngBitDepth.Bit16)
            throw new NotSupportedException("16-bit PNG input is not supported. Use 16-bit TIFF to preserve the original samples.");
        if (format == JpegFormat.Instance && info.Metadata.GetJpegMetadata().ColorType is JpegEncodingColor.Cmyk or JpegEncodingColor.Ycck)
            throw new NotSupportedException($"CMYK/YCCK JPEG input is not supported. {RgbInputHelp}");
        ValidatePhotoBudget(info.Width, info.Height, path);

        string id = FrameSourceIds.ForPath(path);
        var (profile, transfer, basis) = ResolvePhotoEncoding(stream, info, format, id, path, engine);
        using var transform = LeasePhotoTransform(engine, profile, precision, path);

        stream.Position = 0;
        using Image<Rgb24> image = Image.Load<Rgb24>(Options, stream);
        image.Mutate(op => op.AutoOrient());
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
        var encoding = new CharacterizedPixelEncoding(profile, ColorReference.DisplayReferred, transfer, NumericRange.Normalized);
        var source = new SourceDescriptor(id, Path.GetFileName(path), encoding,
            $"{format.Name} {basis} -> linear ACEScg ({precision})");
        return new WorkingFrame(pixels, WorkingSpaceId.LinearAcesCgV1, WorkingAdmission.ConvertedFromCharacterized, source);
    }

    private static (ColorProfileRef Profile, TransferState Transfer, string Basis) ResolvePhotoEncoding(
        Stream stream, ImageInfo info, IImageFormat format, string id, string path, IColorManagementEngine engine)
    {
        if (format == PngFormat.Instance) return ResolvePngEncoding(stream, id, path, engine);
        if (info.Metadata.IccProfile is { } embedded)
            return ResolveEmbeddedEncoding(embedded.ToByteArray(), format.Name, id, path, engine);
        // Identify drops invalid JPEG ICC payloads. An ICC APP2 marker must still prevent fallback.
        if (format == JpegFormat.Instance && HasJpegIccMarker(stream))
            throw UnusablePhotoIcc(path, "its JPEG ICC payload could not be read");
        return (BuiltInColorProfiles.Srgb(ProfileRole.Input), TransferState.ProfileEncoded, "assumed sRGB (untagged)");
    }

    private static (ColorProfileRef Profile, TransferState Transfer, string Basis) ResolveEmbeddedEncoding(
        byte[] bytes, string format, string id, string path, IColorManagementEngine engine)
    {
        uint declaredSize = bytes.Length >= 4 ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : 0;
        if (declaredSize < 132 || declaredSize > bytes.Length || !bytes.AsSpan(36, 4).SequenceEqual("acsp"u8))
            throw UnusablePhotoIcc(path, "its header is malformed or truncated");
        if (!bytes.AsSpan(16, 4).SequenceEqual("RGB "u8))
            throw new NotSupportedException($"Photo '{path}' contains a non-RGB embedded ICC profile. {RgbInputHelp}");

        var profile = ColorProfileRef.Create(bytes, $"Embedded {format} profile", ProfileRole.Input,
            new ProfileSource.Embedded(id, format));
        var validation = engine.Validate(profile);
        if (!validation.IsValid) throw UnusablePhotoIcc(path, validation.Message);
        return (profile, TransferState.ProfileEncoded, "embedded RGB ICC");
    }

    private static IColorTransformLease LeasePhotoTransform(IColorManagementEngine engine, ColorProfileRef profile,
        TransformPrecision precision, string path)
    {
        try
        {
            return engine.Lease(new ColorTransformRequest(profile, BuiltInColorProfiles.LinearAcesCg(),
                TransformPurpose.InputToWorking, precision: precision));
        }
        catch (ColorManagementException ex) when (profile.Source is ProfileSource.Embedded)
        {
            throw UnusablePhotoIcc(path, "LittleCMS could not build an RGB transform", ex);
        }
    }

    private static NotSupportedException UnusablePhotoIcc(string path, string reason, Exception? inner = null) =>
        new($"Photo '{path}' has an invalid or unreadable embedded ICC profile ({reason}). {RgbInputHelp}", inner);

    private static (ColorProfileRef Profile, TransferState Transfer, string Basis) ResolvePngEncoding(
        Stream stream, string id, string path, IColorManagementEngine engine)
    {
        // Identify exposes Gamma but omits sRGB, cHRM and iCCP. Read the color chunks before allocating pixels.
        stream.Position = 8; // PNG signature, already identified by ImageSharp.
        Span<byte> header = stackalloc byte[8];
        Span<byte> data = stackalloc byte[32];
        uint? gamma = null;
        bool srgb = false;
        bool? srgbChromaticities = null;
        byte[]? icc = null;
        string? malformedDeclaration = null;
        while (stream.Length - stream.Position >= header.Length)
        {
            stream.ReadExactly(header);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(header);
            ReadOnlySpan<byte> type = header[4..];
            long next = stream.Position + length + 4; // CRC
            if (type.SequenceEqual("IEND"u8)) break;
            if (type.SequenceEqual("iCCP"u8))
            {
                if (icc is not null) throw UnusablePhotoIcc(path, "it has multiple PNG iCCP chunks");
                icc = ReadPngIcc(stream, length, next, path);
            }
            else if (type.SequenceEqual("gAMA"u8) || type.SequenceEqual("cHRM"u8) || type.SequenceEqual("sRGB"u8))
            {
                bool isGamma = type.SequenceEqual("gAMA"u8);
                bool isChromaticity = type.SequenceEqual("cHRM"u8);
                int expectedLength = isGamma ? 4 : isChromaticity ? 32 : 1;
                if (length != expectedLength || next > stream.Length)
                    malformedDeclaration = "a malformed color declaration";
                else
                {
                    stream.ReadExactly(data[..expectedLength]);
                    if (isGamma) gamma = BinaryPrimitives.ReadUInt32BigEndian(data);
                    else if (isChromaticity) srgbChromaticities = IsSrgbChromaticity(data);
                    else if (data[0] <= 3) srgb = true;
                    else malformedDeclaration = "an invalid sRGB rendering intent";
                }
            }
            stream.Position = next;
        }

        if (icc is not null) return ResolveEmbeddedEncoding(icc, PngFormat.Instance.Name, id, path, engine);
        if (malformedDeclaration is not null) throw UnsupportedPngEncoding(path, malformedDeclaration);
        // The explicit sRGB chunk takes precedence over the gAMA and cHRM fallback declarations.
        if (srgb) return (BuiltInColorProfiles.Srgb(ProfileRole.Input), TransferState.ProfileEncoded, "sRGB chunk");
        if (srgbChromaticities == false) throw UnsupportedPngEncoding(path, "non-sRGB cHRM primaries or white point");
        string chromaticityBasis = srgbChromaticities == true ? ", sRGB cHRM" : "";
        string gammaValue = (gamma / 100_000.0)?.ToString("0.#####", CultureInfo.InvariantCulture) ?? "";
        if (gamma is >= 99_000 and <= 101_000)
            return (BuiltInColorProfiles.LinearExtendedSrgb(ProfileRole.Input), TransferState.LinearInProfilePrimaries,
                $"linear sRGB (gAMA={gammaValue}{chromaticityBasis})");
        if (gamma is not null and not (>= 45_355 and <= 45_555))
            throw UnsupportedPngEncoding(path, $"unsupported gAMA={gammaValue}");
        string basis = gamma.HasValue ? $"sRGB (gAMA={gammaValue}{chromaticityBasis})"
            : srgbChromaticities == true ? "sRGB cHRM, assumed sRGB transfer" : "assumed sRGB (untagged)";
        return (BuiltInColorProfiles.Srgb(ProfileRole.Input), TransferState.ProfileEncoded, basis);
    }

    private static byte[] ReadPngIcc(Stream stream, uint length, long next, string path)
    {
        const string unreadable = "its PNG iCCP payload could not be read";
        // Bound both the compressed chunk and the advertised decompressed profile.
        if (length > MaxPngIccBytes + 65_536 || next > stream.Length)
            throw UnusablePhotoIcc(path, "its PNG iCCP chunk exceeds the size limit or is truncated");
        byte[] chunk = new byte[(int)length];
        stream.ReadExactly(chunk);
        int separator = chunk.AsSpan().IndexOf((byte)0);
        int start = separator + 2; // Keyword terminator and compression method.
        if (separator is < 1 or > 79 || start >= chunk.Length || chunk[start - 1] != 0)
            throw UnusablePhotoIcc(path, unreadable);

        using var compressed = new MemoryStream(chunk, start, chunk.Length - start, writable: false);
        using var inflater = new ZLibStream(compressed, CompressionMode.Decompress);
        try
        {
            Span<byte> size = stackalloc byte[4];
            inflater.ReadExactly(size);
            uint lengthInHeader = BinaryPrimitives.ReadUInt32BigEndian(size);
            if (lengthInHeader is < 132 or > MaxPngIccBytes)
                throw UnusablePhotoIcc(path, "its PNG ICC header declares an invalid profile size");
            byte[] profile = new byte[(int)lengthInHeader];
            size.CopyTo(profile);
            inflater.ReadExactly(profile.AsSpan(size.Length));
            if (inflater.ReadByte() != -1)
                throw UnusablePhotoIcc(path, "its PNG ICC data exceeds the profile size declared in its header");
            return profile;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            throw UnusablePhotoIcc(path, unreadable, ex);
        }
    }

    private static bool IsSrgbChromaticity(ReadOnlySpan<byte> data)
    {
        // PNG cHRM order is white, red, green, blue, each as x/y scaled by 100,000.
        ReadOnlySpan<uint> srgb = [31270, 32900, 64000, 33000, 30000, 60000, 15000, 6000];
        for (int i = 0; i < srgb.Length; i++)
        {
            if (BinaryPrimitives.ReadUInt32BigEndian(data[(i * 4)..]) != srgb[i]) return false;
        }
        return true;
    }

    private static NotSupportedException UnsupportedPngEncoding(string path, string reason) =>
        new($"PNG '{path}' declares {reason}. Re-save it with an embedded RGB ICC profile or as 16-bit RGB TIFF.");

    private static bool HasJpegIccMarker(Stream stream)
    {
        stream.Position = 2; // SOI marker, already identified by ImageSharp.
        ReadOnlySpan<byte> identifier = "ICC_PROFILE\0"u8;
        Span<byte> buffer = stackalloc byte[identifier.Length];
        while (stream.ReadByte() == 0xff)
        {
            int marker;
            do { marker = stream.ReadByte(); } while (marker == 0xff);
            if (marker is -1 or 0xda or 0xd9) break; // EOF, start of scan, or end of image
            if (marker is 0x01 or (>= 0xd0 and <= 0xd7)) continue; // Standalone markers
            if (stream.ReadAtLeast(buffer[..2], 2, throwOnEndOfStream: false) < 2) break;
            int length = BinaryPrimitives.ReadUInt16BigEndian(buffer) - 2;
            if (length < 0 || length > stream.Length - stream.Position) break;
            long next = stream.Position + length;
            if (marker == 0xe2 && length >= identifier.Length)
            {
                stream.ReadExactly(buffer);
                if (buffer.SequenceEqual(identifier)) return true;
            }
            stream.Position = next;
        }
        return false;
    }
}
