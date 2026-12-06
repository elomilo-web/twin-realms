"""Twin Realms chibi heroes: one model per class + one race-parts kit, built in Blender in the KayKit toy style (docs/KAYKIT.md).

Run inside Blender (MCP bridge or the Text editor):
    exec(open(r"C:/Users/traec/Documents/GitHub/twin-realms/tools/kaykit/kk_heroes.py", encoding="utf-8-sig").read())
    build_class("warrior")          # builds into the scene (look at it)
    build_all(export_=True)         # every class + the race kit -> assets/models/char/KC_<class>.glb, KC_RaceParts.glb

Skeleton: the game skeleton as refitted onto the KayKit Adventurers joints (taken from KK_Knight.glb), so every game clip plays.
Every part is made of chunky bevelled primitives, weighted to the nearest of a few named bones (rigid toy joints, blended torso).
Materials are flat colours with names the game reads (AvatarKay.cs):
  KC_Skin  (tinted to the race skin colour)    KC_Hair (race hair colour)    KC_Eyes (race eye colour, glows for glow races)
  everything else keeps its own colour.
Mesh names follow the KayKit parts AvatarKay.cs knows: <Char>_Body, <Char>_Head, <Char>_Hair (male hair), <Char>_HairF (female
hair), <Char>_Helmet / <Char>_Hat (only with a head item: kaykit.hideWithHelm), <Char>_Cape (kaykit.capeParts).
Race kit: Race_<feature>_<kind> meshes (Race_Ears_human, Race_Ears_pointy, Race_Horns_oni, Race_Tail_fox, Race_Wings_fae, Race_Tusks,
Race_Beard ...), shown by Appearance.Ears / HornKind / Tail / Wings / Tusks / Beard.

2026-12-05 rig + wing pass (notes for the next pass):
  - skeleton() refits the template (refit_hands): the finger chains now sit inside the ball hands and the toe bones end at the boot toe
    (they stuck 0.35 m out of the hands). Bone directions and rolls are kept, so the clips still play as made. Hands and gloves stay
    rigid on hand_l / hand_r on purpose (toy fists); nothing is weighted to the fingers.
  - Anything on the shared skeleton must be re-exported together: build_all() (classes + KC_RaceParts.glb), then kc_gear.export_gear()
    (249 gear pieces + KC_Base.glb). export_wing() writes KC_Wing.glb (Golden Wings, AvatarKay.KayWings).
  - Race_Wings_fae roots on the back at y .29 and sweeps back (it floated 0.2 m off the back and swept forward into the arms).
"""
import bpy, bmesh, math, os
from mathutils import Vector, Matrix

REPO = r"C:\Users\traec\Documents\GitHub\twin-realms"
SKEL = os.path.join(REPO, "assets", "models", "char", "KK_Knight.glb")
OUT = os.path.join(REPO, "assets", "models", "char")
COLL = "KC_Build"

# ---------------------------------------------------------------- joints (Blender space, faces -Y, T pose), from KK_Knight
J = {}
HEAD_C = Vector((0, 0.0, 1.74))      # centre of the head block
HEAD_S = Vector((0.98, 0.86, 0.92))  # head block size


# ---------------------------------------------------------------- materials
_MATS = {}
def mat(name, col, rough=0.6, metal=0.0, emit=0.0):
    """Flat toy colour. col = 'rrggbb'."""
    key = "KC_" + name
    m = bpy.data.materials.get(key) or bpy.data.materials.new(key)
    m.use_nodes = True
    b = next(n for n in m.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    c = tuple(int(col[i:i + 2], 16) / 255 for i in (0, 2, 4))
    lin = tuple(x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4 for x in c)
    b.inputs["Base Color"].default_value = (*lin, 1)
    b.inputs["Roughness"].default_value = rough
    b.inputs["Metallic"].default_value = metal
    if emit > 0:
        b.inputs["Emission Color"].default_value = (*lin, 1); b.inputs["Emission Strength"].default_value = emit
    else:
        b.inputs["Emission Strength"].default_value = 0.0
    m.diffuse_color = (*lin, 1)
    _MATS[key] = m
    return m


# ---------------------------------------------------------------- scene / skeleton
def _coll():
    c = bpy.data.collections.get(COLL)
    if not c:
        c = bpy.data.collections.new(COLL); bpy.context.scene.collection.children.link(c)
    return c


def clear():
    c = _coll()
    for o in list(c.objects): bpy.data.objects.remove(o, do_unlink=True)
    for m in list(bpy.data.meshes):
        if m.users == 0: bpy.data.meshes.remove(m)


def skeleton(name="KC_Rig"):
    """The refitted game skeleton (meshes of the source dropped)."""
    c = _coll()
    old = bpy.data.objects.get(name)
    if old: return old
    tpl = bpy.data.objects.get("KC_RigTemplate")
    if tpl:
        refit_hands(tpl)
        arm = tpl.copy(); arm.data = tpl.data.copy(); c.objects.link(arm); arm.name = name
        arm.hide_set(False); arm.hide_render = False
        return arm
    before = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=SKEL)
    new = [o for o in bpy.data.objects if o not in before]
    arm = next(o for o in new if o.type == "ARMATURE")
    for o in new:
        if o is not arm: bpy.data.objects.remove(o, do_unlink=True)
    for cc in list(arm.users_collection): cc.objects.unlink(arm)
    c.objects.link(arm); arm.name = "KC_RigTemplate"
    refit_hands(arm)
    arm.hide_set(True); arm.hide_render = True
    return skeleton(name)


# Finger chains (2026-12-05 rig pass): KK_Knight.glb kept the finger bones of the long-armed source skeleton, so on the chibi body every
# finger started 0.35 m past the round hand (index_01 at x 1.15 while the hand ball ends at 0.9) and reached out to x 1.6: the skeleton
# looked broken and a grip pose curled the fingers in mid-air. Each chain now starts inside the hand ball (root moved toward the wrist,
# per axis HAND_ROOT) and is shrunk uniformly (HAND_LEN), so every bone keeps its rest direction and roll (the clips' finger rotations
# still apply as made) but the whole hand, fingers curled or open, stays inside the ball. Nothing is weighted to the fingers: the ball
# hand (and glove) is rigid on hand_l / hand_r, which is what a toy fist should do.
HAND_ROOT = Vector((.22, .5, .6))
HAND_LEN = .2
FINGERS = ("thumb", "index", "middle", "ring", "pinky")


def refit_hands(arm):
    """Moves the finger chains of an armature into the chibi ball hands (idempotent: marks arm.data['kc_hands_refit'])."""
    if arm.data.get("kc_hands_refit"): return arm
    hid = arm.hide_get(); arm.hide_set(False)
    prev = bpy.context.view_layer.objects.active
    for o in bpy.context.view_layer.objects: o.select_set(False)
    bpy.context.view_layer.objects.active = arm; arm.select_set(True)
    bpy.ops.object.mode_set(mode="EDIT")
    eb = arm.data.edit_bones
    for sd in ("l", "r"):
        hand = eb.get("hand_" + sd)
        if not hand: continue
        H = hand.head.copy(); plan = []
        for f in FINGERS:
            chain = [eb.get(f"{f}_0{i}_{sd}") for i in (1, 2, 3)] + [eb.get(f"{f}_04_leaf_{sd}")]
            chain = [b for b in chain if b]
            if not chain: continue
            root = chain[0].head.copy(); d = root - H
            nr = H + Vector((d.x * HAND_ROOT.x, d.y * HAND_ROOT.y, d.z * HAND_ROOT.z))
            plan += [(b, nr + (b.head - root) * HAND_LEN, nr + (b.tail - root) * HAND_LEN) for b in chain]
        for b, h, t in plan:   # root to leaf, so connected children agree with their parents
            b.head = h; b.tail = t
    for sd in ("l", "r"):   # the toe bone and its leaf ended 0.07 / 0.24 m past the boot toe: shorter, same direction
        for n, k in ((f"ball_{sd}", .5), (f"ball_leaf_{sd}", .25)):
            b = eb.get(n)
            if b: b.tail = b.head + (b.tail - b.head) * k
        lf, bl = eb.get(f"ball_leaf_{sd}"), eb.get(f"ball_{sd}")
        if lf and bl:
            d = lf.tail - lf.head; lf.head = bl.tail.copy(); lf.tail = lf.head + d
    bpy.ops.object.mode_set(mode="OBJECT")
    arm.data["kc_hands_refit"] = True
    arm.hide_set(hid)
    if prev: bpy.context.view_layer.objects.active = prev
    return arm


def joints(arm):
    J.clear()
    for b in arm.data.bones:
        J[b.name] = (arm.matrix_world @ b.head_local, arm.matrix_world @ b.tail_local)
    return J


# ---------------------------------------------------------------- primitives (bmesh, world space)
def _new_obj(name, bm, material):
    me = bpy.data.meshes.new(name); bm.to_mesh(me); bm.free()
    o = bpy.data.objects.new(name, me); _coll().objects.link(o)
    me.materials.append(material)
    for p in me.polygons: p.use_smooth = True
    return o


def _bevel(bm, w, seg=2):
    if w > 0:
        bmesh.ops.bevel(bm, geom=list(bm.edges) + list(bm.verts) if False else list(bm.edges), offset=w, segments=seg,
                        profile=0.5, affect="EDGES", clamp_overlap=True)


def box(name, center, size, material, bevel=0.06, seg=2, rot=None, taper=None):
    """Rounded box. taper = (sx, sy) scale of the top face relative to the bottom."""
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    for v in bm.verts:
        if taper and v.co.z > 0: v.co.x *= taper[0]; v.co.y *= taper[1]
        v.co = Vector((v.co.x * size[0], v.co.y * size[1], v.co.z * size[2]))
    b = min(bevel, min(size) * 0.45)
    _bevel(bm, b, seg)
    M = Matrix.Translation(Vector(center)) @ (rot.to_matrix().to_4x4() if rot is not None else Matrix())
    bmesh.ops.transform(bm, matrix=M, verts=bm.verts)
    return _new_obj(name, bm, material)


def ball(name, center, radius, material, scale=(1, 1, 1), seg=16, rings=10, rot=None, cut=None):
    """Ellipsoid. cut = keep only z >= cut (local, -1..1 of the radius) for domes."""
    bm = bmesh.new()
    bmesh.ops.create_uvsphere(bm, u_segments=seg, v_segments=rings, radius=radius)
    if cut is not None:
        geom = [v for v in bm.verts if v.co.z < cut * radius - 1e-5]
        bmesh.ops.delete(bm, geom=geom, context="VERTS")
        edges = [e for e in bm.edges if e.is_boundary]
        if edges: bmesh.ops.holes_fill(bm, edges=edges, sides=0)
    for v in bm.verts: v.co = Vector((v.co.x * scale[0], v.co.y * scale[1], v.co.z * scale[2]))
    M = Matrix.Translation(Vector(center)) @ (rot.to_matrix().to_4x4() if rot is not None else Matrix())
    bmesh.ops.transform(bm, matrix=M, verts=bm.verts)
    return _new_obj(name, bm, material)


def tube(name, a, b, r1, r2, material, seg=12, bevel=0.03, cap=True):
    """Tapered cylinder from point a to point b (rounded ends)."""
    a, b = Vector(a), Vector(b); d = b - a; L = d.length
    bm = bmesh.new()
    bmesh.ops.create_cone(bm, cap_ends=cap, cap_tris=False, segments=seg, radius1=r1, radius2=r2, depth=L)
    if bevel > 0:
        ring = [e for e in bm.edges if not e.is_boundary and abs(e.verts[0].co.z - e.verts[1].co.z) < 1e-6]
        bmesh.ops.bevel(bm, geom=ring, offset=min(bevel, r1 * 0.45, r2 * 0.45), segments=2, profile=0.5, affect="EDGES", clamp_overlap=True)
    q = Vector((0, 0, 1)).rotation_difference(d.normalized())
    M = Matrix.Translation((a + b) / 2) @ q.to_matrix().to_4x4()
    bmesh.ops.transform(bm, matrix=M, verts=bm.verts)
    return _new_obj(name, bm, material)


def _smooth(a, b, t):
    t = max(0.0, min(1.0, (t - a) / (b - a))); return t * t * (3 - 2 * t)


def _catmull(pts, t):
    """A point on the Catmull-Rom curve through pts, t in 0..1 over the whole curve."""
    n = len(pts) - 1; f = min(max(t, 0.0), 1.0) * n; i = min(int(f), n - 1); u = f - i
    p0 = pts[max(i - 1, 0)]; p1 = pts[i]; p2 = pts[i + 1]; p3 = pts[min(i + 2, n)]
    return 0.5 * ((2 * p1) + (-p0 + p2) * u + (2 * p0 - 5 * p1 + 4 * p2 - p3) * u * u + (-p0 + 3 * p1 - 3 * p2 + p3) * u * u * u)


def plume(name, pts, radius, material, t0=0.0, t1=1.0, steps=40, seg=18, tip_mat=None, tip_from=2.0):
    """One smooth tube along a curve through pts with radius(t) (t 0..1 over the whole curve), from t0 to t1, both ends closed:
    tails, plumes. Rings are carried along the curve (parallel transport). tip_mat colours the faces past tip_from (one mesh,
    no seam). Keep the radius below the curve's bend radius, or the inside of a bend folds over itself (dark bands)."""
    bm = bmesh.new(); rings = []
    n = max(2, int(steps * (t1 - t0)) + 1)
    ts = [t0 + (t1 - t0) * k / (n - 1) for k in range(n)]
    tang = lambda t: (_catmull(pts, min(t + .01, 1.0)) - _catmull(pts, max(t - .01, 0.0))).normalized()
    t_prev = tang(ts[0]); side = t_prev.cross(Vector((0, 0, 1)) if abs(t_prev.z) < .9 else Vector((1, 0, 0))).normalized()
    for t in ts:
        c = _catmull(pts, t); tg = tang(t)
        side = (side - tg * side.dot(tg)).normalized(); up = tg.cross(side).normalized()   # carry the frame round the bend
        r = max(radius(t), .004)
        rings.append([bm.verts.new(c + (side * math.cos(a) + up * math.sin(a)) * r) for a in (2 * math.pi * j / seg for j in range(seg))])
    for k, (a, b) in enumerate(zip(rings, rings[1:])):
        mi = 1 if tip_mat is not None and (ts[k] + ts[k + 1]) * .5 >= tip_from else 0
        for j in range(seg):
            bm.faces.new((a[j], a[(j + 1) % seg], b[(j + 1) % seg], b[j])).material_index = mi
    for ring, t, sgn in ((rings[0], ts[0], -1), (rings[-1], ts[-1], 1)):   # close each end with a small dome to a point
        c = _catmull(pts, t); tg = tang(t); r = max(radius(t), .004)
        tip = bm.verts.new(c + tg * sgn * r * .6)
        mi = 1 if tip_mat is not None and t >= tip_from else 0
        for j in range(seg):
            f = (ring[j], ring[(j + 1) % seg], tip) if sgn > 0 else (ring[(j + 1) % seg], ring[j], tip)
            bm.faces.new(f).material_index = mi
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    o = _new_obj(name, bm, material)
    if tip_mat is not None: o.data.materials.append(tip_mat)
    return o


def cone(name, base, tip, r, material, seg=12, r2=0.0):
    return tube(name, base, tip, r, max(r2, 0.0005), material, seg=seg, bevel=0.0)


def torus(name, center, R, r, material, rot=None, seg=24, seg2=8, scale=(1, 1, 1)):
    bm = bmesh.new()
    verts = []
    for i in range(seg):
        a = 2 * math.pi * i / seg
        row = []
        for j in range(seg2):
            t = 2 * math.pi * j / seg2
            x = (R + r * math.cos(t)) * math.cos(a); y = (R + r * math.cos(t)) * math.sin(a); z = r * math.sin(t)
            row.append(bm.verts.new((x * scale[0], y * scale[1], z * scale[2])))
        verts.append(row)
    for i in range(seg):
        for j in range(seg2):
            bm.faces.new((verts[i][j], verts[(i + 1) % seg][j], verts[(i + 1) % seg][(j + 1) % seg2], verts[i][(j + 1) % seg2]))
    M = Matrix.Translation(Vector(center)) @ (rot.to_matrix().to_4x4() if rot is not None else Matrix())
    bmesh.ops.transform(bm, matrix=M, verts=bm.verts)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    return _new_obj(name, bm, material)


def poly_extrude(name, pts2d, depth, material, plane="xz", at=(0, 0, 0), bevel=0.01, rot=None):
    """A flat outline (list of 2D points) extruded by depth: blades of hair, leaves, wings, crests."""
    bm = bmesh.new()
    vs = []
    for (u, v) in pts2d:
        if plane == "xz": co = Vector((u, -depth / 2, v))
        elif plane == "yz": co = Vector((-depth / 2, u, v))
        else: co = Vector((u, v, -depth / 2))
        vs.append(bm.verts.new(co))
    f = bm.faces.new(vs)
    n = {"xz": Vector((0, depth, 0)), "yz": Vector((depth, 0, 0)), "xy": Vector((0, 0, depth))}[plane]
    r = bmesh.ops.extrude_face_region(bm, geom=[f])
    bmesh.ops.translate(bm, vec=n, verts=[e for e in r["geom"] if isinstance(e, bmesh.types.BMVert)])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    if bevel > 0:
        bmesh.ops.bevel(bm, geom=list(bm.edges), offset=bevel, segments=1, profile=0.5, affect="EDGES", clamp_overlap=True)
    M = Matrix.Translation(Vector(at)) @ (rot.to_matrix().to_4x4() if rot is not None else Matrix())
    bmesh.ops.transform(bm, matrix=M, verts=bm.verts)
    o = _new_obj(name, bm, material)
    for p in o.data.polygons: p.use_smooth = False
    return o


def mirror_x(o):
    """A mirrored copy (x -> -x) of a part, also mirroring _l/_r bone tags."""
    c = o.copy(); c.data = o.data.copy(); _coll().objects.link(c)
    c.data.transform(Matrix.Scale(-1, 4, (1, 0, 0)))
    c.data.flip_normals()
    tag = o.get("bones")
    if tag:
        c["bones"] = [b[:-2] + ("_r" if b.endswith("_l") else "_l") if b[-2:] in ("_l", "_r") else b for b in tag]
    return c


# ---------------------------------------------------------------- weights
def _seg_dist(p, a, b):
    ab = b - a; t = max(0.0, min(1.0, (p - a).dot(ab) / max(ab.length_squared, 1e-9)))
    return (p - (a + ab * t)).length


def tag(o, *bones):
    o["bones"] = list(bones); return o


def weight(o):
    """Weights from the part's bone tags: one tag = rigid, more = blended by distance to each bone."""
    bones = list(o.get("bones", ["spine_02"]))
    for b in bones: o.vertex_groups.new(name=b)
    mw = o.matrix_world
    for v in o.data.vertices:
        p = mw @ v.co
        if len(bones) == 1:
            o.vertex_groups[bones[0]].add([v.index], 1.0, "REPLACE"); continue
        ds = [(_seg_dist(p, *J[b]), b) for b in bones]
        ws = [(1.0 / max(d, 0.01) ** 4, b) for d, b in ds]
        ws.sort(reverse=True); ws = ws[:2]; s = sum(w for w, _ in ws)
        for w, b in ws: o.vertex_groups[b].add([v.index], w / s, "REPLACE")


def join(name, parts, arm):
    """Weights every part, joins them into one skinned mesh named name (nested lists are flattened)."""
    def flat(xs):
        for x in xs:
            if isinstance(x, (list, tuple)): yield from flat(x)
            elif x: yield x
    parts = list(flat(parts))
    if not parts: return None
    for p in parts: weight(p)
    bpy.ops.object.select_all(action="DESELECT")
    for p in parts: p.select_set(True)
    bpy.context.view_layer.objects.active = parts[0]
    if len(parts) > 1: bpy.ops.object.join()
    o = bpy.context.view_layer.objects.active; o.name = name; o.data.name = name
    if "bones" in o: del o["bones"]
    o.parent = arm
    md = o.modifiers.new("Armature", "ARMATURE"); md.object = arm
    return o


# ---------------------------------------------------------------- the base chibi body
def V(x, y, z): return Vector((x, y, z))


def legs(c, boots="boot", pants="pants"):
    """Short chunky legs and boots (both sides). c = palette dict of materials."""
    out = []
    for s in (1, -1):
        sd = "l" if s > 0 else "r"
        out.append(tag(tube("thigh", V(s * .165, 0, .52), V(s * .168, 0, .29), .125, .112, c[pants]), f"thigh_{sd}"))
        out.append(tag(tube("calf", V(s * .168, 0, .30), V(s * .17, .0, .14), .112, .1, c[pants]), f"calf_{sd}"))
        out.append(tag(box("boot", V(s * .17, -.05, .085), (.23, .34, .18), c[boots], bevel=.07, seg=3), f"foot_{sd}", f"ball_{sd}"))
        out.append(tag(tube("cuff", V(s * .17, .0, .2), V(s * .17, 0, .13), .125, .125, c[boots], bevel=.03), f"calf_{sd}"))
        out.append(tag(box("sole", V(s * .17, -.05, .018), (.24, .35, .04), c["sole"], bevel=.015), f"foot_{sd}", f"ball_{sd}"))
    return out


def torso(c, cloth="tunic", w=.6, d=.44, top=1.2, bot=.42, taper=(1.08, 1.0)):
    h = top - bot
    t = tag(box("torso", V(0, .01, bot + h / 2), (w, d, h), c[cloth], bevel=.12, seg=3, taper=taper), "pelvis", "spine_01", "spine_02", "spine_03")
    return [t]


def arms(c, sleeve="tunic", hand="skin", upper=None, fore=None):
    out = []
    for s in (1, -1):
        sd = "l" if s > 0 else "r"
        out.append(tag(ball("shoulder", V(s * .25, 0, 1.1), .14, c[upper or sleeve], scale=(1, 1, 1)), f"upperarm_{sd}"))
        out.append(tag(tube("uarm", V(s * .24, 0, 1.105), V(s * .47, 0, 1.105), .11, .1, c[upper or sleeve]), f"upperarm_{sd}"))
        out.append(tag(tube("farm", V(s * .45, 0, 1.105), V(s * .7, 0, 1.105), .1, .09, c[fore or sleeve]), f"lowerarm_{sd}"))
        out.append(tag(ball("hand", V(s * .79, -.005, 1.105), .105, c[hand], scale=(1.05, .9, 1.05)), f"hand_{sd}"))
        out.append(tag(ball("thumb", V(s * .75, -.085, 1.125), .045, c[hand], scale=(1.2, 1, 1)), f"hand_{sd}"))
    return out


def head(c):
    """Big rounded head + toy face (eyes with a glint, brows, nose, mouth, blush)."""
    hd = [tag(box("head", HEAD_C, HEAD_S, c["skin"], bevel=.3, seg=4), "Head")]
    fy = HEAD_C.y - HEAD_S.y / 2
    face = []
    for s in (1, -1):
        face.append(ball("eye", V(s * .2, fy + .01, 1.67), .085, c["eyes"], scale=(.72, .4, 1.1)))
        face.append(ball("glint", V(s * .18, fy - .022, 1.71), .024, c["white"], scale=(1, .6, 1)))
        face.append(box("brow", V(s * .21, fy + .005, 1.82), (.15, .05, .04), c["hair"], bevel=.015, rot=Matrix.Rotation(-s * .12, 3, "Y").to_quaternion()))
        face.append(ball("blush", V(s * .32, fy + .012, 1.55), .055, c["blush"], scale=(1.2, .3, .7)))
    face.append(ball("nose", V(0, fy - .005, 1.6), .04, c["skin"], scale=(1.1, .8, .9)))
    face.append(box("mouth", V(0, fy + .002, 1.5), (.1, .03, .028), c["mouth"], bevel=.012))
    for f in face: tag(f, "Head")
    return hd + face


def hair_short(c, style="tuft"):
    """Male hair: a cap over the head top and back, fringe tufts."""
    out = [box("hair", V(0, .06, 1.88), (1.06, .9, .8), c["hair"], bevel=.32, seg=5)]
    fy = HEAD_C.y - HEAD_S.y / 2
    if style == "tuft":
        for i, x in enumerate((-.3, -.12, .08, .27)):
            out.append(ball("tuft", V(x, fy + .07, 2.0 - abs(x) * .25), .14, c["hair"], scale=(1.1, .7, .9),
                            rot=Matrix.Rotation((.35 if x < 0 else -.35), 3, "Y").to_quaternion()))
    elif style == "spiky":
        for x in (-.32, -.1, .12, .32):
            out.append(cone("spike", V(x, .0, 2.08), V(x * 1.4, -.1, 2.35), .13, c["hair"]))
        out.append(ball("fringe", V(0, fy + .08, 1.98), .2, c["hair"], scale=(2.2, .6, .7)))
    elif style == "topknot":
        out.append(ball("knot", V(0, .1, 2.3), .14, c["hair"]))
        out.append(ball("fringe", V(0, fy + .1, 2.02), .2, c["hair"], scale=(2.2, .6, .55)))
    for o in out: tag(o, "Head")
    return out


def hair_long(c):
    """Female hair: cap, side-swept fringe, long locks over the shoulders, a ponytail."""
    out = [box("hair", V(0, .06, 1.86), (1.08, .92, .84), c["hair"], bevel=.32, seg=5)]
    out.append(box("flow", V(0, .3, 1.38), (.92, .3, .5), c["hair"], bevel=.14, seg=3, taper=(1.12, 1.0)))
    fy = HEAD_C.y - HEAD_S.y / 2
    out.append(ball("fringe", V(-.12, fy + .08, 2.0), .22, c["hair"], scale=(1.9, .6, .7), rot=Matrix.Rotation(.25, 3, "Y").to_quaternion()))
    out.append(ball("fringe2", V(.28, fy + .1, 1.96), .14, c["hair"], scale=(1.0, .6, .9)))
    for s in (1, -1):
        out.append(box("lock", V(s * .48, -.08, 1.5), (.14, .24, .62), c["hair"], bevel=.06))
    out.append(ball("tie", V(0, .54, 1.98), .08, c["hairtie"]))
    tail = ball("pony", V(0, .68, 1.66), .17, c["hair"], scale=(.85, .8, 1.9), rot=Q("X", -.25))
    for o in out: tag(o, "Head")
    tag(tail, "Head", "neck_01")
    return out + [tail]


# ---------------------------------------------------------------- gear pieces
def Q(axis, ang): return Matrix.Rotation(ang, 3, axis).to_quaternion()


SPINE = ("pelvis", "spine_01", "spine_02", "spine_03")


def chest(m, w=.66, d=.5, top=1.2, bot=.66, taper=(1.0, 1.0), y=0.0):
    return tag(box("chest", V(0, .01 + y, (top + bot) / 2), (w, d, top - bot), m, bevel=.12, seg=3, taper=taper), "spine_01", "spine_02", "spine_03")


def belt(m, z=.6, w=.66, d=.5, h=.1, buckle=None):
    out = [tag(box("belt", V(0, .01, z), (w, d, h), m, bevel=.04), "pelvis", "spine_01")]
    if buckle: out.append(tag(box("buckle", V(0, -d / 2 - .005, z), (.14, .05, .12), buckle, bevel=.02), "pelvis", "spine_01"))
    return out


def pauldrons(m, r=.18, flat=.75, z=1.17, trim=None, spikes=None):
    out = []
    for s in (1, -1):
        sd = "l" if s > 0 else "r"
        out.append(tag(ball("pauldron", V(s * .27, 0, z), r, m, scale=(1.25, 1.15, flat), cut=-.25), f"upperarm_{sd}"))
        if trim: out.append(tag(torus("ptrim", V(s * .27, 0, z - r * flat * .2), r * 1.15, .025, trim, scale=(1.08, 1.0, 1)), f"upperarm_{sd}"))
        if spikes: out.append(tag(cone("pspike", V(s * .3, 0, z + r * .5), V(s * .4, 0, z + r * 1.4), .05, spikes), f"upperarm_{sd}"))
    return out


def skirt(m, top=.62, bot=.3, w=.66, d=.5, flare=1.25, front_slit=False):
    """A skirt / kilt / robe bottom: a box widening downwards, blended over the hips and thighs."""
    h = top - bot
    o = box("skirt", V(0, .01, (top + bot) / 2), (w * flare, d * flare, h), m, bevel=.08, seg=2, taper=(1 / flare, 1 / flare))
    return [tag(o, "pelvis", "thigh_l", "thigh_r")]


def tabard(m, top=1.1, bot=.3, w=.34, trim=None, emblem=None, emblem_m=None):
    out = [tag(box("tabard", V(0, -.255, (top + bot) / 2), (w, .04, top - bot), m, bevel=.015), "spine_02", "spine_01", "pelvis", "thigh_l", "thigh_r")]
    out.append(tag(box("tabardb", V(0, .265, (top + bot) / 2), (w, .04, top - bot), m, bevel=.015), "spine_02", "spine_01", "pelvis", "thigh_l", "thigh_r"))
    if trim: out.append(tag(box("tabtrim", V(0, -.27, bot + .03), (w + .02, .045, .05), trim, bevel=.01), "pelvis", "thigh_l", "thigh_r"))
    if emblem == "cross":
        out.append(tag(box("em1", V(0, -.28, .9), (.06, .03, .22), emblem_m, bevel=.01), "spine_02"))
        out.append(tag(box("em2", V(0, -.28, .93), (.17, .03, .06), emblem_m, bevel=.01), "spine_02"))
    elif emblem == "sun":
        out.append(tag(ball("em", V(0, -.28, .92), .07, emblem_m, scale=(1, .4, 1)), "spine_02"))
        for i in range(8):
            a = i * math.pi / 4
            out.append(tag(box("ray", V(math.cos(a) * .11, -.28, .92 + math.sin(a) * .11), (.025, .025, .05), emblem_m, bevel=.005, rot=Q("Y", -a + math.pi / 2)), "spine_02"))
    return out


def cape(m, top=1.18, bot=.2, w=.62, flare=1.35, collar=None):
    o = box("cape", V(0, .29, (top + bot) / 2), (w * flare, .05, top - bot), m, bevel=.02, taper=(1 / flare, 1.0))
    out = [tag(o, "spine_03", "spine_02", "spine_01", "pelvis")]
    if collar: out.append(tag(torus("collar", V(0, .04, 1.2), .3, .06, collar, scale=(1.05, 1, 1)), "spine_03"))
    return out


def gloves(m, cuff=True):
    out = []
    for s in (1, -1):
        sd = "l" if s > 0 else "r"
        out.append(tag(ball("glove", V(s * .795, -.005, 1.105), .115, m, scale=(1.05, .92, 1.05)), f"hand_{sd}"))
        out.append(tag(ball("gthumb", V(s * .755, -.09, 1.125), .05, m, scale=(1.2, 1, 1)), f"hand_{sd}"))
        if cuff: out.append(tag(tube("gcuff", V(s * .64, 0, 1.105), V(s * .72, 0, 1.105), .115, .12, m, bevel=.02), f"lowerarm_{sd}"))
    return out


def bracers(m):
    return [tag(tube("bracer", V(s * .56, 0, 1.105), V(s * .7, 0, 1.105), .11, .105, m, bevel=.02), f"lowerarm_{'l' if s > 0 else 'r'}") for s in (1, -1)]


def strap(m, a, b, w=.07, bones=("spine_02", "spine_03", "spine_01")):
    """A flat strap from a to b laid just outside the chest (diagonal harness, quiver strap, sash)."""
    a, b = Vector(a), Vector(b); d = b - a
    q = Vector((0, 0, 1)).rotation_difference(d.normalized())
    return tag(box("strap", (a + b) / 2, (w, .03, d.length), m, bevel=.01, rot=q), *bones)


def wrap_strap(m, a, b, w=.07, bones=("spine_02", "spine_03", "spine_01")):
    """A sash across the front and back of the torso."""
    out = [strap(m, a, b, w, bones)]
    a2 = Vector(a); b2 = Vector(b); a2.y = -a2.y; b2.y = -b2.y
    out.append(strap(m, a2, b2, w, bones))
    return out


def necklace(m, bead_m=None, z=1.2, R=.24, beads=0, pendant=None):
    out = [tag(torus("neck", V(0, -.02, z), R, .025, m, scale=(1.05, .95, 1), rot=Q("X", .25)), "spine_03")]
    for i in range(beads):
        a = math.pi * (0.15 + 0.7 * i / max(beads - 1, 1))
        out.append(tag(ball("bead", V(math.cos(a) * R * 1.05, -math.sin(a) * R * .95 - .02, z - math.sin(a) * .06), .045, bead_m or m), "spine_03"))
    if pendant: out.append(tag(ball("pendant", V(0, -.27, z - .1), .06, pendant, scale=(1, .5, 1.2)), "spine_03"))
    return out


# ---------------------------------------------------------------- headgear (Helmet / Hat parts: shown with a head item)
def trim(o, keep_if):
    """Deletes the vertices of o for which keep_if(world co) is False (opens a hood's face)."""
    bm = bmesh.new(); bm.from_mesh(o.data)
    bad = [v for v in bm.verts if not keep_if(o.matrix_world @ v.co)]
    bmesh.ops.delete(bm, geom=bad, context="VERTS")
    bm.to_mesh(o.data); bm.free()
    return o


def horn(m, pts, r0, r1=.01, bones=("Head",)):
    """A curved horn through pts (tapered tubes)."""
    out = []; n = len(pts) - 1
    for i in range(n):
        ra = r0 + (r1 - r0) * i / n; rb = r0 + (r1 - r0) * (i + 1) / n
        out.append(tag(tube("horn", pts[i], pts[i + 1], ra, max(rb, .006), m, seg=10, bevel=0), *bones))
        if i < n - 1: out.append(tag(ball("hj", pts[i + 1], rb, m, seg=10, rings=6), *bones))
    return out


def dome(m, z=1.8, r=.6, sx=1.0, sy=.96, sz=.86, cut=-.12, guard=True):
    """A rounded helmet; guard = a plate wrapping the back and sides of the head below it (no bald nape)."""
    d = tag(ball("dome", V(0, .02, z), r, m, scale=(sx, sy, sz), cut=cut, seg=24, rings=14), "Head")
    if not guard: return d
    g = box("guard", V(0, .12, 1.62), (1.1, .74, .56), m, bevel=.24, seg=3)
    trim(g, lambda p: p.y > -.2)
    thicken(g, .04)
    return [d, tag(g, "Head")]


def hood(m, tip=True, depth=.62):
    h = ball("hood", V(0, .04, 1.8), 1.0, m, scale=(.72, .68, .66), seg=24, rings=14)
    trim(h, lambda p: not (p.y < -.28 and ((p.x / .5) ** 2 + ((p.z - 1.68) / .4) ** 2) < 1.0))
    thicken(h, .05)
    out = [tag(h, "Head")]
    if tip:
        out.append(tag(tube("htip", V(0, .5, 2.08), V(0, .78, 1.92), .26, .13, m, seg=14, bevel=0), "Head"))
        out.append(tag(ball("htipend", V(0, .8, 1.9), .13, m, seg=12, rings=8), "Head"))
    return out


def thicken(o, t):
    """Gives an open shell (a trimmed hood) an inner wall t thick, so its edge reads as cloth, not a paper rim."""
    bm = bmesh.new(); bm.from_mesh(o.data)
    bmesh.ops.solidify(bm, geom=list(bm.faces), thickness=t)
    bm.to_mesh(o.data); bm.free()
    for p in o.data.polygons: p.use_smooth = True
    return o


def wizard_hat(m, band=None, tip=(0, .25, 2.95)):
    out = [tag(tube("brim", V(0, .02, 2.1), V(0, .02, 2.14), .82, .82, m, seg=28, bevel=.015), "Head"),
           tag(tube("crown", V(0, .03, 2.12), V(0, .1, 2.55), .45, .3, m, seg=20, bevel=0), "Head"),
           tag(cone("ctip", V(0, .1, 2.54), tip, .3, m, seg=20), "Head")]
    if band: out.append(tag(tube("band", V(0, .03, 2.14), V(0, .035, 2.24), .455, .43, band, seg=20, bevel=0), "Head"))
    return out


# ---------------------------------------------------------------- classes
def base_mats():
    return {"skin": mat("Skin", "f0c29c", .7), "hair": mat("Hair", "7a4a24", .75), "eyes": mat("Eyes", "201a24", .25),
            "white": mat("White", "ffffff", .2), "blush": mat("Blush", "f29486", .8), "mouth": mat("Mouth", "6a2a24", .8),
            "hairtie": mat("Ribbon", "e04a6a", .6),
            "steel": mat("Steel", "c4ccd6", .35, .55), "dsteel": mat("DarkSteel", "6c7480", .4, .5), "gold": mat("Gold", "f2b840", .3, .7),
            "leather": mat("Leather", "a0663a", .7), "dleather": mat("DarkLeather", "5e3c26", .7), "boot": mat("Boot", "54382a", .7),
            "wood": mat("Wood", "9a6a3c", .8), "bone": mat("Bone", "eee4c8", .6), "fur": mat("Fur", "d2b48a", .9), "dfur": mat("DarkFur", "7a5a40", .9),
            "rope": mat("Rope", "d8b878", .9), "black": mat("Black", "26222a", .6), "sole": mat("Sole", "3a2a22", .8)}


def P(cls, **cols):
    """Class colours as materials KC_<cls>_<name>."""
    return {k: mat(f"{cls}_{k}", v, .65) for k, v in cols.items()}


def build_parts(cls, c):
    """-> dict part -> list of primitives: Body, Hat/Helmet, Cape, plus hair style."""
    B = []; H = []; C = []; hair = "tuft"; hatname = "Hat"
    if cls == "warrior":
        p = P(cls, tunic="c8343a", cape="34489a", pants="5a4a40")
        B += legs({**c, **p}, boots="steel") + torso({**c, **p}) + arms({**c, **p}, sleeve="tunic", hand="steel", upper="steel")
        B += [chest(c["steel"], top=1.22, bot=.62)] + belt(c["leather"], buckle=c["gold"]) + skirt(p["tunic"], top=.6, bot=.32)
        B += pauldrons(c["steel"], trim=c["gold"]) + gloves(c["steel"])
        C += cape(p["cape"])
        hatname = "Helmet"
        H += [dome(c["steel"], z=1.78, r=.62, sz=.9, cut=-.2)]
        H += [tag(box("visor", V(0, -.47, 1.9), (.9, .12, .12), c["dsteel"], bevel=.04), "Head")]
        for s in (1, -1): H.append(tag(box("cheek", V(s * .46, -.12, 1.5), (.14, .5, .4), c["steel"], bevel=.06), "Head"))
        H += [tag(ball("plume", V(0, .1, 2.42), .16, p["tunic"], scale=(.6, 1.8, 1.0)), "Head")]
    elif cls == "rogue":   # Ranger
        p = P(cls, tunic="4e8a3a", cape="3a6a2a", pants="6a5236", hood="447a32")
        B += legs({**c, **p}) + torso({**c, **p}) + arms({**c, **p}, hand="skin")
        B += [chest(c["leather"], w=.64, d=.48, top=1.15, bot=.66)] + belt(c["dleather"], buckle=c["gold"]) + bracers(c["dleather"])
        B += [tag(torus("cowl", V(0, .02, 1.2), .3, .08, p["hood"], scale=(1.1, 1.05, 1)), "spine_03")]
        B += [strap(c["dleather"], (.26, -.27, 1.18), (-.26, -.27, .66))]
        B += [tag(tube("quiver", V(.12, .36, .62), V(-.1, .36, 1.2), .1, .11, c["leather"]), "spine_02", "spine_03")]
        for i, dx in enumerate((-.05, .0, .05)):
            B.append(tag(cone("fletch", V(-.1 + dx, .38 + dx * .3, 1.2), V(-.15 + dx, .38, 1.38), .045, c["white"], seg=6), "spine_03"))
        B += skirt(p["tunic"], top=.6, bot=.34, flare=1.18)
        C += cape(p["cape"], top=1.15, bot=.5, flare=1.2)
        H += hood(p["hood"])
    elif cls == "mage":
        p = P(cls, robe="3a5ad0", cape="22307a", trim="f2c04a", pants="2a2a5a", hat="3550c0")
        B += legs({**c, **p}, boots="dleather") + torso({**c, "tunic": p["robe"]}) + arms({**c, "tunic": p["robe"]})
        B += skirt(p["robe"], top=.68, bot=.08, flare=1.35)
        B += [tag(tube("hem", V(0, .01, .08), V(0, .01, .14), .5, .48, p["trim"], seg=20, bevel=.01), "thigh_l", "thigh_r", "pelvis")]
        B += belt(p["trim"], z=.66, h=.08) + [tag(torus("collar", V(0, .02, 1.2), .3, .07, p["trim"]), "spine_03")]
        for s in (1, -1): B.append(tag(tube("cuff", V(s * .62, 0, 1.105), V(s * .72, 0, 1.105), .12, .15, p["trim"], bevel=.01), f"lowerarm_{'l' if s > 0 else 'r'}"))
        C += cape(p["cape"])
        H += wizard_hat(p["hat"], band=p["trim"])
        hair = "tuft"
    elif cls == "paladin":
        p = P(cls, tabard="f4efe0", cape="e8b040", pants="7a6a5a")
        B += legs({**c, **p}, boots="steel") + torso({**c, "tunic": c["steel"]}) + arms({**c, "tunic": c["steel"]}, hand="steel")
        B += [chest(c["steel"], top=1.22, bot=.6)] + tabard(p["tabard"], trim=c["gold"], emblem="sun", emblem_m=c["gold"]) + belt(c["dleather"], buckle=c["gold"])
        B += pauldrons(c["gold"], r=.2) + gloves(c["steel"]) + skirt(c["dsteel"], top=.6, bot=.34, flare=1.15)
        C += cape(p["cape"])
        hatname = "Helmet"
        H += [dome(c["steel"], z=1.8, r=.62, sz=.9, cut=-.15), tag(torus("hband", V(0, .02, 1.74), .6, .04, c["gold"], scale=(1, .95, 1)), "Head")]
        for s in (1, -1):
            H.append(tag(poly_extrude("wing", [(0, 0), (.28, .18), (.42, .42), (.2, .3), (.06, .2)], .05, c["white"], plane="xz", at=(s * .55, .1, 1.95),
                                     rot=(Q("Z", math.pi) if s < 0 else None)), "Head"))
    elif cls == "berserker":
        p = P(cls, kilt="9a3a22", pants="5a3424", paint="3a6ad0")
        B += legs({**c, **p}, boots="dfur") + torso({**c, "tunic": c["skin"]}) + arms({**c, "tunic": c["skin"]}, hand="dleather")
        B += [tag(box("abs", V(0, -.235, .85), (.3, .02, .3), c["blush"], bevel=.01), "spine_02")] if False else []
        B += wrap_strap(c["dleather"], (.28, -.25, 1.15), (-.28, -.25, .62), w=.09)
        B += belt(c["dleather"], z=.58, h=.14, buckle=c["steel"]) + skirt(p["kilt"], top=.56, bot=.28, flare=1.3)
        B += [tag(ball("furl", V(.28, 0, 1.18), .22, c["fur"], scale=(1.2, 1.1, .8), cut=-.3), "upperarm_l", "spine_03")]
        B += [tag(ball("furc", V(0, .05, 1.17), .3, c["fur"], scale=(1.25, 1.0, .5)), "spine_03")]
        B += bracers(c["dleather"])
        hair = "spiky"; hatname = "Helmet"
        H += [dome(c["dsteel"], z=1.82, r=.6, sz=.82, cut=-.1), tag(torus("hrim", V(0, .02, 1.79), .6, .05, c["dleather"]), "Head")]
        for s in (1, -1):
            H += horn(c["bone"], [V(s * .5, 0, 1.98), V(s * .78, -.05, 2.08), V(s * .9, -.1, 2.35), V(s * .86, -.14, 2.55)], .12)
    elif cls == "assassin":
        p = P(cls, suit="3a3646", sash="8a3ac0", pants="2e2a38", hood="2e2a3a")
        B += legs({**c, **p}, boots="black") + torso({**c, "tunic": p["suit"]}) + arms({**c, "tunic": p["suit"]}, hand="black")
        B += wrap_strap(p["sash"], (.3, -.25, 1.15), (-.3, -.25, .6), w=.1) + belt(p["sash"], z=.6, h=.1)
        B += [tag(box("tail", V(-.18, -.27, .46), (.08, .03, .3), p["sash"], bevel=.01, rot=Q("Y", .2)), "pelvis")]
        B += [tag(tube("dagbelt", V(.3, -.1, .58), V(.4, -.12, .38), .04, .03, c["dleather"]), "pelvis")]
        B += bracers(c["dleather"]) + skirt(p["suit"], top=.6, bot=.36, flare=1.15)
        B += [tag(torus("scarf", V(0, .01, 1.22), .29, .085, p["sash"], scale=(1.1, 1.05, 1)), "spine_03")]
        C += [tag(box("scarftail", V(.12, .32, 1.0), (.14, .03, .45), p["sash"], bevel=.01, rot=Q("Y", -.25)), "spine_03", "spine_02")]
        H += hood(p["hood"], tip=True)
        H += [tag(box("mask", V(0, -.44, 1.5), (.82, .06, .26), p["hood"], bevel=.05), "Head")]
    elif cls == "spellblade":
        p = P(cls, coat="6a44b0", cape="2a7a9a", trim="5ee0e0", pants="3a2e5a")
        B += legs({**c, **p}, boots="dleather") + torso({**c, "tunic": p["coat"]}) + arms({**c, "tunic": p["coat"]}, hand="dleather")
        B += skirt(p["coat"], top=.62, bot=.22, flare=1.2) + belt(c["dleather"], buckle=p["trim"])
        B += [tag(box("lapel", V(0, -.255, .95), (.08, .03, .5), p["trim"], bevel=.01), "spine_02", "spine_03")]
        B += [tag(ball("pauld", V(.28, 0, 1.18), .19, c["steel"], scale=(1.25, 1.15, .75), cut=-.25), "upperarm_l")]
        B += [tag(ball("rune", V(.28, -.14, 1.2), .05, p["trim"], scale=(1, .5, 1)), "upperarm_l")]
        C += cape(p["cape"], top=1.18, bot=.4, flare=1.25)
        H += [tag(torus("circlet", V(0, .0, 1.95), .53, .035, c["gold"], scale=(1, .9, 1)), "Head"),
              tag(ball("gem", V(0, -.48, 1.95), .06, p["trim"], scale=(1, .6, 1.3)), "Head")]
        hair = "spiky"
    elif cls == "cleric":
        p = P(cls, robe="f2f0f8", cape="5a86d8", trim="f2c04a", pants="c8c8d8")
        B += legs({**c, **p}, boots="leather") + torso({**c, "tunic": p["robe"]}) + arms({**c, "tunic": p["robe"]})
        B += skirt(p["robe"], top=.68, bot=.08, flare=1.35)
        B += [tag(box("stole", V(s * .13, -.26, .75), (.1, .03, .82), p["cape"], bevel=.01), "spine_02", "spine_01", "pelvis") for s in (1, -1)]
        B += belt(p["trim"], z=.66, h=.07) + necklace(p["trim"], pendant=p["trim"], z=1.2)
        C += cape(p["cape"], collar=p["trim"])
        H += [tag(box("mitre", V(0, .04, 2.42), (.82, .66, .72), p["robe"], bevel=.12, taper=(.55, .9)), "Head"),
              tag(box("mband", V(0, .04, 2.1), (.9, .74, .14), p["trim"], bevel=.04), "Head"),
              tag(box("mc1", V(0, -.29, 2.44), (.08, .04, .34), p["trim"], bevel=.012), "Head"),
              tag(box("mc2", V(0, -.28, 2.48), (.24, .04, .08), p["trim"], bevel=.012), "Head")]
    elif cls == "druid":
        p = P(cls, robe="4e9a3e", cape="7a5230", leaf="78c84a", pants="5a4a2a")
        B += legs({**c, **p}, boots="dleather") + torso({**c, "tunic": p["robe"]}) + arms({**c, "tunic": p["robe"]})
        B += skirt(p["robe"], top=.66, bot=.12, flare=1.3) + belt(c["rope"], z=.64, h=.06)
        for i in range(7):
            a = math.pi * (i / 6.0)
            x = math.cos(a) * .34; y = -math.sin(a) * .1 + .02
            B.append(tag(poly_extrude("leaf", [(0, 0), (.08, .1), (0, .26), (-.08, .1)], .03, p["leaf"], plane="xz", at=(x, y - .22 if i not in (0, 6) else y, 1.0),
                                      rot=Q("Y", math.pi + (a - math.pi / 2) * .6)), "spine_03", "spine_02"))
        C += cape(p["cape"], top=1.18, bot=.25)
        H += [tag(torus("vine", V(0, 0, 2.0), .54, .045, c["wood"], scale=(1, .92, 1)), "Head")]
        for s in (1, -1):
            H += horn(c["wood"], [V(s * .4, .05, 2.05), V(s * .55, .1, 2.35), V(s * .5, .12, 2.6)], .05, .02)
            H += horn(c["wood"], [V(s * .55, .1, 2.35), V(s * .78, .12, 2.5)], .03, .015)
        for x in (-.3, .3, 0):
            H.append(tag(poly_extrude("hleaf", [(0, 0), (.07, .08), (0, .2), (-.07, .08)], .03, p["leaf"], plane="xz", at=(x, -.44, 1.98)), "Head"))
    elif cls == "necromancer":
        p = P(cls, robe="36303e", cape="8a1a3a", trim="b8d8a0", pants="2a2430")
        B += legs({**c, **p}, boots="black") + torso({**c, "tunic": p["robe"]}) + arms({**c, "tunic": p["robe"]}, hand="skin")
        B += skirt(p["robe"], top=.68, bot=.08, flare=1.35) + belt(p["cape"], z=.64, h=.08)
        B += [tag(ball("skullb", V(0, -.3, .64), .08, c["bone"], scale=(1, .7, 1)), "pelvis")]
        B += [tag(ball("bpaul", V(s * .28, 0, 1.2), .16, c["bone"], scale=(1.2, 1.1, .7), cut=-.2), f"upperarm_{'l' if s > 0 else 'r'}") for s in (1, -1)]
        C += cape(p["cape"]) + [tag(box("hicollar", V(0, .2, 1.36), (.8, .06, .36), p["cape"], bevel=.03, taper=(1.3, 1)), "spine_03")]
        H += hood(p["robe"], tip=False)
        H += [tag(ball("skull", V(0, -.52, 2.0), .1, c["bone"], scale=(1, .7, .9)), "Head")]
        for s in (1, -1): H.append(tag(ball("sk_eye", V(s * .035, -.585, 2.0), .025, c["black"]), "Head"))
    elif cls == "warlock":
        p = P(cls, robe="8a2a5a", cape="4a1430", trim="e04aa0", pants="3a1428")
        B += legs({**c, **p}, boots="black") + torso({**c, "tunic": p["robe"]}) + arms({**c, "tunic": p["robe"]})
        B += skirt(p["robe"], top=.68, bot=.1, flare=1.32) + belt(p["trim"], z=.65, h=.07, buckle=c["gold"])
        for i, x in enumerate((-.3, -.15, 0, .15, .3)):
            B.append(tag(cone("collarspike", V(x, .05, 1.18), V(x * 1.4, .12, 1.45 - abs(x) * .3), .07, p["cape"], seg=6), "spine_03"))
        C += cape(p["cape"], top=1.18, bot=.15, flare=1.4)
        H += hood(p["robe"], tip=False)
        for s in (1, -1): H += horn(c["black"], [V(s * .4, -.12, 2.22), V(s * .66, -.08, 2.42), V(s * .74, .05, 2.66), V(s * .62, .14, 2.84)], .11, .02)
    elif cls == "lancer":
        p = P(cls, tunic="3a6aa8", cape="e0b040", pants="4a4a5a")
        B += legs({**c, **p}, boots="steel") + torso({**c, **p}) + arms({**c, **p}, hand="steel", upper="steel")
        B += [chest(c["steel"], top=1.22, bot=.62)] + belt(c["dleather"], buckle=c["gold"]) + skirt(p["tunic"], top=.6, bot=.3, flare=1.2)
        B += pauldrons(c["steel"], r=.2, flat=.6, trim=p["tunic"]) + gloves(c["steel"])
        C += cape(p["cape"], top=1.18, bot=.3)
        hatname = "Helmet"
        H += [dome(c["steel"], z=1.8, r=.62, sz=.92, cut=-.15)]
        H += [tag(box("crest", V(0, .05, 2.38), (.08, .8, .3), p["cape"], bevel=.04, taper=(1, .8)), "Head")]
        for s in (1, -1): H.append(tag(box("cheek", V(s * .47, -.15, 1.52), (.12, .4, .38), c["steel"], bevel=.05), "Head"))
    elif cls == "warden":
        p = P(cls, tunic="7a5a3a", cape="3a7a3a", pants="5a4a34")
        B += legs({**c, **p}, boots="boot") + torso({**c, **p}) + arms({**c, **p}, hand="dleather")
        B += [chest(c["leather"], top=1.18, bot=.64, d=.5)] + belt(c["dleather"], buckle=c["steel"]) + skirt(c["leather"], top=.62, bot=.32, flare=1.25)
        B += pauldrons(c["wood"], r=.19, flat=.7, trim=c["steel"]) + bracers(c["dleather"])
        B += [tag(ball("furc", V(0, .05, 1.17), .3, c["dfur"], scale=(1.25, 1.0, .5)), "spine_03")]
        C += cape(p["cape"])
        hatname = "Helmet"; hair = "spiky"
        H += [dome(c["steel"], z=1.82, r=.6, sz=.85, cut=-.1), tag(torus("hrim", V(0, .02, 1.79), .6, .045, c["dleather"]), "Head"),
              tag(box("nasal", V(0, -.56, 1.72), (.08, .06, .34), c["steel"], bevel=.02), "Head")]
    elif cls == "monk":
        p = P(cls, gi="f08a2a", pants="d8b070", sash="8a3a1a")
        B += legs({**c, **p}, boots="rope") + torso({**c, "tunic": p["gi"]}) + arms({**c, "tunic": c["skin"]}, hand="skin")
        B += [tag(box("gi_v", V(0, -.256, 1.0), (.18, .02, .3), c["skin"], bevel=.01, taper=(1.6, 1)), "spine_02", "spine_03")]
        B += belt(p["sash"], z=.6, h=.12) + [tag(box("sasht", V(.15, -.28, .45), (.1, .03, .26), p["sash"], bevel=.01), "pelvis")]
        B += [tag(tube("wrap", V(s * .62, 0, 1.105), V(s * .73, 0, 1.105), .1, .1, c["white"], bevel=.02), f"lowerarm_{'l' if s > 0 else 'r'}") for s in (1, -1)]
        B += necklace(c["wood"], bead_m=c["wood"], beads=9, z=1.2, R=.27)
        B += skirt(p["pants"], top=.58, bot=.3, flare=1.25)
        hair = "topknot"
        H += [tag(cone("straw", V(0, .02, 2.15), V(0, .02, 2.55), .9, c["rope"], seg=24), "Head"),
              tag(tube("strawband", V(0, .02, 2.17), V(0, .02, 2.2), .55, .5, p["sash"], seg=20, bevel=0), "Head")]
    elif cls == "bard":
        p = P(cls, doublet="b03a7a", cape="f0b840", sleeve="f4d878", pants="5a2a4a", hat="7a2a6a", feather="5ad0f0")
        B += legs({**c, **p}, boots="leather") + torso({**c, "tunic": p["doublet"]}) + arms({**c, "tunic": p["sleeve"]})
        B += [tag(ball("puff", V(s * .3, 0, 1.12), .17, p["doublet"], scale=(1.2, 1.1, 1.0)), f"upperarm_{'l' if s > 0 else 'r'}") for s in (1, -1)]
        B += belt(c["leather"], buckle=c["gold"]) + skirt(p["doublet"], top=.6, bot=.36, flare=1.25)
        B += [tag(box("lace", V(0, -.256, .92), (.07, .02, .4), p["sleeve"], bevel=.01), "spine_02")]
        B += [tag(ball("lute", V(-.1, .38, .75), .22, c["wood"], scale=(1, .45, 1.2)), "spine_02", "spine_01"),
              tag(box("neckl", V(.08, .38, 1.15), (.07, .05, .5), c["dleather"], bevel=.01, rot=Q("Y", -.35)), "spine_03")]
        B += [strap(c["dleather"], (.26, -.27, 1.18), (-.26, -.27, .66))]
        C += cape(p["cape"], top=1.18, bot=.6, flare=1.2)
        H += [tag(ball("beret", V(-.08, .0, 2.12), .5, p["hat"], scale=(1.1, 1.05, .38)), "Head"),
              tag(poly_extrude("feather", [(0, 0), (.08, .2), (.06, .5), (0, .62), (-.04, .4)], .03, p["feather"], plane="yz", at=(.32, .1, 2.1),
                               rot=Q("X", -.3)), "Head")]
    elif cls == "shaman":
        p = P(cls, tunic="7a8a42", cape="6a4a2a", paint="d04a2a", pants="5a4a2a", feather="e8e0d0", tip="d04a2a")
        B += legs({**c, **p}, boots="dfur") + torso({**c, **p}) + arms({**c, **p}, hand="skin")
        B += [tag(ball("mantle", V(0, .03, 1.16), .36, c["fur"], scale=(1.25, 1.05, .45)), "spine_03")]
        B += necklace(c["dleather"], bead_m=c["bone"], beads=7, z=1.06, R=.3) + belt(c["dleather"], buckle=c["bone"])
        B += skirt(c["dfur"], top=.6, bot=.3, flare=1.3) + bracers(c["dleather"])
        C += cape(p["cape"], top=1.16, bot=.35)
        H += [tag(torus("hb", V(0, 0, 1.97), .53, .05, p["paint"], scale=(1, .92, 1)), "Head")]
        for i in range(7):
            a = -.9 + i * .3
            base = V(math.sin(a) * .45, .1 + math.cos(a) * .25, 2.02)
            H.append(tag(poly_extrude("feather", [(0, 0), (.07, .12), (.05, .42), (0, .5), (-.05, .42), (-.07, .12)], .03, p["feather"], plane="xz", at=base,
                                     rot=Q("Y", a * .6)), "Head"))
            H.append(tag(ball("ftip", base + V(math.sin(a * .6) * .45, 0, math.cos(a * .6) * .45), .045, p["tip"]), "Head"))
    elif cls == "samurai":
        p = P(cls, armor="c23a34", cape="2a2a40", lace="f2c04a", pants="3a3446")
        B += legs({**c, **p}, boots="black") + torso({**c, "tunic": p["pants"]}) + arms({**c, "tunic": p["pants"]}, hand="black")
        B += [chest(p["armor"], top=1.2, bot=.62)] + belt(p["lace"], z=.6, h=.08)
        for i in range(4):
            a = i * math.pi / 2 + math.pi / 4
            B.append(tag(box("kusazuri", V(math.cos(a) * .3, math.sin(a) * .24, .44), (.3, .06, .26), p["armor"], bevel=.02, rot=Q("Z", a + math.pi / 2)), "pelvis", "thigh_l", "thigh_r"))
        for s in (1, -1):
            sd = "l" if s > 0 else "r"
            B.append(tag(box("sode", V(s * .36, 0, 1.08), (.08, .36, .3), p["armor"], bevel=.02, rot=Q("Y", s * .35)), f"upperarm_{sd}"))
        for z in (.75, .9, 1.05): B.append(tag(box("lacing", V(0, -.262, z), (.6, .02, .03), p["lace"], bevel=.005), "spine_02"))
        hair = "topknot"; hatname = "Helmet"
        H += [dome(p["armor"], z=1.86, r=.6, sz=.75, cut=-.05)]
        H += [tag(box("shikoro", V(0, .16, 1.7), (1.3, 1.0, .18), p["armor"], bevel=.05, taper=(.82, .82)), "Head"),
              tag(box("shikoro2", V(0, .2, 1.54), (1.36, 1.0, .16), p["armor"], bevel=.05, taper=(.9, .9)), "Head")]
        H += [tag(poly_extrude("crest", [(-.5, .3), (-.3, .05), (0, 0), (.3, .05), (.5, .3), (.25, .12), (0, .08), (-.25, .12)], .04, p["lace"], plane="xz", at=(0, -.52, 2.02)), "Head")]
    elif cls == "chronomancer":
        p = P(cls, robe="3a6ab0", cape="e0c070", trim="f2d060", pants="2a3a5a", sand="f8e0a0")
        B += legs({**c, **p}, boots="dleather") + torso({**c, "tunic": p["robe"]}) + arms({**c, "tunic": p["robe"]})
        B += skirt(p["robe"], top=.68, bot=.08, flare=1.35) + belt(p["trim"], z=.66, h=.08)
        B += [tag(torus("clock", V(0, -.27, .92), .12, .025, p["trim"], rot=Q("X", math.pi / 2)), "spine_02"),
              tag(ball("clockf", V(0, -.265, .92), .11, c["white"], scale=(1, .25, 1)), "spine_02"),
              tag(box("hand1", V(0, -.3, .95), (.02, .01, .07), c["black"], bevel=0), "spine_02"),
              tag(box("hand2", V(.025, -.3, .92), (.06, .01, .02), c["black"], bevel=0), "spine_02")]
        for z in (.3, .5): B.append(tag(tube("ring", V(0, .01, z), V(0, .01, z + .03), .44 + (.5 - z) * .2, .44 + (.5 - z) * .2, p["trim"], seg=20, bevel=0), "thigh_l", "thigh_r", "pelvis"))
        C += cape(p["cape"], collar=p["trim"])
        H += [tag(tube("brim", V(0, .02, 2.1), V(0, .02, 2.14), .7, .7, p["robe"], seg=28, bevel=.015), "Head"),
              tag(tube("tophat", V(0, .02, 2.12), V(0, .02, 2.62), .4, .45, p["robe"], seg=24, bevel=.03), "Head"),
              tag(tube("tband", V(0, .02, 2.16), V(0, .02, 2.26), .415, .42, p["trim"], seg=24, bevel=0), "Head"),
              tag(cone("hg1", V(0, -.44, 2.38), V(0, -.44, 2.28), .08, p["trim"], seg=10), "Head"),
              tag(cone("hg2", V(0, -.44, 2.38), V(0, -.44, 2.48), .08, p["trim"], seg=10), "Head")]
    # ---- 2026-12-06 class pass: nine new classes (data/classes.json)
    elif cls == "vampire":   # velvet longcoat, red waistcoat, cravat, a towering collar and a crimson cape
        p = P(cls, coat="3a0a18", vest="b0182c", trim="e0c070", pants="1e1418", cape="b0182c", lining="2a0a10")
        B += legs({**c, **p}, boots="black") + torso({**c, "tunic": p["coat"]}) + arms({**c, "tunic": p["coat"]}, hand="white")
        B += [chest(p["vest"], w=.6, d=.46, top=1.16, bot=.66)] + belt(c["black"], z=.64, h=.07, buckle=p["trim"])
        B += skirt(p["coat"], top=.64, bot=.18, flare=1.22, front_slit=True)
        B += [tag(box("cravat", V(0, -.262, 1.08), (.14, .04, .16), c["white"], bevel=.03, taper=(.6, 1)), "spine_03"),
              tag(ball("brooch", V(0, -.29, 1.02), .045, p["vest"], scale=(1, .5, 1)), "spine_03")]
        for z in (.8, .92): B.append(tag(ball("button", V(0, -.25, z), .028, p["trim"], scale=(1, .5, 1)), "spine_02"))
        for s in (1, -1): B.append(tag(tube("cuff", V(s * .62, 0, 1.105), V(s * .72, 0, 1.105), .115, .14, p["vest"], bevel=.01), f"lowerarm_{'l' if s > 0 else 'r'}"))
        C += cape(p["cape"], top=1.18, bot=.12, flare=1.45)
        C += [tag(box("hicollar", V(0, .16, 1.38), (.86, .07, .44), p["lining"], bevel=.03, taper=(1.4, 1)), "spine_03")]
        for s in (1, -1): C.append(tag(box("collarwing", V(s * .42, .02, 1.36), (.07, .32, .4), p["lining"], bevel=.03, rot=Q("Z", s * .5)), "spine_03"))
        H += [tag(torus("circlet", V(0, .0, 1.97), .53, .03, p["trim"], scale=(1, .9, 1)), "Head"),
              tag(ball("ruby", V(0, -.48, 1.97), .06, p["vest"], scale=(1, .6, 1.3)), "Head")]
        hair = "tuft"
    elif cls == "werewolf":   # bare-armed, a fur mantle, wolf ears and tail, claws on both hands
        p = P(cls, vest="5a4030", pants="4a3a2a", fur="8a6a4a", inner="d89a8a", claw="f0e8d8")
        B += legs({**c, **p}, boots="dfur") + torso({**c, "tunic": p["vest"]}) + arms({**c, "tunic": c["skin"]}, hand="skin")
        B += [tag(ball("mantle", V(0, .04, 1.16), .36, p["fur"], scale=(1.3, 1.1, .5)), "spine_03")]
        B += wrap_strap(c["dleather"], (.28, -.25, 1.15), (-.28, -.25, .62), w=.08) + belt(c["dleather"], z=.58, h=.12, buckle=c["bone"])
        B += skirt(p["pants"], top=.56, bot=.3, flare=1.3) + bracers(c["dfur"])
        for s in (1, -1):
            sd = "l" if s > 0 else "r"
            for i, dy in enumerate((-.07, 0, .07)):
                B.append(tag(cone("claw", V(s * .86, -.04 + dy, 1.12), V(s * 1.0, -.08 + dy * 1.3, 1.08), .028, p["claw"], seg=6), f"hand_{sd}"))
            # wolf ears on the head (always on: a helmet hides the hair, not these)
            B.append(tag(cone("ear", V(s * .36, .05, 2.12), V(s * .5, .08, 2.62), .19, p["fur"], seg=4), "Head"))
            B.append(tag(cone("earin", V(s * .36, -.06, 2.14), V(s * .48, -.03, 2.54), .11, p["inner"], seg=4), "Head"))
        tail = [V(0, .3, .62), V(0, .56, .46), V(0, .82, .5), V(0, 1.0, .7)]
        for i in range(3): B.append(tag(tube("tail", tail[i], tail[i + 1], .13 - i * .02, .11 - i * .02, p["fur"], seg=12, bevel=0), "pelvis"))
        B.append(tag(ball("tailtip", tail[3], .1, c["fur"], scale=(1, 1, 1.3)), "pelvis"))
        hair = "spiky"
    elif cls == "ninja":   # black shinobi suit, a red scarf and headband, a face mask
        p = P(cls, suit="22222e", scarf="c82424", wrap="3a3a4a", plate="c4ccd6")
        B += legs({**c, "pants": p["suit"]}, boots="black") + torso({**c, "tunic": p["suit"]}) + arms({**c, "tunic": p["suit"]}, hand="black")
        B += belt(p["scarf"], z=.6, h=.1) + skirt(p["suit"], top=.6, bot=.36, flare=1.12)
        B += [tag(box("sashtail", V(.18, -.28, .46), (.08, .03, .3), p["scarf"], bevel=.01, rot=Q("Y", -.2)), "pelvis")]
        B += [tag(tube("wrap", V(s * .58, 0, 1.105), V(s * .72, 0, 1.105), .108, .108, p["wrap"], bevel=.02), f"lowerarm_{'l' if s > 0 else 'r'}") for s in (1, -1)]
        B += [tag(tube("shinwrap", V(s * .168, 0, .32), V(s * .17, 0, .18), .118, .112, p["wrap"], bevel=.02), f"calf_{'l' if s > 0 else 'r'}") for s in (1, -1)]
        B += [tag(torus("scarf", V(0, .01, 1.22), .29, .09, p["scarf"], scale=(1.1, 1.05, 1)), "spine_03")]
        B += [strap(c["dleather"], (-.26, -.27, 1.18), (.26, -.27, .66))]
        B += [tag(box("tantosheath", V(-.1, .34, .9), (.08, .06, .7), c["black"], bevel=.02, rot=Q("Y", .7)), "spine_02", "spine_03")]
        C += [tag(box("scarftail", V(.1, .34, 1.0), (.16, .03, .5), p["scarf"], bevel=.01, rot=Q("Y", -.3)), "spine_03", "spine_02"),
              tag(box("scarftail2", V(-.06, .36, .92), (.14, .03, .45), p["scarf"], bevel=.01, rot=Q("Y", .2)), "spine_03", "spine_02")]
        H += hood(p["suit"], tip=False)
        H += [tag(box("mask", V(0, -.44, 1.5), (.84, .06, .26), p["suit"], bevel=.05), "Head"),
              tag(torus("headband", V(0, 0, 1.92), .56, .045, p["scarf"], scale=(1, .92, 1)), "Head"),
              tag(box("hbplate", V(0, -.52, 1.92), (.3, .04, .14), p["plate"], bevel=.02), "Head")]
        hair = "spiky"
    elif cls == "technomancer":   # work coat, a riveted vest, gauntlets, a backpack reactor and brass goggles
        p = P(cls, coat="8a5a2a", vest="3a4a5a", pants="4a3a2a", brass="d8a040")
        core = mat(f"{cls}_core", "5ad8ff", .3, 0.0, 2.0)
        B += legs({**c, **p}, boots="boot") + torso({**c, "tunic": p["coat"]}) + arms({**c, "tunic": p["coat"]}, hand="dleather")
        B += [chest(p["vest"], w=.64, d=.48, top=1.16, bot=.66)] + belt(c["dleather"], buckle=p["brass"]) + skirt(p["coat"], top=.62, bot=.26, flare=1.2)
        for z in (.78, .9, 1.02):
            for s in (1, -1): B.append(tag(ball("rivet", V(s * .2, -.25, z), .025, p["brass"]), "spine_02"))
        B += gloves(c["dsteel"]) + [tag(ball("pauld", V(.28, 0, 1.18), .19, p["brass"], scale=(1.25, 1.15, .75), cut=-.25), "upperarm_l")]
        B += [tag(ball("gaunt", V(-.62, 0, 1.105), .13, c["dsteel"], scale=(1.4, 1, 1)), "lowerarm_r"),
              tag(ball("gauntcore", V(-.62, -.12, 1.11), .05, core), "lowerarm_r")]
        B += [tag(box("pack", V(0, .4, .92), (.5, .26, .5), c["dsteel"], bevel=.06), "spine_02", "spine_03"),
              tag(ball("packcore", V(0, .54, .92), .1, core, scale=(1, .5, 1)), "spine_02", "spine_03")]
        for s in (1, -1): B.append(tag(tube("exhaust", V(s * .18, .42, 1.14), V(s * .2, .46, 1.38), .055, .065, p["brass"], seg=10), "spine_03"))
        B += [strap(c["dleather"], (s * .2, -.27, 1.18), (s * .2, -.27, .68)) for s in (1, -1)]
        H += [tag(torus("gogband", V(0, 0, 1.95), .55, .04, c["dleather"], scale=(1, .92, 1)), "Head")]
        for s in (1, -1):
            H.append(tag(tube("goggle", V(s * .17, -.46, 2.0), V(s * .17, -.56, 2.0), .12, .12, p["brass"], seg=16, bevel=.01), "Head"))
            H.append(tag(ball("lens", V(s * .17, -.565, 2.0), .095, core, scale=(1, .3, 1)), "Head"))
        hair = "spiky"
    elif cls == "summoner":   # a long violet robe, a gold-trimmed hood, a grimoire at the hip
        p = P(cls, robe="3a2a6a", trim="d8b050", cape="c8a040", pants="2a2040", page="f0e8d0", cover="6a2a4a")
        glow = mat(f"{cls}_glyph", "b090ff", .3, 0.0, 2.0)
        B += legs({**c, **p}, boots="dleather") + torso({**c, "tunic": p["robe"]}) + arms({**c, "tunic": p["robe"]})
        B += skirt(p["robe"], top=.68, bot=.08, flare=1.35) + belt(p["trim"], z=.66, h=.08, buckle=glow)
        B += [tag(tube("hem", V(0, .01, .08), V(0, .01, .14), .5, .48, p["trim"], seg=20, bevel=.01), "thigh_l", "thigh_r", "pelvis")]
        B += [tag(box("book", V(.4, -.02, .62), (.1, .3, .38), p["cover"], bevel=.03), "pelvis"),
              tag(box("pages", V(.41, -.02, .62), (.11, .27, .34), p["page"], bevel=.01), "pelvis"),
              tag(ball("bookgem", V(.46, -.02, .62), .04, glow), "pelvis")]
        B += necklace(p["trim"], pendant=glow, z=1.2)
        for s in (1, -1): B.append(tag(tube("cuff", V(s * .62, 0, 1.105), V(s * .72, 0, 1.105), .12, .15, p["trim"], bevel=.01), f"lowerarm_{'l' if s > 0 else 'r'}"))
        C += cape(p["cape"], collar=p["trim"])
        H += hood(p["robe"], tip=True)
        H += [tag(torus("hoodtrim", V(0, -.28, 1.72), .48, .03, p["trim"], scale=(1, .5, 1.05), rot=Q("X", math.pi / 2)), "Head"),
              tag(ball("hoodgem", V(0, -.5, 2.08), .055, glow, scale=(1, .6, 1.3)), "Head")]
    elif cls == "elementalist":   # an ember robe with a sky-blue sash and the four element stones
        p = P(cls, robe="c85a28", sash="2a6ab0", trim="f2d060", pants="5a3a2a")
        stones = [mat(f"{cls}_fire", "ff7a20", .3, 0, 1.5), mat(f"{cls}_frost", "8ad8ff", .3, 0, 1.5), mat(f"{cls}_storm", "c0a0ff", .3, 0, 1.5), mat(f"{cls}_earth", "8a6a3a", .5)]
        B += legs({**c, **p}, boots="dleather") + torso({**c, "tunic": p["robe"]}) + arms({**c, "tunic": p["robe"]})
        B += skirt(p["robe"], top=.68, bot=.1, flare=1.32) + belt(p["trim"], z=.66, h=.08)
        B += wrap_strap(p["sash"], (.3, -.25, 1.15), (-.3, -.25, .62), w=.1)
        for i, st in enumerate(stones):
            a = math.pi * (.3 + .4 * i / 3)
            B.append(tag(ball("stone", V(math.cos(a) * .36, -math.sin(a) * .28, .66), .055, st), "pelvis", "spine_01"))
        B += [tag(torus("collar", V(0, .02, 1.2), .3, .07, p["sash"]), "spine_03")]
        C += cape(p["sash"], top=1.18, bot=.3, flare=1.3)
        H += [tag(torus("circlet", V(0, .0, 1.96), .53, .035, p["trim"], scale=(1, .9, 1)), "Head")]
        for i, st in enumerate(stones): H.append(tag(ball("cgem", V(-.24 + i * .16, -.49, 1.97), .045, st, scale=(1, .6, 1.2)), "Head"))
        hair = "tuft"
    elif cls == "boxer":   # a singlet, boxing shorts, hand wraps and big gloves, a headband
        p = P(cls, singlet="f0f0f0", shorts="c83030", band="c83030", glove="d02020", tape="f4f4f4", shoe="f4f4f4")
        B += legs({**c, "pants": c["skin"], "boot": p["shoe"]}, boots="boot") + torso({**c, "tunic": p["singlet"]}) + arms({**c, "tunic": c["skin"]}, hand="skin")
        B += [tag(box("stripe", V(0, -.25, .9), (.06, .02, .5), p["shorts"], bevel=.005), "spine_02")]
        B += skirt(p["shorts"], top=.64, bot=.36, flare=1.28) + belt(p["tape"], z=.63, h=.1)
        for s in (1, -1):
            sd = "l" if s > 0 else "r"
            B.append(tag(ball("bglove", V(s * .82, -.01, 1.105), .16, p["glove"], scale=(1.1, 1.0, 1.05)), f"hand_{sd}"))
            B.append(tag(tube("bcuff", V(s * .62, 0, 1.105), V(s * .72, 0, 1.105), .12, .13, p["tape"], bevel=.02), f"lowerarm_{sd}"))
        H += [tag(torus("headband", V(0, 0, 1.92), .56, .05, p["band"], scale=(1, .92, 1)), "Head"),
              tag(box("bandtail", V(.1, .5, 1.85), (.08, .03, .28), p["band"], bevel=.01, rot=Q("Y", -.3)), "Head")]
        hair = "spiky"
    elif cls == "angel":   # white robe under a gold breastplate, feathered wings and a halo
        p = P(cls, robe="f4f0e0", armor="e8d8a0", trim="e8c860", pants="d8d0c0", wing="ffffff")
        halo = mat(f"{cls}_halo", "ffe07a", .3, 0, 2.5)
        B += legs({**c, **p}, boots="leather") + torso({**c, "tunic": p["robe"]}) + arms({**c, "tunic": p["robe"]})
        B += [chest(p["armor"], top=1.2, bot=.66)] + belt(p["trim"], z=.64, h=.08, buckle=halo) + skirt(p["robe"], top=.64, bot=.14, flare=1.32)
        B += pauldrons(p["trim"], r=.17, flat=.7)
        for s in (1, -1):
            w = [(x * 1.45, z * 1.45) for x, z in ((0, 0), (.3, .22), (.62, .5), (.78, .42), (.7, .2), (.58, .02), (.42, -.18), (.22, -.3), (.06, -.18))]
            B.append(tag(poly_extrude("wing", w, .06, p["wing"], plane="xz", at=(s * .12, .34, 1.0), rot=(Q("Z", math.pi) if s < 0 else None)), "spine_03", "spine_02"))
            for i in range(3):
                B.append(tag(poly_extrude("feather", [(0, 0), (.1, -.05), (.24, -.2), (.05, -.12)], .04, p["wing"], plane="xz",
                                          at=(s * (.62 + i * .17), .36, 1.0 - i * .17), rot=(Q("Z", math.pi) if s < 0 else None)), "spine_03", "spine_02"))
        B.append(tag(torus("halo", V(0, .05, 2.42), .34, .04, halo, scale=(1, .95, 1)), "Head"))   # always on, floating above the head
        C += cape(p["trim"], top=1.18, bot=.5, flare=1.2)
        H += [tag(torus("laurel", V(0, 0, 1.96), .54, .04, p["trim"], scale=(1, .92, 1)), "Head")]
        for s in (1, -1):
            for i in range(3): H.append(tag(poly_extrude("lleaf", [(0, 0), (.06, .06), (0, .16), (-.06, .06)], .02, p["trim"], plane="xz", at=(s * (.3 + i * .08), -.4 + i * .1, 1.98), rot=Q("Y", s * (.6 + i * .2))), "Head"))
    elif cls == "demon":   # a dark harness, spiked pauldrons, horns, a spade tail and an ember cape
        p = P(cls, harness="4a1010", pants="2a1010", cape="c02a10", trim="e04a1a", horn="2a1a1a")
        ember = mat(f"{cls}_ember", "ff5a1a", .3, 0, 2.0)
        B += legs({**c, **p}, boots="black") + torso({**c, "tunic": p["harness"]}) + arms({**c, "tunic": c["skin"]}, hand="black")
        B += wrap_strap(c["black"], (.28, -.25, 1.15), (-.28, -.25, .62), w=.09) + belt(c["black"], z=.6, h=.12, buckle=ember)
        B += skirt(p["pants"], top=.58, bot=.28, flare=1.3) + bracers(c["black"])
        B += pauldrons(c["black"], r=.19, flat=.7, trim=p["trim"], spikes=p["horn"])
        B += [tag(ball("sigil", V(0, -.27, .92), .06, ember, scale=(1, .4, 1)), "spine_02")]
        for s in (1, -1):   # horns (always on: they grow from the head, not the hat)
            B += horn(p["horn"], [V(s * .34, -.1, 2.12), V(s * .5, -.08, 2.32), V(s * .52, .02, 2.5), V(s * .42, .1, 2.62)], .1, .015)
        tail = [V(0, .28, .58), V(0, .48, .42), V(0, .7, .4), V(0, .86, .5)]
        for i in range(3): B.append(tag(tube("tail", tail[i], tail[i + 1], .06 - i * .012, .05 - i * .012, p["harness"], seg=10, bevel=0), "pelvis"))
        B.append(tag(poly_extrude("spade", [(0, 0), (.12, .08), (0, .24), (-.12, .08)], .03, p["trim"], plane="yz", at=(0, .86, .48)), "pelvis"))
        C += cape(p["cape"], top=1.18, bot=.15, flare=1.4)
        H += [tag(torus("crown", V(0, 0, 1.96), .53, .04, p["horn"], scale=(1, .9, 1)), "Head")]
        for i in range(5): H.append(tag(cone("cspike", V(-.3 + i * .15, -.4, 2.0), V(-.3 + i * .15, -.42, 2.18 - abs(i - 2) * .04), .04, p["horn"], seg=6), "Head"))
        hair = "spiky"
    else:
        raise KeyError(cls)
    return {"Body": B, hatname: H, "Cape": C, "hair": hair}


CLASSES = ["warrior", "rogue", "mage", "paladin", "berserker", "assassin", "spellblade", "cleric", "druid", "necromancer", "warlock",
           "lancer", "warden", "monk", "bard", "shaman", "samurai", "chronomancer",
           "vampire", "werewolf", "ninja", "technomancer", "summoner", "elementalist", "boxer", "angel", "demon"]
NEW_CLASSES_2026_12_06 = ["vampire", "werewolf", "ninja", "technomancer", "summoner", "elementalist", "boxer", "angel", "demon"]


def export_classes(classes):
    """Builds and exports only these classes (KC_<Class>.glb); the skeleton is the shared one, so the race kit and gear need no re-export."""
    written = []
    for cl in classes:
        wipe(); arm = build_class(cl)
        p = os.path.join(OUT, f"KC_{_char(cl)}.glb"); export(arm, p); written.append(p)
    wipe()
    return written


def _char(cls): return "".join(w.capitalize() for w in cls.split("_"))


def build_class(cls, offset=None, arm_name=None):
    """Builds one class hero into the scene. offset = where to stand it (for a lineup). Returns the armature."""
    arm = skeleton(arm_name or ("KC_Rig_" + cls))
    joints(arm)
    c = base_mats()
    parts = build_parts(cls, c)
    ch = _char(cls)
    body_parts = parts["Body"]
    out = {}
    out["Body"] = join(f"{ch}_Body", body_parts, arm)
    out["Head"] = join(f"{ch}_Head", head(c), arm)
    out["Hair"] = join(f"{ch}_Hair", hair_short(c, parts["hair"]), arm)
    out["HairF"] = join(f"{ch}_HairF", hair_long(c), arm)
    for k in ("Hat", "Helmet", "Cape"):
        if parts.get(k): out[k] = join(f"{ch}_{k}", parts[k], arm)
    out["HairF"].hide_set(True); out["HairF"].hide_render = True
    if offset is not None: arm.location = Vector(offset)
    arm["kc_class"] = cls
    return arm


def export(arm, path):
    kids = [o for o in arm.children if o.type == "MESH"]
    hidden = [o for o in kids if o.hide_get()]
    for o in hidden: o.hide_set(False)
    loc = arm.location.copy(); arm.location = (0, 0, 0)
    bpy.ops.object.select_all(action="DESELECT")
    arm.select_set(True)
    for o in kids: o.select_set(True)
    bpy.context.view_layer.objects.active = arm
    bpy.ops.export_scene.gltf(filepath=path, export_format="GLB", use_selection=True, export_animations=False, export_skins=True,
                              export_yup=True, use_active_scene=True)
    arm.location = loc
    for o in hidden: o.hide_set(True)
    print("wrote", path)


def wipe():
    """Removes every object (the template rig included) and orphan meshes."""
    for o in list(bpy.data.objects): bpy.data.objects.remove(o, do_unlink=True)
    for m in list(bpy.data.meshes):
        if m.users == 0: bpy.data.meshes.remove(m)
    for a in list(bpy.data.armatures):
        if a.users == 0: bpy.data.armatures.remove(a)


def lineup(classes=None, spacing=2.0, hats=True):
    """Every class in one row (for looking at them). hats=False shows them bare-headed (hair)."""
    wipe()
    classes = classes or CLASSES
    for i, cl in enumerate(classes):
        arm = build_class(cl, offset=(i * spacing - (len(classes) - 1) * spacing / 2, 0, 0))
        ch = _char(cl)
        for k in ("Hat", "Helmet"):
            o = bpy.data.objects.get(f"{ch}_{k}")
            if o: o.hide_set(not hats)
        h = bpy.data.objects.get(f"{ch}_Hair")
        if h and hats and bpy.data.objects.get(f"{ch}_Helmet"): h.hide_set(True)
    for area in bpy.context.screen.areas:
        if area.type == "VIEW_3D":
            area.spaces[0].shading.type = "MATERIAL"
            with bpy.context.temp_override(area=area, region=next(r for r in area.regions if r.type == "WINDOW")):
                bpy.ops.view3d.view_all()


# ---------------------------------------------------------------- race kit (one file, every race feature as its own mesh)
def _ear(m, pts, at, depth=.07, tilt=0.0, inner=None):
    """A flat ear outline (x out, z up) on both sides at at=(x, y, z) for the left side."""
    out = []
    for s in (1, -1):
        q = pts if s > 0 else [(-u, v) for (u, v) in pts]
        o = poly_extrude("ear", q, depth, m, plane="xz", at=(s * at[0], at[1], at[2]), bevel=.015, rot=Q("Z", -s * tilt))
        out.append(tag(o, "Head"))
        if inner:
            qi = [(u * .6 + (s * .04), v * .6 + .01) for (u, v) in q]
            out.append(tag(poly_extrude("eari", qi, depth * .4, inner, plane="xz", at=(s * at[0], at[1] - depth * .55, at[2]), bevel=0, rot=Q("Z", -s * tilt)), "Head"))
    return out


def race_parts(c):
    """-> {mesh name: [parts]}."""
    R = {}
    skin, hair = c["skin"], c["hair"]
    pink = mat("EarInner", "f4a0a0", .8)
    horn_m = mat("Horn", "f0e2c0", .5); dhorn = mat("DarkHorn", "3a3040", .5); oni_m = mat("OniHorn", "f6d060", .5)
    wing = mat("FaeWing", "a8e8ff", .3, emit=0.4); tusk = mat("Tusk", "fff6e0", .4); scale_m = mat("Scales", "b8583a", .45)
    gold = c["gold"]
    # ears (human ears are a part too, so special ears can replace them)
    R["Race_Ears_human"] = [tag(ball("ear", V(s * .5, .04, 1.66), .1, skin, scale=(.55, .9, 1.2)), "Head") for s in (1, -1)]
    R["Race_Ears_dwarf"] = [tag(ball("ear", V(s * .51, .04, 1.65), .13, skin, scale=(.55, .9, 1.3)), "Head") for s in (1, -1)]
    R["Race_Ears_pointy"] = _ear(skin, [(0, -.1), (.12, -.08), (.38, .26), (.06, .12), (0, .08)], (.46, .05, 1.68))
    R["Race_Ears_fae"] = _ear(skin, [(0, -.08), (.1, -.06), (.46, .42), (.05, .14), (0, .08)], (.46, .05, 1.68))
    R["Race_Ears_halfling"] = _ear(skin, [(0, -.08), (.1, -.07), (.2, .14), (.04, .1), (0, .06)], (.46, .05, 1.66))
    R["Race_Ears_orc"] = _ear(skin, [(0, -.08), (.16, -.06), (.36, .02), (.14, .08), (0, .08)], (.46, .05, 1.68))
    R["Race_Ears_demon"] = _ear(skin, [(0, -.07), (.1, -.06), (.34, .12), (.06, .1), (0, .07)], (.46, .06, 1.7), tilt=-.15)
    fox = []
    for s in (1, -1):
        fox.append(tag(cone("fox", V(s * .3, .06, 2.16), V(s * .4, .1, 2.62), .17, hair, seg=4), "Head"))
        fox.append(tag(cone("foxi", V(s * .3, -.02, 2.2), V(s * .38, .02, 2.52), .09, pink, seg=4), "Head"))
    R["Race_Ears_fox"] = fox
    fins = []
    for s in (1, -1):
        fins.append(tag(poly_extrude("fin", [(-.18, -.1), (.22, -.04), (.3, .2), (.1, .1), (-.02, .3), (-.1, .08)], .04, hair, plane="yz",
                                     at=(s * .58, .06, 1.66), bevel=.01), "Head"))
    R["Race_Ears_fin"] = fins
    # horns
    cur = []
    for s in (1, -1):
        cur += horn(dhorn, [V(s * .3, -.05, 2.14), V(s * .5, .05, 2.3), V(s * .66, .2, 2.24), V(s * .7, .22, 2.04), V(s * .6, .1, 1.94), V(s * .6, -.05, 2.02)], .1, .035)
    R["Race_Horns_curl"] = cur
    dr = []
    for s in (1, -1):
        dr += horn(horn_m, [V(s * .26, .05, 2.16), V(s * .34, .3, 2.36), V(s * .38, .62, 2.46)], .09, .015)
    R["Race_Horns_dragon"] = dr
    R["Race_Horns_oni"] = [h for s in (1, -1) for h in horn(oni_m, [V(s * .2, -.24, 2.12), V(s * .25, -.27, 2.32), V(s * .3, -.25, 2.48)], .085, .015)]
    # tails (pelvis)
    # 2026-12-06: one smooth brush (it was five separate balls stacked in a column: a string of beads, the white tip ball pressed
    # against the back). Thin at the root on the seat, full in the middle, sweeping back and curling up, a pale pointed tip.
    fox_path = [V(0, .2, .56), V(.02, .45, .48), V(.06, .72, .5), V(.1, .98, .62), V(.12, 1.14, .84), V(.1, 1.18, 1.06)]
    def fox_r(t):
        grow = .05 + .14 * _smooth(0.0, .4, t)             # root .05 -> full .19 (below the bend radius: no fold)
        return grow * (1 - .88 * _smooth(.6, 1.0, t))       # then tapers to a soft point
    R["Race_Tail_fox"] = [tag(plume("ftail", fox_path, fox_r, hair, tip_mat=c["white"], tip_from=.8), "pelvis")]
    dt = horn(skin, [V(0, .28, .56), V(0, .55, .44), V(0, .85, .3), V(0, 1.12, .2)], .12, .03, bones=("pelvis",))
    for i in range(3):
        dt.append(tag(cone("tspike", V(0, .45 + i * .25, .56 - i * .12), V(0, .5 + i * .25, .7 - i * .12), .05, scale_m, seg=4), "pelvis"))
    R["Race_Tail_dragon"] = dt
    # fae wings on the upper back (2026-12-05 wing pass: they sat 0.2 m off the back and swept FORWARD toward the arms; now they root on
    # the back between the shoulder blades, below the head and the hair, and sweep back and out, the upper pair rising, the lower drooping)
    w = []
    wing_rim = mat("FaeWingRim", "6ac8f0", .3, emit=0.6)
    up = [(u * 1.25, v * 1.15) for (u, v) in [(0, 0), (.3, .12), (.58, .4), (.56, .62), (.3, .52), (.06, .2)]]
    lo = [(u * 1.25, v * 1.2) for (u, v) in [(0, 0), (.34, -.08), (.46, -.3), (.28, -.38), (.05, -.13)]]
    for s in (1, -1):
        sweep = Q("Z", s * .55)   # tips toward +y (the back) on both sides
        for nm, pts, z, tilt in (("wingu", up, 1.04, -.12), ("wingl", lo, 1.0, .1)):
            q = pts if s > 0 else [(-u, v) for (u, v) in pts]
            rot = sweep @ Q("Y", s * tilt)
            w.append(tag(poly_extrude(nm, q, .025, wing, plane="xz", at=(s * .07, .29, z), bevel=0, rot=rot), "spine_03"))
            # a rim vein from the root to the far corner, so the thin pane reads as a wing from the side too
            far = max(pts, key=lambda p: p[0] * p[0] + p[1] * p[1])
            a = Vector((s * .07, .29, z)); b = a + (rot.to_matrix() @ Vector((s * far[0] * .92, 0, far[1] * .92)))
            w.append(tag(tube("vein", a, b, .018, .008, wing_rim, seg=6, bevel=0), "spine_03"))
        w.append(tag(ball("wroot", V(s * .07, .29, 1.02), .05, wing_rim), "spine_03"))
    R["Race_Wings_fae"] = w
    # tusks, beard
    R["Race_Tusks"] = [tag(cone("tusk", V(s * .16, -.4, 1.44), V(s * .2, -.48, 1.6), .045, tusk, seg=8), "Head") for s in (1, -1)]
    fy = HEAD_C.y - HEAD_S.y / 2
    R["Race_Beard"] = [tag(box("beard", V(0, fy + .02, 1.3), (.84, .26, .42), hair, bevel=.12, taper=(1.15, 1.0)), "Head"),
                       tag(ball("bpoint", V(0, fy + .03, 1.06), .2, hair, scale=(1.4, .6, 1.0)), "Head"),
                       tag(ball("must", V(-.12, fy - .02, 1.53), .1, hair, scale=(1.4, .6, .6)), "Head"),
                       tag(ball("must", V(.12, fy - .02, 1.53), .1, hair, scale=(1.4, .6, .6)), "Head")]
    # per race extras (Appearance.Race)
    R["Race_Extra_lumen"] = [tag(torus("halo", V(0, .05, 2.48), .34, .04, mat("Halo", "fff2a0", .3, emit=2.0)), "Head")]
    R["Race_Extra_undying"] = [tag(box("stitch", V(.22, fy + .005, 1.9), (.18, .02, .025), c["black"], bevel=.005, rot=Q("Y", .5)), "Head")] + \
        [tag(box("st", V(.22 + dx, fy + .004, 1.9 - dx * .5), (.02, .02, .07), c["black"], bevel=0, rot=Q("Y", .5)), "Head") for dx in (-.05, 0, .05)]
    # cheek scales: a row of three flat, shrinking scales curving down the outer cheek (2026-12-06: two stacked round beads beside each eye
    # read as stuck-on orange balls in the creator close-up)
    R["Race_Extra_drakeling"] = [tag(ball("scale", V(s * x, fy + y, z), r, scale_m, scale=(1.2, .28, .72)), "Head")
                                 for s in (1, -1) for (x, y, z, r) in ((.355, .022, 1.685, .037), (.378, .03, 1.638, .032), (.396, .042, 1.595, .026))]
    # forehead mark: a small violet diamond (2026-12-06: the big round one, glowing at 1.5, bloomed to a pale pink droplet in the creator)
    R["Race_Extra_shadowkin"] = [tag(box("mark", V(0, fy + .002, 1.838), (.048, .018, .048), mat("ShadowMark", "8a4dff", .3, emit=0.55), bevel=.008, rot=Q("Y", math.pi / 4)), "Head")]
    R["Race_Extra_tidekin"] = [tag(box("gill", V(s * .44, -.1, 1.46 + dz), (.02, .12, .02), c["black"], bevel=0), "Head") for s in (1, -1) for dz in (0, .05)]
    return R


# ---------------------------------------------------------------- Golden Wings (a cape-slot item: Avatar.AddWings -> AvatarKay.KayWings)
WING_OUT = os.path.join(OUT, "KC_Wing.glb")


def golden_wing():
    """One chunky toy angel wing for the hero's LEFT side, not skinned: origin = the wing root on the back, Blender +X = outward,
    +Z = up, +Y = back (glTF: +X out, +Y up, -Z back). Drawn spread in the frontal plane; the game folds and beats it by turning its
    root (AvatarKay.KayFlap). Materials KC_WingFeather / KC_WingEdge take the item's feather and edge colours in the game."""
    fe = mat("WingFeather", "fff4d8", .45); ed = mat("WingEdge", "f2b840", .3, .6)
    out = []
    # the arm of the wing: a rounded bar rising outward from the root, bending down at the wrist
    j = [V(0, 0, 0), V(.2, .03, .16), V(.42, .06, .26), V(.62, .09, .22)]
    for a, b in zip(j, j[1:]):
        out.append(tube("warm", a, b, .055, .045, ed, seg=10, bevel=0))
        out.append(ball("wj", b, .05, ed, seg=10, rings=6))
    out.append(ball("wroot", j[0], .07, ed, seg=12, rings=8))
    # coverts: a rounded shoulder pad of feathers along the arm
    for i in range(5):
        t = i / 4; p = j[0].lerp(j[2], t) if t < .8 else j[2].lerp(j[3], (t - .8) * 5)
        out.append(ball("cov", p + V(0, .015, -.08), .11 - .01 * i, fe, scale=(1.1, .35, 1.0), seg=12, rings=8))
    # primaries and secondaries: long rounded feathers fanning down and out, longest at the tip; gold tips on the outer ones
    n = 9
    for i in range(n):
        t = i / (n - 1)
        root = j[0].lerp(j[3], .06 + .94 * t) + V(0, .03 + .008 * i, -.03)
        ang = math.radians(-96 + 70 * t)           # straight down at the root, out-and-down at the tip
        L = .24 + .42 * t ** .8                    # the primaries at the tip are the longest
        d = Vector((math.cos(ang), 0, math.sin(ang)))
        rot = Q("Y", math.pi / 2 - ang)            # the feather's long axis (local z) along d
        out.append(ball("fth", root + d * (L * .5), .5, fe, scale=(.2, .05, L), seg=12, rings=8, rot=rot))
        if i >= n - 3:
            out.append(ball("ftip", root + d * (L * .84), .5, ed, scale=(.15, .056, L * .26), seg=10, rings=6, rot=rot))
        # a short covert over each feather's root, on the outer (back) face
        out.append(ball("fcov", root + d * (L * .2) + V(0, .03, 0), .5, fe, scale=(.19, .05, L * .45), seg=10, rings=6, rot=rot))
    return out


def export_wing(path=WING_OUT):
    """Builds the golden wing at the origin and writes assets/models/char/KC_Wing.glb (a plain mesh, no skin)."""
    parts = golden_wing()
    bpy.ops.object.select_all(action="DESELECT")
    for p in parts: p.select_set(True)
    bpy.context.view_layer.objects.active = parts[0]
    bpy.ops.object.join()
    o = bpy.context.view_layer.objects.active; o.name = "KC_Wing"; o.data.name = "KC_Wing"
    bpy.ops.object.select_all(action="DESELECT"); o.select_set(True)
    bpy.ops.export_scene.gltf(filepath=path, export_format="GLB", use_selection=True, export_animations=False, export_yup=True,
                              use_active_scene=True)
    print("wrote", path)
    return o


def build_race_kit(offset=(0, -3, 0)):
    arm = skeleton("KC_Rig_races"); joints(arm)
    c = base_mats()
    out = {}
    for name, parts in race_parts(c).items():
        out[name] = join(name, parts, arm)
    arm.location = Vector(offset)
    return arm, out


# ---------------------------------------------------------------- preview: every race on one class body (look only, not exported)
RACES = {   # data/races.json look, for the preview only (the game tints from races.json)
    "human": dict(skin="e0b590", hair="52331a", eyes="14181f"),
    "elf": dict(skin="f0d2b8", hair="e8dca0", eyes="2a6a4a", ears="pointy"),
    "dwarf": dict(skin="d8a585", hair="8a3c1a", eyes="1a1410", ears="dwarf", beard=True),
    "orc": dict(skin="6e9a50", hair="1a1a14", eyes="3a1408", ears="orc", tusks=True),
    "halfling": dict(skin="ecc4a0", hair="6a4220", eyes="2a2010", ears="halfling"),
    "shadowkin": dict(skin="6a5a8c", hair="e8e8f0", eyes="c08cff", glow=True, ears="demon", horns="curl"),
    "drakeling": dict(skin="a8503a", hair="2a1410", eyes="ffb000", glow=True, ears="demon", horns="dragon", tail="dragon"),
    "lumen": dict(skin="f6e6d0", hair="fff4c0", eyes="ffe680", glow=True),
    "beastkin": dict(skin="f0c8a0", hair="d8742a", eyes="c89020", ears="fox", tail="fox"),
    "fae": dict(skin="f4dcd8", hair="b8e0ff", eyes="60d0ff", glow=True, ears="fae", wings="fae"),
    "undying": dict(skin="b4bcc0", hair="d0d4d8", eyes="80ffd0", glow=True),
    "tidekin": dict(skin="8ab8c0", hair="2a6a8a", eyes="40e0e0", ears="fin"),
    "oni": dict(skin="c05a48", hair="1a1a20", eyes="ffd040", ears="demon", horns="oni", tusks=True),
}


def race_meshes(r, rid):
    names = ["Race_Ears_" + r.get("ears", "human")]
    if r.get("horns"): names.append("Race_Horns_" + r["horns"])
    if r.get("tail"): names.append("Race_Tail_" + r["tail"])
    if r.get("wings"): names.append("Race_Wings_" + r["wings"])
    if r.get("tusks"): names.append("Race_Tusks")
    if r.get("beard"): names.append("Race_Beard")
    names.append("Race_Extra_" + rid)
    return names


def race_lineup(cls="rogue", spacing=2.0, female_every_other=True):
    wipe()
    kit, parts = build_race_kit(offset=(0, 30, 0))
    kit.hide_set(True)
    for o in parts.values():
        if o: o.hide_set(True)
    ids = list(RACES)
    for i, rid in enumerate(ids):
        r = RACES[rid]
        arm = build_class(cls, offset=(i * spacing - (len(ids) - 1) * spacing / 2, 0, 0), arm_name="KC_Rig_" + rid)
        ch = _char(cls)
        meshes = [o for o in bpy.data.objects if o.parent is None and o.type == "MESH"]
        kids = [o for o in bpy.data.objects if o.type == "MESH" and o.name.startswith(ch + "_") and o.parent == arm]
        for o in kids: o.name = f"{rid}_{o.name}"
        # race parts: copies on this rig
        for n in race_meshes(r, rid):
            src = parts.get(n)
            if not src: continue
            cp = src.copy(); cp.data = src.data.copy(); _coll().objects.link(cp); cp.name = f"{rid}_{n}"
            cp.parent = arm; cp.matrix_parent_inverse = Matrix(); cp.modifiers["Armature"].object = arm; cp.hide_set(False)
            kids.append(cp)
        # tint: per-race copies of skin / hair / eyes
        sk = mat(f"{rid}_Skin", r["skin"], .7); hr = mat(f"{rid}_Hair", r["hair"], .75); ey = mat(f"{rid}_Eyes", r["eyes"], .25, emit=(2.0 if r.get("glow") else 0))
        for o in kids:
            for sl in o.material_slots:
                if sl.material and sl.material.name == "KC_Skin": sl.material = sk
                elif sl.material and sl.material.name == "KC_Hair": sl.material = hr
                elif sl.material and sl.material.name == "KC_Eyes": sl.material = ey
        for k in ("Hat", "Helmet"):
            o = bpy.data.objects.get(f"{rid}_{ch}_{k}")
            if o: o.hide_set(True)
        female = female_every_other and i % 2 == 1
        h = bpy.data.objects.get(f"{rid}_{ch}_Hair"); hf = bpy.data.objects.get(f"{rid}_{ch}_HairF")
        if h: h.hide_set(female)
        if hf: hf.hide_set(not female)
    for area in bpy.context.screen.areas:
        if area.type == "VIEW_3D":
            area.spaces[0].shading.type = "MATERIAL"
            with bpy.context.temp_override(area=area, region=next(r for r in area.regions if r.type == "WINDOW")):
                bpy.ops.view3d.view_all()


def build_all(export_=True, classes=None):
    """Builds and exports every class (KC_<Class>.glb) and the race kit (KC_RaceParts.glb), one at a time at the origin."""
    written = []
    for cl in (classes or CLASSES):
        wipe()
        arm = build_class(cl)
        if export_:
            p = os.path.join(OUT, f"KC_{_char(cl)}.glb"); export(arm, p); written.append(p)
    wipe()
    arm, _ = build_race_kit(offset=(0, 0, 0))
    if export_:
        p = os.path.join(OUT, "KC_RaceParts.glb"); export(arm, p); written.append(p)
    return written


def solo(classes, female=False, hats=True, spacing=1.7):
    """A close look at one or two classes (inspection passes)."""
    lineup(classes, spacing=spacing, hats=hats)
    for cl in classes:
        ch = _char(cl)
        h = bpy.data.objects.get(f"{ch}_Hair"); hf = bpy.data.objects.get(f"{ch}_HairF")
        helm = hats and bpy.data.objects.get(f"{ch}_Helmet") is not None
        if h: h.hide_set(female or helm)
        if hf: hf.hide_set((not female) or helm)


# ---------------------------------------------------------------- the plain base hero (2026-12-05: gear is equipped, see kc_gear.py)
def base_parts(c):
    """Plain body under the gear: linen shirt with short sleeves, shorts, bare lower legs and feet. Gear pieces sit just outside it."""
    linen = mat("Linen", "eadfc6", .85); shorts = mat("Shorts", "8a6a4e", .85)
    B = []
    for s in (1, -1):
        sd = "l" if s > 0 else "r"
        B.append(tag(tube("thigh", V(s * .165, 0, .52), V(s * .168, 0, .36), .125, .118, shorts), f"thigh_{sd}"))
        B.append(tag(tube("knee", V(s * .168, 0, .38), V(s * .168, 0, .29), .112, .108, c["skin"]), f"thigh_{sd}", f"calf_{sd}"))
        B.append(tag(tube("calf", V(s * .168, 0, .30), V(s * .17, 0, .1), .108, .09, c["skin"]), f"calf_{sd}"))
        B.append(tag(box("foot", V(s * .17, -.045, .06), (.19, .29, .12), c["skin"], bevel=.05, seg=3), f"foot_{sd}", f"ball_{sd}"))
    B += [tag(box("hips", V(0, .01, .54), (.58, .43, .24), shorts, bevel=.1, seg=3), "pelvis", "thigh_l", "thigh_r")]
    B += torso({"tunic": linen}, cloth="tunic", top=1.2, bot=.5)
    B += arms({**c, "tunic": linen}, sleeve="tunic", hand="skin", fore="skin")
    return B


def build_base(offset=None, arm_name="KC_Rig_base", name="Hero"):
    """The plain hero (KC_Base.glb): body, head, male / female hair; race parts and gear come from their own files."""
    arm = skeleton(arm_name); joints(arm)
    c = base_mats()
    join(f"{name}_Body", base_parts(c), arm)
    join(f"{name}_Head", head(c), arm)
    join(f"{name}_Hair", hair_short(c, "tuft"), arm)
    hf = join(f"{name}_HairF", hair_long(c), arm); hf.hide_set(True)
    if offset is not None: arm.location = Vector(offset)
    return arm
