using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class HdrQuickControlsTests
{
    [AvaloniaFact]
    public async Task Toolbar_toggle_and_tone_limit_follow_the_same_roll_state_at_minimum_width()
    {
        using var vm = await PhaseBRoll.Open();
        var window = new MainWindow { DataContext = vm, Height = 900 };
        window.Width = window.MinWidth;
        try
        {
            V4Wave2CinemaDiTests.ShowCinemaWindow(window);
            vm.EnterDevelop();
            window.UpdateLayout();
            Assert.True(window.HdrQuickGroup.IsEffectivelyVisible);
            Assert.False(window.ToneHdrLimitPanel.IsEffectivelyVisible);
            Assert.Equal("HDR", ToolbarLabel(window));

            Click(window.HdrQuickToggle);

            Assert.True(vm.IsEffectiveHdrEnabled);
            Assert.Equal("HDR +2.3", vm.HdrQuickToggleLabel);
            Assert.Equal(vm.HdrQuickToggleLabel, ToolbarLabel(window));
            Assert.True(window.ToneHdrToggle.IsChecked);
            Assert.True(window.ToneHdrLimitPanel.IsEffectivelyVisible);
            Assert.Contains("hdrActive", window.HdrQuickSettingsButton.Classes);
            Assert.Contains("hdrActive", window.RenderSummaryButton.Classes);

            string initialReadout = vm.HdrLimitText;
            window.ToneHdrLimitSlider.SetCurrentValue(SliderRow.ValueProperty, 3.1);
            Assert.Equal(3.1, vm.HdrLimitStops, 1e-9);
            Assert.Equal("HDR +3.1", ToolbarLabel(window));
            Assert.NotEqual(initialReadout, vm.HdrLimitText);
            Assert.Contains("+3.1", vm.HdrLimitText);
            Assert.Contains(window.ToneHdrLimitPanel.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == vm.HdrLimitText);

            window.UpdateLayout();
            AssertFits(window, window.HdrQuickToggle);
            AssertFits(window, window.HdrQuickSettingsButton);
            AssertFits(window, window.ExportMoreButton);

            Click(window.ToneHdrToggle);
            Assert.False(vm.IsEffectiveHdrEnabled);
            Assert.Equal("HDR", ToolbarLabel(window));
            Assert.True(window.FinishingToneSection.IsExpanded);
            Assert.False(window.ToneHdrToggle.IsChecked);
            Assert.False(window.ToneHdrLimitPanel.IsEffectivelyVisible);
            Assert.DoesNotContain("hdrActive", window.RenderSummaryButton.Classes);
        }
        finally { window.DataContext = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Quick_settings_updates_the_roll_space_and_hdr_limit()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        var window = new MainWindow { DataContext = vm };
        try
        {
            V4Wave2CinemaDiTests.ShowCinemaWindow(window);
            Click(window.HdrQuickSettingsButton);
            var flyout = Assert.IsType<Flyout>(window.HdrQuickSettingsButton.Flyout);
            Assert.True(flyout.IsOpen);
            var content = Assert.IsType<StackPanel>(flyout.Content);
            var spacePicker = Assert.Single(content.GetVisualDescendants().OfType<ComboBox>());
            Assert.True(spacePicker.IsEffectivelyVisible);
            spacePicker.SetCurrentValue(SelectingItemsControl.SelectedIndexProperty, 1);
            Assert.Equal(1, vm.OutputSpaceIndex);

            var toggle = Assert.Single(content.GetVisualDescendants().OfType<ToggleSwitch>());
            toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            Assert.True(window.HdrQuickToggle.IsChecked);
            Assert.False(spacePicker.IsEffectivelyVisible);

            vm.HdrLimitStops = 2.8;
            Assert.Equal(2.8, window.QuickHdrLimitSlider.Value, 1e-9);
            Assert.Equal(2.8, window.ToneHdrLimitSlider.Value, 1e-9);
            Assert.Equal("HDR +2.8", ToolbarLabel(window));
            Assert.Contains(content.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == vm.HdrLimitText);
            flyout.Hide();
        }
        finally { window.DataContext = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Shortcut_and_view_menu_follow_workflow_gating_and_restore_hdr_after_darkroom()
    {
        using var vm = await PhaseBRoll.Open();
        var window = new MainWindow { DataContext = vm };
        try
        {
            V4Wave2CinemaDiTests.ShowCinemaWindow(window);
            vm.IsLibraryMode = true;
            Assert.False(window.HdrQuickGroup.IsVisible);
            Assert.False(PressH(window, KeyModifiers.Shift | Accel));
            Assert.False(vm.IsEffectiveHdrEnabled);

            vm.EnterDevelop();
            window.UpdateLayout();
            Assert.True(window.ToneHdrToggle.IsEffectivelyVisible);
            var menu = Assert.IsType<MenuFlyout>(window.AppMenuButton.Flyout);
            var view = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, Loc.T("视图")));
            var hdr = Assert.Single(view.Items.OfType<MenuItem>(), item => Equals(item.Header, Loc.T("启用 HDR 动态范围")));
            Assert.Equal(MenuItemToggleType.CheckBox, hdr.ToggleType);
            Assert.Equal(new KeyGesture(Key.H, KeyModifiers.Shift | Accel), hdr.InputGesture);

            Assert.False(PressH(window, KeyModifiers.None));
            Assert.False(PressH(window, KeyModifiers.Shift));
            Assert.False(vm.IsEffectiveHdrEnabled);
            Assert.True(PressH(window, KeyModifiers.Shift | Accel));
            Assert.True(vm.IsEffectiveHdrEnabled);
            vm.HdrLimitStops = 3.2;

            vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
            Assert.True(window.HdrQuickToggle.IsEnabled);
            Assert.True(window.HdrQuickToggle.IsChecked);

            vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
            Assert.True(window.HdrQuickGroup.IsVisible);
            Assert.False(window.HdrQuickToggle.IsEnabled);
            Assert.False(window.ToneHdrToggle.IsEnabled);
            Assert.False(window.ToneHdrLimitPanel.IsVisible);
            Assert.True(ToolTip.GetShowOnDisabled(window.HdrQuickToggle));
            Assert.True(ToolTip.GetShowOnDisabled(window.ToneHdrToggle));
            Assert.Equal(Loc.T("反射相纸为 SDR 动态范围，切回标准或电影 DI 后自动恢复原 HDR 设置。"), vm.HdrToggleTooltip);
            Assert.Equal(vm.HdrToggleTooltip, ToolTip.GetTip(window.HdrQuickToggle));
            Assert.Equal(vm.HdrToggleTooltip, ToolTip.GetTip(window.ToneHdrToggle));
            Assert.Equal("HDR", ToolbarLabel(window));
            Assert.False(PressH(window, KeyModifiers.Shift | Accel));
            Assert.True(vm.HdrEnabled);

            vm.RenderWorkflow = RenderWorkflowMode.Modern;
            window.UpdateLayout();
            Assert.True(window.HdrQuickToggle.IsChecked);
            Assert.True(window.ToneHdrToggle.IsEnabled);
            Assert.True(window.ToneHdrToggle.IsChecked);
            Assert.Equal("HDR +3.2", ToolbarLabel(window));
            Assert.True(PressH(window, KeyModifiers.Shift | Accel));
            Assert.False(vm.IsEffectiveHdrEnabled);
        }
        finally { window.DataContext = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Legacy_roll_shows_disabled_hdr_controls_with_a_migration_hint()
    {
        string source = PhaseBRoll.Source();
        string project = Path.ChangeExtension(source, "ncproj");
        Project.Save(project, new Project.Data
        {
            ColorPipelineVersion = ColorPipelineVersion.LegacyV1,
            Meta = new() { InputType = "tiff", TiffIsLinear = true },
            Frames = [new() { SourcePath = source, Params = new() }]
        });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await PhaseBRoll.Settle(vm);
        vm.EnterDevelop();
        var window = new MainWindow { DataContext = vm };
        try
        {
            V4Wave2CinemaDiTests.ShowCinemaWindow(window);
            Assert.True(window.HdrQuickGroup.IsEffectivelyVisible);
            Assert.False(window.HdrQuickToggle.IsEnabled);
            Assert.False(window.ToneHdrToggle.IsEnabled);
            Assert.Equal(Loc.T("此卷使用 v1 管线，迁移到 DI v3 后可启用 HDR。"), ToolTip.GetTip(window.HdrQuickToggle));
            Assert.False(PressH(window, KeyModifiers.Shift | Accel));
            Assert.False(vm.IsEffectiveHdrEnabled);
        }
        finally { window.DataContext = null; window.Close(); }
    }

    private static KeyModifiers Accel => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    private static bool PressH(MainWindow window, KeyModifiers modifiers)
    {
        var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.H, KeyModifiers = modifiers };
        window.RaiseEvent(args);
        return args.Handled;
    }

    private static string? ToolbarLabel(MainWindow window) =>
        Assert.Single(Assert.IsType<StackPanel>(window.HdrQuickToggle.Content).Children.OfType<TextBlock>()).Text;

    private static void Click(Button button)
    {
        new ButtonAutomationPeer(button).Invoke();
        Dispatcher.UIThread.RunJobs();
    }

    private static void AssertFits(MainWindow window, Control control)
    {
        var topLeft = control.TranslatePoint(default, window.NavigationBar)!.Value;
        Assert.True(topLeft.X >= 0);
        Assert.True(topLeft.X + control.Bounds.Width <= window.NavigationBar.Bounds.Width);
    }
}
