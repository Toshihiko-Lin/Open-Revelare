using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Core;
using OpenRevelare.Gui;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;
using static OpenRevelare.Gui.Controls.DarkroomCarrierStackMath;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class V4Wave4CarrierLightboxTests(ITestOutputHelper output)
{
    [Fact]
    public void Five_slots_taper_and_omit_missing_neighbors()
    {
        int?[] Slots(int center) => Enumerable.Range(-2, 5).Select(d => Index(center, 7, d)).ToArray();
        Assert.Equal(new int?[] { null, null, 0, 1, 2 }, Slots(0));
        Assert.Equal(new int?[] { 1, 2, 3, 4, 5 }, Slots(3));
        Assert.Equal(new int?[] { 4, 5, 6, null, null }, Slots(6));
        Assert.Equal((-18d, 4d, .9, -4.4), Pose(-2, 0, 70));
        Assert.Equal((10d, 2d, .95, 2.2), Pose(1, 0, 70));
        Assert.Equal((140d, 0d, 1d, 0d), Pose(2, 1, 70));
        double mid = Interpolate(0, 1, 60, 210);
        Assert.InRange(mid, .5, .99);
        Assert.Equal(mid, Interpolate(mid, 0, 0, 210));
        Assert.Equal(0, Interpolate(mid, 0, 210, 210));
    }

    private const string Motion = "OPENREVELARE_REDUCED_MOTION";

    private static async Task WithWindow(bool reduced, Func<MainWindow, MainViewModel, Task> run)
    {
        string? previous = Environment.GetEnvironmentVariable(Motion);
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
        await PhaseBRoll.Settle(vm);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        try
        {
            Environment.SetEnvironmentVariable(Motion, reduced ? "1" : null);
            window.Show();
            Layout(window);
            await run(window, vm);
        }
        finally
        {
            window.DataContext = null;
            window.Close();
            Environment.SetEnvironmentVariable(Motion, previous);
        }
    }

    private static void Layout(MainWindow window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Press(MainWindow window, Control target, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Layout(window);
        var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left, modifiers);
        window.MouseUp(point, MouseButton.Left, modifiers);
    }

    [AvaloniaFact]
    public Task Enlarged_stack_fits_the_bench_at_rest_and_fanned() => WithWindow(true, async (window, vm) =>
    {
        while (vm.Frames.Count < 5)
            vm.Frames.Add(new RollFrame(vm.Frames[0].Path) { Params = vm.Frames[0].Params.Clone() });
        vm.CurrentFrame = vm.Frames[2];
        await PhaseBRoll.Settle(vm);
        Assert.True(vm.IsDarkroomWorkflow);
        var stack = window.CarrierStack;
        foreach (var (width, height) in new[] { (1000, 700), (1280, 800), (1440, 900) })
        {
            window.Width = width; window.Height = height;
            stack.SetFanPreview(false);
            Layout(window);
            var bar = window.DarkroomCarrierBar.Bounds;
            Assert.Equal(height < 820 ? 136 : 164, bar.Height);
            Assert.True(window.BenchScroll.Bounds.Bottom <= bar.Top && bar.Bottom <= window.DarkroomBench.Bounds.Height,
                $"Scroll {window.BenchScroll.Bounds}, carrier {bar}, bench {window.DarkroomBench.Bounds}");
            var front = stack.Children[2].Bounds;
            Assert.Equal(height < 820 ? 138 : 156, front.Width);
            Assert.Equal(1.5, front.Width / front.Height, 2);
            stack.SetFanPreview(true);
            Layout(window);
            double right = 0;
            Assert.Equal(5, stack.Children.Count);
            foreach (var card in stack.Children)
            {
                Assert.True(card.IsVisible && card.Bounds.Width >= 60, $"Visible {card.IsVisible}, bounds {card.Bounds}, current {vm.Frames.IndexOf(vm.CurrentFrame!)}");
                Assert.True(new Rect(stack.Bounds.Size).Contains(card.Bounds), $"{card.Bounds} in {stack.Bounds.Size}");
                Assert.True(card.Bounds.Left > right, $"{card.Bounds} overlaps {right}");
                right = card.Bounds.Right;
            }
        }
    });

    [AvaloniaFact]
    public Task Cards_route_checks_clicks_and_wheel_without_idle_motion() => WithWindow(true, async (window, vm) =>
    {
        var stack = window.CarrierStack;
        Assert.NotNull(vm.CurrentFrame!.NegativeThumbnail);
        Assert.NotSame(vm.CurrentFrame.Thumbnail, vm.CurrentFrame.NegativeThumbnail);
        var pixels = new ImageBuffer(480, 320);
        Array.Fill(pixels.Data, .3f);
        using var negative = vm.CreateNegativeThumbnail(pixels, new FrameParams
            { CropRect = (.25, .25, .5, .25), QuarterTurns = 1, FlipH = true }, vm.CurrentFrame.Path);
        Assert.Equal(224, negative.PixelSize.Height);
        Assert.InRange(negative.PixelSize.Width, 148, 150);
        Assert.True(pixels.Data.AsSpan().IndexOfAnyExcept(.3f) < 0);
        stack.Focus(NavigationMethod.Tab);
        Layout(window);
        Assert.Equal(1, stack.FanProgress);
        Assert.False(stack.Animating);
        var next = stack.Children[3];
        var check = next.GetVisualDescendants().OfType<CheckBox>().Single();
        Assert.True(check.TranslatePoint(new Point(0, check.Bounds.Height), next)!.Value.Y <= next.Bounds.Height);
        Press(window, check);
        Assert.True(vm.Frames[1].IsSelected);
        Assert.Same(vm.Frames[0], vm.CurrentFrame);
        Press(window, next);
        Assert.Same(vm.Frames[1], vm.CurrentFrame);
        await PhaseBRoll.Settle(vm);
        window.MouseWheel(stack.TranslatePoint(new Point(100, 22), window)!.Value, new Vector(0, 1));
        Assert.Same(vm.Frames[0], vm.CurrentFrame);
        await PhaseBRoll.Settle(vm);
        Assert.False(stack.Animating || window.DarkroomEnlargerRig.Animating);
    });

    [AvaloniaFact]
    public async Task Removal_and_close_release_both_images()
    {
        using var vm = await PhaseBRoll.Open();
        var removed = vm.CurrentFrame!;
        Assert.NotNull(removed.NegativeThumbnail);
        vm.RemoveFrames();
        await PhaseBRoll.Settle(vm);
        Assert.Null(removed.Thumbnail);
        Assert.Null(removed.NegativeThumbnail);
        var remaining = Assert.Single(vm.Frames);
        Assert.NotNull(remaining.NegativeThumbnail);
        vm.Dispose();
        Assert.Null(remaining.Thumbnail);
        Assert.Null(remaining.NegativeThumbnail);
    }

    [AvaloniaFact]
    public Task Workspace_modes_batch_selection_and_load() => WithWindow(true, async (window, vm) =>
    {
        while (vm.Frames.Count < 32) vm.Frames.Add(new RollFrame(vm.Frames[0].Path) { Params = vm.Frames[0].Params.Clone() });
        Click(window.DarkroomCarrierButton);
        foreach (var (width, height) in new[] { (1440, 900), (1280, 800), (1000, 700) })
        {
            window.Width = width; window.Height = height;
            Layout(window);
            Assert.Equal(window.WorkspaceGrid.Bounds.Size, window.ContactSheetLayer.Bounds.Size);
            var workspace = new Size(width, height - 70);
            Assert.Equal(workspace, window.ContactSheetLayer.Bounds.Size);
            Assert.Equal(workspace, window.ContactSheetBackdrop.Bounds.Size);
            var card = window.ContactLightTable.Bounds;
            Assert.Equal(Math.Min(1040, Math.Round(width * .78)), card.Width);
            Assert.Equal(Math.Round(workspace.Height * .76), card.Height);
            Assert.InRange(Math.Abs(card.Center.X - workspace.Width / 2), 0, 1);
            Assert.InRange(Math.Abs(card.Center.Y - workspace.Height / 2), 0, 1);
            Assert.True(window.PreviewToolbar.IsEffectivelyVisible && window.DarkroomCarrierBar.IsEffectivelyVisible);
            Assert.True(window.RequiresManagedOverlay);
            foreach (var tile in window.ContactSheetGrid.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("contactTile")))
            {
                var surface = window.ContactLightSurface;
                var bounds = new Rect(tile.TranslatePoint(default, surface)!.Value, tile.Bounds.Size);
                Assert.True(new Rect(surface.Bounds.Size).Deflate(surface.Padding).Contains(bounds), bounds.ToString());
            }
        }
        Button Tile(int index) => window.ContactSheetGrid.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Classes.Contains("contactTile")).ElementAt(index);
        Image VisibleImage() => Tile(0).GetVisualDescendants().OfType<Image>().Single(i => i.IsEffectivelyVisible);
        void AssertPhoto(IImage? source)
        {
            var image = VisibleImage();
            Assert.NotNull(source);
            Assert.Same(source, image.Source);
            Assert.Equal(Stretch.Uniform, image.Stretch);
            var frame = Assert.IsType<Border>(Tile(0).Content);
            Assert.Contains("loadedFrame", frame.Classes);
            Assert.Equal(Color.Parse("#F6A631"), Assert.IsAssignableFrom<ISolidColorBrush>(frame.BorderBrush).Color);
            Assert.Equal(new Thickness(2), frame.BorderThickness);
            Assert.Equal(new Thickness(0), frame.Padding);
            // Layout rounds the frame to whole pixels around a fractional Uniform image.
            Assert.InRange(frame.Bounds.Width - image.Bounds.Width, 3.0, 5.0);
            Assert.InRange(frame.Bounds.Height - image.Bounds.Height, 3.0, 5.0);
        }

        Assert.Empty(Tile(0).GetVisualDescendants().OfType<TextBlock>());
        Assert.Equal(vm.Frames[0].Label, ToolTip.GetTip(Tile(0)));
        var unloaded = Assert.IsType<Border>(Tile(1).Content);
        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(unloaded.BorderBrush).Color);
        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(unloaded.Background).Color);
        Assert.True(window.ContactSheetNegativeModeBtn.IsChecked, "negative mode");
        AssertPhoto(vm.Frames[0].NegativeThumbnail);
        var check = Tile(1).GetVisualDescendants().OfType<CheckBox>().Single();
        window.MouseMove(new Point(1, 1));
        Assert.Equal(0, check.Opacity);
        window.MouseMove(check.TranslatePoint(new Point(8, 8), window)!.Value);
        Assert.Equal(1, check.Opacity);
        Press(window, check);
        window.MouseMove(new Point(1, 1));
        Assert.True(vm.Frames[1].IsSelected);
        Assert.Equal(1, check.Opacity);
        Assert.Same(vm.Frames[0], vm.CurrentFrame);
        Tile(1).Focus(NavigationMethod.Tab);
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Assert.False(vm.Frames[1].IsSelected);
        Assert.True(window.ContactSheetLayer.IsVisible);
        Assert.Equal(1, check.Opacity); // Keyboard focus still exposes the unchecked batch action.
        Click(window.ContactSheetPositiveModeBtn);
        Layout(window);
        AssertPhoto(vm.Frames[0].Thumbnail);
        Press(window, Tile(1), RawInputModifiers.Control);
        Assert.True(vm.Frames[1].IsSelected);
        Assert.True(window.ContactSheetLayer.IsVisible);
        int page = window.ContactSheetGrid.ItemCount;
        Click(window.ContactNextPage);
        Layout(window);
        Press(window, Tile(1), RawInputModifiers.Shift);
        Assert.All(vm.Frames.Skip(1).Take(page + 1), f => Assert.True(f.IsSelected));
        Press(window, Tile(0));
        Assert.Same(vm.Frames[page], vm.CurrentFrame);
        Assert.False(window.ContactSheetLayer.IsVisible || window.IsContactsTransitioning);
        Assert.Null(window.ContactSheetGrid.ItemsSource);
        await PhaseBRoll.Settle(vm);
        Click(window.DarkroomCarrierButton);
        Assert.True(window.ContactSheetLayer.IsVisible, $"Reopen after load in {vm.RenderWorkflow}");
        Assert.True(window.ContactSheetNegativeModeBtn.IsChecked, "reopen negative mode");
    });

    [AvaloniaFact]
    public Task Backdrop_dismisses_without_activating_the_bench() => WithWindow(true, (window, vm) =>
    {
        vm.DarkroomBorderPercent = 0;
        vm.ShowEaselBlades = false;
        Assert.False(window.RequiresManagedOverlay);
        var frame = vm.CurrentFrame;
        Click(window.DarkroomCarrierButton);
        Layout(window);
        Assert.True(window.RequiresManagedOverlay);
        var outside = window.ContactSheetBackdrop.TranslatePoint(new Point(12, 12), window)!.Value;
        window.MouseDown(outside, MouseButton.Left);
        window.MouseUp(outside, MouseButton.Left);
        Layout(window);
        Assert.False(window.ContactSheetLayer.IsVisible || window.RequiresManagedOverlay);
        Assert.Same(frame, vm.CurrentFrame);
        Assert.True(window.DarkroomCarrierButton.IsFocused);
        return Task.CompletedTask;
    });

    [AvaloniaFact]
    public Task Interrupts_preserve_airspace_and_stop_both_timers() => WithWindow(false, async (window, vm) =>
    {
        var stack = window.CarrierStack;
        window.MouseMove(stack.TranslatePoint(new Point(48, 22), window)!.Value);
        for (int i = 0; i < 20 && stack.FanProgress == 0; i++) await Task.Delay(10);
        double progress = stack.FanProgress;
        if (!MotionPreferences.IsReducedMotionEnabled()) Assert.InRange(progress, .001, .99999);
        // MouseMove pumps dispatcher jobs, so reverse synchronously to compare the same tick.
        stack.Fan(false);
        if (!MotionPreferences.IsReducedMotionEnabled()) Assert.Equal(progress, stack.FanProgress);
        window.MouseMove(new Point(15, 15));
        await Task.Delay(240);
        Assert.Equal(0, stack.FanProgress);
        Assert.False(stack.Animating);
        Click(window.DarkroomNextBtn);
        if (!MotionPreferences.IsReducedMotionEnabled())
        {
            Assert.True(stack.Animating);
            Assert.True(window.DarkroomEnlargerRig.Animating);
        }
        await PhaseBRoll.Settle(vm);
        await Task.Delay(350);
        Assert.False(stack.Animating || window.DarkroomEnlargerRig.Animating);
        vm.DarkroomBorderPercent = 0;
        vm.ShowEaselBlades = false;
        Assert.False(window.RequiresManagedOverlay);
        bool protectedOnShow = false;
        window.ContactSheetLayer.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty && window.ContactSheetLayer.IsVisible)
                protectedOnShow = window.IsContactsTransitioning && window.RequiresManagedOverlay;
        };
        Click(window.DarkroomCarrierButton);
        Assert.True(protectedOnShow);
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        if (!MotionPreferences.IsReducedMotionEnabled())
            Assert.True(window.IsContactsTransitioning && window.ContactSheetLayer.IsVisible && window.RequiresManagedOverlay);
        Click(window.DarkroomCarrierButton);
        await Task.Delay(240);
        Assert.True(window.ContactSheetLayer.IsVisible && window.RequiresManagedOverlay);
        Assert.False(window.IsContactsTransitioning);
        Click(window.ReturnToPrint);
        await Task.Delay(200);
        Assert.False(window.IsContactsTransitioning || window.ContactSheetLayer.IsVisible || window.RequiresManagedOverlay);
        Click(window.DarkroomCarrierButton);
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        Assert.False(window.IsContactsTransitioning || window.ContactSheetLayer.IsVisible);
        await Task.Delay(220);
        Assert.False(window.IsContactsTransitioning || window.ContactSheetLayer.IsVisible);
    });

    [AvaloniaFact]
    public void Cached_rig_at_double_density_stays_within_six_milliseconds()
    {
        var rig = new DarkroomEnlargerRigView();
        using var renderer = new DarkroomEnlargerRigRenderer();
        using var surface = SKSurface.Create(new SKImageInfo(760, 824));
        var samples = new List<double>();
        for (int i = 0; i < 45; i++)
        {
            var start = Stopwatch.GetTimestamp();
            renderer.Draw(surface.Canvas, 760, 824, false, rig.Frame);
            surface.Canvas.Flush();
            if (i >= 5) samples.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        samples.Sort();
        output.WriteLine($"200% cached redraw median {samples[20]:F3} ms, mean {samples.Average():F3} ms, p95 {samples[37]:F3} ms");
        Assert.InRange(samples[20], 0, 6);
        Assert.False(rig.Animating);
        Assert.False(new DarkroomCarrierStack().Animating);
    }
}
