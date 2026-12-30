using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BitMiracle.LibTiff.Classic;
using OpenRevelare.Application;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class CaptureImportTests : IDisposable
{
    private readonly string? _cameraId = Settings.Current.LastCameraCaptureProfileId, _scannerId = Settings.Current.LastScannerCaptureProfileId;
    private readonly CaptureWorkflowMode _cameraMode = Settings.Current.LastCameraCaptureMode, _scannerMode = Settings.Current.LastScannerCaptureMode;

    public CaptureImportTests()
    {
        Settings.Current.LastCameraCaptureProfileId = Settings.Current.LastScannerCaptureProfileId = null;
    }

    public void Dispose()
    {
        Settings.Current.LastCameraCaptureProfileId = _cameraId;
        Settings.Current.LastCameraCaptureMode = _cameraMode;
        Settings.Current.LastScannerCaptureProfileId = _scannerId;
        Settings.Current.LastScannerCaptureMode = _scannerMode;
        Settings.Save();
    }

    private readonly string _root = Directory.CreateDirectory(Path.Combine(TestDataIsolation.Root, $"capture-{Guid.NewGuid():N}")).FullName;
    private readonly DeviceCalibrationStore _store = new(Path.Combine(Settings.DataDir, "device-calibrations"));

    private DeviceCalibrationProfile Scanner(CaptureSignalState state = CaptureSignalState.LinearDeviceChannels)
    {
        string icc = Path.Combine(_root, $"{Guid.NewGuid():N}.icc");
        byte[] bytes = BuiltInColorProfiles.Srgb().IccBytes.ToArray();
        Encoding.ASCII.GetBytes("scnr").CopyTo(bytes, 12);
        File.WriteAllBytes(icc, bytes);
        var profile = new DeviceCalibrationProfile
        {
            Name = Guid.NewGuid().ToString("N"), DeviceModel = "Test scanner", Kind = CalibrationDeviceKind.Scanner,
            InputState = state, References = [DeviceCalibrationStore.Register(CalibrationReferenceRole.InputIcc, icc)],
        };
        _store.Save(profile);
        return profile;
    }

    private static void Select(ImportDialog dialog, DeviceCalibrationProfile profile)
    {
        dialog.CaptureExpander.IsExpanded = true;
        dialog.CaptureProfileChoice.SelectedItem = $"{profile.Name} · {profile.DeviceModel}";
        Assert.True(dialog.CaptureModeChoice.IsEnabled);
        Assert.Equal(1, dialog.CaptureModeChoice.SelectedIndex);
    }

    private static async Task WaitForCheck(ImportDialog dialog)
    {
        string checking = Loc.T("正在核验采集参考文件…");
        for (int i = 0; i < 500 && dialog.ReadyHint.Text == checking; i++) await Task.Delay(10);
        Assert.NotEqual(checking, dialog.ReadyHint.Text);
    }

    private static ImportDialog Dialog(string source) =>
        new([source], true, new ImportLensPreview(_ => Task.FromResult<ImportLensPreviewResult?>(null)));

    private static ImportConfig Accept(ImportDialog dialog)
    {
        Assert.True(dialog.OkBtn.IsEnabled, dialog.ReadyHint.Text);
        dialog.OkBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return Assert.IsType<ImportConfig>(dialog.Result);
    }

    private DeviceCalibrationProfile SaveOpticalProfile(DeviceCalibrationCapability capability, params CalibrationReferenceRole[] roles)
    {
        var references = roles.Select(role =>
        {
            string path = Path.Combine(_root, $"{Guid.NewGuid():N}-{role}.CR3");
            File.WriteAllText(path, role.ToString());
            return DeviceCalibrationStore.Register(role, path);
        }).ToArray();
        var profile = new DeviceCalibrationProfile { Name = Guid.NewGuid().ToString("N"), DeviceModel = "Camera",
            Capability = capability, References = references };
        _store.Save(profile);
        return profile;
    }

    private DeviceCalibrationProfile SaveRgbProfile() => SaveOpticalProfile(DeviceCalibrationCapability.CameraRgbLight,
        CalibrationReferenceRole.RgbLightRed, CalibrationReferenceRole.RgbLightGreen, CalibrationReferenceRole.RgbLightBlue);

    [AvaloniaFact]
    public async Task Inline_rgb_uses_the_preferred_saved_profile_without_a_folder()
    {
        var other = SaveRgbProfile();
        var rgb = SaveRgbProfile();
        var dialog = new ImportDialog([], true, new ImportLensPreview(_ => Task.FromResult<ImportLensPreviewResult?>(null)));
        dialog.Show();
        try
        {
            Settings.Current.LastCameraCaptureProfileId = rgb.Id;
            Assert.True(dialog.WhiteLightChoice.IsChecked);
            dialog.CalEdit.Text = "previously selected folder";
            dialog.RgbLightChoice.IsChecked = true;
            Assert.Equal($"{rgb.Name} · {rgb.DeviceModel}", dialog.RgbProfileChoice.SelectedItem);
            Assert.Equal(dialog.RgbProfileChoice.SelectedItem, dialog.CaptureProfileChoice.SelectedItem);
            Assert.Equal(1, dialog.CaptureModeChoice.SelectedIndex);
            Assert.True(dialog.RgbCalibrationPanel.IsVisible);
            Assert.False(dialog.CalRow.IsVisible);
            Assert.False(dialog.OkBtn.IsEnabled);
            dialog.Files.Add("frame.CR3");
            await WaitForCheck(dialog);
            Assert.Contains(Loc.T("红、绿、蓝参考图已就绪。"), dialog.RgbProfileStatus.Text);
            var cfg = Accept(dialog);
            Assert.True(cfg.PathA);
            Assert.Null(cfg.CalDir);
            Assert.Equal(rgb.Id, cfg.CaptureProfile!.Id);
            Assert.Equal(rgb.References.Select(r => r.Path), cfg.CalRgbPaths);
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            _store.Delete(rgb.Id);
            _store.Delete(other.Id);
        }
    }

    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task White_restores_the_previous_capture_profile_and_mode(int whiteMode)
    {
        var flat = SaveOpticalProfile(DeviceCalibrationCapability.CameraFlatField, CalibrationReferenceRole.FlatField);
        var rgb = SaveRgbProfile();
        var dialog = Dialog("frame.CR3");
        dialog.Show();
        try
        {
            Select(dialog, flat);
            dialog.CaptureModeChoice.SelectedIndex = whiteMode;
            dialog.RgbLightChoice.IsChecked = true;
            dialog.RgbProfileChoice.SelectedItem = $"{rgb.Name} · {rgb.DeviceModel}";
            Assert.Equal(dialog.RgbProfileChoice.SelectedItem, dialog.CaptureProfileChoice.SelectedItem);
            dialog.CaptureModeChoice.SelectedIndex = 0;
            Assert.True(dialog.WhiteLightChoice.IsChecked);
            Assert.False(dialog.RgbCalibrationPanel.IsVisible);
            dialog.CaptureModeChoice.SelectedIndex = 1;
            Assert.True(dialog.RgbLightChoice.IsChecked);
            dialog.WhiteLightChoice.IsChecked = true;
            Assert.Equal($"{flat.Name} · {flat.DeviceModel}", dialog.CaptureProfileChoice.SelectedItem);
            Assert.Equal(whiteMode, dialog.CaptureModeChoice.SelectedIndex);
            Assert.False(dialog.RgbCalibrationPanel.IsVisible);
            await WaitForCheck(dialog);
            var cfg = Accept(dialog);
            Assert.False(cfg.PathA);
            Assert.Null(cfg.CalDir);
            Assert.Null(cfg.CalRgbPaths);
            Assert.Equal(whiteMode == 1, cfg.LccEnabled);
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            _store.Delete(rgb.Id);
            _store.Delete(flat.Id);
        }
    }

    [AvaloniaFact]
    public async Task Temporary_rgb_folder_validates_and_ignores_a_result_from_an_earlier_selection()
    {
        var rgb = SaveRgbProfile();
        var flat = SaveOpticalProfile(DeviceCalibrationCapability.CameraFlatField, CalibrationReferenceRole.FlatField);
        var stale = new TaskCompletionSource<(string, string, string)>();
        var dialog = Dialog("frame.CR3");
        dialog.IdentifyRgbAsync = _ => stale.Task;
        dialog.Show();
        try
        {
            Select(dialog, flat);
            dialog.RgbLightChoice.IsChecked = true;
            dialog.RgbProfileChoice.SelectedItem = Loc.T("临时选择 RGB 文件夹…");
            Assert.True(dialog.CalRow.IsVisible);
            Assert.Equal($"{flat.Name} · {flat.DeviceModel}", dialog.CaptureProfileChoice.SelectedItem);
            dialog.CalEdit.Text = "old RGB folder";
            Assert.False(dialog.OkBtn.IsEnabled);
            dialog.RgbProfileChoice.SelectedItem = $"{rgb.Name} · {rgb.DeviceModel}";
            await WaitForCheck(dialog);
            Assert.True(dialog.OkBtn.IsEnabled);
            dialog.IdentifyRgbAsync = _ => Task.FromException<(string, string, string)>(new IOException("missing RGB"));
            dialog.RgbProfileChoice.SelectedItem = Loc.T("临时选择 RGB 文件夹…");
            dialog.CalEdit.Text = "bad RGB folder";
            stale.SetResult(("old-R", "old-G", "old-B"));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await WaitForCheck(dialog);
            Assert.Contains("missing RGB", dialog.CalDetect.Text);
            Assert.False(dialog.OkBtn.IsEnabled);
            dialog.IdentifyRgbAsync = _ => Task.FromResult(("r", "g", "b"));
            dialog.CalEdit.Text = "valid RGB folder";
            var cfg = Accept(dialog);
            Assert.True(cfg.PathA);
            Assert.Equal("valid RGB folder", cfg.CalDir);
            Assert.Null(cfg.CalRgbPaths);
            Assert.True(cfg.LccEnabled);
            Assert.Equal(flat.References.Single().Path, cfg.LccPath);
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            _store.Delete(rgb.Id);
            _store.Delete(flat.Id);
        }
    }

    [AvaloniaFact]
    public async Task Rgb_shortcut_opens_a_clean_rgb_editor_and_applies_the_new_profile()
    {
        var dialog = Dialog("frame.CR3");
        dialog.Show();
        DeviceCalibrationDialog? manager = null;
        try
        {
            dialog.RgbLightChoice.IsChecked = true;
            var shortcut = dialog.CreateRgbProfileButton.IsEffectivelyVisible
                ? dialog.CreateRgbProfileButton : dialog.CreateOrManageRgbProfileButton;
            Assert.True(shortcut.IsEffectivelyVisible);
            shortcut.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            manager = Assert.IsType<DeviceCalibrationDialog>(Assert.Single(dialog.OwnedWindows));
            Assert.True(manager.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "EditorView").IsVisible);
            Assert.False(manager.IsDirty);
            var roles = new[] { CalibrationReferenceRole.RgbLightRed, CalibrationReferenceRole.RgbLightGreen, CalibrationReferenceRole.RgbLightBlue };
            var files = roles.Select(role =>
            {
                string path = Path.Combine(_root, $"{role}.dng");
                CfaDngFixture.WriteCfaDng(path, 160, 128, signal: (_, _) => 1000, includeExposure: true);
                return (role, path);
            }).ToArray();
            await manager.RegisterCameraReferences(files, [[1, .1, .1], [.1, 1, .1], [.1, .1, 1]]);
            manager.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SaveAndSelectButton")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            await WaitForCheck(dialog);
            var cfg = Accept(dialog);
            Assert.NotNull(manager.SelectedProfileId);
            Assert.Equal(manager.SelectedProfileId, cfg.CaptureProfile!.Id);
            Assert.Equal(CaptureWorkflowMode.CameraRgbLight, cfg.CaptureMode);
            Assert.Equal(files.Select(f => f.path), cfg.CalRgbPaths);
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            if (manager?.SelectedProfileId is { } id) _store.Delete(id);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task New_imports_choose_the_station_for_the_film_and_existing_rolls_open_in_develop(bool positive)
    {
        string source = Path.Combine(_root, "frame.tif");
        File.Copy(PhaseBRoll.Source(), source);
        using var vm = new MainViewModel();
        var window = new MainWindow { DataContext = vm };
        try
        {
            Task Invoke(string method, object argument) => (Task)typeof(MainWindow)
                .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [argument])!;
            var cfg = new ImportConfig { IsPositiveFilm = positive, AutoInvert = false, Paths = { source } };
            Assert.Equal(WorkbenchView.Library, vm.ActiveWorkbenchView);
            vm.EnterAfterNewImport();
            Assert.Equal(WorkbenchView.Library, vm.ActiveWorkbenchView);
            await Invoke("ImportConfigurationAsync", cfg);
            await PhaseBRoll.Settle(vm);
            Assert.Equal(positive ? WorkbenchView.Develop : WorkbenchView.FilmCalibration, vm.ActiveWorkbenchView);
            await vm.EnterLibraryAsync();
            await Invoke("OnLibraryOpenRequested", new RollCard(Assert.IsType<Catalog.Roll>(vm.CurrentRoll)));
            Assert.Equal(WorkbenchView.Develop, vm.ActiveWorkbenchView);
        }
        finally { window.DataContext = null; window.Close(); }
    }

    [Fact]
    public void Storage_checks_cross_folder_project_and_active_references_before_deleting()
    {
        string Run()
        {
            var dir = Directory.CreateDirectory(Path.Combine(_root, "OpenRevelare-capture", Guid.NewGuid().ToString("N")));
            string path = Path.Combine(dir.FullName, "0001-frame.tif");
            File.WriteAllText(path, "fixture");
            return path;
        }
        string original = Run(), active = Run(), orphan = Run();
        string project = Path.Combine(_root, "roll.ncproj");
        var data = new Project.Data();
        data.Frames.Add(new() { SourcePath = original });
        Project.Save(project, data);
        var unsafeScan = CaptureStorage.Measure([project, Path.Combine(_root, "missing.ncproj")], [active], true);
        Assert.False(unsafeScan.Complete);
        Assert.True(File.Exists(orphan));
        var result = CaptureStorage.Measure([project], [active], true);
        Assert.True(result.Complete);
        Assert.True(File.Exists(original));
        Assert.True(File.Exists(active));
        Assert.False(File.Exists(orphan));
    }

    [AvaloniaFact]
    public async Task Selection_blocks_wrong_device_unknown_state_and_missing_references_but_append_inherits_the_roll()
    {
        var scanner = Scanner();
        var unknown = Scanner(CaptureSignalState.Unknown);
        var camera = new DeviceCalibrationProfile { Name = Guid.NewGuid().ToString("N"), DeviceModel = "Bayer",
            Capability = DeviceCalibrationCapability.CameraDarkOpen, InputState = CaptureSignalState.RawSensorSamples };
        _store.Save(camera);
        File.Delete(scanner.References.Single().Path);
        var dialog = Dialog("sample.CR3");
        dialog.Show();
        try
        {
            Assert.False(dialog.CaptureModeChoice.IsEnabled);
            Select(dialog, camera);
            Assert.False(dialog.OkBtn.IsEnabled);
            Assert.Contains(Loc.T("请至少登记一张暗场和一张无片场 RAW。"), dialog.ReadyHint.Text);
            Select(dialog, scanner);
            Assert.False(dialog.OkBtn.IsEnabled);
            Assert.Contains(Loc.T("扫描仪配置仅适用于扫描件，请移除相机 RAW 文件。"), dialog.ReadyHint.Text);
            dialog.Files.Clear();
            dialog.Files.Add("scan.tif");
            await WaitForCheck(dialog);
            Assert.False(dialog.OkBtn.IsEnabled);
            Assert.Contains(scanner.References[0].Path, dialog.ReadyHint.Text);
            dialog.CaptureModeChoice.SelectedIndex = 0;
            await WaitForCheck(dialog);
            Assert.True(dialog.OkBtn.IsEnabled);
            Assert.Contains(scanner.References[0].Path, dialog.CaptureWorkflowHint.Text);
            Select(dialog, unknown);
            Assert.False(dialog.OkBtn.IsEnabled);
            Assert.Contains(Loc.T("尚未核实扫描件是否已在上游进行颜色转换。"), dialog.CaptureWorkflowHint.Text);
            dialog.CurrentRollChoice.IsChecked = true;
            Assert.False(dialog.CaptureExpander.IsVisible);
            var config = Accept(dialog);
            Assert.Null(config.CaptureProfile);
            Assert.Null(config.CaptureWorkflow);
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Manage_reloads_the_library_and_camera_selection_survives_accept()
    {
        var dialog = Dialog("frame.CR3");
        dialog.Show();
        try
        {
            dialog.CaptureExpander.IsExpanded = true;
            dialog.ManageCaptureProfilesButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var manager = Assert.IsType<DeviceCalibrationDialog>(Assert.Single(dialog.OwnedWindows));
            CalibrationReference Reference(CalibrationReferenceRole role)
            {
                string path = Path.Combine(_root, $"{role}.CR3");
                File.WriteAllText(path, role.ToString());
                return DeviceCalibrationStore.Register(role, path);
            }
            var camera = new DeviceCalibrationProfile
            {
                Name = Guid.NewGuid().ToString("N"), DeviceModel = "Camera", InputState = CaptureSignalState.RawSensorSamples,
                References = [Reference(CalibrationReferenceRole.Dark), Reference(CalibrationReferenceRole.OpenGate)],
            };
            _store.Save(camera);
            manager.Close();
            Dispatcher.UIThread.RunJobs();
            Select(dialog, camera);
            await WaitForCheck(dialog);
            dialog.Film1.IsChecked = true;
            var config = Accept(dialog);
            Assert.Equal(camera.Id, config.CaptureProfile!.Id);
            Assert.Equal(CaptureWorkflowMode.CameraTransmission, config.CaptureMode);
            Assert.True(config.IsPositiveFilm);
            Assert.False(config.PathA);
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Saved_optics_restore_roles_and_profile_per_input_kind_and_reject_positive_rgb()
    {
        CalibrationReference Reference(CalibrationReferenceRole role)
        {
            string path = Path.Combine(_root, role + ".CR3");
            File.WriteAllText(path, role.ToString());
            return DeviceCalibrationStore.Register(role, path);
        }
        var flat = Reference(CalibrationReferenceRole.FlatField);
        var red = Reference(CalibrationReferenceRole.RgbLightRed);
        var green = Reference(CalibrationReferenceRole.RgbLightGreen);
        var blue = Reference(CalibrationReferenceRole.RgbLightBlue);
        var rgb = new DeviceCalibrationProfile { Name = Guid.NewGuid().ToString("N"), DeviceModel = "Camera",
            Capability = DeviceCalibrationCapability.CameraRgbLight, References = [blue, flat, red, green] };
        var white = rgb with { Id = Guid.NewGuid().ToString("N"), Name = Guid.NewGuid().ToString("N"),
            Capability = DeviceCalibrationCapability.CameraFlatField, References = [flat] };
        _store.Save(rgb);
        _store.Save(white);
        string source = Path.Combine(_root, "frame.CR3");
        File.WriteAllText(source, "original");
        var dialog = Dialog(source);
        dialog.Show();
        try
        {
            Select(dialog, rgb);
            await WaitForCheck(dialog);
            Assert.True(dialog.LightSourceSection.IsVisible);
            Assert.True(dialog.RgbLightChoice.IsChecked);
            Assert.True(dialog.RgbCalibrationPanel.IsVisible);
            Assert.False(dialog.CalRow.IsVisible);
            dialog.Film1.IsChecked = true;
            Assert.False(dialog.LightSourceSection.IsVisible);
            Assert.False(dialog.OkBtn.IsEnabled);
            Assert.Contains("RGB", dialog.ReadyHint.Text);
            dialog.Film0.IsChecked = true;
            await WaitForCheck(dialog);
            var cfg = Accept(dialog);
            Assert.Equal(new[] { red.Path, green.Path, blue.Path }, cfg.CalRgbPaths);
            Assert.True(cfg.PathA && cfg.LccEnabled);
            Assert.Equal(flat.Path, cfg.LccPath);
            using var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm };
            try
            {
                Assert.True(await window.PrepareCaptureWorkflowAsync(cfg));
                Assert.Equal(source, Assert.Single(cfg.Paths));
                Assert.Equal(source, Assert.Single(cfg.CaptureWorkflow!.Sources).WorkingPath);
                Assert.Equal(new[] { red.Path, green.Path, blue.Path }, cfg.CalRgbPaths);
                Assert.True(cfg.PathA && cfg.LccEnabled);
                Assert.False(Directory.Exists(Path.Combine(_root, "OpenRevelare-capture")));
            }
            finally { window.DataContext = null; window.Close(); }

            var scanner = Scanner();
            dialog = Dialog("scan.tif");
            dialog.Show();
            Select(dialog, scanner);
            await WaitForCheck(dialog);
            Assert.Equal(scanner.Id, Accept(dialog).CaptureProfile!.Id);

            dialog = Dialog(source);
            dialog.Show();
            await WaitForCheck(dialog);
            Assert.Equal(rgb.Id, Settings.Current.LastCameraCaptureProfileId);
            Assert.Equal(cfg.CalRgbPaths, Accept(dialog).CalRgbPaths);
            dialog = Dialog(source);
            dialog.Show();
            dialog.Files.Clear();
            dialog.Files.Add("scan.tif");
            await WaitForCheck(dialog);
            Assert.Equal($"{scanner.Name} · {scanner.DeviceModel}", dialog.CaptureProfileChoice.SelectedItem);
            dialog.Files.Clear();
            dialog.Files.Add(source);
            Select(dialog, white);
            await WaitForCheck(dialog);
            Assert.True(dialog.LightSourceSection.IsVisible);
            Assert.True(dialog.WhiteLightChoice.IsChecked);
            var whiteConfig = Accept(dialog);
            Assert.True(whiteConfig.LccEnabled);
            Assert.False(whiteConfig.PathA);
            Assert.Equal(flat.Path, whiteConfig.LccPath);
            Assert.Equal(CaptureWorkflowMode.CameraFlatField, whiteConfig.CaptureMode);
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Optical_profile_decodes_raw_and_rebuilds_the_same_layers_after_reopening()
    {
        string source = Path.Combine(_root, "sample.dng");
        CfaDngFixture.WriteBayerDng(source, textured: true);
        string flat = Path.Combine(_root, "flat.tif");
        TiffIO.ExportCaptureIntermediate(new ImageBuffer(64, 48, Enumerable.Repeat(.5f, 64 * 48 * 3).ToArray()),
            flat, false, "uniform illumination");
        CalibrationReference Light(CalibrationReferenceRole role, int channel)
        {
            string path = Path.Combine(_root, role + ".dng");
            CfaDngFixture.WriteCfaDng(path, 160, 128, signal: (x, y) =>
            {
                int c = x % 2 + y % 2;
                return (c == channel ? 40000 : 5000) - (c + 1) * 10000;
            }, includeExposure: true);
            return DeviceCalibrationStore.Register(role, path);
        }
        var rgb = new DeviceCalibrationProfile
        {
            Name = Guid.NewGuid().ToString("N"), DeviceModel = "Bayer", Capability = DeviceCalibrationCapability.CameraRgbLight,
            References = [Light(CalibrationReferenceRole.RgbLightBlue, 2), Light(CalibrationReferenceRole.RgbLightGreen, 1),
                Light(CalibrationReferenceRole.RgbLightRed, 0), DeviceCalibrationStore.Register(CalibrationReferenceRole.FlatField, flat)],
        };
        _store.Save(rgb);
        var dialog = Dialog(source);
        dialog.Show();
        using var vm = new MainViewModel();
        var window = new MainWindow { DataContext = vm };
        try
        {
            Select(dialog, rgb);
            await WaitForCheck(dialog);
            var cfg = Accept(dialog);
            cfg.AutoInvert = false;
            Assert.True(await window.PrepareCaptureWorkflowAsync(cfg));
            await vm.LoadRollWithConfigAsync(cfg);
            Assert.True(vm.Frames.Count == 1, vm.StatusText);
            await PhaseBRoll.Settle(vm);
            Assert.True(vm.LccEnabled && vm.LccAvailable);
            Assert.Contains("LCC", vm.DeviceCaptureStatus);
            Assert.Contains("RGB", vm.DeviceCaptureStatus);
            Assert.NotNull(vm.Frames[0].Params.DecoupleMatrix);
            var field = Assert.IsType<ImageBuffer>(vm.Frames[0].Params.LccFlatField);
            Assert.Equal(field.Data[0], field.Data[1]);
            string project = Path.Combine(_root, "optics.ncproj");
            Assert.True(await vm.SaveProjectAsync(project), vm.StatusText);
            var saved = Project.Load(project);
            Assert.Equal(rgb.References[2].Path, saved.Meta.CalRgbPaths!["R"]);
            Assert.Equal(flat, saved.Meta.LccPath);
            Assert.Equal(source, Assert.Single(saved.Frames).SourcePath);
            _store.Delete(rgb.Id);
            using var reopened = new MainViewModel();
            await reopened.OpenProjectAsync(project);
            await PhaseBRoll.Settle(reopened);
            Assert.Equal(vm.DeviceCaptureStatus, reopened.DeviceCaptureStatus);
            Assert.Equal(vm.ColorLayerStatusText, reopened.ColorLayerStatusText);
            Assert.Contains("D_max", reopened.RollLayerStatusText);
            Assert.Equal(vm.Frames[0].Params.DecoupleMatrix, reopened.Frames[0].Params.DecoupleMatrix);
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            window.DataContext = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Manager_reads_exif_and_save_and_select_applies_the_new_profile_immediately()
    {
        var dialog = Dialog("sample.CR3");
        dialog.Show();
        try
        {
            dialog.ManageCaptureProfilesButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var manager = Assert.IsType<DeviceCalibrationDialog>(Assert.Single(dialog.OwnedWindows));
            void Click(string name) => manager.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click("GoalCameraDarkOpen");
            string dark = Path.Combine(_root, "dark.dng"), open = Path.Combine(_root, "open.dng");
            CfaDngFixture.WriteCfaDng(dark, 160, 128, signal: (_, _) => 0, includeExposure: true);
            CfaDngFixture.WriteCfaDng(open, 160, 128, signal: (_, _) => 1000, includeExposure: true);
            await manager.RegisterCameraReferences([(CalibrationReferenceRole.Dark, dark), (CalibrationReferenceRole.OpenGate, open)]);
            Click("SaveAndSelectButton");
            Dispatcher.UIThread.RunJobs();
            await WaitForCheck(dialog);
            var cfg = Accept(dialog);
            Assert.NotNull(manager.SelectedProfileId);
            Assert.Equal(manager.SelectedProfileId, cfg.CaptureProfile!.Id);
            Assert.Equal("Bayer", cfg.CaptureProfile.DeviceModel);
            Assert.NotEmpty(cfg.CaptureProfile.Camera.Iso);
            Assert.Equal(CaptureWorkflowMode.CameraTransmission, cfg.CaptureMode);
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Positive_rolls_ignore_path_a_and_never_claim_that_it_was_applied()
    {
        string source = PhaseBRoll.Source();
        foreach (bool mono in new[] { false, true })
        {
            var dialog = Dialog(source);
            dialog.Show();
            try
            {
                Assert.NotNull(ToolTip.GetTip(dialog.RgbLightChoice));
                dialog.RgbLightChoice.IsChecked = true;
                Assert.False(dialog.OkBtn.IsEnabled);
                if (mono)
                {
                    dialog.IdentifyRgbAsync = _ => Task.FromResult(("r", "g", "b"));
                    dialog.CalEdit.Text = "previously valid folder";
                    Assert.True(dialog.OkBtn.IsEnabled);
                }
                (mono ? dialog.Film3 : dialog.Film1).IsChecked = true;
                Assert.False(dialog.LightSourceSection.IsVisible);
                var config = Accept(dialog);
                Assert.True(config.IsPositiveFilm);
                Assert.False(config.PathA);
                Assert.Null(config.CalDir);
                // Legacy/programmatic callers may still request Path A on a positive.
                config.PathA = true;
                config.CalDir = "missing";
                using var vm = new MainViewModel();
                await vm.LoadRollWithConfigAsync(config);
                Assert.Single(vm.Frames);
                Assert.DoesNotContain("Path A", vm.StatusText);
                await PhaseBRoll.Settle(vm);
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }
    }

    [AvaloniaFact]
    public async Task Scanner_import_rolls_back_cancel_then_reopens_and_exports_the_same_calibrated_pixels()
    {
        var profile = Scanner();
        var image = new ImageBuffer(64, 48);
        for (int i = 0; i < image.Data.Length; i++) image.Data[i] = .1f + i % 71 * .01f;
        string source = Path.Combine(_root, "scan.tif");
        TiffIO.ExportCaptureIntermediate(image, source, false, "unconverted scanner RGB");
        var dialog = Dialog(source);
        bool auto = Settings.Current.AutoInvertOnImport, split = Settings.Current.SplitStripsOnImport;
        using var vm = new MainViewModel();
        var window = new MainWindow { DataContext = vm };
        dialog.Show();
        try
        {
            dialog.RgbLightChoice.IsChecked = true;
            dialog.Manual.IsChecked = true;
            dialog.SplitChk.IsChecked = true;
            Select(dialog, profile);
            await WaitForCheck(dialog);
            Assert.False(dialog.LightSourceSection.IsVisible);
            var config = Accept(dialog);
            Assert.Equal(profile.Id, config.CaptureProfile!.Id);
            Assert.Equal(CaptureWorkflowMode.ScannerInputIcc, config.CaptureMode);
            Assert.True(config.SplitStrips);
            Assert.False(config.PathA);
            Assert.Null(config.CalDir);
            config.LccEnabled = config.PathA = true;
            config.LccPath = config.CalDir = "must not load";
            string? working = null;
            Task<bool> Import(bool proceed) => new ImportWorkflow().RunImportConfigurationAsync<ImportConfig, object>(
                config, _ => null, _ => Task.FromResult(true), _ => Task.CompletedTask,
                window.PrepareCaptureWorkflowAsync, cfg =>
                {
                    working = Assert.Single(cfg.Paths);
                    Assert.Equal(working, Assert.Single(cfg.CaptureWorkflow!.Sources).WorkingPath);
                    Assert.True(File.Exists(working));
                    Assert.False(cfg.LccEnabled || cfg.PathA);
                    Assert.Null(cfg.LccPath);
                    Assert.Null(cfg.CalDir);
                    return Task.FromResult(proceed);
                }, vm.LoadRollWithConfigAsync, window.RollbackCapture);

            Assert.False(await Import(false));
            Assert.False(Directory.Exists(Path.GetDirectoryName(working!)));
            Assert.Null(config.CaptureWorkflow);
            Assert.Equal(source, Assert.Single(config.Paths));
            Assert.True(File.Exists(source));
            Assert.True(await Import(true));
            await PhaseBRoll.Settle(vm);
            Assert.Same(config.CaptureWorkflow, vm.ActiveCaptureWorkflow);
            Assert.Equal(working, Assert.Single(vm.Frames).Path);
            Assert.Contains("ICC", vm.DeviceCaptureStatus);
            string project = Path.Combine(_root, "test.ncproj");
            Assert.True(await vm.SaveProjectAsync(project), vm.StatusText);
            var run = Project.Load(project).Meta.CaptureWorkflow!;
            Assert.Equal(profile.Id, run.Profile.Id);
            Assert.Equal(working, Assert.Single(run.Sources).WorkingPath);
            var expected = TiffIO.LoadWithScannerInputProfile(source,
                ColorProfileRef.Create(File.ReadAllBytes(profile.References[0].Path), "fixture", ProfileRole.Input,
                    new ProfileSource.Embedded("test", "fixture")), vm.PresentationColorManagement);
            File.Delete(source);
            File.Delete(profile.References[0].Path);
            _store.Delete(profile.Id);
            using var reopened = new MainViewModel();
            await reopened.OpenProjectAsync(project);
            await PhaseBRoll.Settle(reopened);
            Assert.Equal(run.Recipe, reopened.ActiveCaptureWorkflow!.Recipe);
            Assert.Equal(working, reopened.CurrentFrame!.Path);
            Assert.Contains("ICC", reopened.DeviceCaptureStatus);
            var preview = Assert.IsType<WorkingFrame>(typeof(MainViewModel)
                .GetField("_previewWorking", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(reopened));
            Assert.Equal(expected.Pixels.Data.Length, preview.Pixels.Data.Length);
            for (int i = 0; i < expected.Pixels.Data.Length; i++)
                Assert.InRange(Math.Abs(expected.Pixels.Data[i] - preview.Pixels.Data[i]), 0, .00001f);

            string output = Path.Combine(_root, "export.tif");
            await reopened.ExportAsync(output, new ExportOptions { ExportLinear = true, KeepSourceExif = false });
            Assert.True(File.Exists(output), reopened.StatusText);
            var parameters = reopened.RenderParamsForTest();
            parameters.OutputIntent = OutputIntent.None;
            var rendered = Pipeline.Render(preview, parameters, ColorPipelineVersion.DiV3, reopened.PresentationColorManagement).Pixels;
            using var tif = Tiff.Open(output, "r")!;
            var row = new byte[tif.ScanlineSize()];
            for (int y = 0; y < rendered.Height; y++)
            {
                Assert.True(tif.ReadScanline(row, y));
                Assert.Equal(rendered.Data.AsSpan(y * rendered.Width * 3, rendered.Width * 3).ToArray(),
                    MemoryMarshal.Cast<byte, float>(row).ToArray());
            }
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            window.DataContext = null;
            window.Close();
            Settings.Current.AutoInvertOnImport = auto;
            Settings.Current.SplitStripsOnImport = split;
            Settings.Save();
        }
    }
}
