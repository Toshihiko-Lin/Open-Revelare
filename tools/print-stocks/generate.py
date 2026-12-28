"""Author paired full-range Cineon cubes offline from the pinned release-print models."""
import argparse
import hashlib
import itertools
import importlib.metadata
import json
import os
from pathlib import Path
import struct
import subprocess
import sys

for key in ("OPENBLAS_NUM_THREADS", "NUMBA_NUM_THREADS", "MKL_NUM_THREADS", "OMP_NUM_THREADS"):
    os.environ[key] = "1"
import numpy as np

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
PACK = ROOT / "src/OpenRevelare.Core/Assets/PrintStocks"
SOURCE = ROOT / "artifacts/w2film"
LOCK = json.loads((HERE / "sources.lock").read_bytes())
D65 = np.array([.3127, .329, .3583]) / .329
BRADFORD = np.array([[.8951,.2664,-.1614],[-.7502,1.7135,.0367],[.0389,-.0685,1.0296]])
SIZE = 33
PROBES = np.array(list(itertools.permutations([448.25, 460.5, 474.75])) +
                  [[0,445,685],[1023,470,445],[445,0,685],[685,1023,445],[445,685,0],[470,445,1023]])


def json_hash(value):
    return digest(json.dumps(value,sort_keys=True,separators=(",",":")).encode())


def digest(data):
    return hashlib.sha256(data).hexdigest()


def lattice(data):
    return digest(struct.pack("<i6f", SIZE, 0, 0, 0, 1, 1, 1) + data.astype("<f4").tobytes())


def checkout(path, offline):
    def git(*args):
        return subprocess.check_output(["git", "-C", path, *args], text=True).strip()
    if not (path / ".git").exists():
        if offline:
            raise SystemExit(f"Offline source missing at {path}")
        path.parent.mkdir(parents=True, exist_ok=True)
        subprocess.run(["git", "clone", LOCK["repository"], path], check=True)
        git("checkout", "--detach", LOCK["commit"])
    if git("rev-parse", "HEAD") != LOCK["commit"] or git("status", "--porcelain", "--", "src"):
        raise SystemExit("Expected a clean spectral_film_lut checkout at " + LOCK["commit"])
    for name, version in LOCK["dependencies"].items():
        if importlib.metadata.version(name) != version:
            raise SystemExit(f"Install {name}=={version} from sources.lock")
    sys.path.insert(0, str(path / "src"))


def matrix(hdr):
    primaries = ([(.708,.292),(.17,.797),(.131,.046)] if hdr else
                 [(.64,.33),(.3,.6),(.15,.06)])
    p = np.array([[x/y, 1, (1-x-y)/y] for x,y in primaries]).T
    return p * np.linalg.solve(p, D65)


def encode(xyz, hdr):
    ceiling = 1000/203 if hdr else 1
    y = xyz[:,1:2]
    excess = np.maximum(y-.5, 0)
    mapped = np.minimum(y,.5) + (ceiling-.5)*excess/(ceiling-.5+excess)
    rgb = (xyz * (mapped/np.maximum(y,1e-20))) @ np.linalg.inv(matrix(hdr)).T
    rgb = mapped + (rgb-mapped) * (mapped/np.maximum(mapped-np.minimum(0,rgb.min(1,keepdims=True)),1e-20))
    rgb = np.maximum(rgb,0) * (ceiling/np.maximum(ceiling,rgb.max(1,keepdims=True)))
    if not hdr:
        return rgb**(1/2.4)
    l = (rgb*203/10000)**(2610/16384)
    return ((3424/4096+2413/128*l)/(1+2392/128*l))**(2523/32)


def projection(recipe):
    import spectral_film_lut as film
    from spectral_film_lut.film_spectral import FilmSpectral
    from spectral_film_lut.core.color_space import LAD_NEGATIVE
    model = getattr(film, recipe["model"])
    stock = FilmSpectral(model)

    def project(code):
        apd = LAD_NEGATIVE + recipe["slope"]*(code-recipe["anchor"])
        layers = stock.print_from_apd(apd, reference_negative=None, idealized_curve=False)
        xyz, _ = stock.project(layers, projector_kelvin=recipe["projectorKelvin"],
                               white_comp=False, white_balance=0)
        return np.asarray(xyz, dtype=float).reshape(len(code),-1) * (D65 if stock.density_measure == "bw" else 1)

    grey, white = project(np.full((2,3), np.array([[recipe["greyCode"]],[1023.]])))
    adaptation = np.linalg.inv(BRADFORD) @ np.diag((BRADFORD@D65)/(BRADFORD@(grey/grey[1]))) @ BRADFORD
    scale = recipe["greyY"]/grey[1]
    info = dict(greyXYZ=grey.tolist(), projectedWhiteXYZ=white.tolist(), normalization=scale,
                adaptation="Bradford grey to D65", lad=LAD_NEGATIVE.astype(float).round(2).tolist(),
                observer="upstream XYZ_CMFS 380-780 nm, 10 nm", referenceNegative=None,
                idealizedCurve=False, whiteComp=False, whiteBalance=0, masking="stock", inhibition="stock")
    info["measuredLogH"] = [[min(c), max(c)] for c in model.sensiometric_curve]
    info["logHReference"] = np.asarray(stock.log_H_ref,dtype=float).reshape(-1).tolist()

    def authored(code):
        # Creative extension from negative luminance above diffuse white. Both siblings
        # share the unbounded projection, with zero change in value and slope at 685.
        knee = recipe["highlightKneeCode"]
        y = (10**((code-knee)/300)) @ np.array([.2126,.7152,.0722])
        t = np.maximum(0, np.log10(y)*300/(1023-knee))
        return (project(code) @ adaptation.T)*scale * (2**(recipe["highlightExtensionStops"]*t*t))[:,None]
    return authored, info


def generate(recipe, out):
    project, info = projection(recipe)
    grid = np.indices((SIZE,)*3)[::-1].reshape(3,-1).T * (1023/(SIZE-1))
    xyz = project(grid)
    log_h = np.asarray(info["logHReference"]) - recipe["slope"]*(grid-recipe["anchor"])
    if len(info["measuredLogH"]) == 1:
        log_h = log_h[:,1:2]
    limits = np.asarray(info["measuredLogH"])
    info["outsideMeasuredNodes"] = int(np.any((log_h<limits[:,0])|(log_h>limits[:,1]),axis=1).sum())
    stock = dict(**recipe, projection=info, recipeSha256=json_hash(recipe))
    for hdr, key, other in [(False,"sdr","hdr"), (True,"hdr","sdr")]:
        identifier = recipe["id"]+"."+key
        path = out / (identifier+".cube")
        display = "BT.2020 ST 2084 PQ" if hdr else "Rec.709 Gamma 2.4"
        header = (f'# Input: Cineon Printing Density Full Range\n# Display: {display}\n'
                  f'TITLE "{identifier}"\nLUT_3D_SIZE {SIZE}\nDOMAIN_MIN 0 0 0\nDOMAIN_MAX 1 1 1\n')
        with path.open("w", encoding="ascii", newline="\n") as f:
            f.write(header)
            np.savetxt(f, encode(xyz,hdr), fmt="%.9f")
        data = np.loadtxt(path, skiprows=6, dtype=np.float64)
        stock[key] = dict(id=identifier, partner=recipe["id"]+"."+other, file=path.name,
                          sha256=digest(path.read_bytes()), latticeSha256=lattice(data),
                          output="Rec2020Pq" if hdr else "Rec709", white="D65", transfer=display,
                          peakNits=1000 if hdr else 100, nitsPerUnit=203 if hdr else 100,
                          range="full", probes=encode(project(PROBES),hdr).round(9).tolist(),
                          golden=encode(project(np.repeat(
                              np.array([0,95,445,470,685,1023.])[:,None],3,axis=1)),hdr).round(9).tolist())
        stock[key]["contractSha256"] = json_hash({k:v for k,v in stock[key].items()
            if k not in ("golden","probes","sha256","latticeSha256")})
    print(recipe["id"], flush=True)
    return stock


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, default=SOURCE)
    parser.add_argument("--offline", action="store_true")
    parser.add_argument("--out", type=Path, default=PACK)
    args = parser.parse_args()
    checkout(args.source, args.offline)
    args.out.mkdir(parents=True,exist_ok=True)
    recipes = [json.loads(f.read_bytes()) for f in (HERE/"recipes").glob("*.json")]
    source = args.source/"src/spectral_film_lut"
    hashes = {p.relative_to(source).as_posix():digest(p.read_bytes().replace(b"\r\n",b"\n"))
              for p in sorted(source.rglob("*.py")) if "ui" not in p.parts}
    manifest = dict(revision=1, source=LOCK, sourceSha256=hashes,
                    environmentSha256=digest((HERE/"requirements-win-py312.txt").read_bytes().replace(b"\r\n",b"\n")),
                    probeCodes=PROBES.tolist(), review="authored simulation, not a measured calibration",
                    generatorSha256=digest(Path(__file__).read_bytes().replace(b"\r\n",b"\n")),
                    input=dict(encoding="cineon_print_density_full", normalization="G/1023",
                               domainMin=[0]*3, domainMax=[1]*3, channelOrder="RGB red fastest",
                               interpolation="tetrahedral", size=SIZE),
                    stocks=[generate(r,args.out) for r in sorted(recipes,key=lambda r:r["order"])])
    manifest["manifestSha256"] = json_hash(manifest)
    (args.out/"pack.json").write_text(json.dumps(manifest,indent=2,sort_keys=True)+"\n",newline="\n")


if __name__ == "__main__":
    main()
