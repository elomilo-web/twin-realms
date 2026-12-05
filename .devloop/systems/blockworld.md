# Blockworld
Purpose: Minecraft-style voxel ground around the player (overworld and dungeons): generation, meshing, fluids/fire sim, build/dig, multiplayer sync.
## Files
- `scripts/BlockWorld.cs` (255): chunk streaming node. Key: `ReadyAround()` L29, `UseOverworld()` L79, `UseDungeon()` L80, `UseNone()` L96, `Store()` L108, `ReloadOverworld()` L122
- `scripts/BlockArea.cs` (170): 16x16 columns, ids + meta. Key: `Get()` L66, `GetMeta()` L72, `ChunkAt()` L62
- `scripts/Blocks.cs` (175): block defs from json. Key: `Load()` L35, `Def()` L67, `DropItem()` L89, `Tint()` L101, `DigTime()` L110
- `scripts/BlockGen.cs` (157): `OverworldGen` L23 (from heightfield), `DungeonGen` L95, `Fill()` L55
- `scripts/BlockMesher.cs` (114): per-material surfaces + collision faces. Key: `Build()` L40
- `scripts/BlockSim.cs` (194): water/lava flow, fire, freeze. Key: `Change()` L25, `Ignite()` L108, `Freeze()` L119
- `scripts/BlockFx.cs` (146): skill hits alter blocks. Key: `Hit()` L31, `Dig()` L111, `CanPlace()` L125, `Place()` L139
- `scripts/PlayerBlocks.cs` (185): build mode (N), crosshair, hold-dig. Key: `CycleBlock()` L85
- `scripts/NetBlocks.cs` (99): host-authoritative edits. Key: `SendBlockSync()` L44, `ApplyRemote()` L66, `SyncFromHost()` L73. `FlushNet` sends big batches in parts of 4000 cells.
- `scripts/BuildLibrary.cs`: saved designs (blueprints) in user://designs, ghost + quarter turns + place paid from the pack. `CanPlaceAll()` = BlockFx.CanPlace for a whole design in one pass (bodies gathered once). `DesignInput()` also runs the Build Platform kit (`PlatformInput`).
- `scripts/BuildPlatform.cs` (2026-12-05): Build Platform kit (block `build_platform`, recipe in data/blocks_build.json, Crafting > Blocks "Building"). On the build hotbar: ghost slab, Heavy sets a 60 x 60 layer of `platform` blocks (console `platform_console` at the min x/z corner), flush with the aimed ground, replacing natural ground (remembered in user://platforms.json, restored on pick up). E on any platform block (`PlatformBlockUse`, hooked in PlayerBlocks.BlockUseInput) opens `Ui.OpenPlatform`: save the build above (up to 64 high) as a Build Library design, clear (blocks back to the pack), pick up when empty. Platform/console blocks are unbreakable and skipped by captures.
## Scenes / nodes
Built in code: BlockWorld node with chunk MeshInstance3D/StaticBody3D children under Main/World.
## Data
data/blocks.json, gather.json (drops), dungeons.json (dungeon gen)
## Links
[[world]] [[dungeons]] [[player]] [[combat]] [[network]] [[spellcraft]] [[skills_vfx]]
## Scores
- visuals 4/10: block look sits awkwardly against gothic realism; flat colored cubes lack texture/AO; not screenshot-covered, so unverified.
- feel 6/10: dig/place/fire/flow give systemic interaction.
- code 7/10: well split by role, small files, clear sim/mesh/gen separation.
## Ideas
- Per-vertex ambient occlusion in `BlockMesher.Build()`.
- Gothic triplanar PBR textures per block via `Blocks.Def()` materials (ambientCG sets).
- Blend block surface to heightfield terrain at the edge in `BlockGen.OverworldGen`.
- Dig crack-overlay and debris particles in `BlockFx.Dig()`.
- Greedy meshing to cut verts in `BlockMesher.Build()`.
- Fire light + smoke emission in `BlockSim.Ignite()`.
- Persist edits per save via `BlockWorld.Store()`.
- 2026-12-05: BlockMesher.TriAo splits each plain face along the diagonal whose corner shades are most alike (one dark AO corner no longer smears into diagonal streaks/bands). Block tiles get anisotropic filtering from WorldEnv (look.json env anisoTiles) to stop moire waves at grazing angles.
## 2026-12-05 underground pass (mining)
- Depth: data/blocks.json world minY -75, bedrock 2. The lowest 2 rows are bedrock and never change: BlockArea.Set refuses bedrock rows (BedrockRow, OverworldGen.BedrockRows), any bedrock block and placing bedrock (covers dig, BlockSim lava/water/fire, net edits, admin); BlockFx.Dig and BlockArea.ApplyDiff skip them too. BlockMesher skips plain opaque cubes shut in on all six sides (cheap on 235-row chunks).
- CaveGen.cs (data/blocks_mining.json "gen", seed 7331): after OverworldGen's columns, before Structures.Apply. 3D Perlin on a 4-block lattice: worm tunnels (two noises near zero) + caverns (third noise > threshold, more deeper, fading near the top). Caves stop protectGuard rows under roads, water, chunks with block structures (Structures.HasJob, +-1 chunk), town zones and near lands places / POIs (placeMargin); elsewhere surfaceGuard rows, or open to the surface where the entrance noise allows. Carved rows within lavaLevel of the floor = lava; wet regions fill carved rows up to a water level. Deep stone (dark_stone) under gen.deep.y. Ore veins by depth (coal, copper, iron, silver, gold, crystal_ore, mithril, adamant; replaces the old per-block blocks.json "ores" scatter when gen.veins exists). Glowing crystal clusters (5 colours, "light" lamps) on cave walls. Gem ores (ruby/sapphire/emerald/topaz/diamond/onyx) ~1 in 30 chunks below -46.
- Structures in CaveGen: mineshafts (one layout per 4x4-chunk region: hub + 3-wide corridors, fence/plank frames, wall torches, plank bridges over holes, chests), spawner rooms (cobble/mossy walls touching a cave, spawner + chests), lone cave spawners, boats on open deep sea (floating with mast and sail, or wrecks on the sea bed with holes; chest).
- MineSites.cs: per-chunk registry (Record from the worker). Shown (BlockWorld.Show) fills generated loot chests for this hero once ("minefind:" marker in Game.D.Chests). Tick (BlockWorld._Process; host / single player only) spawns themed monsters (spawner.themes by depth, zone level + levelPerBlock) round a spawner while a hero is within range, interval, max alive; spawned like ambushes (AddNetExtra + AmbushSpawn). Dug (BlockFx.Dig): gem ore -> loose Loot{Gem} (tier roll gen.gems.tierWeights); spawner -> loot pop, stops for good.
- New blocks in data/blocks_mining.json; tiles p.<ore>, p.crystal_<c>, p.cage made by tools/kaykit/block_atlas.py (appended, old cells unchanged). New pack mats copperore/silverore/mithrilore/adamantore in gather.json.
- FpTool.cs: first-person mining mode shows a small copy of the held tool on the camera (FpLayer) in the lower right, swing on each blow, sway and bob; the real hand tool and FpGear arm copies go to HeadLayer meanwhile. Tunables data/blocks.json "fpTool".

## Survival / farming / home pass (2026-12-05)
- Extra block files bring their own recipes: Blocks.Section("recipes"/"items") reads blocks.json then every blocks_*.json (UiCraft uses it). A block in a blocks_*.json can name its KayKit tiles in its own "mat": { "kk": {...} } (Blocks.KkTileSpec).
- data/blocks_farm.json: 6 new crops (melon, onion, cabbage, corn, bloodroot, frostmint), the sprinkler (wets farmland like water), buckets / compost / growth tonic items.
- data/blocks_home.json: spruce / cherry / redwood planks + stairs, slabs, fences, gates, doors; dark plank, smooth stone, dark brick, red brick, marble, sandstone, slate, roof stairs and slabs; coloured cloth, plaster, stained glass, patterned tiles, roof colours, lamps (paper, crystal, iron, copper), hay bale, copper tiles/roof, the Jeweler's Table. Recipes for blocks that had none (stone bricks, slate, plaster, roof tiles...).
- Buckets (BlockUse.cs Buckets): Interact on a water/lava source with an empty bucket fills it (wooden = water only); in mining mode Interact on a block face (not tillable) pours it. Milking: Ranch.cs.
- Farming (Stead.cs Farm, data/farm.json): soil records (SteadSave.Soil), dry soil grows at water.dryMul, bare dry farmland reverts to dirt after soil.dryRevert s, hard landings trample bare farmland, scarecrow placeable speeds growth, fertilizers (compost, growth tonic) via Interact on a growing crop.

## Blueprint hotbar, big ghosts, platform pick-up (2026-12-05)
- Build Library "To hotbar" puts a design on the build hotbar as "bp:<file>" (Game.D.BuildBar). Choosing that slot takes the design out at once (ghost, rotate key, Heavy sets it); a block slot or Attack puts it away, pressing the slot key again takes it out again. Slot draws the top-down preview + "BP". RefreshBar keeps bp entries until the file is gone; Rename follows the new file name (PlayerBlocks.BarBlueprint / BarSetBlueprint, BuildLibrary.FromBar).
- Placing ghost: one reused MultiMesh + an outline box (BlockFrame). buildlib.json ghostMax (1500): bigger designs show outer cells, then column tops, then an even sample (BuildLibrary.GhostCells, worked out once per design and turn). Placing still checks every cell.
- Platform pick-up without a user://platforms.json record (a friend's platform, lost file) restores the generated ground: BuildPlatform.Generated regenerates the cell's chunk from a.Gen.Fill (same as NetBlocks). The record is still used first (it keeps player blocks the platform replaced).
