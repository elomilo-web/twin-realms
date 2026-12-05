"""Brings the KayKit packs (CC0, Kay Lousberg) into Twin Realms with a colour grade (grade.json; bright chibi toy look since 2026-12-04).

    uv run --with pillow python tools/kaykit/kaykit.py          # copy models + regrade atlases
    uv run --with pillow python tools/kaykit/kaykit.py --grade  # only regrade the atlases (after editing grade.json)

For each pack in grade.json: every glTF (+ .bin) under <pack>/Assets/gltf is copied to assets/models/env/<dst>/ (flat), and the pack's
palette atlas PNG is written there graded (saturation, value, contrast, tint from grade.json). Originals stay in the source folder; the graded copy is
the only one in the game. Kit.Get("kk_forest/Tree_1_A_Color1") loads one.
Adventurers characters (Characters/gltf/*.glb + their atlases) go to assets/models/kaykit_char/ with the same grade.
"""
import json, shutil, sys
from pathlib import Path
from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
CFG = json.loads((Path(__file__).parent / "grade.json").read_text())
SRC = (ROOT / CFG["source"]).resolve()
ENV = ROOT / "assets/models/env"
CHAR = ROOT / "assets/models/kaykit_char"


def hexrgb(h):
    return tuple(int(h[i:i + 2], 16) / 255 for i in (0, 2, 4))


def grade(src: Path, dst: Path, p: dict):
    im = Image.open(src).convert("RGBA")
    sat, val, con = p["saturation"], p["value"], p["contrast"]
    tr, tg, tb = hexrgb(p["tint"]); mix = p["tintMix"]
    px = im.load()
    for y in range(im.height):
        for x in range(im.width):
            r, g, b, a = px[x, y]
            r, g, b = r / 255, g / 255, b / 255
            l = 0.299 * r + 0.587 * g + 0.114 * b
            r, g, b = (l + (c - l) * sat for c in (r, g, b))
            r, g, b = ((c - 0.5) * con + 0.5 for c in (r, g, b))
            r, g, b = (c * val for c in (r, g, b))
            k = l * 1.6  # tint carries the pixel's brightness so darks stay dark
            r, g, b = r * (1 - mix) + tr * k * mix, g * (1 - mix) + tg * k * mix, b * (1 - mix) + tb * k * mix
            px[x, y] = tuple(max(0, min(255, round(c * 255))) for c in (r, g, b)) + (a,)
    dst.parent.mkdir(parents=True, exist_ok=True)
    im.save(dst)


def pack_dir(name):
    d = SRC / name
    inner = d / name
    return inner if inner.is_dir() else d


def main():
    only_grade = "--grade" in sys.argv
    for key, pk in CFG["packs"].items():
        p = {**CFG["default"], **pk}
        base = pack_dir(pk["src"])
        gl = base / "Assets/gltf"
        out = ENV / pk["dst"]
        out.mkdir(parents=True, exist_ok=True)
        n = 0
        if not only_grade:
            for f in gl.rglob("*.gltf"):
                shutil.copy2(f, out / f.name)
                b = f.with_suffix(".bin")
                if b.exists(): shutil.copy2(b, out / b.name)
                n += 1
        for png in gl.rglob("*.png"):
            grade(png, out / png.name, p)
        print(f"{key}: {n} models -> {out.relative_to(ROOT)}")
        if key == "dungeon":   # models made in Blender (tools/kaykit/kk_made.py) use the dungeon palette: keep their copy in step
            made = ENV / "kk_made"
            if made.is_dir():
                for png in out.glob("dungeon_texture.png"): shutil.copy2(png, made / png.name)
        if key == "adv":
            ch = base / "Characters/gltf"
            CHAR.mkdir(parents=True, exist_ok=True)
            if not only_grade:
                for f in ch.glob("*.glb"): shutil.copy2(f, CHAR / f.name)
                an = base / "Animations/gltf/Rig_Medium"
                for f in an.glob("*.glb"): shutil.copy2(f, CHAR / f.name)
            for png in ch.glob("*.png"): grade(png, CHAR / png.name, p)
            print(f"  characters -> {CHAR.relative_to(ROOT)}")
            # the re-bound heroes (assets/models/char/KK_*.glb, tools/kaykit/kk_chars.py) embed the atlas; Godot extracted it next to the
            # glb as KK_<Name>_<atlas>.png and only rewrites that file when the glb's own image changes, so the regrade goes there too
            kk = ROOT / "assets/models/char"
            for png in ch.glob("*.png"):
                for f in kk.glob("KK_*_" + png.name): shutil.copy2(CHAR / png.name, f); print("  ->", f.relative_to(ROOT))
    # the chibi monsters (tools/kaykit/kk_creatures.py) embed kk_bright_palette.png; Godot extracted a copy next to every glb
    # (<model>_kk_bright_palette.png) and only rewrites it when the glb's own image changes, so the grade goes to all of them
    cr = CFG.get("creatures")
    if cr:
        p = {**CFG["default"], **cr}
        src = pack_dir(cr["src"]) / cr["file"]
        out = ROOT / "assets/models/creatures_kk"
        if src.exists() and out.is_dir():
            grade(src, out / "kk_bright_palette.png", p); n = 0
            for f in out.glob("*_kk_bright_palette.png"): shutil.copy2(out / "kk_bright_palette.png", f); n += 1
            print(f"creatures: palette + {n} extracted copies -> {out.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
