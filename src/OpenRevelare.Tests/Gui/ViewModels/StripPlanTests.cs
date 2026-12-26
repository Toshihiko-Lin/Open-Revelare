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

    [Fact]
    public void Divider_edits_keep_turns_aligned_and_layout_copy_is_independent()
    {
        var plan = StripPlan.FromRects("a", false, [new(0, 0, 1, 1)], 0, 1);
        plan.SetFrameCount(3);
        plan.RotateFrameQuarterTurns(1, -1);
        plan.AddDivider(.5);
        Assert.Equal(new[] { 0, 3, 3, 0 }, plan.FrameQuarterTurns);
        plan.RemoveDividerNear(.5);
        Assert.Equal(new[] { 0, 3, 0 }, plan.FrameQuarterTurns);
        plan.TiltAngle = 10;
        Assert.Equal(5, plan.TiltAngle);
        plan.TiltAngle = double.NaN;
        Assert.Equal(0, plan.TiltAngle);
        plan.TiltAngle = -1.2;
        plan.Format = StripFormatPreset.Film135Half;
        var other = StripPlan.FromRects("b", false, [], 0, 1);
        other.ApplyLayoutFrom(plan);
        plan.ApplyOrientationToAllFrames(5);
        Assert.All(plan.FrameQuarterTurns, q => Assert.Equal(1, q));
        Assert.Equal(StripFormatPreset.Film135Half, other.Format);
        Assert.Equal(new[] { 0, 3, 0 }, other.FrameQuarterTurns);
        Assert.All(other.ToFrameSpecs(), spec => Assert.Equal(-1.2, spec.Rotation));
        var vertical = StripPlan.FromRects("c", true, [], 0, 1);
        vertical.ApplyLayoutFrom(plan);
        Assert.Single(vertical.ToFrameSpecs());
    }

    [Fact]
    public void Existing_bands_round_trip_in_spatial_order_without_erasing_gaps_or_individual_angles()
    {
        var top = new FrameParams { SplitCell = (0, .1, .4, .3), Rotation = -.2, QuarterTurns = 3 };
        var bottom = new FrameParams { SplitCell = (0, .45, .4, .45), Rotation = .1, QuarterTurns = 1 };
        var right = new FrameParams { SplitCell = (.6, 0, .4, 1) };
        var plans = StripPlan.FromExistingFrames("a", 500, 1000, [right, bottom, top]);
        Assert.Equal(2, plans.Count);
        Assert.Equal(2, plans[0].StripCount);
        Assert.Equal(new[] { 3, 1 }, plans[0].FrameQuarterTurns);
        Assert.Equal(new SplitFrameSpec(top.SplitCell!.Value, -.2, 3), plans[0].ToFrameSpecs()[0]);
        Assert.Equal(new SplitFrameSpec(bottom.SplitCell!.Value, .1, 1), plans[0].ToFrameSpecs()[1]);
        Assert.Equal(right.SplitCell, Assert.Single(plans[1].ToFrameSpecs()).Cell);
        Assert.Single(StripPlan.FromExistingFrames("b", 100, 500, [new()]));
    }

    [Fact]
    public void Detailed_detection_carries_priors_and_fallback_through_redetection()
    {
        var pixels = new ImageBuffer(100, 200);
        var plan = Assert.Single(StripPlan.Detect("blank", pixels));
        Assert.True(plan.IsFallback);
        var updated = Assert.Single(plan.ReDetect(pixels, new(StripFormatPreset.Film120_6x6, EstimateTilt: true)));
        Assert.True(updated.EstimateTilt);
        Assert.Equal(StripFormatPreset.Film120_6x6, updated.Format);
        Assert.Single(updated.FrameQuarterTurns);
        Assert.False(updated.UsedDpFallback);
    }
}
