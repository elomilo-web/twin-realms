using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Trigger runes (2026-12-05, the owner: "make runes that trigger spells and skills under different circumstances consuming mana or stam
/// based on skill but does not require you to learn the skill to use"). Data: data/runes_trigger.json; docs/CLASSES_RUNES.md.
/// Design: a trigger rune IS an inscription rune. It joins Inscriptions' rune list at load (Inscriptions.Load -> AddTo), so carving it at the
/// Rune Table, its pack material "irune_&lt;id&gt;_&lt;level&gt;", inscribing / erasing it on the Inscribe bench, its rune slot, its stone picture,
/// the glow on the gear and its save data (Item.Ins id -> level: nothing new on the item) all come for free and load from old saves.
/// It holds no stat keys (empty levels); instead, while its item is worn and not worn out, Player.RuneEvent (below) casts its skill when
/// its condition happens: the skill's own mana / stamina cost, the skill's cooldown (at least the rune's cd and minCd), the hero's own
/// scaling at the rune's rank, aimed at the current target or the hero. It casts through Player.Execute, the path every other cast uses,
/// so friends see it like any cast. The caster-weapon rule (Proficiency.SpellBlock) does not apply: the rune is the magic.
/// </summary>
public static class TriggerRunes
{
    public sealed class Def
    {
        public string Id = "", Name = "", Skill = "", When = "", Desc = ""; public float Cd, P; public string[] On = Array.Empty<string>();
        public Color Col = Colors.White; public readonly List<Dictionary<string, int>> Cost = new();
    }
    static readonly Dictionary<string, Def> _r = new(); static readonly Dictionary<string, (string n, float p)> _cond = new();
    static int[] _rank = { 1, 3, 5 }; static float _minCd = 2, _lootChance = .006f, _bossChance = .25f; static float[] _lootLv = { .75f, .22f, .03f };
    static readonly List<string> _loot = new();
    public static int PerItem = 1;
    /// <summary>Compute's rank and rune slots come from this key, which no hero has: rank 1 and no Skill Runes (the rune level gives the rank).</summary>
    const string StateKey = "\u0001triggerrune";
    static bool _loaded;

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        if (!FileAccess.FileExists("res://data/runes_trigger.json")) return;
        using var doc = JsonUtil.Load("res://data/runes_trigger.json"); var r = doc.RootElement;
        static Dictionary<string, int> Obj(JsonElement e) { var d = new Dictionary<string, int>(); if (e.ValueKind == JsonValueKind.Object) foreach (var x in e.EnumerateObject()) if (x.Value.ValueKind == JsonValueKind.Number) d[x.Name] = x.Value.GetInt32(); return d; }
        static float[] Fa(JsonElement e, string k, float[] d) => e.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() > 0 ? a.EnumerateArray().Select(x => x.GetSingle()).ToArray() : d;
        _minCd = JsonUtil.F(r, "minCd", _minCd); PerItem = (int)JsonUtil.F(r, "perItem", PerItem);
        _rank = Fa(r, "rank", _rank.Select(x => (float)x).ToArray()).Select(x => Math.Max(1, (int)x)).ToArray();
        var baseCost = new List<Dictionary<string, int>>(); if (r.TryGetProperty("costBase", out var cb) && cb.ValueKind == JsonValueKind.Array) foreach (var x in cb.EnumerateArray()) baseCost.Add(Obj(x));
        var matN = Fa(r, "matN", new float[] { 1, 2, 3 });
        if (r.TryGetProperty("conditions", out var cs)) foreach (var p in cs.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Object) _cond[p.Name] = (JsonUtil.S(p.Value, "n", p.Name), JsonUtil.F(p.Value, "p"));
        if (r.TryGetProperty("loot", out var lo))
        {
            _lootChance = JsonUtil.F(lo, "chance", _lootChance); _bossChance = JsonUtil.F(lo, "bossChance", _bossChance); _lootLv = Fa(lo, "levels", _lootLv);
            if (lo.TryGetProperty("runes", out var lr) && lr.ValueKind == JsonValueKind.Array) foreach (var x in lr.EnumerateArray()) _loot.Add(x.GetString() ?? "");
        }
        if (r.TryGetProperty("runes", out var rs)) foreach (var p in rs.EnumerateObject())
        {
            if (p.Name.StartsWith("_") || p.Value.ValueKind != JsonValueKind.Object) continue; var e = p.Value;
            var d = new Def { Id = p.Name, Name = JsonUtil.S(e, "n", p.Name), Skill = JsonUtil.S(e, "skill"), When = JsonUtil.S(e, "when", "hit"), Desc = JsonUtil.S(e, "d"), Cd = JsonUtil.F(e, "cd") };
            d.P = JsonUtil.F(e, "p", _cond.TryGetValue(d.When, out var cd) ? cd.p : 0);
            string c = JsonUtil.S(e, "color", "#c8b0ff"); if (Color.HtmlIsValid(c)) d.Col = Color.FromHtml(c);
            d.On = e.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.Array ? on.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : new[] { "weapon", "armor" };
            if (e.TryGetProperty("cost", out var co) && co.ValueKind == JsonValueKind.Array) foreach (var x in co.EnumerateArray()) d.Cost.Add(Obj(x));
            else for (int lv = 0; lv < Math.Max(1, baseCost.Count); lv++)
            {
                var m = lv < baseCost.Count ? new Dictionary<string, int>(baseCost[lv]) : new();
                string mat = JsonUtil.S(e, "mat"); if (mat != "") m[mat] = m.GetValueOrDefault(mat) + (int)matN[Math.Min(lv, matN.Length - 1)];
                d.Cost.Add(m);
            }
            if (Skills.Get(d.Skill) == null) { GD.PushWarning($"runes_trigger.json: {d.Id} casts unknown skill '{d.Skill}': left out"); continue; }
            _r[d.Id] = d;
        }
    }
    public static Def? Get(string id) { Load(); return _r.GetValueOrDefault(id); }
    public static IEnumerable<Def> All { get { Load(); return _r.Values; } }

    /// <summary>Inscriptions.Load: every trigger rune joins the inscription runes (one empty stat level per rune level, Trigger set).</summary>
    public static void AddTo(Dictionary<string, Inscriptions.RuneDef> runes)
    {
        Load();
        foreach (var d in _r.Values)
        {
            if (runes.ContainsKey(d.Id)) { GD.PushWarning($"runes_trigger.json: '{d.Id}' is already an inscription rune: left out"); continue; }
            var rd = new Inscriptions.RuneDef { Id = d.Id, Name = d.Name, Desc = d.Desc, On = d.On, Col = d.Col, Trigger = true };
            for (int lv = 0; lv < d.Cost.Count; lv++) { rd.Levels.Add(new()); rd.Cost.Add(d.Cost[lv]); }
            runes[d.Id] = rd;
        }
    }

    // ---------------------------------------------------------------- the cast
    public static int RankOf(int lv) { Load(); return _rank[Math.Clamp(lv, 1, _rank.Length) - 1]; }
    /// <summary>The rune's skill as the hero would cast it at the rune's rank, with no Skill Runes (cost, cooldown and power included).</summary>
    public static SkillCalc Calc(Def r, int lv)
    {
        var c = Skills.Compute(r.Skill, StateKey); int rank = RankOf(lv);
        c.Dmg *= 1 + Skills.RankP * (rank - 1) / 100f; c.Rank = rank;   // the rank bonus Compute gives a learned skill of that rank
        return c;
    }
    public static float Cooldown(Def r, SkillCalc c) { Load(); return Mathf.Max(_minCd, Mathf.Max(r.Cd, c.Cd)); }
    /// <summary>The trigger runes on the hero's worn gear (worn-out pieces give nothing, as for every inscription).</summary>
    public static IEnumerable<(Def r, int lv)> Worn(PlayerStats d)
    {
        Load(); if (_r.Count == 0) yield break;
        foreach (var slot in PlayerStats.Slots)
        {
            var it = d.Eq.GetValueOrDefault(slot); if (it?.Ins == null || Durability.Broken(it)) continue;
            foreach (var (id, lv) in it.Ins) if (_r.TryGetValue(id, out var r)) yield return (r, lv);
        }
    }

    // ---------------------------------------------------------------- words
    public static string CondText(Def r) { Load(); var (n, _) = _cond.GetValueOrDefault(r.When, (r.When, 0f)); return n.Replace("{p}", r.P.ToString("0.#")); }
    /// <summary>"When you are hit: casts Frost Nova (rank 3). Costs 30 mana. 8 s cooldown." at the hero's current numbers.</summary>
    public static string Text(string id, int lv)
    {
        var r = Get(id); if (r == null) return ""; var k = Skills.Get(r.Skill); if (k == null) return "";
        var c = Calc(r, lv); var cost = new List<string>(); if (c.Mp > 0) cost.Add($"{c.Mp:0} mana"); if (c.St > 0) cost.Add($"{c.St:0} stamina");
        return $"{CondText(r)}: casts {k.Name} (rank {RankOf(lv)}). Costs {(cost.Count > 0 ? string.Join(" and ", cost) : "nothing")}. {Cooldown(r, c):0.#} s cooldown.";
    }

    // ---------------------------------------------------------------- loot
    /// <summary>A monster's death: now and then a trigger rune (data/runes_trigger.json loot). Returns its pack material id, or null.</summary>
    public static string? RollDrop(bool boss)
    {
        Load(); var pool = _loot.Where(_r.ContainsKey).ToList(); if (pool.Count == 0 || GD.Randf() >= (boss ? _bossChance : _lootChance)) return null;
        var r = _r[pool[GD.RandRange(0, pool.Count - 1)]];
        float tot = _lootLv.Take(r.Cost.Count).Sum(), x = GD.Randf() * Mathf.Max(.0001f, tot); int lv = 1;
        for (int i = 0; i < Math.Min(_lootLv.Length, r.Cost.Count); i++) { x -= _lootLv[i]; if (x <= 0) { lv = i + 1; break; } }
        return Inscriptions.MatId(r.Id, lv);
    }
}

/// <summary>Partial: trigger runes on the hero's worn gear (TriggerRunes.cs) react to what happens and cast their skills.</summary>
public partial class Player
{
    readonly Dictionary<string, double> _runeReady = new();   // rune id -> when it may fire again (seconds, real clock)
    readonly Dictionary<string, bool> _runeArmed = new();     // threshold runes: armed above the line, fire once on the way below it
    readonly Dictionary<string, float> _runeTimer = new();    // timer runes: seconds gathered in combat

    /// <summary>Something happened (hit, crit, kill, dodge, perfect, parry, block, spell): every worn trigger rune waiting for it tries to fire.
    /// foe = who it was about (the attacker, the dodged foe), else the current target.</summary>
    public void RuneEvent(string cond, Enemy? foe = null)
    {
        if (Dead) return;
        foreach (var (r, lv) in TriggerRunes.Worn(Game.D).ToList()) if (r.When == cond) RuneFire(r, lv, foe);   // (ToList: a cast may change the gear's state)
    }
    /// <summary>Per frame (SkillTick): the threshold conditions (health, mana) and the combat timer.</summary>
    void RuneTick(float dt)
    {
        if (Dead) return; var d = Game.D;
        foreach (var (r, lv) in TriggerRunes.Worn(d).ToList())
        {
            if (r.When is "lowhp" or "lowmana")
            {
                float frac = r.When == "lowhp" ? Hp / Mathf.Max(1, d.MaxHp()) : Mp / Mathf.Max(1, d.MaxMp());
                bool below = frac * 100f < r.P, armed = _runeArmed.GetValueOrDefault(r.Id, true);
                if (!below) _runeArmed[r.Id] = true;
                else if (armed && RuneFire(r, lv, null)) _runeArmed[r.Id] = false;   // fires once per fall below the line (retries while on cooldown)
            }
            else if (r.When == "timer")
            {
                if (!InCombat) { _runeTimer[r.Id] = 0; continue; }
                float t = _runeTimer.GetValueOrDefault(r.Id) + dt; _runeTimer[r.Id] = Mathf.Min(t, r.P);
                if (t >= r.P && NearestFoe(25f) != null && RuneFire(r, lv, null)) _runeTimer[r.Id] = 0;
            }
        }
    }
    /// <summary>One trigger rune goes off: off cooldown and the cost paid, its skill cast at the rune's rank with no animation (as auto-casts are),
    /// aimed at the foe given, the current target, the nearest foe, or the hero. False = it did not fire.</summary>
    bool RuneFire(TriggerRunes.Def r, int lv, Enemy? foe)
    {
        if (Dead || Mounted) return false;
        double now = Time.GetTicksMsec() / 1000.0; if (_runeReady.TryGetValue(r.Id, out var ready) && now < ready) return false;
        var k = Skills.Get(r.Skill); if (k == null || k.Kind == "resurrect") return false;
        var c = TriggerRunes.Calc(r, lv);
        if (!Affords(Mp, c.Mp) || !Affords(St, c.St)) return false;   // short of the skill's cost: it does not fire (the same rule as a cast)
        PayMp(c.Mp); if (c.St > 0) UseStamina(c.St);
        _runeReady[r.Id] = now + TriggerRunes.Cooldown(r, c);
        if (foe == null || !IsInstanceValid(foe) || foe.Dead) foe = Targeting.Aim is Enemy ta && IsInstanceValid(ta) && !ta.Dead ? ta : NearestFoe(25f);
        if (!SelfKinds.Contains(k.Kind) && k.Kind is not ("projectile" or "chain" or "melee" or "beam")) c.At = Ground(foe != null ? foe.GlobalPosition : GlobalPosition);   // placed skills land on the target, else at the hero's feet
        if (foe != null && !SelfKinds.Contains(k.Kind)) { var dd = foe.GlobalPosition - GlobalPosition; _modelYaw = Util.YawTo(dd.X, dd.Z); }
        LogCast(CastPath.Auto, r.Skill, $"trigger rune {r.Id} ({r.When}, rank {c.Rank}): paid {c.Mp:0} mp {c.St:0} st, rune cooldown {TriggerRunes.Cooldown(r, c):0.0}s");
        FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.5f, 0), r.Name, r.Col.Lightened(.2f), .7f);
        if (k.Kind is "leap" or "dash" or "rush") Slam(c, GlobalPosition, 1f);   // movement skills never move you by themselves: they slam where you stand (as auto-casts)
        else Execute(c, foe);
        return true;
    }
}
