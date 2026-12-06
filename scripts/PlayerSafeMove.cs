using Godot;

namespace TwinRealms;

// Keeps the hero out of walls. Block walls are one-sided face meshes (BlockWorld), so a body placed directly inside one
// (blinks, shadow steps, rushes, being thrown) is not pushed back out and falls through the world. Every move that
// places the hero goes through SafeSpot, and Unstick frees a hero that still ends up inside solid ground.
public partial class Player
{
    static readonly CapsuleShape3D _safeCap = new() { Radius = .38f, Height = 1.7f };   // a hair smaller than the body (0.4 x 1.8)
    const float SafeLift = .95f;   // capsule centre above the feet: its bottom clears the floor by 0.1 m
    float _unstickT, _stuckT;

    PhysicsShapeQueryParameters3D SafeQuery(Vector3 feet, Vector3 motion) => new()
    {
        Shape = _safeCap, Transform = new Transform3D(Basis.Identity, feet + Vector3.Up * SafeLift), Motion = motion,
        CollisionMask = 1, Exclude = new Godot.Collections.Array<Rid> { GetRid() },
    };

    /// <summary>True when the hero's body fits with its feet at <paramref name="feet"/> (no world geometry inside it).</summary>
    public bool Fits(Vector3 feet)
    {
        var space = GetWorld3D()?.DirectSpaceState; if (space == null) return true;
        foreach (var hit in space.IntersectShape(SafeQuery(feet, Vector3.Zero), 6))   // only the world counts: villagers or friends on layer 1 never make us "stuck"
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
        if (Mounted || Flying) { _stuckT = 0; return; }
        var p = GlobalPosition;
        if (Fits(p)) { _stuckT = 0; return; }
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
