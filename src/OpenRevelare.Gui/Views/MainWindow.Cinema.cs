using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Layout;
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
    private void OnUpgradeDigital(object? sender, RoutedEventArgs e) => Vm?.UpgradeLegacyDigitalToAces2();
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
        CinemaScopes.SizeChanged += (_, _) => ApplyScopeHeight();
    }

    private void OnCinemaSync(object? sender, RoutedEventArgs e) => SyncControllerButton.Flyout?.ShowAt(sender as Button ?? CinemaSync);
    private void OnCinemaBranch(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.CinemaBranch = sender == FilmPrintBranch
            ? CinemaDiRenderBranch.FilmPrint : CinemaDiRenderBranch.DigitalCinema;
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
            vm.StatusText = Loc.T("底片校准为前置锁定节点，请在「底片校准」工作区调整");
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
        Vm?.SetCinemaStockGalleryVisible(StockDeck.IsVisible);
        if (!wasVisible && StockDeck.IsVisible && Vm is { } vm) RevealStock(vm.ActiveCinemaLut);
        bool showTrim = !scopes && !StockDeck.IsVisible;
        if (showTrim && !TrimDeck.IsVisible) LayoutTrimDeck(TrimScale.Bounds.Size);
        TrimDeck.IsVisible = showTrim;
    }

    private void LayoutTrimDeck(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        // Leave room for the channel bar, plot margins and preserve-hue row even in focus mode.
        double scale = Math.Clamp(Math.Min(size.Width / 410, size.Height / 192), .5, 1);
        double currentScale = (TrimScale.LayoutTransform as ScaleTransform)?.ScaleX ?? 1;
        if (currentScale != scale)
            TrimScale.LayoutTransform = scale < 1 ? new ScaleTransform(scale, scale) : null;
        double height = size.Height / scale;
        double pairWidth = Math.Min(size.Width / scale, Math.Clamp(height * 3.1, 620, 820));
        double curveWidth = Math.Clamp(Math.Min(height - 6, pairWidth * .44), 176, 280);
        double gap = pairWidth < 460 ? 10 : pairWidth >= 660 ? 20 : 16;
        TrimDeck.Width = Math.Min(pairWidth, curveWidth + gap + 460);
        TrimDeck.ColumnDefinitions[1].Width = new(gap);
        DiCurvesHost.Width = curveWidth;
        DiCurvesHost.Height = Math.Clamp(height - 4, 168, curveWidth + 44);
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
        GraphWires.InvalidateVisual();
        LayoutGraphNetwork(GraphSlot.Bounds.Size);
    }

    private void LayoutGraphNetwork(Size slot)
    {
        // Choose from the unconstrained slot, never the capped network's own height.
        if (slot.Width <= 0 || slot.Height <= 0) return;
        var topology = SerialWires.ChooseTopology(GraphWires.Ribbon, slot);
        GraphNetwork.MaxHeight = topology switch
        {
            SerialGraphTopology.Horizontal => GraphWires.Ribbon ? 46 : Math.Min(116, slot.Width / 6),
            SerialGraphTopology.Vertical => Math.Clamp(slot.Height, 260, 440),
            _ => Math.Clamp(slot.Width * .68, 176, 300)
        };
        GraphNetwork.Height = Math.Min(slot.Height, GraphNetwork.MaxHeight);
        if (GraphWires.Topology == topology && GraphNetwork.ColumnDefinitions.Count > 0) return;

        GraphWires.Topology = topology;
        GraphWires.InvalidateVisual();
        var (columns, rows, probeRow, probeColumn) = topology switch
        {
            SerialGraphTopology.Horizontal => ("*,16,*,32,*,16,*", "*", 0, 3),
            SerialGraphTopology.Vertical => ("*", "*,16,*,16,*,16,*", 3, 0),
            _ => ("*,18,*", "*,28,*", 1, 2)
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
        Grid.SetRow(LogProbe, probeRow);
        Grid.SetColumn(LogProbe, probeColumn);
        LogProbe.VerticalAlignment = topology == SerialGraphTopology.Horizontal ? VerticalAlignment.Top : VerticalAlignment.Center;
        UpdateProbeGap();
    }

    private void UpdateProbeGap()
    {
        if (GraphWires.Topology != SerialGraphTopology.Vertical) return;
        // Keep the arrowhead clear of the badge without widening the other two gaps.
        GraphNetwork.RowDefinitions[Grid.GetRow(LogProbe)].Height = new(LogProbe.IsVisible ? 28 : 16);
        GraphWires.InvalidateVisual();
    }

    private void RefreshGraph(MainViewModel vm)
    {
        var cards = GraphWires.Cards;
        Rectangle[] frames = [DiFrame00, DiFrame01, DiFrame02, DiFrame03];
        Button?[] powers = [DiPower00, DiPower01, null, DiPower03];
        TextBlock[] statuses = [DiStatus00, DiStatus01, DiStatus02, DiStatus03];
        Ellipse[] dots = [DiModified00, DiModified01, DiModified02, DiModified03];
        var stages = vm.DiStages;
        for (int i = 0; i < 4; i++)
        {
            var id = (DiNodeId)i;
            bool cut = i > 0 && (vm.ShowLogView && i > 1 || vm.ObservationMode is PreviewObservationMode.Negative or PreviewObservationMode.BeforeEdits);
            bool skipped = vm.PreviewBypass.IsStageModified(id);
            bool modified = i == 2 ? !cut : stages.IsStageModified(id);
            dots[i].IsVisible = modified;
            frames[i].Classes.Set("selected", i == vm.SelectedDiNode);
            frames[i].Classes.Set("cut", cut);
            cards[i].Opacity = cut ? .55 : skipped ? .75 : 1;
            string status = i == 0 ? Loc.T("底片校准 · 已锁定") :
                cut ? vm.ShowLogView ? Loc.T("Log 监看未经过") : vm.DiSignalStatusText :
                i == 2 ? vm.ImagingStatus :
                !modified ? Loc.T("直通") : skipped ? Loc.T("已旁路") :
                i == 1 ? Loc.T("Cineon · 配光已介入") : Loc.T("Display · 微调已介入");
            statuses[i].Text = status;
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

    private void UpdateStockCards(MainViewModel vm)
    {
        var stocks = vm.CinemaStocks;
        int count = stocks.Length;
        if (StockCards.Children.Count != count) StockCards.Children.Clear();
        for (int i = 0; i < count; i++)
        {
            if (StockCards.Children.Count == i)
            {
                var stack = new StackPanel { Spacing = 3 };
                stack.Children.Add(new Image { Height = 68, Stretch = Stretch.Uniform });
                stack.Children.Add(new TextBlock { FontSize = 11, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis });
                stack.Children.Add(new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.SemiBold });
                var button = new Button { Content = stack, Classes = { "stockCard" } };
                ToolTip.SetShowOnDisabled(button, true);
                button.Click += (_, _) => { if (Vm is { } model && button.Tag is CinemaStock stock) model.SelectCinemaCard(stock); };
                StockCards.Children.Add(button);
            }
            var card = (Button)StockCards.Children[i];
            card.Tag = stocks[i];
            var children = ((StackPanel)card.Content!).Children;
            var state = stocks[i].Availability;
            card.IsEnabled = state.IsAvailable;
            card.Classes.Set("unavailable", !state.IsAvailable);
            var image = (Image)children[0];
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
            ToolTip.SetTip(card, state.DetailReason.Length == 0 ? name : name + "\n" + state.DetailReason);
            bool selected = stocks[i].Path == vm.ActiveCinemaLut;
            if (selected && (renamed || !card.Classes.Contains("chosen"))) RevealStock(stocks[i].Path);
            card.Classes.Set("chosen", selected);
        }
    }
}
