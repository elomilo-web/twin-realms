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
    /// <summary>End, but the nodes made after the world is shown, a step a frame (LateBuild, nearest <paramref name="at"/> first).</summary>
    public static void EndLater(Vector3 at, string kind) { var b = Open; Open = null; b?.CommitLater(at, kind); }

    // ---------------------------------------------------------------- far versions of meshes
    internal sealed class FarSurf { public Vector3[] V = null!; public Vector3[]? N; public Vector2[]? UV; public Color[]? C; public float[]? T; public int[] I = null!; public Material? Mat; }
    /// <summary>
    /// A mesh's far version. Read on the main thread (Raw: the surface arrays and far materials, no decimation), decimated on first use by
    /// Finish (any thread; the far-mesh worker, 2026-12-06 load time). The decimation is cached by geometry (DecimateCached), so the tinted
    /// and windy copies of one model (Lands.LeafTinted, Flora.Windy: other Mesh objects, the same vertices) decimate once, not once each.
    /// </summary>
    public sealed class FarPart
    {
        internal FarSurf[] S = null!; public int Tris; internal float Share = 1f;
        volatile bool _ready; readonly object _lock = new();
        internal bool Ready => _ready;
        /// <summary>Decimates the surfaces (once); false when a surface's indices were bad (the part then draws nothing).</summary>
        internal void Finish()
        {
            if (_ready) return;
            lock (_lock)
            {
                if (_ready) return;
                var list = new List<FarSurf>(S.Length); int tris = 0;
                foreach (var s in S)
                {
                    var use = DecimateCached(s.V, s.N, s.UV, s.C, s.I, Share);
                    // keep only the vertices the decimated triangles use
                    var remap = new int[s.V.Length]; Array.Fill(remap, -1); int n = 0; bool ok = true;
                    var V = new List<Vector3>(); var N = s.N != null ? new List<Vector3>() : null; var U = s.UV != null ? new List<Vector2>() : null; var C = s.C != null ? new List<Color>() : null;
                    var T = s.T != null ? new List<float>() : null;
                    var I = new int[use.Length];
                    for (int k = 0; k < use.Length; k++)
                    {
                        int o = use[k]; if (o < 0 || o >= s.V.Length) { ok = false; break; }
                        if (remap[o] < 0) { remap[o] = n++; V.Add(s.V[o]); N?.Add(s.N![o]); U?.Add(s.UV![o]); C?.Add(s.C![o]); if (T != null) for (int q = 0; q < 4; q++) T.Add(s.T![o * 4 + q]); }
                        I[k] = remap[o];
                    }
                    if (!ok) continue;
                    list.Add(new FarSurf { V = V.ToArray(), N = N?.ToArray(), UV = U?.ToArray(), C = C?.ToArray(), T = T?.ToArray(), I = I, Mat = s.Mat });
                    tris += I.Length / 3;
                }
                S = list.ToArray(); Tris = tris; _ready = true;
            }
        }
    }
    static readonly Dictionary<Mesh, FarPart?> _parts = new();
    static readonly Dictionary<Material, Material> _farMats = new();

    /// <summary>A decimated copy of a mesh for far drawing (cached per mesh; null when it cannot be read). Main thread.</summary>
    public static FarPart? Part(Mesh m) { var p = Raw(m); p?.Finish(); return p; }

    /// <summary>A mesh's far version, read but not yet decimated (cached per mesh; null when it cannot be read). Main thread.</summary>
    internal static FarPart? Raw(Mesh m)
    {
        if (_parts.TryGetValue(m, out var p)) return p;
        p = null;
        try
        {
            var list = new List<FarSurf>(); bool ok = true;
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
                list.Add(new FarSurf { V = v, N = nv, UV = uv, C = cv, T = tv, I = idx, Mat = FarMat(m.SurfaceGetMaterial(s)) });
            }
            if (ok && list.Count > 0) p = new FarPart { S = list.ToArray(), Share = FarShare };
        }
        catch (Exception e) { GD.PushWarning("[SCENERY] no far version of a mesh: " + e.Message); p = null; }
        _parts[m] = p; return p;
    }
    static Variant? Get(Godot.Collections.Array arr, Mesh.ArrayType t) { var x = arr[(int)t]; return x.VariantType == Variant.Type.Nil ? (Variant?)null : x; }
    static int[] Seq(int n) { var a = new int[n - n % 3]; for (int i = 0; i < a.Length; i++) a[i] = i; return a; }

    // the decimated index lists by geometry (vertex and index counts and a sample of both): one decimation per model
    static readonly Dictionary<long, int[]> _dec = new(); static readonly object _decLock = new();
    static int[] DecimateCached(Vector3[] v, Vector3[]? n, Vector2[]? uv, Color[]? c, int[] idx, float share)
    {
        if (share >= .999f || idx.Length < 180) return idx;
        long h;
        unchecked
        {
            h = v.Length * 1000003L + idx.Length * 31L + (long)(share * 1000);
            int st = Math.Max(1, v.Length / 24); for (int i = 0; i < v.Length; i += st) h = h * 1000003L ^ v[i].GetHashCode();
            st = Math.Max(1, idx.Length / 24); for (int i = 0; i < idx.Length; i += st) h = h * 1000003L ^ idx[i];
        }
        lock (_decLock) if (_dec.TryGetValue(h, out var done)) return done;
        var r = Decimate(v, n, uv, c, idx, share);
        lock (_decLock) _dec[h] = r;
        return r;
    }

    /// <summary>The index list of the generated LOD nearest below farShare of the triangles (the smallest one when none is that small).</summary>
    static int[] Decimate(Vector3[] v, Vector3[]? n, Vector2[]? uv, Color[]? c, int[] idx, float share)
    {
        if (share >= .999f || idx.Length < 180) return idx;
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

    /// <summary>One merged surface's arrays (built on any thread; made a mesh on the main thread, ToMesh).</summary>
    internal sealed class MSurf { public Material? Mat; public Vector3[] V = null!, N = null!; public Color[] C = null!; public Vector2[]? UV; public float[]? T; public int[] I = null!; }

    /// <summary>One mesh of many far parts (positions relative to the mesh's node), one surface per material; null when empty.</summary>
    public static ArrayMesh? Merge(List<(FarPart p, Transform3D x, Color c)> items) => ToMesh(MergeData(items));

    /// <summary>The merged surfaces' arrays (any thread: decimates the parts not yet done).</summary>
    internal static List<MSurf> MergeData(List<(FarPart p, Transform3D x, Color c)> items)
    {
        // one surface per material, cut at scenery.farSurfVerts vertices (round 7: a 21,728-vertex far mesh took 29 ms to hand to the engine
        // in one go; the pieces go in one a step, Pump)
        int maxV = Math.Max(1000, (int)PerfCfg.F("scenery.farSurfVerts", 6000));
        var groups = new Dictionary<object, Acc>(); var order = new List<(object key, Acc a)>();
        foreach (var (p, x, col) in items)
        {
            p.Finish();
            var nb = x.Basis.Inverse().Transposed();
            foreach (var s in p.S)
            {
                object key = (object?)s.Mat ?? NoMat;
                if (!groups.TryGetValue(key, out var a) || a.V.Count > 0 && a.V.Count + s.V.Length > maxV) { groups[key] = a = new Acc(); order.Add((key, a)); }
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
        var res = new List<MSurf>(order.Count);
        foreach (var (key, a) in order)
        {
            if (a.I.Count < 3) continue;
            res.Add(new MSurf
            {
                Mat = key as Material, V = a.V.ToArray(), N = a.N.ToArray(), C = a.C.ToArray(), I = a.I.ToArray(),
                UV = a.HasUv && a.UV.Count == a.V.Count ? a.UV.ToArray() : null, T = a.HasT && a.T.Count == a.V.Count * 4 ? a.T.ToArray() : null,
            });
        }
        return res;
    }

    /// <summary>The mesh of merged surfaces (main thread); null when empty.</summary>
    internal static ArrayMesh? ToMesh(List<MSurf>? d)
    {
        if (d == null || d.Count == 0) return null;
        var am = new ArrayMesh();
        foreach (var s in d) AddSurface(am, s);
        return am.GetSurfaceCount() > 0 ? am : null;
    }
    static void AddSurface(ArrayMesh am, MSurf s)
    {
        var arr = new Godot.Collections.Array(); arr.Resize((int)Mesh.ArrayType.Max);
        arr[(int)Mesh.ArrayType.Vertex] = s.V; arr[(int)Mesh.ArrayType.Normal] = s.N; arr[(int)Mesh.ArrayType.Color] = s.C;
        if (s.UV != null) arr[(int)Mesh.ArrayType.TexUV] = s.UV;
        if (s.T != null) arr[(int)Mesh.ArrayType.Tangent] = s.T;
        arr[(int)Mesh.ArrayType.Index] = s.I;
        am.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arr);
        if (s.Mat != null) am.SurfaceSetMaterial(am.GetSurfaceCount() - 1, s.Mat);
    }
    /// <summary>A mesh made a surface per call (Pump): true when <paramref name="done"/> got it.</summary>
    static Func<List<MSurf>?, bool> Stepwise(Action<ArrayMesh?> done)
    {
        ArrayMesh? am = null; int i = 0;
        return d =>
        {
            if (d == null || d.Count == 0) { done(null); return true; }
            am ??= new ArrayMesh();
            AddSurface(am, d[i++]);
            if (i < d.Count) return false;
            done(am.GetSurfaceCount() > 0 ? am : null); am = null; i = 0; return true;
        };
    }

    /// <summary>A merged far mesh of whole meshes (sky island trees, SkyLod.cs); origin = the node's position. Null when nothing could be read.</summary>
    public static ArrayMesh? MergeMeshes(List<(Mesh m, Transform3D world, Color c)> items, Vector3 origin)
    {
        var l = MeshItems(items, origin);
        return l.Count > 0 ? Merge(l) : null;
    }
    static List<(FarPart, Transform3D, Color)> MeshItems(List<(Mesh m, Transform3D world, Color c)> items, Vector3 origin)
    {
        var l = new List<(FarPart, Transform3D, Color)>();
        foreach (var (m, w, c) in items) if (Raw(m) is { } p) l.Add((p, new Transform3D(w.Basis, w.Origin - origin), c));
        return l;
    }
    /// <summary>MergeMeshes after the world is shown: decimated and merged on the far-mesh worker, <paramref name="done"/> on the main thread
    /// with the mesh (not called when nothing could be merged). Nearest to the hero first.</summary>
    public static void MergeMeshesLater(List<(Mesh m, Transform3D world, Color c)> items, Vector3 origin, Action<ArrayMesh> done)
    {
        var l = MeshItems(items, origin); if (l.Count == 0) return;
        Enqueue(new Job { At = origin, Work = () => MergeData(l), Apply = Stepwise(m => { if (m != null) done(m); }) });
    }

    // ---------------------------------------------------------------- the far-mesh worker (2026-12-06: "Charting the far lands" took 4.9 s)
    // The far meshes are built after the world is shown: decimation and merging on a worker thread (one at a time, the job nearest the hero
    // first), the meshes made on the main thread a few milliseconds a frame (Pump). Until a cell's far mesh is in, its near models draw out to
    // their own range (the scenery's visEnd), so nothing pops out; then they hand over to it (visibility parent).
    sealed class Job { public Vector3 At; public Func<List<MSurf>?> Work = null!; public Func<List<MSurf>?, bool> Apply = null!; public List<MSurf>? Result; }
    static Job? _cur;   // (the job whose mesh is going in a surface a step)
    static readonly List<Job> _queue = new(); static readonly object _qLock = new(); static bool _working; static Vector3 _focus;
    static readonly System.Collections.Concurrent.ConcurrentQueue<Job> _done = new();
    /// <summary>Far meshes still being built (the worker's queue and the finished ones not yet handed to the scene).</summary>
    public static int Pending { get { lock (_qLock) return _queue.Count + _done.Count + (_working ? 1 : 0); } }

    static void Enqueue(Job j)
    {
        EnsurePump();
        lock (_qLock)
        {
            if (_queue.Count == 0 && !(Player.Instance is { } pl && GodotObject.IsInstanceValid(pl))) _focus = new Vector3(Game.D.PosX, 0, Game.D.PosZ);
            _queue.Add(j);
            if (!_working) { _working = true; System.Threading.Tasks.Task.Run(Work); }
        }
    }
    static void Work()
    {
        while (true)
        {
            Job j;
            lock (_qLock)
            {
                if (_queue.Count == 0) { _working = false; return; }
                int bi = 0; float bd = float.MaxValue;
                for (int i = 0; i < _queue.Count; i++) { var a = _queue[i].At; float dx = a.X - _focus.X, dz = a.Z - _focus.Z, d = dx * dx + dz * dz; if (d < bd) { bd = d; bi = i; } }
                j = _queue[bi]; _queue[bi] = _queue[^1]; _queue.RemoveAt(_queue.Count - 1);
            }
            try { j.Result = j.Work(); }
            catch (Exception e) { GD.PushWarning("[SCENERY] far mesh failed: " + e.Message); j.Result = null; }
            _done.Enqueue(j);
        }
    }
    /// <summary>Main thread, every frame (SceneryFarPump): the finished far meshes into the scene, up to scenery.pumpMs a frame.</summary>
    public static void Pump()
    {
        if (Player.Instance is { } pl && GodotObject.IsInstanceValid(pl) && pl.IsInsideTree()) { var p = pl.GlobalPosition; lock (_qLock) _focus = p; }
        if (_cur == null && _done.IsEmpty) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); double budget = PerfCfg.F("scenery.pumpMs", 3f) * System.Diagnostics.Stopwatch.Frequency / 1000.0;
        while (_cur != null || _done.TryDequeue(out _cur))
        {
            var j = _cur!; bool fin = true;
            long a0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try { fin = j.Apply(j.Result); } catch (Exception e) { GD.PushWarning("[SCENERY] far mesh not placed: " + e.Message); }
            if (fin) _cur = null;
            double am = (System.Diagnostics.Stopwatch.GetTimestamp() - a0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (am > 25 && !LoadScreen.Busy) GD.Print($"[LATE] slow piece 'far mesh surface': {am:0} ms");
            if (System.Diagnostics.Stopwatch.GetTimestamp() - t0 > budget) break;
        }
    }
    static SceneryFarPump? _pump;
    internal static void EnsurePump()
    {
        if (_pump != null && GodotObject.IsInstanceValid(_pump) && !_pump.IsQueuedForDeletion()) return;
        Node? host = (Node?)World.I ?? Game.Root; if (host == null || !GodotObject.IsInstanceValid(host)) return;
        _pump = new SceneryFarPump { Name = "SceneryFarPump", ProcessMode = Node.ProcessModeEnum.Always }; host.CallDeferred(Node.MethodName.AddChild, _pump);
    }

    // ---------------------------------------------------------------- far patches and felled trees
    public sealed class FarPatch
    {
        public MeshInstance3D Node = null!; public readonly Vector3 Centre; public bool Dirty;
        /// <summary>The far mesh is in and the near models hand over to it (until then they draw out to their own range).</summary>
        public bool Ready;
        /// <summary>The near MultiMeshes that take this as their visibility parent once Ready.</summary>
        internal readonly List<GeometryInstance3D> Near = new();
        readonly List<(FarPart p, Transform3D x, Color c)> _items = new(); readonly List<bool> _hidden = new(); int _ver;
        public FarPatch(Vector3 centre) { Centre = centre; }
        public int Add(FarPart p, Transform3D world, Color c) { lock (_items) { _items.Add((p, new Transform3D(world.Basis, world.Origin - Centre), c)); _hidden.Add(false); return _items.Count - 1; } }
        /// <summary>The parts still shown (any thread), and the version of the hidden set they reflect.</summary>
        internal List<(FarPart, Transform3D, Color)> Shown(out int ver)
        {
            lock (_items)
            {
                ver = _ver; var l = new List<(FarPart, Transform3D, Color)>(_items.Count);
                for (int i = 0; i < _items.Count; i++) if (!_hidden[i]) l.Add(_items[i]);
                return l;
            }
        }
        /// <summary>Rebuilds the far mesh now (main thread; a felled tree once the far mesh is in).</summary>
        public void Build()
        {
            Dirty = false; if (!Ready || !GodotObject.IsInstanceValid(Node)) return;
            BuildLater();   // merged on the worker and handed in a surface a step, like the first time (the old mesh shows meanwhile)
        }
        /// <summary>Builds the far mesh on the worker, then hands the near models over to it.</summary>
        internal void BuildLater()
        {
            int ver = 0;
            ArrayMesh? am = null; int i = 0;
            Enqueue(new Job
            {
                At = Centre, Work = () => MergeData(Shown(out ver)),
                Apply = d =>
                {
                    if (d == null || !GodotObject.IsInstanceValid(Node) || Hidden || d.Count == 0) { am = null; Arrive(d, ver, null); return true; }
                    am ??= new ArrayMesh(); AddSurface(am, d[i++]);
                    if (i < d.Count) return false;
                    Arrive(d, ver, am); return true;
                },
            });
        }
        /// <summary>Out of the scenario for now (the overworld hidden while the hero is in a dungeon or lair: Over.Visible = false). Setting the
        /// mesh of a visibility parent then made the renderer complain ("dep_instance->array_index == -1", ~117 times in a lair), so changes wait.</summary>
        internal bool Hidden
        {
            get
            {
                if (!GodotObject.IsInstanceValid(Node) || !Node.IsInsideTree()) return false;
                if (Node.GetParent() is Node3D par && !par.IsVisibleInTree()) return true;
                foreach (var n in Near) if (GodotObject.IsInstanceValid(n) && n.IsInsideTree() && !n.IsVisibleInTree()) return true;
                return false;
            }
        }
        internal (List<MSurf> d, int ver)? Waiting;
        internal void Arrive(List<MSurf>? d, int ver, ArrayMesh? made = null)
        {
            if (!GodotObject.IsInstanceValid(Node) || d == null) return;   // (failed: the near models keep drawing to their own range)
            if (Hidden) { Waiting = (d, ver); if (!_dirty.Contains(this)) _dirty.Add(this); return; }   // (placed by Flush once the land is shown again)
            Waiting = null;
            var mesh = made ?? ToMesh(d);
            Node.Mesh = mesh != null && mesh.GetSurfaceCount() > 0 ? mesh : Empty; Node.Visible = true; Ready = true;
            if (Node.IsInsideTree())
                foreach (var n in Near) if (GodotObject.IsInstanceValid(n) && n.IsInsideTree()) n.VisibilityParent = n.GetPathTo(Node);
            int now; lock (_items) now = _ver;
            if (now != ver && !Dirty) { Dirty = true; _dirty.Add(this); }   // a tree felled while it was built
        }
        public void SetHidden(int k, bool h)
        {
            lock (_items) { if (k < 0 || k >= _hidden.Count || _hidden[k] == h) return; _hidden[k] = h; _ver++; }
            if (Ready && !Dirty) { Dirty = true; _dirty.Add(this); }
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
        foreach (var fp in d)
        {
            if (!GodotObject.IsInstanceValid(fp.Node)) continue;
            if (fp.Hidden) { if (!_dirty.Contains(fp)) _dirty.Add(fp); continue; }   // the overworld is hidden (a dungeon, a lair): later
            if (fp.Waiting is { } w) fp.Arrive(w.d, w.ver);
            if (fp.Dirty) fp.Build();
        }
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

    /// <summary>Everything now (the start land, the home island).</summary>
    public void Commit() { var s = Steps(); while (s.MoveNext()) { } }
    /// <summary>After the world is shown, a little a frame (LateBuild): one MultiMesh, a few nodes or a few dozen tree registrations a step.</summary>
    public void CommitLater(Vector3 at, string kind) => LateBuild.AddSteps(at, kind, Steps());

    IEnumerator<bool> Steps()
    {
        var (Cn, Cf, ratio, minPer, farOn, farBegin, shadowFar, fade, fadeM) = SceneryLod.Cfg();
        float H = World.Half;
        var patches = new Dictionary<(Node3D, int, int, float), SceneryLod.FarPatch>(); var patchOrder = new List<((Node3D, int, int, float) key, SceneryLod.FarPatch fp)>();
        var nodes = new List<(Node3D parent, MultiMeshInstance3D n, SceneryLod.FarPatch? fp, float register)>();
        var calls = new List<(Entry e, MultiMesh mm, MultiMeshInstance3D n, List<int> idx, Vector3 centre)>();
        foreach (var e in _e)
        {
            var part = farOn && e.VisEnd > farBegin + 20f ? SceneryLod.Raw(e.Mesh) : null;   // (decimated later, on the far-mesh worker)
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
                // one buffer for every instance (12 transform floats by rows, then 4 colour floats): two engine calls per instance were most of
                // a land's commit time
                int stride = e.Cols != null ? 16 : 12; var buf = new float[idx.Count * stride];
                for (int j = 0; j < idx.Count; j++)
                {
                    var t = e.Xf[idx[j]]; var b = t.Basis; var o = t.Origin - centre; int q = j * stride;
                    buf[q] = b.Row0.X; buf[q + 1] = b.Row0.Y; buf[q + 2] = b.Row0.Z; buf[q + 3] = o.X;
                    buf[q + 4] = b.Row1.X; buf[q + 5] = b.Row1.Y; buf[q + 6] = b.Row1.Z; buf[q + 7] = o.Y;
                    buf[q + 8] = b.Row2.X; buf[q + 9] = b.Row2.Y; buf[q + 10] = b.Row2.Z; buf[q + 11] = o.Z;
                    if (e.Cols != null) { var c = e.Cols[idx[j]]; buf[q + 12] = c.R; buf[q + 13] = c.G; buf[q + 14] = c.B; buf[q + 15] = c.A; }
                }
                mm.Buffer = buf;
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
                // with a far cell: drawn out to their own range until its far mesh is in (built after the world is shown), then the far
                // mesh's distance check takes over (visibility parent; the own range, past the far start, no longer matters)
                if (split) near.VisibilityRangeEnd = shadowFar + comp;   // margin 0: it and its shadowless twin swap at the same distance
                else { near.VisibilityRangeEnd = e.VisEnd + comp; near.VisibilityRangeEndMargin = 12f; reg = e.VisEnd + comp; }
                nodes.Add((e.Parent, near, fp, reg));
                if (split)
                {
                    var tw = new MultiMeshInstance3D { Multimesh = mm, Position = centre, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, VisibilityRangeBegin = shadowFar + comp };
                    tw.VisibilityRangeEnd = e.VisEnd + comp; tw.VisibilityRangeEndMargin = 12f;
                    nodes.Add((e.Parent, tw, fp, e.VisEnd + comp));
                }
                if (e.Each != null) calls.Add((e, mm, near, idx, centre));
                yield return false;   // (one group's MultiMesh a step)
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
            fp.Node.Visible = false;   // no mesh yet (BuildLater)
            if (!GodotObject.IsInstanceValid(parent)) yield break;   // (the vegetation was rebuilt or freed meanwhile)
            parent.AddChild(fp.Node); World.Scenery.Add((fp.Node, visEnd));
        }
        yield return false;
        int kn = 0;
        foreach (var (parent, n, fp, reg) in nodes)
        {
            if (!GodotObject.IsInstanceValid(parent)) yield break;
            parent.AddChild(n);
            fp?.Near.Add(n);
            if (reg > 0) World.Scenery.Add((n, reg));
            if (++kn % 8 == 0) yield return false;
        }
        kn = 0;
        foreach (var (e, mm, n, idx, centre) in calls)
            for (int j = 0; j < idx.Count; j++)
            {
                var t = e.Xf[idx[j]]; e.Each!(mm, n, j, t, new Transform3D(t.Basis, t.Origin - centre));
                if (++kn % 64 == 0) yield return false;
            }
        foreach (var (_, fp) in patchOrder) fp.BuildLater();   // nearest the hero first, after the world is shown
        _e.Clear();
    }
}

/// <summary>Hands the far meshes the worker finished to the scene, a few milliseconds a frame (SceneryLod.Pump). Under the World.</summary>
public partial class SceneryFarPump : Node
{
    public override void _Process(double delta) { using (Prof.Scope(LodId)) SceneryLod.Pump(); using (Prof.Scope(LateId)) LateBuild.Pump(); }
    static readonly int LodId = Prof.Id("scenery_lod"), LateId = Prof.Id("late_build");   // timed for the autoplay hitch table
}

/// <summary>
/// World-build work that can wait until the world is shown (the far lands' ground, trees and colliders: Lands.Terrain, Lands.Vegetation).
/// Run a few milliseconds a frame (lands.lateMs 3; lateMsIdle 10 while the hero stands still; lateMsLoading 40 behind a load screen), nearest
/// the hero first, the pieces of one place in the order they were added. A piece is small (a few collider shapes, one terrain tile, one
/// mesh) or a stepper that does a little per call (SceneryBatch.Steps). Each piece is timed by kind: the slow ones are logged ([LATE]).
/// </summary>
public static class LateBuild
{
    sealed class Piece { public Vector3 At; public string Kind = ""; public Func<bool> Step = null!; }
    static readonly List<Piece> _q = new();
    static readonly Dictionary<string, (double worst, double total, int n)> _stats = new();
    public static int Count => _q.Count;
    /// <summary>A one-call piece.</summary>
    public static void Add(Vector3 at, Action run, string kind = "piece") => AddSteps(at, kind, () => { run(); return true; });
    /// <summary>A piece called again (in later frames, within the budget) until it returns true.</summary>
    public static void AddSteps(Vector3 at, string kind, Func<bool> step) { _q.Add(new Piece { At = at, Kind = kind, Step = step }); SceneryLod.EnsurePump(); }
    /// <summary>A stepper over an enumerator (each MoveNext is one small step).</summary>
    public static void AddSteps(Vector3 at, string kind, IEnumerator<bool> steps) => AddSteps(at, kind, () => !steps.MoveNext());
    /// <summary>Runs everything left now (a teleport straight into a land whose trees are not made yet).</summary>
    public static void Flush() { while (_q.Count > 0) RunNext(Vector3.Zero, false); }
    public static void Pump()
    {
        if (_q.Count == 0) return;
        var pl = Player.Instance; bool ok = pl != null && GodotObject.IsInstanceValid(pl) && pl.IsInsideTree();
        var me = ok ? pl!.GlobalPosition : new Vector3(Game.D.PosX, 0, Game.D.PosZ);
        bool still = ok && pl!.Velocity.LengthSquared() < .09f;
        double ms = LoadScreen.Busy ? PerfCfg.F("lands.lateMsLoading", 40f) : still ? PerfCfg.F("lands.lateMsIdle", 10f) : PerfCfg.F("lands.lateMs", 3f);
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); double budget = ms * System.Diagnostics.Stopwatch.Frequency / 1000.0;
        do RunNext(me, true); while (_q.Count > 0 && System.Diagnostics.Stopwatch.GetTimestamp() - t0 < budget);
        if (_q.Count == 0) Report();
    }
    static void RunNext(Vector3 me, bool nearest)
    {
        int bi = 0;
        if (nearest)
        {
            float bd = float.MaxValue;
            for (int i = 0; i < _q.Count; i++) { var a = _q[i].At; float d = (a.X - me.X) * (a.X - me.X) + (a.Z - me.Z) * (a.Z - me.Z); if (d < bd - 1f) { bd = d; bi = i; } }
        }
        var p = _q[bi]; bool done = true;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try { done = p.Step(); } catch (Exception e) { GD.PushWarning("[LATE] piece '" + p.Kind + "' failed: " + e.Message); }
        double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        var s = _stats.GetValueOrDefault(p.Kind); _stats[p.Kind] = (Math.Max(s.worst, ms), s.total + ms, s.n + 1);
        if (ms > 25 && !LoadScreen.Busy) GD.Print($"[LATE] slow piece '{p.Kind}': {ms:0} ms");
        if (done) _q.Remove(p);
    }
    static void Report()
    {
        if (_stats.Count == 0) return;
        var l = new List<string>(); foreach (var (k, s) in _stats) l.Add($"{k} x{s.n} worst {s.worst:0.0} ms, total {s.total:0} ms");
        GD.Print("[LATE] all built: " + string.Join("; ", l)); _stats.Clear();
    }
}