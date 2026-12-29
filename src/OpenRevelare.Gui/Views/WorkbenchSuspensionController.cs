using Avalonia;
using Avalonia.Controls;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Views;

/// <summary>Keep the named logical tree intact, but inherit a model only in the active hosts.</summary>
internal sealed class WorkbenchSuspensionController(MainWindow window)
{
    private bool _scopeBeforeCinema, _curvesBeforeCinema;

    internal static void SetActive(StyledElement root, bool active)
    {
        // Roots start with a local null in XAML. If the window itself is losing its
        // model, let that inherited null finish propagating to descendant bindings.
        if (active)
        {
            if (root.IsSet(StyledElement.DataContextProperty)) root.ClearValue(StyledElement.DataContextProperty);
        }
        else if (root.DataContext != null) root.DataContext = null;
    }

    internal void Sync(MainViewModel? vm, bool cinema, bool darkroom, bool contacts, bool crop)
    {
        bool calibration = vm?.IsFilmCalibrationOpen == true;
        bool standard = vm?.IsDevelopOpen == true && !cinema && !darkroom;
        // Resume destinations before moving shared children. Suspend their old parents last.
        if (standard) SetActive(window.WorkflowInspectorBody, true);
        if (calibration) SetActive(window.FilmCalibrationPanel, true);
        if (cinema) SetActive(window.GradingConsole, true);
        // The shared curve editor is populated by FrameParamsLoaded even when parked
        // in the hidden Standard host. It has no parameter bindings of its own.
        if (darkroom) window.WorkflowCurves.DataContext = vm;
        if (window.GradingConsole.IsVisible != cinema) TransferCinemaControls(cinema);
        if (!darkroom) window.WorkflowCurves.ClearValue(StyledElement.DataContextProperty);
        if (vm != null)
        {
            WorkspaceControlHost.Transfer(window.LensCorrectionExpander,
                vm.CanChooseRenderWorkflow ? window.FilmCalibrationLensHost : window.LegacyCalibrationLensHost);
            // Positive film uses the legacy calibration tab.
            if (vm.IsPositiveFilm && window.LegacyCalibrationLensHost.Parent is Panel legacy)
            {
                WorkspaceControlHost.Transfer(window.Densitometer, legacy, legacy.Children.IndexOf(window.LegacyCalibrationLensHost));
                WorkspaceControlHost.Transfer(window.ManualDensityEndpoints, legacy, legacy.Children.IndexOf(window.LegacyCalibrationLensHost));
            }
            else if (window.CalibrationSampling.Parent is Panel station)
            {
                WorkspaceControlHost.Transfer(window.Densitometer, station, station.Children.IndexOf(window.CalibrationSampling));
                WorkspaceControlHost.Transfer(window.ManualDensityEndpoints, station, station.Children.IndexOf(window.CalibrationSampling) + 1);
            }
        }

        if (!standard) SetActive(window.WorkflowInspectorBody, false);
        if (!calibration) SetActive(window.FilmCalibrationPanel, false);
        if (!cinema) SetActive(window.GradingConsole, false);
        SetActive(window.SerialGraph, cinema);
        SetActive(window.DiTimelineContainer, cinema);
        SetActive(window.DarkroomBench, darkroom);
        SetActive(window.ContactSheetLayer, contacts);
        SetActive(window.DustPaletteContent, window.DustToolbar.IsVisible);
        SetActive(window.CropPaletteContent, crop);
        // LibraryView consumes a different model and must never inherit MainViewModel.
        window.Library.DataContext = vm?.IsLibraryMode == true ? vm.Library : null;
    }

    // The same commands can be invoked from outside the currently visible inspector.
    internal void SyncSmartActions(MainViewModel? vm) =>
        window.SmartBalanceButton.IsEnabled = window.SmartLightsButton.IsEnabled =
        window.SmartFilterButton.IsEnabled = window.SmartSlopeButton.IsEnabled =
        window.SmartCastButton.IsEnabled = vm is { HasImage: true, HasLongTask: false };

    internal void SyncProof(MainViewModel? vm)
    {
        // The 30 DIP launcher remains interactive even with all proofs closed.
        bool open = window.ProofingDock.IsVisible && vm?.HasAnyDarkroomFloatingWindow == true;
        if (open) SetActive(window.ProofingDock, true);
        if (window.ProofingDock.IsVisible && !open)
            window.ProofLaunchers.DataContext = vm;
        else window.ProofLaunchers.ClearValue(StyledElement.DataContextProperty);
        if (!open) SetActive(window.ProofingDock, false);
    }

    private void TransferCinemaControls(bool active)
    {
        if (active)
        {
            _scopeBeforeCinema = window.ScopeCollapseBtn.IsChecked == true;
            _curvesBeforeCinema = window.WorkflowCurves.IsExpanded;
        }
        window.ScopeCollapseBtn.IsChecked = active || _scopeBeforeCinema;
        window.ScopeCollapseBtn.IsVisible = !active;
        WorkspaceControlHost.Transfer(window.ScopeHeader, active ? window.CinemaScopes : window.ScopeStack, active ? 1 : 0);
        WorkspaceControlHost.Transfer(window.ScopeBezel, active ? window.CinemaScopes : window.ScopeStack, active ? 2 : 1);
        WorkspaceControlHost.Transfer(window.WorkflowCurves, active ? window.DiCurvesHost : window.StandardCurvesHost);
        window.WorkflowCurves.Classes.Set("cinemaCurve", active);
        window.WorkflowCurves.IsExpanded = active || _curvesBeforeCinema;
        window.Curves.SetCinemaLayout(active);
        WorkspaceControlHost.Transfer(window.DiTimelineContainer, active ? window.CinemaWorkspace : window.PreviewWorkspace);
        Grid.SetRow(window.DiTimelineContainer, active ? 3 : 4);
        Grid.SetColumnSpan(window.DiTimelineContainer, active ? 5 : 1);
    }
}
