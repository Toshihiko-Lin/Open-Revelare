using System.Text.Json;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class R3Wave3LayoutsHdrMeterTests
{
    [AvaloniaFact]
    public async Task Cinema_default_and_focus_proportions_cover_all_four_workspace_sizes()
    {
        using var vm = await Develop(RenderWorkflowMode.CinemaDi);
        var s = Settings.Current;
        var saved = (s.DiTimelineHeight, s.DiTimelineResized, s.DiTimelineCollapsed, s.DiTimelineManualExpanded,
            s.DiConsoleHeight, s.DiGraphCollapsed);
        try
        {
            (s.DiTimelineHeight, s.DiTimelineResized, s.DiTimelineCollapsed, s.DiTimelineManualExpanded,
                s.DiConsoleHeight, s.DiGraphCollapsed) = (108, false, false, null, 256, false);
            foreach (var (width, height, console, timeline, focusShare) in new[]
                { (1000, 700, 220, 28, .58), (1280, 800, 232, 28, .63),
                  (1440, 900, 240, 96, .67), (1920, 1080, 256, 112, .72) })
            {
                var w = Open(vm, width, height);
                try
                {
                    Assert.Equal(console, w.GradingConsole.Bounds.Height);
                    Assert.Equal(timeline, w.DiTimelineContainer.Bounds.Height);
                    Assert.Equal(width < 1040, w.GraphWires.Ribbon);
                    Click(w.CinemaFocusViewerBtn);
                    Assert.Null(w.ConsoleScale.LayoutTransform);
                    Assert.Null(w.TrimScale.LayoutTransform);
                    Assert.True(ViewerShare(w) >= focusShare, $"{width}x{height} viewer {ViewerShare(w):P2}");
                    foreach (var control in new Control[] { w.DiLightR, w.DiLightG, w.DiLightB, w.DiRMinus, w.DiGMinus, w.DiBMinus, w.ScopePlotHost })
                        AssertInside(control, w.GradingConsole);
                }
                finally { Close(w); }
            }
        }
        finally
        {
            (s.DiTimelineHeight, s.DiTimelineResized, s.DiTimelineCollapsed, s.DiTimelineManualExpanded,
                s.DiConsoleHeight, s.DiGraphCollapsed) = saved;
        }
    }

    [AvaloniaFact]
    public async Task Darkroom_bench_defaults_and_compact_proofing_follow_the_workspace_budget()
    {
        using var vm = await Develop(RenderWorkflowMode.Darkroom);
        var s = Settings.Current;
        double saved = s.DarkroomBenchWidth;
        s.DarkroomBenchWidth = 388;
        try
        {
            foreach (var (width, height, bench, proof) in new[]
                { (1000, 700, 340, 144), (1280, 800, 352, 144), (1440, 900, 368, 206), (1920, 1080, 388, 206) })
            {
                var w = Open(vm, width, height);
                try
                {
                    Assert.Equal(bench, w.DarkroomBench.Bounds.Width);
                    vm.IsTestStripOpen = true;
                    Layout(w);
                    Assert.Equal(proof, w.ProofingBody.Bounds.Height);
                    vm.IsTestStripOpen = false;
                }
                finally { Close(w); }
            }
        }
        finally { s.DarkroomBenchWidth = saved; }
    }

    [AvaloniaFact]
    public async Task Narrow_cinema_deck_tabs_receive_pointer_input_at_native_scale()
    {
        using var vm = await Develop(RenderWorkflowMode.CinemaDi);
        var w = Open(vm, 1440, 900);
        try
        {
            vm.SelectedDiNode = 3;
            Resize(w, 800, 520);
            Resize(w, 900, 700);
            var tab = w.ScopesTab;
            var point = tab.TranslatePoint(new Point(tab.Bounds.Width / 2, tab.Bounds.Height / 2), w)!.Value;
            var hit = w.InputHitTest(point);
            w.MouseMove(point);
            w.MouseDown(point, MouseButton.Left);
            w.MouseUp(point, MouseButton.Left);
            Layout(w);
            Assert.True(w.ScopeBezel.IsEffectivelyVisible,
                $"hit {hit}, checked {tab.IsChecked}, collapse {w.ScopeCollapseBtn.IsChecked}, scope {w.CinemaScopes.IsVisible}");
        }
        finally { Close(w); }
    }

    [AvaloniaFact]
    public async Task Cinema_timeline_defaults_and_manual_choices_survive_resize_focus_and_reopening()
    {
        using var vm = await Develop(RenderWorkflowMode.CinemaDi);
        var s = Settings.Current;
        var saved = (s.DiTimelineHeight, s.DiTimelineResized, s.DiTimelineCollapsed, s.DiTimelineManualExpanded,
            s.DiGraphCollapsed, s.DiGraphWidth, s.DiConsoleHeight, s.CinemaToolWidth);
        MainWindow? window = null;
        try
        {
            (s.DiTimelineHeight, s.DiTimelineResized, s.DiTimelineCollapsed, s.DiTimelineManualExpanded,
                s.DiGraphCollapsed, s.DiGraphWidth, s.DiConsoleHeight, s.CinemaToolWidth) =
                (108, false, false, null, false, 320, 256, null);
            window = Open(vm, 1280, 800);
            Assert.Equal(28, window.DiTimelineContainer.Bounds.Height);
            Assert.Equal(232, window.GradingConsole.Bounds.Height);
            Assert.True(ViewerShare(window) >= .39);
            Assert.False(window.GraphWires.Ribbon);
            Click(window.TimelineToggle);
            Assert.Equal(96, window.DiTimelineContainer.Bounds.Height);
            Assert.True(SavedTimelinePreference());
            Resize(window, 1440, 900);
            Assert.Equal(240, window.GradingConsole.Bounds.Height);
            Assert.Equal(96, window.DiTimelineContainer.Bounds.Height);
            Click(window.QuickCropBtn);
            Assert.True(window.CinemaToolPane.IsEffectivelyVisible);
            Assert.True(window.GraphWires.Ribbon);
            Assert.Equal(46, window.SerialGraph.Bounds.Height);
            Click(window.CropDoneBtn);
            Assert.False(window.GraphWires.Ribbon);
            Click(window.TimelineToggle);
            Assert.False(SavedTimelinePreference());
            Close(window);
            window = Open(vm, 1440, 900);
            Assert.Equal(28, window.DiTimelineContainer.Bounds.Height);
            Resize(window, 1280, 800);
            Click(window.TimelineToggle);
            Close(window);
            window = Open(vm, 1280, 800);
            Assert.Equal(96, window.DiTimelineContainer.Bounds.Height);
            Click(window.CinemaFocusViewerBtn);
            Click(window.TrimTab);
            Assert.True(window.TrimDeck.IsEffectivelyVisible);
            Assert.Null(window.ConsoleScale.LayoutTransform);
            Assert.Null(window.TrimScale.LayoutTransform);
            Assert.True(ViewerShare(window) >= .62);
            Resize(window, 1000, 700);
            Assert.Equal(28, window.DiTimelineContainer.Bounds.Height);
            Assert.True(ViewerShare(window) >= .57);
            var trimScroll = window.TrimSliders.GetVisualAncestors().OfType<ScrollViewer>().First();
            Assert.True(trimScroll.Extent.Height > trimScroll.Viewport.Height);
            Click(window.CinemaFocusViewerBtn);
            Resize(window, 1280, 800);
            Assert.Equal(96, window.DiTimelineContainer.Bounds.Height);
        }
        finally
        {
            if (window != null) Close(window);
            (s.DiTimelineHeight, s.DiTimelineResized, s.DiTimelineCollapsed, s.DiTimelineManualExpanded,
                s.DiGraphCollapsed, s.DiGraphWidth, s.DiConsoleHeight, s.CinemaToolWidth) = saved;
            Settings.Save();
        }
    }

    [AvaloniaFact]
    public async Task Standard_breakpoints_have_hysteresis_and_colour_expansion_uses_scope_space()
    {
        using var vm = await Develop(RenderWorkflowMode.Modern);
        var s = Settings.Current;
        var saved = (s.FilmRailWidth, s.InspectorWidth, s.ScopeHeight, s.ScopeResized);
        (s.FilmRailWidth, s.InspectorWidth, s.ScopeHeight, s.ScopeResized) = (null, null, ScopeSizing.DefaultHeight, false);
        var w = Open(vm, 1040, 800);
        try
        {
            Assert.Equal(112, w.FilmRail.Bounds.Width);
            Assert.True(w.FilmRail.IsEffectivelyVisible);
            Resize(w, 1039, 800);
            Assert.True(w.FilmRail.IsEffectivelyVisible, $"1039 rail {w.FilmRail.Bounds} splitter {w.FilmRailSplitter.IsVisible} columns {w.WorkspaceGrid.ColumnDefinitions[0].Width}");
            Resize(w, 1027, 800);
            Assert.False(w.FilmRail.IsEffectivelyVisible);
            Resize(w, 1040, 800);
            Assert.False(w.FilmRail.IsEffectivelyVisible);
            Resize(w, 1280, 800);
            Assert.Equal(320, w.InspectorWorkspace.Bounds.Width);
            Assert.True(w.FinishingColourSection.IsExpanded,
                $"1280 viewport {w.PanelScroll.Viewport}, tone {w.FinishingToneSection.DesiredSize}, WB {w.WhiteBalanceSection.DesiredSize}, context {w.StandardContextStrip.DesiredSize}");
            Resize(w, 1400, 800);
            Assert.Equal(320, w.InspectorWorkspace.Bounds.Width);
            Resize(w, 1440, 900);
            Assert.Equal(336, w.InspectorWorkspace.Bounds.Width);
            Assert.True(w.FinishingColourSection.IsExpanded, "1440 Colour auto-expand");
            Resize(w, 1399, 900);
            Assert.Equal(336, w.InspectorWorkspace.Bounds.Width);
            for (int i = 0; i < 16; i++)
                w.ScopeResizeGrip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
            Layout(w);
            Assert.False(w.FinishingColourSection.IsExpanded);
            w.ScopeResizeGrip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Layout(w);
            Assert.True(w.FinishingColourSection.IsExpanded);
            w.FinishingColourSection.IsExpanded = false;
            Resize(w, 1920, 1080);
            Assert.Equal(344, w.InspectorWorkspace.Bounds.Width);
            Assert.False(w.FinishingColourSection.IsExpanded);
            Assert.True(w.WorkflowCurves.IsExpanded, "1920 Curves auto-expand");
        }
        finally
        {
            Close(w);
            (s.FilmRailWidth, s.InspectorWidth, s.ScopeHeight, s.ScopeResized) = saved;
        }
    }

    [AvaloniaFact]
    public async Task Main_window_and_flyouts_have_one_hdr_limit_slider()
    {
        using var vm = await Develop(RenderWorkflowMode.Modern);
        var w = Open(vm, 1280, 800);
        try
        {
            Assert.DoesNotContain(w.FinishingToneSection.GetVisualDescendants().OfType<Control>(),
                c => c.Name is "ToneHdrToggle" or "ToneHdrLimitSlider" or "ToneHdrLimitPanel");
            Click(w.RenderSummaryButton);
            var summary = Assert.IsType<Flyout>(w.RenderSummaryButton.Flyout);
            var summaryContent = Assert.IsAssignableFrom<Control>(summary.Content);
            Assert.True(summary.IsOpen);
            Assert.DoesNotContain(summaryContent.GetVisualDescendants(), c => c is ToggleSwitch or SliderRow);
            Assert.True(w.OpenTopHdrSettingsBtn.IsEffectivelyVisible);
            Click(w.OpenTopHdrSettingsBtn);
            Assert.False(summary.IsOpen);
            var quick = Assert.IsType<Flyout>(w.HdrQuickSettingsButton.Flyout);
            Assert.True(quick.IsOpen);
            var sliders = Descendants(w).OfType<SliderRow>().Where(row => row.Label == Loc.T("HDR 上限"));
            Assert.Same(w.QuickHdrLimitSlider, Assert.Single(sliders));
            quick.Hide();
        }
        finally { Close(w); }
    }

    [AvaloniaFact]
    public async Task Meter_keeps_recovery_visible_for_invalid_samples_and_restores_the_bench()
    {
        using var vm = await Develop(RenderWorkflowMode.Darkroom);
        var w = Open(vm, 1000, 700);
        try
        {
            Assert.True(w.PrePaperContrastSlider.Bipolar);
            Assert.Equal(1, w.PrePaperContrastSlider.DefaultValue);
            Assert.Equal(32, w.MeterStartBtn.Height);
            Assert.Equal(32, w.MeterTargetCombo.Height);
            double rigHeight = w.DarkroomEnlargerRig.Height;
            w.BenchScroll.Offset = new Vector(0, 100);
            var benchOffset = w.BenchScroll.Offset;
            Assert.True(benchOffset.Y > 0);
            vm.StartMeter();
            Layout(w);
            Assert.Equal(110, w.DarkroomEnlargerRig.Bounds.Height);
            Assert.True(vm.IsMeterGreyStep);
            Assert.Equal(Loc.T("框选中性灰"), w.MeterConclusionText.Text);
            vm.SampleMeter((.16, .1, .15, .2), false);
            Assert.True(vm.IsMeterShadowStep);
            vm.SampleMeter((.16, .1, .15, .2), true);
            Layout(w);
            Assert.True(vm.ReviewingMeter);
            Assert.Equal(Loc.T("reversed-or-noisy"), w.MeterConclusionText.Text);
            Assert.False(w.MeterComparisonBox.IsVisible);
            Assert.Equal(0, w.MeterComparisonBox.DesiredSize.Height);
            Assert.False(w.MeterDiagnosticsExpander.IsVisible);
            Assert.False(w.MeterAdvancedExpander.IsExpanded);
            Assert.False(w.MeterApplyBtn.IsEnabled);
            Assert.Equal(36, w.MeterFooterBar.Bounds.Height);
            Assert.DoesNotContain(w.MeterFooterBar, w.BenchScroll.GetVisualDescendants());
            foreach (var control in new Control[] { w.MeterConclusionText, w.MeterFooterBar, w.MeterReselectShadowBtn, w.MeterCancelBtn })
                AssertInside(control, w.DarkroomBench);
            Click(w.MeterReselectShadowBtn);
            Assert.True(vm.IsMeterShadowStep);
            Click(w.MeterCancelBtn);
            Assert.False(w.MeterFooterBar.IsVisible);
            Assert.Equal(rigHeight, w.DarkroomEnlargerRig.Bounds.Height);
            Assert.Equal(benchOffset, w.BenchScroll.Offset);
        }
        finally { Close(w); }
    }

    [AvaloniaFact]
    public async Task Carrier_fan_settles_at_both_exact_targets()
    {
        using var vm = await Develop(RenderWorkflowMode.Darkroom);
        var w = Open(vm, 1000, 700);
        try
        {
            var stack = w.CarrierStack;
            foreach (bool fan in new[] { true, false })
            {
                stack.Fan(fan);
                for (int i = 0; i < 100 && stack.Animating; ++i) await Task.Delay(10);
                Assert.False(stack.Animating);
                Assert.Equal(fan ? 1 : 0, stack.FanProgress);
            }
        }
        finally { Close(w); }
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        var controls = root.GetVisualDescendants().OfType<Control>()
            .Concat(root.GetLogicalDescendants().OfType<Control>()).Append(root).Distinct();
        return controls.Concat(controls.OfType<Button>()
            .Select(button => (button.Flyout as Flyout)?.Content).OfType<Control>().SelectMany(Descendants)).Distinct();
    }

    private static bool? SavedTimelinePreference() => JsonSerializer.Deserialize<Settings.Model>(
        File.ReadAllText(Path.Combine(Settings.ConfigDir, "settings.json")))!.DiTimelineManualExpanded;

    private static async Task<MainViewModel> Develop(RenderWorkflowMode mode)
    {
        var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = mode;
        await PhaseBRoll.Settle(vm);
        return vm;
    }

    private static MainWindow Open(MainViewModel vm, int width, int height)
    {
        var window = new MainWindow { DataContext = vm, Width = width, Height = height };
        V4Wave2CinemaDiTests.ShowCinemaWindow(window);
        (window.Width, window.Height) = (width, height);
        Layout(window);
        Assert.Equal(new Size(width, height), window.Bounds.Size);
        return window;
    }

    private static void Close(MainWindow window)
    {
        window.DataContext = null;
        window.Close();
    }

    private static void Resize(MainWindow window, int width, int height)
    {
        (window.Width, window.Height) = (width, height);
        Layout(window);
    }

    private static void Click(Button button)
    {
        new ButtonAutomationPeer(button).Invoke();
        Dispatcher.UIThread.RunJobs();
        if (TopLevel.GetTopLevel(button) is Window window) Layout(window);
    }

    private static void Layout(Window window)
    {
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static double ViewerShare(MainWindow w) =>
        w.PreviewViewport.Bounds.Width * w.PreviewViewport.Bounds.Height / (w.Bounds.Width * w.Bounds.Height);

    private static void AssertInside(Control child, Control parent)
    {
        var bounds = new Rect(child.TranslatePoint(default, parent)!.Value, child.Bounds.Size);
        Assert.True(child.IsEffectivelyVisible && bounds.Width > 0 && bounds.Height > 0);
        Assert.True(new Rect(parent.Bounds.Size).Contains(bounds), $"{child.Name} {bounds} outside {parent.Name} {parent.Bounds.Size}");
    }
}
