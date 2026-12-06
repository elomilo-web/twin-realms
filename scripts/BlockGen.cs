using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// The overworld as blocks, made from the same heightfield, ground types and water as the smooth world, so hills, roads, rivers, lakes
/// and coasts sit where they always were. A column's top block is at round(ground height / Blocks.Size): the top of the block is within half a block
/// of the old surface (depths, dirtDepth, ores "below", minY/maxY in data/blocks.json are in blocks). Layers: the ground type's top block, a few blocks of subsoil, then stone with ores, bedrock at the bottom.
/// Water fills up to round(water height) as source blocks (sea, lakes, rivers); under water the top is sand (gravel when deep).
/// </summary>
public sealed class OverworldGen : IBlockGen
{
    public int MinY => Blocks.MinY;
    public int MaxY => Blocks.MaxY;
    readonly Dictionary<string, byte> _top = new(), _under = new();
    readonly byte _underwater, _deep; readonly float _deepAt; readonly int _dirt, _bed;
    readonly List<(byte id, int below, float chance)> _ores = new();
    readonly float _extent;

    public OverworldGen()
    {
        Blocks.Load(); var r = Blocks.Root;
        var s = r.GetProperty("surface");
        foreach (var p in s.GetProperty("top").EnumerateObject()) _top[p.Name] = Blocks.Id(p.Value.GetString() ?? "grass");
        foreach (var p in s.GetProperty("under").EnumerateObject()) _under[p.Name] = Blocks.Id(p.Value.GetString() ?? "dirt");
        _underwater = Blocks.Id(JsonUtil.S(s, "underwater", "sand")); _deep = Blocks.Id(JsonUtil.S(s, "deepWater", "gravel")); _deepAt = JsonUtil.F(s, "deepAt", 4);
        _dirt = (int)Blocks.F("world.dirtDepth", 3); _bed = Math.Max(1, (int)Blocks.F("world.bedrock", 2));
        // the old per-block ore scatter, only when data/blocks_mining.json has no ore veins (CaveGen)
        if (!CaveGen.HasVeins && r.TryGetProperty("ores", out var ores))
            foreach (var p in ores.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Object) _ores.Add((Blocks.Id(p.Name), (int)JsonUtil.F(p.Value, "below", 6), JsonUtil.F(p.Value, "chance", .005f)));
        _extent = Lands.Extent;
    }
    /// <summary>Rows of bedrock at the bottom (world.bedrock): BlockArea refuses every change to them.</summary>
    public int BedrockRows => _bed;

    public bool InBounds(int cx, int cz) { float e = _extent + 16, cm = Blocks.Chunk * Blocks.Size; return Math.Abs(cx * cm) < e && Math.Abs(cz * cm) < e || ShadowGen.OwnsChunk(cx, cz); }   // + the Shadow Realm (ShadowGen.cs)
    public bool Protected(int x, int y, int z) => false;
    public bool KeepClear(int x, int y, int z) => false;

    static uint Hash(int x, int y, int z) { unchecked { uint h = (uint)(x * 73856093 ^ y * 19349663 ^ z * 83492791); h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15; return h; } }

    /// <summary>Ground height, top block and water height of one column (also used by tests).</summary>
    public (int top, byte topId, byte underId, int water) Column(int x, int z)
    {
        float fx = (x + .5f) * Blocks.Size, fz = (z + .5f) * Blocks.Size, h = World.GroundAt(fx, fz);   // metres; top and water are block rows
        int top = Mathf.FloorToInt(h * Blocks.Inv + .5f);
        float wl = Lands.WaterAt(fx, fz); int water = Mathf.FloorToInt(wl * Blocks.Inv + .5f);
        // lakes and rivers: where the smooth world shows water over the bed (ground below the surface) the blocks must too, even when both round to the same y
        // (2026-12-06: this used to raise the water to top + 1, a row above the rest of the sea or lake: a lone water block standing on
        // the beach like a glass cube. The bed goes down a row instead, so the shallow cell's water is level with its neighbours.)
        if (wl > .3f && wl > h && water <= top) top = water - 1;
        string kind = Math.Abs(fx) < World.Half && Math.Abs(fz) < World.Half && fx * fx + fz * fz < 9.2f * 9.2f ? "plaza" : World.SurfaceAt(fx, fz, h);
        byte t = _top.TryGetValue(kind, out var tt) ? tt : _top.GetValueOrDefault("grass");
        string tk = Blocks.Def(t).Key; byte u = _under.TryGetValue(tk, out var uu) ? uu : Blocks.Dirt;
        if (water > top) { t = water - top >= _deepAt ? _deep : _underwater; u = t; }
        else if (kind == "dirt") t = WornRoad(x, z, fx, fz, t);
        return (top, t, u, water);
    }

    /// <summary>Old worn road: gravel and cobble patches (more cobbles near settlements), cart ruts along the road, kerb stones and grass at the edge. Deterministic per column.</summary>
    byte WornRoad(int x, int z, float fx, float fz, byte path)
    {
        var L = Lands.LandAt(fx, fz); if (L == null) return path;
        float best = 1e9f, side = 0, w = 3.4f; var q = new Vector2(fx, fz);
        foreach (var rd in L.Roads)
        {
            if (!rd.Box.HasPoint(q)) continue;
            for (int i = 0; i < rd.P.Length - 1; i++)
            {
                var a = rd.P[i]; var ab = rd.P[i + 1] - a; float len2 = Math.Max(ab.LengthSquared(), 1e-4f);
                float tt = Mathf.Clamp((q - a).Dot(ab) / len2, 0, 1); var d = q - (a + ab * tt); float dist = d.Length();
                if (dist < best) { best = dist; w = rd.W; side = (ab.X * d.Y - ab.Y * d.X) / Mathf.Sqrt(len2); }   // signed offset across the road
            }
        }
        if (best > 1e8f) return path;
        float r = (Hash(x, 7, z) & 0xffffff) / 16777216f, r2 = (Hash(x, 11, z) & 0xffffff) / 16777216f;
        float near = 0;   // 0..1, closer to a settlement = more cobbles
        foreach (var p in L.Places) { float dd = Mathf.Max(0, new Vector2(p.X - fx, p.Z - fz).Length() - p.R); near = Mathf.Max(near, 1f - Mathf.Min(dd, 40f) / 40f); }
        bool edge = best > w * .4f;
        if (edge)
        {
            if (r < .1f) return Blocks.Id("cobblestone");                 // kerb stone
            if (r < .2f) return Blocks.Id("grass");                       // grass creeping on
        }
        if (r2 < .08f + .3f * near) return Blocks.Id("cobblestone");
        if (r2 < .23f + .3f * near) return Blocks.Id("gravel");
        if (Math.Abs(Math.Abs(side) - w * .2f) < .5f && r < .85f) { byte rut = Blocks.Id("path_rut"); if (rut != 0) return rut; }
        return path;
    }

    public void Fill(BlockChunk c)
    {
        if (ShadowGen.OwnsChunk(c.Cx, c.Cz)) { ShadowGen.Fill(c, _bed); return; }   // 2026-12-05: the Shadow Realm's own land (ShadowGen.cs)
        int S = c.S; byte bed = Blocks.Bedrock, waterId = Blocks.Water;
        var cols = new CaveGen.Col[S * S];
        for (int lz = 0; lz < S; lz++)
            for (int lx = 0; lx < S; lx++)
            {
                int x = c.Cx * S + lx, z = c.Cz * S + lz;
                var (top, t, u, water) = Column(x, z);
                top = Math.Clamp(top, MinY + _bed + 4, MaxY - 2); water = Math.Min(water, MaxY - 2);
                for (int y = MinY; y < top; y++)
                {
                    byte id;
                    if (y < MinY + _bed) id = bed;                      // the bedrock floor (2026-12-05: the lowest world.bedrock rows, never changed)
                    else if (y == top - 1) id = t;
                    else if (y >= top - 1 - _dirt) id = u;
                    else
                    {
                        id = CaveGen.StoneAt(x, y, z);                   // stone, deep stone further down
                        if (_ores.Count > 0)
                        {
                            int depth = top - 1 - y; uint h = Hash(x, y, z); float r = (h & 0xffffff) / 16777216f;
                            foreach (var (oid, below, ch) in _ores) if (depth >= below && r < ch) { id = oid; break; }
                        }
                    }
                    c.Id[c.Index(lx, y, lz)] = id;
                }
                for (int y = top; y < water; y++) c.Id[c.Index(lx, y, lz)] = waterId;   // sources (meta 0)
                int hi = Math.Max(top, water); if (hi > c.Top) c.Top = hi;
                cols[lz * S + lx] = new CaveGen.Col { Top = top, Water = water, TopId = t };
            }
        CaveGen.Fill(c, this, cols);   // 2026-12-05: caves, lava lakes, water pockets, ore veins, crystals, gem ores, mineshafts, spawner rooms, boats (data/blocks_mining.json)
        Structures.Apply(c, this);   // F-19: towns, castles, bridges, shrines built from blocks, part of the generated world
    }
}

/// <summary>
/// A dungeon floor as blocks: the room grid from Dungeon.Generate, a 4 m tile = 4 / Blocks.Size blocks (8 at 0.5 m). Bedrock below and above and at the grid's edge
/// (nothing leaves the floor), a floor layer and walls and ceiling in the theme's blocks (data/dungeons.json "blocks"). The way from the
/// entry room to the boss room, the entry room and the boss room are protected: their floor never breaks and they stay clear of placed
/// blocks and flowing lava, so every floor can be finished. Ashen Depths has lava pools in room corners.
/// </summary>
public sealed class DungeonGen : IBlockGen
{
    public int MinY => -3;
    public int MaxY { get; }
    readonly bool[] _grid, _keep; readonly bool[]? _lava; readonly int _gw, _gh, _tile, _wallH, _ox, _oz;
    readonly byte _floor, _wall, _ceil, _bed;
    public DungeonGen(bool[] grid, bool[] keep, bool[]? lava, int gw, int gh, float tile, float wallH, Vector3 origin, string floor, string wall, string ceil)
    {
        _grid = grid; _keep = keep; _lava = lava; _gw = gw; _gh = gh; _tile = Mathf.RoundToInt(tile * Blocks.Inv); _wallH = Mathf.RoundToInt(wallH * Blocks.Inv);   // metres in, blocks kept
        _ox = Mathf.RoundToInt(origin.X * Blocks.Inv); _oz = Mathf.RoundToInt(origin.Z * Blocks.Inv); MaxY = _wallH + 3;
        _floor = Blocks.Id(floor); _wall = Blocks.Id(wall); _ceil = Blocks.Id(ceil); _bed = Blocks.Bedrock;
        if (_floor == 0) _floor = Blocks.Id("cobblestone"); if (_wall == 0) _wall = Blocks.Id("dark_stone"); if (_ceil == 0) _ceil = _wall;
    }
    (int tx, int tz) Tile(int x, int z) => ((int)Math.Floor((x - _ox) / (float)_tile), (int)Math.Floor((z - _oz) / (float)_tile));
    bool Cell(bool[] a, int tx, int tz) => tx >= 0 && tz >= 0 && tx < _gw && tz < _gh && a[tz * _gw + tx];
    public bool InBounds(int cx, int cz)
    {
        int S = Blocks.Chunk; int x0 = cx * S, z0 = cz * S;
        return x0 + S > _ox - S && z0 + S > _oz - S && x0 < _ox + _gw * _tile + S && z0 < _oz + _gh * _tile + S;
    }
    public bool Protected(int x, int y, int z) { var (tx, tz) = Tile(x, z); return y < 0 && Cell(_keep, tx, tz); }
    public bool KeepClear(int x, int y, int z) { var (tx, tz) = Tile(x, z); return y >= 0 && y < _wallH && Cell(_keep, tx, tz); }

    public void Fill(BlockChunk c)
    {
        int S = c.S;
        for (int lz = 0; lz < S; lz++)
            for (int lx = 0; lx < S; lx++)
            {
                int x = c.Cx * S + lx, z = c.Cz * S + lz; var (tx, tz) = Tile(x, z);
                bool inside = tx >= 1 && tz >= 1 && tx < _gw - 1 && tz < _gh - 1, floor = Cell(_grid, tx, tz);
                for (int y = MinY; y < MaxY; y++)
                {
                    byte id;
                    if (!inside && !floor) id = _bed;                      // the edge of the floor: nothing digs out of the grid
                    else if (y < -1 || y > _wallH) id = _bed;
                    else if (y == -1) id = _lava != null && Cell(_lava, tx, tz) ? Blocks.Lava : _floor;
                    else if (y == _wallH) id = _ceil;
                    else id = floor ? (byte)0 : _wall;
                    c.Id[c.Index(lx, y, lz)] = id;
                }
                c.Top = MaxY;
            }
    }

    /// <summary>Tiles kept clear: the entry room, the boss room and the shortest way between them (4-way steps over floor tiles).</summary>
    public static bool[] KeepTiles(bool[] grid, int gw, int gh, IList<Dungeon.Room> rooms, int boss)
    {
        var keep = new bool[gw * gh];
        void Room(Dungeon.Room r) { for (int z = r.Z; z < r.Z + r.H; z++) for (int x = r.X; x < r.X + r.W; x++) if (x >= 0 && z >= 0 && x < gw && z < gh) keep[z * gw + x] = true; }
        if (rooms.Count == 0) return keep;
        Room(rooms[0]); if (boss >= 0 && boss < rooms.Count) Room(rooms[boss]);
        var a = rooms[0]; var b = rooms[Math.Clamp(boss, 0, rooms.Count - 1)];
        var prev = new int[gw * gh]; Array.Fill(prev, -1); var q = new Queue<int>(); int s0 = a.Cz * gw + a.Cx, goal = b.Cz * gw + b.Cx;
        q.Enqueue(s0); prev[s0] = s0;
        while (q.Count > 0)
        {
            int i = q.Dequeue(); if (i == goal) break; int x = i % gw, z = i / gw;
            foreach (var (dx, dz) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                int nx = x + dx, nz = z + dz; if (nx < 0 || nz < 0 || nx >= gw || nz >= gh) continue; int n = nz * gw + nx;
                if (!grid[n] || prev[n] >= 0) continue; prev[n] = i; q.Enqueue(n);
            }
        }
        if (prev[goal] >= 0) for (int i = goal; ; i = prev[i]) { keep[i] = true; if (i == s0) break; }
        return keep;
    }
}
