"""Twin Realms equippable chibi gear (2026-12-05): hundreds of armour pieces for the plain base hero (kk_heroes.py build_base).

Run inside Blender after kk_heroes.py:
    exec(open(r"C:/Users/traec/Documents/GitHub/twin-realms/tools/kaykit/kk_heroes.py", encoding="utf-8-sig").read())
    exec(open(r"C:/Users/traec/Documents/GitHub/twin-realms/tools/kaykit/kc_gear.py", encoding="utf-8-sig").read())
    gallery("armor")              # every armour variant on base bodies in rows (look at them)
    export_gear()                 # every piece -> assets/models/char/gear/<slot>/<id>.glb + data/kc_gear.json

Slots and item-name words (data/items.json itemNames, data/classes.json starting gear, data/uniques.json):
  armor: Cuirass, Plate, Hauberk / Chainmail, Brigandine, Robe / Vestments, Surcoat / Tabard, Longcoat / Coat, Jerkin / Leather (+ the class
         sets: Monk's Robe, Lamellar, Chrono, Hide, Minstrel)
  head:  Hood, Cap / Coif / Skullcap, Helm, Greathelm, Circlet, Crown, Mage Hat / Hat (+ Kabuto, Feathered Cap)
  hands: Wraps, Gloves, Bracers, Gauntlets, Vambraces
  feet:  Treads / Sandals, Boots, Greaves, Sabatons
  cape:  Cloak, Cape, Mantle, Shroud, Drape
Every family makes several variants (seeded shapes + colours); an item shows one of its family's variants, picked by its name (AvatarKay).
Each piece is skinned to the same skeleton as KC_Base.glb and sits just outside the plain body, so any mix of pieces fits.
"""
import bpy, os, json, random, math
from mathutils import Vector, Matrix

GEAR_OUT = os.path.join(REPO, "assets", "models", "char", "gear")
GEAR_JSON = os.path.join(REPO, "data", "kc_gear.json")

# ---------------------------------------------------------------- skirt skinning (audit pass 1)
# kk_heroes.weight blends the two nearest of a part's bones; a skirt / tasset / hem across both thighs then flips between the thighs at the
# middle and twists across the legs when one steps (kc_audit pose_action). Here a part tagged with both thighs hangs from the pelvis and
# follows its own side's thigh only a little, more towards the hem. Other parts keep the old weighting.
_weight_blend = globals().get("_weight_blend") or weight   # stays the kk_heroes one when this file is run again


def _skirt_weight(o):
    bones = list(o.get("bones", []))
    for b in bones: o.vertex_groups.new(name=b)
    upper = [b for b in bones if b.startswith("spine")]
    mw = o.matrix_world
    for v in o.data.vertices:
        p = mw @ v.co
        th = "thigh_l" if p.x > 0 else "thigh_r"
        t = max(0.0, min(1.0, (.6 - p.z) / .42))
        side = max(0.0, min(1.0, abs(p.x) / .2))
        k = .6 * t * t * side
        if upper and p.z > .62:   # tabards: the top follows the chest
            u = min(1.0, (p.z - .62) / .25); ub = min(upper, key=lambda b: _seg_dist(p, *J[b]))
            o.vertex_groups[ub].add([v.index], u, "REPLACE"); o.vertex_groups["pelvis"].add([v.index], 1 - u, "REPLACE"); continue
        o.vertex_groups["pelvis"].add([v.index], 1 - k, "REPLACE")
        if k > 0: o.vertex_groups[th].add([v.index], k, "REPLACE")


def weight(o):
    bones = set(o.get("bones", []))
    if {"thigh_l", "thigh_r", "pelvis"} <= bones: return _skirt_weight(o)
    return _weight_blend(o)


# ---------------------------------------------------------------- palettes
CLOTH = ["c8343a", "34489a", "3e8a3a", "6a44b0", "d8a030", "2a7a9a", "8a2a5a", "e8e0d0", "5a4436", "2e2a38", "b05a2a", "4a6a8a", "7a8a42",
         "a83a6a", "3a5ad0", "f08a2a", "1e5a4a", "8a6a9a"]
LEATHER = ["a0663a", "8a5a34", "6e4a2e", "5e3c26", "b07a48", "4a3222"]
METALS = {"iron": ("9aa0a8", .45, .5), "steel": ("c4ccd6", .35, .55), "dark": ("5c6470", .4, .5), "bronze": ("c88a48", .35, .6),
          "gold": ("f2b840", .3, .7), "silver": ("e4e8f0", .25, .6), "rust": ("a8704e", .7, .3), "blue": ("6a8ad0", .35, .55)}
TRIM = ["f2b840", "e4e8f0", "c88a48", "5ee0e0", "e04aa0", "f4efe0", "26222a"]
GEMS = ["e04040", "40a0f0", "40d070", "b060f0", "f0c040", "f0f0ff"]


def gm(hexc, rough=.65, metal=0.0, emit=0.0):
    return mat("G_" + hexc + ("m" if metal else "") + ("e" if emit else ""), hexc, rough, metal, emit)


def metal(name):
    h, r, m = METALS[name]
    return gm(h, r, m)


class Pal:
    """One variant's colours."""
    def __init__(self, rng, metals=("iron", "steel", "dark", "bronze", "silver", "gold", "blue", "rust")):
        self.cloth = gm(rng.choice(CLOTH)); self.cloth2 = gm(rng.choice(CLOTH))
        self.leather = gm(rng.choice(LEATHER), .7); self.dleather = gm(rng.choice(LEATHER[3:]), .7)
        self.metal_name = rng.choice(metals); self.metal = metal(self.metal_name)
        self.trim = gm(rng.choice(TRIM), .35, .5 if rng.random() < .6 else 0)
        self.gem = gm(rng.choice(GEMS), .2, 0, emit=1.2)
        self.fur = gm(rng.choice(["d2b48a", "7a5a40", "e8e4dc", "5a4a40"]), .9)
        self.dark = gm("26222a", .6)


# ---------------------------------------------------------------- shells that sit just outside the plain body
def shell(m, w=.68, d=.52, top=1.23, bot=.44, taper=(1.06, 1.0), y=0.0):
    return [tag(box("shell", V(0, .01 + y, (top + bot) / 2), (w, d, top - bot), m, bevel=.13, seg=3, taper=taper), *SPINE)]


def sleeves(m, upper=True, fore=True, r=1.0, cuff=None, flare=1.0):
    out = []
    for s in (1, -1):
        sd = "l" if s > 0 else "r"
        if upper:
            out.append(tag(ball("sh", V(s * .25, 0, 1.1), .155 * r, m), f"upperarm_{sd}"))
            out.append(tag(tube("su", V(s * .24, 0, 1.105), V(s * .47, 0, 1.105), .126 * r, .118 * r, m), f"upperarm_{sd}"))
        if fore:
            out.append(tag(tube("sf", V(s * .45, 0, 1.105), V(s * .69, 0, 1.105), .117 * r, .11 * r * flare, m), f"lowerarm_{sd}"))
        if cuff:
            out.append(tag(tube("cf", V(s * .62, 0, 1.105), V(s * .7, 0, 1.105), .125 * r * flare, .13 * r * flare, cuff, bevel=.015), f"lowerarm_{sd}"))
    return out


def pants(m, calf=True, knee=None):
    out = []
    for s in (1, -1):
        sd = "l" if s > 0 else "r"
        out.append(tag(tube("pt", V(s * .165, 0, .53), V(s * .168, 0, .29), .14, .128, m), f"thigh_{sd}"))
        if calf: out.append(tag(tube("pc", V(s * .168, 0, .31), V(s * .17, 0, .15), .127, .115, m), f"calf_{sd}"))
        if knee: out.append(tag(ball("kn", V(s * .168, -.08, .3), .085, knee, scale=(1, .7, 1)), f"calf_{sd}", f"thigh_{sd}"))
    out.append(tag(box("hipshell", V(0, .01, .54), (.62, .47, .26), m, bevel=.1, seg=3), "pelvis", "thigh_l", "thigh_r"))
    return out


def rivets(m, n=4, z0=.75, z1=1.08, w=.5):
    out = []
    for i in range(n):
        for j in range(3):
            out.append(tag(ball("rv", V(-w / 2 + w * j / 2, -.272, z0 + (z1 - z0) * i / max(n - 1, 1)), .022, m), "spine_02", "spine_01", "spine_03"))
    return out


def emblem(kind, m, z=.92, y=-.29):
    out = []
    if kind == "cross":
        out += [tag(box("e1", V(0, y, z), (.06, .03, .22), m, bevel=.01), "spine_02"), tag(box("e2", V(0, y, z + .03), (.17, .03, .06), m, bevel=.01), "spine_02")]
    elif kind == "sun":
        out.append(tag(ball("es", V(0, y, z), .07, m, scale=(1, .4, 1)), "spine_02"))
        for i in range(8):
            a = i * math.pi / 4
            out.append(tag(box("ray", V(math.cos(a) * .11, y, z + math.sin(a) * .11), (.025, .025, .05), m, bevel=.005, rot=Q("Y", -a + math.pi / 2)), "spine_02"))
    elif kind == "diamond":
        out.append(tag(box("ed", V(0, y, z), (.14, .03, .14), m, bevel=.01, rot=Q("Y", math.pi / 4)), "spine_02"))
    elif kind == "circle":
        out.append(tag(torus("ec", V(0, y, z), .08, .02, m, rot=Q("X", math.pi / 2)), "spine_02"))
    elif kind == "chevron":
        for sgn in (1, -1): out.append(tag(box("ev", V(sgn * .06, y, z), (.16, .03, .05), m, bevel=.01, rot=Q("Y", sgn * .6)), "spine_02"))
    return out


EMBLEMS = ["cross", "sun", "diamond", "circle", "chevron", None]


# ---------------------------------------------------------------- armour (chest) families: f(rng) -> parts
def a_cuirass(r):
    p = Pal(r); out = shell(p.cloth) + sleeves(p.cloth, fore=r.random() < .6) + pants(p.cloth2 if r.random() < .5 else p.leather)
    out += [chest(p.metal, w=.72, d=.56, top=1.24, bot=.62, taper=(1.0, 1.0) if r.random() < .5 else (1.08, 1.0))]
    out += belt(p.leather, z=.6, w=.7, d=.54, buckle=p.trim)
    if r.random() < .7: out += pauldrons(p.metal, r=r.uniform(.17, .21), flat=r.uniform(.6, .8), trim=p.trim if r.random() < .5 else None)
    if r.random() < .5: out += skirt(p.cloth, top=.6, bot=r.uniform(.28, .36), w=.7, d=.54, flare=1.22)
    e = r.choice(EMBLEMS)
    if e: out += emblem(e, p.trim, y=-.284)
    return out


def a_plate(r):
    p = Pal(r, metals=("steel", "iron", "dark", "silver", "gold", "blue")); m = p.metal
    under = gm(r.choice(["a8b0bc", "3a3446", "5e3c26"]), .5, .4)
    out = shell(m) + sleeves(under, r=1.0) + pants(under, knee=m)
    out += [chest(m, w=.74, d=.58, top=1.25, bot=.6)]
    out += pauldrons(m, r=r.uniform(.22, .26), flat=r.uniform(.6, .8), z=1.2, trim=p.trim, spikes=p.trim if r.random() < .25 else None)
    out += belt(p.dleather, z=.6, w=.72, d=.56, buckle=p.trim)
    for i in range(r.choice([2, 3])):   # tassets
        out.append(tag(box("tasset", V(0, -.02, .5 - i * .07), (.7, .55, .08), m, bevel=.03, taper=(.95, .95)), "pelvis", "thigh_l", "thigh_r"))
    out.append(tag(torus("gorget", V(0, .01, 1.21), .3, .06, m, scale=(1.12, 1.05, 1)), "spine_03"))
    if r.random() < .5: out += emblem(r.choice(["cross", "sun", "diamond"]), p.trim, y=-.294)
    return out


def a_chain(r):
    chain = gm(r.choice(["a8b0bc", "9098a4", "b8c0c8", "8a8a90"]), .45, .55); p = Pal(r)
    out = shell(chain) + sleeves(chain, fore=r.random() < .7) + pants(p.leather if r.random() < .5 else chain)
    out += skirt(chain, top=.62, bot=r.uniform(.24, .32), w=.7, d=.54, flare=1.2)
    out.append(tag(torus("coif", V(0, .01, 1.2), .3, .085, chain, scale=(1.12, 1.05, 1)), "spine_03"))
    out += belt(p.leather, z=.62, w=.72, d=.56, buckle=p.trim)
    # mail rings: a few raised rows
    for z in (.72, .86, 1.0): out.append(tag(box("mrow", V(0, -.258, z), (.6, .02, .025), gm("7a8088", .5, .5), bevel=.008), "spine_02", "spine_01"))
    return out


def a_brigandine(r):
    p = Pal(r); out = shell(p.cloth) + sleeves(p.leather, fore=r.random() < .5) + pants(p.leather)
    out += [chest(p.cloth2, w=.72, d=.56, top=1.22, bot=.6)] + rivets(p.metal, n=r.choice([3, 4, 5]))
    out += belt(p.dleather, z=.6, w=.72, d=.56, buckle=p.metal)
    if r.random() < .6: out += pauldrons(p.leather, r=.18, flat=.65, trim=p.metal)
    out += skirt(p.cloth2, top=.6, bot=.32, w=.7, d=.54, flare=1.2)
    return out


def a_robe(r):
    p = Pal(r); out = shell(p.cloth) + sleeves(p.cloth, cuff=p.trim, flare=r.uniform(1.0, 1.35))
    out += skirt(p.cloth, top=.68, bot=r.uniform(.06, .14), w=.68, d=.52, flare=r.uniform(1.3, 1.45))
    bot = .1
    out.append(tag(tube("hem", V(0, .01, bot), V(0, .01, bot + .06), .52, .5, p.trim, seg=20, bevel=.01), "thigh_l", "thigh_r", "pelvis"))
    out += belt(p.trim if r.random() < .5 else p.cloth2, z=.68, w=.7, d=.54, h=.08)
    k = r.random()
    if k < .35: out += [tag(box("stole", V(s * .13, -.262, .78), (.1, .03, .82), p.cloth2, bevel=.01), "spine_02", "spine_01", "pelvis") for s in (1, -1)]
    elif k < .7: out.append(tag(torus("collar", V(0, .02, 1.21), .3, .075, p.trim), "spine_03"))
    else: out.append(tag(ball("mantle", V(0, .03, 1.17), .36, p.cloth2, scale=(1.25, 1.05, .45)), "spine_03"))
    e = r.choice(EMBLEMS)
    if e: out += emblem(e, p.trim, y=-.264)
    return out


def a_surcoat(r):
    p = Pal(r); chain = gm("a8b0bc", .45, .55)
    out = shell(chain) + sleeves(chain) + pants(p.leather)
    out += tabard(p.cloth, top=1.18, bot=r.uniform(.22, .32), w=r.uniform(.4, .56), trim=p.trim, emblem=r.choice(["cross", "sun", None]), emblem_m=p.trim)
    out += belt(p.dleather, z=.62, w=.72, d=.56, buckle=p.trim)
    if r.random() < .4: out += pauldrons(p.metal, r=.17, flat=.65)
    return out


def a_coat(r):
    p = Pal(r); out = shell(p.cloth, w=.7, d=.54) + sleeves(p.cloth, cuff=p.cloth2, flare=1.15) + pants(p.leather if r.random() < .5 else gm("3a3446"))
    for s in (1, -1):   # long tails front and back
        out.append(tag(box("tail", V(s * .2, .0, r.uniform(.24, .32)), (.26, .56, .36), p.cloth, bevel=.04), "pelvis", f"thigh_{'l' if s > 0 else 'r'}"))
    out.append(tag(box("lapel", V(0, -.272, .96), (.12, .03, .5), p.cloth2, bevel=.01), "spine_02", "spine_03"))
    for z in (.72, .84, .96, 1.08): out.append(tag(ball("btn", V(.09, -.276, z), .025, p.trim), "spine_02", "spine_01"))
    out += belt(p.dleather, z=.62, w=.74, d=.58, buckle=p.trim)
    if r.random() < .5: out.append(tag(torus("collar", V(0, .03, 1.22), .3, .07, p.cloth2, scale=(1.1, 1.05, 1)), "spine_03"))
    return out


def a_jerkin(r):
    p = Pal(r); out = shell(p.cloth) + sleeves(p.cloth, fore=r.random() < .5) + pants(p.leather)
    out += [chest(p.leather, w=.72, d=.56, top=1.18, bot=.62)]
    out += belt(p.dleather, z=.62, w=.72, d=.56, buckle=p.metal)
    k = r.random()
    if k < .5: out += [strap(p.dleather, (.28, -.3, 1.18), (-.28, -.3, .66))]
    else: out += [tag(box("lace", V(0, -.278, .92), (.06, .02, .34), p.dleather, bevel=.005), "spine_02")]
    if r.random() < .5: out += skirt(p.leather, top=.6, bot=.34, w=.7, d=.54, flare=1.2)
    if r.random() < .4: out.append(tag(ball("furc", V(0, .05, 1.18), .3, p.fur, scale=(1.25, 1.0, .5)), "spine_03"))
    return out


# class sets (data/classes.json starting gear and similar names)
def a_monk(r):
    p = Pal(r); gi = gm(r.choice(["f08a2a", "e05a2a", "d8b070", "3a5ad0"]))
    out = shell(gi) + sleeves(gi, fore=False) + pants(gm("d8b070"))
    out.append(tag(box("gi_v", V(0, -.258, 1.0), (.18, .02, .3), gm("f0e8d8"), bevel=.01, taper=(1.6, 1)), "spine_02", "spine_03"))
    out += belt(gm("8a3a1a"), z=.6, w=.72, d=.56, h=.12) + skirt(gm("d8b070"), top=.58, bot=.3, w=.7, d=.54, flare=1.25)
    out += necklace(gm("9a6a3c"), bead_m=gm("9a6a3c"), beads=9, z=1.2, R=.29)
    return out


def a_lamellar(r):
    armor = gm(r.choice(["c23a34", "2a2a40", "3a6a4a", "c88a48"])); lace = gm(r.choice(["f2c04a", "e4e8f0", "5ee0e0"]))
    out = shell(gm("3a3446")) + sleeves(gm("3a3446")) + pants(gm("3a3446"))
    out += [chest(armor, w=.74, d=.58, top=1.22, bot=.62)] + belt(lace, z=.6, w=.74, d=.58, h=.08)
    for i in range(4):
        a = i * math.pi / 2 + math.pi / 4
        out.append(tag(box("kusazuri", V(math.cos(a) * .32, math.sin(a) * .26, .44), (.3, .06, .26), armor, bevel=.02, rot=Q("Z", a + math.pi / 2)), "pelvis", "thigh_l", "thigh_r"))
    for s in (1, -1):
        out.append(tag(box("sode", V(s * .37, 0, 1.08), (.08, .36, .3), armor, bevel=.02, rot=Q("Y", s * .35)), f"upperarm_{'l' if s > 0 else 'r'}"))
    for z in (.75, .9, 1.05): out.append(tag(box("lacing", V(0, -.292, z), (.62, .02, .03), lace, bevel=.005), "spine_02"))
    return out


def a_chrono(r):
    p = Pal(r); robe = gm(r.choice(["3a6ab0", "2a4a7a", "5a3a8a"])); gold = gm("f2d060", .3, .6)
    out = shell(robe) + sleeves(robe, cuff=gold, flare=1.2) + skirt(robe, top=.68, bot=.08, w=.68, d=.52, flare=1.38) + belt(gold, z=.66, w=.7, d=.54, h=.08)
    out += [tag(torus("clock", V(0, -.27, .92), .12, .025, gold, rot=Q("X", math.pi / 2)), "spine_02"),
            tag(ball("clockf", V(0, -.262, .92), .11, gm("ffffff"), scale=(1, .25, 1)), "spine_02")]
    for z in (.3, .5): out.append(tag(tube("ring", V(0, .01, z), V(0, .01, z + .03), .46 + (.5 - z) * .2, .46 + (.5 - z) * .2, gold, seg=20, bevel=0), "thigh_l", "thigh_r", "pelvis"))
    return out


def a_hide(r):
    p = Pal(r); hide = gm(r.choice(["7a8a42", "8a6a4a", "6a5a3a"]))
    out = shell(hide) + sleeves(hide, fore=False) + pants(gm("5a4a2a"))
    out.append(tag(ball("mantle", V(0, .03, 1.17), .37, p.fur, scale=(1.25, 1.05, .45)), "spine_03"))
    out += necklace(p.dleather, bead_m=gm("eee4c8"), beads=7, z=1.06, R=.32) + belt(p.dleather, z=.6, w=.72, d=.56, buckle=gm("eee4c8"))
    out += skirt(p.fur, top=.6, bot=.3, w=.7, d=.54, flare=1.3)
    return out


def a_minstrel(r):
    p = Pal(r); doublet = gm(r.choice(["b03a7a", "3a5ad0", "2a8a5a"])); sleeve = gm(r.choice(["f4d878", "e8e0d0"]))
    out = shell(doublet) + sleeves(sleeve) + pants(gm("5a2a4a"))
    out += [tag(ball("puff", V(s * .3, 0, 1.12), .2, doublet, scale=(1.25, 1.15, 1.05)), f"upperarm_{'l' if s > 0 else 'r'}") for s in (1, -1)]
    for s in (1, -1): out.append(tag(box("tail", V(s * .2, .0, .3), (.26, .56, .36), doublet, bevel=.04), "pelvis", f"thigh_{'l' if s > 0 else 'r'}"))
    out += belt(p.leather, z=.62, w=.72, d=.56, buckle=gm("f2b840", .3, .7))
    out.append(tag(box("lace", V(0, -.258, .92), (.07, .02, .4), sleeve, bevel=.01), "spine_02"))
    return out


# ---------------------------------------------------------------- head families
def h_hood(r):
    p = Pal(r); out = hood(p.cloth, tip=r.random() < .7)
    if r.random() < .3: out.append(tag(box("mask", V(0, -.37, 1.45), (.86, .22, .22), p.cloth2 if r.random() < .5 else p.cloth, bevel=.05), "Head"))
    if r.random() < .3: out.append(tag(torus("hband", V(0, .04, 2.02), .62, .03, p.trim, scale=(1, .96, 1)), "Head"))
    return out


def h_cap(r):
    p = Pal(r); k = r.random()
    if k < .3:   # leather cap
        return [tag(ball("cap", V(0, .03, 1.86), .6, p.leather, scale=(1.0, .95, .72), cut=0.0, seg=22, rings=12), "Head"),
                tag(torus("crim", V(0, .03, 1.87), .58, .04, p.dleather, scale=(1, .95, 1)), "Head")]
    if k < .55:  # bandana
        return [tag(ball("band", V(0, .03, 1.9), .58, p.cloth, scale=(1.0, .95, .66), cut=0.0, seg=22, rings=12), "Head"),
                tag(ball("knot", V(0, .52, 1.88), .08, p.cloth), "Head"), tag(box("ktail", V(.05, .58, 1.76), (.06, .03, .22), p.cloth, bevel=.01, rot=Q("Y", .3)), "Head")]
    if k < .8:   # iron skullcap / coif
        return [tag(ball("skull", V(0, .03, 1.86), .61, p.metal, scale=(1.0, .96, .76), cut=0.0, seg=22, rings=12), "Head"),
                tag(torus("srim", V(0, .03, 1.87), .6, .035, p.metal, scale=(1, .96, 1)), "Head")]
    return [tag(ball("beret", V(-.08, .0, 2.14), .52, p.cloth, scale=(1.1, 1.05, .38)), "Head"),
            tag(poly_extrude("feather", [(0, 0), (.08, .2), (.06, .5), (0, .62), (-.04, .4)], .03, gm(r.choice(["5ad0f0", "f0f0f0", "e04040", "f0c040"])), plane="yz", at=(.32, .1, 2.12), rot=Q("X", -.3)), "Head")]


def h_helm(r):
    p = Pal(r, metals=("steel", "iron", "dark", "bronze", "silver", "rust", "gold")); m = p.metal
    out = [dome(m, z=r.uniform(1.78, 1.84), r=.62, sz=r.uniform(.82, .92), cut=-.15)]
    out.append(tag(torus("hband", V(0, .02, 1.76), .61, .04, p.trim, scale=(1, .95, 1)), "Head"))
    k = r.random()
    if k < .3: out.append(tag(box("nasal", V(0, -.58, 1.72), (.08, .06, .34), m, bevel=.02), "Head"))
    elif k < .55:
        for s in (1, -1): out.append(tag(box("cheek", V(s * .47, -.15, 1.52), (.12, .42, .38), m, bevel=.05), "Head"))
    elif k < .75: out.append(tag(box("visor", V(0, -.5, 1.84), (.96, .16, .06), gm("4a5058", .4, .5), bevel=.04), "Head"))
    top = r.random()
    if top < .25: out.append(tag(ball("plume", V(0, .1, 2.44), .16, p.cloth, scale=(.6, 1.8, 1.0)), "Head"))
    elif top < .45:
        for s in (1, -1): out += horn(gm("eee4c8", .5), [V(s * .5, 0, 1.98), V(s * .78, -.05, 2.08), V(s * .9, -.1, 2.35), V(s * .86, -.14, 2.55)], .12)
    elif top < .6: out.append(tag(box("crest", V(0, .05, 2.4), (.08, .8, .3), p.cloth, bevel=.04, taper=(1, .8)), "Head"))
    elif top < .72:
        for s in (1, -1):
            out.append(tag(poly_extrude("wing", [(0, 0), (.28, .18), (.42, .42), (.2, .3), (.06, .2)], .05, gm("f4f4f4"), plane="xz",
                                        at=(s * .56, .1, 1.95), rot=(Q("Z", math.pi) if s < 0 else None)), "Head"))
    elif top < .82: out.append(tag(cone("spike", V(0, .02, 2.3), V(0, .02, 2.62), .09, m), "Head"))
    return out


def h_greathelm(r):
    p = Pal(r, metals=("steel", "iron", "dark", "silver", "gold", "blue")); m = p.metal
    out = [tag(box("bucket", V(0, .02, 1.78), (1.12, 1.02, 1.0), m, bevel=.3, seg=4), "Head")]
    out.append(tag(box("slit", V(0, -.5, 1.74), (.7, .06, .07), gm("1a1a20"), bevel=.02), "Head"))
    if r.random() < .6: out.append(tag(box("vert", V(0, -.52, 1.55), (.06, .05, .3), p.trim, bevel=.01), "Head"))
    if r.random() < .5:
        for z in (1.55, 1.48, 1.41): out.append(tag(box("breath", V(.22, -.52, z), (.12, .04, .025), gm("1a1a20"), bevel=.005), "Head"))
    out.append(tag(box("gband", V(0, .02, 1.96), (1.15, 1.05, .07), p.trim, bevel=.3, seg=3), "Head"))
    top = r.random()
    if top < .3:
        for s in (1, -1): out += horn(gm("eee4c8", .5), [V(s * .52, 0, 2.0), V(s * .8, -.05, 2.15), V(s * .88, -.1, 2.45)], .11)
    elif top < .55: out.append(tag(ball("plume", V(0, .15, 2.4), .18, p.cloth, scale=(.6, 2.0, 1.1)), "Head"))
    elif top < .7: out.append(tag(poly_extrude("crown", [(-.4, 0), (-.3, .2), (-.15, .05), (0, .25), (.15, .05), (.3, .2), (.4, 0)], .06, gm("f2b840", .3, .7), plane="xz", at=(0, -.44, 2.18)), "Head"))
    return out


def h_circlet(r):
    p = Pal(r, metals=("gold", "silver", "bronze")); out = [tag(torus("circ", V(0, 0, 1.95), .53, .035, p.metal, scale=(1, .9, 1)), "Head")]
    out.append(tag(ball("gem", V(0, -.48, 1.95), .06, p.gem, scale=(1, .6, 1.3)), "Head"))
    if r.random() < .5:
        for s in (1, -1): out.append(tag(poly_extrude("cwing", [(0, 0), (.16, .08), (.22, .2), (.08, .1)], .03, p.metal, plane="xz", at=(s * .5, -.1, 1.95), rot=(Q("Z", math.pi) if s < 0 else None)), "Head"))
    return out


def h_crown(r):
    p = Pal(r, metals=("gold", "silver")); m = p.metal
    out = [tag(tube("crown", V(0, .02, 2.1), V(0, .02, 2.26), .5, .52, m, seg=20, bevel=.01), "Head")]
    n = r.choice([5, 6, 8])
    for i in range(n):
        a = 2 * math.pi * i / n
        base = V(math.sin(a) * .5, .02 - math.cos(a) * .48, 2.24)
        ph = r.uniform(.14, .22)
        out.append(tag(cone("pt", base, base + V(0, 0, ph), .07, m, seg=6), "Head"))
        out.append(tag(ball("ptb", base + V(0, 0, ph), .035, p.gem), "Head"))
    out.append(tag(ball("cgem", V(0, -.52, 2.17), .055, p.gem, scale=(1, .6, 1)), "Head"))
    return out


def h_magehat(r):
    p = Pal(r); tip = (r.uniform(-.1, .1), r.uniform(.1, .45), r.uniform(2.8, 3.1))
    out = wizard_hat(p.cloth, band=p.trim, tip=tip)
    if r.random() < .5: out.append(tag(ball("star", V(.2, -.35, 2.42), .05, p.trim, scale=(1, .4, 1)), "Head"))
    return out


def h_kabuto(r):
    armor = gm(r.choice(["c23a34", "2a2a40", "3a6a4a"])); lace = gm(r.choice(["f2c04a", "e4e8f0"]))
    return [dome(armor, z=1.86, r=.6, sz=.75, cut=-.05),
            tag(box("shikoro", V(0, .16, 1.7), (1.3, 1.0, .18), armor, bevel=.05, taper=(.82, .82)), "Head"),
            tag(box("shikoro2", V(0, .2, 1.54), (1.36, 1.0, .16), armor, bevel=.05, taper=(.9, .9)), "Head"),
            tag(poly_extrude("crest", [(-.5, .3), (-.3, .05), (0, 0), (.3, .05), (.5, .3), (.25, .12), (0, .08), (-.25, .12)], .04, lace, plane="xz", at=(0, -.52, 2.02)), "Head")]


# ---------------------------------------------------------------- hands
def gl(m, rr=1.0, cuff=None, cuffm=None):
    out = []
    for s in (1, -1):
        sd = "l" if s > 0 else "r"
        out.append(tag(ball("glove", V(s * .795, -.005, 1.105), .118 * rr, m, scale=(1.05, .92, 1.05)), f"hand_{sd}"))
        out.append(tag(ball("gthumb", V(s * .755, -.095, 1.125), .052 * rr, m, scale=(1.2, 1, 1)), f"hand_{sd}"))
        if cuff: out.append(tag(tube("gcuff", V(s * cuff[0], 0, 1.105), V(s * cuff[1], 0, 1.105), cuff[2], cuff[3], cuffm or m, bevel=.02), f"lowerarm_{sd}"))
    return out


def g_wraps(r):
    w = gm(r.choice(["e8dcc0", "c8b898", "f0f0f0", "b8a890"]))
    out = gl(w, rr=.97)
    for s in (1, -1):
        for x in (.6, .66): out.append(tag(tube("wr", V(s * x, 0, 1.105), V(s * (x + .04), 0, 1.105), .118, .116, w, bevel=.01), f"lowerarm_{'l' if s > 0 else 'r'}"))
    return out


def g_gloves(r):
    p = Pal(r); return gl(p.leather, cuff=(.66, .73, .118, .13), cuffm=p.dleather if r.random() < .5 else p.leather)


def g_bracers(r):
    p = Pal(r); out = gl(p.leather)
    for s in (1, -1):
        out.append(tag(tube("br", V(s * .52, 0, 1.105), V(s * .7, 0, 1.105), .125, .12, p.dleather if r.random() < .5 else gm(r.choice(["eee4c8", "c23a34"])), bevel=.02), f"lowerarm_{'l' if s > 0 else 'r'}"))
        if r.random() < .5: out.append(tag(box("stud", V(s * .61, -.12, 1.105), (.05, .03, .05), p.metal, bevel=.01), f"lowerarm_{'l' if s > 0 else 'r'}"))
    return out


def g_gauntlets(r):
    p = Pal(r, metals=("steel", "iron", "dark", "silver", "gold", "bronze")); out = gl(p.metal, rr=1.04, cuff=(.6, .72, .12, .15))
    for s in (1, -1):
        for i in range(3): out.append(tag(box("knuck", V(s * (.8 + i * .0), -.11, 1.06 + i * .045), (.08, .03, .03), p.metal, bevel=.01), f"hand_{'l' if s > 0 else 'r'}"))
    return out


def g_vambraces(r):
    p = Pal(r, metals=("steel", "iron", "dark", "silver", "bronze")); out = gl(p.leather)
    for s in (1, -1):
        out.append(tag(tube("vb", V(s * .48, 0, 1.105), V(s * .7, 0, 1.105), .125, .122, p.metal, bevel=.02), f"lowerarm_{'l' if s > 0 else 'r'}"))
        out.append(tag(tube("vbt", V(s * .48, 0, 1.105), V(s * .51, 0, 1.105), .13, .13, p.trim, bevel=.008), f"lowerarm_{'l' if s > 0 else 'r'}"))
    return out


# ---------------------------------------------------------------- feet
def boot(m, s, h=.2, toe=None, sole=None, w=1.0):
    sd = "l" if s > 0 else "r"
    out = [tag(box("boot", V(s * .17, -.05, .09), (.24 * w, .35, .2), m, bevel=.07, seg=3), f"foot_{sd}", f"ball_{sd}")]
    if h > .2: out.append(tag(tube("shaft", V(s * .17, 0, .14), V(s * .17, 0, h), .13, .135, m, bevel=.02), f"calf_{sd}"))
    out.append(tag(box("sole", V(s * .17, -.05, .02), (.25 * w, .36, .04), sole or gm("3a2a22", .8), bevel=.015), f"foot_{sd}", f"ball_{sd}"))
    if toe: out.append(tag(cone("toe", V(s * .17, -.2, .07), V(s * .17, -.32, .06), .08, toe, seg=8), f"ball_{sd}"))
    return out


def f_treads(r):
    p = Pal(r); m = gm(r.choice(["b07a48", "d8b878", "8a6a4e", "c8a070"]))
    out = []
    for s in (1, -1):
        sd = "l" if s > 0 else "r"
        out.append(tag(box("shoe", V(s * .17, -.045, .06), (.21, .31, .12), m, bevel=.05, seg=3), f"foot_{sd}", f"ball_{sd}"))
        out.append(tag(box("sole", V(s * .17, -.045, .015), (.22, .32, .03), gm("5e3c26"), bevel=.01), f"foot_{sd}", f"ball_{sd}"))
        if r.random() < .5: out.append(tag(tube("lace", V(s * .17, 0, .13), V(s * .17, 0, .17), .115, .112, p.dleather, bevel=.01), f"calf_{sd}"))
    return out


def f_boots(r):
    p = Pal(r); m = r.choice([p.leather, p.dleather, gm(r.choice(["3a3446", "26222a", "5a2a4a"]))])
    out = []
    h = r.uniform(.24, .34); fold = r.random() < .5
    for s in (1, -1):
        out += boot(m, s, h=h)
        if fold: out.append(tag(tube("fold", V(s * .17, 0, h - .02), V(s * .17, 0, h + .03), .15, .15, p.leather, bevel=.015), f"calf_{'l' if s > 0 else 'r'}"))
        if r.random() < .5: out.append(tag(box("buckle", V(s * .17, -.135, .2), (.06, .02, .05), p.metal, bevel=.008), f"calf_{'l' if s > 0 else 'r'}"))
    return out


def f_greaves(r):
    p = Pal(r, metals=("steel", "iron", "dark", "silver", "bronze", "gold")); out = []
    for s in (1, -1):
        sd = "l" if s > 0 else "r"
        out += boot(p.leather, s, h=.22)
        out.append(tag(tube("greave", V(s * .17, 0, .16), V(s * .17, 0, .34), .135, .14, p.metal, bevel=.02), f"calf_{sd}"))
        out.append(tag(ball("kneecap", V(s * .168, -.1, .32), .085, p.metal, scale=(1, .7, 1)), f"calf_{sd}", f"thigh_{sd}"))
    return out


def f_sabatons(r):
    p = Pal(r, metals=("steel", "iron", "dark", "silver", "gold")); out = []
    for s in (1, -1):
        sd = "l" if s > 0 else "r"
        out += boot(p.metal, s, h=.3, toe=p.metal, sole=gm("3a3a40"))
        for i in range(3): out.append(tag(box("plate", V(s * .17, -.12 - i * .05, .17 - i * .025), (.24, .05, .03), p.metal, bevel=.01), f"ball_{sd}", f"foot_{sd}"))
    return out


def f_sandals(r):
    m = gm(r.choice(["d8b878", "c8a070"])); out = []
    for s in (1, -1):
        sd = "l" if s > 0 else "r"
        out.append(tag(box("sole", V(s * .17, -.045, .015), (.22, .32, .03), m, bevel=.01), f"foot_{sd}", f"ball_{sd}"))
        out.append(tag(box("strap", V(s * .17, -.12, .118), (.21, .06, .03), m, bevel=.01, rot=Q("X", .35)), f"foot_{sd}", f"ball_{sd}"))
        out.append(tag(tube("ankle", V(s * .17, 0, .12), V(s * .17, 0, .15), .112, .108, m, bevel=.008), f"calf_{sd}"))
        out.append(tag(box("tstrap", V(s * .17, -.07, .1), (.035, .14, .03), m, bevel=.01, rot=Q("X", .5)), f"foot_{sd}", f"ball_{sd}"))
    return out


# ---------------------------------------------------------------- capes
def cord(m):
    """a thin cord round the neck that holds a cape (else it hangs in the air behind the back)."""
    return [tag(torus("cord", V(0, .03, 1.19), .3, .025, m, scale=(1.1, 1.0, 1)), "spine_03")]


def c_cloak(r):
    p = Pal(r); out = cape(p.cloth, top=1.2, bot=r.uniform(.12, .2), flare=r.uniform(1.35, 1.5))
    out.append(tag(torus("hooddown", V(0, .14, 1.22), .3, .1, p.cloth, scale=(1.12, 1.05, .8)), "spine_03"))
    out.append(tag(ball("clasp", V(0, -.27, 1.2), .05, p.trim, scale=(1, .5, 1)), "spine_03"))
    return out


def c_cape(r):
    p = Pal(r); bot = r.uniform(.3, .5); fl = r.uniform(1.2, 1.35); col = p.trim if r.random() < .5 else None
    out = cape(p.cloth, top=1.18, bot=bot, flare=fl, collar=col)
    if r.random() < .5: out.append(tag(box("trim", V(0, .29, bot + .03), (.62 * fl + .02, .07, .06), p.trim, bevel=.01), "pelvis", "spine_01"))
    if not col: out += cord(p.trim)
    return out


def c_mantle(r):
    p = Pal(r); return [tag(ball("mantle", V(0, .04, 1.16), .38, p.cloth, scale=(1.3, 1.1, .5)), "spine_03"),
                        tag(torus("mtrim", V(0, .04, 1.11), .44, .035, p.trim, scale=(1.18, 1.0, 1)), "spine_03")] + \
        (cape(p.cloth, top=1.16, bot=.75, flare=1.15) if r.random() < .5 else [])


def c_shroud(r):
    p = Pal(r); m = gm(r.choice(["26222a", "3a2a4a", "2a3a2a", "4a1430"]))
    out = cape(m, top=1.2, bot=.1, flare=1.45)
    for i in range(5):   # tattered hem
        x = -.36 + i * .18
        out.append(tag(cone("rag", V(x, .3, .16), V(x + r.uniform(-.04, .04), .3, .02), .07, m, seg=4), "pelvis"))
    out.append(tag(torus("hooddown", V(0, .14, 1.22), .3, .1, m, scale=(1.12, 1.05, .8)), "spine_03"))
    return out


def c_drape(r):
    p = Pal(r); return cape(p.cloth, top=1.18, bot=.2, w=.4, flare=1.1) + cord(p.cloth) + \
        [tag(box("sash", V(0, -.275, .95), (.12, .07, .55), p.cloth, bevel=.015, rot=Q("Y", .5)), "spine_02", "spine_03")]


# ---------------------------------------------------------------- the catalogue: slot -> [(family id, item-name words, builder, variants, hideHair)]
CATALOGUE = {
    "armor": [("monk", ["Monk's Robe"], a_monk, 4, False), ("lamellar", ["Lamellar"], a_lamellar, 4, False),
              ("chrono", ["Chrono"], a_chrono, 3, False), ("hide", ["Hide"], a_hide, 4, False), ("minstrel", ["Minstrel", "Doublet"], a_minstrel, 4, False),
              ("plate", ["Plate"], a_plate, 12, False), ("brigandine", ["Brigandine"], a_brigandine, 8, False),
              ("cuirass", ["Cuirass"], a_cuirass, 12, False), ("chain", ["Chainmail", "Hauberk", "Mail"], a_chain, 8, False),
              ("surcoat", ["Surcoat", "Tabard"], a_surcoat, 8, False), ("coat", ["Longcoat", "Coat"], a_coat, 8, False),
              ("robe", ["Vestments", "Robe"], a_robe, 12, False), ("jerkin", ["Jerkin", "Leather"], a_jerkin, 10, False),
              ("tunic", [""], a_jerkin, 4, False)],
    "head": [("kabuto", ["Kabuto"], h_kabuto, 3, True), ("hood", ["Hood", "Cowl"], h_hood, 8, False),
             ("greathelm", ["Greathelm"], h_greathelm, 8, True), ("helm", ["Helm", "Bascinet", "Sallet", "Armet"], h_helm, 14, True),
             ("crown", ["Crown"], h_crown, 5, False), ("circlet", ["Circlet", "Diadem"], h_circlet, 6, False),
             ("magehat", ["Mage Hat", "Hat"], h_magehat, 8, False), ("cap", ["Cap", "Coif", "Skullcap", "Bandana"], h_cap, 10, False),
             ("headband", [""], h_circlet, 2, False)],
    "hands": [("wraps", ["Wraps"], g_wraps, 4, False), ("gauntlets", ["Gauntlets"], g_gauntlets, 6, False),
              ("vambraces", ["Vambraces"], g_vambraces, 5, False), ("bracers", ["Bracers"], g_bracers, 6, False),
              ("gloves", ["Gloves", ""], g_gloves, 6, False)],
    "feet": [("sandals", ["Sandals"], f_sandals, 3, False), ("sabatons", ["Sabatons"], f_sabatons, 5, False),
             ("greaves", ["Greaves"], f_greaves, 6, False), ("treads", ["Treads", "Shoes", "Slippers"], f_treads, 5, False),
             ("boots", ["Boots", ""], f_boots, 10, False)],
    "cape": [("shroud", ["Shroud"], c_shroud, 5, False), ("mantle", ["Mantle"], c_mantle, 5, False), ("drape", ["Drape", "Sash"], c_drape, 4, False),
             ("cloak", ["Cloak"], c_cloak, 6, False), ("cape", ["Cape", ""], c_cape, 8, False)],
}


def pieces(slot=None):
    """[(slot, family, id, builder, seed, hideHair)] for every variant."""
    out = []
    for sl, fams in CATALOGUE.items():
        if slot and sl != slot: continue
        for fid, words, fn, n, hide in fams:
            for i in range(n):
                out.append((sl, fid, f"{sl}_{fid}_{i:02d}", fn, sum(map(ord, sl + fid)) * 1000 + i, hide))
    return out


def build_piece(arm, pid, fn, seed):
    joints(arm)
    return join("Gear_" + pid, fn(random.Random(seed)), arm)


def outfits(n=12, spacing=1.7, seed=1):
    """n bodies, each wearing a random piece from every slot (checks that the slots fit together)."""
    wipe(); rng = random.Random(seed); bys = {}
    for p in pieces(): bys.setdefault(p[0], []).append(p)
    for k in range(n):
        arm = skeleton(f"O_{k}"); c = base_mats(); joints(arm)
        pick = {sl: rng.choice(v) for sl, v in bys.items()}
        join(f"O{k}_Body", base_parts(c), arm); join(f"O{k}_Head", head(c), arm)
        if not pick["head"][5]: join(f"O{k}_Hair", hair_short(c, "tuft"), arm)
        for sl, (_, fid, pid, fn, seed_, hide) in pick.items(): build_piece(arm, pid, fn, seed_)
        arm.location = (k * spacing, 0, 0)


def gallery(slot="armor", per_row=10, spacing=1.7, base=True):
    """Every variant of a slot on base bodies in rows (rows = families)."""
    wipe()
    ps = pieces(slot); row = col = 0; last = None
    for sl, fid, pid, fn, seed, hide in ps:
        if last is not None and fid != last: row += 1; col = 0
        last = fid
        arm = skeleton("R_" + pid)
        if base:
            c = base_mats(); joints(arm)
            join(pid + "_Body", base_parts(c), arm); join(pid + "_Head", head(c), arm)
            if not hide: join(pid + "_Hair", hair_short(c, "tuft"), arm)
        build_piece(arm, pid, fn, seed)
        arm.location = (col * spacing, row * 2.6, 0); col += 1
    _view_all()


def _view_all():
    for area in bpy.context.screen.areas:
        if area.type == "VIEW_3D":
            area.spaces[0].shading.type = "MATERIAL"
            with bpy.context.temp_override(area=area, region=next(r for r in area.regions if r.type == "WINDOW")):
                bpy.ops.view3d.view_all()


def export_gear(slots=None):
    """Exports every piece (its own .glb with the skeleton) and writes data/kc_gear.json. Also exports the plain base KC_Base.glb."""
    cat = {"_help": "Equippable chibi gear (tools/kaykit/kc_gear.py, AvatarKay.DressKayGear). Per slot, the first rule (in order) with a word in the item name "
                    "('' = anything) gives the variants; the item shows one picked by its name. Each variant is a .glb of one "
                    "mesh skinned to the hero skeleton. hideHair = the hair is hidden while worn. prefixTint multiplies a piece by an item-name word.",
           "folder": "res://assets/models/char/gear/",
           "prefixTint": {"Rusty": "c8a088", "Mythic": "fff0c8", "Runed": "d8e8ff", "Shadow": "a898c0", "Umbral": "a898c0", "Ember": "ffd0b8", "Frost": "d8f0ff"},
           "slots": {}}
    for sl, fams in CATALOGUE.items():
        if slots and sl not in slots: continue
        rules = []
        for fid, words, fn, n, hide in fams:
            vs = []
            for i in range(n):
                pid = f"{sl}_{fid}_{i:02d}"
                wipe(); arm = skeleton("KC_Rig_gear")
                build_piece(arm, pid, fn, sum(map(ord, sl + fid)) * 1000 + i)
                os.makedirs(os.path.join(GEAR_OUT, sl), exist_ok=True)
                export(arm, os.path.join(GEAR_OUT, sl, pid + ".glb"))
                vs.append(f"{sl}/{pid}.glb")
            rules.append({"id": fid, "match": words, "variants": vs, "hideHair": hide})
        cat["slots"][sl] = rules
    wipe(); arm = build_base(); export(arm, os.path.join(OUT, "KC_Base.glb"))
    if not slots:
        with open(GEAR_JSON, "w", encoding="utf-8") as f: json.dump(cat, f, indent=1)
    return cat
