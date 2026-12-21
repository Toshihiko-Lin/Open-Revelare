using OpenRevelare.ColorManagement;
using OpenRevelare.Core.NativeRaw;
using static OpenRevelare.Core.RawDecode;

namespace OpenRevelare.Core;

/// <summary>
/// Optional supplier of an already-converted linear DNG, so the ~3.5 s Adobe round trip is
/// paid once per frame instead of once per decode.
///
/// A hook rather than a direct dependency because the cache is a GUI concern (it needs the
/// user's directory preference and a session lifetime) and Core must stay free of that.
/// Given the source path and a delegate that writes a linear DNG to a destination, it
/// returns the path to use — or null to fall back to a throwaway temp conversion.
/// </summary>
public interface ILinearDngCache
{
    string? GetOrConvert(string sourcePath, Action<string> convert);
}

/// <summary>Optional host-owned workspace for Adobe DNG Converter intermediates.</summary>
public interface IRawTempDirectoryProvider
{
    DirectoryInfo CreateWorkspace(string prefix);
}

public sealed record RawDecodeHostOptions(
    ILinearDngCache? LinearDngCache = null,
    IRawTempDirectoryProvider? TempDirectoryProvider = null)
{
    public static RawDecodeHostOptions Default { get; } = new();
}

internal static class RawDngBackend
{
    private static RawDecodeHostOptions _hostOptions = RawDecodeHostOptions.Default;

    internal static void ConfigureHost(RawDecodeHostOptions? options)
        => Volatile.Write(ref _hostOptions, options ?? RawDecodeHostOptions.Default);

    // ── Adobe DNG Converter path (Windows; higher-quality Adobe demosaic) ─────────
    private static readonly string[] DngConverterCandidates =
    {
        @"C:\Program Files\Adobe\Adobe DNG Converter\Adobe DNG Converter.exe",
        @"C:\Program Files (x86)\Adobe\Adobe DNG Converter\Adobe DNG Converter.exe",
    };

    /// <summary>Locate Adobe DNG Converter.exe (Windows), or null.</summary>
    internal static string? FindDngConverter()
    {
        foreach (string c in DngConverterCandidates)
            if (File.Exists(c)) return c;
        return null;
    }

    /// <summary>True when Adobe DNG Converter is installed and reachable.</summary>
    internal static bool IsDngConverterAvailable() => FindDngConverter() is not null;

    /// <summary>Two-pass Adobe conversion (RAW → mosaic DNG → linear DNG), landing the result at
    /// <paramref name="destPath"/>. The intermediate lives in a temp directory that is always
    /// removed; only the linear DNG survives, for the caller to keep or discard.</summary>
    private static void ConvertToLinearDng(string sourcePath, string destPath, IRawTempDirectoryProvider? tempDirectoryProvider)
        => WithConvertedLinearDng(sourcePath, tempDirectoryProvider, linearDng =>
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

    private static T WithConvertedLinearDng<T>(
        string sourcePath, IRawTempDirectoryProvider? tempDirectoryProvider, Func<string, T> read)
    {
        string converter = FindDngConverter()
            ?? throw new FileNotFoundException(CoreText.T("未找到 Adobe DNG Converter，请安装或改用 LibRaw 后端。"));

        long sourceBytes = new FileInfo(sourcePath).Length;
        string compression = LinearDngCompressionFlag(sourceBytes,
            sourceBytes > BufferedReadMaxBytes ? 0 : RawFormatProbe.EstimateDecodePixels(sourcePath));
        string stem = Path.GetFileNameWithoutExtension(sourcePath);
        string tmpDir = (tempDirectoryProvider?.CreateWorkspace("dng") ?? Directory.CreateTempSubdirectory("revelare_dng_")).FullName;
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
    /// <see cref="RawDecodeHostOptions.LinearDngCache"/> when one is available, else a temp conversion that is
    /// deleted afterwards. Port of raw_decode.py::_decode_dng_converter, with the READ left to
    /// the caller so the full-frame and downsampling decodes can share one conversion.</summary>
    private static T WithDngLinear<T>(string path, Func<string, T> read)
    {
        RawDecodeHostOptions options = Volatile.Read(ref _hostOptions);
        if (options.LinearDngCache?.GetOrConvert(path,
            dest => ConvertToLinearDng(path, dest, options.TempDirectoryProvider)) is { } cached)
            return read(cached);
        return WithConvertedLinearDng(path, options.TempDirectoryProvider, read);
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
    internal static T WithBackend<T>(string path, RawBackend backend, Func<string, T> read, out bool dngFellBack)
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
    internal static ImageBuffer DecodeRaw(string path, RawBackend backend, FbddMode fbdd, out bool dngFellBack)
        => WithBackend(path, backend, p => RawRegionDecoder.DecodeLibRaw(p, fbdd, halfSize: false), out dngFellBack);

    /// <summary>
    /// M1 typed RAW boundary. The v1 pipeline admits camera-native numbers for compatibility, but
    /// the source stays explicitly Uncharacterized instead of being mislabeled as sRGB or ACEScg.
    /// M2 may attach a user-selected/input characterization without changing this source record.
    /// </summary>
    internal static WorkingFrame DecodeRawWorking(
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
    internal static WorkingFrame AdmitRawWorking(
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

    /// <summary>Backend-honouring <see cref="RawRegionDecoder.DecodeRawDownsampled(string, FbddMode, IReadOnlyList{int}, Demosaic)"/>.
    /// A DNG-Converter failure falls back to LibRaw, as the full decode does.</summary>
    internal static (ImageBuffer[] Previews, int SourceWidth, int SourceHeight) DecodeRawDownsampled(
        string path, RawBackend backend, FbddMode fbdd, IReadOnlyList<int> maxEdges,
        Demosaic demosaic = Demosaic.Full)
        // The DNG path hands LibRaw an ALREADY-DEMOSAICED linear DNG, so the half-size request is
        // ignored there — Adobe did the demosaic, and the buffer comes back full size. The
        // Preview choice only bites on the LibRaw path.
        => WithBackend(path, backend, p => RawRegionDecoder.DecodeRawDownsampled(p, fbdd, maxEdges, demosaic), out _);

    /// <summary>
    /// The centre-ROI (40–60%) channel mean of a full-quality decode, accumulated straight off
    /// LibRaw's buffer — the Path A calibration frames' only contribution to the roll.
    ///
    /// Distinct from <see cref="RawRegionDecoder.RoiMeanProbe"/>, which decodes HALF-SIZE and is explicitly unfit
    /// for the decouple matrix. This is the full AHD decode <see cref="DecoupleCalibration.RoiMean"/>
    /// wants, summed in float32 in the same row-major order, so the mean is identical — it just
    /// never allocates the ~300–500 MB float frame that mean was being extracted from.
    /// </summary>
    internal static double[] RoiMeanFull(string path, RawBackend backend, FbddMode fbdd)
        => WithBackend(path, backend, p => RawRegionDecoder.RoiMeanFullLibRaw(p, fbdd), out _);
}
