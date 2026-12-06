using System;
using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// Instancing and distance detail for the scattered scenery (trees, rocks, bushes, flowers, land props; World.Chunked, Lands.Vegetation,
/// sky islands). Knobs: data/perf.json "scenery" (on = false restores the old one-MultiMesh-per-model-per-64-m-patch path).
///   - Patches: every model is still a MultiMesh per 64 m patch near the camera (choppable trees stay instances, TreeChop.cs), but a patch
///     with fewer than minPerPatch instances of a model joins its farPatch cell instead (the census found thousands of 1-instance MultiMeshes).
///   - Far versions (HLOD): for scenery drawn far (visEnd past the far start) every farPatch cell also gets ONE merged mesh of all its models,
///     each decimated at load to about farShare of its triangles (ImporterMesh LODs), with the per-tree tints baked into vertex colours,
///     no wind and no shadows. The near MultiMeshes have it as their visibility parent (Godot HLOD): they draw while the camera is closer than
///     the far start to the cell's centre, the merged mesh beyond. A felled tree is cut out of its far mesh too (rebuilt on the next frame).
///   - Shadows: props (not trees) cast shadows only within shadowFar (a shadowless twin of the same MultiMesh takes over beyond it).
/// </summary>
public static class SceneryLod
{
    // ---------------------------------------------------------------- knobs (data/perf.json scenery)
    public static bool On => !Net.Dedicated && PerfCfg.On("scenery.on", true);
    static float PatchM => Mathf.Max(8f, PerfCfg.F("scenery.patch", 64f));
    static float FarPatchM => PerfCfg.F("scenery.farPatch", 128f);
    static int MinPer => Math.Max(1, (int)PerfCfg.F("scenery.minPerPatch", 6f));
    static bool FarOn => PerfCfg.On("scenery.far", true);
    static float FarNear => PerfCfg.F("scenery.farNear", 100f);
    static float FarShare => Mathf.Clamp(PerfCfg.F("scenery.farShare", .3f), .02f, 1f);
    static bool Fade => PerfCfg.On("scenery.fade", true);
    static float FadeMargin => Mathf.Max(0f, PerfCfg.F("scenery.fadeMargin", 10f));
    static float ShadowFar => PerfCfg.F("scenery.shadowFar", 70f);
    /// <summary>Sky islands: their trees drawn as one merged far mesh past sky.shadowFar (SkyLod.cs).</summary>
    public static bool SkyFar => On && PerfCfg.On("scenery.skyFar", true);

    // ---------------------------------------------------------------- batches
    /// <summary>The batch World.Chunked adds to (open between Begin and End); null = each Chunked call is its own batch.</summary>
    public static SceneryBatch? Open;
    public static void Begin() { Open = On ? new SceneryBatch() : null; }
    public static void End() { var b = Open; Open = null; b?.Commit(); }

    // ---------------------------------------------------------------- far versions of meshes
    internal sealed class FarSurf { public Vector3[] V = null!; public Vector3[]? N; public Vector2[]? UV; public Color[]? C; public float[]? T; public int[] I = null!; public Material? Mat; }
    public sealed class FarPart { internal FarSurf[] S = null!; public int Tris; }
    static readonly Dictionary<Mesh, FarPart?> _parts = new();
    static readonly Dictionary<Material, Material> _farMats = new();

    /// <summary>A decimated copy of a mesh for far drawing (cached per mesh; null when it cannot be read).</summary>
    public static FarPart? Part(Mesh m)
    {
        if (_parts.TryGetValue(m, out var p)) return p;
        p = null;
        try
        {
            var list = new List<FarSurf>(); int tris = 0; bool ok = true;
            for (int s = 0; s < m.GetSurfaceCount() && ok; s++)
            {
                if (m is ArrayMesh am && am.SurfaceGetPrimitiveType(s) != Mesh.PrimitiveType.Triangles) { ok = false; break; }
                var arr = m.SurfaceGetArrays(s);
                var v = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array(); if (v.Length == 0) continue;
                var nv = Get(arr, Mesh.ArrayType.Normal) is { } nn ? nn.AsVector3Array() : null;
                var uv = Get(arr, Mesh.ArrayType.TexUV) is { } uu ? uu.AsVector2Array() : null;
                var cv = Get(arr, Mesh.ArrayType.Color) is { } cc ? cc.AsColorArray() : null;
                int[] idx = Get(arr, Mesh.ArrayType.Index) is { } ii ? ii.AsInt32Array() : Seq(v.Length);
                var tv = Get(arr, Mesh.ArrayType.Tangent) is { } tt ? tt.AsFloat32Array() : null;   // normal-mapped materials need them
                if (nv != null && nv.Length != v.Length) nv = null; if (uv != null && uv.Length != v.Length) uv = null; if (cv != null && cv.Length != v.Length) cv = null;
                if (tv != null && (tv.Length != v.Length * 4 || nv == null)) tv = null;
                var use = Decimate(v, nv, uv, cv, idx);
                // keep only the vertices the decimated triangles use
                var remap = new int[v.Length]; Array.Fill(remap, -1); int n = 0;
                var V = new List<Vector3>(); var N = nv != null ? new List<Vector3>() : null; var U = uv != null ? new List<Vector2>() : null; var C = cv != null ? new List<Color>() : null;
                var T = tv != null ? new List<float>() : null;
                var I = new int[use.Length];
                for (int k = 0; k < use.Length; k++)
                {
                    int o = use[k]; if (o < 0 || o >= v.Length) { ok = false; break; }
                    if (remap[o] < 0) { remap[o] = n++; V.Add(v[o]); N?.Add(nv![o]); U?.Add(uv![o]); C?.Add(cv![o]); if (T != null) for (int q = 0; q < 4; q++) T.Add(tv![o * 4 + q]); }
                    I[k] = remap[o];
                }
                list.Add(new FarSurf { V = V.ToArray(), N = N?.ToArray(), UV = U?.ToArray(), C = C?.ToArray(), T = T?.ToArray(), I = I, Mat = FarMat(m.SurfaceGetMaterial(s)) });
                tris += I.Length / 3;
            }
            if (ok && list.Count > 0) p = new FarPart { S = list.ToArray(), Tris = tris };
        }
        catch (Exception e) { GD.PushWarning("[SCENERY] no far version of a mesh: " + e.Message); p = null; }
        _parts[m] = p; return p;
    }
    static Variant? Get(Godot.Collections.Array arr, Mesh.ArrayType t) { var x = arr[(int)t]; return x.VariantType == Variant.Type.Nil ? (Variant?)null : x; }
    static int[] Seq(int n) { var a = new int[n - n % 3]; for (int i = 0; i < a.Length; i++) a[i] = i; return a; }

    /// <summary>The index list of the generated LOD nearest below farShare of the triangles (the smallest one when none is that small).</summary>
    static int[] Decimate(Vector3[] v, Vector3[]? n, Vector2[]? uv, Color[]? c, int[] idx)
    {
        float share = FarShare; if (share >= .999f || idx.Length < 180) return idx;
        var a = new Godot.Collections.Array(); a.Resize((int)Mesh.ArrayType.Max);
        a[(int)Mesh.ArrayType.Vertex] = v; if (n != null) a[(int)Mesh.ArrayType.Normal] = n; if (uv != null) a[(int)Mesh.ArrayType.TexUV] = uv;
        if (c != null) a[(int)Mesh.ArrayType.Color] = c; a[(int)Mesh.ArrayType.Index] = idx;
        var im = new ImporterMesh(); im.AddSurface(Mesh.PrimitiveType.Triangles, a);
        // a wide merge angle: the faceted (flat-shaded) kit models are split at every edge, which would lock the simplifier;
        // the decimated triangles still use the original vertices, so their flat normals are kept
        im.GenerateLods(60f, 60f, new Godot.Collections.Array());
        int lc = im.GetSurfaceCount() > 0 ? im.GetSurfaceLodCount(0) : 0, target = (int)(idx.Length * share); var best = idx;
        for (int l = 0; l < lc; l++)
        {
            var li = im.GetSurfaceLodIndices(0, l);
            if (li.Length >= 3 && li.Length % 3 == 0 && li.Length < best.Length) { best = li; if (li.Length <= target) break; }
        }
        return best;
    }

    /// <summary>The far copy of a material: the swaying leaf shader (Flora.Windy) still, since a merged mesh has no per-tree origin to sway about.</summary>
    static Material? FarMat(Material? m)
    {
        if (m is not ShaderMaterial sm || sm.Shader == null || !sm.Shader.Code.Contains("lean_amp")) return m;
        if (_farMats.TryGetValue(m, out var d)) return d;
        var c = (ShaderMaterial)sm.Duplicate(); c.SetShaderParameter("amp", 0f); c.SetShaderParameter("lean_amp", 0f);
        return _farMats[m] = c;
    }

    sealed class Acc { public readonly List<Vector3> V = new(), N = new(); public readonly List<Vector2> UV = new(); public readonly List<Color> C = new(); public readonly List<float> T = new(); public readonly List<int> I = new(); public bool HasUv, HasT; }
    static readonly object NoMat = new();

    /// <summary>One mesh of many far parts (positions relative to the mesh's node), one surface per material; null when empty.</summary>
    public static ArrayMesh? Merge(List<(FarPart p, Transform3D x, Color c)> items)
    {
        var groups = new Dictionary<object, Acc>(); var order = new List<object>();
        foreach (var (p, x, col) in items)
        {
            var nb = x.Basis.Inverse().Transposed();
            foreach (var s in p.S)
            {
                object key = (object?)s.Mat ?? NoMat;
                if (!groups.TryGetValue(key, out var a)) { groups[key] = a = new Acc(); order.Add(key); }
                int b0 = a.V.Count;
                if (s.T != null && !a.HasT) { a.HasT = true; for (int k = a.T.Count / 4; k < b0; k++) { a.T.Add(1); a.T.Add(0); a.T.Add(0); a.T.Add(1); } }
                for (int i = 0; i < s.V.Length; i++)
                {
                    if (a.HasT)
                    {
                        if (s.T != null) { var tg = (x.Basis * new Vector3(s.T[i * 4], s.T[i * 4 + 1], s.T[i * 4 + 2])).Normalized(); a.T.Add(tg.X); a.T.Add(tg.Y); a.T.Add(tg.Z); a.T.Add(s.T[i * 4 + 3]); }
                        else { a.T.Add(1); a.T.Add(0); a.T.Add(0); a.T.Add(1); }
                    }
                    a.V.Add(x * s.V[i]);
                    a.N.Add(s.N != null ? (nb * s.N[i]).Normalized() : Vector3.Up);
                    if (s.UV != null) { if (!a.HasUv) { a.HasUv = true; for (int k = a.UV.Count; k < b0 + i; k++) a.UV.Add(Vector2.Zero); } a.UV.Add(s.UV[i]); }
                    else if (a.HasUv) a.UV.Add(Vector2.Zero);
                    var vc = s.C != null ? s.C[i] : Colors.White;
                    a.C.Add(new Color(vc.R * col.R, vc.G * col.G, vc.B * col.B, vc.A * col.A));
                }
                foreach (int k in s.I) a.I.Add(b0 + k);
            }
        }
        if (order.Count == 0) return null;
        var am = new ArrayMesh();
        foreach (var key in order)
        {
            var a = groups[key]; if (a.I.Count < 3) continue;
            var arr = new Godot.Collections.Array(); arr.Resize((int)Mesh.ArrayType.Max);
            arr[(int)Mesh.ArrayType.Vertex] = a.V.ToArray(); arr[(int)Mesh.ArrayType.Normal] = a.N.ToArray(); arr[(int)Mesh.ArrayType.Color] = a.C.ToArray();
            if (a.HasUv && a.UV.Count == a.V.Count) arr[(int)Mesh.ArrayType.TexUV] = a.UV.ToArray();
            if (a.HasT && a.T.Count == a.V.Count * 4) arr[(int)Mesh.ArrayType.Tangent] = a.T.ToArray();
            arr[(int)Mesh.ArrayType.Index] = a.I.ToArray();
            am.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arr);
            if (key is Material m) am.SurfaceSetMaterial(am.GetSurfaceCount() - 1, m);
        }
        return am.GetSurfaceCount() > 0 ? am : null;
    }

    /// <summary>A merged far mesh of whole meshes (sky island trees, SkyLod.cs); origin = the node's position. Null when nothing could be read.</summary>
    public static ArrayMesh? MergeMeshes(List<(Mesh m, Transform3D world, Color c)> items, Vector3 origin)
    {
        var l = new List<(FarPart, Transform3D, Color)>();
        foreach (var (m, w, c) in items) if (Part(m) is { } p) l.Add((p, new Transform3D(w.Basis, w.Origin - origin), c));
        return l.Count > 0 ? Merge(l) : null;
    }

    // ---------------------------------------------------------------- far patches and felled trees
    public sealed class FarPatch
    {
        public MeshInstance3D Node = null!; public readonly Vector3 Centre; public bool Dirty;
        readonly List<(FarPart p, Transform3D x, Color c)> _items = new(); readonly List<bool> _hidden = new();
        public FarPatch(Vector3 centre) { Centre = centre; }
        public int Add(FarPart p, Transform3D world, Color c) { _items.Add((p, new Transform3D(world.Basis, world.Origin - Centre), c)); _hidden.Add(false); return _items.Count - 1; }
        public void Build()
        {
            Dirty = false; if (!GodotObject.IsInstanceValid(Node)) return;
            var l = new List<(FarPart, Transform3D, Color)>(_items.Count);
            for (int i = 0; i < _items.Count; i++) if (!_hidden[i]) l.Add(_items[i]);
            // never mesh-less (every tree of the cell felled): the near models depend on this node's distance check (visibility parent)
            Node.Mesh = Merge(l) ?? Empty;
        }
        public void SetHidden(int k, bool h)
        {
            if (k < 0 || k >= _hidden.Count || _hidden[k] == h) return;
            _hidden[k] = h; if (!Dirty) { Dirty = true; _dirty.Add(this); }
        }
    }
    static ArrayMesh? _empty;
    /// <summary>One degenerate triangle at the node's origin: draws nothing, keeps the node a real instance.</summary>
    static ArrayMesh Empty
    {
        get
        {
            if (_empty != null) return _empty;
            var arr = new Godot.Collections.Array(); arr.Resize((int)Mesh.ArrayType.Max);
            arr[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Zero, Vector3.Zero };
            _empty = new ArrayMesh(); _empty.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arr); return _empty;
        }
    }
    static readonly Dictionary<MultiMesh, (FarPatch fp, int[] k)> _links = new();
    static readonly List<FarPatch> _dirty = new();

    /// <summary>TreeChop: a tree instance felled (hidden) or grown back; its far copy follows on the next Flush.</summary>
    public static void Hide(MultiMesh mm, int index, bool hidden)
    {
        if (!_links.TryGetValue(mm, out var l)) return;
        if (!GodotObject.IsInstanceValid(l.fp.Node)) { _links.Remove(mm); return; }
        if (index >= 0 && index < l.k.Length) l.fp.SetHidden(l.k[index], hidden);
    }
    /// <summary>Rebuilds the far meshes that changed (TreeField every frame; cheap when nothing did).</summary>
    public static void Flush()
    {
        if (_dirty.Count == 0) return;
        var d = _dirty.ToArray(); _dirty.Clear();
        foreach (var fp in d) if (fp.Dirty) fp.Build();
    }
    /// <summary>Forgets far meshes whose vegetation was rebuilt or freed.</summary>
    public static void Prune()
    {
        var gone = new List<MultiMesh>(); foreach (var (mm, l) in _links) if (!GodotObject.IsInstanceValid(l.fp.Node)) gone.Add(mm);
        foreach (var mm in gone) _links.Remove(mm);
        _dirty.RemoveAll(f => !GodotObject.IsInstanceValid(f.Node));
    }
    internal static void Link(MultiMesh mm, FarPatch fp, int[] k) => _links[mm] = (fp, k);

    static int _farN;
    internal static int NextId() => ++_farN;
    internal static int FloorDiv(int a, int b) => (int)Mathf.Floor(a / (float)b);
    internal static (float cn, float cf, int ratio, int minPer, bool far, float farBegin, float shadowFar, bool fade, float fadeM) Cfg()
    {
        float cn = PatchM; int ratio = Math.Max(1, Mathf.RoundToInt(FarPatchM / cn)); float cf = cn * ratio;
        return (cn, cf, ratio, MinPer, FarOn, FarNear + cf * .5f, ShadowFar, Fade, FadeMargin);
    }
}

/// <summary>Scenery placed by World.Chunked, collected so the far versions can merge every model of a cell (SceneryLod).</summary>
public sealed class SceneryBatch
{
    sealed class Entry
    {
        public Mesh Mesh = null!; public List<Transform3D> Xf = null!; public List<Color>? Cols; public float VisEnd; public Node3D Parent = null!;
        public Action<MultiMesh, MultiMeshInstance3D, int, Transform3D, Transform3D>? Each;
    }
    readonly List<Entry> _e = new();

    public void Add(Mesh mesh, List<Transform3D> list, List<Color>? cols, float visEnd, Node3D parent, Action<MultiMesh, MultiMeshInstance3D, int, Transform3D, Transform3D>? each)
    {
        if (list.Count == 0) return;
        _e.Add(new Entry { Mesh = mesh, Xf = list, Cols = cols, VisEnd = visEnd, Parent = parent, Each = each });
    }

    public void Commit()
    {
        var (Cn, Cf, ratio, minPer, farOn, farBegin, shadowFar, fade, fadeM) = SceneryLod.Cfg();
        float H = World.Half;
        var patches = new Dictionary<(Node3D, int, int, float), SceneryLod.FarPatch>(); var patchOrder = new List<((Node3D, int, int, float) key, SceneryLod.FarPatch fp)>();
        var nodes = new List<(Node3D parent, MultiMeshInstance3D n, SceneryLod.FarPatch? fp, float register)>();
        var calls = new List<(Entry e, MultiMesh mm, MultiMeshInstance3D n, List<int> idx, Vector3 centre)>();
        foreach (var e in _e)
        {
            var part = farOn && e.VisEnd > farBegin + 20f ? SceneryLod.Part(e.Mesh) : null;
            // fine patches; a model's patch with only a few instances joins its far cell
            var fine = new Dictionary<(int, int), List<int>>();
            for (int i = 0; i < e.Xf.Count; i++)
            {
                var o = e.Xf[i].Origin; var k = ((int)Mathf.Floor((o.X + H) / Cn), (int)Mathf.Floor((o.Z + H) / Cn));
                if (!fine.TryGetValue(k, out var l)) fine[k] = l = new List<int>(); l.Add(i);
            }
            var groups = new Dictionary<(bool coarse, int x, int z), List<int>>();
            foreach (var (k, idx) in fine)
            {
                if (idx.Count >= minPer || ratio == 1) { groups[(false, k.Item1, k.Item2)] = idx; continue; }
                var ck = (true, SceneryLod.FloorDiv(k.Item1, ratio), SceneryLod.FloorDiv(k.Item2, ratio));
                if (!groups.TryGetValue(ck, out var cl)) groups[ck] = cl = new List<int>(); cl.AddRange(idx);
            }
            foreach (var (gk, idx) in groups)
            {
                float C = gk.coarse ? Cf : Cn;
                var centre = new Vector3(-H + (gk.x + .5f) * C, 0, -H + (gk.z + .5f) * C);
                var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = e.Cols != null, Mesh = e.Mesh, InstanceCount = idx.Count };
                for (int j = 0; j < idx.Count; j++) { var t = e.Xf[idx[j]]; t.Origin -= centre; mm.SetInstanceTransform(j, t); if (e.Cols != null) mm.SetInstanceColor(j, e.Cols[idx[j]]); }
                SceneryLod.FarPatch? fp = null;
                if (part != null)
                {
                    int fx = gk.coarse ? gk.x : SceneryLod.FloorDiv(gk.x, ratio), fz = gk.coarse ? gk.z : SceneryLod.FloorDiv(gk.z, ratio);
                    var pk = (e.Parent, fx, fz, e.VisEnd);
                    if (!patches.TryGetValue(pk, out fp)) { patches[pk] = fp = new SceneryLod.FarPatch(new Vector3(-H + (fx + .5f) * Cf, 0, -H + (fz + .5f) * Cf)); patchOrder.Add((pk, fp)); }
                    var links = new int[idx.Count];
                    for (int j = 0; j < idx.Count; j++) links[j] = fp.Add(part, e.Xf[idx[j]], e.Cols != null ? e.Cols[idx[j]] : Colors.White);
                    if (e.Each != null) SceneryLod.Link(mm, fp, links);
                }
                float comp = gk.coarse ? (Cf - Cn) * .7071f : 0f;   // a coarse group's centre is farther from its edge instances: keep them drawn as far as before
                bool split = e.Each == null && shadowFar > 0 && (fp != null ? shadowFar + comp < farBegin : e.VisEnd > shadowFar + comp + 10f);   // props: no shadows past shadowFar
                var near = new MultiMeshInstance3D { Multimesh = mm, Position = centre };
                float reg = -1;
                if (split) near.VisibilityRangeEnd = shadowFar + comp;   // margin 0: it and its shadowless twin swap at the same distance
                else if (fp == null) { near.VisibilityRangeEnd = e.VisEnd + comp; near.VisibilityRangeEndMargin = 12f; reg = e.VisEnd + comp; }
                nodes.Add((e.Parent, near, fp, reg));
                if (split)
                {
                    var tw = new MultiMeshInstance3D { Multimesh = mm, Position = centre, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, VisibilityRangeBegin = shadowFar + comp };
                    if (fp == null) { tw.VisibilityRangeEnd = e.VisEnd + comp; tw.VisibilityRangeEndMargin = 12f; }
                    nodes.Add((e.Parent, tw, fp, fp == null ? e.VisEnd + comp : -1));
                }
                if (e.Each != null) calls.Add((e, mm, near, idx, centre));
            }
        }
        // the far meshes first: the near MultiMeshes find them as their visibility parent when they enter the tree
        foreach (var ((parent, _, _, visEnd), fp) in patchOrder)
        {
            fp.Node = new MeshInstance3D
            {
                Name = "SceneryFar" + SceneryLod.NextId(), Position = fp.Centre, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                VisibilityRangeBegin = farBegin, VisibilityRangeBeginMargin = fadeM, VisibilityRangeEnd = visEnd, VisibilityRangeEndMargin = 12f,
                VisibilityRangeFadeMode = fade && fadeM > 0 ? GeometryInstance3D.VisibilityRangeFadeModeEnum.Dependencies : GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled,
            };
            fp.Node.SetMeta("labSkip", true);   // World Lab picking: the near models are the real ones
            fp.Build(); parent.AddChild(fp.Node); World.Scenery.Add((fp.Node, visEnd));
        }
        foreach (var (parent, n, fp, reg) in nodes)
        {
            parent.AddChild(n);
            if (fp != null) n.VisibilityParent = new NodePath("../" + fp.Node.Name);
            if (reg > 0) World.Scenery.Add((n, reg));
        }
        foreach (var (e, mm, n, idx, centre) in calls)
            for (int j = 0; j < idx.Count; j++) { var t = e.Xf[idx[j]]; e.Each!(mm, n, j, t, new Transform3D(t.Basis, t.Origin - centre)); }
        SceneryLod.Flush();
        _e.Clear();
    }
}
