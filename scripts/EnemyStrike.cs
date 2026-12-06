using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// Partial: Dark Souls rules for monsters (data/tuning.json game.enemyAtk / poise / parry, per monster in data/enemies.json poise,
/// poiseDmg, windPause, active).
/// - The blow is a hitbox, not a distance check: after the wind-up (with a readable held top, windPause) the Strike state keeps a hitbox
///   live for "active" seconds, swept every physics frame against the hero's body capsule: the held weapon's blade for armed humanoids,
///   the jaws for procedural animals, the head bone of an animated model, else a sphere ahead of the body at its reach and height.
///   A hero inside a dodge's invincible window is passed through, and that blow cannot strike them again (roll.dodgeWholeStrike); a roll
///   that ends before the blow comes, or starts after it landed, is still struck.
///   Only the host / owner runs this; a friend's copy only animates (host-authoritative damage, as before).
/// - Poise: the hero's blows wear it down; when it breaks the monster staggers (light, head or heavy reaction), losing its swing.
///   Heavy hitters have hyper-armour late in the wind-up and through the strike.
/// - Parry: a parried foe reels for a riposte / backstab window (bosses only briefly; EnemyBackstab.cs).
/// </summary>
public partial class Enemy
{
    public float Yaw => _yaw;
    /// <summary>AnimeTool --animetool-timing: the brain's state now (Chase, Wind, Strike, Recover...).</summary>
    public string StateName => _state.ToString();
    /// <summary>Drawn with the character model (bandits, knights, shades, orcs...): rides the hero's sword clips, can be riposted and backstabbed.</summary>
    public bool Humanoid => _av != null && !Duelist && !Scarletta && !IsRaid && !Def.Boss && !Proxy;
    /// <summary>The body for weapon hitboxes: a capsule from the feet, the monster's radius and height.</summary>
    // (a small chibi foe is wider than its r: the big head and the arms. Round 14: 14 s of axe swings at a Goblin 1.5 m off, its .26 m
    // middle slipping between the blade's frames; at least hitbox.foeMinRadius / foeMinHeight)
    public Hitbox.Body HurtBody() => new(GlobalPosition, Mathf.Max(Tune.F("hitbox.foeMinHeight", .9f), HeightM()), Mathf.Max(Tune.F("hitbox.foeMinRadius", .34f), Def.R * _scale));

    // ------------------------------------------------------------------ timing
    /// <summary>Seconds it holds the top of the wind-up: its own windPause, else enemyAtk.windPause (humanoids) / beastPause.</summary>
    float WindPause => Def.WindPause >= 0 ? Def.WindPause : _av != null ? Tune.F("enemyAtk.windPause", .28f) : Tune.F("enemyAtk.beastPause", .1f);
    float WindTotal => KaWind + (KaShot ? 0f : KaPause);   // (the current kit attack's own, EnemyKit.cs)
    float ActiveTime => Def.Active > 0 ? Def.Active : Tune.F("enemyAtk.active", .24f) * (Def.Slam ? Tune.F("enemyAtk.slamActiveMul", 1.3f) : 1f);
    int _avSerial = -1, _avHit = -1; string _hitKind = "hit";
    float _deathRate = (float)GD.RandRange(.85, 1.15), _deathBlend = (float)GD.RandRange(.08, .22);

    // ------------------------------------------------------------------ poise
    float _poise = -1, _poiseT, _ripT;
    public float MaxPoise => Def.Poise > 0 ? Def.Poise : Tune.F("poise.enemyBase", 20f) * Mathf.Pow(Mathf.Clamp(HeightM() / 1.9f, .4f, 4f), 1.5f) * (Def.Boss ? Tune.F("poise.bossMul", 4f) : 1f) * (Def.Slam ? Tune.F("poise.slamMul", 1.5f) : 1f);
    /// <summary>Poise damage of this monster's blow on the hero.</summary>
    public float PoiseDamage() => Def.PoiseDmg > 0 ? Def.PoiseDmg : Tune.F("poise.enemyHitBase", 14f) * Mathf.Clamp(HeightM() / 1.9f, .5f, 3f) * (Def.Slam ? Tune.F("poise.slamHitMul", 1.8f) : 1f);
    bool HyperNow => (Def.Slam || Def.Boss) && (_state == State.Strike || (_state == State.Wind && _timer < WindTotal * Tune.F("poise.enemyHyperFrom", .4f)));
    void PoiseTick(float dt) { if (_poise < 0) _poise = MaxPoise; _poiseT -= dt; if (_poiseT <= 0) _poise = Mathf.MoveToward(_poise, MaxPoise, MaxPoise * Tune.F("poise.regenShare", .35f) * dt); }
    void PoiseHit(HitInfo h)
    {
        float pd = h.Poise >= 0 ? h.Poise : h.Kind switch { "power" => Tune.F("poise.weapon.sword", 12f) * 1.8f, "combo" => 16f, "light" => 12f, _ => Tune.F("poise.spell", 6f) };
        if (HyperNow && !h.Critical) pd *= Tune.F("poise.hyperMul", .3f);
        if (_poise < 0) _poise = MaxPoise; _poise -= pd; _poiseT = Tune.F("poise.regenDelay", 2.5f);
        if (_poise > 0 && !h.Critical) return;
        _poise = MaxPoise; if (_state == State.Stagger) return;
        bool heavy = h.Critical || pd >= Tune.F("poise.heavyHit", 26f) || h.Knock >= 8f;
        bool head = !heavy && h.At is { } at && at.Y >= GlobalPosition.Y + HeightM() * .8f;
        _hitKind = heavy ? "hitHeavy" : head ? "hitHead" : "hit";
        Stun(heavy ? Tune.F("poise.staggerHeavy", .8f) * (Def.Boss ? .6f : 1f) : Tune.F("poise.staggerLight", .45f)); _staggerLean = 1f;
        if (heavy && !Def.Boss) { var away = GlobalPosition - h.From; away.Y = 0; if (away.LengthSquared() > .001f) _kb += away.Normalized() * Tune.F("poise.knockback", 5f); }
    }
    /// <summary>Parried by the hero's guard: it reels; a humanoid is open to a riposte for that long.</summary>
    /// <summary>2026-12-05: a parry breaks the poise of every ordinary foe (was: humanoids only) and it reels long enough to walk behind it
    /// for the held backstab (parry.stun s, beasts parry.beastStun); bosses only reel parry.bossStun s and are never open to a riposte.</summary>
    public void Parried()
    {
        bool open = CritOk;
        float t = !open ? Tune.F("parry.bossStun", .5f) : Humanoid ? Tune.F("parry.stun", 2.5f) : Tune.F("parry.beastStun", 2.2f);
        _hitKind = "hitHeavy"; _poise = MaxPoise; _poiseT = 0; Stun(t); if (open) _ripT = t;   // (Stun ends its swing: the brain leaves Strike)
    }
    /// <summary>Reeling from a parry right now: a riposte lands as a critical blow. (A friend's copy: its stagger is the host's.)</summary>
    public bool RiposteOpen => _ripT > 0 && (_state == State.Stagger || Puppet) && !KnockedDown;

    // ------------------------------------------------------------------ the strike's hitbox
    bool _stHas, _stDodged; readonly HashSet<ulong> _stHit = new(); Vector3 _stA, _stB; float _stR; int _headBone = -2; Skeleton3D? _mdlSk;
    void BeginStrike() { _state = State.Strike; _timer = KaActive; _stHas = false; _stDodged = false; _stHit.Clear(); StrikesBegun++; StrikeTick(_hero); }

    /// <summary>This frame's hitbox: a segment (a == b for a sphere) and its radius, in world space.</summary>
    void StrikeShape(float k, out Vector3 a, out Vector3 b, out float r)
    {
        float slack = Tune.F("hitbox.slack", .05f);
        var fw = new Vector3(-Mathf.Sin(_yaw), 0, -Mathf.Cos(_yaw));
        if (_av?.BladeTip != null && _av.BladeBase != null && IsInstanceValid(_av.BladeTip))
        {   // an armed humanoid: its real blade
            a = _av.BladeBase.GlobalPosition; b = _av.BladeTip.GlobalPosition; r = Tune.F("hitbox.bladeRadius", .07f) + slack; return;
        }
        if (_cm != null && _cm.BitePoint(out var bp, out float br)) { a = b = bp; r = Mathf.Max(br, Tune.F("hitbox.biteMin", .12f)) + slack; return; }
        if (_mdl != null)
        {   // an animated model: its head bone, pushed a little ahead (the jaws)
            if (_headBone == -2) { _mdlSk = _mdl.FindChild("Skeleton3D", true, false) as Skeleton3D; _headBone = -1; if (_mdlSk != null) for (int i = 0; i < _mdlSk.GetBoneCount(); i++) if (_mdlSk.GetBoneName(i).ToLower().Contains("head")) { _headBone = i; break; } }
            if (_headBone >= 0 && _mdlSk != null && IsInstanceValid(_mdlSk))
            {
                var hp = _mdlSk.GlobalTransform * _mdlSk.GetBoneGlobalPose(_headBone).Origin;
                a = b = hp + fw * Def.R * _scale * Tune.F("enemyAtk.headAhead", .4f); r = Mathf.Max(.2f, Def.R * _scale * Tune.F("enemyAtk.headRadius", .55f)) + slack; return;
            }
        }
        // anything else: a strike sphere that lunges from near the body out to the full reach during the window, at the body's striking height
        float near = Def.R * _scale, reach = Mathf.Max(near + .3f, Def.Reach);
        float d = Mathf.Lerp(near + (reach - near) * Tune.F("enemyAtk.sphereFrom", .45f), reach, Mathf.Clamp(k, 0, 1));
        r = Mathf.Max(Tune.F("enemyAtk.sphereMin", .3f), Def.R * _scale * Tune.F("enemyAtk.sphereScale", .6f)) + slack;
        a = b = GlobalPosition + fw * (d - r * .5f) + Vector3.Up * Mathf.Clamp(HeightM() * Tune.F("enemyAtk.strikeHeight", .55f), .3f, 6f);
    }

    /// <summary>
    /// 2026-12-06 (the owner: "mobs hitting from very far away when stuck on blocks, hitting the player unseen"): a blow, a ground shape
    /// or a shot lands only along a clear line from the monster's chest to the point struck: no full block between (Hitbox.BlockClear,
    /// which also fails for a monster inside blocks) and no wall (a physics ray on layer 1 stopping short of the target's body).
    /// </summary>
    internal bool StrikeSees(Vector3 at)
    {
        if (Tune.F("enemyAtk.needSight", 1) < .5f) return true;
        var from = GlobalPosition + Vector3.Up * Mathf.Clamp(HeightM() * .6f, .3f, 1.4f);
        if (!Hitbox.BlockClear(from, at)) return false;
        var d = at - from; float len = d.Length(); if (len < .45f) return true;
        return !RayHits(from, from + d * ((len - .4f) / len), 1);
    }

    /// <summary>One physics frame of the strike: sweep the hitbox from last frame against the heroes (and a pet it fights). Host / owner only.</summary>
    void StrikeTick(Node3D? target)
    {
        if (Puppet) return;
        float k = 1f - _timer / Mathf.Max(.01f, KaActive);
        StrikeShape(k, out var a, out var b, out float r);
        if (!_stHas) { _stA = a; _stB = b; _stR = r; _stHas = true; }
        var red = new Color(1f, .35f, .15f);
        if (a.DistanceSquaredTo(b) > 1e-4f) HitboxDebug.Seg(a, b, red); else HitboxDebug.Sphere(a, r, red, .15f);
        HitboxDebug.Seg(_stB, b, red with { A = .5f });
        var targets = _kitTargets; targets.Clear();   // (one shared list: a new List per monster per strike frame was garbage)
        if (target != null && IsInstanceValid(target)) targets.Add(target);
        if (Player.Instance is { } me && me != target && me.GlobalPosition.DistanceSquaredTo(GlobalPosition) < 100f + Def.Reach * Def.Reach) targets.Add(me);
        foreach (var t in targets)
        {
            if (_stHit.Contains(t.GetInstanceId()) || t is not IDamageable dm || dm.Dead) continue;
            var body = t is Player p ? p.HurtBody() : t is Pet ? new Hitbox.Body(t.GlobalPosition, Tune.F("hitbox.petHeight", 1f), Tune.F("hitbox.petRadius", .45f))
                     : new Hitbox.Body(t.GlobalPosition, Tune.F("hitbox.heroHeight", 1.75f) * Player.HeroScale, Tune.F("hitbox.heroRadius", .36f) * Player.HeroScale);
            if (!Hitbox.Sweep(_stA, _stB, a, b, Mathf.Max(r, _stR), body, out var at) && !ReachAssist(t, body, out at)) continue;
            if (!StrikeSees(at)) continue;   // a wall, a floor or the block it is stuck in between: no blow through it
            if (t is Player hero && hero.IFrames)
            {
                if (!_stDodged) { _stDodged = true; StrikesDodged++; hero.Dodged(this); }
                // 2026-12-05 (the owner: "perfect dodge is not giving i-frames"): a blow that met the dodge's invincible window is dodged for
                // good. It used to stay live for this hero, so a roll through the foe (or a long active window) was struck again the frame
                // the window closed, right after "Perfect dodge!". roll.dodgeWholeStrike 0 = the old rule (the blow is still live).
                if (Tune.F("roll.dodgeWholeStrike", 1) > .5f) _stHit.Add(t.GetInstanceId());
                continue;
            }
            if (_stHit.Count == 0) StrikesHit++;
            _stHit.Add(t.GetInstanceId());
            bool stg = Def.Slam || (_ka?.Stagger ?? false);
            dm.TakeHit(OnHit(new HitInfo { Damage = Damage * (_ka?.Dmg ?? 1f), From = GlobalPosition, Knock = _ka != null && _ka.Knock >= 0 ? _ka.Knock : stg ? 9f : 4f, Stagger = stg, NoBlock = _ka?.NoBlock ?? false, Attacker = this, Poise = PoiseDamage() * (_ka?.Poise ?? 1f), At = at }));
            HitboxDebug.Sphere(at, .1f, Colors.White, .5f);
        }
        _stA = a; _stB = b; _stR = r;
    }
}
