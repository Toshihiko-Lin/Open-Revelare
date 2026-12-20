using OpenRevelare.Core;
using OpenRevelare.ColorManagement;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using System.Reflection;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class LibRawRuntimeTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task Reopened_half_frame_project_previews_both_parent_and_copy_at_the_saved_crop(
        int quarterTurns, bool flipV)
    {
        string path = Path.Combine(TestDataIsolation.Root, $"reopen-half-frame-{Guid.NewGuid():N}.dng");
        string projectPath = Path.ChangeExtension(path, ".ncproj");
        try
        {
            WriteBayerDng(path, textured: true);
            var frames = new List<Project.Frame>();
            foreach (double x in new[] { 0.0, 0.5 })
            {
                var crop = (X: x, Y: 0.0, W: 0.5, H: 1.0);
                for (int i = 0; i < quarterTurns; i++) crop = MainViewModel.RotateCropCw(crop);
                if (flipV) crop = MainViewModel.FlipCropV(crop);
                frames.Add(new Project.Frame
                {
                    SourcePath = path, IsVirtual = x > 0,
                    Params = new FrameParams { CropRect = crop, QuarterTurns = quarterTurns, FlipV = flipV },
                });
            }
            Project.Save(projectPath, new Project.Data { Meta = new() { InputType = "raw" }, Frames = frames });
            var (whole, _, _) = ImageIo.LoadPreview(path, 1000);
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            // A fresh view model each time exercises closing and reopening, not just switching.
            for (int reopen = 0; reopen < 2; reopen++)
            {
                using var vm = new MainViewModel { SplitMargin = 0 };
                await vm.OpenProjectAsync(projectPath);
                // Skip outgoing thumbnail publication: this test runs the real decode/load path
                // without starting an Avalonia window or changing the saved parameters.
                typeof(MainViewModel).GetField("_restoring", flags)!.SetValue(vm, true);
                foreach (var frame in vm.Frames)
                {
                    for (int i = 0; i < 400 && vm.IsBusy; i++) await Task.Delay(25);
                    Assert.False(vm.IsBusy);
                    vm.CurrentFrame = frame;
                    for (int i = 0; i < 400 && vm.IsBusy; i++) await Task.Delay(25);
                    Assert.False(vm.IsBusy);
                    Assert.True(vm.HasImage, vm.StatusText);
                    var preview = (WorkingFrame)typeof(MainViewModel).GetField("_previewWorking", flags)!.GetValue(vm)!;
                    var parameters = (FrameParams)typeof(MainViewModel).GetMethod("ForPreview", flags)!
                        .Invoke(vm, new object[] { vm.RenderParamsForTest() })!;
                    var actual = Geometry.ApplyCrop(
                        Geometry.ApplyOrientation(preview.Pixels, parameters.QuarterTurns, parameters.FlipH, parameters.FlipV),
                        parameters.CropRect!.Value);
                    var expected = Geometry.ApplyCrop(
                        Geometry.ApplyOrientation(whole, quarterTurns, false, flipV), frame.Params.CropRect!.Value);
                    Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
                    Assert.Equal(expected.Data, actual.Data);
                }
            }
        }
        finally { File.Delete(projectPath); File.Delete(path); }
    }

    [Theory]
    [InlineData(0.0, 0.0, 0.5, 1.0, 1000)]
    [InlineData(0.5, 0.0, 0.5, 1.0, 1000)]
    [InlineData(0.5, 0.0, 0.5, 1.0, 24)]
    [InlineData(0.25, 0.25, 0.5, 0.5, 24)]
    [InlineData(0.0, 0.0, 1.0, 1.0, 24)]
    public void Raw_region_previews_return_the_requested_pixels_and_region_dimensions(
        double x, double y, double w, double h, int maxEdge)
    {
        string path = Path.Combine(TestDataIsolation.Root, $"split-preview-{Guid.NewGuid():N}.dng");
        try
        {
            WriteBayerDng(path, textured: true);
            var rect = (X: x, Y: y, W: w, H: h);
            var (whole, width, height) = ImageIo.LoadPreview(path, 1000);
            ImageBuffer expected = Resample.Box(Geometry.ApplyCrop(whole, rect), maxEdge);
            var (legacy, legacyWidth, legacyHeight) = ImageIo.LoadPreviewRegion(path, rect, maxEdge);
            using var cmm = new LittleCmsEngine();
            var (typed, typedWidth, typedHeight) = ImageIo.LoadWorkingPreviewRegion(
                path, rect, maxEdge, ColorPipelineVersion.ManagedV2, cmm, TiffInputAssumption.Linear);

            var expectedSource = ((int)Math.Round((x + w) * width) - (int)Math.Round(x * width),
                                  (int)Math.Round((y + h) * height) - (int)Math.Round(y * height));
            Assert.Equal(expectedSource, (legacyWidth, legacyHeight));
            Assert.Equal(expectedSource, (typedWidth, typedHeight));
            Assert.Equal((expected.Width, expected.Height), (legacy.Width, legacy.Height));
            Assert.Equal((expected.Width, expected.Height), (typed.Pixels.Width, typed.Pixels.Height));
            Assert.Equal(expected.Data, legacy.Data);
            Assert.Equal(expected.Data, typed.Pixels.Data);
        }
        finally { File.Delete(path); }
    }

    // Mandatory on every CI platform: a skipped decode must not conceal a missing/wrong DLL.
    [Fact]
    public void Loads_pinned_native_decoder() => Assert.Equal("0.22.3-Release", RawDecode.LibRawVersion);

    [Fact]
    public void Invalid_input_does_not_poison_subsequent_parallel_decodes()
    {
        string bad = Path.Combine(TestDataIsolation.Root, $"invalid-{Guid.NewGuid():N}.rw2");
        string good = Path.Combine(TestDataIsolation.Root, $"native-{Guid.NewGuid():N}.dng");
        try
        {
            File.WriteAllBytes(bad, new byte[16]);
            var source = new ImageBuffer(64, 48);
            Array.Fill(source.Data, 0.5f);
            LinearDng.Write(source, ColorSpaces.Srgb, good);
            Parallel.For(0, 12, _ =>
            {
                var error = Assert.ThrowsAny<Exception>(() => RawDecode.DecodeRaw(bad));
                Assert.Contains("LibRaw", error.Message);
                var decoded = RawDecode.DecodeRaw(good);
                Assert.Equal((64, 48), (decoded.Width, decoded.Height));
                // Process disposes its context before copying the independently owned image.
                Assert.All(decoded.Data, value => Assert.InRange(value, 0.213f, 0.215f));
            });
        }
        finally { File.Delete(bad); File.Delete(good); }
    }

    [Fact]
    public void Preview_dimensions_use_the_visible_extent_of_an_overhanging_camera_crop()
    {
        // The camera's inset is valid against the sensor, but LibRaw clips it to the visible
        // frame before halving. The patch must use the full clipped size rather than the preview size.
        var crop = new System.Drawing.Rectangle(64, 8, 9552, 6367);
        Assert.Equal((9486, 6367), RawDecode.ClampedRawFrameSize(9550, 6376, crop));
    }

    [Theory]
    [InlineData(100, 10)]
    [InlineData(10, 80)]
    [InlineData(-1, 10)]
    [InlineData(10, -1)]
    public void Invalid_inset_origin_uses_the_visible_frame(int x, int y)
    {
        Assert.Equal((100, 80),
            RawDecode.ClampedRawFrameSize(100, 80, new System.Drawing.Rectangle(x, y, 30, 40)));
    }

    [Fact]
    public void XTrans_region_reports_its_aligned_origin_and_matches_full_pixels()
    {
        string path = Path.Combine(TestDataIsolation.Root, $"xtrans-{Guid.NewGuid():N}.dng");
        try
        {
            WriteCfaDng(path, 912, 774, xTrans: true, signal: (x, y) => 5 * x + 7 * y);
            using (var raw = OpenRevelare.Core.NativeRaw.RawContext.OpenFile(path))
                Assert.Equal(9u, raw.Geometry?.Filters);
            var full = RawDecode.DecodeRaw(path);
            // The X-Trans inset origin (8, 6) rounds to (6, 6). With the
            // demosaic margin, the requested slice starts at frame pixel (77, 153).
            var region = RawDecode.DecodeRawRegion(path, RawDecode.RawBackend.LibRaw, RawDecode.FbddMode.Off,
                125, 201, 24, 20, full.Width, full.Height);
            Assert.NotNull(region);
            Assert.Equal((72, 150), (region.Value.X0, region.Value.Y0));
            AssertRegionPixels(full, region.Value, 125, 201, 24, 20);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void Rotated_bayer_preview_and_region_use_the_oriented_full_frame(ushort orientation)
    {
        string path = Path.Combine(TestDataIsolation.Root, $"rotated-{Guid.NewGuid():N}.dng");
        try
        {
            WriteCfaDng(path, 384, 256, orientation: orientation, signal: (x, y) => 11 * x + 17 * y);
            var full = RawDecode.DecodeRaw(path);
            Assert.Equal((244, 368), (full.Width, full.Height));
            var preview = RawDecode.DecodeRawDownsampled(path, RawDecode.FbddMode.Off,
                new[] { 1000 }, RawDecode.Demosaic.Preview);
            Assert.Equal((full.Width, full.Height), (preview.SourceWidth, preview.SourceHeight));
            Assert.Equal((122, 184), (preview.Previews[0].Width, preview.Previews[0].Height));
            var shared = RawDecode.DecodeRawWithPreview(path, RawDecode.RawBackend.LibRaw, RawDecode.FbddMode.Off,
                1000, (_, width, height) => Assert.Equal((full.Width, full.Height), (width, height)));
            Assert.Equal((full.Width, full.Height), (shared.SourceWidth, shared.SourceHeight));
            var region = RawDecode.DecodeRawRegion(path, RawDecode.RawBackend.LibRaw, RawDecode.FbddMode.Off,
                67, 231, 25, 18, preview.SourceWidth, preview.SourceHeight, RawDecode.Demosaic.Preview);
            Assert.NotNull(region);
            AssertRegionPixels(full, region.Value, 67, 231, 25, 18);
        }
        finally { File.Delete(path); }
    }

    private static void AssertRegionPixels(ImageBuffer full, (ImageBuffer Slice, int X0, int Y0) region,
        int x, int y, int width, int height)
    {
        var (slice, x0, y0) = region;
        Assert.True(x0 <= x && y0 <= y && x0 + slice.Width >= x + width && y0 + slice.Height >= y + height);
        for (int row = y; row < y + height; row++)
            for (int col = x; col < x + width; col++)
                for (int c = 0; c < 3; c++)
                {
                    int global = (row * full.Width + col) * 3 + c;
                    int local = ((row - y0) * slice.Width + col - x0) * 3 + c;
                    Assert.InRange(Math.Abs(full.Data[global] - slice.Data[local]), 0, 2f / 65535);
                }
    }

    [Fact]
    public void Region_matches_half_preview_white_and_brightness_with_black_offset()
    {
        string path = Path.Combine(TestDataIsolation.Root, $"half-region-white-{Guid.NewGuid():N}.dng");
        try
        {
            // A highlight outside the region makes LibRaw choose a different automatic white
            // for the full preview. Flat samples inside isolate normalization from demosaicing.
            WriteCfaDng(path, 384, 256, blackLevel: 512, signal: (x, _) => x > 320 ? 28000 : 0);
            var (previews, width, height) = RawDecode.DecodeRawDownsampled(path, RawDecode.FbddMode.Off,
                new[] { 1000 }, RawDecode.Demosaic.Preview);
            var preview = previews[0];
            Assert.Equal((width, height), (2 * preview.Width, 2 * preview.Height));
            const int X = 156, Y = 104;
            var independent = RawDecode.DecodeRawRegion(path, RawDecode.RawBackend.LibRaw, RawDecode.FbddMode.Off,
                X, Y, 24, 24, width, height);
            Assert.NotNull(independent);
            Assert.NotEqual(independent.Value.Slice.RawWhiteLevel, preview.RawWhiteLevel);
            var matching = RawDecode.DecodeRawRegion(path, RawDecode.RawBackend.LibRaw, RawDecode.FbddMode.Off,
                X, Y, 24, 24, width, height, RawDecode.Demosaic.Preview, preview.RawWhiteLevel);
            Assert.NotNull(matching);
            var (slice, x0, y0) = matching.Value;
            Assert.Equal(preview.RawWhiteLevel, slice.RawWhiteLevel);
            for (int c = 0; c < 3; c++)
            {
                float expected = preview.Data[(Y / 2 * preview.Width + X / 2) * 3 + c];
                float actual = slice.Data[((Y - y0) * slice.Width + X - x0) * 3 + c];
                Assert.InRange(Math.Abs(expected - actual), 0, 2f / 65535);
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Regional_raw_decode_uses_the_preview_white_level_when_requested()
    {
        string path = Path.Combine(TestDataIsolation.Root, $"region-white-{Guid.NewGuid():N}.dng");
        try
        {
            WriteBayerDng(path, 384, 256, textured: true, blackLevel: 100);
            var preview = RawDecode.DecodeRawDownsampled(path, RawDecode.FbddMode.Off,
                new[] { 200 }, RawDecode.Demosaic.Preview);
            Assert.True(preview.Previews[0].RawWhiteLevel > 0);

            var original = RawDecode.DecodeRawRegion(path, RawDecode.RawBackend.LibRaw, RawDecode.FbddMode.Off,
                140, 100, 80, 60, preview.SourceWidth, preview.SourceHeight)!.Value.Slice;
            // The override must affect the actual pixels, including for inputs with a black offset.
            // A smaller reference white raises the linear RAW signal before demosaicing.
            int white = original.RawWhiteLevel * 2 / 3;
            var matched = RawDecode.DecodeRawRegion(path, RawDecode.RawBackend.LibRaw, RawDecode.FbddMode.Off,
                140, 100, 80, 60, preview.SourceWidth, preview.SourceHeight, whiteLevel: white)!.Value.Slice;
            Assert.Equal(white, matched.RawWhiteLevel);
            int center = 3 * (matched.Height / 2 * matched.Width + matched.Width / 2) + 1;
            Assert.InRange(matched.Data[center] / original.Data[center], 1.48f, 1.52f);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Bayer_decode_preserves_unit_wb_crop_preview_and_unicode_metadata()
    {
        string path = Path.Combine(TestDataIsolation.Root, $"相机-é-{Guid.NewGuid():N}.dng");
        try
        {
            WriteBayerDng(path);
            // These probes use native open_file (UTF-16 on Windows, UTF-8 on Unix),
            // whereas the decode path uses a pinned input buffer.
            Assert.Equal(new[] { 2.0, 1.0, 3.0 }, RawDecode.CameraWhiteBalance(path));
            Assert.NotNull(RawDecode.CameraToSrgbMatrix(path));
            var full = RawDecode.DecodeRaw(path);
            Assert.Equal((144, 116), (full.Width, full.Height));
            int centre = (full.Height / 2 * full.Width + full.Width / 2) * 3;
            for (int c = 0; c < 3; c++)
                Assert.InRange(full.Data[centre + c], (c + 1) * 10000f / 65535f - 0.001f,
                    (c + 1) * 10000f / 65535f + 0.001f);
            var preview = RawDecode.DecodeRawDownsampled(path, RawDecode.FbddMode.Off,
                new[] { 1000 }, RawDecode.Demosaic.Preview);
            Assert.Equal((144, 116), (preview.SourceWidth, preview.SourceHeight));
            Assert.Equal((72, 58), (preview.Previews[0].Width, preview.Previews[0].Height));
            var region = RawDecode.DecodeRawRegion(path, RawDecode.RawBackend.LibRaw,
                RawDecode.FbddMode.Off, 60, 45, 8, 8, full.Width, full.Height);
            Assert.NotNull(region);
            Assert.Null(RawDecode.DecodeRawRegion(path, RawDecode.RawBackend.LibRaw,
                RawDecode.FbddMode.Off, 30, 20, 8, 8, preview.Previews[0].Width, preview.Previews[0].Height));
            var (slice, x0, y0) = region.Value;
            int local = ((45 - y0) * slice.Width + 60 - x0) * 3;
            int global = (45 * full.Width + 60) * 3;
            for (int c = 0; c < 3; c++)
                Assert.Equal(full.Data[global + c], slice.Data[local + c], 4);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(RawDecode.FbddMode.Off)]
    [InlineData(RawDecode.FbddMode.Light)]
    public void Calibration_roi_matches_full_decode_on_a_textured_sensor(RawDecode.FbddMode fbdd)
    {
        string path = Path.Combine(TestDataIsolation.Root, $"roi-{Guid.NewGuid():N}.dng");
        try
        {
            WriteBayerDng(path, width: 1024, height: 768, textured: true);
            ImageBuffer full = RawDecode.DecodeRaw(path, RawDecode.RawBackend.LibRaw, fbdd, out _);
            double[] expected = DecoupleCalibration.RoiMean(full);
            double[] actual = RawDecode.RoiMeanFull(path, RawDecode.RawBackend.LibRaw, fbdd);
            Assert.Equal(expected, actual);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(RawDecode.Demosaic.Full)]
    [InlineData(RawDecode.Demosaic.Preview)]
    public void Several_raw_preview_sizes_match_independent_decodes_and_remain_independent_buffers(RawDecode.Demosaic demosaic)
    {
        string path = Path.Combine(TestDataIsolation.Root, $"multi-preview-{Guid.NewGuid():N}.dng");
        try
        {
            WriteBayerDng(path, width: 1024, height: 768, textured: true);
            int[] edges = { 340, 170, 340, 1024 };
            var actual = RawDecode.DecodeRawDownsampled(path, RawDecode.FbddMode.Off, edges, demosaic);
            for (int k = 0; k < edges.Length; k++)
            {
                var expected = RawDecode.DecodeRawDownsampled(path, RawDecode.FbddMode.Off, new[] { edges[k] }, demosaic);
                Assert.Equal((expected.SourceWidth, expected.SourceHeight), (actual.SourceWidth, actual.SourceHeight));
                Assert.Equal(expected.Previews[0].Data, actual.Previews[k].Data);
                Assert.Equal(expected.Previews[0].SourceQuantisationStep, actual.Previews[k].SourceQuantisationStep);
            }
            Assert.NotSame(actual.Previews[0].Data, actual.Previews[2].Data);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(RawDecode.FbddMode.Off)]
    [InlineData(RawDecode.FbddMode.Light)]
    public void Raw_crop_batch_matches_independent_decodes_with_whole_frame_and_duplicates(RawDecode.FbddMode fbdd)
    {
        string path = Path.Combine(TestDataIsolation.Root, $"batch-preview-{Guid.NewGuid():N}.dng");
        try
        {
            WriteBayerDng(path, width: 1024, height: 768, textured: true);
            (double X, double Y, double W, double H)?[] rects =
                { null, (0.123, 0.237, 0.51, 0.62), (0.5, 0, 0.5, 1), (0.123, 0.237, 0.51, 0.62) };
            var actual = RawDecode.DecodeRawPreviewBatch(path, RawDecode.RawBackend.LibRaw, fbdd, rects, 170);
            for (int i = 0; i < rects.Length; i++)
            {
                var expected = rects[i] is { } rect
                    ? RawDecode.DecodeRawRegionDownsampled(path, RawDecode.RawBackend.LibRaw, fbdd, rect, 170)
                    : Whole();
                Assert.Equal((expected.SourceWidth, expected.SourceHeight), (actual[i].SourceWidth, actual[i].SourceHeight));
                Assert.Equal((expected.Preview.Width, expected.Preview.Height), (actual[i].Preview.Width, actual[i].Preview.Height));
                Assert.Equal(expected.Preview.Data, actual[i].Preview.Data);
                Assert.Equal(expected.Preview.SourceQuantisationStep, actual[i].Preview.SourceQuantisationStep);
            }
            Assert.NotSame(actual[1].Preview.Data, actual[3].Preview.Data);

            (ImageBuffer Preview, int SourceWidth, int SourceHeight) Whole()
            {
                var full = RawDecode.DecodeRawDownsampled(path, fbdd, new[] { 170 }, RawDecode.Demosaic.Preview);
                return (full.Previews[0], full.SourceWidth, full.SourceHeight);
            }
        }
        finally { File.Delete(path); }
    }

    // Independent, minimal TIFF/DNG fixture: RGGB, constant per-channel sensor values,
    // deliberately non-unit as-shot WB, and a vendor crop smaller than the sensor.
    internal static void WriteBayerDng(string path, int width = 160, int height = 128, bool textured = false, ushort blackLevel = 0)
        => WriteCfaDng(path, width, height, blackLevel, signal: textured ? (x, y) => (x * 17 + y * 29) % 1000 : null);

    private static void WriteCfaDng(string path, int width, int height, ushort blackLevel = 0,
        ushort orientation = 1, bool xTrans = false, Func<int, int, int>? signal = null)
    {
        byte[] cfa = xTrans
            ? [1, 2, 1, 1, 0, 1,
               0, 1, 0, 2, 1, 2,
               1, 2, 1, 1, 0, 1,
               1, 0, 1, 1, 2, 1,
               2, 1, 2, 0, 1, 0,
               1, 0, 1, 1, 2, 1]
            : [0, 1, 1, 2];
        ushort period = xTrans ? (ushort)6 : (ushort)2;
        byte[] Shorts(params ushort[] values) => values.SelectMany(BitConverter.GetBytes).ToArray();
        byte[] Longs(params uint[] values) => values.SelectMany(BitConverter.GetBytes).ToArray();
        var entries = new List<(ushort Tag, ushort Type, uint Count, byte[] Data)>
        {
            (256, 4, 1, Longs((uint)width)), (257, 4, 1, Longs((uint)height)),
            (258, 3, 1, Shorts(16)), (259, 3, 1, Shorts(1)),
            (262, 3, 1, Shorts(32803)),
            (271, 2, 10, System.Text.Encoding.ASCII.GetBytes("Synthetic\0")),
            (272, 2, 6, System.Text.Encoding.ASCII.GetBytes("Bayer\0")),
            (273, 4, 1, Longs(0)), (274, 3, 1, Shorts(orientation)), (277, 3, 1, Shorts(1)),
            (278, 4, 1, Longs((uint)height)), (279, 4, 1, Longs((uint)(width * height * 2))),
            (284, 3, 1, Shorts(1)), (33421, 3, 2, Shorts(period, period)),
            (33422, 1, (uint)cfa.Length, cfa),
            (50706, 1, 4, new byte[] { 1, 4, 0, 0 }),
            (50713, 3, 2, Shorts(1, 1)), (50714, 5, 1, Longs(blackLevel, 1)),
            (50717, 4, 1, Longs(65535)),
            (50719, 4, 2, Longs(8, 6)), (50720, 4, 2, Longs((uint)(width - 16), (uint)(height - 12))),
            (50721, 10, 9, Longs(1,1, 0,1, 0,1, 0,1, 1,1, 0,1, 0,1, 0,1, 1,1)),
            (50728, 5, 3, Longs(1,2, 1,1, 1,3)),
            (50778, 3, 1, Shorts(21)),
        };
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(new byte[] { (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0 });
        writer.Write((ushort)entries.Count);
        int extra = 8 + 2 + entries.Count * 12 + 4;
        int pixels = extra + entries.Where(e => e.Data.Length > 4).Sum(e => e.Data.Length);
        foreach (var (tag, type, count, data) in entries)
        {
            writer.Write(tag); writer.Write(type); writer.Write(count);
            if (tag == 273) writer.Write((uint)pixels);
            else if (data.Length <= 4) { writer.Write(data); writer.Write(new byte[4 - data.Length]); }
            else { writer.Write((uint)extra); extra += data.Length; }
        }
        writer.Write(0u);
        foreach (var e in entries.Where(e => e.Data.Length > 4)) writer.Write(e.Data);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                writer.Write((ushort)((cfa[y % period * period + x % period] + 1) * 10000
                    + (signal?.Invoke(x, y) ?? 0) + blackLevel));
        File.WriteAllBytes(path, stream.ToArray());
    }
}
