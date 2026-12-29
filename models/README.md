# `models/` — Separately Licensed Third-Party Assets

> [!WARNING]
> **Files in this directory are not part of OpenRevelare and are outside the project's GPL-3.0-only license.**
> Each asset is distributed under its own license below. The GPL-3.0 license covering the rest of this repository does not, and cannot, override those terms.

## Optional Installation

Default builds and release installers do **not** bundle model weights, though the ONNX runtime is included. Weights stored in this repository exist solely for provenance and development verification and are never copied into default build or release artifacts.

### In-App Installation

Before installation, the **Smart Cast Correction** button appears disabled with a download badge and file size hint (~17.5 MB). Click the download badge and accept the model license to download `net_awb.onnx` from the dedicated GitHub model repository, with automatic fallback to the Gitee mirror if GitHub fails (or choose the mirror directly).

Downloads can be canceled at any time and are verified by file size and SHA-256 before installation, so failures never leave partial weights or overwrite an existing copy. Once installed, the button becomes active immediately.

### CLI Installation and Storage Paths

After reviewing the license below, you can also install the model from the command line:

```bash
OpenRevelare.Cli --install-deep-wb
```

By default, weights are saved to `OpenRevelare/models/net_awb.onnx` under your user data directory:

| Platform | Default path |
|---|---|
| Windows | `%LOCALAPPDATA%/OpenRevelare/models/net_awb.onnx` |
| Linux / macOS | `${XDG_DATA_HOME:-~/.local/share}/OpenRevelare/models/net_awb.onnx` |

Set `OPENREVELARE_DATA_DIR` to override the OpenRevelare data root. To uninstall the optional model, delete `net_awb.onnx` from that directory.

### Offline Installation and Verification

Download `net_awb.onnx` manually from the [pinned GitHub release](https://github.com/Toshihiko-Lin/openrevelare-models/releases/download/deep-wb-v1/net_awb.onnx) or the [Gitee mirror](https://gitee.com/Toshihiko-Lin/openrevelare-models/releases/download/deep-wb-v1/net_awb.onnx), then place it in the user data path above or in `models/net_awb.onnx` beside the executable. With `--print-awb`, the CLI also accepts `--awb-model <path>` to load weights from a custom path.

- **Standalone license notice:** [DeepWB-NOTICE.txt](DeepWB-NOTICE.txt) (also mirrored alongside the Gitee release)
- **SHA-256:** `50503B7F6CFB0663EBA0D0D61CBC68E8E93E56581DB3143B203BAB163F7C9F54`

---

## `net_awb.onnx` Licensing

| Field | Details |
|---|---|
| Upstream | [mahmoudnafifi/Deep_White_Balance](https://github.com/mahmoudnafifi/Deep_White_Balance) |
| Authors | Mahmoud Afifi, Konstantinos G. Derpanis, Björn Ommer, Michael S. Brown |
| Paper | *Deep White-Balance Editing*, CVPR 2020 |
| License | **CC BY-NC-SA 4.0** (Attribution-NonCommercial-ShareAlike 4.0 International) |
| License text | https://creativecommons.org/licenses/by-nc-sa/4.0/legalcode |

The upstream README also notes:

> "This software is provided for research purposes only and CAN NOT be used for commercial purposes."

OpenRevelare uses this model for optional Smart Cast Correction. OpenRevelare itself is free, not sold, and has no in-app purchases or subscriptions, so distribution is non-commercial.

**Your use or redistribution of `net_awb.onnx` is governed by CC BY-NC-SA 4.0**, independent of the GPL-3.0 rights you hold for OpenRevelare's source code:

- **No commercial use or bundling:** You must **not** use the weights commercially or redistribute them as part of a commercial product, even when exercising your GPL-3.0 right to redistribute OpenRevelare's **code** commercially. Default release packages omit the weights; do not add them back into commercial distributions.
- **Attribution:** Any redistribution must retain the attribution above and cite the authors' paper.
- **ShareAlike:** Modified weights must be distributed under the same license.

If you are one of the authors of these weights and would like us to stop hosting or referencing them, please open an issue at https://github.com/Toshihiko-Lin/Open-Revelare/issues and we will remove them promptly.

---

## See Also

- **Optional PURE Neg / FibreNet dust detection component:** Hosted as a separate platform download under MIT / upstream BSD / Node.js runtime notices; see [packaging/pureneg/README.md](../packaging/pureneg/README.md) and [src/OpenRevelare.Gui/Assets/pureneg/NOTICE.txt](../src/OpenRevelare.Gui/Assets/pureneg/NOTICE.txt) (PURE Neg brand artwork belongs to its original rights holders and is not covered by the software MIT or GPL licenses).
- **Other separately licensed assets (including Resolve LUT local fixtures excluded from published builds):** See the complete inventory in [THIRD_PARTY_NOTICES.txt](../THIRD_PARTY_NOTICES.txt).
