# Player
Purpose: The hero controller: movement, roll, weapons (sword/bow/wand/staff), block/parry, spells, potions, downed/raid rules, macros and input binding.
## Files
- `scripts/Player.cs` (792 lines): CharacterBody3D hero, god-class for locomotion + combat dispatch. Key: `_Ready()` L56, `Facing()` L134, `AddXp()` L145, `TakeHit()` L160, `Revive()` L245, `Teleport()` L256, `ToggleMount()` L264, `AimPoint()` L273, `ResolveMelee()` L354, `FireWeapon()` L401, `_PhysicsProcess()` L478
- `scripts/PlayerDowned.cs` (144 lines): partial; party-raid downed state, revive channel, boss grab. Key: `DownedAllies()` L28, `BeginRevive()` L35, `CancelChannel()` L57, `StartGrab()` L96, `ReviveHere()` L127
- `scripts/PlayerMacros.cs` (89 lines): partial; two scripted action macros per hero. Key: `MacroAction()` L22, `StopMacro()` L42
- `scripts/Inputs.cs` (139 lines): registers InputMap in code, rebinding, key naming. Key: `Setup()` L39, `Rebind()` L89, `ResetAll()` L103, `ApplyBinds()` L76, `KeyOf()` L131
## Scenes / nodes
Built in code. Player (Instance singleton) has children "Model" (HeroRig, L85) and "Avatar" (Avatar, L90); camera lives in [[camera]] CameraRig.
## Data
data/feel.json (run/sprint speeds via Feel), data/tuning.json, data/progression.json, data/races.json (via Races.Look).
## Links
[[camera]] [[combat]] [[animation]] [[skills_vfx]] [[spellcraft]] [[ui]] [[network]] [[progression]] [[loot]] [[core]]
## Scores
- visuals 3/10: closeup shows a flat grey-shirt peasant with a plastic black disc shield; no cloth detail, no armour read, nowhere near Elden Ring silhouette.
- feel 6/10: roll, block, parry, mount and macros exist and are data-tunable, but no readable weight or stamina-gated commitment.
- code 4/10: Player.cs is a 792-line god class with partials bolted on; hard to test.
## Ideas
- Split locomotion out of `Player.cs` `_PhysicsProcess()` L478 into PlayerMove.cs partial to make tuning isolated.
- Add stamina-gated roll/sprint with i-frame window data in data/feel.json, read in `Player.cs` roll code.
- Lock-on targeting using `AimPoint()` L273 plus CameraRig soft-lock (see [[camera]]).
- Heavy attack charge (hold) in `ResolveMelee()` L354 with distinct hit-stop via `Feel.ForHit()`.
- Footstep surface events (stone, grass, mud) from `_PhysicsProcess()` to the audio system.
- Gothic armour sets: swap `HeroRig.ApplyGear()` look for cloaks, hoods and worn leather instead of flat tunic.
- Add input buffering (0.15s) for attack/roll in `_PhysicsProcess()` to tighten responsiveness.
## 2026-12-05 capes (AvatarCape.cs)
- Chibi hero capes (kaykit capeParts and kc_gear cape pieces) are re-skinned onto an added bone `cape_swing` (child of spine_03, hinge at the cape top). `CapeSwing` (SkeletonModifier3D, last on the skeleton) swings it as a stiff plate: gravity + wind from the avatar's own speed, spring-damped, clamped 2.5-78 deg back, pushed behind pelvis/thigh/knee/shin/foot circles (radius capped by rest room) and above the skeleton floor when sitting. Optional tunables: data/avatar.json kaykit.capeSwing {use, minDeg, maxDeg, drag, spring, damping, offset, flutter, legR, footR}. Wings hide the cape meshes, so the bone rests.

## Hunger (2026-12-05, scripts/PlayerHunger.cs, data/hunger.json)
- Meter 0..100 saved as PlayerStats.Stead.Hunger (-1 = full). Drains 0.9/min, x2.2 sprinting, x1.6 fighting, x1.8 swimming, paused in towns (townMul 0) and the arena.
- Well fed (>=75): +1 HP/s. Hungry (<=25): "hunger" debuff stRegenP -40. Starving (0): -0.6 HP/s, never below 1 HP.
- Eat: dishes (Cooking.Eat fills the dish's hunger value) or raw foods by clicking them in the pack (UiStations.SteadPackCell hook). Auto-eat below 20 when not fighting. HUD: food bar beside MP/stamina (Hud.cs calls HudCanvas.HungerBar).
- Hooks in Stead.cs SteadTick: HungerTick, TrampleTick (farmland), BucketFillInput.
- 2026-12-05 Interaction is aimed (InteractFocus.cs, data/interact.json; Player.ScanInteract calls InteractFocus.Pick): in range (3.4 m) AND looked at. The 'interact' node under the crosshair ray wins; else the lowest score = angle from the camera's centre ray (from the hero's head in third person) + distWeight deg/m, inside maxAngle 40 (third person also within facingMax 100 of the hero's facing; under closeRange 1 m only the flat angle counts). Pad: the hero's facing counts too (padAngle 45) + padSnap for the current pick; stick = anti-flicker bonus. The pick gets a pulsing gold rim + outline as MaterialOverlay (old overlay, e.g. CharRim, restored) or a ground ring when it has no mesh; InteractFocus.Clear when the mouse is freed. Gather nodes show their world prompt faint unless they are the pick.
