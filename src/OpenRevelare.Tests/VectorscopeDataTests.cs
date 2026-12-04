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

    private static (int X, int Y) TracePosition(VectorscopeData data, bool zoomed)
    {
        int index = data.Counts(zoomed).IndexOf(1);
        Assert.InRange(index, 0, Size * Size - 1);
        return (index % Size - Center, index / Size - Center);
    }
}
