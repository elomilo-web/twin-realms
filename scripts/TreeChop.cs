using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>One choppable world tree: an instance of a vegetation MultiMesh (World / Lands), its trunk collider, its health.</summary>
public sealed class ChopTree
{
    public int Id; public Vector3 Base; public float Height, Radius;
    public MultiMesh Mm = null!; public MultiMeshInstance3D Node = null!; public int Index; public Transform3D Local;
    public CollisionShape3D? Col; public float Hp = -1; public bool Down, Settled; public Node3D? Stump;
    public float ShakeT, GrowT = -1; public Vector3 ShakeAxis = Vector3.Right;
    public bool Valid => GodotObject.IsInstanceValid(Node) && !Node.IsQueuedForDeletion() && Node.Multimesh == Mm;
}

/// <summary>
/// Choppable trees (2026-12-04, the owner: "make trees choppable with weapons as well"; data/gather.json "trees"). The forest trees are drawn
/// as MultiMesh instances (World.KitVegetation / Lands.Vegetation register every one here through World.Chunked); a felled tree's instance is
/// shrunk to nothing, its trunk collider switched off, a temporary model falls over in its place and breaks into logs and leaves, a stump
/// stays, and it grows back after trees.respawn seconds. Hit with the attack in mining mode (aimed with the crosshair, PlayerTools.cs) or by
/// a melee swing in combat (SwingTick, like the breakable props). Felled trees are kept in the save (PlayerStats.Chopped: tree id -> unix time),
/// ids from the tree's position so they are the same every build. Not shared in multiplayer: each hero's world has its own felled trees.
/// </summary>
public static class TreeChop
{
    static readonly Dictionary<long, List<ChopTree>> _grid = new();
    static readonly Dictionary<long, List<(CollisionShape3D cs, float r, Vector2 p)>> _cols = new();
    public static readonly Dictionary<int, ChopTree> ById = new();
    static readonly HashSet<ChopTree> _moving = new();
    const float G = 8f;
    static JsonElement _cfg; static bool _loaded;
    static readonly Random _rng = new();

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        using var doc = JsonUtil.Load("res://data/gather.json");
        _cfg = doc.RootElement.TryGetProperty("trees", out var t) && t.ValueKind == JsonValueKind.Object ? t.Clone() : default;
    }
    /// <summary>A number from data/gather.json "trees".</summary>
    public static float Cfg(string k, float d) { Load(); return _cfg.ValueKind == JsonValueKind.Object ? JsonUtil.F(_cfg, k, d) : d; }
    static string CfgS(string k, string d) { Load(); return _cfg.ValueKind == JsonValueKind.Object ? JsonUtil.S(_cfg, k, d) : d; }
    static long Cell(float x, float z) => ((long)Mathf.FloorToInt(x / G) << 32) ^ (uint)Mathf.FloorToInt(z / G);
    public static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    // ---------------------------------------------------------------- registering (world build)
    /// <summary>Forget trees whose vegetation was rebuilt or freed (World.BuildVegetation calls this first).</summary>
    public static void Prune()
    {
        foreach (var (id, t) in ById.ToList()) if (!t.Valid) { ById.Remove(id); _moving.Remove(t); if (t.Stump != null && GodotObject.IsInstanceValid(t.Stump)) t.Stump.QueueFree(); }
        foreach (var (k, l) in _grid.ToList()) { l.RemoveAll(t => !t.Valid); if (l.Count == 0) _grid.Remove(k); }
        foreach (var (k, l) in _cols.ToList()) { l.RemoveAll(c => !GodotObject.IsInstanceValid(c.cs)); if (l.Count == 0) _cols.Remove(k); }
    }
    /// <summary>A tree's trunk collider (World / Lands vegetation), matched to its tree by position.</summary>
    public static void AddCollider(CollisionShape3D cs, float x, float z, float r)
    {
        long c = Cell(x, z); if (!_cols.TryGetValue(c, out var l)) _cols[c] = l = new(); l.Add((cs, r, new Vector2(x, z)));
    }
    /// <summary>World.Chunked: one tree instance (index in mm, drawn by node) with its world transform; local = the instance transform in the MultiMesh.</summary>
    public static void Register(MultiMesh mm, MultiMeshInstance3D node, int index, Transform3D world, Transform3D local)
    {
        if (Net.Dedicated) return;
        var box = world * mm.Mesh.GetAabb();
        float x = world.Origin.X, z = world.Origin.Z;
        // the trunk collider nearest the spot (within 0.8 m), else a radius from the tree's width
        CollisionShape3D? col = null; float r = Mathf.Clamp(Mathf.Min(box.Size.X, box.Size.Z) * .08f, .25f, .9f), bestD = .8f;
        for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++)
                if (_cols.TryGetValue(Cell(x + dx * G, z + dz * G), out var cl))
                    foreach (var (cs, cr, p) in cl) { float d = p.DistanceTo(new Vector2(x, z)); if (d < bestD && GodotObject.IsInstanceValid(cs)) { bestD = d; col = cs; r = cr; } }
        var t = new ChopTree { Id = IdAt(x, z), Base = new Vector3(x, box.Position.Y + .15f, z), Height = box.Size.Y, Radius = r, Mm = mm, Node = node, Index = index, Local = local, Col = col };
        ById[t.Id] = t; long c = Cell(x, z); if (!_grid.TryGetValue(c, out var l)) _grid[c] = l = new(); l.Add(t);
        Field(node);
        if (Game.D?.Chopped is { } ch && ch.TryGetValue(t.Id.ToString(), out long when) && Now() - when < Cfg("respawn", 600)) SetDown(t, false);
    }
    static int IdAt(float x, float z)
    {
        uint h = 2166136261u;
        foreach (int v in new[] { Mathf.RoundToInt(x * 4f), Mathf.RoundToInt(z * 4f), 7 }) for (int s = 0; s < 32; s += 8) { h ^= (uint)(v >> s) & 255u; h *= 16777619u; }
        int id = (int)(h & 0x7fffffff); if (id == 0) id = 1;
        while (ById.TryGetValue(id, out var o) && o.Valid) id = id == int.MaxValue ? 1 : id + 1;
        return id;
    }
    static TreeField? _field;
    static void Field(Node3D near)
    {
        if (_field != null && GodotObject.IsInstanceValid(_field) && !_field.IsQueuedForDeletion()) return;
        Node? host = World.I as Node ?? near.GetParent(); if (host == null) return;
        _field = new TreeField { Name = "TreeField" }; host.CallDeferred(Node.MethodName.AddChild, _field);
    }

    // ---------------------------------------------------------------- finding trees
    static IEnumerable<ChopTree> Near(Vector3 at, float r)
    {
        int x0 = Mathf.FloorToInt((at.X - r) / G), x1 = Mathf.FloorToInt((at.X + r) / G), z0 = Mathf.FloorToInt((at.Z - r) / G), z1 = Mathf.FloorToInt((at.Z + r) / G);
        for (int cx = x0; cx <= x1; cx++) for (int cz = z0; cz <= z1; cz++)
                if (_grid.TryGetValue(((long)cx << 32) ^ (uint)cz, out var l)) foreach (var t in l) if (!t.Down && t.Valid) { Settle(t); yield return t; }
    }
    /// <summary>
    /// The tree's foot on the drawn ground: the trees stand on the smooth terrain height, but inside the block square the 1 m blocks around
    /// a trunk are often a block or two higher, burying its foot. Aim height (Aim), combat reach (SwingTick), the fall pivot and the stump
    /// all measure from Base, so a buried foot put the "trunk" partly underground: aimed at a metre above it, the crosshair met the ground
    /// blocks first and no blow ever landed (autoplay chop_failed, hp share 1.00, 2026-12-06). Raised once the blocks there are drawn.
    /// </summary>
    static void Settle(ChopTree t)
    {
        if (t.Settled || !BlockWorld.Drawn(t.Base.X, t.Base.Z)) return;
        if (BlockWorld.StandTop(t.Base.X, t.Base.Z, t.Base.Y + .05f) is not float top) return;   // (blocks not loaded there yet: again later)
        t.Settled = true;
        float dy = top + .05f - t.Base.Y;
        bool move = Mathf.Abs(dy) >= .1f && Mathf.Abs(dy) <= Mathf.Min(3f, t.Height * .5f);
        if (move) t.Base = t.Base with { Y = top + .05f };
        // the trunk collider follows: on the smooth height it poked out of the blocks as a short post the hero got perched on (or hung over
        // a dip in them) right under the tree's crown (autoplay round 3: "not on the floor" under a tree, 2026-12-06)
        if (t.Col == null || !GodotObject.IsInstanceValid(t.Col) || !t.Col.IsInsideTree()) return;
        var cp = t.Col.GlobalPosition + Vector3.Up * (move ? dy : 0f);
        // and reaches down to the lowest block step under its rim: the cylinder (wider than the trunk) stood on the step at the trunk's
        // centre and hung out over a step or two lower on a hillside, a ceiling a hero fitted under, so a jump there rose 0.00 m
        // (autoplay jump_failed under a tree, rounds 3, 4 and 12)
        bool grow = false;
        if (t.Col.Shape is CylinderShape3D cyl)
        {
            float bot = cp.Y - cyl.Height * .5f, tp = cp.Y + cyl.Height * .5f, low = bot, rr = cyl.Radius * .95f;
            for (int i = 0; i < 8; i++)
            {
                float a = i * Mathf.Tau / 8f;
                if (BlockWorld.StandTop(cp.X + Mathf.Cos(a) * rr, cp.Z + Mathf.Sin(a) * rr, bot) is float st && st < low && st > bot - 4f) low = st;
            }
            if (low < bot - .1f) { grow = true; cyl.SetDeferred(CylinderShape3D.PropertyName.Height, tp - low); cp.Y = (tp + low) * .5f; }
        }
        if (move || grow) t.Col.SetDeferred(Node3D.PropertyName.GlobalPosition, cp);
    }
    /// <summary>Settles the trees round a point (TreeField, twice a second round the hero): their feet and trunk colliders on the drawn blocks.</summary>
    internal static void SettleAround(Vector3 p, float r) { foreach (var _ in Near(p, r)) { } }
    /// <summary>A point inside a tree's crown (the camera: the arm has no collider to stop it in the leaves, CameraRig.KeepHeroInSight).</summary>
    public static bool InCanopy(Vector3 p)
    {
        if (ById.Count == 0) return false;
        foreach (var t in Near(p, 6f))
        {
            float rr = Mathf.Clamp(t.Height * .3f, 1f, 4.5f), up = p.Y - t.Base.Y;
            if (up < t.Height * .35f || up > t.Height * 1.02f) continue;
            if (new Vector2(p.X - t.Base.X, p.Z - t.Base.Z).Length() < rr) return true;
        }
        return false;
    }
    /// <summary>
    /// The tree trunk a ray (camera through the crosshair) meets first within reach of the eye: the tree, the distance along the ray and the
    /// point. The trunk is a cylinder of the trunk radius (+ trees.aimPad) up to trees.aimHeight of the tree's height.
    /// </summary>
    public static (ChopTree t, float dist, Vector3 at)? Aim(Vector3 o, Vector3 dir, Vector3 eye, float reach)
    {
        if (ById.Count == 0) return null;
        (ChopTree, float, Vector3)? best = null; float pad = Cfg("aimPad", .25f), share = Cfg("aimHeight", .55f);
        foreach (var t in Near(eye, reach + 3f))
        {
            float r = t.Radius + pad;
            var oc = new Vector2(o.X - t.Base.X, o.Z - t.Base.Z); var d2 = new Vector2(dir.X, dir.Z); float a = d2.LengthSquared(); if (a < 1e-6f) continue;
            float b = oc.Dot(d2), c = oc.LengthSquared() - r * r, disc = b * b - a * c; if (disc < 0) continue;
            float tt = (-b - Mathf.Sqrt(disc)) / a; if (tt < 0) tt = (-b + Mathf.Sqrt(disc)) / a; if (tt < 0) continue;
            var p = o + dir * tt;
            if (p.Y < t.Base.Y - .3f || p.Y > t.Base.Y + Mathf.Max(2.5f, t.Height * share)) continue;
            if ((p - eye).Dot(dir) < -1f) continue;   // between the camera and the hero
            if ((p - eye).Length() > reach + .3f) continue;
            if (best == null || tt < best.Value.Item2) best = (t, tt, p);
        }
        return best;
    }
    public static float MaxHp(ChopTree t) => Cfg("hpBase", 4f) + Cfg("hpPerMetre", 1.1f) * t.Height;

    // ---------------------------------------------------------------- chopping
    /// <summary>A blow of power at a tree from a point (the hero); at = where it struck. Falls when its health is gone.</summary>
    public static void Hit(ChopTree t, float power, Vector3 from, Vector3 at)
    {
        if (t.Down || !t.Valid) return;
        if (t.Hp < 0) t.Hp = MaxHp(t);
        power *= Mathf.Max(.2f, 1 + StatPipeline.Key("chopP") / 100f);   // the woodcutting chop perk
        t.Hp -= power;
        var away = new Vector3(t.Base.X - from.X, 0, t.Base.Z - from.Z); if (away.LengthSquared() < .01f) away = Vector3.Forward; away = away.Normalized();
        t.ShakeAxis = Vector3.Up.Cross(away).Normalized(); t.ShakeT = Cfg("shakeTime", .35f); _moving.Add(t);
        Sfx.Play("chop_hit", .85f, .95f + (float)_rng.NextDouble() * .2f);
        Fx.Burst(at, new Color(.72f, .52f, .3f), 7, 3f, .45f, .05f, -9f);
        Fx.Burst(t.Base + Vector3.Up * t.Height * .75f, new Color(.35f, .6f, .25f), 5, 1.6f, 1.1f, .08f, -2f);
        if (t.Hp <= 0) Fell(t, away);
        else FloatText.Spawn(Game.Root ?? (Node)Player.Instance!, at + Vector3.Up * .3f, $"{Mathf.CeilToInt(t.Hp)}/{Mathf.CeilToInt(MaxHp(t))}", new Color(.85f, .7f, .45f), .6f);
    }
    /// <summary>Health share left (1 = untouched) for the HUD.</summary>
    public static float HpShare(ChopTree t) => t.Hp < 0 ? 1f : Mathf.Clamp(t.Hp / MaxHp(t), 0, 1);

    static void Fell(ChopTree t, Vector3 away)
    {
        SetDown(t, true);
        Game.D.Chopped ??= new(); Game.D.Chopped[t.Id.ToString()] = Now();
        LifeSkills.Award("woodcutting", Cfg("xpBase", 4f) + Cfg("xpPerMetre", .6f) * t.Height);
        Sfx.Play("wood_hit", 1f, .7f);
        if (Game.Root == null) { Drops(t); return; }
        // the falling tree: the same mesh in the same place, turned over about its foot, away from the blow
        var pivot = new Node3D { Name = "FallingTree" }; Game.Root.AddChild(pivot);
        pivot.GlobalPosition = t.Base;
        var world = t.Node.GlobalTransform * t.Local;
        var mi = new MeshInstance3D { Mesh = t.Mm.Mesh }; pivot.AddChild(mi);
        mi.GlobalTransform = world;
        var axis = Vector3.Up.Cross(away).Normalized(); float fallT = Mathf.Max(.2f, Cfg("fallTime", 1.3f));
        var tw = pivot.CreateTween();
        tw.TweenMethod(Callable.From<float>(k =>
        {
            if (!GodotObject.IsInstanceValid(pivot)) return;
            float ang = Mathf.DegToRad(88f) * k * k;   // eases in: a slow topple, a fast end
            pivot.Basis = new Basis(axis, ang);
        }), 0f, 1f, fallT);
        tw.TweenCallback(Callable.From(() => { if (GodotObject.IsInstanceValid(pivot)) { Fx.Dust(t.Base + away * t.Height * .5f, 2.2f); Sfx.Play("hit", .9f, .55f); } }));
        // a small bounce as it lands
        tw.TweenProperty(pivot, "basis", new Basis(axis, Mathf.DegToRad(80f)), .12f).SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
        tw.TweenProperty(pivot, "basis", new Basis(axis, Mathf.DegToRad(88f)), .16f).SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
        tw.TweenInterval(Mathf.Max(0, Cfg("fallLie", .5f)));
        tw.TweenCallback(Callable.From(() =>
        {
            // it breaks up: wood chips and leaves along the trunk line, the logs pop out to the hero
            for (int i = 1; i <= 4; i++)
            {
                var p = t.Base + away * t.Height * (i / 5f) + Vector3.Up * .4f;
                Fx.Burst(p, new Color(.6f, .42f, .24f), 6, 3f, .5f, .07f, -9f); Fx.Burst(p + Vector3.Up * .3f, new Color(.32f, .58f, .24f), 8, 2.5f, .9f, .09f, -3f);
            }
            Sfx.Play("chop_hit", 1f, .75f); Drops(t, t.Base + away * Mathf.Min(2.5f, t.Height * .3f));
        }));
        tw.TweenProperty(pivot, "scale", Vector3.One * .02f, .35f).SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
        tw.TweenCallback(Callable.From(() => { if (GodotObject.IsInstanceValid(pivot)) pivot.QueueFree(); }));
    }
    static void Drops(ChopTree t, Vector3? at = null)
    {
        var pos = at ?? t.Base; Load();
        if (_cfg.ValueKind != JsonValueKind.Object || !_cfg.TryGetProperty("drops", out var dr) || dr.ValueKind != JsonValueKind.Array) { GatherDb.Give(Blocks.Item("log"), 2, pos); return; }
        foreach (var e in dr.EnumerateArray())
        {
            if (e.TryGetProperty("chance", out var ch) && _rng.NextDouble() > ch.GetSingle()) continue;
            string m = JsonUtil.S(e, "mat"); if (m == "") continue; if (m.StartsWith("blk:")) m = Blocks.Item(m[4..]);
            int lo = 1, hi = 1; if (e.TryGetProperty("n", out var nn) && nn.ValueKind == JsonValueKind.Array && nn.GetArrayLength() >= 2) { lo = nn[0].GetInt32(); hi = Math.Max(lo, nn[1].GetInt32()); }
            int n = lo + _rng.Next(hi - lo + 1) + Mathf.RoundToInt(JsonUtil.F(e, "perMetre") * t.Height);
            if (m == Blocks.Item("log") && _rng.NextDouble() * 100 < StatPipeline.Key("chopExtraChance")) n++;   // the woodcutting perk
            if (n > 0) GatherDb.Give(m, n, pos);
        }
    }
    /// <summary>Hides (down) or shows a tree: its instance, its collider and the stump.</summary>
    static void SetDown(ChopTree t, bool down)
    {
        t.Down = down; t.ShakeT = 0;
        if (t.Valid) t.Mm.SetInstanceTransform(t.Index, down ? new Transform3D(Basis.Identity.Scaled(Vector3.One * .0001f), t.Local.Origin) : t.Local);
        SceneryLod.Hide(t.Mm, t.Index, down);   // its copy in the merged far mesh of its cell (SceneryLod.cs) goes too

        if (t.Col != null && GodotObject.IsInstanceValid(t.Col)) t.Col.SetDeferred(CollisionShape3D.PropertyName.Disabled, down);
        if (down)
        {
            t.GrowT = -1; _moving.Remove(t);
            if ((t.Stump == null || !GodotObject.IsInstanceValid(t.Stump)) && Kit.Get(CfgS("stumpModel", "kk_made/stump")) is { } kp && t.Node.GetParent() is Node3D par)
            {
                var b = kp.Box; float w = Mathf.Max(.01f, Mathf.Max(b.Size.X, b.Size.Z)), s = t.Radius * 2f * Cfg("stumpScale", 1.4f) / w;
                var st = new MeshInstance3D { Name = "Stump", Mesh = kp.Mesh, VisibilityRangeEnd = 120f };
                par.AddChild(st); st.GlobalTransform = new Transform3D(new Basis(Vector3.Up, t.Id % 628 / 100f).Scaled(Vector3.One * s), new Vector3(t.Base.X, t.Base.Y - .15f, t.Base.Z)) * kp.Xf;
                t.Stump = st;
            }
        }
        else
        {
            if (t.Stump != null && GodotObject.IsInstanceValid(t.Stump)) t.Stump.QueueFree(); t.Stump = null; t.Hp = -1;
        }
    }

    // ---------------------------------------------------------------- the field: shaking, growing back, combat swings
    internal static void Animate(float dt)
    {
        foreach (var t in _moving.ToList())
        {
            if (!t.Valid || t.Down) { _moving.Remove(t); continue; }
            if (t.GrowT >= 0)
            {
                t.GrowT += dt; float k = Mathf.Clamp(t.GrowT / Mathf.Max(.1f, Cfg("growTime", 1.5f)), 0, 1); k = 1 - (1 - k) * (1 - k);
                t.Mm.SetInstanceTransform(t.Index, new Transform3D(t.Local.Basis * Basis.Identity.Scaled(Vector3.One * Mathf.Max(.05f, k)), t.Local.Origin));
                if (k >= 1) { t.GrowT = -1; t.Mm.SetInstanceTransform(t.Index, t.Local); _moving.Remove(t); }
                continue;
            }
            if (t.ShakeT > 0)
            {
                t.ShakeT -= dt; float span = Mathf.Max(.05f, Cfg("shakeTime", .35f)), u = Mathf.Clamp(t.ShakeT / span, 0, 1);
                float ang = Mathf.DegToRad(Cfg("shakeDeg", 4f)) * u * Mathf.Sin((1 - u) * 26f);
                // the axis is in world space; the MultiMesh is not turned, so it is the same in its space
                t.Mm.SetInstanceTransform(t.Index, new Transform3D(new Basis(t.ShakeAxis, ang) * t.Local.Basis, t.Local.Origin));
                if (t.ShakeT <= 0) { t.Mm.SetInstanceTransform(t.Index, t.Local); _moving.Remove(t); }
            }
            else _moving.Remove(t);
        }
    }
    internal static void RespawnTick()
    {
        var ch = Game.D?.Chopped; long now = Now(); float back = Cfg("respawn", 600);
        foreach (var t in ById.Values)
        {
            if (!t.Valid) continue;
            bool felled = ch != null && ch.TryGetValue(t.Id.ToString(), out long when) && now - when < back;
            if (t.Down && !felled)
            {
                ch?.Remove(t.Id.ToString()); SetDown(t, false);
                t.GrowT = 0; t.Mm.SetInstanceTransform(t.Index, new Transform3D(t.Local.Basis * Basis.Identity.Scaled(Vector3.One * .05f), t.Local.Origin)); _moving.Add(t);
            }
            else if (!t.Down && felled) SetDown(t, true);   // another hero's save loaded into this world
        }
    }

    // a melee swing in combat: like the breakable props (Breakables.SwingTick), each swing strikes each tree in front of the hero once
    static bool _wasAtk, _ranged; static string _clip = ""; static float _swingT; static readonly HashSet<ChopTree> _swingHit = new();
    internal static void SwingTick(float dt)
    {
        var p = Player.Instance; if (p == null || !GodotObject.IsInstanceValid(p) || p.Dead || ById.Count == 0) { _wasAtk = false; return; }
        bool atk = p.Attacking; string clip = p.AvClip;
        if (atk && (!_wasAtk || clip != _clip)) { _swingT = 0; _swingHit.Clear(); _ranged = Weapons.Get(Game.D.WType()).Ranged; }
        _wasAtk = atk; _clip = clip;
        if (!atk || _ranged) return;
        _swingT += dt; float delay = Breakables.Delay; if (_swingT < delay || _swingT > delay + Breakables.Window) return;
        var hp = p.GlobalPosition; var f = p.Facing(); float reach = Cfg("reach", 2.4f), cone = Cfg("cone", .35f);
        foreach (var t in Near(hp, reach + 3f).ToList())
        {
            if (_swingHit.Contains(t)) continue;
            var d = t.Base - hp; float dy = hp.Y - t.Base.Y; d.Y = 0; float dist = d.Length() - t.Radius;
            if (dist > reach || dy < -1.6f || dy > Mathf.Max(1.5f, t.Height * .5f)) continue;
            if (d.Length() > .3f && d.Normalized().Dot(f) < cone) continue;
            _swingHit.Add(t);
            var at = new Vector3(t.Base.X, hp.Y + 1.1f, t.Base.Z) - d.Normalized() * t.Radius;
            Hit(t, ToolDb.ChopPower(ToolDb.Weapon(Game.D.WType(), Game.D.Weapon)) * Cfg("combatMul", 1f), hp, at);
        }
    }

    /// <summary>Dev: "trees" (counts) / "trees near" / "trees regrow".</summary>
    public static string Dev(string[] a)
    {
        var p = Player.Instance;
        if (a.Length > 0 && a[0] == "regrow") { Game.D.Chopped?.Clear(); RespawnTick(); return "every felled tree grows back"; }
        if (a.Length > 0 && a[0] == "near" && p != null)
            return string.Join("\n", Near(p.GlobalPosition, 20f).OrderBy(t => t.Base.DistanceTo(p.GlobalPosition)).Take(10).Select(t => $"{t.Id,11} {t.Base.DistanceTo(p.GlobalPosition),5:0.0} m  h {t.Height:0.0} r {t.Radius:0.00} hp {(t.Hp < 0 ? MaxHp(t) : t.Hp):0.0}/{MaxHp(t):0.0}{(t.Col == null ? " (no collider)" : "")}"));
        return $"trees: {ById.Count} choppable, {ById.Values.Count(t => t.Down)} felled, {ById.Values.Count(t => t.Col != null)} with colliders";
    }
}

/// <summary>Runs the trees: shaking and growing back every frame, respawns every few seconds, combat swings every physics frame. Under World.</summary>
public partial class TreeField : Node
{
    double _rt, _st;
    public override void _Process(double delta)
    {
        if (GetTree().Paused) return;
        TreeChop.Animate((float)delta);
        SceneryLod.Flush();   // far meshes of cells whose trees were felled or grew back
        _rt -= delta; if (_rt <= 0) { _rt = 3; TreeChop.RespawnTick(); }
        _st -= delta; if (_st <= 0 && Player.Instance is { } pl && IsInstanceValid(pl)) { _st = .5; TreeChop.SettleAround(pl.GlobalPosition, 40f); }   // trunks and their colliders onto the drawn blocks
    }
    public override void _PhysicsProcess(double delta) { if (!GetTree().Paused) TreeChop.SwingTick((float)delta); }
}
