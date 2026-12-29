using BitMiracle.LibTiff.Classic;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class DiV3PipelineTests
{
    private const ColorPipelineVersion Di = ColorPipelineVersion.DiV3;
    private const ColorPipelineVersion V2 = ColorPipelineVersion.ManagedV2;
    private const string Vision2383 = "or.vision2383.d65";

    [Fact]
    public void Workflow_defaults_to_native_and_rejects_invalid_values()
    {
        var p = new FrameParams();
        Assert.Equal(RenderWorkflowMode.Native, p.RenderWorkflow);
        p.RenderWorkflow = (RenderWorkflowMode)3;
        Assert.Throws<ArgumentOutOfRangeException>(p.Validate);
    }

    [Theory]
    [InlineData(OutputIntent.Basic, 0)]
    [InlineData(OutputIntent.Basic, 1000)]
    [InlineData(OutputIntent.None, 0)]
    public void Native_ignores_dormant_print_settings_and_has_its_own_recipe(OutputIntent intent, int peak)
    {
        using var cmm = new LittleCmsEngine();
        var source = Negative();
        var p = new FrameParams { OutputIntent = intent, HdrPeakNits = peak };
        var neutral = Pipeline.Render(source, p, Di, cmm);
        var cinema = p.Clone();
        cinema.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        Assert.NotEqual(neutral.Fingerprint, Pipeline.Render(source, cinema, Di, cmm).Fingerprint);
        p.PrintExposureEv = 1;
        p.PrinterLights = [5, -5, 3];
        foreach (string path in new[] { Vision2383, "missing-dormant.cube" })
        {
            p.PrintLut = path;
            Assert.Null(ColorPipeline.PrintLutFor(p, p.ResolvedOutputTarget, Di));
            var actual = Pipeline.Render(source, p, Di, cmm);
            Assert.Empty(actual.Recipe.PrintLutIdentity);
            Assert.Contains(intent == OutputIntent.None ? "ungraded base" : "native optical-to-digital", actual.Recipe.GamutPolicy);
            Assert.Equal(neutral.Fingerprint, actual.Fingerprint);
            Assert.Equal(neutral.Pixels.Data.Select(BitConverter.SingleToInt32Bits),
                actual.Pixels.Data.Select(BitConverter.SingleToInt32Bits));
            if (peak > 0)
            {
                Assert.Equal(path, p.SdrRendition(version: Di).PrintLut);
                var pair = Pipeline.RenderHdrWithSdrBase(source, p, Di, cmm, ColorSpaces.Srgb);
                Assert.Equal(neutral.Fingerprint, pair.Master.Fingerprint);
                Assert.Empty(pair.SdrBase.Recipe.PrintLutIdentity);
            }
        }
    }

    [Theory]
    [InlineData(ColorPipelineVersion.LegacyV1)]
    [InlineData(V2)]
    public void Frozen_versions_ignore_workflow_even_with_a_print_stock(ColorPipelineVersion version)
    {
        using var cmm = new LittleCmsEngine();
        var p = new FrameParams { PrintLut = Vision2383, PrintExposureEv = 1, PrinterLights = [5, -5, 3] };
        var native = Pipeline.Render(Negative(), p, version, cmm);
        p.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        var cinema = Pipeline.Render(Negative(), p, version, cmm);
        Assert.Equal(native.Pixels.Data.Select(BitConverter.SingleToInt32Bits),
            cinema.Pixels.Data.Select(BitConverter.SingleToInt32Bits));
        Assert.Equal(native.Fingerprint, cinema.Fingerprint);
        Assert.Equal(native.Recipe, cinema.Recipe);
    }

    private static float Density(double code) => (float)Math.Pow(10, (code - 1023) * 0.002);
    private static float Y(float[] rgb, int i) => 0.2126f * rgb[i] + 0.7152f * rgb[i + 1] + 0.0722f * rgb[i + 2];

    internal static WorkingFrame Negative()
    {
        var encoding = new UncharacterizedPixelEncoding(CaptureKind.Synthetic, "di",
            CompatibilityPolicy.LegacyTreatNumbersAsWorking, TransferState.Unknown, NumericRange.Extended);
        return new WorkingFrame(new ImageBuffer(4, 2, new[]
        {
            1f, 1f, 1f, 0.5f, 0.3f, 0.2f, 0.02f, 0.03f, 0.08f, 0.01f, 0.01f, 0.01f,
            0.006f, 0.005f, 0.004f, 0.18f, 0.1f, 0.08f, 0.06f, 0.09f, 0.2f, 0.7f, 0.6f, 0.4f,
        }), WorkingSpaceId.LinearAcesCgV1, WorkingAdmission.ExplicitUncharacterizedPassthrough,
            new SourceDescriptor("di", "DI test", encoding, "synthetic negative"));
    }

    [Fact]
    public void Calibrated_endpoints_and_grey_use_the_full_standard_domain()
    {
        Assert.Equal(1.856, FrameParams.OutputRangeFor(Di), 12);
        Assert.Equal(1.874, FrameParams.OutputRangeFor(V2), 12);
        Assert.Equal(90.3089987, FrameParams.CineonCodesPerStop, 7);
        var cal = new FrameParams { DMinPerChannel = new[] { 0.15, 0.3, 0.55 } };
        double[] grey = { 0.8, 1.05, 1.35 };
        cal.DMaxPerChannel = DensityEndpoints.HighlightFromNeutralAtCode(grey, cal.DMinPerChannel, 470, version: Di);
        var ep = DensityEndpoints.For(cal, Di);
        for (int c = 0; c < 3; c++)
        {
            Assert.Equal(95, ep.CodeOf(c, cal.DMinPerChannel[c], Di), 9);
            Assert.Equal(470, ep.CodeOf(c, grey[c], Di), 9);
            Assert.Equal(1023, ep.CodeOf(c, cal.DMaxPerChannel[c], Di), 9);
        }
        double[] codes = { 95, 470, 685, 1014, 1022, 1023, 1024, 1032, 1100 };
        float[] samples = codes.Select(Density).ToArray();
        LogEncoding.ToCineonDi(samples);
        for (int i = 0; i < codes.Length; i++)
            Assert.Equal(codes[i] / 1023, samples[i], 6);
        Assert.Equal(1f, samples[5]);
        Assert.True(samples[6] > 1f);
        float[] floor = { 0, -1, 0.0001f };
        LogEncoding.ToCineonDi(floor);
        Assert.Equal(new float[] { 0, 0, -977f / 1023 }, floor);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Managed_TIFF_admission_is_identical_for_full_frames_and_regions(bool tagged)
    {
        using var cmm = new LittleCmsEngine();
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.tiff");
        try
        {
            TiffIO.ExportTiff16(Negative().Pixels, path, TiffIO.CompressionMode.Lzw, tagged ? ColorSpaces.Srgb : null);
            var assumption = TiffInputAssumptionPolicy.FromPersistedLinearFlag(null, Di);
            Assert.Equal(TiffInputAssumption.Unspecified, assumption);
            foreach (bool region in new[] { false, true })
            {
                WorkingFrame Load(ColorPipelineVersion version) => region
                    ? RasterInput.LoadWorkingRegion(path, (0, 0, 0.5, 1), 4, assumption, version, cmm)
                    : RasterInput.LoadWorkingFrame(path, assumption, version, cmm);
                var expected = Load(V2);
                var actual = Load(Di);
                Assert.Equal(expected.Pixels.Data, actual.Pixels.Data);
                Assert.Equal(expected.Admission, actual.Admission);
                Assert.Equal(expected.Source.DecodeRecipe, actual.Source.DecodeRecipe);
            }
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1000)]
    public void Analytic_rendering_decodes_the_same_graded_codes_as_the_DI_handoff(int peak)
    {
        using var cmm = new LittleCmsEngine();
        var source = Negative();
        var cal = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, PrintExposureEv = -0.3, PrinterLights = new[] { 2d, -3, 0 },
            HdrPeakNits = peak, OutputIntent = OutputIntent.None };
        OutputTarget target = cal.ResolvedOutputTarget;
        var physical = Pipeline.ProcessFrame(source.Pixels, cal, Di);
        float[] expected = Pipeline.Render(source, cal, Di, cmm).Pixels.Data;
        ColorPipeline.CineonToDisplay(expected, target.HighlightHeadroom);
        OutputRender.Convert(expected, ColorPipeline.Working, target.Space,
            target.IsExtended ? GamutMapping.PreserveExtended : GamutMapping.Desaturate);
        if (!target.IsExtended) OutputRender.Encode(expected, target.Space);
        cal.OutputIntent = OutputIntent.Basic;
        ColorPipeline.ToOutputTargetFor(physical.Data, cal, target, Di, cmm);
        Assert.Equal(expected, physical.Data);
    }

    [Fact]
    public void Printer_points_and_stops_are_additive_and_reversible()
    {
        var cal = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, PrintExposureEv = 1, PrinterLights = new[] { 2d, -3, 0 } };
        var original = new[] { 470d, 470, 470, 1023, 1023, 1023 }.Select(Density).ToArray();
        var data = (float[])original.Clone();
        LogEncoding.ToCineonDi(data, cal);
        for (int i = 0; i < data.Length; i++)
            Assert.Equal((i < 3 ? 470 : 1023) + 90.3089987 + 7.5 * cal.PrinterLights[i % 3], data[i] * 1023, 3);
        LogEncoding.FromCineonDi(data, cal);
        for (int i = 0; i < data.Length; i++) Assert.Equal(original[i], data[i], 1e-6f);
        cal.Monochrome = true;
        var mono = Monochrome.Collapse(cal);
        Assert.Equal(1, mono.PrintExposureEv);
        Assert.Equal(new double[3], mono.PrinterLights);
        Assert.Equal(2, cal.PrinterLights[0]);
        var invalid = cal.Clone();
        invalid.PrinterLights[0] = double.NaN;
        cal.Validate();
        Assert.Throws<ArgumentException>(invalid.Validate);
        invalid.PrinterLights = new double[2];
        Assert.Throws<ArgumentException>(invalid.Validate);
        invalid.PrinterLights = new double[3];
        invalid.PrintExposureEv = double.PositiveInfinity;
        Assert.Throws<ArgumentException>(invalid.Validate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Saturated_codes_enter_the_cube_directly_including_extended_domains(bool pq)
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.cube");
        try
        {
            File.WriteAllText(path, """
                LUT_3D_SIZE 2
                DOMAIN_MAX 1.2 1.2 1.2
                0 0 0
                1 0 0
                0 1 0
                1 1 0
                0 0 1
                1 0 1
                0 1 1
                1 1 1
                """);
            using var cmm = new LittleCmsEngine();
            var cal = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, PrintLut = path, PrintLutOutput = pq ? "Rec2020Pq" : "Srgb",
                HdrPeakNits = pq ? 1000 : 0 };
            var target = cal.ResolvedOutputTarget;
            var (lut, contract) = ColorPipeline.PrintLutFor(cal, target, Di)!.Value;
            Assert.Equal(LutInputSpace.PrintingDensity, contract.InputSpace);
            Assert.Equal(LutInputSpace.Rec709Legacy, cal.LutContractFor(lut).InputSpace);
            Assert.False(lut.HasDeclaredInput);
            Assert.True(lut.HasExtendedInputDomain);
            double[] codes = { 950, 200, 200, 1023, 200, 200, 1100, 200, 200 };
            float[] actual = codes.Select(Density).ToArray();
            ColorPipeline.ToOutputTargetFor(actual, cal, target, Di, cmm);
            float[] expected = codes.Select(x => (float)(x / 1023)).ToArray();
            lut.Apply(expected);
            if (pq)
            {
                Pq.DecodeToCarrier(expected, OutputTarget.ReferenceWhiteNits);
                OutputRender.Convert(expected, ColorSpaces.Rec2020, target.Space, GamutMapping.PreserveExtended);
            }
            Assert.True(actual[0] < actual[3] && actual[3] < actual[6]);
            for (int i = 0; i < actual.Length; i++)
                Assert.Equal(expected[i], actual[i], MathF.Max(1e-6f, MathF.Abs(expected[i]) * 1e-4f));
            Assert.Contains("undeclared", Pipeline.Render(Negative(), cal, Di, cmm).Recipe.GamutPolicy);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void One_stop_enters_the_stock_shoulder_before_display_encoding()
    {
        using var cmm = new LittleCmsEngine();
        var cal = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, PrintLut = Vision2383, PrintExposureEv = 1, OutputSpace = ColorSpaces.Rec709.Name };
        double[] codes = { 685, 685, 685, 800, 800, 800 };
        var actual = codes.Select(Density).ToArray();
        ColorPipeline.ToOutputSpaceFor(actual, cal, Di, cmm);
        var expected = codes.Select(c => (float)((c + FrameParams.CineonCodesPerStop) / 1023)).ToArray();
        PrintLuts.Validate(Vision2383).Apply(expected);
        for (int i = 0; i < actual.Length; i++) Assert.Equal(expected[i], actual[i], 1e-6f);
        Assert.True(Y(actual, 0) < Y(actual, 3) && Y(actual, 3) < 1);
    }

    [Fact]
    public void An_SDR_print_cube_preserves_HDR_highlight_order_including_the_magenta_regression()
    {
        using var cmm = new LittleCmsEngine();
        var samples = new List<float>();
        void Pair(int r, int g, int b)
        {
            foreach (int step in new[] { 0, 30 })
            {
                samples.Add(Density(r + step));
                samples.Add(Density(g + step));
                samples.Add(Density(b + step));
            }
        }
        Pair(995, 560, 995);
        for (int peak = 685; peak <= 1050; peak += 5)
        for (int a = 0; a <= 500; a += 50)
        for (int b = 0; b <= 500; b += 50)
        {
            Pair(peak, peak - a, peak - b);
            Pair(peak - a, peak, peak - b);
            Pair(peak - a, peak - b, peak);
        }
        using var cube = new SyntheticPrintCube();
        var cal = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, PrintLut = cube.Locator, HdrPeakNits = 1000 };
        var hdr = samples.ToArray();
        ColorPipeline.ToOutputTargetFor(hdr, cal, cal.ResolvedOutputTarget, Di, cmm);
        Assert.True(Y(hdr, 0) < Y(hdr, 3));
        int inversions = 0;
        for (int i = 0; i < hdr.Length; i += 6)
            if (!(Y(hdr, i + 3) >= Y(hdr, i))) inversions++;
        Assert.Equal(0, inversions);
    }

    [Fact]
    public void Print_is_bit_exact_below_the_knee_and_uses_the_analytic_gain_on_neutrals()
    {
        using var cube = new SyntheticPrintCube();
        using var cmm = new LittleCmsEngine();
        var cal = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, PrintLut = cube.Locator, HdrPeakNits = 1000 };
        var target = cal.ResolvedOutputTarget;
        double[] codes = { 200, 470, 550, 685, 800, 1023 };
        float[] hdr = codes.SelectMany(c => Enumerable.Repeat(Density(c), 3)).ToArray();
        float[] print = (float[])hdr.Clone();
        ColorPipeline.ToOutputSpaceVia(print, PrintLuts.Validate(cube.Locator), target.Space, Di, cmm);
        ColorPipeline.ToOutputTargetFor(hdr, cal, target, Di, cmm);
        Assert.Equal(print[..9], hdr[..9]);
        for (int i = 3; i < codes.Length; i++)
        {
            double black = Math.Pow(10, (95 - 685) / 300d);
            float lin = (float)((Math.Pow(10, (codes[i] - 685) / 300d) - black) / (1 - black));
            float gain = HighlightRolloff.Of(lin, target.HighlightHeadroom) / HighlightRolloff.Of(lin, 1);
            for (int c = 0; c < 3; c++) Assert.Equal(print[3 * i + c] * gain, hdr[3 * i + c], 3e-6f);
        }
    }

    [Theory]
    [InlineData(0, false, 0)]
    [InlineData(0, true, 1)]
    [InlineData(1000, false, 1)]
    [InlineData(1000, true, 0)]
    [InlineData(1000, true, 1)]
    [InlineData(0, false, 1, true)]
    public void Region_and_preparation_share_the_full_frame_signal(int peak, bool print, double points, bool handoff = false)
    {
        using var cmm = new LittleCmsEngine();
        using var cube = print ? new SyntheticPrintCube() : null;
        var source = Negative();
        var cal = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, HdrPeakNits = peak, PrintLut = cube?.Locator ?? "", PrintExposureEv = 0.3,
            PrinterLights = new[] { points, 0, -points }, OutputIntent = handoff ? OutputIntent.None : OutputIntent.Basic };
        var full = Pipeline.Render(source, cal, Di, cmm);
        var region = RegionRender.Render(source, cal, new RegionRender.Roi(0.25, 0, 0.5, 1), Di, cmm);
        Assert.Equal(full.Pixels.Data[3..9].Concat(full.Pixels.Data[15..21]).Select(BitConverter.SingleToInt32Bits),
            region.Image.Data.Select(BitConverter.SingleToInt32Bits));
        Assert.Equal(full.Recipe, region.Frame.Recipe);
        if (peak > 0 && print) Assert.Contains("D-038", full.Recipe.GamutPolicy);
        var prepared = Pipeline.PrepareFilm(source, cal, Di);
        Assert.Equal(Di, prepared.PipelineVersion);
        Assert.Equal(full.Fingerprint, Pipeline.RenderPreparedFilm(prepared, cal, Di, cmm).Fingerprint);
        Assert.Throws<ArgumentException>(() => Pipeline.RenderPreparedFilm(prepared, cal, V2, cmm));
        Assert.Throws<ArgumentException>(() => Pipeline.RenderPreparedFilm(Pipeline.PrepareFilm(source, cal), cal, Di, cmm));
    }

    [Fact]
    public void Negative_handoff_is_unclipped_Cineon_in_untagged_float32_TIFF()
    {
        using var cmm = new LittleCmsEngine();
        var cal = new FrameParams { OutputIntent = OutputIntent.None };
        var frame = Pipeline.Render(Negative(), cal, Di, cmm);
        Assert.Equal(RenderSignalKind.CineonPrintingDensityLog, frame.Recipe.SignalKind);
        Assert.True(frame.Recipe.OmitIccOnExport);
        Assert.Equal(95f / 1023, frame.Pixels.Data[0], 1e-6f);
        Assert.Equal(1f, frame.Pixels.Data[9], 0.0002f); // 0.01 is quantized by the 16-bit inversion lookup
        Assert.True(frame.Pixels.Data[12] > 1);
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.tif");
        try
        {
            TiffIO.ExportTiff(frame, path);
            using Tiff tiff = Tiff.Open(path, "r")!;
            Assert.Null(TiffIO.ReadIccBytes(tiff));
            Assert.Equal(32, tiff.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt());
            Assert.Equal((int)SampleFormat.IEEEFP, tiff.GetField(TiffTag.SAMPLEFORMAT)[0].ToInt());
            string description = tiff.GetField(TiffTag.IMAGEDESCRIPTION)[0].ToString();
            Assert.Contains("Cineon Printing Density Log", description);
            Assert.Contains("0.002 D/code", description);
            var row = new byte[tiff.ScanlineSize()];
            for (int y = 0; y < 2; y++)
            {
                Assert.True(tiff.ReadScanline(row, y));
                for (int i = 0; i < 12; i++)
                    Assert.Equal(frame.Pixels.Data[y * 12 + i], BitConverter.ToSingle(row, i * 4));
            }
        }
        finally { File.Delete(path); }
        cal.IsPositiveFilm = true;
        var positive = Pipeline.Render(Negative(), cal, Di, cmm);
        Assert.Equal(RenderSignalKind.PositiveSceneLinear, positive.Recipe.SignalKind);
        Assert.False(positive.Recipe.OmitIccOnExport);
        Assert.Equal(BuiltInColorProfiles.LinearAcesCg(ProfileRole.Output), positive.OutputProfile);
    }

    [Fact]
    public void Only_v3_fingerprints_include_signal_metadata_and_only_v3_grades_density()
    {
        using var cmm = new LittleCmsEngine();
        foreach (var version in new[] { ColorPipelineVersion.LegacyV1, V2, Di })
        {
            var cal = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, OutputIntent = OutputIntent.None };
            var frame = Pipeline.Render(Negative(), cal, version, cmm);
            cal.PrintExposureEv = 1;
            cal.PrinterLights = new[] { 2d, -3, 0 };
            var graded = Pipeline.Render(Negative(), cal, version, cmm);
            if (version != Di) Assert.Equal(frame.Pixels.Data, graded.Pixels.Data);
            else
                for (int c = 0; c < 3; c++)
                    Assert.Equal((float)(FrameParams.CineonCodesPerStop + 7.5 * cal.PrinterLights[c]),
                        (graded.Pixels.Data[c] - frame.Pixels.Data[c]) * 1023, 1e-4f);
            if (version == ColorPipelineVersion.LegacyV1) continue;
            foreach (var changed in new[] { frame.Recipe with { SignalKind = RenderSignalKind.DisplayReferred },
                         frame.Recipe with { OmitIccOnExport = !frame.Recipe.OmitIccOnExport },
                         frame.Recipe with { DeliveryIntent = ExportDeliveryIntent.CineonBase } })
                Assert.Equal(version == V2, frame.Fingerprint == RenderFingerprint.ComputeManaged(frame.Pixels, frame.Encoding, changed));
        }
    }

    [Fact]
    public void Signed_print_contrast_is_reversible_even_below_zero_and_above_white()
    {
        var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, PrintContrast = 1 };
        float[] original = new[] { 95d, 235, 470, 685, 1023, 1300 }.Select(Density).ToArray();
        float[] graded = [.. original];
        LogEncoding.ToCineonDi(graded, p);
        Assert.Equal(-280f / 1023, graded[0], 1e-6f);
        Assert.Equal(0, graded[1], 1e-6f);
        Assert.Equal(1576f / 1023, graded[4], 1e-6f);
        LogEncoding.FromCineonDi(graded, p);
        for (int i = 0; i < original.Length; i++) Assert.Equal(original[i], graded[i], 2e-6f);
        float[] invalid = [float.NaN, float.PositiveInfinity, float.NegativeInfinity, -1, 0];
        LogEncoding.ToCineonDi(invalid, p);
        Assert.Equal(new float[invalid.Length], invalid);
        p.PrintExposureEv = .75;
        p.PrinterLights = [3, -2, 1];
        float[] shifted = [.. original];
        LogEncoding.ToCineonDi(shifted, p);
        Assert.Equal((float)(470 + 2 * (.75 * FrameParams.CineonCodesPerStop + 7.5)), shifted[2] * 1023, .001f);
        LogEncoding.FromCineonDi(shifted, p);
        for (int i = 0; i < original.Length; i++) Assert.Equal(original[i], shifted[i], 3e-6f);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void Analytic_gain_is_monotone_across_cube_boundaries_even_when_the_print_is_not(int contrast)
    {
        using var cmm = new LittleCmsEngine();
        var codes = new List<double> { 993, 683, 333, 1023, 713, 363 };
        for (int c = -800; c <= 1700; c += 10)
            codes.AddRange([c, c - 310, c - 660, c + 30, c - 280, c - 630]);
        using var identity = new SyntheticPrintCube();
        using var reversing = new SyntheticPrintCube(ReversingCube);
        foreach (int peak in new[] { 600, 1000, 2000 })
        foreach (var cube in new[] { identity, reversing })
        {
            var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, PrintContrast = contrast,
                HdrPeakNits = peak, PrintLut = cube.Locator };
            var target = p.ResolvedOutputTarget;
            float[] actual = codes.Select(Density).ToArray();
            float[] graded = [.. actual];
            LogEncoding.ToCineonDi(graded, p);
            Assert.True(graded.Min() < 0 && graded.Max() > 1);
            float[] print = [.. graded];
            var (lut, contract) = ColorPipeline.PrintLutFor(p, target, Di)!.Value;
            lut.Apply(print);
            ColorPipeline.ConvertPrintLutNativeOutput(print, ColorPipeline.NativeSpaceOf(contract.Output), target.Space, cmm);
            ColorPipeline.ToOutputTargetFor(actual, p, target, Di, cmm);
            // Both shoulders see the same graded pre-LUT signal. The cube can change colour at its edge.
            static float Decode(float x)
            {
                float e = ColorPipeline.DecodeSceneLinearFromCineon(x);
                return e >= .05f ? e : .05f * MathF.Pow(e / .05f, 1.3f);
            }
            float previous = 0;
            for (int i = 0; i < actual.Length; i += 3)
            {
                float y = .2126f * Decode(graded[i]) + .7152f * Decode(graded[i + 1]) + .0722f * Decode(graded[i + 2]);
                float sdr = HighlightRolloff.Of(y, 1);
                float gain = sdr > 1e-6f ? MathF.Max(HighlightRolloff.Of(y, target.HighlightHeadroom) / sdr, 1) : 1;
                if (i % 6 == 3) Assert.True(gain >= previous);
                previous = gain;
                for (int j = 0; j < 3; j++)
                    Assert.Equal(print[i + j] * gain, actual[i + j], 1e-5f);
            }
        }
    }

    [Fact]
    public void An_SDR_cube_can_reverse_print_luma_despite_increasing_analytic_gain()
    {
        using var cube = new SyntheticPrintCube(ReversingCube);
        using var cmm = new LittleCmsEngine();
        var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, PrintLut = cube.Locator,
            PrintContrast = 1, HdrPeakNits = 1000 };
        double[] codes = [615, 615, 615, 680, 680, 680];
        var actual = codes.Select(Density).ToArray();
        var analytic = (float[])actual.Clone();
        ColorPipeline.ToOutputTargetFor(actual, p, p.ResolvedOutputTarget, Di, cmm);
        p.CinemaDiSettings.SwitchBranch(CinemaDiRenderBranch.DigitalCinema);
        ColorPipeline.ToOutputTargetFor(analytic, p, p.ResolvedOutputTarget, Di, cmm);
        Assert.True(Y(analytic, 3) > Y(analytic, 0));
        Assert.True(Y(actual, 3) < Y(actual, 0), $"{Y(actual, 0)} -> {Y(actual, 3)}");
    }

    // A grayscale lattice descending along the red axis isolates print luma reversals.
    private const string ReversingCube = """
        1 1 1
        0 0 0
        1 1 1
        0 0 0
        1 1 1
        0 0 0
        1 1 1
        0 0 0
        """;
}
