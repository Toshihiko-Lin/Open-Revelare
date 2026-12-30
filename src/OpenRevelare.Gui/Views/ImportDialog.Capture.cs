using Avalonia.Controls;
using Avalonia.Interactivity;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.Views;

public partial class ImportDialog
{
    private FilmSystemProfile[] _filmProfiles = [];
    private FilmSystemProfile? SelectedFilmSystemProfile => FilmSystemProfileChoice.SelectedIndex > 0
        && FilmSystemProfileChoice.SelectedIndex <= _filmProfiles.Length
        ? _filmProfiles[FilmSystemProfileChoice.SelectedIndex - 1] : null;

    private void UpdateCaptureHeader()
    {
        var system = SelectedFilmSystemProfile;
        var device = SelectedCaptureProfile;
        string summary = string.Join(" · ", new[] { device?.Name, system?.Name }
            .Where(name => !string.IsNullOrWhiteSpace(name)));
        CaptureProfileSummary.Text = summary;
        CaptureProfileBadge.IsVisible = summary.Length > 0;
        FilmSystemProfileWarning.IsVisible = system is not null && !system.Matches(device, SelectedCaptureMode);
        FilmSystemProfileWarning.Text = Loc.T("与当前采集设备配置不匹配");
        if (FilmSystemProfileWarning.IsVisible) CaptureExpander.IsExpanded = true;
    }

    private DeviceCalibrationProfile[] _captureProfiles = [];
    private string _captureLibraryWarning = "";
    private string _captureBlocker = "";
    private int _captureRequest;
    private bool _updatingCaptureChoices;
    private DeviceCalibrationProfile[] _rgbProfiles = [];
    private string? _lastNonRgbCaptureProfileId;
    private CaptureWorkflowMode _lastNonRgbCaptureMode;
    private bool _temporaryRgb;

    private DeviceCalibrationProfile? SelectedCaptureProfile => CaptureProfileChoice.SelectedIndex > 0
        && CaptureProfileChoice.SelectedIndex <= _captureProfiles.Length
        ? _captureProfiles[CaptureProfileChoice.SelectedIndex - 1] : null;
    private bool _manualCaptureChoice;
    private CaptureWorkflowMode ActiveMode => DeviceMode(SelectedCaptureProfile);
    internal static CaptureWorkflowMode DeviceMode(DeviceCalibrationProfile? profile) => profile?.EffectiveCapability() switch
    {
        DeviceCalibrationCapability.CameraDarkOpen => CaptureWorkflowMode.CameraTransmission,
        DeviceCalibrationCapability.CameraRgbLight => CaptureWorkflowMode.CameraRgbLight,
        DeviceCalibrationCapability.CameraFlatField => CaptureWorkflowMode.CameraFlatField,
        DeviceCalibrationCapability.ScannerInputIcc => CaptureWorkflowMode.ScannerInputIcc,
        _ => CaptureWorkflowMode.RecordUpstream,
    };
    private CaptureWorkflowMode SelectedCaptureMode => CaptureModeChoice.SelectedIndex == 1
        ? ActiveMode : CaptureWorkflowMode.RecordUpstream;
    private bool ShowsLightSource => !AddToCurrent && FilmTypeChoice is not (1 or 3)
        && SelectedCaptureMode is not (CaptureWorkflowMode.CameraTransmission or CaptureWorkflowMode.ScannerInputIcc);
    private bool UsingSavedRgbProfile => SelectedCaptureMode == CaptureWorkflowMode.CameraRgbLight;
    private bool CanUseSavedRgbProfiles => Files.Count == 0 || _rawRoll;
    private bool UsesTemporaryRgbFolder => ShowsLightSource && UsesRgbLight && !UsingSavedRgbProfile;
    private string? TemporaryRgbFolder => UsesTemporaryRgbFolder ? CalEdit.Text : null;

    private void RestoreCaptureChoice(bool raw)
    {
        if (_manualCaptureChoice || Files.Count == 0)
        {
            if (!CanUseSavedRgbProfiles && UsingSavedRgbProfile)
            {
                _temporaryRgb = true;
                RestoreNonRgbCaptureChoice();
            }
            else CaptureSelectionChanged();
            return;
        }
        var settings = Settings.Current;
        string? id = raw ? settings.LastCameraCaptureProfileId : settings.LastScannerCaptureProfileId;
        _updatingCaptureChoices = true;
        CaptureProfileChoice.SelectedIndex = Array.FindIndex(_captureProfiles,
            p => p.Id == id && (p.Kind == CalibrationDeviceKind.CameraCopy) == raw) + 1;
        RefreshCaptureModes(raw ? settings.LastCameraCaptureMode : settings.LastScannerCaptureMode);
    }

    private static void ApplyOpticalReferences(ImportConfig cfg)
    {
        if (cfg.CaptureProfile is not { } p || cfg.CaptureMode is not
            (CaptureWorkflowMode.CameraRgbLight or CaptureWorkflowMode.CameraFlatField)) return;
        if (cfg.CaptureMode == CaptureWorkflowMode.CameraRgbLight)
        {
            string PathFor(CalibrationReferenceRole role) => p.References.Single(r => r.Role == role).Path;
            cfg.CalRgbPaths = [PathFor(CalibrationReferenceRole.RgbLightRed), PathFor(CalibrationReferenceRole.RgbLightGreen),
                PathFor(CalibrationReferenceRole.RgbLightBlue)];
            cfg.PathA = !cfg.IsPositiveFilm;
            cfg.CalDir = null;
        }
        if (p.References.SingleOrDefault(r => r.Role == CalibrationReferenceRole.FlatField) is { } flat)
        {
            cfg.LccEnabled = true;
            cfg.LccPath = flat.Path;
        }
    }

    private void SetUpCaptureProfiles()
    {
        CaptureProfileChoice.SelectionChanged += (_, _) =>
        {
            if (_updatingCaptureChoices) return;
            _manualCaptureChoice = true;
            RefreshCaptureModes();
        };
        CaptureModeChoice.SelectionChanged += (_, _) =>
        {
            if (_updatingCaptureChoices) return;
            _manualCaptureChoice = true;
            CaptureSelectionChanged();
        };
        RgbProfileChoice.SelectionChanged += OnRgbProfileChanged;
        FilmSystemProfileChoice.SelectionChanged += (_, _) =>
        {
            if (!_updatingCaptureChoices) UpdateCaptureHeader();
        };
        ReloadCaptureProfiles();
    }

    private void ReloadCaptureProfiles(string? applyId = null, string? filmId = null, bool rgbOnly = false)
    {
        filmId ??= SelectedFilmSystemProfile?.Id;
        string? selected = SelectedCaptureProfile?.Id;
        var mode = SelectedCaptureMode;
        var store = new DeviceCalibrationStore(Path.Combine(Settings.DataDir, "device-calibrations"));
        try
        {
            _captureProfiles = store.LoadAll();
            var filmStore = DeviceCalibrationDialog.SystemStore();
            _filmProfiles = filmStore.LoadAll();
            var errors = store.LoadErrors.Concat(filmStore.LoadErrors).ToArray();
            _captureLibraryWarning = errors.Length == 0 ? ""
                : Loc.T("以下配置无法载入：") + string.Join("\n", errors);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _captureProfiles = [];
            _filmProfiles = [];
            _captureLibraryWarning = Loc.T("以下配置无法载入：") + ex.Message;
        }
        _rgbProfiles = _captureProfiles.Where(p => DeviceMode(p) == CaptureWorkflowMode.CameraRgbLight).ToArray();
        if (applyId is not null && (!rgbOnly || (CanUseSavedRgbProfiles && _rgbProfiles.Any(p => p.Id == applyId))))
        {
            selected = applyId;
            _manualCaptureChoice = true;
        }
        else applyId = null;
        _updatingCaptureChoices = true;
        FilmSystemProfileChoice.ItemsSource = new[] { Loc.T("不使用系统色卡") }.Concat(_filmProfiles.Select(p => p.Name)).ToArray();
        FilmSystemProfileChoice.SelectedIndex = Array.FindIndex(_filmProfiles, p => p.Id == filmId) + 1;
        CaptureProfileChoice.ItemsSource = new[] { Loc.T("不使用设备校准配置") }
            .Concat(_captureProfiles.Select(p => $"{p.Name} · {p.DeviceModel}")).ToArray();
        RgbProfileChoice.ItemsSource = _rgbProfiles.Select(p => $"{p.Name} · {p.DeviceModel}")
            .Append(Loc.T("临时选择 RGB 文件夹…")).ToArray();
        CaptureProfileChoice.SelectedIndex = Array.FindIndex(_captureProfiles, p => p.Id == selected) + 1;
        RefreshCaptureModes(applyId is null ? mode : null);
    }

    private void RefreshCaptureModes(CaptureWorkflowMode? previous = null)
    {
        _updatingCaptureChoices = true;
        string record = Loc.T("仅记录采集／上游校准流程");
        string? active = ActiveMode switch
        {
            CaptureWorkflowMode.CameraTransmission => Loc.T("应用相机暗场／无片场透射校正"),
            CaptureWorkflowMode.CameraRgbLight => Loc.T("应用 RGB 分光灯板解耦（含可选 LCC 平场）"),
            CaptureWorkflowMode.CameraFlatField => Loc.T("应用 LCC 平场校正"),
            CaptureWorkflowMode.ScannerInputIcc => Loc.T("应用扫描仪输入 ICC（转线性 ACEScg）"),
            _ => null,
        };
        CaptureModeChoice.ItemsSource = active is null ? new[] { record } : new[] { record, active };
        CaptureModeChoice.IsEnabled = active is not null;
        CaptureModeChoice.SelectedIndex = active is not null && (previous is null || previous == ActiveMode) ? 1 : 0;
        _updatingCaptureChoices = false;
        CaptureSelectionChanged();
    }

    private void CaptureSelectionChanged()
    {
        _updatingCaptureChoices = true;
        if (UsingSavedRgbProfile)
        {
            _temporaryRgb = false;
            WhiteLightChoice.IsChecked = false;
            RgbLightChoice.IsChecked = true;
            RgbProfileChoice.SelectedIndex = Array.FindIndex(_rgbProfiles, p => p.Id == SelectedCaptureProfile?.Id);
        }
        else
        {
            if (ActiveMode != CaptureWorkflowMode.CameraRgbLight)
            {
                _lastNonRgbCaptureProfileId = SelectedCaptureProfile?.Id;
                _lastNonRgbCaptureMode = SelectedCaptureMode;
            }
            RgbLightChoice.IsChecked = _temporaryRgb;
            WhiteLightChoice.IsChecked = !_temporaryRgb;
            RgbProfileChoice.SelectedIndex = _rgbProfiles.Length;
        }
        _updatingCaptureChoices = false;
        _ = CheckCaptureAsync();
        RefreshTemporaryRgbValidation();
    }

    private void SetCaptureChoice(string? id, CaptureWorkflowMode mode)
    {
        _manualCaptureChoice = true;
        _updatingCaptureChoices = true;
        CaptureProfileChoice.SelectedIndex = Array.FindIndex(_captureProfiles, p => p.Id == id) + 1;
        RefreshCaptureModes(mode);
    }

    private void RestoreNonRgbCaptureChoice()
    {
        var previous = _captureProfiles.FirstOrDefault(p => p.Id == _lastNonRgbCaptureProfileId);
        bool incompatibleInput = previous is not null && Files.Count > 0 &&
            (previous.Kind == CalibrationDeviceKind.CameraCopy) != _rawRoll;
        bool exclusiveOptics = _lastNonRgbCaptureMode is CaptureWorkflowMode.CameraTransmission or CaptureWorkflowMode.ScannerInputIcc;
        if (DeviceMode(previous) == CaptureWorkflowMode.CameraRgbLight ||
            (_temporaryRgb && (exclusiveOptics || incompatibleInput)))
            previous = null;
        SetCaptureChoice(previous?.Id, _lastNonRgbCaptureMode);
    }

    private void OnLightSourceChanged(object? sender, RoutedEventArgs e)
    {
        if (RgbProfileChoice is null || _updatingCaptureChoices ||
            sender is not RadioButton { IsChecked: true } || !ShowsLightSource) return;
        bool rgb = ReferenceEquals(sender, RgbLightChoice);
        _temporaryRgb = rgb;
        if (rgb && CanUseSavedRgbProfiles)
        {
            string? id = ActiveMode == CaptureWorkflowMode.CameraRgbLight ? SelectedCaptureProfile?.Id :
                (_rgbProfiles.FirstOrDefault(p => p.Id == Settings.Current.LastCameraCaptureProfileId) ??
                 _rgbProfiles.FirstOrDefault())?.Id;
            if (id is not null)
            {
                SetCaptureChoice(id, CaptureWorkflowMode.CameraRgbLight);
                return;
            }
        }
        if (!rgb && ActiveMode == CaptureWorkflowMode.CameraRgbLight) RestoreNonRgbCaptureChoice();
        else CaptureSelectionChanged();
    }

    private void OnRgbProfileChanged(object? sender, SelectionChangedEventArgs e)
    {
        int index = RgbProfileChoice.SelectedIndex;
        if (_updatingCaptureChoices || !ShowsLightSource || !UsesRgbLight || index < 0) return;
        if (index < _rgbProfiles.Length && CanUseSavedRgbProfiles)
            SetCaptureChoice(_rgbProfiles[index].Id, CaptureWorkflowMode.CameraRgbLight);
        else if (index == _rgbProfiles.Length)
        {
            _temporaryRgb = true;
            if (UsingSavedRgbProfile) RestoreNonRgbCaptureChoice();
            else CaptureSelectionChanged();
        }
    }

    private void UpdateRgbPanel()
    {
        LightSourceSection.IsVisible = ShowsLightSource;
        RgbCalibrationPanel.IsVisible = ShowsLightSource && UsesRgbLight;
        RgbProfilePickerRow.IsVisible = CanUseSavedRgbProfiles && _rgbProfiles.Length > 0;
        CreateRgbProfileRow.IsVisible = _rgbProfiles.Length == 0;
        RgbProfileStatus.IsVisible = UsingSavedRgbProfile;
        CalRow.IsVisible = UsesTemporaryRgbFolder;
    }

    private async Task CheckCaptureAsync()
    {
        UpdateCaptureHeader();
        int request = ++_captureRequest;
        var profile = SelectedCaptureProfile;
        var mode = SelectedCaptureMode;
        void Show(string hint, string blocker = "", bool hasWarning = false)
        {
            _captureBlocker = blocker;
            if (mode == CaptureWorkflowMode.CameraRgbLight && profile is not null)
            {
                RgbProfileStatus.Text = blocker.Length > 0 || AddToCurrent ? hint
                    : profile.References.Any(r => r.Role == CalibrationReferenceRole.FlatField)
                        ? Loc.T("红、绿、蓝参考图和 LCC 平场已就绪。")
                        : Loc.T("红、绿、蓝参考图已就绪。");
            }
            if (mode is CaptureWorkflowMode.CameraTransmission or CaptureWorkflowMode.ScannerInputIcc) hint += "\n" + Loc.T("已启用设备采集校准，暂不同时叠加独立 RGB 分光解耦。");
            if (_captureLibraryWarning.Length > 0) hint += "\n" + _captureLibraryWarning;
            CaptureWorkflowHint.Text = hint.Trim();
            CaptureWorkflowHint.IsVisible = CaptureWorkflowHint.Text.Length > 0;
            if (hasWarning || _captureLibraryWarning.Length > 0) CaptureExpander.IsExpanded = true;
            UpdateReadyUi();
        }

        if (AddToCurrent || profile is null)
        {
            Show("");
            return;
        }
        string[] paths = Files.ToArray();
        bool positive = FilmTypeChoice is 1 or 3;
        var result = CapturePreflight.CheckSelection(profile, mode, paths, positive, checkReferences: false);
        if (result.CanProceed && profile.References.Length > 0)
        {
            // Never hash full-resolution RAWs on the UI thread or publish a stale selection.
            string checking = Loc.T("正在核验采集参考文件…");
            Show(checking, checking);
            await Task.Yield();
            if (_lensClosed || request != _captureRequest) return;
            result = await Task.Run(() => CapturePreflight.CheckSelection(profile, mode, paths, positive));
            if (_lensClosed || request != _captureRequest) return;
        }
        string hint = string.Join("\n", result.Issues.Select(i => i.Message));
        if (result.CanProceed)
        {
            if (hint.Length > 0) hint += "\n";
            hint += mode == CaptureWorkflowMode.RecordUpstream
                ? Loc.T("随工程保存配置和原始文件摘要，沿用当前输入；本软件不重复应用上游校准。")
                : mode == CaptureWorkflowMode.CameraFlatField ? Loc.T("已由所选设备配置提供平场，直接使用原始 RAW。")
                : mode == CaptureWorkflowMode.CameraRgbLight ? Loc.T("使用已登记的 RGB 参考和可选平场，直接使用原始 RAW。")
                : Loc.F($"预检通过。将生成浮点 TIFF 工作副本，按每张 4800 万像素估算约需 {result.EstimatedWorkingBytes / 1e9:F2} GB。");
        }
        Show(hint, result.Issues.FirstOrDefault(i => i.Severity == CapturePreflightSeverity.Blocker)?.Message ?? "",
            result.Issues.Any(i => i.Severity is CapturePreflightSeverity.Warning or CapturePreflightSeverity.Blocker));
    }

    private async void OnManageCaptureProfiles(object? sender, RoutedEventArgs e) => await ManageCaptureProfilesAsync();

    private async void OnManageRgbProfiles(object? sender, RoutedEventArgs e) =>
        await ManageCaptureProfilesAsync(DeviceCalibrationCapability.CameraRgbLight);

    private async Task ManageCaptureProfilesAsync(DeviceCalibrationCapability? initialGoal = null)
    {
        var dialog = new DeviceCalibrationDialog(allowApplySelection: true, initialGoal: initialGoal);
        await dialog.ShowDialog(this);
        if (_lensClosed) return;
        ReloadCaptureProfiles(dialog.SelectedProfileId, dialog.SelectedFilmSystemProfile?.Id,
            rgbOnly: initialGoal == DeviceCalibrationCapability.CameraRgbLight);
    }
}
