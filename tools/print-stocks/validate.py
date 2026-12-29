"""Validate shipped bytes without downloading models. --spectral also compares off-grid light."""
import argparse
import json
from pathlib import Path
import struct
import numpy as np
from generate import PROBES, json_hash, PACK, LOCK, SIZE, SOURCE, HERE, checkout, projection, encode, digest, lattice, matrix


def tetrahedral(data, q):
    v = q * (SIZE - 1)
    base = np.minimum(v.astype(int), SIZE - 2)
    f = v-base
    order = np.argsort(-f, axis=1)
    sorted_f = np.take_along_axis(f, order, axis=1)
    strides = np.array([1, SIZE, SIZE*SIZE])
    offsets = np.cumsum(strides[order],axis=1)
    idx = np.column_stack((np.zeros(len(v),int),offsets)) + (base@strides)[:,None]
    weights = -np.diff(sorted_f,prepend=1,append=0,axis=1)
    return (data[idx]*weights[:,:,None]).sum(axis=1)


def decode(data, hdr):
    if not hdr:
        return data**2.4
    p = data**(32/2523)
    return 10000*(np.maximum(p-3424/4096,0)/(2413/128-2392/128*p))**(16384/2610)


def require(ok, message):
    if not ok:
        raise ValueError(message)


def verify_publish(directory, stocks):
    """Check a regular (non-single-file) publish, including embedded resources."""
    notices = "THIRD_PARTY_NOTICES.txt"
    require((directory/notices).read_bytes() == (HERE.parents[1]/notices).read_bytes(), notices)
    legacy = list((PACK.parent/"Luts").glob("*.cube"))
    require(len(legacy) == 6, "expected the six local Resolve fixtures")
    restricted = {digest(p.read_bytes()) for p in legacy}
    hash_text = [value.encode() for sha in restricted for value in (sha, sha.upper())]
    for path in directory.rglob("*"):
        if not path.is_file():
            continue
        data = path.read_bytes()
        require(path.suffix.lower() != ".cube", f"loose cube in publish: {path}")
        require(digest(data) not in restricted and b"# Resolve Film Look LUT" not in data and
                not any(value in data for value in hash_text),
                f"restricted cube in publish: {path}")
    core = (directory/"OpenRevelare.Core.dll").read_bytes()
    names = ["pack.json"] + [s[k]["file"] for s in stocks for k in ("sdr","hdr")]
    # CLR embedded resources are prefixed by their 32-bit little-endian length.
    for name in names:
        payload = (PACK/name).read_bytes()
        require(("OpenRevelare.PrintStocks."+name).encode() + b"\0" in core and
                struct.pack("<I",len(payload)) + payload in core, f"missing or changed resource: {name}")
    print(directory, "verified notices, manifest and", len(names)-1, "cubes, no Resolve fixtures")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--spectral",action="store_true")
    parser.add_argument("--publish", type=Path, nargs="+", default=[], metavar="DIR")
    args = parser.parse_args()
    catalog = json.loads((PACK/"pack.json").read_bytes())
    require(catalog.pop("manifestSha256") == json_hash(catalog), "manifest changed")
    require(catalog["environmentSha256"] == digest((HERE/"requirements-win-py312.txt").read_bytes().replace(b"\r\n",b"\n")), "environment changed")
    recipes = [json.loads(p.read_bytes()) for p in (HERE/"recipes").glob("*.json")]
    require({s["recipeSha256"] for s in catalog["stocks"]} == {json_hash(r) for r in recipes}, "recipe revision")
    require(catalog["source"] == LOCK and len(catalog["stocks"]) == 8, "pack provenance")
    require(catalog["generatorSha256"] == digest((HERE/"generate.py").read_bytes().replace(b"\r\n",b"\n")), "generator changed")
    require(catalog["revision"] == 1 and catalog["probeCodes"] == PROBES.tolist(), "pack revision or probe set")
    require(catalog["input"] == dict(encoding="cineon_print_density_full", normalization="G/1023",
            domainMin=[0]*3, domainMax=[1]*3, channelOrder="RGB red fastest",
            interpolation="tetrahedral", size=SIZE), "input contract")
    require({p.name for p in PACK.glob("*.cube")} ==
            {s["id"]+"."+key+".cube" for s in recipes for key in ("sdr","hdr")}, "unexpected cube set")
    if args.spectral:
        checkout(SOURCE, True)
        source = SOURCE / "src/spectral_film_lut"
        for name, expected in catalog["sourceSha256"].items():
            require(digest((source/name).read_bytes().replace(b"\r\n", b"\n")) == expected, name)
    codes = np.repeat(np.array([0,95,445,470,685,1023])[:,None],3,axis=1)
    q = np.random.default_rng(2383).random((100000,3))
    for stock in catalog["stocks"]:
        recipe = next(r for r in recipes if r["id"] == stock["id"])
        require(all(stock[k] == v for k, v in recipe.items()), "stock recipe")
        project = projection(recipe)[0] if args.spectral else None
        for key in ("sdr","hdr"):
            member = stock[key]
            hdr = key == "hdr"
            contract = {k:v for k,v in member.items()
                        if k not in ("golden","probes","sha256","latticeSha256","contractSha256")}
            require(json_hash(contract) == member["contractSha256"], "member contract digest")
            require(member["id"] == stock["id"]+"."+key and member["file"] == member["id"]+".cube",
                    "member identity")
            require(member["output"] == ("Rec2020Pq" if hdr else "Rec709") and
                    member["peakNits"] == (1000 if hdr else 100) and
                    member["nitsPerUnit"] == (203 if hdr else 100) and
                    member["range"] == "full" and member["white"] == "D65", "output contract")
            path = PACK/member["file"]
            require(member["partner"] == stock["sdr" if hdr else "hdr"]["id"],"partner")
            require(digest(path.read_bytes()) == member["sha256"], str(path))
            data = np.loadtxt(path,skiprows=6)
            require(data.shape == (SIZE**3,3) and lattice(data) == member["latticeSha256"], "lattice")
            require(np.all((data>=0)&(data<=1)), "signal range")
            wedge = decode(data[::SIZE*SIZE+SIZE+1],hdr) @ matrix(hdr)[1]
            require(np.all(np.diff(wedge)>=-1e-6),"non-monotone neutral luminance")
            if hdr:
                require(wedge[-1]>wedge[-2]>203 and decode(data,hdr).max()<=1000.001, "HDR headroom")
            error = np.abs(tetrahedral(data,codes/1023)-member["golden"]).max()
            probe_error = np.abs(tetrahedral(data,PROBES/1023)-member["probes"]).max()
            require(probe_error < .015, f"tetrahedral order or domain error {probe_error}")
            require(error < .01, f"neutral interpolation error {error}")
            print(member["id"], "wedge peak", round(wedge[-1],4), "max reference code error",round(error,6))
            if project is not None:
                reference = encode(project(q*1023, hdr), hdr)
                sample = tetrahedral(data,q)
                import colour
                colour.utilities.set_default_float_dtype(np.float64)
                def perceptual(rgb):
                    linear = decode(rgb,hdr)
                    if hdr:
                        ictcp = colour.RGB_to_ICtCp(linear)
                        return ictcp * [720,360,720]
                    return colour.XYZ_to_Lab(linear @ matrix(False).T)
                a,b = perceptual(reference),perceptual(sample)
                diff = np.linalg.norm(a-b,axis=1) if hdr else colour.delta_E(a,b)
                p95, peak = np.percentile(diff,[95,100])
                require(p95 <= (2 if hdr else 1) and peak <= (6 if hdr else 3), f"off-grid errors {p95}, {peak}")
                print("  dEITP" if hdr else "  dE00", "p95/max", np.percentile(diff,[95,100]))
    for directory in args.publish:
        verify_publish(directory, catalog["stocks"])


if __name__ == "__main__":
    main()
