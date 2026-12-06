using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Chibi toy grass on grass blocks (2026-12-06, the owner: "remove all the grass as it does not fit the world, then use blender to create
/// new grass models that grow on grassed dirt blocks and drop seeds sometimes"). Models: tools/kaykit/kk_grass.py (Blender) ->
/// assets/models/flora/grass_*.glb. Data: data/blocks.json "grass.plants".
/// - Which block tops carry a plant, and which model, is a hash of the block (deterministic: the same field every visit), thinned by
///   density (and the game's grass setting). Only blocks with "tufts" > 0 and air above get one (the mesher, BlockMesher.cs).
/// - Each chunk draws them as one MultiMesh per model (BlockWorld.Show), one shared shader: a gentle sway, a grow-in from the born time
///   (INSTANCE_CUSTOM.x against the "now" uniform) and a shrink-out with distance (fadeNear..fadeFar metres).
/// - Dirt that turns to grass (BlockSim GrassTick) gets a born time of now, so its plant grows in over growSecs.
/// - Hitting a plant (dig at a grass block's top) cuts it: it is gone for regrowSecs, then grows back; sometimes it drops a seed
///   (seedChance, one of seeds). Born / cut times live only in memory: after a reload every plant stands full grown.
/// - Dug or covered blocks lose their plant with the chunk's new mesh like any face.
/// </summary>
public static class BlockPlants
{
    public static bool On { get; private set; }
    public static Mesh?[] Meshes = Array.Empty<Mesh?>();
    static float[] _cum = Array.Empty<float>();
    static float _density = .3f, _grow = 90f, _regrow = 300f, _seedChance = .12f, _cutTime = .2f;
    static string[] _seeds = Array.Empty<string>();
    public static ShaderMaterial? Mat;
    /// <summary>Block key -> time (Now) its plant starts growing. Read by the mesher on worker threads.</summary>
    public static readonly ConcurrentDictionary<long, float> Born = new();
    static bool _loaded;

    public static float Now => (float)(Time.GetTicksMsec() / 1000.0);
    public static float CutTime => _cutTime;

    /// <summary>Reads data/blocks.json grass.plants and loads the models (main thread; once, again after Reset).</summary>
    public static void Load()
    {
        if (_loaded) return; _loaded = true; On = false;
        if (!Blocks.Root.TryGetProperty("grass", out var g) || !g.TryGetProperty("plants", out var p) || JsonUtil.F(p, "on", 1) <= 0) return;
        _density = JsonUtil.F(p, "density", .3f); _grow = Mathf.Max(1f, JsonUtil.F(p, "growSecs", 90f)); _regrow = JsonUtil.F(p, "regrowSecs", 300f);
        _seedChance = JsonUtil.F(p, "seedChance", .12f); _cutTime = JsonUtil.F(p, "cutTime", .2f);
        var seeds = new List<string>(); if (p.TryGetProperty("seeds", out var sa) && sa.ValueKind == JsonValueKind.Array) foreach (var s in sa.EnumerateArray()) if (s.GetString() is { } k && Blocks.Exists(k)) seeds.Add(k);
        _seeds = seeds.ToArray();
        var meshes = new List<Mesh?>(); var w = new List<float>();
        if (p.TryGetProperty("models", out var ms) && ms.ValueKind == JsonValueKind.Object)
            foreach (var m in ms.EnumerateObject())
            {
                var mesh = LoadModel(m.Value.ValueKind == JsonValueKind.Object ? JsonUtil.S(m.Value, "path") : "", m.Name);
                if (mesh == null) continue;
                meshes.Add(mesh); w.Add(m.Value.ValueKind == JsonValueKind.Object ? JsonUtil.F(m.Value, "w", 1f) : 1f);
            }
        if (meshes.Count == 0) { GD.PushWarning("[PLANTS] no grass models loaded (assets/models/flora/grass_*.glb: run tools/kaykit/kk_grass.py)"); return; }
        Meshes = meshes.ToArray(); float tot = 0; foreach (var x in w) tot += x; _cum = new float[w.Count]; float acc = 0; for (int i = 0; i < w.Count; i++) { acc += w[i] / tot; _cum[i] = acc; }
        Mat = new ShaderMaterial { Shader = new Shader { Code = Code } };
        Mat.SetShaderParameter("grow_secs", _grow); Mat.SetShaderParameter("sway", JsonUtil.F(p, "sway", .06f));
        Mat.SetShaderParameter("fade_near", JsonUtil.F(p, "fadeNear", 30f)); Mat.SetShaderParameter("fade_far", JsonUtil.F(p, "fadeFar", 42f));
        Mat.SetShaderParameter("now", Now);
        On = true;
        GD.Print($"[PLANTS] {Meshes.Length} grass models, density {_density}");
    }
    public static void Reset() { _loaded = false; On = false; Meshes = Array.Empty<Mesh?>(); Mat = null; }
    public static float Range => Mat != null ? (float)Mat.GetShaderParameter("fade_far") : 42f;

    /// <summary>The model as one surface with vertex colours: each part's material colour, shaded from a dark root to a light top.</summary>
    static Mesh? LoadModel(string path, string name)
    {
        if (path == "") path = $"res://assets/models/flora/{name}.glb";
        Node? root = null;
        try
        {
            if (ResourceLoader.Exists(path)) root = GD.Load<PackedScene>(path)?.Instantiate();
            else if (FileAccess.FileExists(path))
            {   // not imported yet (the editor has not been opened since kk_grass.py made it): read the glb directly
                var doc = new GltfDocument(); var st = new GltfState();
                if (doc.AppendFromFile(ProjectSettings.GlobalizePath(path), st) == Error.Ok) root = doc.GenerateScene(st);
            }
        }
        catch (Exception e) { GD.PushWarning($"[PLANTS] {path}: {e.Message}"); }
        if (root == null) return null;
        var st2 = new SurfaceTool(); st2.Begin(Mesh.PrimitiveType.Triangles); bool any = false; float top = .01f;
        var parts = new List<(MeshInstance3D mi, Transform3D xf)>();
        void Walk(Node n, Transform3D xf)
        {
            var x = n is Node3D n3 ? xf * n3.Transform : xf;
            if (n is MeshInstance3D mi && mi.Mesh != null) parts.Add((mi, x));
            foreach (var c in n.GetChildren()) Walk(c, x);
        }
        Walk(root, Transform3D.Identity);
        foreach (var (mi, xf) in parts) for (int s = 0; s < mi.Mesh!.GetSurfaceCount(); s++) { var v = (Vector3[])mi.Mesh.SurfaceGetArrays(s)[(int)Mesh.ArrayType.Vertex]; foreach (var p in v) top = Mathf.Max(top, (xf * p).Y); }
        foreach (var (mi, xf) in parts)
            for (int s = 0; s < mi.Mesh!.GetSurfaceCount(); s++)
            {
                var arr = mi.Mesh.SurfaceGetArrays(s);
                var v = (Vector3[])arr[(int)Mesh.ArrayType.Vertex]; var nr = arr[(int)Mesh.ArrayType.Normal].Obj as Vector3[]; var idx = arr[(int)Mesh.ArrayType.Index].Obj as int[];
                var m = mi.GetActiveMaterial(s) as BaseMaterial3D; var col = m?.AlbedoColor ?? new Color("52ad46");
                void Put(int i)
                {
                    var p = xf * v[i]; float h = Mathf.Clamp(p.Y / top, 0, 1);
                    float k = Mathf.Lerp(.62f, 1.08f, Mathf.Sqrt(h));   // dark roots, light tips (the toy look's soft shade)
                    st2.SetColor(new Color(col.R * k, col.G * k, col.B * k)); if (nr != null) st2.SetNormal((xf.Basis * nr[i]).Normalized()); st2.AddVertex(p);
                }
                if (idx != null && idx.Length > 0) foreach (var i in idx) Put(i); else for (int i = 0; i < v.Length; i++) Put(i);
                any = true;
            }
        root.QueueFree();
        return any ? st2.Commit() : null;
    }

    static uint Hash(int x, int y, int z) { unchecked { uint h = (uint)x * 73856093u ^ (uint)y * 19349663u ^ (uint)z * 83492791u; h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15; return h; } }

    /// <summary>Whether the block top at x, y, z (world block cell) carries a plant, which model, and its random turn / size / spot.
    /// Thread-safe (the mesher calls it).</summary>
    public static bool Pick(int x, int y, int z, float dens, out int kind, out float r0, out float r1, out float r2, out float r3)
    {
        kind = 0; r0 = r1 = r2 = r3 = 0;
        if (!On || Meshes.Length == 0) return false;
        uint h = Hash(x, y, z);
        float Tf() { h = h * 1664525u + 1013904223u; return (h >> 8 & 0xffff) / 65535f; }
        if (Tf() >= _density * dens * Mathf.Clamp(Game.Set.Grass, 0f, 1.5f)) return false;
        float k = Tf(); while (kind < _cum.Length - 1 && k > _cum[kind]) kind++;
        r0 = Tf(); r1 = Tf(); r2 = Tf(); r3 = Tf(); return true;
    }
    public static float BornOf(int x, int y, int z) => Born.TryGetValue(BlockArea.BKey(x, y, z), out var t) ? t : -1e6f;

    /// <summary>Dirt just turned to grass (BlockSim): its plant grows in from now.</summary>
    public static void Sprout(int x, int y, int z) { if (On) Born[BlockArea.BKey(x, y, z)] = Now; }

    /// <summary>Is there a grown plant on this block's top (the aim test before digging)?</summary>
    public static bool Has(BlockArea a, Vector3I b)
    {
        if (!On) return false;
        byte id = a.Get(b.X, b.Y, b.Z); if (id == 0 || id == 255 || Blocks.Def(id).Tufts <= 0 || a.Get(b.X, b.Y + 1, b.Z) != 0) return false;
        if (!Pick(b.X, b.Y, b.Z, Blocks.Def(id).Tufts, out _, out _, out _, out _, out _)) return false;
        return Now - BornOf(b.X, b.Y, b.Z) > _grow * .3f;
    }

    /// <summary>Cuts the plant on a block: gone until regrowSecs have passed, then it grows in again; sometimes a seed drops.</summary>
    public static void Cut(BlockArea a, Vector3I b, Vector3 at)
    {
        Born[BlockArea.BKey(b.X, b.Y, b.Z)] = Now + _regrow;
        if (a.ChunkAt(b.X, b.Z) is { } c) BlockWorld.I?.MarkDirty(a, c);
        Sfx.Play("hit", .25f, 1.9f);
        if (_seeds.Length > 0 && GD.Randf() < _seedChance) GatherDb.Give(Blocks.Item(_seeds[(int)(GD.Randi() % (uint)_seeds.Length)]), 1, at);
        if (Born.Count > 4000) { float now = Now; foreach (var kv in Born) if (now - kv.Value > _grow) Born.TryRemove(kv.Key, out _); }
    }

    const string Code = @"shader_type spatial;
render_mode cull_disabled;
uniform float now = 0.0;
uniform float grow_secs = 90.0;
uniform float sway = 0.06;
uniform float fade_near = 30.0;
uniform float fade_far = 42.0;
uniform vec3 tint = vec3(1.0);   // the dev colour panel's grass tint (DevLook)
void vertex() {
	vec3 o = MODEL_MATRIX[3].xyz;
	float g = clamp((now - INSTANCE_CUSTOM.x) / grow_secs, 0.0, 1.0);
	float s = g <= 0.0 ? 0.0 : mix(0.25, 1.0, g * g * (3.0 - 2.0 * g));
	s *= 1.0 - smoothstep(fade_near, fade_far, distance(o, CAMERA_POSITION_WORLD));
	float h = max(VERTEX.y, 0.0);
	float w = sin(TIME * 1.6 + o.x * 0.7 + o.z * 0.9) + 0.4 * sin(TIME * 2.9 + o.z * 1.3);
	VERTEX.x += w * sway * h * h * 4.0;
	VERTEX.z += w * sway * h * h * 2.4;
	VERTEX *= s;
}
void fragment() {
	// the vertex colours are sRGB (material colours baked in BlockPlants.LoadModel): to linear for ALBEDO
	ALBEDO = mix(COLOR.rgb / 12.92, pow((COLOR.rgb + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), COLOR.rgb)) * tint;
	ROUGHNESS = 0.9;
	SPECULAR = 0.2;
	BACKLIGHT = vec3(0.12, 0.18, 0.06);
}
";
}
