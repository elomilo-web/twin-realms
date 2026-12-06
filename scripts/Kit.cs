using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Environment models from the Quaternius kits (assets/models/env, listed in data/env.json).
/// Each glTF becomes one cached mesh; materials with the same name are shared between models, toon-lit (Toon.cs) and tinted for the Shadow realm (World.Track).
/// </summary>
public static class Kit
{
    public sealed class Piece { public Mesh Mesh = null!; public Transform3D Xf = Transform3D.Identity; public Aabb Box; }
    public readonly record struct Model(string Name, float Scale);

    const string Dir = "res://assets/models/env/";
    static readonly Dictionary<string, Piece?> _cache = new();
    static readonly Dictionary<string, Material> _mats = new();
    static JsonDocument? _cfg;
    public static JsonElement Cfg => (_cfg ??= JsonUtil.Load("res://data/env.json")).RootElement;
    static bool? _ok;
    /// <summary>World Lab: read data/env.json again (counts, scales, variety; the cached models and materials stay).</summary>
    public static void ResetCfg() { _cfg = null; }
    /// <summary>True when the kit files are present and data/env.json does not disable them.</summary>
    public static bool Available => _ok ??= ResourceLoader.Exists(Dir + "village/Wall_Plaster_Straight.gltf") && !(Cfg.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.False);

    /// <summary>A model by its env path, e.g. "nature/Pine_1", or a Twin Realms kit model, e.g. "kit/nature/tree_round_a" (assets/models/kit, .glb). Null if missing.</summary>
    public static Piece? Get(string name)
    {
        if (_cache.TryGetValue(name, out var p)) return p;
        // env.json "remap": an old model name drawn with its KayKit replacement at a scale that keeps the old size (tools/kaykit/remap.py)
        if (Cfg.TryGetProperty("remap", out var rm) && rm.TryGetProperty(name, out var re) && re.ValueKind == JsonValueKind.Array && re.GetArrayLength() > 0
            && re[0].GetString() is { } to && to != name && Get(to) is { } tp)
        {
            float s = re.GetArrayLength() > 1 ? re[1].GetSingle() : 1f;
            var sx = new Transform3D(Basis.Identity.Scaled(Vector3.One * s), Vector3.Zero);
            p = new Piece { Mesh = tp.Mesh, Xf = sx * tp.Xf, Box = sx * tp.Box };
            _cache[name] = p; return p;
        }
        var path =name.StartsWith("kit/") ? "res://assets/models/" + name + ".glb" : Dir + name + ".gltf";
        if (ResourceLoader.Exists(path) && GD.Load<PackedScene>(path)?.Instantiate() is Node root)
        {
            var parts = new List<(MeshInstance3D mi, Transform3D t)>();
            void Walk(Node n, Transform3D t)
            {
                foreach (var c in n.GetChildren())
                {
                    var ct = c is Node3D c3 ? t * c3.Transform : t;
                    if (c is MeshInstance3D mi && mi.Mesh != null) parts.Add((mi, ct));
                    Walk(c, ct);
                }
            }
            Walk(root, Transform3D.Identity);
            // one mesh: use it as imported (keeps its automatic LODs); several: merge them, one surface per material
            if (parts.Count == 1) p = new Piece { Mesh = parts[0].mi.Mesh, Xf = parts[0].t };
            else if (parts.Count > 1) p = new Piece { Mesh = Merge(parts) };
            // env.json "folderScale": a whole kit folder at another scale (the KayKit dungeon pack is built about twice game size)
            if (p != null && Cfg.TryGetProperty("folderScale", out var fs) && fs.TryGetProperty(Folder(name), out var fv) && fv.ValueKind == JsonValueKind.Number)
                p.Xf = new Transform3D(Basis.Identity.Scaled(Vector3.One * fv.GetSingle()), Vector3.Zero) * p.Xf;
            // env.json "modelScale": one model drawn bigger or smaller everywhere it is used (World Lab pick & edit, scripts/dev/LabInspector.cs)
            if (p != null && ModelScale(name) is var ms && Mathf.Abs(ms - 1f) > .0001f)
                p.Xf = new Transform3D(Basis.Identity.Scaled(Vector3.One * ms), Vector3.Zero) * p.Xf;
            if (p != null && Net.Dedicated)
            {
                // online server: it never draws, so keep only a box of the model's size (same bounds, colliders and placement);
                // the real mesh, its materials and textures are released
                var box = p.Mesh.GetAabb(); p.Box = p.Xf * box; p.Mesh = BoxMesh(box);
            }
            else if (p != null)
            {
                for (int i = 0; i < p.Mesh.GetSurfaceCount(); i++) if (p.Mesh.SurfaceGetMaterial(i) is { } m && p.Mesh is ArrayMesh am) am.SurfaceSetMaterial(i, Shared(m, Folder(name)));
                p.Box = p.Xf * p.Mesh.GetAabb();
            }
            root.Free();
        }
        if (p == null) GD.PushWarning("[KIT] missing model " + path);
        _cache[name] = p; return p;
    }

    /// <summary>env.json "modelScale": { model name: scale } (1 = as made).</summary>
    public static float ModelScale(string name) => Cfg.TryGetProperty("modelScale", out var ms) && ms.ValueKind == JsonValueKind.Object && ms.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : 1f;
    /// <summary>Dev (World Lab pick): the model a mesh was loaded as (the file before a remap name); "" = not a kit model.</summary>
    public static string NameOf(Mesh m)
    {
        string best = "";
        foreach (var (k, p) in _cache)
        {
            if (p == null || p.Mesh != m) continue;
            if (!(Cfg.TryGetProperty("remap", out var rm) && rm.ValueKind == JsonValueKind.Object && rm.TryGetProperty(k, out _))) return k;
            if (best == "") best = k;
        }
        return best;
    }
    /// <summary>Dev (World Lab pick): every cached piece drawn with this model's mesh grows by ratio (placement transform and bounds) for new placements.</summary>
    public static void LabRescale(string name, float ratio)
    {
        if (!_cache.TryGetValue(name, out var p0) || p0 == null || ratio <= 0) return;
        var s = new Transform3D(Basis.Identity.Scaled(Vector3.One * ratio), Vector3.Zero);
        foreach (var p in _cache.Values) if (p != null && p.Mesh == p0.Mesh) { p.Xf = s * p.Xf; p.Box = s * p.Box; }
    }

    /// <summary>A plain box mesh with exactly these bounds (stands in for a model on the online server).</summary>
    public static ArrayMesh BoxMesh(Aabb b)
    {
        var e = b.End; var p = b.Position;
        var v = new[] { new Vector3(p.X, p.Y, p.Z), new Vector3(e.X, p.Y, p.Z), new Vector3(e.X, p.Y, e.Z), new Vector3(p.X, p.Y, e.Z), new Vector3(p.X, e.Y, p.Z), new Vector3(e.X, e.Y, p.Z), new Vector3(e.X, e.Y, e.Z), new Vector3(p.X, e.Y, e.Z) };
        var idx = new[] { 0, 1, 2, 0, 2, 3, 4, 6, 5, 4, 7, 6, 0, 4, 5, 0, 5, 1, 1, 5, 6, 1, 6, 2, 2, 6, 7, 2, 7, 3, 3, 7, 4, 3, 4, 0 };
        var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = v; arrays[(int)Mesh.ArrayType.Index] = idx;
        var am = new ArrayMesh(); am.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays); return am;
    }

    static ArrayMesh Merge(List<(MeshInstance3D mi, Transform3D t)> parts)
    {
        var order = new List<string>(); var sts = new Dictionary<string, SurfaceTool>(); var mats = new Dictionary<string, Material?>();
        foreach (var (mi, t) in parts)
            for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
            {
                var m = mi.GetActiveMaterial(s); var k = m?.ResourceName ?? "";
                if (!sts.TryGetValue(k, out var st)) { sts[k] = st = new SurfaceTool(); order.Add(k); mats[k] = m; }
                st.AppendFrom(mi.Mesh, s, t);
            }
        var am = new ArrayMesh();
        foreach (var k in order) { sts[k].SetMaterial(mats[k]); sts[k].Commit(am); }
        return WithLods(am);
    }

    /// <summary>
    /// Automatic LODs for a mesh merged in code (the import made them for one-mesh models, a SurfaceTool merge drops them): Godot then
    /// draws fewer triangles far away by itself (viewport mesh LOD threshold). data/perf.json scenery.kitLods; the mesh as is when off or on failure.
    /// </summary>
    public static ArrayMesh WithLods(ArrayMesh am)
    {
        if (Net.Dedicated || !PerfCfg.On("scenery.kitLods", true)) return am;
        try
        {
            int tris = 0;
            for (int s = 0; s < am.GetSurfaceCount(); s++) { if (am.SurfaceGetPrimitiveType(s) != Mesh.PrimitiveType.Triangles || am.SurfaceGetBlendShapeArrays(s).Count > 0) return am; tris += am.SurfaceGetArrayIndexLen(s) / 3; }
            if (tris < 200) return am;   // too small to gain anything
            var im = new ImporterMesh();
            for (int s = 0; s < am.GetSurfaceCount(); s++) im.AddSurface(Mesh.PrimitiveType.Triangles, am.SurfaceGetArrays(s), null, null, am.SurfaceGetMaterial(s), am.SurfaceGetName(s));
            im.GenerateLods(25f, 60f, new Godot.Collections.Array());
            return im.GetMesh() is { } lm && lm.GetSurfaceCount() == am.GetSurfaceCount() ? lm : am;
        }
        catch (System.Exception e) { GD.PushWarning("[KIT] no LODs for a merged model: " + e.Message); return am; }
    }

    /// <summary>Kit folder of a model name: "kit/village/x" and "village/x" both give "village".</summary>
    static string Folder(string name)
    {
        var parts = name.Split('/');
        int i = parts.Length > 0 && parts[0] == "kit" ? 1 : 0;
        return parts.Length > i + 1 ? parts[i] : "";
    }

    /// <summary>One material per glTF material name across all models, with the tweaks from env.json "materials".</summary>
    static Material Shared(Material m, string folder = "")
    {
        var k = m.ResourceName;
        Cfg.TryGetProperty("materials", out var all);
        bool isObj = all.ValueKind == JsonValueKind.Object;
        // folder-aware override: "village/TR_Matte" in env.json beats plain "TR_Matte" for models in that folder
        JsonElement tw = default; bool has = false;
        if (k != "" && folder != "" && isObj && all.TryGetProperty(folder + "/" + k, out tw)) { has = true; k = folder + "/" + k; }
        if (k != "" && _mats.TryGetValue(k, out var s)) return s;
        s = m;
        if (!has) has = isObj && all.TryGetProperty(k, out tw);
        // gothic realism: a realistic shared material by name ("gothic": "G_Stone" in env.json, or a G_* name from tools/blender_gothic)
        string gname = has && tw.TryGetProperty("gothic", out var gv) ? gv.GetString() ?? "" : k.StartsWith("G_") ? k : "";
        if (has && tw.TryGetProperty("glow", out var g) && g.ValueKind == JsonValueKind.True) s = World.WindowMat;
        else if (gname != "" && GothicMats.For(gname) is StandardMaterial3D gm)
        {
            var d = (StandardMaterial3D)gm.Duplicate(); d.ResourceName = k;
            d.Uv1WorldTriplanar = true;   // static scenery: the texture runs on across modular pieces
            if (has && tw.TryGetProperty("tint", out var tv) && tv.ValueKind == JsonValueKind.String) d.AlbedoColor *= Color.FromHtml(tv.GetString()!);
            World.Track(d); s = d;
        }
        else if (m is StandardMaterial3D sm)
        {
            if (has) sm.Metallic = JsonUtil.F(tw, "metallic", sm.Metallic);
            if (has && tw.TryGetProperty("vertexColor", out var vc) && vc.ValueKind == JsonValueKind.True) sm.VertexColorUseAsAlbedo = true;   // lets per-instance tints show
            if (has && tw.TryGetProperty("tint", out var tv2) && tv2.ValueKind == JsonValueKind.String) sm.AlbedoColor *= Color.FromHtml(tv2.GetString()!);   // mutes vertex-coloured parts
            sm.Metallic = Mathf.Min(sm.Metallic, .6f);
            World.Track(sm);
        }
        if (k != "") _mats[k] = s;
        return s;
    }

    // ---------------------------------------------------------------- placing
    static Transform3D Place(Vector3 pos, float yaw, float scale) => new(new Basis(Vector3.Up, yaw).Scaled(Vector3.One * scale), pos);

    /// <summary>Adds a model to parent; solid = a box collider around it.</summary>
    public static MeshInstance3D? Add(Node parent, string name, Vector3 pos, float yaw = 0f, float scale = 1f, bool solid = false)
    {
        var p = Get(name); if (p == null) return null;
        var t = Place(pos, yaw, scale);
        var mi = new MeshInstance3D { Mesh = p.Mesh, Transform = t * p.Xf };
        // small props (fences, barrels, crates, lamps, signs): cull far away; tiny ones cast no shadow. Houses/walls/towers are larger and untouched.
        // (data/perf.json scenery: propSmall / propFar / propNoShadow; the old 4.5 m / 110 m / 1.8 m when scenery.on is false)
        float big = Mathf.Max(p.Box.Size.X, Mathf.Max(p.Box.Size.Y, p.Box.Size.Z)) * scale; bool k = SceneryLod.On;
        if (big < (k ? PerfCfg.F("scenery.propSmall", 4.5f) : 4.5f))
        {
            mi.VisibilityRangeEnd = k ? PerfCfg.F("scenery.propFar", 110f) : 110f;
            if (k && PerfCfg.On("scenery.fade", true)) { mi.VisibilityRangeEndMargin = 10f; mi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self; }
            if (big < (k ? PerfCfg.F("scenery.propNoShadow", 1.8f) : 1.8f)) mi.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        }
        parent.AddChild(mi);
        if (solid)
        {
            var b = new StaticBody3D { Transform = t, CollisionLayer = 1 };
            b.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = p.Box.Size }, Position = p.Box.GetCenter() });
            parent.AddChild(b);
        }
        return mi;
    }

    /// <summary>
    /// Merges the direct static MeshInstance3D children of a group (a house's wall modules, windows, roof, plinth...) into one mesh with
    /// one surface per material: a modular house drops from ~50 draw calls to ~6. Materials are the shared ones, so realm tints and
    /// night windows still work. Children with their own children, hidden ones and the online server are left alone.
    /// </summary>
    public static void MergeStatic(Node3D g, bool shadows = true)
    {
        if (Net.Dedicated) return;
        var sts = new Dictionary<Material, SurfaceTool>(); var order = new List<Material>(); var drop = new List<MeshInstance3D>();
        foreach (var c in g.GetChildren())
        {
            if (c is not MeshInstance3D mi || mi.Mesh == null || mi.GetChildCount() > 0 || !mi.Visible || mi.MaterialOverlay != null) continue;
            int n = mi.Mesh.GetSurfaceCount(); bool ok = n > 0;
            for (int s = 0; s < n && ok; s++) ok = mi.GetActiveMaterial(s) != null && (mi.Mesh is not ArrayMesh am0 || am0.SurfaceGetPrimitiveType(s) == Mesh.PrimitiveType.Triangles);
            if (!ok) continue;
            for (int s = 0; s < n; s++)
            {
                var m = mi.GetActiveMaterial(s);
                if (!sts.TryGetValue(m, out var st)) { sts[m] = st = new SurfaceTool(); order.Add(m); }
                st.AppendFrom(mi.Mesh, s, mi.Transform);
            }
            drop.Add(mi);
        }
        if (drop.Count < 2) return;
        var am = new ArrayMesh();
        foreach (var m in order) { sts[m].SetMaterial(m); sts[m].Commit(am); }
        foreach (var mi in drop) { g.RemoveChild(mi); mi.QueueFree(); }
        g.AddChild(new MeshInstance3D { Name = "Merged", Mesh = WithLods(am), CastShadow = shadows ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off });
    }

    // ---------------------------------------------------------------- data helpers
    public static string Str(string section, string key, string d = "") => Cfg.TryGetProperty(section, out var s) ? JsonUtil.S(s, key, d) : d;
    public static float F(string section, string key, float d) => Cfg.TryGetProperty(section, out var s) ? JsonUtil.F(s, key, d) : d;
    /// <summary>A list of [name, scale] pairs.</summary>
    public static List<Model> Models(JsonElement arr)
    {
        var l = new List<Model>();
        if (arr.ValueKind == JsonValueKind.Array)
            foreach (var e in arr.EnumerateArray())
                if (e.ValueKind == JsonValueKind.Array && e.GetArrayLength() > 0) l.Add(new Model(e[0].GetString() ?? "", e.GetArrayLength() > 1 ? e[1].GetSingle() : 1f));
                else if (e.ValueKind == JsonValueKind.String) l.Add(new Model(e.GetString() ?? "", 1f));
        return l;
    }
    public static List<Model> Models(string section, string? sub = null)
    {
        if (!Cfg.TryGetProperty(section, out var s)) return new();
        if (sub != null) return s.TryGetProperty(sub, out var ss) ? Models(ss) : new();
        return Models(s);
    }
}
