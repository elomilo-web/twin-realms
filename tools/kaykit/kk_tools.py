"""KayKit-style hand tools for build / mining mode (Twin Realms, "KayKit, made darker"): pickaxes, axes, shovels and hoes in every tier
of data/blocks.json dig (pickaxes / axes / shovels / hoes .tiers: wood, stone, iron, runed, gilded).

Headless (no window):
    "C:/Program Files/Blender Foundation/Blender 5.3/blender.exe" -b --factory-startup -P tools/kaykit/kk_tools.py
or inside Blender after kk_made.py and kk_weapons.py: build_tools().
Layout = the kit weapons' (kk_weapons.py): grip at the origin, the haft along Blender +Z (= Godot +Y), the working end at the top;
a pick's point, an axe's edge, a shovel's face and a hoe's blade all face Blender +X (the way the chop swing strikes). Palette-atlas UVs
like every kk_made model (one cell per part, top light / bottom dark), exported to assets/models/env/kk_made/tool_<kind>_<tier>.gltf.
"""
import os, sys, math
import bpy

HERE = os.path.dirname(os.path.abspath(__file__)) if "__file__" in dir() else r"C:\Users\traec\Documents\GitHub\twin-realms\tools\kaykit"
for f in ("kk_made.py", "kk_weapons.py"):
    exec(open(os.path.join(HERE, f), encoding="utf-8-sig").read())


def scene():
    """kk_made.scene() needs a window; headless runs use the open scene."""
    sc = bpy.context.scene
    for o in list(sc.objects): bpy.data.objects.remove(o, do_unlink=True)
    for me in list(bpy.data.meshes):
        if me.users == 0: bpy.data.meshes.remove(me)
    return sc


# tier looks: head cell, second cell (bands, socket), haft cell, wrap cell, glow accent (None = none), head size factor
TIERS = {
    "wood":   dict(head="wood",  band="tan",   haft="dark", wrap="tan",   glow=None,   k=1.12),
    "stone":  dict(head="stone", band="tan",   haft="wood", wrap="tan",   glow=None,   k=1.08),
    "iron":   dict(head="iron",  band="steel", haft="wood", wrap="dark",  glow=None,   k=1.0),
    "runed":  dict(head="slate", band="gold",  haft="dark", wrap="navy",  glow="glow_cyan", k=1.04),
    "gilded": dict(head="gold",  band="cream", haft="wood", wrap="red",   glow=None,   k=0.98),
}


def haft(top, butt, r, t):
    cyl(r, top + butt, (0, 0, -butt), t["haft"], 8, 0.008)
    for i in range(3): cyl(r * 1.18, 0.022, (0, 0, -butt + 0.03 + i * 0.045), t["wrap"], 8, 0.0)   # grip wrap at the butt
    cyl(r * 1.3, 0.03, (0, 0, -butt - 0.005), t["band"], 8, 0.006)                                   # butt cap


def pickaxe(t):
    k = t["k"]; z = 0.6
    haft(z + 0.04, 0.16, 0.021, t)
    # the head: an arc across the haft top, point on +X, chisel (or a second point) on -X, drooping to both ends
    n = 8; up, dn = [], []
    for i in range(n + 1):
        u = -1 + 2 * i / n; x = u * 0.27 * k; droop = 0.09 * u * u
        w = (0.036 - 0.026 * abs(u) ** 1.2) * k
        up.append((x, z + w - droop)); dn.append((x, z - w - droop))
    up[-1] = (0.3 * k, z - 0.1)          # the point
    flat(dn + up[::-1], 0.04 * k, t["head"])
    box((0.07 * k, 0.06 * k, 0.1 * k), (0, 0, z - 0.06), t["band"], 0.012)      # the socket round the eye
    if t["glow"]: flat([(0.05, z - 0.005), (0.24 * k, z - 0.07), (0.24 * k, z - 0.05), (0.05, z + 0.012)], 0.046 * k, t["glow"])


def axe(t):
    k = t["k"]; z = 0.55
    haft(z + 0.09, 0.15, 0.021, t)
    # the blade on +X: a bearded edge flaring top and bottom
    flat([(0.02, z - 0.03), (0.1 * k, z - 0.05), (0.2 * k, z - 0.12 * k), (0.23 * k, z + 0.02), (0.2 * k, z + 0.15 * k), (0.1 * k, z + 0.1), (0.02, z + 0.08)], 0.026 * k, t["head"])
    box((0.075 * k, 0.05 * k, 0.13), (0, 0, z - 0.04), t["band"], 0.012)       # the eye
    box((0.05 * k, 0.045 * k, 0.07), (-0.05 * k, 0, z - 0.01), t["head"], 0.01)  # the poll behind
    if t["glow"]: flat([(0.17 * k, z - 0.07), (0.205 * k, z - 0.08), (0.215 * k, z + 0.11), (0.18 * k, z + 0.09)], 0.03 * k, t["glow"])


def shovel(t):
    k = t["k"]; z = 0.66
    haft(z, 0.12, 0.02, t)
    box((0.06, 0.16, 0.035), (0, 0, -0.12 - 0.035), t["band"], 0.012)           # the cross grip at the butt
    cyl(0.03, 0.08, (0, 0, z - 0.03), t["band"], 8, 0.01)                      # the socket
    # the blade: a plate across the haft (its face toward +X), rounded to a point at the top
    pts = [(-0.085 * k, 0), (0.085 * k, 0), (0.09 * k, 0.2 * k), (0.05 * k, 0.27 * k), (0, 0.3 * k), (-0.05 * k, 0.27 * k), (-0.09 * k, 0.2 * k)]
    o = flat([(x, z + 0.04 + y) for x, y in pts], 0.022, t["head"]); o.rotation_euler = (0, 0, math.pi / 2)
    if t["glow"]:
        g = flat([(-0.012, z + 0.1), (0.012, z + 0.1), (0.012, z + 0.28 * k), (-0.012, z + 0.28 * k)], 0.026, t["glow"]); g.rotation_euler = (0, 0, math.pi / 2)


def hoe(t):
    k = t["k"]; z = 0.74
    haft(z + 0.03, 0.14, 0.019, t)
    box((0.05, 0.045, 0.07), (0, 0, z - 0.05), t["band"], 0.01)               # the collar
    box((0.06, 0.03, 0.03), (0.04, 0, z - 0.01), t["band"], 0.008)            # the neck out to the blade
    # the blade: a flat plate out on +X, hanging down a little (it chops into the soil)
    flat([(0.06, z + 0.02), (0.08, z + 0.02), (0.2 * k, z - 0.04), (0.21 * k, z - 0.12 * k), (0.07, z - 0.1 * k), (0.06, z - 0.02)], 0.1 * k, t["head"])
    if t["glow"]: flat([(0.15 * k, z - 0.02), (0.19 * k, z - 0.05), (0.19 * k, z - 0.09), (0.15 * k, z - 0.07)], 0.104 * k, t["glow"])


KINDS = dict(pickaxe=pickaxe, axe=axe, shovel=shovel, hoe=hoe)


def build_tools(lay_out=True):
    global _parts
    scene(); done = []
    for kind, fn in KINDS.items():
        for tier, t in TIERS.items():
            _parts = []; fn(t); done.append(finish("tool_%s_%s" % (kind, tier)))
    if lay_out:
        for i, o in enumerate(done): o.location.x = (i % 5) * 0.7; o.location.y = (i // 5) * 0.7
    print("tools", len(done))
    return done


if bpy.app.background:
    build_tools()
