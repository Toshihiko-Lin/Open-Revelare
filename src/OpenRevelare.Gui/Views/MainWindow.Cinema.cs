using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Layout;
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
        StockDeck.IsVisible = !scopes && TrimTab.IsChecked != true;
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

    private void UpdateStockCards(MainViewModel vm)
    {
        // Keep arbitrary folder libraries in the full selector. Pin Neutral, two stocks and Browse.
        int last = vm.PrintLutNames.Count - 1;
        if (last < 1) return;
        int FindStock(string stock, int fallback) => Enumerable.Range(1, last - 1)
            .FirstOrDefault(i => vm.PrintLutNames[i].Contains(stock, StringComparison.OrdinalIgnoreCase), fallback);
        int kodak = FindStock("2383 D65", 1);
        int fuji = FindStock("3513DI D65", kodak == 1 ? 2 : 1);
        int[] indices = last < 3 ? Enumerable.Range(0, last + 1).ToArray() : [0, kodak, fuji, last];
        if (vm.HasPrintLut && !indices.Contains(vm.PrintLutIndex)) indices[2] = vm.PrintLutIndex;
        if (StockCards.Children.Count != indices.Length) StockCards.Children.Clear();
        for (int slot = 0; slot < indices.Length; slot++)
        {
            int index = indices[slot];
            if (StockCards.Children.Count <= slot)
            {
                var label = new TextBlock { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                var stack = new StackPanel { Spacing = 3 };
                stack.Children.Add(new Grid { Height = 12 });
                stack.Children.Add(label);
                var button = new Button { Content = stack, Classes = { "stockCard" } };
                button.Click += (_, _) => { if (Vm != null && button.Tag is int item) Vm.PrintLutIndex = item; };
                StockCards.Children.Add(button);
            }
            var card = (Button)StockCards.Children[slot];
            card.Tag = index;
            card.Classes.Set("chosen", index == vm.PrintLutIndex && index != last);
            string name = index == 0 ? Loc.T("中性直出") : vm.PrintLutNames[index];
            var content = (StackPanel)card.Content!;
            var labelText = (TextBlock)content.Children[1];
            if (labelText.Text == name) continue;
            labelText.Text = name;
            var strip = (Grid)content.Children[0];
            strip.Children.Clear();
            var samples = vm.StockWedge(index);
            strip.IsVisible = samples != null;
            if (samples != null)
            {
                static byte Code(float x) => (byte)Math.Clamp(x * 255, 0, 255);
                strip.ColumnDefinitions = new(string.Join(",", Enumerable.Repeat("*", samples.Length / 3)));
                for (int i = 0; i < samples.Length; i += 3)
                {
                    var color = Color.FromRgb(Code(samples[i]), Code(samples[i+1]), Code(samples[i+2]));
                    var chip = new Border { Background = new SolidColorBrush(color) };
                    Grid.SetColumn(chip, i / 3);
                    strip.Children.Add(chip);
                }
            }
            ToolTip.SetTip(card, name);
        }
    }
}
