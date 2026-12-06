using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// The Shadow Realm's land as blocks (data/shadow.json "gen", "outpost", "sites"; 2026-12-05). The realm is a square far east of the lands
/// that belongs to the overworld's block area: OverworldGen hands its chunks here (OwnsChunk), so the overworld's streaming, saving and
/// multiplayer block sync carry it. Dark umbral stone under ash, crimson rock and gloom moss; a lava sea where the ground falls under lavaTop;
/// tapered rock spires, floating islands and glowing shadow crystals; a bedrock wall round the edge. Duskwatch (the outpost) and the other
/// sites are flattened plateaus with a few block buildings. Everything follows from noise and hashes of the column, so every machine makes
/// the same land and <see cref="GroundAt"/> answers without blocks (camps, NPCs, the far ground and its collision use it).
/// </summary>
public static class ShadowGen
{
    static readonly object _lock = new(); static volatile bool _loaded;
    public static float Cx, Cz, Radius = 480, Border = 40, WallTop = 110;
    public static float MinX, MaxX, MinZ, MaxZ;   // the realm's square (metres), bedrock wall included
    static float _scale, _base, _height, _ridge, _ridgeScale, _detail, _lavaTop, _lavaFloor, _land, _landFall;
    static float _spCell, _spChance, _spR0, _spR1, _spH0, _spH1, _isCell, _isChance, _isR0, _isR1, _isA0, _isA1, _isD0, _isD1, _crystal, _isCrystal;
    static float _ox, _oz;   // noise offsets from the seed
    static uint _seed;
    public static byte Stone, Ash, Crimson, Moss, Crystal, Bricks, LavaId, Frame, Portal;
    /// <summary>A flattened place: the outpost (huts, wall, lamps) or a ruin (pillars). X, Z are world metres; H the plateau height (metres).</summary>
    public sealed class Site { public string Id = "", Name = ""; public float X, Z, R = 10, Blend = 14, H; public bool Outpost; }
    public static readonly List<Site> Sites = new();
    public static Site? Outpost;
    static float _oPlaza = 15, _oWall = 24, _oHutR = 16, _oLampR = 11;

    // ---------------------------------------------------------------- data
    public static void Load()
    {
        if (_loaded) return;
        lock (_lock)
        {
            if (_loaded) return;
            Blocks.Load();
            using var doc = JsonUtil.Load("res://data/shadow.json"); var r = doc.RootElement;
            var zn = r.GetProperty("zone");
            if (zn.TryGetProperty("center", out var c) && c.GetArrayLength() >= 2) { Cx = c[0].GetSingle(); Cz = c[1].GetSingle(); } else { Cx = 9000; Cz = 0; }
            Radius = JsonUtil.F(zn, "radius", 480); Border = JsonUtil.F(zn, "border", 40); WallTop = JsonUtil.F(zn, "wallTop", 110);
            float e = Radius + Border + 4; MinX = Cx - e; MaxX = Cx + e; MinZ = Cz - e; MaxZ = Cz + e;
            var g = r.GetProperty("gen");
            _seed = (uint)JsonUtil.F(g, "seed", 7331); _ox = (_seed % 977) * 1.37f; _oz = (_seed % 613) * 2.11f;
            _scale = JsonUtil.F(g, "scale", .0045f); _base = JsonUtil.F(g, "base", -46); _height = JsonUtil.F(g, "height", 118); _ridge = JsonUtil.F(g, "ridge", 9); _ridgeScale = JsonUtil.F(g, "ridgeScale", .013f); _detail = JsonUtil.F(g, "detail", 2.5f);
            _lavaTop = JsonUtil.F(g, "lavaTop", 3); _lavaFloor = JsonUtil.F(g, "lavaFloor", 1); _land = JsonUtil.F(g, "land", 26); _landFall = Mathf.Max(1, JsonUtil.F(g, "landFall", 260));
            (float, float) Rg(string k, float a, float b) => g.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() >= 2 ? (v[0].GetSingle(), v[1].GetSingle()) : (a, b);
            _spCell = JsonUtil.F(g, "spireCell", 28); _spChance = JsonUtil.F(g, "spireChance", .28f); (_spR0, _spR1) = Rg("spireRadius", 1.6f, 3.6f); (_spH0, _spH1) = Rg("spireHeight", 16, 52);
            _isCell = JsonUtil.F(g, "islandCell", 70); _isChance = JsonUtil.F(g, "islandChance", .4f); (_isR0, _isR1) = Rg("islandRadius", 7, 15); (_isA0, _isA1) = Rg("islandAlt", 50, 78); (_isD0, _isD1) = Rg("islandDepth", 6, 14);
            _crystal = JsonUtil.F(g, "crystal", .008f); _isCrystal = JsonUtil.F(g, "islandCrystal", .035f);
            byte B(string k, string d) { string key = g.TryGetProperty("blocks", out var bl) ? JsonUtil.S(bl, k, d) : d; byte id = Blocks.Id(key); return id != 0 ? id : Blocks.Id(d) != 0 ? Blocks.Id(d) : Blocks.Stone; }
            Stone = B("stone", "umbral_stone"); Ash = B("ash", "shadow_ash"); Crimson = B("crimson", "crimson_rock"); Moss = B("moss", "gloom_moss"); Crystal = B("crystal", "shadow_crystal");
            Bricks = B("bricks", "umbral_bricks"); LavaId = Blocks.Lava != 0 ? Blocks.Lava : B("lava", "lava"); Frame = B("frame", "shadow_frame"); Portal = B("portal", "shadow_portal");
            Sites.Clear();
            if (r.TryGetProperty("outpost", out var o))
            {
                var s = new Site { Id = "outpost", Name = JsonUtil.S(o, "name", "Duskwatch"), X = Cx, Z = Cz, R = JsonUtil.F(o, "r", 30), Blend = JsonUtil.F(o, "blend", 22), Outpost = true };
                s.H = o.TryGetProperty("height", out var hv) && hv.ValueKind == JsonValueKind.Number ? hv.GetSingle() : float.NaN;
                _oPlaza = JsonUtil.F(o, "plaza", 15); _oWall = JsonUtil.F(o, "wall", 24); _oHutR = JsonUtil.F(o, "hutR", 16); _oLampR = JsonUtil.F(o, "lampR", 11);
                Sites.Add(s); Outpost = s;
            }
            if (r.TryGetProperty("sites", out var ss) && ss.ValueKind == JsonValueKind.Array)
                foreach (var x in ss.EnumerateArray())
                {
                    var s = new Site { Id = JsonUtil.S(x, "id"), Name = JsonUtil.S(x, "name"), X = Cx + JsonUtil.F(x, "x"), Z = Cz + JsonUtil.F(x, "z"), R = JsonUtil.F(x, "r", 10), Blend = JsonUtil.F(x, "blend", 14) };
                    s.H = x.TryGetProperty("height", out var hv) && hv.ValueKind == JsonValueKind.Number ? hv.GetSingle() : float.NaN;
                    Sites.Add(s);
                }
            // a site without a fixed height stands at the land's own height at its middle (never in the lava)
            foreach (var s in Sites) if (float.IsNaN(s.H)) s.H = Mathf.Max(Natural(s.X, s.Z) + 1f, _lavaTop + 5f);
            _loaded = true;
        }
    }

    // ---------------------------------------------------------------- where
    /// <summary>True inside the realm's square (the bedrock wall too).</summary>
    public static bool Inside(float x, float z) { if (!_loaded) Load(); return x >= MinX && x < MaxX && z >= MinZ && z < MaxZ; }
    /// <summary>OverworldGen: this chunk (chunk coordinates) overlaps the realm, so the realm makes it.</summary>
    public static bool OwnsChunk(int cx, int cz)
    {
        if (!_loaded) Load();
        float cm = Blocks.Chunk * Blocks.Size, x0 = cx * cm, z0 = cz * cm;
        return x0 + cm > MinX && x0 < MaxX && z0 + cm > MinZ && z0 < MaxZ;
    }
    static int Row(float m) => Mathf.FloorToInt(m * Blocks.Inv + .5f);
    static float Smooth(float a, float b, float x) { float t = Mathf.Clamp((x - a) / (b - a), 0f, 1f); return t * t * (3 - 2 * t); }
    static uint Hash(int x, int y, int z) { unchecked { uint h = (uint)(x * 73856093 ^ y * 19349663 ^ z * 83492791) ^ 0x9e3779b9u; h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15; return h; } }
    static float H01(int x, int y, int z) => (Hash(x, y, z) & 0xffffff) / 16777216f;

    /// <summary>The land's height (metres) before the sites are flattened into it.</summary>
    static float Natural(float x, float z)
    {
        float nx = x + _ox, nz = z + _oz;
        float n = World.Fbm(nx * _scale, nz * _scale, 4);
        float rg = 1f - Mathf.Abs(World.Fbm(nx * _ridgeScale + 7f, nz * _ridgeScale - 3f, 3) * 2f - 1f);
        float dx = x - Cx, dz = z - Cz, dc = Mathf.Sqrt(dx * dx + dz * dz);
        float h = _base + n * _height + rg * _ridge + _land * (1f - Smooth(0, _landFall, dc)) + (World.Fbm(nx * .05f, nz * .05f, 2) - .5f) * _detail;
        return h - Smooth(Radius - 70f, Radius, dc) * 60f;   // the land sinks into the lava sea at the realm's rim
    }
    /// <summary>The ground's height (metres) with the sites flattened in.</summary>
    public static float Height(float x, float z)
    {
        if (!_loaded) Load();
        float h = Natural(x, z);
        foreach (var s in Sites)
        {
            float d = Mathf.Sqrt((x - s.X) * (x - s.X) + (z - s.Z) * (z - s.Z));
            if (d < s.R + s.Blend) h = Mathf.Lerp(h, s.H, 1f - Smooth(s.R, s.R + s.Blend, d));
        }
        return h;
    }

    /// <summary>One column of the realm (block coordinates).</summary>
    public struct Col
    {
        public int Top; public byte TopId; public bool Lava, Wall; public int SpTop; public byte SpId; public bool SpTip;
        public int IsBot, IsTop; public bool Crystal, IsCrystal; public Site? At;
    }
    public static Col Column(int bx, int bz)
    {
        if (!_loaded) Load();
        float x = (bx + .5f) * Blocks.Size, z = (bz + .5f) * Blocks.Size, dx = x - Cx, dz = z - Cz;
        var c = new Col();
        if (Mathf.Abs(dx) > Radius + Border || Mathf.Abs(dz) > Radius + Border) { c.Wall = true; c.Top = Row(WallTop); c.TopId = Blocks.Bedrock; return c; }
        float h = Height(x, z);
        foreach (var s in Sites) if ((x - s.X) * (x - s.X) + (z - s.Z) * (z - s.Z) < (s.R + 1) * (s.R + 1)) { c.At = s; break; }
        if (h < _lavaTop) { c.Lava = true; c.Top = Row(_lavaFloor); c.TopId = Stone; }
        else
        {
            c.Top = Row(h);
            float m = World.Fbm((x + _ox) * .02f + 40f, (z + _oz) * .02f - 11f, 3);
            if (c.At != null) c.TopId = c.At.Outpost && (x - c.At.X) * (x - c.At.X) + (z - c.At.Z) * (z - c.At.Z) < _oPlaza * _oPlaza ? Bricks : c.At.Outpost ? Moss : Ash;
            else if (h < _lavaTop + 2.5f) c.TopId = Ash;
            else if (m > .6f) c.TopId = Crimson;
            else if (m < .4f) c.TopId = Moss;
            else c.TopId = h > 42f ? Stone : Ash;
            c.Crystal = c.At == null && H01(bx, 3, bz) < _crystal;
        }
        if (c.At == null) Spire(x, z, ref c);
        Island(x, z, c.Top, ref c);
        return c;
    }
    /// <summary>Standing height (metres) on the realm's ground at (x, z): the top of the land column (the lava sea's floor over lava; spires
    /// and floating islands are not counted, so camps and NPCs are put on the ground).</summary>
    public static float GroundAt(float x, float z) { var c = Column(Blocks.Cell(x), Blocks.Cell(z)); return Blocks.M(c.Top); }
    /// <summary>Builder: a monster camp may stand here (outside the realm always; inside: open ground, no lava, spire or site near).</summary>
    public static bool CampOk(float x, float z)
    {
        if (!Inside(x, z)) return true;
        for (int dz = -2; dz <= 2; dz += 2) for (int dx = -2; dx <= 2; dx += 2)
        {
            var c = Column(Blocks.Cell(x + dx), Blocks.Cell(z + dz));
            if (c.Lava || c.Wall || c.SpTop > c.Top || c.At != null) return false;
        }
        return true;
    }
    /// <summary>True where the ground is lava sea (or the wall).</summary>
    public static bool LavaAt(float x, float z) { var c = Column(Blocks.Cell(x), Blocks.Cell(z)); return c.Lava || c.Wall; }

    // ---------------------------------------------------------------- spires and islands (one chance per grid cell, hashed)
    static bool SpireIn(int gx, int gz, out float sx, out float sz, out float r, out float hgt)
    {
        sx = sz = r = hgt = 0;
        if (H01(gx, 101, gz) >= _spChance) return false;
        sx = (gx + .2f + .6f * H01(gx, 102, gz)) * _spCell; sz = (gz + .2f + .6f * H01(gx, 103, gz)) * _spCell;
        r = Mathf.Lerp(_spR0, _spR1, H01(gx, 104, gz)); hgt = Mathf.Lerp(_spH0, _spH1, H01(gx, 105, gz));
        foreach (var s in Sites) if (new Vector2(sx - s.X, sz - s.Z).Length() < s.R + s.Blend + 12f) return false;
        return Mathf.Abs(sx - Cx) < Radius && Mathf.Abs(sz - Cz) < Radius;
    }
    static void Spire(float x, float z, ref Col c)
    {
        int gx0 = Mathf.FloorToInt(x / _spCell), gz0 = Mathf.FloorToInt(z / _spCell);
        for (int gz = gz0 - 1; gz <= gz0 + 1; gz++) for (int gx = gx0 - 1; gx <= gx0 + 1; gx++)
        {
            if (!SpireIn(gx, gz, out float sx, out float sz, out float r, out float hgt)) continue;
            float d = Mathf.Sqrt((x - sx) * (x - sx) + (z - sz) * (z - sz)); if (d >= r) continue;
            float bse = Mathf.Max(Height(sx, sz), _lavaTop) - 1f, top = bse + hgt * Mathf.Pow(1f - d / r, .7f);
            int t = Row(top); if (t <= c.SpTop) continue;
            c.SpTop = t; c.SpId = H01(gx, 106, gz) < .5f ? Crimson : Stone; c.SpTip = H01(gx, 107, gz) < .45f;
        }
    }
    static bool IslandIn(int gx, int gz, out float ix, out float iz, out float r, out float alt, out float depth)
    {
        ix = iz = r = alt = depth = 0;
        if (H01(gx, 201, gz) >= _isChance) return false;
        ix = (gx + .25f + .5f * H01(gx, 202, gz)) * _isCell; iz = (gz + .25f + .5f * H01(gx, 203, gz)) * _isCell;
        r = Mathf.Lerp(_isR0, _isR1, H01(gx, 204, gz)); alt = Mathf.Lerp(_isA0, _isA1, H01(gx, 205, gz)); depth = Mathf.Lerp(_isD0, _isD1, H01(gx, 206, gz));
        foreach (var s in Sites) if (new Vector2(ix - s.X, iz - s.Z).Length() < s.R + 30f) return false;
        return Mathf.Abs(ix - Cx) < Radius - r && Mathf.Abs(iz - Cz) < Radius - r;
    }
    static void Island(float x, float z, int groundTop, ref Col c)
    {
        int gx0 = Mathf.FloorToInt(x / _isCell), gz0 = Mathf.FloorToInt(z / _isCell);
        for (int gz = gz0 - 1; gz <= gz0 + 1; gz++) for (int gx = gx0 - 1; gx <= gx0 + 1; gx++)
        {
            if (!IslandIn(gx, gz, out float ix, out float iz, out float r, out float alt, out float depth)) continue;
            float d = Mathf.Sqrt((x - ix) * (x - ix) + (z - iz) * (z - iz)); if (d >= r) continue;
            float q = d / r, wob = (World.Fbm(x * .15f + gx, z * .15f + gz, 2) - .5f) * 1.5f;
            int top = Row(alt + 1.2f * (1f - q * q) + wob * .5f), bot = Row(alt - depth * Mathf.Pow(1f - q, 1.2f) - .5f + wob);
            if (bot <= Math.Max(groundTop, c.SpTop) + Row(6f) || top <= bot) continue;
            c.IsBot = bot; c.IsTop = top; c.IsCrystal = H01(Blocks.Cell(x), 5, Blocks.Cell(z)) < _isCrystal; return;
        }
    }
    /// <summary>Every spire (base centre, radius, height, block) and floating island (centre at its altitude, radius, depth) of the realm, for the far view.</summary>
    public static List<(Vector3 at, float r, float h, byte id)> Spires()
    {
        Load(); var l = new List<(Vector3, float, float, byte)>();
        for (int gz = Mathf.FloorToInt(MinZ / _spCell); gz <= Mathf.FloorToInt(MaxZ / _spCell); gz++)
            for (int gx = Mathf.FloorToInt(MinX / _spCell); gx <= Mathf.FloorToInt(MaxX / _spCell); gx++)
                if (SpireIn(gx, gz, out float sx, out float sz, out float r, out float h)) l.Add((new Vector3(sx, Mathf.Max(Height(sx, sz), _lavaTop) - 1f, sz), r, h, H01(gx, 106, gz) < .5f ? Crimson : Stone));
        return l;
    }
    public static List<(Vector3 at, float r, float depth)> Islands()
    {
        Load(); var l = new List<(Vector3, float, float)>();
        for (int gz = Mathf.FloorToInt(MinZ / _isCell); gz <= Mathf.FloorToInt(MaxZ / _isCell); gz++)
            for (int gx = Mathf.FloorToInt(MinX / _isCell); gx <= Mathf.FloorToInt(MaxX / _isCell); gx++)
                if (IslandIn(gx, gz, out float ix, out float iz, out float r, out float alt, out float depth) && alt - depth > Height(ix, iz) + 6f) l.Add((new Vector3(ix, alt, iz), r, depth));
        return l;
    }

    // ---------------------------------------------------------------- the blocks
    /// <summary>OverworldGen.Fill for a realm chunk (worker thread).</summary>
    public static void Fill(BlockChunk c, int bedRows)
    {
        Load();
        int S = c.S, minY = c.MinY, maxY = c.MinY + c.H; byte bed = Blocks.Bedrock;
        int lavaTop = Row(_lavaTop), hiAll = minY;
        void Put(int lx, int y, int lz, byte id) { if (y < minY + bedRows || y >= maxY) return; c.Id[c.Index(lx, y, lz)] = id; if (id != 0 && y + 1 > hiAll) hiAll = y + 1; }
        for (int lz = 0; lz < S; lz++)
            for (int lx = 0; lx < S; lx++)
            {
                int x = c.Cx * S + lx, z = c.Cz * S + lz;
                var col = Column(x, z);
                int top = Math.Clamp(col.Top, minY + bedRows + 2, maxY - 2);
                for (int y = minY; y < top; y++) c.Id[c.Index(lx, y, lz)] = y < minY + bedRows || col.Wall ? bed : y == top - 1 ? col.TopId : Stone;
                if (top > hiAll) hiAll = top;
                if (col.Wall) continue;
                if (col.Lava) for (int y = top; y < lavaTop; y++) Put(lx, y, lz, LavaId);   // sources (meta 0)
                if (col.Crystal) { Put(lx, top, lz, Crystal); if (H01(x, 4, z) < .35f) Put(lx, top + 1, lz, Crystal); }
                if (col.SpTop > top) { for (int y = top; y < col.SpTop; y++) Put(lx, y, lz, col.SpId); if (col.SpTip) Put(lx, col.SpTop, lz, Crystal); }
                if (col.IsTop > col.IsBot) { for (int y = col.IsBot; y < col.IsTop; y++) Put(lx, y, lz, y == col.IsTop - 1 ? Moss : Stone); if (col.IsCrystal) Put(lx, col.IsTop, lz, Crystal); }
                if (col.At != null) Build(col.At, x, z, top, (y, id) => Put(lx, y, lz, id));
            }
        CaveGen.ShadowOres(c, bedRows);   // 2026-12-06: the realm's own ores and gems (data/blocks_mining.json "gen"."shadowOres", CaveOres.cs)
        c.Top = Math.Max(c.Top, Math.Min(hiAll, maxY));
    }

    /// <summary>The site's buildings in one column standing on row top: the outpost's wall, huts, lamps and centre stone; a ruin's pillars.</summary>
    static void Build(Site s, int bx, int bz, int top, Action<int, byte> put)
    {
        float x = (bx + .5f) * Blocks.Size - s.X, z = (bz + .5f) * Blocks.Size - s.Z, d = Mathf.Sqrt(x * x + z * z);
        int M(float m) => Math.Max(1, Row(m));
        if (!s.Outpost)
        {   // a ruin: broken pillars round the edge, a crystal at the middle
            for (int k = 0; k < 6; k++)
            {
                float a = k / 6f * Mathf.Tau, px = Mathf.Cos(a) * s.R * .7f, pz = Mathf.Sin(a) * s.R * .7f;
                if ((x - px) * (x - px) + (z - pz) * (z - pz) < .7f) { int hgt = M(2f + 3f * H01(k, 9, s.Id.Length)); for (int y = 0; y < hgt; y++) put(top + y, Bricks); if (k % 2 == 0) put(top + hgt, Crystal); }
            }
            if (d < .7f) { put(top, Bricks); put(top + 1, Crystal); }
            return;
        }
        // the gate posts: crystals on brick posts either side of each gate
        if (d >= _oWall - .2f && d < _oWall + 1.5f && (Mathf.Abs(Mathf.Abs(x) - 3f) < .6f && Mathf.Abs(z) > _oWall - 1 || Mathf.Abs(Mathf.Abs(z) - 3f) < .6f && Mathf.Abs(x) > _oWall - 1))
        { int h = M(3f); for (int y = 0; y < h; y++) put(top + y, Bricks); put(top + h, Crystal); return; }
        // the ring wall (2 m) with four gates
        if (d >= _oWall && d < _oWall + 1.3f && Mathf.Abs(x) > 2.5f && Mathf.Abs(z) > 2.5f)
        {
            int h = M(2f); for (int y = 0; y < h; y++) put(top + y, Bricks);
            if (H01(bx, 7, bz) < .08f) put(top + h, Crystal);
            return;
        }
        // three huts
        for (int k = 0; k < 3; k++)
        {
            float a = Mathf.DegToRad(90f + 120f * k), hx = Mathf.Cos(a) * _oHutR, hz = Mathf.Sin(a) * _oHutR, lx = x - hx, lz = z - hz, half = 3f;
            if (Mathf.Abs(lx) > half + .01f || Mathf.Abs(lz) > half + .01f) continue;
            int wallH = M(3f);
            bool edge = Mathf.Abs(lx) > half - Blocks.Size || Mathf.Abs(lz) > half - Blocks.Size;
            // the door faces the plaza: on the side whose axis points most toward the centre
            bool alongX = Mathf.Abs(hx) > Mathf.Abs(hz); float side = alongX ? -Mathf.Sign(hx) : -Mathf.Sign(hz);
            bool door = alongX ? Mathf.Sign(lx) == side && Mathf.Abs(lx) > half - Blocks.Size && Mathf.Abs(lz) < 1.1f : Mathf.Sign(lz) == side && Mathf.Abs(lz) > half - Blocks.Size && Mathf.Abs(lx) < 1.1f;
            if (edge) for (int y = 0; y < wallH; y++) { if (door && y < M(2f)) continue; put(top + y, Bricks); }
            put(top + wallH, Stone);   // the roof
            if (Mathf.Abs(lx) < .6f && Mathf.Abs(lz) < .6f) put(top + wallH + 1, Crystal);
            return;
        }
        // crystal lamps round the plaza
        for (int k = 0; k < 8; k++)
        {
            float a = (k + .5f) / 8f * Mathf.Tau, px = Mathf.Cos(a) * _oLampR, pz = Mathf.Sin(a) * _oLampR;
            if ((x - px) * (x - px) + (z - pz) * (z - pz) < .5f) { int h = M(2f); for (int y = 0; y < h; y++) put(top + y, Bricks); put(top + h, Crystal); return; }
        }
        // the centre stone
        if (d < .8f) { int h = M(3f); for (int y = 0; y < h; y++) put(top + y, Bricks); put(top + h, Crystal); put(top + h + 1, Crystal); }
    }
}
