using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.Views;

/// <summary>
/// Edit a roll's annotation — the fields burned onto its contact sheet's info bar, and the source
/// of its subtitle in the catalog.
///
/// Reachable from the 图库 card, so it works on a roll that is NOT open: the caller loads the
/// values out of that roll's .ncproj and writes them back. The same nine fields also live in the
/// 印样 dialog, where you edit them while looking at the sheet they label; this is the way in when
/// you are looking at the wall instead.
/// </summary>
public sealed class RollInfoDialog : Window
{
    private readonly RollNotes _initial;
    private readonly TextBox _camera = new(), _film = new(), _number = new();
    private readonly TextBox _lab = new(), _date = new(), _place = new();
    private readonly TextBox _note = new() { AcceptsReturn = true, Height = 76, TextWrapping = TextWrapping.Wrap };
    private readonly AutoCompleteBox _format = new() { FilterMode = AutoCompleteFilterMode.None };

    public RollInfoDialog(string rollTitle, RollNotes initial)
    {
        _initial = initial.Clone();
        Title = Loc.T("卷信息");
        Classes.Add("dialog");
        Width = 480; MinWidth = 420; MaxHeight = 680;
        SizeToContent = SizeToContent.Height;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _format.ItemsSource = ImportDialog.FormatPresets;
        _format.Text = initial.Format;

        _camera.Text = initial.CameraBody; _film.Text = initial.FilmStock;
        _number.Text = initial.RollNumber;
        _lab.Text = initial.DevLab;
        _date.Text = initial.DevDate; _place.Text = initial.Location;
        _note.Text = initial.RollNote;

        static StackPanel Group(string heading, params (string Label, Control Editor)[] fields)
        {
            var group = new StackPanel { Spacing = 6, Margin = new Thickness(0, 6, 0, 6) };
            group.Children.Add(new TextBlock { Text = heading, Classes = { "sectionHead" } });
            foreach (var (label, editor) in fields)
            {
                var caption = new TextBlock { Text = label, MinWidth = 76, Margin = new Thickness(0, 0, 12, 0),
                    VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(editor, label);
                AutomationProperties.SetLabeledBy(editor, caption);
                Grid.SetColumn(editor, 1);
                group.Children.Add(new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "RollInfoLabel" },
                        new ColumnDefinition(GridLength.Star),
                    },
                    Children = { caption, editor },
                });
            }
            return group;
        }

        var ok = new Button { Content = Loc.T("保存"), IsDefault = true, Classes = { "primary", "btnPrimary" } };
        var cancel = new Button { Content = Loc.T("取消"), IsCancel = true, Classes = { "btnAction" } };
        ok.Click += (_, _) => Close(Collect());
        cancel.Click += (_, _) => Close(null);

        var panel = new StackPanel { Spacing = 4 };
        Grid.SetIsSharedSizeScope(panel, true);
        var title = new TextBlock { Text = rollTitle, Classes = { "dialogTitle" },
            TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        ToolTip.SetTip(title, rollTitle);
        panel.Children.Add(title);
        var preview = new TextBlock { Classes = { "outputSpecBar" }, MaxLines = 2,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis };
        panel.Children.Add(preview);
        void UpdatePreview()
        {
            string summary = string.Join(" · ", new[] { _number.Text, _film.Text, _format.Text, _camera.Text }
                .Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!.Trim()));
            preview.Text = summary.Length == 0 ? Loc.T("未填写卷信息") : summary;
            ToolTip.SetTip(preview, preview.Text);
        }
        foreach (var editor in new[] { _number, _film, _camera }) editor.TextChanged += (_, _) => UpdatePreview();
        _format.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();
        panel.Children.Add(Group(Loc.T("拍摄"), (Loc.T("画幅"), _format), (Loc.T("相机"), _camera),
            (Loc.T("胶卷"), _film), (Loc.T("卷号"), _number)));
        panel.Children.Add(Group(Loc.T("冲洗"), (Loc.T("冲洗店"), _lab), (Loc.T("日期"), _date)));
        panel.Children.Add(Group(Loc.T("记录"), (Loc.T("地点"), _place), (Loc.T("备注"), _note)));
        Content = DialogLayout.Compose(panel, DialogLayout.Actions(cancel, ok));

        Opened += (_, _) => { _format.Focus(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(null); };
    }

    private RollNotes Collect() => MergeVisibleFields(_initial, new()
    {
        CameraBody = _camera.Text ?? "", FilmStock = _film.Text ?? "",
        RollNumber = _number.Text ?? "",
        DevLab = _lab.Text ?? "",
        DevDate = _date.Text ?? "", Location = _place.Text ?? "",
        RollNote = _note.Text ?? "",
        Format = _format.Text ?? "",
    });

    // A partial editor must not blank metadata entered from the contact-sheet editor (D13).
    internal static RollNotes MergeVisibleFields(RollNotes initial, RollNotes edited)
    {
        var result = initial.Clone();
        result.CameraBody = edited.CameraBody; result.FilmStock = edited.FilmStock;
        result.RollNumber = edited.RollNumber; result.DevLab = edited.DevLab;
        result.DevDate = edited.DevDate; result.Location = edited.Location;
        result.RollNote = edited.RollNote; result.Format = edited.Format;
        return result;
    }
}
