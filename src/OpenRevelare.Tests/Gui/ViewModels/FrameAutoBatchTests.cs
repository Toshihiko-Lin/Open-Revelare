using System.ComponentModel;
using System.Reflection;
using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Core.NativeRaw;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using Xunit;

namespace OpenRevelare.Tests;

[CollectionDefinition("Frame auto batch", DisableParallelization = true)]
public sealed class FrameAutoBatchCollection { }

[Collection("Frame auto batch")]
public sealed class FrameAutoBatchTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task RotatedCalibration_board_measurement_uses_the_same_crop_for_live_and_stored_frames()
    {
        var (project, frames) = CreateRoll([(false, null)], lastHasBoard: true);
        frames[0].Params.FlipH = true;
        frames[0].Params.CropRect = (.25, 0, .75, 1); // Board is on the left of the raw image.
        Project.Save(project, new Project.Data { Meta = new() { InputType = "tiff", TiffIsLinear = true }, Frames = frames });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await WaitForFrame(vm);
        var source = (WorkingFrame)typeof(MainViewModel).GetField("_previewWorking", Private)!.GetValue(vm)!;
        double expected = Sprocket.EstimateSprocketThreshold(Geometry.ApplyCrop(source.Pixels, (0, 0, .75, 1)));
        Assert.True(expected < Sprocket.NoBoard);
        foreach (bool live in new[] { true, false })
        {
            var measure = (Func<ImageBuffer?, double?>)typeof(MainViewModel)
                .GetMethod("PrepareBoardCutMeasurement", Private)!.Invoke(vm, [vm.CurrentFrame, null, live])!;
            Assert.Equal(expected, measure(source.Pixels));
        }
    }

    [Theory]
    [InlineData(ColorPipelineVersion.ManagedV2)]
    [InlineData(ColorPipelineVersion.DiV3)]
    public async Task RotatedCalibration_uses_the_same_raw_picture_for_single_batch_Deep_WB_and_AutoLevels(
        ColorPipelineVersion version)
    {
        // Independent file paths keep the frames on the whole-file decode path. Each
        // oriented rectangle below covers x=24..143, y=16..79 of the same sensor grid.
        (int Turns, bool H, bool V, (double X, double Y, double W, double H) Crop)[] cases =
        [
            (0, false, false, (.1, .1, .5, .4)),
            (1, false, false, (.5, .1, .4, .5)),
            (3, false, false, (.1, .4, .4, .5)),
            (2, false, false, (.4, .5, .5, .4)),
            (0, true,  false, (.4, .1, .5, .4)),
            (0, false, true,  (.1, .5, .5, .4)),
            (1, true,  false, (.1, .1, .4, .5)),
        ];
        var (project, frames) = CreateRoll(cases.Select(_ => (true, (string?)null)).ToArray());
        var image = Negative(0, false);
        for (int y = 16; y < 42; y++)
        for (int x = 24; x < 56; x++)
        {
            int i = (y * image.Width + x) * 3;
            float t = x < 38 ? .96f : .018f + (y - 16) * .001f;
            image.Data[i] = image.Data[i + 1] = image.Data[i + 2] = t;
        }
        for (int i = 0; i < cases.Length; i++)
        {
            TiffIO.ExportTiff16(image, frames[i].SourcePath);
            var p = frames[i].Params;
            (p.QuarterTurns, p.FlipH, p.FlipV, p.CropRect) = cases[i];
        }
        Project.Save(project, new Project.Data
        {
            ColorPipelineVersion = version, Meta = new() { InputType = "tiff", TiffIsLinear = true }, Frames = frames,
        });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await WaitForFrame(vm);
        await vm.AutoInvertFramesInRollAsync();
        var reference = vm.Frames[0].Params.Clone();
        Assert.NotEqual(new[] { 2d, 2d, 2d }, reference.DMaxPerChannel);

        T Invoke<T>(string name, params object[] args) =>
            (T)typeof(MainViewModel).GetMethod(name, Private)!.Invoke(vm, args)!;
        for (int i = 0; i < cases.Length; i++)
        {
            var frame = vm.Frames[i];
            Assert.Equal(reference.DMinPerChannel, frame.Params.DMinPerChannel);
            Assert.Equal(reference.DMaxPerChannel, frame.Params.DMaxPerChannel);
            if (vm.CurrentFrame != frame)
            {
                vm.HasImage = false; // No bitmap backend for outgoing thumbnail refresh.
                vm.CurrentFrame = frame;
                await WaitForFrame(vm);
            }
            var source = (WorkingFrame)typeof(MainViewModel).GetField("_previewWorking", Private)!.GetValue(vm)!;
            var expected = Geometry.ApplyCrop(source.Pixels, cases[0].Crop);
            Assert.Equal(expected.Data, Invoke<ImageBuffer>("AutoRegion").Data);
            Assert.Equal(expected.Data, Invoke<ImageBuffer>("AutoRegionStage1").Data);
            var deep = Invoke<FrameParams>("BuildDeepWbRenderParams", reference.DMaxPerChannel);
            var displayed = Geometry.ApplyOrientation(source.Pixels, deep.QuarterTurns, deep.FlipH, deep.FlipV);
            Assert.Equal(Geometry.ApplyCrop(displayed, cases[i].Crop).Data,
                Geometry.ApplyCrop(displayed, deep.CropRect!.Value).Data);

            vm.DMaxPerChannel = [2, 2, 2];
            vm.AutoDetectDMax();
            Assert.Equal(reference.DMaxPerChannel, vm.DMaxPerChannel);
            vm.DMaxPerChannel = [2, 2, 2];
            vm.AutoWbHigh();
            Assert.Equal(reference.DMaxPerChannel, vm.DMaxPerChannel);
            vm.DMaxPerChannel = [2, 2, 2];
            vm.AutoInvertCurrentFrame();
            Assert.Equal(reference.DMaxPerChannel, vm.DMaxPerChannel);
            Assert.Equal(reference.DMinPerChannel, vm.DMinPerChannel);

            // Compare every mask index on the output grid, including an additional
            // bilinear straighten and lens distortion on the combined orientation.
            if (i == cases.Length - 1) { vm.Rotation = 7; vm.DistortionK1 = .12; }
            var p = Invoke<FrameParams>("BuildParams");
            var optical = LensCorrections.ApplyDistortion(source.Pixels, p.DistortionK1);
            var oriented = Geometry.ApplyOrientation(optical, cases[i].Turns, cases[i].H, cases[i].V);
            var raw = Geometry.ApplyCrop(Geometry.ApplyRotation(oriented, p.Rotation), cases[i].Crop);
            var keep = FilmBase.HighDensityKeepMask(raw, .9);
            Assert.Contains(false, keep);
            Assert.Contains(true, keep);
            Assert.Equal(keep, Invoke<bool[]>("AutoLevelsKeepMask", source.Pixels, p));
            p.BlackPoint = 0;
            p.WhitePoint = 1;
            var pos = Pipeline.ProcessFrame(source.Pixels, p, version);
            Assert.Equal((raw.Width, raw.Height), (pos.Width, pos.Height));
            var levels = ((double Black, double White))typeof(MainViewModel)
                .GetMethod("LevelsPercentiles", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [pos.Data, .001, .999, keep])!;
            vm.AutoLevels();
            Assert.Equal(WbMath.BlackPointToSlider(Math.Clamp(levels.Black, 0, .5)), vm.Black, 9);
            Assert.Equal(WbMath.WhitePointToSlider(Math.Clamp(levels.White, .5, 1)), vm.White, 9);
        }
    }

    [Fact]
    public async Task Switching_frames_preserves_each_DI_grade_without_live_controls()
    {
        var (project, frames) = CreateRoll([(false, null), (false, null)]);
        foreach (var frame in frames) frame.Params.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        frames[0].Params.PrintExposureEv = 0.5;
        frames[0].Params.PrinterLights = [1, -2, 3];
        frames[1].Params.PrintExposureEv = -1;
        Project.Save(project, new Project.Data
        {
            ColorPipelineVersion = ColorPipelineVersion.DiV3,
            Meta = new() { InputType = "tiff", TiffIsLinear = true }, Frames = frames,
        });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await WaitForFrame(vm);
        Assert.Contains("DiV3", vm.ColorPipelineDiagnostic);
        foreach (int i in new[] { 0, 1, 0 })
        {
            if (vm.CurrentFrame != vm.Frames[i])
            {
                vm.CurrentFrame = vm.Frames[i];
                await WaitForFrame(vm);
            }
            var live = vm.RenderParamsForTest();
            Assert.Equal(frames[i].Params.PrintExposureEv, live.PrintExposureEv);
            Assert.Equal(frames[i].Params.PrinterLights, live.PrinterLights);
        }
    }

    [Fact]
    public async Task Roll_batch_matches_each_frames_auto_and_undoes_together()
    {
        var (project, frames) = CreateRoll([(true, null), (false, null), (false, ".tif")], cropped: true);
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await WaitForFrame(vm);
        Assert.Equal(3, vm.Frames.Count);
        var current = vm.CurrentFrame;

        void CancelOnProgress(object? sender, PropertyChangedEventArgs e)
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

    [Fact]
    public async Task Corrupt_raw_reference_does_not_block_other_frames()
    {
        var (project, frames) = CreateRoll([(false, null), (false, null), (false, ".rw2")]);
        var settings = Settings.Current;
        var previousBackend = settings.DecodeBackend;
        // Auto may rescue a failed RAW decode with Adobe DNG Converter on Windows.
        settings.DecodeBackend = RawDecode.RawBackend.LibRaw;
        try
        {
            Assert.Throws<LibRawException>(() => ImageIo.LoadLinear(frames[^1].SourcePath));
            using var vm = new MainViewModel();
            await vm.OpenProjectAsync(project);
            await WaitForFrame(vm);
            Assert.Equal(3, vm.Frames.Count);

            await vm.AutoInvertFramesInRollAsync();

            Assert.All(vm.Frames.Take(2), frame => Assert.True(frame.HasCalibration));
            AssertCalibrationEquals(frames[^1].Params, vm.Frames[^1].Params);
            Assert.Contains(vm.Frames[^1].FileName, vm.StatusText);
        }
        finally { settings.DecodeBackend = previousBackend; }
    }

    [Fact]
    public async Task Stale_board_reference_discards_dependent_results_and_keeps_valid_undo_and_redo()
    {
        var (project, frames) = CreateRoll([(false, null), (true, null), (false, null), (false, null)], lastHasBoard: true);
        string referencePath = frames[^1].SourcePath;
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await WaitForFrame(vm);
        Assert.Equal(4, vm.Frames.Count);
        var original = vm.Frames.Select(frame => frame.Params.Clone()).ToArray();
        var measuredSource = SourceStamp.Capture(referencePath);

        await RunBatchWithLastFrameAction(vm, () => File.SetLastWriteTimeUtc(referencePath,
            new DateTime(measuredSource.ModifiedTicks, DateTimeKind.Utc).AddSeconds(2)));

        Assert.False(measuredSource.IsCurrent);
        Assert.Contains(vm.Frames[^1].FileName, vm.StatusText, StringComparison.OrdinalIgnoreCase);
        AssertCalibrationEquals(original[0], vm.Frames[0].Params);
        AssertCalibrationEquals(original[2], vm.Frames[2].Params);
        Assert.True(vm.Frames[1].HasCalibration); // Manual sprocket threshold has no board-reference dependency.
        Assert.True(vm.Frames[3].HasCalibration); // The final frame measures its fresh revision as the target.
        var calibrated = vm.Frames.Select(frame => frame.Params.Clone()).ToArray();

        Assert.True(vm.CanUndo);
        vm.Undo();
        await WaitForFrame(vm);
        for (int i = 0; i < original.Length; i++) AssertCalibrationEquals(original[i], vm.Frames[i].Params);

        Assert.True(vm.CanRedo);
        vm.Redo();
        await WaitForFrame(vm);
        for (int i = 0; i < calibrated.Length; i++) AssertCalibrationEquals(calibrated[i], vm.Frames[i].Params);
    }

    [Fact]
    public async Task Changed_calibration_source_discards_only_its_pending_result()
    {
        var (project, _) = CreateRoll([(true, null), (true, null), (true, null)]);
        string calibrationPath = Path.Combine(Path.GetDirectoryName(project)!, "decouple.txt");
        File.WriteAllText(calibrationPath, "original calibration");
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await WaitForFrame(vm);
        var affected = vm.Frames[1];
        affected.Params.DecoupleMatrix = CalibrationSources.Track(new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } },
            new SourceSnapshot(new[] { calibrationPath }));
        var original = affected.Params.Clone();

        await RunBatchWithLastFrameAction(vm, () => File.AppendAllText(calibrationPath, "changed"));

        AssertCalibrationEquals(original, affected.Params);
        Assert.True(vm.Frames[0].HasCalibration);
        Assert.True(vm.Frames[2].HasCalibration);
        Assert.Contains(Path.GetFileName(calibrationPath), vm.StatusText, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task RunBatchWithLastFrameAction(MainViewModel vm, Action action)
    {
        void OnProgress(object? sender, PropertyChangedEventArgs e)
        {
            // Progress for the final frame is raised after results for the earlier frames are ready.
            if (e.PropertyName == nameof(vm.LongTaskStatus) && vm.LongTaskStatus.Contains(vm.Frames[^1].FileName))
                action();
        }
        vm.PropertyChanged += OnProgress;
        try { await vm.AutoInvertFramesInRollAsync(); }
        finally { vm.PropertyChanged -= OnProgress; }
    }

    private static void AssertCalibrationEquals(FrameParams expected, FrameParams actual)
    {
        Assert.Equal(expected.DMinPerChannel, actual.DMinPerChannel);
        Assert.Equal(expected.DMaxPerChannel, actual.DMaxPerChannel);
        Assert.Equal(expected.BlackPoint, actual.BlackPoint);
        Assert.Equal(expected.WhitePoint, actual.WhitePoint);
    }

    private static (string Path, List<Project.Frame> Frames) CreateRoll(
        (bool SprocketEnabled, string? CorruptExtension)[] specs, bool cropped = false, bool lastHasBoard = false)
    {
        string folder = Path.Combine(TestDataIsolation.Root, "auto-each-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var frames = new List<Project.Frame>();
        for (int index = 0; index < specs.Length; index++)
        {
            var (sprocketEnabled, corruptExtension) = specs[index];
            string path = Path.Combine(folder, $"frame{index}{corruptExtension ?? ".tif"}");
            if (corruptExtension is null)
            {
                bool withBoard = lastHasBoard && index == specs.Length - 1;
                var negative = Negative(index, withBoard);
                if (withBoard) Assert.True(Sprocket.EstimateSprocketThreshold(negative) < Sprocket.NoBoard);
                TiffIO.ExportTiff16(negative, path);
            }
            else
            {
                File.WriteAllText(path, "unreadable image");
            }
            frames.Add(new()
            {
                SourcePath = path,
                Params = new()
                {
                    CropRect = cropped ? (0.05 + 0.1 * index, 0.05, 0.7, 0.9) : null,
                    SprocketEnabled = sprocketEnabled,
                    SprocketThreshold = sprocketEnabled ? 0.9 : null,
                    ExposureEv = index + 0.25,
                    BlackPoint = WbMath.BlackSliderToPoint(0.1),
                    WhitePoint = WbMath.WhiteSliderToPoint(-0.1),
                },
            });
        }
        string project = Path.Combine(folder, "roll.ncproj");
        Project.Save(project, new Project.Data { Meta = new() { InputType = "tiff", TiffIsLinear = true }, Frames = frames });
        return (project, frames);
    }

    private static async Task WaitForFrame(MainViewModel vm)
    {
        for (int i = 0; i < 400 && vm.IsBusy; i++) await Task.Delay(25);
        Assert.True(vm.HasImage && !vm.IsBusy);
        await vm.ScheduledRenderTask;
    }

    private static ImageBuffer Negative(int index, bool withBoard)
    {
        var pixels = new ImageBuffer(240, 160);
        for (int y = 0; y < pixels.Height; y++)
        for (int x = 0; x < pixels.Width; x++)
        {
            int offset = 3 * (y * pixels.Width + x);
            if (withBoard && x < 24)
            {
                pixels.Data[offset] = pixels.Data[offset + 1] = pixels.Data[offset + 2] = 0.94f;
                continue;
            }
            float t = x < 8 || x >= pixels.Width - 8 ? 1
                : 0.12f + (0.58f + 0.16f * index) * x / pixels.Width * (0.6f + 0.4f * y / pixels.Height);
            pixels.Data[offset] = 0.74f * t;
            pixels.Data[offset + 1] = 0.53f * t;
            pixels.Data[offset + 2] = (0.33f + 0.07f * index) * t;
        }
        return pixels;
    }
}
