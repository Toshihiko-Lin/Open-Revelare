# OpenRevelare 2.0 · Round-2 UI/UX 构建交接单（Implementation Handoff）

> **用途**：供新开对话窗口直接承接 Round-2 UI/UX 全面重构构建。所有产品哲学、审美定调、术语规范、三模式布局数学与外围弹窗/通知协议均已与用户逐项确认定稿；**新窗口无需重复向用户确认设计方案，可直接启动 Phase 1 实施**。

---

## 一、仓库快照与当前状态

- **项目路径**：`e:\Self-host_Project\open-revelare`（Windows / PowerShell 5.1；命令串联使用 `;`，勿用 `&&`/`||`）
- **Git 分支与基线**：`main` @ `d4844f2`
- **工作区改动**：仅 `docs/gui-audit/` 下的 Round-2 设计基线文档（`09`、`10`、`11`、`12` 与 `README.md`），**`src/`、`devtools/` 全部保持原始干净状态，尚未动一行代码**。
- **核心设计基线（唯一事实来源，实施前按需精读）**：
  1. 总纲与设计系统 / 微动效 / 信息架构 / 导出交接 / 4 阶段路线：[09-v2-round2-uiux-plan.md](09-v2-round2-uiux-plan.md)
  2. 三模式「一核三境」布局数学、电影 DI 与克制轻拟物暗房蓝图：[10-v2-three-mode-blueprints.md](10-v2-three-mode-blueprints.md)
  3. 图库、导入、二级专业弹窗与全站 5 级通知/告警/进度/HWND 避让规范：[11-v2-supporting-surfaces-and-feedback.md](11-v2-supporting-surfaces-and-feedback.md)

---

## 二、已锁定的产品与设计决策（严禁回退或二次询问）

| 决策域 | 最终定稿结论 |
|---|---|
| **色彩与材质基调** | Dark 主题彻底去除冷蓝偏色，切换为 **0 彩度纯暗房石墨灰**（`#141414 / #191919 / #1E1E1E / #242424`）；`ControlOutlineBrush` 在 `#2E2E2E` 上须达 `#7C7C7C`（≥3.1:1 WCAG AA 非文本对比度）；Light 主题保持暖中性观片台纸灰（`#F6F5F3` 基座）；单屏严格唯一实心 `.primary` 主色按钮（导出）。 |
| **顶栏单线因果导航（方案 1）** | 移除冗余「修片」标签，改为单一因果流程：`[ ⊞ 图库 ] │ [ ● 底片校准 ] ▸ [ 标准 / 电影 DI / 相纸放印 ▾ ]`，任意时刻仅高亮唯一当前节点；保留 `G / D` 快捷键；旧工程（`!CanChooseRenderWorkflow`）回退为 `[图库] │ [修片]`；收起顶栏 `? 引导`，删除检查器中段冗余的校准入口条。 |
| **客观化仪器术语** | ① 管线名 `现代（Modern）` → **`标准（默认）` / `Standard`**（Schema 6 `render_workflow: "modern"` 与 CLI `modern/standard/native` 保持兼容）；<br>② 阶段名 `底片建档` → **`底片校准` / `Film Calibration`**；<br>③ 全面清除「抢救」等主观情绪词，统一改为 **`仅本帧` / `Per-Frame`** 与 **`本帧独立校准` / `Frame Override`**（保留内部 C# 符号兼容）。 |
| **全量矢量图标** | 彻底清除 `MainWindow.axaml`、`MainWindow.Inspector.cs` 等处的 Emoji 与原始 Unicode 符号（`🔒 🔓 ⚡ ◀ ▶ ▾ × ?` 等），100% 统一为 `ctl:Icon` + `1.5px` 均匀线宽，并补齐 `AutomationProperties.Name` 与中英 `ToolTip.Tip`。 |
| **零偏移微动效（Emil Kowalski）** | 仅对后布局合成属性（`RenderTransform` scale、`Opacity`、`Background/BorderBrush`）施加克制阻尼过渡（`SliderThumb` 悬停 `1.10` / 拖拽 `1.18`、按钮按压 `0.95–0.97`、双击归零刻度脉冲、`TimerWell` 140ms 琥珀脉冲），**零布局抖动**；预览渲染/缩放/示波器/采样/笔刷 **0ms 直出**；全局尊重系统 Reduced Motion 设置。 |
| **第 4 列常驻示波器（P0）** | 将第 4 列重构为共享 `Grid RowDefinitions="Auto,Auto,*,Auto"`，让直方图/波形图/RGB 分量/矢量示波器在 **`底片校准` 阶段全程可见**，并清晰标示当前测量信号阶段（中性正像 / Cineon Log / 负片）。 |
| **标准管线 5 节决策序** | 调整为摄影师自然决策顺序：**白平衡 → 基础光影 → 影调 → 色彩 → 色调曲线**。 |
| **电影 DI 精修** | 统一 `01 扫描仪 → 02 印片光 → 03 显示 LUT 与交付` 三节点头；`WorkflowCurves` 归入 Node 03；R/G/B 印片光统一 `*,48` 脊线对齐；合并重复 `Log 视图 (L)` 开关；底部水平时间线去原始字符符号。 |
| **相纸放印（克制轻拟物 + 左侧工具轨 + 整页观片台）** | ① **左侧 `58 DIP` 专属光放校样工具条**（占 Column 0，`46×46` 图标+短字键：`校色环/号数`、`试条` │ `H&D`、`白边`，零垂直空间损失，在 HWND 之外）；<br>② **合并双顶条为单行 `36 DIP` 放大机工具栏**，片夹导航改为紧凑 `[‹][›] [03/36 印样 ▾]`（消灭 500px 拉伸条）；<br>③ **拆除旧 `520×420` `ContactGridFlyout`，改为视口内整页灯箱观片台（`ContactSheetLayer` + 纯逻辑 `Views/ContactSheetLayout.cs`）**，动态按净区宽排布 4×3 / 5×3 / 5×4（12 / 15 / 20 帧/页），零裁切无竖向滚动条；<br>④ 右侧克制轻拟物控制台（`52 DIP` 深色凹槽琥珀 `TimerWell`、`−½/−¼/+¼/+½` 档位键、滤色滑块 `8 DIP` 精密刻线、MGFB 7 档 `2px` 极淡滤片光学色标）；严守 [10 §4.4](10-v2-three-mode-blueprints.md#44-轻拟物和谐红线in-vs-out) 禁止清单（禁木纹/皮革/红光/齿孔/毛玻璃）。 |
| **导出交接说明（P0）** | 拆清 `ExportDialog` 5 类独立交付目的（`成品图像`、`外部调色 DNG` [16-bit Display-Referred + PhotoLab 兼容]、`场景线性 DNG` [32-bit Float `E/16` + `+4 EV` Lightroom]、`Cineon 对数 TIFF`、`场景线性 TIFF`），各自附简明客观的目标软件与信号交接说明，且保留现有两类 DNG 契约与预设兼容。 |
| **外围表面与 5 级通知体系** | 按 `11` 号规范重构 `LibraryView`（观片台卷墙与真实两行元数据）、`ImportDialog`（渐进披露）、二级弹窗统一提交语义、L1–L5 通知位置协议（L3 壳层横幅同屏最多 1 条 + `另有 N 条提示 ▾` 折叠；L4 `RollProgressCard` 锚定右下角 `16 DIP` 距边不挡主画面）。 |
| **实施切片方式** | 按 **Phase 1 → Phase 2 → Phase 3 → Phase 4** 逐阶段推进；每阶段独立编译、跑测试并用 `devtools/gui-preview` 做视觉验收后再进入下一阶段。 |

---

## 三、不可破坏的工程硬约束（每次审查必检）

1. **Windows 原生 HWND Airspace 铁律**：Avalonia `ZIndex` 无法遮盖原生预览子 HWND。
   - L3 横幅、左侧 `58 DIP` 暗房工具轨、顶栏/底栏均须位于原生视口外的壳层区域；
   - 任何浮窗、`ContactSheetLayer`、白边（`EaselPaper`）、裁切、引导与右下角进度卡叠加时，必须统一走 [`MainWindow.Darkroom.cs`](../../src/OpenRevelare.Gui/Views/MainWindow.Darkroom.cs) 的 **`UpdateManagedOverlay()`** 聚合开关（开层先切托管呈现再淡入；关层先藏内容再按聚合布尔值决定是否恢复原生预览）。
2. **除尘审核条独占优先级**：简化暗房底栏（隐藏无效 HDR 飞出层）时，必须保护 [`MainWindow.axaml`](../../src/OpenRevelare.Gui/Views/MainWindow.axaml#L1327-L1334) 的 `DustReviewStatus / DustCancelBtn / DustApplyBtn` 在除尘审核期间的独占显示权。
3. **零核心算法与数据格式破坏**：严禁修改 Core 色彩科学数学、Schema 6 序列化字段、`EffectiveFrameParameters` 投影、撤销/重做事务边界，以及两类 DNG / Cineon / Linear TIFF 导出文件契约与已有预设反序列化。
4. **暗房 H&D 曲线双主题实时刷新**：[`DarkroomHdCurveView.cs`](../../src/OpenRevelare.Gui/Controls/DarkroomHdCurveView.cs) 改用 `DynamicResource` 后须确保主题切换时触发重绘，无硬编码 `Brushes.*` 或 `Typeface.Default`。
5. **图库数据完整性顺手核查**：参考 `docs/gui-audit/README.md` 提到的 D13（卷信息表单未展示字段保存时防空值覆盖），在 Phase 4 触及 `LibraryView` 时确认不引入或顺手避免该回归。

---

## 四、Gemini × Codex（`codex-castor`）协作与防超时运维规范

新窗口严格遵循全局 `codex-castor` 协议与 `codex-orchestrator` 技能：
- **分工**：Gemini 负责读码、编写自包含阶段 Spec、派发 `codex_dispatch`、独立执行构建/测试/diff/视觉验收与向用户汇报；Codex 负责具体代码落地。
- **首选模型**：用户明确要求尽量使用 **`model: "gpt-6.3-astra"`**；常规实现推荐 **`reasoning_effort: "medium"`**（仅极复杂局部逻辑再考虑 `"high"`）。
- **防 SSE 300s 超时铁律（上轮已验证有效）**：
  - 上游代理 `https://tokenflux.com/v1` 对长上下文高思考轮次约 300 秒会触发 SSE idle timeout；
  - **每个 Phase 均开启全新的 `codex_dispatch`（0 token 起步）**，切勿跨阶段连续 `codex_resume` 堆积百万级上下文；
  - 在 Spec 中给出精确的文件路径、行号/符号、预期改动点与定向测试命令，避免 Codex 漫无目的扫描整个仓库；
  - 单次派发范围控制在 1 个 Phase（如 Phase 3 若 DI + Darkroom 体量偏大，可自然拆为 **Phase 3A（电影 DI）** 与 **Phase 3B（相纸放印）** 顺序或 worktree 并行实施，稳定性更高）。
- **异步零轮询卫生**：
  - `_client_toolSummary` 必须以 `[gpt-6.3-astra·medium]` 等前缀开头；
  - 派发后**严禁轮询 `codex_status`/`codex_monitor`、严禁 sleep/timer**，告知用户已派发后直接结束本轮等待自动唤醒；
  - 每轮完成验收后调用 `codex_feedback` 记录评分与结论。

---

## 五、四阶段实施路线与验收命令清单

### Phase 1：地基、矢量图标与零偏移微动效（Foundations）
- **主要文件**：
  - `src/OpenRevelare.Gui/App.axaml`
  - `src/OpenRevelare.Gui/Styles/Workspace.axaml`
  - `src/OpenRevelare.Gui/Styles/Dialogs.axaml`
  - `src/OpenRevelare.Gui/Styles/Icons.axaml`
  - `src/OpenRevelare.Gui/Controls/SliderRow.axaml` & `.axaml.cs`
  - `src/OpenRevelare.Gui/Controls/DarkroomHdCurveView.cs`
  - `src/OpenRevelare.Gui/Views/MainWindow.Inspector.cs`（去 Emoji 图标）
- **关键交付**：0 彩度暗色 + 暖中性浅色双主题令牌、死 Token 清理、`ControlOutlineBrush #7C7C7C`、全量矢量图标替换（清零 `🔒 🔓 ⚡ ◀ ▶ ▾ × ?`）、`InstrumentThumbTheme` / `Button.detent` / `RadioButton.segment` / `Border.timerWell` / MGFB 7 档光学色标样式、Reduced Motion 支持、`SliderRow` 可选 `8 DIP` 精密刻度带与归零脉冲、`DarkroomHdCurveView` 全面主题化。

### Phase 2：工作台骨架、单线顶栏、客观术语与标准管线（Workspace IA & Standard）
- **主要文件**：
  - `src/OpenRevelare.Gui/Views/MainWindow.axaml` & `.axaml.cs`
  - `src/OpenRevelare.Gui/Views/MainWindow.Inspector.cs`
  - `src/OpenRevelare.Gui/Views/MainWindow.Responsive.cs`
  - `src/OpenRevelare.Gui/Views/MainWindow.Onboarding.cs`
  - `src/OpenRevelare.Gui/Assets/i18n/*.json`
- **关键交付**：第 4 列抽离共享 `Auto,Auto,*,Auto` 骨架使 `底片校准` 全程可见示波器并标注信号阶段；单线因果顶栏（`[⊞ 图库] │ [● 底片校准] ▸ [标准 / 电影 DI / 相纸放印 ▾]`，收起 `? 引导`，删除检查器重复入口条，保留 v1/v2 回退）；术语统一为 `底片校准`、`标准（默认）`、`仅本帧`、`本帧独立校准`；`FilmRail` 细化与标准管线 5 节顺序重排（`白平衡 → 基础光影 → 影调 → 色彩 → 色调曲线`）。

### Phase 3：专精仪器打磨 —— 电影 DI（3A）与相纸放印（3B）
- **主要文件**：
  - `src/OpenRevelare.Gui/Views/MainWindow.axaml`
  - `src/OpenRevelare.Gui/Views/MainWindow.Darkroom.cs`
  - `src/OpenRevelare.Gui/Views/MainWindow.WindowsPresentation.cs`
  - 新增纯逻辑分页模块 `src/OpenRevelare.Gui/Views/ContactSheetLayout.cs` + 对应单元测试
  - `src/OpenRevelare.Gui/Styles/Workspace.axaml`、`Assets/i18n/*.json`
- **关键交付**：
  - **3A（Cinema DI）**：统一 01/02/03 节点头、`WorkflowCurves` 移入 Node 03、R/G/B 印片光 `*,48` 脊线对齐、唯一 `Log 视图 (L)` 开关、时间线去原始符号。
  - **3B（Darkroom）**：左侧 `58 DIP` 专属光放校样工具条；合并单行 `36 DIP` 顶栏 + 紧凑 `[‹][›] [03/36 印样 ▾]`；拆除 `ContactGridFlyout` 落地 `ContactSheetLayer`（4×3 / 5×3 / 5×4 零裁切整页观片台）并严格接入 `UpdateManagedOverlay()`；克制轻拟物放大机控制台（`TimerWell` + 档位键 + 刻线滑块 + MGFB 7 档色条）；4 浮窗统一 `28 DIP` 标题栏；底栏反射 SDR 净化（保护除尘审核条独占权）。

### Phase 4：外围表面、5 级通知体系与视觉回归（Surfaces & Verification）
- **主要文件**：
  - `src/OpenRevelare.Gui/Views/ExportDialog.axaml(.cs)`
  - `src/OpenRevelare.Gui/Views/LibraryView.axaml(.cs)`
  - `src/OpenRevelare.Gui/Views/ImportDialog.axaml(.cs)`
  - `src/OpenRevelare.Gui/Views/SplitDialog.axaml`、`ContactSheetDialog.axaml`、`PreferencesDialog.axaml`、`SyncDialog.axaml`、`Welcome20Dialog.axaml`
  - `src/OpenRevelare.Gui/Views/MainWindow.axaml`（L1–L5 通知与 L3 单条折叠横幅、L4 `RollProgressCard` 右下角锚点）
  - `devtools/gui-preview/*`
- **关键交付**：5 类导出意图与目标软件交接说明；图库观片台卷墙与筛选栏减噪；导入/二级弹窗统一规范与提交契约；5 级通知与单条横幅防挤压；扩展 `devtools/gui-preview` 生成 2.0 全套表面（图库 / 底片校准 / 标准 / 电影 DI / 相纸放印 / 核心弹窗）的 Dark × Light × ZH × EN × `1280×800 / 1440×900` 回归截图并由 Gemini 逐张视觉检查。

### 通用验证命令（PowerShell 5.1）

```powershell
# 1. 全解 Release 零警告编译
dotnet build e:\Self-host_Project\open-revelare\OpenRevelare.sln -c Release -warnaserror

# 2. GUI 契约 / 暗房 / 多语言专项测试
dotnet test e:\Self-host_Project\open-revelare\src\OpenRevelare.Tests\OpenRevelare.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~PhaseB2UiContractTests|FullyQualifiedName~DarkroomWorkbenchTests|FullyQualifiedName~LocalizationParityTests|FullyQualifiedName~ContactSheetLayout"

# 3. 完整测试套件（阶段收尾 / 最终验收）
dotnet test e:\Self-host_Project\open-revelare\OpenRevelare.sln -c Release --no-build

# 4. 无头 GUI 视觉回归截图（参考 devtools/gui-preview/README.md）
dotnet run --project e:\Self-host_Project\open-revelare\devtools\gui-preview\Preview.csproj -c Release -- --help
```

---

## 六、新窗口全自动端到端推进模式（Autonomous Execution Protocol）

> **授权说明**：用户已明确授权新窗口**自行连续推进完 Phase 1 → Phase 2 → Phase 3A（电影 DI）→ Phase 3B（相纸放印）→ Phase 4（外围表面、通知体系与全套视觉回归）直到全部完工**，各阶段验收通过后**无需中途暂停等用户批准**，直接进入下一阶段。

### 6.1 阶段自治闭环（每个 Phase 严格执行）

对 `Phase 1 → Phase 2 → Phase 3A → Phase 3B → Phase 4` 依次执行以下 5 步闭环：
1. **定向读码**：只读本阶段涉及的源文件与对应规范章节（`09` / `10` / `11`），核实精确行号、绑定名与现有测试契约；
2. **全新派发 Codex**：编写自包含、精确到文件与符号的阶段 Spec，发起**全新 `codex_dispatch`**（`model: "gpt-6.3-astra"`, `reasoning_effort: "medium"`, `_client_toolSummary: "[gpt-6.3-astra·medium] Phase X ..."`），然后静默结束当前 turn 等待自动唤醒（严禁轮询）；
3. **独立验收门禁**：唤醒后由 Gemini 独立运行：
   - `dotnet build OpenRevelare.sln -c Release -warnaserror`（必须 0 警告 0 错误）；
   - 本阶段对应的专项测试（`PhaseB2UiContractTests` / `DarkroomWorkbenchTests` / `LocalizationParityTests` / `ContactSheetLayout` 等）；
   - `git diff` 逐项核对第 2 节已锁定决策与第 3 节工程硬约束（HWND Airspace、除尘优先、零算法/Schema/DNG 破坏、零 Emoji 残留）；
4. **失败自愈（最多 2 轮定向返工）**：若编译、测试或 diff 审核发现问题，用具体报错与 diff 证据 `codex_resume` 定向修复（仅限当阶段小修，避免上下文膨胀；若超 2 轮或遇 SSE 超时则开启轻量新任务聚焦修复），同时记录 `codex_feedback`；
5. **阶段收口与自动推进**：验收通过后，在工作区做阶段性状态自检（不破坏 `git` 历史，按需更新进度记录），**立即自动推进下一 Phase**，不在阶段间停下等待确认。

### 6.2 最终完工定义（Definition of Done，全部满足方可向用户交卷）

- [ ] Phase 1、Phase 2、Phase 3A、Phase 3B、Phase 4 全部落地且无遗留 TODO / 占位代码；
- [ ] `dotnet build OpenRevelare.sln -c Release -warnaserror` 零警告零错误；
- [ ] `dotnet test OpenRevelare.sln -c Release --no-build` 全解测试 100% 通过（含新增 `ContactSheetLayout` 边界测试）；
- [ ] 全局扫描 GUI 源码确认：零残留 Emoji/原始字符图标（`🔒 🔓 ⚡ ◀ ▶ ▾ × ?`）、零残留面向用户的「抢救」「底片建档」；
- [ ] 扩展并运行 `devtools/gui-preview` 生成 2.0 全部工作台（图库 / 底片校准 / 标准 / 电影 DI / 相纸放印 / 核心弹窗）的 Dark × Light × 中/英 × `1280×800 / 1440×900` 回归截图，且由 Gemini 用 `read_file` 实际逐张目检确认无裁切、无重叠、对比度清晰；
- [ ] 输出一份完整的最终验收总结报告（含改动文件清单、测试结果、视觉目检结论与任何需要用户真机复核的 Windows HWND 交互项）。

### 6.3 唯一允许暂停求助用户的条件

仅在遇到以下硬阻断时暂停并向用户汇报：
- 上游 Codex 网络/鉴权彻底不可用且重试无效；
- 发现与第 3 节硬约束直接冲突、无法在不破坏工程格式/核心算法前提下解决的架构矛盾；
- 需要真实物理硬件或用户手工点击才能解除的环境阻塞。
