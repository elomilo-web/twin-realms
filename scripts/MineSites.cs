using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// The places the underground generator made (2026-12-05; CaveGen.cs, data/blocks_mining.json "spawner", "chests", "gen.gems"):
/// - monster spawners: while a hero is near, a spawner block sends monsters (themed by depth, at the area level) into the air round it, a few
///   at a time. Each game watches the spawners near its own hero and asks for the waves; the host, the online server or the single player
///   checks the ask and spawns them as shared monsters, like ambushes (World.AddNetExtra + Net.SpawnerMob), so every friend sees and fights
///   the same ones (NetSpawners.cs); clients never spawn. Breaking the block (BlockFx.Dig -> <see cref="Dug"/>) stops it for good and
///   drops loot; a block change syncs like any other, and the granting side refuses a spawner its blocks (or the server's change list) say is gone.
/// - loot chests in boats, mineshafts and spawner rooms: filled for this hero the first time their chunk is shown (rolled items).
/// - gem ores: breaking one drops a real loose gem of its type (data/gems.json; a very rare find).
/// Generation runs on worker threads and records per chunk (<see cref="Record"/>); everything else here is main thread.
/// </summary>
public static partial class MineSites
{
    public readonly record struct ChestSpot(Vector3I P, int Tier);
    sealed class Sites { public List<Vector3I> Spawners = new(); public List<ChestSpot> Chests = new(); }
    static readonly ConcurrentDictionary<long, Sites> _sites = new();

    /// <summary>A freshly made overworld chunk's spawners and loot chests (worker thread; replaces what an earlier make of it recorded).</summary>
    public static void Record(long chunkKey, List<Vector3I> spawners, List<ChestSpot> chests)
    {
        if (spawners.Count == 0 && chests.Count == 0) { _sites.TryRemove(chunkKey, out _); return; }
        _sites[chunkKey] = new Sites { Spawners = spawners, Chests = chests };
    }
    public static int SpawnerCount => _sites.Values.Sum(s => s.Spawners.Count);

    // ---------------------------------------------------------------- data
    static bool _read; static float _range = 15f, _ivLo = 7f, _ivHi = 12f, _lvPerBlock = .05f; static int _max = 4, _waveLo = 1, _waveHi = 2;
    static readonly List<(int above, string[] types)> _themes = new();
    static int _goldLo = 25, _goldHi = 70; static float _itemChance = 1f, _bonus = .4f, _potChance = .6f;
    static int _chestLo = 1, _chestHi = 3; static float _rarPerTier = .25f;
    static float[] _gemTiers = { 55, 30, 11, 3, 1, 0 };
    static void Read()
    {
        if (_read) return; _read = true;
        var r = CaveGen.Root; if (r.ValueKind != JsonValueKind.Object) return;
        static (float, float) P(JsonElement e, string k, float lo, float hi) => e.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() >= 2 ? (a[0].GetSingle(), Mathf.Max(a[0].GetSingle(), a[1].GetSingle())) : (lo, hi);
        if (r.TryGetProperty("spawner", out var s))
        {
            _range = JsonUtil.F(s, "range", _range); (_ivLo, _ivHi) = P(s, "interval", _ivLo, _ivHi); _max = (int)JsonUtil.F(s, "max", _max);
            var (w0, w1) = P(s, "perWave", _waveLo, _waveHi); _waveLo = (int)w0; _waveHi = (int)w1; _lvPerBlock = JsonUtil.F(s, "levelPerBlock", _lvPerBlock);
            if (s.TryGetProperty("themes", out var th) && th.ValueKind == JsonValueKind.Array)
                foreach (var t in th.EnumerateArray())
                {
                    var types = new List<string>();
                    if (t.TryGetProperty("types", out var ty) && ty.ValueKind == JsonValueKind.Array) foreach (var x in ty.EnumerateArray()) { var n = x.GetString() ?? ""; if (EnemyDb.Has(n)) types.Add(n); }
                    if (types.Count > 0) _themes.Add(((int)JsonUtil.F(t, "above", -999), types.ToArray()));
                }
            if (s.TryGetProperty("loot", out var l))
            {
                var (g0, g1) = P(l, "gold", _goldLo, _goldHi); _goldLo = (int)g0; _goldHi = (int)g1;
                _itemChance = JsonUtil.F(l, "itemChance", _itemChance); _bonus = JsonUtil.F(l, "bonus", _bonus); _potChance = JsonUtil.F(l, "potChance", _potChance);
            }
        }
        if (r.TryGetProperty("chests", out var ch)) { var (c0, c1) = P(ch, "items", _chestLo, _chestHi); _chestLo = (int)c0; _chestHi = (int)c1; _rarPerTier = JsonUtil.F(ch, "rarityPerTier", _rarPerTier); }
        if (r.TryGetProperty("gen", out var gen) && gen.TryGetProperty("gems", out var gm) && gm.TryGetProperty("tierWeights", out var tw) && tw.ValueKind == JsonValueKind.Array)
            _gemTiers = tw.EnumerateArray().Select(x => x.GetSingle()).ToArray();
        if (_themes.Count == 0) _themes.Add((-999, new[] { "skeleton" }));
    }

    // ---------------------------------------------------------------- loot chests
    /// <summary>BlockWorld.Show (main thread): a chunk went into the scene; fill its generated loot chests for this hero, once each.</summary>
    public static void Shown(BlockArea a, BlockChunk c)
    {
        if (a.Key != "overworld" || !_sites.TryGetValue(BlockArea.CKey(c.Cx, c.Cz), out var s) || s.Chests.Count == 0) return;
        Read(); var d = Game.D; if (d == null) return; d.Chests ??= new();
        foreach (var cs in s.Chests)
        {
            if (!BlockUse.IsChest(a.Get(cs.P.X, cs.P.Y, cs.P.Z))) continue;   // dug out, or not made after all
            string key = BlockUse.Key(a, cs.P.X, cs.P.Y, cs.P.Z), mark = "minefind:" + key;   // the empty marker list: taken stays taken
            if (d.Chests.ContainsKey(mark)) continue;
            d.Chests[mark] = new List<Item>();
            var box = BlockUse.ChestItems(key); if (box.Count > 0) continue;
            int n = _chestLo + (int)(GD.Randi() % (uint)Math.Max(1, _chestHi - _chestLo + 1));
            for (int i = 0; i < n; i++) box.Add(Items.Roll(d.Level + cs.Tier, cs.Tier * _rarPerTier));
        }
    }

    // ---------------------------------------------------------------- spawners
    // Each game watches the spawners near its OWN hero in its own loaded blocks (so a friend far from the host, or a player on the online
    // server, which has no block world, still wakes them). When a spawner's own pace says "a wave now", the game picks free spots round it
    // and asks for the wave: the single player and the host grant it at once (MineSites.Wave), a client asks the host or server over the
    // network (Net.SpawnerAsk, NetSpawners.cs). The granting side checks the ask and spawns shared monsters (NetSpawners.cs).
    sealed class Near { public float Cd; public ulong Seen; }
    static readonly Dictionary<Vector3I, Near> _near = new();
    static float _tick; static ulong _frame;
    /// <summary>BlockWorld._Process: every half second, spawners in loaded chunks near our hero ask for their waves (every game, client too).</summary>
    public static void Tick(BlockArea a, float dt, bool overworld)
    {
        _tick -= dt; if (_tick > 0) return; float step = .5f; _tick = step; _frame++;
        if (!overworld) { _near.Clear(); return; }
        // chunks that left the loaded area forget their sites (made again when they come back)
        foreach (var k in _sites.Keys) if (!a.Chunks.ContainsKey(k)) _sites.TryRemove(k, out _);
        var me = Player.Instance;
        if (World.I == null || Game.D == null || me == null || !GodotObject.IsInstanceValid(me) || me.Dead || Net.MyZone != 0) return;
        Read();
        byte sp = Blocks.Id("monster_spawner"); if (sp == 0) return;
        var hero = me.GlobalPosition; float r2 = _range * _range;
        foreach (var (k, s) in _sites)
        {
            if (s.Spawners.Count == 0 || !a.Chunks.TryGetValue(k, out var ch) || ch.State < 5) continue;
            foreach (var p in s.Spawners)
            {
                if (a.Get(p.X, p.Y, p.Z) != sp) { _near.Remove(p); continue; }   // broken: never again
                if (!_near.TryGetValue(p, out var nr)) _near[p] = nr = new Near { Cd = 1.5f + GD.Randf() * 2f };
                nr.Seen = _frame;
                if (hero.DistanceSquaredTo(Blocks.Centre(p)) >= r2) continue;
                nr.Cd -= step; if (nr.Cd > 0) continue;
                nr.Cd = (float)GD.RandRange(_ivLo, _ivHi);
                var spots = Spots(a, p, Math.Max(1, _waveHi)); if (spots.Count == 0) continue;   // no room round it: nothing comes
                if (Net.IsClient) Net.I!.SpawnerAsk(p, spots);
                else Wave(Net.MyId, p, spots);
            }
        }
        foreach (var p in _near.Keys.ToList()) if (_near[p].Seen != _frame) _near.Remove(p);
    }
    /// <summary>Up to n different air cells close to the spawner at p with a floor and head room, as offsets from p (dy -1..1, dx/dz -3..3).</summary>
    static List<Vector3I> Spots(BlockArea a, Vector3I p, int n)
    {
        var l = new List<Vector3I>(); int head = Mathf.CeilToInt(1.8f * Blocks.Inv);
        for (int tries = 0; tries < 12 * n && l.Count < n; tries++)
        {
            int dx = (int)(GD.Randi() % 7) - 3, dz = (int)(GD.Randi() % 7) - 3, dy = (int)(GD.Randi() % 3) - 1; if (dx == 0 && dz == 0) continue;
            var o = new Vector3I(dx, dy, dz); if (l.Contains(o)) continue;
            int x = p.X + dx, y = p.Y + dy, z = p.Z + dz;
            byte below = a.Get(x, y - 1, z); if (below == 0 || below == 255 || !Blocks.Def(below).Solid || Blocks.Def(below).IsFluid) continue;
            bool room = true; for (int h = 0; h < head && room; h++) if (a.Get(x, y + h, z) != 0) room = false;
            if (room) l.Add(o);
        }
        return l;
    }

    /// <summary>The theme for a spawner: the first band (data spawner.themes) its row is above, a type from it chosen by its position.</summary>
    static string TypeFor(Vector3I p)
    {
        foreach (var (above, types) in _themes)
            if (p.Y > above) { uint h = (uint)(p.X * 73856093 ^ p.Y * 19349663 ^ p.Z * 83492791); h ^= h >> 13; return types[(int)((h + GD.Randi() % 2) % (uint)types.Length)]; }
        return _themes[^1].types[0];
    }
    /// <summary>The level of a spawner's monsters: the area level there + levelPerBlock per block below sea level.</summary>
    static int LevelFor(Vector3I p, Vector3 at) => Math.Max(1, Progression.OverworldLevel(Game.LevelAt(at.X, at.Z, World.Realm), false) + Mathf.FloorToInt(_lvPerBlock * Mathf.Max(0, -p.Y)));
    /// <summary>The spawner's flash and the new monster's puff (drawing games only).</summary>
    public static void Puffs(Vector3 spawner, Vector3 mob)
    {
        if (Net.Dedicated) return;
        Puff(spawner, new Color(1f, .35f, .2f)); Puff(mob + Vector3.Up * .6f, new Color(.5f, .3f, .6f));
    }
    static void Puff(Vector3 at, Color col)
    {
        var g = new Gradient(); g.SetColor(0, new Color(col, .8f)); g.SetColor(1, new Color(col, 0));
        Vfx.Sparks(at, g, 14, 2.2f, .5f, .45f, -1.5f, false, 180f, null, .25f, "dirt");
    }

    // ---------------------------------------------------------------- finds when a block is dug out (BlockFx.Dig)
    /// <summary>A block the hero dug out: a gem ore drops its gem, a spawner its loot. Main thread, the digging hero only.</summary>
    public static void Dug(BlockDef def, int x, int y, int z)
    {
        var at = Blocks.Centre(x, y, z);
        if (CaveGen.GemOf.TryGetValue(def.Id, out var gemType))
        {
            GemDb.Load(); Read();
            float tot = 0; foreach (var w in _gemTiers) tot += Mathf.Max(0, w);
            int tier = 0; if (tot > 0) { float pick = GD.Randf() * tot; for (int i = 0; i < _gemTiers.Length; i++) { pick -= Mathf.Max(0, _gemTiers[i]); if (pick <= 0) { tier = i; break; } } }
            string key = GemDb.Key(gemType, "", Math.Min(tier, GemDb.MaxTier));
            if (GemDb.Valid(key))
            {
                var l = new Loot { Gem = key }; Game.Root!.AddChild(l); l.GlobalPosition = at + Vector3.Up * .2f;
                Ui.Note("A gem glints in the rock: " + GemDb.Name(key), GemDb.Col(key)); Sfx.Play("coin", .8f, 1.3f);
            }
            return;
        }
        if (def.Key == "monster_spawner")
        {
            Read(); var cell = new Vector3I(x, y, z); _near.Remove(cell);
            if (!Net.IsClient) _broken.Add(cell);   // the granting side (single player, host): never again (a friend's break reaches the host as a block change)
            int lvl = LevelFor(cell, at);
            int gold = _goldLo + (int)(GD.Randi() % (uint)Math.Max(1, _goldHi - _goldLo + 1));
            Loot.Pop(at, () => Loot.DropFrom(at, Math.Max(1, lvl), _itemChance, _bonus, gold, _potChance));
            Ui.Note("The spawner breaks apart: no more monsters will come from it", new Color(1f, .7f, .4f));
        }
    }

    /// <summary>Dev report: "/minesites".</summary>
    public static string Report() => $"mine sites: {_sites.Count} chunks, {SpawnerCount} spawners ({_near.Count} watched), {_sites.Values.Sum(s => s.Chests.Count)} loot chests; {GateReport()}";
}
