"""KayKit-style weapons for the kit weapon types the KayKit Adventurers pack lacks (Twin Realms, "KayKit, made darker").

Run inside Blender after kk_made.py (it reuses its helpers and palette):
    exec(open(r".../tools/kaykit/kk_made.py", encoding="utf-8-sig").read())
    exec(open(r".../tools/kaykit/kk_weapons.py", encoding="utf-8-sig").read()); build_weapons()
Layout = the kit weapons' (data/weapons.json kaykit): grip at the origin, blade along Blender +Z (= Godot +Y), sizes = the kit model's
grip-to-tip (L) and grip-to-butt (B) lengths, so data/weapons.json maps each with ["kk_made/<name>", 1] and guard 0.
"""
import math, bmesh
from mathutils import Vector


def flat(pts, t, cell="steel", bevel=0.008, y=0.0, name="flat"):
    """an outline in the x/z plane (list of (x, z)), extruded t thick along y, centred on y."""
    bm = bmesh.new()
    vs = [bm.verts.new((x, y - t / 2, z)) for x, z in pts]
    f = bm.faces.new(vs)
    r = bmesh.ops.extrude_face_region(bm, geom=[f])
    for v in [e for e in r["geom"] if isinstance(e, bmesh.types.BMVert)]: v.co.y += t
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    return _obj(bm, name, cell, bevel, 1)


def handle(B, r=0.028, cell="dark", pommel="steel", wrap="wood"):
    cyl(r, B, (0, 0, -B), cell, 8, 0.01)
    for i in range(int(B / 0.07)): cyl(r * 1.12, 0.02, (0, 0, -B + 0.04 + i * 0.07), wrap, 8, 0.0)
    ball(r * 1.6, (0, 0, -B), pommel, 1)


def guard(w, cell="steel", d=0.06, h=0.05):
    box((w, d, h), (0, 0, -h), cell, 0.015)


def straight(L, w, cell="steel", t=0.035, tip=0.18):
    flat([(-w / 2, 0), (w / 2, 0), (w / 2, L * (1 - tip)), (0, L), (-w / 2, L * (1 - tip))], t, cell)


def curved(L, w, bend, cell="steel", t=0.03, n=10):
    """single-edged curved blade (katana, saber): the back follows x = bend * (z/L)^2."""
    back, edge = [], []
    for i in range(n + 1):
        z = L * i / n; c = bend * (z / L) ** 2; ww = w * (1 - 0.35 * (i / n) ** 3)
        back.append((c - ww / 2, z)); edge.append((c + ww / 2, z))
    edge[-1] = (back[-1][0] + w * 0.05, L); back = back[:-1]
    flat(edge + back[::-1], t, cell)


def wavy(L, w, cell="steel", t=0.035, waves=5):
    left, right = [], []
    n = waves * 4
    for i in range(n + 1):
        z = L * 0.88 * i / n; o = 0.04 * math.sin(i / n * waves * math.tau)
        left.append((-w / 2 + o, z)); right.append((w / 2 + o, z))
    flat(right + [(0, L)] + left[::-1], t, cell)


def sword(L, B, w, gw, cell="steel", gcell="steel", kind="straight", bend=0.0):
    handle(B); guard(gw, gcell)
    if kind == "straight": straight(L, w, cell)
    elif kind == "curved": curved(L, w, bend, cell)
    elif kind == "wavy": wavy(L, w, cell)


def shaft(L, B, r=0.03, cell="wood"):
    cyl(r, L + B, (0, 0, -B), cell, 8, 0.01); cyl(r * 1.3, 0.06, (0, 0, -B), "iron", 8, 0.01)


def head_ball(z, r, cell="iron", spikes=0, scell="steel"):
    ball(r, (0, 0, z), cell, 1)
    for i in range(spikes):
        a = i / spikes * math.tau; el = (0.5 if i % 2 else -0.5)
        d = Vector((math.cos(a) * math.cos(el), math.sin(a) * math.cos(el), math.sin(el)))
        o = cyl(r * 0.35, r * 0.7, tuple(Vector((0, 0, z)) + d * r * 0.8), scell, 6, 0.0, r2=0.005)
        o.rotation_mode = "QUATERNION"; o.rotation_quaternion = Vector((0, 0, 1)).rotation_difference(d)


def hammer_head(z, w, h, d, cell="iron"):
    box((w, d, h), (0, 0, z - h / 2), cell, 0.03)
    box((w * 1.04, d * 1.04, h * 0.18), (0, 0, z - h / 2), "dark", 0.01); box((w * 1.04, d * 1.04, h * 0.18), (0, 0, z + h * 0.32), "dark", 0.01)


def glow_on(cell):
    return {"sun": "gold", "ember": "orange", "void": "purple", "tide": "teal", "moon": "white", "mist": "slate", "azure": "blue"}.get(cell, cell)


W = {}


def w(fn):
    W[fn.__name__] = fn; return fn


# swords (sizes: data/weapons.json kaykit.needModel notes, docs/KAYKIT.md)
@w
def katana(): handle(0.17, 0.024, "dark", "gold", "red"); cyl(0.05, 0.02, (0, 0, -0.02), "gold", 8, 0.005, rot=(0, 0, 0)); curved(1.11, 0.05, 0.06)
@w
def ph_katana_mist(): handle(0.26, 0.024, "dark", "slate", "slate"); cyl(0.05, 0.02, (0, 0, -0.02), "slate", 8, 0.005); curved(0.86, 0.05, 0.05, "steel")
@w
def katana_long(): handle(0.28, 0.03, "dark", "gold", "red"); cyl(0.07, 0.03, (0, 0, -0.03), "gold", 8, 0.005); curved(2.59, 0.075, 0.12)
@w
def rapier():
    handle(0.19, 0.022); guard(0.22, "gold", 0.04, 0.03)
    for s in (-1, 1): cyl(0.012, 0.16, (s * 0.05, 0, -0.17), "gold", 6, 0.0, rot=(0, s * 0.5, 0))
    straight(1.12, 0.025, "steel", 0.02, 0.1)
@w
def estoc(): handle(0.26, 0.026); guard(0.24); straight(1.19, 0.035, "steel", 0.035, 0.12)
@w
def ph_estoc_cathedral(): handle(0.23, 0.026, "dark", "gold"); guard(0.37, "gold"); box((0.08, 0.07, 0.08), (0, 0, 0), "gold", 0.01); straight(1.26, 0.045, "white", 0.035, 0.12)
@w
def saber(): handle(0.18); guard(0.17, "gold"); curved(0.93, 0.06, 0.08)
@w
def saber_moon(): handle(0.18, 0.028, "dark", "white", "slate"); guard(0.2, "white"); curved(0.93, 0.07, 0.1, "white")
@w
def cutlass(): handle(0.18); box((0.04, 0.03, 0.18), (0.08, 0, -0.18), "gold", 0.01); guard(0.17, "gold"); curved(0.8, 0.08, 0.07)
@w
def flamberge_wavy(): handle(0.33, 0.032); guard(0.51, "steel", 0.07, 0.06); wavy(1.63, 0.1)
@w
def great_cleaver(): handle(0.4, 0.034); guard(0.24, "dark"); flat([(-0.1, 0), (0.1, 0), (0.1, 1.6), (-0.06, 1.6), (-0.1, 1.45)], 0.05, "steel")
@w
def dune_reaver_sun(): handle(0.47, 0.034, "dark", "gold", "tan"); guard(0.52, "gold", 0.08, 0.07); curved(1.54, 0.16, 0.18, "steel"); box((0.08, 0.06, 0.08), (0, 0, -0.03), "glow_gold", 0.0)
@w
def colossal_slab_ember(): handle(0.57, 0.04); guard(0.38, "dark", 0.1, 0.08); flat([(-0.17, 0), (0.17, 0), (0.17, 1.5), (0, 1.72), (-0.17, 1.5)], 0.08, "stone"); box((0.06, 0.1, 1.2), (0, 0, 0.15), "glow_fire", 0.0)


# blunt
@w
def mace(): shaft(0.52, 0.22, 0.026, "dark"); head_ball(0.56, 0.08, "iron", 8)
@w
def morningstar(): shaft(0.52, 0.22, 0.026, "wood"); head_ball(0.56, 0.11, "iron", 10)
@w
def spiked_club(): handle(0.22, 0.03, "wood", "wood", "dark"); cyl(0.05, 0.62, (0, 0, 0), "wood", 8, 0.02, r2=0.085); head_ball(0.55, 0.0001, "wood", 8)
@w
def flail_spiked():
    handle(0.22, 0.028, "wood", "iron", "dark"); cyl(0.035, 0.12, (0, 0, 0), "iron", 8, 0.01)
    for i in range(5): cyl(0.018, 0.06, (0.0, 0, 0.12 + i * 0.07), "iron", 6, 0.0)
    head_ball(0.65, 0.09, "iron", 8)
@w
def ph_mace_bishop(): shaft(0.58, 0.12, 0.024, "gold"); head_ball(0.62, 0.075, "white", 0); [box((0.03, 0.15, 0.13), (0, 0, 0.56), "gold", 0.01, (0, 0, a)) for a in (0, math.pi / 3, 2 * math.pi / 3)]
@w
def ph_hammer_bell(): shaft(0.66, 0.1, 0.022, "dark"); cyl(0.08, 0.14, (0, 0, 0.62), "gold", 10, 0.02, r2=0.05)
@w
def warhammer(): shaft(0.86, 0.31, 0.03, "wood"); hammer_head(0.86, 0.31, 0.12, 0.1); cyl(0.03, 0.12, (0, 0, 0.92), "steel", 6, 0.0, r2=0.004)
@w
def greathammer(): shaft(0.86, 0.54, 0.04, "wood"); hammer_head(0.86, 0.68, 0.32, 0.32)
@w
def starfall_maul_void(): shaft(1.0, 0.7, 0.045, "dark"); hammer_head(1.05, 0.6, 0.4, 0.5, "purple"); box((0.12, 0.52, 0.12), (0, 0, 0.99), "glow_violet", 0.0)


# polearms (shaft from -B to the head)
def pole_head(L, pts, t=0.03, cell="steel", z0=None):
    flat([(x, z + (L - max(p[1] for p in pts))) for x, z in pts], t, cell)


@w
def spear(): shaft(1.2, 0.99, 0.025); flat([(-0.03, 1.2), (0.03, 1.2), (0.045, 1.28), (0, 1.41), (-0.045, 1.28)], 0.03)
@w
def winged_spear(): shaft(1.25, 0.99, 0.026); flat([(-0.035, 1.25), (0.035, 1.25), (0.05, 1.36), (0, 1.53), (-0.05, 1.36)], 0.03); box((0.19, 0.04, 0.035), (0, 0, 1.2), "steel", 0.01)
@w
def halberd():
    shaft(1.2, 0.94, 0.026); flat([(-0.025, 1.2), (0.025, 1.2), (0.03, 1.3), (0, 1.42), (-0.03, 1.3)], 0.03)
    flat([(0.02, 1.0), (0.2, 0.95), (0.24, 1.1), (0.2, 1.25), (0.02, 1.2)], 0.03); flat([(-0.02, 1.05), (-0.16, 1.1), (-0.02, 1.15)], 0.03)
@w
def bardiche(): shaft(1.15, 0.99, 0.026); flat([(0.02, 0.85), (0.16, 0.95), (0.18, 1.3), (0.06, 1.46), (0.02, 1.15)], 0.03)
@w
def glaive_tide(): shaft(1.05, 0.84, 0.026, "teal"); curved(0.37, 0.12, 0.05, "steel") if False else flat([(-0.03, 1.05), (0.06, 1.05), (0.09, 1.25), (0.0, 1.42), (-0.04, 1.2)], 0.03, "teal")
@w
def trident():
    shaft(1.12, 0.89, 0.026, "teal"); box((0.3, 0.04, 0.04), (0, 0, 1.12), "steel", 0.01)
    for x in (-0.13, 0, 0.13): flat([(x - 0.02, 1.15), (x + 0.02, 1.15), (x, 1.37 if x == 0 else 1.3)], 0.025)
@w
def lance(): handle(0.45, 0.035); cyl(0.1, 0.12, (0, 0, -0.02), "steel", 10, 0.02, r2=0.1); cyl(0.1, 1.55, (0, 0, 0.1), "steel", 10, 0.02, r2=0.01)
@w
def scythe_reaper(): shaft(1.05, 0.7, 0.026, "dark"); curved(0.75, 0.1, 0.0) if False else flat([(0.0, 1.0), (-0.75, 0.95), (-0.55, 1.08), (0.0, 1.13)], 0.03, "steel")
@w
def war_scythe(): shaft(1.3, 0.99, 0.026); flat([(0.0, 1.3), (0.02, 1.58), (-0.08, 1.45), (-0.02, 1.3)], 0.03)


# small
@w
def kunai(): cyl(0.018, 0.14, (0, 0, -0.14), "dark", 6, 0.0); cyl(0.035, 0.025, (0, 0, -0.165), "steel", 8, 0.0); flat([(-0.025, 0), (0.025, 0), (0, 0.31)], 0.012)
@w
def seax(): handle(0.14, 0.022, "wood", "iron"); guard(0.06, "iron", 0.03, 0.02); flat([(-0.025, 0), (0.03, 0), (0.03, 0.36), (-0.025, 0.46)], 0.018)
@w
def parrying_dagger(): handle(0.16, 0.022); guard(0.25, "gold", 0.03, 0.03); straight(0.42, 0.04, "steel", 0.02, 0.2)
@w
def claws():
    box((0.1, 0.17, 0.06), (0, 0, -0.03), "dark", 0.02)
    for y in (-0.05, 0, 0.05): flat([(-0.012, 0), (0.012, 0), (0, 0.32)], 0.012, y=y)
@w
def chakram():
    n = 16
    for i in range(n):
        a = i / n * math.tau; box((0.13, 0.025, 0.06), (0.27 * math.cos(a), 0, 0.27 * math.sin(a) - 0.03), "steel", 0.008, (0, -a, 0))
    box((0.12, 0.03, 0.04), (0, 0, -0.02), "dark", 0.01)


# wand-likes, orbs
@w
def scepter(): shaft(0.55, 0.19, 0.022, "gold"); ball(0.06, (0, 0, 0.6), "glow_gold", 1); cyl(0.07, 0.04, (0, 0, 0.53), "gold", 8, 0.01)
@w
def seal_hallowed(): handle(0.15, 0.022, "gold", "gold", "white"); flat([(-0.11, 0.0), (0.11, 0.0), (0.11, 0.3), (0, 0.41), (-0.11, 0.3)], 0.04, "white"); box((0.05, 0.045, 0.2), (0, 0, 0.08), "gold", 0.0)
@w
def orb_catalyst(): cyl(0.05, 0.04, (0, 0, -0.04), "gold", 8, 0.01); ball(0.09, (0, 0, 0.07), "glow_cyan", 2)
@w
def orb_catalyst_ember(): cyl(0.05, 0.04, (0, 0, -0.04), "dark", 8, 0.01); ball(0.09, (0, 0, 0.07), "glow_fire", 2)


# the odd ones (data/weapon_finds.json): same layout, sizes of the old kit models
@w
def odd_anchor():
    shaft(1.1, 0.17, 0.035, "iron"); cyl(0.12, 0.04, (0, 0, 1.12), "iron", 10, 0.01, (0, math.pi / 2, 0))
    box((0.6, 0.06, 0.06), (0, 0, 0.9), "iron", 0.02)
    for s in (-1, 1): flat([(0, -0.05), (s * 0.6, 0.25), (s * 0.72, 0.4), (s * 0.5, 0.2), (0, 0.05)], 0.06, "iron")
@w
def odd_broom(): shaft(1.15, 0.2, 0.025, "wood"); box((0.1, 0.5, 0.28), (0, 0, 1.12), "straw", 0.05); box((0.11, 0.3, 0.05), (0, 0, 1.36), "red", 0.01)
@w
def odd_chair():
    for x in (-0.15, 0.15):
        for y in (-0.15, 0.15): box((0.05, 0.05, 0.5), (x, y, -0.08), "wood", 0.01)
    box((0.38, 0.36, 0.06), (0, 0, 0.42), "wood", 0.02)
    for x in (-0.15, 0.15): box((0.05, 0.05, 0.7), (x, 0.15, 0.48), "dark", 0.01)
    box((0.36, 0.05, 0.2), (0, 0.15, 0.95), "wood", 0.02)
@w
def odd_cittern(): cyl(0.03, 0.65, (0, 0, -0.05), "dark", 6, 0.01); box((0.08, 0.32, 0.36), (0, 0, -0.3), "wood", 0.06); cyl(0.05, 0.02, (0.045, 0, -0.15), "dark", 8, 0.0, (0, math.pi / 2, 0)); box((0.06, 0.08, 0.12), (0, 0, 0.6), "dark", 0.02)
@w
def odd_door():
    box((0.12, 0.66, 1.96), (0, 0, -0.06), "wood", 0.03)
    for z in (0.2, 1.5): box((0.13, 0.62, 0.08), (0, 0, z), "iron", 0.01)
    cyl(0.04, 0.03, (0.07, -0.2, 0.9), "gold", 8, 0.0, (0, math.pi / 2, 0))
@w
def odd_fish():
    flat([(0, -0.37), (0.12, -0.2), (0.12, 0.6), (0.0, 1.05), (0.14, 1.23), (-0.14, 1.23), (0.0, 1.05), (-0.12, 0.6), (-0.12, -0.2)], 0.2, "teal", 0.05)
    ball(0.03, (0.06, -0.1, -0.22), "white", 1); ball(0.03, (-0.06, -0.1, -0.22), "white", 1)
@w
def odd_lamppost(): shaft(1.6, 0.65, 0.04, "iron"); box((0.44, 0.06, 0.06), (0, 0, 1.6), "iron", 0.02); box((0.18, 0.18, 0.24), (0.16, 0, 1.38), "glow_fire", 0.0); box((0.22, 0.22, 0.05), (0.16, 0, 1.62), "iron", 0.01)
@w
def odd_pan(): cyl(0.022, 0.32, (0, 0, -0.08), "dark", 6, 0.01); cyl(0.15, 0.04, (0, 0, 0.42), "iron", 12, 0.015, (math.pi / 2, 0, 0))
@w
def odd_pitchfork():
    shaft(1.0, 0.8, 0.025, "wood"); box((0.3, 0.04, 0.04), (0, 0, 1.0), "iron", 0.01)
    for x in (-0.13, 0, 0.13): cyl(0.012, 0.2, (x, 0, 1.0), "iron", 6, 0.0, r2=0.002)
@w
def odd_spade(): shaft(0.75, 0.35, 0.022, "wood"); box((0.16, 0.04, 0.06), (0, 0, -0.35), "dark", 0.01); flat([(-0.1, 0.75), (0.1, 0.75), (0.1, 0.95), (0, 1.03), (-0.1, 0.95)], 0.03, "iron")
@w
def odd_torch(): cyl(0.035, 0.75, (0, 0, -0.09), "wood", 8, 0.01, r2=0.05); cyl(0.065, 0.08, (0, 0, 0.6), "tan", 8, 0.01); cyl(0.06, 0.14, (0, 0, 0.66), "glow_fire", 6, 0.01, r2=0.01)
@w
def siege_ladder():
    for x in (-0.22, 0.22): box((0.06, 0.08, 2.65), (x, 0, -0.55), "wood", 0.02)
    for i in range(8): cyl(0.022, 0.44, (-0.22, 0, -0.4 + i * 0.3), "dark", 6, 0.005, (0, math.pi / 2, 0))


def build_weapons(lay_out=True):
    global _parts
    scene(); done = []
    for n, fn in W.items():
        _parts = []; fn(); done.append(finish(n))
    if lay_out:
        for i, o in enumerate(done): o.location.x = i * 0.9
    print("weapons", len(done))
    return done
