using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// The hero in water (F-20) and in a boat (F-21).
/// Swimming: in water deeper than the hero's chest the body floats with the head just above the surface; Jump swims up (and climbs out
/// onto a bank), Dive (Ctrl, or Roll: the pad's B / Circle) swims down; let go and the hero floats back up. Breath (12 s) drains while the head
/// is under, refills at the surface; empty breath drowns (8% of max health a second). The body lies forward while swimming along
/// (a procedural breaststroke, AvatarSwim.cs) and treads water upright when still. Water blocks and the smooth lakes both count (Water.cs).
/// Boats: BoardBoat / BoatRide / LeaveBoat; placing one from the pack's boats with Interact while looking at open water.
/// </summary>
public partial class Player
{
    public const float MaxBreath = 12f;
    public float Breath = MaxBreath;
    /// <summary>Swimming (not standing on the bed), and the head under the surface.</summary>
    public bool Swimming, HeadUnder;
    float _drownT, _swimPh, _swimTilt;
    public Boat? InBoat;

    bool SwimMove(float dt, ref Vector3 v)
    {
        Swimming = false; HeadUnder = false;
        if (InBoat != null) { BreathTick(dt); return false; }
        var p = GlobalPosition;
        float? s = Water.SurfaceAt(p + Vector3.Up * .9f);
        bool inW = s != null && p.Y + .9f < s.Value;
        if (inW && !_wasWater) Sfx.Play("splash", .8f, 1f);
        _wasWater = inW;
        if (!inW) { BreathTick(dt); return false; }
        float surf = s!.Value, depth = surf - p.Y; const float Float = 1.35f;
        HeadUnder = p.Y + 1.55f < surf;
        bool cap = InPlay || DevSwim != 0;   // (InPlay: the autoplay bot's keys count too; with the mouse test alone it could neither dive nor climb out)
        bool up = (cap && Input.IsActionPressed(Inputs.Jump)) || DevSwim > 0, down = (cap && (Input.IsActionPressed(Inputs.Dive) || Input.IsActionPressed(Inputs.Roll))) || DevSwim < 0;
        if (depth > 1.05f && (!IsOnFloor() || depth > Float || down))
        {
            Swimming = true;
            if (!IsOnFloor()) v.Y += _gravity * dt;   // the water holds us up: undo this frame's gravity
            float target = down ? -2.6f : up ? (depth > Float + .2f ? 3f : 0f) : Mathf.Clamp((depth - Float) * 2.5f, -1.5f, 1.2f);
            if (!down && !up && Mathf.Abs(depth - Float) < .3f) target += Mathf.Sin(_idleT * 2.1f) * .12f;   // bobbing at the surface
            v.Y = Mathf.MoveToward(v.Y, target, 10f * dt);
            if (up && !HeadUnder && IsOnWall()) v.Y = Mathf.Max(v.Y, JumpVelocity * .8f);   // climb out onto the bank
            if (!down && SwimClimbOut(v, surf)) { v.Y = Mathf.Max(v.Y, 0f); Swimming = false; }   // a block bank: swimming into it climbs out (no jump needed)
            _fluidSpeed = Blocks.F("fluids.swim.speed", .6f) * (HeadUnder ? .9f : 1f) * (1 + StatPipeline.Key("swimP") / 100f);   // F-25: swimming levels
            float hv = new Vector2(v.X, v.Z).Length();
            _swimPh += dt * (hv > .5f ? 2.6f : 1.3f);
        }
        else
        {
            _fluidSpeed = .75f;   // wading
            // standing chest-deep on the bed of a pool (a well, a dug pit) against a wall too high to step or jump: climb out the same way
            if (!down && v.Y <= .1f && SwimClimbOut(v, surf)) v.Y = Mathf.Max(v.Y, 0f);
        }
        BreathTick(dt);
        return true;
    }
    /// <summary>DevCapture: +1 hold "swim up", -1 hold "dive" without input (0 = off).</summary>
    public static int DevSwim;

    /// <summary>
    /// Swimming at the surface into a block bank whose top is at most game.move.swimClimb (1.1 m) above the water: the hero is put on top
    /// of it, like the step up on land (the model eases up over it). With 1 m blocks a bank one block above the water is 2.3 m over the
    /// floating feet, out of reach of the old Jump climb-out, so a swimmer could not leave a lake (autoplay swim_cannot_leave, 2026-12-06).
    /// </summary>
    bool SwimClimbOut(Vector3 v, float surf)
    {
        if (!BlockWorld.Enabled || BlockWorld.I?.Area is not { } a) return false;
        var o = GlobalPosition; float feet = o.Y;
        if (feet < surf - 1.75f) return false;   // only from (near) the surface, not from the lake bed
        var hv = new Vector3(v.X, 0, v.Z); if (hv.LengthSquared() < .16f) return false;
        var fwd = hv.Normalized(); var side = new Vector3(-fwd.Z, 0, fwd.X);
        // a mantle: a rim up to game.move.swimClimb (1.8 m) above the water. The 1.1 m of round 1 left heroes trapped in the Oakhaven well
        // (StructGen.Well: water one block under the plaza inside a rim one block above it) and pools like it (autoplay round 2, 2026-12-06)
        float maxTop = surf + Tune.F("move.swimClimb", 1.8f), head = 1.75f;
        bool Solid(int x, int y, int z) { byte b = a.Get(x, y, z); if (b == 0 || b == 255) return false; var d = Blocks.Def(b); return d.Solid && !d.IsFluid; }
        foreach (float s in new[] { 0f, .7f, -.7f })
        {
            var p = o + fwd * .58f + side * (.4f * s);
            int cx = Blocks.Cell(p.X), cz = Blocks.Cell(p.Z);
            if (cx == Blocks.Cell(o.X) && cz == Blocks.Cell(o.Z)) continue;   // still over our own cell
            for (int y = Blocks.Cell(feet + .05f); y <= Blocks.Cell(maxTop - .01f); y++)
            {
                if (BlockStep.TopAt(a, cx, y, cz, p.X, p.Z) is not float top || top <= feet + .04f || top > maxTop) continue;
                bool room = true;
                for (int hy = Blocks.Cell(top + .01f); hy <= Blocks.Cell(top + head) && room; hy++) if (Solid(cx, hy, cz)) room = false;
                for (int hy = Blocks.Cell(feet + head); hy <= Blocks.Cell(top + head) && room; hy++) if (Solid(Blocks.Cell(o.X), hy, Blocks.Cell(o.Z))) room = false;   // our own column: no head into a ceiling
                if (!room) continue;
                float up = top + .01f - feet; var to = o + Vector3.Up * up;
                if (Fits(to + fwd * .3f)) to += fwd * .3f;   // a little onto the bank, so the feet are over it (not hanging at its edge)
                else if (!Fits(to)) continue;
                GlobalPosition = to; _stepEase.Add(up); ResetPhysicsInterpolation();
                return true;
            }
        }
        return false;
    }

    void BreathTick(float dt)
    {
        if (HeadUnder && !Dead)
        {
            Breath = Mathf.Max(0, Breath - dt / Mathf.Max(.2f, 1 + StatPipeline.Key("breathP") / 100f));   // F-25: swimming levels hold the breath longer
            if (Breath <= 0)
            {
                _drownT -= dt;
                if (_drownT <= 0)
                {
                    _drownT = 1f; int n = Mathf.Max(1, Mathf.RoundToInt(Game.D.MaxHp() * .08f)); Hp -= n;
                    FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.0f, 0), "-" + n, new Color(.5f, .75f, 1f), .7f); Rig?.Shake(.03f);
                    if (Hp <= 0 && !Dead && !DuelSave()) Die();
                }
            }
        }
        else { Breath = Mathf.Min(MaxBreath, Breath + dt * 4f); _drownT = .5f; }
    }

    /// <summary>The swimming body: lie forward along the stroke (0..1), lifted about the hips so the back stays at the surface.</summary>
    float SwimTilt(float dt, float hv)
    {
        float want = Swimming ? (hv > .8f ? 1f : .12f) : 0f;
        _swimTilt = Mathf.MoveToward(_swimTilt, want, dt * 2.5f); return _swimTilt;
    }

    // ---------------------------------------------------------------- boats (F-21)
    public void BoardBoat(Boat b)
    {
        if (b.Rider != null || Dead) return; if (Mounted) ToggleMount(true);
        Flying = false; InBoat = b; b.Rider = this; Sfx.Play("land_thud", .4f, 1.3f);
        Ui.Note($"In the boat: {Inputs.KeyOf(Inputs.Forward)}/{Inputs.KeyOf(Inputs.Back)} row, {Inputs.KeyOf(Inputs.Left)}/{Inputs.KeyOf(Inputs.Right)} turn, {Inputs.KeyOf(Inputs.Use)} get out", new Color(.8f, .9f, 1f));
    }

    /// <summary>Riding a boat: steering, the hero in the seat, Interact to get out. True while in a boat (the rest of the frame is skipped).</summary>
    bool BoatRide(float dt)
    {
        var b = InBoat; if (b == null) return false;
        if (!IsInstanceValid(b) || b.IsQueuedForDeletion()) { InBoat = null; return false; }
        bool cap = InPlay;
        var input = cap ? Input.GetVector(Inputs.Left, Inputs.Right, Inputs.Forward, Inputs.Back) : Vector2.Zero;
        if (DevBoatThrottle != 0) input = new Vector2(input.X, -DevBoatThrottle);
        b.Steer(-input.Y, input.X, dt);
        GlobalPosition = b.Seat; Velocity = Vector3.Zero; _walkV = Vector3.Zero; _kb = Vector3.Zero; _hitKb = Vector3.Zero;
        _modelYaw = b.Yaw;
        Prompt = cap ? "[" + Inputs.KeyOf(Inputs.Use) + "] Get out of the boat" : "";
        if (Rig != null) Rig.Sprinting = Mathf.Abs(b.Speed) > 5f;
        if (cap && Input.IsActionJustPressed(Inputs.Use)) LeaveBoat();
        Animate(dt);
        return true;
    }
    /// <summary>DevCapture: rows forward at this throttle without input.</summary>
    public static float DevBoatThrottle;

    /// <summary>Out of the boat: onto the nearest dry land within 4.5 m, else into the water beside it.</summary>
    public void LeaveBoat()
    {
        var b = InBoat; InBoat = null; if (b == null || !IsInstanceValid(b)) return;
        b.Rider = null; var c = b.GlobalPosition; Vector3? best = null; float bd = 1e9f;
        for (int r = 2; r <= 4; r++)
            for (int k = 0; k < 12; k++)
            {
                float a = k * Mathf.Tau / 12f; float x = c.X + Mathf.Cos(a) * r * 1.1f, z = c.Z + Mathf.Sin(a) * r * 1.1f;
                if (Water.SurfaceAt(new Vector3(x, c.Y + .5f, z)) != null) continue;
                var g = World.OnGround(x, z, .3f); if (g.Y > c.Y + 2.5f || g.Y < c.Y - 1.5f) continue;
                float d = new Vector2(x - c.X, z - c.Z).Length(); if (d < bd) { bd = d; best = g; }
            }
        var side = new Vector3(Mathf.Cos(b.Yaw), 0, -Mathf.Sin(b.Yaw)) * 1.3f;
        Teleport(best ?? c + side + Vector3.Up * .2f, _modelYaw);
        Ui.Note(best != null ? "You step ashore" : "You slip into the water", Ui.Dim);
    }

    /// <summary>With a boat in the pack: Interact while looking at open water 2-5 m ahead sets it there.</summary>
    void BoatPlaceScan(bool captured)
    {
        if (!captured || InBoat != null || Prompt != "" || Game.D.Mats.GetValueOrDefault("boat") <= 0 || Dead) return;
        var cam = GetViewport().GetCamera3D(); var fw = cam != null ? -cam.GlobalBasis.Z : Facing(); fw.Y = 0; if (fw.LengthSquared() < .01f) return; fw = fw.Normalized();
        for (float d = 2.5f; d <= 5f; d += .5f)
        {
            var at = GlobalPosition + fw * d;
            if (Water.SurfaceAt(at + Vector3.Up * .5f) is not { } s || !Water.Floatable(at.X, at.Z, s)) continue;
            Prompt = "[" + Inputs.KeyOf(Inputs.Use) + "] Put the boat on the water";
            if (Input.IsActionJustPressed(Inputs.Use))
            {
                Game.D.Mats["boat"]--; Boat.Place(new Vector3(at.X, s, at.Z), Util.YawTo(fw.X, fw.Z)); Sfx.Play("splash", .7f, 1.1f); Game.Notify();
            }
            return;
        }
    }
}
