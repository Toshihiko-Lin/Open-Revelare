# OpenRevelare v4 · 三模式范式分化实施交接文档（Handoff）

> **交接日期**：2026-12-27  
> **交接目的**：供新会话窗口**零失真接管**，直接启动 **Wave 1 → Wave 2 → Wave 3 → Wave 4** Avalonia / SkiaSharp 工程实施，无需重新讨论已拍板的设计与交互细节。  
> **权威定稿规范**：[`docs/gui-audit/14-v4-three-mode-paradigm-plan.md`](14-v4-three-mode-paradigm-plan.md)  
> **9 轮实渲染验收通过的交互式黄金视觉原型（可直接用浏览器打开参考每一个像素与动效）**：  
> `C:\Users\Junyan_Lin\.gemini\antigravity\brain\b88199e8-6356-4ab6-9aaa-52f9ca79a1af\scratch\openrevelare-v4-prototype.html`

---

## 一、仓库当前状态与 Git 基线

- **仓库路径**：`e:\Self-host_Project\open-revelare`（.NET 8 / Avalonia 11.2.3 / SkiaSharp 2.88.9）
- **基线提交**：`HEAD a6143a3`（`refactor(gui): move lens correction into film calibration panel`）
- **工作区清理**：此前存在的 10 个 v3 过渡未提交修改（曾把暗房普通 `FilmRail` 加回并新增 `"灯箱选片"` 词条）已按用户指令安全暂存：
  - `stash@{0}: On main: backup: pre-v4 darkroom filmrail interim patch`
  - **注意**：仅 `"灯箱选片": "Light table"`（`en.json` / `zh-CN.json`）在 v4 仍需复用，Wave 3/4 直接干净重新加入即可，**不要 pop 该 stash**。
- **本会话仅向仓库写入了两份设计文档**：
  - `docs/gui-audit/14-v4-three-mode-paradigm-plan.md`
  - `docs/gui-audit/15-v4-implementation-handoff.md`

---

## 二、不可回退的 12 条已锁定产品与物理交互红线

新窗口在架构设计、编写 Codex 规格与验收截图时，必须逐条守住以下经过用户 9 轮亲测确认的决策（**严禁擅自改回旧设计**）：

1. **全界面零圆形旋钮**：所有定量参数（含 DI 曝光/反差、暗房曝光/YMC/RGB/哑光/预闪）均使用**精密线性滑条**（双向零点刻线 + 数值拖拽精调 + 双击归零）；**仅保留** DI 2D 印片光平衡色轮（亮度加权平衡）和暗房放大机机身机械部件（立柱升降手轮、对焦轮、镜筒光圈环）。
2. **电影 DI 节点 Bypass 必须严格符合物理逻辑**：
   - `Film Cal` 永远锁定不可跳过；
   - `01 印片配光` / `03 输出微调` 在全默认无改动时显示「直通」且禁用跳过；
   - `02 印片胶片` **仅在选用 3D LUT 时允许跳过**（跳过得到中性正像），若已选「中性直出」则禁用跳过；
   - `Log 视图 (L)` 真实取样于 `01` 与 `02` 之间，开启时 `02`/`03` 节点自动呈现下游截断未介入态；
   - Bypass **仅作用于瞬态预览**，绝不污染 `.ncproj`、导出、同步或撤销栈。
3. **电影 DI 5 条自由拖拽分隔线**：监看↔节点图、上区↕下区、镜头轨高度、控制台左↔中、控制台 中↔右，均支持拖拽调整、双击复位与状态持久化。
4. **暗房三种真实解剖级灯头**：减色二向色方箱头（Durst/LPL，恒定卤素灯杯 + Y/M/C 滤片位移）、加色扁平 CNC 冷光 LED 头（Heiland 风格，无机械滤片导轨，定时区显 `Seconds[3]` 独立通道秒数）、黑白穹顶聚光多反差头（Beseler 风格 + `00–5` 滤片转轮）。
5. **无冗余变量、无假交互**：
   - **严禁**再做无意义的“模拟曝光倒计时运行按钮”；
   - **严禁**引入第二个互易律光圈曝光自由度（镜头光圈环仅作为 `±1.0 f` 整档曝光快捷拨环，与定时器 1:1 联动）；
   - **严禁**在放大机侧面画悬空预闪小灯泡（预闪仅由下方 `预闪 %` 滑条控制，镜头下微弱乳白漫射光呼应）。
6. **薄透镜皮腔对焦联动**：放大机立柱高度改变倍率 $M \in [1.00\times, 3.00\times]$ 时，负片台与镜头板间的褶皱皮腔按真实薄透镜公式 $u = f(1 + 1/M)$ 物理压缩/伸展，对焦轮同步旋转。
7. **升降放大机 + 拖相纸 = 真实光学放大裁切（`CropRect`）**：
   - 右侧相纸与四叶尺框保持固定物理尺寸；
   - 摇高灯头（`1.00×–3.00×`）并在 `适合` 视图下直接拖动相纸 = 调整光学裁切构图（拖时显示三分参考线，映射 `FrameParams.CropRect`，同步流向试条/校色环/导出）；
   - 切换 `负片 (N)` 时展示完整未裁切负片，并用暗化遮罩 + 琥珀色虚线框标出当前裁切区域。
8. **暗房负片端 vs 显影正片端严格边界**：
   - 放大机金属片夹台本身不透明（仅露左侧拉手）；
   - **置顶独立全左栏宽 `NegativeCarrierWindow`**（含实时琥珀色虚线裁切框）、**底部 `DarkroomCarrierStack` 堆叠片夹**、**底板迷你尺框投影**、以及**默认背光灯箱**全部显示真实负片（灯箱顶部可切回正片印样）；
   - 仅右侧主放印区与底部 `ProofingDock`（试条/校色环/号数）显示显影正片。
9. **可选相纸白边 + 支持导出带白边**：白边支持 **`无 | 3% | 6% | 10%`**（使用当前相纸实测 `Reflectance(-∞)` 真实纸基色，独立于四叶尺框开关），并升级导出管线支持把真实纸基白边经同一 `DarkroomRenderer.Encode` 编入成品。
10. **`195ms` 暗房关灯快门转换动效**：进出负片视图（`N`）触发 `75ms` 熄灯 + 暗谷无闪切换 + `120ms` 亮灯（可中断，Reduced Motion 0ms 直切），同步摆动红安全滤片。
11. **三模式统一观片放大与实体观片器**：
    - 三模式共享右上角 `适合 | 100% | 200%` + 单色矢量放大镜图标（`Z` 键、双击画面、指针锚定 `Ctrl+滚轮` 至 `450%`、放大态左键拖动平移）；
    - 暗房进入 `100% / 200%` 观片态后自动锁定光学裁切防误触；
    - 局部观片器（Loupe）默认口径 `~224 px`，进入观片器模式后**滚轮直接调大小（`150–360 px`）**、**`Shift+滚轮` 调倍率（`1.8×–6.0×`）**、`Alt` 临时按住呼出、`Esc` 退出；标准/DI 为精密圆角方窗，暗房为圆形金属对焦镜，且**在放大机底板右侧建有实体 2.5D 对焦放大镜模型**（点击即“拿起”进入观片器模式并呈琥珀高亮）。
12. **色管安全铁律**：无论哪个模式，紧贴照片预览区的衬底与观片器内部永远保持 **100% 0 彩度中性灰**，放大机滤片光锥严禁污染右侧放印预览区。

---

## 三、核心代码地图与测试/回归锚点

| 区域 | 关键文件 | v4 改造重点 |
|---|---|---|
| **工作区壳层与响应布局** | `src/OpenRevelare.Gui/Views/MainWindow.axaml`<br/>`src/OpenRevelare.Gui/Views/MainWindow.Responsive.cs`<br/>`src/OpenRevelare.Gui/Styles/Workspace.axaml` | 拆分三套工作台拓扑，用强类型 `WorkspaceLayoutKey` 替换旧 `(mode, rail, darkroom, contacts)` 缓存键，建立 `PreviewViewport` / `CurveEditor` / `Scopes` 单一所有权迁移 |
| **观片缩放与 Loupe** | `src/OpenRevelare.Gui/Views/MainWindow.Preview.cs`（及缩放/平移相关局部类） | 统一三模式 `适合 / 100% / 200%`、`Ctrl+滚轮` 锚点缩放、放大态拖动平移、大尺寸滚轮可调 Loupe（暗房圆形对焦镜 + 实体模型双向状态绑定） |
| **电影 DI 工作台** | `src/OpenRevelare.Gui/Views/MainWindow.Inspector.cs`<br/>`src/OpenRevelare.Gui/ViewModels/MainViewModel.Workbench.cs`（及 DI 相关 VM） | 新建 `CinemaWorkspace`（顶部宽监看 + 右上串联节点图 + 5 条持久化 `GridSplitter` + 全宽镜头轨 + 底部三区控制台）；新增瞬态预览 Bypass 快照（写入 `PreviewParametersKey`）与 2D 色轮原子单次撤销事务 |
| **暗房光学工作台** | `src/OpenRevelare.Gui/Views/MainWindow.Darkroom.cs`<br/>`src/OpenRevelare.Gui/ViewModels/MainViewModel.Darkroom.cs`<br/>`src/OpenRevelare.Gui/Controls/DarkroomHdCurveView.cs` | 新建 `DarkroomEnlargerRigView`（SkiaSharp 2.5D 静态缓存 + 局部脏区重绘）、`NegativeCarrierWindow`、`DarkroomCarrierStack`、`195ms` 关灯快门动效；扩展 `RequiresManagedOverlay` 增加 `_contactsTransitioning` 守卫 Windows HWND Airspace |
| **核心数学与导出白边** | `src/OpenRevelare.Core/Rendering/WorkflowSettings.cs`<br/>`src/OpenRevelare.Core/Color/Darkroom/DarkroomEnlargerMath.cs`<br/>`src/OpenRevelare.Core/Color/Darkroom/DarkroomRenderer.cs`<br/>`src/OpenRevelare.Core/Export/`（导出合成链） | 光学裁切对接 `FrameParams.CropRect`；新增可选相纸白边比例（`0/3/6/10%`）与导出包含真实纸基白边的统一 `DarkroomRenderer.Encode` 编码路径；严禁改动既有 H&D 与曝光核心数学 |
| **自动化测试与视觉回归** | `src/OpenRevelare.Tests/Gui/SheetsAndUi/PhaseB2UiContractTests.cs`<br/>`src/OpenRevelare.Tests/Gui/ViewModels/DarkroomWorkbenchTests.cs`<br/>`devtools/gui-preview/V2AuditPreview.cs`<br/>`devtools/gui-preview/WorkspacePreview.cs` | 保留 Standard 黄金回归；按 Wave 2/3/4 同步升级 DI 与 Darkroom 布局契约测试，新增 Bypass 导出隔离、2D 色轮加权平衡、光学裁切/白边导出、HWND 托管态生命周期断言，并扩展 `gui-preview` 捕获三模式新工作台截图 |

---

## 四、四波次执行清单与每波验收门禁

建议严格按 **1 个 Wave = 1 次独立 Codex 实施 + 独立 Gemini 构建/测试/视觉截图验收 + 独立提交** 的节奏推进：

### Wave 1 · 工作区壳层解耦 + 三模式统一观片放大/Loupe 地基
- **目标**：
  1. 抽取 `Standard` / `CinemaDi` / `Darkroom` 三套独立布局路由与强类型 `WorkspaceLayoutKey`；
  2. 建立 `PreviewViewport` / `CurveEditor` / `Scopes` 单一所有权安全迁移，确保快速连切三模式 + 上下文工具（底片校准/裁切/除尘/卷信息）零重复挂载、零泄漏；
  3. 落地三模式统一的 `适合 | 100% | 200%` + `Z` 键 + 双击 + `Ctrl+滚轮` 锚点缩放 + 放大态拖动平移 + 大尺寸滚轮可调局部观片器（Loupe）；
  4. **先冻结 `Standard` 模式基准截图**。
- **验收**：`dotnet build -c Release -warnaserror` 零警告、`dotnet test -c Release` 全绿、`devtools/gui-preview` 对比确认 `Standard` 零视觉回归。

### Wave 2 · 电影 DI 达芬奇控制台重构
- **目标**：
  1. 移除 DI 模式下右侧 `348 DIP` 表单栏，落地 `CinemaWorkspace`（顶部宽监看 + 右上交互串联节点图 + 5 条可拖拽持久化 `GridSplitter` + 全宽可折镜头轨 + 底部全宽三区控制台）；
  2. 实现严格物理逻辑的单节点 Bypass（瞬态预览隔离，含导出/`.ncproj` 隔离单测）与 `Log 视图 (L)` 探针；
  3. 实现亮度加权平衡 2D 印片光色轮（方向保真限幅 + 原子单次撤销事务）+ RGB 垂直推杆/步进 + 精密线性曝光/反差滑条 + 宽 LUT 选片墙/曲线 + 宽示波器。
- **验收**：新增单元/UI 契约测试全绿；`1000×700 / 1280×800 / 1440×900` 中英双主题 `gui-preview` 截图逐张目检通过。

### Wave 3 · 暗房真实 2.5D CG 放大机光学台 + 光学裁切 + 白边导出
- **目标**：
  1. 拆除暗房旧右侧表单栏与普通左栏；搭建 `388 DIP`（可拖宽 `340–480`）暗房左光学台；
  2. 落地置顶全宽 `NegativeCarrierWindow`（实时负片 + 琥珀虚线裁切框）与居中 `DarkroomEnlargerRigView`（纯 SkiaSharp 2.5D：三真实灯头 YMC/RGB/聚光多反差、薄透镜自动对焦皮腔、立柱升降 + 相纸内拖拽真实光学裁切映射 `CropRect`、整档光圈环、红滤片 `195ms` 关灯转换、底板实体对焦放大镜模型联动 Loupe）；
  3. 落地全线性定量控制区（含加色三通道秒数 `Seconds[3]`、无旋钮/无假倒计时/无侧臂预闪灯泡）；
  4. 升级可选相纸白边（`无 | 3% | 6% | 10%`）+ 独立尺框开关 + 导出包含真实纸基白边；重塑底部 `ProofingDock`（继承光学裁切）。
- **验收**：彩纸（YMC / RGB）与黑白多反差（`00–5`）全覆盖；光学裁切与带白边导出像素/色度测试全绿；`gui-preview` 逐张目检中性灰衬底零色偏、无裁剪。

### Wave 4 · 物理堆叠片夹、全工作区负片灯箱与全平台抛光
- **目标**：
  1. 落地 `DarkroomCarrierStack`（3–5 负片卡堆叠、可中断 `180–240ms` 悬停扇开、抽拉换片联动片夹窗与灯头拉手、Reduced Motion 瞬间贴合）；
  2. 升级全工作区背光负片 `ContactSheetLayer`（顶部可切正片印样、跨页 `Ctrl/Shift` 批选）；
  3. 在 `MainWindow.Darkroom.cs` 中以 `_contactsTransitioning` 严格加固 Windows 原生 HWND Airspace 动画时序；
  4. 200% DPI 性能剖析（Skia 放大机单帧 ≤3–4ms、零空闲重绘）与全解测试/双语双主题视觉全量回归。
- **验收**：全解 `dotnet build -c Release -warnaserror` + `dotnet test -c Release` 100% 通过，`gui-preview` 全矩阵目检零缺陷。

---

## 五、Gemini × Codex 协作实战避坑提示（本会话实测经验）

1. **Codex 模型与推理挡位**：优先显式传 `model: "gpt-6.3-astra"`、`reasoning_effort: "medium"`（本会话 9 轮全部稳定一次过，耗时 3–8 分钟）。
   - **避免**使用 `gpt-6.2-sol`（当前会直接报 `web_search tool is not available`）；
   - **避免**单次超大规模 `high`-effort 审计任务（容易触发 SSE 300s idle timeout）；每个 Wave 拆成边界清晰的独立自包含规格。
2. **异步卫生**：派发 `codex_dispatch` 后严禁轮询 `codex_status` 或 `sleep`，直接交回等待自动唤醒；多任务并行时务必开启 `use_worktree: true`。
3. **独立验收铁律**：每一波 Codex 完成后，Gemini 必须独立执行 `dotnet build -c Release -warnaserror`、`dotnet test -c Release` 及 `devtools/gui-preview` 渲染并亲自用 `read_file` 目检所有关键截图（重点盯重叠、裁切、中文换行、中性灰 0 彩度与浅色主题对比度）。
4. **PowerShell 5.1 语法提示**：本机默认壳为 Windows PowerShell 5.1，禁止 `&&`/`||`（用 `;` 并检查 `$LASTEXITCODE`）。
