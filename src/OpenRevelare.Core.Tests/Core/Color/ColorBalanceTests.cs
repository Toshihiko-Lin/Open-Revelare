using System.Text;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public class ColorBalanceTests
{
    [Fact]
    public void Neutral_is_a_bitwise_bypass_even_when_other_operations_run()
    {
        var p = new FrameParams { DisplayReferredStage2 = false, ColorBalanceShadows = [0, -0.0], ColorBalanceMidtones = [0, 0], ColorBalanceHighlights = [0, 0] };
        var plan = Stage2OpPlan.From(p);
        Assert.False(plan.DoColorBalance);
        Assert.False(plan.HasAnyOp);
        float[] original = [-0f, .42f, 1.4f, -.1f, .33f, .8f];
        float[] actual = [.. original];
        Stage2.ApplyChain(actual, p, ColorSpaces.Srgb);
        Assert.Equal(original.Select(BitConverter.SingleToInt32Bits), actual.Select(BitConverter.SingleToInt32Bits));
        p.Saturation = .25;
        var luma = Stage2Luma.For(ColorSpaces.Srgb);
        Stage2.ApplyChain(actual, p, ColorSpaces.Srgb);
        for (int i = 0; i < original.Length; i += 3)
        {
            float y = luma.Of(original[i], original[i + 1], original[i + 2]);
            for (int j = i; j < i + 3; j++)
                Assert.Equal(BitConverter.SingleToInt32Bits(y + (original[j] - y) * 1.25f), BitConverter.SingleToInt32Bits(actual[j]));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Zones_are_smooth_preserve_output_luma_and_protect_endpoints(int zone)
    {
        var p = new FrameParams { DisplayReferredStage2 = false };
        double[][] zones = [p.ColorBalanceShadows, p.ColorBalanceMidtones, p.ColorBalanceHighlights];
        zones[zone][0] = 1;
        zones[zone][1] = -.4;
        Assert.True(Stage2OpPlan.From(p, ColorPipelineVersion.DiV3).DoColorBalance);
        Assert.True(Stage2.HasDisplayReferredAdjustments(p, ColorPipelineVersion.DiV3));
        foreach (var space in new[] { ColorSpaces.Srgb, ColorSpaces.DisplayP3 })
        {
            var luma = Stage2Luma.For(space);
            float[] ramp = Enumerable.Range(0, 1001).SelectMany(i => Enumerable.Repeat(i / 1000f, 3)).ToArray();
            Stage2.ApplyChain(ramp, p, space);
            float Shift(int i) => ramp[3 * i] - ramp[3 * i + 2];
            for (int i = 0; i <= 1000; i++)
            {
                int j = i * 3;
                Assert.InRange(Math.Abs(luma.Of(ramp[j], ramp[j + 1], ramp[j + 2]) - i / 1000f), 0, 3e-7f);
                if (i > 0) Assert.InRange(Math.Abs(Shift(i) - Shift(i - 1)), 0, .004f);
            }
            Assert.Equal(0, Shift(0));
            Assert.Equal(0, Shift(1000));
            if (zone == 1)
            {
                Assert.InRange(Shift(500), .13999f, .14001f);
                Assert.True(Shift(500) > Shift(400) && Shift(500) > Shift(600));
            }
            else
            {
                Assert.True(Shift(zone == 0 ? 150 : 850) > .07f);
                Assert.Equal(0, Shift(zone == 0 ? 550 : 450));
            }
        }
    }

    [Fact]
    public void Dormant_and_monochrome_grades_are_bypassed_and_HDR_survives()
    {
        var p = new FrameParams { DisplayReferredStage2 = false, ColorBalanceHighlights = [-1, .5], Monochrome = true };
        float[] pixel = [.8f, .8f, .8f];
        Stage2.ApplyChain(pixel, p, ColorSpaces.Srgb);
        Assert.All(pixel, x => Assert.Equal(.8f, x));
        Assert.False(Stage2OpPlan.From(p, ColorPipelineVersion.DiV3).DoColorBalance);
        p.Monochrome = false;
        p.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        Assert.False(Stage2.HasDisplayReferredAdjustments(p, ColorPipelineVersion.DiV3));
        p.RenderWorkflow = RenderWorkflowMode.Modern;
        float[] hdr = [2f, 2f, 2f, .6f, .6f, .6f];
        Stage2.ApplyManagedToExtendedTarget(hdr, p, 4f, ColorPipelineVersion.DiV3);
        Assert.All(hdr.Take(3), x => Assert.InRange(x, 1.99999f, 2.00001f));
        Assert.True(hdr[3] < hdr[5]);
    }

    [Theory]
    [InlineData(ColorPipelineVersion.DiV3, false)]
    [InlineData(ColorPipelineVersion.DiV3, true)]
    [InlineData(ColorPipelineVersion.ManagedV2, false)]
    [InlineData(ColorPipelineVersion.LegacyV1, false)]
    public void ProjectCodec_omits_neutral_reads_old_and_round_trips_edits(ColorPipelineVersion version, bool slide)
    {
        var p = new FrameParams { IsPositiveFilm = slide };
        var data = new Project.Data { ColorPipelineVersion = version, Frames = [new() { Params = p, SourcePath = "negative.tif" }] };
        string Save() => ProjectCodec.BuildJson(data).ToJsonString();
        FrameParams Read(string json) => ProjectCodec.DeserializeJson(Encoding.UTF8.GetBytes(json), "test.ncproj").Frames.Single().Params;
        string legacy = Save();
        Assert.DoesNotContain("color_balance", legacy);
        Assert.False(Read(legacy).HasColorBalance);
        p.ColorBalanceShadows = [.4, -.3];
        p.ColorBalanceMidtones = [0, .1];
        p.ColorBalanceHighlights = [-.5, 1];
        var loaded = Read(Save());
        Assert.Equal(p.ColorBalanceShadows, loaded.ColorBalanceShadows);
        Assert.Equal(p.ColorBalanceMidtones, loaded.ColorBalanceMidtones);
        Assert.Equal(p.ColorBalanceHighlights, loaded.ColorBalanceHighlights);
        p.ModernSettings.ResetColorBalance();
        Assert.Equal(legacy, Save());
    }

    [Fact]
    public void Clone_is_independent_and_invalid_zones_are_rejected()
    {
        var p = new FrameParams();
        var copy = p.Clone();
        copy.ColorBalanceHighlights[0] = .1;
        Assert.False(p.HasColorBalance);
        Assert.True(copy.HasColorBalance);
        foreach (double[] invalid in new double[][] { [0], [1, 0, 0], [0, double.NaN], [double.PositiveInfinity, 0], [-1.1, 0], [0, 1.1] })
        {
            p.ColorBalanceMidtones = invalid;
            Assert.ThrowsAny<ArgumentException>(p.ModernSettings.Validate);
        }
    }
}
