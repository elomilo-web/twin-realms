using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace TwinRealms;

/// <summary>
/// AutoPlay's legs and eyes: steering to a goal with the move keys (camera turned toward it, sprint when far), stuck handling (jump, strafe
/// and jump, back off and turn; after that a detour or a short-cut teleport, which is logged), walking up to things and using them with
/// Interact, and finding targets (monsters, loot, chests, NPCs, doors, trees...).
/// </summary>
public partial class AutoPlay
{
    public static float Flat(Vector3 v) => new Vector2(v.X, v.Z).Length();
    /// <summary>The distance that counts for arriving: flat, or the full 3D distance when the goal is more than 2 m above or below (a gate
    /// on a sky island straight above the hero is not "reached" by standing under it).</summary>
    public static float Dist(Vector3 v) => Mathf.Abs(v.Y) > 2f ? v.Length() : Flat(v);
    /// <summary>A landing spot beside a raised goal at its own height: a sky island's top (Lands.SkyTop) when the goal is on one, else just
    /// in front of the goal and a little above it.</summary>
    static Vector3 SkyLanding(Vector3 goal, Vector3 dir)
    {
        var at = goal - dir * 4f;
        foreach (var s in Lands.Sky)
        {
            float top = Lands.SkyTop(s, at.X, at.Z);
            if (!float.IsNaN(top) && Mathf.Abs(top - goal.Y) < 12f) return new Vector3(at.X, top + 1f, at.Z);
        }
        return at + Vector3.Up * 1f;
    }
    public int Shortcuts, Unsticks;

    /// <summary>Teleports (a logged short-cut, used only for long trips a player would ride or fast-travel) and waits for the ground.</summary>
    public async Task Hop(Vector3 at, string why)
    {
        Shortcuts++; Timeline($"short-cut teleport to ({at.X:0},{at.Y:0},{at.Z:0}): {why}");
        ReleaseAll(); P.Teleport(at, P.Rotation.Y); await Wait(.4f); await GroundReady(at);
        await Landed("hop");
    }
    /// <summary>After any teleport, fast travel or portal: waits until the loading screen has lifted and the hero stands on the floor (5 s
    /// at most past the screen) before the next action, and logs the wait.</summary>
    public async Task Landed(string what)
    {
        double t0 = Now;
        await Until(() => !LoadScreen.Busy, 30f);
        double t1 = Now;
        bool floor = await Until(() => HasHero && (P.IsOnFloor() || P.Swimming), 5f, .05f);
        Timeline($"{what}: settled after {Now - t0:0.0} s (loading screen {t1 - t0:0.0} s, {(floor ? "on the floor" : "not on the floor after 5 s")})");
    }
    public async Task GroundReady(Vector3 at, float timeout = 15f)
    {
        float t = 0; ulong t0 = Time.GetTicksMsec();
        while (t < timeout && BlockWorld.I != null && !Dungeon.Active && !BlockWorld.I.ReadyAround(at, 2)) { await Wait(.1f); t += .1f; }
        while (t < timeout + 10 && LoadScreen.Busy) { await Wait(.1f); t += .1f; }
        if (t >= timeout) Issue("medium", "slow_streaming", $"the ground around ({at.X:0},{at.Z:0}) took over {timeout:0} s to stream in");
        NoteLoad((Time.GetTicksMsec() - t0) / 1000f);
    }

    /// <summary>
    /// Walks (runs, sprints when far) to a goal with the move keys. Every second it checks progress; stuck, it tries a jump, a strafe with a
    /// jump each way, backing off and turning; six failed tries in a row: a short-cut teleport (if allowed) or giving up. Returns arrived.
    /// </summary>
    public async Task<bool> MoveTo(Func<Vector3> goalF, float arrive = 1.6f, float timeout = 30f, bool sprint = true, bool shortcut = true, string label = "", bool report = true)
    {
        if (!HasHero || P.Dead) return false;
        if (Targeting.Current != null) await TapA(Inputs.Unlock);
        var goal = goalF();
        if (shortcut && Flat(goal - P.GlobalPosition) > 140f && !Dungeon.Active)
        {   // a long trip: the bot does not spend minutes walking across the map (a player would ride or fast-travel); it lands 25 m short.
            // A goal high above the ground below it (a sky island) gets a landing next to it at its own height, not on the ground underneath.
            var dir = (goal - P.GlobalPosition) with { Y = 0 }; dir = dir.Normalized();
            var at = goal - dir * 25f;
            if (goal.Y > World.OnGround(goal.X, goal.Z, 0f).Y + 6f) await Hop(SkyLanding(goal, dir), "long trip up to " + (label == "" ? "a goal" : label));
            else await Hop(World.OnGround(at.X, at.Z, .6f), "long trip to " + (label == "" ? "a goal" : label));
        }
        float t = 0, chk = 0; var last = P.GlobalPosition; int fails = 0; bool told = false; float strafe = 0; string strafeKey = ""; float steerT = 0; int steerSide = 1;
        try
        {
            while (t < timeout)
            {
                if (!HasHero || P.Dead) return false;
                goal = goalF(); var to = goal - P.GlobalPosition; float d = Dist(to);   // (3D when the goal is over 2 m above or below)
                if (d < arrive) return true;
                if (Ui.AnyOpen && Ui.InGame) { Ui.I!.Close(); }
                // steer: in a dungeon along the game's own way through its cells (round walls, up stairs); a wall too tall to jump right
                // ahead (a pillar) is walked round on the side that is open, like a player would, instead of pushing into it
                var steer = Dungeon.Active && d > 4f ? Dungeon.WayTo(P.GlobalPosition, goal) : goal;
                if (P.IsOnFloor() && TallAhead() && SideOpen() is { } side) { steerSide = side; steerT = .9f; }
                if (steerT > 0) { steerT -= .1f; var rgt = new Vector3(Mathf.Cos(Yaw), 0, -Mathf.Sin(Yaw)); steer = P.GlobalPosition + ((steer - P.GlobalPosition) with { Y = 0 }).Normalized() * 1.5f + rgt * steerSide * 2.5f; }
                TurnToward(steer, 0.35f);
                Hold(Inputs.Forward, true);
                Hold(Inputs.Sprint, sprint && d > 10f && P.St > Game.D.MaxSt() * .25f);
                if (strafe > 0) { strafe -= .1f; Hold(strafeKey, strafe > 0); }
                // a step or a ledge right ahead at knee height: jump it like a player would
                if (P.IsOnFloor() && BlockedAhead()) await TapA(Inputs.Jump);
                await Wait(.1f); t += .1f; chk += .1f;
                if (chk >= 1f)
                {
                    float moved = Flat(P.GlobalPosition - last); last = P.GlobalPosition; chk = 0;
                    if (moved < .45f && !P.Busy && !LoadScreen.Busy)
                    {
                        fails++; Unsticks++;
                        switch (fails % 4)
                        {
                            case 1: await TapA(Inputs.Jump); break;
                            case 2: strafeKey = Inputs.Left; strafe = .7f; await TapA(Inputs.Jump); break;
                            case 3: strafeKey = Inputs.Right; strafe = 1.2f; await TapA(Inputs.Jump); break;
                            default: Hold(Inputs.Forward, false); Hold(Inputs.Back, true); await Wait(.6f); Hold(Inputs.Back, false); MouseLook((Rng.Next(2) == 0 ? -1 : 1) * 700f, 0); await Wait(.4f); break;
                        }
                        if (fails >= 3 && !told) { told = true; Issue("medium", "hero_stuck_path", $"walking to {(label == "" ? "a goal" : label)} the hero made no headway for {fails} s (wall, slope or block in the way) at {Fmt(P.GlobalPosition)}", shotOk: true); }
                        if (fails >= 6)
                        {
                            if (!shortcut || Dungeon.Active && d < 6f) return false;
                            var dir = to with { Y = 0 }; dir = dir.LengthSquared() > .01f ? dir.Normalized() : Vector3.Forward;
                            var at = Dungeon.Active ? goal + Vector3.Up * .5f - dir * 1.5f : World.OnGround(goal.X - dir.X * 3f, goal.Z - dir.Z * 3f, .6f);
                            await Hop(at, "stuck on the way to " + (label == "" ? "a goal" : label)); fails = 0; last = P.GlobalPosition;
                        }
                    }
                    else if (moved > 1f) fails = 0;
                }
            }
            if (report) Issue("low", "goal_timeout", $"did not reach {(label == "" ? "a goal" : label)} within {timeout:0} s ({Flat(goal - P.GlobalPosition):0} m left)");
            return false;
        }
        finally { Hold(Inputs.Forward, false); Hold(Inputs.Sprint, false); Hold(Inputs.Left, false); Hold(Inputs.Right, false); }
    }
    public Task<bool> MoveTo(Vector3 goal, float arrive = 1.6f, float timeout = 30f, bool sprint = true, bool shortcut = true, string label = "", bool report = true) => MoveTo(() => goal, arrive, timeout, sprint, shortcut, label, report);

    /// <summary>A wall too tall to jump within a metre ahead: solid at knee and at head height (a pillar, a wall).</summary>
    bool TallAhead()
    {
        var space = P.GetWorld3D().DirectSpaceState; float yaw = Yaw; var fwd = new Vector3(-Mathf.Sin(yaw), 0, -Mathf.Cos(yaw));
        var ex = new Godot.Collections.Array<Rid> { P.GetRid() };
        foreach (float h in new[] { .45f, 1.9f })
            if (space.IntersectRay(PhysicsRayQueryParameters3D.Create(P.GlobalPosition + Vector3.Up * h, P.GlobalPosition + Vector3.Up * h + fwd * 1.0f, 1, ex)).Count == 0) return false;
        return true;
    }
    /// <summary>Which way round a tall obstacle is open: +1 right, -1 left (probes 2.5 m at 45 and 80 degrees each side at chest height), or null.</summary>
    int? SideOpen()
    {
        var space = P.GetWorld3D().DirectSpaceState; float yaw = Yaw; var ex = new Godot.Collections.Array<Rid> { P.GetRid() };
        var from = P.GlobalPosition + Vector3.Up * 1f;
        bool Open(float a) { float y = yaw + a; var dir = new Vector3(-Mathf.Sin(y), 0, -Mathf.Cos(y)); return space.IntersectRay(PhysicsRayQueryParameters3D.Create(from, from + dir * 2.5f, 1, ex)).Count == 0; }
        int first = Rng.Next(2) == 0 ? 1 : -1;
        foreach (float a in new[] { .8f, 1.4f }) foreach (int s in new[] { first, -first }) if (Open(-s * a)) return s;   // (yaw grows to the left: right is -a)
        return null;
    }

    /// <summary>Something solid at knee height within a metre ahead (along the camera's forward) but free at head height: a step to jump.</summary>
    bool BlockedAhead()
    {
        var space = P.GetWorld3D().DirectSpaceState; float yaw = Yaw; var fwd = new Vector3(-Mathf.Sin(yaw), 0, -Mathf.Cos(yaw));
        var ex = new Godot.Collections.Array<Rid> { P.GetRid() };
        var knee = PhysicsRayQueryParameters3D.Create(P.GlobalPosition + Vector3.Up * .45f, P.GlobalPosition + Vector3.Up * .45f + fwd * 1.0f, 1, ex);
        if (space.IntersectRay(knee).Count == 0) return false;
        var head = PhysicsRayQueryParameters3D.Create(P.GlobalPosition + Vector3.Up * 1.9f, P.GlobalPosition + Vector3.Up * 1.9f + fwd * 1.2f, 1, ex);
        return space.IntersectRay(head).Count == 0;
    }

    /// <summary>
    /// Walks up to a usable thing, turns to it and presses Interact. Checks the game's own focus picked it (InteractFocus); if not, steps
    /// closer and tries again, then notes the miss and uses it directly. done: the effect to wait for (true = used).
    /// </summary>
    public async Task<bool> UseThing(Node3D thing, string label, Func<bool>? done = null, float arrive = 1.9f, float timeout = 40f)
    {
        if (!IsInstanceValid(thing)) return false;
        bool got = await MoveTo(() => IsInstanceValid(thing) ? thing.GlobalPosition : P.GlobalPosition, arrive, timeout, label: label);
        if (!IsInstanceValid(thing)) return false;
        if (!got && Flat(thing.GlobalPosition - P.GlobalPosition) > 4f) { await Hop(ClearSpot(thing.GlobalPosition, 2f), "could not walk to " + label); }
        for (int k = 0; k < 4; k++)
        {
            if (!IsInstanceValid(thing)) return false;
            // the reticle's ray onto the thing's own middle (its mesh bounds), a few passes as the camera settles: aiming over a low node
            // let the ray land on a berry bush behind it (round 2, shot 0123)
            var aim = AimPoint(thing);
            for (int i = 0; i < 8; i++) { TurnToward(aim, .5f); await Wait(.03f); }
            for (int i = 0; i < 3; i++) { LookAtPoint(aim); await Wait(.08f); }
            var foc = InteractFocus.Current;
            bool mine = foc != null && (foc == thing || thing.IsAncestorOf(foc) || foc.IsAncestorOf(thing));
            if (mine)
            {
                await TapA(Inputs.Use);
                bool ok = done == null || await Until(done, 3f);
                SetPitch(-.25f);
                if (!ok) Issue("medium", "interact_no_effect", $"Interact on {label} ({(thing as IInteractable)?.Prompt}) did nothing visible within 3 s", shotOk: true);
                return ok;
            }
            // not picked: a step closer (or around it) and try again
            await StepToward(thing.GlobalPosition, k % 2 == 0 ? .5f : .3f, k >= 2);
        }
        SetPitch(-.25f);
        Issue("medium", "interact_focus_miss", $"standing at {label} ({Flat(thing.GlobalPosition - P.GlobalPosition):0.0} m), facing it, Interact never picked it (focus: {(InteractFocus.Current?.Name ?? "nothing")}); used it directly", shotOk: true);
        if (thing is IInteractable it && it.CanInteract) { it.Interact(); return done == null || await Until(done, 3f); }
        return false;
    }
    /// <summary>The middle of a thing's visible meshes (world space), else its origin plus 0.4 m.</summary>
    static Vector3 AimPoint(Node3D thing)
    {
        Aabb? box = null;
        void Walk(Node n, int depth)
        {
            if (depth > 4) return;
            foreach (var c in n.GetChildren())
            {
                if (c is VisualInstance3D vi && vi.IsVisibleInTree()) { var b = vi.GlobalTransform * vi.GetAabb(); box = box is { } bb ? bb.Merge(b) : b; }
                Walk(c, depth + 1);
            }
        }
        if (thing is VisualInstance3D self) box = self.GlobalTransform * self.GetAabb();
        Walk(thing, 0);
        if (box is { } bx && bx.Size.Length() is > .05f and < 12f) return bx.GetCenter();
        return thing.GlobalPosition + Vector3.Up * .4f;
    }
    async Task StepToward(Vector3 at, float secs, bool side)
    {
        TurnToward(at, 3f); Hold(side ? (Rng.Next(2) == 0 ? Inputs.Left : Inputs.Right) : Inputs.Forward, true); await Wait(secs);
        Hold(Inputs.Forward, false); Hold(Inputs.Left, false); Hold(Inputs.Right, false); await Wait(.1f);
    }

    /// <summary>A point near 'at' with free space and a line of sight to it (for short-cuts in dungeons and towns).</summary>
    public Vector3 ClearSpot(Vector3 at, float dist)
    {
        var space = P.GetWorld3D().DirectSpaceState; var up = Vector3.Up;
        foreach (float r in new[] { dist, dist * 1.8f, dist * .6f })
            foreach (var dir in new[] { Vector3.Back, Vector3.Forward, Vector3.Right, Vector3.Left })
            {
                var spot = at + dir * r;
                var q = PhysicsRayQueryParameters3D.Create(at + up, spot + up, 1, new Godot.Collections.Array<Rid> { P.GetRid() });
                if (space.IntersectRay(q).Count == 0) return Dungeon.Active ? spot + up * .5f : World.OnGround(spot.X, spot.Z, .6f);
            }
        return at + new Vector3(0, .6f, 1.5f);
    }

    // ---------------------------------------------------------------- finding targets
    public IEnumerable<Enemy> Foes(float within = 80f, Func<Enemy, bool>? f = null)
    {
        if (!HasHero) yield break; var me = P.GlobalPosition;
        foreach (var e in Enemy.All) if (IsInstanceValid(e) && !e.Dead && e.Active && e.Visible && !e.Def.Flee && (f == null || f(e)) && e.GlobalPosition.DistanceTo(me) < within) yield return e;
    }
    public Enemy? NearestFoe(float within = 80f, Func<Enemy, bool>? f = null) => Foes(within, f).OrderBy(e => e.GlobalPosition.DistanceSquaredTo(P.GlobalPosition)).FirstOrDefault();
    public T? NearestIn<T>(string group, Func<T, bool>? f = null, float within = 1e9f) where T : Node3D
    {
        if (!HasHero) return null; T? best = null; float bd = within * within; var me = P.GlobalPosition;
        foreach (var n in GetTree().GetNodesInGroup(group)) if (n is T x && IsInstanceValid(x) && x.IsVisibleInTree() && (f == null || f(x))) { float d = x.GlobalPosition.DistanceSquaredTo(me); if (d < bd) { bd = d; best = x; } }
        return best;
    }
    /// <summary>A monster to fight: spawned beside the hero when the land around has none (logged), so every phase has someone to hit.</summary>
    public Enemy SpawnFoe(string type, int level, float dist = 9f, bool wake = false)
    {
        float a = (float)Rng.NextDouble() * Mathf.Tau; var me = P.GlobalPosition;
        var at = Dungeon.Active ? ClearSpot(me, dist) : World.OnGround(me.X + Mathf.Cos(a) * dist, me.Z + Mathf.Sin(a) * dist, .4f);
        var e = new Enemy { Type = type, Level = Math.Max(1, level), AnyRealm = true, NoLeash = true, Ambusher = true, RespawnTime = 0, Position = at };
        Game.Root!.AddChild(e); _spawned.Add(e); Timeline($"spawned a {type} (level {level}) {dist:0} m away");
        if (wake) e.Wake();
        return e;
    }
    readonly List<Enemy> _spawned = new();
    public static string Fmt(Vector3 v) => $"({v.X:0.0}, {v.Y:0.0}, {v.Z:0.0})";

    /// <summary>The first flat, dry, open point on rings round a centre, away from places (SceneryShots.OpenSpot's rule).</summary>
    public Vector3 OpenGround(float cx, float cz, float r0 = 50f)
    {
        var space = GetViewport().World3D.DirectSpaceState; var shape = new SphereShape3D { Radius = 3f };
        foreach (float r in new[] { r0, r0 + 25, r0 + 50, r0 + 80 })
            for (int deg = Rng.Next(20); deg < 360; deg += 24)
            {
                float x = cx + r * Mathf.Cos(Mathf.DegToRad(deg)), z = cz + r * Mathf.Sin(Mathf.DegToRad(deg)), gy = World.GroundAt(x, z);
                if (gy <= Lands.WaterAt(x, z) + 1f) continue;
                if (new[] { (3f, 0f), (-3f, 0f), (0f, 3f), (0f, -3f) }.Any(o => Mathf.Abs(World.GroundAt(x + o.Item1, z + o.Item2) - gy) >= 1.2f)) continue;
                if (World.Pois.Any(p => new Vector2(p.X - x, p.Z - z).Length() <= p.R + 10f)) continue;
                var q = new PhysicsShapeQueryParameters3D { Shape = shape, Transform = new Transform3D(Basis.Identity, new Vector3(x, gy + 4f, z)), Exclude = new Godot.Collections.Array<Rid> { P.GetRid() } };
                if (space.IntersectShape(q, 1).Count == 0) return World.OnGround(x, z, .6f);
            }
        return World.OnGround(cx + r0, cz, .6f);
    }
}
