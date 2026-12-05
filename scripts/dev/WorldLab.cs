using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// The World Lab (docs/DEVMENU.md): rebuilds parts of the running world when a world setting changes in the dev menu, without a restart.
/// Parts: "blocks" (data/blocks.json: block looks, surface, ores; the chunks around the hero are made again, the hero's placed and dug
/// blocks kept), "terrain" (data/world.json mountains / roads / flattened zones: the home island's far terrain and its collision, then the
/// trees, grass and blocks on it), "vegetation" (data/env.json trees / bushes / rocks / flowers), "flora" (data/flora.json grass and ground
/// cover), "hero" (data/avatar.json: the hero's model and the villagers nearby), "npcs" (villagers nearby), "weapons" (the hero's gear
/// again), "monsters" (enemies.json, creatures.json, look.json kaykitMonsters, avatar.json enemies: the monsters and animals nearby drawn
/// again). The sky, light, fog, water and ground look are already instant (DevTunables.Reload "look.json").
/// Safe by design: own world only (never as a client or on the dedicated server); blocks and terrain wait while the hero is in a dungeon
/// and while chunks are being made on worker threads; every step is guarded (logged, the game goes on); nothing is saved by a rebuild.
/// The special instance: launched with --worldlab (tools/run.ps1 worldlab, "World Lab.bat"): straight into the overworld at Oakhaven with
/// the last played hero (a new test hero if none), admin rights for the session, monsters calm, the dev menu docked on "Start here",
/// auto rebuild on, and the hero never saved (Game.NoSave), so the lab never touches the real save.
/// </summary>
public partial class WorldLab : Node
{
    /// <summary>True when the game was launched as the World Lab (--worldlab).</summary>
    public static bool Active { get; private set; }
    public static bool Wanted() => OS.GetCmdlineUserArgs().Contains("--worldlab");
    public static WorldLab? I;
    /// <summary>Rebuild the affected part by itself after a change (the dev menu's "Auto rebuild").</summary>
    public static bool AutoRebuild = true;
    /// <summary>What the lab is doing ("rebuilding blocks ..."), for the dev menu's status line.</summary>
    public static string Status { get; private set; } = "";
    /// <summary>Every part a caller may <see cref="Request"/>.</summary>
    public static readonly string[] Parts = { "blocks", "terrain", "vegetation", "flora", "hero", "npcs", "weapons", "monsters", "props" };

    static readonly HashSet<string> _pending = new();
    static float _wait = -1f;
    float _busyFor, _snapT = -1f, _openT = .5f; bool _opened;

    // ---------------------------------------------------------------- the special instance
    /// <summary>Main._Ready: the hero for the lab (before the world is built). Never writes the save file.</summary>
    public static void Boot()
    {
        Active = true; Game.NoSave = true; Admin.IsAdmin = true; Enemy.Calm = true; AutoRebuild = true;
        try { Game.Slot = Game.File().Last; } catch { Game.Slot = 0; }
        if (!Game.HasSave() || !Game.Load()) Game.NewGame("warrior", "Lab Hero");
        Game.D.PosX = 0; Game.D.PosZ = 9;   // Oakhaven, where a new hero starts
        GD.Print($"[LAB] World Lab: hero '{Game.D.Name}' (slot {Game.Slot + 1}), saving off, admin on, monsters calm");
    }

    /// <summary>The node that runs the rebuilds (made on first use in an ordinary game; Main adds it in the lab).</summary>
    public static WorldLab? Ensure()
    {
        if (I != null && IsInstanceValid(I)) return I;
        if (Game.Root == null || !IsInstanceValid(Game.Root)) return null;
        var n = new WorldLab { Name = "WorldLab" }; Game.Root.AddChild(n); return n;
    }
    public override void _Ready() { I = this; ProcessMode = ProcessModeEnum.Always; }
    public override void _ExitTree() { if (I == this) I = null; }

    // ---------------------------------------------------------------- what may be rebuilt
    /// <summary>Why the world cannot be rebuilt right now ("" = it can).</summary>
    public static string Blocked()
    {
        if (Net.Dedicated) return "not on the server";
        if (Net.IsClient) return "only in your own world";
        if (World.I == null || !IsInstanceValid(World.I) || !Ui.InGame || Player.Instance == null) return "no world loaded";
        return "";
    }
    public static bool Allowed => !Net.Dedicated && !Net.IsClient;

    /// <summary>
    /// Which world part a data file value rebuilds: a part name, "restart" (only after a restart), or null (no opinion: the dev menu's own
    /// rule, instant or restart). path = dotted path inside the file.
    /// </summary>
    public static string? PartOf(string file, string path)
    {
        var parts = path.Split('.'); string sec = parts[0], sub = parts.Length > 1 ? parts[1] : "";
        switch (file.ToLowerInvariant())
        {
            case "blocks.json": return sec == "world" && sub is "size" or "chunk" or "minY" or "maxY" ? "restart" : "blocks";   // the block grid: structures and saved changes depend on it
            case "world.json": return sec is "mountains" or "roads" or "zones" ? "terrain" : "restart";   // places (pois) carry buildings: restart
            case "env.json": return sec is "trees" or "bushes" or "rocks" or "flowers" ? "vegetation" : "restart";
            case "flora.json": return "flora";
            case "avatar.json":
                if (sec == "enemies" || (sec == "kaykit" && sub == "enemies")) return "monsters";
                if (sec == "npcs" || (sec == "kaykit" && sub == "npcs")) return "npcs";
                return "hero";
            case "look.json": return sec == "kaykitMonsters" ? "monsters" : null;
            case "enemies.json": case "creatures.json": return "monsters";
        }
        return null;
    }
    /// <summary>A part in plain words.</summary>
    public static string PartName(string part) => part switch
    {
        "blocks" => "blocks", "terrain" => "terrain", "vegetation" => "trees and rocks", "flora" => "grass", "hero" => "hero and villagers",
        "npcs" => "villagers", "weapons" => "hero gear", "monsters" => "monsters and animals", "props" => "props", _ => part,
    };

    // ---------------------------------------------------------------- requests
    /// <summary>Rebuild a part about 0.4 s after the last request (a dragged slider asks many times; the rebuild runs once it stops).</summary>
    public static void Request(string part)
    {
        if (string.IsNullOrEmpty(part)) return;
        if (!Allowed) { SetStatus("world rebuilds work only in your own world"); return; }
        Ensure(); _pending.Add(part); _wait = .4f;
        SetStatus("waiting to rebuild " + string.Join(", ", _pending.Select(PartName)) + " ...");
    }
    /// <summary>Rebuild at once (no wait): the given parts, or every part.</summary>
    public static void RebuildNow(IEnumerable<string>? parts = null)
    {
        if (!Allowed) { SetStatus("world rebuilds work only in your own world"); return; }
        Ensure(); foreach (var p in parts ?? new[] { "terrain", "vegetation", "flora", "blocks", "hero", "monsters" }) _pending.Add(p);
        _wait = 0f;
    }
    static void SetStatus(string s) { Status = s; if (s != "") GD.Print("[LAB] " + s); }

    /// <summary>Monsters calm: nothing notices or chases anyone; the ones hunting now walk home.</summary>
    public static bool Calm
    {
        get => Enemy.Calm;
        set
        {
            Enemy.Calm = value; if (!value) return;
            if (Engine.GetMainLoop() is SceneTree st) foreach (var n in st.GetNodesInGroup("enemies")) if (n is Enemy e && IsInstanceValid(e)) e.Pacify();
        }
    }

    // ---------------------------------------------------------------- per frame
    public override void _Process(double delta)
    {
        float dt = (float)delta;
        if (Active && !_opened) OpenMenu(dt);
        if (_snapT >= 0) SnapTick(dt);
        if (_pending.Count == 0) return;
        if (_wait > 0) { _wait -= dt; return; }
        string why = Blocked();
        if (why != "") { if (why != "no world loaded") { SetStatus("not rebuilt: " + why); _pending.Clear(); } return; }
        Run(dt);
    }

    /// <summary>The lab: the dev menu docked on "Start here" once the world is up and the loading screen gone.</summary>
    void OpenMenu(float dt)
    {
        if (!Ui.InGame || LoadScreen.Busy || Player.Instance == null) return;
        _openT -= dt; if (_openT > 0) return;
        _opened = true; DevMenu.OpenLab();
    }

    void Run(float dt)
    {
        // terrain moves the ground under everything: trees, grass and blocks follow
        if (_pending.Contains("terrain")) { _pending.Add("vegetation"); _pending.Add("blocks"); _pending.Add("floraReset"); }
        var bw = BlockWorld.I; bool dungeon = Dungeon.Active || (bw != null && bw.InDungeonArea);
        var done = new List<string>(); var waiting = new List<string>();
        bool ground = _pending.Contains("terrain") || _pending.Contains("blocks");
        // never while a worker thread is making or meshing a chunk (it reads the block table being replaced)
        if (ground && !dungeon && bw != null && bw.Busy) { _busyFor += dt; if (_busyFor > 1f) SetStatus("rebuilding: waiting for the blocks being made ..."); return; }
        _busyFor = 0;
        foreach (var part in new[] { "terrain", "vegetation", "flora", "floraReset", "blocks", "hero", "npcs", "weapons", "monsters", "props" }.Concat(_pending.ToList()).Distinct().ToList())
        {
            if (!_pending.Contains(part)) continue;
            bool overworldPart = part is "terrain" or "vegetation" or "flora" or "floraReset" or "blocks";
            if (overworldPart && dungeon) { waiting.Add(part); continue; }   // kept until the hero is back outside
            _pending.Remove(part);
            if (part == "floraReset") { try { FloraField.I?.Reset(); } catch (Exception e) { Fail(part, e); } continue; }
            SetStatus("rebuilding " + PartName(part) + " ...");
            try { string r = Do(part); if (r != "") done.Add(r); }
            catch (Exception e) { Fail(part, e); }
        }
        if (waiting.Count > 0) SetStatus("waiting: " + string.Join(", ", waiting.Select(PartName)) + " rebuild once you leave the dungeon" + (done.Count > 0 ? "; done: " + string.Join(", ", done) : ""));
        else if (done.Count > 0) SetStatus("rebuilt " + string.Join(", ", done));
    }
    static void Fail(string part, Exception e) { GD.PushError($"[LAB] rebuilding {part} failed: {e}"); SetStatus($"rebuilding {PartName(part)} failed: {e.Message} (see the log; a restart applies it)"); }

    string Do(string part)
    {
        var w = World.I!; var p = Player.Instance;
        switch (part)
        {
            case "terrain": w.RebuildTerrain(); _snapT = 8f; return "terrain";
            case "vegetation": w.RebuildVegetation(); return "trees and rocks";
            case "flora": w.RebuildFlora(); return "grass";
            case "blocks":
                if (BlockWorld.I is not { } bw) return "";
                if (!bw.RebuildAll()) return "";
                _snapT = 8f; return "blocks";
            case "hero":
            {
                Avatar.ResetCfg(); int n = 0;
                if (p != null && IsInstanceValid(p) && p.RebuildAvatar()) n++;
                int v = Villagers(60f);
                return n > 0 ? $"hero" + (v > 0 ? $" and {v} villager(s)" : "") : v > 0 ? $"{v} villager(s)" : "";
            }
            case "npcs": { Avatar.ResetCfg(); int v = Villagers(80f); return v > 0 ? $"{v} villager(s)" : "no villagers nearby"; }
            case "weapons": Avatar.ResetCfg(); return p != null && IsInstanceValid(p) && p.RebuildAvatar() ? "hero gear" : "";
            case "monsters":
            {
                EnemyDb.Reset(); KayKitLook.Reset(); CreatureModel.Reset(); Avatar.ResetCfg();
                int n = 0; var at = p?.GlobalPosition ?? Vector3.Zero;
                foreach (var node in GetTree().GetNodesInGroup("enemies"))
                {
                    if (node is not Enemy e || !IsInstanceValid(e) || e.Dead || e.Puppet) continue;
                    if (p != null && e.GlobalPosition.DistanceTo(at) > 120f) continue;
                    try { if (e.RemakeBody()) n++; } catch (Exception ex) { GD.PushError($"[LAB] monster {e.Type}: {ex.Message}"); }
                }
                return $"{n} monster(s) and animal(s) nearby (others on their next spawn)";
            }
            case "props": SetStatus("props and buildings apply after a restart"); return "";
        }
        return "";
    }
    int Villagers(float range)
    {
        var p = Player.Instance; int n = 0;
        foreach (var node in GetTree().GetNodesInGroup("npcs"))
        {
            if (node is not Npc npc || !IsInstanceValid(npc) || !npc.IsInsideTree()) continue;
            if (p != null && npc.GlobalPosition.DistanceTo(p.GlobalPosition) > range) continue;
            try { if (npc.RebuildAvatar()) n++; } catch (Exception e) { GD.PushError($"[LAB] villager {npc.Name}: {e.Message}"); }
        }
        return n;
    }

    /// <summary>After the ground changed: once the blocks under the hero are made (or after a while), the hero stands on the new surface.</summary>
    void SnapTick(float dt)
    {
        _snapT -= dt;
        var p = Player.Instance; if (p == null || !IsInstanceValid(p) || p.Dead) { _snapT = -1; return; }
        bool ready = BlockWorld.I is not { } bw || Dungeon.Active || bw.ReadyAround(p.GlobalPosition);
        if (!ready && _snapT > 0) return;
        _snapT = -1;
        if (p.Flying || Admin.Noclip || Dungeon.Active) return;
        var pos = p.GlobalPosition; var g = World.OnGround(pos.X, pos.Z, .6f);
        if (pos.Y < g.Y - .65f) { p.Teleport(g); SetStatus("rebuilt: the hero stands on the new ground"); }
    }
}
