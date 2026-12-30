using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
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
public sealed class R3CinemaNodeThumbsAndScopeWidthTests
{
    [AvaloniaFact]
    public async Task Thumbnails_match_the_four_taps_and_follow_graph_visibility()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        var s = Settings.Current;
        var saved = (s.DiGraphWidth, s.DiGraphCollapsed);
        (s.DiGraphWidth, s.DiGraphCollapsed) = (236, false);
        var w = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        try
        {
            V4Wave2CinemaDiTests.ShowCinemaWindow(w);
            vm.SetPrinterLightsAtomic(4, -2, 1);
            vm.Black = .18;
            vm.Saturation = -.6;
            await vm.EnsureCinemaNodePreviewsForTestAsync().WaitAsync(TimeSpan.FromSeconds(10));

            Image[] thumbs = [w.DiThumb00, w.DiThumb01, w.DiThumb02, w.DiThumb03];
            Button[] taps = [w.DiTap00, w.DiTap01, w.DiTap02, w.DiTap03];
            var previews = thumbs.Select(thumb => Assert.IsAssignableFrom<Bitmap>(thumb.Source)).ToArray();
            byte[][] pixels = previews.Select(Pixels).ToArray();
            Assert.Equal(4, pixels.Select(Convert.ToBase64String).Distinct().Count());
            for (int i = 0; i < taps.Length; i++)
            {
                Click(taps[i]);
                Assert.Equal((DiNodeId)i, vm.DiMonitorNode);
                await vm.ScheduledRenderTask.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(pixels[i], Pixels(Assert.IsAssignableFrom<Bitmap>(vm.PreviewImage)));
            }
            await vm.EnsureCinemaNodePreviewsForTestAsync();
            Assert.Equal(previews, thumbs.Select(thumb => thumb.Source));

            vm.BeginInteractive();
            vm.SetDiColorBalance(1, .5, -.2);
            await vm.EnsureCinemaNodePreviewsForTestAsync();
            Assert.Same(previews[3], w.DiThumb03.Source);
            vm.EndInteractive();
            await vm.EnsureCinemaNodePreviewsForTestAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(pixels[3].SequenceEqual(Pixels(Assert.IsAssignableFrom<Bitmap>(w.DiThumb03.Source))));

            w.CinemaFocusViewerBtn.IsChecked = true;
            Click(w.CinemaFocusViewerBtn);
            Layout(w);
            Assert.True(w.GraphWires.Ribbon);
            Assert.Equal(46, w.SerialGraph.Bounds.Height);
            Assert.All(thumbs, thumb => Assert.False(thumb.IsEffectivelyVisible));
            var final = w.DiThumb03.Source;
            vm.SetDiColorBalance(1, -.4, .3);
            await vm.EnsureCinemaNodePreviewsForTestAsync();
            Assert.Same(final, w.DiThumb03.Source);
            w.CinemaFocusViewerBtn.IsChecked = false;
            Click(w.CinemaFocusViewerBtn);
            Layout(w);
            await vm.EnsureCinemaNodePreviewsForTestAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.All(thumbs, thumb => Assert.True(thumb.IsEffectivelyVisible));
            Assert.NotSame(final, w.DiThumb03.Source);

            vm.CurrentFrame = vm.Frames[1];
            Assert.All(thumbs, thumb => Assert.Null(thumb.Source));
            await PhaseBRoll.Settle(vm);
            await vm.EnsureCinemaNodePreviewsForTestAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.All(thumbs, thumb => Assert.NotNull(thumb.Source));
            vm.EnterFilmCalibration();
            Layout(w);
            Assert.All(thumbs, thumb =>
            {
                Assert.False(thumb.IsEffectivelyVisible);
                Assert.Null(thumb.Source);
            });
        }
        finally
        {
            w.Close();
            (s.DiGraphWidth, s.DiGraphCollapsed) = saved;
        }
    }

    [AvaloniaFact]
    public void Vertical_cards_are_centered_with_free_space_for_actions_and_captions()
    {
        using var vm = Develop();
        var s = Settings.Current;
        var saved = (s.DiGraphWidth, s.DiGraphCollapsed);
        (s.DiGraphWidth, s.DiGraphCollapsed) = (236, false);
        var w = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        try
        {
            V4Wave2CinemaDiTests.ShowCinemaWindow(w);
            foreach (var (width, height) in new[] { (1280, 800), (1440, 900) })
            {
                (w.Width, w.Height) = (width, height);
                Layout(w);
                Assert.Equal(SerialGraphTopology.Vertical, w.GraphWires.Topology);
                Assert.False(w.GraphTitle.IsVisible);
                Inside(w.GraphHeader, w.SerialGraph);
                for (int i = 0; i < 4; i++)
                {
                    var card = w.FindControl<Grid>($"DiCard{i:00}")!;
                    var rect = Inside(card, w.GraphSlot);
                    Assert.InRange(rect.Width, 184, 200);
                    Assert.True(rect.Width + 24 <= w.SerialGraph.Bounds.Width);
                    Assert.InRange(Math.Abs(rect.Center.X - w.GraphSlot.Bounds.Width / 2), 0, 1);
                    var thumb = Inside(w.FindControl<Border>($"DiThumbHost{i:00}")!, card);
                    var status = Inside(w.FindControl<TextBlock>($"DiStatus{i:00}")!, card);
                    Assert.True(thumb.Height >= 32 && thumb.Bottom <= status.Top, $"{card.Name}: {thumb}, {status}");
                    var tap = CheckAction(w.FindControl<Button>($"DiTap{i:00}")!);
                    if (i != 2) Assert.True(CheckAction(w.FindControl<Button>($"DiPower{i:00}")!).Right <= tap.Left);

                    Rect CheckAction(Button action)
                    {
                        var bounds = Inside(action, card);
                        Assert.True(bounds.Width >= 24 && bounds.Height >= 24);
                        Assert.True(bounds.Bottom <= thumb.Top && bounds.Bottom <= status.Top);
                        return bounds;
                    }
                }
            }
        }
        finally
        {
            w.Close();
            (s.DiGraphWidth, s.DiGraphCollapsed) = saved;
        }
    }

    [AvaloniaTheory]
    [InlineData(1280, 728)]
    [InlineData(1920, 960)]
    [InlineData(2560, 960)]
    public void Scope_splitter_shares_width_persists_and_resets(int width, int max)
    {
        using var vm = Develop();
        var s = Settings.Current;
        var saved = (s.DiConsoleLeftWidth, s.DiConsoleRightWidth);
        (s.DiConsoleLeftWidth, s.DiConsoleRightWidth) = (380, 368);
        var w = new MainWindow { DataContext = vm, Width = width, Height = 900 };
        try
        {
            V4Wave2CinemaDiTests.ShowCinemaWindow(w);
            DragRightGrip(w, 208);
            CheckWidth(200);
            Inside(w.ClippingBtn, w.CinemaScopes);
            Inside(w.ClippingThresholdBtn, w.CinemaScopes);
            Inside(w.ScopeCollapseBtn, w.CinemaScopes);

            DragRightGrip(w, 200 - max);
            CheckWidth(max);
            Assert.True(w.GradingConsole.ColumnDefinitions[0].ActualWidth >= 300);
            Assert.True(w.GradingConsole.ColumnDefinitions[2].ActualWidth >= 240);
            Click(w.TrimTab);
            Layout(w);
            Assert.True(w.TrimDeck.IsVisible && w.TrimScale.Bounds.Width >= 340);
            Assert.Equal(max, s.DiConsoleRightWidth);
            Click(w.StockTab);
            Layout(w);
            CheckWidth(max);

            Assert.True(w.DiRightSplitter.Focus());
            w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
            w.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
            Layout(w);
            CheckWidth(368);

            DragRightGrip(w, 208);
            CheckWidth(200);
            DragRightGrip(w, 0, clicks: 2);
            CheckWidth(368);

            void CheckWidth(int expected)
            {
                Assert.Equal(expected, w.CinemaScopes.Bounds.Width);
                Assert.Equal(expected, s.DiConsoleRightWidth);
                var disk = JsonSerializer.Deserialize<Settings.Model>(
                    File.ReadAllText(Path.Combine(Settings.ConfigDir, "settings.json")))!;
                Assert.Equal(expected, disk.DiConsoleRightWidth);
            }
        }
        finally
        {
            w.Close();
            (s.DiConsoleLeftWidth, s.DiConsoleRightWidth) = saved;
            Settings.Save();
        }
    }

    private static byte[] Pixels(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        var bytes = new byte[size.Width * size.Height * 4];
        var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try { bitmap.CopyPixels(new PixelRect(size), pin.AddrOfPinnedObject(), bytes.Length, size.Width * 4); }
        finally { pin.Free(); }
        return bytes;
    }

    private static MainViewModel Develop()
    {
        var vm = new MainViewModel { HasImage = true };
        vm.Frames.Add(new RollFrame("scan.tif"));
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        return vm;
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Rect Inside(Control child, Control parent)
    {
        var bounds = new Rect(child.TranslatePoint(default, parent)!.Value, child.Bounds.Size);
        Assert.True(child.IsEffectivelyVisible && bounds.Width > 0 && bounds.Height > 0 &&
            new Rect(parent.Bounds.Size).Inflate(1).Contains(bounds), $"{child.Name} {bounds} outside {parent.Name} {parent.Bounds.Size}");
        return bounds;
    }

    private static void DragRightGrip(MainWindow w, double delta, int clicks = 1)
    {
        var grip = w.DiRightSplitter;
        Assert.Equal(6, grip.Bounds.Width);
        var point = grip.TranslatePoint(new Point(3, grip.Bounds.Height / 2), w)!.Value;
        w.MouseMove(point);
        for (int i = 0; i < clicks; i++)
        {
            w.MouseDown(point, MouseButton.Left);
            var end = point + new Vector(delta, 0);
            if (delta != 0) w.MouseMove(end);
            w.MouseUp(end, MouseButton.Left);
        }
        Layout(w);
    }

    private static void Layout(Window w)
    {
        w.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
    }
}
