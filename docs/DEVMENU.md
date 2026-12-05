# Dev menu (/dev)

Every tunable value of the game in one panel, with sliders, live where the game can take it.
Code: `scripts/dev/DevMenu.cs` (panel, commands) and `scripts/dev/DevTunables.cs` (discovery, edit layer, save, reload, export).

## Open it

Admins only, in your own world (not as a client in someone else's). Open the command bar with `/`, then:

| Command | What it does |
|---|---|
| `/dev` or `/tune` | open the menu (Esc or controller B closes) |
| `/dev search <text>` | open it with the search filled in |
| `/dev export` | write the changed values (see Export) |
| `/dev list` | print your edits |
| `/dev set <key> <value>` | set one value; keys look like `game:player.hpBase` or `look.json:env.exposure` |
| `/dev reset [key]` | clear one edit, or all of them (a backup goes to `user://dev_tuning_backup.json`) |
| `/dev off` / `/dev on` | play with the game's own values / bring your edits back |
| `/dev reload` | re-read the data files whose systems can reload |

In the menu:

- **Left**: "Start here" (about 50 of the most used knobs: light, sky, ground, trees, grass, the chibi body, speeds, camera, monster sizes), "Changed by you", then the categories in plain words: Look & Light, Sky & Weather, World & Terrain, Blocks, Plants & Trees, Hero Body (chibi), Hero Movement, Combat, Monsters, Animals & Pets, Items & Economy, Gathering & Crafting, Progression & Skills, Camera, Sound & Music, Online, Effects, Interface, Advanced / Other, Advanced / Content data, and "All settings" at the bottom. Hover a category for one line on what is in it; a category with only one group has no sub-list.
- **Rows**: a plain name ("Fog Height Density", "Chibi Head Size"; the raw key such as `look.json:env.fogHeightDensity` and the default are in the tooltip), then the control, `range` (shows the slider's min / max boxes), `default X` and `reset`. The help sentence sits under the name (2 lines; hover for all of it). A changed row is tinted. The group's own notes (`_help`) are in the **About this section** box above the rows (click to open).
- **The dot** in front of each row: green = instant, blue = rebuilds part of the world (the World Lab, below), amber = after a restart. The line under the options repeats this.
- Numbers: slider (hold Shift for fine steps, mouse or arrow keys) and a number box (type and Enter; values outside the slider widen it). Switches: a tick box. Colours: a picker and a hex box.
- Options: **Dock right** (see the world while tuning; remembered), **Pause game** (single player), **Changed only**, **Content data** (the big weapon / item / skill tables), **Disable all my edits**.
- **F1** (or the Play button): play with the menu still on screen, docked and faded; the mouse and keys go to the game. F1 or Esc brings the menu back.
- **The world row**: Rebuild world now, Auto rebuild, Monsters calm, the time of day slider, Freeze time, Fly, No-clip, then room for other lab tools (`DevMenu.LabToolbar`), and a status line saying what the world is doing.

## World Lab (tune the world live)

Start it with **`World Lab.bat`** in the repo root (builds, then runs the Godot exe named in `.devloop/godot_path.txt`, the window one rather than `_console`), or `powershell -File tools/run.ps1 worldlab` (log in `worldlab_log.txt`), or by hand: `Godot.exe --path . -- --worldlab`.

The lab skips the title screen and loads the overworld at Oakhaven with your last played hero (a "Lab Hero" warrior if there is none). For the session: admin rights, monsters calm (untick in the world row), and **the hero is never saved** (nothing in the lab touches your save file; your dev menu edits are saved as usual in `user://dev_tuning.json`). The dev menu opens docked right on "Start here" with Auto rebuild on.

Blue-dot values rebuild their part of the running world about 0.4 s after you stop dragging (or when you press **Rebuild world now**, with Auto rebuild off). This works in any game you host or play alone, not only in the lab; never as a client or on the server.

| Setting | Rebuilds |
|---|---|
| `blocks.json` (block colours, KayKit look, surface layers, ores, reach) | the block chunks around the hero, made again; your placed and dug blocks are kept |
| `world.json` mountains, roads, flattened zones | the home island's far terrain and its collision, then trees, grass and blocks on it; the hero is put back on the ground if needed |
| `env.json` trees, bushes, rocks, flowers | the home island's trees, bushes, rocks and flowers |
| `flora.json` | the grass and ground cover |
| `avatar.json` (KayKit model, chibi head / torso / legs, height) | the hero (with gear) and villagers within 60 m |
| `avatar.json` npcs | villagers within 80 m |
| `enemies.json`, `creatures.json`, `look.json` kaykitMonsters, `avatar.json` enemies | monsters and animals within 120 m (others on their next spawn) |
| `look.json` env / sky / water / terrain | instant (no rebuild needed) |

After a restart only (amber): the block grid (`blocks.json` world.size, chunk, minY, maxY: buildings and saved block changes depend on it), places and buildings (`world.json` pois and the rest), towns, the other lands, props, toon / genshin shading, weather.

Blocks and terrain wait while you are in a dungeon (they rebuild when you are back outside) and while chunks are being made. A rebuild that fails is logged (`[LAB]` lines) and the game goes on; a restart then applies the value.

For other dev tools: `WorldLab.Active` (launched with `--worldlab`), `WorldLab.Request(part)` (parts: blocks, terrain, vegetation, flora, hero, npcs, weapons, monsters, props), `WorldLab.PartOf(file, path)`, and `DevMenu.LabToolbar` (add buttons to the world row).
## What is in it (found automatically)

- `data/tuning.json` "game": every number (and number lists), with the section's `_help` as the description.
- Every `Tune.F` / `Tune.I` path the code uses, also ones not in tuning.json yet ("only in the code": exporting adds them). Found by scanning `scripts/` (editor runs) and by recording every path the game asks for while it runs.
- Every data file in `data/`: numbers, true/false and hex colours, grouped by file and section, with the nearest `_help`. Skipped: text and story tables (npcs, story, skill trees, ear morphs, tips, spell help, observe scenes, release). Big content tables are under "Advanced / Content data".
- New keys and new files that other work adds show up by themselves (press Reload to rescan while the game runs). Unknown files land in "Advanced / Other".

## When a change applies

- `live`: tuning.json "game" values are read by `Tune.F`, which asks the dev layer first; most code reads them when it uses them, so the change is immediate. A value the code copies once at start needs a restart.
- `reload`: the menu reloads that system right after the change: feel.json (hit-stop, recoil, camera, run speeds), look.json env / sky / water / terrain (exposure, tonemap, fog, glow, SSAO, sun and sky colours, ground tints: re-applied to the live world), attacks.json, enemies.json (new spawns), valor, auction, social, dungeons.
- `world` (blue dot): the World Lab rebuilds that part of the world (see the table above).
- `restart`: everything else (block grid, places, gathering, weather, toon / genshin look ...). Saved now, applied at the next start.

Edits are saved in `user://dev_tuning.json` (Windows: `%APPDATA%\Godot\app_userdata\TwinRealms\dev_tuning.json`) and laid over tuning.json and the data files at every start. They are local to this computer. Automated runs (any `--` launch argument such as `--devcapture`, `--bot`, `--server`, except `--no-update`, `--log-casts` and `--worldlab`) ignore them; `--dev-tuning` forces them on.

## Export

The **Export** button or `/dev export` writes only the changed values:

- `user://dev_tuning_export.json` (`%APPDATA%\Godot\app_userdata\TwinRealms\dev_tuning_export.json`)
- a copy in `exports/` next to the game exe (in the editor: the project folder): `dev_tuning_export.json` and a time-stamped one
- the clipboard

The full paths are printed in the command bar. The file has the exact data/tuning.json shape:

```json
{
  "_README": [ "..." ],
  "game":  { "player": { "hpBase": 120 }, "roll": { "iEnd": 0.45 } },
  "files": { "look.json": { "env": { "exposure": 1.0 } }, "feel.json": { "move": { "run": 4.8 } } },
  "_changes": [ "game player.hpBase: 100 -> 120", "look.json env.exposure: 0.92 -> 1" ]
}
```

A change inside a list writes the whole list (tuning.json replaces lists whole).

## Making an export the defaults

1. Merge `"game"` into `data/tuning.json` "game" key by key (same nesting); paths that were "only in the code" become new keys there.
2. Merge `"files"` into `data/tuning.json` "files" key by key (objects merge, lists replace). Or, if the value is better kept in the data file itself, write it there: tuning.json "files" wins over the data file, so remove a tuning.json entry that would hide it.
3. `_README` and `_changes` are notes: leave them out. `_changes` lists old -> new for a quick review.
4. Build, then the owner runs `/dev reset` (the edits are now the defaults, so their rows show no `*`).

## Pick & edit (`/lab pick`, F2 in the World Lab)

`/lab pick` (or **F2** in the World Lab, or after any `/lab` command) frees the mouse: hovering outlines the thing under it with its name and data entry; a **click** selects it and opens the inspector on the left (scripts/dev/LabPick.cs, LabInspector.cs). Every edit applies live to the selection and to everything drawn from the same entry, and is saved as a dev menu edit (shows in `/dev`, written by `/dev export`).

- **Wheel** over the selection = its size (Shift = fine). **Right mouse held** = look around. **Ctrl+Z** = undo (last 40). **Esc** = deselect, then close. "Reset this" clears every edit in the panel; `x` on a row clears that row.
- Hero / NPC / humanoid foe: the clicked body part (nearest bone) plus all KayKit proportions `avatar.json kaykit.chibi` head, torso, legs, **arms, hands, feet** (new), `kaykit.height`, `kaykit.weaponScale`. Hero: model per class (`kaykit.byClass`). NPC: model for this NPC or the whole role (`kaykit.npcs.<id or role>`), tint (`kaykit.npcTint.<id or role>`, new).
- Held weapon: `weapons.json kaykit.fit.<kit model>` scale, x/y/z grip offset, rx/ry/rz turn (new; scaled and turned about the hand), the KayKit model's guard/rot, and `avatar.json kaykit.holdNudge.right`. Shield: `avatar.json shieldSize`, `kaykit.holdNudge.shield`.
- Monster / animal: `enemies.json enemies.<type>` size (now also for character-model foes), tint, every number of the entry; animals also their `creatures.json` body.
- Prop, house piece, tree, rock, flower, KayKit piece: `env.json modelScale.<model>` (new; every placement, MultiMesh trees too).
- Block: `blocks.json blocks.<key>` and `kaykit.blocks.<key>` (tint). Gather node: `gather.json nodes.<id>.scale` (new). Breakable: `breakables.json types.<key>.height`. Ground: `look.json terrain`.
- Things with no data entry get a live-only size. Own world only; the save is never written by these tools.

## Asset gallery (`/lab gallery`, `/lab back`)

`/lab gallery` builds a platform 520 m above the island (0.5 m block grid, bold every 5 m) and teleports the hero there; `/lab back` returns. Rows, sorted by size, each label = the data key, each row starting with your own hero for scale: heroes by class, villagers by role, humanoid foes, monsters and animals (enemies.json at game size, unused creatures.json bodies), held weapons and shields, blocks, gather nodes, breakables and chests, material drops, every env.json model, the KayKit folders kk_made, kk_forest, kk_dungeon, kk_resource, creatures_kk. Built a few pieces per frame, no physics but the floor. Every piece is pickable with `/lab pick`; edits change the data entry, so the gallery copy and the world change together. The save is not written while you are there.