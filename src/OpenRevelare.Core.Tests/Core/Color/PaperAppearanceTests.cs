using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class PaperAppearanceTests
{
    [Theory]
    [InlineData("ilford-mgfb", -1, 38.72, 38.72, 38.72)]
    [InlineData("ilford-mgfb", 2, 1.16, 1.16, 1.16)]
    [InlineData("ilford-mgfb", 4, .28, .28, .28)]
    [InlineData("kodak-ektacolor-edge", 2, 3.68, 2.89, 4.19)]
    [InlineData("kodak-endura-premier", 2, .19, .32, .35)]
    [InlineData("kodak-portra-endura", 2, 4.71, 5.28, 6.42)]
    [InlineData("neutral-ra4", 2, .41, .41, .41)]
    public void Balanced_code_95_matches_predictions(string stock, double grade, double red, double green, double blue)
    {
        using var cmm = new LittleCmsEngine();
        var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.Darkroom, DarkroomSettings = DarkroomModeSettings.ForNewRoll() };
        p.DarkroomSettings.PaperStock = stock;
        p.DarkroomSettings.PaperGrade = grade;
        float v = (float)Math.Pow(10, (95 - 1023) * .002);
        float[] rgb = [v, v, v];
        DarkroomRenderer.RenderToOutput(rgb, p, p.ResolvedOutputTarget, cmm);
        Assert.Equal(red, rgb[0] * 255, .1);
        Assert.Equal(green, rgb[1] * 255, .1);
        Assert.Equal(blue, rgb[2] * 255, .1);
    }

    [Fact]
    public void Exact_media_floor_and_scalar_mapping_preserve_hue_and_monotonicity()
    {
        foreach (var info in DarkroomPaperCatalog.AllPapers)
        foreach (double matte in new[] { 0, .5, 1 })
        foreach (double flash in new[] { 0, .05, .1 })
        foreach (string tone in info.SupportsGrades ? new[] { "", "warm", "selenium" } : new[] { "" })
        for (double grade = info.SupportsGrades ? -1 : 2; grade <= (info.SupportsGrades ? 5 : 2); grade += .5)
        {
            var d = DarkroomModeSettings.ForNewRoll();
            d.PaperGrade = grade;
            d.PaperSurfaceMatte = matte;
            d.PaperPreflash = flash;
            d.BwToning = tone;
            var paper = DarkroomPaperCatalog.Get(info.Id);
            var a = PaperAppearance.Create(paper, d);
            double Floor(int c) => new PaperResponse(paper, d, c).Reflectance(double.PositiveInfinity, exact: true);
            Assert.Equal(.2126 * Floor(0) + .7152 * Floor(1) + .0722 * Floor(2), a.Black, 1e-14);
            Assert.Equal((0d, 0d, 0d), a.Apply(a.Black * .99, a.Black * .99, a.Black * .99));
            Assert.Equal((.18, .18, .18), a.Apply(.18, .18, .18));
            double previous = 0;
            for (int i = 0; i <= 500; i++)
            {
                double y = i / 2000d;
                var (r, g, b) = a.Apply(.7 * y, y, 1.4 * y);
                Assert.True(g >= previous);
                Assert.Equal(.7 * g, r, 1e-14);
                Assert.Equal(1.4 * g, b, 1e-14);
                previous = g;
            }
        }
    }

    [Fact]
    public void Contrast_precedes_exposure_and_balanced_black_does_not_affect_border()
    {
        using var cmm = new LittleCmsEngine();
        var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.Darkroom };
        var d = p.DarkroomSettings;
        d.PaperStock = "neutral-ra4";
        d.EnlargerLogExposure = [.04, .04, .04];
        var border = DarkroomPreviewHelpers.PaperBaseDisplayRgb(d, false, ColorSpaces.Srgb);
        float Render(double h, double k)
        {
            d.PrePaperContrast = k;
            float v = (float)Math.Pow(10, -h);
            float[] rgb = [v, v, v];
            DarkroomRenderer.RenderToOutput(rgb, p, p.ResolvedOutputTarget, cmm);
            return rgb[0];
        }
        Assert.Equal(Render(1.306, 1), Render(1.206, 2), .0001f);
        Assert.Equal(Render(1.106, 1), Render(1.106, .5));
        d.BlackPointMode = DarkroomBlackPointMode.DisplayBalanced;
        Assert.Equal(border, DarkroomPreviewHelpers.PaperBaseDisplayRgb(d, false, ColorSpaces.Srgb));
        var film = Pipeline.PrepareFilm(DiV3PipelineTests.Negative(), p, ColorPipelineVersion.DiV3);
        d.PaperSurfaceMatte = .5; // Refined paper tables still require the CPU.
        Assert.False(GpuAcceleration.TryRenderPreparedDarkroomColor(film, p, p.ResolvedOutputTarget,
            () => throw new InvalidOperationException(), out _));
        d.PrePaperContrast = 3.01;
        Assert.Throws<ArgumentOutOfRangeException>(d.Validate);
    }
}
