using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[CollectionDefinition("Standalone Avalonia input", DisableParallelization = true)]
public class StandaloneAvaloniaInputCollection;

[Collection("Standalone Avalonia input")]
public class HoveredSliderArrowTests
{
    [Theory]
    [InlineData(Key.Left)]
    [InlineData(Key.Right)]
    public void Text_editors_keep_arrow_keys(Key key)
    {
        var row = Row();
        var spin = row.FindControl<NumericUpDown>("Spin")!;
        var editor = new TextBox { Name = "PART_TextBox" };
        spin.Template = new FuncControlTemplate<NumericUpDown>((_, scope) =>
        {
            scope.Register(editor.Name, editor);
            return editor;
        });
        spin.ApplyTemplate();

        AssertIgnored(row, key, new TextBox());
        AssertIgnored(row, key, editor);
    }

    [Fact]
    public void Every_active_tool_mode_leaves_arrows_unhandled()
    {
        var row = Row();
        var button = new Button();
        foreach (var mode in Enum.GetValues<MainWindow.SampleMode>().Where(mode => mode != MainWindow.SampleMode.None))
        {
            AssertIgnored(row, Key.Left, button, mode);
            AssertIgnored(row, Key.Right, button, mode);
        }
    }

    [Theory]
    [InlineData(Key.Left, KeyModifiers.Shift)]
    [InlineData(Key.Right, KeyModifiers.Control)]
    [InlineData(Key.Left, KeyModifiers.Alt)]
    [InlineData(Key.Right, KeyModifiers.Meta)]
    [InlineData(Key.Up, KeyModifiers.None)]
    [InlineData(Key.Down, KeyModifiers.None)]
    public void Other_keys_and_modified_arrows_are_ignored(Key key, KeyModifiers modifiers)
    {
        AssertIgnored(Row(), key, new Button(), modifiers: modifiers);
    }

    [Fact]
    public void Hover_nudging_requires_an_opted_in_row()
    {
        var row = Row();
        row.HoverKeyStep = 0;
        AssertIgnored(row, Key.Right, new Button());
    }

    [Fact]
    public void Pointer_outside_the_slider_track_leaves_the_arrow_unhandled()
    {
        var row = Row();
        var e = KeyDown(Key.Right);

        Assert.False(MainWindow.TryHandleHoveredSliderArrow(e, new Button(), MainWindow.SampleMode.None, row));
        Assert.False(e.Handled);
        Assert.Equal(0.5, row.Value);
    }

    [Fact]
    public void Disabled_slider_leaves_the_arrow_unhandled()
    {
        var row = Row();
        using var pointer = new Pointer(0, PointerType.Mouse, true);
        var slider = EnterSliderTrack(row, pointer);
        slider.IsEnabled = false;
        Assert.True(slider.IsPointerOver);

        var e = KeyDown(Key.Right);
        Assert.False(MainWindow.TryHandleHoveredSliderArrow(e, new Button(), MainWindow.SampleMode.None, row));
        Assert.False(e.Handled);
        Assert.Equal(0.5, row.Value);
    }

    [Theory]
    [InlineData(Key.Left, 0.25, 0)]
    [InlineData(Key.Right, 0.75, 1)]
    public void Arrows_nudge_and_are_consumed_even_at_the_limit(Key key, double next, double limit)
    {
        var row = Row();
        var button = new Button();
        using var pointer = new Pointer(0, PointerType.Mouse, true);
        EnterSliderTrack(row, pointer);

        foreach (var expected in new[] { next, limit, limit })
        {
            var e = KeyDown(key);
            Assert.True(MainWindow.TryHandleHoveredSliderArrow(e, button, MainWindow.SampleMode.None, row));
            Assert.True(e.Handled);
            Assert.Equal(expected, row.Value);
        }
    }

    private static SliderRow Row() => new() { Value = 0.5, Increment = 0.1, HoverKeyStep = 0.25 };

    private static Slider EnterSliderTrack(SliderRow row, Pointer pointer)
    {
        var slider = row.FindControl<Slider>("Sld")!;
        slider.RaiseEvent(new PointerEventArgs(InputElement.PointerEnteredEvent, slider, pointer, null,
            default, 0, new PointerPointProperties(), KeyModifiers.None));
        Assert.True(row.IsSliderPointerOver);
        return slider;
    }

    private static KeyEventArgs KeyDown(Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers };

    private static void AssertIgnored(SliderRow row, Key key, IInputElement focused,
        MainWindow.SampleMode mode = MainWindow.SampleMode.None, KeyModifiers modifiers = KeyModifiers.None)
    {
        var e = KeyDown(key, modifiers);
        Assert.False(MainWindow.TryHandleHoveredSliderArrow(e, focused, mode, row,
            candidate => ReferenceEquals(candidate, row)));
        Assert.False(e.Handled);
        Assert.Equal(0.5, row.Value);
    }
}
