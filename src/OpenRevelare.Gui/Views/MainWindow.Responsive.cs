using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private WorkspaceLayoutKey? _workspaceLayout;
    private int? _measuredWorkspaceTier;
    private bool _compactFilmRail;
    private double? _railWidth = Settings.Current.FilmRailWidth;
    private double? _inspectorWidth = Settings.Current.InspectorWidth;
    private bool _timelineCollapsed;
    private bool? _shortWorkspace;
    private bool _scopeAutoFolded;
    private bool _scopeBeforeFold = true;
    private bool _userToggledColourSection, _userToggledCurvesSection, _updatingSections;

    private void TrackStandardSection(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_updatingSections || e.Property != Expander.IsExpandedProperty || Vm?.ShowStandardFinish != true) return;
        if (sender == FinishingColourSection) _userToggledColourSection = true;
        if (sender == WorkflowCurves) _userToggledCurvesSection = true;
    }

    private void OnTimelineToggle(object? sender, RoutedEventArgs e)
    {
        Settings.Current.DiTimelineManualExpanded = _timelineCollapsed;
        Settings.Save();
        UpdateWorkspaceLayout();
    }

    private void OnTimelineNavigate(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { CurrentFrame: { } frame } vm) return;
        int index = vm.Frames.IndexOf(frame) + (sender == TimelinePrevious ? -1 : 1);
        if (index >= 0 && index < vm.Frames.Count) vm.CurrentFrame = vm.Frames[index];
    }

    private Models.RollFrame? _lastTimelineFrame;

    private void RefreshTimeline()
    {
        if (Vm is not { } vm || !DiTimelineContainer.IsVisible) return;
        TimelineToggleText.Text = _timelineCollapsed ? Loc.T("展开时间线") : Loc.T("收起时间线");
        TimelineToggleIcon.Data = WorkbenchIcon(_timelineCollapsed ? "IcoChevronUp" : "IcoChevronDown");
        var frame = vm.CurrentFrame;
        int index = frame == null ? -1 : vm.Frames.IndexOf(frame);
        TimelinePrevious.IsEnabled = index > 0;
        TimelineNext.IsEnabled = index >= 0 && index + 1 < vm.Frames.Count;
        TimelineCounter.Text = $"{index + 1:00} / {vm.Frames.Count:00}";
        var stock = vm.HasPrintLut ? vm.PrintLutNames[vm.PrintLutIndex] : Loc.T("现代数字电影");
        TimelineSummary.Text = frame == null ? "" : $"{System.IO.Path.GetFileNameWithoutExtension(frame.FileName)} · {stock}";
        if (DiTimelineList.IsVisible && frame != null && frame != _lastTimelineFrame)
        {
            _lastTimelineFrame = frame;
            DiTimelineList.ScrollIntoView(frame);
        }
    }

    internal static double TimelineHeight(double width, Settings.Model settings) =>
        settings.DiTimelineResized || settings.DiTimelineHeight != 108 ? settings.DiTimelineHeight :
        width < 1200 ? 88 : width < 1680 ? 96 : 112;

    private static int WorkspaceTier(double width, int? previous)
    {
        const double halfBand = 12;
        double narrow = 1040 + (previous is null ? 0 : previous == 0 ? halfBand : -halfBand);
        double wide = 1400 + (previous is null ? 0 : previous < 2 ? halfBand : -halfBand);
        return width < narrow ? 0 : width < wide ? 1 : width < 1680 ? 2 : 3;
    }

    private void UpdateStandardSections()
    {
        if (Vm is not { IsDevelopOpen: true, ShowStandardFinish: true } ||
            !FinishingToneSection.IsEffectivelyVisible || PanelScroll.Viewport.Height <= 0) return;

        // The viewport already excludes the pinned inspector header, scopes, tabs and sync footer.
        static double Occupied(Control control) => control.IsEffectivelyVisible ? control.DesiredSize.Height : 0;
        double remaining = PanelScroll.Viewport.Height - Occupied(StandardContextStrip)
            - Occupied(FinishingToneSection) - Occupied(WhiteBalanceSection);
        bool updating = _updatingSections;
        _updatingSections = true;
        try
        {
            if (!_userToggledColourSection) FinishingColourSection.IsExpanded = remaining >= 100;
            if (!_userToggledCurvesSection) WorkflowCurves.IsExpanded = remaining >= 220;
        }
        finally { _updatingSections = updating; }
    }

    internal static double ClampTimelineDragHeight(double requested, double workspaceHeight) =>
        Math.Clamp(requested, 68, Math.Max(68, Math.Min(220, workspaceHeight - 240)));

    private void OnCompactFilmRailClick(object? sender, RoutedEventArgs e)
    {
        _compactFilmRail = CompactFilmRailButton.IsChecked == true;
        UpdateWorkspaceLayout();
    }

    private void UpdateScopeFold()
    {
        bool fold = _shortWorkspace == true || (WorkflowInspectorBody.IsVisible && PanelTabs.SelectedItem == InfoPage);
        if (fold == _scopeAutoFolded) return;
        if (fold) _scopeBeforeFold = ScopeCollapseBtn.IsChecked == true;
        _scopeAutoFolded = fold;
        ScopeCollapseBtn.IsChecked = !fold && _scopeBeforeFold;
    }

    private void UpdateCalibrationPreviewTools()
    {
        if (Vm is not { } vm) return;
        bool station = vm.IsFilmCalibrationOpen;
        bool compact = station && (Bounds.Width <= 1080 || PreviewToolsScroll.Bounds.Width < 460);
        // A manually widened inspector and film rail can leave only 260 DIP for the entire toolbar.
        bool minimal = station && PreviewToolsScroll.Bounds.Width is > 0 and < 310;
        var observations = minimal ? CalibrationPreviewOverflowTools : PreviewNormalTools;
        WorkspaceControlHost.Transfer(CalibrationNeutral, observations, minimal ? 0 : 1);
        WorkspaceControlHost.Transfer(CalibrationNegative, observations, minimal ? 1 : 2);
        CalibrationToolsDivider.IsVisible = station && !minimal;
        PreviewNormalTools.Classes.Set("station", station);
        CalibrationPreviewOverflowBtn.IsVisible = compact;
        CalibrationMask.IsVisible = station && !compact;
        ViewLogBtn.IsVisible = vm.CanChooseRenderWorkflow && (station ? !compact : vm.IsCinemaDiWorkflow);
        if (station) PreviewToolsScroll.Offset = default;
    }

    private void UpdateWorkspaceLayout()
    {
        double width = Bounds.Width > 0 ? Bounds.Width : Width;
        double height = Bounds.Height > 0 ? Bounds.Height : Height;
        bool cinema = Vm is { IsDevelopOpen: true, IsCinemaDiWorkflow: true };
        bool darkroom = Vm is { IsDevelopOpen: true, IsDarkroomWorkflow: true };
        if (!darkroom || DustToolbar.IsVisible || IsCropPanelOpen || Vm?.IsFilmCalibrationOpen == true)
            CancelContactsTransition();
        UpdateProofingDock();
        _shortWorkspace = height < 650;
        UpdateCalibrationPreviewTools();

        int mode = WorkspaceTier(width, _measuredWorkspaceTier);
        if (Bounds.Width > 0) _measuredWorkspaceTier = mode;
        NavigationBar.Classes.Set("compactNav", mode == 0);
        var workflow = cinema ? RenderWorkflowMode.CinemaDi : darkroom ? RenderWorkflowMode.Darkroom : RenderWorkflowMode.Modern;
        var tool = Vm?.IsFilmCalibrationOpen == true ? ContextToolKind.FilmCalibration : ContextToolKind.None;
        bool console = cinema && tool == ContextToolKind.None;
        // Cinema moves the same curves expander and restores its previous state on exit.
        bool updating = _updatingSections;
        _updatingSections = true;
        try
        {
            _suspension.Sync(Vm, console, darkroom, _contactsOpen, IsCropPanelOpen);
            ConfigureCinema(console, width, height);
        }
        finally { _updatingSections = updating; }
        var key = new WorkspaceLayoutKey(mode, workflow, tool, _contactsOpen, _timelineCollapsed, _compactFilmRail);
        if (!console) UpdateScopeFold();
        ConfigureBench(darkroom && tool == ContextToolKind.None, width);
        UpdateToolHosts(console);
        switch (workflow)
        {
            case RenderWorkflowMode.CinemaDi: ApplyCinemaDiLayout(key); break;
            case RenderWorkflowMode.Darkroom: ApplyDarkroomLayout(key); break;
            default: ApplyStandardLayout(key); break;
        }
    }

    private void ApplyStandardLayout(WorkspaceLayoutKey key) =>
        ApplySharedLayout(key, key.Breakpoint != 0 || key.CompactFilmRail);

    private void ApplyCinemaDiLayout(WorkspaceLayoutKey key) => ApplySharedLayout(key, rail: false);

    private void ApplyDarkroomLayout(WorkspaceLayoutKey key) => ApplySharedLayout(key, rail: false);

    private void ApplySharedLayout(WorkspaceLayoutKey key, bool rail)
    {
        int mode = key.Breakpoint;
        CompactFilmRailButton.IsVisible = key.Workflow == RenderWorkflowMode.Modern && mode == 0;
        CompactFilmRailButton.IsChecked = key.CompactFilmRail;
        FilmRail.IsVisible = rail && (Vm?.HasImage == true || Vm?.IsOnboardingActive == true);
        FilmRailSplitter.IsVisible = rail;
        var columns = WorkspaceGrid.ColumnDefinitions;
        if (_workspaceLayout is { } previous && previous.Breakpoint != mode)
        {
            // Preserve explicit column changes across tiers. MaxWidth never changes the preference.
            if (columns[0].Width.Value > 0 && columns[0].Width.Value != DefaultRail(previous.Breakpoint))
                _railWidth = columns[0].Width.Value;
            if (columns[4].Width.Value != DefaultInspector(previous.Breakpoint))
                _inspectorWidth = columns[4].Width.Value;
        }
        ApplyPaneWidths(mode, rail);
        if (_workspaceLayout == key) return;
        SyncLoupe();
        _workspaceLayout = key;
        Grid.SetRow(InspectorWorkspace, 0);
        Grid.SetColumn(InspectorWorkspace, 4);
        Grid.SetRowSpan(FilmRail, 1);
        Grid.SetRowSpan(FilmRailSplitter, 1);
        InspectorWorkspace.Margin = new Thickness(0);
        InspectorWorkspace.Height = double.NaN;
        PreviewWorkspace.Height = double.NaN;
        FilmRail.Height = double.NaN;
        PreviewWorkspace.VerticalAlignment = VerticalAlignment.Stretch;
        InspectorWorkspace.VerticalAlignment = VerticalAlignment.Stretch;
        FilmRail.VerticalAlignment = VerticalAlignment.Stretch;
        WorkspaceScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        WorkspaceScroll.Offset = default;
    }

    private static int DefaultRail(int tier) => tier switch { 0 or 1 => 112, 2 => 120, _ => 124 };
    private static int DefaultInspector(int tier) => tier switch { 0 or 1 => 320, 2 => 336, _ => 344 };

    private void ApplyPaneWidths(int mode, bool rail)
    {
        var columns = WorkspaceGrid.ColumnDefinitions;
        double width = Bounds.Width > 0 ? Bounds.Width : Width;
        double preview = mode == 0 ? 260 : 400;
        double available = width - preview - (rail ? 12 : 6);
        columns[2].MinWidth = preview;
        columns[0].MinWidth = rail ? 112 : 0;
        columns[0].MaxWidth = rail ? Math.Min(260, available - 308) : 0;
        columns[0].Width = new(rail ? _railWidth ?? DefaultRail(mode) : 0);
        columns[4].MinWidth = 308;
        columns[4].MaxWidth = Math.Min(520, available - Math.Min(columns[0].Width.Value, columns[0].MaxWidth));
        columns[4].Width = new(_inspectorWidth ?? DefaultInspector(mode));
    }

    private void SetupPaneGrips()
    {
        var settings = Settings.Current;
        PaneGrip.Attach(FilmRailSplitter, Dock.Left, () => WorkspaceGrid.ColumnDefinitions[0].ActualWidth, value =>
        {
            settings.FilmRailWidth = value;
            _railWidth = settings.FilmRailWidth;
            ApplyPaneWidths(_workspaceLayout!.Value.Breakpoint, true);
        });
        PaneGrip.Attach(InspectorSplitter, Dock.Right, () => InspectorWorkspace.Bounds.Width, value =>
        {
            settings.InspectorWidth = value;
            _inspectorWidth = settings.InspectorWidth;
            ApplyPaneWidths(_workspaceLayout!.Value.Breakpoint, FilmRailSplitter.IsVisible);
        });
        PaneGrip.Attach(ScopeResizeGrip, Dock.Top, () => ScopePlotHost.Height, value =>
        {
            settings.ScopeResized = value.HasValue;
            settings.ScopeHeight = value is double height
                ? ScopeSizing.Clamp(Math.Max(ScopeSizing.MinHeight, height), InspectorWorkspace.Bounds.Height)
                : ScopeSizing.DefaultHeight;
            ApplyScopeHeight();
        });
        SetupBenchGrips();
        SetupCinemaGrips();
    }
}
