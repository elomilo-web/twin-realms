# KayKit, made darker (started 2026-12-03)

Direction (the user, 2026-12-03): move the game's look to the downloaded KayKit packs (CC0, Kay Lousberg), regraded darker and moodier,
and build anything the packs lack in Blender **in the same style** (chunky low-poly shapes, flat faces coloured from the pack's palette
atlas, then the same dark grade). This replaces the gothic-realism direction in `docs/GOTHIC.md`; the realistic lists stay in
env.json under `_*Gothic` keys so any part can be switched back.

## Pipeline
- Source packs: `../Assests/KayKit_*` (outside the repo).
- `uv run --with pillow python tools/kaykit/kaykit.py`: copies every glTF to `assets/models/env/kk_<pack>/` and writes the pack's
  palette atlas darkened. `--grade` only regrades. The grade is in `tools/kaykit/grade.json` (saturation, value, contrast, tint per pack).
- `uv run --with numpy python tools/kaykit/sizes.py <glob>`: model sizes, for picking scales.
- `Kit.Get("kk_forest/Tree_1_A_Color1")` loads one; env.json `folderScale` sizes a whole folder (the dungeon pack is ~2x game size).
- New models made in Blender for missing pieces: UV every face onto a palette cell of a KayKit atlas (so the grade applies) and export
  to `assets/models/env/kk_made/`: `tools/kaykit/kk_made.py` (props, houses, castle, village/dungeon-site pieces, crystals, mushrooms) and`n  `tools/kaykit/kk_weapons.py` (40 weapons); run in Blender (see each file's header).`n- `tools/kaykit/remap.py` writes env.json `remap`: every old kit/Quaternius model name -> its KayKit replacement at the old size (Kit.Get).`n- `tools/kaykit/kk_chars.py`: KayKit characters re-bound onto the game skeleton (assets/models/char/KK_*.glb).`n- `tools/kaykit/terrain_gen.py`: the flat ground set assets/textures/terrain_kaykit (look.json terrain._set).
- Godot imports new files when the editor next opens the project (not run from here).

## Status
| Area | State |
|---|---|
| Atlas grade (5 packs) | done, tune in grade.json |
| Trees, rocks, bushes, ground flowers/grass | done: env.json trees.pine/oak, rocks, bushes.models, flowers |
| Props crate, barrel, table | done: KayKit dungeon box_large, barrel_large, table_long |
| Props with no KayKit match (stall, anvil, workbench, cauldron, wagon, fence, bench, weapon stand, dummy, bucket, bag, fruit crate, apple barrel, lantern) | done: kk_made models (env.json props; _propsGothic = old) |
| Oakhaven houses (no KayKit village pack) | done: 6 kk_made houses (env.json house.models); castle, well, signpost, street lamp, market stalls, windmill, waystone, altar, braziers, portals, obelisks, graves via env.json remap |
| Ground and procedural surfaces | done: look.json terrain._set = terrain_kaykit; look.json kaykitMonsters.flatSurfaces turns off the scanned sets in Gfx.cs |
| Treasure chests | done: env.json props.chest / chestGold (Props.cs Chest) |
| Dungeons (Hollow Barrow, Goblin Warrens, Ashen Depths) and the raid lair | coded, unverified in game: `scripts/DungeonKit.cs`, per-theme lists in data/dungeons.json `themes.*.kaykit` (top-level `"kaykit": false` = old look). Wall pieces per wall face (stacked to the vault; the lair stretches 3 rows), weighted cracked/broken/arched/window variants, pillars at run ends, doorway arches (door leaf left out) at 1-cell corridor mouths, floor tiles (Barrow stone, Warrens dirt, Depths rocky; none on lava; lair 2x2-cell tiles), torch_mounted on the old torch faces (same lights), banners/shields, clutter and room dressing. Visual only: the block world (or old boxes) stays behind as colliders; drawn as MultiMesh per model per chunk. Structure is placed at pack size (wall = one 4 m cell), props at folderScale 0.6 (unchanged). Chests and the lair's mushrooms keep their own look |
| Resources / gathering / ore drops | coded 2026-12-03, unverified: gather.json `kk` per node (ore vein = kk_forest Rock_3_F + Iron nuggets as the yield, crystal = Rock_3_B + kk_made/crystal_cyan, fallen log = Wood_Log_A + kk_made/stump, redcap = kk_made/mushroom_red, berry bush = Bush_1_C base); materials `kk` / `dropModels` (nuggets, bars, logs, planks, stone chunks, textiles, blk_* block items) pop out and fly into the hero on GatherDb.Give. Herbs (sunleaf, moonpetal) keep their made-up shapes (no KayKit flowers). Breakables: breakables.json `kk` models (box_large/small, barrel_large, chest, chest_gold, bottle_C/B for pot/urn, kk_made bag/fruit crate/apple barrel/grave), wood debris = Wood_Plank_A-C, stone debris = Stone_Chunks/rocks. Switches: gather.json and breakables.json `"kaykit": false` |
| Building blocks (blocks.json) | coded 2026-12-03, unverified: blocks.json `kaykit` (Blocks.cs KkMat, BlockMesher): every face a flat colour from a region of the darkened block_bits atlas (regions read from the kk_blocks glTF UVs per face), side faces fade down the palette cell; grass/forest floor get the KayKit grass cap band (accent surface), ore blocks get nugget flecks; every block type mapped (water keeps its shader). `"on": false` = old textured look |
| Weapons and shields | coded, not yet play tested: every kit weapon and shield is drawn with a KayKit Adventurers stand-in, data/weapons.json `kaykit` (KayKitWeapons.cs; `use: false` restores the kit models). `kaykit.models` = per KayKit model the guard height and rotation to the kit layout (grip at origin, blade +Y); `kaykit.weapons` = kit model -> [KayKit model, scale to the kit model's length]; `kaykit.shields` / `shieldWords` for shields. `kaykit.needModel` = kit models shown with the nearest stand-in (katanas, rapier, estocs, sabers, cutlass, flamberge, cleaver, curved / slab greatswords, maces, morningstar, club, flail, hammers, every polearm and scythe, kunai, seax, parrying dagger, claws, chakram, scepter, seal, orbs): build each in Blender in KayKit style at the kit model's size, grip at the origin, blade +Y, export to `kk_made/`, then set its `weapons` entry to `["kk_made/<name>", 1]` and add it to `models` with guard 0. Joke items (odd_*), the door shield, the whip and the pickaxes keep their own models |
| Hero, NPCs, humanoid enemies | todo: KayKit Adventurers characters on Rig_Medium (big change to Avatar.cs, decide with the user) |
| Monsters and creatures (none in the packs) | done (first pass): look.json kaykitMonsters, flat matte KayKit-style colours instead of scanned textures (KayKitLook.cs, Enemy.cs); glowing eyes kept. Later: rebuild the creature meshes chunkier/lower-poly |
| Extra weapons | done: the needModel list built by kk_weapons.py, mapped in weapons.json |
| Still old | joke weapons (odd_*), door shield, herbs/flowers, pot/urn, spell projectiles (kit/spells), armour kit pieces (realistic mode only) |
