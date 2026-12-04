using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class FrameAutoBatchTests
{
    [Fact]
    public async Task Roll_batch_matches_each_frames_auto_and_undoes_together()
    {
        string folder = Path.Combine(TestDataIsolation.Root, "auto-each-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var frames = new List<Project.Frame>();
        for (int index = 0; index < 3; index++)
        {
            string path = Path.Combine(folder, $"frame{index}.tif");
            if (index < 2)
                TiffIO.ExportTiff16(Negative(index), path);
            else
                File.WriteAllText(path, "unreadable TIFF");
            frames.Add(new()
            {
                SourcePath = path,
                Params = new()
                {
                    CropRect = (0.05 + 0.1 * index, 0.05, 0.7, 0.9),
                    SprocketEnabled = index == 0,
                    SprocketThreshold = index == 0 ? 0.9 : null,
                    ExposureEv = index + 0.25,
                    BlackPoint = WbMath.BlackSliderToPoint(0.1),
                    WhitePoint = WbMath.WhiteSliderToPoint(-0.1),
                },
            });
        }

        string project = Path.Combine(folder, "roll.ncproj");
        Project.Save(project, new Project.Data { Meta = new() { InputType = "tiff", TiffIsLinear = true }, Frames = frames });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await WaitForFrame(vm);
        Assert.Equal(3, vm.Frames.Count);
        var current = vm.CurrentFrame;

        void CancelOnProgress(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(vm.LongTaskStatus) && vm.HasLongTask) vm.CancelLongTask();
        }
        vm.PropertyChanged += CancelOnProgress;
        await vm.AutoInvertFramesInRollAsync();
        vm.PropertyChanged -= CancelOnProgress;
        Assert.All(vm.Frames, f => Assert.Equal(new[] { 2d, 2d, 2d }, f.Params.DMaxPerChannel));
        Assert.False(vm.HasLongTask);

        vm.Frames[1].IsSelected = true;
        await vm.AutoInvertFramesInRollAsync();
        Assert.Same(current, vm.CurrentFrame);
        Assert.Equal(frames.Select(f => f.Params.CropRect), vm.Frames.Select(f => f.Params.CropRect));
        Assert.Equal(frames.Select(f => f.Params.ExposureEv), vm.Frames.Select(f => f.Params.ExposureEv));
        var batch = vm.Frames.Select(f => f.Params.Clone()).ToArray();
        Assert.NotEqual(batch[0].DMaxPerChannel, batch[1].DMaxPerChannel);
        Assert.Equal(batch[0].DMaxPerChannel, vm.DMaxPerChannel);
        Assert.Equal(frames[2].Params.BlackPoint, batch[2].BlackPoint);
        Assert.Equal(frames[2].Params.DMaxPerChannel, batch[2].DMaxPerChannel);
        Assert.True(vm.CanUndo);

        vm.Undo();
        await WaitForFrame(vm);
        Assert.All(vm.Frames, f => Assert.Equal(new[] { 2d, 2d, 2d }, f.Params.DMaxPerChannel));
        for (int index = 0; index < 2; index++)
        {
            if (!ReferenceEquals(vm.CurrentFrame, vm.Frames[index]))
            {
                // The command already saved the outgoing parameters. There is no bitmap backend
                // in this runner to refresh the outgoing thumbnail during selection.
                vm.HasImage = false;
                vm.CurrentFrame = vm.Frames[index];
                await WaitForFrame(vm);
            }
            vm.AutoInvertCurrentFrame();
            Assert.Equal(vm.DMinPerChannel, batch[index].DMinPerChannel);
            Assert.Equal(vm.DMaxPerChannel, batch[index].DMaxPerChannel);
            Assert.Equal(vm.CurrentFrame.Params.BlackPoint, batch[index].BlackPoint);
            Assert.Equal(vm.CurrentFrame.Params.WhitePoint, batch[index].WhitePoint);
        }
    }

    private static async Task WaitForFrame(MainViewModel vm)
    {
        for (int i = 0; i < 400 && vm.IsBusy; i++) await Task.Delay(25);
        Assert.True(vm.HasImage && !vm.IsBusy);
        await vm.ScheduledRenderTask;
    }

    private static ImageBuffer Negative(int index)
    {
        var pixels = new ImageBuffer(240, 160);
        for (int y = 0; y < pixels.Height; y++)
        for (int x = 0; x < pixels.Width; x++)
        {
            float t = x < 8 || x >= pixels.Width - 8 ? 1
                : 0.12f + (0.58f + 0.16f * index) * x / pixels.Width * (0.6f + 0.4f * y / pixels.Height);
            int offset = 3 * (y * pixels.Width + x);
            pixels.Data[offset] = 0.74f * t;
            pixels.Data[offset + 1] = 0.53f * t;
            pixels.Data[offset + 2] = (0.33f + 0.07f * index) * t;
        }
        return pixels;
    }
}
