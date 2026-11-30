"""Hero hair as layered strand cards, grown on the real head (replaces the one-piece shell hair, which read as a helmet).

Run inside Blender (Blender MCP bridge):
    exec(open(r"<repo>/tools/blender_gothic/hair_cards.py").read()); build_all()
Writes assets/models/hair/mh/TR_MH_tr_<style>_<Sex>.glb. The name starts with TR_MH_ so the game hangs it rigid on the Head bone
(AvatarHead.HairPiece); the material is named TR_Hair, so Avatar.RealHair gives it the alpha cut and the hair colour.

How: a strand atlas (many fine strands with ragged tips, alpha) is painted with numpy. A thin scalp layer covers the skin under the
hair. Then a few hundred ribbons are grown from points on the scalp: each follows a flow over the skull (away from the crown and the
parting, down with gravity, swept back or forward by the style), is kept off the head and the shoulders, tapers, and takes one strip
of the atlas. Normals lean outward from the head so the mass shades softly instead of card by card.
"""
import bpy, bmesh, math, os, random
import numpy as np
from mathutils import Vector
from mathutils.bvhtree import BVHTree

ROOT = os.path.join(os.path.expanduser("~"), "Documents", "GitHub", "twin-realms")
HAIR_DIR = os.path.join(ROOT, "assets", "models", "hair", "mh")
CHAR_DIR = os.path.join(ROOT, "assets", "models", "char")
STRIPS = 8


# ----------------------------------------------------------------------------------------------- the strand atlas
def strand_atlas(name="TR_hair_strands2", w=1024, h=1024, seed=3):
    old = bpy.data.images.get(name)
    if old: return old
    rng = np.random.default_rng(seed)
    sw = w // STRIPS
    col = np.zeros((h, w), np.float32); alpha = np.zeros((h, w), np.float32)
    yy = np.linspace(0.0, 1.0, h, dtype=np.float32)[:, None]          # 0 = root (top of the picture), 1 = tip
    xx = np.arange(sw, dtype=np.float32)[None, :]
    for s in range(STRIPS):
        wispy = s >= STRIPS - 2
        n = 22 if wispy else 80
        a = np.zeros((h, sw), np.float32); c = np.zeros((h, sw), np.float32)
        for i in range(n):
            x0 = rng.uniform(4, sw - 4); amp = rng.uniform(0.0, 3.5); ph = rng.uniform(0, 6.28); fr = rng.uniform(1.0, 3.0)
            length = rng.uniform(0.45, 1.0) if wispy else rng.uniform(0.68, 1.0)
            width = rng.uniform(1.0, 2.0) if wispy else rng.uniform(1.2, 2.8)
            bright = rng.uniform(0.42, 1.0)
            cx = x0 + amp * np.sin(yy * fr * 6.28 + ph) + (x0 - sw / 2) * 0.10 * yy     # strands fan out a little toward the tips
            wy = width * np.clip((length - yy) / 0.22, 0.0, 1.0) ** 0.6                  # each strand thins out to its own tip
            d = np.abs(xx - cx)
            sa = np.clip(1.25 - d / np.maximum(wy, 1e-3), 0.0, 1.0) * (wy > 0.05)
            take = sa > a
            c = np.where(take, bright, c); a = np.maximum(a, sa)
        # roots: solid, so the mass has no holes where cards start
        root = np.clip((0.16 - yy) / 0.10, 0.0, 1.0)
        fill = 0.55 + 0.25 * rng.random((1, sw), dtype=np.float32)
        c = np.where(a > 0.05, c, fill); a = np.maximum(a, root)
        c = c * (0.62 + 0.38 * np.clip(yy / 0.35, 0, 1))                                  # darker at the roots
        col[:, s * sw:(s + 1) * sw] = c; alpha[:, s * sw:(s + 1) * sw] = a
    px = np.zeros((h, w, 4), np.float32)
    px[..., 0] = px[..., 1] = px[..., 2] = col; px[..., 3] = alpha
    img = bpy.data.images.new(name, w, h, alpha=True)
    img.pixels.foreach_set(px[::-1].ravel())            # Blender rows run bottom-up: the roots end at the top (v = 1)
    img.filepath_raw = os.path.join(HAIR_DIR, name + ".png"); img.file_format = "PNG"; img.save()
    img.pack()
    return img


def hair_material():
    m = bpy.data.materials.get("TR_Hair")
    if m: return m
    m = bpy.data.materials.new("TR_Hair")
    try: m.use_nodes = True
    except Exception: pass
    nt = m.node_tree
    p = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    tex = nt.nodes.new("ShaderNodeTexImage"); tex.image = strand_atlas()
    nt.links.new(tex.outputs["Color"], p.inputs["Base Color"]); nt.links.new(tex.outputs["Alpha"], p.inputs["Alpha"])
    p.inputs["Roughness"].default_value = 0.6
    try: m.blend_method = "HASHED"
    except Exception: pass
    return m


# ----------------------------------------------------------------------------------------------- the head
def load_body(sex):
    """The game's body mesh in model space (rest pose). Returns the mesh object (kept, hidden from export)."""
    name = f"HairBody_{sex}"
    o = bpy.data.objects.get(name)
    if o: return o
    before = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=os.path.join(CHAR_DIR, f"TR_{sex}_Body.glb"))
    new = [x for x in bpy.data.objects if x not in before]
    body = max((x for x in new if x.type == "MESH"), key=lambda x: len(x.data.vertices))
    me = body.data.copy()
    o = bpy.data.objects.new(name, me); bpy.context.scene.collection.objects.link(o)
    rig = next(x for x in new if x.type == "ARMATURE")
    o["head_rest"] = list(rig.data.bones["Head"].head_local)      # the game hangs hair on the Head bone: files are written relative to it
    for x in new: bpy.data.objects.remove(x, do_unlink=True)
    return o


def hairline(az):
    """How high (the up part of the unit direction from the skull's centre) the hair starts, by azimuth: 0 = front, pi = nape."""
    pts = [(0.0, 0.50), (0.6, 0.47), (1.05, 0.30), (1.45, 0.10), (1.9, -0.22), (2.5, -0.48), (math.pi, -0.55)]
    for (a0, h0), (a1, h1) in zip(pts, pts[1:]):
        if az <= a1:
            u = (az - a0) / (a1 - a0); u = u * u * (3 - 2 * u)
            return h0 + (h1 - h0) * u
    return pts[-1][1]


class Head:
    def __init__(self, body):
        me = body.data
        self.me = me
        top = max(v.co.z for v in me.vertices)
        hv = [v.co for v in me.vertices if v.co.z > top - 0.2]
        self.top = top
        self.c = Vector((0.0, (min(v.y for v in hv) + max(v.y for v in hv)) / 2 + 0.008, top - 0.098))   # the skull's centre
        self.crown = self.c + Vector((0, 0.035, 0.09))
        bm = bmesh.new(); bm.from_mesh(me); bmesh.ops.triangulate(bm, faces=bm.faces)
        self.bvh = BVHTree.FromBMesh(bm)
        self.tris = []
        for f in bm.faces:
            cen = f.calc_center_median()
            if cen.z < top - 0.22: continue
            self.tris.append(([v.co.copy() for v in f.verts], f.normal.copy(), f.calc_area(), cen))
        self.bm = bm

    def mask(self, p):
        d = (p - self.c).normalized()
        az = math.atan2(abs(d.x), -d.y)
        return d.z - hairline(az)

    def near(self, p):
        q, n, i, dist = self.bvh.find_nearest(p)
        return q, n


# ----------------------------------------------------------------------------------------------- styles
# lengths in metres: top / side / back; fringe = how far the front falls forward (0 = swept back); part = sideways parting (-1 left .. 1
# right, 0 = none); back = sweep to the back on top; lift = how far the hair stands off the scalp; mess = how unruly; cards = how many
STYLES = {
    "buzz":    dict(top=0.018, side=0.012, back=0.012, fringe=0.2, part=0.0, sweep=0.0, lift=0.002, mess=0.20, cards=520, width=0.022),
    "crop":    dict(top=0.060, side=0.030, back=0.035, fringe=0.55, part=0.25, sweep=0.0, lift=0.005, mess=0.30, cards=460, width=0.030),
    "parted":  dict(top=0.090, side=0.045, back=0.050, fringe=0.0, part=0.8, sweep=0.3, lift=0.006, mess=0.12, cards=480, width=0.032),
    "tousled": dict(top=0.090, side=0.050, back=0.060, fringe=0.7, part=-0.2, sweep=0.0, lift=0.009, mess=0.45, cards=480, width=0.032),
    "swept":   dict(top=0.130, side=0.070, back=0.090, fringe=0.0, part=0.35, sweep=1.0, lift=0.008, mess=0.15, cards=480, width=0.034),
    "shaggy":  dict(top=0.130, side=0.130, back=0.150, fringe=0.75, part=-0.4, sweep=0.0, lift=0.007, mess=0.28, cards=540, width=0.034),
    "mid":     dict(top=0.150, side=0.170, back=0.180, fringe=0.3, part=0.5, sweep=0.2, lift=0.007, mess=0.15, cards=560, width=0.036),
    "bob":     dict(top=0.160, side=0.210, back=0.200, fringe=0.85, part=0.0, sweep=0.0, lift=0.008, mess=0.10, cards=580, width=0.038),
    "long":    dict(top=0.170, side=0.320, back=0.360, fringe=0.25, part=0.0, sweep=0.35, lift=0.007, mess=0.14, cards=620, width=0.038),
    "flowing": dict(top=0.200, side=0.460, back=0.520, fringe=0.15, part=0.3, sweep=0.5, lift=0.008, mess=0.18, cards=700, width=0.040),
}

def grow(head, st, seed=1):
    rng = random.Random(seed)
    bm = bmesh.new(); uvl = bm.loops.layers.uv.new("UVMap")
    c = head.c
    normals = {}

    def vert(p):
        v = bm.verts.new(p)
        q, n = head.near(p)
        out = (p - c); out.z *= 0.6
        normals[v] = (out.normalized() * 0.65 + n * 0.35).normalized()
        return v

    # the scalp layer: the skin under the hair, a hair's breadth off the head
    scalp_faces = [t for t in head.tris if head.mask(t[3]) > 0.02]
    for vs, n, area, cen in scalp_faces:
        nv = [vert(p + head.near(p)[1] * 0.0025) for p in vs]
        try: f = bm.faces.new(nv)
        except ValueError: continue
        for lp, p in zip(f.loops, vs):
            lp[uvl].uv = (((p.x * 9.0) % 1.0) * (STRIPS - 2) / STRIPS, 0.94 + 0.05 * ((p.y * 7.0) % 1.0))

    # roots: random points on the scalp, more of them toward the hairline so its edge is soft
    total = sum(t[2] for t in scalp_faces)
    roots = []
    for _ in range(st["cards"]):
        r = rng.random() * total
        for vs, n, area, cen in scalp_faces:
            r -= area
            if r <= 0: break
        a, b = rng.random(), rng.random()
        if a + b > 1: a, b = 1 - a, 1 - b
        p = vs[0] + (vs[1] - vs[0]) * a + (vs[2] - vs[0]) * b
        roots.append((p, n))
    up = Vector((0, 0, 1)); fwd = Vector((0, -1, 0))
    for p0, n0 in roots:
        d0 = (p0 - c).normalized()
        topness = max(0.0, min(1.0, (d0.z - 0.45) / 0.4))                 # 1 on top of the head
        backness = max(0.0, min(1.0, (d0.y + 0.1) / 0.7))                 # 1 at the back
        frontness = max(0.0, min(1.0, (-d0.y - 0.15) / 0.5)) * max(0.0, min(1.0, (d0.z - 0.2) / 0.4))
        length = (st["top"] * topness + (st["side"] * (1 - backness) + st["back"] * backness) * (1 - topness)) * rng.uniform(0.75, 1.1)
        if frontness > 0.3 and st["fringe"] > 0: length = min(length, 0.035 + 0.075 * st["fringe"]) * rng.uniform(0.8, 1.1)
        # which way it lies: away from the crown, away from the parting, back or forward by the style, and down
        tan = lambda v: (v - n0 * v.dot(n0))
        away = tan(p0 - head.crown); near_crown = max(0.0, 1.0 - away.length / 0.05)
        if near_crown > 0.55: continue      # right at the whorl the cards cross each other and show their dark undersides; the layers around cover it
        flow = (away.normalized() * 0.8 if away.length > 1e-4 else Vector()) * (1 - near_crown) + tan(fwd if st["fringe"] > st["sweep"] else Vector((0, 1, 0))) * (0.9 * near_crown + 0.25)
        side = 1.0 if (p0.x - st["part"] * 0.05) > 0 else -1.0
        flow += tan(Vector((side, 0, 0))) * (0.9 * topness * (1.0 if st["part"] != 0 else 0.4))
        flow += tan(Vector((0, 1, 0))) * (1.4 * st["sweep"] * (topness + frontness))
        flow += tan(fwd) * (1.6 * st["fringe"] * frontness)
        flow += tan(-up) * (1.3 * (1 - topness))
        flow += Vector((rng.uniform(-1, 1), rng.uniform(-1, 1), rng.uniform(-1, 1))) * (0.22 * st["mess"])
        d = tan(flow).normalized() if tan(flow).length > 1e-4 else tan(-up).normalized()
        nseg = max(3, min(12, int(length / 0.022) + 2)); seg = length / nseg
        width = st["width"] * rng.uniform(0.75, 1.2)
        lift0 = 0.003 + st["lift"] * rng.uniform(0.2, 1.0)
        strip = rng.randrange(STRIPS - 2) if rng.random() > 0.16 else STRIPS - 2 + rng.randrange(2)
        u0, u1 = strip / STRIPS + 0.004, (strip + 1) / STRIPS - 0.004
        p = p0 + n0 * 0.003; rings = []; n = n0
        for i in range(nseg + 1):
            t = i / nseg
            if i > 0:
                grav = 0.10 + 0.5 * t * (1.0 if length > 0.12 else 0.4)
                d = (d + Vector((0, 0, -1)) * grav + Vector((rng.uniform(-1, 1), rng.uniform(-1, 1), 0)) * (0.10 * st["mess"])).normalized()
                pn = p + d * seg
                q, nq = head.near(pn)
                keep = lift0 + st["lift"] * 0.9 * math.sin(min(1.0, t * 1.4) * math.pi * 0.5)
                dist = (pn - q).dot(nq); far = keep + 0.004 + (0.05 * t if length > 0.12 else 0.006 * t)
                if dist < keep: pn = q + nq * keep
                elif dist > far and pn.z > c.z - 0.11: pn = q + nq * far
                d = (pn - p).normalized() if (pn - p).length > 1e-5 else d
                p = pn; n = nq
            wv = d.cross(n)
            if wv.length < 1e-4: wv = d.cross(p - c)
            wv = wv.normalized() * (width / 2) * (1.0 - 0.45 * t * t)
            rings.append((vert(p - wv), vert(p + n * width * 0.16), vert(p + wv), 1.0 - t * 0.985))
        for (a0, m0, b0, v0), (a1, m1, b1, v1) in zip(rings, rings[1:]):
            for quad, us in (((a0, m0, m1, a1), (u0, (u0 + u1) / 2)), ((m0, b0, b1, m1), ((u0 + u1) / 2, u1))):
                try: f = bm.faces.new(quad)
                except ValueError: continue
                for lp, (uu, vv) in zip(f.loops, ((us[0], v0), (us[1], v0), (us[1], v1), (us[0], v1))): lp[uvl].uv = (uu, vv)
    return bm, normals


def build(sex, style, show_at=None):
    body = load_body(sex)
    head = Head(body)
    name = f"TR_MH_tr_{style}_{sex}"
    old = bpy.data.objects.get(name)
    if old: bpy.data.objects.remove(old, do_unlink=True)
    bm, normals = grow(head, STYLES[style], seed=hash((sex, style)) % 1000)
    bm.verts.index_update()
    order = [normals[v] for v in bm.verts]
    me = bpy.data.meshes.new(name); bm.to_mesh(me); bm.free()
    me.materials.append(hair_material())
    for poly in me.polygons: poly.use_smooth = True
    me.normals_split_custom_set_from_vertices([tuple(n) for n in order])
    o = bpy.data.objects.new(name, me); bpy.context.scene.collection.objects.link(o)
    if show_at is not None: o.location = show_at
    return o


def export(o):
    sex = o.name.rsplit("_", 1)[1]
    keep = o.location.copy(); o.location = -Vector(bpy.data.objects[f"HairBody_{sex}"]["head_rest"])   # relative to the Head bone's rest position
    for s in bpy.data.scenes:
        for vl in s.view_layers:
            for x in vl.objects: x.select_set(False, view_layer=vl)
    o.select_set(True); bpy.context.view_layer.objects.active = o
    path = os.path.join(HAIR_DIR, o.name + ".glb")
    bpy.ops.export_scene.gltf(filepath=path, export_format="GLB", use_selection=True, export_apply=True, export_yup=True,
                              export_animations=False, export_normals=True, export_image_format="AUTO")
    o.location = keep
    return path


SETS = {s: list(STYLES) for s in ("Male", "Female")}


def build_all():
    out = []
    for sex, styles in SETS.items():
        for st in styles:
            o = build(sex, st); out.append((o.name, len(o.data.polygons), os.path.getsize(export(o))))
            o.hide_set(True)
    return out
