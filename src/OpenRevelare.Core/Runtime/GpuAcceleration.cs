using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OpenRevelare.Core;

internal readonly record struct GpuMemoryGate(bool AllowCompute, bool AllowResidentFilm,
    bool BlockCalibration, long MaxResidentFilmBytes);

public enum GpuAccelerationMode { Auto, Off, On }
public sealed record GpuWorkloadMeasurement(string Workload, double CpuMs, double GpuMs, bool Profitable)
{
    public double ColdCpuMs { get; init; }
    public double ColdGpuMs { get; init; }
    public double? LastGpuMs { get; init; }
    public int ConsecutiveSlowRuns { get; init; }

    internal GpuWorkloadMeasurement Observe(double elapsed)
    {
        int slow = elapsed >= CpuMs * 0.9 ? ConsecutiveSlowRuns + 1 : 0;
        return this with { LastGpuMs = elapsed, ConsecutiveSlowRuns = slow, Profitable = Profitable && slow < 2 };
    }
}

/// <summary>
/// OS-native compute for shared image operations. Auto measures complete upload/compute/readback
/// against the CPU once per workload bucket, checks parity, and keeps only profitable routes.
/// An occupied device never makes a foreground caller wait behind an export.
/// </summary>
public static class GpuAcceleration
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, GpuWorkloadMeasurement> Decisions = new();
    private static volatile GpuComputeSession? _session;
    internal static Func<GpuMemoryGate>? MemoryGate { get; set; }
    public static bool IsSessionActive => _session is not null;
    public static long EstimatedResidentBytes => _session?.EstimatedResidentBytes ?? 0;
    private static long _releaseGeneration, _releasedGeneration;
    private static int _releaseWorker;
    private static volatile bool _unavailable;
    private static string? _failure;
    private static long _gpuRuns;
    private static long _resourceFallbacks;
    private static string? _lastResourceFallback;
    private static volatile GpuAccelerationMode _mode = Environment.GetEnvironmentVariable("OPENREVELARE_GPU")?.ToLowerInvariant() switch
    {
        "off" => GpuAccelerationMode.Off,
        "on" => GpuAccelerationMode.On,
        _ => GpuAccelerationMode.Auto,
    };

    public static GpuAccelerationMode Mode
    {
        get => _mode;
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            lock (Gate)
            {
                _mode = value;
                Decisions.Clear();
                if (value == GpuAccelerationMode.Off) { _session?.Dispose(); _session = null; }
            }
        }
    }

    /// <summary>Reading diagnostics does not initialize the GPU or compile shaders.</summary>
    public static string Diagnostics => $"{Mode}; backend={Backend}; runs={Interlocked.Read(ref _gpuRuns)}; " +
        $"resourceFallbacks={Interlocked.Read(ref _resourceFallbacks)}; lastResourceFallback={_lastResourceFallback ?? "none"}; " +
        (_failure ?? (_session is null ? "not initialized" : "ready")) + $"; HEIC={HeicIO.EncoderDiagnostics}";
    private static string Backend => OperatingSystem.IsWindows() ? "DirectCompute" : OperatingSystem.IsMacOS() ? "Metal" : "CPU";

    public static void ReleaseResources()
    {
        lock (Gate) { _session?.Dispose(); _session = null; }
    }

    // Every dispatch consumes pending requests before creating a new session and on exit.
    // The worker covers requests racing Monitor.Exit or a diagnostics/mode lock holder.
    public static void RequestReleaseResources()
    {
        Interlocked.Increment(ref _releaseGeneration);
        if (Monitor.IsEntered(Gate)) return; // reentrant request during calibration
        if (Monitor.TryEnter(Gate))
        {
            try { ReleasePending(); }
            finally { Monitor.Exit(Gate); }
        }
        else if (Interlocked.Exchange(ref _releaseWorker, 1) == 0)
        {
            ThreadPool.UnsafeQueueUserWorkItem(static _ =>
            {
                lock (Gate)
                {
                    Interlocked.Exchange(ref _releaseWorker, 0);
                    ReleasePending();
                }
            }, null);
        }
    }

    private static void ReleasePending()
    {
        long generation = Interlocked.Read(ref _releaseGeneration);
        if (generation == _releasedGeneration) return;
        _releasedGeneration = generation;
        _session?.Dispose();
        _session = null;
    }

    public static GpuWorkloadMeasurement[] Measurements()
    {
        lock (Gate) return Decisions.Values.ToArray();
    }

    internal static bool TryRenderPreparedModern(PreparedFilmFrame film, FrameParams cal,
        OutputTarget target, Func<float[]> cpu, out float[] result) =>
        TryRun($"modern:{Bucket(film.Pixels.PixelCount)}:{target.Space.Name}:{target.IsExtended}",
            film.Pixels.PixelCount, () => _session!.RenderModern(film, cal, target), cpu,
            out result, minimumPixels: 128 * 1024, filmFinish: true);

    internal static bool TryRenderPreparedDarkroomColor(PreparedFilmFrame film, FrameParams cal,
        OutputTarget target, Func<float[]> cpu, out float[] result)
    {
        result = null!;
        var settings = cal.DarkroomSettings;
        var paper = DarkroomPaperCatalog.Resolve(settings.PaperStock, cal.Monochrome);
        // Flash/matte tables can contain additional sub-intervals between samples.
        if (cal.Monochrome || paper.IsMonochrome || target.IsExtended || settings.PaperPreflash != 0 ||
            settings.PaperSurfaceMatte != 0 || (FilmParamsV2.Required(settings) && GpuComputeSession.MissingDarkroomV2))
            return false;
        return TryRun($"darkroom:{Bucket(film.Pixels.PixelCount)}:{target.Space.Name}:{paper.Id}:" +
            $"{settings.BlackPointMode}:{settings.PrePaperContrast != 1}",
            film.Pixels.PixelCount, () => _session!.RenderDarkroomColor(film, cal, target, paper), cpu,
            out result, minimumPixels: 128 * 1024, filmFinish: true);
    }

    internal static bool TryResize(ImageBuffer source, int width, int height, Func<float[]> cpu, out float[] result)
    {
        result = null!;
        if ((long)width * height > 100_000_000 || !SupportedDimensions(source)
            || width > 1_048_560 || height > 1_048_560) return false;
        return TryRun($"resize:{Bucket(source.PixelCount)}:{Bucket((long)width * height)}", source.PixelCount,
            () => _session!.Resize(source, width, height), cpu, out result);
    }

    internal static bool TrySharpen(ImageBuffer source, float[] kernel, float amount, float threshold, float limit,
        Func<float[]> cpu, out float[] result)
    {
        result = null!;
        if (!SupportedDimensions(source)) return false;
        return TryRun($"sharpen:{Bucket(source.PixelCount)}:{kernel.Length}", source.PixelCount,
            () => _session!.Sharpen(source, kernel, amount, threshold, limit), cpu, out result);
    }

    private static bool SupportedDimensions(ImageBuffer source) => source.Width <= 1_048_560 && source.Height <= 1_048_560;

    internal static bool TryResizeSharpen(ImageBuffer source, int width, int height, float[] kernel, float amount,
        float threshold, float limit, Func<float[]> cpu, out float[] result)
    {
        result = null!;
        if (!SupportedDimensions(source) || width > 1_048_560 || height > 1_048_560
            || (long)width * height > 100_000_000) return false;
        return TryRun($"delivery:{Bucket(source.PixelCount)}:{Bucket((long)width*height)}:{kernel.Length}", source.PixelCount,
            () => _session!.ResizeSharpen(source, width, height, kernel, amount, threshold, limit), cpu, out result, minimumPixels: 1_000_000);
    }

    internal static bool TryCubeLut(float[] source, CubeLut lut, float[] parameters, Func<float[]> cpu, out float[] result)
    {
        result = null!;
        if (Mode == GpuAccelerationMode.Off || _unavailable
            || (Mode == GpuAccelerationMode.Auto && source.Length / 3 < 500_000)) return false;
        // CPU cube addressing rejects NaN coordinates. Keep that path's validation
        // rather than let an undefined float-to-int conversion address GPU memory.
        if (source.AsSpan().Contains(float.NaN)) return false;
        return TryRun($"cube-lut:{Bucket(source.Length / 3)}:{lut.ContentIdentity}", source.Length / 3,
            () => _session!.CubeLut(source, lut.Table, lut.Size, parameters), cpu, out result, minimumPixels: 500_000, exact: true);
    }

    private static int Bucket(long size) => System.Numerics.BitOperations.Log2((ulong)Math.Max(1, size));

    private static bool TryRun(string key, long pixels, Func<float[]> gpu, Func<float[]> cpu, out float[] result,
        long minimumPixels = 4_000_000, bool exact = false, bool filmFinish = false)
    {
        result = null!;
        var mode = Mode;
        if (ExportExecution.UsesBoundedBuffers || mode == GpuAccelerationMode.Off || _unavailable
            || (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
            || (mode == GpuAccelerationMode.Auto && pixels < minimumPixels)) return false;
        // Bound peak device allocations; very large scans retain the existing CPU route.
        if (pixels > 100_000_000 || !Monitor.TryEnter(Gate)) return false;
        try
        {
            ReleasePending();
            mode = Mode;
            if (_unavailable || mode == GpuAccelerationMode.Off) return false;
            var memory = MemoryGate?.Invoke() ?? new GpuMemoryGate(true, true, false, 32L << 20);
            if (!memory.AllowCompute || filmFinish && (!memory.AllowResidentFilm ||
                pixels * 12 > memory.MaxResidentFilmBytes)) return false;
            bool calibrated = Decisions.TryGetValue(key, out var decision);
            if (!calibrated && memory.BlockCalibration) return false;
            if (mode == GpuAccelerationMode.Auto && calibrated && !decision!.Profitable) return false;
            _session ??= new GpuComputeSession();
            ulong uploads = filmFinish && calibrated ? _session.FilmUploads : 0;
            long start = Stopwatch.GetTimestamp();
            float[] accelerated = gpu();
            double gpuMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (!calibrated)
            {
                start = Stopwatch.GetTimestamp();
                float[] reference = cpu();
                double cpuMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (exact ? !reference.AsSpan().SequenceEqual(accelerated) : !Equivalent(reference, accelerated, filmFinish))
                {
                    Disable("GPU output failed CPU parity check");
                    result = reference;
                    return true;
                }
                // First dispatch/JIT costs are not representative of later exports.
                // Warm both paths once, then time their complete steady-state work.
                double coldGpuMs = gpuMs, coldCpuMs = cpuMs;
                start = Stopwatch.GetTimestamp();
                reference = cpu();
                cpuMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                start = Stopwatch.GetTimestamp();
                accelerated = gpu();
                gpuMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (exact ? !reference.AsSpan().SequenceEqual(accelerated) : !Equivalent(reference, accelerated, filmFinish))
                {
                    Disable("GPU output failed warmed CPU parity check");
                    result = reference;
                    return true;
                }
                bool profitable = gpuMs < cpuMs * 0.9;
                Decisions[key] = new(key, cpuMs, gpuMs, profitable) { ColdCpuMs = coldCpuMs, ColdGpuMs = coldGpuMs };
                if (mode == GpuAccelerationMode.Auto && !profitable)
                {
                    result = reference;
                    return true;
                }
            }
            else if (mode == GpuAccelerationMode.Auto && (!filmFinish || uploads == _session.FilmUploads))
            {
                // A new preparation or eviction incurred an upload, not a resident drag.
                // Allocation/driver pressure can change after calibration. Stop
                // using a route after two consecutive unprofitable invocations.
                Decisions[key] = decision!.Observe(gpuMs);
            }
            result = accelerated;
            Interlocked.Increment(ref _gpuRuns);
            return true;
        }
        catch (Exception ex) when (ex is GpuResourceUnavailableException or OutOfMemoryException)
        {
            // Oversized workloads and transient allocation pressure must not poison
            // future small operations or cache an unprofitable calibration decision.
            _lastResourceFallback = ex.Message;
            Interlocked.Increment(ref _resourceFallbacks);
            // Native resource rejection has already released its buffers; keep
            // compiled pipelines for later work. Managed allocation failure may
            // happen before entering native code, so release retained resources.
            if (ex is OutOfMemoryException)
            {
                _session?.Dispose();
                _session = null;
            }
            return false;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
            or InvalidOperationException)
        {
            Disable(ex.Message);
            return false;
        }
        finally
        {
            try { ReleasePending(); }
            finally { Monitor.Exit(Gate); }
        }
    }

    private static void Disable(string reason)
    {
        _failure = reason;
        _unavailable = true;
        _session?.Dispose();
        _session = null;
    }

    internal static bool Equivalent(float[] reference, float[] actual, bool filmFinish = false)
    {
        if (reference.Length != actual.Length) return false;
        for (int i = 0; i < reference.Length; i++)
        {
            float a = reference[i], b = actual[i];
            if (a.Equals(b)) continue;
            if (!float.IsFinite(a) || !float.IsFinite(b) || MathF.Abs(a - b) > (filmFinish ? 1e-5f : 1e-6f + MathF.Abs(a) * 2e-6f))
                return false;
        }
        return true;
    }
}

// Matches FilmParams in packaging/compute/compute.h. No native bool or array marshaling.
[StructLayout(LayoutKind.Sequential)]
internal struct FilmParams
{
    internal float M00, M01, M02, M10, M11, M12, M20, M21, M22;
    internal float LumaR, LumaG, LumaB, Gamma, Extended, Convert, Headroom;
    internal float Red, Green, Blue, DensityScale, Black, Span, Toe, ToeGamma, Knee;
    internal float OffsetR, OffsetG, OffsetB, ScaleR, ScaleG, ScaleB;
    internal float OffsetLoR, OffsetLoG, OffsetLoB, ScaleLoR, ScaleLoG, ScaleLoB;

    internal FilmParams(ColorSpaceDef from, OutputTarget target)
    {
        var space = target.Space;
        if (from != space)
        {
            Convert = 1;
            var m = ColorSpaces.Convert(from, space);
            M00 = (float)m[0, 0]; M01 = (float)m[0, 1]; M02 = (float)m[0, 2];
            M10 = (float)m[1, 0]; M11 = (float)m[1, 1]; M12 = (float)m[1, 2];
            M20 = (float)m[2, 0]; M21 = (float)m[2, 1]; M22 = (float)m[2, 2];
            (LumaR, LumaG, LumaB) = Stage2Luma.For(space);
        }
        Gamma = space.Transfer switch
        {
            TransferFunction.SrgbPiecewise => -1,
            TransferFunction.Power => 1f / (float)space.Gamma,
            _ => 0,
        };
        Extended = target.IsExtended ? 1 : 0;
        Headroom = target.HighlightHeadroom;
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct FilmParamsV2
{
    internal FilmParams Base;
    internal float AppearanceMode, BlackFloor, Pivot, Delta, PrePaperContrast;

    internal static bool Required(DarkroomModeSettings settings) =>
        settings.BlackPointMode == DarkroomBlackPointMode.DisplayBalanced || settings.PrePaperContrast != 1;
}

internal sealed class GpuResourceUnavailableException(string message) : Exception(message);

/// <summary>Calls are serialized by the scheduler. SafeHandle owns the device and cached pipelines.</summary>
internal sealed class GpuComputeSession : SafeHandleZeroOrMinusOneIsInvalid
{
    internal GpuComputeSession() : base(ownsHandle: true)
    {
        var error = new StringBuilder(4096);
        SetHandle(Native.or_gpu_create(error, error.Capacity));
        if (IsInvalid) throw new InvalidOperationException(error.ToString());
    }

    protected override bool ReleaseHandle() { Native.or_gpu_destroy(handle); return true; }

    // Mirror the two native LRU film identities without retaining managed pixel buffers.
    private (long Id, long Bytes) _recent, _previous;
    private long _residentBytes;
    internal long EstimatedResidentBytes => Interlocked.Read(ref _residentBytes);

    internal ulong FilmUploads => Native.or_gpu_film_uploads(this);
    internal void ReleaseFilm(long id) => Native.or_gpu_release_film(this, id);

    // The native identity check is authoritative, including after a pressure eviction.
    private float[] UploadFilm(PreparedFilmFrame film, StringBuilder error)
    {
        CheckStatus(Native.or_gpu_upload_film(this, film.ResidentGpuId, film.Pixels.Data,
            film.Pixels.PixelCount, error, error.Capacity), error);
        if (_recent.Id != film.ResidentGpuId)
        {
            _previous = _recent;
            _recent = (film.ResidentGpuId, film.Pixels.Data.LongLength * sizeof(float));
            Interlocked.Exchange(ref _residentBytes, _recent.Bytes + _previous.Bytes);
        }
        return GC.AllocateUninitializedArray<float>(film.Pixels.Data.Length);
    }

    internal float[] RenderModern(PreparedFilmFrame film, FrameParams cal, OutputTarget target)
    {
        var p = ColorPipeline.ModernParameters(cal, target);
        var error = new StringBuilder(512);
        var result = UploadFilm(film, error);
        CheckStatus(Native.or_gpu_render_modern(this, film.ResidentGpuId, result, film.Pixels.PixelCount,
            in p, error, error.Capacity), error);
        return result;
    }

    internal static bool MissingDarkroomV2 => _missingDarkroomV2;
    private static volatile bool _missingDarkroomV2;
    private static volatile bool _missingPaperPrecision;

    internal float[] RenderDarkroomColor(PreparedFilmFrame film, FrameParams cal, OutputTarget target,
        DarkroomPaperStock paper)
    {
        var settings = cal.DarkroomSettings;
        var (r, g, b) = DarkroomRenderer.ColorTables(paper, settings);
        if (!r.IsUniform || !g.IsUniform || !b.IsUniform)
            throw new GpuResourceUnavailableException("Paper requires refined reflectance tables");
        var u = settings.EnlargerLogExposure;
        var p = new FilmParams(ColorSpaces.Srgb, target)
        {
            OffsetR = (float)(u[0] - r.Min), OffsetG = (float)(u[1] - g.Min), OffsetB = (float)(u[2] - b.Min),
            ScaleR = (float)r.Scale, ScaleG = (float)g.Scale, ScaleB = (float)b.Scale,
        };
        p.OffsetLoR = (float)((u[0] - r.Min) - p.OffsetR);
        p.OffsetLoG = (float)((u[1] - g.Min) - p.OffsetG);
        p.OffsetLoB = (float)((u[2] - b.Min) - p.OffsetB);
        p.ScaleLoR = (float)(r.Scale - p.ScaleR);
        p.ScaleLoG = (float)(g.Scale - p.ScaleG);
        p.ScaleLoB = (float)(b.Scale - p.ScaleB);
        var error = new StringBuilder(512);
        var result = UploadFilm(film, error);
        if (FilmParamsV2.Required(settings))
        {
            double floor = PaperAppearance.Create(paper, settings).Black;
            var v2 = new FilmParamsV2
            {
                Base = p, AppearanceMode = (float)settings.BlackPointMode,
                BlackFloor = (float)floor,
                Pivot = (float)PaperAppearance.Pivot, Delta = (float)PaperAppearance.Delta,
                PrePaperContrast = (float)settings.PrePaperContrast,
            };
            // The optional companion preserves double precision at ambiguous
            // TRC ties without changing any of the 37 shared parameter words.
            if (!_missingPaperPrecision)
            {
                try { Native.or_gpu_set_paper_precision(this, floor, settings.PrePaperContrast); }
                catch (EntryPointNotFoundException) { _missingPaperPrecision = true; }
            }
            try
            {
                CheckStatus(Native.or_gpu_render_darkroom_color_v2(this, film.ResidentGpuId, result, film.Pixels.PixelCount,
                    r.Samples, g.Samples, b.Samples, DarkroomPaperCurve.TableSize, in v2, error, error.Capacity), error);
            }
            catch (EntryPointNotFoundException)
            {
                // An older library still supports proof, Modern, LUT and delivery kernels.
                _missingDarkroomV2 = true;
                throw new GpuResourceUnavailableException("Native library lacks Darkroom v2");
            }
            return result;
        }
        CheckStatus(Native.or_gpu_render_darkroom_color(this, film.ResidentGpuId, result, film.Pixels.PixelCount,
            r.Samples, g.Samples, b.Samples, DarkroomPaperCurve.TableSize, in p, error, error.Capacity), error);
        return result;
    }

    internal float[] CubeLut(float[] source, float[] lut, int edge, float[] parameters)
    {
        var result = new float[source.Length];
        var error = new StringBuilder(4096);
        int status = Native.or_gpu_cube_lut(this, source, result, source.Length / 3, lut, edge, parameters, error, error.Capacity);
        if (status != 2) { CheckStatus(status, error); return result; }
        // Pointwise operation: chunks need no overlap and preserve output ordering.
        int pixels = Math.Min(262144, source.Length / 3);
        for (int offset = 0; offset < source.Length;)
        {
            int count = Math.Min(pixels, (source.Length - offset) / 3);
            var input = new float[count * 3];
            var output = new float[input.Length];
            Array.Copy(source, offset, input, 0, input.Length);
            status = Native.or_gpu_cube_lut(this, input, output, count, lut, edge, parameters, error, error.Capacity);
            if (status == 2 && count > 1) { pixels = Math.Max(1, count / 2); continue; }
            CheckStatus(status, error);
            output.CopyTo(result, offset);
            offset += output.Length;
        }
        return result;
    }

    internal float[] Resize(ImageBuffer source, int width, int height)
    {
        var (xm, xw) = PackTaps(Resample.AxisTaps(source.Width, width));
        var (ym, yw) = PackTaps(Resample.AxisTaps(source.Height, height));
        var result = new float[checked(width * height * 3)];
        var error = new StringBuilder(4096);
        int status = Native.or_gpu_resize(this, source.Data, source.Width, source.Height, result, width, height,
            xm, xw, xw.Length, ym, yw, yw.Length, error, error.Capacity);
        CheckStatus(status, error);
        return result;
    }

    internal float[] ResizeSharpen(ImageBuffer source, int width, int height, float[] kernel, float amount, float threshold, float limit)
    {
        var (xm, xw) = PackTaps(Resample.AxisTaps(source.Width, width));
        var (ym, yw) = PackTaps(Resample.AxisTaps(source.Height, height));
        var result = new float[checked(width * height * 3)];
        var error = new StringBuilder(4096);
        CheckStatus(Native.or_gpu_resize_sharpen(this, source.Data, source.Width, source.Height, result, width, height,
            xm, xw, xw.Length, ym, yw, yw.Length, kernel, kernel.Length, amount, threshold, limit, error, error.Capacity), error);
        return result;
    }

    internal float[] Sharpen(ImageBuffer source, float[] kernel, float amount, float threshold, float limit)
    {
        var result = new float[source.Data.Length];
        var error = new StringBuilder(4096);
        int status = Native.or_gpu_sharpen(this, source.Data, result, source.Width, source.Height,
            kernel, kernel.Length, amount, threshold, limit, error, error.Capacity);
        if (status == 2 && source.Height > 1)
        {
            SharpenTiles(source, kernel, amount, threshold, limit, result, Math.Min(256, source.Height / 2));
            return result;
        }
        CheckStatus(status, error);
        return result;
    }

    // Each strip includes the vertical blur's halo. Only its interior is published,
    // so clamping happens at the image boundary, never at a strip seam.
    internal void SharpenTiles(ImageBuffer source, float[] kernel, float amount, float threshold, float limit,
        float[] result, int rows)
    {
        if (rows < 1) throw new ArgumentOutOfRangeException(nameof(rows));
        if (result.Length != source.Data.Length) throw new ArgumentException("Destination size mismatch", nameof(result));
        int radius = kernel.Length / 2;
        int stride = checked(source.Width * 3);
        var error = new StringBuilder(4096);
        for (int y = 0; y < source.Height;)
        {
            int count = Math.Min(rows, source.Height - y);
            int top = Math.Max(0, y - radius);
            int bottom = (int)Math.Min(source.Height, (long)y + count + radius);
            var input = new float[checked((bottom - top) * stride)];
            Array.Copy(source.Data, top * stride, input, 0, input.Length);
            var output = new float[input.Length];
            int status = Native.or_gpu_sharpen(this, input, output, source.Width, bottom - top,
                kernel, kernel.Length, amount, threshold, limit, error, error.Capacity);
            if (status == 2 && count > 1)
            {
                rows = Math.Max(1, count / 2);
                continue;
            }
            CheckStatus(status, error);
            Array.Copy(output, (y - top) * stride, result, y * stride, count * stride);
            y += count;
        }
    }

    private static void CheckStatus(int status, StringBuilder error)
    {
        if (status == 2) throw new GpuResourceUnavailableException(error.ToString());
        if (status != 0) throw new InvalidOperationException(error.ToString());
    }

    private static (int[] Metadata, float[] Weights) PackTaps((int Start, float[] Weights)[] taps)
    {
        var metadata = new int[checked(taps.Length * 3)];
        var weights = new float[taps.Sum(t => t.Weights.Length)];
        int offset = 0;
        for (int i = 0; i < taps.Length; i++)
        {
            metadata[i * 3] = taps[i].Start;
            metadata[i * 3 + 1] = offset;
            metadata[i * 3 + 2] = taps[i].Weights.Length;
            taps[i].Weights.CopyTo(weights, offset);
            offset += taps[i].Weights.Length;
        }
        return (metadata, weights);
    }

    private static class Native
    {
        private const string Library = "OpenRevelare.Compute.Native";
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int or_gpu_upload_film(GpuComputeSession session, long id, float[] rgb,
            int pixels, [Out] StringBuilder error, int size);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void or_gpu_release_film(GpuComputeSession session, long id);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern ulong or_gpu_film_uploads(GpuComputeSession session);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int or_gpu_render_modern(GpuComputeSession session, long id, [Out] float[] output,
            int pixels, in FilmParams parameters, [Out] StringBuilder error, int size);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int or_gpu_render_darkroom_color(GpuComputeSession session, long id, [Out] float[] output,
            int pixels, float[] r, float[] g, float[] b, int length, in FilmParams parameters, [Out] StringBuilder error, int size);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void or_gpu_set_paper_precision(GpuComputeSession session, double black, double contrast);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int or_gpu_render_darkroom_color_v2(GpuComputeSession session, long id, [Out] float[] output,
            int pixels, float[] r, float[] g, float[] b, int length, in FilmParamsV2 parameters, [Out] StringBuilder error, int size);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int or_gpu_resize_sharpen(GpuComputeSession session, float[] input, int sw, int sh,
            [Out] float[] output, int dw, int dh, int[] xm, float[] xw, int xcount, int[] ym, float[] yw, int ycount,
            float[] kernel, int count, float amount, float threshold, float limit, [Out] StringBuilder error, int size);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int or_gpu_cube_lut(GpuComputeSession session, float[] input, [Out] float[] output,
            int pixels, float[] lut, int edge, float[] parameters, [Out] StringBuilder error, int size);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr or_gpu_create([Out] StringBuilder error, int size);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void or_gpu_destroy(IntPtr session);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int or_gpu_resize(GpuComputeSession session, float[] input, int sw, int sh,
            [Out] float[] output, int dw, int dh, int[] xm, float[] xw, int xcount,
            int[] ym, float[] yw, int ycount, [Out] StringBuilder error, int size);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int or_gpu_sharpen(GpuComputeSession session, float[] input, [Out] float[] output,
            int width, int height, float[] kernel, int count, float amount, float threshold, float limit,
            [Out] StringBuilder error, int size);
    }
}
