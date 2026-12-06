using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// The overworld underground (2026-12-05; data/blocks_mining.json "gen"): worm tunnels and caverns (3D Perlin noise sampled on a 4-block
/// lattice and blended per block), lava lakes at the bottom, water pockets, deep stone, ore veins by depth, glowing crystal clusters, very
/// rare gem ores, mineshafts (laid out per region of chunks), small spawner rooms, lone cave spawners and boats on the open sea.
/// Everything is made per chunk from the data's seed and the chunk's position (worker threads, no shared state but read-only caches), so
/// every machine and every reload makes the same world. Caves keep away from the surface under block structures, settlements, roads and
/// water. OverworldGen.Fill calls <see cref="Fill"/> after the columns and before the towns (Structures.Apply).
/// </summary>
public static partial class CaveGen
{
    /// <summary>One column of the chunk as OverworldGen made it: the first air row above the ground, the water top, the top block.</summary>
    public struct Col { public int Top, Water; public byte TopId; }

    // ---------------------------------------------------------------- data
    static readonly object _lock = new();
    static bool _loaded; static JsonDocument? _doc;
    /// <summary>data/blocks_mining.json (its root); default when missing.</summary>
    public static JsonElement Root { get { Load(); return _doc?.RootElement ?? default; } }
    static int _seed = 7331;
    static Perlin _noise = new(7331);
    static bool _caves = true;
    static float _tScale = 26, _tSquash = 1.15f, _tWidth = .07f, _cScale = 34, _cSquash = 1.8f, _cThr = .42f, _cDeep = .0025f, _cFade = 18;
    static float _eScale = 90, _eThr = .3f, _wScale = 60, _wThr = .25f; static int _sGuard = 6, _pGuard = 14, _lava = 10, _wMin = -42, _wMax = -14; static float _placeMargin = 28;
    static byte _deepId; static int _deepY = -38, _deepBlend = 6;
    sealed class Vein { public byte Id; public float Per; public int Size, YMin, YMax, Below; }
    static readonly List<Vein> _veins = new();
    static float _crPer = 1.4f; static int _crMin = 3, _crMax = 7, _crYMax = -8; static readonly List<byte> _crKinds = new();
    static float _gemChance = .033f; static int _gemYMax = -46; static readonly List<(byte id, float w)> _gemKinds = new();
    static float _boatChance = .035f, _boatWreck = .5f; static int _boatDepth = 5, _boatEdge = 3, _boatTier = 1;
    static int _msRegion = 4, _msYMin = -50, _msYMax = -16, _msCountLo = 3, _msCountHi = 6, _msRunsLo = 1, _msRunsHi = 3, _msLenLo = 10, _msLenHi = 26, _msSupport = 4, _msTorch = 12, _msTier = 1, _msGuard = 8; static float _msChance = .4f, _msChest = .3f;
    static int _msDropLo = 7, _msDropHi = 11, _msBranchDepth = 2, _msMaxRuns = 36; static float _msLevel2 = .45f, _msBranch = .35f, _msEntrance = .5f, _msRail = .7f;
    static float _dgChance = .08f; static int _dgYMin = -62, _dgYMax = -12, _dgSizeLo = 7, _dgSizeHi = 9, _dgChestLo = 1, _dgChestHi = 2, _dgTier = 2, _dgGuard = 10;
    static float _csChance = .03f; static int _csYMax = -14;
    /// <summary>True when the data asks for ore veins (then OverworldGen's old per-block ore scatter is off).</summary>
    public static bool HasVeins { get { Load(); return _veins.Count > 0 || _ores.Count > 0; } }
    /// <summary>The gem ore block ids and the gem type each drops (data gen.gems.kinds).</summary>
    public static readonly Dictionary<byte, string> GemOf = new();

    public static void Load()
    {
        if (_loaded) return;
        lock (_lock)
        {
            if (_loaded) return;
            Blocks.Load();
            try { _doc = JsonUtil.Load("res://data/blocks_mining.json"); } catch (Exception e) { GD.PushWarning("[CAVES] blocks_mining.json: " + e.Message); }
            if (_doc != null && _doc.RootElement.TryGetProperty("gen", out var g)) Read(g);
            _deepId = _deepId == 0 ? Blocks.Id("dark_stone") : _deepId;
            _loaded = true;
        }
    }
    static int I(JsonElement e, string k, int d) => (int)JsonUtil.F(e, k, d);
    static (int, int) Pair(JsonElement e, string k, int lo, int hi)
    {
        if (e.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() >= 2) { lo = a[0].GetInt32(); hi = Math.Max(lo, a[1].GetInt32()); }
        return (lo, hi);
    }
    static void Read(JsonElement g)
    {
        _seed = I(g, "seed", 7331); _noise = new Perlin(_seed);
        if (g.TryGetProperty("caves", out var c))
        {
            _caves = !(c.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.False);
            _tScale = Mathf.Max(2, JsonUtil.F(c, "tunnelScale", _tScale)); _tSquash = JsonUtil.F(c, "tunnelYSquash", _tSquash); _tWidth = JsonUtil.F(c, "tunnelWidth", _tWidth);
            _cScale = Mathf.Max(2, JsonUtil.F(c, "cavernScale", _cScale)); _cSquash = JsonUtil.F(c, "cavernYSquash", _cSquash); _cThr = JsonUtil.F(c, "cavernThreshold", _cThr);
            _cDeep = JsonUtil.F(c, "cavernDeepBonus", _cDeep); _cFade = Mathf.Max(1, JsonUtil.F(c, "cavernFade", _cFade));
            _eScale = Mathf.Max(2, JsonUtil.F(c, "entranceScale", _eScale)); _eThr = JsonUtil.F(c, "entranceThreshold", _eThr);
            _sGuard = I(c, "surfaceGuard", _sGuard); _pGuard = I(c, "protectGuard", _pGuard); _placeMargin = JsonUtil.F(c, "placeMargin", _placeMargin);
            _lava = I(c, "lavaLevel", _lava); _wScale = Mathf.Max(2, JsonUtil.F(c, "waterScale", _wScale)); _wThr = JsonUtil.F(c, "waterThreshold", _wThr);
            _wMin = I(c, "waterMin", _wMin); _wMax = Math.Max(_wMin, I(c, "waterMax", _wMax));
        }
        if (g.TryGetProperty("deep", out var dp)) { _deepId = Blocks.Id(JsonUtil.S(dp, "block", "dark_stone")); _deepY = I(dp, "y", _deepY); _deepBlend = Math.Max(1, I(dp, "blend", _deepBlend)); }
        if (g.TryGetProperty("veins", out var vs))
            foreach (var p in vs.EnumerateObject())
            {
                if (p.Name.StartsWith("_") || p.Value.ValueKind != JsonValueKind.Object || !Blocks.Exists(p.Name)) continue;
                var v = p.Value; _veins.Add(new Vein { Id = Blocks.Id(p.Name), Per = JsonUtil.F(v, "perChunk", 1), Size = Math.Max(1, I(v, "size", 6)), YMin = I(v, "yMin", -60), YMax = I(v, "yMax", 0), Below = I(v, "below", 4) });
            }
        if (g.TryGetProperty("crystals", out var cr))
        {
            _crPer = JsonUtil.F(cr, "perChunk", _crPer); (_crMin, _crMax) = Pair(cr, "size", _crMin, _crMax); _crYMax = I(cr, "yMax", _crYMax);
            if (cr.TryGetProperty("kinds", out var ks) && ks.ValueKind == JsonValueKind.Array) foreach (var k in ks.EnumerateArray()) if (Blocks.Exists(k.GetString() ?? "")) _crKinds.Add(Blocks.Id(k.GetString()!));
        }
        if (g.TryGetProperty("gems", out var gm))
        {
            _gemChance = JsonUtil.F(gm, "chancePerChunk", _gemChance); _gemYMax = I(gm, "yMax", _gemYMax);
            if (gm.TryGetProperty("kinds", out var ks) && ks.ValueKind == JsonValueKind.Object)
                foreach (var p in ks.EnumerateObject())
                {
                    if (!Blocks.Exists(p.Name) || p.Value.ValueKind != JsonValueKind.Object) continue;
                    byte id = Blocks.Id(p.Name); _gemKinds.Add((id, Mathf.Max(0, JsonUtil.F(p.Value, "w", 1)))); GemOf[id] = JsonUtil.S(p.Value, "gem", "ruby");
                }
        }
        if (g.TryGetProperty("boats", out var b))
        {
            _boatChance = JsonUtil.F(b, "chance", _boatChance); _boatWreck = JsonUtil.F(b, "wreckShare", _boatWreck);
            _boatDepth = I(b, "minDepth", _boatDepth); _boatEdge = I(b, "minEdge", _boatEdge); _boatTier = I(b, "chestTier", _boatTier);
        }
        if (g.TryGetProperty("mineshafts", out var m))
        {
            _msRegion = Math.Max(1, I(m, "region", _msRegion)); _msChance = JsonUtil.F(m, "chance", _msChance); _msYMin = I(m, "yMin", _msYMin); _msYMax = Math.Max(_msYMin, I(m, "yMax", _msYMax));
            (_msCountLo, _msCountHi) = Pair(m, "count", _msCountLo, _msCountHi); (_msRunsLo, _msRunsHi) = Pair(m, "runs", _msRunsLo, _msRunsHi); (_msLenLo, _msLenHi) = Pair(m, "length", _msLenLo, _msLenHi);
            _msSupport = Math.Max(2, I(m, "supportEvery", _msSupport)); _msTorch = Math.Max(2, I(m, "torchEvery", _msTorch)); _msChest = JsonUtil.F(m, "chestChance", _msChest);
            _msTier = I(m, "chestTier", _msTier); _msGuard = I(m, "surfaceGuard", _msGuard);
            _msLevel2 = JsonUtil.F(m, "secondLevelChance", _msLevel2); (_msDropLo, _msDropHi) = Pair(m, "levelDrop", _msDropLo, _msDropHi);
            _msBranch = JsonUtil.F(m, "branchChance", _msBranch); _msBranchDepth = I(m, "branchDepth", _msBranchDepth); _msMaxRuns = Math.Max(1, I(m, "maxRuns", _msMaxRuns));
            _msEntrance = JsonUtil.F(m, "entranceChance", _msEntrance); _msRail = JsonUtil.F(m, "railChance", _msRail);
        }
        if (g.TryGetProperty("caverns", out var cvj)) ReadCaverns(cvj);
        ReadOres(g);   // 2026-12-06: the data-driven ore and gem table (CaveOres.cs); when present it replaces "veins" and "gems" placement
        if (g.TryGetProperty("dungeons", out var d))
        {
            _dgChance = JsonUtil.F(d, "chance", _dgChance); _dgYMin = I(d, "yMin", _dgYMin); _dgYMax = Math.Max(_dgYMin, I(d, "yMax", _dgYMax));
            (_dgSizeLo, _dgSizeHi) = Pair(d, "size", _dgSizeLo, _dgSizeHi); (_dgChestLo, _dgChestHi) = Pair(d, "chests", _dgChestLo, _dgChestHi);
            _dgTier = I(d, "chestTier", _dgTier); _dgGuard = I(d, "surfaceGuard", _dgGuard);
        }
        if (g.TryGetProperty("caveSpawners", out var cs)) { _csChance = JsonUtil.F(cs, "chance", _csChance); _csYMax = I(cs, "yMax", _csYMax); }
    }

    // ---------------------------------------------------------------- randomness (deterministic per chunk / region)
    static uint Hash(int a, int b, int c, int d)
    {
        unchecked
        {
            uint h = (uint)_seed * 0x9E3779B1u ^ (uint)a * 0x85EBCA77u ^ (uint)b * 0xC2B2AE3Du ^ (uint)c * 0x27D4EB2Fu ^ (uint)d * 0x165667B1u;
            h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15; return h;
        }
    }
    struct Rng
    {
        uint _s;
        public Rng(uint s) { _s = s == 0 ? 0x1234567u : s; }
        public uint U() { _s ^= _s << 13; _s ^= _s >> 17; _s ^= _s << 5; return _s; }
        public float F() => (U() & 0xffffff) / 16777216f;
        public int I(int lo, int hi) => hi <= lo ? lo : lo + (int)(U() % (uint)(hi - lo + 1));   // inclusive
        public int Count(float expected) { int n = (int)expected; if (F() < expected - n) n++; return n; }
    }

    /// <summary>Improved Perlin noise (about -1..1), one permutation per seed.</summary>
    sealed class Perlin
    {
        readonly int[] _p = new int[512];
        public Perlin(int seed)
        {
            var r = new Random(seed); var a = new int[256]; for (int i = 0; i < 256; i++) a[i] = i;
            for (int i = 255; i > 0; i--) { int j = r.Next(i + 1); (a[i], a[j]) = (a[j], a[i]); }
            for (int i = 0; i < 512; i++) _p[i] = a[i & 255];
        }
        static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);
        static float Lp(float t, float a, float b) => a + t * (b - a);
        static float Grad(int h, float x, float y, float z) { h &= 15; float u = h < 8 ? x : y, v = h < 4 ? y : h == 12 || h == 14 ? x : z; return ((h & 1) == 0 ? u : -u) + ((h & 2) == 0 ? v : -v); }
        public float N(float x, float y, float z)
        {
            int X = (int)MathF.Floor(x), Y = (int)MathF.Floor(y), Z = (int)MathF.Floor(z);
            x -= X; y -= Y; z -= Z; X &= 255; Y &= 255; Z &= 255;
            float u = Fade(x), v = Fade(y), w = Fade(z); var p = _p;
            int A = p[X] + Y, AA = p[A] + Z, AB = p[A + 1] + Z, B = p[X + 1] + Y, BA = p[B] + Z, BB = p[B + 1] + Z;
            return Lp(w, Lp(v, Lp(u, Grad(p[AA], x, y, z), Grad(p[BA], x - 1, y, z)), Lp(u, Grad(p[AB], x, y - 1, z), Grad(p[BB], x - 1, y - 1, z))),
                         Lp(v, Lp(u, Grad(p[AA + 1], x, y, z - 1), Grad(p[BA + 1], x - 1, y, z - 1)), Lp(u, Grad(p[AB + 1], x, y - 1, z - 1), Grad(p[BB + 1], x - 1, y - 1, z - 1))));
        }
    }

    // ---------------------------------------------------------------- where caves must not break through
    /// <summary>A chunk whose surface must stay whole: block structures in it or next to it (towns, castles, bridges, camps, shrines), a town
    /// zone, or near a settlement of the lands or a POI of the home island.</summary>
    static bool ProtectedChunk(int cx, int cz)
    {
        for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++) if (Structures.HasJob(cx + dx, cz + dz)) return true;
        int S = Blocks.Chunk; float m = Blocks.Size, x = (cx + .5f) * S * m, z = (cz + .5f) * S * m, half = S * m * .75f;
        if (TownZones.AtBlock((cx * S) + S / 2, (cz * S) + S / 2) != null) return true;   // (not TownZones.Blocks: that lets admins through, the world must not depend on who looks)
        foreach (var L in Lands.All)
            foreach (var p in L.Places) { float d = new Vector2(p.X - x, p.Z - z).Length(); if (d < p.R + _placeMargin + half) return true; }
        foreach (var p in World.Pois) { float d = new Vector2(p.X - x, p.Z - z).Length(); if (d < p.R + _placeMargin + half) return true; }
        return false;
    }
    static bool Roadish(byte id) => id != 0 && Blocks.Def(id).Key is "path" or "path_rut" or "cobblestone";

    // ---------------------------------------------------------------- the chunk
    /// <summary>Carves and decorates one freshly filled overworld chunk (worker thread). cols = the chunk's columns, index lz * S + lx.</summary>
    public static void Fill(BlockChunk c, OverworldGen g, Col[] cols)
    {
        Load();
        int S = c.S, bedTop = c.MinY + g.BedrockRows;   // first row above the bedrock
        bool prot = ProtectedChunk(c.Cx, c.Cz);
        var spawners = new List<Vector3I>(); var chests = new List<MineSites.ChestSpot>();
        if (_caves) Carve(c, cols, bedTop, prot);
        Caverns(c, cols, bedTop, prot, spawners, chests);   // large open caverns with pillars, a lake, ore walls and chests (CaveCaverns.cs)
        if (_ores.Count > 0) Ores(c, cols, bedTop, _ores, OreLandOf(c)); else Veins(c, cols, bedTop);   // ore and gem rules by depth band, shape, host rock, land, exposure (CaveOres.cs)
        Crystals(c, cols, bedTop);
        if (_ores.Count == 0) Gems(c, cols, bedTop);
        Outcrops(c, cols, bedTop);   // common ores showing on cliff faces
        Mineshafts(c, cols, bedTop, chests, prot);
        Dungeon(c, cols, bedTop, spawners, chests);
        CaveSpawner(c, cols, bedTop, spawners);
        if (!prot) Boat(c, cols, bedTop, chests);
        MineSites.Record(BlockArea.CKey(c.Cx, c.Cz), spawners, chests);
    }

    static bool Stone(byte id) => id == Blocks.Stone || (id == _deepId && id != 0);
    /// <summary>Whether a generated block may be carved out by caves and corridors (ground, not water, lava, bedrock or a structure).</summary>
    static bool Carvable(byte id)
    {
        if (id == 0 || id == Blocks.Bedrock || id == Blocks.Water || id == Blocks.Lava) return false;
        var d = Blocks.Def(id); return d.Solid && d.Shape == "" && d.Breakable;
    }

    /// <summary>Deep stone under data gen.deep.y (dithered over its blend rows): OverworldGen asks this for each stone block.</summary>
    public static byte StoneAt(int x, int y, int z)
    {
        Load();
        if (_deepId == 0 || y >= _deepY) return Blocks.Stone;
        if (y < _deepY - _deepBlend) return _deepId;
        float t = (_deepY - y) / (float)_deepBlend; return (Hash(x, y, z, 91) & 0xffff) / 65536f < t ? _deepId : Blocks.Stone;
    }

    // ---- caves
    static void Carve(BlockChunk c, Col[] cols, int bedTop, bool prot)
    {
        int S = c.S, x0 = c.Cx * S, z0 = c.Cz * S, maxTop = bedTop;
        foreach (var col in cols) maxTop = Math.Max(maxTop, col.Top);
        // the noise on a lattice every 4 blocks (x, z: 0..S; y: bedTop..maxTop), blended per block
        const int St = 4; int nx = S / St + 1, yBase = bedTop - ((bedTop % St) + St) % St, ny = (maxTop - yBase) / St + 2;
        int n = nx * nx * ny; var tA = new float[n]; var tB = new float[n]; var cv = new float[n]; var mk = new float[n];
        float it = 1f / _tScale, ic = 1f / _cScale;
        for (int iy = 0; iy < ny; iy++)
            for (int iz = 0; iz < nx; iz++)
                for (int ix = 0; ix < nx; ix++)
                {
                    float X = x0 + ix * St, Y = yBase + iy * St, Z = z0 + iz * St; int k = (iy * nx + iz) * nx + ix;
                    tA[k] = _noise.N(X * it, Y * it * _tSquash, Z * it);
                    tB[k] = _noise.N(X * it + 311.7f, Y * it * _tSquash + 57.1f, Z * it - 141.3f);
                    cv[k] = _noise.N(X * ic + 911.3f, Y * ic * _cSquash, Z * ic + 433.9f) * .7f + _noise.N(X * ic * 2.3f - 77.7f, Y * ic * 2.3f * _cSquash, Z * ic * 2.3f + 19.1f) * .3f;
                    mk[k] = _noise.N(X * it * .45f - 555.5f, Y * it * .45f, Z * it * .45f + 222.2f);
                }
        float Lerp3(float[] a, int ix, int iy, int iz, float fx, float fy, float fz)
        {
            int k = (iy * nx + iz) * nx + ix, kz = k + nx, ky = k + nx * nx, kyz = ky + nx;
            float a00 = a[k] + (a[k + 1] - a[k]) * fx, a01 = a[kz] + (a[kz + 1] - a[kz]) * fx, a10 = a[ky] + (a[ky + 1] - a[ky]) * fx, a11 = a[kyz] + (a[kyz + 1] - a[kyz]) * fx;
            float b0 = a00 + (a01 - a00) * fz, b1 = a10 + (a11 - a10) * fz; return b0 + (b1 - b0) * fy;
        }
        byte lava = Blocks.Lava, water = Blocks.Water; int lavaTop = bedTop + Math.Max(0, _lava - (bedTop - c.MinY));   // lavaLevel counts from the floor
        for (int lz = 0; lz < S; lz++)
            for (int lx = 0; lx < S; lx++)
            {
                var col = cols[lz * S + lx]; int x = x0 + lx, z = z0 + lz;
                // how near the top the caves may come: protected ground, roads and water keep protectGuard rows; open country surfaceGuard,
                // or none where the entrance noise says a cave may open
                int guard;
                if (prot || col.Water > col.Top || Roadish(col.TopId)) guard = _pGuard;
                else guard = _noise.N(x / _eScale + 71.1f, 13.37f, z / _eScale - 29.3f) > _eThr ? 0 : _sGuard;
                int hi = col.Top - 1 - guard; if (hi < bedTop) continue;
                bool wet = _noise.N(x / _wScale - 401.1f, 3.3f, z / _wScale + 77.7f) > _wThr;
                int wLevel = wet ? _wMin + (int)((_noise.N(x / (_wScale * 3) + 12.5f, 8.8f, z / (_wScale * 3) - 6.5f) * .5f + .5f) * (_wMax - _wMin)) : int.MinValue;
                int ix = lx / St, iz = lz / St; float fx = (lx % St) / (float)St, fz = (lz % St) / (float)St;
                for (int y = bedTop; y <= hi; y++)
                {
                    int yy = y - yBase, iy = yy / St; float fy = (yy % St) / (float)St;
                    float depthTop = col.Top - 1 - y;   // rows under the top block
                    bool cut = false;
                    float m = Lerp3(mk, ix, iy, iz, fx, fy, fz);
                    if (m > -.15f)
                    {
                        float w = _tWidth * Mathf.Clamp((m + .15f) * 3f, 0f, 1f);
                        float a = Lerp3(tA, ix, iy, iz, fx, fy, fz); if (a > -w && a < w) { float b = Lerp3(tB, ix, iy, iz, fx, fy, fz); cut = b > -w && b < w; }
                    }
                    if (!cut)
                    {
                        float thr = _cThr - _cDeep * Mathf.Max(0, -y) + Mathf.Max(0, (_cFade - depthTop) / _cFade) * .45f;
                        cut = Lerp3(cv, ix, iy, iz, fx, fy, fz) > thr;
                    }
                    if (!cut) continue;
                    int i = c.Index(lx, y, lz); if (!Carvable(c.Id[i])) continue;
                    c.Id[i] = y < lavaTop ? lava : y <= wLevel ? water : (byte)0; c.Meta[i] = 0;
                }
            }
    }

    // ---- ores, crystals, gems
    static void Veins(BlockChunk c, Col[] cols, int bedTop)
    {
        int S = c.S;
        for (int vi = 0; vi < _veins.Count; vi++)
        {
            var v = _veins[vi]; var r = new Rng(Hash(c.Cx, c.Cz, 1000 + vi, 3));
            int n = r.Count(v.Per);
            for (int k = 0; k < n; k++)
            {
                int lx = r.I(0, S - 1), lz = r.I(0, S - 1), y = r.I(Math.Max(v.YMin, bedTop), Math.Min(v.YMax, c.MinY + c.H - 1));
                if (y > cols[lz * S + lx].Top - 1 - v.Below) continue;
                for (int s = 0; s < v.Size; s++)
                {
                    int i = c.Index(lx, y, lz); if (Stone(c.Id[i])) c.Id[i] = v.Id;
                    switch (r.I(0, 5))
                    {
                        case 0: if (lx < S - 1) lx++; break; case 1: if (lx > 0) lx--; break;
                        case 2: if (lz < S - 1) lz++; break; case 3: if (lz > 0) lz--; break;
                        case 4: if (y < cols[lz * S + lx].Top - 2 - v.Below) y++; break; default: if (y > bedTop) y--; break;
                    }
                }
            }
        }
    }

    static bool Air(BlockChunk c, int lx, int y, int lz) => lx >= 0 && lz >= 0 && lx < c.S && lz < c.S && c.Has(y) && c.Id[c.Index(lx, y, lz)] == 0;
    static bool Solid(BlockChunk c, int lx, int y, int lz)
    {
        if (lx < 0 || lz < 0 || lx >= c.S || lz >= c.S || !c.Has(y)) return false;
        byte id = c.Id[c.Index(lx, y, lz)]; return id != 0 && Blocks.Def(id).Solid && !Blocks.Def(id).IsFluid;
    }
    static readonly Vector3I[] Six = { new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1) };

    static void Crystals(BlockChunk c, Col[] cols, int bedTop)
    {
        if (_crKinds.Count == 0) return;
        int S = c.S; var r = new Rng(Hash(c.Cx, c.Cz, 2000, 5)); int n = r.Count(_crPer), yLo = bedTop + Math.Max(1, _lava);
        for (int k = 0; k < n; k++)
        {
            byte kind = _crKinds[r.I(0, _crKinds.Count - 1)];
            for (int tries = 0; tries < 14; tries++)
            {
                int lx = r.I(0, S - 1), lz = r.I(0, S - 1), yHi = Math.Min(_crYMax, cols[lz * S + lx].Top - 6); if (yHi <= yLo) continue;
                int y = r.I(yLo, yHi); if (!Air(c, lx, y, lz)) continue;
                bool attached = false; foreach (var d in Six) if (Solid(c, lx + d.X, y + d.Y, lz + d.Z)) { attached = true; break; }
                if (!attached) continue;
                // a cluster: grows from the wall into the air, block by block
                var cl = new List<Vector3I> { new(lx, y, lz) }; c.Id[c.Index(lx, y, lz)] = kind;
                int size = r.I(_crMin, _crMax);
                for (int s = 1, guard = 0; s < size && guard < size * 6; guard++)
                {
                    var from = cl[r.I(0, cl.Count - 1)]; var d = Six[r.I(0, 5)]; var p = from + d;
                    if (!Air(c, p.X, p.Y, p.Z)) continue;
                    c.Id[c.Index(p.X, p.Y, p.Z)] = kind; cl.Add(p); s++;
                }
                break;
            }
        }
    }

    static void Gems(BlockChunk c, Col[] cols, int bedTop)
    {
        if (_gemKinds.Count == 0) return;
        var r = new Rng(Hash(c.Cx, c.Cz, 3000, 7)); if (r.F() >= _gemChance) return;
        float tot = 0; foreach (var (_, w) in _gemKinds) tot += w; if (tot <= 0) return;
        float pick = r.F() * tot; byte id = _gemKinds[^1].id; foreach (var (gid, w) in _gemKinds) { pick -= w; if (pick <= 0) { id = gid; break; } }
        int S = c.S;
        for (int tries = 0; tries < 10; tries++)
        {
            int lx = r.I(0, S - 1), lz = r.I(0, S - 1), yHi = Math.Min(_gemYMax, cols[lz * S + lx].Top - 12); if (yHi <= bedTop) continue;
            int y = r.I(bedTop, yHi), i = c.Index(lx, y, lz);
            if (!Stone(c.Id[i])) continue;
            c.Id[i] = id; return;
        }
    }

    // ---- small spawner rooms and lone cave spawners
    static void Dungeon(BlockChunk c, Col[] cols, int bedTop, List<Vector3I> spawners, List<MineSites.ChestSpot> chests)
    {
        int S = c.S; var r = new Rng(Hash(c.Cx, c.Cz, 4000, 11)); if (r.F() >= _dgChance) return;
        byte sp = Blocks.Id("monster_spawner"), cob = Blocks.Id("cobblestone"), moss = Blocks.Id("mossy_bricks"), chest = Blocks.Id("chest"); if (sp == 0) return;
        if (moss == 0) moss = cob;
        for (int tries = 0; tries < 8; tries++)
        {
            int sx = r.I(_dgSizeLo, _dgSizeHi), sz = r.I(_dgSizeLo, _dgSizeHi), H = 5; if (sx > S || sz > S) return;
            int x0 = r.I(0, S - sx), z0 = r.I(0, S - sz), y0 = r.I(Math.Max(_dgYMin, bedTop + Math.Max(1, _lava)), _dgYMax);
            int minTop = int.MaxValue; bool wet = false;
            for (int z = z0; z < z0 + sz; z++) for (int x = x0; x < x0 + sx; x++) { var cl = cols[z * S + x]; minTop = Math.Min(minTop, cl.Top); wet |= cl.Water > cl.Top; }
            if (wet || y0 + H > minTop - 1 - _dgGuard) continue;   // never under a lake, river or the sea
            // nor through a water pocket or lava: the room clears its inside to air and would leave a dry hole beside standing fluid
            bool fluid = false; for (int y = y0 - 1; y <= y0 + H && !fluid; y++) for (int z = Math.Max(0, z0 - 1); z <= Math.Min(S - 1, z0 + sz) && !fluid; z++) for (int x = Math.Max(0, x0 - 1); x <= Math.Min(S - 1, x0 + sx) && !fluid; x++) { byte id = c.Has(y) ? c.Id[c.Index(x, y, z)] : (byte)0; fluid = id == Blocks.Water || id == Blocks.Lava; }
            if (fluid) continue;
            // it must touch a cave (an air cell inside the box), so it can be found
            int air = 0; for (int y = y0 + 1; y < y0 + H - 1; y++) for (int z = z0 + 1; z < z0 + sz - 1; z++) for (int x = x0 + 1; x < x0 + sx - 1; x++) if (c.Id[c.Index(x, y, z)] == 0) air++;
            int shellAir = 0; for (int y = y0; y < y0 + H; y++) for (int z = z0; z < z0 + sz; z++) for (int x = x0; x < x0 + sx; x++) if ((x == x0 || x == x0 + sx - 1 || z == z0 || z == z0 + sz - 1) && c.Id[c.Index(x, y, z)] == 0) shellAir++;
            if (air + shellAir < 3) continue;
            for (int y = y0; y < y0 + H; y++)
                for (int z = z0; z < z0 + sz; z++)
                    for (int x = x0; x < x0 + sx; x++)
                    {
                        int i = c.Index(x, y, z); bool edge = x == x0 || x == x0 + sx - 1 || z == z0 || z == z0 + sz - 1 || y == y0 || y == y0 + H - 1;
                        if (!edge) { c.Id[i] = 0; c.Meta[i] = 0; continue; }
                        if (y != y0 && c.Id[i] == 0) continue;   // the walls stay open where a cave runs through them
                        c.Id[i] = r.F() < .35f ? moss : cob; c.Meta[i] = 0;
                        if (_dungeonOres.Count > 0) { byte o = DungeonOre(c.Cx * S + x, y, c.Cz * S + z); if (o != 0) c.Id[i] = o; }   // "dungeonOres" set in the walls (CaveOres.cs)
                    }
            int mx = x0 + sx / 2, mz = z0 + sz / 2; c.Id[c.Index(mx, y0 + 1, mz)] = sp; spawners.Add(new Vector3I(c.Cx * S + mx, y0 + 1, c.Cz * S + mz));
            int nc = r.I(_dgChestLo, _dgChestHi);
            for (int k = 0; k < nc && chest != 0; k++)
            {
                // by a wall, facing into the room (meta & 3 = the side the latch faces: 0 +X, 1 -X, 2 +Z, 3 -Z)
                int side = r.I(0, 3); int x, z; byte meta;
                if (side == 0) { x = x0 + 1; z = r.I(z0 + 1, z0 + sz - 2); meta = 0; } else if (side == 1) { x = x0 + sx - 2; z = r.I(z0 + 1, z0 + sz - 2); meta = 1; }
                else if (side == 2) { z = z0 + 1; x = r.I(x0 + 1, x0 + sx - 2); meta = 2; } else { z = z0 + sz - 2; x = r.I(x0 + 1, x0 + sx - 2); meta = 3; }
                int i = c.Index(x, y0 + 1, z); if (c.Id[i] != 0) continue;
                c.Id[i] = chest; c.Meta[i] = meta; chests.Add(new MineSites.ChestSpot(new Vector3I(c.Cx * S + x, y0 + 1, c.Cz * S + z), _dgTier));
            }
            return;
        }
    }

    static void CaveSpawner(BlockChunk c, Col[] cols, int bedTop, List<Vector3I> spawners)
    {
        int S = c.S; var r = new Rng(Hash(c.Cx, c.Cz, 5000, 13)); if (r.F() >= _csChance) return;
        byte sp = Blocks.Id("monster_spawner"); if (sp == 0) return; int yLo = bedTop + Math.Max(1, _lava) + 1;
        for (int tries = 0; tries < 24; tries++)
        {
            int lx = r.I(1, S - 2), lz = r.I(1, S - 2);
            for (int y = Math.Min(_csYMax, cols[lz * S + lx].Top - 10); y > yLo; y--)
            {
                if (!Air(c, lx, y, lz) || !Air(c, lx, y + 1, lz) || !Solid(c, lx, y - 1, lz)) continue;
                c.Id[c.Index(lx, y, lz)] = sp; spawners.Add(new Vector3I(c.Cx * S + lx, y, c.Cz * S + lz)); return;
            }
        }
    }

    // ---- mineshafts: one layout per region of chunks, each chunk lays its share
    // A hub room with corridors that run, turn and branch (data "branchChance", "branchDepth", capped by "maxRuns"); wooden frames, wall
    // torches, plank bridges over holes, rail lines (a dark plank track with plank sleepers: "railChance" per level), loot chests; sometimes a
    // second level lower down ("secondLevelChance", "levelDrop") joined to the first by a laddered shaft under the hub, and sometimes an
    // entrance ("entranceChance"): a laddered 3x3 shaft up to the surface with a log headframe and torches, so a mine can be found from above.
    sealed class Shaft
    {
        public readonly List<(int x0, int y0, int z0, int x1, int y1, int z1)> Carve = new();
        public readonly List<(int x, int y, int z, byte id, int meta, int mode)> Put = new();   // mode 0 always (if carved there), 1 floor bridge (only over a hole), 2 chest, 3 rail (replaces the solid floor)
        public int X0, Z0, X1, Z1;   // bounds of everything (for a quick skip)
        public int HubX, HubY, HubZ, Levels, Runs;
        public int EX = int.MinValue, EZ, EL;   // the surface entrance's column (EX = MinValue: none)
    }
    static readonly ConcurrentDictionary<long, Shaft?> _shafts = new();
    static Shaft? ShaftOf(int rx, int rz)
    {
        long k = BlockArea.CKey(rx, rz);
        if (_shafts.TryGetValue(k, out var have)) return have;
        if (_shafts.Count > 4096) _shafts.Clear();
        var s = MakeShaft(rx, rz); _shafts[k] = s; return s;
    }
    static Shaft? MakeShaft(int rx, int rz)
    {
        Load();
        var r = new Rng(Hash(rx, rz, 6000, 17)); if (r.F() >= _msChance) return null;
        byte planks = Blocks.Id("planks"), dark = Blocks.Id("dark_planks"), fence = Blocks.Id("fence"), torch = Blocks.Id("torch"), log = Blocks.Id("log"), chest = Blocks.Id("chest"), ladder = Blocks.Id("ladder");
        if (planks == 0) return null; if (fence == 0) fence = log; if (dark == 0) dark = planks;
        int S = Blocks.Chunk, RS = _msRegion * S, bx = rx * RS, bz = rz * RS;
        var s = new Shaft { X0 = int.MaxValue, Z0 = int.MaxValue, X1 = int.MinValue, Z1 = int.MinValue };
        void Box(int x0, int y0, int z0, int x1, int y1, int z1)
        {
            if (x0 > x1) (x0, x1) = (x1, x0); if (z0 > z1) (z0, z1) = (z1, z0);
            s.Carve.Add((x0, y0, z0, x1, y1, z1)); s.X0 = Math.Min(s.X0, x0 - 1); s.Z0 = Math.Min(s.Z0, z0 - 1); s.X1 = Math.Max(s.X1, x1 + 1); s.Z1 = Math.Max(s.Z1, z1 + 1);
        }
        int lo = bx - RS + 4, hiB = bx + 2 * RS - 5, loZ = bz - RS + 4, hiZ = bz + 2 * RS - 5;
        // one straight corridor from (px, pz) to (ex, ez) (one of the two axes is equal): 3 wide, 3 high
        void Seg(int px, int pz, int ex, int ez, int L, bool rails, bool chests)
        {
            int dx = Math.Sign(ex - px), dz = Math.Sign(ez - pz), len = Math.Abs(ex - px) + Math.Abs(ez - pz); if (len == 0) return;
            bool alongX = dx != 0;
            if (alongX) Box(px, L, pz - 1, ex, L + 2, pz + 1); else Box(px - 1, L, pz, px + 1, L + 2, ez);
            for (int t = 0; t <= len; t++)
            {
                int x = px + dx * t, z = pz + dz * t;
                // plank bridges where the floor is a hole (a cave, a cavern, a lava lake): mode 1 only fills air or fluid
                for (int w = -1; w <= 1; w++) s.Put.Add(alongX ? (x, L - 1, z + w, planks, 0, 1) : (x + w, L - 1, z, planks, 0, 1));
                if (rails)
                {   // the track: a dark plank line down the middle, plank sleepers every other block (only into the solid floor or a bridge)
                    s.Put.Add((x, L - 1, z, dark, 0, 3));
                    if ((t & 1) == 0) for (int w = -1; w <= 1; w += 2) s.Put.Add(alongX ? (x, L - 1, z + w, planks, 0, 3) : (x + w, L - 1, z, planks, 0, 3));
                }
                if (t > 1 && t < len - 1 && t % _msSupport == 0)
                {
                    // a wooden frame: two posts and a beam
                    for (int h = 0; h < 2; h++)
                    {
                        s.Put.Add(alongX ? (x, L + h, z - 1, fence, 0, 0) : (x - 1, L + h, z, fence, 0, 0));
                        s.Put.Add(alongX ? (x, L + h, z + 1, fence, 0, 0) : (x + 1, L + h, z, fence, 0, 0));
                    }
                    for (int w = -1; w <= 1; w++) s.Put.Add(alongX ? (x, L + 2, z + w, planks, 0, 0) : (x + w, L + 2, z, planks, 0, 0));
                }
                if (torch != 0 && t % _msTorch == _msTorch / 2 && t > 0 && t < len)
                {
                    // on the wall: a torch on the corridor's edge, leaning out from the wall beside it (meta 1 + wall side: 0 +X, 1 -X, 2 +Z, 3 -Z)
                    bool left = ((t / _msTorch) & 1) == 0;
                    if (alongX) s.Put.Add((x, L + 1, z + (left ? 1 : -1), torch, (byte)(left ? 3 : 4), 0));
                    else s.Put.Add((x + (left ? 1 : -1), L + 1, z, torch, (byte)(left ? 1 : 2), 0));
                }
            }
            if (chests && chest != 0 && r.F() < _msChest && len >= 5)
            {
                int t = r.I(2, Math.Max(2, len - 2)); if (t % _msSupport == 0) t++;
                int x = px + dx * t, z = pz + dz * t; bool left = r.F() < .5f;
                // against a side wall, the latch facing into the corridor
                if (alongX) s.Put.Add((x, L, z + (left ? 1 : -1), chest, (byte)(left ? 3 : 2), 2));
                else s.Put.Add((x + (left ? 1 : -1), L, z, chest, (byte)(left ? 1 : 0), 2));
            }
            Box(ex - 1, L, ez - 1, ex + 1, L + 2, ez + 1);   // a little junction where it ends or turns
        }
        int hx = bx + r.I(RS / 4, RS - RS / 4), hz = bz + r.I(RS / 4, RS - RS / 4), L0 = r.I(_msYMin, _msYMax);
        s.HubX = hx; s.HubZ = hz; s.HubY = L0;
        int levels = r.F() < _msLevel2 ? 2 : 1, runsLeft = _msMaxRuns, Lup = L0;
        var queue = new List<(int x, int z, int dir, int runs, int depth)>();
        for (int lv = 0; lv < levels; lv++)
        {
            int L = lv == 0 ? L0 : Lup - r.I(_msDropLo, _msDropHi);
            if (L < Blocks.MinY + 6) break;
            s.Levels = lv + 1;
            Box(hx - 3, L, hz - 3, hx + 3, L + 3, hz + 3);   // the hub: a wider room the corridors leave from
            if (torch != 0) { s.Put.Add((hx, L + 2, hz + 3, torch, 3, 0)); s.Put.Add((hx, L + 2, hz - 3, torch, 4, 0)); }
            for (int cx = -3; cx <= 3; cx += 6) for (int cz = -3; cz <= 3; cz += 6) for (int h = 0; h < 3; h++) s.Put.Add((hx + cx, L + h, hz + cz, log != 0 ? log : planks, 0, 0));   // corner posts
            if (lv > 0)
            {   // the shaft down from the level above: 3x3 through its floor, a ladder on the -Z side (a plank backing in the lower hub), a rail round the hole above
                Box(hx - 1, L, hz - 1, hx + 1, Lup - 1, hz + 1);
                if (ladder != 0) for (int y = L; y <= Lup - 1; y++) s.Put.Add((hx, y, hz - 1, ladder, 3, 0));
                for (int y = L; y <= L + 3; y++) s.Put.Add((hx, y, hz - 2, planks, 0, 0));
                for (int x = -2; x <= 2; x++) for (int z = -2; z <= 2; z++)
                    if ((Math.Abs(x) == 2 || Math.Abs(z) == 2) && !(x == 0 && z == -2)) s.Put.Add((hx + x, Lup, hz + z, fence, 0, 0));
            }
            bool rails = r.F() < _msRail;
            int count = r.I(_msCountLo, _msCountHi); queue.Clear();
            for (int ci = 0; ci < count; ci++) queue.Add((hx, hz, r.I(0, 3), r.I(_msRunsLo, _msRunsHi), 0));
            for (int qi = 0; qi < queue.Count && runsLeft > 0; qi++)
            {
                var (px, pz, dir, runs, depth) = queue[qi];
                for (int run = 0; run < runs && runsLeft > 0; run++)
                {
                    var (dx, dz) = dir switch { 0 => (1, 0), 1 => (-1, 0), 2 => (0, 1), _ => (0, -1) };
                    int len = r.I(_msLenLo, _msLenHi), ex = Math.Clamp(px + dx * len, lo, hiB), ez = Math.Clamp(pz + dz * len, loZ, hiZ);
                    len = Math.Abs(ex - px) + Math.Abs(ez - pz); if (len < 4) break;
                    Seg(px, pz, ex, ez, L, rails, true); runsLeft--; s.Runs++;
                    // a side branch from part way along (fewer, shorter, the deeper the branching)
                    if (depth < _msBranchDepth && len >= 8 && r.F() < _msBranch / (1 + depth))
                    {
                        int t = r.I(3, len - 3);
                        queue.Add((px + dx * t, pz + dz * t, dx != 0 ? (r.F() < .5f ? 2 : 3) : (r.F() < .5f ? 0 : 1), r.I(1, 2), depth + 1));
                    }
                    px = ex; pz = ez;
                    dir = dir < 2 ? (r.F() < .5f ? 2 : 3) : (r.F() < .5f ? 0 : 1);   // turn left or right
                }
            }
            Lup = L;
        }
        // the entrance: east or west of the hub, its 5x5 headframe inside one chunk (laid when that chunk is made, CaveGen.Entrance)
        if (r.F() < _msEntrance)
        {
            int sgn = r.F() < .5f ? 1 : -1, tx = hx + sgn * r.I(12, 20), tz = hz + r.I(-8, 8);
            int cx = FloorDiv(tx, S), cz = FloorDiv(tz, S);
            int ex = cx * S + Math.Clamp(tx - cx * S, 3, S - 4), ez = cz * S + Math.Clamp(tz - cz * S, 3, S - 4);
            if (Math.Abs(ex - hx) >= 6)
            {
                Seg(hx, hz, hx, ez, L0, false, false);       // along Z from the hub first,
                Seg(hx, ez, ex, ez, L0, false, false);       // then along X: the corridor comes in from the side, clear of the ladder's wall (-Z)
                s.EX = ex; s.EZ = ez; s.EL = L0;
                s.X0 = Math.Min(s.X0, ex - 3); s.X1 = Math.Max(s.X1, ex + 3); s.Z0 = Math.Min(s.Z0, ez - 3); s.Z1 = Math.Max(s.Z1, ez + 3);
            }
        }
        return s;
    }

    static void Mineshafts(BlockChunk c, Col[] cols, int bedTop, List<MineSites.ChestSpot> chests, bool prot)
    {
        int S = c.S, x0 = c.Cx * S, z0 = c.Cz * S, x1 = x0 + S - 1, z1 = z0 + S - 1, RS = _msRegion * S;
        int rx0 = FloorDiv(x0, RS), rz0 = FloorDiv(z0, RS); byte torchId = Blocks.Id("torch"), planksId = Blocks.Id("planks");
        bool CanCarve(int x, int y, int z)
        {
            int lx = x - x0, lz = z - z0; if (y <= bedTop) return false;
            return y < cols[lz * S + lx].Top - 1 - _msGuard;
        }
        HashSet<long>? carved = null;
        for (int rz = rz0 - 1; rz <= rz0 + 1; rz++)
            for (int rx = rx0 - 1; rx <= rx0 + 1; rx++)
            {
                var s = ShaftOf(rx, rz); if (s == null || s.X1 < x0 || s.X0 > x1 || s.Z1 < z0 || s.Z0 > z1) continue;
                carved ??= new HashSet<long>(); carved.Clear();
                foreach (var (bx0, by0, bz0, bx1, by1, bz1) in s.Carve)
                {
                    if (bx1 < x0 || bx0 > x1 || bz1 < z0 || bz0 > z1) continue;
                    for (int z = Math.Max(bz0, z0); z <= Math.Min(bz1, z1); z++)
                        for (int x = Math.Max(bx0, x0); x <= Math.Min(bx1, x1); x++)
                            for (int y = by0; y <= by1; y++)
                            {
                                if (!c.Has(y) || !CanCarve(x, y, z)) continue;
                                int i = c.Index(x - x0, y, z - z0); byte id = c.Id[i];
                                if (id == Blocks.Bedrock) continue;
                                if (id != 0 && !Carvable(id) && !Blocks.Def(id).IsFluid) continue;
                                c.Id[i] = 0; c.Meta[i] = 0; carved.Add(BlockArea.BKey(x, y, z));
                            }
                }
                if (_ores.Count > 0 && _msOre > 0) ShaftWalls(c, s, bedTop);   // ore-rich walls from the same table as caverns (CaveOres.cs)
                foreach (var (x, y, z, id, meta, mode) in s.Put)
                {
                    if (x < x0 || x > x1 || z < z0 || z > z1 || !c.Has(y) || y <= bedTop - 1) continue;
                    int i = c.Index(x - x0, y, z - z0); byte cur = c.Id[i];
                    if (mode == 1)
                    {   // a bridge plank only over a hole (air or fluid), never into the ground or another structure
                        if (y < bedTop || !CanCarve(x, y + 1, z)) continue;
                        if (cur == 0 || Blocks.Def(cur).IsFluid) { c.Id[i] = id; c.Meta[i] = (byte)meta; }
                        continue;
                    }
                    if (mode == 3)
                    {   // the rail line: into the solid floor (or a bridge plank) of a corridor this shaft carved
                        if (y < bedTop || cur == 0 || Blocks.Def(cur).IsFluid || !carved.Contains(BlockArea.BKey(x, y + 1, z))) continue;
                        if (cur != planksId && !Carvable(cur)) continue;
                        c.Id[i] = id; c.Meta[i] = (byte)meta; continue;
                    }
                    if (cur != 0 && !carved.Contains(BlockArea.BKey(x, y, z))) continue;   // only into what this shaft carved (or open cave air)
                    if (!CanCarve(x, y, z)) continue;
                    if (mode == 2 && !Solid(c, x - x0, y - 1, z - z0)) continue;   // a chest needs a floor
                    if (id == torchId && !Solid(c, x - x0 + (meta == 1 ? 1 : meta == 2 ? -1 : 0), y, z - z0 + (meta == 3 ? 1 : meta == 4 ? -1 : 0))) continue;   // a wall torch needs its wall
                    c.Id[i] = id; c.Meta[i] = (byte)meta;
                    if (mode == 2) chests.Add(new MineSites.ChestSpot(new Vector3I(x, y, z), _msTier));
                }
                if (s.EX >= x0 && s.EX <= x1 && s.EZ >= z0 && s.EZ <= z1) Entrance(c, cols, s, bedTop, prot);
            }
    }

    /// <summary>
    /// A mineshaft's way in from the surface (in the chunk that holds its column): a 3x3 shaft from the corridor up through the ground, a
    /// ladder on its -Z wall, a fence round the hole (open where the ladder comes out), log posts at the corners with a plank frame on top and
    /// torches. Skipped where the surface must stay whole (structures, towns), under water, on roads or on a steep slope.
    /// </summary>
    static void Entrance(BlockChunk c, Col[] cols, Shaft s, int bedTop, bool prot)
    {
        if (prot) return;
        int S = c.S, lx = s.EX - c.Cx * S, lz = s.EZ - c.Cz * S; if (lx < 2 || lz < 2 || lx > S - 3 || lz > S - 3) return;
        int mn = int.MaxValue, mx = int.MinValue;
        for (int dz = -2; dz <= 2; dz++) for (int dx = -2; dx <= 2; dx++)
        {
            var cl = cols[(lz + dz) * S + lx + dx]; if (cl.Water > cl.Top || Roadish(cl.TopId)) return;
            mn = Math.Min(mn, cl.Top); mx = Math.Max(mx, cl.Top);
        }
        if (mx - mn > 3 || mn - 2 <= s.EL + 3 || mx + 7 >= c.MinY + c.H) return;
        byte log = Blocks.Id("log"), planks = Blocks.Id("planks"), fence = Blocks.Id("fence"), ladder = Blocks.Id("ladder"), torch = Blocks.Id("torch");
        if (fence == 0) fence = log; if (log == 0) log = planks;
        void Set(int x, int y, int z, byte id, byte meta = 0) { if (id == 0 || !c.Has(y) || y <= bedTop) return; int i = c.Index(x, y, z); c.Id[i] = id; c.Meta[i] = meta; }
        // the shaft, from the corridor's level up to the surface
        for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++)
        {
            int top = cols[(lz + dz) * S + lx + dx].Top;
            for (int y = s.EL; y < top + 4; y++)
            {
                if (!c.Has(y) || y <= bedTop) continue; int i = c.Index(lx + dx, y, lz + dz); byte id = c.Id[i];
                if (id == 0 || id == Blocks.Bedrock || (id != 0 && !Carvable(id) && !Blocks.Def(id).IsFluid && Blocks.Def(id).Solid)) continue;
                c.Id[i] = 0; c.Meta[i] = 0;
            }
        }
        // the ladder against the -Z wall, up to the ground beside the hole
        int exitTop = cols[(lz - 2) * S + lx].Top;
        for (int y = s.EL; y < exitTop; y++) Set(lx, y, lz - 1, ladder, 3);
        // fence ring and the headframe
        int frame = mx + 4;
        for (int dz = -2; dz <= 2; dz++) for (int dx = -2; dx <= 2; dx++)
        {
            if (Math.Abs(dx) != 2 && Math.Abs(dz) != 2) continue;
            int top = cols[(lz + dz) * S + lx + dx].Top;
            bool corner = Math.Abs(dx) == 2 && Math.Abs(dz) == 2;
            if (corner) { for (int y = top; y < frame; y++) Set(lx + dx, y, lz + dz, log); }
            else if (!(dx == 0 && dz == -2)) Set(lx + dx, top, lz + dz, fence);
            Set(lx + dx, frame, lz + dz, planks);
            if (corner && torch != 0) Set(lx + dx, frame + 1, lz + dz, torch, 0);
        }
        Set(lx, frame, lz, log);   // the winding beam across the middle
        Set(lx - 1, frame, lz, log); Set(lx + 1, frame, lz, log);
        if (frame + 2 > c.Top) c.Top = frame + 2;
    }

    /// <summary>Dev: the nearest mineshafts round a block column (hub and entrance), for "/underground".</summary>
    public static List<(int x, int y, int z, int ex, int ez, int levels, int runs)> ShaftsNear(int bx, int bz, int regions)
    {
        Load(); var l = new List<(int, int, int, int, int, int, int)>(); int RS = _msRegion * Blocks.Chunk, rx0 = FloorDiv(bx, RS), rz0 = FloorDiv(bz, RS);
        for (int rz = rz0 - regions; rz <= rz0 + regions; rz++) for (int rx = rx0 - regions; rx <= rx0 + regions; rx++)
            if (ShaftOf(rx, rz) is { } s) l.Add((s.HubX, s.HubY, s.HubZ, s.EX, s.EZ, s.Levels, s.Runs));
        l.Sort((a, b) => ((a.Item1 - bx) * (a.Item1 - bx) + (a.Item3 - bz) * (a.Item3 - bz)).CompareTo((b.Item1 - bx) * (b.Item1 - bx) + (b.Item3 - bz) * (b.Item3 - bz)));
        return l;
    }
    static int FloorDiv(int v, int d) => v >= 0 ? v / d : -((-v + d - 1) / d);

    // ---- boats on the open sea
    static void Boat(BlockChunk c, Col[] cols, int bedTop, List<MineSites.ChestSpot> chests)
    {
        int S = c.S; if (S < 14) return;
        var r = new Rng(Hash(c.Cx, c.Cz, 7000, 19)); if (r.F() >= _boatChance) return;
        var mid = cols[(S / 2) * S + S / 2];
        if (mid.Water - mid.Top < _boatDepth || mid.Water > 2) return;   // open sea only (the sea surface is row 0..1), deep enough
        bool alongX = r.F() < .5f; const int Lb = 11; int a0 = (S - Lb) / 2, b0 = S / 2;
        foreach (int t in new[] { 0, Lb - 1 }) foreach (int w in new[] { -2, 2 })
        {
            int lx = alongX ? a0 + t : b0 + w, lz = alongX ? b0 + w : a0 + t; var cl = cols[lz * S + lx];
            if (cl.Water - cl.Top < _boatEdge) return;
        }
        bool wreck = r.F() < _boatWreck;
        byte planks = Blocks.Id("planks"), dark = Blocks.Id("dark_planks"), log = Blocks.Id("log"), fence = Blocks.Id("fence"), chest = Blocks.Id("chest");
        byte[] sails = { Blocks.Id("cloth_tan"), Blocks.Id("cloth_red"), Blocks.Id("cloth_blue") }; byte sail = sails[r.I(0, 2)];
        if (planks == 0) return; if (dark == 0) dark = planks;
        // floating: the deck is the top water row; sunk: the hull sits on the sea bed
        int yd = wreck ? mid.Top + 1 : mid.Water - 1;
        if (yd - 1 <= bedTop || yd + 8 >= c.MinY + c.H) return;
        int HW(int t) => t == Lb - 1 ? 0 : t == Lb - 2 ? 1 : t == 0 ? 1 : 2;   // the bow at the far end, a narrower stern
        void Put(int t, int w, int y, byte id, byte meta = 0, bool holes = true)
        {
            if (id == 0 || (wreck && holes && r.F() < .28f)) return;
            int lx = alongX ? a0 + t : b0 + w, lz = alongX ? b0 + w : a0 + t; if (lx < 0 || lz < 0 || lx >= S || lz >= S || !c.Has(y) || y <= bedTop) return;
            int i = c.Index(lx, y, lz); c.Id[i] = id; c.Meta[i] = meta;
        }
        for (int t = 0; t < Lb; t++)
        {
            int hw = HW(t);
            for (int w = -hw; w <= hw; w++)
            {
                if (t > 0 && t < Lb - 1 && Math.Abs(w) <= hw - 1) Put(t, w, yd - 1, dark);   // the hull's bottom
                Put(t, w, yd, Math.Abs(w) == hw || t == 0 || t == Lb - 1 ? dark : planks);     // the deck
                if (Math.Abs(w) == hw || t == 0 || t == Lb - 1) { Put(t, w, yd + 1, dark); if (!wreck && fence != 0 && t < Lb - 1) Put(t, w, yd + 2, fence); }   // the gunwale and its rail
            }
        }
        int mt = Lb / 2, mastH = wreck ? r.I(1, 3) : 7;
        for (int h = 1; h <= mastH; h++) Put(mt, 0, yd + h, log, 0, false);
        if (!wreck && sail != 0) for (int h = 3; h <= 6; h++) for (int w = -2; w <= 2; w++) Put(mt + 1, w, yd + h, sail, 0, false);
        if (chest != 0)
        {
            int lx = alongX ? a0 + 1 : b0, lz = alongX ? b0 : a0 + 1, y = yd + 1;
            if (c.Has(y)) { int i = c.Index(lx, y, lz); c.Id[i] = chest; c.Meta[i] = (byte)(alongX ? 0 : 2); chests.Add(new MineSites.ChestSpot(new Vector3I(c.Cx * S + lx, y, c.Cz * S + lz), _boatTier + (wreck ? 1 : 0))); }
        }
        if (yd + mastH + 1 > c.Top) c.Top = yd + mastH + 1;
    }
}
