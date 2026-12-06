using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Dungeon props you can use (2026-12-06; data/dungeon_props.json). The KayKit room deco and clutter (barrels, crates, kegs, trunks, coins)
/// keep their MultiMesh look; DungeonKit remembers each one's instance and Flush makes a <see cref="DungeonProp"/> at it, which hides the
/// instance when smashed or taken. The old clutter (bones, coffins, mushrooms, crystals, rubble) gets one too (Dungeon.Dress). Each floor
/// also gets a few furnishings with their own mesh (bookshelves with lore and skill runes, cauldrons of potions, weapon racks), and on a
/// floor with a secret room a lever by the sealed doorway that opens it (the seal's blocks, DungeonShape.SealCells). All local to this
/// floor (made anew each visit), in group "interact" (E); InteractFocus rings the ones without their own mesh.
/// </summary>
public partial class DungeonProp : StaticBody3D, IInteractable
{
    sealed class Def
    {
        public string Prompt = "Use", Done = ""; public int Uses = 1; public bool Hide, Lore, Weapon;
        public int GoldLo, GoldHi; public float GoldChance, Item, Pot, Heal, Surprise, Rune;
        public readonly List<(string id, int lo, int hi, float p)> Mats = new(); public string[] Potions = Array.Empty<string>();
    }
    static readonly Dictionary<string, Def> _defs = new();
    static readonly List<(string prefix, string kind)> _models = new();
    static readonly List<string> _lore = new();
    static readonly List<(string kind, string model)> _furnish = new();
    static float _furnishChance = .55f; static bool _lever = true, _loaded;

    public string Kind = ""; int _uses; MultiMesh? _mm; int _mmIdx = -1; Node3D? _handle;
    Def D => _defs.TryGetValue(Kind, out var d) ? d : _none; static readonly Def _none = new();
    public string Prompt => D.Prompt;
    public bool CanInteract => _uses < Math.Max(1, D.Uses);

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        if (!Godot.FileAccess.FileExists("res://data/dungeon_props.json")) return;
        using var doc = JsonUtil.Load("res://data/dungeon_props.json"); var r = doc.RootElement;
        if (r.TryGetProperty("models", out var ms) && ms.ValueKind == JsonValueKind.Object) foreach (var p in ms.EnumerateObject()) _models.Add((p.Name, p.Value.GetString() ?? ""));
        if (r.TryGetProperty("lore", out var lo) && lo.ValueKind == JsonValueKind.Array) foreach (var x in lo.EnumerateArray()) _lore.Add(x.GetString() ?? "");
        if (r.TryGetProperty("lever", out var lv)) _lever = lv.ValueKind != JsonValueKind.False;
        if (r.TryGetProperty("furnish", out var fu) && fu.ValueKind == JsonValueKind.Object)
        {
            _furnishChance = JsonUtil.F(fu, "chance", _furnishChance);
            if (fu.TryGetProperty("pieces", out var ps) && ps.ValueKind == JsonValueKind.Array) foreach (var e in ps.EnumerateArray()) if (e.ValueKind == JsonValueKind.Array && e.GetArrayLength() >= 2) _furnish.Add((e[0].GetString() ?? "", e[1].GetString() ?? ""));
        }
        if (r.TryGetProperty("kinds", out var ks) && ks.ValueKind == JsonValueKind.Object)
            foreach (var p in ks.EnumerateObject())
            {
                var e = p.Value; if (e.ValueKind != JsonValueKind.Object) continue;
                var d = new Def
                {
                    Prompt = JsonUtil.S(e, "prompt", "Use"), Done = JsonUtil.S(e, "done", ""), Uses = Math.Max(1, (int)JsonUtil.F(e, "uses", 1)),
                    Hide = B(e, "hide"), Lore = B(e, "lore"), Weapon = B(e, "weapon"), GoldChance = JsonUtil.F(e, "goldChance", 0), Item = JsonUtil.F(e, "item", 0), Pot = JsonUtil.F(e, "pot", 0),
                    Heal = JsonUtil.F(e, "heal", 0), Surprise = JsonUtil.F(e, "surprise", 0), Rune = JsonUtil.F(e, "rune", 0),
                };
                if (e.TryGetProperty("gold", out var g) && g.ValueKind == JsonValueKind.Array && g.GetArrayLength() >= 2) { d.GoldLo = g[0].GetInt32(); d.GoldHi = Math.Max(d.GoldLo, g[1].GetInt32()); }
                if (e.TryGetProperty("mats", out var m) && m.ValueKind == JsonValueKind.Array)
                    foreach (var x in m.EnumerateArray()) if (x.ValueKind == JsonValueKind.Array && x.GetArrayLength() >= 4) d.Mats.Add((x[0].GetString() ?? "", x[1].GetInt32(), x[2].GetInt32(), x[3].GetSingle()));
                if (e.TryGetProperty("potions", out var po) && po.ValueKind == JsonValueKind.Array) { var l = new List<string>(); foreach (var x in po.EnumerateArray()) l.Add(x.GetString() ?? ""); d.Potions = l.ToArray(); }
                _defs[p.Name] = d;
            }
        static bool B(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
    }

    /// <summary>The usable kind of a KayKit model ("kk_dungeon/barrel_small" -> "barrel"), or null.</summary>
    public static string? KindOfModel(string model)
    {
        Load(); if (Net.Dedicated) return null;
        int s = model.LastIndexOf('/'); string n = s >= 0 ? model[(s + 1)..] : model;
        foreach (var (prefix, kind) in _models) if (n.StartsWith(prefix, StringComparison.Ordinal) && _defs.ContainsKey(kind)) return kind;
        return null;
    }

    /// <summary>DungeonKit.Flush: a usable prop over a MultiMesh instance (hidden again when smashed or taken).</summary>
    public static void FromKit(Node3D root, string kind, Vector3 pos, float yaw, MultiMesh mm, int idx)
    {
        var p = new DungeonProp { Kind = kind, _mm = mm, _mmIdx = idx, Position = pos + Vector3.Up * .5f, Rotation = new Vector3(0, yaw, 0), CollisionLayer = 0, CollisionMask = 0 };
        root.AddChild(p);
    }
    /// <summary>Dungeon.Dress: the old floor clutter, made usable (its look stays as drawn).</summary>
    public static void Clutter(Node3D root, string clutter, Vector3 pos, float yaw)
    {
        Load(); if (Net.Dedicated) return;
        string kind = clutter switch { "bones" => "remains", "mushroom" => "mushrooms", _ => clutter };
        if (!_defs.ContainsKey(kind)) return;
        root.AddChild(new DungeonProp { Kind = kind, Position = pos + Vector3.Up * .4f, Rotation = new Vector3(0, yaw, 0), CollisionLayer = 0, CollisionMask = 0 });
    }
    /// <summary>A furnishing with its own mesh and a solid box (bookshelf, cauldron, weapon rack).</summary>
    internal static bool Furnishing(Node3D root, string kind, string model, Vector3 pos, float yaw)
    {
        if (!_defs.ContainsKey(kind) || Kit.Get(model) is not { } kp) return false;
        var p = new DungeonProp { Kind = kind, Position = pos, Rotation = new Vector3(0, yaw, 0), CollisionLayer = 1 };
        root.AddChild(p);
        p.AddChild(new MeshInstance3D { Mesh = kp.Mesh, Transform = kp.Xf });
        var bx = kp.Box; p.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(Mathf.Max(.3f, bx.Size.X), Mathf.Max(.3f, bx.Size.Y), Mathf.Max(.3f, bx.Size.Z)) }, Position = bx.GetCenter() });
        return true;
    }
    internal static void LoadData() => Load();
    internal static float FurnishChance => _furnishChance;
    internal static IReadOnlyList<(string kind, string model)> FurnishPieces => _furnish;
    internal static bool LeverOn => _lever;

    public override void _Ready() { AddToGroup("interact"); }

    public void Interact()
    {
        if (!CanInteract) return;
        if (Kind == "lever") { PullLever(); return; }
        var d = D; _uses++;
        var at = GlobalPosition; int lvl = Dungeon.PropLevel;
        bool gotSomething = false;
        if (d.Hide)
        {
            if (_mm != null && _mmIdx >= 0 && _mmIdx < _mm.InstanceCount) _mm.SetInstanceTransform(_mmIdx, new Transform3D(Basis.FromScale(Vector3.One * .0001f), _mm.GetInstanceTransform(_mmIdx).Origin));
            Sfx.Play("wood_hit", .9f, .9f + GD.Randf() * .2f); Fx.Burst(at, new Color(.45f, .32f, .2f), 12, 3f, .45f, .07f, -9f); Fx.Dust(at, .6f);
        }
        else Sfx.Play(Kind is "trunk" or "coffin" ? "chest_open" : "click");
        if (d.Surprise > 0 && GD.Randf() < d.Surprise && Dungeon.Root is { } root)
        {   // something was still in there
            var e = new Enemy { Type = "skeleton", Level = lvl, FromDungeon = true, NoLeash = true, AnyRealm = true, RespawnTime = 0 };
            root.AddChild(e); e.GlobalPosition = at + Basis.FromEuler(Rotation) * new Vector3(0, -.3f, 1.2f);
            Ui.Note("Something stirs... the dead rise!", new Color(1f, .55f, .45f)); Fx.Dust(e.GlobalPosition, 1f);
            gotSomething = true;
        }
        Loot.Pop(at, () =>
        {
            if (d.GoldHi > 0 && GD.Randf() < d.GoldChance) { Loot.Drop(at, gold: Math.Max(1, (int)((d.GoldLo + GD.Randi() % (uint)(d.GoldHi - d.GoldLo + 1)) * Math.Max(1f, lvl / 4f)))); gotSomething = true; }
            if (d.Item > 0 && GD.Randf() < d.Item) { Loot.Drop(at, item: LootTables.Roll(lvl, .1f)); gotSomething = true; }
            if (d.Pot > 0 && GD.Randf() < d.Pot) { Loot.Drop(at, pot: GD.Randf() < .6f ? "hp" : "mp"); gotSomething = true; }
            if (d.Weapon) { Loot.Drop(at, item: Items.Roll(lvl, .15f, "weapon")); gotSomething = true; }
        });
        foreach (var (id, lo, hi, p) in d.Mats) if (GD.Randf() < p) { GatherDb.Give(id, lo + (int)(GD.Randi() % (uint)Math.Max(1, hi - lo + 1)), at); gotSomething = true; }
        if (d.Heal > 0 && Player.Instance is { } pl) { pl.Hp = Mathf.Min(Game.D.MaxHp(), pl.Hp + Game.D.MaxHp() * d.Heal); Sfx.Play("heal", .6f); gotSomething = true; }
        if (d.Potions.Length > 0)
        {
            string pot = d.Potions[(int)(GD.Randi() % (uint)d.Potions.Length)];
            if (pot == "hp") { Game.D.HpPot++; Ui.Note("+1 health potion", Ui.Gold); } else if (pot == "mp") { Game.D.MpPot++; Ui.Note("+1 mana potion", Ui.Gold); } else GatherDb.Give(pot, 1, at);
            Fx.Burst(at + Vector3.Up * .5f, new Color(.5f, 1f, .6f), 10, 2f, .6f, .06f, 2f); gotSomething = true;
        }
        if (d.Lore && _lore.Count > 0 && _uses == 1) { Ui.Banner("An old book", _lore[(int)(GD.Randi() % (uint)_lore.Count)]); gotSomething = true; }
        if (d.Rune > 0 && GD.Randf() < d.Rune && RandomRune() is { } ru) { SkillRunes.Give(ru.id, 1); Ui.Note($"Tucked between the pages: {ru.name}", Ui.Gold); Sfx.Play("level", .4f); gotSomething = true; }
        if (d.Done != "" && (!CanInteract || gotSomething)) Ui.Note(d.Done, Ui.Dim);
        else if (!gotSomething) Ui.Note("Nothing of use.", Ui.Dim);
        Game.Notify();
    }
    static (string id, string name)? RandomRune()
    {
        int n = 0; (string, string)? pick = null;
        foreach (var r in SkillRunes.All) { n++; if (GD.Randi() % (uint)n == 0) pick = (r.Id, r.Name); }   // one at random, no list
        return pick;
    }

    // ---------------------------------------------------------------- the secret room's lever
    public List<Vector3I>? Seal;
    internal static void MakeLever(Node3D root, Vector3 pos, float yaw, List<Vector3I> seal)
    {
        Load(); if (!_defs.ContainsKey("lever")) _defs["lever"] = new Def { Prompt = "Pull the lever", Uses = 1 };
        var p = new DungeonProp { Kind = "lever", Position = pos, Rotation = new Vector3(0, yaw, 0), CollisionLayer = 1, Seal = new List<Vector3I>(seal) };
        root.AddChild(p);
        var iron = new StandardMaterial3D { AlbedoColor = new Color(.22f, .21f, .2f), Metallic = .7f, Roughness = .45f };
        var wood = new StandardMaterial3D { AlbedoColor = new Color(.42f, .29f, .17f), Roughness = .85f };
        var brass = new StandardMaterial3D { AlbedoColor = new Color(.85f, .65f, .3f), Metallic = .8f, Roughness = .3f, EmissionEnabled = true, Emission = new Color(.4f, .25f, .05f), EmissionEnergyMultiplier = .6f };
        p.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(.5f, .25f, .4f) }, MaterialOverride = iron, Position = new Vector3(0, .12f, 0) });
        var h = new Node3D { Position = new Vector3(0, .25f, 0), Rotation = new Vector3(-.6f, 0, 0) }; p.AddChild(h); p._handle = h;
        h.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = .035f, BottomRadius = .045f, Height = .8f, RadialSegments = 8 }, MaterialOverride = wood, Position = new Vector3(0, .4f, 0) });
        h.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = .08f, Height = .16f, RadialSegments = 10, Rings = 5 }, MaterialOverride = brass, Position = new Vector3(0, .82f, 0) });
        p.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(.5f, .5f, .4f) }, Position = new Vector3(0, .25f, 0) });
    }
    void PullLever()
    {
        _uses++;
        if (_handle != null) CreateTween().TweenProperty(_handle, "rotation:x", .6f, .35f).SetTrans(Tween.TransitionType.Back);
        Sfx.Play("lock"); Sfx.Play("shift", .8f);
        var bw = BlockWorld.I; int n = 0; Vector3 mid = Vector3.Zero;
        if (bw != null && Seal != null)
            foreach (var c in Seal) { if (bw.Change(c.X, c.Y, c.Z, 0, 0)) { n++; mid += Blocks.Centre(c); } }
        if (n > 0) { mid /= n; Fx.Dust(mid, 2.5f); Ui.Note("Stone grinds on stone... a hidden way opens", Ui.Gold); }
        else Ui.Note("The lever clanks, but nothing happens", Ui.Dim);
    }
}

public static partial class Dungeon
{
    /// <summary>The level of this floor's monsters (loot of the usable props, DungeonProps.cs).</summary>
    internal static int PropLevel => Math.Max(1, (int)_baseLvl);
    /// <summary>The secret room's mossy seal (its blocks) and the host tile it is entered from with the direction toward it (DungeonShape.Columns).</summary>
    internal static readonly List<Vector3I> SealCells = new();
    internal static (int x, int z, int dx, int dz)? SealHost;

    /// <summary>Furnishings against the walls of rooms (not the entry or the boss room) and the secret room's lever.</summary>
    static void Furnish(int seed)
    {
        if (Root == null || Net.Dedicated) return;
        DungeonProp.LoadData();
        var rnd = new Random(seed + 991); var pieces = DungeonProp.FurnishPieces;
        if (pieces.Count > 0)
            for (int ri = 1; ri < _rooms.Count; ri++)
            {
                var r = _rooms[ri]; if (ri == _bossRoom || r.Kind is 2 or 3 || rnd.NextDouble() > DungeonProp.FurnishChance) continue;
                var (kind, model) = pieces[rnd.Next(pieces.Count)];
                for (int t = 0; t < 10; t++)
                {
                    int side = rnd.Next(4); float u = .2f + (float)rnd.NextDouble() * .6f;
                    (int wx, int wz, int nx, int nz) = side switch
                    {
                        0 => (r.X + (int)(u * r.W), r.Z - 1, 0, 1),
                        1 => (r.X + (int)(u * r.W), r.Z + r.H, 0, -1),
                        2 => (r.X - 1, r.Z + (int)(u * r.H), 1, 0),
                        _ => (r.X + r.W, r.Z + (int)(u * r.H), -1, 0),
                    };
                    if (Floor(wx, wz) || Floor(wx - nz, wz + nx) || Floor(wx + nz, wz - nx)) continue;   // an opening
                    if (_shaped && !TilePlain(wx + nx, wz + nz)) continue;
                    float fx = (wx + .5f + nx * .5f) * Tile + nx * 1.1f, fz = (wz + .5f + nz * .5f) * Tile + nz * 1.1f;
                    if (DungeonProp.Furnishing(Root, kind, model, new Vector3(fx, GroundY(fx, fz), fz), Mathf.Atan2(nx, nz))) break;
                }
            }
        // the lever by the secret room's seal (shaped block floors only)
        if (DungeonProp.LeverOn && _shaped && SealCells.Count > 0 && SealHost is { } h)
        {
            float cx = (h.x + .5f) * Tile, cz = (h.z + .5f) * Tile, px = -h.dz, pz = h.dx;   // across the doorway
            for (int s = 1; s >= -1; s -= 2)
            {
                float lx = cx + px * 1.3f * s + h.dx * .6f, lz = cz + pz * 1.3f * s + h.dz * .6f;
                if (!PlainAt(lx, lz)) continue;
                DungeonProp.MakeLever(Root, new Vector3(lx, GroundY(lx, lz), lz), Mathf.Atan2(-h.dx, -h.dz), SealCells);
                break;
            }
        }
    }
}
