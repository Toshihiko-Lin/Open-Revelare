# Contributing

Start with the most important rule in this repository: **comments explain *why*, not *what*.** Anyone can read the code to see what it does. Comments exist so the next reader (often yourself six months later) knows why a choice was made, what else was tried, and which approaches failed. Existing comments in `Pipeline.cs` and `FrameParams.cs` show the style we aim for.

Contributions in either English or Chinese are welcome. Many existing code comments are in Chinese because most early users are Chinese speakers, and English comments are equally welcome and will not be rewritten.

---

## Quick Start

Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

Before your first build, install the toolchain and build the native dependencies (Little CMS, LibRaw, compute, HEIC, plus the platform native presenter on Windows or macOS) following the [build steps in the README](README.md#building-from-source-and-cli). Full test runs and release packaging require those native libraries:

- [LibRaw build notes](packaging/libraw/README.md)
- [Little CMS build notes](packaging/lcms/README.md)
- [HEIC build notes](packaging/heif/README.md)
- [GPU compute build notes](packaging/compute/README.md)

Once the native dependencies are built:

```bash
git clone https://github.com/Toshihiko-Lin/Open-Revelare.git
cd Open-Revelare
dotnet build OpenRevelare.sln -c Release
dotnet test OpenRevelare.sln -c Release          # ~10s; must be green before opening a PR
dotnet run --project src/OpenRevelare.Gui -c Release
```

## Repository Layout

| Path | Role |
|---|---|
| `src/OpenRevelare.ColorManagement` | Color spaces, ICC profiles, and color transforms |
| `src/OpenRevelare.Core` | Image I/O, physical calibration, inversion, rendering, and export algorithms |
| `src/OpenRevelare.Application` | Shared import, render, and export workflows used by both CLI and GUI |
| `src/OpenRevelare.Presentation` | Cross-platform display presentation contracts and compositing logic |
| `src/OpenRevelare.Presentation.Win32`, `src/OpenRevelare.Presentation.Win32.Native` | Windows presentation adapter and native backend |
| `src/OpenRevelare.Presentation.MacOS`, `src/OpenRevelare.Presentation.MacOS.Native` | macOS presentation adapter and native backend |
| `src/OpenRevelare.Gui` | Avalonia desktop application |
| `src/OpenRevelare.Cli` | Batch rendering, scientific handoffs, and input audit CLI |
| `src/OpenRevelare.DeepWb.Onnx` | Optional Deep-WB model installer and ONNX inference |
| `src/OpenRevelare.PureNeg.ModelHost` | Model host for the optional PURE Neg dust detection component |
| `src/OpenRevelare.Core.Tests` | Headless xUnit tests for Core, ColorManagement, and Presentation, including golden baselines |
| `src/OpenRevelare.Application.Tests` | Headless xUnit tests for Application and CLI |
| `src/OpenRevelare.Tests` | GUI integration tests and architecture dependency checks |
| `src/OpenRevelare.Presentation.Win32.Tests`, `src/OpenRevelare.Presentation.MacOS.Tests` | Platform presentation contract and fallback tests |
| `OpenRevelare.Tools.sln` | Benchmark and verification tools under `benchmarks/`, plus GUI preview tools under `devtools/` |
| `tools/print-stocks/` | Generation and validation scripts for paired SDR/HDR print stock LUTs |
| `docs/calibration/` | Calibration experiment scripts supporting the pipeline's physical assumptions |

The dependency direction is `ColorManagement ← Core ← Application ← Cli / Gui`. **Neither `Core` nor `Application` may reference Avalonia or GUI types.** That boundary keeps CLI and GUI on the exact same rendering and export engine, and lets the core tests run headless.

## Before Opening a PR

1. **`dotnet build OpenRevelare.sln -c Release -warnaserror` must pass with zero warnings.** This repo enforces zero warnings and CI checks it.
2. **`dotnet test OpenRevelare.sln -c Release` must pass.**
3. **Add a test when you change behavior.** Tests are here to nail down real bugs and invariants, not chase a coverage percentage. Write a short comment stating what regression the test guards against, matching the existing tests.
4. **Keep one PR focused on one change.** Mixed PRs are painful to revert, and many subtle color or workflow bugs only surface after users test a release.

## External Real-Film Test Media

Point `OPENREVELARE_TEST_MEDIA_DIR` at a test media root outside the repository. Keep large camera RAWs and reference `.ncproj` rolls outside the repo rather than placing them under `scratch/` or `artifacts/`.

| Subdirectory | Contents |
|---|---|
| `lens-samples/` | Sony ARW files for lens correction tests (nested subdirectories allowed) |
| `scanner-dng/` | Scanner test samples; prefers `gt-x980.dng`, otherwise picks the first DNG sorted by filename |
| `rolls/` | Reference `.ncproj` projects and source files for local regression runs |

`OPENREVELARE_LENS_SAMPLES` (directory of ARWs) and `OPENREVELARE_SCANNER_DNG_SAMPLE` (single DNG file) override the default subdirectories under `OPENREVELARE_TEST_MEDIA_DIR`. When none of these variables are set, real-film tests are skipped by default.

## Golden Baselines (Important)

`src/OpenRevelare.Core.Tests/Golden/*.txt` stores **pixel-exact** baselines across the pipeline. Running the same reference inputs and render parameters immediately exposes any pixel change.

If your change breaks a golden test, stop and answer one question first: **was this change supposed to alter the output pixels of existing photos?**

- **No:** you introduced a regression. Fix the code, not the golden files.
- **Yes** (for example, fixing a math bug or intentionally updating a tone transform): regenerate the baselines with the command below and explain in the PR **why** the pixels should change and whether the direction of change matches expectation:

```bash
REVELARE_UPDATE_GOLDEN=1 dotnet test OpenRevelare.sln -c Release --filter GoldenFrameTests
```

Baselines are stored as text (hex bit patterns plus human-readable channel statistics), so `git diff` doubles as a summary of whether luminance shifted globally or a single channel drifted. **Read those summary lines during review.**

## Commit Messages

Either English or Chinese is fine. Use `type: what changed and why it matters to users`, keeping cause and effect clear on a single line:

```text
fix: estimate sprocket threshold at full resolution so thin-base rolls are not missed
feat: add aspect ratio and orientation options for contact sheets
```

Allowed types: `feat`, `fix`, `perf`, `ui`, `docs`, `test`, `chore`. Mark breaking changes with `feat!:`.

**Do not add `Co-Authored-By` trailers.**

## Changes That Need Extra Discussion

These areas are not off-limits, but they have caused subtle regressions in the past and should be discussed before writing a large patch:

- **Stage 1 math (`Inversion`, `FilmBase`, `DensityEndpoints`):** This is the core physical promise of the app and directly affects every golden baseline.
- **Adding a second control for the same degree of freedom:** For example, adding another set of generic brightness/contrast sliders. The header comment in `FrameParams` explains why parameter count must match physical degrees of freedom; earlier designs accumulated over a dozen controls for the same six numbers and ended up applying the same correction twice.
- **Adding network calls:** Today network access is limited to checking for updates and downloading updates or optional components when the user asks. Image processing must work offline and never require an account. Any new network feature needs a clear rationale, failure behavior, and privacy review.
- **Expanding GPU acceleration scope:** Windows D3D11 and macOS Metal adaptively accelerate resizing, output sharpening, combined export resize-and-sharpen, and 3D print LUT interpolation, and DiV3 Standard plus eligible color Darkroom finishing can reuse film data already on the GPU. Film inversion and ICC transforms remain on the CPU. Proposals to move more stages to the GPU must measure upload/allocation overhead, verify parity against CPU output, and keep a CPU fallback path (see [GPU compute notes](packaging/compute/README.md)).

When in doubt, open an issue or Discussion first. Talking through the approach early is much faster than reworking a finished PR.

## Reporting Issues

For color or rendering bugs, attach the smallest set of files needed to reproduce the issue (source file, `.ncproj`, and any custom LUT or calibration profile you have permission to share) and note whether the issue occurs in preview, export, or both. See the [issue templates](https://github.com/Toshihiko-Lin/Open-Revelare/issues/new/choose).

## License

By contributing, you agree that your contributions will be licensed under [GPL-3.0-only](LICENSE).
