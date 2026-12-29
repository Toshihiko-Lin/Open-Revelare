using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class Wave4CinemaTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("di-gallery-");

    public void Dispose()
    {
        foreach (string path in PrintLuts.InFolder(_dir.FullName)) PrintLuts.Forget(path);
        _dir.Delete(true);
    }

    private string Write(string name, string text)
    {
        string path = Path.Combine(_dir.FullName, name + ".cube");
        File.WriteAllText(path, text);
        return path;
    }

    private string Look(string name, string input, string output) => Write(name,
        $"TITLE \"{name}\"\n" + (input.Length == 0 ? "" : $"# Input: {input}\n")
        + (output.Length == 0 ? "" : $"# Display: {output}\n")
        + "LUT_3D_SIZE 2\n" + string.Join("\n", Enumerable.Repeat(".43 .41 .42", 8)));

    private static MainWindow Show(MainViewModel vm)
    {
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        var w = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        V4Wave2CinemaDiTests.ShowCinemaWindow(w);
        vm.SelectedDiNode = 2;
        w.UpdateLayout();
        return w;
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public async Task Inline_folder_actions_and_search_keep_cards_and_thumbnails_in_place()
    {
        using var vm = await PhaseBRoll.Open();
        var w = Show(vm);
        try
        {
            vm.RefreshPrintLuts(_dir.FullName);
            Assert.True(w.LutCategoryBar.IsEffectivelyVisible);
            Assert.True(w.LutSearchBox.IsEffectivelyVisible);
            Click(w.LutCategoryBar.Children.OfType<Button>().Single(b => b.Name == "AddLutFolderBtn"));
            Assert.True(w.LutFolderEditBar.IsVisible);
            w.LutFolderNameInput.Text = "Empty";
            w.LutFolderNameInput.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Assert.False(w.LutFolderEditBar.IsVisible);
            Assert.True(Directory.Exists(Path.Combine(_dir.FullName, "Empty")));
            Assert.Equal("folder:Empty", vm.SelectedLutCategoryKey);
            Assert.Contains(vm.LutCategories, c => c.Key == "folder:Empty" && c.Count == 0);
            vm.RefreshPrintLuts(_dir.FullName);
            Assert.Equal("folder:Empty", vm.SelectedLutCategoryKey);

            Button FolderChip() => w.LutCategoryBar.Children.OfType<Button>()
                .Single(b => b.Content?.ToString() == "Empty (0)");
            var rename = FolderChip().ContextMenu!.Items.Cast<MenuItem>().First();
            rename.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal("Empty", w.LutFolderNameInput.Text);
            w.LutFolderNameInput.Text = "Renamed";
            Click(w.LutFolderConfirmBtn);
            Assert.Equal("folder:Renamed", vm.SelectedLutCategoryKey);
            Assert.False(Directory.Exists(Path.Combine(_dir.FullName, "Empty")));
            var renamed = w.LutCategoryBar.Children.OfType<Button>().Single(b => b.Content?.ToString() == "Renamed (0)");
            renamed.ContextMenu!.Items.Cast<MenuItem>().ElementAt(1).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.DoesNotContain("Renamed", vm.UserLutFolders);
            Assert.Empty(vm.SelectedLutCategoryKey);

            string path = Look("Warm", "Rec.709", "Rec.709");
            Assert.True(vm.MoveOrCopyLutToCategory(path, "Looks", copy: false));
            var cards = w.StockCards.Children.Cast<Button>().ToArray();
            var previews = vm.CinemaLutPreviews;
            w.LutSearchBox.Text = "looks";
            Assert.Equal("looks", vm.LutSearchQuery);
            Assert.True(cards[0].IsVisible);
            Assert.True(cards[1].IsVisible);
            w.LutSearchBox.Text = "WARM";
            Assert.True(cards[1].IsVisible);
            w.LutSearchBox.Text = "no matches";
            Assert.True(cards[0].IsVisible);
            Assert.False(cards[1].IsVisible);
            Assert.Equal(cards, w.StockCards.Children.Cast<Button>());
            Assert.Same(previews, vm.CinemaLutPreviews);
            Assert.Equal(vm.CinemaStocks.Length, cards.Length);

            Click(w.LutCategoryBar.Children.OfType<Button>().Single(b => b.Name == "AddLutFolderBtn"));
            w.LutFolderNameInput.Text = "Cancelled";
            w.LutFolderNameInput.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Assert.False(w.LutFolderEditBar.IsVisible);
            Assert.False(Directory.Exists(Path.Combine(_dir.FullName, "Cancelled")));
        }
        finally { w.DataContext = null; w.Close(); }
    }

    [AvaloniaFact]
    public async Task Moving_and_renaming_luts_preserves_live_and_all_roll_references()
    {
        using var vm = await PhaseBRoll.Open();
        var w = Show(vm);
        try
        {
            string path = Look("Active", "Rec.709", "Rec.709 Gamma 2.4");
            vm.RefreshPrintLuts(_dir.FullName);
            vm.SelectCinemaCard(vm.CinemaStocks.Single(s => s.Path == path));
            Assert.Equal(path, vm.ActiveCinemaLut);
            foreach (var frame in vm.Frames)
            {
                frame.Params.CinemaDiSettings.PrintLut = path;
                frame.Params.CinemaDiSettings.DigitalCreativeLut = path;
            }
            typeof(MainViewModel).GetField("_storedPrintLut", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(vm, path);
            ((CinemaDiModeSettings)typeof(MainViewModel).GetField("_cinemaDiSettings", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(vm)!).PrintLut = path;
            Assert.True(vm.CreateLutFolder("Looks"));
            Assert.Equal("folder:Looks", vm.SelectedLutCategoryKey);
            vm.RefreshPrintLuts(_dir.FullName);
            Assert.Equal("folder:Looks", vm.SelectedLutCategoryKey);
            Assert.False(vm.DeleteEmptyLutFolder(".."));

            var rootCard = w.StockCards.Children.Cast<Button>().Single(b => ((CinemaStock)b.Tag!).Path == path);
            var move = rootCard.ContextMenu!.Items.Cast<MenuItem>().First();
            Assert.False(move.Items.Cast<MenuItem>().First().IsEnabled);
            move.Items.Cast<MenuItem>().Single(i => i.Header?.ToString() == "Looks")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            string moved = Path.Combine(_dir.FullName, "Looks", "Active.cube");
            Assert.Equal(moved, vm.ActiveCinemaLut);
            Assert.False(File.Exists(path));
            Assert.All(vm.Frames, frame =>
            {
                Assert.Equal(moved, frame.Params.CinemaDiSettings.PrintLut);
                Assert.Equal(moved, frame.Params.CinemaDiSettings.DigitalCreativeLut);
            });
            Assert.False(vm.DeleteEmptyLutFolder("Looks"));
            Assert.Contains("非空", vm.StatusText);
            Assert.True(vm.RenameLutFolder("Looks", "Renamed / Nested"));
            string renamed = Path.Combine(_dir.FullName, "Renamed", "Nested", "Active.cube");
            Assert.Equal(renamed, vm.ActiveCinemaLut);
            Assert.Equal(renamed, vm.RenderParamsForTest().CinemaDiSettings.PrintLut);
            Assert.All(vm.Frames, frame =>
            {
                Assert.Equal(renamed, frame.Params.CinemaDiSettings.PrintLut);
                Assert.Equal(renamed, frame.Params.CinemaDiSettings.DigitalCreativeLut);
            });
            Assert.NotNull(PrintLuts.ResolveCreative(renamed, vm.RenderParamsForTest().CinemaDiSettings.DigitalCreativeContract));
        }
        finally { w.DataContext = null; w.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task External_import_can_copy_into_the_selected_empty_folder(bool creative)
    {
        using var vm = await PhaseBRoll.Open();
        var external = Directory.CreateTempSubdirectory("external-lut-");
        string source = Path.Combine(external.FullName, "draft.cube");
        File.WriteAllText(source, "TITLE \"Draft\"\nLUT_3D_SIZE 2\n" + string.Join("\n", Enumerable.Repeat(".4 .4 .4", 8)));
        var w = Show(vm);
        try
        {
            vm.RefreshPrintLuts(_dir.FullName);
            if (!creative) vm.CinemaBranch = CinemaDiRenderBranch.FilmPrint;
            Assert.True(vm.CreateLutFolder("Imported"));
            vm.PickLutFileAsync = _ => Task.FromResult<string?>(source);
            await vm.PickCinemaLutAsync();
            Assert.True(vm.HasLutImport);
            Assert.True(w.CopyLutToLibraryCheck.IsVisible);
            Assert.Contains("Imported", vm.CopyImportedLutLabel);
            Assert.False(vm.CopyImportedLutToLibrary);
            vm.CreativeInputIndex = 0;
            vm.ConfirmCineonInput = true;
            vm.PrintLutOutputIndex = 0;
            w.CopyLutToLibraryCheck.IsChecked = true;
            Assert.True(vm.CopyImportedLutToLibrary);
            vm.ConfirmLutImport();
            Assert.False(vm.HasLutImport);
            string copied = Path.Combine(_dir.FullName, "Imported", "draft.cube");
            Assert.Equal(copied, vm.ActiveCinemaLut);
            Assert.Equal("folder:Imported", vm.SelectedLutCategoryKey);
            Assert.True(File.Exists(source));
            Assert.Equal(File.ReadAllText(source), File.ReadAllText(copied));
            Assert.True(PrintLuts.IsCurrent(copied));
            Assert.False(vm.CopyImportedLutToLibrary);
            Assert.False(vm.CanCopyImportedLutToLibrary);
        }
        finally { w.DataContext = null; w.Close(); external.Delete(true); }
    }

    [AvaloniaFact]
    public async Task Folder_chips_filter_in_place_and_keep_the_pure_engine_visible()
    {
        using var vm = await PhaseBRoll.Open();
        var w = Show(vm);
        try
        {
            Look("Root", "Rec.709", "Rec.709");
            var nested = _dir.CreateSubdirectory("Kodak/2383");
            string path = Path.Combine(nested.FullName, "look.cube");
            File.Move(Look("Warm", "Rec.709", "Rec.709"), path);
            vm.RefreshPrintLuts(_dir.FullName);
            w.UpdateLayout();
            Assert.Contains("Kodak / 2383 / Warm", vm.PrintLutNames);
            Assert.Contains("Root", vm.PrintLutNames);
            Assert.True(vm.ShowLutCategories);
            Assert.Equal(2, vm.LutCategories[0].Count);
            Assert.True(w.CinemaOpenLutFolderBtn.IsEffectivelyVisible);
            Assert.True(w.LutCategoryBar.IsEffectivelyVisible);
            Assert.Contains(w.LutCategoryBar.Children.OfType<Button>(), chip => chip.Content?.ToString()?.StartsWith("全部 (", StringComparison.Ordinal) == true);
            Assert.Contains(w.LutCategoryBar.Children.OfType<Button>(), chip => chip.Content?.ToString()?.StartsWith("我的 LUT (", StringComparison.Ordinal) == true);
            var cards = w.StockCards.Children.Cast<Button>().ToArray();
            Assert.Equal(vm.CinemaStocks.Length, cards.Length);
            Button nestedCard = cards.Single(card => ((CinemaStock)card.Tag!).Path == path);
            Assert.Equal("Warm", ((CinemaStock)nestedCard.Tag!).Name);
            var tag = (TextBlock)((StackPanel)nestedCard.Content!).Children[3];
            Assert.True(tag.IsVisible);
            Assert.Contains("Kodak / 2383", ToolTip.GetTip(nestedCard)?.ToString());
            Button folderChip = w.LutCategoryBar.Children.OfType<Button>()
                .Single(chip => chip.Content?.ToString()?.StartsWith("Kodak / 2383 (", StringComparison.Ordinal) == true);
            Click(folderChip);
            Assert.All(cards, card => Assert.Equal(vm.MatchesLutCategory((CinemaStock)card.Tag!), card.IsVisible));
            Assert.True(nestedCard.IsVisible);
            Assert.False(tag.IsVisible);
            Assert.Same(nestedCard, w.StockCards.Children[((CinemaStock)nestedCard.Tag!).PickerIndex]);

            vm.CinemaBranch = CinemaDiRenderBranch.FilmPrint;
            w.UpdateLayout();
            Assert.True(w.LutCategoryBar.IsEffectivelyVisible);
            foreach (string label in new[] { "现代拷贝片", "历史拷贝片" })
                Assert.Contains(w.LutCategoryBar.Children.OfType<Button>(), chip => chip.Content?.ToString()?.StartsWith(label + " (", StringComparison.Ordinal) == true);
            cards = w.StockCards.Children.Cast<Button>().ToArray();
            Assert.Equal(vm.CinemaStocks.Length, cards.Length);
            Assert.All(cards, card => Assert.Equal(vm.MatchesLutCategory((CinemaStock)card.Tag!), card.IsVisible));

            vm.CinemaBranch = CinemaDiRenderBranch.DigitalCinema;
            w.UpdateLayout();
            cards = w.StockCards.Children.Cast<Button>().ToArray();
            Assert.Equal(vm.CinemaStocks.Length, cards.Length);
            Assert.Equal("__none__", ((CinemaStock)cards[0].Tag!).CategoryKey);
            Assert.True(cards[0].IsVisible);
            Assert.Contains(w.LutCategoryBar.Children.OfType<Button>(), chip => chip.Content?.ToString()?.StartsWith("Kodak / 2383 (", StringComparison.Ordinal) == true);
            Assert.All(cards, card => Assert.Equal(vm.MatchesLutCategory((CinemaStock)card.Tag!), card.IsVisible));

            File.Delete(path);
            File.Delete(Path.Combine(_dir.FullName, "Root.cube"));
            vm.RefreshPrintLuts(_dir.FullName);
            w.UpdateLayout();
            Assert.True(vm.ShowLutCategories);
            Assert.True(w.LutCategoryBar.IsEffectivelyVisible);
            Assert.True(w.LutSearchBox.IsEffectivelyVisible);
            Assert.Contains(vm.LutCategories, chip => chip.Key == "folder:Kodak / 2383" && chip.Count == 0);
            vm.CinemaBranch = CinemaDiRenderBranch.FilmPrint;
            w.UpdateLayout();
            Assert.True(vm.ShowLutCategories);
            Assert.True(w.LutCategoryBar.IsEffectivelyVisible);
            Assert.Equal(vm.CinemaStocks.Length, w.StockCards.Children.Count);
        }
        finally { w.DataContext = null; w.Close(); }
    }

    [AvaloniaFact]
    public async Task Graph_names_required_nodes_and_legacy_notice_follow_the_active_engine()
    {
        using var vm = await PhaseBRoll.Open();
        var w = Show(vm);
        try
        {
            static void Label(Control card, string expected) =>
                Assert.Contains(card.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Loc.T(expected));
            Label(w.DiCard00, "01 底片校准");
            Label(w.DiCard01, "02 Cineon 配光");
            Label(w.PrinterLightDeck, "02 Cineon 配光");
            Label(w.DiCard02, "03 成像");
            Assert.Equal(Loc.T("03 成像"), w.StockTab.Content);
            Label(w.DiCard03, "04 输出微调");
            Assert.Equal(Loc.T("04 输出微调"), w.TrimTab.Content);
            Assert.Equal(Loc.T("前置必经节点，不可旁路"), ToolTip.GetTip(w.DiPower00));
            Assert.Equal(Loc.T("必经成像节点 · 按 L 检视进入前的 Cineon Log 灰片"), ToolTip.GetTip(w.DiCard02));
            Assert.Equal(Loc.T("同时旁路 02 配光与 04 输出微调（保留 03 成像）"), ToolTip.GetTip(w.SkipAll));
            Assert.False(w.DiModified02.IsVisible);
            Assert.Equal("ACES 2", w.DiStatus02.Text);
            Assert.False(w.LegacyDigitalNotice.IsVisible);
            vm.SelectedDiNode = 3;
            Click(w.DiStage00);
            Assert.True(vm.IsFilmCalibrationOpen);
            vm.EnterDevelop();
            Assert.Equal(3, vm.SelectedDiNode);
            Assert.True(w.TrimTab.IsChecked);
            vm.ShowCineonLogView();
            Assert.False(w.DiModified02.IsVisible);
            vm.HideCineonLogView();
            vm.PrintLutIndex = 1;
            Assert.True(w.DiModified02.IsVisible);
            Assert.Equal(vm.PrintLutNames[1].Replace("Rec709 ", ""), w.DiStatus02.Text);
            vm.SelectedDiNode = 2;
            var p = vm.CurrentFrame!.Params.Clone();
            p.CinemaDiSettings.SwitchBranch(CinemaDiRenderBranch.DigitalCinema);
            p.CinemaDiSettings.DigitalDrt = DigitalCinemaDrt.ClassicV1;
            p.CinemaDiSettings.LegacyDigital = false; // Already-saved projects can have a stale flag.
            typeof(MainViewModel).GetMethod("LoadParams", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, [p]);
            Assert.True(w.LegacyDigitalNotice.IsEffectivelyVisible);
            Assert.Contains("Classic", w.DiStatus02.Text);
            Assert.Equal(Loc.T("无（纯 Classic）"), vm.CinemaStocks[0].Name);
        }
        finally { w.DataContext = null; w.Close(); }
    }

    [AvaloniaFact]
    public async Task Cards_show_every_file_and_render_only_compatible_confirmed_looks()
    {
        string rec = Look("Teal", "Rec.709", "Rec.709 Gamma 2.4");
        string pq = Look("Gold", "Rec.2020 PQ", "Rec.2100 ST2084");
        string cineon = Look("Stock", "Cineon", "sRGB");
        string one = Write("One", "LUT_1D_SIZE 4\n");
        string log = Look("Log", "ARRI LogC", "sRGB");
        string bad = Write("Bad", "LUT_3D_SIZE 2\n0 0 0");
        string plain = Look("User", "", "");
        using var vm = await PhaseBRoll.Open();
        var w = Show(vm);
        try
        {
            vm.RefreshPrintLuts(_dir.FullName);
            Button Card(string path) => w.StockCards.Children.Cast<Button>().Single(b => ((CinemaStock)b.Tag!).Path == path);
            void Check(string path, bool enabled, string? badge = null, string? detail = null)
            {
                Button card = Card(path);
                Assert.True(card.IsEnabled);
                Assert.True(card.Focusable);
                Assert.Equal(!enabled, card.Classes.Contains("unavailable"));
                if (!enabled)
                {
                    Assert.Equal(1, card.Opacity);
                    string before = vm.ActiveCinemaLut;
                    Click(card);
                    Assert.Equal(before, vm.ActiveCinemaLut);
                    Assert.Equal(((CinemaStock)card.Tag!).Availability.DetailReason, vm.StatusText);
                }
                if (badge != null) Assert.Contains(card.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Loc.T(badge));
                if (detail != null) Assert.Contains(Loc.T(detail), ToolTip.GetTip(card)?.ToString());
                var preview = card.GetVisualDescendants().OfType<Image>().Single();
                Assert.Equal(enabled && badge == null, preview.Source != null);
                if (!enabled) Assert.Null(vm.CinemaLutPreviews[w.StockCards.Children.IndexOf(card)]);
            }
            async Task Gallery()
            {
                await vm.EnsureCinemaLutPreviewsForTestAsync();
                Dispatcher.UIThread.RunJobs();
                w.UpdateLayout();
                Check(one, false, "不支持 1D", "不支持 1D LUT，请使用 3D .cube 文件");
                Check(log, false, Loc.F($"不支持 {PrintLutMetadata.Read(log).DeclaredInputText}"), "ARRI LogC");
                Check(bad, false, "格式错误", "LUT_3D_SIZE");
                Check(plain, true, "需确认契约");
            }
            await Gallery();
            Assert.True(w.CinemaRefreshLutBtn.IsEffectivelyVisible);
            Assert.Contains("chosen", Card("").Classes);
            Check(rec, true);
            Check(cineon, false, "仅限模拟拷贝片");
            Check(pq, false, "仅限 HDR");
            vm.PickLutFileAsync = _ => Task.FromResult<string?>(cineon);
            Click(w.CinemaImportLutBtn);
            Assert.Contains("Cineon", vm.StatusText);
            Assert.False(vm.HasLutImport);
            vm.PickLutFileAsync = _ => Task.FromResult<string?>(rec);
            Click(w.CinemaImportLutBtn);
            Assert.False(vm.IsFilmPrint);
            Assert.Equal(rec, vm.RenderParamsForTest().CinemaDiSettings.DigitalCreativeLut);
            Assert.Equal("ACES 2 · Teal", w.DiStatus02.Text);
            Assert.True(w.CreativeStrength.IsVisible);
            vm.DigitalCreativeLutStrength = .35;
            Assert.Equal(.35, vm.RenderParamsForTest().CinemaDiSettings.DigitalCreativeLutStrength);
            vm.HdrEnabled = true;
            await Gallery();
            Check(rec, false, "仅限 SDR");
            Check(pq, true);
            Assert.Contains(Loc.T("LUT 不适用于当前模式"), w.DiStatus02.Text);
            Click(Card(pq));
            Assert.False(vm.HasLutImport);
            Assert.Equal(pq, vm.RenderParamsForTest().CinemaDiSettings.DigitalCreativeLut);
            Assert.Equal(1000, vm.RenderParamsForTest().CinemaDiSettings.DigitalCreativeContract!.MasterPeakNits);

            string custom = Look("Custom", "Rec.2020 PQ", "");
            vm.PickLutFileAsync = _ => Task.FromResult<string?>(custom);
            await vm.PickCinemaLutAsync();
            Assert.True(vm.HasLutImport);
            Assert.False(vm.NeedsCreativeInput);
            vm.PrintLutOutputIndex = 3;
            Assert.True(vm.IsPqDraft);
            vm.LutMasterPeak = 800;
            vm.ConfirmLutImport();
            Assert.Equal(800, vm.RenderParamsForTest().CinemaDiSettings.DigitalCreativeContract!.MasterPeakNits);
            vm.CinemaBranch = CinemaDiRenderBranch.FilmPrint;
            foreach (bool hdr in new[] { true, false })
            {
                vm.HdrEnabled = hdr;
                await Gallery();
                Check(rec, false, "仅限数字电影");
                Check(pq, false, "仅限数字电影");
                Check(cineon, true);
                Assert.All(w.StockCards.Children.Cast<Button>().Where(b => PrintLuts.IsBuiltin(((CinemaStock)b.Tag!).Path)),
                    b => Assert.True(b.IsEnabled));
            }
            vm.CinemaBranch = CinemaDiRenderBranch.DigitalCinema;
            Click(Card(plain));
            Assert.True(vm.NeedsCreativeInput);
            Assert.Equal(-1, vm.CreativeInputIndex);
            vm.PrintLutOutputIndex = 2;
            vm.ConfirmLutImport();
            Assert.True(vm.HasLutImport);
            vm.CreativeInputIndex = 1;
            vm.ConfirmLutImport();
            Assert.False(vm.HasLutImport);
            Assert.Equal("Srgb", vm.RenderParamsForTest().CinemaDiSettings.DigitalCreativeContract!.Input);
            Assert.False(vm.IsFilmPrint);
            await vm.EnsureCinemaLutPreviewsForTestAsync();
            File.Delete(plain);
            vm.RefreshPrintLuts(_dir.FullName);
            await vm.EnsureCinemaLutPreviewsForTestAsync();
            w.UpdateLayout();
            Check(plain, false, "文件缺失");
            Assert.False(vm.CanExportTargets([vm.CurrentFrame!], ExportDeliveryIntent.Finished, out _));
            Click(Card(""));
            Assert.Empty(vm.RenderParamsForTest().CinemaDiSettings.DigitalCreativeLut);
            PrintLuts.Forget(plain);
        }
        finally { w.DataContext = null; w.Close(); }
    }

    [Fact]
    public async Task Recovery_checks_the_creative_contract_before_relinking()
    {
        string original = Look("External", "sRGB", "sRGB");
        string project = Path.Combine(_dir.FullName, "roll.ncproj");
        var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, CinemaDiSettings = new() };
        var di = p.CinemaDiSettings;
        di.DigitalCreativeLut = original;
        di.DigitalCreativeContract = PrintLuts.ConfirmCreativeImport(CubeLut.Load(original), LutInputEncoding.Srgb, LutOutputEncoding.Srgb);
        Project.Save(project, new Project.Data { Frames = [new() { SourcePath = PhaseBRoll.Source(), Params = p }] });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await PhaseBRoll.Settle(vm);
        var other = _dir.CreateSubdirectory("moved");
        string candidate = Path.Combine(other.FullName, Path.GetFileName(original));
        var bytes = File.ReadAllBytes(original);
        File.Move(original, candidate);
        File.AppendAllText(candidate, "\n# replaced");
        Assert.True(vm.HasProjectDependencyWarning);
        await vm.RestoreProjectReferencesAsync(other.FullName);
        Assert.Equal(original, Project.Load(project).Frames[0].Params.CinemaDiSettings.DigitalCreativeLut);
        File.WriteAllBytes(candidate, bytes);
        await vm.RestoreProjectReferencesAsync(other.FullName);
        await PhaseBRoll.Settle(vm);
        Assert.False(vm.HasProjectDependencyWarning, vm.StatusText);
        Assert.Equal(candidate, vm.RenderParamsForTest().CinemaDiSettings.DigitalCreativeLut);
        PrintLuts.Forget(candidate);
        PrintLuts.Forget(original);
    }

    [AvaloniaFact]
    public async Task Standard_picker_keeps_unavailable_items_and_rejects_selection()
    {
        Look("Display", "sRGB", "sRGB");
        Look("HdrPrint", "Cineon", "Rec.2020 PQ");
        Write("Bad", "broken");
        string source = PhaseBRoll.Source();
        string project = Path.ChangeExtension(source, "ncproj");
        Project.Save(project, new Project.Data
        {
            ColorPipelineVersion = ColorPipelineVersion.ManagedV2,
            Meta = new() { InputType = "tiff", TiffIsLinear = true },
            Frames = [new() { SourcePath = source, Params = new() }]
        });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await PhaseBRoll.Settle(vm);
        vm.RefreshPrintLuts(_dir.FullName);
        foreach (string name in new[] { "Display", "HdrPrint", "Bad" })
        {
            int index = vm.PrintLutNames.IndexOf(name);
            Assert.True(index > 0);
            Assert.False(vm.PrintLutItems[index].IsAvailable);
            Assert.NotEmpty(vm.PrintLutItems[index].DetailReason);
            vm.PrintLutIndex = index;
            Assert.Equal(0, vm.PrintLutIndex);
        }
        vm.HdrEnabled = true;
        Assert.True(vm.PrintLutItems[vm.PrintLutNames.IndexOf("HdrPrint")].IsAvailable);
        vm.HdrEnabled = false;
        await PhaseBRoll.Settle(vm);
        vm.EnterDevelop();
        var w = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        try
        {
            V4Wave2CinemaDiTests.ShowCinemaWindow(w);
            w.RenderSummaryButton.Flyout!.ShowAt(w.RenderSummaryButton);
            Dispatcher.UIThread.RunJobs();
            var picker = w.LookLutPicker;
            picker.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            int i = vm.PrintLutNames.IndexOf("Display");
            picker.ScrollIntoView(i);
            Dispatcher.UIThread.RunJobs();
            var item = Assert.IsType<ComboBoxItem>(picker.ContainerFromIndex(i));
            Assert.False(item.IsEnabled);
            Assert.Equal(vm.PrintLutItems[i].DetailReason, ToolTip.GetTip(item));
            picker.IsDropDownOpen = false;
            w.RenderSummaryButton.Flyout.Hide();
        }
        finally { w.DataContext = null; w.Close(); }
    }
}
