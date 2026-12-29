using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Views;

internal sealed class ProjectDependenciesDialog : Window
{
    public ProjectDependenciesDialog(string rollTitle, IReadOnlyList<ProjectDependencies.Entry> entries)
    {
        Title = Loc.T("工程依赖");
        Classes.Add("dialog");
        Width = 720; Height = 520; MinWidth = 380; MinHeight = 260;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(20) };
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var close = new Button { Content = Loc.T("关闭"), IsCancel = true };
        close.Click += (_, _) => Close(false);
        var save = new Button { Content = Loc.T("导出依赖清单…"), Margin = new Thickness(8, 0, 0, 0), Classes = { "primary" } };
        save.Click += (_, _) => Close(true);
        var copy = new Button { Content = Loc.T("复制全部"), Margin = new Thickness(8, 0, 0, 0) };
        actions.Children.Add(close); actions.Children.Add(copy); actions.Children.Add(save);
        DockPanel.SetDock(actions, Dock.Bottom); root.Children.Add(actions);
        string Role(ProjectDependencies.Kind role) => role switch
        {
            ProjectDependencies.Kind.Original => Loc.T("原片"),
            ProjectDependencies.Kind.Lcc => Loc.T("LCC 平场"),
            ProjectDependencies.Kind.CalibrationR => Loc.T("RGB 标定 · R"),
            ProjectDependencies.Kind.CalibrationG => Loc.T("RGB 标定 · G"),
            ProjectDependencies.Kind.CalibrationB => Loc.T("RGB 标定 · B"),
            ProjectDependencies.Kind.CalibrationDirectory => Loc.T("标定目录"),
            _ => Loc.T("自定义 LUT"),
        };
        string State(ProjectDependencies.Availability state) => state switch
        {
            ProjectDependencies.Availability.Present => Loc.T("文件存在"),
            ProjectDependencies.Availability.Missing => Loc.T("缺失"),
            ProjectDependencies.Availability.Unspecified => Loc.T("未指定路径"),
            _ => Loc.T("无法访问"),
        };
        int unavailable = entries.Count(e => e.Required && e.State != ProjectDependencies.Availability.Present);
        string notice = Loc.T("清单仅检查文件是否存在，并包含完整路径。分享前请检查。");
        string summary = Loc.F($"{entries.Count} 项依赖 · {unavailable} 项必需依赖不可用");
        string body = rollTitle + "\n\n" + notice
            + "\n\n" + summary
            + "\n\n" + string.Join("\n\n", entries.Select(e =>
                string.Join(" / ", e.Roles.Select(Role)) + " · " + State(e.State) + " · "
                + (e.Required ? Loc.T("当前必需") : Loc.T("保留供恢复使用"))
                + (e.Frames.Length > 0 ? "\n" + Loc.T("使用帧：") + string.Join(", ", e.Frames) : "")
                + "\n" + (e.Path.Length > 0 ? e.Path : Loc.T("未指定路径"))));
        copy.Click += async (_, _) => { if (Clipboard is { } clipboard) await clipboard.SetTextAsync(body); };
        var list = new StackPanel { Spacing = 12 };
        list.Children.Add(new TextBlock { Text = rollTitle, Classes = { "dialogTitle" } });
        list.Children.Add(new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap });
        list.Children.Add(new TextBlock { Text = notice, TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        foreach (var entry in entries.OrderBy(e => e.Required && e.State != ProjectDependencies.Availability.Present ? 0 : 1)
                     .ThenBy(e => e.Roles.Contains(ProjectDependencies.Kind.Original) ? 0 : 1).ThenBy(e => e.Path))
        {
            bool missing = entry.Required && entry.State != ProjectDependencies.Availability.Present;
            var row = new StackPanel { Spacing = 6 };
            var card = new Border { Child = row, Padding = new Thickness(10, 8), CornerRadius = new CornerRadius(4),
                BorderThickness = missing ? new Thickness(2, 1, 1, 1) : new Thickness(1) };
            card.Bind(Border.BorderBrushProperty, new DynamicResourceExtension(missing ? "WarnBrush" : "BorderSoftBrush"));
            var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            string roles = string.Join(" / ", entry.Roles.Select(Role));
            string frameCount = entry.Frames.Length == 1 ? Loc.T("1 帧") : Loc.F($"{entry.Frames.Length} 帧");
            heading.Children.Add(new TextBlock
            {
                Text = entry.Frames.Length == 0 ? roles : roles + " · " + frameCount,
                FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
            });
            string state = entry.State == ProjectDependencies.Availability.Present ? Loc.T("已就绪") : State(entry.State);
            var status = new TextBlock { Text = missing ? Loc.T("必需") + " · " + state : state, FontSize = 12 };
            if (missing) status.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("WarnBrush"));
            var badge = new Border { Child = status, Padding = new Thickness(8, 3), CornerRadius = new CornerRadius(8),
                VerticalAlignment = VerticalAlignment.Center };
            badge.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Panel2Brush"));
            Grid.SetColumn(badge, 1); heading.Children.Add(badge); row.Children.Add(heading);
            row.Children.Add(new SelectableTextBlock { Text = entry.Path.Length > 0 ? entry.Path : Loc.T("未指定路径"), TextWrapping = TextWrapping.Wrap });
            list.Children.Add(card);
        }
        root.Children.Add(new ScrollViewer { Margin = new Thickness(0, 0, 0, 16), Content = list });
        Content = root;
    }
}
