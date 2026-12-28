using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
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
    public async Task Graph_names_required_nodes_and_legacy_notice_follow_the_active_engine()
    {
        using var vm = await PhaseBRoll.Open();
        var w = Show(vm);
        try
        {
            static void Label(Control card, string expected) =>
                Assert.Contains(card.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Loc.T(expected));
            Label(w.DiCard00, "00 底片校准");
            Label(w.DiCard01, "01 Cineon 配光");
            Label(w.PrinterLightDeck, "01 Cineon 配光");
            Label(w.DiCard03, "03 输出微调");
            Assert.Equal(Loc.T("03 输出微调"), w.TrimTab.Content);
            Assert.Equal(Loc.T("前置必经节点，不可旁路"), ToolTip.GetTip(w.DiPower00));
            Assert.Equal(Loc.T("必经成像节点 · 按 L 检视进入前的 Cineon Log 灰片"), ToolTip.GetTip(w.DiCard02));
            Assert.Equal(Loc.T("同时旁路 01 配光与 03 输出微调（保留 02 成像）"), ToolTip.GetTip(w.SkipAll));
            Assert.True(w.DiModified02.IsVisible);
            Assert.Equal("ACES 2", w.DiStatus02.Text);
            Assert.False(w.LegacyDigitalNotice.IsVisible);
            vm.SelectedDiNode = 3;
            Click(w.DiStage00);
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
            p.CinemaDiSettings.LegacyDigital = true;
            typeof(MainViewModel).GetMethod("LoadParams", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, [p]);
            Assert.True(w.LegacyDigitalNotice.IsEffectivelyVisible);
            Assert.Contains("Classic", w.DiStatus02.Text);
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
                Assert.Equal(enabled, card.IsEnabled);
                Assert.Equal(!enabled, card.Classes.Contains("unavailable"));
                if (!enabled) Assert.InRange(card.Opacity, .4, .5);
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
                Check(bad, false, "文件损坏", "LUT_3D_SIZE");
                Check(plain, true, "需确认契约");
            }
            await Gallery();
            Assert.True(w.CinemaRefreshLutBtn.IsEffectivelyVisible);
            Assert.Contains("chosen", Card("").Classes);
            Check(rec, true);
            Check(cineon, false, "仅限模拟拷贝片");
            Check(pq, false, "仅限 HDR");
            vm.PickFileAsync = () => Task.FromResult<string?>(cineon);
            Click(w.CinemaImportLutBtn);
            Assert.Contains("Cineon", vm.StatusText);
            Assert.False(vm.HasLutImport);
            vm.PickFileAsync = () => Task.FromResult<string?>(rec);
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
            Assert.True(vm.IsPqDraft);
            Assert.False(vm.NeedsCreativeInput);
            Assert.False(vm.CanEditPrintLutContract);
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
