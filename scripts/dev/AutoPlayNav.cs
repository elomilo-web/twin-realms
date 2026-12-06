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
        ReleaseAll();
        // a long hop (round 17: 800 m, no load screen, into a hill whose chunk was not built: the hero fell under the world). The blocks
        // stream round the hero, so (round 18) waiting for the target's ground BEFORE the hop never came true and cost 5 s a hop: teleport
        // onto the stand height first, wait for the ground round the hero (5 s at most), then seat him on World.StandAt again, unless the
        // target is well above the ground (a sky island, a roof)
        bool longHop = !Dungeon.Active && BlockWorld.I != null && Flat(at - P.GlobalPosition) > 200f;
        bool onGround = false;
        if (longHop) { float st0 = World.StandAt(at.X, at.Z); onGround = at.Y < st0 + 20f; if (onGround) at = new Vector3(at.X, Mathf.Max(at.Y, st0 + .2f), at.Z); }
        P.Teleport(at, P.Rotation.Y);
        if (longHop)
        {
            double tw = Now; bool ready = await Until(() => BlockWorld.I == null || !HasHero || BlockWorld.I.ReadyAround(P.GlobalPosition, 1), 5f, .1f);
            if (onGround && HasHero)
            {
                var p = P.GlobalPosition; float stand = World.StandAt(p.X, p.Z);
                if (p.Y < stand + .1f || Flat(p - at) > .5f) P.Teleport(new Vector3(at.X, stand + .2f, at.Z), P.Rotation.Y);
                Timeline($"long hop: ground round the hero {(ready ? "ready" : "not ready")} after {Now - tw:0.0} s; seated at y {stand + .2f:0.0}");
            }
            else Timeline($"long hop: ground round the hero {(ready ? "ready" : "not ready")} after {Now - tw:0.0} s");
        }
        await Wait(.4f); await GroundReady(at);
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
        timeout = Mathf.Min(timeout, Mathf.Max(2f, Left - 1f));   // never past the phase's own time (round 7: three phases overran on 40 s walks)
        float t = 0, chk = 0, fightT = 0; var last = P.GlobalPosition; int fails = 0; bool told = false; float strafe = 0; string strafeKey = ""; float steerT = 0; int steerSide = 1;
        // on the block world (towns: streets, walls, doors) a way found over the block cells, followed turn by turn; found again when the
        // goal moves away from its end (a walking NPC) or the hero gets stuck on it
        List<Vector3>? way = null; int wi = 0; Vector3 wayGoal = goal; bool wantWay = !Dungeon.Active && Flat(goal - P.GlobalPosition) is > 5f and < 120f; float wayAgain = 0;
        // cells the hero got stuck walking into are left out of the next way (a fence, a bench, a stall the block grid thinks open); a way
        // found again and again without getting closer is given up for plain steering (round 7: the same 72-cell way found 9 times)
        var avoid = new HashSet<Vector2I>(); int replans = 0; float dMark = Dist(goal - P.GlobalPosition);
        int wpIdx = -1; float wpBest = 0, wpT = 0, gBest = dMark, gT = 0;
        try
        {
            while (t < timeout)
            {
                if (!HasHero || P.Dead) return false;
                if (Left < 1f) break;   // (fights on the way do not count toward t, so the phase's own time is checked here)
                goal = goalF(); var to = goal - P.GlobalPosition; float d = Dist(to);   // (3D when the goal is over 2 m above or below)
                if (d < arrive) return true;
                if (Ui.AnyOpen && Ui.InGame) { Ui.I!.Close(); }
                // a monster hunting the hero right beside the way (a bandit camp's crowd, round 14: held 3 s among their bodies): cleared
                // first, as a player would, then the walk goes on (not inside a fight: Fight walks with MoveTo itself)
                if (!FightOn && Left > 15f && NearestFoe(3.5f, x => x.Hunting && x.Hp > 0 && !x.Dead && x.Type != "townGuard") is { } biter)   // (not the watch: killing guards grows the bounty)
                {
                    Hold(Inputs.Forward, false); Hold(Inputs.Sprint, false);
                    Timeline($"walking to {(label == "" ? "a goal" : label)}: {biter.Def.N} attacks on the way; fighting it");
                    // the fight's time is not the walk's: a walk's budget is for walking (round 23: four wolves and five bats ate 25-30 s of
                    // the 50 s walks to the fighting and practice fields, then goal_timeout). The phase's own time still bounds it (Left).
                    double f0 = Now; await Fight(biter, Mathf.Min(20f, Left - 10f), "mix"); fightT += (float)(Now - f0);
                    if (Left < 2f) break;
                    last = P.GlobalPosition; gBest = Dist(goalF() - P.GlobalPosition); gT = 0; wpIdx = -1; way = null; wayAgain = 0;
                    if (!HasHero || P.Dead) return false;
                    continue;
                }
                if (wantWay && d > 3f && (way == null && wayAgain <= 0 || way != null && Flat(goal - wayGoal) > 3f))
                {
                    if (d < dMark - 2f) { dMark = d; replans = 0; }
                    if (++replans > 6) { wantWay = false; way = null; Timeline($"way finding: giving up the block way to {(label == "" ? "a goal" : label)} (found {replans - 1} times, no nearer than {dMark:0} m)"); }
                    else { double w0 = Now; way = await BlockPath(P.GlobalPosition, goal, Mathf.Max(1f, arrive * .8f), avoid: avoid); wi = 0; wayGoal = goal; t += (float)(Now - w0); }
                    if (way == null) wayAgain = 6f;   // none: straight steering for a while, then look again
                }
                if (wayAgain > 0) wayAgain -= .1f;
                // steer: in a dungeon along the game's own way through its cells (round walls, up stairs); on the block world along the found
                // way; a wall too tall to jump right ahead (a pillar) is walked round on the side that is open, like a player would
                var steer = Dungeon.Active && d > 4f ? Dungeon.WayTo(P.GlobalPosition, goal) : goal;
                if (way != null)
                {
                    while (wi < way.Count - 1 && Flat(way[wi] - P.GlobalPosition) < .6f) wi++;
                    // a later turn already closer: skip ahead (pushed past a corner)
                    for (int k = wi + 1; k < Math.Min(way.Count, wi + 4); k++) if (Flat(way[k] - P.GlobalPosition) < Flat(way[wi] - P.GlobalPosition) - .3f) wi = k;
                    if (wi < way.Count && Flat(way[wi] - P.GlobalPosition) > 4f && wi > 0 && DistToSeg(P.GlobalPosition, way[wi - 1], way[wi]) > 3f) { way = null; wayAgain = 0; }   // off the way: find it again
                    else if (wi < way.Count) steer = way[wi];
                    // the next turn not getting nearer for 4 s while the hero still moves (pacing against a ledge it cannot climb, circling a
                    // post, bumping a fence the grid thinks open; round 8: 35 s with the way in hand and no metre gained): its cells are left
                    // out and the way found again
                    if (way != null && wi < way.Count)
                    {
                        float dw = Flat(way[wi] - P.GlobalPosition);
                        if (wi != wpIdx) { wpIdx = wi; wpBest = dw; wpT = 0; }
                        else if (dw < wpBest - .3f) { wpBest = dw; wpT = 0; }
                        else if ((wpT += .1f) > 4f)
                        {
                            var here = Blocks.Cell(P.GlobalPosition); var ahead = (way[wi] - P.GlobalPosition) with { Y = 0 };
                            if (ahead.LengthSquared() > .01f) { ahead = ahead.Normalized(); for (float k = Blocks.Size * .6f; k <= 1.6f; k += Blocks.Size * .5f) { var c = Blocks.Cell(P.GlobalPosition + ahead * k); if (c.X != here.X || c.Z != here.Z) avoid.Add(new Vector2I(c.X, c.Z)); } }
                            var wc = Blocks.Cell(way[wi]); avoid.Add(new Vector2I(wc.X, wc.Z));
                            Timeline($"way: no nearer to turn {wi + 1}/{way.Count} ({dw:0.0} m) in 4 s; leaving it out and finding the way again");
                            way = null; wayAgain = 0; wpIdx = -1;
                        }
                    }
                }
                // the goal itself not getting nearer for 15 s: count it as stuck (the short-cut below comes sooner)
                if (d < gBest - 1.5f) { gBest = d; gT = 0; } else if ((gT += .1f) > 15f)
                {
                    gT = 0; gBest = d; Timeline($"no nearer to {(label == "" ? "a goal" : label)} in 15 s ({d:0} m left)");
                    if (shortcut && !Dungeon.Active)
                    {
                        var hd = to with { Y = 0 }; hd = hd.LengthSquared() > .01f ? hd.Normalized() : Vector3.Forward;
                        await Hop(World.OnGround(goal.X - hd.X * 3f, goal.Z - hd.Z * 3f, .6f), $"no nearer to {(label == "" ? "a goal" : label)} in 15 s"); way = null; wayAgain = 0; last = P.GlobalPosition; continue;
                    }
                }
                if (way != null && P.IsOnFloor())
                {
                    var fdir = ((steer - P.GlobalPosition) with { Y = 0 }); if (fdir.LengthSquared() > .01f && BlockUse.DoorAhead(P.GlobalPosition, fdir.Normalized(), .9f) != null) await OpenDoorAhead(fdir.Normalized());
                }
                if (steerT <= 0 && P.IsOnFloor() && TallAhead() && SideOpen() is { } side) { steerSide = side; steerT = .9f; }   // (props are not in the block way: walked round too)
                if (steerT > 0) { steerT -= .1f; var rgt = new Vector3(Mathf.Cos(Yaw), 0, -Mathf.Sin(Yaw)); steer = P.GlobalPosition + ((steer - P.GlobalPosition) with { Y = 0 }).Normalized() * 1.5f + rgt * steerSide * 2.5f; }
                TurnToward(steer, 0.35f);
                Hold(Inputs.Forward, true);
                Hold(Inputs.Sprint, sprint && d > 10f && P.St > Game.D.MaxSt() * .25f && (way == null || Flat(steer - P.GlobalPosition) > 3f));
                if (strafe > 0) { strafe -= .1f; Hold(strafeKey, strafe > 0); }
                // a step or a ledge right ahead at knee height: jump it like a player would
                if (P.IsOnFloor() && BlockedAhead()) await TapA(Inputs.Jump);
                await Wait(.1f); t += .1f; chk += .1f;
                if (chk >= 1f)
                {
                    float moved = Flat(P.GlobalPosition - last); last = P.GlobalPosition; chk = 0;
                    if (moved < .45f && !P.Busy && !LoadScreen.Busy)
                    {
                        // a monster's body in the way (a Wraith filling a doorway, round 10): strike it rather than push into it
                        if (BodyAhead(2f) is { } blocker && blocker.Hp > 0 && !blocker.Dead)
                        {
                            Hold(Inputs.Forward, false); Hold(Inputs.Sprint, false);
                            Timeline($"walking to {(label == "" ? "a goal" : label)}: {blocker.Def.N} stands in the way; striking it");
                            TurnToward(blocker.GlobalPosition, 1f); t += await LightChain(3); last = P.GlobalPosition; continue;
                        }
                        // a villager standing in the way (round 23, shot 0112: pressed into Brynn the Merchant on the way to the Farmhand,
                        // reported as hero_stuck_path): walked round on the open side, not counted as stuck
                        if (NpcAhead(2f) is { } npcIn && !(goalF() - npcIn.GlobalPosition).IsZeroApprox() && Flat(goalF() - npcIn.GlobalPosition) > 1.5f)
                        {
                            int sd = SideOpen() ?? (Rng.Next(2) == 0 ? 1 : -1);
                            Timeline($"walking to {(label == "" ? "a goal" : label)}: {npcIn.NpcName} stands in the way; round them on the {(sd > 0 ? "right" : "left")}");
                            strafeKey = sd > 0 ? Inputs.Right : Inputs.Left; strafe = 1.2f; steerSide = sd; steerT = 1.5f; last = P.GlobalPosition; continue;
                        }
                        fails++; Unsticks++;
                        if (fails == 2 && wantWay)
                        {   // stuck on the way: the cells just ahead toward the next turn are left out, and the way found again from here
                            if (way != null && wi < way.Count)
                            {
                                var here = Blocks.Cell(P.GlobalPosition); var ahead = (way[wi] - P.GlobalPosition) with { Y = 0 };
                                if (ahead.LengthSquared() > .01f) { ahead = ahead.Normalized(); for (float k = Blocks.Size * .6f; k <= 1.6f; k += Blocks.Size * .5f) { var c = Blocks.Cell(P.GlobalPosition + ahead * k); if (c.X != here.X || c.Z != here.Z) avoid.Add(new Vector2I(c.X, c.Z)); } }
                            }
                            way = null; wayAgain = 0;
                        }
                        switch (fails % 4)
                        {
                            // a second with no headway: a side-step (~1.5 m) toward the open side, through the nearest gap, then on again
                            case 1: { int sd = SideOpen() ?? (Rng.Next(2) == 0 ? 1 : -1); strafeKey = sd > 0 ? Inputs.Right : Inputs.Left; strafe = .9f; steerSide = sd; steerT = 1.2f; Timeline($"no headway toward {(label == "" ? "a goal" : label)}: side-step {(sd > 0 ? "right" : "left")}"); break; }
                            case 2: await TapA(Inputs.Jump); strafeKey = strafeKey == Inputs.Left ? Inputs.Right : Inputs.Left; strafe = 1.2f; break;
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
            if (report) Issue("low", "goal_timeout", $"did not reach {(label == "" ? "a goal" : label)} within {timeout:0} s of walking{(fightT > 0 ? $" (+{fightT:0} s of fights on the way)" : "")} ({Flat(goal - P.GlobalPosition):0} m left{(Left < 2f ? ", the phase's time ran out" : "")})");
            return false;
        }
        finally { Hold(Inputs.Forward, false); Hold(Inputs.Sprint, false); Hold(Inputs.Left, false); Hold(Inputs.Right, false); }
    }
    public Task<bool> MoveTo(Vector3 goal, float arrive = 1.6f, float timeout = 30f, bool sprint = true, bool shortcut = true, string label = "", bool report = true) => MoveTo(() => goal, arrive, timeout, sprint, shortcut, label, report);

    // ---------------------------------------------------------------- block-grid way finding (towns, walls, doors)
    // A* over the block world's cells: a cell is standable with a solid floor under it and headroom for the hero above; a step goes to the
    // next column at the same level, up as high as a jump clears, or down a short drop; doors (open or closed) count as passable and are
    // opened with Interact on the way. Spread over frames (a few thousand cells a frame) so the search never makes a frame spike.
    static float DistToSeg(Vector3 p, Vector3 a, Vector3 b)
    {
        var p2 = new Vector2(p.X, p.Z); var a2 = new Vector2(a.X, a.Z); var ab = new Vector2(b.X, b.Z) - a2;
        float k = ab.LengthSquared() < 1e-4f ? 0 : Mathf.Clamp((p2 - a2).Dot(ab) / ab.LengthSquared(), 0, 1);
        return (p2 - (a2 + ab * k)).Length();
    }
    static bool Pass(byte id) => id == 0 || (id != 255 && (!Blocks.Def(id).Solid || BlockUse.IsDoor(id) || Blocks.Def(id).IsFluid));
    static bool Floor(byte id) => id != 0 && id != 255 && !BlockUse.IsDoor(id) && (Blocks.Def(id).Solid || Blocks.Def(id).IsFluid);
    static int HeroCells => Mathf.CeilToInt(1.75f / Blocks.Size);
    static bool Standable(BlockArea a, int x, int y, int z)
    {
        if (!Floor(a.Get(x, y - 1, z))) return false;
        for (int h = 0, n = HeroCells; h < n; h++) if (!Pass(a.Get(x, y + h, z))) return false;
        return true;
    }
    static int? StandNear(BlockArea a, int x, int y, int z, int up, int down)
    {
        if (Standable(a, x, y, z)) return y;
        for (int k = 1; k <= up; k++) if (Standable(a, x, y + k, z)) return y + k;
        for (int k = 1; k <= down; k++) if (Standable(a, x, y - k, z)) return y - k;
        return null;
    }
    /// <summary>A walkable way (world points, cell middles at foot height, straight runs merged) from 'from' to within 'near' metres of
    /// 'to', or null when the block world has none within the search budget.</summary>
    public async Task<List<Vector3>?> BlockPath(Vector3 from, Vector3 to, float near = 1.2f, int maxNodes = 60000, HashSet<Vector2I>? avoid = null)
    {
        if (BlockWorld.I?.Area is not { } a || Dungeon.Active) return null;
        float s = Blocks.Size; int up = Mathf.Max(1, Mathf.FloorToInt(1.0f / s)), down = Mathf.CeilToInt(3f / s), H = HeroCells;
        var c0 = Blocks.Cell(from + Vector3.Up * .05f);
        if (StandNear(a, c0.X, c0.Y, c0.Z, 2, 2) is not { } y0) return null;
        var start = new Vector3I(c0.X, y0, c0.Z); var goal = Blocks.Cell(to);
        float nearC = Mathf.Max(near, s) / s, nearY = 2.2f / s;
        float Hh(Vector3I c) { float dx = Mathf.Abs(c.X - goal.X), dz = Mathf.Abs(c.Z - goal.Z); return Mathf.Max(dx, dz) + .414f * Mathf.Min(dx, dz); }
        var open = new PriorityQueue<Vector3I, float>(); var g = new Dictionary<Vector3I, float> { [start] = 0 }; var came = new Dictionary<Vector3I, Vector3I>();
        open.Enqueue(start, Hh(start)); Vector3I? end = null; int n = 0;
        while (open.Count > 0 && n < maxNodes)
        {
            var c = open.Dequeue(); n++;
            if (n % 2500 == 0) await Frame();
            float dxz = new Vector2(c.X - goal.X, c.Z - goal.Z).Length();
            if (dxz <= nearC && Mathf.Abs(c.Y - goal.Y) <= nearY) { end = c; break; }
            float gc = g[c];
            for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++)
            {
                if (dx == 0 && dz == 0) continue;
                bool diag = dx != 0 && dz != 0;
                if (diag && (!Standable(a, c.X + dx, c.Y, c.Z) || !Standable(a, c.X, c.Y, c.Z + dz))) continue;   // no corner cutting
                if (StandNear(a, c.X + dx, c.Y, c.Z + dz, diag ? 0 : up, diag ? 0 : down) is not { } ny) continue;
                if (ny > c.Y) { bool head = true; for (int k = 0; k < ny - c.Y && head; k++) head = Pass(a.Get(c.X, c.Y + H + k, c.Z)); if (!head) continue; }   // room to jump up
                if (ny < c.Y) { bool clear = true; for (int k = ny + H; k < c.Y + H && clear; k++) clear = Pass(a.Get(c.X + dx, k, c.Z + dz)); if (!clear) continue; }
                var nc = new Vector3I(c.X + dx, ny, c.Z + dz);
                if (avoid != null && avoid.Contains(new Vector2I(nc.X, nc.Z))) continue;
                float cost = (diag ? 1.414f : 1f) + (ny > c.Y ? .8f * (ny - c.Y) : 0f) + (ny < c.Y ? .3f * (c.Y - ny) : 0f);
                if (Blocks.Def(a.Get(nc.X, nc.Y, nc.Z)) is { } bd && (bd.IsFluid || BlockUse.IsDoor(a.Get(nc.X, nc.Y, nc.Z)))) cost += bd.IsFluid ? 3f : 1f;
                float ng = gc + cost;
                if (g.TryGetValue(nc, out var old) && old <= ng) continue;
                g[nc] = ng; came[nc] = c; open.Enqueue(nc, ng + Hh(nc));
            }
        }
        if (end is not { } e) { Timeline($"way finding: no block path to ({to.X:0},{to.Y:0},{to.Z:0}) ({n} cells searched)"); return null; }
        var cells = new List<Vector3I> { e }; while (came.TryGetValue(cells[^1], out var p)) cells.Add(p); cells.Reverse();
        // keep the turns: drop cells on a straight, level run
        var pts = new List<Vector3>();
        for (int i = 1; i < cells.Count; i++)
        {
            bool last = i == cells.Count - 1;
            if (!last) { var d1 = cells[i] - cells[i - 1]; var d2 = cells[i + 1] - cells[i]; if (d1 == d2 && d1.Y == 0) continue; }
            var q = cells[i]; pts.Add(new Vector3((q.X + .5f) * s, q.Y * s, (q.Z + .5f) * s));
        }
        Timeline($"way finding: {cells.Count} cells, {pts.Count} turns to ({to.X:0},{to.Z:0}) ({n} searched)");
        return pts;
    }
    /// <summary>A closed door right ahead on the way: face it and press Interact like a player; if that does not open it, open it directly
    /// and note the miss.</summary>
    async Task OpenDoorAhead(Vector3 dir)
    {
        if (BlockWorld.I?.Area is not { } a || BlockUse.DoorAhead(P.GlobalPosition, dir, .9f) is not { } door) return;
        Hold(Inputs.Forward, false);
        string prompts = "";
        // two tries, as a player would: the crosshair on the door's upper cell, then on its bottom cell
        foreach (float up in new[] { Blocks.Size, 0f })
        {
            var at = Blocks.Centre(door) + Vector3.Up * up;
            for (int i = 0; i < 40; i++) { if (TurnToward(at, .5f) < .02f) break; await Wait(.03f); } LookAtPoint(at); await Wait(.1f);   // until faced (turns are rate-capped)
            prompts += (prompts == "" ? "" : " / ") + (P.Prompt == "" ? "no prompt" : $"'{P.Prompt}'") + $", focus {InteractFocus.Current?.Name ?? "nothing"}";
            await TapA(Inputs.Use); await Wait(.35f);
            if (BlockUse.IsOpen(a.Get(door.X, door.Y, door.Z))) break;
        }
        if (!BlockUse.IsOpen(a.Get(door.X, door.Y, door.Z)))
        {
            if (BlockUse.UseDoor(a, door.X, door.Y, door.Z, BlockUse.Me, BlockUse.Admin) is { } why) Timeline($"door at ({door.X},{door.Y},{door.Z}): {why}");
            else Issue("low", "door_use_miss", $"facing a closed door {Flat(Blocks.Centre(door) - P.GlobalPosition):0.0} m away, Interact did not open it (prompt when pressed: {prompts}); opened it directly", shotOk: true);
            await Wait(.3f);
        }
        else Timeline("opened a door on the way");
    }

    /// <summary>Something too tall to jump within 1.5 m ahead, across the body's width (the middle and each shoulder): solid at knee and at
    /// chest height on the same line (a pillar, an obelisk, a wall, a stack of crates). Shoulder rays catch the glancing hits a single middle
    /// ray missed (round 6: a rune obelisk and a temple pillar met dead on).</summary>
    bool TallAhead()
    {
        var space = P.GetWorld3D().DirectSpaceState; float yaw = Yaw; var fwd = new Vector3(-Mathf.Sin(yaw), 0, -Mathf.Cos(yaw)); var rgt = new Vector3(-fwd.Z, 0, fwd.X);
        var ex = new Godot.Collections.Array<Rid> { P.GetRid() };
        foreach (float side in new[] { 0f, -.4f, .4f })
        {
            bool all = true; var o = P.GlobalPosition + rgt * side;
            foreach (float h in new[] { .45f, 1.25f })
                if (space.IntersectRay(PhysicsRayQueryParameters3D.Create(o + Vector3.Up * h, o + Vector3.Up * h + fwd * 1.5f, 1, ex)).Count == 0) { all = false; break; }
            if (all) return true;
        }
        return false;
    }
    /// <summary>The far end of the longest clear, fairly level line from the hero (16 headings, knee and chest rays, len metres at most),
    /// or null when none runs at least 60% of len.</summary>
    Vector3? ClearRun(float len)
    {
        var space = P.GetWorld3D().DirectSpaceState; var ex = new Godot.Collections.Array<Rid> { P.GetRid() }; var me = P.GlobalPosition;
        Vector3? best = null; float bestD = len * .6f; int k0 = Rng.Next(16);
        for (int k = 0; k < 16; k++)
        {
            float a = (k0 + k) * Mathf.Tau / 16f; var dir = new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a)); float clear = len;
            foreach (float h in new[] { .6f, 1.4f })
            {
                var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(me + Vector3.Up * h, me + Vector3.Up * h + dir * len, 1, ex));
                if (hit.Count > 0) clear = Mathf.Min(clear, ((Vector3)hit["position"] - me).Length() - 1.5f);
            }
            if (clear <= bestD) continue;
            var end = me + dir * clear; var g = World.OnGround(end.X, end.Z, 0f); var mid = World.OnGround(me.X + dir.X * clear * .5f, me.Z + dir.Z * clear * .5f, 0f);
            if (Mathf.Abs(g.Y - me.Y) > clear * .25f || Mathf.Abs(mid.Y - me.Y) > clear * .2f) continue;   // a cliff or a lake bed: not a ride
            bestD = clear; best = g + Vector3.Up * .5f;
        }
        return best;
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
        // an NPC is talked to from 2.5 m (Interact reaches 3.4 m, InteractFocus): closing the last metre on a villager who wanders took
        // the rest of the 40 s (round 19: 'Odile, Pet Trader, 2 m left in 40 s', then the town watchdog); and never past the phase's time
        // (chests and gathering nodes too: round 20, a node '3 m left' after 11 s)
        if (thing is Npc or Chest or Gatherable) arrive = Mathf.Max(arrive, 2.5f);
        timeout = Mathf.Min(timeout, Mathf.Max(6f, Left - 10f));
        bool got = await MoveTo(() => IsInstanceValid(thing) ? thing.GlobalPosition : P.GlobalPosition, arrive, timeout, label: label);
        if (!IsInstanceValid(thing)) return false;
        // the short-cut aims at the thing's position now (an NPC on a schedule moves, and a stuck walker snaps to its next waypoint);
        // if it has moved on far by the time the hero lands, once more to where it is then (round 12: 102 m away after the short-cut)
        for (int hop = 0; hop < 2 && IsInstanceValid(thing); hop++)
        {
            if (got || Flat(thing.GlobalPosition - P.GlobalPosition) <= 4f) break;
            var tp = thing.GlobalPosition; var to = StandSpot(thing) ?? ClearSpot(tp, 2f);   // a free standing spot within 2 m (round 14: landed, then 4.6 m away)
            await Hop(to, "could not walk to " + label);
            if (!IsInstanceValid(thing)) return false;
            var np = thing.GlobalPosition;
            Timeline($"short-cut for {label}: it stood at ({tp.X:0},{tp.Y:0},{tp.Z:0}), landed at ({P.GlobalPosition.X:0},{P.GlobalPosition.Y:0},{P.GlobalPosition.Z:0}), it is now at ({np.X:0},{np.Y:0},{np.Z:0}){(thing.IsVisibleInTree() ? "" : " hidden")}{(thing is Npc ? " (" + NpcSchedule.NodeInfo(((Npc)thing).Id) + ")" : "")}");
            if (!thing.IsVisibleInTree()) { Timeline($"{label}: hidden (asleep or indoors by its schedule): not used"); return false; }
            if (Flat(np - tp) < 4f) break;
        }
        // the last steps on foot only when the short-cut landed out of reach: walking round a node from 2 m away took the hero 4.6 m off
        // (round 14); in reach, the steps below turn to it
        if (IsInstanceValid(thing) && Dist(thing.GlobalPosition - P.GlobalPosition) > Mathf.Max(arrive + .4f, 2.6f))
            await MoveTo(() => IsInstanceValid(thing) ? thing.GlobalPosition : P.GlobalPosition, arrive, 8f, shortcut: false, label: label, report: false);
        // every await below may free the thing (a pad that unloads the dungeon when stepped on, a node gathered by a pet): it is checked
        // after each one (round 14: ObjectDisposedException on the exit pad ended the dungeon phase)
        if (!IsInstanceValid(thing) || (done != null && done())) return done == null || done();
        var standAt = P.GlobalPosition;
        for (int k = 0; k < 4; k++)
        {
            if (!IsInstanceValid(thing)) return done == null || done();
            // the reticle's ray onto the thing's own middle (its mesh bounds), a few passes as the camera settles: aiming over a low node
            // let the ray land on a berry bush behind it (round 2, shot 0123)
            var aim = AimPoint(thing);
            for (int i = 0; i < 40; i++) { if (TurnToward(aim, .5f) < .02f) break; await Wait(.03f); }   // until faced (turns are rate-capped)
            for (int i = 0; i < 3; i++) { LookAtPoint(aim); await Wait(.08f); }
            // a person: the view along the hero's own line to them (the over-the-shoulder crosshair left the camera 12 degrees off the
            // merchant in a crowd of eight, and another villager won the focus; round 24)
            if (thing is Npc && IsInstanceValid(thing)) { var fl = thing.GlobalPosition - P.GlobalPosition; for (int i = 0; i < 90; i++) { if (TurnTo(Util.YawTo(fl.X, fl.Z), 10f) < .02f) break; await Frame(); } await Wait(.05f); }
            if (!IsInstanceValid(thing)) return done == null || done();
            var foc = InteractFocus.Current;
            bool mine = foc != null && IsInstanceValid(foc) && (foc == thing || thing.IsAncestorOf(foc) || foc.IsAncestorOf(thing));
            if (mine)
            {
                string prompt = (thing as IInteractable)?.Prompt ?? "";
                await TapA(Inputs.Use);
                bool ok = done == null || await Until(done, 3f);
                SetPitch(-.25f);
                if (!ok) Issue("medium", "interact_no_effect", $"Interact on {label} ({prompt}) did nothing visible within 3 s", shotOk: true);
                return ok;
            }
            // not picked: a step closer (or around it) and try again; never walked out of reach (back to where it began if so)
            await StepToward(thing.GlobalPosition, k % 2 == 0 ? .5f : .3f, k >= 2);
            if (!IsInstanceValid(thing)) return done == null || done();
            if (Dist(thing.GlobalPosition - P.GlobalPosition) > 3f && Dist(thing.GlobalPosition - standAt) <= 3f) await Hop(standAt + Vector3.Up * .2f, $"back in reach of {label}");
        }
        SetPitch(-.25f);
        if (!IsInstanceValid(thing)) return done == null || done();
        float far = Dist(thing.GlobalPosition - P.GlobalPosition);
        if (far > 3.4f)   // (InteractFocus range, data default 3.4 m)
        {   // out of Interact's reach: not a focus miss, and not used from where a player could not use it
            Issue("medium", "interact_out_of_reach", $"could not get within reach of {label} ({far:0.0} m away after walking and a short-cut)", shotOk: true);
            return false;
        }
        Issue("medium", "interact_focus_miss", $"standing at {label} ({Flat(thing.GlobalPosition - P.GlobalPosition):0.0} m), facing it, Interact never picked it (focus: {(InteractFocus.Current is Npc fnpc ? fnpc.NpcName : InteractFocus.Current is { } fn ? $"{fn.GetType().Name} {fn.Name}" : "nothing")}); used it directly. {InteractFocus.Explain(P, thing)}", shotOk: true);
        if (thing is IInteractable it && it.CanInteract) { it.Interact(); return done == null || await Until(done, 3f); }
        return false;
    }

    /// <summary>A free spot to stand within 2 m of a thing (rings of 0.9 / 1.3 / 1.8 m, 12 headings): floor under it near the thing's
    /// height, room for the hero's body, and a clear line to the thing. Null when there is none.</summary>
    Vector3? StandSpot(Node3D thing)
    {
        var space = P.GetWorld3D().DirectSpaceState; var at = thing.GlobalPosition;
        var ex = new Godot.Collections.Array<Rid> { P.GetRid() };
        var body = new CapsuleShape3D { Radius = .35f, Height = 1.6f };
        int start = Rng.Next(12);
        foreach (float r in new[] { 1.3f, .9f, 1.8f })
            for (int i = 0; i < 12; i++)
            {
                float a = (start + i) * Mathf.Tau / 12f; var xz = at + new Vector3(Mathf.Cos(a) * r, 0, Mathf.Sin(a) * r);
                var dq = PhysicsRayQueryParameters3D.Create(xz + Vector3.Up * 2.5f, xz + Vector3.Down * 3f, 1, ex);
                var g = space.IntersectRay(dq); if (g.Count == 0) continue;
                var floor = (Vector3)g["position"]; if (Mathf.Abs(floor.Y - at.Y) > 1.6f) continue;
                if (!Dungeon.Active && Lands.WaterAt(floor.X, floor.Z) > floor.Y + .3f) continue;
                var sq = new PhysicsShapeQueryParameters3D { Shape = body, Transform = new Transform3D(Basis.Identity, floor + Vector3.Up * 1.05f), Exclude = ex };
                if (space.IntersectShape(sq, 1).Count > 0) continue;
                var lq = PhysicsRayQueryParameters3D.Create(floor + Vector3.Up * 1.3f, at + Vector3.Up * .5f, 1, ex);
                var lh = space.IntersectRay(lq);
                if (lh.Count > 0)
                {
                    bool own = false; for (Node? n = lh["collider"].As<GodotObject>() as Node; n != null && !own; n = n.GetParent()) own = n == thing;
                    if (!own && ((Vector3)lh["position"]).DistanceTo(at + Vector3.Up * .5f) > .5f) continue;
                }
                return floor + Vector3.Up * .15f;
            }
        return null;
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

    /// <summary>A villager whose body is within 'len' metres straight ahead (knee or chest ray along the view's heading), or null.</summary>
    Npc? NpcAhead(float len)
    {
        var space = P.GetWorld3D().DirectSpaceState; var fwd = new Vector3(-Mathf.Sin(Yaw), 0, -Mathf.Cos(Yaw));
        var ex = new Godot.Collections.Array<Rid> { P.GetRid() };
        foreach (float h in new[] { .5f, 1.1f })
        {
            var q = PhysicsRayQueryParameters3D.Create(P.GlobalPosition + Vector3.Up * h, P.GlobalPosition + Vector3.Up * h + fwd * len, uint.MaxValue, ex);
            var hit = space.IntersectRay(q); if (hit.Count == 0) continue;
            for (Node? n = hit["collider"].AsGodotObject() as Node; n != null; n = n.GetParent()) if (n is Npc npc) return npc;
        }
        return null;
    }

    // ---------------------------------------------------------------- finding targets
    public IEnumerable<Enemy> Foes(float within = 80f, Func<Enemy, bool>? f = null)
    {
        if (!HasHero) yield break; var me = P.GlobalPosition;
        foreach (var e in Enemy.All)
        {
            // a foe at 0 hp or below that is not dead: its kill was already paid (Enemy.Die ran) and its state was then set back to alive
            // (thorns killing it during its own strike; the strike's end sets Recover). Noted once each, never chosen as a target.
            if (IsInstanceValid(e) && !e.Dead && e.Hp <= 0 && e.Active && _zeroHp.Add(e.GetInstanceId()))
                Issue("medium", "foe_alive_at_zero_hp", $"{e.Def.N} stands at {e.Hp:0}/{e.MaxHp:0} hp but is not dead (its kill already counted; set back to alive after dying, e.g. by thorns during its own strike)", shotOk: true);
            if (IsInstanceValid(e) && !e.IsQueuedForDeletion() && e.IsInsideTree() && !e.Dead && e.Hp > 0 && e.Active && e.Visible && !e.Def.Flee && (f == null || f(e)) && e.GlobalPosition.DistanceTo(me) < within) yield return e;
        }
    }
    readonly HashSet<ulong> _zeroHp = new();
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
    /// <summary>The length of the walk to a goal: the block way's length when one is found (towns, hills), else the straight distance x1.4.
    /// Null way length for a goal too far for way finding (a long trip: MoveTo short-cuts those).</summary>
    public async Task<(float len, bool found)> WayLength(Vector3 goal, int maxNodes = 20000)
    {
        float flat = Flat(goal - P.GlobalPosition);
        if (Dungeon.Active || flat < 5f || flat > 120f) return (flat * 1.4f, false);
        var way = await BlockPath(P.GlobalPosition, goal, 1.2f, maxNodes);
        if (way == null || way.Count == 0) return (flat * 1.4f, false);
        float len = 0; var pv = P.GlobalPosition; foreach (var w in way) { len += Flat(w - pv); pv = w; }
        return (len, true);
    }
    /// <summary>Seconds for a walk of 'len' metres: about 4 m/s, half again for corners and steps, plus 6 s; at least 'min'.</summary>
    // (+9 s: room for one stuck turn and its re-plan, ~5 s; round 20: a chest 23 m off after 16 s, 4 s of it held at the way's first turn)
    public static float WalkBudget(float len, float min = 8f) => Mathf.Max(min, len / 4f * 1.5f + 9f);

    /// <summary>Open ground (OpenGround) that the hero can walk to: up to 4 candidates, the first with a block way wins, its budget from
    /// the way's length. None walkable: a short-cut next to the last one (logged), so the phase still gets its open ground (round 15:
    /// "open ground", "open ground to ride", "a place to die" timed out 9-22 m short on spots with no way there).</summary>
    public async Task<(Vector3 spot, float budget)> WalkableOpenGround(float cx, float cz, float r0, string label)
    {
        Vector3 spot = P.GlobalPosition;
        for (int i = 0; i < 4; i++)
        {
            spot = OpenGround(cx, cz, r0 + i * 15f);
            float flat = Flat(spot - P.GlobalPosition);
            if (flat > 140f) return (spot, 40f);   // a long trip: MoveTo short-cuts it
            var (len, found) = await WayLength(spot);
            // a long way there (round 18: 70+ m to "a place to die", 40 s of a 54 s phase): a short-cut, as a player would ride
            if (found && len > 60f) { await Hop(spot, $"{label}: {len:0} m of walking"); return (spot, 8f); }
            if (found || flat < 5f) return (spot, Mathf.Clamp(WalkBudget(len), 8f, Mathf.Max(8f, Left * .35f)));
        }
        Timeline($"{label}: no block way to 4 open-ground spots; short-cut next to the last one");
        await Hop(spot, $"{label}: no walkable open ground found");
        return (spot, 8f);
    }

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
