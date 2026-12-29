using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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

[Collection("Workbench controls")]
public sealed class R3Wave0P0FixesTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("r3-wave0-");

    public void Dispose()
    {
        foreach (var entry in PrintLuts.ScanUserFolder(_folder.FullName)) PrintLuts.Forget(entry.FullPath);
        _folder.Delete(true);
    }

    private static FilmSystemProfile Profile()
    {
        var inverse = ColorSpaces.Invert3(InputTransform.ToWorking(
            new double[,] { { .8, .25 }, { .12, .88 }, { .09, .025 } }, null)!);
        var patches = ColorChecker24.Patches.Select(p => ColorSpaces.Apply(inverse,
            p.AcesCg.Select(c => .07 * Math.Pow(c, -.62)).ToArray())).ToArray();
        return FilmSystemSolver.Solve(patches, SystemCalibrationDegree.PrimariesAndDensityChroma)
            with { Name = Guid.NewGuid().ToString("N") };
    }

    private string Cube(string name, string input = "Cineon", bool output = true, string code = ".42")
    {
        string path = Path.Combine(_folder.FullName, name + ".cube");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, $"TITLE \"{Path.GetFileName(name)}\"\n# Input: {input}\n"
            + (output ? "# Display: Rec.2100 ST2084\n" : "")
            + "LUT_3D_SIZE 2\n" + string.Join("\n", Enumerable.Repeat($"{code} {code} {code}", 8)));
        return path;
    }

    [AvaloniaFact]
    public async Task Locked_profile_switch_is_atomic_and_evidence_remains_accessible()
    {
        using var vm = await PhaseBRoll.Open();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        try
        {
            vm.EnterFilmCalibration();
            vm.LockCalibration();
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.CalibrationDetails.IsEffectivelyEnabled);
            Assert.False(window.CalibrationAutoButton.IsEffectivelyEnabled);
            var profile = Profile();
            var before = vm.Frames.Select(f => f.Params.Clone()).ToArray();
            bool stale = vm.NeedsRecalibration;
            vm.ApplyFilmSystemProfile(profile);
            Assert.Null(vm.ActiveFilmSystemProfile);
            Assert.True(vm.CalibrationLocked);
            Assert.Equal(stale, vm.NeedsRecalibration);
            Assert.Equal(Loc.T("底片校准已锁定，请先解锁后再修改。"), vm.StatusText);
            foreach (var (frame, saved) in vm.Frames.Zip(before))
            {
                Assert.Equal(saved.InputPrimaries, frame.Params.InputPrimaries);
                Assert.Equal(saved.InputWhitePoint, frame.Params.InputWhitePoint);
                Assert.Equal(saved.SystemDensityMatrix, frame.Params.SystemDensityMatrix);
            }
            var pending = window.ApplyFilmSystemProfileWithLockPromptAsync(vm, profile);
            var prompt = Assert.Single(window.OwnedWindows.OfType<InfoDialog>());
            Assert.False(prompt.ActionButton.IsDefault);
            prompt.Close();
            Assert.False(await pending);
            Assert.True(vm.CalibrationLocked);
            Assert.Null(vm.ActiveFilmSystemProfile);

            Assert.True(vm.TryApplyFilmSystemProfile(profile, unlockIfLocked: true));
            Assert.False(vm.CalibrationLocked);
            Assert.Equal(profile.Id, vm.ActiveFilmSystemProfile?.Id);
            Assert.All(vm.Frames, f => Assert.NotNull(f.Params.SystemDensityMatrix));
            vm.Undo();
            Assert.True(vm.CalibrationLocked);
            Assert.Null(vm.ActiveFilmSystemProfile);
            Assert.Equal(stale, vm.NeedsRecalibration);
        }
        finally { window.DataContext = null; window.Close(); }
    }

    [AvaloniaFact]
    public void Saved_chart_guards_empty_canvases_and_keeps_stale_evidence_without_saving()
    {
        var store = DeviceCalibrationDialog.SystemStore();
        var p = Profile() with { BaseDeviceProfileId = Guid.NewGuid().ToString("N") };
        store.Save(p);
        var dialog = new DeviceCalibrationDialog();
        T Get<T>(string name) where T : Control =>
            dialog.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        void Click(string name) => Get<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        dialog.Show();
        try
        {
            var library = Get<ListBox>("SystemProfileListBox");
            library.SelectedItem = library.Items.OfType<FilmSystemProfile>().Single(item => item.Id == p.Id);
            Dispatcher.UIThread.RunJobs();
            var device = Get<ComboBox>("BaseDeviceProfile");
            Assert.True(device.SelectedIndex > 0);
            Assert.Contains(p.BaseDeviceProfileId[..8], device.SelectedItem!.ToString());
            Assert.True(Get<TextBlock>("MissingBaseDeviceWarning").IsVisible);
            Click("SolveColorCheckerButton");
            Assert.Equal(Loc.T("原采集设备配置已缺失，请先恢复或重新选择采集设备。"), Get<TextBlock>("OperationStatus").Text);
            foreach (string kind in new[] { "Training", "Validation" })
            {
                Assert.False(Get<Button>($"Reset{kind}CornersButton").IsEnabled);
                Assert.False(Get<Button>($"Rotate{kind}CornersButton").IsEnabled);
                var canvas = Get<ColorCheckerCornerCanvas>(kind + "Corners");
                Assert.False(canvas.HasImage);
                canvas.ResetCorners();
                canvas.Rotate();
            }
            Assert.False(Get<Button>("RemoveValidationChartButton").IsEnabled);
            Assert.False(dialog.IsDirty);
            var swatches = Get<UniformGrid>("ColorCheckerSwatches");
            Assert.Equal(24, swatches.Children.Count);
            var summary = Get<TextBlock>("ColorCheckerValidation").Text;
            Get<ComboBox>("SystemCalibrationDegree").SelectedIndex = 0;
            Assert.True(dialog.IsDirty);
            Assert.True(Get<TextBlock>("ColorCheckerStaleNotice").IsVisible);
            device.SelectedIndex = 0;
            Assert.False(Get<TextBlock>("MissingBaseDeviceWarning").IsVisible);
            Click("SaveFilmSystemProfileButton");
            Assert.Equal(Loc.T("请运行色卡求解与验证。"), Get<TextBlock>("OperationStatus").Text);
            Assert.True(dialog.IsDirty);
            Assert.Equal(24, swatches.Children.Count);
            Assert.Equal(summary, Get<TextBlock>("ColorCheckerValidation").Text);
            Assert.Equal(p.BaseDeviceProfileId, store.LoadAll().Single(item => item.Id == p.Id).BaseDeviceProfileId);
        }
        finally
        {
            typeof(DeviceCalibrationDialog).GetField("_closingApproved", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(dialog, true);
            dialog.Close();
            store.Delete(p.Id);
        }
    }

    [Fact]
    public async Task Picker_uses_the_active_branch_and_distinct_titles()
    {
        Assert.Contains("Cineon", MainWindow.LutPickerTitle(false));
        Assert.Equal(Loc.T("选择显示域创意 LUT (.cube)"), MainWindow.LutPickerTitle(true));
        Assert.DoesNotContain("Cineon", MainWindow.LutPickerTitle(true));
        using var vm = new MainViewModel { RenderWorkflow = RenderWorkflowMode.CinemaDi };
        List<bool> calls = [];
        vm.PickLutFileAsync = creative => { calls.Add(creative); return Task.FromResult<string?>(null); };
        vm.CinemaBranch = CinemaDiRenderBranch.FilmPrint;
        await vm.PickCinemaLutAsync();
        vm.CinemaBranch = CinemaDiRenderBranch.DigitalCinema;
        await vm.PickCinemaLutAsync();
        Assert.Equal(new[] { false, true }, calls);
    }

    [AvaloniaFact]
    public void Standard_refresh_updates_library_and_rebuilds_on_return_to_di()
    {
        using var vm = new MainViewModel { RenderWorkflow = RenderWorkflowMode.CinemaDi };
        vm.RefreshPrintLuts(_folder.FullName);
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        Assert.False(vm.ShowPrintLutPicker);
        var dialog = new LutLibraryDialog(_folder.FullName, false, canSwitchToCinemaDi: false);
        dialog.Show();
        try
        {
            T Get<T>(string name) where T : Control => dialog.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
            Assert.True(Get<TextBlock>("LutLibraryEmptyState").IsVisible);
            string path = Cube(Path.Combine("Film", "Stock"));
            vm.RefreshPrintLuts(_folder.FullName);
            Assert.Equal(1, vm.UserLutCount);
            Assert.Equal(1, vm.UserLutFolderCount);
            Assert.Contains("Film", vm.UserLutFolders);
            Assert.Equal(path, Assert.Single(vm.ScanUserLutEntries()).FullPath);
            Get<Button>("LutLibraryRefreshButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            dialog.UpdateLayout();
            Assert.False(Get<TextBlock>("LutLibraryEmptyState").IsVisible);
            var list = Get<ListBox>("LutLibraryList");
            Assert.Single(list.Items);
            Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), text =>
                text.Text!.Contains(Loc.T("需确认派生 SDR")) && text.Text.Contains(Loc.T("仅限模拟拷贝片")));
            Assert.DoesNotContain(dialog.GetVisualDescendants(), c => c.Name == "LutLibraryUseInCinemaDiButton");
            vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
            Assert.Contains(vm.CinemaStocks, stock => stock.Path == path);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void Library_menu_opens_without_roll_and_di_action_is_opt_in()
    {
        using var vm = new MainViewModel { IsLibraryMode = true };
        vm.RefreshPrintLuts(_folder.FullName);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        try
        {
            Assert.Empty(vm.Frames);
            Assert.True(window.ManageLutLibraryMenuItem.IsEffectivelyEnabled);
            window.ManageLutLibraryMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var dialog = Assert.Single(window.OwnedWindows.OfType<LutLibraryDialog>());
            Assert.DoesNotContain(dialog.GetVisualDescendants(), c => c.Name == "LutLibraryUseInCinemaDiButton");
            Cube("Imported");
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, vm.UserLutCount);
            bool switched = false;
            var enabled = new LutLibraryDialog(_folder.FullName, true, true, () => switched = true);
            enabled.Show(window);
            enabled.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "LutLibraryUseInCinemaDiButton")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(switched);
            Assert.False(enabled.IsVisible);
        }
        finally { window.DataContext = null; window.Close(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Print_pq_confirmation_matches_monitor_and_contract(bool hdr)
    {
        var path = Cube("Stock");
        using var vm = new MainViewModel { RenderWorkflow = RenderWorkflowMode.CinemaDi, HdrEnabled = hdr };
        vm.CinemaBranch = CinemaDiRenderBranch.FilmPrint;
        vm.RefreshPrintLuts(_folder.FullName);
        var state = PrintLutMetadata.EvaluateLutAvailability(PrintLutMetadata.Read(path),
            vm.RenderWorkflow, vm.CinemaBranch, hdr);
        Assert.Equal(!hdr, state.RequiresDerivedSdr);
        Assert.Equal(!hdr, state.NeedsConfirmation);
        if (hdr) Assert.Equal(LutAvailability.Ready, state);
        else Assert.Equal(Loc.T("需确认派生 SDR"), state.ShortBadge);
        vm.PickLutFileAsync = _ => Task.FromResult<string?>(path);
        await vm.PickCinemaLutAsync();
        Assert.Equal(!hdr, vm.HasLutImport);
        if (!hdr)
        {
            Assert.True(vm.RequiresDerivedSdr);
            vm.ConfirmLutImport();
            Assert.True(vm.HasLutImport);
            Assert.NotEqual(path, vm.RenderParamsForTest().PrintLut);
            vm.ConfirmDerivedSdr = true;
            vm.ConfirmLutImport();
        }
        Assert.False(vm.HasLutImport);
        Assert.Equal(path, vm.RenderParamsForTest().PrintLut);
        Assert.Equal(!hdr, vm.RenderParamsForTest().CinemaDiSettings.ExternalContract!.DeriveSdr);
    }

    [Fact]
    public void Active_print_card_can_request_sdr_after_monitor_switch()
    {
        string path = Cube("Active");
        using var vm = new MainViewModel { RenderWorkflow = RenderWorkflowMode.CinemaDi, HdrEnabled = true };
        vm.CinemaBranch = CinemaDiRenderBranch.FilmPrint;
        vm.RefreshPrintLuts(_folder.FullName);
        CinemaStock Card() => vm.CinemaStocks.Single(stock => stock.Path == path);
        Assert.Equal(LutAvailability.Ready, Card().Availability);
        vm.SelectCinemaCard(Card());
        Assert.Equal(path, vm.RenderParamsForTest().PrintLut);
        vm.HdrEnabled = false;
        Assert.True(Card().Availability.RequiresDerivedSdr);
        vm.SelectCinemaCard(Card());
        Assert.True(vm.RequiresDerivedSdr);
        vm.HdrEnabled = true;
        Assert.True(vm.HasLutImport);
        Assert.False(vm.RequiresDerivedSdr);
        vm.HdrEnabled = false;
        Assert.True(vm.RequiresDerivedSdr);
        vm.ConfirmDerivedSdr = true;
        vm.ConfirmLutImport();
        Assert.Equal(LutAvailability.Ready, Card().Availability);
    }

    [Fact]
    public async Task Hdr_high_peak_print_and_undeclared_creative_output_allow_custom_peaks()
    {
        using var vm = new MainViewModel { RenderWorkflow = RenderWorkflowMode.CinemaDi, HdrEnabled = true };
        vm.RefreshPrintLuts(_folder.FullName);
        vm.CinemaBranch = CinemaDiRenderBranch.FilmPrint;
        string path = Cube("Bright", code: ".8");
        vm.PickLutFileAsync = _ => Task.FromResult<string?>(path);
        await vm.PickCinemaLutAsync();
        Assert.True(vm.HasLutImport);
        Assert.False(vm.RequiresDerivedSdr);
        vm.LutMasterPeak = 2000;
        vm.ConfirmLutImport();
        Assert.Equal(2000, vm.RenderParamsForTest().CinemaDiSettings.ExternalContract!.MasterPeakNits);
        vm.CinemaBranch = CinemaDiRenderBranch.DigitalCinema;
        path = Cube("Declared", "Rec.2020 PQ");
        await vm.PickCinemaLutAsync();
        Assert.False(vm.HasLutImport);
        Assert.Equal(path, vm.RenderParamsForTest().CinemaDiSettings.DigitalCreativeLut);
        Assert.Equal(1000, vm.RenderParamsForTest().CinemaDiSettings.DigitalCreativeContract!.MasterPeakNits);
        path = Cube("Custom", "Rec.2020 PQ", output: false);
        await vm.PickCinemaLutAsync();
        Assert.True(vm.HasLutImport);
        vm.PrintLutOutputIndex = 3;
        vm.LutMasterPeak = 800;
        vm.ConfirmLutImport();
        Assert.False(vm.HasLutImport);
        Assert.Equal(800, vm.RenderParamsForTest().CinemaDiSettings.DigitalCreativeContract!.MasterPeakNits);
    }
}
