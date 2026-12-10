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
        bool rail = mode != 0 || _compactFilmRail;
        CompactFilmRailButton.IsVisible = mode == 0;
        CompactFilmRailButton.IsChecked = _compactFilmRail;
        FilmRail.IsVisible = rail && Vm?.HasImage == true;
        FilmRailSplitter.IsVisible = rail;
        if (_workspaceLayout == (mode, rail)) return;
        _workspaceLayout = (mode, rail);
        WorkspaceGrid.ColumnDefinitions = new ColumnDefinitions(mode switch
        {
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
