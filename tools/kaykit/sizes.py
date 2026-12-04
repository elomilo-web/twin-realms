"""Prints the size (x, y, z in metres, y up) of glTF/GLB models, to pick scales when swapping one model for another.
    uv run python tools/kaykit/sizes.py assets/models/env/kk_forest/Tree_1_A_Color1.gltf assets/models/kit/nature/tree_oak_a.glb ...
Positions only (node transforms applied, skins ignored)."""
import json, struct, sys
from pathlib import Path
import numpy as np


def load(p: Path):
    if p.suffix == ".glb":
        b = p.read_bytes(); n = struct.unpack_from("<I", b, 12)[0]
        j = json.loads(b[20:20 + n]); bin_ = b[20 + n + 8:]
        bufs = [bin_]
    else:
        j = json.loads(p.read_text(encoding="utf-8")); bufs = []
    return j, bufs


def mat(n):
    if "matrix" in n: return np.array(n["matrix"]).reshape(4, 4).T
    t = np.array(n.get("translation", [0, 0, 0])); s = np.array(n.get("scale", [1, 1, 1])); x, y, z, w = n.get("rotation", [0, 0, 0, 1])
    r = np.array([[1-2*(y*y+z*z), 2*(x*y-z*w), 2*(x*z+y*w)], [2*(x*y+z*w), 1-2*(x*x+z*z), 2*(y*z-x*w)], [2*(x*z-y*w), 2*(y*z+x*w), 1-2*(x*x+y*y)]])
    m = np.eye(4); m[:3, :3] = r * s; m[:3, 3] = t; return m


def bounds(p: Path):
    j, bufs = load(p); lo = np.full(3, 1e9); hi = -lo
    def walk(i, M):
        nonlocal lo, hi
        n = j["nodes"][i]; M = M @ mat(n)
        if "mesh" in n and "skin" not in n:
            for pr in j["meshes"][n["mesh"]]["primitives"]:
                a = j["accessors"][pr["attributes"]["POSITION"]]
                c = np.array([[x, y, z] for x in (a["min"][0], a["max"][0]) for y in (a["min"][1], a["max"][1]) for z in (a["min"][2], a["max"][2])])
                w = (M @ np.c_[c, np.ones(8)].T).T[:, :3]; lo = np.minimum(lo, w.min(0)); hi = np.maximum(hi, w.max(0))
        for c in n.get("children", []): walk(c, M)
    for r in j["scenes"][j.get("scene", 0)]["nodes"]: walk(r, np.eye(4))
    return hi - lo, lo


for a in sys.argv[1:]:
    for p in sorted(Path().glob(a)) if any(ch in a for ch in "*?[") else [Path(a)]:
        s, lo = bounds(p)
        print(f"{p.stem:40s} {s[0]:6.2f} {s[1]:6.2f} {s[2]:6.2f}   minY {lo[1]:6.2f}")
