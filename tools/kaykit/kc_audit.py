"""Twin Realms chibi gear + weapon audit (2026-12-05): the "self-improving" loop's eyes. Finds flaws with numbers, so each pass can fix the
worst pieces and run again until the report is clean.

Run inside Blender after kk_heroes.py, kc_gear.py and kc_weapons.py:
    exec(open(r"C:/Users/traec/Documents/GitHub/twin-realms/tools/kaykit/kc_audit.py", encoding="utf-8-sig").read())
    audit_gear("armor")          # -> list of (id, problems) worst first; poses the hero (arms down, a step) like in game
    audit_weapons()              # -> list of (name, problems)

Gear checks (on the plain base body, posed):
  poke   body surface that shows through the piece (body vertex outside a gear face it lies under, normals agreeing)
  float  gear islands that touch nothing (parts that would hang in the air)
  loose  vertices with no bone weight (they stay behind at the origin in game)
  tris   triangle count over budget
Weapon checks:
  float  islands that touch no other island
  grip   no geometry within 4 cm of the origin (the hand would close on air)
  size   longer than the type allows (weapons.json size.maxLen) or tiny
  tris   triangle count over budget
"""
import bpy, bmesh, math, random
from mathutils import Vector, Matrix
from mathutils.bvhtree import BVHTree

GEAR_TRIS = {"armor": 9000, "head": 5000, "hands": 3000, "feet": 3000, "cape": 3000}
WEAPON_TRIS = 6000
MAXLEN = {"sword": 1.15, "katana": 1.3, "rapier": 1.2, "scimitar": 1.05, "dagger": .5, "axe": .95, "mace": .95, "flail": 1.1,
          "warhammer": 1.35, "greatsword": 1.75, "greataxe": 1.6, "spear": 2.3, "halberd": 2.25, "scythe": 2.1, "colossal": 2.15,
          "colossalaxe": 2.0, "colossalhammer": 2.0}


# ---------------------------------------------------------------- helpers
def _eval_mesh(o):
    """world-space bmesh of an object after modifiers and pose."""
    dg = bpy.context.evaluated_depsgraph_get()
    bm = bmesh.new(); bm.from_object(o, dg); bm.transform(o.matrix_world)
    bm.verts.ensure_lookup_table(); bm.normal_update()
    return bm


def _islands(bm):
    """[(min, max, verts)] per linked island."""
    seen = set(); out = []
    for v in bm.verts:
        if v.index in seen: continue
        stack = [v]; seen.add(v.index); vs = []
        while stack:
            a = stack.pop(); vs.append(a)
            for e in a.link_edges:
                b = e.other_vert(a)
                if b.index not in seen: seen.add(b.index); stack.append(b)
        cs = [x.co for x in vs]
        out.append((Vector(tuple(min(c[i] for c in cs) for i in range(3))), Vector(tuple(max(c[i] for c in cs) for i in range(3))), vs))
    return out


def _floating(isl, pad=.006, anchors=()):
    """islands whose padded box meets no other island's box nor an anchor box."""
    bad = []
    boxes = [(a - Vector((pad,) * 3), b + Vector((pad,) * 3)) for a, b, _ in isl] + list(anchors)
    for i, (a, b, vs) in enumerate(isl):
        hit = False
        for j, (c, d) in enumerate(boxes):
            if j == i: continue
            if all(a[k] - pad <= d[k] and c[k] <= b[k] + pad for k in range(3)): hit = True; break
        if not hit: bad.append(((a + b) / 2, len(vs)))
    return bad


def pose_action(arm, amount=1.0):
    """bends the hero like a game pose: arms down and forward, elbows bent, one leg stepping, head turned a little."""
    bpy.context.view_layer.objects.active = arm
    pb = arm.pose.bones
    for b in pb: b.matrix_basis = Matrix.Identity(4)
    bpy.context.view_layer.update()

    def turn(name, axis, deg):
        b = pb.get(name)
        if not b: return
        head = b.head.copy()
        R = Matrix.Translation(head) @ Matrix.Rotation(math.radians(deg * amount), 4, axis) @ Matrix.Translation(-head)
        b.matrix = R @ b.matrix
        bpy.context.view_layer.update()
    for s, sd in ((1, "l"), (-1, "r")):
        turn(f"upperarm_{sd}", "Y", s * 62)           # T-pose -> arms down
        turn(f"upperarm_{sd}", "X", -20)              # a bit forward
        turn(f"lowerarm_{sd}", "X", -40)              # elbow bend
    turn("thigh_l", "X", -35); turn("calf_l", "X", 45)
    turn("thigh_r", "X", 20); turn("calf_r", "X", 20)
    turn("spine_03", "Z", 12); turn("Head", "Z", -15)


def rest(arm):
    for b in arm.pose.bones: b.matrix_basis = Matrix.Identity(4)
    bpy.context.view_layer.update()


# ---------------------------------------------------------------- gear
def _skip_mask(o, words=("hand_", "index", "middle", "ring_", "pinky", "thumb")):
    """vertex indices mostly weighted to hand bones (hands stick out of cuffs on purpose)."""
    names = {g.index: g.name for g in o.vertex_groups}; out = set()
    for v in o.data.vertices:
        w = sum(x.weight for x in v.groups if any(names[x.group].startswith(k) for k in words))
        if w > .5: out.add(v.index)
    return out


def _occluder(*objs):
    """one BVH of the posed body parts (what hides what)."""
    bm = bmesh.new()
    for o in objs:
        b = _eval_mesh(o); me = bpy.data.meshes.new("_occ"); b.to_mesh(me); b.free(); bm.from_mesh(me); bpy.data.meshes.remove(me)
    t = BVHTree.FromBMesh(bm); bm.free(); return t


def _poke(body_bm, gear_bm, gap=.004, reach=.05, skip=(), occl=None):
    """body vertices that show through the gear: each lies within reach of a gear face, on its outer side, with the body facing the same way,
    and nothing of the body itself (occl: BVH of body + head) covers it."""
    tree = BVHTree.FromBMesh(gear_bm); out = []
    for v in body_bm.verts:
        if v.index in skip: continue
        hit = tree.find_nearest(v.co, reach)
        if hit[0] is None: continue
        loc, n, idx, d = hit
        dv = v.co - loc
        if dv.dot(n) > gap and v.normal.dot(n) > .7:
            # still covered if the way out along the body normal goes through gear from the inside (a back face): gear parts overlap
            h = tree.ray_cast(v.co + v.normal * .001, v.normal, .25)
            if h[0] is not None and h[1].dot(v.normal) > 0: continue
            # the gear must lie straight under the point (not just an edge nearby: bare skin past a cuff is meant to show)
            s = v.co + v.normal * .03
            h = tree.ray_cast(s, -v.normal, .1)
            if h[0] is None or h[1].dot(v.normal) <= 0 or h[3] < .03 + gap: continue
            if occl is not None and occl.ray_cast(v.co + v.normal * .004, v.normal, .3)[0] is not None: continue   # inside the body (backs of eyes)
            out.append(v.co.copy())
    return out


def check_piece(slot, pid, fn, seed, posed=True, keep=False):
    """builds one piece on the base body and measures it. -> (problems dict, armature)"""
    wipe(); arm = skeleton("A_" + pid); c = base_mats(); joints(arm)
    body = join(pid + "_Body", base_parts(c), arm); hd = join(pid + "_Head", head(c), arm)
    g = build_piece(arm, pid, fn, seed)
    probs = {}
    # unweighted
    loose = sum(1 for v in g.data.vertices if sum(x.weight for x in v.groups) < .5)
    if loose: probs["loose"] = loose
    tris = sum(len(p.vertices) - 2 for p in g.data.polygons)
    if tris > GEAR_TRIS.get(slot, 6000): probs["tris"] = tris
    skip = _skip_mask(body) if slot != "hands" else set()
    for state in (("rest", "posed") if posed else ("rest",)):
        if state == "posed": pose_action(arm)
        gb = _eval_mesh(g); bb = _eval_mesh(body); oc = _occluder(body, hd)
        pk = _poke(bb, gb, skip=skip, occl=oc)
        if slot == "head":
            hb = _eval_mesh(hd); pk += _poke(hb, gb, occl=oc); hb.free()
        if len(pk) > 3:
            zs = sorted(p.z for p in pk)
            probs["poke_" + state] = (len(pk), round(zs[len(zs) // 2], 2), round(sum(abs(p.x) for p in pk) / len(pk), 2))
        if state == "rest":
            hb = _eval_mesh(hd)
            anchors = [(a, b) for a, b, _ in _islands(bb) + _islands(hb)]; hb.free()
            fl = _floating(_islands(gb), anchors=anchors)
            if fl: probs["float"] = [(tuple(round(x, 2) for x in c_), n) for c_, n in fl[:4]]
        gb.free(); bb.free()
    if not keep: rest(arm)
    return probs, arm


def audit_gear(slot=None, posed=True, only=None):
    """every piece of a slot (or all) -> [(id, problems)] for the ones with problems, worst first."""
    res = []
    for sl, fid, pid, fn, seed, hide in pieces(slot):
        if only and fid not in only: continue
        p, _ = check_piece(sl, pid, fn, seed, posed)
        if p: res.append((pid, p))
    def score(x):
        s = 0
        for k, v in x[1].items():
            s += v[0] if k.startswith("poke") else (50 * len(v) if k == "float" else (100 if k == "loose" else 10))
        return s
    res.sort(key=score, reverse=True)
    wipe()
    return res


def show_piece(slot, fid, i=0, posed=True):
    """one piece on the base body, posed, poke points marked with red dots (to look at)."""
    for sl, f, pid, fn, seed, hide in pieces(slot):
        if f == fid and pid.endswith(f"_{i:02d}"):
            p, arm = check_piece(sl, pid, fn, seed, posed, keep=True)
            g = bpy.data.objects["Gear_" + pid]; red = mat("AuditRed", "ff0000", .5, 0, 2); gb = _eval_mesh(g)
            oc = _occluder(bpy.data.objects[pid + "_Body"], bpy.data.objects[pid + "_Head"])
            for part in (pid + "_Body", pid + "_Head"):
                body = bpy.data.objects[part]; bb = _eval_mesh(body)
                for co in _poke(bb, gb, skip=_skip_mask(body) if slot != "hands" else set(), occl=oc)[:300]:
                    ball("pk", co, .012, red)
                bb.free()
            gb.free()
            return p


def gallery_posed(slot, amount=1.0, only=None):
    """kc_gear.gallery with every hero in the action pose (to look at how pieces bend). only = family ids."""
    if only:
        global CATALOGUE
        keep = CATALOGUE; CATALOGUE = {slot: [f for f in keep[slot] if f[0] in only]}
        try: gallery(slot)
        finally: CATALOGUE = keep
    else: gallery(slot)
    for o in list(bpy.data.objects):
        if o.type == "ARMATURE" and o.name.startswith("R_"): pose_action(o, amount)


# ---------------------------------------------------------------- weapons
def check_weapon(name, t, fn, seed, el):
    ob = make(name, fn, seed, el)
    bm = bmesh.new(); bm.from_mesh(ob.data); bm.verts.ensure_lookup_table()
    probs = {}
    isl = _islands(bm); fl = _floating(isl)
    if fl: probs["float"] = [(tuple(round(x, 2) for x in c), n) for c, n in fl[:4]]
    near = min((v.co.length for v in bm.verts), default=9)
    tree = BVHTree.FromBMesh(bm)
    hit = tree.find_nearest(Vector((0, 0, 0)), .06)
    if hit[0] is None: probs["grip"] = round(near, 3)
    zs = [v.co.z for v in bm.verts]; top = max(zs); ext = max(max(abs(v.co.x), abs(v.co.y)) for v in bm.verts)
    lim = MAXLEN.get(globals().get("game_type", lambda k: k)(t))
    if lim and top > lim: probs["size"] = ("long", round(top, 2), lim)
    if top < .1 and ext < .1: probs["size"] = ("tiny", round(top, 2))
    tris = sum(len(f.verts) - 2 for f in bm.faces)
    if tris > WEAPON_TRIS: probs["tris"] = tris
    bm.free(); bpy.data.objects.remove(ob, do_unlink=True)
    return probs


def audit_weapons(types=None):
    _scene(); res = []
    for name, t, fn, seed, el in variants(types):
        p = check_weapon(name, t, fn, seed, el)
        if p: res.append((name, p))
    return res
