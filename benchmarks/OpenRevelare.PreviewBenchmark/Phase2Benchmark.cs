using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Media.Imaging;
using Avalonia.Skia;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Interop;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Presentation;

internal static class Phase2Benchmark
{
    internal static void RunPreview()
    {
        SkiaPlatform.Initialize();
        using var cmm = new LittleCmsEngine();
        foreach (var (width, height) in new[] { (800, 600), (1600, 1200), (6000, 4000) })
        foreach (var space in new[] { ColorSpaces.Srgb, ColorSpaces.DisplayP3, ColorSpaces.AdobeRgb, ColorSpaces.LinearExtendedSrgb })
        {
            bool extended = space == ColorSpaces.LinearExtendedSrgb;
            var pixels = new ImageBuffer(width, height);
            var random = new Random(173);
            for (int i = 0; i < pixels.Data.Length; i++)
                pixels.Data[i] = extended ? random.NextSingle() * 3f - .2f : random.NextSingle();
            var profile = BuiltInColorProfiles.For(space, ProfileRole.Output);
            var frame = Describe(pixels, profile, extended);
            var scene = CanonicalPreviewConverter.Convert(frame, cmm, 1);
            int runs = width == 6000 ? 7 : 31;
            Console.WriteLine(JsonSerializer.Serialize(new { width, height, space.Name, runs,
                SceneMs = Median(() => GC.KeepAlive(CanonicalPreviewConverter.Convert(frame, cmm, 1)), runs),
                FallbackMs = Median(() => { using var bitmap = BitmapConvert.FromCanonicalScene(scene); }, runs) }));
        }

        static double Median(Action run, int count)
        {
            for (int i = 0; i < Math.Min(8, count / 2); i++) run();
            var samples = new double[count];
            for (int i = 0; i < count; i++)
            {
                long start = Stopwatch.GetTimestamp();
                run();
                samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            Array.Sort(samples);
            return samples[count / 2];
        }
    }

    internal static void Run(string output, string? input)
    {
        string root = Path.Combine(Path.GetTempPath(), "revelare-phase2-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("OPENREVELARE_CONFIG_DIR", Path.Combine(root, "config"));
        Environment.SetEnvironmentVariable("OPENREVELARE_DATA_DIR", Path.Combine(root, "data"));
        Settings.Current.DecodeBackend = RawDecode.RawBackend.LibRaw;
        Settings.Current.FbddMode = RawDecode.FbddMode.Off;
        GpuAcceleration.Mode = GpuAccelerationMode.Off;
        SkiaPlatform.Initialize();
        using var cmm = new LittleCmsEngine();
        string? sourceHash = input is null ? null : HashFile(input);
        WorkingFrame? source = input is null ? null : ImageIo.LoadWorkingPreview(input, 1600,
            ColorPipelineVersion.ManagedV2, cmm, TiffInputAssumption.Linear).Preview;
        var fallback = typeof(MainViewModel).GetMethod("BuildFallbackBitmap", BindingFlags.NonPublic | BindingFlags.Static)!;
        var encode = typeof(MainViewModel).GetMethod("EncodeCanonicalFallbackSrgb", BindingFlags.NonPublic | BindingFlags.Static)!;
        var results = new List<object>();
        foreach (var (width, height) in new[] { (792, 528), (1584, 1056) })
        {
            var pixels = source is null ? new ImageBuffer(width, height) : Resample.Box(source.Pixels, width);
            if (source is null)
            {
                var random = new Random(173);
                for (int i = 0; i < pixels.Data.Length; i++) pixels.Data[i] = random.NextSingle();
            }
            foreach (var space in new[] { ColorSpaces.Srgb, ColorSpaces.DisplayP3, ColorSpaces.AdobeRgb, ColorSpaces.AcesCg })
            {
                var profile = BuiltInColorProfiles.For(space, ProfileRole.Output);
                var rendered = source is null ? Describe(pixels, profile) : Pipeline.Render(source.WithPixels(pixels),
                    new FrameParams { ExposureEv = .35, Contrast = .12, Saturation = .08, OutputSpace = space.Name },
                    ColorPipelineVersion.ManagedV2, cmm);
                var scene = CanonicalPreviewConverter.Convert(rendered, cmm, 1);
                var legacyPixels = (ImageBuffer)encode.Invoke(null, [scene])!;
                using var legacyBitmap = BitmapConvert.ToBitmap(legacyPixels, ColorSpaces.Srgb);
                using var actualBitmap = (Bitmap)fallback.Invoke(null, [rendered, scene])!;
                if (!Read(legacyBitmap).AsSpan().SequenceEqual(Read(actualBitmap)))
                    throw new InvalidOperationException("Fallback BGRA8 pixels differ.");
                var reference = CanonicalPreviewConverter.Convert(rendered, new ReferenceEngine(cmm), 1);
                float maxError = 0;
                for (int i = 0; i < scene.LinearExtendedSrgbRgba.Length; i++)
                    maxError = Math.Max(maxError, Math.Abs((float)scene.LinearExtendedSrgbRgba[i] - (float)reference.LinearExtendedSrgbRgba[i]));
                if (maxError > .001f) throw new InvalidOperationException($"CMM Half error {maxError} exceeds tolerance.");
                results.Add(new { Width = pixels.Width, Height = pixels.Height, Space = space.Name,
                    MaxCmmHalfError = maxError, FallbackBytesEqual = true,
                    Canonical = Measure(() => GC.KeepAlive(CanonicalPreviewConverter.Convert(rendered, cmm, 1))),
                    BuildFallbackBitmap = Measure(() => { using var bitmap = (Bitmap)fallback.Invoke(null, [rendered, scene])!; }) });
            }
        }
        if (input is not null && sourceHash != HashFile(input)) throw new IOException("Input changed.");
        string destination = Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.WriteAllText(destination, JsonSerializer.Serialize(new { Schema = "openrevelare-phase2-v1",
            Platform = RuntimeInformation.OSDescription, Runtime = Environment.Version.ToString(), Environment.ProcessorCount,
            SourceSha256 = sourceHash, InputUnchanged = input is not null, Iterations = 60, Results = results,
            Scope = "Warmed Release CPU conversion and actual locked Skia bitmap fallback. All-thread managed allocations. Excludes decode/render/compositor. RAW opened read-only and hashed before/after." },
            new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(destination);
    }

    private static object Measure(Action action)
    {
        for (int i = 0; i < 12; i++) action();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var times = new double[60];
        long startBytes = GC.GetTotalAllocatedBytes(true);
        int gen2 = GC.CollectionCount(2);
        for (int i = 0; i < times.Length; i++)
        {
            long start = Stopwatch.GetTimestamp();
            action();
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        long bytes = GC.GetTotalAllocatedBytes(true) - startBytes;
        Array.Sort(times);
        return new { P50Ms = times[29], P95Ms = times[56], MeanManagedBytes = bytes / 60, Gen2Collections = GC.CollectionCount(2) - gen2 };
    }

    private static byte[] Read(Bitmap bitmap)
    {
        int stride = bitmap.PixelSize.Width * 4;
        var bytes = new byte[stride * bitmap.PixelSize.Height];
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try { bitmap.CopyPixels(new Avalonia.PixelRect(bitmap.PixelSize), handle.AddrOfPinnedObject(), bytes.Length, stride); }
        finally { handle.Free(); }
        return bytes;
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static RenderedFrame Describe(ImageBuffer pixels, ColorProfileRef profile, bool extended = false) => new(pixels,
        extended ? new CharacterizedPixelEncoding(profile, ColorReference.SceneReferred, TransferState.LinearInProfilePrimaries, NumericRange.Extended)
            : new CharacterizedPixelEncoding(profile, ColorReference.DisplayReferred, TransferState.ProfileEncoded, NumericRange.Normalized),
        new OutputRecipe(ColorPipelineVersion.ManagedV2, profile, RenderingIntent.RelativeColorimetric, false, "benchmark", "", false),
        new RenderFingerprint.Unavailable(FingerprintUnavailableReason.TransientPreview));

    private sealed class ReferenceEngine(IColorManagementEngine inner) : IColorManagementEngine
    {
        public CmmBuildIdentity Build => inner.Build;
        public ProfileValidationResult Validate(ColorProfileRef profile) => inner.Validate(profile);
        public IColorTransformLease Lease(ColorTransformRequest request) => inner.Lease(request);
        public CmmDiagnosticsSnapshot GetDiagnostics() => inner.GetDiagnostics();
        public void Dispose() { }
    }
}
