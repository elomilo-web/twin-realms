# World
Purpose: Overworld terrain, sky/day-night, Light/Shadow realm shift, hand-built Oakhaven, flora, gathering, far lands, shared gothic/toon materials.
## Files
- `scripts/World.cs` (714 lines): heightfield terrain, realm shift, shared mats, vegetation, net enemy index. Key: `GetPoi()` L26, `Mat()` L44, `Fbm()` L87, `RoadDist()` L93, `GroundAt()` L115, `OnGround()` L123, `_Ready()` L144, `BuildTerrain()` L159
- `scripts/WorldEnv.cs` (255 lines, `partial class World`): environment/sky/fog/sun, look.json (LF/LC), water. Key: `LoadLook()` L21, `BuildEnvironment()` L35, `SkyShader` L67, `BuildWater()` L121, `WaterShader` L131, `ApplyQuality()` L180, `UpdateVisuals()` L204, `SetDungeonLook()` L249
- `scripts/Builder.cs` (471): hand-placed Oakhaven, arena, dungeon mouths, lair, stones. Key: `BuildAll()` L18, `Box()` L37, `Solid()` L42, `SetGate()` L262
- `scripts/Lands.cs` (922): data-driven heightfield islands. Key: `Load()` L45, `WaterAt()` L193, `GroundAt()` L224, `CoverAt()` L249, `RegionAt()` L275, `Build()` L299
- `scripts/Flora.cs` (325): wind grass/ferns/bushes per chunk. Key: `Build()` L190, `ApplyQuality()` L220, `BuildChunk()` L233, `_Process()` L294
- `scripts/Gather.cs` (177): gather nodes + scatter. Key: `Load()` L16, `Spawn()` L42, `Interact()` L165
- `scripts/Gfx.cs` (357): procedural tileable textures/meshes. Key: `Tex()` L181, `GableRoof()` L208, `Boulder()` L323, `Pine()` L350
- `scripts/GothicMats.cs` (28): G_* material lookup. Key: `For()` L17
- `scripts/Toon.cs` (114) / `Genshin.cs` (147): legacy anime look. Key: `Toon.Apply()` L69, `Genshin.From()` L83, `SetNight()` L135
- `scripts/Ambient.cs` (115): butterflies/fireflies. Key: `_Ready()` L19, `_Process()` L80
- `scripts/Props.cs` (199): spinners, interactable props. `scripts/Interact.cs` (12): E-use base.
- `scripts/Breakables.cs` (A-36): breakable / lootable props (records with stable ids, streamed nodes, swing/shot/blast hits, debris, loot by type and area level, surprises, respawn table BreakServer, "/breakables", "/breaktest"). Data: data/breakables.json.
- `scripts/WorldSites.cs` (A-36): Elden-Ring-style places off the roads in all six lands (chapels, graveyards, carts, corpses, statues, stones, watchtower ruins, cellars, war camps, pedlars, giants, relics, message stones, vistas) + breakable stores at the F-33 wayside sites; "/sites". Data: data/sites.json.
- `assets/shaders/water_stylized.gdshader` (81), `genshin_toon.gdshader` (149), `genshin_outline.gdshader` (48)
## Scenes / nodes
Built in code: Main/World (terrain chunks, sky, lights), Oakhaven under World, Flora chunk MultiMeshes.
## Data
data/look.json, lands.json, flora.json, gather.json, ambient.json, env.json, quests.json
## Links
[[blockworld]] [[dungeons]] [[arena]] [[enemies]] [[loot]] [[core]] [[audio]]
## Scores
- visuals 5/10: #1: vista readable (fog fixed, beam gone); block terraces still stair-steppy, Frostmere dry
- feel 5/10: readable layout and roads, but empty-feeling terrain and uniform haze.
- code 6/10: World.cs 949 and Lands.cs 922 lines are monoliths; legacy Toon/Genshin kept beside Gothic.
## Ideas
- Layered height fog + colored distant haze gradient in `World._Ready()` env (look.json fog_*) to give depth.
- Add god-ray/volumetric sun shaft and warm/cool grade split in World sky setup.
- Split `Lands.Build()` into terrain/cover/water files to shrink monolith.
- Retire Toon/Genshin code paths when look.json disables them.
- Darker, desaturated terrain tint + moss/dirt triplanar blend in the terrain material (`World.Mat()`).
- Add ruin silhouettes and dead trees on horizon in `Builder.BuildAll()` for landmarks.
- Water: add foam/shore depth fade to `water_stylized.gdshader`.
- Flora: density falloff + wind variation in `Flora.BuildChunk()`.
## 2026-12-05 look pass (world ripple + vivid grade)
- Ripple/wave fix (WorldEnv.cs, look.json env `_rippleHelp`): sun shadow bias 0.03/1.2 -> shadowBias 0.1 / shadowNormalBias 2 (acne moire on flat block tops); sun only re-aims every `sunStep` 0.25 deg (per-frame re-aim made shadow edges crawl); sunSoftness 0 (PCSS noise + toon bands = crawling checker); SDFGI occlusion off, cells 0.4 m (`giOcclusion`, `giCellSize`, `giBounce`); volumetric fog `volFogSpread` 1.2, `volFogGI` 0; nearest-mipmap block tiles / pixel atlases switched to anisotropic in UpdateVisuals (`anisoTiles`); grass/bush/tree gust front scaled by global shader param `wind_wave` (`windWave` 0.35, Flora.cs); BlockMesher.TriAo flips the quad diagonal to the most alike corners (vertex-AO streaks).
- Vivid grade: look.json env exposure 1.0, white 5, contrast 1.2, saturation 1.42, ssao 1.3, almost no fog/aerial, sunDay 2.05, ambientDay 0.42 in saturated blue 5c9af4, giEnergy 0.45; sky dayTop 1a68ec / dayHorizon 84c4fa; terrain_kaykit saturation 1.24. Previous values: env `_rich`.
## 2026-12-05 underground
- Overworld blocks go 75 below sea level to a 2-row bedrock floor; caves, lava lakes, water pockets, ore veins, crystals, gem ores, mineshafts, spawner rooms and boats come from CaveGen.cs / data/blocks_mining.json (see blockworld.md). Caves keep under the surface near towns, roads, lands places, POIs and water.
## 2026-12-05 Shadow Realm (portal zone)
- No free realm shift (data/shadow.json freeShift false): R only shows noShiftNote. World.Realm = the realm of the hero's place (ShadowRealm.RealmTick); Enemy wakes on Def.Realm == ShadowRealm.RealmFor(pos); Net R_World/R_Realm/HostShift only shift with freeShift. Home Shadow packs off (homeShadowPacks).
- The zone: a square at zone.center (9000, 0), radius 480 + border 40, bedrock wall to 110 m. It is part of the overworld BlockArea: OverworldGen.InBounds/Fill hand its chunks to ShadowGen (so saves, streaming, NetBlocks, StandTop work). World.GroundAt answers ShadowGen.GroundAt there; Lands.WaterAt = -100; Lands.RegionAt = site names. Terrain: fbm + ridges, central lift, lava sea under lavaTop, spires, floating islands, crystals, Duskwatch outpost + sites (data/shadow.json gen/outpost/sites; blocks data/blocks_zx_shadow.json).
- Far land + monster collision: ShadowRealm.Build (Builder.BuildAll): heightfield mesh/spire/island multimeshes (vox_rect cut) and HeightMap collision tiles registered with BlockWorld.RegisterGroundTile.
- Look: ShadowRealm.Look in WorldEnv.UpdateVisuals (data/shadow.json look), by RealmT.
- Portals: ShadowPortal.cs. Shadow Frame ring (inside >= 2x3, <= 12x12, corners optional), Interact with a Shadow Igniter (Crafting > Blocks) -> shadow_portal blocks + swirl quad. 2 s inside = travel; first trip from the lands makes a linked 2x3 return portal at pos/8 in the realm (brick landing). Broken frame = portal out. Saved in PlayerStats.ShadowPortals; MP: host keeps the list (Net R_PortalUp/Set/Ask/List).
- Monsters/loot/NPCs/quests: zones.json umbral_* (lvl 20-32, boss umbralLord), enemies voidHound/ashWraith/umbralSkull/ashGolem/umbralLord, loot.json dungeons.shadow + set umbral (depth = shadow.json loot.depth), npcs sh_vesna/sh_quill/sh_aldric, story.json arc shade (5 quests).
