using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;

namespace TwinRealms;

/// <summary>
/// Frame-time bench: godot --path . -- --perf-bench --perf-tag=&lt;name&gt;   (tools/perf.ps1). The owner, 2026-12-05: "optimize the game to run
/// better". A fresh offline world (a Mage, never saved), the clock frozen, no rain, Light realm, VSync and the frame cap off, then six fixed
/// segments (data/perf.json bench), each warmed up and then measured: town (noon), a flight over open land (chunk streaming), the forest, a
/// fight (monsters kept round the hero while it casts and channels spells by code), a dungeon floor, and the town at midnight (lamps and
/// torches). Per segment: average FPS, 1% and 0.1% lows, frame time percentiles, Godot's monitors, .NET garbage collections and allocation
/// rate, and the per-system script times of the frame profiler (Prof.cs). Writes bot_out/perf/&lt;tag&gt;.txt and .json so runs can be compared.
/// Quiet like the scenery bot: the window is on screen but never takes the mouse or focus (tools/perf.ps1 writes an unfocusable override.cfg).
/// Options: --perf-quality=0..3 (else Auto), --perf-scale=0.5..1, --perf-size=WxH, --perf-only=town,fight.
/// </summary>
public partial class PerfBench : Node
{
    public static bool Wanted() => OS.GetCmdlineUserArgs().Contains("--perf-bench");
    static string Arg(string k, string d) { foreach (var a in OS.GetCmdlineUserArgs()) if (a.StartsWith(k + "=")) return a[(k.Length + 1)..]; return d; }
    static string Tag => new string(Arg("--perf-tag", "run").Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray());
    static Player P => Player.Instance!;

    // ---- data/perf.json bench
    static float _warm = 3, _secs = 16, _spin = .25f, _flySpeed = 8.4f, _flyWarm = 3, _castEvery = .45f, _chEvery = 8, _chHold = 3; static int _fightN = 25, _fightLvl = 3, _spawnPer = 2; static ulong _seed = 12345;
    static float _ringMin = 6, _ringMax = 14; static string[] _types = { "goblin" }, _spells = { "fire" }; static string _channel = "fire", _dungeon = "barrow";
    static void LoadCfg()
    {
        using var doc = JsonUtil.Load("res://data/perf.json"); if (!doc.RootElement.TryGetProperty("bench", out var b)) return;
        _warm = JsonUtil.F(b, "warmup", _warm); _secs = JsonUtil.F(b, "seconds", _secs); _spin = JsonUtil.F(b, "spin", _spin); _flySpeed = JsonUtil.F(b, "flightSpeed", _flySpeed); _flyWarm = JsonUtil.F(b, "flightWarmup", _flyWarm);
        _fightN = (int)JsonUtil.F(b, "fightCount", _fightN); _fightLvl = (int)JsonUtil.F(b, "fightLevel", _fightLvl); _castEvery = JsonUtil.F(b, "castEvery", _castEvery); _spawnPer = (int)JsonUtil.F(b, "spawnPerFrame", _spawnPer);
        _chEvery = JsonUtil.F(b, "channelEvery", _chEvery); _chHold = JsonUtil.F(b, "channelHold", _chHold); _seed = (ulong)JsonUtil.F(b, "seed", _seed);
        _channel = JsonUtil.S(b, "channel", _channel); _dungeon = JsonUtil.S(b, "dungeon", _dungeon);
        string[] Strs(string k, string[] d) => b.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x != "").ToArray() : d;
        _types = Strs("fightTypes", _types); _spells = Strs("spells", _spells);
        if (b.TryGetProperty("fightRing", out var r) && r.ValueKind == JsonValueKind.Array && r.GetArrayLength() == 2) { _ringMin = r[0].GetSingle(); _ringMax = r[1].GetSingle(); }
    }
    static (int w, int h) Size() { var p = Arg("--perf-size", "1920x1080").Split('x'); return p.Length == 2 && int.TryParse(p[0], out int w) && int.TryParse(p[1], out int h) ? (w, h) : (1920, 1080); }

    /// <summary>Main: settings for the run (fresh defaults, no sound, no VSync or frame cap so the real frame time shows) and a fresh Mage at the start.</summary>
    public static void Boot()
    {
        LoadCfg();
        Game.SavePath = "user://test_save.json"; Game.SetPath = "user://perf_settings.json";
        var s = new Settings { Master = 0, VSync = false, MaxFps = 0 };
        if (int.TryParse(Arg("--perf-quality", "-1"), out int q) && q >= 0)
        { s.AutoQuality = false; s.Quality = Math.Clamp(q, 0, 3); s.RenderScale = float.TryParse(Arg("--perf-scale", "1"), NumberStyles.Float, CultureInfo.InvariantCulture, out var rs) ? rs : 1f; }
        Game.Set = s; Sfx.ApplyVolumes();
        if (DisplayServer.GetName() != "headless") { var (w, h) = Size(); DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed); DisplayServer.WindowSetSize(new Vector2I(w, h)); }
        Game.ApplyDisplay();
        GD.Seed(_seed);
        Game.NewGame("mage", "Bench"); Game.D.PosX = 0; Game.D.PosZ = 9;
    }

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.NoFocus, true); Input.MouseMode = Input.MouseModeEnum.Visible;
        Prof.FrameDone += OnProfFrame;
        // the renderer's own times per frame (CPU side of drawing, and the GPU): tells a GPU-bound segment from a CPU-bound one
        Meas.Vp = GetTree().Root.GetViewportRid(); RenderingServer.ViewportSetMeasureRenderTime(Meas.Vp, true);
        _ = Run();
    }
    public override void _ExitTree() { Prof.FrameDone -= OnProfFrame; Prof.Bench = false; }

    static void Say(string s) => GD.Print("[PERF] " + s);
    /// <summary>Real seconds (hit-stop slows the game clock; the bench must not stretch with it).</summary>
    async Task Secs(float s) => await ToSignal(GetTree().CreateTimer(s, true, false, true), "timeout");

    // ---------------------------------------------------------------- per frame: the hero kept whole, the segment's driver, the measuring
    Action<float>? _tick; Meas? _m; long _lastTs;
    public override void _Process(double delta)
    {
        if (Input.MouseMode != Input.MouseModeEnum.Visible) Input.MouseMode = Input.MouseModeEnum.Visible;
        if (Game.Background) Game.SetBackground(false);
        if (Player.Instance is { Dead: false } p) { p.Hp = Game.D.MaxHp(); p.Mp = Game.D.MaxMp(); p.St = Game.D.MaxSt(); }
        long now = Stopwatch.GetTimestamp(); double ms = _lastTs == 0 ? 0 : (now - _lastTs) * 1000.0 / Stopwatch.Frequency; _lastTs = now;
        _tick?.Invoke((float)delta);
        if (_m != null && ms > 0) _m.Frame(ms);
    }
    void OnProfFrame() => _m?.ProfFrame();

    async Task Run()
    {
        try { await Bench(); } catch (Exception e) { GD.PrintErr("[PERF] bench threw: " + e); }
        Prof.Bench = false; Player.BotKeys = false; Admin.God = false;
        Say("done"); GetTree().Quit();
    }

    readonly List<Meas> _res = new();
    async Task Bench()
    {
        await Secs(3f);
        if (Player.Instance == null) { GD.PrintErr("[PERF] no player"); return; }
        Prof.Bench = true; Player.BotKeys = true; Admin.God = true;   // keys pressed by code; the hero takes no damage (a repeatable fight)
        World.FreezeTime = true; World.TimeOfDay = .5f; Weather.Force(0f); if (World.Realm != 0) World.ForceRealm(0);
        if (Ui.I != null && Ui.I.Visible) { Ui.I.Close(); Ui.I.Visible = false; }
        Game.ApplyDisplay();   // the window has its bench size now: Auto quality picks from it
        foreach (var id in _spells.Append(_channel)) if (Skills.Get(id) != null && !Game.D.Skills.ContainsKey(id)) Game.D.Skills[id] = new SkillState { Rank = 3 };
        Game.Notify();
        string only = Arg("--perf-only", "");
        bool Want(string n) => only == "" || only.Split(',').Contains(n);
        var town = World.OnGround(0, 9, .6f);
        var open = OpenSpot() ?? new Vector2(-46, 34); var openP = World.OnGround(open.X, open.Y, .5f);
        if (Want("town")) await Seg("town", "standing at the start in the home town, noon, the camera turning", async () => { await Stand(town); }, Spin);
        if (Want("flight")) await Flight(openP);
        if (Want("forest") && Forest() is { } fp) await Seg("forest", "standing in the nearest forest, noon, the camera turning", async () => { await Stand(fp); }, Spin);
        // the fight taken apart (what costs what): the monsters alone, the casting alone (no monsters: spells into empty air), the channel alone
        if (Want("fight_mobs")) await Fight(openP, "fight_mobs", true, false, false);
        if (Want("fight_spells")) await Fight(openP, "fight_spells", false, true, false);
        if (Want("fight_channel")) await Fight(openP, "fight_channel", false, false, true);
        if (Want("fight")) await Fight(openP);
        if (Want("dungeon")) await Seg("dungeon", $"dungeon '{_dungeon}' floor 1 at its entrance (its monsters come), the camera turning", async () =>
        {
            Dungeon.Enter(_dungeon, 1); await Secs(2f); await GroundReady(P.GlobalPosition); P.Rig!.Distance = 6f;
        }, Spin, async () => { Dungeon.Leave(false); await Secs(2f); });
        if (Want("night")) await Seg("night", "standing at the start in the home town at midnight (lamps, torches, the hero light), the camera turning", async () => { World.TimeOfDay = .02f; await Stand(town); }, Spin, async () => { World.TimeOfDay = .5f; await Task.CompletedTask; });
        Write();
    }

    void Spin(float dt) { if (P.Rig is { } rig) rig.Rotation = rig.Rotation with { Y = rig.Rotation.Y + _spin * dt }; }
    async Task GroundReady(Vector3 at) { for (int t = 0; t < 150 && BlockWorld.I != null && !BlockWorld.I.ReadyAround(at, 3); t++) await Secs(.1f); }
    async Task Stand(Vector3 at)
    {
        P.Teleport(at, 0f); await Secs(.5f); await GroundReady(at);
        if (P.Rig is { } rig) { rig.Rotation = new Vector3(-.3f, 0, 0); rig.Distance = 6f; }
    }

    /// <summary>One segment: set up, warm up with the driver running, measure, tear down.</summary>
    async Task Seg(string name, string what, Func<Task> setup, Action<float>? tick, Func<Task>? down = null, float warm = -1)
    {
        Say($"segment {name}: {what}");
        GD.Seed(_seed); _tick = null;
        await setup();
        _tick = tick; await Secs(warm >= 0 ? warm : _warm);
        var m = new Meas(name, what); _m = m; m.Begin();
        await Secs(_secs);
        _m = null; m.End(); m.Census = Census(); _tick = null;
        if (down != null) await down();
        _res.Add(m); Say($"{name}: {m.Fps:0.0} fps avg, 1% low {m.Low(.01):0.0}, p99 {m.Pct(.99):0.00} ms");
    }

    // ---------------------------------------------------------------- the flight: the hero carried along a straight line at a fixed speed
    async Task Flight(Vector3 from)
    {
        var dir = new Vector3(from.X, 0, from.Z); dir = dir.LengthSquared() > 1 ? dir.Normalized() : Vector3.Left;   // away from the town
        float yaw = Mathf.Atan2(-dir.X, -dir.Z); Vector3 at = from;
        void Fly(float dt)
        {
            at += dir * _flySpeed * dt;
            float y = Mathf.Max(World.GroundAt(at.X, at.Z), Lands.WaterAt(at.X, at.Z)) + .6f;
            P.GlobalPosition = new Vector3(at.X, y, at.Z); P.Rotation = new Vector3(0, yaw, 0);
            if (P.Rig is { } rig) rig.Rotation = new Vector3(-.22f, yaw, 0);
        }
        await Seg("flight", $"carried over open land at {_flySpeed:0.0} m/s (blocks stream in ahead), noon", async () =>
        {
            await Stand(from); Player.Frozen = true; if (P.Rig is { } rig) rig.Distance = 6f;
        }, Fly, async () => { Player.Frozen = false; P.Teleport(World.OnGround(at.X, at.Z, .6f), yaw); await Secs(.3f); }, _flyWarm);
    }

    // ---------------------------------------------------------------- the fight
    readonly List<Enemy> _foes = new(); float _ct, _cht, _refT; int _si, _ti; bool _holding; RandomNumberGenerator _rng = new();
    async Task Fight(Vector3 at, string name = "fight", bool mobs = true, bool cast = true, bool chanOn = true)
    {
        int fightN = mobs ? _fightN : 0;
        void Spawn()
        {
            float a = _rng.RandfRange(0, Mathf.Tau), r = _rng.RandfRange(_ringMin, _ringMax);
            var e = new Enemy { Type = _types[_ti++ % _types.Length], Level = _fightLvl, Ambusher = true, NoLeash = true, AnyRealm = true, RespawnTime = 0, Position = World.OnGround(at.X + Mathf.Cos(a) * r, at.Z + Mathf.Sin(a) * r, .3f) };
            Game.Root!.AddChild(e); _foes.Add(e); if (_m != null) _m.Spawns++;
        }
        void Drive(float dt)
        {
            _refT -= dt;
            // dead ones are replaced (the load stays the same), at most bench.spawnPerFrame a frame (a nova killing ten at once made ten models
            // in one frame), and every foe is told to come
            int died = _foes.RemoveAll(e => !IsInstanceValid(e) || e.Dead); if (_m != null) _m.Deaths += died;
            for (int k = 0; k < _spawnPer && _foes.Count < fightN; k++) Spawn();
            if (_refT <= 0) { _refT = .5f; foreach (var e in _foes) if (e.Unaware) e.Wake(); }
            _ct -= dt; _cht += dt;
            // (channel alone: held channelHold s, let go half a second, again)
            bool chan = chanOn && _channel != "" && _chHold > 0 && (cast ? _cht % _chEvery >= _chEvery - _chHold : _cht % (_chHold + .5f) < _chHold);
            if (!cast && !chan && !_holding) return;
            if (chan) { if (!_holding && !P.Busy) { Aim(); P.DebugClearCd(_channel); Input.ActionPress("spell1"); _holding = true; } return; }
            if (_holding) { Input.ActionRelease("spell1"); _holding = false; _ct = .5f; return; }
            if (_ct > 0 || P.Busy || _spells.Length == 0) return;
            _ct = _castEvery; var id = _spells[_si++ % _spells.Length]; Aim(); P.DebugClearCd(id); P.DebugCast(id);
        }
        void Aim()
        {
            Enemy? best = null; float bd = 1e9f;
            foreach (var e in _foes) if (IsInstanceValid(e) && !e.Dead) { float d = e.GlobalPosition.DistanceSquaredTo(P.GlobalPosition); if (d < bd) { bd = d; best = e; } }
            if (best != null) Targeting.Set(best);
        }
        string what = name switch
        {
            "fight_mobs" => $"{_fightN} monsters kept round the hero, no casting",
            "fight_spells" => $"no monsters: the hero casts {string.Join(", ", _spells)} every {_castEvery:0.00} s into empty air",
            "fight_channel" => $"no monsters: the hero only channels '{_channel}', held without pause",
            _ => $"{_fightN} monsters (level {_fightLvl}, {string.Join("/", _types)}) kept round the hero on open land, which casts {string.Join(", ", _spells)} every {_castEvery:0.00} s and channels '{_channel}' {_chHold:0} s in every {_chEvery:0} s",
        };
        await Seg(name, what, async () =>
        {
            await Stand(at); _rng.Seed = _seed; _ti = 0; _si = 0; _ct = 0; _cht = 0; _refT = 0; _holding = false;
            if (_channel != "") { Game.D.Bar[0] = _channel; Game.Notify(); }
            while (_foes.Count < fightN) Spawn();
        }, Drive, async () =>
        {
            if (_holding) { Input.ActionRelease("spell1"); _holding = false; }
            P.ChannelFail(""); Targeting.Clear();
            foreach (var e in _foes) if (IsInstanceValid(e)) e.QueueFree();
            _foes.Clear(); foreach (var n in GetTree().GetNodesInGroup("projectiles")) n.QueueFree();
            // the drops left lying (dozens, each with a light) went on into the later segments: the night counted ~75 loot lights
            foreach (var n in GetTree().GetNodesInGroup("loot")) n.QueueFree();
            await Secs(1f);
        });
    }

    // ---------------------------------------------------------------- places (as the scenery bot finds them)
    Vector2? OpenSpot()
    {
        var space = GetViewport().World3D.DirectSpaceState; var shape = new SphereShape3D { Radius = 3.5f };
        foreach (float r in new[] { 60f, 80f, 100f })
            for (int deg = 0; deg < 360; deg += 20)
            {
                float x = r * Mathf.Cos(Mathf.DegToRad(deg)), z = r * Mathf.Sin(Mathf.DegToRad(deg)), gy = World.GroundAt(x, z);
                if (gy <= Lands.WaterAt(x, z) + 1f) continue;
                if (new[] { (3f, 0f), (-3f, 0f), (0f, 3f), (0f, -3f) }.Any(o => Mathf.Abs(World.GroundAt(x + o.Item1, z + o.Item2) - gy) >= 1.2f)) continue;
                if (World.Pois.Any(p => new Vector2(p.X - x, p.Z - z).Length() <= 25f)) continue;
                var q = new PhysicsShapeQueryParameters3D { Shape = shape, Transform = new Transform3D(Basis.Identity, new Vector3(x, gy + 5f, z)) };
                if (Player.Instance != null) q.Exclude = new Godot.Collections.Array<Rid> { P.GetRid() };
                if (space.IntersectShape(q, 1).Count == 0) return new Vector2(x, z);
            }
        return null;
    }
    static Vector3? Forest()
    {
        var f = Lands.All.SelectMany(l => l.Regions).Where(r => r.b is "forest" or "pine" or "autumn" or "ancient").OrderBy(r => r.x * r.x + r.z * r.z).Select(r => ((float x, float z, float r)?)(r.x, r.z, r.r)).FirstOrDefault();
        return f is { } v ? World.OnGround(v.x + v.r * .3f, v.z + v.r * .1f, .5f) : null;
    }

    // ---------------------------------------------------------------- measuring
    sealed class Meas
    {
        public readonly string Name, What; public readonly List<double> Ms = new(4096);
        long _t0; public double Secs; int[] _gc0 = new int[3]; long _alloc0; public int[] Gc = new int[3]; public double AllocMBs;
        public double[] Sys = new double[128], SysMax = new double[128]; public long[] SysCalls = new long[128]; public int ProfFrames;
        // monitors: summed (averaged per frame) and the largest seen
        static readonly Performance.Monitor[] Mon = { Performance.Monitor.TimeProcess, Performance.Monitor.TimePhysicsProcess, Performance.Monitor.RenderTotalDrawCallsInFrame, Performance.Monitor.RenderTotalPrimitivesInFrame,
            Performance.Monitor.RenderTotalObjectsInFrame, Performance.Monitor.ObjectNodeCount, Performance.Monitor.ObjectCount, Performance.Monitor.MemoryStatic, Performance.Monitor.RenderVideoMemUsed, Performance.Monitor.Physics3DActiveObjects };
        public static readonly string[] MonName = { "process_ms", "physics_ms", "draw_calls", "primitives", "objects_drawn", "nodes", "objects", "static_mem_mb", "video_mem_mb", "physics_active" };
        public double[] MonSum = new double[Mon.Length], MonMax = new double[Mon.Length];
        public Meas(string n, string w) { Name = n; What = w; }
        public string Census = ""; public int Spawns, Deaths;
        public void Begin() { _t0 = Stopwatch.GetTimestamp(); for (int g = 0; g < 3; g++) _gc0[g] = GC.CollectionCount(g); _alloc0 = GC.GetTotalAllocatedBytes(false); }
        public void End()
        {
            Secs = (Stopwatch.GetTimestamp() - _t0) / (double)Stopwatch.Frequency;
            for (int g = 0; g < 3; g++) Gc[g] = GC.CollectionCount(g) - _gc0[g];
            AllocMBs = (GC.GetTotalAllocatedBytes(false) - _alloc0) / 1048576.0 / Math.Max(.001, Secs);
            Ms.Sort();
        }
        public static Rid Vp; public double GpuSum, RCpuSum, GpuMax;
        public double Gpu => N == 0 ? 0 : GpuSum / N; public double RCpu => N == 0 ? 0 : RCpuSum / N;
        public void Frame(double ms)
        {
            Ms.Add(ms);
            if (Vp.IsValid) { double g = RenderingServer.ViewportGetMeasuredRenderTimeGpu(Vp), c = RenderingServer.ViewportGetMeasuredRenderTimeCpu(Vp); GpuSum += g; RCpuSum += c; if (g > GpuMax) GpuMax = g; }
            for (int i = 0; i < Mon.Length; i++)
            {
                double v = Performance.GetMonitor(Mon[i]); if (i < 2) v *= 1000; else if (i is 7 or 8) v /= 1048576;
                MonSum[i] += v; if (v > MonMax[i]) MonMax[i] = v;
            }
        }
        public void ProfFrame()
        {
            ProfFrames++;
            for (int i = 0; i < Prof.Count && i < Sys.Length; i++) { double v = Prof.Ms(i); Sys[i] += v; if (v > SysMax[i]) SysMax[i] = v; SysCalls[i] += Prof.Calls(i); }
        }
        public int N => Ms.Count;
        public double Fps => N / Math.Max(.001, Ms.Sum() / 1000);
        public double Pct(double q) => N == 0 ? 0 : Ms[Math.Clamp((int)Math.Ceiling(q * N) - 1, 0, N - 1)];
        /// <summary>"1% low": the frame rate over the slowest 1% of frames (their mean frame time), at least one frame.</summary>
        public double Low(double share) { if (N == 0) return 0; int k = Math.Max(1, (int)(N * share)); double s = 0; for (int i = N - k; i < N; i++) s += Ms[i]; return 1000.0 / (s / k); }
        public double Mon_(int i) => N == 0 ? 0 : MonSum[i] / N;
        public double SysAvg(int i) => ProfFrames == 0 ? 0 : Sys[i] / ProfFrames;
    }

    /// <summary>
    /// What the engine itself works on each frame, counted once at the end of a segment (the untimed share of process time: particles,
    /// animation, skeletons, lights, labels, tweens). Not counted while measuring: the walk over the scene costs a few milliseconds.
    /// </summary>
    string Census()
    {
        int cpu = 0, cpuOn = 0, cpuAmt = 0, gpu = 0, omni = 0, omniShadow = 0, omniFog = 0, spot = 0, label = 0, labelOn = 0, mixer = 0, mixerOn = 0, skel = 0, skelMod = 0, mesh = 0, mmi = 0, mmInst = 0, body = 0, area = 0, enemy = 0, enemyOn = 0;
        // triangles within reach (shown, and inside their visibility range from the camera; frustum and occlusion not applied), by source:
        // a mesh's resource name / the owner's name, so the report says where the millions of primitives come from
        var camP = GetViewport().GetCamera3D()?.GlobalPosition ?? Vector3.Zero; var tris = new Dictionary<string, double>();
        static string Key(GeometryInstance3D g, Mesh m) { var p = g.GetParent(); string own = p is Enemy ? "monster" : p is Npc ? "villager" : p?.Name.ToString() ?? ""; if (own.Length > 18) own = own[..18]; string mn = m.ResourceName != "" ? m.ResourceName : m.ResourcePath != "" ? System.IO.Path.GetFileNameWithoutExtension(m.ResourcePath) : m.GetClass(); return $"{g.GetClass()}:{mn}@{own}"; }
        void Tri(GeometryInstance3D g, Mesh? m, long inst)
        {
            if (m == null || inst <= 0 || !g.IsVisibleInTree()) return;
            if (g.VisibilityRangeEnd > 0 && g.GlobalPosition.DistanceTo(camP) > g.VisibilityRangeEnd + g.VisibilityRangeEndMargin && g is not MultiMeshInstance3D) return;
            if (!_triCache.TryGetValue(m, out long t)) { t = 0; try { for (int s = 0; s < m.GetSurfaceCount(); s++) { var a = m.SurfaceGetArrays(s); var idx = a[(int)Mesh.ArrayType.Index]; t += idx.VariantType != Variant.Type.Nil && idx.AsInt32Array().Length > 0 ? idx.AsInt32Array().Length / 3 : a[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length / 3; } } catch { } _triCache[m] = t; }
            var k = Key(g, m); tris[k] = (tris.TryGetValue(k, out var v) ? v : 0) + t * (double)inst;
        }
        void Walk(Node n)
        {
            if (n is MultiMeshInstance3D tm && tm.Multimesh is { } mmT) Tri(tm, mmT.Mesh, mmT.VisibleInstanceCount < 0 ? mmT.InstanceCount : mmT.VisibleInstanceCount);
            else if (n is MeshInstance3D tmi) Tri(tmi, tmi.Mesh, 1);
            switch (n)
            {
                case CpuParticles3D c: cpu++; if (c.Emitting && c.IsVisibleInTree()) { cpuOn++; cpuAmt += c.Amount; } break;
                case GpuParticles3D: gpu++; break;
                case OmniLight3D o: if (o.IsVisibleInTree()) { omni++; if (o.ShadowEnabled) omniShadow++; if (o.LightVolumetricFogEnergy > 0) omniFog++; } break;
                case SpotLight3D s: if (s.IsVisibleInTree()) spot++; break;
                case Label3D l: label++; if (l.IsVisibleInTree()) labelOn++; break;
                case AnimationMixer a: mixer++; if (a.Active && a.CanProcess()) mixerOn++; break;
                case Skeleton3D: skel++; break;
                case SkeletonModifier3D: skelMod++; break;
                case MultiMeshInstance3D mi: mmi++; if (mi.IsVisibleInTree() && mi.Multimesh != null) mmInst += mi.Multimesh.VisibleInstanceCount < 0 ? mi.Multimesh.InstanceCount : mi.Multimesh.VisibleInstanceCount; break;
                case MeshInstance3D m: if (m.IsVisibleInTree()) mesh++; break;
                case Area3D: area++; break;
            }
            if (n is Enemy e) { enemy++; if (e.Visible && e.Active) enemyOn++; }
            if (n is PhysicsBody3D) body++;
            foreach (var ch in n.GetChildren(true)) Walk(ch);
        }
        Walk(GetTree().Root);
        return $"census: cpu particles {cpuOn} emitting of {cpu} ({cpuAmt} sprites), gpu particles {gpu}, omni lights {omni} (shadowed {omniShadow}, in fog {omniFog}), spot lights {spot}, " +
               $"label3d {labelOn} shown of {label}, animation mixers {mixerOn} running of {mixer}, skeletons {skel}, skeleton modifiers {skelMod}, meshes shown {mesh}, multimeshes {mmi} ({mmInst} instances), " +
               $"physics bodies {body}, areas {area}, monsters {enemyOn} awake of {enemy}, tweens {GetTree().GetProcessedTweens().Count}, nodes {Performance.GetMonitor(Performance.Monitor.ObjectNodeCount):0}, " +
               $"unique materials live {MatCache.LiveCount(GetTree().Root)} (shared cache {MatCache.Count}, made {MatCache.Made})\n" +
               $"triangles within reach {tris.Values.Sum() / 1e6:0.00} M (before frustum, occlusion and shadow passes), the biggest sources: " +
               string.Join(", ", tris.OrderByDescending(kv => kv.Value).Take(12).Select(kv => $"{kv.Key} {kv.Value / 1000:0}k"));
    }
    static readonly Dictionary<Mesh, long> _triCache = new();

    string Graphics()
    {
        var root = GetTree().Root; var env = World.I?.Env?.Environment; var sun = World.I?.Sun; var s = Game.Set;
        string drv = ""; try { drv = RenderingServer.GetCurrentRenderingDriverName() + " " + RenderingServer.GetCurrentRenderingMethod(); } catch { }
        return $"window {DisplayServer.WindowGetSize().X}x{DisplayServer.WindowGetSize().Y} (screen {DisplayServer.ScreenGetSize().X}x{DisplayServer.ScreenGetSize().Y}), 3D scale {root.Scaling3DScale:0.00} {root.Scaling3DMode}, quality {s.Quality} ({(s.AutoQuality ? "Auto" : "fixed")})\n" +
               $"MSAA {root.Msaa3D}, TAA {root.UseTaa}, screen AA {root.ScreenSpaceAA}, mesh LOD threshold {root.MeshLodThreshold}, positional shadow atlas {root.PositionalShadowAtlasSize}, AA setting {s.Aa}, dynamic resolution {s.DynRes}, max physics steps {Engine.MaxPhysicsStepsPerFrame}\n" +
               $"SDFGI {env?.SdfgiEnabled}, SSIL {env?.SsilEnabled}, SSAO {env?.SsaoEnabled}, volumetric fog {env?.VolumetricFogEnabled}, glow {env?.GlowEnabled}, sun shadows {sun?.ShadowEnabled} to {sun?.DirectionalShadowMaxDistance:0} m ({sun?.DirectionalShadowMode})\n" +
               $"VSync {DisplayServer.WindowGetVsyncMode()}, max fps {Engine.MaxFps}, view distance {s.ViewDist:0} m, grass {s.Grass:0.00}, physics {Engine.PhysicsTicksPerSecond} Hz\n" +
               $"GPU {RenderingServer.GetVideoAdapterName()} ({RenderingServer.GetVideoAdapterVendor()}), {drv}, CPU {OS.GetProcessorName()} x{OS.GetProcessorCount()}, Godot {Engine.GetVersionInfo()["string"]}";
    }

    void Write()
    {
        string dir = ProjectSettings.GlobalizePath("res://") + "bot_out/perf/"; System.IO.Directory.CreateDirectory(dir);
        var t = new StringBuilder(); var ic = CultureInfo.InvariantCulture;
        t.AppendLine($"Twin Realms frame-time bench '{Tag}', {DateTime.Now:yyyy-MM-dd HH:mm} (tools/perf.ps1, scripts/dev/PerfBench.cs, data/perf.json)");
        t.AppendLine(Graphics()); t.AppendLine();
        t.AppendLine("1% / 0.1% low = the frame rate over the slowest 1% / 0.1% of frames. Systems = script time per frame from the frame profiler (Prof.cs; names with a dot are part of their parent).");
        t.AppendLine();
        t.AppendLine($"{"segment",-9} {"fps",7} {"1%low",7} {"0.1%low",8} {"p50ms",7} {"p95ms",7} {"p99ms",7} {"maxms",7} {"proc",6} {"phys",6} {"draws",6} {"prims k",8} {"MB/s",6} {"gc0/1/2",8}");
        foreach (var m in _res)
            t.AppendLine(string.Format(ic, "{0,-9} {1,7:0.0} {2,7:0.0} {3,8:0.0} {4,7:0.00} {5,7:0.00} {6,7:0.00} {7,7:0.0} {8,6:0.00} {9,6:0.00} {10,6:0} {11,8:0} {12,6:0.0} {13,8}",
                m.Name, m.Fps, m.Low(.01), m.Low(.001), m.Pct(.5), m.Pct(.95), m.Pct(.99), m.N > 0 ? m.Ms[^1] : 0, m.Mon_(0), m.Mon_(1), m.Mon_(2), m.Mon_(3) / 1000, m.AllocMBs, $"{m.Gc[0]}/{m.Gc[1]}/{m.Gc[2]}"));
        var json = new Dictionary<string, object?> { ["tag"] = Tag, ["time"] = DateTime.Now.ToString("s"), ["graphics"] = Graphics(), ["segments"] = new List<object>() };
        foreach (var m in _res)
        {
            t.AppendLine(); t.AppendLine($"== {m.Name}: {m.What}");
            t.AppendLine(string.Format(ic, "{0} frames in {1:0.0} s: {2:0.0} fps, 1% low {3:0.0}, 0.1% low {4:0.0}; frame ms p50 {5:0.00} p95 {6:0.00} p99 {7:0.00} max {8:0.0}", m.N, m.Secs, m.Fps, m.Low(.01), m.Low(.001), m.Pct(.5), m.Pct(.95), m.Pct(.99), m.N > 0 ? m.Ms[^1] : 0));
            t.AppendLine("monitors (avg / max): " + string.Join(", ", Meas.MonName.Select((n, i) => string.Format(ic, "{0} {1:0.##} / {2:0.##}", n, m.Mon_(i), m.MonMax[i]))));
            t.AppendLine(string.Format(ic, "GC collections gen0 {0} gen1 {1} gen2 {2}; allocated {3:0.00} MB/s", m.Gc[0], m.Gc[1], m.Gc[2], m.AllocMBs));
            t.AppendLine(m.Census);
            if (m.Spawns + m.Deaths > 0) t.AppendLine(string.Format(ic, "monsters spawned {0} ({1:0.0}/s), died {2} ({3:0.0}/s)", m.Spawns, m.Spawns / Math.Max(.001, m.Secs), m.Deaths, m.Deaths / Math.Max(.001, m.Secs)));
            // (Godot's process / physics monitors are the PEAK of the last second, not an average: compare the frame time with the timed scripts
            // and these render times instead)
            t.AppendLine(string.Format(ic, "render: GPU {0:0.00} ms avg / {1:0.0} max per frame, renderer CPU {2:0.00} ms avg; frame {3:0.00} ms avg; scripts timed {4:0.00} ms; the rest (engine: animation, particles, physics step, culling, waits) {5:0.00} ms",
                m.Gpu, m.GpuMax, m.RCpu, m.N == 0 ? 0 : m.Ms.Sum() / m.N, Enumerable.Range(0, Math.Min(Prof.Count, m.Sys.Length)).Where(i => !Prof.IsPart(i)).Sum(m.SysAvg),
                Math.Max(0, (m.N == 0 ? 0 : m.Ms.Sum() / m.N) - Enumerable.Range(0, Math.Min(Prof.Count, m.Sys.Length)).Where(i => !Prof.IsPart(i)).Sum(m.SysAvg) - m.RCpu)));
            var order = Enumerable.Range(0, Math.Min(Prof.Count, m.Sys.Length)).OrderByDescending(m.SysAvg).ToList();
            double tot = order.Where(i => !Prof.IsPart(i)).Sum(m.SysAvg);
            t.AppendLine(string.Format(ic, "systems, ms per frame avg / max, runs per frame (timed total {0:0.00} ms of {1:0.00} ms process + physics):", tot, m.Mon_(0) + m.Mon_(1)));
            foreach (int i in order) { if (m.SysAvg(i) < .005) break; t.AppendLine(string.Format(ic, "  {0,-18} {1,7:0.000} / {2,7:0.00}   x{3:0.0}", Prof.Name(i), m.SysAvg(i), m.SysMax[i], m.ProfFrames == 0 ? 0 : m.SysCalls[i] / (double)m.ProfFrames)); }
            ((List<object>)json["segments"]!).Add(new Dictionary<string, object?>
            {
                ["name"] = m.Name, ["what"] = m.What, ["frames"] = m.N, ["seconds"] = Math.Round(m.Secs, 2), ["fps"] = Math.Round(m.Fps, 1), ["low1"] = Math.Round(m.Low(.01), 1), ["low01"] = Math.Round(m.Low(.001), 1),
                ["p50"] = Math.Round(m.Pct(.5), 3), ["p95"] = Math.Round(m.Pct(.95), 3), ["p99"] = Math.Round(m.Pct(.99), 3), ["max"] = Math.Round(m.N > 0 ? m.Ms[^1] : 0, 2),
                ["monitors"] = Meas.MonName.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => (object)new[] { Math.Round(m.Mon_(x.i), 3), Math.Round(m.MonMax[x.i], 3) }),
                ["gc"] = m.Gc, ["alloc_mb_s"] = Math.Round(m.AllocMBs, 2), ["gpu_ms"] = Math.Round(m.Gpu, 3), ["gpu_max_ms"] = Math.Round(m.GpuMax, 2), ["render_cpu_ms"] = Math.Round(m.RCpu, 3), ["census"] = m.Census,
                ["systems"] = order.Where(i => m.SysAvg(i) >= .001).ToDictionary(i => Prof.Name(i), i => (object)new[] { Math.Round(m.SysAvg(i), 4), Math.Round(m.SysMax[i], 3), Math.Round(m.ProfFrames == 0 ? 0 : m.SysCalls[i] / (double)m.ProfFrames, 2) }),
            });
        }
        System.IO.File.WriteAllText(dir + Tag + ".txt", t.ToString());
        System.IO.File.WriteAllText(dir + Tag + ".json", JsonSerializer.Serialize(json, new JsonSerializerOptions { WriteIndented = true }));
        Say($"wrote bot_out/perf/{Tag}.txt and .json");
    }
}
