using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class PerFrameLutAndModeIsolationTests
{
    [Fact]
    public async Task Workflow_switch_keeps_each_finish_and_sync_only_touches_active_groups()
    {
        using var vm = await PhaseBRoll.Open();
        vm.Vibrance = .45; vm.Contrast = .3; vm.Black = .25; vm.White = -.25;
        vm.Shadows = -.1; vm.Highlights = .2; vm.Saturation = .35;
        vm.SetCurves([(.25, .4)], [], [], [], true);
        vm.CopyScene();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.PasteSceneToCurrent();
        Assert.Equal(0, vm.Black);
        vm.PrintContrast = .6; vm.Black = -.4; vm.White = .5; vm.Saturation = -.2;
        vm.SetCurves([], [(.2, .3)], [], [], false);
        vm.PrintLutIndex = 1;
        vm.PrintLutOutputIndex = 2;
        var di = vm.RenderParamsForTest();
        Assert.NotEmpty(di.PrintLut);
        Assert.Empty(vm.Frames[1].Params.PrintLut);
        Assert.Empty(vm.Frames[1].Params.PrintLutOutput);
        vm.Sync.DiPrintLut = false;
        vm.ApplySceneToTargets();
        Assert.Equal(.6, vm.Frames[1].Params.PrintContrast);
        Assert.Empty(vm.Frames[1].Params.PrintLut);
        Assert.Equal(0, vm.Frames[1].Params.Vibrance);
        vm.ApplyPrintLutToRoll();
        Assert.Equal(di.PrintLut, vm.Frames[1].Params.PrintLut);
        Assert.Equal(di.PrintLutOutput, vm.Frames[1].Params.PrintLutOutput);
        vm.Undo();
        Assert.Empty(vm.Frames[1].Params.PrintLut);
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        Assert.Equal((.45, .3, .25, -.25), (vm.Vibrance, vm.Contrast, vm.Black, vm.White));
        Assert.Equal((-.1, .2, .35), (vm.Shadows, vm.Highlights, vm.Saturation));
        Assert.Single(vm.RenderParamsForTest().CurvePointsM);
        vm.ApplySceneToRoll();
        Assert.Equal(.45, vm.Frames[1].Params.Vibrance);
        Assert.Equal(.6, vm.Frames[1].Params.PrintContrast);
        vm.ResetAdjustments();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        Assert.Equal((.6, -.4, .5, -.2), (vm.PrintContrast, vm.Black, vm.White, vm.Saturation));
        Assert.Single(vm.RenderParamsForTest().CurvePointsR);
        vm.ResetAdjustments();
        Assert.Equal(di.PrintLut, vm.RenderParamsForTest().PrintLut);
        Assert.False(vm.HasNonNeutralDiPrintGrade);
        vm.Black = .15;
        vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
        Assert.True(vm.IsDarkroomWorkflow);
        Assert.Equal(0, vm.Black);
        vm.Black = -.35;
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        Assert.Equal(0, vm.Black);
        vm.Black = .5;
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        Assert.Equal(.15, vm.Black, 8);
        vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
        Assert.Equal(-.35, vm.Black, 8);
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        Assert.Equal(.5, vm.Black, 8);
    }

    [Fact]
    public async Task Picker_writes_only_to_original_frame_after_switch()
    {
        using var vm = await PhaseBRoll.Open();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        string cube = Path.ChangeExtension(vm.Frames[0].Path, "cube");
        File.WriteAllLines(cube, ["# Input: Cineon", "# Display: sRGB", "LUT_3D_SIZE 2", "0 0 0", "1 0 0", "0 1 0", "1 1 0", "0 0 1", "1 0 1", "0 1 1", "1 1 1"]);
        var picker = new TaskCompletionSource<string?>();
        vm.PickFileAsync = () => picker.Task;
        var pending = vm.PickPrintLutAsync();
        vm.CurrentFrame = vm.Frames[1];
        await PhaseBRoll.Settle(vm);
        picker.SetResult(cube);
        await pending;
        Assert.Equal(cube, vm.Frames[0].Params.PrintLut);
        Assert.Empty(vm.RenderParamsForTest().PrintLut);
        vm.Undo();
        Assert.Empty(vm.Frames[0].Params.PrintLut);
    }

    [Fact]
    public async Task Offline_LUT_only_blocks_its_own_finished_export()
    {
        using var vm = await PhaseBRoll.Open();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        var other = vm.Frames[1];
        other.Params.PrintLut = Path.ChangeExtension(other.Path, "missing.cube");
        Assert.True(vm.HasProjectDependencyWarning);
        Assert.True(vm.CanExportTargets([vm.Frames[0]], ExportDeliveryIntent.Finished, out _));
        Assert.False(vm.CanExportTargets([other], ExportDeliveryIntent.Finished, out var error));
        Assert.Contains("LUT", error);
        foreach (var intent in new[] { ExportDeliveryIntent.SceneLinearDng, ExportDeliveryIntent.CineonBase, ExportDeliveryIntent.CineonGraded })
        {
            Assert.True(vm.CanExportTargets([other], intent, out _));
            var opt = new ExportOptions { DeliveryIntent = intent, IncludeDiPrintGradeInHandoff = false };
            bool scene = intent == ExportDeliveryIntent.SceneLinearDng;
            Assert.Equal(scene ? "dng" : "tif", opt.Clone().Extension);
            Assert.Equal(scene, ExportIccUiPolicy.Resolve(ColorSpaces.Srgb, false, false, deliveryIntent: intent).EmbedIcc);
            Assert.False(opt.Clone().IncludeDiPrintGradeInHandoff);
        }
        vm.CurrentFrame = other;
        await PhaseBRoll.Settle(vm);
        foreach (var intent in new[] { ExportDeliveryIntent.CineonBase, ExportDeliveryIntent.SceneLinearDng })
        {
            var options = new ExportOptions { DeliveryIntent = intent, KeepSourceExif = false };
            string path = $"{other.Path}.{options.Extension}";
            await vm.ExportAsync(path, options);
            Assert.True(File.Exists(path), vm.StatusText);
        }
    }

    [Fact]
    public async Task Batch_handoff_records_the_resolved_intent_and_excludes_unused_luts_from_retry()
    {
        string path = PhaseBRoll.Source();
        string project = Path.ChangeExtension(path, "ncproj");
        string missing = Path.ChangeExtension(path, "cube");
        var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, PrintLut = missing, PrintContrast = .7 };
        Project.Save(project, new Project.Data { Frames = [new() { SourcePath = path, Params = p }] });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await PhaseBRoll.Settle(vm);
        var options = new ExportOptions { ExportLinear = true, IncludeDiPrintGradeInHandoff = false, KeepSourceExif = false };
        await vm.ExportRollAsync(path + "-batch", options);
        Assert.NotNull(vm.LastBatchExportJob);
        Assert.Equal(BatchExportState.Completed, Assert.Single(vm.LastBatchExportJob.Items).State);
        var saved = BatchExportStore.Load(project);
        Assert.True(saved.HasValue);
        Assert.Equal(ExportDeliveryIntent.CineonBase, saved.Value.State.DeliveryIntent);
        Assert.False(saved.Value.State.IncludeDiPrintGradeInHandoff);
        Assert.DoesNotContain(missing, saved.Value.State.ReferenceFingerprints.Keys);
        Assert.Null(saved.Value.Blocked);
    }

    [Fact]
    public async Task Picker_abandons_a_changed_workflow()
    {
        using var vm = await PhaseBRoll.Open();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        var picker = new TaskCompletionSource<string?>();
        vm.PickFileAsync = () => picker.Task;
        var pending = vm.PickPrintLutAsync();
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        picker.SetResult("not-used.cube");
        await pending;
        Assert.All(vm.Frames, f => Assert.Empty(f.Params.PrintLut));
    }
}
