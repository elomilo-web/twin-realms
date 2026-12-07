"""A VRoid / VRM character on the game's own skeleton (Twin Realms anime heroes).

Run without a window:
    blender --background --factory-startup --python tools/vrm/vrm_hero.py -- <file.vrm> <Name>

Same idea as tools/kaykit/kk_chars.py: the game's clips are rotation-only on the UE-style skeleton of TR_Male_Body.glb, so the VRM
meshes are re-bound to a copy of that skeleton whose bones keep their directions and rolls (every clip still applies) but whose
joints are moved onto the VRM joints. The VRM's secondary bones (J_Sec_*: hair, bust, skirt) are copied over as extra bones, so the
game can swing them (AvatarVrm.cs, SpringBoneSimulator3D). Face expressions stay as blend shapes on VR_Head.
Materials are rebuilt as plain lit materials with the base colour texture (MToon is not kept; the game's own look shades them).
Output: assets/models/char/VR_<Name>.glb (no animations). Meshes: VR_Body, VR_Head (the face), VR_Locks (the hair).
"""
import bpy, os, sys, shutil, tempfile
from mathutils import Vector

REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
BODY = os.path.join(REPO, "assets", "models", "char", "TR_Male_Body.glb")
OUT = os.path.join(REPO, "assets", "models", "char")

# VRM (VRoid) bone -> game bone
VG = {"J_Bip_C_Hips": "pelvis", "J_Bip_C_Spine": "spine_01", "J_Bip_C_Chest": "spine_02", "J_Bip_C_UpperChest": "spine_03",
      "J_Bip_C_Neck": "neck_01", "J_Bip_C_Head": "Head"}
EXTRA = {"J_Adj_L_FaceEye": "Head", "J_Adj_R_FaceEye": "Head", "Root": "root"}   # weights only (no joint to move)
for S, s in (("L", "l"), ("R", "r")):
    VG.update({f"J_Bip_{S}_Shoulder": f"clavicle_{s}", f"J_Bip_{S}_UpperArm": f"upperarm_{s}", f"J_Bip_{S}_LowerArm": f"lowerarm_{s}",
               f"J_Bip_{S}_Hand": f"hand_{s}", f"J_Bip_{S}_UpperLeg": f"thigh_{s}", f"J_Bip_{S}_LowerLeg": f"calf_{s}",
               f"J_Bip_{S}_Foot": f"foot_{s}", f"J_Bip_{S}_ToeBase": f"ball_{s}"})
    for vf, gf in (("Index", "index"), ("Middle", "middle"), ("Ring", "ring"), ("Little", "pinky"), ("Thumb", "thumb")):
        for i in (1, 2, 3): VG[f"J_Bip_{S}_{vf}{i}"] = f"{gf}_0{i}_{s}"
SKIP_IMG = ("normal", "nml", "emission", "shade", "rim", "matcap", "outline")


def _import(p):
    before = set(bpy.data.objects); bpy.ops.import_scene.gltf(filepath=p)
    return [o for o in bpy.data.objects if o not in before]


def _targets(va):
    """game bone -> new head position, from the VRM joints."""
    H = {b.name: va.matrix_world @ b.head_local for b in va.data.bones}
    t = {g: H[v].copy() for v, g in VG.items() if v in H}
    for s in "lr":
        toe = t[f"ball_{s}"]; t[f"ball_leaf_{s}"] = Vector((toe.x, toe.y - 0.07, max(toe.z - 0.03, 0.005)))
        for f in ("index", "middle", "ring", "pinky", "thumb"):
            a, b = t[f"{f}_02_{s}"], t[f"{f}_03_{s}"]; t[f"{f}_04_leaf_{s}"] = b + (b - a).normalized() * 0.02
    return t


def _refit(tr, targets, k):
    """Moves the game skeleton's joints onto the targets; directions and rolls stay. k = size ratio for bones with no target."""
    bpy.context.view_layer.objects.active = tr
    for o in bpy.context.view_layer.objects: o.select_set(o == tr)
    bpy.ops.object.mode_set(mode="EDIT")
    eb = tr.data.edit_bones
    old = {b.name: (b.head.copy(), b.tail.copy(), b.roll) for b in eb}
    new = {}
    order = []; stack = [b for b in eb if b.parent is None]
    while stack:
        b = stack.pop(0); order.append(b.name); stack += list(b.children)
    for n in order:
        b = eb[n]; h0, t0, r0 = old[n]; d = t0 - h0; L0 = d.length; d = d.normalized()
        if n in targets: h = targets[n].copy()
        elif b.parent is not None: p = b.parent.name; h = new[p] + (h0 - old[p][0]) * k
        else: h = h0
        c = next((c.name for c in b.children if c.name in targets), None)
        if n.startswith("hand_"): c = f"middle_01_{n[-1]}"
        L = max((targets[c] - h).length, 0.01) if c and n not in ("pelvis", "spine_03") else max(L0 * k, 0.01)
        new[n] = h; b.head = h; b.tail = h + d * L; b.roll = r0
    bpy.ops.object.mode_set(mode="OBJECT")


def _secondary(tr, va):
    """Copies the J_Sec_* chains (hair, bust, skirt) into the game skeleton, under the matching game bones."""
    sec = [b for b in va.data.bones if b.name.startswith("J_Sec")]
    data = []
    for b in sec:
        h = va.matrix_world @ b.head_local
        if len(b.children) >= 1: t = va.matrix_world @ b.children[0].head_local
        else: t = h + (h - va.matrix_world @ b.parent.head_local).normalized() * 0.03
        if (t - h).length < 0.004: t = h + Vector((0, 0, -0.02))
        par = b.parent.name; par = par if par.startswith("J_Sec") else VG.get(par, EXTRA.get(par, "pelvis"))
        data.append((b.name, h, t, par))
    bpy.context.view_layer.objects.active = tr
    bpy.ops.object.mode_set(mode="EDIT")
    eb = tr.data.edit_bones
    for n, h, t, par in data:
        nb = eb.new(n); nb.head = h; nb.tail = t; nb.roll = 0
    for n, h, t, par in data: eb[n].parent = eb[par]; eb[n].use_connect = False
    bpy.ops.object.mode_set(mode="OBJECT")
    return len(data)


def _rebind(mesh, tr):
    groups = {vg.index: vg.name for vg in mesh.vertex_groups}
    acc = {}
    for v in mesh.data.vertices:
        for g in v.groups:
            n = groups[g.group]; to = VG.get(n) or EXTRA.get(n) or (n if n.startswith("J_Sec") else None)
            if to and g.weight > 0: acc.setdefault(to, {}).setdefault(v.index, 0.0); acc[to][v.index] += g.weight
    for vg in list(mesh.vertex_groups): mesh.vertex_groups.remove(vg)
    for name, ws in acc.items():
        vg = mesh.vertex_groups.new(name=name)
        for i, w in ws.items(): vg.add([i], min(w, 1.0), "REPLACE")
    mw = mesh.matrix_world.copy(); mesh.parent = tr; mesh.matrix_world = mw
    for m in mesh.modifiers:
        if m.type == "ARMATURE": m.object = tr
    unw = sum(1 for v in mesh.data.vertices if not v.groups)
    if unw: print("  !", mesh.name, "vertices with no weight:", unw)


def _materials(meshes):
    """Plain lit materials: base colour texture (+ its alpha), fully rough. Names and double-sidedness are kept."""
    seen = set()
    for o in meshes:
        for slot in o.material_slots:
            m = slot.material
            if not m or m.name in seen or not m.use_nodes: continue
            seen.add(m.name)
            imgs = [n.image for n in m.node_tree.nodes if n.type == "TEX_IMAGE" and n.image]
            base = next((i for i in imgs if not any(k in i.name.lower() for k in SKIP_IMG)), imgs[0] if imgs else None)
            cut = m.blend_method != "OPAQUE"
            nt = m.node_tree; nt.nodes.clear()
            out = nt.nodes.new("ShaderNodeOutputMaterial"); bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
            bsdf.inputs["Roughness"].default_value = 1.0
            if "Specular IOR Level" in bsdf.inputs: bsdf.inputs["Specular IOR Level"].default_value = 0.0
            nt.links.new(bsdf.outputs[0], out.inputs[0])
            if base:
                tex = nt.nodes.new("ShaderNodeTexImage"); tex.image = base
                nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
                if cut: nt.links.new(tex.outputs["Alpha"], bsdf.inputs["Alpha"])
            print("  material", m.name, "->", base.name if base else None, "alpha" if cut else "opaque")


def _split_wear(meshes):
    """The body mesh by material: the skin stays VR_Body, the hair base becomes VR_Back_Locks, every clothing material becomes its
    own VR_Wear_<Part> (Tops, Shoes, ...), so an outfit can hide what the character wears (AvatarVrm.cs). Fully see-through
    clothing layers are dropped."""
    import re
    body = next((o for o in meshes if o.name == "VR_Body"), None)
    if body is None or len(body.material_slots) < 2: return meshes
    before = set(bpy.data.objects)
    for o in bpy.data.objects: o.select_set(o == body)
    bpy.context.view_layer.objects.active = body
    bpy.ops.object.mode_set(mode="EDIT"); bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.mesh.separate(type="MATERIAL"); bpy.ops.object.mode_set(mode="OBJECT")
    parts = [body] + [o for o in bpy.data.objects if o not in before]
    out = [o for o in meshes if o is not body]; used = {}
    for o in parts:
        idx = {p.material_index for p in o.data.polygons}; mat = o.material_slots[min(idx)].material if idx else None
        # only the used material stays in the slots
        for i in reversed(range(len(o.material_slots))):
            if i not in idx: o.active_material_index = i; bpy.context.view_layer.objects.active = o; bpy.ops.object.material_slot_remove()
        mn = mat.name if mat else ""
        img = next((n.image for n in mat.node_tree.nodes if n.type == "TEX_IMAGE" and n.image), None) if mat else None
        if "CLOTH" in mn and img is not None:
            px = img.pixels[3::4]; step = max(1, len(px) // 4000)
            if max(px[::step]) < 0.05: bpy.data.objects.remove(o, do_unlink=True); continue   # an empty layer
        if "SKIN" in mn: nm = "VR_Body"
        elif "HAIR" in mn: nm = "VR_Back_Locks"
        else:
            m = re.match(r"N\d+_\d+_\d+_([A-Za-z]+)", mn); part = m.group(1) if m else "Cloth"
            used[part] = used.get(part, 0) + 1; nm = "VR_Wear%s_%s" % ("" if used[part] == 1 else used[part], part)
        o.name = nm; o.data.name = nm; out.append(o)
    return out


def build(vrm, name):
    for o in list(bpy.data.objects): bpy.data.objects.remove(o, do_unlink=True)
    tr_objs = _import(BODY); tr = next(o for o in tr_objs if o.type == "ARMATURE")
    for o in tr_objs:
        if o.type != "ARMATURE": bpy.data.objects.remove(o, do_unlink=True)
    tmp = os.path.join(tempfile.mkdtemp(prefix="vrm_hero_"), name + ".glb"); shutil.copyfile(vrm, tmp)   # a .vrm is a .glb
    v_objs = _import(tmp); va = next(o for o in v_objs if o.type == "ARMATURE")
    meshes = [o for o in v_objs if o.type == "MESH" and o.vertex_groups and len(o.data.polygons) > 0]
    bpy.context.view_layer.update()
    H = lambda a, n: (a.matrix_world @ a.data.bones[n].head_local)
    k = H(va, "J_Bip_C_Head").z / H(tr, "Head").z
    _refit(tr, _targets(va), k)
    nsec = _secondary(tr, va)
    for m in meshes: _rebind(m, tr)
    _materials(meshes)
    # the game reads parts by the name after the last "_": Body and Head give the height, Locks is the hair
    for o in meshes:
        low = o.name.lower(); part = "Head" if "face" in low else "Locks" if "hair" in low else "Body"
        o.name = "VR_" + part; o.data.name = "VR_" + part
    meshes = _split_wear(meshes)
    for o in v_objs:
        try:
            if o not in meshes: bpy.data.objects.remove(o, do_unlink=True)
        except ReferenceError: pass
    bpy.context.view_layer.update()
    for o in bpy.data.objects: o.select_set(o == tr or o in meshes)
    bpy.context.view_layer.objects.active = tr
    path = os.path.join(OUT, "VR_" + name + ".glb")
    bpy.ops.export_scene.gltf(filepath=path, export_format="GLB", use_selection=True, export_animations=False, export_skins=True,
                              export_morph=True, export_yup=True, export_image_format="AUTO", use_active_scene=True)
    top = max((o.matrix_world @ Vector(c)).z for o in meshes for c in o.bound_box)
    print("wrote", path, "| meshes", [(o.name, len(o.data.vertices)) for o in meshes], "| bones", len(tr.data.bones), "| secondary", nsec,
          "| top %.3f m" % top, "| size ratio %.3f" % k)


if __name__ == "__main__":
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    if len(args) >= 2: build(args[0], args[1])
    else: print("usage: blender --background --factory-startup --python tools/vrm/vrm_hero.py -- <file.vrm> <Name>")
