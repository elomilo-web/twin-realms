using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Godot;

namespace TwinRealms;

/// <summary>
/// AUTOPLAY bot: godot --path . -- --autoplay[=seed] [--autoplay-minutes=N] [--autoplay-only=phase,...]   (tools/autoplay.ps1, docs/AUTOPLAY.md).
/// It plays the game like a person through the game's own input paths (input actions pressed and released, key events in the character
/// creator, clicks on menu buttons, the camera turned the way mouse motion turns it) with a small goal-driven brain: pick a target (a
/// monster, a block, an NPC, a chest, a dungeon door, an updraft, the bed...), steer to it (stuck: jump, strafe, turn, give up), act, move
/// on. It walks through every phase of the game (AutoPlayPhases*.cs) while detectors (AutoPlayDetect.cs) watch for errors, falls out of the
/// world, stuck heroes and monsters, camera trouble, frame spikes, leaks, broken menus and odd numbers. Output: bot_out/autoplay/&lt;run&gt;/
/// report.txt, issues.json, timeline.txt, shots/*.png, copied to bot_out/autoplay/latest/. Quiet: the window is on screen but never takes
/// the mouse or the focus (tools/autoplay.ps1 writes an unfocusable override.cfg; Player.BotKeys reads the actions pressed by code).
/// Never hangs: a watchdog per phase, a global time limit, and the report is written even when a phase throws.
/// </summary>
public partial class AutoPlay : Node
{
    public static bool Wanted() => OS.GetCmdlineUserArgs().Any(a => a == "--autoplay" || a.StartsWith("--autoplay="));
    static string Arg(string k, string d) { foreach (var a in OS.GetCmdlineUserArgs()) if (a.StartsWith(k + "=")) return a[(k.Length + 1)..]; return d; }
    public static readonly int SeedArg = int.TryParse(Arg("--autoplay", ""), out int s) ? s : (int)(DateTime.Now.Ticks % 100000);
    static float MinutesArg => float.TryParse(Arg("--autoplay-minutes", "25"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float m) && m > 0 ? m : 25f;
    static string[] OnlyArg => Arg("--autoplay-only", "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    public const int W = 1280, H = 720;
    public static AutoPlay? I;

    /// <summary>Main (one hook line): its own save and settings files, no sound, a 1280x720 window, then the title screen as usual.</summary>
    public static void Boot(Node main)
    {
        Game.SavePath = "user://autoplay_save.json"; Game.SetPath = "user://autoplay_settings.json";
        // "Quit to title" reloads the main scene and Main boots again: the bot lives under the tree's root (not the scene), so it plays on
        // through the reload (the save phase), and the second boot neither clears the save nor starts a second bot
        bool again = I != null && IsInstanceValid(I);
        if (!again)
            try
            {   // a fresh save: every hero slot empty, so the bot creates its hero on the title screen like a new player
                string dir = ProjectSettings.GlobalizePath("user://");
                foreach (var f in System.IO.Directory.GetFiles(dir, "autoplay_save*")) System.IO.File.Delete(f);
            }
            catch (Exception e) { GD.PrintErr("[AUTOPLAY] could not clear the old save: " + e.Message); }
        Game.Set = new Settings { Master = 0 }; Inputs.ResetAll(false); Sfx.ApplyVolumes();
        if (DisplayServer.GetName() != "headless") { DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed); DisplayServer.WindowSetSize(new Vector2I(W, H)); }
        Game.ApplyDisplay();
        if (again) { Say("main scene reloaded (quit to title): the bot plays on"); return; }
        var bot = new AutoPlay { Name = "AutoPlay" }; I = bot;   // (I set now: Main's _Ready may run again before the deferred add)
        main.GetTree().Root.CallDeferred(Node.MethodName.AddChild, bot);   // (the root is busy adding the scene during Main._Ready)
    }

    // ---------------------------------------------------------------- run state
    public Random Rng = new(SeedArg);
    public string Dir = "", RunName = "";
    string _phase = "boot"; bool _cancel, _over; double _t0; float _deadline;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    /// <summary>Seconds since the run began (real time).</summary>
    public double Now => _clock.Elapsed.TotalSeconds;
    public string PhaseName => _phase;
    static Player P => Player.Instance!;
    static bool HasHero => Player.Instance != null && IsInstanceValid(Player.Instance);

    sealed class PhaseAbort : Exception { public PhaseAbort(string m) : base(m) { } }
    // every phase runs under its own number (flowing through its awaits): a phase stopped by its watchdog that wakes up later finds the
    // number changed and stops at its next wait instead of playing on beside the next phase
    static readonly System.Threading.AsyncLocal<int> _myGen = new(); int _gen;
    bool Stale => _cancel || _myGen.Value != _gen;

    public override void _Ready()
    {
        I = this; ProcessMode = ProcessModeEnum.Always;
        RunName = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_s" + SeedArg;
        Dir = ProjectSettings.GlobalizePath("res://") + "bot_out/autoplay/" + RunName + "/";
        System.IO.Directory.CreateDirectory(Dir + "shots");
        // on top where the owner can watch. Not NoFocus: an unfocusable D3D12 window showed only grey (the frames never reached it);
        // the mouse is still never captured, so the owner keeps working in other windows
        if (DisplayServer.GetName() != "headless") DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.AlwaysOnTop, true);
        Input.MouseMode = Input.MouseModeEnum.Visible;
        HookLogs();
        _deadline = MinutesArg * 60f;
        Say($"seed {SeedArg}, {MinutesArg:0.#} min, out {Dir}");
        Timeline($"run {RunName} seed {SeedArg} limit {MinutesArg:0.#} min only [{string.Join(",", OnlyArg)}]");
        _ = Run();
    }
    public override void _ExitTree() { UnhookLogs(); if (I == this) I = null; }

    public override void _Process(double delta)
    {
        // a quiet run never takes the mouse: the follow camera, the HUD and closing a menu all ask for it back
        if (Input.MouseMode != Input.MouseModeEnum.Visible) Input.MouseMode = Input.MouseModeEnum.Visible;
        if (Game.Background) Game.SetBackground(false);   // the window never has focus: no background frame cap
        Player.BotKeys = HasHero;   // the hero reads the actions pressed by code (Player.cs: captured || BotKeys)
        DetectFrame(delta);
        SpikeParts();
    }

    // ---------------------------------------------------------------- what ran in a slow frame
    // The frame profiler (Prof.cs) times the game's systems all run long; the frame before this one is closed by ProfHud (last in the frame),
    // so here its numbers are the previous frame's. A frame over 150 ms outside a loading screen gets its slowest systems in the timeline,
    // with the share no script timer covered (layout, shader compiles, resource loads, GC) and the window that was open.
    ulong _spLast; int _spN; string _workPrev = ""; int _gcPrev1 = -1, _gcPrev2 = -1;
    public string LastClick = "";
    void SpikeParts()
    {
        if (!Prof.Bench) Prof.Bench = true;
        HitchFrame();
        ulong now = Time.GetTicksUsec(); double ms = _spLast == 0 ? 0 : (now - _spLast) / 1000.0; _spLast = now;
        // one-off work (window builds, model take-ins: Ui.Work) noted over this frame and the one before (which of the two ran first in the
        // frame depends on the node order)
        string w = Ui.TakeWork(), work = (_workPrev + (_workPrev != "" && w != "" ? "; " : "") + w); _workPrev = w;
        int g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2); bool gcHere = g1 != _gcPrev1 || g2 != _gcPrev2; bool gc2Here = g2 != _gcPrev2; _gcPrev1 = g1; _gcPrev2 = g2;
        if (ms < 50 || LoadScreen.Busy || Engine.GetProcessFrames() - _shotFrame < 3) return;
        // every frame over 50 ms (round 22): its top 3 scopes and the untimed share, kept per phase for the '== HITCHES' table
        var parts = new List<(string n, double ms, int calls)>(); double timed = 0;
        for (int i = 0; i < Prof.Count; i++) { double m = Prof.Ms(i); if (m < .5) continue; parts.Add((Prof.Name(i), m, Prof.Calls(i))); if (!Prof.IsPart(i)) timed += m; }
        parts.Sort((a, b) => b.ms.CompareTo(a.ms));
        NoteHitch(ms, parts, timed, gcHere, gc2Here);
        // the timeline line: frames over 150 ms, and in the first seconds (title, creator) from 50 ms (the round 7-8 181 ms frame at 2.4 s)
        bool early = Now < 6;
        if (ms < (early ? 50 : 150) || _spN >= 40) return;
        _spN++;
        string top = string.Join(", ", parts.Take(6).Select(p => $"{p.n} {p.ms:0} ms x{p.calls}"));
        string win = Ui.AnyOpen && Ui.I?.PanelName is { Length: > 0 } wn ? wn : Ui.AnyOpen ? "a window" : "none";
        Timeline($"slow frame {ms:0} ms: scripts timed {timed:0} ms ({(top == "" ? "nothing timed" : top)}), untimed {Math.Max(0, ms - timed):0} ms (layout, shaders, loads, GC); window {win}; nodes {Performance.GetMonitor(Performance.Monitor.ObjectNodeCount):0}; one-off work: {(work == "" ? "none noted" : work)}; last click {(LastClick == "" ? "none" : LastClick)}; draw calls {Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame):0}, video {Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed) / 1048576:0} MB");
    }

    public static void Say(string s) => GD.Print("[AUTOPLAY] " + s);

    // ---------------------------------------------------------------- waiting (real time, through pauses and hit-stop) and cancelling
    /// <summary>Waits real seconds; throws when the phase's watchdog or the global limit fired, so every loop ends promptly.</summary>
    public async Task Wait(float s)
    {
        await ToSignal(GetTree().CreateTimer(Mathf.Max(0.001f, s), true, false, true), SceneTreeTimer.SignalName.Timeout);
        if (Stale) throw new PhaseAbort("cancelled");
    }
    async Task Delay(float s) => await ToSignal(GetTree().CreateTimer(Mathf.Max(0.001f, s), true, false, true), SceneTreeTimer.SignalName.Timeout);
    public async Task Frame() { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); if (Stale) throw new PhaseAbort("cancelled"); }
    /// <summary>Seconds left for the running phase (its watchdog budget) or the whole run, whichever ends first. The phases pace their
    /// loops on this; it used to be the whole run's time only, so the loops ran on past their phase's budget into the watchdog.</summary>
    public float Left => (float)(Math.Min(_deadline, _phaseEnd) - Now);
    /// <summary>Seconds left for the whole run.</summary>
    public float RunLeft => (float)(_deadline - Now);
    double _phaseEnd = double.MaxValue;
    /// <summary>Waits until cond holds (true) or the time runs out (false).</summary>
    public async Task<bool> Until(Func<bool> cond, float timeout, float step = .1f)
    {
        for (float t = 0; t < timeout; t += step) { if (cond()) return true; await Wait(step); }
        return cond();
    }

    // ---------------------------------------------------------------- phases
    public record Phase(string Name, string What, float Budget, Func<Task> Fn);
    readonly List<Phase> _phases = new();
    readonly List<string> _done = new();

    async Task Run()
    {
        try { await RunAll(); }
        catch (Exception e) { Issue("critical", "autoplay_crash", "the autoplay run itself threw: " + e.GetType().Name + ": " + e.Message, bt: e.ToString()); }
        try { await Finish(); } catch (Exception e) { GD.PrintErr("[AUTOPLAY] finish threw: " + e); }
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();   // (the Godot .NET shutdown race, as the other bots)
        GetTree().Quit(0);
    }

    async Task RunAll()
    {
        BuildPhases();
        var only = OnlyArg; bool Want(string n) => only.Length == 0 || only.Any(o => n.Equals(o, StringComparison.OrdinalIgnoreCase) || n.StartsWith(o, StringComparison.OrdinalIgnoreCase));
        var list = _phases.Where(p => Want(p.Name)).ToList();
        if (list.Count == 0) { Issue("high", "autoplay_config", "no phase matches --autoplay-only=" + string.Join(",", only) + "; phases: " + string.Join(",", _phases.Select(p => p.Name))); return; }
        // the hero has to exist: the create phase makes it through the title screen; without it a quick start
        if (!list.Any(p => p.Name == "create")) await RunPhase(new Phase("start", "quick start: a hero made without the creator", 120, QuickStart));
        float budgetSum = list.Sum(p => p.Budget);
        foreach (var ph in list)
        {
            if (RunLeft < 20) { Timeline($"time limit: skipping {ph.Name}"); Issue("info", "autoplay_skipped", $"phase {ph.Name} skipped: the global time limit ran out"); continue; }
            if (ph.Name != "create" && ph.Name != "start" && !HasHero) { Issue("critical", "no_hero", $"phase {ph.Name} skipped: no hero in the world"); continue; }
            // the remaining time shared out over the remaining phases by their budgets
            float rest = list.SkipWhile(p => p != ph).Sum(p => p.Budget), share = Mathf.Max(30f, (RunLeft - 15f) * ph.Budget / Mathf.Max(1f, rest));
            await RunPhase(ph with { Budget = Mathf.Min(ph.Budget * 1.5f, share) });
        }
    }

    const float PhaseBreath = 2.5f;   // seconds standing still between phases
    async Task RunPhase(Phase ph)
    {
        // a breath between phases (the user: "playing the game too quickly ... hard to catch"): stand still and let the scene settle
        // on screen before the next test starts
        if (HasHero) { ReleaseAll(); await Delay(PhaseBreath); }
        _phase = ph.Name; _cancel = false; Say($"--- phase {ph.Name} ({ph.Budget:0} s): {ph.What}"); Timeline($"--- phase {ph.Name}: {ph.What} (budget {ph.Budget:0} s)");
        BeginPhaseStats(ph.Name, ph.What);
        Task t; _gen++; _myGen.Value = _gen; _phaseEnd = Now + ph.Budget - 3;   // (3 s spare for the phase's own wrap-up)
        try { t = ph.Fn(); } catch (Exception e) { t = Task.FromException(e); }
        var limit = Delay(ph.Budget);
        var first = await Task.WhenAny(t, limit);
        if (first != t)
        {
            _cancel = true; Timeline($"watchdog: {ph.Name} over its {ph.Budget:0} s budget, stopping it");
            Issue("medium", "phase_watchdog", $"phase {ph.Name} ran past its {ph.Budget:0} s budget and was stopped (something took far longer than a player would wait)");
            await Task.WhenAny(t, Delay(10f));
            if (!t.IsCompleted) Issue("high", "phase_hung", $"phase {ph.Name} did not stop within 10 s of its watchdog (an await that never returns)");
        }
        if (t.IsFaulted && t.Exception?.InnerException is { } ex && ex is not PhaseAbort)
            Issue("critical", "phase_threw", $"phase {ph.Name} threw {ex.GetType().Name}: {ex.Message}", bt: ex.ToString());
        _cancel = false; _phaseEnd = double.MaxValue;
        try { await Cleanup(); } catch (Exception e) { Issue("high", "cleanup_threw", $"cleanup after {ph.Name} threw: {e.Message}", bt: e.ToString()); }
        EndPhaseStats();
        _done.Add(ph.Name); WriteIssues();   // issues.json is kept current: a run killed from outside still leaves its findings
    }

    /// <summary>A monster gone at once: out of the tree (its exit takes it out of Enemy.All), then freed.</summary>
    static void DropFoe(Enemy e)
    {
        if (!IsInstanceValid(e) || e.IsQueuedForDeletion()) return;
        if (Targeting.Current == e) Targeting.Clear();
        e.GetParent()?.RemoveChild(e); e.QueueFree();
    }

    /// <summary>After a phase: every input let go, menus shut, out of dungeons and off the horse, the hero healed and standing.</summary>
    async Task Cleanup()
    {
        ReleaseAll();
        if (Ui.I != null && Ui.AnyOpen && Ui.InGame) { Ui.I.Close(); Input.MouseMode = Input.MouseModeEnum.Visible; }
        if (!HasHero) return;
        if (Player.BuildMode) { Player.BuildMode = false; }
        if (P.Sneaking) await TapA(Inputs.Sneak);
        if (P.Mounted) P.ToggleMount(true);
        if (Arenas.Active) Arenas.End(false);
        if (Dungeon.Active) { Timeline("cleanup: leaving the dungeon"); Dungeon.Leave(false); Quiet(60); }
        if (World.Realm != 0) World.ForceRealm(0);
        // dev spawns out of the tree now (out of Enemy.All with it), then freed: QueueFree alone left the Ogre Brute of the death phase
        // standing until the frame's end, and the next phase's first walk picked it to fight (round 21: ObjectDisposedException)
        int gone = 0; foreach (var e in _spawned) if (IsInstanceValid(e) && !e.IsQueuedForDeletion()) { DropFoe(e); gone++; }
        _spawned.Clear();
        if (gone > 0) Timeline($"cleanup: {gone} dev-spawned monster(s) removed");
        // a town bounty and its guards hunting the hero (a resisted arrest): noted, then cleared, so the next phase is not one long guard
        // fight (round 18: four phases ran out of time fighting Town Guards on every walk)
        if (Game.D.Bounty is { Count: > 0 } bounty)
        {
            int guards = 0; foreach (var g in Enemy.All.OfType<Enemy>().Where(x => IsInstanceValid(x) && !x.Dead && x.Type == "townGuard").ToList()) { DropFoe(g); guards++; }
            Timeline($"cleanup: dev: a bounty ({string.Join(", ", bounty.Select(kv => $"{kv.Key} {kv.Value}g"))}) and {guards} hunting town guards cleared");
            bounty.Clear(); Game.Notify();
        }
        Targeting.Clear(); Admin.God = false;
        for (int i = 0; i < 100 && LoadScreen.Busy; i++) await Delay(.1f);
        if (P.Dead) { for (int i = 0; i < 80 && P.Dead; i++) await Delay(.1f); }
        if (HasHero && !P.Dead) { P.Hp = Game.D.MaxHp(); P.Mp = Game.D.MaxMp(); P.St = Game.D.MaxSt(); }
    }

    // ---------------------------------------------------------------- the end
    async Task Finish()
    {
        _phase = "finish"; _over = true; ReleaseAll();
        DrainLogs();
        TailGodotLog();
        if (HasHero) { try { await Shot("final", true); } catch { } }
        WriteIssues(); WriteReport(); WriteTimelineFile();
        CopyLatest();
        Say($"done: {_issues.Count} issues ({_issues.Count(i => i.Severity == "critical")} critical) -> {Dir}report.txt");
    }

    void CopyLatest()
    {
        try
        {
            // (latest is written only when a run ends; while a run goes on it still holds the run before. A file in it held open by a
            // viewer made the whole-folder delete throw and left latest stale (round 14): now each old file is removed on its own,
            // one that cannot be is skipped, and every new file is written over whatever is there)
            string root = ProjectSettings.GlobalizePath("res://") + "bot_out/autoplay/", latest = root + "latest/";
            System.IO.Directory.CreateDirectory(latest + "shots");
            int stuck = 0;
            foreach (var f in System.IO.Directory.GetFiles(latest, "*", System.IO.SearchOption.AllDirectories)) { try { System.IO.File.Delete(f); } catch { stuck++; } }
            int failed = 0;
            foreach (var f in System.IO.Directory.GetFiles(Dir)) { try { System.IO.File.Copy(f, latest + System.IO.Path.GetFileName(f), true); } catch { failed++; } }
            foreach (var f in System.IO.Directory.GetFiles(Dir + "shots")) { try { System.IO.File.Copy(f, latest + "shots/" + System.IO.Path.GetFileName(f), true); } catch { failed++; } }
            System.IO.File.WriteAllText(root + "latest.txt", RunName + (failed > 0 || stuck > 0 ? $"\n(latest is partial: {failed} files could not be copied, {stuck} old files were held open; the full run is in {RunName}/)" : "") + "\n");
            if (failed > 0 || stuck > 0) GD.PrintErr($"[AUTOPLAY] latest: {failed} copies failed, {stuck} old files held open");
        }
        catch (Exception e) { GD.PrintErr("[AUTOPLAY] copying to latest failed: " + e.Message); }
    }
}
