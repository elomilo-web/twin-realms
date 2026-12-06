using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace TwinRealms;

/// <summary>
/// AutoPlay's phases, part 2: menus, loot and chests, the horse, an updraft to a sky island, the town (NPC talk, shop, storage), sleeping,
/// dying, a dungeon down to its boss and the next floor, Scarletta's lair, fast travel and the realm shift.
/// </summary>
public partial class AutoPlay
{
    // ================================================================ menus
    async Task PhaseMenus()
    {
        var keys = new List<(string name, string action)> { ("pack", Inputs.Pack), ("journal", Inputs.Journal), ("map", Inputs.Map), ("tree", Inputs.Tree), ("skills", Inputs.SkillsUi), ("attacks", Inputs.AttacksUi), ("mods", Inputs.ModsUi), ("pets", Inputs.PetsUi) };
        keys = keys.OrderBy(_ => Rng.Next()).ToList();
        int opened = 0;
        foreach (var (name, action) in keys)
        {
            if (Left < 25) break;
            if (await OpenByKey(name, action)) { opened++; await Explore(name, action, Rng.Next(2, 5)); await CloseMenu(name); }
        }
        // the menu bar: from the pack, every tab in turn
        if (Left > 25 && await OpenByKey("pack", Inputs.Pack))
        {
            var tabs = Buttons(OpenPanel()).Where(b => b.HasMeta("navtab")).Select(ButtonText).ToList();
            foreach (var t in tabs)
            {
                var b = Buttons(OpenPanel()).FirstOrDefault(x => x.HasMeta("navtab") && ButtonText(x) == t); if (b == null) continue;
                string was = Ui.I!.PanelName; await Click(b, "menu bar: " + t); await Wait(.45f);
                if (!Ui.AnyOpen) { Issue("high", "menu_tab_closed", $"the menu bar tab '{t}' closed the menus instead of switching"); break; }
                _menuClicks["menu bar > " + t] = 2;
                await Shot("tab_" + Ui.I.PanelName); if (OpenPanel() is { } p) CheckText(p, "menu " + Ui.I.PanelName);
            }
            Did($"menu bar: {tabs.Count} tabs");
            await CloseMenu("menu bar");
        }
        // the pause menu, then Settings and every settings tab (only the tab buttons: nothing in the settings is changed)
        if (Left > 20)
        {
            await TapA(Inputs.Pause); await Wait(.5f);
            if (!Ui.AnyOpen) Issue("high", "menu_failed_open", "Esc did not open the pause menu");
            else
            {
                await Shot("pause"); if (OpenPanel() is { } pp) CheckText(pp, "pause menu");
                var sb = FindButton(OpenPanel(), "Settings");
                if (sb == null) Issue("medium", "ui_missing_button", "the pause menu has no Settings button");
                else
                {
                    await Click(sb, "pause: settings"); await Wait(.5f);
                    if (Ui.I!.PanelName != "settings") Issue("high", "menu_failed_open", $"Settings from the pause menu opened '{Ui.I.PanelName}'");
                    foreach (var tab in new[] { "Audio", "Display", "Interface", "Game", "Controls", "Controller" })
                    {
                        var tb = FindButton(OpenPanel(), tab); if (tb == null) { Issue("low", "ui_missing_button", $"no '{tab}' tab in Settings"); continue; }
                        await Click(tb, "settings tab " + tab); await Wait(.45f);
                        // every tab sits in the one row on top of Settings: a player needs Esc, Settings, the tab = 3 presses for any of them.
                        // (This counted the bot's own walk through the tabs one after another, so the last tab looked like 7.)
                        _menuClicks["settings > " + tab] = 3;
                        if (!Ui.AnyOpen) { Issue("high", "menu_tab_closed", $"the settings tab '{tab}' closed the menu"); break; }
                        await Shot("settings_" + tab.ToLowerInvariant()); if (OpenPanel() is { } sp) CheckText(sp, "settings " + tab);
                    }
                    Did("pause menu, every settings tab");
                }
                await CloseMenu("settings");
            }
        }
        Did($"{opened} of {keys.Count} menus opened by their keys");
    }

    async Task<bool> OpenByKey(string name, string action)
    {
        if (Ui.AnyOpen) await CloseMenu("before " + name);
        // a panel that shut itself as Esc was pressed turns that Esc into 'open the pause menu' (round 29: the map key then found the pause
        // menu up after the lair): look again before pressing the key
        if (Ui.AnyOpen) { await Wait(.3f); await CloseMenu("before " + name + " (again)"); }
        await TapA(action);
        bool ok = await Until(() => Ui.AnyOpen, 1.5f, .05f);
        if (ok && name != "pause" && Ui.I!.PanelName == "pause") { Timeline($"menu {name}: the pause menu was up instead; closing it and pressing the key again"); await CloseMenu("pause before " + name); await TapA(action); ok = await Until(() => Ui.AnyOpen, 1.5f, .05f); }
        if (!ok) { Issue("high", "menu_failed_open", $"the {name} key ({Inputs.KeyOf(action)}) did not open a menu", shotOk: true); return false; }
        await Wait(.45f);   // the open animation
        _menuClicks[name] = 1;
        Timeline($"menu {name} open as '{Ui.I!.PanelName}'");
        await Shot("menu_" + name); if (OpenPanel() is { } p) CheckText(p, "menu " + name);
        return true;
    }
    /// <summary>A few safe buttons inside the open menu, a picture after each.</summary>
    async Task Explore(string name, string action, int n)
    {
        for (int k = 0; k < n; k++)
        {
            var bs = Buttons(OpenPanel()).Where(b => SafeButton(b) && !b.HasMeta("navtab")).ToList();
            if (bs.Count == 0) return;
            var b = bs[Rng.Next(bs.Count)]; string label = ButtonText(b), before = Ui.I!.PanelName;
            await Click(b, $"{name}: {label}"); await Wait(.4f);
            Timeline($"menu {name}: clicked '{label}' -> {(Ui.AnyOpen ? Ui.I.PanelName : "closed")}");
            if (!Ui.AnyOpen) { if (!await OpenByKey(name, action)) return; continue; }
            if (Ui.I.PanelName != before) { await Shot($"menu_{name}_{Ui.I.PanelName}"); if (OpenPanel() is { } p) CheckText(p, $"menu {Ui.I.PanelName} (from {name})"); }
            if (Ui.I.PanelName is "dialog" or "ask" or "lockpick" or "trade") { await CloseMenu(Ui.I.PanelName); if (!await OpenByKey(name, action)) return; }
        }
    }
    /// <summary>Esc until no menu is open (a window opened from another goes back first); stuck open after four: an issue, closed by code.</summary>
    async Task CloseMenu(string name)
    {
        for (int i = 0; i < 4 && Ui.AnyOpen; i++) { await TapA(Inputs.Pause); await Wait(.3f); }
        if (Ui.AnyOpen) { Issue("high", "menu_failed_close", $"{name}: four presses of Esc did not close '{Ui.I!.PanelName}'", shotOk: true); Ui.I.Close(); }
        Input.MouseMode = Input.MouseModeEnum.Visible;
        if (GetTree().Paused && !Ui.AnyOpen) { Issue("high", "paused_after_close", $"{name}: the game stayed paused with no menu open"); GetTree().Paused = false; }
        await Wait(.2f);
    }

    // ================================================================ loot: chests, gathering, drops
    async Task PhaseLoot()
    {
        int chests = 0, gathered = 0;
        // the time is shared out: each chest walk gets at most a quarter of what is left (round 9: two 40 s chest walks over winding hills
        // left nothing for the gathering and the drops, and the phase overran); a walk that runs out takes the short-cut
        for (int i = 0; i < 2 && Left > (i == 0 ? 30 : 50); i++)
        {
            var ch = NearestIn<Chest>("interact", c => c.CanInteract && !c.Locked, 400f);
            if (ch == null) { Timeline("no unopened chest within 400 m"); break; }
            int gold0 = Game.D.Gold;
            var (chLen, _) = await WayLength(ch.GlobalPosition);   // the budget from the way's length (round 15: 15 s for a chest 21 m off the way)
            if (!IsInstanceValid(ch)) continue;
            if (await UseThing(ch, "a chest", () => !ch.CanInteract, timeout: Mathf.Min(WalkBudget(chLen), Mathf.Max(8f, Left * .4f)))) { chests++; await Wait(1.2f); await Shot("chest_open"); await PickUpLoot(8f); Timeline($"chest: gold {gold0} -> {Game.D.Gold}"); }
        }
        for (int i = 0; i < 3 && Left > 25; i++)
        {
            var g = NearestIn<Gatherable>("gather", x => x.CanInteract, 300f);
            if (g == null) { Timeline("no gathering node within 300 m"); break; }
            int m0 = Game.D.Mats.Values.Sum();
            if (await UseThing(g, "a gathering node", () => Game.D.Mats.Values.Sum() > m0 || !g.CanInteract, timeout: Mathf.Clamp(Left * .25f, 6f, 20f))) gathered++;
        }
        // a hunt for drops: a few quick kills and walking over what falls
        int items0 = Game.D.Inv.Count, gold1 = Game.D.Gold;
        for (int i = 0; i < 2 && Left > 20; i++) { var e = SpawnFoe("goblin", Math.Max(1, Game.D.Level - 8), 6f); await Wait(.4f); await Fight(e, 20f, "melee"); await Wait(.8f); await PickUpLoot(10f); }
        Did($"{chests} chests, {gathered} gathering nodes, drops: pack {items0} -> {Game.D.Inv.Count}, gold {gold1} -> {Game.D.Gold}");
    }

    // ================================================================ mount
    async Task PhaseMount()
    {
        var (spot, spotT) = await WalkableOpenGround(0, 9, 60f, "open ground to ride"); await MoveTo(spot, 4f, spotT, label: "open ground to ride");
        await TapA(Inputs.Mount);
        if (!await Until(() => P.Mounted, 3f)) { Issue("high", "mount_failed", "the horse key did not mount the hero (horse owned, open ground)", shotOk: true); return; }
        await Wait(.6f); await Shot("mounted");
        foreach (var (mode, secs) in new[] { ("trot", 3f), ("gallop", 3f) })
        {
            // ride along the longest clear line from here (no barrels, crates or walls within ~30 m), steering round anything met; the speed
            // is measured only over the stretch with headway (round 6: a gallop into crates beside a house read 0 m/s)
            var run = ClearRun(30f);
            if (run == null) { Timeline($"riding ({mode}): no clear line from {Fmt(P.GlobalPosition)}; moving to other open ground"); await MoveTo(OpenGround(0, 9, 60f), 4f, 25f, label: "open ground to ride", report: false); run = ClearRun(30f); }
            var goal = run ?? P.GlobalPosition + new Vector3(30, 0, 0);
            for (int i = 0; i < 8; i++) { TurnToward(goal, .5f); await Wait(.03f); }
            Hold(Inputs.Forward, true); Hold(Inputs.Sprint, mode == "gallop");
            float moving = 0, dist = 0; var lastP = P.GlobalPosition; float still = 0;
            for (float t = 0; t < secs + 1.5f && moving < secs; t += .1f)
            {
                TurnToward(goal, .4f);
                await Wait(.1f);
                if (P.IsOnFloor() && BlockedAhead()) await TapA(Inputs.Jump);
                float step = Flat(P.GlobalPosition - lastP); lastP = P.GlobalPosition;
                if (t > .6f) { if (step > .05f) { moving += .1f; dist += step; still = 0; } else still += .1f; }   // (after the start-up)
                if (still >= .5f || TallAhead()) { var nr = ClearRun(25f); if (nr is { } nv) goal = nv; still = 0; }   // no headway: a new clear line
            }
            Hold(Inputs.Forward, false); Hold(Inputs.Sprint, false);
            float sp = moving > .5f ? dist / moving : 0f; Timeline($"riding ({mode}): {sp:0.0} m/s over {moving:0.0} s with headway"); Did($"rode ({mode}) {sp:0.0} m/s");
            if (sp < Feel.Run * .8f) Issue("medium", "mount_slow", $"riding ({mode}) at {sp:0.0} m/s, slower than running ({Feel.Run:0.0})", shotOk: true);
        }
        float y0 = P.GlobalPosition.Y, top = y0; await TapA(Inputs.Jump); for (int i = 0; i < 12; i++) { await Wait(.05f); top = Mathf.Max(top, P.GlobalPosition.Y); }
        if (top - y0 < .3f) Issue("low", "mount_no_jump", "the horse did not jump");
        await Shot("riding");
        await TapA(Inputs.Mount); await Wait(.8f);
        if (P.Mounted) { Issue("high", "dismount_failed", "the horse key did not get the hero off"); P.ToggleMount(true); }
        Did("mounted, rode, jumped, dismounted");
    }

    // ================================================================ updraft to a sky island
    async Task PhaseUpdraft()
    {
        var ups = World.I?.FindChildren("Updraft_*", "", true, false).OfType<Updraft>().ToList() ?? new List<Updraft>();
        if (ups.Count == 0) { Issue("low", "no_updraft", "no updraft in the world to ride"); return; }
        var me = P.GlobalPosition; var u = ups.OrderBy(x => x.GlobalPosition.DistanceSquaredTo(me)).First();
        Timeline($"updraft to {u.Target} at {Fmt(u.GlobalPosition)}, top {u.Top:0}");
        // come to the column's base from the side away from the island (the island's props, an obelisk, stand on the near side)
        var isl0 = World.Pois.FirstOrDefault(p => p.Sky && p.Name == u.Target);
        if (isl0 != null)
        {
            var away = (u.GlobalPosition - new Vector3(isl0.X, u.GlobalPosition.Y, isl0.Z)) with { Y = 0 };
            // the walks share the phase's time with the ride (up to 25 s), the step off and the island walk (~30 s): round 23 walked 47 s
            // (91 cells, re-planned a dozen times, three bandits) to the far side and ran into the watchdog before the column
            if (away.LengthSquared() > .01f)
            {
                var pre = World.OnGround(u.GlobalPosition.X + away.Normalized().X * (u.Radius + 4f), u.GlobalPosition.Z + away.Normalized().Z * (u.Radius + 4f), .6f);
                var (preLen, _) = await WayLength(pre); float preT = Mathf.Min(WalkBudget(preLen), Mathf.Max(6f, Left - 60f));
                if (!await MoveTo(pre, 2f, preT, label: "the far side of the updraft to " + u.Target, report: false) && Flat(pre - P.GlobalPosition) > 4f)
                    await Hop(pre, $"to the far side of the updraft ({preLen:0} m way, not walked in {preT:0} s)");
            }
        }
        // inside the column counts as there, at any height (round 9: lifted to y 167 the hero was "1 m" short of the base in 3D)
        await MoveTo(() => Flat(u.GlobalPosition - P.GlobalPosition) < Mathf.Max(1.2f, u.Radius * .8f) ? P.GlobalPosition : u.GlobalPosition, 1.2f, Mathf.Clamp(Left - 50f, 6f, 20f), label: "the updraft to " + u.Target);
        await Wait(.3f);
        if (Flat(u.GlobalPosition - P.GlobalPosition) > u.Radius) { await Hop(u.GlobalPosition + Vector3.Up * .6f, "into the updraft column"); }
        bool rose = await Until(() => P.GlobalPosition.Y > u.Top - 3f, 25f);
        await Shot("updraft");
        if (!rose) { Issue("high", "updraft_failed", $"standing in the updraft to {u.Target} for 25 s did not lift the hero to {u.Top:0} (at y {P.GlobalPosition.Y:0})", shotOk: true); return; }
        // step off toward the island's middle
        var isl = World.Pois.FirstOrDefault(p => p.Sky && p.Name == u.Target);
        var mid = isl != null ? new Vector3(isl.X, isl.Y, isl.Z) : P.GlobalPosition + new Vector3(10, 0, 0);
        Hold(Inputs.Forward, true);
        for (float t = 0; t < 6f; t += .1f) { TurnToward(mid, .4f); await Wait(.1f); if (P.IsOnFloor() && P.GlobalPosition.Y > u.Top - 8f && t > 1.5f) break; }
        await Wait(1.5f); Hold(Inputs.Forward, false); await Wait(1f);
        bool on = P.IsOnFloor() && P.GlobalPosition.Y > u.Top - 10f;
        await Shot("sky_island");
        if (!on) Issue("medium", "sky_island_missed", $"stepping off the updraft toward {u.Target} did not land the hero on it (y {P.GlobalPosition.Y:0}, top {u.Top:0})", shotOk: true);
        else { await MoveTo(mid, 3f, 20f, shortcut: false, label: "the middle of " + u.Target); await Shot("on_island"); }
        Did($"rode the updraft to {u.Target}{(on ? " and walked on it" : "")}");
    }

    // ================================================================ town: NPCs, a shop, the storage chest
    async Task PhaseTown()
    {
        var v = World.GetPoi("village"); if (v == null) { Issue("medium", "no_village", "no village poi"); return; }
        await MoveTo(World.TravelPoint(v), 3f, 60f, label: "the village");
        var npcs = GetTree().GetNodesInGroup("npcs").OfType<Npc>().Where(n => IsInstanceValid(n) && n.CanInteract && n.Role != "arrest" && Flat(n.GlobalPosition - P.GlobalPosition) < 90f).OrderBy(n => n.Role == "shop" ? 0 : 1).ThenBy(_ => Rng.Next()).Take(3).ToList();
        if (npcs.Count == 0) Issue("medium", "no_npcs", "no NPC to talk to within 90 m of the village");
        int talked = 0;
        foreach (var n in npcs)
        {
            if (Left < 25) break;
            if (P.Sneaking) await TapA(Inputs.Sneak);
            bool ok = await UseThing(n, n.NpcName + " (" + n.Role + ")", () => Ui.AnyOpen && Ui.I!.PanelName != "", arrive: 2.2f);
            if (!ok) continue;
            talked++; await Wait(.5f); await Shot("talk_" + n.Id); if (OpenPanel() is { } p) CheckText(p, "talk " + n.NpcName);
            // a few answers / the shop
            for (int k = 0; k < 3 && Ui.AnyOpen; k++)
            {
                var bs = Buttons(OpenPanel()).Where(SafeButton).ToList(); if (bs.Count == 0) break;
                var b = bs.FirstOrDefault(x => ButtonText(x).Contains("Shop", StringComparison.OrdinalIgnoreCase) || ButtonText(x).Contains("Trade", StringComparison.OrdinalIgnoreCase) || ButtonText(x).Contains("Buy", StringComparison.OrdinalIgnoreCase)) ?? bs[Rng.Next(bs.Count)];
                string was = Ui.I!.PanelName, bText = ButtonText(b);   // (read before the click: the dialog rebuilds and frees its buttons when one is pressed)
                await Click(b, $"talk {n.NpcName}: {bText}"); await Wait(.5f);
                Timeline($"talk {n.NpcName}: '{bText}' -> {(Ui.AnyOpen ? Ui.I.PanelName : "closed")}");
                if (Ui.AnyOpen && Ui.I.PanelName != was) { await Shot("talk_" + Ui.I.PanelName); if (OpenPanel() is { } p2) CheckText(p2, Ui.I.PanelName); }
            }
            await CloseMenu("talk " + n.NpcName);
        }
        Did($"talked to {talked} of {npcs.Count} NPCs");
        var stash = NearestIn<StashChest>("interact", null, 200f);
        if (stash != null && Left > 15)
        {
            if (await UseThing(stash, "the home storage", () => Ui.AnyOpen && Ui.I!.PanelName == "stash")) { await Wait(.4f); await Shot("stash"); if (OpenPanel() is { } p) CheckText(p, "stash"); await CloseMenu("stash"); Did("opened the home storage"); }
        }
    }

    // ================================================================ sleep
    async Task PhaseSleep()
    {
        var bed = NearestIn<HomeBed>("interact", null, 500f);
        if (bed == null) { Issue("medium", "no_bed", "no home bed within 500 m"); return; }
        World.TimeOfDay = .9f; Timeline("dev: the clock set to night (.9) to see sleep skip it");
        float t0 = World.TimeOfDay;
        bool slept = await UseThing(bed, "the home bed", () => Mathf.Abs(Mathf.AngleDifference(World.TimeOfDay * Mathf.Tau, t0 * Mathf.Tau)) > .3f);
        await Wait(1.5f); await Shot("slept");
        Did($"slept: time {t0:0.00} -> {World.TimeOfDay:0.00}");
        if (slept && (World.TimeOfDay > .5f && World.TimeOfDay < .85f)) Issue("low", "sleep_odd_time", $"sleeping at night woke the hero at {World.TimeOfDay * 24:0.0}h (not morning)");
    }

    // ================================================================ death and respawn
    async Task PhaseDeath()
    {
        var (spot, spotT) = await WalkableOpenGround(0, 9, 80f, "a place to die"); await MoveTo(spot, 4f, spotT, label: "a place to die");
        int pots = Game.D.HpPot; Game.D.HpPot = 0;
        try
        {
            var e = SpawnFoe("brute", Game.D.Level + 25, 4f, wake: true); await Wait(.5f);
            // fight it without potions until the hero falls
            for (float t = 0; t < 35f && !P.Dead; t += 1f)
            {
                if (!IsInstanceValid(e) || e.Dead) { e = SpawnFoe("brute", Game.D.Level + 30, 4f, wake: true); await Wait(.4f); }
                TurnToward(e.GlobalPosition, 2f); await LightChain(2);
            }
            if (!P.Dead) { Timeline("the brute did not kill the hero in 35 s: /kill"); Admin.ApplyLocal("kill", ""); }
            if (!await Until(() => P.Dead, 3f)) { Issue("high", "cannot_die", "the hero would not die (even /kill)"); return; }
            await Wait(.6f); await Shot("dead");
            var deadAt = P.GlobalPosition;
            if (!await Until(() => !P.Dead, 15f)) { Issue("critical", "no_respawn", "the hero did not respawn within 15 s of dying", shotOk: true); return; }
            await Landed("respawn"); await Shot("respawned");
            if (P.Hp <= 0 || P.Hp > Game.D.MaxHp() + .5f) Issue("high", "respawn_bad_hp", $"respawned with {P.Hp:0}/{Game.D.MaxHp()} health");
            if (P.Statuses.List.Count > 0) Issue("low", "respawn_statuses", $"respawned with statuses: {string.Join(",", P.Statuses.List.Select(s => s.Def.Id))}");
            Did($"died at {Fmt(deadAt)}, respawned at {Fmt(P.GlobalPosition)} with {P.Hp:0} hp");
            foreach (var x in _spawned.Where(IsInstanceValid)) x.QueueFree();
        }
        finally { Game.D.HpPot += pots; }
    }

    /// <summary>One step of a phase whose nodes may be freed under it (a pad that unloads the dungeon, a floor that is rebuilt): a freed
    /// node ends the step, not the phase (round 14: ObjectDisposedException 'Pad' ended the dungeon phase). 'after' says whether the step
    /// got there anyway.</summary>
    async Task<bool> Guarded(string what, Func<Task<bool>> step, Func<bool>? after = null)
    {
        try { return await step(); }
        catch (ObjectDisposedException ex) { Timeline($"{what}: a node was freed under the step ({ex.ObjectName}); step ended"); return after?.Invoke() ?? false; }
    }
    async Task Guarded(string what, Func<Task> step)
    {
        try { await step(); }
        catch (ObjectDisposedException ex) { Timeline($"{what}: a node was freed under the step ({ex.ObjectName}); step ended"); }
    }

    // ================================================================ dungeon: by its door, through the floor to the boss, down, out
    async Task PhaseDungeon()
    {
        var door = NearestIn<Door>("interact", d => d.CanInteract, 3000f);
        if (door == null) { Issue("high", "no_dungeon_door", "no dungeon door in the world"); return; }
        Timeline($"dungeon door '{door.Title}' {Flat(door.GlobalPosition - P.GlobalPosition):0} m away");
        double t0 = Now;
        if (!await UseThing(door, "the dungeon door " + door.Title, () => Dungeon.Active, arrive: 2.2f, timeout: 60f)) { Issue("high", "dungeon_enter_failed", $"Interact on the door of {door.Title} did not enter the dungeon", shotOk: true); return; }
        Quiet(60); await Landed("dungeon entry");
        Timeline($"in dungeon {Dungeon.Key} depth {Dungeon.Depth} after {Now - t0:0.0} s"); await Shot("dungeon_in");
        await Guarded("clearing the floor", () => ClearFloor(Left * .55f));
        // down: the descend pad (after the boss) to the next floor
        var down = GetTree().GetNodesInGroup("interact").OfType<Pad>().Where(p => IsInstanceValid(p) && p.Down).FirstOrDefault();
        if (down != null && Left > 40)
        {
            int depth0 = Dungeon.Depth;
            if (await Guarded("the descend pad", () => UseThing(down, "the descend pad", () => Dungeon.Depth > depth0, timeout: 60f), () => Dungeon.Depth > depth0)) { Quiet(60); await Landed("descend pad"); await Shot("dungeon_depth" + Dungeon.Depth); Did($"descended to depth {Dungeon.Depth}"); await ClearFloor(Math.Min(40f, Left - 30f), bossToo: false); }
            else Issue("medium", "descend_failed", "Interact on the descend pad did not go down", shotOk: true);
        }
        else if (Dungeon.Active) Timeline("no descend pad (the boss still lives)");
        // out by the exit pad
        var exit = GetTree().GetNodesInGroup("interact").OfType<Pad>().Where(p => IsInstanceValid(p) && !p.Down).OrderBy(p => p.GlobalPosition.DistanceSquaredTo(P.GlobalPosition)).FirstOrDefault();
        if (exit != null && Dungeon.Active && Left > 15)
        {
            if (await Guarded("the exit pad", () => UseThing(exit, "the exit pad", () => !Dungeon.Active, timeout: Math.Max(10f, Left - 10f)), () => !Dungeon.Active)) { await Landed("exit pad"); Did("left by the exit pad"); }
        }
        if (Dungeon.Active) { Timeline("leaving the dungeon by code (time)"); Dungeon.Leave(false); await Landed("dungeon leave"); }
    }

    /// <summary>Walks to a dungeon monster cell by cell along the floor's own way (Dungeon.WayTo: round walls, up and down the stairs, over
    /// bridges), the last stretch straight at it. True when within 'arrive' (3D) before the time is up.</summary>
    async Task<bool> DungeonWalk(Enemy e, float arrive, float secs)
    {
        double end = Now + secs; int cells = 0;
        while (Now < end && IsInstanceValid(e) && !e.Dead && HasHero && !P.Dead && Dungeon.Active)
        {
            var to = e.GlobalPosition; if (Dist(to - P.GlobalPosition) < arrive) break;
            var wp = Dungeon.WayTo(P.GlobalPosition, to);
            float left = (float)(end - Now); if (left < .3f) break;
            if (wp.IsEqualApprox(to)) { await MoveTo(() => IsInstanceValid(e) ? e.GlobalPosition : P.GlobalPosition, arrive, left, shortcut: false, label: e.Def.N, report: false); break; }
            cells++;
            if (!await MoveTo(wp, 1.1f, Mathf.Min(4f, left), shortcut: false, label: e.Def.N + " (dungeon way)", report: false))
            {
                Hold(Inputs.Forward, true); await TapA(Inputs.Jump); await Wait(.4f); Hold(Inputs.Forward, false);   // a step up the stairs
            }
        }
        bool got = IsInstanceValid(e) && HasHero && Dist(e.GlobalPosition - P.GlobalPosition) < arrive;
        Timeline($"dungeon way to {(IsInstanceValid(e) ? e.Def.N : "a foe")}: {cells} cells, {(got ? "there" : $"{(IsInstanceValid(e) && HasHero ? Dist(e.GlobalPosition - P.GlobalPosition) : 0):0} m left")}");
        return got;
    }

    /// <summary>Fights through the floor: the nearest dungeon monster each time (walking there; a short-cut when it cannot be reached), the
    /// boss last (or first when bossToo and time runs short).</summary>
    async Task ClearFloor(float budget, bool bossToo = true)
    {
        double end = Now + budget; int fought = 0, killed = 0; bool bossDown = false;
        while (Now < end && Dungeon.Active && HasHero)
        {
            if (P.Dead) { _deaths++; Timeline("died in the dungeon"); await Until(() => !P.Dead, 15f); await Landed("respawn"); return; }
            var boss = Foes(5000f, e => e.FromDungeon && e.Def.Boss).FirstOrDefault();
            bool goBoss = bossToo && boss != null && (fought >= 5 || end - Now < budget * .5f);
            var e = goBoss ? boss : NearestFoe(400f, x => x.FromDungeon && !x.Def.Boss) ?? (bossToo ? boss : null);
            // on the way to the boss, a monster close by is fought first (round 11: the hero walked 17 s to the boss through biters and died)
            if (e != null && e.Def.Boss && NearestFoe(7f, x => x.FromDungeon && !x.Def.Boss) is { } near) e = near;
            if (e == null) { if (bossToo && !bossDown) bossDown = !Foes(5000f, x => x.FromDungeon && x.Def.Boss).Any(); break; }
            if (Flat(e.GlobalPosition - P.GlobalPosition) > 12f)
            {
                // walk in legs of up to 8 s, then look round again (fight what came near); only a leg with no progress is a blocked way
                float d0 = Dist(e.GlobalPosition - P.GlobalPosition); var tgt = e;   // (3D: down the stairs to a lower layer is headway)
                // on another layer (over 3 m up or down): the floor's own cell way (round the walls, by the stairs, ramps and bridges), not
                // a straight block path (round 20: the Barrow King 25 m lower, 'no nearer in 8 s')
                bool got = Mathf.Abs(e.GlobalPosition.Y - P.GlobalPosition.Y) > 3f
                    ? await DungeonWalk(tgt, 6f, 8f)
                    : await MoveTo(() => IsInstanceValid(tgt) ? tgt.GlobalPosition : P.GlobalPosition, 6f, 8f, shortcut: false, label: e.Def.N, report: false);
                if (P.Dead) continue;   // died on the way: the loop's death branch (not a path problem)
                if (!got && IsInstanceValid(e) && !e.Dead)
                {
                    float d1 = Dist(e.GlobalPosition - P.GlobalPosition);
                    if (d1 < d0 - 3f) continue;   // getting there: next leg
                    Issue("low", "dungeon_path_blocked", $"could not walk to {e.Def.N} on depth {Dungeon.Depth} ({d1:0} m left, at {Dungeon.Depth}:{P.GlobalPosition.X:0},{P.GlobalPosition.Y:0},{P.GlobalPosition.Z:0} -> {e.GlobalPosition.X:0},{e.GlobalPosition.Y:0},{e.GlobalPosition.Z:0}; no nearer in 8 s)", shotOk: true);
                    await Hop(ClearSpot(e.GlobalPosition, 3f), "to " + e.Def.N + " in the dungeon");
                }
            }
            if (!IsInstanceValid(e) || P.Dead) continue;
            if (e.Def.Boss) { Timeline($"boss {e.Def.N} (level {e.Level}, {e.Hp:0} hp)"); await Shot("boss_" + e.Type); }
            bool k = await Fight(e, e.Def.Boss ? Mathf.Max(30f, (float)(end - Now)) : 30f, "mix");
            fought++; if (k) killed++; if (k && e.Def.Boss) { bossDown = true; await Wait(1.5f); await Shot("boss_down"); await PickUpLoot(10f); }
            if (!k && IsInstanceValid(e) && !e.Dead && !e.Def.Boss && Flat(e.GlobalPosition - P.GlobalPosition) > 4f) await Hop(ClearSpot(e.GlobalPosition, 2.5f), "unreachable " + e.Def.N);
        }
        Did($"dungeon {Dungeon.Key} depth {Dungeon.Depth}: fought {fought}, killed {killed}{(bossDown ? ", boss down" : "")}");
    }

    // ================================================================ Scarletta's lair
    async Task PhaseLair()
    {
        var gate = NearestIn<LairGate>("interact", g => g.Key == Dungeon.ScarlettaLair, 5000f);
        if (gate == null) { Issue("high", "no_lair_gate", "no gate to Scarletta's lair in the world"); return; }
        if (World.Realm != 0) World.ForceRealm(0);
        // a hero fit for the lair: level 60 and gear of that level (dev grants)
        var d = Game.D; Admin.ApplyLocal("level", Math.Max(60, d.Level).ToString());
        GrantUsableGear(d, 3f, always: true);   // (round 18: this grant ignored proficiency and put a kite shield on a samurai)
        d.HpPot += 30; Game.Notify(); P.Hp = d.MaxHp(); Timeline($"dev: hero raised to level {d.Level} with level gear for the lair");
        // the gate stands on the Lumen Aerie sky island (~150 m up): a far or low hero takes a short-cut onto the island itself, at the spot
        // the lair lets heroes out (Dungeon.LairReturn), not onto the ground below it
        if (Flat(gate.GlobalPosition - P.GlobalPosition) > 140f || gate.GlobalPosition.Y - P.GlobalPosition.Y > 6f)
        {
            var s = Lands.SkyGet("lumen"); Vector3 spot;
            if (s != null) { float y = Lands.SkyTop(s, s.X, s.Z + 7); if (float.IsNaN(y)) y = s.Y; spot = new Vector3(s.X, y + 1f, s.Z + 7); }
            else spot = gate.GlobalPosition + new Vector3(0, 1f, 3f);
            await Hop(spot, "onto the Lumen Aerie, to Scarletta's lair gate");
        }
        if (!await UseThing(gate, "Scarletta's lair gate", () => Dungeon.Active && Dungeon.Key == Dungeon.ScarlettaLair, arrive: 2.2f, timeout: 60f)) { Issue("high", "lair_enter_failed", "Interact on the lair gate did not enter the lair", shotOk: true); return; }
        Quiet(90); await Landed("lair entry"); await Shot("lair_in");
        var boss = await Task.FromResult(Foes(5000f, e => e.Def.Boss && e.FromDungeon).FirstOrDefault());
        if (boss == null) { await Wait(2f); boss = Foes(5000f, e => e.Def.Boss && e.FromDungeon).FirstOrDefault(); }
        if (boss == null) { Issue("high", "lair_no_boss", "no boss in the lair"); return; }
        Timeline($"lair boss {boss.Def.N} level {boss.Level} hp {boss.Hp:0}, {Flat(boss.GlobalPosition - P.GlobalPosition):0} m away");
        // the boss stands far inside (900 m+ from the entry) behind packs of shades: walk a stretch (the path is part of the test), fighting
        // shades that close in, then take a logged short-cut to the boss room; the old 60 s walk died to the shades before reaching her
        // (a sample of the walk only: 12 s, no goal_timeout for the slices; the boss is ~860 m in, so the short-cut below does the rest)
        double walkEnd = Now + 12;
        while (Now < walkEnd && IsInstanceValid(boss) && !P.Dead && Flat(boss.GlobalPosition - P.GlobalPosition) > 16f)
        {
            var shade = NearestFoe(7f, x => !x.Def.Boss && x.FromDungeon);
            if (shade != null) { await Fight(shade, 6f, "melee"); continue; }
            await MoveTo(() => IsInstanceValid(boss) ? boss.GlobalPosition : P.GlobalPosition, 14f, 4f, label: boss.Def.N, report: false);
        }
        Timeline($"lair: walked {12 - Math.Max(0, walkEnd - Now):0} s toward {boss.Def.N}, {(IsInstanceValid(boss) ? Flat(boss.GlobalPosition - P.GlobalPosition) : 0):0} m left");
        if (P.Dead) { _deaths++; Timeline("died on the way to the lair boss"); await Until(() => !P.Dead, 20f); }
        // a death sends the hero back out of the lair and frees the boss: that is not a win (round 27 reported 'boss defeated' after dying
        // to two shades on the way in)
        if (!Dungeon.Active) { Did("lair: died on the way in; the lair sent the hero back to the surface before the boss fight"); return; }
        bool bossDied = false;
        if (IsInstanceValid(boss) && Dungeon.Active && Flat(boss.GlobalPosition - P.GlobalPosition) > 16f)
        {
            var bp = boss.GlobalPosition; var away = P.GlobalPosition - bp; away.Y = 0; away = away.LengthSquared() > .01f ? away.Normalized() : Vector3.Back;
            await Hop(bp + away * 12f + Vector3.Up * 1.5f, $"to {boss.Def.N} ({Flat(bp - P.GlobalPosition):0} m through the lair)");
            P.Hp = Game.D.MaxHp();
        }
        await Until(() => !LairIntro.Active, 20f); await Shot("lair_boss");
        float hp0 = boss.Hp; double end = Now + Math.Max(20, Left - 15);
        while (Now < end && IsInstanceValid(boss) && !boss.Dead && Dungeon.Active)
        {
            if (P.Dead) { _deaths++; Timeline("died to the lair boss"); break; }
            var adds = NearestFoe(6f, x => !x.Def.Boss && x.FromDungeon);
            if (adds != null) await Fight(adds, 12f, "mix"); else await Fight(boss, Mathf.Min(25f, (float)(end - Now)), "mix");
            if (IsInstanceValid(boss) && boss.Dead) bossDied = true;
            if (Rng.NextDouble() < .25) await Shot("lair_fight");
        }
        // down: seen dead, or freed while the hero is still in the lair alive (a death frees it too: not a win)
        bool down = bossDied || (IsInstanceValid(boss) ? boss.Dead : Dungeon.Active && !P.Dead);
        Did($"lair: boss {(down ? "defeated" : $"hp {hp0:0} -> {(IsInstanceValid(boss) ? boss.Hp : 0):0}")}");
        if (IsInstanceValid(boss) && !down && boss.Hp >= hp0 - 1f) Issue("medium", "lair_boss_untouched", $"{boss.Def.N} took no damage in the time given (level {d.Level} hero)", shotOk: true);
        if (down) { await Wait(2f); await Shot("lair_won"); var chest = NearestIn<RaidChest>("interact", c => c.CanInteract, 200f); if (chest != null) await UseThing(chest, "the raid chest", () => !chest.CanInteract); }
        if (P.Dead) await Until(() => !P.Dead, 20f);
        if (Dungeon.Active) { Dungeon.Leave(false); await Landed("lair leave"); }
    }

    // ================================================================ fast travel and the realm shift
    async Task PhaseTravel()
    {
        // fast travel: the map (M), a known place far away
        if (await OpenByKey("map", Inputs.Map))
        {
            MapView? mv = null; void Find(Node n) { foreach (var c in n.GetChildren()) { if (mv == null && c is MapView m) mv = m; Find(c); } }
            if (OpenPanel() is { } p) Find(p);
            var me = P.GlobalPosition;
            var poi = World.Pois.Where(x => Game.D.Disc.Contains(x.Id) && !x.Sky && x.Id != "village" && new Vector2(x.X - me.X, x.Z - me.Z).Length() > 150f).OrderBy(_ => Rng.Next()).FirstOrDefault();
            if (mv?.Travel == null || poi == null) { Issue("medium", "travel_unavailable", mv == null ? "the map has no map view" : "no known place to travel to"); await CloseMenu("map"); }
            else
            {
                Timeline($"fast travel to {poi.Name}"); double t0 = Now;
                mv.Travel(poi);   // what a click on the place does (MapView: a click that did not drag)
                await Wait(.5f); Quiet(60); await Landed("fast travel to " + poi.Name);
                if (Ui.AnyOpen) await CloseMenu("map after travel");
                float off = Flat(P.GlobalPosition - World.TravelPoint(poi));
                if (off > 30f) Issue("high", "travel_failed", $"fast travel to {poi.Name} left the hero {off:0} m from it", shotOk: true);
                else { await Shot("travelled_" + poi.Id); Did($"fast travel to {poi.Name} ({Now - t0:0.0} s)"); await GroundReady(P.GlobalPosition); }
            }
        }
        if (!ShadowRealm.FreeShift) { await PortalRealm(); return; }
        // the realm shift (R) and back once its cooldown allows
        if (World.Realm != 0) World.ForceRealm(0);
        await Until(() => World.ShiftCd <= 0, 15f);
        await TapA(Inputs.Realm);
        if (!await Until(() => World.Realm == 1, 4f)) { Issue("high", "realm_shift_failed", "the realm key did not shift to the Shadow realm", shotOk: true); return; }
        await Wait(2.5f); await Shot("shadow_realm"); Did("shifted to the Shadow realm");
        var e = NearestFoe(40f); if (e != null) await Fight(e, 20f, "mix");
        await Until(() => World.ShiftCd <= 0, 30f);
        await TapA(Inputs.Realm);
        if (!await Until(() => World.Realm == 0, 4f)) { Issue("high", "realm_shift_back_failed", "the realm key did not shift back to the Light realm"); World.ForceRealm(0); }
        else { await Wait(1.5f); await Shot("light_realm"); Did("shifted back to the Light"); }
    }

    /// <summary>
    /// The Shadow Realm without the free shift (data/shadow.json, ShadowRealm.FreeShift off): the realm key must only say how to get there
    /// ("Build a Shadow Portal"), which is the rule, not a bug. Then the portal path: a 2 x 3 frame of Shadow Frame blocks is set in front of the
    /// hero (a dev short-cut for the building), lit by aiming at it and pressing Interact with a Shadow Igniter, and walked into; on the far
    /// side the hero walks back into the return portal.
    /// </summary>
    async Task PortalRealm()
    {
        try { await PortalRealmSteps(); }
        finally
        {   // a talk or dialog window left open by the portal test is a finding of its own (round 3: Interact reached an NPC)
            if (Ui.AnyOpen && Ui.I!.PanelName is "dialog" or "talk" or "ask" or "shop")
            { Issue("medium", "portal_window_left_open", $"a '{Ui.I.PanelName}' window was still open when the Shadow Portal test ended", shotOk: true); Ui.I.Close(); }
        }
    }
    async Task PortalRealmSteps()
    {
        if (World.Realm != 0 && ShadowRealm.RealmAt(P.GlobalPosition) == 0) World.ForceRealm(0);
        ulong n0 = Ui.LastNoteMs; await TapA(Inputs.Realm); await Wait(.4f);
        if (World.Realm != 0) Issue("high", "realm_free_shift", "the realm key shifted realms although the free shift is off");
        else if (Ui.LastNoteMs == n0 || !Ui.LastNote.Contains("Portal")) Issue("medium", "realm_key_silent", $"the realm key did nothing and did not say how to reach the Shadow Realm (last note: '{Ui.LastNote}')", shotOk: true);
        else { Timeline($"realm key: '{Ui.LastNote}' (the intended rule)"); Did("realm key tells the player to build a Shadow Portal"); }
        if (ShadowGen.Frame == 0 || ShadowGen.Portal == 0 || BlockWorld.I?.Area is not { } a || Dungeon.Active) { Timeline("shadow portal: no frame blocks or no block area here; skipped"); return; }
        // the frame: a ring of Shadow Frame blocks (4 wide x 5 tall) round an empty 2 x 3 opening, along x, on dry ground. Round 2 built it
        // beside Witchglass Pond: water flowed into the opening (BlockSim wakes the fluids), so the game rightly saw no empty space.
        (Vector3 g, int surf)? site = null;
        int SurfaceY(Vector3 at)
        {   // the top solid block of the column in the block world (World.OnGround is the terrain, not always the block surface)
            var cc = Blocks.Cell(at);
            for (int y = cc.Y + 10; y > cc.Y - 12; y--)
            {
                byte id = a.Get(cc.X, y, cc.Z); if (id == 0 || id == 255) continue;
                if (id == Blocks.Water || id == Blocks.Lava) return int.MinValue;
                var def = Blocks.Def(id); string key = def.Key;
                if (!def.Solid || key.Contains("leaf") || key.Contains("leaves") || key.Contains("log") || key.Contains("wood")) continue;   // a tree's crown or trunk is not the ground
                return y;
            }
            return int.MinValue;
        }
        // Blocks.M(y) is the bottom of block row y in metres, so the surface block's top is M(s0 + 1): only water standing above that top
        // rules a spot out (the old test, water above M(s0) - 1, threw out every coast)
        (Vector3 g, int surf)? Find()
        {
            for (int ring = 0; ring < 6; ring++)
                for (int k = 0; k < 16; k++)
                {
                    float ang = k * Mathf.Tau / 16f + ring * .2f, r = 6f + ring * 8.4f;   // out to ~48 m
                    var at = P.GlobalPosition + new Vector3(Mathf.Cos(ang), 0, Mathf.Sin(ang)) * r;
                    if (!BlockWorld.I.ReadyAround(at, 0)) continue;
                    int s0 = SurfaceY(at); if (s0 == int.MinValue) continue;
                    bool ok = true;   // dry and level enough over the whole footprint (frame, room and the stand-in spot)
                    foreach (var (dx, dz) in new[] { (-1.5f, -2f), (1.5f, -2f), (-1.5f, 2f), (1.5f, 2f), (0f, 0f) })
                    {
                        int s = SurfaceY(at + new Vector3(dx, 0, dz));
                        if (s == int.MinValue || Mathf.Abs(s - s0) > 2 || Lands.WaterAt(at.X + dx, at.Z + dz) > Blocks.M(s0 + 1) - .2f) { ok = false; break; }
                    }
                    // away from people: Interact near an NPC talked to them instead (round 3) and the dialog stayed open
                    if (ok && GetTree().GetNodesInGroup("npcs").OfType<Npc>().Any(n => IsInstanceValid(n) && n.GlobalPosition.DistanceTo(at) < 8f)) ok = false;
                    if (ok) return (at, s0);
                }
            return null;
        }
        site = Find();
        if (site == null && Left > 40)
        {   // none here: 40 m away from the water (the direction whose ground stands highest over it), then look again
            var me = P.GlobalPosition; Vector3? best = null; float bestDry = float.MinValue;
            for (int k = 0; k < 16; k++)
            {
                float ang = k * Mathf.Tau / 16f; float x = me.X + Mathf.Cos(ang) * 40f, z = me.Z + Mathf.Sin(ang) * 40f;
                float gy = World.GroundAt(x, z), dry = gy - Lands.WaterAt(x, z);
                if (dry > bestDry) { bestDry = dry; best = World.OnGround(x, z, .6f); }
            }
            if (best is { } away)
            {
                Timeline($"shadow portal: no dry, level ground within 48 m; walking 40 m away from the water and looking again");
                await MoveTo(away, 3f, Mathf.Min(30f, Left - 25f), label: "dry ground for the portal", report: false);
                site = Find();
            }
        }
        if (site == null) { Timeline("shadow portal: no dry, level ground within 48 m (and none 40 m inland); skipped"); return; }
        var g = site.Value.g; var c = Blocks.Cell(g); int x0 = c.X, y0 = site.Value.surf + 1, z0 = c.Z; g.Y = Blocks.M(y0);
        void Set(int x, int y, int z, byte id) => BlockWorld.I!.Change(x, y, z, id);
        for (int x = x0 - 2; x <= x0 + 3; x++) for (int z = z0 - 5; z <= z0 + 5; z++)
        {
            for (int y = y0; y <= y0 + 5; y++) Set(x, y, z, 0);   // room round it and the walk in on both sides
            Set(x, y0 - 1, z, Blocks.Stone != 0 ? Blocks.Stone : ShadowGen.Frame);   // a dry, level floor
        }
        for (int x = x0 - 1; x <= x0 + 2; x++) { Set(x, y0 - 1, z0, ShadowGen.Frame); Set(x, y0 + 3, z0, ShadowGen.Frame); }   // bottom and top of the ring
        for (int y = y0; y <= y0 + 2; y++) { Set(x0 - 1, y, z0, ShadowGen.Frame); Set(x0 + 2, y, z0, ShadowGen.Frame); }      // its sides: the opening x0..x0+1, y0..y0+2
        Timeline($"shadow portal: dev short-cut set a 4x5 Shadow Frame round a 2x3 opening at block ({x0},{y0},{z0}), {Flat(g - P.GlobalPosition):0} m away");
        Game.D.Mats[ShadowPortal.Igniter] = Game.D.Mats.GetValueOrDefault(ShadowPortal.Igniter) + 1; Game.Notify();
        // stand 2 m in front of it on the side the hero comes from, aim at a side block and press Interact
        var front = new Vector3((x0 + 1) * Blocks.Size, g.Y, (z0 + .5f) * Blocks.Size + Mathf.Sign(P.GlobalPosition.Z - (z0 + .5f) * Blocks.Size + 1e-3f) * 2f);
        // within 2.5 m is in front of it (Interact reaches 3.4 m; the frame's own blocks stopped the walk 2 m short, round 12)
        var (frLen, _) = await WayLength(front);
        if (!await MoveTo(front, 2.5f, WalkBudget(frLen, 10f), shortcut: false, label: "the Shadow Portal frame")) await Hop(front + Vector3.Up * .3f, "to the front of the Shadow Portal frame");
        var side = new Vector3((x0 - 1 + .5f) * Blocks.Size, (y0 + 1.5f) * Blocks.Size, (z0 + .5f) * Blocks.Size);
        bool lit = false;
        if (Flat(side - P.GlobalPosition) > 3f) await MoveTo(side, 2.4f, 5f, sprint: false, shortcut: false, label: "the Shadow Frame's side post", report: false);   // within Interact's 3.4 m
        for (int k = 0; k < 4 && !lit; k++)
        {
            for (int i = 0; i < 6; i++) { TurnToward(side, .5f); await Wait(.03f); }
            LookAtPoint(side); await Wait(.15f);
            await TapA(Inputs.Use); await Wait(.3f);
            lit = a.Get(x0, y0, z0) == ShadowGen.Portal;
            if (!lit) side.Y += Blocks.Size * (k % 2 == 0 ? 1 : -2);
        }
        SetPitch(-.25f);
        if (Ui.AnyOpen) { string pn = Ui.I!.PanelName; Timeline($"shadow portal: a '{pn}' window opened while lighting; closing it"); await CloseMenu("after lighting the portal (" + pn + ")"); if (Ui.AnyOpen) Ui.I!.Close(); }
        if (!lit) { Issue("medium", "portal_light_failed", $"Interact at the Shadow Frame with a Shadow Igniter did not light the portal (last note: '{Ui.LastNote}')", shotOk: true); return; }
        await Shot("shadow_portal_lit"); Did("lit a Shadow Portal");
        // walk in and wait for the crossing: the same way as the return trip, from the portal blocks the frame now holds (round 8: walking
        // straight at a spot inside from where the hero stood went along the frame's plane into its side post)
        if (FindBlock(a, g, ShadowGen.Portal, 4) is not { } op) { Issue("high", "portal_cross_failed", "the lit frame holds no portal blocks", shotOk: true); return; }
        await ThroughPortal(a, op, "shadow portal", () => LoadScreen.Busy || World.Realm == 1);
        Quiet(40); await Landed("shadow portal crossing"); _lastCross = Now;
        if (World.Realm != 1) { Issue("high", "portal_cross_failed", $"standing in the lit Shadow Portal did not take the hero to the Shadow Realm (realm {World.Realm})", shotOk: true); return; }
        await Shot("shadow_realm"); Did("crossed into the Shadow Realm by the portal");
        // the landing spot (the game stands the hero ~1.2 m in front of the lit return portal) and the portal's cell if it is up already,
        // read once now: the search after the landing fight goes from there, not from wherever a chase took the hero (round 19)
        var landAt = P.GlobalPosition;
        Vector3I? rpFound = BlockWorld.I?.Area is { } ba0 ? FindBlock(ba0, landAt, ShadowGen.Portal, 6) : null;
        Timeline($"shadow realm: landed at {Fmt(landAt)}; return portal {(rpFound is { } r0 ? $"at block ({r0.X},{r0.Y},{r0.Z})" : "not built yet")}");
        var e = NearestFoe(30f); if (e != null) await Fight(e, 15f, "mix");
        // back: the return portal stands beside the landing spot. The game builds it once its ground has streamed in (ShadowPortal
        // _pending: up to 20 s after the crossing); round 18 looked at once and called it missing, so wait for it
        double tr = Now;
        if (rpFound == null)
            await Until(() => BlockWorld.I?.Area is { } bw && (rpFound = FindBlock(bw, landAt, ShadowGen.Portal, 14)) != null, 22f, .5f);
        Timeline($"return portal: {(rpFound != null ? "found" : "none")} after {Now - tr:0.0} s of waiting (searched round the landing spot, the hero {Flat(P.GlobalPosition - landAt):0} m from it)");
        if (BlockWorld.I?.Area is { } b2 && rpFound is { } rp)
        {
            await ThroughPortal(b2, rp, "return portal", () => LoadScreen.Busy || World.Realm != 1);
            Quiet(40); await Landed("return portal crossing");
            if (World.Realm == 1) Issue("medium", "portal_return_failed", "standing in the return portal (7 s) did not bring the hero back to the Lands", shotOk: true);
            else { await Shot("back_from_shadow"); Did("came back through the return portal"); }
        }
        else Issue("medium", "portal_return_missing", $"no return portal within 14 blocks of the landing spot {Fmt(landAt)} in the Shadow Realm 22 s after landing (hero at {Fmt(P.GlobalPosition)})", shotOk: true);
        if (World.Realm != 0) { await Hop(World.OnGround(0, 9, .6f), "home from the Shadow Realm"); }
    }
    /// <summary>
    /// Through a portal like a player: read its frame from the portal blocks (which way they run, their extent: the opening's centre and its
    /// normal), go to 2 m out from the centre along the normal on the hero's side (a short hop there when the walk does not line up), face
    /// the opening, walk to 0.3 m past the centre and stand still up to 7 s. Logs the axis, centre and normal and where the hero stopped.
    /// </summary>
    double _lastCross = -99;   // when the last portal crossing landed (the game holds a portal ~3 s after one)
    async Task<bool> ThroughPortal(BlockArea a, Vector3I rp, string what, Func<bool> crossed)
    {
        byte pid = ShadowGen.Portal;
        bool alongX = a.Get(rp.X + 1, rp.Y, rp.Z) == pid || a.Get(rp.X - 1, rp.Y, rp.Z) == pid;
        var ax = alongX ? new Vector3I(1, 0, 0) : new Vector3I(0, 0, 1);
        var lo = rp; var hi = rp;
        for (int i = 0; i < 12 && a.Get(lo.X - ax.X, lo.Y, lo.Z - ax.Z) == pid; i++) lo -= ax;
        for (int i = 0; i < 12 && a.Get(hi.X + ax.X, hi.Y, hi.Z + ax.Z) == pid; i++) hi += ax;
        int yb = rp.Y; for (int i = 0; i < 12 && a.Get(rp.X, yb - 1, rp.Z) == pid; i++) yb--;
        float s = Blocks.Size;
        var centre = new Vector3((lo.X + hi.X + 1) * .5f * s, yb * s, (lo.Z + hi.Z + 1) * .5f * s);
        var nrm = alongX ? new Vector3(0, 0, 1) : new Vector3(1, 0, 0);
        float side = Mathf.Sign((P.GlobalPosition - centre).Dot(nrm) + 1e-3f);
        var outside = centre + nrm * side * 2f; var rin = centre - nrm * side * Mathf.Min(.3f, s * .3f);
        Timeline($"{what}: opening blocks ({lo.X},{yb},{lo.Z})..({hi.X},{yb},{hi.Z}) along {(alongX ? "x" : "z")}, centre ({centre.X:0.0},{centre.Y:0.0},{centre.Z:0.0}), normal {(side > 0 ? "+" : "-")}{(alongX ? "z" : "x")}; lining up 2 m out at ({outside.X:0.0},{outside.Z:0.0})");
        // the arrival's loading screen and the game's portal cooldown (~3 s after a crossing) first: walking in while it held the hero
        // carried him out through the back of the opening and he stood 1.4 m behind it (round 21: '[PORTAL] in a portal but held:
        // cooldown 2.8', then 'near ... across -1.36')
        await Until(() => !LoadScreen.Busy, 8f, .1f);
        if (Now - _lastCross < 3.6) await Wait((float)(3.6 - (Now - _lastCross)));
        if (crossed()) return true;
        bool done = false; Vector3 off = default; var axv = new Vector3(ax.X, 0, ax.Z);
        // up to 3 tries, each from the side the hero is on then; short pushes near the end (no overshoot through the 1 m thick opening)
        for (int tryN = 0; tryN < 3 && !done; tryN++)
        {
            side = Mathf.Sign((P.GlobalPosition - centre).Dot(nrm) + 1e-3f);
            outside = centre + nrm * side * 2f; rin = centre - nrm * side * Mathf.Min(.15f, s * .15f);
            await MoveTo(() => outside, .4f, 10f, shortcut: false, label: "in front of the " + what, report: false);
            if (!crossed() && Flat(outside - P.GlobalPosition) > .6f) await Hop(outside + Vector3.Up * .3f, $"lining up 2 m in front of the {what} (the walk stopped {Flat(outside - P.GlobalPosition):0.0} m off)");
            for (int i = 0; i < 10; i++) { TurnToward(rin, .6f); await Wait(.03f); }
            done = crossed();
            for (float t = 0; t < 5f && !done && Flat(rin - P.GlobalPosition) > .15f; t += .05f)
            {
                float left = Flat(rin - P.GlobalPosition);
                Hold(Inputs.Forward, left > .9f || (int)(t / .05f) % 3 == 0);   // the last metre in short steps
                TurnToward(rin, .5f); await Wait(.05f); done = crossed();
            }
            Hold(Inputs.Forward, false);
            off = P.GlobalPosition - centre;
            Timeline($"{what}: try {tryN + 1}: stopped {Flat(rin - P.GlobalPosition):0.00} m from the spot inside (along {off.Dot(axv):0.00} m, across {off.Dot(nrm):0.00} m from the centre)");
            if (done || Mathf.Abs(off.Dot(nrm)) < .45f) break;   // in the opening's plane: wait there
        }
        Timeline($"{what}: waiting still");
        for (float t = 0; t < 7f && !done; t += .1f) { await Wait(.1f); done = crossed(); }
        Timeline($"{what}: crossing {(done ? "started" : "did not start")}");
        return done;
    }    /// <summary>The nearest block of one kind within r blocks of a point (block coordinates), or null.</summary>
    static Vector3I? FindBlock(BlockArea a, Vector3 at, byte id, int r)
    {
        var c = Blocks.Cell(at); Vector3I? best = null; int bd = int.MaxValue;
        for (int x = -r; x <= r; x++) for (int y = -4; y <= 6; y++) for (int z = -r; z <= r; z++)
        {
            if (a.Get(c.X + x, c.Y + y, c.Z + z) != id) continue;
            int d = x * x + y * y + z * z; if (d < bd) { bd = d; best = new Vector3I(c.X + x, c.Y + y, c.Z + z); }
        }
        return best;
    }
}
