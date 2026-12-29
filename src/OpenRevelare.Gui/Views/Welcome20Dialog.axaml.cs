using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Views;

public partial class Welcome20Dialog : Window
{
    internal const int TotalPages = 4;
    internal int CurrentPage { get; private set; }
    internal bool RememberChoice => Remember.IsChecked == true;
    private readonly Control[] _pages;
    private readonly Button[] _steps;

    public Welcome20Dialog() : this(0) { }

    public Welcome20Dialog(int initialPage = 0, bool showRememberOption = true)
    {
        InitializeComponent();
        _pages = [Page0, Page1, Page2, Page3];
        _steps = [StepBtn0, StepBtn1, StepBtn2, StepBtn3];
        foreach (var step in _steps)
            step.Click += (_, _) => GoToPage(Array.IndexOf(_steps, step));
        Remember.IsVisible = showRememberOption;
        GoToPage(initialPage);
        AddHandler(KeyDownEvent, OnNavigationKey, RoutingStrategies.Tunnel);
    }

    internal static async Task ShowFromMenuAsync(Window owner, MainViewModel? vm)
    {
        var welcome = new Welcome20Dialog(showRememberOption: false);
        if (await welcome.ShowDialog<bool>(owner))
            vm?.StartOnboardingTour(remember: false);
    }

    internal void GoToPage(int index)
    {
        CurrentPage = Math.Clamp(index, 0, TotalPages - 1);
        for (int i = 0; i < TotalPages; i++)
        {
            _pages[i].IsVisible = i == CurrentPage;
            _steps[i].Classes.Set("active", i == CurrentPage);
        }
        PageScroller.Offset = Vector.Zero;
        bool last = CurrentPage == TotalPages - 1;
        PrevBtn.IsVisible = CurrentPage > 0;
        SkipBtn.IsVisible = NextBtn.IsVisible = NextBtn.IsDefault = !last;
        GuideBtn.IsVisible = StartBtn.IsVisible = StartBtn.IsDefault = last;
    }

    internal void NextPage() => GoToPage(CurrentPage + 1);
    internal void PreviousPage() => GoToPage(CurrentPage - 1);

    private void OnNavigationKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Right or Key.PageDown when CurrentPage < TotalPages - 1:
                NextPage();
                break;
            case Key.Left or Key.PageUp when CurrentPage > 0:
                PreviousPage();
                break;
            case Key.Escape:
                Close(false);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnPrevious(object? sender, RoutedEventArgs e) => PreviousPage();
    private void OnNext(object? sender, RoutedEventArgs e) => NextPage();
    private void OnStart(object? sender, RoutedEventArgs e) => Close(false);
    private void OnGuide(object? sender, RoutedEventArgs e) => Close(true);
}
