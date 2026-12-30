using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using OpenRevelare.Gui.Controls;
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

    private void UpdateLibraryWidth()
    {
        bool narrow = (Bounds.Width > 0 ? Bounds.Width : Width) < 840;
        _drawer.IsVisible = narrow && _chartActive;
        bool collapsed = _drawer.IsVisible && _drawerClosed;
        _drawer.Content = collapsed ? Loc.T("显示配置库") : Loc.T("收起配置库");
        _library.IsVisible = !collapsed;
        _libraryColumn.Width = new GridLength(collapsed ? 0 : narrow ? 176 : 208);
    }

    private Control BuildLibrary()
    {
        var create = Action("+ 新建校准…", New, "NewProfileButton");
        create.Classes.Add("tonal");
        create.HorizontalAlignment = HorizontalAlignment.Stretch;
        var header = new StackPanel { Spacing = 8, Children = { CategoryTitle("配置库"), create, _libraryWarning } };
        DockPanel.SetDock(header, Dock.Top);
        var utilities = new UniformGrid { Columns = 2, Rows = 2 };
        foreach (var button in new[] { Action("导入…", Import, "ImportProfileButton"), _export, _duplicate, _delete })
        {
            button.Classes.Add("quiet");
            button.Classes.Add("profileUtility");
            button.Padding = new Thickness(2, 0);
            button.FontSize = 12;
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
        void Section(int row, string title, ListBox list, string name, string hint)
        {
            var label = CategoryTitle(title);
            label.FontSize = 13;
            label.TextWrapping = TextWrapping.Wrap;
            var empty = Note(hint);
            empty.Name = name;
            empty.Margin = new Thickness(10);
            empty.IsHitTestVisible = false;
            empty.VerticalAlignment = VerticalAlignment.Center;
            empty.IsVisible = list.ItemCount == 0;
            list.PropertyChanged += (_, e) =>
            {
                if (e.Property == ItemsControl.ItemCountProperty) empty.IsVisible = list.ItemCount == 0;
            };
            Grid.SetRow(empty, row + 1);
            Grid.SetRow(label, row);
            Grid.SetRow(list, row + 1);
            library.Children.Add(label);
            library.Children.Add(list);
            library.Children.Add(empty);
        }
        Section(0, "采集设备配置", _saved, "EmptyDeviceProfilesHint", "新建或导入相机、扫描仪配置。");
        Section(2, "系统色卡配置", _systemProfiles, "EmptySystemProfilesHint", "完成色卡验证并保存后，配置会显示在这里。");
        return new DockPanel { Children = { header, utilities, library } };
    }

    private void SelectGoal(Goal goal)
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
    }

    private void BuildWizard(Control scannerFields)
    {
        var families = new Grid { Name = "GoalFamilies", ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto") };
        var descriptions = new List<(Grid Row, TextBlock Outcome)>();
        var guideLink = Action("采集拍摄与扫描指南…", () => new CalibrationCollectionGuide(GuideTopic.Camera).ShowDialog(this));
        guideLink.Classes.Add("quiet");
        void Family(string heading, params Button[] tasks)
        {
            var group = new StackPanel { Spacing = 3 };
            if (tasks.Contains(guideLink))
                foreach (var task in tasks) task.Classes.Set("quiet", true);
            group.Children.Add(new TextBlock { Text = Loc.T(heading), Classes = { "sectionHead" } });
            foreach (var task in tasks) group.Children.Add(task);
            families.Children.Add(new Border { Child = group, Classes = { "preferenceCard" },
                VerticalAlignment = VerticalAlignment.Top });
        }

        Button TaskRow(Goal goal, string name, string glyph, string title, string outcome)
        {
            if (goal != Goal.Unspecified) _titles[goal] = Loc.T(title);
            var button = Action(title, () =>
            {
                if (goal != Goal.Unspecified)
                {
                    SelectGoal(goal);
                    return Task.CompletedTask;
                }
                LoadChart(null);
                return Task.CompletedTask;
            }, name);
            var icon = new Icon { VerticalAlignment = VerticalAlignment.Center };
            icon.Bind(Controls.Icon.DataProperty, new DynamicResourceExtension(glyph));
            Grid.SetRowSpan(icon, 2);
            var label = new TextBlock { Text = Loc.T(title), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 1);
            var result = Note(outcome);
            result.VerticalAlignment = VerticalAlignment.Center;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("24,Auto,*"),
                RowDefinitions = new RowDefinitions("Auto,Auto"), Children = { icon, label, result } };
            descriptions.Add((row, result));
            button.Content = row;
            button.Padding = new Thickness(8, 3);
            button.HorizontalAlignment = button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            Avalonia.Automation.AutomationProperties.SetName(button, label.Text + " · " + result.Text);
            return button;
        }

        Family("相机翻拍校准",
            TaskRow(Goal.CameraDarkOpen, "GoalCameraDarkOpen", "IcoCamera", "暗场与无片场", "RAW → 相对透射率"),
            TaskRow(Goal.CameraRgbLight, "GoalCameraRgbLight", "IcoRgbLight", "RGB 分光灯板", "RGB → 通道解耦"),
            TaskRow(Goal.CameraFlatField, "GoalCameraFlatField", "IcoFlatField", "LCC 平场", "白光 → 平场校正"));
        Family("扫描仪校准",
            TaskRow(Goal.ScannerInputIcc, "GoalScannerIcc", "IcoScanner", "导入 ICC / IT8", "扫描件 → 输入 ICC / 上游记录"));
        Family("系统色卡标定",
            TaskRow(Goal.Unspecified, "GoalFilmSystemColorChecker", "IcoColorChart", "ColorChecker 24", "色卡负片 → 24 色块验证 → 整卷色彩输入"));
        Family("离线检测与记录",
            TaskRow(Goal.ScannerMeasuredDensity, "GoalScannerDensity", "IcoStepWedge", "扫描仪密度验机", "透射阶梯 → 密度报告"),
            TaskRow(Goal.RecordUpstream, "GoalRecordUpstream", "IcoClipboardNote", "记录上游校准", "仅保存设备与流程"),
            guideLink);

        void ArrangeFamilies(bool wide)
        {
            for (int i = 0; i < families.Children.Count; i++)
            {
                var card = families.Children[i];
                // Let the two single-task cards take the short rows.
                Grid.SetColumn(card, wide ? i % 2 : 0);
                Grid.SetColumnSpan(card, wide ? 1 : 2);
                Grid.SetRow(card, wide ? i switch { 2 => 2, 3 => 1, _ => 0 } : i);
                Grid.SetRowSpan(card, wide && i is 0 or 3 ? 2 : 1);
                card.Margin = wide ? new Thickness(4) : new Thickness(0, 2);
                ((Border)card).Padding = wide ? new Thickness(12) : new Thickness(8, 4);
            }
            foreach (var (row, outcome) in descriptions)
            {
                Grid.SetColumn(outcome, wide ? 1 : 2);
                Grid.SetColumnSpan(outcome, wide ? 2 : 1);
                Grid.SetRow(outcome, wide ? 1 : 0);
                outcome.Margin = wide ? default : new Thickness(12, 0, 0, 0);
                outcome.HorizontalAlignment = wide ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                row.ColumnDefinitions[1].Width = wide ? GridLength.Star : GridLength.Auto;
                row.ColumnDefinitions[2].Width = wide ? GridLength.Auto : GridLength.Star;
            }
        }
        _picker.Children.Add(CategoryTitle("新建校准：你希望解决什么问题？"));
        _picker.Children.Add(families);
        ArrangeFamilies(false);
        _picker.SizeChanged += (_, e) => ArrangeFamilies(e.NewSize.Width >= 560);

        Control For(Control control, params Goal[] goals)
        {
            _sections.Add(control, goals);
            return control;
        }
        Control Reference(string label, Role role, params Goal[] goals)
        {
            var file = Note();
            file.TextTrimming = TextTrimming.CharacterEllipsis;
            file.TextWrapping = TextWrapping.NoWrap;
            var status = Note();
            status.Name = "ReferenceStatus" + role;
            bool scanner = role is Role.InputIcc or Role.TargetData;
            var button = scanner
                ? Action("导入…", ImportScannerStandardAsset, role == Role.InputIcc ? "ImportScannerStandardAsset" : "Pick" + role)
                : Action("选择…", () => ChooseCameraReference(role), "Pick" + role);
            Avalonia.Automation.AutomationProperties.SetName(button, Loc.T(label));
            _slots[role] = (file, status, button);
            var badge = new Border { Classes = { "chip" }, Child = status, Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(badge, 1);
            Grid.SetColumn(button, 2);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Children =
            {
                new StackPanel { Children = { new TextBlock { Text = Loc.T(label), TextWrapping = TextWrapping.Wrap }, file } },
                badge, button,
            } };
            return For(new Border { Classes = { "preferenceCard" }, Padding = new Thickness(8, 5), Margin = default, Child = row }, goals);
        }

        var guide = Action("采集指南…", () => new CalibrationCollectionGuide(_chartActive ? GuideTopic.ColorChecker
            : _camera.IsChecked == true ? GuideTopic.Camera : GuideTopic.Scanner).ShowDialog(this), "CollectionGuideButton");
        DockPanel.SetDock(_drawer, Dock.Left);
        DockPanel.SetDock(guide, Dock.Right);
        var badge = new Border { Classes = { "chip" }, Child = _badge, Margin = new Thickness(8, 0) };
        DockPanel.SetDock(badge, Dock.Right);
        _goalTitle.FontWeight = FontWeight.SemiBold;
        _goalTitle.FontSize = 16;
        _goalTitle.VerticalAlignment = VerticalAlignment.Center;
        _summary.Children.Add(new DockPanel { Children = { _drawer, guide, badge, _goalTitle } });
        _summary.Children.Add(_status);
        _summary.Children.Add(_metrics);
        _scannerDetails.Header = Loc.T("扫描软件与驱动设置");
        _scannerDetails.Content = scannerFields;
        _target.Name = "TargetIdentifier";
        Grid.SetColumn(_target, 1);
        _editor.Children.Add(PreferenceCard("步骤 1 · 参考素材与设备识别",
            Reference("暗场 RAW（可多选，推荐 3–5 张合成降噪）", Role.Dark, Goal.CameraDarkOpen),
            Reference("无片场 RAW（可多选）", Role.OpenGate, Goal.CameraDarkOpen),
            For(Row("参考合成", _stack), Goal.CameraDarkOpen),
            For(_policy, Goal.CameraDarkOpen),
            For(Action("从文件夹自动识别 3 张 RGB RAW…", IdentifyRgb, "IdentifyRgbButton"), Goal.CameraRgbLight),
            Reference("红光 RAW", Role.RgbLightRed, Goal.CameraRgbLight),
            Reference("绿光 RAW", Role.RgbLightGreen, Goal.CameraRgbLight),
            Reference("蓝光 RAW", Role.RgbLightBlue, Goal.CameraRgbLight),
            Reference("LCC 平场参考图（RAW / TIFF）", Role.FlatField, Goal.CameraRgbLight, Goal.CameraFlatField),
            For(Note("RGB 灯板可选平场。RAW 平场按通道校正，TIFF 平场仅校正亮度。"), Goal.CameraRgbLight, Goal.CameraFlatField),
            For(_metadata, Goal.CameraDarkOpen, Goal.CameraRgbLight, Goal.CameraFlatField),
            Reference("输入 ICC（来源资料）", Role.InputIcc, Goal.ScannerInputIcc),
            Reference("色靶参考数据 · IT8 / CGATS / TI3", Role.TargetData, Goal.ScannerInputIcc),
            _scannerFileDetails,
            For(Note("扫描 TIFF 导出时是否已套用此 ICC？"), Goal.ScannerInputIcc),
            For(_iccAnswer, Goal.ScannerInputIcc),
            For(Note("离线验机工具：仅生成并导出独立验证报告，不应用到胶卷"), Goal.ScannerMeasuredDensity),
            For(new StackPanel { Orientation = Orientation.Horizontal, Children = { _camera, _scanner } }, Goal.RecordUpstream),
            _scannerDetails,
            For(new Grid { ColumnDefinitions = new ColumnDefinitions("148,*"), Children = { _targetLabel, _target } }, Goal.ScannerMeasuredDensity, Goal.ScannerInputIcc, Goal.RecordUpstream),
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
