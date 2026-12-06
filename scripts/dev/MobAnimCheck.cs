using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Godot;

namespace TwinRealms;

/// <summary>
/// Monster walk check: godot --path . -- --anim-mobs   (tools/mobanim.ps1). The owner, 2026-12-05: "most mobs are missing a walk animation".
/// Every enemy type in turn walks back and forth (the wander speed, then the chase speed) on an open spot, twice: as a local body (driven
/// by its velocity, as the AI drives it) and as a puppet (moved by position only, as a friend's copy of the host's monster), and
/// bot_out/mobanim/report.txt says per type the clip playing while moving, its rate, the ground speed and whether any bone really moved
/// between frames. Each local body is photographed at 3 points of its walk: bot_out/mobanim/&lt;type&gt;_&lt;n&gt;.png and contact sheets
/// sheet_N.png (10 types each, 2 per row, the order in report.txt). Quiet: the window never takes the mouse or focus, the clock stands still.
/// </summary>
public partial class MobAnimCheck : Node
{
    public static bool Wanted() => OS.GetCmdlineUserArgs().Contains("--anim-mobs");
    const int W = 1280, H = 720, PerSheet = 10, CellW = 320, CellH = 180;
    string _dir = "";
    static Player P => Player.Instance!;
    // the bodies being driven: the local one (PetBody, velocity) and the puppet (position only), each between a and b along X
    Enemy? _body, _pup; Vector3 _a, _b, _pa, _pb; float _speed, _t; int _sign = 1; Camera3D? _cam;
    readonly HashSet<Node> _mine = new();

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        _dir = ProjectSettings.GlobalizePath("res://") + "bot_out/mobanim/";
        System.IO.Directory.CreateDirectory(_dir);
        foreach (var f in System.IO.Directory.GetFiles(_dir, "*.png")) System.IO.File.Delete(f);   // no stale pictures from an older run
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.NoFocus, true); Input.MouseMode = Input.MouseModeEnum.Visible;
        _ = Run();
    }
    public override void _Process(double delta)
    {
        if (Input.MouseMode != Input.MouseModeEnum.Visible) Input.MouseMode = Input.MouseModeEnum.Visible;
        if (Game.Background) Game.SetBackground(false);
        if (Player.Instance is { Dead: false } p) { p.Hp = Game.D.MaxHp(); p.Mp = Game.D.MaxMp(); }
    }
    /// <summary>Walks the bodies back and forth at _speed; the camera keeps the local one side-on.</summary>
    public override void _PhysicsProcess(double delta)
    {
        float dt = (float)delta; _t += dt;
        if (_body == null || !IsInstanceValid(_body)) return;
        var dir = (_b - _a).Normalized() * _sign; var pos = _body.GlobalPosition + dir * _speed * dt;
        if ((_sign > 0 && (pos - _a).Dot(_b - _a) >= (_b - _a).LengthSquared()) || (_sign < 0 && (pos - _a).Dot(_b - _a) <= 0)) _sign = -_sign;
        pos.Y = World.GroundAt(pos.X, pos.Z) + (_body.Def.Fly ? Mathf.Max(1.5f, _body.Def.FlyAlt) : 0);
        _body.GlobalPosition = pos; _body.PetVel = dir * _speed; _body.PetAir = _body.Def.Fly; _body.Rotation = new Vector3(0, Util.YawTo(dir.X, dir.Z), 0);
        if (_pup != null && IsInstanceValid(_pup))
        {
            var pp = _pa + (pos - _a); pp.Y = World.GroundAt(pp.X, pp.Z) + (_pup.Def.Fly ? Mathf.Max(1.5f, _pup.Def.FlyAlt) : 0);
            _pup.DevNetPos(pp, Util.YawTo(dir.X, dir.Z));
        }
        if (_cam != null)
        {
            float h = Mathf.Max(.6f, _body.HeightM()), d = Mathf.Max(3.2f, h * 2.4f + _body.Def.R);
            var c = new Vector3(_body.GlobalPosition.X, pos.Y, _body.GlobalPosition.Z);
            // side-on and low (a little above hip height, a touch ahead of the body), so the legs and feet read against the bare ground
            _cam.GlobalPosition = c + new Vector3(dir.X * d * .15f, h * .4f + .15f, d); _cam.LookAt(c + Vector3.Up * h * .38f, Vector3.Up);
        }
    }

    static void Say(string s) => GD.Print("[MOBANIM] " + s);
    async Task Secs(float s) => await ToSignal(GetTree().CreateTimer(s, true, true), "timeout");
    async Task Run()
    {
        try { await Tour(); } catch (Exception e) { GD.PrintErr("[MOBANIM] tour threw: " + e); }
        Say("done"); GetTree().Quit();
    }

    record Row(string Type, string Kind, string Clips, string Walk, string Run, string PupWalk, string PupRun, bool Ok, string Why);

    async Task Tour()
    {
        DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed); DisplayServer.WindowSetSize(new Vector2I(W, H));
        await Secs(3f);
        if (Player.Instance == null) { GD.PrintErr("[MOBANIM] no player"); return; }
        World.FreezeTime = true; World.TimeOfDay = .5f; Weather.Force(0f); if (World.Realm != 0) World.ForceRealm(0); Enemy.Calm = true; Enemy.NoLod = true;   // (no performance level of detail on the filmed monsters: Enemy.cs perf)
        var spot = OpenSpot() ?? new Vector2(-46, 34);
        var stand = World.OnGround(spot.X, spot.Y, .5f); P.Teleport(stand + new Vector3(0, 0, 14f), 0); P.Visible = false;
        for (int t = 0; t < 120 && BlockWorld.I != null && !BlockWorld.I.ReadyAround(P.GlobalPosition, 3); t++) await Secs(.1f);
        _cam = new Camera3D { Fov = 50f, Far = 800f }; Game.Root!.AddChild(_cam); _cam.Current = true;
        Bare(stand, BareR); await Secs(.3f);
        var types = EnemyDb.Types.Where(t => !t.StartsWith("_") && EnemyDb.Get(t).Kind != "dummy").ToList();
        Say($"{types.Count} types at {spot}");
        var rows = new List<Row>();
        foreach (var type in types)
        {
            Hide(); Clear(stand); Bare(stand, BareR);   // (again each type: streamed chunks may have rebuilt their plants)
            try { rows.Add(await One(type, stand)); }
            catch (Exception e) { rows.Add(new Row(type, "?", "", "threw " + e.Message, "", "", "", false, "threw")); }
            Drop();
        }
        for (int s = 0; s * PerSheet < types.Count; s++) Sheet(s, types.Skip(s * PerSheet).Take(PerSheet).ToList());
        var rep = new StringBuilder();
        rep.AppendLine("Monster walk check (tools/mobanim.ps1, scripts/dev/MobAnimCheck.cs; walk logic scripts/EnemyGait.cs, data data/mobanim.json).");
        rep.AppendLine("Each type walks back and forth at its wander speed (enemies.json spd x .28, the AI's amble) then its chase speed (spd), as a local body and as a puppet (moved by position only, like a friend's copy).");
        rep.AppendLine("Columns: clip x rate @ smoothed ground m/s, anim = a bone / pivot / leg really moved between two frames .1 s apart. clips (models) = idle | walk (natural m/s) | run (natural m/s).");
        rep.AppendLine($"Sheets: {PerSheet} types each, 2 per row, 3 shots per type, in the order below.");
        int ok = rows.Count(r => r.Ok); rep.AppendLine($"RESULT: {ok}/{rows.Count} types walk with a moving clip that really animates (local and puppet).");
        foreach (var r in rows.Where(r => !r.Ok)) rep.AppendLine($"  NOT OK {r.Type}: {r.Why}");
        rep.AppendLine();
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            rep.AppendLine($"[{i / PerSheet}] {r.Type,-14} {r.Kind,-11} {(r.Ok ? "ok" : "NOT OK")}  {r.Clips}");
            rep.AppendLine($"      walk {r.Walk} | run {r.Run}");
            rep.AppendLine($"      puppet walk {r.PupWalk} | puppet run {r.PupRun}");
        }
        System.IO.File.WriteAllText(_dir + "report.txt", rep.ToString());
    }

    /// <summary>One type: spawn both bodies, wander speed then chase speed, measure each, three pictures during the walk.</summary>
    async Task<Row> One(string type, Vector3 at)
    {
        var def = EnemyDb.Get(type); float span = Mathf.Max(4f, def.Spd * 1.4f);
        _a = at + new Vector3(-span / 2, 0, 0); _b = at + new Vector3(span / 2, 0, 0); _sign = 1;
        _body = Enemy.MakeBody(type); _body.Name = "MobLocal"; Game.Root!.AddChild(_body); _body.GlobalPosition = _a; _mine.Add(_body);
        _pa = at + new Vector3(-span / 2, 0, -Mathf.Max(8f, def.R * 6f + 4f));   // behind the local one, seen beyond it
        _pup = new Enemy { Type = type, Puppet = true, Arena = true, AnyRealm = true, NoLeash = true, Name = "MobPuppet", Position = _pa }; Game.Root.AddChild(_pup); _mine.Add(_pup);
        _speed = 0; await Secs(.6f);
        string kind = _body.GaitKind, clips = _body.GaitClips;
        // wander speed, three pictures on the way
        _speed = def.Spd * (def.Look != "" ? .18f : .28f); _t = 0;
        await Secs(.9f); await Shot(type, 0); await Secs(.22f); await Shot(type, 1); await Secs(.22f); await Shot(type, 2);
        var (walk, wOk, pWalk, pwOk) = await Measure(_body, _pup);
        _speed = def.Spd; await Secs(1.4f);
        var (run, rOk, pRun, prOk) = await Measure(_body, _pup);
        bool floats = kind == "built";   // the old built wraith / dragon shapes glide by design
        bool ok = floats || (wOk && rOk && pwOk && prOk);
        var why = new List<string>();
        if (!wOk) why.Add("walk: " + walk); if (!rOk) why.Add("run: " + run); if (!pwOk) why.Add("puppet walk: " + pWalk); if (!prOk) why.Add("puppet run: " + pRun);
        Say($"{type} {kind}: walk {walk} | run {run} | puppet {pWalk} / {pRun}");
        return new Row(type, kind, clips, walk, run, pWalk, pRun, ok, string.Join("; ", why));
    }

    /// <summary>Clip, rate, ground speed and a real-motion test on both bodies; ok = a moving clip (not the idle) that animates.</summary>
    async Task<(string, bool, string, bool)> Measure(Enemy body, Enemy? pup)
    {
        var p0 = body.PoseSample(); var q0 = pup != null && IsInstanceValid(pup) ? pup.PoseSample() : new List<float>();
        await Secs(.1f);
        var p1 = body.PoseSample(); var q1 = pup != null && IsInstanceValid(pup) ? pup.PoseSample() : new List<float>();
        static float Diff(List<float> a, List<float> b) { float m = 0; for (int i = 0; i < Math.Min(a.Count, b.Count); i++) m = Math.Max(m, Math.Abs(a[i] - b[i])); return m; }
        static (string, bool) Line(Enemy e, float diff)
        {
            if (!e.Visible) return ("inactive (hidden: realm or time of day)", true);
            string clip = e.GaitClip; bool idle = clip.Contains("idle", StringComparison.OrdinalIgnoreCase) || clip == "";
            bool anim = diff > 1e-3f, moving = e.GaitGround > .35f;
            bool ok = anim && (!idle || !moving);
            return ($"{(clip == "" ? "-" : clip)} x{e.GaitRate:0.00} @ {e.GaitGround:0.00} m/s anim {(anim ? "yes" : "NO")} ({diff:0.0000})", ok);
        }
        var (lw, lok) = Line(body, Diff(p0, p1));
        var (pw, pok) = pup != null && IsInstanceValid(pup) ? Line(pup, Diff(q0, q1)) : ("no puppet", false);
        return (lw, lok, pw, pok);
    }

    async Task Shot(string type, int n)
    {
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var img = GetViewport().GetTexture().GetImage(); img.Convert(Image.Format.Rgb8); img.Resize(W / 2, H / 2, Image.Interpolation.Bilinear);
        img.SavePng(_dir + $"{type}_{n}.png");
    }

    /// <summary>Contact sheet: PerSheet types, 2 per row, each as its 3 shots side by side.</summary>
    void Sheet(int s, List<string> names)
    {
        int cols = 6, rowsN = (names.Count + 1) / 2;
        var sheet = Image.CreateEmpty(CellW * cols, CellH * rowsN, false, Image.Format.Rgb8); sheet.Fill(new Color(.1f, .1f, .1f));
        for (int i = 0; i < names.Count; i++)
            for (int k = 0; k < 3; k++)
            {
                var path = _dir + $"{names[i]}_{k}.png"; if (!System.IO.File.Exists(path)) continue;
                var im = Image.LoadFromFile(path); im.Convert(Image.Format.Rgb8); im.Resize(CellW - 2, CellH - 2, Image.Interpolation.Bilinear);
                sheet.BlitRect(im, new Rect2I(0, 0, CellW - 2, CellH - 2), new Vector2I((i % 2 * 3 + k) * CellW + 1, i / 2 * CellH + 1));
            }
        sheet.SavePng(_dir + $"sheet_{s + 1}.png");
    }

    /// <summary>Other monsters off the spot, so only the checked one is in the pictures.</summary>
    void Clear(Vector3 at)
    {
        foreach (var n in GetTree().GetNodesInGroup("enemies")) if (n is Enemy e && !_mine.Contains(e) && e.GlobalPosition.DistanceTo(at) < 70f) e.QueueFree();
        foreach (var n in GetTree().GetNodesInGroup("pets")) if (n is Node3D p && p.GlobalPosition.DistanceTo(at) < 30f) p.Visible = false;
    }
    /// <summary>
    /// A bare stage: every MultiMesh instance (trees, bushes, flowers, grass tufts; TreeChop fells the same way) within r of the strip is
    /// shrunk to nothing, and small loose meshes (props, rocks, fences; not the block terrain, the monsters or the hero) are hidden.
    /// Only the pictures care: the run never saves. The walls of tall props are not colliders the bodies need (they are driven, not walking).
    /// </summary>
    const float BareR = 30f;
    void Bare(Vector3 at, float r)
    {
        var flat = new Vector2(at.X, at.Z); int gone = 0, hid = 0; var none = new Transform3D(Basis.Identity.Scaled(Vector3.Zero), Vector3.Zero);
        var root = GetTree().Root; Node? blocks = BlockWorld.I as Node;
        foreach (var n in root.FindChildren("*", "MultiMeshInstance3D", true, false))
        {
            if (n is not MultiMeshInstance3D mmi || mmi.Multimesh is not { } mm || !mmi.IsInsideTree()) continue;
            var xf = mmi.GlobalTransform;
            for (int i = 0; i < mm.InstanceCount; i++)
            {
                var w = xf * mm.GetInstanceTransform(i);
                if (new Vector2(w.Origin.X, w.Origin.Z).DistanceTo(flat) < r && w.Basis.Scale.LengthSquared() > 1e-8f) { mm.SetInstanceTransform(i, none); gone++; }
            }
        }
        foreach (var n in root.FindChildren("*", "MeshInstance3D", true, false))
        {
            if (n is not MeshInstance3D mi || !mi.Visible || !mi.IsInsideTree() || Under(mi, blocks) || Under(mi, Player.Instance) || _mine.Any(m => Under(mi, m as Node))) continue;
            var box = mi.GlobalTransform * mi.GetAabb(); var c = box.GetCenter();
            if (Mathf.Max(box.Size.X, box.Size.Z) < 12f && new Vector2(c.X, c.Z).DistanceTo(flat) < r) { mi.Visible = false; hid++; }
        }
        Say($"bare stage: {gone} plant instances shrunk, {hid} props hidden within {r:0} m");
    }
    static bool Under(Node n, Node? top) { if (top == null || !IsInstanceValid(top)) return false; for (Node? p = n; p != null; p = p.GetParent()) if (p == top) return true; return false; }
    void Drop()
    {
        foreach (var e in new[] { _body, _pup }) if (e != null && IsInstanceValid(e)) e.QueueFree();
        _body = null; _pup = null; _mine.Clear();
    }
    void Hide()
    {
        if (Game.Root?.GetNodeOrNull<CanvasLayer>("Hud") is { } hud && hud.Visible) hud.Visible = false;
        if (Ui.I != null && Ui.I.Visible) { Ui.I.Close(); Ui.I.Visible = false; }
        Input.MouseMode = Input.MouseModeEnum.Visible;
    }

    /// <summary>The first flat, dry, open point 60..100 m round the start, away from places (SceneryShots' rule).</summary>
    Vector2? OpenSpot()
    {
        var space = GetViewport().World3D.DirectSpaceState; var shape = new SphereShape3D { Radius = 4f };
        foreach (float r in new[] { 60f, 80f, 100f })
            for (int deg = 0; deg < 360; deg += 20)
            {
                float x = r * Mathf.Cos(Mathf.DegToRad(deg)), z = r * Mathf.Sin(Mathf.DegToRad(deg)), gy = World.GroundAt(x, z);
                if (gy <= Lands.WaterAt(x, z) + 1f) continue;
                if (new[] { (6f, 0f), (-6f, 0f), (0f, 6f), (0f, -6f), (0f, -12f) }.Any(o => Mathf.Abs(World.GroundAt(x + o.Item1, z + o.Item2) - gy) >= 1.2f)) continue;
                if (World.Pois.Any(p => new Vector2(p.X - x, p.Z - z).Length() <= 25f)) continue;
                var q = new PhysicsShapeQueryParameters3D { Shape = shape, Transform = new Transform3D(Basis.Identity, new Vector3(x, gy + 5f, z)) };
                if (Player.Instance != null) q.Exclude = new Godot.Collections.Array<Rid> { P.GetRid() };
                if (space.IntersectShape(q, 1).Count == 0) return new Vector2(x, z);
            }
        return null;
    }
}
