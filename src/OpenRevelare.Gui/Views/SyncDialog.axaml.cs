using Avalonia.Controls;
using Avalonia.Interactivity;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.Views;

/// <summary>Modal field-group picker for broadcasts. Binds to a shared <see cref="SyncOptions"/>.</summary>
public partial class SyncDialog : Window
{
    public SyncDialog() => InitializeComponent();

    public SyncDialog(SyncOptions options, bool hasDiPreLutControls = false, bool darkroom = false) : this()
    {
        DataContext = options;
        WorkflowName.Text = darkroom ? Loc.T("相纸放印") : hasDiPreLutControls ? Loc.T("电影 DI") : Loc.T("标准");
        DiOptions.IsVisible = hasDiPreLutControls;
        ModernOptions.IsVisible = !hasDiPreLutControls && !darkroom;
        DarkroomOptions.IsVisible = darkroom;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
