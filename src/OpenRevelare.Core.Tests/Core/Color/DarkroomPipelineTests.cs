using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using Xunit;
using static OpenRevelare.Core.DarkroomEnlargerMath;
using static OpenRevelare.Core.DarkroomPreviewHelpers;

namespace OpenRevelare.Tests;

public sealed class DarkroomPipelineTests : IDisposable
{
    private const ColorPipelineVersion Di = ColorPipelineVersion.DiV3;
    private readonly LittleCmsEngine _cmm = new();
    public void Dispose() => _cmm.Dispose();

    private static FrameParams Print(string stock = "neutral-ra4") => new()
    {
        RenderWorkflow = RenderWorkflowMode.Darkroom, DarkroomSettings = new() { PaperStock = stock }
    };

    private static float Grey(double offset = 0) => (float)Math.Pow(10, -1.106 + offset);

    private float[] Linear(FrameParams p, double offset = 0, double[]? sample = null)
    {
        float v = Grey(offset);
        float[] rgb = sample == null ? [v, v, v] : Array.ConvertAll(sample, x => (float)x);
        ColorPipeline.ToOutputTargetFor(rgb, p, p.ResolvedOutputTarget, Di, _cmm);
        OutputRender.Decode(rgb, p.ResolvedOutputSpace);
        return rgb;
    }

    [Fact]
    public void Duplicate_knots_are_merged_before_weighted_isotonic_regression_and_flat_clamping()
    {
        var f = DarkroomPaperCurve.Sanitize([[.9, 1.1], [.2, .8], [.2 + 1e-10, .4], [.3, .4], [.4, .2], [.1, -.1]]);
        Assert.Equal(0, f(0));
        Assert.Equal(1, f(1));
        foreach (double x in new[] { .2, .25, .3, .35, .4 }) Assert.Equal(.4, f(x), 12);
    }

    [Fact]
    public void Catalog_embeds_only_measured_papers_and_calibrates_all_curves_and_half_grades()
    {
        var resources = typeof(DarkroomPaperCatalog).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("OpenRevelare.Core.Papers.", StringComparison.Ordinal)).ToArray();
        Assert.Equal(12, resources.Length);
        Assert.DoesNotContain(resources, n => n.Contains("2383") || n.Contains("2393"));
        Assert.Equal(6, DarkroomPaperCatalog.ColorPapers.Count);
        Assert.Single(DarkroomPaperCatalog.MonochromePapers);
        Assert.Equal("kodak-endura-premier", DarkroomPaperCatalog.ResolvePaperId("unknown", false));
        Assert.Equal("ilford-mgfb", DarkroomPaperCatalog.ResolvePaperId(null, true));
        Assert.Equal("kodak-portra-endura", DarkroomPaperCatalog.ResolvePaperId("KODAK PORTRA ENDURA", true));
        foreach (var info in DarkroomPaperCatalog.AllPapers)
        {
            Assert.Contains("DiVERE", info.SourceAttribution);
            Assert.False(string.IsNullOrWhiteSpace(info.Description));
            Assert.Equal(1, info.AssetVersion);
            var stock = DarkroomPaperCatalog.Get(info.Id);
            var p = Print(info.Id);
            for (int grade = info.SupportsGrades ? -1 : 2; grade <= (info.SupportsGrades ? 5 : 2); grade++)
            {
                for (int c = 0; c < 3; c++)
                {
                    var curve = stock.Channel(c, grade);
                    double last = 0;
                    for (int i = 0; i <= 4096; i++)
                    {
                        double y = curve.Evaluate(i / 4096d);
                        Assert.InRange(y, last - 1e-14, 1 + 1e-14);
                        last = y;
                    }
                    Assert.Equal(.18, Math.Pow(10, -curve.Density(1.106, 0, true)), 12);
                    Assert.Equal(curve.DMin + .04, curve.Density(Math.Log10(curve.ToeExposure) - curve.ZeroPoint, 0, true), 12);
                }
                p.DarkroomSettings.PaperGrade = grade;
                Assert.All(Linear(p), x => Assert.Equal(.18f, x, .0001f));
                if (info.SupportsGrades && grade < 5)
                {
                    p.DarkroomSettings.PaperGrade += .5;
                    Assert.All(Linear(p), x => Assert.Equal(.18f, x, .0001f));
                }
            }
        }
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(-2.5, 20, -15, 42)]
    [InlineData(4.125, -33, 60, -100)]
    public void Enlarger_views_round_trip_without_drift(double stops, double y, double m, double c)
    {
        var original = FromSubtractiveYmc(stops, y, m, c);
        var u = original;
        for (int i = 0; i < 100; i++)
        {
            var view = ToSubtractiveYmc(u);
            Assert.Equal(0, view.YellowCc + view.MagentaCc + view.CyanCc, 1e-12);
            Assert.Equal(stops, view.ExposureStops, 1e-12);
            var rgb = ToAdditiveRgb(FromSubtractiveYmc(view.ExposureStops, view.YellowCc, view.MagentaCc, view.CyanCc));
            u = FromAdditiveRgb(rgb.Stops);
        }
        for (int i = 0; i < 3; i++) Assert.Equal(original[i], u[i], 1e-12);
    }

    [Fact]
    public void Longer_time_darkens_and_filters_increase_the_complementary_reflectance()
    {
        var p = Print();
        var s = p.DarkroomSettings;
        Assert.Equal(.01, DarkroomPaperCatalog.Get(s.PaperStock).Info.DefaultDMin, 12);
        Assert.Equal(2.4, DarkroomPaperCatalog.Get(s.PaperStock).Info.DefaultDMax, 12);
        foreach (double offset in new[] { -1d, -.4, 0, .2, .7, 1 })
        {
            var neutral = Linear(p, offset);
            Assert.All(neutral, value => Assert.Equal(neutral[0], value));
        }
        s.EnlargerLogExposure = FromSubtractiveYmc(1, 0, 0, 0);
        Assert.All(Linear(p), x => Assert.True(x < .18));
        for (int c = 0; c < 3; c++)
        {
            s.EnlargerLogExposure = FromSubtractiveYmc(0, c == 2 ? 10 : 0, c == 1 ? 10 : 0, c == 0 ? 10 : 0);
            var rgb = Linear(p);
            Assert.True(rgb[c] > .18 && rgb[c] > rgb[(c + 1) % 3] && rgb[c] > rgb[(c + 2) % 3]);
        }
    }

    [Fact]
    public void Flash_affects_highlights_and_matte_lifts_blacks_with_a_fixed_white()
    {
        var p = Print();
        var s = p.DarkroomSettings;
        float[] highlight = Linear(p, .55), shadow = Linear(p, -1.5), white = Linear(p, 2);
        s.PaperPreflash = .05;
        double loss = highlight[0] - Linear(p, .55)[0];
        Assert.True(loss > .001);
        Assert.True(Math.Abs(shadow[0] - Linear(p, -1.5)[0]) < loss * .05);
        s.PaperPreflash = 0;
        Assert.Equal(highlight, Linear(p, .55));
        s.PaperSurfaceMatte = 1;
        Assert.Equal(.032f, Linear(p, -1.5)[0], .0001f);
        Assert.True(shadow[0] < .01f);
        Assert.Equal(white, Linear(p, 2));
        s.PaperSurfaceMatte = 0;
        Assert.Equal(shadow, Linear(p, -1.5));
    }

    [Fact]
    public void Silver_grades_increase_local_contrast_and_interpolate_density_before_toning()
    {
        var p = Print("ilford-mgfb");
        var s = p.DarkroomSettings;
        float At(double grade, double offset)
        {
            s.PaperGrade = grade;
            return Linear(p, offset)[0];
        }
        for (int g = 0; g <= 5; g++)
        {
            Assert.True(At(g, -.01) < At(g - 1, -.01));
            Assert.True(At(g, .01) > At(g - 1, .01));
        }
        float lower = At(2, .2), upper = At(3, .2), half = At(2.5, .2);
        Assert.True(lower < half && half < upper);
        Assert.Equal(MathF.Sqrt(lower * upper), half, .0001f);
        s.BwToning = "neutral";
        var grey = Linear(p);
        Assert.All(grey, x => Assert.Equal(grey[0], x));
        var white = Linear(p, 2);
        foreach (string tone in new[] { "warm", "selenium" })
        {
            s.BwToning = tone;
            var rgb = Linear(p);
            Assert.True(tone == "warm" ? rgb[0] > rgb[2] : rgb[2] > rgb[0] && rgb[0] > rgb[1]);
            Assert.Equal(.18, .2126 * rgb[0] + .7152 * rgb[1] + .0722 * rgb[2], .0001);
            Assert.Equal(white, Linear(p, 2));
        }
    }

    [Fact]
    public void Reflective_SDR_preserves_the_callers_HDR_and_uses_the_selected_profile()
    {
        var source = DiV3PipelineTests.Negative();
        var p = Print("Kodak Endura Premier");
        var fingerprints = new HashSet<RenderFingerprint>();
        foreach (var space in new[] { ColorSpaces.Srgb, ColorSpaces.DisplayP3, ColorSpaces.AdobeRgb, ColorSpaces.Rec709 })
        {
            p.OutputSpace = space.Name;
            p.HdrPeakNits = 0;
            var expected = Pipeline.Render(source, p, Di, _cmm);
            p.HdrPeakNits = 1000;
            var actual = Pipeline.Render(source, p, Di, _cmm);
            Assert.Equal(RenderSignalKind.DisplayReferred, actual.Recipe.SignalKind);
            Assert.Equal(NumericRange.Normalized, actual.Encoding.Range);
            Assert.Equal(BuiltInColorProfiles.For(space, ProfileRole.Output), actual.OutputProfile);
            Assert.All(actual.Pixels.Data, x => Assert.InRange(x, 0f, 1f));
            Assert.Contains("kodak-endura-premier", actual.Recipe.GamutPolicy);
            Assert.Equal(expected.Pixels.Data, actual.Pixels.Data);
            Assert.Equal(expected.Fingerprint, actual.Fingerprint);
            Assert.Equal(expected.Fingerprint, Pipeline.RenderSdrRendition(source, p, Di, _cmm).Fingerprint);
            Assert.True(fingerprints.Add(actual.Fingerprint));
            Assert.Equal(1000, p.HdrPeakNits);
        }
        p.RenderWorkflow = RenderWorkflowMode.Modern;
        Assert.Equal(NumericRange.Extended, Pipeline.Render(source, p, Di, _cmm).Encoding.Range);
    }

    [Fact]
    public void Workflows_are_isolated_and_share_immutable_stage_one_and_tile_masks()
    {
        var source = DiV3PipelineTests.Negative();
        var p = Print();
        p.SprocketEnabled = true;
        p.SprocketThreshold = .8;
        var prepared = Pipeline.PrepareFilm(source, p, Di);
        var original = prepared.Density.ToArray();
        var mask = prepared.FillMask.ToArray();
        var initial = Pipeline.Render(source, p, Di, _cmm);
        p.ModernSettings.ExposureEv = -4;
        p.ModernSettings.Finish.BlackPoint = .25;
        p.CinemaDiSettings.PrintLut = "missing.cube";
        p.CinemaDiSettings.PrintContrast = .7;
        Assert.Equal(initial.Fingerprint, Pipeline.Render(source, p, Di, _cmm).Fingerprint);
        foreach (string id in new[] { "neutral-ra4", "ilford-mgfb" })
        {
            p.DarkroomSettings.PaperStock = id;
            p.DarkroomSettings.EnlargerLogExposure = [.05, -.03, .08];
            var full = Pipeline.Render(source, p, Di, _cmm);
            Assert.NotEqual(initial.Fingerprint, full.Fingerprint);
            Assert.Equal(full.Fingerprint, Pipeline.RenderPreparedFilm(prepared, p, Di, _cmm).Fingerprint);
            Assert.Equal(full.Fingerprint, RenderPreparedTile(prepared, p, _cmm).Fingerprint);
            var tile = RenderPreparedTile(prepared, p, _cmm, (0, 0, .5, .5));
            Assert.Equal(full.Pixels.Data[..6], tile.Pixels.Data);
            Assert.Equal(2, RenderPreparedTile(prepared, p, _cmm, maxLongEdge: 2).Pixels.Width);
        }
        Assert.Equal(original, prepared.Density.ToArray());
        Assert.Equal(mask, prepared.FillMask.ToArray());
        p.PrintLut = "";
        foreach (var mode in new[] { RenderWorkflowMode.Modern, RenderWorkflowMode.CinemaDi })
        {
            p.RenderWorkflow = mode;
            var before = Pipeline.Render(source, p, Di, _cmm);
            p.DarkroomSettings.PaperSurfaceMatte += .2;
            p.DarkroomSettings.Finish.Highlights += .2;
            Assert.Equal(before.Fingerprint, Pipeline.Render(source, p, Di, _cmm).Fingerprint);
        }
    }

    [Fact]
    public void Monochrome_roll_uses_mean_timer_and_color_negative_on_silver_folds_log_density()
    {
        var p = Print("");
        p.Monochrome = true;
        p.DarkroomSettings.EnlargerLogExposure = [.1, .3, -.1];
        var resolved = EffectiveFrameParameters.Resolve(p, Di);
        Assert.Equal("ilford-mgfb", resolved.DarkroomSettings.PaperStock);
        Assert.All(resolved.DarkroomSettings.EnlargerLogExposure, x => Assert.Equal(.1, x, 12));
        Assert.Equal(.3, p.DarkroomSettings.EnlargerLogExposure[1]);
        p.Monochrome = false;
        p.DarkroomSettings.PaperStock = "Ilford MGFB";
        var result = Linear(p, sample: [Grey(.2), Grey(-.1), Grey(.3)]);
        Assert.Equal(Linear(p, .2126 * .2 - .7152 * .1 + .0722 * .3), result);
        p.DarkroomSettings.BwToning = "warm";
        p.DarkroomSettings.PaperStock = "neutral-ra4";
        Assert.Empty(EffectiveFrameParameters.Resolve(p, Di).DarkroomSettings.BwToning);
        Assert.Equal("warm", p.DarkroomSettings.BwToning);
    }

    [Fact]
    public void Preview_curves_border_strips_and_ring_use_paper_and_timer_units()
    {
        var s = Print("ilford-mgfb").DarkroomSettings;
        s.PaperGrade = 3.5;
        s.PaperSurfaceMatte = 1;
        s.PaperPreflash = .05;
        var plot = SampleHdCurve(s, false, 129);
        Assert.Single(plot.Density);
        Assert.Equal(129, plot.LogExposure.Length);
        Assert.Equal(-Math.Log10(.18), plot.Density[0][64], 10);
        Assert.True(plot.PreflashedDensity[0][64] > plot.Density[0][64]);
        Assert.Equal(-Math.Log10(.032), plot.MatteFloorDensity[0], 10);
        var border = PaperBaseDisplayRgb(s, false, ColorSpaces.Srgb);
        Assert.All(border, x => Assert.Equal(plot.PaperBaseReflectance[0], Srgb.SrgbToLinear(x), .0001));
        var steps = BuildTestStripSteps(1);
        Assert.Equal(new[] { -.5, -.25, 0, .25, .5 }, steps.Select(step => step.OffsetStops));
        Assert.Equal(20, steps[2].TimerSeconds);
        var ring = BuildRingAroundCandidates([0, 0, 0]);
        Assert.Equal(new[] { "0", "+Y", "-Y", "+M", "-M", "+C", "-C" }, ring.Select(r => r.Label));
        foreach (var candidate in ring)
        {
            var u = candidate.EnlargerLogExposure;
            Assert.Equal(0, .2126 * u[0] + .7152 * u[1] + .0722 * u[2], 12);
        }
        Assert.Equal(.2, ring[1].EnlargerLogExposure[0] - ring[1].EnlargerLogExposure[2], 12);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Grey_strip_balances_through_matte_and_flash(bool anchor)
    {
        var p = Print("kodak-ultra-endura");
        var s = p.DarkroomSettings;
        s.PaperPreflash = .06;
        s.PaperSurfaceMatte = .7;
        s.EnlargerLogExposure = [.05, .08, .1];
        double[] sample = [Grey(.08), Grey(.15), Grey(-.1)];
        var before = Linear(p, sample: sample);
        double target = anchor ? .18 : .2126 * before[0] + .7152 * before[1] + .0722 * before[2];
        s.EnlargerLogExposure = SolveNeutralGreyFilter(sample, s, DarkroomPaperCatalog.Get(s.PaperStock), anchor);
        Assert.All(Linear(p, sample: sample), x => Assert.Equal(target, x, .0001));
    }

    [Fact]
    public void Smart_filter_masks_paper_extremes_and_returns_a_luma_compensated_delta()
    {
        var s = Print().DarkroomSettings;
        var paper = DarkroomPaperCatalog.Get(s.PaperStock);
        var du = ComputeSmartFilterDeltaFromSrgbPair([.5f, .5f, .4f], [.5f, .5f, .5f], s, paper);
        Assert.True(du[2] < 0 && du[0] > 0 && du[1] > 0);
        Assert.Equal(0, .2126 * du[0] + .7152 * du[1] + .0722 * du[2], 12);
        Assert.Equal(du, ComputeSmartFilterDeltaFromSrgbPair([.99f, 1, 1, .5f, .5f, .4f, .02f, .02f, .02f],
            [.8f, .7f, .7f, .5f, .5f, .5f, .1f, .2f, .3f], s, paper));
        Assert.Equal(new double[3], ComputeSmartFilterDeltaFromSrgbPair([1, 1, 1], [.5f, .5f, .6f], s, paper));
    }
}
