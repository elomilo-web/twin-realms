using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>One attack of a monster's kit (data/enemy_attacks.json). Sizes are metres for a body of scale 1 (scaled with the monster).</summary>
public sealed class KitAttack
{
    public string Id = "", Shape = "strike", Move = "", Anim = "", Clip = "", Combo = "", ShotKind = "", Note = "";
    /// <summary>Range window (m from the monster's centre to the hero) it is chosen in; Max &lt; 0 = worked out from the shape.</summary>
    public float Min, Max = -1;
    public float Wind = -1, Pause = -1, Active = -1, Cd, Dmg = 1, Knock = -1, Poise = 1, W = 1, ComboChance, Rec = -1;
    public float Len, Width = 1, Angle = 90, Radius = 1.5f, Inner, Ahead, Speed, Spread, H = 2.5f;
    public int Count = 1, MinPhase;
    public bool Stagger, Tele = true, NoBlock;
    public Color? Tint;
    public bool IsShot => Shape == "shot";
    public bool IsStrike => Shape == "strike";
    /// <summary>A ground shape (circle, ring, cone, line, target): telegraphed and struck by Hitbox.Area.</summary>
    public bool IsArea => !IsShot && !IsStrike;
}

/// <summary>A monster family's attacks and how it uses them.</summary>
public sealed class MobKit
{
    public string Name = "";
    public readonly List<KitAttack> A = new();
    /// <summary>The attack it opens a fight with when it can; feint = chance a wind-up is a fake (cancelled half way);
    /// pause = chance of a short hesitation (pauseTime s) before the next attack.</summary>
    public string Opener = ""; public float Feint, PauseChance, PauseTime = .6f;
    public readonly List<(float hp, float wind, float cd, string note)> Phases = new();
    public int Index(string id) { for (int i = 0; i < A.Count; i++) if (A[i].Id == id) return i; return -1; }
}

/// <summary>data/enemy_attacks.json: the kits, and which monsters use which (by type, then model, then kind; enemies.json "kit" wins).</summary>
public static class KitDb
{
    static Dictionary<string, MobKit>? _kits;
    static readonly Dictionary<string, string> _byType = new(), _byModel = new(), _byKind = new();
    static readonly Dictionary<string, MobKit> _defaults = new();
    public sealed class GripCfg { public string Upper = "arm_r1", Fore = "arm_r2"; public float Grip = 70f, Raise = 160f, Strike = 30f, ForeRaise = 20f; public bool Off; }
    static readonly Dictionary<string, GripCfg> _grips = new();
    public static void Reset() { _kits = null; _defaults.Clear(); }
    /// <summary>grips.&lt;model&gt; (else grips.default): the sword arm of an armed monster model (EnemyGrip).</summary>
    public static GripCfg? Grip(string model) { Load(); return _grips.TryGetValue(model, out var g) ? g : _grips.TryGetValue("default", out var d) ? d : null; }

    static void Load()
    {
        if (_kits != null) return;
        _kits = new(); _byType.Clear(); _byModel.Clear(); _byKind.Clear();
        try
        {
            using var doc = JsonUtil.Load("res://data/enemy_attacks.json");
            var r = doc.RootElement;
            void Map(string key, Dictionary<string, string> d) { if (r.TryGetProperty(key, out var m) && m.ValueKind == JsonValueKind.Object) foreach (var p in m.EnumerateObject()) if (!p.Name.StartsWith("_") && p.Value.ValueKind == JsonValueKind.String) d[p.Name] = p.Value.GetString() ?? ""; }
            Map("byType", _byType); Map("byModel", _byModel); Map("byKind", _byKind);
            _grips.Clear();
            if (r.TryGetProperty("grips", out var gs) && gs.ValueKind == JsonValueKind.Object)
                foreach (var p in gs.EnumerateObject())
                {
                    if (p.Name.StartsWith("_") || p.Value.ValueKind != JsonValueKind.Object) continue;
                    var c = p.Value; var g = new GripCfg();
                    g.Upper = JsonUtil.S(c, "upper", g.Upper); g.Fore = JsonUtil.S(c, "fore", g.Fore);
                    g.Grip = JsonUtil.F(c, "grip", g.Grip); g.Raise = JsonUtil.F(c, "raise", g.Raise); g.Strike = JsonUtil.F(c, "strike", g.Strike); g.ForeRaise = JsonUtil.F(c, "foreRaise", g.ForeRaise);
                    g.Off = c.TryGetProperty("off", out var off) && off.ValueKind == JsonValueKind.True;
                    _grips[p.Name] = g;
                }
            if (r.TryGetProperty("kits", out var ks) && ks.ValueKind == JsonValueKind.Object)
                foreach (var p in ks.EnumerateObject())
                {
                    if (p.Name.StartsWith("_") || p.Value.ValueKind != JsonValueKind.Object) continue;
                    try { _kits[p.Name] = Parse(p.Name, p.Value); } catch (Exception e) { GD.PushError($"enemy_attacks.json kit '{p.Name}': {e.Message}"); }
                }
        }
        catch (Exception e) { GD.PushWarning("enemy_attacks.json: " + e.Message); }
    }

    static MobKit Parse(string name, JsonElement k)
    {
        var kit = new MobKit { Name = name, Opener = JsonUtil.S(k, "opener"), Feint = JsonUtil.F(k, "feint"), PauseChance = JsonUtil.F(k, "pause"), PauseTime = JsonUtil.F(k, "pauseTime", .6f) };
        if (k.TryGetProperty("phases", out var ph) && ph.ValueKind == JsonValueKind.Array)
            foreach (var p in ph.EnumerateArray()) kit.Phases.Add((JsonUtil.F(p, "hp", .5f), JsonUtil.F(p, "windMul", 1f), JsonUtil.F(p, "cdMul", 1f), JsonUtil.S(p, "note")));
        kit.Phases.Sort((a, b) => b.hp.CompareTo(a.hp));
        if (k.TryGetProperty("attacks", out var at) && at.ValueKind == JsonValueKind.Array)
            foreach (var e in at.EnumerateArray())
            {
                var a = new KitAttack
                {
                    Id = JsonUtil.S(e, "id"), Shape = JsonUtil.S(e, "shape", "strike"), Move = JsonUtil.S(e, "move"), Anim = JsonUtil.S(e, "anim"), Clip = JsonUtil.S(e, "clip"),
                    Combo = JsonUtil.S(e, "combo"), ShotKind = JsonUtil.S(e, "kind"), Note = JsonUtil.S(e, "note"),
                    Wind = JsonUtil.F(e, "wind", -1), Pause = JsonUtil.F(e, "pause", -1), Active = JsonUtil.F(e, "active", -1), Cd = JsonUtil.F(e, "cd"),
                    Dmg = JsonUtil.F(e, "dmg", 1), Knock = JsonUtil.F(e, "knock", -1), Poise = JsonUtil.F(e, "poise", 1), W = JsonUtil.F(e, "w", 1), ComboChance = JsonUtil.F(e, "comboChance", e.TryGetProperty("combo", out _) ? 1f : 0f),
                    Rec = JsonUtil.F(e, "rec", -1), Len = JsonUtil.F(e, "len"), Width = JsonUtil.F(e, "width", 1), Angle = JsonUtil.F(e, "angle", 90), Radius = JsonUtil.F(e, "radius", 1.5f),
                    Inner = JsonUtil.F(e, "inner"), Ahead = JsonUtil.F(e, "ahead"), Speed = JsonUtil.F(e, "speed"), Spread = JsonUtil.F(e, "spread"), H = JsonUtil.F(e, "h", 2.5f),
                    Count = Mathf.Max(1, (int)JsonUtil.F(e, "count", 1)), MinPhase = (int)JsonUtil.F(e, "phase"),
                    Stagger = e.TryGetProperty("stagger", out var st) && st.ValueKind == JsonValueKind.True,
                    Tele = !(e.TryGetProperty("tele", out var te) && te.ValueKind == JsonValueKind.False),
                    NoBlock = e.TryGetProperty("noBlock", out var nb) && nb.ValueKind == JsonValueKind.True,
                };
                if (e.TryGetProperty("range", out var rg) && rg.ValueKind == JsonValueKind.Array && rg.GetArrayLength() >= 2) { a.Min = rg[0].GetSingle(); a.Max = rg[1].GetSingle(); }
                string tint = JsonUtil.S(e, "tint"); if (tint != "") try { a.Tint = Color.FromHtml(tint); } catch { }
                if (a.Id == "") a.Id = "a" + kit.A.Count;
                kit.A.Add(a);
            }
        return kit;
    }

    /// <summary>The kit for this monster: enemies.json "kit", else byType / byModel / byKind, else one made from its old stats
    /// (one blow, a slam circle for slammers, a shot for shooters: the behaviour from before kits).</summary>
    public static MobKit For(string type, EnemyDef d)
    {
        Load();
        string name = d.Kit != "" ? d.Kit : _byType.TryGetValue(type, out var t) ? t : _byModel.TryGetValue(d.Model, out var m) ? m : _byKind.TryGetValue(d.Kind, out var k) ? k : "";
        if (name != "" && _kits!.TryGetValue(name, out var kit)) return kit;
        if (_defaults.TryGetValue(type, out var dk)) return dk;
        dk = new MobKit { Name = "default" };
        if (d.Ranged != null) dk.A.Add(new KitAttack { Id = "shot", Shape = "shot" });
        else if (d.Slam) dk.A.Add(new KitAttack { Id = "slam", Shape = "circle", Radius = Mathf.Max(1.2f, d.Reach * .85f), Ahead = 0, Stagger = true, Knock = 9f });
        else dk.A.Add(new KitAttack { Id = "blow", Shape = "strike", Tele = false });
        return _defaults[type] = dk;
    }
}

/// <summary>
/// Partial: monster attack kits and patterns (data/enemy_attacks.json). Each attack has its own hitbox shape (the old weapon / bite
/// strike, or a ground shape: circle, ring, cone, line, a circle at the target for leaps and ground blasts, or a shot), wind-up,
/// active time, cooldown and range window. The brain picks among the attacks that fit the distance and are off cooldown (the opener
/// first, then weighted at random), chains combos, now and then feints a wind-up or hesitates, and a boss speeds up by phases.
/// Ground shapes are telegraphed on the ground with the exact Hitbox.Area the damage test uses; the shape tracks the monster through
/// the start of the wind-up, then locks (enemyAtk.teleLock of the wind-up left) and the monster commits to it.
/// </summary>
public partial class Enemy
{
    MobKit? _kit; KitAttack? _ka; int _kaI = -1; float[] _kaCd = Array.Empty<float>(); int _kaCombo, _kitPhase; bool _kitOpened, _feint, _areaLock, _leapUp;
    float _phWind = 1f, _phCd = 1f, _kitIdleT;
    Hitbox.Area _area;
    MeshInstance3D? _teleBase, _teleFill; bool _teleOn; int _teleMesh = -1;
    static readonly List<Node3D> _kitTargets = new(4);

    MobKit KitOf()
    {
        if (_kit == null) { _kit = KitDb.For(Type, Def); _kaCd = new float[_kit.A.Count]; }
        return _kit;
    }
    float KS => Mathf.Clamp(_scale, .6f, 2.5f);
    /// <summary>The current attack's wind-up (its own, else the monster's), the boss phase's pace on it.</summary>
    float KaWind => (_ka != null && _ka.Wind >= 0 ? _ka.Wind * Tune.F("enemyAtk.windMul", 1f) : Def.Wind) * _phWind;
    float KaPause => _ka != null && _ka.Pause >= 0 ? _ka.Pause : WindPause;
    float KaActive => _ka != null && _ka.Active > 0 ? _ka.Active : _ka != null && _ka.IsArea ? (_ka.Move == "" ? Tune.F("enemyAtk.areaActive", .12f) : .4f) : ActiveTime;
    bool KaShot => _ka != null ? _ka.IsShot : Def.Ranged != null;

    /// <summary>Farthest distance (to the hero's centre) this attack is chosen at.</summary>
    float KaMax(KitAttack a)
    {
        float s = KS;
        if (a.Max >= 0) return a.IsStrike ? a.Max : a.Max * s;
        switch (a.Shape)
        {
            case "strike": return Def.Reach + .2f;
            case "shot": return Def.Range > 0 ? Def.Range : 18f;
            case "circle": return a.Ahead > 0 ? (a.Ahead + a.Radius * .7f) * s : a.Radius * .85f * s;
            case "ring": return (a.Ahead + a.Radius * .9f) * s;
            case "cone": return a.Len * .85f * s;
            case "line": return a.Len * (a.Move == "charge" ? .9f : .8f) * s;
            case "target": return a.Len * s;
        }
        return Def.Reach + .2f;
    }

    /// <summary>Per tick while hunting: cooldowns run, a boss enters its next phase, the opener comes back after a quiet spell.</summary>
    void KitTick(float dt)
    {
        var k = KitOf();
        for (int i = 0; i < _kaCd.Length; i++) if (_kaCd[i] > 0) _kaCd[i] -= dt;
        if (!Hunting) { _kitIdleT += dt; if (_kitIdleT > 4f) { _kitOpened = false; _kaCombo = 0; } } else _kitIdleT = 0;
        if (k.Phases.Count == 0) return;
        float f = Hp / Mathf.Max(1f, MaxHp);
        if (_kitPhase > 0 && f >= .99f) { _kitPhase = 0; _phWind = _phCd = 1f; }   // healed back (a leash reset): from the top
        while (_kitPhase < k.Phases.Count && f <= k.Phases[_kitPhase].hp)
        {
            var p = k.Phases[_kitPhase]; _kitPhase++; _phWind = p.wind; _phCd = p.cd;
            if (p.note != "") { Ui.Note(Def.N + " " + p.note, new Color(1f, .55f, .35f)); Sfx.Play("roar", .6f); }
            Fx.Burst(GlobalPosition + Vector3.Up * HeightM() * .6f, new Color(1f, .4f, .2f), 24, 6f, .7f, .16f);
        }
    }

    /// <summary>Chasing, ready to attack: picks one (opener first, then weighted among those whose range fits and cooldown is over) and starts its wind-up. False = nothing fits now.</summary>
    bool KitTry(Node3D pl, float dist, bool vReach)
    {
        var k = KitOf(); int sees = 0;   // (line of sight: 0 not looked yet, 1 clear, 2 blocked; no closure, this runs every chase tick)
        if (!_kitOpened && k.Opener != "") { int o = k.Index(k.Opener); if (o >= 0 && KitOk(k, o, pl, dist, vReach, ref sees)) { KitBegin(o); return true; } }
        float sum = 0; for (int i = 0; i < k.A.Count; i++) if (k.A[i].W > 0 && KitOk(k, i, pl, dist, vReach, ref sees)) sum += k.A[i].W;   // (w 0: only as a combo's next step)
        if (sum <= 0) return false;
        float r = GD.Randf() * sum;
        for (int i = 0; i < k.A.Count; i++) if (k.A[i].W > 0 && KitOk(k, i, pl, dist, vReach, ref sees)) { r -= k.A[i].W; if (r <= 0) { KitBegin(i); return true; } }
        return false;
    }
    bool KitOk(MobKit k, int i, Node3D pl, float dist, bool vReach, ref int sees)
    {
        var a = k.A[i];
        if (_kaCd[i] > 0 || a.MinPhase > _kitPhase || dist < a.Min * KS || dist > KaMax(a)) return false;
        if (a.IsShot || a.Shape == "target") { if (sees == 0) sees = !FromDungeon || dist <= 3f || ChaseSees(pl) ? 1 : 2; return sees == 1; }
        return vReach;
    }

    void KitBegin(int i)
    {
        var k = KitOf(); _kaI = i; _ka = k.A[i]; if (i < _kaCd.Length) _kaCd[i] = _ka.Cd * _phCd;
        _kitOpened = true; _areaLock = false; _leapUp = false;
        _feint = _kaCombo == 0 && !_ka.IsShot && k.Feint > 0 && GD.Randf() < k.Feint;
        _state = State.Wind; _timer = WindTotal; _swingSerial++;
        Telegraph();
    }

    /// <summary>The shape from where the monster stands and faces now (a leap or ground blast: at the hero, as far as it reaches).</summary>
    void KitArea(Node3D? pl)
    {
        var a = _ka; if (a == null || !a.IsArea) { _area.Kind = Hitbox.AreaKind.None; return; }
        float s = KS; var fw = new Vector3(-Mathf.Sin(_yaw), 0, -Mathf.Cos(_yaw)); var o = GlobalPosition;
        _area = new Hitbox.Area { Fw = fw, O = o, H = a.H * Mathf.Max(1f, s) };
        switch (a.Shape)
        {
            case "circle": _area.Kind = Hitbox.AreaKind.Circle; _area.R = a.Radius * s; _area.O = o + fw * a.Ahead * s; break;
            case "ring": _area.Kind = Hitbox.AreaKind.Ring; _area.R = a.Radius * s; _area.Inner = Mathf.Min(a.Inner, a.Radius * .95f) * s; _area.O = o + fw * a.Ahead * s; break;
            case "cone": _area.Kind = Hitbox.AreaKind.Cone; _area.R = a.Len * s; _area.Half = Mathf.DegToRad(Mathf.Clamp(a.Angle, 5f, 360f) * .5f); break;
            case "line": _area.Kind = Hitbox.AreaKind.Line; _area.Len = a.Len * s; _area.W = a.Width * s; break;
            case "target":
            {
                _area.Kind = Hitbox.AreaKind.Circle; _area.R = a.Radius * s;
                var t = pl != null && IsInstanceValid(pl) ? pl.GlobalPosition : o + fw * a.Len * s;
                var d = t - o; d.Y = 0; float len = d.Length(), m = Mathf.Min(len, a.Len * s);
                _area.O = o + (len > .01f ? d / len * m : fw * m); _area.O.Y = t.Y;
                if (len > .01f) _area.Fw = d / len;
                break;
            }
            default: _area.Kind = Hitbox.AreaKind.None; break;
        }
    }

    /// <summary>Wind-up tick: the shape follows the monster, then locks; a feint is called off half way. True = it left the wind-up.</summary>
    bool KitWindTick(Node3D? pl)
    {
        float wt = Mathf.Max(.01f, WindTotal), k = 1f - Mathf.Clamp(_timer / wt, 0, 1);
        if (_feint && k >= Tune.F("enemyAtk.feintAt", .5f))
        {   // the fake: it stops short, the hero who rolled wasted it
            _feint = false; ClearTele(); _blowHold = 99f; if (_av != null) _av.PlayRecovery("recA", .35f);
            _state = State.Recover; _timer = Tune.F("enemyAtk.feintRecover", .35f); _ka = null; return true;
        }
        if (_ka != null && _ka.IsArea)
        {
            if (!_areaLock) { KitArea(pl); if (k >= 1f - Tune.F("enemyAtk.teleLock", .4f)) _areaLock = true; }
            TeleSet(k);
        }
        return false;
    }
    /// <summary>While the wind-up's shape is locked the monster has committed: it no longer turns.</summary>
    bool KitCommitted => _ka != null && _ka.IsArea && _areaLock;

    /// <summary>The live part of a ground attack: a charge dashes along its line (striking what it passes), a leap flies to its circle
    /// and lands on it, the others strike their shape at once. Every hero (and the pet it fights) is struck at most once.</summary>
    void KitStrikeTick(Node3D? target, ref Vector3 move, ref Vector3 v, float dt)
    {
        var a = _ka!; float act = Mathf.Max(.05f, KaActive), k = 1f - _timer / act;
        var area = _area; bool live = true;
        if (a.Move == "charge")
        {
            move = _area.Fw * (_area.Len / act);
            area.Len = Mathf.Clamp((GlobalPosition - _area.O).Dot(_area.Fw) + Def.R * _scale + .3f, .6f, _area.Len);   // only the part run so far
        }
        else if (a.Move == "leap")
        {
            if (!_leapUp) { _leapUp = true; v.Y = _gravity * act * .5f; }
            var d = _area.O - GlobalPosition; d.Y = 0;
            move = d.LimitLength(25f * Mathf.Max(.05f, _timer)) / Mathf.Max(.05f, _timer);
            live = k >= .8f;   // the landing
        }
        TeleSet(1f);
        area.Debug(new Color(1f, .3f, .15f));
        if (Puppet || !live) return;
        _kitTargets.Clear();
        if (target != null && IsInstanceValid(target)) _kitTargets.Add(target);
        if (Player.Instance is { } me && me != target && me.GlobalPosition.DistanceSquaredTo(area.O) < 900f) _kitTargets.Add(me);
        foreach (var t in _kitTargets)
        {
            if (_stHit.Contains(t.GetInstanceId()) || t is not IDamageable dm || dm.Dead) continue;
            var body = t is Player p ? p.HurtBody() : new Hitbox.Body(t.GlobalPosition, Tune.F("hitbox.petHeight", 1f), Tune.F("hitbox.petRadius", .45f));
            if (!area.Hits(body, out var at)) continue;
            // a clear line to it: from the monster for its own shapes, from the shape's middle for one laid at the hero (a leap, a blast)
            var o = area.O; if (new Vector2(o.X - GlobalPosition.X, o.Z - GlobalPosition.Z).LengthSquared() < 1.5f ? !StrikeSees(at) : !Hitbox.BlockClear(o + Vector3.Up * .4f, at)) continue;
            if (t is Player hero && hero.IFrames)
            {
                if (!_stDodged) { _stDodged = true; StrikesDodged++; hero.Dodged(this); }
                if (Tune.F("roll.dodgeWholeStrike", 1) > .5f) _stHit.Add(t.GetInstanceId());
                continue;
            }
            if (_stHit.Count == 0) StrikesHit++;
            _stHit.Add(t.GetInstanceId());
            float kn = a.Knock >= 0 ? a.Knock : a.Stagger ? 9f : 4f;
            dm.TakeHit(OnHit(new HitInfo { Damage = Damage * a.Dmg, From = a.Move == "" ? area.O : GlobalPosition, Knock = kn, Stagger = a.Stagger, NoBlock = a.NoBlock, Attacker = this, Poise = PoiseDamage() * a.Poise, At = at }));
            if (t is Player && a.Stagger) Player.Instance?.Rig?.Shake(.2f);
        }
        if (a.Stagger && !_kitImpact) { _kitImpact = true; KitImpactFx(area); }
    }
    bool _kitImpact;
    void KitImpactFx(Hitbox.Area area)
    {
        var at = area.Kind == Hitbox.AreaKind.Line ? area.O + area.Fw * area.Len * .5f : area.O;
        Fx.Dust(at, Mathf.Clamp(area.R > 0 ? area.R * .5f : area.Len * .3f, .8f, 3f));
        BlockFx.Enemy(at + Vector3.Up * .2f, area.Kind == Hitbox.AreaKind.Line ? area.W : area.R, Damage, Def.Boss);
    }

    /// <summary>The end of the wind-up for a ground attack: the strike goes live on the locked shape.</summary>
    void KitStrikeBegin(Node3D? pl)
    {
        if (!_areaLock) { KitArea(pl); _areaLock = true; }
        _state = State.Strike; _timer = KaActive; _stHas = false; _stDodged = false; _stHit.Clear(); _kitImpact = false; StrikesBegun++;
    }

    /// <summary>A shot attack: count projectiles fanned over spread degrees at the hero (a shot at a pet lands on it directly).</summary>
    void KitShoot(Node3D pl)
    {
        var a = _ka; string kind = a != null && a.ShotKind != "" ? a.ShotKind : Def.Ranged == "arrow" ? "arrow" : "ebolt";
        float speed = a != null && a.Speed > 0 ? a.Speed : kind == "arrow" ? 26f : 18f, dmg = Damage * (a?.Dmg ?? 1f);
        int n = a?.Count ?? 1; float spread = Mathf.DegToRad(a?.Spread ?? 0f);
        var from = GlobalPosition + new Vector3(0, Mathf.Clamp(1.4f * _scale, .4f, 5f), 0); var to = pl.GlobalPosition + new Vector3(0, 1.1f, 0);
        var dir = (to - from).Normalized();
        if (Tune.F("enemyAtk.needSight", 1) > .5f && (Hitbox.SolidBlock(from) || !Hitbox.BlockClear(from, to, .1f, .6f))) return;   // inside blocks or a wall of blocks between: no shot
        for (int i = 0; i < n; i++)
        {
            float ang = n > 1 ? (i - (n - 1) * .5f) * spread : 0f;
            var d = ang != 0 ? dir.Rotated(Vector3.Up, ang) : dir;
            var pr = Projectile.Spawn(kind, 'e', from, d * speed, dmg, 3f, tint: a?.Tint); pr.Source = this;
        }
        if (pl is Pet shotPet) shotPet.TakeHit(OnHit(new HitInfo { Damage = dmg, From = GlobalPosition, Knock = 2f, IsProjectile = true, Attacker = this }));
        Sfx.Play(kind == "arrow" ? "swing" : "zap", 0.6f);
    }

    /// <summary>After a blow or shot: the combo's next attack straight away (if its chance comes up and the hero is near enough), else recover.</summary>
    void KitAfter()
    {
        var a = _ka; ClearTele();
        var pl = _hero; float dist = 999f;
        if (pl != null && IsInstanceValid(pl) && pl is IDamageable pd && !pd.Dead) { var d = pl.GlobalPosition - GlobalPosition; d.Y = 0; dist = d.Length(); }
        if (a != null && a.Combo != "" && _kaCombo < 4 && dist < 900f && GD.Randf() < a.ComboChance)
        {
            var k = KitOf(); int j = k.Index(a.Combo);
            if (j >= 0 && dist <= KaMax(k.A[j]) * 1.35f + .5f) { _kaCombo++; KitBegin(j); return; }
        }
        _kaCombo = 0;
        _state = State.Recover; _timer = (a != null && a.Rec >= 0 ? a.Rec : Def.Cd * .6f) * _phCd;
    }
    /// <summary>Recovered: the pause before the next attack, now and then a longer hesitation (kit pause).</summary>
    float KitNextGap() { var k = KitOf(); float t = Def.Cd * .4f * _phCd; if (k.PauseChance > 0 && GD.Randf() < k.PauseChance) t += k.PauseTime; return t; }

    // ------------------------------------------------------------------ the ground telegraph
    static readonly Dictionary<int, ArrayMesh> _teleMeshes = new();
    static Material TeleMat => MatCache.Get("enemy.teleShape", () => new StandardMaterial3D
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, VertexColorUseAsAlbedo = true,
        AlbedoColor = new Color(1f, .2f, .07f, .9f), CullMode = BaseMaterial3D.CullModeEnum.Disabled, RenderPriority = 1,
    });

    /// <summary>Shows the current attack's shape: the faint full shape with a bright edge, and a fill growing to it as the blow nears (k 0..1).</summary>
    void TeleSet(float k)
    {
        var a = _ka; if (a == null || !a.Tele || _area.Kind == Hitbox.AreaKind.None || Tune.F("monsters.telegraphRing", 1) <= 0) return;
        if (_teleBase == null || !IsInstanceValid(_teleBase))
        {
            _teleBase = new MeshInstance3D { Name = "TeleBase", TopLevel = true, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, MaterialOverride = TeleMat };
            _teleFill = new MeshInstance3D { Name = "TeleFill", TopLevel = true, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, MaterialOverride = TeleMat };
            AddChild(_teleBase); AddChild(_teleFill); _teleMesh = -1;
        }
        int key = TeleKey(); if (key != _teleMesh) { _teleMesh = key; var m = TeleMesh(key); _teleBase.Mesh = m; _teleFill!.Mesh = m; }
        float yaw = Util.YawTo(_area.Fw.X, _area.Fw.Z), lift = Tune.F("enemyAtk.teleLift", .09f);
        Vector3 full = _area.Kind switch { Hitbox.AreaKind.Line => new Vector3(_area.W, 1, _area.Len), _ => new Vector3(_area.R, 1, _area.R) };
        float g = Mathf.Clamp(k, 0, 1); g = g * g * (3f - 2f * g);
        Vector3 fill = _area.Kind switch { Hitbox.AreaKind.Line => new Vector3(_area.W, 1, _area.Len * g), Hitbox.AreaKind.Ring => full, _ => new Vector3(_area.R * g, 1, _area.R * g) };
        var basis = new Basis(Vector3.Up, yaw);
        var o = _area.O + Vector3.Up * lift;
        _teleBase.GlobalTransform = new Transform3D(basis * Basis.FromScale(full), o);
        _teleFill!.GlobalTransform = new Transform3D(basis * Basis.FromScale(new Vector3(Mathf.Max(.001f, fill.X), 1, Mathf.Max(.001f, fill.Z))), o + Vector3.Up * .01f);
        _teleBase.Transparency = Tune.F("enemyAtk.teleBaseFade", .55f);
        _teleFill.Transparency = Mathf.Lerp(Tune.F("enemyAtk.teleFillFrom", .85f), Tune.F("enemyAtk.teleFillTo", .35f), g);
        if (!_teleOn) { _teleOn = true; _teleBase.Visible = true; _teleFill.Visible = true; }
    }
    int TeleKey() => _area.Kind switch
    {
        Hitbox.AreaKind.Cone => 1000 + Mathf.Clamp(Mathf.RoundToInt(Mathf.RadToDeg(_area.Half * 2f) / 5f) * 5, 5, 360),
        Hitbox.AreaKind.Ring => 2000 + Mathf.Clamp(Mathf.RoundToInt(_area.Inner / Mathf.Max(.01f, _area.R) * 20f), 0, 19),
        Hitbox.AreaKind.Line => 3000,
        _ => 0,
    };
    /// <summary>Unit shapes on the ground plane facing -Z, made once each: vertex alpha low inside and full at the edge (a bright rim).</summary>
    static ArrayMesh TeleMesh(int key)
    {
        if (_teleMeshes.TryGetValue(key, out var have)) return have;
        var st = new SurfaceTool(); st.Begin(Mesh.PrimitiveType.Triangles);
        const float In = .25f, Mid = .38f;
        void V(float x, float z, float a) { st.SetColor(new Color(1, 1, 1, a)); st.AddVertex(new Vector3(x, 0, z)); }
        void Tri(float x0, float z0, float a0, float x1, float z1, float a1, float x2, float z2, float a2) { V(x0, z0, a0); V(x1, z1, a1); V(x2, z2, a2); }
        void Band(float r0, float r1, float al0, float al1, float t0, float t1, int n)
        {   // an arc band between radii r0 and r1, angles t0..t1 (0 = -Z)
            for (int i = 0; i < n; i++)
            {
                float a = Mathf.Lerp(t0, t1, i / (float)n), b = Mathf.Lerp(t0, t1, (i + 1) / (float)n);
                float ax = -Mathf.Sin(a), az = -Mathf.Cos(a), bx = -Mathf.Sin(b), bz = -Mathf.Cos(b);
                if (r0 <= 0.0001f) { Tri(0, 0, al0, ax * r1, az * r1, al1, bx * r1, bz * r1, al1); continue; }
                Tri(ax * r0, az * r0, al0, ax * r1, az * r1, al1, bx * r1, bz * r1, al1);
                Tri(ax * r0, az * r0, al0, bx * r1, bz * r1, al1, bx * r0, bz * r0, al0);
            }
        }
        if (key == 3000)
        {   // a line: x -0.5..0.5, z 0..-1, the sides and the far end bright
            float[] xs = { -.5f, -.44f, .44f, .5f }, zs = { 0f, -.05f, -.93f, -1f }, ax = { 1f, Mid, Mid, 1f }, az = { .55f, In, Mid, 1f };
            for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++)
                {
                    float a00 = Mathf.Max(ax[i], az[j]), a10 = Mathf.Max(ax[i + 1], az[j]), a11 = Mathf.Max(ax[i + 1], az[j + 1]), a01 = Mathf.Max(ax[i], az[j + 1]);
                    Tri(xs[i], zs[j], a00, xs[i + 1], zs[j], a10, xs[i + 1], zs[j + 1], a11);
                    Tri(xs[i], zs[j], a00, xs[i + 1], zs[j + 1], a11, xs[i], zs[j + 1], a01);
                }
        }
        else if (key >= 2000)
        {   // a ring: bright at both edges
            float inner = (key - 2000) / 20f, w = 1f - inner, e = Mathf.Min(.06f, w * .25f);
            Band(inner, inner + e, 1f, Mid, 0, Mathf.Tau, 48); Band(inner + e, 1f - e, Mid, Mid, 0, Mathf.Tau, 48); Band(1f - e, 1f, Mid, 1f, 0, Mathf.Tau, 48);
        }
        else if (key >= 1000)
        {   // a cone (a pie slice) of the given angle, apex at the origin
            float half = Mathf.DegToRad(key - 1000) * .5f; int n = Mathf.Clamp(Mathf.CeilToInt((key - 1000) / 7.5f), 4, 48);
            Band(0, .93f, In, Mid, -half, half, n); Band(.93f, 1f, Mid, 1f, -half, half, n);
            if (key - 1000 < 360)
            {   // bright straight sides (thin slivers just inside each edge)
                float e = Mathf.Min(.035f, half * .2f);
                Band(0, 1f, 1f, 1f, half - e, half, 1); Band(0, 1f, 1f, 1f, -half, -half + e, 1);
            }
        }
        else { Band(0, .93f, In, Mid, 0, Mathf.Tau, 48); Band(.93f, 1f, Mid, 1f, 0, Mathf.Tau, 48); }   // a disc
        var mesh = st.Commit();
        return _teleMeshes[key] = mesh;
    }

    /// <summary>The model clip for the current attack (its "clip", found by name on this model once), else the model's attack clip.</summary>
    static readonly Dictionary<string, string> _kaClips = new();
    string KaModelClip()
    {
        var a = _ka; if (a == null || a.Clip == "" || _mdlAp == null) return _aAtk;
        if (ReferenceEquals(a, _kaClipFor)) return _kaClipName;   // (resolved for this attack already: no string built per frame)
        string key = Def.Model + "|" + a.Clip;
        if (!_kaClips.TryGetValue(key, out var n))
        {
            n = "";
            foreach (var x in _mdlAp.GetAnimationList()) { string s = x.ToString(), bare = s.Contains('|') ? s[(s.LastIndexOf('|') + 1)..] : s; if (bare.Equals(a.Clip, StringComparison.OrdinalIgnoreCase)) { n = s; break; } if (n == "" && bare.Contains(a.Clip, StringComparison.OrdinalIgnoreCase)) n = s; }
            _kaClips[key] = n;
        }
        _kaClipFor = a; return _kaClipName = n != "" ? n : _aAtk;
    }
    KitAttack? _kaClipFor; string _kaClipName = "";
    /// <summary>The character-model attack animation for the current attack: its "anim", else the weapon's list (Avatar.FoeAttack).</summary>
    string KaAvatarAnim() => _ka != null && _ka.Anim != "" ? _ka.Anim : _ka != null && _ka.IsShot && Def.Ranged == null ? "castSlam" : Avatar.FoeAttack(Type, Def.Slam, _swing);
}

/// <summary>
/// The weapon grip of an armed monster drawn with its own animated model (Skeleton Warrior: the model's clips are unarmed, so its sword
/// hung at the ground and its attack read as a punch). Laid over the clips: the sword forearm is raised to hold the blade forward like
/// the hero's guard, and through a blow the arm rises over the head in the wind-up and chops down through the strike.
/// Bones and angles: data/enemy_attacks.json grips.&lt;model&gt; (upper, fore, grip, raise, strike, foreRaise).
/// </summary>
public partial class EnemyGrip : SkeletonModifier3D
{
    public Enemy? E; public string Upper = "arm_r1", Fore = "arm_r2";
    public float Grip = 70f, Raise = 160f, StrikeTo = 30f, ForeRaise = 20f;
    int _u = -2, _f = -2; float _ua, _fa, _chk;

    public override void _ProcessModificationWithDelta(double delta)
    {
        var sk = GetSkeleton(); if (sk == null) return;
        float dt = Mathf.Clamp((float)delta, .0001f, .1f);
        _chk -= dt; if (_chk <= 0 || E == null || !IsInstanceValid(E)) { _chk = 1f; E = null; for (Node? n = GetParent(); n != null; n = n.GetParent()) if (n is Enemy en) { E = en; break; } }
        if (E == null) return;
        if (_u == -2) { _u = sk.FindBone(Upper); _f = sk.FindBone(Fore); }
        if (_f < 0) return;
        E.GripGoal(out float up, out float fore, out float rate, Grip, Raise, StrikeTo, ForeRaise);
        float k = 1f - Mathf.Exp(-rate * dt); _ua = Mathf.Lerp(_ua, up, k); _fa = Mathf.Lerp(_fa, fore, k);
        if (Mathf.Abs(_ua) < .2f && Mathf.Abs(_fa) < .2f) return;
        // the monster's own right axis in skeleton space: a positive turn about it lifts a hanging arm forward
        var ax = (sk.GlobalTransform.Basis.Inverse() * E.GlobalTransform.Basis.X).Normalized(); if (ax.LengthSquared() < .5f) return;
        if (_u >= 0 && Mathf.Abs(_ua) > .2f) Turn(sk, _u, new Quaternion(ax, Mathf.DegToRad(_ua)));
        if (Mathf.Abs(_fa) > .2f) Turn(sk, _f, new Quaternion(ax, Mathf.DegToRad(_fa)));
    }
    static void Turn(Skeleton3D sk, int b, Quaternion q)
    {
        int par = sk.GetBoneParent(b); var pg = par >= 0 ? sk.GetBoneGlobalPose(par).Basis.Orthonormalized() : Basis.Identity;
        var g = sk.GetBoneGlobalPose(b).Basis.Orthonormalized();
        sk.SetBonePoseRotation(b, (pg.Inverse() * (new Basis(q) * g)).GetRotationQuaternion().Normalized());
    }
}

public partial class Enemy
{
    /// <summary>EnemyGrip: the arm angles wanted now (degrees, forward positive) and how fast to get there.</summary>
    public void GripGoal(out float up, out float fore, out float rate, float grip, float raise, float strikeTo, float foreRaise)
    {
        rate = 14f;
        switch (_state)
        {
            case State.Dead: case State.Sleep: case State.Stagger: up = 0; fore = 0; rate = 8f; return;
            case State.Wind:
            {
                if (KaShot) { up = raise * .7f; fore = foreRaise; return; }
                float k = 1f - Mathf.Clamp(_timer / Mathf.Max(.01f, WindTotal), 0, 1); k = Mathf.Min(1f, k * 1.6f);
                up = raise * k * (2f - k); fore = Mathf.Lerp(grip, foreRaise, k); rate = 16f; return;
            }
            case State.Strike:
            {
                float k = 1f - Mathf.Clamp(_timer / Mathf.Max(.01f, KaActive), 0, 1);
                up = Mathf.Lerp(raise, strikeTo, Mathf.Min(1f, k * 2.5f)); fore = Mathf.Lerp(foreRaise, grip * .6f, k); rate = 40f; return;
            }
            default: up = 0; fore = grip; return;
        }
    }
    void AddGrip()
    {
        if (_mdl == null || Def.Weapon == "" || Def.Weapon == "bow") return;
        var sk = _mdl.FindChild("Skeleton3D", true, false) as Skeleton3D; if (sk == null || sk.GetNodeOrNull("EnemyGrip") != null) return;
        var g = new EnemyGrip { Name = "EnemyGrip", E = this };
        if (KitDb.Grip(Def.Model) is { } c)
        {
            if (c.Off) return;
            g.Upper = c.Upper; g.Fore = c.Fore; g.Grip = c.Grip; g.Raise = c.Raise; g.StrikeTo = c.Strike; g.ForeRaise = c.ForeRaise;
        }
        sk.AddChild(g);
    }
}
