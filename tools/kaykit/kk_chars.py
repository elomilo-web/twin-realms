"""KayKit Adventurers characters on the game's own skeleton (Twin Realms, "KayKit, made darker").

Run inside Blender:
    exec(open(r"C:/Users/traec/Documents/GitHub/twin-realms/tools/kaykit/kk_chars.py", encoding="utf-8-sig").read()); build_all()

The game's animations (clips.res, TR_TwoHand) are rotation-only on the UE-style skeleton of TR_Male_Body.glb (pelvis keeps a
position track, scaled by pelvis height). So each KayKit character is re-bound to a copy of that skeleton whose bones keep their
directions and rolls (so every clip still applies) but whose joints are moved onto the KayKit joints (chibi proportions). The
KayKit meshes' weights are renamed to the game's bones. Textures are the darkened atlases from tools/kaykit (kaykit_char/*.png).
Output: assets/models/char/KK_<Name>.glb (no animations).
"""
import bpy, os
from mathutils import Vector

REPO = r"C:\Users\traec\Documents\GitHub\twin-realms"
SRC = os.path.join(REPO, "assets", "models", "kaykit_char")
BODY = os.path.join(REPO, "assets", "models", "char", "TR_Male_Body.glb")
OUT = os.path.join(REPO, "assets", "models", "char")
NAMES = ["Knight", "Barbarian", "Mage", "Ranger", "Rogue", "Rogue_Hooded"]
TEX = {"Knight": "knight", "Barbarian": "barbarian", "Mage": "mage", "Ranger": "ranger", "Rogue": "rogue", "Rogue_Hooded": "rogue"}

# KayKit vertex group -> game bone
VG = {"root": "pelvis", "hips": "pelvis", "spine": "spine_02", "chest": "spine_03", "head": "Head"}
for s in "lr":
    VG.update({f"upperarm.{s}": f"upperarm_{s}", f"lowerarm.{s}": f"lowerarm_{s}", f"wrist.{s}": f"hand_{s}", f"hand.{s}": f"hand_{s}",
               f"handslot.{s}": f"hand_{s}", f"upperleg.{s}": f"thigh_{s}", f"lowerleg.{s}": f"calf_{s}", f"foot.{s}": f"foot_{s}", f"toes.{s}": f"ball_{s}"})


def _import(p):
    before = set(bpy.data.objects); bpy.ops.import_scene.gltf(filepath=p)
    return [o for o in bpy.data.objects if o not in before]


def _targets(kk):
    """game bone -> new head position, from the KayKit joints."""
    H = {b.name: kk.matrix_world @ b.head_local for b in kk.data.bones}
    T = {b.name: kk.matrix_world @ b.tail_local for b in kk.data.bones}
    legz = (H["upperleg.l"].z + H["upperleg.r"].z) / 2
    t = {"pelvis": Vector((0, H["hips"].y, legz)), "spine_01": H["spine"], "spine_02": (H["spine"] + H["chest"]) / 2, "spine_03": H["chest"],
         "Head": H["head"], "neck_01": H["head"] - Vector((0, 0, 0.06))}
    for s in "lr":
        sg = 1 if s == "l" else -1
        t.update({f"clavicle_{s}": Vector((sg * 0.04, H[f"upperarm.{s}"].y, H[f"upperarm.{s}"].z)), f"upperarm_{s}": H[f"upperarm.{s}"],
                  f"lowerarm_{s}": H[f"lowerarm.{s}"], f"hand_{s}": H[f"wrist.{s}"], f"thigh_{s}": H[f"upperleg.{s}"], f"calf_{s}": H[f"lowerleg.{s}"],
                  f"foot_{s}": H[f"foot.{s}"], f"ball_{s}": H[f"toes.{s}"], f"ball_leaf_{s}": T[f"toes.{s}"]})
    hand = {s: (T[f"hand.{s}"] - H[f"wrist.{s}"]).length for s in "lr"}
    return t, hand


def _refit(tr, targets, handlen):
    bpy.context.view_layer.objects.active = tr
    for o in bpy.context.view_layer.objects: o.select_set(o == tr)
    bpy.ops.object.mode_set(mode="EDIT")
    eb = tr.data.edit_bones
    old = {b.name: (b.head.copy(), b.tail.copy(), b.roll) for b in eb}
    oldhand = {s: (old[f"hand_{s}"][1] - old[f"hand_{s}"][0]).length for s in "lr"}
    new = {}
    def child_main(n):
        for c in eb[n].children:
            if c.name in targets: return c.name
        return None
    order = []; stack = [b for b in eb if b.parent is None]
    while stack:
        b = stack.pop(0); order.append(b.name); stack += list(b.children)
    for n in order:
        b = eb[n]; h0, t0, r0 = old[n]; d = (t0 - h0); L0 = d.length; d = d.normalized()
        side = n[-1] if n[-2:] in ("_l", "_r") else None
        f = handlen[side] / max(oldhand[side], 1e-4) if side and any(n.startswith(k) for k in ("index", "middle", "ring", "pinky", "thumb")) else 1.0
        if n in targets: h = targets[n].copy()
        elif b.parent is not None: p = b.parent.name; h = new[p] + (h0 - old[p][0]) * f
        else: h = h0
        c = child_main(n)
        if n.startswith("hand_"): L = handlen[side]
        elif c and n not in ("spine_03",): L = max((targets[c] - h).length, 0.02)
        else: L = L0 * f
        new[n] = h; b.head = h; b.tail = h + d * L; b.roll = r0
    bpy.ops.object.mode_set(mode="OBJECT")


def _rebind(mesh, tr):
    groups = {vg.index: vg.name for vg in mesh.vertex_groups}
    acc = {}
    for v in mesh.data.vertices:
        for g in v.groups:
            to = VG.get(groups[g.group])
            if to and g.weight > 0: acc.setdefault(to, {}).setdefault(v.index, 0.0); acc[to][v.index] += g.weight
    for vg in list(mesh.vertex_groups): mesh.vertex_groups.remove(vg)
    for name, ws in acc.items():
        vg = mesh.vertex_groups.new(name=name)
        for i, w in ws.items(): vg.add([i], min(w, 1.0), "REPLACE")
    mw = mesh.matrix_world.copy(); mesh.parent = tr; mesh.matrix_world = mw
    for m in mesh.modifiers:
        if m.type == "ARMATURE": m.object = tr


def _retexture(meshes, key):
    png = os.path.join(SRC, key + "_texture.png")
    img = bpy.data.images.load(png, check_existing=True); img.name = key + "_texture"
    for o in meshes:
        for slot in o.material_slots:
            if slot.material and slot.material.use_nodes:
                for n in slot.material.node_tree.nodes:
                    if n.type == "TEX_IMAGE": n.image = img; n.interpolation = "Closest"


def build(name):
    sc = bpy.data.scenes.get("KK_Char") or bpy.data.scenes.new("KK_Char"); bpy.context.window.scene = sc
    for o in list(sc.objects): bpy.data.objects.remove(o, do_unlink=True)
    tr_objs = _import(BODY); tr = next(o for o in tr_objs if o.type == "ARMATURE")
    for o in tr_objs:
        if o.type != "ARMATURE": bpy.data.objects.remove(o, do_unlink=True)
    kk_objs = _import(os.path.join(SRC, name + ".glb")); kk = next(o for o in kk_objs if o.type == "ARMATURE")
    meshes = [o for o in kk_objs if o.type == "MESH"]
    bpy.context.view_layer.update()
    targets, handlen = _targets(kk)
    _refit(tr, targets, handlen)
    for m in meshes: _rebind(m, tr)
    _retexture(meshes, TEX[name])
    bpy.data.objects.remove(kk, do_unlink=True)
    for o in bpy.context.view_layer.objects: o.select_set(o == tr or o in meshes)
    bpy.context.view_layer.objects.active = tr
    path = os.path.join(OUT, "KK_" + name + ".glb")
    bpy.ops.export_scene.gltf(filepath=path, export_format="GLB", use_selection=True, export_animations=False, export_skins=True,
                              export_yup=True, export_image_format="AUTO", use_active_scene=True)
    print("wrote", path)
    return tr, meshes


def build_all():
    for n in NAMES: build(n)
