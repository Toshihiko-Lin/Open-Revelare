using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(OpenRevelare.Tests.WorkbenchTestApp))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace OpenRevelare.Tests;

public static class WorkbenchTestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

[CollectionDefinition("Workbench controls", DisableParallelization = true)]
public sealed class WorkbenchControlCollection { }

[Collection("Workbench controls")]
public sealed class PhaseB2UiContractTests
{
    [AvaloniaFact]
    public void Both_themes_resolve_solid_primary_and_status_brushes()
    {
        var app = Avalonia.Application.Current!;
        foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        foreach (string key in new[] { "PrimaryBgBrush", "PrimaryHoverBgBrush", "CalReadyBrush", "CalRescueBrush" })
        {
            Assert.True(app.TryGetResource(key, theme, out object? value));
            var brush = Assert.IsAssignableFrom<ISolidColorBrush>(value);
            var colors = key switch
            {
                "PrimaryBgBrush" => ("#3B74B4", "#2E6196"),
                "PrimaryHoverBgBrush" => ("#4783C7", "#386FA8"),
                "CalReadyBrush" => ("#45B97C", "#268C58"),
                _ => ("#D49A3A", "#A66E12"),
            };
            Assert.Equal(Color.Parse(theme == ThemeVariant.Dark ? colors.Item1 : colors.Item2), brush.Color);
        }
    }

    [AvaloniaFact]
    public void Intent_controls_select_the_handoff_container_and_grade_without_leaking_finished_options()
    {
        foreach (bool cinema in new[] { true, false })
        {
            var dialog = new ExportDialog(false, ColorPipeline.DefaultOutput, 0,
                pipelineVersion: ColorPipelineVersion.DiV3,
                renderWorkflow: cinema ? RenderWorkflowMode.CinemaDi : RenderWorkflowMode.Modern);
            var nav = dialog.FindControl<ListBox>("DeliveryIntents")!;
            var grade = dialog.FindControl<CheckBox>("IncludeDiPrintGradeInHandoff")!;
            Assert.Equal(ExportDeliveryIntent.Finished, dialog.Collect().DeliveryIntent);
            nav.SelectedItem = dialog.FindControl<ListBoxItem>("SceneIntent");
            var scene = dialog.Collect();
            Assert.Equal(ExportDeliveryIntent.SceneLinearDng, scene.DeliveryIntent);
            Assert.Equal(ExportFormat.Dng, scene.Format);
            Assert.False(scene.SharpenApplies || grade.IsVisible);
            nav.SelectedItem = dialog.FindControl<ListBoxItem>("CineonIntent");
            Assert.Equal(cinema, grade.IsEnabled);
            grade.IsChecked = true;
            var log = dialog.Collect();
            Assert.Equal(cinema ? ExportDeliveryIntent.CineonGraded : ExportDeliveryIntent.CineonBase, log.DeliveryIntent);
            Assert.Equal(ExportFormat.Tiff16, log.Format);
            Assert.False(log.EmbedIcc || log.SharpenApplies);
            grade.IsChecked = false;
            Assert.Equal(ExportDeliveryIntent.CineonBase, dialog.Collect().DeliveryIntent);
            nav.SelectedItem = dialog.FindControl<ListBoxItem>("FinishedIntent");
            Assert.Equal(ExportDeliveryIntent.Finished, dialog.Collect().DeliveryIntent);
        }
    }

    [AvaloniaFact]
    public void Legacy_and_positive_export_keep_the_linear_TIFF_option()
    {
        foreach (var version in new[] { ColorPipelineVersion.LegacyV1, ColorPipelineVersion.ManagedV2, ColorPipelineVersion.DiV3 })
        {
            var dialog = new ExportDialog(false, ColorPipeline.DefaultOutput, 0, pipelineVersion: version,
                isPositiveFilm: version == ColorPipelineVersion.DiV3);
            Assert.False(dialog.FindControl<ListBoxItem>("CineonIntent")!.IsVisible);
            Assert.False(dialog.FindControl<ListBoxItem>("SceneIntent")!.IsVisible);
            dialog.FindControl<ListBox>("DeliveryIntents")!.SelectedItem = dialog.FindControl<ListBoxItem>("LegacyIntent");
            Assert.True(dialog.Collect().ExportLinear);
            Assert.Equal(ExportFormat.Tiff16, dialog.Collect().Format);
        }
    }

    [AvaloniaFact]
    public void Real_workbench_switches_rail_inspector_and_timeline_and_keeps_batch_selection()
    {
        using var vm = new MainViewModel { HasImage = true };
        var checkedFrame = new RollFrame("scan.tif") { IsSelected = true };
        vm.Frames.Add(checkedFrame);
        vm.EnterDevelop();
        var window = new MainWindow { DataContext = vm };
        T Get<T>(string name) where T : Control => window.FindControl<T>(name)!;
        void Click(string name) => Get<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(Get<Control>("LegacyTab").IsVisible);
        Assert.Same(Get<TabItem>("WorkbenchPage"), Get<TabControl>("PanelTabs").SelectedItem);
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        Assert.True(Get<Border>("DiTimelineContainer").IsVisible);
        Assert.False(Get<Border>("FilmRail").IsVisible);
        Assert.Same(vm.Frames, Get<ListBox>("DiTimelineList").ItemsSource);
        Click("FilmCalibrationEntryButton");
        Assert.True(Get<Border>("FilmCalibrationPanel").IsVisible);
        Assert.True(Get<Border>("FilmRail").IsVisible);
        Assert.False(Get<Border>("DiTimelineContainer").IsVisible);
        Click("CalibrationLock");
        Assert.True(vm.CalibrationLocked);
        Click("FilmCalibrationEntryButton");
        Assert.True(vm.IsDevelopOpen);
        Assert.Same(checkedFrame, Assert.Single(vm.FilmstripSelection.CheckedFrames));
        Assert.Equal(RenderWorkflowMode.CinemaDi, vm.RenderWorkflow);
        Click("OnboardingTourButton");
        Assert.True(Get<Grid>("OnboardingOverlay").IsVisible);
        Click("TourNext");
        Assert.Equal(2, vm.OnboardingStep);
        var overlay = Get<Grid>("OnboardingOverlay");
        overlay.Measure(new Size(800, 520));
        overlay.Arrange(new Rect(0, 0, 800, 520));
        Assert.NotNull(Get<Avalonia.Controls.Shapes.Path>("TourScrim").Data);
        Assert.InRange(Canvas.GetLeft(Get<Border>("TourPopover")), 10, 490);
        window.Close();
    }

    [AvaloniaFact]
    public void Startup_onboarding_tour_opens_real_develop_workbench_and_restores_library_when_empty()
    {
        int old = Settings.Current.OnboardingVersion;
        try
        {
            using var vm = new MainViewModel();
            Assert.True(vm.ShowLibrary);
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 840 };
            window.Show();
            vm.StartOnboardingTour(remember: false);
            Assert.True(vm.IsDevelopOpen);
            Assert.False(vm.ShowLibrary);
            window.UpdateLayout();
            for (int step = 1; step <= 5; step++)
            {
                Assert.Equal(step, vm.OnboardingStep);
                window.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.True(window.FindControl<Border>("TourRing")!.IsVisible, $"Step {step} spotlight ring should target a visible Develop control");
                vm.NextOnboardingStep();
            }
            Assert.False(vm.IsOnboardingActive);
            Assert.True(vm.ShowLibrary);
            window.Close();
        }
        finally { Settings.Current.OnboardingVersion = old; Settings.Save(); }
    }

    [AvaloniaFact]
    public void Welcome_defaults_to_once_and_the_five_steps_can_go_back_and_finish()
    {
        int old = Settings.Current.OnboardingVersion;
        try
        {
            var welcome = new Welcome20Dialog();
            Assert.True(welcome.RememberChoice);
            using var vm = new MainViewModel();
            Settings.Current.OnboardingVersion = 0;
            vm.DismissWelcome20(false);
            vm.CheckOnboardingOnStartup();
            Assert.True(vm.ShowWelcome20);
            vm.StartOnboardingTour();
            vm.NextOnboardingStep();
            vm.PreviousOnboardingStep();
            for (int step = 1; step <= 5; step++)
            {
                Assert.Equal(step, vm.OnboardingStep);
                vm.NextOnboardingStep();
            }
            Assert.False(vm.IsOnboardingActive);
            Assert.Equal(2, Settings.Current.OnboardingVersion);
            vm.CheckOnboardingOnStartup();
            Assert.False(vm.ShowWelcome20);
        }
        finally { Settings.Current.OnboardingVersion = old; Settings.Save(); }
    }

    [Fact]
    public async Task Neutral_preview_drops_both_grades_and_leaves_stored_params_and_thumbnail_untouched()
    {
        using var vm = await PhaseBRoll.Open();
        vm.ExposureEv = 1.2;
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.PrintLutIndex = 1;
        vm.PrintExposureEv = .75;
        vm.Saturation = .3;
        await PhaseBRoll.Settle(vm);
        var frame = vm.CurrentFrame!;
        var thumb = frame.Thumbnail;
        var saved = vm.RenderParamsForTest();
        Assert.NotEmpty(saved.PrintLut);
        vm.EnterFilmCalibration();
        await PhaseBRoll.Settle(vm);
        var preview = vm.DiagnosticPreviewParams(saved);
        Assert.True(vm.IsCalibrationDiagnosticNeutralPreview);
        Assert.Empty(preview.PrintLut);
        Assert.Equal(0, preview.ExposureEv);
        Assert.Equal(0, preview.PrintExposureEv);
        Assert.Equal(0, preview.Saturation);
        Assert.Same(thumb, frame.Thumbnail);
        Assert.Equal(saved.PrintLut, frame.Params.PrintLut);
        vm.ExitFilmCalibration();
        Assert.Same(saved, vm.DiagnosticPreviewParams(saved));
        Assert.Equal(.75, vm.PrintExposureEv);
        Assert.Equal(.3, vm.Saturation);
        Assert.Equal(1.2, saved.ModernSettings.ExposureEv);
    }

    [Fact]
    public async Task Calibration_orientation_is_one_undoable_roll_action_or_a_single_rescue()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterFilmCalibration();
        vm.ApplyOrientationActionToScope(MainViewModel.OrientationAction.Horizontal);
        Assert.All(vm.Frames, f => Assert.True(f.Params.FlipH));
        vm.Undo();
        Assert.All(vm.Frames, f => Assert.False(f.Params.FlipH));
        vm.EnableFrameCalibrationOverride();
        vm.ApplyOrientationActionToScope(MainViewModel.OrientationAction.Right);
        Assert.All(vm.Frames, f => Assert.Equal(f == vm.CurrentFrame ? 1 : 0, f.Params.QuarterTurns));
        vm.LockCalibration();
        vm.ApplyOrientationActionToScope(MainViewModel.OrientationAction.Vertical);
        Assert.All(vm.Frames, f => Assert.False(f.Params.FlipV));
    }

    [Fact]
    public void Pointer_owner_and_gap_follow_the_surface_axis()
    {
        Assert.Equal(MainWindow.WheelTarget.Preview, MainWindow.WheelOwner(["Overlay", "PreviewViewport"]));
        Assert.Equal(MainWindow.WheelTarget.Rail, MainWindow.WheelOwner(["FilmStrip", "FilmRail"]));
        Assert.Equal(MainWindow.WheelTarget.Timeline, MainWindow.WheelOwner(["DiTimelineList", "PreviewWorkspace"]));
        Assert.Equal(MainWindow.WheelTarget.Inspector, MainWindow.WheelOwner(["FilmCalibrationPanel"]));
        Assert.Equal(MainWindow.WheelTarget.Inspector, MainWindow.WheelOwner(["InspectorWorkspace"]));
        var selection = new FilmstripSelectionModel([new RollFrame("a"), new RollFrame("b")]);
        var point = new Point(70, 10);
        var slot = new Rect(0, 0, 80, 80);
        Assert.Equal(2, selection.ComputeInsertionGap(1, MainWindow.InsertAfter(point, slot, true)));
        Assert.Equal(1, selection.ComputeInsertionGap(1, MainWindow.InsertAfter(point, slot, false)));
    }

    [Fact]
    public void Escape_dismisses_one_layer_at_a_time()
    {
        Assert.Equal(MainWindow.EscapeAction.Tour, MainWindow.ResolveEscape(true, true, true, true, true));
        Assert.Equal(MainWindow.EscapeAction.Flyout, MainWindow.ResolveEscape(false, true, true, true, true));
        Assert.Equal(MainWindow.EscapeAction.Sample, MainWindow.ResolveEscape(false, false, true, true, true));
        Assert.Equal(MainWindow.EscapeAction.Edit, MainWindow.ResolveEscape(false, false, false, true, true));
        Assert.Equal(MainWindow.EscapeAction.Calibration, MainWindow.ResolveEscape(false, false, false, false, true));
    }
}
