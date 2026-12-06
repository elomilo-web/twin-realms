using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Godot;

namespace TwinRealms;

/// <summary>
/// AutoPlay's detectors (docs/AUTOPLAY.md lists them): engine errors and warnings and C# exceptions (a custom Logger), the hero out of the
/// world / inside geometry / stuck / NaN, the camera inside geometry or behind a wall or under the ground, frame spikes and FPS, memory and
/// node growth per phase, monsters frozen / sliding / falling / never arriving / corpses left, menus that did not open or close, clipped or
/// off-screen text, blank or magenta pictures, and odd numbers (damage, health, mana, stamina, cooldowns, vanished items, quests).
/// </summary>
public partial class AutoPlay
{
    // ================================================================ issues
    public sealed class IssueRec
    {
        public double Time; public string Phase = "", Kind = "", Severity = "", Detail = "", Shot = "", Position = "", Bt = "";
        public int Count = 1;   // (grouped in the report: same kind and detail with the numbers taken out)
    }
    readonly List<IssueRec> _issues = new();
    readonly Dictionary<string, (IssueRec first, int n)> _groups = new();
    readonly Dictionary<string, double> _lastShotByKind = new();
    int _shotN, _issueShots;
    static readonly Regex Digits = new(@"-?\d+(\.\d+)?");
    public static int SevRank(string s) => s switch { "critical" => 0, "high" => 1, "medium" => 2, "low" => 3, _ => 4 };

    /// <summary>Records an issue (grouped by kind + detail without numbers; the first 25 of a group are kept whole). shotOk: a picture of it
    /// (rate-limited: one per kind every 8 s, 220 at most).</summary>
    public void Issue(string severity, string kind, string detail, string bt = "", bool shotOk = false)
    {
        string key = kind + "|" + Digits.Replace(detail, "#");
        var rec = new IssueRec { Time = Now, Phase = _phase, Kind = kind, Severity = severity, Detail = detail, Bt = bt, Position = HasHero ? Fmt(P.GlobalPosition) : "" };
        if (_groups.TryGetValue(key, out var g)) { _groups[key] = (g.first, g.n + 1); g.first.Count = g.n + 1; if (g.n >= 25) return; }
        else _groups[key] = (rec, 1);
        _issues.Add(rec);
        if (_issues.Count <= 6000) Timeline($"ISSUE [{severity}] {kind}: {detail}");
        if (severity is "critical" or "high") Say($"ISSUE [{severity}] {kind}: {detail}");
        bool wantShot = shotOk || severity != "info";   // every issue gets a picture, rate-limited per kind
        if (wantShot && !_over && _issueShots < 220 && (!_lastShotByKind.TryGetValue(kind, out var lt) || Now - lt > 8))
        {
            _lastShotByKind[kind] = Now; _issueShots++;
            string file = NextShotName("issue_" + kind); rec.Shot = file; _ = ShotFile(file, false);
        }
    }

    // ================================================================ screenshots
    string NextShotName(string what) => $"{++_shotN:0000}_{_phase}_{Regex.Replace(what, "[^A-Za-z0-9_-]", "_")}.png";
    ulong _shotFrame;
    /// <summary>A screenshot (half size) in shots/, checked for blank and magenta pictures. Returns the file name.</summary>
    public async Task<string> Shot(string what, bool check = true)
    {
        string file = NextShotName(what); await ShotFile(file, check); return file;
    }
    async Task ShotFile(string file, bool check)
    {
        try
        {
            var draw = PostDraw(); await Task.WhenAny(draw, Delay(2f));
            if (!draw.IsCompleted) { Issue("high", "no_frame_drawn", "no frame was drawn within 2 s while taking a picture (the renderer stalled)"); return; }
            var img = GetViewport().GetTexture().GetImage(); _shotFrame = Engine.GetProcessFrames();
            if (img == null || img.IsEmpty()) return;
            img.Convert(Image.Format.Rgb8);
            // a full-size copy to inspect details in (the half-size picture hid the hero's tail, faces, seams): shots_full/<name>.jpg
            DirAccess.MakeDirRecursiveAbsolute(Dir + "shots_full"); img.SaveJpg(Dir + "shots_full/" + System.IO.Path.ChangeExtension(file, ".jpg"), .88f);
            img.Resize(W / 2, H / 2, Image.Interpolation.Bilinear);
            img.SavePng(Dir + "shots/" + file);
            if (check) PictureCheck(img, file);
        }
        catch (Exception e) { GD.PrintErr("[AUTOPLAY] screenshot failed: " + e.Message); }
    }
    async Task PostDraw() => await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);

    /// <summary>A near-uniform picture (nothing drawn) or one with magenta (a missing texture or a broken shader).</summary>
    void PictureCheck(Image img, string file)
    {
        var d = img.GetData(); int w = img.GetWidth(), h = img.GetHeight(); double sum = 0, sq = 0; long n = 0, mag = 0;
        for (int y = 0; y < h; y += 3) for (int x = 0; x < w; x += 3)
            {
                int i = (y * w + x) * 3; byte r = d[i], g = d[i + 1], b = d[i + 2]; double l = .2126 * r + .7152 * g + .0722 * b;
                sum += l; sq += l * l; n++; if (r > 200 && b > 200 && g < 70) mag++;
            }
        if (n == 0) return; double mean = sum / n, sd = Math.Sqrt(Math.Max(0, sq / n - mean * mean));
        if (sd < 3.5 && !LoadScreen.Busy) AddPicIssue("high", "blank_screen", $"picture {file} is near-uniform (mean luma {mean:0}, spread {sd:0.0}): nothing drawn" + (Ui.AnyOpen ? $" (menu '{Ui.I!.PanelName}' open)" : ""), file);
        double mp = 100.0 * mag / n;
        if (mp > .4) AddPicIssue("medium", "magenta_pixels", $"picture {file} is {mp:0.0}% magenta (a missing texture or shader error?)", file);
    }
    void AddPicIssue(string sev, string kind, string detail, string file) { Issue(sev, kind, detail); if (_issues.Count > 0 && _issues[^1].Kind == kind && _issues[^1].Shot == "") _issues[^1].Shot = file; }

    // ================================================================ engine log: errors, warnings, exceptions
    internal sealed record LogLine(string Kind, string Sev, string Msg, string Where, string Bt);
    internal static readonly ConcurrentQueue<LogLine> LogQ = new();
    AutoPlayLog? _logger; bool _loggerOn;

    void HookLogs()
    {
        try { _logger = new AutoPlayLog(); OS.AddLogger(_logger); _loggerOn = true; }
        catch (Exception e) { _loggerOn = false; GD.Print("[AUTOPLAY] no custom logger (" + e.Message + "): godot.log is read at the end"); }
        AppDomain.CurrentDomain.UnhandledException += OnUnhandled;
        TaskScheduler.UnobservedTaskException += OnUnobserved;
    }
    void UnhookLogs()
    {
        try { if (_logger != null) OS.RemoveLogger(_logger); } catch { }
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandled; TaskScheduler.UnobservedTaskException -= OnUnobserved;
    }
    static void OnUnhandled(object? s, UnhandledExceptionEventArgs a) => LogQ.Enqueue(new LogLine("csharp_exception", "critical", "unhandled: " + (a.ExceptionObject as Exception)?.Message, "", a.ExceptionObject?.ToString() ?? ""));
    static void OnUnobserved(object? s, UnobservedTaskExceptionEventArgs a) { if (a.Exception.InnerException is PhaseAbort) return; LogQ.Enqueue(new LogLine("csharp_exception", "high", "unobserved task exception: " + a.Exception.InnerException?.Message, "", a.Exception.ToString())); }
    void DrainLogs()
    {
        int k = 0;
        while (LogQ.TryDequeue(out var l) && k++ < 400) Issue(l.Sev, l.Kind, l.Msg + (l.Where != "" ? "  at " + l.Where : ""), l.Bt, shotOk: l.Sev == "critical");
    }
    /// <summary>No logger: the errors and warnings in this run's user://logs/godot.log instead.</summary>
    void TailGodotLog()
    {
        if (_loggerOn) return;
        try
        {
            string path = ProjectSettings.GlobalizePath("user://logs/godot.log"); if (!System.IO.File.Exists(path)) return;
            using var fs = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite); using var sr = new System.IO.StreamReader(fs);
            string? line; string last = "";
            while ((line = sr.ReadLine()) != null)
            {
                if (line.StartsWith("ERROR:") || line.StartsWith("SCRIPT ERROR:")) Issue("high", "godot_error", line, last);
                else if (line.StartsWith("WARNING:")) Issue("low", "godot_warning", line);
                else if (line.Contains("Exception:") && !line.StartsWith("[AUTOPLAY]")) Issue("critical", "csharp_exception", line);
                last = line;
            }
        }
        catch (Exception e) { GD.Print("[AUTOPLAY] reading godot.log failed: " + e.Message); }
    }

    // ================================================================ per-phase stats
    public sealed class PhaseStats
    {
        public string Name = "", What = ""; public double T0, T1; public long Frames; public double FrameMs, WorstMs; public int Spikes50, Spikes150, LoadFrames;
        public long Nodes0, Nodes1, Orphans0, Orphans1, Objects0, Objects1, Resources0, Resources1; public double Mem0, Mem1, Vid0, Vid1;
        public int Presses0, Clicks0, Presses, Clicks, Swings0, Kills0, Shortcuts0, Unsticks0, Casts0; public string Notes = "";
        public int Swings, KillsN, ShortcutsN, UnsticksN, Casts;
        public List<string> Did = new();
        public double Fps => FrameMs > 0 ? Frames * 1000.0 / FrameMs : 0;
    }
    public readonly List<PhaseStats> Stats = new();
    PhaseStats? _ps;
    static double Mon(Performance.Monitor m) => Performance.GetMonitor(m);
    void BeginPhaseStats(string name, string what)
    {
        _ps = new PhaseStats { Name = name, What = what, T0 = Now, Nodes0 = (long)Mon(Performance.Monitor.ObjectNodeCount), Orphans0 = (long)Mon(Performance.Monitor.ObjectOrphanNodeCount), Objects0 = (long)Mon(Performance.Monitor.ObjectCount), Resources0 = (long)Mon(Performance.Monitor.ObjectResourceCount), Mem0 = Mon(Performance.Monitor.MemoryStatic) / 1048576.0, Vid0 = Mon(Performance.Monitor.RenderVideoMemUsed) / 1048576.0, Presses0 = Presses, Clicks0 = Clicks, Swings0 = Swings, Kills0 = Kills, Shortcuts0 = Shortcuts, Unsticks0 = Unsticks, Casts0 = SkillCasts }; _lateAtStart = LateBuild.Count > 0 || SceneryLod.Pending > 0;
        Stats.Add(_ps); _itemsAtStart = QuietPhases.Contains(name) ? ItemSet() : null;
    }
    static readonly HashSet<string> QuietPhases = new() { "move", "camera", "travel", "updraft", "sleep", "mount" };
    HashSet<Item>? _itemsAtStart;
    static HashSet<Item> ItemSet()
    {
        var s = new HashSet<Item>(ReferenceEqualityComparer.Instance); var d = Game.D;
        foreach (var i in d.Inv) if (i != null) s.Add(i); foreach (var i in d.Eq.Values) if (i != null) s.Add(i); foreach (var i in d.Stash) if (i != null) s.Add(i);
        return s;
    }
    void EndPhaseStats()
    {
        DrainLogs();
        var p = _ps; if (p == null) return; p.T1 = Now;
        p.Nodes1 = (long)Mon(Performance.Monitor.ObjectNodeCount); p.Orphans1 = (long)Mon(Performance.Monitor.ObjectOrphanNodeCount); p.Objects1 = (long)Mon(Performance.Monitor.ObjectCount); p.Resources1 = (long)Mon(Performance.Monitor.ObjectResourceCount);
        p.Mem1 = Mon(Performance.Monitor.MemoryStatic) / 1048576.0; p.Vid1 = Mon(Performance.Monitor.RenderVideoMemUsed) / 1048576.0;
        p.Presses = Presses - p.Presses0; p.Clicks = Clicks - p.Clicks0; p.Swings = Swings - p.Swings0; p.KillsN = Kills - p.Kills0; p.ShortcutsN = Shortcuts - p.Shortcuts0; p.UnsticksN = Unsticks - p.Unsticks0; p.Casts = SkillCasts - p.Casts0;
        // leaks: what one phase left behind (the dungeon and lair phases free their floor on the way out, so their numbers should fall back)
        if (p.Orphans1 - p.Orphans0 > 300) Issue("medium", "leak_orphans", $"phase {p.Name}: orphan nodes {p.Orphans0} -> {p.Orphans1} (nodes made and never freed or added)");
        bool lateNow = LateBuild.Count > 0 || SceneryLod.Pending > 0;   // the far lands still building (they come in after the world shows): not a leak
        // nodes, resources and memory swing with where the hero is (24k-30k nodes, ~950 MB: round 22), so one phase's rise is not a leak.
        // A leak: the same place (phase ends within 120 m of each other, same realm, out of dungeons) seen 3+ times, rising every time
        if (p.Name is not ("create" or "start") && HasHero && !Dungeon.Active && !lateNow)
        {
            var here = P.GlobalPosition; int realm = World.Realm;
            _placeSamples.Add((here, realm, p.Nodes1, p.Resources1, p.Mem1, p.Name));
            var same = _placeSamples.Where(s => s.realm == realm && Flat(s.at - here) < 120f).ToList();
            if (same.Count >= 3)
            {
                var last = same.TakeLast(3).ToList();
                bool Rising(Func<(Vector3 at, int realm, long nodes, long res, double mem, string ph), double> f, double min) => f(last[0]) < f(last[1]) && f(last[1]) < f(last[2]) && f(last[2]) - f(last[0]) > min;
                string where = $"near {Fmt(here)}, phases {string.Join(", ", last.Select(s => s.ph))}";
                if (Rising(s => s.nodes, 4000)) Issue("low", "leak_nodes", $"nodes rose each of the last 3 times here ({where}): {string.Join(" -> ", last.Select(s => s.nodes))}");
                if (Rising(s => s.res, 3000)) Issue("low", "leak_resources", $"resources (meshes, materials, textures) rose each of the last 3 times here ({where}): {string.Join(" -> ", last.Select(s => s.res))}");
                if (Rising(s => s.mem, 300)) Issue("low", "leak_memory", $"engine memory rose each of the last 3 times here ({where}): {string.Join(" -> ", last.Select(s => s.mem.ToString("0")))} MB");
            }
        }
        if (_itemsAtStart != null && HasHero)
        {
            var now = ItemSet(); var gone = _itemsAtStart.Where(i => !now.Contains(i)).ToList();
            if (gone.Count > 0) Issue("high", "items_vanished", $"phase {p.Name} (nothing sold, crafted or dropped): {gone.Count} item(s) left the pack, gear and storage: {string.Join(", ", gone.Take(5).Select(i => i.Name))}");
        }
        _itemsAtStart = null;
        Say($"phase {p.Name}: {p.Fps:0} fps, worst frame {p.WorstMs:0} ms, {p.Spikes50} frames over 50 ms");
    }
    bool _lateAtStart;
    readonly List<(Vector3 at, int realm, long nodes, long res, double mem, string ph)> _placeSamples = new();
    /// <summary>A solid block within 1.5 m under a point (a floor to stand on: caves, spawner rooms).</summary>
    static bool SolidBelow(Vector3 p)
    {
        if (BlockWorld.I?.Area is not { } a) return false;
        int x = Blocks.Cell(p.X), z = Blocks.Cell(p.Z), y0 = Blocks.Cell(p.Y + .1f);
        for (int y = y0; y >= Blocks.Cell(p.Y - 1.5f); y--) { byte id = a.Get(x, y, z); if (id != 0 && id != 255) return true; }
        return false;
    }
    public void Did(string what) { _ps?.Did.Add(what); Timeline("did: " + what); }

    // ================================================================ every frame: frame time; four times a second: the detectors
    readonly Stopwatch _frameSw = Stopwatch.StartNew(); double _lastFrameMs = -1, _tickAcc, _periodicShot, _hudCheck; int _quietFrames;
    readonly List<(double t, double ms)> _spikeLog = new();
    void DetectFrame(double delta)
    {
        double now = _frameSw.Elapsed.TotalMilliseconds, ms = _lastFrameMs < 0 ? 0 : now - _lastFrameMs; _lastFrameMs = now;
        if (_ps != null && ms > 0)
        {
            bool loading = LoadScreen.Busy || Engine.GetProcessFrames() - _shotFrame < 3 || _quietFrames > 0;
            if (_quietFrames > 0) _quietFrames--;
            if (loading) _ps.LoadFrames++;
            else
            {
                _ps.Frames++; _ps.FrameMs += ms; _ps.WorstMs = Math.Max(_ps.WorstMs, ms);
                if (ms > 50) _ps.Spikes50++;
                if (ms > 150) { _ps.Spikes150++; Issue(ms > 500 ? "high" : "medium", ms > 500 ? "hitch" : "frame_spike", $"a {ms:0} ms frame ({(ms > 500 ? "a hitch: the game froze" : "a visible stutter")}) {(Player.Instance != null && IsInstanceValid(Player.Instance) && Dungeon.Active ? "in a dungeon" : "")}", shotOk: false); }
            }
        }
        if (_over) return;
        DrainLogs();
        _tickAcc += delta; if (_tickAcc < .25) return; float dt = (float)_tickAcc; _tickAcc = 0;
        try { DetectTick(dt); } catch (Exception e) { Issue("low", "detector_threw", "a detector threw: " + e.Message, e.ToString()); }
        _periodicShot += dt; if (_periodicShot >= 20 && HasHero) { _periodicShot = 0; _ = Shot("every20s"); }
        _hudCheck += dt; if (_hudCheck >= 30 && HasHero && !Ui.AnyOpen) { _hudCheck = 0; if (Game.Root?.GetNodeOrNull<CanvasLayer>("Hud") is { } hud) CheckText(hud, "hud"); }
    }
    /// <summary>Frames the next n frames as loading (a teleport, a floor being built): their times do not count as spikes.</summary>
    public void Quiet(int frames = 30) => _quietFrames = Math.Max(_quietFrames, frames);

    // ---------------------------------------------------------------- the hero, the camera, the numbers
    Vector3 _stuckAnchor; float _stuckT, _noGroundT, _insideT, _camInT, _camWallT, _camUnderT; bool _wasLoading; ulong _loadMs0;
    readonly Dictionary<string, (double t, float cd)> _casts = new();
    public void NoteCast(string id) => _casts[id] = (Now, Skills.Compute(id).Cd);
    readonly List<float> _loads = new();
    public void NoteLoad(float secs) { if (secs > .5f) _loads.Add(secs); }

    void DetectTick(float dt)
    {
        // loading screens: how long each was up
        bool busy = LoadScreen.Busy;
        if (busy && !_wasLoading) _loadMs0 = Time.GetTicksMsec();
        if (!busy && _wasLoading) { float s = (Time.GetTicksMsec() - _loadMs0) / 1000f; _loads.Add(s); Timeline($"loading screen {s:0.0} s"); if (s > 20) Issue("medium", "slow_load", $"a loading screen stayed {s:0} s"); }
        _wasLoading = busy;
        if (!HasHero || busy) return;
        var p = P; var pos = p.GlobalPosition; var d = Game.D;
        if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || !float.IsFinite(pos.Z)) { Issue("critical", "hero_nan", "the hero's position is not a number"); return; }
        // numbers
        if (!float.IsFinite(p.Hp) || p.Hp < -0.01f || p.Hp > d.MaxHp() + .5f) Issue("high", "hp_out_of_range", $"hero health {p.Hp} outside 0..{d.MaxHp()}");
        if (!float.IsFinite(p.Mp) || p.Mp < -0.01f || p.Mp > d.MaxMp() + .5f) Issue("high", "mp_out_of_range", $"hero mana {p.Mp} outside 0..{d.MaxMp()}");
        if (!float.IsFinite(p.St) || p.St < -0.01f || p.St > d.MaxSt() + .5f) Issue("medium", "st_out_of_range", $"hero stamina {p.St} outside 0..{d.MaxSt()}");
        if (p.Dead && p.Hp > 1f) Issue("medium", "dead_with_hp", $"the hero is dead with {p.Hp:0} health");
        if (d.Gold < 0) Issue("high", "gold_negative", $"gold is {d.Gold}");
        foreach (var (id, c) in _casts.ToList())
            if (Now - c.t > Math.Max(30, c.cd * 2 + 10) && p.CdOf(id) > 0.01f) { Issue("high", "cooldown_stuck", $"skill {id}: still on cooldown ({p.CdOf(id):0.0} s left) {Now - c.t:0} s after it was cast (its cooldown is {c.cd:0.0} s)"); _casts.Remove(id); }
            else if (p.CdOf(id) <= 0.01f) _casts.Remove(id);
        if (p.Dead) { _stuckT = 0; return; }
        // out of the world: far below the ground, or nothing at all under the hero
        var space = p.GetWorld3D().DirectSpaceState; var ex = new Godot.Collections.Array<Rid> { p.GetRid() };
        if (Dungeon.Active ? pos.Y < Dungeon.Origin.Y - 80f : pos.Y < World.GroundAt(pos.X, pos.Z) - 60f && pos.Y < -40f)
        { Issue("critical", "fell_out_of_world", $"the hero is at y {pos.Y:0} (ground {(Dungeon.Active ? Dungeon.Origin.Y : World.GroundAt(pos.X, pos.Z)):0})", shotOk: true); }
        bool airborne = !p.IsOnFloor() && !p.Swimming && !p.Flying && !p.Mounted;
        if (airborne && space.IntersectRay(PhysicsRayQueryParameters3D.Create(pos + Vector3.Up * .5f, pos + Vector3.Down * 400f, 1, ex)).Count == 0)
        { _noGroundT += dt; if (_noGroundT > 1.5f) { Issue("high", "no_ground_below", $"nothing solid under the hero for {_noGroundT:0.0} s at {Fmt(pos)}", shotOk: true); _noGroundT = -10f; } }
        else _noGroundT = Mathf.Min(_noGroundT, 0) + (_noGroundT < 0 ? dt : 0);
        // inside solid geometry: a shrunk copy of the hero's body overlapping a static body (twice in a row)
        if (Inside(p, space, ex)) { _insideT += dt; if (_insideT >= .5f) { Issue("high", "hero_in_geometry", $"the hero's body is inside solid geometry at {Fmt(pos)}", shotOk: true); _insideT = -20f; } }
        else if (_insideT > 0) _insideT = 0; else if (_insideT < 0) _insideT += dt;
        // stuck: a move key held, no menu, not busy, and no movement for 3 s
        bool moving = _held.Contains(Inputs.Forward) || _held.Contains(Inputs.Back) || _held.Contains(Inputs.Left) || _held.Contains(Inputs.Right);
        if (moving && !Ui.AnyOpen && !p.Busy && !LairIntro.Active)
        {
            if (_stuckT == 0) _stuckAnchor = pos;
            _stuckT += dt;
            if (pos.DistanceTo(_stuckAnchor) > .35f) { _stuckT = 0; }
            // held by a fight is not stuck: a fight on, or a hunting monster within 3 m (bodies, swings, staggers; round 14: a bandit camp)
            else if (_stuckT >= 3f && (FightOn ? "a fight is on" : MoveExcuse(3f)) is { } why) { Timeline($"held 3 s without moving, not counted as stuck ({why})"); _stuckT = 0; }
            else if (_stuckT >= 3f) { Issue("medium", "hero_stuck", $"a move key held 3 s and the hero did not move (at {Fmt(pos)}{(p.Swimming ? ", swimming" : "")}{(p.IsOnFloor() ? "" : ", not on the floor")})", shotOk: true); _stuckT = 0; }
        }
        else _stuckT = 0;
        CameraChecks(p, space, dt);
        MonsterChecks(dt);
        NumberChecks();
    }

    static bool Inside(Player p, PhysicsDirectSpaceState3D space, Godot.Collections.Array<Rid> ex)
    {
        CollisionShape3D? cs = null; foreach (var c in p.GetChildren()) if (c is CollisionShape3D s && !s.Disabled) { cs = s; break; }
        if (cs?.Shape == null) return false;
        Shape3D probe = cs.Shape switch
        {
            CapsuleShape3D c => new CapsuleShape3D { Radius = c.Radius * .55f, Height = Mathf.Max(c.Radius * 1.2f, c.Height * .6f) },
            SphereShape3D s => new SphereShape3D { Radius = s.Radius * .55f },
            BoxShape3D b => new BoxShape3D { Size = b.Size * .55f },
            CylinderShape3D y => new CylinderShape3D { Radius = y.Radius * .55f, Height = y.Height * .6f },
            _ => new SphereShape3D { Radius = .2f },
        };
        var q = new PhysicsShapeQueryParameters3D { Shape = probe, Transform = cs.GlobalTransform, CollisionMask = 1, Exclude = ex, CollideWithAreas = false };
        foreach (var hit in space.IntersectShape(q, 4))
            if (hit["collider"].AsGodotObject() is CollisionObject3D co && co is not CharacterBody3D && co is not RigidBody3D) return true;
        return false;
    }

    void CameraChecks(Player p, PhysicsDirectSpaceState3D space, float dt)
    {
        if (p.Rig?.Camera is not { } cam || !cam.Current || p.Rig.FirstPerson || LairIntro.Active || p.BackstabCine) { _camInT = _camWallT = _camUnderT = 0; return; }
        var cp = cam.GlobalPosition; var ex = new Godot.Collections.Array<Rid> { p.GetRid() };
        var q = new PhysicsShapeQueryParameters3D { Shape = new SphereShape3D { Radius = .06f }, Transform = new Transform3D(Basis.Identity, cp), CollisionMask = 1, Exclude = ex };
        if (space.IntersectShape(q, 1).Count > 0) { _camInT += dt; if (_camInT >= .75f) { Issue("medium", "camera_in_geometry", $"the camera is inside solid geometry at {Fmt(cp)}", shotOk: true); _camInT = -15f; } }
        else if (_camInT > 0) _camInT = 0; else if (_camInT < 0) _camInT += dt;
        // the same test CameraRig.SightClear makes: a monster, a friend or a horse (character and rigid bodies) passing between is not a wall;
        // those are stepped past (up to 4) and the ray asked again
        var chest = p.GlobalPosition + Vector3.Up * 1.2f; var rex = new Godot.Collections.Array<Rid>(ex); Godot.Collections.Dictionary r = new();
        for (int k = 0; k < 5; k++)
        {
            var rq = PhysicsRayQueryParameters3D.Create(cp, chest, 1, rex); rq.HitBackFaces = true; r = space.IntersectRay(rq);
            if (r.Count > 0 && r["collider"].AsGodotObject() is CharacterBody3D or RigidBody3D && r["rid"].AsRid() is var rid) { rex.Add(rid); r = new(); continue; }
            break;
        }
        if (r.Count > 0 && ((Vector3)r["position"]).DistanceTo(chest) > .4f) { _camWallT += dt; if (_camWallT >= 1f) { var hitN = r["collider"].AsGodotObject() as Node; string what = hitN == null ? "?" : $"{hitN.GetType().Name} '{hitN.Name}'" + (hitN.GetParent() is { } hp ? $" under '{hp.Name}'" : "");
                    Issue("medium", "camera_view_blocked", $"something solid stands between the camera and the hero for {_camWallT:0.0} s at {Fmt(p.GlobalPosition)}: {what}, {((Vector3)r["position"]).DistanceTo(cp):0.0} m from the camera{(TreeChop.InCanopy(cp) ? "; the camera is in a tree crown" : "")}", shotOk: true); _camWallT = -15f; } }
        else if (_camWallT > 0) _camWallT = 0; else if (_camWallT < 0) _camWallT += dt;
        if (!Dungeon.Active && p.GlobalPosition.Y > World.GroundAt(p.GlobalPosition.X, p.GlobalPosition.Z) - 1f && cp.Y < World.GroundAt(cp.X, cp.Z) - .4f && cp.Y < Lands.WaterAt(cp.X, cp.Z) - .4f)
        { _camUnderT += dt; if (_camUnderT >= .75f) { Issue("medium", "camera_under_terrain", $"the camera is under the ground (cam y {cp.Y:0.0}, ground {World.GroundAt(cp.X, cp.Z):0.0})", shotOk: true); _camUnderT = -15f; } }
        else if (_camUnderT > 0) _camUnderT = 0; else if (_camUnderT < 0) _camUnderT += dt;
    }

    // ---------------------------------------------------------------- monsters
    sealed class MobTrack { public Vector3 Pos; public double MovedAt, HuntSince = -1, BestAt; public float Best = 1e9f; public List<float>? Pose, FrozePose; public double FrozeAt, SeenAt = -1e9; public Vector3 PosePos; public bool Told, ToldFar, ToldCorpse, ToldSlide; public int Slides; }
    readonly Dictionary<ulong, MobTrack> _mobs = new(); bool _poseTurn; Vector3 _mobMe; bool _mobMeSet;
    public int MobsSeen, MobsHunted;
    void MonsterChecks(float dt)
    {
        var me = P.GlobalPosition; _poseTurn = !_poseTurn; var seen = new HashSet<ulong>(); int crowd = -1;
        // the hero's own pace since the last look: a hero running off (or teleported by a short-cut) is not a monster that cannot arrive
        float heroStep = _mobMeSet ? Flat(me - _mobMe) : 0f, heroSpd = heroStep / Mathf.Max(.016f, dt); _mobMe = me; _mobMeSet = true;
        bool heroJumped = heroStep > 8f;
        // a paused world (a menu open in single player, Ui.Open): monsters stand still with their last speed and pose, so nothing is
        // judged; every clock starts over once it runs again
        if (GetTree().Paused)
        {
            foreach (var t in _mobs.Values) { t.MovedAt = Now; t.BestAt = Now; t.Pose = null; t.FrozePose = null; t.Slides = 0; if (t.HuntSince >= 0) t.HuntSince = Now; }
            return;
        }
        foreach (var e in Enemy.All.Where(x => IsInstanceValid(x) && x.Visible && x.Active && x.GlobalPosition.DistanceSquaredTo(me) < 45f * 45f).OrderBy(x => x.GlobalPosition.DistanceSquaredTo(me)).Take(14))
        {
            ulong id = e.GetInstanceId(); seen.Add(id); var pos = e.GlobalPosition;
            if (!_mobs.TryGetValue(id, out var m)) { _mobs[id] = m = new MobTrack { Pos = pos, MovedAt = Now, BestAt = Now }; MobsSeen++; }
            // back in view after a while away (the hero left on a fast travel or a realm crossing, it slept out of range): its clocks start
            // over. Round 18: Oakhaven's Town Guards "hunted for 24 s" counted from before the hero left for the Shadow Realm
            if (Now - m.SeenAt > 1.5) { m.Pos = pos; m.MovedAt = Now; m.BestAt = Now; m.Best = 1e9f; m.Pose = null; m.FrozePose = null; m.Slides = 0; if (m.HuntSince >= 0) m.HuntSince = Now; }
            m.SeenAt = Now;
            string nm = $"{e.Def.N} (level {e.Level})";
            if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y)) { if (!m.Told) Issue("high", "monster_nan", nm + ": position is not a number"); m.Told = true; continue; }
            if (e.Dead)
            {
                if (e.DeadFor > 30 && !m.ToldCorpse && e.RespawnTime <= 0) { m.ToldCorpse = true; Issue("low", "corpse_not_freed", $"{nm} dead {e.DeadFor:0} s and still shown at {Fmt(pos)}"); }
                continue;
            }
            // (a solid block under its feet: a cave or a spawner room, not out of the world; round 17, the world agent)
            if (!Dungeon.Active && pos.Y < World.GroundAt(pos.X, pos.Z) - 12f && pos.Y < Lands.WaterAt(pos.X, pos.Z) - 12f && !m.Told && !SolidBelow(pos)) { m.Told = true; Issue("high", "monster_fell_out", $"{nm} is {World.GroundAt(pos.X, pos.Z) - pos.Y:0} m under the ground at {Fmt(pos)}", shotOk: true); }
            if (Dungeon.Active && pos.Y < Dungeon.Origin.Y - 60f && !m.Told) { m.Told = true; Issue("high", "monster_fell_out", $"{nm} fell out of the dungeon (y {pos.Y:0})"); }
            if (pos.DistanceTo(m.Pos) > .25f) { m.Pos = pos; m.MovedAt = Now; }
            float dist = Flat(pos - me);
            if (e.Hunting)
            {
                if (m.HuntSince < 0) { m.HuntSince = Now; m.Best = dist; m.BestAt = Now; MobsHunted++; }
                if (dist < m.Best - 1f) { m.Best = dist; m.BestAt = Now; }
                // not a failure to arrive: the hero teleported or is outrunning it (faster than ~3/4 of its speed), or a ranged kind is
                // holding its range (archers and casters keep back on purpose: EnemyAi keep / range)
                float range = e.Def.Range > 0 ? e.Def.Range : 20f;
                // nor one queued behind a crowd: three or more others already round the hero (a big Giant Spider behind skeletons and
                // hounds in a dungeon corridor, round 14)
                if (crowd < 0) crowd = Enemy.All.Count(x => IsInstanceValid(x) && !x.Dead && x.Active && x.Hunting && Flat(x.GlobalPosition - me) < 4f);
                // nor a melee one held at the foot of a ledge the hero stands on (a ranged hero shooting down from the Crimson Arena's tiers at
                // Warchief Grukk in the pit, round 20: A-04 has it wait below)
                bool ledge = e.Def.Ranged == null && me.Y - pos.Y > 1.2f && dist < 12f;
                if (heroJumped || heroSpd > e.Def.Spd * .75f || (e.Def.Ranged != null && dist <= range + 2f) || (crowd >= 3 && dist < 12f) || ledge) { m.Best = dist; m.BestAt = Now; }
                // frozen: hunting, away from the hero, has not moved for 5 s and its pose is still (a pose the level of detail holds,
                // out of the picture, does not count: EnemyLod.cs PoseHeld)
                if (dist > 4.5f && Now - m.MovedAt > 5 && !m.Told && !e.Def.Boss && !e.PoseHeld)
                {
                    // still over 1.5 s, not between two samples a quarter second apart: the held last frames of an attack clip (a Wraith
                    // between its shots, round 14) are a moment, not a freeze
                    var pose = e.PoseSample(); bool still = false;
                    if (m.FrozePose == null || PoseDiff(m.FrozePose, pose) >= 1e-4f) { m.FrozePose = pose; m.FrozeAt = Now; }
                    else still = Now - m.FrozeAt >= 1.5;
                    if (still) { m.Told = true; Issue("medium", "monster_frozen", $"{nm} is hunting the hero {dist:0} m away but has not moved or animated for {Now - m.MovedAt:0} s ({e.LodDebug}, clip '{e.GaitClip}')", shotOk: true); }
                }
                // never arrives: hunting 14 s, still far, no closer for 10 s (stuck on a wall, a slope, water)
                if (dist > 6f && Now - m.HuntSince > 14 && Now - m.BestAt > 10 && !m.ToldFar)
                { m.ToldFar = true; Issue("medium", "monster_never_arrives", $"{nm} has hunted the hero for {Now - m.HuntSince:0} s and is still {dist:0} m away (no closer for {Now - m.BestAt:0} s; stuck in a wall?)", shotOk: true); }
            }
            else m.HuntSince = -1;
            // sliding: moving over the ground with a pose that does not change (two samples a quarter second apart). A body whose pose
            // the monster level of detail holds on purpose (out of the picture, past its far version: EnemyLod.cs) is not drawn
            // animating, so it is not sliding either: it is skipped and its count starts over.
            if (e.PoseHeld) { m.Pose = null; m.Slides = 0; }
            else if (_poseTurn) { m.Pose = e.PoseSample(); m.PosePos = pos; }
            // (it must really have gone somewhere between the samples: the gait speed is a smoothed figure that keeps its last value
            // while the monster's own tick does not run)
            else if (m.Pose != null && e.GaitGround > .8f && e.HasModel && Flat(pos - m.PosePos) > .15f)
            {
                var now = e.PoseSample(); if (now.Count > 0 && PoseDiff(m.Pose, now) < 1e-4f) { m.Slides++; if (m.Slides >= 3 && !m.ToldSlide) { m.ToldSlide = true; Issue("medium", "monster_sliding", $"{nm} moves at {e.GaitGround:0.0} m/s with no animation (clip '{e.GaitClip}')", shotOk: true); } }
                else m.Slides = 0;
            }
        }
        if (_mobs.Count > 400) foreach (var k in _mobs.Keys.Where(k => !seen.Contains(k)).ToList()) _mobs.Remove(k);
    }
    static float PoseDiff(List<float> a, List<float> b) { float m = 0; for (int i = 0; i < Math.Min(a.Count, b.Count); i++) m = Math.Max(m, Math.Abs(a[i] - b[i])); return a.Count == 0 || b.Count == 0 ? 1f : m; }

    // ---------------------------------------------------------------- floating numbers (damage, healing)
    readonly Dictionary<ulong, string> _labels = new();
    static readonly Regex NumRx = new(@"^[+\-]?(\d+)!?$");
    public int NumbersSeen;
    void NumberChecks()
    {
        var scene = GetTree().CurrentScene; if (scene == null) return;
        foreach (var c in scene.GetChildren())
        {
            if (c is not Label3D l || !l.Visible) continue;
            ulong id = l.GetInstanceId(); string txt = l.Text ?? "";
            if (_labels.TryGetValue(id, out var was) && was == txt) continue;
            _labels[id] = txt;
            if (txt.Contains("NaN") || txt.Contains("Infinity") || txt.Contains('∞')) { Issue("high", "number_nan", $"a floating number reads '{txt}'", shotOk: true); continue; }
            var m = NumRx.Match(txt); if (!m.Success) continue;
            NumbersSeen++;
            if (long.TryParse(m.Groups[1].Value, out long v))
            {
                if (v == 0) Issue("low", "number_zero", $"a floating number reads '{txt}' (a hit for nothing)");
                else if (v > 5_000_000) Issue("medium", "number_absurd", $"a floating number reads '{txt}'", shotOk: true);
            }
        }
        if (_labels.Count > 2000) _labels.Clear();
    }

    // ---------------------------------------------------------------- text in menus and the HUD
    public int LabelsChecked; readonly HashSet<string> _textSeen = new();   // each text reported once per run
    /// <summary>Text cut off (a clipping or trimming label, a clipping button) and text pushed off the screen, small text; under a node.</summary>
    public void CheckText(Node root, string where)
    {
        var vis = GetViewport().GetVisibleRect(); int cut = 0, off = 0, small = 0;
        void Walk(Node n, bool inScroll)
        {
            foreach (var c in n.GetChildren())
            {
                if (c is CanvasItem ci && !ci.Visible) continue;
                bool sc = inScroll || c is ScrollContainer;
                if (c is Label l && l.Text.Trim() != "") { LabelsChecked++; Measure(l, l.Text, l.AutowrapMode == TextServer.AutowrapMode.Off && (l.ClipText || l.TextOverrunBehavior != TextServer.OverrunBehavior.NoTrimming), inScroll); }
                else if (c is Button b && (b.Text ?? "").Trim() != "" && b.ClipText) { LabelsChecked++; Measure(b, b.Text!, true, inScroll); }
                Walk(c, sc);
            }
        }
        void Measure(Control c, string text, bool clips, bool inScroll)
        {
            var font = c.GetThemeFont("font"); int fs = c.GetThemeFontSize("font_size"); if (font == null || fs <= 0) return;
            float w = 0; foreach (var line in text.Split('\n')) w = Math.Max(w, font.GetStringSize(line, HorizontalAlignment.Left, -1, fs).X);
            float room = c.Size.X - (c is Button ? 12f : 0f); string t = text.Replace("\n", " "); if (t.Length > 50) t = t[..50] + "...";
            if (clips && w > room + 3f && c.Size.X > 4 && _textSeen.Add("c|" + t)) { cut++; Issue("low", "text_clipped", $"{where}: '{t}' is cut off ({w:0} px of text in {room:0} px)"); }
            var r = c.GetGlobalRect();
            if (!inScroll && r.Size.X > 2 && r.Intersects(vis) && !vis.Encloses(r.Grow(-2f)) && _textSeen.Add("o|" + t)) { off++; Issue("low", "text_offscreen", $"{where}: '{t}' runs off the screen (rect {r.Position.X:0},{r.Position.Y:0} {r.Size.X:0}x{r.Size.Y:0})"); }
            float scale = c.GetGlobalTransformWithCanvas().Scale.Y * GetTree().Root.ContentScaleFactor;
            if (fs * scale < 10.5f && _textSeen.Add("s|" + t)) { small++; Issue("low", "text_small", $"{where}: '{t}' is drawn at {fs * scale:0.0} px (hard to read)"); }
        }
        Walk(root, false);
        if (cut + off + small > 0) Timeline($"text check {where}: {cut} cut off, {off} off screen, {small} small");
    }
}

/// <summary>A Godot Logger (OS.AddLogger, Godot 4.5+): every engine error and warning and every C# exception pushed as an error.
/// Called from any thread, so it only queues; the queue is read on the main thread.</summary>
public partial class AutoPlayLog : Logger
{
    public override void _LogError(string function, string file, int line, string code, string rationale, bool editorNotify, int errorType, Godot.Collections.Array<ScriptBacktrace> scriptBacktraces)
    {
        try
        {
            string msg = string.IsNullOrEmpty(rationale) ? code : rationale + (string.IsNullOrEmpty(code) || rationale.Contains(code) ? "" : "  [" + code + "]");
            if (msg.StartsWith("[AUTOPLAY]")) return;
            string bt = "";
            try { foreach (var b in scriptBacktraces) if (b != null && !b.IsEmpty()) { bt = b.Format(); break; } } catch { }
            bool exc = msg.Contains("Exception") || code.Contains("Exception");
            string kind = exc ? "csharp_exception" : errorType switch { 1 => "godot_warning", 2 => "script_error", 3 => "shader_error", _ => "godot_error" };
            string sev = exc ? "critical" : errorType == 1 ? "low" : "high";
            AutoPlay.LogQ.Enqueue(new AutoPlay.LogLine(kind, sev, msg, $"{function} ({file}:{line})", bt));
        }
        catch { }
    }
    public override void _LogMessage(string message, bool error)
    {
        if (!error || message.StartsWith("[AUTOPLAY]")) return;
        string m = message.TrimEnd();
        bool exc = m.Contains("Exception");
        AutoPlay.LogQ.Enqueue(new AutoPlay.LogLine(exc ? "csharp_exception" : "stderr", exc ? "critical" : "medium", m.Length > 600 ? m[..600] : m, "", ""));
    }
}
