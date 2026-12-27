using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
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
    private bool _refreshingProfiles;
    private readonly List<CalibrationReference> _references = [];
    private readonly ComboBox _saved = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly RadioButton _camera = new() { GroupName = "Workflow", Classes = { "segment" }, IsChecked = true };
    private readonly RadioButton _scanner = new() { GroupName = "Workflow", Classes = { "segment" } };
    private readonly Grid _header = new() { ColumnDefinitions = new ColumnDefinitions("Auto,16,*"), Margin = new Thickness(0, 0, 0, 16) };
    private readonly Queue<string> _history = new();
    private readonly SelectableTextBlock _log = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _role = new(), _measurement = new(), _inputState = new();
    private readonly TextBox _definition = new(), _light = new(), _decode = new(), _applied = new();
    private readonly TextBox _lens = new(), _aperture = new(), _iso = new(), _exposure = new(), _geometry = new();
    private readonly TextBox _scanSoftware = new(), _scanVersion = new(), _resolution = new(), _scanExposure = new(), _scanExport = new();
    private readonly ComboBox _scanMode = new(), _scanBlack = new(), _scanSpatial = new(), _scanWorkflow = new();
    private readonly ListBox _category;
    private readonly Control[] _pages;
    private readonly Border _cameraFields, _scannerFields, _cameraWorkflow, _scannerWorkflow;
    private readonly TextBlock _darkFile = Note(), _openFile = Note(), _measurementNote = Note();
    private readonly TextBox _name = new(), _model = new(), _serial = new(), _conditions = new(), _target = new(), _notes = new();
    private readonly TextBlock _status = Note();
    private readonly Expander _scannerFileDetails = new();
    private readonly TextBlock _scannerFileSummary = Note();
    private readonly ListBox _files = new() { MinHeight = 90, MaxHeight = 160 };
    private readonly Grid _body = new() { ColumnDefinitions = new ColumnDefinitions("148,1,*") };
    private readonly StackPanel _footer = new() { Spacing = 8 };

    public DeviceCalibrationDialog()
    {
        Title = Loc.T("设备校准"); Classes.Add("dialog");
        Width = 820; Height = 680; MinWidth = 660; MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _camera.Content = Loc.T("相机翻拍");
        _scanner.Content = Loc.T("扫描仪");
        SetOptions(_role, Loc.T("暗场"), Loc.T("无片场"), Loc.T("平场"), Loc.T("色靶图像"), Loc.T("色靶参考数据"),
            Loc.T("输入 ICC（来源资料）"), Loc.T("光源光谱资料"), Loc.T("相机响应资料"), Loc.T("独立验证扫描"));
        SetOptions(_measurement, Loc.T("设备通道相对透射率"), Loc.T("指定光谱响应的透射率"), Loc.T("指定标准的密度"));
        SetOptions(_inputState, Loc.T("输入处理未知"), Loc.T("传感器原始采样"), Loc.T("线性设备通道"), Loc.T("已做颜色转换的像素"));
        SetOptions(_scanMode, Loc.T("扫描模式未知"), Loc.T("透射扫描"), Loc.T("反射扫描"));
        SetOptions(_scanBlack, Loc.T("上游处理未知"), Loc.T("上游未执行"), Loc.T("上游已执行"));
        SetOptions(_scanSpatial, Loc.T("上游处理未知"), Loc.T("上游未执行"), Loc.T("上游已执行"));
        SetOptions(_scanWorkflow, Loc.T("选择已有校准流程"), "SilverFast IT8", "VueScan IT8", "ArgyllCMS",
            Loc.T("厂家维护校准"), Loc.T("高级：实测密度响应"));
        _saved.PlaceholderText = Loc.T("选择已保存的配置");
        _name.Watermark = Loc.T("默认使用设备型号");

        var profileActions = DialogLayout.Actions(Action("新建", New), Action("导入配置…", Import));
        DockPanel.SetDock(profileActions, Dock.Right);
        var device = CategoryPage(CategoryTitle("设备配置"),
            PreferenceCard("基本信息", Row("设备型号", _model),
                Row("配置名称", _name), Row("设备序列号（可选）", _serial)));

        _cameraWorkflow = PreferenceCard("相机翻拍",
            Note("选择同一曝光条件下的暗场和无片场 RAW，再选一张内容 RAW 试算。"),
            CameraReferenceRow("选择暗场 RAW…", CalibrationReferenceRole.Dark, _darkFile),
            CameraReferenceRow("选择无片场 RAW…", CalibrationReferenceRole.OpenGate, _openFile),
            Action("测量相机样本…", MeasureCameraSample));
        _scannerFileDetails.Header = Loc.T("扫描校准文件识别结果");
        _scannerFileDetails.Content = _scannerFileSummary;
        _scannerFileDetails.IsVisible = false;
        var advancedScanner = new Expander
        {
            Header = Loc.T("高级：自定义实测密度响应"),
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    Note("在采集参数中记录扫描状态，在参考与记录中登记训练图、独立验证扫描和实测密度参考。"),
                    DialogLayout.Actions(Action("导出扫描参考模板…", ExportScannerTemplate), Action("拟合扫描仪响应…", FitScannerResponse)),
                },
            },
        };
        _scannerWorkflow = PreferenceCard("扫描仪",
            Note("可登记已有的输入 ICC、色靶参考数据或测量表。"),
            Action("导入标准扫描校准文件…", ImportScannerStandardAsset), _scannerFileDetails, advancedScanner);
        var guide = Action("采集说明…", () => new CalibrationCollectionGuide(_camera.IsChecked == true).ShowDialog(this));
        DockPanel.SetDock(guide, Dock.Right);
        var assetTitle = CategoryTitle("校准素材");
        assetTitle.VerticalAlignment = VerticalAlignment.Center;
        var assets = CategoryPage(new DockPanel { Children = { guide, assetTitle } }, _cameraWorkflow, _scannerWorkflow);

        _cameraFields = PreferenceCard("相机参数",
            Row("镜头", _lens), Row("光圈", _aperture), Row("ISO", _iso), Row("曝光时间", _exposure),
            Row("倍率／片架／位置", _geometry));
        var scannerLinks = DialogLayout.Actions(
            Resource("SilverFast 参考数据", "https://www.silverfast.com/it8calibration/en.html"),
            Resource("Wolf Faust 色靶与数据", "https://www.colorreference.de/targets/index.html"),
            Resource("VueScan 校准说明", "https://www.hamrick.com/vuescan/html/vuesc17.htm"),
            Resource("透射阶梯与校准参考", "https://www.stouffer.net/TransPage.htm"));
        _scannerFields = PreferenceCard("扫描参数",
            Row("扫描软件", _scanSoftware), Row("软件版本", _scanVersion), Row("校准流程／产物来源", _scanWorkflow),
            Row("扫描模式", _scanMode), Row("扫描分辨率", _resolution), Row("曝光／模拟增益", _scanExposure),
            Row("驱动扣黑", _scanBlack), Row("驱动空间／白校正", _scanSpatial),
            Row("导出位深／曲线／颜色设置", _scanExport), scannerLinks);
        var capture = CategoryPage(CategoryTitle("采集参数"), _cameraFields, _scannerFields,
            PreferenceCard("测量模型", Row("物理测量目标", _measurement), Row("输入数据状态", _inputState), _measurementNote));

        var remove = Action("移除选中参考", () => { if (_files.SelectedIndex is int i && i >= 0) { _references.RemoveAt(i); RefreshFiles(); } return Task.CompletedTask; });
        var references = CategoryPage(CategoryTitle("参考与记录"),
            PreferenceCard("参考文件", Row("参考类型", _role), _files,
                DialogLayout.Actions(Action("添加参考…", AddReference), remove, Action("核验参考", Check))),
            PreferenceCard("采集记录",
                Row("参考量定义与来源（可选）", _definition), Row("光源与工作模式（可选）", _light),
                Row("解码／扫描软件与设置（可选）", _decode), Row("输入已执行的校正（可选）", _applied),
                Row("采集条件", _conditions), Row("色靶批次／序列号（可选）", _target), Row("备注（可选）", _notes)));

        _pages = [device, assets, capture, references];
        var pageHost = new Grid();
        foreach (Control page in _pages) pageHost.Children.Add(page);
        var pageScroll = new ScrollViewer
        {
            Content = pageHost,
            Margin = new Thickness(20, 0, 0, 0),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        _category = new ListBox
        {
            ItemsSource = new[] { Loc.T("设备配置"), Loc.T("校准素材"), Loc.T("采集参数"), Loc.T("参考与记录") },
            ItemTemplate = new FuncDataTemplate<string>((label, _) => new TextBlock
            {
                Text = label, TextWrapping = TextWrapping.Wrap,
            }),
            Classes = { "preferencesNav" },
        };
        _category.SelectionChanged += (_, _) =>
        {
            ShowCategory();
            pageScroll.Offset = default;
        };
        SelectCategory(0);
        _body.Children.Add(_category);
        var divider = new Border { Background = App.Current?.FindResource("BorderSoftBrush") as IBrush };
        Grid.SetColumn(divider, 1);
        _body.Children.Add(divider);
        Grid.SetColumn(pageScroll, 2);
        _body.Children.Add(pageScroll);

        _header.Children.Add(new Border
        {
            Classes = { "segmentGroove" }, VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _camera, _scanner } },
        });
        var picker = new DockPanel { Children = { profileActions, _saved } };
        Grid.SetColumn(picker, 2);
        _header.Children.Add(picker);
        var close = new Button { Content = Loc.T("关闭"), IsCancel = true }; close.Click += (_, _) => Close();
        var save = Action("保存配置", Save);
        save.Classes.Add("primary");
        _status.MaxLines = 2;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        _footer.Children.Add(_status);
        _footer.Children.Add(new Expander
        {
            Classes = { "disclosureRow" }, Header = Loc.T("测量与操作记录"),
            Content = new ScrollViewer { MaxHeight = 128, Content = _log },
        });
        _footer.Children.Add(Note("导出配置包含本机路径，不包含参考文件"));
        _footer.Children.Add(DialogLayout.Actions(Action("导出配置…", Export), close, save));
        Content = DialogLayout.Compose(_body, _footer, _header, null, scrollBody: false);
        _camera.IsCheckedChanged += (_, _) => UpdateWorkflow();
        Report(Loc.T("选择或新建设备配置，登记参考后可核验文件摘要。"));
        _measurement.SelectionChanged += (_, _) => UpdateMeasurementNote();
        _inputState.SelectionChanged += (_, _) => UpdateMeasurementNote();
        _saved.SelectionChanged += (_, _) =>
        {
            if (!_refreshingProfiles && _saved.SelectedIndex >= 0)
                Load(_profiles[_saved.SelectedIndex], saved: true);
        };
        Opened += (_, _) => { try { Reload(); } catch (Exception ex) { Report(ex.Message); } };
        UpdateWorkflow();
        RefreshFiles();
        UpdateMeasurementNote();
    }

    private void Report(string message)
    {
        _status.Text = message.Split('\n')[0];
        ToolTip.SetTip(_status, message);
        _history.Enqueue($"{DateTime.Now:HH:mm:ss}  {message}");
        if (_history.Count > 50) _history.Dequeue();
        _log.Text = string.Join("\n\n", _history.Reverse());
    }

    private void SelectCategory(int index)
    {
        _category.SelectedIndex = index;
        ShowCategory();
    }

    private static void SetOptions(ComboBox choice, params string[] options)
    {
        choice.ItemsSource = options;
        choice.SelectedIndex = 0;
    }

    private void ShowCategory()
    {
        for (int i = 0; i < _pages.Length; i++)
            _pages[i].IsVisible = i == _category.SelectedIndex;
    }

    private static TextBlock Note(string? text = null) => new()
    {
        Text = text is null ? null : Loc.T(text),
        Classes = { "dialogNote" },
    };

    private static TextBlock CategoryTitle(string title) => new()
    {
        Text = Loc.T(title), Classes = { "preferenceCategoryTitle" },
    };

    private static StackPanel CategoryPage(Control title, params Control[] content)
    {
        var page = new StackPanel { Spacing = 10 };
        page.Children.Add(title);
        foreach (Control item in content) page.Children.Add(item);
        return page;
    }

    private static Border PreferenceCard(string title, params Control[] content)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = Loc.T(title), Classes = { "sectionHead" } });
        foreach (Control item in content) panel.Children.Add(item);
        return new Border { Child = panel, Classes = { "preferenceCard" } };
    }

    private static Grid Row(string label, Control control) => DialogLayout.SettingRow(Loc.T(label), control);

    private DockPanel CameraReferenceRow(string label, CalibrationReferenceRole role, TextBlock file)
    {
        var button = Action(label, () => ChooseCameraReference(role));
        button.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(button, Dock.Left);
        file.VerticalAlignment = VerticalAlignment.Center;
        return new DockPanel { Children = { button, file } };
    }

    private Button Action(string label, Func<Task> work)
    {
        var button = new Button { Content = Loc.T(label) };
        button.Click += async (_, _) =>
        {
            _header.IsEnabled = _body.IsEnabled = false; _footer.IsEnabled = false;
            try { await work(); } catch (Exception ex) { Report(ex.Message); }
            finally { _header.IsEnabled = _body.IsEnabled = true; _footer.IsEnabled = true; }
        };
        return button;
    }

    private DeviceCalibrationProfile ValidatedSnapshot()
    {
        string model = _model.Text?.Trim() ?? "";
        if (model.Length == 0)
        {
            SelectCategory(0);
            throw new InvalidOperationException(Loc.T("请填写设备型号。"));
        }
        var profile = new DeviceCalibrationProfile
        {
            Id = _id, Name = string.IsNullOrWhiteSpace(_name.Text) ? model : _name.Text.Trim(), DeviceModel = model,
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
        _references.Clear(); _references.AddRange(p.References); RefreshFiles();
        _scannerFileDetails.IsVisible = false;
        _scannerFileDetails.IsExpanded = false;
        _scannerFileSummary.Text = null;
        if (saved) Report(Loc.T("参考配置已载入，尚未进行设备校准。编辑后请保存。"));
    }
    private void Reload(string? selectedId = null)
    {
        _profiles = _store.LoadAll();
        _refreshingProfiles = true;
        try
        {
            _saved.ItemsSource = _profiles.Select(p => p.Name).ToArray();
            _saved.SelectedIndex = Array.FindIndex(_profiles, p => p.Id == selectedId);
        }
        finally { _refreshingProfiles = false; }
        if (_store.LoadErrors.Length > 0) Report(Loc.T("以下配置无法载入：") + "\n" + string.Join("\n", _store.LoadErrors));
    }
    private Button Resource(string label, string url) => Action(label, () =>
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        return Task.CompletedTask;
    });
    private void RefreshFiles()
    {
        _files.ItemsSource = _references.Select(r => $"{((string[])_role.ItemsSource!)[(int)r.Role]} · {Path.GetFileName(r.Path)}").ToArray();
        ShowCameraReference(_darkFile, CalibrationReferenceRole.Dark);
        ShowCameraReference(_openFile, CalibrationReferenceRole.OpenGate);
    }

    private void ShowCameraReference(TextBlock label, CalibrationReferenceRole role)
    {
        var references = _references.Where(r => r.Role == role).ToArray();
        label.Text = references.Length switch
        {
            0 => Loc.T("尚未选择文件"),
            1 => Path.GetFileName(references[0].Path),
            _ => Loc.F($"已登记 {references.Length} 个文件，重新选择可替换为单个参考。"),
        };
        ToolTip.SetTip(label, references.Length == 1 ? references[0].Path : null);
    }

    private void UpdateWorkflow()
    {
        bool camera = _camera.IsChecked == true;
        _cameraWorkflow.IsVisible = _cameraFields.IsVisible = camera;
        _scannerWorkflow.IsVisible = _scannerFields.IsVisible = !camera;
    }
    private void UpdateMeasurementNote()
    {
        _measurementNote.Text = Loc.T(_measurement.SelectedIndex == 0
            ? "dark/open 可建立适用条件下的设备通道相对透射率，仍包含光源和传感器光谱加权。"
            : "需明确参考通道或密度标准、测量来源及归一化尺度；选择目标不会自动获得该测量能力。")
            + "\n" + Loc.T(_inputState.SelectedIndex == 1
                ? "原始采样需明确黑电平所有权；不能重复扣黑。"
                : _inputState.SelectedIndex == 2
                    ? "线性设备通道可能已经扣黑或缩放，需按其处理记录建立匹配参考。"
                    : "处理未知或已经颜色转换的数据，需先核查来源；不能直接按原始 dark/open 公式处理。");
    }
    private Task New()
    {
        _saved.SelectedIndex = -1;
        Load(new DeviceCalibrationProfile { Kind = _scanner.IsChecked == true ? CalibrationDeviceKind.Scanner : CalibrationDeviceKind.CameraCopy });
        SelectCategory(0);
        Report(Loc.T("新配置尚未保存。"));
        return Task.CompletedTask;
    }

    private async Task ChooseCameraReference(CalibrationReferenceRole role)
    {
        string title = role == CalibrationReferenceRole.Dark ? "选择暗场 RAW…" : "选择无片场 RAW…";
        var files = await StorageProvider.OpenFilePickerAsync(new() { Title = Loc.T(title) });
        if (files.Count == 0) return;
        string path = files[0].TryGetLocalPath() ?? throw new IOException(Loc.T("请选择本地文件。"));
        Report(Loc.T("正在读取参考文件…"));
        var reference = await Task.Run(() => DeviceCalibrationStore.Register(role, path));
        _references.RemoveAll(r => r.Role == role);
        _references.Add(reference);
        RefreshFiles();
        Report(Loc.T("已登记参考 · 请保存配置，尚未验证测量内容。"));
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
        _references.AddRange(pending); RefreshFiles();
        if (pending.Count > 0) Report(Loc.T("已登记参考 · 请保存配置，尚未验证测量内容。"));
    }
    private Task Save()
    {
        var p = ValidatedSnapshot();
        _store.Save(p);
        _name.Text = p.Name;
        Reload(p.Id);
        Report(Loc.T("已保存配置 · 尚未执行设备校正。")
            + (_store.LoadErrors.Length == 0 ? "" : "\n" + string.Join("\n", _store.LoadErrors))); return Task.CompletedTask;
    }
    private async Task Check()
    {
        var p = ValidatedSnapshot();
        var issues = await Task.Run(() => DeviceCalibrationStore.CheckReferences(p));
        Report(p.References.Length == 0 ? Loc.T("尚未添加参考文件。")
            : issues.Length == 0 ? Loc.T("摘要校验一致 · 仅核验文件，未验证色彩或设备适用性。")
            : Loc.T("以下参考缺失、已改变或无法读取：") + "\n" + string.Join("\n", issues));
    }
    private async Task MeasureCameraSample()
    {
        var p = ValidatedSnapshot();
        if (p.Kind != CalibrationDeviceKind.CameraCopy
            || p.InputState is not (CaptureSignalState.Unknown or CaptureSignalState.RawSensorSamples)
            || p.MeasurementTarget != CaptureMeasurementTarget.DeviceRelativeTransmission)
        {
            SelectCategory(2);
            throw new InvalidOperationException(Loc.T("本次测量仅支持相机原始 Bayer 采样与设备通道相对透射率目标。"));
        }
        var darks = p.References.Where(r => r.Role == CalibrationReferenceRole.Dark).ToArray();
        var opens = p.References.Where(r => r.Role == CalibrationReferenceRole.OpenGate).ToArray();
        if (darks.Length != 1 || opens.Length != 1)
        {
            SelectCategory(3);
            throw new InvalidOperationException(Loc.T("请登记一张暗场和一张无片场；多帧合成尚未支持。"));
        }
        var files = await StorageProvider.OpenFilePickerAsync(new() { Title = Loc.T("选择同条件相机 RAW 样本"), AllowMultiple = false });
        if (files.Count == 0) return;
        string path = files[0].TryGetLocalPath() ?? throw new IOException(Loc.T("请选择本地文件。"));
        Report(Loc.T("正在读取原始采样并测量透射率…"));
        var summary = await Task.Run(() =>
        {
            var pair = p with { References = [darks[0], opens[0]] };
            if (DeviceCalibrationStore.CheckReferences(pair).Length > 0)
                throw new IOException(Loc.T("暗场或无片场已改变，请重新登记参考。"));
            var sample = CameraCaptureCalibration.ReadRaw(path, p.Id);
            // Budget covers retained CFA arrays, transmission/flags and transient native unpack buffers.
            if (PhysicalMemory.TryGetAvailableBytes(out long free) && free < sample.Samples.LongLength * 16 + (256L << 20))
                throw new InvalidOperationException(Loc.T("当前可用内存不足以测量整幅原始采样。"));
            var dark = CameraCaptureCalibration.ReadRaw(darks[0].Path, p.Id);
            var open = CameraCaptureCalibration.ReadRaw(opens[0].Path, p.Id);
            var result = CameraCaptureCalibration.Measure(sample, dark, open);
            if (DeviceCalibrationStore.CheckReferences(pair).Length > 0)
                throw new IOException(Loc.T("暗场或无片场已改变，请重新登记参考。"));
            return (result.Metadata.Width, result.Metadata.Height, result.UsableSamples,
                Total: result.Transmission.LongLength,
                Above: result.Issues.LongCount(i => i.HasFlag(CaptureSampleIssue.AboveOpenReference)));
        });
        _inputState.SelectedIndex = (int)CaptureSignalState.RawSensorSamples;
        Report(Loc.T("已执行样本测量（仅试算，未应用至胶卷）") + "\n" + Loc.F($"测量完成：{summary.Width}×{summary.Height} 个 CFA 采样，可计算 {summary.UsableSamples}/{summary.Total}，高于无片参考 {summary.Above}。未应用到胶卷，也未改变原片。"));
    }
    private async Task Import()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new() { Title = Loc.T("导入设备参考配置"), AllowMultiple = false });
        if (files.Count == 0) return;
        var p = DeviceCalibrationStore.Read(files[0].TryGetLocalPath() ?? throw new IOException(Loc.T("请选择本地文件。")));
        Load(p with { Id = Guid.NewGuid().ToString("N") });
        _saved.SelectedIndex = -1;
        Report(Loc.T("配置已导入为新草稿，请核验外部参考并保存。"));
    }
    private async Task Export()
    {
        var p = ValidatedSnapshot();
        var file = await StorageProvider.SaveFilePickerAsync(new() { Title = Loc.T("导出配置（不含参考文件）"), SuggestedFileName = "device-calibration.json", DefaultExtension = "json" });
        if (file is null) return;
        DeviceCalibrationStore.Export(p, file.TryGetLocalPath() ?? throw new IOException(Loc.T("请选择本地文件。")));
        Report(Loc.T("已导出配置，包含参考的本机完整路径；分享时需另行携带参考文件。"));
    }
}
