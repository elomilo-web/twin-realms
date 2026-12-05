# Enemies
Purpose: Data-driven enemies (melee, ranged, summoner, dragon, wildlife), bespoke bosses, aggro/taunt, lock-on targeting and overworld threat ambushes.
## Files
- `scripts/Enemy.cs` (920 lines): core enemy FSM, stats from enemies.json, hit/status handling, net sync. Key: `Rescale()` L29, `_Ready()` L94, `ModelPose()` L310, `Stun()` L430, `Wake()` L433, `Incoming()` L442, `TakeHit()` L502, `_PhysicsProcess()` L599, `NetWrite()` L865
- `scripts/EnemyAi.cs` (64 lines, `partial class Enemy`): `Notices`/`Alert` (aggro), `ClearTele`/`Telegraph`/`TeleTick` (attack telegraph), `SummonAdds`. The state switch is inline in `_PhysicsProcess`, not separate handlers.
- `scripts/EnemyDb.cs` (88 lines): EnemyDef loader/registry. Key: `Clone()` L51, `Get()` L64, `Load()` L70
- `scripts/EnemyAggro.cs` (80 lines): who a monster/boss fights (hero or remote peer), taunt. Key: `HeroOf()` L27, `PeerOf()` L33, `Taunt()` L49
- `scripts/EnemyDuelist.cs` (453 lines): Crimson Arena Shadow Duel boss, round scaling. Key: `DuelStats()` L45, `DuelDef()` L58, `ClampArena()` L440
- `scripts/EnemyScarletta.cs` (673 lines): Rotting Hollow raid boss. Key: `RotMotes()` L85, `ScarIntroPose()` L644
- `scripts/EnemyRaid.cs` (partial Enemy + `RaidFx`): the five raid bosses of `data/raids.json` (Morwen, Sethara, Pyrrhax, Hrimvald, Ylva). Shared moves (Cleave, Slam, Charge, Lines, Circles, Mark, Summon), a signature Special and an arena Phase at 70/40/15%. Owner runs `RaidTick`; friends mirror via `RaidRead`/`RaidPuppetTick` (move serial in the snapshot, telegraphs drawn locally). Key: `RaidAssess()` (zone-level scaling), `RaidFrame()`, `SpecialFrame()`, `PhaseFrame()`
- `scripts/Raids.cs`: raids.json loader, raid shrines in the far lands (`BuildGate`, placed by `Lands.Build`), `RaidLoreStone`. Lairs: `scripts/DungeonRaid.cs` (themed chamber, land monsters). Rewards: titles with passives (`Titles.cs`) and wings with abilities (`Wings.cs`, `PlayerRaidPerks.cs`)
- `scripts/EnemyShade.cs` (77 lines): black mirror-image shades of party members. Key: `ShadeModels()` L19
- `scripts/Targeting.cs` (109 lines): Tab/middle-mouse lock-on, ring marker, auto-target. Key: `Toggle()` L23, `Set()` L31, `Pick()` L50, `PickAuto()` L69, `Tick()` L90
- `scripts/Threat.cs` (95 lines): playtime-driven ambush escalation. Key: `Level` L22, `SpawnFor()` L45, `Tick()` L47, `Ambush()` L74
- `scripts/Wildlife.cs` (36 lines): herd placement (deer, rabbits, boars, shade stags). Key: `Spawn()` L9
- `scripts/TrainingDummy.cs` (2026-12-05, partial Enemy + `TrainingDummies` node + `DummyMeter`): training dummies. Enemy type `trainingDummy` with `IsDummy`: Enemy.TakeHit -> `DummyHit`, _PhysicsProcess -> `DummyTick` (no AI, pinned, never dies, hp refills), body via `BuildDummyBody` (BuildShape hook). DPS meter (rolling window, total, biggest, time, type split) as a floating Label3D + statuses with stacks/time; Hud target bar shows `DummyHudLine`. Town dummies in Oakhaven and placed "dummy" placeables (data/training.json). The manager sits under the World node, NOT World.Over, so IndexEnemies never makes them network enemies; each machine has its own.
## Scenes / nodes
Built in code: Enemy nodes (CharacterBody3D) with model or primitive body, name label (e.g. "Wolf Lv20"), lock-on ring (Targeting.Ring), boss arena/lair nodes created by Builder/DungeonLair.
## Data
data/enemies.json, data/wildlife.json, data/progression.json ("threat"), tunables via Tune ("aggro.*", "duel.*", "raid.*").
## Links
[[combat]] [[animation]] [[world]] [[dungeons]] [[arena]] [[network]] [[progression]] [[skills_vfx]] [[loot]] [[ui]] [[audio]]
## Scores
- visuals 3/10: Obsidian Golem is a saturated flat-red lumpy blob; wolf/boar are tiny with floating text; nothing menacing or Elden Ring-grade.
- feel 5/10: stagger, lock-on and aggro exist, but little visual telegraph or hit reaction readable in captures.
- code 5/10: Enemy.cs is 947 lines with 270-line _PhysicsProcess and dense one-liners; bosses split into partials helps.
## Ideas
- Gothic-grade enemy materials: replace flat red golem with cracked obsidian + ember emissive seams via GothicMats in `Enemy._Ready()`.
- Split `Enemy._PhysicsProcess()` L611 into per-state methods (Chase/Attack/Flee/Stagger).
- Attack telegraph: red ground decal and wind-up glow in `Enemy` windup code using `Vfx.GroundMark()`.
- Scale name labels with distance and fade; use gothic font/outline in the label builder in `Enemy._Ready()`.
- Hit reactions: flash emissive + brief flinch pose in `Enemy.TakeHit()`.
- Lock-on ring: replace with thin gold diamond reticle in `Targeting.Ring()`.
- Threat ambush: spawn from fog with howl audio and screen vignette in `Threat.Ambush()`.
- Boss intro cinematic with named health bar (Elden Ring style) in `EnemyScarletta.ScarIntroPose()`.
## Notes 2026-12-05 (ambush + leash)
- Ambushes rarer (tuning.json files>progression.json>threat): interval 720/min 480 s, first 600 s, afterClear 420 s, then only `chance` 0.45 (a miss waits chanceSkip x interval); clock held by afterFight (Player.InCombat) / afterBuild (Player.BuildMode); no spot in towns (Lands places city/village/castle/stilts + townMargin) or near a friend's fight (host).
- Clean-up `Threat.Vanish/Fade`: ambusher gone after despawnIdle 90 s without a blow (Hp drop or hunting within fightNear), or every hero > despawnFar 50 m (after despawnGrace 12 s); smoke puff + shrink; host sends `Net.AmbushGone` (scripts/NetAmbush.cs) so friends' copies go too.
- Leash (tuning.json game.leash): dungeon room monsters `GiveUp()` (evade + calm) past leash.dungeon 26 m from home or hero > dungeonHeroMul x aggro; also giveUpDungeon s of fruitless chase (EnemyAi `DungeonRoomMob`). Return walks round walls via `Dungeon.WayTo` (`ReturnWay`). Raid lairs keep the 45 m / 3x rule.
- No regen on leash: Return no longer heals (Enemy.cs State.Return, EnemyCreature fliers); only bosses (`LeashHeals`, leash.bossHeal 1). zones.json returnRegen is now unused.
