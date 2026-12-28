using System.Buffers.Binary;
using System.Reflection;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using Xunit;
using Rect = (double X, double Y, double W, double H);

namespace OpenRevelare.Tests;

[Collection("Split preview rendering")]
public sealed class ScannerCropTests
{
    private static readonly Rect Thin = (.25, .20, .50, .0105);
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private static FieldInfo Field(string name) => typeof(MainViewModel).GetField(name, Private)!;
    private static object? Invoke(MainViewModel vm, string method, params object?[] args) =>
        typeof(MainViewModel).GetMethod(method, Private)!.Invoke(vm, args);

    [Fact]
    public void Zero_margin_roundoff_is_removed_and_invalid_commits_keep_the_last_crop()
    {
        using var vm = new MainViewModel();
        Invoke(vm, "LoadParams", new FrameParams { CropRect = (.5, 0, .2, 1) });
        Field("_previewMargin").SetValue(vm, (.5, 0d, .5 + .2 - .5, 1d));
        var full = vm.CurrentCrop!.Value;
        Assert.Equal((0d, 0d, 1d, 1d), full);
        double? free = null;
        Assert.Equal(full, CropDraftGeometry.ApplyDrag("move", full, (.4, .4), (1, 2), ref free, null));
        vm.CropEditing = true;
        vm.CommitCrop((double.NaN, 0, .8, .8));
        Assert.False(vm.CropEditing);
        vm.SetCrop((-.2, 0, .1, .5));
        Assert.Equal(full, vm.CurrentCrop);
        vm.CommitCrop((-.1, .25, .6, 1.1));
        var stored = ((FrameParams)Invoke(vm, "BuildParams")!).CropRect!.Value;
        Assert.Equal(.5, stored.X, 12);
        Assert.Equal(.1, stored.W, 12);
        Assert.Equal(.75, stored.H, 12);
        Field("_previewMargin").SetValue(vm, null);
        Invoke(vm, "LoadParams", new FrameParams { CropRect = (-.25, .1, .5, 1.1) });
        Assert.Equal((0, .1, .25, .9), vm.CurrentCrop);
        Invoke(vm, "LoadParams", new FrameParams { CropRect = (0, double.PositiveInfinity, 1, 1) });
        Assert.Null(((FrameParams)Invoke(vm, "BuildParams")!).CropRect);
    }

    [Theory]
    [InlineData(228, 45, 0)]
    [InlineData(45, 228, 1)]
    [InlineData(228, 45, 2)]
    [InlineData(45, 228, 3)]
    [InlineData(20, 1, 0)]
    public void Only_the_collapsed_thumbnail_axis_expands_in_oriented_space(int w, int h, int turns)
    {
        var p = new FrameParams { CropRect = Thin, QuarterTurns = turns, Rotation = 7.5 };
        var pixels = Geometry.ApplyOrientation(new ImageBuffer(w, h), turns, false, false);
        Assert.Throws<ArgumentException>(() => Geometry.ApplyCrop(pixels, Thin));
        var tile = ThumbnailRenderer.ForSize(p, w, h);
        Assert.NotSame(p, tile);
        Assert.Equal(Thin, p.CropRect);
        var rect = tile.CropRect!.Value;
        Assert.Equal((Thin.X, Thin.W), (rect.X, rect.W));
        Assert.True(Geometry.ApplyCrop(pixels, rect).Height >= 1);
        p.CropRect = (.2, .1, .5, .8);
        Assert.Same(p, ThumbnailRenderer.ForSize(p, w, h));
        p.CropRect = (.999, 0, .001, 1);
        var right = ThumbnailRenderer.ForSize(p, w, h).CropRect!.Value;
        Assert.Equal(1d, right.X + right.W);
        Assert.Equal(1, Geometry.ApplyCrop(pixels, right).Width);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Scanner_split_drag_thin_crop_and_virtual_copy_render_at_each_resolution(bool fff)
    {
        using var scope = TestSkiaScope.Enter();
        using var scan = new Scan(fff, 3200, 320);
        using var vm = new MainViewModel { SplitMargin = 0 };
        vm.SetSplitPlans([(scan.Path, new Rect[] { (0, 0, .5, 1), (.5, 0, .5, 1) })]);
        await vm.LoadRollAsync([scan.Path]);
        await Ready(vm);
        Assert.Equal(2, vm.Frames.Count);
        Assert.Equal((1600, 320), vm.CropFrameSize);
        vm.CropEditing = true;
        double? aspect = 1.5;
        var draft = CropDraftGeometry.ApplyDrag("r", vm.CurrentCrop!.Value, (.9, .5), (1.2, .5),
            ref aspect, vm.CropFrameSize);
        var moved = CropDraftGeometry.ApplyDrag("move", draft, (.2, .5), (1.2, .6), ref aspect, vm.CropFrameSize);
        vm.CommitCrop(moved);
        await Ready(vm);
        Assert.Equal(480, vm.PreviewImage!.PixelSize.Width);
        Assert.Equal(320, vm.PreviewImage.PixelSize.Height);

        vm.CropEditing = true;
        vm.CommitCrop(Thin);
        await Ready(vm);
        Assert.Equal(3, vm.PreviewImage!.PixelSize.Height);
        var parent = vm.CurrentFrame!;
        vm.CreateVirtualCopies(); // The settled thumbnail must already have the final strip dimensions.
        Assert.Equal(1, parent.Thumbnail!.PixelSize.Height);
        await Ready(vm);
        var copy = vm.CurrentFrame!;
        Assert.True(copy.IsVirtual);
        Assert.Equal(parent.Params.CropRect, copy.Params.CropRect);
        Assert.Equal(Thin.H, vm.CurrentCrop!.Value.H, 12);

        var preview = (WorkingFrame)Field("_previewWorking").GetValue(vm)!;
        var margin = (Rect?)Field("_previewMargin").GetValue(vm);
        var before = copy.Thumbnail;
        copy.PositiveThumbnailKey = null; // Force a stale positive to exercise the background crop path.
        var render = (Task)Invoke(vm, "RenderThumbnailAsync", copy, preview, margin, CancellationToken.None)!;
        await render.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotSame(before, copy.Thumbnail);
        var rebuilt = copy.Thumbnail;
        await (Task)Invoke(vm, "RenderThumbnailAsync", copy, preview, margin, CancellationToken.None)!;
        Assert.Same(rebuilt, copy.Thumbnail);
        Assert.Equal(1, copy.Thumbnail!.PixelSize.Height);

        vm.HdrEnabled = true;
        await Ready(vm);
        Assert.Equal(NumericRange.Extended, ((RenderedFrame)Field("_previewRenderedFrame").GetValue(vm)!).Encoding.Range);
        Assert.Equal(1, copy.Thumbnail!.PixelSize.Height);
        Assert.Equal(3, vm.PreviewImage!.PixelSize.Height);
        vm.CurrentFrame = vm.Frames[^1];
        await Ready(vm);
        Assert.Equal(320, vm.PreviewImage!.PixelSize.Height);
        vm.CurrentFrame = parent;
        await Ready(vm);
        Assert.Equal(3, vm.PreviewImage!.PixelSize.Height);
        Assert.Equal(Thin.H, vm.CurrentCrop!.Value.H, 12);
    }

    [Fact]
    public async Task Split_reload_publishes_the_new_display_coordinates_during_editing()
    {
        using var scope = TestSkiaScope.Enter();
        using var scan = new Scan(false, 500, 100);
        using var vm = new MainViewModel { SplitMargin = 0 };
        vm.SetSplitPlans([(scan.Path, new Rect[] { (0, 0, .5, 1), (.5, 0, .5, 1) })]);
        await vm.LoadRollAsync([scan.Path]);
        await Ready(vm);
        vm.CropEditing = true;
        var changed = new TaskCompletionSource<Rect?>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CurrentCrop)) changed.TrySetResult(vm.CurrentCrop);
        };
        vm.SplitMargin = .25;
        var updated = await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(vm.CropEditing);
        Assert.Equal(.8, updated!.Value.W, 12);
        Assert.Equal(updated, vm.CurrentCrop);
        vm.CropEditing = false;
        await Ready(vm);
    }

    [Fact]
    public async Task Empty_pixel_crop_retains_thumbnail_reports_render_failure_and_clears_both_overlays()
    {
        using var scope = TestSkiaScope.Enter();
        using var scan = new Scan(false, 200, 120);
        using var vm = new MainViewModel();
        await vm.LoadRollAsync([scan.Path]);
        await Ready(vm);
        vm.AddDustSpot(.4, .4);
        vm.ShowDustMask = vm.ShowSprocketMask = true;
        await Ready(vm);
        Assert.NotNull(vm.DustMaskScene);
        Assert.NotNull(vm.SprocketMaskScene);
        var frame = vm.CurrentFrame!;
        var previous = frame.Thumbnail;
        Assert.NotNull(previous);
        frame.Params.CropRect = (0, 0, 0, 0);
        await (Task)Invoke(vm, "EnqueueOutgoingThumbnailRefresh", frame)!;
        Assert.Same(previous, frame.Thumbnail);

        Field("_cropRect").SetValue(vm, (0d, 0d, .001, .001));
        Invoke(vm, "UpdateSprocketOverlay");
        Invoke(vm, "UpdateDustOverlay");
        Assert.Null(vm.SprocketMaskOverlay);
        Assert.Null(vm.SprocketMaskScene);
        Assert.Null(vm.DustMaskOverlay);
        Assert.Null(vm.DustMaskScene);
        foreach (Action show in new Action[] { vm.ShowNegativeView, () => Invoke(vm, "RefreshNegativeView"), vm.ShowBeforeEdits })
        {
            vm.StatusText = "";
            show();
            Assert.Contains("empty region", vm.StatusText);
        }
    }

    private static async Task Ready(MainViewModel vm)
    {
        for (int i = 0; i < 400 && (vm.IsBusy || !vm.IsDustReviewFrameReady); i++) await Task.Delay(25);
        Assert.True(vm.HasImage && !vm.IsBusy && vm.IsDustReviewFrameReady, vm.StatusText);
        await vm.ScheduledRenderTask.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.NotNull(vm.PreviewImage);
        Assert.DoesNotContain("empty region", vm.StatusText);
    }

    // Classic big-endian RGB16 with an out-of-order private tag, or an embedded Make TIFF ICC.
    private sealed class Scan : IDisposable
    {
        public string Path { get; }

        public Scan(bool fff, int width, int height)
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + (fff ? ".fff" : ".tif"));
            byte[] metadata = fff ? """
                <?xml version="1.0" encoding="UTF-8"?>
                <plist version="1.0"><dict><key>CurrentIx</key><integer>0</integer>
                <key>ImageSettings</key><array><dict><key>ImageCorrection</key>
                <dict><key>Gamma</key><real>2.0</real></dict></dict></array></dict></plist>
                """u8.ToArray() : IccProfiles.Build(ColorSpace.AdobeRgb);
            const int entries = 11, bits = 8 + 2 + entries * 12 + 4, meta = bits + 6;
            int offset = (meta + metadata.Length + 1) & ~1;
            int bytes = width * height * 6;
            using var file = new BinaryWriter(File.Create(Path));
            void Short(int n) => file.Write(BinaryPrimitives.ReverseEndianness((ushort)n));
            void Long(int n) => file.Write(BinaryPrimitives.ReverseEndianness(n));
            void Tag(int id, int type, int count, int value)
            {
                Short(id); Short(type); Long(count);
                Long(type == 3 && count == 1 ? value << 16 : value);
            }
            file.Write("MM"u8);
            Short(42); Long(8); Short(entries);
            Tag(256, 4, 1, width);
            Tag(257, 4, 1, height);
            Tag(258, 3, 3, bits);
            if (fff) Tag(50457, 1, metadata.Length, meta);
            Tag(259, 3, 1, 1);
            Tag(262, 3, 1, 2);
            Tag(273, 4, 1, offset);
            Tag(277, 3, 1, 3);
            Tag(278, 4, 1, height);
            Tag(279, 4, 1, bytes);
            Tag(284, 3, 1, 1);
            if (!fff) Tag(34675, 7, metadata.Length, meta);
            Long(0);
            Short(16); Short(16); Short(16);
            file.Write(metadata);
            file.BaseStream.Position = offset;
            var row = new byte[width * 6];
            for (int i = 0; i < row.Length; i += 2)
                BinaryPrimitives.WriteUInt16BigEndian(row.AsSpan(i), (ushort)(1000 + i * 3));
            for (int y = 0; y < height; y++) file.Write(row);
        }

        public void Dispose() => File.Delete(Path);
    }
}
