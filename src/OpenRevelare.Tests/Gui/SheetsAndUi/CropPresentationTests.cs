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
    public void Packing_a_second_frame_cannot_overwrite_the_pending_mac_upload_and_reuses_released_buffers()
    {
        using var vm = new MainViewModel();
        var queue = new DeferredUpload();
        using var mailbox = new PreviewFrameMailbox(queue, queue, ex => throw ex);
        var pool = new PackedPreviewBufferPool();
        var red = PresentationSceneFactory.SolidSrgb(255, 0, 0, 255, 1);
        var green = PresentationSceneFactory.SolidSrgb(0, 255, 0, 255, 1);
        var blue = PresentationSceneFactory.SolidSrgb(0, 0, 255, 255, 1);

        var (first, releaseFirst) = MainWindow.PackPreviewFrame(vm, red, queue.Current, pool);
        byte[] firstBacking = ImmutableCollectionsMarshal.AsArray(first.Bytes)!;
        byte[] expectedRed = first.Bytes.ToArray();
        mailbox.Enqueue(first, releaseFirst);

        // Packing a second frame while the first is still pending must not alias the first buffer.
        var (second, releaseSecond) = MainWindow.PackPreviewFrame(vm, blue, queue.Current, pool);
        byte[] secondBacking = ImmutableCollectionsMarshal.AsArray(second.Bytes)!;
        byte[] expectedBlue = second.Bytes.ToArray();
        Assert.NotSame(firstBacking, secondBacking);
        Assert.Equal(expectedRed, first.Bytes.ToArray());

        // Superseding the pending first frame immediately returns its buffer to the pool.
        mailbox.Enqueue(second, releaseSecond);
        var (third, releaseThird) = MainWindow.PackPreviewFrame(vm, green, queue.Current, pool);
        Assert.Same(firstBacking, ImmutableCollectionsMarshal.AsArray(third.Bytes));
        Assert.Equal(expectedBlue, second.Bytes.ToArray());

        // Draining uploads the pending second frame and releases its backing array back to the pool.
        queue.Drain!();
        Assert.Equal(expectedBlue, queue.Upload);
        var (fourth, releaseFourth) = MainWindow.PackPreviewFrame(vm, red, queue.Current, pool);
        Assert.Same(secondBacking, ImmutableCollectionsMarshal.AsArray(fourth.Bytes));

        releaseThird?.Invoke();
        releaseFourth?.Invoke();

        // Inline (Windows) drain immediately returns the buffer so consecutive frames reuse one array.
        var inlinePool = new PackedPreviewBufferPool();
        var inlineSink = new InlineUpload();
        using var inlineMailbox = new PreviewFrameMailbox(inlineSink, InlinePreviewDispatcher.Instance, ex => throw ex);
        var (sync1, rel1) = MainWindow.PackPreviewFrame(vm, red, inlineSink.Current, inlinePool);
        byte[] syncBacking = ImmutableCollectionsMarshal.AsArray(sync1.Bytes)!;
        inlineMailbox.Enqueue(sync1, rel1);
        var (sync2, rel2) = MainWindow.PackPreviewFrame(vm, blue, inlineSink.Current, inlinePool);
        Assert.Same(syncBacking, ImmutableCollectionsMarshal.AsArray(sync2.Bytes));
        inlineMailbox.Enqueue(sync2, rel2);
    }

    [Fact]
    public void Packed_preview_buffer_pool_discards_stale_sizes_and_releases_on_dispose()
    {
        using var vm = new MainViewModel();
        var queue = new DeferredUpload();
        var pool = new PackedPreviewBufferPool();
        var small = PresentationSceneFactory.SolidSrgb(255, 0, 0, 255, 1);
        var larger = PresentationSceneFactory.FromSrgbRgba8(
            new byte[]
            {
                0, 255, 0, 255, 0, 255, 0, 255,
                0, 255, 0, 255, 0, 255, 0, 255,
            },
            new PixelSize(2, 2),
            1f);

        var (frame, release) = MainWindow.PackPreviewFrame(vm, small, queue.Current, pool);
        byte[] smallBacking = ImmutableCollectionsMarshal.AsArray(frame.Bytes)!;
        using (var mailbox = new PreviewFrameMailbox(queue, queue, ex => throw ex))
        {
            mailbox.Enqueue(frame, release);
        }

        // Disposing the mailbox returned the small buffer; requesting a larger size discards it.
        var (resized, releaseResized) = MainWindow.PackPreviewFrame(vm, larger, queue.Current, pool);
        byte[] largerBacking = ImmutableCollectionsMarshal.AsArray(resized.Bytes)!;
        Assert.NotSame(smallBacking, largerBacking);
        Assert.Equal(larger.Size.Width * larger.Size.Height * 8, largerBacking.Length);
        releaseResized?.Invoke();
    }

    [Fact]
    public void Mailbox_releases_leased_buffer_when_validation_or_dispatcher_post_fails()
    {
        using var vm = new MainViewModel();
        var sink = new FailingDispatcherSink();
        var pool = new PackedPreviewBufferPool();
        var red = PresentationSceneFactory.SolidSrgb(255, 0, 0, 255, 1);

        var (frame1, release1) = MainWindow.PackPreviewFrame(vm, red, sink.Current, pool);
        byte[] backing = ImmutableCollectionsMarshal.AsArray(frame1.Bytes)!;
        using var mailbox = new PreviewFrameMailbox(sink, sink, ex => throw ex);

        // Throwing dispatcher must release the leased buffer back to the pool.
        Assert.Throws<InvalidOperationException>(() => mailbox.Enqueue(frame1, release1));
        var (frame2, release2) = MainWindow.PackPreviewFrame(vm, red, sink.Current, pool);
        Assert.Same(backing, ImmutableCollectionsMarshal.AsArray(frame2.Bytes));

        // Validation mismatch on Enqueue must also release the leased buffer back to the pool.
        var staleContract = new DisplayContract("other-screen", 99, PresentationEncoding.LinearExtendedSrgbRgba16F,
            FinalTransformOwner.SystemCompositor, null, 80f, 1f, 1f, "macOS");
        var (staleFrame, releaseStale) = MainWindow.PackPreviewFrame(vm, red, staleContract, pool);
        release2?.Invoke();
        Assert.Throws<PresentationContractException>(() => mailbox.Enqueue(staleFrame, releaseStale));
        var (frame3, release3) = MainWindow.PackPreviewFrame(vm, red, sink.Current, pool);
        Assert.Same(ImmutableCollectionsMarshal.AsArray(staleFrame.Bytes), ImmutableCollectionsMarshal.AsArray(frame3.Bytes));
        release3?.Invoke();
    }

    private sealed class FailingDispatcherSink : IPreviewFrameSink, IPreviewDispatcher
    {
        public DisplayContract Current { get; } = new("screen", 1, PresentationEncoding.LinearExtendedSrgbRgba16F,
            FinalTransformOwner.SystemCompositor, null, 80f, 1f, 1f, "macOS");
        public void Post(Action action) => throw new InvalidOperationException("dispatcher unavailable");
        public void Present(PresentationBuffer frame) { }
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

    private sealed class InlineUpload : IPreviewFrameSink
    {
        public DisplayContract Current { get; } = new("screen", 1, PresentationEncoding.LinearExtendedSrgbRgba16F,
            FinalTransformOwner.SystemCompositor, null, 80f, 1f, 1f, "Windows");
        public byte[]? Upload { get; private set; }
        public void Present(PresentationBuffer frame) => Upload = frame.Bytes.ToArray();
    }
}
