<p align="center">
  <img src="docs/assets/logo.png" width="96" alt="OpenRevelare">
</p>

<h1 align="center">OpenRevelare</h1>

<p align="center">
  <img src="src/OpenRevelare.Gui/Assets/branding/contact-sheet-wordmark.png" width="480" alt="OpenRevelare">
</p>

<p align="center">
  <b>An open-source digital darkroom for film negatives and slides</b><br>
  <sub>Calibrate, edit, and export camera-copied RAWs and scanner files, one roll at a time.</sub>
</p>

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

<p align="center"><a href="#overview">English</a> &nbsp;·&nbsp; <a href="README.zh-CN.md">简体中文</a></p>

<p align="center">
  <a href="#installation-and-quick-start">Download</a> &nbsp;·&nbsp;
  <a href="#workflows-and-interface">Workflows</a> &nbsp;·&nbsp;
  <a href="#features-and-performance">Features</a> &nbsp;·&nbsp;
  <a href="#reference-and-documentation">Docs</a> &nbsp;·&nbsp;
  <a href="#faq-and-known-limitations">FAQ</a> &nbsp;·&nbsp;
  <a href="#building-from-source-and-cli">Build &amp; CLI</a> &nbsp;·&nbsp;
  <a href="#license-and-third-party-components">License</a>
</p>

---

## Overview

OpenRevelare 2.0 is a standalone digital darkroom for film negatives and slides. Built with C# / .NET 8 and Avalonia, it runs on Windows, Linux, and macOS and opens camera-copied RAW files, scanner TIFFs and compatible DNGs, as well as 8-bit JPEG, BMP, and PNG scans. All processing happens locally without altering your original files, and there is no account, subscription, or companion editor required.

The workflow splits physical film inversion from creative finishing into two stages:

| Stage | Scope | What it handles |
|---|---|---|
| **Physical Film Calibration** | Roll baseline & per-frame overrides | Film-base transmittance, density endpoints, channel balance, lens correction, and LCC flat-fielding |
| **Three-Mode Finishing** | Roll workflow & independent per-frame edits | **Standard**, **Cinema DI**, and **Darkroom**, each keeping its own settings when you switch modes |

<sub>New negative rolls use the DiV3 pipeline. Existing v1/v2 projects keep their original rendering when opened or saved, and can be migrated to DiV3 whenever you prefer.</sub>

---

## Workflows and Interface

<sub>All 2.0 screenshots below use synthetic virtual sample frames to show how each workspace is laid out and why.</sub>

<br>

### Physical Film Calibration

Measure and lock the film base, channel balance, and density endpoints once for the whole roll so all three DiV3 negative workflows start from the same physical baseline. When a single frame is badly over- or under-exposed, override its calibration locally without throwing off the rest of the roll.

<p align="center">
  <img src="docs/assets/v2/calibration-en.png" width="100%" alt="Physical Film Calibration workspace"><br>
  <sub>Roll-level film base and density calibration with optional per-frame overrides.</sub>
</p>

<br>

### Standard

Built for everyday editing, **Standard** reconstructs scene-linear light from calibrated density and rolls off highlights smoothly through an analytic shoulder in both SDR and HDR. You get familiar white balance, tone, three-zone Color Balance, curves, and OKLCh Vibrance controls. If you prefer to finish grading in another app, export the reconstructed positive prior to creative edits as a 32-bit float **Scene-Linear Positive DNG 1.4**.

<p align="center">
  <img src="docs/assets/v2/mode-standard-en.png" width="100%" alt="Standard finishing mode"><br>
  <sub>Scene-linear reconstruction with SDR/HDR highlight roll-off and familiar tone and color tools.</sub>
</p>

<br>

### Cinema DI

Modeled on a motion-picture DI pipeline, **Cinema DI** breaks film calibration, Cineon printer-light grading, imaging, and output trim into serial nodes `01`–`04`. Where supported, you can inspect any node's output or bypass it without losing its adjustments. Grade with the 2D Printer Light Wheel around **Cineon code 470**, press <kbd>L</kbd> to view Cineon Log, and export a 32-bit float **Cineon printing-density TIFF** carrying either base density or your pre-LUT grade.

DiV3 v7 splits Cinema DI into two output branches:

- **Digital Cinema** offers **Modern Display** and **Cinema Reference** for the ACES 2 viewing transform, alongside Classic DRT and display-referred Creative LUTs.
- **Film Print** includes eight built-in MIT-licensed SDR/HDR print stock pairs for live preview in the LUT gallery, plus custom Cineon `.cube` LUTs organized in searchable category folders:
  - *Stocks:* Kodak VISION 2383, Kodak VISION Premier 2393, Fujifilm Eterna-CP 3513DI, Fujifilm Eterna-CP 3523XD, Kodak 2302 B&W, Kodak 5383, Kodak 5384, and Kodak EXR 5386.
  - *Tone mapping:* Both versions of each pair map code `470` to D65 mid-gray and code `1023` to D65 white (Rec.709 Gamma 2.4 for SDR; BT.2020 PQ for HDR).

<p align="center">
  <img src="docs/assets/v2/mode-cinema-di-en.png" width="100%" alt="Cinema DI grading mode"><br>
  <sub>01–04 serial node grading around Cineon 470 with Digital Cinema and Film Print output branches.</sub>
</p>

<br>

### Darkroom

**Darkroom** simulates a reflective silver-halide print in SDR by modeling an optical enlarger and paper response instead of applying static presets. Work over a full-workspace backlit lightbox with a carrier stack, fit paper response with gray and shadow metering, and dial in F-stop timing and filtration using test strips, grade proofs, and ring-around trials.

- **Papers:** Six measured curves (Kodak Endura Premier, Portra Endura, Supra Endura, Ultra Endura, Ektacolor Edge, and Ilford MGFB grades `00`, `0`–`5`), plus a seventh derived **Neutral RA-4** reference.
- **Enlarger & easel:** Pick a hardware-modeled YMC dichroic head or an additive RGB LED head, crop optically on the easel, and optionally keep the paper border on export.
- **Print controls:** Switch Paper Black between **Paper Proof** and **Display Balanced**, and tune pre-paper contrast (`K`), pre-flash, matte finish, and B&W toning.

<p align="center">
  <img src="docs/assets/v2/mode-darkroom-en.png" width="100%" alt="Darkroom printing mode"><br>
  <sub>Optical enlarger and measured silver-halide paper simulation in SDR.</sub>
</p>

<br>

### Library and Floating Tools

<table>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/library-en.png" width="100%" alt="Library"></p>
      <b>Library &amp; project recovery</b><br>
      <sub>Organizes work by roll rather than loose files, showing cached contact-sheet covers, active workflow, and calibration status without re-decoding RAWs. Includes non-destructive relocation if folders or <code>.ncproj</code> files move.</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/tool-dust-crop-en.png" width="100%" alt="Floating Dust and Crop toolbox"></p>
      <b>Floating Dust &amp; Crop toolbox</b><br>
      <sub>Floats over the workspace or detaches to a second window so retouching and cropping do not interrupt your active finishing view. Brings optional PURE Neg AI, infrared channels, and manual healing together in one place.</sub>
    </td>
  </tr>
</table>

<br>

### Calibration Center and Core Dialogs

Open the **Device & Color Calibration Center** from **Settings → Device calibration…**. For camera copying, it supports dark and open-gate references, LCC flat fields, RGB narrow-band calibration, and solving a 6- or 10-parameter `FilmSystemProfile` from a ColorChecker Classic 24 negative (with independent validation on a second chart negative). For scanners, it works with SilverFast or VueScan IT8 and ArgyllCMS workflows while guarding against applying an input ICC transform twice. For specialized heritage digitization, commercial archiving, or research, [DiVERE](https://github.com/flipswitchingmonkey/DiVERE) remains a great tool and is also the source of OpenRevelare's MIT-licensed paper curve data.

<table>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-device-calibration-en.png" width="100%" alt="Device Calibration Center"></p>
      <b>Device &amp; Color Calibration Center</b><br>
      <sub>Guided input calibration for dark/open gate, RGB narrow-band decoupling, LCC flat-fielding, ColorChecker 24 profiling, and scanner IT8/ICC imports with double-ICC protection.</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-export-en.png" width="100%" alt="Export and scientific handoffs"></p>
      <b>Export &amp; scientific handoffs</b><br>
      <sub>Grouped by output goal: finished SDR/HDR images (JPEG, 10-bit HEIC, 16-bit TIFF), external grading DNGs, and 32-bit float scientific handoffs (Scene-Linear DNG 1.4 and Cineon Log TIFF) with exact ICC contracts.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-split-en.png" width="100%" alt="Strip Splitting workbench"></p>
      <b>Strip Splitting workbench</b><br>
      <sub>Non-destructive splitter for scanner and camera-copied strips. Auto-detects frames with tilt straightening, per-frame orientation, and crop margins, and reuses a verified layout across aligned strips in the same roll.</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-contact-sheet-en.png" width="100%" alt="Contact Sheet preview"></p>
      <b>Contact Sheet preview</b><br>
      <sub>Builds an archival proof sheet stamped with film stock, camera, ISO, and process in light or dark paper styles, with both SDR and HDR export.</sub>
    </td>
  </tr>
</table>

<details>
<summary><b>More utility dialogs: Import, LUT Library, Roll Sync, and Preferences</b></summary>

<br>

<table>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-import-en.png" width="100%" alt="Import wizard"></p>
      <b>Import wizard</b><br>
      <sub>Sets film type, strip detection, analysis policy, and saved device or light-source profiles up front so the pipeline starts in the right color domain from the first frame.</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-lut-library-en.png" width="100%" alt="LUT Library"></p>
      <b>LUT Library</b><br>
      <sub>Keeps custom <code>.cube</code> 3D LUTs in one place with explicit input/output color-contract status so display-referred LUTs are not mistakenly applied to Cineon log signals.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-sync-en.png" width="100%" alt="Roll Sync"></p>
      <b>Roll Sync</b><br>
      <sub>Separates batch sync into calibration, active-workflow, and shared tone layers so applying roll-wide edits preserves intentional per-frame tweaks.</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-preferences-en.png" width="100%" alt="Preferences"></p>
      <b>Preferences</b><br>
      <sub>Configures theme, language, GPU acceleration, <code>MemoryProfile</code> policies, and local cache or optional model paths while keeping user data folders transparent and intact across upgrades.</sub>
    </td>
  </tr>
</table>

</details>

---

## Features and Performance

| Category | Capabilities |
|---|---|
| **Inversion & Calibration** | Cineon density inversion for color and B&W negatives, auto-calibration, roll lock, per-frame overrides, and white/black endpoint calibration for slides |
| **Three Workflows** | Standard scene-light rendering, dual-branch Cinema DI grading, and reflective SDR Darkroom printing |
| **Device & Lens Correction** | Camera and scanner profiles, ColorChecker Classic 24, LCC flat-fielding, narrow-band light decoupling (Path A), embedded lens metadata or offline Lensfun matching, distortion and vignetting correction |
| **Strip Splitting & 135 Crop** | Three-column Strip Splitting workbench for scanner strips and camera RAWs: re-detect frames, straighten, set orientation, reuse layouts across the roll, or export frames as lossless 16-bit TIFFs. [135 auto crop](docs/auto-crop-135.md) frames 3:2 image area or 37:35 with border |
| **Dust & Crop** | Floating or detachable toolbox, optional PURE Neg AI, VueScan RGBI DNG and multi-page IR TIFF, manual Heal and Scratch tools with <kbd>Alt</kbd> + <kbd>Click</kbd> sampling, feather, opacity, and Visualize Spots (<kbd>A</kbd>) |
| **Workspace & Scopes** | Resizable panes, Histogram, Waveform, RGB Parade, Vectorscope, roll sync, virtual copies, undo/redo, archival contact sheets, and `MemoryProfile` |
| **Finished Output** | 16-bit TIFF, JPEG (including HDR gain-map JPEG with Matched Base v2 on supported branches), 10-bit Direct PQ or Adaptive HDR HEIC, 16-bit finished linear DNG, exact ICC for managed SDR outputs (sRGB, Display P3, Adobe RGB), export templates, resizing, and sharpening |
| **Scientific Handoffs** | 32-bit float Scene-Linear Positive DNG 1.4, 32-bit float Cineon Printing-Density Log TIFF, and 32-bit float Scene-Linear ACEScg TIFF for compatible legacy and slide workflows |
| **Diagnostics & Archive** | Frame reports recording input domain, film-base source, and inversion details; CLI input audit; film-capture EXIF and equipment library; light/dark archival contact sheets with roll metadata and HDR export |

**Supported formats:** Import `DNG`, `NEF`, `CR2`/`CR3`, `ARW`, `RAF`, `RW2`, `ORF`, `PEF`, `IIQ`, Hasselblad/Flextight `.fff`, `TIFF`, and 8-bit `JPEG` (`.jpg`, `.jpeg`, `.jpe`, `.jfif`), `BMP`, and `PNG`. `HEIC` is export-only (10-bit Direct PQ or Adaptive HDR).

**Local engine, GPU acceleration & memory:** Inversion and color management run locally on a shared CPU core used by both the GUI and CLI, keeping originals untouched. On supported Windows (D3D11) and macOS (Metal) hardware, OpenRevelare adaptively offloads resizing, sharpening, combined resize-and-sharpen on export, and 3D print LUT interpolation to the GPU. DiV3 Standard and eligible color Darkroom finishing can also reuse film data already resident on the GPU. During calibration, GPU results are verified against CPU output and fall back to the CPU whenever needed (see [GPU compute](packaging/compute/README.md)). In Preferences, set `MemoryProfile` to **Auto**, **Low memory**, or **High performance**, inspect live memory usage, and clear caches on demand.

---

## Installation and Quick Start

Download the package for your platform from [GitHub Releases](https://github.com/Toshihiko-Lin/Open-Revelare/releases/latest). Every release bundles the .NET runtime.

| Platform | Package | Status & requirements |
|---|---|---|
| **Windows 10/11 x64** | `setup.exe` | Stable; no additional dependencies |
| **Linux x86_64** | `.AppImage` | Beta; glibc ≥ 2.35 |
| **macOS Apple Silicon** | `-arm64.dmg` | Beta; macOS 12+, awaiting real-device validation |
| **macOS Intel** | `-x86_64.dmg` | Beta; macOS 12+, awaiting real-device validation |

<details>
<summary><b>Platform notes (Windows, macOS, Linux)</b></summary>

<br>

- **Windows:** If SmartScreen appears, select **More info → Run anyway**.
- **macOS:** Approve the first launch under **System Settings → Privacy & Security → Open Anyway**, or run:

  ```bash
  xattr -dr com.apple.quarantine /Applications/OpenRevelare.app
  ```

- **Linux:**

  ```bash
  chmod +x OpenRevelare-*.AppImage && ./OpenRevelare-*.AppImage
  ```

  Add `--appimage-extract-and-run` if the AppImage cannot start directly. Previews on Linux currently fall back to SDR, while HDR editing and export remain available.

</details>

### Your First Roll

For a full walkthrough, read [Your first roll](src/OpenRevelare.Gui/Assets/docs/FIRST-ROLL.en.md) (also available from the **Help** menu).

1. **Import** your source files and fill in roll metadata. Pick a saved device profile if you have one, and split long film strips into individual frames as needed.
2. **Calibrate the film** by measuring the roll's film base, channel balance, and density endpoints. Lock the baseline once it looks right, and use per-frame overrides on frames that need extra help.
3. **Choose a finishing workflow:** Edit negatives in **Standard**, grade in **Cinema DI**, or print in **Darkroom**. Slides have their own white and black endpoint calibration.
4. **Retouch and crop** with the **Dust & Crop** toolbox to inspect dust repairs, straighten horizons, and frame your crop. Keep the toolbox floating over the canvas or detach it into a separate window.
5. **Export or archive** finished photos, scientific handoffs, or a contact sheet with roll details. Back up your source files, project file, and referenced assets together so the roll can always be re-processed later.

> [!NOTE]
> OpenRevelare saves edits automatically. When the source folder is writable, `.ncproj` is written beside your source files; for read-only sources, it goes into your personal `rolls` folder (see **Default data, cache, and project locations** below).

---

## Reference and Documentation

| Area | Documents |
|---|---|
| **User Guides** | [Your first roll](src/OpenRevelare.Gui/Assets/docs/FIRST-ROLL.en.md) · [Operation guide](src/OpenRevelare.Gui/Assets/docs/GUIDE.en.md) · [Technical theory](src/OpenRevelare.Gui/Assets/docs/THEORY.en.md) |
| **Technical Reference** | [Documentation index](docs/README.md) · [Color-management architecture](docs/color-management-architecture.md) · [Scanner DNG](docs/scanner-dng.md) · [Print stock pack](tools/print-stocks/README.md) |
| **Project & Policies** | [Changelog](CHANGELOG.md) · [Contributing](CONTRIBUTING.md) · [Security policy](SECURITY.md) · [Third-party notices](THIRD_PARTY_NOTICES.txt) |

<details>
<summary><b>How it works: density math and the DiV3 pipeline</b></summary>

<br>

The core converts transmittance `T` to logarithmic density:

$$D = -\log_{10}(T)$$

Film-base normalization, density-domain white balance, and inversion follow in order:

$$T_{norm} = T / T_{base}$$

$$D_{corr}[c] = D[c] \times w_{high}[c] + w_{offset}[c]$$

$$T_{pos} = 10^{\left(\frac{R_{out}}{D_{max}[c]}D[c]-R_{out}\right)}$$

DiV3 linearizes the input first and applies optical correction, LCC flat-fielding, and narrow-band decoupling (Path A) where applicable. It then removes the film base, balances channels in the density domain, and inverts to `PreparedFilm` (exponentiated printing density with a fill mask). From there, **Standard** reconstructs scene-linear light, **Cinema DI** grades Cineon printing density, and **Darkroom** computes paper reflectance. Before display or export, color-managed SDR goes through exact ICC conversion while HDR takes an extended-linear output path. See the [color-management architecture](docs/color-management-architecture.md) for the complete signal and file contracts.

</details>

<details>
<summary><b>Default data, cache, and project locations</b></summary>

<br>

| Content | Windows | Linux / macOS |
|---|---|---|
| Settings & roll index (`settings.json`, `catalog.json`) | `%APPDATA%\OpenRevelare\` | `$XDG_CONFIG_HOME/OpenRevelare/` |
| Contact-sheet cache | `%LOCALAPPDATA%\OpenRevelare\sheets\` | `$XDG_CACHE_HOME/OpenRevelare/sheets/` |
| DNG decode cache (Adobe-converted DNGs) | `.revelare-cache/` beside source (default) | Same |
| Custom LUTs | `%LOCALAPPDATA%\OpenRevelare\luts\` | `$XDG_DATA_HOME/OpenRevelare/luts/` |
| Device calibrations | `%LOCALAPPDATA%\OpenRevelare\device-calibrations\` | `$XDG_DATA_HOME/OpenRevelare/device-calibrations/` |
| Film system profiles | `%LOCALAPPDATA%\OpenRevelare\film-system-profiles\` | `$XDG_DATA_HOME/OpenRevelare/film-system-profiles/` |
| Optional Deep-WB model | `%LOCALAPPDATA%\OpenRevelare\models\net_awb.onnx` | `$XDG_DATA_HOME/OpenRevelare/models/net_awb.onnx` |
| Project file | `.ncproj` beside source when writable; otherwise `%APPDATA%\OpenRevelare\rolls` | Beside source when writable; otherwise `$XDG_CONFIG_HOME/OpenRevelare/rolls/` |

Default XDG roots resolve to `~/.config`, `~/.cache`, and `~/.local/share`. Set `OPENREVELARE_CONFIG_DIR` and `OPENREVELARE_DATA_DIR` to relocate configuration and data roots. Cache locations and size limits can also be changed in Preferences (a custom contact-sheet cache uses a `.revelare-sheets/` subfolder). Uninstalling leaves this data in place.

</details>

## FAQ and Known Limitations

<details>
<summary><b>Can I import an 8-bit scan?</b></summary>

<br>

Yes. OpenRevelare reads the embedded RGB ICC profile in JPEG, BMP, and PNG scans when present, and assumes sRGB otherwise. Only RGB channels are read (transparency is ignored). For new negative scans, save 16-bit per-channel TIFFs to reduce the risk of shadow banding after inversion.

</details>

<details>
<summary><b>Do edits modify my original files?</b></summary>

<br>

No. Edits are stored in `.ncproj` project files. Even after exporting TIFFs, keep your originals, project files, custom LUTs, and calibration references backed up together so you can process the roll again later.

</details>

<details>
<summary><b>Why does HDR look different in another app?</b></summary>

<br>

HDR rendering depends on the operating system, display, and viewer (and Linux previews currently fall back to SDR). Export a single test frame and check it in your target viewer before exporting an entire roll.

</details>

<details>
<summary><b>Is Smart Cast Correction required?</b></summary>

<br>

No. If you want to use Deep-WB, accept its license and download the weights separately. It uses the non-commercial **CC BY-NC-SA 4.0** license, separate from OpenRevelare's GPL license. Read [model licensing](models/README.md) before installing.

</details>

<br>

### Known Limitations

- 8-bit scans may show banding after inversion, especially in shadows; prefer 16-bit input for new scans.
- Linux uses a labeled SDR preview fallback, though HDR editing and export remain available.
- Native macOS presentation still awaits real-device validation; CPU rendering and TIFF export remain available.
- Built-in print stocks are simulations and darkroom paper curves are measured references, with no lab certification for individual emulsions.

> [!TIP]
> Found a bug or want to share feedback? Open an issue on [GitHub Issues](https://github.com/Toshihiko-Lin/Open-Revelare/issues) with your OS version, workflow, camera or scanner model, input format, and error details. Only attach sample files you have permission to publish.

## Building from Source and CLI

Requires **.NET 8 SDK**, **Python 3.12+**, **CMake 3.21+**, and a **C/C++ toolchain** (Visual Studio 2022 C++ on Windows, Xcode Command Line Tools on macOS, GCC/Clang on Linux), plus **NASM 2.13+** on `PATH` for x64 HEIC builds. The first native build downloads checksum-pinned dependencies automatically.

<details>
<summary><b>Build native dependencies, test, and run from source</b></summary>

<br>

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

Build native dependencies on **Linux / macOS**:

```bash
bash packaging/lcms/build-unix.sh
bash packaging/libraw/build-unix.sh
python3 packaging/compute/build.py
python3 packaging/heif/build.py
```

For native macOS presentation, also run `bash packaging/macos/build-macos-presenter.sh` on macOS.

Build, test, and run:

```bash
dotnet build OpenRevelare.sln -c Release -warnaserror
dotnet test OpenRevelare.sln -c Release --no-build
dotnet run --project src/OpenRevelare.Gui -c Release
```

Native dependency docs: [LibRaw](packaging/libraw/README.md) · [Little CMS](packaging/lcms/README.md) · [HEIC](packaging/heif/README.md) · [GPU compute](packaging/compute/README.md). Platform packaging and release checks are documented in [RELEASE.md](RELEASE.md).

</details>

<details>
<summary><b>Command-Line Interface (CLI) examples and handoff flags</b></summary>

<br>

The CLI uses the same rendering and export engine as the GUI:

```bash
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o standard.tiff --workflow modern
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o digital.tiff --workflow di --cinema-branch digital --drt aces2
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o print.tiff --workflow di --cinema-branch film-print --print-stock or.vision2383.d65@1
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o darkroom.tiff --workflow darkroom --paper kodak-endura-premier
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o scene-linear.dng --dng-scene-linear
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o cineon-base.tiff --raw-handoff
dotnet run --project src/OpenRevelare.Cli -- audit-input --input neg.tiff --output input-audit.json
```

For TIFFs without a usable ICC profile, pass either `--input-linear` or `--input-srgb`. Inversion uses the two calibrated density endpoints and output range; legacy `--d-max`, `--grade`, `--pivot`, and `--scan-exposure-ev` flags are still accepted as no-ops.

- `--dng-scene-linear` writes a 32-bit float DNG 1.4 positive before creative white balance, exposure, and display roll-off.
- `--raw-handoff` writes base Cineon printing density to an untagged 32-bit float TIFF.
- `--intent none` writes the pre-LUT grade in Cinema DI, or a 32-bit float Scene-Linear ACEScg TIFF with ICC in legacy and slide workflows.

</details>

<br>

Before submitting changes, please read [CONTRIBUTING.md](CONTRIBUTING.md). Calibration experiments live in [`docs/calibration/`](docs/calibration/), and color-management decisions are recorded in [`docs/color-management-architecture.md`](docs/color-management-architecture.md).

---

## License and Third-Party Components

- **OpenRevelare source code** is licensed under **GPL-3.0-only** ([LICENSE](LICENSE)).
- **Automatic dust detection (MIT)** uses code from [PURE Neg](https://github.com/easonzhangbin/PURENeg), maintained by easonzhangbin, and the [film-dust engine](https://github.com/magholmes/film-dust) by Magnus Holmes, pinned to OpenRevelare's [integration fork](https://github.com/Toshihiko-Lin/PURENeg). Full component scopes, revisions, and notices are listed in [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt). The optional PURE Neg training export lets you pick reviewed or applied samples to share, with nothing selected by default ([training pack format and privacy details](docs/pureneg-training-pack.md)).
- **Optional Deep-WB model (CC BY-NC-SA 4.0):** `models/net_awb.onnx` (Deep White-Balance Editing) is distributed under **CC BY-NC-SA 4.0**, outside this project's GPL scope ([models/README.md](models/README.md), [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt)). Default packages include the ONNX runtime while model weights download separately when you accept the license in Smart Cast Correction or run `OpenRevelare.Cli --install-deep-wb`. If GitHub fails, downloads retry automatically via the [Gitee mirror](https://gitee.com/Toshihiko-Lin/openrevelare-models/releases/download/deep-wb-v1/net_awb.onnx); manual offline install is also supported.
- **Print stocks & paper curves (MIT):** The eight paired SDR/HDR print stocks are generated from Jan Lohse's MIT-licensed [spectral_film_lut](https://github.com/JanLohse/spectral_film_lut) models ([print stock pack](tools/print-stocks/README.md)). Darkroom measured paper curves come from DiVERE (Copyright © 2025 V7, MIT). See [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt).
- **Color transforms & lens database:** ACES 2 forward output transform is adapted from [aces-core](https://github.com/aces-aswf/aces-core) under **Apache-2.0**. Offline lens identification uses the unmodified [Lensfun](https://github.com/lensfun/lensfun) calibration database under **CC BY-SA 3.0 Unported** (no Lensfun library code is incorporated). See [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt) for all redistributed libraries and local compatibility fixtures.
- **Other references:** darktable's `negadoctor` and [LightSourceDecouple](https://github.com/karasuyasabou/LightSourceDecouple).

## Acknowledgements and Support

Special thanks to **[easonzhangbin and the PURE Neg contributors](https://github.com/easonzhangbin/PURENeg)** for sharing the film-cleaning work behind OpenRevelare's automatic dust detection, and to **[Magnus Holmes](https://github.com/magholmes/film-dust)** for the underlying film-dust engine. Visit the original PURE Neg project to explore its full workflow and support its author.

OpenRevelare began as a personal film-copying tool. After early user feedback and a full core rewrite, it went public as a cross-platform open-source project in August 2026. Thanks to everyone who helped shape early development:

- 豆腐
- Caramello_焦糖玛奇朵
- REPEATER000
- jamais
- hhd

### Support the Project

OpenRevelare is maintained independently under **GPL-3.0-only**. If it saves you time with your film work, you can support the project below:

<br>

<p align="center">
  <img src="docs/assets/donate-wechat.png" width="210" alt="WeChat Pay">&nbsp;&nbsp;&nbsp;&nbsp;
  <img src="docs/assets/donate-alipay.png" width="210" alt="Alipay">
</p>
