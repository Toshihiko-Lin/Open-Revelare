using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private bool _legacyCalibration = true;
    private bool ClipboardUsesCalibration => Vm is { CanChooseRenderWorkflow: true } vm
        ? vm.ActiveEditScope == EditScope.Calibration : _legacyCalibration;

    private bool IsCropPanelOpen => _mode is SampleMode.Crop or SampleMode.DarkroomCrop;

    private void UpdateInspectorPanels()
    {
        if (Vm is not { } vm) return;
        bool dust = DustToolbar.IsVisible;
        DustInspectorPanel.IsVisible = dust;
        CropInspectorPanel.IsVisible = !dust && IsCropPanelOpen;
        FilmCalibrationPanel.IsVisible = vm.IsFilmCalibrationOpen;
        CalibrationFooter.IsVisible = FilmCalibrationPanel.IsVisible;
        WorkflowInspectorBody.IsVisible = !vm.IsFilmCalibrationOpen;
        InspectorSyncFooter.IsVisible = WorkflowInspectorBody.IsVisible && PanelTabs.SelectedItem != InfoPage;
        UpdateWorkspaceLayout();
        ApplyScopeHeight();
        DevelopExportGroup.IsEnabled = WorkflowInspectorBody.IsVisible && !dust && !IsCropPanelOpen;
    }

    private void OnResetBalance(object? sender, RoutedEventArgs e) =>
        Vm?.ResetColorBalance(activeOnly: sender == ResetActiveBalanceBtn);

    private void OnApplySync(object? sender, RoutedEventArgs e)
    {
        SyncControllerButton.Flyout?.Hide();
        if (PanelTabs.SelectedItem == CalibrationPage) OnApplyCalToTargetsClick(sender, e);
        else OnApplySceneToTargetsClick(sender, e);
    }

    private void SyncInspector()
    {
        if (Vm is not { } vm) return;
        if (vm.CanChooseRenderWorkflow && (PanelTabs.SelectedItem == CalibrationPage || PanelTabs.SelectedItem == null))
            PanelTabs.SelectedItem = WorkbenchPage;
        bool calibration = !vm.CanChooseRenderWorkflow && PanelTabs.SelectedItem == CalibrationPage;
        bool main = PanelTabs.SelectedItem == WorkbenchPage;
        vm.ActiveInspectorSection = PanelTabs.SelectedItem == InfoPage ? InspectorSection.Info : InspectorSection.MainWorkbench;
        if (main || calibration) _legacyCalibration = calibration;
        CalibrationSyncOptions.IsVisible = calibration;
        SceneSyncOptions.IsVisible = main;

        UpdateInspectorPanels();
        StandardCurvesHost.IsVisible = !vm.IsCinemaDiWorkflow && !vm.IsDarkroomWorkflow;
        WorkflowCurves.IsVisible = !vm.IsDarkroomWorkflow;
        var lensHost = vm.CanChooseRenderWorkflow ? FilmCalibrationLensHost : LegacyCalibrationLensHost;
        WorkspaceControlHost.Transfer(LensCorrectionExpander, lensHost);
        // Positive film uses the legacy calibration tab. Keep the shared endpoint masters reachable there.
        if (vm.IsPositiveFilm && LegacyCalibrationLensHost.Parent is Panel legacy)
            WorkspaceControlHost.Transfer(ManualDensityEndpoints, legacy, legacy.Children.IndexOf(LegacyCalibrationLensHost));
        else if (CalibrationSampling.Parent is Panel station)
            WorkspaceControlHost.Transfer(ManualDensityEndpoints, station, station.Children.IndexOf(CalibrationSampling) + 1);
    }

    private void OnInspectorTabKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TabStrip strip || e.KeyModifiers != KeyModifiers.None) return;
        var tabs = strip.Items.OfType<TabStripItem>().Where(t => t.IsVisible).ToList();
        if (tabs.Count == 0) return;
        int current = tabs.FindIndex(t => t == strip.SelectedItem);
        int target = e.Key switch
        {
            Key.Left => Math.Max(0, current - 1),
            Key.Right => Math.Min(tabs.Count - 1, current + 1),
            Key.Home => 0, Key.End => tabs.Count - 1, _ => -1,
        };
        if (target < 0) return;
        strip.SelectedItem = tabs[target];
        tabs[target].Focus(NavigationMethod.Directional);
        e.Handled = true;
    }

    private bool _workbenchPending;
    internal int WorkbenchUpdates { get; private set; }
    private void UpdateWorkbench()
    {
        if (Vm is not { } vm) return;
        _workbenchPending = vm.IsUiBatchActive;
        if (_workbenchPending) return;
        WorkbenchUpdates++;
        if (vm.IsFilmCalibrationOpen && vm.CalibrationLocked && _mode != SampleMode.None) ExitMode();
        if (!vm.CanChooseRenderWorkflow && vm.IsFilmCalibrationOpen) vm.ExitFilmCalibration();
        SyncInspector();
        if (!vm.IsDevelopOpen || !vm.IsDarkroomWorkflow) CloseContactSheet();
        UpdateOutputToolbar();
        UpdateDiNodes(vm);
        if (vm.IsCinemaDiWorkflow) UpdateStockCards(vm);
        ViewLogBtn.IsVisible = vm.CanChooseRenderWorkflow && (vm.IsCinemaDiWorkflow || vm.IsFilmCalibrationOpen);
        ViewLogBtn.Content = vm.IsFilmCalibrationOpen ? Loc.T("Cineon Log L") : Loc.T("Log 视图 (L)");
        if (!ViewLogBtn.IsVisible && vm.ShowLogView) vm.HideCineonLogView();
        ViewNegBtn.IsChecked = CalibrationNegative.IsChecked = vm.ObservationMode == PreviewObservationMode.Negative;
        CompareBeforeBtn.IsVisible = vm.HasImage && !vm.IsFilmCalibrationOpen;
        CompareBeforeBtn.IsChecked = vm.ObservationMode == PreviewObservationMode.BeforeEdits;
        bool rescue = vm.IsCurrentFrameCalibrationOverridden;
        bool ready = vm.HasAnalyzedCalibration;
        UpdateCalibrationActions(vm);
        CalibrationMinSlider.Label = vm.IsPositiveFilm ? Loc.T("白端") : "D_min";
        CalibrationMaxSlider.Label = vm.IsPositiveFilm ? Loc.T("黑端") : "D_max";

        bool marked = rescue || ready || vm.CalibrationLocked;
        CalMarkIcon.IsVisible = marked;
        CalMarkIcon.Data = marked ? WorkbenchIcon(rescue ? "IcoFrameOverride" : vm.CalibrationLocked ? "IcoLock" : "IcoCheck") : null;
        string brush = rescue ? "CalRescueBrush" : marked ? "CalReadyBrush" : "TextMuteBrush";
        if (this.TryFindResource(brush, ActualThemeVariant, out var resource) && resource is IBrush color)
        {
            CalMarkIcon.Foreground = color;
            CalDot.Fill = marked ? color : Brushes.Transparent;
            CalDot.Stroke = marked ? null : color;
            CalDot.StrokeThickness = marked ? 0 : 1;
        }
        ScopeSignalStageBadge.Text = vm.ObservationMode == PreviewObservationMode.BeforeEdits ? Loc.T("原片 · 未调色") :
            vm.ObservationMode == PreviewObservationMode.Negative ? Loc.T("负片") :
            vm.ShowLogView ? Loc.T("Cineon Log") :
            vm.IsCalibrationDiagnosticNeutralPreview ? Loc.T("中性正像") :
            vm.IsDarkroomWorkflow ? Loc.T("反射 SDR") :
            vm.IsCinemaDiWorkflow ? Loc.T("DI 成片") : Loc.T("成片正像");
    }

    private MainViewModel? _stationModel;

    private void OnStationContextChanged(object? sender, EventArgs e)
    {
        DetachStation(sender, e);
        _stationModel = FilmCalibrationPanel.DataContext as MainViewModel;
        if (_stationModel == null) return;
        Closed += DetachStation;
        _stationModel.PropertyChanged += OnStationStateChanged;
        UpdateCalibrationActions(_stationModel);
    }

    private void DetachStation(object? sender, EventArgs e)
    {
        Closed -= DetachStation;
        if (_stationModel != null) _stationModel.PropertyChanged -= OnStationStateChanged;
        _stationModel = null;
    }

    private void OnStationStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is MainViewModel vm && e.PropertyName is nameof(MainViewModel.RollAnalysisProgress)
            or nameof(MainViewModel.HasLongTask) or nameof(MainViewModel.LongTaskStatus) or nameof(MainViewModel.IsBusy)
            or nameof(MainViewModel.DMinLevel) or nameof(MainViewModel.DMaxLevel) or nameof(MainViewModel.CalibrationRevision)
            or nameof(MainViewModel.CalibrationBroadcastHint) or nameof(MainViewModel.NeedsRecalibration))
            UpdateCalibrationActions(vm);
    }

    private void UpdateCalibrationActions(MainViewModel vm)
    {
        bool ready = vm.IsCalibrationReady;
        bool analyzing = vm.CalibrationProgress.Length != 0;
        CalibrationAutoButton.Classes.Set("primary", !ready);
        CalibrationAutoButton.Classes.Set("tonal", ready);
        CalibrationDoneButton.Classes.Set("primary", ready);
        CalibrationAutoButton.IsEnabled = CalibrationAutoMenu.IsEnabled = vm.HasImage && !analyzing && !vm.IsBusy && !vm.HasLongTask;
        CalibrationAutoLabel.Text = analyzing ? vm.CalibrationProgress : vm.IsCurrentFrameCalibrationOverridden
            ? Loc.T("自动校准本帧") : Loc.T("整卷自动校准");
    }

    private void OnStationAutoCalibration(object? sender, RoutedEventArgs e)
    {
        if (!CalibrationAutoButton.IsEffectivelyEnabled) return;
        if (Vm?.IsCurrentFrameCalibrationOverridden == true) OnAutoInvertFrameClick(sender, e);
        else OnAutoInvertRollClick(sender, e);
    }

    private void OnCalibrationEntry(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (_mode != SampleMode.None) ExitMode();
        CloseDustToolbar();
        if (vm.IsFilmCalibrationOpen) vm.ExitFilmCalibration(false); else vm.EnterFilmCalibration();
    }

    private void OnWorkflowClick(object? sender, RoutedEventArgs e)
    {
        RollPipelineButton.Flyout?.Hide();
        if (Vm is { } vm && sender is Button button && Enum.TryParse<RenderWorkflowMode>(button.Tag?.ToString(), out var workflow))
        {
            if (_mode != SampleMode.None) ExitMode();
            if (vm.IsFilmCalibrationOpen) vm.ExitFilmCalibration(false);
            vm.RenderWorkflow = workflow;
        }
    }

    private void OnNeutralView(object? sender, RoutedEventArgs e)
    {
        Vm?.HideCineonLogView();
        Vm?.ShowPositiveView();
        if (sender is ToggleButton button) button.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
    }

    private void OnLogView(object? sender, RoutedEventArgs e) => Vm?.ToggleLogView();
    private Avalonia.Media.Geometry? WorkbenchIcon(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) ? value as Avalonia.Media.Geometry : null;

    private void OnCalOrientation(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse(tag, out MainViewModel.OrientationAction action))
            Vm?.ApplyOrientationActionToScope(action);
    }

    private void OnCalibrationLock(object? sender, RoutedEventArgs e) => Vm?.ToggleCalibrationLock();
    private void OnRestoreBaseline(object? sender, RoutedEventArgs e)
    {
        Vm?.RestoreCurrentFrameToRollBaseline();
        CalibrationRollScope.SetCurrentValue(ToggleButton.IsCheckedProperty, Vm?.IsCurrentFrameCalibrationOverridden == false);
        UpdateWorkbench();
    }

    private void OnRescue(object? sender, RoutedEventArgs e)
    {
        Vm?.EnableFrameCalibrationOverride();
        CalibrationFrameScope.SetCurrentValue(ToggleButton.IsCheckedProperty, Vm?.IsCurrentFrameCalibrationOverridden == true);
        UpdateWorkbench();
    }

    private void OnApplyLutRoll(object? sender, RoutedEventArgs e) => Vm?.ApplyPrintLutToRoll();
    private async void OnSmartBalance(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || sender is not Button button) return;
        if (!vm.IsDeepWbInstalled) { OnInstallDeepWbClick(sender, e); return; }
        await (button.Tag switch
        {
            "Slope" => vm.AutoRollSlopeAiAsync(),
            "Lights" => vm.AutoDiPrinterLightsAiAsync(),
            _ => vm.AutoModernWbAiAsync(),
        });
    }

    private void UpdateDiNodes(MainViewModel vm)
    {
        if (!vm.IsCinemaDiWorkflow) return;
        RefreshGraph(vm);
        LightWheel.SetLights(vm.PrinterLightR, vm.PrinterLightG, vm.PrinterLightB);
        DiLightR.SetLight(vm.PrinterLightR);
        DiLightG.SetLight(vm.PrinterLightG);
        DiLightB.SetLight(vm.PrinterLightB);
        DiReadR.Text = $"R {vm.PrinterLightR:+0.0;-0.0;0.0}";
        DiReadG.Text = $"G {vm.PrinterLightG:+0.0;-0.0;0.0}";
        DiReadB.Text = $"B {vm.PrinterLightB:+0.0;-0.0;0.0}";
        SetLimits(DiRMinus, DiRPlus, vm.PrinterLightR);
        SetLimits(DiGMinus, DiGPlus, vm.PrinterLightG);
        SetLimits(DiBMinus, DiBPlus, vm.PrinterLightB);

        static void SetLimits(Button minus, Button plus, double value)
        {
            minus.IsEnabled = value > -24 + 1e-6;
            plus.IsEnabled = value < 24 - 1e-6;
        }
    }

    private bool _printerShift;
    private void OnPrinterStepModeChanged(object? sender, RoutedEventArgs e)
    {
        double step = DiStepHalf.IsChecked == true ? .5 : 1;
        DiLightR.HoverKeyStep = DiLightG.HoverKeyStep = DiLightB.HoverKeyStep = step;
    }

    private void OnPrinterStep(object? sender, RoutedEventArgs e)
    {
        bool half = (DiStepHalf.IsChecked == true) != _printerShift;
        _printerShift = false;
        if (sender is Button button && int.TryParse(button.Tag?.ToString(), out int step))
            Vm?.StepPrinterLight(Math.Abs(step) - 1, Math.Sign(step) * (half ? .5 : 1));
    }
}
