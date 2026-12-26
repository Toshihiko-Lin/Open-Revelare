using OpenRevelare.Gui.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private (int Mode, bool Rail)? _workspaceLayout;
    private bool _compactFilmRail;
    private bool? _diTimelineCollapsedBeforeShort;
    private bool _timelineCollapsed;
    private bool _resizingTimeline;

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

    private void RefreshTimeline()
    {
        if (Vm is not { CurrentFrame: { } frame } vm || !DiTimelineContainer.IsVisible) return;
        int index = vm.Frames.IndexOf(frame);
        var stock = vm.HasPrintLut ? vm.PrintLutNames[vm.PrintLutIndex] : Loc.T("中性");
        string file = _timelineCollapsed ? " · " + System.IO.Path.GetFileNameWithoutExtension(frame.FileName) : "";
        TimelineSummary.Text = $"#{index + 1:00} / {vm.Frames.Count}{file} · {stock}";
        TimelinePrevious.IsEnabled = index > 0;
        TimelineNext.IsEnabled = index + 1 < vm.Frames.Count;
        TimelinePrevious.IsVisible = TimelineNext.IsVisible = _timelineCollapsed;
        TimelineToggle.Content = _timelineCollapsed ? Loc.T("展开时间线 ▴") : Loc.T("收起时间线 ▾");
    }

    private void ConfigureTimeline(bool cinema, bool shortWindow)
    {
        if (_shortWorkspace != shortWindow)
        {
            if (shortWindow) _diTimelineCollapsedBeforeShort = Settings.Current.DiTimelineCollapsed;
            _timelineCollapsed = shortWindow || (_diTimelineCollapsedBeforeShort ?? Settings.Current.DiTimelineCollapsed);
            if (!shortWindow) _diTimelineCollapsedBeforeShort = null;
        }
        DiTimelineContainer.IsVisible = cinema;
        DiTimelineList.IsVisible = DiTimelineSplitter.IsVisible = cinema && !_timelineCollapsed;
        var row = PreviewWorkspace.RowDefinitions[5];
        row.MinHeight = cinema ? _timelineCollapsed ? 28 : 80 : 0;
        row.MaxHeight = cinema ? _timelineCollapsed ? 28 : 160 : 0;
        if (!_resizingTimeline) row.Height = new GridLength(cinema ? _timelineCollapsed ? 28 : Settings.Current.DiTimelineHeight : 0);
        RefreshTimeline();
    }

    private void FinishTimelineResize()
    {
        if (!_resizingTimeline) return;
        _resizingTimeline = false;
        Settings.Current.DiTimelineHeight = PreviewWorkspace.RowDefinitions[5].ActualHeight;
        Settings.Save();
    }
    private bool? _shortWorkspace;
    private bool _analysisBeforeShort = true;

    private void OnCompactFilmRailClick(object? sender, RoutedEventArgs e)
    {
        _compactFilmRail = CompactFilmRailButton.IsChecked == true;
        UpdateWorkspaceLayout();
    }

    private void UpdateWorkspaceLayout()
    {
        double width = Bounds.Width > 0 ? Bounds.Width : Width;
        bool shortWindow = (Bounds.Height > 0 ? Bounds.Height : Height) < 650;
        bool cinema = Vm is { IsDevelopOpen: true, IsCinemaDiWorkflow: true };
        bool darkroom = Vm is { IsDevelopOpen: true, IsDarkroomWorkflow: true };
        DarkroomCarrierBar.IsVisible = darkroom;
        ConfigureTimeline(cinema, shortWindow);
        if (_shortWorkspace != shortWindow)
        {
            if (shortWindow)
            {
                _analysisBeforeShort = ScopeCollapseBtn.IsChecked == true;
                ScopeCollapseBtn.IsChecked = false;
            }
            else if (_shortWorkspace == true)
                ScopeCollapseBtn.IsChecked = _analysisBeforeShort;
            _shortWorkspace = shortWindow;
        }
        int mode = width < 1000 ? 0 : width < 1240 ? 1 : 2;
        bool rail = !cinema && !darkroom && (mode != 0 || _compactFilmRail);
        CompactFilmRailButton.IsVisible = !cinema && !darkroom && mode == 0;
        CompactFilmRailButton.IsChecked = _compactFilmRail;
        FilmRail.IsVisible = rail && (Vm?.HasImage == true || Vm?.IsOnboardingActive == true);
        FilmRailSplitter.IsVisible = rail;
        if (_workspaceLayout == (mode, rail)) return;
        int? previousMode = _workspaceLayout?.Mode;
        _workspaceLayout = (mode, rail);
        double inspectorWidth = WorkspaceGrid.ColumnDefinitions[4].ActualWidth;
        WorkspaceGrid.ColumnDefinitions = new ColumnDefinitions(mode switch
        {
            2 when !rail => "0,0,*,Auto,368",
            1 when !rail => "0,0,*,Auto,332",
            2 => "132,Auto,*,Auto,368",
            1 => "118,Auto,*,Auto,332",
            _ when rail => "118,Auto,*,Auto,316",
            _ => "0,0,*,Auto,316",
        });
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
