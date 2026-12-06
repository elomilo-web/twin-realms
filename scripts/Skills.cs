using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

public class SkillState { public int Rank = 1; public List<string> Sup = new(); }

/// <summary>
/// A macro: a chain of learned skills played by one key (PlayerMacros.cs). The skills do not need to be on the hotbar.
/// Loop: 0 = tap plays it once, hold keeps looping (skipping skills on cooldown); 1 = tap starts looping, tap again stops;
/// 2 = always plays once. Gap = seconds between steps; MaxWait = how long a single pass waits for a skill still on cooldown.
/// </summary>
public class Macro
{
    public string Name = "";
    public List<MacroStep> Steps = new();
    public int Loop = 0;
    public float Gap = .15f, MaxWait = 2f;
}
/// <summary>One macro step: a skill id and an extra pause after it (seconds).</summary>
public class MacroStep { public string Skill = ""; public float Delay = 0f; }

public class SkillDef
{
    public string Id = "", Name = "", Kind = "projectile", Type = "physical", Scale = "spell", Desc = "";
    public List<string> Tags = new();
    public float Mp, St, Cd = 1, Cast = .3f, Dmg, Lvl, Mult = 1, Radius, Speed = 30, Spread, Dur, Tick = .5f, Heal, Knock, Stun, Up, Arc = 60, Range = 3, Delay, Leech;
    public float Taunt;   // taunt strength factor (x the skill's resolved power): foes in the radius turn on the caster for its duration
    public Dictionary<string, float> X = new();   // extra numbers for the newer kinds ("x" in skills.json): ward, hot, cleanse, store, pull, hpCost, execute...
    public float XOr(string k, float d) => X.TryGetValue(k, out var v) ? v : d;
    public int Count = 1, Pierce, Chain, Req = 1, Cost = 1; public bool Homing, Self, Behind, Crit, Arrow;
    /// <summary>"anyWeapon": a spell cast through any weapon, no caster needed (hybrid classes' own magic; Proficiency.SpellBlock).</summary>
    public bool AnyWeapon;
    public Dictionary<string, float[]> Status = new(); public Dictionary<string, float> Buff = new();
    // crafted spells (Spellcraft.cs): modifier cards built into the skill (support ids, applied on top of the socketed ones),
    // the hidden skill its second section fires where this one ends ("" = none), and whether it was built from cards
    public List<string> CardMods = new(); public string Then = ""; public bool Crafted;
}
public class SupportDef { public string Id = "", Name = "", Desc = ""; public List<string> Tags = new(); public int Cost = 1, Req = 1; public Dictionary<string, float> Num = new(); public string Auto = "", Convert = ""; public Dictionary<string, float[]> Status = new(); }

/// <summary>A skill with rank, supports and passives resolved: everything needed to fire it.</summary>
public class SkillCalc
{
    public SkillDef Def = null!; public string Type = "physical";
    public float Dmg, Mp, St, Cd, Cast, Radius, Speed, Spread, Knock, Stun, Up, Leech, Execute, Heal, Dur, Tick, AutoCd;
    public float CritC;      // extra crit chance (%) from modifiers
    public float SelfHeal;   // % of max health restored each time the skill goes off
    public float ManaBack;   // % of the mana and stamina cost refunded each time the skill goes off
    public int Count, Pierce, Chain, Echo; public bool Homing; public string Auto = "";
    public int GemRank;      // extra ranks from gems (skill_<id>, school_<tag>; Gems.cs), capped by data/gems.json maxRankBonus
    // where a modifier has no natural meaning for a kind of skill it is turned into one that does (Skills.Compute):
    public float Range, Arc;        // melee and dash reach (area modifiers widen them)
    public float Delay;             // strikes: time before the hit lands (speed modifiers shorten it)
    public float Jump = 10f;        // how far chained arcs leap between foes
    public float SpinStep = .26f;   // whirlwind: time per turn
    public float MoveMul = 1f;      // leap and dash travel time
    public bool Burst; public float BurstR = 4f;   // heals and buffs: a burst around you that carries the on-hit modifiers
    public Vector3? At;      // aimed skills: where the player put the preview while holding the key
    public float Charge;     // charged skills: 0..1, how long the key was held (empowers the cast)
    public float DurMul = 1, TickMul = 1;   // the modifiers' duration and tick-rate multipliers (F-13 spell zones read them)
    public int Rank = 1;     // the rank used (with gems)
    public bool InZone;      // F-13: this crafted-spell section was set off by a lingering zone's tick (zones cannot nest unless allowed)
    public List<(string id, float chance, float durMul, float pow)> Status = new();
    /// <summary>A hit from this skill; a critical one deals the hero's crit multiplier.</summary>
    public HitInfo Hit(float dmg, Vector3 from, bool crit) => new() { Damage = crit ? dmg * Game.D.CritMult() : dmg, From = from, Knock = Knock, Stun = Stun, Up = Up, Crit = crit, IsPlayer = true, Attacker = Player.Instance, Type = Type, Statuses = Status, Leech = Leech, Execute = Execute, Fire = Type == "fire", Stagger = Stun > 0 || Up > 0 || Knock >= 6f };
}

/// <summary>Active skills and support modifiers from data/skills.json, the player's skill state, and how supports change a skill.</summary>
public static class Skills
{
    static readonly Dictionary<string, SkillDef> _s = new(); static readonly Dictionary<string, SupportDef> _p = new();
    public static readonly List<string> SkillOrder = new(), SupportOrder = new();
    public static float RankP = 15; public static int MaxRank = 5;
    public static SkillDef? Get(string id) { Load(); return _s.GetValueOrDefault(id); }
    public static SupportDef? Sup(string id) { Load(); return _p.GetValueOrDefault(id); }
    public static IEnumerable<SkillDef> All { get { Load(); foreach (var k in SkillOrder) yield return _s[k]; } }
    public static IEnumerable<SupportDef> AllSupports { get { Load(); foreach (var k in SupportOrder) yield return _p[k]; } }

    /// <summary>Crafted spells (Spellcraft.cs) join the skills at run time. listed = shown in the skills menu (the second sections and the menu preview are not).</summary>
    public static void Register(SkillDef s, bool listed) { Load(); _s[s.Id] = s; if (listed) { if (!SkillOrder.Contains(s.Id)) SkillOrder.Add(s.Id); } else SkillOrder.Remove(s.Id); }
    public static void Unregister(string id) { _s.Remove(id); SkillOrder.Remove(id); }
    /// <summary>Modifier cards: supports that only crafted spells hold (not in the modifier tree, not socketable).</summary>
    public static void RegisterSupport(SupportDef s) { Load(); _p[s.Id] = s; }

    static Dictionary<string, float[]> St(JsonElement e)
    {
        var d = new Dictionary<string, float[]>(); if (!e.TryGetProperty("status", out var s)) return d;
        foreach (var x in s.EnumerateObject()) { var l = new List<float>(); foreach (var v in x.Value.EnumerateArray()) l.Add(v.GetSingle()); d[x.Name] = l.ToArray(); }
        return d;
    }
    static void Load()
    {
        if (_s.Count > 0) return;
        using var doc = JsonUtil.Load("res://data/skills.json"); var r = doc.RootElement;
        RankP = JsonUtil.F(r, "rankP", 15); MaxRank = (int)JsonUtil.F(r, "maxRank", 5);
        if (r.TryGetProperty("sockets", out var so))
        {
            SockBase = (int)JsonUtil.F(so, "base", 1); SockPer = Math.Max(1, (int)JsonUtil.F(so, "perRanks", 2)); MaxSockets = (int)JsonUtil.F(so, "max", 3);
            if (so.TryGetProperty("atRank", out var ar) && ar.ValueKind == JsonValueKind.Array) { SockAt = ar.EnumerateArray().Select(x => x.GetInt32()).ToArray(); MaxSockets = SockAt.Length; }   // Skill Rune slots (SkillRunes.cs)
        }
        foreach (var p in r.GetProperty("skills").EnumerateObject())
        {
            var e = p.Value; float F(string k, float d = 0) => JsonUtil.F(e, k, d); bool B(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
            var s = new SkillDef
            {
                Id = p.Name, Name = JsonUtil.S(e, "n", p.Name), Kind = JsonUtil.S(e, "kind", "projectile"), Type = JsonUtil.S(e, "type", "physical"), Scale = JsonUtil.S(e, "scale", "spell"), Desc = JsonUtil.S(e, "d"),
                Mp = F("mp"), St = F("st"), Cd = F("cd", 1), Cast = F("cast", .3f), Dmg = F("dmg"), Lvl = F("lvl"), Mult = F("mult", 1), Radius = F("radius"), Speed = F("speed", 30), Spread = F("spread"), Dur = F("dur"), Tick = F("tick", .5f),
                Heal = F("heal"), Knock = F("knock"), Stun = F("stun"), Up = F("up"), Arc = F("arc", 60), Range = F("range", 3), Delay = F("delay"), Leech = F("leech"), Taunt = F("taunt"),
                Count = (int)F("count", 1), Pierce = (int)F("pierce"), Chain = (int)F("chain"), Req = (int)F("req", 1), Cost = (int)F("cost", 1), Homing = B("homing"), Self = B("self"), Behind = B("behind"), Crit = B("crit"), Arrow = B("arrow"), AnyWeapon = B("anyWeapon"), Status = St(e),
            };
            if (e.TryGetProperty("tags", out var t)) foreach (var x in t.EnumerateArray()) s.Tags.Add(x.GetString() ?? "");
            if (e.TryGetProperty("buff", out var bf)) foreach (var x in bf.EnumerateObject()) s.Buff[x.Name] = x.Value.GetSingle();
            if (e.TryGetProperty("x", out var xs)) foreach (var x in xs.EnumerateObject()) s.X[x.Name] = x.Value.GetSingle();
            _s[p.Name] = s; SkillOrder.Add(p.Name);
        }
        foreach (var p in r.GetProperty("supports").EnumerateObject())
        {
            var e = p.Value; var s = new SupportDef { Id = p.Name, Name = JsonUtil.S(e, "n", p.Name), Desc = JsonUtil.S(e, "d"), Cost = (int)JsonUtil.F(e, "cost", 1), Req = (int)JsonUtil.F(e, "req", 1) };
            if (e.TryGetProperty("tags", out var t)) foreach (var x in t.EnumerateArray()) s.Tags.Add(x.GetString() ?? "");
            if (e.TryGetProperty("mods", out var m))
            {
                foreach (var x in m.EnumerateObject())
                    if (x.Value.ValueKind == JsonValueKind.Number) s.Num[x.Name] = x.Value.GetSingle();
                    else if (x.Name == "auto") s.Auto = x.Value.GetString() ?? "";
                    else if (x.Name == "convert") s.Convert = x.Value.GetString() ?? "";
                s.Status = St(m);
            }
            _p[p.Name] = s; SupportOrder.Add(p.Name);
        }
    }

    // ---------------------------------------------------------------- rules
    static int SockBase = 1, SockPer = 2; static int[]? SockAt;
    /// <summary>Most rune slots a skill can open (data/skills.json "sockets").</summary>
    public static int MaxSockets = 3;
    /// <summary>Rune slots open at a rank (data/skills.json sockets.atRank: the rank each slot opens at).</summary>
    public static int Sockets(int rank) { Load(); if (SockAt != null) { int n = 0; foreach (var a in SockAt) if (rank >= a) n++; return n; } return Math.Min(MaxSockets, SockBase + rank / SockPer); }
    /// <summary>The rank at which slot i (0-based) opens.</summary>
    public static int SocketRank(int i) { Load(); if (SockAt != null && i < SockAt.Length) return SockAt[i]; for (int r = 1; r <= Math.Max(MaxRank, 1) * 4; r++) if (Sockets(r) > i) return r; return MaxRank; }
    /// <summary>Every modifier fits every skill and they all combine (a support's tags only place it in the modifier tree).</summary>
    public static bool Fits(SupportDef s, SkillDef k) => true;
    public static bool Known(string id) => Game.D.Skills.ContainsKey(id);

    /// <summary>Old saves and new characters: class skills are learned and put on the bar.</summary>
    public static void GrantStarting(PlayerStats d)
    {
        Load(); Spellcraft.Sync(d);   // the hero's crafted spells become skills, new heroes get their starter cards
        SkillRunes.Migrate(d);   // 2026-12-05: old unlocked modifiers become Skill Rune items once; extra sockets give their runes back
        Forms.Register(d);   // A-16: animal and spirit forms are skills too (Transform.cs)
        foreach (var id in Classes.Get(d.Class).Skills) if (_s.ContainsKey(id) && !d.Skills.ContainsKey(id) && !d.Forgot.Contains(id)) d.Skills[id] = new SkillState();   // (not the ones you chose to unlearn)
        if (d.Skills.Count == 0 && d.Forgot.Count == 0) foreach (var id in new[] { "fire", "nova", "heal", "zap" }) d.Skills[id] = new SkillState();
        if (d.Bar == null || d.Bar.Length < 6) { var nb = new string[6]; if (d.Bar != null) Array.Copy(d.Bar, nb, d.Bar.Length); d.Bar = nb; }
        bool empty = Array.TrueForAll(d.Bar, b => string.IsNullOrEmpty(b));
        if (empty) { int i = 0; foreach (var id in Classes.Get(d.Class).Skills) if (d.Skills.ContainsKey(id) && i < 6) d.Bar[i++] = id; if (i == 0) foreach (var id in d.Skills.Keys) if (i < 6) d.Bar[i++] = id; }
    }

    public static string? Unlock(string id)
    {
        var d = Game.D; var s = Get(id); if (s == null) return "Unknown skill";
        if (Known(id)) return "Already learned"; if (d.Level < s.Req) return $"Requires level {s.Req}";
        if (ClassSkills.LockWhy(d, id) is { } why) return why;   // class skills open with points in their skill tree path (data/skill_paths.json)
        if (d.RankPts < s.Cost) return "Not enough skill ranks";
        d.RankPts -= s.Cost; d.Skills[id] = new SkillState(); d.Forgot.Remove(id); for (int i = 0; i < d.Bar.Length; i++) if (string.IsNullOrEmpty(d.Bar[i])) { d.Bar[i] = id; break; }
        return null;
    }
    /// <summary>
    /// Right-click in the skills menu: one rank comes off (its point back). At rank 1 the skill is unlearned: off the hotbar, its learn
    /// cost back (class skills were free, so nothing for those), and it stays unlearned. Sockets beyond the new rank's count empty.
    /// </summary>
    public static string? RankDown(string id, out string done)
    {
        var d = Game.D; var s = Get(id); done = "";
        if (s == null || !d.Skills.TryGetValue(id, out var st)) return "Not learned";
        if (st.Rank <= 1 && s.Crafted) return $"{s.Name} is a crafted spell: take it apart at a Skill Crafting Table to get its cards back";
        if (st.Rank > 1)
        {
            st.Rank--; d.RankPts++; int back = 0;
            while (st.Sup.Count > Sockets(st.Rank)) { if (st.Sup[^1] != "") { SkillRunes.Give(SkillRunes.IdFor(st.Sup[^1]), 1); back++; } st.Sup.RemoveAt(st.Sup.Count - 1); }   // runes in closed slots go back to the pack
            done = $"{s.Name} is now rank {st.Rank} (+1 skill point)" + (back > 0 ? $"; {back} rune{(back > 1 ? "s" : "")} back in your pack" : ""); return null;
        }
        foreach (var sid in st.Sup) if (sid != "") SkillRunes.Give(SkillRunes.IdFor(sid), 1);   // unlearned: its runes go back to the pack
        st.Sup.Clear();
        bool free = Classes.Get(d.Class).Skills.Contains(id);
        d.Skills.Remove(id); if (!d.Forgot.Contains(id)) d.Forgot.Add(id);
        for (int i = 0; i < d.Bar.Length; i++) if (d.Bar[i] == id) d.Bar[i] = "";
        if (!free) d.RankPts += s.Cost;
        done = $"Unlearned {s.Name}" + (free ? " (a class skill: it cost nothing to learn)" : $" (+{s.Cost} skill point{(s.Cost > 1 ? "s" : "")})");
        return null;
    }
    public static string? RankUp(string id)
    {
        var d = Game.D; if (!d.Skills.TryGetValue(id, out var st)) return "Not learned"; if (st.Rank >= MaxRank) return "Max rank"; if (d.RankPts < 1) return "Not enough skill ranks";
        d.RankPts--; st.Rank++; return null;
    }
    public static string? UnlockSupport(string id)
    {
        var d = Game.D; var s = Sup(id); if (s == null) return "Unknown"; if (d.Supports.Contains(id)) return "Already unlocked"; if (d.Level < s.Req) return $"Requires level {s.Req}"; if (d.RankPts < s.Cost) return "Not enough skill ranks";
        d.RankPts -= s.Cost; d.Supports.Add(id); return null;
    }
    /// <summary>
    /// Places the Skill Rune of a support in a skill's rune slot (support "" or null empties the slot). The rune comes out of the pack
    /// (PlayerStats.Mats "srune_&lt;id&gt;"); the rune it replaces, or the one taken out, goes back into the pack (data/runes_skill.json remove: "return").
    /// A support still in the old unlocked list (dev tools) fits without a rune.
    /// </summary>
    public static string? Socket(string skill, int slot, string? support)
    {
        var d = Game.D; if (!d.Skills.TryGetValue(skill, out var st)) return "Not learned"; var k = Get(skill)!;
        while (st.Sup.Count < Sockets(st.Rank)) st.Sup.Add("");
        if (slot < 0 || slot >= Sockets(st.Rank)) return $"Rune slot locked (opens at rank {SocketRank(Math.Max(0, slot))})";
        string old = st.Sup[slot]; support ??= "";
        if (old == support) return null;
        if (support != "")
        {
            var s = Sup(support); if (s == null) return "Unknown rune"; if (!Fits(s, k)) return "Does not fit this skill";
            if (st.Sup.Contains(support)) return "That rune is already in another slot of this skill";
            if (!SkillRunes.Take(SkillRunes.IdFor(support)) && !d.Supports.Contains(support)) return $"You have no {SkillRunes.NameOf(SkillRunes.IdFor(support))}: craft one at a Rune Table";
        }
        st.Sup[slot] = support;
        if (old != "") SkillRunes.Give(SkillRunes.IdFor(old), 1);
        return null;
    }

    /// <summary>
    /// Resolves a skill: base damage (spell: dmg + lvl x character level, times spell power; weapon: mult x weapon damage), rank bonus,
    /// support modifiers (more/less damage multiply; area, speed, cost and cooldown add up), passive bonuses (cdr, mcost, skillP, area), and statuses.
    /// </summary>
    public static SkillCalc Compute(string id, string? stateOf = null)
    {
        // stateOf: whose rank and sockets to use (a crafted spell's second section uses the spell's own)
        // stat-table keys through StatPipeline.Key: capped (cdr at most 50%, castSpd at least -50%, mcost at least -75%; data/stats.json)
        Load(); var d = Game.D; Func<string, float> K = StatPipeline.Key; var k = _s[id]; var st = d.Skills.GetValueOrDefault(stateOf ?? id) ?? new SkillState();
        var c = new SkillCalc { Def = k, Type = k.Type, Radius = k.Radius, Speed = k.Speed, Spread = k.Spread, Knock = k.Knock, Stun = k.Stun, Up = k.Up, Leech = k.Leech, Heal = k.Heal, Dur = k.Dur, Tick = k.Tick, Count = k.Count, Pierce = k.Pierce, Chain = k.Chain, Homing = k.Homing };
        int rank = Math.Clamp(st.Rank, 1, Math.Max(1, MaxRank));   // a rank 0 or past the max (old or edited saves) no longer scales damage down or past rank 5
        // gems (F-10): levels of this one skill, plus levels of every school it belongs to (its tags and damage type); may pass the max rank, capped by data
        { GemDb.Load(); float gb = K("skill_" + (stateOf ?? id)); foreach (var tag in k.Tags.Append(k.Type).Distinct()) gb += K("school_" + tag); c.GemRank = Math.Clamp((int)MathF.Round(gb), 0, GemDb.MaxRankBonus); rank += c.GemRank; }
        float more = 1 + RankP * (rank - 1) / 100f, aoe = 1 + K("aoeP") / 100f, spd = 1, cost = 1 + K("mcost") / 100f, cd = 1 - K("cdr") / 100f, cast = 1, knock = 1, dur = 1, tick = 1, heal = 1;
        float supMore = 1, supAoe = 1; bool off = false, offCrit = false;   // the modifiers' own share, for the stand-in effects below
        foreach (var kv in k.Status) c.Status.Add((kv.Key, kv.Value.Length > 0 ? kv.Value[0] : 1, kv.Value.Length > 1 ? kv.Value[1] : 1, kv.Value.Length > 2 ? kv.Value[2] : 0));
        foreach (var sid in k.CardMods.Count > 0 ? st.Sup.Concat(k.CardMods) : st.Sup)
        {
            var s = Sup(sid); if (s == null || !Fits(s, k)) continue; float N(string key) => s.Num.GetValueOrDefault(key);
            supMore *= 1 + N("dmgP") / 100f; supAoe += N("aoeP") / 100f;
            off |= s.Status.Count > 0 || s.Convert != "" || N("stun") > 0 || N("up") > 0 || N("knockP") > 0 || N("execute") > 0 || N("pierce") > 0 || N("leech") > 0;
            offCrit |= N("critC") > 0 || N("homing") > 0;
            if (N("homing") > 0 && k.Homing) c.CritC += 10;   // a skill that already seeks: it seeks weak spots instead
            more *= 1 + N("dmgP") / 100f; aoe += N("aoeP") / 100f; spd += N("projSpeedP") / 100f; cost += N("costP") / 100f; cd += N("cdP") / 100f; cast += N("castP") / 100f; knock += N("knockP") / 100f;
            c.Count += (int)N("projCount"); c.Pierce += (int)N("pierce"); c.Chain += (int)N("chain"); c.Echo += (int)N("echo"); c.Homing |= N("homing") > 0;
            c.Stun += N("stun"); c.Up += N("up"); c.Leech += N("leech"); c.Execute += N("execute");
            dur += N("durP") / 100f; tick += N("tickP") / 100f; heal += N("healP") / 100f; c.CritC += N("critC"); c.SelfHeal += N("selfHeal"); c.ManaBack += N("manaBack");
            // several triggers combine: each fires on its own; the shown auto-cast is the first one, its delay the shortest
            if (s.Auto != "") { if (c.Auto == "") c.Auto = s.Auto; float a = N("autoCd"); c.AutoCd = c.AutoCd > 0 ? Mathf.Min(c.AutoCd, a) : a; }
            if (s.Convert != "") c.Type = s.Convert;
            foreach (var kv in s.Status) c.Status.Add((kv.Key, kv.Value[0], kv.Value.Length > 1 ? kv.Value[1] : 1, kv.Value.Length > 2 ? kv.Value[2] : 0));
        }
        c.Execute += k.XOr("execute", 0);
        string kind = k.Kind; bool support = kind is "heal" or "buff" or "enchant" or "ward";
        float baseDmg = k.Scale == "weapon" ? d.WpnDmg() * k.Mult : (k.Dmg + k.Lvl * d.Level) * d.SpellPow();
        if (support && baseDmg <= 0) baseDmg = (3.2f + .64f * d.Level) * d.SpellPow();   // heals and buffs: what their burst hits for (x0.4 number scale: was 8 + 1.6 per level)
        c.Dmg = Mathf.Max(0, baseDmg * more * (1 + K("skillP") / 100f));
        c.Radius = k.Radius * Mathf.Max(.3f, aoe); c.Knock *= knock;
        c.DurMul = Mathf.Max(.3f, dur); c.TickMul = Mathf.Max(.25f, tick); c.Rank = rank;
        c.Dur = k.Dur * Mathf.Max(.3f, dur); c.Tick = k.Tick; c.Heal = k.Heal * Mathf.Max(0, heal); c.ManaBack = Mathf.Min(c.ManaBack, 90f);
        c.Speed = k.Speed; c.Range = k.Range; c.Arc = k.Arc; c.Delay = k.Delay;
        c.Mp = k.Mp * Mathf.Max(0, cost) * (1f - Mathf.Clamp(d.Weapon?.Mc ?? 0f, 0f, .9f));   // a weapon's mana cost cut never makes mana negative
        c.St = k.St * Mathf.Max(0, cost);
        float cdMul = Mathf.Max(.2f, cd), castMul = Mathf.Max(.3f, cast);

        // ---- every modifier does something on every kind of skill: where its natural effect has no meaning, it gets a stand-in
        // speed: projectiles fly faster; anything else is quicker to use, strikes land sooner, leaps and dashes travel faster
        if (kind == "projectile") c.Speed = k.Speed * Mathf.Max(.3f, spd);
        else if (spd > 1) { float q = 1 + (spd - 1) * .5f; castMul /= q; c.Delay = k.Delay / spd; c.MoveMul = 1f / q; }
        // pierce: projectiles pass through foes; anything else sunders armor (25% chance per point)
        if (kind != "projectile") { int extra = c.Pierce - k.Pierce; if (extra > 0) c.Status.Add(("shred", Mathf.Min(1f, .25f * extra), 1, 0)); c.Pierce = 0; }
        // homing: projectiles seek; placed zones drift after foes; chains leap farther; anything else finds weak spots (+10% crit)
        if (c.Homing && !k.Homing && kind != "projectile")
        {
            if (kind == "zone" && !k.Self) { }
            else { c.Homing = false; if (kind == "chain") c.Jump *= 1.5f; else c.CritC += 10; }
        }
        // area, on skills without an area of their own: projectiles explode, melee and dash reach farther and wider, chains leap farther,
        // heals heal more, buffs last longer
        float sa = Mathf.Max(.3f, supAoe);
        if (k.Radius <= 0 && supAoe != 1)
            switch (kind)
            {
                case "projectile": if (supAoe > 1) c.Radius = 3f * (supAoe - 1); break;
                case "melee": c.Range = k.Range * sa; c.Arc = Mathf.Min(180, k.Arc * sa); break;
                case "dash": c.Range = k.Range * sa; break;
                case "chain": c.Jump *= sa; break;
                case "heal": c.Heal *= 1 + (supAoe - 1) * .5f; break;
                case "buff": c.Dur *= 1 + (supAoe - 1) * .5f; break;
            }
        c.BurstR = 4f * Mathf.Max(.5f, sa);
        // knockback on a skill that had none: a shove
        if (k.Knock <= 0 && knock > 1) c.Knock = (knock - 1) * 2.5f;
        // tick rate: zones pulse faster, whirlwind turns faster, anything else recovers faster
        if (kind == "zone") c.Tick = k.Tick * Mathf.Max(.25f, tick);
        else if (kind == "spin") c.SpinStep = .26f * Mathf.Max(.4f, tick);
        else if (tick != 1) cdMul *= Mathf.Max(.2f, 1 + (tick - 1) * .5f);
        // duration: statuses last longer; heals heal more; instant skills with nothing lasting daze longer
        if (dur != 1)
        {
            for (int i = 0; i < c.Status.Count; i++) { var s = c.Status[i]; c.Status[i] = (s.id, s.chance, s.durMul * Mathf.Max(.3f, dur), s.pow); }
            if (kind == "heal") c.Heal *= 1 + (dur - 1) * .5f;
            else if (k.Dur <= 0 && c.Status.Count == 0 && dur > 1) c.Stun += .5f * (dur - 1);
        }
        // healing power on a skill that does not heal: it heals you a little when used
        if (k.Heal <= 0 && heal > 1) c.SelfHeal += (heal - 1) * 5f;
        // heals: damage modifiers make the heal stronger; on-hit modifiers add a burst of light around you that carries them
        if (kind == "heal") c.Heal *= Mathf.Max(.1f, supMore);
        if (support) c.Burst = off || (kind == "buff" && offCrit);
        // more "projectiles" on buffs: each one adds a quarter to the duration (the other kinds use Count directly, see PlayerSkills.Execute)
        if (kind == "buff" && c.Count > k.Count) c.Dur *= 1 + .25f * (c.Count - k.Count);

        // attack speed is at least 0.25 and castSpd at least -50% (data/stats.json): never a division by zero or a negative cast time
        c.Cd = Mathf.Max(0, k.Cd * cdMul); c.Cast = Mathf.Max(0, k.Cast * castMul / Mathf.Max(.25f, k.Scale == "weapon" ? d.AtkSpeed() : 1f + K("castSpd") / 100f));
        return c;
    }

    /// <summary>What a modifier does on this particular skill when its usual effect does not apply there ("" when it works as described).</summary>
    public static string OnSkill(SupportDef s, SkillDef k)
    {
        Load(); var l = new List<string>(); float N(string key) => s.Num.GetValueOrDefault(key); string kind = k.Kind; bool proj = kind == "projectile";
        int n = (int)N("projCount");
        if (n > 0 && !proj && kind != "spin")
            l.Add(kind switch
            {
                "nova" => $"{n} more novas burst around you", "chain" => $"{n} more bolts, each from a new foe", "heal" => $"{n} follow-up heal pulses",
                "zone" => $"{n} more zones around the first", "strike" => $"{n} more strikes around the first", "melee" => $"the swing sends out {n} blade waves",
                "leap" => $"{n} aftershocks around where you land", "dash" => k.Behind ? $"{n} shadow strikes on the target" : $"{n} afterimages sweep the path again",
                _ => $"lasts {25 * n}% longer",
            });
        if (N("projSpeedP") > 0 && !proj) l.Add(kind == "strike" ? "faster to use and lands sooner" : kind is "leap" or "dash" ? "faster to use and to travel" : "faster to use");
        if (N("pierce") > 0 && !proj) l.Add("hits sunder armor");
        if (N("homing") > 0 && k.Homing) l.Add("it already seeks: +10% crit chance instead");
        else if (N("homing") > 0 && !proj) l.Add(kind == "zone" && !k.Self ? "the zone drifts after foes" : kind == "chain" ? "arcs leap 50% farther" : "+10% crit chance");
        if (N("aoeP") != 0 && k.Radius <= 0)
        {
            string? a = kind switch { "projectile" => N("aoeP") > 0 ? "projectiles explode" : null, "melee" => "reaches farther and wider", "dash" => "dashes farther", "chain" => "arcs leap farther", "heal" => "heals more", "buff" => "lasts longer", _ => null };
            if (a != null) l.Add(N("aoeP") < 0 ? a.Replace("farther", "less far").Replace("more", "less").Replace("longer", "shorter") : a);
        }
        if (N("knockP") > 0 && k.Knock <= 0) l.Add("shoves foes back");
        if (N("tickP") != 0 && kind != "zone") l.Add(kind == "spin" ? "spins faster" : "shorter cooldown");
        if (N("durP") > 0 && k.Dur <= 0) l.Add(kind == "heal" ? "heals more" : "statuses last longer" + (k.Status.Count == 0 && s.Status.Count == 0 ? "; hits daze foes longer" : ""));
        if (N("healP") > 0 && k.Heal <= 0) l.Add("heals you a little on use");
        if (N("chain") > 0 && !proj && kind is not ("chain" or "melee")) l.Add($"arcs leap to {(int)N("chain")} foes nearby");
        if (N("echo") > 0 && kind is "leap" or "dash") l.Add(kind == "leap" ? "slams again" : "strikes again");
        if (s.Auto != "" && kind is "leap" or "dash") l.Add("when it triggers, you slam where you stand");
        if (kind == "heal" && N("dmgP") != 0) l.Add(N("dmgP") > 0 ? "heals more" : "heals less");
        bool offensive = s.Status.Count > 0 || s.Convert != "" || N("stun") > 0 || N("up") > 0 || N("knockP") > 0 || N("execute") > 0 || N("pierce") > 0 || N("leech") > 0 || (kind == "buff" && (N("critC") > 0 || N("homing") > 0));
        if (kind is "heal" or "buff" && offensive) l.Add("a burst around you carries the on-hit effects");
        if (kind == "heal" && N("critC") > 0) l.Add("heals can crit for 50% more");
        return string.Join("; ", l.Distinct());
    }

    /// <summary>Everything a resolved skill does, as text: two different texts mean the skill behaves differently (bot check: every modifier changes every skill).</summary>
    public static string Fingerprint(SkillCalc c) =>
        string.Join("|", c.Type, c.Dmg.ToString("0.###"), c.Mp.ToString("0.###"), c.St.ToString("0.###"), c.Cd.ToString("0.###"), c.Cast.ToString("0.###"), c.Radius.ToString("0.###"), c.Speed.ToString("0.###"),
            c.Knock.ToString("0.###"), c.Stun.ToString("0.###"), c.Up.ToString("0.###"), c.Leech, c.Execute, c.Heal.ToString("0.####"), c.Dur.ToString("0.###"), c.Tick.ToString("0.###"), c.Auto, c.AutoCd, c.Count, c.Pierce, c.Chain, c.Echo, c.Homing,
            c.CritC, c.SelfHeal.ToString("0.###"), c.ManaBack, c.Range.ToString("0.###"), c.Arc.ToString("0.###"), c.Delay.ToString("0.###"), c.Jump.ToString("0.###"), c.SpinStep.ToString("0.###"), c.MoveMul.ToString("0.###"), c.Burst, c.Burst ? c.BurstR.ToString("0.#") : "",
            string.Join(",", c.Status.Select(s => $"{s.id}:{s.chance:0.##}:{s.durMul:0.##}:{s.pow:0.##}")));
}
