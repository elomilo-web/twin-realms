"""
Every attack animation of the hero, authored on the rig (2026-11-30). Replaces the library's sword clips for all attack styles.

Run inside Blender with assets/models/anim/UAL2_Standard.glb imported (the same scene as twohand.py):
    exec(open(r"<repo>/tools/blender_anim/twohand.py").read()); exec(open(r"<repo>/tools/blender_anim/attacks.py").read())
    report = build_attacks(); export(r"<repo>/assets/models/anim/TR_TwoHand.glb")
Then: godot --headless --path . --import ; godot --headless --path . -- --bake-anims   (data/avatar.json attackAnims name the clips)

The feel asked for: flowing swings that hang for a beat and then snap back (Elden Ring). Every swing has the same phrase:
  coil      the body winds up away from the blow, slowly, and settles at the top
  strike    the hips turn first, the chest follows, the blade comes last and fastest; it lands at `hit`
  carry     the blade runs on past the target and overshoots a little
  hang      the pose is held: the weight of the blow (the delay)
  snap      a quick return to the guard
A swing is given as three poses (W = wound up, H = the blow landing, F = carried through) and its timing; the in-between keys are
made from them. Motion between keys is a cubic curve through all of them (no stop at each key, as the first clips had); it stops only
where a key says so (the top of the coil, the hang).
"""
import math
from mathutils import Vector


# ----------------------------------------------------------------------------------------------- smooth sampling (replaces twohand.sample)
def sample(keys, t):
    """Cubic Hermite through the keys in time: tangents from the neighbours, zero at keys marked stop and at both ends."""
    n = len(keys)
    if t <= keys[0]["t"]: i = 0; s = 0.0
    elif t >= keys[-1]["t"]: i = n - 2; s = 1.0
    else:
        i = max(j for j in range(n - 1) if keys[j]["t"] <= t)
        s = (t - keys[i]["t"]) / (keys[i + 1]["t"] - keys[i]["t"])
    k0, k1 = keys[i], keys[i + 1]; h = k1["t"] - k0["t"]

    def val(k, name): return k.get(name, keys[0][name])

    def tangent(j, name):
        if keys[j].get("stop") or j == 0 or j == n - 1: return None
        a, b, c = val(keys[j - 1], name), val(keys[j], name), val(keys[j + 1], name)
        da, db = keys[j]["t"] - keys[j - 1]["t"], keys[j + 1]["t"] - keys[j]["t"]
        if isinstance(b, (tuple, list, Vector)):
            a, b, c = Vector(a), Vector(b), Vector(c)
        return ((b - a) / da + (c - b) / db) * 0.5

    h00 = 2 * s ** 3 - 3 * s ** 2 + 1; h10 = s ** 3 - 2 * s ** 2 + s; h01 = -2 * s ** 3 + 3 * s ** 2; h11 = s ** 3 - s ** 2
    out = {}
    for name in keys[0]:
        if name in ("t", "e", "stop"): continue
        a, b = val(k0, name), val(k1, name)
        if isinstance(a, str): out[name] = a; continue
        vec = isinstance(a, (tuple, list, Vector))
        if vec: a, b = Vector(a), Vector(b)
        m0, m1 = tangent(i, name), tangent(i + 1, name)
        zero = (a * 0.0) if vec else 0.0
        v = a * h00 + (m0 if m0 is not None else zero) * (h10 * h) + b * h01 + (m1 if m1 is not None else zero) * (h11 * h)
        out[name] = v.normalized() if name == "blade" else v
    return out


# ----------------------------------------------------------------------------------------------- poses and the phrase
def P(cyaw, pyaw, lean, pel, grip, blade, **kw):
    """A pose: chest yaw, hip yaw, lean (degrees); pel = hips (right, forward, up) from the stance; grip and blade in the chest's frame."""
    d = dict(cyaw=float(cyaw), pyaw=float(pyaw), lean=float(lean), pel=tuple(pel), grip=tuple(grip), blade=tuple(blade)); d.update(kw)
    return d


def mix(a, b, u, **over):
    out = {}
    for k in set(a) | set(b):
        x, y = a.get(k, b.get(k)), b.get(k, a.get(k)); w = over.get(k, u)
        if isinstance(x, str): out[k] = x
        elif k == "blade": out[k] = tuple(_slerp_dir(Vector(x), Vector(y), max(0.0, min(1.0, w))))
        elif isinstance(x, (tuple, list)): out[k] = tuple(Vector(x).lerp(Vector(y), w))
        else: out[k] = x + (y - x) * w
    return out


STANCE1 = dict(hip=0.865, footL=(-0.15, 0.20, 8.0, 0.0), footR=(0.17, -0.24, 45.0, 0.0))
STANCE2 = dict(hip=0.83, footL=(-0.17, 0.24, 8.0, 0.0), footR=(0.19, -0.30, 50.0, 0.0))
G1 = P(-22, -14, 5, (0, -0.02, 0), (0.26, 0.14, -0.24), (0.08, 0.38, 0.92))          # one-handed guard (TR_Guard_Shield)
G2 = P(-24, -18, 6, (0, -0.03, 0), (0.08, 0.28, -0.30), (-0.10, 0.62, 0.78))         # two-handed guard (TH_Idle)
LEFT1 = dict(lhand=(-0.12, 0.40, -0.10), lcurl=0.9, lroll=-45.0, poleL=(-0.8, -0.2, -0.8))


def _key(t, pose, st, two, stop=False, footL=None, footR=None):
    k = dict(t=t, cyaw=pose["cyaw"], pyaw=pose["pyaw"], lean=pose["lean"], hyaw=pose["cyaw"] * 0.15,
             pel=(pose["pel"][0], pose["pel"][1], st["hip"] + pose["pel"][2]), grip=pose["grip"], blade=pose["blade"])
    fr = list(st["footR"]); fr[2] = st["footR"][2] - max(0.0, pose["pyaw"]) * 0.8       # the back foot turns in as the hips come round
    k["footL"] = tuple(footL or st["footL"]); k["footR"] = tuple(footR or fr)
    if not two:
        k["mode"] = "one"
        for n, v in LEFT1.items(): k[n] = pose.get(n, v)
    if stop: k["stop"] = True
    return k


RETURN_TO_HOLD = 0.20


def swing(W, H, F, secs, hit, two=False, via=None, step=0.0, hang=0.30, coil=0.60, pre=None, snap=0.14, guard=None):
    """The phrase from three poses. hit = when the blow lands (fraction of the clip). via = a pose the strike passes through (wide
    sweeps). step = metres the front foot goes forward with the blow. hang = share of the time after the blow that the pose is held."""
    st = STANCE2 if two else STANCE1; G = guard or (G2 if two else G1)     # guard = the pose the swing starts from and returns to (fists up for the punches)
    fl = st["footL"]; fwd = (fl[0], fl[1] + step, fl[2], 0.0); mid = (fl[0], fl[1] + step * 0.55, fl[2], 0.055 if step else 0.0)
    after = 1.0 - hit
    dip = pre or mix(G, W, 0.5)
    if not pre: dip["lean"] += 3.0; dip["pel"] = (dip["pel"][0], dip["pel"][1], dip["pel"][2] - 0.012)     # a small sink before the rise
    lead = via or mix(W, H, 0.5, pyaw=0.85, pel=0.75, cyaw=0.6, blade=0.42, grip=0.45)        # hips first, the blade last
    over = mix(H, F, 1.1); over["blade"] = F["blade"]
    keys = [
        _key(0.0, G, st, two),
        _key(hit * 0.30, dip, st, two),
        _key(hit * coil, W, st, two, stop=True),
        _key(hit * (coil + 0.08), mix(W, H, 0.05), st, two),
        _key(hit * 0.86, lead, st, two, footL=mid if step else None),
        _key(hit, H, st, two, footL=fwd if step else None),
        _key(hit + after * 0.15, mix(H, F, 0.66), st, two, footL=fwd if step else None),
        _key(hit + after * 0.34, over, st, two, stop=True, footL=fwd if step else None),
        _key(hit + after * (0.34 + hang), mix(over, F, 1.0, lean=0.6), st, two, stop=True, footL=fwd if step else None),
        _key(hit + after * (0.34 + hang + 0.18), mix(F, G, 0.82), st, two, footL=(fl[0], fl[1] + step * 0.4, fl[2], 0.03) if step else None),
        _key(1.0, G, st, two),
    ]
    # the snap back gets `snap` more seconds than its share (quick, but a return you can follow, not a jump); the rest keeps its timing
    th = hit + after * (0.34 + hang); total = secs + snap
    for k in keys:
        k["t"] = k["t"] * secs / total if k["t"] <= th + 1e-6 else (th * secs + (k["t"] - th) / (1.0 - th) * ((1.0 - th) * secs + snap)) / total
    # loop round 3: measured across all 25 swings, the return to guard (0.33-0.45 s) was longer than the held beat before it
    # (0.10-0.38 s) and often longer than the blow itself. The style asked for is the other way round: hold, then a snappy recovery.
    # A fifth of the return's time goes to the hold instead; clip lengths and hit moments do not change.
    for k in keys[8:10]: k["t"] = 1.0 - (1.0 - k["t"]) * (1.0 - RETURN_TO_HOLD)
    return total, keys, hit * secs / total


# ----------------------------------------------------------------------------------------------- the swings
ATTACKS = {}     # attackAnims id -> (clip name, secs, keys, hit)


def add(anim_id, clip, sw):
    secs, keys, hit = sw
    ATTACKS[anim_id] = (clip, secs, keys, hit)
    CLIPS[clip] = (secs, keys, False)


# ---- one-handed (sword, katana, axe, mace, dagger, rapier, scimitar, flail, whip, the odd weapons; fists and claws use the punches)
add("slashA", "AT_Slash_A", swing(      # from the right shoulder down across to the left hip
    # loop pass 1: the weight goes back on the coil and drops into the blow (deeper knees, a short step, more lean), and the shield
    # arm swings back to the left side as the body turns instead of standing in front of the swing
    P(-60, -32, -4, (0.05, -0.10, -0.02), (0.32, 0.02, 0.14), (0.38, -0.62, 0.68), lhand=(-0.10, 0.42, -0.06)),
    P(14, 10, 18, (-0.02, 0.10, -0.10), (0.10, 0.46, -0.16), (-0.22, 0.97, -0.08), lhand=(-0.24, 0.24, -0.22)),
    P(48, 18, 24, (-0.04, 0.12, -0.13), (-0.08, 0.32, -0.38), (-0.72, 0.42, -0.55), lhand=(-0.27, 0.10, -0.28)), 1.38, 0.44, step=0.10))   # round 3: tried ending with the blade forward-left in front of the lead leg; it read thinner from the front and was still hidden from the side, so reverted
add("slashB", "AT_Slash_B", swing(      # backhand from over the left shoulder, out and up to the right
    # loop pass 1: the finish stays in front and out to the right where it can be seen (it ended behind the back), the coil turns the
    # whole trunk to the left with the weight back, the blow sinks into the front leg with a short step, the shield drops out of the way
    P(48, 20, 2, (-0.04, -0.08, -0.02), (-0.12, 0.20, 0.04), (-0.60, -0.50, 0.62), lhand=(-0.16, 0.34, -0.14)),
    P(-10, -12, 16, (0.0, 0.08, -0.10), (0.16, 0.46, -0.12), (0.28, 0.95, 0.06), lhand=(-0.24, 0.24, -0.24)),   # round 3: hips turn ahead of the chest through the cut (they trailed it)
    # round 2: the shield goes back to the left hip through the cut (it stayed in front of the chest), and the finish is flatter and longer
    P(-34, -24, 16, (0.03, 0.10, -0.12), (0.40, 0.24, -0.06), (0.90, 0.36, 0.22), lhand=(-0.28, 0.10, -0.28)), 1.36, 0.44, step=0.08))
add("rising", "AT_Rising", swing(       # from low on the left, up through the middle
    # loop pass 1: the body loads low (a real crouch, the shield lifted over it) and rises with the cut; the finish is a long diagonal
    # up and out to the right with the back arched, not an arm held straight up; the blade starts outside the left leg, not across it
    P(42, 18, 18, (-0.03, -0.05, -0.12), (-0.04, 0.28, -0.44), (-0.60, -0.55, -0.58), lhand=(-0.10, 0.40, 0.02)),
    P(-6, -2, 6, (0.0, 0.07, -0.04), (0.14, 0.46, -0.10), (0.15, 0.90, 0.42), lhand=(-0.16, 0.36, -0.16)),
    P(-44, -18, -4, (0.02, 0.07, -0.03), (0.38, 0.30, 0.12), (0.72, 0.45, 0.52), lhand=(-0.28, 0.10, -0.26)), 1.36, 0.46, step=0.06,
    pre=P(14, 6, 8, (-0.01, -0.02, -0.05), (0.10, 0.18, -0.20), (-0.20, -0.62, 0.76), lhand=(-0.16, 0.40, 0.06))))   # round 3: on the way down to the left hip the blade tips back over the shoulder and travels behind the lifted shield (it cut the shield's edge for two frames).  round 2: the finish reaches out and up to the right (it stood with the arm straight up, sword aloft); shield back to the hip
add("backhand", "AT_Backhand", swing(   # flat, level cut from the right
    # loop pass 1: the shield arm is swept back to the left hip before the blade arrives (the blade came out from behind the shield as
    # if through it), the cut sinks into the front leg with a step, and the finish reaches out past the left side with the trunk turned
    P(-62, -32, 0, (0.05, -0.10, -0.03), (0.36, 0.02, -0.06), (0.75, -0.62, 0.20), lhand=(-0.12, 0.40, -0.10)),
    P(12, 8, 14, (-0.02, 0.09, -0.09), (0.12, 0.47, -0.12), (-0.15, 0.98, 0.02), lhand=(-0.27, 0.18, -0.24)),
    # round 3: measured, the finished blade pointed 45 deg BEHIND the left side (chest turned 60 deg, aim given in its frame), the arm
    # wrapped across the chest: it now ends out to the hero's left in world terms with the hand 40 cm in front of the body
    P(60, 26, 16, (-0.04, 0.10, -0.11), (0.20, 0.46, -0.12), (-0.35, 0.90, 0.05), lhand=(-0.28, 0.04, -0.30)), 1.32, 0.46, step=0.08,   # round 2: the sword arm ends longer, away from the chest
    via=P(-18, 0, 9, (0.01, 0.01, -0.07), (0.30, 0.30, -0.09), (0.80, 0.58, 0.10), lhand=(-0.22, 0.28, -0.20))))
add("thrust", "AT_Thrust", swing(       # drawn back to the ribs, then straight out with a step
    # loop pass 1: the draw-back turns the body side-on and sits on the rear leg behind the shield; as the point goes out the shield
    # arm pulls back to the left side (it stood in the line of the thrust); the lunge is lower and longer
    P(-58, -30, 2, (0.04, -0.12, -0.05), (0.30, -0.06, -0.08), (-0.83, 0.55, 0.06), lhand=(-0.20, 0.34, -0.34)),   # round 4: the drawn-back point aimed 45 deg right of the foe (side-on chest); it stays on the target now, drawn back at chest height over a lowered shield (aimed across the shield at its old height, the blade cut through it)
    # round 2: aimed straight ahead in world terms. The grip and blade are given in the chest's frame, and the chest has turned 24-28
    # degrees to the left by the time the point lands, so "straight ahead of the chest" sent the thrust 24-28 degrees left of the foe.
    P(24, 10, 20, (-0.02, 0.17, -0.11), (0.29, 0.42, -0.10), (0.41, 0.91, 0.0), lhand=(-0.24, 0.16, -0.20)),
    P(28, 12, 22, (-0.02, 0.18, -0.12), (0.32, 0.39, -0.11), (0.47, 0.88, -0.02), lhand=(-0.26, 0.12, -0.22)), 1.36, 0.46, step=0.20, hang=0.34))
add("combo1", "AT_Quick_A", swing(      # a short, quick cut
    # loop pass 1: its own shape, not a small copy of the big diagonal: a compact snap from the guard (the point only tips back, the
    # elbow does the work), a short weight pulse forward, and a finish that stops in front of the body instead of tucking under the shield
    P(-30, -16, 2, (0.02, -0.05, -0.02), (0.28, 0.08, -0.02), (0.25, -0.50, 0.83), lhand=(-0.12, 0.40, -0.10)),   # round 2: cocked at the shoulder with the blade tipped back over it, a short arc (it was lifted upright like the big diagonal cut; laid right back, the arc was too long for a quick cut)
    P(6, 4, 10, (0.0, 0.06, -0.05), (0.16, 0.46, -0.10), (-0.12, 0.97, 0.12), lhand=(-0.18, 0.34, -0.18)),
    P(20, 8, 12, (-0.01, 0.07, -0.06), (0.06, 0.38, -0.26), (-0.42, 0.80, -0.42), lhand=(-0.20, 0.30, -0.20)), 1.06, 0.41, hang=0.22, step=0.05, snap=0.10))
add("combo2", "AT_Quick_B", swing(      # the quick return
    # loop pass 1: its own shape: a flick from the left hip at waist height (not the big backhand made small), a short weight pulse,
    # and a finish level and in front, out to the right, instead of up behind the head.
    # round 2: the blade went through the shield for seven frames of the wind-up (measured in Blender, and visible from the front): the
    # sword now winds up low at the left hip pointing back past it, under a shield lifted up and out to the left; the shield then drops
    # to the hip as the cut goes out
    P(26, 10, 6, (-0.02, -0.03, -0.03), (-0.02, 0.22, -0.30), (-0.70, -0.55, -0.10), lhand=(-0.32, 0.24, 0.16)),
    P(-6, -2, 10, (0.0, 0.05, -0.05), (0.18, 0.46, -0.14), (0.20, 0.97, 0.08), lhand=(-0.26, 0.22, -0.20)),
    P(-26, -10, 8, (0.02, 0.06, -0.05), (0.36, 0.26, -0.08), (0.80, 0.52, 0.28), lhand=(-0.28, 0.10, -0.26)), 1.24, 0.43, hang=0.22, step=0.05, snap=0.10,
    pre=P(0, -2, 5, (-0.01, -0.02, -0.02), (0.12, 0.16, -0.12), (-0.15, -0.60, 0.79), lhand=(-0.24, 0.34, 0.04))))   # on the way to the hip the blade tips back over the shoulder, so it travels behind the shield
add("combo3", "AT_Cleave", swing(       # a heavy stepping diagonal from high behind the shoulder
    # loop pass 1: a heavy blow has to look heavy: the body rises and arches back on the rear leg with the shield out in front as a
    # counterweight, then falls into a long step, hips 16 cm down and the trunk well over the front knee; the shield is thrown back
    P(-64, -34, -10, (0.05, -0.10, 0.005), (0.26, -0.02, 0.30), (0.25, -0.82, 0.52), lhand=(-0.06, 0.44, 0.00)),
    # round 3: side by side with the diagonal cut (slashA) this was the same swing a little bigger. It is the stepping one: a much
    # longer step and a drop most of the way to a kneel, so the whole body goes through with the blow
    P(16, 10, 24, (-0.02, 0.18, -0.15), (0.08, 0.46, -0.14), (-0.15, 0.97, -0.18), lhand=(-0.26, 0.20, -0.24)),
    P(50, 20, 34, (-0.04, 0.21, -0.23), (-0.08, 0.32, -0.40), (-0.55, 0.62, -0.56), lhand=(-0.28, 0.06, -0.30)), 1.58, 0.48, step=0.32, hang=0.38, coil=0.64))
add("bigSwing", "AT_Sweep", swing(      # wound far round, then a wide level sweep
    # loop pass 1: the finish stays out to the left with the arm long (it wrapped across the chest and sent the blade behind the
    # body, through the shield); the shield is swept back behind the left hip; the sweep sinks and steps so the whole body turns it.
    # round 2: it looked almost the same as the level cut ("backhand"). This is the big one: wound further round with the blade
    # trailing behind, sunk low on the way in, a longer step, and the trunk carried right round at the finish.
    P(-78, -44, 6, (0.06, -0.12, -0.08), (0.36, -0.04, -0.08), (0.35, -0.92, 0.10), lhand=(-0.06, 0.44, -0.04)),
    P(10, 8, 18, (-0.02, 0.10, -0.14), (0.12, 0.47, -0.14), (-0.10, 0.99, 0.0), lhand=(-0.27, 0.16, -0.24)),
    P(76, 34, 18, (-0.04, 0.12, -0.16), (-0.02, 0.38, -0.12), (-0.87, 0.48, 0.10), lhand=(-0.28, 0.0, -0.30)), 1.74, 0.50, hang=0.36, step=0.16, coil=0.64,   # round 3: measured, the held blade pointed 88% BACKWARD (round 2 carried it too far round): it now stops about 30 deg behind the left side
    via=P(-30, -8, 12, (0.02, 0.0, -0.11), (0.34, 0.26, -0.10), (0.95, 0.28, 0.08), lhand=(-0.20, 0.30, -0.18))))
add("dashSlash", "AT_Lunge", swing(     # a long lunge that ends in a drawing cut
    # loop pass 1: its own shape, not the thrust again: the body crouches low over the rear leg with the sword cocked back behind
    # the right hip, drives out in a long low step, and the cut is drawn level across and up to the left where it can be seen
    P(-40, -22, 16, (0.03, -0.14, -0.12), (0.32, 0.02, -0.26), (0.45, -0.75, -0.20), lhand=(-0.08, 0.44, -0.04)),
    # round 2: the rear leg was up to 3 cm short of its foot through the whole held finish, and from the side the finished sword
    # was hidden behind the body: the lunge sits 3 cm lower and a little less far forward, and the cut ends further out in front
    P(24, 12, 24, (-0.02, 0.20, -0.17), (0.10, 0.50, -0.14), (-0.30, 0.95, 0.05), lhand=(-0.26, 0.14, -0.22)),
    # round 3: a different finish shape, since nudging it did nothing: the draw carries on UP, the hand ending at shoulder height and the
    # blade rising over the left shoulder, so it shows above the body from the side instead of hiding behind it
    P(52, 20, 22, (-0.03, 0.21, -0.17), (-0.08, 0.40, 0.10), (-0.58, 0.38, 0.72), lhand=(-0.28, 0.04, -0.28)), 1.38, 0.46, step=0.28,
    via=P(-10, -2, 20, (0.0, 0.06, -0.14), (0.32, 0.28, -0.22), (0.85, 0.48, -0.10), lhand=(-0.18, 0.32, -0.16))))
add("hook", "AT_Hook", swing(           # from low and wide on the right, hooking up across
    # loop pass 1: the hook is driven by the legs: loaded in a crouch, it comes up with the hips and finishes high on the left with
    # the arm long; the shield drops back to the left hip so the arm passes in front of it (it crossed behind the shield)
    P(-64, -34, 14, (0.05, -0.09, -0.10), (0.36, 0.00, -0.28), (0.70, -0.55, -0.45), lhand=(-0.08, 0.44, -0.02)),
    P(12, 8, 8, (-0.01, 0.06, -0.07), (0.12, 0.46, -0.06), (-0.10, 0.97, 0.22), lhand=(-0.26, 0.18, -0.26)),
    # round 3: measured, the finishing hand was only 19 cm in front of the body and the blade tipped 42% backward: it reaches 13 cm
    # further out in front now and the blade stays nearly upright over the left
    P(54, 22, -2, (-0.03, 0.05, -0.06), (0.11, 0.39, 0.20), (-0.47, 0.40, 0.78), lhand=(-0.28, 0.04, -0.30)), 1.43, 0.48, hang=0.36, step=0.08,
    via=P(-22, -2, 12, (0.01, 0.0, -0.09), (0.32, 0.28, -0.20), (0.78, 0.60, -0.15), lhand=(-0.20, 0.30, -0.18))))
add("chop", "AT_Chop", swing(           # straight down from over the head
    # loop pass 1: the coil arches back and rises a little with the shield pushed forward; the chop sinks further into the front knee
    # with a short step; the shield tucks back to the left side instead of standing in front of the finish
    # round 2: the cocked blade stood almost upright over the head; it is laid well back now so the chop has further to fall, and
    # the body rises 2 cm less so the front foot stays down
    P(-26, -14, -9, (0.01, -0.07, 0.01), (0.22, 0.02, 0.36), (0.10, -0.86, 0.50), lhand=(-0.08, 0.44, 0.00)),
    P(4, 2, 18, (0.0, 0.08, -0.09), (0.14, 0.46, -0.08), (0.0, 0.97, 0.22), lhand=(-0.24, 0.22, -0.22)),
    P(10, 4, 27, (0.0, 0.10, -0.15), (0.12, 0.38, -0.36), (0.0, 0.88, -0.47), lhand=(-0.27, 0.10, -0.28)), 1.32, 0.48, step=0.08))
add("slam", "AT_Slam", swing(           # the whole body rises, then drops the blow to the ground
    # loop pass 1: no longer the chop again: the body stretches tall and arches right back with the blade hanging behind the head and
    # the shield arm thrown up in front, hangs there, then crashes down almost to a kneel with the trunk over the front thigh and the
    # point at the ground; the shield is flung back
    P(-32, -16, -14, (0.01, -0.08, 0.01), (0.20, 0.00, 0.39), (0.10, -0.90, 0.40), lhand=(-0.04, 0.42, 0.14)),
    P(6, 2, 28, (0.0, 0.10, -0.16), (0.12, 0.46, -0.16), (0.0, 0.99, 0.0), lhand=(-0.24, 0.20, -0.20)),
    P(10, 4, 36, (0.0, 0.12, -0.24), (0.10, 0.36, -0.44), (0.0, 0.78, -0.625), lhand=(-0.28, 0.06, -0.26)), 1.65, 0.50, hang=0.38, step=0.14, coil=0.66))
add("claw", "AT_Rake", swing(           # a raking swipe down and in
    # loop pass 1: its own shape, not the diagonal cut again: the arm reaches wide out to the right, the body hunches low and forward
    # and rakes inward and down across the front, the other arm drawn back for balance; the finish stays in front of the body
    # round 2: the wind-up was the guard with the arm held wide (blade still up and forward), and the fastest thing in the clip was the
    # return to guard, not the rake: the blade is now laid out wide and back so the rake has an arc to travel, and the return is slower
    P(-42, -22, 10, (0.02, -0.05, -0.06), (0.38, 0.12, 0.12), (0.84, -0.34, 0.42), lhand=(-0.16, 0.36, -0.14)),
    P(12, 6, 20, (0.0, 0.08, -0.10), (0.12, 0.46, -0.12), (-0.40, 0.88, 0.25), lhand=(-0.26, 0.16, -0.22)),
    # round 3: its finish was the diagonal cut's again (down to the left hip). A rake pulls across and IN: it now stays at chest height
    # and hooks in toward the left shoulder with the blade ending forward-left and slightly up; (tried 0.1 s shorter as well: the wind-up to hit arc is unchanged, so the strike went over the scan limit)
    P(34, 12, 20, (-0.02, 0.09, -0.11), (0.04, 0.33, -0.06), (-0.38, 0.86, 0.15), lhand=(-0.28, 0.04, -0.26)), 1.28, 0.40, hang=0.24, step=0.08, snap=0.13))
# the punches start from and return to a boxer's guard: both fists up by the chin, the left one leading
FISTS = dict(lroll=0.0, lcurl=1.0, poleL=(-0.5, -0.2, -1.0))
GF = P(-28, -16, 6, (0, -0.02, -0.02), (0.22, 0.22, -0.06), (0.0, 0.30, 0.95), lhand=(-0.12, 0.28, -0.02), **FISTS)
add("jab", "AT_Jab", swing(             # a straight punch (the blade's direction only turns the fist)
    # loop pass 1: a real punch: from the guard the fist is cocked at the cheek, then goes straight out at shoulder height with the
    # shoulder turned in behind it and a short step, the other fist kept at the chin (it poked out at chest height with a bent arm)
    P(-40, -22, 4, (0.02, -0.05, -0.02), (0.25, 0.12, -0.04), (0.0, 0.30, 0.95), lhand=(-0.12, 0.28, -0.02), **FISTS),
    # round 2: the fist landed about 20 cm left of centre (the chest is turned 30 deg at the hit and the target is given in the chest's
    # frame): re-aimed so it lands straight ahead of the hero
    P(30, 12, 10, (-0.01, 0.09, -0.07), (0.27, 0.47, 0.00), (0.0, 0.25, 0.97), lhand=(-0.14, 0.20, -0.04), **FISTS),
    P(30, 12, 10, (-0.01, 0.09, -0.07), (0.24, 0.42, -0.01), (0.0, 0.25, 0.97), lhand=(-0.14, 0.20, -0.04), **FISTS), 0.82, 0.40, hang=0.20, step=0.10, snap=0.08, guard=GF))
add("bash", "AT_Cross", swing(          # the heavy cross, hips all the way through
    # loop pass 1: the heavy punch: wound right back with the elbow behind the body, then the rear hip and shoulder come all the way
    # through, the fist crosses the centre line at head height, the body drops into the front leg and carries past before it holds;
    # the leading fist pulls back to the chin. (The fist is placed in the chest's frame: with the chest turned 36-48 degrees past
    # square, straight ahead is to the right of it; placed dead ahead of the chest the punch landed by the hero's own face.)
    # round 3: the arm looked bent upward at the hit; measured, it is already at full reach (0.53 of 0.55 m) and nearly level, and what
    # reads as a bend is the upright fist. Asking for more reach only pushed the fist 7 cm off the centre line, so nothing changed.
    P(-62, -34, 2, (0.04, -0.09, -0.03), (0.30, -0.02, -0.06), (0.10, 0.30, 0.95), lhand=(-0.10, 0.30, 0.00), **FISTS),
    P(36, 24, 16, (-0.02, 0.12, -0.11), (0.30, 0.42, 0.14), (0.45, 0.25, 0.86), lhand=(-0.16, 0.16, -0.04), **FISTS),
    P(48, 30, 18, (-0.03, 0.13, -0.12), (0.26, 0.39, 0.09), (0.50, 0.25, 0.83), lhand=(-0.16, 0.14, -0.04), **FISTS), 1.05, 0.44, step=0.12, hang=0.26, snap=0.10, guard=GF))
add("charge", "AT_Charge", swing(       # the shoulder and the shield arm driven forward, the weapon tucked
    # loop pass 1: a real load before the drive: the body sits back and down over the rear leg, then explodes forward low with the
    # left shoulder leading and the shield square in front of the chest (it rode up at head height), the sword trailing low behind
    # round 2: on film the shield still rode in front of the face and the sword stood upright behind the back: the shield is 10 cm
    # lower, the sword really trails low and back, and the load sits a little deeper
    P(-10, -6, 14, (0.0, -0.14, -0.15), (0.28, 0.02, -0.30), (0.10, 0.20, 0.95), lhand=(-0.12, 0.32, -0.12)),
    P(-38, -18, 30, (0.0, 0.24, -0.14), (0.32, -0.06, -0.30), (0.30, -0.90, -0.30), lhand=(-0.26, 0.36, -0.16)),
    P(-40, -18, 30, (0.0, 0.26, -0.14), (0.32, -0.06, -0.30), (0.30, -0.90, -0.30), lhand=(-0.26, 0.36, -0.16)), 1.16, 0.42, step=0.28, hang=0.32))
add("riposte", "AT_Riposte", swing(     # the critical blow: a long, committed thrust
    # loop pass 1: no longer the plain thrust: the sword is drawn far back and high by the right ear with the point already tipped
    # down at the foe and held there, then the whole body drives over the front leg and plunges the point down and in (aimed straight
    # ahead although the chest has turned 30 degrees), the shield thrown wide; it stays buried for a long beat
    P(-66, -34, -4, (0.05, -0.14, 0.0), (0.30, -0.10, 0.10), (-0.20, 0.90, -0.38), lhand=(-0.06, 0.44, -0.02)),
    # round 2: the point went in at knee height (tip 0.62 m up, blade 28 deg down): a killing thrust goes into the body, so the
    # hand is 10 cm higher and the blade only slightly down
    P(30, 14, 26, (-0.02, 0.22, -0.155), (0.26, 0.42, -0.10), (0.48, 0.84, -0.22), lhand=(-0.28, 0.10, -0.20)),
    P(34, 16, 30, (-0.02, 0.24, -0.17), (0.26, 0.40, -0.16), (0.48, 0.82, -0.28), lhand=(-0.28, 0.08, -0.22)), 1.52, 0.48, step=0.26, hang=0.42, coil=0.66))
# ---- two-handed (greatsword, greataxe, warhammer, halberd, spear, scythe, the colossal weapons); data/avatar.json twoHandAnims maps to these
add("thCutA", "TH_Cut_A", swing(        # from the right shoulder down to the left hip
    # loop pass 1: weight. The coil rises and arches back over the rear leg; the cut falls into a long step with the hips 12-16 cm
    # down and the trunk well forward, so the body, not the arms, brings the blade down; it hangs low before it recovers
    # round 2: the cocked greatsword stood nearly upright; it is laid back over the shoulder so the cut has a longer fall
    P(-66, -38, -6, (0.07, -0.13, 0.0), (0.24, 0.12, 0.10), (0.36, -0.82, 0.45)),
    P(6, -2, 22, (-0.01, 0.10, -0.12), (0.02, 0.43, -0.18), (-0.12, 0.97, 0.02)),
    P(38, 14, 28, (-0.03, 0.12, -0.16), (-0.10, 0.25, -0.36), (-0.78, 0.44, -0.44)), 1.76, 0.48, two=True, hang=0.36, step=0.16, coil=0.64))
add("thCleave", "TH_Cleave", swing(     # the mirror: from the left shoulder down to the right hip
    # loop pass 1: weight, as in the cut from the right (arched coil, long step, hips 12-15 cm down, trunk forward); the finish is
    # flatter and out to the right so the point stays off the floor (it pointed down the front leg and reached the ground)
    # round 2: as on the cut from the right, the cocked blade is laid further back over the (left) shoulder for a longer fall
    P(54, 22, -6, (-0.06, -0.12, 0.0), (-0.12, 0.10, 0.14), (-0.42, -0.80, 0.45)),
    P(-6, -2, 22, (0.01, 0.10, -0.12), (0.02, 0.43, -0.18), (0.12, 0.97, 0.02)),
    P(-42, -18, 26, (0.03, 0.12, -0.15), (0.16, 0.26, -0.30), (0.80, 0.50, -0.34)), 1.76, 0.48, two=True, hang=0.36, step=0.14, coil=0.64))
add("thCutB", "TH_Cut_B", swing(        # level and rising from the left hip out to the right
    # loop pass 1: the finish carries on out to the right at chest height with the arms long and the blade only a little above level
    # (it stopped with the hands by the cheek and the blade upright, like a guard); the body sinks and steps through the cut
    P(56, 20, 6, (-0.05, -0.10, -0.05), (-0.13, 0.20, -0.22), (-0.45, -0.80, 0.05)),
    P(-8, -4, 16, (0.0, 0.09, -0.11), (0.0, 0.43, -0.16), (0.10, 0.98, 0.08)),
    # round 2: with the chest turned 52 deg right, "blade out to the chest's right" was really pointing back behind the hero (seen in
    # the side view) and it read short from the front: the finish is now given so the blade ends out to the hero's right in world
    # terms, a little forward and up, with the hands in front of the right hip
    P(-52, -22, 14, (0.03, 0.10, -0.11), (0.05, 0.34, -0.10), (0.55, 0.76, 0.32)), 1.76, 0.48, two=True, hang=0.36, step=0.12,
    via=P(22, 8, 11, (-0.02, 0.0, -0.08), (-0.08, 0.36, -0.19), (-0.92, 0.30, 0.05))))
add("thRising", "TH_Rising", swing(     # from low behind the right hip, up through the middle
    # loop pass 1: the legs drive it: a deep crouch with the blade trailing low behind the right hip, then the body rises through the
    # cut and the finish goes on up and over the left shoulder with the arms high and the back arched (it stood upright throughout
    # and ended with the hands at the chin and the blade vertical, like a salute)
    P(-54, -30, 18, (0.06, -0.10, -0.14), (0.20, 0.14, -0.26), (0.72, -0.50, -0.48)),
    P(6, 2, 8, (0.0, 0.07, -0.07), (0.02, 0.44, -0.10), (-0.05, 0.93, 0.36)),
    # round 2: the finish still stood upright with the hands tucked beside the head (8 cm in front of it, 25 cm to the left): placed in
    # world terms now, the hands end high and 30 cm out in front with the arms long, the blade carried up and over to the left
    # round 3: the raised hands sat right in front of the face from the front; they finish 15 cm further left and 4 cm lower
    P(46, 18, -8, (-0.03, 0.06, -0.075), (0.03, 0.34, 0.25), (-0.49, 0.22, 0.84)), 1.76, 0.50, two=True, hang=0.36, step=0.10,
    via=P(-22, -12, 14, (0.02, -0.01, -0.12), (0.12, 0.34, -0.22), (0.58, 0.66, -0.48))))
add("thThrust", "TH_Thrust", swing(     # both hands drawn back to the ribs, driven out with a step
    # loop pass 1: the draw-back sits down on the rear leg with the trunk turned side-on and the point held level at the foe (it
    # stood upright); the drive is a longer, lower lunge with the whole trunk behind the point, held before the recovery
    # round 3: measured, at the end of the draw-back the point aimed 37 deg to the RIGHT of the foe (the body is side-on there and the
    # aim was given in the chest's frame; the side view cannot show it). The point now stays on the target through the draw-back.
    P(-60, -36, 8, (0.05, -0.15, -0.08), (0.13, 0.13, -0.22), (-0.80, 0.60, 0.06)),
    # round 2: measured, the point landed 43-67 cm to the left of the centre line (blade 14-20 deg left: the chest is turned at the
    # hit and the aim was given in its frame). The trunk now turns less (10-12 deg) and the grip and blade are given so the point
    # goes straight ahead in world terms
    P(10, 4, 24, (-0.02, 0.19, -0.14), (0.08, 0.45, -0.12), (0.08, 0.997, 0.0)),
    P(12, 5, 26, (-0.02, 0.20, -0.15), (0.09, 0.45, -0.13), (0.11, 0.994, -0.02)), 1.65, 0.48, two=True, step=0.24, hang=0.36))
add("thOverhead", "TH_Overhead", swing(  # both hands over the head, straight down the middle
    # loop pass 1: the heaviest blow in the game: the body stretches up and arches back under the raised blade and hangs there, then
    # drops with a step almost to a kneel, trunk over the front thigh, the blade driven down in front (it stood upright in the coil
    # and only bowed at the end)
    # round 2: for the heaviest blow the blade moved slowest of all the cuts (peak 20 deg/frame against 34-40) because it only went
    # from a little behind upright to in front: the raised blade now hangs well down behind the head, so it has twice the arc
    P(-8, -6, -14, (0, -0.10, 0.03), (0.03, 0.08, 0.36), (0.05, -0.92, 0.38)),
    P(0, -2, 26, (0, 0.11, -0.15), (0.0, 0.46, -0.08), (0.0, 0.98, 0.18)),
    P(0, -2, 36, (0, 0.13, -0.23), (0.0, 0.36, -0.32), (0.0, 0.94, -0.34)), 1.92, 0.50, two=True, hang=0.40, step=0.16, coil=0.66,
    pre=P(-16, -12, 0, (0, -0.06, 0.0), (0.06, 0.30, 0.06), (0.0, 0.32, 0.95)),
    via=P(-4, -4, 2, (0, -0.02, -0.02), (0.02, 0.30, 0.26), (0.0, 0.35, 0.94))))
add("thSweep", "TH_Sweep", swing(       # wound far behind the right hip, level through the middle, round to the left
    # loop pass 1: a sweep of the whole body: the wind-up sinks onto the rear leg, the cut travels low with a step and the hips well
    # down, and it finishes with the blade out to the left at arm's length (it stood upright and wrapped the blade behind the back)
    # round 2: shape holds; the wind-up sits 4 cm deeper onto the rear leg so the sweep starts from a loaded crouch
    P(-78, -46, 8, (0.07, -0.14, -0.12), (0.22, 0.12, -0.14), (0.55, -0.80, 0.15)),
    P(10, 2, 18, (-0.02, 0.09, -0.13), (0.0, 0.42, -0.18), (0.0, 1.0, 0.0)),
    P(64, 30, 18, (-0.04, 0.10, -0.15), (-0.10, 0.26, -0.16), (-0.98, 0.10, 0.08)), 2.04, 0.50, two=True, hang=0.36, step=0.14,
    via=P(-35, -24, 12, (0.03, -0.03, -0.11), (0.16, 0.30, -0.16), (0.95, 0.25, 0.05))))

# ---- the cinematic backstab (2026-12-05: "use blender to create a cinematic backstab animation"); played by PlayerCombatBackstab
# after a parry or on an unaware foe. Not the swing phrase: a grab, a held beat, the plunge, a push deeper that hangs, a rip out
# and a blood flick, then back to guard. Keys are fractions of the clip; the hero stands right behind the foe's back.
def backstab(two, secs):
    st = STANCE2 if two else STANCE1; G = G2 if two else G1; fl = st["footL"]
    if not two:
        W = P(-58, -30, -6, (0.05, -0.10, -0.05), (0.30, -0.10, 0.12), (-0.18, 0.86, -0.48), lhand=(-0.04, 0.50, 0.08))     # sword by the ear, point down at the back; left hand grabs the shoulder
        H = P(28, 14, 24, (-0.02, 0.16, -0.14), (0.24, 0.44, -0.08), (0.40, 0.86, -0.32), lhand=(-0.12, 0.42, -0.02))   # driven in, the other hand pulls the foe onto the blade
        D = P(34, 16, 28, (-0.02, 0.18, -0.17), (0.24, 0.42, -0.14), (0.42, 0.82, -0.40), lhand=(-0.14, 0.40, -0.06))   # leaned deeper, held
        R = P(-20, -8, 8, (0.02, 0.08, -0.06), (0.36, 0.22, 0.20), (0.70, 0.12, 0.70), lhand=(-0.18, 0.50, -0.12))      # ripped out up and right, the left hand shoves
        Fk = P(-30, -14, 6, (0.03, 0.04, -0.04), (0.38, 0.24, -0.08), (0.84, 0.30, -0.45), lhand=(-0.26, 0.18, -0.24))  # the blood flick down to the right
    else:
        W = P(-20, -10, -8, (0.02, -0.10, -0.04), (0.05, 0.20, 0.30), (0.0, 0.55, -0.83))      # hilt raised high, point hanging down at the back
        H = P(6, 2, 24, (0.0, 0.16, -0.14), (0.06, 0.44, 0.00), (0.05, 0.82, -0.57))         # driven down and in with the whole weight (round 2: the tip went 11 cm into the ground)
        D = P(8, 3, 28, (0.0, 0.18, -0.17), (0.06, 0.42, -0.06), (0.05, 0.76, -0.65))         # leaned on, held
        R = P(-26, -12, 6, (0.03, 0.06, -0.05), (0.10, 0.30, 0.18), (0.50, 0.40, 0.76))       # wrenched out up and right
        Fk = P(-36, -18, 8, (0.04, 0.04, -0.06), (0.15, 0.30, -0.15), (0.80, 0.40, -0.45))    # the flick
    step = 0.16    # round 2: 0.30 left the front leg up to 16 cm short of its foot through the coil
    fwd = (fl[0], fl[1] + step, fl[2], 0.0); mid = (fl[0], fl[1] + step * 0.55, fl[2], 0.06)
    hit = 0.48
    dip = mix(G, W, 0.5); dip["lean"] += 3.0
    lead = mix(W, H, 0.5, pyaw=0.85, pel=0.75, cyaw=0.6, blade=0.42, grip=0.45)
    keys = [
        _key(0.00, G, st, two),
        _key(0.10, dip, st, two, footL=mid),
        _key(0.30, W, st, two, stop=True, footL=fwd),            # the held beat before the blow (the camera's close-up)
        _key(0.36, mix(W, H, 0.05), st, two, footL=fwd),
        _key(0.44, lead, st, two, footL=fwd),
        _key(hit, H, st, two, footL=fwd),                         # the blade goes in
        _key(0.56, mix(H, D, 0.7), st, two, footL=fwd),
        _key(0.70, D, st, two, stop=True, footL=fwd),             # pushed deeper and held
        _key(0.80, R, st, two, footL=fwd),                        # ripped out
        _key(0.88, Fk, st, two, stop=True, footL=mid),            # flick
        _key(1.00, G, st, two),
    ]
    return secs, keys, hit


add("backstab", "AT_Backstab", backstab(False, 2.6))
add("thBackstab", "TH_Backstab", backstab(True, 2.8))
def shield_frames(anim_id):
    """Frames in which a one-handed swing's blade passes through the shield on the left forearm (data/avatar.json hold.shield: 0.13 m
    out and 0.07 m up from the forearm at rest, facing up at rest, about 0.62 m across). Found by eye first (round 2, combo2)."""
    clip, secs, keys, hit = ATTACKS[anim_id]
    if keys[0].get("mode") != "one" or keys[0].get("lcurl", 0) >= 1.0: return []          # two-handed, or bare fists: no shield
    restL = REST["lowerarm_l"]; off = restL.inverted() @ (restL.translation + Vector((0.13, 0.0, 0.07)))
    nrm = restL.inverted().to_3x3() @ Vector((0, 0, 1))
    n = max(2, int(round(secs * FPS))); out = []
    ROLL["prev"] = None; BEND.clear(); TWIST.clear()
    for f in range(n + 1):
        pose = build_pose(sample(keys, f / n)); ROLL["prev"] = ROLL["pending"]
        Ml = pose.world("lowerarm_l"); c = Ml @ off; nn = (Ml.to_3x3() @ nrm).normalized()
        Fm = pose.world("hand_r") @ S_R1; g = Fm.translation; b = Fm.col[1].to_3d().normalized(); den = b.dot(nn)
        if abs(den) > 1e-4:
            tt = (c - g).dot(nn) / den
            if 0.1 < tt < 1.05 and ((g + b * tt) - c).length < 0.31: out.append(f)
    return out


def build_attacks(only=None):
    """Bakes every swing and checks it frame by frame: the engine's reach / body / ground checks, plus how far the blade turns per
    frame (a strike is fast; anything fast outside the strike is a jerk) and how hard any joint's speed changes between frames."""
    import bpy
    report = {}
    for anim_id, (clip, secs, keys, hit) in ATTACKS.items():
        if only and anim_id not in only and clip not in only: continue
        log = bake(clip, secs, keys, False); hand_peak = ROLL.get("hand_peak", (0.0, 0))
        n = max(2, int(round(secs * FPS)))
        dirs = []; prev = None
        for f in range(n + 1):
            v = sample(keys, f / n); dirs.append((Vector(v["blade"]).normalized(), v["cyaw"]))
        steps = []
        for f in range(1, n + 1):
            a = math.degrees(dirs[f - 1][0].angle(dirs[f][0])) + abs(dirs[f][1] - dirs[f - 1][1])
            steps.append(a)
        hf = int(round(hit * n)); strike = range(max(1, hf - 3), min(n, hf + 3) + 1)
        peak = max(steps); peak_f = steps.index(peak) + 1
        outside = max((s for f, s in enumerate(steps, 1) if f not in strike), default=0.0)
        jerk = max((abs(steps[i + 1] - steps[i]) for i in range(len(steps) - 1) if (i + 1) not in strike and (i + 2) not in strike), default=0.0)
        report[anim_id] = dict(clip=clip, frames=n + 1, hit_frame=hf, peak=round(peak, 1), peak_frame=peak_f,
                               fastest_outside_strike=round(outside, 1), hand_turn=round(hand_peak[0], 1), hand_turn_frame=hand_peak[1], shield_frames=shield_frames(anim_id), jerk_outside_strike=round(jerk, 1), problems=log)
    return report
