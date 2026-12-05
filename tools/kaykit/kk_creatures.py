"""Chibi toy versions of the game's monsters and animals in KayKit style (Twin Realms, 2026-12-04).

Run headless (never the interactive Blender the owner may be using):
    "C:\\Program Files\\Blender Foundation\\Blender 5.3\\blender.exe" -b --factory-startup -P tools/kaykit/kk_creatures.py -- <what> [names...] [--png]
  what = rigged  : the clip-animated monsters (assets/models/monsters/<name>.glb) remade -> assets/models/creatures_kk/<name>.glb
         animals : the procedural animals (data/creatures.json ids) as pivot-part models -> assets/models/creatures_kk/a_<id>.glb
         props   : kk_made-style pieces (door shield, toy arrow) -> assets/models/env/kk_made/<name>.gltf
         all     : everything
  names = only these (default: every one in the tables below). --png also renders a check picture of each to
  tools/kaykit/creature_renders/ (Workbench, no window; .gdignore keeps Godot out).

Style: bright chibi toy figurines. Every face is UV'd onto one cell of the ORIGINAL bright KayKit dungeon palette atlas
(kk_bright_palette.png, 8 x 4 gradient cells) with a soft top-light / bottom-dark band, flat shaded, low poly.

rigged: the old model is imported with its armature and clips (Idle, Run, Attack, HitReact, Death ... the names Enemy.BuildModel
picks), so every clip still plays: its skinned mesh is smoothed, the head bones' part is blown up around the neck joint (big chibi
head), limbs are made chunkier around their bones, the result is decimated to a low-poly toy and recoloured from the palette by the
old material of each face (table RIGGED). Skin weights survive, the bones and clips are exported unchanged.

animals: each species is built from chunky primitives on empties named after CreatureModel's pivots (root, body, hipFL/kneeFL ...,
neck, head, jaw, earL/R, tail0.., wingL/wingOutL ..., plus marker empties bite and saddle), so CreatureModel's procedural
animation moves the parts exactly as before (CreatureModel.cs, creatures.json "kaykit").
Facing: Blender +Y = the game's forward (-Z), feet on z = 0.
"""
import bpy, bmesh, math, os, sys, json
from mathutils import Vector, Matrix, Euler

REPO = r"C:\Users\traec\Documents\GitHub\twin-realms"
SRC = os.path.join(REPO, "assets", "models", "monsters")
OUT = os.path.join(REPO, "assets", "models", "creatures_kk")
ATLAS = os.path.join(OUT, "kk_bright_palette.png")

# ------------------------------------------------------------------ palette: name -> (column, row, v top, v bottom) inside a cell
P = dict(
    stone=(0, 0, .15, .6), steel=(1, 0, .1, .5), clay=(2, 0, .1, .55), black=(3, 0, .2, .5), wood=(4, 0, .1, .55), grey=(5, 0, .1, .5),
    fire=(6, 0, .05, .45), umber=(7, 0, .1, .55),
    white=(0, 1, .0, .35), tan=(1, 1, .05, .5), slate=(2, 1, .05, .5), purple=(3, 1, .05, .5), magenta=(4, 1, .05, .45), teal=(5, 1, .05, .5),
    lime=(6, 1, .0, .35), coral=(7, 1, .2, .6),
    sea=(0, 2, .05, .5), green=(1, 2, .05, .45), pink=(2, 2, .05, .45), red=(3, 2, .2, .55), orange=(4, 2, .1, .6), yellow=(5, 2, .02, .35),
    sky=(6, 2, .05, .5), sunset=(7, 2, .3, .7),
    cream=(0, 3, .0, .4), gold=(1, 3, .05, .5), blue=(2, 3, .05, .45), jade=(3, 3, .05, .5), emerald=(4, 3, .05, .5),
    snow=(5, 3, .0, .12), silver=(5, 3, .15, .3), ash=(5, 3, .35, .5), charcoal=(5, 3, .62, .78), ink=(5, 3, .85, .95),
    brown=(1, 3, .55, .9), choc=(4, 0, .55, .95), peach=(7, 1, .0, .2), fawn=(1, 1, .3, .75), olive=(1, 2, .35, .75), moss=(6, 1, .3, .6),
    rose=(2, 2, .0, .2), mint=(0, 2, .0, .25), lilac=(3, 1, .0, .2), plum=(3, 1, .5, .9), navy=(2, 3, .6, .95), sun=(5, 2, .0, .15),
    rust=(6, 0, .5, .85), honey=(5, 2, .4, .7), ice=(6, 2, .0, .2), denim=(6, 2, .5, .9),
)


def atlas_mat():
    m = bpy.data.materials.get("KK_Creature")
    if m: return m
    m = bpy.data.materials.new("KK_Creature"); m.use_nodes = True
    nt = m.node_tree; b = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    t = nt.nodes.new("ShaderNodeTexImage"); t.image = bpy.data.images.load(ATLAS, check_existing=True); t.interpolation = "Closest"
    nt.links.new(t.outputs[0], b.inputs["Base Color"]); b.inputs["Roughness"].default_value = 0.8
    return m


def glow_mat(hexcol, name=None):
    name = name or "KK_Glow_" + hexcol
    m = bpy.data.materials.get(name)
    if m: return m
    c = tuple(int(hexcol[i:i + 2], 16) / 255 for i in (0, 2, 4)) + (1,)
    m = bpy.data.materials.new(name); m.use_nodes = True
    b = next(n for n in m.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    b.inputs["Base Color"].default_value = c; b.inputs["Emission Color"].default_value = c; b.inputs["Emission Strength"].default_value = 2.0
    return m


def eye_mat():
    """the animals' eyes: CreatureModel swaps this material for its own (eye colour and glow from creatures.json)."""
    m = bpy.data.materials.get("KK_Eye")
    if m: return m
    m = bpy.data.materials.new("KK_Eye"); m.use_nodes = True
    b = next(n for n in m.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    b.inputs["Base Color"].default_value = (0.03, 0.03, 0.04, 1); b.inputs["Roughness"].default_value = 0.15
    return m


def uv_cell(uv, li, key, t):
    """loop li -> palette cell key at height fraction t (1 = top)."""
    c, r, v0, v1 = P[key]
    v = v0 + (v1 - v0) * (1 - max(0.0, min(1.0, t)))
    uv[li].uv = ((c + 0.33) / 8, 1 - (r + 0.04 + 0.92 * v) / 4)


def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def select_only(objs, active=None):
    for o in bpy.data.objects:
        try: o.select_set(False)
        except RuntimeError: pass
    for o in objs: o.select_set(True)
    bpy.context.view_layer.objects.active = active or objs[0]


# ================================================================== rigged monsters (clip animated)
# per model: head = bones blown up (chibi head) and the factor; thick = limb fattening; mats = old material -> palette key
# (G_Glow_* keep their glow; "eye" = glossy black); faces = target face count; smooth = smoothing passes before decimating.
EYE = "black"
RIGGED = {
    "slime":       dict(head=[], mats={"TR_Slime": "pink", "TR_SlimeCore": "rose"}, mode="deform", faces=500, smooth=2, eyes=("root", .45, .14, -.40, .085)),
    "toxicBlob":   dict(head=[], mats={"TR_Slime": "lime", "TR_SlimeCore": "yellow"}, mode="deform", faces=500, smooth=2, eyes=("root", .5, .15, -.44, .095)),
    "spikeSlime":  dict(head=[], mats={"TR_Slime": "sea", "TR_SlimeCore": "mint", "TR_Claw": "cream"}, mode="deform", faces=600, smooth=1, eyes=("root", .6, .18, -.52, .11)),
    "giantRat":    dict(head=["head", "neck"], hs=1.55, thick=1.25, mats={"G_Fur": "slate", "G_Leather": "rose", "TR_Bone": "cream", "TR_Claw": "cream", "TR_EyeDark": EYE}, bones={"tail": "rose"}, ears=("round", 1.0, "rose")),
    "giantSpider": dict(head=["head"], hs=1.5, autoEyes=False, thick=1.35, mats={"G_Leather": "purple", "TR_Claw": "lilac", "TR_EyeDark": "red"}),
    "viper":       dict(head=["head"], hs=2.4, round=.6, thick=1.3, mats={"G_Scales": "lime", "TR_Bone": "cream", "TR_EyeDark": EYE}),
    "giantWasp":   dict(head=["head"], hs=1.5, thick=1.3, mats={"G_Leather": "yellow", "TR_Claw": "black", "TR_EyeDark": EYE, "TR_Wing": "ice"}),
    "giantCrab":   dict(head=[], thick=1.2, mats={"G_Leather": "red", "TR_Claw": "coral", "TR_EyeDark": EYE}),
    "flameSkull":  dict(head=[], mats={"TR_Bone": "cream"}, mode="deform", faces=0, smooth=0),
    "ghost":       dict(head=["head"], hs=1.35, mats={"TR_Ghost": "ice", "TR_Bone": "white", "TR_EyeDark": "navy"}, mode="deform", faces=900, smooth=0, eyes=("head", 1.15, .11, -.27, .07)),
    "myconid":     dict(head=["head", "cap"], hs=1.3, faceBone="chest", eyeUp=.1, thick=1.2, mats={"G_Leather": "cream", "TR_Cap": "red", "TR_Gills": "peach"}),
    "mushroomKing": dict(head=["head", "cap"], hs=1.25, faceBone="chest", eyeUp=.1, thick=1.2, mats={"G_Leather": "cream", "TR_Cap": "purple", "TR_Gills": "lilac"}),
    "goleling":    dict(head=["head"], hs=1.35, thick=1.15, mats={"G_Rock": "tan", "G_Moss": "green"}, faces=900, smooth=3),
    "earthGolem":  dict(head=["head"], hs=1.3, thick=1.15, mats={"G_Rock": "steel", "G_Moss": "lime"}, faces=1100, smooth=3),
    "cactusFiend": dict(head=["head"], hs=1.35, thick=1.2, mats={"G_Bark": "green", "TR_Claw": "cream"}),
    "wyvern":      dict(head=["head", "jaw"], hs=1.6, thick=1.25, mats={"G_Scales": "teal", "TR_Bone": "cream", "TR_Membrane": "sky"}, faces=1400),
    "raptor":      dict(head=["head", "jaw"], hs=1.6, autoEyes=False, thick=1.25, mats={"G_Scales": "orange", "TR_Bone": "cream", "TR_Claw": "cream", "TR_EyeDark": EYE}),
    "kitsune":     dict(head=["head"], hs=1.6, thick=1.25, mats={"G_Fur": "orange"}, ears=("point", 1.3, "orange"), bones={"tail": "cream"}, faces=1300),
    "rabbit":      dict(head=["head"], hs=1.8, thick=.95, mats={"G_Fur": "cream", "TR_EyeDark": EYE}, hp=.5, ears=("long", 1.2, "cream")),
    "boar":        dict(head=["head"], hs=1.9, thick=1.0, mats={"G_Fur": "clay", "TR_Bone": "cream", "TR_EyeDark": EYE}, ears=("point", .8, "wood")),
    "hound":       dict(head=["head", "jaw"], hs=1.5, thick=1.25, mats={"G_Fur": "purple", "G_Leather": "purple", "TR_Bone": "cream"}, ears=("point", 1.0, "plum")),
    "shadeStag":   dict(head=["head"], hs=1.45, thick=1.25, mats={"G_Fur": "purple", "G_Cloth_Black": "plum", "TR_Bone": "lilac", "TR_EyeDark": EYE}, faces=1500),
    "skeleton":    dict(head=["head"], hs=1.6, thick=1.35, mats={"TR_Bone": "cream", "G_Metal_Rust": "rust"}, organic=("TR_Bone",), eyeR=.36),
    # Quaternius rigs (already low-poly): bigger head, palette colours
    "wolf":        dict(head=["Head", "Neck3"], hs=1.5, mode="deform", mats={"Main": "silver", "Main_Light": "snow", "Nose": "black", "Eyes_Black": EYE}, faces=0, smooth=0),
    "deer":        dict(head=["Head"], hs=1.45, mode="deform", mats={"Material": "wood", "Material.001": "cream", "Material.003": "umber", "Material.010": "tan", "Material.011": "cream"}, faces=0, smooth=0),
    "dragon":      dict(head=["Head"], hs=1.4, mode="deform", mats={"Main": "red", "Belly": "sun", "Claws": "cream", "Wings": "orange", "Eyes": EYE}, faces=0, smooth=0),
}


def _bone_frames(arm):
    """bone name -> (head, tail) in armature space at rest."""
    return {b.name: (b.head_local.copy(), b.tail_local.copy()) for b in arm.data.bones}


def _closest_on_seg(p, a, b):
    ab = b - a; L2 = ab.length_squared
    if L2 < 1e-12: return a.copy()
    t = max(0.0, min(1.0, (p - a).dot(ab) / L2)); return a + ab * t


def _apply_mod(o, mod):
    select_only([o])
    with bpy.context.temp_override(object=o, active_object=o, selected_objects=[o]):
        bpy.ops.object.modifier_move_to_index(modifier=mod.name, index=0)
        bpy.ops.object.modifier_apply(modifier=mod.name)


ORGANIC = ("G_Fur", "G_Leather", "G_Scales", "G_Bark", "G_Rock", "G_Moss", "G_Cloth_Black")


def _pct(vals, f):
    if not vals: return 0.0
    s = sorted(vals); return s[min(len(s) - 1, max(0, int(f * (len(s) - 1))))]


def _lathe(bm, prof, Ml, seg, dl, gi, mi, phase=None):
    """rings along the local y axis: prof = [(y, rx, rz)], a zero radius closes the end with a fan. Returns the new verts."""
    ph = math.pi / seg if phase is None else phase
    rings = []; made = []
    for y, rx, rz in prof:
        if rx < 1e-6:
            r = [bm.verts.new(Ml @ Vector((0, y, 0)))]
        else:
            r = [bm.verts.new(Ml @ Vector((rx * math.cos(ph + a * math.tau / seg), y, rz * math.sin(ph + a * math.tau / seg)))) for a in range(seg)]
        rings.append(r); made += r
    for A_, B_ in zip(rings, rings[1:]):
        if len(A_) == 1 and len(B_) == 1: continue
        for i in range(seg):
            j = (i + 1) % seg
            if len(A_) == 1: f = (A_[0], B_[j], B_[i])
            elif len(B_) == 1: f = (A_[i], A_[j], B_[0])
            else: f = (A_[i], A_[j], B_[j], B_[i])
            try: face = bm.faces.new(f); face.material_index = mi
            except ValueError: pass
    for v in made: v[dl][gi] = 1.0
    return made


def _axis_matrix(centre, axis):
    y = Vector(axis).normalized(); x = Vector((0, 0, 1)).cross(y)
    if x.length < 1e-4: x = Vector((1, 0, 0))
    x.normalize(); z = x.cross(y)
    M = Matrix((x, y, z)).transposed().to_4x4(); M.translation = centre; return M


def _key(keys, k):
    if k not in keys: keys.append(k)
    return keys.index(k)


def _face(bm, pts, cfg, dl, gi, keys, fwd=Vector((0, -1, 0))):
    """chibi face on the head part: two big glossy eyes with a glint (cfg eyes: True / False) and ears (cfg ears = (kind, size, key)),
    placed on the head's ellipsoid. pts = the head's skin points (armature space). fwd = the model's forward."""
    made = []
    xs = [p.x for p in pts]; ys = [p.y for p in pts]; zs = [p.z for p in pts]
    C = Vector(((min(xs) + max(xs)) / 2, (min(ys) + max(ys)) / 2, (min(zs) + max(zs)) / 2))
    E = Vector((max(.005, (max(xs) - min(xs)) / 2), max(.005, (max(ys) - min(ys)) / 2), max(.005, (max(zs) - min(zs)) / 2)))
    up = Vector((0, 0, 1)); side = fwd.cross(up).normalized()

    def surf(d):
        d = d.normalized(); t = 1 / math.sqrt((d.x / E.x) ** 2 + (d.y / E.y) ** 2 + (d.z / E.z) ** 2); return C + d * t
    if cfg.get("autoEyes", True):
        er = cfg.get("eyeR", .3) * min(E.x, E.z); ey = cfg.get("eyeUp", .3); es = cfg.get("eyeSide", .55)
        for sx in (-1, 1):
            d = fwd + side * sx * es + up * ey; p = surf(d) - d.normalized() * er * .25
            M = _axis_matrix(p, d)
            n = 4; prof = [(-er * .5 * math.cos(math.pi * i / n), er * .78 * math.sin(math.pi * i / n), er * 1.05 * math.sin(math.pi * i / n)) for i in range(n + 1)]
            made += _lathe(bm, prof, M, 10, dl, gi, _key(keys, "black"))
            g = p + d.normalized() * er * .45 + up * er * .42 + side * sx * er * .15
            prof = [(-er * .14 * math.cos(math.pi * i / 3), er * .2 * math.sin(math.pi * i / 3), er * .2 * math.sin(math.pi * i / 3)) for i in range(4)]
            made += _lathe(bm, prof, _axis_matrix(g, d), 6, dl, gi, _key(keys, "snow"))
    if cfg.get("ears"):
        kind, size, key = cfg["ears"]; s = size * max(E.x, E.z)
        for sx in (-1, 1):
            d = up + side * sx * .6 - fwd * .15; b = surf(d) - d.normalized() * s * .15
            ax = (up * 1 + side * sx * (.35 if kind != "long" else .15) - fwd * (.1 if kind != "droop" else -.2))
            if kind == "droop": ax = side * sx + up * -.6 - fwd * .2
            if kind == "round": prof = [(0, s * .45, s * .16), (s * .45, s * .5, s * .18), (s * .8, s * .3, s * .12), (s * .9, 0, 0)]
            elif kind == "long": prof = [(0, s * .22, s * .1), (s * .7, s * .3, s * .12), (s * 1.5, s * .2, s * .09), (s * 1.75, 0, 0)]
            elif kind == "droop": prof = [(0, s * .2, s * .1), (s * .4, s * .38, s * .12), (s * .75, s * .3, s * .1), (s * .85, 0, 0)]
            else: prof = [(0, s * .42, s * .2), (s * .45, s * .3, s * .14), (s * .9, s * .08, s * .05), (s * 1.0, 0, 0)]
            made += _lathe(bm, prof, _axis_matrix(b, ax), 8, dl, gi, _key(keys, key))
    return made


def _parts_rebuild(meshes, arm, cfg):
    """the organic skin (ORGANIC materials) becomes chunky toy parts, one per bone, bound rigidly to it; the rest (eyes, teeth, claws,
    horns, caps, wings, glows) is kept, decimated and scaled with the head. Returns the new mesh objects."""
    A = arm.matrix_world; Ai = A.inverted(); bones = arm.data.bones
    organic = set(cfg.get("organic", ORGANIC)); heads = [h for h in cfg.get("head", []) if h in bones]; hs = cfg.get("hs", 1.0)
    thick = cfg.get("thick", 1.2); pivot = bones[heads[0]].head_local.copy() if heads else None
    per = {}; out = []
    for o in meshes:
        me = o.data; M = Ai @ o.matrix_world
        gname = {g.index: g.name for g in o.vertex_groups}
        olds = [s.material.name.split(".")[0] if s.material else "" for s in o.material_slots]
        vorg = {}
        for poly in me.polygons:
            nm = olds[poly.material_index] if poly.material_index < len(olds) else ""
            if nm in organic:
                for vi in poly.vertices: vorg[vi] = nm
        for vi, nm in vorg.items():
            v = me.vertices[vi]; best, bw = None, 0.0
            for g in v.groups:
                n = gname.get(g.group, "")
                if n in bones and g.weight > bw: best, bw = n, g.weight
            if best: per.setdefault(best, []).append((M @ v.co, nm))
        # the extras: everything not organic, kept as it was (weights and all)
        ex = o.copy(); ex.data = me.copy(); bpy.context.scene.collection.objects.link(ex); ex.name = o.name + "_extras"
        bm = bmesh.new(); bm.from_mesh(ex.data)
        dead = set(organic) | ({"TR_EyeDark"} if cfg.get("autoEyes", True) and heads else set())
        kill = [f for f in bm.faces if (olds[f.material_index] if f.material_index < len(olds) else "") in dead]
        bmesh.ops.delete(bm, geom=kill, context="FACES")
        loose = [v for v in bm.verts if not v.link_faces]; bmesh.ops.delete(bm, geom=loose, context="VERTS")
        if os.environ.get("KK_DEBUG"): print("[kk dbg] extras", olds, len(kill), sorted({f.material_index for f in bm.faces}), len(bm.faces))
        bm.to_mesh(ex.data); bm.free(); ex.data.update()
        if len(ex.data.polygons) == 0:
            bpy.data.objects.remove(ex, do_unlink=True)
        else:
            exg = {g.index: g.name for g in ex.vertex_groups}; Mx = Ai @ ex.matrix_world; Mxi = Mx.inverted()
            eyes = {}
            for poly in ex.data.polygons:
                if olds[poly.material_index] in ("TR_EyeDark",):
                    for vi in poly.vertices: eyes[vi] = True
            # eyes a bit bigger (each eye about its own middle), then the head scale
            ek = cfg.get("eyeK", 1.7)
            if eyes and ek != 1:
                for side in (-1, 1):
                    vs = [ex.data.vertices[i] for i in eyes if (Mx @ ex.data.vertices[i].co).x * side >= 0]
                    if not vs: continue
                    c = sum(((Mx @ v.co) for v in vs), Vector()) / len(vs)
                    for v in vs: v.co = Mxi @ (c + ((Mx @ v.co) - c) * ek)
            if pivot is not None:
                for v in ex.data.vertices:
                    wh = sum(g.weight for g in v.groups if exg.get(g.group, "") in heads)
                    if wh > 0: p = Mx @ v.co; v.co = Mxi @ (pivot + (p - pivot) * (1 + (hs - 1) * min(1.0, wh)))
            if len(ex.data.polygons) > 600:
                dm = ex.modifiers.new("kk_dec", "DECIMATE"); dm.ratio = max(.35, 600 / len(ex.data.polygons)); _apply_mod(ex, dm)
            out.append(ex)
        bpy.data.objects.remove(o, do_unlink=True)
    # the toy parts
    keys = []
    me = bpy.data.meshes.new("parts"); po = bpy.data.objects.new("parts", me); bpy.context.scene.collection.objects.link(po)
    po.matrix_world = A; po.parent = arm; po.matrix_parent_inverse = A.inverted()
    bm = bmesh.new(); dl = bm.verts.layers.deform.verify()
    seg = cfg.get("seg", 10); over = cfg.get("bones", {}); skip = set(cfg.get("skip", []))
    for bn, pts in per.items():
        if len(pts) < 6 or bn in skip: continue
        B = bones[bn]; Ml = B.matrix_local; Mli = Ml.inverted()
        loc = [Mli @ p for p, _ in pts]
        cnt = {}
        for _, nm in pts: cnt[nm] = cnt.get(nm, 0) + 1
        key = next((k for pre, k in over.items() if bn.startswith(pre)), None) or cfg["mats"].get(max(cnt, key=cnt.get), "grey")
        if key not in keys: keys.append(key)
        mi = keys.index(key)
        gi = po.vertex_groups.get(bn) or po.vertex_groups.new(name=bn); gi = gi.index
        cx = _pct([q.x for q in loc], .5); cz = _pct([q.z for q in loc], .5)
        hp = cfg.get("hp", .8) if bn in heads else .85
        hx = max(.005, _pct([abs(q.x - cx) for q in loc], hp)); hz = max(.005, _pct([abs(q.z - cz) for q in loc], hp))
        ys = [q.y for q in loc]; y0 = _pct(ys, .03); y1 = _pct(ys, .97); hm = (hx + hz) / 2
        T = Ml @ Matrix.Translation((cx, 0, cz))
        k = thick if bn not in heads else 1.0
        if bn not in heads and (y1 - y0) > 1.8 * max(hx, hz):
            third = (y1 - y0) / 3
            r0 = max(.004, _pct([math.hypot(q.x - cx, q.z - cz) for q in loc if q.y < y0 + third], .8)) * k
            r1 = max(.004, _pct([math.hypot(q.x - cx, q.z - cz) for q in loc if q.y > y1 - third], .8)) * k
            ax, az = hx / hm, hz / hm
            ya, yb = y0 + r0 / k, y1 - r1 / k
            if yb < ya: ya = yb = (y0 + y1) / 2
            prof = [(ya - r0, 0, 0), (ya - r0 * .72, r0 * .7 * ax, r0 * .7 * az), (ya, r0 * ax, r0 * az), (yb, r1 * ax, r1 * az),
                    (yb + r1 * .72, r1 * .7 * ax, r1 * .7 * az), (yb + r1, 0, 0)]
            vs = _lathe(bm, prof, T, seg, dl, gi, mi)
        else:
            cy = (y0 + y1) / 2; ry = max(.005, (y1 - y0) / 2) * (k * 1.25 if bn not in heads else 1.08)
            if bn in heads: rd = cfg.get("round", .45); ry = ry * (1 - rd) + (hx + hz) / 2 * 1.05 * rd
            n = 5; prof = [(cy - ry * math.cos(math.pi * i / n), hx * k * math.sin(math.pi * i / n) * 1.05, hz * k * math.sin(math.pi * i / n) * 1.05) for i in range(n + 1)]
            vs = _lathe(bm, prof, T, max(seg, 10) if bn in heads else seg, dl, gi, mi)
        if heads and bn == cfg.get("faceBone", heads[0]):
            vs += _face(bm, [v.co.copy() for v in vs], cfg, dl, gi, keys)
        if pivot is not None and bn in heads:
            for v in vs: v.co = pivot + (v.co - pivot) * hs
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.to_mesh(me); bm.free()
    for kk in keys:
        m = bpy.data.materials.get("PK_" + kk) or bpy.data.materials.new("PK_" + kk); me.materials.append(m)
    md = po.modifiers.new("Armature", "ARMATURE"); md.object = arm
    out.append(po)
    return out


def remake(name, png=False):
    cfg = RIGGED[name]
    reset()
    bpy.ops.import_scene.gltf(filepath=os.path.join(SRC, name + ".glb"))
    arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    meshes = [o for o in bpy.data.objects if o.type == "MESH" and (o.parent == arm or any(m.type == "ARMATURE" for m in o.modifiers))]
    for o in list(bpy.data.objects):
        if o.type == "MESH" and o not in meshes: bpy.data.objects.remove(o, do_unlink=True)
    bones = _bone_frames(arm); A = arm.matrix_world
    heads = cfg.get("head", []); hs = cfg.get("hs", 1.0); thick = cfg.get("thick", 1.0)
    # the joint the head grows from: the first head bone's head
    pivot = bones[heads[0]][0] if heads and heads[0] in bones else None
    zall = []
    if cfg.get("mode", "parts") == "parts":
        meshes = _parts_rebuild(meshes, arm, cfg); thick = 1.0; pivot = None; cfg = dict(cfg, smooth=0, faces=0)
    for o in meshes:
        me = o.data; M = A.inverted() @ o.matrix_world; Mi = M.inverted()
        gname = {g.index: g.name for g in o.vertex_groups}
        for v in me.vertices:
            p = M @ v.co; wh = 0.0; best, bw = None, 0.0
            for g in v.groups:
                n = gname.get(g.group, "")
                if n in heads: wh += g.weight
                if g.weight > bw and n in bones: best, bw = n, g.weight
            q = p
            if thick != 1.0 and best and best not in heads:   # chunkier limbs / bodies: push out from the bone axis
                a, b = bones[best]; c = _closest_on_seg(p, a, b); q = c + (p - c) * thick
            if pivot is not None and wh > 0:                   # chibi head: blown up around the neck joint
                k = 1 + (hs - 1) * min(1.0, wh); q = pivot + (q - pivot) * k
            v.co = Mi @ q
        me.update()
        # smooth the gothic roughness away, then decimate to a low-poly toy
        if cfg.get("smooth", 2) > 0:
            sm = o.modifiers.new("kk_smooth", "SMOOTH"); sm.factor = 0.6; sm.iterations = 3 * cfg.get("smooth", 2); _apply_mod(o, sm)
        tf = cfg.get("faces", 1000)
        if tf and len(me.polygons) > tf * 1.2:
            dm = o.modifiers.new("kk_dec", "DECIMATE"); dm.ratio = tf / len(me.polygons); _apply_mod(o, dm)
        zall += [(o.matrix_world @ v.co).z for v in o.data.vertices]
    z0, z1 = min(zall), max(zall); dz = max(z1 - z0, 1e-4)
    for o in meshes:
        me = o.data
        if not me.uv_layers: me.uv_layers.new(name="UVMap")
        for i in range(len(me.uv_layers) - 1, 0, -1): me.uv_layers.remove(me.uv_layers[i])
        uv = me.uv_layers[0].data
        olds = [s.material.name if s.material else "" for s in o.material_slots]
        new = []; remap = {}
        for i, nm in enumerate(olds):
            base = nm.split(".")[0] if nm not in cfg["mats"] else nm
            if base.startswith("G_Glow_"): mt = glow_mat(base[7:13])
            else: mt = atlas_mat()
            if mt not in new: new.append(mt)
            remap[i] = new.index(mt)
        for poly in me.polygons:
            nm = olds[poly.material_index] if poly.material_index < len(olds) else ""
            key = nm[3:] if nm.startswith("PK_") else cfg["mats"].get(nm) or cfg["mats"].get(nm.split(".")[0]) or "grey"
            for li in poly.loop_indices:
                z = (o.matrix_world @ me.vertices[me.loops[li].vertex_index].co).z
                uv_cell(uv, li, key, (z - z0) / dz)
            poly.use_smooth = o.name == "parts" or nm.startswith("PK_")
        idx = [remap.get(p.material_index, 0) for p in me.polygons]
        me.materials.clear()   # (this resets the face material indices)
        for mt in new: me.materials.append(mt)
        for p, i in zip(me.polygons, idx): p.material_index = i
        if os.environ.get("KK_DEBUG"): print("[kk dbg]", o.name, olds, [m.name for m in new], sorted({p.material_index for p in me.polygons}))
    if cfg.get("eyes"):
        _blob_eyes(arm, meshes[0], cfg["eyes"], z0, dz)
    os.makedirs(OUT, exist_ok=True)
    keep = [o for o in bpy.data.objects if o.type == "MESH" and (o.parent == arm or any(m.type == "ARMATURE" for m in o.modifiers))]
    for o in list(bpy.data.objects):   # the importer's bone-shape spheres must not be exported
        if o.type == "MESH" and o not in keep: bpy.data.objects.remove(o, do_unlink=True)
    select_only([arm] + keep, arm)
    bpy.ops.export_scene.gltf(filepath=os.path.join(OUT, name + ".glb"), export_format="GLB", use_selection=True,
                              export_animations=True, export_animation_mode="ACTIONS", export_skins=True, export_yup=True)
    if png: render(name)


def _blob_eyes(arm, body, eyes, z0, dz):
    """two big cartoon eyes on a slime (bound to a bone): eyes = (bone, z, half spacing x, front y (negative: the old rigs face
    Blender -Y), radius) in model units."""
    bone, z, sep, fy, r = eyes
    for sx in (-1, 1):
        for part, rr, key in (("w", r, "snow"), ("p", r * .6, "black"), ("g", r * .2, "snow")):
            off = {"w": (0, 0, 0), "p": (0, -r * .42, -r * .08), "g": (sx * r * .18 - r * .15, -r * .62, r * .25)}[part]
            bm = bmesh.new(); bmesh.ops.create_uvsphere(bm, u_segments=10, v_segments=6, radius=rr)
            bmesh.ops.scale(bm, vec=Vector((1, .55, 1)), verts=bm.verts)
            bmesh.ops.translate(bm, vec=Vector((sx * sep + off[0], fy + off[1], z + off[2])), verts=bm.verts)
            me = bpy.data.meshes.new("eye"); bm.to_mesh(me); bm.free()
            o = bpy.data.objects.new("eye_" + part, me); bpy.context.scene.collection.objects.link(o)
            me.uv_layers.new(name="UVMap"); uv = me.uv_layers[0].data
            for poly in me.polygons:
                poly.use_smooth = True
                for li in poly.loop_indices: uv_cell(uv, li, key, .8)
            me.materials.append(atlas_mat())
            vg = o.vertex_groups.new(name=bone); vg.add(list(range(len(me.vertices))), 1.0, "REPLACE")
            md = o.modifiers.new("Armature", "ARMATURE"); md.object = arm; o.parent = arm


# ================================================================== check pictures
def render(name, objs=None):
    sc = bpy.context.scene
    try: sc.render.engine = "BLENDER_WORKBENCH"
    except TypeError: pass
    sh = sc.display.shading; sh.light = "STUDIO"; sh.color_type = "TEXTURE"; sh.show_shadows = False
    sc.render.resolution_x = 480; sc.render.resolution_y = 400; sc.render.film_transparent = False
    sc.world = sc.world or bpy.data.worlds.new("w")
    pts = []
    for o in bpy.data.objects:
        if o.type == "MESH" and o.visible_get():
            pts += [o.matrix_world @ Vector(c) for c in o.bound_box]
    mn = Vector([min(p[i] for p in pts) for i in range(3)]); mx = Vector([max(p[i] for p in pts) for i in range(3)])
    c = (mn + mx) / 2; R = (mx - mn).length
    cam = bpy.data.objects.get("kk_cam")
    if not cam:
        cam = bpy.data.objects.new("kk_cam", bpy.data.cameras.new("kk_cam")); sc.collection.objects.link(cam)
    sc.camera = cam; cam.data.lens = 50
    # a three-quarter view from the front (+Y for the animals, -Y for the rigged models: set by the caller through FRONT)
    d = Vector((0.75, FRONT[0] * 1.0, 0.55)).normalized()
    cam.location = c + d * R * 1.55
    cam.rotation_euler = (c - cam.location).to_track_quat("-Z", "Y").to_euler()
    pd = os.path.join(REPO, "tools", "kaykit", "creature_renders"); os.makedirs(pd, exist_ok=True)
    if not os.path.exists(os.path.join(pd, ".gdignore")): open(os.path.join(pd, ".gdignore"), "w").close()
    sc.render.filepath = os.path.join(pd, name + ".png")
    bpy.ops.render.render(write_still=True)


FRONT = [-1.0]


# ================================================================== props in kk_made style (tools/kaykit/kk_made.py helpers, its atlas)
def _kk_made_lib():
    ns = {"__name__": "kk_made_lib"}
    exec(open(os.path.join(REPO, "tools", "kaykit", "kk_made.py"), encoding="utf-8").read(), ns)

    def scene():   # headless: no window to switch scenes in
        sc = bpy.context.scene
        for o in list(sc.objects): bpy.data.objects.remove(o, do_unlink=True)
        return sc
    ns["scene"] = scene
    return ns


def prop_door_shield(k):
    """the Door shield (avatar.json kitShields Door) in the KayKit Adventurers shield frame: centred on the origin, front = -Y,
    x +-0.36, z +-0.72."""
    for i, x in enumerate((-.27, -.09, .09, .27)):
        k["box"]((.17, .1, 1.42), (x, 0, -.71), "wood" if i % 2 == 0 else "tan", .03, name="plank")
    for z in (-.42, .38):
        k["box"]((.8, .05, .1), (0, -.065, z - .05), "iron", .015, name="band")
        for x in (-.32, -.11, .11, .32): k["ball"](.022, (x, -.095, z), "steel", 1)
    k["box"]((.12, .06, .52), (0, .08, -.26), "dark", .02, name="strap")
    k["cyl"](.09, .03, (.16, -.06, -.05), "gold", 10, .01, (math.pi / 2, 0, 0), name="ring_plate")
    k["cyl"](.07, .025, (.16, -.11, -.2), "gold", 10, .008, (math.pi / 2, 0, 0), name="ring")


def prop_arrow(k):
    """the bow's arrow in flight (Projectile.cs): tip toward Blender +Y (= the game's -Z), about as long as the old one (0.98 m)."""
    k["box"]((.045, .82, .045), (0, -.02, -.0225), "wood", .012, name="shaft")
    k["cyl"](.075, .2, (0, .4, 0), "steel", 6, .01, (-math.pi / 2, 0, 0), r2=0.0, name="head")
    k["cyl"](.045, .05, (0, .39, 0), "iron", 6, .01, (-math.pi / 2, 0, 0), name="collar")
    for a in (0, 2.094, 4.189):
        k["box"]((.012, .2, .09), (0, -.36, 0), "red", .006, (0, a, 0), name="fin")
    k["box"]((.05, .05, .05), (0, -.44, -.025), "gold", .01, name="nock")


PROPS = {"odd_door_shield": prop_door_shield, "proj_arrow": prop_arrow}


def build_prop(name, png):
    reset(); k = _kk_made_lib(); k["_parts"] = []
    PROPS[name](k)
    k["finish"](name)
    if png: render(name)


# ================================================================== main
def main():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    png = "--png" in argv; argv = [a for a in argv if a != "--png"]
    what = argv[0] if argv else "all"; names = argv[1:]
    if what in ("rigged", "all"):
        FRONT[0] = -1.0
        for n in (names or list(RIGGED)):
            if n not in RIGGED: continue
            try: remake(n, png); print("[kk_creatures] made", n)
            except Exception as e:
                import traceback; traceback.print_exc(); print("[kk_creatures] FAILED", n, e)
    if what in ("props", "all"):
        FRONT[0] = -1.0
        for n in (names or list(PROPS)):
            if n not in PROPS: continue
            try: build_prop(n, png); print("[kk_creatures] made kk_made/" + n)
            except Exception as e:
                import traceback; traceback.print_exc(); print("[kk_creatures] FAILED", n, e)
    if what in ("animals", "all"):
        FRONT[0] = 1.0
        for n in (names or list(ANIMALS)):
            if n not in ANIMALS: continue
            try: build_animal(n, png); print("[kk_creatures] made a_" + n)
            except Exception as e:
                import traceback; traceback.print_exc(); print("[kk_creatures] FAILED", n, e)


# ================================================================== procedural animals (CreatureModel pivots)
# colours per species: main, belly, dark (lower legs, feet), accent (ears, horns, tail tip, mane), nose / beak; extra options:
# spots = dark blobs on the body (cow, snow leopard), headKey (sheep, duck), wool (sheep).
ANIMALS = {
    "wolf": dict(c=("silver", "snow", "charcoal", "ash", "black")),
    "direwolf": dict(c=("purple", "lilac", "plum", "plum", "black")),
    "fox": dict(c=("orange", "snow", "choc", "snow", "black")),
    "snowleopard": dict(c=("snow", "white", "silver", "charcoal", "rose"), spots="charcoal"),
    "bear": dict(c=("wood", "tan", "choc", "choc", "black")),
    "deer": dict(c=("fawn", "cream", "choc", "cream", "black")),
    "doe": dict(c=("fawn", "cream", "choc", "cream", "black")),
    "fawn": dict(c=("tan", "cream", "fawn", "cream", "black"), spots="snow"),
    "shadestag": dict(c=("purple", "lilac", "plum", "lilac", "black")),
    "elk": dict(c=("wood", "tan", "choc", "cream", "black")),
    "moose": dict(c=("choc", "wood", "umber", "tan", "black")),
    "hare": dict(c=("tan", "cream", "fawn", "rose", "rose")),
    "snowhare": dict(c=("snow", "white", "silver", "rose", "rose")),
    "horse": dict(c=("wood", "tan", "choc", "choc", "umber")),
    "goat": dict(c=("white", "cream", "ash", "gold", "rose")),
    "sheep": dict(c=("snow", "white", "charcoal", "charcoal", "charcoal"), headKey="charcoal", wool=True),
    "cow": dict(c=("snow", "white", "charcoal", "cream", "rose"), spots="charcoal"),
    "pig": dict(c=("rose", "peach", "pink", "pink", "pink")),
    "camel": dict(c=("gold", "cream", "brown", "brown", "umber")),
    "lizard": dict(c=("lime", "yellow", "green", "green", "green")),
    "crocodile": dict(c=("green", "yellow", "emerald", "emerald", "emerald")),
    "frog": dict(c=("lime", "yellow", "green", "green", "green")),
    "turtle": dict(c=("lime", "yellow", "green", "wood", "green")),
    "chicken": dict(c=("snow", "white", "orange", "red", "yellow")),
    "duck": dict(c=("silver", "white", "orange", "emerald", "yellow"), headKey="emerald"),
    "penguin": dict(c=("navy", "snow", "orange", "navy", "orange")),
    "crow": dict(c=("charcoal", "ash", "ink", "ink", "gold")),
    "hawk": dict(c=("wood", "cream", "yellow", "choc", "yellow")),
    "owl": dict(c=("fawn", "cream", "yellow", "choc", "gold")),
    "bat": dict(c=("plum", "lilac", "ink", "purple", "rose")),
    "dragon": dict(c=("red", "sun", "rust", "orange", "rust")),
}


def _load_creatures():
    d = json.load(open(os.path.join(REPO, "data", "creatures.json"), encoding="utf-8"))
    return d["creatures"], d.get("defaults", {})


def _param(cs, df, cid):
    layers = []; cur = cid
    for _ in range(6):
        e = cs.get(cur)
        if not isinstance(e, dict): break
        layers.append(e); cur = e.get("like", "")
        if not cur: break
    layers.append(df)

    def g(k, d=None):
        for e in layers:
            if k in e: return e[k]
        return d
    return g


class Kit:
    """per-pivot bmeshes in model space (Blender: +Y forward, z up); faces keep a palette key, eyes a flag."""
    def __init__(self):
        self.piv = {}; self.order = []; self.bm = {}; self.keys = []; self.marks = {}

    def pivot(self, name, parent, pos):
        self.piv[name] = (parent, Vector(pos)); self.order.append(name)

    def _b(self, piv):
        if piv not in self.bm:
            bm = bmesh.new(); bm.faces.layers.int.new("key"); bm.faces.layers.int.new("eye"); self.bm[piv] = bm
        return self.bm[piv]

    def _k(self, key):
        if key not in self.keys: self.keys.append(key)
        return self.keys.index(key)

    def lathe(self, piv, M, prof, key, seg=10, eye=False):
        bm = self._b(piv); kl = bm.faces.layers.int["key"]; el = bm.faces.layers.int["eye"]
        before = set(bm.faces)
        ph = math.pi / seg; rings = []
        for y, rx, rz in prof:
            rings.append([bm.verts.new(M @ Vector((0, y, 0)))] if rx < 1e-6 else
                         [bm.verts.new(M @ Vector((rx * math.cos(ph + a * math.tau / seg), y, rz * math.sin(ph + a * math.tau / seg)))) for a in range(seg)])
        for A_, B_ in zip(rings, rings[1:]):
            if len(A_) == 1 and len(B_) == 1: continue
            for i in range(seg):
                j = (i + 1) % seg
                f = (A_[0], B_[j], B_[i]) if len(A_) == 1 else (A_[i], A_[j], B_[0]) if len(B_) == 1 else (A_[i], A_[j], B_[j], B_[i])
                try: bm.faces.new(f)
                except ValueError: pass
        for f in set(bm.faces) - before: f[kl] = self._k(key); f[el] = 1 if eye else 0

    def ball(self, piv, c, r, key, seg=12, rings=7, axis=(0, 1, 0), eye=False):
        """ellipsoid: r = (side, along axis, up) radii."""
        M = _axis_matrix(Vector(c), Vector(axis)) if Vector(axis).normalized() != Vector((0, 1, 0)) else Matrix.Translation(Vector(c))
        prof = [(-r[1] * math.cos(math.pi * i / rings), r[0] * math.sin(math.pi * i / rings), r[2] * math.sin(math.pi * i / rings)) for i in range(rings + 1)]
        self.lathe(piv, M, prof, key, seg, eye)

    def limb(self, piv, a, b, ra, rb, key, seg=8):
        a = Vector(a); b = Vector(b); d = b - a; L = d.length
        if L < 1e-5: return
        M = _axis_matrix(a, d)
        prof = [(-ra * .9, 0, 0), (-ra * .55, ra * .83, ra * .83), (0, ra, ra), (L, rb, rb), (L + rb * .55, rb * .83, rb * .83), (L + rb * .9, 0, 0)]
        self.lathe(piv, M, prof, key, seg)

    def cone(self, piv, a, b, r, key, seg=7, r2=0.0):
        a = Vector(a); b = Vector(b); d = b - a; L = d.length
        if L < 1e-5: return
        self.lathe(piv, _axis_matrix(a, d), [(0, 0, 0), (0, r, r), (L * .55, (r + r2) * .55 + r2 * .2, (r + r2) * .55 + r2 * .2), (L, r2, r2), (L, 0, 0)] if r2 > 0 else
                   [(0, 0, 0), (0, r, r), (L * .5, r * .62, r * .62), (L, 0, 0)], key, seg)

    def slab(self, piv, pts, th, key):
        """a thick flat polygon (wings, fan tails): pts in order, extruded th up and down."""
        bm = self._b(piv); kl = bm.faces.layers.int["key"]; el = bm.faces.layers.int["eye"]
        before = set(bm.faces)
        top = [bm.verts.new(Vector(p) + Vector((0, 0, th))) for p in pts]; bot = [bm.verts.new(Vector(p) - Vector((0, 0, th))) for p in pts]
        bm.faces.new(top); bm.faces.new(list(reversed(bot)))
        n = len(pts)
        for i in range(n):
            j = (i + 1) % n; bm.faces.new((top[i], bot[i], bot[j], top[j]))
        for f in set(bm.faces) - before: f[kl] = self._k(key); f[el] = 0


def build_animal(cid, png):
    cs, df = _load_creatures(); g = _param(cs, df, cid); cfg = ANIMALS[cid]
    main, belly, dark, acc, nose = cfg["c"]
    reset(); K = Kit()
    D = math.radians
    L = g("len", .98); leg = g("leg", .5); ch = g("chest", [.15, .215]); ru = g("rump", ch); nl = g("legs", 4)
    sprawl = g("sprawl", 0) or 0; pitch = D(g("bodyPitch", 0) or 0); foot = g("foot", "paw")
    # chibi proportions: short legs, round chubby body, a big head
    bird = nl == 2
    legH = leg * (.62 if not sprawl else .9) * (.85 if bird else 1)
    rx = max(ch[0], ru[0]) * 1.25; rz = max(ch[1], ru[1]) * 1.12; bl = L * .5 * (.78 if not sprawl else .9)
    if bird: bl = max(bl, rz * 1.1)
    if g("shell"): rz *= 1.1
    bz = legH + rz * .8
    K.pivot("root", None, (0, 0, 0)); K.pivot("body", "root", (0, 0, bz))
    body_axis = Vector((0, math.cos(pitch), math.sin(pitch)))
    K.ball("body", (0, 0, bz), (rx, bl, rz), main, 14, 8, axis=body_axis)
    K.ball("body", (0, -bl * .05, bz - rz * .28), (rx * .82, bl * .8, rz * .72), belly, 12, 6, axis=body_axis)   # a pale belly
    if cfg.get("wool"):
        for i in range(9):
            a = i / 9 * math.tau; K.ball("body", (math.cos(a) * rx * .78, math.sin(a) * bl * .72, bz + rz * .55), (rx * .42, rx * .42, rz * .38), main, 8, 5)
    if cfg.get("spots"):
        for (sx, sy, sz, s) in ((.75, .3, .45, .32), (-.7, -.35, .5, .38), (.2, -.6, .85, .3), (-.3, .45, .9, .26)):
            K.ball("body", (sx * rx, sy * bl, bz + (sz - .5) * rz * 1.6), (rx * s, bl * s * .8, rz * s * .5), cfg["spots"], 8, 4,
                   axis=(sx, 0, .4))
    if g("hump", 0): K.ball("body", (0, -bl * .05, bz + rz * .85), (rx * .55, bl * .4, g("hump") * .9), main, 10, 5)
    if g("shell"):
        K.ball("body", (0, 0, bz + rz * .15), (rx * 1.25, bl * 1.15, rz * 1.05), acc, 12, 6)
        for (sx, sy) in ((0, 0), (.5, .4), (-.5, .4), (.5, -.4), (-.5, -.4)):
            K.ball("body", (sx * rx * .9, sy * bl, bz + rz * 1.05 - abs(sx) * rz * .3), (rx * .3, bl * .3, rz * .12), "gold", 8, 3)
    if g("spines", 0):
        for i in range(5):
            y = bl * (.5 - i * .25); K.cone("body", (0, y, bz + rz * .9), (0, y - rz * .1, bz + rz * 1.35), rz * .16, acc, 6)
    # legs (children of root, as CreatureModel builds them)
    sideF = rx * .62; lr = max(g("legR", .05) * 1.9, legH * .2) * (.6 if bird else 1)
    if nl >= 4 or sprawl:
        legs = [("FL", -1, bl * .55), ("FR", 1, bl * .55), ("HL", -1, -bl * .55), ("HR", 1, -bl * .55)]
    elif nl == 2:
        legs = [("HL", -1, -bl * (g("legZ", .12) - .1)), ("HR", 1, -bl * (g("legZ", .12) - .1))]
    else:
        legs = []
    for nm, sx, y in legs:
        if sprawl:
            hip = (sx * rx * .8, y, legH); K.pivot("hip" + nm, "root", hip)
            kn = (sx * (rx * .8 + legH * 1.1), y, legH); K.pivot("knee" + nm, "hip" + nm, kn)
            K.limb("hip" + nm, hip, kn, lr * .8, lr * .7, main)
            K.limb("knee" + nm, kn, (kn[0], y, lr * .5), lr * .7, lr * .6, main)
            K.ball("knee" + nm, (kn[0], y + lr * .4, lr * .35), (lr * .9, lr * 1.1, lr * .45), dark, 8, 4)
            continue
        hip = (sx * sideF, y, legH); K.pivot("hip" + nm, "root", hip)
        kz = legH * .5; kn = (sx * sideF, y, kz); K.pivot("knee" + nm, "hip" + nm, kn)
        if bird:
            K.limb("hip" + nm, (hip[0], y, legH + rz * .2), kn, lr * .55, lr * .45, dark, 6)
            K.limb("knee" + nm, kn, (kn[0], y, lr * .3), lr * .4, lr * .35, dark, 6)
            for a in (-.5, 0, .5):
                tip = (kn[0] + math.sin(a) * lr * 2.4, y + math.cos(a) * lr * 2.4, lr * .2)
                K.limb("knee" + nm, (kn[0], y, lr * .25), tip, lr * .3, lr * .22, dark, 5)
            if foot == "web":
                K.slab("knee" + nm, [(kn[0], y, lr * .2), (kn[0] - lr * 1.3, y + lr * 2.2, lr * .2), (kn[0] + lr * 1.3, y + lr * 2.2, lr * .2)], lr * .08, dark)
            continue
        K.limb("hip" + nm, (hip[0], y, legH + rz * .25), kn, lr * 1.15, lr, main)
        K.limb("knee" + nm, kn, (kn[0], y, lr * .55), lr, lr * .95, main if foot != "hoof" else main)
        if foot == "hoof":
            K.lathe("knee" + nm, Matrix.Translation(Vector((kn[0], y, 0))) @ Matrix.Rotation(-math.pi / 2, 4, "X"),
                    [(0, 0, 0), (0, lr * 1.05, lr * 1.05), (lr * .9, lr * 1.0, lr * 1.0), (lr * .9, 0, 0)], dark, 8)
        else:
            K.ball("knee" + nm, (kn[0], y + lr * .35, lr * .45), (lr * 1.1, lr * 1.35, lr * .5), dark, 8, 4)
            if foot == "claw":
                for dx in (-.5, 0, .5): K.cone("knee" + nm, (kn[0] + dx * lr, y + lr * 1.4, lr * .3), (kn[0] + dx * lr * 1.2, y + lr * 2.0, lr * .1), lr * .2, "cream", 5)
    # neck and head
    neckAng = D(g("neckAng", 32)); hd = g("head", [.21, .088, .082]); sn = g("snout", [.17, .036, .034])
    nlen = max(g("neckLen", .3) * .45, rz * .3)
    front = Vector((0, bl * .78, bz + rz * .35))
    if bird and pitch > D(40): front = Vector((0, bl * .2, bz + rz * .95))
    K.pivot("neck", "body", front)
    nd = Vector((0, math.cos(neckAng), math.sin(neckAng))); hp = front + nd * nlen
    K.limb("neck", front - nd * rz * .2, hp, max(rz * .5, hd[1] * 1.4), max(rz * .42, hd[1] * 1.2), main, 10)
    K.pivot("head", "neck", hp)
    hr = max(hd[1], hd[2]) * 2.3; hr = max(hr, rz * (.95 if not sprawl else .75)); hr = min(hr, rz * 1.5)
    hl = hr * (1.0 + min(.25, hd[0] / max(hd[1], .01) * .05))
    hc = hp + Vector((0, hr * .35, hr * .3))
    headKey = cfg.get("headKey", main)
    K.ball("head", hc, (hr, hl * .95, hr * .92), headKey, 14, 8)
    # muzzle / beak
    beak = g("snoutCol") is not None
    sl = max(sn[0] * .8, hr * .25); sw = max(sn[1] * 2.0, hr * .32); sh = max(sn[2] * 2.0, hr * .26)
    if beak:
        K.cone("head", hc + Vector((0, hl * .8, -hr * .1)), hc + Vector((0, hl * .8 + max(sl, hr * .45), -hr * .2)), hr * .26, nose, 7)
    else:
        mz = hc + Vector((0, hl * .78, -hr * .28)); sw = min(sw, hr * .55); sh = min(sh, hr * .45)
        K.ball("head", mz + Vector((0, sl * .3, 0)), (sw, sl * .7 + hr * .18, sh), belly if cid not in ("pig",) else main, 10, 6)
        K.ball("head", mz + Vector((0, sl * .3 + sl * .7 + hr * .14, sh * .45)), (sw * .42, hr * .08, sh * .32), nose, 8, 4)
        if g("tusks", 0):
            for sx in (-1, 1): K.cone("head", mz + Vector((sx * sw * .8, sl * .6, -sh * .3)), mz + Vector((sx * sw * 1.1, sl * .9, sh * 1.1)), sw * .2, "cream", 5)
    K.marks["bite"] = ("head", hc + Vector((0, hl + sl * .8, -hr * .25)))
    if g("jaw", True) and not beak:
        K.pivot("jaw", "head", hc + Vector((0, hl * .35, -hr * .55)))
        K.ball("jaw", hc + Vector((0, hl * .75, -hr * .62)), (sw * .85, sl * .55 + hr * .15, sh * .4), belly, 8, 4)
    # eyes: big glossy (KK_Eye: CreatureModel colours them) with a white glint
    er = hr * (.24 if cid not in ("owl",) else .32); eu = .18
    for sx in (-1, 1):
        d = Vector((sx * .62, .78, eu)).normalized(); ep = hc + Vector((d.x * hr, d.y * hl * .95, d.z * hr * .92)) * .93
        if cid == "owl": K.ball("head", ep - d * er * .1, (er * 1.35, er * .35, er * 1.35), "sun", 10, 4, axis=d)
        K.ball("head", ep, (er * .8, er * .45, er), "black", 10, 5, axis=d, eye=True)
        K.ball("head", ep + d * er * .38 + Vector((0, 0, er * .45)) + Vector((sx * er * .15, 0, 0)), (er * .22, er * .12, er * .22), "snow", 6, 3, axis=d)
    if g("comb"):
        for i in range(3): K.ball("head", hc + Vector((0, hl * (.35 - i * .3), hr * .95)), (hr * .14, hr * .2, hr * .26), "red", 8, 4)
        K.ball("head", hc + Vector((0, hl * .85, -hr * .65)), (hr * .14, hr * .12, hr * .22), "red", 8, 4)
    if g("beard"): K.cone("head", hc + Vector((0, hl * .7, -hr * .7)), hc + Vector((0, hl * .65, -hr * 1.3)), hr * .2, acc, 6)
    if g("mane", 0):
        for i in range(4):
            t = i / 3; p = front.lerp(hp, t) + Vector((0, -rz * .25, rz * .45 + hr * .1))
            K.ball("neck", p, (rz * .16, rz * .3, rz * .3), acc, 8, 4)
        K.ball("head", hc + Vector((0, -hl * .1, hr * .9)), (hr * .22, hr * .35, hr * .25), acc, 8, 4)
    # ears
    ear = g("ear", "point"); es = max(g("earSize", .1) * 1.4, hr * .35) if ear != "long" else max(g("earSize", .1) * 1.1, hr * .9)
    if ear not in ("", "none"):
        for sx, nm in ((-1, "earL"), (1, "earR")):
            base = hc + Vector((sx * hr * .55, -hl * .1, hr * .72)); K.pivot(nm, "head", base)
            if ear == "round": K.ball(nm, base + Vector((sx * es * .1, 0, es * .3)), (es * .5, es * .2, es * .45), acc, 10, 5)
            elif ear == "long":
                K.ball(nm, base + Vector((sx * es * .08, -es * .05, es * .5)), (es * .22, es * .12, es * .55), main, 10, 5)
                K.ball(nm, base + Vector((sx * es * .08, es * .03, es * .5)), (es * .13, es * .08, es * .42), acc, 8, 4)
            elif ear == "droop": K.ball(nm, base + Vector((sx * es * .45, es * .1, -es * .05)), (es * .45, es * .3, es * .14), acc, 8, 4, axis=(sx, .2, -.6))
            elif ear == "leaf": K.ball(nm, base + Vector((sx * es * .45, 0, es * .1)), (es * .5, es * .14, es * .25), main, 8, 4, axis=(sx, 0, .35))
            else:
                K.cone(nm, base, base + Vector((sx * es * .3, -es * .05, es * .9)), es * .38, main, 7)
                K.cone(nm, base + Vector((0, es * .1, es * .05)), base + Vector((sx * es * .25, es * .02, es * .7)), es * .22, acc, 6)
    # horns (left out of the height: mesh name ..._horn)
    horn = g("horn", "") or ""; hs = max(g("hornSize", .3) * .8, hr * .5)
    if horn:
        for sx in (-1, 1):
            b0 = hc + Vector((sx * hr * .35, -hl * .05, hr * .8))
            if horn == "antler":
                t1 = b0 + Vector((sx * hs * .3, -hs * .1, hs * .55)); t2 = t1 + Vector((sx * hs * .25, -hs * .15, hs * .45))
                K.limb("head:horn", b0, t1, hs * .07, hs * .06, acc, 6); K.limb("head:horn", t1, t2, hs * .06, hs * .045, acc, 6)
                K.limb("head:horn", t1, t1 + Vector((0, hs * .2, hs * .3)), hs * .05, hs * .04, acc, 6)
                K.limb("head:horn", t2, t2 + Vector((sx * hs * .05, hs * .2, hs * .25)), hs * .045, hs * .035, acc, 6)
                if g("tines", 3) > 3: K.limb("head:horn", t2, t2 + Vector((sx * hs * .25, -hs * .1, hs * .2)), hs * .04, hs * .03, acc, 6)
            elif horn == "palm":
                K.limb("head:horn", b0, b0 + Vector((sx * hs * .3, 0, hs * .15)), hs * .08, hs * .07, acc, 6)
                K.ball("head:horn", b0 + Vector((sx * hs * .6, -hs * .05, hs * .3)), (hs * .4, hs * .28, hs * .07), acc, 10, 4, axis=(0, 1, .2))
            elif horn == "back": K.cone("head:horn", b0, b0 + Vector((sx * hs * .1, -hs * .6, hs * .6)), hs * .13, acc, 7)
            elif horn == "curl":
                for i in range(5):
                    a = i / 4 * 4.2; K.ball("head:horn", b0 + Vector((sx * hs * (.15 + i * .05), -hs * .35 * math.sin(a), hs * .35 * (1 - math.cos(a)))), (hs * .14, hs * .14, hs * .14), acc, 8, 4)
            elif horn == "bull": K.cone("head:horn", b0, b0 + Vector((sx * hs * .7, hs * .1, hs * .45)), hs * .14, acc, 7)
            elif horn == "dragon": K.cone("head:horn", b0, b0 + Vector((sx * hs * .2, -hs * .8, hs * .55)), hs * .16, acc, 7)
    # tail
    tail = g("tail", "bushy"); tl = (g("tailLen", .52) or 0) * .7; tr = max(g("tailR", .055) * 1.6, rz * .12)
    ta = D(g("tailAng", -38)); ns = max(1, min(3, int(g("tailSegs", 4))))
    if tl > 0.001:
        tb = Vector((0, -bl * .9, bz + rz * .25)); td = Vector((0, -math.cos(ta), math.sin(ta)))
        if tail == "fan":
            K.pivot("tail0", "body", tb); spread = D(g("tailSpread", 32))
            pts = [tb] + [tb + Vector((math.sin(a) * tl * 1.3, -math.cos(a) * tl * 1.3, math.sin(ta) * tl)) for a in (-spread, -spread / 2, 0, spread / 2, spread)]
            K.slab("tail0", pts, tl * .06, acc if cid in ("chicken",) else main)
        else:
            par = "body"; p = tb
            for i in range(ns):
                nm = "tail%d" % i; K.pivot(nm, par, p); seg_l = tl / ns; q = p + td * seg_l
                f0 = 1 - i / ns; f1 = 1 - (i + 1) / ns
                if tail == "bushy": r0, r1 = tr * (1 + .6 * math.sin(math.pi * (i + .5) / ns)), tr * (1 + .5 * math.sin(math.pi * (i + 1) / ns))
                elif tail == "tuft": r0, r1 = tr * .45, tr * .4
                else: r0, r1 = tr * (.4 + .6 * f0), tr * (.35 + .6 * f1)
                k = acc if (i == ns - 1 and tail in ("bushy",) and acc != main) else main
                if tail == "bushy": K.ball(nm, (p + q) / 2, (r0, seg_l * .65, r0), k if i == ns - 1 else main, 10, 5, axis=td)
                else: K.limb(nm, p, q, r0, r1, main, 8)
                if i == ns - 1 and tail == "tuft": K.ball(nm, q, (tr * 1.1, tr * 1.3, tr * 1.1), acc, 8, 4)
                if i == ns - 1 and g("tailSpade"): K.cone(nm, q, q + td * tr * 2, tr * 1.2, acc, 6)
                par = nm; p = q
    # wings: spread along +-X at rest (CreatureModel folds them)
    wing = g("wing", "") or ""; W = (g("wingSpan", 1) or 1) * .75; Cw = (g("wingChord", .35) or .35) * .9
    if wing:
        for sx, nm in ((-1, "L"), (1, "R")):
            sh = Vector((sx * rx * .7, bl * .2, bz + rz * .55)); K.pivot("wing" + nm, "body", sh)
            E = sh + Vector((sx * W * .45, 0, 0)); K.pivot("wingOut" + nm, "wing" + nm, E)
            if wing == "bat":
                K.limb("wing" + nm, sh, E, W * .04, W * .035, dark, 6)
                K.slab("wing" + nm, [sh, E, E + Vector((0, -W * .35, 0)), sh + Vector((0, -W * .3, 0))], W * .012, main)
                tip = E + Vector((sx * W * .5, W * .05, 0))
                K.limb("wingOut" + nm, E, tip, W * .035, W * .02, dark, 6)
                K.slab("wingOut" + nm, [E, tip, E + Vector((sx * W * .42, -W * .28, 0)), E + Vector((sx * W * .2, -W * .25, 0)), E + Vector((0, -W * .35, 0))], W * .012, main)
            else:
                th = max(W * .03, Cw * .08)
                K.slab("wing" + nm, [sh, E, E + Vector((0, -Cw, 0)), sh + Vector((0, -Cw * .9, 0))], th, main)
                K.slab("wingOut" + nm, [E, E + Vector((sx * W * .45, -Cw * .2, 0)), E + Vector((sx * W * .3, -Cw * .9, 0)), E + Vector((0, -Cw, 0))], th * .8, acc)
    K.marks["saddle"] = ("root", Vector((0, -L * (g("saddleZ", -.14) or 0) * .5, bz + rz * .95 + (g("saddleUp", 0) or 0))))
    _emit_animal(K, cid, png)


def _emit_animal(K, cid, png):
    """empties for the pivots (unrotated), one mesh per pivot (parts on the pivot "head:horn" -> mesh head_horn under head), atlas UVs."""
    at = atlas_mat(); ey = eye_mat()
    allz = [v.co.z for bm in K.bm.values() for v in bm.verts]; z0, z1 = min(allz), max(allz); dz = max(z1 - z0, 1e-4)
    emp = {}
    for nm in K.order:
        parent, pos = K.piv[nm]; e = bpy.data.objects.new(nm, None); bpy.context.scene.collection.objects.link(e)
        e.empty_display_size = .05
        if parent: e.parent = emp[parent]; e.location = pos - K.piv[parent][1]
        else: e.location = pos
        emp[nm] = e
    for mk, (piv, pos) in K.marks.items():
        e = bpy.data.objects.new(mk, None); bpy.context.scene.collection.objects.link(e); e.parent = emp[piv]; e.location = Vector(pos) - K.piv[piv][1]
    for key, bm in K.bm.items():
        piv, _, tag = key.partition(":")
        kl = bm.faces.layers.int["key"]; el = bm.faces.layers.int["eye"]; uvl = bm.loops.layers.uv.verify()
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
        for f in bm.faces:
            f.material_index = 1 if f[el] else 0; f.smooth = True
            for lo in f.loops:
                c, r, v0, v1 = P[K.keys[f[kl]]]; t = (lo.vert.co.z - z0) / dz; v = v0 + (v1 - v0) * (1 - t)
                lo[uvl].uv = ((c + 0.33) / 8, 1 - (r + 0.04 + 0.92 * v) / 4)
        off = K.piv[piv][1]
        for v in bm.verts: v.co -= off
        me = bpy.data.meshes.new(piv + ("_" + tag if tag else "_m")); bm.to_mesh(me); bm.free()
        me.materials.append(at); me.materials.append(ey)
        o = bpy.data.objects.new(me.name, me); bpy.context.scene.collection.objects.link(o); o.parent = emp[piv]
    os.makedirs(OUT, exist_ok=True)
    select_only(list(bpy.data.objects))
    bpy.ops.export_scene.gltf(filepath=os.path.join(OUT, "a_" + cid + ".glb"), export_format="GLB", use_selection=True, export_yup=True,
                              export_animations=False, export_extras=False)
    if png: render("a_" + cid)


if __name__ == "__main__":
    main()
