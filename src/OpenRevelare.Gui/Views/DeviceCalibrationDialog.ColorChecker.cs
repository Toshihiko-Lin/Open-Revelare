using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Interop;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using Role = OpenRevelare.Core.CalibrationReferenceRole;

namespace OpenRevelare.Gui.Views;

internal sealed partial class DeviceCalibrationDialog
{
    internal static FilmSystemProfileStore SystemStore() => new(Path.Combine(Settings.DataDir, "film-system-profiles"));
    private readonly FilmSystemProfileStore _systemStore = SystemStore();
    private readonly ListBox _systemProfiles = new() { Name = "SystemProfileListBox", Margin = new Thickness(0, 8) };
    private readonly StackPanel _chartEditor = new() { Name = "ColorCheckerEditor", Spacing = 6, VerticalAlignment = VerticalAlignment.Top };
    private readonly ColorCheckerCornerCanvas _trainingCanvas = new() { Name = "TrainingCorners", Height = 280 };
    private readonly ColorCheckerCornerCanvas _validationCanvas = new() { Name = "ValidationCorners", Height = 280 };
    private readonly StackPanel _alignment = new() { Spacing = 4 }, _report = new() { Spacing = 8 };
    private readonly Grid _stageTools = new(), _solveBar = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
    private readonly UniformGrid _steps = new() { Name = "ColorCheckerStepBar", Columns = 3, Rows = 1 };
    private readonly ToggleButton _trainingTab = Segment("ChartTabTraining", "训练图"),
        _validationTab = Segment("ChartTabValidation", "验证图");
    private readonly TextBlock _emptyChart = Note();
    private Control _saveStep = null!;
    private ColorCheckerCornerCanvas ActiveCanvas => _validationTab.IsChecked == true ? _validationCanvas : _trainingCanvas;
    private readonly TextBlock _trainingFile = Note(), _validationFile = Note(), _validationSummary = Note();
    private readonly UniformGrid _swatches = new() { Name = "ColorCheckerSwatches", Rows = 4, Columns = 6 };
    private readonly ComboBox _baseDevice = new() { Name = "BaseDeviceProfile" }, _process = new(),
        _degree = new() { Name = "SystemCalibrationDegree", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _stock = new() { Name = "FilmStock" }, _chartLight = new(),
        _chartName = new() { Name = "SystemProfileName" }, _chartNotes = new();
    private FilmSystemProfile? _solved;
    private CalibrationReference? _training, _validation;
    private bool _chartActive, _solutionStale;
    private string? _missingBaseDeviceId;
    private readonly TextBlock _chartStaleNotice = Warning("ColorCheckerStaleNotice", "WarnBrush");
    private readonly TextBlock _missingBaseDeviceWarning = Warning("MissingBaseDeviceWarning", "ErrorBrush");
    private Button _resetTraining = null!, _rotateTraining = null!, _resetValidation = null!,
        _rotateValidation = null!, _removeValidation = null!;

    private static TextBlock Warning(string name, string brush)
    {
        var text = new TextBlock { Name = name, Classes = { "dialogNote" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        text.Bind(TextBlock.ForegroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(brush));
        return text;
    }

    private static ToggleButton Segment(string name, string title) => new()
    {
        Name = name, Content = Loc.T(title), Classes = { "scopePill" }, FontSize = 12,
        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
        Padding = new Thickness(6, 0), Margin = new Thickness(1, 0), MinHeight = 30,
    };

    private void ShowStep(int step)
    {
        for (int i = 0; i < _steps.Children.Count; i++)
            ((ToggleButton)_steps.Children[i]).IsChecked = i + 1 == step;
        _alignment.IsVisible = step == 1;
        _report.IsVisible = step == 2;
        _saveStep.IsVisible = step == 3;
        _solveBar.IsVisible = step != 3;
        _scroll.Offset = default;
    }

    private void ShowChart(bool validation)
    {
        _trainingTab.IsChecked = !validation;
        _trainingCanvas.IsVisible = _stageTools.Children[0].IsVisible = _trainingFile.IsVisible = !validation;
        _validationTab.IsChecked = validation;
        _validationCanvas.IsVisible = _stageTools.Children[1].IsVisible = _validationFile.IsVisible = validation;
        _emptyChart.Text = validation ? Loc.T("可选 · 载入同条件下的第二张色卡负片") : Loc.T("载入训练负片，将金色 A1 对准色卡左上角");
        UpdateChartControls();
    }

    private void UpdateChartControls()
    {
        _emptyChart.IsVisible = !ActiveCanvas.HasImage;
        _resetTraining.IsEnabled = _rotateTraining.IsEnabled = !_busy && _trainingCanvas.HasImage;
        _resetValidation.IsEnabled = _rotateValidation.IsEnabled = !_busy && _validationCanvas.HasImage;
        _removeValidation.IsEnabled = !_busy && (_validation != null || _validationCanvas.HasImage);
    }

    public FilmSystemProfile? SelectedFilmSystemProfile { get; private set; }

    private void BuildColorChecker(bool select, bool apply)
    {
        _systemProfiles.ItemTemplate = new FuncDataTemplate<FilmSystemProfile>((p, _) => p == null ? null :
            new StackPanel { MaxWidth = 190, Children =
            {
                new TextBlock { Text = p.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.SemiBold },
                Note(Loc.F($"{p.Process} · 验证 ΔE₀₀ {p.Validation.ValidationMeanDeltaE00:F2}")),
            } });
        _systemProfiles.SelectionChanged += async (_, _) =>
        {
            UpdateDelete();
            if (_refreshingProfiles || _systemProfiles.SelectedItem is not FilmSystemProfile next) return;
            if (_isDirty)
            {
                SelectChart(_chartActive ? _id : null);
                if (!await ConfirmDraft()) return;
            }
            LoadChart(next);
        };
        SetOptions(_process, "C-41", "ECN-2", "E-6", Loc.T("其他"));
        SetOptions(_degree, Loc.T("仅等效输入基色（推荐 · 6 参数）"), Loc.T("等效输入基色 + 中性保持密度矩阵（10 参数）"));
        _degree.SelectionChanged += (_, _) => InvalidateChart();
        _baseDevice.SelectionChanged += (_, _) =>
        {
            if (_loading || _refreshingProfiles) return;
            _selectedBaseDeviceId = MissingBaseSelected ? _missingBaseDeviceId
                : _baseDevice.SelectedIndex > 0 ? _profiles[_baseDevice.SelectedIndex - 1].Id : null;
            _missingBaseDeviceWarning.IsVisible = MissingBaseSelected;
            InvalidateChart();
        };
        _process.SelectionChanged += (_, _) => ChartEdited();
        foreach (var field in new[] { _stock, _chartName, _chartNotes, _chartLight })
            field.PropertyChanged += (_, e) =>
            {
                if (e.Property != TextBox.TextProperty) return;
                _chartName.Watermark = DefaultChartName();
                ChartEdited();
            };

        WrapPanel Tools(bool validation, ColorCheckerCornerCanvas canvas, TextBlock file)
        {
            canvas.Changed += InvalidateChart;
            Avalonia.Automation.AutomationProperties.SetName(canvas, Loc.T(validation ? "验证图" : "训练图"));
            file.TextTrimming = TextTrimming.CharacterEllipsis;
            file.TextWrapping = TextWrapping.NoWrap;
            file.VerticalAlignment = VerticalAlignment.Center;
            var controls = new WrapPanel();
            void Add(Button button)
            {
                button.Margin = new Thickness(0, 0, 4, 0);
                button.Padding = new Thickness(7, 0);
                button.MinHeight = 28;
                button.FontSize = 12;
                controls.Children.Add(button);
            }
            Add(Action("载入…",
                () => PickChart(validation), validation ? "PickValidationChart" : "PickTrainingChart"));
            var reset = Action("重置四角", () => { canvas.ResetCorners(); return Task.CompletedTask; },
                validation ? "ResetValidationCornersButton" : "ResetTrainingCornersButton");
            var rotate = Action("旋转色卡方向", () => { canvas.Rotate(); return Task.CompletedTask; },
                validation ? "RotateValidationCornersButton" : "RotateTrainingCornersButton");
            Add(reset);
            Add(rotate);
            if (validation)
            {
                (_resetValidation, _rotateValidation) = (reset, rotate);
                Add(_removeValidation = Action("移除验证图", () =>
                {
                    if (_validation != null || canvas.HasImage)
                    {
                        _validation = null;
                        file.Text = "";
                        canvas.SetImage(null);
                        InvalidateChart();
                        UpdateChartControls();
                    }
                    return Task.CompletedTask;
                }, "RemoveValidationChartButton"));
            }
            else (_resetTraining, _rotateTraining) = (reset, rotate);
            return controls;
        }

        void Step(int number, string label)
        {
            var tab = Segment($"ColorCheckerStep{number}Btn", label);
            tab.Click += (_, _) => ShowStep(number);
            _steps.Children.Add(tab);
        }
        Step(1, "① 素材与角点定位");
        Step(2, "② 验证与 24 色块");
        Step(3, "③ 命名与保存");
        _trainingTab.Click += (_, _) => ShowChart(false);
        _validationTab.Click += (_, _) => ShowChart(true);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Children = { _trainingTab, _validationTab } };
        DockPanel.SetDock(tabs, Dock.Left);
        var zoom = new StackPanel { Orientation = Orientation.Horizontal };
        void ZoomButton(string label, double factor)
        {
            var button = new Button { Content = label, Classes = { "quiet" }, FontSize = 12 };
            button.Click += (_, _) =>
            {
                if (factor == 0) ActiveCanvas.ResetView();
                else ActiveCanvas.SetPixelZoom(factor);
            };
            zoom.Children.Add(button);
        }
        ZoomButton(Loc.T("适合"), 0);
        ZoomButton("100%", 1);
        ZoomButton("200%", 2);
        DockPanel.SetDock(zoom, Dock.Right);
        var files = new Grid { Margin = new Thickness(8, 0), Children = { _trainingFile, _validationFile } };
        _stageTools.Children.Add(Tools(false, _trainingCanvas, _trainingFile));
        _stageTools.Children.Add(Tools(true, _validationCanvas, _validationFile));
        _emptyChart.HorizontalAlignment = HorizontalAlignment.Center;
        _emptyChart.VerticalAlignment = VerticalAlignment.Center;
        _emptyChart.IsHitTestVisible = false;
        _emptyChart.Foreground = Brushes.LightGray;
        var stage = new Grid { Name = "ColorCheckerCanvasStage", Background = Brushes.Black,
            Children = { _trainingCanvas, _validationCanvas, _emptyChart } };
        SizeChanged += (_, e) =>
            _trainingCanvas.Height = _validationCanvas.Height = Math.Clamp(e.NewSize.Height - 400, 150, 280);
        _alignment.Children.Add(Row("采集设备配置", _baseDevice));
        _alignment.Children.Add(new DockPanel { Children = { tabs, zoom, files } });
        _alignment.Children.Add(_stageTools);
        _alignment.Children.Add(stage);
        _alignment.Children.Add(Note("Tab / 1–4 选角 · 点击定位 · 方向键微调 · Shift 加速 · R 旋转 · 右键平移 · Esc 取消"));
        var solve = Action("运行色卡求解与验证", SolveChart, "SolveColorCheckerButton");
        solve.Classes.Add("primary");
        solve.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(solve, 1);
        _solveBar.Children.Add(_degree);
        _solveBar.Children.Add(solve);
        _validationSummary.Name = "ColorCheckerValidation";
        _report.Children.Add(_validationSummary);
        _report.Children.Add(_swatches);
        _report.Children.Add(Note("左侧为目标，右侧为校准预测（sRGB 预览）。仅适用于相同设备、光源、胶片和冲洗条件。切换后请重新测量本卷片基和端点。"));
        _chartName.Watermark = DefaultChartName();
        var save = Action("保存系统色卡", () => { SaveChart(); return Task.CompletedTask; }, "SaveFilmSystemProfileButton");
        var use = Action(apply ? "保存并应用到当前卷" : "保存并选用系统色卡", () =>
        {
            SaveChart();
            SelectedFilmSystemProfile = _solved;
            Close();
            return Task.CompletedTask;
        }, "SaveAndSelectFilmSystemButton");
        use.IsVisible = select || apply;
        (use.IsVisible ? use : save).Classes.Add("primary");
        _saveStep = PreferenceCard("步骤 3 · 命名与保存", Row("胶片型号", _stock), Row("冲洗工艺", _process),
            Row("光源与工作模式（可选）", _chartLight), Row("配置名称", _chartName),
            Row("备注（可选）", _chartNotes), DialogLayout.Actions(save, use));
        _chartEditor.Children.Add(_steps);
        _chartEditor.Children.Add(_missingBaseDeviceWarning);
        _chartEditor.Children.Add(_chartStaleNotice);
        _chartEditor.Children.Add(new Grid { Children = { _alignment, _report, _saveStep } });
        _chartEditor.Children.Add(_solveBar);
    }

    private void ReloadChartLibrary()
    {
        _systemProfiles.ItemsSource = _systemStore.LoadAll();
        SelectBaseDevice(_chartActive ? _selectedBaseDeviceId : null);
    }

    private string? _selectedBaseDeviceId;
    private bool MissingBaseSelected => _missingBaseDeviceId != null && _baseDevice.SelectedIndex > _profiles.Length;

    private static string ShortDeviceId(string id) => id[..Math.Min(8, id.Length)];

    private void SyncBaseDeviceItems(string? missingDeviceId)
    {
        List<string> items = [Loc.T("不使用设备校准配置"), .. _profiles.Select(p => p.Name)];
        if (!string.IsNullOrWhiteSpace(missingDeviceId))
            items.Add(Loc.F($"[缺失] 原设备配置 ({ShortDeviceId(missingDeviceId)})"));
        _baseDevice.ItemsSource = items;
    }

    private void SelectBaseDevice(string? id)
    {
        _selectedBaseDeviceId = string.IsNullOrWhiteSpace(id) ? null : id;
        int index = Array.FindIndex(_profiles, device => device.Id == _selectedBaseDeviceId);
        _missingBaseDeviceId = index < 0 ? _selectedBaseDeviceId : null;
        SyncBaseDeviceItems(_missingBaseDeviceId);
        _baseDevice.SelectedIndex = _missingBaseDeviceId != null ? _profiles.Length + 1 : index + 1;
        _missingBaseDeviceWarning.Text = Loc.T("原采集设备配置已缺失或被删除。请恢复原配置，或重新选择采集设备后再求解。");
        _missingBaseDeviceWarning.IsVisible = MissingBaseSelected;
    }

    private void SelectChart(string? id)
    {
        _refreshingProfiles = true;
        try { _systemProfiles.SelectedItem = _systemProfiles.Items.OfType<FilmSystemProfile>().FirstOrDefault(p => p.Id == id); }
        finally { _refreshingProfiles = false; }
        UpdateDelete();
    }

    private void LoadChart(FilmSystemProfile? p, bool draft = false)
    {
        _loading = true;
        try
        {
            _chartActive = true;
            _saved.SelectedIndex = -1;
            _id = p?.Id ?? Guid.NewGuid().ToString("N");
            SelectChart(_id);
            _training = _validation = null;
            _trainingCanvas.SetImage(null);
            _validationCanvas.SetImage(null);
            _trainingFile.Text = p?.Sources.FirstOrDefault(s => s.Role == Role.TargetImage)?.Path;
            _validationFile.Text = p?.Sources.FirstOrDefault(s => s.Role == Role.ValidationImage)?.Path;
            _stock.Text = p?.FilmStock ?? "";
            _chartName.Text = p?.Name ?? "";
            _chartLight.Text = p?.LightSource ?? "";
            _chartNotes.Text = p?.Notes ?? "";
            SelectBaseDevice(p?.BaseDeviceProfileId);
            _process.SelectedIndex = p?.Process switch { null or "C-41" => 0, "ECN-2" => 1, "E-6" => 2, _ => 3 };
            _degree.SelectedIndex = (int)(p?.Degree ?? SystemCalibrationDegree.PrimariesOnly);
            _measurementMetrics = null;
            _isDirty = draft;
            _solved = p;
            _solutionStale = _chartStaleNotice.IsVisible = false;
            DisplayValidation();
            ShowChart(false);
            ShowStep(p == null ? 1 : 2);
            UpdateWorkflow();
            Report(p == null ? Loc.T("新配置尚未保存。") : Loc.T("已载入验证报告。重新求解时请重新载入色卡并定位。"));
        }
        finally { _loading = false; }
    }

    private void ChartEdited()
    {
        if (_chartActive && !_loading && !_closed) _isDirty = true;
    }

    private void InvalidateChart()
    {
        if (!_chartActive || _loading || _closed || _refreshingProfiles) return;
        _solutionStale = true;
        ChartEdited();
        _chartStaleNotice.Text = Loc.T("参数或色卡已更改，当前仍显示上次求解报告；请重新运行色卡求解与验证后再保存。");
        _chartStaleNotice.IsVisible = _solved != null;
        UpdateWorkflow();
        Report(Loc.T("参数或色卡已更改，请重新运行色卡求解与验证。"));
    }

    private async Task PickChart(bool validation)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new() { Title = Loc.T("选择色卡负片（RAW / TIFF）") });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) await LoadChartImage(path, validation);
    }

    internal async Task LoadChartImage(string path, bool validation)
    {
        var (reference, preview) = await Task.Run(() =>
        {
            if (!RawDecode.IsRawExtension(path) && Path.GetExtension(path).ToLowerInvariant() is not (".tif" or ".tiff"))
                throw new InvalidOperationException(Loc.T("请选择 RAW 或 TIFF 色卡负片。"));
            var source = DeviceCalibrationStore.Register(validation ? Role.ValidationImage : Role.TargetImage, path);
            using var engine = new LittleCmsEngine();
            var pixels = ImageIo.LoadWorkingPreview(path, 1200, ColorPipelineVersion.DiV3, engine,
                TiffInputAssumption.Unspecified).Preview.Pixels;
            var copy = new ImageBuffer(pixels.Width, pixels.Height, (float[])pixels.Data.Clone());
            OutputRender.Encode(copy.Data, ColorSpaces.Srgb);
            return (source, copy);
        });
        if (_closed) return;
        if ((validation ? _training : _validation) is { } other && SameScan(reference, other))
            throw new InvalidOperationException(Loc.T("独立验证需要不同的第二张色卡负片。"));
        var bitmap = BitmapConvert.ToBitmap(preview);
        if (validation) _validation = reference; else _training = reference;
        (validation ? _validationFile : _trainingFile).Text = Path.GetFileName(path);
        (validation ? _validationCanvas : _trainingCanvas).SetImage(bitmap);
        ShowChart(validation);
        ShowStep(1);
    }

    private async Task SolveChart()
    {
        if (MissingBaseSelected)
            throw new InvalidOperationException(Loc.T("原采集设备配置已缺失，请先恢复或重新选择采集设备。"));
        var training = _training ?? throw new InvalidOperationException(Loc.T("请先载入训练负片。"));
        var validation = _validation;
        var device = _baseDevice.SelectedIndex > 0 ? _profiles[_baseDevice.SelectedIndex - 1] : null;
        var degree = (SystemCalibrationDegree)_degree.SelectedIndex;
        var corners = _trainingCanvas.Corners;
        var validationCorners = _validationCanvas.Corners;
        Report(Loc.T("正在提取色块并验证…"));
        var result = await Task.Run(() => SolveSources(training, validation, corners, validationCorners, device, degree));
        if (_closed) return;
        _solved = result with { Id = _id };
        _solutionStale = _chartStaleNotice.IsVisible = false;
        _isDirty = true;
        DisplayValidation();
        UpdateWorkflow();
        ShowStep(2);
        Report(Loc.T("色卡验证完成，请检查色差后保存。"));
    }

    private static FilmSystemProfile SolveSources(CalibrationReference training, CalibrationReference? validation,
        (double X, double Y)[] corners, (double X, double Y)[] validationCorners,
        DeviceCalibrationProfile? device, SystemCalibrationDegree degree)
    {
        using var engine = new LittleCmsEngine();
        const ColorPipelineVersion version = ColorPipelineVersion.DiV3;
        CalibrationReference[] sources = validation == null ? [training] : [training, validation];
        if (DeviceCalibrationStore.CheckReferences(sources).Length > 0)
            throw new IOException(Loc.T("色卡文件已更改，请重新载入。"));
        var mode = ImportDialog.DeviceMode(device);
        var paths = sources.Select(s => s.Path).ToArray();
        CaptureWorkflowRun? run = null;
        try
        {
            if (device != null)
            {
                run = CaptureWorkflow.Prepare(device, mode, paths, Path.GetTempPath(), engine);
                paths = run.Sources.Select(s => s.WorkingPath).ToArray();
            }
            var assumption = mode is CaptureWorkflowMode.CameraTransmission or CaptureWorkflowMode.ScannerInputIcc
                ? TiffInputAssumption.Linear : TiffInputAssumption.Unspecified;
            ImageBuffer? flat = null;
            if (mode is CaptureWorkflowMode.CameraRgbLight or CaptureWorkflowMode.CameraFlatField &&
                device!.References.SingleOrDefault(r => r.Role == Role.FlatField) is { } lcc)
                flat = MainViewModel.DecodeLccField(lcc.Path, version, assumption, true, run, engine);
            // Corners are in source coordinates. Reuse the roll's photometric sampling
            // path before fitting the input transform and (optional) Path A decoupling.
            ImageBuffer Correct(ImageBuffer image, string path)
            {
                var optics = new FrameParams { LccFlatField = flat };
                var lens = LensDetectionCache.Get(path);
                AutoLensCorrection.Select(lens.Embedded, lens.Lensfun).Apply(optics, flat != null);
                return MainViewModel.Stage1Source(image, optics);
            }
            double[,]? dm = null, cm = null;
            if (mode == CaptureWorkflowMode.CameraRgbLight)
            {
                var means = RgbRoles.Select(role => ImageIo.RoiMeanFull(device!.References.Single(r => r.Role == role).Path,
                    version, engine, assumption)).ToArray();
                if (flat != null)
                {
                    var center = DecoupleCalibration.RoiMean(flat);
                    foreach (var mean in means)
                        for (int c = 0; c < 3; c++) mean[c] /= Math.Max(center[c], 1e-6);
                }
                dm = DecoupleCalibration.DecoupleMatrixFromRoiMeans(means[0], means[1], means[2]);
                var pre = ImageIo.LoadWorkingPreview(paths[0], 720, version, engine, assumption).Preview.Pixels;
                pre = Correct(pre, paths[0]);
                var post = new ImageBuffer(pre.Width, pre.Height, (float[])pre.Data.Clone());
                Decouple.Apply(post.Data, dm, DecoupleMode.Linear);
                var pair = MainViewModel.PairedSamples(pre, post, 200_000);
                cm = DecoupleCalibration.ChromaAxisCompensationMatrixFromEstimates(
                    [DecoupleCalibration.ChromaAxisAmplificationDetailed(pair.Pre, pair.Post)]);
            }
            double[][] Sample(string path, (double X, double Y)[] quad)
            {
                var image = ImageIo.LoadWorking(path, version, engine, assumption).Pixels;
                return ColorChecker24.ExtractPatches(Correct(image, path), quad);
            }
            var result = FilmSystemSolver.Solve(Sample(paths[0], corners), degree,
                validation == null ? null : Sample(paths[1], validationCorners), dm, cm);
            if (DeviceCalibrationStore.CheckReferences(sources).Length > 0)
                throw new IOException(Loc.T("色卡文件已更改，请重新载入。"));
            return result with
            {
                Sources = sources, BaseDeviceProfileId = device?.Id, BaseWorkflowMode = device == null ? null : mode,
                BaseDeviceProfileSha256 = device == null ? null : FilmSystemProfile.DeviceDigest(device),
            };
        }
        finally { CaptureWorkflow.CleanupRun(run); }
    }

    private void DisplayValidation()
    {
        _swatches.Children.Clear();
        _validationSummary.Text = Loc.T("请先在第一步载入训练图并定位四角，再运行求解。");
        if (_solved?.Validation is not { } v) return;
        bool holdout = v.Mode == SystemValidationMode.InternalStratifiedHoldout;
        _validationSummary.Text = (holdout ? Loc.T("单张留出交叉验证 · 18 训练 / 6 留出（*）") : Loc.T("独立第二张色卡验证"))
            + "\n" + Loc.F($"基线平均 ΔE₀₀ {v.BaselineMeanDeltaE00:F2} → 验证平均 {v.ValidationMeanDeltaE00:F2} · 训练 {v.TrainMeanDeltaE00:F2}")
            + "\n" + Loc.F($"最大误差 {v.ValidationMaxDeltaE00:F2} · 灰阶 {v.NeutralRampMeanDeltaE00:F2} · 矩阵条件数 {v.MatrixConditionNumber:F2} · 色域混合 {v.GamutBlendTriggerFraction:P1}");
        static Border Swatch(double[] rgb, int column)
        {
            float[] data = [(float)rgb[0], (float)rgb[1], (float)rgb[2]];
            OutputRender.Convert(data, ColorPipeline.Working, ColorSpaces.Srgb);
            OutputRender.Encode(data, ColorSpaces.Srgb);
            byte Code(int i) => (byte)Math.Round(Math.Clamp(data[i], 0, 1) * 255);
            var tile = new Border { Height = 32, Background = new SolidColorBrush(Color.FromRgb(Code(0), Code(1), Code(2))) };
            Grid.SetColumn(tile, column);
            return tile;
        }
        for (int i = 0; i < 24; i++)
        {
            var target = ColorChecker24.Patches[i];
            string star = holdout && FilmSystemSolver.HoldoutIndices.Contains(i) ? "*" : "";
            _swatches.Children.Add(new StackPanel { Margin = new Thickness(2), Children =
            {
                new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Children =
                    { Swatch(target.AcesCg, 0), Swatch(v.PredictedAcesCg[i], 1) } },
                new TextBlock { Text = $"{target.Id}{star} ΔE {v.PatchDeltaE00[i]:F1}", FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center },
            } });
        }
    }

    private string DefaultChartName() => string.IsNullOrWhiteSpace(_stock.Text) ? "ColorChecker 24" : $"{_stock.Text.Trim()} · ColorChecker";

    private FilmSystemProfile ChartSnapshot()
    {
        if (_solved == null || _solutionStale) throw new InvalidOperationException(Loc.T("请运行色卡求解与验证。"));
        var p = _solved;
        return p with
        {
            Name = string.IsNullOrWhiteSpace(_chartName.Text) ? DefaultChartName() : _chartName.Text.Trim(),
            FilmStock = _stock.Text?.Trim() ?? "", Process = _process.SelectedIndex == 3 ? "Other" : (string)_process.SelectedItem!,
            LightSource = _chartLight.Text ?? "", Notes = _chartNotes.Text ?? "",
        };
    }

    private void SaveChart()
    {
        var profile = ChartSnapshot();
        _systemStore.Save(profile);
        _solved = profile;
        _chartName.Text = profile.Name;
        _refreshingProfiles = true;
        try { _systemProfiles.ItemsSource = _systemStore.LoadAll(); }
        finally { _refreshingProfiles = false; }
        SelectChart(profile.Id);
        _isDirty = false;
        Report(Loc.T("已保存系统色卡配置。"));
    }
}
