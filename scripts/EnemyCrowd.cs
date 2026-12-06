using Godot;

namespace TwinRealms;

/// <summary>
/// Crowds and big knockback (2026-12-06, the owner: "other players are covered in mobs in dungeons", "basic attacks need a bit more
/// knock away").
/// - Attack slots: at most game.crowd.maxMelee monsters fight a hero in melee at once (the ones already swinging, then the nearest);
///   the rest hold a ring game.crowd.waitR metres out (3-5 m), circling slowly and stepping in when a slot frees. Bosses always fight.
/// - Separation: monsters push apart by how much their bodies overlap, slide off one another instead of standing on a back, and are
///   pushed out of a hero's capsule (never on top of a hero).
/// - Knock flight: light monsters struck by a finisher / power blow / a big push tumble head over heels through the air; a light monster
///   hit while airborne is kept up (juggled).
/// Allocation free: one pass over the Enemy.All snapshot, the slot rank refreshed four times a second.
/// </summary>
public partial class Enemy
{
    float _crowdT, _crowdD = 999f; bool _crowdWait; int _crowdSide; Node3D? _crowdTgt;
    static bool InFight(State s) => s is State.Chase or State.Wind or State.Strike or State.Recover or State.Stagger;

    /// <summary>Chase, melee: true when this monster waits its turn on the ring (move set), false to fight as usual.</summary>
    bool CrowdWait(Node3D? pl, float dist, Vector3 toP, float dt, ref Vector3 move)
    {
        if (pl == null || Def.Boss || Puppet || Tune.F("crowd.on", 1) < .5f) { _crowdWait = false; return false; }
        if (_crowdSide == 0) _crowdSide = (GetInstanceId() & 1) == 0 ? 1 : -1;
        _crowdT -= dt;
        if (_crowdT <= 0)
        {
            _crowdT = Tune.F("crowd.recheck", .25f) * (.8f + GD.Randf() * .4f);
            int max = Mathf.Max(1, (int)Tune.F("crowd.maxMelee", 3)); int rank = 0; float hyst = _crowdWait ? 0f : Tune.F("crowd.keepSlot", .6f);
            foreach (var o in All)
            {
                if (o == this || o == null || o._crowdTgt != pl || o.Dead || !o.Active || o.Def.Ranged != null || o._crowdWait) continue;
                bool swinging = o._state is State.Wind or State.Strike or State.Recover;
                if (swinging || o._crowdD + hyst < dist) rank++;
                if (rank >= max) break;
            }
            _crowdWait = rank >= max;
        }
        if (!_crowdWait) return false;
        float ring = Tune.F("crowd.waitR", 4f) + Def.R * _scale;
        if (dist > ring + 1.2f) { move = ChaseDir(toP, pl) * Def.Spd; return true; }   // still coming: walk up to the ring
        if (dist < .01f) return true;
        var dir = toP / dist; var tang = new Vector3(-dir.Z, 0, dir.X) * _crowdSide;
        float radial = Mathf.Clamp((dist - ring) / 1.2f, -1f, 1f);
        move = (dir * radial + tang * Tune.F("crowd.circle", .45f)) * Def.Spd * Tune.F("crowd.waitSpeed", .5f);
        return true;
    }

    /// <summary>Every move frame: push apart from overlapping monsters (sliding off a back), and out of a hero's capsule.</summary>
    void CrowdPush(Node3D? pl, float dist, ref Vector3 move, ref Vector3 v)
    {
        bool fight = InFight(_state) && pl != null;
        _crowdTgt = fight ? pl : null; _crowdD = fight ? dist : 999f; if (!fight) _crowdWait = false;
        if (Puppet || PetBody || Flier || Def.Fly || _state == State.Dead || Tune.F("crowd.on", 1) < .5f) return;
        if (!fight && !FromDungeon) return;   // (a calm overworld herd keeps its own spacing)
        var me = GlobalPosition; float myR = Def.R * _scale, myH = HeightM(), gap = Tune.F("crowd.sepGap", 1.05f);
        float sepSpd = Tune.F("crowd.sepSpeed", 3.5f), slide = Tune.F("crowd.slideOff", 7f);
        Vector3 push = Vector3.Zero; bool onTop = false;
        foreach (var o in All)
        {
            if (o == this || o == null || o._state == State.Dead || !o.Active || o.PetBody) continue;
            var op = o.GlobalPosition; float rr = (myR + o.Def.R * o._scale) * gap, dx = me.X - op.X, dz = me.Z - op.Z;
            if (dx > rr || dx < -rr || dz > rr || dz < -rr) continue;
            float d2 = dx * dx + dz * dz; if (d2 >= rr * rr) continue;
            float dy = me.Y - op.Y, oh = o.HeightM(); if (dy > oh + .3f || -dy > myH + .3f) continue;
            float d = Mathf.Sqrt(d2), over = 1f - d / rr;
            var away = d > .02f ? new Vector3(dx / d, 0, dz / d) : (_crowdSide >= 0 ? Vector3.Right : Vector3.Left);
            if (dy > oh * .45f) { onTop = true; push += away * slide * (.5f + over); }   // standing on its back: off, now
            else if (dy >= -myH * .45f) push += away * sepSpd * over;                   // (the one underneath is not pushed: the top one slides)
        }
        HeroPush(Player.Instance, me, myR, myH, ref push, ref onTop);
        if (pl != null && pl != Player.Instance) HeroPush(pl, me, myR, myH, ref push, ref onTop);
        if (push.LengthSquared() < 1e-6f) return;
        float cap = Tune.F("crowd.maxPush", 8f); if (push.LengthSquared() > cap * cap) push = push.Normalized() * cap;
        move += push;
        if (onTop) v.Y = Mathf.Min(v.Y, -2f);
    }
    static void HeroPush(Node3D? h, Vector3 me, float myR, float myH, ref Vector3 push, ref bool onTop)
    {
        if (h == null || !IsInstanceValid(h)) return;
        var hp = h.GlobalPosition; float rr = myR + Tune.F("crowd.heroR", .45f), dx = me.X - hp.X, dz = me.Z - hp.Z;
        if (dx > rr || dx < -rr || dz > rr || dz < -rr) return;
        float d2 = dx * dx + dz * dz; if (d2 >= rr * rr) return;
        float dy = me.Y - hp.Y; if (dy < -myH || dy > 2.6f) return;
        float d = Mathf.Sqrt(d2), over = 1f - d / rr;
        var away = d > .02f ? new Vector3(dx / d, 0, dz / d) : Vector3.Right;
        if (dy > Tune.F("crowd.heroTop", .9f)) { onTop = true; push += away * Tune.F("crowd.slideOff", 7f) * (.6f + over); }
        else push += away * Tune.F("crowd.heroPush", 5f) * over;
    }

    // ------------------------------------------------------------------ knock flight
    float _tbT, _tbDur = .55f; Vector3 _tbAxis = Vector3.Right;
    /// <summary>Small enough to be thrown about (game.knock.lightHeight / lightRadius); never a boss or a dragon.</summary>
    bool LightBody => !Def.Boss && Def.Kind != "dragon" && !Duelist && !Scarletta && !IsRaid && HeightM() <= Tune.F("knock.lightHeight", 2.1f) && Def.R * _scale <= Tune.F("knock.lightRadius", .9f);
    /// <summary>After a hero's blow (TakeHit): keep a light foe in the air (juggle), and send it tumbling on a finisher / a big push.</summary>
    void KnockFlight(HitInfo h, Vector3 away)
    {
        if (!h.IsPlayer || Hp <= 0 || !LightBody || Tune.F("knock.flight", 1) < .5f) return;
        if (!IsOnFloor() && h.Knock > 0) _launch = Mathf.Max(_launch, Tune.F("knock.juggleUp", 3.2f));
        bool big = h.Kind is "combo" or "power" || h.Knock >= Tune.F("knock.tumbleAt", 10f) || h.Up >= Tune.F("knock.tumbleUpAt", 6f);
        if (!big || away.LengthSquared() < .001f) return;
        var ax = Vector3.Up.Cross(Basis.Inverse() * away.Normalized()); if (ax.LengthSquared() < 1e-6f) return;
        _tbAxis = ax.Normalized(); _tbDur = Mathf.Max(.15f, Tune.F("knock.tumbleTime", .6f)); _tbT = _tbDur;
        _launch = Mathf.Max(_launch, Tune.F("knock.tumbleUp", 4.5f)); Stun(_tbDur);
    }
    /// <summary>The tumble: head over heels away from the blow, about the body's middle (from FlinchTick, instead of the flinch).</summary>
    bool TumbleTick(float dt)
    {
        if (_tbT <= 0) return false;
        _tbT = Mathf.Max(0, _tbT - dt); float u = 1f - _tbT / _tbDur, e = 1f - (1f - u) * (1f - u);
        if (_tbT <= 0) { _body.Quaternion = Quaternion.Identity; return true; }
        var q = new Quaternion(_tbAxis, Mathf.Tau * Tune.F("knock.tumbleTurns", 1f) * e);
        var c = Vector3.Up * HeightM() * .5f;
        _body.Quaternion = q; _body.Position += c - q * c;
        return true;
    }
    void TumbleStop() { if (_tbT > 0) { _tbT = 0; _body.Quaternion = Quaternion.Identity; } }
}
