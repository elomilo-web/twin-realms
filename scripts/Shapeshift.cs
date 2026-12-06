using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Shapeshift and riding for every captured creature (the owner, 2026-12-06: "need to be able to mount and turn into any captured mob
/// including humanoid"). Numbers and lists: data/shapeshift.json ("_help" explains them).
/// A creature is known once it was bound in a Soul Cube (PlayerStats.Shapes; Cube.Bind learns it, older saves learn their pets' kinds on
/// load, Migrate). Two ways to use it:
/// - Ride (Player.RidePet, PlayerMount.cs): any known pet tall enough (pets.json rules.mountMinHeight). Animals sit the hero at their saddle
///   at riding size as before; humanoids carry the hero piggy-back, or on their shoulders once they are tall (shoulderFromH); slimes, golems
///   and the like on top; dragons and wyverns on the back (MountSeat). A creature shorter than riderFullH shrinks the rider to fit. Flyers
///   fly (Jump in the air), the "swim" list swims.
/// - Transform (Player.ShapeInto): the hero becomes the creature at its own size (an animal form, PlayerForm.cs, whose FormDef.Shape is the
///   enemy type): its model and animations, speed, jump, swimming / flight, and its own attack kit (data/enemy_attacks.json, the same hitbox
///   shapes it uses on the hero now strike monsters: Attack = its plain blow, Heavy / keys 1-4 the rest). Damage is the hero's power blended
///   toward the creature's strength; its health, armour and resistances come as a timed buff. Shifting costs mana, the shape drains mana
///   every second and lasts dur seconds at most; the Shapeshift key, Interact (with nothing to use) or skill key 6 change back, then the
///   cooldown runs. The capsule, the hurt box and the camera follow the body's size; first person sees from its eyes.
/// Friends see both through the pose packet: a mount as 10 + species (RemoteHeroMount.cs), a shape as NetBase + species (RemoteHeroForm.cs).
/// Dev: /form &lt;enemyId&gt; and /ride &lt;enemyId&gt; (any creature, no checks), "off" to end.
/// </summary>
public static class Shapeshift
{
    /// <summary>The pose packet's form number for a shapeshift: NetBase + the species' index (PetDb.MountIndex).</summary>
    public const int NetBase = 2000;
    /// <summary>Seconds until the next shapeshift (counted down in PetWorld.Tick).</summary>
    public static float CdLeft, CdMax = 1;

    static bool _loaded;
    static readonly Dictionary<string, float> _r = new();
    static readonly HashSet<string> _swim = new(), _noSwim = new(), _fly = new(), _back = new(), _hum = new(), _noRide = new(), _noForm = new();
    static readonly Dictionary<string, Dictionary<string, float>> _sp = new();

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        try
        {
            using var doc = JsonUtil.Load("res://data/shapeshift.json"); var r = doc.RootElement;
            if (r.TryGetProperty("rules", out var ru) && ru.ValueKind == JsonValueKind.Object)
                foreach (var p in ru.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Number) _r[p.Name] = p.Value.GetSingle();
            void Set(string k, HashSet<string> s) { if (r.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array) foreach (var x in a.EnumerateArray()) if (x.ValueKind == JsonValueKind.String && x.GetString() is { Length: > 0 } t) s.Add(t); }
            Set("swim", _swim); Set("noSwim", _noSwim); Set("fly", _fly); Set("back", _back); Set("humanoid", _hum); Set("noRide", _noRide); Set("noForm", _noForm);
            if (r.TryGetProperty("species", out var sp) && sp.ValueKind == JsonValueKind.Object)
                foreach (var p in sp.EnumerateObject())
                {
                    if (p.Name.StartsWith("_") || p.Value.ValueKind != JsonValueKind.Object) continue;
                    var d = new Dictionary<string, float>();
                    foreach (var q in p.Value.EnumerateObject())
                        d[q.Name] = q.Value.ValueKind switch { JsonValueKind.Number => q.Value.GetSingle(), JsonValueKind.True => 1, JsonValueKind.False => 0, _ => -1 };
                    _sp[p.Name] = d;
                }
        }
        catch (Exception e) { GD.PushWarning("[SHAPE] shapeshift.json: " + e.Message); }
    }
    public static float R(string k, float d) { Load(); return _r.TryGetValue(k, out var v) ? v : d; }
    /// <summary>A per-species override from shapeshift.json "species" (speed, jump, swim, fly, ride, form); d when there is none.</summary>
    static float Sp(string type, string k, float d) { Load(); return _sp.TryGetValue(type, out var o) && o.TryGetValue(k, out var v) && v >= 0 ? v : d; }

    // ------------------------------------------------------------------ the body
    /// <summary>Stands on two legs (carries a rider piggy-back or on its shoulders).</summary>
    public static bool Humanoid(string type) { Load(); return _hum.Contains(type) || EnemyDb.Get(type).Kind is "hum" or "wraith"; }
    /// <summary>Ridden on its back rather than on top (dragons, wyverns).</summary>
    public static bool Back(string type) { Load(); return _back.Contains(type) || EnemyDb.Get(type).Kind == "dragon"; }
    public static bool Flies(string type) { Load(); float o = Sp(type, "fly", -1); return o >= 0 ? o > 0 : _fly.Contains(type) || PetDb.Species(type).Flies; }
    /// <summary>A mount that keeps its rider in deep water (only real swimmers: a horse throws you off).</summary>
    public static bool Swimmer(string type) { Load(); float o = Sp(type, "swim", -1); return o >= 0 ? o > 0 : _swim.Contains(type); }
    /// <summary>The form swims: swimmers, and anything with legs or arms unless the data says it sinks.</summary>
    public static bool FormSwims(string type)
    {
        Load(); float o = Sp(type, "swim", -1); if (o >= 0) return o > 0;
        if (_swim.Contains(type)) return true; if (_noSwim.Contains(type)) return false;
        return EnemyDb.Get(type).Kind is "hum" or "quad" or "wraith";
    }

    // ------------------------------------------------------------------ what the hero knows
    public static bool Known(PlayerStats d, string type)
    {
        foreach (var s in d.Shapes) if (s == type) return true;
        foreach (var p in d.Pets) if (p.Species == type) return true;
        return false;
    }
    public static void Learn(PlayerStats d, string type) { d.Shapes ??= new(); if (type != "" && !d.Shapes.Contains(type)) d.Shapes.Add(type); }
    /// <summary>On load (PlayerStats.OnDeserialized): an older save learns the form of every pet it owns, once. No Godot calls here.</summary>
    public static void Migrate(PlayerStats d)
    {
        d.Shapes ??= new(); d.LastForm ??= ""; d.LastRide ??= "";
        if (d.ShapeVer >= 1) return;
        if (d.Pets != null) foreach (var p in d.Pets) if (p != null && !string.IsNullOrEmpty(p.Species) && !d.Shapes.Contains(p.Species)) d.Shapes.Add(p.Species);
        d.ShapeVer = 1;
    }
    /// <summary>The strongest pet of this kind (its level gates bosses and adds a little power), or null.</summary>
    public static PetState? PetOf(PlayerStats d, string type) { PetState? best = null; foreach (var p in d.Pets) if (p.Species == type && (best == null || p.Level > best.Level)) best = p; return best; }

    /// <summary>Mana to take a shape.</summary>
    public static float Cost() => R("mp", 12) + R("mpPct", .08f) * Game.D.MaxMp();
    /// <summary>Mana per second while transformed (on top of the hero's own regeneration, which still runs).</summary>
    public static float Upkeep() => R("upkeepMp", 2f) + R("upkeepPct", .02f) * Game.D.MaxMp();
    static string? BossGate(string type, int lvl, string verb)
    {
        var sp = PetDb.Species(type);
        if (sp.Raid && lvl < R("raidLevel", 45)) return $"{sp.Name} is a raid soul: it lets you {verb} it at level {R("raidLevel", 45):0} (it is {lvl})";
        if (sp.Boss && lvl < R("bossLevel", 25)) return $"{sp.Name} is a boss soul: it lets you {verb} it at level {R("bossLevel", 25):0} (it is {lvl})";
        return null;
    }

    /// <summary>Why the hero cannot ride this creature now (null = they can). dev: /ride, only the place and state count.</summary>
    public static string? WhyRide(Player p, string type, PetState? pet, bool dev)
    {
        if (!EnemyDb.Has(type)) return $"No creature called '{type}'";
        var sp = PetDb.Species(type); string nm = pet?.Name() ?? sp.Name;
        if (!dev)
        {
            if (_noRide.Contains(type) || Sp(type, "ride", 1) <= 0) return $"{nm} cannot be ridden";
            if (!sp.Mountable) return sp.NaturalH < PetDb.R("mountMinHeight", .8f) ? $"{nm} is too small to ride: Transform into it instead" : $"{nm} cannot be ridden";
            if (BossGate(type, pet?.Level ?? Game.D.Level, "ride") is string g) return g;
            if (pet != null && pet.Ko()) return $"{nm} is still in its cube ({pet.KoT:0} s)";
        }
        if (p.Dead) return "Not while down";
        if (p.MountBlock != "") return p.MountBlock;
        if (Dungeon.Active || Arenas.Active) return "No riding here";
        if (p.InBoat != null) return "Not from a boat";
        if (p.Swimming && !Swimmer(type)) return $"{nm} cannot carry you in deep water";
        return null;
    }

    /// <summary>Why the hero cannot take this shape now (null = they can; also null while wearing it, so the button changes back).</summary>
    public static string? WhyForm(Player p, string type, PetState? pet, bool dev)
    {
        if (!EnemyDb.Has(type)) return $"No creature called '{type}'";
        var sp = PetDb.Species(type);
        if (p.Form != null && p.Form.Shape == type) return null;
        if (p.Dead) return "Not while down";
        if (p.InBoat != null) return "You cannot change shape in a boat";
        if (Player.Frozen) return "Not now";
        if (!dev)
        {
            if (_noForm.Contains(type) || Sp(type, "form", 1) <= 0) return $"{sp.Name} has no shape you can take";
            if (!Known(Game.D, type)) return $"Bind a {sp.Name} in a Soul Cube first";
            if (BossGate(type, pet?.Level ?? Game.D.Level, "wear") is string g) return g;
            if (CdLeft > 0) return $"Shapeshift ready in {Mathf.CeilToInt(CdLeft)} s";
            float c = Cost(); if (p.Mp < c) return $"Not enough mana ({c:0} to shift)";
        }
        if (p.Swimming && !FormSwims(type) && !Flies(type)) return $"A {sp.Name} cannot swim: find solid ground first";
        return null;
    }

    // ------------------------------------------------------------------ the form
    /// <summary>The creature as a form: its body at its own size (clamped), speed, jump, swimming / flight, stats and attack kit.</summary>
    public static FormDef FormOf(string type, int lvl)
    {
        Load(); var d = EnemyDb.Get(type); var sp = PetDb.Species(type);
        float h = Mathf.Max(.1f, sp.NaturalH), hh = Mathf.Clamp(h, R("formMinH", .45f), R("formMaxH", 5.5f));
        var warm = new Color(.95f, .8f, .55f);
        var f = new FormDef
        {
            Id = "shape_" + type, Shape = type, ShapeLv = Math.Max(1, lvl), Name = sp.Name, Kind = "shape", Body = type, Scale = hh / h,
            Col = sp.Elem == "physical" ? warm : Dmg.TypeColor(sp.Elem).Lerp(warm, .3f),
            Dur = Mathf.Min(R("durMax", 300), R("dur", 90) + R("durPerLevel", 1.5f) * lvl), Cd = R("cd", 40), Mp = 0, Cast = 0,
            Speed = Sp(type, "speed", Mathf.Clamp(d.Spd / Mathf.Max(1f, Player.RunSpeed), R("speedMin", .6f), R("speedMax", 1.8f))),
            Jump = Sp(type, "jump", Mathf.Clamp(Mathf.Sqrt(hh / 1.7f), R("jumpMin", .7f), R("jumpMax", 1.5f))),
            Swim = FormSwims(type), Fly = Flies(type), Ghost = d.Kind == "wraith", Desc = "Shapeshift: " + sp.Name,
        };
        // the creature's toughness, as a buff for as long as the shape lasts
        f.Mods["hpP"] = Mathf.Round(Mathf.Clamp((Mathf.Sqrt(Mathf.Max(1f, d.Hp) / R("refHp", 60)) - 1f) * R("hpK", 25), R("hpMin", -30), R("hpMax", 60)));
        f.Mods["def"] = Mathf.Round(Mathf.Clamp(d.Armor * R("defK", .3f), 0, R("defMax", 30)));
        if (hh >= 2.2f) f.Mods["tenacity"] = 30;
        if (d.Res != null) foreach (var kv in d.Res) f.Mods["res_" + kv.Key] = Mathf.Clamp(kv.Value, -30, 50);
        // its attack kit: Attack is the first plain blow (else the first ground shape that does not dash), then the rest
        var kit = KitDb.For(type, d); var all = kit.A.Count > 0 ? kit.A : new List<KitAttack> { new() { Id = "blow", Shape = "strike" } };
        int first = all.FindIndex(a => a.IsStrike); if (first < 0) first = all.FindIndex(a => a.IsArea && a.Move == ""); if (first < 0) first = 0;
        f.Abilities.Add(FromKit(all[first], d, true));
        for (int i = 0; i < all.Count && f.Abilities.Count < 5; i++) if (i != first && !all[i].IsStrike) f.Abilities.Add(FromKit(all[i], d, false));
        for (int i = 0; i < all.Count && f.Abilities.Count < 5; i++) if (i != first && all[i].IsStrike) f.Abilities.Add(FromKit(all[i], d, false));   // second blows only if there is room
        return f;
    }

    static FormAbility FromKit(KitAttack k, EnemyDef d, bool basic)
    {
        bool dash = k.Move is "charge" or "leap";
        float min = k.IsShot ? 1.1f : dash ? 4f : k.IsStrike ? .5f : 2.5f;
        var a = new FormAbility
        {
            Kit = k, Name = Pretty(k.Id), Kind = "kit", Type = d.DmgType, Dmg = Mathf.Max(.2f, k.Dmg) * (k.IsShot ? .8f : 1f), Acc = 100,
            Knock = k.Knock >= 0 ? k.Knock : k.Stagger ? 7f : basic ? 1.5f : 3f, Stun = k.Stagger ? .4f : 0,
            Cd = basic ? (k.IsStrike ? Mathf.Clamp(d.Cd * .45f, .4f, 1.1f) : Mathf.Clamp(Mathf.Max(k.Cd, d.Cd * .6f), .7f, 2f)) : Mathf.Clamp(Mathf.Max(k.Cd, min), min, 20f),
            St = k.Move == "charge" ? R("chargeSt", 12) : k.Move == "leap" ? R("leapSt", 14) : 0,
            Range = k.IsShot ? (d.Range > 0 ? d.Range : 18f) : k.Shape == "target" || k.Shape == "line" || k.Shape == "cone" ? Mathf.Max(2f, k.Len) : Mathf.Max(2f, d.Reach + k.Ahead + k.Radius),
            Radius = k.Radius,
        };
        a.Desc = k.Shape switch
        {
            "strike" => "A blow in front of you.", "circle" => k.Ahead > 0 ? "Strikes a circle ahead." : "Strikes all around you.", "ring" => "A ring of force around you.",
            "cone" => "Sweeps a cone in front.", "line" => k.Move == "charge" ? "Charge along a line, striking all in the way." : "Strikes a line ahead.",
            "target" => k.Move == "leap" ? "Leap onto your target and crash down." : "A blast at your target.", "shot" => k.Count > 1 ? $"Fires {k.Count} shots." : "Fires a shot.", _ => "",
        };
        if (d.OnHit != null) foreach (var kv in d.OnHit) a.Status[kv.Key] = kv.Value;
        return a;
    }
    /// <summary>"wingStorm" -> "Wing Storm", "slash2" -> "Slash II".</summary>
    static string Pretty(string id)
    {
        var sb = new StringBuilder(); int num = 0;
        foreach (char c in id)
        {
            if (char.IsDigit(c)) { num = num * 10 + (c - '0'); continue; }
            if (sb.Length == 0) sb.Append(char.ToUpperInvariant(c)); else if (char.IsUpper(c)) sb.Append(' ').Append(c); else sb.Append(c);
        }
        if (num >= 2) sb.Append(num == 2 ? " II" : num == 3 ? " III" : " " + num);
        return sb.Length > 0 ? sb.ToString() : "Strike";
    }
    /// <summary>The form's body scale (as FormOf), for friends drawing it.</summary>
    public static float ScaleOf(string type) { var h = Mathf.Max(.1f, PetDb.Species(type).NaturalH); return Mathf.Clamp(h, R("formMinH", .45f), R("formMaxH", 5.5f)) / h; }

    // ------------------------------------------------------------------ dev commands
    static bool _reg;
    public static void Register()
    {
        if (_reg) return; _reg = true;
        IEnumerable<string> Types(int i, string[] _) => i == 0 ? EnemyDb.Types.Prepend("off") : Array.Empty<string>();
        Commands.Add(new Cmd { Name = "form", Usage = "/form <enemyId> | off", Perm = CmdPerm.Dev, Complete = Types, Run = (_, a) => FormCmd(a),
            Help = "Shapeshift: become any creature (data/enemies.json id) with its body, speed and attack kit, no checks or costs; off changes back" });
        Commands.Add(new Cmd { Name = "ride", Usage = "/ride <enemyId> | off", Perm = CmdPerm.Dev, Complete = Types, Run = (_, a) => RideCmd(a),
            Help = "Ride any creature (data/enemies.json id), no checks; off gets down" });
    }
    static string Match(string w) { if (EnemyDb.Has(w)) return w; foreach (var t in EnemyDb.Types) if (t.Equals(w, StringComparison.OrdinalIgnoreCase)) return t; return ""; }
    static string FormCmd(string[] a)
    {
        var p = Player.Instance; if (p == null || !GodotObject.IsInstanceValid(p)) return "no hero";
        if (a.Length == 0) return "usage: /form <enemyId> | off   (e.g. /form goblin, /form brute, /form wyvern)";
        if (a[0] is "off" or "none") { if (p.Form == null) return "you are yourself already"; p.FormRevert(); return "back to yourself"; }
        string t = Match(a[0]); if (t == "") return $"unknown enemy '{a[0]}' (Tab completes)";
        p.ShapeInto(t, PetOf(Game.D, t), true);
        if (p.Form?.Shape != t) return "could not shift (see the note)";
        var f = p.Form!; return $"you are a {f.Name} ({PetDb.Species(t).NaturalH * f.Scale:0.0} m, speed x{f.Speed:0.00}, jump x{f.Jump:0.00}{(f.Fly ? ", flies" : "")}{(f.Swim ? ", swims" : "")}): " + string.Join(", ", f.Abilities.Select(x => x.Name));
    }
    static string RideCmd(string[] a)
    {
        var p = Player.Instance; if (p == null || !GodotObject.IsInstanceValid(p)) return "no hero";
        if (a.Length == 0) return "usage: /ride <enemyId> | off   (e.g. /ride bandit, /ride brute, /ride skyDrake)";
        if (a[0] is "off" or "none") { if (!p.Mounted) return "not riding"; p.ToggleMount(true); return "you get down"; }
        string t = Match(a[0]); if (t == "") return $"unknown enemy '{a[0]}' (Tab completes)";
        return p.RideSpecies(t, true);
    }
}

/// <summary>Where a rider sits on any creature (the hero and friends' copies alike): the procedural animals' saddle, a humanoid's back or
/// shoulders, the top of a slime or golem, a dragon's back. Shorter creatures shrink the rider (RiderScale).</summary>
public static class MountSeat
{
    /// <summary>Height of the rider's hips above their own feet while sitting (the model is lowered by this x its scale).</summary>
    public const float HipH = .5f;

    /// <summary>Sizes and places the mount's holder under the rider; returns the height the rider's hips go to.</summary>
    public static float Place(Enemy body, string type, Node3D holder)
    {
        var sp = PetDb.Species(type); var d = EnemyDb.Get(type); bool quad = d.Kind == "quad";
        float sc = quad ? sp.MountScale : 1f;   // animals at riding size (as always), anything else at its own size
        holder.Scale = Vector3.One * sc; holder.Position = Vector3.Zero;
        if (body.Creature is { } cm)
        {   // a procedural animal knows its saddle point (behind the withers)
            var sd = cm.Saddle * sc; holder.Position = new Vector3(0, 0, -sd.Z - sp.SaddleFwd);
            return Mathf.Clamp(sd.Y - HipH + sp.SaddleUp, .2f, 4f) + HipH;
        }
        float h = body.HeightM() * sc;
        if (quad) return Mathf.Clamp(h * .62f + sp.SaddleUp, .5f, 2.6f) + HipH;
        float hip, z = 0;
        if (Shapeshift.Humanoid(type))
        {
            if (h >= Shapeshift.R("shoulderFromH", 2.1f)) hip = h * .84f;   // on its shoulders
            else { hip = h * .6f; z = -.3f * Mathf.Max(.6f, h / 1.7f); }    // piggy-back: it stands just ahead of the rider
        }
        else hip = Shapeshift.Back(type) ? h * .62f : h * .92f;
        holder.Position = new Vector3(0, 0, z - sp.SaddleFwd);
        return Mathf.Clamp(hip + sp.SaddleUp, .4f, 5f);
    }
    /// <summary>The rider's scale on this creature: 1, or smaller on a creature shorter than riderFullH (never on the animals' saddles).</summary>
    public static float RiderScale(string type)
    {
        if (type == "" || EnemyDb.Get(type).Kind == "quad") return 1f;
        float h = PetDb.Species(type).NaturalH, full = Shapeshift.R("riderFullH", 1.7f);
        return h >= full ? 1f : Mathf.Clamp(h / full, Shapeshift.R("riderMinScale", .5f), 1f);
    }
}

/// <summary>The hero's side of a shapeshift (forms run through PlayerForm.cs) and the body size, hurt box and camera height they share with riding.</summary>
public partial class Player
{
    /// <summary>The camera's look height above the feet and extra arm length (CameraRig): the body's size while transformed or riding.</summary>
    public float ViewH { get; private set; } = 1.6f * .72f;   // (_Ready: 1.6 x HeroScale)
    public float ViewExtra { get; private set; }
    /// <summary>The shapeshift bar's title and its change-back keys (composed once a second / on shifting, not every frame).</summary>
    public string ShapeHead { get; private set; } = ""; public string ShapeBackKeys { get; private set; } = "";
    float _shapeHurtH, _shapeHurtR; int _shapeHeadSec = -1; bool _shapeDev;
    CollisionShape3D? _capNode; bool _capLooked;

    /// <summary>PlayerCombat.HurtBody: the creature's own size while transformed.</summary>
    internal bool ShapeHurt(out Hitbox.Body b) { if (_shapeHurtH > 0) { b = new Hitbox.Body(GlobalPosition, _shapeHurtH, _shapeHurtR); return true; } b = default; return false; }

    /// <summary>The body capsule (Player._Ready made it 0.4 x 1.8): h tall from the feet, radius r.</summary>
    void BodySize(float h, float r)
    {
        if (!_capLooked) { _capLooked = true; foreach (var c in GetChildren()) if (c is CollisionShape3D cs && cs.Shape is CapsuleShape3D) { _capNode = cs; break; } }
        if (_capNode == null || !IsInstanceValid(_capNode) || _capNode.Shape is not CapsuleShape3D cap) return;
        r = Mathf.Max(.15f, r); h = Mathf.Max(h, r * 2f + .02f);
        if (Mathf.Abs(cap.Radius - r) < .001f && Mathf.Abs(cap.Height - h) < .001f) return;
        cap.Height = Mathf.Max(cap.Height, r * 2f + .02f); cap.Radius = r; cap.Height = h;
        _capNode.Position = new Vector3(0, h * .5f, 0);
    }
    void BodyNormal() { BodySize(HeroH, HeroR); ViewH = 1.6f * HeroScale; ViewExtra = 0; }
    void ViewFor(float h) { ViewH = Mathf.Clamp(h * .88f, .55f, 4.6f); ViewExtra = Mathf.Clamp((h - 1.7f * HeroScale) * Shapeshift.R("camPerM", 1.1f), Shapeshift.R("camMin", -2.2f), Shapeshift.R("camMax", 8f)); }

    /// <summary>
    /// The hero's size against the 1 m blocks (2026-12-06, the owner: "scale player model and npcs down by 20 percent"): data/tuning.json
    /// game.scale.hero (0.8). The drawn model (HeroRig and the Avatar under it), the body capsule, the hurt box, the camera's look height,
    /// the first-person eye (the head bone), the rider's seat and friends' copies all follow it. Villagers: game.scale.npc (Npc.ModelScale).
    /// </summary>
    public static float HeroScale => Mathf.Clamp(Tune.F("scale.hero", .72f), .4f, 1.5f);
    /// <summary>The hero's body capsule on foot: 1.8 x 0.4 at scale 1.</summary>
    public static float HeroH => 1.8f * HeroScale;
    public static float HeroR => Mathf.Max(.25f, .4f * HeroScale);

    /// <summary>Become this creature (the pets menu's Transform, the Shapeshift key, /form). Wearing it already: change back.</summary>
    public void ShapeInto(string type, PetState? pet = null, bool dev = false)
    {
        if (Form != null && Form.Shape == type) { FormRevert(); return; }
        string? why = Shapeshift.WhyForm(this, type, pet, dev);
        if (why != null) { Ui.Note(why, new Color(1f, .7f, .55f)); return; }
        if (Form != null) FormRevert(true);
        if (Mounted) ToggleMount(true);
        var d = Game.D; var f = Shapeshift.FormOf(type, pet?.Level ?? d.Level);
        if (!dev) Mp = Mathf.Max(0, Mp - Shapeshift.Cost()); else f.Dur = 900f;   // (/form: no cost, no upkeep, a long while to look around)
        _shapeDev = dev;
        FormEnter(f, f.Dur);
        if (!dev || Shapeshift.Known(d, type)) d.LastForm = type;
        // the body's size: the capsule we collide with, the box monsters hit, the camera
        var ed = EnemyDb.Get(type); float h = Mathf.Max(.3f, PetDb.Species(type).NaturalH * f.Scale), r = Mathf.Max(.2f, ed.R * f.Scale);
        BodySize(Mathf.Clamp(h, .6f, 3.4f), Mathf.Clamp(r, .25f, 1.1f));
        _shapeHurtH = Mathf.Max(.6f, h); _shapeHurtR = Mathf.Clamp(r, .25f, 1.6f); ViewFor(h);
        _shapeHeadSec = -1;
        ShapeBackKeys = Inputs.KeyOf(Inputs.ShapeLast) + " / " + Inputs.KeyOf(Inputs.Use);
        var sb = new StringBuilder();
        for (int i = 0; i < f.Abilities.Count; i++) sb.Append(i == 0 ? "" : "   ").Append(i == 0 ? Inputs.KeyOf(Inputs.Attack) : i == 1 ? Inputs.KeyOf(Inputs.Heavy) : Inputs.KeyOf("spell" + i)).Append(": ").Append(f.Abilities[i].Name);
        Ui.Banner(f.Name, "you take its shape");
        Ui.Note($"You are a {f.Name} ({f.Dur:0} s, mana drains).  {sb}" + (f.Fly ? $"   {Inputs.KeyOf(Inputs.Jump)} in the air: fly" : "") + $"   {ShapeBackKeys}: change back", f.Col.Lightened(.25f));
        Flag.Event($"SHAPE {type}{(dev ? " (dev)" : "")}");
        Game.Notify();
    }

    /// <summary>The Shapeshift key: the last form (else the active pet's, else the first known), or back to yourself.</summary>
    public void ShapeToggleLast()
    {
        if (Form != null && Form.Shape != "") { FormRevert(); return; }
        if (CorgiForm) { CorgiFormEnd(); return; }   // the corgi form (PlayerCorgi.cs): this key changes back
        var d = Game.D; string t = d.LastForm ?? "";
        if (t == "" || !Shapeshift.Known(d, t)) t = PetWorld.Active?.Species ?? (d.Shapes.Count > 0 ? d.Shapes[0] : "");
        if (t == "") { Ui.Note($"No creature form yet: bind one in a Soul Cube ({Inputs.KeyOf(Inputs.ThrowCube)}), then Transform in the Pets menu ({Inputs.KeyOf(Inputs.PetsUi)})", new Color(1f, .7f, .55f)); return; }
        ShapeInto(t, Shapeshift.PetOf(d, t));
    }

    /// <summary>FormTick on foot: the Shapeshift key. True = a shape was taken this frame (its own frames start with the next one).</summary>
    bool ShapeKey(ref Vector3 v)
    {
        if (!(InPlay && Input.IsActionJustPressed(Inputs.ShapeLast))) return false;
        ShapeToggleLast();
        if (Form == null) return false;
        Velocity = v; MoveAndSlide(); return true;
    }

    /// <summary>Every transformed frame (FormTick): mana upkeep, the change-back keys, first person, the bar's title. False = it ended.</summary>
    bool ShapeTick(FormDef f, float dt)
    {
        if (!_shapeDev) Mp -= Shapeshift.Upkeep() * dt;
        if (Mp <= 0) { Mp = 0; Ui.Note($"Your mana runs dry: the {f.Name} shape slips away", new Color(.6f, .75f, 1f)); FormRevert(); return false; }
        if (InPlay)
        {
            if (Input.IsActionJustPressed(Inputs.ShapeLast)) { FormRevert(); return false; }
            if (Input.IsActionJustPressed(Inputs.Use) && !_useNear && Prompt == "") { FormRevert(); return false; }   // Interact with nothing to use: change back
        }
        if (_formHolder != null && IsInstanceValid(_formHolder)) { bool fp = Rig != null && Rig.FirstPerson; if (_formHolder.Visible == fp) _formHolder.Visible = !fp; }   // first person: seen from its eyes
        int sec = Mathf.CeilToInt(FormLeft);
        if (sec != _shapeHeadSec) { _shapeHeadSec = sec; ShapeHead = $"{f.Name.ToUpperInvariant()}  ·  SHAPESHIFT   {sec} s   mana -{Shapeshift.Upkeep():0.0}/s"; }
        return true;
    }

    /// <summary>FormRevert of a shapeshift: the cooldown starts, the body, hurt box and camera come back to the hero's.</summary>
    void ShapeEnd(FormDef f, bool silent)
    {
        float cd = Mathf.Max(Shapeshift.R("cdMin", 12), f.Cd * Mathf.Clamp(1 - FK("formCdr") / 100f, .2f, 2f));
        if (_shapeDev) cd = 0; else Shapeshift.CdMax = Shapeshift.CdLeft = cd;
        BodyNormal(); _shapeHurtH = 0; _shapeDev = false;
        if (!silent) { FormFx(f, false); Ui.Note(cd > 0 ? $"You are yourself again. Shapeshift ready in {cd:0} s." : "You are yourself again.", f.Col.Lightened(.25f)); }
        Game.Notify();
    }

    /// <summary>A shapeshift blow: the hero's power (weapon or spell, formP) blended toward the creature's own strength, its soul's level a little on top.</summary>
    HitInfo ShapeHit(FormDef f, FormAbility a, float mul)
    {
        var D = Game.D; var d = EnemyDb.Get(f.Shape);
        float hero = Mathf.Max(D.WpnDmg(), (3.2f + .64f * D.Level) * D.SpellPow()) * Mathf.Max(.1f, 1 + FK("formP") / 100f);
        float mob = Mathf.Clamp(Mathf.Sqrt(Mathf.Max(.1f, d.Dmg) / Mathf.Max(.1f, Shapeshift.R("refDmg", 8))), Shapeshift.R("dmgMin", .75f), Shapeshift.R("dmgMax", 1.6f));
        float pow = hero * Mathf.Lerp(1f, mob, Shapeshift.R("blend", .6f)) * (1 + Shapeshift.R("petLevelDmg", .004f) * f.ShapeLv) * Shapeshift.R("dmgMul", 1);
        bool crit = GD.Randf() < D.CritChance(); float dmg = pow * Mathf.Max(.05f, a.Dmg) * mul * (float)GD.RandRange(.92, 1.08);
        var h = new HitInfo { Damage = crit ? dmg * D.CritMult() : dmg, From = GlobalPosition, Knock = a.Knock, Stun = a.Stun, Crit = crit, Attacker = this, IsPlayer = true, Type = a.Type, Fire = a.Type == "fire", Stagger = a.Stun > 0 || a.Knock >= 6f, Kind = a.Kit != null && a.Kit.IsStrike ? "light" : "" };
        foreach (var kv in a.Status) h.With(kv.Key, kv.Value);
        return h;
    }

    /// <summary>Where a targeted attack goes: the locked / aimed foe, else the aim point.</summary>
    Vector3 ShapeAim(float range)
    {
        if (Targeting.Aim is Enemy t && IsInstanceValid(t) && !t.Dead) return t.GlobalPosition;
        var (pt, en) = AimPoint(range); return en != null && IsInstanceValid(en) ? en.GlobalPosition : pt;
    }

    /// <summary>One of the creature's attacks, after the wind-up (FormDo): its hitbox shape from where we stand and face, against every monster.</summary>
    void ShapeDo(FormDef f, FormAbility a)
    {
        var k = a.Kit!; var d = EnemyDb.Get(f.Shape);
        float s = Mathf.Clamp(Mathf.Max(.1f, d.Scale) * f.Scale, .6f, 2.5f);
        var fw = Facing(); var o = GlobalPosition; var col = a.Type == "physical" ? f.Col : Dmg.TypeColor(a.Type);
        if (k.IsShot) { ShapeShoot(f, a, k, d, col); return; }
        var area = new Hitbox.Area { Fw = fw, O = o, H = k.H * Mathf.Max(1f, s) + 1f };
        switch (k.Shape)
        {
            case "circle": area.Kind = Hitbox.AreaKind.Circle; area.R = k.Radius * s; area.O = o + fw * k.Ahead * s; break;
            case "ring": area.Kind = Hitbox.AreaKind.Ring; area.R = k.Radius * s; area.Inner = Mathf.Min(k.Inner, k.Radius * .95f) * s; area.O = o + fw * k.Ahead * s; break;
            case "cone": area.Kind = Hitbox.AreaKind.Cone; area.R = k.Len * s; area.Half = Mathf.DegToRad(Mathf.Clamp(k.Angle, 5f, 360f) * .5f); break;
            case "line": area.Kind = Hitbox.AreaKind.Line; area.Len = k.Len * s; area.W = Mathf.Max(.6f, k.Width * s); break;
            case "target":
            {
                area.Kind = Hitbox.AreaKind.Circle; area.R = k.Radius * s;
                var t = ShapeAim(k.Len * s + 2f); var to = t - o; to.Y = 0; float len = to.Length(), m = Mathf.Min(len, k.Len * s);
                area.O = o + (len > .01f ? to / len * m : fw * m); area.O.Y = Mathf.Abs(t.Y - o.Y) < 4f ? t.Y : o.Y;
                if (len > .01f) area.Fw = to / len;
                break;
            }
            default:   // a plain blow: a wide wedge as far as the creature reaches
                area.Kind = Hitbox.AreaKind.Cone; area.R = Mathf.Clamp(d.Reach * f.Scale + .5f, 1.6f, 7f); area.Half = Mathf.DegToRad(65f); break;
        }
        if (k.Move == "leap")
        {   // fly to the circle and land on it: FormTick's dash ends in FormArea (FormHit, so ShapeHit) with this radius
            var to = area.O - o; to.Y = 0; float dist = to.Length(), time = Mathf.Clamp(dist / 18f, .25f, .6f);
            if (dist > .05f) { _fDashV = to / time; _modelYaw = Util.YawTo(to.X, to.Z); } else _fDashV = Vector3.Zero;
            _fDashT = time; _fDashAb = a; a.Radius = area.R; _formLock = time + .1f;
            if (IsOnFloor()) Velocity = new Vector3(Velocity.X, 5f, Velocity.Z);
            Fx.Dust(o, .8f); Sfx.Play("swing", .9f, .8f);
            return;
        }
        if (k.Move == "charge")
        {   // run the line: carried along it, all on it struck as we go
            float len = area.Kind == Hitbox.AreaKind.Line ? area.Len : Mathf.Max(3f, k.Len * s), time = Mathf.Clamp(k.Active > 0 ? k.Active : len / 22f, .15f, .5f);
            _fDashV = fw * (len / time); _fDashT = time; _fDashAb = null; _formLock = time + .1f;
            area.Kind = Hitbox.AreaKind.Line; area.Len = len; area.W = Mathf.Max(1f, k.Width * s); area.O = o; area.Fw = fw;
            Fx.Dust(o, 1f);
        }
        area.Debug(new Color(.3f, .7f, 1f));
        int n = 0;
        foreach (var e in Enemy.All)
        {
            if (e == null || !IsInstanceValid(e) || e.Dead || !e.Active || e.PetBody || e.CatchBusy) continue;
            if (e.GlobalPosition.DistanceSquaredTo(o) > 1600f || !area.Hits(e.HurtBody(), out var at)) continue;
            e.TakeHit(ShapeHit(f, a, 1f)); n++;
            SpellFx.Play("hit_spark", at, 1f);
        }
        switch (area.Kind)
        {
            case Hitbox.AreaKind.Circle: case Hitbox.AreaKind.Ring: Fx.Ring(area.O, area.R, col, .4f); break;
            case Hitbox.AreaKind.Line: for (int i = 1; i <= 3; i++) Fx.Burst(area.O + Vector3.Up * .6f + area.Fw * (area.Len * i / 3f), col, 6, 2.5f, .35f, .12f, 1f, "twirl"); break;
            default: if (area.R > 3f) for (int i = 1; i <= 3; i++) Fx.Burst(o + Vector3.Up * .8f + area.Fw * (area.R * i / 3f), col, 6, 2.5f, .35f, .12f, 1f, "twirl"); break;
        }
        if (k.Stagger) { Fx.Dust(area.O, Mathf.Clamp(area.R > 0 ? area.R * .5f : area.Len * .3f, .8f, 3f)); Rig?.Shake(.12f); }
        if (n > 0) { Sfx.Play("hit"); Rig?.Shake(.06f); } else Sfx.Play("swing", .7f, 1.1f);
    }

    /// <summary>A shot attack: count projectiles fanned over spread degrees toward the aim.</summary>
    void ShapeShoot(FormDef f, FormAbility a, KitAttack k, EnemyDef d, Color col)
    {
        string kind = k.ShotKind == "arrow" || (k.ShotKind == "" && d.Ranged == "arrow") ? "arrow" : a.Type == "fire" ? "fire" : "bolt";
        float speed = k.Speed > 0 ? Mathf.Max(k.Speed, 24f) : kind == "arrow" ? 34f : 30f;
        var fw = Facing(); var origin = GlobalPosition + Vector3.Up * Mathf.Clamp(ViewH * .85f, .5f, 4f) + fw * .6f;
        Vector3 tp = Targeting.Aim is Enemy te && IsInstanceValid(te) && !te.Dead ? te.GlobalPosition + Vector3.Up * te.HeightM() * .55f : AimPoint(80f).point;
        var dir = (tp - origin).Normalized(); if (dir.LengthSquared() < .5f) dir = fw;
        var hit = ShapeHit(f, a, 1f); float baseDmg = hit.Crit ? hit.Damage / Mathf.Max(1f, Game.D.CritMult()) : hit.Damage;   // (the projectile applies the crit itself)
        var calc = new SkillCalc { Def = new SkillDef { Id = f.Key, Name = a.Name, Kind = "projectile", Type = a.Type }, Type = a.Type, Knock = a.Knock, Stun = a.Stun };
        foreach (var kv in a.Status) calc.Status.Add((kv.Key, kv.Value, 1, 0));
        int n = Math.Max(1, k.Count); float spread = Mathf.DegToRad(k.Spread);
        for (int i = 0; i < n; i++)
        {
            float ang = n > 1 ? (i - (n - 1) * .5f) * spread : 0f;
            var p = Projectile.Spawn(kind, 'p', origin, (ang != 0 ? dir.Rotated(Vector3.Up, ang) : dir) * speed, baseDmg, 2.6f, hit.Crit, false, 0f, false, col);
            p.Calc = calc; p.Tint = col;
        }
        Vfx.Flash(origin, col, 1.4f, 3f, .12f); Sfx.Play(kind == "arrow" ? "swing" : a.Type == "fire" ? "fire" : "zap", .8f);
    }
}
