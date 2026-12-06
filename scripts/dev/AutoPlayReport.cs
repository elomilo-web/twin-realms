using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>AutoPlay's output: timeline.txt (what it did, second by second), issues.json (every issue), report.txt (a summary per phase,
/// the issues by severity, suggested improvements).</summary>
public partial class AutoPlay
{
    readonly StringBuilder _timeline = new(); int _tlLines;
    public void Timeline(string s)
    {
        string line = $"{Now,7:0.0}s [{_phase}] {s}";
        if (_tlLines++ < 20000) _timeline.AppendLine(line);
        if (_tlLines % 200 == 0) WriteTimelineFile();
    }
    void WriteTimelineFile() { try { System.IO.File.WriteAllText(Dir + "timeline.txt", _timeline.ToString()); } catch { } }

    // ---- coverage: which features ran and which were skipped (and why), listed at the end of report.txt
    readonly List<(string feat, string how)> _coverage = new();
    readonly List<string> _phaseNames = new();
    /// <summary>Notes a feature as tested ("ran: ...") or not ("skipped: why").</summary>
    public void Cover(string feature, string how) { _coverage.Add((feature, how)); Timeline($"coverage: {feature}: {how}"); }

    void WriteIssues()
    {
        try
        {
            var rows = _issues.OrderBy(i => SevRank(i.Severity)).ThenBy(i => i.Time).Select(i => new
            {
                time = Math.Round(i.Time, 1), phase = i.Phase, kind = i.Kind, severity = i.Severity, detail = i.Detail, count = i.Count,
                shot = i.Shot == "" ? null : "shots/" + i.Shot, position = i.Position, backtrace = i.Bt == "" ? null : i.Bt.Length > 3000 ? i.Bt[..3000] : i.Bt,
            });
            var opts = new JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
            System.IO.File.WriteAllText(Dir + "issues.json", JsonSerializer.Serialize(new { run = RunName, seed = SeedArg, phasesDone = _done, issues = rows }, opts));
        }
        catch (Exception e) { GD.PrintErr("[AUTOPLAY] writing issues.json failed: " + e.Message); }
    }

    /// <summary>Issue groups (same kind and detail without numbers) with their total count, worst first.</summary>
    List<IssueRec> Grouped(IEnumerable<IssueRec> src) =>
        src.GroupBy(i => i.Kind + "|" + Digits.Replace(i.Detail, "#")).Select(g => { var f = g.First(); return new IssueRec { Time = f.Time, Phase = f.Phase, Kind = f.Kind, Severity = g.Min(x => SevRank(x.Severity)) switch { 0 => "critical", 1 => "high", 2 => "medium", 3 => "low", _ => "info" }, Detail = f.Detail, Shot = g.FirstOrDefault(x => x.Shot != "")?.Shot ?? "", Position = f.Position, Bt = f.Bt, Count = Math.Max(g.Count(), f.Count) }; })
           .OrderBy(i => SevRank(i.Severity)).ThenByDescending(i => i.Count).ToList();

    void WriteReport()
    {
        var r = new StringBuilder(); var sevs = new[] { "critical", "high", "medium", "low", "info" };
        r.AppendLine($"AUTOPLAY REPORT  run {RunName}  seed {SeedArg}  game {Game.Version}  {Now / 60:0.0} min");
        r.AppendLine($"Issues: {string.Join(", ", sevs.Select(s => $"{_issues.Where(i => i.Severity == s).Sum(i => 1)} {s}"))} ({_groups.Values.Sum(g => g.n)} incl. repeats). Files: issues.json, timeline.txt, shots/.");
        r.AppendLine($"Played: {Presses} key presses, {Clicks} clicks, {Swings} swings, {Heavies} heavy, {Guards} guards ({Parries} parry taps), {Rolls} rolls, {SkillCasts} skill casts, {Kills} kills, {PotionsDrunk} potions; {Shortcuts} short-cut teleports, {Unsticks} unstick moves; {MobsSeen} monsters watched ({MobsHunted} hunted the hero), {NumbersSeen} floating numbers, {LabelsChecked} labels checked.");
        if (_loads.Count > 0) r.AppendLine($"Loading screens: {_loads.Count}, average {_loads.Average():0.0} s, longest {_loads.Max():0.0} s.");
        r.AppendLine();
        r.AppendLine("== PHASES");
        foreach (var p in Stats)
        {
            var mine = _issues.Where(i => i.Phase == p.Name).ToList();
            r.AppendLine($"-- {p.Name}: {p.What}");
            r.AppendLine($"   {p.T1 - p.T0:0} s, {p.Fps:0} fps avg, worst frame {p.WorstMs:0} ms, {p.Spikes50} frames > 50 ms ({p.Spikes150} > 150 ms), {p.LoadFrames} frames under a loading screen");
            r.AppendLine($"   input {p.Presses} presses, {p.Clicks} clicks; {p.Swings} swings, {p.Casts} casts, {p.KillsN} kills; {p.ShortcutsN} short-cuts, {p.UnsticksN} unstick moves");
            r.AppendLine($"   nodes {p.Nodes0} -> {p.Nodes1}, orphans {p.Orphans0} -> {p.Orphans1}, objects {p.Objects0} -> {p.Objects1}, resources {p.Resources0} -> {p.Resources1}, memory {p.Mem0:0} -> {p.Mem1:0} MB, video {p.Vid0:0} -> {p.Vid1:0} MB");
            if (p.Did.Count > 0) r.AppendLine("   did: " + string.Join("; ", p.Did.Take(40)) + (p.Did.Count > 40 ? $"; ... ({p.Did.Count} in all)" : ""));
            if (mine.Count == 0) r.AppendLine("   no issues");
            else
            {
                r.AppendLine("   issues: " + string.Join(", ", mine.GroupBy(i => i.Kind).OrderBy(g => g.Min(x => SevRank(x.Severity))).ThenByDescending(g => g.Count()).Select(g => $"{g.Key} x{g.Sum(x => 1)}")));
                foreach (var g in Grouped(mine).Take(5)) r.AppendLine($"     [{g.Severity}] {g.Kind}{(g.Count > 1 ? " x" + g.Count : "")}: {Cut(g.Detail, 220)}{(g.Shot != "" ? "  (shots/" + g.Shot + ")" : "")}");
            }
        }
        r.AppendLine();
        r.AppendLine("== ALL ISSUES (grouped, by severity)");
        foreach (var g in Grouped(_issues))
        {
            r.AppendLine($"[{g.Severity}] {g.Kind}{(g.Count > 1 ? " x" + g.Count : "")}  ({g.Phase}, {g.Time:0} s{(g.Position != "" ? ", at " + g.Position : "")}){(g.Shot != "" ? "  shots/" + g.Shot : "")}");
            r.AppendLine("    " + Cut(g.Detail, 600));
            if (g.Bt != "") r.AppendLine("    " + Cut(g.Bt.Replace("\n", "\n    "), 1200));
        }
        r.AppendLine();
        r.AppendLine("== SUGGESTED IMPROVEMENTS (heuristics, to look at by eye)");
        foreach (var s in Suggestions()) r.AppendLine("- " + s);
        r.AppendLine();
        r.AppendLine("== COVERAGE (what ran, what was skipped)");
        foreach (var name in _phaseNames) r.AppendLine($"phase {name}: {(_done.Contains(name) ? "ran" : "skipped")}");
        foreach (var (feat, how) in _coverage) r.AppendLine($"  {feat}: {how}");
        HitchReport(r);
        try { System.IO.File.WriteAllText(Dir + "report.txt", r.ToString()); } catch (Exception e) { GD.PrintErr("[AUTOPLAY] writing report.txt failed: " + e.Message); }
    }
    static string Cut(string s, int n) => s.Length > n ? s[..n] + "..." : s;

    List<string> Suggestions()
    {
        var l = new List<string>(); int K(string kind) => _issues.Where(i => i.Kind == kind).Sum(i => 1);
        if (_loads.Count > 0 && _loads.Max() > 8) l.Add($"Long loading screens: the longest was {_loads.Max():0.0} s (average {_loads.Average():0.0} s over {_loads.Count}). Players notice anything past ~5 s.");
        foreach (var p in Stats.Where(p => p.Fps > 0 && p.Fps < 40)) l.Add($"Phase {p.Name} averaged {p.Fps:0} fps (worst frame {p.WorstMs:0} ms): see tools/perf.ps1 for where the time goes.");
        foreach (var p in Stats.Where(p => p.Frames > 0 && p.Spikes50 > p.Frames / 50)) l.Add($"Phase {p.Name}: {100.0 * p.Spikes50 / p.Frames:0.0}% of frames took over 50 ms (stutter).");
        if (_menuClicks.Count > 0) foreach (var (m, n) in _menuClicks.Where(x => x.Value > 3)) l.Add($"Reaching '{m}' took {n} clicks or keys: a shortcut or a direct key would help.");
        if (MobsSeen > 5 && MobsHunted * 4 < MobsSeen && Stats.Any(p => p.Name == "melee")) l.Add($"Monsters rarely engage: {MobsHunted} of {MobsSeen} watched ever hunted the hero (fights may feel one-sided).");
        if (K("monster_never_arrives") > 2) l.Add($"{K("monster_never_arrives")} monsters never reached the hero while hunting: their pathing gives up on walls and slopes.");
        if (K("hero_stuck_path") + K("hero_stuck") > 4) l.Add($"The hero got stuck {K("hero_stuck_path") + K("hero_stuck")} times walking about (steps, slopes, props): see the shots for the spots.");
        if (K("interact_focus_miss") > 0) l.Add($"Interact missed its target {K("interact_focus_miss")} times when standing next to it and facing it: the focus cone or range may be too tight.");
        if (K("text_clipped") + K("text_offscreen") > 0) l.Add($"{K("text_clipped")} cut-off and {K("text_offscreen")} off-screen texts in menus and the HUD.");
        if (K("text_small") > 0) l.Add($"{K("text_small")} texts drawn under 11 px: hard to read on a laptop screen.");
        if (K("camera_view_blocked") + K("camera_in_geometry") > 2) l.Add($"The camera lost the hero behind walls or inside geometry {K("camera_view_blocked") + K("camera_in_geometry")} times.");
        if (K("fight_no_damage") > 0) l.Add($"{K("fight_no_damage")} fights went 14 s without damage: reach, aim or hit detection may be off against those monsters.");
        if (Shortcuts > 12) l.Add($"The bot needed {Shortcuts} short-cut teleports to get places (stuck or far): paths may be blocked.");
        if (_deaths > 3) l.Add($"The hero died {_deaths} times outside the death phase: the difficulty may spike (see the timeline for where).");
        if (l.Count == 0) l.Add("Nothing stood out.");
        return l;
    }
    readonly Dictionary<string, int> _menuClicks = new(); int _deaths;
}
