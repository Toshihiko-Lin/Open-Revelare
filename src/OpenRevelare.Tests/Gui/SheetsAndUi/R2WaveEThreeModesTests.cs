using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public class R2WaveEThreeModesTests
{
    private static void Layout(MainWindow window, int width, int height)
    {
        (window.Width, window.Height) = (width, height);
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.Equal(new Size(width, height), window.Bounds.Size);
    }

    private static void Click(MainWindow window, Control button)
    {
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Fits(Control child, Control parent)
    {
        Assert.True(child.IsEffectivelyVisible && child.Bounds.Width > 0 && child.Bounds.Height > 0, child.Name);
        var bounds = new Rect(child.TranslatePoint(default, parent)!.Value, child.Bounds.Size);
        Assert.True(new Rect(parent.Bounds.Size).Contains(bounds), $"{child.Name} {bounds} outside {parent.Name} {parent.Bounds.Size}");
    }

    [AvaloniaFact]
    public async Task Paper_flyout_edits_the_live_summary_and_keeps_reset_in_view()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
        await PhaseBRoll.Settle(vm);
        var saved = (Loc.Current, Settings.Current.DarkroomBenchWidth);
        try
        {
            Settings.Current.DarkroomBenchWidth = 388;
            foreach (string language in new[] { "zh", "en" })
            {
                Loc.Apply(language);
                vm.ResetDarkroomRotation();
                vm.ResetDarkroomOpticalCrop();
                vm.DarkroomPaperAspect = DarkroomPaperAspect.Original;
                vm.DarkroomBorderPercent = 6;
                vm.ShowEaselBlades = true;
                var window = new MainWindow { DataContext = vm };
                try
                {
                    window.Show();
                    var button = window.DarkroomPaperEaselBtn;
                    var summary = window.DarkroomPaperEaselSummary;
                    var scroll = button.FindAncestorOfType<ScrollViewer>()!;
                    Layout(window, 1000, 700);
                    Fits(button, scroll);
                    Assert.Equal(language == "en" ? "← Less · Lighter" : "← 减时 · 更亮", window.ExposureLighter.Text);
                    Assert.Equal(language == "en" ? "More · Darker →" : "加时 · 更暗 →", window.ExposureDarker.Text);
                    Assert.True(window.ExposureLighter.Bounds.Right < window.ExposureDarker.Bounds.Left);
                    Assert.Equal(Loc.T("向左减时，印片更亮。向右加时，印片更暗。"), ToolTip.GetTip(window.ExposureTrack));
                    foreach (var step in new[] { window.EnlargerStepMinusHalf, window.EnlargerStepMinus, window.EnlargerStepPlus, window.EnlargerStepPlusHalf })
                    {
                        bool less = step == window.EnlargerStepMinusHalf || step == window.EnlargerStepMinus;
                        string tip = Assert.IsType<string>(ToolTip.GetTip(step));
                        Assert.Contains(language == "en" ? (less ? "lighter" : "darker") : (less ? "更亮" : "更暗"), tip);
                        Assert.Contains(step == window.EnlargerStepMinusHalf || step == window.EnlargerStepPlusHalf ? "½" : "¼", tip);
                    }
                    foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                    {
                        window.RequestedThemeVariant = theme;
                        Layout(window, 1000, 700);
                        var stops = Assert.IsAssignableFrom<ILinearGradientBrush>(window.ExposureTrack.TrackBrush).GradientStops;
                        Assert.True(stops[0].Color.R > stops[^1].Color.R);
                        Assert.All(stops, stop => Assert.True(stop.Color.R == stop.Color.G && stop.Color.G == stop.Color.B));
                        if (theme == ThemeVariant.Light) Assert.True(stops[0].Color.R <= 137); // 3:1 against #EEE
                    }
                    Assert.Contains(Loc.T("原比例"), summary.Text);
                    Assert.Contains("6%", summary.Text);
                    Loc.Apply(language == "en" ? "zh" : "en");
                    Assert.Contains(Loc.T("原比例"), summary.Text);
                    Loc.Apply(language);
                    Click(window, button);
                    var flyout = Assert.IsType<Flyout>(button.Flyout);
                    Assert.True(flyout.IsOpen);
                    var body = Assert.IsType<Border>(flyout.Content);
                    var combo = window.DarkroomPaperAspectCombo;
                    Fits(combo, body);
                    Assert.True(combo.Bounds.Width >= 116);
                    Fits(window.BorderChoices, body);
                    Fits(window.DarkroomEaselToggleBtn, body);
                    combo.SelectedIndex = (int)DarkroomPaperAspect.Ratio5x4;
                    Assert.Contains("5:4", summary.Text);
                    var ten = window.BorderChoices.Children.OfType<RadioButton>().Single(b => Equals(b.Tag, "10"));
                    ten.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Contains("10%", summary.Text);
                    window.DarkroomEaselToggleBtn.IsChecked = false;
                    Assert.False(vm.ShowEaselBlades);
                    Assert.DoesNotContain(Loc.T("尺框"), summary.Text);
                    window.DarkroomEaselToggleBtn.IsChecked = true;
                    Assert.Contains(Loc.T("尺框"), summary.Text);
                    window.DarkroomPaperOrientationBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Contains("4:5", summary.Text);
                    vm.SetDarkroomRotationLive(2.5);
                    vm.CommitDarkroomRotationEdit();
                    Assert.Contains($"{2.5:+0.0}°", summary.Text);
                    flyout.Hide();
                    foreach (var (w, h) in new[] { (1000, 700), (1280, 800), (1440, 900) })
                    {
                        Layout(window, w, h);
                        Fits(button, scroll);
                        Fits(summary, button);
                        Fits(window.ResetOpticalCrop, scroll);
                        Assert.True(scroll.Extent.Width <= scroll.Viewport.Width);
                    }
                    Click(window, window.ResetOpticalCrop);
                    Assert.False(vm.HasDarkroomOpticalCrop);
                }
                finally { window.Close(); }
            }
        }
        finally
        {
            Settings.Current.DarkroomBenchWidth = saved.DarkroomBenchWidth;
            Loc.Apply(saved.Current);
        }
    }

    private static MainViewModel Develop(RenderWorkflowMode workflow)
    {
        var vm = new MainViewModel { HasImage = true };
        vm.Frames.Add(new RollFrame("scan.tif"));
        vm.EnterDevelop();
        vm.RenderWorkflow = workflow;
        return vm;
    }

    [AvaloniaFact]
    public void Bench_and_proofing_follow_window_size_until_overridden()
    {
        using var vm = Develop(RenderWorkflowMode.Darkroom);
        double saved = Settings.Current.DarkroomBenchWidth;
        var window = new MainWindow { DataContext = vm };
        try
        {
            Settings.Current.DarkroomBenchWidth = 388;
            window.Show();
            Layout(window, 1280, 800);
            Assert.Equal(388, window.DarkroomBench.Bounds.Width);
            Assert.Equal(30, window.ProofingDock.Bounds.Height);
            vm.IsTestStripOpen = true;
            window.UpdateLayout();
            Assert.Equal(206, window.ProofingBody.Bounds.Height);
            Layout(window, 1040, 720);
            Assert.Equal(340, window.DarkroomBench.Bounds.Width);
            Layout(window, 1000, 700);
            Assert.Equal(340, window.DarkroomBench.Bounds.Width);
            Assert.Equal(144, window.ProofingBody.Bounds.Height);
            Click(window, window.CompactProofingBtn);
            Layout(window, 1000, 710);
            Assert.Equal(206, window.ProofingBody.Bounds.Height);
            var grip = window.DarkroomBenchSplitter;
            var start = grip.TranslatePoint(new Point(3, 100), window)!.Value;
            var end = start + new Vector(65, 0);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end);
            window.MouseUp(end, MouseButton.Left);
            Layout(window, 1000, 700);
            Assert.Equal(405, window.DarkroomBench.Bounds.Width);
            Layout(window, 1440, 900);
            Assert.Equal(405, window.DarkroomBench.Bounds.Width);
        }
        finally
        {
            window.Close();
            Settings.Current.DarkroomBenchWidth = saved;
            Settings.Save();
        }
    }

    [AvaloniaFact]
    public void Cinema_reserves_the_viewer_and_focus_restores_the_layout()
    {
        using var vm = Develop(RenderWorkflowMode.CinemaDi);
        var settings = Settings.Current;
        var saved = (settings.DiGraphCollapsed, settings.DiTimelineCollapsed, settings.DiTimelineResized,
            settings.DiTimelineHeight, settings.DiGraphWidth, settings.DiConsoleHeight);
        var window = new MainWindow { DataContext = vm };
        try
        {
            settings.DiGraphCollapsed = settings.DiTimelineCollapsed = settings.DiTimelineResized = false;
            settings.DiTimelineHeight = 108;
            settings.DiGraphWidth = 320;
            settings.DiConsoleHeight = 256;
            window.Show();
            var viewer = window.PreviewViewport;
            foreach (var (w, h) in new[] { (1000, 700), (1000, 701), (1000, 715), (1039, 700), (1040, 700) })
            {
                Layout(window, w, h);
                Assert.True(viewer.Bounds.Height >= 256, $"{w}×{h}: {viewer.Bounds}");
                Assert.Equal(28, window.DiTimelineContainer.Bounds.Height);
                if (w < 1040) Assert.Equal(46, window.SerialGraph.Bounds.Height);
                var buttons = window.PrinterLightDeck.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.Classes.Contains("ptStepper")).ToArray();
                Assert.Equal(6, buttons.Length);
                foreach (var button in buttons)
                {
                    Assert.Equal(new Size(24, 24), button.Bounds.Size);
                    Assert.Equal(4, Assert.IsType<StackPanel>(button.Parent).Spacing);
                    Fits(button, window.PrinterLightDeck);
                }
            }

            Layout(window, 1000, 700);
            Click(window, window.TimelineToggle);
            var manual = (viewer.Bounds, window.DiTimelineContainer.Bounds);
            Assert.True(window.DiTimelineList.IsVisible && viewer.Bounds.Height >= 240);
            Click(window, window.CinemaFocusViewerBtn);
            Assert.True(viewer.Bounds.Width * viewer.Bounds.Height >= 1000 * 700 * .50);
            Click(window, window.CinemaFocusViewerBtn);
            Assert.Equal(manual, (viewer.Bounds, window.DiTimelineContainer.Bounds));
            Layout(window, 1000, 800);

            // With a 46 DIP ribbon and 242 DIP console, 754 is the first safe expanded height.
            Layout(window, 1000, 753);
            Assert.Equal(28, window.DiTimelineContainer.Bounds.Height);
            Layout(window, 1000, 754);
            Assert.Equal(96, window.DiTimelineContainer.Bounds.Height);
            Assert.Equal(256, viewer.Bounds.Height);

            Click(window, window.TimelineToggle);
            Assert.Equal(28, window.DiTimelineContainer.Bounds.Height);
            Click(window, window.TimelineToggle);
            Assert.Equal(96, window.DiTimelineContainer.Bounds.Height);

            settings.DiGraphWidth = 333;
            settings.DiConsoleHeight = 265;
            settings.DiTimelineHeight = 117;
            settings.DiTimelineResized = true;
            foreach (var (w, h) in new[] { (1280, 800), (1440, 900) })
            {
                Layout(window, w, h);
                var before = (viewer.Bounds, window.SerialGraph.Bounds, window.ConsoleScale.Bounds, window.DiTimelineContainer.Bounds);
                Assert.Equal(117, window.DiTimelineContainer.Bounds.Height);
                Assert.Equal(2, window.PrinterLightDeck.GetVisualDescendants().OfType<SliderRow>().Count(r => r.IsEffectivelyVisible));
                double area = viewer.Bounds.Width * viewer.Bounds.Height;
                Click(window, window.CinemaFocusViewerBtn);
                Assert.Equal(28, window.DiTimelineContainer.Bounds.Height);
                Assert.Null(window.ConsoleScale.LayoutTransform);
                Assert.True(viewer.Bounds.Width * viewer.Bounds.Height >= Math.Max(.50 * w * h, area * 1.3));
                Click(window, window.CinemaFocusViewerBtn);
                Assert.Equal(before, (viewer.Bounds, window.SerialGraph.Bounds, window.ConsoleScale.Bounds, window.DiTimelineContainer.Bounds));
                Assert.Equal((333d, 265d, 117d), (settings.DiGraphWidth, settings.DiConsoleHeight, settings.DiTimelineHeight));
            }
        }
        finally
        {
            window.Close();
            (settings.DiGraphCollapsed, settings.DiTimelineCollapsed, settings.DiTimelineResized,
                settings.DiTimelineHeight, settings.DiGraphWidth, settings.DiConsoleHeight) = saved;
            Settings.Save();
        }
    }

    [AvaloniaFact]
    public void Standard_gives_the_photo_more_than_56_percent_and_aligns_tracks_and_readouts()
    {
        using var vm = Develop(RenderWorkflowMode.Modern);
        var window = new MainWindow { DataContext = vm };
        try
        {
            window.Show();
            // Lay out below the automatic Colour threshold before explicitly opening it.
            Layout(window, 1000, 700);
            window.FinishingToneSection.IsExpanded = window.FinishingColourSection.IsExpanded = true;
            foreach (var (w, h, rail, inspector) in new[] { (1000, 700, 0, 336), (1280, 800, 116, 328), (1440, 900, 124, 344) })
            {
                Layout(window, w, h);
                Assert.Equal(rail, window.WorkspaceGrid.ColumnDefinitions[0].ActualWidth);
                Assert.Equal(inspector, window.InspectorWorkspace.Bounds.Width);
                var photo = window.PreviewViewport.Bounds;
                if (w == 1280) Assert.True(photo.Width * photo.Height > w * h * .56, photo.ToString());
                var rows = window.PanelScroll.GetVisualDescendants().OfType<SliderRow>().Where(r => r.IsEffectivelyVisible).ToArray();
                double X(Control c, double f) => c.TranslatePoint(new Point(f * c.Bounds.Width, 0), window)!.Value.X;
                var first = window.DevelopExposureEv.FindControl<Slider>("Sld")!;
                foreach (string label in new[] { "曝光", "反差", "饱和度", "色温", "色调", "黑场", "阴影", "高光", "白场" })
                {
                    var row = Assert.Single(rows, r => r.Label == Loc.T(label));
                    var slider = row.FindControl<Slider>("Sld")!;
                    var spin = row.FindControl<NumericUpDown>("Spin")!;
                    Assert.True(slider.Bounds.Width > 0);
                    foreach (double f in new[] { 0, .5, 1 })
                        Assert.InRange(Math.Abs(X(first, f) - X(slider, f)), 0, 1);
                    Assert.InRange(Math.Abs(X(window.DevelopExposureEv, 1) - X(spin, 1)), 0, 1);
                }
            }

            window.WorkspaceGrid.ColumnDefinitions[0].Width = new GridLength(155);
            window.WorkspaceGrid.ColumnDefinitions[4].Width = new GridLength(365);
            Layout(window, 1000, 700);
            Layout(window, 1280, 800);
            Assert.Equal(155, window.FilmRail.Bounds.Width);
            Assert.Equal(365, window.InspectorWorkspace.Bounds.Width);
        }
        finally { window.Close(); }
    }
}
