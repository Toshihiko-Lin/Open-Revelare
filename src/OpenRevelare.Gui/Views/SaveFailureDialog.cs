using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Views;

public enum SaveFailureChoice { Cancel, Retry, Recovery, Discard }

internal sealed class SaveFailureDialog : Window
{
    public SaveFailureDialog(string detail, bool allowDiscard = true)
    {
        Classes.Add("dialog");
        Title = Loc.T("工程尚未保存");
        Width = 580; MinWidth = 360; MinHeight = 220; MaxHeight = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var footer = new StackPanel { Children = { actions } };
        foreach (var (label, choice) in new[]
        {
            (Loc.T("另存恢复副本…"), SaveFailureChoice.Recovery),
            (Loc.T("继续编辑"), SaveFailureChoice.Cancel),
            (Loc.T("重试保存"), SaveFailureChoice.Retry),
            (Loc.T("不保存并关闭…"), SaveFailureChoice.Discard),
        })
        {
            if (choice == SaveFailureChoice.Discard && !allowDiscard) continue;
            var button = new Button { Content = label, Margin = new Thickness(0, 8, 8, 0) };
            button.IsCancel = choice == SaveFailureChoice.Cancel;
            button.IsDefault = choice == SaveFailureChoice.Retry;
            if (choice == SaveFailureChoice.Retry) button.Classes.Add("primary");
            if (choice == SaveFailureChoice.Discard) button.Classes.Add("destructive");
            button.Click += (_, _) => Close(choice);
            if (choice == SaveFailureChoice.Discard)
            {
                footer.Children.Add(DialogLayout.Divider());
                footer.Children.Add(button);
            }
            else actions.Children.Add(button);
        }
        var copy = new Button { Content = Loc.T("复制详情") };
        copy.Click += async (_, _) => { if (Clipboard is { } clipboard) await clipboard.SetTextAsync(detail); };
        var details = new Expander
        {
            Header = Loc.T("技术详情"), Classes = { "disclosureRow" },
            Content = new StackPanel
            {
                Spacing = 8,
                Children = { copy, new SelectableTextBlock { Text = detail, TextWrapping = Avalonia.Media.TextWrapping.Wrap } },
            },
        };
        var title = new TextBlock
        {
            Text = Loc.T("工程未保存，修改仍在内存中"),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "dialogTitle" },
        };
        Content = DialogLayout.Compose(details, footer, title, null);
    }
}
