# OpenRevelare 仓库规整与架构演进路线图

> **文档定位**：这是一份**可跨对话续接的活路线图与执行追踪器**。当上下文过长、需要新开对话或中途切换任务时，只需让 Agent 读取本文件即可立即恢复完整进度、架构边界、安全红线与下一步行动。
>
> **审计基线**：2026-12-20 `main`（`33e47b2`），由 Gemini 与 Codex（`gpt-6.3-astra · high`）双视角独立审计后综合制定。  
> **工作平台**：本机为唯一工作平台（Windows `e:\Self-host_Project\open-revelare`）。

---

## 0. 快速续接指针（新对话必读）

- **当前所处阶段**：`Phase 0` 首批清理与 `Phase 2 / P2-1` 已验收并分批提交（`945663f`、`d29cd73`、`0958d80`）
- **下一顺位任务**：
  1. 根据用户对 `scratch/`、`artifacts/`、`publish/`、剩余 8 个本地分支/2 个 worktree 与 `.git gc` 的最终确认，收尾 `Phase 0`；
  2. 进入 `Phase 1`（`P1-1` ~ `P1-4`：文档索引、工具 CI、过时注释修正、CI/Release 原生装配统一）；
  3. 推进 `Phase 2 / P2-2`（建立 `OpenRevelare.Application` 纯 C# 应用层）。
- **核心架构铁律（严禁违背）**：
  1. 保留健康的底层依赖方向：`ColorManagement ← Core ← Application ← Cli / Gui`，以及 `Presentation ← Presentation.Win32 / Presentation.MacOS ← Gui`。
  2. **`Application` 层绝不引用 `Avalonia`、`SkiaSharp` 或 `OpenRevelare.Gui`**。
  3. **先锁行为测试 → 再抽协作对象 → 最后挪物理目录**；目录移动与算法改动必须拆成独立提交。
  4. **暂不改命名空间**：`Core`、`Gui/Services`、`Tests` 首轮按领域分物理子目录时保留原命名空间，避免破坏 XAML、序列化与反射工具。
  5. **禁止合并 LegacyV1 / ManagedV2 / HDR 渲染路径**（`Stage2.cs` / `ColorPipeline.cs` 操作顺序与编码域不同）；拆分 `FilmBase.cs` 时必须保留算法注释与原有公共门面。
  6. **明确不做的低 ROI 项**：不重写公共 Git 历史；暂不上 Git LFS；不合并 `DeepWb.Onnx` 与 `PureNeg.ModelHost`；不拆生成文件 `CameraMatrixFallback.cs`；暂不硬移根目录 `open-revelare.iss`。
- **常用本地验证命令**：
  ```powershell
  dotnet build OpenRevelare.sln -c Release
  dotnet test OpenRevelare.sln -c Release
  ```

---

## 1. Phase 0 — 工作区与 Git 卫生治理

### 已完成（2026-12-20）

- [x] **P0-1**：清理 `.git/` 内 15 个 `*.sync-conflict-20260927-*` 历史同步冲突副本，并清理已收录在 `CHANGELOG.md` 中的遗留文件 `.git/release-v1.8.6-notes.md`。
- [x] **P0-2**：清理全部可再生构建输出与工具依赖缓存，共释放 **18.52 GiB**：
  - `src/*/bin` & `obj`（含 `Gui/bin` 7.48 GiB、`Tests/bin` 6.18 GiB、`Cli/bin` 1.02 GiB 等十余个历史自定义 `-c` 配置残留）
  - `benchmarks/*/bin` & `obj`（819 MiB）
  - `docs/gui-audit/preview/bin` & `obj`（952 MiB）
  - `docs/gui-concept/stageshow/node_modules` & `dist`（101 MiB）
  - 空目录 `components/` 与临时 `.visual-check/`
- [x] **P0-4a**：安全删除 **31 个已合并入 `origin/main` 的本地分支**（含 `main.sync-conflict-*` 与重复的 `ready/pr-15..18`）。
- [x] **P0-6**：更新 `.gitignore`，补充 `/.visual-check/`、`**/__pycache__/`、`*.py[cod]`。

### 待用户拍板后执行（安全清单已核实）

- [ ] **P0-3：`scratch/`（38.4 GiB）、`artifacts/`（23.5 GiB）与 `publish/`（298 MiB）分类清理**
  - **⚠️ 必须保留/移至仓库外原片目录（勿直接删除）**：
    - `scratch/olympus-import/`（10.77 GiB，167 个 RAW）
    - `scratch/real-import/`（8.06 GiB，72 个 RAW）
    - `scratch/import-perf-sources/`（2.25 GiB，37 个 RAW）
    - `scratch/performance/`（465 MiB，含 1 个 RAW 与图片）
    - `artifacts/v1.11.0-verification/`（1.04 GiB，含 5 个 RAW）
    - `artifacts/progress-import-fixture/`（900 MiB，含 72 个 RAW）
    - `artifacts/negpy-reference/`（2.23 GiB，参考代码库）、`artifacts/5219-cache/`、`artifacts/old01-cache/`（1.20 GiB 复现缓存）
    - 其他含少量 RAW 的小目录（`scratch/` 另有约 126.5 MiB 零散 RAW）
  - **✅ 纯一次性编译/测试产物（可放心清理，合计约 33+ GiB）**：
    - `scratch/` 内 30+ 个一次性 `dotnet build -o` 输出目录（如 `pureneg-*-build`、`heic-test-artifacts`、`lama-tests`、`ui-preview-*` 等，合计 ~16+ GiB）
    - `artifacts/` 内 30+ 个一次性 QA/编译输出目录（如 `revert-extra-ui`、`phase7-build`、`lens-panel-qa`、`ci-build-fix`、`tests-progress-*`、`gui-progress-*`、`pureneg-*` 等，合计 ~17+ GiB）
    - `publish/crop-preview-fix` & `publish/crop-preview-fix-1.8.6.3`（合计 298 MiB，早期 v1.8.6.3 发布验证包）
- [ ] **P0-4b：剩余 8 个本地分支与 2 个 Worktree 清理（已核实全部功能均已合入 `main`）**
  - 已合并进 `main`（仅因曾跟踪旧远端分支被 `git branch -d` 拦截，可用 `-D` 清理）：`codex/pureneg-platform-models`、`feat/cosited-filmbase-and-atomic-export`、`feat/hdr-output-target`
  - 已核实通过 squash merge 合入 `main` 的历史分支与 worktree：
    - `codex/fix-pr-7`（关联外部 worktree `C:/Users/Junyan_Lin/.codex/worktrees/review-pr-7/open-revelare`，占 1.04 GiB）→ 已被 `67dda02` / `9030ed0` 替代合入
    - `pr-7-verify`（关联 `.claude/worktrees/wizardly-solomon-ceabb4`，占 33 MiB）→ 已被 PR #9 (`3147ece`) 与 Lensfun 合入
    - `codex/pr9-lens-correction` → 已 squash merge 为 `3147ece`
    - `codex/pr10-polish-snapshot` → 已合入为 `ae30b70`
    - `fix/test-data-isolation` → `git cherry` 确认补丁完全等价于 `main`
- [ ] **P0-5：`.git/` 不可达松散对象回收（可回收约 1.30 GiB）**
  - 已核实 2 个 2026-12-14 的不可达提交（`625c5e8` PURE Neg 训练样本控制、`5d68c42` 分割裁切与除尘坐标对齐）均已整合提交在 `main` 的 `5aa613b` 中。
  - 待用户确认 P0-4b 后执行 `git gc --prune=now`（或常规 `git gc`），`.git/` 将从 1.36 GiB 降至 ~60 MiB。

---

## 2. Phase 1 — 文档索引、工具守护与构建管线收敛（低风险）

- [ ] **P1-1：文档分类与索引 (`docs/README.md`)**
  - 区分「长期活文档」「研究笔记」「校准脚本（保留 `docs/calibration/gen_fallback_table.py`！）」「历史审计归档」。
  - 将根目录过时的 `LENSFUN-INTEGRATION.md` 与 `docs/gui-audit/` 历史快照标注基线日期与 commit（`0e63838`）并归档至 `docs/archive/`。
- [ ] **P1-2：7 个主方案外工具的 CI 编译守护**
  - 为 `benchmarks/*`（6 个项目）与 `docs/gui-audit/preview/Preview.csproj` 建立独立工具解决方案（如 `OpenRevelare.Tools.sln`）或 CI 编译任务，并验证其反射依赖的 `MainViewModel` 入口（`EncodeCanonicalFallbackSrgb`、`_currentFrame`、`_previewWorking` 等）不发生无声破坏。
- [ ] **P1-3：统一 CI / Release 原生资产装配与 `Directory.Build.targets` 能力开关**
  - 抽离 `ci.yml` 与 `release.yml` 中重复的手工复制和哈希校验为统一脚本 `packaging/ci/stage-native`（按 RID + 能力清单装配）。
  - 将 `Directory.Build.targets` 中名实不符的 `_NeedsRaw` 拆分为显式能力开关（Raw / Compute / HEIF），并统一 `ColorManagement.csproj`、`Presentation.Win32.csproj`、`Gui.csproj` 的跨 RID 资产策略。
- [ ] **P1-4：清理过时注释与构建冗余**
  - 更新 `MainViewModel.cs` 顶部已严重滞后的架构注释、`Project.cs` 版本号注释、`OpenRevelare.Tests.csproj` 的 GUI 引用注释、`packaging/lcms/build-unix.sh:119` 的 `README.en.md` 注释，以及 `Directory.Build.props` / `Core.csproj` 重复项。
- [ ] **P1-5（可选，P1-2 稳定后）：将可执行工具移出 `docs/`**
  - 将 `docs/gui-audit/preview` 与 `docs/gui-concept/stageshow` 迁至 `devtools/`（注意根 `.gitignore` 忽略了 `/tools/`，避免踩坑）。

---

## 3. Phase 2 — 代码隐患修复与核心架构解耦（核心高收益）

> 每个子任务对应 **1 个独立可回滚 PR**，必须通过全量 `dotnet test OpenRevelare.sln -c Release` 验收。

- [x] **P2-1（已完成 — 提交 `d29cd73`、`0958d80`）：修复 2 处真实代码隐患并补测试**
  1. `src/OpenRevelare.Core/TiffIO.cs`：将 `_warningsSuppressed` 和 `_extenderRegistered` / `_parentExtender` 改为线程安全的一次性注册（锁 + `Volatile` 且先注册再置位），补充并行读写与 CJK `EXIFUserComment` 并发单元测试。
  2. `src/OpenRevelare.Cli/Program.cs` & `ManagedCliPipeline.cs`：
     - 新增 `--hdr-peak-nits <nits>` 选项（供 CLI 构造真正的显示参考 HDR 目标）；
     - 修正 `--heic-adaptive` 路由：仅在 `OutputIntent != OutputIntent.None && ResolvedOutputTarget.IsExtended` 时走增益图自适应 HDR HEIC；`--intent none` + `--heic-adaptive` 明确报错拒绝，不误将场景线性 ACEScg 送入增益图编码；
     - 复用 `Pipeline.RenderHdrWithSdrBase`，消除重复渲染与重复调用 `HdrGainMap.ColourMatchedSdrBase`；
     - 补充 CLI 参数与 HEIC 路由端到端测试。
- [ ] **P2-2：创建 `src/OpenRevelare.Application/` 纯 C# 应用层（零 Avalonia/SkiaSharp 依赖）**
  - 试点迁移：`DecodeBatchPlan.cs`、`BoardCutAnalysis.cs`、`BatchExportJob.cs`（随后逐步剥离 `SourceStamp`、`Catalog`、`BatchExportStore`、`BatchExportReport`、`ImportFiles`、`PureNegModelSession` 等 52 个非 UI 服务对 `Gui.Models`/`Settings.Current`/`Loc` 的直接依赖）。
- [ ] **P2-3：抽取 `PhotoExportService`（打通 GUI 与 CLI 导出编排）**
  - 从 `MainViewModel.Roll.cs`（L1582–1888）与 `MainViewModel.Export.cs` 抽出统一导出计划、格式分派（TIFF/JPEG/HEIC/DNG/HDR GainMap）、原子写出与进度/取消接口；让 `OpenRevelare.Cli` 与 `OpenRevelare.Gui` 共享同一导出管线。
- [ ] **P2-4：抽取 `ProjectSession`（工程状态与持久化生命周期）**
  - 从 `MainViewModel.Project.cs`、`MainViewModel.cs` 抽出 `.ncproj` 读写、修订冲突检测、dirty 追踪、源指纹与目录同步；`RollAutoSave` 退回为薄 UI 定时适配器。
- [ ] **P2-5：抽取 `DecodeScheduler`、`PreviewCoordinator` 与统一缓存压力协调器**
  - 用显式资源租约取代 `ImageIo.cs` 的静态 `GateLock` + `[ThreadStatic] _ownsExport`（消除未来 async 改写时的线程归属隐患）；
  - 统一协调 6 层缓存（`RawSourceCache`、`PreviewCache`、`RollTileCache`、`PreparedPreviewCache`、`FilmPreviewCache`、`ComposedBaseCache`）的失效顺序、内存预算与关闭前任务组排空契约。
- [ ] **P2-6：瘦身 `MainWindow` 代码后置（5,831 行 → 薄视图适配）**
  - 分 3–4 个小 PR 抽出 `ImportWorkflow`、`CloseCoordinator`、`DustReviewController` / `DustTrainingSession`、`UpdateCoordinator`；逐步把核心用户操作收口到 ViewModel 命令。
- [ ] **P2-7：平铺目录按领域整理 + 测试程序集拆分**
  - `OpenRevelare.Core/`（103 文件）→ `Imaging/`、`Input/Raw/`、`Input/Tiff/`、`Calibration/`、`Film/`、`Color/`、`Rendering/`、`Lens/`、`Export/`、`Projects/`、`Runtime/`（首轮**保留 `namespace OpenRevelare.Core`**）。
  - `OpenRevelare.Tests/`（177 文件）先按目录归类，再拆分为 `OpenRevelare.Core.Tests`、`OpenRevelare.Application.Tests`、`OpenRevelare.Gui.Tests`（确保每个测试程序集都保留 `TestDataIsolation` `[ModuleInitializer]`、`InternalsVisibleTo`、`Golden` 与 `Fixtures` 路径）。
- [ ] **P2-8：核心巨型文件渐进拆分（高风险，黄金像素守护）**
  - 顺序：`TiffIO.cs`（2,033 行）→ `Project.cs`（829 行）→ `RawDecode.cs`（1,630 行，消除 `LinearDngCache` 静态可变委托注入）→ `FilmBase.cs`（3,020 行，保留 `FilmBase` 公共门面与全部算法注释）→ `Stage2.cs`（仅提取纯参数计算，保持三条路径独立执行顺序）。

---

## 4. Phase 3 — 长期防回退护栏

- [ ] **P3-1**：新增自动化架构依赖测试（验证 `Core`/`Application` 零引用 `Avalonia`/`SkiaSharp`/`Gui`）。
- [ ] **P3-2**：CI 增量统计完整类型（合并 partial）行数与跨文件共享字段水位，防上帝类反弹。
- [ ] **P3-3**：将本地真实 RAW 测试集与参考工程迁出仓库，通过环境变量（如 `OPENREVELARE_TEST_MEDIA_DIR`）引用。
- [ ] **P3-4**：建立新增大二进制资产（模型、LUT、截图）审查基线与四平台 RID 发布资产清单校验。

---

## 5. 执行日志（Progress Log）

| 日期 | 阶段/项 | 摘要 | 验证 / 结果 |
|---|---|---|---|
| 2026-12-20 | 审计 | 完成 Gemini + Codex (`gpt-6.3-astra·high`) 双视角只读审计，确立 P0–P3 路线图 | `git status` 干净 |
| 2026-12-20 | P0-1/2/4a/6 | 清理 `bin/obj`/`node_modules`/空目录、15 个 `.git` 同步冲突文件、31 个已合并本地分支，更新 `.gitignore`（`945663f`） | 释放 **18.52 GiB** |
| 2026-12-20 | P2-1 | 修复 `TiffIO`/`ScannerDng` 全局初始化并发竞态（`d29cd73`）与 CLI `--hdr-peak-nits`/`--heic-adaptive` 路由与重复配色（`0958d80`），新增 `TiffRuntimeTests` 与 `CliHeicAndExportTests` | `Release` 0 警告，全量测试 **2,069 passed / 0 failed / 10 skipped** |
