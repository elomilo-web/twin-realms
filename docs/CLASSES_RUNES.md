# Class proficiency, the caster rule and trigger runes

2026-12-05. The owner: "make runes that trigger spells and skills under different circumstances consuming mana or stam based on skill but
does not require you to learn the skill to use, also lock weapon types behind classes, the beginning skill tree node gives what type of
weapons you can hold and armor you can wear, also unless gear is enchanted with a Magica Attunement you must have a magic caster weapon to
do magic unless skill or rune overrides that or enchantment".

Code: `scripts/Proficiency.cs` (proficiency and the caster rule), `scripts/TriggerRunes.cs` (trigger runes). Data: `data/classes.json`
(`weapons`, `armor`, `proficiency`), `data/weapons.json` (`caster`), `data/skills.json` (`anyWeapon`, the `unbound` support),
`data/runes_inscribe.json` (`attunement`), `data/runes_trigger.json`.

## 1. Gear proficiency

Each class's **start node** in the skill tree grants the weapon types it may wield and the armour weights it may wear
(`classes.<id>.weapons` / `armor`; hover the start node in the tree to see them). `shield` in the weapon list = shields.

| Class | Weapons | Armour |
|---|---|---|
| Warrior | sword, axe, mace, flail, greatsword, greataxe, warhammer, halberd, spear, shield | cloth, light, heavy |
| Ranger (`rogue`) | bow, crossbow, javelin, kunai, dagger, sword, scimitar | cloth, light |
| Mage | staff, wand, dagger | cloth |
| Paladin | mace, flail, warhammer, sword, greatsword, shield | cloth, light, heavy |
| Berserker | greatsword, greataxe, axe, warhammer, colossal, colossal axe, colossal hammer, scythe | cloth, light |
| Assassin | dagger, claws, kunai, rapier, whip, crossbow | cloth, light |
| Spellblade | sword, rapier, scimitar, katana, dagger, wand | cloth, light |
| Cleric | mace, flail, staff, wand, shield | cloth, light |
| Druid | staff, scythe, spear, dagger, wand | cloth, light |
| Necromancer | staff, wand, scythe, dagger | cloth |
| Warlock | wand, staff, dagger, whip | cloth |
| Lancer | spear, halberd, javelin, sword, shield | cloth, light, heavy |
| Warden | axe, greataxe, mace, sword, spear, shield | cloth, light, heavy |
| Monk | claws, staff, spear (and fists) | cloth, light |
| Bard | wand, lute (cittern), rapier, dagger, whip | cloth, light |
| Shaman | staff, wand, mace, axe, shield | cloth, light |
| Samurai | katana, sword, spear, halberd, bow | cloth, light, heavy |
| Chronomancer | staff, wand, dagger | cloth |

- **Everyone**: the improvised weapons (`proficiency.anyone`: pan, broom, ladder, door, anchor, lamp post, fish, chair, torch, spade,
  pitchfork). Capes, trinkets, tools and pet gear are open to all. Fists need nothing.
- **More from the tree** (`proficiency.nodes`, granted while the hero holds the path's branch node): Gladiator: sword, axe, mace, spear,
  shield, light armour. Wayfarer: dagger, bow, crossbow, javelin, light armour. Fortune Seeker: rapier, scimitar, whip, kunai.
  Elementalist: wand, staff. Shapeshifter: claws, staff.
- **Hybrids** (`crossStart`): taking another class's start node (the point a hybrid pays to build across the centre) also teaches that
  class's weapons and armour.
- **Armour weight** is read from the piece's name (`proficiency.words`): the first word that is a listed word (or its plural) decides;
  no listed word = cloth. Heavy: plate, iron, steel, mail, cuirass, hauberk, lamellar, gauntlets, sabatons, greaves, helm... Light:
  leather, hide, fur, bone, bark, jerkin, harness, brigandine, surcoat, bracers, vambraces... Cloth: silk, robe, vestments, longcoat, hat,
  hood, cap, circlet, crown, wraps, gloves, boots, treads, sandals. Every class's starting gear fits its own class.
- **Refused**: clicking gear the hero cannot use says "Requires: Heavy armour proficiency: your class cannot use ..." and nothing moves.
  Pack cells of such gear get a red tint and a red cross; the tooltip shows "Requires: <Sword / Heavy armour> proficiency" in red with
  the classes (and tree paths) that can use it. Armour tooltips show their weight ("Rare Armor (heavy)").
- **Old saves** (and the online server's raw save JSON): on load, worn gear the hero is not proficient in comes off into the pack, or into
  home storage when the pack is full (28); nothing is dropped. A note after the welcome banner lists what moved. The same happens at once
  in play when the proficiencies shrink (refunding a branch node or another class's start: `Proficiency.Check` in `Game.Notify`).
- **Bypass**: admin god mode (`/god`) and dev / bot launches (`proficiency.bypassArgs`: `--bot`, `--shots`, `--animetool`, `--devcapture`,
  `--worldlab`...) skip proficiency and the caster rule, so the self-tests keep their test gear.

## 2. The caster rule

Spells (skills tagged `spell`, and every crafted Spellcraft spell) need a **caster weapon** in either hand: types with `"caster": true`
in `data/weapons.json` (wand: wands, rods, orbs, scepters, tomes, seals; staff; the bard's lute). Weapon skills (melee, spin, leap,
dash...) are unaffected. Lifted by any of:

- **Magica Attunement**: an inscription rune (`attunement`, levels I-III: attune, then also -5% / -10% spell mana cost) for weapons and
  armour, carved and inscribed at the Rune Table. It is the stat key `attune`; the Cleric and the Spellblade have it as a class mod
  (`classes.<id>.mods.attune`: they fight with a mace / sword and their class magic was built around it).
- **`anyWeapon: true`** on the skill (`data/skills.json`): Healing Light (every class's heal); the Paladin's Smite, Consecrate,
  Resurrection, Hymn of Valor, Aegis Chorus, Unbreakable Will; the Spellblade's Arcane Surge and Mirror Ward; Stoneskin (Warden);
  Inner Peace and Iron Body (Monk); Blood Rite (Berserker); the dual-wield spells Twin Bolt, Elemental Cross, Fire and Frost, Spellweave.
- **Unbound Casting**: a Skill Rune (support `unbound`, family Arcane Triggers, rune `srune_unbound`, crafted at the Rune Table) socketed
  in the skill: it needs no caster (costs 10% more).

The check lives in `Player.WeaponTagOk`, so the hotbar, macros, auto-casts (Arcane Loop, Retaliation...) and spell channels all obey it.
Casting says "You need a caster weapon (or Magica Attunement)"; the hotbar greys the skill and its hover tip adds the reason. Trigger runes
are not bound by it (the rune is the magic).

## 3. Trigger runes

Design: a trigger rune **is an inscription rune**. `TriggerRunes.AddTo` puts every rune of `data/runes_trigger.json` into the inscription
list when `Inscriptions` loads, so it is carved on the Rune Table's crafting grid (group "Trigger runes"), is a pack material
`irune_<id>_<level>`, is inscribed / erased on the Inscribe bench, takes one of the item's rune slots (rarity: 1-3; `perItem` = at most one
trigger rune per item), glows on the gear and saves in `Item.Ins` (id -> level), so old saves and the server need nothing new. This fits
better than item sockets (gems use those) and keeps one bench for all rune work.

While the item is worn (and not worn out), the rune casts its **skill** (any skill, learned or not) when its **condition** happens:

- it pays the skill's own mana / stamina cost (short of it: it does not fire);
- then waits max(the skill's cooldown, the rune's `cd`, `minCd` 2 s);
- the skill is cast as the hero casts (spell power, level, cooldown / cost bonuses) at rank `rank[level - 1]` (1 / 3 / 5: +15% damage per
  rank), with no Skill Runes; aimed at the given foe (the attacker, the dodged foe), else the current target, else the nearest foe within
  25 m, else the hero (placed spells land at the hero's feet). Movement skills slam where the hero stands, as auto-casts do;
- it casts through `Player.Execute`, the path every cast uses (as auto-casts do), so friends see it like any other cast.

Conditions: `hit` (a blow lands on you), `lowhp` (health falls below p%, default 30; once per fall, retried while on cooldown), `crit`
(your weapon crits), `kill` (you slay a foe), `dodge` (a blow passes through a roll or hop), `perfect` (a perfect dodge), `parry`, `block`
(a blow on your guard), `spell` (you cast a spell: hotbar, macro or channel start), `timer` (every p s in combat with a foe near, default
10), `lowmana` (mana falls below p%, default 25).

| Rune | Condition | Casts | Rune cd | On | Material |
|---|---|---|---|---|---|
| Frostguard | when you are hit | Frost Nova | 8 s | armour | frost core |
| Last Light | health below 30% | Healing Light | 40 s | armour | holy core |
| Storm Fang | on a critical hit | Chain Lightning | 4 s | weapon | storm core |
| Soulfire | when you slay a foe | Firebolt | 2 s | weapon | ember core |
| Shade Step | when you dodge a blow | Shadow Bolt | 3 s | armour | shadow core |
| Mirage | when you dodge perfectly | Mirror Ward | 20 s | armour | crystal |
| Judgement | when you parry | Smite | 4 s | weapon | holy core |
| Bulwark | when you block | Stoneskin | 20 s | armour | iron bar |
| Spell Echo | when you cast a spell | Ice Lance | 5 s | weapon | frost core |
| War Drum | every 15 s in combat | War Cry (stamina) | 15 s | armour | bloodroot |
| Quickening | mana below 25% | Accelerate | 30 s | armour | moonpetal |

Recipes (Rune Table, "Carve runes" > Trigger runes): level I = 2 rune shards, 3 arcane dust, 1 of the material; II = 3 shards, 5 dust,
1 silver bar, 2 of the material; III = 5 shards, 7 dust, 1 mithril bar, 1 void essence, 3 of the material (`costBase` + `mat` x `matN`).
Inscribing costs gold like any inscription (20 / 60 / 150).

Loot: each ordinary kill has a 0.6% chance (bosses 25%) to drop one of Frostguard, Last Light, Storm Fang, Judgement, Soulfire (level I
75%, II 22%, III 3%), handed out with the kill's materials (shared kills go through the host's kill rewards).

Tooltips: the rune in the pack, on the bench and on inscribed gear reads like "When you are hit: casts Frost Nova (rank 3). Costs 31 mana.
8 s cooldown." (the numbers are the hero's own at that moment).

## Uncertain / to check in play

- Online clients: the `kill` condition fires where the monster's death is run (offline, or the host / dungeon owner); a client's kill on
  a host-run monster may not reach its runes.
- `crit` follows the existing "Critical Trigger" hook (melee swings and weapon skills), not crits from projectiles.
- Armour weight from names: uniques or set pieces with unusual names fall back to cloth (wearable by all).
