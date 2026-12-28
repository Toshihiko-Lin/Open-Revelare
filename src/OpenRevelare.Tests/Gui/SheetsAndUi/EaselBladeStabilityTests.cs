using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class EaselBladeStabilityTests
{
    private static async Task<MainViewModel> Open()
    {
        var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
        vm.ShowEaselBlades = true;
        vm.DarkroomBorderPercent = 6;
        vm.SetDarkroomOpticalCropLive(1.5, 0, 0);
        vm.CommitDarkroomOpticalCropEdit();
        await PhaseBRoll.Settle(vm);
        return vm;
    }

    private static MainWindow Show(MainViewModel vm)
    {
        var window = new MainWindow { DataContext = vm, Width = 1281, Height = 803 };
        window.Show();
        Layout(window);
        return window;
    }

    private static void Layout(MainWindow window)
    {
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static Point Center(MainWindow window) =>
        window.ViewPort.TranslatePoint(new Rect(window.ViewPort.Bounds.Size).Center, window)!.Value;

    private static Rect VisualRect(Control control, MainWindow window) =>
        new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(window.PreviewViewport)!.Value);

    private static (Rect Paper, Rect Blades) Easel(MainWindow window) =>
        (VisualRect(window.EaselPaper, window), VisualRect(window.EaselBladesOverlay, window));

    private static void AssertAligned(MainWindow window, int border)
    {
        var image = VisualRect(window.PreviewImg, window);
        var paper = image.Inflate(Math.Min(image.Width, image.Height) * border / 100);
        var actual = Easel(window);
        if (border > 0) Close(paper, actual.Paper);
        Close(paper.Inflate(EaselBladesOverlay.Blade), actual.Blades);

        static void Close(Rect expected, Rect actual)
        {
            Assert.Equal(expected.X, actual.X, 6);
            Assert.Equal(expected.Y, actual.Y, 6);
            Assert.Equal(expected.Width, actual.Width, 6);
            Assert.Equal(expected.Height, actual.Height, 6);
        }
    }

    private static void Zoom(MainWindow window, double zoom)
    {
        double current = window.ZoomGrid.RenderTransform!.Value.M11;
        window.MouseWheel(Center(window), new Vector(0, Math.Log(zoom / current, 1.15)), RawInputModifiers.Control);
        window.UpdateLayout();
        Assert.Equal(zoom, window.ZoomGrid.RenderTransform.Value.M11, 9);
    }

    [AvaloniaFact]
    public async Task Fractional_pan_moves_both_layers_with_the_grid_without_relayout()
    {
        using var vm = await Open();
        var window = Show(vm);
        try
        {
            Zoom(window, 2.5);
            var grid = Assert.IsType<TransformGroup>(window.ZoomGrid.RenderTransform);
            var pan = Assert.IsType<TranslateTransform>(grid.Children[1]);
            var controls = new Control[] { window.EaselPaper, window.EaselBladesOverlay };
            var initial = controls.Select(c =>
            {
                Assert.False(c.UseLayoutRounding);
                Assert.Equal(default, c.Bounds.Position);
                var transform = Assert.IsType<TranslateTransform>(c.RenderTransform);
                return (Control: c, transform, X: transform.X - pan.X, Y: transform.Y - pan.Y, c.Width, c.Height);
            }).ToArray();
            var start = Center(window);
            var origin = new Point(pan.X, pan.Y);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            int renders = window.EaselBladesOverlay.RulerRenderCount;
            Assert.True(renders > 0);
            var point = start;
            for (int step = 1; step <= 20; step++)
            {
                point = start + new Vector(step * 1.375, -step * .625);
                window.MouseMove(point, RawInputModifiers.LeftMouseButton);
                Assert.Equal(origin.X + point.X - start.X, pan.X, 6);
                Assert.Equal(origin.Y + point.Y - start.Y, pan.Y, 6);
                foreach (var layer in initial)
                {
                    Assert.True(layer.Control.IsMeasureValid && layer.Control.IsArrangeValid);
                    Assert.Equal(layer.Width, layer.Control.Width);
                    Assert.Equal(layer.Height, layer.Control.Height);
                    Assert.Equal(layer.X, layer.transform.X - pan.X, 6);
                    Assert.Equal(layer.Y, layer.transform.Y - pan.Y, 6);
                }
                AssertAligned(window, vm.DarkroomBorderPercent);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Assert.Equal(renders, window.EaselBladesOverlay.RulerRenderCount);
            }
            window.MouseUp(point, MouseButton.Left);
        }
        finally { window.DataContext = null; window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Composition_holds_the_print_through_proxy_rounding_and_release(bool rotate)
    {
        using var vm = await Open();
        var window = Show(vm);
        try
        {
            var blades = window.EaselBladesOverlay;
            var start = rotate ? blades.TranslatePoint(new Point(blades.Width / 2, 8), window)!.Value : Center(window);
            var initial = Easel(window);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            Assert.True(window.PrintComposition.IsVisible);
            var point = start;
            foreach (var size in new[] { new PixelSize(479, 320), new PixelSize(480, 319), new PixelSize(481, 321) })
            {
                point += new Vector(7, 2);
                window.MouseMove(point, RawInputModifiers.LeftMouseButton);
                vm.PreviewImage = new RenderTargetBitmap(size);
                window.UpdateLayout();
                Assert.Equal(initial, Easel(window));
                AssertAligned(window, vm.DarkroomBorderPercent);
            }
            if (rotate) Assert.NotEqual(0, vm.Rotation);
            else Assert.NotEqual(0, vm.DarkroomOpticalOffsetX);
            window.MouseUp(point, MouseButton.Left);
            Assert.False(window.PrintComposition.IsVisible);
            Assert.Equal(initial, Easel(window));
            await PhaseBRoll.Settle(vm);
            window.UpdateLayout();
            Assert.Equal(initial, Easel(window));
        }
        finally { window.DataContext = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Slider_proxy_and_settled_bitmaps_keep_the_same_zoomed_print()
    {
        using var vm = await Open();
        var window = Show(vm);
        try
        {
            vm.PreviewImage = new RenderTargetBitmap(new PixelSize(960, 640));
            Zoom(window, 1.5);
            var initial = Easel(window);
            vm.BeginInteractive();
            vm.PreviewImage = new RenderTargetBitmap(new PixelSize(479, 320));
            window.UpdateLayout();
            Assert.Equal(initial, Easel(window));
            AssertAligned(window, vm.DarkroomBorderPercent);
            vm.EndInteractive();
            vm.PreviewImage = new RenderTargetBitmap(new PixelSize(960, 641));
            window.UpdateLayout();
            Assert.Equal(initial, Easel(window));
            AssertAligned(window, vm.DarkroomBorderPercent);
        }
        finally { window.DataContext = null; window.Close(); }
    }

    [AvaloniaFact]
    public void Rulers_have_one_pixel_ticks_and_unclipped_edges_at_each_display_scale()
    {
        var overlay = new EaselBladesOverlay { UseLayoutRounding = false };
        foreach (double zoom in new[] { 1, 1.5, 2, 4 })
        foreach (double scale in new[] { 1, 1.25, 1.5, 2 })
        {
            const double blade = EaselBladesOverlay.Blade;
            var size = new Size(96 * zoom + 2 * blade, 80 * zoom + 2 * blade);
            overlay.Measure(size);
            overlay.Arrange(new Rect(size));
            var pixels = PixelSize.FromSize(size, scale);
            using var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * scale, 96 * scale));
            using (var context = bitmap.CreateDrawingContext())
                overlay.DrawBlades(context, scale);
            using var stream = new MemoryStream();
            bitmap.Save(stream);
            using var raster = SkiaSharp.SKBitmap.Decode(stream.ToArray());
            int tick = (int)((blade + 50) * scale), inset = (int)(10 * scale);
            int thickness = (int)(blade * scale);
            foreach (int y in new[] { inset, pixels.Height - 1 - inset })
            {
                Assert.Equal(SkiaSharp.SKColors.DarkGray, raster.GetPixel(tick, y));
                Assert.Equal(26, raster.GetPixel(tick - 1, y).Red);
                Assert.Equal(26, raster.GetPixel(tick + 1, y).Red);
            }
            foreach (int x in new[] { inset, pixels.Width - 1 - inset })
                Assert.Equal(SkiaSharp.SKColors.DarkGray, raster.GetPixel(x, tick));
            foreach (int y in new[] { 0, thickness - 1, pixels.Height - thickness, pixels.Height - 1 })
                Assert.Equal(SkiaSharp.SKColors.DimGray, raster.GetPixel(tick, y));
            foreach (int x in new[] { 0, thickness - 1, pixels.Width - thickness, pixels.Width - 1 })
                Assert.Equal(SkiaSharp.SKColors.DimGray, raster.GetPixel(x, tick));
        }
    }

    [AvaloniaFact]
    public async Task Border_aspect_orientation_resize_and_zoom_refit_the_print()
    {
        using var vm = await Open();
        var window = Show(vm);
        try
        {
            foreach (int border in new[] { 0, 3, 10 })
            {
                vm.DarkroomBorderPercent = border;
                window.UpdateLayout();
                AssertAligned(window, border);
            }
            vm.DarkroomPaperAspect = DarkroomPaperAspect.Ratio4x3;
            window.UpdateLayout();
            var image = VisualRect(window.PreviewImg, window);
            Assert.Equal(4d / 3, image.Width / image.Height, 6);
            AssertAligned(window, 10);
            vm.RotateCw();
            window.UpdateLayout();
            image = VisualRect(window.PreviewImg, window);
            Assert.Equal(.75, image.Width / image.Height, 6);
            AssertAligned(window, 10);
            var before = Easel(window);
            window.Height += 121;
            Layout(window);
            Assert.NotEqual(before.Paper.Size, Easel(window).Paper.Size);
            AssertAligned(window, 10);
            foreach (double zoom in new[] { 1.5, 2, 4, 1 })
            {
                Zoom(window, zoom);
                AssertAligned(window, 10);
            }
        }
        finally { window.DataContext = null; window.Close(); }
    }
}
