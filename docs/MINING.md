# Mining: block tiers, tool tiers and tool wear

2026-12-05. The owner: "zero durability tools break and are deleted, some blocks cost more durability to mine and higher grade block must
have higher tier tool or else no yield and very long gather times".

Code: `scripts/Tools.cs` (ToolDb: `TierOf`, `TierFor`, `Yields`, `WearOf`, `DigTime`, `Dig`, `Break`), `scripts/BlockFx.cs` (the drop),
`scripts/PlayerBlocks.cs` (digging), `scripts/PlayerTools.cs` (the aim cue). Data: `data/tools.json` (tool tiers),
`data/blocks.json` `dig` (`underTierTimeMul`, `wearByTier`, `_tierHelp`), and a block's own `"tier"` / `"wear"` in `data/blocks*.json`.

## Tool tiers (data/tools.json)

| Tier | Metal   | Harvest hardness (pickaxe) | Durability pool (pickaxe) |
|------|---------|----------------------------|---------------------------|
| 0    | bare hands, a wrong tool kind, a block or item in hand | 1 | - |
| 1    | Wooden  | 2.5  | 60  |
| 2    | Stone   | 4    | 130 |
| 3    | Copper  | 5    | 200 |
| 4    | Iron    | 10   | 300 |
| 5    | Silver  | 12   | 380 |
| 6    | Mithril | 20   | 520 |
| 7    | Adamant | 40   | 800 |

A weapon that works as a tool kind (`dig.weaponTools`) counts as the highest tier its `dig.weaponMaxHardness` (4) reaches: tier 2.

## Block tiers

A block's tier is its own `"tier"`; otherwise 0 for soft blocks (hardness up to `dig.handMaxHardness`), blocks of no tool kind and
non-gated blocks the first tier already covers (wood, dirt, sand, gravel, snow, leaves, glass, crops); otherwise the weakest tier of its
tool kind whose harvest hardness reaches its hardness.

| Tier | Blocks | Wear per block |
|------|--------|----------------|
| 0    | dirt, grass, sand, gravel, snow, ice, leaves, logs, planks and all wood, glass, crops, torches, monster spawner | 1 (spawner 3) |
| 1    | stone, cobblestone, bricks, sandstone, slate, plaster, roof tiles, marble, umbral stone, crimson rock | 1.5 |
| 1    | coal ore, copper ore | 2 |
| 2    | dark stone (the deep layer under y -38) | 3 |
| 2    | iron ore, silver ore | 3 |
| 2    | iron door, rune stone, shadow crystal | 2 (shadow crystal 3) |
| 2    | umbral bricks | 4 |
| 3    | gold ore | 3.5 |
| 4    | crystal ore | 4 |
| 4    | mithril ore | 4.5 |
| 4    | shadow frame | 6 |
| 4    | ruby, sapphire, emerald, topaz, onyx ore | 5 |
| 5    | diamond ore | 6 |
| 6    | adamant ore | 6 |
| 7    | obsidian | 10 |

Wear without a block `"wear"`: `dig.wearByTier` = [1, 1.5, 2, 2.5, 3, 3.5, 4, 5] by the block's tier, times `data/tools.json` `wear.dig`.
Dungeons and the arena cannot be dug at all (BlockFx.NoEdit), so "dungeon stone" here is the deep dark stone and the Shadow Realm's bricks.

## The rules

- Held tier at or above the block's tier: normal dig time (hardness / speed), the drop, mining XP, Fortune, Vein Miner, Silk Touch.
- Held tier below: the block still breaks (every breakable block now breaks; before, too-hard blocks could not be dug at all) but
  `dig.underTierTimeMul` (6) times slower and it yields NOTHING: no drop, no gem, no mining XP or its bonus finds, no Fortune or Vein Miner.
  Aiming at it shows "<Block> needs an <iron pickaxe> or better · dug with this it yields nothing (x6 slower)", and a dig that yields
  nothing says so once in a while.
- Every dug block wears the held tool item by its wear (Unbreaking may save it). Tree blows and tilling wear by `wear.chop` / `wear.till`.
- A tool at 0 durability BREAKS: "Your <tool> broke" and a sound; it leaves the pack, the stash, the Builder's Box and the build hotbar.
  Worn-out tools in older saves break on load (ToolDb.PurgeBroken). Repair tools at a smith before they reach 0.

## Online

The server (BlockAudit.Judge) knows no held tools: it judges who may remove a block, not what it yields. The drop is decided where it
always was, by the digging game (ToolDb.Dig -> BlockFx.Dig), so the same rule (ToolDb.Yields) decides yield in single player, as host and
as client.
