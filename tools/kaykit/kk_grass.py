"""
Chibi toy grass for the block world (2026-12-06, the owner: "remove all the grass as it does not fit the world, then use blender to create
new grass models that grow on grassed dirt blocks").

Low-poly, chunky, rounded blades in the bright painted KayKit look, flat colours from the block palette (the painted grass block green
52ad46, darker 3a8a38, light 82cc60). One material per colour; the game (scripts/BlockPlants.cs) bakes each material's colour into vertex
colours with a dark-root-to-light-tip shade, so the GLBs stay plain.

Run headless:
  "C:\\Program Files\\Blender Foundation\\Blender 5.3\\blender.exe" --background --factory-startup --python tools/kaykit/kk_grass.py
Writes assets/models/flora/grass_*.glb and tools/kaykit/kk_grass_preview.png (a lineup). Sizes are metres (blocks are 1 m).
"""
import bpy, bmesh, math, os, random
from mathutils import Vector, Matrix

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
OUT = os.path.join(ROOT, "assets", "models", "flora")
PREVIEW = os.path.join(ROOT, "tools", "kaykit", "kk_grass_preview.png")

PAL = {
    "blade": "52ad46", "blade_dark": "3a8a38", "blade_light": "82cc60", "fern": "3f9a3e",
    "petal_white": "fff6e6", "petal_yellow": "ffd84a", "petal_pink": "ff8fb8", "centre": "ffb21e", "seed": "e0c070", "stem": "4f9a3c",
}


def lin(h):
    def c(v):
        v = v / 255
        return v / 12.92 if v <= .04045 else ((v + .055) / 1.055) ** 2.4
    return (c(int(h[0:2], 16)), c(int(h[2:4], 16)), c(int(h[4:6], 16)), 1.0)


_mats = {}


def mat(name):
    if name in _mats:
        return _mats[name]
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    bsdf = next(n for n in m.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    bsdf.inputs["Base Color"].default_value = lin(PAL[name])
    bsdf.inputs["Roughness"].default_value = 0.9
    _mats[name] = m
    return m


def clear():
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete()
    for c in (bpy.data.meshes, bpy.data.materials):
        for x in list(c):
            if x.users == 0:
                c.remove(x)


class Builder:
    """Collects parts into one bmesh with a material slot per colour."""

    def __init__(self, name):
        self.name = name
        self.bm = bmesh.new()
        self.slots = []

    def slot(self, m):
        if m not in self.slots:
            self.slots.append(m)
        return self.slots.index(m)

    def blade(self, base, yaw, lean, h, w, m="blade", segs=3, thick=.55, bend=.3):
        """A chunky tapered blade: a flattened diamond section swept up a curve, closed with a rounded tip."""
        si = self.slot(m)
        rot = Matrix.Rotation(yaw, 3, "Z")
        rings = []
        for i in range(segs + 1):
            t = i / segs
            ww = w * (1 - t * .62) * (1 + .25 * math.sin(t * math.pi))
            # the spine leans out and bends over
            out = lean * t + bend * h * t * t * .5
            p = Vector((out, 0, h * t))
            sec = [Vector((0, ww, 0)), Vector((ww * thick, 0, 0)), Vector((0, -ww, 0)), Vector((-ww * thick, 0, 0))]
            rings.append([self.bm.verts.new(base + rot @ (p + s)) for s in sec])
        tip = self.bm.verts.new(base + rot @ Vector((lean + bend * h * .5 + .005, 0, h + w * .5)))   # a short, blunt (rounded) tip
        for a, b in zip(rings, rings[1:]):
            for k in range(4):
                f = self.bm.faces.new((a[k], a[(k + 1) % 4], b[(k + 1) % 4], b[k]))
                f.material_index = si
        for k in range(4):
            f = self.bm.faces.new((rings[-1][k], rings[-1][(k + 1) % 4], tip))
            f.material_index = si
        f = self.bm.faces.new(list(reversed(rings[0])))
        f.material_index = si

    def ball(self, c, r, m, sz=1.0, subd=1):
        si = self.slot(m)
        res = bmesh.ops.create_icosphere(self.bm, subdivisions=subd, radius=r, matrix=Matrix.Translation(c) @ Matrix.Diagonal((1, 1, sz, 1)))
        for v in res["verts"]:
            for f in v.link_faces:
                f.material_index = si

    def flower(self, base, h, petal, rnd):
        self.blade(base, rnd.uniform(0, 6.28), .02, h, .02, "stem", segs=2, bend=.05)
        top = base + Vector((0.02 + .05 * h * .5, 0, h))
        for k in range(5):
            a = k * 2 * math.pi / 5
            self.ball(top + Vector((math.cos(a) * .044, math.sin(a) * .044, 0)), .04, petal, .55)
        self.ball(top + Vector((0, 0, .008)), .032, "centre", .7)

    def finish(self):
        me = bpy.data.meshes.new(self.name)
        bmesh.ops.recalc_face_normals(self.bm, faces=self.bm.faces)
        self.bm.to_mesh(me)
        self.bm.free()
        for m in self.slots:
            me.materials.append(mat(m))
        for p in me.polygons:
            p.use_smooth = True
        ob = bpy.data.objects.new(self.name, me)
        bpy.context.scene.collection.objects.link(ob)
        return ob


def clump(b, rnd, n, hmin, hmax, spread=.06, w=(.05, .07)):
    cols = ["blade", "blade", "blade_dark", "blade_light"]
    for i in range(n):
        a = i * 2 * math.pi / n + rnd.uniform(-.4, .4)
        r = rnd.uniform(0, spread)
        base = Vector((math.cos(a) * r, math.sin(a) * r, 0))
        b.blade(base, a + rnd.uniform(-.3, .3), rnd.uniform(.03, .09), rnd.uniform(hmin, hmax), rnd.uniform(*w), cols[i % len(cols)])


def m_clump(seed=1):
    rnd = random.Random(seed); b = Builder("grass_clump"); clump(b, rnd, 6, .18, .3); return b.finish()


def m_small(seed=2):
    rnd = random.Random(seed); b = Builder("grass_small"); clump(b, rnd, 4, .1, .17, .035); return b.finish()


def m_flowers(seed=3):
    rnd = random.Random(seed); b = Builder("grass_flowers"); clump(b, rnd, 5, .16, .26, .06)
    for i, p in enumerate(("petal_white", "petal_yellow", "petal_pink")):
        a = i * 2.1 + .4
        b.flower(Vector((math.cos(a) * .09, math.sin(a) * .09, 0)), rnd.uniform(.26, .36), p, rnd)
    return b.finish()


def m_tall(seed=4):
    rnd = random.Random(seed); b = Builder("grass_tall"); clump(b, rnd, 6, .36, .52, .06, (.045, .06))
    for i in range(3):   # seed heads on thin stems
        a = i * 2.2
        base = Vector((math.cos(a) * .04, math.sin(a) * .04, 0))
        h = rnd.uniform(.62, .78)
        b.blade(base, a, .05, h, .016, "stem", segs=2, bend=.08)
        b.ball(base + Vector((math.cos(a) * (.05 + .04 * h), math.sin(a) * (.05 + .04 * h), h + .03)), .028, "seed", 1.9)
    return b.finish()


def m_fern(seed=5):
    """A leafy fern: six wide fronds arching out low from the middle, each with chunky round lobes along its sides."""
    rnd = random.Random(seed); b = Builder("grass_fern")
    for i in range(6):
        a = i * 2 * math.pi / 6 + rnd.uniform(-.2, .2)
        h = rnd.uniform(.16, .22)
        b.blade(Vector((0, 0, 0)), a, rnd.uniform(.16, .22), h, .06, "fern" if i % 2 else "blade", segs=4, thick=.3, bend=.9)
        rot = Matrix.Rotation(a, 3, "Z")
        for k in (1, 2, 3):   # lobes along the frond
            t = k / 4
            out = .19 * t + .9 * h * t * t * .5
            for side in (-1, 1):
                b.ball(rot @ Vector((out, side * .05 * (1.1 - t * .5), h * t)), .03 * (1.15 - t * .4), "fern" if i % 2 else "blade", .45)
    return b.finish()

def export(ob):
    os.makedirs(OUT, exist_ok=True)
    bpy.ops.object.select_all(action="DESELECT")
    ob.select_set(True)
    bpy.context.view_layer.objects.active = ob
    bpy.ops.export_scene.gltf(filepath=os.path.join(OUT, ob.name + ".glb"), export_format="GLB", use_selection=True, export_apply=True, export_yup=True)


def preview(obs):
    sc = bpy.context.scene
    for i, ob in enumerate(obs):
        ob.location = (i * .6 - (len(obs) - 1) * .3, 0, 0)
    bpy.ops.mesh.primitive_plane_add(size=6, location=(0, 0, 0))
    g = bpy.context.active_object
    gm = bpy.data.materials.new("ground"); gm.use_nodes = True
    next(n for n in gm.node_tree.nodes if n.type == "BSDF_PRINCIPLED").inputs["Base Color"].default_value = lin("8a5a3c")
    g.data.materials.append(gm)
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam")); sc.collection.objects.link(cam)
    cam.location = (0, -3.6, 1.3); cam.rotation_euler = (math.radians(75), 0, 0); cam.data.lens = 40; sc.camera = cam
    sun = bpy.data.objects.new("sun", bpy.data.lights.new("sun", "SUN")); sc.collection.objects.link(sun)
    sun.rotation_euler = (math.radians(40), math.radians(15), math.radians(30)); sun.data.energy = 3.5
    try:
        sc.render.engine = "BLENDER_EEVEE_NEXT"
    except TypeError:
        try:
            sc.render.engine = "BLENDER_EEVEE"
        except TypeError:
            pass
    w = sc.world or bpy.data.worlds.new("w"); sc.world = w; w.use_nodes = True
    bg = next(n for n in w.node_tree.nodes if n.type == "BACKGROUND"); bg.inputs[0].default_value = (.55, .7, .95, 1); bg.inputs[1].default_value = .8
    sc.render.resolution_x, sc.render.resolution_y = 1200, 420
    sc.render.filepath = PREVIEW
    bpy.ops.render.render(write_still=True)


def main():
    clear()
    obs = [m_clump(), m_small(), m_flowers(), m_tall(), m_fern()]
    for ob in obs:
        export(ob)
    preview(obs)
    print("kk_grass: wrote", [o.name for o in obs])


main()
