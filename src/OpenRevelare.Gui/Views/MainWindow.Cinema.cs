using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Media;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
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
        TrimScale.SizeChanged += (_, e) =>
        {
            double scale = Math.Clamp(e.NewSize.Width / 410, .5, 1);
            TrimScale.LayoutTransform = scale < 1 ? new ScaleTransform(scale, scale) : null;
            DiCurvesHost.Width = Math.Clamp(Math.Min(e.NewSize.Height / scale - 24, e.NewSize.Width / scale - 230), 168, 250);
            DiCurvesHost.MaxHeight = DiCurvesHost.Width + 64;
        };
        CinemaScopes.SizeChanged += (_, _) => ApplyScopeHeight();
    }

    private void OnCinemaSync(object? sender, RoutedEventArgs e) => SyncControllerButton.Flyout?.ShowAt(sender as Button ?? CinemaSync);
    private void OnDiPower(object? sender, RoutedEventArgs e)
    {
        if (sender is Button b && int.TryParse(b.Tag?.ToString(), out int id)) Vm?.ToggleDiBypass(id);
    }

    private void OnDiStage(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button b || !int.TryParse(b.Tag?.ToString(), out int id) || Vm is not { } vm) return;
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
        if (!wasVisible && StockDeck.IsVisible && Vm is { } vm) RevealStock(vm.PrintLutIndex);
        TrimDeck.IsVisible = !scopes && !StockDeck.IsVisible;
    }

    private void SetGraphLayout(bool ribbon, double width)
    {
        FoldGraph.IsVisible = width >= 1040;
        FoldGraph.Content = ribbon ? Loc.T("展开节点图") : Loc.T("收起节点图");
        Grid.SetColumn(SerialGraph, ribbon ? 0 : 2);
        Grid.SetRow(SerialGraph, ribbon ? 0 : 1);
        if (GraphWires.Ribbon == ribbon && GraphNetwork.ColumnDefinitions.Count > 0) return;
        GraphWires.Ribbon = ribbon;
        GraphWires.InvalidateVisual();
        GraphNetwork.ColumnDefinitions = new(ribbon ? "*,16,*,16,*,16,*" : "*,18,*");
        GraphNetwork.RowDefinitions = new(ribbon ? "*" : "*,28,*");
        Grid[] cards = [DiCard00, DiCard01, DiCard02, DiCard03];
        for (int i = 0; i < cards.Length; i++)
        {
            Grid.SetRow(cards[i], !ribbon && i > 1 ? 2 : 0);
            Grid.SetColumn(cards[i], ribbon ? 2 * i : i is 1 or 2 ? 2 : 0);
        }
        Grid.SetRow(LogProbe, ribbon ? 0 : 1);
        Grid.SetColumn(LogProbe, ribbon ? 3 : 2);
        LogProbe.Margin = ribbon ? new Thickness(-30,-21,-30,18) : default;
    }

    private void RefreshGraph(MainViewModel vm)
    {
        Grid[] cards = [DiCard00, DiCard01, DiCard02, DiCard03];
        Rectangle[] frames = [DiFrame00, DiFrame01, DiFrame02, DiFrame03];
        Button[] powers = [DiPower00, DiPower01, DiPower02, DiPower03];
        TextBlock[] statuses = [DiStatus00, DiStatus01, DiStatus02, DiStatus03];
        Ellipse[] dots = [DiModified00, DiModified01, DiModified02, DiModified03];
        var stages = vm.DiStages;
        for (int i = 0; i < 4; i++)
        {
            var id = (DiNodeId)i;
            bool cut = i > 0 && (vm.ShowLogView && i > 1 || vm.ObservationMode is PreviewObservationMode.Negative or PreviewObservationMode.BeforeEdits);
            bool skipped = vm.PreviewBypass.IsStageModified(id);
            bool modified = stages.IsStageModified(id);
            dots[i].IsVisible = modified;
            frames[i].Classes.Set("selected", i == vm.SelectedDiNode);
            frames[i].Classes.Set("cut", cut);
            cards[i].Opacity = cut ? .55 : skipped ? .75 : 1;
            string status = i == 0 ? Loc.T("底片校准 · 已锁定") :
                cut ? vm.ShowLogView ? Loc.T("Log 监看未经过") : vm.DiSignalStatusText :
                !modified ? i == 2 ? Loc.T("直通 · 无 LUT") : Loc.T("直通") :
                skipped ? i == 2 ? Loc.T("无 LUT · 中性") : Loc.T("已旁路") :
                i == 1 ? Loc.T("Cineon · 配光已介入") : i == 2 ? Loc.T("3D LUT · 已介入") : Loc.T("Display · 微调已介入");
            statuses[i].Text = status;
            powers[i].IsEnabled = !vm.DiBypassAll && vm.CanBypassDiNode(id);
            powers[i].Classes.Set("bypassed", skipped);
            ToolTip.SetTip(cards[i], powers[i].IsEnabled ? Loc.T("B 旁路当前节点") : status);
        }
        PrinterLightDeck.Classes.Set("selected", vm.SelectedDiNode == 1);
    }

    private async void OnCinemaImportLut(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.PickPrintLutAsync();
    }

    private void RevealStock(int index)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (StockDeck.IsVisible && index >= 0 && index < StockCards.Children.Count)
                StockCards.Children[index].BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void UpdateStockCards(MainViewModel vm)
    {
        int count = Math.Max(0, vm.PrintLutNames.Count - 1);
        if (StockCards.Children.Count != count) StockCards.Children.Clear();
        for (int i = 0; i < count; i++)
        {
            if (StockCards.Children.Count == i)
            {
                var stack = new StackPanel { Spacing = 3 };
                stack.Children.Add(new Image { Height = 68, Stretch = Stretch.Uniform });
                stack.Children.Add(new TextBlock { FontSize = 11, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis });
                var button = new Button { Tag = i, Content = stack, Classes = { "stockCard" } };
                button.Click += (_, _) => { if (Vm is { } model && button.Tag is int index) model.PrintLutIndex = index; };
                StockCards.Children.Add(button);
            }
            var card = (Button)StockCards.Children[i];
            var children = ((StackPanel)card.Content!).Children;
            ((Image)children[0]).Source = vm.CinemaLutPreviews.ElementAtOrDefault(i);
            string name = i == 0 ? Loc.T("中性直出") : vm.PrintLutNames[i];
            var label = (TextBlock)children[1];
            string caption = name.StartsWith("Rec709 ", StringComparison.Ordinal) ? name[7..] : name;
            bool renamed = label.Text != caption;
            if (renamed)
            {
                label.Text = caption;
                ToolTip.SetTip(card, name);
            }
            bool selected = i == vm.PrintLutIndex;
            if (selected && (renamed || !card.Classes.Contains("chosen"))) RevealStock(i);
            card.Classes.Set("chosen", selected);
        }
    }
}
