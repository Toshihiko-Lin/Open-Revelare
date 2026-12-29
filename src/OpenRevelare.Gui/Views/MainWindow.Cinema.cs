using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Media;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private void OnAces2ReferenceMode(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.Aces2Reference = sender == Aces2CinemaRefBtn
            ? Aces2ReferenceMode.CinemaReference : Aces2ReferenceMode.ModernDisplay;
    }
    private void OnUpgradeDigital(object? sender, RoutedEventArgs e) => Vm?.UpgradeLegacyDigitalToAces2();
    private void OnUpgradeRollDigital(object? sender, RoutedEventArgs e) => Vm?.UpgradeRollLegacyDigitalToAces2();
    private void OnStepDiBack(object? sender, RoutedEventArgs e) => Vm?.StepDiBack();
    private void OnStepDiForward(object? sender, RoutedEventArgs e) => Vm?.StepDiForward();
    private void OnDiTap(object? sender, RoutedEventArgs e)
    {
        if (sender is Button b && int.TryParse(b.Tag?.ToString(), out int id)) Vm?.ToggleDiNodeTap(id);
    }

    private void OnPlacementOpen(object? sender, RoutedEventArgs e) => Vm?.RefreshPlacement();

    private void OnPlacePatch(object? sender, RoutedEventArgs e)
    {
        PlacementButton.Flyout?.Hide();
        var mode = ((sender as Button)?.Tag as string) switch
        {
            "470" => SampleMode.Place470,
            "445" => SampleMode.Place445,
            _ => SampleMode.MatchPrint,
        };
        EnterMode(mode, Loc.T("框选中性灰"), false);
    }

    private void SetupCinema()
    {
        foreach (var control in new PrinterLightControl[] { LightWheel, DiLightR, DiLightG, DiLightB })
        {
            control.InteractionStarted += () => Vm?.BeginInteractive();
            control.InteractionEnded += () => Vm?.EndInteractive();
        }
        LightWheel.PrinterLightsChanging += (r, g, b) => Vm?.SetPrinterLightsAtomic(r, g, b);
        DiLightR.Changing += value => Vm?.SetPrinterLightsAtomic(value, Vm.PrinterLightG, Vm.PrinterLightB);
        DiLightG.Changing += value => Vm?.SetPrinterLightsAtomic(Vm.PrinterLightR, value, Vm.PrinterLightB);
        DiLightB.Changing += value => Vm?.SetPrinterLightsAtomic(Vm.PrinterLightR, Vm.PrinterLightG, value);
        TrimScale.SizeChanged += (_, e) => LayoutTrimDeck(e.NewSize);
        GraphWires.Cards = [DiCard00, DiCard01, DiCard02, DiCard03];
        GraphSlot.SizeChanged += (_, e) => LayoutGraphNetwork(e.NewSize);
        LogProbe.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) UpdateProbeGap();
        };
        StockDeck.SizeChanged += (_, e) => LutImportDrawer.Width = Math.Clamp(e.NewSize.Width * .52, 220, 400);
        CinemaScopes.SizeChanged += (_, _) => ApplyScopeHeight();
    }

    private void OnCinemaSync(object? sender, RoutedEventArgs e) => SyncControllerButton.Flyout?.ShowAt(sender as Button ?? CinemaSync);
    private void OnCinemaBranch(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.CinemaBranch = sender == FilmPrintBranch
            ? CinemaDiRenderBranch.FilmPrint : CinemaDiRenderBranch.DigitalCinema;
    }

    internal Flyout CinemaRollSyncFlyout => (Flyout)CinemaApplyLutRollBtn.Flyout!;

    private void OnOpenCinemaRollSync(object? sender, RoutedEventArgs e)
    {
        Vm?.NotifyCinemaRollSync();
        if (!CinemaRollSyncFlyout.IsOpen) CinemaRollSyncFlyout.ShowAt(CinemaApplyLutRollBtn);
    }

    private void OnConfirmCinemaRollSync(object? sender, RoutedEventArgs e)
    {
        Vm?.ApplyPrintLutToRoll();
        CinemaRollSyncFlyout.Hide();
    }

    private void OnClearLutSearch(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.LutSearchQuery = "";
    }

    private void OnResetLutFilters(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        vm.LutSearchQuery = "";
        vm.SelectedLutCategoryKey = "";
    }

    private void OnConfirmLutImport(object? sender, RoutedEventArgs e) => Vm?.ConfirmLutImport();
    private void OnCancelLutImport(object? sender, RoutedEventArgs e) => Vm?.CancelLutImport();

    private void OnDiPower(object? sender, RoutedEventArgs e)
    {
        if (sender is Button b && int.TryParse(b.Tag?.ToString(), out int id)) Vm?.ToggleDiBypass(id);
    }

    private void OnDiStage(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button b || !int.TryParse(b.Tag?.ToString(), out int id) || Vm is not { } vm) return;
        if (id == 0)
        {
            vm.EnterFilmCalibration();
            return;
        }
        vm.SelectedDiNode = id;
        SelectDiDeck(id);
    }

    private void SelectDiDeck(int id)
    {
        if (id == 2) StockTab.IsChecked = true;
        if (id == 3) TrimTab.IsChecked = true;
        UpdateDeckVisibility();
    }

    private void OnDiScopes(object? sender, RoutedEventArgs e) => UpdateDeckVisibility();
    private void UpdateDeckVisibility()
    {
        bool scopes = ScopesTab.IsVisible && ScopesTab.IsChecked == true;
        CinemaScopes.IsVisible = !ScopesTab.IsVisible || scopes;
        bool wasVisible = StockDeck.IsVisible;
        StockDeck.IsVisible = !scopes && TrimTab.IsChecked != true;
        UpdateFocusLutBar();
        if (!wasVisible && StockDeck.IsVisible && Vm is { } vm) RevealStock(vm.ActiveCinemaLut);
        bool showTrim = !scopes && !StockDeck.IsVisible;
        if (showTrim && !TrimDeck.IsVisible) LayoutTrimDeck(TrimScale.Bounds.Size);
        TrimDeck.IsVisible = showTrim;
        if (GradingConsole.IsVisible) LayoutCinemaDeck(GradingConsole.Width, ScopesTab.IsVisible);
    }

    private void LayoutTrimDeck(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        double height = size.Height;
        TrimCurvesScroll.MaxHeight = TrimSlidersScroll.MaxHeight = height;
        bool compact = GradingConsole.Classes.Contains("focusConsole") || height < 192;
        double pairWidth = Math.Min(size.Width, Math.Clamp(height * 3.1, 620, 820));
        double curveWidth = Math.Clamp(Math.Min(height - 10, pairWidth * .44), 146, 280);
        double gap = pairWidth < 460 ? 10 : pairWidth >= 660 ? 20 : 16;
        TrimDeck.Width = Math.Min(pairWidth, curveWidth + gap + 460);
        TrimDeck.ColumnDefinitions[1].Width = new(gap);
        DiCurvesHost.Width = curveWidth;
        DiCurvesHost.Height = Math.Clamp(height - 4, compact ? 100 : 168, Math.Min(260, curveWidth + 44));
    }

    private void SetGraphLayout(bool ribbon)
    {
        GraphDotGrid.IsVisible = !ribbon;
        GraphDotGrid.InvalidateVisual();
        FoldGraph.Content = ribbon ? Loc.T("展开节点图") : Loc.T("收起节点图");
        Grid.SetColumn(SerialGraph, ribbon ? 0 : 2);
        Grid.SetColumnSpan(SerialGraph, ribbon ? 5 : 1);
        Grid.SetRow(SerialGraph, ribbon ? 0 : 1);
        if (GraphWires.Ribbon == ribbon && GraphNetwork.ColumnDefinitions.Count > 0) return;
        GraphWires.Ribbon = ribbon;
        DiThumbHost00.IsVisible = DiThumbHost01.IsVisible = DiThumbHost02.IsVisible = DiThumbHost03.IsVisible = !ribbon;
        GraphWires.InvalidateVisual();
        LayoutGraphNetwork(GraphSlot.Bounds.Size);
    }

    private void LayoutGraphNetwork(Size slot)
    {
        // Choose from the unconstrained slot, never the capped network's own height.
        if (slot.Width <= 0 || slot.Height <= 0) return;
        bool ribbon = GraphWires.Ribbon;
        var topology = SerialWires.ChooseTopology(ribbon, slot);
        GraphNetwork.HorizontalAlignment = ribbon ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        GraphNetwork.MaxWidth = ribbon ? double.PositiveInfinity : Math.Min(slot.Width, topology switch
        {
            SerialGraphTopology.Vertical => 196,
            SerialGraphTopology.Grid2x2 => 420,
            _ => 780
        });
        GraphNetwork.Width = ribbon ? double.NaN : GraphNetwork.MaxWidth;
        GraphNetwork.MaxHeight = topology switch
        {
            SerialGraphTopology.Horizontal => ribbon ? 46 : Math.Clamp(slot.Height - 8, 0, 124),
            SerialGraphTopology.Vertical => Math.Clamp(slot.Height - 16, 260, 520),
            _ => Math.Min(Math.Clamp(slot.Width * .72, 210, 320), Math.Max(0, slot.Height - 8))
        };
        GraphNetwork.Height = Math.Min(slot.Height, GraphNetwork.MaxHeight);
        if (GraphWires.Topology == topology && GraphNetwork.ColumnDefinitions.Count > 0) return;

        GraphWires.Topology = topology;
        GraphWires.InvalidateVisual();
        var (columns, rows) = topology switch
        {
            SerialGraphTopology.Horizontal => ("*,16,*,32,*,16,*", "*"),
            SerialGraphTopology.Vertical => ("*", "*,16,*,16,*,16,*"),
            _ => ("*,18,*", "*,28,*")
        };
        GraphNetwork.ColumnDefinitions = new(columns);
        GraphNetwork.RowDefinitions = new(rows);
        for (int i = 0; i < GraphWires.Cards.Count; i++)
        {
            var (row, column) = topology switch
            {
                SerialGraphTopology.Horizontal => (0, 2 * i),
                SerialGraphTopology.Vertical => (2 * i, 0),
                _ => (i < 2 ? 0 : 2, i is 1 or 2 ? 2 : 0)
            };
            Grid.SetRow(GraphWires.Cards[i], row);
            Grid.SetColumn(GraphWires.Cards[i], column);
        }
        UpdateProbeGap();
    }

    private void UpdateProbeGap()
    {
        if (GraphNetwork.ColumnDefinitions.Count == 0) return;
        bool first = GraphWires.ActiveThroughNode == 0 && LogProbe.IsVisible;
        var columns = GraphNetwork.ColumnDefinitions;
        var rows = GraphNetwork.RowDefinitions;
        switch (GraphWires.Topology)
        {
            case SerialGraphTopology.Horizontal:
                columns[1].Width = new(first ? 32 : 16);
                columns[3].Width = new(first ? 16 : 32);
                Grid.SetRow(LogProbe, 0);
                Grid.SetColumn(LogProbe, first ? 1 : 3);
                break;
            case SerialGraphTopology.Vertical:
                rows[1].Height = new(first ? 28 : 16);
                rows[3].Height = new(!first && LogProbe.IsVisible ? 28 : 16);
                Grid.SetRow(LogProbe, first ? 1 : 3);
                Grid.SetColumn(LogProbe, 0);
                break;
            default:
                columns[1].Width = new(first ? 32 : 18);
                Grid.SetRow(LogProbe, first ? 0 : 1);
                Grid.SetColumn(LogProbe, first ? 1 : 2);
                break;
        }
        LogProbe.VerticalAlignment = Grid.GetRow(LogProbe) == 0 ? VerticalAlignment.Top : VerticalAlignment.Center;
        GraphWires.InvalidateVisual();
    }

    private void RefreshGraph(MainViewModel vm)
    {
        if (GraphWires.ActiveThroughNode != (int)vm.DiMonitorNode)
        {
            GraphWires.ActiveThroughNode = (int)vm.DiMonitorNode;
            GraphWires.InvalidateVisual();
            UpdateProbeGap();
        }
        var cards = GraphWires.Cards;
        Button[] taps = [DiTap00, DiTap01, DiTap02, DiTap03];
        Rectangle[] frames = [DiFrame00, DiFrame01, DiFrame02, DiFrame03];
        Button?[] powers = [DiPower00, DiPower01, null, DiPower03];
        TextBlock[] statuses = [DiStatus00, DiStatus01, DiStatus02, DiStatus03];
        Ellipse[] dots = [DiModified00, DiModified01, DiModified02, DiModified03];
        Image[] thumbs = [DiThumb00, DiThumb01, DiThumb02, DiThumb03];
        var stages = vm.DiStages;
        for (int i = 0; i < 4; i++)
        {
            var id = (DiNodeId)i;
            bool downstream = id > vm.DiMonitorNode;
            bool cut = downstream || i > 0 && vm.ObservationMode is PreviewObservationMode.Negative or PreviewObservationMode.BeforeEdits;
            taps[i].Classes.Set("tapped", vm.IsDiNodeTapActive && id == vm.DiMonitorNode);
            bool skipped = vm.PreviewBypass.IsStageModified(id);
            bool modified = i == 2 ? vm.HasModifiedCinemaImaging : stages.IsStageModified(id);
            dots[i].IsVisible = modified;
            frames[i].Classes.Set("selected", i == vm.SelectedDiNode);
            frames[i].Classes.Set("cut", cut);
            frames[i].Classes.Set("bypassed", skipped);
            thumbs[i].Opacity = cut || skipped ? .45 : 1;
            string status = downstream ? Loc.T("未进入此步") : cut ? vm.DiSignalStatusText :
                id == DiNodeId.FilmCal ? vm.DiCalibrationStatus :
                id == DiNodeId.PrintFilm ? vm.ImagingStatus :
                skipped ? Loc.T("已旁路") : !modified ? Loc.T("直通") :
                id == DiNodeId.PrinterLights ? vm.DiLightsStatus : vm.DiTrimStatus;
            statuses[i].Text = status;
            ToolTip.SetTip(statuses[i], status);
            if (powers[i] is { } power)
            {
                power.IsEnabled = !vm.DiBypassAll && vm.CanBypassDiNode(id);
                power.Classes.Set("bypassed", skipped);
                ToolTip.SetTip(cards[i], power.IsEnabled ? Loc.T("B 旁路当前节点") : status);
            }
            else ToolTip.SetTip(cards[i], Loc.T("必经成像节点 · 按 L 检视进入前的 Cineon Log 灰片"));
        }
        PrinterLightDeck.Classes.Set("selected", vm.SelectedDiNode == 1);
    }

    private void UpdateCinemaNodeThumbnails(MainViewModel? vm)
    {
        var previews = vm?.CinemaNodePreviews;
        DiThumb00.Source = previews?[0];
        DiThumb01.Source = previews?[1];
        DiThumb02.Source = previews?[2];
        DiThumb03.Source = previews?[3];
    }

    private async void OnCinemaImportLut(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.PickCinemaLutAsync();
    }

    private void RevealStock(string path)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (StockDeck.IsVisible)
                StockCards.Children.OfType<Button>().FirstOrDefault(b =>
                    b.Tag is CinemaStock stock && stock.Path == path)?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void UpdateLutCategories(MainViewModel vm)
    {
        LutCategoryBar.Children.Clear();
        bool separated = false;
        foreach (var chip in vm.LutCategories)
        {
            if (!separated && chip.Key is not ("" or "__builtin_modern__" or "__builtin_historical__"))
            {
                LutCategoryBar.Children.Add(new Border { Width = 1, Height = 14, Opacity = .35,
                    Margin = new Thickness(4, 0), Background = Brushes.Gray });
                separated = true;
            }
            var button = new Button
            {
                Classes = { "btnMicro" }, Margin = new Thickness(0, 0, 4, 4),
                Content = $"{chip.Label} ({chip.Count})"
            };
            button.Classes.Set("chosen", chip.Key == vm.SelectedLutCategoryKey);
            button.Click += (_, _) => vm.SelectedLutCategoryKey = chip.Key;
            if (chip.Key.StartsWith("folder:", StringComparison.Ordinal))
            {
                var rename = new MenuItem { Header = Loc.T("重命名文件夹…") };
                rename.Click += (_, _) => BeginLutFolderEdit(chip.Label);
                var delete = new MenuItem { Header = Loc.T("删除空文件夹"), IsEnabled = IsEmptyLutFolder(vm, chip.Key) };
                delete.Click += (_, _) => vm.DeleteEmptyLutFolder(chip.Label);
                var open = new MenuItem { Header = Loc.T("打开此文件夹") };
                open.Click += (_, _) => OpenLutDirectory(() => vm.ResolveLutFolderDirectory(chip.Key));
                button.ContextMenu = new ContextMenu { ItemsSource = new[] { rename, delete, open } };
            }
            LutCategoryBar.Children.Add(button);
            if (button.ContextMenu is { } menu)
            {
                var more = new Button { Classes = { "btnMicro", "ghost" }, Content = "⋯", Padding = new Thickness(3, 0) };
                AutomationProperties.SetName(more, Loc.T("管理文件夹"));
                more.Click += (_, _) => menu.Open(button);
                LutCategoryBar.Children.Add(more);
            }
        }
        var add = new Button
        {
            Name = "AddLutFolderBtn", Classes = { "btnMicro" }, Content = Loc.T("+ 文件夹"),
            Margin = new Thickness(0, 0, 4, 4)
        };
        ToolTip.SetTip(add, Loc.T("新建用户 LUT 分类文件夹"));
        add.Click += (_, _) =>
        {
            if (LutFolderEditBar.IsVisible && _renamingLutFolder == null) CloseLutFolderEdit();
            else BeginLutFolderEdit(null);
        };
        LutCategoryBar.Children.Add(add);
    }

    private static bool IsEmptyLutFolder(MainViewModel vm, string key)
    {
        try
        {
            string dir = vm.ResolveLutFolderDirectory(key);
            return Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private string? _renamingLutFolder;

    private void BeginLutFolderEdit(string? category)
    {
        _renamingLutFolder = category;
        LutFolderNameInput.Text = category ?? "";
        LutFolderEditBar.IsVisible = true;
        LutFolderNameInput.Focus();
        LutFolderNameInput.SelectAll();
    }

    private void CloseLutFolderEdit()
    {
        LutFolderEditBar.IsVisible = false;
        LutFolderNameInput.Text = "";
        _renamingLutFolder = null;
    }

    private void OnConfirmLutFolderEdit(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        bool done = _renamingLutFolder is { } category
            ? vm.RenameLutFolder(category, LutFolderNameInput.Text ?? "")
            : vm.CreateLutFolder(LutFolderNameInput.Text ?? "");
        if (done) CloseLutFolderEdit();
    }

    private void OnCancelLutFolderEdit(object? sender, RoutedEventArgs e) => CloseLutFolderEdit();

    private void OnLutFolderInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnConfirmLutFolderEdit(sender, e);
        else if (e.Key == Key.Escape) CloseLutFolderEdit();
        else return;
        e.Handled = true;
    }

    private void OpenLutDirectory(Func<string> directory)
    {
        try { System.Diagnostics.Process.Start(ShellFolderLauncher.Create(directory())); }
        catch (Exception ex) { if (Vm is { } vm) vm.StatusText = ex.Message; }
    }

    private ContextMenu? LutCardContextMenu(MainViewModel vm, CinemaStock stock)
    {
        bool external = stock.CategoryKey == "__external__";
        if (!external && stock.CategoryKey != "__root__"
            && !stock.CategoryKey.StartsWith("folder:", StringComparison.Ordinal)) return null;
        var move = new MenuItem { Header = external ? Loc.T("复制到文件夹") : Loc.T("移动到文件夹") };
        var targets = new List<MenuItem>();
        foreach (string folder in new[] { "" }.Concat(vm.UserLutFolders))
        {
            string key = folder.Length == 0 ? "__root__" : "folder:" + folder;
            var item = new MenuItem
            {
                Header = folder.Length == 0 ? Loc.T("我的 LUT（根目录）") : folder,
                IsEnabled = !string.Equals(stock.CategoryKey, key, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += (_, _) => vm.MoveOrCopyLutToCategory(stock.Path, folder, copy: external);
            targets.Add(item);
        }
        move.ItemsSource = targets;
        var reveal = new MenuItem { Header = Loc.T("在文件管理器中显示") };
        reveal.Click += (_, _) => OpenLutDirectory(() => System.IO.Path.GetDirectoryName(stock.Path)!);
        List<MenuItem> actions = [move, reveal];
        var probe = PrintLutMetadata.Read(stock.Path);
        if (probe.Status == LutProbeStatus.Missing)
        {
            var relink = new MenuItem { Header = Loc.T("重新关联 .cube…") };
            relink.Click += async (_, _) =>
            {
                var path = vm.PickLutFileAsync != null ? await vm.PickLutFileAsync(!vm.IsFilmPrint)
                    : vm.PickFileAsync != null ? await vm.PickFileAsync() : null;
                if (!string.IsNullOrEmpty(path)) vm.RelinkCinemaLut(stock.Path, path);
            };
            actions.Add(relink);
        }
        else if (probe.Status == LutProbeStatus.Valid && probe.HasDeclaredInput &&
                 (probe.InputEncoding == LutInputEncoding.Cineon) != vm.IsFilmPrint)
        {
            bool film = probe.InputEncoding == LutInputEncoding.Cineon;
            var change = new MenuItem { Header = film ? Loc.T("切至模拟拷贝片") : Loc.T("切至现代数字电影") };
            change.Click += (_, _) => vm.CinemaBranch = film ? CinemaDiRenderBranch.FilmPrint : CinemaDiRenderBranch.DigitalCinema;
            actions.Add(change);
        }
        return new ContextMenu { ItemsSource = actions };
    }

    private void UpdateStockCards(MainViewModel vm)
    {
        var stocks = vm.CinemaStocks;
        LutSearchEmptyHint.IsVisible = vm.HasLutSearchQuery &&
            !stocks.Any(s => s.CategoryKey != "__none__" && vm.MatchesLutCategory(s));
        int count = stocks.Length;
        if (StockCards.Children.Count != count) StockCards.Children.Clear();
        for (int i = 0; i < count; i++)
        {
            if (StockCards.Children.Count == i)
            {
                var stack = new StackPanel { Spacing = 3 };
                var preview = new Grid();
                preview.Children.Add(new Image { Stretch = Stretch.Uniform });
                preview.Children.Add(new Icon { Width = 12, Height = 12, HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top });
                var more = new Button { Name = "CardOverflowBtn", Classes = { "btnMicro", "ghost", "cardOverflow" },
                    Content = "⋯", Padding = new Thickness(2, 0), Width = 24, Height = 20,
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
                AutomationProperties.SetName(more, Loc.T("管理 LUT"));
                preview.Children.Add(more);
                stack.Children.Add(preview);
                stack.Children.Add(new TextBlock { FontSize = 11, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis });
                stack.Children.Add(new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.SemiBold });
                stack.Children.Add(new TextBlock { FontSize = 10, Opacity = 0.65, MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis });
                var button = new Button { Content = stack, Classes = { "stockCard" } };
                more.Click += (_, e) =>
                {
                    e.Handled = true;
                    button.ContextMenu?.Open(button);
                };
                button.Click += (_, e) =>
                {
                    if (e.Source != button || Vm is not { } model || button.Tag is not CinemaStock stock) return;
                    if (stock.Availability.IsAvailable) model.SelectCinemaCard(stock);
                    else model.StatusText = stock.Availability.DetailReason;
                };
                StockCards.Children.Add(button);
            }
            var card = (Button)StockCards.Children[i];
            bool wasVisible = card.IsVisible;
            card.IsVisible = vm.MatchesLutCategory(stocks[i]);
            card.Tag = stocks[i];
            if (card.ContextMenu?.IsOpen != true)
                card.ContextMenu = LutCardContextMenu(vm, stocks[i]);
            var children = ((StackPanel)card.Content!).Children;
            var state = stocks[i].Availability;
            card.IsEnabled = true;
            card.Focusable = true;
            card.Classes.Set("unavailable", !state.IsAvailable);
            var header = (Grid)children[0];
            var image = (Image)header.Children[0];
            var owner = (Icon)header.Children[1];
            owner.IsVisible = header.Children[2].IsVisible = card.ContextMenu != null;
            owner.Data = owner.IsVisible ? WorkbenchIcon(stocks[i].CategoryKey == "__external__" ? "IcoLink" : "IcoFolder") : null;
            image.IsVisible = state.IsAvailable && !state.NeedsConfirmation;
            image.Source = image.IsVisible ? vm.CinemaLutPreviews.ElementAtOrDefault(i) : null;
            string name = stocks[i].Name;
            var label = (TextBlock)children[1];
            string caption = name.StartsWith("Rec709 ", StringComparison.Ordinal) ? name[7..] : name;
            bool renamed = label.Text != caption;
            label.Text = caption;
            var badge = (TextBlock)children[2];
            badge.IsVisible = state.ShortBadge.Length != 0;
            badge.Text = state.ShortBadge;
            var folder = (TextBlock)children[3];
            folder.Text = stocks[i].CategoryLabel;
            folder.IsVisible = stocks[i].CategoryKey.StartsWith("folder:", StringComparison.Ordinal)
                && vm.SelectedLutCategoryKey.Length == 0;
            header.Height = image.IsVisible ? (folder.IsVisible ? 50 : 66) : owner.IsVisible ? 22 : 0;
            string tip = name;
            if (stocks[i].CategoryLabel.Length > 0) tip += $"\n{Loc.T("分类")}：{stocks[i].CategoryLabel}";
            ToolTip.SetTip(card, state.DetailReason.Length == 0 ? tip : tip + "\n" + state.DetailReason);
            bool selected = stocks[i].Path == vm.ActiveCinemaLut;
            if (selected && card.IsVisible && (!wasVisible || renamed || !card.Classes.Contains("chosen"))) RevealStock(stocks[i].Path);
            card.Classes.Set("chosen", selected);
        }
    }
}
