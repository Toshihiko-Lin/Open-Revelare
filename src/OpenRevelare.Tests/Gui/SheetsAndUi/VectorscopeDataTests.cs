using System.Runtime.InteropServices;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Presentation;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class VectorscopeDataTests
{
    private const int Center = VectorscopeData.Radius;
    private const int Size = VectorscopeData.Size;

    [Fact]
    public void Grays_share_the_center_and_transparent_pixels_do_not_add_counts()
    {
        var scene = PresentationSceneFactory.FromSrgbRgba8(
            new byte[] { 0, 0, 0, 255, 127, 127, 127, 255, 255, 255, 255, 255, 255, 0, 0, 0 },
            new PixelSize(4, 1), 1);
        var vectorscope = VectorscopeData.FromScene(scene);

        Assert.Equal(3, vectorscope.SampleCount);
        Assert.Equal(3, vectorscope.Counts(zoomed: false)[Center * Size + Center]);
        Assert.Equal(3, vectorscope.Counts(zoomed: true)[Center * Size + Center]);
    }

    [Fact]
    public void Two_times_zoom_doubles_distance_from_center_without_changing_hue()
    {
        var vectorscope = VectorscopeData.FromScene(PresentationSceneFactory.SolidSrgb(160, 130, 120, 255, 1));
        var normal = TracePosition(vectorscope, zoomed: false);
        var zoomed = TracePosition(vectorscope, zoomed: true);

        Assert.True(normal.X < 0 && normal.Y < 0); // Red lies above and to the left of neutral.
        Assert.InRange(zoomed.X - 2 * normal.X, -1, 1);
        Assert.InRange(zoomed.Y - 2 * normal.Y, -1, 1);
    }

    [Fact]
    public void Zoom_drops_offscreen_chroma_instead_of_piling_it_up_at_the_rim()
    {
        var vectorscope = VectorscopeData.FromScene(PresentationSceneFactory.SolidSrgb(255, 0, 0, 255, 1));

        Assert.NotEqual(-1, vectorscope.Counts(zoomed: false).IndexOf(1));
        Assert.Equal(-1, vectorscope.Counts(zoomed: true).IndexOf(1));
    }

    [Fact]
    public void Periodic_stripes_keep_both_colors_in_proportion()
    {
        const int width = 1600, height = 1000;
        var rgba = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int offset = (y * width + x) * 4;
            rgba[offset + (x % 8 == 0 ? 2 : 0)] = 255;
            rgba[offset + 3] = 255;
        }
        var scene = PresentationSceneFactory.FromSrgbRgba8(rgba, new PixelSize(width, height), 1);
        var vectorscope = VectorscopeData.FromScene(scene);

        int red = CountAt(vectorscope, 1, 0, 0);
        int blue = CountAt(vectorscope, 0, 0, 1);
        Assert.True(red > 0 && blue > 0);
        Assert.Equal(vectorscope.SampleCount, red + blue);
        Assert.InRange(red / (double)blue, 5, 9);
        Assert.True(vectorscope.Counts(zoomed: false).SequenceEqual(
            VectorscopeData.FromScene(scene).Counts(zoomed: false)));
    }

    [Fact]
    public void Non_finite_color_is_clamped_and_non_finite_alpha_is_skipped()
    {
        var scene = new PresentationScene(new Half[4 * 4], new PixelSize(4, 1), 1);
        // Inject invalid values after scene validation to exercise the sampler's defensive checks.
        var rgba = ImmutableCollectionsMarshal.AsArray(scene.LinearExtendedSrgbRgba)!;
        rgba[0] = Half.NaN;
        rgba[1] = Half.PositiveInfinity;
        rgba[2] = Half.NegativeInfinity;
        rgba[3] = (Half)1;
        rgba[7] = Half.NaN;
        rgba[11] = Half.PositiveInfinity;
        rgba[15] = Half.NegativeInfinity;

        var vectorscope = VectorscopeData.FromScene(scene);

        Assert.Equal(1, vectorscope.SampleCount);
        Assert.Equal(1, CountAt(vectorscope, 0, 1, 0));
    }

    private static int CountAt(VectorscopeData data, float r, float g, float b)
    {
        var point = VectorscopeData.PlotCoordinates(r, g, b);
        int x = Center + (int)Math.Round(point.X * Center);
        int y = Center + (int)Math.Round(point.Y * Center);
        return data.Counts(zoomed: false)[y * Size + x];
    }

    private static (int X, int Y) TracePosition(VectorscopeData data, bool zoomed)
    {
        int index = data.Counts(zoomed).IndexOf(1);
        Assert.InRange(index, 0, Size * Size - 1);
        return (index % Size - Center, index / Size - Center);
    }
}
