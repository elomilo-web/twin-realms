# AUTOPLAY: a bot that plays the whole game and reports what is wrong

```
powershell -File tools/autoplay.ps1 [-NoBuild] [-Minutes 25] [-Only create,melee,...] [-Seed 1234]
```

The game opens on-screen at (60, 60) at 1280x720, unfocusable (a temporary `override.cfg`, removed afterwards). It never captures
the mouse or takes focus, so you can keep working while it plays. Never run it `--headless` (no renderer, no pictures).

Directly: `godot --path . -- --autoplay[=seed] [--autoplay-minutes=N] [--autoplay-only=a,b]`.

## Output: `bot_out/autoplay/<yyyyMMdd_HHmmss_sSEED>/` (copied to `bot_out/autoplay/latest/`)

- `report.txt`: per phase (time, fps, worst frame, spikes, input counts, node/orphan/memory growth, what it did, its issues), every
  issue grouped by severity, suggested improvements (heuristics).
- `issues.json`: `{time, phase, kind, severity, detail, count, shot, position, backtrace}`; written after every phase, so a killed run
  keeps its findings.
- `timeline.txt`: what the bot did, second by second.
- `shots/*.png`: half-size pictures every 20 s, at each step worth seeing, and on issues (rate-limited per kind).

## Phases (`-Only` takes these names)

| phase | what |
|---|---|
| create | title screen, "Create a hero", creator dice (Shift+R / R), every tab (Page Down), "Begin the journey", load time |
| move | walk, sprint (speed and stamina), strafe, back-pedal, jumps, sneak, climb to higher ground, swim and dive in a lake, roam |
| camera | orbit, pitch, zoom, first person and back, lock-on / cycle / release, the camera turned between village houses |
| melee | fights with light chains, held chains, heavies, guard and parry taps, side-steps and rolls, backstabs, loot, a kill quest |
| skills | every learned skill from the hotbar on a stunned target, channelled holds (spell circles), a bow for bow skills |
| build | build mode, dig with every pickaxe tier (times compared), place blocks, chop trees with axes |
| menus | every menu by its key, safe buttons inside, the menu bar tabs, pause menu, every Settings tab; text checks |
| loot | chests, gathering nodes, drops from quick kills |
| mount | horse on, trot and gallop speeds, jump, off |
| updraft | ride the nearest updraft to its sky island and walk on it |
| town | talk to village NPCs (answers, shops), the home storage |
| sleep | the home bed at night |
| death | die to a strong brute (or /kill), respawn, health and statuses after |
| dungeon | nearest dungeon door, fight through to the boss, descend pad, exit pad |
| lair | Scarletta's lair gate (hero raised to level 60 with level gear), the boss fight |
| travel | fast travel from the map, realm shift and back |
| inventory | the pack by its own clicks: take off and put back every worn slot (stats change, nothing duplicates or vanishes), swap weapons, Sort, drop by right-click, step away and pick it up, sell one item at the merchant |
| craft | every station with a recipe list (hand, crafting table, smithing, jeweler, alchemy, rune): its block set beside the hero and opened by Interact, one recipe picked in the book with granted materials and made; cooking at a cooking station. Checks the materials paid and the result arrived |
| quest | an open kill quest from its giver's dialog: Accept, the journal shows it, kill what it asks, Report and Claim reward (gold, xp, item) |
| fish | the nearest lake shore: rod out, cast, strike on the bite, reel (holds while the fish is right of the zone), the catch arrives; a boat put on the water by Interact, boarded, rowed 30 m, left |
| pet | a weakened wolf caught with a Soul Cube (throw key), the pet comes out, follows a 15 m walk and hurts a wolf attacking the idle hero |
| save | pause > Save game > Quit to title (twice), Play on the hero's card; level, xp, gold, pack, worn gear, skills, hotbar, quests, home storage, materials, pets and position (within 4 m) must be as saved |

The hero's class and race come from the seed (`classes[seed % n]`, races by `seed / n`), so the classes rotate over runs and every
class's skills get tested. The end of `report.txt` has a `== COVERAGE` list: each phase ran or skipped, and per feature whether it
ran and why not. "Quit to title" reloads the main scene: the bot node lives under the tree's root, so it plays on through the reload.

Without `create` in the run, a hero is made straight through the new-game hook. After entering the world the bot applies dev grants
(level 30, gear in every slot, all skills, every tool tier, horse, every place known, potions, gold), so every feature is in reach.
The bot uses its own save and settings (`user://autoplay_save*.json`, `user://autoplay_settings.json`, sound off), never yours.

## Detectors (issue kinds)

- Logs: `csharp_exception`, `godot_error`, `godot_warning`, `script_error`, `shader_error` (OS.AddLogger; godot.log tail as fallback),
  unhandled and unobserved task exceptions.
- Hero: `fell_out_of_world`, `no_ground_below`, `hero_in_geometry`, `hero_stuck` (3 s pushing without moving), `hero_stuck_path`,
  `hero_nan`, `hp/mp/st_out_of_range`, `dead_with_hp`, `gold_negative`.
- Camera: `camera_in_geometry`, `camera_view_blocked` (wall between camera and hero), `camera_under_terrain`.
- Frames: `frame_spike` (>150 ms), `hitch` (>500 ms), fps per phase, `slow_load`; memory: `leak_orphans`, `leak_nodes`,
  `leak_resources`, `leak_memory` per phase.
- Monsters: `monster_frozen`, `monster_sliding`, `monster_never_arrives`, `monster_fell_out`, `monster_nan`, `corpse_not_freed`.
- Numbers: `number_zero`, `number_absurd`, `number_nan`; `cooldown_stuck`; `items_vanished`; `quest_not_progressing`;
  `kill_not_counted`; `fight_no_damage`; `skill_no_effect`; `channel_failed`; `backstab_failed`.
- UI: `menu_failed_open`, `menu_failed_close`, `menu_tab_closed`, `paused_after_close`, `ui_missing_button`, `ui_click_missed`,
  `text_clipped`, `text_offscreen`, `text_small`; pictures: `blank_screen`, `magenta_pixels`.
- Features: `jump_failed`, `sneak_failed`, `swim_never`, `dive_failed`, `lockon_failed`, `first_person_failed`, `dig_failed`,
  `place_failed`, `chop_failed`, `mount_failed`, `updraft_failed`, `sky_island_missed`, `interact_no_effect`, `interact_focus_miss`,
  `no_respawn`, `dungeon_enter_failed`, `descend_failed`, `lair_enter_failed`, `travel_failed`, `realm_shift_failed`, and others.
- Round 16: `unequip_failed`, `equip_failed`, `item_duplicated`, `item_vanished`, `gear_no_stat_change`, `weapon_swap_failed`,
  `drop_not_picked_up`, `sell_failed`, `sell_wrong_gold`, `station_use_failed`, `craft_button_disabled`, `craft_cost_wrong`,
  `craft_no_result`, `cook_no_result`, `quest_not_offered`, `quest_not_in_journal`, `quest_turn_in_failed`, `quest_reward_*`,
  `rod_not_out`, `fish_catch_nothing`, `boat_place_failed`, `boat_board_failed`, `boat_leave_failed`, `cube_throw_failed`,
  `pet_not_out`, `pet_not_following`, `pet_not_fighting`, `quit_to_title_failed`, `save_slot_missing`, `save_load_mismatch`,
  `save_load_position`, `creator_pick_lost`.
- Bot: `phase_watchdog` (a phase overran its budget and was stopped), `phase_threw`, `goal_timeout`.

## How it plays

- Keys go through the real input path: `Input.ParseInputEvent` with `InputEventAction` for held actions (so the game's stuck-key
  release does not drop them), key events for taps (creator keys, the build hotbar numbers), clicks as mouse button events at the
  button's window position, the wheel for zoom. `Player.BotKeys` lets the hero read input without a captured mouse.
- The camera turns through the rig's own math (yaw/pitch) because mouse motion is only read while captured.
- A goal-driven walker with stuck detection: jump at steps, back off and side-step, then a short logged teleport (counted as
  `short-cuts` in the report). Trips over 140 m are hopped.
- Seeded randomness (`-Seed`) for routes, attack mixes, menu buttons; the same seed replays the same choices.
- Never hangs: each phase has a watchdog (its budget, scaled to the time left), a global limit (default 25 min), and the script kills
  the game 6 min past it. A phase that throws is recorded and the next one starts after a cleanup (menus closed, keys released,
  out of build mode / sneak / mount / dungeon, spawned monsters freed, healed).

## Not covered / limits

- Real mouse motion for the camera (rig math instead), and the mouse-capture path itself.
- Crafting makes one recipe per station with granted materials (gathering them is the loot phase's); the forge designer and
  Spellcraft are not worked through.
- Fishing: the rod and its cast/reel read the mouse capture (Fishing.cs), not `Player.BotKeys`, so with the mouse free the bot drives
  the rod by code (Toggle / Cast / StartReel / DevHold) and says so in the timeline and the coverage list.
- Multiplayer, the online login, the launcher/updater.
- Dev grants and short-cut teleports skip natural progression; level-gating and long walks are not tested.
- Map fast travel calls the map's own travel action rather than clicking the exact spot on the map.
