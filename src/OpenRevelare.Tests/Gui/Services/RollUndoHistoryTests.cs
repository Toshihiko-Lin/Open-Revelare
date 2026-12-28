using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class RollUndoHistoryTests
{
    private int _generation;

    private RollUndoHistory History(List<RollFrame> frames, RollFrame owner)
    {
        var history = new RollUndoHistory(frames, () => owner, _ => { },
            () => new(false, null, null, 0, new(), RenderWorkflowMode.Modern),
            snapshot => snapshot.RestoreFrames(), (_, _) => { }, () => ref _generation, () => { });
        history.SetUndoBaseline();
        return history;
    }

    [Fact]
    public void Single_frame_commits_share_299_grades_and_restores_never_lend_mutable_values()
    {
        var frames = Enumerable.Range(0, 300).Select(i => new RollFrame($"{i}.tif")).ToList();
        var owner = frames[157];
        using var history = History(frames, owner);
        var original = history.Committed!;
        owner.Params.ExposureEv = .25;
        owner.Params.WbGains[0] = 1.5;
        frames[2].IsSelected = true;
        history.MarkEdit(true, owner);
        history.CommitUndo();
        var first = history.Committed!;
        for (int i = 0; i < frames.Count; i++)
            Assert.Equal(i != 157, first.SharesParametersWith(original, i));

        owner.Params.ExposureEv = .75;
        owner.Params.WbGains[0] = 2;
        history.MarkEdit(true, owner);
        history.CommitUndo();
        Assert.True(history.Undo());
        Assert.Equal(.25, owner.Params.ExposureEv);
        Assert.Equal(1.5, owner.Params.WbGains[0]);
        Assert.True(frames[2].IsSelected);

        // Hold onto a restored live array across navigation and mutate it afterwards.
        var restored = owner.Params;
        var shared = frames[2].Params;
        Assert.True(history.Undo());
        restored.WbGains[0] = shared.WbGains[0] = 99;
        Assert.False(frames[2].IsSelected);
        Assert.Equal(1, owner.Params.WbGains[0]);
        Assert.Equal(1, frames[2].Params.WbGains[0]);
        Assert.True(history.Redo());
        Assert.Equal(1.5, owner.Params.WbGains[0]);
        Assert.Equal(1, frames[2].Params.WbGains[0]);
        Assert.True(history.Redo());
        Assert.Equal(.75, owner.Params.ExposureEv);
        Assert.Equal(2, owner.Params.WbGains[0]);
    }

    [Theory]
    [InlineData("broadcast")]
    [InlineData("second owner")]
    [InlineData("background completion")]
    [InlineData("reorder")]
    public void Mixed_edits_never_reuse_stale_grades(string change)
    {
        var a = new RollFrame("a.tif");
        var b = new RollFrame("b.tif");
        var frames = new List<RollFrame> { a, b };
        using var history = History(frames, a);
        var before = history.Committed!;
        a.Params.CropRect = (.1, 0, .8, 1);
        history.MarkEdit(true, a);
        b.Params.DMinPerChannel[0] = .2;
        switch (change)
        {
            case "broadcast": history.MarkEdit(true); break;
            case "second owner": history.MarkEdit(true, b); break;
            case "background completion": history.InvalidateSharing(); break;
            case "reorder": frames.Reverse(); break;
        }
        history.MarkEdit(true, a);
        history.CommitUndo();
        var after = history.Committed!;
        Assert.False(after.SharesParametersWith(before, 0));
        Assert.False(after.SharesParametersWith(before, 1));
        a.Params.CropRect = null;
        b.Params.DMinPerChannel[0] = 0;
        after.RestoreFrames();
        Assert.NotNull(a.Params.CropRect);
        Assert.Equal(.2, b.Params.DMinPerChannel[0]);
    }

    [Fact]
    public void History_keeps_eighty_steps_and_a_new_edit_discards_redo()
    {
        var frame = new RollFrame("a.tif");
        using var history = History([frame], frame);
        for (int i = 1; i <= 85; i++)
        {
            frame.Params.ExposureEv = i;
            history.MarkEdit(true, frame);
            history.CommitUndo();
        }
        Assert.Equal(80, history.UndoCount);
        for (int i = 0; i < 80; i++) Assert.True(history.Undo());
        Assert.False(history.Undo());
        Assert.Equal(5, frame.Params.ExposureEv);
        Assert.True(history.Redo());
        Assert.Equal(6, frame.Params.ExposureEv);
        frame.Params.ExposureEv = 2;
        history.MarkEdit(true, frame);
        history.CommitUndo();
        Assert.False(history.Redo());
    }

    [Fact]
    public async Task Live_slider_drag_commits_one_shared_step_on_release()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        var history = (RollUndoHistory)typeof(OpenRevelare.Gui.ViewModels.MainViewModel)
            .GetField("_history", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(vm)!;
        vm.BeginInteractive();
        var before = history.Committed!;
        int depth = history.UndoCount;
        vm.ExposureEv = .2;
        vm.ExposureEv = .4;
        Assert.Same(before, history.Committed);
        vm.EndInteractive();
        Assert.Equal(depth + 1, history.UndoCount);
        Assert.False(history.Committed!.SharesParametersWith(before, 0));
        Assert.True(history.Committed.SharesParametersWith(before, 1));
        await PhaseBRoll.Settle(vm);
    }

    [Fact]
    public async Task Paste_sync_workflow_and_calibration_restore_the_other_frame()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        vm.Sync.SceneExposure = true;
        var other = vm.Frames[1];
        double initial = other.Params.ExposureEv;
        vm.ExposureEv = .35;
        vm.CopyScene();
        other.IsSelected = true;
        vm.PasteSceneToSelected();
        Assert.Equal(.35, other.Params.ExposureEv);
        vm.Undo();
        Assert.Equal(initial, other.Params.ExposureEv);
        vm.Redo();
        Assert.Equal(.35, other.Params.ExposureEv);
        vm.ExposureEv = .6;
        vm.ApplySceneToRoll();
        Assert.Equal(.6, other.Params.ExposureEv);
        vm.Undo();
        Assert.Equal(.35, other.Params.ExposureEv);
        vm.Redo();
        Assert.Equal(.6, other.Params.ExposureEv);

        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.Undo();
        Assert.Equal(RenderWorkflowMode.Modern, other.Params.RenderWorkflow);
        vm.Redo();
        Assert.Equal(RenderWorkflowMode.CinemaDi, other.Params.RenderWorkflow);
        vm.EnterFilmCalibration();
        vm.UnlockCalibration();
        double dmin = other.Params.DMinPerChannel[0];
        vm.DMinR = .17;
        Assert.Equal(.17, other.Params.DMinPerChannel[0]);
        vm.Undo();
        Assert.Equal(dmin, other.Params.DMinPerChannel[0]);
        vm.Redo();
        Assert.Equal(.17, other.Params.DMinPerChannel[0]);
    }
}
