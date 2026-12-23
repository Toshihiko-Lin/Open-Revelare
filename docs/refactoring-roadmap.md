# OpenRevelare 仓库规整与架构演进路线图

> **文档定位**：这是一份**可跨对话续接的活路线图与执行追踪器**。当上下文过长、需要新开对话或中途切换任务时，只需让 Agent 读取本文件即可立即恢复完整进度、架构边界、安全红线与下一步行动。
>
> **审计基线**：2026-12-20 `main`（`33e47b2`），由 Gemini 与 Codex（`gpt-6.3-astra · high`）双视角独立审计后综合制定。  
> **工作平台**：本机为唯一工作平台（Windows `e:\Self-host_Project\open-revelare`）。

---

## 0. 快速续接指针（新对话必读）

- **当前所处阶段**：**全部路线图项（`Phase 0`、`Phase 1` `P1-1`~`P1-5`、`Phase 2` `P2-1`~`P2-8`、`Phase 3` `P3-1`~`P3-4`）100% 完成并分批提交**，仓库干净、五套 .NET 测试程序集并行 **2,216 passed / 0 failed / 10 skipped** + Python CI 守卫 **22/22 passed**（三平台 CI 已接入架构依赖、复杂度水位、大资产基线与四 RID 发布清单四重护栏）。
- **后续长期演进建议**：
  1. 按需将本机 `scratch/` / `artifacts/` 内真实 RAW 原片迁至仓库外目录并设置 `OPENREVELARE_TEST_MEDIA_DIR`；
  2. 后续如继续瘦身 `MainViewModel`（当前 22 partial / 13,145 行 / 247 共享字段）或 `MainWindow`（7 partial / 5,662 行 / 87 共享字段），每次收口后执行 `python3 packaging/ci/check-complexity-watermarks.py --update-baseline` 向下锁紧水位。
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

### 二批清理已完成（2026-12-20，累计释放 ~54.93 GiB）

- [x] **P0-3**：严格跳过所有含相机原片（`.orf`/`.raf`/`.dng` 等）、大图 `.tif`、非测试夹具 `.ncproj` 及白名单复现缓存的目录，安全删除 `scratch/`、`artifacts/`、`publish/` 内 **122 个**纯一次性编译/测试输出目录，释放 **33.99 GiB**（`scratch/` 保留 22.50 GiB 原片与项目数据，`artifacts/` 保留 5.72 GiB 参考与复现数据，`publish/` 清空）。
- [x] **P0-4b**：移除 2 个已合入的 PR #7 worktree（~1.07 GiB），删除剩余 8 个已核实合入 `main` 的历史本地分支（本地仅保留 `main`）。
- [x] **P0-5**：确认 2 个 2026-12-14 不可达提交（`625c5e8`、`5d68c42`）已合入 `5aa613b` 后执行 `git gc --prune=now`，`.git/` 从 **1,392.06 MiB 降至 39.81 MiB**（回收 **1.35 GiB**）。

---

## 2. Phase 1 — 文档索引、工具守护与构建管线收敛（全部已完成）

- [x] **P1-1（已完成 — 提交 `3f410df`）**：建立 `docs/README.md` 索引；将根目录过时的 `LENSFUN-INTEGRATION.md` 归档至 `docs/archive/LENSFUN-INTEGRATION.md` 并附现行实现指引；在 `docs/gui-audit/README.md` 标注 `2026-11-01 / 0e63838` 历史快照基线。
- [x] **P1-2（已完成 — 提交 `57023be`、`01941a6`）**：新建 `OpenRevelare.Tools.sln` 覆盖 6 个 `benchmarks/*` 与 `Preview.csproj`，接入三平台 CI `-warnaserror` 编译守护，并新增 11 项工具反射契约测试（`ToolReflectionContractTests.cs`）；同步在 CI、README、CONTRIBUTING 和 PR 模板中显式指定 `OpenRevelare.sln`。
- [x] **P1-3（已完成 — 提交 `01941a6`）**：新增跨平台 `packaging/ci/stage-native.py` 及 5 项单元测试（`test_stage_native.py`），统一 `ci.yml` 与 `release.yml` 的四 RID 原生资产装配与 SHA-256 校验；将 `Directory.Build.targets` 的 `_NeedsRaw` 拆为显式能力开关（`_NeedsRawAssets` / `_NeedsComputeAssets` / `_NeedsHeifAssets`）。
- [x] **P1-4（已完成 — 提交 `7d8208c`）**：修正 `MainViewModel.cs`、`Project.cs`、`OpenRevelare.Tests.csproj`、`packaging/lcms/build-unix.sh` 过时注释，清理 `Directory.Build.props` 与 `OpenRevelare.Core.csproj` 重复项。
- [x] **P1-5（已完成 — 提交 `d4436e0`）**：以 `git mv` 将 `docs/gui-audit/preview` → `devtools/gui-preview`、`docs/gui-concept/stageshow` → `devtools/stageshow`（全部 23 文件保留重命名历史），新增 `devtools/README.md` 并更新 `OpenRevelare.Tools.sln`、脚本与全部文档相对路径，`docs/` 现已彻底为零 `.csproj` / 零 `package.json` 的纯文档目录。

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
- [x] **P2-2（已完成 — 提交 `cc0c3d9`）**：新建 `src/OpenRevelare.Application/` 纯 C# 应用层（零 Avalonia/SkiaSharp/Gui 依赖），接入 `OpenRevelare.sln` 与 `OpenRevelare.Tools.sln`，保留 Git 重命名历史首批迁入 6 个零 UI 服务（`DecodeBatchPlan`、`BoardCutAnalysis`、`BatchExportJob`、`NaturalOrder`、`WbMath`、`NeutralPatch`）。
- [x] **P2-3（已完成 — 提交 `ee9f311`、`9097e78`）**：在 `OpenRevelare.Application/Export/` 新增不可变 `PhotoExportRequest` + `PhotoExportService` 及 22 项单测；将 `MainViewModel.Roll.cs`（净减 110 行）与 `OpenRevelare.Cli` 的 TIFF/JPEG/HEIC/DNG/HDR 增益图导出路由统一收口，并补齐 CLI `Ctrl+C` 取消传递。
- [x] **P2-4（已完成 — 提交 `221f5df`、`cd9ad13`）**：在 `OpenRevelare.Application/Projects/` 新增零 UI 依赖的 `IProjectStore`/`FileProjectStore`、`AutoSaveCoordinator`、`ProjectSession` + `ProjectSaveState` 及 12 项单测；将 `RollAutoSave` 瘦身为 46 行 `DispatcherTimer` 适配器，收拢 `MainViewModel` 6 项工程持久化可变状态（净减 101 行）。
- [x] **P2-5（已完成 — 提交 `c969a67`、`b9ce80c`）**：在 `OpenRevelare.Application/Imaging/` 新增可实例化、使用 `AsyncLocal<ExportLease>` 的 `DecodeScheduler` 及 `CachePressureCoordinator` 与 29 项确定性单测；将 `ImageIo.cs`（净减 170 行）与 `MainViewModel` 多级缓存清理/导出内存压力裁剪统一委托至应用层。
- [x] **P2-6（已完成 — 提交 `be39f7b`、`e9e9ed2`、`3e217bb`、`6e462c1`）：瘦身 `MainWindow` 代码后置**
  - [x] **P2-6A**：新增 `ExitSaveWorkflow` 与 `UpdateWorkflow<T>`（26 项单测），将关闭保存恢复与更新编排从 `MainWindow.axaml.cs` 解耦。
  - [x] **P2-6B**：新增零 UI 依赖 `ImportWorkflow` 与无 Avalonia 依赖 `DustTrainingSession`（23 项单测），从 `MainWindow.Import.cs`/`MainWindow.axaml.cs`/`MainWindow.PureNeg.cs` 剥离拖放导入路由、导入管线与 9 项训练样本状态字段（`MainWindow.PureNeg.cs` 净减 155 行）。
- [x] **P2-7（已完成 — 提交 `96f4f1b`、`f26bf8e`、`1b7e216`、`b4da8c8`）：平铺目录按领域整理 + 测试程序集拆分**
  - [x] **P2-7A**：`OpenRevelare.Core/` 103 个平铺 `.cs` 文件已按 11 个领域子目录（`Imaging/`、`Input/Raw/`、`Input/Tiff/`、`Calibration/`、`Film/`、`Color/`、`Rendering/`、`Lens/`、`Export/`、`Projects/`、`Runtime/`）完成 100% 纯物理重命名（零代码改动、保留 `namespace OpenRevelare.Core`），并同步更新 6 处活文档与校准脚本路径。
  - [x] **P2-7B**：
    - 第一阶段（`1b7e216`）：`OpenRevelare.Tests/` 全部 188 个平铺 `.cs` 文件以 100% 纯 `git mv` 归入 `TestSupport/`、`Architecture/`、`Application/`、`Cli/`、`Presentation/`、`Core/*`、`Gui/*` 子目录（保留 `namespace OpenRevelare.Tests`，零代码修改）；
    - 第二阶段（`b4da8c8` + `CfaDngFixture` 直调收尾）：拆分为 `OpenRevelare.Core.Tests`（Core + ColorManagement + Presentation + `Fixtures/` + `Golden/`，892 passed / 9 skipped）、`OpenRevelare.Application.Tests`（Application + CLI，166 passed）与 `OpenRevelare.Tests`（GUI + 架构守卫，1,078 passed / 1 skipped），各测试程序集拥有独立临时隔离根（`OpenRevelare-core-tests` / `OpenRevelare-application-tests` / `OpenRevelare-tests`）与零 GUI 依赖守卫测试，并同步更新 `OpenRevelare.sln`、`InternalsVisibleTo`、`packaging/macos/test-export-filesystems.sh` 与活文档。
- [x] **P2-8（已完成 — 5/5 全部收官）：核心巨型文件渐进拆分（高风险，黄金像素守护）**
  - [x] **P2-8 (1/5) `TiffIO.cs`**（`7f0f2d9`）：2,046 行拆解为 6 个单一职责内部类（`TiffRuntime` 249 行、`TiffColorTransform` 229 行、`TiffRegionDecoder` 318 行、`TiffManagedReader` 406 行、`TiffReader` 490 行、`TiffWriter` 374 行），`TiffIO.cs` 收敛为 195 行薄门面（保留全部 26 个签名与全部注释，零调用方改动）。
  - [x] **P2-8 (2/5) `Project.cs`**（`249dbc5`）：830 行拆解为 4 个内部协作类（`ProjectCodec` 517 行、`ProjectMigrations` 128 行、`ProjectResourceResolver` 65 行、`ProjectStore` 63 行），`Project.cs` 收敛为 125 行公共数据模型与薄门面，JSON v2–v5 逐字节兼容且全部 159 行注释完整保留。
  - [x] **P2-8 (3/5) `RawDecode.cs`**（`88b1433`）：1,630 行拆解为 5 个内部协作类（`RawFormatProbe`、`RawMetadataReader`、`RawLibRawSession`、`RawRegionDecoder`、`RawDngBackend`）与 228 行 `RawDecode` 薄门面；将静态可变委托 `LinearDngCache`/`TempDirectoryFactory` 替换为线程安全 `RawDecodeHostOptions`（`ILinearDngCache` + `IRawTempDirectoryProvider`）并在 `App.axaml.cs` 原子注入，补齐宿主配置回退单测。
  - [x] **P2-8 (4/5) `FilmBase.cs`**（`c61bc94`）：3,020 行拆解为 5 个内部估算器（`FilmBaseSampling` 869 行、`FilmBaseRollEstimator` 536 行、`FilmBaseHighlightEstimator` 815 行、`FilmBaseHighlightStats` 492 行、`FilmBasePositiveEstimator` 266 行）与 267 行公共模型+薄门面，完整保留全部 34 个公开签名、算法顺序与 1,410 行物理/经验注释。
  - [x] **P2-8 (5/5) `Stage2.cs`**：提取 `Stage2Parameters.cs`（202 行：`Stage2Luma` / `Stage2LightScaling` / `Stage2OpPlan` / `Stage2CurveLut`）并新增 8 项纯单测（`Stage2ParametersTests.cs`），`Stage2.cs` 瘦身至 634 行，严格保持 LegacyV1 / ManagedV2 SDR / ManagedV2 HDR 三条执行路径独立且逐位一致。

---

## 4. Phase 3 — 长期防回退护栏（已完成）

- [x] **P3-1（已完成 — 提交 `5678664`）**：新增自动化架构依赖测试 `ArchitectureDependencyTests.cs`，在 CI 中永久守护 `ColorManagement`/`Core`/`Application`/`Presentation`/`Cli` 的单向依赖边界（含防止引用 GUI 实际程序集名 `OpenRevelare`）。
- [x] **P3-2（已完成 — 提交 `0d579ec`）**：新增 `packaging/ci/check-complexity-watermarks.py`、`packaging/ci/complexity-watermarks.json` 与 7 项单测（`test_complexity_watermarks.py`），在三平台 CI 中统计合并 `partial` 后的顶层完整类型行数与跨文件共享字段水位（排除生成文件 `CameraMatrixFallback.cs`），硬阻断上帝类反弹。
- [x] **P3-3（已完成 — 提交 `4f1ca3a`）**：为 `LensMetadataTests` 与 `ScannerDngTests` 新增 `OPENREVELARE_TEST_MEDIA_DIR` 外置测试媒体目录回退解析及 6 项优先级测试，并在 `CONTRIBUTING.md` 文档化标准外置目录结构（`lens-samples/`、`scanner-dng/`、`rolls/`）。
- [x] **P3-4（已完成 — 提交 `e99fe3f`）**：新增 512 KiB 追踪大资产基线守卫（`check-repo-assets.py` + `large-assets-baseline.json`，跨平台 CRLF 规范化安全）与四 RID（`win-x64`/`linux-x64`/`osx-arm64`/`osx-x64`）发布载荷清单校验（`verify-release-manifest.py` + `release-assets-manifest.json`）及 10 项单测（`test_repo_guards.py`），全面接入 `ci.yml` 与 `release.yml`。

---

## 5. 执行日志（Progress Log）

| 日期 | 阶段/项 | 摘要 | 验证 / 结果 |
|---|---|---|---|
| 2026-12-20 | 审计 | 完成 Gemini + Codex (`gpt-6.3-astra·high`) 双视角只读审计，确立 P0–P3 路线图 | `git status` 干净 |
| 2026-12-20 | P0-1/2/4a/6 | 清理 `bin/obj`/`node_modules`/空目录、15 个 `.git` 同步冲突文件、31 个已合并本地分支，更新 `.gitignore`（`945663f`） | 释放 **18.52 GiB** |
| 2026-12-20 | P2-1 | 修复 `TiffIO`/`ScannerDng` 全局初始化并发竞态（`d29cd73`）与 CLI `--hdr-peak-nits`/`--heic-adaptive` 路由与重复配色（`0958d80`），新增 `TiffRuntimeTests` 与 `CliHeicAndExportTests` | `Release` 0 警告，全量测试 **2,069 passed / 0 failed / 10 skipped** |
| 2026-12-20 | P0-3/4b/5 | 移除 2 个旧 worktree（~1.07 GiB）、删除剩余 8 个已合入分支、执行 `git gc --prune=now`（`.git` 1,392→39.8 MiB），清理 122 个纯构建临时目录（33.99 GiB） | Phase 0 累计释放 **~54.93 GiB**，本地仅剩 `main` |
| 2026-12-20 | P1-1/4 | 新增 `docs/README.md`、归档 `LENSFUN-INTEGRATION.md`、标注 `docs/gui-audit` 基线（`3f410df`）；修正 4 处过时注释并清理 2 处 MSBuild 冗余（`7d8208c`） | `Release -warnaserror` 0 警告 0 错误 |
| 2026-12-20 | P1-2/3 | 新增 `OpenRevelare.Tools.sln` + 11 项反射契约测试（`57023be`）；新增 `packaging/ci/stage-native.py` + 5 项单测，收敛 `ci.yml`/`release.yml` 并细分 `Directory.Build.targets` 开关（`01941a6`） | 主方案与工具方案均 0 警告，全量 **2,080 passed / 0 failed** + Python **5/5 OK** |
| 2026-12-20 | P2-2 + P3-1 | 新建纯 C# `OpenRevelare.Application` 并迁入 6 个无 UI 依赖服务（`cc0c3d9`）；新增 5 项架构依赖守护测试 `ArchitectureDependencyTests`（`5678664`） | 主方案与工具方案均 0 警告，全量 **2,085 passed / 0 failed / 10 skipped** |
| 2026-12-20 | P2-3 | 新增 `PhotoExportService` 与 22 项导出单测（`ee9f311`）；将 GUI（净减 110 行）与 CLI 导出路由统一委托至 `PhotoExportService`（`9097e78`） | 主方案与工具方案均 0 警告，全量 **2,107 passed / 0 failed / 10 skipped** |
| 2026-12-20 | P2-4 | 新增 `ProjectSession`、`IProjectStore`、`AutoSaveCoordinator` 及 12 项单测（`221f5df`）；将 `RollAutoSave` 与 `MainViewModel` 持久化状态委托至应用层（`cd9ad13`，净减 101 行） | 主方案与工具方案均 0 警告，全量 **2,119 passed / 0 failed / 10 skipped** |
| 2026-12-20 | P2-5 | 新增 `DecodeScheduler`、`CachePressureCoordinator` 及 29 项单测（`c969a67`）；将 `ImageIo` 解码门控与 `MainViewModel` 缓存压力裁剪委托至应用层（`b9ce80c`，净减 170 行） | 主方案与工具方案均 0 警告，全量 **2,148 passed / 0 failed / 10 skipped** |
| 2026-12-20 | P2-6A | 新增 `ExitSaveWorkflow`、`UpdateWorkflow` 及 26 项单测（`be39f7b`）；将 `MainWindow` 关闭保存恢复与更新编排委托至应用层（`e9e9ed2`） | 主方案与工具方案均 0 警告，全量 **2,174 passed / 0 failed / 10 skipped** |
| 2026-12-20 | P2-7A | `OpenRevelare.Core/` 103 个 `.cs` 100% 纯重命名归入 11 个领域子目录（`96f4f1b`），同步更新 6 处活文档/脚本路径（`f26bf8e`） | 主方案与工具方案均 0 警告，全量 **2,174 passed / 0 failed**（硬件测试全开亦全绿） |
| 2026-12-21 | CI | 推送 28 提交至 `origin/main` 触发三平台 GitHub Actions CI（run `50646938430`）与 `native-cache` | Linux / macOS / Windows 全部一次性全绿通过 |
| 2026-12-21 | P2-6B | 新增 `ImportWorkflow` 及单测（`3e217bb`）；抽出 `DustTrainingSession` 并收口 `MainWindow` 导入与训练样本管理（`6e462c1`，`MainWindow.PureNeg.cs` 净减 155 行） | 主方案与工具方案均 0 警告，全量 **2,197 passed / 0 failed / 10 skipped** |
| 2026-12-21 | P2-7B | 188 个测试文件 100% 纯重命名归入层级/领域子目录（`1b7e216`）；拆出无头 `OpenRevelare.Core.Tests` 与 `OpenRevelare.Application.Tests` 并补独立隔离根、零 GUI 守卫与 macOS 导出脚本路径（`b4da8c8`） | 主方案与工具方案均 0 警告，五程序集并行 **2,201 passed / 0 failed / 10 skipped** |
| 2026-12-21 | CI | 推送 `P2-6B` + `P2-7B`（7 提交）至 `origin/main` 触发三平台 CI（run `50739743742`）与 `native-cache`（`50739743452`） | macOS（含 APFS/ExFAT 导出矩阵）/ Linux / Windows 全部一次性全绿 |
| 2026-12-21 | P2-8 (1/5) | 拆解 `TiffIO.cs`（2,046→195 行薄门面）为 `TiffRuntime` / `TiffColorTransform` / `TiffRegionDecoder` / `TiffManagedReader` / `TiffReader` / `TiffWriter`（`7f0f2d9`），保留全部签名与领域注释 | 主方案与工具方案均 0 警告，五程序集并行 **2,201 passed / 0 failed / 10 skipped** |
| 2026-12-21 | P2-8 (2/5) | 拆解 `Project.cs`（830→125 行模型+门面）为 `ProjectCodec` / `ProjectMigrations` / `ProjectResourceResolver` / `ProjectStore`（`249dbc5`），v2–v5 序列化逐字节一致 | 主方案与工具方案均 0 警告，五程序集并行 **2,201 passed / 0 failed / 10 skipped** |
| 2026-12-21 | P2-8 (3/5) | 拆解 `RawDecode.cs`（1,630→228 行薄门面）为 5 个协作类，收敛 `LinearDngCache`/`TempDirectoryFactory` 为 `RawDecodeHostOptions` 原子注入并补测试（`88b1433`） | 主方案与工具方案均 0 警告，五程序集并行 **2,202 passed / 0 failed / 10 skipped** |
| 2026-12-21 | P2-8 (4/5) | 拆解 `FilmBase.cs`（3,020→267 行薄门面）为 5 个内部估算器，1,410 行物理/算法注释 100% 保留，黄金像素逐位一致（`c61bc94`） | 主方案与工具方案均 0 警告，五程序集并行 **2,202 passed / 0 failed / 10 skipped** |
| 2026-12-21 | P2-8 (5/5) | 提取 `Stage2Parameters.cs` 纯参数与曲线 LUT 逻辑及 8 项单测，`Stage2.cs` 瘦身至 634 行且保持三条渲染路径严格独立（`bb2a0ee`，Phase 2 全部收官） | 主方案与工具方案均 0 警告，五程序集并行 **2,210 passed / 0 failed / 10 skipped** |
| 2026-12-21 | CI | 推送 `P2-8` 全部 10 个提交至 `origin/main` 触发三平台 CI（run `50778130966`） | Windows（2m51s）/ macOS（2m49s）/ Linux（1m45s）全部一次全绿 |
| 2026-12-21 | P3-2/3/4 | 新增合并 partial 复杂度水位守卫（`0d579ec`）、`OPENREVELARE_TEST_MEDIA_DIR` 外置测试媒体约定（`4f1ca3a`）、512 KiB 追踪大资产基线与四 RID 发布清单校验并接入 `ci.yml`/`release.yml`（`e99fe3f`），修复 Windows CI 异步删除竞态（`0e136d9`） | 三平台 CI run `50781511912` 全绿，.NET **2,216 passed** + Python **22/22 passed** |
| 2026-12-21 | P1-5 | 将 `docs/gui-audit/preview` 与 `docs/gui-concept/stageshow` 以 `git mv` 迁至 `devtools/`（`d4436e0`），同步 `OpenRevelare.Tools.sln`、脚本与全部 72 处文档链接（路线图 100% 全部勾完） | `docs/` 零代码工程，双方案 0 警告，.NET **2,216 passed** + Python **22/22 passed** |

---

## 6. 后续架构改进备忘（Backlog）

> 来源于 2026-12-23 macOS FFF/TIFF 裁切闪退联合诊断与热修复后的架构复盘。当前热修复已通过 `CropDraftGeometry`、`ThumbnailRenderer`、`CropRebase.TryNormalizeUnit`、`StripPlan` 约束与 macOS 呈现加固彻底止血；以下条目属于**非紧急、面向长期优雅度与画质/性能的独立重构方向**，适合日后按需单开 PR 推进。

- [ ] **B1 — 强类型归一化矩形与坐标系隔离（替代裸 4 元组）**
  - **现状**：全仓以 `(double X, double Y, double W, double H)` 混用「整文件原始轴 / 旋转翻转后轴 / 分割 margin 缓冲轴 / 屏幕显示轴」四种语义，依赖调用方和工具函数维护有限性与 `[0, 1]` 边界不变量。
  - **方向**：在 `OpenRevelare.Core` 引入不可变值类型（如 `UnitRect` 及按语义区分的包装类型），在构造期强制有限、正宽高与 `[0, 1]` 钳制，把坐标系混用与越界值拦截前移到编译期与构造期；同时严格保持 `.ncproj` JSON v2–v5 序列化逐字节兼容。
- [ ] **B2 — 缩略图管线重构（先几何裁切后缩放）**
  - **现状**：`ThumbnailRenderer` / `MainViewModel.Thumbnails.cs` / HDR 缩略图路径均先将未裁切预览盒式降采样至 256px，再经 `Pipeline.RenderSdrRendition` 执行裁切（目前靠 `ThumbnailRenderer.ForSize` 保证窄裁切至少占 1px 防止塌缩崩溃）。
  - **方向**：统一缩略图渲染管线，对大比例裁切/窄条片优先在较高分辨率完成几何裁切后再缩放到 256px（同时正确处理旋转/拉直/镜头畸变/HDR→SDR rendition 顺序与缓存复用），彻底消除降采样塌缩并显著提升大裁切帧的片夹缩略图清晰度。
- [ ] **B3 — 跨平台原生呈现帧缓冲显式所有权模型**
  - **现状**：`MainWindow.WindowsPresentation.cs` 通过 `PackPreviewFrame(..., OperatingSystem.IsWindows(), ref _packedFrame)` 区分 Windows 同步内联消费（可复用 `_packedFrame`）与 macOS 异步 UI 线程 `PreviewFrameMailbox` 消费（每帧新分配字节数组以消除写入竞争）。
  - **方向**：为 `PresentationBuffer` 引入显式所有权/归还机制（如 `IMemoryOwner<byte>` 或由 `IPreviewHost` / `PreviewFrameMailbox` 管理的双缓冲池），消除平台分支假设并降低 macOS 连续拖拽时的瞬时内存分配抖动。
- [ ] **B4 — 超大未压缩多条带 TIFF 并行读入内存预算细化**
  - **现状**：`TiffRegionDecoder.ParallelBands` 允许未压缩 TIFF 按 CPU 核数并行开多个 `Tiff` 句柄；若扫描件为未压缩大条带（少数大 strip，如 200 MP 分 2 条带），每个独立句柄会各自缓存完整 strip，`ImageIo` 门控目前主要按输出或请求面积估算。
  - **方向**：在 `TiffRegionDecoder.ParallelBands` 与 `ImageIo` 解码门控预算中纳入单句柄 strip 缓存大小，约束低内存机器上超大扫描件的并发读入峰值。
