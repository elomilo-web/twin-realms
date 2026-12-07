using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Overworld landmarks (2026-12-06; data/landmarks.json): ruined halls with a chest, tall round wizard towers with a spiral stair, two
/// floors and a loot room under a cone roof, and tall rock and crystal spires. Placed like WorldSites (seeded by land, kind and try; only the
/// terrain, roads, towns and other sites decide), never on towns, roads, bridges, water or other sites. The blocks go through
/// Structures.Place (so they also get far meshes), the chests and props are Breakables records, the guards are Zones camp slots, so every
/// machine and the online server agree. Builder.BuildAll calls <see cref="Build"/> after WorldSites. Dev: "/landmarks", "/underground".
/// </summary>
public static class Landmarks
{
    public sealed class Mark
    {
        public string Id = "", Land = "", Kind = "", Name = ""; public float X, Z; public int Bx, By, Bz, Rot, Foes; public uint Seed;
        public Vector2 W(float lx, float lz) { var (rx, rz) = (Rot & 3) switch { 0 => (lx, lz), 1 => (lz, -lx), 2 => (-lx, -lz), _ => (-lz, lx) }; return new Vector2(Bx + .5f + rx, Bz + .5f + rz); }
        public float Yaw => Rot * Mathf.Pi / 2f;
    }
    sealed class KindCfg { public string Key = "", Name = ""; public float Radius = 6, Slope = 2, Gap = 200, MinH = -999; public int FoeLo, FoeHi, FoeLevel; }

    public static readonly List<Mark> All = new();
    const string File = "res://data/landmarks.json";
    static JsonElement _root; static JsonDocument? _doc; static bool _registered; static int _packSeq;

    static uint Fnv(string s) { uint h = 2166136261u; foreach (char c in s) { h ^= c; h *= 16777619u; } return h == 0 ? 1u : h; }
    static float H(uint seed, int a, int b = 0) => StructGen.H01(a, b, 11, seed);
    static JsonElement Obj(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var o) && o.ValueKind == JsonValueKind.Object ? o : default;
    static float F(JsonElement e, string k, float d) => e.ValueKind == JsonValueKind.Object ? JsonUtil.F(e, k, d) : d;
    static string[] Arr(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : "").ToArray() : Array.Empty<string>();
    static float DistSeg(Vector2 q, Vector2 a, Vector2 b) { var ab = b - a; float t = Mathf.Clamp((q - a).Dot(ab) / Mathf.Max(ab.LengthSquared(), 1e-4f), 0, 1); return (a + ab * t - q).Length(); }
    static string Pick(string[] a, uint h) => a.Length == 0 ? "" : a[(int)(h % (uint)a.Length)];
    static byte I(string k) => Blocks.Id(k);
    static byte I(string k, string fallback) { byte b = Blocks.Id(k); return b != 0 ? b : Blocks.Id(fallback); }

    // ---------------------------------------------------------------- the build
    public static void Build(Node3D over)
    {
        Register(); All.Clear(); _packSeq = 0;
        if (!Godot.FileAccess.FileExists(File)) return;
        ulong t0 = Time.GetTicksMsec();
        _doc = JsonUtil.Load(File); _root = _doc.RootElement; var r = _root;
        var mg = Obj(r, "margins");
        float mTown = F(mg, "town", 40), mPoi = F(mg, "poi", 24), mPlace = F(mg, "place", 30), mRoad = F(mg, "road", 12), mBridge = F(mg, "bridge", 28), mSite = F(mg, "site", 28);
        float minGap = F(r, "minGap", 70), clear = F(r, "waterClear", .8f); int tries = (int)F(r, "tries", 80);
        var kinds = new List<KindCfg>();
        if (Obj(r, "kinds") is { ValueKind: JsonValueKind.Object } kj)
            foreach (var k in kj.EnumerateObject())
            {
                if (k.Name.StartsWith("_") || k.Value.ValueKind != JsonValueKind.Object) continue; var v = k.Value;
                int flo = 0, fhi = 0; if (v.TryGetProperty("foes", out var fa) && fa.ValueKind == JsonValueKind.Array && fa.GetArrayLength() >= 2) { flo = fa[0].GetInt32(); fhi = Math.Max(flo, fa[1].GetInt32()); }
                kinds.Add(new KindCfg { Key = k.Name, Name = JsonUtil.S(v, "name", k.Name), Radius = F(v, "radius", 6), Slope = F(v, "slope", 2), Gap = F(v, "gap", 200), MinH = F(v, "minH", -999), FoeLo = flo, FoeHi = fhi, FoeLevel = (int)F(v, "foeLevel", 0) });
            }
        var keep = new List<(float x, float z, float r)>();
        foreach (var t in TownZones.All) keep.Add((t.X, t.Z, t.R + mTown));
        foreach (var p in World.Pois) if (!p.Sky) keep.Add((p.X, p.Z, p.R + mPoi));
        // the raid shrines (2026-12-06, bot doors phase: a dark-stone landmark stood inside the Pyrrhax shrine, its blocks round the gate,
        // so Use never picked the gate; the owner could not enter): their POI entries may not be listed yet when the landmarks are placed
        foreach (var rd in Raids.All) if (Raids.GateAt(rd.Id) is { } gp) keep.Add((gp.X, gp.Z, 16f + mPoi));
        foreach (var L in Lands.All) foreach (var p in L.Places) keep.Add((p.X, p.Z, p.R + mPlace));
        foreach (var s in Wayside.Sites) keep.Add((s.X, s.Z, mSite));
        foreach (var s in WorldSites.Sites) keep.Add((s.X, s.Z, mSite));
        var lands = new List<(string id, Rect2 box, List<Vector2[]> roads)> { ("home", new Rect2(-World.Half + 14, -World.Half + 14, (World.Half - 14) * 2, (World.Half - 14) * 2), World.Roads) };
        foreach (var L in Lands.All) lands.Add((L.Id, new Rect2(L.Cx - L.Half, L.Cz - L.Half, L.Half * 2, L.Half * 2), L.Roads.Select(l => l.P).ToList()));
        var counts = Obj(r, "counts");
        foreach (var (land, box, roads) in lands)
        {
            var cnt = Obj(counts, land); if (cnt.ValueKind != JsonValueKind.Object) cnt = Obj(counts, "default");
            bool In(float x, float z) => land == "home" ? Mathf.Abs(x) < World.Half - 14 && Mathf.Abs(z) < World.Half - 14 : Lands.LandAt(x, z)?.Id == land;
            bool Ok(KindCfg kc, float x, float z, bool high)
            {
                if (!In(x, z)) return false;
                foreach (var c in keep) if ((x - c.x) * (x - c.x) + (z - c.z) * (z - c.z) < (c.r + kc.Radius) * (c.r + kc.Radius)) return false;
                foreach (var s in All) { float g = Mathf.Max(minGap, s.Kind == kc.Key ? kc.Gap : minGap); if ((x - s.X) * (x - s.X) + (z - s.Z) * (z - s.Z) < g * g) return false; }
                float g0 = World.GroundAt(x, z); if (g0 < Lands.WaterAt(x, z) + clear) return false;
                if (high && g0 < kc.MinH) return false;
                if (!Water.DryDisc(x, z, kc.Radius + 2f, clear)) return false;
                for (int i = 0; i < 8; i++)
                {
                    float a = i * Mathf.Tau / 8f, sx = x + Mathf.Cos(a) * kc.Radius, sz = z + Mathf.Sin(a) * kc.Radius, gg = World.GroundAt(sx, sz);
                    if (gg < Lands.WaterAt(sx, sz) + clear || Mathf.Abs(gg - g0) > kc.Slope) return false;
                }
                var q = new Vector2(x, z);
                foreach (var P in roads) for (int i = 0; i < P.Length - 1; i++) if (DistSeg(q, P[i], P[i + 1]) < mRoad + kc.Radius) return false;
                foreach (var b in Lands.Bridges) if (DistSeg(q, b.A, b.B) < mBridge + kc.Radius) return false;
                return true;
            }
            foreach (var kc in kinds)
            {
                int want = (int)F(cnt, kc.Key, 0); if (want <= 0) continue;
                for (int t = 0, got = 0; t < want * tries && got < want; t++)
                {
                    uint h = Fnv($"lm|{land}|{kc.Key}|{t}");
                    float x = box.Position.X + H(h, 1) * box.Size.X, z = box.Position.Y + H(h, 2) * box.Size.Y;
                    if (!Ok(kc, x, z, t < want * tries * 2 / 3)) continue;   // spires look for high ground first (minH), then take any spot
                    Add(land, kc, x, z, got); got++;
                }
            }
        }
        GD.Print($"[LANDMARKS] {All.Count} ({string.Join(", ", All.GroupBy(s => s.Kind).Select(g => $"{g.Key} {g.Count()}"))}), {All.Sum(s => s.Foes)} guards, {Time.GetTicksMsec() - t0} ms");
    }

    static void Add(string land, KindCfg kc, float x, float z, int n)
    {
        int bx = Mathf.FloorToInt(x), bz = Mathf.FloorToInt(z);
        var s = new Mark { Id = $"lm_{land}_{kc.Key}_{n}", Land = land, Kind = kc.Key, Name = kc.Name, Bx = bx, Bz = bz, X = bx + .5f, Z = bz + .5f };
        s.Seed = Fnv(s.Id); s.Rot = (int)((s.Seed >> 5) & 3);
        float gmin = World.GroundAt(s.X, s.Z);
        for (int i = 0; i < 8; i++) { float a = i * Mathf.Tau / 8f; gmin = Mathf.Min(gmin, World.GroundAt(s.X + Mathf.Cos(a) * kc.Radius * .6f, s.Z + Mathf.Sin(a) * kc.Radius * .6f)); }
        s.By = kc.Key.EndsWith("spire") ? Structures.Floor(gmin) : Structures.Floor(World.GroundAt(s.X, s.Z));
        All.Add(s);
        bool on = Structures.On; Blueprint? b = null;
        BreakRec? Put(string type, float lx, float lz, float y = float.NaN, string text = "", string label = "", float yaw = float.NaN, float up = 0)
        {
            var w = s.W(lx, lz); return Breakables.Add(type, w.X, w.Y, float.IsNaN(yaw) ? s.Yaw + H(s.Seed, (int)(lx * 7 + lz * 13), 77) * 1.2f - .6f : yaw, y, false, 0, 0, text, label, up);
        }
        float FY(int ly = 0) => on ? s.By + ly : float.NaN;
        string Lore() => Pick(Arr(Obj(_root, "lore"), kc.Key), s.Seed >> 7);
        var kj = Obj(Obj(_root, "kinds"), kc.Key); string chest = JsonUtil.S(kj, "chest", "chest");
        switch (kc.Key)
        {
            case "ruinhall":
                if (on) b = RuinHall(land, s.Seed);
                Put(chest, 0, -5.2f, on ? s.By + .5f : float.NaN, yaw: s.Yaw);   // on the dais (a slab)
                Put("lore", 2.2f, 8.2f, FY(), Lore(), s.Name);
                Put("urn", -4.2f, -6f, FY()); Put("pot", 4.2f, -6f, FY()); Put("urn", -4.1f, 3.5f, FY());
                if (H(s.Seed, 3) < .5f) Put("corpse", 1.2f, 1f, FY(), yaw: s.Yaw);
                break;
            case "wizardtower":
            {
                int floors = Math.Clamp((int)F(kj, "floors", 3), 2, 4);
                if (on) b = WizardTower(land, s.Seed, floors);
                int top = (floors - 1) * 8;   // the loot room's floor surface (local)
                Put(chest, -1.6f, -2.2f, FY(top), yaw: s.Yaw + Mathf.Pi);
                Put("relic", 2.2f, -1.4f, FY(top), label: Pick(Arr(_root, "relicNames"), s.Seed >> 4));
                Put("lore", -2.4f, 1.4f, FY(top), Lore(), s.Name);
                Put("pot", 2.2f, 1.2f, FY(top)); Put("urn", 2.2f, 2.2f, FY(8));
                Put("crate", -2.4f, -2.2f, FY(0)); Put("barrel", 2.2f, -1.2f, FY(0));
                break;
            }
            case "spire":
                if (on) b = Spire(s.Seed, false, (int)F(kj, "heightMin", 16), (int)F(kj, "heightMax", 30));
                if (H(s.Seed, 4) < .4f) Put("lore", 0, 6.2f, text: Lore(), label: s.Name);
                break;
            case "crystalspire":
                if (on) b = Spire(s.Seed, true, (int)F(kj, "heightMin", 12), (int)F(kj, "heightMax", 22));
                Put("relic", 0, 5.6f, label: Pick(Arr(_root, "relicNames"), s.Seed >> 4));
                break;
            case "corgishrine":   // 2026-12-06: the golden corgi on its plinth and the cleansing of Navi Chow are CorgiShrine (CorgiWorld.cs), made near the hero
                if (on) b = CorgiShrine(land);
                Put("lore", 1.6f, 3.4f, FY(), Lore(), s.Name);
                break;
        }
        if (b != null) Structures.Place(b, s.Bx, s.By, s.Bz, s.Rot);
        // guards: streamed camp slots (the same numbers on every machine)
        var fo = Obj(Obj(_root, "foes"), land); if (fo.ValueKind != JsonValueKind.Object) fo = Obj(Obj(_root, "foes"), "default");
        var types = Arr(fo, kc.Key);
        if (kc.FoeHi > 0 && types.Length > 0)
        {
            int count = kc.FoeLo + (int)(s.Seed % (uint)(kc.FoeHi - kc.FoeLo + 1));
            if (count > 0)
            {
                Zones.Load(); var camp = Zones.NewCamp(s.X, s.Z); int pid = 61000 + _packSeq++;
                for (int i = 0; i < count; i++)
                {
                    float a = i / (float)count * Mathf.Tau + H(s.Seed, 20 + i) * .6f, rr = kc.Radius + 2.5f;
                    var w = s.W(Mathf.Cos(a) * rr, Mathf.Sin(a) * rr);
                    int lvl = Math.Max(1, Game.LevelAt(w.X, w.Y, 0) + kc.FoeLevel);
                    Zones.AddSlot(camp, new CampSlot { Type = types[i % types.Length], Level = lvl, PackId = pid, AnyRealm = true, Leader = i == 0 && count > 2, Pos = World.OnGround(w.X, w.Y, .3f) });
                }
                s.Foes = count;
            }
        }
    }

    // ---------------------------------------------------------------- blueprints (front +Z; local y 0 = the first layer over the floor)
    static byte Wall(string land) => I(land switch { "sun" => "sandstone", "ember" => "dark_stone", "mire" => "cobblestone", _ => "stone_bricks" });

    /// <summary>A long hall fallen to ruin: broken walls with pilasters, two rows of columns, a dais at the back; the chest lies on the dais.</summary>
    static Blueprint RuinHall(string land, uint seed)
    {
        var b = new Blueprint(); byte wall = Wall(land), cob = I("cobblestone"), moss = I("mossy_bricks", "cobblestone"), slab = I("cobble_slab", "cobblestone"), dk = I("dark_stone");
        b.PadBox(-7, -10, 7, 10, 255, Blocks.Dirt, 9);
        for (int z = -8; z <= 8; z++) for (int x = -5; x <= 5; x++) b.Set(x, -1, z, StructGen.H01(x, 3, z, seed) < .35f ? moss : cob);   // the old floor
        var w = new Blueprint();
        for (int z = -8; z <= 8; z++) for (int x = -5; x <= 5; x++)
        {
            bool edge = Math.Abs(x) == 5 || Math.Abs(z) == 8; if (!edge) continue;
            if (z == 8 && Math.Abs(x) <= 1) continue;   // the doorway
            bool pil = (Math.Abs(x) == 5 && (z + 8) % 4 == 0) || (Math.Abs(z) == 8 && Math.Abs(x) == 5);
            for (int y = 0; y < (pil ? 8 : 6); y++) w.Set(x, y, z, pil ? dk : wall);
            w.Post(x, -1, z, wall);
        }
        for (int z = -5; z <= 5; z += 3) foreach (int x in new[] { -3, 3 }) for (int y = 0; y < 6; y++) w.Set(x, y, z, wall);   // columns
        for (int z = -8; z <= -5; z++) w.Box(-5, 6, z, 5, 6, z, wall);                                                         // a piece of roof over the dais
        StructGen.Ruin(w, seed, 8);
        b.Merge(w, 0, 0, 0);
        b.Box(-3, 0, -7, 3, 0, -4, slab); b.Box(-1, 0, -7, 1, 0, -6, cob);   // the dais
        for (int i = 0; i < 10; i++) { int rx = -6 + (int)(H(seed, i, 4) * 13), rz = -9 + (int)(H(seed, i, 5) * 19); if (Math.Abs(rx) > 5 || Math.Abs(rz) > 8) b.Set(rx, 0, rz, H(seed, i, 6) < .5f ? moss : cob); }   // tumbled blocks
        return b;
    }

    /// <summary>
    /// A round wizard's tower (radius 4.5): a door at the front, floors every 8 rows round a spiral stair (eight steps a turn about a log
    /// newel), glass windows, wall torches, a railed stairwell in the loot room at the top, a plank ceiling and a cone roof with a rune finial.
    /// </summary>
    static Blueprint WizardTower(string land, uint seed, int floors)
    {
        var b = new Blueprint(); byte wall = Wall(land), moss = I("mossy_bricks", "cobblestone"), dk = I("dark_stone"), glass = I("glass"), floor = I("planks"), ceil = I("dark_planks", "planks");
        byte stairs = I("planks_stairs"), log = I("log"), torch = I("torch"), door = I("door_dark", "door"), roof = I("roof_tiles", "dark_stone"), rune = I("rune_stone", "glass"), fence = I("fence");
        int H = floors * 8;   // the walls' height
        b.PadBox(-7, -7, 7, 7, 255, Blocks.Dirt, H + 12);
        static float D(int x, int z) => Mathf.Sqrt(x * x + z * z);
        for (int z = -5; z <= 5; z++) for (int x = -5; x <= 5; x++)
        {
            float d = D(x, z); if (d > 4.6f) continue;
            if (d > 3.5f)
            {   // the wall
                for (int y = 0; y < H; y++) b.Set(x, y, z, y < 2 ? dk : StructGen.H01(x, y, z, seed) < .12f ? moss : wall);
                b.Post(x, -1, z, dk);
                b.Set(x, H, z, wall);   // a lip under the roof
            }
            else
            {
                b.Set(x, -1, z, dk);   // the ground floor
                bool ring = Math.Max(Math.Abs(x), Math.Abs(z)) <= 1;
                for (int f = 1; f < floors; f++) if (!ring) b.Set(x, f * 8 - 1, z, floor);   // the upper floors (the stairwell stays open)
                b.Set(x, H - 1, z, ceil);   // the loot room's ceiling
            }
        }
        // the spiral stair: eight cells round the newel, one step up each (every move is along an axis)
        (int x, int z)[] P = { (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1) };
        int steps = (floors - 1) * 8;
        for (int k = 0; k < steps; k++)
        {
            var a = P[k % 8]; var nx = P[(k + 1) % 8]; int dx = nx.x - a.x, dz = nx.z - a.z;
            byte meta = (byte)(dx > 0 ? 0 : dx < 0 ? 1 : dz > 0 ? 2 : 3);
            b.Set(a.x, k, a.z, stairs != 0 ? stairs : floor, meta);
            for (int y = k + 1; y < Math.Min(k + 3, H - 1); y++) if (!b.Has(a.x, y, a.z)) b.Set(a.x, y, a.z, 0);   // headroom
        }
        for (int y = 0; y < steps; y++) b.Set(0, y, 0, log);   // the newel
        if (fence != 0) for (int j = 0; j <= 5; j++) b.Set(P[j].x, steps, P[j].z, fence);   // a rail round the stairwell in the loot room
        b.Set(0, steps, 0, rune);   // a rune stone on the newel's top
        // the door, windows and torches
        b.Set(0, 0, 4, door, 2); b.Set(0, 1, 4, door, 2 | 4); b.Set(0, 2, 4, wall);
        for (int f = 0; f < floors; f++)
        {
            int y = f * 8 + 3;
            foreach (var (wx, wz) in new[] { (4, 0), (-4, 0), (0, -4) }) { b.Set(wx, y, wz, glass); b.Set(wx, y + 1, wz, glass); }
            if (f > 0) { b.Set(0, y, 4, glass); b.Set(0, y + 1, 4, glass); }
            if (torch != 0) { b.Set(3, f * 8 + 2, 0, torch, 1 + 0); b.Set(-3, f * 8 + 2, 0, torch, 1 + 1); b.Set(0, f * 8 + 2, -3, torch, 1 + 3); }
        }
        // the cone roof
        for (int k = 0; k < 8; k++)
        {
            float rr = 5.3f - k * .68f; int y = H + 1 + k;
            for (int z = -6; z <= 6; z++) for (int x = -6; x <= 6; x++) { float d = D(x, z); if (d <= rr && d > rr - 1.25f) b.Set(x, y, z, roof); }
        }
        b.Set(0, H + 9, 0, rune); b.Set(0, H + 10, 0, rune);
        return b;
    }

    /// <summary>A tall spire of rock (bands of stone, dark stone and cobble) or of crystal (a crystal core showing through a broken stone skin, a crystal tip).</summary>
    static Blueprint Spire(uint seed, bool crystal, int hLo, int hHi)
    {
        var b = new Blueprint(); byte st = I("stone"), dk = I("dark_stone"), cob = I("cobblestone"), ore = I("crystal_ore", "stone");
        byte[] cr = { I("crystal_cyan"), I("crystal_violet"), I("crystal_rose"), I("crystal_amber"), I("crystal_green") };
        byte gem = cr[(int)(seed % 5u)]; if (gem == 0) gem = I("glass");
        int H = hLo + (int)(H01(seed, 1) * Math.Max(1, hHi - hLo)); float R0 = 3f + H01(seed, 2) * 2f, lean = (H01(seed, 3) - .5f) * .25f, leanZ = (H01(seed, 4) - .5f) * .25f;
        for (int y = 0; y < H; y++)
        {
            float t = y / (float)H, r = Mathf.Max(.6f, R0 * Mathf.Pow(1f - t, .8f)), cx = lean * y, cz = leanZ * y;
            int ri = (int)Mathf.Ceil(r + 1);
            for (int z = -ri; z <= ri; z++) for (int x = -ri; x <= ri; x++)
            {
                float dx = x - cx, dz = z - cz, d = Mathf.Sqrt(dx * dx + dz * dz), wob = (StructGen.H01(x, y / 3, z, seed) - .5f) * .9f;
                if (d > r + wob) continue;
                byte id;
                if (crystal) id = d < r * .55f || t > .82f ? gem : StructGen.H01(x, y, z, seed + 9) < .2f ? gem : StructGen.H01(x, y, z, seed + 5) < .25f ? dk : st;
                else id = ((y + (int)(H01(seed, 6) * 5)) / 4) % 3 == 0 ? dk : StructGen.H01(x, y, z, seed + 5) < .2f ? cob : StructGen.H01(x, y, z, seed + 7) < .04f ? ore : st;
                b.Set(x, y, z, id);
                if (y == 0) b.Post(x, -1, z, st);
            }
        }
        // rubble round the foot
        for (int i = 0; i < 9; i++) { float a = H01(seed, 20 + i) * Mathf.Tau, d = R0 + 1 + H01(seed, 40 + i) * 3f; b.Set((int)(Mathf.Cos(a) * d), 0, (int)(Mathf.Sin(a) * d), crystal && i % 3 == 0 ? gem : cob); }
        return b;
    }
    static float H01(uint seed, int a) => StructGen.H01(a, 0, 3, seed);

    /// <summary>A small cute Corgi Shrine: a brick floor, four log posts, a two-step tiled roof with a gold knob, and a plinth in the middle
    /// for the golden corgi statue (CorgiShrine node, on local y 1); open on every side, the front +Z.</summary>
    static Blueprint CorgiShrine(string land)
    {
        var b = new Blueprint(); byte wall = Wall(land), log = I("log"), roof = I("roof_tiles", "dark_stone"), pink = I("plaster_pink", "roof_tiles"), knob = I("rune_stone", "glass"), plinth = I("rune_stone", "stone_bricks");
        byte slab = I("cobble_slab", "cobblestone");
        b.PadBox(-4, -4, 4, 4, 255, Blocks.Dirt, 7);
        for (int z = -3; z <= 3; z++) for (int x = -3; x <= 3; x++) b.Set(x, -1, z, Math.Abs(x) == 3 || Math.Abs(z) == 3 ? slab : wall);
        b.Set(0, 0, 0, plinth);
        foreach (int x in new[] { -2, 2 }) foreach (int z in new[] { -2, 2 }) { for (int y = 0; y < 3; y++) b.Set(x, y, z, log); }
        for (int z = -3; z <= 3; z++) for (int x = -3; x <= 3; x++) if (Math.Abs(x) == 3 || Math.Abs(z) == 3 || Math.Abs(x) == 2 || Math.Abs(z) == 2) b.Set(x, 3, z, roof);
        for (int z = -1; z <= 1; z++) for (int x = -1; x <= 1; x++) b.Set(x, 4, z, pink);
        b.Set(0, 5, 0, knob);
        return b;
    }

    // ---------------------------------------------------------------- dev
    static void Register()
    {
        if (_registered) return; _registered = true;
        Commands.Register("landmarks", "Ruined halls, wizard towers and spires: counts; landmarks list [kind]; landmarks goto <n|kind> [k]", a =>
        {
            if (a.Length > 0 && a[0] == "list")
                return string.Join("\n", All.Select((s, i) => (s, i)).Where(t => a.Length < 2 || t.s.Kind == a[1]).Select(t => $"{t.i,3} {t.s.Id,-26} {t.s.Name,-16} {t.s.X,7:0},{t.s.Z,-7:0} y {t.s.By,3}{(t.s.Foes > 0 ? $"  guards {t.s.Foes}" : "")}"));
            if (a.Length > 1 && a[0] == "goto")
            {
                Mark? s = null;
                if (int.TryParse(a[1], out int n)) s = n >= 0 && n < All.Count ? All[n] : null;
                else { int k = a.Length > 2 && int.TryParse(a[2], out int kk) ? kk : 0; s = All.Where(x => x.Kind == a[1]).Skip(Math.Max(0, k)).FirstOrDefault(); }
                if (s == null) return "no such landmark (landmarks list)";
                if (Player.Instance is not { } p) return "no hero";
                var f = s.W(0, 16f); var from = World.OnGround(f.X, f.Y, .6f); p.Teleport(from, Mathf.Atan2(-(s.X - from.X), -(s.Z - from.Z)));
                return $"at {s.Id} ({s.Name}) {s.X:0},{s.Z:0}";
            }
            return $"landmarks: {All.Count} ({string.Join(", ", All.GroupBy(s => s.Kind).Select(g => $"{g.Key} {g.Count()}"))}), {All.Sum(s => s.Foes)} guards\n  landmarks list [kind] | landmarks goto <n|ruinhall|wizardtower|spire|crystalspire> [k]";
        });
        Commands.Register("underground", "Mineshafts and caverns near you: underground [shafts|caverns]; underground goto shaft|entrance|cavern [k]", a =>
        {
            if (Player.Instance is not { } p) return "no hero";
            var c = Blocks.Cell(p.GlobalPosition);
            var sh = CaveGen.ShaftsNear(c.X, c.Z, 3); var cv = CaveGen.CavernsNear(c.X, c.Z, 2);
            if (a.Length > 1 && a[0] == "goto")
            {
                int k = a.Length > 2 && int.TryParse(a[2], out int kk) ? Math.Max(0, kk) : 0;
                if (a[1] == "shaft" && k < sh.Count) { var s = sh[k]; p.Teleport(Blocks.W(s.x + .5f, s.y + .1f, s.z + .5f)); return $"mineshaft hub {s.x},{s.y},{s.z} ({s.levels} level(s), {s.runs} corridors)"; }
                if (a[1] == "entrance")
                {
                    var l = sh.Where(s => s.ex != int.MinValue).ToList(); if (k >= l.Count) return "no entrance near";
                    var s = l[k]; var at = World.OnGround(Blocks.M(s.ex + 3.5f), Blocks.M(s.ez + .5f), .6f); p.Teleport(at, Mathf.Pi / 2); return $"mineshaft entrance {s.ex},{s.ez} (hub {s.x},{s.y},{s.z}); laid only where the surface may be dug";
                }
                if (a[1] == "cavern" && k < cv.Count) { var v = cv[k]; p.Teleport(Blocks.W(v.x + .5f, v.y + .1f, v.z + .5f)); return $"cavern {v.x},{v.y},{v.z} radius {v.rx}x{v.rz} lake {v.lake}, {v.chests} chest(s)"; }
                return "nothing there (underground)";
            }
            var sb = new StringBuilder();
            if (a.Length == 0 || a[0] == "shafts") { sb.AppendLine($"mineshafts ({sh.Count} within 3 regions):"); foreach (var s in sh.Take(8)) sb.AppendLine($"  hub {s.x},{s.y},{s.z}  levels {s.levels}  corridors {s.runs}  entrance {(s.ex == int.MinValue ? "none" : $"{s.ex},{s.ez}")}  {Mathf.Sqrt((s.x - c.X) * (float)(s.x - c.X) + (s.z - c.Z) * (float)(s.z - c.Z)):0} m"); }
            if (a.Length == 0 || a[0] == "caverns") { sb.AppendLine($"caverns ({cv.Count} within 2 regions):"); foreach (var v in cv.Take(8)) sb.AppendLine($"  {v.x},{v.y},{v.z}  {v.rx}x{v.rz}  lake {v.lake}  chests {v.chests}  {Mathf.Sqrt((v.x - c.X) * (float)(v.x - c.X) + (v.z - c.Z) * (float)(v.z - c.Z)):0} m"); }
            sb.Append("underground goto shaft|entrance|cavern [k]");
            return sb.ToString();
        });
    }
}
