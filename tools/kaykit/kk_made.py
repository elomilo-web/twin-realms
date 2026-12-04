"""New models in KayKit style for pieces the KayKit packs lack (Twin Realms, "KayKit, made darker").

Run inside Blender (MCP bridge or Text editor):
    exec(open(r"C:/Users/traec/Documents/GitHub/twin-realms/tools/kaykit/kk_made.py").read()); build_all()
    or build("anvil") for one model.
Every model is chunky bevelled boxes/cylinders, each face coloured from one cell of the (darkened) KayKit dungeon palette atlas with
the pack's top-light/bottom-dark gradient, so the dark grade and the realm tints work as for the packs. Exported as glTF to
assets/models/env/kk_made/<name>.gltf (front = Godot +Z = Blender -Y, origin on the ground). Works in a scene of its own (KK_Made).
"""
import bpy, bmesh, math, os
from mathutils import Vector, Matrix

REPO = r"C:\Users\traec\Documents\GitHub\twin-realms"
OUT = os.path.join(REPO, "assets", "models", "env", "kk_made")
ATLAS = os.path.join(REPO, "assets", "models", "env", "kk_dungeon", "dungeon_texture.png")

# palette cells of dungeon_texture.png: (column 0..7, row 0..3)
C = dict(stone=(0, 0), steel=(1, 0), clay=(2, 0), iron=(3, 0), wood=(4, 0), grey=(5, 0), fire=(6, 0), dark=(7, 0),
         white=(0, 1), tan=(1, 1), slate=(2, 1), purple=(3, 1), teal=(5, 1), lime=(6, 1),
         green=(1, 2), red=(3, 2), orange=(4, 2), gold=(5, 2), blue=(6, 2),
         cream=(0, 3), straw=(1, 3), navy=(2, 3))

_parts = []


def scene():
    sc = bpy.data.scenes.get("KK_Made") or bpy.data.scenes.new("KK_Made")
    bpy.context.window.scene = sc
    for o in list(sc.objects): bpy.data.objects.remove(o, do_unlink=True)
    for me in list(bpy.data.meshes):
        if me.users == 0: bpy.data.meshes.remove(me)
    return sc


def mat_atlas():
    m = bpy.data.materials.get("kk_made")
    if m: return m
    m = bpy.data.materials.new("kk_made"); m.use_nodes = True
    nt = m.node_tree; b = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    t = nt.nodes.new("ShaderNodeTexImage"); t.image = bpy.data.images.load(ATLAS, check_existing=True); t.interpolation = "Closest"
    nt.links.new(t.outputs[0], b.inputs["Base Color"]); b.inputs["Roughness"].default_value = 0.85
    return m


def mat_glass():
    m = bpy.data.materials.get("MI_WindowGlass")   # env.json: glows at night (World.WindowMat)
    if m: return m
    m = bpy.data.materials.new("MI_WindowGlass"); m.use_nodes = True
    b = next(n for n in m.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    b.inputs["Base Color"].default_value = (0.25, 0.2, 0.12, 1); b.inputs["Roughness"].default_value = 0.3
    return m


GLOW = dict(fire=(1.0, 0.45, 0.12), cyan=(0.3, 0.85, 1.0), violet=(0.65, 0.35, 1.0), gold=(1.0, 0.8, 0.3), green=(0.5, 1.0, 0.45))


def mat_glow(k):
    """an emissive material (cell "glow_<k>"): fire, crystals, portal and rune light."""
    m = bpy.data.materials.get("kk_glow_" + k)
    if m: return m
    m = bpy.data.materials.new("kk_glow_" + k); m.use_nodes = True
    b = next(n for n in m.node_tree.nodes if n.type == "BSDF_PRINCIPLED"); c = GLOW[k] + (1,)
    b.inputs["Base Color"].default_value = c; b.inputs["Emission Color"].default_value = c; b.inputs["Emission Strength"].default_value = 2.5
    return m


def _obj(bm, name, cell, bevel, seg=2):
    me = bpy.data.meshes.new(name); bm.to_mesh(me); bm.free()
    o = bpy.data.objects.new(name, me); bpy.context.scene.collection.objects.link(o)
    o["cell"] = cell if isinstance(cell, str) else "glass"
    if bevel > 0:
        md = o.modifiers.new("bev", "BEVEL"); md.width = bevel; md.segments = seg; md.limit_method = "ANGLE"; md.harden_normals = False
    _parts.append(o); return o


def box(size, loc=(0, 0, 0), cell="wood", bevel=0.04, rot=(0, 0, 0), name="box"):
    """size x, y, z; loc = centre of the bottom face."""
    bm = bmesh.new(); bmesh.ops.create_cube(bm, size=1)
    bmesh.ops.scale(bm, vec=Vector(size), verts=bm.verts)
    bmesh.ops.translate(bm, vec=Vector((0, 0, size[2] / 2)), verts=bm.verts)
    o = _obj(bm, name, cell, min(bevel, min(size) * 0.45)); o.location = loc; o.rotation_euler = rot; return o


def cyl(r, h, loc=(0, 0, 0), cell="wood", n=10, bevel=0.03, rot=(0, 0, 0), r2=None, name="cyl"):
    """vertical cylinder (or cone with r2) standing on loc."""
    bm = bmesh.new()
    bmesh.ops.create_cone(bm, cap_ends=True, segments=n, radius1=r, radius2=r if r2 is None else r2, depth=h)
    bmesh.ops.translate(bm, vec=Vector((0, 0, h / 2)), verts=bm.verts)
    o = _obj(bm, name, cell, min(bevel, r * 0.4, h * 0.4)); o.location = loc; o.rotation_euler = rot; return o


def ball(r, loc=(0, 0, 0), cell="red", sub=1, scale=(1, 1, 1), name="ball"):
    bm = bmesh.new(); bmesh.ops.create_icosphere(bm, subdivisions=sub, radius=r)
    o = _obj(bm, name, cell, 0); o.location = loc; o.scale = scale; return o


def prism(w, d, h, loc=(0, 0, 0), cell="slate", bevel=0.05, name="roof", thick=None):
    """gable roof: ridge along X, width w (x), depth d (y), height h; solid wedge."""
    bm = bmesh.new()
    pts = [(-w / 2, -d / 2, 0), (w / 2, -d / 2, 0), (w / 2, d / 2, 0), (-w / 2, d / 2, 0), (-w / 2, 0, h), (w / 2, 0, h)]
    v = [bm.verts.new(p) for p in pts]
    for f in ((0, 1, 5, 4), (2, 3, 4, 5), (0, 4, 3), (1, 2, 5), (0, 3, 2, 1)): bm.faces.new([v[i] for i in f])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    o = _obj(bm, name, cell, bevel); o.location = loc; return o


def roof(w, d, h, loc, cell="slate", t=0.22, over=0.35):
    """two sloped slabs over a gable: a KayKit-style roof with thick eaves."""
    ang = math.atan2(h, d / 2); L = math.hypot(h, d / 2) + over
    for s in (-1, 1):   # s=-1 front slope (rises toward +y), s=1 back slope; loc of box = centre of its bottom face, on the gable surface
        o = box((w + 2 * over, L, t), (loc[0], loc[1] + s * (d / 4 + over * math.cos(ang) / 2), loc[2] + h / 2 - over * math.sin(ang) / 2), cell, 0.06,
                (-s * ang, 0, 0), name="roofslab")
    box((w + 2 * over + 0.1, 0.3, 0.25), (loc[0], loc[1], loc[2] + h - 0.08), "dark", 0.05, name="ridge")


def _bake(o):
    """applies modifiers and transforms, writes atlas UVs (cell + vertical gradient), returns a plain mesh object."""
    dg = bpy.context.evaluated_depsgraph_get()
    me = bpy.data.meshes.new_from_object(o.evaluated_get(dg)); me.transform(o.matrix_world)
    cell = o["cell"]
    if not me.uv_layers: me.uv_layers.new(name="UVMap")
    uv = me.uv_layers[0].data
    zs = [v.co.z for v in me.vertices]; z0, z1 = min(zs), max(zs); dz = max(z1 - z0, 1e-4)
    if cell != "glass" and not cell.startswith("glow_"):
        c, r = C[cell]
        for poly in me.polygons:
            for li in poly.loop_indices:
                t = (me.vertices[me.loops[li].vertex_index].co.z - z0) / dz
                vg = (r + 0.12 + 0.62 * (1 - t)) / 4          # glTF v (top-down) inside the cell: top light, bottom dark
                uv[li].uv = ((c + 0.35) / 8, 1 - vg)
    me.materials.clear(); me.materials.append(mat_glass() if cell == "glass" else mat_glow(cell[5:]) if cell.startswith("glow_") else mat_atlas())
    n = bpy.data.objects.new(o.name + "_b", me); bpy.context.scene.collection.objects.link(n)
    return n


def finish(name):
    """joins the parts made since the last finish into one object and exports it."""
    global _parts
    baked = [_bake(o) for o in _parts]
    for o in _parts: bpy.data.objects.remove(o, do_unlink=True)
    _parts = []
    for o in bpy.data.objects:
        try: o.select_set(False)
        except RuntimeError: pass   # not in this view layer
    for o in baked: o.select_set(True)
    bpy.context.view_layer.objects.active = baked[0]
    if len(baked) > 1: bpy.ops.object.join()
    ob = bpy.context.view_layer.objects.active; ob.name = name; ob.data.name = name
    bpy.ops.object.shade_flat() if hasattr(bpy.ops.object, "shade_flat") else None
    os.makedirs(OUT, exist_ok=True)
    bpy.ops.export_scene.gltf(filepath=os.path.join(OUT, name + ".gltf"), export_format="GLTF_SEPARATE", use_selection=True,
                              export_apply=True, export_yup=True, use_active_scene=True)
    return ob


# ------------------------------------------------------------------ props
def m_anvil():
    cyl(0.42, 0.55, (0, 0, 0), "wood", 12, 0.05)
    box((0.5, 0.3, 0.12), (0, 0, 0.55), "iron", 0.03)
    box((0.3, 0.2, 0.2), (0, 0, 0.67), "iron", 0.03)
    box((0.75, 0.32, 0.16), (0.05, 0, 0.87), "iron", 0.04)
    cyl(0.1, 0.25, (0.48, 0, 0.92), "iron", 8, 0.02, (0, math.pi / 2, 0), r2=0.02)
    box((0.06, 0.06, 0.4), (-0.3, 0.12, 1.0), "dark", 0.02, (0.4, 0, 0))   # hammer handle
    box((0.18, 0.1, 0.1), (-0.3, 0.2, 1.35), "steel", 0.02, (0.4, 0, 0))


def m_workbench():
    box((2.0, 0.95, 0.14), (0, 0, 0.75), "wood", 0.04)
    for x in (-0.85, 0.85):
        for y in (-0.38, 0.38): box((0.14, 0.14, 0.75), (x, y, 0), "dark", 0.03)
    box((1.8, 0.8, 0.08), (0, 0, 0.22), "dark", 0.03)
    box((0.5, 0.35, 0.22), (-0.55, 0.1, 0.89), "tan", 0.05)    # cloth bundle
    box((0.08, 0.5, 0.06), (0.4, -0.1, 0.89), "steel", 0.02, (0, 0, 0.5))
    cyl(0.12, 0.18, (0.7, 0.2, 0.89), "clay", 8, 0.03)


def m_cauldron():
    for a in range(3):
        t = a * math.tau / 3; box((0.08, 0.08, 0.35), (0.32 * math.cos(t), 0.32 * math.sin(t), 0), "iron", 0.02)
    cyl(0.48, 0.5, (0, 0, 0.2), "iron", 14, 0.08, r2=0.42)
    cyl(0.5, 0.08, (0, 0, 0.7), "iron", 14, 0.03)
    cyl(0.42, 0.04, (0, 0, 0.66), "green", 14, 0.0)
    for x in (-0.6, 0.6): cyl(0.05, 0.25, (x * 0.8, 0, 0.5), "iron", 6, 0.01)


def m_fence():
    for x in (-0.95, 0.95): box((0.16, 0.16, 0.9), (x, 0, 0), "dark", 0.04)
    for z in (0.28, 0.6): box((2.06, 0.08, 0.14), (0, 0, z), "wood", 0.03)


def m_bench():
    box((2.7, 0.5, 0.1), (0, 0, 0.42), "wood", 0.04)
    for x in (-1.1, 1.1): box((0.12, 0.44, 0.42), (x, 0, 0), "dark", 0.03)


def m_weaponstand():
    for x in (-0.6, 0.6): box((0.12, 0.6, 0.12), (x, 0, 0), "dark", 0.03); box((0.12, 0.12, 1.0), (x, 0, 0), "dark", 0.03)
    box((1.36, 0.14, 0.12), (0, 0, 0.9), "wood", 0.03); box((1.36, 0.3, 0.08), (0, 0.15, 0.3), "wood", 0.03)
    for i, x in enumerate((-0.4, 0, 0.4)):
        box((0.1, 0.03, 0.75), (x, 0.0, 0.32), "steel", 0.01, (0.25, 0, 0)); box((0.25, 0.06, 0.05), (x, -0.12, 0.85), "gold", 0.01, (0.25, 0, 0))
        box((0.05, 0.05, 0.18), (x, -0.15, 0.9), "dark", 0.01, (0.25, 0, 0))


def m_dummy():
    cyl(0.07, 1.86, (0, 0, 0), "dark", 8, 0.02)
    box((0.7, 0.2, 0.42), (0, 0, 0.75), "wood", 0.04, (0, 0, 0))
    cyl(0.25, 0.65, (0, 0, 0.75), "straw", 10, 0.08, r2=0.2)
    ball(0.2, (0, 0, 1.6), "straw", 1)
    for z in (0.9, 1.25): cyl(0.27, 0.06, (0, 0, z), "tan", 10, 0.01)
    box((0.9, 0.12, 0.12), (0, 0, 1.18), "dark", 0.03)
    box((0.45, 0.45, 0.06), (0, 0, 0), "dark", 0.02)


def m_bucket():
    cyl(0.2, 0.3, (0, 0, 0), "wood", 10, 0.03, r2=0.22)
    for z in (0.06, 0.22): cyl(0.215, 0.04, (0, 0, z), "iron", 10, 0.0)
    cyl(0.18, 0.02, (0, 0, 0.26), "blue", 10, 0.0)


def m_bag():
    cyl(0.3, 0.55, (0, 0, 0), "tan", 10, 0.12, r2=0.22)
    cyl(0.12, 0.18, (0, 0, 0.55), "tan", 8, 0.04, r2=0.17)
    cyl(0.13, 0.05, (0, 0, 0.58), "wood", 8, 0.0)


def _apples(x0, x1, y0, y1, z, n=6, cell="red"):
    import random; rnd = random.Random(7)
    for i in range(n): ball(0.09, (rnd.uniform(x0, x1), rnd.uniform(y0, y1), z + rnd.uniform(0, 0.05)), cell, 1)


def m_fruit_crate():
    box((0.7, 0.42, 0.06), (0, 0, 0), "wood", 0.02)
    for y in (-0.19, 0.19): box((0.7, 0.04, 0.2), (0, y, 0.04), "wood", 0.015)
    for x in (-0.33, 0.33): box((0.04, 0.42, 0.22), (x, 0, 0.04), "dark", 0.015)
    _apples(-0.25, 0.25, -0.1, 0.1, 0.15, 8)


def m_barrel_apples():
    cyl(0.33, 0.8, (0, 0, 0), "wood", 12, 0.05, r2=0.33); cyl(0.36, 0.3, (0, 0, 0.25), "wood", 12, 0.05)
    for z in (0.1, 0.62): cyl(0.355, 0.06, (0, 0, z), "iron", 12, 0.0)
    _apples(-0.2, 0.2, -0.2, 0.2, 0.82, 9)


def m_lantern():
    box((0.22, 0.12, 0.35), (0, 0.06, 0.6), "iron", 0.02)               # wall plate (house wall at y=0, lantern out to -y = Godot +Z)
    box((0.06, 0.8, 0.06), (0, -0.35, 0.85), "iron", 0.02)
    box((0.04, 0.04, 0.25), (0, -0.72, 0.62), "iron", 0.01)
    box((0.26, 0.26, 0.05), (0, -0.72, 0.6), "iron", 0.02)
    box((0.2, 0.2, 0.28), (0, -0.72, 0.32), "glass", 0.0)
    box((0.26, 0.26, 0.05), (0, -0.72, 0.28), "iron", 0.02)
    cyl(0.16, 0.12, (0, -0.72, 0.6), "iron", 4, 0.0, r2=0.02)


def m_banner():
    box((1.7, 0.1, 0.1), (0, 0, 0.78), "dark", 0.03)                    # origin at the top bar like the old banner (cloth hangs below)
    box((1.4, 0.05, 2.2), (0, 0, -1.4), "red", 0.02)
    box((0.5, 0.06, 0.5), (0, -0.01, -0.3), "gold", 0.02, (0, math.pi / 4, 0))
    for x in (-0.5, 0, 0.5): box((0.4, 0.05, 0.3), (x, 0, -1.6), "red", 0.02, (0, math.pi / 4, 0))


def _wheel(x, y, z, r=0.45):
    cyl(r, 0.12, (x - 0.06, y, z), "wood", 12, 0.03, (0, math.pi / 2, 0)); cyl(r * 0.25, 0.16, (x - 0.08, y, z), "iron", 8, 0.02, (0, math.pi / 2, 0))


def m_stall():
    box((2.6, 0.95, 0.9), (0, 0, 0.35), "wood", 0.05)                   # counter on the cart bed
    box((2.7, 1.0, 0.1), (0, 0, 1.25), "dark", 0.03)
    for x in (-1.2, 1.2):
        for y in (-0.4, 0.4): box((0.1, 0.1, 1.3), (x, y, 1.3), "dark", 0.02)
    for i in range(6):
        box((0.47, 1.3, 0.08), (-1.18 + i * 0.47, -0.1, 2.55), "red" if i % 2 == 0 else "cream", 0.02, (0.25, 0, 0))
    _wheel(-1.3, 0, 0.42); _wheel(1.42, 0, 0.42)
    _apples(-1.0, -0.3, -0.25, 0.25, 1.33, 8); _apples(0.2, 1.0, -0.25, 0.25, 1.33, 8, "green")


def m_wagon():
    box((1.5, 3.0, 0.15), (0, 0, 0.65), "wood", 0.04)
    for x in (-0.72, 0.72): box((0.08, 3.0, 0.5), (x, 0, 0.8), "wood", 0.03)
    for y in (-1.46, 1.46): box((1.5, 0.08, 0.5), (0, y, 0.8), "dark", 0.03)
    for y in (-1.0, 1.0):
        for x in (-0.85, 0.85): _wheel(x + (0.12 if x > 0 else 0), y, 0.5, 0.5)
    for x in (-0.35, 0.35): box((0.08, 1.0, 0.08), (x, -2.0, 0.55), "dark", 0.02)   # shafts to the front (-y = Godot +Z)
    box((1.2, 0.9, 0.5), (0, 0.5, 0.8), "tan", 0.15)   # covered load
    box((0.5, 0.5, 0.45), (0.2, -0.8, 0.8), "wood", 0.04)


# ------------------------------------------------------------------ houses (front/door at Blender -Y = Godot +Z)
def _windows(w, d, z, cell_frame="dark", sides=True, front_skip=None):
    spots = [(x, -d / 2, 0) for x in (-w / 3, w / 3) if front_skip is None or abs(x - front_skip) > 0.9]
    spots += [(x, d / 2, math.pi) for x in (-w / 4, w / 4)]
    if sides: spots += [(s * w / 2, 0, s * math.pi / 2) for s in (-1, 1)]
    for x, y, rz in spots:
        nx, ny = -math.sin(rz), -math.cos(rz)   # outward normal
        box((0.8, 0.1, 0.9), (x + nx * 0.03, y + ny * 0.03, z), "glass", 0.0, (0, 0, rz))
        box((1.0, 0.12, 0.12), (x + nx * 0.06, y + ny * 0.06, z - 0.1), cell_frame, 0.03, (0, 0, rz))
        box((1.0, 0.12, 0.12), (x + nx * 0.06, y + ny * 0.06, z + 0.9), cell_frame, 0.03, (0, 0, rz))
        box((0.08, 0.1, 0.9), (x + nx * 0.06, y + ny * 0.06, z), cell_frame, 0.02, (0, 0, rz))


def house(w, d, floors, wall="cream", roofc="slate", base="stone", trim="dark", storey=2.5, chimney=True, sign=None, porch=False):
    b = 0.5
    box((w + 0.3, d + 0.3, b), (0, 0, 0), base, 0.08)
    H = floors * storey
    for f in range(floors):
        ww, dd = (w + 0.3 * f, d + 0.3 * f)
        box((ww, dd, storey), (0, 0, b + f * storey), wall if f == floors - 1 or floors == 1 else base if f == 0 and floors > 2 else wall, 0.04)
        for sx in (-1, 1):
            for sy in (-1, 1): box((0.26, 0.26, storey), (sx * ww / 2, sy * dd / 2, b + f * storey), trim, 0.04)
        box((ww + 0.1, dd + 0.1, 0.22), (0, 0, b + (f + 1) * storey - 0.11), trim, 0.04)
        _windows(ww, dd, b + f * storey + 0.85, trim, True, 0 if f == 0 else None)
        if f > 0:
            for sx in (-1, 1): box((0.18, 0.18, storey), (sx * ww / 6, -dd / 2 - 0.02, b + f * storey), trim, 0.03)
    top = b + H; wr, dr = w + 0.3 * (floors - 1), d + 0.3 * (floors - 1); rh = dr * 0.55
    prism(wr, dr, rh, (0, 0, top), wall, 0.02, name="gable")
    roof(wr, dr, rh, (0, 0, top), roofc)
    # door
    box((1.3, 0.16, 2.15), (0, -d / 2 - 0.02, b - 0.05), trim, 0.04)
    box((1.0, 0.16, 1.95), (0, -d / 2 - 0.06, b), "wood", 0.03)
    cyl(0.05, 0.05, (0.32, -d / 2 - 0.17, b + 1.0), "gold", 6, 0.0, (math.pi / 2, 0, 0))
    box((1.6, 0.6, 0.18), (0, -d / 2 - 0.3, 0), base, 0.05)                        # step
    if chimney: box((0.7, 0.7, rh + 1.2), (wr * 0.28, dr * 0.18, top), base, 0.06); box((0.85, 0.85, 0.2), (wr * 0.28, dr * 0.18, top + rh + 1.2), "dark", 0.04)
    if porch:
        box((w * 0.7, 1.2, 0.12), (0, -d / 2 - 0.6, b + 2.4), roofc, 0.04, (-0.3, 0, 0))
        for sx in (-1, 1): box((0.16, 0.16, 2.4), (sx * w * 0.32, -d / 2 - 1.1, b), trim, 0.03)
    if sign:
        box((0.08, 0.9, 0.08), (w * 0.3, -d / 2 - 0.45, b + 2.3), "iron", 0.02)
        box((0.8, 0.08, 0.55), (w * 0.3, -d / 2 - 0.75, b + 1.65), "wood", 0.03); box((0.4, 0.09, 0.3), (w * 0.3, -d / 2 - 0.76, b + 1.78), sign, 0.02)


# ------------------------------------------------------------------ castle, village, dungeon sites, nature (sizes match the old kit models)
def _crenels(w, d, z, cell="stone", t=0.5, h=0.6, ring=False, r=0.0):
    if ring:
        n = max(6, int(math.tau * r / 1.0))
        for i in range(0, n, 2):
            a = i / n * math.tau; box((0.6, t, h), (r * math.cos(a), r * math.sin(a), z), cell, 0.05, (0, 0, a + math.pi / 2))
        return
    n = max(2, int(w / 0.8))
    for i in range(0, n, 2):
        x = -w / 2 + (i + 0.5) * w / n
        for y in ((-d / 2 + t / 2, d / 2 - t / 2) if d > 2 * t else (0,)): box((w / n, t, h), (x, y, z), cell, 0.05)


def castle_wall(w=4.0, h=5.8, d=1.5):
    box((w, d, h - 0.6), (0, 0, 0), "grey", 0.06)
    box((w, d + 0.1, 0.4), (0, 0, 0), "stone", 0.06)
    for x in (-w / 4, w / 4): box((w / 2 - 0.1, 0.06, 0.5), (x, -d / 2 - 0.02, h * 0.45), "stone", 0.03)
    _crenels(w, d, h - 0.6, "grey", 0.35)


def tower(r, h, top="crenel", roofc="slate"):
    cyl(r * 1.08, 0.8, (0, 0, 0), "stone", 12, 0.08)
    cyl(r, h - 1.4, (0, 0, 0.6), "grey", 12, 0.08)
    for z in (h * 0.35, h * 0.65): box((0.5, 0.2, 0.9), (0, -r + 0.03, z), "dark", 0.03); box((0.6, 0.2, 0.1), (0, -r, z - 0.05), "stone", 0.02)
    cyl(r * 1.12, 0.35, (0, 0, h - 1.4), "stone", 12, 0.05)
    if top == "crenel": cyl(r * 1.08, 0.3, (0, 0, h - 1.05), "grey", 12, 0.04); _crenels(0, 0, h - 0.75, "grey", 0.35, 0.75, True, r * 0.95)
    elif top == "roof": cyl(r * 1.25, h * 0.28, (0, 0, h - 1.1), roofc, 12, 0.08, r2=0.08)


def castle_keep():
    box((12.4, 12.4, 15.0), (0, 0, 0), "grey", 0.12); box((12.8, 12.8, 0.8), (0, 0, 0), "stone", 0.1)
    box((12.8, 12.8, 0.4), (0, 0, 15.0), "stone", 0.08); _crenels(12.4, 12.4, 15.4, "grey", 0.5, 0.8)
    for sx in (-1, 1):
        for sy in (-1, 1):
            cyl(1.3, 17.5, (sx * 5.4, sy * 5.4, 0), "grey", 10, 0.08); cyl(1.55, 4.6, (sx * 5.4, sy * 5.4, 17.5), "slate", 10, 0.08, r2=0.08)
    box((6, 6, 4.5), (0, 0, 15.4), "grey", 0.08); prism(6.6, 6.6, 4.0, (0, 0, 19.9), "slate", 0.06)
    box((2.6, 0.3, 4.0), (0, -6.2, 0.4), "dark", 0.05); box((2.2, 0.3, 3.6), (0, -6.28, 0.4), "wood", 0.04)
    for z in (5.5, 10.5):
        for x in (-3.5, 0, 3.5): box((0.8, 0.3, 1.6), (x, -6.22, z), "dark", 0.03)


def castle_gatehouse():
    for sx in (-1, 1): box((3.0, 2.94, 9.4), (sx * 3.25, 0, 0), "grey", 0.1)
    box((9.5, 2.94, 2.6), (0, 0, 6.8), "grey", 0.1)
    box((3.6, 3.04, 0.5), (0, 0, 6.3), "stone", 0.06)
    for x in (-1.2, -0.4, 0.4, 1.2): box((0.12, 0.12, 4.4), (x, -0.9, 2.0), "iron", 0.02)
    for z in (2.6, 4.0, 5.4): box((3.4, 0.12, 0.12), (0, -0.9, z), "iron", 0.02)
    box((9.8, 3.1, 0.4), (0, 0, 9.4), "stone", 0.06); _crenels(9.5, 2.94, 9.8, "grey", 0.45, 0.9)
    box((1.2, 0.3, 2.4), (0, -1.6, 6.9), "red", 0.03); box((0.5, 0.31, 0.5), (0, -1.62, 7.9), "gold", 0.02, (0, math.pi / 4, 0))


def castle_stairs():
    for i in range(10): box((2.0, 5.0 - i * 0.5, 0.5), (0, (i * 0.5) / 2 - 0.0 + 0.0, i * 0.5), "stone", 0.04)


def banner_pole(cell="red"):
    cyl(0.06, 3.5, (0, 0, 0), "dark", 8, 0.02); ball(0.1, (0, 0, 3.5), "gold", 1)
    box((1.09, 0.08, 0.08), (0, -0.05, 3.2), "dark", 0.02)
    box((0.95, 0.05, 2.0), (0, -0.1, 1.2), cell, 0.02)
    box((0.35, 0.06, 0.35), (0, -0.12, 2.3), "gold", 0.02, (0, math.pi / 4, 0))


def signpost():
    cyl(0.1, 2.3, (0, 0, 0), "wood", 8, 0.03)
    box((1.1, 0.08, 0.32), (0.5, 0, 1.75), "wood", 0.03, (0, 0, 0.15)); box((1.0, 0.08, 0.3), (-0.45, 0, 1.35), "wood", 0.03, (0, 0, -0.2))
    box((0.4, 0.5, 0.3), (0, 0, 0), "stone", 0.06)


def street_lamp():
    box((0.4, 0.4, 0.3), (0, 0, 0), "stone", 0.05); cyl(0.07, 2.2, (0, 0, 0.3), "iron", 8, 0.02)
    box((0.6, 0.08, 0.08), (0.25, 0, 2.3), "iron", 0.02)
    box((0.3, 0.3, 0.05), (0.48, 0, 2.06), "iron", 0.02); box((0.22, 0.22, 0.3), (0.48, 0, 1.78), "glow_fire", 0.0); box((0.3, 0.3, 0.05), (0.48, 0, 1.73), "iron", 0.02)


def well():
    cyl(1.0, 0.8, (0, 0, 0), "stone", 12, 0.08); cyl(0.78, 0.05, (0, 0, 0.7), "navy", 12, 0.0)
    for x in (-0.9, 0.9): box((0.18, 0.18, 2.0), (x, 0, 0.8), "wood", 0.03)
    cyl(0.12, 1.9, (-0.95, 0, 1.9), "wood", 8, 0.02, (0, math.pi / 2, 0))
    prism(2.16, 2.0, 0.7, (0, 0, 2.4), "clay", 0.04)
    box((0.3, 0.3, 0.3), (0, 0, 1.3), "wood", 0.03)


def waystone():
    box((2.6, 2.6, 0.5), (0, 0, 0), "grey", 0.08)
    cyl(0.7, 3.6, (0, 0, 0.5), "stone", 6, 0.08, r2=0.45); cyl(0.5, 0.35, (0, 0, 4.1), "stone", 6, 0.05, r2=0.15)
    for z in (1.4, 2.4): box((0.3, 0.1, 0.5), (0, -0.62 + (z - 1.4) * 0.08, z), "glow_cyan", 0.0)


def windmill():
    cyl(2.3, 6.5, (0, 0, 0), "cream", 8, 0.08, r2=1.8); cyl(2.0, 2.5, (0, 0, 6.5), "clay", 8, 0.08, r2=0.1)
    box((1.0, 0.2, 1.8), (0, -2.2, 0), "wood", 0.04)
    cyl(0.3, 0.8, (0, -1.8, 6.8), "dark", 8, 0.03, (math.pi / 2, 0, 0))
    for a in range(4):
        t = a * math.pi / 2 + 0.3
        box((0.5, 0.1, 3.6), (0, -2.65, 6.8), "tan", 0.02, (0, math.pi / 2 - t, 0))


def altar():
    box((3.2, 2.24, 0.4), (0, 0, 0), "grey", 0.08); box((2.8, 1.9, 0.3), (0, 0, 0.4), "stone", 0.06)
    box((2.2, 1.2, 1.0), (0, 0, 0.7), "stone", 0.08); box((2.5, 1.4, 0.25), (0, 0, 1.7), "grey", 0.06)
    for x in (-0.9, 0.9): cyl(0.12, 0.3, (x, 0.3, 1.95), "white", 8, 0.02); box((0.08, 0.08, 0.12), (x, 0.3, 2.25), "glow_fire", 0.0)
    box((0.5, 0.06, 0.5), (0, -0.61, 1.0), "glow_violet", 0.0, (0, math.pi / 4, 0))


def brazier(k="fire"):
    for a in range(3):
        t = a * math.tau / 3; box((0.1, 0.1, 1.2), (0.3 * math.cos(t), 0.3 * math.sin(t), 0), "iron", 0.02, (0.12 * math.sin(t), -0.12 * math.cos(t), 0))
    cyl(0.46, 0.4, (0, 0, 1.15), "iron", 10, 0.05, r2=0.3) if False else cyl(0.3, 0.35, (0, 0, 1.1), "iron", 10, 0.05, r2=0.46)
    cyl(0.36, 0.1, (0, 0, 1.4), "dark", 10, 0.0)
    cyl(0.3, 0.35, (0, 0, 1.44), "glow_" + k, 6, 0.04, r2=0.05)


def portal_ring(k="cyan"):
    box((3.52, 1.2, 0.4), (0, 0, 0), "grey", 0.08)
    n = 14
    for i in range(n + 1):
        a = math.pi * i / n; r = 1.55
        box((0.6, 0.9, 0.65), (r * math.cos(a), 0, 0.4 + 1.55 * math.sin(a) - 0.3 + 0.3), "stone", 0.06, (0, -a + math.pi / 2, 0))
    for x in (-1.55, 1.55): box((0.6, 0.9, 0.4), (x, 0, 0.4), "stone", 0.06)
    box((2.3, 0.08, 1.4), (0, 0, 0.5), "glow_" + k, 0.0); cyl(1.15, 0.08, (0, 0.04, 1.85), "glow_" + k, 12, 0.0, (math.pi / 2, 0, 0))


def rune_obelisk(k="cyan"):
    box((1.3, 1.3, 0.4), (0, 0, 0), "grey", 0.06)
    box((0.85, 0.85, 3.2), (0, 0, 0.4), "stone", 0.08); cyl(0.6, 0.45, (0, 0, 3.55), "stone", 4, 0.05, r2=0.02, rot=(0, 0, math.pi / 4))
    for z in (1.0, 1.8, 2.6):
        for rz in (0, math.pi / 2, math.pi, -math.pi / 2):
            box((0.3, 0.06, 0.3), (-math.sin(rz) * 0.44, -math.cos(rz) * 0.44, z), "glow_" + k, 0.0, (0, 0, rz))


def grave():
    box((0.72, 1.24, 0.11), (0, 0, 0), "dark", 0.04); box((0.5, 0.9, 0.06), (0, 0.05, 0.08), "green", 0.02)


def debris():
    import random; rnd = random.Random(3)
    for i in range(5): box((rnd.uniform(0.12, 0.25), rnd.uniform(0.1, 0.2), rnd.uniform(0.06, 0.16)), (rnd.uniform(-0.18, 0.18), rnd.uniform(-0.18, 0.18), 0), "stone", 0.03, (0, 0, rnd.uniform(0, 3)))


def crystal(k="cyan"):
    import random; rnd = random.Random(11)
    box((1.0, 1.0, 0.25), (0, 0, 0), "stone", 0.08) if False else cyl(0.55, 0.22, (0, 0, 0), "stone", 7, 0.06)
    for i in range(5):
        a = i * 1.3; d = 0 if i == 0 else 0.3
        cyl(0.17 if i else 0.24, (1.4 if i == 0 else rnd.uniform(0.6, 1.0)) * 0.78, (d * math.cos(a), d * math.sin(a), 0.1), "glow_" + k, 6, 0.0,
            (0.35 * math.sin(a) if i else 0, -0.35 * math.cos(a) if i else 0, 0), r2=0.02)


def mushroom(k="cyan"):
    for (x, y, s) in ((0, 0, 1.0), (0.15, 0.17, 0.7), (-0.14, 0.12, 0.55)):
        cyl(0.05 * s, 0.32 * s, (x, y, 0), "cream", 8, 0.01); cyl(0.2 * s, 0.14 * s, (x, y, 0.3 * s), "glow_" + k if k else "red", 10, 0.04, r2=0.04)


def stump():
    cyl(0.42, 0.55, (0, 0, 0), "wood", 9, 0.06, r2=0.36); cyl(0.33, 0.06, (0, 0, 0.54), "tan", 9, 0.0)
    for a in range(4):
        t = a * math.pi / 2 + 0.4; box((0.6, 0.16, 0.18), (0.4 * math.cos(t), 0.4 * math.sin(t), 0), "wood", 0.04, (0, 0, t))


def market_stall(cell="red"):
    box((2.8, 1.5, 0.9), (0, 0.1, 0), "wood", 0.05); box((2.9, 1.6, 0.1), (0, 0.1, 0.9), "dark", 0.03)
    for x in (-1.4, 1.4):
        for y in (-0.7, 0.85): box((0.12, 0.12, 2.0), (x, y, 0.9 if y < 0 else 0), "dark", 0.02)
    for i in range(6):
        box((0.51, 1.9, 0.08), (-1.27 + i * 0.51, 0.0, 2.05), cell if i % 2 == 0 else "cream", 0.02, (0.22, 0, 0))
    _apples(-1.1, -0.2, -0.3, 0.3, 1.0, 8); _apples(0.2, 1.1, -0.3, 0.3, 1.0, 7, "gold")


def pot():
    cyl(0.22, 0.42, (0, 0, 0), "clay", 10, 0.06, r2=0.3); cyl(0.3, 0.18, (0, 0, 0.42), "clay", 10, 0.05, r2=0.16)
    cyl(0.18, 0.1, (0, 0, 0.6), "clay", 10, 0.03); cyl(0.31, 0.05, (0, 0, 0.3), "wood", 10, 0.0)


def urn():
    cyl(0.18, 0.08, (0, 0, 0), "stone", 10, 0.02); cyl(0.2, 0.45, (0, 0, 0.08), "grey", 10, 0.06, r2=0.3)
    cyl(0.3, 0.2, (0, 0, 0.53), "grey", 10, 0.05, r2=0.14); cyl(0.17, 0.12, (0, 0, 0.73), "stone", 10, 0.03)
    for s in (-1, 1): box((0.06, 0.05, 0.2), (s * 0.3, 0, 0.5), "stone", 0.02)


def herb(petal="gold", leaf="green", n=5):
    for i in range(4):
        a = i * math.pi / 2 + 0.3; box((0.06, 0.2, 0.02), (0.08 * math.cos(a), 0.08 * math.sin(a), 0.0), leaf, 0.01, (0.4, 0, a + math.pi / 2))
    cyl(0.012, 0.3, (0, 0, 0), leaf, 6, 0.0)
    for i in range(n):
        a = i / n * math.tau; box((0.05, 0.09, 0.02), (0.05 * math.cos(a), 0.05 * math.sin(a), 0.3), petal, 0.01, (0.5, 0, a + math.pi / 2))
    ball(0.03, (0, 0, 0.32), "glow_" + ("gold" if petal == "gold" else "cyan"), 1)


MODELS = {
    "anvil": m_anvil, "workbench": m_workbench, "cauldron": m_cauldron, "fence": m_fence, "bench": m_bench, "weapon_stand": m_weaponstand,
    "dummy": m_dummy, "bucket": m_bucket, "bag": m_bag, "fruit_crate": m_fruit_crate, "barrel_apples": m_barrel_apples, "lantern_wall": m_lantern,
    "banner": m_banner, "stall": m_stall, "wagon": m_wagon,
    "house_cottage": lambda: house(5.0, 4.6, 1, "cream", "clay"),
    "house_hut": lambda: house(3.8, 3.6, 1, "tan", "straw", "stone", "dark", 2.4, False),
    "house_town": lambda: house(5.6, 5.0, 2, "cream", "slate"),
    "house_town_b": lambda: house(5.0, 5.2, 2, "white", "grey", "stone", "wood"),
    "house_shop": lambda: house(6.0, 5.4, 2, "cream", "clay", sign="gold", porch=True),
    "house_inn": lambda: house(7.6, 5.8, 2, "cream", "slate", sign="red", porch=True),
    "castle_wall": castle_wall, "castle_wall_low": lambda: castle_wall(4.0, 3.8, 1.2),
    "castle_tower": lambda: tower(2.3, 15.66), "castle_tower_tall": lambda: tower(1.85, 17.25, "roof"),
    "castle_tower_open": lambda: tower(2.5, 7.15), "castle_keep": castle_keep, "castle_gatehouse": castle_gatehouse, "castle_stairs": castle_stairs,
    "banner_red": banner_pole, "banner_blue": lambda: banner_pole("navy"),
    "signpost": signpost, "street_lamp": street_lamp, "well": well, "waystone": waystone, "windmill": windmill,
    "market_stall_red": market_stall, "market_stall_blue": lambda: market_stall("navy"),
    "altar": altar, "brazier": brazier, "brazier_blue": lambda: brazier("cyan"),
    "portal_ring": portal_ring, "portal_ring_violet": lambda: portal_ring("violet"),
    "rune_obelisk": rune_obelisk, "rune_obelisk_violet": lambda: rune_obelisk("violet"),
    "grave": grave, "debris": debris, "crystal_cyan": crystal, "crystal_violet": lambda: crystal("violet"), "crystal_gold": lambda: crystal("gold"),
    "mushroom_glow": mushroom, "mushroom_red": lambda: mushroom(""), "stump": stump,
    "pot": pot, "urn": urn, "herb_sunleaf": lambda: herb("gold"), "herb_moonpetal": lambda: herb("slate", "teal"),
}


def build(name):
    global _parts
    scene(); _parts = []
    MODELS[name](); return finish(name)


def build_all(lay_out=True):
    sc = scene(); done = []
    for i, n in enumerate(MODELS):
        global _parts
        _parts = []; MODELS[n](); o = finish(n); done.append(o)
    if lay_out:
        x = 0
        for o in done:
            o.location.x = x + o.dimensions.x / 2; x += o.dimensions.x + 1
    print("built", len(done), "->", OUT)
    return done
