# OpenRevelare 2.0 · Round-3 联合 UI/UX 深度审计与实施交接单（Handoff）

> **交接日期**：2026-12-29  
> **审计基线**：`HEAD b8612cc`（含 `259222d` 与 `1e19270` 全部 2.0 特性）· **框架**：.NET 8 / Avalonia 11.2.3 / SkiaSharp  
> **审计方法**：**Gemini 视觉总监目检**（12+ 张最新渲染暗/亮色截图）× **Codex `gpt-6.3-astra · high` 三路并行只读审计**（源码取证、Avalonia 无头像素实测、WCAG 2.2 AA 对比度计算、82 处说明文案清点、220+ GUI 契约核查）  
> **设计标准融合**：[heydamir/unslop](https://github.com/heydamir/unslop) · [emilkowalski/skills](https://github.com/emilkowalski/skills)（`emil-design-eng`）· Gemini Frontend Design（沿用 [10-v2-three-mode-blueprints.md](10-v2-three-mode-blueprints.md) 摄影工作台方向）· `ui-ux-pro-max`（Avalonia + WCAG 2.2 AA）· `impeccable`（Operate + Experience）  
> **用途**：供新会话窗口**零失真接管**，在用户确认第 2 节的 4 个待定决策后，直接按 **Wave 0 → Wave 4** 拆分 Spec 派发 Codex 落地并独立验收。

---

## 一、仓库快照与审计证据索引

- **仓库路径**：`e:\Self-host_Project\open-revelare`（Windows / PowerShell 5.1；串联命令用 `;` 并检查 `$LASTEXITCODE`，禁止 `&&`/`||`）
- **Git 基线**：`HEAD b8612cc262f3c243b0b4311604948af8ab1c5059`
- **工作区状态**：
  - `src/` 与 `devtools/` **零修改**（本次 3 路 Codex 审计均在独立 worktree 只读执行，且所有临时 worktree 与 `codex/*` 分支均已清理删除）。
  - 根目录存在用户本轮审计之前已有的 16 个文档类未提交改动（`README*.md`、`CHANGELOG.md`、`docs/gui-audit/README.md`、`src/OpenRevelare.Gui/Assets/docs/*.md` 等），**实施新波次时请勿覆盖或回滚用户这些文档改动**。
  - 本交接单为本次会话唯一写入仓库的文件：`docs/gui-audit/17-v2-round3-uiux-audit-handoff.md`。
- **完整原始审计材料（按需查阅，位于本地会话目录，不入 Git）**：
  - 汇总报告：`C:\Users\Junyan_Lin\.gemini\antigravity\brain\c61577ed-7469-402b-89d4-a2d84b8e09a0\v2_joint_uiux_audit.md`
  - Codex Track 1 全文（LUT 窗口 + 55 项隐性能力 + 82 处生硬文案）：`C:\Users\Junyan_Lin\.gemini\antigravity\brain\c61577ed-7469-402b-89d4-a2d84b8e09a0\scratch\track1_report.md`
  - Codex Track 2 全文（设备校准中心 + ColorChecker 24 + 底片校准站）：`C:\Users\Junyan_Lin\.gemini\codex-castor\tasks\audit-v2-calibration-ui\report-r1.json`
  - Codex Track 3 全文（三模式精确比例 + HDR + 14 小模块 + GUI 契约）：`C:\Users\Junyan_Lin\.gemini\antigravity\brain\c61577ed-7469-402b-89d4-a2d84b8e09a0\scratch\track3_report.md`
  - `b8612cc` 基准渲染截图（13 张工作区 + 46 张全弹窗暗/亮色）：`C:\Users\Junyan_Lin\.gemini\antigravity\brain\c61577ed-7469-402b-89d4-a2d84b8e09a0\scratch\renders-v2-audit\` 与 `renders-dialogs\`

---

## 二、开工前需确认的 4 项产品决策（若用户未提前指定，新会话首轮确认）

| # | 决策点 | 推荐默认选项 | 影响范围 |
|---|---|---|---|
| **Q1** | **实施推进顺序** | **推荐**：先 `Wave 0（5 项 P0）`，随后按 `Wave 1 → 2 → 3 → 4` 推进（也可按需将 `Wave 0+1` 或 `Wave 2` 提前） | 排期与每波验收粒度 |
| **Q2** | **HDR 单一数据源（SSOT）收口** | **推荐**：彻底移除标准模式 `光影` 节头和底部状态栏里的重复 HDR 开关/滑块，统一收口到顶部 `HDR +2.3 ▾`（标准节头仅可留只读 `HDR +2.3 ↗` 或彻底清零），同步迁移 `HdrQuickControlsTests` | `MainWindow.axaml`、`HdrQuickControlsTests.cs` |
| **Q3** | **外部 PQ 印片 LUT 确认策略（P0-5）** | **待拍板**：(A) HDR 监看下导入外部 PQ 模拟拷贝片 `.cube` **仍强制要求确认 SDR 派生**（卡片前置标 `PQ · 需 SDR 副本`）；或 (B) **仅 SDR 监看时要求派生确认**，HDR 监看下已完整声明的 PQ `.cube` 可直接应用 | `PrintLutMetadata.cs`、`MainViewModel.Roll.cs`、`StockDeck` |
| **Q4** | **Cinema DI `1280×800` 默认时间线策略** | **推荐**：`1280×800` 常规模式下默认将时间线折为 `28px` 传输条 + 控制台略收紧至 `232px`（用户手动展开偏好永久记忆），换取 3:2 实际画面面积 **+90%**（`453×302 → 624×416`） | `MainWindow.CinemaLayout.cs`、`R2WaveEThreeModesTests.cs` |

---

## 三、核心诊断摘要与设计健康分（Nielsen 10 启发式：28.5 / 40）

OpenRevelare 2.0 具备极高的专业摄影辨识度（暗房放大机/琥珀定时器/相纸、电影 DI 印片光轮与节点图、密度计、导入页 4 色块底片类型卡），**不是通用 AI 模板界面**。当前三大系统性问题：
1. **“成品外壳 + 隐形能力”**：55+ 项已实现的高价值能力藏在静态外观、右键菜单、Shift/双击或 Tooltip 中（尤其 LUT 自定义 `.cube` 导入、分支规格、子文件夹自动分类、放大机 7 处可交互部件、示波器溢出阈值、曲线/除尘手势）。
2. **“2.0 新功能直接叠旧容器 → 比例失衡与视觉碰撞”**：HDR 出现 **5 处开关 / 3 处滑块** 且 `光影`/`白平衡` 节头按钮紧贴 Expander 折叠箭头 `v` 被误读为下拉菜单；Cinema DI `1280×800` 视口仅占 **29.63%**（3:2 实图 **13.36%**），Focus 模式下 LUT 画廊仅剩 **15–31 px**；暗房 Meter 报错撑到 **881 px / 240 px 视口** 把报错原因与重选按钮推出屏外；ColorChecker 24 纵向溢出 **3.33×（1,678 / 504 DIP）**；设备校准页混入 **7 个原始 OS Emoji** 且 ColorChecker 卡片排版错误居中。
3. **“架构级状态/校验漏洞”**：存在 **5 项真实 P0 缺陷**，必须优先修复。

---

## 四、Wave 0 · 必清的 5 项 P0 源码级缺陷

| # | 模块 | 源码精确位置 | 实锤缺陷 | 必达修复方案 |
|---|---|---|---|---|
| **P0-1** | **底片校准锁定绕过** | `src/OpenRevelare.Gui/ViewModels/MainViewModel.Sync.cs:317–330`<br>`src/OpenRevelare.Gui/Views/MainWindow.axaml.cs:3420–3448`<br>`src/OpenRevelare.Gui/Views/MainWindow.axaml:2553–2555` | `CalibrationLocked == true` 时，从 Info 页或校准中心切换 `FilmSystemProfile` 仍直接改写整卷帧并置 `NeedsRecalibration=True`；同时锁定时把 `CalibrationDetails` 整个禁用，用户连只读证据都打不开。 | ① 统一锁定策略：所有入口切换上游色卡均检查 `CalibrationLocked`（阻止或弹窗要求明确“解锁并重校”）；② `CalibrationDetails` 改为只读可查看，不随锁定禁用。 |
| **P0-2** | **重开 ColorChecker 误毁 24 色块报告** | `src/OpenRevelare.Gui/Views/DeviceCalibrationDialog.ColorChecker.cs:68–88,132–176` | 重开已解算配置时 `LoadChart()` 清空图像却未禁用 `复位 / 旋转 / 移除`；在空验证画布误点“复位”触发 `InvalidateChart()`，直接清零全部 24 色块与解算结果并标脏。且原设备 ID 缺失时 `BaseDeviceProfile` 静默回退至索引 0。 | ① 空画布严格禁用 `复位 / 旋转 / 移除`；② 保留最后一次有效解算直至用户显式重新解算；③ 缺失基础设备时显式标红缺失态，禁止静默选索引 0。 |
| **P0-3** | **数字电影 LUT 选择器自相矛盾** | `src/OpenRevelare.Gui/Views/MainWindow.axaml.cs:251,3291–3303`<br>`src/OpenRevelare.Gui/ViewModels/MainViewModel.Roll.cs:1301–1324` | `DigitalCinema` 与 `FilmPrint` 共用同一文件选择器标题 `"选择印片 LUT（.cube，需以 Cineon log 为输入）"`——但数字电影分支会直接拒绝 Cineon LUT！ | 按分支拆分文件选择器标题：`FilmPrint` → `选择 Cineon 印片 LUT (.cube)`；`DigitalCinema` → `选择显示域创意 LUT (.cube)`。 |
| **P0-4** | **标准模式 LUT 指引失效 + 假刷新** | `src/OpenRevelare.Gui/Views/MainWindow.axaml:429–483`<br>`src/OpenRevelare.Gui/Views/MainWindow.axaml.cs:3482–3509`<br>`src/OpenRevelare.Gui/ViewModels/MainViewModel.Export.cs:114–124` | 现代 DiV3 标准模式隐藏 `LookLutPicker`，但“打开 LUT 文件夹”提示仍让用户“重新展开【外观 LUT】下拉列表”；且“刷新 LUT 列表”在 `ShowPrintLutPicker == false` 时直接早退却照常提示“已刷新 LUT 列表”。 | ① 独立 LUT 库扫描状态，不再受 `ShowPrintLutPicker` 阻塞；② `打开 LUT 文件夹` 提示改为真实状态反馈并支持直接打开统一 LUT 浏览器；③ 全工作流可浏览/刷新 LUT 库。 |
| **P0-5** | **PQ 确认态与卡片徽章不一致** | `src/OpenRevelare.Gui/ViewModels/PrintLutMetadata.cs:86–90`<br>`src/OpenRevelare.Gui/ViewModels/MainViewModel.Roll.cs:1361,1421–1423,1442–1447`<br>`src/OpenRevelare.Gui/Views/MainWindow.axaml:1813–1816` | 已完整声明元数据的外部 PQ `.cube` 卡片显示就绪，点击仍弹确认表；且 HDR 模拟拷贝片导入仍强制 `ConfirmDerivedSdr`，但卡片徽章未提前告知。 | 抽取单一兼容性决策源驱动卡片徽章、导入校验与确认按钮，按 Q3 拍板结果彻底对齐。 |

---

## 五、四大核心重构蓝图（Codex Spec 编写直接引用）

### 蓝图 A：去生硬文字（Anti-Botsplaining）与隐性能力显现
静态解析检出全站 **52 处 `groupHint` + 30 处 `dialogNote` + 16 处多句中文 Tooltip**（分布：`MainWindow.axaml` 34 `groupHint`，`ImportDialog` 7+6，`ExportDialog` 11+5，`ContactSheetDialog` 0+12，`Welcome20Dialog` 0+4，`SyncDialog` 0+2，`SplitDialog` 0+1，另加 C# 动态说明）。

**改造铁律**：删掉“教你操作/指引你去另一处找控件”的 prose，改为控件空间关系、图标、刻度、实时预览与原地直达操作；**保留**色彩契约、不可逆删除、隐私/本地留存、错误恢复说明。

1. **高优去文案架构替换**：
   - `RollPipelineButton`：3 段技术简介 → **3 枚微缩成果视觉卡** + 单词元 + “有编辑”徽点。
   - `HdrToggleTooltip` / `HdrLimitHint`：删掉 `不确定就关` 与 `D-024/D-034/D-033` 内部代号；在直方图/波形标尺直接画 SDR 纸白线、屏幕峰值线与压缩区。
   - `PreviewViewport` 右键菜单：删掉禁用说明项 `Ctrl+C / Ctrl+V 复制/粘贴当前打开标签的那一组`（`MainWindow.axaml:2100–2101`），改动态操作名 `复制底片校准` / `复制成片调整` + 原生快捷键。
   - `ImportDialog` 空态：7 段格式兼容墙 → 紧凑格式徽章（`RAW · DNG · TIFF · FFF`）+ 折叠 `格式要求`，行级报错精准挂在文件项上。
   - `SplitDialog`：删裁切余量说明，改为预览框内保留虚线框 + 有效分辨率读数；严格区分“预览旋转”与“帧输出方向”。
   - `ContactSheetDialog`：聚焦信息字段时**高亮左侧印样页的真实打印条**；删“关闭不会导出文件”生硬提示；`查看细节 (100%)` → `100% 细节`。
   - `SyncDialog`：移除 `勾选自动生效` 与 `关闭` 按钮下方的跨页指引，直接提供几何同步直达项并与底部同步弹层共享模板。
   - `ExportDialog`：双输出结构图替代 PQ vs Adaptive HDR 长文；`质量 ≥40 → 缩小尺寸` 降级条；提供原地 `更改整卷输出空间…`；命名模板提供可点击 Token 胶囊 + 实时展开预览。
   - `Welcome20Dialog`：去除 AI 风格 `OPENREVELARE / 2.0` 眉标与右半大黑洞，主题适配，单主按钮 `开始使用` + 次级 `浏览功能导览`。
2. **全站必显性化的核心隐性能力**（完整 55 项清单见 `scratch/track1_report.md §B`）：
   - **`SliderRow`**：悬停/聚焦已改圆点变 `↺` 复位；数值框悬停现 `↔` 横拖光标；统一支持的轨道键盘微调与焦点环。
   - **`PaneGrip`（13 处）**：居中极细握柄 + 悬停/聚焦 `↺` 复位按钮（取代 13 次重复 Tooltip）。
   - **`ClippingBtn`**：改分体按钮（开关 + `▾` 阈值弹层），直方图两端加可拖阈值标线。
   - **`DarkroomEnlargerRigView`（7 部件）**：立柱刻度与游标倍率读数、光圈环 `±` 档位刻痕、片夹右切箭头 + 角标灯箱格按钮、悬停联动高亮下方控制台。
   - **`TimerWell`**：悬停/聚焦现琥珀编辑下划线与 `s` 单位光标，明示可直接键入 `0.625–160s`。
   - **暗房曝光/滤色轨**：曝光轨底画 **亮→暗相纸灰阶带**（取代方向文字）；YMC/RGB 轨道两端画互补成片色标 + 共享 `1 / 5 CC` 步进切换器。
   - **`SerialGraph`**：在输出连线画明确“监看断点”并虚化下游；顶栏同步当前监看节点面包屑 + `恢复全链路`；`01` 锁定卡给直达 `打开底片校准 ↗`。
   - **`PrinterLightDeck`**：`Cineon` 改 `落点 / 470` 并直标前后双直方图与可点 445/470 线；光轮中心画归零靶点，按 Shift 显精调外环并实时更新读数旁步进。
   - **`CurveEditor` / `ManualDustView` / `SplitDialog`**：悬停加点虚标、选中点微型删除/复位条、除尘双环笔刷（半径+羽化）与取样源→修复点连线、Split 悬停插入虚线与选中线微调把。
   - **`SaveStatus`**：保存失败态变为显性 `重试保存` 按钮；**`FilmStrip`**：悬停现拖拽握柄、切条派生帧加胶片条徽记直达重切/恢复整条。

---

### 蓝图 B：LUT 窗口专项重构（`StockDeck` + 跨工作流 LUT 库）

**精确技术契约（不可误导用户）**：
- 公共：`3D .cube`，`LUT_3D_SIZE` **2–256**（勿误导仅支持 17/33/65），拒绝 1D。
- `FilmPrint`（模拟拷贝片）：输入 **全范围 Cineon 印片密度 Log**；输出 Rec.709 γ2.4 / DCI-P3 γ2.6 / sRGB / Rec.2020 PQ。
- `DigitalCinema`（现代数字电影）：**SDR** 接受 `Rec.709 γ2.4` 或 `sRGB`（输出必须 SDR）；**HDR** 接受 `Rec.2020 PQ (ST 2084)`（输出必须 PQ；DCI-P3 仅作输出，不可作创意输入）；PQ 母版峰值 `204–10000 nit`（默认 `1000`）。

**视觉与交互重构要点**：
1. **首屏一眼回答 4 个问题**：
   - **能导入自己的吗？** 顶部持久化 `＋ 导入自定义 .cube` 引导条/按钮 + 网格末位导入卡 + 接入 `.cube` 拖放分流（需同步扩展 `MainWindow.Import.cs:57–102` 与 `ImportFiles.cs`，未落地前不虚标拖放提示）。
   - **要什么规格？** 紧贴分支切换下方常驻紧凑规格行：`3D .cube` + 动态信号域徽章（`Cineon 全范围` / `Rec.709 γ2.4 · sRGB` / `Rec.2020 PQ`）+ 折叠 `规格说明 ⓘ`。
   - **放哪/怎么分类？** 将内置集合与可写用户文件夹用图标+分隔线拆开；支持真实目录树/面包屑、内联新建（带父路径）、每个文件夹持久化 `⋯`（仅实际空目录才显 `删除空文件夹`）；每个卡片标明 `链接原文件 🔗` vs `库内文件 📂` 并提供 `⋯` 菜单（移动/加入库/打开所在文件夹）；大库虚拟化渲染。
   - **改了哪些帧？** 常驻目标帧徽标（`#12 仅本帧`），`应用到整卷` 改为 `同步整卷…` 并展示影响帧数与属性清单；取消“无创意 LUT”混入胶片卡片，改为顶/底固定复位项；旁路时保留置灰的已存强度值与原因。
2. **确认态不销毁画廊**：废除 `ShowStockCards => !HasLutImport` 全覆盖模式；改为锚定侧栏/底部抽屉 + **三段信号流向图**（`[输入信号] ──▶ [LUT 名 · N³] ──▶ [输出编码 CST]`），已声明字段加锁 `🔒`、未知字段琥珀高亮，下方并排 `○ 链接原文件 / ● 复制到我的 LUT / <文件夹>`，且完整声明的外部文件也可勾选“复制到库”。
3. **禁用卡片可聚焦、可管理**：仅禁用“应用”动作，保持卡片可键盘聚焦、`⋯` 与右键可用、不透明降为可读对比度；区分 `格式错误 / 无法读取 / 文件缺失（原地重新关联）`。
4. **Focus 紧凑模式适配（修复 15–31px 致命截断）**：Focus 下改用 **单行活跃 LUT 选择器 + 强度滑块 + 展开画廊浮层按钮**，不再硬塞 104px 卡片行。
5. **跨工作流可达**：在 `设置 → 资源与文件夹` 与 `首选项 → 存储` 开放统一 `LUT 资源库…`（无底片也可浏览管理）；标准模式选中兼容 LUT 时显示 `在电影 DI 中使用…`。

---

### 蓝图 C：设备校准中心 & 底片校准站专项优化

#### C1. 设备校准中心（`DeviceCalibrationDialog*.cs`、`ColorCheckerOverlayControl.cs`、`CalibrationCollectionGuide.cs`）
- **立即清理视觉硬伤**：删除全部 **7 个原始 OS Emoji**（`📷 🌈 ⚪ 🖨️ 🎨 🧪 📝`），100% 改为单色矢量 `ctl:Icon`；修复 ColorChecker 卡片未设置 `HorizontalContentAlignment = Stretch` 导致的意外居中 Bug。
- **4 大任务族引导首页（替代 7 按钮长墙）**：`相机翻拍校准` / `扫描仪校准` / `系统色卡标定 (ColorChecker 24)` / `记录上游校准`，`≥560 DIP` 自动 2 列卡片，彻底消除英文最小宽度纵向溢出（`436×557 / 436×448`）。
- **左侧库优化**：宽 `208 DIP`（窄窗 `176 DIP`，色卡对位时可折叠抽屉）；为两大空白列表补引导空状态；将 2×2 笨重底部按钮收敛为轻量化工具条。
- **结构化参考文件卡槽 + 4 态完成度**：暗场/空门/RGB/LCC/ICC/IT8 使用带数量与校验态的文件槽；将后端 4 态 `Unregistered / Registered / Verified / Measured` 真实映射到 4 个独立状态（`参考文件 / 文件校验 / 实测解算 / 当前卷`），并修正扫描仪密度目标 ID “可选 vs 必填”文案矛盾（`Wizard.cs:161` vs `Scanner.cs:92–93`）以及 `CalibrationCollectionGuide.cs:74–75` 误贴相机 RGB 段落和色卡开错指南页的 Bug。
- **ColorChecker 24 单画布 3 步工作台（根治 3.33× 纵向溢出）**：
  - 改为 `① 素材与角点定位 → ② 验证与 24 色块对比 → ③ 命名与保存`；
  - 用 **单一可缩放/平移大画布** + `[训练图 ✓] / [验证图 +]` 标签页替换双 320px 垂直堆叠；
  - 叠加层改用 **暗色外光晕 + 亮色主线（对比度 ≥4.5:1，修复当前青线叠白底仅 1.25:1）** + 画布 `A1 → A6` 方向标与 `D1–D6` 灰阶条；按钮改名 `旋转色卡方向`；补齐 **点击定位 + Tab 切角点 + 方向键微调** 键盘无障碍路径（WCAG 2.1.1 / 2.5.7）。

#### C2. 底片校准站（`FilmCalibrationPanel`、`MainWindow.axaml:2531–2799`）
- **补齐 3 层溯源条（32 DIP）**：放在作用域栏正下方，常驻显示 `采集 · RAW+LCC │ 色卡 · C-41 │ [⚠ 待重校 ›]`（点击直达配置/Info），消除校准时看不到上游与 `NeedsRecalibration` 的盲区。
- **合并锁定控件并根治 Micro-CLS**：将 `CalibrationLock`（保留 `CheckBox` 语义）移至作用域栏右侧取代被动的 `可编辑` 文本，并预留固定宽度状态槽，彻底消除锁定导致的 `CalibrationRollScope` 横移（`x=972→964`）与主按钮 `±2px` 竖向抖动；左下脚页释放给就绪/过期态摘要。
- **重塑采样区因果结构**：为三键加吸管/框选矢量图标，视觉拆分为 **`① 片基（必选）`** 与 **`② 亮端参考：[高光] 或 [灰卡]`**（清晰表达 `CalMax`/`CalGrey` 互斥写入 `D_max`）；密度计标签随负片/正片动态切换，`T_base` 标明 `R / G / B`；将裸露的 `下载智能斜率组件` 收归 `手动密度端点` 或独立自动工具折叠项。
- **700px 视口预算与校准工具栏防溢出**：窗高 `<760 DIP` 时示波器自动采用紧凑 112px 绘图区 + 42px 头，避免 `1000×700` 下 `−77 DIP` 溢出；校准预览工具栏统一按钮边框样式、按“观察域 / 叠加工具”分组并在窄宽启用显性 `⋯` 溢出菜单，**保证 `除尘` 在 `1000×700` 永不截断消失**。

---

### 蓝图 D：三模式排版比例、HDR 收口、暗房 Meter 与 14 模块微调

#### D1. 三模式比例目标（Before → After，Viewer 面积占比%）

| 模式 | `1000×700` | `1280×800` | `1440×900` | `1920×1080` | 关键改动 |
|---|---|---|---|---|---|
| **Standard** | 56.21% → **57.58%** (`0/320`) | 56.17% → **56.99%** (`112/320`) | 59.11% → **59.85%** (`120/336`) | 67.92%（保 `124/344`） | 以可用画面宽+滞回区消 `1039→1040`（−113px）突跳；自动展开按面板剩余高度而非窗高 |
| **Cinema DI（常规）** | 39.43% → **42.57%** (`220/28`) | 29.63% → **40.25%** (`232/28`) | 34.90% → **38.68%** (`240/96`) | 45.05% → **45.97%** (`256/112`) | 1280 下 3:2 实图 `453×302 → 624×416`（**面积 +90%**）；Ribbon vs Side 按当前画幅宽高比最大化实图面积；废除 `TrimScale`/`ConsoleScale` 缩放，改为原生字号流式布局 |
| **Cinema DI（Focus）** | 50.00% → **58.86%** | 54.25% → **64.00%** | 59.33% → **68.00%** | 66.11% → **73.33%** | **112px 专用 Focus 控制台**（活跃调色 + 紧凑 LUT 选择器 + 28px 传输条），根治 15–31px 截断与 76% 缩小字 |
| **Cinema DI（停靠工具）** | 26.89% → **29.03%** | 25.55% → **36.26%** | 24.94% → **34.98%** | 36.06% → **42.65%** | 1440 及以下停靠工具优先切 Ribbon，恢复横向视口 |
| **Darkroom（常规/校样）** | 53.07% / 紧凑 39.05% | 57.80% → **60.15%** (`352`台) | 61.99% → **63.17%** (`368`台) | 69.77%（保 `388`台） | `≤820px` 高度默认 Compact 校样；Meter 激活时放大机插画自动折缩至 `110px`（工作台视口净增 +30%） |

#### D2. HDR 收口 & Expander 节头修复
- 顶部 `NavigationBar` 保留唯一可编辑入口 `HDR +2.3 ▾`（单滑块 `0.5–4.0 档` + 输出空间）；
- 标准 `光影` 节头移除重复开关与滑块（消除与 Expander 折叠箭头 `v` 粘连误读）；同时给 `白平衡` 节头 `智能白平衡` 增加与折叠箭头的明确分隔或移入节内；
- 底部 `StatusBar` 保留输出摘要（暗房显 `SDR · 反射相纸`），点击跳转同一 HDR 编辑器；视图菜单走同一受保护命令。

#### D3. 暗房 `PrePaperContrast` + `Meter` 专态重构（暗房头号 P1，对应 `MainWindow.axaml:1407–1438`）
1. `K` 明确命名 `印前反差 K` 并标 1.00 中心刻线；Dmax 目标（90/95/99%）与 `开始测光`（32px 标准按钮）对齐成组；
2. 明确步骤条：`灰阶采样 → 阴影采样 → 复核`；
3. **空对比图零占位**：无前后对比图时隐藏 85px 对比容器（解决报错时白占 35.4% 视口），报错原因紧贴采样框下方并聚焦 `重选阴影`；
4. 策略选项分级：物理号数默认外露，数字斜率/`K>2`/滤色中和收进 `高级拟合` 折叠；
5. 结论前置（推荐秒数/号数/YMC/K/溢出），技术指标（log H/MAD/残差）入 `详情`；
6. **固定 36px 底部动作栏**（唯一主按钮 `应用` + 次级 `重选阴影` + 弱化 `取消`），进入 Meter 自动将放大机折缩至 `110px` 并在退出后恢复滚动位置。

#### D4. 其余 11 个小模块关键微调清单（详表见 `v2_joint_uiux_audit.md §6`）
- **NavigationBar**：冲印选择器作主地标；面包屑保当前流程、上级折溢出；Undo/Redo 留 `12px` 间隔；补全分体导出无障碍名。
- **StatusBar**：**删除重复的 `应用裁切` 主按钮**（裁切确认收口到裁切面板内唯一主按钮）；常规诊断折为图标+计数防挤死 `ContextStatus`；合并进度与任务中心。
- **FilmRail & DiTimeline**：解除 `FilmRail` `104×78 Viewbox` 对复选框/状态点的缩放，改为原生尺寸外层锚定；状态点升级为 **形状（空心圆/半圆/对勾）+ 浅色高对比色**（修复 `#D9A441`/`#3FB27A` 在浅色仅 1.89:1/2.24:1）；`DiTimeline` 勾选框升至 `24px` 原生命中区，`height<84px` 切索引条模式替代 16px 畸形缩略图。
- **Standard Inspector**：`StandardContextStrip` 去重复输出信息；WB 模型未下载改独立次级状态条；色彩平衡区分 `重置全部区` / `重置当前区`；Info 页分 `卷档案 / 采集与色彩 / 诊断`；同步弹层固定源帧、计数与 `应用` 底栏。
- **Cinema `SerialGraph` & `PrinterLightDeck` & `TrimDeck`**：`◀ ▶` 换矢量图标（≥24px）；Ribbon 态调整 18px 叠放按钮为 ≥24px 横排/菜单；取消整卡 `0.55` 半透明保文字可读；分离 `03` 节点必经态与已改灯；`PrinterLightDeck` 保每列推子 `≥56px`（解决 314px 仅 1.2px 容差），补光轮/推子键盘编辑；`TrimDeck` 用 8px 间距把 `饱和度` 与影调 4 项拆开。
- **Darkroom 其余部件**：`PaperProof` 与 `DisplayBalanced` 视觉分组；`Finishing` 折叠态显已改计数；`Ring-Around` 自动切较高校样或独立窗；`Grade Strip` 放开横向溢出；修复 `DarkroomCarrierStack` 扇形动画 `1.43e-7` 尾差收口。
- **Crop & Dust 浮层**：为折叠图标补动态 `AutomationProperties.Name`；Dust 顶 4 键拆为 `补画/恢复` 分段组 + `蒙版/按住对比` 检视组（防失焦卡死对比态）；红外说明仅选红外时展示；`污点检视/清除` 改标准工具按钮；模型下载同意与本地隐私留存明确分块。
- **Scopes 套件**：轴标升至 `≥11px`；`≤100px` 启用紧凑渲染模板；所有自绘示波器补文本无障碍摘要。
- **基础控件/Token**：统一回归 `24 / 28 / 32 / 36 px` 四档（LUT 搜索/输入框升至 28px）；`CurveEditor` 补 Tab 切点 + 方向键 + 坐标输入；保持 120ms `CubicEaseOut` 与零数据调节延迟。
- **次级弹窗**：`Library` 折叠侧栏保活跃筛选胶囊、防副标题截断；`Import` 捕获冲突自动展开；`RollInfo` 消 `- · -` 裸连字符；`ContactSheet` 收紧右栏 260px 空洞；`BatchExportReport` 未选行折叠 140px 详情盒、失败项置顶；`Preferences` 窄宽改顶部下拉分类；`ProjectDependencies` 按缺失优先分组；`FrameReport` 加顶部摘要与换行切换。

---

## 六、工程硬约束与锁定测试契约

1. **Windows HWND Airspace 铁律**：任何浮层/灯箱/画布叠层统一经 `MainWindow.Darkroom.cs` 的 `UpdateManagedOverlay()` 托管切换；绝不破坏。
2. **零核心色彩/序列化破坏**：不改 Core 色彩科学公式、Schema 6、撤销/重做事务与导出文件格式契约；照片四周保持 0 彩度中性灰。
3. **测试契约保护与显式迁移**：
   - `R2WaveAFoundationTests.cs`（24/28/32/36 档位、文本 ≥4.5:1、输入框 ≥3:1）— **严守**。
   - `R2WaveCCalibrationTests.cs:137–138,195–201,230–243,261–274` — **注意**：旧测试按中文按钮字面量查找控件（`+ 新建校准…`、`保存配置`、`保存更改` 等），Wave 2 改文案前必须先加稳定 `AutomationId` 并同步迁移测试！
   - `HdrQuickControlsTests.cs:21–97,112–157,181–186` — Wave 3 收口 HDR 时需同步迁移（保留同步/快捷键/暗房恢复断言，移除旧的多滑块同屏断言）。
   - `R2WaveEThreeModesTests.cs`、`R25CinemaAdaptiveTests.cs`、`R26ResizablePanesTests.cs`、`R28UnifiedToolPanesTests.cs`、`V4Wave3DarkroomBenchTests.cs`、`V4Wave4CarrierLightboxTests.cs` — Wave 3 调整三模式默认比例与断点时同步更新对应尺寸期望并补齐新增回归测试。
4. **预览工具顺手修复**：`devtools/gui-preview/V2AuditPreview.cs:183` 在 `HEAD b8612cc` 下因不可用 LUT 卡片 `null` 预览图抛出 `Missing Cinema DI samples for zh dark`，在 **Wave 1** 顺手修复，确保后续每波全自动截图回归 100% 跑通。

---

## 七、分波次执行清单与验收命令

严格遵循 **1 Wave = 1 份自包含 Spec → Codex 实施 → Gemini 独立构建/测试/截图目检 → 独立提交**：

| 波次 | 范围与重点文件 | 必跑验收 |
|---|---|---|
| **Wave 0（P0 安全清零）** | `MainViewModel.Sync.cs`、`MainWindow.axaml(.cs)`、`DeviceCalibrationDialog.ColorChecker.cs`、`PrintLutMetadata.cs`、`MainViewModel.Roll.cs`、`MainViewModel.Export.cs` | 5 项 P0 各自新增单测/无头 UI 测试全绿 |
| **Wave 1（LUT 重构 + 全局显性化 + 预览修复）** | `MainWindow.axaml`（`StockDeck`/Focus LUT）、`MainWindow.Cinema.cs`、`MainViewModel.Cinema.cs`、`MainWindow.Import.cs`、`ImportFiles.cs`、`SliderRow.*`、`PaneGrip.cs`、`ClippingBtn`、`V2AuditPreview.cs` | LUT 10 条验收用例全过；`V2AuditPreview` 全场景出图成功并目检 |
| **Wave 2（设备校准中心 + 底片校准站）** | `DeviceCalibrationDialog*.cs`、`ColorCheckerOverlayControl.cs`、`CalibrationCollectionGuide.cs`、`FilmCalibrationPanel`、`MainWindow.Inspector.cs` | 无 Emoji、对齐修复、ColorChecker 零 3× 溢出+键盘定位、`1000×700` 校准栏零截断零 CLS；渲染 `dialogs` + `calibration` 暗亮双色目检 |
| **Wave 3（三模式比例 + HDR SSOT + 暗房 Meter）** | `MainWindow.Responsive.cs`、`MainWindow.CinemaLayout.cs`、`MainWindow.Cinema.cs`、`MainWindow.DarkroomLayout.cs`、`MainWindow.Darkroom.cs`、`MainWindow.axaml`（HDR / Meter / Proofing）、`DarkroomEnlargerRigView.cs`、`DarkroomCarrierStack.cs` | Cinema 1280 视口 ~40%（实图 +90%）、Focus 零 15px 截断、HDR 单一入口、Meter 报错按钮 100% 可见；迁移并全绿三模式与 HDR 测试 |
| **Wave 4（14 模块收尾 + 82 处文案架构化）** | `Crop/Dust` 浮层、`FilmRail`、`DiTimeline`、`SerialGraph`、`PrinterLightDeck`、`Scopes`、`CurveEditor`、`LibraryView`、`ImportDialog`、`SplitDialog`、`ContactSheetDialog`、`ExportDialog`、`PreferencesDialog`、`SyncDialog`、`RollInfoDialog`、`Welcome20Dialog`、`BatchExportReportDialog`、`ProjectDependenciesDialog`、`FrameReportDialog`、双语 i18n | 全解 `Release` 零警告、全套测试绿、中英双语 × 明暗主题 × `1000/1280/1440/1920` 截图逐张目检通过 |

### 标准验收命令（Windows PowerShell 5.1）

```powershell
# 1. 全解编译（警告即错误）
dotnet build -c Release -warnaserror; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# 2. 全量或定向测试
dotnet test src/OpenRevelare.Tests/OpenRevelare.Tests.csproj -c Release; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# 3. 无头视觉截图回归（先构建，再串行跑两套，避免并行锁 Preview.exe）
dotnet build devtools/gui-preview/Preview.csproj -c Release; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project devtools/gui-preview/Preview.csproj -c Release --no-build -- --v2-audit <输出目录1>; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project devtools/gui-preview/Preview.csproj -c Release --no-build -- --dialogs <输出目录2>
```

---

## 八、Gemini × Codex 协作实战规范

- **模型选择**：常规实施波次使用 `model: "gpt-6.3-astra"`、`reasoning_effort: "medium"`（大复杂重构或疑难排查用 `"high"`）；**每个 Wave 开启全新 `codex_dispatch`**，严禁跨波次持续 `codex_resume` 导致上下文膨胀超时。
- **异步零轮询铁律**：`_client_toolSummary` 必须带 `[gpt-6.3-astra·medium]` 前缀；派发后严禁调用 `codex_status` / `codex_monitor` / `sleep`；并行修改同一仓库时必须传 `use_worktree: true` 并在合入/验收后 `codex_cleanup_worktree(..., delete_branch=true)`。
- **验收记录**：每波验收后调用 `codex_feedback` 记录评分与结论，并亲自使用 `read_file` 审查渲染出的 PNG 截图。

---

## 九、新会话一键启动提示词（直接复制发送即可接管）

> 请阅读 `docs/gui-audit/17-v2-round3-uiux-audit-handoff.md`，接管 OpenRevelare 2.0 Round-3 UI/UX 优化实施。先简短确认基线状态并让我拍板第 2 节的 4 个决策（Q1–Q4），我回复后直接按 `codex-orchestrator` 规范编写首个波次的详细 Spec 并派发 Codex 落地，完成后由你独立构建、跑测试并用 `devtools/gui-preview` 渲染截图目检验收。
