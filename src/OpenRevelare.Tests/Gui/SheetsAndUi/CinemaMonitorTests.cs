using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class CinemaMonitorTests
{
    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static T Field<T>(MainViewModel vm, string name) => (T)typeof(MainViewModel)
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;

    [AvaloniaFact]
    public async Task Folder_categories_filter_digital_cards_without_hiding_the_pure_engine()
    {
        var dir = Directory.CreateTempSubdirectory("cinema-monitor-lut-folders-");
        string root = Path.Combine(dir.FullName, "root.cube");
        string nested = Path.Combine(dir.FullName, "Resolve", "Film", "look.cube");
        Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
        const string cube = "TITLE \"Monitor LUT\"\nLUT_3D_SIZE 2\n" +
            "0 0 0\n0 0 0\n0 0 0\n0 0 0\n0 0 0\n0 0 0\n0 0 0\n0 0 0\n";
        File.WriteAllText(root, cube.Replace("Monitor LUT", "Root LUT", StringComparison.Ordinal));
        File.WriteAllText(nested, cube);

        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.RefreshPrintLuts(dir.FullName);
        var window = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        try
        {
            V4Wave2CinemaDiTests.ShowCinemaWindow(window);
            window.UpdateLayout();

            Assert.True(window.CinemaOpenLutFolderBtn.IsEffectivelyVisible);
            Assert.True(window.LutCategoryBar.IsEffectivelyVisible);
            Assert.Contains("Resolve / Film / Monitor LUT", vm.PrintLutNames);
            var cards = window.StockCards.Children.Cast<Button>().ToArray();
            Assert.Equal(vm.CinemaStocks.Length, cards.Length);
            Assert.Equal("__none__", ((CinemaStock)cards[0].Tag!).CategoryKey);
            Assert.True(cards[0].IsVisible);
            Button nestedCard = cards.Single(card => ((CinemaStock)card.Tag!).Path == nested);
            var folderTag = (TextBlock)((StackPanel)nestedCard.Content!).Children[3];
            Assert.True(folderTag.IsVisible);

            Button folderChip = window.LutCategoryBar.Children.OfType<Button>()
                .Single(chip => chip.Content?.ToString()?.StartsWith("Resolve / Film (", StringComparison.Ordinal) == true);
            Click(folderChip);
            cards = window.StockCards.Children.Cast<Button>().ToArray();
            Assert.Equal(vm.CinemaStocks.Length, cards.Length);
            Assert.True(cards[0].IsVisible);
            Assert.False(cards.Single(card => ((CinemaStock)card.Tag!).Path == root).IsVisible);
            Assert.True(cards.Single(card => ((CinemaStock)card.Tag!).Path == nested).IsVisible);
            Assert.False(folderTag.IsVisible);
            Assert.All(cards, card => Assert.Equal(vm.MatchesLutCategory((CinemaStock)card.Tag!), card.IsVisible));
        }
        finally
        {
            window.DataContext = null;
            window.Close();
            PrintLuts.Forget(root);
            PrintLuts.Forget(nested);
            dir.Delete(recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData("modern")]
    [InlineData("darkroom")]
    [InlineData("cinema_di")]
    public async Task V6_engine_matches_the_stock_card_and_upgrades_are_undoable(string workflow)
    {
        string source = PhaseBRoll.Source();
        string path = Path.ChangeExtension(source, "ncproj");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            version = 6, color_pipeline_version = 3,
            roll_meta = new { input_type = "tiff", tiff_is_linear = true, render_workflow = workflow },
            frames = new[]
            {
                new { source_path = source, print_exposure_ev = .3, print_lut = "" },
                new { source_path = PhaseBRoll.Source(), print_exposure_ev = -.2, print_lut = "" },
                new { source_path = PhaseBRoll.Source(), print_exposure_ev = .5, print_lut = CinemaDiModeSettings.DefaultStock }
            }
        }));
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(path);
        await PhaseBRoll.Settle(vm);
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        var w = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        try
        {
            V4Wave2CinemaDiTests.ShowCinemaWindow(w);
            void CheckEngine(bool classic)
            {
                Assert.Equal(classic ? DigitalCinemaDrt.ClassicV1 : DigitalCinemaDrt.Aces2V1,
                    vm.RenderParamsForTest().CinemaDiSettings.DigitalDrt);
                Assert.Equal(classic ? Loc.T("Classic（旧版）") : "ACES 2", w.DiStatus02.Text);
                var caption = classic ? Loc.T("无（纯 Classic）") : Loc.T("无（纯 ACES 2）");
                Assert.Contains(w.StockCards.Children[0].GetVisualDescendants().OfType<TextBlock>(), t => t.Text == caption);
                Assert.Equal(!classic, w.Aces2CinemaRefBtn.IsEffectivelyVisible);
                Assert.Equal(!classic, w.Aces2ModernDisplayBtn.IsEffectivelyVisible);
                Assert.Equal(classic, w.UpgradeDigitalButton.IsEffectivelyVisible);
                Assert.Equal(classic, w.UpgradeRollDigitalButton.IsEffectivelyVisible);
            }

            CheckEngine(workflow == "cinema_di");
            if (workflow != "cinema_di") return;
            Click(w.UpgradeDigitalButton);
            CheckEngine(false);
            Assert.Equal(DigitalCinemaDrt.ClassicV1, vm.Frames[1].Params.CinemaDiSettings.DigitalDrt);
            vm.Undo();
            CheckEngine(true);
            Click(w.UpgradeRollDigitalButton);
            CheckEngine(false);
            Click(w.Aces2CinemaRefBtn);
            Assert.True(vm.IsAces2CinemaReference);
            Assert.Equal(.3, vm.PrintExposureEv);
            vm.Undo();
            Assert.Equal(.3, vm.PrintExposureEv);
            Assert.Equal(-.2, vm.Frames[1].Params.PrintExposureEv);
            Assert.Equal(DigitalCinemaDrt.Aces2V1, vm.Frames[1].Params.CinemaDiSettings.DigitalDrt);
            Assert.Equal(CinemaDiRenderBranch.FilmPrint, vm.Frames[2].Params.CinemaDiSettings.RenderBranch);
            Assert.Equal(DigitalCinemaDrt.ClassicV1, vm.Frames[2].Params.CinemaDiSettings.DigitalDrt);
            vm.Undo();
            CheckEngine(true);
            Assert.Equal(DigitalCinemaDrt.ClassicV1, vm.Frames[1].Params.CinemaDiSettings.DigitalDrt);
            vm.Redo();
            CheckEngine(false);
            vm.HdrEnabled = true;
            Assert.True(w.Aces2ModernDisplayBtn.IsEffectivelyVisible);
            Click(w.Aces2CinemaRefBtn);
            Assert.Equal(Aces2ReferenceMode.CinemaReference, vm.RenderParamsForTest().CinemaDiSettings.Aces2Reference);
            vm.Undo();
            Assert.True(w.Aces2ModernDisplayBtn.IsChecked);
            vm.HdrEnabled = false;
            Assert.Equal(DigitalCinemaDrt.Aces2V1, vm.Frames[1].Params.CinemaDiSettings.DigitalDrt);
        }
        finally { w.DataContext = null; w.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(CinemaDiRenderBranch.DigitalCinema)]
    [InlineData(CinemaDiRenderBranch.FilmPrint)]
    public async Task Step_through_tracks_pixels_scopes_status_and_connections_without_editing_the_grade(
        CinemaDiRenderBranch branch)
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        var w = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        try
        {
            V4Wave2CinemaDiTests.ShowCinemaWindow(w);
            vm.CinemaBranch = branch;
            vm.AnalysisPlotIndex = 1;
            vm.ResetDiPrintGrade();
            Assert.Equal(Loc.T("直通"), w.DiStatus01.Text);
            vm.PrintExposureEv = .3;
            vm.SetPrinterLightsAtomic(2, -1, 0);
            vm.Saturation = .15;
            Assert.Equal($"EV {.3:+0.00} · 2/-1/0", w.DiStatus01.Text);
            Assert.Contains($"{.15:+0.00}", w.DiStatus03.Text);
            Click(w.DiPower01);
            Assert.Equal(Loc.T("已旁路"), w.DiStatus01.Text);
            Click(w.DiPower01);
            await PhaseBRoll.Settle(vm);

            var original = vm.RenderParamsForTest();
            var source = Field<WorkingFrame>(vm, "_previewWorking");
            const ColorPipelineVersion version = ColorPipelineVersion.DiV3;
            var density = Pipeline.PrepareFilm(source, original, version).Density.ToArray();
            var edit = Field<int>(vm, "_editVersion");
            using var cmm = new LittleCmsEngine();
            void CheckNode(DiNodeId node)
            {
                w.UpdateLayout();
                Assert.Equal(node, vm.DiMonitorNode);
                Assert.Equal((int)node, w.GraphWires.ActiveThroughNode);
                Assert.Equal(node <= DiNodeId.PrinterLights, w.LogProbe.IsVisible);
                Assert.Equal(node > DiNodeId.FilmCal, w.StepDiBackButton.IsEnabled);
                Assert.Equal(node < DiNodeId.OutputTrim, w.StepDiForwardButton.IsEnabled);
                for (int i = 0; i < 4; i++)
                {
                    Assert.Equal(i > (int)node, w.FindControl<Avalonia.Controls.Shapes.Rectangle>($"DiFrame0{i}")!.Classes.Contains("cut"));
                    Assert.Equal(i > (int)node, w.FindControl<TextBlock>($"DiStatus0{i}")!.Text == Loc.T("未进入此步"));
                    Assert.Equal(i == (int)node && vm.IsDiNodeTapActive, w.FindControl<Button>($"DiTap0{i}")!.Classes.Contains("tapped"));
                }
                Assert.False(vm.DiBypassNode03);
                Assert.Equal(.15, vm.Saturation);
                Assert.Equal(edit, Field<int>(vm, "_editVersion"));
                Assert.Equal(PreviewParametersKey.Render(original, version), PreviewParametersKey.Render(vm.RenderParamsForTest(), version));
                if (vm.ShowLogView)
                {
                    var expected = density.ToArray();
                    LogEncoding.ToCineonDi(expected, node == DiNodeId.FilmCal ? null : original);
                    var raw = Field<ImageBuffer>(vm, "_previewLogRaw");
                    Assert.Equal(expected, raw.Data);
                    Assert.True(vm.Waveform?.IsCineonLog);
                    Assert.Equal(WaveformData.FromCineonLog(raw).R, vm.Waveform!.R);
                }
                else
                {
                    var grade = original.Clone();
                    if (node == DiNodeId.PrintFilm) grade.ActiveFinish.Reset();
                    var expected = Pipeline.Render(source, grade, version, cmm);
                    Assert.Equal(expected.Pixels.Data, Field<RenderedFrame>(vm, "_previewRenderedFrame").Pixels.Data);
                    Assert.False(vm.Waveform?.IsCineonLog);
                }
            }

            Click(w.DiTap00);
            await vm.ScheduledRenderTask;
            CheckNode(DiNodeId.FilmCal);
            foreach (var node in new[] { DiNodeId.PrinterLights, DiNodeId.PrintFilm, DiNodeId.OutputTrim })
            {
                Click(w.StepDiForwardButton);
                await vm.ScheduledRenderTask;
                CheckNode(node);
            }
            Click(w.StepDiBackButton);
            await vm.ScheduledRenderTask;
            CheckNode(DiNodeId.PrintFilm);
            Click(w.DiTap02);
            Assert.False(vm.IsDiNodeTapActive);
            vm.ToggleLogView();
            Assert.Equal(DiNodeId.PrinterLights, vm.DiMonitorNode);
            vm.ToggleLogView();
            Assert.Equal(DiNodeId.OutputTrim, vm.DiMonitorNode);
            Click(w.DiTap01);
            Click(w.DiTap03);
            await vm.ScheduledRenderTask;
            CheckNode(DiNodeId.OutputTrim);
        }
        finally { w.DataContext = null; w.Close(); }
    }

    [AvaloniaFact]
    public async Task Monitoring_resets_on_context_changes_and_preserves_manual_bypass_during_inspection()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.Saturation = .2;
        vm.DiBypassNode03 = true;
        vm.SetDiMonitorNode(DiNodeId.FilmCal);
        vm.SetDiMonitorNode(DiNodeId.PrintFilm);
        Assert.True(vm.DiBypassNode03);
        Assert.False(vm.CanBypassDiNode(DiNodeId.OutputTrim));
        vm.StepDiForward();
        Assert.True(vm.PreviewBypass.Trim);
        vm.StepDiBack();
        vm.EnterFilmCalibration();
        Assert.Equal(DiNodeId.OutputTrim, vm.DiMonitorNode);
        Assert.False(vm.CanStepDiBack);
        vm.ExitFilmCalibration();
        vm.SetDiMonitorNode(DiNodeId.FilmCal);
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        Assert.False(vm.ShowLogView);
        Assert.Equal(DiNodeId.OutputTrim, vm.DiMonitorNode);
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.ToggleLogView();
        vm.CurrentFrame = vm.Frames[1];
        await PhaseBRoll.Settle(vm);
        Assert.Equal(DiNodeId.OutputTrim, vm.DiMonitorNode);
        Assert.False(vm.ShowLogView);
    }
}
