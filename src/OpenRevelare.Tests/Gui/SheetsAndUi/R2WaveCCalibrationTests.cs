using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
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
            vm.FilmBaseText = vm.HighlightConfidenceText = vm.GreyCardText = new string('X', 280);
            var details = Get<Button>("CalibrationDetails");
            details.Flyout!.ShowAt(details);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(sampling, Top("CalBase"));
            details.Flyout.Hide();
            foreach (string name in new[] { "CalBase", "CalMax", "CalGrey", "SmartSlopeButton", "CalibrationAutoButton",
                "CalibrationAutoMenu", "CalibrationDoneButton", "CalibrationRollScope", "CalibrationFrameScope", "CalibrationDetails" })
            {
                var button = Get<Button>(name);
                Assert.True(button.Bounds.Height >= 28 && button.FontSize >= 12, $"{name} {button.Bounds} {button.FontSize}");
            }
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

    private static bool Complete(Window dialog, int index) =>
        Assert.IsType<string>(Named<Button>(dialog, $"Readiness{index}").Content).StartsWith('✓');

    private static ComboBox Picker(Window dialog) => dialog.GetVisualDescendants().OfType<ComboBox>()
        .Single(c => c.PlaceholderText == Loc.T("选择已保存的配置"));

    private static void SelectProfile(Window dialog, string name)
    {
        var picker = Picker(dialog);
        picker.SelectedItem = name;
        Dispatcher.UIThread.RunJobs();
    }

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
            Assert.False(Complete(dialog, 1));
            SelectProfile(dialog, second.Name);
            var prompt = Assert.Single(dialog.OwnedWindows);
            Click(Action(prompt, "取消"));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(first.Name, Picker(dialog).SelectedItem);
            Assert.True(dialog.IsDirty);
            model.Text = "Edited model";
            Assert.True(Complete(dialog, 1));
            Click(Action(dialog, "保存配置"));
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
            foreach (string label in new[] { "新建", "导入配置…" })
            {
                Click(Action(dialog, label));
                Dispatcher.UIThread.RunJobs();
                Click(Action(Assert.Single(dialog.OwnedWindows), "取消"));
                Dispatcher.UIThread.RunJobs();
                Assert.True(dialog.IsDirty);
                Assert.Equal(profile.Name, Picker(dialog).SelectedItem);
            }
            void NewWithSave()
            {
                Click(Action(dialog, "新建"));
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
            Assert.Null(Picker(dialog).SelectedItem);
            SelectProfile(dialog, profile.Name);
            Assert.Equal("Model B", model.Text);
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
            Assert.Equal(108, Named<Border>(dialog, "ReadinessSummary").Bounds.Height);
            Assert.All(Enumerable.Range(1, 4), i => Assert.False(Complete(dialog, i)));
            var nav = dialog.GetVisualDescendants().OfType<ListBox>().Single(b => b.Classes.Contains("preferencesNav"));
            Click(Named<Button>(dialog, "Readiness2"));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, nav.SelectedIndex);
            Assert.Contains(dialog.GetVisualDescendants().OfType<ComboBox>(), c => c.IsKeyboardFocusWithin);
            Assert.False(dialog.IsDirty);
            SelectProfile(dialog, camera.Name);
            Assert.All(Enumerable.Range(1, 4), i => Assert.True(Complete(dialog, i)));
            SelectProfile(dialog, scanner.Name);
            Assert.All(Enumerable.Range(1, 4), i => Assert.True(Complete(dialog, i)));
            Assert.Contains("3/3", Named<Button>(dialog, "Readiness3").Content?.ToString());
            nav.SelectedIndex = 3;
            dialog.UpdateLayout();
            var remove = Action(dialog, "移除选中参考");
            Assert.False(remove.IsEnabled);
            var files = dialog.GetVisualDescendants().OfType<ListBox>().Single(b => b != nav && b.Items.Count == 3);
            files.SelectedIndex = 1;
            Assert.True(remove.IsEnabled);
            Click(remove);
            Assert.False(remove.IsEnabled);
            Assert.False(Complete(dialog, 3));
            Assert.False(Complete(dialog, 4));
            Assert.True(dialog.IsDirty);
            Click(Action(dialog, "保存配置"));
            Assert.False(dialog.IsDirty);
            dialog.ReportMeasurement("Measured", "RMSE 0.0123 · 32/36");
            Assert.Equal("Measured", Named<TextBlock>(dialog, "OperationStatus").Text);
            Assert.Equal("RMSE 0.0123 · 32/36", Named<TextBlock>(dialog, "MeasurementMetrics").Text);
            Click(Action(dialog, "保存配置"));
            Assert.Equal("RMSE 0.0123 · 32/36", Named<TextBlock>(dialog, "MeasurementMetrics").Text);
        }
        finally { dialog.Close(); }
    }
}
