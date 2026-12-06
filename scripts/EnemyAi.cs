using System.Collections.Generic;
using Godot;

namespace TwinRealms;

// Enemy AI helpers (aggro / noticing, attack telegraph, summoning); the state switch itself stays in Enemy._PhysicsProcess
public partial class Enemy
{
    // ------------------------------------------------------------------ noticing heroes
    float _seeT; bool _saw;
    /// <summary>How far this monster notices a hero who is not sneaking (creeping XP: sneaking within this of an unaware monster).</summary>
    internal float NoticeRange => AggroR;
    /// <summary>Standing or wandering, not hunting anyone yet.</summary>
    internal bool Unaware => _state is State.Idle or State.Sleep or State.Return;
    /// <summary>Within aggro range: outdoors that is enough; in a dungeon the monster must see the hero (no walls between), or hear them up close.</summary>
    bool Notices(Node3D hero, float dist, float dt)
    {
        if (Calmed) return false;   // just gave up a chase: walks home and ignores heroes for a moment (no ping-pong at the leash line)
        if (hero is Player sp && sp.Sneaking && dist > AggroR * Player.SneakNoticeMul) return false;   // F-25: a sneaking hero is noticed from less far (creeping levels shrink it more)
        if (!FromDungeon || dist < 4f) return true;
        _seeT -= dt; if (_seeT > 0) return _saw; _seeT = .25f + GD.Randf() * .1f;
        var from = GlobalPosition + Vector3.Up * Mathf.Min(1.4f, HeightM() * .8f); var to = hero.GlobalPosition + Vector3.Up * 1.2f;
        var q = PhysicsRayQueryParameters3D.Create(from, to, 1); q.Exclude = SelfEx();
        _saw =GetWorld3D().DirectSpaceState.IntersectRay(q).Count == 0;
        return _saw;
    }
    /// <summary>This monster noticed a hero (or was struck): the idle monsters around it (9 m) join the fight, and so do its
    /// packmates (same PackId) within zones.json rules.packAlert, even ones still walking home.</summary>
    void Alert()
    {
        float r = IsShade ? Tune.F("raid.shadeAlert", 45f) : 9f, pr = Zones.PackAlert;   // shades call every shade in the hall
        foreach (var n in All)
        {
            if (n is not Enemy e || e == this || e.Dead || e.Puppet || e.Def.Flee || e.FromDungeon != FromDungeon) continue;
            float d2 = e.GlobalPosition.DistanceSquaredTo(GlobalPosition);
            bool mate = PackId > 0 && e.PackId == PackId && d2 < pr * pr && (e._state is State.Idle or State.Return);
            if (mate || (e._state == State.Idle && d2 < r * r && !e.Def.Neutral && (!IsShade || !e.IsShade || e.ShadeMayWake()))) e.Wake();   // (neutral animals stay out of it; shades: capped, A-23)
        }
    }

    // ------------------------------------------------------------------ giving up the chase (data/zones.json rules.giveUp*)
    static bool _guLoaded; static float _guOw = 6f, _guBoss = 15f, _guDungeon = 10f, _guAmbush = 12f, _guLos = 2f, _guCalm = 5f, _guNear = 2.5f;
    float _chaseIdle, _losT; bool _losOk = true; ulong _guLastMs, _calmUntil;
    static void GiveUpLoad()
    {
        if (_guLoaded) return; _guLoaded = true;
        using var doc = JsonUtil.Load("res://data/zones.json"); if (!doc.RootElement.TryGetProperty("rules", out var r)) return;
        _guOw = JsonUtil.F(r, "giveUp", _guOw); _guBoss = JsonUtil.F(r, "giveUpBoss", _guBoss); _guDungeon = JsonUtil.F(r, "giveUpDungeon", _guDungeon);
        _guAmbush = JsonUtil.F(r, "giveUpAmbush", _guAmbush); _guLos = JsonUtil.F(r, "giveUpLosMul", _guLos); _guCalm = JsonUtil.F(r, "giveUpCalm", _guCalm); _guNear = JsonUtil.F(r, "giveUpNear", _guNear);
    }
    /// <summary>Seconds of fruitless chasing before it gives up (0 = never: arena waves, summoned adds, dungeon and raid bosses, town guards, farm animals).</summary>
    float GiveUpSecs => Arena || Summoned || (NoLeash && !Ambusher && !DungeonRoomMob) ? 0 : FromDungeon ? (Def.Boss ? 0 : _guDungeon) : Ambusher ? _guAmbush : Def.Boss ? _guBoss : _guOw;

    // ------------------------------------------------------------------ leash (data/tuning.json game.leash, 2026-12-05)
    /// <summary>A room monster of an ordinary dungeon floor (not a raid lair's): it leashes back to its room.</summary>
    bool DungeonRoomMob => FromDungeon && !Summoned && !Def.Boss && Dungeon.Active && !Dungeon.IsLair(Dungeon.Key);
    /// <summary>Chasing in a dungeon: dragged more than leash.dungeon m from where it stood, or the hero more than leash.dungeonHeroMul x its
    /// notice range away (raid lairs keep their old, longer leash).</summary>
    bool DungeonLeashed(float dist)
    {
        bool lair = Dungeon.Active && Dungeon.IsLair(Dungeon.Key);
        float home = lair ? 45f : Tune.F("leash.dungeon", 26f), mul = lair ? 3f : Tune.F("leash.dungeonHeroMul", 2.5f);
        return dist > Def.Aggro * mul || (GlobalPosition - _home).Length() > home;
    }
    /// <summary>Walking home heals only bosses (their arena reset); every other monster keeps its wounds (leash.bossHeal 0 = bosses too).</summary>
    bool LeashHeals => Def.Boss && Tune.F("leash.bossHeal", 1f) > 0;
    /// <summary>Walking home in a dungeon: toward the next cell on the way round walls and up the right stairs, not straight at the wall.</summary>
    void ReturnWay(ref Vector3 back)
    {
        if (!Dungeon.Active || back.Length() < Dungeon.Tile * .6f) return;
        var w = Dungeon.WayTo(GlobalPosition, _home) - GlobalPosition; w.Y = 0;
        if (w.LengthSquared() > .04f) back = w;
    }
    /// <summary>Chasing on a layered dungeon floor (DungeonShape.cs vertical): a hero on another layer (more than 1.6 m above or below)
    /// is reached by the stairs, the next cell on the grid way, not by pressing against the cliff under a balcony. Else straight at them.</summary>
    Vector3 ChaseDir(Vector3 toP, Node3D? pl)
    {
        if (!FromDungeon || !Dungeon.Active || pl == null) return toP.Normalized();
        // same layer and in plain sight: straight at them. Out of sight (a wall, a pillar, the corner of a corridor between) the grid
        // way leads round it too, instead of pressing into the wall until the steering finds a side (lair shades stuck 20-30 m off)
        if (Mathf.Abs(pl.GlobalPosition.Y - GlobalPosition.Y) < 1.6f && (toP.LengthSquared() < 9f || ChaseSees(pl))) return toP.Normalized();
        var w = Dungeon.WayTo(GlobalPosition, pl.GlobalPosition) - GlobalPosition; w.Y = 0;
        return w.LengthSquared() > .04f ? w.Normalized() : toP.Normalized();
    }
    float _cdLosT; bool _cdLos = true;
    float _strSide, _strT, _strStuck;
    /// <summary>A shooter in range circles the hero (sideways); pinned against a wall (its real speed near nothing) it turns the other
    /// way, and it switches now and then anyway, so it never stands pressed into a wall.</summary>
    Vector3 RangedStrafe(Vector3 toP, float dt)
    {
        if (_strSide == 0) { _strSide = GetInstanceId() % 2 == 0 ? 1 : -1; _strT = 2.5f + GD.Randf() * 2f; }
        var real = GetRealVelocity(); float hs = new Vector2(real.X, real.Z).Length();
        _strStuck = hs < Def.Spd * .1f ? _strStuck + dt : 0;
        _strT -= dt; _strLastStuck += dt;
        if (_strEsc > 0) { _strEsc -= dt; return toP.Normalized() * 1.5f; }   // (x .4 by the caller: a steady walk in)
        if (_strStuck > .5f || _strT <= 0)
        {
            // pinned both ways (round 14: a Wraith by the updraft stood 5 s between its shots, a wall on either side): walk in toward the
            // hero for a moment instead of flipping on the spot
            if (_strStuck > .5f) { if (_strLastStuck < 1.6f) _strEsc = 1.2f; _strLastStuck = 0; }
            _strSide = -_strSide; _strStuck = 0; _strT = 2.5f + GD.Randf() * 2f;
        }
        return new Vector3(-toP.Z, 0, toP.X).Normalized() * _strSide;
    }
    float _strEsc, _strLastStuck = 99f;
    /// <summary>A clear line from this monster to the hero (walls only, layer 1), looked at every ~0.3 s.</summary>
    bool ChaseSees(Node3D pl)
    {
        _cdLosT -= (float)GetPhysicsProcessDeltaTime(); if (_cdLosT > 0) return _cdLos;
        _cdLosT = .28f + GD.Randf() * .08f;
        var from = GlobalPosition + Vector3.Up * Mathf.Min(1.2f, HeightM() * .7f); var to = pl.GlobalPosition + Vector3.Up * 1.0f;
        var q = PhysicsRayQueryParameters3D.Create(from, to, 1); q.Exclude = SelfEx();
        _cdLos = GetWorld3D().DirectSpaceState.IntersectRay(q).Count == 0;
        return _cdLos;
    }
    /// <summary>Just gave up a chase: does not notice heroes on its own for rules.giveUpCalm seconds (a blow still wakes it).</summary>
    bool Calmed => Time.GetTicksMsec() < _calmUntil;
    /// <summary>Gave up: forget the hero, run home evading blows, and stay calm for a moment.</summary>
    void GiveUp()
    {
        GiveUpLoad(); _chaseIdle = 0; _state = State.Return; _evadeT = Zones.EvadeTime; DropAggro();
        _calmUntil = Time.GetTicksMsec() + (ulong)(Mathf.Max(0, _guCalm) * 1000f);
    }
    /// <summary>A blow landed on it: the chase is still worth it.</summary>
    void ChaseEngaged() => _chaseIdle = 0;
    /// <summary>Chasing: the clock runs while the hero is out of reach (or out of sight, faster); it resets whenever the monster is in
    /// striking range with a clear view or is hit. True when it gave up this frame (now walking home).</summary>
    bool GiveUpTick(float dt, Node3D? pl, float dist)
    {
        GiveUpLoad(); float lim = GiveUpSecs; if (lim <= 0 || pl == null || !IsInsideTree()) return false;
        ulong now = Time.GetTicksMsec(); if (now - _guLastMs > 600) { _chaseIdle = 0; _losOk = true; _losT = 0; } _guLastMs = now;   // a fresh chase (or back from a swing)
        _losT -= dt;
        if (_losT <= 0)
        {
            _losT = .3f + GD.Randf() * .1f;
            var from = GlobalPosition + Vector3.Up * Mathf.Min(1.4f, HeightM() * .8f); var to = pl.GlobalPosition + Vector3.Up * 1.2f;
            var q = PhysicsRayQueryParameters3D.Create(from, to, 1); q.Exclude = SelfEx();
            _losOk = GetWorld3D().DirectSpaceState.IntersectRay(q).Count == 0;
        }
        float reach = Def.Ranged != null ? (Def.Range > 0 ? Def.Range : 20f) : Def.Reach + _guNear;
        if (dist <= reach && _losOk) { _chaseIdle = 0; return false; }
        _chaseIdle += dt * (_losOk ? 1f : Mathf.Max(1f, _guLos));
        if (_chaseIdle < lim) return false;
        GiveUp(); return true;
    }

    // ------------------------------------------------------------------ attack telegraph
    void ClearTele() { if (_tele != null && IsInstanceValid(_tele)) _tele.QueueFree(); _tele = null; }
    // wind-up telegraph: cold glint at the head, plus a growing dark-red ground ring for heavy / boss / area blows (visuals are local)
    void Telegraph()
    {
        if (Dead || Puppet) return;
        Fx.Burst(GlobalPosition + new Vector3(0, HeightM() * 0.85f, 0), new Color(0.75f, 0.9f, 1f), 7, 1.5f, Mathf.Max(.2f, Def.Wind), 0.14f);
        ClearTele();
        if (!(Def.Slam || Def.Boss || Def.Kind == "dragon") || Tune.F("monsters.telegraphRing", 1) <= 0) return;
        float rad = Def.Reach + 0.8f;
        // ONE shared ring material (MatCache; was a new one per wind-up, changed every tick); the alpha is the ring's own Transparency
        var mat = MatCache.Get("enemy.tele", () => new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, AlbedoColor = new Color(.6f, .05f, .03f, 1f), CullMode = BaseMaterial3D.CullModeEnum.Disabled });
        // a thin ring at the edge of the blow (a solid disc hid the ground and the hero: devloop #4)
        _tele = new MeshInstance3D { Mesh = new TorusMesh { InnerRadius = rad - 0.14f, OuterRadius = rad, Rings = 48, RingSegments = 4 }, MaterialOverride = mat, TopLevel = true, Scale = new Vector3(1, 0.05f, 1), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Transparency = .9f };
        AddChild(_tele); _tele.GlobalPosition = GlobalPosition + Vector3.Up * 0.08f;
    }
    void TeleTick()
    {
        if (_tele == null || !IsInstanceValid(_tele)) return;
        _tele.Transparency = 1f - Mathf.Lerp(.85f, .15f, Mathf.Clamp(_timer / Mathf.Max(.05f, Def.Wind), 0, 1));
    }

    // ------------------------------------------------------------------ summoning
    void SummonAdds()
    {
        if (Def.Summon == null) return;
        for (int i = 0; i < 2; i++)
        {
            var a = i == 0 ? 1f : -1f;
            var pos = GlobalPosition + new Vector3(a * 3f, 0.3f, 2f);
            var e = new Enemy { Type = Def.Summon, Level = Mathf.Max(1, Level - 1), Summoned = true, FromDungeon = FromDungeon, Position = pos, Owner_ = this };
            GetParent().AddChild(e); _summoned++; if (FromDungeon) Dungeon.Register(e);
            Fx.Burst(pos + Vector3.Up, new Color(0.6f, 0.3f, 0.9f), 14, 4f);
        }
        Ui.Note(Def.N + " calls for aid!", new Color(1, 0.6f, 0.4f));
    }
}

public partial class Enemy
{
    /// <summary>Head tracking / idle variety state read by EnemyLook.</summary>
    internal bool LookAggro => !Puppet && (_state == State.Chase || _state == State.Wind || _state == State.Strike || _state == State.Recover || _state == State.Breath);
    internal bool LookIdle => _state == State.Idle;
    internal bool LookBlocked => Dead || _state == State.Stagger || _stun > 0 || _state == State.Sleep;
    internal Node3D? LookHero => _hero != null && IsInstanceValid(_hero) ? _hero : null;
    internal bool LookQuad => Def.Kind == "quad";
    void AddLook(Skeleton3D? sk) { if (sk != null && sk.GetNodeOrNull("EnemyLook") == null) sk.AddChild(new EnemyLook { Name = "EnemyLook", E = this }); }
}

/// <summary>Post-animation enemy life: head turns toward the hero when aggro (60 deg yaw / 25 deg pitch), idle look-around sweeps and quadruped sniff wobble.</summary>
public partial class EnemyLook : SkeletonModifier3D
{
    public Enemy E = null!;
    int _head = -1, _root = -1; bool _init;
    float _yaw, _pitch, _w, _next = 3f + GD.Randf() * 6f, _sweep = -1f, _wob = -1f, _roll, _rpitch, _chk;
    bool _near = true;

    public override void _ProcessModificationWithDelta(double delta)
    {
        var sk = GetSkeleton(); if (sk == null || E == null || !GodotObject.IsInstanceValid(E)) return;
        if (!_init)
        {
            _init = true;
            foreach (var key in new[] { "head", "neck" }) { for (int i = 0; i < sk.GetBoneCount() && _head < 0; i++) if (sk.GetBoneName(i).Contains(key, System.StringComparison.OrdinalIgnoreCase)) _head = i; if (_head >= 0) break; }
            foreach (var key in new[] { "pelvis", "hip", "root", "spine" }) { for (int i = 0; i < sk.GetBoneCount() && _root < 0; i++) if (sk.GetBoneName(i).Contains(key, System.StringComparison.OrdinalIgnoreCase)) _root = i; if (_root >= 0) break; }
        }
        float dt = Mathf.Clamp((float)delta, 0.0001f, .1f);
        _chk -= dt; if (_chk <= 0) { _chk = .3f; var cam = GetViewport().GetCamera3D(); _near = cam != null && cam.GlobalPosition.DistanceSquaredTo(E.GlobalPosition) < 900f; }
        if (!_near || _head < 0 || E.LookBlocked) { _w = 0; _yaw = _pitch = _roll = _rpitch = 0; _sweep = _wob = -1f; return; }

        float k = 1f - Mathf.Exp(-6f * dt), ty = 0, tp = 0;
        var hero = E.LookHero;
        if (E.LookAggro && hero != null && hero.GlobalPosition.DistanceSquaredTo(E.GlobalPosition) < 225f)
        {
            var gi = sk.GlobalTransform.AffineInverse(); var d = gi * (hero.GlobalPosition + Vector3.Up * 1.3f) - sk.GetBoneGlobalPose(_head).Origin;
            if (d.LengthSquared() > .01f)
            {
                d = d.Normalized(); float wy = Mathf.Atan2(d.X, d.Z);   // skeleton space: model faces +Z
                if (Mathf.Abs(wy) < Mathf.Pi * .75f) { ty = Mathf.Clamp(wy, -Mathf.DegToRad(60f), Mathf.DegToRad(60f)); tp = Mathf.Clamp(Mathf.Asin(Mathf.Clamp(d.Y, -1f, 1f)), -Mathf.DegToRad(25f), Mathf.DegToRad(25f)); }
            }
            _sweep = _wob = -1f; _next = 4f;
        }
        else if (E.LookIdle)
        {
            _next -= dt;
            if (_next <= 0 && _sweep < 0 && _wob < 0)
            {
                _next = 6f + GD.Randf() * 6f;
                if (E.LookQuad && GD.Randf() < .5f) _wob = 0; else _sweep = 0;
            }
            if (_sweep >= 0) { _sweep += dt; if (_sweep >= 2f) _sweep = -1f; else ty = Mathf.DegToRad(40f) * Mathf.Sin(_sweep / 2f * Mathf.Tau); }
            if (_wob >= 0) { _wob += dt; if (_wob >= .4f) _wob = -1f; else { float s = Mathf.Sin(_wob / .4f * Mathf.Pi * 3f) * (1f - _wob / .4f); _roll = s * .07f; _rpitch = s * .05f; } }
        }
        else { _sweep = _wob = -1f; }
        if (_wob < 0) { _roll = Mathf.Lerp(_roll, 0, k); _rpitch = Mathf.Lerp(_rpitch, 0, k); }

        _w = Mathf.MoveToward(_w, 1f, dt * 4f);
        _yaw = Mathf.Lerp(_yaw, ty, k); _pitch = Mathf.Lerp(_pitch, tp, k);
        if (_root >= 0 && (Mathf.Abs(_roll) > .002f || Mathf.Abs(_rpitch) > .002f)) Set(sk, _root, new Quaternion(Vector3.Back, _roll) * new Quaternion(Vector3.Right, _rpitch));
        if (Mathf.Abs(_yaw) > .002f || Mathf.Abs(_pitch) > .002f) Set(sk, _head, new Quaternion(Vector3.Up, _yaw * _w) * new Quaternion(Vector3.Right, -_pitch * _w));
    }

    static void Set(Skeleton3D sk, int b, Quaternion q)
    {
        int par = sk.GetBoneParent(b); var pg = par >= 0 ? sk.GetBoneGlobalPose(par).Basis.Orthonormalized() : Basis.Identity;
        var g = sk.GetBoneGlobalPose(b).Basis.Orthonormalized();
        sk.SetBonePoseRotation(b, (pg.Inverse() * (new Basis(q.Normalized()) * g)).GetRotationQuaternion().Normalized());
    }
}
