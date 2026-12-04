"""Writes data/env.json "remap": every old model name the game still uses -> its KayKit replacement, with the scale that keeps the old
size (Kit.Get applies it, so the code and other data files keep their old names and placement scales).
    uv run --with numpy python tools/kaykit/remap.py
fit: "h" = match height, "w" = match the larger footprint side, "1" = no scale (built to the same size)."""
import json, re, subprocess, sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(Path(__file__).parent))
from sizes import bounds  # noqa: E402

KIT = "assets/models/kit/{}.glb"; ENV = "assets/models/env/{}.gltf"
FS = {"kk_dungeon": 0.6, "kk_resource": 0.6}
# old name -> (new name, fit)
PAIRS = {
    # Twin Realms kit (village, castle, dungeon sites, graveyard, nature)
    **{f"kit/village/{n}": (f"kk_made/{m}", "w") for n, m in [("house_cottage", "house_cottage"), ("house_hut", "house_hut"), ("house_town_blue", "house_town_b"),
                                                            ("house_town_teal", "house_town"), ("house_shop", "house_shop"), ("house_inn_lit", "house_inn")]},
    **{f"kit/village/{n}": (f"kk_made/{n}", "h") for n in ["signpost", "street_lamp", "well", "waystone", "windmill", "market_stall_red", "market_stall_blue"]},
    "kit/village/fence": ("kk_made/fence", "w"), "kit/village/bench": ("kk_made/bench", "w"),
    "kit/village/barrel": ("kk_dungeon/barrel_large", "h"), "kit/village/crate": ("kk_dungeon/box_large", "h"),
    **{f"kit/castle/{n}": (f"kk_made/{n}", "1") for n in ["castle_wall", "castle_wall_low", "castle_stairs"]},
    **{f"kit/castle/{n}": (f"kk_made/{n}", "h") for n in ["castle_tower", "castle_tower_tall", "castle_tower_open", "castle_keep", "castle_gatehouse", "banner_red", "banner_blue"]},
    **{f"kit/dungeon/{n}": (f"kk_made/{n}", "h") for n in ["altar", "brazier", "brazier_blue", "portal_ring", "portal_ring_violet", "rune_obelisk", "rune_obelisk_violet"]},
    "kit/dungeon/chest_wood": ("kk_dungeon/chest", "w"), "kit/dungeon/chest_rare": ("kk_dungeon/chest_gold", "w"), "kit/dungeon/chest_epic": ("kk_dungeon/chest_gold", "w"),
    "kit/graveyard/grave": ("kk_made/grave", "w"), "kit/graveyard/debris": ("kk_made/debris", "w"),
    **{f"kit/nature/{n}": (f"kk_made/{n}", "h") for n in ["crystal_cyan", "crystal_violet", "crystal_gold", "mushroom_glow", "mushroom_red", "stump"]},
    "kit/nature/cliff_spires": ("kk_forest/Rock_3_O_Color1", "h"), "kit/nature/rock_tall": ("kk_forest/Rock_3_J_Color1", "h"),
    "kit/nature/rock_a": ("kk_forest/Rock_1_E_Color1", "w"), "kit/nature/rock_b": ("kk_forest/Rock_2_D_Color1", "w"), "kit/nature/boulder": ("kk_forest/Rock_1_J_Color1", "w"),
    "kit/nature/log": ("kk_resource/Wood_Log_A", "w"), "kit/nature/reeds": ("kk_forest/Grass_2_D_Color1", "h"),
    "kit/nature/tree_dead": ("kk_forest/Tree_Bare_1_C_Color1", "h"), "kit/nature/tree_pine_snow": ("kk_forest/Tree_4_C_Color1", "h"),
    "kit/nature/tree_pine_a": ("kk_forest/Tree_4_B_Color1", "h"), "kit/nature/tree_pine_b": ("kk_forest/Tree_4_C_Color1", "h"),
    "kit/nature/tree_round_a": ("kk_forest/Tree_1_C_Color1", "h"), "kit/nature/tree_round_b": ("kk_forest/Tree_1_B_Color1", "h"),
    "kit/nature/tree_autumn": ("kk_forest/Tree_2_D_Color1", "h"), "kit/nature/tree_blossom_pink": ("kk_forest/Tree_3_C_Color1", "h"), "kit/nature/tree_blossom_white": ("kk_forest/Tree_3_B_Color1", "h"),
    "kit/nature/tree_oak_a": ("kk_forest/Tree_1_C_Color1", "h"), "kit/nature/tree_oak_b": ("kk_forest/Tree_2_E_Color1", "h"), "kit/nature/tree_oak_c": ("kk_forest/Tree_1_C_Color1", "h"),
    "kit/nature/tree_fir_a": ("kk_forest/Tree_4_C_Color1", "h"), "kit/nature/tree_fir_b": ("kk_forest/Tree_4_C_Color1", "h"), "kit/nature/tree_fir_c": ("kk_forest/Tree_4_B_Color1", "h"),
    "kit/nature/bush_a": ("kk_forest/Bush_1_F_Color1", "w"), "kit/nature/bush_b": ("kk_forest/Bush_2_E_Color1", "w"), "kit/nature/shrub_small": ("kk_forest/Bush_4_B_Color1", "w"),
    "kit/nature/grass_tall": ("kk_forest/Grass_2_C_Color1", "h"), "kit/nature/grass_tuft": ("kk_forest/Grass_1_C_Color1", "h"),
    # Quaternius env models
    **{f"nature/Rock_Medium_{i}": (m, "w") for i, m in [(1, "kk_forest/Rock_1_J_Color1"), (2, "kk_forest/Rock_2_E_Color1"), (3, "kk_forest/Rock_3_J_Color1")]},
    **{f"nature/Pine_{i}": ("kk_forest/Tree_4_" + "ABCCB"[i - 1] + "_Color1", "h") for i in range(1, 6)},
    **{f"nature/CommonTree_{i}": (["kk_forest/Tree_1_C_Color1", "kk_forest/Tree_2_D_Color1", "kk_forest/Tree_1_B_Color1", "kk_forest/Tree_2_E_Color1", "kk_forest/Tree_3_C_Color1"][i - 1], "h") for i in range(1, 6)},
    "nature/Bush_Common_Flowers": ("kk_forest/Bush_2_E_Color1", "w"), "nature/Mushroom_Common": ("kk_made/mushroom_red", "h"),
    "props/Crate_Wooden": ("kk_dungeon/box_large", "h"), "props/Barrel": ("kk_dungeon/barrel_large", "h"), "props/Barrel_Apples": ("kk_made/barrel_apples", "h"),
    "props/Bag": ("kk_made/bag", "h"), "props/FarmCrate_Apple": ("kk_made/fruit_crate", "w"), "props/Stall_Cart_Empty": ("kk_made/stall", "w"),
    "props/Lantern_Wall": ("kk_made/lantern_wall", "h"), "village/Prop_Wagon": ("kk_made/wagon", "w"),
}


def size(name):
    if name.startswith("kit/"): p = ROOT / KIT.format(name[4:])
    else: p = ROOT / ENV.format(name)
    if not p.exists(): return None
    s, _ = bounds(p)
    return s * FS.get(name.split("/")[0], 1.0)


out = {"_help": "Old model name -> [KayKit model, scale] (tools/kaykit/remap.py writes this; Kit.Get loads the new model in place of the old one at that scale). Delete an entry to get the old model back."}
for old, (new, fit) in PAIRS.items():
    a, b = size(old), size(new)
    if b is None: print("MISSING new", new); continue
    if a is None or fit == "1": s = 1.0
    elif fit == "h": s = a[1] / b[1]
    else: s = max(a[0], a[2]) / max(b[0], b[2])
    out[old] = [new, round(float(s), 3)]
env = ROOT / "data/env.json"
txt = env.read_text(encoding="utf-8")
block = json.dumps(out, separators=(", ", ": "))
block = "{\n    " + ",\n    ".join(f'"{k}": {json.dumps(v)}' for k, v in out.items()) + "\n  }"
if '"remap":' in txt:
    txt = re.sub(r'"remap": \{.*?\n  \}', '"remap": ' + block.replace("\\", "\\\\"), txt, flags=re.S)
else:
    txt = txt.replace('  "materials": {', '  "remap": ' + block + ',\n  "materials": {', 1)
env.write_text(txt, encoding="utf-8")
json.loads(txt)
print(len(out) - 1, "entries written")
