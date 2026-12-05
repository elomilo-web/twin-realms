"""KayKit-style ground textures (bright chibi toy look since 2026-12-04; --dark = the old "made darker" colours): flat palette colours with only soft, large blotches, flat normals, white AO.
Writes assets/textures/terrain_kaykit/<layer>_{col,nrm,ao}.jpg (the same layers as assets/textures/terrain), used when
data/look.json terrain._set = "terrain_kaykit".
    uv run --with pillow --with numpy python tools/kaykit/terrain_gen.py
"""
from pathlib import Path
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "assets/textures/terrain_kaykit"
S = 512
# layer -> (base hex, blotch strength, second hex blended in by the blotches)
# Richer colours (2026-12-04, "less pastel, deeper, more contrast"): deeper saturated greens, warmer earth paths, mid stones.
# The first bright-toy set is PASTEL (--pastel), the old "made darker" set is DARK (--dark).
LAYERS = {
    "grass": ("4ea83a", 0.12, "62b844"), "meadow": ("72ac3e", 0.12, "90ac46"), "forest": ("37823a", 0.14, "4c7a30"),
    "gravel": ("9e927e", 0.10, "8c826e"), "path": ("c08a50", 0.10, "a87442"), "rock": ("94908c", 0.10, "84808c"),
    "sand": ("ecc87a", 0.08, "deb866"), "snow": ("eef4ff", 0.06, "d6e0f4"), "cobble": ("9e968a", 0.10, "8a8278"),
}
PASTEL = {
    "grass": ("6cbd48", 0.10, "84cc54"), "meadow": ("8cc252", 0.12, "aac45c"), "forest": ("4f9a3e", 0.12, "64903c"),
    "gravel": ("b4aa98", 0.08, "a49c8a"), "path": ("d0a46c", 0.08, "c0925a"), "rock": ("aaa6a2", 0.08, "9a96a0"),
    "sand": ("f2da9a", 0.06, "e8cc86"), "snow": ("f4f8ff", 0.05, "e2eaf8"), "cobble": ("b4aca2", 0.08, "a29a90"),
}
if "--pastel" in __import__("sys").argv: LAYERS = PASTEL
DARK = {
    "grass": ("4c6638", 0.10, "56703c"), "meadow": ("5a6a3a", 0.12, "6a6444"), "forest": ("3c4a2e", 0.12, "4a4632"),
    "gravel": ("66645e", 0.08, "5a5852"), "path": ("6e5a44", 0.08, "62503c"), "rock": ("64625c", 0.08, "56544e"),
    "sand": ("968866", 0.06, "8a7c5c"), "snow": ("c4c8cc", 0.05, "b8bcc4"), "cobble": ("5c5a56", 0.08, "504e4a"),
}
if "--dark" in __import__("sys").argv: LAYERS = DARK

def hexrgb(h): return np.array([int(h[i:i + 2], 16) for i in (0, 2, 4)], dtype=np.float32)


def blotches(seed, cells=4):
    """smooth tileable noise: a few cosine waves with integer frequencies (so it tiles)."""
    rng = np.random.default_rng(seed); y, x = np.mgrid[0:S, 0:S] / S * 2 * np.pi; n = np.zeros((S, S), np.float32)
    for _ in range(6):
        fx, fy = rng.integers(1, cells + 1, 2); ph = rng.uniform(0, 2 * np.pi, 2)
        n += np.cos(fx * x + ph[0]) * np.cos(fy * y + ph[1])
    n = (n - n.min()) / (n.max() - n.min()); return n


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    for i, (name, (a, k, b)) in enumerate(LAYERS.items()):
        n = blotches(i * 7 + 1)[..., None]
        col = hexrgb(a) * (1 - n * 0.6) + hexrgb(b) * (n * 0.6)
        col *= (1 - k / 2 + k * blotches(i * 7 + 3, 8)[..., None])
        Image.fromarray(np.clip(col, 0, 255).astype(np.uint8)).save(OUT / f"{name}_col.jpg", quality=92)
        Image.new("RGB", (S, S), (128, 128, 255)).save(OUT / f"{name}_nrm.jpg", quality=95)
        Image.new("RGB", (S, S), (255, 255, 255)).save(OUT / f"{name}_ao.jpg", quality=95)
    print("wrote", len(LAYERS), "layers to", OUT)


if __name__ == "__main__":
    main()
