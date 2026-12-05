# Dungeons
Purpose: Procedural 3-theme dungeons with depth, boss room, raid lairs (instanced boss fights), party-shared instances.
## Files
- `scripts/Dungeon.cs` (445): generation, floors, entry/exit. Key: `Reveal()` L39, `Enter()` L68, `EnterShared()` L74, `SetOwner()` L77, `Register()` L90, `SpawnPuppet()` L96, `Leave()` L128
- `scripts/DungeonLair.cs` (291): raid lairs. Key: `IsLair()` L17, `LairTick()` L42, `InBossRoom()` L60, `Interact()` L254/L277
- `scripts/LairIntro.cs` (81): boss room cinematic. Key: `Play()` L17, `_Process()` L39
- `scripts/NetDungeon.cs` (176): host party instances. Key: `DunRequest()` L20, `DunPeers()` L72, `HitPeerDun()` L122, `DunSpawn()` L139, `DunKill()` L148
## Scenes / nodes
Built in code: Main/Dungeon (rooms, torches, lights), exit portal; reuses BlockWorld in dungeon mode.
## Data
data/dungeons.json, progression.json
## Links
[[blockworld]] [[enemies]] [[network]] [[progression]] [[loot]] [[combat]]
## Scores
- visuals 6/10: #1: rune-circle exit; entry room still near-black
- feel 6/10: depth/waves/boss loop works; minimap helps navigation.
- code 6/10: Dungeon.cs 445 lines mixes gen/entry/puppets.
## Ideas
- Replace the flat cyan exit disc with a gothic archway/light shaft in `Dungeon.Enter()` setup.
- Torch flicker + warm pools with volumetric fog per room in Dungeon generation.
- Rubble, bones, webs, pillars as room dressing (gen step in `Dungeon.cs`).
- Raise ambient floor slightly so walls read.
- Boss intro: slow camera push and title card in `LairIntro.Play()`.
- Split puppet/net code out of `Dungeon.cs` into NetDungeon.
## Notes 2026-12-05 (depth)
- `scripts/DungeonShape.cs` (partial Dungeon): `Layout()` replaces the old room loop for ordinary floors (lairs untouched). Room shapes rect/L/cross/circle (`InShape`), chain + wide corridors + loops, side rooms (Kind 1), secret room (Kind 2, 2-block mossy seal to dig), alcoves (Kind 3, chests). Room fields in `Dungeon.Room`.
- Block floors only: levels (Lv x levelStep), corridor heights relaxed between rooms (smooth 1-block stairs via `SmoothH`), stepped vaults (Ceil), features ledge/pit/chasm(+railed bridge, water/lava)/dais/channel, block statues + rubble (`_extra`). `ShapeGen` (IBlockGen) draws columns `_cF/_cC/_cDeck/_cFl`. Area key now `dun2:`.
- `Walkable()` BFS (up <= 2 blocks, drops ok) entry<->every room; fails -> drop features, then levels. All from Seed (deterministic for party instances).
- Placement helpers: `GroundY/CeilY/Snap/StandOk/PlainAt`; DungeonKit uses `TileFlat/EdgeSpan/TilePlain` (walls from floor to ceiling, no kit floor on stairs/water/chasm). `DressDepth`: chains, hanging braziers (light.hangingLights), chasm/pit glow; room fill colour from themes.*.moods.
- `WayTo()`: tile BFS field per goal (cached) for monsters walking home. Tunables: data/dungeons.json "layout", themes.*.blocks seal/bridge/rail/statue/statueHead/rubble/chasm.
