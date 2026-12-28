using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class V4Wave1ShellViewerTests
{
    [AvaloniaFact]
    public void Transfers_preserve_single_ownership_across_panel_and_decorator_hosts()
    {
        var panel = new Grid();
        var slot = new Border();
        var child = new Border();
        for (int i = 0; i < 20; i++)
        {
            WorkspaceControlHost.Transfer(child, panel);
            WorkspaceControlHost.Transfer(child, panel);
            Assert.Null(slot.Child);
            Assert.Same(child, Assert.Single(panel.Children));
            WorkspaceControlHost.Transfer(child, slot);
            WorkspaceControlHost.Transfer(child, slot);
            Assert.Empty(panel.Children);
            Assert.Same(slot, child.Parent);
        }
    }

    [AvaloniaFact]
    public void Loupe_preserves_neutral_preview_and_overlays_the_registered_patch()
    {
        using var source = new RenderTargetBitmap(new PixelSize(300, 300));
        using (var dc = source.CreateDrawingContext())
        {
            dc.FillRectangle(Brushes.Gray, new Rect(0, 0, 300, 300));
            dc.FillRectangle(Brushes.White, new Rect(150, 0, 150, 300));
        }
        using var patch = new RenderTargetBitmap(new PixelSize(40, 40));
        using (var dc = patch.CreateDrawingContext())
            dc.FillRectangle(Brushes.Red, new Rect(0, 0, 40, 40));
        var lens = new PreviewLoupeOverlay
        {
            Source = source, ImageBoundsInViewport = new Rect(0, 0, 300, 300),
            Patch = patch, PatchBoundsInViewport = new Rect(140, 140, 20, 20),
            PointerPosition = new Point(150, 150)
        };
        lens.Measure(new Size(300, 300));
        lens.Arrange(new Rect(0, 0, 300, 300));
        foreach (bool darkroom in new[] { false, true })
        {
            lens.IsDarkroomMode = darkroom;
            using var render = new RenderTargetBitmap(new PixelSize(300, 300));
            render.Render(lens);
            using var stream = new MemoryStream();
            render.Save(stream);
            using var pixels = SkiaSharp.SKBitmap.Decode(stream.ToArray());
            Assert.Equal(SkiaSharp.SKColors.Gray, pixels.GetPixel(100, 160));
            Assert.Equal(SkiaSharp.SKColors.White, pixels.GetPixel(200, 160));
            Assert.Equal(SkiaSharp.SKColors.Red, pixels.GetPixel(160, 160));
            Assert.Equal(darkroom ? 0 : 255, pixels.GetPixel(55, 55).Alpha);
        }
    }

    private sealed class Viewer : IDisposable
    {
        public readonly MainViewModel Vm = new() { HasImage = true };
        public readonly MainWindow Window;
        public Viewer()
        {
            Vm.Frames.Add(new RollFrame("scan.tif"));
            Vm.EnterDevelop();
            Vm.PreviewImage = new RenderTargetBitmap(new PixelSize(300, 200));
            Window = new MainWindow { DataContext = Vm, Width = 1280, Height = 800 };
            Window.Show();
            Window.UpdateLayout();
        }

        public T Get<T>(string name) where T : Control => Window.FindControl<T>(name)!;
        public Point Center(string name)
        {
            var c = Get<Control>(name);
            return c.TranslatePoint(new Rect(c.Bounds.Size).Center, Window)!.Value;
        }
        public void Click(string name)
        {
            Window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var point = Center(name);
            Window.MouseMove(point);
            Window.MouseDown(point, MouseButton.Left);
            Window.MouseUp(point, MouseButton.Left);
            Window.UpdateLayout();
        }
        public void Dispose()
        {
            Window.Close();
            Vm.Dispose();
        }
    }

    [AvaloniaFact]
    public void Shared_controls_survive_workflow_and_context_switches()
    {
        using var view = new Viewer();
        var vm = view.Vm;
        var controls = new[] { "PreviewViewport", "ScopeBezel", "WorkflowCurves", "LensCorrectionExpander" }
            .Select(view.Get<Control>).ToArray();
        for (int pass = 0; pass < 2; pass++)
        foreach (var mode in new[] { RenderWorkflowMode.Modern, RenderWorkflowMode.CinemaDi, RenderWorkflowMode.Darkroom })
        {
            vm.RenderWorkflow = mode;
            view.Window.UpdateLayout();
            Assert.Same(view.Get<Border>(mode == RenderWorkflowMode.CinemaDi ? "DiCurvesHost" : "StandardCurvesHost"), controls[2].Parent);
            view.Click("LoupeToggleBtn");
            Assert.True(view.Window.IsLoupeActive, $"Loupe {mode} {pass}");
            Assert.Equal(mode == RenderWorkflowMode.Darkroom, view.Get<PreviewLoupeOverlay>("PreviewLoupe").IsDarkroomMode);
            view.Click("QuickCropBtn");
            Assert.False(view.Window.IsLoupeActive);
            Assert.Equal(mode != RenderWorkflowMode.Darkroom, vm.CropEditing);
            Assert.True(view.Window.CropDoneBtn.IsEffectivelyVisible);
            view.Click(mode == RenderWorkflowMode.CinemaDi ? "CinemaToolCloseBtn" : "CropPaletteCloseBtn");
            view.Click("DustToolBtn");
            Assert.True(view.Get<StackPanel>("DustToolbar").IsVisible, $"Dust {mode} {pass}");
            view.Click("DustApplyBtn");
            Assert.False(view.Get<StackPanel>("DustToolbar").IsVisible, $"Dust still open {mode}");
            Assert.True(view.Get<ToggleButton>("LoupeToggleBtn").IsEffectivelyVisible, $"Missing loupe {mode}");
            vm.EnterFilmCalibration();
            vm.ExitFilmCalibration();
            var tabs = view.Get<TabControl>("PanelTabs");
            tabs.SelectedItem = view.Get<TabItem>("InfoPage");
            tabs.SelectedItem = view.Get<TabItem>("WorkbenchPage");
            view.Window.UpdateLayout();
            foreach (var control in controls)
            {
                Assert.NotNull(control.Parent);
                Assert.Same(control, view.Get<Control>(control.Name!));
            }
        }
    }

    [AvaloniaFact]
    public void Zoom_presets_double_click_and_keyboard_share_the_pointer_anchor()
    {
        using var view = new Viewer();
        var window = view.Window;
        var grid = view.Get<Grid>("ZoomGrid");
        var point = view.Center("ViewPort") + new Vector(30, 15);
        window.MouseMove(point);
        var before = window.TranslatePoint(point, grid)!.Value;
        window.KeyPress(Key.Z, RawInputModifiers.None, PhysicalKey.Z, "z");
        Assert.True(view.Get<ToggleButton>("Zoom100Btn").IsChecked);
        var after = window.TranslatePoint(point, grid)!.Value;
        Assert.Equal(before.X, after.X, 5);
        Assert.Equal(before.Y, after.Y, 5);
        window.KeyPress(Key.Z, RawInputModifiers.None, PhysicalKey.Z, "z");
        Assert.True(view.Get<ToggleButton>("ZoomFitBtn").IsChecked);
        view.Click("ViewPort");
        view.Click("ViewPort");
        Assert.True(view.Get<ToggleButton>("Zoom100Btn").IsChecked);
        view.Click("Zoom200Btn");
        Assert.True(view.Get<ToggleButton>("Zoom200Btn").IsChecked);
        var accel = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        window.KeyPress(Key.D1, accel, PhysicalKey.Digit1, "1");
        Assert.True(view.Get<ToggleButton>("Zoom100Btn").IsChecked);
        window.KeyPress(Key.D2, accel, PhysicalKey.Digit2, "2");
        Assert.True(view.Get<ToggleButton>("Zoom200Btn").IsChecked);
        view.Click("ZoomFitBtn");
        Assert.True(view.Get<ToggleButton>("ZoomFitBtn").IsChecked);
        window.MouseWheel(point, new Vector(0, 12), RawInputModifiers.Control);
        Assert.True(grid.RenderTransform!.Value.M11 >= 4.5);
        Assert.Equal(before.X, window.TranslatePoint(point, grid)!.Value.X, 5);
        window.MouseDown(point, MouseButton.Left);
        window.MouseMove(point + new Vector(12, 0), RawInputModifiers.LeftMouseButton);
        window.MouseUp(point, MouseButton.Left);
        Assert.NotEqual(before.X, window.TranslatePoint(point, grid)!.Value.X);
    }

    [AvaloniaFact]
    public void Temporary_and_pinned_loupe_route_wheel_and_release_native_surface()
    {
        using var view = new Viewer();
        var window = view.Window;
        var lens = view.Get<PreviewLoupeOverlay>("PreviewLoupe");
        var point = view.Center("ViewPort");
        window.MouseMove(point);
        bool initial = window.RequiresManagedOverlay;
        window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, "");
        Assert.True(window.IsLoupeActive);
        Assert.True(window.RequiresManagedOverlay);
        window.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, "");
        Assert.False(window.IsLoupeActive);
        view.Click("LoupeToggleBtn");
        Assert.Same(view.Vm.PreviewImage, lens.Source);
        Assert.Equal(224, lens.ApertureSize);
        Assert.Equal(2.6, lens.Magnification);
        void Wheel(int step, RawInputModifiers mods = RawInputModifiers.None) => window.MouseWheel(point, new Vector(0, step), mods);
        Wheel(1);
        Wheel(1, RawInputModifiers.Shift);
        Assert.Equal(242, lens.ApertureSize);
        Assert.Equal(3, lens.Magnification);
        foreach (int direction in new[] { 1, -1 })
        {
            for (int i = 0; i < 14; i++)
            {
                Wheel(direction);
                Wheel(direction, RawInputModifiers.Shift);
            }
            Assert.Equal(direction > 0 ? 360 : 150, lens.ApertureSize);
            Assert.Equal(direction > 0 ? 6 : 1.8, lens.Magnification);
        }
        Wheel(1, RawInputModifiers.Control);
        Assert.Equal(150, lens.ApertureSize);
        Assert.False(view.Get<ToggleButton>("ZoomFitBtn").IsChecked);
        window.UpdateLayout();
        window.MouseMove(lens.TranslatePoint(new Point(1, 1), window)!.Value);
        Assert.Equal(new Point(4, 4), lens.Aperture.TopLeft);
        using var bitmap = new RenderTargetBitmap(new PixelSize(1280, 800));
        bitmap.Render(window);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
        Assert.False(window.IsLoupeActive);
        Assert.Null(lens.Source);
        Assert.Equal(initial, window.RequiresManagedOverlay);
    }
}
