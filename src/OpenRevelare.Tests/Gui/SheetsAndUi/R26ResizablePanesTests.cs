using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public class R26ResizablePanesTests
{
    private static Settings.Model Saved() => JsonSerializer.Deserialize<Settings.Model>(
        File.ReadAllText(Path.Combine(Settings.ConfigDir, "settings.json")))!;

    private static void Layout(Window w)
    {
        w.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
    }

    private static void Drag(Window w, Control grip, double x, double y, int clicks = 1)
    {
        Layout(w);
        Assert.True(grip.Focusable && grip.IsEffectivelyVisible, grip.Name);
        if (grip is Border) Assert.Equal(6, Math.Min(grip.Bounds.Width, grip.Bounds.Height));
        var start = grip.TranslatePoint(new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2), w)!.Value;
        var end = start + new Vector(x, y);
        w.MouseMove(start);
        for (int i = 0; i < clicks; i++)
        {
            w.MouseDown(start, MouseButton.Left);
            if (start != end) w.MouseMove(end);
            w.MouseUp(end, MouseButton.Left);
        }
        Layout(w);
    }

    private static void Press(Window w, Control grip, Key key)
    {
        Assert.True(grip.Focus(), grip.Name);
        w.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        w.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
        Layout(w);
    }

    private static MainViewModel Develop(RenderWorkflowMode workflow)
    {
        var vm = new MainViewModel { HasImage = true };
        vm.Frames.Add(new RollFrame("scan.tif"));
        vm.EnterDevelop();
        vm.RenderWorkflow = workflow;
        return vm;
    }

    [Fact]
    public void Preferences_clamp_finite_values_and_discard_invalid_overrides()
    {
        var s = new Settings.Model
        {
            FilmRailWidth = 0, InspectorWidth = 2000, DarkroomRigHeight = 0, DarkroomCarrierHeight = 1000,
            DarkroomProofHeight = -10, ContactSheetPanelWidth = 900, SplitQueueWidth = -10, SplitInspectorWidth = 500,
            DiConsoleHeight = 0, DiTimelineHeight = 0, DiConsoleLeftWidth = 0, DiConsoleRightWidth = 0
        };
        Assert.Equal(112, s.FilmRailWidth);
        Assert.Equal(520, s.InspectorWidth);
        Assert.Equal(110, s.DarkroomRigHeight);
        Assert.Equal(260, s.DarkroomCarrierHeight);
        Assert.Equal(120, s.DarkroomProofHeight);
        Assert.Equal(460, s.ContactSheetPanelWidth);
        Assert.Equal(120, s.SplitQueueWidth);
        Assert.Equal(380, s.SplitInspectorWidth);
        Assert.Equal((180d, 68d, 300d, 200d), (s.DiConsoleHeight, s.DiTimelineHeight, s.DiConsoleLeftWidth, s.DiConsoleRightWidth));
        Assert.Equal(236, s.DiGraphWidth);
        s.InspectorWidth = double.NaN;
        s.DarkroomRigHeight = double.NegativeInfinity;
        s.SplitInspectorWidth = double.PositiveInfinity;
        Assert.Null(s.InspectorWidth);
        Assert.Null(s.DarkroomRigHeight);
        Assert.Null(s.SplitInspectorWidth);
    }

    [AvaloniaFact]
    public void Standard_and_calibration_share_widths_without_saving_viewport_limits()
    {
        var s = Settings.Current;
        var old = (s.FilmRailWidth, s.InspectorWidth, s.ScopeResized, s.ScopeHeight);
        (s.FilmRailWidth, s.InspectorWidth, s.ScopeResized, s.ScopeHeight) = (150, 360, false, ScopeSizing.DefaultHeight);
        using var vm = Develop(RenderWorkflowMode.Modern);
        var w = new MainWindow { DataContext = vm, Width = 1600, Height = 960 };
        try
        {
            w.Show();
            Drag(w, w.FilmRailSplitter, 110, 0);
            Drag(w, w.InspectorSplitter, -160, 0);
            Assert.Equal(260, Saved().FilmRailWidth);
            Assert.Equal(520, Saved().InspectorWidth);
            vm.ActiveWorkbenchView = WorkbenchView.FilmCalibration;
            w.Width = 1040;
            Layout(w);
            Assert.True(w.PreviewViewport.Bounds.Width >= 400);
            w.Width = 800;
            Layout(w);
            Drag(w, w.CompactFilmRailButton, 0, 0);
            Assert.True(w.PreviewViewport.Bounds.Width >= 260);
            w.Width = 1600;
            Layout(w);
            Assert.Equal(520, w.InspectorWorkspace.Bounds.Width);
            Assert.Equal(260, w.FilmRail.Bounds.Width);
            Press(w, w.FilmRailSplitter, Key.Left);
            Assert.Equal(252, Saved().FilmRailWidth);
            Press(w, w.FilmRailSplitter, Key.Enter);
            Drag(w, w.InspectorSplitter, 0, 0, 2);
            Assert.Null(Saved().FilmRailWidth);
            Assert.Null(Saved().InspectorWidth);
            Assert.Equal(120, w.FilmRail.Bounds.Width);
            Assert.Equal(336, w.InspectorWorkspace.Bounds.Width);
            w.ScopeCollapseBtn.IsChecked = true;
            Layout(w);
            Press(w, w.ScopeResizeGrip, Key.Down);
            Assert.Equal(136, Saved().ScopeHeight);
            Assert.True(s.ScopeResized);
            Press(w, w.ScopeResizeGrip, Key.Enter);
            Assert.False(Saved().ScopeResized);
            Assert.Equal(128, w.ScopePlotHost.Height);
        }
        finally
        {
            w.Close();
            (s.FilmRailWidth, s.InspectorWidth, s.ScopeResized, s.ScopeHeight) = old;
            Settings.Save();
        }
    }

    [AvaloniaFact]
    public void Bench_and_proofing_preserve_scroll_space_and_easel_when_shrunk()
    {
        var s = Settings.Current;
        var old = (s.DarkroomBenchWidth, s.DarkroomRigHeight, s.DarkroomCarrierHeight, s.DarkroomProofHeight);
        (s.DarkroomBenchWidth, s.DarkroomRigHeight, s.DarkroomCarrierHeight, s.DarkroomProofHeight) = (388, null, null, null);
        using var vm = Develop(RenderWorkflowMode.Darkroom);
        var w = new MainWindow { DataContext = vm, Width = 1600, Height = 1050 };
        try
        {
            w.Show();
            Assert.False(w.DarkroomProofSplitter.IsVisible);
            vm.IsTestStripOpen = true;
            Drag(w, w.DarkroomBenchSplitter, 170, 0);
            Drag(w, w.DarkroomRigSplitter, 0, 90);
            Drag(w, w.DarkroomCarrierSplitter, 0, -100);
            Drag(w, w.DarkroomProofSplitter, 0, -160);
            var disk = Saved();
            Assert.Equal(520, disk.DarkroomBenchWidth);
            Assert.Equal(280, disk.DarkroomRigHeight);
            Assert.Equal(260, disk.DarkroomCarrierHeight);
            Assert.Equal(360, disk.DarkroomProofHeight);
            (w.Width, w.Height) = (800, 520);
            Layout(w);
            Assert.Equal(340, w.DarkroomBench.Bounds.Width);
            Assert.True(w.BenchScroll.Bounds.Height >= 140, w.BenchScroll.Bounds.ToString());
            Assert.True(w.DarkroomCarrierBar.Bounds.Bottom <= w.DarkroomBench.Bounds.Height);
            Assert.True(w.PreviewViewport.Bounds.Height >= 240, w.PreviewViewport.Bounds.ToString());
            (w.Width, w.Height) = (1600, 1050);
            Layout(w);
            Assert.Equal(280, w.DarkroomEnlargerRig.Bounds.Height);
            Assert.Equal(260, w.DarkroomCarrierBar.Bounds.Height);
            Assert.Equal(360, w.ProofingBody.Bounds.Height);
            Press(w, w.DarkroomBenchSplitter, Key.Enter);
            Drag(w, w.DarkroomRigSplitter, 0, 0, 2);
            Press(w, w.DarkroomCarrierSplitter, Key.Enter);
            Drag(w, w.DarkroomProofSplitter, 0, 0, 2);
            Assert.Equal(368, w.DarkroomBench.Bounds.Width);
            Assert.Equal(200, w.DarkroomEnlargerRig.Bounds.Height);
            Assert.Equal(164, w.DarkroomCarrierBar.Bounds.Height);
            Assert.Equal(206, w.ProofingBody.Bounds.Height);
            Assert.Null(Saved().DarkroomRigHeight);
            Assert.Null(Saved().DarkroomCarrierHeight);
            Assert.Null(Saved().DarkroomProofHeight);
            Press(w, w.DarkroomProofSplitter, Key.Up);
            Assert.Equal(214, w.ProofingBody.Height);
            Drag(w, w.CompactProofingBtn, 0, 0);
            Assert.Equal(144, w.ProofingBody.Height);
            Assert.Null(Saved().DarkroomProofHeight);
            vm.IsTestStripOpen = false;
            Layout(w);
            Assert.False(w.DarkroomProofSplitter.IsVisible);
        }
        finally
        {
            w.Close();
            (s.DarkroomBenchWidth, s.DarkroomRigHeight, s.DarkroomCarrierHeight, s.DarkroomProofHeight) = old;
            Settings.Save();
        }
    }

    [AvaloniaFact]
    public void Cinema_maxima_adapt_to_the_viewer_and_all_grips_reset()
    {
        var s = Settings.Current;
        var old = (s.DiConsoleHeight, s.DiTimelineHeight, s.DiConsoleLeftWidth, s.DiConsoleRightWidth,
            s.DiGraphWidth, s.DiTimelineResized, s.DiTimelineCollapsed, s.DiGraphCollapsed);
        (s.DiConsoleHeight, s.DiTimelineHeight, s.DiConsoleLeftWidth, s.DiConsoleRightWidth,
            s.DiGraphWidth, s.DiTimelineResized, s.DiTimelineCollapsed, s.DiGraphCollapsed) = (256, 108, 380, 368, 320, false, false, false);
        using var vm = Develop(RenderWorkflowMode.CinemaDi);
        var w = new MainWindow { DataContext = vm, Width = 2560, Height = 1440 };
        try
        {
            w.Show();
            Drag(w, w.DiConsoleSplitter, 0, -200);
            Drag(w, w.DiTimelineSplitter, 0, -110);
            Drag(w, w.DiLeftSplitter, 220, 0);
            Drag(w, w.DiRightSplitter, -650, 0);
            Drag(w, w.DiGraphSplitter, -330, 0);
            var disk = Saved();
            Assert.Equal((440d, 220d, 580d, 960d, 640d), (disk.DiConsoleHeight, disk.DiTimelineHeight,
                disk.DiConsoleLeftWidth, disk.DiConsoleRightWidth, disk.DiGraphWidth));
            Assert.Equal(440, w.ConsoleScale.Bounds.Height);
            Assert.Equal(220, w.DiTimelineContainer.Bounds.Height);
            foreach (var (width, height) in new[] { (1040, 900), (800, 520), (2560, 1440) })
            {
                (w.Width, w.Height) = (width, height);
                Layout(w);
                Assert.True(w.PreviewViewport.Bounds.Height >= 240);
                Assert.True(w.PreviewViewport.Bounds.Width >= 560);
                Assert.Equal(SerialWires.ChooseTopology(width < 1040, w.GraphSlot.Bounds.Size), w.GraphWires.Topology);
            }
            Drag(w, w.DiConsoleSplitter, 0, 280);
            Assert.Equal(180, w.ConsoleScale.Bounds.Height);
            var gripBounds = w.DiLeftSplitter.Bounds;
            var left = w.DiLeftSplitter.TranslatePoint(default, w)!.Value;
            var right = w.DiLeftSplitter.TranslatePoint(new Point(gripBounds.Width, 0), w)!.Value;
            Assert.InRange(right.X - left.X, 5.5, 6.5);
            Press(w, w.DiLeftSplitter, Key.Left);
            Assert.InRange(s.DiConsoleLeftWidth, 571, 573);
            foreach (var grip in new[] { w.DiGraphSplitter, w.DiLeftSplitter, w.DiRightSplitter, w.DiConsoleSplitter, w.DiTimelineSplitter })
                Press(w, grip, Key.Enter);
            Assert.Equal((256d, 108d, 380d, 368d, 236d), (s.DiConsoleHeight, s.DiTimelineHeight,
                s.DiConsoleLeftWidth, s.DiConsoleRightWidth, s.DiGraphWidth));
            Assert.False(Saved().DiTimelineResized);
            Assert.Equal(112, w.DiTimelineContainer.Bounds.Height);
        }
        finally
        {
            w.Close();
            (s.DiConsoleHeight, s.DiTimelineHeight, s.DiConsoleLeftWidth, s.DiConsoleRightWidth,
                s.DiGraphWidth, s.DiTimelineResized, s.DiTimelineCollapsed, s.DiGraphCollapsed) = old;
            Settings.Save();
        }
    }

    [AvaloniaFact]
    public void Contact_sheet_restores_the_panel_after_drawer_mode()
    {
        var s = Settings.Current;
        var old = s.ContactSheetPanelWidth;
        s.ContactSheetPanelWidth = null;
        var w = new ContactSheetDialog();
        try
        {
            w.Show();
            Drag(w, w.ContactSheetSplitter, -160, 0);
            Assert.Equal(460, Saved().ContactSheetPanelWidth);
            w.Width = 899;
            Layout(w);
            Assert.False(w.ContactSheetSplitter.IsVisible);
            Assert.True(w.DrawerToggle.IsVisible);
            w.Width = 900;
            Layout(w);
            Assert.True(w.Mat.Bounds.Width >= 380);
            Assert.Equal(w.SettingsPanel.Bounds.Width, w.SettingsHeader.Bounds.Width);
            w.Width = 1180;
            Layout(w);
            Assert.Equal(460, w.SettingsPanel.Bounds.Width);
            Press(w, w.ContactSheetSplitter, Key.Right);
            Assert.Equal(452, Saved().ContactSheetPanelWidth);
            Drag(w, w.ContactSheetSplitter, 0, 0, 2);
            Assert.Equal(308, w.SettingsPanel.Bounds.Width);
            Assert.Null(Saved().ContactSheetPanelWidth);
        }
        finally
        {
            w.Close();
            s.ContactSheetPanelWidth = old;
            Settings.Save();
        }
    }

    [AvaloniaFact]
    public void Split_queue_and_controls_leave_room_for_the_preview()
    {
        var s = Settings.Current;
        var old = (s.SplitQueueWidth, s.SplitInspectorWidth);
        s.SplitQueueWidth = s.SplitInspectorWidth = null;
        using var image = new RenderTargetBitmap(new PixelSize(800, 400));
        StripPlan Plan(string name)
        {
            var plan = StripPlan.FromRects(name, false, [new(.1, .2, .4, .6), new(.5, .2, .4, .6)], 0, 1);
            plan.Preview = image;
            return plan;
        }
        var w = new SplitDialog([Plan("one.tif"), Plan("two.tif")]);
        try
        {
            w.Show();
            Drag(w, w.SplitQueueSplitter, 100, 0);
            Drag(w, w.SplitInspectorSplitter, -130, 0);
            Assert.Equal(260, Saved().SplitQueueWidth);
            Assert.Equal(380, Saved().SplitInspectorWidth);
            w.Width = 920;
            Layout(w);
            Assert.False(w.SplitQueueSplitter.IsVisible);
            Drag(w, w.QueueToggle, 0, 0);
            Assert.True(w.SplitQueueSplitter.IsVisible);
            Assert.True(w.PreviewPane.Bounds.Width >= 360, w.PreviewPane.Bounds.ToString());
            w.Width = 1140;
            Layout(w);
            Assert.Equal(380, w.Workspace.ColumnDefinitions[4].ActualWidth);
            Drag(w, w.SplitQueueSplitter, 0, 0, 2);
            Press(w, w.SplitInspectorSplitter, Key.Enter);
            Assert.Null(Saved().SplitQueueWidth);
            Assert.Null(Saved().SplitInspectorWidth);
            Assert.Equal(164, w.Queue.Bounds.Width);
            Assert.Equal(256, w.Workspace.ColumnDefinitions[4].ActualWidth);
        }
        finally
        {
            w.Close();
            (s.SplitQueueWidth, s.SplitInspectorWidth) = old;
            Settings.Save();
        }
    }
}
