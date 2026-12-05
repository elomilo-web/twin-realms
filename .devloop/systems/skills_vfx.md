# Skills & VFX
Purpose: Hotbar skills (data-driven kinds), projectiles, and all spell/combat visuals (code particles, flipbook sprites, gear glow).
## Files
- `scripts/PlayerSkills.cs` (618 lines): hotbar keys 1-6, cost/cooldown, cast/charge, buffs. Key: `CdOf()` L18, `CancelCast()` L135, `AutoFire()` L217, `BeamFx()` L430, `_Process()` L580
- `scripts/PlayerSkillsExtra.cs` (470 lines): newer kinds (wall, trap, turret, vortex, blinkto...) as runtime nodes. Key: `ApplyEnchant()` L206, `Near()` L226, `Hit()` L232, `Glow()` L237, `Spawn()` L248
- `scripts/Skills.cs` (321 lines): SkillDef/SupportDef/SkillCalc + registry, ranks, sockets. Key: `Load()` L88, `Unlock()` L141, `RankUp()` L169, `Socket()` L179, `Compute()` L192
- `scripts/Projectile.cs` (176 lines): arrows, bolts, fireballs; owner 'p' or 'e'. Key: `Spawn()` L26, `_Ready()` L38, `_PhysicsProcess()` L70
- `scripts/SpellFx.cs` (212 lines): 4x4 flipbook sprite spells from assets/vfx/flipbooks. Key: `For()` L78, `Skill()` L87, `SkillAttach()` L95, `Play()` L110, `Beam()` L128, `Stretch()` L159
- `scripts/Vfx.cs` (277 lines): code particles, trails, explosions, frost nova, heal pillar, lightning. Key: `SpriteMat()` L52, `GroundMark()` L70, `Sparks()` L107, `Explosion()` L128, `FrostNova()` L150, `Lightning()` L202
- `scripts/Fx.cs` (44 lines): cheap burst/ring/line helpers. Key: `Burst()` L9, `Ring()` L16, `Line()` L31
- `scripts/GearFx.cs` (136 lines): elemental/rarity edge glow + sparks on gear. Key: `Roll()` L40, `ColorOf()` L42, `Apply()` L45, `EdgeMat()` L95
## Scenes / nodes
Built in code: CpuParticles3D/GpuParticles3D added to Game.Root with timer-based QueueFree (`Vfx.Later`); SpellFxSprite billboards; Projectile Node3D; per-kind skill helper nodes.
## Data
data/skills.json, data/skilltree.json, data/spellfx.json, data/gear_fx.json, data/attacks.json (basic-attack chain statuses). Flipbook PNGs in assets/vfx/flipbooks.
## Links
[[combat]] [[spellcraft]] [[player]] [[animation]] [[enemies]] [[loot]] [[ui]] [[audio]]
## Scores
- visuals 4/10: spell_cast shows a flat cream/blue crescent decal on the ground; bright cartoon sweep arcs clash with muted gothic grade, no embers/smoke/lighting weight.
- feel 5/10: readable swing arcs and hit effects, but no hit-stop/shake evidence and effects lack impact punch.
- code 6/10: data-driven and well factored, but PlayerSkills/Extra are large with many kinds in one class; lots of dense one-liners.
## Ideas
- Grade all flipbook sprites to gothic palette (desaturate, ember orange/ash) via `SpellFx.Make()` tint from data/spellfx.json.
- Replace the flat sword-arc with a thin dark-steel ribbon trail plus sparks in `Vfx` trail code; add motion-blur streak.
- Add hit-stop and camera shake on `PlayerSkillsExtra.Hit()` / `Projectile._PhysicsProcess()` impacts.
- Add dynamic OmniLight flicker + smoke/ember particles in `Vfx.Explosion()` and `Vfx.Flash()`.
- Spawn ground scorch/crack decals via `Vfx.GroundMark()` after fire/strike skills.
- Soft-particle depth fade in `Vfx.SpriteMat()` to remove hard billboard edges.
- Split `PlayerSkillsExtra.cs` per kind into separate files; share a `SkillNode` base for `_Ready/_Process`.
- Projectile trails with blackened smoke for 'e' owner in `Projectile._Ready()` so enemy shots read as threats.
## 2026-12-05 toy effects pass ("spells still use a bottle")
- Bottles were: SpellStyles.Pillar (see-through cylinder with bright silhouette = glass bottle under Heal/Buff/Summon), Vfx.HealPillar / HealPillarAt / HolyImpact tapered cylinders (smite, duel potion), the heal_rise / smite_pillar flipbooks, the Effekseer holy column / wind tornado, and the bolt comet streak (soft dot stretched 4:1 behind the orb).
- Now: Pillar shader = separate light rays of random heights winding up (pb.x twist); `SpellStyles.Rays()` (holy rays) and `SpellStyles.Cast()` (hand flourish) added; Vfx pillars use Rays; bolt streaks use the tapered `Vfx.Comet` texture.
- spellfx.json `flipbooks: false` and `effekseer: false`: SpellFx Skill/SkillAttach/Play/Attach route every sheet through `toyFx` ("shape:element:size") to the SpellStyles library (shapes the skill kind already draws, SpellStyles.KindShapes, are skipped). `toy.sets` swaps the Kenney soft sprites for chunky code-made shapes (Vfx.ToyTex: g_flame, g_shard, g_bolt, g_wisp, g_twinkle, g_star, g_plus, g_leaf, g_bubble, g_cube, g_puff, g_dot; sets toy_*). Element styles use toy_* sets.

## Skill Runes (2026-12-05)
- SkillRunes.cs + data/runes_skill.json. One rune per skills.json support (pack material "srune_<id>", "Skill Rune: X") and per attacks.json mod ("srune_atk_<id>", "Attack Rune: X"). Families/tints from data/modtree.json (now only a rune catalogue); elemental runes take the element colour.
- Skill rune slots: skills.json sockets.atRank [1,3,5]. Skills.Socket takes the rune out of the pack; the replaced/removed rune goes back (rule "return"). RankDown/unlearn return runes from closed slots. Effects unchanged: Skills.Compute reads SkillState.Sup (support ids).
- Basic attack rune slots: attacks.json socketsByRank (attack mastery rank). New attack mods: chainarc, cleaving, lifedrinker, ember/frost/storm/venom/holy/shadow edge. Hooks in PlayerCombat.HitEnemy: SkillRunes.BeforeBasicHit (leech, elem tint) and AfterBasicHit (chain arcs via Vfx.Lightning, cleave splash + Vfx.Ring). Ranged shots only get the status chances (Attacks.Resolve), not chain/cleave/leech/tint.
- Migration once per save (Flags "sys:skillrunes", in Skills.GrantStarting): unlocked-but-unsocketed supports/attack mods become 1 rune each in the pack; socketed ones stay as runes; Supports/AtkMods lists emptied. Dev tools that add to d.Supports/d.AtkMods still socket for free.
- Menus: U = Skill Runes overview (UiMods.cs); Skills (L) rune slots: click slot then rune, drag a rune stone onto a slot, right-click stone to take out; Basic attacks (O) same. Pack tooltip via Ui.RunePackCell. Preview: SkillRunes.Stone (hex tablet for skill runes, pointed shard for attack runes, glowing glyph).
