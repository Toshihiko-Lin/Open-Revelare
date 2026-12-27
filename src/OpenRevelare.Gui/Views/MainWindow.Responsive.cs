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
    private bool? _diTimelineCollapsedBeforeShort;
    private bool _timelineCollapsed;
    private const int TimelineRowIndex = 4;
    private (IPointer Pointer, double StartY, double StartHeight)? _timelineResizeDrag;
    private double? _timelineDragHeight;

    private void OnTimelineToggle(object? sender, RoutedEventArgs e)
    {
        _timelineCollapsed = !_timelineCollapsed;
        Settings.Current.DiTimelineCollapsed = _timelineCollapsed;
        if (_shortWorkspace == true) _diTimelineCollapsedBeforeShort = _timelineCollapsed;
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

    private void ConfigureTimeline(bool cinema, bool shortWindow, double width)
    {
        if (_shortWorkspace != shortWindow)
        {
            if (shortWindow) _diTimelineCollapsedBeforeShort = Settings.Current.DiTimelineCollapsed;
            _timelineCollapsed = shortWindow || (_diTimelineCollapsedBeforeShort ?? Settings.Current.DiTimelineCollapsed);
            if (!shortWindow) _diTimelineCollapsedBeforeShort = null;
        }
        DiTimelineContainer.IsVisible = cinema;
        DiTimelineList.IsVisible = DiTimelineSplitter.IsVisible = cinema && !_timelineCollapsed;
        if (!DiTimelineList.IsVisible) _lastTimelineFrame = null;
        if (!DiTimelineList.IsVisible && _timelineResizeDrag is { } drag)
            drag.Pointer.Capture(null);
        var row = PreviewWorkspace.RowDefinitions[TimelineRowIndex];
        row.MinHeight = cinema ? _timelineCollapsed ? 28 : 80 : 0;
        row.MaxHeight = cinema ? _timelineCollapsed ? 28 : 160 : 0;
        if (_timelineResizeDrag == null)
        {
            double workspaceHeight = PreviewWorkspace.Bounds.Height;
            double height = !cinema ? 0 : _timelineCollapsed ? 28 :
                ClampTimelineDragHeight(TimelineHeight(width, Settings.Current), workspaceHeight > 0 ? workspaceHeight : Height);
            row.Height = new GridLength(height);
        }
        RefreshTimeline();
    }

    internal static double ClampTimelineDragHeight(double requested, double workspaceHeight) =>
        Math.Clamp(requested, 80, Math.Max(80, Math.Min(160, workspaceHeight - 240)));

    private void OnTimelineResizePressed(object? sender, PointerPressedEventArgs e)
    {
        if (_timelineResizeDrag != null || !DiTimelineList.IsVisible ||
            !e.GetCurrentPoint(DiTimelineSplitter).Properties.IsLeftButtonPressed) return;

        if (e.ClickCount >= 2)
        {
            Settings.Current.DiTimelineResized = false;
            Settings.Current.DiTimelineHeight = 108;
            Settings.Save();
            _timelineDragHeight = null;
            UpdateWorkspaceLayout();
        }
        else
        {
            _timelineResizeDrag = (e.Pointer, e.GetPosition(this).Y, PreviewWorkspace.RowDefinitions[TimelineRowIndex].ActualHeight);
            e.Pointer.Capture(DiTimelineSplitter);
        }
        e.Handled = true;
    }

    private void OnTimelineResizeMoved(object? sender, PointerEventArgs e)
    {
        if (_timelineResizeDrag is not { } drag || e.Pointer != drag.Pointer) return;
        double target = drag.StartHeight - (e.GetPosition(this).Y - drag.StartY);
        double height = ClampTimelineDragHeight(target, PreviewWorkspace.Bounds.Height);
        _timelineDragHeight = height;
        PreviewWorkspace.RowDefinitions[TimelineRowIndex].Height = new GridLength(height);
        e.Handled = true;
    }

    private void OnTimelineResizeReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || !EndTimelineResize(e.Pointer)) return;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void OnTimelineResizeCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        => EndTimelineResize(e.Pointer);

    private bool EndTimelineResize(IPointer pointer)
    {
        if (_timelineResizeDrag is not { } drag || pointer != drag.Pointer) return false;
        _timelineResizeDrag = null;
        if (_timelineDragHeight is { } height && Math.Abs(height - drag.StartHeight) >= 0.5)
        {
            Settings.Current.DiTimelineResized = true;
            Settings.Current.DiTimelineHeight = height;
            Settings.Save();
        }
        _timelineDragHeight = null;
        return true;
    }

    private bool? _shortWorkspace;
    private bool _scopeAutoFolded;
    private bool _scopeBeforeFold = true;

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
        bool shortWindow = (Bounds.Height > 0 ? Bounds.Height : Height) < 650;
        bool cinema = Vm is { IsDevelopOpen: true, IsCinemaDiWorkflow: true };
        bool darkroom = Vm is { IsDevelopOpen: true, IsDarkroomWorkflow: true };
        UpdateProofingDock();
        ConfigureTimeline(cinema, shortWindow, width);
        _shortWorkspace = shortWindow;
        UpdateScopeFold();
        int mode = width < 1040 ? 0 : width < 1400 ? 1 : 2;
        NavigationBar.Classes.Set("compactNav", mode == 0);
        var workflow = cinema ? RenderWorkflowMode.CinemaDi : darkroom ? RenderWorkflowMode.Darkroom : RenderWorkflowMode.Modern;
        var tool = DustToolbar.IsVisible ? ContextToolKind.Dust : IsCropPanelOpen ? ContextToolKind.Crop :
            Vm?.IsFilmCalibrationOpen == true ? ContextToolKind.FilmCalibration : ContextToolKind.None;
        var key = new WorkspaceLayoutKey(mode, workflow, tool, _contactsOpen, _timelineCollapsed, _compactFilmRail);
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
        WorkspaceControlHost.Transfer(PreviewViewport, PreviewWorkspace, 2);
        WorkspaceControlHost.Transfer(ScopeBezel, ScopeStack, 1);
        // Keep splitter sizes across context changes.
        if (previousMode == mode && (WorkspaceGrid.ColumnDefinitions[0].MaxWidth > 0) == rail) return;
        double inspectorWidth = WorkspaceGrid.ColumnDefinitions[4].ActualWidth;
        string railColumns = !rail ? "0,0" : mode == 2 ? "144,Auto" : "132,Auto";
        WorkspaceGrid.ColumnDefinitions = new ColumnDefinitions($"{railColumns},*,Auto,{(mode == 2 ? 360 : 348)}");
        WorkspaceGrid.RowDefinitions = new RowDefinitions("*,Auto");
        WorkspaceGrid.ColumnDefinitions[0].MinWidth = rail ? 112 : 0;
        WorkspaceGrid.ColumnDefinitions[0].MaxWidth = rail ? 220 : 0;
        WorkspaceGrid.ColumnDefinitions[2].MinWidth = mode == 0 ? 260 : 400;
        WorkspaceGrid.ColumnDefinitions[4].MinWidth = mode == 2 ? 336 : 308;
        WorkspaceGrid.ColumnDefinitions[4].MaxWidth = mode == 2 ? 480 : 390;
        if (inspectorWidth > 0 && mode == previousMode)
            WorkspaceGrid.ColumnDefinitions[4].Width = new GridLength(inspectorWidth);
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
