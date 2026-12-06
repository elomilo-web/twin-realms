using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Large caverns (2026-12-06; data/blocks_mining.json "gen"."caverns"): now and then a region of chunks holds one big open cave deep down,
/// a dome over a bowl-shaped floor with a wobbly outline, stone pillars that flare where they meet floor and roof, often an underground
/// lake of water or lava, ore-rich walls, crystals hanging from the roof, loot chests (MineSites chest spots: filled when the chunk is shown)
/// with a torch beside each, and sometimes a monster spawner in the middle. The layout is made once per region from the seed and cached;
/// each chunk carves its own share on the worker thread (OverworldGen.Fill -> CaveGen.Fill), so it is the same on every machine.
/// </summary>
public static partial class CaveGen
{
    sealed class Cavern
    {
        public int X, Y, Z, Rx, Rz, H; public float Wob;
        public readonly List<(int x, int z, float r)> Pillars = new();
        public bool HasLake, Lava; public int LakeX, LakeZ, LakeR, LakeDepth;
        public readonly List<(int x, int z)> Chests = new(), Crystals = new();
        public bool Spawner; public int X0, Z0, X1, Z1;
    }
    static bool _cvOn = true;
    static int _cvRegion = 5, _cvYMin = -58, _cvYMax = -30, _cvRLo = 16, _cvRHi = 28, _cvHLo = 10, _cvHHi = 17, _cvPLo = 3, _cvPHi = 7, _cvLakeDLo = 2, _cvLakeDHi = 4,
               _cvChLo = 1, _cvChHi = 3, _cvTier = 2, _cvGuard = 12, _cvCrLo = 4, _cvCrHi = 10;
    static float _cvChance = .35f, _cvLake = .6f, _cvLava = .35f, _cvOre = .12f, _cvSpawner = .4f, _cvWob = .25f;
    static readonly List<(byte id, int yMax, float w)> _cvOres = new();
    static readonly ConcurrentDictionary<long, Cavern?> _caverns = new();

    static void ReadCaverns(JsonElement v)
    {
        _cvOn = !(v.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.False);
        _cvRegion = Math.Max(3, I(v, "region", _cvRegion)); _cvChance = JsonUtil.F(v, "chance", _cvChance);
        _cvYMin = I(v, "yMin", _cvYMin); _cvYMax = Math.Max(_cvYMin, I(v, "yMax", _cvYMax));
        (_cvRLo, _cvRHi) = Pair(v, "radius", _cvRLo, _cvRHi); _cvRHi = Math.Min(_cvRHi, _cvRegion * Blocks.Chunk / 2);   // never wider than a region (Fill looks one region round)
        (_cvHLo, _cvHHi) = Pair(v, "height", _cvHLo, _cvHHi); (_cvPLo, _cvPHi) = Pair(v, "pillars", _cvPLo, _cvPHi);
        _cvLake = JsonUtil.F(v, "lakeChance", _cvLake); _cvLava = JsonUtil.F(v, "lavaShare", _cvLava); (_cvLakeDLo, _cvLakeDHi) = Pair(v, "lakeDepth", _cvLakeDLo, _cvLakeDHi);
        (_cvChLo, _cvChHi) = Pair(v, "chests", _cvChLo, _cvChHi); _cvTier = I(v, "chestTier", _cvTier); _cvGuard = I(v, "surfaceGuard", _cvGuard);
        (_cvCrLo, _cvCrHi) = Pair(v, "crystals", _cvCrLo, _cvCrHi); _cvOre = JsonUtil.F(v, "oreChance", _cvOre); _cvSpawner = JsonUtil.F(v, "spawnerChance", _cvSpawner);
        _cvWob = JsonUtil.F(v, "wobble", _cvWob);
        _cvOres.Clear();
        if (v.TryGetProperty("ores", out var os) && os.ValueKind == JsonValueKind.Array)
            foreach (var o in os.EnumerateArray())
            {   // [block, yMax, weight]
                if (o.ValueKind != JsonValueKind.Array || o.GetArrayLength() < 2) continue; string k = o[0].GetString() ?? "";
                if (!Blocks.Exists(k)) continue;
                _cvOres.Add((Blocks.Id(k), o[1].GetInt32(), o.GetArrayLength() > 2 ? o[2].GetSingle() : 1f));
            }
    }

    static Cavern? CavernOf(int rx, int rz)
    {
        long k = BlockArea.CKey(rx, rz);
        if (_caverns.TryGetValue(k, out var have)) return have;
        if (_caverns.Count > 4096) _caverns.Clear();
        var v = MakeCavern(rx, rz); _caverns[k] = v; return v;
    }
    static Cavern? MakeCavern(int rx, int rz)
    {
        Load();
        var r = new Rng(Hash(rx, rz, 8000, 23)); if (r.F() >= _cvChance) return null;
        int RS = _cvRegion * Blocks.Chunk;
        var v = new Cavern { Rx = r.I(_cvRLo, _cvRHi), Rz = r.I(_cvRLo, _cvRHi), H = r.I(_cvHLo, _cvHHi), Y = r.I(_cvYMin, _cvYMax), Wob = _cvWob };
        v.X = rx * RS + RS / 2 + r.I(-RS / 5, RS / 5); v.Z = rz * RS + RS / 2 + r.I(-RS / 5, RS / 5);
        if (v.Y - _cvLakeDHi - 2 < Blocks.MinY + 4) v.Y = Blocks.MinY + 4 + _cvLakeDHi + 2;
        if (r.F() < _cvLake)
        {
            v.HasLake = true; v.Lava = r.F() < _cvLava; v.LakeDepth = r.I(_cvLakeDLo, _cvLakeDHi);
            v.LakeR = Math.Max(4, (int)(Math.Min(v.Rx, v.Rz) * (.3f + .2f * r.F())));
            float a = r.F() * Mathf.Tau, d = r.F() * .35f; v.LakeX = v.X + (int)(Mathf.Cos(a) * d * v.Rx); v.LakeZ = v.Z + (int)(Mathf.Sin(a) * d * v.Rz);
        }
        bool Wet(int x, int z, int pad) => v.HasLake && (x - v.LakeX) * (x - v.LakeX) + (z - v.LakeZ) * (z - v.LakeZ) < (v.LakeR + pad) * (v.LakeR + pad);
        int np = r.I(_cvPLo, _cvPHi);
        for (int i = 0, t = 0; i < np && t < np * 8; t++)
        {
            float a = r.F() * Mathf.Tau, d = .25f + r.F() * .45f; int px = v.X + (int)(Mathf.Cos(a) * d * v.Rx), pz = v.Z + (int)(Mathf.Sin(a) * d * v.Rz);
            if (Wet(px, pz, 3)) continue;
            bool near = false; foreach (var p in v.Pillars) if ((p.x - px) * (p.x - px) + (p.z - pz) * (p.z - pz) < 49) { near = true; break; }
            if (near) continue;
            v.Pillars.Add((px, pz, 1.2f + r.F() * 1.3f)); i++;
        }
        int nc = r.I(_cvChLo, _cvChHi);
        for (int i = 0, t = 0; i < nc && t < nc * 10; t++)
        {
            float a = r.F() * Mathf.Tau, d = .3f + r.F() * .45f; int cx = v.X + (int)(Mathf.Cos(a) * d * v.Rx), cz = v.Z + (int)(Mathf.Sin(a) * d * v.Rz);
            if (Wet(cx, cz, 2)) continue;
            bool bad = false; foreach (var p in v.Pillars) if ((p.x - cx) * (p.x - cx) + (p.z - cz) * (p.z - cz) < (p.r + 4) * (p.r + 4)) { bad = true; break; }
            if (bad) continue;
            v.Chests.Add((cx, cz)); i++;
        }
        int ncr = r.I(_cvCrLo, _cvCrHi);
        for (int i = 0; i < ncr; i++) { float a = r.F() * Mathf.Tau, d = r.F() * .6f; v.Crystals.Add((v.X + (int)(Mathf.Cos(a) * d * v.Rx), v.Z + (int)(Mathf.Sin(a) * d * v.Rz))); }
        v.Spawner = r.F() < _cvSpawner && !Wet(v.X, v.Z, 3);
        int ext = (int)(Math.Max(v.Rx, v.Rz) * (1 + v.Wob)) + 3;
        v.X0 = v.X - ext; v.X1 = v.X + ext; v.Z0 = v.Z - ext; v.Z1 = v.Z + ext;
        return v;
    }

    /// <summary>How far out a column is (0 at the centre, 1 at the wall), with the outline's wobble.</summary>
    static float CavNorm(Cavern v, int x, int z)
    {
        float dx = (x - v.X) / (float)v.Rx, dz = (z - v.Z) / (float)v.Rz, d = dx * dx + dz * dz;
        return d * (1f + v.Wob * _noise.N(x * .07f + 41.3f, v.Y * .05f, z * .07f - 17.9f));
    }
    static int CavFloor(Cavern v, float d) => v.Y + (int)(d * d * 4f);                                   // a bowl: rises toward the walls
    static int CavCeil(Cavern v, float d) => v.Y + 2 + (int)((v.H - 2) * MathF.Sqrt(Math.Max(0f, 1f - d)));   // a dome
    static int LakeDepthAt(Cavern v, int x, int z)
    {
        if (!v.HasLake) return 0; float q = ((x - v.LakeX) * (x - v.LakeX) + (z - v.LakeZ) * (z - v.LakeZ)) / (float)(v.LakeR * v.LakeR); if (q >= 1f) return 0;
        return Math.Max(1, (int)MathF.Round(v.LakeDepth * (1f - q)));
    }
    static bool InPillar(Cavern v, int x, int z, int y, int f, int ce)
    {
        foreach (var p in v.Pillars)
        {
            float flare = Math.Max(0, 3 - (y - f)) * .7f + Math.Max(0, 3 - (ce - 1 - y)) * .7f, rr = p.r + flare;
            float dx = x - p.x, dz = z - p.z; if (dx * dx + dz * dz <= rr * rr) return true;
        }
        return false;
    }
    static byte CavOre(int x, int y, int z)
    {
        float tot = 0; foreach (var o in _cvOres) if (y <= o.yMax) tot += o.w; if (tot <= 0) return 0;
        float pick = (Hash(x, y, z, 8200) & 0xffff) / 65536f * tot;
        foreach (var o in _cvOres) { if (y > o.yMax) continue; pick -= o.w; if (pick <= 0) return o.id; }
        return 0;
    }

    static void Caverns(BlockChunk c, Col[] cols, int bedTop, bool prot, List<Vector3I> spawners, List<MineSites.ChestSpot> chests)
    {
        if (!_cvOn || _cvChance <= 0) return;
        int S = c.S, x0 = c.Cx * S, z0 = c.Cz * S, x1 = x0 + S - 1, z1 = z0 + S - 1, RS = _cvRegion * S, rx0 = FloorDiv(x0, RS), rz0 = FloorDiv(z0, RS);
        int guard = prot ? Math.Max(_cvGuard, _pGuard) : _cvGuard; string land = OreLandOf(c);
        for (int rz = rz0 - 1; rz <= rz0 + 1; rz++)
            for (int rx = rx0 - 1; rx <= rx0 + 1; rx++)
            {
                var v = CavernOf(rx, rz); if (v == null || v.X1 < x0 || v.X0 > x1 || v.Z1 < z0 || v.Z0 > z1) continue;
                byte fluid = v.Lava ? Blocks.Lava : Blocks.Water; bool any = false;
                // ---- carve: air between the floor and the dome, fluid in the lake's bowl, stone pillars
                for (int lz = 0; lz < S; lz++)
                    for (int lx = 0; lx < S; lx++)
                    {
                        int x = x0 + lx, z = z0 + lz; float d = CavNorm(v, x, z); if (d >= 1f) continue;
                        int lim = cols[lz * S + lx].Top - 1 - guard, f = CavFloor(v, d), ce = CavCeil(v, d), dep = LakeDepthAt(v, x, z);
                        if (dep > 0) f = v.Y;
                        for (int y = Math.Max(f - dep, bedTop + 1); y < ce && y < lim; y++)
                        {
                            if (!c.Has(y)) continue; int i = c.Index(lx, y, lz); byte id = c.Id[i];
                            if (id == Blocks.Bedrock || (id != 0 && !Carvable(id) && !Blocks.Def(id).IsFluid)) continue;
                            if (dep == 0 && InPillar(v, x, z, y, f, ce)) { c.Id[i] = StoneAt(x, y, z); c.Meta[i] = 0; continue; }
                            c.Id[i] = y < f ? fluid : (byte)0; c.Meta[i] = 0; any = true;
                        }
                        if (dep > 0)
                        {   // the lake keeps a stone bed, whatever cave ran under it
                            int yb = f - dep - 1; if (yb > bedTop && c.Has(yb)) { int i = c.Index(lx, yb, lz); if (c.Id[i] == 0 || (c.Id[i] != fluid && Blocks.Def(c.Id[i]).IsFluid)) c.Id[i] = StoneAt(x, yb, z); }
                        }
                    }
                if (!any) continue;
                // ---- ore-rich walls: stone touching the cavern's air turns to ore now and then (by depth, data "ores")
                if ((_ores.Count > 0 || _cvOres.Count > 0) && _cvOre > 0)
                    for (int lz = 0; lz < S; lz++)
                        for (int lx = 0; lx < S; lx++)
                        {
                            int x = x0 + lx, z = z0 + lz; float d = CavNorm(v, x, z); if (d >= 1f) continue;
                            int f = CavFloor(v, d), ce = CavCeil(v, d);
                            for (int y = f; y <= ce; y++)
                            {
                                if (!Air(c, lx, y, lz)) continue;
                                foreach (var o in Six)
                                {
                                    int nx = lx + o.X, ny = y + o.Y, nz = lz + o.Z;
                                    if (nx < 0 || nz < 0 || nx >= S || nz >= S || !c.Has(ny) || ny <= bedTop) continue;
                                    int i = c.Index(nx, ny, nz); if (!Stone(c.Id[i])) continue;
                                    if ((Hash(x0 + nx, ny, z0 + nz, 8100) & 0xffff) / 65536f >= _cvOre) continue;
                                    byte ore = _ores.Count > 0 ? WallOre(x0 + nx, ny, z0 + nz, land, c.Id[i]) : CavOre(x0 + nx, ny, z0 + nz); if (ore != 0) c.Id[i] = ore;   // the ore table's "wall" weights (CaveOres.cs)
                                }
                            }
                        }
                // ---- crystals hanging from the roof
                if (_crKinds.Count > 0)
                    foreach (var (cx, cz) in v.Crystals)
                    {
                        if (cx < x0 || cx > x1 || cz < z0 || cz > z1) continue; int lx = cx - x0, lz = cz - z0;
                        float d = CavNorm(v, cx, cz); if (d >= 1f) continue; int ce = CavCeil(v, d);
                        byte kind = _crKinds[(int)(Hash(cx, cz, v.Y, 8300) % (uint)_crKinds.Count)];
                        for (int y = ce - 1, n = 0; y > ce - 4 && n < 3; y--, n++) { if (!Air(c, lx, y, lz)) break; if (n == 0 && !Solid(c, lx, y + 1, lz)) break; c.Id[c.Index(lx, y, lz)] = kind; }
                    }
                // ---- chests on the dry floor, each with a standing torch beside it
                byte chest = Blocks.Id("chest"), torch = Blocks.Id("torch");
                if (chest != 0)
                    foreach (var (cx, cz) in v.Chests)
                    {
                        if (cx < x0 || cx > x1 || cz < z0 || cz > z1) continue; int lx = cx - x0, lz = cz - z0;
                        float d = CavNorm(v, cx, cz); if (d >= 1f) continue; int y = CavFloor(v, d);
                        if (!Air(c, lx, y, lz) || !Air(c, lx, y + 1, lz) || !Solid(c, lx, y - 1, lz)) continue;
                        int dx = v.X - cx, dz = v.Z - cz; byte meta = (byte)(Math.Abs(dx) > Math.Abs(dz) ? (dx > 0 ? 0 : 1) : (dz > 0 ? 2 : 3));
                        int i = c.Index(lx, y, lz); c.Id[i] = chest; c.Meta[i] = meta;
                        chests.Add(new MineSites.ChestSpot(new Vector3I(cx, y, cz), _cvTier));
                        if (torch != 0)
                            foreach (var (tx, tz) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                                if (Air(c, lx + tx, y, lz + tz) && Solid(c, lx + tx, y - 1, lz + tz)) { int ti = c.Index(lx + tx, y, lz + tz); c.Id[ti] = torch; c.Meta[ti] = 0; break; }
                    }
                // ---- a spawner in the middle
                if (v.Spawner && v.X >= x0 && v.X <= x1 && v.Z >= z0 && v.Z <= z1)
                {
                    byte sp = Blocks.Id("monster_spawner"); int lx = v.X - x0, lz = v.Z - z0, y = CavFloor(v, CavNorm(v, v.X, v.Z));
                    if (sp != 0 && Air(c, lx, y, lz) && Solid(c, lx, y - 1, lz)) { c.Id[c.Index(lx, y, lz)] = sp; spawners.Add(new Vector3I(v.X, y, v.Z)); }
                }
            }
    }

    /// <summary>Dev: the nearest caverns round a block column (centre, floor, radii, lake), for "/underground".</summary>
    public static List<(int x, int y, int z, int rx, int rz, string lake, int chests)> CavernsNear(int bx, int bz, int regions)
    {
        Load(); var l = new List<(int, int, int, int, int, string, int)>(); int RS = _cvRegion * Blocks.Chunk, rx0 = FloorDiv(bx, RS), rz0 = FloorDiv(bz, RS);
        for (int rz = rz0 - regions; rz <= rz0 + regions; rz++) for (int rx = rx0 - regions; rx <= rx0 + regions; rx++)
            if (CavernOf(rx, rz) is { } v) l.Add((v.X, CavFloor(v, 0), v.Z, v.Rx, v.Rz, v.HasLake ? (v.Lava ? "lava" : "water") : "none", v.Chests.Count));
        l.Sort((a, b) => ((a.Item1 - bx) * (a.Item1 - bx) + (a.Item3 - bz) * (a.Item3 - bz)).CompareTo((b.Item1 - bx) * (b.Item1 - bx) + (b.Item3 - bz) * (b.Item3 - bz)));
        return l;
    }
}
