using System.Text.Json.Nodes;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class ManualDustTests
{
    [Fact]
    public void Default_rows_stay_legacy_and_extended_rows_round_trip_independently()
    {
        var points = new[] { (.2, .3), (.4, .5) };
        DustSpot legacy = new(.2, .3, .01, true, .75);
        var stroke = legacy with { Mode = DustSpotMode.Clone, SourceX = .7, SourceY = .9,
            Feather = .4, Opacity = .6, Path = points };
        var p = new FrameParams { DustEnabled = true, DustSpots = [legacy, stroke, legacy with { Opacity = .5 }] };
        var clone = p.Clone();
        points[0] = (0, 0);
        Assert.Equal((.2, .3), clone.DustSpots[1].Path![0]);
        var data = new Project.Data();
        data.Frames.Add(new Project.Frame { SourcePath = "frame.tif", Params = clone });
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.ncproj");
        try
        {
            Project.Save(path, data);
            var root = JsonNode.Parse(File.ReadAllText(path))!;
            var rows = root["frames"]![0]!["dust_spots"]!.AsArray();
            Assert.Equal("[0.2,0.3,0.01,true,0.75]", rows[0]!.ToJsonString());
            Assert.Equal(6, rows[1]![5]!.AsObject().Count);
            Assert.Equal("clone", rows[1]![5]!["mode"]!.GetValue<string>());
            Assert.Equal("opacity", Assert.Single(rows[2]![5]!.AsObject()).Key);
            var loaded = Project.Load(path).Frames[0].Params.DustSpots;
            Assert.Equal(legacy, loaded[0]);
            Assert.Equal(stroke with { Path = null }, loaded[1] with { Path = null });
            Assert.Equal(clone.DustSpots[1].Path!.ToArray(), loaded[1].Path!.ToArray());
            rows[1]![5] = new JsonObject { ["sx"] = "broken", ["sy"] = .2, ["mode"] = 7,
                ["path"] = new JsonArray(null, new JsonArray(1, 2)), ["feather"] = false, ["opacity"] = .6 };
            rows.Add(new JsonArray(.1, .2, .01));
            File.WriteAllText(path, root.ToJsonString());
            loaded = Project.Load(path).Frames[0].Params.DustSpots;
            Assert.Equal(legacy with { Opacity = .6 }, loaded[1]);
            Assert.Equal(new DustSpot(.1, .2, .01), loaded[^1]);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Clamping_drops_invalid_samples_and_short_paths()
    {
        var spot = new DustSpot(-1, 2, 3, Confidence: -1, SourceX: double.NaN, SourceY: 2,
            Feather: double.PositiveInfinity, Opacity: -.1, Path: [(1, 2), (double.NaN, 0), (-1, .2)]).Clamped();
        Assert.Equal(new DustSpot(0, 1, .08, Confidence: 0, SourceY: 1, Opacity: .05), spot with { Path = null });
        Assert.Equal(new[] { (1d, 1d), (0d, .2) }, spot.Path!.ToArray());
        Assert.Null((spot with { Path = [(.1, .1)] }).Clamped().Path);
    }

    [Theory]
    [InlineData(DustSpotMode.Clone, 1, .8)]
    [InlineData(DustSpotMode.Clone, .5, .4)]
    [InlineData(DustSpotMode.Heal, 1, .4)]
    public void Manual_source_keeps_texture_and_only_heal_levels_colour(DustSpotMode mode, double opacity, double expected)
    {
        var image = new ImageBuffer(128, 128);
        for (int i = 0; i < image.PixelCount; i++)
            image.Data.AsSpan(3 * i, 3).Fill(i % 128 < 64 ? .3f : .7f);
        int center = (64 * 128 + 32) * 3;
        image.Data[center] = 0;
        image.Data[center + 64 * 3] = .8f;
        DustRemoval.Apply(image, [new(32.5 / 128, 64.5 / 128, 8d / 128, Mode: mode,
            SourceX: 96.5 / 128, SourceY: 64.5 / 128, Feather: .5, Opacity: opacity)]);
        Assert.Equal(expected, image.Data[center], 5);
        double edge = mode == DustSpotMode.Heal ? .3 : .3 + .4 * opacity * .5;
        Assert.Equal(edge, image.Data[center + 6 * 3], 5);
    }

    [Fact]
    public void Automatic_scratch_uses_clean_normal_and_covers_the_whole_segment()
    {
        var image = new ImageBuffer(200, 120);
        Array.Fill(image.Data, .65f);
        for (int x = 40; x <= 160; x++) image.Data[(60 * 200 + x) * 3] = 0;
        DustSpot stroke = new(.1, .1, 5d / 120, Path: [(40.5 / 200, 60.5 / 120), (160.5 / 200, 60.5 / 120)]);
        var mask = DustRemoval.MakeMask(200, 120, [stroke]);
        DustRemoval.Apply(image, [stroke]);
        for (int x = 40; x <= 160; x++)
        {
            Assert.True(mask[60 * 200 + x]);
            Assert.False(mask[66 * 200 + x]);
            Assert.Equal(.65f, image.Data[(60 * 200 + x) * 3], 5);
        }
    }

    [Theory]
    [InlineData(DustSpotMode.Clone)]
    [InlineData(DustSpotMode.Heal)]
    public void Bent_stroke_and_overlapping_disc_match_a_nonzero_offset_slice(DustSpotMode mode)
    {
        const int w = 800, h = 600;
        var image = new ImageBuffer(w, h);
        for (int i = 0; i < image.Data.Length; i++) image.Data[i] = (i * 37 % 113) / 113f;
        DustSpot stroke = new(.1, .2, .01, Mode: mode, SourceX: 480.5 / w, SourceY: 270.5 / h,
            Path: [(350.5 / w, 300.5 / h), (390.5 / w, 280.5 / h), (410.5 / w, 300.5 / h)]);
        DustSpot[] spots = [stroke, new(390.5 / w, 280.5 / h, .01, Opacity: .7)];
        int halo = DustRemoval.RequiredHalo(spots, w, h);
        Assert.InRange(halo, 143, 260);
        int ox = 345 - halo, oy = 275 - halo;
        var slice = new ImageBuffer(70 + 2 * halo, 31 + 2 * halo);
        for (int y = 0; y < slice.Height; y++)
            Array.Copy(image.Data, ((y + oy) * w + ox) * 3, slice.Data, y * slice.Width * 3, slice.Width * 3);
        float exemplar = image.Data[(270 * w + 480) * 3];
        DustRemoval.Apply(image, spots);
        DustRemoval.Apply(slice, spots, w, h, ox, oy);
        if (mode == DustSpotMode.Clone) Assert.Equal(exemplar, image.Data[(300 * w + 350) * 3]);
        for (int y = 275; y < 306; y++)
            Assert.True(image.Data.AsSpan((y * w + 345) * 3, 210).SequenceEqual(
                slice.Data.AsSpan(((y - oy) * slice.Width + halo) * 3, 210)));
    }

    [Fact]
    public void Remote_donor_expands_only_the_affected_zoom_region()
    {
        const int w = 640, h = 480;
        var source = new ImageBuffer(w, h);
        for (int i = 0; i < source.Data.Length; i++) source.Data[i] = .1f + (i % 97) / 150f;
        var p = new FrameParams { OutputIntent = OutputIntent.None, DustEnabled = true,
            DustSpots = [new(.2, .5, .02, Mode: DustSpotMode.Clone, SourceX: .85, SourceY: .5,
                Path: [(.2, .5), (.27, .55)])] };
        var far = RegionRender.RequiredSourceBounds(w, h, p, new(.6, .1, .1, .1));
        Assert.True(far.X1 - far.X0 < 100);
        var roi = new RegionRender.Roi(.18, .48, .08, .08);
        var bounds = RegionRender.RequiredSourceBounds(w, h, p, roi);
        Assert.True(bounds.X1 > .92 * w && bounds.Y1 - bounds.Y0 < 120);
        var region = RegionRender.Render(source, p, roi);
        var r = region.Realised;
        var expected = Geometry.ApplyCrop(Pipeline.ProcessFrame(source, p), (r.X, r.Y, r.W, r.H));
        Assert.Equal(expected.Data, region.Image.Data);
    }

    [Fact]
    public void Visualize_increases_faint_detail_without_modifying_the_positive()
    {
        var image = new ImageBuffer(40, 30);
        Array.Fill(image.Data, .5f);
        int i = (15 * 40 + 20) * 3;
        image.Data.AsSpan(i, 3).Fill(.48f);
        var low = DustVisualize.Render(image, 0);
        var mid = DustVisualize.Render(image);
        var high = DustVisualize.Render(image, 1);
        Assert.Equal(.48f, image.Data[i]);
        Assert.True(low.Data[i] < mid.Data[i] && mid.Data[i] < high.Data[i]);
        Assert.Equal(0f, high.Data[0]);
        Assert.Equal(1f, high.Data[i]);
        Assert.Equal(high.Data[i], high.Data[i + 2]);
    }
}
