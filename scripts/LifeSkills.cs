using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Life and action skills (focus F-23/F-24/F-25; data/life.json): XP per skill id in PlayerStats.Life, levels from a curve per skill.
/// Every level past 1 adds the skill's "perLevel" stat-table keys through the stat pipeline's life stage (StatPipeline.Rebuild,
/// .devloop/systems/stats.md); milestone perks ("ms", every 10 levels) add their keys once reached; gems with "life_&lt;id&gt;" keys add
/// levels. Use <see cref="Award"/> for XP from play: it applies diminishing returns per skill (soft XP per minute) and keeps fractions,
/// so nothing can be leveled by spamming a key. Distance skills are fed by Player.LifeTick (PlayerLife.cs) from real movement only.
/// 2026-12-06 ("more life skills to level"): hunting, archaeology, armorsmithing, tailoring, carpentry, jewelcrafting, alchemy, enchanting,
/// taming, sailing, music, trading, exploration; the one-line hooks other files call are in LifeSkillsHooks.cs. Everything is local to
/// this hero (Game.D): nothing here is sent over the network, and a dedicated server awards nothing.
/// </summary>
public static partial class LifeSkills
{
    public sealed class Curve { public float Base = 40, Growth = 1.35f; public int Max = 50; }
    /// <summary>A milestone perk: from level Lv on, Keys are added (stat-table keys) and Text is shown.</summary>
    public sealed class Milestone { public int Lv; public string Text = ""; public readonly Dictionary<string, float> Keys = new(); }
    public sealed class Def
    {
        public string Id = "", Name = "", Group = "gather", Icon = "", Desc = "", Perk = "", How = "", GemKey = ""; public float Soft = 40;
        public readonly Dictionary<string, float> PerLevel = new();
        public readonly List<Milestone> Ms = new();
    }
    public sealed class Track { public float Per = 10, Xp = 1; }
    static readonly Dictionary<string, Curve> Curves = new();
    static readonly HashSet<string> _fromOwner = new();
    public static readonly Dictionary<string, Def> Defs = new();
    public static readonly List<string> Order = new();
    static readonly Dictionary<string, Track> _track = new();
    static readonly Track _noTrack = new();
    static JsonElement _root; static JsonDocument? _doc;
    /// <summary>The panel's sections, in order: id and title.</summary>
    public static readonly (string id, string title)[] Groups = { ("gather", "GATHERING"), ("craft", "CRAFTING"), ("adventure", "ADVENTURE"), ("action", "ACTIONS") };
    static string Title(string id) => Defs.TryGetValue(id, out var d) ? d.Name : id.Length == 0 ? id : char.ToUpper(id[0]) + id[1..];
    static readonly string[] Roman = { "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X" };

    public static void Load()
    {
        if (_doc != null) return;
        _doc = JsonUtil.Load("res://data/life.json"); _root = _doc.RootElement;
        var df = _root.TryGetProperty("defaults", out var dd) ? dd : default; bool hasDf = df.ValueKind == JsonValueKind.Object;
        float b0 = hasDf ? JsonUtil.F(df, "base", 40) : 40, g0 = hasDf ? JsonUtil.F(df, "growth", 1.35f) : 1.35f, s0 = hasDf ? JsonUtil.F(df, "soft", 40) : 40;
        int m0 = hasDf ? (int)JsonUtil.F(df, "max", 50) : 50; float mastery = hasDf ? JsonUtil.F(df, "masteryLevels", 2) : 2;
        foreach (var p in _root.GetProperty("skills").EnumerateObject())
        {
            var e = p.Value;
            var d = new Def { Id = p.Name, Name = JsonUtil.S(e, "n", p.Name), Group = JsonUtil.S(e, "group", "gather"), Icon = JsonUtil.S(e, "icon"), Desc = JsonUtil.S(e, "desc"), Perk = JsonUtil.S(e, "perk"), How = JsonUtil.S(e, "how"), Soft = JsonUtil.F(e, "soft", s0), GemKey = "life_" + p.Name };
            if (d.Group == "life") d.Group = "gather";   // (the old two groups)
            if (e.TryGetProperty("perLevel", out var pl)) foreach (var k in pl.EnumerateObject()) d.PerLevel[k.Name] = k.Value.GetSingle();
            int max = (int)JsonUtil.F(e, "max", m0);
            if (e.TryGetProperty("ms", out var ms) && ms.ValueKind == JsonValueKind.Object)
                foreach (var m in ms.EnumerateObject())
                {
                    if (!int.TryParse(m.Name, out int lv) || m.Value.ValueKind != JsonValueKind.Object) continue;
                    var st = new Milestone { Lv = lv, Text = JsonUtil.S(m.Value, "t") };
                    if (m.Value.TryGetProperty("k", out var kk)) foreach (var k in kk.EnumerateObject()) st.Keys[k.Name] = k.Value.GetSingle();
                    d.Ms.Add(st);
                }
            else if (d.PerLevel.Count > 0)
                for (int lv = 10, i = 0; lv <= max; lv += 10, i++)
                {   // default milestones: Mastery I..V, each worth masteryLevels more levels of the skill's own bonuses
                    var st = new Milestone { Lv = lv, Text = $"Mastery {Roman[Math.Min(i, Roman.Length - 1)]}: +{mastery:0.#} levels' worth of {d.Name.ToLowerInvariant()} bonuses" };
                    foreach (var kv in d.PerLevel) st.Keys[kv.Key] = kv.Value * mastery;
                    d.Ms.Add(st);
                }
            d.Ms.Sort((a, b) => a.Lv.CompareTo(b.Lv));
            Defs[p.Name] = d; Order.Add(p.Name);
            if (!_fromOwner.Contains(p.Name)) Curves[p.Name] = new Curve { Base = JsonUtil.F(e, "base", b0), Growth = JsonUtil.F(e, "growth", g0), Max = max };
        }
        if (_root.TryGetProperty("track", out var tr))
            foreach (var p in tr.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("per", out _)) _track[p.Name] = new Track { Per = JsonUtil.F(p.Value, "per", 10), Xp = JsonUtil.F(p.Value, "xp", 1) };
        LoadHooks();
    }
    /// <summary>A number under data/life.json "track" ("jumping.cooldown").</summary>
    public static float T(string path, float def)
    {
        // (cached by path: Player.LifeTick and the sneak numbers read these every frame, and the path split allocated)
        if (_tCache.TryGetValue(path, out var hit)) return hit.found ? hit.v : def;
        Load(); var e = _root.GetProperty("track"); bool ok = true;
        foreach (var part in path.Split('.')) { if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(part, out var n)) { ok = false; break; } e = n; }
        ok = ok && e.ValueKind == JsonValueKind.Number; float v = ok ? e.GetSingle() : 0;
        _tCache[path] = (ok, v); return ok ? v : def;
    }
    static readonly Dictionary<string, (bool found, float v)> _tCache = new();
    /// <summary>A list of strings under data/life.json "track" ("hunting.skins").</summary>
    static string[] TList(string path)
    {
        Load(); var e = _root.GetProperty("track");
        foreach (var part in path.Split('.')) { if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(part, out var n)) return Array.Empty<string>(); e = n; }
        return e.ValueKind == JsonValueKind.Array ? e.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").ToArray() : Array.Empty<string>();
    }

    /// <summary>Registers a skill's curve (called by the system that owns the skill, e.g. FishDb); it wins over life.json.</summary>
    public static void Define(string id, Curve c) { Curves[id] = c; _fromOwner.Add(id); }
    static Curve C(string id) { Load(); return Curves.TryGetValue(id, out var c) ? c : new Curve(); }

    /// <summary>XP needed to go from level lv to lv + 1.</summary>
    public static int Need(string id, int lv) { var c = C(id); return (int)Mathf.Round(c.Base * Mathf.Pow(lv, c.Growth)); }
    public static int Xp(PlayerStats d, string id) { d.Life ??= new(); if (d.LifeVer < MigrateVer) Migrate(d); return d.Life.GetValueOrDefault(id); }
    /// <summary>Level 1.. from the total XP (without gem levels).</summary>
    public static int Level(PlayerStats d, string id)
    {
        int xp = Xp(d, id), lv = 1, max = C(id).Max;
        while (lv < max) { int n = Need(id, lv); if (xp < n) break; xp -= n; lv++; }
        return lv;
    }
    public static int Level(string id) => Level(Game.D, id);
    /// <summary>Gem levels ("life_&lt;id&gt;" keys, F-10) on this hero.</summary>
    public static int GemLevels(string id) => Mathf.Max(0, (int)Game.TS[Defs.TryGetValue(id, out var d) ? d.GemKey : "life_" + id]);
    /// <summary>The level the bonuses use: earned level + gem levels ("life_&lt;id&gt;" keys, F-10).</summary>
    public static int Effective(string id) => Level(Game.D, id) + GemLevels(id);
    /// <summary>0..1 progress into the current level.</summary>
    public static float Progress(PlayerStats d, string id)
    {
        int xp = Xp(d, id), lv = 1, max = C(id).Max;
        while (lv < max) { int n = Need(id, lv); if (xp < n) return n > 0 ? (float)xp / n : 0; xp -= n; lv++; }
        return 1;
    }
    /// <summary>XP into the current level and what the level needs (max level: need 0).</summary>
    public static (int into, int need) Into(PlayerStats d, string id)
    {
        int xp = Xp(d, id), lv = 1, max = C(id).Max;
        while (lv < max) { int n = Need(id, lv); if (xp < n) return (xp, n); xp -= n; lv++; }
        return (0, 0);
    }
    public static int Max(string id) => C(id).Max;

    /// <summary>The stat keys a skill at this level gives (perLevel x (level - 1), plus every milestone reached).</summary>
    public static Dictionary<string, float> Mods(string id, int lv)
    {
        Load(); var m = new Dictionary<string, float>(); if (!Defs.TryGetValue(id, out var d) || lv <= 1) return m;
        foreach (var kv in d.PerLevel) m[kv.Key] = kv.Value * (lv - 1);
        foreach (var st in d.Ms) if (lv >= st.Lv) foreach (var kv in st.Keys) m[kv.Key] = m.GetValueOrDefault(kv.Key) + kv.Value;
        return m;
    }
    /// <summary>The next milestone above this level (null: all reached).</summary>
    public static Milestone? NextMilestone(string id, int lv)
    {
        Load(); if (!Defs.TryGetValue(id, out var d)) return null;
        foreach (var st in d.Ms) if (st.Lv > lv) return st;
        return null;
    }
    /// <summary>The milestone exactly at this level (null: none).</summary>
    public static Milestone? MilestoneAt(string id, int lv)
    {
        Load(); if (!Defs.TryGetValue(id, out var d)) return null;
        foreach (var st in d.Ms) if (st.Lv == lv) return st;
        return null;
    }

    /// <summary>Adds XP straight (no diminishing returns); on a level-up a toast with a fanfare (UiLife.cs LifeToast) and a stat rebuild. Returns the new level.</summary>
    public static int Gain(string id, int xp, PlayerStats? d = null, bool quiet = false)
    {
        d ??= Game.D; d.Life ??= new(); if (xp <= 0) return Level(d, id);
        int before = Level(d, id); d.Life[id] = d.Life.GetValueOrDefault(id) + xp; int after = Level(d, id);
        if (after > before)
        {
            if (!quiet && d == Game.D)
            {
                Milestone? hit = null; if (Defs.TryGetValue(id, out var df)) foreach (var st in df.Ms) if (st.Lv > before && st.Lv <= after) hit = st;
                if (Ui.I != null) Ui.I.LifeToast(id, after, hit); else Ui.Note($"{Title(id)} level {after}!", UiTheme.Highlight);
                Sfx.Play("level"); if (hit != null) Sfx.Play("coin", .7f, 1.2f);
                Flag.Event($"life {id} level {after}{(hit != null ? " milestone: " + hit.Text : "")}");
            }
            if (d == Game.D) Game.RecalcTree();   // the new level's bonus goes through the stat pipeline at once
            if (id == Cooking.Skill) Cooking.LearnByLevel(d, after, quiet);
        }
        return after;
    }

    // ---------------------------------------------------------------- XP from play: diminishing returns, fractions kept
    static readonly Dictionary<string, Queue<(double t, float xp)>> _recent = new();
    static readonly Dictionary<string, float> _frac = new();
    /// <summary>For the dev capture: total raw and awarded XP per skill since the last reset.</summary>
    public static readonly Dictionary<string, (float raw, float got)> Log = new();
    static double Now => Time.GetTicksMsec() / 1000.0;
    /// <summary>XP from play: scaled by soft / (soft + XP already got in the last 60 s); fractions carry over. Returns whole XP added.</summary>
    public static int Award(string id, float xp)
    {
        Load(); if (xp <= 0 || Net.Dedicated || !Defs.TryGetValue(id, out var def)) return 0;
        if (!_recent.TryGetValue(id, out var q)) _recent[id] = q = new();
        double now = Now; while (q.Count > 0 && now - q.Peek().t > 60) q.Dequeue();
        float recent = 0; foreach (var r in q) recent += r.xp;
        float got = xp * def.Soft / (def.Soft + recent);
        q.Enqueue((now, got));
        var lg = Log.GetValueOrDefault(id); Log[id] = (lg.raw + xp, lg.got + got);
        float f = _frac.GetValueOrDefault(id) + got; int whole = (int)f; _frac[id] = f - whole;
        if (whole > 0) Gain(id, whole);
        return whole;
    }
    /// <summary>A distance skill: metres of real movement (life.json track) turned into XP.</summary>
    public static void Moved(string id, float metres)
    {
        if (metres <= 0) return; Load(); var t = _track.GetValueOrDefault(id) ?? _noTrack;
        Award(id, metres / Mathf.Max(.1f, t.Per) * t.Xp);
    }
    public static void DevReset() { _recent.Clear(); _frac.Clear(); Log.Clear(); }

    // ---------------------------------------------------------------- save migration (PlayerStats.LifeVer)
    const int MigrateVer = 1;
    /// <summary>Once per hero: the skills added 2026-12-06 start from what an older hero already did (places discovered, pets bound,
    /// runes inscribed, finds searched, instruments owned). New heroes have done nothing, so they start at 0. Never takes XP away.</summary>
    public static void Migrate(PlayerStats d)
    {
        d.Life ??= new(); if (d.LifeVer >= MigrateVer) return; d.LifeVer = MigrateVer;   // (first: Gain reads Xp, which calls this)
        void Seed(string id, float xp) { int x = Mathf.RoundToInt(xp); if (x > 0 && !d.Life.ContainsKey(id)) d.Life[id] = x; }
        int places = 0, vistas = 0, finds = 0;
        if (d.Disc != null) foreach (var s in d.Disc) { if (s.StartsWith("vista:")) vistas++; else if (s.StartsWith("find:")) finds++; else places++; }
        Seed("exploration", Mathf.Max(0, places - 1) * 30 + vistas * 12);   // ("village" is every hero's start)
        Seed("archaeology", finds * 6);
        Seed("taming", (d.Pets?.Count ?? 0) * 30);
        int runes = 0; void Runes(IEnumerable<Item?>? l) { if (l != null) foreach (var it in l) if (it?.Ins != null) foreach (var kv in it.Ins) runes += kv.Value; }
        Runes(d.Eq?.Values); Runes(d.Inv); Runes(d.Stash);
        Seed("enchanting", runes * 5);
        Seed("music", (d.Instruments?.Count ?? 0) * 20);
    }

    /// <summary>The stats dump's life skill lines: level (+gem levels), XP, progress and the keys each gives.</summary>
    public static string DumpLines(PlayerStats d)
    {
        Load(); var sb = new StringBuilder("[life skills] level (+gem levels): xp into the level / needed; bonus keys = perLevel x (level - 1) + milestones (life stage)\n");
        foreach (var id in Order)
        {
            int lv = Level(d, id), gem = d == Game.D ? GemLevels(id) : 0; var (into, need) = Into(d, id);
            var m = Mods(id, lv + gem);
            sb.AppendLine($"    {id} {lv}{(gem > 0 ? $" (+{gem})" : "")}: {into}/{need}  {(m.Count == 0 ? "-" : string.Join(", ", m.Select(kv => $"{kv.Key} {kv.Value:+0.##;-0.##}")))}");
        }
        return sb.ToString().TrimEnd();
    }
}
