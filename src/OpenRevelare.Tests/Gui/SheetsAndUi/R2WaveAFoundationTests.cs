using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using OpenRevelare.Gui.Controls;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class R2WaveAFoundationTests
{
    [AvaloniaFact]
    public void Button_tiers_override_dialog_defaults_and_preserve_the_compact_workspace_minimum()
    {
        var resources = Avalonia.Application.Current!.Resources;
        Assert.Equal(26d, resources["ControlMinHeight"]);
        Assert.Equal(32d, resources["DialogControlMinHeight"]);
        Assert.Equal(30d, resources["IconHitSize"]);
        var panel = new StackPanel();
        var heights = new Dictionary<Button, double>();
        foreach (var (tier, height) in new[] { ("Micro", 24d), ("Tool", 28d), ("Action", 32d), ("Primary", 36d) })
        {
            Assert.Equal(height, resources[$"Btn{tier}Height"]);
            heights.Add(new Button { Classes = { $"btn{tier}" } }, height);
            if (tier != "Primary")
                heights.Add(new ToggleButton { Classes = { $"btn{tier}" } }, height);
        }
        panel.Children.AddRange(heights.Keys);
        var window = new Window { Classes = { "dialog" }, Content = panel, Width = 320, Height = 320 };
        window.Show();
        try
        {
            foreach (var (button, height) in heights)
            {
                Assert.Equal(height, button.MinHeight);
                Assert.Equal(height, button.Bounds.Height);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Viewing_surfaces_are_neutral_and_boundaries_have_sufficient_contrast(bool light)
    {
        var theme = light ? ThemeVariant.Light : ThemeVariant.Dark;
        var dictionary = Avalonia.Application.Current!.Resources.ThemeDictionaries[theme];
        Color Brush(string key)
        {
            Assert.True(dictionary.TryGetResource(key, theme, out var value), $"{theme}: missing {key}");
            var brush = Assert.IsAssignableFrom<ISolidColorBrush>(value);
            Assert.Equal(255, brush.Color.A);
            Assert.Equal(1d, brush.Opacity);
            return brush.Color;
        }

        foreach (var key in new[] { "ContactMatBrush", "ContactPlaceholderBrush", "ProofSheetMatLightPaperBrush",
                                    "ProofSheetMatDarkPaperBrush", "ProofSheetPaperEdgeBrush" })
        {
            var color = Brush(key);
            Assert.True(color.R == color.G && color.G == color.B, $"{theme}: {key} is tinted ({color})");
        }

        var panel = Brush("PanelBrush");
        foreach (var key in new[] { "TextPrimaryBrush", "TextSecondaryBrush", "TextMutedBrush" })
            AssertContrast(Brush(key), panel, 4.5);
        AssertContrast(Brush("InputOutlineBrush"), Brush("Panel2Brush"), 3);
        AssertContrast(Brush("InputOutlineBrush"), Brush("ElevatedBrush"), 3);
        AssertContrast(Brush("TrackBaseBrush"), panel, light ? 3.8 : 3.1);
        AssertContrast(Brush("TrackOutlineBrush"), panel, 3);
        AssertContrast(Brush("TourHighlightBrush"), panel, 3);
        AssertContrast(Brush("PrimaryInkBrush"), Brush("PrimaryBgBrush"), 12);
        foreach (var surface in new[] { "#CFCFCF", "#F4F4F4", "#D8D8D8" })
            AssertContrast(Brush("LightboxLoadedOuterBrush"), Color.Parse(surface), 5);
        AssertContrast(Brush("LightboxLoadedPositiveOuterBrush"), Brush("PreviewMatBrush"), 5);

        var mat = Brush("ProofSheetMatDarkPaperBrush");
        var paper = Color.Parse("#262626");
        var edge = Brush("ProofSheetPaperEdgeBrush");
        AssertContrast(mat, paper, 1.45);
        AssertContrast(edge, mat, 1.8);
        AssertContrast(edge, paper, 1.8);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Resting_inputs_use_the_accessible_outline(bool light)
    {
        var theme = light ? ThemeVariant.Light : ThemeVariant.Dark;
        var text = new TextBox();
        var combo = new ComboBox();
        var numeric = new NumericUpDown();
        var check = new CheckBox();
        var window = new Window
        {
            RequestedThemeVariant = theme, Width = 320, Height = 240,
            Content = new StackPanel { Children = { text, combo, numeric, check } }
        };
        window.Show();
        try
        {
            Assert.True(Avalonia.Application.Current!.TryGetResource("InputOutlineBrush", theme, out var outline));
            var expected = Assert.IsAssignableFrom<ISolidColorBrush>(outline).Color;
            var box = check.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "NormalRectangle");
            Assert.Equal(expected, Assert.IsAssignableFrom<ISolidColorBrush>(text.BorderBrush).Color);
            Assert.Equal(expected, Assert.IsAssignableFrom<ISolidColorBrush>(combo.BorderBrush).Color);
            Assert.Equal(expected, Assert.IsAssignableFrom<ISolidColorBrush>(numeric.BorderBrush).Color);
            Assert.Equal(expected, Assert.IsAssignableFrom<ISolidColorBrush>(box.BorderBrush).Color);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Primary_content_and_keyboard_focus_use_the_current_theme_without_reflow(bool light)
    {
        var theme = light ? ThemeVariant.Light : ThemeVariant.Dark;
        var dictionary = Avalonia.Application.Current!.Resources.ThemeDictionaries[theme];
        Assert.True(dictionary.TryGetResource("PrimaryInkBrush", theme, out var ink));
        Assert.True(dictionary.TryGetResource("PrimaryFocusShadow", theme, out var shadow));
        var expected = Assert.IsAssignableFrom<ISolidColorBrush>(ink).Color;
        var ring = Assert.IsType<BoxShadows>(shadow);
        Assert.Equal(1, ring.Count);
        Assert.Equal(2, ring[0].Spread);
        Assert.Equal(0, ring[0].Blur);
        Assert.False(ring[0].IsInset);
        Assert.True(dictionary.TryGetResource("PanelBrush", theme, out var panel));
        AssertContrast(ring[0].Color, Assert.IsAssignableFrom<ISolidColorBrush>(panel).Color, 3);

        var label = new TextBlock { Text = "Import" };
        var icon = new Icon();
        var button = new Button
        {
            Classes = { "primary" },
            Content = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { icon, label } }
        };
        var window = new Window
        {
            Classes = { "dialog" }, RequestedThemeVariant = theme, Width = 300, Height = 120,
            Content = new StackPanel { Margin = new Thickness(8), Children = { button } }
        };
        window.Show();
        try
        {
            var bounds = button.Bounds;
            Assert.Equal(36, bounds.Height);
            Assert.Equal(expected, Assert.IsAssignableFrom<ISolidColorBrush>(label.Foreground).Color);
            Assert.Equal(expected, Assert.IsAssignableFrom<ISolidColorBrush>(icon.Foreground).Color);
            var presenter = button.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(p => p.Name == "PART_ContentPresenter");
            Assert.Equal(0, presenter.BoxShadow.Count);
            Assert.True(button.Focus(NavigationMethod.Tab));
            window.UpdateLayout();
            Assert.Equal(ring, presenter.BoxShadow);
            Assert.Equal(bounds, button.Bounds);
            Assert.Equal(expected, Assert.IsAssignableFrom<ISolidColorBrush>(label.Foreground).Color);
        }
        finally { window.Close(); }
    }

    private static void AssertContrast(Color a, Color b, double minimum)
    {
        static double Linear(byte channel)
        {
            double s = channel / 255d;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        static double Luminance(Color c) => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);

        double first = Luminance(a), second = Luminance(b);
        double ratio = (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
        Assert.True(ratio >= minimum, $"{a} against {b}: {ratio:F4}:1, expected at least {minimum}:1");
    }
}
