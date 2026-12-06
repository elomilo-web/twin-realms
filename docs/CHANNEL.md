# Spell channelling

Added 2026-12-05 from the owner's request: a slow, grand, cinematic way to cast spells. Hold a spell's hotbar key past the
tap time and the hero **channels** it: energy gathers, the hero glows, rises and levitates, script writes itself in the air,
spell circles turn around the caster and the target, and mana drains. Let go and the spell goes off at the power reached.

Code: `scripts/SpellChannel.cs` (rules, loader), `scripts/PlayerChannel.cs` (gameplay), `scripts/ChannelBlast.cs` (terrain),
`scripts/NetChannel.cs` (multiplayer). The visuals (`ChannelFx`, `RuneScript`, `ImpactFrame`) are called through `ChannelFx.Begin /
Progress / TierUp / Release / Cancel / Impact`. Data: `data/channel.json`.

## Rules

- **Tap or hold.** A press shorter than `rules.tapTime` casts the spell the old way (no channel). Holding longer starts the channel.
  Spells that cast on press before (novas, heals, buffs) now cast on release of the tap, a fraction of a second later.
- **Which spells.** Kinds in `rules.kinds` whose skill is tagged `spell` (or is a crafted spell). Weapon kinds (melee, spin, leap,
  dash, rush, hook), bow shots and `scale: "weapon"` skills never channel and keep the old 1 s charge. `perSkill.<id>.channel: false`
  turns one off (Resurrection keeps its own channel, PlayerDowned.cs).
- **Ground spells** still show their aiming disc while held: the hold aims and channels at once.
- **Mana.** The spell's cost is paid when the channel starts and is never refunded. While channelling, `drainPerSec x cost` drains each
  second. If mana runs out, the spell goes off at the power reached; it does not fail.
- **Cooldown** starts only when the spell goes off.
- **Breaking.** Stagger, stun, freeze, knockdown, being hit hard enough to stagger, death, a dodge (roll / side step / back hop), the
  dodge key (the cancel key), mounting, swimming or a boat, being seized, a locked target dying or vanishing, a menu taking the mouse,
  build mode or an instrument: the channel breaks. **No refund, no cooldown**, the effects fizzle (`ChannelFx.Cancel`) and
  "Channel broken" shows.
- **Full channel.** Held at full for `holdAtFull` seconds, it goes off by itself.
- **Levitation.** After `levitate.after` seconds the model rises over `riseTime` to `height` metres and bobs, playing the
  `levitate` clip (TR_Levitate). The body stays where it is (no falling: if the channel started in the air it hangs there), the
  hero faces the aim and cannot move, except spells with `moveWhileChannel`, which glide at `levitate.moveMul` of the run speed.
  After the cast the model sinks back over `landTime`.
- **Power curve** (exponential): `mul(f) = 1 + (max - 1) * (e^(k f) - 1) / (e^k - 1)`, f = channel fraction. Applied to damage
  (`maxDmg`), radius (`maxRadius`), healing and aura potency (`maxHeal`), projectile speed (`maxSpeed`) and the duration of zones,
  beams, buffs and auras (`maxDur`). With k = 3 a half channel gives about x1.5 damage and a full one x4.
- **Tiers** at the fractions in `rules.tiers` (1, 2, 3 = full): a tick on the bar, a burst (`ChannelFx.TierUp`), the tier's name
  over the hero. Tier variants change the spell (below).
- **Terrain.** A full channel of a damage spell destroys blocks and fells trees where it lands (ChannelBlast). It digs a crater, not
  a sphere: at most `blast.depth` (2) layers of blocks, counted from the first solid block met along the blast's way in (a missile's
  flight or the beam's line, snapped to the main axis; straight down for strikes, novas and Storm Call), inside the ragged blast
  radius. It obeys every rule of
  digging by hand: nothing in a dungeon or the arena; never bedrock, protected ground, a town zone, a locked door or chest; blocks a
  player placed are spared (`blast.spareBuilt`); the floor under every hero stays (`blast.guard`). Online each removed block goes to
  the server exactly like a mined one (BlockWorld.Change) and the server judges it (BlockAudit.Judge: bedrock and other players'
  blocks refused; mining off = all refused). Trees are not shared online (as chopping).

## Tier variants (defaults)

| Spells | Tier 1 | Tier 2 | Full |
|---|---|---|---|
| Fire projectiles (Firebolt, Lava Burst) | | | Great Fireball: speed x0.45, explodes (radius at least 3.5, x1.5), drawn x2.6 |
| Frost projectiles (Ice Lance) | | pierce +3 | Deep Freeze: freezes everything it hits |
| Lightning projectiles (Twin Bolt, Sonic Riff, Chrono Bolt) | | pierce +2 | chain +2, drawn x1.8 |
| Shadow / poison / holy projectiles | | pierce +2 / count +2 / - | Void Orb (explodes) / count +3 / pierce +4 |
| Chain Lightning (and every lightning chain) | chain +1 | chain +1 | chain +1 and Storm Call: a lightning strike on every foe struck |
| Other chains (Life Drain) | | chain +1 | chain +1 |
| Strikes (Meteor, Starfall, Smite, Earth Shock, Stasis) | | | Shower: count +5 (extra impacts around the first) |
| Novas | | | Second Ring: a ring 1.7x wider bursts 0.45 s later at 80% damage |
| Beams (Sunlance, Void Ray) | wider x1.25, longer x1.15 | again | wider x1.3, longer x1.3 |
| Font of Renewal, Healing Spring | (area and healing grow with the curve) | | Font of Life: blesses the caster and the party in range |

Terrain blasts at full: the projectile's landing point, every strike point, around the caster for a nova (and again for the
second ring), the beam's end every `blast.beamEvery` seconds, every Storm Call strike.

**Font of Life.** `renewal` (an enchant aura) channels its potency (heal, heal over time) by `maxHeal` and its radius by `maxRadius`;
`healingspring` (a self zone) its heal per tick and its radius. At full both bless the caster and every party member on the floor
within the spell's radius (at least `bless.radius`): a buff named "Blessed" (`bless.mods`) for `bless.dur` seconds. Online the
blessing is sent to each party member, whose game applies it to their own hero.

## Multiplayer (NetChannel.cs, protocol 20)

| Message | Mode | What |
|---|---|---|
| `R_ChBegin(skill, type, zone)` | reliable | the friend's hero starts channelling: ChannelFx.Begin on their RemoteHero, it starts to levitate |
| `R_ChProgress(skill, type, frac, tier, target, has, lift, zone)` | unreliable, channel 5, `rules.netRate`/s | ChannelFx.Progress (a Begin first if we had none: they came into view mid-channel); the height they float at |
| `R_ChTier(tier, zone)` | reliable | ChannelFx.TierUp |
| `R_ChRelease(tier, target, has, power, zone)` | reliable | ChannelFx.Release (impact frame, shake by distance); the hero comes down |
| `R_ChCancel()` | reliable | ChannelFx.Cancel; the hero comes down |
| `R_ChImpact(pos, r, colour, zone)` | unreliable, channel 5 | a terrain blast: ChannelFx.Impact for everyone within 160 m (the blocks sync as block edits) |
| `R_ChBless(dur)` | reliable, to one party member | they bless themselves |

Messages are only shown in the same zone, and not in a private dungeon or the arena (as NetFx). A remote channel with no word for 2 s
is dropped.

## data/channel.json keys

**rules**: `fullTime` (4 s), `tapTime` (0.15 s), `tiers` ([0.35, 0.7, 1.0]), `holdAtFull` (1.5 s), `drainPerSec` (0.5 x cost a
second), `kinds` (projectile, chain, nova, zone, strike, beam, heal, vortex, ward, buff, enchant, mark), `requireSpellTag` (true),
`netRate` (8), `tierNames` ("", "Channel I", "Channel II", "Full channel").

**power**: `k` (3), `maxDmg` (4), `maxRadius` (1.8), `maxHeal` (3), `maxSpeed` (1.25), `maxDur` (1.5).

**levitate**: `after` (0.35 s), `riseTime` (0.9 s), `height` (0.7 m), `bob` (0.06 m), `landTime` (0.35 s), `moveMul` (0.35).

**perKind.<kind>**: `fullTime`, `moveWhileChannel`. Defaults: projectile, chain, beam 3.5 s rooted; nova, zone, vortex 4 s rooted;
strike 4.5 s rooted; mark 3 s rooted; heal, buff, ward 3 s gliding; enchant 4 s gliding.

**perSkill.<id>**: `fullTime`, `moveWhileChannel`, `channel` (false = never channels). Defaults: renewal 5 s gliding, healingspring
4 s gliding, meteor and starfall 5 s, resurrect off.

**variants.<id | kind.type | kind>.<1|2|3>**: `dmg`, `radius`, `speed`, `dur`, `heal`, `delay` (multipliers), `minRadius`,
`count`, `pierce`, `chain` (added), `status` ({id: [chance, durMul, pow]}), `scale` (projectile drawn size), `strikeEach`,
`secondRing` (radius multiplier), `bless`, `note` (words shown on release). Every tier reached applies, in order.

**strikeEach**: `dmgShare` (0.6), `radius` (2.5 m), `delay` (0.35 s), `gap` (0.1 s).

**secondRing**: `delay` (0.45 s), `dmgShare` (0.8).

**bless**: `name` ("Blessed"), `dur` (30 s), `radius` (12 m), `mods` ({allP 20, move 15, regenHp 4}).

**blast**: `radius` (per kind: projectile 2.2, strike 2.6, nova 3.2, beam 1.6, chain 1.4 m), `radiusShare` (0.35 x the spell's
channelled radius), `min` (1 m), `max` (6 m), `spareBuilt` (true), `dropShare` (0: removed blocks drop nothing), `trees` (true),
`cellsPerFrame` (600), `guard` (0.9 m), `depth` (2 layers), `beamEvery` (0.6 s).

## Hooks in shared files

- PlayerSkills.cs: `SkillKeys` hands a held spell key to `ChannelHold`; spells that channel start a hold on press; `Busy` includes the
  channel; `ChargeFrac` reports the channel; `ResetActions` breaks it quietly; the projectile case hands each shot to `_chanShot`.
- Player.cs: `SpellChannelWatch` each physics frame; attacks wait; `SpellChannelMove` replaces walking; the model is lifted by
  `_chLift` (foot IK off while lifted); `SpellChannelAnim` plays "levitate"; facing follows the aim.
- Hud.cs: the charge bar shows the tier ticks, "Channelling <spell> · I / II / FULL" and how to let go or break it.
- RemoteHero.cs: `ChannelShow` (NetChannel.cs) lifts a channelling friend and plays "levitate".
- Bot.cs "hold to aim and hold to charge": the fire bolt is now held for a full `SpellChannel.FullTime`.
