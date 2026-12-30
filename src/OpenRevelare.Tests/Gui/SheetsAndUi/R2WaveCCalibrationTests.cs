using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Core;
using OpenRevelare.Gui;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class R2WaveCCalibrationTests
{
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public async Task Station_keeps_scope_and_evidence_geometry_and_promotes_only_the_next_action()
    {
        using var vm = await PhaseBRoll.Open();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 840 };
        T Get<T>(string name) where T : Control => window.FindControl<T>(name)!;
        double Top(string name)
        {
            window.UpdateLayout();
            return Get<Control>(name).TranslatePoint(default, window)!.Value.Y;
        }
        window.Show();
        try
        {
            vm.EnterFilmCalibration();
            Dispatcher.UIThread.RunJobs();
            var auto = Get<Button>("CalibrationAutoButton");
            var done = Get<Button>("CalibrationDoneButton");
            void AssertStage(Button primary, Button secondary)
            {
                window.UpdateLayout();
                Assert.Contains("primary", primary.Classes);
                Assert.DoesNotContain("primary", secondary.Classes);
                Assert.Equal(36, primary.Bounds.Height);
                Assert.Equal(32, secondary.Bounds.Height);
            }
            Assert.False(vm.CurrentFrame!.HasCalibration);
            AssertStage(auto, done);
            Assert.Equal(48, Get<Border>("CalibrationScopeBar").Bounds.Height);
            Assert.Equal(48, Get<Border>("CalibrationFooter").Bounds.Height);
            Assert.Equal(96, Get<Border>("Densitometer").Bounds.Height);
            Assert.Equal(36, Get<Button>("CalibrationAutoMenu").Bounds.Width);
            Assert.Equal(128, Get<Grid>("ScopePlotHost").Height);
            double viewport = Top("CalibrationScroll"), sampling = Top("CalBase");
            Click(Get<ToggleButton>("CalibrationFrameScope"));
            Assert.True(vm.IsCurrentFrameCalibrationOverridden);
            Assert.Equal(viewport, Top("CalibrationScroll"));
            vm.LockCalibration();
            Assert.Equal(viewport, Top("CalibrationScroll"));
            Assert.False(auto.IsEffectivelyEnabled);
            vm.UnlockCalibration();
            Click(Get<ToggleButton>("CalibrationRollScope"));
            Assert.False(vm.IsCurrentFrameCalibrationOverridden);
            Assert.Equal(viewport, Top("CalibrationScroll"));
            vm.RollAnalysisProgress = "1/2";
            Assert.False(auto.IsEnabled);
            Assert.Equal("1/2", Get<TextBlock>("CalibrationAutoLabel").Text);
            vm.DMinLevel = 0.123;
            vm.DMaxLevel = 2.345;
            AssertStage(auto, done);
            vm.RollAnalysisProgress = "";
            AssertStage(done, auto);
            Assert.True(done.Bounds.Width >= 104);
            Assert.Equal(vm.DMinLevel.ToString("F3"), Get<TextBlock>("DMinLevelReadout").Text);
            Assert.Equal(vm.DMaxLevel.ToString("F3"), Get<TextBlock>("DMaxLevelReadout").Text);
            Assert.Equal(18, Get<TextBlock>("DMinLevelReadout").FontSize);
            Assert.Equal(18, Get<TextBlock>("DMaxLevelReadout").FontSize);
            vm.FilmBaseText = string.Concat(Enumerable.Repeat("片基：物理片基 · 置信度 95% · 8/10 帧支持。", 8));
            vm.HighlightConfidenceText = string.Concat(Enumerable.Repeat("Highlight reference measured across the roll. ", 8));
            vm.GreyCardText = string.Concat(Enumerable.Repeat(Loc.T("高光：灰卡物理锚点 · Cineon 470 · 用户确认区域") + " ", 4));
            var details = Get<Button>("CalibrationDetails");
            var flyout = Assert.IsType<Flyout>(details.Flyout);
            flyout.ShowAt(details);
            Dispatcher.UIThread.RunJobs();
            var scroll = Assert.IsType<ScrollViewer>(flyout.Content);
            var content = Assert.IsType<StackPanel>(scroll.Content);
            var metrics = Assert.IsType<Grid>(content.Children[0]);
            var densities = metrics.Children.OfType<TextBlock>().ToArray();
            Assert.Equal(new[] { $"D_min  {vm.DMinLevel:F3}", $"D_max  {vm.DMaxLevel:F3}" }, densities.Select(t => t.Text));
            Assert.All(densities, t => Assert.Equal(FontWeight.SemiBold, t.FontWeight));
            var names = new[] { "FilmBaseTextReadout", "HighlightConfidenceTextReadout", "GreyCardTextReadout" };
            var rows = content.Children.OfType<Grid>().Skip(1).Where(row => row.IsVisible).ToArray();
            Assert.Equal(names.Length, rows.Length);
            double bottom = metrics.Bounds.Bottom;
            for (int i = 0; i < names.Length; i++)
            {
                var row = rows[i];
                var value = row.Children.OfType<TextBlock>().Single(t => t.Name == names[i]);
                var label = Assert.IsType<TextBlock>(row.Children[0]);
                Assert.InRange(value.FontSize, 11, 13);
                Assert.Equal(FontWeight.Normal, value.FontWeight);
                Assert.Equal(TextAlignment.Left, value.TextAlignment);
                Assert.Equal(TextWrapping.Wrap, value.TextWrapping);
                Assert.True(value.Bounds.Height > value.LineHeight);
                Assert.True(value.Bounds.Left >= label.Bounds.Right && value.Bounds.Right <= row.Bounds.Width);
                Assert.True(row.Bounds.Top >= bottom && value.Bounds.Bottom <= row.Bounds.Height);
                bottom = row.Bounds.Bottom;
            }
            Assert.InRange(scroll.Bounds.Height, 1, 340);
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            Assert.Equal(sampling, Top("CalBase"));
            flyout.Hide();
            foreach (string name in new[] { "CalBase", "CalMax", "CalGrey", "CalibrationAutoButton",
                "CalibrationAutoMenu", "CalibrationDoneButton", "CalibrationRollScope", "CalibrationFrameScope", "CalibrationDetails" })
            {
                var button = Get<Button>(name);
                Assert.True(button.Bounds.Height >= 28 && button.FontSize >= 12, $"{name} {button.Bounds} {button.FontSize}");
            }
            Assert.Null(window.FindControl<Expander>("CalibrationAutoToolsExpander"));
            var slope = Get<Button>("SmartSlopeButton");
            Assert.True(slope.IsEffectivelyVisible && slope.Bounds.Height >= 28 && slope.FontSize >= 12);
            Assert.True(Top("SmartSlopeButton") >= Top("CalibrationAutoButton") + auto.Bounds.Height);
            Assert.True(Top("Densitometer") >= Top("SmartSlopeButton") + slope.Bounds.Height);
            vm.LockCalibration();
            Dispatcher.UIThread.RunJobs();
            Assert.False(slope.IsEffectivelyEnabled);
            vm.UnlockCalibration();
        }
        finally { window.DataContext = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Endpoint_masters_follow_sampling_and_only_colour_negatives_expose_channels()
    {
        using var vm = await PhaseBRoll.Open();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        try
        {
            vm.EnterFilmCalibration();
            var row = window.FindControl<Grid>("CalibrationSampling")!;
            var panel = Assert.IsType<StackPanel>(row.Parent);
            var manual = window.FindControl<Expander>("ManualDensityEndpoints")!;
            Assert.Same(manual, panel.Children[panel.Children.IndexOf(row) + 1]);
            manual.IsExpanded = true;
            var channels = window.FindControl<Expander>("CalibrationChannels")!;
            Assert.False(channels.IsExpanded);
            Assert.True(channels.IsVisible);
            Assert.Equal(6, Assert.IsType<StackPanel>(channels.Content).Children.OfType<SliderRow>().Count());
            var min = window.FindControl<SliderRow>("CalibrationMinSlider")!;
            var max = window.FindControl<SliderRow>("CalibrationMaxSlider")!;
            foreach (int type in new[] { 2, 1, 3, 0 })
            {
                vm.FilmTypeIndex = type;
                window.UpdateLayout();
                if (vm.IsPositiveFilm)
                {
                    window.FindControl<TabControl>("PanelTabs")!.SelectedItem = window.FindControl<TabItem>("CalibrationPage");
                    window.UpdateLayout();
                    Assert.True(manual.IsEffectivelyVisible);
                }
                else Assert.Same(manual, panel.Children[panel.Children.IndexOf(row) + 1]);
                Assert.Equal(type == 0, channels.IsVisible);
                Assert.True(min.IsVisible && max.IsVisible);
                Assert.Equal(vm.IsPositiveFilm ? Loc.T("白端") : "D_min", min.Label);
                Assert.Equal(vm.IsPositiveFilm ? Loc.T("黑端") : "D_max", max.Label);
            }
        }
        finally { window.DataContext = null; window.Close(); }
    }

    private static T Named<T>(Window dialog, string name) where T : Control =>
        dialog.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static Button Action(Window dialog, string label) =>
        dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, Loc.T(label)));

    private static ListBox Picker(Window dialog) => Named<ListBox>(dialog, "ProfileListBox");

    private static void SelectProfile(Window dialog, string name)
    {
        var picker = Picker(dialog);
        picker.SelectedItem = picker.Items.Cast<DeviceCalibrationProfile>().Single(p => p.Name == name);
        Dispatcher.UIThread.RunJobs();
    }

    private static string? SelectedName(Window dialog) => (Picker(dialog).SelectedItem as DeviceCalibrationProfile)?.Name;
    private static string? Readiness(Window dialog) => Named<TextBlock>(dialog, "ReadinessBadge").Text;

    private static DeviceCalibrationProfile Profile(bool scanner)
    {
        CalibrationReference Reference(CalibrationReferenceRole role)
        {
            string path = Path.Combine(TestDataIsolation.Root, Guid.NewGuid().ToString("N") + ".raw");
            File.WriteAllText(path, role.ToString());
            return DeviceCalibrationStore.Register(role, path);
        }
        var profile = new DeviceCalibrationProfile
        {
            Name = Guid.NewGuid().ToString("N"), DeviceModel = "Model A",
            Kind = scanner ? CalibrationDeviceKind.Scanner : CalibrationDeviceKind.CameraCopy,
            InputState = scanner ? CaptureSignalState.LinearDeviceChannels : CaptureSignalState.RawSensorSamples,
            MeasurementTarget = scanner ? CaptureMeasurementTarget.StandardDensity : CaptureMeasurementTarget.DeviceRelativeTransmission,
            TargetIdentifier = "Target A",
            Scanner = new()
            {
                Mode = ScannerAcquisitionMode.Transmission, Software = "VueScan", ExportSettings = "16-bit linear",
                BlackCorrection = UpstreamCorrectionState.NotApplied, SpatialCorrection = UpstreamCorrectionState.Applied,
                Workflow = ScannerCalibrationWorkflow.MeasuredDensity,
            },
            References = scanner
                ? [Reference(CalibrationReferenceRole.TargetImage), Reference(CalibrationReferenceRole.ValidationImage), Reference(CalibrationReferenceRole.TargetData)]
                : [Reference(CalibrationReferenceRole.Dark), Reference(CalibrationReferenceRole.OpenGate)],
        };
        new DeviceCalibrationStore(Path.Combine(Settings.DataDir, "device-calibrations")).Save(profile);
        return profile;
    }

    [AvaloniaFact]
    public void Delete_requires_confirmation_and_returns_to_an_empty_draft_without_removing_references()
    {
        var profile = Profile(false);
        var dialog = new DeviceCalibrationDialog();
        dialog.Show();
        try
        {
            var delete = Named<Button>(dialog, "DeleteProfileButton");
            Assert.False(delete.IsEnabled);
            SelectProfile(dialog, profile.Name);
            Assert.True(delete.IsEnabled);
            Click(delete);
            Dispatcher.UIThread.RunJobs();
            Click(Action(Assert.Single(dialog.OwnedWindows), "取消"));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(profile.Name, SelectedName(dialog));
            Assert.True(delete.IsEnabled);
            Click(delete);
            Dispatcher.UIThread.RunJobs();
            Click(Action(Assert.Single(dialog.OwnedWindows), "删除配置"));
            Dispatcher.UIThread.RunJobs();
            Assert.Null(SelectedName(dialog));
            Assert.False(delete.IsEnabled || dialog.IsDirty);
            Assert.True(Named<StackPanel>(dialog, "GoalPickerView").IsVisible);
            Assert.DoesNotContain(profile.Name, Picker(dialog).Items.Cast<DeviceCalibrationProfile>().Select(p => p.Name));
            Assert.False(File.Exists(Path.Combine(Settings.DataDir, "device-calibrations", profile.Id + ".json")));
            Assert.Empty(DeviceCalibrationStore.CheckReferences(profile));
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void Draft_cancel_restores_selection_and_save_clears_dirty_state()
    {
        var first = Profile(false);
        var second = Profile(true);
        var dialog = new DeviceCalibrationDialog();
        dialog.Show();
        try
        {
            SelectProfile(dialog, first.Name);
            Assert.False(dialog.IsDirty);
            var model = dialog.GetVisualDescendants().OfType<TextBox>().Single(b => b.Text == first.DeviceModel);
            model.Text = "";
            Assert.True(dialog.IsDirty);
            Assert.Equal(Loc.T("未完成"), Readiness(dialog));
            SelectProfile(dialog, second.Name);
            var prompt = Assert.Single(dialog.OwnedWindows);
            Click(Action(prompt, "取消"));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(first.Name, SelectedName(dialog));
            Assert.True(dialog.IsDirty);
            model.Text = "Edited model";
            Assert.Equal(Loc.T("已登记"), Readiness(dialog));
            Click(Named<Button>(dialog, "SaveProfileButton"));
            Assert.False(dialog.IsDirty);
            Assert.Equal(Loc.T("已保存配置，尚未应用到当前卷"), Named<TextBlock>(dialog, "OperationStatus").Text);
            model.Text = "Unsaved";
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.IsVisible);
            Click(Action(Assert.Single(dialog.OwnedWindows), "放弃更改"));
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.IsVisible);
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    }

    [AvaloniaFact]
    public void New_and_import_guard_drafts_and_failed_save_keeps_the_editor_open()
    {
        var profile = Profile(false);
        var dialog = new DeviceCalibrationDialog();
        dialog.Show();
        try
        {
            SelectProfile(dialog, profile.Name);
            var model = dialog.GetVisualDescendants().OfType<TextBox>().Single(b => b.Text == profile.DeviceModel);
            model.Text = "";
            foreach (string name in new[] { "NewProfileButton", "ImportProfileButton" })
            {
                Click(Named<Button>(dialog, name));
                Dispatcher.UIThread.RunJobs();
                Click(Action(Assert.Single(dialog.OwnedWindows), "取消"));
                Dispatcher.UIThread.RunJobs();
                Assert.True(dialog.IsDirty);
                Assert.Equal(profile.Name, SelectedName(dialog));
            }
            void NewWithSave()
            {
                Click(Named<Button>(dialog, "NewProfileButton"));
                Dispatcher.UIThread.RunJobs();
                Click(Action(Assert.Single(dialog.OwnedWindows), "保存更改"));
                Dispatcher.UIThread.RunJobs();
            }
            NewWithSave();
            Assert.True(dialog.IsDirty);
            Assert.Equal(Loc.T("请填写设备型号。"), Named<TextBlock>(dialog, "OperationStatus").Text);
            model.Text = "Model B";
            NewWithSave();
            Assert.False(dialog.IsDirty);
            Assert.Null(SelectedName(dialog));
            SelectProfile(dialog, profile.Name);
            Assert.Equal("Model B", model.Text);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(0, CaptureSignalState.Unknown, DeviceCalibrationCapability.RecordUpstream)]
    [InlineData(1, CaptureSignalState.LinearDeviceChannels, DeviceCalibrationCapability.ScannerInputIcc)]
    [InlineData(2, CaptureSignalState.ColorManagedPixels, DeviceCalibrationCapability.RecordUpstream)]
    public void Scanner_question_routes_only_unconverted_pixels_to_icc(int answer, CaptureSignalState state, DeviceCalibrationCapability capability)
    {
        var dialog = new DeviceCalibrationDialog();
        dialog.Show();
        try
        {
            Click(Named<Button>(dialog, "GoalScannerIcc"));
            Named<ComboBox>(dialog, "ScannerIccAnswer").SelectedIndex = answer;
            Named<TextBox>(dialog, "DeviceModel").Text = "Scanner";
            Click(Named<Button>(dialog, "SaveProfileButton"));
            var saved = Assert.IsType<DeviceCalibrationProfile>(Picker(dialog).SelectedItem);
            Assert.Equal(CalibrationDeviceKind.Scanner, saved.Kind);
            Assert.Equal(state, saved.InputState);
            Assert.Equal(capability, saved.EffectiveCapability());
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void Readiness_tracks_both_workflows_reference_removal_and_metric_lines()
    {
        var camera = Profile(false);
        var scanner = Profile(true);
        var dialog = new DeviceCalibrationDialog();
        dialog.Show();
        try
        {
            Assert.True(Named<StackPanel>(dialog, "GoalPickerView").IsVisible);
            foreach (string goal in new[] { "CameraDarkOpen", "CameraRgbLight", "CameraFlatField", "ScannerIcc", "ScannerDensity", "RecordUpstream" })
            {
                Click(Named<Button>(dialog, "Goal" + goal));
                dialog.UpdateLayout();
                Assert.True(Named<StackPanel>(dialog, "EditorView").IsVisible);
                Assert.Equal(Loc.T("未完成"), Readiness(dialog));
                Assert.False(dialog.IsDirty);
                Click(Named<Button>(dialog, "NewProfileButton"));
            }
            SelectProfile(dialog, camera.Name);
            Assert.Equal(Loc.T("已登记"), Readiness(dialog));
            Click(Named<Button>(dialog, "DuplicateProfileButton"));
            Assert.True(dialog.IsDirty);
            Click(Named<Button>(dialog, "SaveProfileButton"));
            var copy = Assert.IsType<DeviceCalibrationProfile>(Picker(dialog).SelectedItem);
            Assert.NotEqual(camera.Id, copy.Id);
            Assert.Equal(camera.References, copy.References);
            SelectProfile(dialog, scanner.Name);
            Assert.Equal(Loc.T("已登记"), Readiness(dialog));
            Named<Expander>(dialog, "AdvancedDetails").IsExpanded = true;
            dialog.UpdateLayout();
            var remove = Named<Button>(dialog, "RemoveReferenceButton");
            Assert.False(remove.IsEnabled);
            var files = Named<ListBox>(dialog, "ReferenceList");
            Assert.Equal(3, files.Items.Count);
            files.SelectedIndex = 1;
            Assert.True(remove.IsEnabled);
            Click(remove);
            Assert.False(remove.IsEnabled);
            Assert.Equal(Loc.T("未完成"), Readiness(dialog));
            Assert.True(dialog.IsDirty);
            Click(Named<Button>(dialog, "SaveProfileButton"));
            Assert.False(dialog.IsDirty);
            dialog.ReportMeasurement("Measured", "RMSE 0.0123 · 32/36");
            Assert.Equal("Measured", Named<TextBlock>(dialog, "OperationStatus").Text);
            Assert.Equal("RMSE 0.0123 · 32/36", Named<TextBlock>(dialog, "MeasurementMetrics").Text);
            Click(Named<Button>(dialog, "SaveProfileButton"));
            Assert.Equal("RMSE 0.0123 · 32/36", Named<TextBlock>(dialog, "MeasurementMetrics").Text);
        }
        finally { dialog.Close(); }
    }
}
