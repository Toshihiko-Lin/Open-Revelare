using System.Runtime.InteropServices;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using OpenRevelare.Presentation;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class CropPresentationTests
{
    [Fact]
    public void Crop_snapshot_discards_invalid_drafts_before_constructing_primitives()
    {
        var geometry = new PreviewViewportGeometry(new PixelSize(100, 100), new PreviewSize(300, 200), 2);
        var primitives = new List<PresentationRasterPrimitive>();
        foreach (double bad in new[] { double.NegativeInfinity, double.PositiveInfinity, double.NaN, double.MaxValue })
        {
            MainWindow.AddCropPrimitives(primitives, geometry, 2, (bad, 0, .5, 1));
            MainWindow.AddCropPrimitives(primitives, geometry, 2, (0, bad, .5, 1));
            if (!double.IsFinite(bad))
            {
                MainWindow.AddCropPrimitives(primitives, geometry, 2, (0, 0, bad, 1));
                MainWindow.AddCropPrimitives(primitives, geometry, 2, (0, 0, 1, bad));
            }
            MainWindow.AddCropPrimitives(primitives, geometry, bad, (0, 0, .5, .5));
        }
        MainWindow.AddCropPrimitives(primitives, geometry, 2, (.1, .2, 0, .5));
        MainWindow.AddCropPrimitives(primitives, geometry, 2, (.1, .2, .5, -1));
        Assert.Empty(primitives);
        MainWindow.AddCropPrimitives(primitives, geometry, 2, (.1, .2, .5, .5));
        Assert.NotEmpty(primitives);
    }

    [Fact]
    public void Packing_a_second_frame_cannot_overwrite_the_pending_mac_upload()
    {
        using var vm = new MainViewModel();
        var queue = new DeferredUpload();
        using var mailbox = new PreviewFrameMailbox(queue, queue, ex => throw ex);
        byte[]? reusable = null;
        var red = PresentationSceneFactory.SolidSrgb(255, 0, 0, 255, 1);
        var blue = PresentationSceneFactory.SolidSrgb(0, 0, 255, 255, 1);
        var first = MainWindow.PackPreviewFrame(vm, red, queue.Current, false, ref reusable);
        byte[] expected = first.Bytes.ToArray();
        mailbox.Enqueue(first);
        var second = MainWindow.PackPreviewFrame(vm, blue, queue.Current, false, ref reusable);
        Assert.Null(reusable);
        Assert.NotSame(ImmutableCollectionsMarshal.AsArray(first.Bytes), ImmutableCollectionsMarshal.AsArray(second.Bytes));
        Assert.Null(queue.Upload);
        queue.Drain!();
        Assert.Equal(expected, queue.Upload);
        Assert.NotEqual(expected, second.Bytes.ToArray());

        var synchronous = MainWindow.PackPreviewFrame(vm, red, queue.Current, true, ref reusable);
        Assert.Same(ImmutableCollectionsMarshal.AsArray(synchronous.Bytes), reusable);
        var next = MainWindow.PackPreviewFrame(vm, blue, queue.Current, true, ref reusable);
        Assert.Same(ImmutableCollectionsMarshal.AsArray(synchronous.Bytes), ImmutableCollectionsMarshal.AsArray(next.Bytes));
    }

    private sealed class DeferredUpload : IPreviewFrameSink, IPreviewDispatcher
    {
        public DisplayContract Current { get; } = new("screen", 1, PresentationEncoding.LinearExtendedSrgbRgba16F,
            FinalTransformOwner.SystemCompositor, null, 80f, 1f, 1f, "macOS");
        public Action? Drain { get; private set; }
        public byte[]? Upload { get; private set; }
        public void Post(Action action) => Drain = action;
        public void Present(PresentationBuffer frame) => Upload = frame.Bytes.ToArray();
    }
}
