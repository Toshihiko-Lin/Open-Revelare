using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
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
using static OpenRevelare.Gui.Controls.SerialGraphTopology;

namespace OpenRevelare.Tests;

public class R25CinemaAdaptiveTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(true, 190, 420, Horizontal)]
    [InlineData(false, 271, 220, Vertical)]
    [InlineData(false, 272, 220, Grid2x2)]
    [InlineData(false, 311, 400, Vertical)]
    [InlineData(false, 312, 400, Grid2x2)]
    [InlineData(false, 439, 150, Grid2x2)]
    [InlineData(false, 440, 155, Horizontal)]
    [InlineData(false, 528, 240, Horizontal)]
    [InlineData(false, 528, 241, Grid2x2)]
    public void Topology_uses_the_uncapped_slot(bool ribbon, int width, int height, SerialGraphTopology expected) =>
        Assert.Equal(expected, SerialWires.ChooseTopology(ribbon, new(width, height)));

    [AvaloniaFact]
    public Task Trim_stays_paired_when_resized_revealed_and_dragged() => WithCinema((w, vm) =>
    {
        vm.SelectedDiNode = 3;
        vm.SetDiColorBalance(0, .995, -.099);
        vm.SetDiColorBalance(1, -.6, .8);
        vm.SetDiColorBalance(2, .6, -.8);
        foreach (var (width, height) in new[] { (1000, 700), (1280, 800), (1440, 900), (1920, 1080), (2560, 1440) })
        {
            (w.Width, w.Height) = (width, height);
            Layout(w);
            Assert.Equal(new Size(width, height), w.Bounds.Size);
            Assert.True(w.PreviewViewport.Bounds.Height >= 256);
            CheckTrim(w);
        }
        Drag(w, w.DiConsoleSplitter, new(0, -104));
        Assert.Equal(360, w.GradingConsole.Bounds.Height);
        CheckTrim(w);
        Drag(w, w.DiConsoleSplitter, new(0, 104));
        vm.SelectedDiNode = 2;
        (w.Width, w.Height) = (1440, 900);
        Layout(w);
        Assert.False(w.TrimDeck.IsVisible);
        vm.SelectedDiNode = 3;
        Layout(w);
        CheckTrim(w);
        Drag(w, w.DiLeftSplitter, new(176, 0));
        CheckTrim(w);
        Drag(w, w.DiRightSplitter, new(-152, 0));
        Assert.Equal(340, w.TrimScale.Bounds.Width);
        CheckTrim(w);
        Drag(w, w.DiConsoleSplitter, new(0, -104));
        CheckTrim(w);
        Drag(w, w.DiConsoleSplitter, new(0, 140));
        CheckTrim(w);
        Drag(w, w.CinemaFocusViewerBtn, default);
        CheckTrim(w);
        (w.Width, w.Height) = (1000, 700);
        Layout(w);
        CheckTrim(w);
        vm.Monochrome = true;
        Layout(w);
        CheckTrim(w);
        Assert.False(w.TrimWheelsHost.IsEffectivelyVisible);
        Assert.False(w.DiWheelShadows.IsEffectivelyVisible);
        Assert.False(w.DiWheelMidtones.IsEffectivelyVisible);
        Assert.False(w.DiWheelHighlights.IsEffectivelyVisible);
    });

    private void CheckTrim(MainWindow w)
    {
        var slot = w.TrimScale;
        var deck = w.TrimDeck;
        var curve = w.DiCurvesHost;
        var sliders = w.TrimSliders;
        var curveScroll = curve.GetVisualAncestors().OfType<ScrollViewer>().First();
        var sliderScroll = sliders.GetVisualAncestors().OfType<ScrollViewer>().First();
        Rect pair = Inside(deck, slot), left = Inside(curveScroll, slot), right = Inside(sliderScroll, slot);
        var plot = w.Curves.FindControl<CurveCanvas>("Canvas")!;
        double gap = right.Left - left.Right;
        bool colour = w.TrimWheelsHost.IsEffectivelyVisible;
        bool wide = colour && slot.Bounds.Width >= 620 && slot.Bounds.Height >= 192 &&
            !w.GradingConsole.Classes.Contains("focusConsole");
        output.WriteLine($"{w.Bounds.Size} slot={slot.Bounds.Size} pair={pair} curve={left.Size} gap={gap:F1} sliders={right.Size} plot={Inside(plot, slot).Size} viewer={w.PreviewViewport.Bounds.Size} graph={w.GraphWires.Topology} {w.GraphNetwork.Bounds.Size}");
        Assert.InRange(Math.Abs(pair.Center.X - slot.Bounds.Width / 2), 0, 1);
        Assert.InRange(pair.Width, Math.Min(510, slot.Bounds.Width) - 1, wide ? 1081 : 821);
        Assert.InRange(Math.Abs(pair.Left - left.Left) + Math.Abs(pair.Right - right.Right), 0, 1);
        if (wide)
        {
            Assert.Same(w.TrimWheelsSlot, w.TrimWheelsHost.Parent);
            Rect wheels = Inside(w.TrimWheelsHost, slot);
            Assert.InRange(wheels.Left - left.Right, 12, 18);
            Assert.InRange(right.Left - wheels.Right, 12, 18);
        }
        else
        {
            Assert.Equal(0, deck.ColumnDefinitions[2].ActualWidth);
            Assert.Equal(0, deck.ColumnDefinitions[3].ActualWidth);
            Assert.Same(w.TrimRightStack, w.TrimWheelsHost.Parent);
            Assert.InRange(gap, 7, 21);
            Assert.InRange(left.Width / pair.Width, .28, .45);
        }
        Assert.InRange(sliders.Bounds.Width, 168, 461);
        Assert.Null(w.ConsoleScale.LayoutTransform);
        Assert.Null(w.TrimScale.LayoutTransform);
        Assert.Equal(5, sliders.Children.Count);
        foreach (var row in sliders.Children.Cast<SliderRow>())
        {
            Assert.Equal(sliders.Bounds.Width, row.Bounds.Width);
            Inside(row.FindControl<NumericUpDown>("Spin")!, sliders);
        }
        Assert.Same(w.WorkflowCurves, curve.Child);
        if (slot.Bounds.Height >= 192) Assert.InRange(plot.Bounds.Width / plot.Bounds.Height, .75, 1.5);
        var canvas = Inside(plot, curve);
        double edge = 0;
        string[] curveButtons = colour ? ["BtnW", "BtnR", "BtnG", "BtnB", "BtnReset"] : ["BtnW", "BtnReset"];
        foreach (string name in curveButtons)
        {
            Rect button = Inside(w.Curves.FindControl<Control>(name)!, curve);
            Assert.True(button.Left >= edge && button.Bottom <= canvas.Top, name);
            edge = button.Right;
        }
        Assert.True(Inside(w.Curves.FindControl<CheckBox>("PreserveChk")!, curve).Top >= canvas.Bottom);

        if (!colour) return;
        var wheelsBounds = new[] { w.DiWheelShadows, w.DiWheelMidtones, w.DiWheelHighlights }
            .Select(wheel => Inside(wheel, slot)).ToArray();
        Assert.All(wheelsBounds, wheel =>
        {
            Assert.Equal(wheel.Width, wheel.Height);
            Assert.InRange(wheel.Width, wide ? 64 : 44, wide ? 118 : 88);
            Assert.Equal(wheelsBounds[0].Top, wheel.Top);
        });
        Assert.True(wheelsBounds[0].Right <= wheelsBounds[1].Left && wheelsBounds[1].Right <= wheelsBounds[2].Left,
            $"Wheels overlap in {w.DiBalanceWheelsGrid.Bounds.Size}: {string.Join(" | ", wheelsBounds)}");
        foreach (var readout in new[] { w.DiReadShadows, w.DiReadMidtones, w.DiReadHighlights })
        {
            Inside(readout, (Control)readout.Parent!);
            Inside(readout, slot);
            Assert.InRange(readout.TextLayout.Width, 1, readout.Bounds.Width + 1);
        }
        if (!wide)
        {
            Assert.True(w.TrimWheelsHost.Bounds.Bottom <= sliders.Bounds.Top);
            if (slot.Bounds.Height < 192) Assert.True(sliderScroll.Extent.Height > sliderScroll.Viewport.Height);
        }
    }

    [AvaloniaFact]
    public Task Wheels_edit_output_trim_with_undo_bypass_reset_and_scene_sync() => WithCinema((w, vm) =>
    {
        vm.SelectedDiNode = (int)DiNodeId.OutputTrim;
        Layout(w);
        Assert.False(w.DiModified03.IsVisible);
        Assert.False(w.DiPower03.IsEnabled);
        Assert.False(w.DiResetBalanceBtn.IsEnabled);

        DragWheel(w.DiWheelShadows, new Vector(9, -4));
        double[] shadows = [.. vm.DiBalanceShadows];
        Assert.True(shadows[0] > 0 && shadows[1] > 0);
        Assert.Equal(vm.DiBalanceShadowsReadout, w.DiReadShadows.Text);
        Assert.Equal(w.DiReadShadows.Text, AutomationProperties.GetHelpText(w.DiWheelShadows));
        Assert.True(w.DiModified03.IsVisible && w.DiPower03.IsEnabled && w.DiResetBalanceBtn.IsEnabled);
        Assert.Equal(Loc.T("色彩平衡"), vm.DiTrimStatus);
        vm.Undo();
        Assert.False(vm.HasDiColorBalance);
        vm.Redo();
        Assert.Equal(shadows, vm.DiBalanceShadows);

        DragWheel(w.DiWheelMidtones, new Vector(9, -4), RawInputModifiers.Shift);
        Assert.Equal(shadows[0] / 4, vm.DiBalanceMidtones[0], 8);
        Assert.Equal(shadows[1] / 4, vm.DiBalanceMidtones[1], 8);
        Assert.True(w.DiWheelHighlights.Focus());
        Press(Key.Left);
        Press(Key.Down, RawInputModifiers.Shift);
        Assert.Equal(new double[] { -.05, -.01 }, vm.DiBalanceHighlights);

        var original = vm.RenderParamsForTest();
        w.DiPower03.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(vm.PreviewBypass.Trim);
        Assert.False(vm.PreviewBypass.ApplyPreviewBypass(original).ActiveFinish.HasColorBalance);
        vm.DiBypassNode03 = false;
        vm.DiBypassAll = true;
        Assert.False(vm.PreviewBypass.ApplyPreviewBypass(original).ActiveFinish.HasColorBalance);
        Assert.True(original.ActiveFinish.HasColorBalance);
        vm.DiBypassAll = false;

        var center = Center(w.DiWheelShadows);
        for (int i = 0; i < 2; i++)
        {
            w.MouseDown(center, MouseButton.Left);
            w.MouseUp(center, MouseButton.Left);
        }
        Assert.False(vm.HasDiShadowsBalance);
        vm.Undo();
        Assert.Equal(shadows, vm.DiBalanceShadows);
        Assert.True(w.DiWheelHighlights.Focus());
        Press(Key.Home);
        Assert.False(vm.HasDiHighlightsBalance);
        vm.ResetDiColorBalance(1);
        Assert.False(vm.HasDiMidtonesBalance);
        vm.Undo();
        Assert.True(vm.HasDiMidtonesBalance);
        w.DiResetBalanceBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(vm.HasDiColorBalance);
        Assert.False(w.DiModified03.IsVisible || w.DiPower03.IsEnabled);
        vm.Undo();
        Assert.True(vm.HasDiColorBalance);

        vm.CinemaBranch = CinemaDiRenderBranch.FilmPrint;
        vm.SetDiColorBalance(0, -.3, -.4);
        vm.CinemaBranch = CinemaDiRenderBranch.DigitalCinema;
        Assert.Equal(shadows, vm.DiBalanceShadows);
        vm.CinemaBranch = CinemaDiRenderBranch.FilmPrint;
        Assert.Equal(new double[] { -.3, -.4 }, vm.DiBalanceShadows);
        Assert.Equal("-30 / -40", w.DiReadShadows.Text);
        vm.Sync.SceneTone = true;
        vm.Sync.DiPrintLut = true;
        vm.ApplySceneToRoll();
        var target = vm.Frames.Single(f => f != vm.CurrentFrame).Params;
        Assert.Equal(CinemaDiRenderBranch.FilmPrint, target.CinemaDiSettings.RenderBranch);
        Assert.Equal(vm.DiBalanceShadows, target.ActiveFinish.ColorBalanceShadows);
        Assert.Equal(vm.DiBalanceMidtones, target.ActiveFinish.ColorBalanceMidtones);
        Assert.Equal(vm.DiBalanceHighlights, target.ActiveFinish.ColorBalanceHighlights);
        Assert.False(target.CinemaDiSettings.Finish.HasColorBalance);
        vm.Monochrome = true;
        vm.SetDiColorBalance(0, .6, .5);
        vm.ResetDiColorBalance();
        vm.ApplySceneToRoll();
        Assert.Equal(new double[] { -.3, -.4 }, vm.DiBalanceShadows);
        Assert.False(vm.CanBypassDiNode(DiNodeId.OutputTrim));

        Point Center(Control wheel) => wheel.TranslatePoint(new Point(wheel.Bounds.Width / 2, wheel.Bounds.Height / 2), w)!.Value;

        void DragWheel(Control wheel, Vector delta, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            var point = Center(wheel);
            w.MouseDown(point, MouseButton.Left);
            w.MouseMove(point + delta * .5, modifiers | RawInputModifiers.LeftMouseButton);
            w.MouseMove(point + delta, modifiers | RawInputModifiers.LeftMouseButton);
            w.MouseUp(point + delta, MouseButton.Left);
        }

        void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            w.KeyPress(key, modifiers, PhysicalKey.None, null);
            w.KeyRelease(key, modifiers, PhysicalKey.None, null);
        }
    });

    [AvaloniaFact]
    public Task Graph_tracks_splitters_and_focus_with_a_live_log_tap() => WithCinema((w, vm) =>
    {
        vm.ShowCineonLogView();
        Layout(w);
        CheckGraph(w, Vertical);
        Drag(w, w.DiGraphSplitter, new(130, 0));
        Assert.Equal(190, w.SerialGraph.Bounds.Width);
        CheckGraph(w, Vertical);
        vm.HideCineonLogView();
        Layout(w);
        Assert.False(w.LogProbe.IsVisible);
        Assert.Equal(16, w.DiCard02.Bounds.Top - w.DiCard01.Bounds.Bottom);
        vm.ShowCineonLogView();
        Layout(w);
        CheckGraph(w, Vertical);
        Drag(w, w.DiGraphSplitter, new(-450, 0));
        Assert.Equal(640, w.SerialGraph.Bounds.Width);
        CheckGraph(w, Grid2x2);
        Drag(w, w.TimelineToggle, default);
        Drag(w, w.DiTimelineSplitter, new(0, -116));
        CheckGraph(w, Horizontal);
        Drag(w, w.DiConsoleSplitter, new(0, 52));
        CheckGraph(w, Grid2x2);
        Drag(w, w.CinemaFocusViewerBtn, default);
        CheckGraph(w, Horizontal, ribbon: true);
        Drag(w, w.CinemaFocusViewerBtn, default);
        CheckGraph(w, Grid2x2);
        w.Width = 1040;
        Layout(w);
        Assert.True(w.PreviewViewport.Bounds.Width >= 560);
        Assert.Equal(640, Settings.Current.DiGraphWidth);
        w.Width = 1000;
        Layout(w);
        CheckGraph(w, Horizontal, ribbon: true);
        (w.Width, w.Height) = (1920, 1440);
        Layout(w);
        CheckGraph(w, Vertical);
    });

    [AvaloniaFact]
    public Task First_tap_and_step_controls_fit_all_graph_layouts() => WithCinema((w, vm) =>
    {
        vm.ToggleDiNodeTap(0);
        void Check(SerialGraphTopology topology)
        {
            Layout(w);
            Assert.Equal(topology, w.GraphWires.Topology);
            var badge = Inside(w.LogProbe, w.GraphNetwork);
            var header = Inside(w.GraphHeader, w.SerialGraph);
            Assert.False(header.Intersects(Inside(w.GraphSlot, w.SerialGraph)));
            Inside(w.StepDiBackButton, w.GraphHeader);
            Inside(w.StepDiForwardButton, w.GraphHeader);
            Inside(w.SkipAll, w.GraphHeader);
            if (w.FoldGraph.IsVisible) Inside(w.FoldGraph, w.GraphHeader);
            for (int i = 0; i < 4; i++)
            {
                var card = w.GraphWires.Cards[i];
                Assert.False(badge.Intersects(Inside(card, w.GraphNetwork)));
                var tap = Inside(w.FindControl<Button>($"DiTap0{i}")!, card);
                Assert.False(tap.Intersects(Inside(w.FindControl<TextBlock>($"DiStatus0{i}")!, card)));
                if (i != 2)
                {
                    var power = Inside(w.FindControl<Button>($"DiPower0{i}")!, card);
                    Assert.True(tap.Left >= power.Right && tap.Top == power.Top, $"{topology} {card.Bounds} tap {tap} power {power}");
                }
            }
        }
        Check(Vertical);
        Drag(w, w.DiGraphSplitter, new(130, 0));
        Check(Vertical);
        w.Height = 520;
        Check(Vertical);
        w.Width = 800;
        Check(Horizontal);
    });

    private void CheckGraph(MainWindow w, SerialGraphTopology expected, bool ribbon = false)
    {
        var wires = w.GraphWires;
        var graph = w.GraphNetwork;
        var probe = w.LogProbe;
        output.WriteLine($"slot={w.GraphSlot.Bounds.Size} graph={graph.Bounds} mode={wires.Topology} probe={probe.Bounds} card={w.DiCard00.Bounds}");
        Assert.Equal(expected, wires.Topology);
        Assert.Equal(ribbon, wires.Ribbon);
        Assert.Equal(!ribbon, w.GraphDotGrid.IsVisible);
        if (!ribbon)
        {
            Assert.True(w.GraphDotGrid.Bounds.Contains(w.GraphSlot.Bounds));
            Assert.True(w.GraphDotGrid.Bounds.Height > graph.Bounds.Height);
        }
        if (ribbon) Assert.Equal(46, w.SerialGraph.Bounds.Height);
        Assert.InRange(Math.Abs(graph.Bounds.Center.Y - w.GraphSlot.Bounds.Height / 2), 0, 1);
        Assert.Equal(new Rect(graph.Bounds.Size), wires.Bounds);
        Assert.Equal(expected switch { Horizontal => (0, 3), Vertical => (3, 0), _ => (1, 2) },
            (Grid.GetRow(probe), Grid.GetColumn(probe)));
        var badge = Inside(probe, graph);
        Grid[] cards = [w.DiCard00, w.DiCard01, w.DiCard02, w.DiCard03];
        for (int i = 0; i < cards.Length; i++)
        {
            var card = cards[i];
            var rect = Inside(card, graph);
            Assert.False(badge.Intersects(rect));
            Assert.Equal(expected switch
            {
                Horizontal => (0, i * 2), Vertical => (i * 2, 0),
                _ => (i < 2 ? 0 : 2, i is 1 or 2 ? 2 : 0)
            }, (Grid.GetRow(card), Grid.GetColumn(card)));
            if (i == 3) break;
            var next = cards[i + 1].Bounds;
            var (start, tip) = wires.Connection(i);
            Assert.False(rect.Contains(start) || next.Contains(tip));
            Assert.True(rect.Inflate(1).Contains(start) && next.Inflate(2).Contains(tip));
            if (i == 1)
            {
                Assert.False(badge.Contains(tip));
                if (expected == Horizontal)
                {
                    Assert.InRange(badge.Center.X, rect.Right, next.Left);
                    Assert.True(badge.Bottom < tip.Y);
                }
                else
                {
                    Assert.True(badge.Bottom <= tip.Y - 4);
                    Assert.InRange(Math.Abs(badge.Center.X - rect.Center.X), 0, 1);
                    Assert.InRange(Math.Abs(badge.Center.Y - (rect.Bottom + next.Top) / 2), 0, 1);
                }
            }
        }
    }

    private static Rect Inside(Control child, Control parent)
    {
        var bounds = new Rect(child.TranslatePoint(default, parent)!.Value,
            child.TranslatePoint(new Point(child.Bounds.Width, child.Bounds.Height), parent)!.Value);
        Assert.True(child.IsEffectivelyVisible && bounds.Width > 0 && bounds.Height > 0 &&
            new Rect(parent.Bounds.Size).Inflate(1).Contains(bounds), $"{child.Name} {bounds} outside {parent.Name} {parent.Bounds.Size}");
        return bounds;
    }

    private static void Drag(MainWindow w, Control grip, Vector delta)
    {
        Assert.True(grip.IsEffectivelyVisible);
        var p = grip.TranslatePoint(new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2), w)!.Value;
        w.MouseMove(p);
        w.MouseDown(p, MouseButton.Left);
        w.MouseMove(p + delta);
        w.MouseUp(p + delta, MouseButton.Left);
        Layout(w);
    }

    private static void Layout(MainWindow w)
    {
        w.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
    }

    private static async Task WithCinema(Action<MainWindow, MainViewModel> check)
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        var s = Settings.Current;
        var saved = (s.DiGraphWidth, s.DiConsoleHeight, s.DiConsoleLeftWidth, s.DiConsoleRightWidth,
            s.DiTimelineHeight, s.DiTimelineResized, s.DiGraphCollapsed, s.DiTimelineCollapsed, s.DiTimelineManualExpanded);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        try
        {
            (s.DiGraphWidth, s.DiConsoleHeight, s.DiConsoleLeftWidth, s.DiConsoleRightWidth) = (320, 256, 380, 368);
            (s.DiTimelineHeight, s.DiTimelineResized, s.DiGraphCollapsed, s.DiTimelineCollapsed) = (108, false, false, false);
            s.DiTimelineManualExpanded = null;
            V4Wave2CinemaDiTests.ShowCinemaWindow(window);
            Layout(window);
            check(window, vm);
        }
        finally
        {
            window.Close();
            (s.DiGraphWidth, s.DiConsoleHeight, s.DiConsoleLeftWidth, s.DiConsoleRightWidth,
                s.DiTimelineHeight, s.DiTimelineResized, s.DiGraphCollapsed, s.DiTimelineCollapsed, s.DiTimelineManualExpanded) = saved;
            Settings.Save();
        }
    }
}
