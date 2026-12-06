using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// The raid bosses of data/raids.json (Morwen, Sethara, Pyrrhax, Hrimvald, Ylva): giants with one shared fighting brain and their own
/// signature move and arena phase. Owner-side brain (the party's dungeon owner runs them, like Scarletta); friends mirror the move
/// from the snapshot and draw every telegraph on their own copy (spots come from the floor's seed and the heroes they see).
///  - They read the challengers when they wake (RaidAssess): health from every hero's level and weapon, blows from their health and
///    armour, and a level from the land's zone (Raids.RaidDef.Level): heroes below it are hit harder (gapDmg per level).
///  - Shared moves: Cleave (a wide arc), Slam (a ring round them), Charge (a gap closer that never falls short), Lines (telegraphed
///    lanes toward every hero), Circles (telegraphed circles under every hero), Mark (every hero carries a burst for 5 s: spread out),
///    Summon (adds).
///  - Special (every ~18 s): Weeping Tide (rings of water to leap), Judgement of the Sun (three volleys of crossing lances), Flame Wheel
///    (four burning beams sweep round him), Avalanche (a hail of ice circles), Seeds of Rot (seedlings that heal her, then burst).
///  - Phase at 70%, 40% and 15% health: Rising Tide (stand on a lily), Sandstorm (stay close to her), Eruption (fire rings and meteors),
///    Absolute Zero (stay by a hearth or freeze), Overgrowth (a closing ring of thorns). Surviving it leaves the boss Exposed.
/// Numbers: data/tuning.json "game.raid" (shared with Scarletta).
/// </summary>
public partial class Enemy
{
    Raids.RaidDef? _raidDef; bool _raidChecked;
    /// <summary>This enemy's raid boss data (data/raids.json), or null for every other monster.</summary>
    public Raids.RaidDef? Raid { get { if (!_raidChecked) { _raidChecked = true; _raidDef = Raids.Get(Type); } return _raidDef; } }
    public bool IsRaid => Raid != null;

    enum RM { Sleep, Judge, Recover, Cleave, Slam, Charge, Lines, Circles, Mark, Summon, Special, Phase, Exposed }
    RM _rm = RM.Sleep, _rmLast = RM.Sleep; float _rmT, _rmWind, _rmDur; bool _rmDone; int _rmStep, _rPhaseIdx, _rSerial;
    float _rSpecialCd = 12f, _rSummonCd = 22f, _rMarkCd = 10f, _rDk = 10f, _rMarkLeft = -1f, _rPoolT; int _rHeroes = 1; bool _rAssessed;
    Vector3 _rFrom; float _rYaw0;
    readonly List<Vector3> _rSpots = new();                          // this move's circles, line ends, safe lilies, hearths
    readonly List<(Vector3 a, Vector3 b)> _rLines = new();           // this volley's lanes
    readonly List<Node3D> _rProps = new(), _rMarkers = new();        // lasting pieces of the move (freed when it ends) and the marks on the heroes
    readonly HashSet<(Node3D, int)> _rOnce = new();                  // a hero is struck once per wave / tick
    readonly List<(Vector3 p, float r, float t)> _rPools = new();    // burning ground (owner)
    readonly List<(Enemy e, float t)> _rSeeds = new();               // Ylva's seedlings (owner)
    ShaderMaterial? _rMat;
    static readonly float[] RaidPhaseAt = { .7f, .4f, .15f };
    int RStage => Hp > MaxHp * .66f ? 1 : Hp > MaxHp * .33f ? 2 : 3;
    float RQ => RStage == 1 ? 1f : RStage == 2 ? .9f : .8f;
    static float PhaseTime(string ph) => ph switch { "tide" => 9f, "storm" => 12f, "eruption" => 10f, "zero" => 14f, "overgrowth" => 14f, _ => 8f };

    /// <summary>For the HUD: the share of the arena phase left (0..1), -1 when none; its line of advice; the boss is exposed.</summary>
    public float RaidMechFrac => IsRaid && _rm == RM.Phase ? Mathf.Clamp(1 - _rmT / PhaseTime(Raid!.Phase), 0, 1) : -1;
    public string RaidMechText
    {
        get
        {
            if (!IsRaid || _rm != RM.Phase) return ""; int s = Mathf.Max(0, Mathf.CeilToInt(PhaseTime(Raid!.Phase) - _rmT));
            return Raid.Phase switch
            {
                "tide" => $"RISING TIDE: stand on a glowing lily before the water rises! {s} s",
                "storm" => $"SANDSTORM: stay close to her, the storm flays the far away! {s} s",
                "eruption" => $"ERUPTION: leap the fire rings, leave the meteor marks! {s} s",
                "zero" => $"ABSOLUTE ZERO: keep beside a hearth or freeze! {s} s",
                "overgrowth" => $"OVERGROWTH: the thorns close in, stay inside the ring! {s} s",
                _ => $"{Raid.PhaseName.ToUpperInvariant()} {s} s",
            };
        }
    }
    public bool RaidExposed => IsRaid && _rm == RM.Exposed;

    // ------------------------------------------------------------------ body
    void BuildRaid()
    {
        var R = Raid!;
        Def = Def.Clone();   // the defences and level are rewritten per fight (RaidAssess)
        if (Avatar.Foe(Type) is { } fc) BuildAvatar(fc, _scale);
        if (_av == null) return;
        _rMat = new ShaderMaterial { Shader = new Shader { Code = @"shader_type spatial;
render_mode blend_add, depth_draw_never, unshaded, cull_back, shadows_disabled;
uniform vec4 rim : source_color = vec4(1.0);
uniform vec4 hot : source_color = vec4(1.0);
uniform float glow = 0.0;
void fragment() {
	float f = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 2.4);
	ALBEDO = mix(rim.rgb * (.02 + .32 * f), hot.rgb * (.35 + .9 * f), glow);
}" } };
        _rMat.SetShaderParameter("rim", R.Color); _rMat.SetShaderParameter("hot", R.Glow);
        void Over(Node n) { foreach (var c in n.GetChildren()) { if (c is GeometryInstance3D g && (g.MaterialOverlay == null || g.MaterialOverlay == CharRim.Mat)) g.MaterialOverlay = _rMat; Over(c); } }
        Over(_av);
        if (R.BossWings) _av.AddWings(R.WingFeather, R.WingEdge, span: 1.4f, glow: .3f);
        // the land's air around them: bubbles, drifting sand, embers, snow or spores
        var (grav, spread) = R.Decor switch { "ice" => (new Vector3(0, -.6f, 0), 30f), "sand" => (new Vector3(.8f, 0, .2f), 80f), _ => (new Vector3(0, .35f, 0), 60f) };
        AddChild(new GpuParticles3D
        {
            Position = new Vector3(0, 2.5f, 0), Amount = 46, Lifetime = 2.6f,
            ProcessMaterial = new ParticleProcessMaterial { EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere, EmissionSphereRadius = 2.8f, Direction = Vector3.Up, Spread = spread, InitialVelocityMin = .2f, InitialVelocityMax = .9f, Gravity = grav, ScaleMin = .5f, ScaleMax = 1.4f },
            DrawPass1 = new SphereMesh { Radius = .07f, Height = .14f, RadialSegments = 6, Rings = 3, Material = new StandardMaterial3D { AlbedoColor = R.Glow, EmissionEnabled = true, Emission = R.Glow, EmissionEnergyMultiplier = 2f, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded } },
        });
        AddChild(new OmniLight3D { LightColor = R.Glow, OmniRange = 11f, LightEnergy = 1.3f, Position = new Vector3(0, 4f, 0), ShadowEnabled = false });
        _av.Play("idleArmed");
    }
    void RaidTell(float k) => _rMat?.SetShaderParameter("glow", Mathf.Clamp(k, 0, 1));

    // ------------------------------------------------------------------ reading the challengers
    void RaidAssess()
    {
        _rAssessed = true; var D = Game.D; var R = Raid!;
        var heroes = new List<(int lvl, float hp, float wpn)>();
        foreach (var h in Challengers())
        {
            if (h is Player) heroes.Add((D.Level, D.MaxHp(), D.WpnDmg()));
            else if (h is RemoteHero rh && Net.I?.Players.GetValueOrDefault(rh.Peer) is { } pi) heroes.Add((pi.Level, pi.MaxHp, (pi.Eq.GetValueOrDefault("weapon")?.Dmg ?? 0) + pi.Level * 2.5f * DamageMath.Scale));
        }
        if (heroes.Count == 0) heroes.Add((D.Level, D.MaxHp(), D.WpnDmg()));
        int n = heroes.Count; _rHeroes = n; float hpSum = 0, lvlSum = 0;
        foreach (var (lvl, mhp, _) in heroes) { hpSum += mhp; lvlSum += lvl; }
        float avgLvl = lvlSum / n, avgHp = hpSum / n; int zoneLvl = R.Level;
        // the land sets the floor: a raid in a high zone stays a high-level raid, and under-levelled challengers are punished
        Level = Mathf.Max(zoneLvl, Mathf.RoundToInt(avgLvl) + Progression.DunBoss);
        float gap = Mathf.Max(0, zoneLvl - avgLvl), hp = 0;
        foreach (var (_, _, wpn) in heroes) hp += Mathf.Max(Scaling.EnemyHp(Def.Hp, Level), Progression.PowerHp(Def.Hp, wpn));
        MaxHp = Hp = hp * RT("hpMul", 1.6f) * R.Power;
        HpBars = Mathf.Clamp((int)RT("barsBase", 3) + n + R.Bars, 2, 9);
        _rDk = avgHp / Mathf.Sqrt(Mathf.Max(.05f, Progression.ArmorTaken(D.Defense(), Level))) * RT("damageMul", 1f) * R.Power * (1 + R.GapDmg * gap);
        if (_label != null) _label.Text = Def.N + $"  Lv{Level}";
        Ui.Banner(R.Name, n > 1 ? $"{n} challengers stand before {R.Epithet.ToLowerInvariant()}" : R.Epithet.ToLowerInvariant() + " has woken");
        Ui.Note($"{R.Short.Substring(0, 1)}{R.Short.Substring(1).ToLowerInvariant()}: \"{R.Quote}\"", R.Glow);
        if (gap >= 3) Ui.Note($"This raid is level {zoneLvl}: her blows fall harder on those below it.", new Color(1f, .7f, .5f));
        Sfx.Play("roar");
    }

    // ------------------------------------------------------------------ the brain (owner)
    void RaidBegin(RM m, float dur = 0)
    {
        if (m is RM.Cleave or RM.Slam or RM.Charge or RM.Lines or RM.Circles or RM.Mark or RM.Summon or RM.Special) _rmLast = m;
        _rm = m; _rmDur = dur; _rSerial++;
        float q = RQ;
        if (m == RM.Special) _rSpecialCd = RT("specialCd", 18f) * q;
        if (m == RM.Summon) _rSummonCd = RT("summonCd", 28f);
        if (m == RM.Mark) _rMarkCd = RT("markCd", 16f);
        RaidVisualStart(m);
    }

    /// <summary>A move starts: its telegraphs and pieces, on every machine (the owner and friends mirroring the boss).</summary>
    void RaidVisualStart(RM m)
    {
        var R = Raid!; RaidClearProps();
        _rmT = 0; _rmDone = false; _rmStep = 0; _rOnce.Clear(); _rSpots.Clear(); _rLines.Clear(); RaidTell(0);
        _rFrom = GlobalPosition; _rYaw0 = _yaw; float q = RQ;
        _rmWind = m switch { RM.Cleave => .9f * q, RM.Slam => 1.1f * q, RM.Charge => .45f * q, RM.Lines => 1.2f * q, RM.Circles => 1.35f * q, RM.Mark => .6f, RM.Summon => 1f, RM.Special => 1f, _ => 0f };
        var rng = RRng(); var heroes = RaidHeroes(); var col = R.Glow;
        switch (m)
        {
            case RM.Cleave: _av?.PlayAttack("bigSwing", _rmWind, true); break;
            case RM.Slam: _av?.PlayAttack("castSlam", _rmWind, true); RaidFx.Circle(_rFrom, RT("slamReach", 9f), col, _rmWind); break;
            case RM.Charge: _av?.PlayAttack("dashSlash", _rmWind + .3f, true); Vfx.Flash(_rFrom + Vector3.Up * 3, col, 5f, 10f, .2f); break;
            case RM.Lines:
            {
                _av?.Play("cast", .1f, _rmWind, true); float len = RT("lineLength", 34f);
                foreach (var h in heroes)
                {
                    var d = Flat(h.GlobalPosition - _rFrom); if (d.LengthSquared() < .01f) d = Fwd2; d = d.Normalized();
                    AddLine(_rFrom, _rFrom + d * len);
                    if (RStage >= 2) foreach (float off in new[] { -.42f, .42f }) AddLine(_rFrom, _rFrom + d.Rotated(Vector3.Up, off) * len);
                }
                foreach (var (a, b) in _rLines) RaidFx.Line(a, b, RT("lineWidth", 4f), col, _rmWind);
                Ui.Note(R.Lines + "!", col);
                break;
            }
            case RM.Circles:
            {
                _av?.PlayAttack("castSlam", _rmWind, true);
                foreach (var h in heroes)
                {
                    _rSpots.Add(Flat(h.GlobalPosition) + new Vector3(0, _rFrom.Y, 0));
                    if (RStage >= 2) { float a = (float)rng.NextDouble() * Mathf.Tau; _rSpots.Add(_rSpots[^1] + new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * 7f); }
                }
                foreach (var s in _rSpots) RaidFx.Circle(s, RT("circleR", 5.5f), col, _rmWind);
                Ui.Note(R.Circles + "!", col);
                break;
            }
            case RM.Mark:
            {
                _av?.Play("cast", .1f, .8f, true); _rMarkLeft = RT("markTime", 5f); RaidClearMarks();
                foreach (var h in heroes) { var mk = RaidFx.Marker(h, RT("markR", 8f), R.Color, RT("markTime", 5f) + .3f); _rMarkers.Add(mk); }
                Ui.Banner(R.Mark, "you each carry it: spread out!");
                break;
            }
            case RM.Summon: _av?.Play("cast", .1f, 1f, true); Vfx.Flash(_rFrom + Vector3.Up * 4, col, 5f, 20f, .5f); break;
            case RM.Special: SpecialStart(R, rng, heroes); break;
            case RM.Phase: PhaseStart(R, rng); break;
            case RM.Exposed: _av?.Play("sit", .3f); Ui.Banner(R.Short.Substring(0, 1) + R.Short.Substring(1).ToLowerInvariant() + " is exposed", "strike now!"); Sfx.Play("block"); break;
            case RM.Sleep: _av?.Play("idleArmed"); break;
        }
    }
    void AddLine(Vector3 a, Vector3 b) => _rLines.Add((a, b));
    System.Random RRng() => new(Dungeon.Seed * 131 + _rSerial * 7 + 3);
    List<Node3D> RaidHeroes() { var l = new List<Node3D>(); foreach (var h in Challengers()) if (h is IDamageable { Dead: false }) l.Add(h); return l; }

    void SpecialStart(Raids.RaidDef R, System.Random rng, List<Node3D> heroes)
    {
        Ui.Banner(R.SpecialName, R.Special switch { "tears" => "leap the waves!", "lances" => "the sun takes aim", "wheel" => "keep out of the beams!", "avalanche" => "the vault is falling!", "seeds" => "cut down the seedlings!", _ => "" });
        switch (R.Special)
        {
            case "tears": _av?.Play("channel", .3f); break;
            case "lances": _av?.Play("cast", .1f, 3.5f, true); break;
            case "wheel":
            {
                _av?.Play("channel", .3f);
                var piv = RaidFx.Wheel(_rFrom, 4, RT("wheelLength", 38f), R.Color); _rProps.Add(piv); piv.Rotation = new Vector3(0, _rYaw0, 0);
                break;
            }
            case "avalanche":
                _av?.PlayAttack("castSlam", .9f, true);
                for (int k = 0; k < 14; k++) { float a = (float)rng.NextDouble() * Mathf.Tau, d = (float)rng.NextDouble() * 6f; _rSpots.Add(new Vector3(Mathf.Cos(a) * d, 0, Mathf.Sin(a) * d)); }   // offsets from the heroes
                break;
            case "seeds": _av?.Play("cast", .1f, 1.2f, true); break;
        }
    }

    void PhaseStart(Raids.RaidDef R, System.Random rng)
    {
        Ui.Banner(R.PhaseName, R.Phase switch { "tide" => "find a lily before the water rises", "storm" => "stay close, or the sand flays you", "eruption" => "the Throat answers its king", "zero" => "keep by a hearth's fire", "overgrowth" => "the thorns close in", _ => "" });
        Sfx.Play("roar", .6f); Vfx.Flash(_rFrom + Vector3.Up * 6, R.Glow, 6f, 40f, .8f);
        switch (R.Phase)
        {
            case "tide":
            {
                _av?.Play("channel", .3f);
                var water = RaidFx.Disc(_rFrom + Vector3.Up * -.3f, 70f, new Color(R.Color, .45f), false); _rProps.Add(water);
                for (int i = 0; i < 4; i++)
                {
                    float a = i * Mathf.Tau / 4 + (float)rng.NextDouble() * .9f, d = 14f + (float)rng.NextDouble() * 10f;
                    var p = _rFrom + new Vector3(Mathf.Cos(a) * d, 0, Mathf.Sin(a) * d); _rSpots.Add(p);
                    _rProps.Add(RaidFx.Zone(p + Vector3.Up * 1f, RT("lilyR", 6f), new Color(.75f, 1f, .7f), true));
                }
                break;
            }
            case "storm":
            {
                _av?.Play("channel", .3f);
                var ring = RaidFx.Zone(Vector3.Zero, RT("stormSafe", 14f), R.Glow, false); RemoveFromRoot(ring); AddChild(ring); ring.Position = new Vector3(0, .1f, 0); _rProps.Add(ring);
                var sand = RaidFx.Storm(R.Color); AddChild(sand); _rProps.Add(sand);
                break;
            }
            case "eruption": _av?.PlayAttack("castSlam", 1.2f, true); Player.Instance?.Rig?.Shake(.4f); break;
            case "zero":
            {
                _av?.Play("channel", .3f);
                for (int i = 0; i < 4; i++)
                {
                    float a = i * Mathf.Tau / 4 + (float)rng.NextDouble() * .9f, d = 12f + (float)rng.NextDouble() * 8f;
                    var p = _rFrom + new Vector3(Mathf.Cos(a) * d, 0, Mathf.Sin(a) * d); _rSpots.Add(p); _rProps.Add(RaidFx.Hearth(p, RT("hearthR", 6f)));
                }
                break;
            }
            case "overgrowth":
            {
                _av?.Play("channel", .3f);
                var thorns = RaidFx.ThornRing(_rFrom, 40, R.Color); _rProps.Add(thorns);
                break;
            }
        }
    }
    static void RemoveFromRoot(Node n) => n.GetParent()?.RemoveChild(n);

    void RaidTick(float dt, Vector3 v)
    {
        var R = Raid!;
        _rSpecialCd -= dt; _rSummonCd -= dt; _rMarkCd -= dt;
        float best = float.MaxValue; Node3D? near = null; var all = RaidHeroes();
        foreach (var h in all) { float d = h.GlobalPosition.DistanceSquaredTo(GlobalPosition); if (d < best) { best = d; near = h; } }
        _smTgt = AggroHero ?? near;
        var tgt = _smTgt; float dist = tgt == null ? 999 : Flat(tgt.GlobalPosition - GlobalPosition).Length();
        var toT = tgt == null ? Vector3.Zero : Flat(tgt.GlobalPosition - GlobalPosition); float yawTo = tgt == null ? _yaw : Util.YawTo(toT.X, toT.Z);
        Vector3 move = Vector3.Zero;

        if (_rm == RM.Sleep)
        {
            bool introOver = Dungeon.LairIntroDone && !LairIntro.Active;
            if (near != null && (introOver || Mathf.Sqrt(best) < RT("wakeRange", 26f))) { if (!_rAssessed) RaidAssess(); CurrentBoss = this; RaidBegin(RM.Judge, 1.5f); }
            Velocity = new Vector3(0, v.Y, 0); MoveAndSlide(); return;
        }
        if (CurrentBoss != this) CurrentBoss = this;
        if (_rPhaseIdx < RaidPhaseAt.Length && Hp <= MaxHp * RaidPhaseAt[_rPhaseIdx] && _rm is not (RM.Phase or RM.Charge or RM.Special)) { _rPhaseIdx++; RaidBegin(RM.Phase); }
        RaidPoolsTick(dt, all); RaidSeedsTick(dt, all);
        RaidFrame(dt, true, all, tgt, dist, yawTo, toT, ref move);
        float slow = Mathf.Max(.6f, Status.SpeedMul);
        v.X = move.X * slow; v.Z = move.Z * slow; Velocity = v; MoveAndSlide(); Rotation = new Vector3(0, _yaw, 0);
        RaidAnimate();
    }

    bool At(float t, float dt) => _rmT >= t && _rmT - dt < t;

    /// <summary>
    /// One frame of the current move. Visuals run on every machine; damage, movement and the next move only on the owner.
    /// </summary>
    void RaidFrame(float dt, bool owner, List<Node3D> all, Node3D? tgt, float dist, float yawTo, Vector3 toT, ref Vector3 move)
    {
        var R = Raid!; var col = R.Glow; _rmT += dt;
        RaidMarkTick(dt, owner, all);
        switch (_rm)
        {
            case RM.Judge:
                if (!owner) break;
                Face(yawTo, 3f, dt);
                if (dist > 8f) move = toT.Normalized() * Def.Spd; else move = new Vector3(-toT.Z, 0, toT.X).Normalized() * Def.Spd * .5f;
                if (_rmT >= _rmDur) RaidDecide(all, dist);
                break;
            case RM.Recover:
                if (!owner) break;
                Face(yawTo, 2f, dt);
                if (_rmT >= _rmDur) RaidBegin(RM.Judge, (float)GD.RandRange(.8, 1.8) * RQ);
                break;
            case RM.Exposed:
                if (owner && _rmT >= _rmDur) RaidBegin(RM.Judge, .6f);
                break;
            case RM.Cleave:
            {
                if (owner) Face(yawTo, _rmT < _rmWind * .75f ? 5f : .8f, dt);
                RaidTell(_rmT / _rmWind > .5f ? (_rmT / _rmWind - .5f) * 2f : 0);
                if (!_rmDone && _rmT >= _rmWind)
                {
                    _rmDone = true; float reach = RT("cleaveReach", 11f); Sfx.Play("swing", .5f); RaidArc(reach, 200f, col);
                    if (owner) foreach (var h in all) if (InArcOf(h, reach, 200f)) RaidHit(h, .32f, 10f);
                }
                if (owner && _rmT >= _rmWind + .35f) RaidBegin(RM.Recover, .8f * RQ);
                break;
            }
            case RM.Slam:
            {
                if (owner) Face(yawTo, 3f, dt);
                RaidTell(_rmT / _rmWind);
                if (!_rmDone && _rmT >= _rmWind)
                {
                    _rmDone = true; float r = RT("slamReach", 9f); RaidFx.Boom(GlobalPosition, r, col); Player.Instance?.Rig?.Shake(.35f); Sfx.Play("roar", .5f);
                    if (owner) foreach (var h in all) if (Flat(h.GlobalPosition - GlobalPosition).Length() < r) RaidHit(h, .3f, 12f);
                }
                if (owner && _rmT >= _rmWind + .4f) RaidBegin(RM.Recover, .9f * RQ);
                break;
            }
            case RM.Charge:
            {
                if (!owner) break;
                if (_rmT < _rmWind) { Face(yawTo, 14f, dt); RaidTell(.5f); if (tgt != null) AimDash(tgt, RT("chargeSpeed", 40f), .2f); break; }
                if (!Closing(tgt, RT("chargeSpeed", 40f), _rmT - _rmWind, dt, ref move)) break;
                if (!_rmDone)
                {
                    _rmDone = true; Sfx.Play("swing", .8f); RaidArc(6.5f, 120f, col);
                    foreach (var h in all) if (InArcOf(h, 6.5f, 120f)) RaidHit(h, .26f, 8f);
                    RaidBegin(RM.Recover, .6f * RQ);
                }
                break;
            }
            case RM.Lines:
            {
                RaidTell(_rmT / _rmWind);
                if (!_rmDone && _rmT >= _rmWind)
                {
                    _rmDone = true; Sfx.Play("roar", .4f);
                    foreach (var (a, b) in _rLines) RaidFx.Streak(a, b, col);
                    if (owner) foreach (var h in all) if (InAnyLine(h, RT("lineWidth", 4f))) RaidHit(h, .28f, 7f, from: _rFrom);
                }
                if (owner && _rmT >= _rmWind + .3f) RaidBegin(RM.Recover, .7f * RQ);
                break;
            }
            case RM.Circles:
            {
                RaidTell(_rmT / _rmWind);
                if (!_rmDone && _rmT >= _rmWind)
                {
                    _rmDone = true; float r = RT("circleR", 5.5f); Player.Instance?.Rig?.Shake(.2f);
                    foreach (var s in _rSpots) { RaidFx.Boom(s, r, col); if (R.Decor == "fire") RaidPool(s, r); }
                    if (owner) foreach (var h in all) foreach (var s in _rSpots) if (Flat(h.GlobalPosition - s).Length() < r + .4f) { RaidHit(h, .28f, 5f, R.CircleStatus, from: s); break; }
                }
                if (owner && _rmT >= _rmWind + .3f) RaidBegin(RM.Recover, .7f * RQ);
                break;
            }
            case RM.Mark:
                if (owner && _rmT >= _rmWind) RaidBegin(RM.Judge, .4f);   // the marks ride on (RaidMarkTick) while she fights on
                break;
            case RM.Summon:
                if (owner && !_rmDone && _rmT >= _rmWind) { _rmDone = true; RaidSummon(); }
                if (owner && _rmT >= _rmWind + .5f) RaidBegin(RM.Recover, .5f);
                break;
            case RM.Special: SpecialFrame(dt, owner, all, yawTo); break;
            case RM.Phase: PhaseFrame(dt, owner, all, yawTo); break;
        }
    }

    // ---- Special: each boss's signature move
    void SpecialFrame(float dt, bool owner, List<Node3D> all, float yawTo)
    {
        var R = Raid!; var col = R.Glow; float end = 2f;
        switch (R.Special)
        {
            case "tears":
            {
                // three rings of water roll out of her: leap or roll through each
                float speed = RT("waveSpeed", 16f), maxR = RT("tearsReach", 40f);
                for (int i = 0; i < 3; i++)
                {
                    float t0 = .8f + i * 1.2f;
                    if (At(t0, dt)) { RaidFx.Wave(_rFrom, maxR, speed, col); Sfx.Play("roar", .3f); }
                    float r = (_rmT - t0) * speed; if (!owner || r < 0 || r > maxR) continue;
                    foreach (var h in all) { float d = Flat(h.GlobalPosition - _rFrom).Length(); if (Mathf.Abs(d - r) < 1.4f && _rOnce.Add((h, i))) RaidHit(h, .24f, 6f, noBlock: true, from: _rFrom); }
                }
                end = .8f + 2 * 1.2f + maxR / speed + .2f; break;
            }
            case "lances":
            {
                // three volleys: a lance of light crosses every hero at a slant, a heartbeat to step out of it
                for (int i = 0; i < 3; i++)
                {
                    float tele = .3f + i * 1f, hit = tele + .9f;
                    if (At(tele, dt))
                    {
                        _rLines.Clear(); var rng = new System.Random(Dungeon.Seed * 17 + _rSerial * 5 + i);
                        foreach (var h in RaidHeroes())
                        {
                            float a = (float)rng.NextDouble() * Mathf.Tau; var d = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)); var c = Flat(h.GlobalPosition) + new Vector3(0, _rFrom.Y, 0);
                            AddLine(c - d * 15f, c + d * 15f);
                        }
                        foreach (var (a, b) in _rLines) RaidFx.Line(a, b, 3.4f, col, .9f);
                    }
                    if (At(hit, dt))
                    {
                        foreach (var (a, b) in _rLines) { RaidFx.Streak(a, b, col); Vfx.Flash((a + b) / 2 + Vector3.Up * 6, col, 4f, 14f, .25f); }
                        if (owner) foreach (var h in all) if (InAnyLine(h, 3.4f)) RaidHit(h, .26f, 6f, from: h.GlobalPosition + Vector3.Up);
                    }
                }
                end = 3.5f; break;
            }
            case "wheel":
            {
                // four burning beams sweep round him; faint as they kindle, then deadly
                float start = .9f, len = RT("wheelLength", 38f), w = RT("wheelSpeed", .9f) * (RStage >= 3 ? 1.35f : 1f);
                float ang = _rYaw0 + w * Mathf.Max(0, _rmT - start);
                if (_rProps.Count > 0 && _rProps[0] is Node3D piv && IsInstanceValid(piv)) { piv.Rotation = new Vector3(0, ang, 0); RaidFx.SetWheelHot(piv, _rmT >= start); }
                if (owner && _rmT >= start)
                    foreach (var h in all)
                    {
                        var rel = Flat(h.GlobalPosition - _rFrom); float d = rel.Length(); if (d > len || d < .5f) continue; float hy = Util.YawTo(rel.X, rel.Z);
                        for (int i = 0; i < 4; i++)
                        {
                            float diff = Util.AngDiff(ang + i * Mathf.Pi / 2, hy);
                            if (Mathf.Cos(diff) > 0 && Mathf.Abs(Mathf.Sin(diff)) * d < 1.6f && _rOnce.Add((h, (int)(_rmT / .7f)))) RaidHit(h, .13f, 4f, noBlock: true, from: _rFrom);
                        }
                    }
                end = start + RT("wheelTime", 6f); break;
            }
            case "avalanche":
            {
                // a hail of ice: each block marks the ground near a hero, then falls
                var hs = RaidHeroes();
                for (int k = 0; k < _rSpots.Count && hs.Count > 0; k++)
                {
                    float tele = .2f + k * .25f;
                    if (At(tele, dt)) { var c = Flat(hs[k % hs.Count].GlobalPosition) + new Vector3(0, _rFrom.Y, 0) + _rSpots[k]; _rSpots[k] = c + new Vector3(0, 10000f, 0); RaidFx.Circle(c, 4.5f, col, .9f); }   // the spot, flagged as placed
                    if (At(tele + .9f, dt) && _rSpots[k].Y > 5000f)
                    {
                        var c = _rSpots[k] - new Vector3(0, 10000f, 0); RaidFx.Boom(c, 4.5f, col); RaidFx.Icefall(c);
                        if (owner) foreach (var h in all) if (Flat(h.GlobalPosition - c).Length() < 4.8f) RaidHit(h, .22f, 5f, "chill", from: c);
                    }
                }
                end = .2f + 13 * .25f + 1.3f; break;
            }
            case "seeds":
                if (owner && !_rmDone && _rmT >= .8f) { _rmDone = true; RaidSeeds(); }
                end = 1.4f; break;
        }
        if (owner) Face(yawTo, 1.2f, dt);
        if (owner && _rmT >= end) RaidBegin(RM.Recover, .8f * RQ);
    }

    // ---- Phase: the arena mechanic at 70%, 40% and 15% health
    void PhaseFrame(float dt, bool owner, List<Node3D> all, float yawTo)
    {
        var R = Raid!; var col = R.Glow; float T = PhaseTime(R.Phase), k = Mathf.Clamp(_rmT / T, 0, 1);
        if (owner) Face(yawTo, 1.2f, dt);
        RaidTell(.3f + .5f * k);
        switch (R.Phase)
        {
            case "tide":
                if (_rProps.Count > 0 && _rProps[0] is Node3D water && IsInstanceValid(water)) water.GlobalPosition = _rFrom + Vector3.Up * Mathf.Lerp(-.3f, .9f, k);
                if (!_rmDone && _rmT >= T)
                {
                    _rmDone = true; Vfx.Flash(_rFrom + Vector3.Up * 3, col, 8f, 60f, .6f); RaidFx.Wave(_rFrom, 60f, 60f, col); Sfx.Play("roar");
                    if (owner) foreach (var h in all) if (!NearSpot(h.GlobalPosition, RT("lilyR", 6f) + .5f)) RaidHit(h, .65f, 6f, "chill", noBlock: true, stacks: 2, from: _rFrom);
                }
                break;
            case "storm":
            {
                float safe = RT("stormSafe", 14f);
                if (owner) foreach (var h in all) if (Flat(h.GlobalPosition - GlobalPosition).Length() > safe && _rOnce.Add((h, (int)_rmT))) RaidHit(h, .07f, 0f, "weaken", noBlock: true);
                for (int i = 1; i <= 3; i++)
                {
                    float tp = i * 3.2f;
                    if (At(tp - 1.1f, dt)) { RaidFx.Circle(GlobalPosition, 7f, col, 1.1f); _av?.PlayAttack("castSlam", 1.1f, true); }
                    if (At(tp, dt)) { RaidFx.Boom(GlobalPosition, 7f, col); if (owner) foreach (var h in all) if (Flat(h.GlobalPosition - GlobalPosition).Length() < 7f) RaidHit(h, .25f, 10f); }
                    if (At(tp + .4f, dt)) _av?.Play("channel", .3f);
                }
                break;
            }
            case "eruption":
            {
                float speed = 14f, maxR = 36f;
                for (int i = 0; i < 4; i++)
                {
                    float t0 = 1f + i * 2.2f;
                    if (At(t0, dt)) { RaidFx.Wave(_rFrom, maxR, speed, col); Player.Instance?.Rig?.Shake(.2f); }
                    float r = (_rmT - t0) * speed;
                    if (owner && r >= 0 && r <= maxR) foreach (var h in all) { float d = Flat(h.GlobalPosition - _rFrom).Length(); if (Mathf.Abs(d - r) < 1.4f && _rOnce.Add((h, 100 + i))) RaidHit(h, .22f, 6f, "burn", noBlock: true, from: _rFrom); }
                    float tm = 2.1f + i * 2.2f;
                    if (At(tm - 1.2f, dt)) { _rSpots.Clear(); foreach (var h in RaidHeroes()) { var s = Flat(h.GlobalPosition) + new Vector3(0, _rFrom.Y, 0); _rSpots.Add(s); RaidFx.Circle(s, 5f, col, 1.2f); } }
                    if (At(tm, dt))
                    {
                        foreach (var s in _rSpots) { RaidFx.Boom(s, 5f, col); RaidPool(s, 5f); }
                        if (owner) foreach (var h in all) foreach (var s in _rSpots) if (Flat(h.GlobalPosition - s).Length() < 5.3f) { RaidHit(h, .26f, 5f, "burn", from: s); break; }
                    }
                }
                break;
            }
            case "zero":
                if (At(Mathf.Floor(_rmT / 2f) * 2f, dt) && _rmT > 1f)
                {
                    foreach (var h in all) if (!NearSpot(h.GlobalPosition, RT("hearthR", 6f))) { Vfx.FrostNova(h.GlobalPosition, 2f); if (owner) RaidHit(h, .05f, 0f, "chill", noBlock: true); }
                }
                break;
            case "overgrowth":
            {
                float r = Mathf.Lerp(40f, 12f, k);
                if (_rProps.Count > 0 && _rProps[0] is Node3D ring && IsInstanceValid(ring)) RaidFx.SetThornRadius(ring, r);
                if (owner) foreach (var h in all) if (Flat(h.GlobalPosition - _rFrom).Length() > r + 1f && _rOnce.Add((h, (int)(_rmT * 2)))) RaidHit(h, .05f, 0f, "poison", noBlock: true);
                for (int i = 1; i <= 3; i++)
                {
                    float tr = i * 4f;
                    if (At(tr - 1.1f, dt)) { _rSpots.Clear(); foreach (var h in RaidHeroes()) { var s = Flat(h.GlobalPosition) + new Vector3(0, _rFrom.Y, 0); _rSpots.Add(s); RaidFx.Circle(s, 4.5f, col, 1.1f); } }
                    if (At(tr, dt)) { foreach (var s in _rSpots) RaidFx.Boom(s, 4.5f, col); if (owner) foreach (var h in all) foreach (var s in _rSpots) if (Flat(h.GlobalPosition - s).Length() < 4.8f) { RaidHit(h, .2f, 3f, "root", from: s); break; } }
                }
                break;
            }
        }
        if (owner && _rmT >= T + .4f)
        {
            RaidBegin(RM.Exposed, RT("exposedTime", 4.5f));
        }
    }
    bool NearSpot(Vector3 p, float r) { foreach (var s in _rSpots) if (Flat(p - s).Length() < r) return true; return false; }
    bool InAnyLine(Node3D h, float width)
    {
        foreach (var (a, b) in _rLines)
        {
            var ab = Flat(b - a); float len = ab.Length(); if (len < .1f) continue; var dir = ab / len; var rel = Flat(h.GlobalPosition - a);
            float along = rel.Dot(dir); if (along > -1f && along < len + 1f && (rel - dir * along).Length() < width / 2 + .5f) return true;
        }
        return false;
    }

    /// <summary>Picks the next move from the distance, the crowd and the cooldowns (never the same move twice running, mostly).</summary>
    void RaidDecide(List<Node3D> all, float dist)
    {
        if (all.Count == 0) { RaidBegin(RM.Judge, 1f); return; }
        var R = Raid!; int crowd = 0; foreach (var h in all) if (Flat(h.GlobalPosition - GlobalPosition).Length() < 9f) crowd++;
        var w = new List<(RM m, float wt)>
        {
            (RM.Cleave, dist < 11f ? 3f : 0f),
            (RM.Slam, crowd >= 1 ? 1.5f + crowd : 0f),
            (RM.Charge, dist > 10f ? 4f : dist > 6f ? 1f : 0f),
            (RM.Lines, dist < 40f ? 2f : 0f),
            (RM.Circles, 2.2f),
            (RM.Mark, _rMarkCd <= 0 && RStage >= 2 && _rMarkLeft <= 0 ? 1.6f : 0f),
            (RM.Summon, _rSummonCd <= 0 && R.Adds != "" ? 1.2f : 0f),
            (RM.Special, _rSpecialCd <= 0 ? 3.5f : 0f),
        };
        for (int i = 0; i < w.Count; i++) if (w[i].m == _rmLast) w[i] = (w[i].m, w[i].wt * .25f);
        float sum = 0; foreach (var e in w) sum += e.wt;
        if (sum <= .01f) { RaidBegin(RM.Judge, .8f); return; }
        float r = GD.Randf() * sum; foreach (var e in w) { r -= e.wt; if (r <= 0) { RaidBegin(e.m); return; } }
        RaidBegin(RM.Judge, .8f);
    }

    /// <summary>The marks on every hero: after a few seconds each bursts, hurting everyone near it (so a crowd takes every burst).</summary>
    void RaidMarkTick(float dt, bool owner, List<Node3D> all)
    {
        if (_rMarkLeft <= 0) return;
        _rMarkLeft -= dt; foreach (var m in _rMarkers) if (IsInstanceValid(m)) m.Scale = Vector3.One * (1f + .15f * Mathf.Sin(Game.PlayTime * (10f - _rMarkLeft)));
        if (_rMarkLeft > 0) return;
        var R = Raid!; float r = RT("markR", 8f); var spots = new List<Vector3>();
        foreach (var m in _rMarkers) if (IsInstanceValid(m)) spots.Add(m.GlobalPosition);
        foreach (var s in spots) RaidFx.Boom(s, r, R.Color);
        if (owner) foreach (var h in all) { int n = 0; foreach (var s in spots) if (Flat(h.GlobalPosition - s).Length() < r) n++; if (n > 0) RaidHit(h, .16f * n, 4f, noBlock: true); }
        RaidClearMarks();
    }

    /// <summary>Owner: a hit on the boss; exposed, they take extra.</summary>
    void RaidHitTaken(ref int dmg)
    {
        if (_rm == RM.Exposed) dmg = Mathf.RoundToInt(dmg * RT("exposedTaken", 1.3f));
        if (_rm == RM.Sleep) { if (!_rAssessed) RaidAssess(); RaidBegin(RM.Judge, .5f); }
    }

    void RaidHit(Node3D h, float pct, float knock, string status = "", bool noBlock = false, int stacks = 1, Vector3? from = null)
    {
        if (h is not IDamageable dmg || dmg.Dead) return; var R = Raid!;
        var hi = OnHit(new HitInfo { Damage = _rDk * pct * (RStage == 3 ? RT("enrage", 1.12f) : 1f), From = from ?? GlobalPosition, Knock = knock, Stagger = knock >= 5f, Stun = pct >= .3f ? .4f : 0, NoBlock = noBlock, Attacker = this });
        string st = status == "" ? R.Status : status;
        float ch = st is "burn" or "poison" or "bleed" ? .5f : 1f;   // damage over time scales with the blow: half the time is plenty
        if (st != "" && st != "none") for (int i = 0; i < stacks; i++) hi.With(st, ch);
        dmg.TakeHit(hi);
    }

    /// <summary>A big swing's arc drawn in the boss's colours.</summary>
    void RaidArc(float reach, float arcDeg, Color c)
    {
        for (int i = 0; i <= 8; i++)
        {
            float a = _yaw + Mathf.DegToRad(-arcDeg / 2 + arcDeg * i / 8f); var p = GlobalPosition + new Vector3(-Mathf.Sin(a), 0, -Mathf.Cos(a)) * reach * .8f + Vector3.Up * 1.2f;
            Fx.Burst(p, i % 2 == 0 ? c : Raid!.Color, 5, 3f, .35f, .1f);
        }
    }

    /// <summary>Burning ground where a meteor fell (fire raids): hurts whoever stands in it for a while.</summary>
    void RaidPool(Vector3 p, float r)
    {
        var col = Raid!.Color; var disc = RaidFx.Disc(p + Vector3.Up * .05f, r * .8f, new Color(col, .5f), true);
        if (disc.IsInsideTree()) disc.GetTree().CreateTimer(RT("poolTime", 8f)).Timeout += () => { if (IsInstanceValid(disc)) disc.QueueFree(); };
        if (!Puppet) _rPools.Add((p, r * .8f, RT("poolTime", 8f)));
    }
    void RaidPoolsTick(float dt, List<Node3D> all)
    {
        if (_rPools.Count == 0) return;
        _rPoolT -= dt; bool tick = _rPoolT <= 0; if (tick) _rPoolT = .5f;
        for (int i = _rPools.Count - 1; i >= 0; i--)
        {
            var (p, r, t) = _rPools[i]; t -= dt; if (t <= 0) { _rPools.RemoveAt(i); continue; } _rPools[i] = (p, r, t);
            if (tick) foreach (var h in all) if (Flat(h.GlobalPosition - p).Length() < r) RaidHit(h, .04f, 0f, "burn", noBlock: true, from: p);
        }
    }

    /// <summary>Owner: adds join the fight (every machine gets its copy through Dungeon.Register).</summary>
    void RaidSummon()
    {
        var R = Raid!; if (R.Adds == "" || Dungeon.Root == null) return; int n = 1 + RStage;
        for (int i = 0; i < n; i++)
        {
            float a = i / (float)n * Mathf.Tau + _yaw; var pos = GlobalPosition + new Vector3(Mathf.Cos(a) * 6f, .3f, Mathf.Sin(a) * 6f);
            var e = new Enemy { Type = R.Adds, Level = Mathf.Max(1, Level - Progression.DunBoss), Summoned = true, FromDungeon = true, NoLeash = true, AnyRealm = true, Owner_ = this };
            Dungeon.Root.AddChild(e); e.GlobalPosition = pos; Dungeon.Register(e);
            Fx.Burst(pos + Vector3.Up, R.Glow, 14, 4f);
        }
        Ui.Note(R.Name + " calls for aid!", R.Glow);
    }

    /// <summary>Owner: Ylva's seedlings. Each living one mends her every second; left alone for 15 s, it bursts over everyone.</summary>
    void RaidSeeds()
    {
        if (Dungeon.Root == null) return; var rng = RRng();
        for (int i = 0; i < 4; i++)
        {
            float a = i * Mathf.Tau / 4 + (float)rng.NextDouble() * .8f, d = 10f + (float)rng.NextDouble() * 6f; var pos = GlobalPosition + new Vector3(Mathf.Cos(a) * d, .3f, Mathf.Sin(a) * d);
            var e = new Enemy { Type = "rotSeedling", Level = Mathf.Max(1, Level - Progression.DunBoss), Summoned = true, FromDungeon = true, NoLeash = true, AnyRealm = true, Owner_ = this };
            Dungeon.Root.AddChild(e); e.GlobalPosition = pos; Dungeon.Register(e); _rSeeds.Add((e, 0f));
            Fx.Burst(pos + Vector3.Up, Raid!.Glow, 18, 4f);
        }
    }
    void RaidSeedsTick(float dt, List<Node3D> all)
    {
        if (_rSeeds.Count == 0) return; int alive = 0;
        for (int i = _rSeeds.Count - 1; i >= 0; i--)
        {
            var (e, t) = _rSeeds[i];
            if (!IsInstanceValid(e) || e.Dead) { _rSeeds.RemoveAt(i); continue; }
            t += dt; _rSeeds[i] = (e, t); alive++;
            if (t >= RT("seedBurst", 15f))
            {
                RaidFx.Boom(e.GlobalPosition, 6f, Raid!.Glow); foreach (var h in all) RaidHit(h, .12f, 3f, "poison", noBlock: true, from: e.GlobalPosition);
                e.TakeHit(new HitInfo { Damage = e.MaxHp * 50 + 9999, Type = "true", From = e.GlobalPosition, NoText = true }); _rSeeds.RemoveAt(i);
            }
        }
        if (alive > 0 && (int)(Game.PlayTime) != (int)(Game.PlayTime - dt))
        {
            int heal = Mathf.RoundToInt(MaxHp * RT("seedHeal", .01f) * alive); Hp = Mathf.Min(MaxHp, Hp + heal);
            FloatText.Spawn(this, GlobalPosition + new Vector3(0, HeightM() + .2f, 0), "+" + heal, new Color(.6f, 1f, .4f), .8f);
        }
    }

    void RaidClearProps() { foreach (var p in _rProps) if (IsInstanceValid(p)) p.QueueFree(); _rProps.Clear(); }
    void RaidClearMarks() { foreach (var p in _rMarkers) if (IsInstanceValid(p)) p.QueueFree(); _rMarkers.Clear(); _rMarkLeft = -1; }
    /// <summary>The raid boss fell (DungeonLair.LairBossDown, on every machine): its telegraphs, zones, marks and seedlings go.</summary>
    public void RaidFallen() { if (IsRaid) RaidCleanup(); }
    /// <summary>The boss fell (or the floor closed): take every telegraph, zone and mark away.</summary>
    void RaidCleanup() { RaidClearProps(); RaidClearMarks(); _rPools.Clear(); foreach (var (e, _) in _rSeeds) if (IsInstanceValid(e) && !e.Dead) e.TakeHit(new HitInfo { Damage = e.MaxHp * 50 + 9999, Type = "true", From = e.GlobalPosition, NoText = true }); _rSeeds.Clear(); }

    // ------------------------------------------------------------------ friends: mirror the boss from the snapshot
    void RaidWrite(List<float> b)
    {
        var p = GlobalPosition; b.Add(p.X); b.Add(p.Y); b.Add(p.Z); b.Add(_yaw); b.Add(Hp);
        b.Add(2000 + (int)_rm + 32 * HpBars); b.Add(_rSerial); b.Add(MaxHp); b.Add(Level); b.Add(Dmg.Mask(Status));
    }
    void RaidRead(float[] f, int k)
    {
        _netPos = new Vector3(f[k], f[k + 1], f[k + 2]); _netYaw = f[k + 3]; Hp = f[k + 4]; MaxHp = Mathf.Max(1, f[k + 7]);
        int lv = (int)f[k + 8]; if (lv > 0 && lv != Level) { Level = lv; if (_label != null) _label.Text = Def.N + $"  Lv{Level}"; }
        Dmg.FromMask(f[k + 9], Status);
        if (!_netHas) { _netHas = true; GlobalPosition = _netPos; _yaw = _netYaw; }
        float st = f[k + 5];
        if (st < 2000) { if ((State)(int)st == State.Dead && !Dead) PuppetDie(); return; }
        int code = (int)st - 2000; var m = (RM)(code % 32); HpBars = Mathf.Max(1, code / 32); int serial = (int)f[k + 6];
        if (m != RM.Sleep) CurrentBoss = this;
        if (serial != _rSerial) { _rSerial = serial; _rm = m; RaidVisualStart(m); }
    }
    void RaidPuppetTick(float dt)
    {
        if (_rm == RM.Sleep) { RaidAnimate(); return; }   // (still walks if the host moves it: a friend's copy before the fight's first move)
        var all = RaidHeroes(); Vector3 dummy = Vector3.Zero;
        RaidFrame(dt, false, all, null, 0, _yaw, Vector3.Zero, ref dummy);
        RaidAnimate();
    }
    void RaidAnimate()
    {
        if (_av == null) return;
        // walk / run / guard idle from the ground speed whenever no move of its own plays (2026-12-05: Sleep too, so remote copies walk;
        // standing still it is the same guard idle as before); a move's clips keep the body while they run (Busy)
        if (_rm is RM.Sleep or RM.Judge or RM.Recover && !_av.Busy) _av.Move(new Vector2(Velocity.X, Velocity.Z).Length() / Mathf.Max(.5f, _scale * .6f), true, true, false);
        if (Raid!.BossWings) _av.FlapWings(Game.PlayTime * .25f, false);
    }
    /// <summary>The boss room intro: they rise, flare in their colours and roar (every machine plays it on its own copy).</summary>
    public void RaidIntroPose()
    {
        if (!IsRaid || _av == null) return; var R = Raid!;
        _av.PlayAttack("castSlam", 1.4f, true); RaidTell(.7f); Sfx.Play("roar", .7f);
        Vfx.Flash(GlobalPosition + Vector3.Up * 5, R.Glow, 6f, 30f, .8f); Fx.Burst(GlobalPosition + Vector3.Up * 4, R.Color, 40, 6f, 1f, .15f);
    }
}

/// <summary>Raid telegraphs and arena pieces: circles that fill, lanes that fill, waves, safe zones, hearths, the flame wheel and the thorn ring.</summary>
public static class RaidFx
{
    static Node? Root => Dungeon.Root != null && GodotObject.IsInstanceValid(Dungeon.Root) ? Dungeon.Root : Game.Root;
    static StandardMaterial3D Mat(Color c, float a, bool add = true) => new()
    {
        AlbedoColor = new Color(c, a), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        BlendMode = add ? BaseMaterial3D.BlendModeEnum.Add : BaseMaterial3D.BlendModeEnum.Mix, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
    };
    static T Put<T>(T n, Vector3 at) where T : Node3D { Root!.AddChild(n); n.GlobalPosition = at; return n; }
    static void FreeLater(Node n, float t) { if (n.GetTree() is { } tr) tr.CreateTimer(t).Timeout += () => { if (GodotObject.IsInstanceValid(n)) n.QueueFree(); }; }
    static MeshInstance3D RingMesh(float r, float w, Color c, float a) => new() { Mesh = new TorusMesh { InnerRadius = Mathf.Max(.05f, r - w), OuterRadius = r, Rings = 56, RingSegments = 4 }, MaterialOverride = Mat(c, a), Scale = new Vector3(1, .06f, 1), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };

    /// <summary>A circle on the ground: its edge at once, and a disc that fills to the edge as the blow comes.</summary>
    public static void Circle(Vector3 p, float r, Color c, float time)
    {
        if (Root == null) return;
        var g = Put(new Node3D(), p + Vector3.Up * .1f); g.AddChild(RingMesh(r, .3f, c, .95f));
        var fill = new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = r, BottomRadius = r, Height = .02f, RadialSegments = 40 }, MaterialOverride = Mat(c, .3f), Scale = new Vector3(.05f, 1, .05f), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        g.AddChild(fill); fill.CreateTween().TweenProperty(fill, "scale", Vector3.One, Mathf.Max(.05f, time));
        FreeLater(g, time + .05f);
    }
    /// <summary>A lane on the ground from a to b: its outline at once, and a fill that runs from a to b as the blow comes.</summary>
    public static void Line(Vector3 a, Vector3 b, float w, Color c, float time)
    {
        if (Root == null) return; var d = b - a; d.Y = 0; float len = d.Length(); if (len < .1f) return;
        var g = Put(new Node3D(), a + Vector3.Up * .1f); g.Rotation = new Vector3(0, Util.YawTo(d.X, d.Z), 0);
        g.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(w, .02f, len) }, MaterialOverride = Mat(c, .16f), Position = new Vector3(0, 0, -len / 2), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        foreach (float s in new[] { -1f, 1f }) g.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(.2f, .03f, len) }, MaterialOverride = Mat(c, .9f), Position = new Vector3(s * w / 2, 0, -len / 2), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        var piv = new Node3D { Scale = new Vector3(1, 1, .02f) }; g.AddChild(piv);
        piv.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(w, .03f, len) }, MaterialOverride = Mat(c, .35f), Position = new Vector3(0, .01f, -len / 2), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        piv.CreateTween().TweenProperty(piv, "scale", Vector3.One, Mathf.Max(.05f, time));
        FreeLater(g, time + .05f);
    }
    /// <summary>The blow lands: a flash, a ring and a burst.</summary>
    public static void Boom(Vector3 p, float r, Color c)
    {
        Vfx.Flash(p + Vector3.Up, c, 4f, r * 2.5f, .35f); Vfx.Ring(p + Vector3.Up * .1f, r, c, .4f); Fx.Burst(p + Vector3.Up * .4f, c, 20, 6f, .6f, .14f);
    }
    /// <summary>A lane strikes: bursts along it.</summary>
    public static void Streak(Vector3 a, Vector3 b, Color c) { for (int i = 0; i <= 8; i++) Fx.Burst(a.Lerp(b, i / 8f) + Vector3.Up * .6f, c, 5, 3.5f, .45f, .13f); Vfx.Flash(a.Lerp(b, .5f) + Vector3.Up * 2, c, 3f, 16f, .25f); }
    /// <summary>Falling ice: shards burst from the impact.</summary>
    public static void Icefall(Vector3 p) => Vfx.FrostNova(p, 3f);
    /// <summary>A ring that rolls outward at a steady speed (to be leapt or rolled through).</summary>
    public static void Wave(Vector3 p, float maxR, float speed, Color c)
    {
        if (Root == null) return;
        var m = Put(new MeshInstance3D { Mesh = new TorusMesh { InnerRadius = .96f, OuterRadius = 1f, Rings = 72, RingSegments = 6 }, MaterialOverride = Mat(c, .9f), Scale = new Vector3(.1f, 1.2f, .1f), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off }, p + Vector3.Up * .4f);
        float t = maxR / Mathf.Max(1f, speed); m.CreateTween().TweenProperty(m, "scale", new Vector3(maxR, 1.2f, maxR), t).SetTrans(Tween.TransitionType.Linear);
        FreeLater(m, t + .05f);
    }
    /// <summary>A flat disc (water rising over the floor, burning ground).</summary>
    public static Node3D Disc(Vector3 p, float r, Color c, bool add)
    {
        var m = new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = r, BottomRadius = r, Height = .04f, RadialSegments = 48 }, MaterialOverride = Mat(c, c.A, add), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        return Root == null ? m : Put(m, p);
    }
    /// <summary>A lasting zone: a bright edge, a soft fill and a light (safe lilies, the storm's calm).</summary>
    public static Node3D Zone(Vector3 p, float r, Color c, bool light)
    {
        var g = new Node3D(); if (Root != null) Put(g, p + Vector3.Up * .08f);
        g.AddChild(RingMesh(r, .35f, c, .95f));
        g.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = r, BottomRadius = r, Height = .02f, RadialSegments = 40 }, MaterialOverride = Mat(c, .18f), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        if (light) { g.AddChild(new OmniLight3D { Position = Vector3.Up * 2f, LightColor = c, OmniRange = r * 2.2f, LightEnergy = 1.6f, ShadowEnabled = false }); g.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = .9f, Height = .9f, RadialSegments = 10, Rings = 4, IsHemisphere = true }, MaterialOverride = Mat(c, .8f), Position = Vector3.Up * .05f }); }
        return g;
    }
    /// <summary>A hearth (Absolute Zero): a brazier with a fire, a warm light and its circle of warmth.</summary>
    public static Node3D Hearth(Vector3 p, float r)
    {
        var fire = new Color(1f, .6f, .25f); var g = Zone(p, r, fire, true);
        Kit.Add(g, "kit/dungeon/brazier", Vector3.Zero, 0, 2f, false);
        g.AddChild(new GpuParticles3D { Position = new Vector3(0, 2.2f, 0), Amount = 30, Lifetime = 1f, ProcessMaterial = new ParticleProcessMaterial { EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere, EmissionSphereRadius = .5f, Direction = Vector3.Up, Spread = 15, InitialVelocityMin = 1.5f, InitialVelocityMax = 3f, Gravity = Vector3.Zero, ScaleMin = .6f, ScaleMax = 1.6f }, DrawPass1 = new SphereMesh { Radius = .14f, Height = .28f, RadialSegments = 6, Rings = 3, Material = Mat(fire, .9f) } });
        return g;
    }
    /// <summary>The flame wheel: a pivot with n beams reaching len metres out. Dim until SetWheelHot.</summary>
    public static Node3D Wheel(Vector3 p, int n, float len, Color c)
    {
        var piv = new Node3D(); if (Root != null) Put(piv, p);
        for (int i = 0; i < n; i++)
        {
            var arm = new Node3D { Rotation = new Vector3(0, i * Mathf.Tau / n, 0) }; piv.AddChild(arm);
            arm.AddChild(new MeshInstance3D { Name = "Beam", Mesh = new BoxMesh { Size = new Vector3(2.2f, 1.4f, len) }, MaterialOverride = Mat(c, .18f), Position = new Vector3(0, 1f, -len / 2 - 1.5f), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        }
        return piv;
    }
    public static void SetWheelHot(Node3D piv, bool hot)
    {
        foreach (var a in piv.GetChildren()) if (a is Node3D arm && arm.GetNodeOrNull<MeshInstance3D>("Beam") is { MaterialOverride: StandardMaterial3D m }) { var c = m.AlbedoColor; c.A = hot ? .75f : .18f; m.AlbedoColor = c; }
    }
    /// <summary>The thorn ring (Overgrowth): spikes round a circle that SetThornRadius closes.</summary>
    public static Node3D ThornRing(Vector3 p, float r, Color c)
    {
        var g = new Node3D(); if (Root != null) Put(g, p);
        var thorn = new StandardMaterial3D { AlbedoColor = new Color(.25f, .18f, .1f), EmissionEnabled = true, Emission = c, EmissionEnergyMultiplier = .5f, Roughness = .8f };
        var mesh = new CylinderMesh { TopRadius = 0, BottomRadius = .7f, Height = 4f, RadialSegments = 5 };
        for (int i = 0; i < 48; i++) g.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = thorn, Rotation = new Vector3(.25f * Mathf.Sin(i * 1.7f), 0, .25f * Mathf.Cos(i * 2.3f)) });
        g.AddChild(RingMesh(1f, .04f, c, .9f));
        SetThornRadius(g, r); return g;
    }
    public static void SetThornRadius(Node3D g, float r)
    {
        int n = 0; foreach (var c in g.GetChildren()) if (c is MeshInstance3D { Mesh: CylinderMesh } t) { float a = n++ / 48f * Mathf.Tau; t.Position = new Vector3(Mathf.Cos(a) * r, 1.8f, Mathf.Sin(a) * r); }
        if (g.GetChildCount() > 0 && g.GetChild(g.GetChildCount() - 1) is MeshInstance3D ring && ring.Mesh is TorusMesh) ring.Scale = new Vector3(r, .06f, r);
    }
    /// <summary>A mark on a hero: a ring of the burst's size under them that follows them.</summary>
    public static Node3D Marker(Node3D hero, float r, Color c, float life)
    {
        var g = new Node3D(); hero.AddChild(g); g.Position = Vector3.Up * .12f;
        g.AddChild(RingMesh(r, .3f, c, .9f));
        g.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = r, BottomRadius = r, Height = .02f, RadialSegments = 40 }, MaterialOverride = Mat(c, .12f), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        g.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = .35f, Height = .7f, RadialSegments = 8, Rings = 4 }, MaterialOverride = Mat(c, .9f), Position = Vector3.Up * 2.8f });
        FreeLater(g, life);   // never left on a hero who walks out mid-fight
        return g;
    }
    /// <summary>The sandstorm round the queen: blowing sand everywhere but her calm.</summary>
    public static GpuParticles3D Storm(Color c) => new()
    {
        Position = new Vector3(0, 3f, 0), Amount = 400, Lifetime = 2.5f, VisibilityAabb = new Aabb(new Vector3(-60, -5, -60), new Vector3(120, 20, 120)),
        ProcessMaterial = new ParticleProcessMaterial { EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Ring, EmissionRingRadius = 40f, EmissionRingInnerRadius = 15f, EmissionRingHeight = 6f, EmissionRingAxis = Vector3.Up, Direction = new Vector3(1, 0, .3f), Spread = 20, InitialVelocityMin = 10f, InitialVelocityMax = 18f, Gravity = Vector3.Zero, ScaleMin = 1f, ScaleMax = 3f },
        DrawPass1 = new SphereMesh { Radius = .25f, Height = .5f, RadialSegments = 6, Rings = 3, Material = new StandardMaterial3D { AlbedoColor = new Color(c.Darkened(.2f), .5f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded } },
    };
}
