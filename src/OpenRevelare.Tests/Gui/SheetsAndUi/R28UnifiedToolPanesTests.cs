using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.Views;
using Xunit;
using Studio = OpenRevelare.Tests.R27FloatingDustTests.Studio;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class R28UnifiedToolPanesTests
{
    private static void Click(Button button)
    {
        if (button is ToggleButton toggle) toggle.IsChecked = !toggle.IsChecked;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void Press(Control control, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var e = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers };
        control.RaiseEvent(e);
        Assert.True(e.Handled, $"{modifiers} {key} unhandled in {control}, focus={TopLevel.GetTopLevel(control)?.FocusManager?.GetFocusedElement()}");
    }

    private static Rect Viewer(MainWindow w) => new(w.ViewPort.TranslatePoint(default, w)!.Value, w.ViewPort.Bounds.Size);

    private static void AssertDust(MainWindow w)
    {
        Assert.True(w.PreviewNormalTools.IsEffectivelyVisible && w.DustToolBtn.IsChecked == true);
        Assert.False(w.LoupeToggleBtn.IsEnabled);
        Assert.True(w.DustPaletteContent.IsVisualAncestorOf(w.DustToolbar));
        foreach (var button in new Button[] { w.DustAddBtn, w.DustEraseBtn, w.DustMaskViewBtn, w.DustCompareBtn })
        {
            Assert.True(w.DustToolbar.IsVisualAncestorOf(button));
            Assert.True(button.IsEffectivelyVisible);
            Assert.True(new Rect(w.DustToolbar.Bounds.Size).Contains(
                new Rect(button.TranslatePoint(default, w.DustToolbar)!.Value, button.Bounds.Size)));
        }
        Assert.Equal(w.DustAddBtn.Bounds.Width, w.DustEraseBtn.Bounds.Width, 0);
        Assert.Equal(w.DustMaskViewBtn.Bounds.Width, w.DustCompareBtn.Bounds.Width, 0);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Floating_tools_keep_the_viewer_and_sidebar_and_transfer_live_content(bool calibration)
    {
        using var studio = new Studio(await PhaseBRoll.Open());
        var w = studio.Window;
        if (calibration) studio.Vm.EnterFilmCalibration();
        studio.Layout();
        var before = Viewer(w);
        Control sidebar = calibration ? w.FilmCalibrationPanel : w.WorkflowInspectorBody;
        var crop = calibration ? w.CalibrationCropBtn : w.QuickCropBtn;
        Click(crop);
        studio.Layout();
        Assert.Equal(before, Viewer(w));
        Assert.True(sidebar.IsEffectivelyVisible && w.CropFloatingPalette.IsEffectivelyVisible && w.RequiresManagedOverlay);
        Assert.True(w.CropAspectPresetSection.IsEffectivelyVisible && w.CropRotationSliderSection.IsEffectivelyVisible);
        Assert.False(w.DarkroomCropInteractiveHint.IsVisible);
        var edge = w.PreviewViewport.TranslatePoint(new Point(w.PreviewViewport.Bounds.Width, 0), w.WorkspaceGrid)!.Value;
        Assert.Equal(edge.X - 14, w.CropFloatingPalette.Bounds.Right);
        Assert.Equal(edge.Y + 14, w.CropFloatingPalette.Bounds.Top);
        Click(w.DetachCropBtn);
        studio.Layout();
        var detached = Assert.Single(w.OwnedWindows);
        Assert.Same(w.CropPaletteContent, detached.Content);
        Assert.Same(studio.Vm, detached.DataContext);
        Assert.True(w.DockCropBtn.IsEffectivelyVisible && w.CropDoneBtn.IsEffectivelyVisible);
        Assert.False(w.CropFloatingPalette.IsVisible);
        Assert.Equal(before, Viewer(w));
        w.RequestedThemeVariant = w.ActualThemeVariant == ThemeVariant.Light ? ThemeVariant.Dark : ThemeVariant.Light;
        Assert.Equal(w.ActualThemeVariant, detached.ActualThemeVariant);
        var accel = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        double rotation = studio.Vm.Rotation;
        studio.Vm.Rotation = rotation + 1;
        Press(detached, Key.Z, accel);
        Assert.Equal(rotation, studio.Vm.Rotation);
        Assert.Same(w.CropPaletteContent, detached.Content);
        Press(detached, Key.Y, accel);
        Assert.Equal(rotation + 1, studio.Vm.Rotation);
        Click(w.DockCropBtn);
        studio.Layout();
        Assert.Same(w.CropPaletteContent, w.CropFloatingPalette.Child);
        Assert.Null(detached.Content);
        Assert.True(w.RequiresManagedOverlay && studio.Vm.CropEditing);
        Click(w.DetachCropBtn);
        Press(Assert.Single(w.OwnedWindows), Key.Escape);
        Assert.Empty(w.OwnedWindows);
        Assert.False(studio.Vm.CropEditing || w.CropFloatingPalette.IsVisible);
        Assert.True(w.DustToolBtn.IsEffectivelyVisible);
        studio.Open();
        AssertDust(w);
        Assert.True(sidebar.IsEffectivelyVisible);
        Click(w.DustAddBtn);
        Assert.True(w.DustAddBtn.IsChecked);
        studio.Detach();
        AssertDust(w);
        Click(crop);
        studio.Layout();
        Assert.Empty(w.OwnedWindows);
        Assert.False(w.DustToolbar.IsVisible);
        Assert.True(w.CropFloatingPalette.IsEffectivelyVisible);
        Click(w.CropPaletteCloseBtn);
        await PhaseBRoll.Settle(studio.Vm);
    }

    [AvaloniaTheory]
    [InlineData(1000, 700, true)]
    [InlineData(1280, 800, true)]
    [InlineData(1440, 900, false)]
    [InlineData(1920, 1080, false)]
    public void Cinema_shares_one_tile_and_restores_the_graph_on_detach_and_exit(int width, int height, bool ribbon)
    {
        var settings = Settings.Current;
        var old = (settings.CinemaToolWidth, settings.DiGraphWidth, settings.DiGraphCollapsed);
        try
        {
            settings.CinemaToolWidth = null;
            settings.DiGraphWidth = 320;
            settings.DiGraphCollapsed = false;
            using var studio = new Studio(mode: RenderWorkflowMode.CinemaDi);
            var w = studio.Window;
            (w.Width, w.Height) = (width, height);
            studio.Layout();
            var before = Viewer(w);
            void CheckTile(bool dust)
            {
                studio.Layout();
                Assert.True(w.GradingConsole.IsEffectivelyVisible && w.CinemaToolPane.IsEffectivelyVisible);
                Assert.False(w.DustFloatingPalette.IsVisible || w.CropFloatingPalette.IsVisible);
                Assert.Same(dust ? w.DustPaletteContent : w.CropPaletteContent, w.CinemaToolHost.Child);
                Assert.Equal(312, w.CinemaToolPane.Bounds.Width);
                Assert.Equal(6, w.CinemaToolSplitter.Bounds.Width);
                Assert.True(w.PreviewWorkspace.Bounds.Width >= 420);
                Assert.True(w.PreviewWorkspace.Bounds.Right <= w.CinemaToolSplitter.Bounds.Left);
                Assert.Equal(ribbon ? 0 : 1, Grid.GetRow(w.SerialGraph));
                Assert.Equal(ribbon ? 5 : 1, Grid.GetColumnSpan(w.SerialGraph));
                if (ribbon) Assert.Equal(46, w.SerialGraph.Bounds.Height);
                else Assert.Equal(w.SerialGraph.Bounds.Right, w.CinemaToolSplitter.Bounds.Left);
                foreach (Control row in new Control[] { w.DiTimelineSplitter, w.DiTimelineContainer, w.DiConsoleSplitter, w.ConsoleScale })
                    Assert.Equal(5, Grid.GetColumnSpan(row));
                if (dust) AssertDust(w);
                else Assert.True(w.CropDoneBtn.IsEffectivelyVisible && w.CropAspectPresetSection.IsEffectivelyVisible &&
                    w.CropRotationSliderSection.IsEffectivelyVisible);
            }
            void CheckRestored()
            {
                studio.Layout();
                Assert.Null(w.CinemaToolHost.Child);
                Assert.False(w.CinemaToolPane.IsVisible || w.CinemaToolSplitter.IsVisible);
                Assert.Equal(0, w.CinemaWorkspace.ColumnDefinitions[4].ActualWidth);
                Assert.Equal(before, Viewer(w));
                Assert.Equal(width < 1040 ? 0 : 1, Grid.GetRow(w.SerialGraph));
            }

            Click(w.DustToolBtn);
            CheckTile(true);
            Click(w.CinemaToolDetachBtn);
            CheckRestored();
            Assert.Same(w.DustPaletteContent, Assert.Single(w.OwnedWindows).Content);
            AssertDust(w);
            Click(w.DockDustBtn);
            CheckTile(true);
            Click(w.QuickCropBtn);
            CheckTile(false);
            Assert.False(w.DustToolbar.IsVisible);
            Click(w.CinemaToolDetachBtn);
            CheckRestored();
            Assert.Same(w.CropPaletteContent, Assert.Single(w.OwnedWindows).Content);
            Click(w.DockCropBtn);
            CheckTile(false);
            Click(w.DustToolBtn);
            CheckTile(true);
            Assert.False(studio.Vm.CropEditing);
            Click(w.CinemaToolCloseBtn);
            CheckRestored();
            Click(w.QuickCropBtn);
            CheckTile(false);
            Click(w.CinemaToolCloseBtn);
            CheckRestored();
        }
        finally { (settings.CinemaToolWidth, settings.DiGraphWidth, settings.DiGraphCollapsed) = old; }
    }

    [AvaloniaFact]
    public void Cinema_grip_clamps_persists_resets_and_protects_the_viewer_with_a_wide_graph()
    {
        var settings = Settings.Current;
        var old = (settings.CinemaToolWidth, settings.DiGraphWidth, settings.DiGraphCollapsed);
        try
        {
            settings.DiGraphCollapsed = false;
            settings.DiGraphWidth = 640;
            settings.CinemaToolWidth = 312;
            using var studio = new Studio(mode: RenderWorkflowMode.CinemaDi);
            var w = studio.Window;
            Click(w.QuickCropBtn);
            studio.Layout();
            var grip = w.CinemaToolSplitter;
            Point Center() => grip.TranslatePoint(new Rect(grip.Bounds.Size).Center, w)!.Value;
            void Drag(double dx)
            {
                var start = Center();
                var end = start + new Vector(dx, 0);
                w.MouseMove(start);
                w.MouseDown(start, MouseButton.Left);
                w.MouseMove(end);
                w.MouseUp(end, MouseButton.Left);
                studio.Layout();
            }
            Drag(-250);
            Assert.Equal(440, settings.CinemaToolWidth);
            Assert.Equal(440, w.CinemaToolPane.Bounds.Width);
            Assert.Equal(0, Grid.GetRow(w.SerialGraph));
            Click(w.CinemaToolCloseBtn);
            Click(w.DustToolBtn);
            studio.Layout();
            Assert.Equal(440, w.CinemaToolPane.Bounds.Width);
            Drag(260);
            Assert.Equal(260, settings.CinemaToolWidth);
            Assert.Equal(1, Grid.GetRow(w.SerialGraph));
            var center = Center();
            w.MouseMove(center);
            for (int i = 0; i < 2; i++)
            {
                w.MouseDown(center, MouseButton.Left);
                w.MouseUp(center, MouseButton.Left);
            }
            studio.Layout();
            Assert.Equal(312, settings.CinemaToolWidth);
            Press(grip, Key.Left);
            Assert.Equal(320, settings.CinemaToolWidth);
            Press(grip, Key.Enter);
            Assert.Equal(312, settings.CinemaToolWidth);
            Assert.Equal(640, settings.DiGraphWidth);
            Assert.False(settings.DiGraphCollapsed);
        }
        finally
        {
            (settings.CinemaToolWidth, settings.DiGraphWidth, settings.DiGraphCollapsed) = old;
            Settings.Save();
        }
    }

    [AvaloniaFact]
    public void Crop_drag_collapse_resize_and_owner_close_preserve_single_ownership()
    {
        using var studio = new Studio();
        var w = studio.Window;
        Click(w.QuickCropBtn);
        studio.Layout();
        var palette = w.CropFloatingPalette;
        var from = w.CropPaletteHeader.TranslatePoint(new Point(58, 17), w)!.Value;
        var to = from + new Vector(2000, 2000);
        w.MouseMove(from);
        w.MouseDown(from, MouseButton.Left);
        w.MouseMove(to);
        w.MouseUp(to, MouseButton.Left);
        studio.Layout();
        Assert.Equal(w.WorkspaceGrid.Bounds.Width - 8, palette.Bounds.Right);
        Assert.Equal(w.WorkspaceGrid.Bounds.Height - 8, palette.Bounds.Bottom);
        Click(w.CropPaletteCollapseBtn);
        studio.Layout();
        Assert.False(w.CropInspectorPanel.IsEffectivelyVisible);
        Assert.True(w.CropDoneBtn.IsEffectivelyVisible);
        w.Width = 800;
        w.Height = 520;
        Click(w.CropPaletteCollapseBtn);
        w.AutoCrop135Expander.IsExpanded = true;
        studio.Layout();
        Assert.True(new Rect(w.WorkspaceGrid.Bounds.Size).Deflate(8).Contains(palette.Bounds));
        Assert.True(w.CropInspectorPanel.Extent.Height > w.CropInspectorPanel.Viewport.Height);
        Click(w.DetachCropBtn);
        var window = Assert.Single(w.OwnedWindows);
        w.DataContext = null;
        w.Close();
        Assert.False(window.IsVisible);
        Assert.Null(window.Content);
        Assert.Same(w.CropPaletteContent, palette.Child);
    }

    [AvaloniaFact]
    public void Darkroom_supplement_keeps_the_easel_and_proofs_in_place_without_creating_a_crop()
    {
        using var studio = new Studio(mode: RenderWorkflowMode.Darkroom);
        var w = studio.Window;
        studio.Vm.IsTestStripOpen = true;
        studio.Layout();
        var before = Viewer(w);
        var crop = studio.Vm.CurrentCrop;
        Click(w.QuickCropBtn);
        studio.Layout();
        Assert.Equal(before, Viewer(w));
        Assert.True(w.DarkroomBench.IsEffectivelyVisible && w.ProofingDock.IsVisible && !w.ProofingContent.IsEnabled);
        Assert.False(studio.Vm.CropEditing || w.CropAspectPresetSection.IsVisible || w.CropRotationSliderSection.IsVisible);
        Assert.True(w.DarkroomCropInteractiveHint.IsEffectivelyVisible);
        foreach (Control item in new Control[] { w.CropOrientationTools, w.StraightenHBtn, w.StraightenVBtn,
                     w.AutoCrop135Expander, w.CropDoneBtn, w.DarkroomPaperEaselBtn })
            Assert.True(item.IsEffectivelyVisible && item.IsEffectivelyEnabled, item.Name);
        Click(w.DetachCropBtn);
        studio.Layout();
        var detached = Assert.Single(w.OwnedWindows);
        Assert.Equal(400, detached.Height);
        Assert.True(w.DarkroomCropInteractiveHint.IsEffectivelyVisible);
        Assert.False(w.ProofingContent.IsEnabled);
        Click(w.CropDoneBtn);
        studio.Layout();
        Assert.Empty(w.OwnedWindows);
        Assert.True(w.ProofingContent.IsEnabled && w.DarkroomBench.IsEffectivelyVisible);
        Assert.Equal(before, Viewer(w));
        Assert.Equal(crop, studio.Vm.CurrentCrop);
    }
}
