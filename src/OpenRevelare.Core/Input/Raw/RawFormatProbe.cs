using OpenRevelare.Core.NativeRaw;

namespace OpenRevelare.Core;

internal static class RawFormatProbe
{
    private static readonly Dictionary<RawSourceCache.Revision, (long Pixels, bool CanHalfSize)> DecodePixelEstimates = new();
    private const int DecodePixelEstimateLimit = 512;

    /// <summary>Sensor size from the header, without unpacking or demosaicing the RAW.</summary>
    internal static long EstimateDecodePixels(string path) => EstimateDecodeInfo(path).Pixels;

    internal static (long Pixels, bool CanHalfSize) EstimateDecodeInfo(string path)
    {
        var revision = RawSourceCache.Revision.Capture(path);
        lock (DecodePixelEstimates)
            if (DecodePixelEstimates.TryGetValue(revision, out var cached)) return cached;

        long pixels;
        bool canHalfSize;
        try
        {
            using var raw = RawContext.OpenFile(path);
            pixels = Math.Max((long)raw.RawWidth * raw.RawHeight, (long)raw.Width * raw.Height);
            canHalfSize = raw.Geometry is { Filters: not 0, Rectangular: true, Orientation: >= 0 and <= 7,
                Width: > 0, Height: > 0 };
        }
        catch (Exception ex) when (ex is LibRawException or DllNotFoundException or EntryPointNotFoundException
            or BadImageFormatException or NotSupportedException)
        {
            // The selected decoder may still be able to read the file (e.g. DNG Converter).
            return default;
        }

        if (pixels <= 0 || RawSourceCache.Revision.Capture(path) != revision) return default;
        // The same original may be queued for preflight, preview, calibration and crop
        // thumbnails. Keep only its dimensions so repeated estimates need no file handle.
        lock (DecodePixelEstimates)
        {
            if (DecodePixelEstimates.Count >= DecodePixelEstimateLimit)
                DecodePixelEstimates.Remove(DecodePixelEstimates.Keys.First());
            DecodePixelEstimates[revision] = (pixels, canHalfSize);
        }
        return (pixels, canHalfSize);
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
    internal static bool IsRawExtension(string path)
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
    internal static bool LooksLikeFullColorTiff(string path)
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
    internal static int? ReadNefCompression(string path)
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
    /// every LibRaw open (see <see cref="RawLibRawSession.OpenAndProcess"/>) rather than at import alone, so a
    /// project carrying such a frame from an older version says the same thing.
    /// </summary>
    internal static string? UnsupportedRawReason(string path)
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
    internal static IReadOnlyCollection<string> RawExtensions => RawExts;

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
    internal static bool HasRawExtension(string path) => RawExts.Contains(Path.GetExtension(path));
}
