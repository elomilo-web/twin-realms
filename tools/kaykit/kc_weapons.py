"""Twin Realms chibi weapons (2026-12-05): hundreds of bright toy weapons in the style of the chibi heroes (kk_heroes.py / kc_gear.py).

Run inside Blender (standalone):
    exec(open(r"C:/Users/traec/Documents/GitHub/twin-realms/tools/kaykit/kc_weapons.py", encoding="utf-8-sig").read())
    rack("sword")          # every sword variant in a row, to look at
    export_weapons()       # every weapon -> assets/models/env/kk_made/kcw_<type>_<nn>[_<element>].gltf (+ data mapping, see map_weapons.py)

Layout = the kit weapons' (data/weapons.json kaykit): grip at the origin, blade along Blender +Z (= Godot +Y), real sizes in metres, so each
is mapped with ["kk_made/<name>", 1] and guard 0. A name ending in an element word (ember, frost, storm, verdant, shadow, sun) lets
weapons.json kitModels.elementModels pick it for items of that element.
Look: chunky, rounded, flat bright colours (no texture), thick blades, big guards and gems, as toys.
"""
import bpy, bmesh, math, os, random, json
from mathutils import Vector, Matrix, Euler

REPO = r"C:\Users\traec\Documents\GitHub\twin-realms"
WOUT = os.path.join(REPO, "assets", "models", "env", "kk_made")
WLIST = os.path.join(REPO, "data", "kc_weapons.json")

_wp = []

# ---------------------------------------------------------------- materials
def wm(hexc, rough=.55, metal=0.0, emit=0.0):
    name = "W_" + hexc + ("m" if metal else "") + ("e" if emit else "")
    m = bpy.data.materials.get(name)
    if m: return m
    m = bpy.data.materials.new(name); m.use_nodes = True
    b = next(n for n in m.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    c = tuple(int(hexc[i:i + 2], 16) / 255 for i in (0, 2, 4))
    c = tuple(x / 12.92 if x <= .04045 else ((x + .055) / 1.055) ** 2.4 for x in c) + (1,)
    b.inputs["Base Color"].default_value = c; b.inputs["Roughness"].default_value = rough; b.inputs["Metallic"].default_value = metal
    if emit:
        b.inputs["Emission Color"].default_value = c; b.inputs["Emission Strength"].default_value = emit
    return m


ELEM = {  # element -> (blade, accent, glow)
    "": None,
    "ember": ("f2a070", "e0502a", "ff7a2a"), "frost": ("cfefff", "6ac8f0", "8ae4ff"), "storm": ("e8e4ff", "f0d040", "fff070"),
    "verdant": ("b8e8a0", "4aa84a", "7aff6a"), "shadow": ("8a7aa8", "5a3a8a", "b070ff"), "sun": ("fff0c0", "f2b840", "ffd860"),
}
STEELS = ["d4dce6", "c4ccd6", "b8c4d0", "e4e8f0", "a8b4c4"]
GRIPS = ["6e4a2e", "8a5a34", "3a3446", "8a2a3a", "2a3a6a", "26222a", "5a2a4a"]
GOLDS = ["f2b840", "e4e8f0", "c88a48", "f0d060"]
WOODS = ["a0663a", "8a5a34", "b07a48", "6e4a2e", "c89a60"]
GEMS = ["e04040", "40a0f0", "40d070", "b060f0", "f0c040", "40e0d0"]


class WP:
    """One weapon's colours: steel, grip, metal fittings, wood, gem, optional element."""
    def __init__(self, r, el=""):
        self.el = el; e = ELEM.get(el)
        self.blade = wm(e[0] if e else r.choice(STEELS), .3, .6)
        self.edge = wm(e[2], .3, 0, 1.5) if e else wm("f4f8ff", .25, .5)
        self.fit = wm(e[1] if e else r.choice(GOLDS), .3, .7)
        self.grip = wm(r.choice(GRIPS), .7); self.wood = wm(r.choice(WOODS), .75)
        self.gem = wm(e[2] if e else r.choice(GEMS), .2, 0, 1.2)
        self.iron = wm(r.choice(["7a8290", "9aa0a8", "5c6470"]), .45, .55)
        self.cloth = wm(r.choice(["c8343a", "34489a", "d8a030", "3e8a3a", "6a44b0"]), .8)


# ---------------------------------------------------------------- primitives (Blender Z = along the weapon)
def _o(bm, m, bevel=0.0, seg=2, name="p"):
    me = bpy.data.meshes.new(name); bm.to_mesh(me); bm.free()
    o = bpy.data.objects.new(name, me); bpy.context.scene.collection.objects.link(o)
    me.materials.append(m)
    if bevel > 0:
        md = o.modifiers.new("bev", "BEVEL"); md.width = bevel; md.segments = seg; md.limit_method = "ANGLE"
    _wp.append(o); return o


def cyl(r, h, z, m, n=10, bevel=.01, r2=None, x=0.0, y=0.0, rot=None):
    bm = bmesh.new()
    bmesh.ops.create_cone(bm, cap_ends=True, segments=n, radius1=r, radius2=r if r2 is None else r2, depth=h)
    bmesh.ops.translate(bm, vec=Vector((0, 0, h / 2)), verts=bm.verts)
    o = _o(bm, m, min(bevel, r * .4, h * .4)); o.location = (x, y, z)
    if rot: o.rotation_euler = rot
    return o


def cube(size, loc, m, bevel=.015, rot=None, seg=2):
    """size x, y, z; loc = the centre."""
    bm = bmesh.new(); bmesh.ops.create_cube(bm, size=1); bmesh.ops.scale(bm, vec=Vector(size), verts=bm.verts)
    o = _o(bm, m, min(bevel, min(size) * .45), seg); o.location = loc
    if rot: o.rotation_euler = rot
    return o


def orb(r, loc, m, scale=(1, 1, 1), sub=2):
    bm = bmesh.new(); bmesh.ops.create_icosphere(bm, subdivisions=sub, radius=r)
    for v in bm.verts: v.co = Vector((v.co.x * scale[0], v.co.y * scale[1], v.co.z * scale[2]))
    o = _o(bm, m); o.location = loc
    for p in o.data.polygons: p.use_smooth = True
    return o


def ring(R, r, loc, m, rot=None, n=16, seg=2):
    bm = bmesh.new()
    for i in range(n):
        a = i / n * math.tau; c = Vector((math.cos(a) * R, 0, math.sin(a) * R))
        g = bmesh.ops.create_cube(bm, size=1)
        vs = g["verts"]; bmesh.ops.scale(bm, vec=Vector((r * 2, r * 2, 2 * math.pi * R / n * 1.1)), verts=vs)
        bmesh.ops.rotate(bm, cent=Vector(), matrix=Matrix.Rotation(-a, 3, "Y"), verts=vs)
        bmesh.ops.translate(bm, vec=c, verts=vs)
    o = _o(bm, m, r * .4, seg); o.location = loc
    if rot: o.rotation_euler = rot
    return o


def flat(pts, t, m, y=0.0, bevel=.012, x=0.0, z=0.0, rot=None):
    """outline in the x/z plane, t thick along y."""
    bm = bmesh.new()
    vs = [bm.verts.new((px, y - t / 2, pz)) for px, pz in pts]
    f = bm.faces.new(vs)
    r = bmesh.ops.extrude_face_region(bm, geom=[f])
    for v in [e for e in r["geom"] if isinstance(e, bmesh.types.BMVert)]: v.co.y += t
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    o = _o(bm, m, min(bevel, t * .45)); o.location = (x, 0, z)
    if rot: o.rotation_euler = rot
    return o


def blade_pts(L, w, tip=.2, kind="straight", r=None, z0=0.0):
    """blade outlines: straight (leaf, wide, tanto), curved (back bend), wavy."""
    if kind == "leaf":
        n = 8; L1 = []; R1 = []
        for i in range(n + 1):
            t = i / n; ww = w / 2 * (1 + .35 * math.sin(t * math.pi * .9)) * (1 - t ** 3 * .2)
            L1.append((-ww, z0 + L * (1 - tip) * t)); R1.append((ww, z0 + L * (1 - tip) * t))
        return R1 + [(0, z0 + L)] + L1[::-1]
    if kind == "curved":
        bend = r if r is not None else .08; n = 10; back = []; edge = []
        for i in range(n + 1):
            t = i / n; c = bend * t * t; ww = w * (1 - .4 * t ** 3)
            back.append((c - ww / 2, z0 + L * t)); edge.append((c + ww / 2, z0 + L * t))
        edge[-1] = (back[-1][0] + w * .1, z0 + L); back = back[:-1]
        return edge + back[::-1]
    if kind == "wavy":
        n = 20; l = []; rr = []
        for i in range(n + 1):
            t = i / n; o = w * .22 * math.sin(t * 5 * math.tau / 2)
            l.append((-w / 2 + o, z0 + L * .88 * t)); rr.append((w / 2 + o, z0 + L * .88 * t))
        return rr + [(0, z0 + L)] + l[::-1]
    if kind == "tanto":
        return [(-w / 2, z0), (w / 2, z0), (w / 2, z0 + L * .85), (-w / 2 + w * .15, z0 + L), (-w / 2, z0 + L * .9)]
    if kind == "cleaver":
        return [(-w / 2, z0), (w / 2, z0), (w / 2, z0 + L), (-w / 2 + w * .3, z0 + L), (-w / 2, z0 + L * .85)]
    return [(-w / 2, z0), (w / 2, z0), (w / 2, z0 + L * (1 - tip)), (0, z0 + L), (-w / 2, z0 + L * (1 - tip))]


# ---------------------------------------------------------------- shared parts
def grip(p, B, r=.03, wraps=True, pommel="ball"):
    cyl(r, B, -B, p.grip, 8, .01)
    if wraps:
        for i in range(max(1, int(B / .06))): cyl(r * 1.15, .022, -B + .03 + i * .06, p.grip, 8, .008)
    if pommel == "ball": orb(r * 1.9, (0, 0, -B - r * .8), p.fit)
    elif pommel == "gem": cyl(r * 1.6, r * 1.2, -B - r * 1.2, p.fit, 8, .01); orb(r * 1.5, (0, 0, -B - r * 2.2), p.gem)
    elif pommel == "disc": cyl(r * 2.2, r * 1.2, -B - r * 1.2, p.fit, 12, .01, rot=None)
    elif pommel == "ring": ring(r * 1.8, r * .45, (0, 0, -B - r * 1.6), p.fit)


def crossguard(p, w, style="bar", d=.07, h=.06):
    if style == "bar": cube((w, d, h), (0, 0, -h / 2), p.fit, .02)
    elif style == "wings":
        cube((w * .5, d, h), (0, 0, -h / 2), p.fit, .02)
        for s in (1, -1): flat([(0, 0), (s * w * .5, h * 1.2), (s * w * .55, h * 2.4), (s * w * .2, h * .6)], d * .8, p.fit, z=-h)
    elif style == "curl":
        cube((w * .7, d, h), (0, 0, -h / 2), p.fit, .02)
        for s in (1, -1): orb(h * .9, (s * w * .4, 0, h * .2), p.fit)
    elif style == "disc": cyl(w * .35, h * .8, -h * .8, p.fit, 14, .015)
    elif style == "gem":
        cube((w, d, h), (0, 0, -h / 2), p.fit, .02); orb(h * .7, (0, -d * .5, 0), p.gem, scale=(1, .6, 1))
    elif style == "drop":
        cube((w, d, h), (0, 0, -h / 2), p.fit, .02)
        for s in (1, -1): cyl(h * .6, h * 1.6, -h * 1.6, p.fit, 8, .01, x=s * w * .5)


def fuller(p, L, z0=.08, w=.02, t=.0):
    cube((w, .056, L), (0, 0, z0 + L / 2), p.edge, .006)


# ---------------------------------------------------------------- weapon types: f(r, p) builds the parts
def t_sword(r, p):
    L = r.uniform(.72, .9); w = r.uniform(.11, .16); kind = r.choice(["straight", "straight", "leaf", "tanto", "wavy"])
    grip(p, r.uniform(.17, .22), pommel=r.choice(["ball", "gem", "disc", "ring"]))
    crossguard(p, r.uniform(.26, .4), r.choice(["bar", "wings", "curl", "gem", "drop"]))
    flat(blade_pts(L, w, r.uniform(.15, .25), kind), .05, p.blade)
    if r.random() < .6: fuller(p, L * .6, w=w * .18)


def t_greatsword(r, p):
    L = r.uniform(1.2, 1.45); w = r.uniform(.18, .26); kind = r.choice(["straight", "straight", "wavy", "leaf", "cleaver"])
    grip(p, r.uniform(.32, .4), .035, pommel=r.choice(["ball", "gem", "disc"]))
    crossguard(p, r.uniform(.45, .62), r.choice(["bar", "wings", "curl", "gem", "drop"]), .09, .08)
    flat(blade_pts(L, w, r.uniform(.12, .2), kind), .07, p.blade)
    if r.random() < .7: fuller(p, L * .55, w=w * .2)
    if r.random() < .4: cube((w * .7, .08, .14), (0, 0, .07), p.fit, .02)   # ricasso collar


def t_katana(r, p):
    L = r.uniform(.95, 1.15); grip(p, r.uniform(.24, .3), .027, pommel="disc")
    for i in range(5): orb(.024, (0, -.03, -.05 - i * .05), p.cloth, scale=(1, .6, 1.2))
    cyl(r.uniform(.06, .08), .025, -.025, p.fit, r.choice([6, 8, 12]), .008)
    flat(blade_pts(L, r.uniform(.06, .075), kind="curved", r=r.uniform(.05, .1)), .035, p.blade)


def t_rapier(r, p):
    L = r.uniform(1.0, 1.15); grip(p, .18, .024, pommel=r.choice(["ball", "gem"]))
    crossguard(p, .26, "bar", .04, .035)
    if r.random() < .6: cyl(.09, .04, -.02, p.fit, 14, .01, r2=.05)   # cup
    else:
        for s in (1, -1): ring(.07, .012, (s * .02, 0, -.08), p.fit, rot=(0, 0, math.pi / 2 * s * .3))
    flat(blade_pts(L, .035, .12), .025, p.blade)


def t_scimitar(r, p):
    L = r.uniform(.78, .92); w = r.uniform(.1, .14)
    grip(p, .18, pommel=r.choice(["ball", "gem"]))
    crossguard(p, r.uniform(.2, .3), r.choice(["bar", "curl", "drop"]))
    flat(blade_pts(L, w, kind="curved", r=r.uniform(.12, .2)), .045, p.blade)


def t_dagger(r, p):
    L = r.uniform(.28, .36); grip(p, .12, .024, pommel=r.choice(["ball", "gem", "ring"]))
    crossguard(p, r.uniform(.14, .22), r.choice(["bar", "curl", "wings"]), .05, .04)
    flat(blade_pts(L, r.uniform(.07, .1), .3, r.choice(["straight", "leaf", "tanto", "curved"]), r=.06), .04, p.blade)


def t_kunai(r, p):
    cyl(.02, .13, -.13, p.grip, 6, .005); ring(.035, .01, (0, 0, -.17), p.fit)
    flat([(-.04, 0), (.04, 0), (0, r.uniform(.2, .26))], .03, p.blade)


def t_axe(r, p):
    H = r.uniform(.6, .72); B = .14
    cyl(.03, H + B, -B, p.wood, 8, .01); cyl(.035, .05, -B, p.fit, 8, .01)
    kind = r.random(); z = H - .2
    if kind < .4: flat([(.02, z - .02), (.24, z - .1), (.3, z + .08), (.24, z + .26), (.02, z + .18)], .05, p.blade)
    elif kind < .7: flat([(.02, z - .06), (.2, z - .16), (.24, z + .1), (.18, z + .28), (.02, z + .18)], .05, p.blade)
    else:
        for s in (1, -1): flat([(s * .02, z), (s * .22, z - .08), (s * .26, z + .1), (s * .22, z + .26), (s * .02, z + .2)], .05, p.blade)
    cube((.08, .08, .26), (0, 0, z + .1), p.iron, .015)
    if r.random() < .5: cyl(.025, .1, H, p.iron, 6, .0, r2=.004)


def t_greataxe(r, p):
    H = r.uniform(1.05, 1.25); B = .4
    cyl(.038, H + B, -B, p.wood, 8, .012); cyl(.045, .06, -B, p.fit, 8, .01)
    z = H - .32; s2 = r.random() < .6
    for s in ((1, -1) if s2 else (1,)):
        flat([(s * .03, z), (s * .34, z - .16), (s * .42, z + .16), (s * .34, z + .46), (s * .03, z + .32)], .065, p.blade)
    cube((.11, .11, .38), (0, 0, z + .16), p.iron, .02)
    if r.random() < .5: orb(.04, (0, -.06, z + .16), p.gem, scale=(1, .6, 1))
    cyl(.03, .14, H, p.iron, 6, .0, r2=.006)


def t_mace(r, p):
    H = r.uniform(.5, .6); B = .2; cyl(.027, H + B, -B, r.choice([p.wood, p.grip]), 8, .01); orb(.04, (0, 0, -B), p.fit)
    k = r.random(); z = H + .05
    if k < .35:
        orb(.11, (0, 0, z), p.iron)
        for i in range(8): a = i / 8 * math.tau; cyl(.035, .07, z, p.fit, 6, 0, r2=.004, rot=(math.pi / 2, 0, a + math.pi / 2), x=math.cos(a) * .09, y=math.sin(a) * .09)
    elif k < .7:
        cyl(.05, .2, z - .1, p.iron, 8, .01)
        for i in range(6): a = i / 6 * math.tau; cube((.09, .03, .2), (math.cos(a) * .06, math.sin(a) * .06, z), p.fit, .01, rot=(0, 0, a))
    else:
        orb(.1, (0, 0, z), p.fit, scale=(1, 1, 1.2)); ring(.1, .02, (0, 0, z), p.iron, rot=(math.pi / 2, 0, 0))
        orb(.045, (0, 0, z + .14), p.gem)


def t_warhammer(r, p):
    H = r.uniform(.85, 1.0); B = .35; cyl(.034, H + B, -B, p.wood, 8, .01); cyl(.04, .06, -B, p.fit, 8, .01)
    w = r.uniform(.3, .4); h = r.uniform(.16, .22)
    cube((w, h, h), (0, 0, H), p.iron, .04)
    for s in (1, -1): cube((.04, h * 1.08, h * 1.08), (s * w * .35, 0, H), p.fit, .01)
    if r.random() < .5: cyl(.04, .14, H, p.iron, 6, 0, r2=.005, x=-w / 2, rot=(0, -math.pi / 2, 0))
    if r.random() < .5: orb(.035, (0, -h / 2, H), p.gem, scale=(1, .5, 1))


def t_flail(r, p):
    grip(p, .22, .028, pommel="ball"); cyl(.035, .1, 0, p.fit, 8, .01)
    for i in range(5): ring(.028, .009, (0, 0, .14 + i * .05), p.iron, rot=(0, 0, (i % 2) * math.pi / 2), n=10, seg=1)
    z = .45; orb(r.uniform(.08, .11), (0, 0, z), p.iron)
    for i in range(10):
        a = i / 10 * math.tau; el = .5 if i % 2 else -.5
        d = Vector((math.cos(a) * math.cos(el), math.sin(a) * math.cos(el), math.sin(el)))
        o = cyl(.03, .06, 0, p.fit, 6, 0, r2=.004); o.location = Vector((0, 0, z)) + d * .08
        o.rotation_mode = "QUATERNION"; o.rotation_quaternion = Vector((0, 0, 1)).rotation_difference(d)


def t_spear(r, p):
    H = r.uniform(1.15, 1.3); B = .9; cyl(.026, H + B, -B, p.wood, 8, .01); cyl(.032, .05, -B, p.iron, 8, .01)
    cyl(.035, .08, H - .04, p.fit, 8, .01)
    k = r.random()
    if k < .5: flat(blade_pts(.3, .1, .35, "leaf", z0=H), .04, p.blade)
    elif k < .75: flat(blade_pts(.26, .08, .4, z0=H), .04, p.blade); cube((.22, .04, .04), (0, 0, H + .02), p.fit, .01)
    else:
        for x in (-.09, 0, .09): flat([(x - .02, H), (x + .02, H), (x, H + (.26 if x == 0 else .2))], .03, p.blade)
        cube((.24, .04, .04), (0, 0, H), p.fit, .01)
    if r.random() < .5: cube((.03, .02, .14), (.04, 0, H - .14), p.cloth, .006)


def t_javelin(r, p):
    H = r.uniform(.6, .7); B = .35; cyl(.02, H + B, -B, p.wood, 8, .008)
    flat(blade_pts(.18, .06, .4, r.choice(["straight", "leaf"]), z0=H), .03, p.blade)
    for i in range(2): cyl(.024, .03, -.05 + i * .06, p.cloth, 8, .006)


def t_halberd(r, p):
    H = r.uniform(1.15, 1.3); B = .9; cyl(.027, H + B, -B, p.wood, 8, .01); cyl(.032, .05, -B, p.iron, 8, .01)
    flat(blade_pts(.22, .06, .4, z0=H), .035, p.blade)
    z = H - .3
    if r.random() < .5: flat([(.02, z), (.24, z - .06), (.28, z + .12), (.24, z + .28), (.02, z + .22)], .04, p.blade)
    else: flat([(.02, z), (.18, z - .12), (.3, z + .02), (.2, z + .3), (.02, z + .22)], .04, p.blade)
    flat([(-.02, z + .04), (-.16, z + .12), (-.02, z + .18)], .035, p.iron)
    cube((.07, .07, .3), (0, 0, z + .11), p.fit, .015)


def t_scythe(r, p):
    H = r.uniform(1.2, 1.35); B = .75; cyl(.027, H + B, -B, r.choice([p.wood, p.grip]), 8, .01)
    cube((.09, .08, .1), (0, 0, H), p.fit, .02)
    L = r.uniform(.6, .8); pts = []
    for i in range(9):
        t = i / 8; pts.append((-L * t, H + .05 + .15 * math.sin(t * math.pi * .9)))
    pts2 = [(x, z - .12 * (1 - (i / 8) ** 1.5)) for i, (x, z) in enumerate(pts)]
    flat(pts + pts2[::-1][:-1], .035, p.blade)
    if r.random() < .5: cube((.04, .03, .4), (0, 0, -.2), p.cloth, .008)


def t_claws(r, p):
    cube((.12, .19, .08), (0, 0, -.02), p.grip, .025); cube((.13, .2, .03), (0, 0, .03), p.fit, .01)
    n = r.choice([3, 3, 4]); L = r.uniform(.24, .32)
    for i in range(n):
        y = (i - (n - 1) / 2) * .055
        flat([(-.016, .02), (.016, .02), (.02 + r.uniform(0, .03), L * .7), (0, L)], .016, p.blade, y=y)


def t_wand(r, p):
    L = r.uniform(.32, .4); cyl(.018, L, -.12, p.wood, 8, .006, r2=.012)
    cyl(.024, .04, -.12, p.fit, 8, .008)
    top = -.12 + L; k = r.random()
    if k < .3: orb(.045, (0, 0, top + .03), p.gem)
    elif k < .55:
        flat([(0, 0), (.02, .045), (.07, .05), (.03, .08), (.045, .13), (0, .1), (-.045, .13), (-.03, .08), (-.07, .05), (-.02, .045)], .03, p.gem, z=top - .01)
    elif k < .8: ring(.045, .01, (0, 0, top + .05), p.fit); orb(.025, (0, 0, top + .05), p.gem)
    else: cyl(.03, .1, top, p.gem, 6, .005, r2=.004)


def t_staff(r, p):
    H = r.uniform(1.15, 1.3); B = .38; cyl(.028, H + B, -B, p.wood, 8, .01, r2=.024); cyl(.034, .06, -B, p.fit, 8, .01)
    k = r.random()
    if k < .3:
        ring(.11, .018, (0, 0, H + .1), p.fit); orb(.065, (0, 0, H + .1), p.gem)
    elif k < .55:
        for i in range(3):
            a = i / 3 * math.tau; cyl(.018, .2, H - .04, p.wood, 6, .004, x=math.cos(a) * .03, y=math.sin(a) * .03, rot=(math.sin(a) * .35, -math.cos(a) * .35, 0))
        orb(.07, (0, 0, H + .12), p.gem)
    elif k < .8:
        cyl(.05, .12, H - .02, p.fit, 6, .01, r2=.03); cyl(.05, .22, H + .1, p.gem, 6, .01, r2=.005)
    else:
        flat([(0, 0), (.13, .12), (.15, .3), (.06, .38), (.08, .26), (.0, .14)], .04, p.wood, z=H - .02); orb(.055, (.06, 0, H + .2), p.gem)
    if r.random() < .5: cube((.035, .02, .18), (.035, 0, H - .16), p.cloth, .006)


def t_bow(r, p):
    """Upright: grip at the origin, limbs up and down (Blender z = Godot +Y), the limbs curving back to the string on Blender -y
    (= Godot +Z, toward the archer: Weapons.BuildKit keeps bows unturned and the hold puts +Z on the archer's side). Built in the
    x/z plane with the string on +x, then turned a quarter about z (2026-12-05 bow pass: the string used to face the hero's side).
    The string is its own material W_bowstring: the game hides it and draws a string that bends to the drawing hand (AvatarBow.cs)."""
    first = len(_wp)
    _t_bow_xz(r, p)
    turn = Matrix.Rotation(-math.pi / 2, 4, "Z")   # +x -> -y
    bpy.context.view_layer.update()                # matrix_world of the new parts (location / rotation set just now)
    for o in _wp[first:]: o.matrix_world = turn @ o.matrix_world


def _bowstring():
    m = bpy.data.materials.get("W_bowstring")
    if m: return m
    m = bpy.data.materials.new("W_bowstring"); m.use_nodes = True
    b = next(n for n in m.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    b.inputs["Base Color"].default_value = (.9, .87, .78, 1); b.inputs["Roughness"].default_value = .6
    return m


def _t_bow_xz(r, p):
    R = r.uniform(.42, .55); bend = r.uniform(.14, .22); n = 9
    for s in (1, -1):
        pts_o = []; pts_i = []
        for i in range(n + 1):
            t = i / n; z = s * (.06 + R * t); x = bend * math.sin(t * math.pi * .55) * (1 - .25 * t) + (.03 * t * t if r.random() < 0 else 0)
            th = .045 * (1 - .5 * t)
            pts_o.append((x + th / 2, z)); pts_i.append((x - th / 2, z))
        flat(pts_o + pts_i[::-1] if s > 0 else pts_i + pts_o[::-1], .04, p.wood)
        tip = Vector((bend * math.sin(math.pi * .55) * .75, 0, s * (.06 + R)))
        orb(.025, tuple(tip), p.fit)
    cube((.06, .05, .16), (0, 0, 0), p.grip, .015)
    tipx = bend * math.sin(math.pi * .55) * .75
    cyl(.006, 2 * (.06 + R), -(.06 + R), _bowstring(), 4, 0, x=tipx)
    if r.random() < .5: orb(.03, (-.03, 0, .08), p.gem, scale=(.6, 1, 1))   # on the belly, facing the target once turned


def t_crossbow(r, p):
    """stock along -z behind the grip, prod across x at the front."""
    cube((.07, .08, .62), (0, 0, .12), p.wood, .02); cube((.05, .07, .16), (0, .05, -.08), p.grip, .015)
    W = r.uniform(.28, .36); z = .4
    for s in (1, -1): flat([(0, z), (s * W, z - .08), (s * W, z - .05), (0, z + .04)], .04, p.iron if r.random() < .5 else p.wood)
    cyl(.004, 2 * W, z - .07, wm("f4efe0"), 4, 0, x=-W, rot=(0, math.pi / 2, 0))
    cube((.03, .03, .3), (0, -.05, .25), p.blade, .006); orb(.02, (0, -.05, .41), p.fit)


def tube_path(pts, r0, r1, m, n=8, y=0.0):
    """one smooth tapered tube through (x, z) points (whips, hooks, ropes)."""
    bm = bmesh.new(); rings = []; N = len(pts) - 1
    for i, (px, pz) in enumerate(pts):
        a = math.atan2(pts[min(i + 1, N)][0] - pts[max(i - 1, 0)][0], pts[min(i + 1, N)][1] - pts[max(i - 1, 0)][1])
        rr = r0 + (r1 - r0) * i / N; rg = []
        for k in range(n):
            t = k / n * math.tau; o = Matrix.Rotation(a, 3, "Y") @ Vector((math.cos(t) * rr, math.sin(t) * rr, 0))
            rg.append(bm.verts.new((px + o.x, y + o.y, pz + o.z)))
        rings.append(rg)
    for i in range(N):
        for k in range(n): bm.faces.new((rings[i][k], rings[i][(k + 1) % n], rings[i + 1][(k + 1) % n], rings[i + 1][k]))
    bm.faces.new(rings[0][::-1]); bm.faces.new(rings[-1])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    o = _o(bm, m)
    for f in o.data.polygons: f.use_smooth = True
    return o


def t_whip(r, p):
    """audit pass 1: one continuous tapered lash (was 14 thin two-colour bits that read as a dashed line)."""
    grip(p, .2, .03, pommel=r.choice(["ball", "ring"])); cyl(.038, .05, 0, p.fit, 10, .01)
    n = 16; cur = r.uniform(.05, .1); pts = []; x = 0.0; z = .05; ang = 0.0
    for i in range(n + 1):
        pts.append((x, z)); ang += cur; x += math.sin(ang) * .07; z += math.cos(ang) * .07
    tube_path(pts, .027, .009, r.choice([p.grip, p.wood]))
    for i in (4, 8, 12): orb(.027 * (1 - .66 * i / n) * 1.45, (pts[i][0], 0, pts[i][1]), p.fit, sub=1)
    orb(.02, (pts[-1][0], 0, pts[-1][1]), p.fit)


def pole_grip(p, B, r=.05):
    """the hand end of a big two-hander: wraps above the butt and a cap (audit pass 1: colossal axes / hammers had a bare stick end)."""
    for i in range(4): cyl(r * 1.12, .03, -B * .55 + i * .07, p.grip, 8, .008)
    cyl(r * 1.35, .07, -B - .04, p.fit, 8, .015); orb(r * 1.1, (0, 0, -B - .06), p.fit)


def t_colossal(r, p):
    L = r.uniform(1.55, 1.75); w = r.uniform(.32, .42)
    grip(p, .5, .042, pommel="gem"); crossguard(p, w * 2.0, r.choice(["bar", "wings", "drop"]), .12, .1)
    flat(blade_pts(L, w, .14, r.choice(["straight", "cleaver", "leaf"])), .1, p.blade)
    fuller(p, L * .6, z0=.12, w=w * .25)


def t_colossalaxe(r, p):
    H = 1.5; B = .55; cyl(.048, H + B, -B, p.wood, 8, .012); pole_grip(p, B, .048)
    z = H - .45
    for s in (1, -1): flat([(s * .04, z), (s * .5, z - .25), (s * .6, z + .2), (s * .5, z + .62), (s * .04, z + .42)], .09, p.blade)
    cube((.15, .15, .5), (0, 0, z + .2), p.iron, .03); orb(.06, (0, -.08, z + .2), p.gem, scale=(1, .6, 1))


def t_colossalhammer(r, p):
    H = 1.45; B = .55; cyl(.05, H + B, -B, p.wood, 8, .012); pole_grip(p, B, .05)
    w = r.uniform(.6, .75); h = r.uniform(.36, .45)
    cube((w, h, h), (0, 0, H), p.iron, .06)
    for s in (1, -1): cube((.06, h * 1.08, h * 1.08), (s * w * .36, 0, H), p.fit, .015)
    orb(.07, (0, -h / 2, H), p.gem, scale=(1, .5, 1))


# ---------------------------------------------------------------- new kinds (2026-12-05 pass 2): each draws one item-name family that
# the generic types only stood in for (a Tome showed a wand, a Chakram a kunai), plus chibi odd weapons (pan, broom, lute ...).
def _spikes(c, R, m, n=14, L=.06, r=.028):
    """cones all round a ball (fibonacci directions)."""
    for i in range(n):
        y = 1 - 2 * (i + .5) / n; rr = math.sqrt(1 - y * y); a = i * 2.39996
        d = Vector((math.cos(a) * rr, math.sin(a) * rr, y))
        o = cyl(r, L, 0, m, 6, 0, r2=.003); o.location = Vector(c) + d * R * .85
        o.rotation_mode = "QUATERNION"; o.rotation_quaternion = Vector((0, 0, 1)).rotation_difference(d)


def k_tome(r, p):
    """a spell book held by the spine (the spine runs along the hand at x = 0)."""
    cov = r.choice([p.cloth, p.grip, wm(r.choice(["7a2a3a", "2a3a7a", "3a5a2a", "4a2a6a", "6a4a2e"]), .7)])
    W, T_, H = r.uniform(.24, .3), r.uniform(.08, .11), r.uniform(.3, .36)
    cube((W, T_, H), (W / 2 - .02, 0, H / 2 - .06), cov, .02)
    cube((W - .03, T_ - .025, H - .03), (W / 2 - .005, 0, H / 2 - .06), wm("f4ecd4", .9), .006)
    cyl(T_ * .55, H, -.06, cov, 10, .01, x=-.02)                      # rounded spine
    for sx in (W - .035,):
        for sz in (-.045, H - .075): cube((.05, T_ + .012, .05), (sx, 0, sz), p.fit, .01)
    k = r.random(); z = H / 2 - .06; x = W / 2 - .01
    if k < .4:
        o = cyl(.055, .02, 0, p.fit, 14, .006, rot=(math.pi / 2, 0, 0)); o.location = (x, -T_ / 2 + .005, z)
        orb(.032, (x, -T_ / 2 - .02, z), p.gem, scale=(1, .55, 1))
    elif k < .7:
        flat([(0, -.07), (.025, -.02), (.07, 0), (.025, .02), (0, .07), (-.025, .02), (-.07, 0), (-.025, -.02)], .02, p.fit, y=-T_ / 2 - .004, x=x, z=z)
    else:
        orb(.05, (x, -T_ / 2, z), wm("f4f4f4", .4), scale=(1, .35, .7)); orb(.025, (x, -T_ / 2 - .016, z), p.gem, scale=(1, .4, 1))
    cube((.03, T_ + .02, .05), (W - .005, 0, z), p.fit, .008)          # clasp
    if r.random() < .6: cube((.025, .01, .14), (W * .4, T_ / 2 - .015, -.12), p.cloth, .004)   # ribbon bookmark


def k_orb(r, p):
    """a catalyst orb on a small cradle the hand closes on."""
    cyl(.035, .1, -.08, p.grip, 8, .01); cyl(.05, .03, .02, p.fit, 10, .01)
    R = r.uniform(.08, .1); z = .05 + R * .9
    orb(R, (0, 0, z), p.gem, sub=3)
    np_ = r.choice([3, 4])
    for i in range(np_):
        a = i / np_ * math.tau
        cyl(.012, R * 1.1, .04, p.fit, 6, .004, x=math.cos(a) * .035, y=math.sin(a) * .035, rot=(-math.sin(a) * .5, math.cos(a) * .5, 0))
    if r.random() < .6: ring(R * 1.45, .012, (0, 0, z), p.fit, rot=(r.uniform(.2, .6), 0, r.uniform(0, 1)), n=20)
    if r.random() < .4: ring(R * 1.3, .01, (0, 0, z), p.fit, rot=(math.pi / 2, .3, 0), n=20)


def k_scepter(r, p):
    L = r.uniform(.45, .55); cyl(.022, L, -.18, p.fit, 8, .008); cyl(.026, .16, -.16, p.grip, 8, .008)
    orb(.035, (0, 0, -.19), p.fit); top = -.18 + L
    for z in (top - .2, top - .02): cyl(.034, .03, z, p.fit, 10, .008)
    k = r.random()
    if k < .4:   # crown of prongs round a gem
        orb(.055, (0, 0, top + .07), p.gem)
        for i in range(5):
            a = i / 5 * math.tau
            cyl(.012, .11, top, p.fit, 6, .003, r2=.006, x=math.cos(a) * .03, y=math.sin(a) * .03, rot=(-math.sin(a) * .45, math.cos(a) * .45, 0))
    elif k < .7:  # winged
        orb(.05, (0, 0, top + .05), p.gem)
        for s in (1, -1): flat([(0, 0), (s * .1, .04), (s * .14, .12), (s * .06, .07)], .025, p.fit, z=top)
    else:        # star
        flat([(math.cos(a) * (.09 if i % 2 == 0 else .04), math.sin(a) * (.09 if i % 2 == 0 else .04)) for i, a in
              enumerate([math.pi / 2 + j * math.pi / 5 for j in range(10)])], .03, p.gem, z=top + .09)
        cyl(.03, .04, top, p.fit, 8, .008)


def k_seal(r, p):
    """a holy seal: a short handle and a big flat medallion (sun / cross / ring)."""
    cyl(.025, .2, -.16, p.grip, 8, .008); orb(.035, (0, 0, -.17), p.fit); cyl(.035, .04, .03, p.fit, 8, .01)
    z = .22; R = r.uniform(.11, .14)
    o = cyl(R, .035, 0, p.fit, 20, .01, rot=(math.pi / 2, 0, 0)); o.location = (0, .0175, z)
    o = cyl(R * .7, .045, 0, wm("f8f4e8", .4), 20, .01, rot=(math.pi / 2, 0, 0)); o.location = (0, .022, z)
    k = r.random()
    if k < .4:
        for i in range(12): a = i / 12 * math.tau; cube((.03, .03, .07), (math.cos(a) * R * 1.15, 0, z + math.sin(a) * R * 1.15), p.fit, .006, rot=(0, -a + math.pi / 2, 0))
    elif k < .75:
        cube((.04, .05, R * 1.3), (0, -.01, z), p.gem, .008); cube((R * 1.0, .05, .04), (0, -.01, z + .02), p.gem, .008)
    else:
        ring(R * .45, .014, (0, -.02, z), p.gem); orb(.03, (0, -.02, z), p.gem)


def k_bonewand(r, p):
    bone = wm(r.choice(["eee4c8", "e0d4b0", "f4ecd8"]), .6)
    L = r.uniform(.34, .42); cyl(.016, L, -.12, bone, 8, .006)
    for z in (-.12, -.02, .08, .18): orb(.026, (0, 0, z), bone, scale=(1, 1, .8), sub=1)
    cyl(.022, .1, -.1, p.grip, 8, .006); top = -.12 + L
    orb(.055, (0, 0, top + .04), bone, scale=(1, .95, 1.05)); cube((.06, .04, .035), (0, -.015, top - .01), bone, .01)
    for s in (1, -1): orb(.016, (s * .022, -.045, top + .045), p.gem if r.random() < .6 else wm("26222a", .5), sub=1)


def k_crook(r, p):
    H = r.uniform(1.1, 1.25); B = .38; cyl(.026, H + B, -B, p.wood, 8, .01); cyl(.032, .06, -B, p.fit, 8, .01)
    R = r.uniform(.1, .13); pts = [(R - R * math.cos(t), H + R * math.sin(t)) for t in [i / 10 * math.pi * 1.15 for i in range(11)]]
    tube_path([(-x, z) for x, z in pts], .026, .02, p.wood if r.random() < .6 else p.fit)
    orb(.03, (-pts[-1][0], 0, pts[-1][1]), p.fit)
    for z in (H - .1, H - .02): cyl(.032, .025, z, p.fit, 8, .006)
    if r.random() < .5:   # little lantern on the hook
        hx = -2 * R; cyl(.004, .08, H + R - .1, p.iron, 4, 0, x=hx)
        cube((.07, .07, .09), (hx, 0, H + R - .15), p.gem, .015); cube((.085, .085, .02), (hx, 0, H + R - .1), p.iron, .006)
    elif r.random() < .5: cube((.03, .02, .16), (.03, 0, H - .16), p.cloth, .006)


def k_skullstaff(r, p):
    H = r.uniform(1.1, 1.25); B = .38; cyl(.027, H + B, -B, r.choice([p.wood, p.grip]), 8, .01); cyl(.033, .06, -B, p.fit, 8, .01)
    bone = wm("eee4c8", .6); z = H + .1
    orb(.1, (0, 0, z), bone, scale=(1, .95, 1)); cube((.1, .08, .06), (0, -.02, z - .09), bone, .02)
    for s in (1, -1): orb(.028, (s * .04, -.08, z + .005), p.gem, sub=1)
    orb(.012, (0, -.095, z - .04), wm("26222a"), sub=1)
    if r.random() < .5:
        for s in (1, -1):
            o = cyl(.03, .14, 0, bone, 8, .006, r2=.004, rot=(0, s * .9, 0)); o.location = (s * .07, 0, z + .04)
    if r.random() < .5:
        for i in range(3): cube((.05, .012, .1), (.04 * (i - 1), .0, z - .17), p.cloth, .004, rot=(0, (i - 1) * .3, 0))


def k_quarterstaff(r, p):
    """a plain fighting staff held in the middle third (both ends banded)."""
    A = .8; B = .85; cyl(.03, A + B, -B, p.wood, 10, .01)
    for z in (-B, -B + .06, A - .06, A - .0): cyl(.036, .035, z - .017, p.fit, 10, .008)
    for i in range(4): cyl(.034, .025, -.06 + i * .045, p.grip, 10, .006)
    if r.random() < .5:
        for z in (-B + .2, A - .2): cyl(.034, .02, z, p.cloth, 10, .005)


def k_club(r, p):
    H = r.uniform(.6, .72); B = .14
    cyl(.035, B + .1, -B, p.grip, 8, .01); o = cyl(.04, H, -.04, p.wood, 9, .02, r2=.095)
    orb(.096, (0, 0, H - .04), p.wood, scale=(1, 1, .7))
    spiked = r.random() < .55
    for i in range(r.choice([6, 9, 12]) if spiked else 3):
        a = i * 2.4; z = .15 + (H - .25) * ((i * .37) % 1)
        rr = .04 + (.095 - .04) * (z + .04) / H
        if spiked:
            o = cyl(.022, .06, 0, p.iron, 6, 0, r2=.003); o.location = (math.cos(a) * rr, math.sin(a) * rr, z)
            o.rotation_euler = (-math.sin(a) * math.pi / 2, math.cos(a) * math.pi / 2, 0)
        else: orb(.03, (math.cos(a) * rr * .85, math.sin(a) * rr * .85, z), p.wood, sub=1)
    if r.random() < .5: cyl(.07, .04, H * .4, p.iron, 10, .01, r2=.075)


def k_morningstar(r, p):
    H = r.uniform(.5, .6); B = .2; cyl(.027, H + B, -B, p.wood, 8, .01); orb(.04, (0, 0, -B), p.fit)
    for i in range(3): cyl(.03, .02, -B + .04 + i * .05, p.grip, 8, .005)
    R = r.uniform(.1, .12); z = H + R * .7; orb(R, (0, 0, z), p.iron, sub=2)
    cyl(.045, .06, H - .04, p.fit, 8, .01)
    _spikes((0, 0, z), R, p.fit, n=r.choice([14, 18]), L=r.uniform(.07, .1), r=.03)


def k_bellhammer(r, p):
    H = r.uniform(.6, .7); B = .25; cyl(.028, H + B, -B, p.wood, 8, .01); orb(.04, (0, 0, -B), p.fit)
    w = .14; bell = p.fit
    for s in (1, -1):
        o = cyl(.05, w, 0, bell, 12, .01, r2=.1 if s > 0 else .07, rot=(0, s * math.pi / 2, 0)); o.location = (0, 0, H)
    orb(.06, (0, 0, H), bell); orb(.025, (w + .02, 0, H), p.iron)
    ring(.03, .01, (0, 0, H + .07), p.iron, rot=(0, 0, math.pi / 2))


def k_glaive(r, p):
    """a pole with one big curved single-edged blade on top."""
    H = r.uniform(1.1, 1.25); B = .85; cyl(.027, H + B, -B, p.wood, 8, .01); cyl(.032, .05, -B, p.iron, 8, .01)
    cube((.06, .06, .12), (0, 0, H - .02), p.fit, .015)
    L = r.uniform(.42, .55); flat(blade_pts(L, r.uniform(.12, .16), kind="curved", r=r.uniform(.08, .14), z0=H + .02), .04, p.blade)
    if r.random() < .6: flat([(-.03, H + .05), (-.13, H + .12), (-.03, H + .14)], .03, p.iron)
    if r.random() < .5: cube((.03, .02, .16), (.04, 0, H - .18), p.cloth, .006)


def k_lance(r, p):
    """a tournament lance: a long cone with a big vamplate over the hand."""
    L = r.uniform(1.45, 1.6); B = .45
    cyl(.03, B, -B, p.grip, 8, .01); cyl(.045, .05, -B - .03, p.fit, 8, .01)
    cyl(.17, .1, .02, p.fit, 16, .02, r2=.06)                       # vamplate
    cyl(.07, L, .1, p.wood if r.random() < .5 else p.blade, 12, .01, r2=.012)
    for i in range(4):                                             # stripes
        z = .25 + i * .3; rr = .07 - (.058) * (z - .1) / L
        cyl(rr + .006, .07, z, p.cloth, 12, .006, r2=rr - .006 + .006)
    orb(.02, (0, 0, .1 + L), p.fit)


def k_partisan(r, p):
    H = r.uniform(1.15, 1.3); B = .9; cyl(.026, H + B, -B, p.wood, 8, .01); cyl(.032, .05, -B, p.iron, 8, .01)
    cyl(.035, .08, H - .04, p.fit, 8, .01)
    flat([(-.06, H), (.06, H), (.02, H + .32), (0, H + .4), (-.02, H + .32)], .04, p.blade)
    k = r.random()
    if k < .5:
        for s in (1, -1): flat([(s * .03, H), (s * .17, H - .04), (s * .13, H + .05), (s * .04, H + .1)], .035, p.blade)
    else:
        for s in (1, -1): flat([(s * .03, H + .02), (s * .15, H + .1), (s * .17, H + .2), (s * .06, H + .1)], .035, p.fit)
    if r.random() < .5: cube((.04, .02, .18), (.04, 0, H - .16), p.cloth, .006)


def k_kris(r, p):
    grip(p, .12, .022, pommel=r.choice(["ball", "gem"])); cube((.13, .05, .05), (.02, 0, -.025), p.fit, .015)
    flat(blade_pts(r.uniform(.3, .36), .07, .2, "wavy"), .035, p.blade)


def k_stiletto(r, p):
    grip(p, .13, .02, pommel="ball"); o = cyl(.05, .02, -.02, p.fit, 12, .006)
    L = r.uniform(.3, .36); cyl(.016, L, 0, p.blade, 4, .002, r2=.002)


def k_seax(r, p):
    grip(p, .13, .026, wraps=False, pommel=r.choice(["disc", "ball"])); cyl(.032, .02, -.02, p.fit, 8, .006)
    flat(blade_pts(r.uniform(.3, .38), r.uniform(.07, .09), kind=r.choice(["tanto", "cleaver"])), .035, p.blade)


def k_chakram(r, p):
    """a war quoit: a sharp ring with a grip bar across its middle (the hand closes on the bar)."""
    R = r.uniform(.2, .25)
    ring(R, .02, (0, 0, 0), p.blade, n=24)
    nt = r.choice([8, 12])
    for i in range(nt):
        a = i / nt * math.tau
        flat([(0, 0), (.05, .0), (.0, .07)], .02, p.edge if p.el else p.blade, rot=(0, -a, 0), x=math.cos(a) * R * .92, z=math.sin(a) * R * .92)
    cube((R * 2 - .02, .035, .045), (0, 0, 0), p.grip, .012)
    for s in (1, -1): cube((.04, .045, .06), (s * R * .55, 0, 0), p.fit, .01)


def k_katar(r, p):
    """a punch dagger: an H-shaped grip (the bar across at the origin) and a broad triangle blade straight on."""
    for s in (1, -1): cube((.025, .035, .2), (s * .065, 0, -.04), p.fit, .008)
    cyl(.022, .13, 0, p.grip, 8, .006, x=-.065, rot=(0, math.pi / 2, 0)); cube((.16, .045, .03), (0, 0, .07), p.fit, .01)
    L = r.uniform(.3, .38); flat([(-.065, .08), (.065, .08), (.02, .08 + L * .8), (0, .08 + L), (-.02, .08 + L * .8)], .035, p.blade)
    if r.random() < .5: fuller(p, L * .6, z0=.12, w=.015)


def k_knuckles(r, p):
    """knuckle dusters with short studs (the fist round the origin, studs forward along z)."""
    cube((.06, .2, .05), (0, 0, .04), p.fit, .02)
    for i in range(4):
        y = -.075 + i * .05; ring(.022, .008, (0, y, .0), p.fit, rot=(0, 0, math.pi / 2), n=10)
        if r.random() < .8: cyl(.02, .05, .06, p.blade, 6, .0, r2=.004, y=y)
    cube((.04, .17, .03), (-.03, 0, -.03), p.fit, .01)


def k_labrys(r, p):
    """a double-headed crescent axe on a long haft."""
    H = r.uniform(1.05, 1.2); B = .4; cyl(.038, H + B, -B, p.wood, 8, .012); cyl(.045, .06, -B, p.fit, 8, .01)
    z = H - .25; W = r.uniform(.36, .44); n = 9
    for s in (1, -1):
        pts = [(s * .04, z - .12)] + [(s * (W - .12 * (1 - math.sin(t * math.pi))), z - .27 + .54 * t) for t in [i / n for i in range(n + 1)]] + [(s * .04, z + .12)]
        flat(pts if s > 0 else pts[::-1], .06, p.blade)
    cube((.1, .1, .32), (0, 0, z), p.iron, .02); orb(.04, (0, -.055, z), p.gem, scale=(1, .5, 1))
    cyl(.03, .12, H - .05, p.iron, 6, 0, r2=.006)


def k_cleaver(r, p):
    grip(p, .14, .026, wraps=False, pommel="disc"); cyl(.032, .03, -.02, p.fit, 8, .006)
    W = r.uniform(.15, .2); L = r.uniform(.3, .36)
    flat([(-.025, 0), (W, -.01), (W + .01, L), (-.025, L), (-.04, L * .5)], .03, p.blade)
    o = cyl(.022, .04, 0, wm("26222a"), 10, .004, rot=(math.pi / 2, 0, 0)); o.location = (W * .78, .02, L * .84)
    cube((.02, .036, L * .9), (-.02, 0, L * .5), p.edge if p.el else p.iron, .004)


def k_hatchet(r, p):
    H = r.uniform(.4, .48); B = .1; cyl(.027, H + B, -B, p.wood, 8, .01); cyl(.032, .04, -B, p.fit, 8, .01)
    z = H - .15
    flat([(.02, z - .02), (.15, z - .07), (.19, z + .06), (.15, z + .18), (.02, z + .12)], .04, p.blade)
    cube((.06, .06, .18), (0, 0, z + .05), p.iron, .012)
    if r.random() < .6: flat([(-.02, z + .02), (-.09, z + .05), (-.02, z + .1)], .035, p.iron)


def k_crescent(r, p):
    """a pole with a crescent moon blade on top (Crescent, Sickle Staff)."""
    H = r.uniform(1.15, 1.3); B = .75; cyl(.027, H + B, -B, p.wood, 8, .01); cyl(.034, .06, -B, p.fit, 8, .01)
    cube((.08, .07, .08), (0, 0, H), p.fit, .02)
    R = r.uniform(.24, .3); n = 12; outer = []; inner = []
    for i in range(n + 1):
        t = math.pi * (.08 + .84 * i / n)
        outer.append((-math.cos(t) * R, H + .04 + (1 - math.sin(t)) * R * 1.1))
        inner.append((-math.cos(t) * R * .78, H + .04 + R * .4 + (1 - math.sin(t)) * R * .75))
    flat(outer + inner[::-1], .035, p.blade)
    orb(.04, (0, -.04, H + .02), p.gem, scale=(1, .6, 1))


def k_harpoon(r, p):
    H = r.uniform(.6, .7); B = .45; cyl(.022, H + B, -B, p.wood, 8, .008); cyl(.026, .05, H - .03, p.iron, 8, .008)
    flat([(-.03, H + .02), (.03, H + .02), (0, H + .2)], .03, p.blade)
    for s in (1, -1): flat([(s * .01, H + .06), (s * .07, H + .0), (s * .02, H + .1)], .025, p.blade)
    ring(.045, .01, (0, 0, -.3), wm("d8b878", .9), rot=(0, 0, 0), n=12); ring(.04, .01, (0, 0, -.33), wm("d8b878", .9), n=12)


def k_handcrossbow(r, p):
    """a pistol crossbow: grip at the origin, stock forward along +z."""
    cube((.045, .055, .3), (0, .0, .12), p.wood, .015); cube((.04, .05, .12), (0, .03, -.04), p.grip, .012, rot=(.35, 0, 0))
    W = r.uniform(.16, .2); z = .25
    for s in (1, -1): flat([(0, z), (s * W, z - .05), (s * W, z - .03), (0, z + .025)], .03, p.iron)
    cyl(.003, 2 * W, z - .045, wm("f4efe0"), 4, 0, x=-W, rot=(0, math.pi / 2, 0))
    cube((.02, .02, .16), (0, -.04, .18), p.blade, .004); cube((.03, .03, .03), (0, -.04, .27), p.fit, .006)


def k_repeater(r, p):
    t_crossbow(r, p)
    cube((.07, .1, .2), (0, -.1, .2), p.wood, .015); cube((.075, .105, .03), (0, -.1, .31), p.fit, .008)
    cyl(.012, .14, .26, p.iron, 6, .003, y=-.16, rot=(math.pi / 2 * .0, 0, 0))


def k_falchion(r, p):
    grip(p, .17, pommel=r.choice(["ball", "disc"])); crossguard(p, r.uniform(.22, .3), r.choice(["bar", "curl"]))
    L = r.uniform(.72, .85); w = r.uniform(.1, .12)
    pts = [(-w / 2, 0), (w / 2, 0), (w * .75, L * .75), (w * .5, L * .95), (-w / 2 + .01, L), (-w / 2, L * .85)]
    flat(pts, .045, p.blade)


def k_estoc(r, p):
    grip(p, .26, .025, pommel="disc"); crossguard(p, .3, r.choice(["bar", "curl"]), .045, .04)
    for s in (1, -1): ring(.05, .01, (s * .03, 0, -.06), p.fit, rot=(0, 0, math.pi / 2), n=12)
    L = r.uniform(.8, .88); cyl(.024, L, 0, p.blade, 4, .003, r2=.003)


def k_flamberge(r, p):
    L = r.uniform(1.25, 1.45); w = r.uniform(.15, .2)
    grip(p, .38, .034, pommel=r.choice(["ball", "gem"])); crossguard(p, r.uniform(.5, .62), r.choice(["bar", "curl"]), .09, .08)
    cube((w * .8, .07, .2), (0, 0, .1), p.blade, .02)
    for s in (1, -1): flat([(s * w * .4, .17), (s * w * .9, .2), (s * w * .4, .24)], .05, p.fit)
    flat(blade_pts(L - .2, w, .1, "wavy", z0=.2), .06, p.blade)


def k_executioner(r, p):
    L = r.uniform(1.1, 1.3); w = r.uniform(.24, .3)
    grip(p, .36, .036, pommel="disc"); crossguard(p, w * 1.6, "bar", .09, .08)
    flat([(-w / 2, 0), (w / 2, 0), (w / 2 + .02, L), (-w / 2 - .02, L)], .065, p.blade)
    o = cyl(.035, .08, 0, wm("26222a"), 12, .005, rot=(math.pi / 2, 0, 0)); o.location = (0, .04, L - .12)
    if r.random() < .6: fuller(p, L * .6, z0=.1, w=w * .15)


# odd weapons (weapons.json types pan, broom, torch, spade, pitchfork, fish, cittern, anchor, lamppost, chair, ladder, door): the hand at the
# origin, the heavy end up +z, sizes as the kit odd_* models
def k_pan(r, p):
    cyl(.025, .3, -.06, p.grip if r.random() < .5 else p.wood, 8, .01); orb(.03, (0, 0, -.07), p.fit)
    R = r.uniform(.13, .16); z = .28 + R
    o = cyl(R, .04, 0, wm(r.choice(["3a3a42", "26222a", "5c6470"]), .5, .4), 18, .015, rot=(math.pi / 2, 0, 0)); o.location = (0, .02, z)
    o = cyl(R * .85, .02, 0, wm("4a4a52", .4, .5), 18, .004, rot=(math.pi / 2, 0, 0)); o.location = (0, -.01, z)
    if r.random() < .4:   # an egg
        o = cyl(R * .45, .01, 0, wm("f8f8f0"), 14, .004, rot=(math.pi / 2, 0, 0)); o.location = (0, -.02, z)
        orb(.03, (0, -.035, z), wm("f2b840"), scale=(1, .5, 1))


def k_broom(r, p):
    cyl(.022, 1.3, -.2, p.wood, 8, .008)
    straw = wm(r.choice(["e8c870", "d8b060", "c8a050"]), .9); z = 1.05
    cyl(.05, .38, z, straw, 12, .01, r2=.13); cyl(.055, .04, z + .02, wm("8a2a3a"), 10, .006); cyl(.058, .03, z + .1, wm("8a2a3a"), 10, .006)
    if r.random() < .5: cube((.03, .02, .12), (.03, 0, z - .1), p.cloth, .005)


def k_torch(r, p):
    cyl(.026, .62, -.09, p.wood, 8, .008, r2=.034)
    for z in (.42, .48): cyl(.04, .04, z, wm("d8b878", .9), 8, .008)
    flame_o = wm("ff8a2a", .5, 0, 3.0); flame_y = wm("ffe060", .5, 0, 3.0)
    cyl(.055, .1, .53, p.iron, 8, .01, r2=.06)
    orb(.075, (0, 0, .67), flame_o, scale=(1, 1, 1.4)); orb(.045, (0, 0, .7), flame_y, scale=(1, 1, 1.4))
    cyl(.035, .12, .73, flame_o, 6, 0, r2=.004)


def k_spade(r, p):
    cyl(.024, 1.0, -.25, p.wood, 8, .008); cube((.14, .035, .03), (0, 0, -.33), p.wood, .01)
    for s in (1, -1): cyl(.015, .1, -.33, p.wood, 6, .004, x=s * .06, rot=(0, -s * .3, 0))
    W = r.uniform(.17, .21); z = .72
    cyl(.034, .08, z - .04, p.iron, 8, .008)
    flat([(-W / 2, z), (W / 2, z), (W / 2, z + .2), (0, z + .3), (-W / 2, z + .2)] if r.random() < .5 else
         [(-W / 2, z), (W / 2, z), (W / 2, z + .28), (-W / 2, z + .28)], .025, p.iron)


def k_pitchfork(r, p):
    cyl(.024, 1.65, -.8, p.wood, 8, .008); z = .85
    cube((.26, .04, .04), (0, 0, z), p.iron, .01); cyl(.03, .06, z - .05, p.iron, 8, .008)
    n = r.choice([2, 3, 4]); W = .26
    for i in range(n):
        x = -W / 2 + .02 + (W - .04) * i / max(n - 1, 1)
        cyl(.012, .34, z, p.iron, 6, .003, r2=.004, x=x)


def k_fish(r, p):
    sk, belly = r.choice([("4a7ab0", "e4ecf4"), ("6a8a9a", "f0f0f0"), ("e08a6a", "f8e4d8"), ("8ac8e8", "f0f8ff"), ("c0a040", "f4ecd0")])
    skin = wm(sk, .4, .3); bel = wm(belly, .5)
    L = r.uniform(.85, 1.0); z = .07 + L / 2
    orb(.15, (0, 0, z), skin, scale=(1.0, .7, L / .3 * .95))
    orb(.13, (0, -.02, z - .02), bel, scale=(.95, .55, L / .3 * .85))
    flat([(0, .12), (.13, -.06), (.05, .02), (0, -.02), (-.05, .02), (-.13, -.06)], .03, skin)      # tail (held)
    flat([(0, 0), (.09, .1), (0, .2)], .02, skin, x=.12, z=z - .05); flat([(0, 0), (-.09, .1), (0, .2)], .02, skin, x=-.12, z=z - .05)
    cube((.02, .09, .2), (0, .09, z), skin, .01)   # back fin
    for s in (1, -1): orb(.035, (s * .1, -.04, z + L * .36), wm("f8f8f8"), sub=1); orb(.018, (s * .12, -.05, z + L * .36), wm("1a1a20"), sub=1)
    if r.random() < .3: orb(.16, (0, 0, z), wm("cfefff", .2, 0, .3), scale=(1.06, .76, L / .3 * 1.0))   # frozen in ice


def k_cittern(r, p):
    """a lute swung by its neck: pegbox at the hand, round body at the top."""
    wood = p.wood; dark = wm("3a2a22", .7)
    cube((.06, .04, .52), (0, 0, .02), wood, .01); cube((.05, .045, .5), (0, -.006, .03), dark, .006)
    cube((.07, .05, .14), (0, .02, -.29), wood, .015, rot=(.35, 0, 0))
    for i in range(3):
        for s in (1, -1): cyl(.01, .04, -.25 - i * .04, p.fit, 6, .002, x=s * .035, rot=(0, s * math.pi / 2, 0))
    orb(.2, (0, .02, .52), wood, scale=(1, .45, 1.15)); orb(.17, (0, -.035, .52), wm("e8c088", .6), scale=(1, .12, 1.05))
    o = cyl(.045, .02, 0, dark, 14, .004, rot=(math.pi / 2, 0, 0)); o.location = (0, -.045, .55)
    cube((.1, .03, .025), (0, -.05, .38), dark, .006)
    for x in (-.015, 0, .015): cube((.004, .004, .62), (x, -.05, .1), wm("f4efe0"), 0)


def k_anchor(r, p):
    iron = wm(r.choice(["5c6470", "3a3a42", "6a7a7a"]), .5, .5)
    ring(.07, .02, (0, 0, -.1), iron, n=14); cyl(.04, 1.15, -.04, iron, 10, .01)
    cube((.5, .06, .06), (0, 0, .12), iron, .02)                     # stock
    R = r.uniform(.5, .62); n = 10; top = 1.15; low = top - R * .6   # the crown at the far end, arms curving back towards the hand
    pts = [(-math.cos(t) * R, low + math.sin(t) * R * .6) for t in [i / n * math.pi for i in range(n + 1)]]
    tube_path(pts, .05, .05, iron); orb(.07, (0, 0, top), iron)
    for s in (1, -1): flat([(s * R, low + .02), (s * (R + .13), low + .14), (s * (R + .02), low - .16), (s * (R - .12), low + .1)], .06, iron)
    if r.random() < .5:
        for i in range(3): orb(.04, (.06 * (i - 1), -.03, .5 + i * .2), wm("4a8a5a", .9), scale=(1.2, .5, 1.4))   # weed


def k_lamppost(r, p):
    iron = wm(r.choice(["26222a", "3a4a3a", "2a2a40"]), .45, .5)
    cube((.22, .22, .12), (0, 0, -.6), iron, .03); cyl(.035, 2.0, -.6, iron, 10, .01)
    for z in (-.4, .4, 1.0): cyl(.05, .04, z, iron, 10, .01)
    glass = wm("ffe8a0", .2, 0, 2.5); z = 1.4
    cube((.2, .2, .04), (0, 0, z), iron, .01); cube((.16, .16, .2), (0, 0, z + .12), glass, .02)
    for sx in (1, -1):
        for sy in (1, -1): cube((.02, .02, .22), (sx * .09, sy * .09, z + .12), iron, .004)
    cyl(.13, .08, z + .22, iron, 4, .01, r2=.02, rot=(0, 0, math.pi / 4)); orb(.03, (0, 0, z + .32), iron)


def k_chair(r, p):
    wood = r.choice([p.wood, wm(r.choice(["a0663a", "6e4a2e", "c89a60"]), .75)])
    n0 = len(_wp)
    cube((.06, .06, .14), (-.16, -.15, .03), p.grip, .015)   # the hand closes on a wrapped front leg (audit: the origin was air)
    for sx in (1, -1):
        for sy in (1, -1): cube((.045, .045, .48), (sx * .16, sy * .15, .2), wood, .01)
    cube((.42, .4, .06), (0, 0, .47), wood, .015)
    if r.random() < .5: cube((.38, .36, .05), (0, 0, .51), p.cloth, .02)
    hb = r.uniform(.5, .7)
    for sx in (1, -1): cube((.045, .045, hb), (sx * .16, .17, .5 + hb / 2), wood, .01)
    cube((.4, .05, .08), (0, .17, .5 + hb), wood, .015)
    for i in range(3): cube((.04, .03, hb - .1), (-.08 + .08 * i, .17, .5 + hb / 2), wood, .008)
    for o in _wp[n0:]: o.location = o.location + Vector((.16, .15, 0))   # that leg's foot to the origin


def k_ladder(r, p):
    wood = p.wood; L = r.uniform(2.3, 2.6); B = .55
    for s in (1, -1): cube((.05, .06, L), (s * .22, 0, L / 2 - B), wood, .012)
    for i in range(int((L - .2) / .3)): cyl(.022, .46, -.3 + i * .3, wood, 8, .005, x=-.23, rot=(0, math.pi / 2, 0))
    if r.random() < .5:
        for s in (1, -1): cyl(.03, .1, L - B, p.iron, 6, 0, r2=.005, x=s * .22)


def k_door(r, p):
    wood = r.choice([p.wood, wm(r.choice(["8a5a34", "6e4a2e", "a0663a"]), .8)])
    H = r.uniform(1.8, 1.95); W = .62
    for i in range(4): cube((.08, W / 4 - .008, H), (.02, -W / 2 + W / 8 + i * W / 4, H / 2 - .06), wood, .01)
    for z in (.2, H - .35):
        cube((.025, W, .08), (-.035, 0, z), p.iron, .008)
        for y in (-.25, 0, .25): orb(.018, (-.05, y, z), p.iron, sub=1)
    ring(.05, .012, (-.06, -.18, H / 2), p.iron, rot=(0, 0, math.pi / 2), n=14)
    if r.random() < .4: cube((.03, .12, .06), (-.03, .0, H * .75), wm("26222a"), .006)   # peep slot


# kind -> (builder, variants, element share, game type, item-name pools it draws: [] = every pool of the type)
KINDS = {"tome": (k_tome, 8, .5, "wand", ["Tome"]), "orb": (k_orb, 6, .6, "wand", ["Orb"]),
         "scepter": (k_scepter, 6, .5, "wand", ["Scepter", "Rod", "Rune Rod"]), "seal": (k_seal, 5, .4, "wand", ["Sacred Seal", "Hallowed Seal"]),
         "bonewand": (k_bonewand, 4, .3, "wand", ["Bone Wand"]),
         "crook": (k_crook, 5, .3, "staff", ["Crook", "Crozier"]), "skullstaff": (k_skullstaff, 5, .4, "staff", ["Skull Staff"]),
         "quarterstaff": (k_quarterstaff, 4, .2, "staff", ["Quarterstaff"]),
         "club": (k_club, 6, .2, "mace", ["Club", "Spiked Club"]), "morningstar": (k_morningstar, 6, .3, "mace", ["Morningstar"]),
         "bellhammer": (k_bellhammer, 4, .2, "mace", ["Bell Hammer"]),
         "glaive": (k_glaive, 6, .35, "spear", ["Glaive", "Bardiche", "War Scythe"]), "lance": (k_lance, 5, .3, "spear", ["Lance"]),
         "partisan": (k_partisan, 5, .3, "spear", ["Partisan", "Winged Spear"]),
         "kris": (k_kris, 4, .4, "dagger", ["Kris"]), "stiletto": (k_stiletto, 4, .3, "dagger", ["Stiletto"]),
         "seax": (k_seax, 4, .2, "dagger", ["Seax", "Knife"]),
         "chakram": (k_chakram, 6, .5, "kunai", ["Chakram"]),
         "katar": (k_katar, 5, .4, "claws", ["Katar"]), "knuckles": (k_knuckles, 4, .3, "claws", ["Knuckles"]),
         "labrys": (k_labrys, 5, .4, "greataxe", ["Labrys"]),
         "cleaver": (k_cleaver, 4, .2, "axe", ["Cleaver"]), "hatchet": (k_hatchet, 5, .2, "axe", ["Hatchet"]),
         "crescent": (k_crescent, 5, .5, "scythe", ["Crescent", "Sickle Staff"]),
         "harpoon": (k_harpoon, 4, .3, "javelin", ["Harpoon"]),
         "handcrossbow": (k_handcrossbow, 4, .2, "crossbow", ["Hand Crossbow"]), "repeater": (k_repeater, 4, .2, "crossbow", ["Repeater"]),
         "falchion": (k_falchion, 5, .3, "sword", ["Falchion"]), "estoc": (k_estoc, 4, .3, "sword", ["Estoc", "Cathedral Estoc"]),
         "flamberge": (k_flamberge, 5, .5, "greatsword", ["Flamberge"]),
         "executioner": (k_executioner, 4, .3, "greatsword", ["Executioner", "Great Cleaver"]),
         "pan": (k_pan, 5, 0, "pan", []), "broom": (k_broom, 4, 0, "broom", []), "torch": (k_torch, 4, 0, "torch", []),
         "spade": (k_spade, 4, 0, "spade", []), "pitchfork": (k_pitchfork, 4, 0, "pitchfork", []), "fish": (k_fish, 6, 0, "fish", []),
         "cittern": (k_cittern, 4, 0, "cittern", []), "anchor": (k_anchor, 4, 0, "anchor", []), "lamppost": (k_lamppost, 3, 0, "lamppost", []),
         "chair": (k_chair, 4, 0, "chair", []), "ladder": (k_ladder, 3, 0, "ladder", []), "door": (k_door, 4, 0, "door", [])}


def game_type(kind):
    return KINDS[kind][3] if kind in KINDS else kind


# type -> (builder, variants, element share): ~250 weapons
TYPES = {"sword": (t_sword, 18, .45), "greatsword": (t_greatsword, 14, .45), "katana": (t_katana, 10, .3), "rapier": (t_rapier, 8, .3),
         "scimitar": (t_scimitar, 8, .3), "dagger": (t_dagger, 12, .35), "kunai": (t_kunai, 6, .3), "axe": (t_axe, 12, .3),
         "greataxe": (t_greataxe, 10, .35), "mace": (t_mace, 12, .3), "warhammer": (t_warhammer, 10, .3), "flail": (t_flail, 8, .25),
         "spear": (t_spear, 12, .3), "javelin": (t_javelin, 6, .3), "halberd": (t_halberd, 8, .3), "scythe": (t_scythe, 8, .35),
         "claws": (t_claws, 8, .35), "wand": (t_wand, 14, .6), "staff": (t_staff, 14, .6), "bow": (t_bow, 12, .35),
         "crossbow": (t_crossbow, 8, .25), "whip": (t_whip, 6, .3), "colossal": (t_colossal, 6, .5), "colossalaxe": (t_colossalaxe, 4, .5),
         "colossalhammer": (t_colossalhammer, 4, .5)}
ELS = ["ember", "frost", "storm", "verdant", "shadow", "sun"]


def variants(only=None):
    """[(name, type, builder, seed, element)] for every weapon (stable)."""
    out = []
    every = [(t, v[0], v[1], v[2]) for t, v in TYPES.items()] + [(k, v[0], v[1], v[2]) for k, v in KINDS.items()]
    for t, fn, n, share in every:
        if only and t not in (only if isinstance(only, (list, tuple)) else [only]): continue
        for i in range(n):
            seed = sum(map(ord, t)) * 1000 + i; r = random.Random(seed)
            el = r.choice(ELS) if r.random() < share else ""
            out.append((f"kcw_{t}_{i:02d}" + (f"_{el}" if el else ""), t, fn, seed, el))
    return out


def _scene():
    sc = bpy.data.scenes.get("KC_Weapons") or bpy.data.scenes.new("KC_Weapons")
    bpy.context.window.scene = sc
    for o in list(sc.objects): bpy.data.objects.remove(o, do_unlink=True)
    return sc


def make(name, fn, seed, el):
    """builds one weapon and joins it into one object (modifiers applied, flat-shaded except orbs)."""
    global _wp
    _wp = []
    r = random.Random(seed); p = WP(random.Random(seed + 7), el)
    fn(r, p)
    dg = bpy.context.evaluated_depsgraph_get(); baked = []
    for o in _wp:
        me = bpy.data.meshes.new_from_object(o.evaluated_get(dg)); me.transform(o.matrix_world)
        n = bpy.data.objects.new(name + "_b", me); bpy.context.scene.collection.objects.link(n); baked.append(n)
    for o in _wp: bpy.data.objects.remove(o, do_unlink=True)
    _wp = []
    for o in bpy.context.scene.objects: o.select_set(False)
    for o in baked: o.select_set(True)
    bpy.context.view_layer.objects.active = baked[0]
    if len(baked) > 1: bpy.ops.object.join()
    ob = bpy.context.view_layer.objects.active; ob.name = name; ob.data.name = name
    return ob


def rack(types=None, spacing=.55, row=1.6):
    """every variant of the given types laid out: one row per type."""
    _scene(); rows = {}
    for name, t, fn, seed, el in variants(types):
        i = rows.setdefault(t, [len(rows), 0]); ob = make(name, fn, seed, el)
        ob.location = (i[1] * spacing, 0, -i[0] * 2.6); i[1] += 1
    return len(bpy.context.scene.objects)


def export_weapons(types=None):
    _scene(); os.makedirs(WOUT, exist_ok=True); done = []
    for name, t, fn, seed, el in variants(types):
        ob = make(name, fn, seed, el)
        for o in bpy.context.scene.objects: o.select_set(o == ob)
        bpy.ops.export_scene.gltf(filepath=os.path.join(WOUT, name + ".gltf"), export_format="GLTF_SEPARATE", use_selection=True,
                                  export_apply=True, export_yup=True, use_active_scene=True)
        bpy.data.objects.remove(ob, do_unlink=True)
        e = {"name": name, "type": game_type(t), "element": el}
        if t in KINDS and KINDS[t][4]: e["kind"] = t; e["pools"] = KINDS[t][4]
        done.append(e)
    if not types:
        doc = {"_help": "Chibi weapons (tools/kaykit/kc_weapons.py -> assets/models/env/kk_made/<name>.gltf). An entry with pools joins only those "
                        "base-name pools of its type in weapons.json kitModels.byName; one without joins every pool of its type that no pooled entry "
                        "claims (Weapons.MergeChibiWeapons). Drawn as kk_made/<name> at scale 1 (KayKitWeapons). "
                        "use false = leave them out.", "use": True, "weapons": done}
        with open(WLIST, "w", encoding="utf-8") as f: json.dump(doc, f, indent=1)
    return len(done)
