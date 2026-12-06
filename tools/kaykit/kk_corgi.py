"""The Corgi (Twin Realms, 2026-12-06): a very cute black-and-white chibi corgi in the blocky toy style of kk_creatures.py.

Run headless (never the interactive Blender the owner may be using):
    "C:\\Program Files\\Blender Foundation\\Blender 5.3\\blender.exe" -b --factory-startup -P tools/kaykit/kk_corgi.py -- [--png]

Writes assets/models/creatures_kk/a_corgi.glb (data/creatures.json "corgi" loads it through CreatureModel.BuildKk) and, with --png,
check pictures to tools/kaykit/creature_renders/a_corgi.png (three-quarter) and a_corgi_front.png (face).

Big head, big shiny eyes (two glints each), stubby legs, a fluffy butt with white pants, big upright ears with pink insides, a little
fluffy tail. Black back and head; white muzzle, blaze, chest ruff, belly, legs and paws; brown (fawn) eyebrow spots and cheeks; a pink
tongue tip (the "blep") on the jaw.

The parts hang on empties named after CreatureModel's pivots (root, body, hipFL / kneeFL ..., neck, head, jaw, earL / earR, tail0,
tail1; marker empties bite and saddle), so the game's procedural gait moves them, and Corgi.cs layers its own poses on top (sit, lie
down and sleep, wag, bark, eat, the happy hop and the cutscene's grab / shake / throw / devour) by turning the same pivots.
Blender +Y = the game's forward (-Z); feet on z = 0.
"""
import os, sys

REPO = r"C:\Users\traec\Documents\GitHub\twin-realms"
ns = {"__name__": "kk_creatures_lib"}
exec(open(os.path.join(REPO, "tools", "kaykit", "kk_creatures.py"), encoding="utf-8").read(), ns)
from mathutils import Vector

Kit, reset, PS, FRONT = ns["Kit"], ns["reset"], ns["PS"], ns["FRONT"]

# colour keys of the shared pixel atlas (kk_creatures.COL)
BLACK, WHITE, BROWN, PINK, NOSE, TOE = "black", "snow", "fawn", "rose", "ink", "ash"


def build(png):
    reset(); K = Kit()
    # ---- body: long, low, round-ish; a bubble butt at the back
    legH = .108; lr = .056   # stubby (shorter for the baby look)
    rx, bl, rz = .16, .24, .14
    bz = legH + rz * 1.0
    PS[0] = .044
    K.pivot("root", None, (0, 0, 0)); K.pivot("body", "root", (0, 0, bz))
    K.box("body", (0, 0, bz), (rx, bl, rz), BLACK)
    K.box("body", (0, -bl * .78, bz + rz * .04), (rx * 1.08, bl * .3, rz * 1.06), BLACK)               # the fluffy butt
    K.box("body", (0, -bl * .02, bz - rz * .72), (rx * 1.012, bl * .86, rz * .3), WHITE)               # white belly
    K.box("body", (0, bl * .9, bz - rz * .08), (rx * .92, bl * .22, rz * .86), WHITE)                   # chest ruff, proud of the front
    K.box("body", (0, bl * 1.08, bz - rz * .22), (rx * .72, bl * .12, rz * .66), WHITE)                 # the ruff's fluffy front
    K.box("body", (0, bl * 1.2, bz - rz * .4), (rx * .46, bl * .08, rz * .42), WHITE)                   # ... and its fluffiest tuft
    for sx in (-1, 1):
        K.box("body", (sx * rx * .8, bl * 1.0, bz - rz * .3), (rx * .26, bl * .1, rz * .5), WHITE)      # fluff spilling round the sides
    for sx in (-1, 1):
        K.box("body", (sx * rx * .52, -bl * 1.03, bz - rz * .28), (rx * .5, bl * .16, rz * .68), WHITE)  # the white "pants" on the butt
    K.box("body", (0, -bl * 1.09, bz - rz * .02), (rx * .2, bl * .06, rz * .5), WHITE)                  # fluff between them
    # ---- legs (children of root): stubby white columns with a paw and two toe lines
    for nm, sx, y in (("FL", -1, bl - lr * 1.5), ("FR", 1, bl - lr * 1.5), ("HL", -1, -bl + lr * 1.7), ("HR", 1, -bl + lr * 1.7)):
        x = sx * (rx - lr * 1.02)
        hip = (x, y, legH); K.pivot("hip" + nm, "root", hip)
        kn = (x, y, legH * .5); K.pivot("knee" + nm, "hip" + nm, kn)
        K.seg("hip" + nm, (x, y, legH + rz * .45), kn, lr, lr, WHITE)
        fh = lr * .62
        K.seg("knee" + nm, kn, (x, y, fh), lr * .97, lr * .97, WHITE, ov=.05)
        K.box("knee" + nm, (x, y + lr * .18, fh / 2), (lr * 1.1, lr * 1.25, fh / 2), WHITE)
        for dx in (-.36, .36):
            K.box("knee" + nm, (x + dx * lr, y + lr * 1.44, fh * .45), (lr * .05, lr * .03, fh * .36), TOE)
    # ---- neck and the big head
    front = Vector((0, bl * .74, bz + rz * .35)); K.pivot("neck", "body", front)
    hp = front + Vector((0, .05, .1))
    K.seg("neck", front - Vector((0, .03, 0)), hp, .1, .1, BLACK, ov=.1)
    K.pivot("head", "neck", hp)
    hr, hl, hh = .205, .168, .182   # a big baby head
    hc = hp + Vector((0, .06, .1)); fy = hc.y + hl
    K.box("head", hc, (hr, hl, hh), BLACK)
    K.box("head", (0, fy + .004, hc.z + hh * .1), (.034, .004, hh * .86), WHITE)                        # the blaze up the face
    K.box("head", (0, hc.y + hl * .3, hc.z + hh + .004), (.034, hl * .72, .004), WHITE)                  # ... and over the crown
    K.box("head", (0, fy + .003, hc.z - hh * .56), (hr * .62, .004, hh * .44), WHITE)                    # white lower face
    sl, sw, sh = .09, .108, .066
    mz = Vector((0, fy + sl / 2, hc.z - hh + sh + .01))
    K.box("head", mz, (sw, sl / 2, sh), WHITE)                                                           # muzzle
    K.box("head", (0, fy + sl + .004, mz.z + sh * .5), (.042, .014, .024), NOSE)                         # a big button nose
    K.box("head", (0, fy + sl + .002, mz.z - sh * .2), (.006, .004, sh * .32), NOSE)                     # the mouth line
    K.marks["bite"] = ("head", Vector((0, fy + sl * .9, mz.z)))
    K.pivot("jaw", "head", Vector((0, fy - .02, mz.z - sh)))
    K.box("jaw", (0, fy + sl * .45, mz.z - sh - .018), (sw * .86, sl * .45, .018), WHITE)
    K.box("jaw", (0, fy + sl * .5, mz.z - sh + .004), (sw * .42, sl * .32, .006), "pink")                 # the tongue (seen when the jaw opens)
    K.box("jaw", (0, fy + sl * .86, mz.z - sh - .026), (.024, .012, .02), "pink")                        # the blep
    # big glossy eyes, low and wide (baby proportions): big glints and a soft lower lid line make them read on black fur (a full rim read as glasses)
    # (the same side on both: one light). Tricolour brow spots: a separate rounded tan block above each eye, tilted up toward the middle.
    es, ex, ez, d = .15, .112, hc.z + .028, .006
    for sx in (-1, 1):
        x = sx * ex
        K.box("head", (x, fy + d * 1.6, ez), (es * .43, d, es / 2), "black", mat="eye")                    # a little taller than wide: rounder-looking
        K.box("head", (x, fy + d * 1.2, ez - es / 2 - .006), (es * .3, d * .5, .005), "charcoal")          # a soft lower lid line so it reads on black
        K.box("head", (x - sx * es * .14, fy + d * 2.9, ez + es * .16), (es * .15, d * .6, es * .15), WHITE)   # big glint, toward the middle
        K.box("head", (x + sx * es * .2, fy + d * 2.9, ez - es * .24), (es * .07, d * .6, es * .07), WHITE)   # small glint
        bc = Vector((sx * (ex - .006), fy + .006, ez + es / 2 + .042))
        ax = (1, 0, -sx * .42)                                                                              # inner end higher
        K.box("head", bc, (.006, .03, .016), BROWN, axis=ax)                                               # the brow spot
        K.box("head", bc, (.008, .022, .022), BROWN, axis=ax)                                              # ... rounded (a fatter middle)
        K.box("head", (sx * (ex + .012), fy + .004, ez - es * .62), (.034, .004, .018), PINK)              # pink blush below the eye
        K.box("head", (sx * (hr + .003), hc.y + hl * .55, ez - es * .45), (.004, .03, .024), BROWN)       # tan on the cheek's side    # big upright ears, pink inside
    for sx, nm in ((-1, "earL"), (1, "earR")):
        base = Vector((sx * hr * .58, hc.y - hl * .12, hc.z + hh * .92)); K.pivot(nm, "head", base)
        tip = base + Vector((sx * .045, -.012, .2))
        K.seg(nm, base, tip, .074, .03, BLACK, rz=.028, ov=.1)                                              # (a wider tip: rounder)
        K.box(nm, tip + Vector((0, 0, -.004)), (.022, .02, .014), BLACK, axis=(0, 1, 0))                      # the rounded tip cap
        K.seg(nm, base + Vector((0, .024, .03)), tip + Vector((-sx * .004, .02, -.045)), .044, .016, PINK, rz=.008, ov=.05)
    # a little fluffy tail: black stub, white tip
    t0 = Vector((0, -bl * 1.08, bz + rz * .62)); K.pivot("tail0", "body", t0)
    t1 = t0 + Vector((0, -.06, .05)); K.seg("tail0", t0, t1, .05, .05, BLACK, ov=.15)
    K.pivot("tail1", "tail0", t1)
    K.box("tail1", t1 + Vector((0, -.025, .02)), (.04, .035, .04), WHITE)
    K.marks["saddle"] = ("root", Vector((0, -.02, bz + rz)))
    ns["_emit_animal"](K, "corgi", False)
    if png:
        import bpy
        em = bpy.data.materials.get("KK_Eye")
        if em: em.diffuse_color = (0.004, 0.003, 0.005, 1)   # the check picture shows the eyes as the game draws them (creatures.json corgi eye #0c0a0e, linear)
        FRONT[0] = 1.0; ns["render"]("a_corgi")
        FRONT[0] = 4.0; ns["render"]("a_corgi_front")


if __name__ == "__main__":
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    build("--png" in argv)
    print("[kk_corgi] made a_corgi")
