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

In the menu: categories on the left, rows on the right. Numbers: slider (hold Shift for fine steps, mouse or arrow keys), a number box (type and Enter; values outside the slider widen it), and min / max boxes for the slider range (default 0 to 2x the default). Switches: a tick box. Colours: a picker and a hex box. `*` = changed by you, `reset` puts the row back. Tick **Dock right** to see the world while tuning, **Pause game** to stop it (single player), **Changed only**, **Content data** (the big weapon / item / skill tables), **Disable all my edits**.

## What is in it (found automatically)

- `data/tuning.json` "game": every number (and number lists), with the section's `_help` as the description.
- Every `Tune.F` / `Tune.I` path the code uses, also ones not in tuning.json yet ("only in the code": exporting adds them). Found by scanning `scripts/` (editor runs) and by recording every path the game asks for while it runs.
- Every data file in `data/`: numbers, true/false and hex colours, grouped by file and section, with the nearest `_help`. Skipped: text and story tables (npcs, story, skill trees, ear morphs, tips, spell help, observe scenes, release). Big content tables are under "Content data".
- New keys and new files that other work adds show up by themselves (press Reload to rescan while the game runs). Unknown files land in "Other data".

## When a change applies

- `live`: tuning.json "game" values are read by `Tune.F`, which asks the dev layer first; most code reads them when it uses them, so the change is immediate. A value the code copies once at start needs a restart.
- `reload`: the menu reloads that system right after the change: feel.json (hit-stop, recoil, camera, run speeds), look.json env / sky / water (exposure, tonemap, fog, glow, SSAO, sun and sky colours: re-applied to the live environment), attacks.json, enemies.json (new spawns), valor, auction, social, dungeons.
- `restart`: everything else (blocks, world generation, gathering, avatar, weather, toon / genshin look ...). Saved now, applied at the next start.

Edits are saved in `user://dev_tuning.json` (Windows: `%APPDATA%\Godot\app_userdata\TwinRealms\dev_tuning.json`) and laid over tuning.json and the data files at every start. They are local to this computer. Automated runs (any `--` launch argument such as `--devcapture`, `--bot`, `--server`, except `--no-update`) ignore them; `--dev-tuning` forces them on.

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
