# UI
Purpose: In-game HUD plus every menu/overlay (pack, skills, spellcraft, mods, pause, settings, controls, smith, dialogue), all built in code with vector-drawn icons and a data-driven gothic theme.
## Files
- `scripts/Ui.cs` (736 lines): partial Control owning menus, notes, banners, dialogue, pack, character. Key: `MakeTheme()` L22, `Note()` L40, `Banner()` L41, `_Ready()` L44, `_UnhandledInput()` L85, `Close()` L122, `Btn()` L125, `Inner()` L132
- `scripts/UiShop.cs` (94 lines): partial Ui: shop (`OpenShop()` L13, `BuyPrice()` L12), valor quartermaster (`OpenValor()` L46), bonus totals (`OpenTotals()` L83)
- `scripts/UiTree.cs` (143 lines): `TreeView` interactive passive skill tree control. Key: `_Draw()`, `PathTo()`, `_GuiInput()`
- `scripts/UiMap.cs` (131 lines): `MapView` world/dungeon map control with parchment shader. Key: `_Draw()`, `_GuiInput()`
- `scripts/Hud.cs` (350 lines): top-left info, compass, quest tracker, target bar, hotbar, minimap. Key: `_Process()` L42, `_Draw()` L56, `PlaceName()` L348
- `scripts/Icons.cs` (239 lines): code-drawn vector icons (spells, potions, gear, materials). Key: `Draw()` L30, `ForSkill()` L217, `ForItem()` L225, `Frame()` L232
- `scripts/UiTheme.cs` (65 lines): colours/sizes from ui_theme.json, panel drawing. Key: `Box()` L23, `_Draw()` L36
- `scripts/UiWidgets.cs` (144 lines): mouse tooltip card, small widgets. Key: `Show()` L17, `_GuiInput()` L43, `Pos()` L82
- `scripts/UiSkills.cs` (252 lines): Skills menu (L), tiles with rank pips. Key: `OpenSkills()` L47, `SkillShown()` L33, `_Draw()` L246
- `scripts/UiMods.cs` (81 lines): modifier tree menu (U). Key: `OpenMods()` L16
- `scripts/UiMacros.cs` (90 lines): Macro 1/2 chain builder. Key: `OpenMacros()` L13
- `scripts/UiSystem.cs` (231 lines): pause, settings, quit confirm, unstuck. Key: `OpenPause()` L16, `OpenSettings()` L117, `QuitToTitle()` L99
- `scripts/UiControls.cs` (56 lines): key rebinding. Key: `OpenControls()` L11, `_Input()` L38
- `scripts/MapMarks.cs` (31 lines): party member dots on minimap/map. Key: `Dot()` L26
## Scenes / nodes
Built in code: Main/Hud (Control, custom _Draw), Main/Ui (menu host, windows are children created on open), tooltip card follows the mouse.
## Data
data/ui_theme.json (panel, line, text colours, sizes); data/settings via UiSystem; data/spellcards.json via icons.
## Links
[[loot]] [[spellcraft]] [[skills_vfx]] [[progression]] [[player]] [[combat]] [[world]] [[audio]] [[core]]
## Scores
- visuals 6/10: #1: gothic framed bars + damage ghost + low-HP pulse; inventory/menus still plain
- feel 6/10: clear hotkeys and hints; no open/close animation or sound feedback.
- code 5/10: Ui.cs 827-line god-class with lambdas; Hud draws everything in one _Draw.
## Menu flow (2026-12-05)
- Menu bar: every main menu (data/ui_theme.json `nav.tabs`: pack, character, skills, attacks, skill tree, modifiers, pets, crafting, journal, map) shows one shared tab row under its title with each tab's key (`Ui.NavBar`, `Ui.OpenNav`); `nav.uniform` + `nav.size` give them all one size (false = each keeps its own).
- Hotkeys replace the open window instead of doing nothing (`Ui.Toggle`; not over talks, trades, lockpicking); the same key (or any key of the same tab) closes.
- Esc / pad B: a sub-window opened from another window goes back to it (`NoteBack` / `GoBack`, e.g. Macros > Skills, Settings > pause, Repair > smithing table); a main menu closes. Settings pages and the cooking tabs count as one window.
- Crafting lists (station recipe book in UiStations.cs, cooking at a fire in UiLife.cs) have "Only craftable" + "N of M craftable" (`Ui.CraftableBar`, UiCraft.cs), remembered in user://ui_prefs.json (`UiPrefs`, scripts/UiPrefs.cs).
- Spellcraft opens only from a Skill Crafting Table (block `skill_table` in data/blocks_ui.json, station "spell" in data/stations.json -> `Ui.OpenSkillTable`; recipe in data/blocks.json; one at Dorrin's forge, Tavern.TownStations). The Spellcraft key only shows "Spells are crafted at a Skill Crafting Table"; the Skills menu button is a hint label now.
## Ideas
- Hotbar: add cooldown sweep and rarity-less ornate frame in `Hud._Draw()` L56, replace flat bars with fraying-edge textured fills.
- Replace minimap pixel tiles with smoothed parchment map plus ring ornament in `Hud._Draw()`.
- Menu open/close fade+slide tween in `Ui.Close()` L122 and window creation.
- Add dark vignette and noise grain panel texture in `UiTheme.Box()` L23.
- Gothic serif font in `Ui.MakeTheme()` L22 (headings Cinzel-like) driven by ui_theme.json.
- Split Ui.cs by window (pack, character, dialogue, shop) into partials like UiSkills.
- Redraw `Icons.Draw()` L30 weapons/spells with engraved metal shading and darker palette instead of bright glyphs.
- Damage-direction and low-HP blood vignette in Hud.

## 2026-12-05 gaps
- Tavern menu (Tavern.cs OpenTavernMenu) has the shared "Only craftable" switch (UiCraft.CraftableBar, UiPrefs): counts and hides dishes you cannot pay for.
- MatUses also lists merchant goods that are materials: farm.json shop seeds (Farming), lockpicks (Lockpicking), tavern menu dishes (Eating).
- Training dummy panel and target-bar line say "(your damage only)": the meter is local per machine (no networking).
