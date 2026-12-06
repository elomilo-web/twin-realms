using System;
using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// Shared materials (2026-12-05: Scarletta's lair ran the D3D12 RESOURCES descriptor heap dry). Every unique material holds its own
/// uniform set (descriptor slots) for as long as it lives, in or out of the tree, and the game made a copy per monster, per body part,
/// per gear piece, per avatar and per effect. Now a copy that is never changed afterwards comes from here: ONE material per (source,
/// colour, flags) key, used by every monster / avatar / effect that wants it.
///  - <see cref="Albedo"/> / <see cref="Tinted"/>: a source material with another albedo colour (monster tints, gear tints, hit flash, wind-up red).
///  - <see cref="Variant"/>: a source material with any edit, keyed by the caller's tag (the tag must say everything the edit changes).
///  - <see cref="Get"/>: a material made once under a name (effects, decor, plates).
///  - <see cref="Colored"/>: a plain lit colour (procedural bodies, props).
/// NEVER change a material that came from here: it is drawn by every owner of the key. To change a colour, ask for the new colour's
/// material and swap the reference (Enemy's tint slots do so).
/// Clearing (area changes, loading screens: <see cref="Settle"/>) only drops the cache's own references: materials still drawn stay
/// alive through their meshes; the rest are freed.
/// </summary>
public static class MatCache
{
    static readonly Dictionary<string, Material> _named = new();
    static readonly Dictionary<(ulong src, long col), BaseMaterial3D> _alb = new();
    /// <summary>Past this many entries the cache starts over (nothing drawn is lost; only later requests make fresh copies).</summary>
    const int Cap = 8000;
    /// <summary>Materials made by the cache since start (dev counter).</summary>
    public static int Made { get; private set; }
    /// <summary>Entries held now.</summary>
    public static int Count => _named.Count + _alb.Count;

    static void Room() { if (Count >= Cap) { _named.Clear(); _alb.Clear(); } }

    /// <summary>A colour as a key: 1/255 steps (values over 1 kept, for emissive and multiplied tints).</summary>
    public static long Q(Color c)
    {
        static long P(float v) => (ushort)(short)Mathf.Clamp(Mathf.RoundToInt(v * 255f), -32768, 32767);
        return (P(c.R) << 48) | (P(c.G) << 32) | (P(c.B) << 16) | P(c.A);
    }
    /// <summary>A colour as a short key text.</summary>
    public static string Hex(Color c) => Q(c).ToString("x");

    /// <summary>The material made once under this key (make runs only the first time).</summary>
    public static T Get<T>(string key, Func<T> make) where T : Material
    {
        if (_named.TryGetValue(key, out var m) && m is T t && GodotObject.IsInstanceValid(t)) return t;
        Room(); t = make(); _named[key] = t; Made++; return t;
    }

    /// <summary>src with this albedo colour, shared: src itself when the colour is already its own.</summary>
    public static BaseMaterial3D Albedo(BaseMaterial3D src, Color c)
    {
        long q = Q(c); if (q == Q(src.AlbedoColor)) return src;
        var key = (src.GetInstanceId(), q);
        if (_alb.TryGetValue(key, out var m) && GodotObject.IsInstanceValid(m)) return m;
        Room(); m = (BaseMaterial3D)src.Duplicate(); m.AlbedoColor = c; _alb[key] = m; Made++; return m;
    }
    /// <summary>src with its albedo multiplied by mul, shared.</summary>
    public static BaseMaterial3D Tinted(BaseMaterial3D src, Color mul) => Albedo(src, src.AlbedoColor * mul);

    /// <summary>A copy of src changed by edit, shared under (src, tag). The tag must name every input of the edit (colours: <see cref="Hex"/>).</summary>
    public static T Variant<T>(T src, string tag, Action<T> edit) where T : Material
        => Get(src.GetInstanceId() + "|" + tag, () => { var d = (T)src.Duplicate(); edit(d); return d; });

    /// <summary>A plain lit colour (roughness, optional glow in the same colour), shared. Opaque even when the colour has alpha (as the copies it replaces).</summary>
    public static StandardMaterial3D Colored(Color c, float rough = .85f, float emission = 0f)
        => Get("col|" + Hex(c) + "|" + rough.ToString("0.###") + "|" + emission.ToString("0.###"), () =>
        {
            var m = new StandardMaterial3D { AlbedoColor = c, Roughness = rough };
            if (emission > 0) { m.EmissionEnabled = true; m.Emission = c; m.EmissionEnergyMultiplier = emission; }
            return m;
        });

    /// <summary>An unshaded colour (effects, markers), alpha-blended when not opaque; add = additive blend.</summary>
    public static StandardMaterial3D Unshaded(Color c, bool add = false, bool noDepth = false, bool twoSided = false)
        => Get("uns|" + Hex(c) + (add ? "|a" : "") + (noDepth ? "|n" : "") + (twoSided ? "|2" : ""), () =>
        {
            var m = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = c, NoDepthTest = noDepth };
            if (c.A < .999f || add) m.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
            if (add) m.BlendMode = BaseMaterial3D.BlendModeEnum.Add;
            if (twoSided) m.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
            return m;
        });

    /// <summary>Drops the cache (materials in use stay alive through their meshes).</summary>
    public static void Clear() { _named.Clear(); _alb.Clear(); }

    /// <summary>
    /// An area change (loading screen, dungeon / lair in or out, teleport): the kept monster bodies of the area left are freed, the cache
    /// starts over, and the garbage collector runs so every material no longer referenced is freed now (a C#-made material lives until
    /// its wrapper is collected: without this, the dropped copies of a long session piled up in the old generations).
    /// </summary>
    public static void Settle(bool pool = true)
    {
        if (pool) Enemy.PoolFlush();
        Clear();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    }

    // ---- dev counter (PerfBench census, the F3 overlay)
    static readonly HashSet<ulong> _seen = new();
    /// <summary>Distinct Material instances on the GeometryInstance3D nodes under root (shown and hidden; next passes included) plus kept monster bodies.</summary>
    public static int LiveCount(Node root)
    {
        _seen.Clear();
        void M(Material? m) { for (int g = 0; m != null && g < 4; g++) { if (!_seen.Add(m.GetInstanceId())) return; m = m.NextPass; } }
        void Walk(Node n)
        {
            if (n is GeometryInstance3D gi)
            {
                M(gi.MaterialOverride); M(gi.MaterialOverlay);
                if (n is MeshInstance3D mi && mi.Mesh != null)
                    for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++) { M(mi.GetSurfaceOverrideMaterial(s)); M(mi.Mesh.SurfaceGetMaterial(s)); }
                else if (n is MultiMeshInstance3D mm && mm.Multimesh?.Mesh is { } mmm)
                    for (int s = 0; s < mmm.GetSurfaceCount(); s++) M(mmm.SurfaceGetMaterial(s));
            }
            foreach (var c in n.GetChildren(true)) Walk(c);
        }
        Walk(root);
        foreach (var b in Enemy.PoolBodies()) Walk(b);
        return _seen.Count;
    }
    static int _live; static ulong _liveAt;
    /// <summary>LiveCount, walked at most once every two seconds (the F3 overlay).</summary>
    public static int LiveCountCached(Node root)
    {
        ulong now = Time.GetTicksMsec();
        if (_liveAt == 0 || now - _liveAt > 2000) { _liveAt = now; _live = LiveCount(root); }
        return _live;
    }
}
