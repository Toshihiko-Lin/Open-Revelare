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
        copy.CinemaDiSettings.Finish.ColorBalanceShadows[1] = -.3;
        Assert.False(p.HasColorBalance);
        Assert.True(copy.HasColorBalance);
        Assert.True(p.CinemaDiSettings.Finish.IsNeutral);
        Assert.False(copy.CinemaDiSettings.Finish.IsNeutral);
        foreach (double[] invalid in new double[][] { [0], [1, 0, 0], [0, double.NaN], [double.PositiveInfinity, 0], [-1.1, 0], [0, 1.1] })
        {
            p.ColorBalanceMidtones = invalid;
            Assert.ThrowsAny<ArgumentException>(p.ModernSettings.Validate);
            p.CinemaDiSettings.Finish.ColorBalanceMidtones = invalid;
            Assert.ThrowsAny<ArgumentException>(p.CinemaDiSettings.Validate);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cinema_finish_uses_the_same_SDR_and_HDR_balance_as_Modern(bool extended)
    {
        const ColorPipelineVersion version = ColorPipelineVersion.DiV3;
        var cinema = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi };
        var modern = new FrameParams
        {
            ColorBalanceShadows = [.4, -.2], ColorBalanceMidtones = [-.6, .5], ColorBalanceHighlights = [.8, .3],
        };
        float[] ramp = extended
            ? [.04f, .04f, .04f, .6f, .6f, .6f, 2.6f, 2.6f, 2.6f]
            : [.12f, .12f, .12f, .5f, .5f, .5f, .85f, .85f, .85f];
        float[] Grade(FrameParams p)
        {
            float[] pixels = [.. ramp];
            if (extended) Stage2.ApplyManagedToExtendedTarget(pixels, p, 4, version);
            else Stage2.ApplyManagedAfterTargetEncoding(pixels, p, ColorSpaces.Srgb, version);
            return pixels;
        }

        var neutralKey = RenderParametersKey.Controls(cinema, version);
        var neutral = Grade(cinema);
        cinema.ActiveFinish.ColorBalanceShadows = [.. modern.ColorBalanceShadows];
        cinema.ActiveFinish.ColorBalanceMidtones = [.. modern.ColorBalanceMidtones];
        cinema.ActiveFinish.ColorBalanceHighlights = [.. modern.ColorBalanceHighlights];
        Assert.True(Stage2.HasDisplayReferredAdjustments(cinema, version));
        Assert.False(Stage2.HasDisplayReferredAdjustments(cinema, ColorPipelineVersion.ManagedV2));
        Assert.NotEqual(neutralKey, RenderParametersKey.Controls(cinema, version));
        var graded = Grade(cinema);
        Assert.Equal(Grade(modern), graded);
        for (int i = 0; i < graded.Length; i += 3)
        {
            Assert.NotEqual(neutral[i], graded[i]);
            Assert.InRange(graded[i], 0, extended ? 4 : 1);
        }

        var settings = cinema.CinemaDiSettings;
        settings.SwitchBranch(CinemaDiRenderBranch.FilmPrint);
        settings.ActiveFinish.ResetColorBalance();
        var printKey = RenderParametersKey.Controls(cinema, version);
        Assert.Equal(neutral, Grade(cinema));
        settings.Finish.ColorBalanceShadows[0] = -.7;
        Assert.Equal(printKey, RenderParametersKey.Controls(cinema, version));
        Assert.Equal(neutral, Grade(cinema));
        settings.ActiveFinish.ColorBalanceHighlights = [-.6, -.2];
        Assert.NotEqual(printKey, RenderParametersKey.Controls(cinema, version));
        Assert.False(neutral.SequenceEqual(Grade(cinema)));
        settings.SwitchBranch(CinemaDiRenderBranch.DigitalCinema);
        settings.Finish.ColorBalanceShadows[0] = .4;
        Assert.Equal(graded, Grade(cinema));

        foreach (var mode in new[] { RenderWorkflowMode.Modern, RenderWorkflowMode.Darkroom })
        {
            cinema.RenderWorkflow = mode;
            var plain = new FrameParams { RenderWorkflow = mode };
            Assert.Equal(RenderParametersKey.Controls(plain, version), RenderParametersKey.Controls(cinema, version));
            Assert.Equal(Grade(plain), Grade(cinema));
        }
        cinema.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        cinema.IsPositiveFilm = true;
        Assert.False(Stage2.HasDisplayReferredAdjustments(cinema, version));
        modern.IsPositiveFilm = true;
        Assert.True(Stage2.HasDisplayReferredAdjustments(modern, version));
        cinema.IsPositiveFilm = false;
        cinema.Monochrome = true;
        Assert.False(Stage2.HasDisplayReferredAdjustments(cinema, version));
        Assert.False(EffectiveFrameParameters.Resolve(cinema, version).ActiveFinish.HasColorBalance);
        Assert.True(cinema.ActiveFinish.HasColorBalance);
        Assert.Equal(neutralKey, RenderParametersKey.Controls(cinema, version));
        Assert.Equal(neutral, Grade(cinema));
    }

    [Theory]
    [InlineData(6, CinemaDiRenderBranch.DigitalCinema)]
    [InlineData(6, CinemaDiRenderBranch.FilmPrint)]
    [InlineData(7, CinemaDiRenderBranch.DigitalCinema)]
    [InlineData(7, CinemaDiRenderBranch.FilmPrint)]
    public void Cinema_ProjectCodec_round_trips_branch_grades_and_omits_each_neutral_zone(int schema, CinemaDiRenderBranch branch)
    {
        var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi };
        var di = p.CinemaDiSettings;
        di.DigitalDrt = DigitalCinemaDrt.ClassicV1;
        di.RenderBranch = branch;
        if (branch == CinemaDiRenderBranch.FilmPrint || schema >= 7)
        {
            di.PrintFinish = new();
            di.PrintLut = "film.cube";
            di.DigitalInitialized = schema >= 7;
        }
        var data = new Project.Data
        {
            ColorPipelineVersion = ColorPipelineVersion.DiV3,
            LoadedFormatVersion = schema,
            Frames = [new() { Params = p, SourcePath = "negative.tif" }],
        };
        FrameParams Read(string json) => ProjectCodec.DeserializeJson(Encoding.UTF8.GetBytes(json), "test.ncproj").Frames.Single().Params;
        var neutral = ProjectCodec.BuildJson(data);
        Assert.Equal(schema, neutral["version"]!.GetValue<int>());
        Assert.DoesNotContain("color_balance", neutral.ToJsonString());
        Assert.Equal(new double[] { 0, 0 }, Read(neutral.ToJsonString()).ActiveFinish.ColorBalanceMidtones);

        di.ActiveFinish.ColorBalanceShadows = [.2, -.1];
        di.ActiveFinish.ColorBalanceHighlights = [-.3, .5];
        if (schema >= 7)
        {
            var other = branch == CinemaDiRenderBranch.FilmPrint ? di.Finish : di.PrintFinish!;
            other.ColorBalanceMidtones = [-.4, .2];
        }
        var json = ProjectCodec.BuildJson(data);
        var activeJson = json["frames"]![0]!["cinema_di"]![schema >= 7 && branch == CinemaDiRenderBranch.FilmPrint ? "print_finish" : "finish"]!;
        Assert.Null(activeJson["color_balance_midtones"]);
        var loaded = Read(json.ToJsonString()).CinemaDiSettings;
        Assert.Equal(branch, loaded.RenderBranch);
        Assert.Equal(di.ActiveFinish.ColorBalanceShadows, loaded.ActiveFinish.ColorBalanceShadows);
        Assert.Equal(di.ActiveFinish.ColorBalanceHighlights, loaded.ActiveFinish.ColorBalanceHighlights);
        if (schema >= 7)
        {
            Assert.Equal(di.Finish.ColorBalanceMidtones, loaded.Finish.ColorBalanceMidtones);
            Assert.Equal(di.PrintFinish!.ColorBalanceMidtones, loaded.PrintFinish!.ColorBalanceMidtones);
        }
        di.Finish.ResetColorBalance();
        di.PrintFinish?.ResetColorBalance();
        Assert.Equal(neutral.ToJsonString(), ProjectCodec.BuildJson(data).ToJsonString());
    }
}
