"""Block face atlas in the KayKit Block Bits look (docs/KAYKIT.md "Building blocks").

    uv run --with pillow --with numpy python tools/kaykit/block_atlas.py [--render] [--preview out.png]

1. Pack faces. The Block Bits look lives in the geometry (bevels, bricks, dimples, the wavy grass cap) over a
   gradient palette texture, so cutting the texture by UV gives only gradients. Each pack block is therefore rendered
   face-on in Blender (tools/kaykit/block_render.py: orthographic top / side / bottom, even sky light + a weak key from
   the upper left) into tools/kaykit/block_renders (made with --render, or when missing). Every render becomes one
   tile "<block>.<top|side|bottom>": transparent bevel corners filled, colours a little more saturated (the bright
   toy look), box-scaled to CELL px.
2. Painted faces for what the pack lacks: painted at the render size with the same light (height map -> normals ->
   sky + key), the same soft bevel rim and the same top-to-bottom palette fade, then scaled the same way. Names "p.<x>".
   Some are pack faces recoloured (coal / crystal ore, tan cloth, gold metal, bedrock, forest floor) or with a
   painted overlay (mossy bricks, rune stone, forge mouth).
3. Output: assets/textures/blocks_kaykit/atlas.png (16 tiles across) + data/block_atlas.json { "cell": px, "tiles": { name: [col, row] } }.
   The game (Blocks.cs KkTile) cuts each tile out as its own texture (no bleeding) and maps it per block face with
   data/blocks.json kaykit.tiles.
"""
import json
import math
import os
import subprocess
import sys

import numpy as np
from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
PACK = r"C:\Users\traec\Documents\GitHub\Assests\KayKit_BlockBits_1.0_FREE\KayKit_BlockBits_1.0_FREE\Assets\gltf"
BLENDER = r"C:\Program Files\Blender Foundation\Blender 5.3\blender.exe"
RENDERS = os.path.join(ROOT, "tools", "kaykit", "block_renders")
OUT = os.path.join(ROOT, "assets", "textures", "blocks_kaykit")
MAP = os.path.join(ROOT, "data", "block_atlas.json")   # in data/ so exports include it (export filter data/*.json)
S = 256          # paint / render size
CELL = 64        # tile size in the atlas
COLS = 16
SAT = 1.26       # saturation boost of every tile (richer colours 2026-12-04; the first bright toy look was 1.12)
DEEP = 1.12      # gamma on every tile: >1 deepens the midtones (less white mixed in); the first bright toy look was 1.0
CON = 1.06       # contrast around mid grey; the first bright toy look was 1.0
KEEP_ALPHA = {"glass"}   # pack blocks whose tiles keep their transparency

# ------------------------------------------------------------------ helpers
yy, xx = np.mgrid[0:S, 0:S].astype(np.float32)


def rgb(h):
    h = h.lstrip("#")
    return np.array([int(h[i:i + 2], 16) / 255 for i in (0, 2, 4)], np.float32)


def smooth(a, b, x):
    t = np.clip((x - a) / (b - a), 0, 1)
    return t * t * (3 - 2 * t)


def blur(a, r):
    """Box blur (wrapping), twice ~ gaussian."""
    for _ in range(2):
        for ax in (0, 1):
            c = np.cumsum(np.concatenate([a.take(range(-r - 1, 0), axis=ax), a, a.take(range(0, r), axis=ax)], axis=ax), axis=ax)
            n = a.shape[ax]
            a = (c.take(range(2 * r + 1, 2 * r + 1 + n), axis=ax) - c.take(range(0, n), axis=ax)) / (2 * r + 1)
    return a


def noise(scale, seed, sx=1.0, sy=1.0):
    """Smooth value noise 0..1 that tiles; scale = feature size in px (sx, sy stretch it)."""
    rng = np.random.default_rng(seed)
    gx, gy = max(1, int(S / (scale * sx))), max(1, int(S / (scale * sy)))
    g = rng.random((gy, gx)).astype(np.float32)
    g = np.tile(g, (3, 3))
    im = Image.fromarray((g * 255).astype(np.uint8)).resize((S * 3, S * 3), Image.BICUBIC)
    a = np.asarray(im, np.float32)[S:2 * S, S:2 * S] / 255
    return a


def edge_dist():
    return np.minimum(np.minimum(xx, S - 1 - xx), np.minimum(yy, S - 1 - yy))


def bevel(h, width=11, height=7):
    """The soft rounded rim every pack face has."""
    d = edge_dist()
    return h + height * smooth(0, width, d) - height


def shade(alb, h, ao_k=0.035, fade=(1.05, 0.93)):
    """Light a painted face like block_render.py: sky 0.62 (+ crevice shade) + key from the upper left."""
    gy, gx = np.gradient(h)
    n = np.stack([-gx, gy, np.ones_like(h)], -1)
    n /= np.linalg.norm(n, axis=-1, keepdims=True)
    L = np.array([-0.35, 0.55, 0.76], np.float32)
    L /= np.linalg.norm(L)
    ndl = np.clip(n @ L, 0, 1)
    ao = 1 - np.clip((blur(h, 6) - h) * ao_k, 0, 0.45)
    lit = 0.62 * ao + 0.50 * ndl
    g = fade[0] + (fade[1] - fade[0]) * (yy / (S - 1))
    out = alb * (lit * g)[..., None]
    return np.clip(out, 0, 1)


def flat(col):
    return np.broadcast_to(rgb(col), (S, S, 3)).copy()


def tone(alb, n, amt):
    return alb * (1 + (n - 0.5) * amt)[..., None]


def rects(rs, bev=6, depth=5):
    """Panels: id map and height (each rect raised with a rounded rim)."""
    ids = np.full((S, S), -1, np.int32)
    h = np.zeros((S, S), np.float32)
    for i, (x0, y0, x1, y1) in enumerate(rs):
        x0, y0, x1, y1 = int(x0), int(y0), int(x1), int(y1)
        sl = (slice(max(0, y0), min(S, y1)), slice(max(0, x0), min(S, x1)))
        d = np.minimum(np.minimum(xx[sl] - x0, x1 - 1 - xx[sl]), np.minimum(yy[sl] - y0, y1 - 1 - yy[sl]))
        ids[sl] = i
        h[sl] = depth * smooth(0, bev, d)
    return ids, h


def voronoi(pts):
    best1 = np.full((S, S), 1e9, np.float32)
    best2 = np.full((S, S), 1e9, np.float32)
    idx = np.zeros((S, S), np.int32)
    for i, (px, py) in enumerate(pts):
        for ox in (-S, 0, S):
            for oy in (-S, 0, S):
                d = np.hypot(xx - px - ox, yy - py - oy)
                closer = d < best1
                best2 = np.where(closer, best1, np.minimum(best2, d))
                idx = np.where(closer, i, idx)
                best1 = np.where(closer, d, best1)
    return best1, best2, idx


def jitter_pts(n, seed, jit=0.8):
    rng = np.random.default_rng(seed)
    c = S / n
    return [((i + 0.5 + (rng.random() - .5) * jit) * c, (j + 0.5 + (rng.random() - .5) * jit) * c) for j in range(n) for i in range(n)]


def per_id(ids, seed, lo=-0.08, hi=0.08):
    rng = np.random.default_rng(seed)
    v = rng.uniform(lo, hi, ids.max() + 2).astype(np.float32)
    return 1 + v[ids]


def lum(a):
    return a[..., 0] * .3 + a[..., 1] * .59 + a[..., 2] * .11


def recolor(img, mask, col, keep=0.75):
    """Recolour the masked pixels to col, keeping their light and shade (luminance relative to the mask's mean)."""
    l = lum(img)
    ref = max(1e-3, float(l[mask > .5].mean())) if (mask > .5).any() else 1
    r = (1 - keep) + keep * (l / ref)
    out = img.copy()
    new = rgb(col)[None, None, :] * r[..., None]
    m = np.clip(mask, 0, 1)[..., None]
    out = out * (1 - m) + np.clip(new, 0, 1) * m
    return out


# ------------------------------------------------------------------ pack faces
def ensure_renders(force):
    os.makedirs(RENDERS, exist_ok=True)
    gd = os.path.join(RENDERS, ".gdignore")
    if not os.path.exists(gd):
        open(gd, "w").close()
    names = sorted(f[:-5] for f in os.listdir(PACK) if f.endswith(".gltf"))
    missing = [n for n in names if not os.path.exists(os.path.join(RENDERS, n + "_side.png"))]
    if force or missing:
        subprocess.run([BLENDER, "-b", "--factory-startup", "-P", os.path.join(ROOT, "tools", "kaykit", "block_render.py"), "--",
                        PACK, RENDERS, str(S)] + ([] if force else missing), check=True)
    return names


def load_render(name, view):
    im = np.asarray(Image.open(os.path.join(RENDERS, f"{name}_{view}.png")).convert("RGBA").resize((S, S), Image.LANCZOS), np.float32) / 255
    c, a = im[..., :3].copy(), im[..., 3].copy()
    if name in KEEP_ALPHA:
        return c, a
    # fill the transparent bevel corners with the nearest face colour (grow the opaque part outwards)
    solid = (a > .6).astype(np.float32)
    acc = c * solid[..., None]
    w = solid.copy()
    for _ in range(24):
        if (w > 0).all():
            break
        acc2 = sum(np.roll(np.roll(acc, dy, 0), dx, 1) for dy in (-1, 0, 1) for dx in (-1, 0, 1))
        w2 = sum(np.roll(np.roll(w, dy, 0), dx, 1) for dy in (-1, 0, 1) for dx in (-1, 0, 1))
        grow = (w == 0) & (w2 > 0)
        acc[grow] = acc2[grow] / w2[grow][:, None]
        w[grow] = 1
    c = np.where(solid[..., None] > 0, c, acc * 0.92)   # a touch darker: the rim falls away
    return c, np.ones_like(a)


# ------------------------------------------------------------------ painted faces (all return (rgb, alpha) at S x S)
def t_cobble(seed=3, col="#a8acb4", mortar="#6e6a68"):
    f1, f2, idx = voronoi(jitter_pts(4, seed, 0.9))
    e = f2 - f1
    h = 9 * smooth(1, 20, e) + 2 * noise(18, seed)
    h = bevel(h, 10, 5)
    alb = flat(col) * per_id(idx, seed, -.1, .1)[..., None]
    alb = tone(alb, noise(10, seed + 1), .08)
    m = smooth(5, 2, e)[..., None]
    alb = alb * (1 - m) + rgb(mortar) * m
    return shade(alb, h), None


def t_planks(col="#d29a5c", seed=5, boards=4, vertical=False):
    rng = np.random.default_rng(seed)
    rs = []
    bh = S / boards
    for b in range(boards):
        cut = rng.uniform(.25, .75) * S
        y0, y1 = b * bh, (b + 1) * bh
        rs += [(-2, y0, cut, y1), (cut, y0, S + 2, y1)]
    ids, h = rects(rs, 7, 6)
    grain = noise(5, seed, sx=9, sy=0.35)
    alb = flat(col) * per_id(ids, seed, -.09, .09)[..., None]
    alb = tone(alb, grain, .16)
    h = h + grain * 1.2
    if vertical:
        alb, h = np.transpose(alb, (1, 0, 2)).copy(), h.T.copy()
    h = bevel(h, 9, 5)
    return shade(alb, h), None


def t_plaster(col="#f6e8cc", seed=7):
    n = noise(26, seed)
    h = bevel(2.0 * n, 11, 6)
    alb = tone(flat(col), noise(12, seed + 1), .05)
    return shade(alb, h, fade=(1.04, .95)), None


def t_roof(col="#e0663e", seed=9, rows=4, across=4, flatness=1.0, barrel=3.0):
    rh = S / rows
    row = (yy // rh).astype(np.int32)
    v = (yy - row * rh) / rh                      # 0 top .. 1 bottom of the row
    off = (row % 2) * (S / across / 2)
    tw = S / across
    col_i = ((xx + off) // tw).astype(np.int32) % across
    u = ((xx + off) % tw) / tw * 2 - 1            # -1..1 across a tile
    lip = 1 - u * u
    h = (10 * v + barrel * lip) * flatness
    # rounded bottom edge of each tile: the tile ends a little higher at its sides
    end = 1 - 0.18 * (u * u)
    h = np.where(v > end, h * 0.15, h)
    h -= 3 * smooth(0.06, 0.0, np.abs(u) - .94 + .06)   # gap between tiles
    ids = row * across + col_i
    alb = flat(col) * per_id(ids, seed, -.07, .07)[..., None]
    alb = alb * (1 - .25 * smooth(.25, 0, v))[..., None]   # shade under the row above
    h = bevel(h, 8, 4)
    return shade(alb, h), None


def t_thatch(col="#f0c463", seed=11):
    rows = 3
    rh = S / rows
    v = (yy % rh) / rh
    strands = noise(3, seed, sx=1, sy=12)
    strands2 = noise(5, seed + 3, sx=1, sy=7)
    h = 9 * v + 4 * strands + 2 * strands2
    alb = tone(flat(col), strands, .35)
    alb = alb * (1 - .3 * smooth(.22, 0, v))[..., None]
    h = bevel(h, 8, 4)
    return shade(alb, h), None


def t_ice(col="#a6e6ff", seed=13, alpha=0.8):
    h = bevel(1.5 * noise(30, seed), 12, 7)
    alb = flat(col)
    shine = smooth(.5, .9, np.abs(np.sin((xx + yy) / S * math.pi * 1.5 + .4)))
    alb = alb * (1 - shine[..., None] * .5) + shine[..., None] * .5 * np.array([1, 1, 1], np.float32)
    img = Image.new("L", (S, S), 0)
    d = ImageDraw.Draw(img)
    rng = np.random.default_rng(seed)
    for _ in range(3):
        x, y = rng.uniform(40, 216, 2)
        pts = [(x, y)]
        for _ in range(3):
            x += rng.uniform(-50, 50)
            y += rng.uniform(-50, 50)
            pts.append((x, y))
        d.line(pts, fill=255, width=3)
    crack = np.asarray(img, np.float32) / 255
    alb = alb * (1 - crack[..., None] * .35) + crack[..., None] * .35
    h -= crack * 2
    a = np.full((S, S), alpha, np.float32) + .18 * smooth(14, 0, edge_dist()) + crack * .15
    return shade(alb, h, fade=(1.06, .96)), np.clip(a, 0, 1)


def t_packed_ice(col="#b9dcf8", seed=15):
    f1, f2, idx = voronoi(jitter_pts(3, seed, 1.0))
    e = f2 - f1
    h = 4 * smooth(0, 10, e)
    alb = flat(col) * per_id(idx, seed, -.07, .07)[..., None]
    alb = tone(alb, noise(20, seed), .06)
    h = bevel(h, 11, 6)
    return shade(alb, h), None


def t_obsidian(seed=17):
    pts = jitter_pts(3, seed, 1.0)
    f1, f2, idx = voronoi(pts)
    rng = np.random.default_rng(seed)
    tilt = rng.uniform(-.35, .35, (len(pts), 2)).astype(np.float32)
    cx = np.array([p[0] for p in pts], np.float32)[idx]
    cy = np.array([p[1] for p in pts], np.float32)[idx]
    h = (xx - cx) * tilt[idx, 0] + (yy - cy) * tilt[idx, 1]
    e = f2 - f1
    h = h - 6 * smooth(4, 0, e)
    alb = flat("#3a2a58") * per_id(idx, seed, -.12, .12)[..., None]
    glint = smooth(.86, .92, noise(16, seed + 2))
    alb = alb + glint[..., None] * rgb("#9a6cff") * .55
    h = bevel(h, 10, 5)
    return shade(alb, h), None


def t_farmland(wet=False, seed=19):
    ridges = 4
    s = np.sin(yy / S * math.pi * ridges) ** 2
    h = 7 * s + 2 * noise(8, seed)
    col = "#7a4a2e" if wet else "#a0623c"
    alb = tone(flat(col), noise(7, seed + 1), .14)
    alb = alb * (0.82 + 0.25 * s)[..., None]
    if wet:
        alb = alb * np.array([.9, .95, 1.08], np.float32)
    h = bevel(h, 10, 5)
    return shade(alb, h), None


def scatter(n, seed, rmin, rmax, avoid_edge=10):
    rng = np.random.default_rng(seed)
    return [(rng.uniform(avoid_edge, S - avoid_edge), rng.uniform(avoid_edge, S - avoid_edge), rng.uniform(rmin, rmax), rng.uniform(.6, 1.0), rng.uniform(0, math.pi)) for _ in range(n)]


def blobs(items, sq=1.0):
    """Raised ellipses: (x, y, r, aspect, angle) -> height 0..1 and id."""
    h = np.zeros((S, S), np.float32)
    ids = np.full((S, S), -1, np.int32)
    for i, (x, y, r, asp, ang) in enumerate(items):
        dx, dy = xx - x, yy - y
        c, s = math.cos(ang), math.sin(ang)
        u, v = (dx * c + dy * s) / r, (-dx * s + dy * c) / (r * asp)
        d = np.sqrt(u * u + v * v)
        b = np.sqrt(np.clip(1 - d * d, 0, 1)) ** sq
        ids = np.where(b > h, i, ids)
        h = np.maximum(h, b)
    return h, ids


def t_path(rut=False, seed=21):
    alb = tone(flat("#e0b27a"), noise(10, seed), .1)
    pb, pid = blobs(scatter(16, seed, 9, 18), .6)
    h = 3.5 * pb + 1.5 * noise(14, seed + 1)
    stone = per_id(pid, seed, -.08, .08)[..., None] * rgb("#d6cbbb")
    m = smooth(0, .2, pb)[..., None]
    alb = alb * (1 - m) + stone * m
    if rut:
        r = np.minimum(np.abs(xx - S * .28), np.abs(xx - S * .72))
        g = smooth(16, 6, r)
        h = h * (1 - g) - 5 * g
        alb = alb * (1 - .28 * g)[..., None]
    h = bevel(h, 10, 5)
    return shade(alb, h), None


def t_forest_top(seed=23):
    alb = tone(flat("#4f9a3c"), noise(16, seed), .18)
    lb, lid = blobs(scatter(22, seed, 8, 15), .5)
    rng = np.random.default_rng(seed)
    cols = np.array([rgb(c) for c in ("#d9862e", "#b8582c", "#c9b240", "#7a5a2e", "#e0a040")])
    leafc = cols[rng.integers(0, len(cols), 64)][lid]
    m = smooth(0, .15, lb)[..., None]
    alb = alb * (1 - m) + leafc * m
    h = 2.5 * lb + 2 * noise(10, seed + 2)
    h = bevel(h, 10, 5)
    return shade(alb, h), None


GRASS = "#52ad46"   # the painted grass green (2026-12-06): the pack's grass was a flat neon 00d060 with no detail


def t_grass_top(col=GRASS, seed=47):
    """Grass top in the painted toy style (2026-12-06, the owner: 'make grass texture match the world's art style'): a clean warm green
    with soft painted clumps of blades (lighter tips, darker roots), a few tiny flowers, the same bevel and light as sand / dirt / stone."""
    alb = tone(flat(col), noise(22, seed), .08)
    rng = np.random.default_rng(seed)
    h = 1.2 * noise(18, seed + 1)
    # clumps: 3 blades fanned from a root, each a thin raised ellipse
    light, dark = rgb("#82cc60"), rgb("#3a8a38")
    blade_m = np.zeros((S, S), np.float32); tip = np.zeros((S, S), np.float32)
    for _ in range(14):
        cx, cy = rng.uniform(14, S - 14), rng.uniform(18, S - 14)
        for a in (-0.55, 0.0, 0.55):
            ang = -math.pi / 2 + a + rng.uniform(-.15, .15); ln = rng.uniform(9, 14)
            bx, by = cx + math.cos(ang) * ln * .5, cy + math.sin(ang) * ln * .5
            dx, dy = xx - bx, yy - by; c, s = math.cos(ang), math.sin(ang)
            u, v = (dx * c + dy * s) / ln * 2, (-dx * s + dy * c) / 2.2
            d = np.sqrt(u * u + v * v); b = np.clip(1 - d, 0, 1)
            blade_m = np.maximum(blade_m, smooth(0, .25, b)); tip = np.maximum(tip, smooth(0, .25, b) * np.clip(u * .5 + .5, 0, 1))
    alb = alb * (1 - blade_m[..., None]) + (dark * (1 - tip[..., None]) + light * tip[..., None]) * blade_m[..., None]
    h = h + 2.2 * blade_m
    # a few tiny flowers
    for col2 in ("#fff4a0", "#ffffff"):
        fb, _ = blobs(scatter(3, seed + len(col2), 2.5, 3.5, 20), .6)
        m = smooth(0, .2, fb)[..., None]
        alb = alb * (1 - m) + rgb(col2) * m; h = h + 1.5 * fb
    h = bevel(h, 10, 5)
    return shade(alb, h), None


def poly_items(n, seed, rmin, rmax, edge=26, gap=1.1):
    """n chunky polygon spots (x, y, r, angle, sides) that do not overlap and keep off the bevel."""
    rng = np.random.default_rng(seed)
    out = []
    for _ in range(n * 40):
        if len(out) >= n:
            break
        r = rng.uniform(rmin, rmax)
        x, y = rng.uniform(edge + r * .6, S - edge - r * .6), rng.uniform(edge + r * .6, S - edge - r * .6)
        if all(math.hypot(x - a, y - b) > (r + c) * gap for a, b, c, _, _ in out):
            out.append((x, y, r, rng.uniform(0, math.pi), int(rng.integers(5, 8))))
    return out


def poly_dist(x, y, r, ang, sides, stretch=1.0):
    """0 at the centre, 1 on the rim of a polygon (stretch > 1 = taller along y, for crystals); also the angle round the centre."""
    dx, dy = xx - x, (yy - y) / stretch
    d = np.zeros((S, S), np.float32)
    for k in range(sides):
        t = ang + k * 2 * math.pi / sides
        d = np.maximum(d, (dx * math.cos(t) + dy * math.sin(t)) / (r * math.cos(math.pi / sides)))
    return d, np.arctan2(dy, dx)


def t_ore(host, col, seed, n=4, rmin=22, rmax=34, hi=None):
    """Painted ore (2026-12-06): the host stone with chunky raised nuggets of the ore's own colour, a dark rim, a soft drop shadow and
    a light upper-left highlight: readable at a glance in the bright toy style."""
    c = rgb(col)
    hi = rgb(hi) if hi else np.clip(c * 1.35 + .12, 0, 1)
    dark = c * .5
    out = host.copy()
    shadow = np.zeros((S, S), np.float32)
    for (x, y, r, ang, sides) in poly_items(n, seed, rmin, rmax):
        d, _ = poly_dist(x, y, r, ang, sides)
        ds, _ = poly_dist(x + 3, y + 4, r, ang, sides)
        shadow = np.maximum(shadow, smooth(1.25, .9, ds))
        m = smooth(1.0, .9, d)
        h = smooth(1.0, .45, d) * 6 + 1.2 * noise(9, seed + int(x))
        lit = shade(np.broadcast_to(c, (S, S, 3)).copy(), h, fade=(1, 1))
        rim = smooth(.78, .97, d)[..., None]
        lit = lit * (1 - rim) + dark * rim
        gl = smooth(.55, .15, np.hypot((xx - (x - r * .35)) / r, (yy - (y - r * .35)) / r)) * (d < .8)
        lit = lit * (1 - gl[..., None] * .7) + hi * gl[..., None] * .7
        out = out * (1 - m[..., None]) + lit * m[..., None]
        shadow = shadow * (1 - m)
    out = out * (1 - .32 * shadow)[..., None]
    return np.clip(out, 0, 1), None


def t_gem(host, col, seed, n=3, rmin=20, rmax=30, sparkle=True):
    """Painted gem ore (2026-12-06): faceted crystals set in the host stone: a flat bright table in the middle, facets lit from the
    upper left, a dark rim, a white four-point sparkle on the first two."""
    c = rgb(col)
    out = host.copy()
    L = np.array([-0.45, -0.6, 0.66], np.float32)
    L /= np.linalg.norm(L)
    shadow = np.zeros((S, S), np.float32)
    rng = np.random.default_rng(seed + 9)
    for i, (x, y, r, ang, _) in enumerate(poly_items(n, seed, rmin, rmax, gap=1.25)):
        sides = 6
        st = rng.uniform(1.1, 1.45)
        d, a = poly_dist(x, y, r, ang, sides, st)
        ds, _ = poly_dist(x + 3, y + 4, r, ang, sides, st)
        shadow = np.maximum(shadow, smooth(1.25, .9, ds))
        m = smooth(1.0, .92, d)
        k = np.floor(((a - ang) % (2 * math.pi)) / (2 * math.pi / sides) + .5) % sides
        t = ang + k * 2 * math.pi / sides
        nn = np.stack([np.cos(t) * .75, np.sin(t) * .75, np.ones_like(t)], -1).astype(np.float32)
        nn /= np.linalg.norm(nn, axis=-1, keepdims=True)
        b = np.clip(nn @ L, 0, 1)
        table = smooth(.52, .46, d)
        b = b * (1 - table) + (.95 + .1 * (yy < y)) * table
        lit = c[None, None, :] * (.38 + .85 * b)[..., None]
        lit = np.clip(lit + np.clip(b - .9, 0, 1)[..., None] * 1.2, 0, 1)
        rim = smooth(.86, .99, d)[..., None]
        lit = lit * (1 - rim) + (c * .35)[None, None, :] * rim
        out = out * (1 - m[..., None]) + lit * m[..., None]
        shadow = shadow * (1 - m)
        if sparkle and i < 2:
            sx, sy = x - r * .25, y - r * .3 * st
            ax, ay = np.abs(xx - sx), np.abs(yy - sy)
            star = np.maximum(smooth(1.6, .4, ay) * smooth(r * .55, 0, ax), smooth(1.6, .4, ax) * smooth(r * .55, 0, ay))
            star = np.maximum(star, smooth(2.6, .8, np.hypot(ax, ay)))
            out = out * (1 - star[..., None]) + star[..., None]
    out = out * (1 - .35 * shadow)[..., None]
    return np.clip(out, 0, 1), None


def t_leaf(col="#46c048", seed=25):
    alb = tone(flat(col), noise(12, seed), .12)
    vein = smooth(4, 1.5, np.abs(xx - S / 2))
    for k in range(-3, 4):
        vy = S / 2 + k * 36
        vein = np.maximum(vein, smooth(3.5, 1.2, np.abs((yy - vy) + np.abs(xx - S / 2) * 0.55)) * (np.abs(xx - S / 2) < S * .38))
    h = bevel(-1.5 * vein + 1.5 * noise(20, seed), 10, 5)
    alb = alb * (1 - .22 * vein)[..., None]
    return shade(alb, h), None


def t_fruit(col, kind, seed=27):
    alb = tone(flat(col), noise(14, seed), .08)
    h = np.zeros((S, S), np.float32)
    if kind == "kernels":      # wheat ear: rows of grains
        items = [(x + (r % 2) * 16, 18 + r * 28, 13, .62, math.pi / 2) for r in range(9) for x in range(20, S, 32)]
        b, _ = blobs(items, .7)
        h = 4 * b
        alb = alb * (.78 + .3 * b)[..., None]
    elif kind == "ridges":     # carrot: horizontal rings
        s = np.sin(yy / S * math.pi * 7) ** 2
        h = 3 * s
        alb = alb * (.86 + .2 * s)[..., None]
    elif kind == "ribs":       # pumpkin: vertical ribs
        s = np.sin(xx / S * math.pi * 4) ** 2
        h = 6 * s
        alb = alb * (.8 + .25 * s)[..., None]
    elif kind == "dots":       # potato: eyes
        b, _ = blobs(scatter(9, seed, 5, 8), 1)
        h = 2 * noise(30, seed) - 2.5 * b
        alb = alb * (1 - .3 * b)[..., None]
    elif kind == "bumps":      # berries / petals: round bumps
        b, _ = blobs([(x, y, 26, 1, 0) for y in range(32, S, 64) for x in range(32 + (y // 64 % 2) * 32, S + 32, 64)], .8)
        h = 6 * b
        alb = alb * (.78 + .3 * b)[..., None]
        hl = smooth(.85, .98, b)
        alb = alb + hl[..., None] * .18
    h = bevel(h, 10, 5)
    return shade(alb, h), None


def t_flame(seed=29, base="#ff7a1a", core="#fff27a", dark=None):
    d = np.hypot(xx - S / 2, (yy - S * .58) * 1.15) / (S * .5)
    n = noise(22, seed)
    t = np.clip(1 - d + (n - .5) * .5, 0, 1)
    alb = rgb(base)[None, None] * (1 - t[..., None]) + rgb(core)[None, None] * t[..., None]
    if dark:
        m = smooth(.15, .05, t)[..., None]
        alb = alb * (1 - m) + rgb(dark) * m
    h = bevel(3 * t, 10, 4)
    return np.clip(shade(alb, h, ao_k=0, fade=(1.0, 1.0)) * 1.15, 0, 1), None


def t_embers(seed=31):
    ids, h = rects([(-2, 20, S + 2, 100), (-2, 150, S + 2, 230)], 14, 9)     # two logs
    alb = np.where((ids >= 0)[..., None], rgb("#5a3a24"), rgb("#2a1c16"))
    alb = tone(alb, noise(5, seed, sx=8, sy=.4), .25)
    eb, _ = blobs(scatter(18, seed, 8, 20, 4), .5)
    glow = smooth(.0, .6, eb) * smooth(.45, .7, noise(18, seed + 4))
    alb = alb * (1 - glow[..., None]) + glow[..., None] * rgb("#ffa030")
    hot = smooth(.6, .95, eb) * smooth(.5, .7, noise(18, seed + 4))
    alb = alb + hot[..., None] * rgb("#ffe680") * .6
    h = bevel(h + 2 * eb, 10, 4)
    return np.clip(shade(alb, h), 0, 1), None


def t_door(col="#c88a52", seed=33):
    rs = [(x, -2, x + S / 3, S + 2) for x in (0, S / 3, 2 * S / 3)]
    ids, h = rects(rs, 7, 6)
    grain = noise(5, seed, sx=.35, sy=9)
    alb = tone(flat(col) * per_id(ids, seed, -.08, .08)[..., None], grain, .16)
    nails, _ = blobs([(x, y, 6, 1, 0) for x in (S / 6, S / 2, 5 * S / 6) for y in (30, S - 30)], .8)
    alb = alb * (1 - nails[..., None] * .8) + nails[..., None] * .8 * rgb("#5c5c66")
    h = bevel(h + grain + 2 * nails, 9, 5)
    return shade(alb, h), None


def t_iron_door(seed=35):
    ids, h = rects([(10, 10, S / 2 - 3, S - 10), (S / 2 + 3, 10, S - 10, S - 10)], 9, 5)
    alb = tone(flat("#b4bcc8") * per_id(ids, seed, -.05, .05)[..., None], noise(20, seed), .06)
    alb = np.where((ids < 0)[..., None], rgb("#6c7280"), alb)
    riv, _ = blobs([(x, y, 8, 1, 0) for x in (28, S / 2 - 22, S / 2 + 22, S - 28) for y in (28, S / 2, S - 28)], .7)
    alb = alb * (1 - riv[..., None] * .5) + riv[..., None] * .5 * rgb("#e2e6ee")
    h = bevel(h + 3 * riv, 9, 5)
    return shade(alb, h), None


def t_crafting_top(seed=37):
    # light board with a darker frame and a 2 x 2 work grid
    ids, h = rects([(18, 18, S / 2 - 3, S / 2 - 3), (S / 2 + 3, 18, S - 18, S / 2 - 3), (18, S / 2 + 3, S / 2 - 3, S - 18), (S / 2 + 3, S / 2 + 3, S - 18, S - 18)], 6, 3)
    grain = noise(5, seed, sx=9, sy=.35)
    alb = np.where((ids >= 0)[..., None], rgb("#f0c286"), rgb("#9a5e34"))
    alb = tone(alb * per_id(ids, seed, -.05, .05)[..., None], grain, .14)
    h = bevel(h + grain, 10, 5)
    return shade(alb, h), None


def t_alchemy_top(seed=39):
    r = np.hypot(xx - S / 2, yy - S / 2)
    ring = smooth(5, 2, np.abs(r - S * .34)) + smooth(4, 1.5, np.abs(r - S * .2))
    tri = np.zeros((S, S), np.float32)
    img = Image.new("L", (S, S), 0)
    d = ImageDraw.Draw(img)
    pts = [(S / 2 + S * .34 * math.cos(a), S / 2 + S * .34 * math.sin(a)) for a in (-math.pi / 2, math.pi / 6, 5 * math.pi / 6)]
    d.line(pts + [pts[0]], fill=255, width=6)
    tri = np.asarray(img, np.float32) / 255
    rune = np.clip(ring + tri, 0, 1)
    alb = tone(flat("#7d58c8"), noise(18, seed), .1)
    alb = alb * (1 - rune[..., None]) + rune[..., None] * rgb("#e8c8ff")
    h = bevel(-2 * rune + noise(20, seed), 10, 5)
    return shade(alb, h), None


def t_grill(seed=41):
    bars = ((yy // (S / 6)) % 2 == 0)
    ids, h = rects([(14, y, S - 14, y + S / 6) for y in np.arange(0, S, S / 3)], 6, 6)
    under = tone(flat("#3a2c28"), noise(12, seed), .3)
    ember = smooth(.55, .75, noise(14, seed + 1))
    under = under * (1 - ember[..., None]) + ember[..., None] * rgb("#ff8a30")
    alb = np.where((ids >= 0)[..., None], rgb("#5a5e66"), under)
    h = bevel(h, 10, 5)
    return shade(alb, h), None


def t_stick(seed=43):
    grain = noise(4, seed, sx=.35, sy=10)
    alb = tone(flat("#9a6234"), grain, .25)
    h = bevel(grain * 2, 8, 4)
    return shade(alb, h), None


# -------- overlays / recolours of pack faces
def moss_over(img, seed, amount):
    n = noise(40, seed) * .75 + noise(12, seed + 1) * .25
    bias = amount + .3 * (1 - yy / S)             # more moss near the top
    m = smooth(.56, .48, n - bias)
    mh = 3 * noise(6, seed + 2) + 3 * m
    malb = tone(flat("#5cbf3a"), noise(6, seed + 3), .2)
    moss = shade(malb, bevel(mh, 10, 5))
    a = smooth(0, .3, m)[..., None]
    return img * (1 - a) + moss * a


def glyph_over(img, col_in="#d6a8ff", col_rim="#4a2a6a", seed=45):
    im = Image.new("L", (S, S), 0)
    d = ImageDraw.Draw(im)
    c = S / 2
    d.line([(c, 40), (c, S - 40)], fill=255, width=14)
    d.line([(c, 80), (c - 50, 120)], fill=255, width=12)
    d.line([(c, 120), (c + 50, 160)], fill=255, width=12)
    d.line([(c - 50, S - 70), (c, S - 40), (c + 50, S - 70)], fill=255, width=12)
    m = np.asarray(im, np.float32) / 255
    rim = np.clip(blur(m, 3) * 2.2, 0, 1)
    g = 0.75 + 0.25 * (1 - yy / S)
    out = img * (1 - rim[..., None] * .7) + rim[..., None] * .7 * rgb(col_rim)
    out = out * (1 - m[..., None]) + m[..., None] * (rgb(col_in) * g[..., None])
    return np.clip(out, 0, 1)


def mouth_over(img):
    # an arched fire mouth in the lower middle of a brick face
    cx, top, bot, half = S / 2, S * .42, S * .86, S * .25
    arch = np.where(yy < top + half * .6, np.hypot(xx - cx, (yy - (top + half * .6)) * 1.0) < half, np.abs(xx - cx) < half) & (yy > top) & (yy < bot)
    m = blur(arch.astype(np.float32), 2)
    rim = np.clip(blur(m, 5) * 1.6 - m, 0, 1)
    fire = np.clip((yy - top) / (bot - top), 0, 1)
    f = rgb("#ff6a14")[None, None] * (1 - fire[..., None]) + rgb("#ffe060")[None, None] * fire[..., None]
    f = f * (0.55 + 0.45 * noise(10, 51))[..., None]
    out = img * (1 - rim[..., None] * .6)
    return np.clip(out * (1 - m[..., None]) + f * m[..., None], 0, 1)


def t_crystal(col, seed):
    """A glowing crystal face: faceted cells (voronoi), each a little brighter or darker, pale edges between the facets."""
    d1, d2, idx = voronoi(jitter_pts(3, seed, .9))
    edge = smooth(0, 9, d2 - d1)
    h = bevel(edge * 6 + per_id(idx, seed, -.4, .4) * 5, 12, 8)
    alb = flat(col) * per_id(idx, seed + 1, -.2, .22)[..., None]
    alb = alb * (.78 + .22 * edge)[..., None] + (1 - edge)[..., None] * rgb("#ffffff") * .4
    return shade(np.clip(alb, 0, 1), h), None


def t_cage(seed=71):
    """The monster spawner: dark iron bars on a grid, see-through between them (alpha)."""
    bars = np.zeros((S, S), np.float32)
    n, w = 4, 18
    for i in range(n + 1):
        c = i * (S - 1) / n
        bars = np.maximum(bars, smooth(w / 2 + 2, w / 2 - 2, np.abs(xx - c)))
        bars = np.maximum(bars, smooth(w / 2 + 2, w / 2 - 2, np.abs(yy - c)))
    alb = flat("#8a8ea4") * (.8 + .4 * noise(12, seed))[..., None]
    return shade(alb, bars * 8), np.clip(bars * 1.2, 0, 1)


# ------------------------------------------------------------------ build
def finish(c, a=None):
    c = np.clip(c, 0, 1)
    l = lum(c)[..., None]
    c = np.clip(l + (c - l) * SAT, 0, 1)
    c = np.clip((c ** DEEP - .5) * CON + .5, 0, 1)
    if a is None:
        a = np.ones(c.shape[:2], np.float32)
    im = Image.fromarray((np.dstack([c, a]) * 255 + .5).astype(np.uint8), "RGBA")
    return im.resize((CELL, CELL), Image.BOX)


def main():
    force = "--render" in sys.argv
    preview = sys.argv[sys.argv.index("--preview") + 1] if "--preview" in sys.argv else None
    names = ensure_renders(force)
    tiles = {}
    pack = {}
    for n in names:
        for v in ("top", "side", "bottom"):
            c, a = load_render(n, v)
            pack[f"{n}.{v}"] = c
            tiles[f"{n}.{v}"] = finish(c, a if n in KEEP_ALPHA else None)

    # glass: the frame stays visible, the pane is see-through
    gc, ga = load_render("glass", "side")
    ed = edge_dist()
    ga2 = np.clip(.35 + .55 * smooth(26, 14, ed) + .25 * smooth(.08, .2, lum(gc) - lum(gc).mean()), 0, 1)
    gc2 = gc * .3 + rgb("#e2f6ff") * .7
    for v in ("top", "side", "bottom"):
        tiles[f"glass.{v}"] = finish(gc2, ga2)

    P = {}
    P["cobble"] = t_cobble()
    P["planks"] = t_planks()
    P["planks_dark"] = t_planks("#8a5634", 6)
    P["planks_party"] = t_planks("#9a6ad0", 8)
    P["plaster"] = t_plaster()
    P["roof"] = t_roof()
    P["slate"] = t_roof("#7c8ca8", 12, rows=5, across=3, flatness=.55, barrel=0)
    P["thatch"] = t_thatch()
    P["ice"] = t_ice()
    P["packed_ice"] = t_packed_ice()
    P["obsidian"] = t_obsidian()
    P["farmland"] = t_farmland()
    P["farmland_wet"] = t_farmland(True)
    P["path"] = t_path()
    P["path_rut"] = t_path(True)
    P["forest_top"] = t_forest_top()
    P["leaf"] = t_leaf()
    P["leaf_dark"] = t_leaf("#2f9a52", 26)
    P["leaf_pale"] = t_leaf("#7cc0a8", 28)
    P["wheat"] = t_fruit("#ffd24a", "kernels")
    P["carrot"] = t_fruit("#ff8a2a", "ridges")
    P["potato"] = t_fruit("#e0b070", "dots")
    P["pumpkin"] = t_fruit("#ff8c1e", "ribs")
    P["berry"] = t_fruit("#ee2a5a", "bumps")
    P["flax"] = t_fruit("#7aa6ff", "bumps", 29)
    P["sunleaf"] = t_fruit("#ffe63a", "bumps", 30)
    P["moonpetal"] = t_fruit("#c88aff", "bumps", 31)
    P["flame"] = t_flame()
    P["embers"] = t_embers()
    P["stick"] = t_stick()
    P["door"] = t_door()
    P["door_dark"] = t_door("#8a5634", 34)
    P["door_iron"] = t_iron_door()
    P["crafting_top"] = t_crafting_top()
    P["alchemy_top"] = t_alchemy_top()
    P["grill"] = t_grill()

    # recoloured / overlaid pack faces
    gold = {v: pack[f"stone_with_gold.{v}"] for v in ("top", "side", "bottom")}
    for v, g in gold.items():
        m = smooth(.18, .32, g[..., 0] - g[..., 2])
        P[f"coal_ore.{v}"] = (recolor(g, m, "#34343c", .55), None)
        P[f"crystal_ore.{v}"] = (np.clip(recolor(g, m, "#b88cff", .8) * 1.05, 0, 1), None)
    for v in ("top", "side", "bottom"):
        P[f"bedrock.{v}"] = (np.clip((pack[f"stone_dark.{v}"] - .5) * 1.25 + .5, 0, 1) * .62 * np.array([1, .96, 1.05], np.float32), None)
        P[f"mossy_bricks.{v}"] = (moss_over(pack[f"bricks_A.{v}"], 61 + len(v), -.06 if v == "top" else -.2 if v == "side" else -.34), None)
        y = pack[f"colored_block_yellow.{v}"]
        P[f"cloth_tan.{v}"] = (recolor(y, np.ones((S, S), np.float32), "#ecd2a2", .8), None)
        sy = pack[f"striped_block_yellow.{v}"]
        P[f"awning_tan.{v}"] = (recolor(sy, np.ones((S, S), np.float32), "#ecd2a2", .9), None)
        P[f"metal_gold.{v}"] = (recolor(pack[f"metal.{v}"], np.ones((S, S), np.float32), "#ffc840", .85), None)
    gs = pack["dirt_with_grass.side"]
    gm = smooth(.08, .2, gs[..., 1] - gs[..., 0])
    P["forest.side"] = (recolor(gs, gm, "#6c9a36", .8), None)
    P["rune.side"] = (glyph_over(pack["stone_dark.side"]), None)
    P["forge.side"] = (mouth_over(pack["bricks_B.side"]), None)

    # mining (2026-12-05, data/blocks_mining.json): ores and gem ores recoloured from the gold-in-stone faces (gem ores on darker
    # stone with bright stones), glowing crystal blocks, the monster spawner's iron cage. Appended last: the cells above never move.
    ores = {"copper_ore": "#e8783a", "silver_ore": "#eef4fa", "mithril_ore": "#6ff0ff", "adamant_ore": "#c05aff"}
    gems = {"ruby_ore": "#ff2a44", "sapphire_ore": "#3a6cff", "emerald_ore": "#22e070", "topaz_ore": "#ffb21e", "diamond_ore": "#e6ffff", "onyx_ore": "#8a4ad8"}
    for v, g in gold.items():
        m = smooth(.18, .32, g[..., 0] - g[..., 2])
        for k, col in ores.items():
            P[f"{k}.{v}"] = (np.clip(recolor(g, m, col, .78) * 1.04, 0, 1), None)
        for k, col in gems.items():
            o = recolor(g, m, col, .9)
            o = o * (1 - m[..., None]) * np.array([.62, .6, .66], np.float32) + np.clip(o * 1.25, 0, 1) * m[..., None]
            P[f"{k}.{v}"] = (np.clip(o, 0, 1), None)
    for k, col in {"cyan": "#5ff0ff", "violet": "#b47aff", "rose": "#ff6ab4", "amber": "#ffb43a", "green": "#5aff8a"}.items():
        P[f"crystal_{k}"] = t_crystal(col, 80 + len(k))
    P["cage"] = t_cage()
    # painted grass (2026-12-06): the top, and the side with the pack's wavy cap recoloured to the same green
    P["grass_top"] = t_grass_top()
    P["grass.side"] = (recolor(gs, gm, GRASS, .8), None)
    # painted ores and gems (2026-12-06): host stone + chunky nuggets / faceted crystals of their own colour ("ore2_" / "gem2_" tiles;
    # the older recoloured "p.<ore>" tiles above stay in their cells). Deep ores and gems sit in the dark stone.
    ores2 = {"coal_ore": ("stone", "#2e2e36", "#6a6a78"), "copper_ore": ("stone", "#e8783a", None), "iron_ore": ("stone", "#d89a74", "#f6d2b8"),
             "silver_ore": ("stone", "#c8d6e6", "#ffffff"), "gold_ore": ("stone", "#ffc72e", "#fff2a0"),
             "mithril_ore": ("stone_dark", "#5fe6ff", "#d8ffff"), "adamant_ore": ("stone_dark", "#b65aff", "#f0d0ff")}
    gems2 = {"crystal_ore": "#b88cff", "ruby_ore": "#ff2a48", "sapphire_ore": "#3a72ff", "emerald_ore": "#22d470", "topaz_ore": "#ffb21e",
             "diamond_ore": "#c8faff", "onyx_ore": "#7446d0"}
    for j, (k, (host, col, hi)) in enumerate(ores2.items()):
        for vi, v in enumerate(("top", "side", "bottom")):
            P[f"ore2_{k}.{v}"] = t_ore(pack[f"{host}.{v}"], col, 300 + j * 7 + vi, hi=hi)
    for j, (k, col) in enumerate(gems2.items()):
        for vi, v in enumerate(("top", "side", "bottom")):
            P[f"gem2_{k}.{v}"] = t_gem(pack[f"stone_dark.{v}"] * .9, col, 400 + j * 7 + vi)

    for k, (c, a) in P.items():
        tiles["p." + k] = finish(c, a)

    order = list(tiles)
    rows = (len(order) + COLS - 1) // COLS
    atlas = Image.new("RGBA", (COLS * CELL, rows * CELL), (0, 0, 0, 0))
    cells = {}
    for i, k in enumerate(order):
        c, r = i % COLS, i // COLS
        atlas.paste(tiles[k], (c * CELL, r * CELL))
        cells[k] = [c, r]
    os.makedirs(OUT, exist_ok=True)
    atlas.save(os.path.join(OUT, "atlas.png"))
    with open(MAP, "w", encoding="utf-8") as f:
        json.dump({"_help": "made by tools/kaykit/block_atlas.py: tile name -> [column, row]; cell = px per tile", "cell": CELL, "cols": COLS, "tiles": cells}, f, indent=1)
    print(f"atlas: {len(order)} tiles ({len(P)} painted), {atlas.size[0]}x{atlas.size[1]}")
    if preview:
        big = atlas.resize((atlas.size[0] * 2, atlas.size[1] * 2), Image.NEAREST)
        bg = Image.new("RGBA", big.size, (60, 60, 70, 255))
        bg.alpha_composite(big)
        bg.save(preview)


if __name__ == "__main__":
    main()
