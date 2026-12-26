using Avalonia.Controls;
using Avalonia.Interactivity;

namespace OpenRevelare.Gui.Views;

public partial class Welcome20Dialog : Window
{
    public Welcome20Dialog() => InitializeComponent();
    internal bool RememberChoice => Remember.IsChecked == true;
    private void OnStart(object? sender, RoutedEventArgs e) => Close(false);
    private void OnGuide(object? sender, RoutedEventArgs e) => Close(true);
}
