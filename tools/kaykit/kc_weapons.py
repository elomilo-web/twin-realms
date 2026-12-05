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


def ring(R, r, loc, m, rot=None, n=16):
    bm = bmesh.new()
    for i in range(n):
        a = i / n * math.tau; c = Vector((math.cos(a) * R, 0, math.sin(a) * R))
        g = bmesh.ops.create_cube(bm, size=1)
        vs = g["verts"]; bmesh.ops.scale(bm, vec=Vector((r * 2, r * 2, 2 * math.pi * R / n * 1.1)), verts=vs)
        bmesh.ops.rotate(bm, cent=Vector(), matrix=Matrix.Rotation(-a, 3, "Y"), verts=vs)
        bmesh.ops.translate(bm, vec=c, verts=vs)
    o = _o(bm, m, r * .4); o.location = loc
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
    for i in range(5): ring(.028, .009, (0, 0, .14 + i * .05), p.iron, rot=(0, 0, (i % 2) * math.pi / 2))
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
    """vertical in the x/z plane: grip at the origin, limbs up and down, string on -x."""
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
    cyl(.006, 2 * (.06 + R), -(.06 + R), wm("f4efe0"), 4, 0, x=tipx)
    if r.random() < .5: orb(.03, (0, -.03, .08), p.gem, scale=(1, .6, 1))


def t_crossbow(r, p):
    """stock along -z behind the grip, prod across x at the front."""
    cube((.07, .08, .62), (0, 0, .12), p.wood, .02); cube((.05, .07, .16), (0, .05, -.08), p.grip, .015)
    W = r.uniform(.28, .36); z = .4
    for s in (1, -1): flat([(0, z), (s * W, z - .08), (s * W, z - .05), (0, z + .04)], .04, p.iron if r.random() < .5 else p.wood)
    cyl(.004, 2 * W, z - .07, wm("f4efe0"), 4, 0, x=-W, rot=(0, math.pi / 2, 0))
    cube((.03, .03, .3), (0, -.05, .25), p.blade, .006); orb(.02, (0, -.05, .41), p.fit)


def t_whip(r, p):
    grip(p, .2, .026, pommel=r.choice(["ball", "ring"]))
    seg = 14; x = 0.0; z = 0.0; ang = 0.0; rr = .022; cur = r.uniform(.04, .09)
    for i in range(seg):
        ang += cur; dx = math.sin(ang) * .07; dz = math.cos(ang) * .07
        cyl(rr, .08, z, p.grip if i % 2 else p.wood, 6, .004, x=x, rot=(0, ang, 0)); x += dx; z += dz; rr *= .93
    orb(.03, (x, 0, z), p.fit)


def t_colossal(r, p):
    L = r.uniform(1.55, 1.75); w = r.uniform(.32, .42)
    grip(p, .5, .042, pommel="gem"); crossguard(p, w * 2.0, r.choice(["bar", "wings", "drop"]), .12, .1)
    flat(blade_pts(L, w, .14, r.choice(["straight", "cleaver", "leaf"])), .1, p.blade)
    fuller(p, L * .6, z0=.12, w=w * .25)


def t_colossalaxe(r, p):
    H = 1.5; B = .55; cyl(.048, H + B, -B, p.wood, 8, .012)
    z = H - .45
    for s in (1, -1): flat([(s * .04, z), (s * .5, z - .25), (s * .6, z + .2), (s * .5, z + .62), (s * .04, z + .42)], .09, p.blade)
    cube((.15, .15, .5), (0, 0, z + .2), p.iron, .03); orb(.06, (0, -.08, z + .2), p.gem, scale=(1, .6, 1))


def t_colossalhammer(r, p):
    H = 1.45; B = .55; cyl(.05, H + B, -B, p.wood, 8, .012)
    w = r.uniform(.6, .75); h = r.uniform(.36, .45)
    cube((w, h, h), (0, 0, H), p.iron, .06)
    for s in (1, -1): cube((.06, h * 1.08, h * 1.08), (s * w * .36, 0, H), p.fit, .015)
    orb(.07, (0, -h / 2, H), p.gem, scale=(1, .5, 1))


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
    for t, (fn, n, share) in TYPES.items():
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
        bpy.data.objects.remove(ob, do_unlink=True); done.append({"name": name, "type": t, "element": el})
    if not types:
        doc = {"_help": "Chibi weapons (tools/kaykit/kc_weapons.py -> assets/models/env/kk_made/<name>.gltf). Each joins every base-name pool of its "
                        "type in weapons.json kitModels.byName (Weapons.MergeChibiWeapons) and is drawn as kk_made/<name> at scale 1 (KayKitWeapons). "
                        "use false = leave them out.", "use": True, "weapons": done}
        with open(WLIST, "w", encoding="utf-8") as f: json.dump(doc, f, indent=1)
    return len(done)
