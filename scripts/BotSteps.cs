using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;

namespace TwinRealms;

/// <summary>
/// Bot checks for walking speed and block steps (tools/run.ps1 bot steps): run / sprint / sneak speeds with the clip and its playback rate,
/// the hero walking up a 3-block staircase and down again without jumping or falling, a roll up a step, monsters chasing up the stairs.
/// </summary>
public partial class Bot
{
    async Task StepChecks()
    {
        var bw = BlockWorld.I; Check("block world for steps", bw != null && BlockWorld.Enabled); if (bw == null) return;
        if (Dungeon.Active) Dungeon.Leave(false);
        void FacePlusZ() { if (P.Rig != null) P.Rig.Rotation = new Vector3(P.Rig.Rotation.X, Mathf.Pi, 0); }
        string Gait() => P.Av is { } av ? $"{av.GaitNow} x{av.GaitRate:0.00} (strides walk {av.StrideOf("walk"):0.00} run {av.StrideOf("run"):0.00} sprint {av.StrideOf("sprint"):0.00} m/s)" : "no avatar";

        // ---- speeds on a flat runway (built below, beside the stairs)
        Vector3 runStart = default;
        async Task<float> Speed(string what, bool sprint)
        {
            Heal(); P.Teleport(runStart, 0f); FacePlusZ(); await Wait(.6f);
            Press(Inputs.Forward, true); if (sprint) Press(Inputs.Sprint, true); await Wait(1f);
            var p0 = P.GlobalPosition; string g0 = Gait();
            // feet: the lower foot is the planted one; its world speed is the slide (0 = the legs match the ground), its speed against the
            // body is what the clip covers at this rate (the true stride = that / the rate)
            var sk = P.Av?.Skel; int fl = sk?.FindBone("foot_l") ?? -1, fr = sk?.FindBone("foot_r") ?? -1;
            float slide = 0, rel = 0, rateSum = 0; int n = 0, prevFoot = -1; Vector3 prevF = default, prevR = default; ulong tu = Time.GetTicksUsec(), start = tu;
            while (Time.GetTicksUsec() - start < 1_500_000)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (sk == null || fl < 0 || fr < 0) continue;
                ulong now = Time.GetTicksUsec(); float fdt = (now - tu) / 1e6f; tu = now; if (fdt <= 0) continue;
                var sg = sk.GlobalTransform; var la = (sg * sk.GetBoneGlobalPose(fl)).Origin; var ra = (sg * sk.GetBoneGlobalPose(fr)).Origin;
                int foot = la.Y < ra.Y ? 0 : 1; var f = foot == 0 ? la : ra; var body = P.GetGlobalTransformInterpolated().Origin; var r = f - body;
                // (the hero runs along +Z: a planted foot moves back against the body, -Z)
                if (foot == prevFoot && Mathf.Abs(la.Y - ra.Y) > .04f && r.Z - prevR.Z < 0)
                { slide += (f.Z - prevF.Z) / fdt; rel += -(r.Z - prevR.Z) / fdt; rateSum += P.Av!.GaitRate; n++; }
                prevFoot = foot; prevF = f; prevR = r;
            }
            var p1 = P.GlobalPosition; string g1 = Gait();
            if (P.GetLastSlideCollision() is { } hit && hit.GetCollider() is Node hn) Say($"SPEED {what}: last bump {hn.Name} ({hn.GetType().Name}) at {hit.GetPosition()}, hero {p1}, st {P.St:0}");
            Press(Inputs.Sprint, false); Press(Inputs.Forward, false); await Wait(.4f);
            float s = new Vector2(p1.X - p0.X, p1.Z - p0.Z).Length() / 1.5f;
            if (n > 0) { slide /= n; rel /= n; rateSum /= n; }
            Say($"SPEED {what}: {s:0.00} m/s, clip {g0} -> {g1}; planted foot slides {slide:0.00} m/s, the clip covers {rel:0.00} m/s at x{rateSum:0.00} (true stride {rel / Mathf.Max(.01f, rateSum):0.00} m/s at x1), {n} frames");
            return s;
        }
        // ---- a staircase: flat, up 1-2-3 blocks, down 2-1, flat (each step 2 blocks deep), cut into the ground along +Z
        var spot = World.OnGround(-60, -112, .8f); P.Teleport(spot, 0f); Heal();
        if (!await BlocksReady()) { Check("blocks load for the staircase", false); return; }
        var a = bw.Area!; int bx = Blocks.Cell(spot.X), bz = Blocks.Cell(spot.Z), y0 = TopOf(a, bx, bz);
        int H(int dz) => dz switch { >= 6 and < 8 => 1, >= 8 and < 10 => 2, >= 10 and < 15 => 3, >= 15 and < 17 => 2, >= 17 and < 19 => 1, _ => 0 };
        for (int z = bz - 2; z <= bz + 27; z++)
            for (int x = bx - 3; x <= bx + 3; x++)
                for (int y = y0 - 2; y <= y0 + 7; y++)
                    bw.Change(x, y, z, y <= y0 + H(z - bz) ? Blocks.Stone : (byte)0);
        // the runway: flat stone 5 wide, 70 long, 10 blocks to the side
        // (up in the air, 20 blocks over the ground: no trees or wandering monsters in the way)
        for (int z = bz - 2; z <= bz + 70; z++)
            for (int x = bx + 8; x <= bx + 12; x++)
                for (int y = y0 + 20; y <= y0 + 24; y++)
                    bw.Change(x, y, z, y == y0 + 20 ? Blocks.Stone : (byte)0);
        await Wait(1f);
        runStart = Blocks.W(bx + 10.5f, y0 + 21.05f, bz + .5f);
        float run = await Speed("run", false), spr = await Speed("sprint", true);
        Press(Inputs.Sneak, true); await Wait(.05f); Press(Inputs.Sneak, false); await Wait(.1f);
        float snk = P.Sneaking ? await Speed("sneak", false) : -1; if (P.Sneaking) { Press(Inputs.Sneak, true); await Wait(.05f); Press(Inputs.Sneak, false); }
        Check("run speed near the file's", run > Feel.Run * .9f, $"{run:0.0} m/s (run {Feel.Run}, sprint {Feel.Sprint}, sneak {snk:0.0})");
        Check("sprint is faster than the run", spr > run * 1.2f, $"{spr:0.0} vs {run:0.0} m/s");
        float floorY = (y0 + 1) * Blocks.Size;
        // the wild monsters around (a goblin camp near the stairs killed the level-1 bot hero once): out of the way for these checks
        void ClearFoes() { foreach (var nd in GetTree().GetNodesInGroup("enemies")) if (nd is Enemy fe && fe.GlobalPosition.DistanceTo(Blocks.W(bx, y0, bz + 10)) < 60f) fe.QueueFree(); }
        Say($"STAIRS at block {bx},{y0},{bz}: floor {floorY:0.00} m, top {floorY + 3 * Blocks.Size:0.00} m");

        async Task<(float maxY, float endY, float endZ, int air, int fallClip, float secs)> Walk(bool shots)
        {
            ClearFoes(); P.Teleport(Blocks.W(bx + .5f, y0 + 1.05f, bz + 1.5f), 0f); FacePlusZ(); Heal(); await Wait(.6f);
            float maxY = -1e9f; int air = 0, fall = 0; ulong t0 = Time.GetTicksMsec(); bool s1 = false, s2 = false, s3 = false;
            var trace = new System.Text.StringBuilder();
            Press(Inputs.Forward, true);
            for (int i = 0; i < 160 && P.GlobalPosition.Z < (bz + 23) * Blocks.Size; i++)
            {
                await Wait(.05f); Heal(); var p = P.GlobalPosition; maxY = Mathf.Max(maxY, p.Y);
                if (!P.IsOnFloor()) air++;
                if (P.AvClip == Avatar.Clip("fall")) fall++;
                if (i % 2 == 0) trace.Append($" {p.Z - bz * Blocks.Size:0.0}:{p.Y - floorY:0.00}{(P.IsOnFloor() ? "" : "^")}");
                if (shots && !s1 && p.Z > (bz + 7.3f) * Blocks.Size) { s1 = true; await Shot("50_steps_climbing"); }
                if (shots && !s2 && p.Z > (bz + 10.6f) * Blocks.Size) { s2 = true; await Shot("51_steps_top"); }
                if (shots && !s3 && p.Z > (bz + 15.3f) * Blocks.Size) { s3 = true; await Shot("52_steps_down"); }
            }
            Press(Inputs.Forward, false); float secs = (Time.GetTicksMsec() - t0) / 1000f; await Wait(.3f);
            if (!shots) Say("STAIR TRACE (z:feet above floor, ^ = not on floor):" + trace);
            return (maxY, P.GlobalPosition.Y, P.GlobalPosition.Z, air, fall, secs);
        }
        var w = await Walk(false);
        Check("the hero walks up a 3-block staircase without jumping", w.maxY >= floorY + 3 * Blocks.Size - .06f, $"highest feet {w.maxY - floorY:0.00} m above the floor");
        Check("and down the other side", w.endZ >= (bz + 21) * Blocks.Size && Mathf.Abs(w.endY - floorY) < .1f, $"ended {w.endZ - bz * Blocks.Size:0.0} m along, feet {w.endY - floorY:0.00} m, {w.secs:0.0} s");
        Check("no falling on the stairs (floor kept, no fall clip)", w.air <= 12 && w.fallClip == 0, $"{w.air} samples off the floor, {w.fallClip} with the fall clip");
        await Walk(true);

        // a dodge roll steps up too
        ClearFoes(); P.Teleport(Blocks.W(bx + .5f, y0 + 1.05f, bz + 4.2f), 0f); FacePlusZ(); Heal(); await Wait(.6f);
        Press(Inputs.Forward, true); await Wait(.15f); Press(Inputs.Roll, true); await Wait(.1f); Press(Inputs.Roll, false); await Wait(.9f); Press(Inputs.Forward, false); await Wait(.3f);
        Check("a dodge roll goes up a step", P.GlobalPosition.Y >= floorY + Blocks.Size - .06f, $"feet {P.GlobalPosition.Y - floorY:0.00} m above the floor at {P.GlobalPosition.Z - bz * Blocks.Size:0.0} m");

        // ---- monsters chase the hero up the stairs
        foreach (var type in new[] { "goblin", "wolf" })
        {
            ClearFoes(); P.Teleport(Blocks.W(bx + .5f, y0 + 4.05f, bz + 14f), 0f); Heal(); await Wait(.3f);
            var e = new Enemy { Type = type, Level = 1, AnyRealm = true, NoLeash = true, Position = Blocks.W(bx + .5f, y0 + 1.1f, bz + 1.5f) }; Game.Root!.AddChild(e);
            await Wait(.3f); e.Wake();
            float my = -1e9f; float t = 0; bool shot = false;
            while (t < 9f && IsInstanceValid(e) && !e.Dead)
            {
                await Wait(.1f); t += .1f; Heal(); my = Mathf.Max(my, e.GlobalPosition.Y);
                if (!shot && e.GlobalPosition.Y > floorY + 1.5f) { shot = true; FreeLook(e); await Shot("53_steps_monster_" + type); P.Rig!.Camera.Current = true; if (IsInstanceValid(e)) my = Mathf.Max(my, e.GlobalPosition.Y); }
                if (e.GlobalPosition.Y >= floorY + 3 * Blocks.Size - .1f) break;
            }
            Check($"a {type} chases up the 3-block stairs", my >= floorY + 3 * Blocks.Size - .1f, $"highest {my - floorY:0.00} m above the floor in {t:0.0} s, at {(IsInstanceValid(e) ? e.GlobalPosition.Z - bz * Blocks.Size : 0):0.0} m{(IsInstanceValid(e) && e.Dead ? ", it died" : !IsInstanceValid(e) ? ", it was freed" : "")}");
            if (IsInstanceValid(e)) e.QueueFree();
            await Wait(.2f);
        }
        _freeCam?.QueueFree(); _freeCam = null;
    }
    Camera3D? _freeCam;
    /// <summary>A side view of a body on the stairs.</summary>
    void FreeLook(Node3D n)
    {
        _freeCam ??= new Camera3D { Fov = 60f }; if (_freeCam.GetParent() == null) Game.Root!.AddChild(_freeCam);
        _freeCam.GlobalPosition = n.GlobalPosition + new Vector3(7f, 2.5f, 0); _freeCam.LookAt(n.GlobalPosition + Vector3.Up, Vector3.Up); _freeCam.Current = true;
    }
}
