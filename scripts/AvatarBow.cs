using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Weapon-type animation data (data/avatar.json "weaponAnims") and the procedural bow animation. The animation libraries have no archery
/// clips, so the bow is bone overrides (two-bone IK on both arms, a chest turn) blended over the clip that is playing:
///   carry   - a bow held while idle / walking / running: the bow arm holds it low in front, upright, string toward the body;
///   raise   - the bow arm comes up onto the aim line, the string hand comes to the string (fade-in "raise" s);
///   draw    - the string hand pulls the string back to the cheek; the string bends to the hand and an arrow lies on it;
///   release - at the shot the arrow leaves (the projectile), the string snaps back and twangs, the string hand flicks back;
///   lower   - back to the carry (fade-out "lower" s).
/// Player.AnimateAvatar drives raise..release from the attack timeline every frame with BowPose; a friend's hero (RemoteHero) plays
/// a whole shot with BowShot. 2026-12-05 bow pass: the bow sits in the fist with its limbs along the grip (avatar.json weapons.bow rot),
/// the string toward the archer; the string is drawn here (BowGear) so it can bend.
/// </summary>
public partial class Avatar
{
    /// <summary>The "weaponAnims" entry of a weapon type, or null.</summary>
    public static JsonElement? WeaponAnim(string wt) =>
        Cfg.TryGetProperty("weaponAnims", out var wa) && wa.TryGetProperty(wt, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    ArmPose? _arms;
    ArmPose? Arms
    {
        get
        {
            if (_arms != null && IsInstanceValid(_arms)) return _arms;
            if (_sk == null || !IsInstanceValid(_sk) || WeaponAnim("bow") is not { } cfg) return null;
            _arms = new ArmPose { Name = "ArmPose", Av = this, C = cfg }; _sk.AddChild(_arms);   // after HeadLook: the arms follow the turned chest
            return _arms;
        }
    }
    /// <summary>The current bow phase (carry, raise, draw, hold, release, lower or "") for logs and tests.</summary>
    public string ArmPhase => _arms != null && IsInstanceValid(_arms) ? _arms.Phase : "";
    /// <summary>
    /// Holds the bow pose this frame (it fades in over "raise" seconds and fades out over "lower" once calls stop).
    /// draw 0..1 = the string hand from the bow to the cheek; snap 0..1 = the release flick; aim = world direction of the shot.
    /// </summary>
    public void BowPose(float draw, float snap, Vector3 aim, string phase)
    {
        var a = Arms; if (a == null) return;
        a.SetMs = Time.GetTicksMsec(); a.Draw = Mathf.Clamp(draw, 0, 1); a.SnapT = Mathf.Clamp(snap, 0, 1); a.Aim = aim; a.Phase = phase;
    }
    /// <summary>A whole bow shot played on its own (a friend's hero): raise, draw, release at weaponAnims.bow.remoteHit of dur, lower.</summary>
    public void BowShot(float dur, Vector3 aim)
    {
        var a = Arms; if (a == null) return;
        a.ShotMs = Time.GetTicksMsec(); a.ShotDur = Mathf.Max(.25f, dur); a.ShotAim = aim;
    }
    /// <summary>The held bow's holder (grip) in the left hand, or null.</summary>
    internal Node3D? BowHolder()
    {
        foreach (var n in SlotNodes("weapon"))
            if (n is Node3D h && IsInstanceValid(h) && h.HasMeta("bone") && h.GetMeta("bone").AsString() == "hand_l") return h;
        return null;
    }
    /// <summary>World position of the arrow rest on the held bow (just above the grip hand), or null without a bow in the left hand.</summary>
    public Vector3? BowNock()
    {
        var h = BowHolder(); if (h == null || !h.IsInsideTree()) return null;
        float up = WeaponAnim("bow") is { } c ? JsonUtil.F(c, "nockUp", .05f) : .05f;
        return h.GlobalTransform * new Vector3(0, up, 0);
    }
    /// <summary>True while the swim stroke (AvatarSwim.cs) owns the arms.</summary>
    internal bool SwimArmsOn => _swim != null && IsInstanceValid(_swim) && Time.GetTicksMsec() - _swim.SetMs < 300;

    /// <summary>After the weapon is put in the hand (HoldGear): a held bow gets its drawn string and the bow pose / carry modifier.</summary>
    void BowGear()
    {
        var h = BowHolder();
        if (h == null) { if (_arms != null && IsInstanceValid(_arms)) _arms.SetString(null); return; }
        Arms?.SetString(h);
    }
}

/// <summary>Bow pose overrides on the skeleton (see Avatar.BowPose). Restores nothing: the animation rewrites the bones every frame.</summary>
public partial class ArmPose : SkeletonModifier3D
{
    public Avatar Av = null!; public JsonElement C;
    public ulong SetMs; public float Draw, SnapT; public Vector3 Aim = Vector3.Forward; public string Phase = "";
    public ulong ShotMs; public float ShotDur; public Vector3 ShotAim = Vector3.Forward;   // BowShot
    float _w, _wc, _snap; bool _init; Node3D? _arrow;
    int _chest, _neck, _head, _ul, _ll, _hl, _ur, _lr, _hr, _mr;
    readonly HashSet<string> _carryClips = new();

    float F(string k, float d) => JsonUtil.F(C, k, d);
    Vector3 V3(string k, Vector3 d) => C.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() >= 3 ? new Vector3(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle()) : d;
    bool B(string k, bool d) => C.TryGetProperty(k, out var v) ? v.ValueKind == JsonValueKind.True || (v.ValueKind != JsonValueKind.False && d) : d;

    // ---------------------------------------------------------------- the drawn string
    Node3D? _holder; MeshInstance3D? _segA, _segB; Vector3 _sTop, _sBot; bool _hasString;
    float _pull, _twang = -1f; bool _wasRel;

    /// <summary>
    /// Fits the string to the bow in this holder (null = no bow): the bow's own straight string (surface material W_bowstring, the chibi
    /// bows) is left out of its mesh, a stringless bow (KayKit "bow") needs none left out, and two thin segments are drawn from the tips
    /// (the highest and lowest points of the bow along its limbs) through the nock point. Bows with a string baked into one material
    /// (the old kit bows, the built-in procedural bow) keep their own string.
    /// </summary>
    public void SetString(Node3D? holder)
    {
        foreach (var s in new[] { _segA, _segB }) if (s != null && IsInstanceValid(s)) s.QueueFree();
        _segA = _segB = null; _hasString = false; _holder = holder; _pull = 0; _twang = -1;
        if (holder == null || !B("string", true)) return;
        bool need = false; float top = float.MinValue, bot = float.MaxValue; Vector3 pt = default, pb = default;
        foreach (var n in holder.FindChildren("*", "MeshInstance3D", true, false))
        {
            if (n is not MeshInstance3D mi || mi.Mesh == null) continue;
            var xf = mi.Transform; var p = mi.GetParent();   // mesh space -> holder space
            while (p != null && p != holder) { if (p is Node3D p3) xf = p3.Transform * xf; p = p.GetParent(); }
            if (p == null) continue;
            for (Node? q = mi; q != null && q != holder; q = q.GetParent()) if (q.Name.ToString() == "KK_bow") need = true;   // the stringless KayKit bow
            int strSurf = -1;
            for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++) if ((mi.Mesh.SurfaceGetMaterial(s)?.ResourceName ?? "") == "W_bowstring") strSurf = s;
            if (strSurf >= 0) { need = true; WithoutSurface(mi, strSurf); }
            for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
            {
                var arr = mi.Mesh.SurfaceGetArrays(s); if (arr[(int)Mesh.ArrayType.Vertex].VariantType == Variant.Type.Nil) continue;
                foreach (var v in (Vector3[])arr[(int)Mesh.ArrayType.Vertex])
                {
                    var w = xf * v;
                    if (w.Y > top) { top = w.Y; pt = w; }
                    if (w.Y < bot) { bot = w.Y; pb = w; }
                }
            }
        }
        if (!need || top <= bot) return;
        _sTop = pt; _sBot = pb; _hasString = true;
        var mat = MatCache.Get("bow.string", () => new StandardMaterial3D { AlbedoColor = new Color(.93f, .89f, .8f), Roughness = .6f });   // shared (MatCache)
        MeshInstance3D Seg() => new() { Mesh = new CylinderMesh { TopRadius = 1, BottomRadius = 1, Height = 1, RadialSegments = 4, Rings = 1 }, MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Name = "BowString" };
        _segA = Seg(); _segB = Seg(); holder.AddChild(_segA); holder.AddChild(_segB);
        StringTo((_sTop + _sBot) / 2);
    }

    /// <summary>A copy of a mesh without one surface (the straight string); the surface overrides (gear glow, tints) follow their surfaces.</summary>
    static void WithoutSurface(MeshInstance3D mi, int skip)
    {
        var src = mi.Mesh; var am = new ArrayMesh(); var over = new List<Material?>();
        for (int s = 0; s < src.GetSurfaceCount(); s++)
        {
            if (s == skip) continue;
            var arr = src.SurfaceGetArrays(s);
            for (int ci = (int)Mesh.ArrayType.Custom0; ci <= (int)Mesh.ArrayType.Custom3; ci++) arr[ci] = new Variant();
            am.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arr);
            am.SurfaceSetMaterial(am.GetSurfaceCount() - 1, src.SurfaceGetMaterial(s));
            over.Add(mi.GetSurfaceOverrideMaterial(s));
        }
        mi.Mesh = am;   // overrides belong to the mesh's surfaces: set them again on the new one
        for (int s = 0; s < over.Count; s++) mi.SetSurfaceOverrideMaterial(s, over[s]);
    }

    /// <summary>Lays the string from the top tip through nock (holder space) to the bottom tip.</summary>
    void StringTo(Vector3 nock)
    {
        if (_segA == null || _segB == null || !IsInstanceValid(_segA) || !IsInstanceValid(_segB)) return;
        float r = F("stringRadius", .006f);
        Seg(_segA, _sTop, nock, r); Seg(_segB, nock, _sBot, r);
    }
    static void Seg(MeshInstance3D m, Vector3 a, Vector3 b, float r)
    {
        var d = b - a; float L = d.Length(); if (L < 1e-5f) { m.Visible = false; return; }
        m.Visible = true; var y = d / L;
        var x = y.Cross(Mathf.Abs(y.Dot(Vector3.Forward)) > .9f ? Vector3.Right : Vector3.Forward).Normalized(); var z = x.Cross(y).Normalized();
        m.Transform = new Transform3D(new Basis(x * r, y * L, z * r), (a + b) / 2);
    }

    // ---------------------------------------------------------------- the pose
    public override void _ProcessModificationWithDelta(double delta)
    {
        var sk = GetSkeleton(); if (sk == null || Av == null || !GodotObject.IsInstanceValid(Av)) return;
        if (!_init)
        {
            _init = true; _chest = sk.FindBone("spine_03"); _neck = sk.FindBone("neck_01"); _head = sk.FindBone("Head");
            _ul = sk.FindBone("upperarm_l"); _ll = sk.FindBone("lowerarm_l"); _hl = sk.FindBone("hand_l");
            _ur = sk.FindBone("upperarm_r"); _lr = sk.FindBone("lowerarm_r"); _hr = sk.FindBone("hand_r"); _mr = sk.FindBone("middle_01_r");
            if (C.TryGetProperty("carryClips", out var cc) && cc.ValueKind == JsonValueKind.Array)
                foreach (var k in cc.EnumerateArray()) if (k.GetString() is { Length: > 0 } key && Avatar.Clip(key) is { Length: > 0 } clip) _carryClips.Add(clip);
        }
        float dt = Mathf.Clamp((float)delta, 0.0001f, .1f);
        ulong now = Time.GetTicksMsec();
        RunShot(now);
        bool on = now - SetMs < 120;
        var holder = _holder != null && GodotObject.IsInstanceValid(_holder) && _holder.IsInsideTree() ? _holder : Av.BowHolder();
        bool carry = !on && holder != null && holder.IsVisibleInTree() && B("carry", true) && _carryClips.Contains(Av.Cur) && !Av.SwimArmsOn;
        _w = Mathf.MoveToward(_w, on ? 1f : 0f, dt / Mathf.Max(.02f, on ? F("raise", .2f) : F("lower", .28f)));
        _wc = Mathf.MoveToward(_wc, carry ? 1f : 0f, dt / Mathf.Max(.02f, F("carryBlend", .25f)));
        _snap = Mathf.MoveToward(_snap, on ? SnapT : 0f, dt / Mathf.Max(.01f, F("snap", .06f)));
        if (!on && _w <= 0) Phase = _wc > .001f ? "carry" : "";
        else if (!on) Phase = "lower";
        bool released = on && (Phase == "release" || SnapT > .5f);
        bool bones = _ul >= 0 && _ll >= 0 && _hl >= 0 && _ur >= 0 && _lr >= 0 && _hr >= 0 && _head >= 0;
        if (!bones || (_w <= .001f && _wc <= .001f))
        {
            if (_arrow != null) _arrow.Visible = false;
            UpdateString(sk, holder, false, false, dt);
            return;
        }
        float w = _w * _w * (3 - 2 * _w), wc = _wc * _wc * (3 - 2 * _wc);

        // the hero's frame, in skeleton space
        var toSk = sk.GlobalTransform.Basis.Inverse();
        var fw = -Av.GlobalBasis.Z; fw.Y = 0; fw = fw.LengthSquared() > 1e-4f ? fw.Normalized() : Vector3.Forward;
        var rt = fw.Cross(Vector3.Up).Normalized();
        Vector3 Fs = (toSk * fw).Normalized(), Us = (toSk * Vector3.Up).Normalized(), Rs = (toSk * rt).Normalized();
        Vector3 Off(Vector3 v) => Rs * v.X + Us * v.Y + Fs * v.Z;
        var S = sk.GetBoneGlobalPose(_ul).Origin;
        float armL = (sk.GetBoneGlobalPose(_ll).Origin - S).Length() + (sk.GetBoneGlobalPose(_hl).Origin - sk.GetBoneGlobalPose(_ll).Origin).Length();
        Basis? holdInv = holder != null ? holder.Transform.Basis.Orthonormalized().Inverse() : null;
        float cant = Mathf.DegToRad(F("cant", 8f));

        // carry: the bow arm bent at the elbow, the fist at the hip in front, the bow upright (its top leaning a little forward)
        if (wc > .001f && holder != null)
        {
            var ch = V3("carryHand", new Vector3(.15f, -.55f, .5f));
            var TLc = S + (-Rs * ch.X + Us * ch.Y + Fs * ch.Z) * armL;
            ArmPose.Solve(sk, _ul, _ll, _hl, TLc, Off(V3("carryPole", new Vector3(-.3f, -1f, -.5f))), wc, null);
            var Dc = (sk.GetBoneGlobalPose(_hl).Origin - sk.GetBoneGlobalPose(_ll).Origin).Normalized();   // the forearm as solved
            var y = (Us - Dc * Us.Dot(Dc)); if (y.LengthSquared() < 1e-4f) y = Fs;
            y = y.Normalized(); var outward = (-Rs - Dc * (-Rs).Dot(Dc)).Normalized();
            y = (y * Mathf.Cos(cant) + outward * Mathf.Sin(cant)).Normalized();
            if (holdInv is { } hi) HandTo(sk, _hl, new Basis(y.Cross(Dc).Normalized(), y, Dc) * hi, wc);
        }

        if (w > .001f)
        {
            var aimW = Aim.LengthSquared() > 1e-4f ? Aim.Normalized() : fw;
            var D = (toSk * aimW).Normalized();
            // chest turns so the bow shoulder leads; neck turns back so the head stays on the target
            float tw = Mathf.DegToRad(F("twist", 38f)) * w;
            if (_chest >= 0 && tw != 0) RotGlobal(sk, _chest, new Quaternion(Us, -tw));
            if (_neck >= 0 && tw != 0) RotGlobal(sk, _neck, new Quaternion(Us, tw * .85f));
            S = sk.GetBoneGlobalPose(_ul).Origin;

            // anchor at the cheek; the bow hand sits on the aim line through it, at arm's reach
            var A = sk.GetBoneGlobalPose(_head).Origin + Off(V3("cheek", new Vector3(.05f, .05f, .1f)));
            float R = F("reach", .97f) * armL; var m = A - S; float md = m.Dot(D), disc = md * md - (m.LengthSquared() - R * R);
            float t = disc > 0 ? -md + Mathf.Sqrt(disc) : Mathf.Max(.3f, -md);
            var TL = A + D * t;

            // bow hand: the bow upright (top leaning out by cant), its string side toward the archer; the fist's grip axis is the bow's
            // limbs and the forearm runs along the shot (avatar.json weapons.bow rot), so the wrist stays straight
            Basis? bowHand = null;
            if (holdInv is { } hi)
            {
                var y = (Us - D * Us.Dot(D)).Normalized(); var outward = (-Rs - D * (-Rs).Dot(D)).Normalized();
                y = (y * Mathf.Cos(cant) + outward * Mathf.Sin(cant)).Normalized();
                bowHand = new Basis(y.Cross(D).Normalized(), y, D) * hi;
            }
            Solve(sk, _ul, _ll, _hl, TL, Off(V3("poleLeft", new Vector3(-.5f, -.85f, 0))), w, bowHand);

            // string hand: from the string at the bow (nock) to the anchor, then the release flick
            var nockP = TL - D * F("nock", .16f);
            var TR = nockP.Lerp(A, Draw) + Off(V3("snapOffset", new Vector3(.1f, .02f, -.14f))) * _snap;
            Solve(sk, _ur, _lr, _hr, TR, Off(V3("poleRight", new Vector3(.45f, .2f, -1f))), w, null);
        }

        UpdateString(sk, holder, on && w > .3f, released, dt);

        // the nocked arrow: on the string from the start of the draw to the release, pointing through the arrow rest
        bool show = on && w > .6f && Draw > .02f && !released;
        if (show && (_arrow == null || !GodotObject.IsInstanceValid(_arrow))) _arrow = MakeArrow();
        if (_arrow != null && GodotObject.IsInstanceValid(_arrow))
        {
            _arrow.Visible = show;
            if (show)
            {
                var tail = StringPointWorld(sk, holder);
                var rest = Av.BowNock() ?? tail + (Aim.LengthSquared() > 1e-4f ? Aim.Normalized() : fw);
                var dir = rest - tail; dir = dir.LengthSquared() > 1e-4f ? dir.Normalized() : fw;
                var up = Mathf.Abs(dir.Dot(Vector3.Up)) > .98f ? Vector3.Right : Vector3.Up;
                _arrow.GlobalTransform = new Transform3D(Basis.LookingAt(dir, up), tail);
            }
        }
    }

    /// <summary>A friend's shot (BowShot): the same timeline Player.AnimateAvatar runs for the local hero.</summary>
    void RunShot(ulong now)
    {
        if (ShotDur <= 0) return;
        float t = (now - ShotMs) / 1000f, tHit = ShotDur * Mathf.Clamp(F("remoteHit", .7f), .2f, .95f);
        if (t > tHit + F("hold", .12f)) { ShotDur = 0; return; }
        float ds = Mathf.Min(F("raise", .2f) * .6f, tHit * .4f), de = Mathf.Max(ds + .02f, tHit * F("drawEnd", .88f));
        float u = Mathf.Clamp((t - ds) / (de - ds), 0, 1); u = u * u * (3 - 2 * u);
        bool rel = t >= tHit;
        SetMs = now; Draw = rel ? 1f : u; SnapT = rel ? 1f : 0f; Aim = ShotAim; Phase = rel ? "release" : t < ds ? "raise" : u < 1f ? "draw" : "hold";
    }

    /// <summary>Where the string hand holds the string (world): the middle of the fist (the middle finger's root, within reach of the wrist).</summary>
    Vector3 GripWorld(Skeleton3D sk)
    {
        var h = sk.GetBoneGlobalPose(_hr).Origin; var g = h;
        if (_mr >= 0) { var d = sk.GetBoneGlobalPose(_mr).Origin - h; float L = d.Length(); if (L > 1e-4f) g = h + d / L * Mathf.Min(L, .09f); }
        return sk.GlobalTransform * g;
    }
    /// <summary>The arrow's nock: on the drawn string when there is one, else the string hand.</summary>
    Vector3 StringPointWorld(Skeleton3D sk, Node3D? holder)
    {
        if (_hasString && holder != null && holder == _holder && _segA != null && GodotObject.IsInstanceValid(_segA))
        {
            var bottom = _segA.Transform.Origin + _segA.Transform.Basis.Y * .5f;   // the end of the upper segment = the nock
            return holder.GlobalTransform * bottom;
        }
        return GripWorld(sk);
    }

    /// <summary>The string: pulled to the string hand while drawing (never past its rest line toward the target), straight at rest, and
    /// a fading twang after the release.</summary>
    void UpdateString(Skeleton3D sk, Node3D? holder, bool drawing, bool released, float dt)
    {
        if (!_hasString || holder == null || holder != _holder) return;
        var mid = (_sTop + _sBot) / 2;
        if (released && !_wasRel && _pull > .2f) _twang = 0f;   // let go: the string snaps back and rings
        _wasRel = released;
        bool pull = drawing && !released;
        _pull = pull ? Mathf.MoveToward(_pull, 1f, dt / .08f) : 0f;
        var nock = mid;
        if (_pull > 0)
        {
            var p = holder.GlobalTransform.AffineInverse() * GripWorld(sk);
            p.Z = Mathf.Min(p.Z, mid.Z);                                  // the string side is holder -Z: never pushed toward the target
            p.Y = Mathf.Clamp(p.Y, Mathf.Lerp(_sBot.Y, _sTop.Y, .3f), Mathf.Lerp(_sBot.Y, _sTop.Y, .7f));
            nock = mid.Lerp(p, _pull);
        }
        else if (_twang >= 0)
        {
            _twang += dt;
            var sn = V3("stringSnap", new Vector3(.05f, 55f, 9f));
            nock = mid + new Vector3(0, 0, sn.X * Mathf.Exp(-sn.Z * _twang) * Mathf.Sin(sn.Y * _twang));
            if (_twang > 1f) _twang = -1f;
        }
        StringTo(nock);
    }

    Node3D MakeArrow()
    {
        float len = F("arrowLen", .78f);
        var root = new Node3D { Name = "NockedArrow", TopLevel = true };   // -Z = the arrow's point, origin = its nock
        var wood = MatCache.Get("arrow.wood", () => new StandardMaterial3D { AlbedoColor = new Color(.72f, .5f, .28f), Roughness = .7f });   // shared (MatCache)
        var steel = MatCache.Get("arrow.steel", () => new StandardMaterial3D { AlbedoColor = new Color(.82f, .85f, .9f), Metallic = .5f, Roughness = .35f });
        var fl = MatCache.Get("arrow.fletch", () => new StandardMaterial3D { AlbedoColor = new Color(.92f, .3f, .3f), Roughness = .8f, CullMode = BaseMaterial3D.CullModeEnum.Disabled });
        void Add(Mesh mesh, Material m, Vector3 pos, Vector3 rot) =>
            root.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = m, Position = pos, Rotation = rot, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        var alongZ = new Vector3(-Mathf.Pi / 2, 0, 0);   // a cylinder's +Y turned to -Z
        Add(new CylinderMesh { TopRadius = .011f, BottomRadius = .011f, Height = len - .08f, RadialSegments = 6, Rings = 1 }, wood, new Vector3(0, 0, -(len - .08f) / 2), alongZ);
        Add(new CylinderMesh { TopRadius = 0, BottomRadius = .026f, Height = .1f, RadialSegments = 6, Rings = 1 }, steel, new Vector3(0, 0, -(len - .05f)), alongZ);
        Add(new CylinderMesh { TopRadius = .016f, BottomRadius = .016f, Height = .025f, RadialSegments = 6, Rings = 1 }, fl, new Vector3(0, 0, -.012f), alongZ);   // nock
        foreach (float a in new[] { 0f, Mathf.Pi / 2 }) Add(new BoxMesh { Size = new Vector3(.06f, .004f, .12f) }, fl, new Vector3(0, 0, -.1f), new Vector3(0, 0, a));
        Av.AddChild(root);
        return root;
    }

    /// <summary>Pre-multiplies a skeleton-space rotation onto a bone's current global pose.</summary>
    internal static void RotGlobal(Skeleton3D sk, int b, Quaternion q)
    {
        int par = sk.GetBoneParent(b); var pg = par >= 0 ? sk.GetBoneGlobalPose(par).Basis.Orthonormalized() : Basis.Identity;
        var g = sk.GetBoneGlobalPose(b).Basis.Orthonormalized();
        sk.SetBonePoseRotation(b, (pg.Inverse() * (new Basis(q) * g)).GetRotationQuaternion().Normalized());
    }
    /// <summary>Turns a bone so its global basis (skeleton space) is global, blended by w.</summary>
    static void HandTo(Skeleton3D sk, int b, Basis global, float w)
    {
        int par = sk.GetBoneParent(b); var pg = par >= 0 ? sk.GetBoneGlobalPose(par).Basis.Orthonormalized() : Basis.Identity;
        SetLocal(sk, b, pg.Inverse() * global, w);
    }
    static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        a = a.Normalized(); b = b.Normalized(); float d = a.Dot(b);
        if (d < -.9999f) { var ax = a.Cross(Vector3.Up); if (ax.LengthSquared() < 1e-4f) ax = a.Cross(Vector3.Right); return new Quaternion(ax.Normalized(), Mathf.Pi); }
        var c = a.Cross(b); return new Quaternion(c.X, c.Y, c.Z, 1 + d).Normalized();
    }
    static void SetLocal(Skeleton3D sk, int b, Basis local, float w)
    {
        var cur = sk.GetBonePoseRotation(b); var tgt = local.Orthonormalized().GetRotationQuaternion().Normalized();
        sk.SetBonePoseRotation(b, cur.Slerp(tgt, w).Normalized());
    }
    /// <summary>Two-bone IK (upper arm, forearm, hand) toward target in skeleton space; the elbow bends toward pole; weight w blends with the clip.</summary>
    internal static void Solve(Skeleton3D sk, int iu, int il, int ih, Vector3 target, Vector3 pole, float w, Basis? handGlobal)   // (also the swim stroke, AvatarSwim.cs)
    {
        var gU = sk.GetBoneGlobalPose(iu); var gL = sk.GetBoneGlobalPose(il); var gH = sk.GetBoneGlobalPose(ih);
        Vector3 S = gU.Origin, E = gL.Origin, H = gH.Origin;
        float a = (E - S).Length(), b = (H - E).Length(); if (a < 1e-4f || b < 1e-4f) return;
        var toT = target - S; if (toT.LengthSquared() < 1e-6f) return;
        float d = Mathf.Clamp(toT.Length(), Mathf.Abs(a - b) + 1e-3f, (a + b) * .999f); var dir = toT.Normalized();
        float cosA = Mathf.Clamp((a * a + d * d - b * b) / (2 * a * d), -1, 1), sinA = Mathf.Sqrt(Mathf.Max(0, 1 - cosA * cosA));
        var perp = pole - dir * pole.Dot(dir);
        if (perp.LengthSquared() < 1e-6f) perp = (E - S) - dir * (E - S).Dot(dir);
        if (perp.LengthSquared() < 1e-8f) return;
        perp = perp.Normalized();
        var E2 = S + dir * (a * cosA) + perp * (a * sinA); var T2 = S + dir * d;
        var q1 = FromTo(E - S, E2 - S);
        var bU = new Basis(q1) * gU.Basis.Orthonormalized();
        var q2 = FromTo(new Basis(q1) * (H - E), T2 - E2);
        var bL = new Basis(q2 * q1) * gL.Basis.Orthonormalized();
        var bH = handGlobal ?? new Basis(q2 * q1) * gH.Basis.Orthonormalized();
        int pu = sk.GetBoneParent(iu); var gP = pu >= 0 ? sk.GetBoneGlobalPose(pu).Basis.Orthonormalized() : Basis.Identity;
        // weighted: the hand's chosen global turn is reached exactly only at full weight (fine for the fades)
        SetLocal(sk, iu, gP.Inverse() * bU, w);
        SetLocal(sk, il, bU.Inverse() * bL, w);
        SetLocal(sk, ih, bL.Inverse() * bH, w);
    }
}
