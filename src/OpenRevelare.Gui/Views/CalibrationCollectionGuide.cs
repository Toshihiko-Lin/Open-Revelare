using Avalonia.Controls;
using Avalonia.Media;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Views;

internal enum GuideTopic { Camera, Scanner, ColorChecker }

internal sealed class CalibrationCollectionGuide : Window
{
    public CalibrationCollectionGuide(GuideTopic initial)
    {
        Title = Loc.T("采集拍摄与扫描指南");
        Classes.Add("dialog"); Width = 720; Height = 640; MinWidth = 420; MinHeight = 350;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var tabs = new Avalonia.Controls.Primitives.UniformGrid { Columns = 3, Rows = 1, Margin = new Avalonia.Thickness(0, 0, 0, 12) };
        var body = new StackPanel { Spacing = 16 };
        var scroll = new ScrollViewer { Content = body };
        void Topic(GuideTopic topic, string label)
        {
            var tab = new RadioButton { Name = "Guide" + topic, Content = Loc.T(label), Classes = { "segment" },
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center };
            tab.IsCheckedChanged += (_, _) =>
            {
                if (tab.IsChecked != true) return;
                body.Children.Clear();
                BuildTopic(body, topic);
                scroll.Offset = default;
            };
            tabs.Children.Add(tab);
            tab.IsChecked = topic == initial;
        }
        Topic(GuideTopic.Camera, "相机翻拍");
        Topic(GuideTopic.Scanner, "扫描仪");
        Topic(GuideTopic.ColorChecker, "ColorChecker 24 色卡");
        var close = new Button { Content = Loc.T("关闭"), IsCancel = true };
        close.Click += (_, _) => Close();
        Content = DialogLayout.Compose(scroll, DialogLayout.Actions(close), tabs, null, scrollBody: false);
    }

    private static void BuildTopic(StackPanel body, GuideTopic topic)
    {
        StackPanel Phase(string heading, params string[] paragraphs)
        {
            var phase = new StackPanel { Spacing = 4 };
            phase.Children.Add(new TextBlock { Text = Loc.T(heading), Classes = { "dialogTitle" }, Margin = default });
            foreach (string text in paragraphs)
                phase.Children.Add(new TextBlock { Text = Loc.T(text), TextWrapping = TextWrapping.Wrap });
            body.Children.Add(phase);
            return phase;
        }
        if (topic == GuideTopic.ColorChecker)
        {
            Phase("1. 匹配采集条件", "使用同一采集设备、光源、胶片和冲洗工艺。载入拍有 ColorChecker Classic 24 的 RAW 或 TIFF 负片。");
            Phase("2. 确认色卡方向", "将金色 A1 对准左上角，沿顶行指向 A6。D1–D6 灰阶应位于底行。用旋转色卡方向调整顺序，再将四角对齐外框。");
            Phase("3. 验证与保存", "可载入同条件下独立拍摄的第二张验证图并单独定位。仅用训练图时会留出 6 个色块验证。检查色差后命名并保存。");
        }
        else if (topic == GuideTopic.Camera)
        {
            Phase("1. 固定机位与曝光",
                "把相机固定在翻拍架或三脚架上，镜头正对灯板并与片架平行。打开灯板，保持亮度档位不变。调整构图，使准备扫描的区域被均匀照亮，遮住片架周围会漏进镜头的强光。",
                "选择 RAW 和手动曝光 M 档，关闭自动 ISO；使用相机正常低 ISO，固定光圈。用一张胶片放大对焦，切换手动对焦并固定位置，再移开胶片。关闭可关闭的机内自动亮度和长曝光降噪，记录不能关闭的处理。不要在后续三类照片之间改设置。");
            Phase("2. 拍摄无片场与暗场",
                "取出胶片，保留片架和原光路。试拍并检查各通道高光，缩短快门直到无片照片不过曝，再留出余量；相机直方图通常来自预览，不能当作 RAW 饱和的精确证明。设置确定后不再改 ISO、光圈、快门或灯板亮度。用遥控或自拍定时拍摄，保留原 RAW，这张登记为无片场。",
                "保持相机电源、ISO、光圈、快门和机位不变，盖严镜头盖并防止其他漏光，拍一张 RAW。不要把快门改得更快，也不要关机。这张登记为暗场。拍完取下镜头盖，注意不要碰动对焦环或机位。");
            Phase("3. 拍摄胶片并试算",
                "把胶片放回同一片架位置，用刚才固定的设置拍摄。不要因为负片看起来暗就改曝光。需要换设置时，为新设置重新拍无片场和暗场，另建配置。未曝光的橙色片边属于胶片片基，不是无片场。",
                "暗场和无片场各推荐拍摄 3–5 张 RAW。在校准中心分别多选，再用同条件的实拍 RAW 试算体检。");
            Phase("RGB 灯板与白光平场",
                "固定机位、曝光和对焦，取出胶片，分别拍摄红、绿、蓝光各一张 RAW，单独放在同一文件夹。平场请使用同机位的均匀白光参考图。");
            Phase("4. 验证并保存",
                "可以在不动设备和设置的情况下再拍一组独立参考及同片照片，用于检查稳定性。要验证绝对测量误差，还需要有实测数据的透射目标；不要求先把胶片冲洗成标准状态。不要只凭反转后看起来好看就判定采集已校准。",
                "在设备校准窗口保存配置。配置会记录参考文件的位置，请保留原片及参考素材。");
        }
        else
        {
            Phase("1. 选择流程与色靶",
                "已有 SilverFast、VueScan 或 ArgyllCMS 校准产物时直接导入，不必填写自定义 JSON。记录扫描仪型号、软件版本和透射/反射模式；同型号别人的配置不能代替本机验证。厂家白校准、对焦等维护按该型号手册执行。",
                "胶片使用能放入片架的透射 IT8.7/1 或 Q60 色靶，纸稿使用反射 IT8.7/2，分别建立配置。按色靶或保护套上的批次、条码或序列号，到供应商取得匹配的参考文件。支持 IT8/CGATS 文本、Q60/CIE 数据及 Argyll CTI3 单表；扩展名不是判断依据。");
            var software = new ComboBox
            {
                ItemsSource = new[] { "SilverFast", "VueScan", "ArgyllCMS" }, SelectedIndex = 0,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            };
            string[] instructions =
            [
                Loc.T("按所安装版本的 IT8 Calibration 流程放置色靶、预览并对齐色块，选择或自动取得该靶参考文件，生成并导出输入 ICC。将 ICC 和原始参考数据导入本软件，并记录透射/反射模式。不要把已经使用该 ICC 转换过的扫描再重复套用它。"),
                Loc.T("支持校准的版本中，选择 Input / Task 的 Profile scanner，指定 Color / Scanner IT8 data 和 Scanner ICC profile，预览并对齐色靶，再执行 Profile / Profile scanner。保留生成的 scanner.icc 或自定名称 ICC 及对应参考文件，导入本软件。菜单以安装版本为准，部分功能需要 Professional Edition。"),
                Loc.T("保留与实际色靶布局匹配的 .cht 和厂商参考数据，使用 scanin 从未调色的目标扫描提取测量，再用 colprof 生成输入 ICC。导入 .ti3 可识别设备 RGB 与 XYZ/Lab/光谱字段，导入 ICC 可核验输入设备类型；本软件不会自动安装或运行外部工具。"),
            ];
            var instructionsText = new TextBlock { Text = instructions[0], TextWrapping = TextWrapping.Wrap };
            software.SelectionChanged += (_, _) =>
            {
                if (software.SelectedIndex >= 0) instructionsText.Text = instructions[software.SelectedIndex];
            };
            var branch = Phase("2. 按扫描软件校准");
            branch.Children.Add(software);
            branch.Children.Add(instructionsText);
            Phase("3. 核对参考与测量范围",
                "标准文件入口会识别参考表、测量字段及输入 ICC，登记摘要和来源。Lab/XYZ 是色度参考，不会被转换成标准密度；输入 ICC 也不代表物理透射测量或负片反转已完成。保存配置不等于已经应用到胶卷。",
                "需要透射阶梯的实测密度响应时，再展开高级入口。那里使用独立训练/验证扫描及带 ROI 的密度模板；普通 IT8 的 Lab/XYZ 不能直接填入该模板。参考定义、测量条件和材料范围必须来自实际参考，不从文件扩展名或扫描仪型号猜测。");
            Phase("4. 验证并保存", "已用输入 ICC 转换的扫描，请勿再次套用同一配置。",
                "在设备校准窗口保存配置。配置会记录参考文件的位置，请保留原片及参考素材。");
        }
    }
}
