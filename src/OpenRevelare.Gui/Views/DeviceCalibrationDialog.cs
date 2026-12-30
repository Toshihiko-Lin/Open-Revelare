using Avalonia.Threading;
using Goal = OpenRevelare.Core.DeviceCalibrationCapability;
using Role = OpenRevelare.Core.CalibrationReferenceRole;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Views;

internal sealed partial class DeviceCalibrationDialog : Window
{
    private readonly DeviceCalibrationStore _store = new(Path.Combine(Settings.DataDir, "device-calibrations"));
    private DeviceCalibrationProfile[] _profiles = [];
    private string _id = Guid.NewGuid().ToString("N");
    private bool _refreshingProfiles, _loading, _isDirty;
    private bool _promptOpen, _closingApproved, _closed, _busy;
    private enum DraftChoice { Cancel, Save, Discard }
    private enum EvidenceStage { Unregistered, Registered, Verified, Measured }
    private EvidenceStage _stage;
    private string? _measurementMetrics;
    private readonly TextBlock _badge = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _metrics = Note();
    private readonly List<Button> _actions = [];
    private readonly Button _save, _apply, _delete, _duplicate, _export, _remove, _relocate, _missing;
    private readonly Dictionary<Role, (TextBlock File, TextBlock Status, Button Pick)> _slots = [];
    private readonly HashSet<string> _missingFiles = [];
    private readonly TextBlock _targetLabel = new() { Name = "TargetIdentifierLabel", TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private readonly ColumnDefinition _libraryColumn = new(208, GridUnitType.Pixel);
    private readonly Button _drawer = new() { Name = "ToggleLibraryDrawerButton", Classes = { "quiet" } };
    private Control _library = null!;
    private bool _drawerClosed;
    private readonly Expander _advanced = new() { Name = "AdvancedDetails" };
    private readonly ComboBox _policy = new() { Name = "BadPixelPolicy" }, _stack = new(), _iccAnswer = new() { Name = "ScannerIccAnswer" };
    private readonly TextBlock _metadata = Note(), _matrix = Note(), _goalTitle = Note(), _libraryWarning = Note();
    private readonly StackPanel _picker = new() { Name = "GoalPickerView", Spacing = 4 };
    private readonly StackPanel _editor = new() { Name = "EditorView", Spacing = 10 };
    private readonly ScrollViewer _scroll = new();
    private readonly StackPanel _summary = new() { Spacing = 4, Margin = new Thickness(0, 0, 0, 10) };
    private readonly Expander _scannerDetails = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Dictionary<Control, Goal[]> _sections = [];
    private readonly Dictionary<Goal, string> _titles = [];
    private Goal _goal;
    private double _repairLimit = .001;
    private int _missingIndex = -1;
    public string? SelectedProfileId { get; private set; }
    private readonly TextBox[] _textFields;
    private readonly ComboBox[] _choices;
    internal bool IsDirty => _isDirty;
    private readonly List<CalibrationReference> _references = [];
    private readonly ListBox _saved = new() { Name = "ProfileListBox" };
    private readonly RadioButton _camera = new() { GroupName = "Workflow", Classes = { "segment" }, IsChecked = true };
    private readonly RadioButton _scanner = new() { GroupName = "Workflow", Classes = { "segment" } };
    private readonly Queue<string> _history = new();
    private readonly SelectableTextBlock _log = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _role = new(), _measurement = new(), _inputState = new();
    private readonly TextBox _definition = new(), _light = new(), _decode = new(), _applied = new();
    private readonly TextBox _lens = new(), _aperture = new(), _iso = new(), _exposure = new(), _geometry = new();
    private readonly TextBox _scanSoftware = new(), _scanVersion = new(), _resolution = new(), _scanExposure = new(), _scanExport = new();
    private readonly ComboBox _scanMode = new(), _scanBlack = new(), _scanSpatial = new(), _scanWorkflow = new();
    private readonly TextBox _name = new(), _model = new(), _serial = new(), _conditions = new(), _target = new(), _notes = new();
    private readonly TextBlock _status = Note();
    private readonly Expander _scannerFileDetails = new();
    private readonly TextBlock _scannerFileSummary = Note();
    private readonly ListBox _files = new() { MinHeight = 90, MaxHeight = 160 };


    public DeviceCalibrationDialog(bool allowApplySelection = false, bool applyToRoll = false, DeviceCalibrationCapability? initialGoal = null)
    {
        Title = Loc.T("设备与色彩校准中心");
        Classes.Add("dialog");
        Width = 960; Height = 680; MinWidth = 740; MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _camera.Content = Loc.T("相机翻拍");
        _scanner.Content = Loc.T("扫描仪");
        SetOptions(_role, Loc.T("暗场"), Loc.T("无片场"), Loc.T("平场"), Loc.T("色靶图像"), Loc.T("色靶参考数据"),
            Loc.T("输入 ICC（来源资料）"), Loc.T("光源光谱资料"), Loc.T("相机响应资料"), Loc.T("独立验证扫描"),
            Loc.T("红光 RAW"), Loc.T("绿光 RAW"), Loc.T("蓝光 RAW"));
        SetOptions(_measurement, Loc.T("设备通道相对透射率"), Loc.T("指定光谱响应的透射率"), Loc.T("指定标准的密度"));
        SetOptions(_inputState, Loc.T("输入处理未知"), Loc.T("传感器原始采样"), Loc.T("线性设备通道"), Loc.T("已做颜色转换的像素"));
        SetOptions(_scanMode, Loc.T("扫描模式未知"), Loc.T("透射扫描"), Loc.T("反射扫描"));
        SetOptions(_scanBlack, Loc.T("上游处理未知"), Loc.T("上游未执行"), Loc.T("上游已执行"));
        SetOptions(_scanSpatial, Loc.T("上游处理未知"), Loc.T("上游未执行"), Loc.T("上游已执行"));
        SetOptions(_scanWorkflow, Loc.T("选择已有校准流程"), "SilverFast IT8", "VueScan IT8", "ArgyllCMS",
            Loc.T("厂家维护校准"), Loc.T("高级：实测密度响应"));
        _model.Name = "DeviceModel";
        _name.Name = "ProfileName";
        _files.Name = "ReferenceList";
        ScrollViewer.SetHorizontalScrollBarVisibility(_files, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        _badge.Name = "ReadinessBadge";
        _status.Name = "OperationStatus";
        _metrics.Name = "MeasurementMetrics";
        _matrix.Name = "MatrixCondition";
        _metadata.Name = "RawMetadata";
        SetOptions(_stack, Loc.T("自动（两张均值，三张起中位数）"), Loc.T("单帧"), Loc.T("均值"), Loc.T("中位数"));
        SetOptions(_iccAnswer, Loc.T("不确定（仅记录上游）"), Loc.T("否，导出为未转换线性设备通道（导入时应用 ICC）"),
            Loc.T("是，已在扫描软件内转换（仅记录上游防双转）"));
        _name.Watermark = Loc.T("默认使用设备型号和校准类型");
        _policy.HorizontalAlignment = _iccAnswer.HorizontalAlignment = HorizontalAlignment.Stretch;
        _status.MaxLines = _metrics.MaxLines = 2;
        _status.TextTrimming = _metrics.TextTrimming = TextTrimming.CharacterEllipsis;

        _textFields = [_name, _model, _serial, _conditions, _target, _notes, _definition, _light, _decode, _applied,
            _lens, _aperture, _iso, _exposure, _geometry, _scanSoftware, _scanVersion, _resolution, _scanExposure, _scanExport];
        _choices = [_measurement, _inputState, _scanMode, _scanBlack, _scanSpatial, _scanWorkflow, _policy, _stack, _iccAnswer];
        _save = Action("保存配置", Save, "SaveProfileButton");
        _apply = Action("保存并选用此配置", async () =>
        {
            await Save();
            SelectedProfileId = _id;
            Close();
        }, "SaveAndSelectButton");
        (allowApplySelection ? _apply : _save).Classes.Add("primary");
        _delete = Action("删除", DeleteProfile, "DeleteProfileButton");
        _duplicate = Action("复制", Duplicate, "DuplicateProfileButton");
        _export = Action("导出…", Export, "ExportProfileButton");
        _remove = Action("移除选中参考", () =>
        {
            if (_files.SelectedIndex >= 0)
            {
                _references.RemoveAt(_files.SelectedIndex);
                RefreshFiles();
                _scannerFileDetails.IsVisible = false;
            }
            return Task.CompletedTask;
        }, "RemoveReferenceButton");
        _relocate = Action("重定位选中参考…", () => Relocate(_files.SelectedIndex));
        _missing = Action("重定位缺失参考…", () => Relocate(_missingIndex), "RelocateMissingButton");
        _files.SelectionChanged += (_, _) => UpdateRemove();
        _scannerFileDetails.Header = Loc.T("扫描校准文件识别结果");
        _scannerFileDetails.Content = _scannerFileSummary;
        _scannerFileDetails.IsVisible = false;

        var resources = new MenuFlyout();
        resources.Items.Add(Resource("SilverFast 参考数据", "https://www.silverfast.com/it8calibration/en.html"));
        resources.Items.Add(Resource("Wolf Faust 色靶与数据", "https://www.colorreference.de/targets/index.html"));
        resources.Items.Add(Resource("VueScan 校准说明", "https://www.hamrick.com/vuescan/html/vuesc17.htm"));
        resources.Items.Add(Resource("透射阶梯与校准参考", "https://www.stouffer.net/TransPage.htm"));
        var scannerLinks = new Button { Content = Loc.T("参考资料与色靶资源 ▾"), Flyout = resources };
        var scannerFields = new Border
        {
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    PreferenceCard("扫描软件", Row("扫描软件", _scanSoftware), Row("软件版本", _scanVersion), Row("校准流程／产物来源", _scanWorkflow)),
                    PreferenceCard("采集参数", Row("扫描模式", _scanMode), Row("扫描分辨率", _resolution), Row("曝光／模拟增益", _scanExposure)),
                    PreferenceCard("驱动处理记录", Row("驱动扣黑", _scanBlack), Row("驱动空间／白校正", _scanSpatial)),
                    PreferenceCard("导出与参考", Row("导出位深／曲线／颜色设置", _scanExport), scannerLinks),
                },
            },
        };
        BuildWizard(scannerFields);
        BuildColorChecker(allowApplySelection, applyToRoll);
        var close = new Button { Content = Loc.T("关闭"), IsCancel = true };
        close.Click += (_, _) => Close();
        _scroll.Content = new Grid { Children = { _picker, _editor, _chartEditor } };
        DockPanel.SetDock(_summary, Dock.Top);
        var detail = new DockPanel { Margin = new Thickness(18, 0, 0, 0), Children = { _summary, _scroll } };
        Grid.SetColumn(detail, 1);
        _library = BuildLibrary();
        var body = new Grid { ColumnDefinitions = { _libraryColumn, new ColumnDefinition(1, GridUnitType.Star) },
            Children = { _library, detail } };
        _drawer.Click += (_, _) => { _drawerClosed = !_drawerClosed; UpdateLibraryWidth(); };
        SizeChanged += (_, _) => UpdateLibraryWidth();
        var actions = allowApplySelection ? DialogLayout.Actions(close, _save, _apply) : DialogLayout.Actions(close, _save);
        Content = DialogLayout.Compose(body, actions, null, null, scrollBody: false);
        _camera.IsCheckedChanged += (_, _) => { DraftChanged(); UpdateWorkflow(); };
        _iccAnswer.SelectionChanged += (_, _) =>
        {
            if (_loading || _goal != Goal.ScannerInputIcc) return;
            _inputState.SelectedIndex = (int)(_iccAnswer.SelectedIndex switch
            {
                1 => CaptureSignalState.LinearDeviceChannels, 2 => CaptureSignalState.ColorManagedPixels, _ => CaptureSignalState.Unknown,
            });
        };
        foreach (var field in _textFields)
            field.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) DraftChanged(); };
        foreach (var choice in _choices) choice.SelectionChanged += (_, _) => DraftChanged();
        _inputState.SelectionChanged += (_, _) =>
        {
            if (!_loading && _goal == Goal.ScannerInputIcc) _iccAnswer.SelectedIndex = IccAnswer((CaptureSignalState)_inputState.SelectedIndex);
        };
        _saved.SelectionChanged += async (_, _) =>
        {
            UpdateDelete();
            if (_refreshingProfiles || _saved.SelectedIndex < 0) return;
            var selected = _profiles[_saved.SelectedIndex];
            if (!_chartActive && selected.Id == _id) return;
            if (_isDirty)
            {
                SelectSaved(_chartActive ? "" : _id);
                if (!await ConfirmDraft()) return;
                SelectSaved(selected.Id);
            }
            Load(selected, saved: true);
        };
        Closing += (_, e) =>
        {
            if (!_isDirty || _closingApproved) return;
            e.Cancel = true;
            if (!_promptOpen) Dispatcher.UIThread.Post(ConfirmClose);
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _trainingCanvas.SetImage(null);
            _validationCanvas.SetImage(null);
        };
        Opened += (_, _) => { try { Reload(); } catch (Exception ex) { Report(ex.Message); } };
        if (initialGoal is { } goal) SelectGoal(goal);
        else Load(new());
    }

    private static int IccAnswer(CaptureSignalState state) => state switch
    {
        CaptureSignalState.LinearDeviceChannels => 1, CaptureSignalState.ColorManagedPixels => 2, _ => 0,
    };

    private void UpdateReadiness()
    {
        int Count(Role role) => _references.Count(r => r.Role == role);
        bool complete = !string.IsNullOrWhiteSpace(_model.Text) && _goal switch
        {
            Goal.CameraDarkOpen => Count(Role.Dark) > 0 && Count(Role.OpenGate) > 0
                && (_stack.SelectedIndex != (int)ReferenceStackingPolicy.SingleFrame || Count(Role.Dark) + Count(Role.OpenGate) == 2)
                && _inputState.SelectedIndex == (int)CaptureSignalState.RawSensorSamples && _measurement.SelectedIndex == 0,
            Goal.CameraRgbLight => Count(Role.RgbLightRed) == 1 && Count(Role.RgbLightGreen) == 1
                && Count(Role.RgbLightBlue) == 1 && Count(Role.FlatField) <= 1,
            Goal.CameraFlatField => Count(Role.FlatField) == 1,
            Goal.ScannerInputIcc => _iccAnswer.SelectedIndex == 1 ? Count(Role.InputIcc) == 1 : _references.Count > 0,
            Goal.ScannerMeasuredDensity => Count(Role.TargetImage) == 1 && Count(Role.ValidationImage) == 1
                && Count(Role.TargetData) == 1 && !string.IsNullOrWhiteSpace(_target.Text)
                && !SameScan(_references.First(r => r.Role == Role.TargetImage), _references.First(r => r.Role == Role.ValidationImage)),
            Goal.RecordUpstream => true,
            _ => false,
        };
        _badge.Text = !complete || _missingIndex >= 0 ? Loc.T("未完成")
            : _stage switch
            {
                EvidenceStage.Measured => Loc.T("已体检通过"),
                EvidenceStage.Verified => Loc.T("文件已核验"),
                EvidenceStage.Registered => Loc.T("已登记"),
                _ => Loc.T("未完成"),
            };
        foreach (var (role, slot) in _slots)
        {
            var matches = _references.Where(r => r.Role == role).ToArray();
            slot.Status.Text = matches.Length == 0 ? Loc.T("未选择")
                : matches.Any(r => _missingFiles.Contains(r.Path)) ? Loc.T("缺失")
                : _stage >= EvidenceStage.Verified ? Loc.T("已核验") : Loc.T("已登记");
        }
        _missing.IsVisible = _missingIndex >= 0;
    }

    private void DraftChanged()
    {
        if (_loading) return;
        _measurementMetrics = null;
        _metrics.Text = "";
        if (!_isDirty && _stage == EvidenceStage.Registered) Report(Loc.T("配置有未保存的更改。"));
        _isDirty = true;
        if (_stage >= EvidenceStage.Verified) Report(Loc.T("配置已更改，请重新核验。"));
        _stage = _references.Count > 0 ? EvidenceStage.Registered : EvidenceStage.Unregistered;
        UpdateReadiness();
    }

    private void SelectSaved(string id)
    {
        _refreshingProfiles = true;
        try { _saved.SelectedIndex = Array.FindIndex(_profiles, p => p.Id == id); }
        finally { _refreshingProfiles = false; }
    }

    private async void ConfirmClose()
    {
        if (_closed || !await ConfirmDraft()) return;
        _closingApproved = true;
        Close();
    }

    private async Task<bool> ConfirmDraft()
    {
        if (!_isDirty) return true;
        if (_promptOpen) return false;
        _promptOpen = true;
        try
        {
            var prompt = new Window
            {
                Title = Title, Classes = { "dialog" }, Width = 460, SizeToContent = SizeToContent.Height,
                CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            };
            Button Choice(string label, DraftChoice choice)
            {
                var button = new Button { Content = label, IsCancel = choice == DraftChoice.Cancel };
                if (choice == DraftChoice.Save) button.Classes.Add("primary");
                button.Click += (_, _) => prompt.Close(choice);
                return button;
            }
            prompt.Content = DialogLayout.Compose(Note(_chartActive ? "色卡配置有未保存的更改。是否保存？" : "设备配置有未保存的更改。是否保存？"), DialogLayout.Actions(
                Choice(Loc.T("取消"), DraftChoice.Cancel), Choice(Loc.T("放弃更改"), DraftChoice.Discard),
                Choice(Loc.T("保存更改"), DraftChoice.Save)));
            var result = await prompt.ShowDialog<DraftChoice>(this);
            if (result == DraftChoice.Save)
            {
                if (_chartActive) SaveChart(); else await Save();
            }
            return result != DraftChoice.Cancel;
        }
        catch (Exception ex) { Report(ex.Message); return false; }
        finally { _promptOpen = false; }
    }

    private void Report(string message)
    {
        if (_closed) return;
        string[] lines = message.ReplaceLineEndings().Split(Environment.NewLine);
        _status.Text = lines[0];
        _metrics.Text = lines.Length > 1 ? lines[1] : _measurementMetrics ?? "";
        _metrics.IsVisible = !string.IsNullOrEmpty(_metrics.Text);
        ToolTip.SetTip(_metrics, _metrics.Text);
        ToolTip.SetTip(_status, message);
        _history.Enqueue($"{DateTime.Now:HH:mm:ss}  {message}");
        if (_history.Count > 50) _history.Dequeue();
        _log.Text = string.Join("\n\n", _history.Reverse());
    }

    private static void SetOptions(ComboBox choice, params string[] options)
    {
        choice.ItemsSource = options;
        choice.SelectedIndex = 0;
    }

    private static TextBlock Note(string? text = null) => new()
    {
        Text = text is null ? null : Loc.T(text),
        Classes = { "dialogNote" }, TextWrapping = TextWrapping.Wrap,
    };

    private static TextBlock CategoryTitle(string title) => new()
    {
        Text = Loc.T(title), Classes = { "preferenceCategoryTitle" },
    };

    private static Border PreferenceCard(string title, params Control[] content)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = Loc.T(title), Classes = { "sectionHead" } });
        foreach (Control item in content) panel.Children.Add(item);
        return new Border { Child = panel, Classes = { "preferenceCard" } };
    }

    private static Grid Row(string label, Control control) => DialogLayout.SettingRow(Loc.T(label), control);

    private Button Action(string label, Func<Task> work, string? name = null)
    {
        var button = new Button { Content = Loc.T(label), Name = name };
        _actions.Add(button);
        button.Click += async (_, _) =>
        {
            if (_busy || _promptOpen || _closed) return;
            SetBusy(true);
            try { await work(); }
            catch (Exception ex)
            {
                Report(ex.GetBaseException().Message);
                if (_picker.IsVisible)
                {
                    _libraryWarning.Text = ex.GetBaseException().Message;
                    _libraryWarning.IsVisible = true;
                }
            }
            finally { if (!_closed) SetBusy(false); }
        };
        return button;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        foreach (var button in _actions) button.IsEnabled = !busy;
        foreach (var field in _textFields) field.IsReadOnly = busy;
        foreach (var choice in _choices) choice.IsEnabled = !busy;
        _systemProfiles.IsEnabled = _chartEditor.IsEnabled = !busy;
        _role.IsEnabled = _saved.IsEnabled = _camera.IsEnabled = _scanner.IsEnabled = !busy;
        UpdateRemove();
        UpdateDelete();
        UpdateWorkflow();
    }

    private void UpdateDelete() => _duplicate.IsEnabled = _delete.IsEnabled = !_busy &&
        (_chartActive ? _systemProfiles.SelectedIndex >= 0 : _saved.SelectedIndex >= 0);

    private void UpdateRemove() => _relocate.IsEnabled = _remove.IsEnabled = !_busy && _files.SelectedIndex >= 0;

    private DeviceCalibrationProfile ValidatedSnapshot()
    {
        string model = _model.Text?.Trim() ?? "";
        if (model.Length == 0)
        {
            _model.Focus();
            _model.BringIntoView();
            throw new InvalidOperationException(Loc.T("请填写设备型号。"));
        }
        var profile = new DeviceCalibrationProfile
        {
            Id = _id, Name = string.IsNullOrWhiteSpace(_name.Text) ? model + " · " + TagFor(_goal) : _name.Text.Trim(), DeviceModel = model,
            Capability = _goal == Goal.ScannerInputIcc && _iccAnswer.SelectedIndex != 1 ? Goal.RecordUpstream : _goal,
            BadPixelPolicy = (CameraBadPixelPolicy)_policy.SelectedIndex, MaxRepairedSampleFraction = _repairLimit,
            StackingPolicy = (ReferenceStackingPolicy)_stack.SelectedIndex,
            Kind = _camera.IsChecked == true ? CalibrationDeviceKind.CameraCopy : CalibrationDeviceKind.Scanner, DeviceSerial = _serial.Text ?? "",
            CaptureConditions = _conditions.Text ?? "", TargetIdentifier = _target.Text ?? "",
            MeasurementTarget = (CaptureMeasurementTarget)_measurement.SelectedIndex,
            InputState = (CaptureSignalState)_inputState.SelectedIndex,
            MeasurementDefinition = _definition.Text ?? "", LightSource = _light.Text ?? "",
            DecodeRecipe = _decode.Text ?? "", AlreadyAppliedCorrections = _applied.Text ?? "",
            Camera = new() { Lens = _lens.Text ?? "", Aperture = _aperture.Text ?? "", Iso = _iso.Text ?? "",
                Exposure = _exposure.Text ?? "", Geometry = _geometry.Text ?? "" },
            Scanner = new() { Software = _scanSoftware.Text ?? "", SoftwareVersion = _scanVersion.Text ?? "",
                Mode = (ScannerAcquisitionMode)_scanMode.SelectedIndex, Resolution = _resolution.Text ?? "",
                ExposureAndGain = _scanExposure.Text ?? "", BlackCorrection = (UpstreamCorrectionState)_scanBlack.SelectedIndex,
                SpatialCorrection = (UpstreamCorrectionState)_scanSpatial.SelectedIndex, ExportSettings = _scanExport.Text ?? "",
                Workflow = (ScannerCalibrationWorkflow)_scanWorkflow.SelectedIndex },
            Notes = _notes.Text ?? "", References = _references.ToArray(),
        };
        profile.Validate();
        return profile;
    }

    private void Load(DeviceCalibrationProfile p, bool saved = false)
    {
        _loading = true;
        try
        {
            _chartActive = false;
            _systemProfiles.SelectedIndex = -1;
            _trainingCanvas.SetImage(null);
            _validationCanvas.SetImage(null);
            _goal = p.Capability == Goal.Unspecified && !saved && string.IsNullOrEmpty(p.Name)
                ? Goal.Unspecified : p.EffectiveCapability();
            if (_goal == Goal.RecordUpstream && p.Kind == CalibrationDeviceKind.Scanner
                && p.InputState is CaptureSignalState.Unknown or CaptureSignalState.ColorManagedPixels
                && p.References.Any(r => r.Role == Role.InputIcc))
                _goal = Goal.ScannerInputIcc;
            _role.SelectedIndex = (int)(_goal == Goal.ScannerMeasuredDensity ? Role.TargetImage : Role.TargetData);
            _repairLimit = p.MaxRepairedSampleFraction;
            SetOptions(_policy, Loc.F($"实用生产模式（允许修补 ≤ {_repairLimit * 100:G}% 孤立坏点，推荐）"), Loc.T("严格物理测量（零坏点容错）"));
            _policy.SelectedIndex = (int)p.BadPixelPolicy;
            _stack.SelectedIndex = (int)p.StackingPolicy;
            _iccAnswer.SelectedIndex = IccAnswer(p.InputState);
            _scannerDetails.IsExpanded = _goal == Goal.ScannerMeasuredDensity;
            _metadata.Text = string.IsNullOrWhiteSpace(p.Camera.Iso) ? ""
                : $"{p.DeviceModel} · {p.Camera.Lens} · {p.Camera.Aperture} · ISO {p.Camera.Iso} · {p.Camera.Exposure}";
            _matrix.Text = "";
            _scroll.Offset = default;
            _id = p.Id; _name.Text = p.Name; _model.Text = p.DeviceModel; _serial.Text = p.DeviceSerial;
            (p.Kind == CalibrationDeviceKind.CameraCopy ? _camera : _scanner).IsChecked = true;
            _conditions.Text = p.CaptureConditions;
            _target.Text = p.TargetIdentifier; _notes.Text = p.Notes;
            _measurement.SelectedIndex = (int)p.MeasurementTarget; _inputState.SelectedIndex = (int)p.InputState;
            _definition.Text = p.MeasurementDefinition; _light.Text = p.LightSource;
            _decode.Text = p.DecodeRecipe; _applied.Text = p.AlreadyAppliedCorrections;
            _lens.Text = p.Camera.Lens; _aperture.Text = p.Camera.Aperture; _iso.Text = p.Camera.Iso;
            _exposure.Text = p.Camera.Exposure; _geometry.Text = p.Camera.Geometry;
            _scanSoftware.Text = p.Scanner.Software; _scanVersion.Text = p.Scanner.SoftwareVersion;
            _scanMode.SelectedIndex = (int)p.Scanner.Mode; _resolution.Text = p.Scanner.Resolution;
            _scanExposure.Text = p.Scanner.ExposureAndGain; _scanBlack.SelectedIndex = (int)p.Scanner.BlackCorrection;
            _scanSpatial.SelectedIndex = (int)p.Scanner.SpatialCorrection; _scanExport.Text = p.Scanner.ExportSettings;
            _scanWorkflow.SelectedIndex = (int)p.Scanner.Workflow;
            _missingFiles.Clear();
            _references.Clear(); _references.AddRange(p.References); RefreshFiles(changed: false);
            _scannerFileDetails.IsVisible = false;
            _scannerFileDetails.IsExpanded = false;
            _scannerFileSummary.Text = null;
            _advanced.IsExpanded = false;
            UpdateWorkflow();
        }
        finally { _loading = false; }
        _measurementMetrics = null;
        _isDirty = false;
        _stage = saved || _references.Count > 0 ? EvidenceStage.Registered : EvidenceStage.Unregistered;
        UpdateReadiness();
        UpdateDelete();
        if (saved) Report(Loc.T("参考配置已载入，尚未进行设备校准。编辑后请保存。"));
    }
    private void Reload(string? selectedId = null)
    {
        _profiles = _store.LoadAll();
        _refreshingProfiles = true;
        try
        {
            ReloadChartLibrary();
            _saved.ItemsSource = _profiles;
            _saved.SelectedIndex = Array.FindIndex(_profiles, p => p.Id == selectedId);
        }
        finally { _refreshingProfiles = false; }
        var errors = _store.LoadErrors.Concat(_systemStore.LoadErrors).ToArray();
        _libraryWarning.IsVisible = errors.Length > 0;
        _libraryWarning.Text = Loc.T("以下配置无法载入：") + "\n" + string.Join("\n", errors);
        UpdateDelete();
    }
    private MenuItem Resource(string label, string url)
    {
        var item = new MenuItem { Header = Loc.T(label) };
        item.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { Report(ex.Message); }
        };
        return item;
    }

    private void RefreshFiles(bool changed = true)
    {
        _files.SelectedIndex = -1;
        _files.ItemsSource = _references.Select(r => $"{((string[])_role.ItemsSource!)[(int)r.Role]} · {r.Path}\nSHA-256  {r.Sha256}").ToArray();
        foreach (var (role, slot) in _slots)
        {
            var label = slot.File;
            var paths = _references.Where(r => r.Role == role).Select(r => r.Path).ToArray();
            slot.Pick.Content = paths.Length > 0 ? Loc.T("替换…")
                : role is Role.InputIcc or Role.TargetData ? Loc.T("导入…") : Loc.T("选择…");
            label.Text = paths.Length == 0 ? Loc.T("尚未选择文件") : $"{paths.Length} × {Path.GetFileName(paths[0])}";
            ToolTip.SetTip(label, string.Join("\n", paths));
        }
        _missingFiles.RemoveWhere(path => !_references.Any(r => r.Path == path));
        _missingIndex = _references.FindIndex(r => _missingFiles.Contains(r.Path));
        _matrix.Text = "";
        if (_references.Count == 0) _metadata.Text = "";
        UpdateRemove();
        if (changed) DraftChanged(); else UpdateReadiness();
    }

    private void UpdateWorkflow()
    {
        UpdateLibraryWidth();
        _targetLabel.Text = _goal == Goal.ScannerMeasuredDensity
            ? Loc.T("色靶批次／序列号（必填）") : Loc.T("色靶批次／序列号（可选）");
        _chartEditor.IsVisible = _chartActive;
        _picker.IsVisible = !_chartActive && _goal == Goal.Unspecified;
        _summary.IsVisible = !_picker.IsVisible;
        _editor.IsVisible = _save.IsVisible = _apply.IsVisible = !_picker.IsVisible && !_chartActive;
        UpdateChartControls();
        _export.IsEnabled = !_busy && (_editor.IsVisible || _chartActive && _solved != null && !_solutionStale);
        _goalTitle.Text = _chartActive ? Loc.T("系统色卡标定（ColorChecker 24）") : _titles.GetValueOrDefault(_goal);
        if (_chartActive) _badge.Text = _solved == null ? Loc.T("未完成") : _solutionStale ? Loc.T("待重新求解") : Loc.T("已验证");
        foreach (var (control, goals) in _sections) control.IsVisible = goals.Contains(_goal);
        _scannerDetails.IsVisible = _camera.IsChecked != true;
        _inputState.IsEnabled = !_busy && _goal != Goal.ScannerInputIcc;
        _scanWorkflow.IsEnabled = !_busy && _goal != Goal.ScannerMeasuredDensity;
    }

    private async Task Duplicate()
    {
        if (!await ConfirmDraft()) return;
        if (_chartActive)
        {
            if (_systemProfiles.SelectedItem is FilmSystemProfile selected)
                LoadChart(selected with { Id = Guid.NewGuid().ToString("N"), Name = selected.Name + Loc.T(" · 副本") }, draft: true);
            return;
        }
        if (_saved.SelectedItem is not DeviceCalibrationProfile p) return;
        _saved.SelectedIndex = -1;
        Load(p with { Id = Guid.NewGuid().ToString("N"), Name = p.Name + Loc.T(" · 副本") });
        _isDirty = true;
        Report(Loc.T("已复制为新草稿，请保存配置。"));
    }

    private async Task DeleteProfile()
    {
        var chart = _systemProfiles.SelectedItem as FilmSystemProfile;
        if (chart == null && (_saved.SelectedIndex < 0 || _profiles[_saved.SelectedIndex].Id != _id)) return;
        string name = chart?.Name ?? _profiles[_saved.SelectedIndex].Name;
        bool confirmed = false;
        await new InfoDialog(Loc.T("删除配置"),
                Loc.F($"删除配置「{name}」并放弃未保存的更改？外部参考文件将保留。"))
            .WithAction(Loc.T("删除配置"), Loc.T("取消"), () => confirmed = true, isDefault: false)
            .ShowDialog(this);
        if (!confirmed || _closed) return;
        if (chart != null) _systemStore.Delete(chart.Id); else _store.Delete(_id);
        Reload();
        Load(new DeviceCalibrationProfile());
        Report(Loc.T("已删除配置，外部参考文件已保留。"));
    }

    private async Task New()
    {
        if (!await ConfirmDraft()) return;
        _saved.SelectedIndex = -1;
        Load(new());
    }

    private async Task AddReference()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new() { Title = Loc.T("选择参考文件"), AllowMultiple = true });
        var role = (CalibrationReferenceRole)_role.SelectedIndex;
        var pending = new List<CalibrationReference>();
        foreach (var file in files)
        {
            string path = file.TryGetLocalPath() ?? throw new IOException(Loc.T("请选择本地文件。"));
            pending.Add(await Task.Run(() => DeviceCalibrationStore.Register(role, path)));
        }
        if (_closed || pending.Count == 0) return;
        _references.AddRange(pending); RefreshFiles();
        Report(Loc.T("已登记参考 · 请保存配置，尚未验证测量内容。"));
    }
    private Task Save()
    {
        var p = ValidatedSnapshot();
        _store.Save(p);
        _loading = true;
        try { _name.Text = p.Name; }
        finally { _loading = false; }
        Reload(p.Id);
        _isDirty = false;
        if (_stage == EvidenceStage.Unregistered) _stage = EvidenceStage.Registered;
        UpdateReadiness();
        Report(Loc.T("已保存配置，尚未应用到当前卷")
            + (_store.LoadErrors.Length == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, _store.LoadErrors)));
        return Task.CompletedTask;
    }
    private async Task Check()
    {
        // File integrity is independent of the name and model entered in step 3.
        var references = _references.ToArray();
        var issues = await Task.Run(() => DeviceCalibrationStore.CheckReferences(references));
        if (_closed) return;
        _missingFiles.Clear();
        _missingFiles.UnionWith(issues);
        _missingIndex = _references.FindIndex(r => _missingFiles.Contains(r.Path));
        if (issues.Length > 0)
        {
            _measurementMetrics = null;
            _matrix.Text = "";
        }
        if (references.Length > 0)
            _stage = issues.Length != 0 ? EvidenceStage.Registered
                : _stage == EvidenceStage.Measured ? EvidenceStage.Measured : EvidenceStage.Verified;
        UpdateReadiness();
        if (issues.Length == 0 && _goal == Goal.CameraRgbLight) await CheckMatrix();
        Report(references.Length == 0 ? Loc.T("尚未添加参考文件。")
            : issues.Length == 0 ? Loc.T("摘要校验一致 · 仅核验文件，未验证色彩或设备适用性。")
            : Loc.T("以下参考缺失、已改变或无法读取：") + "\n" + string.Join("\n", issues));
    }
    private async Task MeasureCameraSample()
    {
        var p = ValidatedSnapshot();
        var files = await StorageProvider.OpenFilePickerAsync(new() { Title = Loc.T("选择同条件相机 RAW 样本"), AllowMultiple = false });
        if (_closed || files.Count == 0) return;
        string path = files[0].TryGetLocalPath() ?? throw new IOException(Loc.T("请选择本地文件。"));
        _measurementMetrics = null;
        _stage = _references.Count > 0 ? EvidenceStage.Registered : EvidenceStage.Unregistered;
        UpdateReadiness();
        Report(Loc.T("正在读取原始采样并测量透射率…"));
        var result = await Task.Run(() => CapturePreflight.CheckCameraSample(p, path));
        if (_closed) return;
        if (result.Sample is { } d)
            _measurementMetrics = Loc.F($"可用 {d.UsableSamples}/{d.TotalSamples} · 修补 {d.RepairedSamples} · 未修补 {d.UnrepairedSamples} · 高于无片场 {d.AboveOpenSamples}");
        if (!result.CanProceed || result.Sample is null)
        {
            Report(string.Join(Environment.NewLine, result.Issues.Select(i => i.Message)));
            return;
        }
        ReportMeasurement(Loc.T("已执行样本测量（仅试算，未应用至胶卷）"),
            _measurementMetrics!);
    }

    internal void ReportMeasurement(string status, string metrics)
    {
        if (_closed) return;
        _stage = EvidenceStage.Measured;
        _measurementMetrics = metrics;
        UpdateReadiness();
        Report(status + Environment.NewLine + metrics);
    }

    private async Task Import()
    {
        if (!await ConfirmDraft()) return;
        var files = await StorageProvider.OpenFilePickerAsync(new() { Title = Loc.T("导入设备或系统色卡配置"), AllowMultiple = false });
        if (_closed || files.Count == 0) return;
        string path = files[0].TryGetLocalPath() ?? throw new IOException(Loc.T("请选择本地文件。"));
        if (new FileInfo(path).Length <= 1024 * 1024)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty(nameof(FilmSystemProfile.InputPrimaries), out _))
            {
                LoadChart(FilmSystemProfileStore.Read(path) with { Id = Guid.NewGuid().ToString("N") }, draft: true);
                return;
            }
        }
        var p = DeviceCalibrationStore.Read(path);
        Load(p with { Id = Guid.NewGuid().ToString("N") });
        _isDirty = true;
        _saved.SelectedIndex = -1;
        Report(Loc.T("配置已导入为新草稿，请核验外部参考并保存。"));
    }
    private async Task Export()
    {
        if (_chartActive)
        {
            var profile = ChartSnapshot();
            var output = await StorageProvider.SaveFilePickerAsync(new() { Title = Loc.T("导出配置（不含参考文件）"),
                SuggestedFileName = "film-system.json", DefaultExtension = "json" });
            if (!_closed && output?.TryGetLocalPath() is { } path) FilmSystemProfileStore.Export(profile, path);
            return;
        }
        var p = ValidatedSnapshot();
        var file = await StorageProvider.SaveFilePickerAsync(new() { Title = Loc.T("导出配置（不含参考文件）"), SuggestedFileName = "device-calibration.json", DefaultExtension = "json" });
        if (_closed || file is null) return;
        DeviceCalibrationStore.Export(p, file.TryGetLocalPath() ?? throw new IOException(Loc.T("请选择本地文件。")));
        Report(Loc.T("已导出配置，包含参考的本机完整路径；分享时需另行携带参考文件。"));
    }
}
