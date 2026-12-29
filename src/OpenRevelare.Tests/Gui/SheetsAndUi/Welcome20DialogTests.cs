using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class Welcome20DialogTests
{
    [AvaloniaFact]
    public void Only_the_current_step_keeps_its_fill_and_underline_when_hovered_or_revisited()
    {
        var dialog = new Welcome20Dialog();
        dialog.Show();
        try
        {
            foreach (int page in new[] { 0, 1, 2, 3, 0 })
            {
                dialog.GoToPage(page);
                for (int i = 0; i < Welcome20Dialog.TotalPages; i++)
                {
                    var button = dialog.FindControl<Button>($"StepBtn{i}")!;
                    dialog.MouseMove(button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), dialog)!.Value);
                    var presenter = button.Presenter!;
                    Assert.Equal(new Thickness(0, 0, 0, 2), presenter.BorderThickness);
                    var fill = Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Background);
                    var border = Assert.IsAssignableFrom<ISolidColorBrush>(presenter.BorderBrush);
                    Assert.Equal(i == page, fill.Color.A > 0);
                    Assert.Equal(i == page, border.Color.A > 0);
                }
            }
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void Startup_preserves_remember_and_switches_actions_on_the_last_page()
    {
        var dialog = new Welcome20Dialog();
        Assert.True(dialog.RememberChoice);
        Assert.True(dialog.Remember.IsVisible);
        for (int page = 0; page < 4; page++)
        {
            Assert.Equal(page, dialog.CurrentPage);
            for (int i = 0; i < 4; i++)
                Assert.Equal(i == page, dialog.FindControl<Control>($"Page{i}")!.IsVisible);
            Assert.Equal(page > 0, dialog.PrevBtn.IsVisible);
            Assert.Equal(page < 3, dialog.NextBtn.IsVisible);
            Assert.Equal(page < 3, dialog.NextBtn.IsDefault);
            Assert.Equal(page < 3, dialog.SkipBtn.IsVisible);
            Assert.Equal(page == 3, dialog.GuideBtn.IsVisible);
            Assert.Equal(page == 3, dialog.StartBtn.IsVisible);
            Assert.Equal(page == 3, dialog.StartBtn.IsDefault);
            dialog.NextPage();
        }
        Assert.Equal(3, dialog.CurrentPage);
    }

    [AvaloniaFact]
    public void Menu_reopen_hides_remember_and_supports_direct_and_keyboard_navigation()
    {
        var dialog = new Welcome20Dialog(initialPage: 99, showRememberOption: false);
        Assert.False(dialog.Remember.IsVisible);
        Assert.Equal(3, dialog.CurrentPage);
        foreach (int page in new[] { 2, 0, 3, 1 })
        {
            var step = dialog.FindControl<Button>($"StepBtn{page}")!;
            step.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(page, dialog.CurrentPage);
            Assert.Contains("active", step.Classes);
        }
        dialog.PreviousPage();
        dialog.PreviousPage();
        Assert.Equal(0, dialog.CurrentPage);
        foreach (var key in new[] { Key.Right, Key.PageDown, Key.PageUp, Key.Left })
        {
            var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key };
            dialog.RaiseEvent(args);
            Assert.True(args.Handled);
        }
        Assert.Equal(0, dialog.CurrentPage);
    }
}
