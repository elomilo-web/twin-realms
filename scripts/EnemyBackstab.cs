using Godot;

namespace TwinRealms;

/// <summary>
/// Partial: what the held backstab (PlayerCombatBackstab.cs) needs of a monster: whether it can be critically struck at all (bosses
/// cannot), whether it is hunting this hero, and the fall on its face after the stab (data/tuning.json game.backstab fallTime /
/// riseTime / fallAngle / poseAt): the body tips forward from the feet, lies there, and gets up again; killed, it stays down.
/// The pose is code-driven (the body node turns over the model's own clip, held at a flinch), so it works for every model.
/// </summary>
public partial class Enemy
{
    /// <summary>Open to ripostes and backstabs: every ordinary foe; never a boss, a raid boss, Scarletta, the Shadow Duel, a dummy or a pet.</summary>
    public bool CritOk => !Duelist && !Scarletta && !IsRaid && !Def.Boss && !IsDummy && !PetBody && !Proxy;
    /// <summary>Hunting this hero (not unaware, not busy with a friend or a pet).</summary>
    public bool HuntingMe => Hunting && _hero is Player;
    /// <summary>Lying on the ground after a backstab.</summary>
    public bool KnockedDown => _kdT > 0;

    float _kdT, _kdDur, _kdEl; bool _kdDeath, _kdDust; Vector3 _kdAxis = Vector3.Right, _kdDirW;

    /// <summary>Falls on its face toward worldDir and lies there for t s (stunned), then gets up; already dead, it falls and stays down.</summary>
    public void Knockdown(Vector3 worldDir, float t)
    {
        worldDir.Y = 0; if (worldDir.LengthSquared() < 1e-4f) worldDir = new Vector3(-Mathf.Sin(_yaw), 0, -Mathf.Cos(_yaw));
        _kdDirW = worldDir.Normalized();
        var local = Basis.Inverse() * _kdDirW; local.Y = 0;
        _kdAxis = local.LengthSquared() < 1e-4f ? Vector3.Right : Vector3.Up.Cross(local.Normalized()).Normalized();   // a turn about Up x dir tips the top toward dir
        _kdDur = Mathf.Max(.8f, t); _kdEl = 0; _kdDust = false; _flT = 0;
        if (Dead) { _kdDeath = _av != null; _kdT = 0; return; }   // (bodies without a character model fall with their own tip-over, away from the blow)
        _kdT = _kdDur; _kb = Vector3.Zero; _ripT = 0; _poise = MaxPoise;
        Stun(_kdDur);
    }

    /// <summary>One physics frame (Enemy._PhysicsProcess, after the flinch): the fall, the lying still and the rise.</summary>
    void KnockdownTick(float dt)
    {
        if (Puppet && _ripT > 0) _ripT -= dt;   // (a friend's copy never runs the brain, which counts it down on the host)
        if (_kdDeath && !Dead) { _kdDeath = false; _body.Quaternion = Quaternion.Identity; }   // came back (respawn)
        if (Dead && _kdT > 0) { _kdT = 0; _kdDeath = _av != null; }   // died lying there (a friend's copy hears it from the host)
        if (!_kdDeath && _kdT <= 0) return;
        _kdEl += dt; if (!_kdDeath) _kdT -= dt;
        float fall = Mathf.Max(.1f, Tune.F("backstab.fallTime", .45f)), rise = Mathf.Max(.1f, Tune.F("backstab.riseTime", .7f)), max = Mathf.DegToRad(Tune.F("backstab.fallAngle", 84f));
        float ang;
        if (_kdEl < fall) { float u = _kdEl / fall; ang = max * u * u; }   // the fall: gathering speed
        else if (!_kdDeath && _kdT < rise) { float u = Mathf.Clamp(_kdT / rise, 0, 1); ang = max * u * u * (3 - 2 * u); }   // the rise
        else
        {
            ang = max; float bt = _kdEl - fall; if (bt < .2f) ang -= Mathf.DegToRad(5f) * Mathf.Sin(Mathf.Pi * bt / .2f);   // a little bounce on landing
            if (!_kdDust)
            {
                _kdDust = true; Fx.Dust(GlobalPosition + _kdDirW * HeightM() * .5f, Mathf.Clamp(HeightM() * .5f, .6f, 2f)); Sfx.Play("land_thud", .8f);
                Player.Instance?.Rig?.Shake(.1f); CineCam.Shake(.12f);
            }
        }
        _body.Quaternion = new Quaternion(_kdAxis, ang);
        if (!_kdDeath && _kdT <= 0) _body.Quaternion = Quaternion.Identity;
    }

    /// <summary>The character model's pose while down: the flinch clip held at backstab.poseAt (Enemy.AnimateAvatar asks first).</summary>
    bool KdPose()
    {
        if (_av == null || (_kdT <= 0 && !_kdDeath)) return false;
        _av.Play("hit", .08f); _av.HoldAt("hit", Tune.F("backstab.poseAt", .35f)); return true;
    }
}
