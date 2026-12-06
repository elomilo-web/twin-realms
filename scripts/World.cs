using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

public class Poi { public string Id = "", Name = "", Icon = ""; public float X, Z, R; public int Lvl; public string? Dun; public Vector3 Door; public float DoorYaw; public bool Sky; public float Y; }
public class Zone { public string Id = ""; public float X, Z, R, B, H; }

/// <summary>The overworld: heightfield terrain, sky and day/night, the Light/Shadow realm shift, vegetation and shared materials.</summary>
public partial class World : Node3D
{
    public const int N = 512; public const float Half = 256f, Cell = 1f;   // 1 m terrain grid (was 2 m: big flat facets)
    public static World? I;
    public static int Realm;                 // target realm (0 light, 1 shadow)
    public static float RealmT;              // 0..1 visual blend
    public static bool Shifting => Mathf.Abs(RealmT - Realm) > 0.001f;
    public static float TimeOfDay = 0.33f, Clock, Night, ShiftCd;
    /// <summary>World Lab: the clock stands still (the time of day is set by hand).</summary>
    public static bool FreezeTime;
    public static float[] HG = new float[(N + 1) * (N + 1)];
    public static List<Poi> Pois = new();
    public static List<Zone> Zones = new();
    public static List<Vector2[]> Roads = new();
    static List<(float x, float z, float r, float h)> _mts = new();
    public static Poi? GetPoi(string id) => Pois.Find(p => p.Id == id);

    public Node3D Over = null!;                // everything belonging to the overworld
    ShaderMaterial _terrMat = null!;
    Image? _mapImg;
    public static ImageTexture? MapTex;
    public const int MapSize = 2048;
    public static float MapExtent => Lands.Extent;
    /// <summary>World x/z to 0..1 on the map image.</summary>
    public static Vector2 MapUV(float x, float z) => new((x + MapExtent) / (2 * MapExtent), (z + MapExtent) / (2 * MapExtent));
    /// <summary>Where fast travel to a point of interest puts the player.</summary>
    public static Vector3 TravelPoint(Poi p) => p.Sky ? new Vector3(p.X, p.Y + 1.5f, p.Z + 3f) : OnGround(p.X, p.Z + (p.Id == "village" ? 9 : 6), 0.6f);
    public static ShaderMaterial? TerrainMaterial => I?._terrMat;
    public static ShaderMaterial? WaterMaterial => I?._water;

    // ---- realm-aware materials and lights
    static readonly List<(StandardMaterial3D m, Color l, Color d)> Mats = new();
    static readonly List<(OmniLight3D lt, float e, int realm)> Lamps = new();
    public static StandardMaterial3D Mat(Color light, Color? dark = null, float rough = 0.9f, float metal = 0f)
    {
        var m = new StandardMaterial3D { AlbedoColor = light, Roughness = rough, Metallic = metal };
        var d = dark ?? new Color(light.R * 0.42f + 0.06f, light.G * 0.34f + 0.04f, light.B * 0.55f + 0.13f);
        if (dark != null) d = d.Lerp(new Color(.42f, .36f, .55f), .25f); // lift hand-picked Shadow colours so buildings read as shapes, not black holes
        Mats.Add((m, light, d)); return m;
    }
    /// <summary>Realm tint for a material made elsewhere (imported models): its current colour in the Light, a darker violet one in the Shadow.</summary>
    public static void Track(StandardMaterial3D m)
    {
        var l = m.AlbedoColor; if (Mats.Exists(x => x.m == m)) return;
        Mats.Add((m, l, new Color(l.R * .55f + .06f, l.G * .45f + .04f, l.B * .7f + .13f)));
    }
    public static StandardMaterial3D WindowMat = new() { AlbedoColor = new Color(0.2f, 0.22f, 0.26f), EmissionEnabled = true, Emission = new Color(1, .75f, .4f), EmissionEnergyMultiplier = 0f };
    /// <summary>Lantern glass on lamp posts: lit like windows, but fades out when the camera is right next to it.</summary>
    public static StandardMaterial3D LampMat = new() { AlbedoColor = new Color(0.35f, 0.3f, 0.22f), EmissionEnabled = true, Emission = new Color(1, .75f, .4f), EmissionEnergyMultiplier = 0.2f,
        DistanceFadeMode = BaseMaterial3D.DistanceFadeModeEnum.PixelAlpha, DistanceFadeMinDistance = 1.5f, DistanceFadeMaxDistance = 4.5f };
    /// <summary>Shader materials that take a realm_t parameter (water, sky...).</summary>
    public static readonly List<ShaderMaterial> RealmShaders = new();
    public static OmniLight3D Lamp(Node parent, Vector3 pos, Color col, float range = 14f, float energy = 1.5f, int realmOnly = -1, bool nightOnly = true)
    {
        var l = new OmniLight3D { LightColor = col, OmniRange = range, LightEnergy = nightOnly ? 0f : energy, ShadowEnabled = false, Visible = !nightOnly, DistanceFadeEnabled = true, DistanceFadeBegin = 60f, DistanceFadeLength = 15f };
        parent.AddChild(l); l.Position = pos; Lamps.Add((l, nightOnly ? energy : -energy, realmOnly)); return l;
    }

    // =================================================================== math / noise (ported exactly from the prototype)
    static readonly byte[] Perm = new byte[512];
    static Func<float> Mul32(uint a) => () => { unchecked { a += 0x6D2B79F5u; uint t = (a ^ (a >> 15)) * (1u | a); t = (t + (t ^ (t >> 7)) * (61u | t)) ^ t; return (float)((t ^ (t >> 14)) / 4294967296.0); } };
    public static Func<float> Rng(uint seed) => Mul32(seed);
    static World()
    {
        var r = Mul32(7); var p = new int[256]; for (int i = 0; i < 256; i++) p[i] = i;
        for (int i = 255; i > 0; i--) { int j = (int)Math.Floor(r() * (i + 1)); (p[i], p[j]) = (p[j], p[i]); }
        for (int i = 0; i < 512; i++) Perm[i] = (byte)p[i & 255];
    }
    static float Smooth(float a, float b, float x) { float t = Mathf.Clamp((x - a) / (b - a), 0f, 1f); return t * t * (3 - 2 * t); }
    static float VNoise(float x, float y)
    {
        int xi = (int)Math.Floor(x), yi = (int)Math.Floor(y); float xf = x - xi, yf = y - yi, u = xf * xf * (3 - 2 * xf), v = yf * yf * (3 - 2 * yf);
        float a = Perm[(Perm[xi & 255] + yi) & 511] / 255f, b = Perm[(Perm[(xi + 1) & 255] + yi) & 511] / 255f;
        float c = Perm[(Perm[xi & 255] + yi + 1) & 511] / 255f, d = Perm[(Perm[(xi + 1) & 255] + yi + 1) & 511] / 255f;
        return Mathf.Lerp(Mathf.Lerp(a, b, u), Mathf.Lerp(c, d, u), v);
    }
    public static float Fbm(float x, float y, int o = 5) { float s = 0, a = .5f, f = 1, n = 0; for (int i = 0; i < o; i++) { s += a * VNoise(x * f, y * f); n += a; a *= .5f; f *= 2.03f; } return s / n; }
    static float DistSeg(float px, float pz, float ax, float az, float bx, float bz)
    {
        float dx = bx - ax, dz = bz - az, l2 = dx * dx + dz * dz; float t = l2 > 0 ? Mathf.Clamp(((px - ax) * dx + (pz - az) * dz) / l2, 0, 1) : 0;
        return Mathf.Sqrt((px - ax - dx * t) * (px - ax - dx * t) + (pz - az - dz * t) * (pz - az - dz * t));
    }
    public static float RoadDist(float x, float z)
    {
        float m = 1e9f;
        foreach (var r in Roads) for (int i = 0; i < r.Length - 1; i++) m = Mathf.Min(m, DistSeg(x, z, r[i].X, r[i].Y, r[i + 1].X, r[i + 1].Y));
        return m;
    }
    static float BaseHeight(float x, float z)
    {
        float d = Mathf.Sqrt(x * x + z * z) / Half;
        float mask = 1 - Smooth(.62f, .98f, d + (Fbm(x * .01f + 30, z * .01f - 8, 3) - .5f) * .25f);
        float n = Fbm(x * .0075f, z * .0075f, 5), hills = Mathf.Pow(n, 1.35f) * 34f, m = 0;
        foreach (var mt in _mts) { float dd = Mathf.Sqrt((x - mt.x) * (x - mt.x) + (z - mt.z) * (z - mt.z)) / mt.r; if (dd < 1) m += mt.h * Mathf.Pow(1 - dd, 1.7f) * (.8f + Fbm(x * .03f, z * .03f, 3) * .5f); }
        return mask * (hills + m) - (1 - mask) * 10f + 1.5f;
    }
    static float HeightFn(float x, float z)
    {
        float h = BaseHeight(x, z);
        // small natural bumps and hollows (flattened along roads), so open ground is not one smooth sheet
        if (h > 1.2f) h += (Fbm(x * .09f + 51, z * .09f - 17, 3) - .5f) * .7f * Smooth(2.5f, 6f, RoadDist(x, z)) * Smooth(1.2f, 3f, h);
        foreach (var zn in Zones) { float d = Mathf.Sqrt((x - zn.X) * (x - zn.X) + (z - zn.Z) * (z - zn.Z)); if (d < zn.R + zn.B) h = Mathf.Lerp(h, zn.H, 1 - Smooth(zn.R, zn.R + zn.B, d)); }
        return h;
    }
    public static float GroundAt(float x, float z)
    {
        float fx = (x + Half) / Cell, fz = (z + Half) / Cell;
        if (fx < 0 || fz < 0 || fx >= N || fz >= N) return ShadowGen.Inside(x, z) ? ShadowGen.GroundAt(x, z) : Lands.GroundAt(x, z);   // the Shadow Realm (ShadowGen.cs), the other lands (data/lands.json), or -9 over open sea
        int ix = (int)fx, iz = (int)fz; float u = fx - ix, v = fz - iz; int i0 = iz * (N + 1) + ix;
        float h0 = HG[i0], h1 = HG[i0 + 1], h2 = HG[i0 + N + 1], h3 = HG[i0 + N + 2];
        return u + v <= 1 ? h0 + u * (h1 - h0) + v * (h2 - h0) : h3 + (1 - u) * (h2 - h3) + (1 - v) * (h1 - h3);
    }
    /// <summary>
    /// A point on the ground the player sees: near the hero the ground is blocks of Blocks.Size (BlockGen: a column's top is round(smooth height) in block rows, so up to
    /// half a block off the smooth ground, and a step can be a whole block), so this stands on the block column's top. A lift of half a metre or
    /// more is a body's spawn point (hero, teleports): it stands on the highest column under a 0.45 m footprint so it never starts inside a block.
    /// </summary>
    public static Vector3 OnGround(float x, float z, float up = 0f)
    {
        float y = StandAt(x, z);
        if (up >= .5f) foreach (var (dx, dz) in Foot) y = Mathf.Max(y, StandAt(x + dx, z + dz));
        return new Vector3(x, y + up, z);
    }
    static readonly (float, float)[] Foot = { (.45f, 0), (-.45f, 0), (0, .45f), (0, -.45f), (.32f, .32f), (-.32f, .32f), (.32f, -.32f), (-.32f, -.32f) };
    /// <summary>
    /// Ground height to stand on at (x, z): the top of the block column (the overworld blocks, loaded or not: the generator's own rule, with the
    /// hero's digging and building once the chunk is made), or the smooth ground where there are no blocks (online server, off the block world).
    /// </summary>
    public static float StandAt(float x, float z)
    {
        float h = GroundAt(x, z);
        if (Net.Dedicated || h > (Blocks.MaxY - 3) * Blocks.Size || h < (Blocks.MinY + 3) * Blocks.Size || (Mathf.Abs(x) > Lands.Extent || Mathf.Abs(z) > Lands.Extent) && !ShadowGen.Inside(x, z)) return h;
        int bx = Blocks.Cell(x), bz = Blocks.Cell(z);
        float top = Blocks.M(Mathf.FloorToInt(GroundAt((bx + .5f) * Blocks.Size, (bz + .5f) * Blocks.Size) * Blocks.Inv + .5f));   // OverworldGen.Column (block rows, in metres)
        if (BlockWorld.StandTop(x, z, top + Blocks.Size * .5f) is float t) top = t;
        return top;
    }

    // ---- characters that are not physics bodies (villagers) and monsters that started below the block surface: put back on the blocks when they appear
    readonly List<(Node3D n, bool flat)> _snapNpcs = new(); bool _snapListed; float _snapT;
    void GroundSnapTick(float dt)
    {
        if (Net.Dedicated || Dungeon.Active || BlockWorld.Cut == null) return;
        _snapT -= dt; if (_snapT > 0) return; _snapT = .1f;
        if (!_snapListed)
        {
            _snapListed = true;
            foreach (var n in Over.FindChildren("*", "", true, false))
                if (n is Npc npc) _snapNpcs.Add((npc, Mathf.Abs(npc.GlobalPosition.Y - GroundAt(npc.GlobalPosition.X, npc.GlobalPosition.Z)) < .25f));   // flat: stood on the smooth ground, not on a floor
        }
        foreach (var (n, flat) in _snapNpcs)
        {
            if (!flat || !IsInstanceValid(n)) continue; var p = n.GlobalPosition; if (!BlockWorld.Drawn(p.X, p.Z)) continue;
            float y = StandAt(p.X, p.Z); if (Mathf.Abs(y - p.Y) > .02f) n.GlobalPosition = new Vector3(p.X, y, p.Z);
        }
        void Lift(Enemy e)
        {
            if (!IsInstanceValid(e) || e.Dead || e.Puppet || !e.Visible) return; var p = e.GlobalPosition; if (!BlockWorld.Drawn(p.X, p.Z)) return;
            if (BlockWorld.StandTop(p.X, p.Z, p.Y + .05f) is float t && t > p.Y + .02f && t - p.Y < 2.5f)
            { e.GlobalPosition = new Vector3(p.X, t + .05f, p.Z); e.Velocity = e.Velocity with { Y = 0 }; }
        }
        foreach (var e in NetEnemies) Lift(e);
        foreach (var e in NetExtra.Values) Lift(e);
    }
    /// <summary>For code that moves a body by hand (enemy leaps, knock-backs): the point on the drawn ground under p, never inside a block.</summary>
    public static Vector3 SnapToBlocks(Vector3 p)
    {
        if (!BlockWorld.Drawn(p.X, p.Z)) return p;
        return BlockWorld.StandTop(p.X, p.Z, p.Y + .05f) is float t && t > p.Y ? new Vector3(p.X, t + .02f, p.Z) : p;
    }

    // =================================================================== data
    static void LoadData()
    {
        if (Pois.Count > 0) return;
        using var doc = JsonUtil.Load("res://data/world.json"); var r = doc.RootElement;
        foreach (var p in r.GetProperty("pois").EnumerateArray())
        {
            var o = new Poi { Id = JsonUtil.S(p, "id"), Name = JsonUtil.S(p, "name"), Icon = JsonUtil.S(p, "icon"), X = JsonUtil.F(p, "x"), Z = JsonUtil.F(p, "z"), R = JsonUtil.F(p, "r"), Lvl = (int)JsonUtil.F(p, "lvl"), Dun = p.TryGetProperty("dun", out var d) ? d.GetString() : null };
            if (p.TryGetProperty("door", out var dr)) { o.Door = new Vector3(JsonUtil.F(dr, "x"), 0, JsonUtil.F(dr, "z")); o.DoorYaw = JsonUtil.F(dr, "yaw"); }
            Pois.Add(o);
        }
        foreach (var m in r.GetProperty("mountains").EnumerateArray()) _mts.Add((JsonUtil.F(m, "x"), JsonUtil.F(m, "z"), JsonUtil.F(m, "r"), JsonUtil.F(m, "h")));
        foreach (var rd in r.GetProperty("roads").EnumerateArray()) { var l = new List<Vector2>(); foreach (var pt in rd.EnumerateArray()) l.Add(new Vector2(pt[0].GetSingle(), pt[1].GetSingle())); Roads.Add(l.ToArray()); }
        foreach (var z in r.GetProperty("zones").EnumerateArray()) Zones.Add(new Zone { Id = JsonUtil.S(z, "id"), X = JsonUtil.F(z, "x"), Z = JsonUtil.F(z, "z"), R = JsonUtil.F(z, "r"), B = JsonUtil.F(z, "b"), H = JsonUtil.F(z, "h") });
        for (int iz = 0; iz <= N; iz++) for (int ix = 0; ix <= N; ix++) HG[iz * (N + 1) + ix] = HeightFn(-Half + ix * Cell, -Half + iz * Cell);
        Lands.Load();
    }

    // =================================================================== build
    /// <summary>Set by Main around AddChild: _Ready then leaves the build to <see cref="Stages"/>, which Main steps through behind the loading screen.</summary>
    public static bool Staged;
    bool _built;
    public override void _Ready()
    {
        I = this;
        Lamps.RemoveAll(l => !IsInstanceValid(l.lt));   // lamps of a world freed by "Quit to title" (the list is static)
        Over = new Node3D { Name = "Overworld" }; AddChild(Over);
        if (Staged) return;
        foreach (var _ in Stages()) { }
    }
    /// <summary>The build, one big step at a time: each (progress 0..1, stage name) is yielded just before that step runs.</summary>
    public IEnumerable<(float at, string stage)> Stages()
    {
        if (_built) yield break;
        yield return (.02f, "Reading the old maps"); LoadData();
        yield return (.12f, "Kindling the sky"); BuildEnvironment();
        yield return (.18f, "Raising the land"); BuildTerrain(); BuildWater(); BuildBounds();
        // StripVisuals: only on the online server (it never draws), frees meshes after each big step
        yield return (.34f, "Planting the forests"); BuildVegetation();
        yield return (.48f, "Sowing the meadows"); Flora.Build(Over); StripVisuals(Over);
        yield return (.58f, "Charting the far lands"); Lands.Build(Over); StripVisuals(Over); BuildMapImage();
        yield return (.72f, "Seeding the ore and herbs"); if (!Net.Dedicated) GatherDb.Spawn(Over);   // gathering is local to each player: the online server needs none
        yield return (.78f, "Laying the stones"); Builder.BuildAll(Over); StripVisuals(Over);
        yield return (.92f, "Waking the dead"); Wildlife.Spawn(Over); IndexEnemies();
        Sfx.I?.SetRealmMix(0);
        TimeOfDay = Game.D.Time;
        _built = true;
        UpdateVisuals(0, true);
        ApplyQuality();
    }

    void BuildTerrain()
    {
        int V = (N + 1) * (N + 1);
        var verts = new Vector3[V]; var norms = new Vector3[V]; var cols = new Color[V]; var uvs = new Vector2[V];
        for (int iz = 0; iz <= N; iz++) for (int ix = 0; ix <= N; ix++)
        {
            int i = iz * (N + 1) + ix; float x = -Half + ix * Cell, z = -Half + iz * Cell, h = HG[i];
            verts[i] = new Vector3(x, h, z); uvs[i] = new Vector2(ix * Cell / 7f, iz * Cell / 7f);
            float hl = HG[iz * (N + 1) + Math.Max(ix - 1, 0)], hr = HG[iz * (N + 1) + Math.Min(ix + 1, N)], hd = HG[Math.Max(iz - 1, 0) * (N + 1) + ix], hu = HG[Math.Min(iz + 1, N) * (N + 1) + ix];
            var nrm = new Vector3(hl - hr, 2 * Cell, hd - hu).Normalized(); norms[i] = nrm;
            // ground layer weights for the terrain shader (it blends the textures in assets/textures/terrain):
            // R = road, G = sand by the water, B = forest floor (same noise that places the trees), A = snow on the peaks.
            // Rock on steep slopes, grass/dirt patches and gravel patches are worked out in the shader.
            float ny = nrm.Y, rd = RoadDist(x, z);
            float road = 1 - Smooth(1.6f, 3.6f, rd), sand = 1 - Smooth(.6f, 2.0f, h);
            float forest = Smooth(.5f, .68f, Fbm(x * .02f + 3, z * .02f + 9, 3)) * .75f * (1 - Smooth(40, 46, h)) * Smooth(1.6f, 2.6f, h);
            float snow = Smooth(52, 60, h) * Smooth(.5f, .78f, ny);
            cols[i] = new Color(road, sand, forest, snow);
        }
        var idx = new int[N * N * 6]; int k = 0;
        for (int iz = 0; iz < N; iz++) for (int ix = 0; ix < N; ix++)
        {
            int i0 = iz * (N + 1) + ix, i1 = i0 + 1, i2 = i0 + N + 1, i3 = i2 + 1;
            idx[k++] = i0; idx[k++] = i1; idx[k++] = i2; idx[k++] = i1; idx[k++] = i3; idx[k++] = i2;
        }
        var sh = new Shader { Code = TerrainShader };
        if (Net.Dedicated)
        {
            // the online server never draws: collision only (the same triangles), no mesh, no ground textures (saves a lot of memory)
            _terrMat = new ShaderMaterial { Shader = sh };
            var sbody = new StaticBody3D { Name = "Terrain", CollisionLayer = 1 };
            sbody.AddChild(GridCollision(HG, N + 1, -Half, -Half, Cell));
            Over.AddChild(sbody);
            return;
        }
        var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts; arrays[(int)Mesh.ArrayType.Normal] = norms; arrays[(int)Mesh.ArrayType.Color] = cols;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs; arrays[(int)Mesh.ArrayType.TexUV2] = new Vector2[verts.Length]; arrays[(int)Mesh.ArrayType.Index] = idx;
        var mesh = new ArrayMesh(); mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);

        _terrMat = new ShaderMaterial { Shader = sh }; _terrMat.SetShaderParameter("realm_t", 0f);
        // data/look.json "terrain"."_set": which folder under assets/textures holds the ground textures ("terrain" = ambientCG photos, "terrain_painted" = the painted pack)
        string terrSet = "terrain";
        using (var ls = JsonUtil.Load("res://data/look.json"))
            if (ls.RootElement.TryGetProperty("terrain", out var ts)) terrSet = JsonUtil.S(ts, "_set", "terrain");
        if (!ResourceLoader.Exists($"res://assets/textures/{terrSet}/grass_col.jpg")) terrSet = "terrain";
        foreach (var layer in new[] { "grass", "meadow", "gravel", "rock", "sand", "forest" })
        {
            string col = $"res://assets/textures/{terrSet}/{layer}_col.jpg", nrm = $"res://assets/textures/{terrSet}/{layer}_nrm.jpg", ao = $"res://assets/textures/{terrSet}/{layer}_ao.jpg";
            if (ResourceLoader.Exists(ao)) _terrMat.SetShaderParameter(layer + "_ao", GD.Load<Texture2D>(ao));
            if (ResourceLoader.Exists(col)) _terrMat.SetShaderParameter(layer + "_col", GD.Load<Texture2D>(col));
            if (ResourceLoader.Exists(nrm)) _terrMat.SetShaderParameter(layer + "_nrm", GD.Load<Texture2D>(nrm));
        }
        TerrainLook(_terrMat, out _, out _);
        var body = new StaticBody3D { Name = "Terrain", CollisionLayer = 1 };
        body.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = _terrMat });
        TileCollision(body, verts, N, -Half, -Half, Cell, 32);
        Over.AddChild(body);
    }

    /// <summary>
    /// data/look.json "terrain": tile sizes and colour grading of the ground textures, then the chosen texture set's own block
    /// ("terrain"."&lt;_set&gt;") laid over them. rootOnly = the values before the set's block (the grass blades match those).
    /// </summary>
    static void TerrainLook(ShaderMaterial m, out Dictionary<string, Variant> all, out Dictionary<string, Variant> rootOnly)
    {
        rootOnly = new(); all = new();
        using var ld = JsonUtil.Load("res://data/look.json");
        if (!ld.RootElement.TryGetProperty("terrain", out var tc)) return;
        string terrSet = JsonUtil.S(tc, "_set", "terrain");
        if (!ResourceLoader.Exists($"res://assets/textures/{terrSet}/grass_col.jpg")) terrSet = "terrain";
        static void Read(JsonElement o, Dictionary<string, Variant> into)
        {
            foreach (var p in o.EnumerateObject())
            {
                if (p.Name.StartsWith("_")) continue;
                if (p.Value.ValueKind == JsonValueKind.Number) into[p.Name] = p.Value.GetSingle();
                else if (p.Value.ValueKind == JsonValueKind.String) { try { into[p.Name] = Color.FromHtml(p.Value.GetString()!); } catch { } }
            }
        }
        Read(tc, rootOnly); foreach (var kv in rootOnly) all[kv.Key] = kv.Value;
        if (tc.TryGetProperty(terrSet, out var ov) && ov.ValueKind == JsonValueKind.Object) Read(ov, all);
        foreach (var kv in all) m.SetShaderParameter(kv.Key, kv.Value);
    }
    /// <summary>Dev menu / World Lab: look.json "terrain" again on the home ground, the other lands' ground (with their own look) and the grass roots.</summary>
    public void ApplyTerrainLook()
    {
        if (_terrMat == null || Net.Dedicated) return;
        TerrainLook(_terrMat, out var all, out var root);
        Lands.ReapplyLook(all);
        Flora.ApplyGroundLook(root);
    }

    // =================================================================== World Lab rebuilds (scripts/dev/WorldLab.cs; main thread, blocks not being made)
    /// <summary>The home island's shape from data/world.json again (mountains, roads, flattened zones): a new height grid, swapped in whole.</summary>
    static void ReloadShape()
    {
        using var doc = JsonUtil.Load("res://data/world.json"); var r = doc.RootElement;
        var mts = new List<(float x, float z, float r, float h)>(); var roads = new List<Vector2[]>(); var zones = new List<Zone>();
        if (r.TryGetProperty("mountains", out var ms)) foreach (var m in ms.EnumerateArray()) mts.Add((JsonUtil.F(m, "x"), JsonUtil.F(m, "z"), JsonUtil.F(m, "r"), JsonUtil.F(m, "h")));
        if (r.TryGetProperty("roads", out var rs)) foreach (var rd in rs.EnumerateArray()) { var l = new List<Vector2>(); foreach (var pt in rd.EnumerateArray()) l.Add(new Vector2(pt[0].GetSingle(), pt[1].GetSingle())); roads.Add(l.ToArray()); }
        if (r.TryGetProperty("zones", out var zs)) foreach (var z in zs.EnumerateArray()) zones.Add(new Zone { Id = JsonUtil.S(z, "id"), X = JsonUtil.F(z, "x"), Z = JsonUtil.F(z, "z"), R = JsonUtil.F(z, "r"), B = JsonUtil.F(z, "b"), H = JsonUtil.F(z, "h") });
        _mts = mts; Roads = roads; Zones = zones;
        var hg = new float[(N + 1) * (N + 1)];
        for (int iz = 0; iz <= N; iz++) for (int ix = 0; ix <= N; ix++) hg[iz * (N + 1) + ix] = HeightFn(-Half + ix * Cell, -Half + iz * Cell);
        HG = hg;
    }
    /// <summary>World Lab: the home island's far terrain again (shape from world.json, look from look.json), with new collision tiles under the block square's cut.</summary>
    public void RebuildTerrain()
    {
        if (Net.Dedicated) return;
        ReloadShape();
        if (Over.GetNodeOrNull<Node>("Terrain") is { } old)
        {
            var shapes = new HashSet<CollisionShape3D>(); foreach (var c in old.GetChildren()) if (c is CollisionShape3D cs) shapes.Add(cs);
            BlockWorld.GroundTiles.RemoveAll(t => shapes.Contains(t.s));
            Over.RemoveChild(old); old.QueueFree();
        }
        BuildTerrain(); BlockWorld.ReapplyCut();
        _lastRealmT = -1f;   // realm tint on the new material at the next frame
    }
    /// <summary>World Lab: the home island's trees, rocks, bushes and flowers again (data/env.json; also after the terrain moved).</summary>
    public void RebuildVegetation()
    {
        if (Net.Dedicated) return;
        if (_veg != null && IsInstanceValid(_veg)) { Over.RemoveChild(_veg); _veg.QueueFree(); }
        _veg = null; Kit.ResetCfg();
        BuildVegetation(); ApplyQuality();
    }
    /// <summary>World Lab: the streamed ground cover again (data/flora.json): new layers and materials, chunks made again around the camera.</summary>
    public void RebuildFlora()
    {
        if (Net.Dedicated) return;
        if (Over.GetNodeOrNull<Node>("Flora") is { } old) { Over.RemoveChild(old); old.QueueFree(); }
        Flora.Build(Over); ApplyQuality(); _lastRealmT = -1f;
    }

    /// <summary>
    /// Terrain collision in square tiles (tile = cells per side) instead of one shape, so the block world can switch off the tiles it
    /// covers (BlockWorld.SetCut). Same triangles as the drawn ground. verts are the (n+1) x (n+1) grid points.
    /// </summary>
    public static void TileCollision(Node body, Vector3[] verts, int n, float x0, float z0, float cell, int tile, int from = 0, int to = int.MaxValue)
    {
        int n1 = n + 1, nt = (n + tile - 1) / tile;
        for (int k = Math.Max(0, from); k < Math.Min(to, nt * nt); k++)   // (from..to: a piece of the tiles, row by row; Lands makes far lands' ground a piece at a time)
            {
                int tz = k / nt * tile, tx = k % nt * tile;
                int ex = Math.Min(tx + tile, n), ez = Math.Min(tz + tile, n); var faces = new List<Vector3>((ex - tx) * (ez - tz) * 6);
                for (int iz = tz; iz < ez; iz++) for (int ix = tx; ix < ex; ix++)
                {
                    int i0 = iz * n1 + ix, i1 = i0 + 1, i2 = i0 + n1, i3 = i2 + 1;
                    faces.Add(verts[i0]); faces.Add(verts[i1]); faces.Add(verts[i2]); faces.Add(verts[i1]); faces.Add(verts[i3]); faces.Add(verts[i2]);
                }
                var cs = new CollisionShape3D { Shape = new ConcavePolygonShape3D { Data = faces.ToArray() } }; body.AddChild(cs);
                BlockWorld.RegisterGroundTile(new Rect2(x0 + tx * cell, z0 + tz * cell, (ex - tx) * cell, (ez - tz) * cell), cs);
            }
    }

    /// <summary>
    /// Online server only: drops the meshes of everything built so far (the server never draws, but a headless Godot keeps every mesh in memory).
    /// Collision shapes, nodes and scripts stay, so walls, floors and enemies behave exactly as before.
    /// </summary>
    public static void StripVisuals(Node root)
    {
        if (!Net.Dedicated) return;
        // loaded models stay alive until .NET collects their C# wrappers: collect now, so what was dropped is really freed
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var stack = new Stack<Node>(); stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n is MeshInstance3D mi && n is not Enemy) mi.Mesh = null;
            else if (n is MultiMeshInstance3D mm) mm.Multimesh = null;
            foreach (var c in n.GetChildren()) stack.Push(c);
        }
    }

    /// <summary>
    /// Online server: terrain collision as a height grid (same height points as the drawn ground, a small fraction of the memory of a triangle shape).
    /// heights[iz * n1 + ix] at (x0 + ix * cell, z0 + iz * cell). The shape is scaled by cell, so the heights are stored divided by it.
    /// </summary>
    public static CollisionShape3D GridCollision(float[] heights, int n1, float x0, float z0, float cell)
    {
        var data = new float[n1 * n1];
        for (int i = 0; i < data.Length; i++) data[i] = heights[i] / cell;
        var shape = new HeightMapShape3D { MapWidth = n1, MapDepth = n1, MapData = data };
        float span = (n1 - 1) * cell;
        return new CollisionShape3D { Shape = shape, Position = new Vector3(x0 + span / 2, 0, z0 + span / 2), Scale = Vector3.One * cell };
    }

    const string TerrainShader = @"
shader_type spatial;
render_mode specular_schlick_ggx;
// Textured ground: grass, patchy grass/dirt, gravel, rock on slopes, sand by the water, forest floor under trees, snow on peaks.
// Vertex COLOR carries the weights worked out on the CPU (R road, G sand, B forest, A snow); the rest comes from noise and slope.
// Each texture is read twice at two scales and rotated, and the two are mixed by noise, so the tiling does not show.
uniform float realm_t = 0.0;
uniform sampler2D grass_col : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D meadow_col : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D gravel_col : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D rock_col : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D sand_col : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D forest_col : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D grass_nrm : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D meadow_nrm : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D gravel_nrm : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D rock_nrm : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D sand_nrm : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D forest_nrm : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D grass_ao : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D meadow_ao : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D gravel_ao : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D rock_ao : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D sand_ao : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D forest_ao : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform float ao_strength = 0.8;
uniform float grass_tile = 3.5;      // metres per texture repeat
uniform float meadow_tile = 5.0;
uniform float gravel_tile = 2.5;
uniform float rock_tile = 6.0;
uniform float sand_tile = 4.0;
uniform float forest_tile = 3.0;
uniform vec3 grass_tint : source_color = vec3(1.0);
uniform vec3 meadow_tint : source_color = vec3(1.0);
uniform vec3 forest_tint : source_color = vec3(1.0);
uniform vec3 road_tint : source_color = vec3(1.0);
uniform vec3 rock_tint : source_color = vec3(1.0);
uniform vec3 sand_tint : source_color = vec3(1.0);
uniform float saturation = 1.0;
uniform float brightness = 1.0;
uniform float normal_depth = 0.8;
uniform float meadow_amount = 0.55;   // how much of the open grass has dirt patches
uniform float gravel_amount = 0.5;    // loose gravel patches in the open
varying vec3 wpos;
varying vec3 wnrm;
global uniform vec4 vox_rect;   // the block world's square around the player (BlockWorld.SetCut): the blocks are drawn there instead
uniform float vox_cut = 1.0;    // 0 on ground the blocks never replace (the sky islands float far above the block world's top)
// A-05 (the bright line at the edge of the block square): a block top sits up to half a metre under the smooth ground, and the smooth
// ground used to stop exactly at the square's edge, so at a low angle the sky showed through that slit all along the edge. Now the smooth
// ground carries on vox_inset metres into the square and is pushed vox_drop metres down there: it dives under the blocks instead of ending in the air.
uniform float vox_inset = 4.0;
uniform float vox_drop = 1.5;
uniform float under_fill = 0.0; // faint light on faces that look down (the rock under a sky island, which no sun, moon or sky ambient reaches)
float h21(vec2 p){ return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
float vn(vec2 p){ vec2 i = floor(p); vec2 f = fract(p); f = f*f*(3.0-2.0*f); return mix(mix(h21(i), h21(i+vec2(1.0,0.0)), f.x), mix(h21(i+vec2(0.0,1.0)), h21(i+vec2(1.0,1.0)), f.x), f.y); }
float fb(vec2 p){ return vn(p)*0.5 + vn(p*2.07)*0.25 + vn(p*4.13)*0.125 + vn(p*8.3)*0.0625 + 0.03; }
const mat2 ROT = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80));
vec3 tex2(sampler2D s, vec2 p, float k){ return mix(texture(s, p).rgb, texture(s, ROT * p * 0.43 + vec2(0.37, 0.71)).rgb, k); }
// height-aware blend: where a layer is thin, its bright/raised bits show first (gravel between grass, grass tufts on dirt)
float hb(float w, float h){ return smoothstep(0.0, 1.0, clamp(w * 1.6 - 0.3 + (h - 0.5) * 0.6, 0.0, 1.0)); }
float lum(vec3 c){ return dot(c, vec3(0.3, 0.59, 0.11)); }
void vertex(){
  wpos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
  wnrm = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
  // inside the block square: sink (the textures still read the true position in wpos; the terrain meshes are not rotated or scaled)
  if (vox_cut > 0.5 && wpos.x > vox_rect.x && wpos.z > vox_rect.y && wpos.x < vox_rect.z && wpos.z < vox_rect.w) VERTEX.y -= vox_drop;
  // the terrain mesh has no tangents: build them from the world X/Z axes the textures are laid along
  vec3 tg = vec3(1.0, 0.0, 0.0) - NORMAL * NORMAL.x;
  if (dot(tg, tg) < 1e-4) tg = vec3(0.0, 0.0, 1.0) - NORMAL * NORMAL.z;   // a face looking along X (cliff walls, sky island sides): no NaN tangent (black)
  TANGENT = normalize(tg);
  BINORMAL = normalize(cross(TANGENT, NORMAL));
}
void fragment(){
  vec2 p = wpos.xz;
  if (vox_cut > 0.5 && p.x > vox_rect.x + vox_inset && p.y > vox_rect.y + vox_inset && p.x < vox_rect.z - vox_inset && p.y < vox_rect.w - vox_inset) discard;
  float k = smoothstep(0.35, 0.65, fb(p * 0.05 + 3.1));                 // which of the two texture reads shows
  float macro = fb(p * 0.012), patchy = fb(p * 0.06 + 11.0), grit = fb(p * 0.045 + 31.0);
  float slope = 1.0 - clamp(wnrm.y, 0.0, 1.0);

  vec3 grass = tex2(grass_col, p / grass_tile, k) * grass_tint;
  vec3 meadow = tex2(meadow_col, p / meadow_tile, k) * meadow_tint;
  vec3 gravel = tex2(gravel_col, p / gravel_tile, k);
  vec3 sand = tex2(sand_col, p / sand_tile, k) * sand_tint;
  vec3 forest = tex2(forest_col, p / forest_tile, k) * forest_tint;
  // rock: three projections so steep faces are not stretched
  vec3 bw = pow(abs(wnrm), vec3(4.0)); bw /= (bw.x + bw.y + bw.z);
  vec3 rock = (texture(rock_col, wpos.zy / rock_tile).rgb * bw.x + texture(rock_col, p / rock_tile).rgb * bw.y + texture(rock_col, wpos.xy / rock_tile).rgb * bw.z) * rock_tint;
  vec3 road = mix(gravel, sand * 0.85, 0.45 + 0.3 * (patchy - 0.5)) * road_tint;

  float wMeadow = hb(smoothstep(0.42, 0.72, patchy + (macro - 0.5) * 0.4) * meadow_amount, lum(meadow) * 2.0);
  float wGravel = hb(smoothstep(0.6, 0.74, grit) * gravel_amount, lum(gravel) * 1.6);
  float wForest = hb(COLOR.b, lum(forest) * 2.2);
  float wRoad = hb(COLOR.r, lum(road) * 1.8);
  float wSand = hb(COLOR.g, lum(sand) * 1.5);
  float wRock = hb(max(smoothstep(0.2, 0.36, slope + (patchy - 0.5) * 0.12), smoothstep(34.0, 46.0, wpos.y) * 0.85), lum(rock) * 2.0);
  float wSnow = COLOR.a;
  // UV2 (the other lands): x = extra rock (rocky biomes), y = volcanic ash
  wRock = max(wRock, hb(UV2.x * (0.55 + patchy * 0.9), lum(rock) * 2.0));

  vec3 c = grass;
  c = mix(c, meadow, wMeadow);
  c = mix(c, forest, wForest);
  c = mix(c, gravel, wGravel * (1.0 - COLOR.b));
  c = mix(c, road, wRoad);
  c = mix(c, sand, wSand);
  c = mix(c, rock, wRock);
  c = mix(c, vec3(0.9, 0.93, 0.97), wSnow);
  c = mix(c, c * vec3(0.36, 0.33, 0.32), UV2.y * (0.55 + 0.45 * patchy));
  c *= (0.84 + 0.32 * macro);                                             // large soft light/dark patches seen from afar
  // macro variation: world-space noise at ~37 m and ~113 m moves brightness and hue by about 8 %, so wide areas are not uniform
  float dist = length(VERTEX);
  float m37 = fb(p / 37.0 + vec2(7.3, 1.9)), m113 = fb(p / 113.0 + vec2(-4.1, 12.7));
  float mv = (m37 - 0.5) * 0.6 + (m113 - 0.5) * 1.0;
  c *= 1.0 + 0.16 * mv;
  c *= vec3(1.0 + 0.08 * (m113 - 0.5), 1.0, 1.0 - 0.08 * (m113 - 0.5));  // warm / cool drift
  // slope shading: steep ground turns darker and toward the rock colour, hollows (low macro height) a touch darker
  float steep = smoothstep(0.12, 0.42, slope);
  c = mix(c, rock * 0.8, steep * 0.35 * (1.0 - wSnow));
  c *= 1.0 - 0.28 * steep * (1.0 - wSnow);
  c *= 0.94 + 0.06 * smoothstep(0.0, 1.0, wnrm.y);
  // aerial perspective: very far ground loses saturation and lifts slightly toward a hazy grey-blue
  float far = smoothstep(150.0, 600.0, dist);
  c = mix(c, vec3(lum(c)) * vec3(0.95, 1.0, 1.08) + vec3(0.015, 0.02, 0.03), far * 0.3);
  c = mix(vec3(lum(c)), c, saturation) * brightness;

  // normal and ambient-occlusion maps follow the same layer weights as the colour
  float wG = wGravel * (1.0 - COLOR.b);
  vec3 nG = texture(grass_nrm, p / grass_tile).rgb; float ao = texture(grass_ao, p / grass_tile).r;
  nG = mix(nG, texture(meadow_nrm, p / meadow_tile).rgb, wMeadow); ao = mix(ao, texture(meadow_ao, p / meadow_tile).r, wMeadow);
  nG = mix(nG, texture(forest_nrm, p / forest_tile).rgb, wForest); ao = mix(ao, texture(forest_ao, p / forest_tile).r, wForest);
  nG = mix(nG, texture(gravel_nrm, p / gravel_tile).rgb, max(wG, wRoad)); ao = mix(ao, texture(gravel_ao, p / gravel_tile).r, max(wG, wRoad));
  nG = mix(nG, texture(sand_nrm, p / sand_tile).rgb, wSand); ao = mix(ao, texture(sand_ao, p / sand_tile).r, wSand);
  nG = mix(nG, texture(rock_nrm, p / rock_tile).rgb, wRock * bw.y); ao = mix(ao, texture(rock_ao, p / rock_tile).r, wRock);
  nG = mix(nG, vec3(0.5, 0.5, 1.0), max(wRock * (1.0 - bw.y), wSnow));
  ao = mix(1.0, ao, ao_strength * (1.0 - wSnow));
  c *= mix(1.0, ao, 0.5); AO = ao; AO_LIGHT_AFFECT = 0.35;
  NORMAL_MAP = nG; NORMAL_MAP_DEPTH = normal_depth * (1.0 - 0.7 * smoothstep(40.0, 200.0, dist));  // fade fine detail with distance

  float l = lum(c);
  vec3 sh = vec3(l * 0.5, l * 0.38, l * 0.85) + vec3(0.03, 0.01, 0.06);
  float vein = 1.0 - smoothstep(0.0, 0.03, abs(fb(p * 0.028 + vec2(5.0, -9.0)) - 0.5));
  sh = mix(sh, vec3(0.78, 0.22, 0.6), vein * 0.5 * step(2.0, wpos.y));
  ALBEDO = mix(c, sh, realm_t);
  EMISSION = ALBEDO * under_fill * (0.35 + 0.65 * smoothstep(0.1, -0.7, wnrm.y));
  ROUGHNESS = clamp(mix(0.92, 0.6, wSnow) + 0.1 * (m37 - 0.5) + 0.12 * (m113 - 0.5), 0.5, 1.0); SPECULAR = 0.25;
}";

    void BuildMapImage()
    {
        // the whole world, -MapExtent..MapExtent on both axes (home island, the other lands, sky islands, bridges)
        _mapImg = Lands.MapImage(MapSize);
        MapTex = ImageTexture.CreateFromImage(_mapImg);
    }

    void BuildBounds()
    {
        var b = new StaticBody3D { Name = "Bounds", CollisionLayer = 1 };
        // the edge of the whole world (home island, the lands, the sky), and a sea floor under the open sea between the lands
        float e = MapExtent - 6f, t = 4f, h = 1200f;
        void Wall(Vector3 pos, Vector3 size) { b.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size }, Position = pos + Vector3.Up * 300f }); }
        Wall(new Vector3(0, 0, -e), new Vector3(2 * e, h, t)); Wall(new Vector3(0, 0, e), new Vector3(2 * e, h, t));
        Wall(new Vector3(-e, 0, 0), new Vector3(t, h, 2 * e)); Wall(new Vector3(e, 0, 0), new Vector3(t, h, 2 * e));
        // the catch floor sits under the block world's bedrock (2026-12-05: it was at -13 m, an invisible floor that stopped every hero and monster digging or falling deeper)
        // Boxes, not a WorldBoundaryShape3D: under Jolt Physics a world boundary is only a finite square round the body's origin
        // (physics/jolt_physics_3d/limits/world_boundary_shape_size, 2000 m by default), so far lands past 1000 m (Drowned Bastion at z 1093)
        // and the Shadow Realm at x 9000 had no floor under them at all (autoplay round 4: a hero fell to y -339)
        Blocks.Load(); float fy = Mathf.Min(-13f, Blocks.MinY * Blocks.Size - .5f), th = 40f;
        int nt = 4; float tile = 2f * (e + 100f) / nt;
        for (int ix = 0; ix < nt; ix++) for (int iz = 0; iz < nt; iz++)
            b.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(tile, th, tile) }, Position = new Vector3(-(e + 100f) + (ix + .5f) * tile, fy - th * .5f, -(e + 100f) + (iz + .5f) * tile) });
        ShadowGen.Load();
        if (ShadowGen.Radius > 0)
        {
            float sr = 2f * (ShadowGen.Radius + 100f);
            b.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(sr, th, sr) }, Position = new Vector3(ShadowGen.Cx, fy - th * .5f, ShadowGen.Cz) });
        }
        Over.AddChild(b);
    }

    // =================================================================== vegetation (MultiMesh)
    static ArrayMesh Merge(params (Mesh m, Transform3D t)[] parts)
    {
        var st = new SurfaceTool();
        foreach (var p in parts) st.AppendFrom(p.m, 0, p.t);
        return st.Commit();
    }
    static Transform3D T(Vector3 pos, Vector3? scale = null, Vector3? rot = null)
    {
        var basis = Basis.Identity; if (rot.HasValue) basis = Basis.FromEuler(rot.Value); if (scale.HasValue) basis = basis.Scaled(scale.Value);
        return new Transform3D(basis, pos);
    }

    void BuildVegetation()
    {
        var rg = Mul32(20261107u);
        float R(float a, float b) => a + rg() * (b - a);
        var pines = new List<Transform3D>(); var oaks = new List<Transform3D>(); var rocks = new List<Transform3D>(); var rockKit = new List<Transform3D>(); var flowers = new List<(Transform3D, Color)>();
        _veg = new Node3D { Name = "Vegetation" }; Over.AddChild(_veg);   // one holder, so the World Lab can rebuild it
        var col = new StaticBody3D { Name = "TreeColliders", CollisionLayer = 1 }; _veg.AddChild(col);
        TreeChop.Prune(); SceneryLod.Prune();   // 2026-12-04 choppable trees (TreeChop.cs): forget the trees (and far meshes) of an older vegetation
        int tries = 0;
        while ((pines.Count + oaks.Count) < 1100 && tries++ < 9000)
        {
            float x = R(-Half + 14, Half - 14), z = R(-Half + 14, Half - 14); float h = GroundAt(x, z);
            if (h < 1.6f || h > 44f || FreeSpot(x, z, 3f) == false) continue;
            float n = Fbm(x * .02f + 3, z * .02f + 9, 3); if (n < .38f && rg() < .85f) continue;
            float ny = (GroundAt(x + 2, z) - GroundAt(x - 2, z)); if (Mathf.Abs(ny) > 3.5f) continue;
            float sc = R(.8f, 1.4f); var tf = T(new Vector3(x, h - 0.1f, z), new Vector3(sc, sc * R(.9f, 1.25f), sc), new Vector3(0, R(0, Mathf.Tau), 0));
            if (h > 11f || rg() < .35f) pines.Add(tf); else oaks.Add(tf);
            var tcs = new CollisionShape3D { Shape = new CylinderShape3D { Radius = 0.45f * sc, Height = 3f }, Position = new Vector3(x, h + 1.4f, z) };
            col.AddChild(tcs); TreeChop.AddCollider(tcs, x, z, .45f * sc);   // switched off while the tree is felled
        }
        for (int i = 0; i < 260; i++)
        {
            float x = R(-Half + 12, Half - 12), z = R(-Half + 12, Half - 12), h = GroundAt(x, z); if (h < 1.2f || !FreeSpot(x, z, 1.5f)) continue;
            float s = R(.5f, 2.2f); rocks.Add(T(new Vector3(x, h + s * .15f, z), new Vector3(s * R(.8f, 1.4f), s * R(.5f, 1f), s * R(.8f, 1.4f)), new Vector3(R(0, 3), R(0, 6), R(0, 3))));
            rockKit.Add(T(new Vector3(x, h - s * .12f, z), Vector3.One * s, new Vector3(0, x * 1.7f + z, 0)));   // kit rocks: flat bottom, upright
        }
        for (int i = 0; i < 700; i++)
        {
            float x = R(-110, 110), z = R(-110, 110), h = GroundAt(x, z); if (h < 1.5f || h > 14f || RoadDist(x, z) < 3f) continue;
            var c = new[] { new Color(1, .45f, .55f), new Color(1, .9f, .3f), Colors.White, new Color(.7f, .5f, 1f), new Color(1, .6f, .2f) }[(int)(rg() * 5) % 5];
            flowers.Add((T(new Vector3(x, h + .12f, z), new Vector3(.12f, .12f, .12f)), c));
        }
        if (Kit.Available) { SceneryLod.Begin(); try { KitVegetation(pines, oaks, rockKit, flowers); } finally { SceneryLod.End(); } return; }   // one batch: far cells merge every model (SceneryLod.cs)
        // pines: four jagged drooping tiers; oaks: clusters of faceted noise blobs (scripts/Gfx.cs)
        var pineFol = Gfx.Pine(3);
        Mesh Blob(float r, uint seed) => Gfx.Lumpy(new SphereMesh { Radius = r, Height = r * 2, RadialSegments = 9, Rings = 6 }, r * .22f, 1.1f / r, seed, .9f);
        var oakFol = Merge(
            (Blob(1.6f, 1), T(new Vector3(0, 4.4f, 0), new Vector3(1.2f, 1.0f, 1.2f))),
            (Blob(1.15f, 2), T(new Vector3(1.35f, 3.7f, 0.5f))),
            (Blob(1.1f, 3), T(new Vector3(-1.15f, 3.95f, -0.7f))),
            (Blob(.95f, 4), T(new Vector3(.2f, 5.4f, -.5f))),
            (Blob(.9f, 5), T(new Vector3(-.4f, 3.5f, 1.2f))));
        var trunkP = new CylinderMesh { TopRadius = 0.18f, BottomRadius = 0.3f, Height = 2.6f, RadialSegments = 6 };
        var trunkO = new CylinderMesh { TopRadius = 0.25f, BottomRadius = 0.45f, Height = 3.2f, RadialSegments = 6 };
        var bark = Gfx.Tex(Mat(new Color(.36f, .25f, .17f), new Color(.1f, .08f, .13f)), "bark", 1.5f, true, 1.5f);
        var pineMat = Mat(new Color(.2f, .42f, .21f), new Color(.1f, .12f, .2f)); pineMat.VertexColorUseAsAlbedo = true;
        var oakMat = Mat(new Color(.34f, .58f, .23f), new Color(.2f, .12f, .3f)); oakMat.VertexColorUseAsAlbedo = true;
        var rockMat = Gfx.Tex(Mat(new Color(.6f, .59f, .56f), new Color(.2f, .17f, .26f), 1f), "rock", 4f, true, 1.2f);
        // per-tree tint so a forest is not one flat green (yellowish, bluish, darker)
        Color Tint(int i) { float k = (float)i * 0.618034f % 1f, j = (float)i * 0.414213f % 1f; return new Color(.82f + .3f * k, .86f + .22f * j, .8f + .2f * (1 - k)); }
        Multi(Merge((trunkP, T(new Vector3(0, 1.3f, 0)))), bark, pines);
        Multi(pineFol, pineMat, pines, Tint);
        Multi(Merge((trunkO, T(new Vector3(0, 1.6f, 0)))), bark, oaks);
        Multi(oakFol, oakMat, oaks, Tint);
        var rA = new List<Transform3D>(); var rB = new List<Transform3D>(); for (int i = 0; i < rocks.Count; i++) (i % 2 == 0 ? rA : rB).Add(rocks[i]);
        Multi(Gfx.Boulder(0), rockMat, rA); Multi(Gfx.Boulder(1), rockMat, rB);
        // flowers with per-instance colour
        var fm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, Mesh = new SphereMesh { Radius = 1f, Height = 2f, RadialSegments = 5, Rings = 3 }, InstanceCount = flowers.Count };
        for (int i = 0; i < flowers.Count; i++) { fm.SetInstanceTransform(i, flowers[i].Item1); fm.SetInstanceColor(i, flowers[i].Item2); }
        _veg.AddChild(new MultiMeshInstance3D { Multimesh = fm, MaterialOverride = new StandardMaterial3D { VertexColorUseAsAlbedo = true } });
    }
    Node3D? _veg;

    void Multi(Mesh mesh, Material mat, List<Transform3D> list, Func<int, Color>? tint = null)
    {
        if (list.Count == 0) return;
        var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = tint != null, Mesh = mesh, InstanceCount = list.Count };
        for (int i = 0; i < list.Count; i++) { mm.SetInstanceTransform(i, list[i]); if (tint != null) mm.SetInstanceColor(i, tint(i)); }
        (_veg ?? Over).AddChild(new MultiMeshInstance3D { Multimesh = mm, MaterialOverride = mat });
    }

    /// <summary>Kit models (data/env.json) in the same spots the procedural trees, rocks and flowers would use, plus bushes and ferns.</summary>
    void KitVegetation(List<Transform3D> pines, List<Transform3D> oaks, List<Transform3D> rocks, List<(Transform3D t, Color c)> flowers)
    {
        var cfg = Kit.Cfg; float treeVis = cfg.TryGetProperty("trees", out var tr) ? JsonUtil.F(tr, "visEnd", 300f) : 300f;
        // per-tree tint so a forest is not one flat green
        // (red kept lower: the lime-topped kit canopies turned orange under the warm sun)
        Color Tint(int i) { float k = (float)i * 0.618034f % 1f, j = (float)i * 0.414213f % 1f; return new Color(.68f + .2f * k, .86f + .16f * j, .74f + .16f * (1 - k)); }
        void Spread(List<Kit.Model> models, List<Transform3D> list, float vis, Func<int, Color>? tint = null, bool trees = false)
        {
            if (models.Count == 0 || list.Count == 0) return;
            for (int v = 0; v < models.Count; v++)
            {
                var p = Kit.Get(models[v].Name); if (p == null) continue;
                var local = new Transform3D(Basis.Identity.Scaled(Vector3.One * models[v].Scale), Vector3.Zero) * p.Xf;
                var mine = new List<Transform3D>(); var cols = new List<Color>();
                for (int i = v; i < list.Count; i += models.Count) { mine.Add(list[i] * local); cols.Add(tint?.Invoke(i) ?? Colors.White); }
                Chunked(Flora.Windy(p.Mesh), mine, tint != null ? cols : null, vis, _veg, trees ? TreeChop.Register : null);   // trees: choppable (TreeChop.cs)
            }
        }
        // leafy trees in the lowlands, pines higher up (same spots; chosen by a hash, so the seed sequence is untouched)
        float oakBelow = JsonUtil.F(tr, "oakBelow", 18f), oakShare = JsonUtil.F(tr, "oakShare", .6f);
        var kp = new List<Transform3D>(); var ko = new List<Transform3D>(); int n = 0;
        // size variety per tree (env.json trees.variety): own width and height, a few giants, a slight lean; from a hash of the spot, so nothing else moves
        float[] wR = { .8f, 1.3f }, hR = { .75f, 1.45f }, gR = { 1.7f, 2.4f }; float giantShare = .06f, lean = 4f;
        if (tr.TryGetProperty("variety", out var va))
        {
            float[] A(string k, float[] d) => va.TryGetProperty(k, out var a) && a.GetArrayLength() == 2 ? new[] { a[0].GetSingle(), a[1].GetSingle() } : d;
            wR = A("width", wR); hR = A("height", hR); gR = A("giant", gR); giantShare = JsonUtil.F(va, "giantShare", giantShare); lean = JsonUtil.F(va, "lean", lean);
        }
        Transform3D Vary(Transform3D t)
        {
            float x = t.Origin.X, z = t.Origin.Z;
            float H(float s) { float v = Mathf.Sin(x * 12.9898f + z * 78.233f + s) * 43758.5453f; return v - Mathf.Floor(v); }
            float w = Mathf.Lerp(wR[0], wR[1], H(1)), hgt = Mathf.Lerp(hR[0], hR[1], H(2));
            if (H(3) < giantShare) { float g = Mathf.Lerp(gR[0], gR[1], H(4)); w *= g; hgt *= g; }
            var tilt = new Basis(new Vector3(Mathf.Cos(H(5) * Mathf.Tau), 0, Mathf.Sin(H(5) * Mathf.Tau)), Mathf.DegToRad(lean * H(6)));
            return new Transform3D(tilt * t.Basis * Basis.FromScale(new Vector3(w, hgt, w)), t.Origin - new Vector3(0, .15f * w, 0));
        }
        foreach (var t0 in pines.Concat(oaks)) { var t = Vary(t0); float hsh = (n++ * 0.754877f) % 1f; (t.Origin.Y < oakBelow && hsh < oakShare ? ko : kp).Add(t); }
        Spread(Kit.Models("trees", "pine"), kp, treeVis, Tint, true);
        Spread(Kit.Models("trees", "oak"), ko, treeVis, Tint, true);
        Spread(Kit.Models("rocks"), rocks.FindAll(t => FreeSpot(t.Origin.X, t.Origin.Z, 1.5f + t.Basis.Scale.X * 2.2f)), treeVis);   // kit rocks are wider than the old boulders: keep them off gates and roads
        var fl = new List<Transform3D>(); for (int i = 0; i < flowers.Count; i++) { var o = flowers[i].t.Origin; fl.Add(new Transform3D(new Basis(Vector3.Up, i * 2.4f), new Vector3(o.X, o.Y - .12f, o.Z))); }
        Spread(Kit.Models("flowers"), fl, 120f);
        // bushes, ferns and mushrooms: their own seed, so nothing else moves
        if (cfg.TryGetProperty("bushes", out var bu))
        {
            var rg = Mul32(20261110u); float R(float a, float b) => a + rg() * (b - a);
            var list = new List<Transform3D>(); int want = (int)JsonUtil.F(bu, "count", 400), tries = 0;
            while (list.Count < want && tries++ < want * 8)
            {
                float x = R(-Half + 14, Half - 14), z = R(-Half + 14, Half - 14), h = GroundAt(x, z);
                if (h < 1.6f || h > 30f || !FreeSpot(x, z, 1.5f)) continue;
                if (Fbm(x * .02f + 3, z * .02f + 9, 3) < .42f && rg() < .7f) continue;   // mostly at forest edges
                float s = R(.75f, 1.25f); list.Add(T(new Vector3(x, h - .05f, z), Vector3.One * s, new Vector3(0, R(0, Mathf.Tau), 0)));
            }
            Spread(Kit.Models("bushes", "models"), list, JsonUtil.F(bu, "visEnd", 160f), Tint);
        }
    }

    /// <summary>A MultiMesh split into 64 m patches, so off-screen and far patches are skipped. each: called for every instance (its MultiMesh,
    /// node, index, world transform and transform in the MultiMesh): the choppable trees register here (TreeChop.Register).</summary>
    public void Chunked(Mesh mesh, List<Transform3D> list, List<Color>? cols, float visEnd, Node3D? parent = null, Action<MultiMesh, MultiMeshInstance3D, int, Transform3D, Transform3D>? each = null)
    {
        // data/perf.json scenery.on: tiny patches merged, far versions and prop shadow distance (SceneryLod.cs); off = the old patches below
        if (SceneryLod.On)
        {
            if (SceneryLod.Open is { } open) { open.Add(mesh, list, cols, visEnd, parent ?? Over, each); return; }
            var b = new SceneryBatch(); b.Add(mesh, list, cols, visEnd, parent ?? Over, each); b.Commit(); return;
        }
        const float C = 64f;
        var groups = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < list.Count; i++)
        {
            var key = ((int)Mathf.Floor((list[i].Origin.X + Half) / C), (int)Mathf.Floor((list[i].Origin.Z + Half) / C));
            if (!groups.TryGetValue(key, out var g)) groups[key] = g = new List<int>();
            g.Add(i);
        }
        foreach (var (key, idx) in groups)
        {
            var centre = new Vector3(-Half + (key.Item1 + .5f) * C, 0, -Half + (key.Item2 + .5f) * C);
            var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = cols != null, Mesh = mesh, InstanceCount = idx.Count };
            for (int j = 0; j < idx.Count; j++) { var t = list[idx[j]]; t.Origin -= centre; mm.SetInstanceTransform(j, t); if (cols != null) mm.SetInstanceColor(j, cols[idx[j]]); }
            var mmi = new MultiMeshInstance3D { Multimesh = mm, Position = centre, VisibilityRangeEnd = visEnd, VisibilityRangeEndMargin = 12f };
            (parent ?? Over).AddChild(mmi); Scenery.Add((mmi, visEnd));
            if (each != null) for (int j = 0; j < idx.Count; j++) { var t = list[idx[j]]; each(mm, mmi, j, t, new Transform3D(t.Basis, t.Origin - centre)); }
        }
    }

    /// <summary>What the open ground is at a point, for footsteps: grass, leaves (forest floor), dirt (roads), sand, snow or stone (the plaza).</summary>
    public static string SurfaceAt(float x, float z, float h)
    {
        if (Mathf.Abs(x) >= Half || Mathf.Abs(z) >= Half) return Lands.StepSurface(x, z, h);
        if (x * x + z * z < 9.2f * 9.2f) return "stone";                         // Oakhaven plaza cobbles
        if (RoadDist(x, z) < 2.8f) return "dirt";
        if (h < 1.9f) return "sand";
        if (h > 52f) return "snow";
        if (Fbm(x * .02f + 3, z * .02f + 9, 3) > .56f && h < 40f) return "leaves";   // the same noise that makes the forest floor
        return h > 38f ? "stone" : "grass";
    }

    /// <summary>Tree, rock and bush patches with their own draw distance; the view distance setting scales it.</summary>
    internal static readonly List<(GeometryInstance3D n, float end)> Scenery = new();

    /// <summary>True when (x,z) is clear of roads, points of interest and the village.</summary>
    public static bool FreeSpot(float x, float z, float pad)
    {
        if (RoadDist(x, z) < 4f + pad * .3f) return false;
        foreach (var p in Pois) if (new Vector2(x - p.X, z - p.Z).Length() < p.R + pad) return false;
        return true;
    }

    // =================================================================== runtime
    /// <summary>
    /// A-06: how fast the clock runs at a time of day, as the seconds a whole day would take at that pace (data/tuning.json game.time).
    /// Daylight runs at dayPace, night at nightPace, blended by the same sun-height curve the light uses (UpdateVisuals "day"), so the
    /// pace eases over dawn and dusk. Only the rate changes: TimeOfDay is still 0..1 and is what Net syncs.
    /// </summary>
    public static float DayPace(float timeOfDay)
    {
        float elev = Mathf.Sin((timeOfDay - 0.25f) * Mathf.Tau), day = Smooth(-0.12f, 0.25f, elev);
        return Mathf.Max(30f, Mathf.Lerp(Tune.F("time.nightPace", 720f), Tune.F("time.dayPace", 2160f), day));
    }
    public override void _Process(double delta)
    {
        if (!_built) return;   // still being built behind the loading screen
        using var _prof = Prof.Scope(Prof.World);   // frame profiler (Prof.cs)
        float dt = (float)delta;
        Clock += dt; ShiftCd = Mathf.Max(0, ShiftCd - dt);
        if (!Dungeon.Active && !FreezeTime) TimeOfDay = (TimeOfDay + dt / DayPace(TimeOfDay)) % 1f;
        float target = Realm; if (Mathf.Abs(RealmT - target) > 0.0005f) { RealmT = Mathf.MoveToward(RealmT, target, dt * 1.2f); Sfx.I?.SetRealmMix(RealmT); }
        else RealmT = target;
        UpdateVisuals(dt, false);
        GroundSnapTick(dt);
    }

    // =================================================================== realm
    public static void TryShiftRealm()
    {
        if (!ShadowRealm.FreeShift) { ShadowRealm.NoShift(); return; }   // 2026-12-05: the Shadow is a place now, reached by a Shadow Portal (ShadowPortal.cs)
        if (Dungeon.Active || Arenas.Active) { Ui.Note("The Rift is sealed here", new Color(0.8f, 0.7f, 1f)); return; }
        if (Shifting) return;
        if (ShiftCd > 0) { Ui.Note("The rift is recovering (" + Mathf.CeilToInt(ShiftCd) + "s)", new Color(0.8f, 0.7f, 1f)); return; }
        if (Net.Active) { Net.I!.RequestShift(); return; }   // in multiplayer the whole world shifts together
        ApplyShift(Realm ^ 1);
    }
    /// <summary>Shift to realm r with the flash, banner and quest hook.</summary>
    public static void ApplyShift(int r)
    {
        if (r == Realm) return;
        Realm = r; ShiftCd = 5f; Sfx.Play("shift"); Ui.Flash(Realm == 1 ? new Color(.6f, .3f, 1f) : Colors.White);
        Ui.Banner(Realm == 1 ? "The Shadow" : "The Light", Realm == 1 ? "the world turns violet" : "you return to the living world");
        Quests.OnRealmShift(Realm);
    }
    public static void ForceRealm(int r) { Realm = r; RealmT = r; if (I is { _built: true } w) w.UpdateVisuals(0, true); Sfx.I?.SetRealmMix(r); }

    /// <summary>Overworld enemies in build order: the same list on every machine, so a client's puppet and the host's enemy share an index.</summary>
    public static List<Enemy> NetEnemies = new();
    /// <summary>Overworld enemies that appear later (ambushes the host spawns), by network number (from ExtraBase up, never reused).</summary>
    public static readonly Dictionary<int, Enemy> NetExtra = new();
    public const int ExtraBase = 1_000_000; static int _extraNext = ExtraBase;
    public static int AddNetExtra(Enemy e) { int i = _extraNext++; e.NetIdx = i; NetExtra[i] = e; return i; }
    /// <summary>An overworld enemy by network number: built with the world, or added later.</summary>
    public static Enemy? NetGet(int idx)
    {
        Enemy? e = idx >= 0 && idx < NetEnemies.Count ? NetEnemies[idx] : NetExtra.GetValueOrDefault(idx);
        return e != null && GodotObject.IsInstanceValid(e) ? e : null;
    }
    void IndexEnemies()
    {
        NetExtra.Clear();
        NetEnemies = new List<Enemy>();
        TwinRealms.Zones.IndexSlots(NetEnemies);   // camp monsters first (records; an entry is null while its camp is parked), then the built ones
        var slotted = new HashSet<Enemy>(); foreach (var s in TwinRealms.Zones.Slots) if (s.Node != null) slotted.Add(s.Node);
        foreach (var n in Over.FindChildren("*", "", true, false)) if (n is Enemy e && !e.Ambusher && !slotted.Contains(e)) { e.NetIdx = NetEnemies.Count; e.Puppet = Net.IsClient; NetEnemies.Add(e); }
        GD.Print($"[WORLD] {NetEnemies.Count} overworld enemies, fingerprint {Fingerprint()}");
    }
    /// <summary>Host: every overworld enemy as the friends must have it (type; home x, y, z; level; flags 1 = any realm, 2 = no leash), in network order.</summary>
    public static (string[] types, float[] data) NetManifest()
    {
        var t = new string[NetEnemies.Count]; var d = new float[NetEnemies.Count * 5];
        for (int i = 0; i < NetEnemies.Count; i++)
        {
            if (i < TwinRealms.Zones.Slots.Count) { var s = TwinRealms.Zones.Slots[i]; t[i] = s.Type; d[i * 5] = s.Pos.X; d[i * 5 + 1] = s.Pos.Y; d[i * 5 + 2] = s.Pos.Z; d[i * 5 + 3] = s.Level; d[i * 5 + 4] = TwinRealms.Zones.SlotFlags(s); continue; }
            var e = NetEnemies[i]; bool ok = GodotObject.IsInstanceValid(e); var h = ok ? e.Home : Vector3.Zero;
            t[i] = ok ? e.Type : ""; d[i * 5] = h.X; d[i * 5 + 1] = h.Y; d[i * 5 + 2] = h.Z; d[i * 5 + 3] = ok ? e.Level : 1; d[i * 5 + 4] = ok ? (e.AnyRealm ? 1 : 0) + (e.NoLeash ? 2 : 0) : 0;
        }
        return (t, d);
    }
    /// <summary>
    /// Friend: line our overworld enemies up with the host's list. Each host entry takes our enemy of the same type whose home is
    /// closest (within a few metres); entries we lack are created, and enemies the host does not have are removed. Without this, a world
    /// built even slightly differently on one machine shifted every later index, and friends saw monsters the others could not.
    /// </summary>
    public static (int matched, int made, int removed) Reconcile(string[] types, float[] d)
    {
        var byType = new Dictionary<string, List<Enemy>>();
        for (int k = TwinRealms.Zones.Slots.Count; k < NetEnemies.Count; k++) { var e = NetEnemies[k]; if (GodotObject.IsInstanceValid(e)) { if (!byType.TryGetValue(e.Type, out var l)) byType[e.Type] = l = new(); l.Add(e); } }
        // the host's leading camp slots (flag 4) line up with ours as records (Zones.ReconcileSlots)
        int ns = 0; while (ns < types.Length && ns * 5 + 4 < d.Length && ((int)d[ns * 5 + 4] & 4) != 0) ns++;
        var list = new List<Enemy>(types.Length);
        var (matched, made, removed) = TwinRealms.Zones.ReconcileSlots(types, d, ns, list);
        for (int i = ns; i < types.Length && i * 5 + 4 < d.Length; i++)
        {
            var home = new Vector3(d[i * 5], d[i * 5 + 1], d[i * 5 + 2]); Enemy? pick = null; float best = 4f * 4f;
            if (byType.TryGetValue(types[i], out var cands))
                foreach (var c in cands) { float dd = new Vector2(c.Home.X - home.X, c.Home.Z - home.Z).LengthSquared(); if (dd < best) { best = dd; pick = c; } }
            if (pick != null) { cands!.Remove(pick); matched++; }
            else
            {
                int fl = (int)d[i * 5 + 4];
                pick = new Enemy { Type = types[i] == "" ? "wolf" : types[i], Level = Mathf.Max(1, (int)d[i * 5 + 3]), AnyRealm = (fl & 1) != 0, NoLeash = (fl & 2) != 0, Position = home };
                I?.Over.AddChild(pick); made++;
            }
            pick.NetIdx = i; pick.Puppet = Net.IsClient; list.Add(pick);
        }
        foreach (var l in byType.Values) foreach (var e in l) { e.QueueFree(); removed++; }
        NetEnemies = list;
        return (matched, made, removed);
    }
    /// <summary>Type and rounded position of every overworld enemy, hashed: host and friends must match or their enemies would not line up.</summary>
    public static int Fingerprint()
    {
        // (string.GetHashCode differs between runs in .NET, so hash the characters ourselves)
        unchecked { int h = 17; for (int i = 0; i < NetEnemies.Count; i++) { var e = NetEnemies[i]; bool slot = i < TwinRealms.Zones.Slots.Count; if (!slot && !GodotObject.IsInstanceValid(e)) continue; var p = slot ? TwinRealms.Zones.Slots[i].Pos : e.Position; foreach (char c in slot ? TwinRealms.Zones.Slots[i].Type : e.Type) h = h * 31 + c; h = h * 31 + Mathf.RoundToInt(p.X) * 7 + Mathf.RoundToInt(p.Z); } return h; }
    }

    /// <summary>Overworld on/off, used when entering dungeons. A host keeps it running (hidden) so friends outside still have a living world.</summary>
    public void SetOverworldActive(bool on)
    {
        Over.Visible = on; Over.ProcessMode = on || Net.IsHost ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
        Sun.Visible = on;
    }
}
