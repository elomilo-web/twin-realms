using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Godot;

namespace TwinRealms;

/// <summary>
/// AutoPlay, 2026-12-06 (the owner: "camera still giving xray vision through the ground", "animation to go over blocks is still snapping
/// the camera oddly and the player is slipping through blocks", "cannot enter other dungeons now"):
///  - steps: a block course built beside the hero (whole-block stairs up and down, a gap in a wall, a lone block, a shaft and an overhang);
///    walked straight, back, sprinting, diagonally and strafing, while a probe records every frame: the camera's near plane inside a solid
///    block (x-ray), camera jumps relative to the hero, and the hero's body inside a block. Per-frame CSV: steps_frames.csv.
///  - doors: every dungeon door in the world, nearest first: walk up, press Use, check it entered; on a miss the focus report and a direct
///    call (to tell a focus problem from an Enter problem).
/// </summary>
public partial class AutoPlay
{
    void AddStepPhases()
    {
        _phases.Add(new("steps", "block course: stairs, gaps, shaft, overhang; camera x-ray, camera snaps and the body in blocks, every frame", 200, PhaseSteps));
        _phases.Add(new("doors", "every dungeon door: walk up, Use, it must enter (focus report on a miss), leave", 260, PhaseDoors));
    }

    // ================================================================ the per-frame probe
    sealed partial class StepProbe : Node
    {
        public AutoPlay Bot = null!; public string Label = ""; public bool On;
        public int Frames, Xray, InBlock, Snaps, ModelIn; public float WorstSnap, WorstPen; public readonly StringBuilder Csv = new();
        public readonly List<string> Events = new();
        Vector3 _lastCam, _lastHero, _lastD; bool _have, _haveD; int _xrayRun, _shots;
        public void Reset(string label) { Label = label; Frames = Xray = InBlock = Snaps = ModelIn = 0; WorstSnap = WorstPen = 0; _have = _haveD = false; _xrayRun = 0; Events.Clear(); }

        static bool SolidCube(Vector3 p)
        {
            if (BlockWorld.I?.Area is not { } a) return false;
            byte id = a.Get(Blocks.Cell(p.X), Blocks.Cell(p.Y), Blocks.Cell(p.Z)); if (id == 0 || id == 255) return false;
            var d = Blocks.Def(id); return d.Opaque && !d.IsFluid && d.Shape == "";
        }

        public override void _Process(double delta)
        {
            if (!On || !HasHero || P.Rig?.Camera is not { } cam || !cam.IsInsideTree() || LoadScreen.Busy) return;
            Frames++;
            var vp = cam.GetViewport(); var sz = vp.GetVisibleRect().Size;
            // the near plane: its corners, edge midpoints and centre (where the picture starts)
            int inside = 0; string where = "";
            foreach (var f in new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(.5f, .5f), new Vector2(.5f, 0), new Vector2(.5f, 1), new Vector2(0, .5f), new Vector2(1, .5f) })
            {
                var o = cam.ProjectRayOrigin(sz * f);
                if (SolidCube(o)) { inside++; if (where == "") where = $"({f.X:0.0},{f.Y:0.0})"; }
            }
            var cp = cam.GlobalPosition; var hp = P.GlobalPosition;
            // the drawn model's shins (body minus the step ease): inside a block = the legs sink through what is climbed
            if (SolidCube(hp + Vector3.Up * (.3f - P.StepLift))) { ModelIn++; if (ModelIn % 10 == 1 && Events.Count < 40) Events.Add($"{Label} f{Frames}: the drawn legs are inside a block (stepLift {P.StepLift:0.00}, hero {F(hp)})"); }
            if (inside > 0)
            {
                Xray++; _xrayRun++;
                if (_xrayRun == 1 && Events.Count < 40) Events.Add($"{Label} f{Frames}: near plane in a block ({inside}/9 points, first {where}) cam {F(cp)} hero {F(hp)} armZ {cam.Position.Z:0.00} pitch {cam.GlobalBasis.GetEuler().X * 57.3f:0} stepLift {P.StepLift:0.00} floor {P.IsOnFloor()}");
                if (_xrayRun == 2 && _shots < 6) { _shots++; _ = Bot.Shot("xray_" + Label, check: false); }
            }
            else _xrayRun = 0;
            // a snap: the camera's own motion changes by more than 0.25 m from one frame to the next (a jerk). The body's 1 m pop on a
            // block step is not counted: the camera is meant to glide over it, and its glide is what is measured here
            float rel = 0; var cd = cp - _lastCam;
            if (_have && _haveD) { rel = (cd - _lastD).Length(); if (rel > WorstSnap) WorstSnap = rel; if (rel > .25f) { Snaps++; if (Events.Count < 40) Events.Add($"{Label} f{Frames}: camera jerked {rel:0.00} m (cam step {F(cd)}, before {F(_lastD)}, hero dY {hp.Y - _lastHero.Y:0.00}, armZ {cam.Position.Z:0.00}, stepLift {P.StepLift:0.00}) why: {P.Rig?.SnapWhy}"); } if (P.Rig != null) P.Rig.SnapWhy = ""; }
            if (_have) { _lastD = cd; _haveD = true; }
            _lastCam = cp; _lastHero = hp; _have = true;
            Csv.Append(Label).Append(',').Append(Bot.Now.ToString("0.000")).Append(',').Append(hp.X.ToString("0.000")).Append(',').Append(hp.Y.ToString("0.000")).Append(',').Append(hp.Z.ToString("0.000"))
               .Append(',').Append(P.IsOnFloor() ? 1 : 0).Append(',').Append(P.StepLift.ToString("0.000")).Append(',').Append(cp.X.ToString("0.000")).Append(',').Append(cp.Y.ToString("0.000")).Append(',').Append(cp.Z.ToString("0.000"))
               .Append(',').Append(cam.Position.Z.ToString("0.000")).Append(',').Append(rel.ToString("0.000")).Append(',').Append(inside).Append(',').Append(_pen.ToString("0.000")).Append(',').Append((P.Rig?.ViewY ?? 0f).ToString("0.000")).Append(',').Append(P.Rig?.DebugCam ?? "").Append('\n');
        }
        float _pen;
        public override void _PhysicsProcess(double delta)
        {
            if (!On || !HasHero) return; _pen = 0;
            CollisionShape3D? cs = null; foreach (var c in P.GetChildren()) if (c is CollisionShape3D s && !s.Disabled) { cs = s; break; }
            if (cs?.Shape is not CapsuleShape3D cap) return;
            var o = cs.GlobalPosition; float r = cap.Radius, h = cap.Height;
            // the body's own volume (shrunk a little: touching a wall is fine): centre line and a ring, at the hips, the middle and the head
            float worst = 0;
            foreach (float fy in new[] { -.3f, 0f, .3f })
                for (int k = 0; k < 9; k++)
                {
                    float rr = k == 8 ? 0 : r * .7f, ang = k * Mathf.Pi / 4f;
                    var p = o + new Vector3(Mathf.Cos(ang) * rr, fy * h, Mathf.Sin(ang) * rr);
                    if (SolidCube(p)) worst = Mathf.Max(worst, r * .7f - rr + .3f);
                }
            if (worst > 0)
            {
                _pen = worst; InBlock++; WorstPen = Mathf.Max(WorstPen, worst);
                if (InBlock % 20 == 1 && Events.Count < 40) Events.Add($"{Label}: the hero's body is inside a block at {F(P.GlobalPosition)} (floor {P.IsOnFloor()}, vel {F(P.Velocity)}, stepLift {P.StepLift:0.00})");
            }
        }
        static string F(Vector3 v) => $"({v.X:0.00},{v.Y:0.00},{v.Z:0.00})";
    }
    StepProbe? _probe;

    // ================================================================ the course
    async Task PhaseSteps()
    {
        if (BlockWorld.I?.Area is not { } area) { Issue("medium", "steps_no_blocks", "no block world: the step course needs one"); return; }
        if (Dungeon.Active) { Dungeon.Leave(false); await Landed("leave for the step course"); }
        // an open dry spot 40-80 m out from the hero (not in a town, not in water)
        var h0 = P.GlobalPosition; Vector3? spot = null;
        for (int i = 0; i < 24 && spot == null; i++)
        {
            float a = i * .9f, d = 45f + (i % 4) * 12f; float x = h0.X + Mathf.Cos(a) * d, z = h0.Z + Mathf.Sin(a) * d;
            float g = World.StandAt(x, z); if (Lands.WaterAt(x, z) > g - 1f) continue;
            float g2 = World.StandAt(x + 18, z), g3 = World.StandAt(x, z + 8);
            if (Mathf.Abs(g2 - g) > 3f || Mathf.Abs(g3 - g) > 3f) continue;
            spot = new Vector3(x, g, z);
        }
        if (spot is not { } s0) { Issue("low", "steps_no_spot", "no open dry spot for the step course"); return; }
        await Hop(s0 + Vector3.Up * 4f, "the step course");
        await Until(() => BlockWorld.I!.ReadyAround(P.GlobalPosition, 1), 8f);
        int bx = Blocks.Cell(s0.X), bz = Blocks.Cell(s0.Z), gy = Blocks.Cell(World.StandAt(s0.X, s0.Z) - .1f);
        byte stone = Blocks.Id("stone"); if (stone == 0) stone = Blocks.Id("cobble"); byte dirt = Blocks.Id("dirt"); if (dirt == 0) dirt = stone;
        var w = BlockWorld.I!;
        void Put(int x, int y, int z, byte id) => w.Change(bx + x, gy + y, bz + z, id, 0, false);
        // level: floor at gy (stone under, dirt top), clear 7 above; x -3..21, z -4..8
        for (int x = -3; x <= 21; x++) for (int z = -4; z <= 8; z++) { for (int y = -3; y < 0; y++) Put(x, y, z, stone); Put(x, 0, z, dirt); for (int y = 1; y <= 7; y++) Put(x, y, z, 0); }
        // lane C (z -11..-7): a hill, eight one-block steps with treads of two (the owner: "walking up hills is causing the camera to bounce")
        for (int x = -3; x <= 21; x++) for (int z = -12; z <= -5; z++) { for (int y = -3; y < 0; y++) Put(x, y, z, stone); Put(x, 0, z, dirt); for (int y = 1; y <= 13; y++) Put(x, y, z, 0); }
        for (int x = 0; x <= 21; x++) { int hh = Math.Min(8, x / 2); for (int z = -11; z <= -7; z++) for (int y = 1; y <= hh; y++) Put(x, y, z, y == hh ? dirt : stone); }
        // lane A (z -2..2): whole-block stairs up 3 and down 3
        int[] hA = { 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 3, 2, 2, 1, 1, 0, 0, 0, 0, 0 };
        for (int x = 0; x < hA.Length; x++) for (int z = -2; z <= 2; z++) for (int y = 1; y <= hA[x]; y++) Put(x, y, z, stone);
        // lane B (z 5..7): a 2-high wall at x 6 with a one-block gap at z 6; a lone block at x 11; a 2-high wall corner at x 15
        for (int z = 5; z <= 7; z++) if (z != 6) for (int y = 1; y <= 2; y++) Put(6, y, z, stone);
        Put(11, 1, 6, stone);
        for (int y = 1; y <= 2; y++) { Put(15, y, 5, stone); Put(15, y, 6, stone); Put(16, y, 6, stone); }
        // an overhang over x 17..20 of lane A at 2.5 m (a low roof) and a 1x1 shaft 3 deep at x 19, z 0 under it
        for (int x = 17; x <= 20; x++) for (int z = -2; z <= 2; z++) Put(x, 3, z, stone);
        for (int y = -2; y <= 0; y++) Put(19, y, 0, 0);
        await Wait(1.2f);   // the chunks rebuild their meshes and colliders
        Vector3 C(float x, float y, float z) => new(bx + x + .5f, gy + 1 + y, bz + z + .5f);
        _probe ??= new StepProbe { Bot = this, Name = "StepProbe", ProcessPriority = 2000, ProcessPhysicsPriority = 2000 };
        if (_probe.GetParent() == null) AddChild(_probe);
        var csv = new StringBuilder("run,t,hx,hy,hz,floor,stepLift,cx,cy,cz,armZ,camJump,nearInBlock,bodyInBlock,viewY,lift,dip,camLen,lead\n");
        var summary = new List<string>();
        await Shot("steps_course");

        async Task Run(string label, Vector3 from, Vector3 to, string key = Inputs.Forward, bool sprint = false, float camYawOff = 0f, float pitch = -.3f, float secs = 9f)
        {
            if (Left < secs + 6f) { Timeline($"steps: no time for {label}"); return; }
            ReleaseAll(); P.Teleport(from, 0f); await Wait(.5f); await Landed("course start");
            var d = to - from; float yaw = Util.YawTo(d.X, d.Z) + camYawOff;
            for (int i = 0; i < 80; i++) { if (TurnTo(yaw) < .02f) break; await Wait(.02f); }
            SetPitch(pitch); await Wait(.4f);
            _probe!.Reset(label); _probe.On = true;
            Hold(key, true); if (sprint) Hold(Inputs.Sprint, true);
            double end = Now + secs;
            while (Now < end && HasHero)
            {
                var flat = to - P.GlobalPosition; flat.Y = 0; if (flat.Length() < .6f) break;
                TurnTo(Util.YawTo(flat.X, flat.Z) + camYawOff, .05f);   // keep on the line (a person's small corrections)
                await Wait(.05f);
            }
            ReleaseAll(); await Wait(.4f); _probe.On = false;
            float got = (to - P.GlobalPosition).Length();
            string line = $"{label}: {_probe.Frames} frames, near plane in a block {_probe.Xray}, camera jumps {_probe.Snaps} (worst {_probe.WorstSnap:0.00} m), body in a block {_probe.InBlock} physics frames (worst {_probe.WorstPen:0.00}), drawn legs in a block {_probe.ModelIn} frames, ended {got:0.0} m from the goal";
            summary.Add(line); Timeline("steps: " + line); foreach (var e in _probe.Events) Timeline("  " + e);
            csv.Append(_probe.Csv); _probe.Csv.Clear();
            if (_probe.Xray > 2) Issue("high", "camera_xray", $"{label}: the camera's near plane was inside a block on {_probe.Xray} frames (x-ray through the ground). {_probe.Events.FirstOrDefault(e => e.Contains("near plane")) ?? ""}", shotOk: true);
            if (_probe.Snaps > 0) Issue("medium", "camera_step_snap", $"{label}: the camera jumped against the hero {_probe.Snaps} times (worst {_probe.WorstSnap:0.00} m in one frame). {_probe.Events.FirstOrDefault(e => e.Contains("jerked")) ?? ""}", shotOk: true);
            if (_probe.InBlock > 2) Issue("high", "hero_in_block", $"{label}: the hero's body was inside a block on {_probe.InBlock} physics frames. {_probe.Events.FirstOrDefault(e => e.Contains("body")) ?? ""}", shotOk: true);
            if (_probe.ModelIn > 2) Issue("medium", "model_in_block", $"{label}: the drawn legs were inside a block on {_probe.ModelIn} frames (the step ease draws the model under the body)", shotOk: true);
            if (got > 2.5f) Issue("medium", "steps_not_crossed", $"{label}: ended {got:0.0} m short of the goal at {Fmt(P.GlobalPosition)}", shotOk: true);
        }

        await Run("hill_up", C(-2, 0, -9), C(20, 8, -9), secs: 12f);
        await Run("hill_sprint", C(-2, 0, -9), C(20, 8, -9), sprint: true, secs: 9f);
        await Run("hill_down", C(20, 8, -9), C(-2, 0, -9), secs: 12f);
        await Run("stairs_walk", C(-1, 0, 0), C(18, 0, 0), secs: 12f);
        await Run("stairs_back", C(16, 0, 0), C(-1, 0, 0), secs: 12f);
        await Run("stairs_sprint", C(-1, 0, 0), C(16, 0, 0), sprint: true, secs: 8f);
        await Run("stairs_diag", C(-1, 0, -2), C(15, 0, 2), secs: 12f);
        await Run("stairs_cam_side", C(-1, 0, 0), C(16, 0, 0), camYawOff: Mathf.Pi / 2f, key: Inputs.Right, secs: 14f);   // strafing with the camera off to the side
        await Run("stairs_cam_low", C(-1, 0, 0), C(16, 0, 0), pitch: .35f, secs: 12f);   // looking up: the camera low near the steps
        await Run("wall_gap", C(2, 0, 6), C(10, 0, 6), secs: 8f);
        await Run("lone_block", C(8, 0, 6), C(14, 0, 6), secs: 6f);
        await Run("wall_corner", C(12, 0, 8), C(17.5f, 0, 4.5f), secs: 7f);   // into the inside corner at an angle
        await Run("overhang", C(14, 0, 0), C(20.5f, 0, -1), secs: 7f);
        // in the shaft: the camera turned all the way round at three pitches
        if (Left > 25f)
        {
            ReleaseAll(); P.Teleport(C(19, -3, 0), 0f); await Wait(.6f); await Landed("in the shaft");
            _probe.Reset("shaft_turn"); _probe.On = true;
            foreach (float pt in new[] { -.6f, -.15f, .4f }) { SetPitch(pt); for (int i = 0; i < 40; i++) { TurnTo(Yaw + .2f); await Wait(.05f); } }
            _probe.On = false;
            string line = $"shaft_turn: {_probe.Frames} frames, near plane in a block {_probe.Xray}, camera jumps {_probe.Snaps} (worst {_probe.WorstSnap:0.00})";
            summary.Add(line); Timeline("steps: " + line); foreach (var e in _probe.Events) Timeline("  " + e); csv.Append(_probe.Csv); _probe.Csv.Clear();
            if (_probe.Xray > 2) Issue("high", "camera_xray", $"shaft_turn: near plane inside a block on {_probe.Xray} frames. {_probe.Events.FirstOrDefault() ?? ""}", shotOk: true);
        }
        // open ground nearby (natural terrain, not the course): turn round at a low pitch looking up
        if (Left > 15f)
        {
            ReleaseAll(); P.Teleport(C(8, 0, -8) + Vector3.Up * 2f, 0f); await Wait(.6f); await Landed("natural ground");
            _probe.Reset("ground_turn"); _probe.On = true;
            foreach (float pt in new[] { .45f, .2f }) { SetPitch(pt); for (int i = 0; i < 40; i++) { TurnTo(Yaw + .2f); await Wait(.05f); } }
            _probe.On = false;
            string line = $"ground_turn: {_probe.Frames} frames, near plane in a block {_probe.Xray}";
            summary.Add(line); Timeline("steps: " + line); foreach (var e in _probe.Events) Timeline("  " + e); csv.Append(_probe.Csv); _probe.Csv.Clear();
            if (_probe.Xray > 2) Issue("high", "camera_xray", $"ground_turn: near plane inside a block on {_probe.Xray} frames. {_probe.Events.FirstOrDefault() ?? ""}", shotOk: true);
        }
        try { System.IO.File.WriteAllText(Dir + "steps_frames.csv", csv.ToString()); System.IO.File.WriteAllText(Dir + "steps_summary.txt", string.Join("\n", summary)); } catch { }
        Did("step course: " + string.Join(" | ", summary.Select(l => l.Split(':')[0])));
    }

    // ================================================================ every dungeon door
    async Task PhaseDoors()
    {
        if (Dungeon.Active) { Dungeon.Leave(false); await Landed("leave"); }
        // dungeon doors and raid gates (LairGate: Scarletta's and the raid shrines), one per key
        var doors = GetTree().GetNodesInGroup("interact").OfType<Node3D>().Where(n => IsInstanceValid(n) && (n is Door || n is LairGate))
            .GroupBy(n => n is Door dd ? dd.Key : ((LairGate)n).Key).Select(g => g.First())
            .OrderBy(d => d is LairGate ? 1 : 0).ThenBy(d => d.GlobalPosition.DistanceSquaredTo(P.GlobalPosition)).ToList();
        string KeyOf(Node3D n) => n is Door dd ? dd.Key : ((LairGate)n).Key;
        string TitleOf(Node3D n) => n is Door dd ? dd.Title : ((IInteractable)n).Prompt;
        Timeline($"doors: {doors.Count} doors and gates: {string.Join(", ", doors.Select(d => $"{KeyOf(d)} '{TitleOf(d)}' {Flat(d.GlobalPosition - P.GlobalPosition):0} m"))}");
        var lines = new List<string>(); int entered = 0;
        foreach (var door in doors)
        {
            if (Left < 35f) { lines.Add($"{KeyOf(door)}: not tried (time)"); continue; }
            if (!IsInstanceValid(door)) continue;
            string key = KeyOf(door), title = TitleOf(door);
            if (door is LairGate && Game.D.Level < 30) { Game.D.Level = 30; Game.Notify(); }   // (a raid at its level; the gate itself has no level lock)
            var at = door.GlobalPosition; await Hop(ClearSpot(at, 2.6f), "to the door of " + title);
            if (!IsInstanceValid(door)) { lines.Add($"{key}: the door node went away after the hop"); continue; }
            string pre = $"can {((IInteractable)door).CanInteract}, visible {door.IsVisibleInTree()}, realm {World.Realm}, dungeon active {Dungeon.Active}";
            if (door is LairGate && BlockWorld.I?.Area is { } ga)
            {
                // what stands round the gate: solid block cells within 2 m of it, from 1 m under to 2 m over, and what a ray from the hero's
                // head to the gate meets first
                var gp = door.GlobalPosition; var cells = new List<string>();
                for (int y = Blocks.Cell(gp.Y - 1f); y <= Blocks.Cell(gp.Y + 2f); y++) for (int z = Blocks.Cell(gp.Z - 2f); z <= Blocks.Cell(gp.Z + 2f); z++) for (int x = Blocks.Cell(gp.X - 2f); x <= Blocks.Cell(gp.X + 2f); x++)
                { byte id = ga.Get(x, y, z); if (id != 0 && id != 255 && Blocks.Def(id).Solid) cells.Add($"{Blocks.Def(id).Key}@{x - Blocks.Cell(gp.X)},{y - Blocks.Cell(gp.Y)},{z - Blocks.Cell(gp.Z)}"); }
                var head = P.GlobalPosition + Vector3.Up * 1.35f; var q = PhysicsRayQueryParameters3D.Create(head, gp + Vector3.Up * .5f); q.Exclude = new Godot.Collections.Array<Rid> { P.GetRid() };
                var hit = P.GetWorld3D().DirectSpaceState.IntersectRay(q);
                string hs = hit.Count == 0 ? "clear" : $"{(hit["collider"].AsGodotObject() as Node)?.GetType().Name} at {Fmt((Vector3)hit["position"])}";
                Timeline($"doors: {key} gate at {Fmt(gp)}, hero {Fmt(P.GlobalPosition)}; solid cells near it: {cells.Count} [{string.Join(" ", cells.Take(30))}]; head ray: {hs}");
                await Shot("door_at_" + key);
            }
            int miss0 = _issues.Count(i => i.Kind is "interact_focus_miss" or "interact_out_of_reach");
            bool ok = await UseThing(door, "the door of " + title, () => Dungeon.Active, arrive: 2.2f, timeout: 20f);
            bool byHand = _issues.Count(i => i.Kind is "interact_focus_miss" or "interact_out_of_reach") == miss0;   // (UseThing's direct-use fallback is not the player's Use)
            if (ok && !byHand) { lines.Add($"{key} '{title}': entered only by the bot's direct use (Use never picked it)"); Issue("high", "door_focus_miss", $"{title} ({key}): Use never picked the gate; only a direct call entered", shotOk: true); }
            else if (ok) { await Landed("in " + key); await Shot("door_in_" + key); lines.Add($"{key} '{title}': entered by Use ({Dungeon.Key} depth {Dungeon.Depth})"); }
            else
            {
                string why = IsInstanceValid(door) ? InteractFocus.Explain(P, door) : "door freed";
                await Shot("door_miss_" + key);
                string direct;
                try { if (IsInstanceValid(door)) ((IInteractable)door).Interact(); await Wait(1.5f); direct = Dungeon.Active ? "a direct Interact() entered" : "a direct Interact() did not enter either"; }
                catch (Exception e) { direct = $"a direct Interact() threw {e.GetType().Name}: {e.Message}"; Issue("critical", "door_enter_threw", $"{key}: Dungeon.Enter threw {e.GetType().Name}: {e.Message}", bt: e.ToString()); }
                lines.Add($"{key} '{title}': Use did not enter ({pre}); {direct}; focus: {why}");
                Issue("high", "door_not_entered", $"the door of {title} ({key}): Use did not enter ({pre}); {direct}. Focus: {why}", shotOk: true);
            }
            if (Dungeon.Active)
            {
                await Wait(1f); entered++;
                // every other one out by its exit pad, as a player leaves (then the next door must still let the hero in)
                var exit = entered % 2 == 1 ? GetTree().GetNodesInGroup("interact").OfType<Pad>().Where(p => IsInstanceValid(p) && !p.Down).OrderBy(p => p.GlobalPosition.DistanceSquaredTo(P.GlobalPosition)).FirstOrDefault() : null;
                if (exit != null && await UseThing(exit, "the exit pad", () => !Dungeon.Active, timeout: 25f)) { lines.Add($"{key}: left by the exit pad"); await Landed("exit pad " + key); }
                if (Dungeon.Active) { Dungeon.Leave(false); await Landed("leave " + key); }
                string after = $"after leaving: active {Dungeon.Active}, realm {World.Realm}, arena {Arenas.Active}, dead {P.Dead}";
                Timeline("doors: " + after); if (Dungeon.Active || World.Realm != 0) Issue("high", "dungeon_left_state", $"{key}: {after}");
            }
        }
        foreach (var l in lines) Timeline("doors: " + l);
        try { System.IO.File.WriteAllText(Dir + "doors_summary.txt", string.Join("\n", lines)); } catch { }
        Did($"doors: {lines.Count(l => l.Contains("entered by Use"))}/{doors.Count} entered");
    }
}
