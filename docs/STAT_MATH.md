# Stat math: how every number is worked out

Audit and rescale, 2026-12-05. All damage and defence formulas now live in one file, `scripts/DamageMath.cs`. Combat and the tooltips (item cards, the Character window, skill cards) call the same functions, so they always agree.

## 1. The number scale

Every **absolute** number was multiplied by one factor, **F = 0.4**, where it is defined. The factor is stored in `data/stats.json` under `"scale"`, along with `version` and `enemyArmorK`.

| Scaled x0.4 | Not scaled |
|---|---|
| health (base, per level, per Vitality, item health, `hp` keys) | percentages (`*P`, crit, attack speed, resistances, block, leech) |
| weapon and item damage, `weaponBase`, weapon scaling per attribute point | multipliers (weapon factor `dmg`, combo steps, crit damage, spell power) |
| armor (`def`), magic resist (`mr`), flat penetration (`armorPen`, `magicPen`) | attribute points |
| health regeneration (`regenHp`, `hpRegenPerVit`) | mana, stamina, their costs and regeneration |
| conversions (`magToDmg`, `magToBow`, `strToBow`) | gold, experience, prices (Item.Value is compensated) |
| spell base damage (`skills.json` `dmg`, `lvl`), the heal/buff burst, form spell power | time, ranges, speeds |
| the reference hero monsters are measured against (`scaling.hero`), hero armor K (`scaling.armor`) | monster `hp` and `dmg` in `enemies.json` (they are only relative inputs to the reference hero) |
| monster armor and magic resist, the enemy armor K (100 to 40), shred per stack (8 to 3.2), its armor floor (-50 to -20) | pet battle stats (pets have their own scale; only the world multipliers changed) |
| NPC and guard health, lava damage per second | |

Because health, damage and armor all moved by the same factor, these stay exactly as they were:

- time to kill;
- the share of a health bar that one blow takes;
- the share of a blow that armor stops, since K moved with armor;
- the worth of one attribute point.

**Couplings between scaled and unscaled numbers, corrected so they behave as before:**

| What | Before | Now |
|---|---|---|
| mana leech, mana per point of damage | `dmg x mleech%` | `dmg / F x mleech%` (`DamageMath.ManaLeech`) |
| mana shield, mana per point absorbed | 1 | 1 / F |
| stamina per point of damage blocked (`stamina.blockPerDamage`) | 0.3 | 0.75 |
| poise per point of armor (`poise.heroPerDefense`) | 0.35 | 0.875 |
| block per point of shield defense (`guard.perShieldDef`, new key) | 0.012 | 0.03 |

### Typical magnitudes

The example hero is a warrior with a sword who puts 2 points per level into Strength. Gear is rare (x1.7) at the hero's own level: a weapon, plus armor, helmet and boots for defense. "Monster" means the reference monster.

| Level | Sword hit (before → now) | Health, no gear health | Armor (cut vs same level) | Reference hero hit / health | Wolf hit / health |
|---|---|---|---|---|---|
| 1 | 29 → **12** | 157 → **63** | 10 → **4** (35%) | 4.8 / 44 | 3 / 22 |
| 10 | 95 → **38** | 229 → **92** | 44 → **18** (38%) | 32 / 224 | 15 / 143 |
| 30 | 242 → **97** | 389 → **156** | 119 → **48** (38%) | 92 / 624 | 41 / 413 |
| 60 | 462 → **185** | 629 → **252** | 230 → **93** (38%) | 182 / 1224 | 80 / 818 |

(Level 1 comes out about 7% higher than an exact x0.4. Item rolls are now rounded instead of floored, which matters for small numbers.)

## 2. Attributes and the stat pipeline (`StatPipeline.cs`)

**Stages:** Base > Race > Class > Level > Gear > Gems > Passives > Life > Buffs.

**How a line is worked out:**
1. Add the flat steps.
2. Multiply by each % group as ×(1 + sum/100). A group never goes below `pctFloor` 0.1.
3. Multiply by the "more" factors.
4. Round.
5. Apply the caps in `data/stats.json`.

Hovering a row in the Character window shows the steps.

Attributes count every point, including the starting 5. Wisdom, Agility, Luck and Endurance add their keys per point past 5 (`data/stats.json` `attributes`).

The defaults below are in `data/tuning.json` `game.player`.

| Line | Formula |
|---|---|
| maxHp | 40 + 3.2 x level + 2.8 x Vit + item health + `hp`, x `hpP` |
| maxMp | 50 + 2 x level + 6 x Mag + item mana + `mp`, x `mpP` |
| maxSt | 90 + 3 x Dex + `st` |
| defense (armor) | 0.2 x Vit + item defense + `def`. Rounded; it used to be truncated. |
| atkSpeed | 1 + 0.012 x Dex, x `aspd`% (and +15% when dual wielding) |
| critChance | 0.05 + 0.005 x Dex + `crit`/100 |
| critMult | 1.8 + `critD`/100 |
| spellPow | 1 + 0.08 x Mag + 0.02 x level, x `spellP`, gear spell power, `allP` |
| wpnDmg (weapon hit) | see section 3 |

## 3. Weapon damage (`StatPipeline.Wpn`, `DamageMath`)

```
hit = (weaponBase 2  [wands and staves 1.6]
       + Str x scaling.str + Dex x scaling.dex + Mag x scaling.mag
       + item damage + magToDmg x Mag  (bows: strToBow x Str + magToBow x Mag))
      x weapon factor "dmg"  x off-hand 0.7
      x (melee | bow | spell)%  x <type>%  x class affinity  x allP%
```

- **Which attributes count.** Wands and staves use only Magic. Bows, crossbows and thrown weapons ignore Magic.
- **The `"scaling"` key.** `data/weapons.json` now gives each class `"scaling": { "str": 0.72, "dex": 0.12 }`, meaning +0.72 damage per Strength point. The loader still reads the old loose `str`, `dex` and `mag` keys.
- **What the item card shows.** "Scales with: STR 72%, DEX 12%". This is damage per point, with the class factor already included (`DamageMath.PerPoint`).

**One swing:**

```
hit x random 0.9-1.1 x combo step factor (attacks.json) x finisher% / power% x crit (x critMult) x riposte
```

Then the monster applies its side (section 5).

**Crit chance** is the hero's chance + the weapon class's `crit` + the attack step's crit bonus.

**Swing timing** (`Player.TryAttack`, `DamageMath.Chain`):

```
max(minSwing, step dur x weight / (aspd x weapon speed x size x step speed)) + max(minRecover, recover / aspd)
```

**DPS on cards:**

```
DPS = hit x average step factor x (1 + chance x (critMult - 1)) x attacks per second
```

This is before the foe's armor.

## 4. Skills (`Skills.Compute`)

- **Weapon skills:** `WpnDmg x mult`.
- **Spells:** `(dmg + lvl x level) x spellPow`. Firebolt, for example, is 8 + 1.28 per level.
- **Heal and buff bursts:** `(3.2 + 0.64 x level) x spellPow`.

All three are then multiplied by:

```
rank x (1 + 15% x (rank - 1)) x runes x skillP%
```

Heals are a share of max health, so they are unaffected by the scale.

The skill card shows "Your hit: ~N fire before enemy armor (8 + 1.28 per level = 20.8, x1.24 spell power)". The number includes the hero's type bonus (`fireP` and so on).

## 5. Mitigation

**Hero hitting a monster** (`DamageMath.Mitigate`, used by `Dmg.Mitigate` and `Enemy.Incoming`):

1. Raw damage is multiplied by the hero's `<type>P`, weaken, execute and rage (`Enemy.AttackerRaw`).
2. Physical damage is cut by armor. Every other type is cut by magic resist.
   - Effective R = R x (1 - pen%) - flat pen.
   - Damage is multiplied by K/(K+R), with **K = 40**. A foe with 40 armor halves a blow.
   - Negative R multiplies by 2 - K/(K-R).
3. Damage is then multiplied by (1 - the type's resistance %, capped at 90%).
4. `true` damage ignores all of this.

A monster's armor is `Def.Armor x (1 + 0.04 x (level - 1)) - shred`, never below -20.

**Monster hitting the hero** (`DamageMath.HeroTakenMul`, used by `Player.TakeHit`):

- **Physical:** damage x K/(K+armor), with **K = 5.6 + 2.4 x the attacker's level** (`progression.json` `scaling.armor`). Armor equal to 5.6 + 2.4 x the attacker's level halves a blow.
- **Other types:** the same formula with magic resist = armor x 0.5 + `mr`, then x (1 - resistance %, capped at 75%).
- **After that:** statuses, block, mana shield, ward and evade. The final value is a whole number, at least 1.

**Block reduction** = clamp(0.55 + shield defense x 0.03 + block%, 0.5, 0.92).

The Character window now shows the cuts: Armor "18 (-38%)", Magic resist "9 (-24%)", Fire "15% (-35%)". Each row explains itself on hover.

## 6. Status effects (`data/status.json`)

- **Damage over time:** every 0.5 s it deals max(1, the triggering hit x pow x stacks x 0.5). It follows the hit, so it is on the new scale automatically.
- **Shred:** each stack removes 3.2 armor (it was 8).
- **Slow, amp and weaken:** these are shares, so they are unchanged.

## 7. Monsters, zones, raids (`Progression.cs`)

**The reference hero:**
- hit = 4.8 + 3 x (level - 1);
- health = 44 + 20 x (level - 1).

Before the rescale these were 12 + 7.5 x (level - 1) and 110 + 50 x (level - 1).

**Monster health and damage:**
- Health = hits(base hp) x reference hit.
  - hits = 4.5 x (hp/50)^0.7.
  - Bosses (base hp 580 or more) use 80 x (hp/1500)^0.35.
- Damage = hitPct x reference health, with hitPct = 0.065 x (dmg/10)^0.6, capped at 0.2.

**Power floors** keep monsters measured against the actual hero:
- health ≥ 0.6 x hits x the hero's own hit;
- damage ≥ 0.5 x hitPct x the hero's max health.

**On top of that:**
- Dungeon tiers, gear tiers (armor/mr, scaled) and upgrades multiply in.
- Zones set the level range and the gold, XP and loot multipliers. These are not absolute numbers.

**Raid bosses** (`EnemyRaid.RaidAssess`):
- Health sums each challenger's floor and is multiplied by `hpMul` x power.
- Damage is set from the challengers' average health and the armor cut.
- A remote hero's hit is estimated as weapon damage + level x 2.5 x F.

## 8. Healing, regeneration, mana, stamina

| What | Formula |
|---|---|
| Health regeneration | `regenHp` + 0.008 x Vit per second |
| Potions, heals, revives | a share of max health |
| Mana regeneration | 1.5 + 0.05 x Mag (`regenMp`) |
| Mana and stamina | unchanged |

## 9. Items (`Items.Roll`, `Affixes.cs`)

**Rolled stats:**
- stat = (base + level x perLevel) x rarity [1, 1.3, 1.7, 2.3, 3.2], from `tuning.json` `game.items`.
- The result is rounded to a whole number, at least 1 when the roll gives anything.

**Bases and per-level values:**

| Slot | Stat | Base | Per level |
|---|---|---|---|
| Weapon | damage | 1.2 | 0.88 |
| Armor | defense | 0.4 | 0.44 |
| Armor | health | 0 | 0.8 |
| Mana | all slots | unchanged | unchanged |

**Bonus stats:**
- Health 2.4-5.6, +0.88 per level.
- Armor 0.8-2, +0.24 per level.
- Magic resist 1.2-2.8, +0.2 per level.
- Health regeneration 0.4-1, +0.048 per level.
- Armor and magic resist now keep one decimal.

**Sell value:** (damage x 4 + defense x 4 + health x 0.6) / F + mana x 0.6, then the old multipliers. Prices are unchanged.

## 10. Gold and experience

These are unchanged.
- Experience to level: `progression.json` `xp` {40, 20, 6, 0.15}.
- Monster gold and XP: `tuning.json` `monsters`, multiplied by the zone multipliers.

## 11. Save migration (once, automatic)

**Items:**
- Every `Item` carries `Sv` (its scale version). New items start on the current scale.
- An item read from JSON without `Sv` was saved before the rescale. `Item.OnDeserialized` rescales it right then (`DamageMath.MigrateItem`):
  - damage, defense and health x0.4, rounded, at least 1;
  - absolute bonus stats x0.4;
  - the item is then marked.
- Pet gear and tools are left alone.
- Every place an item comes from JSON goes through this: the offline save, the online server's account save (the same `PlayerStats` JSON), the party chest, chest gifts, the auction book and trades. The server needs no change. It stores the raw JSON, and each client migrates when it reads it.

**Heroes:**
- `PlayerStats.StatScale` marks a hero. A save without it is marked when read (`DamageMath.MigrateHero`).
- Hero attributes are points, so nothing else needs changing.

## 12. Audit findings (before the rescale)

**Inconsistencies**
- **Two armor curves.** Monsters used a fixed K = 100, while the hero used K = 14 + 6 x attacker level. Resistances capped at 90% for monsters and 75% for the hero. Both curves are now in `DamageMath.cs` and shown in the UI, but they still differ on purpose: the hero's K follows the attacker's level so armor keeps its value.
- **Spell burst base duplicated.** The heal/buff base (8 + 1.6L) was repeated in `PlayerForm.FormPower`.

**Hidden couplings and opaque formulas**
- **Mana tied to damage.** Mana leech and mana shield turned damage straight into mana. A change of scale would have broken them silently. They are now explicit.
- **Poise, guard stamina and shield block depended on absolute armor or damage.** They are now corrected.
- **The raid's remote hero hit estimate (weapon damage + 2.5 x level) was a guess.** It is still a guess, now on the new scale.
- **Opaque formulas:** spell power is a multiplier, not a number of damage. Weapon scaling was hidden in `str`/`dex`/`mag` triples, and the weapon factor `dmg` multiplied it invisibly. The cards and the Character window now show both.

**Rounding and floors**
- **Rolls were floored.** This cost up to one whole point per stat, which is significant on small numbers. Rolls are rounded now.
- **Armor was truncated in the pipeline.** It is rounded now.
- **Minimum damage of 1.** Hero damage taken and damage-over-time ticks are whole numbers of at least 1. At level 1 a monster blow is now about 2-3 instead of 6-7, so rounding steps are coarser. The average is unchanged, but every blow and tick has a floor of 1.

**Duplicates and dead stats**
- **Duplicate data.** `tuning.json` `files` repeats `progression.json` `scaling` and every monster's armor/mr. Both copies were rescaled, and the `tuning.json` copy wins.
- **Dead stats.** None found in the absolute keys. Every one of `hp, def, mr, armorPen, magicPen, regenHp, magToDmg, magToBow, strToBow` is read.

## 13. Where things are

| Purpose | Location |
|---|---|
| Formulas | `scripts/DamageMath.cs` |
| Pipeline | `scripts/StatPipeline.cs` |
| Monster scaling | `scripts/Progression.cs` |
| Hero damage taken | `Player.TakeHit` |
| Monster damage taken | `Enemy.Incoming` |
| Item card | `ItemSlot.cs` `ItemTip.Show`, calling `DamageMath.TipLines` |
| Character window | `Ui.cs` `OpenCharacterPanel`, with helpers in `UiAttrs.cs` |
| Skill card | `UiSkills.cs` |
| Stat words | `Tree.cs` `TreeDb.StatText` |
| Skill tree generator | `tools/gen_tree.ps1`. It writes old-scale numbers and scales absolute keys x0.4 as it runs. |
