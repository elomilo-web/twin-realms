using Godot;

namespace TwinRealms;

/// <summary>
/// A short cinematic camera for the held backstab (PlayerCombatBackstab.cs; data/tuning.json game.backstab cam*): its own Camera3D takes
/// over from the CameraRig's, eases from the rig's view to a close, low angle beside the hero and the foe (camAngle degrees round from
/// behind the hero, camDist m out, camHeight m up, looking at camLookY m), drifts camOrbit degrees round while it plays, with letterbox
/// bars (Bars, drawn by the HUD) and its own shake, then eases back to the rig's view and hands it the screen again. Local only; it runs in
/// real time (slow motion and hit-stops do not stretch it) and gives up by itself after camMax s or if the hero is gone.
/// backstab.camera 0 = no camera move (bars and slow motion still play).
/// </summary>
public partial class CineCam : Camera3D
{
    public static CineCam? I;
    /// <summary>Letterbox bars, 0 (none) to 1 (full), for the HUD.</summary>
    public static float Bars;
    CameraRig _rig = null!; Node3D _hero = null!, _foe = null!;
    Transform3D _from; ulong _t0, _last; float _side = 1, _endK = -1, _shake, _fov0;

    public static void Begin(CameraRig rig, Node3D hero, Node3D foe)
    {
        Kill();
        if (Tune.F("backstab.camera", 1) < .5f || !IsInstanceValid(rig) || rig.GetParent() == null) return;
        var rc = rig.Camera;
        var c = new CineCam
        {
            _rig = rig, _hero = hero, _foe = foe, TopLevel = true, Fov = rc.Fov, Near = .05f, Far = rc.Far,
            CullMask = 0xFFFFFu & ~CameraRig.FpLayer,   // the whole hero (also in first person), not the first-person arms
            ProcessMode = ProcessModeEnum.Always,
        };
        rig.GetParent().AddChild(c);
        c._from = rc.GlobalTransform; c.GlobalTransform = c._from; c._fov0 = rc.Fov; c.Current = true;
        c._t0 = c._last = Time.GetTicksMsec();
        // stay on the side of the pair the player's camera was already on (a smaller jump)
        var f = foe.GlobalPosition - hero.GlobalPosition; f.Y = 0; f = f.LengthSquared() > 1e-4f ? f.Normalized() : Vector3.Forward;
        var right = f.Cross(Vector3.Up).Normalized();
        c._side = (rc.GlobalPosition - hero.GlobalPosition).Dot(right) >= 0 ? 1f : -1f;
        I = c;
    }
    /// <summary>Eases back to the player's camera, then ends.</summary>
    public static void End() { if (I != null && I._endK < 0) I._endK = 0; else if (I == null) Bars = 0; }
    public static void Shake(float amount) { if (I != null) I._shake = Mathf.Max(I._shake, amount * Game.Set.Shake); }
    static void Kill()
    {
        var c = I; I = null; Bars = 0; if (c == null || !IsInstanceValid(c)) return;
        if (IsInstanceValid(c._rig)) c._rig.Camera.Current = true;
        c.QueueFree();
    }

    /// <summary>Where the shot wants to be now.</summary>
    Transform3D Shot(float el)
    {
        var hp = _hero.GlobalPosition; var fp = IsInstanceValid(_foe) ? _foe.GlobalPosition : hp + _hero.GlobalBasis.Z * -1f;
        var f = fp - hp; f.Y = 0; f = f.LengthSquared() > 1e-4f ? f.Normalized() : Vector3.Forward;
        var right = f.Cross(Vector3.Up).Normalized();
        float u = Mathf.Clamp(el / Mathf.Max(.2f, Tune.F("backstab.camOrbitTime", 1.6f)), 0, 1);
        float ang = Mathf.DegToRad(Tune.F("backstab.camAngle", 65f) + Tune.F("backstab.camOrbit", 25f) * u * u * (3 - 2 * u));   // from straight behind the hero, round to its side
        var mid = hp.Lerp(fp, .5f);
        var look = mid + Vector3.Up * Tune.F("backstab.camLookY", 1.1f);
        var eye = mid + (-f * Mathf.Cos(ang) + right * _side * Mathf.Sin(ang)) * Tune.F("backstab.camDist", 2.6f) + Vector3.Up * Tune.F("backstab.camHeight", .7f);
        // a wall between the pair and the eye: come in front of it
        var q = PhysicsRayQueryParameters3D.Create(look, eye, 1);
        if (_hero is CollisionObject3D hc) q.Exclude = new Godot.Collections.Array<Rid> { hc.GetRid() };
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(q);
        if (hit.Count > 0) eye = (Vector3)hit["position"] + (look - eye).Normalized() * .25f;
        return new Transform3D(Basis.Identity, eye).LookingAt(look, Vector3.Up);
    }

    public override void _Process(double delta)
    {
        ulong now = Time.GetTicksMsec(); float rdt = Mathf.Clamp((now - _last) / 1000f, 0f, .1f); _last = now; float el = (now - _t0) / 1000f;
        if (I != this || !IsInstanceValid(_rig) || !IsInstanceValid(_hero) || (_hero is Player p && p.Dead) || el > Tune.F("backstab.camMax", 5f)) { if (I == this) Kill(); else QueueFree(); return; }
        var shot = Shot(el);
        float fovC = Tune.F("backstab.camFov", 52f);
        Transform3D xf; float fov;
        if (_endK >= 0)
        {   // back to the player's camera
            _endK += rdt / Mathf.Max(.05f, Tune.F("backstab.camOut", .3f)); float k = Mathf.Clamp(_endK, 0, 1); k = k * k * (3 - 2 * k);
            xf = shot.InterpolateWith(_rig.Camera.GlobalTransform, k); fov = Mathf.Lerp(fovC, _rig.Camera.Fov, k);
            Bars = Mathf.MoveToward(Bars, 0f, rdt / .25f);
            if (_endK >= 1f) { Kill(); return; }
        }
        else
        {
            float k = Mathf.Clamp(el / Mathf.Max(.05f, Tune.F("backstab.camIn", .22f)), 0, 1); k = k * k * (3 - 2 * k);
            xf = _from.InterpolateWith(shot, k); fov = Mathf.Lerp(_fov0, fovC, k);
            Bars = Mathf.MoveToward(Bars, Tune.F("backstab.letterbox", 1f) > .5f ? 1f : 0f, rdt / .2f);
        }
        _shake = Mathf.Max(0, _shake - rdt * 1.4f);
        if (_shake > 0) xf.Origin += xf.Basis * new Vector3((float)GD.RandRange(-1.0, 1.0), (float)GD.RandRange(-1.0, 1.0), 0) * _shake * .12f;
        GlobalTransform = xf; Fov = fov;
    }
}
