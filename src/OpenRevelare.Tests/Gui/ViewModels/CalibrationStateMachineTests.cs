using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class CalibrationStateMachineTests
{
    [Fact]
    public async Task Lock_refuses_calibration_commands_but_allows_frame_and_grade_changes()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterFilmCalibration();
        Assert.Equal(EditScope.Calibration, vm.ActiveEditScope);
        vm.DMinR = .1;
        vm.CopyCalibration();
        vm.DMinR = .2;
        vm.ExitFilmCalibration(true);
        Assert.True(vm.IsDevelopOpen && !vm.ShowLibrary && !vm.CanEditCalibration);
        int revision = vm.CalibrationRevision;
        var physical = PreviewParametersKey.CreateFilm(vm.RenderParamsForTest());
        var revertedNotifications = new List<string?>();
        vm.PropertyChanged += (_, e) => revertedNotifications.Add(e.PropertyName);
        vm.TBaseR = .6; vm.TBaseG = .6; vm.TBaseB = .6;
        vm.DMinR = vm.DMinG = vm.DMinB = .3;
        vm.DMaxR = vm.DMaxG = vm.DMaxB = 3;
        vm.DMinLevel = .8; vm.DMaxLevel = 2.1; vm.EndpointTemp = 30; vm.EndpointTint = 40;
        vm.ChromaScaleR = vm.ChromaScaleG = vm.ChromaScaleB = 2;
        vm.SprocketEnabled = true; vm.SprocketThreshold = .8;
        Assert.Contains(nameof(MainViewModel.DMinR), revertedNotifications);
        Assert.Contains(nameof(MainViewModel.SprocketEnabled), revertedNotifications);
        Assert.True(revertedNotifications.Count(n => n == nameof(MainViewModel.DMinR)) >= 2);
        vm.SampleFilmBase((0, 0, 1, 1)); vm.SampleDMax((0, 0, 1, 1)); vm.SampleNeutralGrey((0, 0, 1, 1));
        vm.AutoFilmBase(); vm.AutoWbHigh(); vm.AutoDetectDMax(); vm.AutoInvertCurrentFrame();
        await vm.AutoInvertRollCommandAsync(); await vm.AutoInvertFramesInRollAsync();
        vm.EnableFrameCalibrationOverride(); vm.RestoreCurrentFrameToRollBaseline(); vm.ApplyCurrentCalibrationToRollBaseline();
        vm.Frames[1].IsSelected = true;
        vm.PasteCalibrationToCurrent(); vm.PasteCalibrationToSelected(); vm.ApplyCalibrationToRoll(); vm.ApplyCalibrationToTargets();
        int calls = 0;
        vm.DeepWbRunnerOverride = p => { calls++; return (p, p); };
        await vm.AutoRollSlopeAiAsync();
        Assert.Equal(0, calls);
        Assert.Equal(physical, PreviewParametersKey.CreateFilm(vm.RenderParamsForTest()));
        Assert.Equal(revision, vm.CalibrationRevision);
        Assert.Equal(0, vm.OverriddenFrameCount);
        vm.Vibrance = .7; vm.CurrentFrame = vm.Frames[1];
        await PhaseBRoll.Settle(vm);
        Assert.Equal(.7, vm.Frames[0].Params.Vibrance);
        Assert.Equal(.2, vm.DMinR);
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.StepPrinterLight(1, 32);
        Assert.Equal(24, vm.PrinterLightG);
        Assert.True(vm.CalibrationLocked);
    }

    [Fact]
    public async Task Baseline_rescue_and_lock_survive_history_append_and_project_reload()
    {
        using var vm = await PhaseBRoll.Open();
        vm.DMaxR = 2.3;
        int revision = vm.CalibrationRevision;
        Assert.Equal(2.3, vm.Frames[1].Params.DMaxPerChannel[0]);
        vm.EnableFrameCalibrationOverride();
        vm.DMaxR = 3.1;
        Assert.Equal(CalibrationScope.FrameRescue, vm.ActiveCalibrationScope);
        Assert.Equal(revision, vm.CalibrationRevision);
        vm.RestoreCurrentFrameToRollBaseline();
        Assert.Equal(2.3, vm.DMaxR);
        vm.Undo();
        Assert.Equal(3.1, vm.DMaxR);
        Assert.True(vm.CurrentFrame!.HasFrameOverride);
        vm.Redo();
        Assert.False(vm.CurrentFrame.HasFrameOverride);
        vm.Undo();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.PrintLutIndex = 1; vm.PrintContrast = .3; vm.Black = .25;
        vm.LockCalibration(); vm.Undo();
        Assert.False(vm.CalibrationLocked);
        vm.Redo();
        Assert.True(vm.CalibrationLocked);
        await vm.AddImagesAsync([PhaseBRoll.Source()]);
        var added = vm.Frames[^1];
        Assert.False(added.HasFrameOverride);
        Assert.Equal(2.3, added.Params.DMaxPerChannel[0]);
        Assert.Empty(added.Params.PrintLut);
        Assert.True(added.Params.ActiveFinish.IsNeutral);
        string project = Path.ChangeExtension(added.Path, "ncproj");
        var ids = vm.Frames.Select(f => f.PhysicalFrameId).ToArray();
        Assert.True(await vm.SaveProjectAsync(project), vm.StatusText);
        using var reopened = new MainViewModel();
        await reopened.OpenProjectAsync(project);
        await PhaseBRoll.Settle(reopened);
        Assert.Equal(ids, reopened.Frames.Select(f => f.PhysicalFrameId));
        Assert.True(reopened.CalibrationLocked && reopened.IsCinemaDiWorkflow);
        Assert.Equal(revision, reopened.CalibrationRevision);
        Assert.Equal(1, reopened.OverriddenFrameCount);
        Assert.Equal(3.1, reopened.DMaxR, 8);
        Assert.Equal(.25, reopened.Black, 8);
    }

    [Fact]
    public async Task Real_strip_cells_and_creative_copies_have_distinct_identity_rules()
    {
        string path = PhaseBRoll.Source();
        using var vm = new MainViewModel();
        vm.SetSplitPlans([(path, new (double, double, double, double)[] { (0, 0, .5, 1), (.5, 0, .5, 1) })]);
        await vm.LoadRollAsync([path]);
        await PhaseBRoll.Settle(vm);
        var first = vm.Frames[0];
        Assert.NotEqual(first.PhysicalFrameId, vm.Frames[1].PhysicalFrameId);
        var copy = RollFrame.MakeVirtualCopy(first);
        Assert.Equal(first.PhysicalFrameId, copy.PhysicalFrameId);
        Assert.NotEqual(first.FrameId, copy.FrameId);
        Assert.Equal(vm.Frames, MainViewModel.SlopeSamples([first, copy, vm.Frames[1]]));
    }

    [Fact]
    public async Task Physical_auto_preserves_the_grade_and_creates_rescues()
    {
        using var vm = await PhaseBRoll.Open();
        vm.Black = .2; vm.White = -.1; vm.Highlights = .4;
        vm.AutoInvertCurrentFrame();
        Assert.Equal("single_frame_auto", vm.CurrentFrame!.Params.CalibrationOverride?.Reason);
        await vm.AutoInvertFramesInRollAsync();
        Assert.All(vm.Frames, f => Assert.Equal("per_frame_auto", f.Params.CalibrationOverride?.Reason));
        Assert.Equal((.2, -.1, .4), (vm.Black, vm.White, vm.Highlights));
    }

    [Fact]
    public async Task Old_projects_keep_divergent_physical_endpoints_after_baseline_is_serialized()
    {
        string input = PhaseBRoll.Source();
        string project = Path.ChangeExtension(input, "ncproj");
        Project.Save(project, new Project.Data
        {
            Frames = [new() { SourcePath = input }, new() { SourcePath = PhaseBRoll.Source(),
                Params = new() { DMaxPerChannel = [2.4, 2.5, 2.6] } }],
        });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await PhaseBRoll.Settle(vm);
        Assert.False(vm.Frames[0].HasFrameOverride);
        Assert.True(vm.Frames[1].HasFrameOverride);
        vm.EnterFilmCalibration();
        vm.SprocketEnabled = true;
        vm.SprocketThreshold = .8;
        Assert.False(vm.Frames[1].Params.SprocketEnabled);
        string copy = project + ".ncproj";
        Assert.True(await vm.SaveProjectAsync(copy), vm.StatusText);
        await vm.OpenProjectAsync(copy);
        await PhaseBRoll.Settle(vm);
        Assert.Equal(new[] { 2.4, 2.5, 2.6 }, vm.Frames[1].Params.DMaxPerChannel);
        Assert.True(vm.SprocketEnabled);
    }

    [Fact]
    public async Task Applying_an_auto_baseline_keeps_the_rescue_and_both_finishes()
    {
        using var vm = await PhaseBRoll.Open();
        vm.Black = .2; vm.White = -.4;
        vm.Frames[1].Params.BlackPoint = .06;
        vm.Frames[1].Params.CinemaDiSettings.Finish.Saturation = .2;
        vm.EnableFrameCalibrationOverride();
        vm.DMaxR = 2.7;
        var other = vm.Frames[1];
        typeof(MainViewModel).GetMethod("ApplyAutoChainToRoll",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(vm, null);
        Assert.True(vm.IsCurrentFrameCalibrationOverridden);
        Assert.Equal(2.7, other.Params.DMaxPerChannel[0]);
        Assert.Equal(.06, other.Params.BlackPoint);
        Assert.Equal(.2, other.Params.CinemaDiSettings.Finish.Saturation);
        Assert.Equal((.2, -.4), (vm.Black, vm.White));
    }
}

internal static class PhaseBRoll
{
    internal static string Source()
    {
        var image = new ImageBuffer(96, 64);
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
        for (int c = 0; c < 3; c++)
        {
            int i = (y * image.Width + x) * 3 + c;
            image.Data[i] = x < 8 ? .91f : .025f + ((x + c * y / 4) % 70) * .01f;
        }
        var path = Path.Combine(TestDataIsolation.Root, $"phase-b-{Guid.NewGuid():N}.tif");
        TiffIO.ExportTiff16(image, path);
        return path;
    }

    internal static async Task<MainViewModel> Open()
    {
        var vm = new MainViewModel(() => 2L << 30);
        ((OpenRevelare.Application.IRuntimeMemoryParticipant)vm).ApplyLimits(
            OpenRevelare.Application.RuntimeMemoryPolicy.Resolve(OpenRevelare.Application.MemoryProfile.Auto, 16L << 30));
        await vm.LoadRollAsync([Source(), Source()]);
        await Settle(vm);
        return vm;
    }

    internal static async Task Settle(MainViewModel vm)
    {
        for (int i = 0; i < 400 && vm.IsBusy; ++i) await Task.Delay(25);
        Assert.True(vm.HasImage && !vm.IsBusy, vm.StatusText);
        await vm.ScheduledRenderTask.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
