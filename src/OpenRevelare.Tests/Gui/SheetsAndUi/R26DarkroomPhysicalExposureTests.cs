using Avalonia;
using Avalonia.Controls;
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
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class R26DarkroomPhysicalExposureTests
{
    private static async Task WithBench(Action<MainWindow, MainViewModel> check)
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
        await PhaseBRoll.Settle(vm);
        var saved = (Loc.Current, Settings.Current.DarkroomBenchWidth);
        Settings.Current.DarkroomBenchWidth = 320;
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 1000 };
        try
        {
            window.Show();
            Layout(window);
            check(window, vm);
        }
        finally
        {
            window.DataContext = null;
            window.Close();
            Settings.Current.DarkroomBenchWidth = saved.DarkroomBenchWidth;
            Loc.Apply(saved.Current);
        }
    }

    private static void Layout(MainWindow window)
    {
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Click(MainWindow window, Control control, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Layout(window);
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left, modifiers);
        window.MouseUp(at, MouseButton.Left, modifiers);
        Layout(window);
    }

    [AvaloniaFact]
    public Task Stop_bank_scales_time_and_resets_to_ten_seconds() => WithBench((w, vm) =>
    {
        foreach (var (key, delta) in new[]
        {
            (w.EnlargerStepMinusFull, -1d), (w.EnlargerStepMinusHalf, -.5),
            (w.EnlargerStepMinus, -.25), (w.EnlargerStepMinusSixth, -1d / 6),
            (w.EnlargerStepPlusSixth, 1d / 6), (w.EnlargerStepPlus, .25),
            (w.EnlargerStepPlusHalf, .5), (w.EnlargerStepPlusFull, 1d)
        })
        {
            Click(w, key);
            Assert.Equal(delta, vm.EnlargerExposureStops, 12);
            Assert.Equal(10 * Math.Pow(2, delta), vm.EnlargerTimerSeconds, 11);
            Assert.Equal(FormattableString.Invariant($"{10 * Math.Pow(2, delta):0.0} s"), w.TimerSecondsReadout.Text);
            Click(w, w.TimerResetBtn);
            Assert.Equal("10.0 s", w.TimerSecondsReadout.Text);
        }
    });

    [AvaloniaFact]
    public Task Seconds_commit_clamps_and_undo_restores_the_previous_time() => WithBench((w, vm) =>
    {
        void Enter(string value, Key key = Key.Enter)
        {
            if (!w.TimerSecondsInput.IsFocused) Click(w, w.TimerSecondsInput);
            Assert.True(w.TimerSecondsInput.IsFocused);
            w.KeyTextInput(value);
            w.KeyPress(key, RawInputModifiers.None, key == Key.Enter ? PhysicalKey.Enter : PhysicalKey.Escape, "");
            w.KeyRelease(key, RawInputModifiers.None, key == Key.Enter ? PhysicalKey.Enter : PhysicalKey.Escape, "");
            Layout(w);
        }

        Enter("14.2");
        Assert.Equal(Math.Log2(14.2 / 10), vm.EnlargerExposureStops, 12);
        Assert.Equal("14.2 s", w.TimerSecondsReadout.Text);
        vm.Undo();
        Assert.Equal(0, vm.EnlargerExposureStops);
        vm.Redo();
        Assert.Equal(14.2, vm.EnlargerTimerSeconds, 12);
        Enter("NaN");
        Enter("25", Key.Escape);
        Assert.Equal(14.2, vm.EnlargerTimerSeconds, 12);
        Enter("0.1");
        Assert.Equal(.625, vm.EnlargerTimerSeconds, 12);
        Assert.False(w.EnlargerStepMinusSixth.IsEnabled);
        Enter("300");
        Assert.Equal(160, vm.EnlargerTimerSeconds, 12);
        Assert.False(w.EnlargerStepPlusFull.IsEnabled);
        vm.Undo();
        Assert.Equal(-4, vm.EnlargerExposureStops, 12);
    });

    [AvaloniaFact]
    public Task Filter_pack_removes_common_density_and_shift_steps_five_cc() => WithBench((w, vm) =>
    {
        Assert.Equal("Y 00 · M 00 · C 00", w.DichroicPackReadout.Text);
        vm.EnlargerMagentaCc = 12;
        Assert.Equal("Y 00 · M 12 · C 00", w.DichroicPackReadout.Text);
        Click(w, w.YellowMinus, RawInputModifiers.Shift);
        Assert.Equal("Y 00 · M 17 · C 05", w.DichroicPackReadout.Text);
        Click(w, w.CyanPlus);
        Assert.Equal("Y 00 · M 17 · C 06", w.DichroicPackReadout.Text);
        Assert.Equal(0, vm.EnlargerExposureStops, 12);
        vm.Undo();
        Assert.Equal("Y 00 · M 17 · C 05", w.DichroicPackReadout.Text);
        vm.EnlargerExposureStops = 2;
        Assert.Equal("Y 00 · M 17 · C 05", w.DichroicPackReadout.Text);
    });

    [AvaloniaFact]
    public Task Head_switch_rig_and_master_follow_the_same_lamp_exposures() => WithBench((w, vm) =>
    {
        var rig = w.DarkroomEnlargerRig;
        Assert.True(w.DarkroomHeadYmcBtn.IsChecked);
        Click(w, w.DarkroomHeadRgbBtn);
        Assert.Equal(DarkroomHeadMode.AdditiveRgb, vm.EnlargerHeadMode);
        Assert.Equal(EnlargerHeadMode.AdditiveRgbLed, rig.HeadMode);
        Assert.True(w.AdditiveTimer.IsEffectivelyVisible);
        Assert.False(w.DichroicPackReadout.IsEffectivelyVisible);
        Assert.Equal(Loc.T("总曝光 (f)"), w.ExposureTrack.Label);
        Click(w, w.RedPlus);
        Assert.Equal(1d / 6, vm.EnlargerAdditiveR, 12);
        Assert.Equal("11.2s", w.RedLampSeconds.Text);
        vm.EnlargerAdditiveR = 1;
        vm.EnlargerAdditiveB = -1;
        Assert.Equal("R 20.0s · G 10.0s · B 5.0s", w.AdditiveTimer.Text);
        w.ExposureTrack.Value = 1;
        Assert.Equal("40.0s", w.RedLampSeconds.Text);
        Assert.Equal("20.0s", w.GreenLampSeconds.Text);
        Assert.Equal("10.0s", w.BlueLampSeconds.Text);
        Assert.Equal("R 40.0s · G 20.0s · B 10.0s", w.AdditiveTimer.Text);
        Click(w, w.TimerResetBtn);
        Assert.Equal("R 20.0s · G 10.0s · B 5.0s", w.AdditiveTimer.Text);
        vm.SetTimerSeconds(160);
        Assert.Equal("320.0s", w.RedLampSeconds.Text);
        Assert.Equal(5, w.RedTrack.Value, 12);
        Click(w, w.RedMinus);
        Assert.Equal(5 - 1d / 6, vm.EnlargerAdditiveR, 12);
        Click(w, w.DarkroomHeadYmcBtn);
        Assert.Equal(DarkroomHeadMode.SubtractiveYmc, vm.EnlargerHeadMode);
        Assert.Equal(EnlargerHeadMode.DichroicYmc, rig.HeadMode);
        rig.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
        Assert.True(w.DarkroomHeadRgbBtn.IsChecked);
        Assert.Equal(EnlargerHeadMode.AdditiveRgbLed, rig.HeadMode);
        vm.EnlargerHeadMode = DarkroomHeadMode.SubtractiveYmc;
        Assert.True(w.DarkroomHeadYmcBtn.IsChecked);
        Assert.Equal(Loc.T("曝光 (f)"), w.ExposureTrack.Label);
    });

    [AvaloniaFact]
    public Task Both_themes_show_the_print_shift_from_less_to_more_filtration() => WithBench((w, _) =>
    {
        foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            w.RequestedThemeVariant = theme;
            Layout(w);
            bool dark = theme == ThemeVariant.Dark;
            void Check(SliderRow row, string left, string right)
            {
                var brush = Assert.IsAssignableFrom<ILinearGradientBrush>(row.TrackBrush);
                Assert.True(brush.StartPoint.Point.X < brush.EndPoint.Point.X);
                var stops = brush.GradientStops;
                Assert.Equal(Color.Parse(left), stops[0].Color);
                Assert.Equal(.5, stops[1].Offset);
                Assert.Equal(stops[1].Color.R, stops[1].Color.G);
                Assert.Equal(stops[1].Color.G, stops[1].Color.B);
                Assert.Equal(Color.Parse(right), stops[^1].Color);
            }
            Check(w.YellowTrack, dark ? "#B5A14B" : "#9E8935", dark ? "#5A7DB8" : "#476AA6");
            Check(w.MagentaTrack, dark ? "#AD6A94" : "#9A5580", dark ? "#599A67" : "#458653");
            Check(w.CyanTrack, dark ? "#52949E" : "#3E808A", dark ? "#B56161" : "#A14D4D");
        }
    });

    [AvaloniaFact]
    public Task Narrow_bench_keeps_paper_after_filtration_and_bw_uses_one_timer() => WithBench((w, vm) =>
    {
        string color = vm.DarkroomPaperStock;
        var deck = w.DarkroomInspectorPanel;
        var stock = deck.Children.OfType<ComboBox>().Single();
        double Top(Control c) => c.TranslatePoint(default, deck)!.Value.Y;
        foreach (string lang in new[] { "en", "zh" })
        {
            Loc.Apply(lang);
            w.RequestedThemeVariant = lang == "en" ? ThemeVariant.Light : ThemeVariant.Dark;
            vm.EnlargerHeadMode = DarkroomHeadMode.SubtractiveYmc;
            Layout(w);
            Assert.True(Top(w.TimerWellBorder) < Top(w.ExposureTrack));
            Assert.True(Top(w.ExposureTrack) < Top(w.DichroicPackReadout));
            Assert.True(Top(w.SmartFilterButton) < Top(stock));
            vm.EnlargerHeadMode = DarkroomHeadMode.AdditiveRgb;
            Layout(w);
            Assert.Equal(Loc.T("总曝光 (f)"), w.ExposureTrack.Label);
            Assert.True(w.RedTrack.FindControl<Slider>("Sld")!.Bounds.Width > 70);
            vm.DarkroomPaperStock = "ilford-mgfb";
            Layout(w);
            Assert.True(w.TimerSecondsReadout.IsEffectivelyVisible);
            Assert.False(w.AdditiveTimer.IsEffectivelyVisible);
            Assert.False(w.DarkroomHeadRgbBtn.IsEffectivelyVisible);
            Assert.False(w.YellowTrack.IsEffectivelyVisible);
            Assert.True(w.MultigradeScale.IsEffectivelyVisible && w.ToningButtons.IsEffectivelyVisible);
            Assert.True(Top(w.MultigradeScale) < Top(stock) && Top(stock) < Top(w.ToningButtons));
            Assert.False(Assert.IsType<Expander>(deck.Children.Last()).IsExpanded);
            vm.DarkroomPaperStock = color;
            Layout(w);
            Assert.True(w.DarkroomHeadRgbBtn.IsChecked == true && w.AdditiveTimer.IsEffectivelyVisible);
        }
    });
}
