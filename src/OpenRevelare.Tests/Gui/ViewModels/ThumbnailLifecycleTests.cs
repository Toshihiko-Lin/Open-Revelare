using System.Reflection;
using Avalonia.Headless.XUnit;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class ThumbnailLifecycleTests
{
    [Fact]
    public void Negative_identity_uses_only_the_source_and_viewing_transform()
    {
        var stamp = new SourceStamp("frame.dng", 99, 10, 20, "raw-v1:0:0");
        var p = new FrameParams();
        string Key() => PreviewParametersKey.Thumbnails(stamp, null, default, p,
            ColorPipelineVersion.DiV3, "sRGB", true).Negative;
        string original = Key();
        p.ExposureEv = .4;
        p.Saturation = .7;
        p.Contrast = .6;
        p.Vibrance = .8;
        p.PrintLut = "other.cube";
        p.DarkroomSettings.EnlargerLogExposure = [.1, .2, .3];
        p.CropRect = (.1, .2, .3, .4);
        p.HdrPeakNits = 1000;
        foreach (var mode in Enum.GetValues<RenderWorkflowMode>())
        {
            p.RenderWorkflow = mode;
            Assert.Equal(original, Key());
        }
        Assert.NotEqual(original, PreviewParametersKey.Thumbnails(stamp, null, default, p,
            ColorPipelineVersion.DiV3, "sRGB", false).Negative);
        Assert.NotEqual(original, PreviewParametersKey.Thumbnails(stamp, (0, 0, .5, 1), default, p,
            ColorPipelineVersion.DiV3, "sRGB", true).Negative);
        stamp = stamp with { ModifiedTicks = 21 };
        Assert.NotEqual(original, Key());
        p.IsPositiveFilm = true;
        p.PositiveCameraToWorking = new double[3, 3];
        var slide = Key();
        p.PositiveCameraToWorking[0, 0] = .9;
        Assert.NotEqual(slide, Key());
    }

    [AvaloniaFact]
    public async Task Grading_and_workflow_preserve_the_negative_but_orientation_and_rotation_replace_it()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        await PhaseBRoll.Settle(vm);
        var frame = vm.CurrentFrame!;
        var negative = frame.NegativeThumbnail;
        var key = frame.NegativeThumbnailKey;
        Assert.NotNull(negative);
        Assert.NotNull(key);
        var previous = frame.Thumbnail;
        vm.ExposureEv = .44;
        vm.Contrast = .3;
        vm.Vibrance = .25;
        await PhaseBRoll.Settle(vm);
        Assert.NotSame(previous, frame.Thumbnail);
        Assert.Same(negative, frame.NegativeThumbnail);
        foreach (var mode in new[] { RenderWorkflowMode.Darkroom, RenderWorkflowMode.CinemaDi, RenderWorkflowMode.Modern })
        {
            vm.RenderWorkflow = mode;
            Assert.Equal(mode, vm.RenderWorkflow);
            Assert.Same(negative, frame.NegativeThumbnail);
            await PhaseBRoll.Settle(vm);
            Assert.NotNull(frame.Thumbnail);
            Assert.Same(negative, frame.NegativeThumbnail);
            Assert.Equal(key, frame.NegativeThumbnailKey);
        }

        foreach (var edit in new Action[] { vm.RotateCw, vm.FlipHorizontal, vm.FlipVertical, () => vm.Rotation = 2.5 })
        {
            edit();
            await PhaseBRoll.Settle(vm);
            Assert.NotNull(frame.NegativeThumbnail);
            Assert.NotSame(negative, frame.NegativeThumbnail);
            Assert.NotEqual(key, frame.NegativeThumbnailKey);
            negative = frame.NegativeThumbnail;
            key = frame.NegativeThumbnailKey;
        }
    }

    [AvaloniaFact]
    public async Task Settled_switch_skips_both_halves_and_unsettled_switch_publishes_later()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        vm.ExposureEv = .35;
        await PhaseBRoll.Settle(vm);
        var frame = vm.CurrentFrame!;
        var positive = frame.Thumbnail;
        var negative = frame.NegativeThumbnail;
        Assert.NotNull(frame.PositiveThumbnailKey);
        Assert.NotNull(frame.NegativeThumbnailKey);
        vm.CurrentFrame = vm.Frames[1];
        Assert.Same(Task.CompletedTask, vm.OutgoingThumbnailTask);
        await PhaseBRoll.Settle(vm);
        Assert.Same(positive, frame.Thumbnail);
        Assert.Same(negative, frame.NegativeThumbnail);

        vm.CurrentFrame = frame;
        await PhaseBRoll.Settle(vm);
        positive = frame.Thumbnail;
        vm.ExposureEv = .72;
        vm.CurrentFrame = vm.Frames[1];
        Assert.Equal(.72, frame.Params.ExposureEv, 6);
        Assert.False(vm.OutgoingThumbnailTask.IsCompleted);
        Assert.Same(positive, frame.Thumbnail);
        await vm.OutgoingThumbnailTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotSame(positive, frame.Thumbnail);
        Assert.Same(negative, frame.NegativeThumbnail);
    }

    [AvaloniaFact]
    public async Task Repeated_requests_join_and_superseded_or_disposed_jobs_cannot_publish()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        await PhaseBRoll.Settle(vm);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var source = (WorkingFrame)typeof(MainViewModel).GetField("_previewWorking", flags)!.GetValue(vm)!;
        var frame = vm.CurrentFrame!;
        Task Request() => (Task)typeof(MainViewModel).GetMethod("RenderThumbnailAsync", flags)!
            .Invoke(vm, [frame, source, null, CancellationToken.None])!;
        int changes = 0;
        frame.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(RollFrame.Thumbnail)) changes++; };

        vm.ExposureEv = .38;
        vm.CurrentFrame = vm.Frames[1];
        var first = vm.OutgoingThumbnailTask;
        Assert.Same(first, Request());
        frame.Params.ExposureEv = .69;
        var second = Request();
        Assert.NotSame(first, second);
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, changes);
        var latest = frame.Thumbnail;
        frame.Params.ExposureEv = .82;
        var stale = Request();
        frame.Params.ExposureEv = .69;
        await stale.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Same(latest, frame.Thumbnail);

        var negative = frame.NegativeThumbnail;
        frame.NegativeThumbnailKey = null;
        await Request().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotSame(negative, frame.NegativeThumbnail);
        Assert.Same(latest, frame.Thumbnail);

        frame.Params.FlipH = !frame.Params.FlipH;
        var pending = Request();
        vm.Dispose();
        await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(frame.Thumbnail);
        Assert.Null(frame.NegativeThumbnail);
        Assert.Null(frame.PositiveThumbnailKey);
        Assert.Null(frame.NegativeThumbnailKey);
    }
}
