using OpenRevelare.Core;
using Xunit;
using OpenRevelare.ColorManagement;
using OpenRevelare.Presentation;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OpenRevelare.Tests;

// General CI may have no hardware GPU. Set OPENREVELARE_REQUIRE_GPU=1 for real-driver
// acceptance on Windows/macOS; initialization/compilation errors must then fail tests.
public sealed class GpuFactAttribute : FactAttribute
{
    public GpuFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("OPENREVELARE_REQUIRE_GPU") != "1")
            Skip = "Requires a hardware GPU; set OPENREVELARE_REQUIRE_GPU=1 to run.";
    }
}

[CollectionDefinition("GPU scheduler", DisableParallelization = true)]
public sealed class GpuSchedulerCollection;

[Collection("GPU scheduler")]
public sealed class GpuComputeTests
{
    [Fact]
    public void Darkroom_abi_appends_five_words_without_moving_v1()
    {
        Assert.Equal(37 * sizeof(float), Marshal.SizeOf<FilmParams>());
        Assert.Equal(42 * sizeof(float), Marshal.SizeOf<FilmParamsV2>());
        Assert.Equal(37 * sizeof(float), (int)Marshal.OffsetOf<FilmParamsV2>(nameof(FilmParamsV2.AppearanceMode)));
        Assert.Equal(41 * sizeof(float), (int)Marshal.OffsetOf<FilmParamsV2>(nameof(FilmParamsV2.PrePaperContrast)));
    }

    // Also run in an isolated test host with the previous native library.
    [GpuFact]
    public void Darkroom_scheduler_keeps_v1_proof_available_after_v2_request()
    {
        var library = NativeLibrary.Load("OpenRevelare.Compute.Native", typeof(GpuAcceleration).Assembly, null);
        bool hasV2;
        try { hasV2 = NativeLibrary.TryGetExport(library, "or_gpu_render_darkroom_color_v2", out _); }
        finally { NativeLibrary.Free(library); }
        var previous = GpuAcceleration.Mode;
        try
        {
            using var cmm = new LittleCmsEngine();
            var film = new PreparedFilmFrame(Fixture(257,131), null, ColorPipelineVersion.DiV3);
            var cal = new FrameParams { RenderWorkflow = RenderWorkflowMode.Darkroom,
                DarkroomSettings = DarkroomModeSettings.ForNewRoll() };
            GpuAcceleration.Mode = GpuAccelerationMode.On;
            foreach (bool balanced in new[] { true, false })
            {
                cal.DarkroomSettings.BlackPointMode = balanced ? DarkroomBlackPointMode.DisplayBalanced : DarkroomBlackPointMode.PaperProof;
                cal.DarkroomSettings.PrePaperContrast = balanced ? 1.33 : 1;
                float[] Cpu()
                {
                    var data = film.Density.ToArray();
                    DarkroomRenderer.RenderToOutput(data, cal, cal.ResolvedOutputTarget, cmm);
                    return data;
                }
                bool ran = GpuAcceleration.TryRenderPreparedDarkroomColor(film, cal, cal.ResolvedOutputTarget, Cpu, out var rgb);
                Assert.Equal(!balanced || hasV2, ran);
                Assert.Equal(!hasV2, GpuComputeSession.MissingDarkroomV2);
                Assert.True(GpuAcceleration.IsSessionActive);
                if (ran) Assert.True(GpuAcceleration.Equivalent(Cpu(), rgb, filmFinish: true));
                else Assert.Empty(GpuAcceleration.Measurements());
            }
            Assert.Equal(hasV2 ? 2 : 1, GpuAcceleration.Measurements().Length);
        }
        finally { GpuAcceleration.ReleaseResources(); GpuAcceleration.Mode = previous; }
    }

    [GpuFact]
    public void Darkroom_v2_matches_cpu_across_papers_contrast_and_targets()
    {
        using var session = new GpuComputeSession();
        using var cmm = new LittleCmsEngine();
        var pixels = Fixture(257,131);
        for (int i = 0; i < 4096; i++)
            pixels.Data.AsSpan(3*i,3).Fill((float)Math.Pow(10, -i / 1024d));
        pixels.Data[0] = float.NaN;
        pixels.Data[1] = float.PositiveInfinity;
        pixels.Data[2] = 1e-4f;
        var film = new PreparedFilmFrame(pixels, null, ColorPipelineVersion.DiV3);
        var failures = new List<string>();
        foreach (var stock in DarkroomPaperCatalog.ColorPapers)
        foreach (string space in new[] { "sRGB", "DisplayP3", "AdobeRGB" })
        foreach (var (mode, k) in new[] { (DarkroomBlackPointMode.PaperProof, 1d),
            (DarkroomBlackPointMode.PaperProof, 1.37), (DarkroomBlackPointMode.DisplayBalanced, 1d),
            (DarkroomBlackPointMode.DisplayBalanced, .65), (DarkroomBlackPointMode.DisplayBalanced, 2.5) })
        {
            var cal = new FrameParams { RenderWorkflow = RenderWorkflowMode.Darkroom, OutputSpace = space,
                DarkroomSettings = new() { PaperStock = stock.Id, BlackPointMode = mode,
                    PrePaperContrast = k, EnlargerLogExposure = [.12, -.05, .21] } };
            var target = cal.ResolvedOutputTarget;
            var expected = film.Density.ToArray();
            DarkroomRenderer.RenderToOutput(expected, cal, target, cmm);
            var actual = session.RenderDarkroomColor(film, cal, target, DarkroomPaperCatalog.Get(stock.Id));
            float max = 0, counts = 0;
            for (int i = 0; i < expected.Length; i++)
            {
                max = Math.Max(max, Math.Abs(expected[i] - actual[i]));
                counts = Math.Max(counts, Math.Abs(MathF.Round(expected[i]*255) - MathF.Round(actual[i]*255)));
            }
            if (!(max <= 1e-5f && counts <= 1))
                failures.Add($"{stock.Id} {space} {mode} K={k} max={max}, counts={counts}");
        }
        Assert.Equal(1UL, session.FilmUploads);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [GpuFact]
    public void Darkroom_contrast_preserves_srgb_table_boundaries_on_steep_paper_curves()
    {
        using var session = new GpuComputeSession();
        using var cmm = new LittleCmsEngine();
        var random = new Random(137);
        var image = new ImageBuffer(769,401);
        for (int i = 0; i < image.Data.Length; i++)
            image.Data[i] = (float)Math.Pow(10, 3 * random.NextDouble() - 2.6);
        var film = new PreparedFilmFrame(image, null, ColorPipelineVersion.DiV3);
        var cal = new FrameParams { RenderWorkflow = RenderWorkflowMode.Darkroom,
            DarkroomSettings = new() { BlackPointMode = DarkroomBlackPointMode.DisplayBalanced,
                PaperStock = "kodak-endura-premier", PrePaperContrast = 2.15, EnlargerLogExposure = [.123,-.351,.451] } };
        foreach (var space in new[] { ColorSpaces.Srgb, ColorSpaces.DisplayP3 })
        {
            var target = OutputTarget.Sdr(space);
            var expected = film.Density.ToArray();
            DarkroomRenderer.RenderToOutput(expected, cal, target, cmm);
            var actual = session.RenderDarkroomColor(film, cal, target, DarkroomPaperCatalog.Get(cal.DarkroomSettings.PaperStock));
            // Settling a preview may switch backends. These two sampled TRCs
            // must choose the same LUT indices even on the bright side.
            Assert.True(expected.AsSpan().SequenceEqual(actual), space.Name);
        }
    }

    [GpuFact]
    public async Task Release_during_dispatch_and_idle_preserves_calibration_and_mode()
    {
        var previous = GpuAcceleration.Mode;
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        try
        {
            GpuAcceleration.Mode = GpuAccelerationMode.Off;
            var small = Fixture(47, 23);
            float[] expected = Resample.ToLongEdge(small, 94, true).Data;
            GpuAcceleration.Mode = GpuAccelerationMode.On;
            var dispatch = Task.Run(() => GpuAcceleration.TryResize(small, 94, 46, () =>
            {
                entered.Set();
                Assert.True(resume.Wait(TimeSpan.FromSeconds(10)));
                return expected;
            }, out _));
            try
            {
                Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
                await Task.Run(GpuAcceleration.RequestReleaseResources).WaitAsync(TimeSpan.FromSeconds(3));
                Assert.True(GpuAcceleration.IsSessionActive);
            }
            finally { resume.Set(); }
            Assert.True(await dispatch.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.False(GpuAcceleration.IsSessionActive);
            var decision = Assert.Single(GpuAcceleration.Measurements());
            Assert.True(GpuAcceleration.TryResize(small, 94, 46, () => throw new Exception(), out _));
            Assert.True(GpuAcceleration.IsSessionActive);
            GpuAcceleration.RequestReleaseResources();
            Assert.False(GpuAcceleration.IsSessionActive);
            Assert.Equal(0, GpuAcceleration.EstimatedResidentBytes);
            Assert.Equal(decision, Assert.Single(GpuAcceleration.Measurements()));
            Assert.Equal(GpuAccelerationMode.On, GpuAcceleration.Mode);
        }
        finally { resume.Set(); GpuAcceleration.ReleaseResources(); GpuAcceleration.Mode = previous; }
    }

    [GpuFact]
    public void Memory_gate_blocks_compute_residency_size_and_calibration_before_session_creation()
    {
        var previous = GpuAcceleration.Mode;
        var oldGate = GpuAcceleration.MemoryGate;
        try
        {
            using var cmm = new LittleCmsEngine();
            var source = Fixture(513, 257);
            var film = new PreparedFilmFrame(source, new bool[source.PixelCount], ColorPipelineVersion.DiV3);
            var parameters = new FrameParams { RenderWorkflow = RenderWorkflowMode.Modern };
            RenderedFrame Render() => Pipeline.RenderPreparedFilm(film, parameters, ColorPipelineVersion.DiV3, cmm);
            GpuAcceleration.Mode = GpuAccelerationMode.Off;
            var reference = Render();
            GpuAcceleration.Mode = GpuAccelerationMode.On;
            foreach (var gate in new GpuMemoryGate[] { new(false, true, false, long.MaxValue),
                new(true, false, false, long.MaxValue), new(true, true, true, long.MaxValue), new(true, true, false, 1) })
            {
                GpuAcceleration.MemoryGate = () => gate;
                Assert.Equal(reference.Pixels.Data, Render().Pixels.Data);
                Assert.False(GpuAcceleration.IsSessionActive);
                Assert.Empty(GpuAcceleration.Measurements());
            }
            GpuAcceleration.MemoryGate = () => new(true, true, false, 32L << 20);
            Render();
            Assert.Equal(source.Data.LongLength * sizeof(float), GpuAcceleration.EstimatedResidentBytes);
            GpuAcceleration.RequestReleaseResources();
            Assert.Equal(0, GpuAcceleration.EstimatedResidentBytes);
        }
        finally
        {
            GpuAcceleration.MemoryGate = oldGate;
            GpuAcceleration.ReleaseResources();
            GpuAcceleration.Mode = previous;
        }
    }

    [Fact]
    public void Automatic_route_retires_after_sustained_slowdown_but_tolerates_one_outlier()
    {
        var initial = new GpuWorkloadMeasurement("delivery",10,4,true);
        var oneSlowRun = initial.Observe(15);
        Assert.True(oneSlowRun.Profitable);
        Assert.True(oneSlowRun.Observe(5).Profitable);
        Assert.Equal(0,oneSlowRun.Observe(5).ConsecutiveSlowRuns);
        var retired = oneSlowRun.Observe(20);
        Assert.False(retired.Profitable);
        Assert.Equal(20d,retired.LastGpuMs);
        Assert.Equal(4,retired.GpuMs); // Retain the calibration for diagnosis.
    }

    [GpuFact]
    public void Resident_film_modern_matches_cpu_when_white_balance_exposure_and_target_change() =>
        CompareFilm(RenderWorkflowMode.Modern);

    [GpuFact]
    public void Resident_film_color_paper_matches_cpu_when_enlarger_and_filtration_change() =>
        CompareFilm(RenderWorkflowMode.Darkroom);

    private static void CompareFilm(RenderWorkflowMode workflow)
    {
        using var session = new GpuComputeSession();
        using var cmm = new LittleCmsEngine();
        var source = Fixture(769, 401);
        source.Data[0] = float.NaN;
        source.Data[1] = float.NegativeInfinity;
        source.Data[2] = float.PositiveInfinity;
        source.Data[3] = float.Epsilon;
        source.Data[4] = 1;
        source.Data[5] = 0;
        var film = new PreparedFilmFrame(source, null, ColorPipelineVersion.DiV3);
        var errors = new List<string>();
        foreach (string space in new[] { "sRGB", "DisplayP3", "AdobeRGB", "HDR" })
        {
            if (space == "HDR" && workflow == RenderWorkflowMode.Darkroom) continue;
            foreach (double adjust in new[] { -.42, .35 })
            {
                var plan = EffectiveFrameParameters.ResolvePlan(new FrameParams
                {
                    RenderWorkflow = workflow, OutputSpace = space == "HDR" ? "sRGB" : space,
                    HdrPeakNits = space == "HDR" ? 1000 : 0, ExposureEv = adjust,
                    WbGains = [1 + adjust, 1, 1 - adjust],
                    DarkroomSettings = new() { EnlargerLogExposure = [adjust, adjust * .5, -adjust] },
                }, ColorPipelineVersion.DiV3);
                var cal = plan.Parameters;
                var target = cal.ResolvedOutputTarget;
                var expected = (float[])source.Data.Clone();
                ColorPipeline.ApplyManagedOutput(expected, plan, target, cmm);
                var actual = workflow == RenderWorkflowMode.Modern
                    ? session.RenderModern(film, cal, target)
                    : session.RenderDarkroomColor(film, cal, target, DarkroomPaperCatalog.Get(cal.DarkroomSettings.PaperStock));
                Assert.Equal(1UL, session.FilmUploads);
                int worst = 0;
                float max = 0;
                for (int i = 0; i < expected.Length; i++)
                {
                    float error = Math.Abs(expected[i] - actual[i]);
                    if (!float.IsFinite(error)) Assert.Fail($"Nonfinite result at {i}");
                    if (error > max) { max = error; worst = i; }
                }
                if (max > 1e-5f)
                    errors.Add($"{space} {adjust} worst={max} at {worst}, expected={expected[worst]}, got={actual[worst]}");
            }
        }
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    [GpuFact]
    public void Resident_film_scheduler_preserves_stage_two_and_fill_and_skips_unsupported_paper()
    {
        var previous = GpuAcceleration.Mode;
        try
        {
            using var cmm = new LittleCmsEngine();
            var source = Fixture(513, 257);
            var original = (float[])source.Data.Clone();
            var mask = new bool[source.PixelCount];
            mask[0] = mask[^1] = true;
            var film = new PreparedFilmFrame(source, mask, ColorPipelineVersion.DiV3);
            foreach (var workflow in new[] { RenderWorkflowMode.Modern, RenderWorkflowMode.Darkroom })
            {
                var cal = new FrameParams { RenderWorkflow = workflow, ExposureEv = .25, Contrast = .12 };
                cal.ActiveFinish.Saturation = .08;
                RenderedFrame Render() => Pipeline.RenderPreparedFilm(film, cal, ColorPipelineVersion.DiV3, cmm);
                GpuAcceleration.Mode = GpuAccelerationMode.Off;
                var expected = Render();
                Assert.Empty(GpuAcceleration.Measurements());
                GpuAcceleration.Mode = GpuAccelerationMode.On;
                var actual = Render();
                Assert.Single(GpuAcceleration.Measurements());
                Assert.True(GpuAcceleration.Equivalent(expected.Pixels.Data, actual.Pixels.Data, filmFinish: true));
                Assert.Equal([1f, 1f, 1f], actual.Pixels.Data[..3]);
                Assert.Equal([1f, 1f, 1f], actual.Pixels.Data[^3..]);
                Assert.Equal(original, source.Data);
            }
            GpuAcceleration.Mode = GpuAccelerationMode.On;
            var settings = new FrameParams { RenderWorkflow = RenderWorkflowMode.Darkroom };
            settings.DarkroomSettings.PaperPreflash = .03;
            Pipeline.RenderPreparedFilm(film, settings, ColorPipelineVersion.DiV3, cmm);
            Assert.Empty(GpuAcceleration.Measurements());
        }
        finally { GpuAcceleration.ReleaseResources(); GpuAcceleration.Mode = previous; }
    }

    [GpuFact]
    public void Resident_film_paper_cache_switches_stock_without_uploading_density()
    {
        using var session = new GpuComputeSession();
        using var cmm = new LittleCmsEngine();
        var film = new PreparedFilmFrame(Fixture(257, 131), null, ColorPipelineVersion.DiV3);
        var cal = new FrameParams { RenderWorkflow = RenderWorkflowMode.Darkroom, OutputSpace = "DisplayP3" };
        var target = cal.ResolvedOutputTarget;
        foreach (var stock in DarkroomPaperCatalog.ColorPapers.Append(DarkroomPaperCatalog.ColorPapers[0]))
        {
            cal.DarkroomSettings.PaperStock = stock.Id;
            var expected = film.Density.ToArray();
            DarkroomRenderer.RenderToOutput(expected, cal, target, cmm);
            var actual = session.RenderDarkroomColor(film, cal, target, DarkroomPaperCatalog.Get(stock.Id));
            Assert.True(GpuAcceleration.Equivalent(expected, actual, filmFinish: true), stock.Id);
            Assert.Equal(1UL, session.FilmUploads);
        }
    }

    [GpuFact]
    public void Resident_film_LRU_release_and_resource_pressure_allow_reupload()
    {
        using var session = new GpuComputeSession();
        var cal = new FrameParams();
        PreparedFilmFrame Frame(int width) => new(Fixture(width, 19), null, ColorPipelineVersion.DiV3);
        var a = Frame(43);
        var b = Frame(53);
        var c = Frame(59);
        float[] Finish(PreparedFilmFrame film) => session.RenderModern(film, cal, cal.ResolvedOutputTarget);
        float[] first = Finish(a);
        Finish(b);
        Assert.Equal(first, Finish(a));
        Finish(c);
        Assert.Equal(first, Finish(a));
        Assert.Equal(3UL, session.FilmUploads);
        Finish(b);
        Assert.Equal(4UL, session.FilmUploads);
        session.ReleaseFilm(b.ResidentGpuId);
        Finish(b);
        Assert.Equal(5UL, session.FilmUploads);
        session.ReleaseFilm(0);
        Assert.Equal(first, Finish(a));
        Assert.Equal(6UL, session.FilmUploads);
        Assert.Throws<GpuResourceUnavailableException>(() => session.Resize(Fixture(1, 65536), 65536, 1));
        Assert.Equal(first, Finish(a));
        Assert.Equal(7UL, session.FilmUploads);

        // Probe the native limit without allocating a multi-gigabyte managed buffer.
        // The size must be rejected before the backend attempts to read the input.
        Assert.Equal(2, OversizedUpload(session, a.ResidentGpuId, IntPtr.Zero, int.MaxValue, IntPtr.Zero, 0));
        Assert.Equal(first, Finish(a));
        Assert.Equal(8UL, session.FilmUploads);
    }

    [System.Runtime.InteropServices.DllImport("OpenRevelare.Compute.Native", EntryPoint = "or_gpu_upload_film",
        CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern int OversizedUpload(GpuComputeSession session, long id, IntPtr input, int pixels,
        IntPtr error, int capacity);

    [GpuFact]
    public void Print_lut_gpu_preserves_complete_managed_render_and_canonical_scene()
    {
        var previous = GpuAcceleration.Mode;
        try
        {
            using var cmm = new LittleCmsEngine();
            var pixels = Fixture(113,57);
            for (int i=0; i<pixels.Data.Length; i++) pixels.Data[i] = Math.Abs(pixels.Data[i]) + 0.001f;
            var encoding = new UncharacterizedPixelEncoding(CaptureKind.Synthetic,"test:gpu",
                CompatibilityPolicy.LegacyTreatNumbersAsWorking,TransferState.Unknown,NumericRange.Extended);
            var source = new WorkingFrame(pixels,WorkingSpaceId.LinearAcesCgV1,WorkingAdmission.LegacyUncharacterizedPassthrough,
                new SourceDescriptor("test:gpu","GPU parity fixture",encoding,"generated float32"));
            foreach (var stock in PrintStockCatalog.Stocks)
                foreach (double peak in new[] { 0d,1000d })
                {
                    var parameters = new FrameParams { PrintLut=stock.Id, HdrPeakNits=peak,
                        ExposureEv=0.35,Contrast=0.12,Saturation=0.08,DisplayReferredStage2=true };
                    GpuAcceleration.Mode = GpuAccelerationMode.Off;
                    var expected = Pipeline.Render(source,parameters,ColorPipelineVersion.ManagedV2,cmm);
                    var expectedScene = CanonicalPreviewConverter.Convert(expected,cmm,1);
                    GpuAcceleration.Mode = GpuAccelerationMode.On;
                    var actual = Pipeline.Render(source,parameters,ColorPipelineVersion.ManagedV2,cmm);
                    var actualScene = CanonicalPreviewConverter.Convert(actual,cmm,1);
                    Assert.True(expected.Pixels.Data.AsSpan().SequenceEqual(actual.Pixels.Data),$"Render {stock.Id} / {peak}");
                    for (int i=0;i<expectedScene.LinearExtendedSrgbRgba.Length;i++)
                        Assert.True(expectedScene.LinearExtendedSrgbRgba[i].Equals(actualScene.LinearExtendedSrgbRgba[i]),
                            $"Scene {stock.Id} / {peak}, index={i}: CPU={expectedScene.LinearExtendedSrgbRgba[i]}, GPU={actualScene.LinearExtendedSrgbRgba[i]}");
                    Assert.Contains(GpuAcceleration.Measurements(),m => m.Workload.StartsWith("cube-lut:"));
                }
        }
        finally { GpuAcceleration.ReleaseResources(); GpuAcceleration.Mode=previous; }
    }

    [GpuFact]
    public void Resident_resize_sharpen_matches_separate_cpu_operations()
    {
        var previous = GpuAcceleration.Mode;
        try
        {
            GpuAcceleration.Mode = GpuAccelerationMode.Off;
            using var session = new GpuComputeSession();
            foreach (var (w, h, edge) in new[] { (257,129,113), (47,23,94), (17,17,9) })
            {
                var source = Fixture(w,h);
                source.Data[36] = float.NaN;
                var before = (float[])source.Data.Clone();
                var expected = Resample.ToLongEdge(source,edge,true);
                OutputSharpen.Apply(expected,OutputSharpen.Level.Standard);
                var actual = session.ResizeSharpen(source,expected.Width,expected.Height,Gaussian(0.7f),0.65f,2f/255f,0.12f);
                Assert.True(GpuAcceleration.Equivalent(expected.Data,actual));
                Assert.Equal(before,source.Data);
            }
        }
        finally { GpuAcceleration.Mode = previous; }
    }

    [Fact]
    public void Combined_delivery_preserves_source_and_handles_unchanged_or_tiny_sizes()
    {
        var previous = GpuAcceleration.Mode;
        try
        {
            GpuAcceleration.Mode = GpuAccelerationMode.Off;
            foreach (var (edge, level) in new[] { (94,OutputSharpen.Level.Standard), (47,OutputSharpen.Level.High),
                (1,OutputSharpen.Level.Standard), (23,OutputSharpen.Level.None) })
            {
                var source = Fixture(47,23);
                source.SourceQuantisationStep = 1.0 / 65535;
                var before = (float[])source.Data.Clone();
                var resized = Resample.ToLongEdge(source,edge,true);
                var expected = new ImageBuffer(resized.Width,resized.Height,(float[])resized.Data.Clone());
                OutputSharpen.Apply(expected,level);
                var actual = OutputSharpen.ResizeAndApply(source,edge,true,level);
                Assert.Equal(expected.Data,actual.Data);
                Assert.Equal(source.SourceQuantisationStep,actual.SourceQuantisationStep);
                Assert.Equal(before,source.Data);
            }
        }
        finally { GpuAcceleration.Mode = previous; }
    }

    [GpuFact]
    public void Gpu_cube_is_exact_for_real_stocks_domain_edges_and_dispatch_tail()
    {
        using var session = new GpuComputeSession();
        foreach (var stock in PrintStockCatalog.Stocks)
        {
            var lut = PrintLuts.Resolve(stock.Id)!;
            var source = Fixture(47, 23).Data;
            source[0] = 0; source[1] = 1f; source[2] = float.PositiveInfinity;
            source[3] = float.NegativeInfinity; source[4] = float.Epsilon; source[5] = 1f;
            float[] before = (float[])source.Clone();
            var expected = (float[])source.Clone();
            lut.ApplyCpu(expected);
            float[] actual = session.CubeLut(source, lut.Table, lut.Size, lut.GpuParameters());
            Assert.Equal(expected, actual);
            Assert.Equal(before, source);
        }
    }

    [GpuFact]
    public void Tiled_sharpen_matches_cpu_at_seams_boundaries_and_nonfinite_neighbourhoods()
    {
        using var session = new GpuComputeSession();
        foreach (int rows in new[] { 1, 2, 7, 23, 64 })
        {
            var source = Fixture(47, 23);
            Array.Fill(source.Data, 1f, 0, 47 * 3);
            source.Data[7 * 47 * 3 + 9] = float.NaN;
            source.Data[14 * 47 * 3 + 10] = float.PositiveInfinity;
            float[] before = (float[])source.Data.Clone();
            float[] actual = new float[source.Data.Length];
            session.SharpenTiles(source, Gaussian(0.9f), 1f, 2f / 255f, 0.12f, actual, rows);
            Assert.Equal(before, source.Data);
            OutputSharpen.Apply(source, OutputSharpen.Level.High);
            Assert.True(GpuAcceleration.Equivalent(source.Data, actual), $"Strip height {rows}");
        }
    }

    [GpuFact]
    public void Scheduler_uses_gpu_again_after_resource_fallback_without_caching_failed_calibration()
    {
        var previous = GpuAcceleration.Mode;
        try
        {
            GpuAcceleration.Mode = GpuAccelerationMode.Off;
            var small = Fixture(47, 23);
            float[] expected = Resample.ToLongEdge(small, 94, true).Data;
            GpuAcceleration.Mode = GpuAccelerationMode.On;
            var source = Fixture(1, 65536);
            Assert.False(GpuAcceleration.TryResize(source, 65536, 1,
                () => throw new Exception("Rejected workload must not calibrate"), out _));
            Assert.Empty(GpuAcceleration.Measurements());
            Assert.True(GpuAcceleration.TryResize(small, 94, 46, () => expected, out var actual));
            Assert.True(GpuAcceleration.Equivalent(expected, actual));
            Assert.Single(GpuAcceleration.Measurements());
        }
        finally
        {
            GpuAcceleration.ReleaseResources();
            GpuAcceleration.Mode = previous;
        }
    }

    [GpuFact]
    public void Oversized_intermediate_is_rejected_before_allocation_and_device_remains_usable()
    {
        using var session = new GpuComputeSession();
        // Small input/output, but the horizontal intermediate would require 48 GiB.
        // This also exceeds D3D's per-buffer limit, independent of installed VRAM.
        var source = Fixture(1, 65536);
        Assert.Throws<GpuResourceUnavailableException>(() => session.Resize(source, 65536, 1));
        var small = Fixture(47, 23);
        Assert.True(GpuAcceleration.Equivalent(Resample.ToLongEdge(small, 94, true).Data,
            session.Resize(small, 94, 46)));
    }

    private static long PrivateBytes()
    {
        // Collect discarded results before comparing the live session across calls.
        GC.GetTotalMemory(forceFullCollection: true);
        using var process = Process.GetCurrentProcess();
        return process.PrivateMemorySize64;
    }

    [GpuFact]
    public void DirectCompute_repeated_large_resizes_release_scratch()
    {
        if (!OperatingSystem.IsWindows()) return;
        var previous = GpuAcceleration.Mode;
        try
        {
            GpuAcceleration.Mode = GpuAccelerationMode.Off;
            var source = Fixture(6000, 4000);
            var expected = Resample.ToLongEdge(source, 1600, false);
            long baseline = PrivateBytes();
            GpuAcceleration.Mode = GpuAccelerationMode.On;
            long warm = 0;
            for (int i = 1; i <= 10; i++)
            {
                var actual = Resample.ToLongEdge(source, 1600, false);
                Assert.True(GpuAcceleration.Equivalent(expected.Data, actual.Data));
                Assert.Single(GpuAcceleration.Measurements());
                long current = PrivateBytes();
                // Allow for device setup and GC segment commitment, but even one
                // leaked set of DEFAULT resize buffers would add about 368 MiB.
                if (i == 2) warm = current;
                if (i > 2) Assert.True(current - warm < (256L << 20),
                    $"Resize {i} grew by {(current - warm) >> 20} MiB since resize 2");
                Assert.True(current - baseline < (512L << 20),
                    $"Resize {i} retained {(current - baseline) >> 20} MiB above baseline");
            }
            GC.KeepAlive(source);
            GC.KeepAlive(expected);
        }
        finally { GpuAcceleration.ReleaseResources(); GpuAcceleration.Mode = previous; }
    }

    [GpuFact]
    public void DirectCompute_rejected_resize_calibration_releases_scratch()
    {
        if (!OperatingSystem.IsWindows()) return;
        var previous = GpuAcceleration.Mode;
        try
        {
            GpuAcceleration.Mode = GpuAccelerationMode.Off;
            var source = Fixture(6000, 4000);
            var expected = Resample.ToLongEdge(source, 1600, false);
            GpuAcceleration.Mode = GpuAccelerationMode.Auto;
            long baseline = PrivateBytes();
            // A precomputed CPU reference forces rejection independent of GPU speed.
            bool TryResize() => GpuAcceleration.TryResize(source, expected.Width, expected.Height,
                () => expected.Data, out _);
            Assert.True(TryResize());
            Assert.False(Assert.Single(GpuAcceleration.Measurements()).Profitable);
            long retained = PrivateBytes() - baseline;
            Assert.True(retained < (512L << 20), $"Rejected resize retained {retained >> 20} MiB");
            Assert.False(TryResize());
        }
        finally { GpuAcceleration.ReleaseResources(); GpuAcceleration.Mode = previous; }
    }

    [GpuFact]
    public void Large_resize_preserves_resident_film_and_paper_tables()
    {
        using var session = new GpuComputeSession();
        var film = new PreparedFilmFrame(Fixture(257, 131), null, ColorPipelineVersion.DiV3);
        var modern = new FrameParams { RenderWorkflow = RenderWorkflowMode.Modern };
        var darkroom = new FrameParams { RenderWorkflow = RenderWorkflowMode.Darkroom };
        var paper = DarkroomPaperCatalog.Resolve(darkroom.DarkroomSettings.PaperStock, darkroom.Monochrome);
        float[] Modern() => session.RenderModern(film, modern, modern.ResolvedOutputTarget);
        float[] Darkroom() => session.RenderDarkroomColor(film, darkroom, darkroom.ResolvedOutputTarget, paper);
        var firstModern = Modern();
        var firstDarkroom = Darkroom();
        Assert.Equal(1UL, session.FilmUploads);

        session.Resize(Fixture(4096, 3072), 1024, 768); // The input alone exceeds 128 MiB.
        Assert.Equal(firstModern, Modern());
        Assert.Equal(firstDarkroom, Darkroom());
        Assert.Equal(1UL, session.FilmUploads);
    }

    [GpuFact]
    public void Gpu_resample_matches_cpu_for_area_enlargement_borders_and_single_pixel_axes()
    {
        using var session = new GpuComputeSession();
        foreach (var (w, h, edge) in new[] { (257, 129, 113), (47, 23, 83), (1, 7, 13), (17, 1, 9), (5, 5, 1) })
        {
            var source = Fixture(w, h);
            var (dw, dh) = Resample.LongEdgeSize(w, h, edge, true);
            float[] before = (float[])source.Data.Clone();
            float[] actual = session.Resize(source, dw, dh);
            // Small fixtures always exercise the CPU path under the default Auto policy.
            float[] reference = Resample.ToLongEdge(source, edge, true).Data;
            Assert.True(GpuAcceleration.Equivalent(reference, actual), $"Mismatch at {w}x{h} -> {dw}x{dh}");
            Assert.Equal(before, source.Data);
        }
    }

    [GpuFact]
    public void Gpu_sharpen_matches_cpu_including_threshold_white_fill_and_nonfinite_samples()
    {
        using var session = new GpuComputeSession();
        foreach (var (sigma, amount, level) in new[] {
            (0.5f, 0.35f, OutputSharpen.Level.Low), (0.7f, 0.65f, OutputSharpen.Level.Standard),
            (0.9f, 1f, OutputSharpen.Level.High) })
        {
            var source = Fixture(257, 129);
            // Exercise white fill, finite HDR/negative values and a nonfinite neighbourhood.
            Array.Fill(source.Data, 1f, 0, 257 * 3);
            source.Data[257 * 3 + 15] = float.NaN;
            float[] before = (float[])source.Data.Clone();
            float[] actual = session.Sharpen(source, Gaussian(sigma), amount, 2f / 255f, 0.12f);
            Assert.Equal(before, source.Data);
            OutputSharpen.Apply(source, level);
            Assert.True(GpuAcceleration.Equivalent(source.Data, actual));
        }
    }

    [GpuFact]
    public void Device_buffers_can_grow_and_shrink_between_operations()
    {
        using var session = new GpuComputeSession();
        foreach (int edge in new[] { 129, 513, 65, 257 })
        {
            var source = Fixture(edge, edge / 2);
            float[] resized = session.Resize(source, edge / 2, edge / 4);
            Assert.All(resized, sample => Assert.True(float.IsFinite(sample)));
            float[] sharpened = session.Sharpen(source, Gaussian(0.7f), 0.65f, 2f / 255f, 0.12f);
            var expected = Fixture(edge, edge / 2);
            OutputSharpen.Apply(expected, OutputSharpen.Level.Standard);
            Assert.True(GpuAcceleration.Equivalent(expected.Data, sharpened));
        }
    }

    [Fact]
    public void Parity_check_rejects_corruption_and_accepts_equivalent_nonfinite_values()
    {
        Assert.True(GpuAcceleration.Equivalent([0f, -0.1f, 4f, float.NaN, float.PositiveInfinity],
            [0f, -0.1f, 4f, float.NaN, float.PositiveInfinity]));
        Assert.False(GpuAcceleration.Equivalent([0f], [float.NaN]));
        Assert.False(GpuAcceleration.Equivalent([float.PositiveInfinity], [float.NegativeInfinity]));
        Assert.False(GpuAcceleration.Equivalent([0.5f], [0.51f]));
        Assert.False(GpuAcceleration.Equivalent([0f], [0f, 1f]));
    }

    private static ImageBuffer Fixture(int width, int height)
    {
        var image = new ImageBuffer(width, height);
        var random = new Random(42);
        for (int i = 0; i < image.Data.Length; i++) image.Data[i] = random.NextSingle() * 1.4f - 0.1f;
        return image;
    }

    private static float[] Gaussian(float sigma)
    {
        int radius = (int)MathF.Ceiling(sigma * 3f);
        var result = new float[radius * 2 + 1];
        float sum = 0;
        for (int i = -radius; i <= radius; i++)
        {
            result[i + radius] = MathF.Exp(-(i * i) / (2f * sigma * sigma));
            sum += result[i + radius];
        }
        for (int i = 0; i < result.Length; i++) result[i] /= sum;
        return result;
    }
}
