using OpenRevelare.Application;
using OpenRevelare.Core;
using Xunit;
using Cell = (double X, double Y, double W, double H);

namespace OpenRevelare.Tests;

public sealed class StripReconcilerTests
{
    private static readonly Cell Left = (0, 0, .5, 1), Right = (.5, 0, .5, 1);
    private static FrameParams Edited(Cell cell, double exposure = 2) => new()
    {
        SplitCell = cell, CropRect = (cell.X + .05, .2, .3, .6), ExposureEv = exposure,
        DMaxPerChannel = [3, 2, 1], CurvePointsM = [(.4, .3)], Monochrome = true,
        AutoCropReviewReason = "review", AutoCropRecovery = new(false, 0, 0, 1, 1, 0),
        PrintLut = "film.cube", DistortionK1 = .1, DustEnabled = true,
        DustSpots = [new(.8, .9, .01, Mode: DustSpotMode.Clone, SourceX: .9, SourceY: .2,
            Feather: .6, Opacity: .8, Path: [(.8, .9), (.2, .3)])],
        AutomaticDustMask = new DustMask(100, 100, cell, [new(1, 4, 8)]),
    };

    [Fact]
    public void Exact_match_is_reserved_and_keeps_every_edit_detached()
    {
        var old = Edited(Left);
        var result = StripReconciler.Reconcile([old],
            [new((.1, 0, .5, 1)), new((.00001, 0, .5, 1), .00001)], .15);
        Assert.Equal(0, result[0].ExposureEv);
        var copy = result[1];
        Assert.Equal(old.CropRect, copy.CropRect);
        Assert.Equal(Left, copy.SplitCell);
        Assert.Equal(old.AutoCropRecovery, copy.AutoCropRecovery);
        Assert.Equal("review", copy.AutoCropReviewReason);
        Assert.Same(old.AutomaticDustMask, copy.AutomaticDustMask);
        Assert.NotSame(old.DustSpots[0].Path, copy.DustSpots[0].Path);
        Assert.NotSame(old.DMaxPerChannel, copy.DMaxPerChannel);
        Assert.NotSame(old.CurvePointsM, copy.CurvePointsM);
        Assert.Equal(old.PrintLut, copy.PrintLut);
        Assert.Equal(2, copy.ExposureEv);
    }

    [Fact]
    public void Changed_cell_keeps_grade_and_repairs_touching_margin_including_polyline_vertices()
    {
        var old = Edited(Left);
        old.DustSpots.AddRange([new(.42, .5, .01), new(.45, .5, .02),
            new(.8, .7, .01, Path: [(.9, .9), (.6, .8)])]);
        var spec = new SplitFrameSpec((0, 0, .4, 1), 1.25, 3);
        var p = Assert.Single(StripReconciler.Reconcile([old], [spec], .1));
        Assert.Equal(spec.Cell, p.SplitCell);
        Assert.Equal(spec.Cell, p.CropRect);
        Assert.Equal((1.25, 3), (p.Rotation, p.QuarterTurns));
        Assert.True(p.Monochrome && p.IsSplitFrame);
        Assert.Equal(2, p.ExposureEv);
        Assert.Equal(.1, p.DistortionK1);
        Assert.Equal(old.CurvePointsM, p.CurvePointsM);
        Assert.Equal(old.PrintLut, p.PrintLut);
        Assert.Null(p.AutoCropRecovery);
        Assert.Empty(p.AutoCropReviewReason);
        Assert.Same(old.AutomaticDustMask, p.AutomaticDustMask);
        Assert.Equal(2, p.DustSpots.Count);
        var spot = p.DustSpots[0];
        Assert.Equal(DustSpotMode.Clone, spot.Mode);
        Assert.Equal((.9, .2), (spot.SourceX!.Value, spot.SourceY!.Value));
        Assert.Equal((.6, .8), (spot.Feather, spot.Opacity));
        Assert.Equal(old.DustSpots[0].Path, spot.Path);
        Assert.Equal(4, old.DustSpots.Count);
    }

    [Fact]
    public void Best_overlap_wins_once_and_new_cell_gets_only_roll_defaults()
    {
        var old = Edited(Left);
        var result = StripReconciler.Reconcile([old, Edited(Right, 3)],
            [new((0, 0, .15, 1)), new((.15, 0, .39, 1)), new((.54, 0, .46, 1))], 0);
        Assert.Equal(new[] { 0d, 2, 3 }, result.Select(p => p.ExposureEv));
        Assert.Null(result[1].AutomaticDustMask);
        Assert.Empty(result[0].DustSpots);
        Assert.Empty(result[0].CurvePointsM);
        Assert.Null(result[0].AutomaticDustMask);
        Assert.Null(result[0].AutoCropRecovery);
        Assert.Equal(old.DMaxPerChannel, result[0].DMaxPerChannel);
        Assert.True(result[0].Monochrome);
        Assert.Equal(2, Assert.Single(StripReconciler.Reconcile([old, Edited(Right, 3)],
            [new((0, 0, 1, 1))], 0)).ExposureEv);
        Assert.Equal(0, Assert.Single(StripReconciler.Reconcile([old], [new((0, 0, .05, 1))], 0)).ExposureEv);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    public void Geometry_only_change_resets_inner_crop(double rotation, int turns)
    {
        var p = Assert.Single(StripReconciler.Reconcile([Edited(Left)], [new(Left, rotation, turns)], 0));
        Assert.Equal(Left, p.CropRect);
        Assert.Equal(2, p.ExposureEv);
        Assert.Null(p.AutoCropRecovery);
    }

    [Fact]
    public void Restore_uses_real_grade_and_discards_only_partial_masks()
    {
        var old = Edited(Left);
        var p = StripReconciler.RestoreWholeFrame([old, Edited(Right, 3)]);
        Assert.False(p.IsSplitFrame);
        Assert.Null(p.CropRect);
        Assert.Null(p.SplitCell);
        Assert.Null(p.AutomaticDustMask);
        Assert.Equal(2, p.ExposureEv);
        Assert.Equal(old.DMaxPerChannel, p.DMaxPerChannel);
        Assert.True(old.IsSplitFrame);
        old.AutomaticDustMask = new DustMask(64, 64, (0, 0, 1, 1), [new(0, 1, 3)]);
        Assert.Same(old.AutomaticDustMask, StripReconciler.RestoreWholeFrame([old]).AutomaticDustMask);
    }
}
