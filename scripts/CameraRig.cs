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
    float _hy, _hyV, _fpY, _fpYV, _stepHold; bool _hySet, _fpYSet;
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
    float _sightHold;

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
            _pivot.Rotation = new Vector3(Mathf.Clamp(_pitch + _framePitch, MinPitch, MaxPitch), 0, 0);
            _sneakY = Mathf.Lerp(_sneakY, Target is Player { Sneaking: true } ? -.28f * Player.HeroScale : 0f, 1f - Mathf.Exp(-6f * (float)delta));   // A-10: the view sinks with the crouch
            float stepY = Target is Player stepP ? -stepP.StepLift : 0f;   // a block step: the view rises with the eased model, not with the body's jump up
            var head = tp + new Vector3(0, (Target is Player vhp ? vhp.ViewH : 1.6f) + _sneakY + stepY, 0);   // (ViewH: a creature form's or a mount's height, Shapeshift.cs)
            // the height on its own spring (block steps up and down glide; a teleport or respawn snaps)
            if (!_hySet || Mathf.Abs(head.Y - _hy) > 3f) { _hy = head.Y; _hyV = 0; _hySet = true; }
            _hy = Damp(_hy, head.Y, ref _hyV, StepSmooth(dt), dt); head.Y = _hy;
            // under a low eave or ceiling the head point itself can sit inside it, and every cast that starts there (the clear check
            // below, FitShoulder, the arm) passes out through it: the camera ended up in a roof (autoplay round 14 camera_in_geometry,
            // Oakhaven). Start from the chest then: the hero's body fits there.
            if (InsideSolid(head, .2f)) head = tp + new Vector3(0, 1.1f * Player.HeroScale, 0);
            var goal = head + _lead + _frame;
            GlobalPosition = GlobalPosition.Lerp(goal, 1f - Mathf.Exp(-14f * (float)delta));
            // the look point is pulled off the hero (look-ahead, lock framing toward the foe, the lag): never past a wall from the hero's
            // head, or the whole arm starts on the far side of it and the camera looks at the wall (autoplay camera_view_blocked, 2026-12-06)
            GlobalPosition = Clear(head, GlobalPosition, .25f);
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
        float hit = _arm.GetHitLength();
        _sightHold = Mathf.Max(0f, _sightHold - (float)delta);
        // just after a block step the arm brushes the block stepped onto (or off): ease in quickly instead of snapping in and out
        if (_camLen < 0f) _camLen = hit;
        else if (hit < _camLen) _camLen = _stepHold > 0 && _camLen - hit < Tune.F("camera.stepInMax", 1.5f) ? Mathf.Lerp(_camLen, hit, 1f - Mathf.Exp(-(float)delta / Mathf.Max(.01f, Tune.F("camera.stepInTime", .1f)))) : hit;
        else if (_sightHold <= 0f) _camLen = Mathf.Lerp(_camLen, hit, 1f - Mathf.Exp(-(float)delta / .35f));   // (held in a moment after KeepHeroInSight pulled it in: no in-out flutter)
        _cam.Position = new Vector3(_cam.Position.X, _cam.Position.Y, _camLen);
        // locked on: swing well out to the side so the hero sits off-centre and the target stays clear beside them (camera.lockSide)
        float shoulderX = .35f * (1f - sE) * (1f - _lockB) + Tune.F("camera.lockSide", 1.1f) * _lockB;
        // the shoulder offset moves the arm's start (checked against walls), so the arm's own sphere cast covers the real camera spot;
        // only the small shake / kick / bob stay as view offsets
        var sh = FitShoulder(new Vector3(Feel.Shoulder + shoulderX, Feel.ShoulderUp, 0f));
        _arm.Position = sh.LengthSquared() < _arm.Position.LengthSquared() ? sh : _arm.Position.Lerp(sh, 1f - Mathf.Exp(-20f * (float)delta));   // in at once, out smoothly
        KeepHeroInSight();
        // a wall or trunk pushed the camera into the hero's head (autoplay 2026-12-06: a hat filled a third of the screen): stop drawing the
        // hero then, as first person does (the shadow stays); hysteresis so it does not flicker at the edge
        if (_camLen < .55f && !_jammed) { _jammed = true; _cam.CullMask = AllLayers & ~HeadLayer & ~FpLayer; }   // (.75 hid the hero beside a house wall too eagerly)
        else if (_camLen > .85f && _jammed) { _jammed = false; _cam.CullMask = AllLayers & ~FpLayer; }
        _camPos = _cam.Position; _camSet = true;
        _cam.HOffset = (float)GD.RandRange(-1.0, 1.0) * _shake * 0.3f + _kick.X;
        _cam.VOffset = (float)GD.RandRange(-1.0, 1.0) * _shake * 0.3f + _kick.Y + _bob;
    }
}
