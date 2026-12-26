using BitMiracle.LibTiff.Classic;

namespace OpenRevelare.Core;

/// <summary>
/// <see cref="WriteSceneLinear"/> stores a reconstructed positive as float32 with a separate SDR thumbnail.
/// <see cref="Write"/> writes the finished positive as a LINEAR DNG — a 16-bit LinearRaw image plus the colour tags
/// that say what its numbers mean.
///
/// The main image carries the finished SDR grade in linear light. The embedded profile requests
/// an identity tone curve and no automatic black subtraction so readers that honor it start
/// from the finished look. Readers may apply their own RAW defaults.
///
/// WHAT IS IN IT. The pixels are the ordinary SDR render in the roll's output space with that
/// space's transfer function undone, so they are linear light in those primaries, bounded to [0,1] and
/// quantised to 16 bits. <c>ColorMatrix1</c> states those primaries the way DNG wants them (XYZ D50
/// → this space), and <c>AsShotNeutral</c> is 1,1,1 because the white balance is already in the
/// pixels — the film base was neutralised in the density domain, which is the whole point of the
/// program, and a DNG that claimed a camera white balance on top would have the host undo it.
///
/// WHAT IT IS NOT. Not the scene-linear ACEScg master (that is the float32 TIFF, which keeps values
/// above 1.0 and outside the primaries), and not a repackaged camera RAW — the mosaic is long gone
/// by here, and the demosaic, the lens corrections and the inversion are all baked in.
///
/// STRUCTURE. DNG asks for a reduced-size preview in IFD0 and the real image in a SubIFD, which is
/// also what readers look for first, so that is what this writes: an 8-bit RGB thumbnail in IFD0
/// carrying the colour tags, and the 16-bit LinearRaw in one SubIFD.
///
/// Both strips are UNCOMPRESSED, and that is a decision rather than an omission. DNG allows deflate
/// (compression 8) and a 60 MP frame at 360 MB is a real argument for it — but the LibRaw this
/// program ships is built without zlib, so it answers a deflated DNG with LIBRAW_DATA_ERROR
/// (measured, not assumed: the round-trip test below failed on exactly that). A linear DNG is also
/// an INPUT route here — scanner linear DNGs come in through the same decoder — so writing a
/// variant the program cannot read back would mean an export that will not re-import. A large file
/// beats a file our own decoder rejects. Revisit if LibRaw is ever rebuilt with zlib.
/// </summary>
public static class LinearDng
{
    /// <summary>Longest edge of the embedded preview. Big enough for a file browser, small enough
    /// not to matter next to the main image.</summary>
    private const int ThumbnailLongEdge = 256;

    /// <summary>DNG's code for "linear, demosaiced, still raw" — the photometric this file exists
    /// to write. 34892 in the TIFF/EP registry.</summary>
    private const ushort PhotometricLinearRaw = 34892;
    public const float SceneLinearScale = 16f;
    public const string LinearPositiveMarker = "OR_LINEAR_POSITIVE=1";

    public static bool IsOpenRevelareLinearPositiveDng(string path)
    {
        try
        {
            using var tiff = TiffIO.OpenRead(path);
            if (tiff?.GetField((TiffTag)50706) is null) return false;
            return tiff.GetField(TiffTag.IMAGEDESCRIPTION)?[0].ToString().Contains(LinearPositiveMarker, StringComparison.Ordinal) == true
                || tiff.GetField(TiffTag.MODEL)?[0].ToString().StartsWith("OpenRevelare SceneLinear", StringComparison.Ordinal) == true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    public static void WriteSceneLinear(ImageBuffer sceneLinear, ImageBuffer previewDisplayReferred,
        ColorSpaceDef workingSpace, ColorSpaceDef previewSpace, string path,
        string? cameraModel = null, SourceExif? sourceExif = null) =>
        WriteDng(sceneLinear, previewDisplayReferred, workingSpace, previewSpace, path,
            cameraModel ?? $"OpenRevelare SceneLinear {workingSpace.Name}", sourceExif, false, scene: true);


    /// <summary>
    /// Write <paramref name="displayReferred"/> — a finished render, encoded with
    /// <paramref name="space"/>'s curve — as a linear DNG at <paramref name="path"/>.
    ///
    /// The buffer is NOT modified: decoding writes directly into the separate 16-bit payload,
    /// because callers may still hold the encoded frame for a thumbnail.
    /// </summary>
    /// <param name="cameraModel">DNG camera identity. Omit to identify the renderer and output space.</param>
    /// <param name="markOutputReferred">Write ColorimetricReference for the finished SDR render.
    /// Omit the tag for RAW readers such as PhotoLab that reject it.</param>
    public static void Write(ImageBuffer displayReferred, ColorSpaceDef space, string path,
                             string? cameraModel = null, SourceExif? sourceExif = null,
                             bool markOutputReferred = true) =>
        WriteDng(displayReferred, displayReferred, space, space, path, cameraModel, sourceExif, markOutputReferred, scene: false);

    private static void WriteDng(ImageBuffer main, ImageBuffer preview, ColorSpaceDef space, ColorSpaceDef previewSpace,
        string path, string? cameraModel, SourceExif? sourceExif, bool markOutputReferred, bool scene)
    {
        ImageBuffer thumbSource = Resample.ToLongEdge(preview, ThumbnailLongEdge, allowUpscale: false);
        byte[] thumb = Quantise8(thumbSource);

        var ifd0 = new List<Entry>
        {
            Entry.Long(254, 1),                                    // NewSubfileType: TIFF requires LONG
            Entry.Long(256, (uint)thumbSource.Width),
            Entry.Long(257, (uint)thumbSource.Height),
            Entry.Shorts(258, 8, 8, 8),                            // BitsPerSample
            Entry.Short(259, 1),                                   // Compression: none
            Entry.Short(262, 2),                                   // PhotometricInterpretation: RGB
            Entry.Ascii(271, "OpenRevelare"),                      // Make
            Entry.Ascii(272, cameraModel ?? $"OpenRevelare {space.Name}"),   // Model
            Entry.Placeholder(273, EntryType.Long, 1),             // StripOffsets — patched below
            Entry.Short(277, 3),                                   // SamplesPerPixel
            Entry.Long(278, (uint)thumbSource.Height),             // RowsPerStrip: one strip
            Entry.Long(279, (uint)thumb.Length),                   // StripByteCounts
            Entry.Short(284, 1),                                   // PlanarConfiguration: chunky
            Entry.Placeholder(330, EntryType.Long, 1),             // SubIFDs — patched below
            Entry.Bytes(50706, 1, 4, 0, 0),                        // DNGVersion 1.4.0.0
            Entry.Bytes(50707, 1, scene ? (byte)4 : (byte)1, 0, 0),     // DNGBackwardVersion
            Entry.Ascii(50708, cameraModel ?? $"OpenRevelare {space.Name}"),  // UniqueCameraModel
            Entry.Rationals(50728, 1d, 1d, 1d),                    // AsShotNeutral: already balanced
            Entry.SignedRationals(50721, ColorMatrixD50(space)),   // ColorMatrix1
            Entry.Short(50778, 23),                                // CalibrationIlluminant1: D50
            Entry.Long(51110, 1),                                  // DefaultBlackRender: none
            // The PREVIEW's profile, not the raw's: IFD0 holds display-referred pixels encoded in
            // the output space, and a file browser that assumed sRGB would show an Adobe RGB or P3
            // roll's thumbnail undersaturated. The raw itself is described by ColorMatrix1 above.
            Entry.Undefined(34675, IccProfiles.Build(previewSpace)),       // InterColorProfile
        };
        if (scene)
        {
            ifd0.Add(Entry.Ascii(270, "OpenRevelare Reconstructed Scene-Linear Positive DNG 1.4 " +
                $"(ACEScg working approximation; scale=1/16, BaselineExposure=+4 EV; {LinearPositiveMarker})"));
            ifd0.Add(Entry.Ascii(305, TiffIO.SoftwareTag));
            ifd0.Add(Entry.SignedRationals(50730, [4d]));
            ifd0.Add(Entry.Rationals(50734, 1d));
            ifd0.Add(Entry.Short(50879, 0));
        }
        else ifd0.Add(Entry.Floats(50940, 0f, 0f, 1f, 1f));
        if (markOutputReferred)
            ifd0.Add(Entry.Short(50879, 1));                         // ColorimetricReference: output-referred

        var subIfd = new List<Entry>
        {
            Entry.Long(254, 0),                                    // NewSubfileType: the main image (LONG)
            Entry.Long(256, (uint)main.Width),
            Entry.Long(257, (uint)main.Height),
            scene ? Entry.Shorts(258, 32, 32, 32) : Entry.Shorts(258, 16, 16, 16),
            Entry.Short(259, 1),                                   // Compression: none (see the remarks)
            Entry.Short(262, PhotometricLinearRaw),
            Entry.Placeholder(273, EntryType.Long, 1),             // StripOffsets — patched below
            Entry.Short(277, 3),
            Entry.Long(278, (uint)main.Height),
            Entry.Placeholder(279, EntryType.Long, 1),
            Entry.Short(284, 1),
            scene ? Entry.Shorts(339, 3, 3, 3) : Entry.Shorts(339, 1, 1, 1), // SampleFormat
            Entry.Shorts(50713, 1, 1),                             // BlackLevelRepeatDim
            Entry.Rationals(50714, 0d, 0d, 0d),                    // BlackLevel, one per sample
            scene ? Entry.Longs(50717, 1, 1, 1) : Entry.Longs(50717, 65535, 65535, 65535),
        };

        ifd0.Sort(static (a, b) => a.Tag.CompareTo(b.Tag));        // TIFF requires ascending tags
        subIfd.Sort(static (a, b) => a.Tag.CompareTo(b.Tag));

        ExportFile.Write(path, staging =>
        {
            WriteFile(staging, ifd0, subIfd, thumb, main.Data, space, scene);
            sourceExif?.ApplyToTiff(staging, main.Width, main.Height, exactSrgb: false, preserveCameraIdentity: scene);
        });
    }

    /// <summary>
    /// DNG's <c>ColorMatrix1</c>: XYZ (D50, the DNG reference) → this space's linear RGB. It is the
    /// inverse of the space's own primaries matrix, because for this file the "camera" IS the output
    /// space.
    /// </summary>
    private static double[] ColorMatrixD50(ColorSpaceDef space)
    {
        double[,] m = ColorSpaces.Invert3(ColorSpaces.ToXyzD50(space));
        return [m[0, 0], m[0, 1], m[0, 2], m[1, 0], m[1, 1], m[1, 2], m[2, 0], m[2, 1], m[2, 2]];
    }

    private static void WriteRawSamples(BinaryWriter writer, float[] source, ColorSpaceDef space)
    {
        // The TIFF strip is contiguous on disk. Quantizing and writing it in blocks
        // keeps the DNG layout identical with a fixed-size conversion buffer.
        var block = new ushort[Math.Min(source.Length, 512 * 1024)];
        var decode = new OutputRender.SampleDecoder(space);
        for (int offset = 0; offset < source.Length;)
        {
            int count = Math.Min(block.Length, source.Length - offset);
            int start = offset;
            ParallelSweep.Over(count, (from, to) =>
            {
                for (int i = from; i < to; i++)
                {
                    float v = decode.Decode(source[start + i]);
                    ushort sample = v <= 0f ? (ushort)0 : v >= 1f ? (ushort)65535 : (ushort)MathF.Round(v * 65535f);
                    block[i] = BitConverter.IsLittleEndian ? sample
                        : System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(sample);
                }
            });
            writer.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(block.AsSpan(0, count)));
            offset += count;
        }
    }

    /// <summary>The preview stays DISPLAY-REFERRED: it is looked at, not computed with.</summary>
    private static byte[] Quantise8(ImageBuffer displayReferred)
    {
        var bytes = new byte[displayReferred.Data.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            float v = displayReferred.Data[i];
            bytes[i] = v <= 0f ? (byte)0 : v >= 1f ? (byte)255 : (byte)MathF.Round(v * 255f);
        }
        return bytes;
    }

    // ── The TIFF container ────────────────────────────────────────────────────────────────────
    //
    // Written by hand rather than through LibTiff: DNG is almost entirely private tags, and adding
    // twenty of them to LibTiff's field registry costs more code than the eighty lines below, all
    // of it in a place where a mistake is harder to see. The file shape here is fixed — two IFDs,
    // one strip each, little-endian — so the layout can be computed in one pass and written in the
    // next.

    private enum EntryType : ushort
    {
        Byte = 1, Ascii = 2, Short = 3, Long = 4, Rational = 5, Undefined = 7, SignedRational = 10, Float = 11,
    }

    /// <summary>One IFD entry. <see cref="Payload"/> is the value as bytes; anything over four of
    /// them is written in the value area and referred to by offset.</summary>
    private sealed class Entry(ushort tag, EntryType type, uint count, byte[] payload)
    {
        public ushort Tag { get; } = tag;
        public EntryType Type { get; } = type;
        public uint Count { get; } = count;
        public byte[] Payload { get; set; } = payload;
        public bool Inline => Payload.Length <= 4;

        public static Entry Short(ushort tag, ushort value) => new(tag, EntryType.Short, 1, BitConverter.GetBytes(value));
        public static Entry Shorts(ushort tag, params ushort[] values)
            => new(tag, EntryType.Short, (uint)values.Length, values.SelectMany(BitConverter.GetBytes).ToArray());
        public static Entry Long(ushort tag, uint value) => new(tag, EntryType.Long, 1, BitConverter.GetBytes(value));
        public static Entry Longs(ushort tag, params uint[] values)
            => new(tag, EntryType.Long, (uint)values.Length, values.SelectMany(BitConverter.GetBytes).ToArray());
        public static Entry Floats(ushort tag, params float[] values)
            => new(tag, EntryType.Float, (uint)values.Length, values.SelectMany(BitConverter.GetBytes).ToArray());
        public static Entry Bytes(ushort tag, params byte[] values) => new(tag, EntryType.Byte, (uint)values.Length, values);
        public static Entry Undefined(ushort tag, byte[] values) => new(tag, EntryType.Undefined, (uint)values.Length, values);

        public static Entry Ascii(ushort tag, string text)
        {
            byte[] bytes = System.Text.Encoding.ASCII.GetBytes(text + '\0');
            return new Entry(tag, EntryType.Ascii, (uint)bytes.Length, bytes);
        }

        /// <summary>A value only the finished layout knows — a strip or an IFD offset.</summary>
        public static Entry Placeholder(ushort tag, EntryType type, uint count)
            => new(tag, type, count, new byte[4]);

        public static Entry Rationals(ushort tag, params double[] values)
            => new(tag, EntryType.Rational, (uint)values.Length,
                   values.SelectMany(v => Rational(v, signed: false)).ToArray());

        public static Entry SignedRationals(ushort tag, double[] values)
            => new(tag, EntryType.SignedRational, (uint)values.Length,
                   values.SelectMany(v => Rational(v, signed: true)).ToArray());

        /// <summary>
        /// A rational with a fixed denominator of 1 000 000. DNG's colour matrices are small numbers
        /// with no exact fractional form, and six decimal places is finer than the matrices
        /// themselves are known — Adobe's own profiles state them to four.
        /// </summary>
        private static byte[] Rational(double value, bool signed)
        {
            const int denominator = 1_000_000;
            var bytes = new byte[8];
            if (signed) BitConverter.GetBytes((int)Math.Round(value * denominator)).CopyTo(bytes, 0);
            else BitConverter.GetBytes((uint)Math.Round(Math.Max(0d, value) * denominator)).CopyTo(bytes, 0);
            BitConverter.GetBytes((uint)denominator).CopyTo(bytes, 4);
            return bytes;
        }
    }

    private static void WriteFile(string path, List<Entry> ifd0, List<Entry> subIfd,
                                  byte[] thumb, float[] raw, ColorSpaceDef space, bool scene)
    {
        // ── Layout. Everything is a function of the entry counts, so no seeking back is needed
        // except to fill the placeholders, which happens before a byte is written.
        uint ifd0Offset = 8;
        uint ifd0Size = (uint)(2 + 12 * ifd0.Count + 4);
        uint subIfdOffset = ifd0Offset + ifd0Size;
        uint subIfdSize = (uint)(2 + 12 * subIfd.Count + 4);

        uint cursor = subIfdOffset + subIfdSize;
        foreach (Entry e in ifd0.Concat(subIfd))
        {
            if (e.Inline) continue;
            e.Payload = WordAligned(e.Payload);   // every value offset must be even
            cursor += (uint)e.Payload.Length;
        }

        uint thumbOffset = cursor;
        cursor += (uint)thumb.Length;
        if (cursor % 2 != 0) cursor++;            // the raw strip starts on an even boundary
        uint rawOffset = cursor;
        uint rawBytes = scene ? SceneStripBytes(rawOffset, raw.Length) : (uint)raw.Length * sizeof(ushort);
        Patch(subIfd, 279, rawBytes);

        Patch(ifd0, 330, subIfdOffset);
        Patch(ifd0, 273, thumbOffset);
        Patch(subIfd, 273, rawOffset);

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var w = new BinaryWriter(fs);
        w.Write((byte)'I'); w.Write((byte)'I');
        w.Write((ushort)42);
        w.Write(ifd0Offset);

        uint values = subIfdOffset + subIfdSize;
        values = WriteIfd(w, ifd0, values, nextIfd: 0);
        values = WriteIfd(w, subIfd, values, nextIfd: 0);
        foreach (Entry e in ifd0.Concat(subIfd))
        {
            if (e.Inline) continue;
            w.Write(e.Payload);
        }

        w.Write(thumb);
        if (fs.Position % 2 != 0) w.Write((byte)0);
        if (scene) WriteSceneSamples(w, raw);
        else WriteRawSamples(w, raw, space);
    }

    internal static uint SceneStripBytes(uint rawOffset, int samples)
    {
        ulong rawBytes = (ulong)samples * sizeof(float);
        if (rawOffset + rawBytes > uint.MaxValue)
            throw new InvalidOperationException("Scene-linear DNG exceeds Classic TIFF 4 GiB limit.");
        return (uint)rawBytes;
    }

    private static void WriteSceneSamples(BinaryWriter writer, float[] raw)
    {
        var block = new byte[64 * 1024];
        for (int offset = 0; offset < raw.Length;)
        {
            int count = Math.Min(block.Length / sizeof(float), raw.Length - offset);
            for (int i = 0; i < count; i++)
            {
                float e = raw[offset + i];
                System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(block.AsSpan(i * sizeof(float)),
                    float.IsFinite(e) && e > 0 ? e / SceneLinearScale : 0);
            }
            writer.Write(block, 0, count * sizeof(float));
            offset += count;
        }
    }

    /// <summary>Pads a value to an even length: TIFF requires every value offset to be
    /// word-aligned, and the values are laid end to end.</summary>
    private static byte[] WordAligned(byte[] payload)
        => payload.Length % 2 == 0 ? payload : [.. payload, (byte)0];

    private static void Patch(List<Entry> ifd, ushort tag, uint value)
        => ifd.First(e => e.Tag == tag).Payload = BitConverter.GetBytes(value);

    /// <summary>
    /// Writes one IFD, taking <paramref name="valueCursor"/> as the next free byte of the value
    /// area and returning where it ends up — so the second IFD's values follow the first's without
    /// either having to know the other's size.
    /// </summary>
    private static uint WriteIfd(BinaryWriter w, List<Entry> entries, uint valueCursor, uint nextIfd)
    {
        w.Write((ushort)entries.Count);
        foreach (Entry e in entries)
        {
            w.Write(e.Tag);
            w.Write((ushort)e.Type);
            w.Write(e.Count);
            if (e.Inline)
            {
                // Inline values are left-aligned in the four bytes, the rest zero.
                var four = new byte[4];
                e.Payload.CopyTo(four, 0);
                w.Write(four);
            }
            else
            {
                w.Write(valueCursor);
                valueCursor += (uint)e.Payload.Length;
            }
        }
        w.Write(nextIfd);
        return valueCursor;
    }
}
