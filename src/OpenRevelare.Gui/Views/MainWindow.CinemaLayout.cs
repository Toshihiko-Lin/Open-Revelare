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
                _scopeBeforeCinema = ScopeCollapseBtn.IsChecked == true;
                _curvesBeforeCinema = WorkflowCurves.IsExpanded;
            }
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
        bool ribbon = width < 1040 || settings.DiGraphCollapsed;
        bool two = width < 960;
        DiGraphSplitter.IsVisible = active && !ribbon;
        DiTimelineSplitter.IsVisible = DiTimelineList.IsVisible = active && !_timelineCollapsed;
        DiConsoleSplitter.IsVisible = DiLeftSplitter.IsVisible = active;
        DiRightSplitter.IsVisible = active && !two;
        if (!DiTimelineList.IsVisible) _lastTimelineFrame = null;
        if (_diDrag is { } drag && !drag.Grip.IsVisible) drag.Pointer.Capture(null);
        var rows = CinemaWorkspace.RowDefinitions;
        var cols = CinemaWorkspace.ColumnDefinitions;
        cols[1].Width = new(DiGraphSplitter.IsVisible ? 6 : 0);
        cols[2].Width = new(DiGraphSplitter.IsVisible ? settings.DiGraphWidth : 0);
        bool shallow = height < 650;
        rows[0].Height = new(active && ribbon ? shallow ? 40 : 70 : 0);
        bool inline = shallow && ribbon;
        Grid.SetColumn(GraphHeader, inline ? 1 : 0);
        Grid.SetRow(GraphHeader, inline ? 1 : 0);
        Grid.SetColumnSpan(GraphHeader, inline ? 1 : 2);
        Grid.SetColumnSpan(GraphNetwork, inline ? 1 : 2);
        rows[2].Height = new(DiTimelineSplitter.IsVisible ? 6 : 0);
        rows[4].Height = new(active ? 6 : 0);
        if (!active)
        {
            rows[3].Height = rows[5].Height = new(0);
            return;
        }

        // Reserve shell, preview toolbar and handles before assigning the two lower rows.
        double budget = height - 70 - 32 - rows[0].Height.Value - rows[2].Height.Value - 6;
        double timeline = _timelineCollapsed ? 28 : ClampTimelineDragHeight(TimelineHeight(width, settings), budget - 220);
        rows[3].Height = new(timeline);
        double preferredHeight = width < 1040 && settings.DiConsoleHeight == 256 ? 242 : settings.DiConsoleHeight;
        double room = Math.Max(1, budget - timeline - 240);
        // On very short screens scale only the instruments. The viewer stays at device scale.
        double scale = shallow ? Math.Min(1, room / 220) : 1;
        ConsoleScale.LayoutTransform = scale < 1 ? new Avalonia.Media.ScaleTransform(scale, scale) : null;
        rows[5].Height = new(Math.Clamp(preferredHeight, 220 * scale, Math.Max(220 * scale, room)));
        TimelineToggle.IsEnabled = height >= 650;
        RefreshTimeline();
        SetGraphLayout(ribbon, width);
        GraphTitle.IsVisible = !inline && (ribbon || settings.DiGraphWidth >= 310);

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
        if (grip == DarkroomBenchSplitter) s.DarkroomBenchWidth = value ?? 388;
        else if (grip == DiTimelineSplitter)
        {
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
