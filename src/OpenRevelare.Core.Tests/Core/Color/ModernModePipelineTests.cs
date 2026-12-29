using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class ModernModePipelineTests
{
    private const ColorPipelineVersion Di = ColorPipelineVersion.DiV3;
    private static float Density(float code) => MathF.Pow(10, (code - 1023) * .002f);

    [Theory]
    [InlineData(95, 0, 1e-6f)]
    [InlineData(470, .18319453f, 1e-5f)]
    [InlineData(685, 1, 1e-6f)]
    [InlineData(1023, 13.52169457f, 1e-4f)]
    public void Decode_stops_before_toe_and_shoulder(float code, float expected, float tolerance)
    {
        Assert.Equal(expected, ColorPipeline.DecodeSceneLinearFromCineon(code / 1023), tolerance);
        float[] samples = [Density(code), -1, 0, float.NaN, float.NegativeInfinity, float.PositiveInfinity];
        ColorPipeline.DecodeSceneLinearFromPrepared(samples);
        Assert.Equal(expected, samples[0], tolerance);
        Assert.All(samples[1..], x => Assert.Equal(0, x));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1000)]
    public void Light_is_scaled_before_both_shoulders_and_never_again_in_stage_two(int peak)
    {
        using var cmm = new LittleCmsEngine();
        var p = new FrameParams { ExposureEv = -1, HdrPeakNits = peak, WbGains = [1, 2, .5] };
        var target = p.ResolvedOutputTarget;
        foreach (float code in new[] { 135, 685, 800, 900 })
        {
            p.ExposureEv = code > 685 ? -2 : -1;
            float[] actual = [Density(code), Density(code), Density(code)];
            var expected = p.WbGains.Select(w =>
            {
                float e = ColorPipeline.DecodeSceneLinearFromDensity(Density(code)) * (float)(w * Math.Pow(2, p.ExposureEv));
                if (e < .05f) e = .05f * MathF.Pow(e / .05f, 1.3f);
                return HighlightRolloff.Of(e, target.HighlightHeadroom);
            }).ToArray();
            if (code == 685) Assert.Equal(.5f, expected[0], 1e-6f);
            OutputRender.Convert(expected, ColorPipeline.Working, target.Space,
                target.IsExtended ? GamutMapping.PreserveExtended : GamutMapping.Desaturate);
            if (!target.IsExtended) OutputRender.Encode(expected, target.Space);
            ColorPipeline.ToOutputTargetFor(actual, p, target, Di, cmm);
            Assert.Equal(expected, actual);
            if (target.IsExtended) Stage2.ApplyManagedToExtendedTarget(actual, p, target.HighlightHeadroom, Di);
            else Stage2.ApplyManagedAfterTargetEncoding(actual, p, target.Space, Di);
            Assert.Equal(expected, actual);
        }
        p.Monochrome = true;
        p.Vibrance = .8;
        var mono = Pipeline.Render(DiV3PipelineTests.Negative(), p, Di, cmm);
        p.WbGains = [1, 1, 1];
        p.Vibrance = 0;
        Assert.Equal(mono.Fingerprint, Pipeline.Render(DiV3PipelineTests.Negative(), p, Di, cmm).Fingerprint);
    }

    [Fact]
    public void Soft_contrast_is_strictly_increasing_and_smooth_at_the_endpoints()
    {
        for (int k = -10; k <= 10; k++)
        {
            float a = .095f * k;
            float Map(float x) => Stage2.SoftContrast(x, a);
            foreach (float x in new[] { 0f, .5f, 1f }) Assert.Equal(x, Map(x));
            for (int i = -2000; i < 5000; i++) Assert.True(Map(i / 1000f) < Map((i + 1) / 1000f));
            foreach (float x in new[] { 0f, 1f })
                Assert.Equal((Map(x) - Map(x - .001f)) * 1000, (Map(x + .001f) - Map(x)) * 1000, .004f);
        }
    }

    [Fact]
    public void Joint_zones_are_monotone_with_compact_support_and_no_order_coupling()
    {
        for (int s = -10; s <= 10; s++)
        for (int h = -10; h <= 10; h++)
        {
            float Map(float t) => Stage2.JointZones(t, s / 10f, h / 10f);
            Assert.Equal(0, Map(0));
            Assert.Equal(1, Map(1));
            float previous = 0;
            for (int i = 1; i <= 1000; i++)
            {
                float t = i / 1000f;
                float shadow = Stage2.JointZones(t, s / 10f, 0);
                float highlight = Stage2.JointZones(t, 0, h / 10f);
                if (t >= .7f) Assert.Equal(t, shadow);
                if (t <= .3f) Assert.Equal(t, highlight);
                Assert.Equal(shadow + highlight - t, Map(t), 3e-7f);
                Assert.True(Map(t) > previous);
                previous = Map(t);
            }
        }
    }

    [Fact]
    public void Vibrance_bypasses_zero_and_monochrome_and_never_desaturates_an_sRGB_corner()
    {
        float[] original = [1, 0, 0, 0, 1, 0, 0, 0, 1, .45f, .52f, .58f];
        float[] pixels = [.. original];
        var p = new FrameParams();
        Stage2.ApplyManagedAfterTargetEncoding(pixels, p, ColorSpaces.Srgb, Di);
        Assert.Equal(original, pixels);
        p.Vibrance = 1;
        p.Monochrome = true;
        Stage2.ApplyManagedAfterTargetEncoding(pixels, p, ColorSpaces.Srgb, Di);
        Assert.Equal(original, pixels);
        p.Monochrome = false;
        Stage2.ApplyManagedAfterTargetEncoding(pixels, p, ColorSpaces.Srgb, Di);
        Assert.NotEqual(original[9], pixels[9]);
        static float Chroma(float[] pixels, int i)
        {
            var lab = OkLabVibrance.ToLab(Srgb.SrgbToLinearExtended(pixels[i]),
                Srgb.SrgbToLinearExtended(pixels[i + 1]), Srgb.SrgbToLinearExtended(pixels[i + 2]));
            return MathF.Sqrt(lab.A * lab.A + lab.B * lab.B);
        }
        for (int i = 0; i < pixels.Length; i += 3)
            Assert.True(Chroma(pixels, i) + 1e-6f >= Chroma(original, i));
    }

    [Fact]
    public void Vibrance_preserves_neutrals_lightness_and_hue_and_limits_skin_and_high_chroma_boost()
    {
        foreach (var space in new[] { ColorSpaces.Srgb, ColorSpaces.AdobeRgb, ColorSpaces.DisplayP3, ColorSpaces.LinearExtendedSrgb })
        {
            bool hdr = space == ColorSpaces.LinearExtendedSrgb;
            var op = new OkLabVibrance(space, hdr, 1);
            float r = .4f, g = r, b = r;
            op.Apply(ref r, ref g, ref b);
            Assert.Equal((.4f, .4f, .4f), (r, g, b));
            float Ratio(float chroma, float hue, float lightness = .65f)
            {
                var rgb = OkLabVibrance.FromLab(lightness, chroma * MathF.Cos(hue), chroma * MathF.Sin(hue));
                float[] data = [rgb.R, rgb.G, rgb.B];
                OutputRender.Convert(data, ColorSpaces.Srgb, space, GamutMapping.PreserveExtended);
                if (hdr) data = data.Select(Srgb.LinearToSrgbExtended).ToArray();
                else OutputRender.Encode(data, space);
                op.Apply(ref data[0], ref data[1], ref data[2]);
                if (hdr) data = data.Select(Srgb.SrgbToLinearExtended).ToArray();
                else OutputRender.Decode(data, space);
                OutputRender.Convert(data, space, ColorSpaces.Srgb, GamutMapping.PreserveExtended);
                var lab = OkLabVibrance.ToLab(data[0], data[1], data[2]);
                Assert.Equal(lightness, lab.Lightness, .0002f);
                Assert.Equal(hue, MathF.Atan2(lab.B, lab.A), .002f);
                return MathF.Sqrt(lab.A * lab.A + lab.B * lab.B) / chroma;
            }
            float low = Ratio(.04f, -.9f), high = Ratio(.12f, -.9f);
            Assert.True(low > high && high >= 1);
            Assert.True(Ratio(.04f, .96f) < low);
            if (hdr) Assert.True(Ratio(.06f, -.9f, 1.25f) > 1);
        }
    }

    [Theory]
    [InlineData(0, RenderWorkflowMode.Modern)]
    [InlineData(1000, RenderWorkflowMode.Modern)]
    [InlineData(0, RenderWorkflowMode.CinemaDi)]
    [InlineData(1000, RenderWorkflowMode.CinemaDi)]
    public void Full_and_regional_finishes_match_exactly(int peak, RenderWorkflowMode workflow)
    {
        using var cmm = new LittleCmsEngine();
        var source = DiV3PipelineTests.Negative();
        var p = new FrameParams { RenderWorkflow = workflow, HdrPeakNits = peak, PrintContrast = .65, PrintLut = "or.vision2383.d65",
            ExposureEv = -.75, WbGains = [.8, 1, 1.3], Contrast = .4, Vibrance = .7, Shadows = .25, Highlights = -.5,
            BlackPoint = .03, Saturation = .1, CurvePointsM = [(.45, .5)] };
        var full = Pipeline.Render(source, p, Di, cmm);
        var patch = RegionRender.Render(source, p, new RegionRender.Roi(.25, 0, .5, 1), Di, cmm);
        Assert.Equal(full.Pixels.Data[3..9].Concat(full.Pixels.Data[15..21]).Select(BitConverter.SingleToInt32Bits),
            patch.Image.Data.Select(BitConverter.SingleToInt32Bits));
        Assert.Equal(full.Recipe, patch.Frame.Recipe);
    }

    [Fact]
    public void Curves_clamp_levels_underflow_on_sdr_and_preserve_extended_negatives_on_hdr()
    {
        var p = new FrameParams
        {
            BlackPoint = .1,
            CurvePreserveHue = false,
            CurveHasEndpoints = true,
            CurvePointsM = [(0, .15), (1, 1)],
        };
        float[] sdr = [.05f, .05f, .05f, .1f, .1f, .1f];
        Stage2.ApplyManagedAfterTargetEncoding(sdr, p, ColorSpaces.Srgb, Di);
        Assert.Equal(.15f, sdr[0], 1e-4f);
        Assert.Equal(.15f, sdr[3], 1e-4f);

        float[] hdr = [-.05f, .5f, .5f];
        Stage2.ApplyManagedToExtendedTarget(hdr, p, 4f, Di);
        Assert.True(hdr[0] < 0f);
    }
}
