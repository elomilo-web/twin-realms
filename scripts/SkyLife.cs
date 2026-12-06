using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Wandering fliers round our own hero (2026-12-06; data/flyers.json): cave bats when the hero is under the land, crag harpies over high
/// ground, will-o'-wisps in forests and swamps at night, and now and then a sky drake (high level, good drops) that loops wide at altitude
/// and swoops at the hero. They are local ambushers (Enemy.Ambusher: never networked, each player sees their own), flown by EnemyFlyer.cs,
/// and they melt away once far from the hero. Also ticks the underground goblin traders (GoblinTrader.cs).
/// Checks run every "tick" seconds; nothing is allocated per frame. Dev: "/sky" lists them, "/sky drake|harpy|bats|wisp" calls one.
/// </summary>
public partial class SkyLife : Node
{
    sealed class Kind
    {
        public string Key = ""; public string[] Types = Array.Empty<string>(); public int Max = 2, GLo = 1, GHi = 1, LevelAdd; public float EveryLo = 20, EveryHi = 40, Chance = .5f;
        public float AltLo = 10, AltHi = 20, RLo = 10, RHi = 20, SwoopLo = 20, SwoopHi = 30, Despawn = 120, DistLo = 10, DistHi = 20, MinH = -999, MinDepth = 5, MinLevel;
        public bool Night; public string[] Biomes = Array.Empty<string>(); public float Next; public readonly List<Enemy> Live = new();
    }
    static readonly List<Kind> _kinds = new();
    static float _tick = 2f; static bool _loaded;
    static SkyLife? _i;
    float _t;
    /// <summary>The hero is under the land (blocks overhead and some metres below the ground): set every check.</summary>
    public static bool HeroUnder { get; private set; }
    public static float HeroDepth { get; private set; }

    public static void Build(Node3D over)
    {
        Load(); GoblinTrader.Register(); Register(); SpawnRules.Register();
        if (Net.Dedicated || _i != null && IsInstanceValid(_i)) return;
        _i = new SkyLife { Name = "SkyLife" }; (over.GetParent() ?? over).AddChild(_i);
    }

    static void Load()
    {
        if (_loaded) return; _loaded = true; _kinds.Clear();
        if (!Godot.FileAccess.FileExists("res://data/flyers.json")) return;
        using var doc = JsonUtil.Load("res://data/flyers.json"); var r = doc.RootElement;
        _tick = Mathf.Max(.25f, JsonUtil.F(r, "tick", _tick));
        if (!r.TryGetProperty("kinds", out var ks) || ks.ValueKind != JsonValueKind.Object) return;
        static (float, float) P(JsonElement e, string k, float lo, float hi) => e.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() >= 2 ? (a[0].GetSingle(), Math.Max(a[0].GetSingle(), a[1].GetSingle())) : e.TryGetProperty(k, out var n) && n.ValueKind == JsonValueKind.Number ? (n.GetSingle(), n.GetSingle()) : (lo, hi);
        static string[] S(JsonElement e, string k) { var l = new List<string>(); if (e.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array) foreach (var x in a.EnumerateArray()) l.Add(x.GetString() ?? ""); return l.ToArray(); }
        foreach (var p in ks.EnumerateObject())
        {
            if (p.Name.StartsWith("_") || p.Value.ValueKind != JsonValueKind.Object) continue; var e = p.Value;
            var k = new Kind { Key = p.Name, Types = S(e, "types"), Max = (int)JsonUtil.F(e, "max", 2), Chance = JsonUtil.F(e, "chance", .5f), LevelAdd = (int)JsonUtil.F(e, "levelAdd", 0), Despawn = JsonUtil.F(e, "despawn", 120),
                MinH = JsonUtil.F(e, "minHeight", -999), MinDepth = JsonUtil.F(e, "minDepth", 5), MinLevel = JsonUtil.F(e, "minHeroLevel", 0), Night = e.TryGetProperty("night", out var nt) && nt.ValueKind == JsonValueKind.True, Biomes = S(e, "biomes") };
            (k.EveryLo, k.EveryHi) = P(e, "every", 20, 40); (k.AltLo, k.AltHi) = P(e, "alt", 10, 20); (k.RLo, k.RHi) = P(e, "radius", 10, 20);
            (k.SwoopLo, k.SwoopHi) = P(e, "swoopEvery", 20, 30); (k.DistLo, k.DistHi) = P(e, "spawnDist", 10, 20);
            var (g0, g1) = P(e, "group", 1, 1); k.GLo = (int)g0; k.GHi = (int)g1;
            k.Types = Array.FindAll(k.Types, EnemyDb.Has); if (k.Types.Length == 0) continue;
            k.Next = k.EveryLo * .5f;
            _kinds.Add(k);
        }
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta; _t -= dt; GoblinTrader.Tick(dt);
        if (_t > 0) return; float step = _tick - _t; _t = _tick;
        var p = Player.Instance; var w = World.I;
        if (p == null || w == null || !IsInstanceValid(w) || Dungeon.Active || p.Dead) { HeroUnder = false; Enemy.HeroUnder = false; return; }
        var at = p.GlobalPosition;
        // under the land: some metres below the smooth ground and a solid block somewhere overhead
        HeroDepth = World.GroundAt(at.X, at.Z) - at.Y; bool roof = false;
        if (HeroDepth > 2f) for (int i = 2; i < 40 && !roof; i++) { byte id = BlockWorld.At(at + Vector3.Up * (i * Blocks.Size)); roof = id != 0 && id != 255 && Blocks.Def(id).Solid; }
        HeroUnder = roof && HeroDepth > 3f; Enemy.HeroUnder = HeroUnder;
        GoblinTrader.Check(step, at);
        float hour = World.TimeOfDay * 24f; bool night = hour < 5.5f || hour > 19.5f;
        foreach (var k in _kinds)
        {
            // forget the dead and the far
            for (int i = k.Live.Count - 1; i >= 0; i--)
            {
                var e = k.Live[i];
                if (!IsInstanceValid(e)) { k.Live.RemoveAt(i); continue; }
                if (e.Dead) { k.Live.RemoveAt(i); k.Next = Mathf.Max(k.Next, k.Key == "cave" ? SpawnRules.CaveKillCd : k.EveryLo); continue; }   // a kill: no instant refill (data/spawning.json)
                float d = e.GlobalPosition.DistanceTo(at);
                bool gone = d > k.Despawn || (k.Key == "cave" && !HeroUnder && d > 24f) || (k.Night && !night && !e.Hunting);
                if (gone && (!e.Hunting || d > k.Despawn * 1.5f)) { Fx.Dust(e.GlobalPosition, .6f); e.QueueFree(); k.Live.RemoveAt(i); }
            }
            k.Next -= step; if (k.Next > 0) continue;
            k.Next = k.EveryLo + GD.Randf() * (k.EveryHi - k.EveryLo);
            if (k.Live.Count >= k.Max || GD.Randf() > k.Chance * SpawnRules.Rate(true) || !Fits(k, at, night)) continue;   // fewer by day
            if (k.Key == "cave" && SpawnRules.CaveRoom(at) <= 0) continue;   // this area had its share of bats lately
            Spawn(k, at, w);
        }
    }

    static bool Fits(Kind k, Vector3 at, bool night)
    {
        if (k.Night && !night) return false;
        if (Game.D.Level < k.MinLevel) return false;
        if (k.Key == "cave") return HeroUnder && HeroDepth >= k.MinDepth;
        if (HeroUnder) return false;
        if (World.GroundAt(at.X, at.Z) < k.MinH) return false;
        if (k.Biomes.Length > 0 && Array.IndexOf(k.Biomes, Wildlife.BiomeAt(at.X, at.Z)) < 0) return false;
        return true;
    }

    static int Spawn(Kind k, Vector3 at, World w)
    {
        int n = k.GLo + (int)(GD.Randi() % (uint)Math.Max(1, k.GHi - k.GLo + 1)), made = 0;
        string type = k.Types[(int)(GD.Randi() % (uint)k.Types.Length)];
        float a0 = GD.Randf() * Mathf.Tau;
        for (int i = 0; i < n && k.Live.Count < k.Max; i++)
        {
            Vector3 pos; Vector3 centre;
            float alt = k.AltLo + GD.Randf() * (k.AltHi - k.AltLo), rad = k.RLo + GD.Randf() * (k.RHi - k.RLo);
            if (k.Key == "cave")
            {
                if (!CaveSpot(at, Mathf.Max(k.DistLo, SpawnRules.CaveDistLo), Mathf.Max(k.DistHi, SpawnRules.CaveDistHi), out pos)) continue; centre = pos;
                if (SpawnRules.CaveRoom(at) <= 0) break; SpawnRules.CaveSpawned(at);
            }
            else
            {
                // out of the camera's view and at least minDist away when a direction allows it (data/spawning.json)
                float lo = Mathf.Max(k.DistLo, SpawnRules.MinDist), hi = Mathf.Max(k.DistHi, lo), a = a0 + i * .7f, d = lo + GD.Randf() * (hi - lo);
                var off = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)); pos = at + off * d; pos.Y = World.GroundAt(pos.X, pos.Z) + alt;
                for (int t = 0; t < 8 && SpawnRules.InView(pos); t++) { a += Mathf.Tau / 8f; off = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)); pos = at + off * d; pos.Y = World.GroundAt(pos.X, pos.Z) + alt; }
                centre = at + off * (rad * .4f);
            }
            var e = new Enemy { Type = type, Level = Math.Max(1, Game.LevelAt(pos.X, pos.Z, 0) + k.LevelAdd), Ambusher = true, NoLeash = true, AnyRealm = true, RespawnTime = 0,
                SkyMode = k.Key == "cave" ? "cave" : "sky", SkyAlt = alt, SkyRadius = rad, SkySwoopEvery = k.SwoopLo + GD.Randf() * (k.SwoopHi - k.SwoopLo), SkyCentre = centre, Position = pos };
            w.Over.AddChild(e); k.Live.Add(e); made++;
        }
        if (made > 0 && k.Key == "drake") { Ui.Note("A great shadow sweeps over the land... a sky drake circles above", new Color(1f, .75f, .5f)); Sfx.Play("roar", .6f, .7f); }
        return made;
    }

    /// <summary>A free spot in the cave round the hero: two air blocks over each other, lo..hi metres away (a handful of tries).</summary>
    static bool CaveSpot(Vector3 at, float lo, float hi, out Vector3 pos)
    {
        // out of sight: blocks between the hero's eyes and the spot (never in front of a hero mining a tunnel), and no hero within minDist
        var eye = at + Vector3.Up * 1.6f;
        for (int t = 0; t < 24; t++)
        {
            float a = GD.Randf() * Mathf.Tau, d = lo + GD.Randf() * (hi - lo);
            var p = at + new Vector3(Mathf.Cos(a) * d, (GD.Randf() - .5f) * 6f, Mathf.Sin(a) * d);
            if (BlockWorld.At(p) == 0 && BlockWorld.At(p + Vector3.Up * Blocks.Size) == 0 && BlockWorld.At(p + Vector3.Down * Blocks.Size) == 0
                && !SpawnRules.HeroNear(p, SpawnRules.MinDist) && SpawnRules.BlockedLine(eye, p + Vector3.Up * .5f)) { pos = p; return true; }
        }
        pos = at; return false;
    }

    // ---------------------------------------------------------------- dev
    static bool _reg;
    static void Register()
    {
        if (_reg) return; _reg = true;
        CaveGen.RegisterOreCommand();   // /ores (CaveOres.cs)
        Commands.Register("sky", "Wandering fliers near you (SkyLife): sky; sky <kind> calls one now (cave, mountain, wisp, drake)", a =>
        {
            Load();
            if (a.Length > 0)
            {
                var k = _kinds.Find(x => x.Key == a[0]); if (k == null) return "kinds: " + string.Join(", ", _kinds.ConvertAll(x => x.Key));
                if (Player.Instance is not { } p || World.I is not { } w) return "no hero";
                int n = Spawn(k, p.GlobalPosition, w); return n > 0 ? $"{n} {k.Key} flier(s) called" : "no room for it here (caves need open air round you)";
            }
            var sb = new System.Text.StringBuilder($"under the land: {HeroUnder} (depth {HeroDepth:0.0} m)\n");
            foreach (var k in _kinds) sb.AppendLine($"  {k.Key,-9} live {k.Live.Count}/{k.Max}  next check {Mathf.Max(0, k.Next):0} s  ({string.Join(", ", k.Types)})");
            return sb.ToString().TrimEnd();
        });
    }
}
