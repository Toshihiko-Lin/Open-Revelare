using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using Goal = OpenRevelare.Core.DeviceCalibrationCapability;
using Role = OpenRevelare.Core.CalibrationReferenceRole;

namespace OpenRevelare.Gui.Views;

internal sealed partial class DeviceCalibrationDialog
{
    private static string TagFor(Goal goal) => goal switch
    {
        Goal.CameraDarkOpen => Loc.T("暗场·无片场"),
        Goal.CameraRgbLight => Loc.T("RGB 灯板"),
        Goal.CameraFlatField => Loc.T("LCC 平场"),
        Goal.ScannerInputIcc => Loc.T("扫描 ICC"),
        Goal.ScannerMeasuredDensity => Loc.T("密度验机"),
        _ => Loc.T("仅记录"),
    };

    private Control BuildLibrary()
    {
        var create = Action("+ 新建校准…", New, "NewProfileButton");
        create.Classes.Add("primary");
        create.HorizontalAlignment = HorizontalAlignment.Stretch;
        var header = new StackPanel { Spacing = 8, Children = { CategoryTitle("配置库"), create, _libraryWarning } };
        DockPanel.SetDock(header, Dock.Top);
        var utilities = new UniformGrid { Columns = 2, Rows = 2 };
        foreach (var button in new[] { Action("导入…", Import), _export, _duplicate, _delete })
        {
            button.Margin = new Thickness(2);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            utilities.Children.Add(button);
        }
        DockPanel.SetDock(utilities, Dock.Bottom);
        _saved.Margin = new Thickness(0, 10);
        _saved.ItemTemplate = new FuncDataTemplate<DeviceCalibrationProfile>((p, _) => p is null ? null : new StackPanel
        {
            Spacing = 2, MaxWidth = 190, Children =
            {
                new TextBlock { Text = p.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = TagFor(p.EffectiveCapability()) + " · " + p.DeviceModel,
                    Classes = { "dialogNote" }, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        });
        var library = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,*"), Margin = new Thickness(0, 8) };
        void Section(int row, string title, ListBox list)
        {
            var label = CategoryTitle(title);
            Grid.SetRow(label, row);
            Grid.SetRow(list, row + 1);
            library.Children.Add(label);
            library.Children.Add(list);
        }
        Section(0, "采集设备配置", _saved);
        Section(2, "系统色卡配置", _systemProfiles);
        return new DockPanel { Children = { header, utilities, library } };
    }

    private Task StartGoal(Goal goal)
    {
        bool scanner = goal is Goal.ScannerInputIcc or Goal.ScannerMeasuredDensity;
        bool density = goal == Goal.ScannerMeasuredDensity;
        Load(new()
        {
            Capability = goal,
            Kind = scanner ? CalibrationDeviceKind.Scanner : CalibrationDeviceKind.CameraCopy,
            InputState = density ? CaptureSignalState.LinearDeviceChannels
                : scanner || goal == Goal.RecordUpstream ? CaptureSignalState.Unknown : CaptureSignalState.RawSensorSamples,
            MeasurementTarget = density ? CaptureMeasurementTarget.StandardDensity : CaptureMeasurementTarget.DeviceRelativeTransmission,
            Scanner = density ? new() { Mode = ScannerAcquisitionMode.Transmission, Workflow = ScannerCalibrationWorkflow.MeasuredDensity } : new(),
        });
        Report(Loc.T("新配置尚未保存。"));
        return Task.CompletedTask;
    }

    private void BuildWizard(Control scannerFields)
    {
        void Card(Goal goal, string name, string title, string? hint = null)
        {
            _titles[goal] = Loc.T(title);
            var card = Action(title, () => StartGoal(goal), name);
            var lines = new StackPanel { Spacing = 3 };
            lines.Children.Add(new TextBlock { Text = Loc.T(title), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold });
            if (hint is not null) lines.Children.Add(Note(hint));
            card.Content = lines;
            card.Padding = new Thickness(14, hint is null ? 7 : 11);
            card.HorizontalAlignment = HorizontalAlignment.Stretch;
            card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            _picker.Children.Add(card);
        }

        _picker.Children.Add(CategoryTitle("新建校准：你希望解决什么问题？"));
        Card(Goal.CameraDarkOpen, "GoalCameraDarkOpen", "📷 相机翻拍 · 暗场与无片场", "扣除传感器背景，按无片场计算每个采样点的相对透射率。");
        Card(Goal.CameraRgbLight, "GoalCameraRgbLight", "🌈 相机翻拍 · RGB 分光灯板（Path A）", "用红、绿、蓝三张参考图校正负片翻拍的通道串扰。");
        Card(Goal.CameraFlatField, "GoalCameraFlatField", "⚪ 相机翻拍 · 白光 + LCC 平场", "用均匀白光参考图补偿暗角和照明不均。");
        Card(Goal.ScannerInputIcc, "GoalScannerIcc", "🖨️ 扫描仪 · 导入 ICC / IT8", "登记扫描仪色彩资料，确认是否需要在导入时转换颜色。");
        var chart = Action("🎨 系统色卡标定 · ColorChecker 24（设备+胶片）", () =>
        {
            LoadChart(null);
            return Task.CompletedTask;
        }, "GoalFilmSystemColorChecker");
        chart.HorizontalAlignment = HorizontalAlignment.Stretch;
        chart.Padding = new Thickness(14, 14);
        _picker.Children.Add(chart);
        _picker.Children.Add(DialogLayout.Divider());
        Card(Goal.ScannerMeasuredDensity, "GoalScannerDensity", "🧪 高级离线验机：扫描仪透射阶梯密度拟合");
        Card(Goal.RecordUpstream, "GoalRecordUpstream", "📝 仅记录硬件与上游校准流程");
        _picker.Children.Add(Action("采集拍摄与扫描指南…", () => new CalibrationCollectionGuide(true, allowSwitch: true).ShowDialog(this)));

        Control For(Control control, params Goal[] goals)
        {
            _sections.Add(control, goals);
            return control;
        }
        Control Reference(string label, Role role, params Goal[] goals)
        {
            var file = _fileLabels[role] = Note();
            file.TextTrimming = TextTrimming.CharacterEllipsis;
            file.TextWrapping = TextWrapping.NoWrap;
            var button = Action(label, () => ChooseCameraReference(role), "Pick" + role);
            return For(new StackPanel { Spacing = 2, Children = { button, file } }, goals);
        }

        var guide = Action("采集指南…", () => new CalibrationCollectionGuide(_camera.IsChecked == true).ShowDialog(this));
        DockPanel.SetDock(guide, Dock.Right);
        var badge = new Border { Classes = { "chip" }, Child = _badge, Margin = new Thickness(8, 0) };
        DockPanel.SetDock(badge, Dock.Right);
        _goalTitle.FontWeight = FontWeight.SemiBold;
        _goalTitle.FontSize = 16;
        _goalTitle.VerticalAlignment = VerticalAlignment.Center;
        _summary.Children.Add(new DockPanel { Children = { guide, badge, _goalTitle } });
        _summary.Children.Add(_status);
        _summary.Children.Add(_metrics);
        _scannerDetails.Header = Loc.T("扫描软件与驱动设置");
        _scannerDetails.Content = scannerFields;
        _editor.Children.Add(PreferenceCard("步骤 1 · 参考素材与设备识别",
            Reference("暗场 RAW（可多选，推荐 3–5 张合成降噪）", Role.Dark, Goal.CameraDarkOpen),
            Reference("无片场 RAW（可多选）", Role.OpenGate, Goal.CameraDarkOpen),
            For(Row("参考合成", _stack), Goal.CameraDarkOpen),
            For(_policy, Goal.CameraDarkOpen),
            For(Action("从文件夹自动识别 3 张 RGB RAW…", IdentifyRgb, "IdentifyRgbButton"), Goal.CameraRgbLight),
            Reference("选择红光 RAW…", Role.RgbLightRed, Goal.CameraRgbLight),
            Reference("选择绿光 RAW…", Role.RgbLightGreen, Goal.CameraRgbLight),
            Reference("选择蓝光 RAW…", Role.RgbLightBlue, Goal.CameraRgbLight),
            Reference("添加 LCC 平场参考图（RAW / TIFF）", Role.FlatField, Goal.CameraRgbLight, Goal.CameraFlatField),
            For(Note("RGB 灯板可选平场。RAW 平场按通道校正，TIFF 平场仅校正亮度。"), Goal.CameraRgbLight, Goal.CameraFlatField),
            For(_metadata, Goal.CameraDarkOpen, Goal.CameraRgbLight, Goal.CameraFlatField),
            For(Action("导入 ICC / IT8 / CGATS / TI3…", ImportScannerStandardAsset, "ImportScannerStandardAsset"), Goal.ScannerInputIcc),
            _scannerFileDetails,
            For(Note("扫描 TIFF 导出时是否已套用此 ICC？"), Goal.ScannerInputIcc),
            For(_iccAnswer, Goal.ScannerInputIcc),
            For(Note("离线验机工具：仅生成并导出独立验证报告，不应用到胶卷"), Goal.ScannerMeasuredDensity),
            For(new StackPanel { Orientation = Orientation.Horizontal, Children = { _camera, _scanner } }, Goal.RecordUpstream),
            _scannerDetails,
            For(Row("色靶批次／序列号（可选）", _target), Goal.ScannerMeasuredDensity, Goal.ScannerInputIcc, Goal.RecordUpstream),
            For(Action("导出扫描参考模板…", ExportScannerTemplate), Goal.ScannerMeasuredDensity),
            For(Note("分别登记训练图、独立验证扫描和实测密度参考。"), Goal.ScannerMeasuredDensity),
            For(Row("参考类型", _role), Goal.RecordUpstream, Goal.ScannerMeasuredDensity),
            For(Action("添加参考…", AddReference), Goal.RecordUpstream, Goal.ScannerMeasuredDensity)));
        _editor.Children.Add(PreferenceCard("步骤 2 · 核验与样张体检",
            DialogLayout.Actions(Action("核验参考文件", Check, "CheckReferencesButton"), _missing),
            For(Action("选择一张实拍 RAW 试算体检…", MeasureCameraSample, "CheckSampleButton"), Goal.CameraDarkOpen),
            For(_matrix, Goal.CameraRgbLight),
            For(Action("拟合扫描仪响应…", FitScannerResponse), Goal.ScannerMeasuredDensity)));

        _advanced.Header = Loc.T("物理与技术详情（高级）");
        _advanced.HorizontalAlignment = HorizontalAlignment.Stretch;
        _advanced.Content = new StackPanel
        {
            Spacing = 8, Children =
            {
                Row("设备序列号（可选）", _serial), Row("物理测量目标", _measurement), Row("输入数据状态", _inputState),
                For(PreferenceCard("相机参数", Row("镜头", _lens), Row("光圈", _aperture), Row("ISO", _iso),
                    Row("曝光时间", _exposure), Row("倍率／片架／位置", _geometry)), Goal.CameraDarkOpen, Goal.CameraRgbLight,
                    Goal.CameraFlatField, Goal.RecordUpstream),
                Row("参考量定义与来源（可选）", _definition), Row("解码／扫描软件与设置（可选）", _decode),
                Row("输入已执行的校正（可选）", _applied), Row("采集条件", _conditions),
                _files, DialogLayout.Actions(_remove, _relocate),
                Note("导出配置包含本机路径，不包含参考文件"), CategoryTitle("测量与操作记录"),
                new ScrollViewer { MaxHeight = 140, Content = _log },
            },
        };
        _editor.Children.Add(PreferenceCard("步骤 3 · 命名、高级详情与保存",
            Row("配置名称", _name), Row("设备型号", _model), Row("光源与工作模式（可选）", _light), Row("备注（可选）", _notes), _advanced));
    }
}
