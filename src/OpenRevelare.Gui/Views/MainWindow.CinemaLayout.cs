using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private bool _scopeBeforeCinema, _curvesBeforeCinema;
    private (Border Grip, IPointer Pointer, Point Origin, double Size)? _diDrag;

    private double _cinemaNoticeHeight;

    private void OnCinemaViewportResized(object? sender, SizeChangedEventArgs e)
    {
        // Native presenters dock notices above the viewer. Floating notices use no row height.
        if (PreviewWorkspace.RowDefinitions[1].ActualHeight != _cinemaNoticeHeight) UpdateWorkspaceLayout();
    }

    private void OnCinemaFocusChanged(object? sender, RoutedEventArgs e) => UpdateWorkspaceLayout();

    private void ConfigureCinema(bool active, double width, double height)
    {
        bool switching = GradingConsole.IsVisible != active;
        GradingConsole.IsVisible = SerialGraph.IsVisible = DiTimelineContainer.IsVisible = active;
        InspectorWorkspace.IsVisible = !active && Vm?.IsLibraryMode != true;
        InspectorSplitter.IsVisible = !active;
        ConsoleScale.IsVisible = active;
        Grid.SetColumn(CinemaWorkspace, active ? 0 : 2);
        Grid.SetColumnSpan(CinemaWorkspace, active ? 5 : 1);
        if (switching)
        {
            if (active)
            {
                PreviewViewport.SizeChanged += OnCinemaViewportResized;
                _scopeBeforeCinema = ScopeCollapseBtn.IsChecked == true;
                _curvesBeforeCinema = WorkflowCurves.IsExpanded;
            }
            else PreviewViewport.SizeChanged -= OnCinemaViewportResized;
            ScopeCollapseBtn.IsChecked = active || _scopeBeforeCinema;
            ScopeCollapseBtn.IsVisible = !active;
            WorkspaceControlHost.Transfer(ScopeHeader, active ? CinemaScopes : ScopeStack, active ? 1 : 0);
            WorkspaceControlHost.Transfer(ScopeBezel, active ? CinemaScopes : ScopeStack, active ? 2 : 1);
            WorkspaceControlHost.Transfer(WorkflowCurves, active ? DiCurvesHost : StandardCurvesHost);
            WorkflowCurves.Classes.Set("cinemaCurve", active);
            WorkflowCurves.IsExpanded = active || _curvesBeforeCinema;
            Curves.SetCinemaLayout(active);
            WorkspaceControlHost.Transfer(DiTimelineContainer, active ? CinemaWorkspace : PreviewWorkspace);
            Grid.SetRow(DiTimelineContainer, active ? 3 : 4);
            Grid.SetColumnSpan(DiTimelineContainer, active ? 3 : 1);
            ApplyScopeHeight();
        }

        var settings = Settings.Current;
        bool focus = active && CinemaFocusViewerBtn.IsChecked == true;
        bool ribbon = width < 1040 || settings.DiGraphCollapsed || focus;
        bool two = width < 960;
        double ribbonHeight = active && ribbon ? 46 : 0;
        double consoleGrip = active && !focus ? 6 : 0;
        double workspaceHeight = height - ((Border)NavigationBar.Parent!).Height - StatusBar.Height;
        _cinemaNoticeHeight = PreviewWorkspace.RowDefinitions[1].ActualHeight;
        double budget = workspaceHeight - PreviewToolbar.Height - ribbonHeight - consoleGrip - _cinemaNoticeHeight;
        const double collapsedTimeline = 28;
        double preferredHeight = focus ? Math.Clamp(Math.Floor(budget - collapsedTimeline - height / 2), 170, 190) :
            width < 1040 && settings.DiConsoleHeight == 256 ? 242 : settings.DiConsoleHeight;
        const double timelineGrip = 6;
        double expanded = TimelineHeight(width, settings);
        double remaining = budget - preferredHeight - timelineGrip;
        bool fits = remaining - expanded >= 256;
        if (active && !focus && fits) _compactTimelineExpanded = false;
        bool canExpand = !focus && budget - timelineGrip >= 240 + 220 + 76;
        _timelineCollapsed = !canExpand || settings.DiTimelineCollapsed || (!fits && !_compactTimelineExpanded);
        DiGraphSplitter.IsVisible = active && !ribbon;
        DiTimelineSplitter.IsVisible = DiTimelineList.IsVisible = active && !_timelineCollapsed;
        DiConsoleSplitter.IsVisible = active && !focus;
        DiLeftSplitter.IsVisible = active;
        DiRightSplitter.IsVisible = active && !two;
        if (!DiTimelineList.IsVisible) _lastTimelineFrame = null;
        if (_diDrag is { } drag && !drag.Grip.IsVisible) drag.Pointer.Capture(null);
        var rows = CinemaWorkspace.RowDefinitions;
        var cols = CinemaWorkspace.ColumnDefinitions;
        cols[1].Width = new(DiGraphSplitter.IsVisible ? 6 : 0);
        cols[2].Width = new(DiGraphSplitter.IsVisible ? settings.DiGraphWidth : 0);
        rows[0].Height = new(ribbonHeight);
        Grid.SetRow(GraphTitle, ribbon ? 1 : 0);
        Grid.SetColumn(GraphHeader, ribbon ? 2 : 1);
        Grid.SetRow(GraphHeader, ribbon ? 1 : 0);
        Grid.SetColumnSpan(GraphHeader, ribbon ? 1 : 2);
        Grid.SetColumn(GraphNetwork, ribbon ? 1 : 0);
        Grid.SetColumnSpan(GraphNetwork, ribbon ? 1 : 3);
        rows[2].Height = new(DiTimelineSplitter.IsVisible ? timelineGrip : 0);
        rows[4].Height = new(consoleGrip);
        if (!active)
        {
            rows[3].Height = rows[5].Height = new(0);
            return;
        }

        // A manual expansion can borrow space from the console, down to its normal minimum.
        budget -= rows[2].Height.Value;
        double timeline = _timelineCollapsed ? collapsedTimeline : ClampTimelineDragHeight(expanded, budget - 220);
        rows[3].Height = new(timeline);
        double room = Math.Max(1, budget - timeline - 240);
        double consoleHeight = Math.Min(preferredHeight, room);
        // Focus hides the two grade sliders so the faders and step buttons stay at device scale.
        double scale = Math.Min(1, consoleHeight / (focus ? 170 : 220));
        ConsoleScale.LayoutTransform = scale < 1 ? new Avalonia.Media.ScaleTransform(scale, scale) : null;
        rows[5].Height = new(consoleHeight);
        TimelineToggle.IsEnabled = canExpand;
        RefreshTimeline();
        SetGraphLayout(ribbon, width);
        // The old two-row ribbon placed the Log tap above the wire. Keep it inside the single strip.
        if (ribbon) LogProbe.Margin = new Thickness(-52, 22, 0, 0);
        FoldGraph.IsVisible = !focus && width >= 1040;
        GraphTitle.IsVisible = ribbon ? width >= 960 : settings.DiGraphWidth >= 310;

        var deck = GradingConsole.ColumnDefinitions;
        double available = width - (two ? 6 : 12) - 340;
        double preferredLeft = !two && width < 1040 && settings.DiConsoleLeftWidth == 380 ? 314 : settings.DiConsoleLeftWidth;
        double left = Math.Min(preferredLeft, Math.Max(314, available - (two ? 0 : 290)));
        double preferredRight = width < 1040 && settings.DiConsoleRightWidth == 368 ? 290 : settings.DiConsoleRightWidth;
        double right = Math.Min(preferredRight, Math.Max(290, available - left));
        deck[0].Width = new(left / scale);
        deck[3].Width = new(two ? 0 : 6);
        deck[4].Width = new(two ? 0 : right / scale);
        Grid.SetColumn(CinemaScopes, two ? 2 : 4);
        CinemaScopes.Margin = new Thickness(6, two ? 28 : 0, 6, 0);
        ScopesTab.IsVisible = two;
        if (!two && ScopesTab.IsChecked == true) StockTab.IsChecked = true;
        UpdateDeckVisibility();
    }

    private void OnGraphFold(object? sender, RoutedEventArgs e)
    {
        Settings.Current.DiGraphCollapsed = !Settings.Current.DiGraphCollapsed;
        Settings.Save();
        UpdateWorkspaceLayout();
    }

    private bool IsHorizontalGrip(Border grip) => grip == DiConsoleSplitter || grip == DiTimelineSplitter;
    private double GripSize(Border grip) => grip == DarkroomBenchSplitter ? DarkroomBench.Bounds.Width :
        grip == DiGraphSplitter ? SerialGraph.Bounds.Width :
        grip == DiConsoleSplitter ? GradingConsole.Bounds.Height : grip == DiTimelineSplitter ? DiTimelineContainer.Bounds.Height :
        GradingConsole.ColumnDefinitions[grip == DiLeftSplitter ? 0 : 4].ActualWidth;

    private void ResizeCinema(Border grip, double? value)
    {
        var s = Settings.Current;
        if (grip == DarkroomBenchSplitter)
        {
            _benchResized = value.HasValue;
            s.DarkroomBenchWidth = value ?? 388;
        }
        else if (grip == DiTimelineSplitter)
        {
            _compactTimelineExpanded = value.HasValue;
            s.DiTimelineResized = value.HasValue;
            s.DiTimelineHeight = value ?? 108;
        }
        else if (grip == DiGraphSplitter) s.DiGraphWidth = value ?? 320;
        else if (grip == DiLeftSplitter) s.DiConsoleLeftWidth = value ?? 380;
        else if (grip == DiRightSplitter) s.DiConsoleRightWidth = value ?? 368;
        else s.DiConsoleHeight = value ?? 256;
        UpdateWorkspaceLayout();
        if (_diDrag == null) Settings.Save();
    }

    private void OnDiGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border grip || !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2) ResizeCinema(grip, null);
        else
        {
            _diDrag = (grip, e.Pointer, e.GetPosition(this), GripSize(grip));
            e.Pointer.Capture(grip);
        }
        e.Handled = true;
    }

    private void OnDiGripMoved(object? sender, PointerEventArgs e)
    {
        if (_diDrag is not { } d || e.Pointer != d.Pointer) return;
        Vector delta = e.GetPosition(this) - d.Origin;
        ResizeCinema(d.Grip, d.Size + (IsHorizontalGrip(d.Grip) ? -delta.Y : d.Grip == DiLeftSplitter || d.Grip == DarkroomBenchSplitter ? delta.X : -delta.X));
        e.Handled = true;
    }

    private void OnDiGripReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_diDrag?.Pointer == e.Pointer) e.Pointer.Capture(null);
    }

    private void OnDiGripLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_diDrag?.Pointer != e.Pointer) return;
        _diDrag = null;
        Settings.Save();
    }

    private void OnDiGripKey(object? sender, KeyEventArgs e)
    {
        if (sender is not Border grip) return;
        if (e.Key == Key.Enter) ResizeCinema(grip, null);
        else
        {
            if (IsHorizontalGrip(grip) ? e.Key is not (Key.Up or Key.Down) : e.Key is not (Key.Left or Key.Right)) return;
            double delta = e.Key is Key.Up or Key.Left ? -8 : 8;
            ResizeCinema(grip, GripSize(grip) + (grip == DiLeftSplitter || grip == DarkroomBenchSplitter ? delta : -delta));
        }
        e.Handled = true;
    }
}
