using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;
using Xunit.Abstractions;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public class R26StandardPolishTests(ITestOutputHelper output)
{
    private static void Layout(MainWindow w)
    {
        w.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
    }

    private static void Click(MainWindow w, Control control)
    {
        control.BringIntoView();
        Layout(w);
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), w)!.Value;
        w.MouseMove(center);
        w.MouseDown(center, MouseButton.Left);
        w.MouseUp(center, MouseButton.Left);
        Layout(w);
    }

    private static MainWindow Open(MainViewModel vm)
    {
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        var w = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        w.Show();
        Layout(w);
        return w;
    }

    [AvaloniaFact]
    public async Task Standard_resizes_and_preserves_manual_choices_across_Cinema()
    {
        using var vm = await PhaseBRoll.Open();
        vm.Notes.FilmStock = "Portra 400";
        vm.Notes.Format = "35mm";
        var w = Open(vm);
        try
        {
            foreach (var (width, height, colourExpanded, curvesExpanded) in new[]
                { (1000, 700, false, false), (1280, 800, true, false),
                  (1440, 900, true, false), (1920, 1080, true, true) })
            {
                (w.Width, w.Height) = (width, height);
                Layout(w);
                Assert.Equal(new Size(width, height), w.Bounds.Size);
                Assert.Equal(colourExpanded, w.FinishingColourSection.IsExpanded);
                Assert.Equal(curvesExpanded, w.WorkflowCurves.IsExpanded);
                Assert.False(w.ColorBalanceSection.IsExpanded);
                Assert.True(w.StandardContextStrip.IsEffectivelyVisible);
                Assert.Equal(25, w.StandardContextStrip.Bounds.Height);
                Assert.True(w.CompareBeforeBtn.IsEffectivelyVisible);
                Assert.True(w.PreviewViewport.Bounds.Height >= 256);
                Assert.True(w.PanelScroll.Extent.Width <= w.PanelScroll.Viewport.Width + 1);
                output.WriteLine($"{w.Bounds.Size} viewer {w.PreviewViewport.Bounds.Size} inspector {w.InspectorWorkspace.Bounds.Width} scroll {w.PanelScroll.Extent} / {w.PanelScroll.Viewport}");
            }
            (w.Width, w.Height) = (1440, 700);
            Layout(w);
            Assert.False(w.FinishingColourSection.IsExpanded);
            Assert.False(w.WorkflowCurves.IsExpanded);
            foreach (bool expanded in new[] { true, false })
            {
                w.FinishingColourSection.IsExpanded = expanded;
                w.WorkflowCurves.IsExpanded = expanded;
                foreach (int height in new[] { 700, 800, 900, 1080 })
                {
                    w.Height = height;
                    Layout(w);
                    Assert.Equal(expanded, w.FinishingColourSection.IsExpanded);
                    Assert.Equal(expanded, w.WorkflowCurves.IsExpanded);
                    vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
                    Layout(w);
                    Assert.Same(w.WorkflowCurves, w.DiCurvesHost.Child);
                    Assert.True(w.WorkflowCurves.IsExpanded);
                    vm.RenderWorkflow = RenderWorkflowMode.Modern;
                    Layout(w);
                    Assert.Same(w.WorkflowCurves, w.StandardCurvesHost.Child);
                    Assert.Equal(expanded, w.FinishingColourSection.IsExpanded);
                    Assert.Equal(expanded, w.WorkflowCurves.IsExpanded);
                }
            }
        }
        finally { w.Close(); }
    }

    [AvaloniaFact]
    public async Task Context_tracks_notes_calibration_frame_and_target()
    {
        using var vm = await PhaseBRoll.Open();
        var w = Open(vm);
        try
        {
            var label = Assert.IsType<TextBlock>(w.StandardContextStrip.Child);
            vm.Notes.FilmStock = " Portra 400 ";
            vm.Notes.Format = " 35mm ";
            vm.OutputSpaceIndex = 0;
            vm.DMinR = .1;
            Layout(w);
            Assert.Equal($"Portra 400 · 35mm · {Loc.T("已校准")}", label.Text);
            Assert.Contains("sRGB", vm.OutputTargetSummary);
            vm.Notes.FilmStock = " ";
            vm.Notes.Format = "";
            vm.OutputSpaceIndex = 1;
            Layout(w);
            Assert.Equal($"{Loc.T("彩色负片")} · {Loc.T("已校准")}", label.Text);
            Assert.Contains("DisplayP3", vm.OutputTargetSummary);
            vm.CurrentFrame = vm.Frames[1];
            await PhaseBRoll.Settle(vm);
            Layout(w);
            Assert.Equal(vm.StandardContextSummary, label.Text);
            Assert.Equal(label.Text, ToolTip.GetTip(w.StandardContextStrip));
        }
        finally { w.Close(); }
    }

    [AvaloniaFact]
    public async Task Compare_click_tap_repeat_hold_and_editing_guards()
    {
        using var vm = await PhaseBRoll.Open();
        var w = Open(vm);
        try
        {
            Click(w, w.CompareBeforeBtn);
            Assert.Equal(PreviewObservationMode.BeforeEdits, vm.ObservationMode);
            Assert.True(w.CompareBeforeBtn.IsChecked);
            Assert.Equal(Loc.T("原片 · 未调色"), w.ScopeSignalStageBadge.Text);
            Click(w, w.CompareBeforeBtn);
            Assert.Equal(PreviewObservationMode.Normal, vm.ObservationMode);
            Assert.Contains("\\", ToolTip.GetTip(w.CompareBeforeBtn)?.ToString());
            void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None) =>
                w.KeyPress(key, modifiers, PhysicalKey.Backslash, "\\");
            void Release(Key key) => w.KeyRelease(key, RawInputModifiers.None, PhysicalKey.Backslash, null);
            w.CompareBeforeBtn.Focus();
            Press(Key.OemPipe);
            Press(Key.OemPipe);
            Release(Key.OemPipe);
            Assert.True(w.CompareBeforeBtn.IsChecked);
            Press(Key.OemBackslash);
            Release(Key.OemBackslash);
            Assert.False(w.CompareBeforeBtn.IsChecked);
            Press(Key.OemBackslash);
            Assert.Equal(PreviewObservationMode.BeforeEdits, vm.ObservationMode);
            await Task.Delay(260);
            Press(Key.OemBackslash);
            Release(Key.OemBackslash);
            Assert.Equal(PreviewObservationMode.Normal, vm.ObservationMode);
            Press(Key.OemPipe, RawInputModifiers.Control);
            Release(Key.OemPipe);
            Assert.False(w.CompareBeforeBtn.IsChecked);
            var input = w.DevelopExposureEv.GetVisualDescendants().OfType<TextBox>().First();
            Assert.True(input.Focus());
            Press(Key.OemPipe);
            Release(Key.OemPipe);
            Assert.Equal(PreviewObservationMode.Normal, vm.ObservationMode);
            vm.EnterFilmCalibration();
            Layout(w);
            Assert.False(w.CompareBeforeBtn.IsVisible);
        }
        finally { w.Close(); }
    }

    [AvaloniaFact]
    public async Task Before_bypasses_the_grade_and_after_restores_the_same_pixels()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        await PhaseBRoll.Settle(vm);
        float[] original = [.. vm.DustPositive!.Data];
        vm.BalanceMidtonesSelected = true;
        vm.BalanceTint = 70;
        await PhaseBRoll.Settle(vm);
        float[] graded = [.. vm.DustPositive!.Data];
        Assert.False(original.AsSpan().SequenceEqual(graded));
        vm.ShowBeforeEdits();
        Assert.Equal(original, vm.DustPositive!.Data);
        vm.ShowAfterEdits();
        await PhaseBRoll.Settle(vm);
        Assert.Equal(graded, vm.DustPositive!.Data);
        Assert.Equal(70, vm.BalanceTint);
    }

    [AvaloniaFact]
    public async Task Two_sliders_follow_the_selected_zone_and_resets_are_atomic()
    {
        using var vm = await PhaseBRoll.Open();
        var w = Open(vm);
        try
        {
            w.ColorBalanceSection.IsExpanded = true;
            Layout(w);
            Assert.True(w.BalanceShadowsBtn.IsChecked);
            Assert.False(w.ResetBalanceBtn.IsVisible);
            w.BalanceWarmthRow.SetCurrentValue(SliderRow.ValueProperty, 45d);
            Assert.True(vm.HasShadowsBalance);
            Click(w, w.BalanceMidtonesBtn);
            Assert.Equal(0, w.BalanceWarmthRow.Value);
            w.BalanceTintRow.SetCurrentValue(SliderRow.ValueProperty, -36d);
            Click(w, w.BalanceHighlightsBtn);
            Assert.Equal(0, w.BalanceTintRow.Value);
            w.BalanceWarmthRow.SetCurrentValue(SliderRow.ValueProperty, -80d);
            Assert.True(vm.HasShadowsBalance && vm.HasMidtonesBalance && vm.HasHighlightsBalance);
            Click(w, w.ResetActiveBalanceBtn);
            Assert.True(vm.HasShadowsBalance && vm.HasMidtonesBalance && !vm.HasHighlightsBalance);
            vm.Undo();
            Layout(w);
            Assert.Equal(-80, w.BalanceWarmthRow.Value);
            Click(w, w.ResetBalanceBtn);
            Assert.False(vm.HasColorBalance);
            Assert.True(w.ColorBalanceSection.IsExpanded);
            vm.Undo();
            Assert.True(vm.HasShadowsBalance && vm.HasMidtonesBalance && vm.HasHighlightsBalance);
            vm.Redo();
            Assert.False(vm.HasColorBalance);
            vm.Undo();
            vm.Sync.SceneTone = true;
            vm.ApplySceneToRoll();
            var other = vm.Frames.Single(f => f != vm.CurrentFrame);
            Assert.Equal(.45, other.Params.ColorBalanceShadows[0]);
            Assert.Equal(-.36, other.Params.ColorBalanceMidtones[1]);
            Assert.Equal(-.8, other.Params.ColorBalanceHighlights[0]);
            Assert.True(other.HasEdits);
            vm.ResetAdjustments();
            Assert.False(vm.HasColorBalance);
            Assert.True(other.Params.HasColorBalance);
        }
        finally { w.Close(); }
    }
}
