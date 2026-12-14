using System.Reflection;
using Avalonia;
using Avalonia.Skia;
using BitMiracle.LibTiff.Classic;
using OpenRevelare.Core;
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
        Assert.Equal(box, input.Bounds);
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

    [Fact]
    public void Export_box_remaps_manual_and_automatic_dust_and_crop()
    {
        Rect box = (.5, .25, .5, .5);
        var mask = new DustMask(100, 80, Full, [new(35, 60, 64)]);
        var spot = new DustSpot(.625, .375, .02, true, .75);
        var p = new FrameParams { CropRect = (.625, .375, .25, .25), AutomaticDustMask = mask, DustSpots = [spot] };
        var boxed = Invoke<FrameParams>(null, "ForBox", p, box);
        AssertRect((.25, .25, .5, .5), boxed.CropRect);
        AssertRect((-1, -.5, 2, 2), boxed.AutomaticDustMask!.Bounds);
        Assert.Equal(new DustSpot(.25, .25, .04, true, .75), Assert.Single(boxed.DustSpots));
        Assert.Equal(spot, Assert.Single(p.DustSpots));
        Assert.Same(mask, p.AutomaticDustMask);

        var manualOnly = Invoke<FrameParams>(null, "ForBox", new FrameParams { DustSpots = [spot] }, box);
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
            // Provide Skia bitmaps without starting the desktop application. Restore the
            // locator afterward so the other headless tests keep their original environment.
            _renderScope = (IDisposable)typeof(AvaloniaLocator)
                .GetMethod("EnterScope", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, null)!;
            SkiaPlatform.Initialize();
            Vm = new MainViewModel { SplitMargin = margin };
        }

        public async Task Load()
        {
            string path = Path.Combine(DirectoryPath, "strip.tif");
            WriteStrip(path);
            Vm.SetSplitPlans([(path, Cells)]);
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
