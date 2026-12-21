using BitMiracle.LibTiff.Classic;
using OpenRevelare.ColorManagement;

namespace OpenRevelare.Core;

internal static class TiffRuntime
{
    // EXIF UserComment (37510) lives in an EXIF sub-IFD by the spec, so LibTiff refuses
    // SetField for it on the main IFD. tifffile writes it into the main IFD anyway via
    // extratags, and that is what export.py relies on — so mirror it by registering the
    // tag as a custom field. Without this the tag is silently dropped and non-ASCII
    // descriptions (the CJK notes the split exists for) are lost.
    internal const TiffTag ExifUserCommentTag = (TiffTag)37510;

    private static readonly object InitLock = new();
    private static Tiff.TiffExtendProc? _parentExtender;
    private static bool _extenderRegistered;

    /// <summary>
    /// Silences LibTiff's WARNING stream while leaving errors untouched.
    ///
    /// A Flextight .fff is a valid TIFF carrying Hasselblad's private tags, and LibTiff announces
    /// each one it does not recognise — six lines per open (tags 34152 / 46277 / 46279 / 50457 /
    /// 50458, plus "tags are not sorted in ascending order"). Nothing is wrong, and the file is
    /// read correctly, but the noise repeats on every preview and every export, and it reads to a
    /// user as though their scan were damaged.
    ///
    /// Only <see cref="TiffErrorHandler.WarningHandler"/> is overridden. The error handlers are
    /// deliberately left to the base implementation: a genuine failure must stay visible, and a
    /// handler that swallowed both would hide the diagnostics that make a broken file
    /// debuggable.
    /// </summary>
    private sealed class WarningSuppressor : TiffErrorHandler
    {
        public override void WarningHandler(Tiff tif, string method, string format, params object[] args) { }
        public override void WarningHandlerExt(Tiff tif, object clientData, string method, string format, params object[] args) { }
    }

    private static bool _warningsSuppressed;

    /// <summary>
    /// Install <see cref="WarningSuppressor"/> once per process.
    ///
    /// LibTiff's handler is global rather than per-file, so this is set up on first use and left
    /// in place — swapping it around individual opens would race as soon as two decodes overlap,
    /// which they routinely do (see ImageIo's decode gate).
    /// </summary>
    internal static void EnsureWarningsSuppressed()
    {
        if (Volatile.Read(ref _warningsSuppressed)) return;
        lock (InitLock)
        {
            if (_warningsSuppressed) return;
            Tiff.SetErrorHandler(new WarningSuppressor());
            Volatile.Write(ref _warningsSuppressed, true);
        }
    }

    internal static void EnsureUserCommentTagRegistered()
    {
        if (Volatile.Read(ref _extenderRegistered)) return;
        lock (InitLock)
        {
            if (_extenderRegistered) return;
            var previous = Tiff.SetTagExtender(tif =>
            {
                var info = new[]
                {
                    new TiffFieldInfo(ExifUserCommentTag, -1, -1, TiffType.UNDEFINED,
                                      FieldBit.Custom, true, true, "EXIFUserComment"),
                };
                tif.MergeFieldInfo(info, info.Length);
                Volatile.Read(ref _parentExtender)?.Invoke(tif);
            });
            Volatile.Write(ref _parentExtender, previous);
            Volatile.Write(ref _extenderRegistered, true);
        }
    }

    internal static Tiff? OpenRead(string path)
    {
        EnsureWarningsSuppressed();
        // The exporter stores UserComment in the main IFD, where it is a custom field.
        EnsureUserCommentTagRegistered();
        return Tiff.Open(path, "r");
    }

    /// <summary>Open the actual scan image, including VueScan DNG SubIFDs.</summary>
    internal static Tiff? OpenInput(string path)
    {
        Tiff? tif = OpenRead(path);
        if (tif is null) return null;
        try { ScannerDng.SelectImage(tif); return tif; }
        catch { tif.Dispose(); throw; }
    }

    /// <summary>Raw ICC profile bytes embedded in the TIFF (tag 34675), or null.</summary>
    internal static byte[]? ReadIccBytes(Tiff tif)
    {
        try
        {
            var f = tif.GetField(TiffTag.ICCPROFILE);
            // LibTiff hands back [count, bytes] for this tag.
            if (f is { Length: >= 2 })
            {
                byte[] icc = f[1].ToByteArray();
                if (icc.Length >= 132) return icc;
            }
        }
        catch (Exception) { /* absent or unreadable profile → caller assumes linear */ }
        return null;
    }

    internal static bool TryReadIccPayloadStrict(Tiff tif, string path, out byte[]? payload)
    {
        payload = null;
        FieldValue[]? field;
        try
        {
            field = tif.GetField(TiffTag.ICCPROFILE);
        }
        catch (Exception ex)
            when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            throw new ColorManagementException(
                $"TIFF ICC tag in '{Path.GetFileName(path)}' is present but unreadable.", ex);
        }

        if (field is null) return false;
        if (field.Length < 2)
        {
            throw new ColorManagementException(
                $"TIFF ICC tag in '{Path.GetFileName(path)}' has no profile payload.");
        }

        try
        {
            int declaredLength = field[0].ToInt();
            byte[] bytes = field[1].ToByteArray();
            if (declaredLength <= 0 || bytes.Length == 0)
            {
                throw new ColorManagementException(
                    $"TIFF ICC tag in '{Path.GetFileName(path)}' contains an empty profile.");
            }
            if (declaredLength != bytes.Length)
            {
                throw new ColorManagementException(
                    $"TIFF ICC tag in '{Path.GetFileName(path)}' declares {declaredLength} bytes " +
                    $"but exposes {bytes.Length} bytes.");
            }
            payload = bytes;
            return true;
        }
        catch (ColorManagementException)
        {
            throw;
        }
        catch (Exception ex)
            when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            throw new ColorManagementException(
                $"TIFF ICC tag in '{Path.GetFileName(path)}' is malformed.", ex);
        }
    }

    /// <summary>
    /// Returns true for 32-bit IEEE-float storage and false for baseline unsigned integer
    /// storage. Other sample layouts are rejected before any scanline is interpreted.
    /// </summary>
    internal static bool ValidateSampleStorage(Tiff tif, int bitsPerSample)
    {
        FieldValue[]? field = tif.GetField(TiffTag.SAMPLEFORMAT);
        SampleFormat? sampleFormat = field is { Length: > 0 }
            ? (SampleFormat)field[0].ToInt()
            : null;

        if (bitsPerSample == 32 && sampleFormat == SampleFormat.IEEEFP)
            return true;
        if (bitsPerSample is 8 or 16
            && (sampleFormat is null || sampleFormat == SampleFormat.UINT))
            return false;

        string describedFormat = sampleFormat?.ToString() ?? "default unsigned";
        throw new NotSupportedException(
            $"unsupported TIFF sample storage: BitsPerSample={bitsPerSample}, " +
            $"SampleFormat={describedFormat} (need uint8, uint16, or IEEE-float32)");
    }

    /// <summary>The encoded-domain code step the probes are built from, off the header alone.</summary>
    internal static float ProbeCodeStep(Tiff tif)
    {
        int bps = tif.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt();
        bool isFloat = ValidateSampleStorage(tif, bps);
        return isFloat ? CaptureSourceStep(tif) : bps == 16 ? 1.0f / 65535.0f : 1.0f / 255.0f;
    }

    internal static float CaptureSourceStep(Tiff tif)
    {
        string description = tif.GetField(TiffTag.IMAGEDESCRIPTION)?[0].ToString() ?? "";
        const string prefix = "OR_CAPTURE_SOURCE_STEP=";
        string? line = description.Split('\n').FirstOrDefault(v => v.StartsWith(prefix, StringComparison.Ordinal));
        return line is not null && float.TryParse(line[prefix.Length..], System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float step) && float.IsFinite(step) && step >= 0 ? step : 0;
    }

    internal static Compression CompressionOf(Tiff tif)
        => tif.GetField(TiffTag.COMPRESSION) is { Length: > 0 } c
            ? (Compression)c[0].ToInt()
            : BitMiracle.LibTiff.Classic.Compression.NONE;

    /// <summary>Rows per strip as LibTiff reports it after opening (an oversized uncompressed
    /// strip has been chopped by then); the whole image when the tag is absent.</summary>
    internal static int RowsPerStrip(Tiff tif)
    {
        FieldValue[]? rps = tif.GetField(TiffTag.ROWSPERSTRIP);
        int height = tif.GetField(TiffTag.IMAGELENGTH)[0].ToInt();
        int rows = rps is { Length: > 0 } ? rps[0].ToInt() : height;
        return rows <= 0 ? height : Math.Min(rows, height);
    }

    /// <summary>
    /// Read one sample at sample index <paramref name="s"/>. Integer storage is returned as its
    /// code value and scaled by the caller; IEEE-float32 is returned verbatim.
    /// </summary>
    internal static float Sample(byte[] buf, int s, int bps)
    {
        if (bps == 32)
            return BitConverter.ToSingle(buf, s * sizeof(float));
        if (bps == 16)
        {
            int b = s * 2;
            return (ushort)(buf[b] | (buf[b + 1] << 8)); // libtiff returns native (LE) order
        }
        return buf[s];
    }

    internal static string TiffOpenWriteMode(int width, int height, int bytesPerSample, int channels = 3)
        => checked((long)width * height * channels * bytesPerSample) > 3_500_000_000L ? "w8" : "w";

    // TIFF/EXIF ImageDescription is 7-bit ASCII per spec; mirror Python's
    // description.encode("ascii", "replace") rather than dropping the tag.
    // Shared with JpegIO so both containers fold identically.
    internal static string ToAsciiSafe(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (char c in s) sb.Append(c < 128 ? c : '?');
        return sb.ToString();
    }
}
