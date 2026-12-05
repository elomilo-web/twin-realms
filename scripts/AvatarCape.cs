using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Capes that do not clip (2026-12-05, the owner: "capes should not clip through player models"). A chibi hero's cape (its own
/// &lt;Char&gt;_Cape part, kaykit.capeParts, and the chibi gear capes of data/kc_gear.json) was skinned to spine_03 .. pelvis like the
/// torso, so when the hero ran, leaned or sat, the thighs and calves swung back through it and the hips bent into it. Now every cape
/// mesh is re-bound to one extra bone, "cape_swing", hung from spine_03 at the top of the cape (CapeRig): CapeSwing turns it as one
/// stiff toy plate about the shoulders. It hangs with gravity, streams back with the hero's speed, is never allowed forward of the
/// back, and is pushed out behind the pelvis, thighs, knees, shins and feet (a circle per point) and above the ground under the hero
/// when sitting. Golden Wings and raid wings hide these cape meshes (AvatarKay.DressKay), so the bone just rests then.
/// Tunables: data/avatar.json kaykit.capeSwing (optional, code defaults below).
/// </summary>
public partial class Avatar
{
    CapeSwing? _capeSwing;

    /// <summary>Hangs a skinned cape mesh on the swinging cape bone (once per mesh). Needs spine_03 on the skeleton.</summary>
    void CapeRig(MeshInstance3D mi)
    {
        if (_sk == null || !IsInstanceValid(_sk) || mi.Mesh == null || mi.Skin == null || mi.HasMeta("cape_rig")) return;
        JsonElement cfg = KayCfg is { } kc && kc.TryGetProperty("capeSwing", out var cs) && cs.ValueKind == JsonValueKind.Object ? cs : default;
        if (cfg.ValueKind == JsonValueKind.Object && cfg.TryGetProperty("use", out var u) && u.ValueKind == JsonValueKind.False) return;
        int spine = _sk.FindBone("spine_03"); if (spine < 0) return;
        if (_capeSwing == null || !IsInstanceValid(_capeSwing) || _capeSwing.GetParent() != _sk)
        {
            var aabb = mi.Transform * mi.Mesh.GetAabb();   // mesh space = the skeleton's space at rest
            _capeSwing = CapeSwing.Make(_sk, spine, aabb, cfg);
            if (_capeSwing == null) return;
            _sk.AddChild(_capeSwing);   // last: after the chibi proportion modifiers, so it sees the final legs
        }
        _capeSwing.Bind(mi);
    }

    /// <summary>Keeps the cape modifier last on the skeleton (KayReshape re-adds the proportion modifiers after it).</summary>
    void CapeLast() { if (_capeSwing != null && IsInstanceValid(_capeSwing) && _capeSwing.GetParent() == _sk) _sk.MoveChild(_capeSwing, -1); }

    // ---------------------------------------------------------------- the older (non-chibi) body's cape: one stiff piece, Cape, turned about its top
    float _oldPhi; ulong _oldCapeId; float _oldCapeLen = .95f;
    static readonly string[] OldCapeLegs = { "thigh_", "calf_", "foot_" };
    /// <summary>
    /// The same idea as CapeSwing for the older body's cape (2026-12-05): want = how far back the hero's motion streams it (Player, radians).
    /// The swing is limited (minDeg..maxDeg), it never comes forward of the back, and it is pushed out behind the pelvis, thighs, knees,
    /// shins and feet (a circle round each point, like CapeSwing) and kept above the floor when sitting. It snaps out at once and settles
    /// back softly. Tunables: data/avatar.json "capeOld".
    /// </summary>
    public void PoseOldCape(float want, float dt)
    {
        var cape = Cape; if (cape == null || !IsInstanceValid(cape)) return;
        if (IsKay || _sk == null || !IsInstanceValid(_sk) || cape.GetParent() is not Node3D par) { cape.Rotation = new Vector3(want, 0, 0); return; }
        JsonElement cfg = Cfg.TryGetProperty("capeOld", out var co) && co.ValueKind == JsonValueKind.Object ? co : default;
        float F(string k, float d) => cfg.ValueKind == JsonValueKind.Object ? JsonUtil.F(cfg, k, d) : d;
        if (cfg.ValueKind == JsonValueKind.Object && cfg.TryGetProperty("use", out var u) && u.ValueKind == JsonValueKind.False) { cape.Rotation = new Vector3(want, 0, 0); return; }
        float minA = Mathf.DegToRad(F("minDeg", 3f)), maxA = Mathf.DegToRad(F("maxDeg", 68f)), hipR = F("hipR", .1f), legR = F("legR", .09f), footR = F("footR", .08f);
        if (cape.GetInstanceId() != _oldCapeId)
        {   // the cape's length below its top (the kit piece or the plain cloth), measured once per piece
            _oldCapeId = cape.GetInstanceId(); float lo = 0; bool any = false; var inv = cape.GlobalTransform.AffineInverse();
            foreach (var n in cape.FindChildren("*", "MeshInstance3D", true, false)) if (n is MeshInstance3D mi && mi.Mesh != null) { var bb = (inv * mi.GlobalTransform) * mi.GetAabb(); lo = Mathf.Min(lo, bb.Position.Y); any = true; }
            if (cape is MeshInstance3D self && self.Mesh != null) { lo = Mathf.Min(lo, self.GetAabb().Position.Y); any = true; }
            _oldCapeLen = any && lo < -.1f ? -lo * cape.GlobalTransform.Basis.Scale.Y : .95f;
        }
        float len = _oldCapeLen;
        var pb = par.GlobalTransform.Basis.Orthonormalized(); var h = cape.GlobalPosition; var skG = _sk.GlobalTransform;
        Vector3 down = (pb * Vector3.Down).Normalized(), z = (pb * Vector3.Back).Normalized();
        // which way is the back: the top of the cape sits behind the chest bone
        float side = -1f; int sp = _sk.FindBone("spine_03");
        if (sp >= 0) { float s = (h - skG * _sk.GetBoneGlobalPose(sp).Origin).Dot(z); if (Mathf.Abs(s) > .01f) side = Mathf.Sign(s); }
        var back = z * side;
        float need = minA;
        void Push(Vector3 p, float r)
        {
            var w = p - h; float d = w.Dot(down), bb = w.Dot(back), dist = Mathf.Sqrt(d * d + bb * bb);
            if (dist < .02f || dist > len + r || d <= -r) return;
            need = Mathf.Max(need, Mathf.Atan2(bb, d) + Mathf.Asin(Mathf.Min(1f, r / dist)));
        }
        Vector3? P(string bone) { int i = _sk.FindBone(bone); return i < 0 ? null : skG * _sk.GetBoneGlobalPose(i).Origin; }
        if (P("pelvis") is { } pel) Push(pel, hipR);
        foreach (var s in new[] { "l", "r" })
        {
            Vector3? prev = null;
            foreach (var b in OldCapeLegs)
            {
                if (P(b + s) is not { } q) continue;
                float r = b == "foot_" ? footR : legR; Push(q, r);
                if (prev is { } pv) Push(pv.Lerp(q, .5f), legR);   // the middle of the thigh and of the shin
                prev = q;
            }
        }
        // sitting / crouching: the cape's foot stays above the floor under the hero (the avatar's own origin)
        float hUp = h.Y - GlobalPosition.Y;
        if (hUp > len * .2f)
            for (float th = Mathf.Max(need, minA); ; th += .05f)
            {
                if (th >= maxA) { need = maxA; break; }
                if (hUp + len * (down * Mathf.Cos(th) + back * Mathf.Sin(th)).Y >= .03f) { need = Mathf.Max(need, th); break; }
            }
        float phi = Mathf.Clamp(Mathf.Max(want, need), minA, maxA);
        _oldPhi = phi >= _oldPhi ? phi : Mathf.Lerp(_oldPhi, phi, 1f - Mathf.Exp(-F("settle", 7f) * Mathf.Max(0f, dt)));
        cape.Rotation = new Vector3(-side * _oldPhi, 0, 0);   // about the holder's X: + swings the foot to -Z
    }
}

/// <summary>The swinging cape bone of one skeleton (see Avatar.CapeRig).</summary>
public partial class CapeSwing : SkeletonModifier3D
{
    int _spine, _bone; Vector3 _hingeL, _downL, _backL, _axisL; float _len;
    float _minSwing = .04f, _maxSwing = 1.35f, _drag = .13f, _k = 70f, _c = 11f, _offset = .02f, _flutter = .06f;
    readonly List<(int a, int b, float t, float r)> _pts = new();
    readonly List<MeshInstance3D> _meshes = new();
    float _th, _om, _time; Vector3 _lastPos, _vel; bool _hasPos;

    /// <summary>Adds (or reuses) the cape bone on spine_03, its hinge at the top centre of the cape. Null when the cape is not behind the back.</summary>
    public static CapeSwing? Make(Skeleton3D sk, int spine, Aabb capeAabb, JsonElement cfg)
    {
        var cs = new CapeSwing { Name = "CapeSwing", _spine = spine };
        float F(string k, float d) => cfg.ValueKind == JsonValueKind.Object ? JsonUtil.F(cfg, k, d) : d;
        cs._minSwing = Mathf.DegToRad(F("minDeg", 2.5f)); cs._maxSwing = Mathf.DegToRad(F("maxDeg", 78f)); cs._drag = F("drag", .13f);
        cs._k = F("spring", 70f); cs._c = F("damping", 11f); cs._offset = F("offset", .02f); cs._flutter = F("flutter", .06f);
        var rest03 = sk.GetBoneGlobalRest(spine);
        var c = capeAabb.GetCenter();
        var hinge = new Vector3(c.X, capeAabb.End.Y - capeAabb.Size.Y * .03f, c.Z);
        cs._len = Mathf.Max(.2f, hinge.Y - capeAabb.Position.Y);
        float backSign = hinge.Z - rest03.Origin.Z; backSign = Mathf.Abs(backSign) < .01f ? -1f : Mathf.Sign(backSign);   // the model's back is -Z
        var inv = rest03.Basis.Inverse();
        cs._downL = (inv * Vector3.Down).Normalized(); cs._backL = (inv * new Vector3(0, 0, backSign)).Normalized();
        cs._axisL = cs._downL.Cross(cs._backL).Normalized();   // turning about it moves the cape's foot backwards
        cs._backL = cs._axisL.Cross(cs._downL).Normalized();
        cs._hingeL = rest03.AffineInverse() * hinge;
        int bone = sk.FindBone("cape_swing");
        if (bone < 0) { bone = sk.GetBoneCount(); sk.AddBone("cape_swing"); sk.SetBoneParent(bone, spine); }
        sk.SetBoneRest(bone, new Transform3D(Basis.Identity, cs._hingeL)); sk.ResetBonePose(bone);
        cs._bone = bone;
        // the points the cape must stay behind: hips, thighs, knees, shins, feet (and midpoints); each radius is capped by how much room
        // it has at rest, so the standing pose never pushes the cape out
        var hingeG = hinge; var d0 = Vector3.Down; var n0 = new Vector3(0, 0, backSign);
        void Pt(string a, string b, float t, float r)
        {
            int ia = sk.FindBone(a), ib = b == "" ? -1 : sk.FindBone(b); if (ia < 0 || (b != "" && ib < 0)) return;
            var p = ib < 0 ? sk.GetBoneGlobalRest(ia).Origin : sk.GetBoneGlobalRest(ia).Origin.Lerp(sk.GetBoneGlobalRest(ib).Origin, t);
            var w = p - hingeG; float d = w.Dot(d0), bb = w.Dot(n0), dist = Mathf.Sqrt(d * d + bb * bb);
            if (dist < .01f) return;
            float room = dist * Mathf.Sin(Mathf.Clamp(cs._minSwing - Mathf.Atan2(bb, d), 0f, Mathf.Pi / 2));
            cs._pts.Add((ia, ib, t, Mathf.Max(0f, Mathf.Min(r, room * .92f))));
        }
        float legR = F("legR", .2f), footR = F("footR", .17f);
        Pt("pelvis", "", 0, 1f); Pt("spine_01", "", 0, 1f);
        foreach (var s in new[] { "l", "r" })
        {
            Pt("thigh_" + s, "", 0, legR); Pt("thigh_" + s, "calf_" + s, .5f, legR); Pt("calf_" + s, "", 0, legR * .9f);
            Pt("calf_" + s, "foot_" + s, .5f, legR * .85f); Pt("foot_" + s, "", 0, footR); Pt("ball_" + s, "", 0, footR * .8f);
        }
        return cs;
    }

    /// <summary>Re-skins one cape mesh onto the cape bone: every bind points at it, posed so the cape sits exactly where it did at rest.</summary>
    public void Bind(MeshInstance3D mi)
    {
        var sk = GetSkeleton() ?? GetParent() as Skeleton3D; if (sk == null || mi.Skin == null) return;
        var old = mi.Skin; int n = old.GetBindCount(); if (n == 0) return;
        // the bind pose spine_03 had in this mesh (its own convention), moved to the cape bone's rest: cape * newBind == spine_03 * oldBind at rest
        Transform3D? b03 = null; string spineName = sk.GetBoneName(_spine);
        for (int i = 0; i < n; i++) if (old.GetBindBone(i) == _spine || old.GetBindName(i).ToString() == spineName) { b03 = old.GetBindPose(i); break; }
        var localRest = sk.GetBoneRest(_bone);
        var bind = b03 is { } b ? localRest.AffineInverse() * b : (sk.GetBoneGlobalRest(_spine) * localRest).AffineInverse();
        var skin = new Skin();
        for (int i = 0; i < n; i++) skin.AddBind(_bone, bind);
        mi.Skin = skin; mi.SetMeta("cape_rig", true); _meshes.Add(mi);
    }

    public override void _ProcessModificationWithDelta(double delta)
    {
        var sk = GetSkeleton(); if (sk == null || _bone >= sk.GetBoneCount()) return;
        bool shown = false;
        for (int i = _meshes.Count - 1; i >= 0; i--) { var m = _meshes[i]; if (!IsInstanceValid(m)) { _meshes.RemoveAt(i); continue; } if (m.Visible) shown = true; }
        if (!shown) { _hasPos = false; return; }   // no cape showing (wings, no cape item): the bone rests
        float dt = Mathf.Clamp((float)delta, 0f, .05f); _time += dt;
        var g03 = sk.GetBoneGlobalPose(_spine);
        var h = g03 * _hingeL;
        var d0 = (g03.Basis * _downL).Normalized(); var a = (g03.Basis * _axisL).Normalized(); var n0 = a.Cross(d0).Normalized();
        // where the cape wants to hang: gravity plus a wind from the hero's own motion (world speed, so friends and NPCs swing too)
        var skG = sk.GlobalTransform; var inv = skG.Basis.Inverse();
        var pos = skG.Origin;
        if (_hasPos && dt > 0) { var v = (pos - _lastPos) / dt; if (v.Length() > 14f) v = Vector3.Zero; _vel = _vel.Lerp(v, 1f - Mathf.Exp(-10f * dt)); } else _vel = Vector3.Zero;
        _lastPos = pos; _hasPos = true;
        float speed = new Vector2(_vel.X, _vel.Z).Length();
        var wind = Vector3.Down - _vel * _drag;
        var ws = (inv * wind).Normalized();
        float target = Mathf.Atan2(ws.Dot(n0), ws.Dot(d0)) + Mathf.Sin(_time * 9f) * _flutter * Mathf.Min(1f, speed / 5f);
        target = Mathf.Clamp(target, _minSwing, _maxSwing);
        _om += (_k * (target - _th) - _c * _om) * dt; _th += _om * dt;
        // push-out: stay behind every body point (a circle round it), never forward of the back
        float need = _minSwing;
        foreach (var (ia, ib, t, r) in _pts)
        {
            var p = ib < 0 ? sk.GetBoneGlobalPose(ia).Origin : sk.GetBoneGlobalPose(ia).Origin.Lerp(sk.GetBoneGlobalPose(ib).Origin, t);
            var w = p - h; float d = w.Dot(d0), bb = w.Dot(n0), dist = Mathf.Sqrt(d * d + bb * bb);
            if (dist < .02f || dist > _len + r || d <= -r) continue;
            need = Mathf.Max(need, Mathf.Atan2(bb, d) + Mathf.Asin(Mathf.Min(1f, r / dist)));
        }
        // sitting / crouching: the cape's foot stays above the floor under the hero (the skeleton's origin height)
        var up = (inv * Vector3.Up).Normalized(); float hUp = h.Dot(up);
        if (hUp > _len * .2f)   // (a hinge already at the floor: lying down, swimming; leave it)
            for (float th = Mathf.Max(need, _th); ; th += .05f)
            {
                if (th >= _maxSwing) { need = _maxSwing; break; }
                float foot = hUp + _len * (d0 * Mathf.Cos(th) + n0 * Mathf.Sin(th)).Dot(up);
                if (foot >= .03f) { need = Mathf.Max(need, th); break; }
            }
        if (_th < need) { _th = need; if (_om < 0) _om = 0; }
        _th = Mathf.Clamp(_th, _minSwing, _maxSwing);
        sk.SetBonePosePosition(_bone, _hingeL + _backL * _offset);
        sk.SetBonePoseRotation(_bone, new Quaternion(_axisL, _th));
    }
}
