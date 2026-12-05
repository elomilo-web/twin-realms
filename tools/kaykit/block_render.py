"""Render the KayKit Block Bits blocks face-on (runs INSIDE Blender, called by block_atlas.py).

    blender -b --factory-startup -P tools/kaykit/block_render.py -- <pack gltf dir> <out dir> [size] [names...]

For every block glTF it renders three orthographic views of the 2 x 2 x 2 block, exactly framed:
top (looking down), side (looking at the front, image up = up) and bottom (looking up), to
<out>/<name>_<view>.png. The pack's look is in its geometry (bevels, bricks, dimples, the wavy grass
cap) over a gradient palette texture, so a face tile is what the face looks like, not a cut of the
texture: soft even sky light (gives the crevices their shade) plus a weak key light from the upper
left (gives the bevels their soft lit / shaded edges). Colours stay the pack's own (Standard view).
"""
import math
import os
import sys

import bpy
from mathutils import Euler, Matrix

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
SRC, OUT = argv[0], argv[1]
SIZE = int(argv[2]) if len(argv) > 2 else 256
ONLY = set(argv[3:])
os.makedirs(OUT, exist_ok=True)

VIEWS = {   # camera rotation (Blender is Z up; the glTF's +Y up became +Z, its front +Z became -Y)
    "top": (Euler((0, 0, 0)), (0, 0, 6)),
    "side": (Euler((math.radians(90), 0, 0)), (0, -6, 0)),
    "bottom": (Euler((math.radians(180), 0, 0)), (0, 0, -6)),
}


def setup_scene():
    sc = bpy.context.scene
    try:
        sc.render.engine = "CYCLES"
    except TypeError:
        pass
    sc.cycles.samples = 96
    try:
        sc.cycles.use_denoising = False
    except Exception:
        pass
    sc.cycles.device = "CPU"
    sc.render.resolution_x = sc.render.resolution_y = SIZE
    sc.render.resolution_percentage = 100
    sc.render.film_transparent = True
    sc.render.image_settings.file_format = "PNG"
    sc.render.image_settings.color_mode = "RGBA"
    try:
        sc.view_settings.view_transform = "Standard"
    except TypeError:
        pass
    sc.view_settings.look = "None"
    sc.view_settings.exposure = 0
    sc.view_settings.gamma = 1
    w = bpy.data.worlds.new("sky") if sc.world is None else sc.world
    sc.world = w
    w.use_nodes = True
    bg = next(n for n in w.node_tree.nodes if n.type == "BACKGROUND")
    bg.inputs[0].default_value = (1, 1, 1, 1)
    bg.inputs[1].default_value = 0.62
    cam_data = bpy.data.cameras.new("cam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = 2.0
    cam_data.clip_start = 0.01
    cam_data.clip_end = 20
    cam = bpy.data.objects.new("cam", cam_data)
    sc.collection.objects.link(cam)
    sc.camera = cam
    sun_data = bpy.data.lights.new("key", "SUN")
    sun_data.energy = 1.55
    sun_data.angle = math.radians(12)
    sun = bpy.data.objects.new("key", sun_data)
    sc.collection.objects.link(sun)
    return sc, cam, sun


def flatten_materials():
    for m in bpy.data.materials:
        if not m.use_nodes:
            continue
        for n in m.node_tree.nodes:
            if n.type != "BSDF_PRINCIPLED":
                continue
            for k, v in (("Roughness", 1.0), ("Specular IOR Level", 0.0), ("Metallic", 0.0), ("Coat Weight", 0.0)):
                if k in n.inputs:
                    try:
                        n.inputs[k].default_value = v
                    except Exception:
                        pass
        for n in m.node_tree.nodes:   # crisp texels from the palette (no blur across cells)
            if n.type == "TEX_IMAGE":
                n.interpolation = "Closest"


def main():
    sc, cam, sun = setup_scene()
    names = sorted(f[:-5] for f in os.listdir(SRC) if f.endswith(".gltf"))
    for name in names:
        if ONLY and name not in ONLY:
            continue
        for o in [o for o in sc.objects if o.type not in ("CAMERA", "LIGHT")]:
            bpy.data.objects.remove(o, do_unlink=True)
        bpy.ops.import_scene.gltf(filepath=os.path.join(SRC, name + ".gltf"))
        flatten_materials()
        for view, (rot, loc) in VIEWS.items():
            cam.location = loc
            cam.rotation_euler = rot
            # key light: from the image's upper left, 35 degrees off the view axis
            sun.rotation_euler = (rot.to_matrix() @ Euler((-0.55, -0.35, 0)).to_matrix()).to_euler()
            sc.render.filepath = os.path.join(OUT, f"{name}_{view}.png")
            bpy.ops.render.render(write_still=True)
        print("[block_render]", name)


main()
