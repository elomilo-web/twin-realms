# Anime hero test model (2026-12-07)

The first test of an anime look (Genshin-style proportions and cel shading) to replace the chibi KayKit heroes.
This is an original character, not a copy of any Genshin character. It isn't in the game yet.

- The .blend file and renders are not committed, because the file is large: `Desktop/TwinRealms_Anime/anime_base_v1.blend`, `face.png`, `full.png`, `three_quarter.png`.
- The scripts here are the text blocks inside that .blend file. Run them from Blender's Text Editor, or with `exec()`, in this order:
  `eyegen` (the eye texture) → `decalgen` (projects a painted texture onto the face) → `hairgen` (the lock generator) → `hairstyle` (the hairstyle) → `outfitlib` (helpers for bands, skirt and capelet).

## How the body was made
1. MPFB (MakeHuman) female base mesh: gender 0, age 0.42, muscle 0.45, weight 0.35, proportions 1, height 0.75, asian 0.7 / caucasian 0.3. Shape keys were baked, and the helper and joint-cube geometry deleted.
2. Proportions:
   - legs ×1.08 below the hip;
   - waist 7% narrower, neck 10% narrower;
   - hands ×0.88, feet ×0.9;
   - head ×1.18 about the base of the neck;
   - lower face 14% shorter with a V jaw, and a fuller cranium;
   - scaled to 1.72 m tall, with a 0.232 m head (about 7.4 heads tall).
3. Voxel remesh at 3 mm.
4. The face is rebuilt as a height field: front-view depth is sampled, the eye and mouth hollows are masked out, the field is Gaussian-blurred (σ 6 mm), and a small nose bump is added. The face is fitted onto that field and remeshed again. The result is a smooth face ready for painted features.
5. The eyes, brows, mouth, nose and blush are painted textures (numpy) on thin layers that follow the face surface.
6. Shading:
   - cel shading via Diffuse → Shader to RGB → a constant colour ramp feeding an emission shader, so each material has a lit tone and a shade tone;
   - outlines from a flipped-normal solidify (inverted hull);
   - the hair's angel-ring highlight is a band at a fixed height, masked to the parts facing the viewer.
7. Clothes are shells cut from the body (top, bracers, stockings, boots, shorts) plus rings fitted around the body (skirt, capelet, belt, collar, cuffs).
