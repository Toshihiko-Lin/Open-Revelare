using BitMiracle.LibTiff.Classic;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Interop;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Split preview rendering")]
public sealed class StripWorkbenchTests
{
    [Fact]
    public void Apply_layout_respects_orientation_skip_and_aspect_tolerance()
    {
        using var scope = TestSkiaScope.Enter();
        using var bitmap = BitmapConvert.ToBitmap(new ImageBuffer(200, 100));
        using var compatible = BitmapConvert.ToBitmap(new ImageBuffer(240, 100));
        using var wide = BitmapConvert.ToBitmap(new ImageBuffer(241, 100));
        var plans = Enumerable.Range(0, 5).Select(i => StripPlan.FromRects($"{i}", i == 4, [], 0, 1)).ToList();
        foreach (var p in plans) p.Preview = bitmap;
        plans[1].Preview = compatible;
        plans[2].Preview = wide;
        plans[3].Skipped = true;
        plans[0].SetFrameCount(3);
        plans[0].RotateFrameQuarterTurns(2, 1);
        Assert.Equal(1, StripWorkbenchActions.ApplyLayout(plans[0], plans));
        Assert.Equal(plans[0].ToFrameSpecs(), plans[1].ToFrameSpecs());
        Assert.All(plans.Skip(2), p => Assert.Single(p.ToFrameSpecs()));
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(1, 2.3, false)]
    [InlineData(2, -1.5, true)]
    [InlineData(3, 0, true)]
    public void Raw_and_tiff_exports_match_whole_grid_geometry_and_never_overwrite(int turns, double tilt, bool raw)
    {
        var dir = Directory.CreateDirectory(Path.Combine(TestDataIsolation.Root, Guid.NewGuid().ToString("N")));
        string path = Path.Combine(dir.FullName, raw ? "scan.dng" : "scan.tif");
        using var engine = new LittleCmsEngine();
        var source = new StripSource(ColorPipelineVersion.ManagedV2, engine, TiffInputAssumption.Linear);
        if (raw) CfaDngFixture.WriteBayerDng(path, 384, 256, textured: true);
        else
        {
            var pixels = new ImageBuffer(384, 256);
            for (int i = 0; i < pixels.Data.Length; i++) pixels.Data[i] = (i % 97) / 96f;
            TiffIO.ExportTiff16(pixels, path, TiffIO.CompressionMode.Lzw);
        }
        var plan = StripPlan.FromRects(path, false, [new(.5, .25, .25, .5)], 0, 1);
        plan.TiltAngle = tilt;
        plan.ApplyOrientationToAllFrames(turns);
        var skipped = StripPlan.FromRects(path, false, [], 0, 1);
        skipped.Skipped = true;
        var job = Assert.Single(StripSubframeExporter.Jobs([plan, skipped]));
        string first = Path.Combine(dir.FullName, "scan_01.tiff");
        File.WriteAllText(first, "preserve");
        string file = StripSubframeExporter.Write(source, dir.FullName, job);
        Assert.Equal("preserve", File.ReadAllText(first));
        Assert.Equal("scan_01_2.tiff", Path.GetFileName(file));
        using var tif = TiffIO.OpenInput(file)!;
        Assert.Equal(16, tif.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt());
        Assert.False(TiffIO.IsCompressed(file));
        var full = ImageIo.LoadWorking(path, source.Version, engine, source.Assumption).Pixels;
        var expected = Geometry.ApplyOrientation(Geometry.ApplyCrop(
            Geometry.ApplyRotation(full, tilt), job.Spec.Cell), turns, false, false);
        var actual = TiffIO.LoadTiff(file, inputIsSrgb: false);
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        Assert.True(expected.Data.Zip(actual.Data).All(pair => Math.Abs(pair.First - pair.Second) <= 1.1 / 65535));
    }

    [Fact]
    public void Raw_warm_up_and_foreground_sibling_share_one_native_decode()
    {
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.dng");
        using var engine = new LittleCmsEngine();
        CfaDngFixture.WriteBayerDng(path, 384, 256, textured: true);
        const ColorPipelineVersion version = ColorPipelineVersion.ManagedV2;
        const TiffInputAssumption linear = TiffInputAssumption.Linear;
        try
        {
            var batch = ImageIo.LoadWorkingPreviewBatch(path, [(0, 0, .25, 1), (.25, 0, .25, 1)],
                96, version, engine, linear);
            var afterBatch = RawDecode.SourceCacheStatistics();
            var next = ImageIo.LoadWorkingPreviewRegion(path, (.5, 0, .25, 1), 96, version, engine, linear);
            Assert.Equal(batch[0].SourceWidth, next.SourceWidth);
            // A native decode will hit or miss the independent LibRaw source-byte cache.
            if (!PhysicalMemory.TryGetAvailableBytes(out long free)
                || free > OpenRevelare.Application.RuntimeMemoryCoordinator.Shared.Limits.DecodeReserveBytes + (256L << 20))
                Assert.Equal(afterBatch, RawDecode.SourceCacheStatistics());
            ImageIo.ClearParentDecode();
            var fresh = ImageIo.LoadWorkingPreviewRegion(path, (.5, 0, .25, 1), 96, version, engine, linear);
            if (RawDecode.EffectiveSourceCacheCapacity > 0)
                Assert.NotEqual(afterBatch, RawDecode.SourceCacheStatistics());
            Assert.Equal(fresh.Preview.Pixels.Data, next.Preview.Pixels.Data);
        }
        finally { ImageIo.ClearParentDecode(); File.Delete(path); }
    }

    [Fact]
    public void Tiff_writer_crosses_aligned_bands_and_keeps_the_partial_last_strip()
    {
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.tiff");
        const int width = 4000, height = 2101;
        int boundary = 0;
        try
        {
            TiffIO.ExportTiff16(path, width, height, (start, rows) =>
            {
                if (start == 0) boundary = rows;
                var pixels = new ImageBuffer(width, rows);
                if (start > 0) Array.Fill(pixels.Data, 1f);
                return RawDecode.AdmitRawWorking(pixels, path, "test", RawDecode.FbddMode.Off, "band");
            });
            Assert.InRange(boundary, 1, 2000);
            var edge = TiffIO.LoadTiffRegionExact(path, false, (width - 1, boundary - 1, 1, height - boundary + 1));
            Assert.Equal(new float[3], edge.Data[..3]);
            Assert.All(edge.Data[3..], sample => Assert.Equal(1f, sample));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Export_reports_which_source_failed_and_leaves_no_partial_file()
    {
        var dir = Directory.CreateDirectory(Path.Combine(TestDataIsolation.Root, Guid.NewGuid().ToString("N")));
        using var engine = new LittleCmsEngine();
        var source = new StripSource(ColorPipelineVersion.ManagedV2, engine, TiffInputAssumption.Linear);
        var error = Assert.Throws<IOException>(() => StripSubframeExporter.Write(source, dir.FullName,
            new(Path.Combine(dir.FullName, "missing.tif"), new((0, 0, 1, 1)), 3)));
        Assert.Contains("missing_03.tiff", error.Message);
        Assert.Empty(dir.GetFiles());
    }

    [Fact]
    public void Rotated_bands_use_the_same_centre_and_read_a_fraction_of_the_source()
    {
        var pixels = new ImageBuffer(640, 480);
        for (int i = 0; i < pixels.Data.Length; i++) pixels.Data[i] = (i % 103) / 102f;
        var p = new FrameParams { Rotation = 2.1, QuarterTurns = 1, CropRect = (.1, .25, .8, .5) };
        var expected = Geometry.ApplyCrop(Geometry.ApplyRotation(
            Geometry.ApplyOrientation(pixels, 1, false, false), p.Rotation), p.CropRect.Value);
        for (int y = 0; y < expected.Height; y += 64)
        {
            var band = RegionRender.ReadGeometryRows(640, 480, p, y, 64, rect =>
            {
                Assert.True(rect.W * rect.H < .2);
                return RawDecode.AdmitRawWorking(Geometry.ApplyCrop(pixels, rect), "test", "test",
                    RawDecode.FbddMode.Off, "test");
            });
            Assert.Equal(expected.Data.AsSpan(y * expected.Width * 3, band.Pixels.Data.Length).ToArray(), band.Pixels.Data);
        }
    }
}
