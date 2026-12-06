using Godot;

namespace TwinRealms;

// Keeps the hero out of walls. Block walls are one-sided face meshes (BlockWorld), so a body placed directly inside one
// (blinks, shadow steps, rushes, being thrown) is not pushed back out and falls through the world. Every move that
// places the hero goes through SafeSpot, and Unstick frees a hero that still ends up inside solid ground.
public partial class Player
{
    static readonly CapsuleShape3D _safeCap = new() { Radius = .38f, Height = 1.7f };   // a hair smaller than the body (0.4 x 1.8)
    const float SafeLift = .95f;   // capsule centre above the feet: its bottom clears the floor by 0.1 m
    // the "wedged" test: the body's core, well clear of the floor and the sides. The full capsule above touches any slope steeper than
    // ~38 degrees (walkable up to 50) and a block edge under a perched hero, and lifting the hero out of those every 0.4 s (velocity zeroed)
    // stopped him dead on slopes and steps (autoplay hero_stuck_path, 2026-12-06). Only a body truly inside a wall overlaps the core.
    static readonly CapsuleShape3D _coreCap = new() { Radius = .26f, Height = 1.1f };
    const float CoreLift = 1.05f;   // core centre above the feet: bottom 0.5 m up, top 1.6 m
    float _unstickT, _stuckT, _jumpBuf, _perchT;
    Vector3 _perchAt;

    /// <summary>The jump may start: on the floor, just off it (coyote time: game.move.coyote), or perched on an edge.</summary>
    bool JumpGround()
    {
        if (IsOnFloor()) return true;
        if (Swimming || Flying || _onLadder || InBoat != null) return false;
        return (_airT < Tune.F("move.coyote", .12f) && Velocity.Y <= .5f) || _perchT >= .1f;
    }
    /// <summary>After the move: counts down the jump buffer; "perched" = not on the floor yet not falling (the capsule's round bottom
    /// resting on a block corner or a prop's edge, where the floor test fails and the hero neither falls nor walks off).</summary>
    void PerchTick(float dt, float y0)
    {
        _jumpBuf = Mathf.Max(0, _jumpBuf - dt);
        // held up off the floor by something: not falling this frame, or (round 3) bobbing in place on a rim or a trunk collider's edge, where
        // the depenetration moved the hero a centimetre a frame and the one-frame test never held; so also: hardly moved since the perch began
        bool held = !IsOnFloor() && !Swimming && !Flying && !_onLadder && !Mounted && Velocity.Y <= .1f && (IsOnWall() || GetSlideCollisionCount() > 0);
        bool still = Mathf.Abs(GlobalPosition.Y - y0) < .004f || _perchT > 0 && GlobalPosition.DistanceTo(_perchAt) < .12f;
        if (held && still) { if (_perchT == 0) _perchAt = GlobalPosition; _perchT += dt; } else _perchT = 0f;
        // perched a while with nothing pushing: slide off the edge (a nudge out along the contact, away from what holds us)
        if (_perchT > .35f && GetSlideCollisionCount() > 0)
        {
            var n = GetSlideCollision(0).GetNormal(); n.Y = 0;
            if (n.LengthSquared() > .01f) { var to = GlobalPosition + n.Normalized() * .06f; if (Fits(to)) GlobalPosition = to; }
        }
        // still held after 0.7 s (wedged on a counter under an awning, between posts and a ledge, on a prop's rim: the nudge has no way
        // out): set down on the nearest free spot beside it, level or a block lower first (autoplay round 2: a market stall counter, 2026-12-06)
        if (_perchT > .7f)
        {
            var p = GlobalPosition; bool free = Fits(p);
            for (float rr = .6f; rr <= 2.4f; rr += .6f)
                for (int i = 0; i < 12; i++)
                {
                    float a = i * Mathf.Tau / 12f; var o = new Vector3(Mathf.Cos(a) * rr, 0, Mathf.Sin(a) * rr);
                    foreach (float dy in new[] { 0f, -1f, 1f })
                    {
                        var q = p + o + Vector3.Up * dy;
                        if (!Fits(q) || free && SafeSpot(p, q).DistanceSquaredTo(q) > .01f) continue;   // (from a clear spot: only somewhere reachable in a straight line)
                        GlobalPosition = q; Velocity = Vector3.Zero; _perchT = 0; ResetPhysicsInterpolation(); return;
                    }
                }
            _perchT = 0;   // nowhere free: try again in a moment
        }
    }

    /// <summary>Usable as the "playing" test: the mouse captured, or the autoplay / AnimeTool bot pressing keys by code (BotKeys).</summary>
    public static bool InPlay => Input.MouseMode == Input.MouseModeEnum.Captured || BotKeys;

    PhysicsShapeQueryParameters3D SafeQuery(Vector3 feet, Vector3 motion, bool core = false) => new()
    {
        Shape = core ? _coreCap : _safeCap, Transform = new Transform3D(Basis.Identity, feet + Vector3.Up * (core ? CoreLift : SafeLift)), Motion = motion,
        CollisionMask = 1, Exclude = new Godot.Collections.Array<Rid> { GetRid() },
    };

    /// <summary>True when the hero's body fits with its feet at <paramref name="feet"/> (no world geometry inside it).</summary>
    public bool Fits(Vector3 feet) => Free(feet, false);
    bool Free(Vector3 feet, bool core)
    {
        var space = GetWorld3D()?.DirectSpaceState; if (space == null) return true;
        foreach (var hit in space.IntersectShape(SafeQuery(feet, Vector3.Zero, core), 6))   // only the world counts: villagers or friends on layer 1 never make us "stuck"
            if (hit["collider"].AsGodotObject() is StaticBody3D) return false;
        return true;
    }

    /// <summary>The farthest point on the way from <paramref name="from"/> to <paramref name="to"/> the hero can reach
    /// without passing through a wall (both are feet positions).</summary>
    public Vector3 SafeSpot(Vector3 from, Vector3 to)
    {
        var space = GetWorld3D()?.DirectSpaceState; if (space == null) return to;
        var motion = to - from; if (motion.LengthSquared() < 1e-6f) return Fits(to) ? to : from;
        if (!Fits(from)) return Fits(to) ? to : from;   // already wedged: the cast can't start, so take the target if it is free
        var r = space.CastMotion(SafeQuery(from, motion));
        float safe = r.Length > 0 ? r[0] : 1f;
        if (safe >= 1f) return to;
        float len = motion.Length(); float back = Mathf.Min(safe, .05f / len);   // stop 5 cm short of the wall
        return from + motion * Mathf.Max(0f, safe - back);
    }

    /// <summary>Every 0.2 s: if the hero's body is inside solid geometry (a wall, the ground), lift it out to the nearest free spot.</summary>
    void UnstickTick(float dt)
    {
        _unstickT -= dt; if (_unstickT > 0) return; _unstickT = .2f;
        if (Mounted || Flying || InBoat != null) { _stuckT = 0; return; }
        var p = GlobalPosition;
        if (Free(p, true)) { _stuckT = 0; return; }   // the core is clear: touching a slope, a step edge or a wall is not stuck
        _stuckT += .2f; if (_stuckT < .2f) return;   // touching for one check is normal (sliding along a wall); twice in a row is stuck
        // straight up first (fell into the ground), then rings outward at the same height and a step up
        for (float up = .25f; up <= 6f; up += .25f) if (Fits(p + Vector3.Up * up)) { Place(p + Vector3.Up * up); return; }
        for (float rr = .5f; rr <= 4f; rr += .5f)
            for (int i = 0; i < 12; i++)
            {
                float a = i * Mathf.Tau / 12f; var o = new Vector3(Mathf.Cos(a) * rr, 0, Mathf.Sin(a) * rr);
                if (Fits(p + o)) { Place(p + o); return; }
                if (Fits(p + o + Vector3.Up)) { Place(p + o + Vector3.Up); return; }
            }
        void Place(Vector3 q) { GlobalPosition = q; Velocity = Vector3.Zero; _stuckT = 0; ResetPhysicsInterpolation(); }
    }
}
