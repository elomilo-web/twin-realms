# Combat
Purpose: Hit data, damage mitigation, status effects, hit-stop game feel and the weapon basic-attack chain builder.
## Files
- `scripts/Combat.cs` (74 lines): HitInfo, angle helpers, floating damage text. Key: `With()` L27, `AngDiff()` L39, `YawTo()` L41, `Spawn()` L48, `SpawnRemote()` L55
- `scripts/Status.cs` (97 lines): damage types, resist/penetration mitigation, status effects (DoT, root, stun). Key: `Mitigate()` L33, `Mask()` L45, `FromMask()` L47, `TypeColor()` L53, `Add()` L69, `Tick()` L90
- `scripts/Feel.cs` (67 lines): hit-stop and recoil tuning. Key: `Load()` L17, `ForHit()` L46, `HitStop()` L55, `Tick()` L65
- `scripts/Attacks.cs` (186 lines): attack chain styles per weapon, sockets, mods, resolve to AttackStep. Key: `Build()` L81, `Resolve()` L136, `SetChain()` L114, `UnlockStep()` L96, `RankUp()` L108, `Steps()` L73
- `scripts/UiAttacks.cs` (92 lines): basic-attacks menu to edit chains. Key: `OpenAttacks()` L16
- Training dummies (scripts/TrainingDummy.cs, data/training.json): hits go through the normal Enemy.Incoming / ApplyStatuses path, so the DPS meter shows real mitigated damage (dummy armor/mr/res in enemies.json "trainingDummy"); DoT ticks count as "DoT".
## Scenes / nodes
Built in code; damage numbers spawned as world-space labels at hit position. Melee resolved in Player.ResolveMelee (see [[player]]).
## Data
data/attacks.json, data/status.json, data/feel.json.
## Links
[[player]] [[enemies]] [[skills_vfx]] [[spellcraft]] [[animation]] [[camera]] [[ui]] [[progression]]
## Scores
- visuals 4/10: combat_swing shows a giant translucent glass-blade smear and a purple sparkle; no blood, sparks, impact flash or decals; reads cheap.
- feel 6/10: hit-stop, recoil, statuses and combo chains are in; lacks impact audio/VFX sync and enemy hit reactions are untested here.
- code 7/10: data-driven, compact files, clear static APIs.
## Ideas
- Impact VFX burst (sparks on metal, dark blood mist on flesh) spawned in `Combat.Spawn()` L48 neighbours or a new Impact.cs.
- Replace swing smear mesh with a thin additive trail tied to weapon bone, dimmer and shorter.
- Stronger hit-stop scaling for heavy/killing blows in `Feel.ForHit()` L46.
- Poise/stagger meter on enemies, consumed in `Status.Add()` L69.
- Muted gothic damage numbers (desaturated, smaller, serif) in `Combat.Spawn()`.
- Parry riposte window data-driven via data/feel.json.
- Combo cancel windows per step in `Attacks.Resolve()` L136.
## Dodge, guard, parry, held backstab (2026-12-05)
- Dodge i-frames: every damage path to the hero goes through Player.TakeHit, which checks IFrames first (melee hitboxes, projectiles, AoE, raid RaidHit, Scarletta, Shadow Duel, network hits from the host). Status ticks (burn, poison) are not dodged, on purpose. The bug was in EnemyStrike.StrikeTick: a blow that met the invincible window stayed live for that hero, so a roll through the foe (or a long active window) was hit the frame the window closed, right after "Perfect dodge!". Now a dodged blow cannot strike that hero again (game.roll.dodgeWholeStrike). Also roll / backstep / sidestep iStart 0.06 / 0.03 -> 0, a dodge press is kept roll.buffer s while the hero cannot dodge yet, Scarletta's grab misses any dodge window (it checked only Rolling).
- Perfect dodge (PlayerCombat.Dodged): adds perfectDodge.bonusIFrames s of invincibility, whoosh, rumble, camera kick, on top of the slow-mo (offline only), flash, ring and counter window.
- Guard: Inputs.Guard (F / LB / L1) now raises with every weapon and bare fists (guard.anyWeapon; it was shield or two weapons only, PlayerDual.CanGuard, which is why parry "did not work"). No shield: weapon-class share guard.weapon.*, stamina guard.staminaBase + damage x stamina.blockPerDamage x guard.weaponStaminaMul; 0 stamina = guard break. Never in build mode (L1 = next build slot; PadInput already gives LB to the build layer, the guard also checks BuildMode).
- Parry (Enemy.Parried, EnemyStrike.cs): every ordinary foe's poise breaks, it reels parry.stun (humanoids) / parry.beastStun s, open to the quick riposte and the held backstab. Bosses (Def.Boss, raid, Scarletta, Shadow Duel) reel parry.bossStun s only (Enemy.CritOk).
- Held backstab (PlayerCombatBackstab.cs, EnemyBackstab.cs, CineCam.cs): behind a reeling foe or one not hunting this hero (rearArc, holdRange) the HUD shows "Hold [attack key] — Backstab"; holding backstab.hold s snaps the hero behind, CineCam takes a close low shot with letterbox, the critical stab (attacks.json critical.anim) plays slowed, its blow x cineMul goes through the normal hit path (online: PuppetHit sends it to the host), hit-stop + slow-mo (offline), blood, shake; Enemy.Knockdown tips the body face down from the feet (code pose, the flinch clip held), it rises after downTime or stays down dead. A tap is still a normal light attack / the quick crit. Friends see the damage and the stun, not the face-down pose (local visual).
