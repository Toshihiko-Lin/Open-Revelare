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
    private bool _compactFilmRail;
    private double? _railWidth, _inspectorWidth;
    private bool _timelineCollapsed, _compactTimelineExpanded;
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
        _compactTimelineExpanded = _timelineCollapsed;
        Settings.Current.DiTimelineCollapsed = !_timelineCollapsed;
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
        var stock = vm.HasPrintLut ? vm.PrintLutNames[vm.PrintLutIndex] : Loc.T("中性");
        TimelineSummary.Text = frame == null ? "" : $"{System.IO.Path.GetFileNameWithoutExtension(frame.FileName)} · {stock}";
        if (DiTimelineList.IsVisible && frame != null && frame != _lastTimelineFrame)
        {
            _lastTimelineFrame = frame;
            DiTimelineList.ScrollIntoView(frame);
        }
    }

    internal static double TimelineHeight(double width, Settings.Model settings) =>
        settings.DiTimelineResized || settings.DiTimelineHeight != 108 ? settings.DiTimelineHeight :
        width < 1200 ? 96 : width < 1400 ? 112 : 124;

    internal static double ClampTimelineDragHeight(double requested, double workspaceHeight) =>
        Math.Clamp(requested, 76, Math.Max(76, Math.Min(160, workspaceHeight - 240)));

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

        int mode = width < 1040 ? 0 : width < 1400 ? 1 : 2;
        NavigationBar.Classes.Set("compactNav", mode == 0);
        var workflow = cinema ? RenderWorkflowMode.CinemaDi : darkroom ? RenderWorkflowMode.Darkroom : RenderWorkflowMode.Modern;
        var tool = DustToolbar.IsVisible ? ContextToolKind.Dust : IsCropPanelOpen ? ContextToolKind.Crop :
            Vm?.IsFilmCalibrationOpen == true ? ContextToolKind.FilmCalibration : ContextToolKind.None;
        bool console = cinema && tool == ContextToolKind.None;
        // Cinema moves the same curves expander and restores its previous state on exit.
        bool updating = _updatingSections;
        _updatingSections = true;
        try
        {
            ConfigureCinema(console, width, height);
            if (Vm is { IsDevelopOpen: true, ShowStandardFinish: true })
            {
                if (!_userToggledColourSection) FinishingColourSection.IsExpanded = height >= 760;
                if (!_userToggledCurvesSection) WorkflowCurves.IsExpanded = height >= 860;
            }
        }
        finally { _updatingSections = updating; }
        var key = new WorkspaceLayoutKey(mode, workflow, tool, _contactsOpen, _timelineCollapsed, _compactFilmRail);
        if (!console) UpdateScopeFold();
        ConfigureBench(darkroom && tool == ContextToolKind.None, width);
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
        if (_workspaceLayout == key) return;
        SyncLoupe();
        int? previousMode = _workspaceLayout?.Breakpoint;
        _workspaceLayout = key;

        // Keep splitter sizes across context changes.
        if (previousMode == mode && (WorkspaceGrid.ColumnDefinitions[0].MaxWidth > 0) == rail) return;
        static int DefaultRail(int tier) => tier == 2 ? 124 : 116;
        static int DefaultInspector(int tier) => tier switch { 0 => 336, 1 => 328, _ => 344 };

        // GridSplitter writes pixel widths. Remember only overrides, never a hidden rail or a tier default.
        var columns = WorkspaceGrid.ColumnDefinitions;
        if (previousMode is int previous)
        {
            if (columns[0].MaxWidth > 0 && columns[0].Width.Value != (_railWidth ?? DefaultRail(previous)))
                _railWidth = columns[0].Width.Value;
            if (columns[4].Width.Value != (_inspectorWidth ?? DefaultInspector(previous)))
                _inspectorWidth = columns[4].Width.Value;
        }
        WorkspaceGrid.ColumnDefinitions = new ColumnDefinitions(rail ? "Auto,Auto,*,Auto,Auto" : "0,0,*,Auto,Auto");
        if (rail) WorkspaceGrid.ColumnDefinitions[0].Width = new(_railWidth ?? DefaultRail(mode));
        WorkspaceGrid.ColumnDefinitions[4].Width = new(_inspectorWidth ?? DefaultInspector(mode));
        WorkspaceGrid.RowDefinitions = new RowDefinitions("*,Auto");
        WorkspaceGrid.ColumnDefinitions[0].MinWidth = rail ? 112 : 0;
        WorkspaceGrid.ColumnDefinitions[0].MaxWidth = rail ? 220 : 0;
        WorkspaceGrid.ColumnDefinitions[2].MinWidth = mode == 0 ? 260 : 400;
        WorkspaceGrid.ColumnDefinitions[4].MinWidth = mode == 2 ? 336 : 308;
        WorkspaceGrid.ColumnDefinitions[4].MaxWidth = mode == 2 ? 480 : 390;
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
}
