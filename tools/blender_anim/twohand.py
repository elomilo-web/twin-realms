"""
Two-handed sword clips for the hero, authored in Blender on the animation rig (Universal Animation Library 2 skeleton).

Why: the library's sword clips are one-handed. Putting the free hand on the grip at run time (HeroPose.TwoHands, 2026-11-27) dragged
the sword through the body. Here the sword leads instead: each clip is a list of key poses (stance, hips, chest, where the grip is and
where the blade points); every frame the sword is placed first, then both arms are solved onto its handle and the legs onto the
planted feet, and the result is keyed on every bone at 30 fps.

Run inside Blender (through the Blender MCP bridge), with assets/models/anim/UAL2_Standard.glb imported in the scene:
    exec(open(r"<repo>/tools/blender_anim/twohand.py").read()); build_all()
    export(r"<repo>/assets/models/anim/TR_TwoHand.glb")
Then re-bake the game's clip file: godot --headless --path . -- --bake-anims

Hero space used for the keys: r = to the hero's right, f = forward, u = up (metres). The rig faces -Y in Blender, its right is -X.
Angles in degrees: yaw + = turned to the hero's left, lean + = bent forward.
"""
import bpy, math
from mathutils import Vector, Matrix, Quaternion

ARM = bpy.data.objects["Armature"]
SC = bpy.context.scene
FPS = 30
BONES = ARM.data.bones
REST = {b.name: b.matrix_local.copy() for b in BONES}
PARENT = {b.name: (b.parent.name if b.parent else None) for b in BONES}
ORDER = [b.name for b in BONES]   # parents come before children


def hv(r, f, u):
    """Hero (right, forward, up) -> Blender armature space."""
    return Vector((-r, -f, u))


def rz(deg): return Matrix.Rotation(math.radians(deg), 4, 'Z')
def rx(deg): return Matrix.Rotation(math.radians(deg), 4, 'X')
def ry(deg): return Matrix.Rotation(math.radians(deg), 4, 'Y')


# ----------------------------------------------------------------------------------------------- how the game holds a weapon
def _g2b(v): return Vector((v[0], -v[2], v[1]))   # Godot model space (y up, +z forward) -> Blender


def _hold_frame(rot_deg, pos, hand):
    """data/avatar.json 'hold' + weapon 'rot': the weapon's frame at rest. Columns: across, blade, side; origin = the grip point."""
    rx_, ry_, rz_ = [math.radians(a) for a in rot_deg]
    R = Matrix.Rotation(ry_, 3, 'Y') @ Matrix.Rotation(rx_, 3, 'X') @ Matrix.Rotation(rz_, 3, 'Z')   # Godot Basis.FromEuler (YXZ)
    blade = _g2b(R @ Vector((0, 0, 1))).normalized()
    across = _g2b(R @ Vector((0, 1, 0))).normalized()
    F = Matrix.Identity(4)
    F.col[0][:3] = across; F.col[1][:3] = blade; F.col[2][:3] = across.cross(blade).normalized()
    F.translation = REST[hand].translation + _g2b(pos)
    return F


F_R = _hold_frame((8, -12, 90), (-0.08, -0.025, 0.0), "hand_r")     # greatsword rot; hold.right pos
S_R = REST["hand_r"].inverted() @ F_R                                # the sword in the right hand's space
_mir = Matrix.Diagonal((-1, 1, 1))
_e, _b = _mir @ F_R.col[0].to_3d(), _mir @ F_R.col[1].to_3d()
F_L = Matrix.Identity(4)
F_L.col[0][:3] = _e; F_L.col[1][:3] = _b; F_L.col[2][:3] = _e.cross(_b)
F_L.translation = Matrix.Diagonal((-1, 1, 1, 1)) @ F_R.translation
S_L = REST["hand_l"].inverted() @ F_L                                # the same handle in the left hand's space (mirrored grip)
# which way the knuckles point across the handle, in sword coordinates (both hands come at the handle from the body's side)
_fr = (F_R.inverted().to_3x3() @ Vector((-1, 0, 0)))
KNUCKLE = Vector((_fr.x, 0, _fr.z)).normalized()
# the one-handed sword's hold (data/avatar.json weapons.sword rot)
F_R1 = _hold_frame((14, -8, 34), (-0.08, -0.025, 0.0), "hand_r")
S_R1 = REST["hand_r"].inverted() @ F_R1
_fr1 = (F_R1.inverted().to_3x3() @ Vector((-1, 0, 0)))
KNUCKLE1 = Vector((_fr1.x, 0, _fr1.z)).normalized()


# ----------------------------------------------------------------------------------------------- finger curl from the library
def _finger_curl():
    """The right hand's closed fingers from the library's sword clip, and the same mirrored for the left hand."""
    out = {}
    src = bpy.data.actions.get("Sword_Regular_A")
    if src is None: return out
    ad = ARM.animation_data
    keep, keep_slot = ad.action, getattr(ad, "action_slot", None)
    ad.action = src
    try: ad.action_slot = src.slots[0]
    except Exception: pass
    SC.frame_set(0)
    for pb in ARM.pose.bones:
        n = pb.name
        if n.endswith("_r") and n.split("_")[0] in ("index", "middle", "ring", "pinky", "thumb"):
            q = pb.rotation_quaternion.copy()
            out[n] = q
            out[n[:-2] + "_l"] = Quaternion((q.w, q.x, -q.y, -q.z))
    ad.action = keep
    try:
        if keep_slot: ad.action_slot = keep_slot
    except Exception: pass
    return out


CURL = _finger_curl()


# ----------------------------------------------------------------------------------------------- key interpolation
def _ease(u, kind):
    if kind == "lin": return u
    if kind == "in": return u * u
    if kind == "out": return 1 - (1 - u) * (1 - u)
    return u * u * (3 - 2 * u)


def _slerp_dir(a, b, u):
    a, b = a.normalized(), b.normalized()
    q = a.rotation_difference(b)
    return (Quaternion().slerp(q, u) @ a).normalized()


def sample(keys, t):
    """keys: list of dicts with 't' (0..1) and values; 'e' on a key = how the motion arrives at it (io, in, out, lin)."""
    if t <= keys[0]["t"]: k0 = k1 = keys[0]; u = 0.0
    elif t >= keys[-1]["t"]: k0 = k1 = keys[-1]; u = 0.0
    else:
        i = max(j for j in range(len(keys)) if keys[j]["t"] <= t)
        k0, k1 = keys[i], keys[i + 1]
        u = _ease((t - k0["t"]) / (k1["t"] - k0["t"]), k1.get("e", "io"))
    out = {}
    for name in k0:
        if name in ("t", "e"): continue
        a, b = k0[name], k1.get(name, k0[name])
        if isinstance(a, str): out[name] = a
        elif name == "blade": out[name] = _slerp_dir(Vector(a), Vector(b), u)
        elif isinstance(a, (tuple, list)): out[name] = Vector(a).lerp(Vector(b), u)
        else: out[name] = a + (b - a) * u
    return out


# ----------------------------------------------------------------------------------------------- posing
class Pose:
    """World (armature space) matrices built parent-first; anything not set stays at rest under its parent."""
    def __init__(self):
        self.m = {}
        self.basis = {}

    def base(self, n):
        p = PARENT[n]
        if p is None: return REST[n].copy()
        return self.world(p) @ REST[p].inverted() @ REST[n]

    def world(self, n):
        if n not in self.m:
            b = self.basis.get(n)
            self.m[n] = self.base(n) @ b if b is not None else self.base(n)
        return self.m[n]

    def set_world(self, n, M):
        self.m[n] = M.copy()
        self.basis[n] = self.base(n).inverted() @ M

    def set_rot(self, n, Q):
        """World rotation Q (4x4) applied to the bone's rest orientation, kept at its place under the parent."""
        base = self.base(n)
        M = Matrix.Translation(base.translation) @ Q.to_3x3().to_4x4() @ REST[n].to_3x3().to_4x4()
        self.set_world(n, M)

    def set_local_quat(self, n, q):
        self.basis[n] = q.to_matrix().to_4x4()
        self.m.pop(n, None)


def _turn(M, q, pivot):
    """Rotate world matrix M by quaternion q about a point."""
    return Matrix.Translation(pivot) @ q.to_matrix().to_4x4() @ Matrix.Translation(-pivot) @ M


BEND = {}
TWIST = {}


def two_bone(pose, up, low, end, target, pole, end_M=None, twist=0.5):
    """Upper and lower bone turn so `end` reaches target, the middle joint toward `pole` (a direction). Returns how far short it fell."""
    U0 = pose.base(up); S = U0.translation.copy()
    L0 = U0 @ REST[up].inverted() @ REST[low]; E0 = L0.translation.copy()
    W0 = (L0 @ REST[low].inverted() @ REST[end]).translation
    a, b = (E0 - S).length, (W0 - E0).length
    to = target - S; dist = to.length
    d = max(abs(a - b) + 1e-4, min(dist, (a + b) * 0.999)); dirn = to.normalized()
    cos_a = max(-1.0, min(1.0, (a * a + d * d - b * b) / (2 * a * d))); sin_a = math.sqrt(max(0.0, 1 - cos_a * cos_a))
    bend = pole - dirn * pole.dot(dirn)
    if bend.length < 1e-5: bend = (E0 - S) - dirn * (E0 - S).dot(dirn)
    # the middle joint keeps to its side: where the limb points almost along the pole (a hand drawn back to the ribs) the bend direction
    # is ill defined and used to jump to the other side between two frames; the engine blends the bones between frames, so the hand
    # whirled for that one frame. It now leans on the frame before and turns at most 30 degrees a frame about the limb.
    pb = BEND.get(up)
    if pb is not None:
        pb = pb - dirn * pb.dot(dirn)
        if pb.length > 1e-4:
            pb.normalize(); w = min(1.0, bend.length / (0.5 * max(pole.length, 1e-6)))
            mixed = bend.normalized() * w + pb * (1.0 - w); mixed = mixed - dirn * mixed.dot(dirn)
            bend = mixed if mixed.length > 1e-5 else pb
            bend.normalize()
            ang = math.atan2(dirn.dot(pb.cross(bend)), pb.dot(bend)); lim = math.radians(30)
            if abs(ang) > lim: bend = Quaternion(dirn, lim if ang > 0 else -lim) @ pb
    bend.normalize()
    BEND[up] = bend.copy()
    E2 = S + dirn * a * cos_a + bend * a * sin_a; W2 = S + dirn * d
    q1 = (E0 - S).rotation_difference(E2 - S)
    U = _turn(U0, q1, S)
    L1 = U @ REST[up].inverted() @ REST[low]
    W1 = (L1 @ REST[low].inverted() @ REST[end]).translation
    q2 = (W1 - E2).rotation_difference(W2 - E2)
    L = _turn(L1, q2, E2)
    pose.set_world(up, U)
    if end_M is not None and twist > 0:
        # the forearm follows part of the hand's roll, so the wrist does not wring
        ax = (W2 - E2).normalized()
        end_base = L @ REST[low].inverted() @ REST[end]
        q = (end_M.to_3x3() @ end_base.to_3x3().inverted()).to_quaternion()
        ang = 2 * math.atan2(Vector((q.x, q.y, q.z)).dot(ax), q.w)
        if ang > math.pi: ang -= 2 * math.pi
        if ang < -math.pi: ang += 2 * math.pi
        ang = ang * twist
        pt = TWIST.get(low)       # continuous from frame to frame: the roll angle wraps at half a turn, which used to throw the forearm over
        if pt is not None:
            while ang - pt > math.pi * twist: ang -= 2 * math.pi * twist
            while ang - pt < -math.pi * twist: ang += 2 * math.pi * twist
            ang = max(pt - 0.4, min(pt + 0.4, ang))
        ang = max(-1.2, min(1.2, ang)); TWIST[low] = ang
        L = _turn(L, Quaternion(ax, ang), E2)
    pose.set_world(low, L)
    if end_M is not None:
        M = end_M.copy(); M.translation = (L @ REST[low].inverted() @ REST[end]).translation
        pose.set_world(end, M)
    return max(0.0, dist - (a + b) * 0.999)


ARM_LEN = (REST["lowerarm_r"].translation - REST["upperarm_r"].translation).length + (REST["hand_r"].translation - REST["lowerarm_r"].translation).length
ANKLE_Z = REST["foot_l"].translation.z
PELVIS_REST = REST["pelvis"].translation.copy()


ROLL = {"prev": None, "pending": None}


def _steady(k, blade):
    """The handle's roll (which way the knuckles face) follows the forearms, but steadily: where the forearm runs nearly along the
    blade (a thrust) that direction is ill defined and used to flip from frame to frame, spinning the wrist. It now leans on the frame
    before in proportion to how ill defined it is, and never turns more than 22 degrees in a frame."""
    prev = ROLL["prev"]; out = k.normalized()
    if prev is not None:
        pk = prev - blade * prev.dot(blade)
        if pk.length > 1e-4:
            pk.normalize(); w = min(1.0, k.length / 0.45)
            out = out * w + pk * (1.0 - w); out = out - blade * out.dot(blade)
            out = out.normalized() if out.length > 1e-5 else pk
            ang = math.atan2(blade.dot(pk.cross(out)), pk.dot(out)); lim = math.radians(22)      # signed, about the blade
            if abs(ang) > lim: out = (Quaternion(blade, lim if ang > 0 else -lim) @ pk).normalized()
    ROLL["pending"] = out.copy()
    return out


def build_pose(v, log=None, tag=""):
    """One frame from sampled key values v. Returns a Pose."""
    P = Pose()
    # hips
    pel = hv(*v["pel"]); pyaw, cyaw, lean, side = v.get("pyaw", 0.0), v["cyaw"], v.get("lean", 0.0), v.get("side", 0.0)
    Qp = rz(pyaw) @ rx(lean * 0.25)
    Mp = Matrix.Translation(Vector((pel.x, pel.y, pel.z))) @ Qp.to_3x3().to_4x4() @ REST["pelvis"].to_3x3().to_4x4()
    P.set_world("pelvis", Mp)
    # spine: the twist and the lean spread over three joints; side = bend toward the hero's right (+)
    for i, n in enumerate(("spine_01", "spine_02", "spine_03")):
        k = (i + 1) / 3.0
        P.set_rot(n, rz(pyaw + (cyaw - pyaw) * k) @ rx(lean * (0.25 + 0.75 * k)) @ ry(-side * k))
    hyaw = v.get("hyaw", cyaw * 0.35)
    P.set_rot("neck_01", rz(cyaw + (hyaw - cyaw) * 0.5) @ rx(lean * 0.6))
    P.set_rot("Head", rz(hyaw) @ rx(v.get("hpitch", lean * 0.25)))
    # legs on the planted feet
    for s, key in (("l", "footL"), ("r", "footR")):
        fr, ff, fyaw = v[key][0], v[key][1], v[key][2]
        lift = v[key][3] if len(v[key]) > 3 else 0.0
        ankle = hv(fr, ff, ANKLE_Z + lift)
        yaw = -fyaw if s == "r" else fyaw          # toes out: + for either foot
        Qf = rz(yaw)
        Mf = Matrix.Translation(ankle) @ Qf.to_3x3().to_4x4() @ REST["foot_" + s].to_3x3().to_4x4()
        knee = (Qf.to_3x3() @ Vector((0, -1, 0))) + Vector((0, 0, 0.15))
        short = two_bone(P, "thigh_" + s, "calf_" + s, "foot_" + s, ankle, knee, end_M=Mf, twist=0.0)
        if log is not None and short > 0.005: log.append(f"{tag} leg {s} short by {short:.3f}")
    # the sword, in the chest's frame (turned with the chest's yaw only), measured from between the shoulders
    P.world("clavicle_l"); P.world("clavicle_r")
    shL = P.base("upperarm_l").translation; shR = P.base("upperarm_r").translation
    C = (shL + shR) / 2
    Qc = rz(cyaw).to_3x3()
    grip = C + Qc @ hv(*v["grip"])
    blade = (Qc @ hv(*v["blade"])).normalized()
    pole_r = Qc @ hv(0.55, -0.25, -1.0); pole_l = Qc @ hv(-0.55, -0.25, -1.0)
    if v.get("mode") == "one":
        # one-handed: the sword in the right hand (rolled so the wrist sits straight), the left arm on its own (free, or carrying a shield)
        if "poleR" in v: pole_r = Qc @ hv(*v["poleR"])
        if "poleL" in v: pole_l = Qc @ hv(*v["poleL"])
        wr = grip.copy(); MR = None
        for it in range(4):
            over = (wr - shR).length - ARM_LEN * 0.97
            if over > 0: step = (shR - wr).normalized() * over; grip = grip + step; wr = wr + step
            to = wr - shR; d = min(to.length, ARM_LEN * 0.999); dn = to.normalized()
            a = ARM_LEN / 2; ca = max(-1, min(1, d / (2 * a))); sa = math.sqrt(max(0, 1 - ca * ca))
            el = shR + dn * a * ca + (pole_r - dn * pole_r.dot(dn)).normalized() * a * sa
            k = (wr - el).normalized(); k = k - blade * k.dot(blade)
            if k.length < 1e-4: k = Qc @ hv(0, 1, 0); k = k - blade * k.dot(blade)
            k = _steady(k, blade)
            if v.get("roll", 0.0): k = Quaternion(blade, math.radians(v["roll"])) @ k
            across = Quaternion(blade, -math.atan2(KNUCKLE1.z, KNUCKLE1.x)) @ k
            F = Matrix.Identity(4)
            F.col[0][:3] = across; F.col[1][:3] = blade; F.col[2][:3] = across.cross(blade); F.translation = grip
            MR = F @ S_R1.inverted(); wr = MR.translation.copy()
        sR = two_bone(P, "upperarm_r", "lowerarm_r", "hand_r", wr, pole_r, end_M=MR)
        lw = C + Qc @ hv(*v["lhand"])
        over = (lw - shL).length - ARM_LEN * 0.97
        if over > 0: lw = lw + (shL - lw).normalized() * over
        sL = two_bone(P, "upperarm_l", "lowerarm_l", "hand_l", lw, pole_l)
        if v.get("lroll", 0.0):
            # the left forearm turned about its own length, the hand with it (how a shield strapped to it faces)
            Mf = P.world("lowerarm_l"); ax = (P.world("hand_l").translation - Mf.translation).normalized()
            P.set_world("lowerarm_l", _turn(Mf, Quaternion(ax, math.radians(v["lroll"])), Mf.translation))
            P.m.pop("hand_l", None)
        if log is not None:
            if sR > 0.004: log.append(f"{tag} right arm short by {sR:.3f}")
            if sL > 0.004: log.append(f"{tag} left arm short by {sL:.3f}")
            tip = grip + blade * 1.05
            if tip.z < 0.04: log.append(f"{tag} tip {-tip.z + 0.04:.2f} m into the ground")
        lc = v.get("lcurl", 0.55)
        for n, q in CURL.items():
            P.set_local_quat(n, Quaternion().slerp(q, lc) if n.endswith("_l") else q)
        return P
    back = v.get("back", 0.17)                     # how far behind the right hand the left hand holds
    across = None
    wr, wl = grip.copy(), grip - blade * back
    pulled = 0.0
    for it in range(6):
        # arms are short (0.55 m): a grip out of reach of either shoulder comes in toward that shoulder, never the arm stretched straight
        for sh, w in ((shR, wr), (shL, wl)):
            over = (w - sh).length - ARM_LEN * 0.96
            if over > 0:
                step = (sh - w).normalized() * over
                grip = grip + step; wr = wr + step; wl = wl + step; pulled += over
        # elbows for the current wrists, then roll the handle so both wrists sit straight on it
        def elbow(sh, w, pole):
            to = w - sh; d = min(to.length, ARM_LEN * 0.999); dn = to.normalized()
            a = ARM_LEN / 2; ca = max(-1, min(1, d / (2 * a))); sa = math.sqrt(max(0, 1 - ca * ca))
            bend = (pole - dn * pole.dot(dn)).normalized()
            return sh + dn * a * ca + bend * a * sa
        uR = (wr - elbow(shR, wr, pole_r)).normalized(); uL = (wl - elbow(shL, wl, pole_l)).normalized()
        k = uR + uL; k = k - blade * k.dot(blade)
        if k.length < 1e-4: k = Qc @ hv(0, 1, 0); k = k - blade * k.dot(blade)
        k = _steady(k * 0.5, blade)
        roll = v.get("roll", 0.0)
        if roll: k = Quaternion(blade, math.radians(roll)) @ k
        # frame with KNUCKLE (in the across/side plane) mapped onto k
        ang = math.atan2(KNUCKLE.z, KNUCKLE.x)
        across = Quaternion(blade, -ang) @ k
        F = Matrix.Identity(4)
        F.col[0][:3] = across; F.col[1][:3] = blade; F.col[2][:3] = across.cross(blade)
        FR = F.copy(); FR.translation = grip
        FL = F.copy(); FL.translation = grip - blade * back
        MR = FR @ S_R.inverted(); ML = FL @ S_L.inverted()
        wr, wl = MR.translation.copy(), ML.translation.copy()
    sR = two_bone(P, "upperarm_r", "lowerarm_r", "hand_r", wr, pole_r, end_M=MR)
    sL = two_bone(P, "upperarm_l", "lowerarm_l", "hand_l", wl, pole_l, end_M=ML)
    if log is not None:
        if pulled > 0.06: log.append(f"{tag} grip pulled in {pulled:.2f} m to stay in reach")
        if sR > 0.004: log.append(f"{tag} right arm short by {sR:.3f}")
        if sL > 0.004: log.append(f"{tag} left arm short by {sL:.3f}")
        # the blade must stay clear of the head and the trunk
        head = P.world("Head").translation + Vector((0, 0, 0.09)); chest = P.world("spine_02").translation; hips = P.world("pelvis").translation
        for nm, c, rad in (("head", head, 0.15), ("chest", chest, 0.17), ("hips", hips, 0.17)):
            a0 = grip + blade * 0.12; ab = blade * 1.45
            tt = max(0.0, min(1.0, (c - a0).dot(ab) / ab.dot(ab))); dd = (a0 + ab * tt - c).length
            if dd < rad: log.append(f"{tag} blade {dd:.2f} m from the {nm} (at {tt * 1.45 + 0.12:.2f} m up the blade)")
        tip = grip + blade * 1.6
        if tip.z < 0.04: log.append(f"{tag} tip {-tip.z + 0.04:.2f} m into the ground")
    for n, q in CURL.items(): P.set_local_quat(n, q)
    return P


def bake(name, seconds, keys, loop=False):
    """Keys every frame at 30 fps into a new action. Returns the problems found (reach, blade through the body)."""
    old = bpy.data.actions.get(name)
    if old: bpy.data.actions.remove(old)
    act = bpy.data.actions.new(name)
    act.use_fake_user = True
    ad = ARM.animation_data or ARM.animation_data_create()
    ad.action = act
    n = max(2, int(round(seconds * FPS)))
    log = []
    for pb in ARM.pose.bones:
        pb.rotation_mode = "QUATERNION"
    prev = {}
    ROLL["prev"] = None; ROLL["hand_peak"] = (0.0, 0); BEND.clear(); TWIST.clear()
    for f in range(n + 1):
        t = f / n
        P = build_pose(sample(keys, t), log, f"{name} f{f}")
        ROLL["prev"] = ROLL["pending"]
        hq = P.world("hand_r").to_quaternion()                      # how far the sword hand turns in one frame (wrist flips show here)
        if f > 0:
            turn = math.degrees(ROLL["hq"].rotation_difference(hq).angle)
            if turn > 180: turn = 360 - turn
            if turn > ROLL.get("hand_peak", (0, 0))[0]: ROLL["hand_peak"] = (turn, f)
        ROLL["hq"] = hq
        for bn in ORDER:
            pb = ARM.pose.bones[bn]
            b = P.basis.get(bn)
            q = b.to_quaternion() if b is not None else Quaternion()
            if bn in prev and prev[bn].dot(q) < 0: q.negate()      # no flips between frames
            prev[bn] = q.copy()
            pb.rotation_quaternion = q
            pb.keyframe_insert("rotation_quaternion", frame=f)
            if bn == "pelvis":
                pb.location = b.translation if b is not None else Vector()
                pb.keyframe_insert("location", frame=f)
    act.frame_range = (0, n) if hasattr(act, "frame_range") and False else act.frame_range
    return log


def show(name):
    a = bpy.data.actions[name]; ad = ARM.animation_data
    ad.action = a
    try: ad.action_slot = a.slots[0]
    except Exception: pass
    SC.frame_start = 0; SC.frame_end = int(a.frame_range[1])
    return a


# ----------------------------------------------------------------------------------------------- the clips
# Stance: left foot forward, right foot back and turned out (a right-handed swordsman). footL / footR = (r, f, toes-out deg[, lift]).
FL0, FR0 = (-0.17, 0.24, 8), (0.19, -0.30, 50)
HIP = 0.83      # hip height in the stance (0.917 standing straight)

GUARD = {"pel": (0.0, -0.03, HIP), "pyaw": -18, "cyaw": -24, "lean": 6, "footL": FL0, "footR": FR0,
         "grip": (0.08, 0.28, -0.30), "blade": (-0.10, 0.62, 0.78)}


def K(t, e="io", **kw):
    d = dict(GUARD); d.update(kw); d["t"] = t; d["e"] = e
    for f in ("footL", "footR"): d[f] = tuple(d[f]) + (0.0,) * (4 - len(d[f]))
    return d


CLIPS = {}

# The guard: sword in front of the hips, point at the foe's face; a slow breath.
CLIPS["TH_Idle"] = (2.0, [
    K(0.0),
    K(0.5, pel=(0.0, -0.03, HIP - 0.012), lean=7.5, grip=(0.08, 0.28, -0.305), blade=(-0.10, 0.64, 0.77)),
    K(1.0),
], True)

# Cut from the right shoulder down to the left hip (the first cut of a chain). The blow lands at 0.50.
CLIPS["TH_Cut_A"] = (1.0, [
    K(0.0),
    K(0.16, pel=(0.04, -0.08, HIP - 0.01), pyaw=-30, cyaw=-48, lean=2, grip=(0.20, 0.22, -0.12), blade=(0.10, 0.10, 1.0)),
    K(0.34, "out", pel=(0.06, -0.11, HIP - 0.02), pyaw=-36, cyaw=-62, lean=-2, grip=(0.24, 0.16, 0.06), blade=(0.30, -0.55, 0.78)),
    K(0.43, "in", pel=(0.03, -0.04, HIP - 0.03), pyaw=-24, cyaw=-34, lean=6, grip=(0.16, 0.34, 0.10), blade=(0.15, 0.30, 0.94)),
    K(0.50, "lin", pel=(-0.01, 0.06, HIP - 0.06), pyaw=-4, cyaw=4, lean=16, grip=(0.02, 0.43, -0.16), blade=(-0.12, 0.97, 0.05)),
    K(0.58, "out", pel=(-0.03, 0.09, HIP - 0.08), pyaw=10, cyaw=30, lean=20, grip=(-0.08, 0.28, -0.32), blade=(-0.66, 0.62, -0.42)),
    K(0.78, pel=(-0.03, 0.08, HIP - 0.07), pyaw=12, cyaw=36, lean=18, grip=(-0.10, 0.25, -0.34), blade=(-0.78, 0.44, -0.44)),
    K(1.0, pel=(-0.02, 0.05, HIP - 0.05), pyaw=8, cyaw=28, lean=14, grip=(-0.09, 0.26, -0.33), blade=(-0.70, 0.56, -0.44)),
], False)

# The return cut: from the left hip, level and rising, out to the right. Lands at 0.50.
CLIPS["TH_Cut_B"] = (1.0, [
    K(0.0),
    K(0.18, pel=(-0.03, -0.06, HIP - 0.01), pyaw=14, cyaw=40, lean=6, grip=(-0.10, 0.24, -0.22), blade=(-0.60, -0.55, -0.05)),
    K(0.38, "out", pel=(-0.04, -0.08, HIP - 0.02), pyaw=18, cyaw=52, lean=4, grip=(-0.13, 0.20, -0.20), blade=(-0.45, -0.80, 0.05)),
    K(0.45, "in", pel=(-0.02, -0.02, HIP - 0.03), pyaw=8, cyaw=22, lean=8, grip=(-0.08, 0.36, -0.17), blade=(-0.92, 0.30, 0.05)),
    K(0.50, "lin", pel=(0.0, 0.05, HIP - 0.05), pyaw=-2, cyaw=-6, lean=12, grip=(0.0, 0.43, -0.14), blade=(0.10, 0.98, 0.08)),
    K(0.58, "out", pel=(0.02, 0.07, HIP - 0.05), pyaw=-16, cyaw=-40, lean=8, grip=(0.13, 0.30, -0.03), blade=(0.78, 0.35, 0.50), footR=(0.19, -0.30, 30)),
    K(0.78, pel=(0.02, 0.06, HIP - 0.04), pyaw=-18, cyaw=-46, lean=6, grip=(0.15, 0.26, 0.01), blade=(0.70, 0.10, 0.70), footR=(0.19, -0.30, 30)),
    K(1.0, pel=(0.01, 0.03, HIP - 0.03), pyaw=-16, cyaw=-36, lean=6, grip=(0.13, 0.27, -0.08), blade=(0.45, 0.30, 0.84)),
], False)

# The thrust: hands drawn back to the right ribs, then driven straight out with a short step. Lands at 0.52.
CLIPS["TH_Thrust"] = (1.0, [
    K(0.0),
    K(0.25, pel=(0.03, -0.10, HIP - 0.02), pyaw=-30, cyaw=-50, lean=4, grip=(0.20, 0.10, -0.20), blade=(-0.25, 0.95, 0.12)),
    K(0.40, "out", pel=(0.04, -0.12, HIP - 0.03), pyaw=-32, cyaw=-54, lean=4, grip=(0.22, 0.06, -0.20), blade=(-0.25, 0.95, 0.10)),
    K(0.46, "in", pel=(0.01, 0.0, HIP - 0.06), pyaw=-14, cyaw=-18, lean=10, grip=(0.10, 0.30, -0.16), blade=(-0.10, 0.99, 0.06), footL=(-0.17, 0.34, 8, 0.05)),
    K(0.52, "lin", pel=(-0.02, 0.14, HIP - 0.09), pyaw=6, cyaw=18, lean=18, grip=(-0.02, 0.50, -0.12), blade=(0.02, 1.0, 0.02), footL=(-0.17, 0.42, 8)),
    K(0.64, "out", pel=(-0.02, 0.15, HIP - 0.10), pyaw=8, cyaw=22, lean=20, grip=(-0.03, 0.50, -0.13), blade=(0.03, 1.0, 0.0), footL=(-0.17, 0.42, 8)),
    K(0.84, pel=(0.0, 0.06, HIP - 0.04), pyaw=-8, cyaw=-10, lean=10, grip=(0.06, 0.32, -0.24), blade=(-0.08, 0.80, 0.55), footL=(-0.17, 0.36, 8, 0.03)),
    K(1.0),
], False)

# The overhead blow: both hands above the head, the blade falls straight down the middle. Lands at 0.52.
CLIPS["TH_Overhead"] = (1.1, [
    K(0.0),
    K(0.22, pel=(0.0, -0.06, HIP + 0.02), pyaw=-8, cyaw=-10, lean=-4, grip=(0.04, 0.22, 0.30), blade=(0.05, -0.20, 0.98)),
    K(0.38, "out", pel=(0.0, -0.08, HIP + 0.03), pyaw=-6, cyaw=-8, lean=-8, grip=(0.03, 0.10, 0.34), blade=(0.05, -0.62, 0.78)),
    K(0.46, "in", pel=(0.0, -0.01, HIP - 0.01), pyaw=-4, cyaw=-4, lean=4, grip=(0.02, 0.30, 0.26), blade=(0.0, 0.35, 0.94)),
    K(0.52, "lin", pel=(0.0, 0.07, HIP - 0.08), pyaw=-2, cyaw=0, lean=20, grip=(0.0, 0.46, -0.06), blade=(0.0, 0.98, 0.20)),
    K(0.60, "out", pel=(0.0, 0.09, HIP - 0.13), pyaw=-2, cyaw=0, lean=28, grip=(0.0, 0.36, -0.30), blade=(0.0, 0.92, -0.38)),
    K(0.82, pel=(0.0, 0.08, HIP - 0.12), pyaw=-2, cyaw=0, lean=26, grip=(0.0, 0.34, -0.30), blade=(0.0, 0.93, -0.36)),
    K(1.0, pel=(0.0, 0.04, HIP - 0.07), pyaw=-6, cyaw=-8, lean=16, grip=(0.03, 0.32, -0.30), blade=(-0.04, 0.96, -0.10)),
], False)

# The wide sweep for the heavy blades: wound up behind the right hip, level through the middle, round to the left. Lands at 0.52.
CLIPS["TH_Sweep"] = (1.2, [
    K(0.0),
    K(0.20, pel=(0.05, -0.10, HIP - 0.03), pyaw=-38, cyaw=-60, lean=4, grip=(0.20, 0.18, -0.14), blade=(0.80, -0.10, 0.25)),
    K(0.36, "out", pel=(0.06, -0.12, HIP - 0.04), pyaw=-45, cyaw=-75, lean=2, grip=(0.22, 0.12, -0.12), blade=(0.55, -0.80, 0.15)),
    K(0.45, "in", pel=(0.03, -0.04, HIP - 0.05), pyaw=-24, cyaw=-35, lean=8, grip=(0.16, 0.30, -0.14), blade=(0.95, 0.25, 0.05)),
    K(0.52, "lin", pel=(-0.02, 0.05, HIP - 0.07), pyaw=0, cyaw=8, lean=12, grip=(0.0, 0.42, -0.16), blade=(0.0, 1.0, 0.0), footR=(0.19, -0.30, 30)),
    K(0.60, "out", pel=(-0.04, 0.07, HIP - 0.07), pyaw=22, cyaw=50, lean=10, grip=(-0.10, 0.30, -0.14), blade=(-0.92, 0.30, 0.0), footR=(0.19, -0.30, 20)),
    K(0.74, pel=(-0.03, 0.05, HIP - 0.09), pyaw=28, cyaw=62, lean=8, grip=(-0.12, 0.22, -0.14), blade=(-0.75, -0.55, 0.05), footR=(0.19, -0.30, 20)),
    K(1.0, pel=(-0.03, 0.04, HIP - 0.08), pyaw=22, cyaw=50, lean=8, grip=(-0.10, 0.25, -0.18), blade=(-0.80, -0.30, -0.10), footR=(0.19, -0.30, 30)),
], False)


# ----------------------------------------------------------------------------------------------- standing: the idle and the one-handed guards
# The library's Idle is an A-pose with the arms held away from the body and its Sword_Idle a deep, wide squat with the head down.
def K1(t, base, e="io", **kw):
    d = dict(base); d.update(kw); d["t"] = t; d["e"] = e; d["mode"] = "one"
    for f in ("footL", "footR"): d[f] = tuple(d[f]) + (0.0,) * (4 - len(d[f]))
    return d


# Relaxed: weight a little on the right leg, arms hanging close, the sword low at the side with its point forward and down.
REST_POSE = {"pel": (0.02, 0.0, 0.905), "pyaw": -5, "cyaw": -8, "hyaw": 0, "lean": 1.0, "side": 1.5, "footL": (-0.11, 0.05, 9), "footR": (0.12, -0.04, 16),
             "grip": (0.26, 0.05, -0.50), "blade": (0.10, 0.90, -0.42), "lhand": (-0.25, 0.05, -0.51), "lcurl": 0.45,
             "poleR": (0.35, -0.9, -0.6), "poleL": (-0.35, -0.9, -0.6)}
CLIPS["TR_Idle"] = (4.0, [
    K1(0.0, REST_POSE),
    K1(0.5, REST_POSE, pel=(0.022, 0.0, 0.899), lean=2.2, cyaw=-9, grip=(0.26, 0.055, -0.495), blade=(0.10, 0.91, -0.40), lhand=(-0.25, 0.055, -0.505)),
    K1(1.0, REST_POSE),
], True)

# Guard with a one-handed sword: upright, left foot leading, the blade up between the hero and the foe, the free hand low in front.
G1 = {"pel": (0.0, -0.02, 0.865), "pyaw": -14, "cyaw": -22, "hyaw": 0, "lean": 5, "footL": (-0.15, 0.20, 8), "footR": (0.17, -0.24, 45),
      "grip": (0.22, 0.26, -0.30), "blade": (-0.22, 0.60, 0.77), "lhand": (-0.20, 0.24, -0.27), "lcurl": 0.5}
CLIPS["TR_Guard"] = (2.4, [
    K1(0.0, G1),
    K1(0.5, G1, pel=(0.0, -0.02, 0.856), lean=6.5, grip=(0.22, 0.265, -0.305), blade=(-0.22, 0.62, 0.75), lhand=(-0.20, 0.245, -0.275)),
    K1(1.0, G1),
], True)

# Guard with a shield: the shield arm forward across the body, the sword cocked upright at the right shoulder.
G2 = dict(G1, grip=(0.26, 0.14, -0.24), blade=(0.08, 0.38, 0.92), lhand=(-0.12, 0.40, -0.10), lcurl=0.9, lroll=-45, poleL=(-0.8, -0.2, -0.8))
CLIPS["TR_Guard_Shield"] = (2.4, [
    K1(0.0, G2),
    K1(0.5, G2, pel=(0.0, -0.02, 0.856), lean=6.5, grip=(0.26, 0.145, -0.245), blade=(0.08, 0.40, 0.91), lhand=(-0.12, 0.405, -0.105)),
    K1(1.0, G2),
], True)


# Levitating while a spell channels (2026-12-05: "a levitate animation that plays when players are channeling spells"): the game lifts
# the whole body off the ground; the clip is the floating pose. The left leg hangs nearly straight, the right knee bends with the foot back (round 3: both bent read as a squat), the chest
# opened and arched a little back, both arms spread low and out with the hands open, the weapon held upright; a slow rise and sink.
LEV = {"pel": (0.0, 0.0, 0.97), "pyaw": 0, "cyaw": 0, "hyaw": 0, "lean": -7.0, "side": 0.0, "footL": (-0.08, 0.03, 4, 0.06), "footR": (0.09, -0.20, 14, 0.24),   # round 2: the pelvis was low (0.85): a squat, not a hover
       "grip": (0.50, 0.10, -0.24), "blade": (0.18, 0.15, 0.97), "lhand": (-0.50, 0.10, -0.24), "lcurl": 0.15,
       "poleR": (0.6, -0.5, -0.6), "poleL": (-0.6, -0.5, -0.6)}
CLIPS["TR_Levitate"] = (3.0, [
    K1(0.0, LEV),
    K1(0.5, LEV, pel=(0.0, 0.0, 0.982), lean=-9.0, grip=(0.52, 0.11, -0.18), lhand=(-0.52, 0.11, -0.18), footL=(-0.08, 0.04, 6, 0.07), footR=(0.09, -0.18, 18, 0.26)),
    K1(1.0, LEV),
], True)

def build_all(only=None):
    out = {}
    for name, (secs, keys, loop) in CLIPS.items():
        if only and name not in only: continue
        log = bake(name, secs, keys, loop)
        out[name] = log
        print(f"{name}: {int(round(secs * FPS)) + 1} frames, {len(log)} problems")
        for line in log[:40]: print("   ", line)
    return out


def export(path):
    """The rig with only the TH_ clips, for the game's clip bake (data/avatar.json 'anims')."""
    names = sorted(a.name for a in bpy.data.actions if a.name in CLIPS)
    ad = ARM.animation_data
    # one NLA track per clip, named like the clip: the exporter then writes exactly these and none of the library's own clips
    for tr in list(ad.nla_tracks): ad.nla_tracks.remove(tr)
    ad.action = None
    for n in names:
        a = bpy.data.actions[n]
        tr = ad.nla_tracks.new(); tr.name = n + ("_Loop" if CLIPS.get(n, (0, 0, False))[2] else "")   # Godot's importer turns a _Loop suffix into a looping clip and drops it
        st = tr.strips.new(n, 0, a)
        try: st.action_slot = a.slots[0]
        except Exception: pass
        tr.mute = True
    for s in bpy.data.scenes:           # nothing selected anywhere, in any scene of the file
        for vl in s.view_layers:
            for o in vl.objects: o.select_set(False, view_layer=vl)
    scene = ARM.users_scene[0]; vl = scene.view_layers[0]
    ARM.select_set(True, view_layer=vl)
    for c in ARM.children:
        if c.type == "MESH" and c.name == "Mannequin": c.select_set(True, view_layer=vl)
    vl.objects.active = ARM
    for pb in ARM.pose.bones:
        pb.rotation_quaternion = Quaternion(); pb.location = Vector()
    # (the file must hold this one scene only: with a second scene the exporter mixed the two up, and a context override crashed Blender)
    bpy.ops.export_scene.gltf(filepath=path, export_format="GLB", use_selection=True, export_animations=True,
                              export_animation_mode="NLA_TRACKS", export_force_sampling=True, export_frame_step=1,
                              export_optimize_animation_size=False, export_skins=True, export_yup=True)
    for tr in list(ad.nla_tracks): ad.nla_tracks.remove(tr)
    return names
