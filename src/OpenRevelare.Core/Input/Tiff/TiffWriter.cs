using System.Buffers;
using System.Runtime.InteropServices;
using BitMiracle.LibTiff.Classic;
using OpenRevelare.ColorManagement;

using CompressionMode = OpenRevelare.Core.TiffIO.CompressionMode;

namespace OpenRevelare.Core;

internal static class TiffWriter
{
    /// <summary>Lossless float capture intermediate, before inversion. Camera channels have no fabricated ICC.</summary>
    internal static void ExportCaptureIntermediate(ImageBuffer pixels, string path, bool linearAcesCg, string description)
        => ExportFile.Write(path, temporary => WriteTiffFloat32(pixels, temporary, CompressionMode.Deflate,
            linearAcesCg ? IccProfiles.Build(ColorSpaces.AcesCg) : null, description + "\nOR_CAPTURE_SOURCE_STEP="
                + pixels.SourceQuantisationStep.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>Write a 16-bit RGB TIFF. Data is quantised as-is (already encoded upstream).
    /// Roll annotations are NOT written here — they are burned into the contact sheet's info bar
    /// instead (see the GUI's SheetInfoBar), so exports carry no note-derived EXIF.
    ///
    /// Staged through <see cref="ExportFile.Write"/>: LibTiff truncates its destination on open,
    /// so a 60 MP write that fails partway would otherwise leave a stump where the previous good
    /// export was. Every caller gets this, which is the point of putting it here rather than at
    /// the call sites.</summary>
    internal static void ExportTiff16(ImageBuffer img, string path, CompressionMode mode = CompressionMode.Lzw,
                                    ColorSpace? iccSpace = null, string? description = null)
        => ExportFile.Write(path, target => WriteTiff16(img, target,
               mode, ProfileBytes(iccSpace is ColorSpace c ? Legacy(c) : null), description));

    /// <summary>
    /// As above, embedding the profile of any registered space. The caller is responsible for
    /// having actually rendered the pixels into <paramref name="iccSpace"/> — see
    /// <see cref="OutputRender"/>; a profile that disagrees with the data is worse than none.
    /// </summary>
    internal static void ExportTiff16(ImageBuffer img, string path, CompressionMode mode,
                                    ColorSpaceDef? iccSpace, string? description = null)
        => ExportFile.Write(path, target => WriteTiff16(
               img, target, mode, ProfileBytes(iccSpace), description));

    /// <summary>
    /// Typed TIFF exporter. Normalized frames use unsigned 16-bit samples; extended frames use
    /// IEEE-float32 so negative and greater-than-one values survive. Both variants embed the exact
    /// immutable profile bytes that travelled with the pixels.
    /// </summary>
    internal static void ExportTiff(
        RenderedFrame frame,
        string path,
        CompressionMode mode = CompressionMode.Lzw,
        string? description = null,
        ExportProfilePolicy profilePolicy = ExportProfilePolicy.EmbedExact,
        SourceExif? sourceExif = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.Encoding.Range == NumericRange.Extended)
        {
            ExportTiffFloat32(frame, path, mode, description, profilePolicy, sourceExif);
            return;
        }

        ExportTiff16(frame, path, mode, description, profilePolicy, sourceExif);
    }

    /// <summary>
    /// Typed normalized TIFF16 exporter. Extended frames are rejected rather than silently
    /// clipping them; use <see cref="ExportTiff"/> for automatic lossless storage selection.
    /// </summary>
    internal static void ExportTiff16(
        RenderedFrame frame,
        string path,
        CompressionMode mode = CompressionMode.Lzw,
        string? description = null,
        ExportProfilePolicy profilePolicy = ExportProfilePolicy.EmbedExact,
        SourceExif? sourceExif = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.Encoding.Range != NumericRange.Normalized)
        {
            throw new NotSupportedException(
                "TIFF16 requires normalized pixels; use typed ExportTiff for extended float32 output.");
        }
        byte[]? profileBytes = ExportColorPolicy.ResolveProfileBytes(frame, profilePolicy);
        ExportFile.Write(path, target =>
        {
            WriteTiff16(frame.Pixels, target, mode, profileBytes, description);
            sourceExif?.ApplyToTiff(target, frame.Pixels.Width, frame.Pixels.Height,
                frame.OutputProfile.Identity == BuiltInColorProfiles.For(ColorSpaces.Srgb, ProfileRole.Output).Identity);
        });
    }

    /// <summary>Typed IEEE-float32 TIFF exporter for extended-range pixels.</summary>
    internal static void ExportTiffFloat32(
        RenderedFrame frame,
        string path,
        CompressionMode mode = CompressionMode.Lzw,
        string? description = null,
        ExportProfilePolicy profilePolicy = ExportProfilePolicy.EmbedExact,
        SourceExif? sourceExif = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.Encoding.Range != NumericRange.Extended)
        {
            throw new NotSupportedException(
                "Float32 TIFF is reserved for frames whose typed numeric range is Extended.");
        }
        byte[]? profileBytes = ExportColorPolicy.ResolveProfileBytes(frame, profilePolicy);
        if (frame.Recipe.OmitIccOnExport)
        {
            string grade = frame.Recipe.DeliveryIntent == ExportDeliveryIntent.CineonGraded
                ? "graded pre-LUT: exposure+lights then contrast around 470" : "ungraded base";
            string signal = $"OpenRevelare DiV3 Cineon Printing Density Log (95..1023, 0.002 D/code; normalized q/1023 signed float32; {grade}; uncharacterized capture primaries, untagged float32)";
            description = string.IsNullOrWhiteSpace(description) ? signal : description + "\n" + signal;
        }
        ExportFile.Write(path, target =>
        {
            WriteTiffFloat32(frame.Pixels, target, mode, profileBytes, description);
            sourceExif?.ApplyToTiff(target, frame.Pixels.Width, frame.Pixels.Height, exactSrgb: false);
        });
    }

    /// <summary>Bridges the two-value legacy enum onto the registry.</summary>
    internal static ColorSpaceDef Legacy(ColorSpace c) =>
        c == ColorSpace.AdobeRgb ? ColorSpaces.AdobeRgb : ColorSpaces.Srgb;

    private static byte[]? ProfileBytes(ColorSpaceDef? space) =>
        space is ColorSpaceDef value ? IccProfiles.Build(value) : null;

    internal static void ExportTiff16(string path, int width, int height, Func<int, int, WorkingFrame> readRows)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        int stripRows = ExportRowsPerStrip(width, height, sizeof(ushort));
        // Align decode bands with TIFF strips so the writer never holds two bands to join a row.
        int bandRows = Math.Min(height, Math.Max(1, 8_000_000 / width / stripRows) * stripRows);
        var first = readRows(0, bandRows);
        if (first.Pixels.Width != width || first.Pixels.Height != bandRows)
            throw new InvalidDataException("Unexpected TIFF band dimensions.");
        ColorSpaceDef? profile = first.Admission is WorkingAdmission.ConvertedFromCharacterized
            or WorkingAdmission.AlreadyLinearAcesCg ? ColorSpaces.AcesCg : null;
        ExportFile.Write(path, target => WriteTiff16(first.Pixels, target, CompressionMode.None,
            ProfileBytes(profile), null, height, readRows));
    }

    private static void WriteTiff16(ImageBuffer img, string path, CompressionMode mode,
                                    byte[]? iccBytes, string? description, int? totalHeight = null,
                                    Func<int, int, WorkingFrame>? readRows = null)
    {
        Compression compression = mode switch
        {
            CompressionMode.None => Compression.NONE,
            CompressionMode.Deflate => Compression.DEFLATE,
            _ => Compression.LZW,
        };

        TiffRuntime.EnsureWarningsSuppressed();
        TiffRuntime.EnsureUserCommentTagRegistered();

        int w = img.Width, h = totalHeight ?? img.Height;
        using Tiff tif = Tiff.Open(path, TiffRuntime.TiffOpenWriteMode(w, h, sizeof(ushort)))
            ?? throw new IOException($"could not create TIFF: {path}");

        tif.SetField(TiffTag.IMAGEWIDTH, w);
        tif.SetField(TiffTag.IMAGELENGTH, h);
        tif.SetField(TiffTag.SAMPLESPERPIXEL, 3);
        tif.SetField(TiffTag.BITSPERSAMPLE, 16);
        tif.SetField(TiffTag.ORIENTATION, Orientation.TOPLEFT);
        tif.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
        tif.SetField(TiffTag.PHOTOMETRIC, Photometric.RGB);
        tif.SetField(TiffTag.COMPRESSION, compression);
        if (compression == Compression.LZW || compression == Compression.DEFLATE)
            tif.SetField(TiffTag.PREDICTOR, Predictor.HORIZONTAL); // improves 16-bit compression
        int rowsPerStrip = compression == Compression.LZW ? tif.DefaultStripSize(0) : ExportRowsPerStrip(w, h, sizeof(ushort));
        tif.SetField(TiffTag.ROWSPERSTRIP, rowsPerStrip);

        if (iccBytes is { Length: > 0 })
        {
            tif.SetField(TiffTag.ICCPROFILE, iccBytes.Length, iccBytes);
        }
        if (description is not null)
        {
            // TIFF ImageDescription (270) is spec'd 7-bit ASCII, so write an ASCII-safe
            // copy there for broad tool support and the FULL Unicode text in EXIF
            // UserComment (37510, UTF-16) so CJK notes survive losslessly. Same split
            // export.py makes, and for the same reason.
            tif.SetField(TiffTag.IMAGEDESCRIPTION, TiffRuntime.ToAsciiSafe(description));
            byte[] uc = System.Text.Encoding.ASCII.GetBytes("UNICODE\0")
                .Concat(System.Text.Encoding.Unicode.GetBytes(description)).ToArray();
            tif.SetField(TiffRuntime.ExifUserCommentTag, uc.Length, uc);
        }
        // The producing application — standard TIFF tag 305, always stamped.
        tif.SetField(TiffTag.SOFTWARE, TiffIO.SoftwareTag);

        if (compression == Compression.DEFLATE && BitConverter.IsLittleEndian)
        {
            WriteDeflateStrips(tif, img, rowsPerStrip, sizeof(ushort));
            tif.FlushData();
            return;
        }
        if (compression == Compression.LZW)
        {
            WriteLzwScanlines(tif, img, sizeof(ushort));
            tif.FlushData();
            return;
        }

        int bandStart = 0, bandRows = img.Height;
        float[] src = img.Data;
        byte[] strip = new byte[checked(w * 3 * sizeof(ushort) * rowsPerStrip)];
        for (int y = 0; y < h; y += rowsPerStrip)
        {
            if (readRows is not null && y - bandStart >= bandRows)
            {
                int count = Math.Min(bandRows, h - y);
                var band = readRows(y, count).Pixels;
                if (band.Width != w || band.Height != count)
                    throw new InvalidDataException("Unexpected TIFF band dimensions.");
                src = band.Data;
                bandStart = y;
            }
            int offset = checked((y - bandStart) * w * 3);
            int samples = checked(Math.Min(rowsPerStrip, h - y) * w * 3);
            ParallelSweep.Over(samples, (from, to) =>
            {
                SampleConversion.ToUInt16(src.AsSpan(offset + from, to - from),
                    MemoryMarshal.Cast<byte, ushort>(strip.AsSpan()).Slice(from, to - from));
            });
            // LibTiff's predictor may modify this buffer, so every strip is prepared afresh.
            if (tif.WriteEncodedStrip(y / rowsPerStrip, strip, samples * sizeof(ushort)) < 0)
                throw new IOException($"failed writing TIFF strip at row {y}");
        }

        tif.FlushData();
    }

    private static void WriteTiffFloat32(ImageBuffer img, string path, CompressionMode mode,
                                         byte[]? iccBytes, string? description)
    {
        Compression compression = mode switch
        {
            CompressionMode.None => Compression.NONE,
            CompressionMode.Deflate => Compression.DEFLATE,
            _ => Compression.LZW,
        };

        TiffRuntime.EnsureWarningsSuppressed();
        TiffRuntime.EnsureUserCommentTagRegistered();

        int w = img.Width, h = img.Height;
        using Tiff tif = Tiff.Open(path, TiffRuntime.TiffOpenWriteMode(w, h, sizeof(float)))
            ?? throw new IOException($"could not create TIFF: {path}");

        tif.SetField(TiffTag.IMAGEWIDTH, w);
        tif.SetField(TiffTag.IMAGELENGTH, h);
        tif.SetField(TiffTag.SAMPLESPERPIXEL, 3);
        tif.SetField(TiffTag.BITSPERSAMPLE, 32);
        tif.SetField(TiffTag.SAMPLEFORMAT, SampleFormat.IEEEFP);
        tif.SetField(TiffTag.ORIENTATION, Orientation.TOPLEFT);
        tif.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
        tif.SetField(TiffTag.PHOTOMETRIC, Photometric.RGB);
        tif.SetField(TiffTag.COMPRESSION, compression);
        // Do not use the integer horizontal predictor here. Floating-point predictor support
        // varies across TIFF readers, while raw LZW/Deflate float scanlines are portable.
        int rowsPerStrip = compression == Compression.LZW ? tif.DefaultStripSize(0) : ExportRowsPerStrip(w, h, sizeof(float));
        tif.SetField(TiffTag.ROWSPERSTRIP, rowsPerStrip);

        if (iccBytes is { Length: > 0 })
            tif.SetField(TiffTag.ICCPROFILE, iccBytes.Length, iccBytes);
        if (description is not null)
        {
            tif.SetField(TiffTag.IMAGEDESCRIPTION, TiffRuntime.ToAsciiSafe(description));
            byte[] uc = System.Text.Encoding.ASCII.GetBytes("UNICODE\0")
                .Concat(System.Text.Encoding.Unicode.GetBytes(description)).ToArray();
            tif.SetField(TiffRuntime.ExifUserCommentTag, uc.Length, uc);
        }
        tif.SetField(TiffTag.SOFTWARE, TiffIO.SoftwareTag);

        if (compression == Compression.DEFLATE && BitConverter.IsLittleEndian)
        {
            WriteDeflateStrips(tif, img, rowsPerStrip, sizeof(float));
            tif.FlushData();
            return;
        }
        if (compression == Compression.LZW)
        {
            WriteLzwScanlines(tif, img, sizeof(float));
            tif.FlushData();
            return;
        }

        float[] src = img.Data;
        int rowSamples = checked(w * 3);
        byte[] strip = new byte[checked(rowSamples * sizeof(float) * rowsPerStrip)];
        for (int y = 0; y < h; y += rowsPerStrip)
        {
            int samples = checked(Math.Min(rowsPerStrip, h - y) * rowSamples);
            ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(src.AsSpan(checked(y * rowSamples), samples));
            bytes.CopyTo(strip);
            if (tif.WriteEncodedStrip(y / rowsPerStrip, strip, bytes.Length) < 0)
                throw new IOException($"failed writing float TIFF strip at row {y}");
        }

        tif.FlushData();
    }

    // Small default strips often contain just one photographic scanline. Larger bounded
    // strips amortize codec setup and per-row dispatch without allocating a whole image.
    private static int ExportRowsPerStrip(int width, int height, int bytesPerSample)
        => Math.Clamp((256 * 1024) / checked(width * 3 * bytesPerSample), 1, height);

    private static void WriteLzwScanlines(Tiff tif, ImageBuffer image, int bytesPerSample)
    {
        int width = image.Width, height = image.Height;
        float[] source = image.Data;
        int samples = checked(width * 3);
        byte[] row = new byte[checked(samples * bytesPerSample)];
        for (int y = 0; y < height; y++)
        {
            var scanline = source.AsSpan(checked(y * samples), samples);
            if (bytesPerSample == sizeof(ushort))
            {
                SampleConversion.ToUInt16(scanline,
                    MemoryMarshal.Cast<byte, ushort>(row.AsSpan()));
            }
            else MemoryMarshal.AsBytes(scanline).CopyTo(row);
            if (!tif.WriteScanline(row, y)) throw new IOException($"failed writing LZW TIFF scanline {y}");
        }
    }

    /// <summary>Compress independent strips with the runtime's zlib backend, in bounded batches.
    /// Workers never touch the LibTiff handle; the owner writes completed strips in order.</summary>
    private static void WriteDeflateStrips(Tiff tif, ImageBuffer image, int rowsPerStrip, int bytesPerSample)
    {
        int rowSamples = checked(image.Width * 3);
        int strips = (image.Height + rowsPerStrip - 1) / rowsPerStrip;
        int limit = ExportExecution.IsSequential ? 1 : ExportExecution.UsesBoundedBuffers ? 2 : 4;
        int workers = Math.Min(strips, Math.Clamp(Environment.ProcessorCount / 2, 1, limit));
        int stripBytes = checked(Math.Min(rowsPerStrip, image.Height) * rowSamples * bytesPerSample);
        var buffers = new DeflateStripBuffer[workers];
        var options = new ParallelOptions { MaxDegreeOfParallelism = workers };
        try
        {
            for (int i = 0; i < workers; i++) buffers[i] = new DeflateStripBuffer(stripBytes);
            for (int first = 0; first < strips; first += workers)
            {
                int count = Math.Min(workers, strips - first);
                Parallel.For(0, count, options, i =>
                {
                    int y = (first + i) * rowsPerStrip;
                    int rows = Math.Min(rowsPerStrip, image.Height - y);
                    int samples = checked(rows * rowSamples);
                    int bytes = checked(samples * bytesPerSample);
                    DeflateStripBuffer buffer = buffers[i];
                    byte[] raw = buffer.Raw;
                    var source = image.Data.AsSpan(checked(y * rowSamples), samples);
                    if (bytesPerSample == sizeof(ushort))
                    {
                        var words = MemoryMarshal.Cast<byte, ushort>(raw.AsSpan(0, bytes));
                        SampleConversion.ToUInt16(source, words);
                        TiffPredictor.ApplyHorizontal(words, rowSamples);
                    }
                    else MemoryMarshal.AsBytes(source).CopyTo(raw);

                    MemoryStream packed = buffer.Packed;
                    packed.SetLength(0);
                    packed.Position = 0;
                    using (var zip = new System.IO.Compression.ZLibStream(packed,
                        System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
                        zip.Write(raw.AsSpan(0, bytes));
                });
                for (int i = 0; i < count; i++)
                {
                    MemoryStream packed = buffers[i].Packed;
                    if (tif.WriteRawStrip(first + i, packed.GetBuffer(), checked((int)packed.Length)) < 0)
                        throw new IOException($"failed writing Deflate TIFF strip {first + i}");
                }
            }
        }
        finally
        {
            // Parallel.For joins every worker before returning or throwing. No rented memory
            // is returned while a compressor or the TIFF writer can still reference it.
            foreach (DeflateStripBuffer? buffer in buffers) buffer?.Dispose();
        }
    }

    private sealed class DeflateStripBuffer : IDisposable
    {
        public byte[] Raw { get; }
        public MemoryStream Packed { get; }

        public DeflateStripBuffer(int capacity)
        {
            Raw = ArrayPool<byte>.Shared.Rent(capacity);
            try { Packed = new MemoryStream(capacity); }
            catch
            {
                ArrayPool<byte>.Shared.Return(Raw);
                throw;
            }
        }

        public void Dispose()
        {
            Packed.Dispose();
            ArrayPool<byte>.Shared.Return(Raw);
        }
    }
}
