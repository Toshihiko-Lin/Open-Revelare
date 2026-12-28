using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class ThumbnailRendererTests
{
    private static WorkingFrame Input(int width, int height)
    {
        var pixels = new ImageBuffer(width, height);
        Array.Fill(pixels.Data, .4f);
        return RawDecode.AdmitRawWorking(pixels, "strip.dng", "test", RawDecode.FbddMode.Off, "test");
    }

    [Theory]
    [InlineData(6, 0)]
    [InlineData(12, 0)]
    [InlineData(12, 1)]
    public void Crop_retains_256_pixels_after_orientation_and_sdr_render(int count, int turns)
    {
        using var engine = new LittleCmsEngine();
        var source = Input(3600, 180);
        var p = new FrameParams { QuarterTurns = turns, HdrPeakNits = 1000,
            CropRect = turns == 0 ? (.5, 0, 1d / count, 1) : (0, .5, 1, 1d / count) };
        var result = ThumbnailRenderer.Render(source, p, ColorPipelineVersion.ManagedV2, engine);
        Assert.Equal(256, Math.Max(result.Pixels.Width, result.Pixels.Height));
        Assert.Equal(turns == 0, result.Pixels.Width > result.Pixels.Height);
        Assert.Equal(ColorPipelineVersion.ManagedV2, result.Recipe.PipelineVersion);
        Assert.Equal(result.Recipe.RequestedOutputProfile, result.OutputProfile);
    }

    [Theory]
    [InlineData(.999999, .000001)]
    [InlineData(.4, 1e-10)]
    public void Subpixel_crop_never_collapses_or_upscales_and_preserves_input(double x, double width)
    {
        using var engine = new LittleCmsEngine();
        var source = Input(1000, 80);
        var p = new FrameParams { CropRect = (x, .3, width, .00001) };
        var result = ThumbnailRenderer.Render(source, p, ColorPipelineVersion.ManagedV2, engine);
        Assert.Equal((1, 1), (result.Pixels.Width, result.Pixels.Height));
        Assert.Equal(width, p.CropRect!.Value.W);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Uncropped_frames_keep_the_original_fast_path(bool full)
    {
        using var engine = new LittleCmsEngine();
        var source = Input(640, 300);
        var p = new FrameParams { CropRect = full ? (0, 0, 1, 1) : null };
        var result = ThumbnailRenderer.Render(source, p, ColorPipelineVersion.ManagedV2, engine);
        var expected = Pipeline.RenderSdrRendition(source.WithPixels(Resample.Box(source.Pixels, 256)), p,
            ColorPipelineVersion.ManagedV2, engine);
        Assert.Equal(expected.Pixels.Data, result.Pixels.Data);
        Assert.Equal(expected.Encoding, result.Encoding);
    }

    private static WorkingFrame Pattern(int w, int h)
    {
        var source = Input(w, h);
        var random = new Random(421);
        for (int i = 0; i < source.Pixels.Data.Length; i++)
            source.Pixels.Data[i] = .035f + .87f * random.NextSingle();
        return source;
    }

    // The 2.0 reference resizes the entire source, then lets the pipeline orient and crop.
    private static RenderedFrame Reference(WorkingFrame source, FrameParams p, ColorPipelineVersion version,
        IColorManagementEngine engine)
    {
        var pixels = source.Pixels;
        int w = pixels.Width, h = pixels.Height;
        if ((p.QuarterTurns & 1) != 0) (w, h) = (h, w);
        var c = p.CropRect!.Value;
        int edge = Math.Max(w, h);
        double longest = Math.Max(w * c.W, h * c.H);
        int target = longest < edge ? (int)Math.Min(edge, Math.Ceiling(edge * (256 / longest))) : 256;
        var sized = target >= edge ? source : source.WithPixels(target == 256
            ? Resample.Box(pixels, 256) : Resample.ToLongEdge(pixels, target, false));
        var rendered = Pipeline.RenderSdrRendition(sized,
            ThumbnailRenderer.ForSize(p, sized.Pixels.Width, sized.Pixels.Height), version, engine);
        return Math.Max(rendered.Pixels.Width, rendered.Pixels.Height) <= 256 ? rendered
            : rendered.WithPixels(Resample.ToLongEdge(rendered.Pixels, 256, false));
    }

    private static void AssertParity(WorkingFrame source, FrameParams p, ColorPipelineVersion version,
        IColorManagementEngine engine)
    {
        var crop = p.CropRect;
        var expected = Reference(source, p, version, engine);
        var actual = ThumbnailRenderer.Render(source, p, version, engine);
        Assert.Equal(crop, p.CropRect);
        Assert.Equal(expected.Encoding, actual.Encoding);
        Assert.Equal(expected.OutputProfile, actual.OutputProfile);
        Assert.Equal((expected.Pixels.Width, expected.Pixels.Height), (actual.Pixels.Width, actual.Pixels.Height));
        Assert.True(expected.Pixels.Data.AsSpan().SequenceEqual(actual.Pixels.Data),
            $"Pixel mismatch for {crop}, turns={p.QuarterTurns}, H={p.FlipH}, V={p.FlipV}, {version}, HDR={p.HdrPeakNits}");
    }

    [Theory]
    [InlineData(ColorPipelineVersion.ManagedV2, 0)]
    [InlineData(ColorPipelineVersion.ManagedV2, 1000)]
    [InlineData(ColorPipelineVersion.DiV3, 0)]
    [InlineData(ColorPipelineVersion.DiV3, 1000)]
    public void Oriented_roi_matches_full_pipeline_before_and_after_downscaling(ColorPipelineVersion version, int peak)
    {
        using var engine = new LittleCmsEngine();
        var source = Pattern(1600, 1200);
        for (int turns = 0; turns < 4; turns++)
        for (int flips = 0; flips < 4; flips++)
        {
            var p = new FrameParams
            {
                QuarterTurns = turns, FlipH = (flips & 1) != 0, FlipV = (flips & 2) != 0,
                CropRect = (.217, .353, .1, .1), HdrPeakNits = peak, ExposureEv = .4,
                SprocketEnabled = true, SprocketThreshold = .64
            };
            AssertParity(source, p, version, engine);
            var deep = ThumbnailRenderer.Render(source, p, version, engine).Pixels;
            Assert.Equal((turns & 1) == 0 ? (160, 120) : (120, 160), (deep.Width, deep.Height));
            // Non-aligned edges exercise fractional taps in both axes.
            p.CropRect = (.127, .236, .523, .476);
            AssertParity(source, p, version, engine);
        }
    }

    [Theory]
    [InlineData(1000, 2)]
    [InlineData(999, 315)]
    public void Crop_retaining_the_long_axis_preserves_integer_box_sampling(int width, int height)
    {
        using var engine = new LittleCmsEngine();
        AssertParity(Pattern(width, height), new FrameParams { CropRect = (0, 0, 1, .5), FlipV = true },
            ColorPipelineVersion.ManagedV2, engine);
    }

    [Fact]
    public void Slide_and_spatial_corrections_match_full_pipeline()
    {
        using var engine = new LittleCmsEngine();
        var source = Pattern(503, 357);
        foreach (var p in new FrameParams[]
        {
            new() { IsPositiveFilm = true, PositiveWhiteReferenceSet = true, DMinPerChannel = [.1, .2, .3] },
            new() { Rotation = 4 },
            new() { VignetteAmount = .35 },
            new() { DistortionK1 = .08 },
            new() { DustEnabled = true, DustSpots = [new(.45, .49, .05)] },
            new() { LccFlatField = Pattern(37, 29).Pixels },
        })
        {
            p.CropRect = (.19, .15, .58, .61);
            p.QuarterTurns = 1;
            p.FlipH = true;
            AssertParity(source, p, ColorPipelineVersion.DiV3, engine);
        }
    }
}
