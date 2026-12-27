using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Input;
using OpenRevelare.Gui.Controls;
using Xunit;

namespace OpenRevelare.Tests;

/// <summary>
/// The slider ↔ spin-box bridge inside <see cref="SliderRow"/>.
///
/// The bug these pin: <see cref="SliderRow.SpinValue"/> is <c>decimal?</c> because NumericUpDown
/// is, and an EMPTY NumericUpDown writes null — not an unparseable one ("abc" and whitespace both
/// leave the number alone), but an empty one, which is the state the box passes through every time
/// the user selects the digits and deletes them on the way to typing a different value.
///
/// The bridge refused that null so it could not reach Value, and stopped there. That protected the
/// number but left the two halves disagreeing: the box was bound to null and rendered empty while
/// Value still held the real number, and nothing re-synced them, because the only thing that pushes
/// Value → SpinValue is a CHANGE to Value — which never came. The row read as cleared for the rest
/// of its life, and the next edit committed from an empty baseline.
///
/// Pointer and template tests use the headless workbench.
/// </summary>
[Collection("Workbench controls")]
public class SliderRowBridgeTests
{
    [AvaloniaFact]
    public void Scrub_is_one_interaction_and_escape_restores_click_value()
    {
        var row = new SliderRow { Minimum = 0, Maximum = 100, Value = 10, Increment = 1 };
        var window = new Window { Content = row, Width = 400, Height = 60 };
        int starts = 0, ends = 0;
        row.InteractionStarted += (_, _) => starts++;
        row.InteractionEnded += (_, _) => ends++;
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        try
        {
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var spin = row.FindControl<NumericUpDown>("Spin")!;
            Point At(int x) => spin.TranslatePoint(new Point(10 + x, 10), window)!.Value;
            window.FocusManager!.ClearFocus();
            window.MouseMove(At(0));
            window.MouseDown(At(0), MouseButton.Left);
            window.MouseMove(At(3));
            Assert.Equal(0, starts);
            window.MouseMove(At(8));
            Assert.Equal(18, row.Value);
            window.MouseMove(At(16), RawInputModifiers.Shift);
            window.MouseUp(At(16), MouseButton.Left);
            Assert.Equal(20, row.Value);
            Assert.Equal((1, 1), (starts, ends));
            window.MouseMove(At(0));
            window.MouseDown(At(0), MouseButton.Left);
            window.MouseUp(At(0), MouseButton.Left);
            Assert.True(spin.IsKeyboardFocusWithin);
            spin.SetCurrentValue(NumericUpDown.ValueProperty, 42m);
            Assert.Equal(42, row.Value);
            spin.GetVisualDescendants().OfType<TextBox>().Single().RaiseEvent(
                new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Assert.False(spin.IsKeyboardFocusWithin);
            Assert.Equal(20, row.Value);
            Assert.Equal((1, 1), (starts, ends));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void TrackBaseBrush_is_visible_at_zero_and_marks_precede_the_thumb()
    {
        var row = new SliderRow { Minimum = 0, Maximum = 1, Value = 0 };
        var window = new Window { Content = row, Width = 400, Height = 60 };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        try
        {
            var parts = row.GetVisualDescendants().OfType<Control>().ToList();
            int Index(string name) => parts.FindIndex(c => c.Name == name);
            var track = (Border)parts[Index("TrackBackground")];
            Assert.Equal(Color.Parse("#707070"), Assert.IsAssignableFrom<ISolidColorBrush>(track.Background).Color);
            row.Minimum = -1;
            row.Bipolar = true;
            row.Value = .5;
            foreach (var name in new[] { "CenterFill", "ZeroTick" })
            {
                Assert.InRange(Index(name), Index("TrackBackground") + 1, Index("thumb") - 1);
                Assert.True(parts[Index(name)].IsVisible && parts[Index(name)].Width > 0);
            }
        }
        finally { window.Close(); }
    }

    [Fact]
    public void Tick_band_is_optional_and_clamped_without_an_application()
    {
        var row = new SliderRow();
        var band = row.FindControl<Canvas>("TickBand")!;
        Assert.False(row.ShowTickBand);
        Assert.False(band.IsVisible);
        Assert.Equal(4, row.MajorTickInterval);
        row.TickCount = 40;
        Assert.Equal(25, row.TickCount);
        row.ShowTickBand = true;
        Assert.True(band.IsVisible);
        row.TickCount = -1;
        Assert.Equal(0, row.TickCount);
        Assert.False(band.IsVisible);
        row.TickPositions = [0, .1, .5, 1];
        Assert.True(band.IsVisible);
        row.TickPositions = null;
        Assert.False(band.IsVisible);
    }

    [Fact]
    public void Repeated_reset_without_an_application_skips_the_pulse()
    {
        var row = new SliderRow { DefaultValue = .25, Value = .75 };
        row.ResetToDefault();
        row.ResetToDefault();
        Assert.Equal(.25, row.Value);
        Assert.Equal(.25m, row.SpinValue);
        Assert.DoesNotContain(":modified", row.Classes);
        Assert.DoesNotContain(":resetPulse", row.Classes);
    }

    private static SliderRow Row(double value) =>
        new() { Minimum = -1, Maximum = 1, Value = value };

    /// <summary>THE regression: emptying the box must leave the row whole, not half-null.</summary>
    [Fact]
    public void Emptying_the_spin_box_restores_it_instead_of_leaving_it_null()
    {
        var row = Row(0.42);

        row.SpinValue = null;   // what an emptied NumericUpDown writes

        Assert.Equal(0.42, row.Value, 9);      // the number was never at risk …
        Assert.Equal(0.42m, row.SpinValue);    // … and the box is showing it again
    }

    /// <summary>
    /// The null must not be laundered into an edit. Restoring the box is a re-sync, so the value
    /// has to come back byte-for-byte rather than via the slider's range or a rounded default.
    /// </summary>
    [Fact]
    public void Restoring_after_a_null_does_not_move_the_value()
    {
        foreach (double v in new[] { -1.0, -0.375, 0.0, 0.125, 1.0 })
        {
            var row = Row(v);
            row.SpinValue = null;
            Assert.Equal(v, row.Value, 9);
            Assert.Equal((decimal)v, row.SpinValue);
        }
    }

    /// <summary>A real number typed into the box still drives the value — the guard's other half.</summary>
    [Fact]
    public void A_number_in_the_spin_box_still_reaches_the_value()
    {
        var row = Row(0.0);

        row.SpinValue = -0.25m;

        Assert.Equal(-0.25, row.Value, 9);
    }

    /// <summary>And the reverse direction, which the null case must not have broken.</summary>
    [Fact]
    public void Setting_the_value_still_updates_the_spin_box()
    {
        var row = Row(0.0);

        row.Value = 0.6;

        Assert.Equal(0.6m, row.SpinValue);
    }

    /// <summary>
    /// Emptying the box twice running must be as harmless as once. The re-sync writes SpinValue
    /// from inside SpinValue's own change handler, so a missing re-entrancy guard would show up
    /// here as a stack overflow rather than a wrong number.
    /// </summary>
    [Fact]
    public void Emptying_repeatedly_is_harmless()
    {
        var row = Row(0.42);

        for (int i = 0; i < 5; i++) row.SpinValue = null;

        Assert.Equal(0.42, row.Value, 9);
        Assert.Equal(0.42m, row.SpinValue);
    }

    [Theory]
    [InlineData(0.001, 0.14345)]
    [InlineData(0.01, 0.32345)]
    public void Arrow_repeats_keep_full_precision_and_use_the_keyboard_step(double step, double expected)
    {
        var row = Row(0.12345);
        row.Increment = 0.005;
        row.HoverKeyStep = step;

        for (int i = 0; i < 20; i++) Assert.True(row.TryNudgeWithArrow(Key.Right));
        Assert.Equal((decimal)expected, row.SpinValue);
        for (int i = 0; i < 20; i++) Assert.True(row.TryNudgeWithArrow(Key.Left));
        Assert.Equal(0.12345m, row.SpinValue);
    }

    [Theory]
    [InlineData(Key.Left, -0.9995, -1)]
    [InlineData(Key.Right, 0.9995, 1)]
    public void Keyboard_nudge_is_opt_in_and_clamps_at_the_slider_limit(Key key, double start, double limit)
    {
        var row = Row(start);
        Assert.False(row.TryNudgeWithArrow(key));
        Assert.Equal(start, row.Value);

        row.HoverKeyStep = 0.01;
        Assert.True(row.TryNudgeWithArrow(key));
        Assert.Equal(limit, row.Value);
        Assert.True(row.TryNudgeWithArrow(key));
        Assert.Equal(limit, row.Value);
    }
}
