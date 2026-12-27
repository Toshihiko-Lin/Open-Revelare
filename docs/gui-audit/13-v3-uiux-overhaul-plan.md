# OpenRevelare v3 UI/UX 大刀阔斧重构总纲（已定稿 · 1A / 2A / 3A / 4A）

> **状态**：已定稿实施基线（用户于 2026-12-27 拍板锁定 `1A · 2A · 3A · 4A`）  
> **联合诊断与设计**：Gemini 4（视觉导演 · 实渲染目检 · 产品哲学 · 架构裁决） × Codex `gpt-6.3-astra` · `high`（三路只读代码取证 · 300+ 行号定位 · WCAG 数学核算 · Avalonia 11 平台边界核验）  
> **基线提交**：`HEAD 152d8e6`（Round-2）  
> **方法论**：`heydamir/unslop`（9-Pass 反模版化） · `emilkowalski/skills`（`emil-design-eng` 光学对齐与微交互） · **Gemini Frontend Design**（视觉世界承诺与焦点节制） · `ui-ux-pro-max`（双主题对比度与 Avalonia 工程规范） · `impeccable`（Operate 模式 · `distill` 极简裁切 · Nielsen 10 启发式 · 认知负荷 ≤4）

---

## 一、已锁定的四大核心架构拍板（不可回退）

| 编号 | 决策域 | 已锁定方案 |
|---|---|---|
| **1A** | **视觉主色革命（退役企业蓝）** | 彻底退役 `#2E66A0` 企业 Windows 蓝（含 `SystemAccentColor*` 覆盖）。全局采用 **0 彩度纯暗房石墨灰（`R=G=B`） + 高对比无彩色单主按钮（Dark `#EAEAEA / #191919`，Light `#202020 / #F5F5F5`） + 克制暖琥珀仪器强调（Dark `#E7B477`，Light `#7A4419`）**，与软件自身最强视觉资产（`NEGATIVE CONVERSION BY Revelare` 接触印样与暗房定时器）彻底统一。 |
| **2A** | **相纸放印校样工具形态** | 彻底拆除 80% 空置的左侧 `58 DIP` `DarkroomToolRail` 与互相遮挡的 4 个默认悬浮窗，改为预览下方**真实让出布局空间的 `ProofingDock` 下沉式校样抽屉**（零 Windows HWND Airspace 冲突；保留多屏专业用户按需分离窗口能力）。 |
| **3A** | **导航与菜单壳层分步现代化** | **Wave 1** 先将固定水平壳层从 `132 → 96 DIP`（合并 `OutputToolbar + StatusBar` 为 `28 DIP` 统一底轨；将 Win98 `(F)(E)(V)(S)(H)` 助记符菜单收口为紧凑 `≡` 应用菜单，保留 `Alt` 可达性与 macOS `NativeMenu`）；**Wave 5** 再落地 Windows/macOS `ExtendClientAreaToDecorationsHint="True"` 融合标题栏（Linux 保持原生装饰）。 |
| **4A** | **分波实施与独立验收节奏** | 按 **Wave 1（地基与壳层减负）→ Wave 2（重复清剿与状态统一）→ Wave 3（核心工作台深度仪器化）→ Wave 4（图库与统一弹窗套件）→ Wave 5（平台原生抛光）** 分批次派发 Codex，每波独立执行 `dotnet build -c Release -warnaserror`、自动化测试、diff 审查与 `devtools/gui-preview` 视觉验收。 |

---

## 二、核心诊断摘要（打破「Python 原型感」与「无重点」）

1. **表单基因残留**：`SliderRow.axaml:70` 注释直写 `复刻 Python _make_row 布局`；`LibraryView.axaml` 用原始方框 `CheckBox` 堆侧栏；C# 构建弹窗与 AXAML 弹窗样式漂移。
2. **20+ 同权重线框按钮抢戏**：`.detent / .darkroomToolTile / .carrierCapsule` 的 `#7C7C7C` 亮灰框叠加普通按钮描边、全宽 `下载 Deep-WB` 行与 6 个采样/自动大按钮；亮蓝 `导出当前帧…` 在校准、裁切、除尘期间仍高调常亮。
3. **同屏重复入口与 12 处同步债务**：标准/DI 构图页存在 **5 对完全相同的按钮**（裁切 + 4 向旋转/翻转）；校准同屏双 `预览遮罩`、双 `OnRestoreBaseline`、顶底多处锁定/退出；4 个工作台各自挂全宽 `下载 Deep-WB`；暗房印样 3 处显式退出；批量同步散落 12 处入口；主题切换在 `视图` 与 `设置` 双菜单重复。
4. **壳层失控与关键缺陷**：固定水平栏实际占 **132 DIP**；默认 `ViewerBrush="#5E5E5E"` 与 `#191919` 冲突达 `2.71:1`；`纸面反光` 在 0% 时因 `#141414` 槽底贴在 `#1E1E1E`（仅 `1.06:1`）且缺 `IsSharedSizeScope` 导致轨道“隐身”；DI 印片光 `0.0` 与曝光 `0.00` 小数点错位；`FilmSelectionBar` 无选帧仍留 34px 空壳；打开卷后状态栏仍留「打开一张负片开始」；除尘按住对比覆写 `_dustView`；红外除尘在未装 PURENeg 时误把取消标成「取消下载」。

---

## 三、全局视觉系统与四级按钮规格（Wave 1 核心契约）

### 3.1 严格 0 彩度中性灰 + 暖琥珀仪器令牌（WCAG 核验基线）

| Token | Dark（石墨暗房） | Light（档案纸灰） | 用途与说明 |
|---|---|---|---|
| `BgBrush` / `AppBackgroundBrush` | `#141414` | `#E7E7E7` | 全局最底层 |
| `ChromeBrush` | `#191919` | `#EEEEEE` | 顶栏、统一 28 DIP 底栏 |
| `PanelBrush` / `DarkroomPanelBrush` | `#202020` | `#F5F5F5` | 检查器、侧栏主面 |
| `Panel2Brush` | `#252525` | `#EBEBEB` | 胶片栏、次级底面 |
| `ElevatedBrush` | `#303030` | `#FFFFFF` | 弹层、浮面 |
| `ControlBgBrush` | `#2B2B2B` | `#E5E5E5` | L1 Surface 控件默认面 |
| `ControlHoverBrush` / `ControlPressedBrush` | `#353535` / `#404040` | `#DEDEDE` / `#D6D6D6` | 90ms 明度反馈（无高频几何跳动） |
| `GrooveBrush` / `ScopeBgBrush` | `#171717` / `#141414` | `#E1E1E1` / `#ECECEC` | 输入凹槽、分段轨道、示波器 |
| `ViewerBrush`（新默认） / `PreviewMatBrush` | `#262626` | `#D8D8D8` | 低对比暗房观察底托（保留 `#5E5E5E` / 18% 灰 / 纯黑 `#101010` 专业选项） |
| `TextPrimaryBrush` / `TextBrush` | `#EAEAEA` | `#202020` | 主文字（对面板 ≥13.5:1） |
| `TextSecondaryBrush` / `TextDimBrush` | `#C2C2C2` | `#454545` | 标签与次级操作 |
| `TextMutedBrush` / `TextMuteBrush` | `#B0B0B0` | `#595959` | 辅助可读文字（在最深按压面 ≥4.78:1） |
| `TextDisabledBrush` | `#787878` | `#898989` | 禁用态 |
| `ReadoutBrush` | `#D8D8D8` | `#303030` | 等宽数值读数 |
| `PaneDividerBrush` / `BorderSoftBrush` / `BorderBrush2` | `#363636` / `#2D2D2D` / `#404040` | `#CDCDCD` / `#DDDDDD` / `#C8C8C8` | 区域分隔、分组细线、弹层外缘 |
| `ControlOutlineBrush`（装饰） | `#454545` | `#C5C5C5` | 弱装饰边缘，告别亮灰笼格 |
| `EssentialOutlineBrush`（必要） | `#9A9A9A` | `#666666` | 输入框/必要边界（对按压面 ≥3.68:1） |
| `SurfaceHighlightBrush` / `WellShadowBrush` | `#0FFFFFFF` / `#30000000` | `#80FFFFFF` / `#10000000` | 1px 抬升上缘高光 / 凹槽顶阴 |
| `TrackBaseBrush` / `TrackFillBrush` | `#595959` / `#A0A0A0` | `#B7B7B7` / `#616161` | 滑轨底轨与有效区（彻底根治 0% 轨道隐身） |
| `ThumbFaceBrush` / `ThumbRimBrush` | `#E5E5E5` / `#151515` | `#444444` / `#FFFFFF` | 光学游标 |
| `PrimaryBgBrush` / `PrimaryFillBrush` / `DarkroomPrimaryBrush` | `#EAEAEA` | `#202020` | L3 唯一主动作（14.6:1 / 14.9:1） |
| `PrimaryHoverBgBrush` / `PrimaryPressedBgBrush` | `#FFFFFF` / `#D6D6D6` | `#121212` / `#303030` | 主按钮悬停与按压 |
| `PrimaryInkBrush` | `#191919` | `#F5F5F5` | 主按钮前景 |
| `AccentBrush` / `AccentTextBrush` / `TimerInkBrush` | `#E7B477` | `#7A4419` | 暖琥珀仪器强调（≥5.4:1） |
| `AccentHoverBrush` / `FocusRingBrush` / `FocusBrush` | `#F2C58E` | `#69380F` | 琥珀悬停与 2 DIP 键盘焦点环 |
| `AccentSoftBrush` / `AccentFgBrush` | `#19E7B477` / `#191919` | `#147A4419` / `#FFFFFF` | 小面积选中底色 / 有色填充前景 |
| `TimerWellBrush` | `#111111` | `#222222` | 放大机定时凹槽（浅色亦保深槽） |
| `WarnBrush` / `ErrorBrush` / `SuccessBrush` | `#F1C96B` / `#F18B88` / `#8BCCAA` | `#785400` / `#A12D30` / `#216C43` | 语义状态色（必配文字或图标） |
| `SystemAccentColor*` | `#E7B477` 系 | `#7A4419` 系 | 防止 Fluent 未覆写控件泄漏默认蓝 |

### 3.2 四级按钮层级

- **L0 `.ghost`**：透明无框，悬停柔和中性面（撤销/重做、缩放、关闭、内联吸管、面板折展）。
- **L1 `.surfaceAction`**：`ControlBgBrush` + 极轻上缘高光，**无高对比灰框**（普通操作、采样、重置）。
- **L2 `.tonal`**：`AccentSoftBrush` + `AccentTextBrush`（活动工具、当前作用域、同步按钮）。
- **L3 `.primary`**：高对比无彩色实心（**同屏至多 1 个事务终结动作**；日常连续修片允许 0 个 L3 主按钮）。

---

## 四、五大实施波次（Wave 1 → Wave 5）详细范围与验收门禁

### Wave 1：视觉地基、壳层减负（132 → 96 DIP）与精密 `SliderRow`
- **目标文件**：`App.axaml`、`Styles/Workspace.axaml`、`Styles/Dialogs.axaml`、`Controls/SliderRow.axaml(.cs)`、`Views/MainWindow.axaml(.cs)`、`Views/MainWindow.Responsive.cs`、`Views/MainWindow.NativeMenu.cs`、`Views/MainWindow.PureNeg.cs`、`Services/Settings.cs`、相关 i18n 与 UI 契约测试。
- **核心交付**：
  1. 全面落地 1A 无色偏石墨 + 暖琥珀双主题令牌与 4 级按钮体系，移除 `.detent / .darkroomToolTile / .carrierCapsule` 的亮灰 `#7C7C7C` 笼格描边，同步更新 `Dialogs.axaml` 勾选符前景色与 `SystemAccentColor*`。
  2. 默认 `ViewerBrush` 切至 `#262626`（Dark）/ `#D8D8D8`（Light），保留既有用户自定义与 `#5E5E5E` / 18% 灰 / 纯黑 `#101010` 切换。
  3. 合并 `OutputToolbar`（34 DIP）与 `StatusBar`（26 DIP）为唯一 **`28 DIP` 全局底轨**（常态左显非交互「已保存」或可点「重试保存」、中显实时状态且修正开卷后的脏提示文案、右显输出渲染摘要与任务中心；除尘/裁切审核态复用右下角提交区），同时 `PreviewToolbar`、`FilmRailHeader`、`InspectorHeader` 统一 `32 DIP`，使固定水平壳层由 **132 → 96 DIP**。
  4. 顶栏将 `文件(F) 编辑(E) 视图(V) 设置(S) 帮助(H)` 收敛为左上角紧凑 `≡` 应用菜单（保留完整五组子菜单、键盘快捷键与 Windows `Alt` 可达性，去除 `视图`/`设置` 重复主题切换，macOS 保留 `NativeMenu`）。
  5. 精密化 `SliderRow`：采用 `TrackBaseBrush #595959` 根治 0% 轨道隐身；统一轨道/中心填充/零点刻线/Thumb 绘制层序；`8×12` 光学游标（外层保留 `ThumbSize=16` 命中区）；支持读数水平拖动微调（Scrub）+ 单击输入 + `Esc` 回退；Darkroom 面板补齐 `Grid.IsSharedSizeScope="True"`。

### Wave 2：同屏重复入口全量清剿、统一状态机与 `SyncController`
- **核心交付**：
  1. 清除标准/DI 同屏 **5 对重复构图按钮**（撤销预览栏常驻 4 向旋转/翻转，移除 `InspectorTabs` 中的「构图光学」页签，仅保留 **`调整 | 信息`** 两签；裁切与方向归裁切模式，遮罩与 LCC 归校准，镜头校正归调整底部折叠节）。
  2. 建立 `WorkspaceStage` × `ActiveTool` 派生的 `ShellPresentation`，**落实同屏唯一上下文主动作**（日常连续修片导出按钮降为低权重 `导出 ▾`，校准/裁切/除尘期间由提交动作接管 L3 主权重；删除单子项 `HistoryOverflowButton`，批量结果归任务中心独占）。
  3. 删除全站 **4 条独立 `下载 Deep-WB` 行** 与除尘叠放下载按钮，上线统一状态化 **`SmartActionButton`**。
  4. 清理校准双 `预览遮罩`、解耦 `BaselineScope` 与破坏性 `OnRestoreBaseline`、统一校准锁与完成流程；清理 `InfoPage` 重复文件名与导出印样按钮；修复 `FilmSelectionBar` 无选择空占位。
  5. 收敛 **12 处散落同步入口** 至唯一 `SyncController`（底部 `同步… ▾` 明确展示来源、内容与真实目标帧数）。

### Wave 3：六大核心工作台深度仪器化
- **Wave 3A（共享示波器 + 底片校准 + 标准 + 电影 DI）**：
  - 扁平化 `ScopeMonitor`（去嵌套外框、专用溢出图标、按工序智能默认高度）；
  - `CalibrationBench` 改为 `Primary → Verify → Fine-Tune`（结构化 3 位小数密度读数表前置，翻拍准备默认折叠带摘要）；
  - `DevelopInspector` 合并光影连续脊线，吸管内联标签列与标题行，曲线通道入标题；
  - 电影 DI 上线 `DiSignalNavigator` + 小数点精确对齐的 `PrinterLightDeck`（R/G/B 仅用字母标识，移除 `ChannelMark` 彩条）+ `02 印片胶片` 三态 + 极净 `ShotStrip`。
- **Wave 3B（相纸放印 + 除尘与裁切上下文模式）**：
  - **2A 落地**：彻底拆除 `58 DIP DarkroomToolRail`（左列归零）与 4 个默认重叠浮窗，上线预览下方让出真实布局空间的 **`ProofingDock`**（曝光试条 / 号数试片 / 校色环 / H&D 反射曲线，多屏可分离）；
  - 一体化放大机曝光头（琥珀秒表 + `−/+` 与 `¼|½` 步长）与一体化 `00–5` 半档多反差号数轨；顶栏统一轻形态；`ContactLightTable` 全视口铺开且仅留 1 个 `← 返回放印`；
  - 除尘与裁切切换 Column 4 为实时 `ContextToolInspector`（不再灰掉 348px 死栏），共用右下角 `ContextCompletionBar`，迁移训练包至高级/偏好设置，修复按住对比覆写 `_dustView`、红外取消标签误判与窄屏截断警告。

### Wave 4：统一弹窗套件 `DialogShell` 与外围模块重塑
- 演进 `DialogLayout` 为统一 `DialogShell`（`Compact / Form / Navigation / Workbench`）与公共控件（`NavigationRail`、`FacetRow`、`SettingRow`、`SegmentedChoice`、`DisclosureRow`、`OutputSpecBar`、`RollMetadataEditor`）。
- 导出、偏好设置、设备校准与试条队列用中性底色和细边框标示选中行，保留键盘焦点环。图库筛选用中性底色和半粗体，卷卡仅显示胶片文字标签，均无左侧彩条。
- 逐一重构：`LibraryView`（筛选、卷卡、网格与列表，找不到工程时可重新定位）、`ImportDialog`（动态文件列表 + 四段视觉胶片选择器 + 单行光学披露）、`SplitDialog`（四作用域彻底分离 + 切片器视觉）、`ExportDialog`（中性整行选中态 `DeliveryRail` + 三组决策 + 醒目 `OutputSpecBar` + 安全色域切换）、`ContactSheetDialog`（版式与卷信息）、`PreferencesDialog`（4 分类 + 磁盘主视觉 + 草稿与即时清理隔离）、`DeviceCalibrationDialog`（诚实四层状态 + 相机/扫描仪分台）、`Welcome20Dialog`（底片校准 → 冲印 → 导出，提供「查看引导」和「开始使用」，不嵌入用户样片）、`SyncDialog`（标准复选框）、`RollInfoDialog / DustTrainingExportDialog / SaveFailureDialog`。

### Wave 5：平台原生抛光与深化
- Windows / macOS `ExtendClientAreaToDecorationsHint="True"` 融合 36 DIP 标题栏（保留 Snap Layout、拖拽区、macOS 交通灯与 Linux 原生回退）；大图库虚拟化与高分校样细节深化。

---

## 五、每波验收门禁

1. `dotnet build OpenRevelare.sln -c Release -warnaserror` 零警告零错误；
2. 全量相关单元测试 + 全解回归测试 100% 通过；
3. `devtools/gui-preview` 生成 Dark / Light × 中 / 英 × `1280×800 / 1440×900` 实渲染截图并由 Gemini 逐张目检确认无裁切、无重叠、无 HWND Airspace 违规。
