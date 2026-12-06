using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Walking and running for the animated monster models (.glb, data/enemies.json "model"; the owner, 2026-12-05: "most mobs are missing a
/// walk animation"). Each model gets a walk and a run loop: its own Walk and Run / Gallop / Fast_Flying clips, and where it has only a run
/// (every chibi KayKit monster) a walk made from that run: each key pulled toward the idle pose (a shorter stride, the same rig, no new
/// asset). The rate follows the ground speed (speed / the clip's natural speed, data/mobanim.json in model heights per second), so the feet
/// keep pace; walk turns into run between the two natural speeds, with hysteresis. The speed is smoothed from Velocity, which puppets (the
/// host's monsters on a friend's machine) take from their change in position, so they walk the same. A small layer in code on the model
/// root (a bob twice a stride, a lean into the run, a sway) makes even the legless blobs and fliers read as moving, never sliding.
/// </summary>
public partial class Enemy
{
    static JsonDocument? _gaitDoc;
    static JsonElement GaitCfg => (_gaitDoc ??= JsonUtil.Load("res://data/mobanim.json")).RootElement;
    static float GF(string k, float d) => JsonUtil.F(GaitCfg, k, d);
    /// <summary>The walks made from run clips, per model file (shared by every monster of that model).</summary>
    static readonly Dictionary<string, AnimationLibrary> _walkLibs = new();

    string _aWalk = "", _aRun = ""; bool _gFly, _gRun, _gMoving; float _vWalk = 1, _vRun = 2, _gSpd, _gW, _gPh, _mdlH = 1; Vector3 _mdlPos;
    float _gBob, _gLean, _gSway;
    float GM(string k, float d) => GaitCfg.TryGetProperty("models", out var ms) && ms.TryGetProperty(Def.Model, out var m) ? JsonUtil.F(m, k, GF(k, d)) : GF(k, d);

    /// <summary>After the clips are picked (BuildModel): the walk (own, or made from the run), the natural speeds and the root layer.</summary>
    void SetupGait(string path, float heightM)
    {
        var ap = _mdlAp; if (ap == null) return;
        _mdlH = Mathf.Max(.05f, heightM); _mdlPos = _mdl!.Position; _aRun = _aMove;
        _gFly = _aRun.Contains("Flying"); _gBob = GM("bob", .015f); _gLean = GM("lean", .06f); _gSway = GM("sway", .025f);
        _vRun = (_gFly ? GM("flyRun", 1.5f) : GM("run", 1.2f)) * _mdlH;
        if (_aRun == "") return;
        if (_aWalk != "" && _aWalk != _aRun) { _vWalk = GM("walk", .75f) * _mdlH; if (ap.GetAnimation(_aWalk) is { } w) w.LoopMode = Animation.LoopModeEnum.Linear; return; }
        if (_gFly) { _aWalk = _aRun; _vWalk = _vRun; return; }
        // only a run: a walk from it (cached per model file), its stride cut to walkAmp
        float amp = GF("walkAmp", .55f);
        if (!_walkLibs.TryGetValue(path, out var lib))
        {
            lib = new AnimationLibrary();
            var sk = _mdl.FindChild("Skeleton3D", true, false) as Skeleton3D;
            lib.AddAnimation("Walk", WalkFromRun(ap.GetAnimation(_aRun), _aIdle != "" ? ap.GetAnimation(_aIdle) : null, sk, amp));
            _walkLibs[path] = lib;
        }
        if (!ap.HasAnimationLibrary("mob")) ap.AddAnimationLibrary("mob", lib);
        _aWalk = "mob/Walk"; _vWalk = _vRun * amp;
    }

    /// <summary>
    /// A walk from a run: the same tracks with every rotation, position and scale key pulled toward the standing pose (the idle clip's
    /// first frame for that bone, else the bone's rest) to amp of the way out. The cadence comes from the playback rate (speed / natural).
    /// </summary>
    static Animation WalkFromRun(Animation run, Animation? idle, Skeleton3D? sk, float amp)
    {
        var a = (Animation)run.Duplicate(true); a.LoopMode = Animation.LoopModeEnum.Linear;
        for (int t = 0; t < a.GetTrackCount(); t++)
        {
            if (a.TrackIsCompressed(t)) continue;
            var type = a.TrackGetType(t); var path = a.TrackGetPath(t);
            int bone = sk != null && path.GetSubNameCount() > 0 ? sk.FindBone(path.GetConcatenatedSubNames()) : -1;
            int it = idle?.FindTrack(path, type) ?? -1; int n = a.TrackGetKeyCount(t); if (n == 0) continue;
            switch (type)
            {
                case Animation.TrackType.Rotation3D:
                {
                    var rest = it >= 0 ? idle!.RotationTrackInterpolate(it, 0) : bone >= 0 ? sk!.GetBoneRest(bone).Basis.GetRotationQuaternion() : (Quaternion)a.TrackGetKeyValue(t, 0);
                    for (int i = 0; i < n; i++) a.TrackSetKeyValue(t, i, rest.Slerp(((Quaternion)a.TrackGetKeyValue(t, i)).Normalized(), amp));
                    break;
                }
                case Animation.TrackType.Position3D:
                {
                    var rest = it >= 0 ? idle!.PositionTrackInterpolate(it, 0) : bone >= 0 ? sk!.GetBoneRest(bone).Origin : (Vector3)a.TrackGetKeyValue(t, 0);
                    for (int i = 0; i < n; i++) a.TrackSetKeyValue(t, i, rest.Lerp((Vector3)a.TrackGetKeyValue(t, i), amp));
                    break;
                }
                case Animation.TrackType.Scale3D:
                {
                    var rest = it >= 0 ? idle!.ScaleTrackInterpolate(it, 0) : bone >= 0 ? sk!.GetBoneRest(bone).Basis.Scale : Vector3.One;
                    for (int i = 0; i < n; i++) a.TrackSetKeyValue(t, i, rest.Lerp((Vector3)a.TrackGetKeyValue(t, i), amp));
                    break;
                }
            }
        }
        return a;
    }

    /// <summary>Locomotion clip and rate from the smoothed ground speed: false = standing (idle).</summary>
    bool GaitPick(float hs, float dt, out string want, out float rate)
    {
        _gSpd = Mathf.Lerp(_gSpd, hs, 1f - Mathf.Exp(-GF("smooth", 10f) * dt));
        float mn = GF("moveMin", .35f); _gMoving = _gSpd > (_gMoving ? mn * .6f : mn);
        want = ""; rate = 1f;
        if (!_gMoving || _aRun == "") return false;
        if (_gFly) { want = _aRun; rate = Mathf.Clamp(_gSpd / Mathf.Max(.05f, _vRun), GF("flyMin", .85f), GF("flyMax", 1.7f)); return true; }
        float sw = Mathf.Sqrt(_vWalk * _vRun) * GF("runAt", 1f), hy = GF("hyst", .12f);
        _gRun = _aWalk == "" || _aWalk == _aRun || _gSpd > sw * (_gRun ? 1 - hy : 1 + hy);
        want = _gRun ? _aRun : _aWalk;
        rate = Mathf.Clamp(_gSpd / Mathf.Max(.05f, _gRun ? _vRun : _vWalk), GF("minRate", .45f), GF("maxRate", 2.8f));
        return true;
    }

    /// <summary>The layer on the model root: a bob twice a stride, a lean into the run and a sway, faded in and out with the loop.</summary>
    void GaitLayer(float dt)
    {
        var ap = _mdlAp; if (ap == null || _mdl == null) return;
        bool loco = _aCur != "" && (_aCur == _aRun || _aCur == _aWalk) && _gMoving && _state != State.Dead;
        _gW = Mathf.MoveToward(_gW, loco ? 1 : 0, dt * 4f);
        if (loco && ap.IsPlaying()) _gPh = (float)(ap.CurrentAnimationPosition / Mathf.Max(.01, ap.CurrentAnimationLength));
        if (_gW <= 0) { if (_mdl.Position != _mdlPos) { _mdl.Position = _mdlPos; _mdl.Rotation = new Vector3(0, Mathf.Pi, 0); } return; }
        float run = Mathf.Clamp(_gSpd / Mathf.Max(.1f, _vRun), 0, 1), w = _gW * _gW * (3 - 2 * _gW);
        _mdl.Position = _mdlPos + Vector3.Up * (_gBob * _mdlH * w * (.5f - .5f * Mathf.Cos(Mathf.Tau * 2f * _gPh)));
        _mdl.Rotation = new Vector3(_gLean * run * w, Mathf.Pi, _gSway * w * Mathf.Sin(Mathf.Tau * _gPh));
    }

    // ------------------------------------------------------------------ the check (scripts/dev/MobAnimCheck.cs, tools/mobanim.ps1)
    /// <summary>How the body is drawn: model (.glb clips), avatar (the hero's clips), creature (procedural animal), legs (built shapes).</summary>
    public string GaitKind => _mdlAp != null ? "model" : _mdl != null ? "model (no clips)" : _av != null ? "avatar" : _cm != null ? "creature" : _legs.Count > 0 ? "built legs" : "built";
    /// <summary>The loop playing now (model or avatar clip; "procedural" for creatures and built legs).</summary>
    public string GaitClip => _mdlAp != null ? _aCur : _av != null ? _av.Cur : _cm != null || _legs.Count > 0 ? "procedural" : "";
    /// <summary>Playback rate of the clip playing now.</summary>
    public float GaitRate => _mdlAp?.SpeedScale ?? _av?.GaitRate ?? 1f;
    /// <summary>The smoothed ground speed the model animates from (m/s); the raw speed for the others.</summary>
    public float GaitGround => _mdlAp != null ? _gSpd : new Vector2(Velocity.X, Velocity.Z).Length();
    /// <summary>Model clips: idle | walk (natural m/s) | run (natural m/s).</summary>
    public string GaitClips => _mdlAp == null ? "" : $"{_aIdle} | {_aWalk} ({_vWalk:0.00} m/s) | {_aRun} ({_vRun:0.00} m/s)";
    /// <summary>Every animated value of the body now (bone poses, pivots, legs, the model root): two samples differ when it really animates.</summary>
    public List<float> PoseSample()
    {
        var o = new List<float>();
        var sk = _mdl?.FindChild("Skeleton3D", true, false) as Skeleton3D ?? _av?.Skel;
        if (sk != null) for (int i = 0; i < sk.GetBoneCount(); i++) { var p = sk.GetBonePose(i); var q = p.Basis.GetRotationQuaternion(); var s = p.Basis.Scale; o.AddRange(new[] { p.Origin.X, p.Origin.Y, p.Origin.Z, q.X, q.Y, q.Z, q.W, s.X, s.Y, s.Z }); }   // (scale too: the slime's idle is a squash only)
        if (_cm != null) foreach (var n in _cm.FindChildren("*", "Node3D", true, false)) if (n is Node3D n3 && n is not MeshInstance3D) { var r = n3.Rotation; o.AddRange(new[] { r.X, r.Y, r.Z }); }
        foreach (var l in _legs) o.Add(l.Rotation.X);
        if (_mdl != null) { o.Add(_mdl.Position.Y); o.Add(_mdl.Rotation.X); o.Add(_mdl.Rotation.Z); }
        return o;
    }
    /// <summary>The check's stand-in for the host: where the host says this puppet is (PuppetMove glides there).</summary>
    public void DevNetPos(Vector3 pos, float yaw) { _netPos = pos; _netYaw = yaw; _netHas = true; _netAge = 0; }
}
