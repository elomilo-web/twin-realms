"""Blocky toy versions of the game's monsters and animals (Twin Realms; chibi 2026-12-04, blocky Minecraft-like 2026-12-05).

Run headless (never the interactive Blender the owner may be using):
    "C:\\Program Files\\Blender Foundation\\Blender 5.3\\blender.exe" -b --factory-startup -P tools/kaykit/kk_creatures.py -- <what> [names...] [--png]
  what = rigged  : the clip-animated monsters (assets/models/monsters/<name>.glb) remade -> assets/models/creatures_kk/<name>.glb
         animals : the procedural animals (data/creatures.json ids) as pivot-part models -> assets/models/creatures_kk/a_<id>.glb
         props   : kk_made-style pieces (door shield, toy arrow) -> assets/models/env/kk_made/<name>.gltf
         atlas   : only rewrite the pixel atlas
         all     : everything
  names = only these (default: every one in the tables below). --png also renders a check picture of each to
  tools/kaykit/creature_renders/ (Workbench, no window; .gdignore keeps Godot out). --pose also renders <name>_pose.png
  (rigged: the middle of the move clip) to see the parts follow their bones.

Style: blocky Minecraft-like toys. Every part is a crisp box (no bevel); box heads with a box snout, flat square eyes (a black
square with a white glint pixel), box ears, box legs. Every face is UV'd onto a tile of the pixel atlas kc_mob_pixels.png
(written by this script: 8 x 8 "pixels" of one colour with a little brightness noise per colour key, nearest filtered), with
about the same pixel size over the whole model.

rigged: the old model is imported with its armature and clips (Idle, Run, Attack, HitReact, Death ... the names Enemy.BuildModel
picks). Armatures with a scale / rotation (the Quaternius wolf, deer and dragon are scaled 100) are first applied to identity
(bone location keys scaled to match) - without that Godot measures the skinned mesh 100x too big and Enemy.BuildModel shrinks
the model to nothing (the "invisible wolves" of 2026-12-05). Then the organic skin becomes one box per bone (rigidly bound to
it; heads, jaws and cfg worldBox bones axis-aligned, the face bone split into cranium + snout with the square eyes), and every
other island (teeth, claws, horns, caps, eyes, glows) becomes one box on its main bone; thin sheets (wings, membranes) and
cfg keep / keepObj materials keep their own (decimated) shape. Same bones, same clips.

animals: each species is built from boxes on empties named after CreatureModel's pivots (root, body, hipFL/kneeFL ...,
neck, head, jaw, earL/R, tail0.., wingL/wingOutL ..., plus marker empties bite and saddle), so CreatureModel's procedural
animation moves the parts exactly as before (CreatureModel.cs, creatures.json "kaykit").
Facing: animals Blender +Y = the game's forward (-Z); rigged models Blender -Y; feet on z = 0.
"""
import bpy, bmesh, math, os, sys, json, struct, zlib, random
from mathutils import Vector, Matrix

REPO = r"C:\Users\traec\Documents\GitHub\twin-realms"
SRC = os.path.join(REPO, "assets", "models", "monsters")
OUT = os.path.join(REPO, "assets", "models", "creatures_kk")
ATLAS = os.path.join(OUT, "kc_mob_pixels.png")

# ------------------------------------------------------------------ pixel atlas: key -> (hex, brightness noise)
COL = dict(
    stone=("8a8f99", .08), steel=("9aa8bc", .07), clay=("c4744a", .08), black=("26232c", .02), wood=("a06a3a", .09), grey=("8e8e98", .07),
    fire=("f6722a", .08), umber=("6e4c32", .08),
    white=("eeeae2", .05), tan=("dcb47e", .08), slate=("727c94", .08), purple=("8c5cc4", .08), magenta=("d24aa4", .08), teal=("3aaaa2", .08),
    lime=("8cd84a", .08), coral=("f2826e", .07),
    sea=("3a9ada", .07), green=("4caa4a", .09), pink=("f28ab2", .07), red=("da3c3c", .08), orange=("f28c2a", .08), yellow=("f8d43c", .07),
    sky=("7ccaf2", .06), sunset=("f2a262", .07),
    cream=("f4e8c6", .05), gold=("eab232", .08), blue=("3c6cda", .07), jade=("3aba8a", .07), emerald=("2a9c5c", .08),
    snow=("fbfbfb", .03), silver=("c6cad2", .06), ash=("9c9ea8", .07), charcoal=("4c4e58", .08), ink=("1e1e26", .03),
    brown=("7c5232", .09), choc=("5c3c26", .09), peach=("f8caa2", .05), fawn=("c4925c", .08), olive=("8c9c3c", .08), moss=("6a9c3a", .09),
    rose=("f8bccb", .05), mint=("aaeacc", .05), lilac=("cab2f2", .06), plum=("5c3c7c", .08), navy=("2c3c6c", .07), sun=("fff29c", .04),
    rust=("b25a2a", .09), honey=("e2a242", .07), ice=("d2f2ff", .04), denim=("4c6caa", .07),
)
KEYS = list(COL)
GRID, CELL, PIX, SC, PAD = 8, 32, 16, 1, 8         # 8 tiles a row, 32 texel cells, 16 x 16 pixels of 1 texel, 8 texel padding
AW = GRID * CELL; AH = GRID * CELL
PS = [0.05]                                         # the model's pixel size (metres a pixel), set per model
RNG = random.Random(1)


def _png(path, w, h, rows):
    raw = b"".join(b"\x00" + bytes(r) for r in rows)
    def chunk(t, d): return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xffffffff)
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))


def make_atlas():
    assert len(KEYS) <= GRID * GRID
    rng = random.Random(42)
    rows = [[0] * (AW * 4) for _ in range(AH)]
    for i, k in enumerate(KEYS):
        hx, amp = COL[k]; base = [int(hx[j:j + 2], 16) for j in (0, 2, 4)]
        fac = [[1 + rng.uniform(-amp, amp) - (amp * 1.2 if rng.random() < .12 else 0) for _ in range(PIX)] for _ in range(PIX)]
        ox, oy = (i % GRID) * CELL, (i // GRID) * CELL
        for y in range(CELL):
            py = min(PIX - 1, max(0, (y - PAD) // SC))
            for x in range(CELL):
                px = min(PIX - 1, max(0, (x - PAD) // SC)); f = fac[py][px]
                o = (ox + x) * 4; r = rows[oy + y]
                r[o:o + 4] = [max(0, min(255, int(c * f))) for c in base] + [255]
    os.makedirs(OUT, exist_ok=True); _png(ATLAS, AW, AH, rows)


def atlas_mat():
    m = bpy.data.materials.get("KK_Creature")
    if m: return m
    if not os.path.exists(ATLAS): make_atlas()
    m = bpy.data.materials.new("KK_Creature"); m.use_nodes = True
    nt = m.node_tree; b = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    t = nt.nodes.new("ShaderNodeTexImage"); t.image = bpy.data.images.load(ATLAS, check_existing=True); t.interpolation = "Closest"
    nt.links.new(t.outputs[0], b.inputs["Base Color"]); b.inputs["Roughness"].default_value = 0.85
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


def mat_for(m):
    if m == "eye": return eye_mat()
    if m.startswith("glow:"): return glow_mat(m[5:])
    return atlas_mat()


def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    RNG.seed(1)


def select_only(objs, active=None):
    for o in bpy.data.objects:
        try: o.select_set(False)
        except RuntimeError: pass
    for o in objs: o.select_set(True)
    bpy.context.view_layer.objects.active = active or objs[0]


# ================================================================== box builder (shared)
class BM:
    """one bmesh with UVs, a deform layer and a material list ("atlas", "eye", "glow:<hex>")."""
    def __init__(self):
        self.bm = bmesh.new(); self.uvl = self.bm.loops.layers.uv.new("UVMap"); self.dl = self.bm.verts.layers.deform.verify()
        self.mats = ["atlas"]; self.made = []

    def mi(self, m):
        if m not in self.mats: self.mats.append(m)
        return self.mats.index(m)


def _tile_uv(face, uvl, key, ab, w, h):
    """face loops -> a sub-rect of the key's pixel tile: ab = (a, b) in 0..1 per loop (b = 1 at the top), w / h the face size."""
    key = key if key in COL else "grey"
    nw = max(1, min(PIX, int(round(w / PS[0])))); nh = max(1, min(PIX, int(round(h / PS[0]))))
    i0 = RNG.randint(0, PIX - nw); j0 = RNG.randint(0, PIX - nh)
    i = KEYS.index(key); tx = (i % GRID) * CELL + PAD; ty = (i // GRID) * CELL + PAD
    for lo, (a, b) in zip(face.loops, ab):
        px = tx + (i0 + a * nw) * SC; py = ty + (j0 + (1 - b) * nh) * SC
        lo[uvl].uv = (px / AW, 1 - py / AH)


def _frame(origin, axis):
    """a frame whose local y is axis and whose local x stays as close to the model's side (world X) as it can."""
    y = Vector(axis).normalized(); X = Vector((1, 0, 0))
    r = X if abs(y.dot(X)) < .85 else Vector((0, -1, 0))
    x = (r - y * r.dot(y)).normalized(); z = x.cross(y)
    M = Matrix((x, y, z)).transposed().to_4x4(); M.translation = Vector(origin); return M


def box(B, M, lo, hi, key, mat="atlas", taper=(1.0, 1.0), gi=None):
    """a crisp box lo..hi in frame M (taper scales x / z at the +y end). Faces UV'd to the key's pixel tile."""
    lo = Vector(lo); hi = Vector(hi)
    for i in range(3):
        if hi[i] - lo[i] < 1e-4: c = (hi[i] + lo[i]) / 2; lo[i] = c - 5e-5; hi[i] = c + 5e-5
    cx, cz = (lo.x + hi.x) / 2, (lo.z + hi.z) / 2
    V = {}; idx = {}
    for i in (0, 1):
        for j in (0, 1):
            for k in (0, 1):
                x = (lo.x, hi.x)[i]; y = (lo.y, hi.y)[j]; z = (lo.z, hi.z)[k]
                if j == 1: x = cx + (x - cx) * taper[0]; z = cz + (z - cz) * taper[1]
                v = B.bm.verts.new(M @ Vector((x, y, z))); V[i, j, k] = v; idx[v] = (i, j, k); B.made.append(v)
                if gi is not None: v[B.dl][gi] = 1.0
    ctr = M @ ((lo + hi) / 2); ext = hi - lo; m_i = B.mi(mat)
    for n in range(3):
        u, w_ = {0: (1, 2), 1: (0, 2), 2: (0, 1)}[n]
        for s in (0, 1):
            cs = []
            for a, b in ((0, 0), (1, 0), (1, 1), (0, 1)):
                t = [0, 0, 0]; t[n] = s; t[u] = a; t[w_] = b; cs.append(V[tuple(t)])
            try: f = B.bm.faces.new(cs)
            except ValueError: continue
            f.normal_update()
            fc = sum((v.co for v in cs), Vector()) / 4
            if f.normal.dot(fc - ctr) < 0: f.normal_flip()
            f.material_index = m_i; f.smooth = False
            _tile_uv(f, B.uvl, key, [(idx[l.vert][u], idx[l.vert][w_]) for l in f.loops], ext[u], ext[w_])
    return list(V.values())


def slab(B, pts, th, key, mat="atlas", gi=None):
    """a flat polygon prism (wings, fan tails): pts in order (z up), th half thickness."""
    pts = [Vector(p) for p in pts]; m_i = B.mi(mat)
    top = [B.bm.verts.new(p + Vector((0, 0, th))) for p in pts]; bot = [B.bm.verts.new(p - Vector((0, 0, th))) for p in pts]
    for v in top + bot:
        B.made.append(v)
        if gi is not None: v[B.dl][gi] = 1.0
    xs = [p.x for p in pts]; ys = [p.y for p in pts]; x0, x1, y0, y1 = min(xs), max(xs), min(ys), max(ys)
    W = max(x1 - x0, 1e-4); H = max(y1 - y0, 1e-4)
    def ab(v): return ((v.co.x - x0) / W, (v.co.y - y0) / H)
    for ring, up in ((top, True), (list(reversed(bot)), False)):
        f = B.bm.faces.new(ring); f.normal_update()
        if (f.normal.z > 0) != up: f.normal_flip()
        f.material_index = m_i; _tile_uv(f, B.uvl, key, [ab(l.vert) for l in f.loops], W, H)
    n = len(pts)
    for i in range(n):
        j = (i + 1) % n; f = B.bm.faces.new((top[i], bot[i], bot[j], top[j])); f.material_index = m_i
        _tile_uv(f, B.uvl, key, [(0, 1), (0, 0), (1, 0), (1, 1)], (pts[j] - pts[i]).length, th * 2)
    bmesh.ops.recalc_face_normals(B.bm, faces=[f for f in B.bm.faces if f.verts[0] in top or f.verts[0] in bot])


def _pct(vals, f):
    if not vals: return 0.0
    s = sorted(vals); return s[min(len(s) - 1, max(0, int(f * (len(s) - 1))))]


# ================================================================== rigged monsters (clip animated)
# per model: head = head bones (blown up by hs around the first one's joint; the first is the face bone unless faceBone);
# thick = limb fattening; mats = old material -> colour key (G_Glow_* keep their glow); organic = materials whose faces become the
# per-bone boxes (default ORGANIC); keep = materials whose islands keep their own shape (default SHEETS); keepObj = objects kept
# whole; eyeKey = the square eyes' colour; autoEyes False = no drawn eyes (the model's own eye islands become boxes);
# eyeMats = eye materials dropped when the face draws its own; ears = (kind, size, key); snout False = no cranium / snout split;
# worldBox = more bones built axis-aligned; skip = bones without a box; bones = bone name prefix -> colour key.
ORGANIC = ("G_Fur", "G_Leather", "G_Scales", "G_Bark", "G_Rock", "G_Moss", "G_Cloth_Black")
SHEETS = ("TR_Membrane", "TR_Wing", "Wings")
HS_K = 1.0   # how much of each model's chibi head scale the blocky look keeps
# the quadruped rigs' shoulder / hip bones: their flank skin joins the body box
QUAD_MERGE = {"fleg_l0": "chest", "fleg_r0": "chest", "bleg_l0": "hips", "bleg_r0": "hips",
              "shoulder_l": "chest", "shoulder_r": "chest", "hip_l": "hips", "hip_r": "hips"}
QT_MERGE = {"Back": "Torso", "Torso2": "Torso", "Torso3": "Torso", "FrontShoulder.L": "Torso", "FrontShoulder.R": "Torso",
            "BackShoulder.L": "Torso", "BackShoulder.R": "Torso", "BackLeg.L": "Torso", "BackLeg.R": "Torso", "Neck1": "Torso"}
RIGGED = {
    "slime":       dict(head=[], organic=("TR_Slime",), faceBone="root", blob=("root", "top"), mats={"TR_Slime": "lime", "TR_SlimeCore": "green"}, worldBox=["root", "top"]),
    "toxicBlob":   dict(head=[], organic=("TR_Slime",), faceBone="root", blob=("root", "top"), mats={"TR_Slime": "olive", "TR_SlimeCore": "yellow"}, worldBox=["root", "top"]),
    "spikeSlime":  dict(head=[], organic=("TR_Slime",), faceBone="root", blob=("root", "top"), mats={"TR_Slime": "sea", "TR_SlimeCore": "mint", "TR_Claw": "cream"}, worldBox=["root", "top"]),
    "giantRat":    dict(head=["head", "neck"], hs=1.45, thick=1.2, mats={"G_Fur": "slate", "G_Leather": "rose", "TR_Bone": "cream", "TR_Claw": "cream", "TR_EyeDark": "black"}, bones={"tail": "rose"}, ears=("round", 1.0, "rose"), nose="pink"),
    "giantSpider": dict(head=["head"], hs=1.3, eyeKey="red", eyeSide=.4, thick=1.3, mats={"G_Leather": "charcoal", "TR_Claw": "ink", "TR_EyeDark": "red"}, snout=False),
    "viper":       dict(head=["head"], hs=1.9, thick=1.3, mats={"G_Scales": "lime", "TR_Bone": "cream", "TR_EyeDark": "black"}, bones={"spine1": "green", "spine3": "green", "spine5": "green", "spine7": "green", "spine9": "green", "spine11": "green", "spine13": "green"}),
    "giantWasp":   dict(head=["head"], hs=1.35, thick=1.3, mats={"G_Leather": "yellow", "TR_Claw": "ink", "TR_EyeDark": "black", "TR_Wing": "ice"}, bones={"abdomen": "yellow", "leg": "ink"}, snout=False),
    "giantCrab":   dict(head=[], thick=.8, mats={"G_Leather": "red", "TR_Claw": "coral", "TR_EyeDark": "black"}, autoEyes=False),
    "flameSkull":  dict(head=["skull"], hs=1.0, organic=("TR_Bone",), mats={"TR_Bone": "cream"}, eyeKey="fire", eyeMat="glow:ff9a3a", snout=False, flames="skull", dropMats=("G_Glow_ff9a3a",)),
    "ghost":       dict(head=[], blob=("root", "head"), dropMats=("TR_EyeDark",), organic=("TR_Ghost",), mats={"TR_Ghost": "ice", "TR_Bone": "white", "TR_EyeDark": "navy"}, eyeKey="navy", snout=False),
    "myconid":     dict(head=["head"], hs=1.2, eyeUp=.0, thick=1.2, mats={"G_Leather": "cream", "TR_Cap": "red", "TR_Gills": "peach"}, snout=False, lump=("TR_Cap", "TR_Gills")),
    "mushroomKing": dict(head=["head"], hs=1.2, thick=1.2, mats={"G_Leather": "cream", "TR_Cap": "purple", "TR_Gills": "lilac"}, snout=False, lump=("TR_Cap", "TR_Gills")),
    "goleling":    dict(head=["head"], hs=1.3, thick=1.1, mats={"G_Rock": "tan", "G_Moss": "green"}, snout=False, eyeKey="ink"),
    "earthGolem":  dict(head=["head"], hs=1.25, thick=1.1, mats={"G_Rock": "stone", "G_Moss": "moss"}, snout=False, eyeKey="ink"),
    "cactusFiend": dict(head=["head"], hs=1.3, thick=1.15, mats={"G_Bark": "green", "TR_Claw": "cream"}, snout=False),
    "wyvern":      dict(head=["head", "jaw"], hs=1.9, thick=1.2, mats={"G_Scales": "teal", "TR_Bone": "cream", "TR_Membrane": "sky"}),
    "raptor":      dict(head=["head", "jaw"], hs=1.45, thick=1.2, mats={"G_Scales": "orange", "TR_Bone": "cream", "TR_Claw": "cream", "TR_EyeDark": "black"}),
    "kitsune":     dict(head=["head"], hs=1.5, thick=1.2, mats={"G_Fur": "orange"}, ears=("point", 1.2, "orange"), bones={"tail0_5": "cream", "tail1_5": "cream", "tail2_5": "cream"}, nose="ink"),
    "rabbit":      dict(head=["head"], hs=1.55, thick=1.0, mats={"G_Fur": "cream", "TR_EyeDark": "black"}, ears=("long", 1.1, "cream"), snout=False, nose="pink"),
    "boar":        dict(head=["head"], hs=1.6, thick=1.0, mats={"G_Fur": "clay", "TR_Bone": "cream", "TR_EyeDark": "black"}, ears=("point", .8, "wood"), nose="rose"),
    "hound":       dict(head=["head", "jaw"], hs=1.4, thick=1.2, mats={"G_Fur": "purple", "G_Leather": "purple", "TR_Bone": "cream"}, ears=("point", 1.0, "plum"), nose="ink"),
    "shadeStag":   dict(head=["head"], hs=1.35, thick=1.2, mats={"G_Fur": "purple", "G_Cloth_Black": "plum", "TR_Bone": "lilac", "TR_EyeDark": "black"}, dropMats=("TR_Bone",), antlers=(1.5, "lilac"), nose="ink"),
    "skeleton":    dict(head=["head"], hs=1.35, thick=1.0, organic=("TR_Bone",), mats={"TR_Bone": "white", "G_Metal_Rust": "rust"}, snout=False, eyeKey="ink"),
    # Quaternius rigs (armature scaled 100: applied to 1 first)
    "wolf":        dict(head=["Head"], hs=1.3, thick=1.15, organic=("Main", "Main_Light"), merge=QT_MERGE, worldBox=["Torso"], eyeMats=("Eyes_Black",), mats={"Main": "silver", "Main_Light": "snow", "Nose": "ink", "Eyes_Black": "black"}, nose="ink", ears=("point", 1.4, "silver"), skip=["Ear4.L", "Ear4.R"]),
    "deer":        dict(head=["Head"], hs=1.3, thick=1.15, organic=("Material", "Material.003", "Material.010", "Material.011"), dropObj=("Stag_Horns",), antlers=(1.6, "cream"), merge=QT_MERGE, worldBox=["Torso"], mats={"Material": "fawn", "Material.001": "cream", "Material.003": "choc", "Material.010": "tan", "Material.011": "cream"}, eyeMats=(), nose="ink"),
    "dragon":      dict(head=["Head", "Face", "Nose"], hs=1.25, thick=1.1, organic=("Main", "Belly"), eyeMats=("Eyes",), mats={"Main": "red", "Belly": "sun", "Claws": "cream", "Wings": "orange", "Eyes": "black"}, faceBone="Face", plateBones=("Wing2", "Wing3", "Wing4"), worldBox=["Body", "Shoulder.L", "Shoulder.R"]),
}


def _fcurves(act):
    out = []
    for L in getattr(act, "layers", []) or []:
        for st in L.strips:
            for cb in getattr(st, "channelbags", []) or []: out += list(cb.fcurves)
    if not out:
        try: out = list(act.fcurves)
        except AttributeError: pass
    return out


def _normalize(arm, meshes):
    """bone-parented meshes -> weighted to their bone; every mesh baked to world space; the armature applied to identity (its bone
    location keys scaled by the armature scale), so the glb's skinned mesh and its node agree on the size."""
    for o in meshes:
        if o.parent_type == "BONE" and o.parent_bone:
            bn = o.parent_bone; b = arm.data.bones[bn]   # its REST place (matrix_world follows the imported pose)
            mw = arm.matrix_world @ b.matrix_local @ Matrix.Translation((0, b.length, 0)) @ o.matrix_parent_inverse @ o.matrix_basis
            o.parent = None; o.matrix_world = mw
            for g in list(o.vertex_groups): o.vertex_groups.remove(g)
            vg = o.vertex_groups.new(name=bn); vg.add(list(range(len(o.data.vertices))), 1.0, "REPLACE")
    for o in meshes:
        mw = o.matrix_world.copy(); o.parent = None; o.data.transform(mw); o.matrix_world = Matrix.Identity(4)
    M = arm.matrix_world.copy()
    if all(abs(M[i][j] - (1 if i == j else 0)) < 1e-5 for i in range(4) for j in range(4)): return
    s = M.to_scale()[0]
    select_only([arm]); bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    if abs(s - 1) > 1e-4:
        for act in bpy.data.actions:
            for fc in _fcurves(act):
                if fc.data_path.endswith(".location"):
                    for kp in fc.keyframe_points:
                        kp.co[1] *= s; kp.handle_left[1] *= s; kp.handle_right[1] *= s
    print("[kk_creatures] armature applied, scale", round(s, 3))


def _islands(faces):
    left = set(faces); out = []
    while left:
        f0 = left.pop(); isl = [f0]; st = [f0]
        while st:
            f = st.pop()
            for e in f.edges:
                for g in e.link_faces:
                    if g in left: left.discard(g); isl.append(g); st.append(g)
        out.append(isl)
    return out


def _pca_frame(P):
    c = sum(P, Vector()) / len(P)
    C = Matrix(((0, 0, 0), (0, 0, 0), (0, 0, 0)))
    for p in P:
        d = p - c
        for i in range(3):
            for j in range(3): C[i][j] += d[i] * d[j]
    v = Vector((.31, .52, .79))
    for _ in range(40):
        v = C @ v
        if v.length < 1e-12: return None, c
        v.normalize()
    return v, c


def _head_box(B, pts, cfg, gi, key):
    """the face bone: axis-aligned cranium (+ snout when long), square eyes, nose and ears. Model forward = -Y."""
    ts = [-p.y for p in pts]; xs = [p.x for p in pts]; zs = [p.z for p in pts]
    t0, t1 = _pct(ts, .02), _pct(ts, .98); z0, z1 = _pct(zs, .03), _pct(zs, .97); H = max(z1 - z0, 1e-3); L = max(t1 - t0, 1e-3)
    cx = (_pct(xs, .03) + _pct(xs, .97)) / 2; hx = max(_pct([abs(x - cx) for x in xs], .92), H * .3)
    I = Matrix.Identity(4)
    if cfg.get("snout", True) and L > 1.3 * H:
        tc = t0 + max(H * 1.0, L * .5)
        cr = [p for p, t in zip(pts, ts) if t <= tc] or pts; sn = [p for p, t in zip(pts, ts) if t > tc] or pts
        cz0, cz1 = _pct([p.z for p in cr], .03), _pct([p.z for p in cr], .97)
        chx = max(_pct([abs(p.x - cx) for p in cr], .92), (cz1 - cz0) * .35)
        box(B, I, (cx - chx, -tc, cz0), (cx + chx, -t0, cz1), key, gi=gi)
        sz0, sz1 = _pct([p.z for p in sn], .06), _pct([p.z for p in sn], .94)
        sz1 = min(sz1, cz0 + (cz1 - cz0) * .62); sz0 = min(sz0, sz1 - (cz1 - cz0) * .25)
        shx = min(chx * .78, max(_pct([abs(p.x - cx) for p in sn], .9), chx * .4))
        box(B, I, (cx - shx, -t1, sz0), (cx + shx, -tc + (tc - t0) * .15, sz1), cfg.get("snoutKey", key), gi=gi)
        if cfg.get("nose"):
            nh = (sz1 - sz0) * .32
            box(B, I, (cx - shx * .42, -t1 - (sz1 - sz0) * .06, sz1 - nh), (cx + shx * .42, -t1 + (sz1 - sz0) * .2, sz1 + nh * .12), cfg["nose"], gi=gi)
        fy = -tc; zlo = max(sz1, cz0 + (cz1 - cz0) * .3); zhi = cz1
    else:
        chx = hx; cz0, cz1 = z0, z1
        box(B, I, (cx - chx, -t1, z0), (cx + chx, -t0, z1), key, gi=gi)
        if cfg.get("nose"):
            nh = H * .07
            box(B, I, (cx - chx * .16, -t1 - H * .04, z0 + H * .42 - nh), (cx + chx * .16, -t1 + H * .05, z0 + H * .42 + nh), cfg["nose"], gi=gi)
        fy = -t1; zlo = z0 + H * (.5 if cfg.get("nose") else .38); zhi = z1
        tc = t1
    if cfg.get("autoEyes", True):
        es = min(chx * 2 * .22, (zhi - zlo) * .75, (cz1 - cz0) * .3) * cfg.get("eyeK", 1.0)
        ez = (zlo + zhi) / 2 + (cz1 - cz0) * cfg.get("eyeUp", 0.0); ex = chx * cfg.get("eyeSide", .52); d = es * .14
        ek = cfg.get("eyeKey", "black")
        for sx in (-1, 1):
            x = cx + sx * ex
            box(B, I, (x - es / 2, fy - d, ez - es / 2), (x + es / 2, fy + d, ez + es / 2), ek, cfg.get("eyeMat", "atlas"), gi=gi)
            g = es * .42
            if ek not in ("snow", "white", "ice"):
                gx = x + sx * (es / 2 - g / 2)
                box(B, I, (gx - g / 2, fy - d * 1.6, ez + es / 2 - g), (gx + g / 2, fy + d, ez + es / 2), "snow", gi=gi)
    if cfg.get("ears"):
        kind, size, ekey = cfg["ears"]; s = size * max(chx, (cz1 - cz0) / 2) * .9
        ty = -(t0 + (tc - t0) * .45)
        for sx in (-1, 1):
            bx = cx + sx * chx * .58; b = Vector((bx, ty, cz1 - s * .1))
            if kind == "long":
                box(B, _frame(b, (sx * .12, 0, 1)), (-s * .2, 0, -s * .09), (s * .2, s * 1.7, s * .09), ekey, taper=(.85, 1), gi=gi)
                box(B, _frame(b + Vector((0, -s * .1, 0)), (sx * .12, 0, 1)), (-s * .1, s * .15, -s * .03), (s * .1, s * 1.5, s * .03), "pink", gi=gi)
            elif kind == "round":
                box(B, I, (bx - s * .32, ty - s * .1, cz1 - s * .1), (bx + s * .32, ty + s * .1, cz1 + s * .5), ekey, gi=gi)
            elif kind == "droop":
                box(B, _frame(b, (sx, 0, -.4)), (-s * .3, 0, -s * .08), (s * .3, s * .8, s * .08), ekey, gi=gi)
            else:
                box(B, _frame(b, (sx * .18, 0, 1)), (-s * .3, 0, -s * .12), (s * .3, s * .85, s * .12), ekey, taper=(.45, .8), gi=gi)
    if cfg.get("antlers"):   # box antlers (forward = -Y)
        sc_, akey = cfg["antlers"]; h = sc_ * (cz1 - cz0); w = h * .07
        for sx in (-1, 1):
            b0 = Vector((cx + sx * chx * .45, -(t0 + (tc - t0) * .55), cz1 - w))
            t1 = b0 + Vector((sx * h * .3, h * .1, h * .55)); t2 = t1 + Vector((sx * h * .25, h * .15, h * .45))
            bar(B, b0, t1, w, w, akey, gi); bar(B, t1, t2, w, w * .85, akey, gi)
            bar(B, t1, t1 + Vector((0, -h * .25, h * .3)), w * .8, w * .7, akey, gi)
            bar(B, t2, t2 + Vector((sx * h * .05, -h * .22, h * .25)), w * .75, w * .65, akey, gi)
            bar(B, t2, t2 + Vector((sx * h * .25, h * .1, h * .2)), w * .7, w * .6, akey, gi)


def bar(B, a, b, ra, rb, key, gi=None, rz=None, ov=.25, mat="atlas"):
    """a square bar from a to b (half width ra at a, rb at b; rz = half depth at a, default ra)."""
    a = Vector(a); b = Vector(b); d = b - a; L = d.length
    if L < 1e-5: return
    rz = rz or ra; M = _frame(a, d)
    box(B, M, (-ra, -min(ra, rz) * ov, -rz), (ra, L + min(ra, rz) * ov, rz), key, mat, taper=(rb / ra, rb / ra), gi=gi)


def _eig_frame(P):
    """centre and a right-handed frame of P's principal axes (largest spread first)."""
    import numpy as np
    A = np.array([tuple(p) for p in P]); c = A.mean(0); w, V = np.linalg.eigh(np.cov((A - c).T) + np.eye(3) * 1e-12)
    o = np.argsort(-w); x = Vector(V[:, o[0]]); y = Vector(V[:, o[1]]); z = x.cross(y)
    M = Matrix((x, y, z)).transposed().to_4x4(); M.translation = Vector(c); return M


def _plates(B, isl, key, mat, bones, gidx):
    groups = {}
    for v in isl["verts"]:
        ws = {n: w for n, w in isl["w"][v].items() if n in bones}
        if ws: groups.setdefault(max(ws, key=ws.get), []).append(isl["p"][v])
    for bn, P in groups.items():
        if len(P) < 3: continue
        M = _eig_frame(P); Mi = M.inverted(); L = [Mi @ p for p in P]
        lo = Vector([min(q[i] for q in L) for i in range(3)]); hi = Vector([max(q[i] for q in L) for i in range(3)])
        t = PS[0] * .3; cz = (hi.z + lo.z) / 2; lo.z, hi.z = cz - t, cz + t
        box(B, M, lo, hi, key, mat, gi=gidx(bn))


def _voxel_island(B, isl, key, mat, bones, gidx, vk=1.0):
    from mathutils.kdtree import KDTree
    vs = isl["verts"]; idx = {v: i for i, v in enumerate(vs)}; P = [isl["p"][v] for v in vs]
    me = bpy.data.meshes.new("vox_src"); me.from_pydata(P, [], [[idx[v] for v in fv] for fv in isl["faces"]]); me.update()
    o = bpy.data.objects.new("vox_src", me); bpy.context.scene.collection.objects.link(o)
    ext = max(max(p[i] for p in P) - min(p[i] for p in P) for i in range(3))
    md = o.modifiers.new("vox", "REMESH"); md.mode = "BLOCKS"; md.scale = .9; md.use_remove_disconnected = False
    md.octree_depth = max(2, min(8, int(round(math.log2(max(ext, 1e-4) / (PS[0] * 1.4 * vk) + 1e-9)))))
    if hasattr(md, "use_smooth_shade"): md.use_smooth_shade = False
    dg = bpy.context.evaluated_depsgraph_get(); ev = o.evaluated_get(dg); vm = ev.to_mesh()
    kd = KDTree(len(P))
    for i, p in enumerate(P): kd.insert(p, i)
    kd.balance()
    nv = []
    for v in vm.vertices:
        q = B.bm.verts.new(v.co.copy()); nv.append(q)
        _, i, _ = kd.find(v.co)
        for n, w in isl["w"][vs[i]].items():
            if n in bones and w > 0: q[B.dl][gidx(n)] = w
    m_i = B.mi(mat); s = PS[0] * 1.4 * vk
    for poly in vm.polygons:
        try: f = B.bm.faces.new([nv[i] for i in poly.vertices])
        except ValueError: continue
        f.material_index = m_i; f.smooth = False; f.normal_update()
        n = f.normal; ax = [i for i in range(3) if i != max(range(3), key=lambda k: abs(n[k]))]
        cs = [l.vert.co for l in f.loops]; lo = [min(c[a] for c in cs) for a in ax]; hi = [max(c[a] for c in cs) for a in ax]
        _tile_uv(f, B.uvl, key, [((c[ax[0]] - lo[0]) / max(hi[0] - lo[0], 1e-6), (c[ax[1]] - lo[1]) / max(hi[1] - lo[1], 1e-6)) for c in cs], s, s)
    ev.to_mesh_clear(); bpy.data.objects.remove(o, do_unlink=True); bpy.data.meshes.remove(me)


def _blocky_rebuild(meshes, arm, cfg):
    bones = arm.data.bones; Ai = arm.matrix_world.inverted()
    organic = set(cfg.get("organic", ORGANIC)); keep = set(cfg.get("keep", ())) | set(SHEETS); keepObj = set(cfg.get("keepObj", ()))
    heads = [h for h in cfg.get("head", []) if h in bones]; hs = 1 + (cfg.get("hs", 1.0) - 1) * HS_K
    faceBone = cfg.get("faceBone", heads[0] if heads else None)
    worldB = set(heads) | ({faceBone} if faceBone else set()) | set(cfg.get("worldBox", []))
    pivot = bones[heads[0]].head_local.copy() if heads else None
    eyeMats = set(cfg.get("eyeMats", ("TR_EyeDark",))) if cfg.get("autoEyes", True) and faceBone else set()
    eyeMats |= set(cfg.get("dropMats", ())); dropObj = set(cfg.get("dropObj", ()))
    thick = cfg.get("thick", 1.15); over = cfg.get("bones", {}); skip = set(cfg.get("skip", [])); merge = cfg.get("merge", QUAD_MERGE)
    worldB |= {t for s, t in merge.items() if t in bones and s in bones}

    def isorg(nm): return nm in organic or (nm.split(".")[0] in organic and nm not in cfg["mats"])

    def keyof(nm):
        if nm.startswith("G_Glow_"): return "fire"
        return cfg["mats"].get(nm) or cfg["mats"].get(nm.split(".")[0]) or "grey"

    def matof(nm): return "glow:" + nm[7:13] if nm.startswith("G_Glow_") else "atlas"

    per = {}; isls = []; allz = []
    for o in meshes:
        me = o.data
        if o.name.split(".")[0] in dropObj: continue
        if len(me.polygons) > 4000:
            dm = o.modifiers.new("kk_dec", "DECIMATE"); dm.ratio = 4000 / len(me.polygons)
            select_only([o]); bpy.ops.object.modifier_apply(modifier=dm.name); me = o.data
        M = Ai @ o.matrix_world
        gname = {g.index: g.name for g in o.vertex_groups}
        olds = [s.material.name if s.material else "" for s in o.material_slots]
        whole = o.name.split(".")[0] in keepObj
        bm = bmesh.new(); bm.from_mesh(me); dl = bm.verts.layers.deform.active
        def fname(f): return olds[f.material_index] if f.material_index < len(olds) else ""
        def wts(v): return {gname.get(g, ""): w for g, w in v[dl].items()} if dl else {}
        def pos(v, ws):
            p = M @ v.co
            if pivot is not None:
                wh = sum(w for n, w in ws.items() if n in heads)
                if wh > 0: p = pivot + (p - pivot) * (1 + (hs - 1) * min(1.0, wh))
            return p
        orgv = {}
        for f in bm.faces:
            nm = fname(f)
            if not whole and isorg(nm):
                for v in f.verts: orgv[v] = nm
        for v, nm in orgv.items():
            ws = wts(v); best = max(((n, w) for n, w in ws.items() if n in bones), key=lambda t: t[1], default=(None, 0))[0]
            if merge.get(best, "") in bones: best = merge[best]
            allz.append((M @ v.co).z)
            if best: per.setdefault(best, []).append((M @ v.co, nm))
        exf = [f for f in bm.faces if whole or (not isorg(fname(f)) and fname(f) not in eyeMats)]
        for isl in _islands(exf):
            cnt = {}
            for f in isl: cnt[fname(f)] = cnt.get(fname(f), 0) + f.calc_area() + 1e-9
            nm = max(cnt, key=cnt.get)
            vs = list({v for f in isl for v in f.verts}); vw = {v: wts(v) for v in vs}; vp = {v: pos(v, vw[v]) for v in vs}
            allz += [(M @ v.co).z for v in vs]
            isls.append(dict(nm=nm, verts=vs, w=vw, p=vp, faces=[[v for v in f.verts] for f in isl], keep=whole or nm in keep or nm.split(".")[0] in keep))
        _BMS.append(bm)   # (the islands hold its verts: freed after the rebuild)
    z0 = min(allz) if allz else 0; z1 = max(allz) if allz else 1
    PS[0] = max(.004, (z1 - z0) * cfg.get("pix", 1.0) / 30)

    B = BM(); me = bpy.data.meshes.new("parts"); po = bpy.data.objects.new("parts", me); bpy.context.scene.collection.objects.link(po)
    po.matrix_world = arm.matrix_world; po.parent = arm; po.matrix_parent_inverse = arm.matrix_world.inverted()

    def gidx(bn): return (po.vertex_groups.get(bn) or po.vertex_groups.new(name=bn)).index

    for bn, pts in per.items():
        if len(pts) < 6 or bn in skip or bn in cfg.get("blob", ()): continue
        cnt = {}
        for _, nm in pts: cnt[nm] = cnt.get(nm, 0) + 1
        key = next((k for pre, k in over.items() if bn.startswith(pre)), None) or keyof(max(cnt, key=cnt.get))
        gi = gidx(bn); B.made = []; P = [p for p, _ in pts]
        if bn == faceBone:
            _head_box(B, P, cfg, gi, key)
        elif any(bn.startswith(pre) for pre in cfg.get("plateBones", ())):   # wing skin: a thin plate
            M = _eig_frame(P); Mi = M.inverted(); L = [Mi @ p for p in P]
            lo = Vector([_pct([q[i] for q in L], .02) for i in range(3)]); hi = Vector([_pct([q[i] for q in L], .98) for i in range(3)])
            cz = (lo.z + hi.z) / 2; lo.z, hi.z = cz - PS[0] * .4, cz + PS[0] * .4
            box(B, M, lo, hi, key, gi=gi)
        elif bn in worldB:
            lo = Vector([_pct([p[i] for p in P], .03) for i in range(3)]); hi = Vector([_pct([p[i] for p in P], .97) for i in range(3)])
            if bn not in heads:   # bodies: fattened sideways and up (not along the body)
                c = (lo + hi) / 2; k = Vector((thick, 1, thick)); lo = c + (lo - c) * k; hi = c + (hi - c) * k
                lo = Vector((lo.x, lo.y, max(lo.z, c.z - (hi.z - c.z))))
            box(B, Matrix.Identity(4), lo, hi, key, gi=gi)
        else:
            b = bones[bn]; Mf = _frame(b.head_local, b.tail_local - b.head_local); Mi = Mf.inverted(); loc = [Mi @ p for p in P]
            ys = [q.y for q in loc]; y0, y1 = _pct(ys, .02), _pct(ys, .98)
            cx = _pct([q.x for q in loc], .5); cz = _pct([q.z for q in loc], .5)
            hx = max(.004, _pct([abs(q.x - cx) for q in loc], .88) * thick); hz = max(.004, _pct([abs(q.z - cz) for q in loc], .88) * thick)
            ov = min(hx, hz) * .3
            box(B, Mf, (cx - hx, y0 - ov, cz - hz), (cx + hx, y1 + ov, cz + hz), key, gi=gi)
        if pivot is not None and bn in heads:
            for v in B.made: v.co = pivot + (v.co - pivot) * hs
    if cfg.get("blob"):   # one cube for the whole body (slimes): its bottom on the low bone, its top on the high one (squash and stretch)
        lo_b, hi_b = cfg["blob"]; bp = [per.get(lo_b, []), per.get(hi_b, [])]; P = [p for pts in bp for p, _ in pts]
        cnt = {}
        for pts in bp:
            for _, nm in pts: cnt[nm] = cnt.get(nm, 0) + 1
        gl = gidx(lo_b); gh = gidx(hi_b); B.made = []
        _head_box(B, P, cfg, gl, keyof(max(cnt, key=cnt.get)))
        zs = [p.z for p in P]; zm = (_pct(zs, .03) + _pct(zs, .97)) / 2
        for v in B.made:
            if v.co.z > zm: v[B.dl].clear(); v[B.dl][gh] = 1.0
    # lumps: every island of a cfg lump material on the same bone -> one box (mushroom caps, gills)
    lump = set(cfg.get("lump", ())); lumps = {}
    for isl in [i for i in isls if i["nm"] in lump]:
        isls.remove(isl); tot = {}
        for v in isl["verts"]:
            for n, w in isl["w"][v].items():
                if n in bones: tot[n] = tot.get(n, 0) + w
        if tot: lumps.setdefault((isl["nm"], max(tot, key=tot.get)), []).extend(isl["p"].values())
    for (nm, bn), P in lumps.items():
        lo = Vector([_pct([p[i] for p in P], .01) for i in range(3)]); hi = Vector([_pct([p[i] for p in P], .99) for i in range(3)])
        box(B, Matrix.Identity(4), lo, hi, keyof(nm), matof(nm), gi=gidx(bn))
    if cfg.get("flames"):   # glowing fire cubes on the head (flame skull)
        hb = cfg["flames"]; P = [p for p, _ in per.get(hb, [])]
        if P:
            lo = Vector([_pct([p[i] for p in P], .03) for i in range(3)]); hi = Vector([_pct([p[i] for p in P], .97) for i in range(3)]); s = (hi - lo)
            for (fx, fy, fz, k) in ((0, .15, .0, .16), (-.28, .3, -.08, .12), (.28, .35, -.1, .12), (-.1, .55, -.15, .1), (.18, .7, -.25, .08), (0, .85, -.3, .06)):
                c = Vector(((lo.x + hi.x) / 2 + fx * s.x, (lo.y + hi.y) / 2 + fy * s.y, hi.z + fz * s.z + s.x * k * .8))
                h = Vector((s.x * k, s.x * k, s.x * k))
                box(B, Matrix.Identity(4), c - h, c + h, "fire", "glow:" + cfg.get("flameHex", "ff9a3a"), gi=gidx(hb))
    # the other islands
    for isl in isls:
        nm = isl["nm"]; key = keyof(nm); mat = matof(nm)
        tot = {}
        for v in isl["verts"]:
            for n, w in isl["w"][v].items():
                if n in bones: tot[n] = tot.get(n, 0) + w
        if not tot: continue
        dom = max(tot, key=tot.get)
        if dom in skip: continue
        if isl["keep"]:   # wings, membranes: one thin plate per bone (the faces split by their main bone), so a wing still folds
            _plates(B, isl, key, mat, bones, gidx)
            continue
        P = list(isl["p"].values())
        if len(P) < 3: continue
        a, c = _pca_frame(P)
        lo0 = Vector([min(p[i] for p in P) for i in range(3)]); hi0 = Vector([max(p[i] for p in P) for i in range(3)])
        Mf = None
        if a is not None:
            Mf = _frame(c, a); Mi = Mf.inverted(); L = [Mi @ p for p in P]
            lo = Vector([min(q[i] for q in L) for i in range(3)]); hi = Vector([max(q[i] for q in L) for i in range(3)]); e = sorted(hi - lo)
            if e[2] < 1.7 * e[1]: Mf = None   # roundish (eyes, caps, lumps): keep it square to the model
        if Mf is None:
            Mf = Matrix.Identity(4); lo, hi = lo0, hi0
            k = .9; cc = (lo + hi) / 2; lo = cc + (lo - cc) * k; hi = cc + (hi - cc) * k
            box(B, Mf, lo, hi, key, mat, gi=gidx(dom))
        else:
            ln = hi.y - lo.y; taper = cfg.get("spikeTaper", .45) if nm in ("TR_Claw", "TR_Bone", "Claws", "TR_Horn") else 1.0
            # a spike tapers toward the end farther from the bone's root
            b = bones[dom]; root = b.head_local
            if (Mf @ Vector((0, hi.y, 0)) - root).length < (Mf @ Vector((0, lo.y, 0)) - root).length:
                Mf = Mf @ Matrix.Rotation(math.pi, 4, "Z"); lo, hi = Vector((-hi.x, -hi.y, lo.z)), Vector((-lo.x, -lo.y, hi.z))
            box(B, Mf, lo, hi, key, mat, taper=(taper, taper), gi=gidx(dom))
    B.bm.to_mesh(me); B.bm.free()
    for m in B.mats: me.materials.append(mat_for(m))
    md = po.modifiers.new("Armature", "ARMATURE"); md.object = arm
    return po


_BMS = []


def remake(name, png=False, pose=False):
    cfg = RIGGED[name]
    reset()
    bpy.ops.import_scene.gltf(filepath=os.path.join(SRC, name + ".glb"))
    arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    meshes = [o for o in bpy.data.objects if o.type == "MESH" and (o.parent == arm or any(m.type == "ARMATURE" for m in o.modifiers))]
    for o in list(bpy.data.objects):
        if o.type == "MESH" and o not in meshes: bpy.data.objects.remove(o, do_unlink=True)
    _normalize(arm, meshes)
    po = _blocky_rebuild(meshes, arm, cfg)
    for b in _BMS: b.free()
    _BMS.clear()
    for o in meshes: bpy.data.objects.remove(o, do_unlink=True)
    os.makedirs(OUT, exist_ok=True)
    select_only([arm, po], arm)
    bpy.ops.export_scene.gltf(filepath=os.path.join(OUT, name + ".glb"), export_format="GLB", use_selection=True,
                              export_animations=True, export_animation_mode="ACTIONS", export_skins=True, export_yup=True)
    if png: render(name)
    if pose:
        act = next((a for a in bpy.data.actions if a.name.split("|")[-1] in ("Run", "Gallop", "Fast_Flying", "Dragon_Flying")), None)
        if act:
            arm.animation_data_create(); arm.animation_data.action = act
            try:
                if act.slots: arm.animation_data.action_slot = act.slots[0]
            except AttributeError: pass
            f0, f1 = act.frame_range; bpy.context.scene.frame_set(int((f0 + f1) / 2))
            render(name + "_pose")


# ================================================================== check pictures
def render(name, objs=None):
    sc = bpy.context.scene
    try: sc.render.engine = "BLENDER_WORKBENCH"
    except TypeError: pass
    sh = sc.display.shading; sh.light = "STUDIO"; sh.color_type = "TEXTURE"; sh.show_shadows = False
    try: sh.show_object_outline = True
    except AttributeError: pass
    sc.render.resolution_x = 480; sc.render.resolution_y = 400; sc.render.film_transparent = False
    sc.world = sc.world or bpy.data.worlds.new("w")
    dg = bpy.context.evaluated_depsgraph_get(); pts = []
    for o in bpy.data.objects:
        if o.type == "MESH" and o.visible_get():
            ev = o.evaluated_get(dg); me = ev.to_mesh()
            pts += [o.matrix_world @ v.co for v in me.vertices]; ev.to_mesh_clear()
    mn = Vector([min(p[i] for p in pts) for i in range(3)]); mx = Vector([max(p[i] for p in pts) for i in range(3)])
    c = (mn + mx) / 2; R = (mx - mn).length
    cam = bpy.data.objects.get("kk_cam")
    if not cam:
        cam = bpy.data.objects.new("kk_cam", bpy.data.cameras.new("kk_cam")); sc.collection.objects.link(cam)
    sc.camera = cam; cam.data.lens = 50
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
    png = "--png" in argv; pose = "--pose" in argv; argv = [a for a in argv if a not in ("--png", "--pose")]
    what = argv[0] if argv else "all"; names = argv[1:]
    if what in ("atlas", "rigged", "animals", "all"): make_atlas(); print("[kk_creatures] atlas", ATLAS)
    if what in ("rigged", "all"):
        FRONT[0] = -1.0
        for n in (names or list(RIGGED)):
            if n not in RIGGED: continue
            try: remake(n, png, pose); print("[kk_creatures] made", n)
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
# colours per species: main, belly, dark (feet / hooves), accent (ears, horns, tail tip, mane), nose / beak; extra options:
# spots = patches on the body (cow, snow leopard), headKey (sheep, duck), wool (sheep), muzzle = muzzle colour.
ANIMALS = {
    "wolf": dict(c=("silver", "snow", "charcoal", "ash", "ink")),
    "direwolf": dict(c=("purple", "lilac", "plum", "plum", "ink")),
    "fox": dict(c=("orange", "snow", "choc", "snow", "ink")),
    "snowleopard": dict(c=("snow", "white", "silver", "charcoal", "rose"), spots="charcoal"),
    "bear": dict(c=("wood", "tan", "choc", "choc", "ink"), muzzle="tan"),
    "deer": dict(c=("fawn", "cream", "choc", "cream", "ink")),
    "doe": dict(c=("fawn", "cream", "choc", "cream", "ink")),
    "fawn": dict(c=("tan", "cream", "fawn", "cream", "ink"), spots="snow"),
    "shadestag": dict(c=("purple", "lilac", "plum", "lilac", "ink")),
    "elk": dict(c=("wood", "tan", "choc", "cream", "ink")),
    "moose": dict(c=("choc", "wood", "umber", "tan", "ink")),
    "hare": dict(c=("tan", "cream", "fawn", "rose", "rose")),
    "snowhare": dict(c=("snow", "white", "silver", "rose", "rose")),
    "horse": dict(c=("wood", "tan", "choc", "choc", "umber")),
    "goat": dict(c=("white", "cream", "ash", "gold", "rose")),
    "sheep": dict(c=("snow", "white", "charcoal", "charcoal", "charcoal"), headKey="peach", wool=True, muzzle="peach"),
    "cow": dict(c=("snow", "white", "charcoal", "cream", "rose"), spots="charcoal", headKey="snow", muzzle="rose"),
    "pig": dict(c=("pink", "rose", "pink", "pink", "rose"), muzzle="rose"),
    "camel": dict(c=("gold", "cream", "brown", "brown", "umber")),
    "lizard": dict(c=("lime", "yellow", "green", "green", "green")),
    "crocodile": dict(c=("green", "yellow", "emerald", "emerald", "emerald")),
    "frog": dict(c=("lime", "yellow", "green", "green", "green")),
    "turtle": dict(c=("lime", "yellow", "green", "wood", "green")),
    "chicken": dict(c=("snow", "white", "orange", "red", "yellow"), wingTip="white"),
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
    """per-pivot box meshes in model space (Blender: +Y forward, z up)."""
    def __init__(self):
        self.piv = {}; self.order = []; self.bm = {}; self.marks = {}

    def pivot(self, name, parent, pos):
        self.piv[name] = (parent, Vector(pos)); self.order.append(name)

    def _b(self, piv):
        if piv not in self.bm: self.bm[piv] = BM()
        return self.bm[piv]

    def box(self, piv, c, half, key, axis=(0, 1, 0), mat="atlas", taper=(1, 1)):
        """a box centred on c, half sizes (side, along axis, up)."""
        h = Vector(half); M = _frame(Vector(c), Vector(axis))
        box(self._b(piv), M, -h, h, key, mat, taper)

    def seg(self, piv, a, b, ra, rb, key, rz=None, ov=.25, mat="atlas"):
        bar(self._b(piv), a, b, ra, rb, key, None, rz, ov, mat)

    def slab(self, piv, pts, th, key):
        slab(self._b(piv), pts, th, key)


def build_animal(cid, png):
    cs, df = _load_creatures(); g = _param(cs, df, cid); cfg = ANIMALS[cid]
    main, belly, dark, acc, nose = cfg["c"]
    reset(); K = Kit()
    D = math.radians
    L = g("len", .98); leg = g("leg", .5); ch = g("chest", [.15, .215]); ru = g("rump", ch); nl = g("legs", 4)
    sprawl = g("sprawl", 0) or 0; pitch = D(g("bodyPitch", 0) or 0); foot = g("foot", "paw")
    bird = nl == 2
    legH = leg * (.6 if not sprawl else .85) * (.85 if bird else 1)
    rx = max(ch[0], ru[0]) * 1.15; rz = max(ch[1], ru[1]) * 1.0; bl = L * .5 * (.82 if not sprawl else .9)
    if bird: bl = max(bl, rz * 1.05)
    if g("shell"): rz *= 1.05
    bz = legH + rz * .9
    hd = g("head", [.21, .088, .082]); sn = g("snout", [.17, .036, .034])
    hr = max(hd[1], hd[2]) * 2.0; hr = max(hr, rz * (.72 if not sprawl else .62)); hr = min(hr, rz * (1.05 if not bird else 1.2))
    PS[0] = hr * 2 / 8                                  # a head is 8 pixels across
    K.pivot("root", None, (0, 0, 0)); K.pivot("body", "root", (0, 0, bz))
    body_axis = Vector((0, math.cos(pitch), math.sin(pitch)))
    wool = cfg.get("wool")
    K.box("body", (0, 0, bz), (rx * (1.18 if wool else 1), bl * (1.08 if wool else 1), rz * (1.15 if wool else 1)), main, axis=body_axis)
    if belly != main and not wool:                       # a pale belly band, a hair proud of the body
        K.box("body", (0, -bl * .02, bz - rz * .7), (rx * 1.012, bl * .84, rz * .32), belly, axis=body_axis)
    if cfg.get("spots"):
        for (sx, sy, sz, s) in ((1, .3, .25, .34), (-1, -.35, .35, .4), (1, -.55, -.1, .26), (-1, .45, -.05, .24)):
            K.box("body", (sx * rx * 1.006, sy * bl, bz + sz * rz), (rx * .012, bl * s * .7, rz * s * .9), cfg["spots"], axis=body_axis)
        K.box("body", (rx * .2, -bl * .2, bz + rz * 1.006), (rx * .38, bl * .26, rz * .012), cfg["spots"], axis=body_axis)
    if g("hump", 0): K.box("body", (0, -bl * .05, bz + rz + g("hump") * .45), (rx * .55, bl * .35, g("hump") * .5), main)
    if g("shell"):
        K.box("body", (0, 0, bz + rz * .25), (rx * 1.22, bl * 1.1, rz * .9), acc)
        K.box("body", (0, 0, bz + rz * 1.2), (rx * .8, bl * .75, rz * .14), acc)
        for (sx, sy) in ((0, 0), (.5, .45), (-.5, .45), (.5, -.45), (-.5, -.45)):
            K.box("body", (sx * rx * .9, sy * bl, bz + rz * 1.36), (rx * .26, bl * .24, rz * .05), "gold")
    if g("spines", 0):
        for i in range(5):
            y = bl * (.6 - i * .3); K.box("body", (0, y, bz + rz * 1.1), (rz * .08, rz * .14, rz * .16), acc)
    # legs (children of root, as CreatureModel builds them): straight square columns, a dark foot block
    lr = max(g("legR", .05) * 1.8, legH * .15, rx * .24) * (.55 if bird else 1)
    lr = min(lr, rx * .48)
    if nl >= 4 or sprawl:
        legs = [("FL", -1, bl - lr * 1.3), ("FR", 1, bl - lr * 1.3), ("HL", -1, -bl + lr * 1.3), ("HR", 1, -bl + lr * 1.3)]
    elif nl == 2:
        legs = [("HL", -1, -bl * (g("legZ", .12) - .1)), ("HR", 1, -bl * (g("legZ", .12) - .1))]
    else:
        legs = []
    sideF = rx - lr * 1.02 if not bird else rx * .5
    for nm, sx, y in legs:
        if sprawl:
            hip = (sx * rx * .8, y, legH); K.pivot("hip" + nm, "root", hip)
            kn = (sx * (rx * .8 + legH * 1.0), y, legH); K.pivot("knee" + nm, "hip" + nm, kn)
            K.seg("hip" + nm, hip, kn, lr * .8, lr * .8, main)
            K.seg("knee" + nm, kn, (kn[0], y, lr * .5), lr * .75, lr * .75, main)
            K.box("knee" + nm, (kn[0], y + lr * .3, lr * .25), (lr * .95, lr * 1.2, lr * .25), dark)
            continue
        hip = (sx * sideF, y, legH); K.pivot("hip" + nm, "root", hip)
        kz = legH * .5; kn = (sx * sideF, y, kz); K.pivot("knee" + nm, "hip" + nm, kn)
        if bird:
            K.seg("hip" + nm, (hip[0], y, legH + rz * .3), kn, lr * .5, lr * .5, dark)
            K.seg("knee" + nm, kn, (kn[0], y, lr * .2), lr * .4, lr * .4, dark)
            for a in (-.55, 0, .55):
                K.box("knee" + nm, (kn[0] + math.sin(a) * lr * 1.2, y + math.cos(a) * lr * 1.2, lr * .15), (lr * .28, lr * 1.2, lr * .15), dark, axis=(math.sin(a), math.cos(a), 0))
            if foot == "web":
                K.slab("knee" + nm, [(kn[0], y, lr * .12), (kn[0] - lr * 1.3, y + lr * 2.2, lr * .12), (kn[0] + lr * 1.3, y + lr * 2.2, lr * .12)], lr * .06, dark)
            continue
        K.seg("hip" + nm, (hip[0], y, legH + rz * .35), kn, lr, lr, main)
        fh = lr * (.7 if foot == "hoof" else .55)
        K.seg("knee" + nm, kn, (kn[0], y, fh), lr * .96, lr * .96, main, ov=.05)
        K.box("knee" + nm, (kn[0], y + (lr * .12 if foot != "hoof" else 0), fh / 2), (lr * 1.02, lr * (1.12 if foot != "hoof" else 1.02), fh / 2), dark)
        if foot == "claw":
            for dx in (-.55, 0, .55): K.box("knee" + nm, (kn[0] + dx * lr, y + lr * 1.3, lr * .12), (lr * .14, lr * .22, lr * .12), "cream")
    # neck and head
    neckAng = D(g("neckAng", 32)); nlen = max(g("neckLen", .3) * .45, rz * .3)
    front = Vector((0, bl * .8, bz + rz * .3))
    if bird and pitch > D(40): front = Vector((0, bl * .2, bz + rz * .95))
    K.pivot("neck", "body", front)
    nd = Vector((0, math.cos(neckAng), math.sin(neckAng))); hp = front + nd * nlen
    nw = max(rz * .5, hd[1] * 1.3)
    K.seg("neck", front - nd * rz * .25, hp, min(nw, hr * .75), min(nw, hr * .7), main, ov=.1)
    if g("mane", 0):
        K.seg("neck", front + Vector((0, -rz * .3, rz * .55)), hp + Vector((0, -hr * .6, hr * .5)), nw * .3, nw * .3, acc, rz=nw * .45)
    K.pivot("head", "neck", hp)
    hl = hr * (1.0 + min(.2, hd[0] / max(hd[1], .01) * .04))
    hc = hp + Vector((0, hr * .3, hr * .3))
    headKey = cfg.get("headKey", main)
    K.box("head", hc, (hr, hl, hr * .9), headKey)
    fy = hc.y + hl                                       # the face plane
    # muzzle / beak
    beak = g("snoutCol") is not None
    sl = max(sn[0] * .75, hr * .3); sw = min(max(sn[1] * 2.0, hr * .45), hr * .62); sh = min(max(sn[2] * 2.0, hr * .32), hr * .42)
    mz = Vector((0, fy + sl / 2 - hr * .02, hc.z - hr * .9 + sh + hr * .06))
    if beak:
        K.seg("head", Vector((0, fy - hr * .05, hc.z - hr * .25)), Vector((0, fy + max(sl, hr * .5), hc.z - hr * .32)), hr * .26, hr * .16, nose, rz=hr * .18)
        mz = Vector((0, fy, hc.z - hr * .3))
    else:
        K.box("head", mz, (sw, sl / 2, sh), cfg.get("muzzle", belly if cid not in ("pig",) else main))
        K.box("head", (0, fy + sl - hr * .015, mz.z + sh * .45), (sw * .5, hr * .035, sh * .3), nose)
        if cid in ("pig", "cow", "sheep", "bear", "horse", "camel", "goat", "moose"):
            for sx in (-1, 1): K.box("head", (sx * sw * .45, fy + sl + hr * .01, mz.z + sh * .1), (sw * .14, hr * .02, sh * .16), "ink")
        if g("tusks", 0):
            for sx in (-1, 1): K.box("head", (sx * sw * 1.05, fy + sl * .6, mz.z + sh * .7), (sw * .12, sw * .12, sh * .55), "cream")
    K.marks["bite"] = ("head", Vector((0, fy + sl * .9, mz.z)))
    if g("jaw", True) and not beak:
        K.pivot("jaw", "head", Vector((0, fy - hl * .5, mz.z - sh)))
        K.box("jaw", (0, fy + sl * .45, mz.z - sh - sh * .22), (sw * .88, sl * .45, sh * .26), belly if cid not in ("pig",) else main)
    # eyes: flat squares on the face (black = KK_Eye, CreatureModel colours it) with a white glint pixel
    es = hr * (.3 if cid != "owl" else .42); ez = hc.z + hr * (.32 if not beak else .25); ex = hr * (.52 if cid != "owl" else .48)
    d = hr * .03
    for sx in (-1, 1):
        x = sx * ex
        if cid == "owl": K.box("head", (x, fy + d * .5, ez), (es * .78, d * .5, es * .78), "sun")
        if cid in ("chicken", "duck", "crow", "hawk", "penguin", "hare", "snowhare", "fawn", "deer", "doe", "horse"):
            # side eyes on the head's flanks (prey animals and birds), still square
            K.box("head", (sx * (hr + d), hc.y + hl * .45, ez), (d, es / 2, es / 2), "black", mat="eye")
            K.box("head", (sx * (hr + d * 2.2), hc.y + hl * .45 + es * .25, ez + es * .25), (d * .6, es * .2, es * .2), "snow")
            continue
        K.box("head", (x, fy + d, ez), (es / 2, d, es / 2), "black", mat="eye")
        K.box("head", (x + sx * es * .27, fy + d * 2.2, ez + es * .27), (es * .2, d * .6, es * .2), "snow")
    if g("comb"):
        for i in range(3): K.box("head", (0, hc.y + hl * (.45 - i * .35), hc.z + hr * .9 + hr * (.18 + .06 * (i == 1))), (hr * .12, hr * .16, hr * (.2 + .06 * (i == 1))), "red")
        K.box("head", (0, fy + hr * .2, hc.z - hr * .75), (hr * .12, hr * .1, hr * .22), "red")
    if g("beard"): K.box("head", (0, fy - hr * .05, hc.z - hr * 1.05), (hr * .2, hr * .12, hr * .3), acc)
    if g("mane", 0): K.box("head", (0, hc.y - hl * .2, hc.z + hr * .95), (hr * .25, hl * .6, hr * .12), acc)
    # ears
    ear = g("ear", "point"); es_ = max(g("earSize", .1) * 1.3, hr * .4) if ear != "long" else max(g("earSize", .1) * 1.1, hr * .9)
    if ear not in ("", "none"):
        for sx, nm in ((-1, "earL"), (1, "earR")):
            base = Vector((sx * hr * .6, hc.y - hl * .2, hc.z + hr * .85)); K.pivot(nm, "head", base)
            if ear == "round": K.box(nm, base + Vector((0, 0, es_ * .3)), (es_ * .42, es_ * .12, es_ * .38), acc)
            elif ear == "long":
                K.seg(nm, base, base + Vector((sx * es_ * .12, -es_ * .05, es_ * 1.55)), es_ * .22, es_ * .2, main, rz=es_ * .09, ov=.1)
                K.seg(nm, base + Vector((0, es_ * .1, es_ * .15)), base + Vector((sx * es_ * .11, es_ * .06, es_ * 1.4)), es_ * .12, es_ * .1, acc, rz=es_ * .03, ov=.05)
            elif ear == "droop": K.seg(nm, base, base + Vector((sx * es_ * .55, 0, -es_ * .55)), es_ * .3, es_ * .28, acc, rz=es_ * .08)
            elif ear == "leaf": K.seg(nm, base, base + Vector((sx * es_ * .9, 0, es_ * .3)), es_ * .25, es_ * .12, main, rz=es_ * .07)
            else:
                K.seg(nm, base, base + Vector((sx * es_ * .15, 0, es_ * .85)), es_ * .32, es_ * .14, main, rz=es_ * .1, ov=.1)
                K.seg(nm, base + Vector((0, es_ * .11, es_ * .05)), base + Vector((sx * es_ * .12, es_ * .11, es_ * .62)), es_ * .18, es_ * .08, acc, rz=es_ * .02, ov=.05)
    # horns (left out of the height: mesh name ..._horn)
    horn = g("horn", "") or ""; hs = max(g("hornSize", .3) * .8, hr * .5)
    if horn:
        for sx in (-1, 1):
            b0 = Vector((sx * hr * .4, hc.y - hl * .05, hc.z + hr * .85))
            if horn == "antler":
                t1 = b0 + Vector((sx * hs * .3, -hs * .1, hs * .55)); t2 = t1 + Vector((sx * hs * .25, -hs * .15, hs * .45))
                w = hs * .065
                K.seg("head:horn", b0, t1, w, w, acc); K.seg("head:horn", t1, t2, w, w * .85, acc)
                K.seg("head:horn", t1, t1 + Vector((0, hs * .22, hs * .3)), w * .8, w * .7, acc)
                K.seg("head:horn", t2, t2 + Vector((sx * hs * .05, hs * .22, hs * .25)), w * .75, w * .65, acc)
                if g("tines", 3) > 3: K.seg("head:horn", t2, t2 + Vector((sx * hs * .25, -hs * .1, hs * .2)), w * .7, w * .6, acc)
            elif horn == "palm":
                K.seg("head:horn", b0, b0 + Vector((sx * hs * .3, 0, hs * .15)), hs * .08, hs * .08, acc)
                K.box("head:horn", b0 + Vector((sx * hs * .62, -hs * .05, hs * .32)), (hs * .38, hs * .26, hs * .05), acc, axis=(0, 1, .2))
            elif horn == "back": K.seg("head:horn", b0, b0 + Vector((sx * hs * .1, -hs * .6, hs * .6)), hs * .12, hs * .05, acc)
            elif horn == "curl":
                for i in range(5):
                    a = i / 4 * 4.2; K.box("head:horn", b0 + Vector((sx * hs * (.15 + i * .05), -hs * .35 * math.sin(a), hs * .35 * (1 - math.cos(a)))), (hs * .12, hs * .12, hs * .12), acc)
            elif horn == "bull": K.seg("head:horn", b0, b0 + Vector((sx * hs * .7, hs * .1, hs * .45)), hs * .13, hs * .06, acc)
            elif horn == "dragon": K.seg("head:horn", b0, b0 + Vector((sx * hs * .2, -hs * .8, hs * .55)), hs * .15, hs * .05, acc)
    # tail
    tail = g("tail", "bushy"); tl = (g("tailLen", .52) or 0) * .7; tr = max(g("tailR", .055) * 1.5, rz * .13)
    ta = D(g("tailAng", -38)); ns = max(1, min(3, int(g("tailSegs", 4))))
    if tl > 0.001:
        tb = Vector((0, -bl * .95, bz + rz * .4)); td = Vector((0, -math.cos(ta), math.sin(ta)))
        if tail == "fan":
            K.pivot("tail0", "body", tb); spread = D(g("tailSpread", 32))
            pts = [tb] + [tb + Vector((math.sin(a) * tl * 1.3, -math.cos(a) * tl * 1.3, math.sin(ta) * tl)) for a in (-spread, -spread / 2, 0, spread / 2, spread)]
            K.slab("tail0", pts, tl * .06, main)
        else:
            par = "body"; p = tb
            for i in range(ns):
                nm = "tail%d" % i; K.pivot(nm, par, p); seg_l = tl / ns; q = p + td * seg_l
                f0 = 1 - i / ns; f1 = 1 - (i + 1) / ns
                if tail == "bushy": r0 = r1 = tr * (1.25 if i else 1.0)
                elif tail == "tuft": r0, r1 = tr * .4, tr * .4
                else: r0, r1 = tr * (.45 + .55 * f0), tr * (.4 + .55 * f1)
                k = acc if (i == ns - 1 and tail == "bushy" and acc != main) else main
                K.seg(nm, p, q, r0, r1, k, ov=.15)
                if i == ns - 1 and tail == "tuft": K.box(nm, q, (tr, tr * 1.2, tr), acc, axis=td)
                if i == ns - 1 and g("tailSpade"): K.seg(nm, q, q + td * tr * 2, tr * 1.1, tr * .2, acc, rz=tr * .3)
                par = nm; p = q
    # wings: spread along +-X at rest (CreatureModel folds them)
    wing = g("wing", "") or ""; W = (g("wingSpan", 1) or 1) * .75; Cw = (g("wingChord", .35) or .35) * .9
    if wing:
        for sx, nm in ((-1, "L"), (1, "R")):
            sh = Vector((sx * rx * .8, bl * .2, bz + rz * .6)); K.pivot("wing" + nm, "body", sh)
            E = sh + Vector((sx * W * .45, 0, 0)); K.pivot("wingOut" + nm, "wing" + nm, E)
            if wing == "bat":
                K.seg("wing" + nm, sh, E, W * .035, W * .03, dark)
                K.slab("wing" + nm, [sh, E, E + Vector((0, -W * .35, 0)), sh + Vector((0, -W * .3, 0))], W * .012, main)
                tip = E + Vector((sx * W * .5, W * .05, 0))
                K.seg("wingOut" + nm, E, tip, W * .03, W * .02, dark)
                K.slab("wingOut" + nm, [E, tip, E + Vector((sx * W * .42, -W * .28, 0)), E + Vector((sx * W * .2, -W * .25, 0)), E + Vector((0, -W * .35, 0))], W * .012, main)
            else:
                th = max(W * .03, Cw * .08)
                K.box("wing" + nm, sh + Vector((sx * W * .225, -Cw * .5, 0)), (W * .225, Cw * .5, th), main, axis=(0, 1, 0))
                wt = cfg.get("wingTip", acc)
                K.box("wingOut" + nm, E + Vector((sx * W * .2, -Cw * .45, 0)), (W * .2, Cw * .45, th * .8), wt)
                K.box("wingOut" + nm, E + Vector((sx * W * .45, -Cw * .3, 0)), (W * .06, Cw * .3, th * .7), wt)
    K.marks["saddle"] = ("root", Vector((0, -L * (g("saddleZ", -.14) or 0) * .5, bz + rz * (1.0 if not wool else 1.15) + (g("saddleUp", 0) or 0))))
    _emit_animal(K, cid, png)


def _emit_animal(K, cid, png):
    """empties for the pivots (unrotated), one mesh per pivot (parts on the pivot "head:horn" -> mesh head_horn under head)."""
    emp = {}
    for nm in K.order:
        parent, pos = K.piv[nm]; e = bpy.data.objects.new(nm, None); bpy.context.scene.collection.objects.link(e)
        e.empty_display_size = .05
        if parent: e.parent = emp[parent]; e.location = pos - K.piv[parent][1]
        else: e.location = pos
        emp[nm] = e
    for mk, (piv, pos) in K.marks.items():
        e = bpy.data.objects.new(mk, None); bpy.context.scene.collection.objects.link(e); e.parent = emp[piv]; e.location = Vector(pos) - K.piv[piv][1]
    for key, B in K.bm.items():
        piv, _, tag = key.partition(":")
        off = K.piv[piv][1]
        for v in B.bm.verts: v.co -= off
        me = bpy.data.meshes.new(piv + ("_" + tag if tag else "_m")); B.bm.to_mesh(me); B.bm.free()
        for m in B.mats: me.materials.append(mat_for(m))
        o = bpy.data.objects.new(me.name, me); bpy.context.scene.collection.objects.link(o); o.parent = emp[piv]
    os.makedirs(OUT, exist_ok=True)
    select_only(list(bpy.data.objects))
    bpy.ops.export_scene.gltf(filepath=os.path.join(OUT, "a_" + cid + ".glb"), export_format="GLB", use_selection=True, export_yup=True,
                              export_animations=False, export_extras=False)
    if png: render("a_" + cid)


if __name__ == "__main__":
    main()
