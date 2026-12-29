using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Views;

internal sealed class LutLibraryDialog : Window
{
    private readonly ListBox _list = new() { Name = "LutLibraryList" };
    private readonly TextBlock _empty = new()
    {
        Name = "LutLibraryEmptyState", Text = Loc.T("用户 LUT 库为空。导入 .cube 文件或将文件放入上方目录后刷新。"),
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 20)
    };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly string _folder;
    private readonly bool _hdr;

    public LutLibraryDialog(string lutFolder, bool hdrEnabled, bool canSwitchToCinemaDi, Action? switchToCinemaDi = null)
    {
        _folder = lutFolder;
        _hdr = hdrEnabled;
        Classes.Add("dialog");
        Title = Loc.T("LUT 资源库");
        Width = 740;
        Height = 540;
        MinWidth = 440;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var open = new Button { Name = "LutLibraryOpenFolderButton", Content = Loc.T("打开文件夹") };
        open.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(_folder);
                Process.Start(ShellFolderLauncher.Create(_folder));
                _status.Text = "";
            }
            catch (Exception ex) { _status.Text = ex.Message; }
        };
        var refresh = new Button { Name = "LutLibraryRefreshButton", Content = Loc.T("刷新") };
        refresh.Click += (_, _) => Refresh();
        var import = new Button { Name = "LutLibraryImportButton", Content = Loc.T("导入 .cube…") };
        import.Click += async (_, _) =>
        {
            try
            {
                var files = await StorageProvider.OpenFilePickerAsync(new()
                {
                    Title = Loc.T("导入 .cube…"),
                    FileTypeFilter = [new FilePickerFileType(Loc.T("3D LUT (.cube)")) { Patterns = ["*.cube"] }]
                });
                if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
                PrintLuts.PlaceLutInCategory(_folder, path, "", copy: true);
                Refresh();
            }
            catch (Exception ex) { _status.Text = ex.Message; }
        };
        var header = new StackPanel
        {
            Spacing = 10, Margin = new Thickness(0, 0, 0, 8),
            Children = { new TextBlock { Text = _folder, TextWrapping = TextWrapping.Wrap },
                DialogLayout.Actions(open, refresh, import) }
        };
        var close = new Button { Content = Loc.T("关闭"), IsCancel = true };
        close.Click += (_, _) => Close();
        var actions = DialogLayout.Actions(close);
        if (canSwitchToCinemaDi)
        {
            var use = new Button { Name = "LutLibraryUseInCinemaDiButton", Content = Loc.T("在电影 DI 中使用…"), Classes = { "primary" } };
            use.Click += (_, _) => { switchToCinemaDi?.Invoke(); Close(); };
            actions.Children.Add(use);
        }
        _list.ItemTemplate = new FuncDataTemplate<LutFileEntry>((entry, _) => Row(entry));
        Content = DialogLayout.Compose(new Grid { Children = { _list, _empty } }, actions, header, _status, scrollBody: false);
        Refresh();
    }

    private void Refresh()
    {
        var entries = PrintLuts.ScanUserFolder(_folder);
        _list.ItemsSource = entries;
        _list.IsVisible = entries.Count > 0;
        _empty.IsVisible = entries.Count == 0;
        _status.Text = "";
    }

    private Control Row(LutFileEntry entry)
    {
        var probe = PrintLutMetadata.Read(entry.FullPath);
        string Badge(CinemaDiRenderBranch branch)
        {
            var state = PrintLutMetadata.EvaluateLutAvailability(probe, RenderWorkflowMode.CinemaDi, branch, _hdr);
            return state.ShortBadge.Length == 0 ? Loc.T("可用") : state.ShortBadge;
        }
        string category = entry.Category.Length == 0 ? Loc.T("我的 LUT") : entry.Category;
        string size = probe.Status == LutProbeStatus.Valid ? $"{probe.Size}³" : Badge(CinemaDiRenderBranch.FilmPrint);
        string input = probe.DeclaredInputText ?? Loc.T("未声明");
        string output = probe.OutputEncoding == LutOutputEncoding.Unknown ? Loc.T("未声明") : probe.OutputEncoding.ToString();
        var row = new StackPanel { Spacing = 4, Margin = new Thickness(0, 4) };
        row.Children.Add(new TextBlock { Text = $"{probe.Title} · {category} · {size}", FontWeight = FontWeight.SemiBold });
        row.Children.Add(new TextBlock { Text = $"{Path.GetFileName(entry.FullPath)} · {input} → {output}" });
        row.Children.Add(new TextBlock
        {
            Text = Loc.T("模拟拷贝片") + " · " + Badge(CinemaDiRenderBranch.FilmPrint) + "     "
                + Loc.T("现代数字电影") + " · " + Badge(CinemaDiRenderBranch.DigitalCinema),
            TextWrapping = TextWrapping.Wrap
        });
        ToolTip.SetTip(row, entry.FullPath);
        return row;
    }
}
