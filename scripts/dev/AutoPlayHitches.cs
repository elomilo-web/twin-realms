using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Godot;

namespace TwinRealms;

/// <summary>
/// AutoPlay's hitch record (round 22): every frame over 50 ms outside loading screens, per phase. For each one the scope that led it (the
/// largest top-level Prof scope, the renderer's CPU time, or the untimed rest: layout, shader compiles, resource loads, GC, engine work no
/// scope covers), its top 3 scopes, the physics step time, and whether a gen-1 or gen-2 garbage collection ran in it. The '== HITCHES'
/// table at the end of report.txt sums it up by phase; GC collection counts per phase alongside.
/// </summary>
public partial class AutoPlay
{
    sealed class HitchAgg { public int Led, InTop3; public double Total, Worst; }
    sealed class HitchPhase
    {
        public string Name = ""; public int Slow, WithGc1, WithGc2; public double SlowMs, Untimed, RenderCpu, Physics;
        public int Gc0Start, Gc1Start, Gc2Start, Gc0, Gc1, Gc2; public bool Open = true;
        public readonly Dictionary<string, HitchAgg> Scopes = new();
    }
    readonly List<HitchPhase> _hitch = new();
    HitchPhase? _hp; object? _hpFor; bool _rmOn; Rid _rmVp;

    /// <summary>Every frame (cheap): the renderer's CPU timing on, and the GC counts read at each phase change.</summary>
    void HitchFrame()
    {
        if (!_rmOn) { _rmOn = true; _rmVp = GetTree().Root.GetViewportRid(); RenderingServer.ViewportSetMeasureRenderTime(_rmVp, true); }
        if (!ReferenceEquals(_hpFor, _ps))
        {
            CloseHitchPhase();
            _hpFor = _ps;
            if (_ps != null) { _hp = new HitchPhase { Name = _ps.Name, Gc0Start = GC.CollectionCount(0), Gc1Start = GC.CollectionCount(1), Gc2Start = GC.CollectionCount(2) }; _hitch.Add(_hp); }
            else _hp = null;
        }
    }
    void CloseHitchPhase()
    {
        if (_hp == null || !_hp.Open) return;
        _hp.Open = false; _hp.Gc0 = GC.CollectionCount(0) - _hp.Gc0Start; _hp.Gc1 = GC.CollectionCount(1) - _hp.Gc1Start; _hp.Gc2 = GC.CollectionCount(2) - _hp.Gc2Start;
    }

    void NoteHitch(double ms, List<(string n, double ms, int calls)> parts, double timed, bool gc1, bool gc2)
    {
        var h = _hp; if (h == null) return;
        double rc = _rmVp.IsValid ? RenderingServer.ViewportGetMeasuredRenderTimeCpu(_rmVp) : 0;
        double phys = Performance.GetMonitor(Performance.Monitor.TimePhysicsProcess) * 1000.0;
        double untimed = Math.Max(0, ms - timed - rc);
        h.Slow++; h.SlowMs += ms; h.Untimed += untimed; h.RenderCpu += rc; h.Physics += phys;
        if (gc1) h.WithGc1++; if (gc2) h.WithGc2++;
        // the candidates for 'led it': the top-level scopes, the renderer and the untimed rest
        var cands = parts.Where(p => p.n.IndexOf('.') < 0).Select(p => (p.n, p.ms)).ToList();
        cands.Add(("render (cpu)", rc)); cands.Add(("untimed", untimed));
        cands.Sort((a, b) => b.ms.CompareTo(a.ms));
        for (int i = 0; i < cands.Count && i < 3; i++)
        {
            var (n, m) = cands[i]; if (m <= 0) continue;
            if (!h.Scopes.TryGetValue(n, out var a)) h.Scopes[n] = a = new HitchAgg();
            a.InTop3++; a.Total += m; if (m > a.Worst) a.Worst = m; if (i == 0) a.Led++;
        }
    }

    void HitchReport(StringBuilder r)
    {
        CloseHitchPhase();
        var ic = System.Globalization.CultureInfo.InvariantCulture;
        r.AppendLine();
        r.AppendLine("== HITCHES (every frame over 50 ms outside loading screens; 'led' = the largest share of that frame)");
        r.AppendLine("   per scope: frames led / frames in its top 3, total and worst ms in those frames. 'untimed' = frame - scripts timed - render cpu");
        r.AppendLine("   (layout, shader compiles, resource loads, GC pauses, engine work no scope covers). gc1/gc2 = slow frames with a gen-1/gen-2 collection in them.");
        int all = 0, allGc = 0;
        foreach (var h in _hitch.Where(x => x.Slow > 0 || x.Gc1 + x.Gc2 > 0))
        {
            all += h.Slow; allGc += h.WithGc1;
            r.AppendLine(string.Format(ic, "phase {0}: {1} slow frames ({2:0} ms avg; untimed {3:0}, render cpu {4:0}, physics step {5:0} ms avg); GC gen0/1/2 {6}/{7}/{8}, slow frames with gen1 {9}, gen2 {10}",
                h.Name, h.Slow, h.Slow == 0 ? 0 : h.SlowMs / h.Slow, h.Slow == 0 ? 0 : h.Untimed / h.Slow, h.Slow == 0 ? 0 : h.RenderCpu / h.Slow, h.Slow == 0 ? 0 : h.Physics / h.Slow, h.Gc0, h.Gc1, h.Gc2, h.WithGc1, h.WithGc2));
            foreach (var (n, a) in h.Scopes.OrderByDescending(kv => kv.Value.Led).ThenByDescending(kv => kv.Value.Total).Take(8))
                r.AppendLine(string.Format(ic, "   {0,-16} led {1,3} / top3 {2,3}   total {3,7:0} ms   worst {4,5:0} ms", n, a.Led, a.InTop3, a.Total, a.Worst));
        }
        // the whole run, by scope
        var tot = new Dictionary<string, HitchAgg>();
        foreach (var h in _hitch) foreach (var (n, a) in h.Scopes)
        {
            if (!tot.TryGetValue(n, out var t)) tot[n] = t = new HitchAgg();
            t.Led += a.Led; t.InTop3 += a.InTop3; t.Total += a.Total; t.Worst = Math.Max(t.Worst, a.Worst);
        }
        r.AppendLine(string.Format(ic, "whole run: {0} slow frames, {1} with a gen-1+ collection ({2:0}%)", all, allGc, all == 0 ? 0 : 100.0 * allGc / all));
        foreach (var (n, a) in tot.OrderByDescending(kv => kv.Value.Led).ThenByDescending(kv => kv.Value.Total).Take(12))
            r.AppendLine(string.Format(ic, "   {0,-16} led {1,4} / top3 {2,4}   total {3,8:0} ms   worst {4,5:0} ms", n, a.Led, a.InTop3, a.Total, a.Worst));
    }
}
