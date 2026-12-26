using Avalonia;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class ManualDustControllerTests
{
    [Fact]
    public void Sticky_clone_preserves_the_first_offset_across_clicks_and_drags()
    {
        var tool = new ManualDustController { Mode = DustSpotMode.Clone };
        tool.PickSource((.5, .75));
        tool.BeginStroke((.25, .5), .01);
        tool.AppendStrokePoint((.251, .501));
        var first = tool.CompleteStroke();
        Assert.Null(first.Path);
        Assert.Equal(.5, first.SourceX);
        Assert.Equal(.75, first.SourceY);
        tool.BeginStroke((.5, .25), .01);
        tool.AppendStrokePoint((.55, .25));
        tool.AppendStrokePoint((.6, .25));
        tool.AppendStrokePoint((.65, .30));
        var stroke = tool.CompleteStroke();
        Assert.Equal(DustSpotMode.Clone, stroke.Mode);
        Assert.Equal(.75, stroke.SourceX);
        Assert.Equal(.5, stroke.SourceY);
        Assert.Equal(new[] { (.5, .25), (.6, .25), (.65, .3) }, stroke.Path!.ToArray());
        tool.StickyCloneSource = false;
        Assert.Null(tool.ManualSource);
        tool.PickSource((.3, .4));
        tool.BeginStroke((.1, .2), .01);
        Assert.Equal(.3, tool.CompleteStroke().SourceX);
        Assert.Null(tool.ManualSource);
    }

    [Fact]
    public void Selection_and_drag_length_use_source_pixels_on_long_scans()
    {
        var tool = new ManualDustController();
        tool.SetSize((600, 100));
        tool.BeginStroke((.1, .1), .02);
        tool.AppendStrokePoint((.103, .1));
        Assert.NotNull(tool.CompleteStroke().Path);
        List<DustSpot> spots = [new(.5, .5, .02), new(.5, .3, .02, Path: [(.5, .3), (.5, .7)])];
        Assert.Null(tool.HitTestSpot(spots, (.504, .6)));
        tool.Select(tool.HitTestSpot(spots, (.502, .5)));
        Assert.Equal(1, tool.SelectedSpotIndex);
        Assert.True(tool.DeleteSelected(spots));
        Assert.False(tool.DeleteSelected(spots));
        Assert.Equal(0, tool.HitTestSpot(spots, (.5, .5)));
    }

    [Fact]
    public void Reset_clears_frame_state_but_keeps_session_brush_settings()
    {
        var tool = new ManualDustController { Feather = -2, Opacity = 5, VisualizeThreshold = 8,
            VisualizeSpots = true, HideSpotMarkers = true };
        tool.PickSource((.1, .5));
        tool.Select(0);
        tool.Reset();
        Assert.Null(tool.ManualSource);
        Assert.Null(tool.SelectedSpotIndex);
        Assert.False(tool.VisualizeSpots);
        Assert.False(tool.HideSpotMarkers);
        Assert.Equal(.05, tool.Feather);
        Assert.Equal(1, tool.Opacity);
        Assert.Equal(1, tool.VisualizeThreshold);
        tool.Feather = tool.Opacity = double.NaN;
        Assert.Equal(.22, tool.Feather);
        Assert.Equal(1, tool.Opacity);
    }

    [Fact]
    public void Overlay_and_stored_donor_round_trip_through_rotated_split_geometry()
    {
        var margin = (.25, 0d, .25, 1d);
        var geometry = new DustOverlayGeometry(new(250, 500, margin, null, null, 0, 1, true, false, 7, (.1, .1, .8, .8)));
        Rect display = new(50, 90, 800, 400);
        var point = geometry.Source(.3, .6);
        var screen = geometry.Display(point, display);
        Assert.Equal(290, screen.X, 9);
        Assert.Equal(330, screen.Y, 9);
        DustSpot spot = new(.2, .5, .02, SourceX: .4, SourceY: .25, Path: [(.2, .5), (.45, .7)]);
        var local = Assert.Single(DustOverlayGeometry.RelativeTo([spot], margin, (1000, 500)));
        Assert.Equal(.6, local.SourceX!.Value, 9);
        Assert.Equal(.25, local.SourceY);
        Assert.Equal(-.2, local.Path![0].X, 9);
        Assert.Equal(.8, local.Path[1].X, 9);
        Assert.Equal(.04, local.Radius, 9);
    }
}
