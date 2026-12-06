using Godot;

namespace TwinRealms;

/// <summary>
/// Two procedural poses laid over the hero's clips (a skeleton modifier, added last so it runs after the look-at and the foot planting):
/// - Crouch (sneaking, after-focus A-10): the hips sink (data/life.json sneak.crouchDrop, a share of the hip height), both legs are bent
///   back to where the clip put the feet (two-bone IK, knees forward, so the walk still steps), the back leans forward and the head
///   lifts to keep looking ahead. The animation libraries have no crouch clips in the baked set, so this is the crouch.
/// - Aim pitch (build mode, after-focus A-01): while the pickaxe swings the back bends up or down towards the aimed block, so the
///   blow goes at the block under the reticle and not at a fixed spot in front of the chest.
/// Skeleton space: the model faces +Z, +Y is up (as HeadLook in Avatar.cs).
/// </summary>
public partial class HeroPose : SkeletonModifier3D
{
    /// <summary>Goals, set by Player every physics frame: crouch 0..1, and the swing's pitch in radians (up positive).</summary>
    public float Crouch, AimPitch;
    /// <summary>Set by Player each frame: the hip sink of a block step (0..1, a share of the crouch), on top of the crouch.</summary>
    public float StepDip;
    /// <summary>Set by Player each physics frame: forward acceleration (m/s2, + speeding up), ground speed, the share the body outruns the clip
    /// (Avatar.OverSpeed), the torso's counter-twist toward a locked foe (radians) and the bend toward a low melee target (radians, up +).</summary>
    public float Accel, Speed, Over, TorsoYaw, MeleePitch;
    float _acc, _ty, _mp, _up; int _ua1 = -1, _ua2 = -1; Quaternion _m1 = Quaternion.Identity, _m2 = Quaternion.Identity; bool _mInit;
    public float Drop = .26f, Lean = .3f;
    float _c, _p; bool _init;
    int _pel = -1, _sp1 = -1, _sp2 = -1, _head = -1, _tl = -1, _cl = -1, _fl = -1, _tr = -1, _cr = -1, _fr = -1;
    /// <summary>How far the crouch is in (0..1), for tests.</summary>
    public float CrouchNow => _c;

    public override void _ProcessModificationWithDelta(double delta)
    {
        var sk = GetSkeleton(); if (sk == null) return;
        if (!_init)
        {
            _init = true; _pel = sk.FindBone("pelvis"); _sp1 = sk.FindBone("spine_01"); _sp2 = sk.FindBone("spine_02"); _head = sk.FindBone("Head");
            _tl = sk.FindBone("thigh_l"); _cl = sk.FindBone("calf_l"); _fl = sk.FindBone("foot_l"); _tr = sk.FindBone("thigh_r"); _cr = sk.FindBone("calf_r"); _fr = sk.FindBone("foot_r");
            _ua1 = sk.FindBone("upperarm_l"); _ua2 = sk.FindBone("upperarm_r");
        }
        float dt = Mathf.Clamp((float)delta, .0001f, .1f);
        _c = Mathf.MoveToward(_c, Mathf.Clamp(Crouch, 0, 1), dt * 5f);
        _p = Mathf.Lerp(_p, AimPitch, 1f - Mathf.Exp(-14f * dt));
        // a block step (2026-12-06, the owner: "moving up blocks is too snappy"): the same hip sink and knee bend, eased in and out over the
        // step by Player (StepDip, game.move.stepDip), so the legs flex over the rise instead of the body popping up
        float cc = Mathf.Max(_c, Mathf.Clamp(StepDip, 0f, 1f));
        if (cc > .001f && _pel >= 0)
        {
            float e = cc * cc * (3f - 2f * cc);
            bool legs = _tl >= 0 && _cl >= 0 && _fl >= 0 && _tr >= 0 && _cr >= 0 && _fr >= 0;
            Transform3D footL = legs ? sk.GetBoneGlobalPose(_fl) : Transform3D.Identity, footR = legs ? sk.GetBoneGlobalPose(_fr) : Transform3D.Identity;
            if (legs)
            {
                // hips down by a share of their standing height (so it fits any body size), a little back to stay over the feet
                float hip = Mathf.Max(.01f, sk.GetBoneGlobalRest(_pel).Origin.Y);
                int par = sk.GetBoneParent(_pel); var pb = par >= 0 ? sk.GetBoneGlobalPose(par).Basis : Basis.Identity;
                sk.SetBonePosePosition(_pel, sk.GetBonePosePosition(_pel) + pb.Inverse() * new Vector3(0, -Drop * hip * e, -.05f * hip * e));
                Leg(sk, _tl, _cl, _fl, footL); Leg(sk, _tr, _cr, _fr, footR);
            }
            Turn(sk, _sp1, new Quaternion(Vector3.Right, Lean * e));
            Turn(sk, _head, new Quaternion(Vector3.Right, -Lean * .75f * e));
        }
        // melee bend (toward a low foe, so the blade reaches it) rides on the same spine pitch as the build-mode aim
        _mp = Mathf.Lerp(_mp, MeleePitch, 1f - Mathf.Exp(-10f * dt));
        float pitch = _p + _mp;
        if (Mathf.Abs(pitch) > .003f)
        {
            var q = new Quaternion(Vector3.Right, -pitch * .5f);
            Turn(sk, _sp1, q); Turn(sk, _sp2, q);
        }
        Life(sk, dt);
        TwistDampen(sk, dt);
        Choreo(sk, dt);
        AirArms(sk, dt);
        TwoHands(sk, dt);
        TuckRoll(sk);
        HopPose(sk);
    }

    /// <summary>Set by Player: the free hand's grip on the main weapon (Avatar.OffGrip) and how much to use it (0..1).</summary>
    public Node3D? OffGrip; public float TwoHand;
    float _two; int _hl = -1, _hr = -1; BoneAttachment3D? _gripAtt; Node3D? _gripFor;
    /// <summary>For AnimeTool: the two-hand blend now, the last reach weight and why it last skipped.</summary>
    public string TwoDebug = ""; public static bool Debug;
    /// <summary>
    /// Both hands on the weapon (data/tuning.json game.anim.twoHand*): the library's sword clips swing with the right arm only, the left
    /// doing its own thing. When the off hand is free, two-bone IK puts it on the handle behind the sword hand (on a shaft, a forearm
    /// apart), elbow down and out, so a one-handed sword is swung with both arms and a two-handed one is actually held with two.
    /// </summary>
    void TwoHands(Skeleton3D sk, float dt)
    {
        if (_hl < 0) { _hl = sk.FindBone("hand_l"); _hr = sk.FindBone("hand_r"); }
        _two = Mathf.MoveToward(_two, OffGrip != null && IsInstanceValid(OffGrip) ? Mathf.Clamp(TwoHand, 0, 1) : 0f, dt * Tune.F("anim.twoHandBlend", 7f));
        if (Debug) TwoDebug = $"want {TwoHand:0.0} now {_two:0.00} grip {(OffGrip != null)}";
        if (_two < .01f || OffGrip == null || !IsInstanceValid(OffGrip) || _ua1 < 0 || _la < 0 || _hl < 0 || _hr < 0) return;
        if (_gripFor != OffGrip) { _gripFor = OffGrip; _gripAtt = null; for (Node? n = OffGrip.GetParent(); n != null; n = n.GetParent()) if (n is BoneAttachment3D ba) { _gripAtt = ba; break; } }
        if (_gripAtt == null || !OffGrip.IsInsideTree()) return;
        // the grip in the sword hand's bone space is rigid; placed on this frame's hand pose, in skeleton space
        var rel = _gripAtt.GlobalTransform.AffineInverse() * OffGrip.GlobalTransform;
        int ur = _ua2, lr = _ra; if (ur < 0 || lr < 0) return;
        float e = _two * _two * (3 - 2 * _two);
        var gripNow = sk.GetBoneGlobalPose(_hr) * rel.Origin;
        Vector3 SL = G(sk, _ua1); float lenL = SL.DistanceTo(G(sk, _la)) + G(sk, _la).DistanceTo(G(sk, _hl));
        // both hands meet near the middle: the clips hold the sword out to the right, beyond the left arm's reach (0.6-0.9 m from the left
        // shoulder for a 0.52 m arm), so the sword hand comes in toward the left shoulder first (the blade keeps its angle), as in a real
        // two-handed cut, then the left hand closes on the handle
        float need = SL.DistanceTo(gripNow) - lenL * Tune.F("anim.twoHandReach", .9f);
        // 2026-11-29: this now runs only over the authored two-handed clips (TH_*, tools/blender_anim/twohand.py), which already place
        // both hands. The sword hand is no longer pulled toward the left shoulder and the left hand is no longer re-wrapped (that dragged
        // the blade through the body over the one-handed clips); anim.twoHandPullMax / anim.twoHandWrap above 0 bring those back.
        float pullMax = Tune.F("anim.twoHandPullMax", 0f), wrap = Tune.F("anim.twoHandWrap", 0f);
        if (need > 0 && pullMax > 0)
        {
            var shift = (SL - gripNow).Normalized() * Mathf.Min(need, pullMax) * e;
            var gR = sk.GetBoneGlobalPose(_hr);
            ArmIK(sk, ur, lr, _hr, gR.Origin + shift, new Vector3(-Tune.F("anim.twoHandPoleOut", .55f), -1f, -.25f));
            SetGlobal(sk, _hr, gR.Basis);   // the sword keeps its angle
        }
        var gH = sk.GetBoneGlobalPose(_hl);
        // the palm closes on the handle, so the wrist sits beside it: the grip point less the palm's place from the wrist (data/avatar.json
        // hold.left), in the hand's authored orientation, which is kept
        var palm = sk.GetBoneGlobalRest(_hl).Basis.Orthonormalized().Inverse() * new Vector3(.08f, -.025f, 0f);
        var target = sk.GetBoneGlobalPose(_hr) * rel.Origin - gH.Basis.Orthonormalized() * palm;
        Vector3 W = G(sk, _hl);
        float far = SL.DistanceTo(target), w = e * Mathf.Clamp((lenL * 1.1f - far) / (lenL * .15f), 0, 1);
        if (Debug) TwoDebug += $" far {far:0.00} len {lenL:0.00} w {w:0.00} move {W.DistanceTo(target):0.00}";
        if (w < .01f) return;
        ArmIK(sk, _ua1, _la, _hl, W.Lerp(target, w), new Vector3(Tune.F("anim.twoHandPoleOut", .55f), -1f, -.25f));
        if (wrap > 0)
        {   // the hand wraps the handle the same way round as the sword hand (blended in), so the two fists stack on the grip
            var cur = sk.GetBoneGlobalPose(_hl).Basis.Orthonormalized();
            var want = (sk.GetBoneGlobalPose(_hr).Basis * new Basis(new Vector3(0, 0, 1), Mathf.Pi)).Orthonormalized();
            SetGlobal(sk, _hl, new Basis(new Quaternion(cur).Slerp(new Quaternion(want), w * wrap)));
        }
        else SetGlobal(sk, _hl, gH.Basis);
    }

    /// <summary>Two-bone arm IK in skeleton space: upper arm and forearm turn so the hand reaches T, the elbow toward pole (a direction).</summary>
    void ArmIK(Skeleton3D sk, int up, int low, int hand, Vector3 T, Vector3 pole)
    {
        var gU = sk.GetBoneGlobalPose(up); var gL = sk.GetBoneGlobalPose(low);
        Vector3 S = gU.Origin, E = gL.Origin, W = sk.GetBoneGlobalPose(hand).Origin; float a = S.DistanceTo(E), b = E.DistanceTo(W), len = a + b;
        if (a < 1e-4f || b < 1e-4f) return;
        var toT = T - S; if (toT.LengthSquared() < 1e-10f) return;
        float d = Mathf.Clamp(toT.Length(), Mathf.Abs(a - b) + len * .001f, len * .999f); var dir = toT.Normalized();
        float cosA = Mathf.Clamp((a * a + d * d - b * b) / (2 * a * d), -1, 1), sinA = Mathf.Sqrt(1 - cosA * cosA);
        var bend = pole - dir * pole.Dot(dir); if (bend.LengthSquared() < 1e-8f) bend = (E - S) - dir * (E - S).Dot(dir); if (bend.LengthSquared() < 1e-8f) return; bend = bend.Normalized();
        Vector3 E2 = S + dir * a * cosA + bend * a * sinA, W2 = S + dir * d;
        var q1 = Rot(E - S, E2 - S); var q2 = Rot(q1 * (W - E), W2 - E2);
        SetGlobal(sk, up, new Basis(q1) * gU.Basis); SetGlobal(sk, low, new Basis(q2 * q1) * gL.Basis);
    }
    /// <summary>Set by Player: 1 while airborne from a jump or a fall (not flying, swimming, rolling or attacking).</summary>
    public float Air;
    /// <summary>Set by Player: a melee weapon is in the right hand (its arm swings less in the run).</summary>
    public bool Armed;
    /// <summary>Set by Player: the roll's progress 0..1, or below 0 when not rolling.</summary>
    public float Roll = -1f;
    float _air; int _la = -1, _ra = -1, _sp3 = -1, _lowL = -1, _lowR = -1; bool _init2;
    void Init2(Skeleton3D sk)
    {
        if (_init2) return; _init2 = true;
        _la = sk.FindBone("lowerarm_l"); _ra = sk.FindBone("lowerarm_r"); _sp3 = sk.FindBone("spine_03");
        _lowL = _la; _lowR = _ra;
    }
    Vector3 G(Skeleton3D sk, int b) => b >= 0 ? sk.GetBoneGlobalPose(b).Origin : Vector3.Zero;

    /// <summary>
    /// The library's jump / fall clip holds both arms straight out to the sides (about 85 deg from hanging: it read as a T-pose in the air).
    /// While airborne each upper arm is brought down to data/tuning.json game.anim.airArmMax degrees (default 45), eased in and out.
    /// </summary>
    void AirArms(Skeleton3D sk, float dt)
    {
        Init2(sk);
        _air = Mathf.MoveToward(_air, Mathf.Clamp(Air, 0, 1), dt * 6f);
        if (_air < .01f) return;
        float maxUp = Mathf.DegToRad(Tune.F("anim.airArmMax", 45f)), e = _air * _air * (3 - 2 * _air);
        for (int ai = 0; ai < 2; ai++)
        {
            int up = ai == 0 ? _ua1 : _ua2, low = ai == 0 ? _la : _ra;
            if (up < 0 || low < 0) continue;
            var d = G(sk, low) - G(sk, up); if (d.LengthSquared() < 1e-8f) continue; d = d.Normalized();
            float elev = d.AngleTo(Vector3.Down); if (elev <= maxUp) continue;
            var axis = d.Cross(Vector3.Down); if (axis.LengthSquared() < 1e-8f) continue;
            Turn(sk, up, new Quaternion(axis.Normalized(), (elev - maxUp) * e));
        }
        // 2026-12-05: the legs hung straight down through the whole jump (a statue lifted and set down). The knees come up toward the top
        // of the arc, the lead leg higher (anim.airKnees radians at the apex, anim.airKneesBase on the way up and down), and reach down
        // again for the landing as the fall speeds up.
        if (_tl < 0 || _tr < 0 || _cl < 0 || _cr < 0) return;
        float apex = 1f - Mathf.Clamp(Mathf.Abs(AirVy) / Mathf.Max(.5f, Tune.F("anim.airApexVy", 5f)), 0, 1);
        float reach = AirVy < 0 ? Mathf.Clamp(-AirVy / Mathf.Max(.5f, Tune.F("anim.airReachVy", 9f)), 0, 1) : 0f;
        float k = e * (Tune.F("anim.airKneesBase", .25f) + Tune.F("anim.airKnees", .55f) * apex) * (1f - .7f * reach);
        Turn(sk, _tl, new Quaternion(Vector3.Right, -k * 1.15f)); Turn(sk, _cl, new Quaternion(Vector3.Right, k * 1.5f));
        Turn(sk, _tr, new Quaternion(Vector3.Right, -k * .55f)); Turn(sk, _cr, new Quaternion(Vector3.Right, k * 1.2f));
    }
    /// <summary>Set by Player: vertical speed (m/s, up +) while airborne.</summary>
    public float AirVy;

    static float Smooth(float a, float b, float x) { float t = Mathf.Clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }
    /// <summary>
    /// The roll (data/tuning.json game.anim.roll*): the library's only rolls (Roll, Roll_RM) are dive rolls (a flat launch, the hands,
    /// a flip over the head), so the roll is built here over a crouch: the back curls, knees come to the chest, arms tuck in, and the
    /// whole ball turns once forward about its own centre, resting on the ground, then opens back out. Skeleton space (faces +Z).
    /// </summary>
    void TuckRoll(Skeleton3D sk)
    {
        if (Roll < 0 || _pel < 0) return; Init2(sk);
        float u = Mathf.Clamp(Roll, 0, 1);
        float w = Smooth(0f, Tune.F("anim.rollTuckIn", .16f), u) * (1f - Smooth(Tune.F("anim.rollOpen", .74f), 1f, u));
        float th = Mathf.Tau * Smooth(Tune.F("anim.rollTurnFrom", .08f), Tune.F("anim.rollTurnTo", .8f), u);
        if (w < .001f) return;
        // the tuck
        float curl = Tune.F("anim.rollCurl", 1.05f) * w;
        Turn(sk, _sp1, new Quaternion(Vector3.Right, curl * .35f)); Turn(sk, _sp2, new Quaternion(Vector3.Right, curl * .35f)); Turn(sk, _sp3, new Quaternion(Vector3.Right, curl * .3f));
        Turn(sk, _head, new Quaternion(Vector3.Right, Tune.F("anim.rollHead", .5f) * w));
        float knee = Tune.F("anim.rollKnees", 1.0f) * w, shin = Tune.F("anim.rollShins", .9f) * w, arm = Tune.F("anim.rollArms", .7f) * w;
        Turn(sk, _tl, new Quaternion(Vector3.Right, -knee)); Turn(sk, _tr, new Quaternion(Vector3.Right, -knee));
        Turn(sk, _cl, new Quaternion(Vector3.Right, shin)); Turn(sk, _cr, new Quaternion(Vector3.Right, shin));
        Turn(sk, _ua1, new Quaternion(Vector3.Right, -arm)); Turn(sk, _ua2, new Quaternion(Vector3.Right, -arm));
        Turn(sk, _lowL, new Quaternion(Vector3.Right, -arm * .8f)); Turn(sk, _lowR, new Quaternion(Vector3.Right, -arm * .8f));
        // the turn: about the ball's centre, which rests a radius above the ground
        float hip = Mathf.Max(.01f, sk.GetBoneGlobalRest(_pel).Origin.Y);
        var P = G(sk, _pel); var C0 = (P + G(sk, _sp3 >= 0 ? _sp3 : _sp2) + G(sk, _cl) + G(sk, _cr)) / 4f;
        var q = new Quaternion(Vector3.Right, th);
        Turn(sk, _pel, q);
        var Cn = P + q * (C0 - P); var T = new Vector3(C0.X, hip * Tune.F("anim.rollRadius", .5f), C0.Z);
        int par = sk.GetBoneParent(_pel); var pb = par >= 0 ? sk.GetBoneGlobalPose(par).Basis : Basis.Identity;
        sk.SetBonePosePosition(_pel, sk.GetBonePosePosition(_pel) + pb.Inverse() * ((T - Cn) * w));
    }

    /// <summary>Set by Player (and RemoteHero): the hop dodge's progress 0..1, or below 0 when not hopping; HopSide 0 = the back hop,
    /// -1 / +1 = a side step to the hero's left / right.</summary>
    public float Hop = -1f; public int HopSide;
    /// <summary>
    /// The side step and the back hop (data/tuning.json game.anim.hop* / side*), built over the same crouch as the roll (2026-12-05):
    /// - back hop: the whole body lifts off in a small arc (anim.hopHeight of the hip height), leaning back at the take-off, knees tucked
    ///   up in the air, the chest and head kept toward the front; it lands facing forward.
    /// - side step: low and upright, a small hop (anim.sideHop); the leading leg reaches out to the side first, the trailing leg pushes off
    ///   and then shuffles in after it; the back tips a little into the step while the head stays level.
    /// The travel itself is the body's (PlayerCombat.BackstepTick). Skeleton space (faces +Z).
    /// </summary>
    void HopPose(Skeleton3D sk)
    {
        if (Hop < 0 || _pel < 0) return; Init2(sk);
        float u = Mathf.Clamp(Hop, 0, 1), hip = Mathf.Max(.01f, sk.GetBoneGlobalRest(_pel).Origin.Y);
        int par = sk.GetBoneParent(_pel); var pb = par >= 0 ? sk.GetBoneGlobalPose(par).Basis : Basis.Identity;
        if (HopSide == 0)
        {
            float w = Smooth(0f, .12f, u) * (1f - Smooth(.82f, 1f, u));
            float arc = Mathf.Sin(Mathf.Pi * Mathf.Clamp((u - .06f) / .72f, 0, 1));   // in the air from 6 % to 78 %
            float tuck = Mathf.Sin(Mathf.Pi * Mathf.Clamp((u - .12f) / .6f, 0, 1));
            // the whole body tips back at the take-off and comes upright for the landing
            Turn(sk, _pel, new Quaternion(Vector3.Right, -Tune.F("anim.hopTilt", .28f) * arc * (1f - u * .6f)));
            float knee = Tune.F("anim.hopKnees", .85f) * tuck, shin = Tune.F("anim.hopShins", 1.0f) * tuck;
            Turn(sk, _tl, new Quaternion(Vector3.Right, -knee)); Turn(sk, _tr, new Quaternion(Vector3.Right, -knee));
            Turn(sk, _cl, new Quaternion(Vector3.Right, shin)); Turn(sk, _cr, new Quaternion(Vector3.Right, shin));
            // the chest leans back over toward the front (eyes on the foe); arms come forward a little for balance
            Turn(sk, _sp2, new Quaternion(Vector3.Right, Tune.F("anim.hopChest", .2f) * w)); Turn(sk, _head, new Quaternion(Vector3.Right, Tune.F("anim.hopHead", .12f) * w));
            var qa = new Quaternion(Vector3.Right, -Tune.F("anim.hopArms", .35f) * w); Turn(sk, _ua1, qa); Turn(sk, _ua2, qa);
            float lift = Tune.F("anim.hopHeight", .3f) * hip * arc - Tune.F("anim.hopLand", .06f) * hip * Smooth(.78f, .9f, u) * (1f - Smooth(.9f, 1f, u));
            sk.SetBonePosePosition(_pel, sk.GetBonePosePosition(_pel) + pb.Inverse() * new Vector3(0, lift, 0));
            return;
        }
        // side step: which side is which in skeleton space (the right thigh's side is the hero's right)
        if (_tl < 0 || _tr < 0) return;
        float rx = G(sk, _tr).X - G(sk, _tl).X; float lx = HopSide * (rx >= 0 ? 1f : -1f);   // the step's direction along skeleton X
        float sgn = lx >= 0 ? 1f : -1f;
        int leadT = HopSide > 0 ? _tr : _tl, trailT = HopSide > 0 ? _tl : _tr, leadC = HopSide > 0 ? _cr : _cl, trailC = HopSide > 0 ? _cl : _cr;
        float ws = Smooth(0f, .1f, u) * (1f - Smooth(.8f, 1f, u));
        float reach = Tune.F("anim.sideReach", .42f) * Mathf.Sin(Mathf.Pi * Mathf.Clamp(u / .6f, 0, 1));
        float push = Tune.F("anim.sidePush", .22f) * Mathf.Sin(Mathf.Pi * Mathf.Clamp(u / .35f, 0, 1));
        float follow = Tune.F("anim.sideFollow", .2f) * Mathf.Sin(Mathf.Pi * Mathf.Clamp((u - .3f) / .55f, 0, 1));
        // a turn about the forward axis (Z) by +a swings a hanging leg toward +X
        Turn(sk, leadT, new Quaternion(Vector3.Back, sgn * reach));
        Turn(sk, trailT, new Quaternion(Vector3.Back, sgn * (follow - push)));
        // the trailing foot lifts as it shuffles in, the leading knee gives on the landing
        float trailLift = Tune.F("anim.sideShuffle", .5f) * Mathf.Sin(Mathf.Pi * Mathf.Clamp((u - .3f) / .5f, 0, 1));
        Turn(sk, trailT, new Quaternion(Vector3.Right, -trailLift * .6f)); Turn(sk, trailC, new Quaternion(Vector3.Right, trailLift));
        float give = Tune.F("anim.sideGive", .25f) * Smooth(.4f, .6f, u) * (1f - Smooth(.75f, 1f, u));
        Turn(sk, leadT, new Quaternion(Vector3.Right, -give * .6f)); Turn(sk, leadC, new Quaternion(Vector3.Right, give));
        // upright: the back tips a little into the step, the head stays level
        float lean = Tune.F("anim.sideLean", .12f) * ws;
        Turn(sk, _sp1, new Quaternion(Vector3.Back, -sgn * lean)); Turn(sk, _head, new Quaternion(Vector3.Back, sgn * lean));
        float hop = Tune.F("anim.sideHop", .1f) * hip * Mathf.Sin(Mathf.Pi * Mathf.Clamp((u - .05f) / .5f, 0, 1));
        sk.SetBonePosePosition(_pel, sk.GetBonePosePosition(_pel) + pb.Inverse() * new Vector3(0, hop - Tune.F("anim.sideDrop", .06f) * hip * ws, 0));
    }

    /// <summary>
    /// Life on top of the run (data/feel.json "life"): the back leans into acceleration (forward when speeding up, back when stopping) while
    /// the head counters most of it to stay level; the torso turns toward a locked foe while the legs follow the step (lock-on strafing);
    /// the arms swing wider when the body moves faster than the clip's top rate (the clip's own swing is amplified around its mean pose).
    /// </summary>
    void Life(Skeleton3D sk, float dt)
    {
        Feel.Load();
        float accK = Tune.F("life.accelLean", .028f), accMax = Tune.F("life.accelLeanMax", .16f);
        _acc = Mathf.Lerp(_acc, Mathf.Clamp(Accel * accK, -accMax, accMax), 1f - Mathf.Exp(-Tune.F("life.accelSmooth", 6f) * dt));
        if (Mathf.Abs(_acc) > .002f)
        {
            Turn(sk, _sp1, new Quaternion(Vector3.Right, _acc * .6f)); Turn(sk, _sp2, new Quaternion(Vector3.Right, _acc * .4f));
            Turn(sk, _head, new Quaternion(Vector3.Right, -_acc * Tune.F("life.headStab", .75f)));
        }
        // 2026-12-05: the run / sprint clips lean the trunk well forward; with the chibi's big head that read as running hunched, face to
        // the ground. The back comes up with speed (life.runUpright radians at life.runUprightAt m/s), the head a little more.
        float up = Tune.F("life.runUpright", .22f) * Mathf.Clamp(Speed / Mathf.Max(.5f, Tune.F("life.runUprightAt", 7f)), 0, 1);
        _up = Mathf.Lerp(_up, Roll < 0 && Hop < 0 && Air < .5f ? up : 0f, 1f - Mathf.Exp(-8f * dt));
        if (_up > .002f)
        {
            Turn(sk, _sp1, new Quaternion(Vector3.Right, -_up * .5f)); Turn(sk, _sp2, new Quaternion(Vector3.Right, -_up * .5f));
            Turn(sk, _head, new Quaternion(Vector3.Right, -_up * Tune.F("life.runHeadUp", .6f)));
        }
        _ty = Mathf.Lerp(_ty, TorsoYaw, 1f - Mathf.Exp(-10f * dt));
        if (Mathf.Abs(_ty) > .003f)
        {   // the hips follow the legs, the chest turns back toward the foe (spread over the spine), the head finishes the turn
            var q = new Quaternion(Vector3.Up, _ty * .35f); Turn(sk, _sp1, q); Turn(sk, _sp2, q); Turn(sk, _head, new Quaternion(Vector3.Up, _ty * .3f));
        }
        float amp = Mathf.Clamp(Over, 0, 1) * Tune.F("life.armSwingExtra", .35f);
        for (int ai = 0; ai < 2; ai++)   // (no array per frame: this ran every physics frame)
        {
            int b = ai == 0 ? _ua1 : _ua2; bool first = ai == 0;
            if (b < 0) continue; var cur = sk.GetBonePoseRotation(b);
            if (!_mInit) { _m1 = first ? cur : _m1; _m2 = first ? _m2 : cur; }
            ref var mean = ref (first ? ref _m1 : ref _m2);
            mean = mean.Slerp(cur, 1f - Mathf.Exp(-2f * dt)).Normalized();
            // the sword arm swings less while armed: the clips pump an empty fist, and a blade held at a right angle to the forearm
            // pointed straight up, then behind, then at the ground on every stride (tuning life.armedSwingDamp)
            float k = (1 + amp) * (!first && Armed ? 1f - Tune.F("life.armedSwingDamp", .45f) : 1f);
            if (Mathf.Abs(k - 1f) < .01f || Speed < .5f) continue;
            var dev = (mean.Inverse() * cur).Normalized(); float ang = dev.GetAngle(); if (ang < .001f || ang > 1.2f) continue;
            sk.SetBonePoseRotation(b, (mean * new Quaternion(dev.GetAxis().Normalized(), ang * k)).Normalized());
        }
        _mInit = true;
    }

    /// <summary>Set by Player: 1 while an authored attack clip (atk_*) plays on the ground.</summary>
    public float Twist; float _tw; public float TwistNow;
    /// <summary>
    /// 2026-12-05: the authored swings (tools/blender_anim/attacks.py) coil the chest up to ~60 deg on top of ~30 deg of hips. On the
    /// chibi body (one block of a torso, the big head turning with it) that read as the hero spinning round to show the back on every
    /// cut. Past anim.twistFree degrees (the guard's own turn stays as it is) the body is turned back by anim.twistDamp of the excess
    /// about the hips, and both legs are bent back so the feet stay where the clip planted them.
    /// </summary>
    void TwistDampen(Skeleton3D sk, float dt)
    {
        _tw = Mathf.MoveToward(_tw, Mathf.Clamp(Twist, 0, 1), dt * 6f); TwistNow = 0;
        float k = Tune.F("anim.twistDamp", .5f) * _tw;
        if (k < .005f || _pel < 0 || _ua1 < 0 || _ua2 < 0 || _tl < 0 || _tr < 0 || _fl < 0 || _fr < 0) return;
        Vector3 Flat(Vector3 v) => new(v.X, 0, v.Z);
        var now = Flat(G(sk, _ua2) - G(sk, _ua1)); var rest = Flat(sk.GetBoneGlobalRest(_ua2).Origin - sk.GetBoneGlobalRest(_ua1).Origin);
        if (now.LengthSquared() < 1e-6f || rest.LengthSquared() < 1e-6f) return;
        float a = rest.SignedAngleTo(now, Vector3.Up), free = Mathf.DegToRad(Tune.F("anim.twistFree", 40f));
        float over = Mathf.Sign(a) * Mathf.Max(0, Mathf.Abs(a) - free); if (Mathf.Abs(over) < .002f) return;
        TwistNow = Mathf.RadToDeg(a);
        var footL = sk.GetBoneGlobalPose(_fl); var footR = sk.GetBoneGlobalPose(_fr);
        Turn(sk, _pel, new Quaternion(Vector3.Up, -over * k));
        Leg(sk, _tl, _cl, _fl, footL); Leg(sk, _tr, _cr, _fr, footR);
    }

    /// <summary>Set by Player each physics frame (PlayerCombatChoreo.cs): the swing's progress 0..1 (below 0: no swing), its impact
    /// fraction, the body move (TwinRealms.Choreo.Move), which way the hips coil first (+1 forehand, -1 backhand), the size, and the dash.</summary>
    public float AtkU = -1f, AtkHit = .5f, AtkSide = 1f, AtkAmp = 1f; public int AtkMove; public bool AtkDash;
    float _dashW, _chW;
    /// <summary>
    /// Whole-body attack choreography (2026-12-06, the owner: "it uses the whole body ... not just standing in one place swinging with
    /// one arm"), laid over the attack clip in three beats: anticipation (the hips coil away and the body loads: crouch, wind-up lift),
    /// the blow (the hips unwind through it, the lead foot strides out, the chest drives forward, the free arm flings out for balance),
    /// and the follow-through that eases back into the guard by the end of the swing. Per move (data/choreo.json):
    /// step = a short cross step; lunge = deep front-foot lunge, the back leg long; sweep = wide low stance and a big hip turn; spin = a
    /// full turn of the body through the blow; rise = crouch, then up off the ground with the chest arched (the launcher); slam = up into
    /// the air in the wind-up, down into a deep crouch on the blow; dash = low running lean, long stride (also while the dash-strike runs in).
    /// The feet are re-planted with leg IK where the move puts them (not during a spin or in the air). Skeleton space (faces +Z).
    /// Tuning game.choreo.*: amp (all moves), and per beat stance / coil / stride / lift multipliers.
    /// </summary>
    void Choreo(Skeleton3D sk, float dt)
    {
        _dashW = Mathf.MoveToward(_dashW, AtkDash ? 1f : 0f, dt * 9f);
        _chW = Mathf.MoveToward(_chW, AtkU >= 0 ? 1f : 0f, dt * 8f);   // a swing cut short eases out instead of snapping
        if ((_chW < .005f && _dashW < .005f) || _pel < 0 || _tl < 0 || _tr < 0 || _cl < 0 || _cr < 0 || _fl < 0 || _fr < 0) return;
        Init2(sk);
        float amp = AtkAmp * Tune.F("choreo.amp", 1f) * _chW; if (amp < .001f && _dashW < .005f) return;
        float hip = Mathf.Max(.01f, sk.GetBoneGlobalRest(_pel).Origin.Y);
        int par = sk.GetBoneParent(_pel); var pb = par >= 0 ? sk.GetBoneGlobalPose(par).Basis : Basis.Identity;
        float sR = G(sk, _tr).X - G(sk, _tl).X >= 0 ? 1f : -1f;   // skeleton X sign of the hero's right
        var footL = sk.GetBoneGlobalPose(_fl); var footR = sk.GetBoneGlobalPose(_fr);
        float u = Mathf.Clamp(AtkU, 0, 1), h = Mathf.Clamp(AtkHit, .12f, .88f);
        float s = Smooth(0f, .14f, u) * (1f - Smooth(.7f, 1f, u));                // the stance, in and back out into the guard
        float a = Smooth(0f, h * .85f, u) * (1f - Smooth(h * .85f, h, u));        // anticipation: the load before the blow
        float r = Smooth(h * .65f, h, u) * (1f - Smooth(h + .1f, 1f, u));          // the blow and its follow-through
        float drop = 0, stride = 0, trail = 0, widen = 0, coil = 0, unwind = 0, lean = 0, back = 0, lift = 0, off = 0, spin = 0, tuck = 0;
        bool leadR = false;
        switch ((TwinRealms.Choreo.Move)AtkMove)
        {
            case TwinRealms.Choreo.Move.Step: drop = .08f; stride = .26f; trail = .1f; coil = .3f; unwind = .42f; lean = .14f; back = .06f; off = .55f; break;
            case TwinRealms.Choreo.Move.Lunge: drop = .22f; stride = .55f; trail = .32f; coil = .12f; unwind = .16f; lean = .32f; back = .1f; off = .85f; leadR = true; break;
            case TwinRealms.Choreo.Move.Sweep: drop = .15f; stride = .14f; trail = .08f; widen = .2f; coil = .5f; unwind = .72f; lean = .12f; back = .05f; off = .75f; break;
            case TwinRealms.Choreo.Move.Spin: drop = .12f; widen = .12f; coil = .25f; lean = .1f; off = .95f; spin = 1f; break;
            case TwinRealms.Choreo.Move.Rise: drop = .24f; stride = .12f; coil = .15f; unwind = .2f; lean = .22f; back = .34f; lift = .3f; off = .7f; tuck = .4f; break;
            case TwinRealms.Choreo.Move.Slam: drop = .3f; stride = .2f; trail = .1f; coil = .1f; lean = .5f; back = .32f; lift = .36f; off = .45f; tuck = .7f; break;
            case TwinRealms.Choreo.Move.Dash: drop = .2f; stride = .58f; trail = .34f; coil = .1f; unwind = .2f; lean = .4f; back = .08f; off = .85f; leadR = true; break;
        }
        float kSt = Tune.F("choreo.stance", 1f), kCo = Tune.F("choreo.coil", 1f), kSd = Tune.F("choreo.stride", 1f), kLi = Tune.F("choreo.lift", 1f);
        drop *= kSt * amp; widen *= kSt * amp; coil *= kCo * amp; unwind *= kCo * amp; stride *= kSd * amp; trail *= kSd * amp; lift *= kLi * amp;
        lean *= amp; back *= amp; off *= amp; tuck *= amp;
        // the hips: down (or up for the launcher / the slam's leap), toward the lead foot
        float y, z = stride * .22f * hip * r;
        if ((TwinRealms.Choreo.Move)AtkMove == TwinRealms.Choreo.Move.Rise) y = -drop * hip * a + lift * hip * r;
        else if ((TwinRealms.Choreo.Move)AtkMove == TwinRealms.Choreo.Move.Slam) y = lift * hip * a - drop * hip * r;
        else y = -drop * hip * (.45f * s + .55f * r);
        float pitch = lean * r - back * a;   // the chest: loads back, drives forward through the blow
        if ((TwinRealms.Choreo.Move)AtkMove == TwinRealms.Choreo.Move.Rise) pitch = lean * a - back * r;   // down into the crouch, arched up on the way out
        // the dash: a low forward run, whatever the swing is doing
        if (_dashW > .005f)
        {
            float dw = _dashW * _dashW * (3 - 2 * _dashW);
            y -= Tune.F("choreo.dashDrop", .2f) * hip * dw; pitch += Tune.F("choreo.dashLean", .45f) * dw; off = Mathf.Max(off, .9f * dw);
            stride = Mathf.Max(stride, Tune.F("choreo.dashStride", .5f) * dw); trail = Mathf.Max(trail, .35f * dw); r = Mathf.Max(r, dw); leadR = leadR || dw > .5f;
        }
        float yaw = sR * AtkSide * (coil * a - unwind * r);
        float sp = spin > 0 ? Smooth(h - .22f, h + .2f, u) : 0f;   // the spin: one whole turn through the blow (0 and 1 are the same pose)
        if (sp > 0 && sp < 1) yaw += sR * AtkSide * Mathf.Tau * sp;
        // whole body: the hips' turn and place
        if (Mathf.Abs(yaw) > .0005f) Turn(sk, _pel, new Quaternion(Vector3.Up, yaw));
        sk.SetBonePosePosition(_pel, sk.GetBonePosePosition(_pel) + pb.Inverse() * new Vector3(0, y, z));
        // the back and the head (the head keeps the eyes on the foe: it gives back most of the hips' turn and the chest's pitch)
        if (Mathf.Abs(pitch) > .0005f) { var q = new Quaternion(Vector3.Right, pitch * .5f); Turn(sk, _sp1, q); Turn(sk, _sp2, q); }
        float headYaw = sp > 0 && sp < 1 ? 0f : -yaw * .55f;
        Turn(sk, _head, new Quaternion(Vector3.Up, headYaw) * new Quaternion(Vector3.Right, -pitch * .6f));
        // the free arm flings out to the side for balance through the blow (not while both hands hold the weapon)
        if (off > .001f && _ua1 >= 0 && TwoHand < .5f)
        {
            float fl = off * (.3f * a + r);
            Turn(sk, _ua1, new Quaternion(Vector3.Back, -sR * Tune.F("choreo.offArm", .9f) * fl) * new Quaternion(Vector3.Right, AtkSide * .35f * fl));
            if (_la >= 0) Turn(sk, _la, new Quaternion(Vector3.Right, -.4f * fl));
        }
        // the legs: re-planted where the move puts the feet (lead foot out, back foot long, wider for a sweep); in the spin and in the air
        // the legs go with the body (tucked up for the launcher and the leap)
        bool airborne = y > .04f * hip;
        if ((sp <= 0 || sp >= 1) && !airborne)
        {
            float wX = widen * hip * s;
            var lead = leadR ? footR : footL; var rear = leadR ? footL : footR; float leadSide = leadR ? sR : -sR;
            lead.Origin += new Vector3(leadSide * wX, 0, stride * hip * (r * .9f + a * .15f));
            rear.Origin += new Vector3(-leadSide * wX, 0, -trail * hip * r);
            if (leadR) { Leg(sk, _tr, _cr, _fr, lead); Leg(sk, _tl, _cl, _fl, rear); }
            else { Leg(sk, _tl, _cl, _fl, lead); Leg(sk, _tr, _cr, _fr, rear); }
        }
        else if (airborne && tuck > 0)
        {
            float k = tuck * Mathf.Clamp(y / Mathf.Max(.01f, lift * hip + .001f), 0, 1);
            Turn(sk, _tl, new Quaternion(Vector3.Right, -k * 1.1f)); Turn(sk, _cl, new Quaternion(Vector3.Right, k * 1.5f));
            Turn(sk, _tr, new Quaternion(Vector3.Right, -k * .6f)); Turn(sk, _cr, new Quaternion(Vector3.Right, k * 1.1f));
        }
    }

    /// <summary>Pre-multiplies a skeleton-space rotation onto a bone's current global pose (its children follow).</summary>
    static void Turn(Skeleton3D sk, int b, Quaternion q)
    {
        if (b < 0) return;
        int par = sk.GetBoneParent(b); var pg = par >= 0 ? sk.GetBoneGlobalPose(par).Basis.Orthonormalized() : Basis.Identity;
        var g = sk.GetBoneGlobalPose(b).Basis.Orthonormalized();
        sk.SetBonePoseRotation(b, (pg.Inverse() * (new Basis(q) * g)).GetRotationQuaternion().Normalized());
    }

    /// <summary>Two-bone leg IK in skeleton space: thigh and shin turn so the ankle is back where the clip had it, the knee forward; the foot keeps the clip's angle.</summary>
    static void Leg(Skeleton3D sk, int thigh, int calf, int foot, Transform3D footWas)
    {
        var gH = sk.GetBoneGlobalPose(thigh); var gK = sk.GetBoneGlobalPose(calf); var gA = sk.GetBoneGlobalPose(foot);
        Vector3 H = gH.Origin, K = gK.Origin, A = gA.Origin, T = footWas.Origin; float a = H.DistanceTo(K), b = K.DistanceTo(A), len = a + b;
        if (a < len * .05f || b < len * .05f) return;
        var toT = T - H; if (toT.LengthSquared() < 1e-10f) return;
        float d = Mathf.Clamp(toT.Length(), Mathf.Abs(a - b) + len * .001f, len * .999f); var dir = toT.Normalized();
        float cosA = Mathf.Clamp((a * a + d * d - b * b) / (2 * a * d), -1, 1), sinA = Mathf.Sqrt(1 - cosA * cosA);
        var pole = K + Vector3.Back * len - H;   // ahead of the knee (the model faces +Z)
        var bend = pole - dir * pole.Dot(dir); if (bend.LengthSquared() < 1e-10f) bend = (K - H) - dir * (K - H).Dot(dir); if (bend.LengthSquared() < 1e-10f) return; bend = bend.Normalized();
        Vector3 K2 = H + dir * a * cosA + bend * a * sinA, A2 = H + dir * d;
        var q1 = Rot(K - H, K2 - H); var q2 = Rot(q1 * (A - K), A2 - K2);
        SetGlobal(sk, thigh, new Basis(q1) * gH.Basis); SetGlobal(sk, calf, new Basis(q2 * q1) * gK.Basis); SetGlobal(sk, foot, footWas.Basis);
    }
    static void SetGlobal(Skeleton3D sk, int bone, Basis global)
    {
        int par = sk.GetBoneParent(bone); var pg = par >= 0 ? sk.GetBoneGlobalPose(par).Basis : Basis.Identity;
        sk.SetBonePoseRotation(bone, (pg.Inverse() * global).Orthonormalized().GetRotationQuaternion().Normalized());
    }
    static Quaternion Rot(Vector3 from, Vector3 to)
    {
        from = from.Normalized(); to = to.Normalized(); float dt = Mathf.Clamp(from.Dot(to), -1, 1);
        if (dt > .99999f) return Quaternion.Identity;
        var axis = from.Cross(to); if (axis.LengthSquared() < 1e-8f) axis = from.Cross(Vector3.Right).LengthSquared() > 1e-6f ? from.Cross(Vector3.Right) : from.Cross(Vector3.Up);
        return new Quaternion(axis.Normalized(), Mathf.Acos(dt));
    }
}
