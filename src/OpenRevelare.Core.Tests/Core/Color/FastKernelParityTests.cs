using System.Runtime.Intrinsics;
using System.Runtime.InteropServices;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class FastKernelParityTests
{
    private static readonly float[] Edges =
    [
        0f, -0f, float.Epsilon, -float.Epsilon, BitConverter.Int32BitsToSingle(0x007fffff),
        -1f, 1f, float.MinValue, float.MaxValue, float.NaN, float.NegativeInfinity, float.PositiveInfinity
    ];

    [Fact]
    public void Fast_math_handles_special_values_and_every_binary_exponent()
    {
        foreach (float x in Edges)
        {
            float root = FastColorMath.FastCbrt(x);
            if (float.IsNormal(x)) Assert.True(Math.Abs(root / MathF.Cbrt(x) - 1) < 2e-7);
            else if (float.IsNaN(x)) Assert.True(float.IsNaN(root));
            else Assert.Equal(BitConverter.SingleToInt32Bits(MathF.Cbrt(x)), BitConverter.SingleToInt32Bits(root));
            if (x <= 0 || !float.IsNormal(x)) Assert.Equal(MathF.Log10(x), FastColorMath.FastLog10(x));
        }

        double maxRoot = 0, maxLog = 0, maxLogUlps = 0;
        for (int exponent = 1; exponent <= 254; exponent++)
        for (int fraction = 0; fraction < 1024; fraction++)
        {
            float x = BitConverter.Int32BitsToSingle((exponent << 23) | (fraction << 13));
            float expected = MathF.Cbrt(x);
            float root = FastColorMath.FastCbrt(x);
            maxRoot = Math.Max(maxRoot, Math.Abs(root - expected) / (double)expected);
            Assert.Equal(-root, FastColorMath.FastCbrt(-x));
            float log = MathF.Log10(x);
            float error = Math.Abs(FastColorMath.FastLog10(x) - log);
            if (x is >= 1e-6f and <= 1e6f) maxLog = Math.Max(maxLog, error);
            maxLogUlps = Math.Max(maxLogUlps, error / (MathF.BitIncrement(log) - log));
        }
        Assert.True(maxRoot < 2e-7, $"Relative cube root error {maxRoot}");
        Assert.True(maxLog < 1e-6, $"Absolute log10 error {maxLog}");
        Assert.True(maxLogUlps <= 4, $"Log10 error in ulps {maxLogUlps}");
    }

    [Fact]
    public void Normal_simd_lanes_are_identical_to_scalar_math_across_exponents()
    {
        Span<float> samples = stackalloc float[8];
        var random = new Random(405);
        for (int exponent = 1; exponent <= 254; exponent++)
        {
            for (int lane = 0; lane < samples.Length; lane++)
                samples[lane] = BitConverter.Int32BitsToSingle((exponent << 23) | random.Next(1 << 23));
            var x = Vector256.Create<float>(samples);
            var roots = FastColorMath.CbrtNonNegative(x);
            var logs = FastColorMath.Log10PositiveNormal(x);
            for (int lane = 0; lane < samples.Length; lane++)
            {
                Assert.Equal(FastColorMath.FastCbrt(x[lane]), roots[lane]);
                Assert.Equal(FastColorMath.FastLog10(x[lane]), logs[lane]);
            }
        }
    }

    [Fact]
    public void Skin_projection_and_interpolated_transfers_follow_closed_forms()
    {
        float skinError = 0, transferError = 0;
        for (int i = 0; i < 10000; i++)
        {
            float theta = MathF.Tau * i / 10000;
            float a = MathF.Cos(theta), b = MathF.Sin(theta);
            float skin = OkLabVibrance.SkinWeight(a, b, MathF.Sqrt(a * a + b * b));
            skinError = Math.Max(skinError, Math.Abs(skin - ReferenceSkin(a, b)));
        }
        for (int i = 0; i <= 200000; i++)
        {
            float x = i / 200000f;
            transferError = Math.Max(transferError, Math.Abs(OkLabVibrance.Interpolate(Srgb.ForwardLut, x) - Srgb.LinearToSrgb(x)));
            transferError = Math.Max(transferError, Math.Abs(OkLabVibrance.Interpolate(Srgb.InverseLut, x) - Srgb.SrgbToLinear(x)));
        }
        Assert.True(skinError < 1e-5, $"Skin error {skinError}");
        Assert.True(transferError < 2e-5, $"Transfer error {transferError}");
    }

    private static float ReferenceSkin(float a, float b)
    {
        float d = MathF.IEEERemainder(MathF.Atan2(b, a) - .96f, MathF.Tau) / .45f;
        return 1 - .55f * MathF.Exp(-.5f * d * d);
    }

    [Fact]
    public void Density_matches_original_float_code_decode_across_ten_decades()
    {
        double max = 0;
        void Check(float d)
        {
            float expected = float.IsFinite(d) && d > 0
                ? ColorPipeline.DecodeSceneLinearFromCineon(1 + MathF.Log10(d) * (float)(1 / (.002 * 1023))) : 0;
            float actual = ColorPipeline.DecodeSceneLinearFromDensity(d);
            max = Math.Max(max, Math.Abs(actual - expected) / Math.Max(1d, expected));
        }
        foreach (float d in Edges) Check(d);
        for (int i = 0; i <= 200000; i++) Check((float)Math.Pow(10, -6 + i / 20000d));
        Assert.True(max < 1e-6, $"Absolute error below unity or relative error above unity {max}");
    }

    [Fact]
    public void Modern_fusion_is_bit_identical_to_three_sweeps()
    {
        using var cmm = new LittleCmsEngine();
        var cal = new FrameParams { RenderWorkflow = RenderWorkflowMode.Modern, ExposureEv = -.75, WbGains = [1.2, .8, 1.1] };
        var random = new Random(410);
        float[] data = [.. Edges, .. Enumerable.Range(0, 9000).Select(_ => MathF.Pow(10, random.NextSingle() * 5 - 4))];
        foreach (var target in new[] { OutputTarget.Sdr(ColorSpaces.Srgb), OutputTarget.Sdr(ColorSpaces.DisplayP3),
                     OutputTarget.Sdr(ColorSpaces.AdobeRgb), OutputTarget.Hdr(1000) })
        {
            float[] expected = [.. data], actual = [.. data];
            for (int i = 0; i < data.Length; i++)
            {
                float gain = MathF.Pow(2, (float)cal.ExposureEv) * (float)cal.WbGains[i % 3];
                float e = ColorPipeline.DecodeSceneLinearFromDensity(data[i]) * gain;
                if (e < .05f) e = .05f * MathF.Pow(e / .05f, 1.3f);
                expected[i] = HighlightRolloff.Of(e, target.HighlightHeadroom);
            }
            OutputRender.Convert(expected, ColorPipeline.Working, target.Space,
                target.IsExtended ? GamutMapping.PreserveExtended : GamutMapping.Desaturate);
            if (!target.IsExtended) OutputRender.Encode(expected, target.Space);
            ColorPipeline.ToOutputTargetFor(actual, cal, target, ColorPipelineVersion.DiV3, cmm);
            Assert.True(MemoryMarshal.AsBytes(expected.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(actual.AsSpan())),
                target.Space.Name);
        }
    }

    [Fact]
    public void Cineon_simd_scalar_and_partial_pixels_preserve_signed_grades()
    {
        var cal = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, PrintContrast = .65,
            PrintExposureEv = -.75, PrinterLights = [2, -3, 1] };
        float contrast = MathF.Pow(2, (float)cal.PrintContrast);
        var shift = cal.PrinterLights.Select(x => (float)(cal.PrintExposureEv * FrameParams.CineonCodesPerStop + x * 7.5)).ToArray();
        float[] source = [.. Edges, .. Enumerable.Range(0, 240002).Select(i => MathF.Pow(10, -6 + 12 * (i % 997) / 996f))];
        float[] encoded = [.. source], inverse = [.. source];
        LogEncoding.ToCineonDi(encoded, cal);
        LogEncoding.FromCineonDi(inverse, cal);
        float max = 0;
        for (int i = 0; i < source.Length; i++)
        {
            float v = source[i];
            float s = shift[i % 3];
            float code = 1023 + MathF.Log10(v) * 500 + s;
            float expected = v > 0 && float.IsFinite(v) ? (470 + contrast * (code - 470)) / 1023 : 0;
            max = Math.Max(max, Math.Abs(encoded[i] - expected));
            float original = 470 + (v * 1023 - 470) * (1 / contrast) - s;
            Assert.Equal(MathF.Pow(10, (original - 1023) * .002f), inverse[i]);
        }
        Assert.True(max < 1e-6, $"Encoded error {max}");
        // The very same samples can be in SIMD lanes or scalar tails in a tile.
        for (int i = 0; i < 300; i += 3)
        {
            float[] pixel = source[i..(i + 3)];
            LogEncoding.ToCineonDi(pixel, cal);
            Assert.Equal(encoded[i..(i + 3)], pixel);
        }
    }

    [Fact]
    public void Reflectance_tables_follow_density_interpolation_including_preflash_tails()
    {
        double max = 0;
        foreach (var info in DarkroomPaperCatalog.AllPapers)
        {
            var stock = DarkroomPaperCatalog.Get(info.Id);
            foreach (int c in stock.IsMonochrome ? Enumerable.Range(-1, 7) : Enumerable.Range(0, 3))
            foreach (double flash in new[] { 0, .025, .1 })
            {
                var settings = new DarkroomModeSettings { PaperGrade = flash == .025 ? c + .5 : c,
                    PaperPreflash = flash, PaperSurfaceMatte = flash > 0 ? .5 : 0 };
                var response = new PaperResponse(stock, settings, stock.IsMonochrome ? 1 : c);
                var table = response.BuildTable();
                void Check(double h) => max = Math.Max(max, Math.Abs(table.At(h) - response.Reflectance(h)));
                Check(double.NegativeInfinity);
                Check(double.PositiveInfinity);
                for (int i = -10000; i <= 25000; i++) Check(i * .0002);
            }
        }
        Assert.True(max < 1e-5, $"Reflectance error {max}");
    }

    [Theory]
    [InlineData("kodak-endura-premier", false, 2, 0, 0, "")]
    [InlineData("kodak-portra-endura", false, 2, .1, .65, "")]
    [InlineData("ilford-mgfb", true, 3, 0, 0, "")]
    [InlineData("ilford-mgfb", false, 2.5, .08, .5, "warm")]
    [InlineData("ilford-mgfb", true, -.5, .025, 1, "selenium")]
    public void Darkroom_matches_original_per_channel_print_and_encode(string stock, bool mono,
        double grade, double flash, double matte, string tone)
    {
        using var cmm = new LittleCmsEngine();
        var settings = new DarkroomModeSettings { PaperStock = stock, PaperGrade = grade, PaperPreflash = flash,
            PaperSurfaceMatte = matte, BwToning = tone, EnlargerLogExposure = [.075, -.2, .15] };
        var cal = new FrameParams { RenderWorkflow = RenderWorkflowMode.Darkroom, Monochrome = mono, DarkroomSettings = settings };
        var paper = DarkroomPaperCatalog.Get(stock);
        var response = Enumerable.Range(0, 3).Select(c => new PaperResponse(paper, settings, c)).ToArray();
        var random = new Random(201);
        float[] data = [.. Edges, .. Enumerable.Range(0, 12000).Select(_ => MathF.Pow(10, 5 * random.NextSingle() - 4))];
        float[] linear = [.. data];
        static double H(float v) => -Math.Log10(v > .0001 ? v : .0001);
        for (int i = 0; i < data.Length; i += 3)
        {
            if (!paper.IsMonochrome)
            {
                for (int c = 0; c < 3; c++)
                    linear[i + c] = (float)response[c].Reflectance(H(data[i + c]) + settings.EnlargerLogExposure[c]);
                continue;
            }
            double h = H(data[i + 1]);
            if (!mono) h = .2126 * H(data[i]) + .7152 * h + .0722 * H(data[i + 2]);
            double r = response[1].Reflectance(h + settings.EnlargerLogExposure.Average());
            double tint = r * (1 - r / response[1].Reflectance(double.NegativeInfinity));
            var (red, blue) = tone switch { "warm" => (.08, -.12), "selenium" => (.035, .075), _ => (0d, 0d) };
            linear[i] = (float)(r + tint * red);
            linear[i + 1] = (float)(r - tint * (.2126 * red + .0722 * blue) / .7152);
            linear[i + 2] = (float)(r + tint * blue);
        }
        foreach (var space in new[] { ColorSpaces.Srgb, ColorSpaces.DisplayP3, ColorSpaces.AdobeRgb })
        {
            float[] expected = [.. linear], actual = [.. data];
            DarkroomRenderer.Encode(expected, space);
            DarkroomRenderer.RenderToOutput(actual, cal, OutputTarget.Sdr(space), cmm);
            // The piecewise TRC rounds to a 16-bit linear address. A tiny
            // reflectance change can cross one bin even at the steep black toe.
            if (space.Transfer == TransferFunction.SrgbPiecewise)
                for (int i = 0; i < actual.Length; i++)
                    Assert.InRange(Math.Abs(Srgb.SrgbToLinear(expected[i]) - Srgb.SrgbToLinear(actual[i])), 0, 1.6e-5f);
            else
                Assert.True(expected.Zip(actual, (a, b) => Math.Abs(a - b)).Max() < 1e-5f);
        }
    }

    [Theory]
    [InlineData(-1f)]
    [InlineData(-.35f)]
    [InlineData(.35f)]
    [InlineData(1f)]
    public void Batched_vibrance_and_scalar_tile_edges_are_identical(float amount)
    {
        var random = new Random(81);
        float[] data = [.. Edges, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0,
            .. Enumerable.Range(0, 30003).Select(_ => random.NextSingle())];
        for (int i = 24; i < data.Length; i += 51) data[i + 2] = data[i + 1] = data[i];
        float[] expected = [.. data];
        var op = new OkLabVibrance(ColorSpaces.Srgb, false, amount);
        for (int i = 0; i < data.Length; i += 3)
            op.Apply(ref expected[i], ref expected[i + 1], ref expected[i + 2]);
        op.ApplyRange(data, 0, data.Length);
        for (int i = 0; i < data.Length; i++)
            Assert.Equal(BitConverter.SingleToInt32Bits(expected[i]), BitConverter.SingleToInt32Bits(data[i]));
    }

    [Theory]
    [InlineData(.35f)]
    [InlineData(-.35f)]
    [InlineData(1f)]
    public void Vibrance_matches_closed_form_for_sdr_gamut_corners_and_extended_rgb(float amount)
    {
        foreach (var space in new[] { ColorSpaces.Srgb, ColorSpaces.DisplayP3, ColorSpaces.AdobeRgb, ColorSpaces.LinearExtendedSrgb })
        {
            bool hdr = space == ColorSpaces.LinearExtendedSrgb;
            var op = new OkLabVibrance(space, hdr, amount);
            var to = hdr || space == ColorSpaces.Srgb ? null : ColorSpaces.Convert(space, ColorSpaces.Srgb);
            var from = to == null ? null : ColorSpaces.Convert(ColorSpaces.Srgb, space);
            var y = Stage2Luma.For(space);
            float max = 0, maxLinear = 0;
            void Check(float r, float g, float b)
            {
                var expected = ReferenceVibrance(r, g, b, amount, space, hdr, to, from, y);
                op.Apply(ref r, ref g, ref b);
                float Lin(float v) => space.Transfer == TransferFunction.Power ? MathF.Pow(v, (float)space.Gamma) : Srgb.SrgbToLinearExtended(v);
                maxLinear = Math.Max(maxLinear, Math.Abs(Lin(expected.R) - Lin(r)));
                maxLinear = Math.Max(maxLinear, Math.Abs(Lin(expected.G) - Lin(g)));
                maxLinear = Math.Max(maxLinear, Math.Abs(Lin(expected.B) - Lin(b)));
                max = Math.Max(max, Math.Abs(expected.R - r));
                max = Math.Max(max, Math.Abs(expected.G - g));
                max = Math.Max(max, Math.Abs(expected.B - b));
            }
            Check(0, 1, 0);
            Check(0, 0, 1);
            Check(1, 0, 0);
            Check(.5f, .5f, .5f);
            Check(.98f, .8f, .02f);
            var random = new Random(751);
            float Sample() => hdr ? random.NextSingle() * 2 - .25f : random.NextSingle();
            for (int i = 0; i < 5000; i++) Check(Sample(), Sample(), Sample());
            // At a gamut boundary a one-ulp pullback residual near zero
            // can encode to 0.00038 under Adobe RGB's pure power curve.
            double encodedLimit = space == ColorSpaces.AdobeRgb ? .0004 : hdr ? .0001 : .00005;
            Assert.True(max < encodedLimit, $"{space.Name} maximum encoded error {max}");
            Assert.True(maxLinear < (hdr ? 1.5e-5 : 1e-5), $"{space.Name} maximum linear error {maxLinear}");
        }
    }

    private static (float R, float G, float B) ReferenceVibrance(float red, float green, float blue, float amount,
        ColorSpaceDef space, bool hdr, double[,]? to, double[,]? from, Stage2Luma y)
    {
        float Decode(float v) => space.Transfer == TransferFunction.Power
            ? MathF.Pow(v, (float)space.Gamma) : Srgb.SrgbToLinearExtended(v);
        float Encode(float v) => space.Transfer == TransferFunction.Power
            ? MathF.Pow(Math.Clamp(v, 0, 1), 1f / (float)space.Gamma) : hdr ? Srgb.LinearToSrgbExtended(v) : Srgb.LinearToSrgb(v);
        static (float, float, float) Convert(double[,]? matrix, float r, float g, float b)
        {
            if (matrix == null) return (r, g, b);
            float Row(int i) => (float)(matrix[i, 0] * r + matrix[i, 1] * g + matrix[i, 2] * b);
            return (Row(0), Row(1), Row(2));
        }
        (float L, float A, float B) Lab(float r, float g, float b)
        {
            (r, g, b) = Convert(to, r, g, b);
            float l = MathF.Cbrt(.4122214708f * r + .5363325363f * g + .0514459929f * b);
            float m = MathF.Cbrt(.2119034982f * r + .6806995451f * g + .1073969566f * b);
            float s = MathF.Cbrt(.0883024619f * r + .2817188376f * g + .6299787005f * b);
            return (.2104542553f * l + .7936177850f * m - .0040720468f * s,
                1.9779984951f * l - 2.4285922050f * m + .4505937099f * s,
                .0259040371f * l + .7827717662f * m - .8086757660f * s);
        }

        var (lightness, a, opponentB) = Lab(Decode(red), Decode(green), Decode(blue));
        float chroma = MathF.Sqrt(a * a + opponentB * opponentB);
        if (chroma < 1e-6f || red == green && green == blue) return (red, green, blue);
        float ratio = chroma / .14f;
        float lowSat = 1 / (1 + ratio * ratio);
        float scale = amount > 0 ? 1 + amount * .85f * lowSat * ReferenceSkin(a, opponentB)
            : MathF.Max(0, 1 + amount * (.4f + .6f * lowSat));
        var (r, g, b) = OkLabVibrance.FromLab(lightness, a * scale, opponentB * scale);
        (r, g, b) = Convert(from, r, g, b);
        if (!hdr && (r is < 0 or > 1 || g is < 0 or > 1 || b is < 0 or > 1))
        {
            OutputRender.Desaturate(ref r, ref g, ref b, y.R, y.G, y.B);
            var mapped = Lab(r, g, b);
            if (amount > 0 && mapped.A * mapped.A + mapped.B * mapped.B < chroma * chroma)
                return (red, green, blue);
        }
        return (Encode(r), Encode(g), Encode(b));
    }
}
