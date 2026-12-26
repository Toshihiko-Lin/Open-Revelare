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

    private void SyncInspector()
    {
        if (Vm is not { } vm) return;
        if (vm.CanChooseRenderWorkflow && (PanelTabs.SelectedItem == CalibrationPage || PanelTabs.SelectedItem == null))
            PanelTabs.SelectedItem = WorkbenchPage;
        bool calibration = !vm.CanChooseRenderWorkflow && PanelTabs.SelectedItem == CalibrationPage;
        bool main = PanelTabs.SelectedItem == WorkbenchPage;
        bool geometry = PanelTabs.SelectedItem == GeometryPage;
        vm.ActiveInspectorSection = geometry ? InspectorSection.GeometryOptics :
            PanelTabs.SelectedItem == InfoPage ? InspectorSection.Info : InspectorSection.MainWorkbench;
        if (main || calibration) _legacyCalibration = calibration;
        CalibrationSyncFooter.IsVisible = calibration;
        SceneSyncFooter.IsVisible = main;
        GeometrySyncFooter.IsVisible = geometry;
        SyncOptionsFlyoutBtn.IsVisible = calibration || main;
        InspectorSyncFooter.IsVisible = !vm.IsFilmCalibrationOpen && (calibration || main || geometry);
        WorkflowCurves.IsVisible = !vm.IsCinemaDiWorkflow || DeliveryNode.IsExpanded;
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
        UpdateWorkspaceLayout();
        ViewLogBtn.IsVisible = vm.CanChooseRenderWorkflow && (vm.IsCinemaDiWorkflow || vm.IsFilmCalibrationOpen);
        ViewLogBtn.Content = vm.IsFilmCalibrationOpen ? Loc.T("Cineon Log L") : Loc.T("Log 视图 (L)");
        if (!ViewLogBtn.IsVisible && vm.ShowLogView) vm.HideCineonLogView();
        ViewNegBtn.IsChecked = CalibrationNegative.IsChecked = vm.ObservationMode == PreviewObservationMode.Negative;
        bool rescue = vm.IsCurrentFrameCalibrationOverridden;
        bool ready = vm.CalibrationRevision > 0 || vm.CurrentFrame?.HasCalibration == true;
        BaselineScope.IsChecked = !rescue;
        RescueScope.IsChecked = rescue;
        CalibrationLock.Content = vm.CalibrationLocked ? Loc.T("🔒 已锁定") : Loc.T("🔓 锁定");
        CalMark.Text = rescue ? "⚡" : vm.CalibrationLocked ? "🔒" : ready ? "✓" : "";
        CalDot.Text = StripDot.Text = rescue || ready || vm.CalibrationLocked ? "●" : "○";
        string brush = rescue ? "CalRescueBrush" : ready || vm.CalibrationLocked ? "CalReadyBrush" : "TextMuteBrush";
        if (this.TryFindResource(brush, ActualThemeVariant, out var resource) && resource is IBrush color)
            CalDot.Foreground = StripDot.Foreground = color;
        CalibrationStripText.Text = rescue ? Loc.T("底片建档 · ⚡ 本帧独立抢救") : vm.CalibrationLocked
            ? Loc.T("底片建档 · 已锁定") : ready ? Loc.T("底片建档 · 整卷基准") : Loc.T("底片建档 · 尚未校准");
    }

    private void OnCalibrationEntry(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (_mode != SampleMode.None) ExitMode();
        CloseDustToolbar();
        if (vm.IsFilmCalibrationOpen) vm.ExitFilmCalibration(false); else vm.EnterFilmCalibration();
    }

    private void OnLockAndReturn(object? sender, RoutedEventArgs e)
    {
        if (_mode != SampleMode.None) ExitMode();
        Vm?.ExitFilmCalibration(true);
    }

    private void OnWorkflowClick(object? sender, RoutedEventArgs e)
    {
        RollPipelineButton.Flyout?.Hide();
        if (Vm is { } vm && sender is Button button && Enum.TryParse<RenderWorkflowMode>(button.Tag?.ToString(), out var workflow))
        {
            if (_mode != SampleMode.None) ExitMode();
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
    private void OnCalibrationLock(object? sender, RoutedEventArgs e) => Vm?.ToggleCalibrationLock();
    private void OnRestoreBaseline(object? sender, RoutedEventArgs e) { Vm?.RestoreCurrentFrameToRollBaseline(); UpdateWorkbench(); }
    private void OnRescue(object? sender, RoutedEventArgs e) { Vm?.EnableFrameCalibrationOverride(); UpdateWorkbench(); }
    private void OnApplyLutRoll(object? sender, RoutedEventArgs e) => Vm?.ApplyPrintLutToRoll();
    private void OnCalOrientation(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button && Enum.TryParse<MainViewModel.OrientationAction>(button.Tag?.ToString(), out var action))
            Vm?.ApplyOrientationActionToScope(action);
    }

    private async void OnSmartBalance(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || sender is not Button button) return;
        await (button.Tag switch
        {
            "Slope" => vm.AutoRollSlopeAiAsync(),
            "Lights" => vm.AutoDiPrinterLightsAiAsync(),
            _ => vm.AutoModernWbAiAsync(),
        });
    }

    private bool _halfPoint;
    private void OnPrinterStep(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button && int.TryParse(button.Tag?.ToString(), out int step))
            Vm?.StepPrinterLight(Math.Abs(step) - 1, Math.Sign(step) * (_halfPoint ? .5 : 1));
    }
}
