# Release print pack v1

Use CPython 3.12 on Windows x64 for the reference bake. Install the locked wheels into an isolated environment. The first run clones the upstream repository into the ignored artifacts directory. For an offline bake, pass a clean local clone at the revision in sources.lock.

    python -m pip install --require-hashes -r tools/print-stocks/requirements-win-py312.txt
    python tools/print-stocks/generate.py
    python tools/print-stocks/generate.py --offline --out artifacts/second-pack
    python tools/print-stocks/validate.py
    python tools/print-stocks/validate.py --spectral
    python tools/print-stocks/validate.py --publish publish/wave3/Gui publish/wave3/Cli

The optional publish check takes one or more unpacked .NET publish directories. It verifies the notices, embedded manifest and every cube against the validated source bytes, and rejects loose cubes or embedded Resolve fixtures.

The default validator only needs NumPy. It checks both hashes, frozen direct-model vectors, six tetrahedral orders, domain faces, monotonic neutral luminance and a rising HDR wedge above 203 nits. The spectral comparison uses the cached source and 100,000 seeded RGB triples per stock. Its limits are 1 and 3 for SDR ΔE00 p95 and maximum, and 2 and 6 for HDR ΔEITP. Use the same CPU and wheel set when comparing bytes.

The input is full-range Cineon printing density. The adapter adds .002 APD per code around the upstream LAD negative at 445. The authored print is balanced at 470 with a single Bradford adaptation and scaled to Y = .15. The color stocks plateau early, so above diffuse white the shared projection gains up to two stops, quadratic in log negative luminance. The B&W stock uses the upstream green channel and D65 scalar transmittance. Each rendition uses its own luminance shoulder and gamut fit. The PQ mastering ceiling is 1000 nits. The wedge is deliberately below that ceiling.

The source hashes use LF-normalized Python files. The lattice digest covers a little-endian 32-bit size followed by the domain endpoints and red-fastest float32 RGB samples. The manifest digest excludes its own field and uses sorted compact JSON. See THIRD_PARTY_NOTICES.txt for licensing.

## Revision 1 verification

Two bakes on the reference Windows x64 host produced identical bytes for all sixteen members and the manifest. The spectral check sampled 100,000 off-grid RGB triples per stock using seed 2383. Each cell shows the 95th percentile and maximum interpolation error against the unquantized projection. The last column gives the highest luminance on the neutral wedge.

| Print | SDR ΔE00 | HDR ΔEITP | Wedge peak (cd/m²) |
| --- | ---: | ---: | ---: |
| 2383 | 0.164 / 1.357 | 0.410 / 2.538 | 361.07 |
| 2393 | 0.166 / 0.941 | 0.388 / 3.169 | 352.05 |
| 3513DI | 0.178 / 1.085 | 0.419 / 3.629 | 326.80 |
| 3523XD | 0.179 / 1.410 | 0.578 / 3.912 | 330.66 |
| 2302 | 0.063 / 0.118 | 0.247 / 0.326 | 218.27 |

### Historical color prints

The three recipes marked `Historical` follow the original five in the manifest. They use the same source revision, projection settings and validation thresholds.

| Print | SDR ΔE00 | HDR ΔEITP | Wedge peak (cd/m²) |
| --- | ---: | ---: | ---: |
| 5383 | 0.156 / 1.419 | 0.423 / 2.995 | 335.32 |
| 5384 | 0.146 / 1.165 | 0.376 / 2.930 | 337.43 |
| EXR 5386 | 0.157 / 0.779 | 0.376 / 2.137 | 360.73 |

These checks measure numerical agreement with the authored model. Physical print calibration and viewing approval require independent reference materials.
