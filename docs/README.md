# OpenRevelare 文档索引

## 用户指南

- [项目主页（English）](../README.md) · [项目主页（简体中文）](../README.zh-CN.md)
- [第一卷](../src/OpenRevelare.Gui/Assets/docs/FIRST-ROLL.md) · [Your first roll](../src/OpenRevelare.Gui/Assets/docs/FIRST-ROLL.en.md)
- [操作指南](../src/OpenRevelare.Gui/Assets/docs/GUIDE.md) · [Operation guide](../src/OpenRevelare.Gui/Assets/docs/GUIDE.en.md)
- [技术原理](../src/OpenRevelare.Gui/Assets/docs/THEORY.md) · [Technical theory](../src/OpenRevelare.Gui/Assets/docs/THEORY.en.md)

## 2.0 架构与设计规范

- [色彩管理架构](color-management-architecture.md)
- [RAW 读写](raw-io.md)
- [扫描仪 DNG](scanner-dng.md)
- [135 胶片自动裁切](auto-crop-135.md)
- [镜头校正元数据](lens-correction-metadata.md)
- [导出兼容性](export-compatibility.md)
- [PURE Neg 训练包](pureneg-training-pack.md)
- [SDR/HDR 印片包](../tools/print-stocks/README.md)
- [自适应 GPU 计算](../packaging/compute/README.md)
- [重构路线图](refactoring-roadmap.md)

## 校准与代码生成工具

- [校准脚本](calibration/)集中放在这里。各项实验做什么、需要哪些依赖、得出了什么结果，见[实验说明](calibration/README.md)。
- **请保留 [`gen_fallback_table.py`](calibration/gen_fallback_table.py)**，Core 的 [`CameraMatrixFallback.cs`](../src/OpenRevelare.Core/Input/Raw/CameraMatrixFallback.cs) 由它生成。

## 性能基线与诊断

- [性能基线目录](performance/)里可以查到 [NegPy M0](performance/negpy-m0-2026-11-12.md) 和 [胶片阶段](performance/negpy-film-stage-2026-11-12.md)的基准记录与原始数据，也有 [Printroom 预览基线](performance/printroom-preview-baseline-2026-10-16.json)。
- [解码完整性基线](performance/decode-integrity-2026-11-18.md)与[预览诊断](performance/preview-diagnostics.md)
- [GPU 计算 Phase 2B 基准结果](../packaging/compute/phase2b-results.md)
- [NegPy 优化进展](negpy-optimization-progress.md)

## 历史研究与评估

- [研究目录](research/)收录采集与设备校准、扫描仪响应、RAW 与 HEIC/HDR 兼容性、Darktable/DiVERE 对比、NegPy 基准及 Printroom 研究。
- [胶片除尘评估](film-dust-cleaner-assessment.md)
- [macOS 审计](macos-audit.md)
- [产品评审（2026-10-17）](product-review-2026-10-17.md)

## GUI 概念探索与审计取证

- [GUI 概念探索](gui-concept/README.md)记录了工作流、交互约定和视觉参考，想看原型可以打开 [Stageshow](../devtools/stageshow/README.md)。
- 交互审计、界面截图和验证记录见 [GUI 审计](gui-audit/README.md)。[静态清单](gui-audit/inventory.json)和[控件索引](gui-audit/control-inventory.md)对应 2026-11-01 的快照（提交 `0e63838`）。现在仍可用 [`Preview.csproj`](../devtools/gui-preview/Preview.csproj) 做无头界面视觉验证。
- 要预览界面或做原型，可以在[开发工具](../devtools/README.md)里找对应的工具。
- [文档素材](assets/)包含产品截图、效果对比、标志和赞助图片。

## 历史归档

- [Lensfun 集成提案](archive/LENSFUN-INTEGRATION.md)记录 PR #7 实现前的设计。
