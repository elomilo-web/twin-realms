using Godot;

namespace TwinRealms;

/// <summary>
/// Partial: monsters finding their way over the 1 m block world (stuck detection, detours, walkable wander spots) and the
/// counters the bot reads (tools/run.ps1 bot mobs, BotMobs.cs).
/// </summary>
public partial class Enemy
{
    /// <summary>The way the brain wanted to walk this physics tick (m/s, before knock-back): the bot compares it with the real motion.</summary>
    public Vector3 MoveWant;
    /// <summary>Bot counters: strikes begun, strikes that hit a hero or pet, strikes passed through a dodge.</summary>
    public static int StrikesBegun, StrikesHit, StrikesDodged;

    bool _ggTold;
    /// <summary>
    /// In the air over the overworld (round 14: a Hare 35 m under the ground). A body that has sunk below where the land is with nothing
    /// solid just under it fell through ground whose collision was not built yet (a spawn before its chunk, a far tile still loading): it
    /// is held on the surface until the floor is there. One found more than 5 m under the land (knocked or pushed through) is put back.
    /// </summary>
    void GroundGuard(ref Vector3 v)
    {
        var p = GlobalPosition; float top = World.OnGround(p.X, p.Z).Y;
        if (p.Y > top - .3f || v.Y > 0) return;
        top = Mathf.Min(top, World.GroundAt(p.X, p.Z) + .6f);   // (the land's own height: never onto a sky island or a roof over it)
        if (p.Y > top - .3f) return;
        if (RayHits(p + Vector3.Up * .6f, p + Vector3.Down * 1.5f, 1)) return;   // a real floor close below (a cave, under a sky island): let it land
        if (BlockSafety.Cave(p, Mathf.Min(HeightM(), 2f))) return;   // 2026-12-06: in a cave or a mine by the block world (air round it, blocks under or over it): not buried
        if (p.Y < top - 5f && !_ggTold) { _ggTold = true; GD.Print($"[ENEMY] {Def.N} (level {Level}) was {top - p.Y:0} m under the ground at ({p.X:0}, {p.Y:0}, {p.Z:0}): put back on top"); }
        // no floor built here yet (or fallen through): wait on the surface until there is one
        GlobalPosition = p with { Y = top + .05f }; v.Y = 0; if (top - p.Y > 2f) ResetPhysicsInterpolation();
    }
    float _grT = -1; Vector3 _burAt; double _burT = -999; int _burN;
    /// <summary>
    /// Standing (once a second, overworld walkers): round 17 found Slimes and a Goblin standing at y -14, 17-33 m under the land, on
    /// something down there (fell through a hole in the ground's collision, then landed). Two cases, both put back on the land:
    ///  - well under the block column's top with solid blocks where its body is: it is inside the ground, so onto the column's top;
    ///  - on the floor of a hole open to the sky that is more than 5 m below the land's own height: onto the nearest column round it
    ///    whose top is at the land's height. A cave (air where the body is, blocks over it) is left alone.
    /// </summary>
    void GroundRescueTick(float dt)
    {
        if (_grT < 0) _grT = GD.Randf();   // (spread over ticks)
        _grT -= dt; if (_grT > 0) return; _grT = 1f + GD.Randf() * .3f;
        if (Dead) return;   // (on a floor or not: round 18's Town Guards hung in holes in the Oakhaven plaza, 6-13 m off the hero, with none)
        var p = GlobalPosition;
        // buried in full solid cubes at the feet and the chest (round 18: Oakhaven's Town Guards inside the plaza's raised cobbles, only
        // their shadows showing: a chunk's collision is its outer faces, so a body inside solid blocks is neither pushed out nor drawn).
        // Lifted to the first cell above with room for it, like the hero (PlayerSafeMove.cs)
        if (BlockWorld.Enabled)
        {
            static bool Solid(Vector3 q) { byte id = BlockWorld.At(q); if (id == 0 || id == 255) return false; var d = Blocks.Def(id); return d.Solid && !d.IsFluid && d.Shape == ""; }
            float chest = Mathf.Clamp(HeightM() * .6f, .5f, 1.4f);
            if (Solid(p + Vector3.Up * .3f) && Solid(p + Vector3.Up * chest))
            {
                // 2026-12-06 (godot.log: a Wolf "buried ... lifted" six times at one spot, Bandits likewise): a monster whose home (spawn,
                // respawn and walk-back point) lies inside blocks went back into them every respawn and every return. The home moves up
                // with the lift; and one that keeps sinking at the same place (block data solid where its collision lets it stand) is
                // put on the column's top and left alone there for a while instead of lifted again and again.
                double now = Time.GetTicksMsec() / 1000.0;
                bool again = now - _burT < Tune.F("enemyNav.buriedRepeatS", 30f) && _burAt.DistanceTo(p) < 2.5f;
                _burN = again ? _burN + 1 : 1; _burAt = p; _burT = now;
                if (_burN > 2)
                {
                    var top0 = World.OnGround(p.X, p.Z, .05f);
                    if (_burN == 3) GD.Print($"[ENEMY] {Def.N} keeps sinking at ({p.X:0.0}, {p.Y:0.0}, {p.Z:0.0}): set on the column top {top0.Y:0.0}, home moved there");
                    if (top0.Y > p.Y && top0.Y - p.Y < 40f) { GlobalPosition = top0; Velocity = Vector3.Zero; ResetPhysicsInterpolation(); }
                    _home = GlobalPosition; return;
                }
                float c0 = Mathf.Floor(p.Y / Blocks.Size) * Blocks.Size, need = Mathf.Max(Blocks.Size, HeightM());
                for (float up = Blocks.Size; up <= 40f; up += Blocks.Size)
                {
                    var q = new Vector3(p.X, c0 + up + .05f, p.Z); bool room = true;
                    for (float h = .3f; h < need; h += Blocks.Size) if (Solid(q + Vector3.Up * h)) { room = false; break; }
                    if (!room) continue;
                    GD.Print($"[ENEMY] {Def.N} (level {Level}) was buried at ({p.X:0.0}, {p.Y:0.0}, {p.Z:0.0}): lifted {q.Y - p.Y:0.0} m to the first free cell");
                    if (_home.DistanceTo(p) < 3f) _home = _home with { Y = Mathf.Max(_home.Y, q.Y) };
                    else if (Solid(_home + Vector3.Up * .3f)) _home = World.OnGround(_home.X, _home.Z, .05f);   // its spawn / walk-back point is in there too: up with it
                    GlobalPosition = q; Velocity = Vector3.Zero; ResetPhysicsInterpolation(); return;
                }
            }
        }
        float land = World.GroundAt(p.X, p.Z), top = World.OnGround(p.X, p.Z).Y;
        if (p.Y > Mathf.Min(top, land) - 5f) return;
        Vector3? to = null;
        if (p.Y < top - 5f)
        {
            // a cave has a real roof: solid collision over its head below the column's top. Air in the block data alone is not enough
            // (a hole whose collision is missing reads as air too)
            byte b = BlockWorld.At(p + Vector3.Up * .5f);
            if (b == 0)
            {
                if (RayHits(p + Vector3.Up * .5f, new Vector3(p.X, top + .5f, p.Z), 1)) return;
            }
            to = World.OnGround(p.X, p.Z, .3f);
        }
        else
        {   // a hole open to the sky: the nearest column at the land's height
            for (float r = 2f; r <= 14f && to == null; r += 2f)
                for (int i = 0; i < 8; i++)
                {
                    float a = i * Mathf.Tau / 8f; var c = World.OnGround(p.X + Mathf.Cos(a) * r, p.Z + Mathf.Sin(a) * r, .3f);
                    if (c.Y >= World.GroundAt(c.X, c.Z) - 1.5f) { to = c; break; }
                }
            if (to == null) return;
        }
        GD.Print($"[ENEMY] {Def.N} (level {Level}) stood {land - p.Y:0} m under the land at ({p.X:0}, {p.Y:0}, {p.Z:0}): put back at ({to.Value.X:0}, {to.Value.Y:0}, {to.Value.Z:0})");
        GlobalPosition = to.Value; Velocity = Vector3.Zero; ResetPhysicsInterpolation();
    }
    /// <summary>Bot A/B runs (--mob-old): everything in this file off, as before 2026-12-04.</summary>
    public static bool BotOld;

    // ------------------------------------------------------------------ finding the way (data/tuning.json game.enemyNav)
    float _navCheckT, _navWantSum, _navStuckT, _navLostT, _navDetourT, _navCapR = -1; int _navSide = 1, _navTries; Vector3 _navLast, _navDetour; bool _navHas, _navOpen; float _navProbeT;
    /// <summary>Bot: the monster is going round something right now.</summary>
    public bool Detouring => _navDetourT > 0;
    float NavR() { if (_navCapR < 0) { _navCapR = .4f; foreach (var c in GetChildren()) if (c is CollisionShape3D { Shape: CapsuleShape3D cap }) { _navCapR = cap.Radius; break; } } return _navCapR; }

    /// <summary>Can this body walk from its feet at from to the point dist metres along dir (block world only; elsewhere always yes)?
    /// The same rule as walking: a step up to game.move.stepMax with headroom for the body, a drop of at most enemyNav.dropMax.</summary>
    bool NavOpen(Vector3 from, Vector3 dir, float dist)
    {
        if (BlockWorld.I?.Area == null) return true;
        var p = from + dir * dist; if (!BlockWorld.Drawn(p.X, p.Z)) return true;
        float h = Mathf.Clamp(HeightM() * .9f, .8f, 1.75f);   // (the headroom StepUp asks for)
        if (BlockStep.GroundY(p.X, p.Z, from.Y, h) is not float g) return false;
        if (from.Y - g > Tune.F("enemyNav.dropMax", 3.2f)) return false;
        return BlockWorld.FluidAt(new Vector3(p.X, g + .3f, p.Z)) is not ("lava");
    }
    bool NavWay(Vector3 dir)
    {
        float r = NavR(); var o = GlobalPosition;
        if (!NavOpen(o, dir, r + .35f) || !NavOpen(o, dir, r + 1.1f)) return false;
        // things that are not blocks (village buildings and props, tree trunks, rocks): two short rays, low and at chest height;
        // block-world faces are left to the step rule above (a step is not a wall), bodies (heroes, pets, monsters) are not walls
        if (GetWorld3D()?.DirectSpaceState == null) return true;
        for (int ri = 0; ri < 2; ri++)   // (no per-call arrays or query objects: this runs for every walking monster many times a second)
        {
            float hy = ri == 0 ? .45f : Mathf.Clamp(HeightM() * .6f, BlockStep.Max + .1f, 1.6f);
            if (hy > HeightM() + .2f) continue;
            var from = o + Vector3.Up * hy;
            using var hit = Ray(from, from + dir * (r + .6f), 1); if (hit.Count == 0) continue;
            if (hit[KCollider].AsGodotObject() is Node n && (n is CharacterBody3D || n.HasMeta(SnBlocks))) continue;
            if (hit[KNormal].AsVector3().Y > .7f) continue;   // a slope to walk up, not a wall
            return false;
        }
        return true;
    }

    /// <summary>
    /// Steering over the blocks for a walking monster that wants to move (move: m/s, flat). Looks ahead along the way for a wall higher than
    /// a step (or a deep drop, lava): then it turns to the nearest open way to that side (30 degree steps, keeping to one side for a while so it
    /// does not dither). It also watches its real progress: wanting to walk but moving under enemyNav.stuckMove of it for enemyNav.stuckTime s
    /// (a tree, a fence, another body) it side-steps round the other way; stuck again, it jumps a wall up to two blocks (enemyNav.jump m/s,
    /// 0 = never); stuck for enemyNav.teleportAfter s out of the camera's view, it is put on open ground a few metres on toward its goal.
    /// Returns true when it should jump now.
    /// </summary>
    bool NavSteer(ref Vector3 move, float dt)
    {
        if (BotOld || Tune.F("enemyNav.on", 1f) <= 0 || Flier || !BlockWorld.Enabled || !(_state is State.Idle or State.Chase or State.Return or State.Flee)) { _navDetourT = 0; _navHas = false; return false; }
        var hm = new Vector3(move.X, 0, move.Z); float sp = hm.Length(); bool jump = false;
        // progress over half-second windows
        if (!_navHas) { _navHas = true; _navLast = GlobalPosition; _navCheckT = 0; _navWantSum = 0; }
        _navCheckT += dt; _navWantSum += sp * dt;
        if (_navCheckT >= .5f)
        {
            var d = GlobalPosition - _navLast; d.Y = 0; float moved = d.Length();
            if (_navWantSum > .3f && moved < _navWantSum * Tune.F("enemyNav.stuckMove", .3f)) { _navStuckT += _navCheckT; _navLostT += _navCheckT; }
            else { _navStuckT = 0; if (moved > .6f) { _navLostT = 0; _navTries = 0; } }
            _navLast = GlobalPosition; _navCheckT = 0; _navWantSum = 0;
        }
        if (sp < .3f) { _navDetourT = 0; return false; }
        var dir = hm / sp;
        if (_navStuckT >= Tune.F("enemyNav.stuckTime", .75f))
        {   // no progress: go round the other way; the second time, try a jump; long lost and unseen: put it on open ground ahead
            _navStuckT = 0; _navTries++; _navSide = -_navSide;
            _navDetour = dir.Rotated(Vector3.Up, _navSide * Mathf.Pi * .5f); _navDetourT = Tune.F("enemyNav.detourTime", .7f) * 1.5f;
            if (_navTries >= 2 && IsOnFloor() && Tune.F("enemyNav.jump", 6.8f) > 0) jump = true;
            if (_navLostT >= Tune.F("enemyNav.teleportAfter", 6f) && !OnScreen()) { Unstick(dir); _navLostT = 0; _navTries = 0; _navDetourT = 0; return false; }
        }
        if (_navDetourT > 0)
        {
            _navDetourT -= dt;
            // back on course as soon as the straight way is open again (and the detour itself is not walking into a wall)
            if (_navDetourT < Tune.F("enemyNav.detourTime", .7f) && NavWay(dir)) _navDetourT = 0;
            else if (NavWay(_navDetour)) { move = _navDetour * sp; return jump; }
            else _navDetourT = 0;
        }
        _navProbeT -= dt; if (_navProbeT > 0 && _navOpen) return jump;   // (looked ahead under 0.1 s ago and the way was open)
        _navProbeT = .1f; _navOpen = NavWay(dir); if (_navOpen) return jump;
        // a wall ahead: the nearest open way, this side first
        for (int k = 1; k <= 5; k++)
            for (int si = 0; si < 2; si++)   // (this side first; no array per probe)
            {
                int s = si == 0 ? _navSide : -_navSide;
                var alt = dir.Rotated(Vector3.Up, s * k * Mathf.Pi / 6f);
                if (!NavWay(alt)) continue;
                _navSide = s; _navDetour = alt; _navDetourT = Tune.F("enemyNav.detourTime", .7f); move = alt * sp; return jump;
            }
        return jump;   // boxed in: push on (the stuck watch takes over)
    }

    /// <summary>
    /// After the move: the body pressed into the side of a block it could step onto, found from the real contacts rather than a probe
    /// ahead (BlockStep.StepUp probes one point straight ahead and missed blocks met at a corner or diagonally, and a body whose round
    /// bottom hung on a block's edge was not "on the floor", so it never stepped: the bot found monsters stopped there for 10 s). Puts the
    /// body on top; returns the rise (0 = none) for the drawn body's ease.
    /// </summary>
    float NavContactStep()
    {
        if (BotOld || Tune.F("enemyNav.on", 1f) <= 0 || !BlockWorld.Enabled || Flier || Velocity.Y > .5f || BlockWorld.I?.Area is not { } a) return 0;
        var w = new Vector3(MoveWant.X, 0, MoveWant.Z); if (w.LengthSquared() < .25f) return 0; w = w.Normalized();
        float feet = GlobalPosition.Y, max = BlockStep.Max, h = Mathf.Clamp(HeightM() * .9f, .8f, 1.75f);
        static bool Solid(BlockArea a, int x, int y, int z) { byte b = a.Get(x, y, z); if (b == 0 || b == 255) return false; var d = Blocks.Def(b); return d.Solid && !d.IsFluid; }
        if (!IsOnWall()) return 0;   // (no side contact: no collision wrappers made at all)
        for (int i = 0; i < GetSlideCollisionCount(); i++)
        {
            using var c = GetSlideCollision(i);   // (disposed: the wrapper never waits for its finalizer)
            var n = c.GetNormal(); if (n.Y > .72f) continue;
            var hn = new Vector3(n.X, 0, n.Z); if (hn.LengthSquared() < 1e-4f) continue; hn = hn.Normalized();
            if (hn.Dot(w) > -.2f || c.GetCollider() is not Node cn || !cn.HasMeta(SnBlocks)) continue;   // a block face it walks into
            var p = c.GetPosition() - hn * .05f; int cx = Blocks.Cell(p.X), cz = Blocks.Cell(p.Z), cy = Blocks.Cell(feet + .05f);
            if (BlockStep.TopAt(a, cx, cy, cz, p.X, p.Z) is not float top) continue;
            float rise = top - feet; if (rise < .02f || rise > max + .02f) continue;
            bool room = true;
            for (int y = Blocks.Cell(top + .01f); y <= Blocks.Cell(top + h) && room; y++) if (Solid(a, cx, y, cz)) room = false;
            int ox = Blocks.Cell(GlobalPosition.X), oz = Blocks.Cell(GlobalPosition.Z);
            for (int y = Blocks.Cell(feet + h); y <= Blocks.Cell(feet + h + rise) && room; y++) if (Solid(a, ox, y, oz)) room = false;
            if (!room) continue;
            GlobalPosition += Vector3.Up * (rise + .01f); Velocity = Velocity with { Y = 0 };
            return rise + .01f;
        }
        return 0;
    }

    bool OnScreen()
    {
        var cam = GetViewport()?.GetCamera3D(); if (cam == null) return false;
        var c = GlobalPosition + Vector3.Up * HeightM() * .5f;
        return cam.GlobalPosition.DistanceTo(c) < 60f && cam.IsPositionInFrustum(c);
    }
    /// <summary>The last resort for a monster lost behind a wall out of sight: onto open, walkable ground 2-5 m on toward where it wants to go.</summary>
    void Unstick(Vector3 dir)
    {
        var o = GlobalPosition;
        foreach (float dist in new[] { 3f, 5f, 2f })
            for (int k = 0; k <= 4; k++)
                foreach (int s in new[] { 1, -1 })
                {
                    var d = dir.Rotated(Vector3.Up, s * k * Mathf.Pi / 8f); var p = o + d * dist;
                    var g = BlockWorld.Drawn(p.X, p.Z) ? BlockWorld.StandTop(p.X, p.Z, o.Y + 1.5f) : World.StandAt(p.X, p.Z);
                    if (g is not float y || y - o.Y > 1.1f || o.Y - y > 3f) continue;
                    if (BlockStep.GroundY(p.X, p.Z, y, Mathf.Clamp(HeightM() * .9f, .8f, 1.75f)) is not float gy || Mathf.Abs(gy - y) > .1f) continue;   // headroom
                    GlobalPosition = new Vector3(p.X, y + .05f, p.Z); Velocity = Vector3.Zero; ResetPhysicsInterpolation(); return;
                }
    }

    /// <summary>A wander spot near home that can be walked to and stood on (not inside a block, a wall or water); else home itself.</summary>
    Vector3 NavGrazeSpot(float dMin, float dMax)
    {
        for (int i = 0; i < 6; i++)
        {
            float a = (float)GD.RandRange(0, Mathf.Tau), d = (float)GD.RandRange(dMin, dMax);
            var p = _home + new Vector3(Mathf.Cos(a) * d, 0, Mathf.Sin(a) * d);
            if (BotOld || Tune.F("enemyNav.on", 1f) <= 0 || FromDungeon || Dungeon.Active || !BlockWorld.Enabled || BlockWorld.I?.Area == null || !BlockWorld.Drawn(p.X, p.Z)) return p;
            if (BlockWorld.StandTop(p.X, p.Z, GlobalPosition.Y + 1.5f) is not float y || Mathf.Abs(y - GlobalPosition.Y) > 3f) continue;
            if (BlockStep.GroundY(p.X, p.Z, y, Mathf.Clamp(HeightM() * .9f, .8f, 1.75f)) is not float gy || Mathf.Abs(gy - y) > .1f) continue;
            if (BlockWorld.FluidAt(new Vector3(p.X, y + .3f, p.Z)) != "") continue;
            return new Vector3(p.X, y, p.Z);
        }
        return _home;
    }
    /// <summary>Wandering and stuck: give up this spot and pick another.</summary>
    void NavGrazeStuck() { if (_state == State.Idle && _navTries >= 1) { _grazeT = 0; _navTries = 0; } }

    // ------------------------------------------------------------------ blows that connect (data/tuning.json game.enemyAtk assist*, strikeLunge*)
    /// <summary>
    /// The blow's second chance: the drawn blade, jaws or head often pass beside or short of a hero who is plainly in front and in reach
    /// (small goblins, wolves, spiders measured 0 of 6 on a hero standing still). While the strike is live, a target whose body comes
    /// within assistReach x the monster's reach (from its centre to the body's edge), inside assistCone degrees of its facing and at a
    /// height it can reach (Combat.cs Melee.Reaches) is struck too. A roll's invincible window or stepping out of reach or to the side still avoids it.
    /// </summary>
    bool ReachAssist(Node3D t, Hitbox.Body body, out Vector3 at)
    {
        at = default; if (BotOld || Tune.F("enemyAtk.assist", 1f) <= 0) return false;
        var to = t.GlobalPosition - GlobalPosition; to.Y = 0; float d = to.Length();
        float reach = Mathf.Max(Def.R * _scale + .3f, Def.Reach) * Tune.F("enemyAtk.assistReach", 1f);
        if (d - body.Radius > reach) return false;
        var fw = new Vector3(-Mathf.Sin(_yaw), 0, -Mathf.Cos(_yaw)); var dir = d > .05f ? to / d : fw;
        if (d > Def.R * _scale + body.Radius && fw.Dot(dir) < Mathf.Cos(Mathf.DegToRad(Tune.F("enemyAtk.assistCone", 55f)))) return false;
        if (!Melee.Reaches(GlobalPosition.Y, HeightM(), t is Player hp ? hp.StandY : t.GlobalPosition.Y, Player.HeroHeight)) return false;
        float y = Mathf.Clamp(GlobalPosition.Y + HeightM() * Tune.F("enemyAtk.strikeHeight", .55f), body.A.Y, body.B.Y);
        at = new Vector3(t.GlobalPosition.X, y, t.GlobalPosition.Z) - dir * body.Radius;
        return true;
    }

    /// <summary>During the live strike: a short step in toward a hero still in front but beyond contact (strikeLungeMul x its speed at most).</summary>
    void StrikeLunge(ref Vector3 move, float dist)
    {
        float gap = dist - Def.R * _scale; if (BotOld || gap <= Tune.F("enemyAtk.strikeLungeGap", .9f) || _hero == null) return;
        var fw = new Vector3(-Mathf.Sin(_yaw), 0, -Mathf.Cos(_yaw)); var to = _hero.GlobalPosition - GlobalPosition; to.Y = 0;
        if (to.LengthSquared() < .01f || fw.Dot(to.Normalized()) < .5f) return;   // only at a hero in front (no chasing a roll to the side)
        move = fw * Mathf.Min(Def.Spd * Tune.F("enemyAtk.strikeLungeMul", 1.5f), (gap - .7f) / Mathf.Max(.05f, _timer));
    }
}
