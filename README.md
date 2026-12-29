<p align="center">
  <img src="docs/assets/logo.png" width="104" alt="OpenRevelare">
</p>

<h1 align="center">OpenRevelare</h1>

<p align="center">
  <img src="src/OpenRevelare.Gui/Assets/branding/contact-sheet-wordmark.png" width="520" alt="OpenRevelare">
</p>

<p align="center"><b>An open-source digital darkroom for film negatives and slides</b><br>Calibrate, edit and export camera copies and scanner files, one roll at a time.</p>

<p align="center">
  <a href="https://github.com/Toshihiko-Lin/Open-Revelare/releases/latest"><img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64%20installer-1677ff?style=for-the-badge&logo=windows11&logoColor=white"></a>
  <a href="https://github.com/Toshihiko-Lin/Open-Revelare/releases/latest"><img alt="Linux x86_64" src="https://img.shields.io/badge/Linux-x86__64%20AppImage-e95420?style=for-the-badge&logo=linux&logoColor=white"></a>
  <a href="https://github.com/Toshihiko-Lin/Open-Revelare/releases/latest"><img alt="macOS" src="https://img.shields.io/badge/macOS-Apple%20Silicon%20%7C%20Intel-111111?style=for-the-badge&logo=apple&logoColor=white"></a>
</p>

<p align="center">
  <a href="https://github.com/Toshihiko-Lin/Open-Revelare/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/Toshihiko-Lin/Open-Revelare?display_name=tag&sort=semver"></a>
  <a href="https://github.com/Toshihiko-Lin/Open-Revelare/actions/workflows/ci.yml"><img alt="CI build status" src="https://github.com/Toshihiko-Lin/Open-Revelare/actions/workflows/ci.yml/badge.svg"></a>
  <a href="LICENSE"><img alt="GNU GPL v3" src="https://img.shields.io/badge/license-GPL--3.0--only-2ea44f.svg"></a>
</p>

<p align="center"><a href="#overview">English</a> · <a href="README.zh-CN.md">简体中文</a></p>

<p align="center">
  <a href="#installation">Download</a> · <a href="#workflow">First roll</a> · <a href="#overview">Overview</a> ·
  <a href="#interface-and-examples">Interface</a> · <a href="#features">Features</a> ·
  <a href="#documentation">Documentation</a> · <a href="#building-from-source">Build</a> · <a href="#licence-and-third-party-components">Licence</a>
</p>

---

## Overview

OpenRevelare 2.0 is a standalone digital darkroom for film negatives and slides. It runs on Windows, Linux and macOS and is built with C# / .NET 8 and Avalonia. You can work with RAW files from camera copies, TIFF or compatible DNG files from scanners, and 8-bit JPEG, BMP and PNG. You don’t need an account, a subscription or another editor.

Use **Physical Film Calibration** to set and lock the film base and density endpoints for the whole roll. You can override those settings to rescue an individual frame. All three DiV3 negative workflows start from the same calibration.

1. **Standard** reconstructs scene-linear light and rolls off highlights with an analytic shoulder in both SDR and HDR. Edit with white balance, tone, three-zone Color Balance, curves and OKLCh Vibrance. If you want to grade elsewhere, export the reconstructed positive before creative finishing as a 32-bit float Scene-Linear Positive DNG 1.4.
2. **Cinema DI** runs through serial nodes 01–04. Where supported, you can preview a node’s output or bypass it while keeping its settings. Use the 2D Printer Light Wheel and adjust pre-LUT exposure and contrast around Cineon code 470. Press `L` to view Cineon Log. DiV3 v7 has two output branches.
   - **Digital Cinema** lets you choose **Modern Display** or **Cinema Reference** for the ACES 2 viewing transform. It also includes Classic DRT and display-referred Creative LUTs.
   - **Film Print** lets you preview eight built-in MIT-licensed SDR/HDR print stock pairs live in the LUT gallery. Sort custom Cineon `.cube` LUTs into category folders and find them using the panel search. The eight stocks are Kodak VISION 2383, Kodak VISION Premier 2393, Fujifilm Eterna-CP 3513DI, Fujifilm Eterna-CP 3523XD, Kodak 2302 B&W, Kodak 5383, Kodak 5384 and Kodak EXR 5386. Both versions in each pair map code 470 to D65 mid-grey and code 1023 to D65 white. The SDR version uses Rec.709 Gamma 2.4 and the HDR version uses BT.2020 PQ.

   Cinema DI can export a 32-bit float Cineon printing-density TIFF with either the base density or your pre-LUT grade.
3. **Darkroom** models an optical enlarger and silver-halide paper to simulate a reflective print in SDR. It uses measured curves for Kodak Endura Premier, Portra Endura, Supra Endura, Ultra Endura, Ektacolor Edge and Ilford MGFB (grades 00, 0–5). The seventh option is the derived Neutral RA-4 reference. Choose a YMC dichroic or RGB LED head modelled on real hardware. Crop optically on the easel and include the paper border on export if you want it. The backlit lightbox spans the workspace and includes a carrier stack. Use grey and shadow metering to fit the paper response, and compare results with test strips, grade proofs and ring-around trials. Set Paper Black to **Paper Proof** or **Display Balanced**. You can also adjust pre-paper contrast (`K`), pre-flash, matte finish and B&W toning.

Open the **Device & Color Calibration Center** from **Settings → Device calibration…**. For camera copying, you can use dark and open references, LCC flat fields and RGB narrow-band calibration. Use a ColorChecker Classic 24 negative to solve for a six- or ten-parameter `FilmSystemProfile`. You can then validate it independently with a separate chart negative. For scanners, the centre works with SilverFast or VueScan IT8 and ArgyllCMS workflows, and guards against applying an input ICC transform twice. DiVERE is still useful for specialised heritage, commercial archiving and research work. It also supplies MIT-licensed paper curve data. [DiVERE](https://github.com/flipswitchingmonkey/DiVERE)

Your images are processed locally and your originals stay untouched. The shared CPU Core handles inversion and colour management. On supported Windows (D3D11) and macOS (Metal) devices, OpenRevelare adaptively uses the GPU for resizing, sharpening, combined resize and sharpen on export, and 3D print LUT interpolation. DiV3 Standard and eligible colour Darkroom finishing can reuse film data already on the GPU. OpenRevelare checks GPU results against CPU results during calibration and can fall back to the CPU. In Preferences, set `MemoryProfile` to **Auto**, **Low memory** or **High performance**. You can also check memory use in real time and free up the cache. [GPU compute](packaging/compute/README.md)

## Installation

Download the package for your platform from [Releases](https://github.com/Toshihiko-Lin/Open-Revelare/releases/latest). Each package includes the .NET runtime.

| Platform | Package | Status and requirements |
|---|---|---|
| Windows 10/11 x64 | `setup.exe` | Stable; no additional dependency |
| Linux x86_64 | `.AppImage` | Beta; glibc ≥ 2.35 |
| macOS Apple Silicon | `-arm64.dmg` | Beta; macOS 12+, no real-device validation yet |
| macOS Intel | `-x86_64.dmg` | Beta; macOS 12+, no real-device validation yet |

<details>
<summary>Platform notes</summary>

- **Windows**: if SmartScreen appears, select **More info → Run anyway**.
- **macOS**: approve the first launch under **System Settings → Privacy & Security → Open Anyway**, or run:

  ```bash
  xattr -dr com.apple.quarantine /Applications/OpenRevelare.app
  ```

- **Linux**:

  ```bash
  chmod +x OpenRevelare-*.AppImage && ./OpenRevelare-*.AppImage
  ```

  Add `--appimage-extract-and-run` if the package cannot start directly. On Linux, previews currently use SDR. You can still edit and export in HDR.

</details>

## Model

| Stage | Scope | Responsibility |
|---|---|---|
| **Physical Film Calibration** | Roll baseline and per-frame overrides | Film-base transmittance, density endpoints and channel balance, with input corrections such as lens correction and LCC flat-fielding |
| **Three-mode finishing** | Roll workflow and independent frame adjustments | Standard, Cinema DI and Darkroom each preserve their own finishing settings when you switch modes |

New negative rolls use DiV3. When you open or save a v1/v2 project, it keeps its original rendering. You can choose to migrate it to DiV3.

## Workflow

Start with [Your first roll](src/OpenRevelare.Gui/Assets/docs/FIRST-ROLL.en.md), also available from the app's Help menu.

1. **Import** the source files and enter roll metadata. Choose a saved device profile if available and split long strips into frames when needed.
2. **Calibrate the film** by measuring the roll's film base, channel balance and density endpoints. Lock the baseline once you're happy with it, and override it on frames that need their own calibration.
3. **Choose a finishing workflow** for negatives. Edit in Standard, grade in Cinema DI, or print in Darkroom. Slides have their own white and black endpoint calibration.
4. **Use Dust & Crop** to check dust repairs, straighten the image and set the crop. The toolbox can float over the workspace or detach into a separate window.
5. **Export or archive** finished photos, scientific handoffs or a contact sheet with roll information. Keep the source files, the project and any assets it references so you can process the roll again.

OpenRevelare saves your changes automatically. It writes the `.ncproj` beside the source files if it can write to that folder. For read-only sources, it uses your `rolls` folder, listed below.

## Interface and examples

The 2.0 interface screenshots below use synthetic virtual sample frames and outline each workflow's role and design rationale.

### Film calibration and three finishing modes

#### Physical Film Calibration — separating physical inversion from creative finishing

Separates physical film inversion from creative finishing: measure and lock the roll's film base, channel balance and density endpoints once so all three workflows share a consistent physical starting point, using per-frame overrides only to rescue outlier exposures.

<p align="center"><img src="docs/assets/v2/calibration-en.png" width="100%" alt="Physical Film Calibration workspace"></p>

#### Standard — scene-linear reconstruction for everyday finishing

A scene-linear workflow for everyday finishing that reconstructs scene light and rolls off highlights smoothly with an analytic shoulder in both SDR and HDR. Keeps familiar white-balance, tone, OKLCh vibrance, three-zone colour balance and curve controls while letting you hand off a 32-bit scene-linear positive DNG before creative grading.

<p align="center"><img src="docs/assets/v2/mode-standard-en.png" width="100%" alt="Standard finishing mode"></p>

#### Cinema DI — serial node grading and film print emulation

Follows a motion-picture DI pipeline by separating film calibration, Cineon printer-light grading, imaging and output trim into independent 01–04 serial nodes that can be previewed or bypassed individually. Grades around Cineon code 470 and splits into Digital Cinema (ACES 2 / Classic DRT) and eight MIT-licensed SDR/HDR Film Print stocks.

<p align="center"><img src="docs/assets/v2/mode-cinema-di-en.png" width="100%" alt="Cinema DI grading mode"></p>

#### Darkroom — optical enlarger and silver-halide paper simulation

Simulates reflective silver-halide prints in SDR from measured paper curves (Kodak Endura stocks, Ilford MGFB and Neutral RA-4) and modelled YMC dichroic / additive RGB heads. Structured around real darkroom print-making—carrier swapping, F-stop timing, filtration, test strips, grade proofs and ring-around trials—rather than canned look presets.

<p align="center"><img src="docs/assets/v2/mode-darkroom-en.png" width="100%" alt="Darkroom printing mode"></p>

### Library and floating tools

<table>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/library-en.png" width="100%" alt="Library"></p>
      <b>Library &amp; project recovery</b><br>
      <sub>Treats each roll—not loose image files—as the primary archive unit, displaying cached contact-sheet covers, workflow and calibration status without re-decoding RAWs, with built-in non-destructive relocation if a project or folder moves.</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/tool-dust-crop-en.png" width="100%" alt="Floating Dust and Crop toolbox"></p>
      <b>Floating Dust &amp; Crop toolbox</b><br>
      <sub>Designed as a cross-mode floating or detachable toolbox so retouching and cropping never disrupt the active finishing workflow or viewport state, unifying optional PURE Neg AI, infrared channels and manual healing in one place.</sub>
    </td>
  </tr>
</table>

### Core feature dialogs

<table>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-device-calibration-en.png" width="100%" alt="Device Calibration Center"></p>
      <b>Device &amp; Color Calibration Center</b><br>
      <sub>Unifies camera-copying and scanner calibration in a task-driven centre—supporting dark/open gate, RGB narrow-band decoupling, LCC flat-fielding, ColorChecker 24 profiling and IT8/ICC scanner imports while guarding against double-applied input ICC transforms.</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-export-en.png" width="100%" alt="Export and scientific handoffs"></p>
      <b>Export &amp; scientific handoffs</b><br>
      <sub>Organised by delivery intent rather than scattered format switches—clearly separating finished SDR/HDR images (JPEG, 10-bit HEIC, 16-bit TIFF), external grading DNGs and 32-bit float scientific handoffs (Scene-Linear DNG 1.4 and Cineon Log TIFF) with exact ICC contracts.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-split-en.png" width="100%" alt="Strip Splitting workbench"></p>
      <b>Strip Splitting workbench</b><br>
      <sub>A non-destructive splitter for scanner and camera-copied strips: auto-detects frames with tilt straightening, per-frame orientation and crop margins, and reuses one verified layout across aligned strips in the same roll.</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-contact-sheet-en.png" width="100%" alt="Contact Sheet preview"></p>
      <b>Contact Sheet preview</b><br>
      <sub>Turns a roll into an archival proof sheet stamped with film stock, camera, ISO and process in light or dark paper styles, supporting SDR and HDR export for review and long-term archiving.</sub>
    </td>
  </tr>
</table>

<details>
<summary>More utility dialogs: Import, LUT Library, Roll Sync and Preferences</summary>

<br>

<table>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-import-en.png" width="100%" alt="Import wizard"></p>
      <b>Import wizard</b><br>
      <sub>Front-loads roll-level setup at import—film type, strip detection, analysis policy and saved device or light-source profiles—so the inversion pipeline starts in the right colour domain from frame one.</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-lut-library-en.png" width="100%" alt="LUT Library"></p>
      <b>LUT Library</b><br>
      <sub>Centralises custom <code>.cube</code> 3D LUTs with explicit input/output colour-contract status so display-referred LUTs are not mistakenly applied to Cineon log signals.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-sync-en.png" width="100%" alt="Roll Sync"></p>
      <b>Roll Sync</b><br>
      <sub>Splits batch sync by calibration layer, active-workflow layer and shared tone layer so rolling out look changes preserves deliberate per-frame tweaks.</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-preferences-en.png" width="100%" alt="Preferences"></p>
      <b>Preferences</b><br>
      <sub>Manages theme, language, GPU acceleration, <code>MemoryProfile</code> memory policies and local cache or optional model paths while keeping user data directories explicit and intact across upgrades.</sub>
    </td>
  </tr>
</table>

</details>

## Features

| Category | Capabilities |
|---|---|
| Reversal & Film Calibration | Cineon density inversion for colour and B&W negatives, auto-calibration, roll lock and frame overrides, and endpoint calibration for slides |
| Three workflows | Standard scene-light rendering, dual-branch Cinema DI grading, and reflective SDR Darkroom printing |
| Device calibration & lens correction | Camera and scanner profiles, ColorChecker Classic 24, LCC, narrow-band light decoupling (Path A), embedded lens metadata or offline Lensfun matching, distortion and vignetting correction |
| Strip splitting & 135 auto crop | Use the three-column Strip Splitting workbench on scanner strips and camera RAW. Re-detect frames, straighten them, set their orientation, reuse the layout across the roll or export individual frames as lossless 16-bit TIFFs. [135 auto crop](docs/auto-crop-135.md) crops to 3:2 for the image area or 37:35 with the border. |
| Dust & Crop | Floating or detachable toolbox, optional PURE Neg AI, VueScan RGBI DNG and multi-page IR TIFF, manual Heal and Scratch tools with `Alt+Click` sampling, feather, opacity and Visualize Spots (`A`) |
| Workflow & scopes | Resizable panes, Histogram, Waveform, RGB Parade, Vectorscope, roll sync, virtual copies, undo/redo, archival contact sheets and `MemoryProfile` |
| Finished output | 16-bit TIFF, JPEG including HDR gain-map JPEG (Matched Base v2 for supported branches), 10-bit Direct PQ or Adaptive HDR HEIC, 16-bit finished linear DNG, exact ICC for managed SDR outputs such as sRGB, Display P3 and Adobe RGB, export templates, resizing and sharpening |
| Scientific handoffs | 32-bit float Scene-Linear Positive DNG 1.4, 32-bit float Cineon Printing-Density Log TIFF, and 32-bit float Scene-Linear ACEScg TIFF for compatible legacy and slide workflows |
| Diagnostics & archive | Frame reports record the input domain, film-base source and inversion details. There’s also a CLI input audit, film capture EXIF and an equipment library. Contact sheets can save light or dark layouts, print roll information and export in HDR. |

You can import DNG, NEF, CR2/CR3, ARW, RAF, RW2, ORF, PEF, IIQ, Hasselblad/Flextight `.fff`, TIFF, and 8-bit JPEG (`.jpg`, `.jpeg`, `.jpe`, `.jfif`), BMP and PNG. HEIC is export-only.

## How it works

The core converts transmittance `T` to log density.

$$D = -\log_{10}(T)$$

The equations below cover film-base normalisation, white balance in the density domain and inversion, in that order.

$$T_{norm} = T / T_{base}$$

$$D_{corr}[c] = D[c] \times w_{high}[c] + w_{offset}[c]$$

$$T_{pos} = 10^{\left(\frac{R_{out}}{D_{max}[c]}D[c]-R_{out}\right)}$$

DiV3 first linearises the input and applies optical correction, LCC and Path A where applicable. It then removes the film base and balances the channels in the density domain before inverting to `PreparedFilm` (exponentiated printing density with a fill mask). Standard reconstructs scene-linear light, Cinema DI grades Cineon printing density, and Darkroom computes paper reflectance. Before the image is displayed or exported, managed SDR goes through exact ICC conversion and HDR follows an extended-linear output path. See the signal and file contracts in the [colour-management architecture](docs/color-management-architecture.md).

## Data locations

| Content | Windows | Linux / macOS |
|---|---|---|
| Settings and roll index (`settings.json`, `catalog.json`) | `%APPDATA%\OpenRevelare\` | `$XDG_CONFIG_HOME/OpenRevelare/` |
| Contact-sheet cache | `%LOCALAPPDATA%\OpenRevelare\sheets\` | `$XDG_CACHE_HOME/OpenRevelare/sheets/` |
| DNG decode cache (Adobe-converted DNGs) | `.revelare-cache/` beside the source by default | Same |
| Custom LUTs | `%LOCALAPPDATA%\OpenRevelare\luts\` | `$XDG_DATA_HOME/OpenRevelare/luts/` |
| Device calibrations | `%LOCALAPPDATA%\OpenRevelare\device-calibrations\` | `$XDG_DATA_HOME/OpenRevelare/device-calibrations/` |
| Film system profiles | `%LOCALAPPDATA%\OpenRevelare\film-system-profiles\` | `$XDG_DATA_HOME/OpenRevelare/film-system-profiles/` |
| Optional Deep-WB model | `%LOCALAPPDATA%\OpenRevelare\models\net_awb.onnx` | `$XDG_DATA_HOME/OpenRevelare/models/net_awb.onnx` |
| Project file | `.ncproj` beside the source when writable; otherwise `%APPDATA%\OpenRevelare\rolls` | Beside the source when writable; otherwise `$XDG_CONFIG_HOME/OpenRevelare/rolls/` |

The table shows the default paths. The XDG config, cache and data roots default to `~/.config`, `~/.cache` and `~/.local/share` respectively. Set `OPENREVELARE_CONFIG_DIR` and `OPENREVELARE_DATA_DIR` to change the configuration and data roots. You can also change cache locations and limits. A custom contact-sheet cache uses a `.revelare-sheets/` subfolder. Uninstalling leaves this data in place.

## Documentation

- [Your first roll](src/OpenRevelare.Gui/Assets/docs/FIRST-ROLL.en.md) · [Operation guide](src/OpenRevelare.Gui/Assets/docs/GUIDE.en.md) · [Technical theory](src/OpenRevelare.Gui/Assets/docs/THEORY.en.md)
- [Documentation index](docs/README.md) · [Colour-management architecture](docs/color-management-architecture.md) · [Scanner DNG](docs/scanner-dng.md) · [Print stock pack](tools/print-stocks/README.md)
- [Changelog](CHANGELOG.md) · [Contributing](CONTRIBUTING.md) · [Security policy](SECURITY.md) · [Third-party notices](THIRD_PARTY_NOTICES.txt)

## Frequently asked questions

**Can I import an 8-bit scan?** Yes. OpenRevelare uses the embedded RGB ICC profile in a JPEG, BMP or PNG scan if it has one, and assumes sRGB otherwise. It reads only the RGB channels and ignores transparency. For new scans of negatives, save a TIFF at 16 bits per channel to reduce the risk of banding after inversion.

**Do edits change my originals?** No. OpenRevelare saves edits in `.ncproj` project files. Even if you’ve exported a TIFF, back up the originals, projects, LUTs and calibration references together so you can process the roll again later.

**Why does HDR look different in another app?** HDR depends on your operating system, display and viewer. On Linux, the preview falls back to SDR. Before you export a whole roll, try one frame in the viewer you plan to use.

**Is Smart Cast Correction required?** No. If you want to use Deep-WB, accept its licence and download it separately. It uses the non-commercial CC BY-NC-SA 4.0 licence, separate from the app’s GPL licence. Read the terms before using it. [Model licensing](models/README.md)

## Building from source

Requires .NET 8 SDK, Python 3.12+, CMake 3.21+ and a C/C++ toolchain (Visual Studio 2022 C++ on Windows, Xcode command-line tools on macOS, GCC/Clang on Linux). x64 HEIC builds also require NASM 2.13+ on PATH. The first native build downloads checksum-pinned dependencies.

Clone the repository:

```bash
git clone https://github.com/Toshihiko-Lin/Open-Revelare.git
cd Open-Revelare
```

Build native dependencies on **Windows (PowerShell)**:

```powershell
./packaging/lcms/build-windows.ps1
./packaging/libraw/build-windows.ps1
python packaging/compute/build.py
python packaging/heif/build.py
./packaging/windows/build-win32-presenter.ps1
```

On **Linux / macOS**:

```bash
bash packaging/lcms/build-unix.sh
bash packaging/libraw/build-unix.sh
python3 packaging/compute/build.py
python3 packaging/heif/build.py
```

For native macOS presentation, also run `bash packaging/macos/build-macos-presenter.sh` on macOS.

Then build, test and run:

```bash
dotnet build OpenRevelare.sln -c Release -warnaserror
dotnet test OpenRevelare.sln -c Release --no-build
dotnet run --project src/OpenRevelare.Gui -c Release
```

[LibRaw](packaging/libraw/README.md) · [Little CMS](packaging/lcms/README.md) · [HEIC](packaging/heif/README.md) · [GPU compute](packaging/compute/README.md). See [RELEASE.md](RELEASE.md) for platform packaging and release checks.

The CLI uses the same rendering and export code as the GUI. These commands render a negative TIFF, export files for further grading and audit the input.

```bash
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o standard.tiff --workflow modern
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o digital.tiff --workflow di --cinema-branch digital --drt aces2
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o print.tiff --workflow di --cinema-branch film-print --print-stock or.vision2383.d65@1
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o darkroom.tiff --workflow darkroom --paper kodak-endura-premier
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o scene-linear.dng --dng-scene-linear
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o cineon-base.tiff --raw-handoff
dotnet run --project src/OpenRevelare.Cli -- audit-input --input neg.tiff --output input-audit.json
```

For a TIFF without a usable ICC profile, you can specify either `--input-linear` or `--input-srgb`. Inversion uses the two calibrated density endpoints and the output range. The CLI still accepts the old `--d-max`, `--grade`, `--pivot` and `--scan-exposure-ev` flags as no-ops.

`--dng-scene-linear` writes a 32-bit float DNG 1.4 positive before creative white balance, exposure and display roll-off. `--raw-handoff` writes base Cineon printing density to an untagged 32-bit float TIFF. Use `--intent none` in Cinema DI for the pre-LUT grade. For legacy or slide workflows, `--intent none` writes 32-bit float Scene-Linear ACEScg TIFF with ICC.

Before making changes, read [CONTRIBUTING.md](CONTRIBUTING.md). The calibration experiments are in [`docs/calibration/`](docs/calibration/), and the colour-management decisions are in [`docs/color-management-architecture.md`](docs/color-management-architecture.md).

## Licence and third-party components

The code is licensed under **GPL-3.0-only**. [LICENSE](LICENSE)

Optional automatic dust detection uses MIT-licensed code from [PURE Neg](https://github.com/easonzhangbin/PURENeg), maintained by easonzhangbin, and the [film-dust engine](https://github.com/magholmes/film-dust) by Magnus Holmes. OpenRevelare uses a pinned revision of its [integration fork](https://github.com/Toshihiko-Lin/PURENeg). See [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt) for the components, revisions and licence notices.

The optional PURE Neg training export lets you choose reviewed or applied samples to share, with nothing selected by default. [Training pack format and privacy details](docs/pureneg-training-pack.md)

To install the optional Deep-WB model, accept the licence when you first use Smart Cast Correction, or run `OpenRevelare.Cli --install-deep-wb`. The default packages include the ONNX runtime. The model weights are a separate download. If GitHub fails, the download automatically retries through the [Gitee mirror](https://gitee.com/Toshihiko-Lin/openrevelare-models/releases/download/deep-wb-v1/net_awb.onnx). You can also download the file yourself and install it offline.

`models/net_awb.onnx` is the Deep White-Balance Editing model, distributed under **CC BY-NC-SA 4.0** and outside this project's GPL scope. See [models/README.md](models/README.md) and [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt).

The eight paired SDR/HDR print stocks are generated from Jan Lohse's MIT-licensed spectral film models. The darkroom's measured paper characteristic curves are from DiVERE (Copyright © 2025 V7, MIT). [spectral_film_lut](https://github.com/JanLohse/spectral_film_lut) · [Print stock pack](tools/print-stocks/README.md) · [Third-party notices](THIRD_PARTY_NOTICES.txt)

Other references include darktable's `negadoctor` and [LightSourceDecouple](https://github.com/karasuyasabou/LightSourceDecouple).

## Project origin and acknowledgements

Special thanks to **[easonzhangbin and the PURE Neg contributors](https://github.com/easonzhangbin/PURENeg)** for sharing the film-cleaning work behind OpenRevelare's automatic dust detection, and to **[Magnus Holmes](https://github.com/magholmes/film-dust)** for the underlying film-dust engine. Visit the original PURE Neg project to explore its complete workflow and support its author.

The project began as a personal film-copying tool. After user feedback and a rewrite of the core, it went public as a cross-platform open-source project in August 2026. Thanks to the people who supported early development.

- 豆腐
- Caramello_焦糖玛奇朵
- REPEATER000
- jamais
- hhd

## Support the project

OpenRevelare is independently maintained, and its code is available under GPL-3.0-only. If it helps with your film work, you can support the project below.

<p align="center">
  <img src="docs/assets/donate-wechat.png" width="220" alt="WeChat Pay">
  <img src="docs/assets/donate-alipay.png" width="220" alt="Alipay">
</p>

## Limitations and feedback

- 8-bit scans may show banding after inversion, especially in shadows. Prefer 16-bit input for new scans.
- Linux uses a labelled SDR preview fallback. HDR editing and export remain available.
- macOS native presentation still requires real-device validation. CPU rendering and TIFF export remain available.
- The built-in print stocks are simulations and the darkroom paper curves are measured references. They carry no lab certification for individual emulsions.

Include the OS version, workflow, camera or scanner, input format and error details when reporting a problem. Share only reproduction files you have permission to publish. [GitHub Issues](https://github.com/Toshihiko-Lin/Open-Revelare/issues)
