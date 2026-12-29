# Security Policy

## Supported Versions

Security fixes are released on the latest version only. Before reporting an issue, please verify that it still reproduces on the [latest release](https://github.com/Toshihiko-Lin/Open-Revelare/releases/latest).

## Reporting a Vulnerability

**Please report security vulnerabilities privately on GitHub** via [Security → Report a vulnerability](https://github.com/Toshihiko-Lin/Open-Revelare/security/advisories/new).

Include the affected version and operating system, step-by-step reproduction instructions, and any sample files required (zip crafted image files before attaching).

OpenRevelare is maintained by a single developer. I will respond as soon as possible, usually within a few days, though there is no formal SLA.

## Attack Surface

The application keeps its attack surface small by design:

- **Core image processing is fully offline.** There are no accounts, no telemetry, and no image uploads. Update checks make read-only requests to GitHub or Gitee. App updates and optional components (Deep-WB weights, PURE Neg dust detection) are downloaded only when initiated by the user and verified with SHA-256 before use.
- **Original files stay untouched.** Edits are saved to `.ncproj` project files alongside the source files when writable, or under the user config directory's `rolls/` folder when read-only.
- **Local file parsing is the primary attack surface.** RAW files are decoded by [LibRaw](https://www.libraw.org/), TIFFs by LibTiff, and 8-bit rasters by ImageSharp. Little CMS converts embedded RGB ICC profiles, repository code parses `.cube` LUTs, and `OpenRevelare.Heif.Native` (`libheif` / `x265`) encodes HEIC output. Please report crafted local files that cause crashes, out-of-bounds memory access, or arbitrary code execution.
- **Code signing:** macOS builds are ad-hoc signed without Apple notarization, and Windows installers are unsigned. Because this is an independent project without paid developer certificates, both are known limitations and do not need to be reported.

## ImageSharp Dependency Review (2026-11-04)

**8-bit import** allows only three ImageSharp decoders: JPEG, BMP, and PNG. `RasterInput` uses ImageSharp to identify and decode those formats and checks bit depth, dimensions, and memory budgets before allocating pixel buffers. TIFF and BigTIFF files are handled by `TiffIO` / LibTiff.

The project is currently pinned to **ImageSharp 3.1.12**. The advisories listed below are fixed in 4.1.2, whose Release builds require a separate commercial/source license not currently configured for this repository. These exceptions apply strictly to the audited call paths below; NuGet auditing and all other advisory checks remain enabled:

- **[GHSA-j3p4-wp97-rph4](https://github.com/advisories/GHSA-j3p4-wp97-rph4):** Neither `HistogramEqualization` nor `HalfVector4` is used anywhere in OpenRevelare.
- **[GHSA-j9gm-c75j-xc9q](https://github.com/advisories/GHSA-j9gm-c75j-xc9q), [GHSA-jjfr-hcj7-qf5w](https://github.com/advisories/GHSA-jjfr-hcj7-qf5w):** All TIFF output goes through `TiffIO` / LibTiff, so the ImageSharp TIFF encoder advisories do not apply.
- **[GHSA-wmxv-xphr-5c9g](https://github.com/advisories/GHSA-wmxv-xphr-5c9g):** The `RasterInput` decoder allowlist excludes ImageSharp's BigTIFF decoder, even if a BigTIFF file is renamed with a `.jpg`, `.bmp`, or `.png` extension.
- **[GHSA-gwg2-r3hj-4w44](https://github.com/advisories/GHSA-gwg2-r3hj-4w44):** `RasterInput` reads raw embedded ICC bytes and passes them to Little CMS for validation and conversion, and `JpegIO` attaches raw ICC bytes to exported JPEGs. Neither path touches `IccProfile.Entries` or ImageSharp's CLUT parser.
- **[GHSA-v76p-62qx-wwq2](https://github.com/advisories/GHSA-v76p-62qx-wwq2) (`CVE-2026-106118`):** Affects `3.0.0 ≤ x < 3.2.0` when ImageSharp decodes fax-compressed tiled TIFFs. `RasterInput`'s allowlist excludes TIFF entirely. This exception should be removed when upgrading ImageSharp to 3.2.0 or later.

In production code, `JpegIO` also uses ImageSharp to encode JPEGs, `OnnxDeepWbCorrector.ResizeForInference` uses it for Lanczos3 resizing of in-memory `Rgb24` buffers, and `RasterInput` uses it to read EXIF orientation on 8-bit inputs. On export, `MetadataExtractor` 2.9.3 extracts EXIF from source files and the app reconstructs only portable fields before passing them to the JPEG encoder.

Any new ImageSharp decoding, ICC parsing, TIFF encoding, or histogram equalization usage requires re-auditing and removing the corresponding exception. Once a license is arranged or the dependency is replaced, all exceptions above should be removed.

## Out of Scope

- Scenarios where an attacker can already execute code locally as the same user.
- Man-in-the-middle tampering of update checks that relies on tricking a user into manually opening an external download URL. In-app downloads are user-initiated and verified against SHA-256 before installation.
