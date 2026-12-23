using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class StripPlanTests
{
    [Fact]
    public void Narrow_span_caps_count_and_rejects_dividers_without_room_on_both_sides()
    {
        var plan = StripPlan.FromRects("scan", false, [new(0, 0, .02, 1)], 0, 1);
        plan.SetFrameCount(24);
        Assert.Equal(4, plan.FrameCount);
        Assert.All(plan.ToCropRects(), r => Assert.Equal(.005, r.W, 12));
        plan.MoveDivider(1, .018);
        plan.SetFrameCount(1);
        foreach (double pos in new[] { .001, .019, double.NaN, double.PositiveInfinity })
            plan.AddDivider(pos);
        Assert.Equal(1, plan.FrameCount);
        plan.AddDivider(.01);
        Assert.Equal(2, plan.FrameCount);
        plan.MoveDivider(1, 1);
        Assert.Equal(.015, plan.Edges[1], 12);
    }

    [Fact]
    public void Impossible_ranges_and_nonfinite_moves_are_ignored()
    {
        var plan = StripPlan.FromRects("scan", false, [new(0, 0, 1, 1)], 0, 1);
        plan.SetFrameCount(2);
        foreach (double position in new[] { double.NaN, double.NegativeInfinity, double.PositiveInfinity })
        {
            plan.MoveDivider(1, position);
            plan.MoveEnd(false, position);
            plan.MoveEnd(true, position);
            plan.MoveSide(false, position);
            plan.MoveSide(true, position);
        }
        Assert.Equal(new[] { 0d, .5, 1d }, plan.Edges);
        Assert.Equal((0d, 1d), (plan.CrossLo, plan.CrossHi));
        plan.Edges.Clear();
        plan.Edges.AddRange([0, .001, .002, .999, 1]);
        plan.CrossLo = .999;
        plan.CrossHi = .001;
        plan.MoveDivider(1, .5);
        plan.MoveEnd(false, .5);
        plan.MoveEnd(true, .5);
        plan.MoveSide(false, .5);
        plan.MoveSide(true, .5);
        Assert.Equal(new[] { 0d, .001, .002, .999, 1 }, plan.Edges);
        Assert.Equal((.999, .001), (plan.CrossLo, plan.CrossHi));
    }

    [Fact]
    public void Detector_edges_are_ordered_and_contained()
    {
        StripSplit.Rect[] rects = [new(-.1, .6, 1.2, .5), new(0, double.NaN, 1, .2), new(0, -.1, 1, .5)];
        var plan = StripPlan.FromRects("scan", true, rects, 0, 1);
        Assert.Equal(new[] { 0d, .5, 1d }, plan.Edges);
        Assert.Equal((0d, 1d), (plan.CrossLo, plan.CrossHi));
        var fallback = StripPlan.FromRects("scan", false, [new(double.PositiveInfinity, 0, 1, 1)], 0, 1);
        Assert.Equal((0d, 0d, 1d, 1d), Assert.Single(fallback.ToCropRects()));
    }
}
