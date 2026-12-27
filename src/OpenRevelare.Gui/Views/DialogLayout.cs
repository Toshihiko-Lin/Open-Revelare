using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace OpenRevelare.Gui.Views;

/// <summary>One action edge for both code-built and XAML dialogs: content scrolls, decisions stay.</summary>
internal static class DialogLayout
{
    public static DockPanel Compose(Control body, Control actions) =>
        Compose(body, actions, header: null, status: null);

    public static DockPanel Compose(Control body, Control actions, Control? header, Control? status,
        bool scrollBody = true)
    {
        var root = new DockPanel { Margin = new Thickness(20) };
        actions.Margin = new Thickness(0, 16, 0, 0);
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        if (status is not null)
        {
            DockPanel.SetDock(status, Dock.Bottom);
            root.Children.Add(status);
        }
        if (header is not null)
        {
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);
        }
        root.Children.Add(scrollBody ? new ScrollViewer { Content = body } : body);
        return root;
    }

    public static Grid SettingRow(string label, Control control)
    {
        var text = new TextBlock
        {
            Text = label, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
        };
        control.MinWidth = 0;
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(control, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("148,*"), Children = { text, control } };
    }

    public static Border Divider()
    {
        var line = new Border { Height = 1, Margin = new Thickness(0, 6) };
        line.Bind(Border.BackgroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("BorderSoftBrush"));
        return line;
    }

    public static WrapPanel Actions(params Button[] buttons)
    {
        var panel = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var button in buttons)
        {
            button.Margin = new Thickness(8, 0, 0, 4);
            panel.Children.Add(button);
        }
        return panel;
    }
}
