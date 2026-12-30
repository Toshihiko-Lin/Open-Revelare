using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class R3Wave2CalibrationTests
{
    private static T Named<T>(Window dialog, string name) where T : Control =>
        dialog.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Click(Window dialog, string name)
    {
        Named<Button>(dialog, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout(dialog);
    }

    private static void Layout(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Fits(Control child, Control host)
    {
        Assert.True(child.IsEffectivelyVisible && child.Bounds.Width > 0 && child.Bounds.Height > 0, child.Name);
        var origin = child.TranslatePoint(default, host)!.Value;
        var bounds = new Rect(origin, child.Bounds.Size);
        Assert.True(new Rect(host.Bounds.Size).Contains(bounds), $"{child.Name} {bounds} outside {host.Name} {host.Bounds.Size}");
    }

    [AvaloniaFact]
    public void English_picker_fits_at_minimum_width_and_switches_to_two_columns()
    {
        var language = Loc.Current;
        Loc.Apply("en");
        var dialog = new DeviceCalibrationDialog { Width = 740, Height = 540 };
        try
        {
            dialog.Show();
            Layout(dialog);
            var picker = Named<StackPanel>(dialog, "GoalPickerView");
            var scroll = picker.FindAncestorOfType<ScrollViewer>()!;
            Assert.True(scroll.Extent.Height <= scroll.Viewport.Height, $"{scroll.Extent} / {scroll.Viewport}");
            Assert.InRange(Named<ListBox>(dialog, "ProfileListBox").Bounds.Width, 174, 180);
            var chart = Named<Button>(dialog, "GoalFilmSystemColorChecker");
            Assert.Equal(HorizontalAlignment.Stretch, chart.HorizontalContentAlignment);
            var families = Named<Grid>(dialog, "GoalFamilies");
            Assert.Equal(4, families.Children.Count);
            Assert.All(families.Children, c => Assert.Equal(0, Grid.GetColumn(c)));
            Assert.Equal(7, picker.GetVisualDescendants().OfType<Icon>().Count(i => i.Data != null));
            foreach (var node in dialog.GetVisualDescendants())
            {
                var text = node switch { TextBlock t => t.Text, ContentControl c => c.Content as string, _ => null };
                if (text != null)
                    foreach (string emoji in new[] { "📷", "🌈", "⚪", "🖨", "🎨", "🧪", "📝" })
                        Assert.DoesNotContain(emoji, text);
            }
            foreach (var (name, hint) in new[] { ("ProfileListBox", "EmptyDeviceProfilesHint"), ("SystemProfileListBox", "EmptySystemProfilesHint") })
            {
                var list = Named<ListBox>(dialog, name);
                var empty = Named<TextBlock>(dialog, hint);
                Assert.Equal(list.ItemCount == 0, empty.IsVisible);
                list.ItemsSource = Array.Empty<object>();
                Layout(dialog);
                Assert.True(empty.IsEffectivelyVisible);
            }
            Assert.DoesNotContain("primary", Named<Button>(dialog, "NewProfileButton").Classes);
            dialog.Width = 960;
            Layout(dialog);
            Assert.InRange(Named<ListBox>(dialog, "ProfileListBox").Bounds.Width, 206, 212);
            Assert.Equal(1, Grid.GetColumn(families.Children[1]));
        }
        finally { dialog.Close(); Loc.Apply(language); }
    }

    [AvaloniaFact]
    public void Workbench_mounts_one_stage_and_switches_steps_without_losing_either_canvas()
    {
        var dialog = new DeviceCalibrationDialog();
        dialog.Show();
        try
        {
            Click(dialog, "GoalFilmSystemColorChecker");
            var editor = Named<StackPanel>(dialog, "ColorCheckerEditor");
            var stage = Named<Grid>(dialog, "ColorCheckerCanvasStage");
            var training = Named<ColorCheckerCornerCanvas>(dialog, "TrainingCorners");
            var validation = Named<ColorCheckerCornerCanvas>(dialog, "ValidationCorners");
            Assert.Same(stage, training.Parent);
            Assert.Same(stage, validation.Parent);
            Assert.True(training.IsEffectivelyVisible && !validation.IsEffectivelyVisible);
            Assert.InRange(editor.Bounds.Height, 280, 520);
            Fits(editor, editor.FindAncestorOfType<ScrollViewer>()!);
            Click(dialog, "ChartTabValidation");
            Assert.True(validation.IsEffectivelyVisible && !training.IsEffectivelyVisible);
            Click(dialog, "ColorCheckerStep2Btn");
            Assert.False(stage.IsEffectivelyVisible);
            Assert.True(Named<UniformGrid>(dialog, "ColorCheckerSwatches").IsEffectivelyVisible);
            Click(dialog, "ColorCheckerStep3Btn");
            Assert.True(Named<Button>(dialog, "SaveFilmSystemProfileButton").IsEffectivelyVisible);
            Click(dialog, "ColorCheckerStep1Btn");
            Assert.True(validation.IsEffectivelyVisible);
            dialog.Width = 740;
            Layout(dialog);
            Click(dialog, "ToggleLibraryDrawerButton");
            Assert.False(Named<ListBox>(dialog, "ProfileListBox").IsEffectivelyVisible);
            Click(dialog, "ToggleLibraryDrawerButton");
            Assert.True(Named<ListBox>(dialog, "ProfileListBox").IsEffectivelyVisible);
            Click(dialog, "CollectionGuideButton");
            var guide = Assert.IsType<CalibrationCollectionGuide>(Assert.Single(dialog.OwnedWindows));
            Assert.True(Named<RadioButton>(guide, "GuideColorChecker").IsChecked);
            guide.Close();
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void Corner_keyboard_click_drag_cancel_and_zoom_use_image_coordinates()
    {
        var canvas = new ColorCheckerCornerCanvas();
        var window = new Window { Width = 436, Height = 336, Content = canvas };
        canvas.SetImage(new RenderTargetBitmap(new PixelSize(400, 300)));
        window.Show();
        try
        {
            Layout(window);
            Assert.True(canvas.Focus());
            void Press(Key key, RawInputModifiers mods = RawInputModifiers.None)
            {
                window.KeyPress(key, mods, PhysicalKey.None, null);
                window.KeyRelease(key, mods, PhysicalKey.None, null);
            }
            Press(Key.Tab);
            Assert.Equal(1, canvas.SelectedCorner);
            foreach (int n in new[] { 2, 3, 1, 0 })
            {
                Press(Key.D1 + n);
                Assert.Equal(n, canvas.SelectedCorner);
            }
            Press(Key.Right);
            Press(Key.Down, RawInputModifiers.Shift);
            Assert.Equal(.052, canvas.Corners[0].X, 6);
            Assert.Equal(.065, canvas.Corners[0].Y, 6);
            var placed = new Point(98, 78);
            window.MouseMove(placed);
            window.MouseDown(placed, MouseButton.Left);
            window.MouseUp(placed, MouseButton.Left);
            Assert.Equal(.2, canvas.Corners[0].X, 6);
            Assert.Equal(.2, canvas.Corners[0].Y, 6);
            var before = canvas.Corners;
            window.MouseDown(placed, MouseButton.Left);
            window.MouseMove(new Point(128, 108));
            Assert.NotEqual(before[0], canvas.Corners[0]);
            Press(Key.Escape);
            window.MouseUp(new Point(128, 108), MouseButton.Left);
            Assert.Equal(before, canvas.Corners);
            var invalid = new Point(338, 258);
            window.MouseDown(invalid, MouseButton.Left);
            window.MouseUp(invalid, MouseButton.Left);
            Assert.Equal(before, canvas.Corners);
            Press(Key.R);
            Assert.Equal(before[3], canvas.Corners[0]);
            canvas.SetZoom(3);
            Assert.Equal(3, canvas.Zoom);
            canvas.ResetView();
            Assert.Equal(1, canvas.Zoom);
        }
        finally { window.Close(); canvas.SetImage(null); }
    }

    [AvaloniaFact]
    public void Grid_and_sample_halos_remain_visible_on_white_negatives()
    {
        var source = new RenderTargetBitmap(new PixelSize(400, 300));
        using (var dc = source.CreateDrawingContext()) dc.FillRectangle(Avalonia.Media.Brushes.White, new Rect(0, 0, 400, 300));
        var canvas = new ColorCheckerCornerCanvas();
        canvas.SetImage(source);
        try
        {
            canvas.Measure(new Size(436, 336));
            canvas.Arrange(new Rect(0, 0, 436, 336));
            using var output = new RenderTargetBitmap(new PixelSize(436, 336));
            using (var dc = output.CreateDrawingContext()) canvas.Render(dc);
            using var stream = new MemoryStream();
            output.Save(stream);
            using var image = SkiaSharp.SKBitmap.Decode(stream.ToArray());
            // The default quad starts at x=38. Each patch is 60 DIP wide with a 30% inset.
            foreach (int x in new[] { 98, 56 })
            {
                Assert.Equal(SkiaSharp.SKColors.White, image.GetPixel(x - 4, 65));
                int darkest = Enumerable.Range(x - 2, 4).Min(i => image.GetPixel(i, 65).Green);
                double luminance = Math.Pow((darkest / 255d + .055) / 1.055, 2.4);
                Assert.True(1.05 / (luminance + .05) >= 4.5, $"Halo at {x} was {darkest}");
                Assert.True(image.GetPixel(x, 65).Green > darkest);
            }
        }
        finally { canvas.SetImage(null); }
    }

    [AvaloniaFact]
    public void Guide_switches_in_place_and_density_requires_a_target_identifier()
    {
        var dialog = new DeviceCalibrationDialog();
        dialog.Show();
        try
        {
            Click(dialog, "GoalScannerIcc");
            var label = Named<TextBlock>(dialog, "TargetIdentifierLabel");
            Assert.Equal(Loc.T("色靶批次／序列号（可选）"), label.Text);
            Click(dialog, "NewProfileButton");
            Click(dialog, "GoalScannerDensity");
            Assert.Equal(Loc.T("色靶批次／序列号（必填）"), label.Text);
            Click(dialog, "CollectionGuideButton");
            var guide = Assert.IsType<CalibrationCollectionGuide>(Assert.Single(dialog.OwnedWindows));
            string Body() => string.Join(" ", guide.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            Assert.True(Named<RadioButton>(guide, "GuideScanner").IsChecked);
            Assert.DoesNotContain(Loc.T("RGB 灯板与白光平场"), Body());
            Named<RadioButton>(guide, "GuideCamera").IsChecked = true;
            Layout(guide);
            Assert.Contains(Loc.T("RGB 灯板与白光平场"), Body());
            Named<RadioButton>(guide, "GuideColorChecker").IsChecked = true;
            Layout(guide);
            Assert.Contains("D1–D6", Body());
            Assert.Empty(guide.OwnedWindows);
            guide.Close();
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Verification_and_measurement_are_distinct_and_changed_files_block_readiness()
    {
        var store = new DeviceCalibrationStore(Path.Combine(Settings.DataDir, "device-calibrations"));
        string path = PhaseBRoll.Source();
        var profile = new DeviceCalibrationProfile
        {
            Name = Guid.NewGuid().ToString("N"), DeviceModel = "Wave 2", Kind = CalibrationDeviceKind.CameraCopy,
            Capability = DeviceCalibrationCapability.CameraFlatField, InputState = CaptureSignalState.RawSensorSamples,
            References = [DeviceCalibrationStore.Register(CalibrationReferenceRole.FlatField, path)],
        };
        store.Save(profile);
        var dialog = new DeviceCalibrationDialog();
        dialog.Show();
        try
        {
            var list = Named<ListBox>(dialog, "ProfileListBox");
            list.SelectedItem = list.Items.OfType<DeviceCalibrationProfile>().Single(p => p.Id == profile.Id);
            var badge = Named<TextBlock>(dialog, "ReadinessBadge");
            var slot = Named<TextBlock>(dialog, "ReferenceStatusFlatField");
            Assert.Equal(Loc.T("已登记"), badge.Text);
            async Task Verify()
            {
                var check = Named<Button>(dialog, "CheckReferencesButton");
                Click(dialog, check.Name!);
                for (int i = 0; i < 100 && !check.IsEnabled; i++) await Task.Delay(10);
                Assert.True(check.IsEnabled);
            }
            await Verify();
            Assert.Equal(Loc.T("文件已核验"), badge.Text);
            Assert.Equal(Loc.T("已核验"), slot.Text);
            dialog.ReportMeasurement("OK", "Pass");
            Assert.Equal(Loc.T("已体检通过"), badge.Text);
            File.AppendAllText(path, "changed");
            await Verify();
            Assert.Equal(Loc.T("未完成"), badge.Text);
            Assert.Equal(Loc.T("缺失"), slot.Text);
        }
        finally { dialog.Close(); store.Delete(profile.Id); }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("zh")]
    public async Task Compact_station_keeps_dust_visible_and_lock_and_provenance_stable(string language)
    {
        string previous = Loc.Current;
        Loc.Apply(language);
        using var vm = await PhaseBRoll.Open();
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        T Get<T>(string name) where T : Control => window.FindControl<T>(name)!;
        double X(string name) => Get<Control>(name).TranslatePoint(default, window)!.Value.X;
        window.Show();
        try
        {
            vm.EnterFilmCalibration();
            Layout(window);
            Assert.Equal(112, Get<Grid>("ScopePlotHost").Height);
            var dust = Get<ToggleButton>("DustToolBtn");
            Fits(dust, Get<Border>("PreviewToolbar"));
            Fits(dust, Get<ScrollViewer>("PreviewToolsScroll"));
            Assert.True(dust.IsEffectivelyEnabled);
            Fits(Get<Button>("CalibrationPreviewOverflowBtn"), Get<ScrollViewer>("PreviewToolsScroll"));
            var overflow = Get<Button>("CalibrationPreviewOverflowBtn");
            var flyout = Assert.IsType<Flyout>(overflow.Flyout);
            flyout.ShowAt(overflow);
            Layout(window);
            var tools = Assert.IsType<StackPanel>(flyout.Content).Children.OfType<ToggleButton>().ToArray();
            Assert.Equal(2, tools.Length);
            Assert.Same(vm, tools[0].DataContext);
            Assert.True(tools[0].IsEffectivelyEnabled);
            bool mask = vm.ShowSprocketMask;
            tools[1].SetCurrentValue(ToggleButton.IsCheckedProperty, !mask);
            Assert.Equal(!mask, vm.ShowSprocketMask);
            tools[1].SetCurrentValue(ToggleButton.IsCheckedProperty, mask);
            flyout.Hide();
            void LogShortcut()
            {
                window.KeyPress(Key.L, RawInputModifiers.None, PhysicalKey.L, "l");
                window.KeyRelease(Key.L, RawInputModifiers.None, PhysicalKey.L, "l");
                Layout(window);
            }
            LogShortcut();
            Assert.True(vm.ShowLogView);
            LogShortcut();
            Assert.False(vm.ShowLogView);
            var rail = Get<ToggleButton>("CompactFilmRailButton");
            rail.IsChecked = true;
            rail.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var grid = Get<Grid>("WorkspaceGrid");
            grid.ColumnDefinitions[0].Width = new GridLength(260);
            grid.ColumnDefinitions[4].Width = new GridLength(520);
            Layout(window);
            Fits(dust, Get<ScrollViewer>("PreviewToolsScroll"));
            Fits(overflow, Get<ScrollViewer>("PreviewToolsScroll"));
            rail.IsChecked = false;
            rail.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout(window);
            Assert.Equal(32, Get<Border>("CalibrationProvenanceBar").Bounds.Height);
            Assert.False(Get<Border>("CalibrationRecalibrationPill").IsVisible);
            var position = (X("CalibrationRollScope"), X("CalibrationFrameScope"));
            var check = Get<CheckBox>("CalibrationLock");
            Assert.Same(Get<Border>("CalibrationScopeBar"), check.FindAncestorOfType<Border>());
            check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout(window);
            Assert.True(vm.CalibrationLocked);
            Assert.Equal(position, (X("CalibrationRollScope"), X("CalibrationFrameScope")));
            Assert.Equal(Loc.T("已锁定 · 只读"), Get<TextBlock>("CalibrationFooterStatus").Text);
            Assert.True(Get<Button>("CalibrationDetails").IsEffectivelyEnabled);
            vm.UnlockCalibration();
            Assert.Equal(Loc.T("片基"), Get<TextBlock>("DMinEndpointCaption").Text);
            Assert.Equal(Loc.T("高光"), Get<TextBlock>("DMaxEndpointCaption").Text);
            Assert.Matches(@"T_base  R .+ · G .+ · B .+", Get<TextBlock>("CalibrationBaseReadout").Text!);
            vm.NeedsRecalibration = true;
            Layout(window);
            Assert.True(Get<Border>("CalibrationRecalibrationPill").IsEffectivelyVisible);
            Assert.Equal(Loc.T("待重新校准"), Get<TextBlock>("CalibrationFooterStatus").Text);
            window.Height = 760;
            Layout(window);
            Assert.Equal(128, Get<Grid>("ScopePlotHost").Height);
            vm.FilmTypeIndex = 1;
            Get<TabControl>("PanelTabs").SelectedItem = Get<TabItem>("CalibrationPage");
            Layout(window);
            Assert.True(Get<Border>("Densitometer").IsEffectivelyVisible);
            Assert.Equal(Loc.T("白端"), Get<TextBlock>("DMinEndpointCaption").Text);
            Assert.Equal(Loc.T("黑端"), Get<TextBlock>("DMaxEndpointCaption").Text);
        }
        finally { window.DataContext = null; window.Close(); Loc.Apply(previous); }
    }
}
