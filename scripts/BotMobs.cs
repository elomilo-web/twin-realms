using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace TwinRealms;

/// <summary>
/// Bot checks for monsters on the block world (tools/run.ps1 bot mobs): chasing and wandering across real block ground at Oakhaven and in
/// the wilds (how many get stuck: wanting to walk but not moving for 2 s or more), and how often their blows land on a hero in front of them
/// (standing, side-stepping, one block up).
/// </summary>
public partial class Bot
{
    sealed class MobTrack { public Enemy E = null!; public string Type = ""; public readonly Queue<Vector3> Past = new(); public float Stuck, StuckRun, StuckMax, Reached = -1; public Vector3 StuckAt; public string Diag = ""; }

    async Task MobChecks()
    {
        var bw = BlockWorld.I; Check("block world for monsters", bw != null && BlockWorld.Enabled); if (bw == null) return;
        if (Dungeon.Active) Dungeon.Leave(false);
        Enemy.BotOld = Array.Exists(OS.GetCmdlineUserArgs(), a => a == "--mob-old"); if (Enemy.BotOld) Say("MOBS: --mob-old, monster way-finding and blow assist off (as before 2026-12-04)");
        try { await MobRuns(bw); } finally { Enemy.BotOld = false; }
    }
    async Task MobRuns(BlockWorld bw)
    {
        string[] chasers = { "goblin", "wolf", "orcWarrior", "bear", "skeleton", "bandit", "giantSpider", "boar", "brute", "golem", "slime", "yeti" };
        var sites = new (string name, float x, float z)[] { ("oakhaven", 6, 14), ("oakhaven-b", -18, -10), ("wilds-a", 90, 140), ("wilds-b", -140, -40), ("wilds-c", 150, 60), ("wilds-d", -60, 210) };
        int stuckChase = 0, allChase = 0, reached = 0, stuckWander = 0, allWander = 0;
        void ClearAround(Vector3 c, float r) { foreach (var nd in GetTree().GetNodesInGroup("enemies")) if (nd is Enemy fe && fe.GlobalPosition.DistanceTo(c) < r) fe.QueueFree(); }
        var rng = new RandomNumberGenerator { Seed = 1234 };

        // samples every .25 s: a monster wanting to walk (MoveWant over .6 m/s) that moved under .3 m in the last second is stuck for that sample
        void Sample(List<MobTrack> ts, float t, bool chase)
        {
            foreach (var m in ts)
            {
                if (!IsInstanceValid(m.E) || m.E.Dead) continue;
                var p = m.E.GlobalPosition; m.Past.Enqueue(p); if (m.Past.Count > 5) m.Past.Dequeue();
                var w = m.E.MoveWant; w.Y = 0; var old = m.Past.Peek(); float moved = new Vector2(p.X - old.X, p.Z - old.Z).Length();
                if (chase && m.Reached < 0 && P.GlobalPosition.DistanceTo(p) < m.E.Def.Reach + 1f) m.Reached = t;
                // (not counted: pressed against another monster, or already at the hero: that is a crowd, not a lost way)
                bool crowd = P.GlobalPosition.DistanceTo(p) < m.E.Def.Reach + 1.5f;
                foreach (var o in ts) if (o != m && IsInstanceValid(o.E) && !o.E.Dead && o.E.GlobalPosition.DistanceTo(p) < m.E.Def.R + o.E.Def.R + .5f) crowd = true;
                if (m.Past.Count >= 5 && w.Length() > .6f && moved < .3f && !crowd)
                {
                    m.Stuck += .25f; m.StuckRun += .25f;
                    if (m.StuckRun > m.StuckMax) { m.StuckMax = m.StuckRun; m.StuckAt = p; }
                    if (m.StuckRun >= 2f && m.Diag == "")
                    {
                        var wd = w.Normalized(); var ahead = p + wd * (m.E.Def.R + .3f); string hs = "";
                        if (bw.Area is { } ar) for (int y = Blocks.Cell(p.Y + .05f) - 1; y <= Blocks.Cell(p.Y + .05f) + 3; y++) { byte b = ar.Get(Blocks.Cell(ahead.X), y, Blocks.Cell(ahead.Z)); hs += b == 0 ? "." : b == 255 ? "?" : Blocks.Def(b).Solid ? "#" : "~"; }
                        var col = m.E.GetLastSlideCollision()?.GetCollider() as Node;
                        m.Diag = $" [{m.E.StateName} floor {m.E.IsOnFloor()} v {m.E.Velocity.X:0.0},{m.E.Velocity.Y:0.0},{m.E.Velocity.Z:0.0} want {w.X:0.0},{w.Z:0.0} ahead {hs} feet {p.Y:0.00} hit {col?.Name ?? "-"}]";
                    }
                }
                else m.StuckRun = 0;
            }
        }
        string Line(MobTrack m)
        {
            var a = bw.Area; var p = m.StuckAt; string blk = "";
            if (a != null && m.StuckMax >= 2f)
            {   // what is around where it got stuck: the column heights of the 3x3 cells (relative to its feet)
                int fy = Blocks.Cell(p.Y + .05f); var hs = new List<string>();
                for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++)
                {
                    int cx = Blocks.Cell(p.X) + dx, cz = Blocks.Cell(p.Z) + dz, top = fy - 1;
                    for (int y = fy - 1; y <= fy + 4; y++) { byte b = a.Get(cx, y, cz); if (b != 0 && b != 255 && Blocks.Def(b).Solid) top = y; }
                    hs.Add((top - fy + 1).ToString());
                }
                blk = $" around[{string.Join(",", hs)}]";
            }
            return $"{m.Type}:{(m.Reached >= 0 ? $"in {m.Reached:0.0}s" : "never")}/stuck {m.StuckMax:0.0}s{(m.StuckMax >= 2 ? $" at {p.X:0.0},{p.Y:0.0},{p.Z:0.0}{blk}{m.Diag}" : "")}";
        }

        foreach (var (name, sx, sz) in sites)
        {
            var c = World.OnGround(sx, sz, .8f); P.Teleport(c, 0f); Heal(); Enemy.Calm = false;
            if (!await BlocksReady()) { Say($"MOBS {name}: blocks did not load"); continue; }
            ClearAround(c, 60f); await Wait(.3f);
            // ---- chase: a ring of monsters 10-20 m out run at a hero standing still, then at the hero 16 m further on
            var ts = new List<MobTrack>();
            for (int i = 0; i < chasers.Length; i++)
            {
                float a = i * Mathf.Tau / chasers.Length + rng.RandfRange(-.2f, .2f), d = rng.RandfRange(10f, 20f);
                var at = World.OnGround(c.X + Mathf.Cos(a) * d, c.Z + Mathf.Sin(a) * d, .3f);
                var e = new Enemy { Type = chasers[i], Level = 1, AnyRealm = true, NoLeash = true, Position = at }; Game.Root!.AddChild(e);
                ts.Add(new MobTrack { E = e, Type = chasers[i] });
            }
            await Wait(.4f); foreach (var m in ts) if (IsInstanceValid(m.E)) m.E.Wake();
            float t = 0;
            for (; t < 12f; t += .25f) { Heal(); Sample(ts, t, true); await Wait(.25f); }
            var c2 = World.OnGround(c.X + 16f, c.Z - 6f, .8f); P.Teleport(c2, 0f); foreach (var m in ts) { m.Past.Clear(); m.StuckRun = 0; m.Reached = -1; }
            for (t = 0; t < 10f; t += .25f) { Heal(); Sample(ts, t, true); await Wait(.25f); }
            int st = ts.Count(m => m.StuckMax >= 2f), rc = ts.Count(m => m.Reached >= 0); stuckChase += st; allChase += ts.Count; reached += rc;
            Say($"MOBS CHASE {name}: {st}/{ts.Count} stuck 2 s+, {rc} reached the hero the second time | " + string.Join(" | ", ts.Select(Line)));
            foreach (var m in ts) if (IsInstanceValid(m.E)) m.E.QueueFree();
            await Wait(.3f);

            // ---- wander: calm monsters amble about their homes for 20 s
            Enemy.Calm = true; ts.Clear();
            for (int i = 0; i < 8; i++)
            {
                float a = i * Mathf.Tau / 8, d = rng.RandfRange(6f, 16f);
                var at = World.OnGround(c.X + Mathf.Cos(a) * d, c.Z + Mathf.Sin(a) * d, .3f);
                var e = new Enemy { Type = chasers[i % chasers.Length], Level = 1, AnyRealm = true, NoLeash = true, Position = at }; Game.Root!.AddChild(e);
                ts.Add(new MobTrack { E = e, Type = chasers[i % chasers.Length] });
            }
            for (t = 0; t < 20f; t += .25f) { Heal(); Sample(ts, t, false); await Wait(.25f); }
            st = ts.Count(m => m.StuckMax >= 2f); stuckWander += st; allWander += ts.Count;
            Say($"MOBS WANDER {name}: {st}/{ts.Count} stuck 2 s+ | " + string.Join(" | ", ts.Where(m => m.StuckMax >= 1f).Select(Line)));
            foreach (var m in ts) if (IsInstanceValid(m.E)) m.E.QueueFree();
            Enemy.Calm = false; await Wait(.3f);
        }
        Say($"MOBS STUCK TOTAL: chase {stuckChase}/{allChase} stuck, {reached}/{allChase} reached; wander {stuckWander}/{allWander} stuck");
        Check("monsters chasing over blocks rarely get stuck", stuckChase * 8 <= allChase, $"{stuckChase}/{allChase}");
        Check("wandering monsters rarely get stuck", stuckWander * 8 <= allWander, $"{stuckWander}/{allWander}");

        // ---- blows: a flat stone floor in the air (no trees, no other monsters), the hero standing, side-stepping, one block up
        {
            var spot = World.OnGround(-60, -112, .8f); P.Teleport(spot, 0f); Heal();
            if (!await BlocksReady()) { Check("blocks load for the blow tests", false); return; }
            var a = bw.Area!; int bx = Blocks.Cell(spot.X), bz = Blocks.Cell(spot.Z), y0 = TopOf(a, bx, bz) + 24;
            for (int z = bz - 12; z <= bz + 12; z++) for (int x = bx - 12; x <= bx + 12; x++) for (int y = y0; y <= y0 + 5; y++)
                        bw.Change(x, y, z, y == y0 ? Blocks.Stone : (byte)0);
            await Wait(1f);
            var center = Blocks.W(bx + .5f, y0 + 1.05f, bz + .5f);
            string[] hitters = { "goblin", "wolf", "orcWarrior", "bear", "skeleton", "bandit", "giantSpider", "boar", "brute", "slime" };
            int totB = 0, totH = 0;
            foreach (var mode in new[] { "stand", "sidestep", "roll", "ledge" })
            {
                // the ledge: a 3x3 pad one block high where the hero stands
                for (int z = bz - 1; z <= bz + 1; z++) for (int x = bx - 1; x <= bx + 1; x++) bw.Change(x, y0 + 1, z, mode == "ledge" ? Blocks.Stone : (byte)0);
                await Wait(.3f);
                int mb = 0, mh = 0; var per = new List<string>();
                foreach (var type in hitters)
                {
                    ClearAround(center, 40f); var heroAt = center + (mode == "ledge" ? Vector3.Up * Blocks.Size : Vector3.Zero);
                    P.Teleport(heroAt, 0f); Heal(); await Wait(.3f);
                    var e = new Enemy { Type = type, Level = 1, AnyRealm = true, NoLeash = true, Position = center + new Vector3(0, .1f, -6f) }; Game.Root!.AddChild(e);
                    await Wait(.3f); e.Wake();
                    int b0 = Enemy.StrikesBegun, h0 = Enemy.StrikesHit; float tt = 0; bool left = false, rolled = false; float near = 99f; int d0 = Enemy.StrikesDodged;
                    while (tt < 7f && IsInstanceValid(e) && !e.Dead)
                    {
                        if (mode == "sidestep" && (int)(tt / .7f) % 2 == 0 != left) { left = !left; Press(Inputs.Left, left); Press(Inputs.Right, !left); }
                        if (mode == "roll" && e.StateName == "Wind" && !rolled)
                        {   // roll sideways as the wind-up shows (a fair, not perfect, read of the telegraph)
                            rolled = true; await Wait(.12f); tt += .12f; left = !left; Press(left ? Inputs.Left : Inputs.Right, true); Press(Inputs.Roll, true); await Wait(.08f); Press(Inputs.Roll, false); await Wait(.5f); Press(Inputs.Left, false); Press(Inputs.Right, false); tt += .58f;
                        }
                        if (mode == "roll" && e.StateName != "Wind" && e.StateName != "Strike") rolled = false;
                        Heal(); near = Mathf.Min(near, e.GlobalPosition.DistanceTo(P.GlobalPosition));
                        await Wait(.1f); tt += .1f;
                        if (mode is "stand" or "ledge" && P.GlobalPosition.DistanceTo(heroAt) > 1.5f) { P.Teleport(heroAt, 0f); } else if (P.GlobalPosition.DistanceTo(heroAt) > 4f && !P.Rolling) { P.Teleport(heroAt, 0f); }   // knocked away: back to the mark
                    }
                    Press(Inputs.Left, false); Press(Inputs.Right, false);
                    int db = Enemy.StrikesBegun - b0, dh = Enemy.StrikesHit - h0; mb += db; mh += dh; per.Add($"{type} {dh}/{db}{(mode == "roll" ? $" dodged {Enemy.StrikesDodged - d0}" : "")} (closest {near:0.0})");
                    if (IsInstanceValid(e)) e.QueueFree(); await Wait(.2f);
                }
                totB += mb; totH += mh;
                Say($"MOBS BLOWS {mode}: {mh}/{mb} landed | " + string.Join(", ", per));
                if (mode == "roll") Check("rolling as the wind-up shows avoids most blows", mh <= mb * .5f, $"{mh}/{mb} landed"); else if (mode != "sidestep") Check($"monster blows land on a hero in front ({mode})", mb > 0 && mh >= mb * .75f, $"{mh}/{mb}");
            }
            for (int z = bz - 1; z <= bz + 1; z++) for (int x = bx - 1; x <= bx + 1; x++) bw.Change(x, y0 + 1, z, 0);
            Say($"MOBS BLOWS TOTAL: {totH}/{totB} landed");
        }
    }
}
