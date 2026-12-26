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
}
