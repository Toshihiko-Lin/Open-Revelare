# Phase 2B Release measurements

Windows x64, AMD Ryzen 5 5600X (12 logical processors), NVIDIA GeForce RTX 3070,
DirectCompute, .NET 8 SDK 8.0.423. Times are milliseconds on generated frames.
These component timings exclude window events, decoding, composition and display.
Metal still needs macOS validation.

## Prepared film finish

Run `dotnet run --project benchmarks/OpenRevelare.ComputeBenchmark -c Release -- --resident`.
The fixture uses seed 173 and uniform [0,1) exponential densities. Modern uses
+0.35 EV and RGB gains [1.12, 1, 0.92]. Darkroom uses Kodak Endura Premier
with log exposures [0.12, 0.05, -0.08]. Both target sRGB. Seven timed pairs
alternate CPU/GPU order after eight warmups at preview sizes and two at 24 MP.
CPU includes the density clone. GPU includes one readback and the Modern host
correction. First GPU includes the upload and first-call work, excluding session
creation. Every pair checked all components and the one-upload counter.
The largest measured absolute error was zero for these six fixtures.

| Size | Workflow | CPU median | GPU median | First GPU | Auto CPU | Auto GPU | Auto decision |
| --- | --- | ---: | ---: | ---: | ---: | ---: | --- |
| 800x600 | Modern | 8.6010 | 2.2334 | 40.1691 | 17.3549 | 2.5970 | Accept |
| 800x600 | Darkroom | 3.8150 | 0.9041 | 5.3921 | 4.4229 | 1.2995 | Accept |
| 1600x1200 | Modern | 10.2403 | 6.0237 | 14.6982 | 9.3839 | 5.6571 | Accept |
| 1600x1200 | Darkroom | 10.5775 | 3.0176 | 10.4350 | 10.0702 | 2.7963 | Accept |
| 6000x4000 | Modern | 132.4225 | 97.7185 | 191.7193 | 113.6791 | 78.1972 | Accept |
| 6000x4000 | Darkroom | 123.3077 | 46.6974 | 127.9878 | 122.7682 | 34.1376 | Accept |

Auto CPU and Auto GPU are the independent warm calibration samples from the
production scheduler. The benchmark also checked the full Auto frame against Off.
The paired medians cover only the output transform. Common Stage 2 and fill
run after this gate. A new upload can cost more than finishing once on CPU,
especially at 24 MP. Use the resident results for repeated edits of one frame.
The workload and JIT state affect timings, particularly the first 800x600 run.

## Canonical scene and fallback bitmap

Run `dotnet run --project benchmarks/OpenRevelare.PreviewBenchmark -c Release -- --phase2b`.
The same harness ran first against the production code at `e48bcc3` and then
against Phase 2B. The harness uses seed 173, normalized SDR floats and extended
linear RGB in [-0.2,2.8). Each column is an independent median of 31 runs after
eight warmups for preview sizes, or seven runs after three warmups at 24 MP.
Scene measures `CanonicalPreviewConverter.Convert` including validation.
Fallback measures `BitmapConvert.FromCanonicalScene` on a precomputed scene,
including allocation, Skia lock, encoding, color declaration and disposal.

| Size | Profile | Scene before | Scene after | Fallback before | Fallback after |
| --- | --- | ---: | ---: | ---: | ---: |
| 800x600 | sRGB | 7.2683 | 3.2386 | 3.2342 | 1.0463 |
| 800x600 | DisplayP3 | 7.5458 | 3.6547 | 3.7236 | 1.1212 |
| 800x600 | AdobeRGB | 28.9875 | 10.0064 | 1.6674 | 0.5593 |
| 800x600 | LinearExtendedSrgb | 5.4215 | 1.3506 | 2.0162 | 0.5081 |
| 1600x1200 | sRGB | 31.1944 | 11.1222 | 5.5947 | 2.2112 |
| 1600x1200 | DisplayP3 | 30.9362 | 11.2502 | 6.1025 | 2.4750 |
| 1600x1200 | AdobeRGB | 104.9291 | 31.6084 | 6.1098 | 2.1351 |
| 1600x1200 | LinearExtendedSrgb | 22.4909 | 5.1148 | 6.5816 | 2.2286 |
| 6000x4000 | sRGB | 375.1999 | 144.8247 | 56.1425 | 35.7617 |
| 6000x4000 | DisplayP3 | 377.8969 | 150.5344 | 73.5761 | 32.3887 |
| 6000x4000 | AdobeRGB | 1274.1274 | 392.9816 | 61.9423 | 38.2790 |
| 6000x4000 | LinearExtendedSrgb | 268.6798 | 133.4032 | 84.2491 | 60.9177 |

The ICC reference is LittleCMS 2.19.1 through a forwarding engine. The old
combined sRGB/P3 matrix skipped a float PCS rounding step. The new implementation
preserves that step, so some old approximate Half values change to match the CMM.
The native comparison covers a 65-cubed grid, every 16-bit code, adjacent floats
at code boundaries and random inputs for sRGB, Display P3, Adobe RGB, Rec.709
and DCI-P3. The three power curves take the fast path only on normalized inputs.
ACEScg stays on the native path. Linear extended sRGB is already the carrier.
ProPhoto and Rec.2020 have no registered built-in ICC output identity here.
Bitmap checks compare all 65,536 sRGB table entries and all Half patterns against
the original quantization, including special values and padded rows.
