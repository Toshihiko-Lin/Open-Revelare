using OpenRevelare.Gui.Models;
using Xunit;
using Rect = (double X, double Y, double W, double H);

namespace OpenRevelare.Tests;

public sealed class CropDraftGeometryTests
{
    private static void Contained(Rect c)
    {
        Assert.True(CropDraftGeometry.IsFiniteRect(c));
        Assert.InRange(c.X, 0, 1);
        Assert.InRange(c.Y, 0, 1);
        Assert.InRange(c.W, 0, 1);
        Assert.InRange(c.H, 0, 1);
        Assert.True(c.X + c.W <= 1 && c.Y + c.H <= 1);
    }

    [Theory]
    [InlineData(10000, 10000, 1.5)]
    [InlineData(6000, 7000, 1.5)]
    [InlineData(7000, 6000, .75)]
    [InlineData(4800, 24000, 1.5)]
    [InlineData(24000, 4800, 1.5)]
    [InlineData(10010, 10000, 1)]
    public void Locked_drag_fits_from_opposite_anchor_then_moves(int width, int height, double preset)
    {
        var size = (width, height);
        Rect start = (.15, .25, .6, .4);
        foreach (string handle in new[] { "l", "r", "t", "b", "tl", "tr", "bl", "br", "new" })
        foreach (bool reverse in new[] { false, true })
        {
            double? aspect = preset;
            bool left = handle == "new" ? reverse : handle.Contains('l');
            bool up = handle == "new" ? !reverse : handle.Contains('t');
            double ax = left ? start.X + start.W : start.X, ay = up ? start.Y + start.H : start.Y;
            Rect result = CropDraftGeometry.ApplyDrag(handle, start, (ax, ay),
                (left ? -.2 : 1.4, up ? -.1 : 1.2), ref aspect, size);
            Contained(result);
            Assert.True(result.W > 0 && result.H > 0);
            Assert.Equal(ax, left ? result.X + result.W : result.X, 12);
            Assert.Equal(ay, up ? result.Y + result.H : result.Y, 12);
            Assert.Equal(aspect!.Value, result.W * width / (result.H * height), 12);
            var moved = CropDraftGeometry.ApplyDrag("move", result, (.5, .5), (-1, 2), ref aspect, size);
            Contained(moved);
            Assert.Equal((0d, 1 - result.H, result.W, result.H), moved);
        }
    }

    [Theory]
    [InlineData(-.7, .1, 0, .1)]
    [InlineData(1.7, .1, 1, .1)]
    [InlineData(.2, -.7, .2, 0)]
    [InlineData(.2, 1.7, .2, 1)]
    public void Letterbox_press_anchors_at_the_image(double x, double y, double ax, double ay)
    {
        double? aspect = null;
        var draft = CropDraftGeometry.ApplyDrag("new", default, (x, y), (.6, .6), ref aspect, null);
        Assert.Equal(Math.Min(.6, ax), draft.X);
        Assert.Equal(Math.Min(.6, ay), draft.Y);
        Assert.Equal(Math.Abs(.6 - ax), draft.W);
        Assert.Equal(Math.Abs(.6 - ay), draft.H);
        var released = CropDraftGeometry.TryClampToUnit(draft, .005)!.Value;
        Contained(released);
        Contained(CropDraftGeometry.ApplyDrag("move", released, (.6, .6), (5, -3), ref aspect, null));
    }

    [Fact]
    public void Near_square_auto_match_cannot_overrun_the_short_axis()
    {
        double? aspect = CropAspectPresets.Match(10010, 10000).Aspect;
        Assert.Equal(1d, aspect);
        var d = CropDraftGeometry.ApplyDrag("r", (0, 0, .9, .9), default, (1, 0), ref aspect, (10010, 10000));
        Assert.Equal(1, d.H, 12);
        Assert.Equal(10000d / 10010, d.W, 12);
        Contained(CropDraftGeometry.ApplyDrag("move", d, default, (1, 1), ref aspect, (10010, 10000)));
    }

    [Fact]
    public void Reseeding_preserves_screen_orientation_and_swaps_only_outside_dead_zone()
    {
        double? aspect = 1.5;
        var size = (1000, 1000);
        var initial = CropDraftGeometry.CreateInitialDraft(aspect, size);
        Assert.Equal(.9, initial.W);
        Assert.Equal(.6, initial.H, 12);
        Assert.Equal(.5, initial.X + initial.W / 2, 12);
        var portrait = CropDraftGeometry.ReseedFromCurrent((.8, .1, .2, .8), ref aspect, size);
        Contained(portrait);
        Assert.Equal(2d / 3, aspect);
        Assert.Equal(.8, portrait.H, 12);
        Assert.Equal(1, portrait.X + portrait.W, 12);
        CropDraftGeometry.MaybeSwapOrientation(.55, .5, ref aspect, size);
        Assert.Equal(2d / 3, aspect);
        CropDraftGeometry.MaybeSwapOrientation(.6, .5, ref aspect, size);
        Assert.Equal(1.5, aspect);
        Assert.Null(CropDraftGeometry.NormAspect(double.PositiveInfinity, size));
        Assert.Null(CropDraftGeometry.NormAspect(1, (0, 1)));
    }

    [Fact]
    public void Invalid_inputs_and_crossing_edges_never_invert_clamp_bounds()
    {
        Assert.Null(CropDraftGeometry.TryClampToUnit((0, 0, .005, 1), .005));
        Assert.Null(CropDraftGeometry.TryClampToUnit((0, 0, double.NaN, 1)));
        Assert.Null(CropDraftGeometry.TryClampToUnit((-.1, 0, .102, 1), .005));
        foreach (double invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -2, 1.0000000000000002 })
        foreach (string handle in new[] { "new", "move", "tl", "br", "r", "b" })
        {
            double? aspect = 1.5;
            Contained(CropDraftGeometry.ApplyDrag(handle, (invalid, .1, 1.1, invalid), (.5, invalid),
                (invalid, .9), ref aspect, (7000, 6000)));
        }
        double? free = null;
        var tiny = CropDraftGeometry.ApplyDrag("tl", (0, 0, .002, .003), default, (1, 1), ref free, null);
        Assert.Equal((0d, 0d, .002, .003), tiny);
        var min = CropDraftGeometry.ApplyDrag("br", (.3, .3, .2, .2), default, (0, 0), ref free, null);
        Assert.Equal(.01, min.W, 12);
        Assert.Equal(.01, min.H, 12);
        double? huge = double.MaxValue / 2;
        Contained(CropDraftGeometry.ApplyDrag("b", (.1, .1, .5, .5), default, (.5, .9), ref huge, (1000, 1000)));
        double? tinyAspect = double.Epsilon;
        Contained(CropDraftGeometry.ApplyDrag("r", (.1, .1, .5, .5), default, (.9, .5), ref tinyAspect, (1000, 1000)));
    }

    [Fact]
    public void NeedsFrameSize_is_true_only_for_aspect_locked_resize_handles()
    {
        Assert.False(CropDraftGeometry.NeedsFrameSize("move", null));
        Assert.False(CropDraftGeometry.NeedsFrameSize("move", 1.5));
        Assert.False(CropDraftGeometry.NeedsFrameSize("br", null));
        Assert.False(CropDraftGeometry.NeedsFrameSize("new", null));
        Assert.True(CropDraftGeometry.NeedsFrameSize("br", 1.5));
        Assert.True(CropDraftGeometry.NeedsFrameSize("r", 1.5));
        Assert.True(CropDraftGeometry.NeedsFrameSize("new", 1.5));
    }
}
