using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Services;
using Xunit;
using Studio = OpenRevelare.Tests.R27FloatingDustTests.Studio;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class R3Wave4WorkbenchTests
{
    private static void Click(Button button)
    {
        if (button is ToggleButton toggle) toggle.IsChecked = toggle.IsChecked != true;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void Press(Control control, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers };
        control.RaiseEvent(args);
        Assert.True(args.Handled);
    }

    private static bool IsVisiblePrimary(Button button) =>
        button.IsEffectivelyVisible && button.Classes.Contains("primary");

    [AvaloniaFact]
    public async Task Crop_actions_share_one_footer_when_floating_docked_or_detached()
    {
        using var studio = new Studio(await PhaseBRoll.Open());
        var w = studio.Window;
        w.Width = 1000;
        Click(w.QuickCropBtn);
        studio.Layout();
        CheckActions(w);
        Click(w.CropCancelBtn);
        Assert.False(studio.Vm.CropEditing);

        studio.Vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        Click(w.QuickCropBtn);
        studio.Layout();
        CheckActions(w);
        Assert.True(w.CinemaToolHost.IsVisualAncestorOf(w.CropPaletteFooter));
        Click(w.CinemaToolDetachBtn);
        studio.Layout();
        var detached = Assert.Single(w.OwnedWindows);
        CheckActions(detached);

        void CheckActions(Window owner)
        {
            Assert.Same(w.CropDoneBtn, Assert.Single(owner.GetVisualDescendants().OfType<Button>(), IsVisiblePrimary));
            Assert.True(w.CropPaletteFooter.IsVisualAncestorOf(w.CropDoneBtn));
            Assert.True(w.CropPaletteFooter.IsVisualAncestorOf(w.CropCancelBtn));
            Assert.True(w.CropCancelBtn.IsEffectivelyVisible);
            Assert.Same(w.CropDoneBtn.Parent, w.CropCancelBtn.Parent);
            Assert.DoesNotContain(w.StatusBar.GetVisualDescendants().OfType<Button>(), IsVisiblePrimary);
        }
    }

    [AvaloniaFact]
    public async Task Palette_controls_name_the_current_action_and_export_is_named()
    {
        using var studio = new Studio(await PhaseBRoll.Open());
        var w = studio.Window;
        Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(w.ExportMoreButton)));
        Click(w.QuickCropBtn);
        CheckToggle(w.CropPaletteCollapseBtn, w.CropPaletteBody);
        Click(w.CropCancelBtn);
        studio.Open();
        CheckToggle(w.DustPaletteCollapseBtn, w.DustPaletteBody);

        static void CheckToggle(Button toggle, Control body)
        {
            string collapsed = Loc.T("收起面板"), expanded = Loc.T("展开面板");
            Assert.Equal(collapsed, AutomationProperties.GetName(toggle));
            Click(toggle);
            Assert.False(body.IsVisible);
            Assert.Equal(expanded, AutomationProperties.GetName(toggle));
            Assert.Equal(expanded, ToolTip.GetTip(toggle));
            Click(toggle);
            Assert.True(body.IsVisible);
            Assert.Equal(collapsed, AutomationProperties.GetName(toggle));
        }
    }

    [AvaloniaFact]
    public async Task Preview_context_menu_shows_shortcuts_on_the_active_pair()
    {
        using var studio = new Studio(await PhaseBRoll.Open());
        var w = studio.Window;
        var menu = Assert.IsType<ContextMenu>(w.PreviewViewport.ContextMenu);
        var items = menu.Items.OfType<MenuItem>().ToArray();
        Assert.DoesNotContain(items, item => item.Header?.ToString()?.Contains("Ctrl+C / Ctrl+V") == true);
        Assert.Contains(w.ViewportCopyCalibration, items);
        Assert.Contains(w.ViewportPasteCalibration, items);
        Assert.Contains(w.ViewportCopyScene, items);
        Assert.Contains(w.ViewportPasteScene, items);

        menu.Open(w.PreviewViewport);
        Assert.Equal(Key.C, w.ViewportCopyScene.InputGesture?.Key);
        Assert.Equal(Key.V, w.ViewportPasteScene.InputGesture?.Key);
        Assert.Null(w.ViewportCopyCalibration.InputGesture);
        menu.Close();
        studio.Vm.EnterFilmCalibration();
        studio.Layout();
        menu.Open(w.PreviewViewport);
        Assert.Equal(Key.C, w.ViewportCopyCalibration.InputGesture?.Key);
        Assert.Equal(Key.V, w.ViewportPasteCalibration.InputGesture?.Key);
        Assert.Null(w.ViewportCopyScene.InputGesture);
        menu.Close();
    }

    [AvaloniaFact]
    public async Task Frame_status_marks_and_checkboxes_are_native_and_contrast_on_light()
    {
        using var studio = new Studio(await PhaseBRoll.Open());
        var w = studio.Window;
        w.RequestedThemeVariant = ThemeVariant.Light;
        studio.Layout();
        var strip = w.FilmStrip.GetVisualDescendants().OfType<ListBoxItem>().First();
        var check = Assert.Single(strip.GetVisualDescendants().OfType<CheckBox>());
        var mark = Assert.Single(strip.GetVisualDescendants().OfType<Border>(), border => border.Classes.Contains("frameMarkers"));
        Assert.DoesNotContain(check.GetVisualAncestors(), ancestor => ancestor is Viewbox);
        Assert.DoesNotContain(mark.GetVisualAncestors(), ancestor => ancestor is Viewbox);
        AssertTarget(check);

        Color BrushColor(string key)
        {
            Assert.True(w.TryFindResource(key, ThemeVariant.Light, out var resource));
            return Assert.IsAssignableFrom<ISolidColorBrush>(resource).Color;
        }
        Color surface = BrushColor("Panel2Brush");
        foreach (string state in new[] { "Untouched", "Calibrated", "Finished", "Missing" })
            Assert.True(Contrast(surface, BrushColor($"FrameMark{state}Brush")) >= 4.5, state);

        var settings = Settings.Current;
        var saved = (settings.DiTimelineHeight, settings.DiTimelineManualExpanded);
        try
        {
            settings.DiTimelineHeight = 68;
            settings.DiTimelineManualExpanded = true;
            studio.Vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
            studio.Layout();
            Assert.Equal(68, w.DiTimelineContainer.Bounds.Height);
            Assert.Equal(w.DiTimelineContainer.Bounds.Height - 52, studio.Vm.TimelineStageSize);
            Assert.True(studio.Vm.IsTimelineIndexStrip);
            var shot = w.DiTimelineList.GetVisualDescendants().OfType<ListBoxItem>().First();
            AssertTarget(Assert.Single(shot.GetVisualDescendants().OfType<CheckBox>()));
            Assert.DoesNotContain(shot.GetVisualDescendants().OfType<Image>(), image => image.IsEffectivelyVisible);
            Assert.Contains(shot.GetVisualDescendants().OfType<TextBlock>(), text =>
                text.IsEffectivelyVisible && text.Text == studio.Vm.Frames[0].Label);
        }
        finally { (settings.DiTimelineHeight, settings.DiTimelineManualExpanded) = saved; }
    }

    [AvaloniaFact]
    public async Task Graph_controls_keep_native_targets_and_bypass_preserves_card_contrast()
    {
        using var studio = new Studio(await PhaseBRoll.Open(), RenderWorkflowMode.CinemaDi);
        var w = studio.Window;
        foreach (double width in new[] { 1000d, 1440d })
        {
            w.Width = width;
            studio.Layout();
            foreach (Button button in new[] { w.StepDiBackButton, w.StepDiForwardButton, w.DiPower00,
                         w.DiPower01, w.DiPower03, w.DiTap00, w.DiTap01, w.DiTap02, w.DiTap03 })
                AssertTarget(button);
        }

        Assert.False(w.DiModified02.IsVisible);
        studio.Vm.Aces2Reference = Aces2ReferenceMode.CinemaReference;
        Assert.True(w.DiModified02.IsVisible);
        studio.Vm.Aces2Reference = Aces2ReferenceMode.ModernDisplay;
        Assert.False(w.DiModified02.IsVisible);
        studio.Vm.PrintLutIndex = 1;
        Assert.True(w.DiModified02.IsVisible);
        studio.Vm.PrintExposureEv = .5;
        Click(w.DiPower01);
        Assert.Equal(1, w.DiCard01.Opacity);
        Assert.Contains("bypassed", w.DiFrame01.Classes);
        Assert.Equal(Loc.T("已旁路"), w.DiStatus01.Text);
        Click(w.DiTap00);
        Assert.Equal(1, w.DiCard01.Opacity);
        Assert.Contains("cut", w.DiFrame01.Classes);
        Click(w.DiStage00);
        Assert.True(studio.Vm.IsFilmCalibrationOpen);
    }

    [AvaloniaFact]
    public async Task Printer_light_keyboard_edits_and_56_dip_columns_work_at_314_dip()
    {
        using var studio = new Studio(await PhaseBRoll.Open(), RenderWorkflowMode.CinemaDi);
        var w = studio.Window;
        w.PrinterLightDeck.Width = 314;
        studio.Layout();
        Assert.Equal(314, w.PrinterLightDeck.Bounds.Width);
        foreach (var fader in new[] { w.DiLightR, w.DiLightG, w.DiLightB })
            Assert.True(fader.Bounds.Width >= 56);

        Assert.True(w.DiLightR.Focus());
        Press(w.DiLightR, Key.Up);
        Assert.Equal(.5, studio.Vm.PrinterLightR, 4);
        Press(w.DiLightR, Key.Down, KeyModifiers.Shift);
        Assert.Equal(.4, studio.Vm.PrinterLightR, 4);
        Assert.Equal(.4.ToString("0.0"), AutomationProperties.GetHelpText(w.DiLightR));
        Press(w.DiLightR, Key.Home);
        Assert.Equal(0, studio.Vm.PrinterLightR);

        Assert.True(w.LightWheel.Focus());
        Press(w.LightWheel, Key.Right);
        double red = studio.Vm.PrinterLightR;
        Assert.True(red > 0);
        Assert.NotEqual(studio.Vm.PrinterLightR, studio.Vm.PrinterLightG);
        Press(w.LightWheel, Key.Left, KeyModifiers.Shift);
        Assert.InRange(studio.Vm.PrinterLightR, 0.001, red - .001);
        Press(w.LightWheel, Key.Delete);
        Assert.Equal((0d, 0d, 0d), (studio.Vm.PrinterLightR, studio.Vm.PrinterLightG, studio.Vm.PrinterLightB));
    }

    [AvaloniaFact]
    public async Task Darkroom_finishing_reset_is_accessible_when_collapsed_and_undoable()
    {
        using var studio = new Studio(await PhaseBRoll.Open(), RenderWorkflowMode.Darkroom);
        var w = studio.Window;
        var vm = studio.Vm;
        Assert.False(w.DarkroomFinishing.IsExpanded);
        Assert.False(w.ResetDarkroomFinishingBtn.IsVisible);
        vm.Black = .2;
        vm.Highlights = -.3;
        studio.Layout();
        Assert.Equal(2, vm.DarkroomFinishingCount);
        Assert.True(w.ResetDarkroomFinishingBtn.IsEffectivelyVisible);
        Click(w.ResetDarkroomFinishingBtn);
        Assert.False(w.DarkroomFinishing.IsExpanded);
        Assert.Equal(0, vm.DarkroomFinishingCount);
        vm.Undo();
        Assert.Equal(.2, vm.Black);
        Assert.Equal(-.3, vm.Highlights);
    }

    [AvaloniaFact]
    public void Curve_keyboard_selection_and_edits_share_the_pointer_edit_contract()
    {
        var editor = new CurveEditor();
        var canvas = editor.FindControl<CurveCanvas>("Canvas")!;
        var points = new List<Point>();
        canvas.SetPoints(points);
        var w = new Window { Content = editor };
        w.Show();
        try
        {
            Assert.True(canvas.Focus());
            var events = new List<string>();
            canvas.EditBegan += (_, _) => events.Add("begin");
            canvas.PointsChanged += (_, _) => events.Add("change");
            canvas.EditEnded += (_, _) => events.Add("end");
            Press(canvas, Key.OemCloseBrackets);
            Assert.Equal(new Point(0, 0), canvas.SelectedPoint);
            Assert.Empty(points);
            Press(canvas, Key.Insert);
            Assert.Equal(new Point(.5, .5), points[1]);
            Assert.True(editor.FindControl<Grid>("PointReadout")!.IsEffectivelyVisible);
            Press(canvas, Key.Up, KeyModifiers.Shift);
            Assert.Equal(.505, points[1].Y, 5);
            Press(canvas, Key.Right);
            Assert.Equal(.52, points[1].X, 5);
            Press(canvas, Key.OemOpenBrackets);
            Assert.Equal(new Point(0, 0), canvas.SelectedPoint);
            Press(canvas, Key.OemCloseBrackets);
            Press(canvas, Key.Delete);
            Assert.Equal(new[] { new Point(0, 0), new Point(1, 1) }, points);
            Assert.Equal(Enumerable.Repeat(new[] { "begin", "change", "end" }, 4).SelectMany(batch => batch), events);
        }
        finally { w.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(72)]
    [InlineData(100)]
    public void Compact_scopes_render_and_expose_signal_range(int height)
    {
        float[] pixels = [.10f, .30f, .50f, .50f, .70f, .90f];
        var histogram = new HistogramView { Height = height, Data = HistogramData.FromBuffer(pixels) };
        var waveform = new WaveformView { Height = height, Data = WaveformData.FromBuffer(pixels, 2, 1) };
        var w = new Window
        {
            Width = 220, Height = 2 * height, SystemDecorations = SystemDecorations.None,
            Content = new StackPanel { Children = { histogram, waveform } },
        };
        try
        {
            w.Show();
            using var frame = w.CaptureRenderedFrame();
            Assert.NotNull(frame);
            Assert.Equal(height, histogram.Bounds.Height);
            Assert.Equal(height, waveform.Bounds.Height);
            Assert.Contains("0–1", AutomationProperties.GetHelpText(histogram));
            Assert.Contains("0–100%", AutomationProperties.GetHelpText(waveform));
        }
        finally { w.Close(); }
    }

    private static void AssertTarget(Control control) =>
        Assert.True(control.Bounds.Width >= 24 && control.Bounds.Height >= 24, $"{control.Name}: {control.Bounds}");

    private static double Contrast(Color a, Color b)
    {
        static double Linear(byte component)
        {
            double v = component / 255d;
            return v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
        }
        static double Luminance(Color c) => .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B);
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
    }
}
