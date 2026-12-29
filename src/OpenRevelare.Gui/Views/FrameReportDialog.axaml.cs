using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace OpenRevelare.Gui.Views;

/// <summary>
/// Selectable diagnostic text for inspecting or sharing the current frame's rendering inputs.
/// </summary>
public sealed class FrameReportDialog : Window
{
    public FrameReportDialog(string report)
    {
        Title = Loc.T("诊断");
        Classes.Add("dialog");
        Width = 640;
        Height = 560;
        MinWidth = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var text = new TextBox
        {
            Name = "ReportText",
            Text = report,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas, Menlo, DejaVu Sans Mono, monospace"),
            FontSize = 12,
            // The report is read, not edited; a caret that can be placed is what makes a single
            // line selectable, which is the other thing people do with it.
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(text, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(text, ScrollBarVisibility.Auto);

        string firstLine = report.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault() ?? Loc.T("诊断");
        var summary = new TextBlock
        {
            Text = firstLine, FontWeight = FontWeight.SemiBold, MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        ToolTip.SetTip(summary, firstLine);
        var wrap = new ToggleButton { Name = "WordWrapToggle", Content = Loc.T("自动换行"), Classes = { "btnAction" } };
        wrap.IsCheckedChanged += (_, _) =>
        {
            bool enabled = wrap.IsChecked == true;
            text.TextWrapping = enabled ? TextWrapping.Wrap : TextWrapping.NoWrap;
            ScrollViewer.SetHorizontalScrollBarVisibility(text, enabled ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
        };
        var toolbar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 8) };
        Grid.SetColumn(wrap, 1);
        toolbar.Children.Add(summary);
        toolbar.Children.Add(wrap);

        string copyLabel = Loc.T("复制全部");
        var copy = new Button { Content = copyLabel };
        var resetCopy = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        resetCopy.Tick += (_, _) => { copy.Content = copyLabel; resetCopy.Stop(); };
        Closed += (_, _) => resetCopy.Stop();
        copy.Click += async (_, _) =>
        {
            if (Clipboard is not { } clipboard) return;
            try
            {
                await clipboard.SetTextAsync(report);
                copy.Content = Loc.T("已复制");
            }
            catch { copy.Content = Loc.T("无法复制报告"); }
            if (!IsVisible) return;
            resetCopy.Stop();
            resetCopy.Start();
        };

        var close = new Button { Content = Loc.T("关闭"), IsCancel = true };
        close.Click += (_, _) => Close();

        Content = DialogLayout.Compose(text, DialogLayout.Actions(copy, close), toolbar, null, scrollBody: false);
    }
}
