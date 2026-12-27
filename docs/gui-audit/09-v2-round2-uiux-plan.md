# OpenRevelare 2.0（D-040）第二轮 UI/UX 联合诊断与优化计划

> **状态**：2.0 UI/UX 规范基线草案（待细节微调后分阶段实施）  
> **联合评审**：Gemini 4（视觉导演 · 产品哲学 · 截图与交互审计） × Codex `gpt-6.3-astra`（Avalonia 架构 · 契约核验 · 设计工程落地）  
> **审计基线**：OpenRevelare 2.0（D-040 Phase A / B-1 / B-2 / C-1 / C-2，`HEAD d4844f2`，2026-12-27）  
> **综合设计方法论**：`heydamir/unslop`（9-Pass 反模版化） · `emilkowalski/skills`（`emil-design-eng` / `ui-research` / 光学对齐与微交互） · **Gemini Frontend Design Skills**（主题视角与比例克制） · `ui-ux-pro-max`（Token 体系与双主题对比度） · `impeccable`（Operate 模式、Nielsen 10 启发式、认知负荷、Craft Floor）

---

## 一、核心结论：为什么 2.0「哲学很高级，界面却显得平庸散乱」

OpenRevelare 2.0 的底层产品架构非常稀缺、硬核：它用统一的物理层（`PreparedFilmFrame` + **底片校准**）托起了三条逻辑自洽的胶片冲印路径——**标准（默认，Standard）**、**电影 DI（Cinema DI）** 与 **相纸放印（Darkroom）**。软件自己生成的「接触印样成品」（暖白银盐纸面、胶片齿孔、底栏 `NEGATIVE CONVERSION BY Revelare` 实验室记录条）本身已具备极强的暗房审美与手工秩序感。

但**围绕照片的软件壳层（Chrome）尚未跟上这份产品哲学**。两轮双模型独立审计得出高度一致的诊断：

1. **视觉无主次（Visual Noise Floor）**：顶栏、工具栏、底片校准入口、管线选择、导出按钮、新手引导和底栏在亮度、边框厚度和蓝色强调上互相抢戏；照片本应是暗房里唯一被聚光照亮的主角，却被上下多层灰条与多个蓝色按钮压缩和分心。
2. **「外挂拼接感」破坏高级审美**：2.0 快速落地了大量硬核能力（独立底片校准、DI 节点、暗房放大机、4 个浮窗工具），但不同阶段混用了**三套容器语言**（圆角卡片 `calGroup` / `diNodeCard`、发丝线折叠节 `Expander.inspectorSection`、无间距紧贴的 `UniformGrid` 按钮排），再混入原始 Emoji / Unicode 字符（`🔒 🔓 ⚡ ◀ ▶ ▾ × ?`）与硬编码画笔（`DarkroomHdCurveView` 的 `IndianRed / SeaGreen / CornflowerBlue`），把精密光学仪器拉回「工程原型」。
3. **关键操作顺序与真实暗房 / 调色逻辑脱节**：
   - 进入「底片校准」时直接隐藏整个 `InspectorWorkspace`，**恰好在最需要看示波器测量片基、黑点、白点和偏斜的时刻，把直方图 / 波形 / RGB 分量图 / 矢量示波器隐藏了**（而 ViewModel 底层其实已经算好了诊断中性预览与 Cineon Log 波形）。
   - 「标准」管线把**自然饱和度 / 饱和度**排在**白平衡**和**影调**前面，违背摄影师「先定白平衡与全局曝光 → 再拉影调动态范围 → 最后收色彩与曲线」的视觉决策链。
   - 「导出」弹窗左侧交付意图有 `场景线性 DNG`，右侧 `成品图像` 里又摆了一张 `线性 DNG` 卡片，用户无法直觉区分「16-bit 成片线性 DNG（兼容 PhotoLab）」与「32-bit 场景线性浮点 DNG（E/16 +4 EV 交接 Lightroom）」。
4. **冷蓝暗灰壳层干扰色管判断**：当前暗色主题底色（`#131417 / #181A1F / #1D1F26 / #252830 / #323642`）明显偏冷蓝，在专业摄影修图场景下会诱发同时对比色觉偏差（让中性画面显得偏暖黄）。

---

## 二、量化审计：设计专属性、Nielsen 10 启发式与认知负荷

### 2.1 Design Specificity Verdict（设计专属性判定）：**7 / 10（灵魂独特，皮肤趋同）**

> *测试标准（Impeccable）：遮住软件 Logo，专业用户能否一眼认出这是「胶片数字化暗房」而不是通用 Fluent 表单？*

- **已经建立独特身份的部分**：放大机琥珀色 f-stop 定时器凹槽、印片光 R/G/B 点数、H&D 反射曲线、校色环（Ring-Around）与曝光试条、片基 / 密度端点的物理分离、接触印样纸面排版。
- **拉低专属性与高级感的部分**：冷蓝偏色的通用暗灰面板、重复堆叠的边框卡片、多个同权重蓝色按钮、原始 Emoji / Unicode 装饰符号、失去垂直对齐脊线的滑块行，以及把 3 套专业仪器塞进同一套默认 Fluent 控件密度里。

### 2.2 Nielsen 10 启发式评分表（现状 **24 / 40 · Acceptable** → 优化目标 **34–36 / 40**）

| # | 启发式维度 | 现状 | 核心失分证据（含源码位置） | 拿下一分的关键改动 |
|---|---|---:|---|---|
| 1 | 系统状态可见性 | **2/4** | 进入 `底片校准`（旧称「底片建档」）隐藏 `InspectorWorkspace`，示波器整体消失（[`MainWindow.axaml`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L1446-L1663)）；图库卡片看不到当前卷使用哪条管线 | 将示波器抽离到右侧栏常驻顶部，并标注当前测量的信号阶段（中性正像 / Cineon Log / 负片） |
| 2 | 系统与真实世界匹配 | **3/4** | 胶片 / 暗房术语功底深厚，但相纸放印模式下底栏仍显示通用「整卷渲染」与不可用 HDR 开关（[`MainWindow.axaml`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L1335-L1397)） | 相纸放印底栏改为反映真实物理语义的「相纸放印 · 反射式 SDR · 相纸名」 |
| 3 | 用户控制与自由 | **3/4** | 撤销 / 重做、单帧独立校准、重置均有实现，但「整卷基准 vs 仅本帧（单帧覆写） vs 锁定」与底部同步动作视觉割裂，且「抢救」措辞偏主观情绪化（[`MainWindow.axaml`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L1449-L1459)） | 校准顶部与底部提交区持续回显当前编辑目标范围（整卷 / 本帧），文案改用客观术语 |
| 4 | 一致性与标准 | **2/4** | 校准前 3 组用 `Border.calGroup`、第 4 组变 `Expander`；DI 节点 03 在 `Expander.Header` 内嵌套 `Border.diNodeHeader`；印片光加减步进按钮把滑块脊线挤短 48px（[`MainWindow.axaml`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L2054-L2071)）；混用 Emoji 与矢量图标 | 全站收敛为单一发丝线分组语法、统一滑块对齐脊线、100% 替换为 `ctl:Icon` 矢量图标 |
| 5 | 防错能力 | **2/4** | `ExportDialog` 左侧 `场景线性 DNG` 与右侧 `成品图像 → 线性 DNG` 极易混淆（[`ExportDialog.axaml`](../../src/OpenRevelare.Gui/Views/ExportDialog.axaml#L214-L263)）；校准范围与同步范围切换易误操作 | 将两类 DNG 拆分为明确独立的交付意图并保留原有契约与兼容开关；操作前明确回显影响目标数 |
| 6 | 识别而非回忆 | **2/4** | 图库卷卡缺少管线与校准状态；欢迎页为 19 行纯文本（[`Welcome20Dialog.axaml`](../../src/OpenRevelare.Gui/Views/Welcome20Dialog.axaml#L1-L20)），未能直观呈现三条管线的选择依据 | 图库卡片增加轻量元信息行（管线 · 校准状态 · 单帧独立校准数）；重构 2.0 欢迎卡为三步 / 三管线结构化引导 |
| 7 | 灵活性与效率 | **3/4** | 悬停滑条方向键微调、快捷键、DI 时间线、多浮窗同时开启等专家能力极佳；但重复入口（双 `底片校准`、双 `Log 视图`）造成视觉冗余 | 保留全部专家快捷键与多浮窗并行能力，每项高频命令收敛到唯一主入口 |
| 8 | 审美与极简设计 | **2/4** | 顶栏同时塞入菜单 + 图库/修片 + 底片校准 + 管线 + 撤销 + 导出 + 蓝色 `? 引导`（存在模式切换冲突感）；相纸放印上方叠加 34px + 32px 双工具条；无间距 `UniformGrid` 按钮团块；冷蓝底色 + 死 Token 残留 | 顶栏取消冗余「修片」按钮收敛为单线流程导航；合并暗房顶条 + 左侧 `58 DIP` 独立光放条；切为纯无色偏中性灰体系；全屏只允许 1 个实心主按钮 |
| 9 | 帮助诊断与从错误恢复 | **3/4** | 单帧独立覆写、技术报告、依赖清单、批量续跑基础扎实；需防止改造底栏时破坏除尘审核的「完成 / 取消」上下文条 | 明确状态条优先级协议，确保告警 / 除尘审核 / 保存失败永远不被普通摘要覆盖 |
| 10 | 帮助与文档 | **2/4** | `? 引导` 常驻顶栏最显眼右上角（[`MainWindow.axaml`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L273)），占用主动作视觉位；首次打开对三管线的心智建立偏弱 | 将「2.0 引导」收回 `帮助` 菜单，用更克制的 3 步结构化欢迎页降低首次理解成本 |
| **总计** | — | **24/40** | **底层能力 36/40 水准，界面表达停留在 24/40** | **先修 P0/P1 信息架构与操作顺序，再统一视觉工艺** |

### 2.3 认知负荷审计（基于 Cowan / Miller ≤4 决策块原则）

| 用户任务 | 当前同时争夺注意力的元素（超载点） | 优化后的 ≤4 语义块 |
|---|---|---|
| 进入修片顶栏 | 菜单 + 图库 / 修片 + 底片校准 + 管线 + 撤销 / 重做 / 重置 + 导出 + `? 引导`（7 组竞争且 `修片` 与管线重叠） | `菜单` · `单线流程导航(图库│校准▸管线)` · `历史` · `交付` |
| 建立底片基准 | 丢失示波器 + 范围切换 + 锁定 + 3 卡片 + 1 折叠节 + 底部双按钮 | `常驻示波器` · `范围与锁定` · `四步顺序校准` · `范围确认与返回` |
| 标准管线调色 | 非折叠基础光影（混入饱和度）+ 白平衡 + 影调 + 曲线 | `白平衡` → `基础光影` → `影调` → `色彩与曲线` |
| 电影 DI 配光 | 双 Log 按钮 + 不对齐印片光 + 嵌套头 Node 03 + 游离曲线 + 底栏 + 时间线 | `当前帧与时间线` · `监控视图(Log/负片)` · `01→02→03 节点链` · `交付摘要` |
| 相纸放印 | 双顶条（34 + 32px）+ 5 个小字开关 + 定时器 + 紧贴按钮排 + 4 浮窗 + 通用底栏 | `片夹与查看(单条)` · `相纸与曝光定时器` · `滤色/号数与试条` · `反射 SDR 输出` |
| 导出交付 | 左侧 4 意图 + 右侧 4 格式卡（两处 DNG 重叠）+ 压缩 / 品质 / 色域 / 尺寸 / EXIF / 命名 | `交付意图(两类 DNG 独立)` · `兼容编码` · `最终文件结论` · `保存动作` |

---

## 三、产品哲学重塑：源自真实胶片工作流的「五大精密仪器隐喻」

> **核心哲学（结合 `impeccable` Operate 模式 + `emilkowalski/skills` `ui-research` + Gemini Frontend Design）**：  
> **不做俗套拟物（拒绝仿真皮革、拉丝金属、发光红灯、装饰性胶片齿孔边框、玻璃拟态）**，而是提炼真实胶片冲印设备与专业工具（Capture One / Lightroom / DaVinci Resolve / Noritsu-Frontier / Durst 放大机）的**空间秩序、功能重心与物理因果**——让每一条工作流都有「**唯一不可混淆的仪器签名**」，同时共享同一套克制的暗房建筑语法。

```mermaid
flowchart LR
    A["图库 · Light Table<br/>观片台与印样活页册"] --> B["底片校准 · Densitometer<br/>数字底片标定与整卷基准"]
    B --> C1["标准（默认） · Standard<br/>光学解析工作室"]
    B --> C2["电影 DI · Cinema DI<br/>配光台与 3 节点信号链"]
    B --> C3["相纸放印 · Darkroom<br/>放大机与湿暗房试条台"]
    C1 --> D["交付与交接 · Delivery<br/>成品 / 16-bit DNG / 32-bit 线性 / Cineon"]
    C2 --> D
    C3 --> D
```

| 工作表面 | 对应真实事物 / 标杆工具 | 主导动作 | 克制的视觉签名（去拟物、重秩序） |
|---|---|---|---|
| **图库（Library）** | 观片台 + 冲印室接触印样活页册 | 检视整卷、检索、恢复工程 | 深哑光底托承载高对比接触印样；每张卷卡下方以等宽 / 细字呈现 `胶卷·帧数` 与 `管线·校准状态`；左侧筛选栏去「后台表单感」 |
| **底片校准（Film Calibration）** | Noritsu / Frontier / Flextight 密度计标定台 | 将翻拍/扫描图像标定为标准数字底片（片基、密度端点、斜率与整卷基准） | **常驻示波器（直方图 / 波形 / RGB 分量图）永远可见**；显式「整卷基准 / 仅本帧（单帧校准）」范围切换与锁状态；4 步编号流清晰推进 |
| **标准（默认 · Standard）** | Capture One / Lightroom Develop 光学修片台 | 场景线性光还原、自然色彩与影调精修 | 极净无干扰三栏（左侧可折底片栏 + 居中大图 + 右侧连续发丝线脊线滑块）；严格遵循「白平衡 → 光影 → 影调 → 色彩 → 曲线」因果顺序 |
| **电影 DI（Cinema DI）** | DaVinci Resolve Color Page / Hazeltine 配光台 | Cineon 印片光平衡、逐帧 3D LUT、Log 信号监看 | 底部水平胶片时间线 + 右侧贯穿对齐的 `01 → 02 → 03` 串联节点信号链（含严格对齐的 R/G/B 印片光微调步进通道） |
| **相纸放印（Darkroom）** | Durst / LPL 彩色与多反差放大机 + 暗房试条尺框 | 单张进片夹、定曝光时间、调 YMC/RGB 滤色或 00–5 号反差、打试条与校色环 | 顶部合并为单条「片夹 + 放印工具栏」；右侧保留**全界面唯一一处暖琥珀色仪器读数**（凹陷 f-stop 定时器）；干净的试条 / 校色环 / H&D 曲线浮窗 |

### Five-Line Creative Direction（UnSlop 5 句创意总纲）

1. **照片是房间里最亮、唯一有权抢眼的主角**，所有界面壳层向后退让。
2. **用绝对无色偏的中性灰明度层级、发丝线与留白建立秩序**，绝不靠大面积色块或套娃卡片划分区域。
3. **全屏同一视口最多只允许 1 个实心强调色主按钮（Terminal Action）**，消除「处处都是蓝按钮」的焦点失明。
4. **精密感来自不动如山的几何对齐、等宽稳定数字与即刻响应的微交互**，而非装饰动画或拟物纹理。
5. **三条管线共享一套冷峻克制的建筑语法，但各自只保留一个不可替代的物理仪器特征**（脊线滑块 / 串联节点与印片光 / 琥珀定时器与暗房试条）。

---

## 四、无色偏色管级设计系统（Color-Critical Achromatic Tokens）

> 针对 [`App.axaml`](../../src/OpenRevelare.Gui/App.axaml#L49-L267) 当前偏冷蓝的暗灰（`#131417 / #181A1F / #252830`）与新旧两代混用 Token 的彻底重构方案。所有暗色壳层强制 **0 彩度中性灰**，彻底杜绝修图时的同时对比色偏；浅色主题采用中性实验室纸灰基调，同时通过独立测算的明度阶梯保证 WCAG AA（正文 ≥4.5:1，控件边界 / 焦点 ≥3:1）。

| 语义 Token | 暗色主题（Dark · 0 彩度暗房石墨） | 浅色主题（Light · 冲印台纸灰） | 职责与边界 |
|---|---|---|---|
| `AppBackgroundBrush` | `#141414` | `#E5E5E5` | 窗口最底层工作面 |
| `ChromeBrush` | `#191919` | `#EEEEEE` | 顶栏、工具条、底栏、状态栏 |
| `PanelBrush` | `#1E1E1E` | `#F5F5F5` | 右侧检查器、左侧筛选栏主表面 |
| `Panel2Brush` | `#242424` | `#FAFAFA` | 底片栏、次级表面、节点内容底 |
| `GroupHeadBgBrush` | `#292929` | `#EAEAEA` | DI 节点头 / 统一分组微提亮 |
| `ControlBgBrush` | `#2E2E2E` | `#FFFFFF` | 次级按钮、下拉框、输入框默认面 |
| `ControlHoverBrush` | `#383838` | `#E4E4E4` | 悬停态（无尺寸位移） |
| `ControlPressedBrush` | `#424242` | `#D8D8D8` | 按压态（40–60ms 瞬时反馈） |
| `PaneDividerBrush` | `#333333` | `#CFCFCF` | 三栏主分隔发丝线（1px） |
| `BorderSoftBrush` | `#2B2B2B` | `#DCDCDC` | 面板内分组分隔发丝线 |
| `ControlOutlineBrush` | `#7C7C7C`（高权重边界可用 `#B5B5B5`） | `#7A7A7A` | 需清晰识别控件边界的描边（对 `#2E2E2E` 实测 ≥3.1:1，满足 WCAG AA 非文字对比度） |
| `TextPrimaryBrush` | `#EAEAEA` | `#1E1E1E` | 主标题、激活标签、已修改参数 |
| `TextSecondaryBrush` | `#B5B5B5` | `#505050` | 普通标签、次级文案 |
| `TextMutedBrush` | `#8E8E8E` | `#666666` | 提示语、未修改默认数值、只读元信息 |
| `PrimaryFillBrush` | `#2E66A0` | `#265C94` | **全屏唯一主动作实心填充**（导出 / 确认提交） |
| `PrimaryInkBrush` | `#FFFFFF` | `#FFFFFF` | 主按钮前景 |
| `AccentBrush` | `#7FB3EB` | `#245A93` | 选中边框、激活工具指示、焦点下划线 |
| `FocusRingBrush` | `#9BCBFF` | `#155EAA` | 仅 `:focus-visible` 键盘焦点可见 |
| `CalReadyBrush` | `#45B97C` | `#268C58` | 底片校准就绪 / 已锁定基准状态点 |
| `CalRescueBrush` | `#D49A3A` | `#A66E12` | 单帧独立覆写（偏离整卷基准状态标） / 温和提示（仅状态，非告警装饰） |
| `TimerWellBrush` | `#111111` | `#222222` | 放大机定时器深色凹槽（浅色主题亦保持深色凹槽以维持物理读数仪对比度） |
| `TimerInkBrush` | `#D9A760` | `#F0C47F` | 放大机 f-stop 琥珀读数（全界唯一持续暖色仪器字） |
| `PreviewMatBrush` | `#262626`（默认可选 `#777777` 18% 灰） | `#B8B8B8` | 照片衬底，与壳层脱耦，保持独立背景色切换 |

> **死代码清理**：审计确认无任何消费者（含动态资源引用）后，清理 [`App.axaml`](../../src/OpenRevelare.Gui/App.axaml#L51-L56) 中 1.x 残留的 `CalibrationAccentBrush`、`CalibrationTintBrush`、`FinishingAccentBrush`、`FinishingTintBrush`、`RepairAccentBrush`、`RepairTintBrush` 及 [`Workspace.axaml`](../../src/OpenRevelare.Gui/Styles/Workspace.axaml#L263-L280) 对应旧 `TabItem` 样式。

---

## 五、逻辑操作顺序与信息架构重构方案（逐表面拆解）

### 5.1 顶栏导航：取消重复「修片」标签，收敛为「单线物理流程导航」（已确认 · 方案 1）

**现状痛点**（[`MainWindow.axaml`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L24-L334)）：
- 中央用 `ScrollViewer` 横向硬塞 `[图库|修片]` + `[底片建档]` + `[管线：现代 ▾]`——三组控件都在做「模式切换」，且 `修片` 与后面的 `校准 + 冲印管线` 语义重叠、存在冲突感；「底片建档」听起来像归档填表而非「将相机/扫描捕获校准为数字底片」；「现代」语义偏营销化；
- 校准入口同时出现在顶栏（L238）与右侧检查器中段（L1686）；
- 低频新手按钮 `? 引导` 套着蓝色 `scopeAction` 永久钉死在最右上角（L273），紧贴主操作 `导出当前帧…`。

**重构后顶栏骨架（`36 DIP` 单行，同一时刻全顶栏仅 1 个工作流节点高亮）**：

```text
文件 编辑 视图 设置 帮助    │  [ ⊞ 图库 ]  │  [ ● 底片校准 ]  ▸  [ 标准 / 电影 DI / 相纸放印 ▾ ]  │  ↶ ↷ ⋯   [ 导出当前帧… | ▾ ]
     (三级 · 静态菜单)         (卷墙返回)         (阶段 1：数字底片校准)      (阶段 2：当前冲印管线)        (次级历史)    (全屏唯一实心主动作)
```

- **单一激活焦点与因果表达**：
  - 处于卷墙时：高亮 **`图库`**（右侧若有已打开卷则显示静音的返回胶囊，否则隐藏右侧管线组，顶栏右侧显示 `[打开工程] [+ 新建卷…]`）；
  - 处于校准时：高亮 **`● 底片校准`**（状态点 `●` 客观标识未校准 / 整卷基准 / 已锁定 / 单帧覆写）；
  - 处于冲印/调色时：高亮 **`标准 ▾` / `电影 DI ▾` / `相纸放印 ▾`**（从图库或校准页单击直接回到该管线；在激活态单击或点 `▾` 弹出三管线切换菜单）；
  - 两者间的轻量 `▸` 箭头直接表达「先把原片校准为数字底片 → 再进入所选管线反转/放印」的真实逻辑；
  - 保留既有快捷键 `G / D` 及 v1/v2 旧工程回退（`[ ⊞ 图库 ] │ [ 修片 ]`）；
- **唯一入口原则**：删除检查器中段冗余的 `CalibrationStripText + [建档…]` 行（[`MainWindow.axaml`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L1686-L1690)），统一收口到顶栏 `● 底片校准` 节点；
- **释放右上角主视觉位**：将 `? 引导` 收回 `帮助 → 重新查看 2.0 引导…`（菜单中已有入口 L198），不再常驻顶栏；
- **防误触**：将「重置本帧成片调整」从顶栏独立图标移入历史区溢出菜单 `⋯`（并在文案中标明范围），避免手滑紧挨着 `重做` 点到重置；
- **响应式降级优先级**：取消冗余 `修片` 后已净省约 `90 DIP`；窄窗时按顺序省略次要文案与折叠历史溢出，**永远保住「图库 + 底片校准状态 + 当前管线 + 导出当前帧」**。

---

### 5.2 底片校准（Film Calibration）：**P0 级修复——常驻示波器 + 清晰四步序**

> **术语定型**：面向用户的正式称呼统一为 **`底片校准`（Film Calibration）**（替代容易与卷信息/归档混淆的「底片建档」），准确传达该阶段的物理意义——将相机翻拍或扫描捕获的原始图像，经方向/齿孔/平场/片基与密度端点标定，处理为可进入真正反转与放印工作流的标准数字底片。

**源码核验事实**：
- [`MainViewModel.Workbench.cs`](../../src/OpenRevelare.Gui/ViewModels/MainViewModel.Workbench.cs#L57-L65) 在进入 `底片校准` 时已自动切到无 Stage 2 干扰的 `IsCalibrationDiagnosticNeutralPreview` 中性正像，且 [`MainViewModel.Observation.cs`](../../src/OpenRevelare.Gui/ViewModels/MainViewModel.Observation.cs#L68-L71) 已支持 Cineon Log 波形（`Waveform.IsCineonLog`）。
- 导致「校准看不到示波器」的直接原因是 [`MainWindow.axaml`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L1446-L1560) 将 `FilmCalibrationPanel` 与 `InspectorWorkspace` 做成**互斥替换整个第 4 列**。

**重构架构（第 4 列改为共享 4 行外壳 `Grid RowDefinitions="Auto,Auto,*,Auto"`）**：

```text
┌──────────────────────────────────────────────────────────┐
│ [Header]   底片校准 · sample_003.raf              03 / 06 │  ← Row 0: 共享身份头
├──────────────────────────────────────────────────────────┤
│ [Scopes]   直方图 | 波形 | RGB | 矢量       [溢出] [放大][⌄] │  ← Row 1: 常驻示波器（切换校准不销毁）
│            ┌────────────────────────────────────────────┐│     角标标明当前信号源：
│            │   156 DIP 可调高示波器 · 信号: 中性正像/Log  ││     「中性正像」或「Cineon Log」
│            └────────────────────────────────────────────┘│
├──────────────────────────────────────────────────────────┤
│ [Body *]   [ 整卷基准 | 仅本帧 ]                [锁定基准] │  ← Row 2: 仅此区域在「校准」与「管线检查器」间切换
│            (若为单帧覆写：状态条「本帧独立校准」+「恢复基准」) │
│            ── 01 翻拍预处理（方向 / 齿孔遮罩 / LCC）       │  ← 四步统一发丝线 Expander 语法，
│            ── 02 物理校准（片型 / 整卷自动校准 ▾）          │     告别前 3 卡片 + 第 4 折叠节的分裂感
│            ── 03 采样与斜率（片基 / 高光 / 灰卡 / 智能斜率） │
│            ▸  04 手动密度端点（D_min 0.42 / D_max 2.14）   │  ← 默认折叠，标题右侧等宽回显当前数值
├──────────────────────────────────────────────────────────┤
│ [Footer]   当前修改范围：整卷基准   [锁定并返回] [完成]     │  ← Row 3: 底部明确回显作用范围 + 结束动作
└──────────────────────────────────────────────────────────┘
```

- **工作流补齐**：在校准工具栏（或 `01 翻拍预处理`）保持「裁切」快速可达（因 `智能色偏修正 / 斜率` 本身提示「建议先裁掉齿孔和片边」），避免用户为了裁片边还得退回主工作台再重新进校准。
- **客观术语规范**：面向用户的界面文案全面移除带情绪色彩的「抢救」字样（如 `仅改本帧（抢救）` → **`仅本帧`** / **`单帧校准`**，`本帧独立抢救` → **`本帧独立校准`**，英文对应 `Per-Frame` / `Frame Override`），「底片建档」统一改为 **`底片校准`**，内部代码/枚举兼容保留。
- **旧工程兼容**：`!CanChooseRenderWorkflow`（v1/v2 旧工程）完整保留 `LegacyTab`（校准页签）与原有同步脚栏。

---

### 5.3 标准（默认 · Standard）管线：回归摄影师的真实视觉决策顺序

> **命名收敛**：面向用户的管线名称由「现代 · Modern」改为 **`标准（默认） · Standard`**（下拉选项呈现 `标准（默认） · 场景线性光 · 解析显像 · 浮点 DNG`；顶栏紧凑标签显示 `标准`；底层 schema 6 `render_workflow: "modern"` 与 CLI `--workflow modern/standard/native` 保持完全兼容）。

**现状问题**（[`MainWindow.axaml`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L2215-L2294)）：
- 顶部 `基础光影` 是不可折叠的纯 `TextBlock`，下方 `白平衡 / 影调 / 色调曲线` 却是 `Expander`，节奏断裂；
- `自然饱和度` 和 `饱和度` 排在 `白平衡` 之前——色偏尚未校平、动态范围尚未定型前调饱和度，逻辑顺序倒挂。

**重构后顺序（纯 UI 呈现顺序调整，不改变底层 Stage 2 数学计算与撤销语义）**：

| 顺序 | 分组（统一 `Expander.inspectorSection`） | 包含参数 | 默认展开 |
|---|---|---|---|
| **01** | **白平衡**（仅彩色卷可见） | 色温、色调、白平衡吸管、智能白平衡（条件显隐） | 展开 |
| **02** | **基础光影** | 曝光（仅负片可见；正片沿用常驻观片亮度）、反差 | 展开 |
| **03** | **影调** | 黑场、阴影、高光、白场、取黑 / 白场吸管、自动色阶 | 展开或紧凑折叠（记住用户状态） |
| **04** | **色彩**（仅彩色卷可见） | 自然饱和度（OKLCh）、饱和度 | 默认折叠（宽屏可展开） |
| **05** | **色调曲线** | M / R / G / B 曲线编辑器 | 默认折叠 |

> **脊线对齐硬约束**：将 `白平衡吸管 / 智能白平衡`、`取黑场 / 取白场` 放在滑块下方对齐的操作行（或固定右侧独立槽位），绝不让个别 `SliderRow` 因右侧多了吸管按钮而缩短轨道长度——整列所有滑块的**左端点、零点刻度、右端点与数字读数右边界在 1 物理像素内绝对垂直对齐**。

---

### 5.4 电影 DI（Cinema DI）管线：修齐「01 → 02 → 03」节点链与时间线

**现状问题**（[`MainWindow.axaml`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L2040-L2134)、[`L1400-L1441`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L1400-L1441)）：
1. **印片光脊线断裂**：`PrinterLightR/G/B` 外包 `<Grid ColumnDefinitions="*,Auto,Auto">` 放置 `−` / `+` 步进按钮，导致 R/G/B 三条滑块比上方 `印片曝光 / 印片反差` 缩短约 **48 DIP**；
2. **节点 03 双重头套娃**：`DeliveryNode`（L2115）是 `Expander`，却在 `Expander.Header` 内嵌套了带边框和底色的 `Border.diNodeHeader`，与 01/02 节点风格分裂；
3. **曲线游离于节点链之外**：源码核验（[`color-management-architecture.md`](../color-management-architecture.md#L408)）确认 Stage 2 顺序为 `色阶 → 反差 → 联合阴影与高光 → 曲线 → 饱和度`，因此 `WorkflowCurves` 物理上属于 **LUT 后阶段**，应直接收纳进 **Node 03（交付微调 · LUT 后）** 内部作为子折叠节；
4. **双 `Log 视图 (L)` 按钮**：预览工具条（L625）与 Node 02 内（L2109）各有一个 `Log 视图 (L)` 开关——保留预览工具条作为唯一监看开关（快捷键 `L` 同步），Node 02 内只保留只读信号码值摘要（`LogSignalSummaryText`）；
5. **底部时间线微工艺**：将 `DiTimelineBar` 中的 `◀ / ▶` 和缩略图角标 `⚡` 替换为矢量图标，把帧号计数紧贴导航键，将「收起 / 展开时间线」锚定右端固定槽位；缩略图选中态与键盘焦点态分层表达。

**印片光对齐方案**：
- 在 `01 印片配光 · LUT 前` 节点内，让 `印片曝光 / 印片反差 / 印片光 R / G / B` 共享同一套右侧通道网格：所有行统一预留右侧 `48 DIP` 步进槽（曝光 / 反差留空或提供 `−¼ / +¼` 档微调，保持轨道 100% 等长），窄检查器下可切换为紧贴读数下方的整齐步进行。

---

> **三模式深度细化蓝图**：标准、电影 DI 与相纸放印各自的独立布局数学、轻拟物暗房控制台及「整块预览区化作整页观片台（替代旧下拉片夹）」的完整设计规范，详见配套文档 [10-v2-three-mode-blueprints.md](10-v2-three-mode-blueprints.md)。

### 5.5 相纸放印（Darkroom）管线：打造比例协调的「单条放大机工作台」与整页观片台（方案 A）

**实测问题深挖（[`MainWindow.axaml`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L965-L1014)）**：
- **上下翻页丑且严重违反菲茨定律**：`DarkroomCarrierBar` 使用 `ColumnDefinitions="Auto,*,Auto,Auto"`，把中间的 `DarkroomCarrierButton` 设成 `HorizontalAlignment="Stretch"`，导致它在宽屏上拉成一条 **400–600 DIP 宽的巨型扁平灰条**，左边的 `◀` 和右边的 `▶` 被生生劈开半个屏幕；右侧再挤入 5 个 `11px` 小按钮，整条比例完全失调。
- **片夹印样展开看不全（裁切根因）**：`ContactGridFlyout` 写死了 `Width="520" MaxHeight="420"`，内部 `ListBox` 默认带 Fluent `ListBoxItem` 内边距（左右约 24px）+ 滚动条（8px）+ `FlyoutPresenter` 默认 `Padding="12"`，而 4 列缩略图本身已占 `4 × 116 = 464px`，叠加后必然把第 4 列右侧与底部半行截断；且每个缩略图左上角常显复选框、右上角硬贴不透明 `PanelBrush` 块，画面观感凌乱。

**重构方案**：

1. **合并双顶条 + 独立左侧 `58 DIP` 光放校样工具条（净省 ~30 DIP 垂直画布高度，彻底解放顶栏）**：
   - 合并 [`PreviewToolbar`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L607)（34px）与 [`DarkroomCarrierBar`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L965)（32px），**严禁任何中间按钮无限拉伸**；
   - 将光放专属校样工具（`校色环 / 号数`、`试条` │ `H&D`、`白边`）独立安放在复用第 0 列的 **左侧 `58 DIP` 纵向光放工具条**（`46×46 DIP` 图标+短标方格，位于原生 HWND 外、0 DIP 纵高损耗，1280×800 与 1440×900 下常规幅面照片成像尺寸零缩小）；
   - 顶部单行 `36 DIP` 工具栏只留紧凑翻页胶囊 + 通用查看 + 缩放，任何尺寸中英文皆零溢出：

   ```text
   [ ‹ ][ › ] [ 03 / 36 · 印样 ▾ ]   │  负片  裁切  除尘  │         (弹性留白 *)         │  93%  适合  100%
     (紧密成组的片夹翻页胶囊 ~220 DIP)      (查看与预处理)                                    (固定缩放区)
   ```

   - **翻页与片夹紧凑成组**：`上一帧 / 下一帧` 改用紧邻的 `26×26 DIP` 矢量箭头键（`IcoChevronLeft / IcoChevronRight`，`4 DIP` 间距，带 `scale(0.95)` 微按压触感），紧接定界宽度（`MinWidth="132" MaxWidth="200"`）的片夹胶囊按钮，彻底消灭「翻页键被劈开半屏」和「巨型拉伸灰条」；
   - **严格保留除尘上下文接管**：进入除尘模式时，单顶条无缝切换为 `DustToolbar`。

2. **片夹彻底换形态 → 「整块预览区临时化作整页观片台（Viewport Light-Table Contact Sheet）」**（详细三方案对比与零裁切分页几何见 [10-v2-three-mode-blueprints.md 第 4.1–4.3 节](10-v2-three-mode-blueprints.md#41-片夹彻底换形态三方案对比与最终定型)）：
   - 彻底拆除写死 `520×420` 的 `ContactGridFlyout` 与臃肿 `FlyoutPresenter`；单击顶栏片夹按钮 `[ 03 / 36 · 印样 ▾ ]` 时，整块预览区通过 `ContactSheetLayer`（接入现有 `UpdateManagedOverlay()` 托管层时序）临时化作居中整页观片台——**选片看整卷，放印只留一张纸**；
   - 按 `PreviewViewport.Bounds` 动态分页计算列与行，零像素纵滚、零半行裁切：`1000×700` 排 `4×3`（12 帧/页）、`1280×800` 排 `5×3`（15 帧/页）、`1440×900` 排 `5×4`（20 帧/页）；
   - 单击图片或 `Enter` 装入片夹并回到放印大图（保留缩放/平移与浮窗位置）；`Space / Ctrl / Shift` 完整支持跨页批量勾选，共享 `FilmstripSelectionModel`。

3. **底栏诚实反映「反射式 SDR」物理语义（同时保护除尘提交条）**：
   - 在相纸放印模式下，将通用 `整卷渲染：sRGB · SDR · ...` 按钮替换为只读状态摘要 **`相纸放印 · 反射式 SDR · [当前相纸名]`**（隐藏点击后全灰的 HDR 开关飞出层，且不改动工程休眠中的其他管线 HDR 配置）；
   - **工程守卫**：[`OutputToolbar`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L1324-L1335) 兼任除尘审核期的 `DustReviewStatus` + `取消` + `完成` 动作栏，重构时除尘审核态优先级必须高于放印状态摘要。

4. **右侧放大机控制台 4 段秩序与硬件级触感**：
   - **01 相纸与纸面**：相纸选择 + `应用到整卷` 按钮保持 6 DIP 间距；纸面反光滑块；黑白纸的 `中性 / 暖调 / 硒调` 改为分段切换器（Segmented Control）替代生硬 `ListBox`。
   - **02 放大机灯头 · 定时器**：保留全界面唯一暖琥珀凹槽读数（字号提升至 24–28 DIP 增强仪器锚点感）；下方 `−½ / −¼ / +¼ / +½` 四个步进键由零间距 `UniformGrid` 改为 `Grid ColumnDefinitions="*,4,*,4,*,4,*"` 精确 4 DIP 间隙；曝光时间滑块紧随其后。
   - **03 滤色头 / 多反差号数**：
     - 彩纸：`减色 YMC | 加色 RGB` 由原始 `RadioButton` 改为统一的分段开关样式（保留 `RadioButton` 分组与键盘语义）；下方 `灰条吸管 / 智能滤色 / 归零` 加 4 DIP 间隙。
     - 黑白纸：`00 / 0 / 1 / 2 / 3 / 4 / 5` 七档号数条加 2 DIP 间隙，激活档位用高亮描边 + 微亮表面表达（不再复用全局蓝色 `.primary` 抢夺导出按钮唯一主色）。
   - **04 成品微调**：沿用统一发丝线折叠节，默认折叠，标明属于「放印后独立收尾」。

5. **4 个暗房浮窗工具统一精雕**（`RingAroundWindow` / `TestStripWindow` / `GradeStripWindow` / `HdCurveWindow`）：
   - 统一 28 DIP 标题栏 + 24 DIP 矢量关闭图标（消除 raw `×`）；
   - `RingAroundWindow` 标题栏内的 `±40 / ±20 / ±10 CC` 改为轻量紧凑分段胶囊，避免挤占拖拽区；
   - [`DarkroomHdCurveView.cs`](../../src/OpenRevelare.Gui/Controls/DarkroomHdCurveView.cs#L25-L64) **彻底 Token 化**：新增 `AxisBrush / GridBrush / CurveRBrush / CurveGBrush / CurveBBrush / LabelFontFamily` StyledProperty 并绑定主题资源，响应浅 / 深主题实时切换，消灭硬编码 `Brushes.IndianRed / SeaGreen / CornflowerBlue / Gray` 与 `Typeface.Default`。

---

### 5.6 导出弹窗、图库、导入、通知与弹窗体系升级

> **完整外围表面与通知/弹窗规范**：图库卷墙、导入窗口、底片分割、整卷印样、偏好设置、2.0 欢迎引导，以及全站 5 级通知/告警/进度/阻断弹窗的精确位置与 Windows HWND 避让协议，详见配套专项文档 [11-v2-supporting-surfaces-and-feedback.md](11-v2-supporting-surfaces-and-feedback.md)。

1. **导出弹窗（[`ExportDialog.axaml`](../../src/OpenRevelare.Gui/Views/ExportDialog.axaml#L213-L265)）—— P0 消除两类 DNG 认知冲突，并为所有中间片附上「目标软件与交接说明」**：
   - 导出特殊中间格式的本质，是将 OpenRevelare 完成物理去色罩/反相后的高质量中间母版，交给更专业全面的外部软件（Lightroom / PhotoLab / DaVinci Resolve / Nuke 等）做深度后期。因此左侧 `DeliveryIntents` 拆分为 5 个互斥交付目的，**右侧面板顶部增加一块克制、客观的「目标软件与信号说明」条**（1 行适用软件 + 1–2 行编码与导入行为说明，拒绝冗长段落），同时完整保留底层全部 `ExportOptions` 契约、`PhotoLab 兼容` 与已保存预设往返：

   | 交付目的（左侧导航） | 输出格式与位深 | 面板内附「目标软件与交接说明」（客观精简版） |
   |---|---|---|
   | **1. 成品图像** | JPEG / 10-bit HEIC / 16-bit TIFF | **适用**：日常浏览、分享、印制或常规 16-bit 后期（Photoshop / Affinity / 网页与移动设备）。含全部成片调色与当前输出色域 / SDR·HDR 渲染。 |
   | **2. 外部调色 DNG** | 16-bit 线性 DNG（原 `FmtDng`） | **适用**：Lightroom Classic / Camera Raw / DxO PhotoLab（勾选「PhotoLab 兼容」）。16-bit 显示参考线性正像，保留熟悉 RAW 流程的二次微调能力。 |
   | **3. 场景线性 DNG** | 32-bit 浮点场景线性 DNG | **适用**：**Lightroom Classic / Adobe Camera Raw**（无损重调色交接）。跳过成片调色与高光滚降，按 `E/16` 与 `BaselineExposure +4 EV` 写入，导入后默认落在标准曝光附近，适合重新定白平衡与拉回高光（自动清除 PhotoLab 兼容项）。 |
   | **4. Cineon 对数 TIFF** | 32-bit 浮点 Cineon Log TIFF（无 ICC） | **适用**：**DaVinci Resolve（达芬奇）/ Baselight / Nuke** 等电影 DI 调色软件。输出标准 Cineon Printing Density（95..1023，0.002 D/code），可选「基础底片」或「含印片配光」，进入达芬奇后接 Cineon Film Log 节点或 2383 / 3513 印片 LUT 继续调色。 |
   | **5. 场景线性 TIFF** | 32-bit 浮点 ACEScg TIFF | **适用**：**Nuke / DaVinci Resolve（ACES 管线）/ Blender / VFX 与科研归档**。保留超白（`>1`）与宽色域负分量，跳过成片调色与输出锐化；在普通看图软件中显示偏暗属正常现象。 |

   - 底部「将写出」结论条用等宽标签汇总：`格式 · 位深 · 传递特性 / 色域 · 是否含成片调整 · 目标帧数`。
2. **图库（[`LibraryView.axaml`](../../src/OpenRevelare.Gui/Views/LibraryView.axaml#L152-L243)）—— 从「通用卡片墙」升级为「暗房观片台」**：
   - 卷卡封面保持大面积静谧深底衬托接触印样；
   - 标题下方以两行克制的等宽 / 细字呈现真实卷上下文（绝不虚构未存字段）：
     - 第一行：`KODAK Portra 400 · 36 帧`（主元信息）
     - 第二行：`电影 DI · 已锁定基准 · 2 帧独立校准`（工作流与校准状态，使用静音胶囊 / 圆点而非刺眼彩标）
   - 空态（[`LibraryView.axaml`](../../src/OpenRevelare.Gui/Views/LibraryView.axaml#L244-L269)）与左侧筛选栏收紧视觉体量，筛选分组改用细灰标题与更紧凑的列表节奏，去除「后台筛选表单」感。
3. **Welcome 2.0（[`Welcome20Dialog.axaml`](../../src/OpenRevelare.Gui/Views/Welcome20Dialog.axaml#L1-L20)）—— 建立产品哲学第一印象**：
   - 替换当前 19 行纯文本堆叠，改为清晰的「**1 步底片校准 → 3 条管线任选 → 专业交接**」视觉卡片布局：
     - **标准（默认）**：调整白平衡、光影与色彩，快速完成照片
     - **电影 DI**：用印片光平衡画面，挂接逐帧 3D LUT 并监看 Log 信号
     - **相纸放印**：选实测相纸，用放大机定时器、滤色头与试条完成湿暗房放印
   - 底部 1 个主动作（`5 步实景引导`）+ 1 个次动作（`直接开始`），并告知可随时在 `帮助` 菜单重看。

---

## 六、9-Pass Avalonia 设计工程实施规范（UnSlop × Emil Kowalski × Craft Floor）

| Pass | 焦点 | Avalonia 精确落地规范 |
|---|---|---|
| **1 · Spacing** | 节奏与空隙 | 统一 `2 / 4 / 8 / 12 / 16 / 24 DIP` 间距标尺；检查器左右内边距固定 `12 DIP`；节间 `8 DIP`；同排动作按钮用显式 `4 DIP` 间隙（替换所有零间距 `UniformGrid`）；7 档号数键用 `2 DIP` 间隙 |
| **2 · Color** | 无色偏与对比度 | 切换至第四节无色偏暗 / 浅双表；全站实测正文 ≥4.5:1、非文字控件边界 / 焦点 ≥3:1；彻底重构 `DarkroomHdCurveView` 使用 `DynamicResource` 驱动并支持实时换肤刷新 |
| **3 · Icons** | 100% 矢量清剿 | 在 [`Icons.axaml`](../../src/OpenRevelare.Gui/Styles/Icons.axaml) 补齐 `IcoLock`、`IcoUnlock`、`IcoFrameOverride`（单帧覆写标）、`IcoChevronLeft/Right/Down`、`IcoStatusDot`、`IcoCheck` 等 16 DIP 光学框、1.5–1.6px 统一线宽矢量路径，彻底清除 [`MainWindow.Inspector.cs`](../../src/OpenRevelare.Gui/Views/MainWindow.Inspector.cs#L71-L73) 与 [`MainWindow.axaml`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L249) 中的所有 Emoji 与原始 Unicode 符号 |
| **4 · Copy** | 客观中性的精密仪器文案 | **全面贯彻工具软件客观用词原则**：清除「抢救」等情绪化词汇（`仅改本帧（抢救）` → `仅本帧`，`本帧独立抢救` → `本帧独立校准`，英文 `Per-Frame` / `Frame Override`）；严格区分「动作」与「状态」（动作：`锁定基准`，状态：`已锁定`）；监看侧写 `Log 视图`，交付侧写 `Cineon 对数 TIFF` 并附目标软件交接说明；所有纯图标按钮补齐中英文 `AutomationProperties.Name` 与 `ToolTip.Tip` |
| **5 · Typography** | 字阶与等宽数字 | 建立 `11 / 12 / 13 / 14 / 20 / 26 DIP` 清晰层级（11=角标 / 刻度，12=元数据与辅标签，13=控件与参数行，14=节标题，20=图库 / 弹窗主标题，26=放大机定时器）；所有带正负号数值强制右对齐等宽字体（`JetBrains Mono, Consolas`）并按中英文最长值预留固定槽位，禁止 `Viewbox` 压扁文字 |
| **6 · Layout** | 画布面积、整体比例与脊线 | **可复算比例纪律**：1440×900 下扣除公共上下壳层（126 DIP）与常驻右栏（348–360 DIP）后，照片净视口占工作区宽度的 **65%（标准展开左栏）– 75%（标准折栏与暗房，净画布 1080×774，占整窗面积约 64.5–65.2%）**；顶栏与预览工具条统一 `36 DIP`、底栏 `30 DIP`、状态栏 `24 DIP`，常规控件统一 `26–28 DIP` 高度阶梯（消灭 21/24/26/32/34/46px 混杂）；**工具栏严禁中间按钮用 `*` 无限拉伸**（改用 `*` 空白隔开左右定界功能簇）；第 4 列共享 `Auto,Auto,*,Auto` 骨架；`SliderRow` 保持 `Auto,*,56` 与 `LabelColumn` 最小宽，DI 印片光预留统一 `*,48` 通道；暗房整页观片台按 `PreviewViewport.Bounds` 动态分页（4×3 / 5×3 / 5×4），零裁切 |
| **7 · Details** | 完整状态机 | 圆角收敛在 `3–4 DIP`（卡片 / 浮窗 `6 DIP`）；统一补齐所有交互控件的 `:pointerover / :pressed / :checked / :focus-visible / :disabled` 五态；透明态边框也预留 `1px` 厚度防止悬浮跳动；滚动条保持克制 `6–8px` 细轨且不遮挡滑块数字框 |
| **8 · Visuals** | 让光影与图表说话 | 相邻分组只留一条发丝线边界，严禁卡片套卡片；浮窗工具用轻盈 1px 高亮边框 + 克制阴影区分层级；用高光雪景、极暗底片、黑白银盐和高饱和片四类真实样片验证壳层不抢戏 |
| **9 · Motion** | Emil Kowalski 零偏移微交互与阻尼触感 | 采用 Avalonia `RenderTransform`（`RenderTransformOrigin="50%,50%"`，零布局偏移）与 `BrushTransition` / `DoubleTransition`，为滑条、按钮、分段器与暗房器械注入克制、可中断的物理微动效（详见第 6.1 节），同时严守「实时画面与采样 0ms 直出、尊重减少动态偏好」铁律 |

### 6.1 滑条、按钮与精密控件微动效规范（Emil Kowalski × Avalonia 落地细则）

> **设计原则**：专业暗房软件的动效不是花哨的入场动画，而是**「机械阻尼感与操作回馈」**——所有变换只作用于后布局合成层（`RenderTransform`、`Opacity`、`Background`/`BorderBrush`），**绝不改变 `Width / Height / Margin / Padding`**，确保零布局抖动（Zero Layout Shift）与 60/120fps 顺滑度。

| 控件 / 交互场景 | 动效机制（Avalonia 实现） | 时长与缓动 | 体验价值 |
|---|---|---|---|
| **滑条手柄（`SliderThumb`）悬停与拖拽** | `TransformOperationsTransition` on `RenderTransform`：默认 `scale(1.0)` → `:pointerover` `scale(1.10)` + 边框高亮 → `:pressed`（拖拽中）`scale(1.18)` + 柔和外环微光 / 轨道亮度微提；松手回弹 `scale(1.0)` | 进入 `90ms` / 拖拽 `70ms` / 松手 `140ms`，`CubicEaseOut` | 拖动参数时手指/指针能清晰「捏住」游标，有精密旋钮阻尼感，且绝不挤压相邻行 |
| **滑条双击复位 / 归零反馈** | 双击标签或点击归零时，数字读数框与 `ZeroTick` 零点刻度做一次短暂的柔和强调闪烁（边框/前景亮度脉冲），而画面渲染本身保持 **0ms 立即生效** | `160–180ms` 淡出，`CubicEaseOut` | 明确确认「已精准回到中性零点」，避免用户怀疑双击是否触发 |
| **滑条已修改状态标（`:modified`）** | 标签左侧 4px 静音圆点或标签前景亮度通过 `DoubleTransition` / `BrushTransition` 平滑显现；数字槽默认透明、悬停/聚焦平滑浮现深色输入凹槽 | `120ms`，`CubicEaseOut` | 扫视面板即可一眼区分哪些参数偏离了默认值，静息态干净克制 |
| **普通按钮 / 主按钮 / 步进键（`−½`、`+¼`、`00–5`）** | `:pointerover` 背景与描边平滑过渡；`:pressed` 叠加 **`scale(0.97)`**（小尺寸步进/图标键 `scale(0.95)`）微按压下沉感，松手瞬时弹回 | Hover `100ms` / Press `55ms` / Release `130ms`，`CubicEaseOut` | 彻底消除桌面按钮「贴图僵硬感」，赋予按键实体机械微动触感 |
| **分段切换器（`图库｜修片`、`示波器`、`YMC｜RGB`、`整卷｜单帧`）** | 选中态底槽/下划线透明度与背景色平滑过渡；切换时文字字重与前景色柔和过渡，边框厚度预留 1px 不跳动 | `130–150ms`，`CubicEaseOut` | 像拨动精密仪器的定位档位开关，状态切换明确而安静 |
| **放大机定时器（`TimerWell`）步进脉冲** | 点击 `−½ / −¼ / +¼ / +½` 档时，琥珀读数或凹槽内缘微弱提亮后迅速回落（数值本身立即跳变，不做数字滚动延迟） | `140ms` 淡回，`CubicEaseOut` | 呼应暗房实体电子定时器的微秒级读数确认感 |
| **折叠节（`Expander`）与暗房浮窗显隐** | 箭头 `rotate(0deg ↔ 90deg)`（`160ms CubicEaseOut`）+ 展开正文轻量 `Opacity` 淡入（`110ms`）；4 个暗房浮窗在 **`UpdateManagedOverlay()` 完成之后**做 `120ms` 透明度显现 | `110–160ms`，`CubicEaseOut` | 消除生硬闪现，同时严守 Windows 原生 HWND Airspace 时序安全 |
| **严格禁止动效的区域（0ms 直出）** | 预览图缩放/平移、实时滑条图像重算、直方图/波形图数据刷新、框选/裁切/除尘笔刷光标跟随 | **0ms（立即响应）** | 绝不让任何补间拖慢摄影师的手眼闭环；并全局响应系统减少动态（Reduced Motion）设置 |

---

## 七、四阶段可执行实施计划与工程守卫

### 7.1 阶段拆分（低风险递进，每阶段独立构建、测试与视觉对比）

| 阶段 | 核心目标 | 主要涉及文件 | 阶段验收门禁 |
|---|---|---|---|
| **Phase 1：地基、动效语言与去糙（Foundations）** | 切换无色偏中性灰 Token 体系、清理死 Token、100% 矢量图标清剿（零 Emoji / Unicode）、`DarkroomHdCurveView` 主题化、统一分组头与间距标尺、统一全屏唯一 `.primary` 主色纪律、落地 `SliderRow` 与按钮/分段器的零偏移微动效规范（含 Reduced Motion 开关） | `App.axaml`、`Styles/Workspace.axaml`、`Styles/Dialogs.axaml`、`Styles/Icons.axaml`、`Controls/SliderRow.axaml(.cs)`、`Controls/DarkroomHdCurveView.cs`、`Views/MainWindow.Inspector.cs` | 暗 / 浅双主题对比度核查通过；动态切主题 H&D 曲线即时刷新；滑条手柄缩放与按钮按压零布局偏移；零 Emoji / 原始字符残留；`LocalizationParityTests` 通过 |
| **Phase 2：骨架与操作顺序（Workspace IA）** | 第 4 列抽取常驻示波器（`Auto,Auto,*,Auto`）让 `底片校准` 全程可见示波器并显示信号阶段；顶栏采用单线因果导航（`[图库] │ [● 底片校准] ▸ [管线 ▾]`，去冗余「修片」、收起 `? 引导`、消除双入口）；管线显示名由「现代」收敛为 **`标准（默认）`**、由「底片建档」收敛为 **`底片校准`**；全界面「抢救」措辞收敛为客观术语（`仅本帧` / `本帧独立校准`）；`底片校准` 4 步统一发丝线语法与范围回显；`标准` 管线调整为 `白平衡 → 光影 → 影调 → 色彩 → 曲线` 顺序 | `Views/MainWindow.axaml`、`Views/MainWindow.axaml.cs`、`Views/MainWindow.Inspector.cs`、`Views/MainWindow.Responsive.cs`、`Views/MainWindow.Onboarding.cs`、`Assets/i18n/*.json` | 校准 ↔ 三管线往返切换不丢示波器类型 / 高度 / 编辑目标 / 撤销栈；旧工程（`!CanChooseRenderWorkflow`）与正片观片亮度不受破坏；`PhaseB2UiContractTests` 更新并通过 |
| **Phase 3：专精仪器打磨（DI & Darkroom）** | `Cinema DI`：统一 01/02/03 节点头、修齐 R/G/B 印片光脊线、合并重复 Log 开关、`WorkflowCurves` 归位 Node 03、时间线去原始符号；`Darkroom`：合并双顶条回收 ~30 DIP 并改为紧密成组的片夹翻页胶囊（消灭 500px 拉伸条与劈开的 `◀/▶`）、重构片夹展开为视口自适应 4/5 列观片抽屉（清零 `FlyoutPresenter` / `ListBoxItem` 多余内边距彻底解决裁切）、重构放大机定时器 / YMC-RGB 分段器 / 7 档号数条间距、统一 4 个浮窗 28 DIP 标题栏、反射 SDR 底栏（保护除尘审核条） | `Views/MainWindow.axaml`、`Views/MainWindow.Darkroom.cs`、`Views/MainWindow.WindowsPresentation.cs`、`Styles/Workspace.axaml` | 多浮窗 + 白边 + 自适应片夹抽屉 + 裁切 + 除尘交替开关无 Windows HWND 遮挡错乱；1280×800 / 1440×900 下片夹展开全部列与行完整无裁切；印片光 R/G/B 轨道 1px 内对齐；`DarkroomWorkbenchTests` 全通过 |
| **Phase 4：外围表面、通知体系与视觉回归（Surface Elevation）** | 按 [`11-v2-supporting-surfaces-and-feedback.md`](11-v2-supporting-surfaces-and-feedback.md) 落地：`ExportDialog` 5 类交付目的与目标软件交接说明、`LibraryView` 观片台卷墙与筛选栏减噪、`ImportDialog` / `SplitDialog` / `ContactSheetDialog` / `PreferencesDialog` 统一间距与提交语义、`Welcome20Dialog` 三管线引导、5 级通知/告警横幅折叠与 `RollProgressCard` 锚点定型；扩展 `devtools/gui-preview` 覆盖 2.0 全部 5 大工作台（图库 / 校准 / 标准 / DI / 暗房）与核心弹窗双主题回归截图 | `Views/ExportDialog.axaml(.cs)`、`Views/LibraryView.axaml`、`Views/ImportDialog.axaml`、`Views/Welcome20Dialog.axaml`、`Views/MainWindow.axaml`、`Assets/i18n/*.json`、`devtools/gui-preview/*` | 全部 5 种交付意图有效 `ExportOptions` 回归一致；多告警并存时单条壳层横幅不挤压照片；2.0 全套暗 / 浅 × 中 / 英 × 1280×800 / 1440×900 视觉截图复核通过；全解测试零警告零失败 |

### 7.2 不可破坏的工程硬约束（Codex × Gemini 联合确认）

1. **Windows 原生 HWND Airspace 铁律**：Avalonia 的 `ZIndex` 无法盖过原生预览子 HWND。任何工具条、迁移提示与告警条必须停留在原生视口外的壳层行；所有浮窗 / 印样网格 / 白边 / 裁切 / 引导必须**继续统一走 `MainWindow.Darkroom.cs` 的 `UpdateManagedOverlay()` 聚合开关**，关闭单个浮窗时绝不可在仍有其他浮窗或白边开启时过早恢复原生预览。
2. **除尘审核上下文优先级**：简化相纸放印底栏时，必须保留 [`MainWindow.axaml`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L1327-L1334) 的 `DustReviewStatus / DustCancelBtn / DustApplyBtn` 独占显示权。
3. **零核心算法与工程格式破坏**：本轮优化严格限定在 GUI 表现层与操作流编排，不改变 Core 色彩数学、Schema 6 序列化、`EffectiveFrameParameters` 投影、撤销事务边界与两类 DNG / Cineon 导出文件契约。
4. **验证矩阵与测试门禁**：每阶段必跑 `dotnet build OpenRevelare.sln -c Release -warnaserror`、`PhaseB2UiContractTests`、`DarkroomWorkbenchTests`、`LocalizationParityTests`，并在 `1280×800`、`1440×900`、`1920×1080` 及 `100% / 125% / 150%` 缩放下用 `devtools/gui-preview` 做前后截图并排复核。

---

## 八、已拍板定稿的关键确认项（全部锁定）

1. **色彩基调（已确认）**：暗色主题完全切换为第 4 节的 **0 彩度纯暗房石墨灰**（`#141414 / #191919 / #1E1E1E / #242424`，`ControlOutlineBrush #7C7C7C` ≥3.1:1）。
2. **标准管线参数顺序（已确认）**：按第 5.3 节重排为 **白平衡 → 基础光影 → 影调 → 色彩 → 色调曲线**。
3. **实施切片（已确认）**：按 **Phase 1 → Phase 2 → Phase 3（可拆 3A DI / 3B 暗房）→ Phase 4** 逐阶段推进并逐阶段执行编译、契约测试与 `devtools/gui-preview` 视觉验收；详细交接入口见 [12-v2-round2-implementation-handoff.md](12-v2-round2-implementation-handoff.md)。
