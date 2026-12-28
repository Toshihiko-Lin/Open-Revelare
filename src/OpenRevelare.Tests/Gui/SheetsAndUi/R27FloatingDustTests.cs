using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class R27FloatingDustTests
{
    internal sealed class Studio : IDisposable
    {
        public readonly MainWindow Window;
        public readonly MainViewModel Vm;

        public Studio(MainViewModel? vm = null, RenderWorkflowMode mode = RenderWorkflowMode.Modern)
        {
            Vm = vm ?? new MainViewModel { HasImage = true };
            if (vm == null)
            {
                Vm.Frames.Add(new RollFrame("scan.tif"));
                Vm.PreviewImage = new RenderTargetBitmap(new PixelSize(300, 200));
            }
            Vm.EnterDevelop();
            Vm.RenderWorkflow = mode;
            Window = new MainWindow { DataContext = Vm, Width = 1440, Height = 900 };
            int onboarding = Settings.Current.OnboardingVersion;
            try
            {
                Settings.Current.OnboardingVersion = MainViewModel.CurrentOnboardingVersion;
                Window.Show();
                Layout();
            }
            finally { Settings.Current.OnboardingVersion = onboarding; }
        }

        public void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        public void Open()
        {
            Window.DustToolBtn.IsChecked = true;
            Click(Window.DustToolBtn);
            Layout();
            Assert.True(Window.DustFloatingPalette.IsEffectivelyVisible);
        }

        public Window Detach()
        {
            Click(Window.DetachDustBtn);
            Layout();
            var detached = Assert.Single(Window.OwnedWindows);
            detached.UpdateLayout();
            Assert.Same(Window.DustPaletteContent, detached.Content);
            Assert.Null(Window.DustFloatingPalette.Child);
            Assert.False(Window.DustFloatingPalette.IsVisible);
            Assert.True(Window.DockDustBtn.IsEffectivelyVisible);
            Assert.True(Window.DustInspectorPanel.IsEffectivelyVisible);
            Assert.Same(Vm, detached.DataContext);
            return detached;
        }

        public void AssertInBounds()
        {
            var bounds = Window.DustFloatingPalette.Bounds;
            Assert.Equal(300, bounds.Width);
            Assert.True(new Rect(Window.WorkspaceGrid.Bounds.Size).Deflate(8).Contains(bounds),
                $"{bounds} outside {Window.WorkspaceGrid.Bounds}");
            Assert.True(Window.DustApplyBtn.IsEffectivelyVisible && Window.DustCancelBtn.IsEffectivelyVisible);
        }

        public void Dispose()
        {
            Window.DataContext = null;
            Window.Close();
            Vm.Dispose();
        }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static bool KeyDown(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers };
        target.RaiseEvent(args);
        return args.Handled;
    }

    [AvaloniaTheory]
    [InlineData(RenderWorkflowMode.Modern)]
    [InlineData(RenderWorkflowMode.Darkroom)]
    public void Dust_preserves_the_zoomed_viewport_and_workflow(RenderWorkflowMode mode)
    {
        using var studio = new Studio(mode: mode);
        var w = studio.Window;
        if (mode == RenderWorkflowMode.Darkroom) studio.Vm.IsTestStripOpen = true;
        Click(w.Zoom200Btn);
        studio.Layout();
        Rect Preview() => new(w.ViewPort.TranslatePoint(default, w)!.Value, w.ViewPort.Bounds.Size);
        var before = Preview();
        var transform = w.ZoomGrid.RenderTransform!.Value;
        var parent = w.PreviewViewport.Parent;
        var point = w.ViewPort.TranslatePoint(new Point(20, 20), w)!.Value;
        var hit = w.InputHitTest(point);
        Assert.NotNull(hit);
        studio.Open();
        studio.AssertInBounds();
        Assert.Equal(before, Preview());
        Assert.Equal(transform, w.ZoomGrid.RenderTransform.Value);
        Assert.Same(parent, w.PreviewViewport.Parent);
        Assert.Same(hit, w.InputHitTest(point));
        Assert.False(w.DevelopExportGroup.IsEnabled);
        Assert.True(w.DustToolbar.IsEffectivelyVisible && w.RequiresManagedOverlay);
        var edge = w.PreviewViewport.TranslatePoint(new Point(w.PreviewViewport.Bounds.Width, 0), w.WorkspaceGrid)!.Value;
        Assert.Equal(edge.X - 14, w.DustFloatingPalette.Bounds.Right);
        Assert.Equal(edge.Y + 14, w.DustFloatingPalette.Bounds.Top);
        if (mode == RenderWorkflowMode.Modern)
            Assert.True(w.FilmRail.IsEffectivelyVisible && w.InspectorWorkspace.IsEffectivelyVisible &&
                w.WorkflowInspectorBody.IsEffectivelyVisible);
        else
        {
            Assert.True(w.DarkroomBench.IsEffectivelyVisible && w.DarkroomStageHost.IsEffectivelyVisible);
            Assert.False(w.ProofingContent.IsEnabled);
        }
        Click(w.DustPaletteCloseBtn);
        studio.Layout();
        Assert.Equal(before, Preview());
        Assert.True(w.DevelopExportGroup.IsEnabled && w.ProofingContent.IsEnabled);
        Assert.False(w.DustFloatingPalette.IsVisible || w.DustToolbar.IsVisible);
        if (mode == RenderWorkflowMode.Modern) Assert.False(w.RequiresManagedOverlay);
    }

    [AvaloniaFact]
    public void Drag_tracks_the_pointer_and_reclamps_on_resize_and_expand()
    {
        using var studio = new Studio();
        var w = studio.Window;
        studio.Open();
        var card = w.DustFloatingPalette;
        void Drag(double dx, double dy)
        {
            var from = w.DustPaletteHeader.TranslatePoint(new Point(52, 17), w)!.Value;
            var to = from + new Point(dx, dy);
            w.MouseMove(from);
            w.MouseDown(from, MouseButton.Left);
            w.MouseMove(to);
            w.MouseUp(to, MouseButton.Left);
            studio.Layout();
            studio.AssertInBounds();
        }
        var origin = card.Bounds.Position;
        Drag(-100, 36);
        Assert.Equal(origin + new Point(-100, 36), card.Bounds.Position);
        var moved = card.Bounds.Position;
        Click(w.DustCancelBtn);
        studio.Open();
        Assert.Equal(moved, card.Bounds.Position);
        Drag(-2000, -2000);
        Assert.Equal(new Point(8, 8), card.Bounds.Position);
        Click(w.DustPaletteCollapseBtn);
        studio.Layout();
        Assert.False(w.DustPaletteBody.IsVisible);
        Assert.True(w.DustPaletteHeader.IsEffectivelyVisible && w.DustPaletteFooter.IsEffectivelyVisible);
        Assert.True(card.Bounds.Height < 140);
        Drag(2000, 2000);
        Assert.Equal(w.WorkspaceGrid.Bounds.Width - 8, card.Bounds.Right);
        Assert.Equal(w.WorkspaceGrid.Bounds.Height - 8, card.Bounds.Bottom);
        w.Width = 1000;
        w.Height = 700;
        studio.Layout();
        studio.AssertInBounds();
        Click(w.DustPaletteCollapseBtn);
        w.DetectionSettings.IsExpanded = true;
        studio.Layout();
        Assert.True(w.DustPaletteBody.IsEffectivelyVisible);
        Assert.Equal(w.WorkspaceGrid.Bounds.Height - 140, w.DustPaletteBody.MaxHeight);
        studio.AssertInBounds();
        Assert.True(w.DustInspectorPanel.Extent.Height > w.DustInspectorPanel.Viewport.Height);
    }

    [AvaloniaFact]
    public async Task Detached_shortcuts_and_redocking_keep_live_edits_and_history()
    {
        using var studio = new Studio(await PhaseBRoll.Open());
        var w = studio.Window;
        var vm = studio.Vm;
        studio.Open();
        var tool = new ManualDustController { Mode = DustSpotMode.Clone };
        tool.SetSize(vm.DustSourceSize);
        tool.PickSource((.4, .4));
        tool.BeginStroke((.6, .6), .01);
        vm.EditManualDust(tool, tool.CompleteStroke());
        var original = Assert.Single(vm.ManualSpots);
        w.DustMaskViewBtn.IsChecked = true;
        Click(w.DustMaskViewBtn);
        var detached = studio.Detach();
        w.RequestedThemeVariant = w.ActualThemeVariant == ThemeVariant.Light ? ThemeVariant.Dark : ThemeVariant.Light;
        Assert.Equal(w.ActualThemeVariant, detached.ActualThemeVariant);
        Assert.True(vm.ShowDustMask);
        Assert.True(KeyDown(detached, Key.K));
        Assert.False(vm.ShowDustMask);
        detached.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.K });
        Assert.True(vm.ShowDustMask);
        Assert.True(KeyDown(detached, Key.A));
        Assert.True(w.DustVisualizeBtn.IsChecked);
        Assert.True(KeyDown(detached, Key.H));
        double size = vm.DustBrushSize, feather = w.DustFeather.Value;
        Assert.True(KeyDown(detached, Key.OemCloseBrackets));
        Assert.True(KeyDown(detached, Key.OemOpenBrackets, KeyModifiers.Shift));
        Assert.Equal(size + .001, vm.DustBrushSize, 5);
        Assert.Equal(feather - .05, w.DustFeather.Value, 5);
        var accel = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        Assert.True(KeyDown(detached, Key.Z, accel));
        Assert.Empty(vm.ManualSpots);
        Assert.True(KeyDown(detached, Key.Y, accel));
        Assert.Equal(original, Assert.Single(vm.ManualSpots));
        var input = w.DustRadiusSlider.GetVisualDescendants().OfType<TextBox>().First();
        KeyDown(input, Key.A);
        Assert.True(w.DustVisualizeBtn.IsChecked);
        Click(w.DockDustBtn);
        studio.Layout();
        Assert.Null(detached.Content);
        Assert.Same(w.DustPaletteContent, w.DustFloatingPalette.Child);
        Assert.True(w.DustFloatingPalette.IsVisible && w.DustToolbar.IsVisible && vm.ShowDustMask);
        Assert.Equal(feather - .05, w.DustFeather.Value, 5);
        studio.Detach().Close();
        studio.Layout();
        Assert.True(w.DustFloatingPalette.IsVisible && w.DustToolbar.IsVisible);
        Assert.Equal(original, Assert.Single(vm.ManualSpots));
        Assert.True(KeyDown(studio.Detach(), Key.Escape));
        Assert.Empty(w.OwnedWindows);
        Assert.False(w.DustToolbar.IsVisible || w.DustFloatingPalette.IsVisible);
        await PhaseBRoll.Settle(vm);
        studio.Open();
        var next = studio.Detach();
        vm.CurrentFrame = vm.Frames.First(frame => frame != vm.CurrentFrame);
        Assert.False(next.IsVisible || w.DustToolbar.IsVisible);
        Assert.Same(w.DustPaletteContent, w.DustFloatingPalette.Child);
        await PhaseBRoll.Settle(vm);
    }

    [AvaloniaFact]
    public void Detached_apply_cancel_library_and_owner_close_return_content_once()
    {
        using var studio = new Studio();
        var w = studio.Window;
        foreach (Action exit in new Action[] { () => Click(w.DustApplyBtn), () => Click(w.DustCancelBtn),
                     () => studio.Vm.ShowLibrary = true, () => { w.DataContext = null; w.Close(); } })
        {
            studio.Vm.EnterDevelop();
            studio.Open();
            var detached = studio.Detach();
            exit();
            Assert.False(detached.IsVisible);
            Assert.Null(detached.Content);
            Assert.Same(w.DustPaletteContent, w.DustFloatingPalette.Child);
            Assert.False(w.DustFloatingPalette.IsVisible || w.DustToolbar.IsVisible);
        }
    }
}
