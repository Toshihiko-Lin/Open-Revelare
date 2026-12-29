using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class R3Wave1LutAndAffordancesTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("wave1-");

    public void Dispose()
    {
        foreach (string path in Directory.EnumerateFiles(_root.FullName, "*.cube", SearchOption.AllDirectories))
            PrintLuts.Forget(path);
        _root.Delete(true);
    }

    private string Cube(string name, string header = "")
    {
        string path = Path.Combine(_root.FullName, name + ".cube");
        File.WriteAllText(path, header + "LUT_3D_SIZE 2\n" + string.Join("\n", Enumerable.Repeat(".2 .3 .4", 8)));
        return path;
    }

    private MainWindow Show(MainViewModel vm)
    {
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.RefreshPrintLuts(_root.FullName);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        V4Wave2CinemaDiTests.ShowCinemaWindow(window);
        vm.SelectedDiNode = 2;
        window.UpdateLayout();
        return window;
    }

    private static void Click(Button button)
    {
        new ButtonAutomationPeer(button).Invoke();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Domain_target_and_confirmed_sync_follow_the_active_branch()
    {
        using var vm = await PhaseBRoll.Open();
        var w = Show(vm);
        try
        {
            Assert.True(w.LutSpecBar.IsEffectivelyVisible);
            Assert.Equal(Loc.F($"#{1} · 仅本帧"), w.LutTargetFrameBadge.Text);
            Assert.Equal(Loc.T("输入：Rec.709 γ2.4 / sRGB"), w.LutSpecDomainBadge.Text);
            vm.HdrEnabled = true;
            Assert.Equal(Loc.T("输入：Rec.2020 PQ"), w.LutSpecDomainBadge.Text);
            vm.CinemaBranch = CinemaDiRenderBranch.FilmPrint;
            Assert.Equal(Loc.T("输入：Cineon 全范围"), w.LutSpecDomainBadge.Text);
            Click(w.CinemaApplyLutRollBtn);
            Assert.True(w.CinemaRollSyncFlyout.IsOpen);
            Assert.Equal(Loc.F($"将更新其他 {1} 帧：分支、拷贝片、输出声明。"), w.CinemaRollSyncSummary.Text);
            Assert.NotEqual(vm.CinemaBranch, vm.Frames[1].Params.CinemaDiSettings.RenderBranch);
            Click(w.ConfirmCinemaApplyLutRollBtn);
            Assert.False(w.CinemaRollSyncFlyout.IsOpen);
            Assert.Equal(vm.ActiveCinemaLut, vm.Frames[1].Params.PrintLut);
            Assert.False(vm.HasCinemaRollSyncTargets);
            Assert.Equal(Loc.T("所有帧已是最新状态"), vm.CinemaRollSyncSummary);
            vm.CinemaBranch = CinemaDiRenderBranch.DigitalCinema;
            Assert.Equal(Loc.F($"将更新其他 {1} 帧：分支、数字渲染引擎/基准、创意 LUT 与强度。"), vm.CinemaRollSyncSummary);
        }
        finally { w.DataContext = null; w.Close(); }
    }

    [AvaloniaFact]
    public async Task Drop_drawer_preserves_filters_and_shows_only_declared_locks()
    {
        string plain = Cube("Plain");
        string declared = Cube("Declared", "# Input: Rec.709\n");
        string output = Cube("Output", "# Display: Rec.709 Gamma 2.4\n");
        var folder = _root.CreateSubdirectory("Notes");
        File.WriteAllText(Path.Combine(folder.FullName, "notes.txt"), "keep");
        using var vm = await PhaseBRoll.Open();
        var w = Show(vm);
        try
        {
            var chip = w.LutCategoryBar.Children.OfType<Button>().Single(b => Equals(b.Content, "Notes (0)"));
            Assert.False(chip.ContextMenu!.Items.Cast<MenuItem>().ElementAt(1).IsEnabled);
            vm.SelectedLutCategoryKey = "__root__";
            vm.LutSearchQuery = "Plain";
            var cards = w.StockCards.Children.ToArray();
            w.CinemaFocusViewerBtn.IsChecked = true;
            vm.ImportDroppedLuts([plain], false);
            Assert.False(w.FocusLutBar.IsVisible);
            w.UpdateLayout();
            Assert.True(w.LutImportDrawer.IsEffectivelyVisible);
            Assert.True(w.LutSignalDiagram.IsEffectivelyVisible);
            Assert.True(w.StockCards.IsEffectivelyVisible);
            Assert.True(w.LutCategoryBar.IsEffectivelyVisible);
            Assert.Equal(cards, w.StockCards.Children.ToArray());
            Assert.Equal("__root__", vm.SelectedLutCategoryKey);
            Assert.Equal("Plain", vm.LutSearchQuery);
            Assert.Equal("#1", vm.LutDraftTargetLabel);
            Assert.False(w.LutInputLock.IsVisible);
            Assert.False(w.LutOutputLock.IsVisible);
            Assert.Equal(Loc.T("输入未声明"), vm.LutDraftInput);
            Assert.Equal(Loc.T("输出未声明"), vm.LutDraftOutput);
            vm.ImportDroppedLut(declared);
            Assert.True(w.LutInputLock.IsVisible);
            Assert.False(w.LutOutputLock.IsVisible);
            vm.ImportDroppedLut(output);
            Assert.False(w.LutInputLock.IsVisible);
            Assert.True(w.LutOutputLock.IsVisible);
            vm.CancelLutImport();
            Assert.True(w.FocusLutBar.IsVisible);
            Click(w.ExpandFocusLutBtn);
            vm.LutSearchQuery = "nowhere";
            Assert.True(w.LutSearchEmptyHint.IsVisible);
            Assert.True(w.LutSearchClearBtn.IsVisible);
            Click(w.LutSearchResetBtn);
            Assert.Empty(vm.LutSearchQuery);
            Assert.Empty(vm.SelectedLutCategoryKey);
            Assert.False(w.LutSearchEmptyHint.IsVisible);
        }
        finally { w.DataContext = null; w.Close(); }
    }

    [AvaloniaFact]
    public async Task Unavailable_card_remains_manageable_and_bypass_keeps_strength_in_focus_mode()
    {
        string film = Cube("Film", "# Input: Cineon\n# Display: sRGB\n");
        string look = Cube("Look", "# Input: Rec.709\n# Display: Rec.709 Gamma 2.4\n");
        using var vm = await PhaseBRoll.Open();
        var w = Show(vm);
        try
        {
            var card = w.StockCards.Children.Cast<Button>().Single(b => ((CinemaStock)b.Tag!).Path == film);
            Assert.Equal(Loc.T("仅限模拟拷贝片"), ((CinemaStock)card.Tag!).Availability.ShortBadge);
            Assert.True(card.Focusable && card.IsEnabled);
            Assert.Contains("unavailable", card.Classes);
            Click(card);
            Assert.Empty(vm.ActiveCinemaLut);
            Assert.Equal(((CinemaStock)card.Tag!).Availability.DetailReason, vm.StatusText);
            Click(card.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CardOverflowBtn"));
            Assert.True(card.ContextMenu!.IsOpen);
            Assert.Contains(card.ContextMenu.Items.Cast<MenuItem>(), i => Equals(i.Header, Loc.T("切至模拟拷贝片")));
            card.ContextMenu.Close();
            vm.ImportDroppedLuts([look], false);
            Assert.Equal(look, vm.ActiveCinemaLut);
            vm.DigitalCreativeLutStrength = .37;
            vm.HdrEnabled = true;
            Assert.True(w.CreativeStrengthBar.IsEffectivelyVisible);
            Assert.False(w.CreativeStrength.IsEnabled);
            Assert.Equal(.37, w.CreativeStrength.Value);
            Assert.True(w.CreativeBypassedBadge.IsEffectivelyVisible);
            w.CinemaFocusViewerBtn.IsChecked = true;
            w.UpdateLayout();
            Assert.True(w.FocusLutBar.IsEffectivelyVisible);
            Assert.False(w.StockCards.IsEffectivelyVisible);
            Assert.False(w.LutCategoryBar.IsEffectivelyVisible);
            Click(w.ExpandFocusLutBtn);
            Assert.True(w.StockCards.IsEffectivelyVisible);
        }
        finally { w.DataContext = null; w.Close(); }
    }

    [AvaloniaFact]
    public async Task Library_drop_and_preferences_are_available_outside_cinema()
    {
        string path = Cube("Drop");
        var (luts, others) = ImportFiles.PartitionLuts([path, "a.tif", "B.CUBE", "c.raw"]);
        Assert.Equal(new[] { path, "B.CUBE" }, luts);
        Assert.Equal(new[] { "a.tif", "c.raw" }, others);
        using var vm = await PhaseBRoll.Open();
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        var library = _root.CreateSubdirectory("library");
        vm.RefreshPrintLuts(library.FullName);
        vm.ImportDroppedLuts([path], false);
        Assert.True(File.Exists(Path.Combine(library.FullName, "Drop.cube")));
        Assert.True(File.Exists(path));
        Assert.Equal(Loc.F($"已将 {1} 个 .cube 加入用户 LUT 库。"), vm.StatusText);
        var dialog = new PreferencesDialog(initialCategory: PreferencesDialog.StorageCategory);
        try
        {
            dialog.Show();
            dialog.UpdateLayout();
            Assert.Contains(dialog.GetVisualDescendants().OfType<Button>(), b =>
                b.Name == "PreferencesManageLutLibraryButton" && b.IsEffectivelyVisible);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Relink_verifies_the_missing_file_before_relocating_the_roll()
    {
        string path = Cube("Original", "# Input: sRGB\n# Display: sRGB\n");
        using var vm = await PhaseBRoll.Open();
        var w = Show(vm);
        try
        {
            vm.ImportDroppedLut(path);
            vm.ApplyPrintLutToRoll();
            string replacement = Path.Combine(_root.FullName, "Moved.cube");
            File.Move(path, replacement);
            vm.RefreshPrintLuts();
            var missing = w.StockCards.Children.Cast<Button>().Single(b => ((CinemaStock)b.Tag!).Path == path);
            var relink = missing.ContextMenu!.Items.Cast<MenuItem>().Single(i => Equals(i.Header, Loc.T("重新关联 .cube…")));
            vm.RelinkCinemaLut(path, Cube("Other"));
            Assert.Equal(path, vm.ActiveCinemaLut);
            vm.PickLutFileAsync = _ => Task.FromResult<string?>(replacement);
            relink.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(replacement, vm.ActiveCinemaLut);
            Assert.All(vm.Frames, f => Assert.Equal(replacement, f.Params.CinemaDiSettings.DigitalCreativeLut));
            Assert.True(PrintLuts.IsCurrent(replacement));
        }
        finally { w.DataContext = null; w.Close(); PrintLuts.Forget(path); }
    }

    [Fact]
    public void Bad_format_and_io_failures_are_distinct()
    {
        string Badge(LutProbeStatus status) => PrintLutMetadata.EvaluateLutAvailability(
            new LutProbeResult(status, "test"), RenderWorkflowMode.CinemaDi, CinemaDiRenderBranch.FilmPrint, false).ShortBadge;
        Assert.Equal(Loc.T("格式错误"), Badge(LutProbeStatus.InvalidFormat));
        Assert.Equal(Loc.T("无法读取"), Badge(LutProbeStatus.ReadError));
    }

    [AvaloniaFact]
    public async Task Reset_grip_and_histogram_controls_are_discoverable()
    {
        using var vm = await PhaseBRoll.Open();
        var w = Show(vm);
        double shadow = vm.ClipShadowPercent, high = vm.ClipHighlightPercent;
        try
        {
            var grip = w.DiLeftSplitter;
            Assert.Equal(6, Math.Min(grip.Bounds.Width, grip.Bounds.Height));
            Assert.Contains(grip.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("gripPill"));
            Assert.Equal(Loc.T("重置面板尺寸"), grip.ContextMenu!.Items.Cast<MenuItem>().Single().Header);
            vm.RenderWorkflow = RenderWorkflowMode.Modern;
            w.UpdateLayout();
            Click(w.ClippingThresholdBtn);
            Assert.Same(w.ClippingBtn.ContextFlyout, w.ClippingThresholdBtn.Flyout);
            Assert.True(w.ClippingThresholdBtn.Flyout!.IsOpen);
            w.ClippingThresholdBtn.Flyout.Hide();
            vm.ShowClipping = true;
            vm.ClipShadowPercent = 5;
            vm.ClipHighlightPercent = 94;
            var histogram = w.ScopePlotHost.GetVisualDescendants().OfType<HistogramView>().Single();
            Assert.True(histogram.ShowClippingMarkers);
            Assert.Equal(5, histogram.ShadowClipPercent);
            Assert.Equal(94, histogram.HighlightClipPercent);
            var row = w.CreativeStrength;
            Assert.Equal(new Cursor(StandardCursorType.SizeWestEast).ToString(), row.FindControl<NumericUpDown>("Spin")!.Cursor?.ToString());
            row.Value = .42;
            row.FindControl<Button>("ResetDotBtn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(row.DefaultValue, row.Value);
        }
        finally
        {
            vm.ClipShadowPercent = shadow;
            vm.ClipHighlightPercent = high;
            w.DataContext = null;
            w.Close();
        }
    }
}
