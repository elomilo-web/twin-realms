using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// Whole-body attack choreography, data (data/choreo.json): each attack animation id maps to a body move (step, lunge, sweep, spin,
/// rise, slam, dash), the way the hips coil first, how far the swing carries the body, its push and launch. Loaded once; the lookup is
/// made once per swing (Player.ChNow), nothing per frame.
/// </summary>
public static class Choreo
{
    public enum Move { None, Step, Lunge, Sweep, Spin, Rise, Slam, Dash }
    public sealed class Def { public Move Move = Move.Step; public float Side = 1f, Travel, Knock = 1f, Up, Amp = 1f; }
    static readonly Dictionary<string, Def> _by = new();
    static Def _def = new(), _fin = new() { Move = Move.Dash, Travel = 1.6f, Knock = 1.4f };
    public static readonly Def None = new() { Move = Move.None, Knock = 1f };
    static float _on = 1f; static bool _loaded;
    static readonly float[] _famAmp = { 1f, .85f, 1.1f, 1.15f, .45f }, _famTravel = { 1f, 1.1f, 1f, .9f, 0f };
    static readonly string[] _famKeys = { "oneHand", "twoHand", "light", "unarmed", "ranged" };

    public static void Reset() { _loaded = false; _by.Clear(); }
    static Move Parse(string s) => s switch
    {
        "none" => Move.None, "lunge" => Move.Lunge, "sweep" => Move.Sweep, "spin" => Move.Spin, "rise" => Move.Rise,
        "slam" => Move.Slam, "dash" => Move.Dash, _ => Move.Step,
    };
    static Def Read(System.Text.Json.JsonElement e, Def? fb = null) => new()
    {
        Move = Parse(JsonUtil.S(e, "move", "step")), Side = JsonUtil.F(e, "side", fb?.Side ?? 1f), Travel = JsonUtil.F(e, "travel", fb?.Travel ?? 0f),
        Knock = JsonUtil.F(e, "knock", fb?.Knock ?? 1f), Up = JsonUtil.F(e, "up", 0f), Amp = JsonUtil.F(e, "amp", 1f),
    };
    static void Load()
    {
        if (_loaded) return; _loaded = true; _by.Clear();
        try
        {
            using var doc = JsonUtil.Load("res://data/choreo.json"); var r = doc.RootElement;
            _on = JsonUtil.F(r, "on", 1f);
            if (r.TryGetProperty("default", out var d)) _def = Read(d);
            if (r.TryGetProperty("finisher", out var f)) _fin = Read(f);
            if (r.TryGetProperty("anims", out var a)) foreach (var p in a.EnumerateObject()) if (!p.Name.StartsWith("_")) _by[p.Name] = Read(p.Value);
            if (r.TryGetProperty("family", out var fam))
                for (int i = 0; i < _famKeys.Length; i++)
                    if (fam.TryGetProperty(_famKeys[i], out var fe)) { _famAmp[i] = JsonUtil.F(fe, "amp", _famAmp[i]); _famTravel[i] = JsonUtil.F(fe, "travel", _famTravel[i]); }
        }
        catch (System.Exception ex) { GD.PushWarning("choreo.json: " + ex.Message); }
    }
    /// <summary>The move of a swing playing this animation (a finisher step with no entry of its own dashes).</summary>
    public static Def For(string anim, bool finisher)
    {
        Load(); if (_on < .5f) return None;
        if (anim != "" && _by.TryGetValue(anim, out var d)) return d;
        return finisher ? _fin : _def;
    }
    static int Fam(WeaponDef w) => w.Ranged ? 4 : w.Id == "unarmed" ? 3 : w.Hands > 1 ? 1 : w.Light ? 2 : 0;
    public static float FamilyAmp(WeaponDef w) { Load(); return _famAmp[Fam(w)]; }
    public static float FamilyTravel(WeaponDef w) { Load(); return _famTravel[Fam(w)]; }
}

public partial class Player
{
    // ------------------------------------------------------------------ choreography of the current swing
    Choreo.Def _ch = Choreo.None; int _chSerial = -1;
    /// <summary>This swing's body move (resolved once per swing).</summary>
    Choreo.Def ChNow()
    {
        if (_chSerial == _atkSerial) return _ch;
        _chSerial = _atkSerial;
        _ch = _atk == null || _atkSkill != null || _aerial ? Choreo.None : Choreo.For(_step?.Anim ?? "", _atk.Finisher || _atkPower);
        return _ch;
    }
    /// <summary>HeroPose inputs for the whole-body layer: the swing's progress, impact point, move, coil side and size.</summary>
    void ChoreoLayer(HeroPose pl)
    {
        if (_gcOn && _atkT <= 0) { _gcOn = false; _gcVel = Vector3.Zero; }   // the swing was cut short (a stagger, a dodge)
        var ch = _atkT > 0 && _atkDur > 0 && _atk != null && IsOnFloor() ? ChNow() : Choreo.None;
        if (ch.Move == Choreo.Move.None && !_gcOn) { pl.AtkU = -1f; pl.AtkDash = false; return; }
        pl.AtkU = ch.Move == Choreo.Move.None ? -1f : 1f - _atkT / _atkDur;
        pl.AtkHit = _atk!.Hit; pl.AtkSide = ch.Side * (OffNow ? -1f : 1f);
        pl.AtkAmp = ch.Amp * Choreo.FamilyAmp(W) * (_atkPower ? Tune.F("choreo.powerAmp", 1.15f) : 1f);
        // a step whose data already spins the whole hero (attacks.json spin) does not spin the body again
        pl.AtkMove = (int)(ch.Move == Choreo.Move.Spin && _atk.Spin != 0 ? Choreo.Move.Sweep : ch.Move);
        pl.AtkDash = _gcOn;
    }

    // ------------------------------------------------------------------ gap closer: the dash-strike
    // 2026-12-06 (the owner: anime fighting, gap closers): a melee attack pressed with the foe 3-8 m away (gap.min .. gap.max from its edge;
    // the locked foe first, else the aimed one, else the nearest in front of the view) becomes a dash: the hero shoots in low and fast with
    // after-images and speed lines, the swing held at its start, then strikes on arrival; the first contact gets a short slow-motion.
    bool _gcOn, _gcHit; float _gcT; Enemy? _gcTgt; Vector3 _gcVel;

    // ------------------------------------------------------------------ the swing follows where the player points
    // 2026-12-06 (the owner: "attacking and turning direction should change the trajectory of the attack where the player is pointing"):
    // a swing faces the locked foe; without a lock, the held move direction, else the camera. The aim assist (a foe in front picked by
    // TryAttack, or the auto target) only counts while it lies within attack.assistCone degrees of that; and through the wind-up, up to
    // the blade's active frame, the hero keeps turning toward it (attack.steerRate), the blade hitbox with the body.
    /// <summary>Where the player points now (yaw): the locked foe, else the held move direction (camera-relative), else the camera.</summary>
    float PointYaw()
    {
        if (Targeting.Current is { } lk && IsInstanceValid(lk) && !lk.Dead) { var d = lk.GlobalPosition - GlobalPosition; return Util.YawTo(d.X, d.Z); }
        float camYaw = Rig?.Yaw ?? _modelYaw;
        bool captured = Input.MouseMode == Input.MouseModeEnum.Captured || BotKeys;
        var input = captured ? Input.GetVector(Inputs.Left, Inputs.Right, Inputs.Forward, Inputs.Back) : Vector2.Zero;
        if (input.LengthSquared() > .04f) { var d = new Vector3(input.X, 0, input.Y).Rotated(Vector3.Up, camYaw); return Util.YawTo(d.X, d.Z); }
        return camYaw;
    }
    bool InAssistCone(Enemy? e, float yaw)
    {
        if (e == null || !IsInstanceValid(e) || e.Dead) return false;
        var d = e.GlobalPosition - GlobalPosition; return Mathf.Abs(Util.AngDiff(yaw, Util.YawTo(d.X, d.Z))) <= Mathf.DegToRad(Tune.F("attack.assistCone", 50f));
    }
    /// <summary>At the swing's start (after TryAttack picked a facing): an assist target off to the side of where the player points is dropped.</summary>
    void SteerBegin()
    {
        if (_atk == null || _atkSkill != null || Ranged || _aerial || _critTgt != null || Targeting.Current != null || Tune.F("attack.steer", 1) < .5f) return;
        float want = PointYaw();
        if (_magnet != null && InAssistCone(_magnet, want)) return;   // the foe in front: aim assist stays
        _magnet = null; _modelYaw = _spinBase = want;
    }
    /// <summary>Each frame of the wind-up (up to the active frame): the body keeps turning to where the player points.</summary>
    void SteerTick(float dt)
    {
        if (_atk == null || _atkDur <= 0 || _atkT <= 0 || _atkSkill != null || Ranged || _aerial || _gcOn || _critTgt != null || Tune.F("attack.steer", 1) < .5f) return;
        ActiveWindow(_atk, out float s0, out _); if (1f - _atkT / _atkDur >= s0) return;   // from the active frame on, the cut is committed
        float want = PointYaw();
        if (Targeting.Current != null && _magnet == Targeting.Current) return;   // locked: the step-in faces it (Magnet)
        if (Targeting.Current == null && _magnet != null) { if (InAssistCone(_magnet, want)) return; _magnet = null; }
        float y = Mathf.LerpAngle(_modelYaw, want, 1f - Mathf.Exp(-Tune.F("attack.steerRate", 14f) * dt));
        if (_atk.Spin != 0) { _spinBase += Util.AngDiff(_modelYaw, y); return; }   // a spinning step: its base turns, the spin rides on it
        _modelYaw = _spinBase = y;
    }
    /// <summary>At the start of a melee attack (TryAttack, via AerialBegin): turn it into a dash-strike when the foe is in the gap range.</summary>
    void GapBegin()
    {
        _gcOn = false; _gcHit = false; _gcVel = Vector3.Zero; _gcTgt = null;
        if (Tune.F("gap.on", 1) < .5f || _aerial || _atk == null || _atkSkill != null || Ranged || _critTgt != null || !IsOnFloor() || Mounted || Swimming || Flying) return;
        float min = Tune.F("gap.min", 3f), max = Tune.F("gap.max", 8f);
        Enemy? t = Targeting.Current is { } lk && IsInstanceValid(lk) && !lk.Dead ? lk : null;
        if (t == null && Targeting.Aim is { } am && IsInstanceValid(am) && !am.Dead && InAssistCone(am, PointYaw())) t = am;
        if (t == null)
        {   // nothing aimed: the nearest foe within the gap in front of the view
            float camYaw = Rig?.Yaw ?? _modelYaw, best = max, cone = Mathf.DegToRad(Tune.F("gap.cone", 35f));
            foreach (var e in Enemy.All)
            {
                if (e == null || e.Dead || !e.Active) continue;
                var d = e.GlobalPosition - GlobalPosition; d.Y = 0; float edge = d.Length() - e.Def.R * e.ScaleF();
                if (edge < min || edge > best || Mathf.Abs(Util.AngDiff(camYaw, Util.YawTo(d.X, d.Z))) > cone) continue;
                best = edge; t = e;
            }
        }
        if (t == null) return;
        var dt = t.GlobalPosition - GlobalPosition; float dy = dt.Y; dt.Y = 0; float ed = dt.Length() - t.Def.R * t.ScaleF();
        if (ed < min || ed > max || Mathf.Abs(dy) > Tune.F("gap.maxRise", 1.5f) || !Melee.Reaches(StandY, HeroHeight, t.GlobalPosition.Y, t.HeightM())) return;
        _gcOn = true; _gcTgt = t; _gcT = 0; _magnet = null;   // (no step-in while dashing: it would cap the run at hitbox.magnetSpeed; back on arrival)
        _modelYaw = _spinBase = Util.YawTo(dt.X, dt.Z);
        _comboT = Mathf.Max(_comboT, _stepTotal + Tune.F("gap.maxTime", .45f) + Tune.F("player.chainWindow", 1.3f));
        if (_av != null) AfterImage.Trail(_av, Tune.F("gap.maxTime", .45f), (int)Tune.F("gap.ghosts", 5));
        Fx.Dust(GlobalPosition, .5f); Sfx.Play("swing", .9f, .75f);
        CombatCine.Lines(Tune.F("gap.lines", .8f), Tune.F("gap.maxTime", .45f) + .1f);
    }
    /// <summary>One physics frame of the dash (from AerialHold): true holds the swing at its start while the body closes in.</summary>
    bool GapHold(float dt)
    {
        if (!_gcOn) return false;
        _gcT += dt; var t = _gcTgt;
        if (t == null || !IsInstanceValid(t) || t.Dead || _gcT > Tune.F("gap.maxTime", .45f)) { GapEnd(); return false; }
        var d = t.GlobalPosition - GlobalPosition; d.Y = 0; float len = d.Length(), edge = len - t.Def.R * t.ScaleF();
        float left = edge - MeasureGap() - Tune.F("gap.stopPad", .15f);
        if (left <= 0 || len < .01f) { GapEnd(); return false; }
        var dir = d / len; float sp = Mathf.Min(Tune.F("gap.speed", 22f), left / Mathf.Max(dt, .001f));
        _gcVel = dir * sp; _modelYaw = _spinBase = Util.YawTo(d.X, d.Z);
        _av?.HitPause(.05f, 0f);   // the model waits at the start of its swing; the body pose leans into the dash (HeroPose.Choreo)
        return true;
    }
    void GapEnd()
    {
        if (!_gcOn) return; _gcOn = false; _gcHit = true; _gcVel = Vector3.Zero;
        if (_gcTgt != null && IsInstanceValid(_gcTgt) && !_gcTgt.Dead) _magnet = _gcTgt;
        Fx.Dust(GlobalPosition, .45f);
    }

    // ------------------------------------------------------------------ knockback and the cinematic finisher
    /// <summary>The push and launch of this swing's hit (data: choreo knock / up, game.knock.*).</summary>
    void KnockShape(HitInfo hi, Enemy e)
    {
        var ch = ChNow(); bool fin = _swFin || _atkPower;
        hi.Knock = Mathf.Min(hi.Knock * Tune.F("knock.basicMul", 1.3f) * ch.Knock * (fin ? Tune.F("knock.finisherMul", 1.2f) : 1f), Mathf.Max(hi.Knock, Tune.F("knock.max", 14f)));
        if (e.Def.Boss) return;
        if (ch.Up > 0) hi.Up = Mathf.Max(hi.Up, ch.Up);
        if (_swFin) hi.Up = Mathf.Max(hi.Up, Tune.F("knock.finisherUp", 4.5f));
    }
    /// <summary>The first contact of a finisher / power blow / dash-strike: impact frame, speed lines, camera tilt and dolly, a short slow-motion.</summary>
    void CineHit(Vector3 dir, bool killed)
    {
        bool fin = _swFin || _atkPower;
        if (_gcHit) { _gcHit = false; Feel.SlowMo(Tune.F("gap.slowScale", .35f), Tune.F("gap.slowTime", .12f)); CombatCine.Flash(Tune.F("cine.gapFlash", .18f)); }
        if (!fin) return;
        CombatCine.Finisher(Rig, dir, OffNow ? -1f : 1f);
        if (killed || _atkPower) Feel.SlowMo(Tune.F("cine.finisherSlow", .45f), Tune.F("cine.finisherSlowTime", .14f));
    }
}
