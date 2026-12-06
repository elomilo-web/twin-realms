using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Shared rules every overworld spawner follows (2026-12-06, data/spawning.json): fewer spawns by day (hostile 50 %, animals 12 % fewer),
/// never a spawn or respawn within minDist of a hero nor in our camera's view when another time or place will do, a shortest
/// respawn per camp member, and the cave fliers' area cap and cooldown. Summons, spawner blocks, bosses' adds, arenas and dungeons
/// spawn on purpose and do not ask. Main thread only.
/// </summary>
public static class SpawnRules
{
    static bool _loaded;
    static float _dayFrom = 6, _dayTo = 19, _hostile = .5f, _passive = .88f, _minDist = 24, _viewFar = 90, _respawnMin = 60;
    static bool _avoidView = true;
    public static float CaveCell = 48, CaveWindow = 300, CaveKillCd = 75, CaveDistLo = 24, CaveDistHi = 34; public static int CaveCap = 4;

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        if (!Godot.FileAccess.FileExists("res://data/spawning.json")) return;
        using var doc = JsonUtil.Load("res://data/spawning.json"); var r = doc.RootElement;
        if (r.TryGetProperty("day", out var d) && d.ValueKind == JsonValueKind.Array && d.GetArrayLength() >= 2) { _dayFrom = d[0].GetSingle(); _dayTo = d[1].GetSingle(); }
        _hostile = Mathf.Clamp(JsonUtil.F(r, "dayHostileRate", _hostile), .01f, 1f); _passive = Mathf.Clamp(JsonUtil.F(r, "dayPassiveRate", _passive), .01f, 1f);
        _minDist = JsonUtil.F(r, "minDist", _minDist); _viewFar = JsonUtil.F(r, "viewFar", _viewFar); _respawnMin = JsonUtil.F(r, "respawnMin", _respawnMin);
        _avoidView = !(r.TryGetProperty("avoidView", out var av) && av.ValueKind == JsonValueKind.False);
        if (r.TryGetProperty("caveFliers", out var c))
        {
            CaveCell = Mathf.Max(8, JsonUtil.F(c, "areaCell", CaveCell)); CaveCap = (int)JsonUtil.F(c, "areaCap", CaveCap); CaveWindow = JsonUtil.F(c, "areaWindow", CaveWindow);
            CaveKillCd = JsonUtil.F(c, "killCooldown", CaveKillCd);
            if (c.TryGetProperty("spawnDist", out var sd) && sd.ValueKind == JsonValueKind.Array && sd.GetArrayLength() >= 2) { CaveDistLo = sd[0].GetSingle(); CaveDistHi = Mathf.Max(CaveDistLo, sd[1].GetSingle()); }
        }
    }

    public static float MinDist { get { Load(); return _minDist; } }
    /// <summary>The game's day phase (the clock's hours [day.from, day.to)).</summary>
    public static bool Day { get { Load(); float h = World.TimeOfDay * 24f; return h >= _dayFrom && h < _dayTo; } }
    /// <summary>How much of the night's spawn rate a spawner keeps now (1 at night).</summary>
    public static float Rate(bool hostile) { Load(); return Day ? (hostile ? _hostile : _passive) : 1f; }
    public static bool Hostile(EnemyDef d) => !d.Flee && !d.Neutral && !d.Livestock;

    /// <summary>A kill's respawn timer: at least respawnMin, stretched by day (1 / rate).</summary>
    public static float RespawnDelay(Enemy e, float t)
    {
        Load(); if (t <= 0 || t >= 1e8f) return t;
        return Mathf.Max(t, _respawnMin) / Rate(Hostile(e.Def));
    }

    /// <summary>A hero (ours or a friend's, overworld) within r metres of p.</summary>
    public static bool HeroNear(Vector3 p, float r)
    {
        float r2 = r * r;
        var me = Player.Instance; if (me != null && GodotObject.IsInstanceValid(me) && !me.Dead && me.GlobalPosition.DistanceSquaredTo(p) < r2) return true;
        if (Net.I == null) return false;
        foreach (var h in Net.I.Heroes.Values) if (GodotObject.IsInstanceValid(h) && h.HasPose && h.Zone == 0 && !h.Dead && h.GlobalPosition.DistanceSquaredTo(p) < r2) return true;
        return false;
    }
    /// <summary>In our camera's view: inside its frustum and nearer than viewFar (a little over the ground, where a body would show).</summary>
    public static bool InView(Vector3 p)
    {
        Load(); if (!_avoidView || Net.Dedicated) return false;
        var cam = Player.Instance?.GetViewport()?.GetCamera3D(); if (cam == null) return false;
        if (cam.GlobalPosition.DistanceSquaredTo(p) > _viewFar * _viewFar) return false;
        return cam.IsPositionInFrustum(p + Vector3.Up * .8f);
    }
    /// <summary>A spot something may (re)spawn at: no hero within minDist, not in our view.</summary>
    public static bool Clear(Vector3 p) { Load(); return !HeroNear(p, _minDist) && !InView(p); }

    /// <summary>
    /// Where a body stands at p on the block world: the solid block top with two free cells over it nearest to p's height (searched
    /// up to up metres above and down metres below: in a cave the cave floor near p, on the land the top block, not the smooth ground
    /// inside it). Unloaded blocks or none found: p unchanged. A few dozen block reads, no allocation.
    /// </summary>
    public static Vector3 Floor(Vector3 p, float up = 3f, float down = 6f)
    {
        if (BlockWorld.I == null || !GodotObject.IsInstanceValid(BlockWorld.I)) return p;
        var c = Blocks.Cell(p); int nu = (int)(up / Blocks.Size), nd = (int)(down / Blocks.Size), n = Math.Max(nu, nd);
        byte At(int y) => BlockWorld.At(Blocks.Centre(c.X, y, c.Z));
        bool Free(byte id) => id == 0 || id != 255 && !Blocks.Def(id).Solid;
        for (int k = 0; k <= n; k++)
            for (int s = 0; s < 2; s++)
            {
                if (k == 0 && s == 1) continue;
                int y = c.Y + (s == 0 ? k : -k); if (s == 0 ? k > nu : k > nd) continue;
                byte f = At(y - 1); if (f == 255) return p;
                if (f == 0 || !Blocks.Def(f).Solid || Blocks.Def(f).IsFluid) continue;
                if (Free(At(y)) && Free(At(y + 1))) return new Vector3(p.X, Blocks.W(c.X + .5f, y, c.Z + .5f).Y + .05f, p.Z);
            }
        return p;
    }

    /// <summary>Blocks between a and b (a few samples per metre): true when the line is cut by a solid block (out of sight underground).</summary>
    public static bool BlockedLine(Vector3 a, Vector3 b)
    {
        float len = a.DistanceTo(b); int n = Math.Max(2, (int)(len / (Blocks.Size * .5f)));
        for (int i = 1; i < n; i++)
        {
            byte id = BlockWorld.At(a.Lerp(b, i / (float)n));
            if (id != 0 && id != 255 && Blocks.Def(id).Solid) return true;
        }
        return false;
    }

    // the cave fliers' area budget: spawns per area cell within the window
    static readonly Dictionary<long, List<double>> _caveArea = new();
    static long Cell(Vector3 p) { Load(); int x = Mathf.FloorToInt(p.X / CaveCell), z = Mathf.FloorToInt(p.Z / CaveCell); return ((long)x << 32) ^ (uint)z; }
    public static int CaveRoom(Vector3 p)
    {
        Load(); double now = Time.GetTicksMsec() / 1000.0;
        if (!_caveArea.TryGetValue(Cell(p), out var l)) return CaveCap;
        l.RemoveAll(t => now - t > CaveWindow);
        return Math.Max(0, CaveCap - l.Count);
    }
    public static void CaveSpawned(Vector3 p)
    {
        long k = Cell(p); if (!_caveArea.TryGetValue(k, out var l)) _caveArea[k] = l = new List<double>();
        l.Add(Time.GetTicksMsec() / 1000.0);
    }

    static bool _reg;
    public static void Register()
    {
        if (_reg) return; _reg = true;
        Commands.Register("spawnrules", "Spawn rules now (data/spawning.json): day phase, rates, min distance, cave flier budget here", a =>
        {
            Load(); var p = Player.Instance;
            return $"day {Day} (hours {_dayFrom}-{_dayTo}, now {World.TimeOfDay * 24f:0.0}); rate hostile {Rate(true):0.##}, animals {Rate(false):0.##}; minDist {_minDist} m; avoidView {_avoidView}; respawnMin {_respawnMin} s"
                + (p != null ? $"; cave fliers left here {CaveRoom(p.GlobalPosition)}/{CaveCap} per {CaveWindow:0} s" : "");
        });
    }
}
