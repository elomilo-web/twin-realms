using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Ores and gems (2026-12-06; data/blocks_mining.json "gen"."ores", the Shadow Realm's "gen"."shadowOres"). One rule per ore (a block may
/// have several rules: deep iron and peak silver are two). A rule says:
///   where  - a depth band (peak row, spread = the falloff: weight exp(-((y - peak) / spread)^2), clamped to yMin..yMax), the host rock it
///            may replace ("hosts": stone, dark_stone, sandstone, umbral_stone...), lands and biomes with weights ("*" = elsewhere; 0 = never),
///            minSurface (only under columns whose ground is at least that high: mountain peaks)
///   shape  - blob (coal, iron), vein (a thin snaking line: gold, silver, mithril), cluster (1-3: gems), scatter (one), geode (a hollow ball:
///            shell, crystal lining, gem core)
///   exposure - "exposed" (must touch a cave), "hidden" (never touches air), exposedBonus, lavaBonus, waterBonus (favour cave walls, lava,
///            water), needLava
///   richness - "rich": more toward the world's edge and in higher-level areas ("richness" dist / level at the top of the table)
///   wall   - weight in cavern and mineshaft walls (the ore-rich bonus uses this same table)
///   outcrop - chance per chunk of a patch on a cliff face at the surface
///   gem    - the data/gems.json gem type a gem ore drops (MineSites.Dug)
/// Made per chunk on the worker threads from the seed and the chunk only (same world everywhere); nothing per frame.
/// Dev: "/ores" counts by depth band in the loaded chunks, "/ores goto name", "/ores rules", "/ores sources".
/// </summary>
public static partial class CaveGen
{
    sealed class OreRule
    {
        public string Name = "", Key = "", Shape = "blob", Exposure = "any", Gem = "";
        public byte Id, Shell, Lining, Core; public int SizeLo = 4, SizeHi = 8, YMin = -75, YMax = 200, Peak, MinSurface = int.MinValue;
        public float Per = 1, Spread = 20, ExposedBonus = 1, LavaBonus = 1, WaterBonus = 1, Wall, Outcrop; public bool Rich, NeedLava;
        public readonly bool[] Host = new bool[256];
        public readonly Dictionary<string, float> Lands = new(), Biomes = new();
        public float LandW(string land) => Lands.Count == 0 ? 1f : Lands.TryGetValue(land, out var w) ? w : Lands.GetValueOrDefault("*", 1f);
        public float BiomeMax;
        public float Band(int y) { if (y < YMin || y > YMax) return 0f; float t = (y - Peak) / Math.Max(1f, Spread); return MathF.Exp(-t * t); }
    }
    static readonly List<OreRule> _ores = new(), _shadowOres = new(), _dungeonOres = new();
    static float _dgOre = .04f;
    static float _richDist = .5f, _richLevel = .4f, _msOre = .05f, _richPerLevel = 38f; static int _richMaxLevel = 12;
    static readonly (int dx, int dz)[] Four = { (1, 0), (-1, 0), (0, 1), (0, -1) };
    static int _oreGuard = 3;
    [ThreadStatic] static List<Vector3I>? _oreBuf;

    static void ReadOres(JsonElement g)
    {
        _ores.Clear(); _shadowOres.Clear(); _dungeonOres.Clear();
        if (g.TryGetProperty("richness", out var ri)) { _richDist = JsonUtil.F(ri, "dist", _richDist); _richLevel = JsonUtil.F(ri, "level", _richLevel); _richPerLevel = Math.Max(1, JsonUtil.F(ri, "metresPerLevel", _richPerLevel)); _richMaxLevel = Math.Max(2, I(ri, "maxLevel", _richMaxLevel)); }
        _msOre = JsonUtil.F(g, "shaftWallOre", _msOre); _oreGuard = I(g, "oreSurfaceGuard", _oreGuard);
        ReadRules(g, "ores", _ores); ReadRules(g, "shadowOres", _shadowOres); ReadRules(g, "dungeonOres", _dungeonOres); _dgOre = JsonUtil.F(g, "dungeonWallOre", _dgOre);
    }
    static void ReadRules(JsonElement g, string key, List<OreRule> into)
    {
        if (!g.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        foreach (var e in arr.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            string block = JsonUtil.S(e, "block", ""); if (!Blocks.Exists(block)) { GD.PushWarning($"[ORES] {key}: no block '{block}'"); continue; }
            var r = new OreRule { Key = block, Id = Blocks.Id(block), Name = JsonUtil.S(e, "name", block), Shape = JsonUtil.S(e, "shape", "blob"), Exposure = JsonUtil.S(e, "exposure", "any"), Gem = JsonUtil.S(e, "gem", "") };
            (r.SizeLo, r.SizeHi) = Pair(e, "size", r.SizeLo, r.SizeHi);
            r.Per = JsonUtil.F(e, "perChunk", 1); r.Peak = I(e, "peak", 0); r.Spread = JsonUtil.F(e, "spread", 20); r.YMin = I(e, "yMin", -999); r.YMax = I(e, "yMax", 999);
            r.MinSurface = I(e, "minSurface", int.MinValue);
            r.ExposedBonus = JsonUtil.F(e, "exposedBonus", 1); r.LavaBonus = JsonUtil.F(e, "lavaBonus", 1); r.WaterBonus = JsonUtil.F(e, "waterBonus", 1);
            r.Wall = JsonUtil.F(e, "wall", 0); r.Outcrop = JsonUtil.F(e, "outcrop", 0); r.Rich = e.TryGetProperty("rich", out var rv) && rv.ValueKind == JsonValueKind.True;
            r.NeedLava = e.TryGetProperty("needLava", out var nl) && nl.ValueKind == JsonValueKind.True;
            byte B(string k) { string s = JsonUtil.S(e, k, ""); return s != "" && Blocks.Exists(s) ? Blocks.Id(s) : (byte)0; }
            r.Shell = B("shell"); r.Lining = B("lining"); r.Core = B("core");
            if (e.TryGetProperty("hosts", out var hs) && hs.ValueKind == JsonValueKind.Array) foreach (var h in hs.EnumerateArray()) { string s = h.GetString() ?? ""; if (Blocks.Exists(s)) r.Host[Blocks.Id(s)] = true; }
            else { r.Host[Blocks.Stone] = true; if (_deepId != 0) r.Host[_deepId] = true; }
            if (e.TryGetProperty("lands", out var ls) && ls.ValueKind == JsonValueKind.Object) foreach (var p in ls.EnumerateObject()) r.Lands[p.Name] = p.Value.GetSingle();
            if (e.TryGetProperty("biomes", out var bs) && bs.ValueKind == JsonValueKind.Object) foreach (var p in bs.EnumerateObject()) r.Biomes[p.Name] = p.Value.GetSingle();
            r.BiomeMax = r.Biomes.Count == 0 ? 1f : Math.Max(r.Biomes.Values.Max(), r.Biomes.GetValueOrDefault("*", 1f));
            if (r.Gem != "") GemOf[r.Id] = r.Gem;
            into.Add(r);
        }
    }

    /// <summary>The land a chunk lies in ("home", a land id, or "shadow").</summary>
    static string OreLandOf(BlockChunk c)
    {
        float m = Blocks.Chunk * Blocks.Size, x = (c.Cx + .5f) * m, z = (c.Cz + .5f) * m;
        if (ShadowGen.Inside(x, z)) return "shadow";
        return Lands.LandAt(x, z)?.Id ?? "home";
    }
    static float Richness(BlockChunk c)
    {
        float m = Blocks.Chunk * Blocks.Size, x = (c.Cx + .5f) * m, z = (c.Cz + .5f) * m, ext = Mathf.Max(200f, Lands.Extent);
        // the area level as Game.LevelAt has it away from the zones (distance / metresPerLevel); worked out here so the worker never touches Zones or Tune
        float d = Mathf.Sqrt(x * x + z * z), dist = Mathf.Clamp(d / ext, 0, 1), lvl = Mathf.Clamp(1 + d / _richPerLevel, 1, _richMaxLevel);
        return 1f + _richDist * dist + _richLevel * (lvl - 1) / (_richMaxLevel - 1);
    }

    static bool Exposed(BlockChunk c, int lx, int y, int lz)
    {
        foreach (var d in Six)
        {
            int nx = lx + d.X, ny = y + d.Y, nz = lz + d.Z; if (nx < 0 || nz < 0 || nx >= c.S || nz >= c.S || !c.Has(ny)) continue;
            byte id = c.Id[c.Index(nx, ny, nz)]; if (id == 0 || id == Blocks.Water || id == Blocks.Lava) return true;
        }
        return false;
    }
    /// <summary>A block of id within r blocks along the six directions (lava or water nearby).</summary>
    static bool Near(BlockChunk c, int lx, int y, int lz, byte id, int r)
    {
        foreach (var d in Six)
            for (int k = 1; k <= r; k++)
            {
                int nx = lx + d.X * k, ny = y + d.Y * k, nz = lz + d.Z * k; if (nx < 0 || nz < 0 || nx >= c.S || nz >= c.S || !c.Has(ny)) break;
                if (c.Id[c.Index(nx, ny, nz)] == id) return true;
            }
        return false;
    }

    /// <summary>Lays one chunk's ores and gems (cols null: the Shadow Realm, no surface rules).</summary>
    static void Ores(BlockChunk c, Col[]? cols, int bedTop, List<OreRule> rules, string land)
    {
        int S = c.S; float rich = Richness(c);
        for (int ri = 0; ri < rules.Count; ri++)
        {
            var o = rules[ri]; float lw = o.LandW(land); if (lw <= 0 || o.Per <= 0) continue;
            var r = new Rng(Hash(c.Cx, c.Cz, 9000 + ri, 29));
            int n = r.Count(o.Per * lw * (o.Rich ? rich : 1f));
            float maxScore = Math.Max(1, o.ExposedBonus) * Math.Max(1, o.LavaBonus) * Math.Max(1, o.WaterBonus);
            for (int k = 0; k < n; k++)
            {
                // the row: drawn round the peak (a triangle of two draws), the band's weight decides whether it stays
                int y = o.Peak + (int)MathF.Round((r.F() + r.F() - 1f) * o.Spread * 1.6f); y = Math.Clamp(y, Math.Max(o.YMin, bedTop + 1), o.YMax);
                if (r.F() > o.Band(y) * 1.6f) continue;
                for (int tries = 0; tries < 8; tries++)
                {
                    int lx = r.I(0, S - 1), lz = r.I(0, S - 1), yy = y + r.I(-2, 2);
                    if (!c.Has(yy) || yy <= bedTop) continue;
                    if (cols != null) { var cl = cols[lz * S + lx]; if (yy >= cl.Top - 1 - _oreGuard || cl.Top < o.MinSurface) continue; }
                    int i = c.Index(lx, yy, lz); if (!o.Host[c.Id[i]]) continue;
                    if (o.Biomes.Count > 0)
                    {
                        float bw = o.Biomes.TryGetValue(Wildlife.BiomeAt((c.Cx * S + lx + .5f) * Blocks.Size, (c.Cz * S + lz + .5f) * Blocks.Size), out var b) ? b : o.Biomes.GetValueOrDefault("*", 1f);
                        if (r.F() * o.BiomeMax > bw) break;   // the wrong biome: this attempt is lost
                    }
                    bool ex = Exposed(c, lx, yy, lz);
                    if (o.Exposure == "exposed" && !ex || o.Exposure == "hidden" && ex) continue;
                    bool lava = (o.LavaBonus != 1 || o.NeedLava) && Near(c, lx, yy, lz, Blocks.Lava, 4);
                    if (o.NeedLava && !lava) continue;
                    float score = (ex ? Math.Max(1, o.ExposedBonus) : 1) * (lava ? Math.Max(1, o.LavaBonus) : 1) * (o.WaterBonus != 1 && Near(c, lx, yy, lz, Blocks.Water, 4) ? Math.Max(1, o.WaterBonus) : 1);
                    if (r.F() * maxScore > score) continue;
                    Grow(c, o, lx, yy, lz, ref r, bedTop);
                    break;
                }
            }
        }
    }

    /// <summary>One deposit from (lx, y, lz) in the rule's shape; only host rock is replaced; it stops at the chunk's edge.</summary>
    static void Grow(BlockChunk c, OreRule o, int lx, int y, int lz, ref Rng r, int bedTop, bool anyExposure = false)
    {
        int S = c.S, size = r.I(o.SizeLo, o.SizeHi);
        bool Put(int x, int yy, int z, byte id)
        {
            if (x < 0 || z < 0 || x >= S || z >= S || !c.Has(yy) || yy <= bedTop) return false;
            int i = c.Index(x, yy, z); if (!o.Host[c.Id[i]]) return false;
            if (!anyExposure && o.Exposure == "hidden" && Exposed(c, x, yy, z)) return false;
            c.Id[i] = id; c.Meta[i] = 0; return true;
        }
        switch (o.Shape)
        {
            case "scatter": Put(lx, y, lz, o.Id); break;
            case "cluster":
            {
                Put(lx, y, lz, o.Id);
                for (int k = 1, g = 0; k < size && g < 12; g++) { var d = Six[r.I(0, 5)]; if (Put(lx + d.X, y + d.Y, lz + d.Z, o.Id)) k++; }
                break;
            }
            case "vein":
            {   // a thin line that wanders: a direction turned a little each step, sometimes two thick
                float px = lx, py = y, pz = lz, a = r.F() * Mathf.Tau, b = (r.F() - .5f) * .6f;
                for (int k = 0; k < size; k++)
                {
                    int x = (int)MathF.Round(px), yy = (int)MathF.Round(py), z = (int)MathF.Round(pz);
                    Put(x, yy, z, o.Id); if (r.F() < .2f) { var d = Six[r.I(0, 5)]; Put(x + d.X, yy + d.Y, z + d.Z, o.Id); }
                    a += (r.F() - .5f) * .7f; b = Math.Clamp(b + (r.F() - .5f) * .4f, -.6f, .6f);
                    px += MathF.Cos(a) * MathF.Cos(b); pz += MathF.Sin(a) * MathF.Cos(b); py += MathF.Sin(b);
                }
                break;
            }
            case "geode":
            {
                int R = Math.Clamp(size, 3, 6); int cx = Math.Clamp(lx, R + 1, S - R - 2), cz = Math.Clamp(lz, R + 1, S - R - 2), cy = y;
                // all of it in host rock (or cave air): never into fluid, structures or bedrock
                for (int dy = -R; dy <= R; dy++) for (int dz = -R; dz <= R; dz++) for (int dx = -R; dx <= R; dx++)
                {
                    if (dx * dx + dy * dy + dz * dz > R * R) continue; int yy = cy + dy;
                    if (!c.Has(yy) || yy <= bedTop + 1) return;
                    byte id = c.Id[c.Index(cx + dx, yy, cz + dz)]; if (id != 0 && !o.Host[id]) return;
                }
                byte shell = o.Shell != 0 ? o.Shell : _deepId, lining = o.Lining != 0 ? o.Lining : o.Id, core = o.Core != 0 ? o.Core : o.Id;
                for (int dy = -R; dy <= R; dy++) for (int dz = -R; dz <= R; dz++) for (int dx = -R; dx <= R; dx++)
                {
                    float d = MathF.Sqrt(dx * dx + dy * dy + dz * dz); if (d > R) continue;
                    int i = c.Index(cx + dx, cy + dy, cz + dz);
                    c.Id[i] = d > R - 1 ? shell : d > R - 2 ? (r.F() < .08f ? core : lining) : (byte)0; c.Meta[i] = 0;
                }
                // the core: gem ore on the hollow's floor, in the middle
                int fy = cy - (R - 2) + 1;
                c.Id[c.Index(cx, fy - 1, cz)] = core;
                if (c.Has(fy)) c.Id[c.Index(cx, fy, cz)] = core;
                break;
            }
            default:
            {   // blob: grows from the seed block in random directions
                var l = _oreBuf ??= new List<Vector3I>(); l.Clear();
                if (Put(lx, y, lz, o.Id)) l.Add(new Vector3I(lx, y, lz)); else return;
                for (int k = 1, g = 0; k < size && g < size * 6; g++)
                {
                    var p = l[r.I(0, l.Count - 1)] + Six[r.I(0, 5)];
                    if (Put(p.X, p.Y, p.Z, o.Id)) { l.Add(p); k++; }
                }
                break;
            }
        }
    }

    /// <summary>Common ores showing on cliffs: a small patch in the stone face where a column stands 3+ blocks over its neighbour.</summary>
    static void Outcrops(BlockChunk c, Col[] cols, int bedTop)
    {
        if (_ores.Count == 0) return;
        int S = c.S; string land = OreLandOf(c);
        for (int ri = 0; ri < _ores.Count; ri++)
        {
            var o = _ores[ri]; if (o.Outcrop <= 0 || o.LandW(land) <= 0) continue;
            var r = new Rng(Hash(c.Cx, c.Cz, 9500 + ri, 31)); if (r.F() >= o.Outcrop) continue;
            for (int t = 0; t < 12; t++)
            {
                int lx = r.I(1, S - 2), lz = r.I(1, S - 2), top = cols[lz * S + lx].Top, low = top;
                foreach (var (dx, dz) in Four) low = Math.Min(low, cols[(lz + dz) * S + lx + dx].Top);
                if (top - low < 3) continue;
                int y = r.I(low, top - 2); if (!c.Has(y) || !o.Host[c.Id[c.Index(lx, y, lz)]]) continue;
                Grow(c, o, lx, y, lz, ref r, bedTop, true);   // an outcrop is exposed by nature (rules stay read-only: many workers share them)
                break;
            }
        }
    }

    /// <summary>The cavern / mineshaft wall ore at a stone block: a rule picked by its "wall" weight x depth band x land (0 = none fits).</summary>
    static byte WallOre(int x, int y, int z, string land, byte host)
    {
        float tot = 0; foreach (var o in _ores) if (o.Wall > 0 && o.Host[host]) tot += o.Wall * o.Band(y) * o.LandW(land);
        if (tot <= 0) return 0;
        float pick = (Hash(x, y, z, 8200) & 0xffff) / 65536f * tot;
        foreach (var o in _ores) { if (o.Wall <= 0 || !o.Host[host]) continue; pick -= o.Wall * o.Band(y) * o.LandW(land); if (pick <= 0) return o.Id; }
        return 0;
    }
    /// <summary>A cave spawner room's wall block: now and then ("dungeonWallOre") an ore from "dungeonOres" by its "wall" weight and depth band (hosts are ignored: the walls are laid bricks).</summary>
    static byte DungeonOre(int x, int y, int z)
    {
        if ((Hash(x, y, z, 8600) & 0xffff) / 65536f >= _dgOre) return 0;
        float tot = 0; foreach (var o in _dungeonOres) tot += Math.Max(0, o.Wall) * o.Band(y);
        if (tot <= 0) return 0;
        float pick = (Hash(x, y, z, 8700) & 0xffff) / 65536f * tot;
        foreach (var o in _dungeonOres) { pick -= Math.Max(0, o.Wall) * o.Band(y); if (pick <= 0) return o.Id; }
        return 0;
    }
    /// <summary>A mineshaft's corridor walls in this chunk: stone beside the carved air turns to ore now and then ("shaftWallOre").</summary>
    static void ShaftWalls(BlockChunk c, Shaft s, int bedTop)
    {
        int S = c.S, x0 = c.Cx * S, z0 = c.Cz * S; string land = OreLandOf(c);
        foreach (var (bx0, by0, bz0, bx1, by1, bz1) in s.Carve)
        {
            if (bx1 < x0 - 1 || bx0 > x0 + S || bz1 < z0 - 1 || bz0 > z0 + S) continue;
            for (int z = Math.Max(bz0 - 1, z0); z <= Math.Min(bz1 + 1, z0 + S - 1); z++)
                for (int x = Math.Max(bx0 - 1, x0); x <= Math.Min(bx1 + 1, x0 + S - 1); x++)
                    for (int y = by0 - 1; y <= by1 + 1; y++)
                    {
                        bool edge = x < bx0 || x > bx1 || z < bz0 || z > bz1 || y < by0 || y > by1; if (!edge || !c.Has(y) || y <= bedTop) continue;
                        int i = c.Index(x - x0, y, z - z0); if (!Stone(c.Id[i])) continue;
                        if ((Hash(x, y, z, 8400) & 0xffff) / 65536f >= _msOre) continue;
                        byte ore = WallOre(x, y, z, land, c.Id[i]); if (ore != 0) c.Id[i] = ore;
                    }
        }
    }

    /// <summary>The Shadow Realm's ores ("shadowOres": shadow crystal veins, onyx, obsidian by the lava, violet geodes): ShadowGen.Fill calls this.</summary>
    public static void ShadowOres(BlockChunk c, int bedRows)
    {
        Load(); if (_shadowOres.Count == 0) return;
        Ores(c, null, c.MinY + bedRows, _shadowOres, "shadow");
    }

    // ---------------------------------------------------------------- dev: /ores
    static bool _oreCmd;
    /// <summary>Registers "/ores" (SkyLife.Build calls this once).</summary>
    public static void RegisterOreCommand()
    {
        if (_oreCmd) return; _oreCmd = true;
        Commands.Register("ores", "Ores and gems in the loaded chunks: ores (counts by depth band); ores goto <block>; ores rules; ores sources", a =>
        {
            Load();
            if (a.Length > 0 && a[0] == "rules")
            {
                var sb = new StringBuilder();
                foreach (var (l, nm) in new[] { (_ores, "overworld"), (_shadowOres, "shadow"), (_dungeonOres, "cave spawner rooms") })
                {
                    sb.AppendLine(nm + ":");
                    foreach (var o in l) sb.AppendLine($"  {o.Name,-16} {o.Key,-14} {o.Shape,-7} size {o.SizeLo}-{o.SizeHi}  {o.Per,5:0.###}/chunk  peak {o.Peak} +-{o.Spread:0} [{o.YMin},{o.YMax}]{(o.MinSurface > -9999 ? $" surface>={o.MinSurface}" : "")}  {o.Exposure}{(o.Lands.Count > 0 ? "  lands " + string.Join(",", o.Lands.Select(p => p.Key + "x" + p.Value)) : "")}{(o.Biomes.Count > 0 ? "  biomes " + string.Join(",", o.Biomes.Select(p => p.Key + "x" + p.Value)) : "")}{(o.Wall > 0 ? $"  wall {o.Wall}" : "")}{(o.Outcrop > 0 ? $"  outcrop {o.Outcrop}" : "")}{(o.Gem != "" ? "  gem " + o.Gem : "")}");
                }
                return sb.ToString().TrimEnd();
            }
            if (a.Length > 0 && a[0] == "sources") return Sources();
            var area = BlockWorld.I?.Area; if (area == null) return "no blocks loaded";
            var ids = new HashSet<byte>(); foreach (var o in _ores) ids.Add(o.Id); foreach (var o in _shadowOres) ids.Add(o.Id); foreach (var o in _dungeonOres) ids.Add(o.Id); foreach (var k in GemOf.Keys) ids.Add(k);
            foreach (var d in Blocks.Defs) if (OreLike(d.Key)) ids.Add(d.Id);
            if (a.Length > 1 && a[0] == "goto")
            {
                if (!Blocks.Exists(a[1])) return "no block " + a[1];
                byte want = Blocks.Id(a[1]); if (Player.Instance is not { } p) return "no hero";
                var hc = Blocks.Cell(p.GlobalPosition); long best = long.MaxValue; Vector3I at = default;
                foreach (var ch in area.Chunks.Values)
                {
                    if (ch.State < 2) continue; int S = ch.S;
                    for (int y = ch.MinY; y < Math.Min(ch.MinY + ch.H, ch.Top + 1); y++) for (int lz = 0; lz < S; lz++) for (int lx = 0; lx < S; lx++)
                    {
                        if (ch.Id[ch.Index(lx, y, lz)] != want) continue;
                        int x = ch.Cx * S + lx, z = ch.Cz * S + lz; long d = (long)(x - hc.X) * (x - hc.X) + (long)(y - hc.Y) * (y - hc.Y) + (long)(z - hc.Z) * (z - hc.Z);
                        if (d < best) { best = d; at = new Vector3I(x, y, z); }
                    }
                }
                if (best == long.MaxValue) return $"no {a[1]} in the loaded chunks";
                // stand in the nearest open cell beside it (or on it)
                var stand = at + Vector3I.Up;
                foreach (var d in Six) { var q = at + d; if (area.Get(q.X, q.Y, q.Z) == 0 && area.Get(q.X, q.Y + 1, q.Z) == 0) { stand = q; break; } }
                p.Teleport(Blocks.W(stand.X + .5f, stand.Y + .05f, stand.Z + .5f));
                return $"{a[1]} at {at.X},{at.Y},{at.Z} ({Mathf.Sqrt(best):0} blocks away)";
            }
            int[] bands = { 40, 0, -20, -40, -60, int.MinValue }; string[] bandName = { ">=40", "0..39", "-20..-1", "-40..-21", "-60..-41", "<-60" };
            var cnt = new Dictionary<byte, int[]>(); foreach (var id in ids) cnt[id] = new int[bands.Length + 1];
            var isOre = new bool[256]; foreach (var id in ids) isOre[id] = true; int chunks = 0;
            foreach (var ch in area.Chunks.Values)
            {
                if (ch.State < 2) continue; chunks++; int S = ch.S;
                for (int y = ch.MinY; y < Math.Min(ch.MinY + ch.H, ch.Top + 1); y++)
                {
                    int bi = 0; while (bi < bands.Length - 1 && y < bands[bi]) bi++;
                    int b0 = ch.Index(0, y, 0);
                    for (int k = 0; k < S * S; k++) { byte id = ch.Id[b0 + k]; if (isOre[id]) { cnt[id][bi]++; cnt[id][bands.Length]++; } }
                }
            }
            var o2 = new StringBuilder($"ores in {chunks} loaded chunks (" + string.Join(" | ", bandName) + " | total)\n");
            foreach (var (id, c) in cnt.OrderByDescending(kv => kv.Value[bands.Length])) o2.AppendLine($"  {Blocks.Def(id).Key,-16} " + string.Join(" ", c.Select(v => v.ToString().PadLeft(6))));
            o2.Append("ores goto <block> | ores rules | ores sources");
            return o2.ToString();
        });
    }
    static bool OreLike(string k) => k.EndsWith("_ore") || k.StartsWith("crystal_") || k == "shadow_crystal" || k == "obsidian";
    /// <summary>Every ore-like block and where it comes from (a rule, a gem drop), and the ones with no source or no drop.</summary>
    static string Sources()
    {
        var sb = new StringBuilder("ore and gem blocks:\n"); var none = new List<string>();
        foreach (var d in Blocks.Defs)
        {
            if (!OreLike(d.Key)) continue;
            var src = new List<string>();
            foreach (var o in _ores) if (o.Id == d.Id || o.Lining == d.Id || o.Core == d.Id || o.Shell == d.Id) src.Add(o.Name);
            foreach (var o in _shadowOres) if (o.Id == d.Id || o.Lining == d.Id || o.Core == d.Id || o.Shell == d.Id) src.Add("shadow:" + o.Name);
            foreach (var o in _dungeonOres) if (o.Id == d.Id) src.Add("spawner rooms:" + o.Name);
            if (_crKinds.Contains(d.Id)) src.Add("crystal clusters");
            string drop = GemOf.TryGetValue(d.Id, out var gem) ? "gem " + gem : d.Drops != "" ? d.Drops : "NOTHING";
            if (src.Count == 0) none.Add(d.Key);
            sb.AppendLine($"  {d.Key,-16} drops {drop,-14} from {(src.Count == 0 ? "NO SOURCE" : string.Join(", ", src.Distinct()))}");
        }
        sb.Append(none.Count == 0 ? "every ore and gem block has a source" : "no source: " + string.Join(", ", none));
        return sb.ToString();
    }
}
