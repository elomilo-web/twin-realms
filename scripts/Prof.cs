using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using Godot;

namespace TwinRealms;

/// <summary>
/// A tiny frame profiler (2026-12-05, the owner: "optimize the game to run better"): named per-system timers summed over each frame, so the
/// bench (scripts/dev/PerfBench.cs, tools/perf.ps1) and the F3 overlay (<see cref="ProfHud"/>) show where the script time goes, which
/// Godot's own monitors (one "process" number for everything) cannot. Use <c>using var _prof = Prof.Scope(Prof.Enemies);</c> as the first
/// line of a per-frame method: a struct (nothing allocated), one bool test when off, two Stopwatch reads when on; early returns are covered.
/// Names with a dot ("blocks.commit") are a part of their parent's time and are left out of the totals. Main thread only.
/// </summary>
public static class Prof
{
    /// <summary>Timing runs while the bench or the F3 overlay wants it.</summary>
    public static bool On => Bench || Overlay;
    public static bool Bench, Overlay;
    static readonly List<string> _names = new();
    static long[] _acc = new long[64], _last = new long[64]; static int[] _calls = new int[64], _lastCalls = new int[64];
    // allocated bytes (main thread) per scope: this frame, last frame, this minute (round 23: the steady hitches were gen-1 GC pauses)
    static long[] _bytes = new long[64], _lastBytes = new long[64], _minBytes = new long[64];
    public static int Id(string name)
    {
        int i = _names.IndexOf(name); if (i >= 0) return i;
        _names.Add(name);
        if (_names.Count > _acc.Length) { int n = _acc.Length * 2; Array.Resize(ref _acc, n); Array.Resize(ref _last, n); Array.Resize(ref _calls, n); Array.Resize(ref _lastCalls, n); Array.Resize(ref _bytes, n); Array.Resize(ref _lastBytes, n); Array.Resize(ref _minBytes, n); }
        return _names.Count - 1;
    }
    // the big per-frame systems (wrapped where they run); new ones: Prof.Id("name") once in a static field
    public static readonly int Player = Id("player"), Enemies = Id("enemies"), Projectiles = Id("projectiles"), Pets = Id("pets"), Npcs = Id("npcs"), NpcSchedule = Id("npc_schedule"),
        Blocks = Id("blocks"), BlocksCommit = Id("blocks.commit"), BlocksRemesh = Id("blocks.remesh"), BlocksLights = Id("blocks.lights"),
        World = Id("world"), WorldEnv = Id("world.env"), Flora = Id("flora"), Water = Id("water"), Weather = Id("weather"), Ambient = Id("ambient"),
        Hud = Id("hud"), HudDraw = Id("hud_draw"), Minimap = Id("hud_draw.minimap"), Ui = Id("ui"), Camera = Id("camera"),
        SpellFx = Id("spellfx"), Vfx = Id("vfx"), ChannelFx = Id("channelfx"), Torches = Id("torches"), Net = Id("net"),
        Gather = Id("gather"), Breakables = Id("breakables"), Placed = Id("placed"), Structures = Id("structures"), Sites = Id("sites"), Lands = Id("lands"), Zones = Id("zones"), Main = Id("main"),
        // parts (a dot: inside whatever system made them, not added to the timed total): effects made, damage numbers, a monster's
        // animation, move and statuses, the hero's spell casts, the strike hit tests
        VfxMake = Id("fx.sparks"), FloatText = Id("fx.text"), EnemyAnim = Id("enemies.anim"), EnemyMove = Id("enemies.move"), EnemyStatus = Id("enemies.status"),
        EnemyBrain = Id("enemies.brain"), PlayerCast = Id("player.cast"), Strike = Id("player.strike"), Loot = Id("loot"),
        // monsters made (spawn: _Ready, the body and model built; a system of its own, it runs wherever AddChild happens), struck, killed;
        // drops made; a body's model instanced
        EnemySpawn = Id("spawn"), EnemyBuild = Id("spawn.body"), EnemyHit = Id("fx.hit"), EnemyDie = Id("fx.die"), LootDrop = Id("fx.drop");

    public readonly struct Sc : IDisposable
    {
        readonly int _id; readonly long _t0, _b0;
        internal Sc(int id, long t0, long b0) { _id = id; _t0 = t0; _b0 = b0; }
        public void Dispose() { if (_t0 == 0) return; _acc[_id] += Stopwatch.GetTimestamp() - _t0; _calls[_id]++; _bytes[_id] += GC.GetAllocatedBytesForCurrentThread() - _b0; }
    }
    public static Sc Scope(int id) => On ? new Sc(id, Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread()) : default;
    /// <summary>Bytes the system allocated (main thread) in the last closed frame.</summary>
    public static long Bytes(int i) => _lastBytes[i];

    /// <summary>Closes the frame (ProfHud, last in the frame): the sums move to the "last frame" numbers and listeners (the bench) read them.</summary>
    public static event Action? FrameDone;
    public static void EndFrame()
    {
        int n = _names.Count;
        Array.Copy(_acc, _last, n); Array.Copy(_calls, _lastCalls, n); Array.Clear(_acc, 0, n); Array.Clear(_calls, 0, n);
        Array.Copy(_bytes, _lastBytes, n); for (int i = 0; i < n; i++) _minBytes[i] += _bytes[i]; Array.Clear(_bytes, 0, n);
        AllocMinute();
        FrameDone?.Invoke();
    }

    // once a minute: "[ALLOC] <scope> N MB/min" for the top allocating systems, the main thread's untimed share, other threads and GCs
    static long _minT0, _minMain0, _minAll0; static int _minGen0, _minGen1, _minGen2;
    static readonly List<int> _order = new();
    static void AllocMinute()
    {
        long now = Stopwatch.GetTimestamp();
        if (_minT0 == 0) { AllocReset(now); return; }
        double secs = (now - _minT0) / (double)Stopwatch.Frequency; if (secs < 60) return;
        long main = GC.GetAllocatedBytesForCurrentThread() - _minMain0, all = GC.GetTotalAllocatedBytes(false) - _minAll0, scoped = 0;
        int n = _names.Count; _order.Clear();
        for (int i = 0; i < n; i++) { if (_minBytes[i] > 0) _order.Add(i); if (!IsPart(i)) scoped += _minBytes[i]; }
        _order.Sort((a, b) => _minBytes[b].CompareTo(_minBytes[a]));
        double k = 60.0 / secs / 1048576.0;
        var sb = new StringBuilder();
        sb.Append($"[ALLOC] {all * k:0.0} MB/min in all: main thread {main * k:0.0} (scoped {scoped * k:0.0}, untimed {(main - scoped) * k:0.0}), other threads {(all - main) * k:0.0}; GCs gen0 {GC.CollectionCount(0) - _minGen0}, gen1 {GC.CollectionCount(1) - _minGen1}, gen2 {GC.CollectionCount(2) - _minGen2}");
        GD.Print(sb.ToString());
        for (int j = 0; j < _order.Count && j < 10; j++) { int i = _order[j]; if (_minBytes[i] * k < .05) break; GD.Print($"[ALLOC] {_names[i]} {_minBytes[i] * k:0.0} MB/min"); }
        AllocReset(now);
    }
    static void AllocReset(long now)
    {
        _minT0 = now; _minMain0 = GC.GetAllocatedBytesForCurrentThread(); _minAll0 = GC.GetTotalAllocatedBytes(false);
        _minGen0 = GC.CollectionCount(0); _minGen1 = GC.CollectionCount(1); _minGen2 = GC.CollectionCount(2);
        Array.Clear(_minBytes, 0, _names.Count);
    }
    public static int Count => _names.Count;
    public static string Name(int i) => _names[i];
    /// <summary>A part of another system's time (a dot in the name): not added to totals.</summary>
    public static bool IsPart(int i) => _names[i].IndexOf('.') >= 0;
    /// <summary>Milliseconds the system took in the last closed frame, and how many times it ran.</summary>
    public static double Ms(int i) => _last[i] * 1000.0 / Stopwatch.Frequency;
    public static int Calls(int i) => _lastCalls[i];
}

/// <summary>
/// Closes each profiler frame (runs last: ProcessPriority max) and draws the F3 overlay: FPS, frame time, Godot's monitors and the
/// systems by time (smoothed), so a slow spot can be read in normal play too. F3 toggles it; nothing is timed while it is off.
/// </summary>
public partial class ProfHud : CanvasLayer
{
    Label _l = null!; float _t; readonly double[] _ema = new double[128]; readonly int[] _cl = new int[128]; double _ft; ulong _lastUs; readonly StringBuilder _sb = new();
    public override void _Ready()
    {
        Layer = 120; ProcessMode = ProcessModeEnum.Always; ProcessPriority = int.MaxValue;
        _l = new Label { Position = new Vector2(8, 120), MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        _l.AddThemeFontSizeOverride("font_size", 13); _l.AddThemeColorOverride("font_outline_color", Colors.Black); _l.AddThemeConstantOverride("outline_size", 4);
        AddChild(_l);
    }
    public override void _Input(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.F3 }) { Prof.Overlay = !Prof.Overlay; _l.Visible = Prof.Overlay; GetViewport().SetInputAsHandled(); }
    }
    public override void _Process(double delta)
    {
        if (!Prof.On) return;
        Prof.EndFrame();
        if (!Prof.Overlay) return;
        ulong now = Time.GetTicksUsec(); double ft = _lastUs == 0 ? 0 : (now - _lastUs) / 1000.0; _lastUs = now; _ft = _ft * .9 + ft * .1;
        for (int i = 0; i < Prof.Count && i < _ema.Length; i++) { _ema[i] = _ema[i] * .9 + Prof.Ms(i) * .1; _cl[i] = Prof.Calls(i); }
        _t -= (float)delta; if (_t > 0) return; _t = .25f;   // the text four times a second (a label change costs a re-layout)
        _sb.Clear();
        _sb.Append($"F3 profiler   {Engine.GetFramesPerSecond():0} fps   frame {_ft:0.00} ms   process {Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000:0.00} ms   physics {Performance.GetMonitor(Performance.Monitor.TimePhysicsProcess) * 1000:0.00} ms\n");
        _sb.Append($"draws {Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame):0}   prims {Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame) / 1000:0}k   objects {Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame):0}   nodes {Performance.GetMonitor(Performance.Monitor.ObjectNodeCount):0}   vram {Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed) / 1048576:0} MB\n");
        _sb.Append($"materials: unique live {MatCache.LiveCountCached(GetTree().Root)}   shared cache {MatCache.Count}   made {MatCache.Made}   (each live material holds descriptor slots)\n");
        var order = new List<int>(); double tot = 0;
        for (int i = 0; i < Prof.Count && i < _ema.Length; i++) { order.Add(i); if (!Prof.IsPart(i)) tot += _ema[i]; }
        order.Sort((a, b) => _ema[b].CompareTo(_ema[a]));
        _sb.Append($"scripts timed {tot:0.00} ms/frame\n");
        foreach (int i in order) { if (_ema[i] < .005) break; _sb.Append($"  {Prof.Name(i),-18} {_ema[i],6:0.00} ms  x{_cl[i]}\n"); }
        _l.Text = _sb.ToString();
    }
}
