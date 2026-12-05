using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// World Lab asset gallery (docs/DEVMENU.md "Asset gallery"): /lab gallery builds a flat, gridded platform high above the island and lays out
/// every asset of the game on it in labelled rows (data key on each label), sorted by size: heroes by class, villagers by role, humanoid
/// foes, monsters and animals at game size, held weapons and shields, every block type, every env.json model and the KayKit folders
/// (kk_made, kk_forest, kk_dungeon, kk_resource, creatures_kk), gather nodes, breakables and chests, material drops. Each row starts
/// with the hero's own figure for scale; the floor has a 0.5 m block grid (bold every 5 m). Built a few pieces per frame; nothing has
/// physics but the floor (pick &amp; edit finds the pieces by their bounds). Every piece is pickable with /lab pick and edits change the
/// data entry, so the gallery copy and the world change together. /lab back returns the hero; the save is never written meanwhile.
/// </summary>
public partial class AssetGallery : Node3D
{
    static AssetGallery? _i;
    public static bool IsOpen => _i != null && IsInstanceValid(_i);
    public static readonly Vector3 Origin = new(0, 520, 0);
    const float RowMax = 160f, FloorW = 240f, FloorD = 1400f;
    static Vector3 _ret; static float _retYaw; static bool _hasRet, _noSaveWas;

    /// <summary>One laid-out piece: a holder at its spot, the asset under it (made again by Make), its label.</summary>
    sealed class Piece { public Node3D Holder = null!; public Node3D? Asset; public Func<Node3D, Node3D?> Make = null!; public string Label = "", Tag = ""; }
    sealed class Cat { public string Name = ""; public List<(string label, string tag, Func<Node3D, Node3D?> make)> Items = new(); }
    readonly Queue<Cat> _todo = new();
    Cat? _cur; int _curIdx; readonly List<Piece> _curPieces = new();
    readonly List<Piece> _pieces = new();
    static readonly Vector3 Staging = new(0, -300, 0);
    float _rowZ = 4f; int _built, _total;
    Label3D? _progress;

    // ---------------------------------------------------------------- open / back
    public static string Open()
    {
        if (Net.IsClient) return "the gallery only works in your own world";
        if (Player.Instance is not { } p || !IsInstanceValid(p)) return "no hero";
        if (Dungeon.Active) return "leave the dungeon first";
        LabKeys.Armed = true;
        Callable.From(() =>
        {
            if (Player.Instance is not { } pl || Engine.GetMainLoop() is not SceneTree st) return;
            if (!_hasRet) { _ret = pl.GlobalPosition; _retYaw = pl.Rig?.Yaw ?? 0f; _hasRet = true; _noSaveWas = Game.NoSave; }
            Game.NoSave = true;   // the hero standing in the sky is never written to the save
            if (!IsOpen) { var g = new AssetGallery { Name = "AssetGallery" }; ((Node?)Game.Root ?? st.Root).AddChild(g); }
            pl.Teleport(Origin + new Vector3(-RowMax / 2f - 6f, .3f, -6f), Mathf.Pi * .75f);
        }).CallDeferred();
        return "asset gallery: building every asset on a platform in the sky (a few per frame). /lab pick (F2) to click and edit any of them, /lab back to return.";
    }
    public static string Back()
    {
        if (!_hasRet) return IsOpen ? "already home" : "not in the gallery (/lab gallery)";
        Callable.From(() =>
        {
            if (Player.Instance is { } pl && IsInstanceValid(pl)) pl.Teleport(_ret + Vector3.Up * .3f, _retYaw);
            Game.NoSave = _noSaveWas; _hasRet = false;
            if (IsOpen) { _i!.QueueFree(); _i = null; }
        }).CallDeferred();
        return "back where you were";
    }
    public override void _ExitTree() { if (_i == this) _i = null; }

    // ---------------------------------------------------------------- hooks for the inspector's live edits
    /// <summary>The gallery's assets of a type (for live edits that walk their own kind).</summary>
    public static IEnumerable<T> Pieces<T>() where T : Node
    {
        if (!IsOpen) yield break;
        foreach (var p in _i!._pieces.ToList()) if (p.Asset is T t && IsInstanceValid(t)) yield return t;
    }
    public static void RebuildCharacters() { if (IsOpen) _i!.Remake(p => p.Asset is Avatar || (p.Asset is Enemy e && IsFoeAvatar(e.Type))); }
    public static void RemakeEnemies(string type) { if (IsOpen) _i!.Remake(p => p.Asset is Enemy e && e.Type == type); }
    public static void RemakeCreatures(string proc) { if (IsOpen) _i!.Remake(p => p.Asset is Enemy e && e.Def.Proc == proc || p.Tag == "creature:" + proc); }
    /// <summary>Pieces tagged with this prefix grow by ratio (their bottom stays on the floor).</summary>
    public static void ScaleTagged(string prefix, float r)
    {
        if (!IsOpen || r <= 0) return;
        foreach (var p in _i!._pieces) if (p.Tag.StartsWith(prefix) && p.Asset != null && IsInstanceValid(p.Asset)) { p.Asset.Scale *= r; p.Asset.Position *= r; }
    }
    void Remake(Func<Piece, bool> which)
    {
        foreach (var p in _pieces)
        {
            if (p.Asset == null || !IsInstanceValid(p.Asset) || !which(p)) continue;
            var old = p.Asset; p.Asset = null; p.Holder.RemoveChild(old); old.QueueFree();
            try { if (Place(p, p.Make(p.Holder))) Sit(p); } catch (Exception e) { GD.PushError("[GALLERY] remake " + p.Label + ": " + e.Message); }
        }
    }

    // ---------------------------------------------------------------- build
    public override void _Ready()
    {
        _i = this; Position = Origin;
        // the floor: one collider, a 0.5 m block grid (bold every 5 m)
        var floor = new StaticBody3D { Name = "Floor", CollisionLayer = 1, CollisionMask = 0, Position = new Vector3(0, -.5f, FloorD / 2f - 20f) };
        floor.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(FloorW, 1f, FloorD) } });
        AddChild(floor);
        var grid = new ShaderMaterial { Shader = new Shader { Code = GridShader } };
        var plane = new MeshInstance3D { Name = "Grid", Mesh = new PlaneMesh { Size = new Vector2(FloorW, FloorD) }, MaterialOverride = grid, Position = new Vector3(0, .002f, FloorD / 2f - 20f), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        plane.SetMeta("labSkip", true); AddChild(plane);
        var sign = new Label3D { Text = "ASSET GALLERY\n/lab pick (F2): click anything to edit it   /lab back: home", FontSize = 96, PixelSize = .012f, OutlineSize = 14, Position = new Vector3(-RowMax / 2f, 5f, -4f), Modulate = new Color(1f, .9f, .6f), HorizontalAlignment = HorizontalAlignment.Left };
        AddChild(sign);
        _progress = new Label3D { Text = "", FontSize = 64, PixelSize = .01f, OutlineSize = 10, Position = new Vector3(-RowMax / 2f, 3.2f, -4f), HorizontalAlignment = HorizontalAlignment.Left };
        AddChild(_progress);
        try { Plan(); } catch (Exception e) { GD.PushError("[GALLERY] plan: " + e); }
        _total = _todo.Sum(c => c.Items.Count);
    }

    public override void _Process(double delta)
    {
        if (_todo.Count == 0 && _cur == null) return;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 7)
        {
            if (_cur == null)
            {
                if (_todo.Count == 0) { if (_progress != null) _progress.Text = $"{_built} assets laid out"; return; }
                _cur = _todo.Dequeue(); _curIdx = 0; _curPieces.Clear();
            }
            if (_curIdx < _cur.Items.Count)
            {
                var (label, tag, make) = _cur.Items[_curIdx++]; _built++;
                var p = new Piece { Label = label, Tag = tag, Make = make, Holder = new Node3D { Name = "P" + _pieces.Count } };
                AddChild(p.Holder); p.Holder.Position = Staging;   // made under the platform, moved to its spot once its row is known (never re-parented)
                try { if (Place(p, make(p.Holder))) _curPieces.Add(p); else { RemoveChild(p.Holder); p.Holder.QueueFree(); } }
                catch (Exception e) { GD.PushWarning("[GALLERY] " + label + ": " + e.Message); RemoveChild(p.Holder); p.Holder.QueueFree(); }
                if (tag.StartsWith("heavy")) break;   // characters and monsters: one per frame
                continue;
            }
            LayOut(_cur.Name, _curPieces); _cur = null;
        }
        if (_progress != null) _progress.Text = $"building {_built} / {_total} ...";
    }

    /// <summary>Puts a made asset under its holder (false: nothing made).</summary>
    static bool Place(Piece p, Node3D? asset)
    {
        if (asset == null) return false;
        p.Asset = asset; if (asset is not Avatar) asset.Name = "Asset";   // (avatars keep "Avatar": live edits find them by name)
        if (p.Tag != "" && !p.Tag.StartsWith("heavy")) asset.SetMeta("lab", p.Tag);
        if (asset.GetParent() == null) p.Holder.AddChild(asset);
        if (asset is Gatherable) Quiet(asset);
        foreach (var n in asset.FindChildren("*", "GeometryInstance3D", true, false))
            if (n is GeometryInstance3D gi && gi is not Label3D && gi.VisibilityRangeEnd <= 0) gi.VisibilityRangeEnd = 140f;
        return true;
    }
    /// <summary>The asset's local bounds (relative to its holder) and its offset so its bottom sits on the floor, centred on the spot.</summary>
    static void Sit(Piece p)
    {
        if (p.Asset == null) return;
        var b = Local(p);
        p.Asset.Position += new Vector3(-(b.Position.X + b.Size.X / 2f), -b.Position.Y, -(b.Position.Z + b.Size.Z / 2f));
    }
    static Aabb Local(Piece p)
    {
        var gb = LabPick.BoundsOf(p.Asset!) ?? new Aabb(p.Holder.GlobalPosition, Vector3.One * .4f);
        return new Aabb(gb.Position - p.Holder.GlobalPosition, gb.Size);
    }

    /// <summary>A finished category: sorted by height, laid along rows of RowMax metres, each row starting with the hero for scale.</summary>
    void LayOut(string title, List<Piece> items)
    {
        if (items.Count == 0) return;
        foreach (var p in items) Sit(p);
        var sized = items.Select(p => (p, b: Local(p))).OrderBy(x => x.b.Size.Y).ThenBy(x => x.p.Label).ToList();
        float x0 = -RowMax / 2f, x = x0 + 2.5f, depth = 0;
        var head = new Label3D { Text = title + "  (" + items.Count + ")", FontSize = 80, PixelSize = .01f, OutlineSize = 12, Modulate = new Color(.6f, .9f, 1f), Position = new Vector3(x0 - 1f, 3.4f, _rowZ), HorizontalAlignment = HorizontalAlignment.Left, Billboard = BaseMaterial3D.BillboardModeEnum.FixedY };
        AddChild(head);
        Reference(new Vector3(x0, 0, _rowZ));
        foreach (var (p, b) in sized)
        {
            float w = Mathf.Max(.35f, b.Size.X), d = Mathf.Max(.35f, b.Size.Z), gap = Mathf.Clamp(w * .25f, .6f, 3f);
            if (x + w > RowMax / 2f && x > x0 + 3f) { _rowZ += depth + 4f; x = x0 + 2.5f; depth = 0; Reference(new Vector3(x0, 0, _rowZ)); }
            p.Holder.Position = new Vector3(x + w / 2f, 0, _rowZ + d / 2f);
            p.Holder.AddChild(new Label3D
            {
                Text = p.Label, FontSize = 30, PixelSize = .0045f, OutlineSize = 8, Position = new Vector3(0, b.Size.Y + .25f, 0), Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                Modulate = new Color(1f, .95f, .8f), VisibilityRangeEnd = 45f, VisibilityRangeEndMargin = 5f, VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self,
            });
            _pieces.Add(p);
            x += w + gap; depth = Mathf.Max(depth, d);
        }
        _rowZ += depth + 9f;
    }

    /// <summary>The hero's own figure (class model, idle) at the start of a row, for scale.</summary>
    void Reference(Vector3 at)
    {
        try
        {
            var h = new Node3D { Name = "Ref", Position = at }; AddChild(h);
            var av = new Avatar { Name = "Avatar" }; h.AddChild(av);
            var ap = Player.Instance?.Av?.Look?.Copy() ?? new Appearance();
            av.Build(ap, Game.D.Name ?? "hero"); TryDress(av);
            av.SetMeta("lab", "avatar:class:" + ap.Class);
            h.AddChild(new Label3D { Text = "you (" + Player.HeroHeight.ToString("0.00") + " m)", FontSize = 28, PixelSize = .0045f, OutlineSize = 8, Position = new Vector3(0, 2.15f, 0), Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, Modulate = new Color(.7f, 1f, .75f), VisibilityRangeEnd = 45f });
        }
        catch (Exception e) { GD.PushWarning("[GALLERY] reference figure: " + e.Message); }
    }
    static void TryDress(Avatar av) { try { av.Dress(_ => null, "none", Colors.White); } catch { } }

    // ---------------------------------------------------------------- what goes in
    void Plan()
    {
        var shown = new HashSet<string>();
        Cat C(string name) { var c = new Cat { Name = name }; _todo.Enqueue(c); return c; }

        // characters: every class's model, every villager role, every humanoid foe
        var heroes = C("Heroes by class (avatar.json kaykit.byClass)");
        foreach (var cls in Keys("avatar.json", "kaykit.byClass")) if (cls != "default") { string c = cls; heroes.Items.Add((c, "heavy", h => MakeAvatar(h, "", new Appearance { Class = c }, "avatar:class:" + c))); }
        var roles = C("Villagers by role (avatar.json kaykit.npcs)");
        foreach (var role in Keys("avatar.json", "kaykit.npcs")) { string r = role; roles.Items.Add((r, "heavy", h => MakeAvatar(h, "npc:" + r, new Appearance(), "avatar:role:" + r))); }
        var types = EnemyDb.Types.ToList();
        var foes = C("Humanoid foes (avatar.json enemies / kaykit.enemies)");
        var beasts = C("Monsters and animals (enemies.json, at game size)");
        var procUsed = new HashSet<string>();
        foreach (var t in types)
        {
            string ty = t; var d = EnemyDb.Get(ty); if (d.Proc != "") procUsed.Add(d.Proc);
            (IsFoeAvatar(ty) && d.Model == "" ? foes : beasts).Items.Add((ty, "heavy", _ => MakeEnemy(ty)));
        }
        foreach (var cr in Keys("creatures.json", "creatures")) if (!procUsed.Contains(cr)) { string id = cr; beasts.Items.Add((id + " (body only)", "creature:" + id, _ => CreatureModel.Make(id, 0f, null, false))); }

        // weapons and shields
        var weapons = C("Held weapons (weapons.json kaykit.weapons, at held size)");
        float ws = (float)JsonNum("avatar.json", "kaykit.weaponScale", 1);
        foreach (var (kit, kk) in KayKitWeapons.Mapped().OrderBy(w => w.kit))
        {
            string k = kit; shown.Add(kk.Contains('/') ? kk : "kk_adv/" + kk);
            weapons.Items.Add((k + "  (" + kk + ")", "", _ => { var n = KayKitWeapons.Make(k); if (n != null) n.Scale = Vector3.One * ws; return n; }));
        }
        float shSize = (float)JsonNum("avatar.json", "shieldSize", .62);
        foreach (var path in KayKitWeapons.ShieldModels())
        {
            string pa = path; shown.Add(pa.Replace("res://assets/models/env/", "").Replace(".gltf", ""));
            weapons.Items.Add((pa.Replace("res://assets/models/env/", "").Replace(".gltf", "") + " (shield)", "shield:" + pa, _ => MakeShield(pa, shSize)));
        }

        // blocks
        var blocks = C("Blocks (blocks.json blocks)");
        Blocks.Load();
        foreach (var d in Blocks.Defs) if (d.Id != 0 && !d.IsFluid) { var bd = d; blocks.Items.Add((bd.Key, "block:" + bd.Key, _ => MakeBlock(bd))); }

        // gather nodes, breakables and chests, drops
        var gather = C("Gather nodes (gather.json nodes)");
        GatherDb.Load();
        foreach (var nd in GatherDb.Nodes) { var d = nd; gather.Items.Add((d.Id, "", _ => MakeGather(d))); }
        var breaks = C("Breakables, chests, graves (breakables.json types)");
        Breakables.Load();
        foreach (var (key, bd) in Breakables.Defs) if (bd.Model != "") { var d = bd; string k = key; breaks.Items.Add((k, "break:" + k, _ => MakeBreak(d))); }
        var drops = C("Material drops (gather.json materials kk / dropModels)");
        foreach (var (mat, model) in DropModels()) { string m = model; if (shown.Add(m)) drops.Items.Add((mat + "  (" + m + ")", "", _ => MakeKit(m))); }

        // every model env.json names, then the KayKit folders
        var env = C("Props, houses, trees, rocks, flowers (env.json)");
        foreach (var m in EnvModels()) if (shown.Add(m)) { string mm = m; env.Items.Add((mm, "", _ => MakeKit(mm))); }
        foreach (var folder in new[] { "kk_made", "kk_forest", "kk_dungeon", "kk_resource", "creatures_kk" })
        {
            var cat = C("KayKit folder " + folder);
            foreach (var m in FolderModels(folder)) if (shown.Add(m)) { string mm = m; cat.Items.Add((mm, "", _ => MakeKit(mm))); }
        }
    }

    static bool IsFoeAvatar(string type) { try { return Avatar.Available && Avatar.Foe(type) != null; } catch { return false; } }

    // ---------------------------------------------------------------- makers
    static Node3D? MakeAvatar(Node3D holder, string role, Appearance ap, string tag)
    {
        var av = new Avatar { Name = "Avatar", KayRole = role };
        holder.AddChild(av);   // Build needs the tree
        av.Build(ap, tag); TryDress(av);
        av.SetMeta("lab", tag);
        return av;
    }
    static Node3D? MakeEnemy(string type)
    {
        var e = Enemy.MakeBody(type);
        return e;
    }
    static Node3D? MakeShield(string path, float size)
    {
        if (!ResourceLoader.Exists(path) || GD.Load<PackedScene>(path)?.Instantiate() is not Node3D inst) return null;
        var root = new Node3D(); root.AddChild(inst);
        Aabb? box = null;
        foreach (var n in inst.FindChildren("*", "MeshInstance3D", true, false))
            if (n is MeshInstance3D mi && mi.Mesh != null) { var xf = Transform3D.Identity; for (Node? c = mi; c != null && c != root; c = c.GetParent()) if (c is Node3D n3) xf = n3.Transform * xf; var b = xf * mi.GetAabb(); box = box is { } q ? q.Merge(b) : b; }
        if (box is { } bb) { float big = Mathf.Max(bb.Size.X, Mathf.Max(bb.Size.Y, bb.Size.Z)); if (big > .001f) inst.Scale = Vector3.One * (size / big); }
        return root;
    }
    static Node3D? MakeBlock(BlockDef d)
    {
        float s = Blocks.Size; var root = new Node3D();
        Material? side = null, top = null;
        try { side = Blocks.Material(d, Blocks.Face.Side); top = Blocks.Material(d, Blocks.Face.Top); } catch { }
        side ??= new StandardMaterial3D { AlbedoColor = Blocks.Tint(d) };
        float h = d.Shape is "slab" ? s * .5f : d.Shape is "post" or "torch" ? s * .7f : s;
        float w = d.Shape is "post" or "torch" or "fence" ? s * .25f : s;
        root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(w, h, w) }, MaterialOverride = side, Position = new Vector3(0, h / 2f, 0) });
        if (d.Shape == "stairs") root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(s, s * .5f, s * .5f) }, MaterialOverride = side, Position = new Vector3(0, s * .75f, s * .25f) });
        if (top != null && top != side && d.Shape == "") root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(s * 1.002f, .004f, s * 1.002f) }, MaterialOverride = top, Position = new Vector3(0, s + .002f, 0) });
        return root;
    }
    static Node3D? MakeGather(NodeDef d)
    {
        var g = new Gatherable { Def = d, Name = "Asset" };
        return g;
    }
    static Node3D? MakeBreak(BreakDef d)
    {
        if (Kit.Get(d.Model) is not { } kp || kp.Box.Size.Y < .001f) return null;
        float s = d.Height / kp.Box.Size.Y; var c = kp.Box.GetCenter();
        var root = new Node3D();
        root.AddChild(new MeshInstance3D { Mesh = kp.Mesh, Transform = new Transform3D(Basis.Identity.Scaled(Vector3.One * s), new Vector3(-c.X * s, -kp.Box.Position.Y * s, -c.Z * s)) * kp.Xf });
        return root;
    }
    static Node3D? MakeKit(string name)
    {
        var root = new Node3D();
        return Kit.Add(root, name, Vector3.Zero) == null ? null : root;
    }

    /// <summary>Gallery gatherables are only to look at: never collected, never counted.</summary>
    static void Quiet(Node n) { foreach (var g in new[] { "interact", "gather" }) if (n.IsInGroup(g)) n.RemoveFromGroup(g); }

    // ---------------------------------------------------------------- data lists
    static JsonElement Doc(string file) { using var d = JsonUtil.Load("res://data/" + file); return d.RootElement.Clone(); }
    static List<string> Keys(string file, string path)
    {
        var e = Doc(file);
        foreach (var p in path.Split('.')) { if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return new(); }
        return e.ValueKind == JsonValueKind.Object ? e.EnumerateObject().Select(x => x.Name).Where(k => !k.StartsWith("_")).ToList() : new();
    }
    static double JsonNum(string file, string path, double d)
    {
        var e = Doc(file);
        foreach (var p in path.Split('.')) { if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return d; }
        return e.ValueKind == JsonValueKind.Number ? e.GetDouble() : d;
    }
    /// <summary>Every model name env.json mentions (strings with a folder, that load), skipping the old _gothic / _stylized lists.</summary>
    static List<string> EnvModels()
    {
        var r = new List<string>(); var seen = new HashSet<string>();
        void Walk(JsonElement e, string key)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object: foreach (var p in e.EnumerateObject()) if (!p.Name.StartsWith("_") && p.Name != "materials" && p.Name != "remap" && p.Name != "folderScale" && p.Name != "modelScale") Walk(p.Value, p.Name); break;
                case JsonValueKind.Array: foreach (var x in e.EnumerateArray()) Walk(x, key); break;
                case JsonValueKind.String:
                    var s = e.GetString() ?? "";
                    if (s.Contains('/') && !s.Contains(' ') && !s.StartsWith("res://") && seen.Add(s)) r.Add(s);   // loaded when its turn comes (MakeKit)
                    break;
            }
        }
        Walk(Doc("env.json"), "");
        return r;
    }
    static List<string> FolderModels(string folder)
    {
        var r = new List<string>();
        foreach (var f in DirAccess.GetFilesAt("res://assets/models/env/" + folder))
        {
            string n = f.Replace(".remap", "").Replace(".import", "");
            if (!n.EndsWith(".gltf")) continue;
            string m = folder + "/" + n[..^5];
            if (!r.Contains(m)) r.Add(m);
        }
        r.Sort(StringComparer.OrdinalIgnoreCase);
        return r;
    }
    static List<(string mat, string model)> DropModels()
    {
        var r = new List<(string, string)>(); var e = Doc("gather.json");
        if (e.TryGetProperty("materials", out var ms) && ms.ValueKind == JsonValueKind.Object)
            foreach (var p in ms.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Object && JsonUtil.S(p.Value, "kk") is { Length: > 0 } kk) r.Add((p.Name, kk));
        if (e.TryGetProperty("dropModels", out var dm) && dm.ValueKind == JsonValueKind.Object)
            foreach (var p in dm.EnumerateObject()) if (!p.Name.StartsWith("_") && p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } m) r.Add((p.Name, m));
        return r;
    }

    const string GridShader = @"shader_type spatial;
render_mode cull_disabled;
varying vec3 wp;
void vertex() { wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz; }
float line(vec2 p, float cell, float w) {
  vec2 g = p / cell; vec2 f = abs(fract(g - 0.5) - 0.5) / max(fwidth(g), vec2(1e-4));
  return 1.0 - clamp(min(f.x, f.y) / w, 0.0, 1.0);
}
void fragment() {
  float fine = line(wp.xz, 0.5, 1.0), bold = line(wp.xz, 5.0, 1.6);
  vec3 base = vec3(0.36, 0.37, 0.4);
  ALBEDO = mix(mix(base, vec3(0.22, 0.23, 0.26), fine * 0.7), vec3(0.85, 0.7, 0.35), bold * 0.8);
  ROUGHNESS = 0.92;
}";
}
