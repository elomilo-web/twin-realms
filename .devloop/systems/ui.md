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
- Settings > Interface (tab "ui", UiSystem.InterfacePage; UiScale.cs; ranges + HUD piece list in data/ui_theme.json "scale"): master = root ContentScaleFactor (capped by scale.minScreen, applied on release), Menu size = window root scaled via UiScale.FitRoot in Ui.Frame/MenuArea (pause column not scaled), Text size = Ui theme sizes + a deferred NodeAdded pass on Ui-layer font overrides (HUD _Draw text not affected). HUD pieces (Settings.HudScale by id): Hud.cs Zoom/Unzoom per section around its corner, chat root (UiChat.Rescale), notes/banner (Ui.AddNote/ShowBanner), FloatText PixelSize, nameplates (Enemy.PlateSize, RemoteHero tag, Props NPC names at spawn).
- Item pictures (scripts/ItemPreview.cs, data/item_preview.json): every item in the menus shows its real look, rendered once by off-screen SubViewports (own world, transparent bg, 3/4 ortho camera fitted to the model's vertices, key/fill/rim light) into a small texture, cached by key in memory (LRU, memoryCap) and in user://previews/<version>_<hash>.png (raise "version" after model or camera changes). perFrame pictures per frame from a queue; the vector icon shows until ready (the drawing CanvasItem is redrawn). Keys: ForItem(it) (weapon via Weapons.Build turned diagonal, shield via avatar.json kitShields / kaykit shields, armour pieces via kc_gear.json rules + prefixTint, wings KC_Wing pair, trinket amulet, pet gear, else PlacedItems.Look), "mat:<id>" (furniture/station PlDef look, gather.json drop model, blk_ cube with top/side materials + slab/stairs/fence/door/torch shapes, else a simple bright mesh by name: potion, bowl, fish, gem, ore chunk, ingot, log/planks, herb, mushroom, berries, cloth, meat, bone, lockpick, sack), "gem:<key>" (faceted gem), "pot:hp|mp", "cube:<id>", "tool:<env model>". Icons.Draw shows pictures for material display names, "gem:" and "pv:<key>" ids (spell/stat/slot glyphs never). Used by ItemSlot (all grids), ItemTip (big picture on top), material cell tooltips (_MakeCustomTooltip), RecipeSlot (CraftRec.Preview, IngSlot), station cost lines, cooking ingredients, Ui.AddRow(pv) shop rows, trade stacks, the HUD potions ("pv:pot:hp") and the build hotbar. Not done: pets/mounts, the realm tint of kit materials is baked into a picture rendered in the Shadow realm.
- Item names on cells (data/ui_theme.json "itemLabels": on, minCell 44, fontSize, minFontSize): ItemSlot draws a caption band along the bottom (ellipsis, outline) on cells >= minCell (ItemSlot.Label forces on/off, Caption overrides the text; level / count sit above it); RecipeSlot.Caption (IngSlot forces it on small cells); the build hotbar a short name under each slot; the HUD hotbar now names the potions too.
- 2026-12-05 Helmet pictures sat too high: ItemPreview.Frame now poses skinned meshes by their skeleton (Skinned: bone global pose x bind pose per vertex) and Finish re-frames any picture from its drawn used rect when off-centre / under-filled / cut at an edge (item_preview.json refit: passes, centre, fill); version 2 redoes the cache. Applies to all gear slots.
- 2026-12-05 Menu depth (data/ui_theme.json 'depth', UiTheme.Depth): theme buttons are ToyBox (custom StyleBox drawing StyleBoxFlat layers: darker side/lip + drop shadow, face with 3-band sheen and top light line; hover lifts the face, pressed sinks it with an inner shadow; Well kind for LineEdit, scroll track, slider) via UiTheme.Dress at the end of Ui.MakeTheme. UiTheme.Box adds a bottom lip + small drop shadow to bordered boxes. TechPanel: big drop shadow (_Ready), rounded header band, sheen, bevel, dark bottom lip, inner shadow, header highlight line. TechBackdrop: radial vignette. ItemSlot.Inset calls UiTheme.DrawWell (inset well). depth.on false = old flat look.
