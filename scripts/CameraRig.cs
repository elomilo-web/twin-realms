using Godot;

namespace TwinRealms;

/// <summary>Free third-person camera. Mouse look, scroll to zoom, Esc frees the mouse, click recaptures it.</summary>
public partial class CameraRig : Node3D
{
    public Node3D? Target;
    public float Sensitivity => 0.0025f * Game.Set.Sens;
    public float MinPitch = -1.2f, MaxPitch = 0.9f;
    public float Distance = 5.0f;
    bool _jammed;   // the camera is pressed into the hero's head: the hero is not drawn

    Node3D _pivot = null!;
    SpringArm3D _arm = null!;
    Camera3D _cam = null!;
    float _pitch = -0.25f;
    float _shake;

    public void Shake(float amount) => _shake = Mathf.Max(_shake, amount * Game.Set.Shake);

    Vector2 _kick; float _fovT;
    /// <summary>Short punch of the camera along a world-space swing direction, optional tiny FOV pulse. Off when Shake setting is 0.</summary>
    public void Kick(Vector3 dir, float dist, bool fovPulse)
    {
        float s = Game.Set.Shake; if (s <= 0 || dir.LengthSquared() < .0001f) return;
        var right = GlobalTransform.Basis.X; dir = dir.Normalized();
        _kick += new Vector2(right.Dot(dir), -.4f) * dist * s;
        if (fovPulse) _fovT = Feel.FovPulseTime;
    }

    // sprint feel: FOV +6 deg and +0.4 m arm (0.35 s ease), footstep-synced 0.03 m vertical bob (bob off when Shake = 0)
    public bool Sprinting; float _spr, _bob;
    Vector3 _lead, _lastTp; float _lockB, _camLen = -1f; Node3D? _interpFor;
    Vector3 _frame; float _frameDist, _framePitch, _flickX, _switchT; double _flickT0, _flickCool;
    // 2026-12-06 (the owner: "moving up blocks still creates a clipping of the camera effect, it needs smoothness on the camera"): the
    // look point's height has its own critically damped follow (camera.stepSmooth on the ground, camera.airSmooth in a jump or fall),
    // and for a moment after a block step the arm's collision eases in instead of snapping (camera.stepInTime)
    float _hy, _hyV, _fpY, _fpYV, _stepHold, _hPrev, _stepGap, _stepDh, _sinceStep = 9f; bool _hySet, _fpYSet;
    /// <summary>A critically damped follow (no overshoot) reaching the goal in about <paramref name="smooth"/> s; allocation-free.</summary>
    static float Damp(float cur, float goal, ref float vel, float smooth, float dt)
    {
        smooth = Mathf.Max(.0001f, smooth); float w = 2f / smooth, x = w * dt, e = 1f / (1f + x + .48f * x * x + .235f * x * x * x);
        float ch = cur - goal, tmp = (vel + w * ch) * dt; vel = (vel - w * tmp) * e;
        return goal + (ch + tmp) * e;
    }
    /// <summary>The look height smoothing time now: on the ground or just after a block step the spring, in the air (a jump, a fall) nearly direct.</summary>
    float StepSmooth(float dt)
    {
        if (Target is Player sp && Mathf.Abs(sp.StepLift) > .01f) _stepHold = Tune.F("camera.stepHold", .35f); else _stepHold = Mathf.Max(0, _stepHold - dt);
        bool ground = Target is CharacterBody3D cb && cb.IsOnFloor() && !(Target is Player { Flying: true });
        return ground || _stepHold > 0 ? Tune.F("camera.stepSmooth", .15f) : Tune.F("camera.airSmooth", .03f);
    }
    public void StepBob() { if (Sprinting && Game.Set.Shake > 0) _bob = .03f * (Player.BuildMode ? Mathf.Clamp(Tune.F("camera.buildBobMul", .15f), 0f, 1f) : 1f); }   // mining mode: much less

    public Camera3D Camera => _cam;
    /// <summary>
    /// First person (Settings.FirstPerson, toggle_view key): the camera sits just in front of the hero's face at eye height and follows the
    /// head bone's bob lightly; the hero's yaw follows the camera (Player). The whole hero is moved to <see cref="HeadLayer"/>, which this
    /// camera does not draw (the shadow stays); only the view model is drawn: the arm copies on <see cref="FpLayer"/> and what the hands hold
    /// (FpGear.cs). Mounted or dead the view drops back to third person.
    /// </summary>
    public const uint HeadLayer = 1u << 19;
    /// <summary>First-person view model only (FpGear's arm copies): the third-person camera does not draw it.</summary>
    public const uint FpLayer = 1u << 18;
    const uint AllLayers = 0xFFFFFu;
    /// <summary>
    /// First-person arm sway (radians, skeleton space: x turns the raised arm toward the hero's left, y lowers it): the arms lag a little
    /// behind fast turns of the view and settle back (Avatar HeadLook adds it to the raised first-person arm).
    /// </summary>
    public Vector2 ArmSway { get; private set; }
    float _swYaw, _swPitch;
    float PitchMin => FirstPerson ? -1.45f : MinPitch;
    float PitchMax => FirstPerson ? 1.4f : MaxPitch;
    public bool FirstPerson => (Game.Set.FirstPerson || AutoFirstPerson) && Target is Player p && p == Player.Instance && !p.Mounted && !p.Dead;
    /// <summary>A-09, Settings > Game "First person while building": build mode (the pickaxe out) switches to first person by itself and back when it is put away.</summary>
    public static bool AutoFirstPerson => Game.Set.FirstPersonBuild && Player.BuildMode && BlockWorld.Enabled && BlockWorld.I?.Area != null;
    Vector3 _fpRel, _fpBase; bool _fpWas; float _sneakY;
    /// <summary>Horizontal facing of the camera in radians (rig yaw).</summary>
    public float Yaw => Rotation.Y;

    public override void _Ready()
    {
        _pivot = new Node3D { Name = "Pivot" };
        AddChild(_pivot);
        // a sphere, not a ray: a ray slips past wall edges and block corners, letting the near plane cut into the wall
        _arm = new SpringArm3D { Name = "Arm", SpringLength = Distance, Margin = 0.12f, CollisionMask = 1, Shape = new SphereShape3D { Radius = .28f } };
        _pivot.AddChild(_arm);
        _cam = new Camera3D { Name = "Camera", Fov = 70f, Far = 4500f, Current = true, CullMask = AllLayers & ~FpLayer };
        _arm.AddChild(_cam);
        ProcessPhysicsPriority = 1000;   // (_PhysicsProcess after the arm's own physics step)
        _pivot.Rotation = new Vector3(_pitch, 0, 0);
        if (!SceneryShots.Wanted()) Input.MouseMode = Input.MouseModeEnum.Captured;   // the quiet scenery bot never takes the mouse
    }

    public void ExcludeFromCollision(CollisionObject3D body) { _arm.AddExcludedObject(body.GetRid()); _armEx.Add(body.GetRid()); _exDirty = true; }
    readonly Godot.Collections.Array<Rid> _armEx = new();
    static readonly SphereShape3D _offProbe = new() { Radius = .3f };
    // round 23 (gen-1 GC hitches): the dozen physics queries a frame reuse two query objects (and cached probe spheres) instead of making
    // new engine objects each time; every engine-object wrapper is finalizable, so each one lived through a gen-0 collection into gen 1
    PhysicsShapeQueryParameters3D? _sq; PhysicsRayQueryParameters3D? _rq; bool _exDirty = true;
    PhysicsShapeQueryParameters3D ShapeQ(Shape3D shape, Vector3 at, Vector3 motion)
    {
        _sq ??= new PhysicsShapeQueryParameters3D { CollisionMask = 1 };
        if (_exDirty) { _sq.Exclude = _armEx; if (_rq != null) _rq.Exclude = _armEx; _exDirty = false; }
        _sq.Shape = shape; _sq.Transform = new Transform3D(Basis.Identity, at); _sq.Motion = motion; return _sq;
    }
    PhysicsRayQueryParameters3D RayQ(Vector3 a, Vector3 b)
    {
        if (_rq == null) { _rq = new PhysicsRayQueryParameters3D { CollisionMask = 1, HitBackFaces = true, Exclude = _armEx }; }
        if (_exDirty) { _rq.Exclude = _armEx; if (_sq != null) _sq.Exclude = _armEx; _exDirty = false; }
        _rq.From = a; _rq.To = b; return _rq;
    }
    static SphereShape3D Sphere(float r) { if (!_inSph.TryGetValue(r, out var s)) _inSph[r] = s = new SphereShape3D { Radius = r }; return s; }

    /// <summary>How much of the over-the-shoulder offset fits before a wall: the arm starts there, so the camera never sits
    /// beside the hero inside a wall (an HOffset alone shifts the view after the collision check and looks through walls).</summary>
    Vector3 FitShoulder(Vector3 want)
    {
        var space = GetWorld3D()?.DirectSpaceState; if (space == null || want.LengthSquared() < 1e-6f) return want;
        var from = _pivot.GlobalTransform; var motion = from.Basis * want;
        var r = space.CastMotion(ShapeQ(_offProbe, from.Origin, motion)); float safe = r.Length > 0 ? r[0] : 1f;
        return want * Mathf.Clamp(safe, 0f, 1f);
    }

    /// <summary>The farthest point from <paramref name="from"/> toward <paramref name="to"/> a sphere of radius r reaches without entering a wall.</summary>
    Vector3 Clear(Vector3 from, Vector3 to, float r)
    {
        var space = GetWorld3D()?.DirectSpaceState; var motion = to - from; if (space == null || motion.LengthSquared() < 1e-6f) return to;
        var res = space.CastMotion(ShapeQ(r == _offProbe.Radius ? _offProbe : Sphere(r), from, motion)); float safe = res.Length > 0 ? res[0] : 1f;
        return safe >= 1f ? to : from + motion * Mathf.Clamp(safe, 0f, 1f);
    }

    /// <summary>True when nothing solid (a wall, the ground, a block; not a creature) stands on the straight line between a and b.
    /// A ray also meets the back faces of the one-sided terrain and building meshes, which the arm's sphere cast passes through.</summary>
    bool SightClear(PhysicsDirectSpaceState3D space, Vector3 a, Vector3 b)
    {
        using var hit = space.IntersectRay(RayQ(a, b));
        if (hit.Count == 0) return true;
        if (hit["collider"].AsGodotObject() is CharacterBody3D or RigidBody3D) return true;   // a monster or a friend passing by: no jump in the view
        return ((Vector3)hit["position"]).DistanceTo(b) <= .4f;
    }

    /// <summary>
    /// The last word on the camera spot each frame: the hero's chest must be in plain sight of it. If a wall stands between (the sphere cast
    /// missed a back face, the arm started beside a ledge, the rig lagged round a corner), the camera comes in along the arm to the farthest
    /// spot that sees the chest, and eases back out from there like after any arm hit (the owner, 2026-12-06: never a wall between them).
    /// </summary>
    void KeepHeroInSight()
    {
        if (Target == null || GetWorld3D()?.DirectSpaceState is not { } space) return;
        var chest = Target.GlobalPosition + Vector3.Up * 1.2f;
        var at = _arm.GlobalTransform; var start = at.Origin; var back = at.Basis.Z.Normalized();
        // a tree's crown has no collider, so the arm swung into the leaves and the view was a wall of green (round 3; TreeChop.InCanopy)
        // (and not inside a wall or roof: a ray that starts inside one never hits it, so the view read as clear; round 14)
        bool Ok(Vector3 c) => SightClear(space, c, chest) && !TreeChop.InCanopy(c) && !InsideSolid(c, .08f);
        if (Ok(start + back * _camLen)) return;
        // mid pull-in (a few hundredths of a second, camera.pullInTime): a wall may stand between for those frames; the spot itself is in
        // open air (checked as it eased), so no jump yet
        if (_pullT > 0f && !InsideSolid(start + back * _camLen, .08f) && !TreeChop.InCanopy(start + back * _camLen)) return;
        foreach (float f in new[] { .8f, .6f, .45f, .3f, .15f, 0f })
        {
            float len = _camLen * f;
            if (!Ok(start + back * len)) continue;
            _camLen = len; _cam.Position = new Vector3(_cam.Position.X, _cam.Position.Y, len); _sightHold = .3f; return;
        }
        // even the arm's start is cut off (the shoulder offset round a corner): drop the offset and come in close behind the head
        _arm.Position = Vector3.Zero; start = _arm.GlobalTransform.Origin;
        float near = SightClear(space, start + back * .6f, chest) ? .6f : 0f;
        _camLen = near; _cam.Position = new Vector3(_cam.Position.X, _cam.Position.Y, near); _sightHold = .3f;
    }
    float _sightHold, _pullT, _leadKeep = 1f;

    /// <summary>
    /// 2026-12-06 (bot step course: walking down whole-block stairs, the steps behind the hero cut the arm from 4.5 m to 1.1 m in one frame;
    /// the owner: "snapping the camera oddly"): when something low behind the hero (a step, a ledge, a block top) cuts the arm short, the
    /// look point rises over it, eased (camera.autoRaise.in / .out seconds, at most camera.autoRaise.max metres), instead of the camera
    /// jumping in to the hero's back. Tilting the view did not help (bot round 2): with the 0.72-scale hero the look point is barely over a
    /// 1 m block, so a step right behind cut the arm at its very start. Only low things: a lift that does not clear it (a wall, a ceiling
    /// over the hero) is not taken, and the arm comes in as before.
    /// </summary>
    void AutoRaise(float hit, float dt)
    {
        float goal = 0f, dipGoal = 0f, want = _arm.SpringLength;
        var space = GetWorld3D()?.DirectSpaceState;
        if (space != null && Tune.F("camera.autoRaise.on", 1) > .5f && want > 1.6f)
        {
            float maxUp = Tune.F("camera.autoRaise.max", 1.2f), m = _arm.Margin, need = want - .3f;
            var ag = _arm.GlobalTransform; var back = ag.Basis.Z.Normalized(); var from = ag.Origin + Vector3.Down * _autoLift;   // (without this frame's lift)
            float Reach(float dy)
            {
                var o = from + Vector3.Up * dy;
                if (dy > 0f) { var up = space.CastMotion(ShapeQ(Sphere(.28f), from, Vector3.Up * dy)); if ((up.Length > 0 ? up[0] : 1f) < 1f) return -1f; }   // no room over the head (a ceiling)
                var r = space.CastMotion(ShapeQ(Sphere(.28f), o, back * want)); return (r.Length > 0 ? r[0] : 1f) * want - m;
            }
            // blocked now (or lifted a moment ago): the smallest lift that frees the arm
            bool cut = hit < want - .35f;
            if (cut || _autoLift > .01f)
                foreach (float dy in new[] { 0f, .2f, .4f, .6f, .85f, 1.1f, 1.4f })
                {
                    if (dy > maxUp + .001f) break;
                    if (Reach(dy) >= need) { goal = dy; break; }
                }
            // a low roof over the hero (an overhang, a doorway, a tunnel mouth): no lift clears it, so the arm dips under it instead. Asked
            // from where the hero will be in camera.autoRaise.lead seconds too, so the dip starts before the roof's edge cuts the arm
            // (bot step course: walking under a 2 m overhang dropped the camera 4.3 m into the hero's head in one frame)
            float basePitch = Mathf.Clamp(_pitch + _framePitch, MinPitch, MaxPitch), maxDip = Tune.F("camera.autoRaise.dipMax", .7f);
            var vel = Target is CharacterBody3D tb ? new Vector3(tb.Velocity.X, 0, tb.Velocity.Z) : Vector3.Zero;
            var yb = GlobalTransform.Basis;
            float ReachP(Vector3 o, float p) { var bk = yb * new Vector3(0, -Mathf.Sin(p), Mathf.Cos(p)); var r = space.CastMotion(ShapeQ(Sphere(.25f), o, bk * want)); return (r.Length > 0 ? r[0] : 1f) * want - m; }
            float Dip(Vector3 o)
            {
                // only under a roof, and only from a start in open air: on an open hill the point ahead sits in the next step, the arm
                // from there reads short and the camera dropped 0.6 m in three frames (bot hill course, 2026-12-06)
                if (InsideSolid(o, .2f)) return 0f;
                var roof = space.IntersectRay(PhysicsRayQueryParameters3D.Create(o, o + Vector3.Up * 1.6f, 1u));
                if (roof.Count == 0) return 0f;
                float r0 = ReachP(o, basePitch); if (r0 >= need) return 0f;
                // the first dip that frees the arm; else the one with the most room, when it gives clearly more (a roof over the hero and
                // steps behind: under the roof the arm still gains most of its length)
                float bestDp = 0f, bestR = r0 + .8f;
                foreach (float dp in new[] { .12f, .25f, .4f, .55f, .7f })
                {
                    if (dp > maxDip + .001f || basePitch + dp > MaxPitch) break;
                    float rr = ReachP(o, basePitch + dp); if (rr >= need) return dp;
                    if (rr > bestR) { bestR = rr; bestDp = dp; }
                }
                return bestDp;
            }
            if (goal == 0f && (cut || _autoPitch > .01f || vel.LengthSquared() > 1f))
            {
                float d0 = cut || _autoPitch > .01f ? Dip(from) : 0f;
                float d1 = vel.LengthSquared() > 1f ? Dip(from + vel * Tune.F("camera.autoRaise.lead", .25f)) : 0f;
                dipGoal = Mathf.Max(d0, d1);
            }
        }
        float tc = goal > _autoLift ? Tune.F("camera.autoRaise.in", .1f) : Tune.F("camera.autoRaise.out", .5f);
        _autoLift = Mathf.Lerp(_autoLift, goal, 1f - Mathf.Exp(-dt / Mathf.Max(.01f, tc)));
        if (_autoLift < .002f && goal == 0) _autoLift = 0;
        float tp = dipGoal > _autoPitch ? Tune.F("camera.autoRaise.dipIn", .12f) : Tune.F("camera.autoRaise.out", .5f);
        _autoPitch = Mathf.Lerp(_autoPitch, dipGoal, 1f - Mathf.Exp(-dt / Mathf.Max(.01f, tp)));
        if (_autoPitch < .002f && dipGoal == 0) _autoPitch = 0;
    }
    float _autoLift, _autoPitch;
    /// <summary>Why the camera last jumped in (debug, read by the autoplay step course): the hit lengths and what the arm touched.</summary>
    public float ViewY => _hy;
    public string DebugCam => $"{_autoLift:0.000},{_autoPitch:0.000},{_camLen:0.000},{_lead.Length():0.000}";   // (the smoothed view height: the bot step course reads it)
    public string SnapWhy = "";
    string HitNames()
    {
        if (GetWorld3D()?.DirectSpaceState is not { } sp) return "";
        var ag = _arm.GlobalTransform; var dir = ag.Basis.Z.Normalized(); var sb = new System.Text.StringBuilder();
        var r = sp.CastMotion(ShapeQ(Sphere(.28f), ag.Origin, dir * _arm.SpringLength)); float f = r.Length > 1 ? r[1] : 1f;
        var hits = sp.IntersectShape(ShapeQ(Sphere(.3f), ag.Origin + dir * _arm.SpringLength * f, Vector3.Zero), 3);
        foreach (var h in hits) { var o = h["collider"].AsGodotObject() as Node; sb.Append(o == null ? "?" : $"{o.GetType().Name} '{o.Name}' < '{o.GetParent()?.Name}'").Append("; "); }
        if (sp.IntersectShape(ShapeQ(Sphere(.28f), ag.Origin, Vector3.Zero), 1).Count > 0) sb.Append("arm start inside; ");
        return sb.ToString();
    }

    static readonly System.Collections.Generic.Dictionary<float, SphereShape3D> _inSph = new();
    /// <summary>A small sphere at p overlaps a wall, roof or block (static world only: not creatures, not the hero).</summary>
    bool InsideSolid(Vector3 p, float r)
    {
        if (GetWorld3D()?.DirectSpaceState is not { } space) return false;
        var hits = space.IntersectShape(ShapeQ(Sphere(r), p, Vector3.Zero), 4);
        bool found = false;
        foreach (var hit in hits) { if (!found && hit["collider"].AsGodotObject() is StaticBody3D) found = true; hit.Dispose(); }
        return found;
    }

    /// <summary>
    /// The SpringArm3D puts the camera at its own hit length on every physics step (its sphere cast along the arm). That cast misses a tree
    /// trunk beside the arm's line that still stands between the camera and the hero's chest, so the camera that KeepHeroInSight pulled in
    /// in _Process went back out behind the trunk until the next _Process: anything that read the camera in between (the autoplay detector,
    /// 1 s camera_view_blocked behind TreeColliders, round 11) saw the hero hidden. The spot this rig chose stays after the arm's step.
    /// </summary>
    public override void _PhysicsProcess(double delta)
    {
        if (_camSet && _cam != null && IsInstanceValid(_cam)) _cam.Position = _camPos;
    }
    Vector3 _camPos; bool _camSet;

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventMouseMotion m && Input.MouseMode == Input.MouseModeEnum.Captured)
        {
            if (Targeting.Current != null)
            {
                // flick detection: horizontal travel beyond 90 px within 0.15 s switches the lock to that side
                double now = Time.GetTicksMsec() / 1000.0;
                if (now - _flickT0 > .15 || Mathf.Sign(m.Relative.X) != Mathf.Sign(_flickX)) { _flickT0 = now; _flickX = 0; }
                _flickX += m.Relative.X;
                if (Mathf.Abs(_flickX) > 90f && now > _flickCool)
                {
                    if (Targeting.SwitchSide(_flickX > 0 ? 1 : -1)) { _flickCool = now + .45; _switchT = .35f; }
                    _flickX = 0;
                }
            }
            RotateY(-m.Relative.X * Sensitivity);
            _pitch = Mathf.Clamp(_pitch - m.Relative.Y * Sensitivity * (Game.Set.InvertY ? -1f : 1f), PitchMin, PitchMax);
            _pivot.Rotation = new Vector3(_pitch, 0, 0);
        }
        else if (e is InputEventMouseButton b && b.Pressed)
        {
            if (Player.BuildMode && b.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown && Player.Instance != null) Player.Instance.CycleBlock(b.ButtonIndex == MouseButton.WheelUp ? -1 : 1);   // build mode: the wheel picks the block
            else if (b.ButtonIndex == MouseButton.WheelUp) Distance = Mathf.Clamp(Distance - 0.5f, 2f, 12f);
            else if (b.ButtonIndex == MouseButton.WheelDown) Distance = Mathf.Clamp(Distance + 0.5f, 2f, 12f);
            else if (Input.MouseMode != Input.MouseModeEnum.Captured && !Ui.AnyOpen) Input.MouseMode = Input.MouseModeEnum.Captured;
        }
    }

    // controller look: right stick, radial deadzone (Settings > Controller), quadratic response, smoothed, with a turn boost when held at full tilt
    Vector2 _padV; float _padAcc; bool _padFlick = true;
    void PadLook(float dt)
    {
        if (!Inputs.HasPad || Ui.AnyOpen || Input.MouseMode != Input.MouseModeEnum.Captured) { _padV = Vector2.Zero; _padAcc = 0; return; }
        var rs = Inputs.Stick(JoyAxis.RightX, JoyAxis.RightY);
        if (Targeting.Current != null)
        {
            // locked on: a sideways flick of the stick switches to the next target on that side; yaw follows the lock
            if (Mathf.Abs(rs.X) > .7f && _padFlick) { if (Targeting.SwitchSide(rs.X > 0 ? 1 : -1)) _switchT = .35f; _padFlick = false; }
            else if (Mathf.Abs(rs.X) < .3f) _padFlick = true;
            rs.X = 0;
        }
        float len = rs.Length(); var goal = rs * len;   // fine aim near the centre, full speed at the edge
        _padAcc = len > .92f ? Mathf.MoveToward(_padAcc, 1f, dt / .45f) : Mathf.MoveToward(_padAcc, 0f, dt / .12f);
        _padV = _padV.Lerp(goal, 1f - Mathf.Exp(-16f * dt));
        if (_padV.LengthSquared() < 1e-6f) return;
        float sp = Mathf.Max(.05f, Game.Set.PadSens) * (1f + .7f * _padAcc);
        RotateY(-_padV.X * 2.8f * sp * dt);
        _pitch = Mathf.Clamp(_pitch - _padV.Y * 1.8f * sp * dt * (Game.Set.InvertY ? -1f : 1f), PitchMin, PitchMax);
        _pivot.Rotation = new Vector3(_pitch, 0, 0);
    }

    /// <summary>
    /// First-person eye: the hero's (interpolated) position plus the head bone's offset, smoothed so the head bob comes through lightly,
    /// a little above the bone and 0.16 m ahead of it along the view, which puts the camera just in front of the face (never inside it).
    /// </summary>
    void FirstPersonEye(Vector3 tp, float dt)
    {
        var rel = new Vector3(0, 1.62f * Player.HeroScale, 0);   // (the head bone below wins; game.scale.hero)
        if (Target is Player fpp && fpp.Form != null) rel = new Vector3(0, fpp.ViewH, 0);   // a creature form: its own eyes (Shapeshift.cs)
        else if (Target is Player p && p.Av?.Skel is { } sk)
        {
            int hb = sk.FindBone("Head");
            if (hb >= 0) { var hp = (sk.GlobalTransform * sk.GetBoneGlobalPose(hb)).Origin - p.GlobalPosition; if (hp.Y > .5f && hp.Length() < 2.6f) rel = hp + new Vector3(0, Tune.F("camera.fpEyeUp", .07f), 0); }
        }
        if (_fpRel == Vector3.Zero) _fpRel = rel;
        // mining mode (2026-12-04, the owner: "reduce head bob greatly in building/mining mode"): only game.camera.buildBobMul of the
        // head's sway about a slowly smoothed mean comes through
        if (_fpBase == Vector3.Zero) _fpBase = rel;
        _fpBase = _fpBase.Lerp(rel, 1f - Mathf.Exp(-2.5f * dt));
        if (Player.BuildMode) rel = _fpBase + (rel - _fpBase) * Mathf.Clamp(Tune.F("camera.buildBobMul", .15f), 0f, 1f);
        // horizontal: follow tightly (a lag would pull the camera back into the head); vertical: softer, so steps only bob it a little
        _fpRel = new Vector3(Mathf.Lerp(_fpRel.X, rel.X, 1f - Mathf.Exp(-30f * dt)), Mathf.Lerp(_fpRel.Y, rel.Y, 1f - Mathf.Exp(-9f * dt)), Mathf.Lerp(_fpRel.Z, rel.Z, 1f - Mathf.Exp(-30f * dt)));
        var fwd = new Vector3(-Mathf.Sin(Rotation.Y), 0, -Mathf.Cos(Rotation.Y));
        var eye = tp + _fpRel + fwd * Tune.F("camera.fpEyeFwd", .16f);
        // 2026-12-06: the eye's world height on its own spring too (block steps glide; jumps stay direct): camera.fpStepSmooth
        if (!_fpYSet || Mathf.Abs(eye.Y - _fpY) > 3f) { _fpY = eye.Y; _fpYV = 0; _fpYSet = true; }
        float sm = StepSmooth(dt); if (sm > Tune.F("camera.airSmooth", .03f)) sm = Tune.F("camera.fpStepSmooth", .12f);
        _fpY = Damp(_fpY, eye.Y, ref _fpYV, sm, dt); eye.Y = _fpY;
        GlobalPosition = eye;   // (the hero's body is not drawn in first person, FpGear.cs)
        _pivot.Rotation = new Vector3(_pitch, 0, 0);
    }

    public override void _Process(double delta)
    {
        using var _prof = Prof.Scope(Prof.Camera);   // frame profiler (Prof.cs)
        Follow(delta);
        // first-person arm sway: from how fast the view turned this frame (yaw left = +), lagging the arms the other way, eased
        float sdt = Mathf.Max((float)delta, .0001f);
        float yawV = Mathf.AngleDifference(_swYaw, Rotation.Y) / sdt, pitchV = (_pitch - _swPitch) / sdt; _swYaw = Rotation.Y; _swPitch = _pitch;
        var swGoal = FirstPerson ? new Vector2(Mathf.Clamp(-yawV * .025f, -.14f, .14f), Mathf.Clamp(pitchV * .02f, -.1f, .1f)) : Vector2.Zero;
        ArmSway = ArmSway.Lerp(swGoal, 1f - Mathf.Exp(-9f * sdt));
        // A-01: the camera is now where this frame draws it: solve the block aim through the reticle once, for the outline, the ghost,
        // digging and placing alike (PlayerBlocks.BlockAimFrame)
        if (Target is Player bp && bp == Player.Instance && IsInstanceValid(bp)) bp.BlockAimFrame();
    }
    /// <summary>
    /// Metres the arm must grow beyond Distance so the hero and the target are both whole on screen (the owner, 2026-12-05: "targeting
    /// something should zoom amera out and fully have player in frame"). The same projection as Targeting.OnScreen: for each corner of the
    /// hero's and the target's upright box (as seen across the view), depth along the view from a camera L metres behind the look point must
    /// satisfy |side| &lt;= tan(half FOV) x margin x depth, so L &gt;= |side| / (tan x margin) - forward. The largest L wins. The target is cut down
    /// to game.camera.lockFrame.maxHeight / maxRadius (huge bosses) and to farSep metres away (far foes), and the result to maxExtra.
    /// </summary>
    float FrameDist(Vector3 tp, Enemy e, Vector3 frame, float pitch)
    {
        var size = _cam.GetViewport()?.GetVisibleRect().Size ?? new Vector2(16, 9); float aspect = size.Y > 0 ? size.X / size.Y : 1.78f;
        float tanV = Mathf.Tan(Mathf.DegToRad(_cam.Fov) * .5f), tanH = tanV * aspect;
        if (_cam.KeepAspect == Camera3D.KeepAspectEnum.Width) { tanH = tanV; tanV = tanH / aspect; }
        float m = Mathf.Clamp(Tune.F("camera.lockFrame.margin", .82f), .3f, 1f); tanH *= m; tanV *= m;
        var b = new Basis(Vector3.Up, Rotation.Y) * new Basis(Vector3.Right, Mathf.Clamp(pitch, MinPitch, MaxPitch));
        Vector3 f = -b.Z, r = b.X, u = b.Y, look = tp + new Vector3(0, 1.6f * Player.HeroScale, 0) + frame;
        var ep = e.GlobalPosition; var off = ep - tp; float far = Tune.F("camera.lockFrame.farSep", 14f);
        if (off.Length() > far) ep = tp + off.Normalized() * far;
        float eh = Mathf.Min(e.HeightM(), Tune.F("camera.lockFrame.maxHeight", 4.5f)), er = Mathf.Min(e.Def.R * e.ScaleF(), Tune.F("camera.lockFrame.maxRadius", 1.6f));
        float hr = Tune.F("camera.lockFrame.heroRadius", .45f) * Player.HeroScale, hh = Tune.F("camera.lockFrame.heroHeight", 2.0f) * Player.HeroScale;
        float need = 0f;
        void Box(Vector3 foot, float rad, float h)
        {
            for (int i = 0; i < 4; i++)
            {
                var p = foot + r * (i % 2 == 0 ? -rad : rad) + Vector3.Up * (i < 2 ? 0f : h) - look;
                float fwd = p.Dot(f);
                need = Mathf.Max(need, Mathf.Max(Mathf.Abs(p.Dot(r) - Feel.Shoulder) / tanH, Mathf.Abs(p.Dot(u) - Feel.ShoulderUp) / tanV) - fwd);   // (the shoulder offset shifts the view)
            }
        }
        Box(tp, hr, hh); Box(ep, er, eh);
        return Mathf.Clamp(need - Distance, 0f, Tune.F("camera.lockFrame.maxExtra", 6f));
    }

    void Follow(double delta)
    {
        PadLook((float)delta);
        if (Target != null)
        {
            // follow the head height, smoothed
            // look-ahead: lead the camera along the horizontal motion (0.8 m run, 1.2 m sprint), tau 0.4 s, none while locked on
            // physics interpolation (project.godot): the hero's body moves on 60 Hz physics ticks but is drawn interpolated every frame,
            // so its animation, the camera and the world stay in step at any frame rate; the camera itself is not interpolated (it moves here)
            if (_interpFor != Target)
            {
                _interpFor = Target; GetTree().Root.PhysicsInterpolationMode = PhysicsInterpolationModeEnum.Off; PhysicsInterpolationMode = PhysicsInterpolationModeEnum.Off;
                if (Target is CharacterBody3D) { Target.PhysicsInterpolationMode = PhysicsInterpolationModeEnum.On; Target.ResetPhysicsInterpolation(); }
            }
            var tp = Target.PhysicsInterpolationMode == PhysicsInterpolationModeEnum.On ? Target.GetGlobalTransformInterpolated().Origin : Target.GlobalPosition; float dt = Mathf.Max((float)delta, .0001f);
            var hv = new Vector3(tp.X - _lastTp.X, 0, tp.Z - _lastTp.Z) / dt; _lastTp = tp;
            if (hv.Length() > 30f) { hv = Vector3.Zero; if (Target.PhysicsInterpolationMode == PhysicsInterpolationModeEnum.On) Target.ResetPhysicsInterpolation(); }   // teleport / respawn guard (no streak)
            if (FirstPerson) { FirstPersonEye(tp, (float)delta); goto lockTurn; }
            bool locked = Targeting.Current is Enemy le && IsInstanceValid(le);
            _lockB = Mathf.MoveToward(_lockB, locked ? 1f : 0f, (float)delta / .3f);
            float maxLead = Sprinting ? 1.2f : 0.8f;
            var leadGoal = locked ? Vector3.Zero : hv.LimitLength(6f) / 6f * maxLead;
            _lead = _lead.Lerp(leadGoal, 1f - Mathf.Exp(-(float)delta / .4f));
            if (locked) _lead = _lead.Lerp(Vector3.Zero, 1f - Mathf.Exp(-12f * (float)delta));
            // lock framing: look point = lerp(hero, target chest, 0.35); farther apart = farther back; tall targets tilt the view down; tau 0.25 s
            Vector3 frameGoal = Vector3.Zero; float distGoal = 0f, pitchGoal = 0f;
            if (locked && Targeting.Current is Enemy fe)
            {
                var chest = fe.GlobalPosition + Vector3.Up * fe.HeightM() * .6f; var hero = tp + new Vector3(0, 1.6f * Player.HeroScale, 0);
                frameGoal = (chest - hero) * .35f;
                pitchGoal = -.12f * Mathf.Clamp((fe.HeightM() - 2.5f) / 3f, 0f, 1f);
                distGoal = FrameDist(tp, fe, frameGoal, _pitch + pitchGoal);
            }
            else if (Targeting.Soft is Enemy se && IsInstanceValid(se) && Tune.F("camera.lockFrame.soft", 1) > .5f)
            {   // the auto target: the view does not turn to it, so only pull back for one ahead of the view (never chase one behind)
                var to = se.GlobalPosition - tp; to.Y = 0; var fw = new Vector3(-Mathf.Sin(Rotation.Y), 0, -Mathf.Cos(Rotation.Y));
                if (to.LengthSquared() > .25f && to.Normalized().Dot(fw) > Tune.F("camera.lockFrame.softCos", .5f)) distGoal = FrameDist(tp, se, Vector3.Zero, _pitch);
            }
            float kf = 1f - Mathf.Exp(-(float)delta / .25f);
            float kd = 1f - Mathf.Exp(-(float)delta / Mathf.Max(.02f, distGoal > _frameDist ? Tune.F("camera.lockFrame.outTime", .45f) : Tune.F("camera.lockFrame.inTime", .7f)));
            _frame = _frame.Lerp(frameGoal, kf); _frameDist = Mathf.Lerp(_frameDist, distGoal, kd); _framePitch = Mathf.Lerp(_framePitch, pitchGoal, kf);
            _pivot.Rotation = new Vector3(Mathf.Clamp(_pitch + _framePitch + _autoPitch, MinPitch, MaxPitch), 0, 0);   // (_autoPitch: dipping under a low roof, AutoRaise)
            _sneakY = Mathf.Lerp(_sneakY, Target is Player { Sneaking: true } ? -.28f * Player.HeroScale : 0f, 1f - Mathf.Exp(-6f * (float)delta));   // A-10: the view sinks with the crouch
            float stepY = Target is Player stepP ? -stepP.StepLift : 0f;   // a block step: the view rises with the eased model, not with the body's jump up
            // (camera.lookUp: the look point a little over the head: with the 0.72-scale hero it sat ~1.15 m up, barely over a 1 m block, and every
            // step behind cut the arm at its start; bot step course 2026-12-06)
            var head = tp + new Vector3(0, (Target is Player vhp ? vhp.ViewH : 1.6f) + _sneakY + stepY, 0);   // (ViewH: a creature form's or a mount's height, Shapeshift.cs)
            // the height on its own spring (block steps up and down glide; a teleport or respawn snaps)
            if (!_hySet || Mathf.Abs(head.Y - _hy) > 3f) { _hy = head.Y; _hyV = 0; _hySet = true; _hPrev = head.Y - stepY; _stepGap = 0; _stepDh = 0; _sinceStep = 9f; }
            // 2026-12-06 (the owner: "walking up hills is causing the camera to bounce"; bot hill course: the view's climb speed pulsed
            // 0.5 -> 6.7 m/s with every block, three times a second): on a run of block steps the view follows the hill's even slope, a
            // line through the middle of the steps, so a step no longer kicks it. Learned from the time between the last two steps; it
            // meets the hero's real height at every step (no lag, no drift) and lets go when the steps stop (camera.hillRamp 0 = off)
            float sm = StepSmooth(dt), goalY = head.Y, bodyY = head.Y - stepY; float jump = bodyY - _hPrev; _hPrev = bodyY; _sinceStep += dt;   // (steps read from the body: the drawn model is already eased)
            if (Mathf.Abs(jump) > .4f && Mathf.Abs(jump) < 2.5f && sm > Tune.F("camera.airSmooth", .03f))
            {
                bool same = _stepDh != 0 && Mathf.Sign(jump) == Mathf.Sign(_stepDh) && _sinceStep < Tune.F("camera.hillGap", .9f);
                _stepGap = same ? (_stepGap > 0 ? Mathf.Lerp(_stepGap, _sinceStep, .5f) : _sinceStep) : 0f; _stepDh = jump; _sinceStep = 0f;
            }
            if (_stepGap > .05f && _sinceStep < _stepGap * 1.4f && Tune.F("camera.hillRamp", 1f) > 0f)
            {
                // a line through the step corners (it ends at the hero's real height when the steps stop: no overshoot at the top), a
                // longer spring on the hill (camera.hillSmooth) to iron out what is left, and a lead of exactly the spring's lag
                // (climb rate x smoothing time; the rate comes from the step interval, so it is steady)
                float fr = _sinceStep / _stepGap, fade = Mathf.Clamp(1f - (fr - 1f) / .4f, 0f, 1f);
                sm = Mathf.Max(sm, Tune.F("camera.hillSmooth", .3f));
                goalY = bodyY - _stepDh + _stepDh * Mathf.Min(1f, fr) + _stepDh / _stepGap * sm * fade;
            }
            else if (_stepGap > 0f && _sinceStep >= _stepGap * 1.4f) _stepGap = 0f;
            _hy = Damp(_hy, goalY, ref _hyV, sm, dt); head.Y = _hy;
            // under a low eave or ceiling the head point itself can sit inside it, and every cast that starts there (the clear check
            // below, FitShoulder, the arm) passes out through it: the camera ended up in a roof (autoplay round 14 camera_in_geometry,
            // Oakhaven). Start from the chest then: the hero's body fits there.
            if (InsideSolid(head, .2f)) head = tp + new Vector3(0, 1.1f * Player.HeroScale, 0);
            float lookUp = Target is Player { Form: null, Mounted: false } ? Tune.F("camera.lookUp", .3f) : 0f;
            // the look-ahead runs into a rise ahead (the next steps of a hill): trimmed smoothly, measured half again as far ahead so it
            // starts giving way before it reaches the face, instead of the hard clip below holding the camera still for a few frames and
            // letting it surge on after each step (bot hill course 2026-12-06: the camera stopped, then jumped 0.5 m, at every step)
            var lift0 = head + Vector3.Up * (lookUp + _autoLift); var off = _lead + _frame; float keep = 1f;
            if (off.LengthSquared() > .01f && GetWorld3D()?.DirectSpaceState is { } lsp)
            {
                var lr = lsp.CastMotion(ShapeQ(Sphere(.32f), lift0, off * 1.5f));
                keep = Mathf.Clamp((lr.Length > 0 ? lr[0] : 1f) * 1.5f - .15f, 0f, 1f);
            }
            float kt = keep < _leadKeep ? .06f : .35f; _leadKeep = Mathf.Lerp(_leadKeep, keep, 1f - Mathf.Exp(-(float)delta / kt));
            var goal = lift0 + off * _leadKeep;   // (AutoRaise: lifted over a low step that cut the arm)
            GlobalPosition = GlobalPosition.Lerp(goal, 1f - Mathf.Exp(-14f * (float)delta));
            // the look point is pulled off the hero (look-ahead, lock framing toward the foe, the lag): never past a wall from the hero's
            // head, or the whole arm starts on the far side of it and the camera looks at the wall (autoplay camera_view_blocked, 2026-12-06)
            GlobalPosition = Clear(head, GlobalPosition, .32f);   // (.32: the arm's own sphere, .28, must fit at its start: a low ceiling over the raised look point)
        }
        lockTurn:
        // lock-on: swing the camera so the target stays in view (mouse still controls pitch)
        if (Targeting.Current is Enemy t && IsInstanceValid(t) && Target != null)
        {
            var d = t.GlobalPosition - Target.GlobalPosition; d.Y = 0;
            _switchT = Mathf.Max(0, _switchT - (float)delta);
            float turn = _switchT > 0 ? Mathf.Min(Feel.LockTurn, 7f) : Feel.LockTurn;   // short ease after a target switch
            if (d.LengthSquared() > .5f) Rotation = new Vector3(0, Mathf.LerpAngle(Rotation.Y, Util.YawTo(d.X, d.Z), 1f - Mathf.Exp(-turn * (float)delta)), 0);
        }
        float pulse = 0f; if (_fovT > 0) { _fovT = Mathf.Max(0, _fovT - (float)delta); float u = _fovT / Mathf.Max(.01f, Feel.FovPulseTime); pulse = Feel.FovPulse * Mathf.Sin(u * Mathf.Pi); }
        _spr = Mathf.MoveToward(_spr, Sprinting ? 1f : 0f, (float)delta / .35f); float sE = _spr * _spr * (3f - 2f * _spr);
        bool fp = FirstPerson;
        if (fp != _fpWas)
        {
            // first person: the hero (HeadLayer) is not drawn, the view model (FpLayer: the arms) is; third person the other way round.
            // Near 0.04 m: the hands and the held item at the bottom of the view never clip, and depth stays fine far out
            _fpWas = fp; _jammed = false; _cam.CullMask = fp ? AllLayers & ~HeadLayer : AllLayers & ~FpLayer; _cam.Near = fp ? .04f : .05f;
            _frame = Vector3.Zero; _frameDist = _framePitch = 0f; _lead = Vector3.Zero; _fpRel = Vector3.Zero;
            if (!fp) { _camLen = -1f; _pitch = Mathf.Clamp(_pitch, MinPitch, MaxPitch); _pivot.Rotation = new Vector3(_pitch, 0, 0); }
        }
        _cam.Fov = (fp ? Game.Set.Fov + 5f : Game.Set.Fov) - pulse + (fp ? 3f : 6f) * sE;
        _kick *= Mathf.Exp(-16f * (float)delta); _bob *= Mathf.Exp(-9f * (float)delta);
        _arm.SpringLength = Mathf.Lerp(_arm.SpringLength, Mathf.Max(1.6f, Distance * Tune.F("scale.camDist", .9f) + (Target is Player vdp ? vdp.ViewExtra : 0f)) + .4f * sE + _frameDist,1f - Mathf.Exp(-(10f - 4f * sE) * (float)delta));
        _shake = Mathf.Max(0, _shake - (float)delta * 1.2f);
        if (fp)
        {
            // first person: no arm, no shoulder offset; shake and swing kicks stay (smaller)
            _arm.SpringLength = 0f; _camLen = 0f; _cam.Position = Vector3.Zero; _arm.Position = Vector3.Zero;
            _cam.HOffset = (float)GD.RandRange(-1.0, 1.0) * _shake * 0.12f + _kick.X * .4f;
            _cam.VOffset = (float)GD.RandRange(-1.0, 1.0) * _shake * 0.12f + _kick.Y * .4f + _bob * .5f;
            _camPos = _cam.Position; _camSet = true;
            return;
        }
        // over the right shoulder, so the aim point at screen centre is not hidden behind the hero (data/feel.json camera.shoulder)
        // collision smoothing: pull in instantly, ease back out over ~0.35 s (camera local Z, applied after the arm's own placement)
        // locked on: swing well out to the side so the hero sits off-centre and the target stays clear beside them (camera.lockSide)
        float shoulderX = .35f * (1f - sE) * (1f - _lockB) + Tune.F("camera.lockSide", 1.1f) * _lockB;
        // the shoulder offset moves the arm's start (checked against walls), so the arm's own sphere cast covers the real camera spot;
        // only the small shake / kick / bob stay as view offsets. Set BEFORE the arm is measured (bot step course 2026-12-06: measured
        // first, the arm started from last frame's shoulder, inside the wall of a one-block gap, and the camera fell into the hero's head)
        var sh = FitShoulder(new Vector3(Feel.Shoulder + shoulderX, Feel.ShoulderUp, 0f));
        // in quickly (camera.shoulderInTime), out smoothly; at once when the eased start would touch something (the shoulder probe brushing a
        // block top flicked the view sideways ~1 m in one frame, then back)
        if (sh.LengthSquared() < _arm.Position.LengthSquared())
        {
            var eased = _arm.Position.Lerp(sh, 1f - Mathf.Exp(-(float)delta / Mathf.Max(.01f, Tune.F("camera.shoulderInTime", .06f))));
            _arm.Position = InsideSolid(_pivot.GlobalTransform * eased, .3f) ? sh : eased;
        }
        else _arm.Position = _arm.Position.Lerp(sh, 1f - Mathf.Exp(-20f * (float)delta));
        float hit = _arm.GetHitLength(), armHit = hit, fresh = -1f, len0 = _camLen;
        // 2026-12-06 (the owner: "camera still giving xray vision through the ground"): the arm's own hit is from the last physics step,
        // made with last step's aim and start; a quick turn or pitch toward the ground in between left the camera at the old length in the
        // new direction, inside the ground, for a frame or more. The same sphere cast again now, from this frame's start with this frame's
        // aim, is the hit (the stale one also pulled the camera in for nothing: 'arm 0.15, fresh 4.50')
        if (GetWorld3D()?.DirectSpaceState is { } hsp && _arm.SpringLength > .05f)
        {
            var ag = _arm.GlobalTransform; var r = hsp.CastMotion(ShapeQ(Sphere(.25f), ag.Origin, ag.Basis.Z.Normalized() * _arm.SpringLength));   // (.25: just under FitShoulder's .3, so a start fitted there never reads as touching)
            float safe = r.Length > 0 ? r[0] : 1f;
            // the start brushes a wall (a one-block gap, an inside corner): the fat sphere cannot move at all, so a thin one (still wider
            // than the near plane) measures the arm instead of the camera falling into the hero's head (bot step course)
            if (safe * _arm.SpringLength < 1.2f) { var r2 = hsp.CastMotion(ShapeQ(Sphere(.12f), ag.Origin, ag.Basis.Z.Normalized() * _arm.SpringLength)); float s2 = r2.Length > 0 ? r2[0] : 1f; if ((s2 - safe) * _arm.SpringLength > .5f) safe = s2; }   // (also a doorway's edge: the thin arm slips past where the fat one stopped)
            fresh = safe * _arm.SpringLength; hit = fresh;
        }
        AutoRaise(hit, (float)delta);
        _sightHold = Mathf.Max(0f, _sightHold - (float)delta); _pullT = Mathf.Max(0f, _pullT - (float)delta);
        // just after a block step the arm brushes the block stepped onto (or off): ease in quickly instead of snapping in and out
        if (_camLen < 0f) _camLen = hit;
        else if (hit < _camLen)
        {
            // pulled in: a very quick ease (camera.pullInTime) instead of a one-frame jump, but only while the eased spot is in open air
            // (its near plane outside every block and wall: never x-ray); else at once. Walking under an overhang or into a one-block gap
            // dropped the camera 4 m into the hero's head in one frame (bot step course 2026-12-06). (This replaces the step-only ease,
            // which did not check the spot.)
            float tIn = Tune.F("camera.pullInTime", .07f);
            float eased = Mathf.Lerp(_camLen, hit, 1f - Mathf.Exp(-(float)delta / Mathf.Max(.01f, tIn)));
            var ag2 = _arm.GlobalTransform; var ep = ag2.Origin + ag2.Basis.Z.Normalized() * eased;
            if (tIn > .005f && !InsideSolid(ep, .12f)) { _camLen = eased; _pullT = .2f; } else _camLen = hit;
        }
        else if (_sightHold <= 0f) _camLen = Mathf.Lerp(_camLen, hit, 1f - Mathf.Exp(-(float)delta / .35f));   // (held in a moment after KeepHeroInSight pulled it in: no in-out flutter)
        _cam.Position = new Vector3(_cam.Position.X, _cam.Position.Y, _camLen);
        float sight0 = _sightHold; KeepHeroInSight();
        // the reason for a sudden pull-in (autoplay step course reads it; cheap: only when the arm came in over 0.8 m this frame)
        if (len0 - _camLen > .8f && len0 > 0f) SnapWhy = $"in {len0:0.00}->{_camLen:0.00}: arm {armHit:0.00}, fresh {fresh:0.00}, sight {(_sightHold > sight0 ? "pulled" : "-")}, shoulder {_arm.Position.X:0.00}, lift {_autoLift:0.00}, dip {_autoPitch:0.00}, hits [{HitNames()}]";
        // a wall or trunk pushed the camera into the hero's head (autoplay 2026-12-06: a hat filled a third of the screen): stop drawing the
        // hero then, as first person does (the shadow stays); hysteresis so it does not flicker at the edge
        if (_camLen < .55f && !_jammed) { _jammed = true; _cam.CullMask = AllLayers & ~HeadLayer & ~FpLayer; }   // (.75 hid the hero beside a house wall too eagerly)
        else if (_camLen > .85f && _jammed) { _jammed = false; _cam.CullMask = AllLayers & ~FpLayer; }
        _camPos = _cam.Position; _camSet = true;
        _cam.HOffset = (float)GD.RandRange(-1.0, 1.0) * _shake * 0.3f + _kick.X;
        _cam.VOffset = (float)GD.RandRange(-1.0, 1.0) * _shake * 0.3f + _kick.Y + _bob;
    }
}
