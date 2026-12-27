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

    private bool IsCropPanelOpen => _mode == SampleMode.Crop;

    private void UpdateInspectorPanels()
    {
        if (Vm is not { } vm) return;
        bool dust = DustToolbar.IsVisible;
        DustInspectorPanel.IsVisible = dust;
        CropInspectorPanel.IsVisible = !dust && IsCropPanelOpen;
        FilmCalibrationPanel.IsVisible = vm.IsFilmCalibrationOpen && !IsCropPanelOpen && !dust;
        CalibrationFooter.IsVisible = FilmCalibrationPanel.IsVisible && !DustToolbar.IsVisible;
        WorkflowInspectorBody.IsVisible = !vm.IsFilmCalibrationOpen && !IsCropPanelOpen && !dust;
        InspectorSyncFooter.IsVisible = WorkflowInspectorBody.IsVisible && PanelTabs.SelectedItem != InfoPage;
        UpdateScopeFold();
        ApplyScopeHeight();
        DevelopExportGroup.IsEnabled = WorkflowInspectorBody.IsVisible && !DustToolbar.IsVisible;
    }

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
        DiSignalNavigator.IsVisible = main && vm.IsCinemaDiWorkflow;
        UpdateInspectorPanels();
        var host = vm.IsCinemaDiWorkflow ? DiCurvesHost : StandardCurvesHost;
        if (host.Child != WorkflowCurves)
        {
            if (WorkflowCurves.Parent is Border oldHost) oldHost.Child = null;
            host.Child = WorkflowCurves;
        }
        StandardCurvesHost.IsVisible = !vm.IsCinemaDiWorkflow && !vm.IsDarkroomWorkflow;
        WorkflowCurves.IsVisible = !vm.IsDarkroomWorkflow;
        var lensHost = vm.CanChooseRenderWorkflow ? FilmCalibrationLensHost : LegacyCalibrationLensHost;
        if (lensHost.Child != LensCorrectionExpander)
        {
            if (LensCorrectionExpander.Parent is Border oldLensHost) oldLensHost.Child = null;
            lensHost.Child = LensCorrectionExpander;
        }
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

    private void UpdateWorkbench()
    {
        if (Vm is not { } vm) return;
        if (vm.IsFilmCalibrationOpen && vm.CalibrationLocked && _mode != SampleMode.None) ExitMode();
        if (!vm.CanChooseRenderWorkflow && vm.IsFilmCalibrationOpen) vm.ExitFilmCalibration();
        SyncInspector();
        if (!vm.IsDevelopOpen || !vm.IsDarkroomWorkflow) CloseContactSheet();
        UpdateOutputToolbar();
        UpdateDiNodes(vm);
        UpdateWorkspaceLayout();
        ViewLogBtn.IsVisible = vm.CanChooseRenderWorkflow && (vm.IsCinemaDiWorkflow || vm.IsFilmCalibrationOpen);
        ViewLogBtn.Content = vm.IsFilmCalibrationOpen ? Loc.T("Cineon Log L") : Loc.T("Log 视图 (L)");
        if (!ViewLogBtn.IsVisible && vm.ShowLogView) vm.HideCineonLogView();
        ViewNegBtn.IsChecked = CalibrationNegative.IsChecked = vm.ObservationMode == PreviewObservationMode.Negative;
        bool rescue = vm.IsCurrentFrameCalibrationOverridden;
        bool ready = vm.CalibrationRevision > 0 || vm.CurrentFrame?.HasCalibration == true;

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
        ScopeSignalStageBadge.Text = vm.ObservationMode == PreviewObservationMode.Negative ? Loc.T("负片") :
            vm.ShowLogView ? Loc.T("Cineon Log") :
            vm.IsCalibrationDiagnosticNeutralPreview ? Loc.T("中性正像") :
            vm.IsDarkroomWorkflow ? Loc.T("反射 SDR") :
            vm.IsCinemaDiWorkflow ? Loc.T("DI 成片") : Loc.T("成片正像");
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
    private void OnRestoreBaseline(object? sender, RoutedEventArgs e) { Vm?.RestoreCurrentFrameToRollBaseline(); UpdateWorkbench(); }
    private void OnRescue(object? sender, RoutedEventArgs e) { Vm?.EnableFrameCalibrationOverride(); UpdateWorkbench(); }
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

    private void OnDiStage(object? sender, RoutedEventArgs e)
    {
        var node = sender == DiStage01 ? DiNode01 : sender == DiStage02 ? DiNode02 : DeliveryNode;
        node.IsExpanded = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (node.TranslatePoint(default, PanelScroll) is { } position)
                PanelScroll.Offset = new Vector(0, PanelScroll.Offset.Y + position.Y);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void UpdateDiNodes(MainViewModel vm)
    {
        if (!vm.IsCinemaDiWorkflow) return;
        DiModified01.IsVisible = vm.PrintExposureEv != 0 || vm.PrintContrast != 0 ||
            vm.PrinterLightR != 0 || vm.PrinterLightG != 0 || vm.PrinterLightB != 0;
        DiModified02.IsVisible = vm.HasPrintLut;
        DiModified03.IsVisible = vm.Black != 0 || vm.Shadows != 0 || vm.Highlights != 0 ||
            vm.White != 0 || vm.Saturation != 0 || vm.HasDiCurveEdits;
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
