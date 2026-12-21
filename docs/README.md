# OpenRevelare 文档索引

## 活文档（核心架构与设计规范）

- [色彩管理架构](color-management-architecture.md)
- [RAW 读写](raw-io.md)
- [扫描仪 DNG](scanner-dng.md)
- [135 胶片自动裁切](auto-crop-135.md)
- [镜头校正元数据](lens-correction-metadata.md)
- [导出兼容性](export-compatibility.md)
- [PureNeg 训练包](pureneg-training-pack.md)
- [重构路线图](refactoring-roadmap.md)

## 校准与代码生成工具（不可误删）

- [校准脚本目录](calibration/)与[实验说明](calibration/README.md)记录了各项实验的用途、依赖和结论。
- **保留 [`gen_fallback_table.py`](calibration/gen_fallback_table.py)**。该脚本生成 Core 的 [`CameraMatrixFallback.cs`](../src/OpenRevelare.Core/Input/Raw/CameraMatrixFallback.cs)。

## 性能基线与诊断

- [性能基线目录](performance/)包含 [NegPy M0](performance/negpy-m0-2026-11-12.md) 和 [胶片阶段](performance/negpy-film-stage-2026-11-12.md) 的基准记录及原始数据，以及 [Printroom 预览基线](performance/printroom-preview-baseline-2026-10-16.json)。
- [解码完整性基线](performance/decode-integrity-2026-11-18.md)与[预览诊断](performance/preview-diagnostics.md)
- [NegPy 优化进展](negpy-optimization-progress.md)

## 研究与评估笔记

- [研究目录](research/)收录采集与设备校准、扫描仪响应、RAW 与 HEIC/HDR 兼容性、Darktable/DiVERE 对比、NegPy 基准及 Printroom 研究。
- [胶片除尘评估](film-dust-cleaner-assessment.md)
- [macOS 审计](macos-audit.md)
- [产品评审（2026-10-17）](product-review-2026-10-17.md)

## GUI 概念探索与审计取证

- [GUI 概念探索](gui-concept/README.md)收录工作流、交互契约和视觉参考，并提供 [Stageshow 原型](../devtools/stageshow/README.md)。
- [GUI 审计](gui-audit/README.md)收录交互审计、界面截图和验证记录。[静态清单](gui-audit/inventory.json)与[控件索引](gui-audit/control-inventory.md)对应 2026-11-01 的历史快照（提交 `0e63838`）。[`Preview.csproj`](../devtools/gui-preview/Preview.csproj)仍用于无头界面视觉验证。
- [文档素材](assets/)包含产品截图、效果对比、标志和赞助图片。

## 历史归档

- [Lensfun 集成提案](archive/LENSFUN-INTEGRATION.md)记录 PR #7 实现前的设计。
