using System.Reflection;
using Avalonia;
using Avalonia.Skia;
using BitMiracle.LibTiff.Classic;
using OpenRevelare.Application;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using Xunit;
using Rect = (double X, double Y, double W, double H);

namespace OpenRevelare.Tests;

[CollectionDefinition("Split preview rendering", DisableParallelization = true)]
public sealed class SplitPreviewRenderingCollection;

[Collection("Split preview rendering")]
public sealed class SplitCropAndDustAlignmentTests
{
    private const int StripWidth = 205, StripHeight = 97;
    private const int MarkerX = 175, MarkerY = 35;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Rect[] Cells = [(0, 0, .3125, 1), (.3125, 0, .375, 1), (.6875, 0, .3125, 1)];
    private static readonly Rect Full = (0, 0, 1, 1);

    [Fact]
    public void RawSplitRegion_trims_demosaic_padding_on_the_inset_cropped_Bayer_grid()
    {
        using var strip = new TestStrip(0);
        string path = Path.Combine(strip.DirectoryPath, "bayer.dng");
        CfaDngFixture.WriteBayerDng(path, 384, 256, textured: true, blackLevel: 512);
        using var engine = new LittleCmsEngine();
        const ColorPipelineVersion version = ColorPipelineVersion.ManagedV2;
        const TiffInputAssumption assumption = TiffInputAssumption.Linear;
        Rect requested = (209.3 / 368, 44.4 / 244, 109.4 / 368, 130.4 / 244);
        var preview = ImageIo.LoadWorkingPreviewRegion(path, requested, 512, version, engine, assumption);
        var region = ImageIo.LoadWorkingRegionFull(path, requested, version, engine, assumption);
        Assert.Equal((368, 244), (region.FullWidth, region.FullHeight));
        Assert.Equal((209d / 368, 44d / 244, 110d / 368, 131d / 244), region.ActualBounds);
        var pixels = region.Working.Pixels;
        Assert.Equal((110, 131), (pixels.Width, pixels.Height));
        Assert.Equal((pixels.Width, pixels.Height), (preview.SourceWidth, preview.SourceHeight));
        var full = ImageIo.LoadWorking(path, version, engine, assumption).Pixels;
        Assert.Equal(full.RawWhiteLevel, pixels.RawWhiteLevel);
        Assert.Equal(full.SourceQuantisationStep, pixels.SourceQuantisationStep);
        Assert.Equal(Geometry.ApplyCrop(full, requested).Data, pixels.Data);
    }

    [Fact]
    public async Task RawSplitRegion_straightens_about_the_same_cell_in_preview_single_and_batch_and_writes_local_detector_input()
    {
        using var strip = new TestStrip(0);
        string path = Path.Combine(strip.DirectoryPath, "strip.dng");
        // A camera-matrix linear RAW has no Bayer reduction, so the preview and export
        // can be compared at every pixel, including the rotated edges of the marker.
        var image = new ImageBuffer(384, 256);
        Array.Fill(image.Data, .45f);
        for (int y = 87; y < 97; y++)
        for (int x = 294; x < 304; x++)
            image.Data[(y * image.Width + x) * 3] = .95f;
        LinearDng.Write(image, ColorSpaces.Srgb, path);
        Assert.True(RawDecode.IsRawExtension(path));
        Rect box = (219.3 / 384, 47.3 / 256, 122.4 / 384, 144.4 / 256);
        await strip.LoadSource(path, [(0, 0, .4, 1), box]);
        var vm = strip.Vm;
        vm.IsPositiveFilm = true;
        vm.Rotation = 13;
        await vm.ScheduledRenderTask.WaitAsync(TimeSpan.FromSeconds(10));
        var preview = Field<RenderedFrame>(vm, "_previewRenderedFrame").Pixels;
        Assert.Equal((123, 145), (preview.Width, preview.Height));
        Assert.True(preview.Data.Max() - preview.Data.Min() > .15f);

        string detector = Path.Combine(strip.DirectoryPath, "detector.tiff");
        Rect expected = (219d / 384, 47d / 256, 123d / 384, 145d / 256);
        async Task AssertDetectorInput()
        {
            var input = await vm.WritePureNegInputAsync(detector, CancellationToken.None);
            Assert.Equal(expected, input.Bounds);
            Assert.Equal((123, 145), (input.Width, input.Height));
            Assert.Equal((123, 145), TiffIO.ReadTiffSize(detector));
            var positive = TiffIO.LoadTiff(detector, inputIsSrgb: false);
            int marker = ((87 - 47) * 123 + 294 - 219) * 3;
            Assert.True(positive.Data[marker] > positive.Data[marker + 1] + .15f);
        }
        await AssertDetectorInput();
        await AssertDetectorInput(); // region cache hit
        Invoke<WorkingFrame>(vm, "LoadFullWorking", path, Field<ColorPipelineVersion>(vm, "_colorPipelineVersion"),
            Field<TiffInputAssumption>(vm, "_tiffInputAssumption"), null);
        await AssertDetectorInput(); // full-frame cache hit

        var options = new ExportOptions { KeepSourceExif = false };
        string single = Path.Combine(strip.DirectoryPath, "single.tif");
        await vm.ExportAsync(single, options);
        Assert.True(File.Exists(single), vm.StatusText);
        var exported = ReadEncodedTiff16(single);
        Assert.Equal((preview.Width, preview.Height), (exported.Width, exported.Height));
        Assert.InRange(preview.Data.Zip(exported.Data, (a, b) => Math.Abs(a - b)).Max(), 0, .0001f);

        await vm.ExportRollAsync(Path.Combine(strip.DirectoryPath, "batch"), options);
        Assert.NotNull(vm.LastBatchExportJob);
        var batch = vm.LastBatchExportJob.Items[^1];
        Assert.Equal(BatchExportState.Completed, batch.State);
        Assert.Equal(exported.Data, ReadEncodedTiff16(batch.OutputPath!).Data);
    }

    private static ImageBuffer ReadEncodedTiff16(string path)
    {
        using Tiff tif = TiffIO.OpenInput(path) ?? throw new IOException($"Could not open {path}.");
        int width = tif.GetField(TiffTag.IMAGEWIDTH)[0].ToInt();
        int height = tif.GetField(TiffTag.IMAGELENGTH)[0].ToInt();
        var buffer = new ImageBuffer(width, height);
        byte[] row = new byte[tif.ScanlineSize()];
        for (int y = 0; y < height; y++)
        {
            Assert.True(tif.ReadScanline(row, y));
            int dst = y * width * 3;
            for (int x = 0; x < width * 3; x++)
                buffer.Data[dst + x] = BitConverter.ToUInt16(row, x * 2) / 65535f;
        }
        return buffer;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(.15)]
    public async Task Tight_split_crop_preserves_the_cell_and_restores_both_axes(double margin)
    {
        using var strip = new TestStrip(margin);
        MainViewModel vm = strip.Vm;
        await strip.Load();
        Rect originalBox = PreviewBox(vm)!.Value;
        Rect originalDisplay = vm.CurrentCrop!.Value;
        string previewKey = Field<string>(vm, "_previewKey");
        var tight = (originalDisplay.X, .23, originalDisplay.W, .54);

        vm.CropEditing = true;
        Assert.Null(PreviewParams(vm).CropRect);
        vm.CommitCrop(tight);
        Assert.False(vm.CropEditing);
        AssertGeometry(vm, (Cells[^1].X, .23, Cells[^1].W, .54), tight);
        Assert.Equal(previewKey, Field<string>(vm, "_previewKey"));
        Assert.Equal(originalBox, PreviewBox(vm));
        Assert.Equal(originalBox, DesiredBox(vm));

        // Vertical handles return to the frame edges without changing the decode key.
        vm.CropEditing = true;
        vm.CommitCrop(originalDisplay);
        AssertGeometry(vm, Cells[^1], originalDisplay);
        Assert.Equal(previewKey, Field<string>(vm, "_previewKey"));
        Assert.Equal(originalBox, DesiredBox(vm));

        vm.SetCrop(tight);
        vm.CropEditing = true;
        vm.CommitCrop(Full);
        // Free aspect can now keep the whole visible box. With slack enabled, that crop
        // extends the cell and the decoder adds new slack beyond the committed edges.
        await Until(() => PreviewBox(vm) == DesiredBox(vm));
        Rect newBox = PreviewBox(vm)!.Value;
        if (margin == 0)
            Assert.Equal(originalBox, newBox);
        else
            Assert.True(newBox.X < originalBox.X);
        AssertGeometry(vm, originalBox, ((originalBox.X - newBox.X) / newBox.W, 0, originalBox.W / newBox.W, 1));

        vm.ClearCrop();
        Assert.Null(Field<Rect?>(vm, "_previewFrameRect"));
        await Until(() => PreviewBox(vm) is null);
        Assert.Null(vm.CurrentCrop);
        Assert.Null(PreviewParams(vm).CropRect);
    }

    [Fact]
    public async Task Rapid_manual_strokes_and_deletion_get_independent_undo_steps()
    {
        using var strip = new TestStrip(0);
        await strip.Load();
        var vm = strip.Vm;
        var tool = new ManualDustController { Mode = DustSpotMode.Clone };
        tool.SetSize(vm.DustSourceSize);
        tool.PickSource((.9, .4));
        tool.BeginStroke((.8, .5), .01);
        tool.AppendStrokePoint((.85, .55));
        vm.EditManualDust(tool, tool.CompleteStroke());
        tool.BeginStroke((.85, .6), .01);
        vm.EditManualDust(tool, tool.CompleteStroke());
        tool.Select(0);
        vm.EditManualDust(tool, null, delete: true);
        Assert.Null(Assert.Single(vm.ManualSpots).Path);
        vm.Undo();
        Assert.Equal(2, vm.DustSpotCount);
        vm.Undo();
        Assert.NotNull(Assert.Single(vm.ManualSpots).Path);
        vm.Undo();
        Assert.Empty(vm.ManualSpots);
        vm.Redo();
        Assert.Equal(.9, Assert.Single(vm.ManualSpots).SourceX);
        await vm.ScheduledRenderTask.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Undo_and_redo_sync_crop_geometry_with_and_without_a_region_reload()
    {
        using var strip = new TestStrip(.15);
        MainViewModel vm = strip.Vm;
        await strip.Load();
        Rect box = PreviewBox(vm)!.Value;
        Rect display = vm.CurrentCrop!.Value;
        var tight = (display.X, .2, display.W, .6);

        vm.SetCrop(tight);
        vm.Undo();
        AssertGeometry(vm, Cells[^1], display);
        Assert.Equal(box, PreviewBox(vm));
        vm.Redo();
        AssertGeometry(vm, (Cells[^1].X, .2, Cells[^1].W, .6), tight);
        Assert.Equal(box, PreviewBox(vm));

        vm.BeginInteractive(); // establish the tight crop as the last undo step
        vm.EndInteractive();
        vm.SetCrop(Full);
        vm.Undo(); // can arrive before the expanded region finishes decoding
        AssertGeometry(vm, (Cells[^1].X, .2, Cells[^1].W, .6), tight);
        vm.Redo();
        await Until(() => PreviewBox(vm) == DesiredBox(vm));
        AssertRect(box, Field<Rect?>(vm, "_cropRect"));
        Assert.True(PreviewBox(vm)!.Value.X < box.X);
        vm.Undo();
        await Until(() => PreviewBox(vm) == box);
        AssertGeometry(vm, (Cells[^1].X, .2, Cells[^1].W, .6), tight);
        Assert.True(vm.CanRedo);
    }

    [Fact]
    public async Task Reset_to_split_cell_preserves_orientation_and_undo_restores_the_tight_crop()
    {
        using var strip = new TestStrip(.15);
        MainViewModel vm = strip.Vm;
        await strip.Load();
        vm.RotateCw();
        vm.FlipHorizontal();
        Rect cell = MainViewModel.FlipCropH(MainViewModel.RotateCropCw(Cells[^1]));
        Rect display = vm.CurrentCrop!.Value;
        Rect tight = (display.X + .1, display.Y, display.W - .2, display.H);
        vm.SetCrop(tight);
        var tightStored = Field<Rect?>(vm, "_cropRect")!.Value;
        Assert.NotEqual(cell, tightStored);

        vm.ResetCropToSplitCell();

        AssertRect(cell, Field<Rect?>(vm, "_cropRect"));
        AssertRect(display, vm.CurrentCrop);
        Assert.True(vm.CanUndo);
        vm.Undo();
        AssertRect(tightStored, Field<Rect?>(vm, "_cropRect"));
        AssertRect(tight, vm.CurrentCrop);
        vm.Redo();
        AssertRect(cell, Field<Rect?>(vm, "_cropRect"));
        AssertRect(display, vm.CurrentCrop);
    }

    [Fact]
    public async Task Dust_brush_and_sharp_patch_follow_the_same_marker_on_a_rotated_split()
    {
        using var strip = new TestStrip(.15);
        MainViewModel vm = strip.Vm;
        await strip.Load();
        vm.IsPositiveFilm = true;
        Rect display = vm.CurrentCrop!.Value;
        vm.SetCrop((display.X, .23, display.W, .54));
        vm.SetCrop(display);
        vm.RotateCw();
        vm.Rotation = 13;
        await vm.ScheduledRenderTask.WaitAsync(TimeSpan.FromSeconds(10));

        var geometry = vm.CurrentDustReviewGeometry()!.Value;
        FrameParams parameters = PreviewParams(vm);
        Assert.Equal(parameters.CropRect, geometry.Crop);
        Assert.Equal(1, geometry.Turns);
        Assert.Equal(13, geometry.Rotation);
        Rect box = geometry.Margin!.Value;
        int boxX0 = (int)Math.Round(box.X * StripWidth);

        // Force a different desired box while keeping the current preview installed, as
        // happens during a pending region reload. The detector must use the active box.
        typeof(MainViewModel).GetField("_splitMargin", Instance)!.SetValue(vm, 0d);
        Assert.NotEqual(box, DesiredBox(vm));
        var input = await vm.WritePureNegInputAsync(Path.Combine(strip.DirectoryPath, "detector.tif"),
            CancellationToken.None);
        Assert.Equal(((double)boxX0 / StripWidth, 0d, (double)(StripWidth - boxX0) / StripWidth, 1d), input.Bounds);
        Assert.Equal((geometry.Width, geometry.Height), (input.Width, input.Height));

        var projection = new DustReviewProjection(geometry, input.Width, input.Height, input.Bounds, []);
        ImageBuffer preview = Field<RenderedFrame>(vm, "_previewRenderedFrame").Pixels;
        Assert.Equal((preview.Width, preview.Height), (projection.Width, projection.Height));
        var coordinates = new ImageBuffer(geometry.Width, geometry.Height);
        int markerX = MarkerX - boxX0;
        coordinates.Data[(MarkerY * coordinates.Width + markerX) * 3] = 1;
        var oriented = Geometry.ApplyOrientation(coordinates, geometry.Turns, false, false);
        var transformed = Geometry.ApplyCrop(Geometry.ApplyRotation(oriented, geometry.Rotation, fill: 0),
            geometry.Crop!.Value);
        int target = Enumerable.Range(0, transformed.PixelCount).MaxBy(i => transformed.Data[i * 3]);
        Assert.True(transformed.Data[target * 3] > .5f);
        int x = target % preview.Width, y = target / preview.Width;
        var point = new Point((x + .5) / preview.Width, (y + .5) / preview.Height);
        var brush = projection.MakeBrush(point, 3d / projection.Width, 3d / projection.Height)!.Value;
        Assert.InRange(brush.X, markerX - 1d, markerX + 1d);
        Assert.InRange(brush.Y, MarkerY - 1d, MarkerY + 1d);

        var editor = new DustMaskEditor(new(input.Width, input.Height, input.Bounds, []));
        Assert.True(editor.Paint([brush], restore: false));
        byte[] overlay = projection.MakeOverlay(editor.Mask);
        int alpha = target * 4 + 3;
        Assert.True(overlay[alpha] > 0);
        Assert.Equal(Enumerable.Range(0, preview.PixelCount).Max(i => overlay[i * 4 + 3]), overlay[alpha]);
        Assert.True(editor.Paint([brush], restore: true));
        Assert.Equal(0, projection.MakeOverlay(editor.Mask)[alpha]);

        await vm.RequestSharpPatchAsync(new(point.X - .08, point.Y - .08, .16, .16));
        Assert.True(vm.Patch is not null, vm.StatusText);
        MainViewModel.SharpPatch patch = vm.Patch!;
        int patchX = x - (int)Math.Round(patch.X * preview.Width);
        int patchY = y - (int)Math.Round(patch.Y * preview.Height);
        ImageBuffer sharp = patch.Frame.Pixels;
        Assert.InRange(patchX, 0, sharp.Width - 1);
        Assert.InRange(patchY, 0, sharp.Height - 1);
        Assert.True(preview.Data[target * 3] > preview.Data[target * 3 + 2] + .15f);
        for (int dy = -2; dy <= 2; dy++)
        for (int dx = -2; dx <= 2; dx++)
        for (int channel = 0; channel < 3; channel++)
        {
            float expected = preview.Data[((y + dy) * preview.Width + x + dx) * 3 + channel];
            float actual = sharp.Data[((patchY + dy) * sharp.Width + patchX + dx) * 3 + channel];
            Assert.InRange(Math.Abs(expected - actual), 0, .005f);
        }
    }

    [Theory]
    [InlineData(false, .2)]
    [InlineData(true, .2)]
    [InlineData(false, .1)]
    [InlineData(true, .1)]
    public async Task Manual_brush_has_one_physical_footprint_across_split_renders(bool vertical, double fraction)
    {
        const int edge = 200;
        int width = vertical ? edge : edge * 6, height = vertical ? edge * 6 : edge;
        Rect box = vertical ? (0, .5, 1, fraction) : (.5, 0, fraction, 1);
        Rect other = vertical ? (0, 0, 1, fraction) : (0, 0, fraction, 1);
        int w = (int)Math.Round(width * box.W), h = (int)Math.Round(height * box.H);
        var image = new ImageBuffer(width, height);
        Array.Fill(image.Data, .5f);
        int cx = (int)(width * box.X) + w / 2, cy = (int)(height * box.Y) + h / 2;
        for (int y = cy - 4; y <= cy + 4; y++)
        for (int x = cx - 4; x <= cx + 4; x++)
            if ((x - cx) * (x - cx) + (y - cy) * (y - cy) < 25)
                image.Data[(y * width + x) * 3] = .1f;

        using var strip = new TestStrip(0);
        await strip.Load(image, [other, box]);
        var vm = strip.Vm;
        vm.IsPositiveFilm = true;
        typeof(MainViewModel).GetField("_dustBrushSize", Instance)!.SetValue(vm, .025);
        double u = (w / 2 + .5) / w, v = (h / 2 + .5) / h;
        bool Paint(double distance, bool erase) => vertical
            ? vm.PaintDustAt(u, v + distance / h, erase)
            : vm.PaintDustAt(u + distance / w, v, erase);
        Assert.Equal(5, vm.DustBrushRadiusOnDisplay(u, v, w, h), 9);
        Assert.True(Paint(0, false));
        Assert.False(Paint(2, false));
        Assert.True(Paint(3, false));
        Assert.False(Paint(11, true));
        Assert.True(Paint(10, true));
        Assert.Equal(1, vm.DustSpotCount);
        vm.CommitDustStroke(added: true);
        await vm.ScheduledRenderTask.WaitAsync(TimeSpan.FromSeconds(10));

        var stored = Invoke<FrameParams>(vm, "BuildParams");
        var original = Assert.Single(stored.DustSpots);
        Assert.Equal(cx + .5, original.X * width, 9);
        Assert.Equal(cy + .5, original.Y * height, 9);
        Assert.Equal(5, original.Radius * edge, 9);
        var frame = vm.CurrentFrame!;
        var preview = PreviewParams(vm);
        var window = Field<WorkingFrame>(vm, "_previewWorking");
        var thumbnail = Invoke<FrameParams>(vm, "ForRegion", stored.Clone(), frame, box, window.Pixels);
        var version = Field<ColorPipelineVersion>(vm, "_colorPipelineVersion");
        var input = Field<TiffInputAssumption>(vm, "_tiffInputAssumption");
        var exported = Invoke<(WorkingFrame Working, FrameParams Params)>(vm, "LoadForExport",
            frame.Path, box, stored.Clone(), version, input);
        var full = Invoke<(WorkingFrame Working, FrameParams Params)>(vm, "LoadForExport",
            frame.Path, null, stored.Clone(), version, input);
        var expected = Pipeline.ProcessFrame(full.Working.Pixels, full.Params);
        Assert.Equal((w, h), (expected.Width, expected.Height));
        foreach (var local in new[] { preview, thumbnail, exported.Params })
        {
            var spot = Assert.Single(local.DustSpots);
            Assert.Equal(u, spot.X, 10);
            Assert.Equal(v, spot.Y, 10);
            Assert.Equal(5, spot.Radius * Math.Min(w, h), 10);
            var actual = Pipeline.ProcessFrame(exported.Working.Pixels, local);
            Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
            Assert.True(expected.Data.Zip(actual.Data).All(pair => Math.Abs(pair.First - pair.Second) < 1e-5));
        }

        await vm.RequestSharpPatchAsync(new(.4, .4, .2, .2));
        Assert.True(vm.Patch is not null, vm.StatusText);
        var patch = vm.Patch!;
        var shown = Field<RenderedFrame>(vm, "_previewRenderedFrame").Pixels;
        int x0 = (int)Math.Round(patch.X * w), y0 = (int)Math.Round(patch.Y * h);
        for (int y = h / 2 - 6; y <= h / 2 + 6; y++)
        for (int x = w / 2 - 6; x <= w / 2 + 6; x++)
        {
            float sharp = patch.Frame.Pixels.Data[((y - y0) * patch.Frame.Pixels.Width + x - x0) * 3];
            Assert.InRange(Math.Abs(sharp - shown.Data[(y * w + x) * 3]), 0, .005f);
        }

        var contact = await vm.BuildContactThumbsAsync();
        Assert.True(contact is not null, vm.StatusText);
        Assert.Equal(shown.Data, contact.Sdr[^1].Data);
    }

    [Fact]
    public void Local_radius_can_exceed_the_project_limit_on_a_narrow_box()
    {
        Rect box = (.25, 0, .025, 1);
        var stored = new FrameParams { DustSpots = [new(.2625, .5, .025)] };
        var p = Invoke<FrameParams>(null, "ForBox", stored, box, (1200d, 200d));
        var spot = Assert.Single(p.DustSpots);
        Assert.Equal(5, spot.Radius * 30, 9);
        Assert.InRange(DustRemoval.RequiredHalo(p.DustSpots, 30, 200), 38, 39);
        var mask = DustRemoval.MakeMask(30, 200, p.DustSpots);
        Assert.True(mask[100 * 30 + 19]);
        Assert.False(mask[100 * 30 + 20]);
        var image = new ImageBuffer(30, 200);
        Array.Fill(image.Data, .5f);
        image.Data[(100 * 30 + 18) * 3] = .1f;
        DustRemoval.Apply(image, p.DustSpots);
        Assert.True(image.Data[(100 * 30 + 18) * 3] > .4f);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Neighbour_spots_are_discarded_and_partial_discs_keep_their_true_centre(bool vertical)
    {
        Rect box = vertical ? (0, .5, 1, .2) : (.5, 0, .2, 1);
        var size = vertical ? (200d, 1200d) : (1200d, 200d);
        DustSpot At(double along) => vertical ? new(.5, along, .03) : new(along, .5, .03);
        var p = new FrameParams { DustSpots = [At(.2), At(.9), At(.5 - 3d / 1200)] };
        var local = Invoke<FrameParams>(null, "ForBox", p, box, size);
        var spot = Assert.Single(local.DustSpots);
        Assert.Equal(-3, (vertical ? spot.Y : spot.X) * 240, 9);
        int w = vertical ? 200 : 240, h = vertical ? 240 : 200;
        var mask = DustRemoval.MakeMask(w, h, local.DustSpots);
        int Index(int along) => vertical ? along * w + 100 : 100 * w + along;
        Assert.True(mask[Index(2)]);
        Assert.False(mask[Index(3)]);
        var pixels = new ImageBuffer(w, h);
        Array.Fill(pixels.Data, .5f);
        pixels.Data[Index(0) * 3] = pixels.Data[Index(4) * 3] = .1f;
        DustRemoval.Apply(pixels, [At(-.3), At(2.5), At(double.NaN)]);
        Assert.Equal(.1f, pixels.Data[Index(0) * 3]);
        DustRemoval.Apply(pixels, local.DustSpots);
        Assert.True(pixels.Data[Index(0) * 3] > .3f);
        Assert.Equal(.1f, pixels.Data[Index(4) * 3]);
    }

    [Fact]
    public void Export_box_remaps_manual_and_automatic_dust_and_crop()
    {
        Rect box = (.5, .25, .5, .5);
        var mask = new DustMask(100, 80, Full, [new(35, 60, 64)]);
        var spot = new DustSpot(.625, .375, .02, true, .75);
        var p = new FrameParams { CropRect = (.625, .375, .25, .25), AutomaticDustMask = mask, DustSpots = [spot] };
        var boxed = Invoke<FrameParams>(null, "ForBox", p, box, (100d, 80d));
        AssertRect((.25, .25, .5, .5), boxed.CropRect);
        AssertRect((-1, -.5, 2, 2), boxed.AutomaticDustMask!.Bounds);
        Assert.Equal(new DustSpot(.25, .25, .04, true, .75), Assert.Single(boxed.DustSpots));
        Assert.Equal(spot, Assert.Single(p.DustSpots));
        Assert.Same(mask, p.AutomaticDustMask);

        var manualOnly = Invoke<FrameParams>(null, "ForBox", new FrameParams { DustSpots = [spot] }, box, (100d, 80d));
        Assert.Equal(Assert.Single(boxed.DustSpots), Assert.Single(manualOnly.DustSpots));
    }

    private static void AssertGeometry(MainViewModel vm, Rect stored, Rect displayed)
    {
        AssertRect(stored, Field<Rect?>(vm, "_cropRect"));
        AssertRect(displayed, vm.CurrentCrop);
        AssertRect(displayed, Field<Rect?>(vm, "_previewFrameRect"));
        AssertRect(displayed, PreviewParams(vm).CropRect);
        AssertRect(displayed, vm.CurrentDustReviewGeometry()?.Crop);
    }

    private static void AssertRect(Rect expected, Rect? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.X, actual.Value.X, 10);
        Assert.Equal(expected.Y, actual.Value.Y, 10);
        Assert.Equal(expected.W, actual.Value.W, 10);
        Assert.Equal(expected.H, actual.Value.H, 10);
    }

    private static Rect? PreviewBox(MainViewModel vm) => Field<Rect?>(vm, "_previewMargin");
    private static Rect? DesiredBox(MainViewModel vm) => Invoke<Rect?>(vm, "SplitCropOf", vm.CurrentFrame);
    private static FrameParams PreviewParams(MainViewModel vm) =>
        Invoke<FrameParams>(vm, "ForPreview", Invoke<FrameParams>(vm, "BuildParams"));

    private static T Field<T>(MainViewModel vm, string name) =>
        (T)typeof(MainViewModel).GetField(name, Instance)!.GetValue(vm)!;

    private static T Invoke<T>(MainViewModel? vm, string name, params object?[] args) =>
        (T)typeof(MainViewModel).GetMethod(name, Instance | BindingFlags.Static)!.Invoke(vm, args)!;

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 400 && !condition(); i++) await Task.Delay(25);
        Assert.True(condition(), "The split preview did not settle.");
    }

    private sealed class TestStrip : IDisposable
    {
        private readonly IDisposable _renderScope;
        public string DirectoryPath { get; } = Directory.CreateTempSubdirectory("split-crop-").FullName;
        public MainViewModel Vm { get; }

        public TestStrip(double margin)
        {
            _renderScope = TestSkiaScope.Enter();
            Vm = new MainViewModel { SplitMargin = margin };
        }

        public async Task Load(ImageBuffer? image = null, Rect[]? cells = null)
        {
            string path = Path.Combine(DirectoryPath, "strip.tif");
            if (image is null) WriteStrip(path);
            else TiffIO.ExportTiff16(image, path);
            await LoadSource(path, cells ?? Cells);
        }

        public async Task LoadSource(string path, Rect[] cells)
        {
            Vm.SetSplitPlans([(path, cells)]);
            await Vm.LoadRollAsync([path]);
            await Until(() => Vm.IsDustReviewFrameReady && !Vm.IsBusy);
            Vm.CurrentFrame = Vm.Frames[^1];
            await Until(() => Vm.IsDustReviewFrameReady && !Vm.IsBusy);
            await Vm.ScheduledRenderTask.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(Vm.HasImage, Vm.StatusText);
        }

        public void Dispose()
        {
            Vm.Dispose();
            _renderScope.Dispose();
            try { Directory.Delete(DirectoryPath, recursive: true); }
            catch (IOException) { } // A cancelled thumbnail decode can still have the TIFF open.
        }
    }

    private static void WriteStrip(string path)
    {
        using Tiff tif = Tiff.Open(path, "w") ?? throw new IOException("Could not create the test strip.");
        tif.SetField(TiffTag.IMAGEWIDTH, StripWidth);
        tif.SetField(TiffTag.IMAGELENGTH, StripHeight);
        tif.SetField(TiffTag.SAMPLESPERPIXEL, 3);
        tif.SetField(TiffTag.BITSPERSAMPLE, 8);
        tif.SetField(TiffTag.ORIENTATION, Orientation.TOPLEFT);
        tif.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
        tif.SetField(TiffTag.PHOTOMETRIC, Photometric.RGB);
        tif.SetField(TiffTag.COMPRESSION, Compression.NONE);
        tif.SetField(TiffTag.ROWSPERSTRIP, 4);
        var row = new byte[StripWidth * 3];
        for (int y = 0; y < StripHeight; y++)
        {
            for (int x = 0; x < StripWidth; x++)
            {
                bool border = y < 12 || y >= StripHeight - 12;
                bool marker = Math.Abs(x - MarkerX) <= 3 && Math.Abs(y - MarkerY) <= 3;
                row[x * 3] = border ? (byte)212 : marker ? (byte)198 : (byte)(45 + x / 4);
                row[x * 3 + 1] = border ? (byte)200 : (byte)(65 + y / 3);
                row[x * 3 + 2] = border ? (byte)180 : marker ? (byte)36 : (byte)125;
            }
            if (!tif.WriteScanline(row, y)) throw new IOException("Could not write the test strip.");
        }
    }
}

internal static class TestSkiaScope
{
    private static readonly object Gate = new();
    private static bool _initialized;
    private sealed class Noop : IDisposable { public void Dispose() { } }
    private static readonly IDisposable Empty = new Noop();

    public static IDisposable Enter()
    {
        // Initialize Skia rendering once without swapping global AvaloniaLocator scopes,
        // which would race with parallel [AvaloniaFact] HeadlessUnitTestSession setup.
        lock (Gate)
        {
            if (!_initialized)
            {
                SkiaPlatform.Initialize();
                _initialized = true;
            }
        }
        return Empty;
    }
}
