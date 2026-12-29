using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Views;

/// <summary>
/// The roll wall. Card interactions only — every consequence (opening a roll, switching back to
/// 修片) is raised as <see cref="OpenRequested"/> and carried out by the window, which is the one
/// that owns both modules.
/// </summary>
public partial class LibraryView : UserControl
{
    public static readonly StyledProperty<double> RollCardWidthProperty =
        AvaloniaProperty.Register<LibraryView, double>(nameof(RollCardWidth), 268);

    public double RollCardWidth
    {
        get => GetValue(RollCardWidthProperty);
        set => SetValue(RollCardWidthProperty, value);
    }

    public LibraryView()
    {
        InitializeComponent();
        ActiveFilterCount.Bind(TextBlock.TextProperty, new MultiBinding
        {
            Bindings = { new Binding(nameof(LibraryViewModel.ActiveFilters)), new Binding(nameof(LibraryViewModel.SearchText)) },
            Converter = new FuncMultiValueConverter<object, string>(values =>
            {
                var inputs = values.ToArray();
                int facets = (inputs[0] as IEnumerable<FilterOption>)?.Count() ?? 0;
                return (facets + (string.IsNullOrWhiteSpace(inputs[1] as string) ? 0 : 1)).ToString();
            }),
        });
        DataContextChanged += (_, _) => SizeCards();
        RollWallScroll.SizeChanged += (_, _) => SizeCards();
        RollWallScroll.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ViewportProperty) SizeCards();
        };
    }

    private void SizeCards()
    {
        double width = RollWallScroll.Viewport.Width;
        if (width <= 0) width = RollWallScroll.Bounds.Width;
        if (width <= 12) return;
        int columns = Math.Max(1, (int)(width / 238));
        RollCardWidth = Math.Floor(width / columns) - 12;
        Vm?.SetGridColumns(columns);
    }

    private void OnWallFocus(object? sender, GotFocusEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (CardOf(e.Source) is { } card) vm.Selected = card;
        else vm.Selected ??= vm.Rolls.FirstOrDefault();

        if (e.Source == Wall && e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional &&
            vm.Selected is { } selected)
        {
            int index = vm.Rolls.IndexOf(selected);
            if (index >= 0) Wall.ScrollIntoView(index / vm.Columns);
        }
    }

    private async void OnWallKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm || vm.Rolls.Count == 0 || e.Source is Button) return;
        int index = vm.Selected is null ? 0 : Math.Max(0, vm.Rolls.IndexOf(vm.Selected));
        bool menu = e.Key == Key.Apps || (e.Key == Key.F10 && e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        switch (e.Key)
        {
            case Key.Left: index--; break;
            case Key.Right: index++; break;
            case Key.Up: index -= vm.Columns; break;
            case Key.Down: index += vm.Columns; break;
            case Key.Home: index = 0; break;
            case Key.End: index = vm.Rolls.Count - 1; break;
            case Key.Enter: e.Handled = true; await Open(vm.Rolls[index]); return;
            default: if (!menu) return; break;
        }
        e.Handled = true;
        index = Math.Clamp(index, 0, vm.Rolls.Count - 1);
        vm.Selected = vm.Rolls[index];
        Wall.ScrollIntoView(index / vm.Columns);
        if (!menu) return;
        Wall.UpdateLayout();
        var target = Wall.GetVisualDescendants().OfType<Border>()
            .FirstOrDefault(b => b.Name == "Card" && b.DataContext == vm.Selected);
        target?.ContextMenu?.Open(target);
    }

    public event Func<RollCard, Task>? OpenRequested;

    /// <summary>The user chose to import the first roll from the empty library.</summary>
    public event Func<Task>? NewRollRequested;
    public event EventHandler<RoutedEventArgs>? OpenProjectRequested;
    private void OnOpenProject(object? sender, RoutedEventArgs e) => OpenProjectRequested?.Invoke(this, e);

    private LibraryViewModel? Vm => DataContext as LibraryViewModel;

    private void OnClearFiltersClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => Vm?.ClearFilters();

    private void OnSortDirectionClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => Vm?.ToggleSortDirection();

    private void OnToggleFilterSidebar(object? sender, RoutedEventArgs e)
    {
        bool expand = !FilterSidebar.IsVisible;
        FilterSidebar.IsVisible = expand;
        FilterSidebarExpandStrip.IsVisible = !expand;
        (expand ? FilterSidebarCollapseBtn : FilterSidebarExpandBtn).Focus();
    }

    /// <summary>The card a menu item or gesture came from — every handler needs it, and the
    /// context menu's DataContext is the card itself.</summary>
    private static RollCard? CardOf(object? sender) => sender switch
    {
        Control c when c.DataContext is RollCard card => card,
        _ => null,
    };

    private async void OnNewRollClick(object? sender, RoutedEventArgs e)
    {
        if (NewRollRequested is { } handler) await handler();
    }

    private void OnCardPressed(object? sender, PointerPressedEventArgs e)
    {
        SelectCard(sender);
        Wall.Focus(NavigationMethod.Pointer);
    }

    private void OnGridClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.ListView = false;
    }

    private void OnRemoveFacet(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: FilterOption option }) option.IsChecked = false;
    }

    private void OnCardMoreClick(object? sender, RoutedEventArgs e)
    {
        SelectCard(sender);
        if (sender is Button button)
        {
            var card = button.GetVisualAncestors().OfType<Border>().First(b => b.Name == "Card");
            card.ContextMenu?.Open(card);
        }
    }

    private void SelectCard(object? sender)
    {
        if (CardOf(sender) is { } card && Vm is { } vm) vm.Selected = card;
    }

    private async void OnCardDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.GetSelfAndVisualAncestors()
                .OfType<Button>().Any())
            return;
        if (CardOf(sender) is { } card) await Open(card);
    }

    private async void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } card) await Open(card);
    }

    private async Task Open(RollCard card)
    {
        if (card.Missing)
        {
            await Relocate(card);
            return;
        }
        if (OpenRequested is { } handler) await handler(card);
    }

    private async void OnRenameClick(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } card || Vm is not { } vm) return;
        string? name = await new PromptDialog(Loc.T("重命名卷"), Loc.T("卷名"), card.Title).ShowDialog<string?>(Root());
        if (name is null) return;
        if (vm.Rename(card, name) is { } error)
            await new InfoDialog(Loc.T("重命名失败"), error).ShowDialog(Root());
    }

    private async void OnInfoClick(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } card || Vm is not { } vm) return;
        if (vm.LoadNotes(card) is not { } current)
        {
            await new InfoDialog(Loc.T("读不到卷信息"), Loc.T("无法读取该卷的工程文件。")).ShowDialog(Root());
            return;
        }
        var edited = await new RollInfoDialog(card.Title, current)
            .ShowDialog<OpenRevelare.Gui.Models.RollNotes?>(Root());
        if (edited is null) return;
        if (vm.SaveNotes(card, edited) is { } error)
            await new InfoDialog(Loc.T("保存失败"), error).ShowDialog(Root());
    }

    /// <summary>
    /// Save this roll's stored cover sheet somewhere. Deliberately a COPY of the cover rather than
    /// a fresh render: the cover is already the full 2048-px sheet with its info bar, and
    /// re-rendering from the wall would mean decoding the entire roll for a menu click. Use
    /// 文件 / 导出印样 with the roll open when a from-scratch export is wanted.
    /// </summary>
    private async void OnExportSheetClick(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } card || card.Roll is not { } roll) return;
        string source = SheetStore.PathFor(roll.Id);
        if (!File.Exists(source))
        {
            await new InfoDialog(Loc.T("还没有印样"),
                    Loc.T("这一卷还没有生成过印样封面。打开它一次，封面会自动生成。")).ShowDialog(Root());
            return;
        }
        var file = await Root().StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.T("保存封面印样副本"),
            DefaultExtension = "jpg",
            SuggestedFileName = card.Title,
            FileTypeChoices = new[] { new FilePickerFileType("JPEG") { Patterns = new[] { "*.jpg", "*.jpeg" } } },
        });
        if (file?.TryGetLocalPath() is not { } target) return;
        try { File.Copy(source, target, overwrite: true); }
        catch (Exception ex) { await new InfoDialog(Loc.T("导出失败"), ex.Message).ShowDialog(Root()); }
    }

    /// <summary>Point a moved roll at its project file's new location. Keeps the entry (and so
    /// its cover and its place in the wall) — this is a correction, not a re-import.</summary>
    private async void OnRelocateClick(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } card) await Relocate(card);
    }

    private async Task Relocate(RollCard card)
    {
        if (Vm is not { } vm) return;
        var roll = card.Roll;
        var files = await Root().StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.F($"「{roll.Title}」的工程文件现在在哪"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(Loc.T("OpenRevelare 工程 (.ncproj)")) { Patterns = new[] { "*.ncproj" } },
            },
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;

        Catalog.Relocate(roll, path);
        card.RefreshText();
        await vm.RefreshCoverAsync(card);
    }

    /// <summary>
    /// Show the roll's project file in the system file manager.
    ///
    /// Arguments go through <see cref="ProcessStartInfo.ArgumentList"/> rather than the single
    /// <c>Arguments</c> string on the two Unix platforms, so the path is handed over as one argv
    /// entry and is never re-parsed.
    ///
    /// Quoting it into a string works for ordinary paths — .NET's splitter does strip the outer
    /// quotes, spaces and CJK included — but it is the Windows command-line grammar, and two
    /// characters that are perfectly legal in a macOS or Linux filename do not survive it
    /// (measured, not assumed): a <c>"</c> in the path is eaten outright, and a trailing
    /// <c>\</c> escapes the closing quote and turns into one. Either way the file manager is
    /// asked to reveal a path that does not exist, and the failure is silent.
    ///
    /// Windows is the exception and keeps the raw string: explorer.exe does not take a normal
    /// argv, it wants the literal <c>/select,"C:\path"</c> with the comma and quotes intact.
    /// </summary>
    private void OnRevealClick(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } card || card.Roll is not { } roll) return;
        try
        {
            // /select, puts the project file itself in view rather than just opening the folder.
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{roll.ProjectPath}\""));
            else if (OperatingSystem.IsMacOS())
                Process.Start(new ProcessStartInfo("open")
                { ArgumentList = { "-R", roll.ProjectPath } });
            else if (System.IO.Path.GetDirectoryName(roll.ProjectPath) is { } dir)
                Process.Start(new ProcessStartInfo("xdg-open") { ArgumentList = { dir } });
        }
        // Still no dialog — a machine without a file manager is not an error worth interrupting
        // anyone for. But swallowing it without a trace is how this stayed "clicking does
        // nothing" for whoever had to report it, so leave something a log can show.
        catch (Exception ex)
        {
            Debug.WriteLine($"[reveal] {roll.ProjectPath}: {ex.Message}");
        }
    }

    private async void OnForgetClick(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } card || Vm is not { } vm) return;
        if (!await Confirm(Loc.T("从目录移除"),
                Loc.F($"「{card.Title}」将从目录中移除。\n\n工程文件与照片都不会被删除——重新用「打开工程…」指向它即可回到目录。")))
            return;
        vm.Remove(card, deleteProject: false);
    }

    private async void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } card || card.Roll is not { } roll || Vm is not { } vm) return;
        if (!await Confirm(Loc.T("删除工程文件"),
                Loc.F($"将删除「{card.Title}」的工程文件：\n{roll.ProjectPath}\n\n这一卷的全部调整都会丢失，且无法撤销。照片本身不会被删除。")))
            return;
        if (vm.Remove(card, deleteProject: true) is { } error)
            await new InfoDialog(Loc.T("删除工程文件"), error).ShowDialog(Root());
    }

    /// <summary>Two-button confirmation. Destructive actions here delete an edit, so neither is
    /// allowed to happen on a single click.</summary>
    private async Task<bool> Confirm(string title, string body)
    {
        bool ok = false;
        await new InfoDialog(title, body).WithAction(Loc.T("继续"), Loc.T("取消"), () => ok = true).ShowDialog(Root());
        return ok;
    }

    private Window Root() => (Window)TopLevel.GetTopLevel(this)!;
}
