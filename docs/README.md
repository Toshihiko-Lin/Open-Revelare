# OpenRevelare Documentation Index

Most deep internal design notes, audits, and research logs under `docs/` are written in Chinese; user guides and core build documentation are maintained in English (and Chinese where noted).

## User Guides

| Guide | English | 简体中文 |
|---|---|---|
| Project homepage | [README.md](../README.md) | [README.zh-CN.md](../README.zh-CN.md) |
| First roll walkthrough | [Your first roll](../src/OpenRevelare.Gui/Assets/docs/FIRST-ROLL.en.md) | [第一卷](../src/OpenRevelare.Gui/Assets/docs/FIRST-ROLL.md) |
| Operation guide | [Operation guide](../src/OpenRevelare.Gui/Assets/docs/GUIDE.en.md) | [操作指南](../src/OpenRevelare.Gui/Assets/docs/GUIDE.md) |
| Technical theory | [Technical theory](../src/OpenRevelare.Gui/Assets/docs/THEORY.en.md) | [技术原理](../src/OpenRevelare.Gui/Assets/docs/THEORY.md) |

## 2.0 Architecture and Feature Specs

| Area | Documents |
|---|---|
| Color management & pipeline | [Color-management architecture](color-management-architecture.md) · [SDR/HDR print stock pack](../tools/print-stocks/README.md) · [Adaptive GPU compute](../packaging/compute/README.md) |
| Input, lens & cropping | [RAW I/O](raw-io.md) · [Scanner DNG](scanner-dng.md) · [135 auto crop](auto-crop-135.md) · [Lens correction metadata](lens-correction-metadata.md) |
| Export, dust & roadmap | [Export compatibility](export-compatibility.md) · [PURE Neg training pack](pureneg-training-pack.md) · [Refactoring roadmap](refactoring-roadmap.md) |

---

## Calibration and Code Generation

- [Calibration scripts](calibration/) are collected in one directory; see [calibration/README.md](calibration/README.md) for each experiment's goal, dependencies, and conclusions.

> [!IMPORTANT]
> Keep [`gen_fallback_table.py`](calibration/gen_fallback_table.py): it generates [`CameraMatrixFallback.cs`](../src/OpenRevelare.Core/Input/Raw/CameraMatrixFallback.cs) in Core.

## Performance Baselines and Diagnostics

- [Performance baselines](performance/) holds benchmark records and raw data for [NegPy M0](performance/negpy-m0-2026-11-12.md) and the [film stage](performance/negpy-film-stage-2026-11-12.md), plus the [Printroom preview baseline](performance/printroom-preview-baseline-2026-10-16.json).
- [Decode integrity baseline](performance/decode-integrity-2026-11-18.md) · [Preview diagnostics](performance/preview-diagnostics.md)
- [GPU compute Phase 2B results](../packaging/compute/phase2b-results.md) · [NegPy optimization progress](negpy-optimization-progress.md)

## Research and Evaluations

- [Research notes](research/) covers capture and device calibration, scanner response, RAW and HEIC/HDR compatibility, Darktable/DiVERE comparisons, NegPy benchmarks, and Printroom studies.
- [Film dust cleaner assessment](film-dust-cleaner-assessment.md) · [macOS audit](macos-audit.md) · [Product review (2026-10-17)](product-review-2026-10-17.md)

## GUI Concept Exploration and Audits

- [GUI concept exploration](gui-concept/README.md) documents workflow design, interaction contracts, and visual references; interactive prototypes live in [Stageshow](../devtools/stageshow/README.md).
- [GUI audits](gui-audit/README.md) records interaction audits, screenshots, and verification logs. The [static inventory](gui-audit/inventory.json) and [control index](gui-audit/control-inventory.md) reflect the 2026-11-01 snapshot (commit `0e63838`); headless UI visual verification still runs via [`Preview.csproj`](../devtools/gui-preview/Preview.csproj).
- Additional preview and prototyping tools are listed in [devtools/README.md](../devtools/README.md). Screenshots, comparisons, logos, and support assets live in [docs/assets/](assets/).

## Archive

- [Lensfun integration proposal](archive/LENSFUN-INTEGRATION.md): pre-implementation design notes prior to PR #7.
