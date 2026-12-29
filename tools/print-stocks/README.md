# Release Print Pack v1

Reference generation and validation notes for OpenRevelare's built-in paired SDR/HDR film print LUTs.

## Building and Validating

Use **CPython 3.12 on Windows x64** for the reference bake and install the locked wheels into an isolated environment. The first run clones the upstream repository into the ignored `artifacts/` directory. For an offline bake, pass a clean local clone at the revision pinned in `sources.lock`.

```bash
python -m pip install --require-hashes -r tools/print-stocks/requirements-win-py312.txt
python tools/print-stocks/generate.py
python tools/print-stocks/generate.py --offline --source artifacts/w2film
python tools/print-stocks/validate.py
python tools/print-stocks/validate.py --spectral
python tools/print-stocks/validate.py --publish publish/wave3/Gui publish/wave3/Cli
```

With the cached Windows wheels, set `$env:PYTHONPATH = "artifacts/w2libs"` in PowerShell before running the offline bake and spectral check.

- **Default validator (`validate.py`):** Requires only NumPy. Checks both hashes, frozen direct-model vectors, six tetrahedral orders, domain faces, monotonic neutral luminance, and a rising HDR wedge above 203 nits.
- **Spectral comparison (`--spectral`):** Uses the cached source and 100,000 seeded RGB triples per stock. Limits are `1` (p95) and `3` (max) for SDR ΔE00, and `2` (p95) and `6` (max) for HDR ΔEITP. Use the same CPU and wheel set when comparing bytes.
- **Publish verification (`--publish`):** Accepts one or more unpacked .NET publish directories. Verifies notices, embedded manifest, and every `.cube` against the validated source bytes, rejecting loose cubes or embedded Resolve fixtures.

## Color Pipeline and Tone Mapping

The input is full-range Cineon printing density. Each recipe adds a printer-light offset in APD to the upstream LAD negative at code `470` (the seven color prints use `.002` APD per code). The projector uses upstream white compensation, then Bradford adaptation maps the projected code `1023` white to D65 and normalization sets its `Y` to `1`.

- **Offset solving:** Stored offsets were solved with SciPy least squares (`diff_step=1e-3`) using the difference between white-normalized code `470` XYZ and `0.165 × D65`. For `2302`, the upstream green channel gives scalar D65 transmittance; its scalar offset and APD slope were solved together against `Y = .165` at `470` and `Y = .72` at `685`. Each offset is rounded to six decimal places.
- **Neutral tracking:** For color prints, the projection balances chromaticity against the equal-density print at the same mean APD while preserving white-normalized luminance, keeping the neutral ramp D65 through the toe and shoulder.
- **SDR output:** Uses the physical shoulder and Rec.709 Gamma 2.4, with a unit ceiling applied during gamut fitting.
- **HDR output:** Adds up to two stops for color stocks and one stop for `2302` above code `685`, quadratic in the log of relative negative luminance. Its shoulder begins at the 203-nit reference white and rolls toward the 1000-nit ceiling before Rec.2020 PQ encoding.

## Digests and Licensing

- Source hashes use LF-normalized Python files.
- Lattice digests cover a little-endian 32-bit size followed by the domain endpoints and red-fastest `float32` RGB samples.
- The manifest digest excludes its own field and uses sorted compact JSON.
- Licensing details are recorded in [THIRD_PARTY_NOTICES.txt](../../THIRD_PARTY_NOTICES.txt).

## Revision 1 Verification

Two offline bakes on Windows x64 produced identical bytes for all sixteen members and the manifest. The spectral check sampled 100,000 off-grid RGB triples per stock using seed `2383`. The error columns show the 95th percentile and maximum against the unquantized projection. SDR anchors were sampled from the baked cubes using tetrahedral interpolation, then decoded from Gamma 2.4 and re-encoded to sRGB for reporting.

| Print | sRGB at 95 | sRGB at 470 | sRGB at 685 | SDR ΔE00 | HDR ΔEITP | HDR wedge peak (nits) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 2383 | 0.0077 | 0.4430 | 0.8634 | 0.167 / 1.228 | 0.481 / 3.583 | 548.22 |
| 2393 | 0.0021 | 0.4434 | 0.8780 | 0.184 / 1.034 | 0.551 / 3.680 | 548.22 |
| 3513DI | 0.0021 | 0.4437 | 0.8829 | 0.184 / 1.083 | 0.508 / 3.971 | 548.22 |
| 3523XD | 0.0066 | 0.4431 | 0.9040 | 0.201 / 1.064 | 0.741 / 4.494 | 548.22 |
| 2302 | 0.0334 | 0.4434 | 0.8640 | 0.079 / 0.103 | 0.420 / 0.652 | 364.79 |
| 5383 | 0.0091 | 0.4441 | 0.8816 | 0.174 / 1.000 | 0.499 / 3.564 | 548.22 |
| 5384 | 0.0096 | 0.4442 | 0.8858 | 0.156 / 1.112 | 0.430 / 3.513 | 548.22 |
| EXR 5386 | 0.0107 | 0.4444 | 0.8659 | 0.162 / 0.938 | 0.455 / 2.275 | 548.22 |

All SDR members reach D65 `1.000` at code `1023`. The direct projection matches normalized SDR and HDR neutral luminance from `95` through `685`. Interpolating the Gamma 2.4 and PQ grids produces a maximum relative `Y` difference of `0.00149` over that interval. Baked code `470` luminance ranges from `0.16504` to `0.16614`. The fixed `.002` slope gives `3523XD` the brightest diffuse white at `Y = 0.795` after interpolation.

These checks measure numerical agreement with the authored model. Physical print calibration and viewing approval require independent reference materials.
