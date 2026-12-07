"""The "Tattered Wanderer" outfit for a VRM hero (Twin Realms): a layered, ragged open coat with wide sleeves and a shoulder mantle,
a bandage chest wrap, a doubled rope belt with a knot, wrapped shorts, laced thigh ribbons with bows, a choker and ankle rings.
An original design in the tattered-traveller style; built by script on the hero's own body so it follows her shape.

Run without a window:
    blender --background --factory-startup --python tools/vrm/outfit_tatters.py -- Sarina [preview_folder]

Reads assets/models/char/VR_<Name>.glb (tools/vrm/vrm_hero.py), writes assets/models/char/gear/vrm/VR_<Name>_Tatters.glb: meshes
skinned to the same skeleton (the game adds them to the hero and hides her own VR_Wear_* parts, AvatarVrm.cs). The VRoid export
has no skin under the dress, so the outfit carries a skin patch for the bare midriff. With a preview folder it also saves pictures.
"""
import bpy, bmesh, os, sys, math, random
import numpy as np
from mathutils import Vector

REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
CHAR = os.path.join(REPO, "assets", "models", "char")
TEX = os.path.join(REPO, "tools", "vrm", "tex")
PI = math.pi


def hsh(*a):
    random.seed(hash(tuple(round(float(x), 4) for x in a)) & 0xffffffff); return random.random()

def tri(x): return abs((x % 1.0) * 2 - 1)          # 0..1 triangle wave

def ss(a, b, x):
    t = max(0.0, min(1.0, (x - a) / (b - a))); return t * t * (3 - 2 * t)


# ------------------------------------------------------------------ textures
def make_tex(name, rgb, weave=0.10, stain=0.12, stripes=0.0, size=512, seed=1):
    """A tileable cloth picture: woven threads, soft stains, optional diagonal stripes (rope). Saved to tools/vrm/tex/."""
    rs = np.random.RandomState(seed)
    y, x = np.mgrid[0:size, 0:size].astype(np.float32) / size
    w = 0.5 + 0.25 * np.sin(x * 2 * PI * 96) + 0.25 * np.sin(y * 2 * PI * 96)
    w += 0.25 * (rs.rand(size, size).astype(np.float32) - 0.5)
    low = np.zeros((size, size), np.float32)
    for n, a in ((4, 0.5), (8, 0.3), (16, 0.2)):
        g = rs.rand(n, n).astype(np.float32); g = np.kron(g, np.ones((size // n, size // n), np.float32))
        for _ in range(3): g = (g + np.roll(g, size // n // 2, 0) + np.roll(g, size // n // 2, 1) + np.roll(np.roll(g, size // n // 2, 0), size // n // 2, 1)) / 4
        low += g * a
    v = 1.0 + weave * (w - 0.5) * 2 + stain * (low - 0.5) * 2
    if stripes: v *= 1.0 - stripes * (0.5 + 0.5 * np.sin((x * 6 + y * 18) * 2 * PI))
    px = np.ones((size, size, 4), np.float32)
    for c in range(3): px[:, :, c] = np.clip(rgb[c] * v, 0, 1)
    os.makedirs(TEX, exist_ok=True)
    img = bpy.data.images.new(name, size, size, alpha=False); img.pixels = px.ravel().tolist()
    img.filepath_raw = os.path.join(TEX, name + ".png"); img.file_format = "PNG"; img.save()
    return img

def cloth_mat(name, img=None, rgb=(1, 1, 1), metal=0.0, rough=1.0, two_sided=True):
    m = bpy.data.materials.new(name); m.use_nodes = True; nt = m.node_tree
    b = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    b.inputs["Roughness"].default_value = rough; b.inputs["Metallic"].default_value = metal
    if "Specular IOR Level" in b.inputs: b.inputs["Specular IOR Level"].default_value = 0.2 if metal else 0.0
    if img is not None:
        t = nt.nodes.new("ShaderNodeTexImage"); t.image = img; nt.links.new(t.outputs["Color"], b.inputs["Base Color"])
    else: b.inputs["Base Color"].default_value = (*rgb, 1); m.diffuse_color = (*rgb, 1)
    m.use_backface_culling = not two_sided
    return m


# ------------------------------------------------------------------ measuring the body
class Body:
    def __init__(s, objs):
        s.v = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]; s.cache = {}
    def profile(s, z, xlo, xhi, dz=0.013, n=40):
        """Outline of the body at height z between xlo and xhi: (centre, radius per angle bin); angle 0 = back (+Y), +-pi = front."""
        key = (round(z, 4), xlo, xhi)
        if key in s.cache: return s.cache[key]
        pts = [(p.x, p.y) for p in s.v if abs(p.z - z) < dz and xlo <= p.x <= xhi]
        if len(pts) < 8: s.cache[key] = None; return None
        xs = [p[0] for p in pts]; ys = [p[1] for p in pts]; cx = (min(xs) + max(xs)) / 2; cy = (min(ys) + max(ys)) / 2
        R = [0.0] * n
        for x, y in pts:
            b = int((math.atan2(x - cx, y - cy) + PI) / (2 * PI) * n) % n; R[b] = max(R[b], math.hypot(x - cx, y - cy))
        for _ in range(n):
            for i in range(n):
                if R[i] == 0.0:
                    a, b = R[(i - 1) % n], R[(i + 1) % n]
                    if a or b: R[i] = (a + b) / (2 if a and b else 1)
        R = [(R[(i - 1) % n] + 2 * R[i] + R[(i + 1) % n]) / 4 for i in range(n)]
        s.cache[key] = (Vector((cx, cy, z)), R); return s.cache[key]

def RR(prof, th):
    c, R = prof; n = len(R); f = (th + PI) / (2 * PI) * n - 0.5; i = math.floor(f); t = f - i
    return R[i % n] * (1 - t) + R[(i + 1) % n] * t

def at(prof, th, extra=0.0, z=None):
    c, R = prof; r = RR(prof, th) + extra
    return Vector((c.x + r * math.sin(th), c.y + r * math.cos(th), c.z if z is None else z))


# ------------------------------------------------------------------ mesh helpers
def new_obj(name, bm, mats):
    bm.normal_update(); me = bpy.data.meshes.new(name); bm.to_mesh(me); bm.free()
    for m in mats: me.materials.append(m)
    for p in me.polygons: p.use_smooth = True
    o = bpy.data.objects.new(name, me); bpy.context.scene.collection.objects.link(o); return o

def grid(name, P, mats, uvs=5.0, cyclic=False, holes=None):
    """A sheet from rows of points P[row][col]; holes(row, col) = True leaves that quad out (tears)."""
    bm = bmesh.new(); uv = bm.loops.layers.uv.new("UVMap"); nr = len(P); nc = len(P[0])
    V = [[bm.verts.new(p) for p in row] for row in P]
    for i in range(nr - 1):
        for j in range(nc if cyclic else nc - 1):
            if holes and holes(i, j): continue
            j2 = (j + 1) % nc
            f = bm.faces.new((V[i][j], V[i][j2], V[i + 1][j2], V[i + 1][j]))
            for l, (a, b) in zip(f.loops, ((i, j), (i, j + 1), (i + 1, j + 1), (i + 1, j))): l[uv].uv = (b / nc * uvs, a / nr * uvs)
    bmesh.ops.delete(bm, geom=[v for v in bm.verts if not v.link_faces], context="VERTS")
    return new_obj(name, bm, mats)

def sweep(bm, uv, pts, outs, w, th, seg=8, closed=False, taper=None, uscale=30.0, mat=0):
    """A tube / ribbon along pts; outs = the side that faces away from the body; w across, th thick."""
    n = len(pts); rings = []; L = 0.0
    for i, p in enumerate(pts):
        a = pts[(i - 1) % n] if (closed or i > 0) else p; b = pts[(i + 1) % n] if (closed or i < n - 1) else p
        t = (b - a).normalized(); o = outs[i] if isinstance(outs, list) else outs; o = (o - t * o.dot(t)); o = o.normalized() if o.length > 1e-6 else t.orthogonal()
        sd = t.cross(o); k = taper(i / max(1, n - 1)) if taper else 1.0
        rings.append([bm.verts.new(p + sd * (math.cos(q * 2 * PI / seg) * w * k) + o * (math.sin(q * 2 * PI / seg) * th * k)) for q in range(seg)])
        if i: L += (p - pts[i - 1]).length
        rings[-1].append(L)
    for i in range(n if closed else n - 1):
        r0, r1 = rings[i], rings[(i + 1) % n]
        for q in range(seg):
            f = bm.faces.new((r0[q], r0[(q + 1) % seg], r1[(q + 1) % seg], r1[q])); f.material_index = mat
            u0 = r0[seg] * uscale; u1 = (r1[seg] if (i + 1) < n else r0[seg] + 0.01) * uscale
            for l, c in zip(f.loops, ((u0, q / seg), (u0, (q + 1) / seg), (u1, (q + 1) / seg), (u1, q / seg))): l[uv].uv = c
    if not closed:
        for r, flip in ((rings[0], True), (rings[-1], False)):
            try: bm.faces.new(r[:seg][::-1] if flip else r[:seg]).material_index = mat
            except ValueError: pass

def shell(src, pred, name, offset, mats, cuts=0, uvs=6.0):
    """A copy of the faces of src where pred(centre) is true, pushed along the normals by offset. Keeps the skin weights."""
    o = src.copy(); o.data = src.data.copy(); o.name = name; bpy.context.scene.collection.objects.link(o)
    bm = bmesh.new(); bm.from_mesh(o.data); mw = src.matrix_world
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if not pred(mw @ f.calc_center_median())], context="FACES")
    if cuts: bmesh.ops.subdivide_edges(bm, edges=bm.edges[:], cuts=cuts, use_grid_fill=True)
    bm.normal_update()
    for v in bm.verts: v.co += v.normal * offset
    uv = bm.loops.layers.uv.verify()
    for f in bm.faces:
        f.material_index = 0; f.smooth = True
        for l in f.loops: l[uv].uv = ((l.vert.co.x + l.vert.co.y * 0.6) * uvs, l.vert.co.z * uvs)
    bm.to_mesh(o.data); bm.free(); o.data.materials.clear()
    for m in mats: o.data.materials.append(m)
    return o

def keep(o, pred):
    """Deletes the faces of o where pred(centre) is false (cuts bandage strips out of a shell)."""
    bm = bmesh.new(); bm.from_mesh(o.data)
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if not pred(f.calc_center_median())], context="FACES")
    bm.to_mesh(o.data); bm.free(); return o

def solidify(o, th, inner_mat=None):
    m = o.modifiers.new("Solid", "SOLIDIFY"); m.thickness = th; m.offset = 0.0; m.use_rim = True
    if inner_mat is not None: m.material_offset = inner_mat; m.material_offset_rim = inner_mat
    bpy.context.view_layer.objects.active = o; bpy.ops.object.modifier_apply(modifier="Solid")

def weights_from(o, src, rig):
    """Skin weights from the nearest point of src (the dressed body), then bind to the skeleton."""
    for o2 in bpy.data.objects: o2.select_set(o2 == o)
    bpy.context.view_layer.objects.active = o
    m = o.modifiers.new("WT", "DATA_TRANSFER"); m.object = src; m.use_vert_data = True; m.data_types_verts = {"VGROUP_WEIGHTS"}
    m.vert_mapping = "POLYINTERP_NEAREST"; m.layers_vgroup_select_src = "ALL"; m.layers_vgroup_select_dst = "NAME"
    bpy.ops.object.datalayout_transfer(modifier="WT"); bpy.ops.object.modifier_apply(modifier="WT")
    bind(o, rig)

def bind(o, rig):
    for m in list(o.modifiers):
        if m.type == "ARMATURE": o.modifiers.remove(m)
    mw = o.matrix_world.copy(); o.parent = rig; o.matrix_world = mw
    a = o.modifiers.new("Armature", "ARMATURE"); a.object = rig


# ------------------------------------------------------------------ the outfit
def build(name, preview=""):
    for o in list(bpy.data.objects): bpy.data.objects.remove(o, do_unlink=True)
    bpy.ops.import_scene.gltf(filepath=os.path.join(CHAR, "VR_" + name + ".glb"))
    rig = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    skin = bpy.data.objects["VR_Body"]; wear = [o for o in bpy.data.objects if o.name.startswith("VR_Wear")]
    dress = max((o for o in wear if "Shoes" not in o.name), key=lambda o: len(o.data.vertices))
    bpy.context.view_layer.update()
    SK = Body([skin]); DR = Body([dress]); ALL = Body([skin, dress])
    # weight source: the dressed body in one mesh
    for o in bpy.data.objects: o.select_set(o in (skin, dress))
    bpy.context.view_layer.objects.active = skin; bpy.ops.object.duplicate()
    bpy.ops.object.join(); wsrc = bpy.context.view_layer.objects.active; wsrc.name = "WSRC"

    # materials
    t_coat = make_tex("tw_coat", (0.60, 0.58, 0.55), weave=0.05, stain=0.22, seed=3)
    t_line = make_tex("tw_lining", (0.20, 0.16, 0.15), weave=0.05, stain=0.16, seed=5)
    t_band = make_tex("tw_bandage", (0.86, 0.84, 0.80), weave=0.05, stain=0.10, seed=7)
    t_rope = make_tex("tw_rope", (0.66, 0.52, 0.34), weave=0.10, stain=0.08, stripes=0.35, seed=9)
    t_rib = make_tex("tw_ribbon", (0.42, 0.07, 0.10), weave=0.04, stain=0.10, seed=11)
    M_COAT = cloth_mat("TW_Coat", t_coat); M_LINE = cloth_mat("TW_Lining", t_line); M_BAND = cloth_mat("TW_Bandage", t_band)
    M_ROPE = cloth_mat("TW_Rope", t_rope); M_RIB = cloth_mat("TW_Ribbon", t_rib)
    M_DARK = cloth_mat("TW_Leather", rgb=(0.07, 0.05, 0.05), rough=0.7); M_GOLD = cloth_mat("TW_Brass", rgb=(0.72, 0.50, 0.18), metal=0.0, rough=0.45)
    # the belly skin colour: the mean of the skin picture around the waist
    col = (0.9, 0.75, 0.68)
    try:
        simg = next(n.image for n in skin.material_slots[0].material.node_tree.nodes if n.type == "TEX_IMAGE" and n.image)
        W, H = simg.size; px = np.array(simg.pixels[:], np.float32).reshape(H, W, 4); uvl = skin.data.uv_layers.active.data; acc = []
        for p in skin.data.polygons:
            c = skin.matrix_world @ p.center
            if 0.96 < c.z < 1.03 and abs(c.x) < 0.1 and c.y < 0:
                for li in p.loop_indices:
                    u, v = uvl[li].uv; acc.append(px[int(v % 1 * (H - 1)), int(u % 1 * (W - 1)), :3])
        if acc:
            s = np.mean(acc, axis=0); col = tuple(float(((c + 0.055) / 1.055) ** 2.4 if c > 0.04045 else c / 12.92) for c in s)
    except StopIteration: pass
    M_SKIN = cloth_mat("TW_Skin", rgb=col, two_sided=False)
    t_band2 = make_tex("tw_bandage2", (0.72, 0.68, 0.62), weave=0.05, stain=0.16, seed=13); M_BAND2 = cloth_mat("TW_Bandage2", t_band2)
    parts = []

    # 1. the bare midriff: the dress waist pulled in to the body, skin coloured
    belly = shell(dress, lambda c: 1.035 < c.z < 1.19 and abs(c.x) < 0.15, "P_Skin", -0.0045, [M_SKIN], cuts=1)
    lowp = SK.profile(1.036, -0.2, 0.2, dz=0.012)   # the top edge of her own skin: the patch narrows onto it (the dress flares out there)
    if lowp:
        for v in belly.data.vertices:
            w = ss(1.13, 1.045, v.co.z) ** 1.5
            if w > 0:
                th = math.atan2(v.co.x - lowp[0].x, v.co.y - lowp[0].y); v.co = v.co.lerp(at(lowp, th, 0.0005, v.co.z), w)
    parts.append(belly)

    # 2. chest wrap: a cloth base from the dress bodice and two layers of crossing bandage strips
    top = lambda c: 1.150 < c.z < 1.297 and abs(c.x) < 0.128
    parts.append(shell(dress, top, "P_Wrap0", 0.0005, [M_BAND], cuts=1))
    b1 = shell(dress, top, "P_Wrap1", 0.004, [M_BAND2], cuts=2); keep(b1, lambda c: (c.z + 0.22 * c.x) / 0.034 % 1.0 < 0.66); parts.append(b1)
    b2 = shell(dress, top, "P_Wrap2", 0.008, [M_BAND], cuts=2); keep(b2, lambda c: (c.z - 0.30 * c.x) / 0.052 % 1.0 < 0.42); parts.append(b2)

    # 3. wrapped shorts over the hips, with a rolled waistband
    parts.append(shell(skin, lambda c: 0.775 < c.z < 0.915 and abs(c.x) < 0.2, "P_Shorts", 0.003, [M_LINE], cuts=1))
    s2 = shell(skin, lambda c: 0.80 < c.z < 0.915 and abs(c.x) < 0.2, "P_Shorts2", 0.006, [M_COAT], cuts=2)
    keep(s2, lambda c: c.z > 0.838 + 0.022 * tri(c.x * 31 + 0.2) + 0.012 * tri(c.x * 73)); parts.append(s2)

    bm = bmesh.new(); uv = bm.loops.layers.uv.new("UVMap")   # everything swept: slots 0 rope, 1 ribbon, 2 leather, 3 brass, 4 bandage
    def loop(prof, z, extra, n=64, zf=None, th0=-PI, th1=PI):
        ths = [th0 + (th1 - th0) * i / n for i in range(n)]
        return [at(prof, t, extra, (z + zf(t)) if zf else z) for t in ths], [Vector((math.sin(t), math.cos(t), 0)) for t in ths]
    # waistband of the shorts
    pr = SK.profile(0.905, -0.2, 0.2)
    if pr: p, o = loop(pr, 0.908, 0.006, zf=lambda t: 0.004 * math.sin(3 * t)); sweep(bm, uv, p, o, 0.007, 0.005, seg=6, closed=True, mat=4)

    # 4. choker with a brass ring
    pr = SK.profile(1.335, -0.07, 0.07)
    if pr:
        p, o = loop(pr, 1.335, 0.002, n=40); sweep(bm, uv, p, o, 0.008, 0.0025, seg=6, closed=True, mat=2)
        f = at(pr, PI, 0.006, 1.322); ring = [f + Vector((math.cos(a) * 0.008, 0, math.sin(a) * 0.008 - 0.004)) for a in [i * 2 * PI / 14 for i in range(14)]]
        sweep(bm, uv, ring, Vector((0, -1, 0)), 0.0016, 0.0016, seg=5, closed=True, mat=3)

    # 5. rope belt under the bust: two twisted ropes, a knot and two hanging ends with frayed tips
    ZB = 1.158; prb = ALL.profile(ZB, -0.14, 0.14, dz=0.022); belt_extra = 0.019
    for zo, ph in ((-0.009, 0.0), (0.010, 1.7)):
        for strand in (0.0, PI):
            n = 220; pts = []; outs = []
            for i in range(n):
                t = -PI + 2 * PI * i / n; q = 26 * t + strand + ph
                pts.append(at(prb, t, belt_extra + 0.0035 * math.cos(q), ZB + zo + 0.0035 * math.sin(q) + 0.003 * math.sin(2 * t + ph)))
                outs.append(Vector((math.sin(t), math.cos(t), 0)))
            sweep(bm, uv, pts, outs, 0.0042, 0.0042, seg=6, closed=True, mat=0)
    kf = at(prb, PI - 0.25, belt_extra + 0.008, ZB)   # knot a little to her left of the middle
    for a in range(3):
        ring = [kf + Vector((math.cos(q) * 0.013, math.sin(q) * 0.006 * (a - 1), math.sin(q) * 0.013)) for q in [i * 2 * PI / 12 for i in range(12)]]
        sweep(bm, uv, ring, Vector((0, -1, 0)), 0.0048, 0.0048, seg=6, closed=True, mat=0)
    for sx, ln in ((-1, 0.17), (1, 0.12)):
        pts = [kf + Vector((sx * (0.006 + 0.02 * u + 0.012 * math.sin(u * 5)), -0.004 - 0.012 * math.sin(u * PI), -ln * u)) for u in [i / 14 for i in range(15)]]
        sweep(bm, uv, pts, Vector((0, -1, 0)), 0.0045, 0.0045, seg=6, taper=lambda u: 1.0 if u < 0.8 else 1.0 + 2.2 * (u - 0.8), mat=0)

    # 6. thigh lacing: two ribbons wound opposite ways (they cross front and back), a bow at the top; 7. ankle rings
    for sg in (1, -1):
        xlo, xhi = (0.004, 0.26) if sg > 0 else (-0.26, -0.004)
        for hand in (1, -1):
            pts = []; outs = []; n = 90
            for i in range(n + 1):
                u = i / n; z = 0.715 - 0.235 * u; pr = SK.profile(z, xlo, xhi)
                if not pr: continue
                t = PI + hand * (2 * PI * 2.0 * u + 0.4)
                pts.append(at(pr, t, 0.0035)); outs.append(Vector((math.sin(t), math.cos(t), 0)))
            sweep(bm, uv, pts, outs, 0.0065, 0.0018, seg=6, mat=1)
        pr = SK.profile(0.715, xlo, xhi)
        if pr:
            c = at(pr, PI + 0.4 * sg, 0.008)
            for lx in (-1, 1):   # bow loops and tails
                lp = [c + Vector((lx * 0.016 * (1 - math.cos(q)) * 0.9, -0.003 - 0.004 * math.sin(q), 0.011 * math.sin(q) + 0.004 * (1 - math.cos(q)))) for q in [i * 2 * PI / 12 for i in range(12)]]
                sweep(bm, uv, lp, Vector((0, -1, 0)), 0.0055, 0.0016, seg=6, closed=True, mat=1)
                tl = [c + Vector((lx * (0.004 + 0.014 * u), -0.004, -0.05 * u - 0.008 * u * u)) for u in [i / 6 for i in range(7)]]
                sweep(bm, uv, tl, Vector((0, -1, 0)), 0.005, 0.0015, seg=6, mat=1)
            bmesh.ops.create_uvsphere(bm, u_segments=8, v_segments=6, radius=0.0065, matrix=__import__("mathutils").Matrix.Translation(c + Vector((0, -0.003, 0))))
        for z, w, extra, mt in ((0.125, 0.0075, 0.007, 3), (0.148, 0.004, 0.004, 3)):
            pr = SK.profile(z, xlo, xhi)
            if pr: p, o = loop(pr, z, extra, n=28, zf=lambda t: 0.006 * math.sin(t + 1.0)); sweep(bm, uv, p, o, w, w, seg=7, closed=True, mat=mt)
    for f in bm.faces:
        if f.material_index == 0 and len(f.verts) == 3: f.material_index = 1   # the bow knots (uv spheres)
    trims = new_obj("P_Trims", bm, [M_ROPE, M_RIB, M_DARK, M_GOLD, M_BAND]); weights_from(trims, wsrc, rig)

    # 8. the coat: open at the front, tied by the rope, flaring into folds with a torn, uneven hem
    NR, NC = 46, 96; ZT = 1.305; P = []; hemz = []
    for j in range(NC):
        a = j / (NC - 1) * 2 - 1
        hz = 0.40 + 0.07 * math.sin(2.3 * a * 2.7 + 0.5) - 0.10 * ss(-0.2, -1.0, a) + 0.05 * tri(a * 9.3) + 0.03 * tri(a * 21.7 + 0.3) + 0.04 * hsh(j // 3, 1)
        hemz.append(hz)
    for i in range(NR):
        row = []; u = i / (NR - 1)
        for j in range(NC):
            a = j / (NC - 1) * 2 - 1
            z = ZT - (ZT - hemz[j]) * u
            if z >= ZB:
                up = (z - ZB) / (ZT - ZB); thm = 2.78 - 1.05 * up ** 1.3; th = a * thm
                pr = ALL.profile(z, -0.13, 0.13) or prb
                p = at(pr, th, 0.011 + 0.004 * up)
            else:
                t = (ZB - z) / (ZB - 0.36); thm = 2.78 - 0.55 * t; th = a * thm
                r = RR(prb, th) + 0.011 + 0.17 * t ** 0.8 + t * (0.024 * math.sin(7 * th + 1.3) + 0.013 * math.sin(13 * th + 0.4) + 0.008 * math.sin(23 * th))
                d = Vector((math.sin(th), math.cos(th), 0)); p = Vector((prb[0].x, prb[0].y, z)) + d * r
                ps = SK.profile(z, -0.25, 0.25)
                if ps:
                    need = (at(ps, th, 0.028) - Vector((prb[0].x, prb[0].y, z))).dot(d)
                    if need > r: p += d * (need - r)
                p.y += 0.03 * t * t    # hangs a little behind her
            row.append(p)
        P.append(row)
    def tears(i, j):
        k = hsh(j // 2, 7)
        return (k < 0.16 and i > NR - 3 - int(hsh(j // 2, 8) * 9)) or (hsh(i // 2, j // 2, 3) < 0.012 and i > NR * 0.45)
    coat = grid("P_Coat", P, [M_COAT, M_LINE], uvs=9.0, holes=tears); solidify(coat, 0.0045, 1); weights_from(coat, wsrc, rig); parts.append(coat)

    # 9. wide sleeves, drooping under the arm, ragged at the cuff
    arm = SK.profile(1.266, -0.6, 0.6); ay = 0.023; az = 1.266
    for sg in (1, -1):
        Ps = []; NS, NP = 20, 28
        for i in range(NS):
            s = i / (NS - 1); row = []
            for q in range(NP):
                ph = q / NP * 2 * PI
                send = 1.0 - 0.10 * tri(q * 0.37) - 0.07 * hsh(q, 5); s2 = s * send
                r = 0.050 + 0.018 * s2 + 0.085 * s2 ** 2; r *= 1 + 0.07 * math.sin(5 * ph + 5 * s2) * s2
                cz = az - (r - 0.048) * 0.86
                row.append(Vector((sg * (0.100 + 0.42 * s2), ay + math.sin(ph) * r * 0.82 * sg, cz + math.cos(ph) * r)))
            Ps.append(row[::-1])
        sl = grid("P_Sleeve" + ("L" if sg > 0 else "R"), Ps, [M_COAT, M_LINE], uvs=7.0, cyclic=True,
                  holes=lambda i, j: hsh(j // 2, 17) < 0.2 and i > NS - 2 - int(hsh(j // 2, 18) * 4))
        solidify(sl, 0.0045, 1); weights_from(sl, wsrc, rig); parts.append(sl)

    # 10. shoulder mantle: a second layer over the shoulders, torn along its edge
    NRM, NCM = 14, 72; Pm = []; nc0 = Vector((0, 0.022, 0))
    for i in range(NRM):
        t = i / (NRM - 1); row = []
        for j in range(NCM):
            th = (j / (NCM - 1) * 2 - 1) * (PI - 0.16); sn = abs(math.sin(th))
            ze = 1.165 + 0.14 * sn ** 1.2 + 0.03 * tri(th * 4.1) + 0.02 * hsh(j // 2, 31) + 0.012 * math.sin(11 * th)
            ex = 0.225 * math.sin(th); ey = (0.150 if math.cos(th) < 0 else 0.135) * math.cos(th)
            tt = t ** 0.85; z = 1.348 - (1.348 - ze) * t ** 1.7 + 0.006 * t * math.sin(9 * th + 1.0)
            p = Vector((0.052 * math.sin(th) + (ex - 0.052 * math.sin(th)) * tt, nc0.y + 0.052 * math.cos(th) + (ey - 0.052 * math.cos(th)) * tt, z))
            if sn < 0.75:
                pr = ALL.profile(z, -0.2, 0.2)
                if pr:
                    d = Vector((math.sin(th), math.cos(th), 0)); need = (at(pr, th, 0.02) - Vector((0, nc0.y, z))).dot(d); have = (p - Vector((0, nc0.y, z))).dot(d)
                    if need > have: p += d * (need - have) * ss(0.0, 0.3, t)
            row.append(p)
        Pm.append(row)
    mant = grid("P_Mantle", Pm, [M_COAT, M_LINE], uvs=6.0, holes=lambda i, j: hsh(j // 2, 41) < 0.14 and i > NRM - 2 - int(hsh(j // 2, 42) * 3))
    solidify(mant, 0.005, 1); weights_from(mant, wsrc, rig); parts.append(mant)

    # one mesh, bound to the skeleton
    for o in parts: bind(o, rig)
    parts.append(trims)
    for o in bpy.data.objects: o.select_set(o in parts)
    bpy.context.view_layer.objects.active = parts[0]; bpy.ops.object.join()
    out = bpy.context.view_layer.objects.active; out.name = "VR_Tatters_Outfit"; out.data.name = "VR_Tatters_Outfit"
    bpy.data.objects.remove(wsrc, do_unlink=True)
    tris = sum(len(p.vertices) - 2 for p in out.data.polygons)
    if preview: shots(preview, wear)
    for o in bpy.data.objects: o.select_set(o == rig or o == out)
    bpy.context.view_layer.objects.active = rig
    d = os.path.join(CHAR, "gear", "vrm"); os.makedirs(d, exist_ok=True); path = os.path.join(d, "VR_%s_Tatters.glb" % name)
    bpy.ops.export_scene.gltf(filepath=path, export_format="GLB", use_selection=True, export_animations=False, export_skins=True,
                              export_apply=False, export_yup=True, export_image_format="AUTO", use_active_scene=True)
    print("wrote", path, "| triangles", tris, "| skin colour", [round(c, 3) for c in col])


def shots(folder, wear):
    """Preview pictures (Workbench): the outfit on the hero with her own clothes hidden."""
    os.makedirs(folder, exist_ok=True)
    for o in wear: o.hide_render = True
    sc = bpy.context.scene; sc.render.engine = "BLENDER_WORKBENCH"; sh = sc.display.shading; sh.light = "STUDIO"; sh.color_type = "TEXTURE"
    sh.show_cavity = True; sh.cavity_type = "BOTH"; sh.show_shadows = False
    sc.render.resolution_x = 760; sc.render.resolution_y = 1100
    cam = bpy.data.objects.new("C", bpy.data.cameras.new("C")); sc.collection.objects.link(cam); sc.camera = cam; cam.data.type = "ORTHO"
    def shot(nm, ang, zc=0.82, scale=1.75, pitch=0.0):
        cam.data.ortho_scale = scale; d = 4.0
        cam.location = (math.sin(ang) * d * math.cos(pitch), -math.cos(ang) * d * math.cos(pitch), zc + d * math.sin(pitch)); cam.rotation_euler = (PI / 2 - pitch, 0, ang)
        sc.render.filepath = os.path.join(folder, nm); bpy.ops.render.render(write_still=True)
    shot("tw_front.png", 0); shot("tw_back.png", PI); shot("tw_34.png", 0.7, pitch=0.12); shot("tw_side.png", PI / 2)
    shot("tw_torso.png", 0.25, zc=1.16, scale=0.62); shot("tw_legs.png", 0.3, zc=0.5, scale=0.9)


if __name__ == "__main__":
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    if args: build(args[0], args[1] if len(args) > 1 else "")
    else: print("usage: blender --background --factory-startup --python tools/vrm/outfit_tatters.py -- <Name> [preview_folder]")
