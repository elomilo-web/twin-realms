using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace TwinRealms;

/// <summary>
/// AutoPlay's phases, part 1: character creation and entering the world, moving (walk, run, sprint, jump, crouch, strafe, climb, swim),
/// the camera (orbit, pitch, zoom, first person, lock-on), melee (chains, heavies, guard and parry, side-steps and rolls, backstabs) and
/// skills (every learned skill, channelled holds), mining and building and chopping. Part 2: AutoPlayPhases2.cs.
/// </summary>
public partial class AutoPlay
{
    void BuildPhases()
    {
        _phases.Clear();
        _phases.Add(new("create", "title screen, create a hero in the creator (every tab, random looks), enter the world", 150, PhaseCreate));
        _phases.Add(new("move", "walk, run, sprint, jump, crouch, strafe, climb a slope, swim and dive, roam", 110, PhaseMove));
        _phases.Add(new("camera", "orbit, pitch, zoom, first person, lock-on cycling, the camera beside houses", 75, PhaseCamera));
        _phases.Add(new("melee", "fights: light chains, held chains, heavies, guard and parry taps, side-steps and rolls, backstabs, loot, a kill quest", 150, PhaseMelee));
        _phases.Add(new("skills", "every learned skill from the hotbar on a target, channelled holds (spell circles), potions", 130, PhaseSkills));
        _phases.Add(new("build", "build mode: dig with every pickaxe tier, place blocks, chop trees with every axe tier", 110, PhaseBuild));
        _phases.Add(new("menus", "every menu by its key and the menu bar, settings tabs, buttons inside, screenshots", 110, PhaseMenus));
        _phases.Add(new("loot", "chests, gathering nodes, picking up drops", 70, PhaseLoot));
        _phases.Add(new("mount", "summon the horse, ride, gallop, jump, get off", 55, PhaseMount));
        _phases.Add(new("updraft", "ride an updraft up to a sky island and walk on it", 70, PhaseUpdraft));
        _phases.Add(new("town", "talk to town NPCs, open a shop, the home storage chest", 80, PhaseTown));
        _phases.Add(new("sleep", "sleep in the home bed", 45, PhaseSleep));
        _phases.Add(new("death", "die in a fight and respawn", 50, PhaseDeath));
        _phases.Add(new("dungeon", "enter a dungeon by its door, fight down the layers to the boss, descend, leave", 220, PhaseDungeon));
        _phases.Add(new("lair", "Scarletta's lair by its gate (hero raised to a fitting level and gear), fight the boss", 150, PhaseLair));
        _phases.Add(new("travel", "fast travel from the map, realm shift and back", 70, PhaseTravel));
        // round 16: what players do that the bot never touched (AutoPlayPhases3.cs)
        _phases.Add(new("inventory", "the pack: unequip and re-equip each slot, swap weapons, drop and pick up, sort, sell one item", 110, PhaseInventory));
        _phases.Add(new("craft", "every crafting station (hand, table, smith, jeweler, alchemy, rune) and cooking: one recipe each with granted materials", 110, PhaseCraft));
        _phases.Add(new("quest", "accept a kill quest from its giver, do it, turn it in for the reward; the journal shows it", 100, PhaseQuest));
        _phases.Add(new("fish", "fishing (cast, bite, reel, catch), a boat on the water (place, board, row 30 m, get out)", 100, PhaseFishBoat));
        _phases.Add(new("pet", "catch a monster with a Soul Cube; the pet follows and fights", 90, PhasePet));
        _phases.Add(new("save", "save, quit to title, play the slot again: everything the hero had must be back", 90, PhaseSave));
        AddStepPhases();   // 2026-12-06: the block step course and every dungeon door (AutoPlaySteps.cs)
        _phaseNames.Clear(); _phaseNames.AddRange(_phases.Select(p => p.Name));
    }

    /// <summary>Dev grant: gear of the hero's level in every slot, only what the class may wear (round 17/18: a samurai was handed kite
    /// shields its class cannot use; the game only takes such gear off on load or when proficiencies change, so the grant follows the rule
    /// the pack's equip click follows), and a weapon of the class's own type (random rolls never made a katana). always = replace every
    /// slot; else a worn piece is kept half the time.</summary>
    void GrantUsableGear(PlayerStats d, float bonus, bool always)
    {
        foreach (var slot in PlayerStats.Slots)
        {
            if (slot == "weapon") continue;
            try
            {
                if (!always && d.Eq.TryGetValue(slot, out var cur) && cur != null && Proficiency.Why(d, cur) == null && Rng.NextDouble() >= .5) continue;
                for (int i = 0; i < 16; i++) { var it = Items.Roll(d.Level, bonus, slot); if (Proficiency.Why(d, it) == null) { d.Eq[slot] = it; break; } }
                if (d.Eq.GetValueOrDefault(slot) is { } worn && Proficiency.Why(d, worn) != null) d.Eq[slot] = null;
            }
            catch (Exception e) { Issue("medium", "grant_failed", $"rolling gear for {slot} threw: {e.Message}"); }
        }
        string wt = d.WType();
        if (wt != "unarmed") { var w = Items.Roll(d.Level, bonus, "weapon", wt: wt); if (Proficiency.Why(d, w) == null) d.Eq["weapon"] = w; }
        if (d.Weapon?.Two == true && d.Eq.GetValueOrDefault("shield") is { Slot: "shield" }) d.Eq["shield"] = null;   // (both hands on the weapon)
        Game.Notify();
    }

    /// <summary>Class and race for this run from the seed: every class (and race) comes round over the runs, so their skills all get tested.</summary>
    (string cls, string race) SeedHero()
    {
        var cls = Classes.All.Select(c => c.Id).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var races = Races.All.Select(r => r.Id).OrderBy(x => x, StringComparer.Ordinal).ToList();
        int s = Math.Abs(SeedArg);
        return (cls[s % cls.Count], races[(s / cls.Count) % races.Count]);
    }

    // ================================================================ create: the title screen and the creator, as a new player
    async Task PhaseCreate()
    {
        // a normal launch opens the launcher first (Updater.cs: update check, patch notes, online login): its PLAY OFFLINE unlocks once the
        // server answered or the 30 s check gave up; a player presses it to reach the title screen. (The bot used to wait for the title only.)
        await Until(() => Ui.I != null && Ui.AnyOpen && Ui.I.PanelName is "title" or "launcher", 10f);
        if (Ui.I?.PanelName == "launcher")
        {
            float tl = 0; Button? play = null;
            while (tl < 45f && Ui.I.PanelName == "launcher") { play = FindButton(OpenPanel(), "PLAY OFFLINE"); if (play != null) break; await Wait(.25f); tl += .25f; }
            Timeline($"launcher: PLAY OFFLINE ready after {tl:0.0} s (update check)");
            if (tl > 10f) Issue("low", "launcher_slow", $"the launcher's update check kept PLAY OFFLINE locked for {tl:0} s");
            await Shot("launcher"); if (OpenPanel() is { } lp) CheckText(lp, "launcher");
            if (play != null) await Click(play, "launcher: play offline");
            // the launcher sizes the window for itself and leaving it maximizes it: back to the bot's 1280x720 so the pictures and the
            // on-screen checks match every run (a 648 px tall launcher window put the pause menu's last lines off screen)
            await Wait(.3f);
            if (DisplayServer.GetName() != "headless") { DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed); DisplayServer.WindowSetSize(new Vector2I(W, H)); }
        }
        if (!await Until(() => Ui.I != null && Ui.AnyOpen && Ui.I.PanelName == "title", 30f)) { Issue("critical", "title_missing", $"the title screen did not show within 30 s (screen: '{Ui.I?.PanelName}')"); await QuickStart(); return; }
        await Wait(1.2f); await Shot("title"); if (OpenPanel() is { } tp) CheckText(tp, "title");
        var create = FindButton(OpenPanel(), "Create a hero");
        if (create == null) { Issue("high", "ui_missing_button", "the title screen has no 'Create a hero' button on a fresh save"); await QuickStart(); return; }
        await Click(create, "title: create a hero"); _menuClicks["creator"] = 1;
        if (!await Until(() => FindButton(OpenPanel(), "Begin the journey") != null, 5f)) { Issue("high", "ui_failed_open", "'Create a hero' did not open the creator"); await QuickStart(); return; }
        await Wait(.8f); await Shot("creator"); if (OpenPanel() is { } cp) CheckText(cp, "creator");
        // a few dice throws for everything (Shift+R), then each tab (Page Down) with a random look (R) now and then
        for (int i = Rng.Next(1, 4); i > 0; i--) { await Key(Godot.Key.R, shift: true); await Wait(.5f); }
        for (int tab = 0; tab < 5; tab++)
        {
            await Key(Godot.Key.Pagedown); await Wait(.6f);
            if (Rng.NextDouble() < .6) { await Key(Godot.Key.R); await Wait(.5f); }
            await Shot("creator_tab" + tab); if (OpenPanel() is { } p) CheckText(p, "creator tab " + tab);
        }
        Did("creator: random hero, every tab seen");
        // the class and race from the seed (the creator's own pick for them, as the class and race buttons set it), so the classes rotate
        // over the runs; the looks stay the dice's
        var (wantCls, wantRace) = SeedHero(); Ui.DevPick(wantRace, wantCls);
        Timeline($"class rotation: seed {SeedArg} -> {wantRace} {wantCls}");
        double t0 = Now;
        var go = FindButton(OpenPanel(), "Begin the journey");
        if (go != null) await Click(go, "creator: begin"); else await Key(Godot.Key.Enter);
        if (!await Until(() => HasHero, 60f)) { Issue("critical", "world_never_built", "no hero 60 s after 'Begin the journey'"); return; }
        await Until(() => !LoadScreen.Busy, 60f);
        float load = (float)(Now - t0); NoteLoad(load); Timeline($"world entered in {load:0.0} s; slowest steps: {LoadScreen.LastBreakdown}");   // (LoadScreen step timings)
        if (load > 30) Issue("medium", "slow_load", $"entering the world took {load:0} s");
        Did($"entered the world as a {Game.D.Race} {Game.D.Class} ({load:0.0} s)");
        if (Game.D.Class != wantCls || Game.D.Race != wantRace) Issue("medium", "creator_pick_lost", $"the creator was set to a {wantRace} {wantCls} but the hero entered as a {Game.D.Race} {Game.D.Class}");
        Cover("class rotation", $"ran: {Game.D.Race} {Game.D.Class} (seed {SeedArg})");
        await AfterWorld();
    }

    /// <summary>No create phase in this run: a hero made straight through the game's own new-hero hook.</summary>
    async Task QuickStart()
    {
        if (HasHero) { await AfterWorld(); return; }
        await Until(() => Ui.I != null && Ui.OnNew != null, 30f);
        Ui.I?.Close(); Input.MouseMode = Input.MouseModeEnum.Visible;
        var (cls, race) = SeedHero();   // the class rotation (seed -> class and race)
        Ui.OnNew?.Invoke(cls, "Autoplay", race);
        Cover("class rotation", $"ran: {race} {cls} (seed {SeedArg}, quick start)");
        if (!await Until(() => HasHero, 60f)) { Issue("critical", "world_never_built", "no hero 60 s after starting a new game"); return; }
        await Until(() => !LoadScreen.Busy, 60f);
        await AfterWorld();
    }

    /// <summary>Once in the world: wait for the ground, then the dev grants so every feature is in reach (level, gear, skills, tools, horse,
    /// places known, potions, gold).</summary>
    async Task AfterWorld()
    {
        await GroundReady(P.GlobalPosition, 25f); await Wait(1f);
        await Shot("world_start");
        var d = Game.D;
        // the grants are the bot's own set-up, not play: the gear, the hero rebuilt in it, 100 skills and level 30 land in one frame (189 ms,
        // round 7). The frame detector looks away for ~2 s (frames) so that is not reported as a game stutter.
        Quiet(150);
        Admin.ApplyLocal("level", "30");
        d.HpPot += 40; d.MpPot += 40; d.Gold += 20000; d.Horse = true;
        foreach (var poi in World.Pois) if (!d.Disc.Contains(poi.Id)) d.Disc.Add(poi.Id);
        GrantUsableGear(d, 2f, always: false);
        int granted = 0;
        foreach (var k in Skills.All) if (k.Kind != "resurrect" && !d.Skills.ContainsKey(k.Id)) { d.Skills[k.Id] = new SkillState { Rank = 3 }; granted++; }
        foreach (var kind in new[] { "pickaxe", "axe", "shovel" }) for (int t = 1; t <= ToolDb.Tiers(kind); t++) ToolDb.Give(d, kind, t);
        if (Admin.GiveKey("stone") is { } sk) Admin.ApplyLocal("give", sk + " 40");
        if (Admin.GiveKey("planks") is { } pk) Admin.ApplyLocal("give", pk + " 40");
        Game.Notify(); P.Hp = d.MaxHp(); P.Mp = d.MaxMp(); P.St = d.MaxSt();
        Timeline($"granted: level {d.Level}, gear in every slot, {granted} skills, every tool tier, horse, {World.Pois.Count} places known, potions, gold");
        Did($"dev grants: level {d.Level}, {d.Skills.Count} skills, tools, horse, places");
        Quiet(150); await Wait(1.5f);   // (the hero's model and HUD rebuild on the next frames)
    }

    // ================================================================ move
    /// <summary>Why a held move key may rightly not move the hero now (a swing, a stagger, a stun, a hunting monster within 6 m), else null.</summary>
    string? MoveExcuse(float foeR = 6f)
    {
        if (!HasHero) return "no hero";
        if (P.Staggered) return "staggered";
        if (P.Busy) return "attacking or casting";
        if (P.Statuses.Stunned) return "stunned";
        var near = NearestFoe(foeR, e => e.Hunting);
        return near != null ? $"{near.Def.N} hunting {Flat(near.GlobalPosition - P.GlobalPosition):0.0} m away" : null;
    }

    async Task PhaseMove()
    {
        var (start, startT) = await WalkableOpenGround(P.GlobalPosition.X, P.GlobalPosition.Z, 40f, "open ground");
        await MoveTo(start, 3f, startT, label: "open ground");
        // walk, then run (the default), then sprint: distance in a fixed time
        // (Forward alone is the run: there is no walk key held; round 9 called it "walk")
        foreach (var (mode, secs) in new[] { ("run", 2.5f), ("sprint", 3f) })
        {
            // along a clear, level line (~30 m; round 9: a random heading ran into a cliff and read as a slow sprint); the speed counts only
            // frames on the floor with nothing tall ahead, and a test that rose or fell over 1.5 m is not judged
            var line = ClearRun(30f);
            if (line is { } lp) { for (int i = 0; i < 8; i++) { TurnToward(lp, .6f); await Wait(.03f); } } else MouseLook(Rng.Next(-900, 900), 0);
            var p0 = P.GlobalPosition; float st0 = P.St, yMin = p0.Y, yMax = p0.Y, dist = 0, timeOn = 0; var lastP = p0;
            Hold(Inputs.Forward, true); if (mode == "sprint") Hold(Inputs.Sprint, true);
            for (float t = 0; t < secs; t += .05f)
            {
                if (line is { } lq) TurnToward(lq, .3f);
                await Wait(.05f);
                var now = P.GlobalPosition; yMin = Mathf.Min(yMin, now.Y); yMax = Mathf.Max(yMax, now.Y);
                if (t > .4f && P.IsOnFloor() && !TallAhead()) { dist += Flat(now - lastP); timeOn += .05f; }   // (after the start-up)
                lastP = now;
            }
            Hold(Inputs.Forward, false); Hold(Inputs.Sprint, false);
            float sp = timeOn > .5f ? dist / timeOn : Flat(P.GlobalPosition - p0) / secs;
            bool level = yMax - yMin <= 1.5f && line != null;
            Timeline($"{mode}: {sp:0.0} m/s over {timeOn:0.0} s on clear floor{(level ? "" : $" (not judged: {(line == null ? "no clear line" : $"rose/fell {yMax - yMin:0.0} m")})")}, stamina {st0:0} -> {P.St:0}"); Did($"{mode} {sp:0.0} m/s");
            if (Flat(P.GlobalPosition - p0) < secs && MoveExcuse() is { } why) Timeline($"{mode}: short run not judged ({why})");
            else if (Flat(P.GlobalPosition - p0) < secs) Issue("high", "move_no_progress", $"{mode} for {secs} s moved the hero only {Flat(P.GlobalPosition - p0):0.0} m", shotOk: true);
            if (mode == "sprint" && level && sp < Feel.Run * .9f) Issue("medium", "sprint_slow", $"sprinting at {sp:0.0} m/s on clear level floor, under the run speed {Feel.Run:0.0}");
            if (mode == "sprint" && P.St >= st0 - .5f && st0 > 5) Issue("low", "sprint_no_stamina", "sprinting 3 s used no stamina");
            await Wait(.4f);
        }
        // strafe and back-pedal, each a moment
        // a step under attack is not judged: a swing or a stagger holds the hero still by design (round 13 shot 0014: a wolf mid-swing);
        // such a step is tried again (up to 3 times), then skipped with a timeline line
        foreach (var k in new[] { Inputs.Left, Inputs.Right, Inputs.Back })
        {
            for (int tries = 0; tries < 3; tries++)
            {
                var p0 = P.GlobalPosition; float hp0 = P.Hp; string? excuse = MoveExcuse();
                Hold(k, true);
                for (float t = 0; t < .9f; t += .05f) { await Wait(.05f); excuse ??= MoveExcuse(); }
                Hold(k, false);
                if (P.Hp < hp0 - .5f) excuse ??= "the hero took damage";
                if (Flat(P.GlobalPosition - p0) >= .5f) break;
                if (excuse == null) { Issue("medium", "move_no_progress", $"holding {k} 0.9 s did not move the hero"); break; }
                Timeline($"holding {k}: not judged ({excuse}){(tries < 2 ? ", again" : ", skipped")}"); await Wait(.6f);
            }
        }
        // jumps: standing and running
        for (int i = 0; i < 3; i++)
        {
            // a jump is only tested from the floor: on it for 0.3 s first (round 15: pressed while still falling, 1.4 s in the air;
            // the game rightly refused). Up to 3 s of waiting, else this jump is skipped.
            float onFor = 0, waited = 0;
            while (onFor < .3f && waited < 3f) { await Wait(.05f); waited += .05f; onFor = P.IsOnFloor() && !P.Swimming ? onFor + .05f : 0; }
            if (onFor < .3f) { Timeline($"jump {i + 1}: not tested, the hero was not on the floor for 0.3 s within 3 s"); continue; }
            float y0 = P.GlobalPosition.Y, top = y0; if (i == 2) Hold(Inputs.Forward, true);
            await TapA(Inputs.Jump); for (int f = 0; f < 12; f++) { await Wait(.05f); top = Mathf.Max(top, P.GlobalPosition.Y); }
            Hold(Inputs.Forward, false);
            if (top - y0 < .35f) Issue("high", "jump_failed", $"a jump rose only {top - y0:0.00} m", shotOk: true);
            await Wait(.5f);
        }
        Did("strafed, back-pedalled, jumped 3 times");
        // crouch / sneak toggle
        await TapA(Inputs.Sneak); await Wait(.3f);
        if (!P.Sneaking) Issue("medium", "sneak_failed", "the sneak key did not crouch the hero");
        else { Hold(Inputs.Forward, true); await Wait(1.5f); Hold(Inputs.Forward, false); await Shot("sneaking"); await TapA(Inputs.Sneak); await Wait(.3f); if (P.Sneaking) Issue("medium", "sneak_stuck", "the sneak key did not stand the hero back up"); }
        Did("crouched and sneaked");
        // climb: a point up to 60 m off that is 4+ m higher, walked (jumping steps) without short-cuts
        var up = HigherGround(P.GlobalPosition, 4f);
        if (up is { } u0 && await BlockPath(P.GlobalPosition, u0, 2.5f) == null) { Timeline($"higher ground at {Fmt(u0)}: no walkable block path to it; climb skipped"); up = null; }   // (round 9: 35 s spent on an unreachable top)
        if (up is { } u)
        {
            float y0 = P.GlobalPosition.Y; bool got = await MoveTo(u, 2.5f, 35f, shortcut: false, label: "higher ground");
            Did($"climbed {P.GlobalPosition.Y - y0:0.0} m toward higher ground ({(got ? "reached" : "not reached")})");
        }
        // swim: the nearest open lake, walk in, dive, come up, walk out
        if (Left > 35) await Swim(); else Timeline($"swim skipped: {Left:0} s left in the phase");
        // roam: random points around, like a player looking about, until the phase's time is nearly up
        for (int i = 0; i < 4 && Left > 60; i++)
        {
            float a = (float)Rng.NextDouble() * Mathf.Tau, r = 15f + (float)Rng.NextDouble() * 25f; var me = P.GlobalPosition;
            var to = World.OnGround(me.X + Mathf.Cos(a) * r, me.Z + Mathf.Sin(a) * r, .6f);
            if (Lands.WaterAt(to.X, to.Z) > to.Y - .5f) continue;
            await MoveTo(to, 2f, 20f, shortcut: false, label: "a roam point");
            if (Rng.NextDouble() < .4) await TapA(Inputs.Jump);
        }
        Did("roamed");
    }

    Vector3? HigherGround(Vector3 me, float rise)
    {
        for (int ring = 1; ring <= 6; ring++)
            for (int k = 0; k < 12; k++)
            {
                float a = k / 12f * Mathf.Tau, r = ring * 10f, x = me.X + Mathf.Cos(a) * r, z = me.Z + Mathf.Sin(a) * r, g = World.GroundAt(x, z);
                if (g > me.Y + rise && g < me.Y + rise * 4f && Lands.WaterAt(x, z) < g - .5f) return World.OnGround(x, z, .6f);
            }
        return null;
    }

    async Task Swim()
    {
        var me = P.GlobalPosition;
        var lake = Lands.All.SelectMany(l => l.Lakes).Where(l => !float.IsNaN(l.Level) && !l.Name.Contains("Frost")).OrderBy(l => new Vector2(l.X - me.X, l.Z - me.Z).Length()).FirstOrDefault();
        if (lake == null) { Timeline("no lake to swim in"); return; }
        var dirIn = new Vector2(me.X - lake.X, me.Z - lake.Z); dirIn = dirIn.LengthSquared() > 1 ? dirIn.Normalized() : Vector2.Right;
        var shore = new Vector2(lake.X, lake.Z) + dirIn * (lake.R + 8f);
        await MoveTo(World.OnGround(shore.X, shore.Y, .6f), 3f, 40f, label: "a lake shore (" + lake.Name + ")");
        var mid = new Vector3(lake.X + dirIn.X * lake.R * .4f, lake.Level, lake.Z + dirIn.Y * lake.R * .4f);
        bool swum = false;
        Hold(Inputs.Forward, true);
        for (float t = 0; t < Mathf.Min(25f, Left - 12f) && !swum; t += .1f) { TurnToward(mid, .3f); await Wait(.1f); swum = P.Swimming; }
        await Wait(1.2f); Hold(Inputs.Forward, false);
        if (!swum) { Issue("medium", "swim_never", $"walked toward the middle of {lake.Name} for 25 s and never swam (at {Fmt(P.GlobalPosition)})", shotOk: true); return; }
        await Shot("swimming");
        Hold(Inputs.Dive, true); await Wait(1.6f); bool under = P.HeadUnder; Hold(Inputs.Dive, false);
        if (under) await Shot("underwater"); else Issue("low", "dive_failed", "holding the dive key 1.6 s did not take the head under water");
        Hold(Inputs.Jump, true); await Wait(1.5f); Hold(Inputs.Jump, false);
        Did($"swam in {lake.Name}{(under ? ", dived" : "")}");
        // back out as a player does: hold Forward toward the shore; the game climbs the hero out onto a bank up to 1.1 m above the water
        // without a jump (the old way, MoveTo's jump-and-strafe unsticking, fought that)
        var bank = World.OnGround(shore.X, shore.Y, .6f); float st = 0, outFor = 0;
        Hold(Inputs.Forward, true);
        try
        {
            while (st < Mathf.Min(40f, Mathf.Max(5f, Left - 2f)) && outFor < .5f && HasHero && !P.Dead)
            {
                TurnToward(bank, .3f); Hold(Inputs.Sprint, P.St > Game.D.MaxSt() * .3f);
                await Wait(.1f); st += .1f;
                outFor = !P.Swimming && P.IsOnFloor() ? outFor + .1f : 0f;
            }
        }
        finally { Hold(Inputs.Forward, false); Hold(Inputs.Sprint, false); }
        Timeline(P.Swimming ? $"swim out: still swimming after {st:0} s" : $"swam out onto the bank in {st:0.0} s");
        if (P.Swimming) Issue("medium", "swim_cannot_leave", $"holding Forward toward the shore for {st:0} s did not climb out of {lake.Name} (at {Fmt(P.GlobalPosition)})", shotOk: true);
        else await MoveTo(bank, 3f, 15f, label: "back to the shore");
    }

    // ================================================================ camera
    async Task PhaseCamera()
    {
        // a full turn, slow then fast, with the pitch swept; zoom in and out
        for (int i = 0; i < 40; i++) { MouseLook(55f, (float)Math.Sin(i * .3) * 14f); await Wait(.05f); }
        await Shot("orbit_a");
        for (int i = 0; i < 12; i++) { MouseLook(-260f, 0); await Wait(.04f); }
        SetPitch(-1.1f); await Wait(.3f); await Shot("look_down"); SetPitch(.7f); await Wait(.3f); await Shot("look_up"); SetPitch(-.25f);
        await Wheel(true, 8); await Wait(.3f); await Shot("zoom_in"); await Wheel(false, 16); await Wait(.3f); await Shot("zoom_out"); await Wheel(true, 8);
        Did("orbited, pitched, zoomed");
        // first person and back
        await TapA(Inputs.View); await Wait(.6f);
        if (P.Rig?.FirstPerson != true) Issue("medium", "first_person_failed", "the view key did not switch to first person");
        else
        {
            for (int i = 0; i < 20; i++) { MouseLook(60f, 0); await Wait(.04f); }
            await Wait(.4f); await Shot("first_person");   // (idle: no weapon in view by design, tuning fpGear.hide)
            // a swing brings the weapon into view (the owner, 2026-12-04: "hide weapon in hand in first person but show it on swing")
            Hold(Inputs.Attack, true); await Wait(.22f); await Shot("first_person_swing"); Hold(Inputs.Attack, false); Swings++; await Wait(.6f);
        }
        await TapA(Inputs.View); await Wait(.5f);
        if (P.Rig?.FirstPerson == true) { Issue("medium", "first_person_stuck", "the view key did not switch back to third person"); Game.Set.FirstPerson = false; }
        Did("first person and back");
        // lock-on: three foes in front, Tab picks one, Tab again cycles, Q lets go
        var foes = Foes(25f).Take(3).ToList();
        while (foes.Count < 3) { var e = SpawnFoe("goblin", Math.Max(1, Game.D.Level - 5), 7f + foes.Count * 2.5f); foes.Add(e); }
        await Wait(.6f);
        foreach (var e in foes) if (IsInstanceValid(e)) e.Stun(12f);
        var c = foes.Where(IsInstanceValid).Aggregate(Vector3.Zero, (a, e) => a + e.GlobalPosition) / Math.Max(1, foes.Count(IsInstanceValid));
        for (int i = 0; i < 20; i++) { TurnToward(c, .3f); await Wait(.03f); }
        await TapA(Inputs.Lock); await Wait(.3f);
        var first = Targeting.Current;
        if (first == null) Issue("high", "lockon_failed", "Tab with three monsters in front did not lock on", shotOk: true);
        else
        {
            await Shot("locked_on");
            for (int i = 0; i < 15; i++) { MouseLook(Rng.Next(-30, 30), 0); await Wait(.05f); }   // the camera follows the lock
            await TapA(Inputs.Lock); await Wait(.3f);
            if (Targeting.Current == first && foes.Count(x => IsInstanceValid(x) && !x.Dead) > 1) Issue("low", "lockon_no_cycle", "a second Tab kept the same target with others near");
            await TapA(Inputs.Unlock); await Wait(.2f);
            if (Targeting.Current != null) Issue("medium", "lockon_no_release", "Q did not release the lock");
        }
        Did("lock-on, cycle, release");
        foreach (var e in foes) if (IsInstanceValid(e) && _spawned.Contains(e)) e.QueueFree();
        // in town beside the houses: the camera swung round close to walls (where it clips)
        if (World.GetPoi("village") is { } v && Left > 25)
        {
            await MoveTo(World.TravelPoint(v), 3f, Mathf.Clamp(Left - 20f, 8f, 40f), label: "the village");
            for (int k = 0; k < 3 && Left > 12; k++)   // (paced on the phase's time: this walk ran the camera phase into its watchdog)
            {
                // a spot the hero can stand on and walk to: random spots fell on roofs, inside yards and behind fences, and the walk
                // re-planned round them until the time ran out (round 12: 12 m / 7 m left). Up to 6 tries; the budget comes from the
                // found way's length (about 4 m/s, half again for corners, +4 s), else from the straight distance.
                float fit = Left - 9f; if (fit < 5f) break;
                Vector3 to = P.GlobalPosition; float wayLen = -1f;
                for (int tries = 0; tries < 6 && wayLen < 0; tries++)
                {
                    float a = (float)Rng.NextDouble() * Mathf.Tau, rr = v.R * (.3f + .3f * (float)Rng.NextDouble());
                    var cand = World.OnGround(v.X + Mathf.Cos(a) * rr, v.Z + Mathf.Sin(a) * rr, .6f);
                    if (Mathf.Abs(cand.Y - P.GlobalPosition.Y) > 2.5f || Flat(cand - P.GlobalPosition) < 6f) continue;   // a roof or a ledge; or no walk at all
                    var way = await BlockPath(P.GlobalPosition, cand, 1.2f, 8000);
                    if (way == null || way.Count == 0) continue;
                    float len = 0; var pv = P.GlobalPosition; foreach (var w in way) { len += Flat(w - pv); pv = w; }
                    to = cand; wayLen = len;
                }
                if (wayLen < 0) { Timeline("between the houses: no reachable spot found in 6 tries (roofs, yards, fences): turning the camera here"); }
                float dist = wayLen >= 0 ? wayLen : 0f;
                float need = dist / 4f * 1.5f + 4f;
                if (need > fit) { to = P.GlobalPosition.Lerp(to, Mathf.Max(0f, (fit - 4f) / 1.5f * 4f) / Mathf.Max(dist, .01f)); to = World.OnGround(to.X, to.Z, .6f); need = fit; Timeline($"between the houses: {dist:0} m does not fit {fit:0} s, walking {Flat(to - P.GlobalPosition):0} m of it"); }
                if (wayLen >= 0) await MoveTo(to, 5f, need, shortcut: false, label: "between the houses");   // (within 5 m is between them: narrow gaps stopped the walk 4-5 m short, round 9)
                for (int i = 0; i < 30; i++) { MouseLook(90f, (float)Math.Sin(i * .4) * 10f); await Wait(.05f); }
                await Wheel(false, 10); for (int i = 0; i < 20; i++) { MouseLook(90f, 0); await Wait(.05f); } await Wheel(true, 10);
            }
            await Shot("town_camera"); Did("camera turned between the village houses");
        }
    }

    // ================================================================ melee
    async Task PhaseMelee()
    {
        // a kill quest running alongside, to see it count
        var quest = Quests.All.FirstOrDefault(q => q.Kind == "kill" && q.MatchType == "" && Quests.Available(q)) ?? Quests.All.FirstOrDefault(q => q.Kind == "kill" && Quests.Available(q));
        int qn0 = 0; if (quest != null) { Quests.Accept(quest); qn0 = Game.Q(quest.Id).N; Timeline($"quest accepted: {quest.Name} ({quest.MatchType})"); }
        int kills0 = Game.D.Kills; var typesKilled = new List<string>();
        var spot = OpenGround(0, 9, 70f); await MoveTo(spot, 4f, 50f, label: "a fighting field");
        string[] types = { "goblin", "wolf", "brute", "goblin" };
        int fights = 0;
        while (Left > 40)
        {
            Enemy? e = NearestFoe(45f, x => !x.Def.Boss && x.Level <= Game.D.Level + 6);
            if (e == null || Rng.NextDouble() < .3) e = SpawnFoe(types[fights % types.Length], Math.Max(1, Game.D.Level - 3 + Rng.Next(5)), 10f + Rng.Next(8));
            await Wait(.5f);
            string type = e.Type;
            float fightFor = Mathf.Clamp(Left - 15f, 8f, 35f);   // (each fight fits in what the phase has left, with room for the loot)
            if (fights % 3 == 1 && e.Unaware && Left > 50) { await TryBackstab(e); if (IsInstanceValid(e) && !e.Dead) await Fight(e, Mathf.Clamp(Left - 15f, 8f, 30f), "melee"); }
            else await Fight(e, fightFor, fights % 2 == 0 ? "melee" : "mix");
            if (!IsInstanceValid(e) || e.Dead) typesKilled.Add(type);
            fights++; if (Left > 12) await PickUpLoot(12f);
            if (!HasHero) return;
            if (P.Dead) { _deaths++; Timeline("died in the melee phase"); await Until(() => !P.Dead, 15f); await Wait(2f); }
            if (fights >= 7 || Left < 40) break;
        }
        Did($"{fights} fights, {Game.D.Kills - kills0} kills ({string.Join(",", typesKilled)})");
        if (quest != null)
        {
            int qn = Game.Q(quest.Id).N, s = Game.Q(quest.Id).S; int matching = quest.MatchType == "" ? typesKilled.Count : typesKilled.Count(t => t == quest.MatchType);
            Timeline($"quest {quest.Name}: {qn0} -> {qn} / {quest.Need} (state {s}), matching kills {matching}");
            if (matching > 0 && qn <= qn0 && s == 1) Issue("high", "quest_not_progressing", $"quest '{quest.Name}' stayed at {qn}/{quest.Need} after {matching} matching kills");
        }
    }

    public async Task PickUpLoot(float within)
    {
        // drops the game leaves lying on purpose are not chased: the pickup filter's unwanted items (Pack > Pickup filter) and drops the
        // hero let go (Loot.Hold). Round 11: seven 8 s walks to drops 1-5 m away that the filter would never pick up.
        static bool Takes(Node3D n) => n is not Loot lo || (!lo.Hold && (lo.Item == null || Loot.Wanted(lo.Item) || Game.D.PickScrap));
        int skipped = GetTree().GetNodesInGroup("loot").OfType<Node3D>().Count(n => IsInstanceValid(n) && n.GlobalPosition.DistanceTo(P.GlobalPosition) < within && !Takes(n));
        if (skipped > 0) Timeline($"loot: {skipped} drop(s) near left lying by the pickup filter (not chased)");
        for (int i = 0; i < 8; i++)
        {
            var l = NearestIn<Node3D>("loot", Takes, within); if (l == null) return;
            int inv0 = Game.D.Inv.Count, gold0 = Game.D.Gold;
            // the game collects within 2.3 m (flat): 1.5 m is near enough, and on a ledge or in a pit beside the hero too
            // (the walk ends at once when the drop is gone: the goal becomes the hero's own spot; no goal_timeout, a drop out of reach
            // on a ledge is noted below. Round 20: 'did not reach loot within 8 s (4 m left)')
            bool got = await MoveTo(() => IsInstanceValid(l) && l.IsVisibleInTree() ? l.GlobalPosition : P.GlobalPosition, 1.8f, 8f, sprint: false, shortcut: false, label: "loot", report: false);
            await Wait(.6f);
            if (!got && IsInstanceValid(l) && l.IsVisibleInTree())
            {
                var lg = l.GlobalPosition - P.GlobalPosition;
                if (Flat(lg) > 2.3f) { Timeline($"loot: a drop {Flat(lg):0.0} m off ({lg.Y:+0.0;-0.0} m up) not reached in 8 s; left lying"); return; }
            }
            if (IsInstanceValid(l) && l.IsVisibleInTree() && Flat(l.GlobalPosition - P.GlobalPosition) < 1.8f && Game.D.Inv.Count == inv0 && Game.D.Gold == gold0)
            {
                if (Game.D.Inv.Count >= 28) { Timeline("pack full: loot left lying"); return; }
                Issue("medium", "loot_not_picked", $"standing on a drop ({l.Name}) for 0.5 s did not pick it up", shotOk: true);
                return;
            }
        }
    }

    // ================================================================ skills
    async Task PhaseSkills()
    {
        var d = Game.D; var keepBar = (string[])d.Bar.Clone(); var keepW = d.Eq["weapon"]; var keepOff = d.Eq.GetValueOrDefault("shield");
        var spot = OpenGround(0, 9, 90f); await MoveTo(spot, 4f, 50f, label: "a practice field");
        var ids = d.Skills.Keys.Where(id => Skills.Get(id) is { } k && k.Kind != "resurrect").OrderBy(_ => Rng.Next()).ToList();
        var noEffect = new List<string>(); int done = 0, chans = 0;
        Enemy? dummy = null;
        try
        {
            for (int at = 0; at < ids.Count && Left > 25; at += 6)
            {
                var chunk = ids.Skip(at).Take(6).ToList();
                for (int i = 0; i < 6; i++) d.Bar[i] = i < chunk.Count ? chunk[i] : "";
                Game.Notify(); await Wait(.3f);
                for (int i = 0; i < chunk.Count && Left > 20; i++)
                {
                    string id = chunk[i]; var def = Skills.Get(id)!;
                    // hold what the skill asks for, as a player would: a bow for "bow", a weapon in each hand for "dual", a caster weapon
                    // (staff, wand, lute: data/weapons.json "caster") for spells (the caster rule, Proficiency.SpellBlock)
                    SkillLoadout(def, keepW, keepOff);
                    if (!P.WeaponTagOk(def, out var whyNot)) { Timeline($"skill {id}: skipped, the game says '{whyNot}' (an intended rule, not a bug)"); continue; }
                    if (dummy == null || !IsInstanceValid(dummy) || dummy.Dead) { dummy = SpawnFoe("brute", d.Level + 5, 6f); await Wait(.4f); }
                    dummy.Stun(20f);
                    for (int k = 0; k < 15; k++) { TurnToward(dummy.GlobalPosition, .4f); await Wait(.02f); }
                    Targeting.Set(dummy);
                    // enough mana for this skill (a held cast also drains while held), as a player tops up before a big spell (round 15:
                    // a 120-mana enchant pressed with under 120: the game's refusal was right, the bot's 30% rule was not)
                    var cost0 = Skills.Compute(id); float needMp = Mathf.Max(d.MaxMp() * .3f, cost0.Mp * (1f + SpellChannel.Drain * 2.5f) + 2f);
                    if (P.Mp < needMp) { await TapA(Inputs.PotMp); if (P.Mp < needMp) P.Mp = d.MaxMp(); }
                    // a player waits for the cooldown before pressing (a skill granted with one running)
                    if (P.CdOf(id) > Mathf.Min(8f, Left - 18f)) { Timeline($"skill {id}: cooldown {P.CdOf(id):0} s, skipped for time"); continue; }
                    await Until(() => P.CdOf(id) <= 0, 8f);
                    await Until(() => !P.Busy, 3f);   // the last cast finished, as a player waits for it
                    float mp0 = P.Mp, st0 = P.St, hp0 = dummy.Hp, php = P.Hp;
                    bool chan = SpellChannel.Can(def) && Rng.NextDouble() < .6;
                    if (chan)
                    {
                        Hold("spell" + (i + 1), true);
                        bool on = await Until(() => P.SpellChanneling, 1.2f, .05f);
                        await Wait(.9f); if (on) await Shot("channel_" + id);
                        await Wait(.8f + (float)Rng.NextDouble());
                        Hold("spell" + (i + 1), false); chans++;
                        if (!on) Issue("medium", "channel_failed", $"holding {id} ({def.Kind}) did not start a channel (busy {P.Busy}, cooldown {P.CdOf(id):0.0} s, mp at the press {mp0:0.0} of cost {cost0.Mp:0.0}, mp now {P.Mp:0}, last note '{Ui.LastNote}')", shotOk: true);
                    }
                    else await TapA("spell" + (i + 1));
                    SkillCasts++; NoteCast(id);
                    var c = Skills.Compute(id);
                    await Wait(Mathf.Min(Mathf.Clamp(c.Cast + def.Delay, .2f, 3f) + .7f + (def.Kind is "mark" or "vortex" ? Mathf.Min(def.Dur, 6f) : 0f), Mathf.Max(1f, Left - 6f)));
                    bool did = P.Mp < mp0 - .5f || P.St < st0 - .5f || P.CdOf(id) > 0 || (IsInstanceValid(dummy) && dummy.Hp < hp0) || !IsInstanceValid(dummy) || P.Hp > php + 1 || P.Buffs.Count > 0;
                    if (!did) { noEffect.Add(id); Issue("medium", "skill_no_effect", $"skill {id} ({def.Kind}) pressed from the hotbar: no mana or stamina spent, no cooldown, no damage", shotOk: true); }
                    done++;
                    if (done % 5 == 0) await Shot("skill_" + id);
                }
            }
        }
        finally
        {
            d.Bar = keepBar; d.Eq["weapon"] = keepW; d.Eq["shield"] = keepOff; Game.Notify(); Targeting.Clear();
            if (dummy != null && IsInstanceValid(dummy)) dummy.QueueFree();
            foreach (var n in GetTree().GetNodesInGroup("projectiles")) n.QueueFree();
        }
        Did($"{done} skills cast ({chans} channelled), {noEffect.Count} without effect");
    }

    /// <summary>The skills phase's weapons for one skill: a bow for "bow" skills; for "dual" skills a one-handed weapon in each hand (a wand
    /// in the off hand when the skill is a spell that still needs a caster); a staff for other spells unless the hero may already cast
    /// them; else the hero's own weapon and off hand.</summary>
    void SkillLoadout(SkillDef def, Item? keepW, Item? keepOff)
    {
        var d = Game.D; int dmg = keepW?.Dmg ?? 20;
        Item Make(string wt, bool two = false)
        {
            string key = wt + (two ? "2" : "");
            if (!_loadoutItems.TryGetValue(key, out var it)) _loadoutItems[key] = it = new Item { Name = "Autoplay " + Weapons.Get(wt).Name.ToLowerInvariant(), Slot = "weapon", Wt = wt, Dmg = dmg, Two = two };
            return it;
        }
        Item? main = keepW, off = keepOff;
        bool spell = Proficiency.IsSpell(def) && !def.AnyWeapon;
        if (def.Tags.Contains("bow")) { if (keepW?.Wt is not ("bow" or "crossbow")) { main = Make("bow", true); off = null; } }
        else if (def.Tags.Contains("dual")) { main = Make("sword"); off = spell ? Make("wand") : (_loadoutItems.TryGetValue("sword_off", out var so) ? so : _loadoutItems["sword_off"] = new Item { Name = "Autoplay off-hand sword", Slot = "weapon", Wt = "sword", Dmg = dmg }); }
        else if (spell)
        {   // the hero's own weapon when it already lets the spell through (a caster, Magica Attunement, an Unbound Casting rune), else a staff
            bool ownCaster = (keepW?.Wt is { } w && Weapons.Get(w).Caster) || (keepOff?.Wt is { } o && Weapons.Get(o).Caster);
            bool freeCast = d.Eq.GetValueOrDefault("weapon") == keepW && d.Eq.GetValueOrDefault("shield") == keepOff && Proficiency.SpellBlock(def) == null;
            if (!ownCaster && !freeCast) { main = Make("staff", true); off = null; }
        }
        if (d.Eq.GetValueOrDefault("weapon") == main && d.Eq.GetValueOrDefault("shield") == off) return;
        d.Eq["weapon"] = main; d.Eq["shield"] = off; Game.Notify();
    }
    readonly Dictionary<string, Item> _loadoutItems = new();

    // ================================================================ build: dig, place, chop
    async Task PhaseBuild()
    {
        var d = Game.D;
        var spot = OpenGround(0, 9, 110f); await MoveTo(spot, 4f, 50f, label: "open ground to dig");
        await TapA(Inputs.BuildMode); await Wait(.4f);
        if (!Player.BuildMode) { Issue("high", "build_mode_failed", "the build key did not turn on build mode"); return; }
        await Shot("build_mode");
        int Mats() => d.Mats.Values.Sum();
        int Solid() { var c = P.GlobalPosition; int n = 0; for (int dx = -3; dx <= 3; dx++) for (int dy = -2; dy <= 2; dy++) for (int dz = -3; dz <= 3; dz++) { byte b = BlockWorld.At(c + new Vector3(dx, dy, dz)); if (b != 0 && b != 255) n++; } return n; }
        // dig with every pickaxe tier: aim down in front, hold attack until a block comes loose
        var picks = BuilderBox.BoxTools.Where(i => i.Tool == "pickaxe").OrderBy(i => i.Tier).ToList();   // (2026-12-06: tools live in the Builder's Box)
        var times = new List<(int tier, float secs)>();
        foreach (var pk in picks)
        {
            if (Left < 40) break;
            int slot = P.BarAddTool(BuilderBox.ToolKey(pk)); if (slot == 0) slot = P.BarAssign(BuilderBox.ToolKey(pk), 8);
            if (slot is >= 1 and <= 9) { await Key(Godot.Key.Key1 + (slot - 1)); await Wait(.3f); }
            // aim at fresh ground within reach: each tier dug the same spot deeper, and by the seventh the crosshair looked down a 6-block
            // pit whose floor was out of reach (round 9, shot 0065: an Adamant Pickaxe "dug nothing"). Turn until the build target is a
            // block near the hero's feet level; none after a few turns: a few steps aside and look again.
            bool aimed = false;
            for (int k = 0; k < 8 && !aimed; k++)
            {
                MouseLook(k == 0 ? 0 : 500 + Rng.Next(0, 300), 0); SetPitch(-1.05f); await Wait(.25f);
                aimed = P.BlockTarget is { } bt && bt.b.Y >= Blocks.Cell(P.GlobalPosition.Y) - 2 && BlockWorld.I?.Area?.Get(bt.b.X, bt.b.Y, bt.b.Z) is byte bid && bid != 0 && bid != 255;
                if (!aimed && k == 3) { Hold(Inputs.Forward, true); await Wait(.8f); Hold(Inputs.Forward, false); }
            }
            if (!aimed) { Timeline($"dig with {pk.Name}: no ground block within reach in front after 8 turns; skipped"); continue; }
            int m0 = Mats(), s0 = Solid(); float t = 0; Hold(Inputs.Attack, true);
            while (t < 9f && Mats() <= m0 && Solid() >= s0) { await Wait(.1f); t += .1f; }
            Hold(Inputs.Attack, false);
            if (Mats() > m0 || Solid() < s0) times.Add((pk.Tier, t)); else Issue("medium", "dig_failed", $"holding attack 9 s with a {pk.Name} aimed at the ground dug nothing out", shotOk: true);
            await Wait(.3f);
        }
        if (times.Count > 0) { Did("dug with " + string.Join(", ", times.Select(x => $"tier {x.tier} {x.secs:0.0} s"))); await Shot("dug"); }
        for (int i = 1; i < times.Count; i++) if (times[i].secs > times[0].secs * 1.6f + .4f) Issue("low", "tool_tier_slower", $"pickaxe tier {times[i].tier} dug slower ({times[i].secs:0.0} s) than tier {times[0].tier} ({times[0].secs:0.0} s)");
        // place: a block slot, aim at the ground ahead, heavy places
        var bar = d.BuildBar ?? new List<string>(); int bs = -1;
        for (int i = 0; i < Math.Min(9, bar.Count); i++) { string k = bar[i]; if (k != "" && !k.StartsWith("tool:") && !k.StartsWith("bp:") && !k.StartsWith("pl:") && k != BuilderBox.RodKey) { bs = i; break; } }
        if (bs < 0) Issue("low", "no_block_slot", "no block on the build hotbar to place (after digging and the grant)");
        else
        {
            await Key(Godot.Key.Key1 + bs); await Wait(.3f);
            int placed = 0;
            for (int k = 0; k < 6; k++)
            {
                int m0 = Mats(), s0 = Solid(); SetPitch(-.8f); MouseLook(k * 120f, 0); await Wait(.25f);
                await TapA(Inputs.Heavy); await Wait(.35f);
                if (Mats() < m0 || Solid() > s0) placed++;
            }
            Did($"placed {placed} of 6 blocks ({P.BlockSelected})"); await Shot("placed");
            if (placed == 0) Issue("medium", "place_failed", $"six heavy presses with {P.BlockSelected} chosen placed nothing", shotOk: true);
        }
        SetPitch(-.25f);
        // chop: the nearest standing tree with each axe tier (a new tree each time)
        var axes = BuilderBox.BoxTools.Where(i => i.Tool == "axe").OrderBy(i => i.Tier).Where((_, i) => i % 2 == 0).ToList();
        int felled = 0;
        foreach (var ax in axes)
        {
            if (Left < 25) break;
            var me = P.GlobalPosition;
            var tree = TreeChop.ById.Values.Where(x => !x.Down && x.Valid && x.Base.DistanceTo(me) < 160f && Lands.WaterAt(x.Base.X, x.Base.Z) < x.Base.Y).OrderBy(x => x.Base.DistanceSquaredTo(me)).FirstOrDefault();
            if (tree == null) { Timeline("no standing tree within 160 m"); break; }
            int slot = P.BarAddTool(BuilderBox.ToolKey(ax)); if (slot == 0) slot = P.BarAssign(BuilderBox.ToolKey(ax), 7);
            await MoveTo(() => tree.Base, 1.9f, 30f, label: "a tree");
            // a fight on the walk left build mode (Fight.LeaveBuildMode): back into it for the axe slot
            if (!Player.BuildMode) { await TapA(Inputs.BuildMode); await Wait(.3f); Timeline($"chop: build mode back on after a fight on the way (now {(Player.BuildMode ? "on" : "still off")})"); }
            if (slot is >= 1 and <= 9) { await Key(Godot.Key.Key1 + (slot - 1)); await Wait(.3f); }
            for (int k = 0; k < 10; k++) { TurnToward(tree.Base, .5f); await Wait(.03f); }
            // aim until the game's own tree pick (P.TreeTarget, the crosshair ray) is this tree: a few heights, then a step closer
            async Task<bool> Aim()
            {
                float[] hs = { 1.1f, .7f, 1.5f, .4f };
                for (int k = 0; k < 8; k++)
                {
                    if (tree.Down) return true;
                    LookAtPoint(tree.Base + Vector3.Up * hs[k % hs.Length]); await Wait(.12f);
                    if (P.TreeTarget == tree) return true;
                    if (k == 3) await StepToward(tree.Base, .3f, false);
                }
                return P.TreeTarget == tree;
            }
            if (!await Aim()) Timeline($"chop: the crosshair did not pick the tree (picked {(P.TreeTarget == null ? "nothing" : "another tree")}) at {Flat(tree.Base - P.GlobalPosition):0.0} m");
            float t = 0; Hold(Inputs.Attack, true);
            while (t < 14f && !tree.Down)
            {
                await Wait(.1f); t += .1f;
                if (P.TreeTarget != tree && !tree.Down) { Hold(Inputs.Attack, false); await Aim(); t += .5f; Hold(Inputs.Attack, true); }   // re-aim while the pick is off this tree
            }
            Hold(Inputs.Attack, false);
            if (tree.Down) { felled++; Timeline($"felled a tree with a {ax.Name} in {t:0.0} s"); await Wait(1.5f); await Shot("tree_felled"); }
            else Issue("medium", "chop_failed", $"14 s of chopping with a {ax.Name} at a tree {Flat(tree.Base - P.GlobalPosition):0.0} m away did not fell it (hp share {TreeChop.HpShare(tree):0.00})", shotOk: true);
        }
        Did($"felled {felled} of {axes.Count} trees");
        SetPitch(-.25f);
        // only if it is on: a fight on the way to a tree turns it off (Fight.LeaveBuildMode), and the key here then turned it back on
        // and read as 'stuck' (round 23)
        if (Player.BuildMode) { await TapA(Inputs.BuildMode); await Wait(.3f); }
        if (Player.BuildMode) { Issue("medium", "build_mode_stuck", "the build key did not turn build mode off"); Player.BuildMode = false; }
    }
}
