using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// The rules of spell channelling, read from data/channel.json (defaults here when a key is missing). Hold a spell's key past the tap
/// time and the hero channels it: much slower than the old 1 s charge, but exponentially stronger (Mul), and some spells change at the
/// tiers (Variant). The gameplay is PlayerChannel.cs, the terrain blasts ChannelBlast.cs, the network NetChannel.cs; docs/CHANNEL.md.
/// </summary>
public static class SpellChannel
{
    static bool _loaded; static JsonDocument? _doc;
    static JsonElement _rules, _power, _lev, _perKind, _perSkill, _variants, _strike, _ring, _bless, _blast;
    static readonly HashSet<string> _kinds = new();
    static float[] _tiers = { .35f, .7f, 1f };
    static string[] _tierNames = { "", "Channel I", "Channel II", "Full channel" };

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        try { _doc = JsonUtil.Load("res://data/channel.json"); } catch (System.Exception e) { GD.PushWarning("[CHANNEL] data/channel.json unreadable, using defaults: " + e.Message); _doc = null; }
        var r = _doc?.RootElement ?? default;
        JsonElement Sec(string k) => r.ValueKind == JsonValueKind.Object && r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;
        _rules = Sec("rules"); _power = Sec("power"); _lev = Sec("levitate"); _perKind = Sec("perKind"); _perSkill = Sec("perSkill"); _variants = Sec("variants");
        _strike = Sec("strikeEach"); _ring = Sec("secondRing"); _bless = Sec("bless"); _blast = Sec("blast");
        _kinds.Clear();
        if (_rules.ValueKind == JsonValueKind.Object && _rules.TryGetProperty("kinds", out var ks) && ks.ValueKind == JsonValueKind.Array) foreach (var k in ks.EnumerateArray()) _kinds.Add(k.GetString() ?? "");
        else foreach (var k in new[] { "projectile", "chain", "nova", "zone", "strike", "beam", "heal", "vortex", "ward", "buff", "enchant", "mark" }) _kinds.Add(k);
        if (_rules.ValueKind == JsonValueKind.Object && _rules.TryGetProperty("tiers", out var ts) && ts.ValueKind == JsonValueKind.Array && ts.GetArrayLength() >= 3) { _tiers = new float[3]; for (int i = 0; i < 3; i++) _tiers[i] = Mathf.Clamp(ts[i].GetSingle(), .01f, 1f); _tiers[2] = 1f; }
        if (_rules.ValueKind == JsonValueKind.Object && _rules.TryGetProperty("tierNames", out var tn) && tn.ValueKind == JsonValueKind.Array && tn.GetArrayLength() >= 4) { _tierNames = new string[4]; for (int i = 0; i < 4; i++) _tierNames[i] = tn[i].GetString() ?? ""; }
    }
    static float N(JsonElement e, string k, float d) => e.ValueKind == JsonValueKind.Object ? JsonUtil.F(e, k, d) : d;
    static bool? Flag(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) ? v.ValueKind == JsonValueKind.True ? true : v.ValueKind == JsonValueKind.False ? false : v.ValueKind == JsonValueKind.Number ? v.GetSingle() > .5f : null : null;
    static JsonElement Sub(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;

    // ---------------------------------------------------------------- rules
    /// <summary>A hold shorter than this is a plain tap-cast (seconds).</summary>
    public static float TapTime { get { Load(); return Mathf.Max(.05f, N(_rules, "tapTime", .15f)); } }
    /// <summary>Seconds a full channel may be held before it goes off by itself.</summary>
    public static float HoldAtFull { get { Load(); return N(_rules, "holdAtFull", 1.5f); } }
    /// <summary>Mana drained per second while channelling, as a share of the spell's mana cost.</summary>
    public static float Drain { get { Load(); return Mathf.Max(0, N(_rules, "drainPerSec", .5f)); } }
    /// <summary>Progress messages a second to the other players.</summary>
    public static float NetRate { get { Load(); return Mathf.Clamp(N(_rules, "netRate", 8f), 1f, 30f); } }
    /// <summary>Can this skill be channelled? Spell kinds only (never the weapon kinds), tagged "spell" or crafted, not a bow shot.</summary>
    public static bool Can(SkillDef? k)
    {
        if (k == null) return false; Load();
        if (Flag(Sub(_perSkill, k.Id), "channel") == false) return false;
        if (!_kinds.Contains(k.Kind) || k.Arrow || k.Scale == "weapon") return false;
        bool needTag = Flag(_rules, "requireSpellTag") ?? true;
        return !needTag || k.Crafted || k.Tags.Contains("spell");
    }
    /// <summary>Seconds to a full channel: per skill, else per kind, else rules.fullTime (4 s).</summary>
    public static float FullTime(SkillDef k) { Load(); return Mathf.Max(.5f, N(Sub(_perSkill, k.Id), "fullTime", N(Sub(_perKind, k.Kind), "fullTime", N(_rules, "fullTime", 4f)))); }
    /// <summary>May the hero glide while channelling this skill (default: heals, buffs, wards and auras)?</summary>
    public static bool MoveWhile(SkillDef k) { Load(); return Flag(Sub(_perSkill, k.Id), "moveWhileChannel") ?? Flag(Sub(_perKind, k.Kind), "moveWhileChannel") ?? k.Kind is "heal" or "buff" or "ward" or "enchant"; }
    /// <summary>The tier reached at a channel fraction: 0 (none yet), 1, 2, 3 (full).</summary>
    public static int TierOf(float f) { Load(); return f >= _tiers[2] - .0001f ? 3 : f >= _tiers[1] ? 2 : f >= _tiers[0] ? 1 : 0; }
    /// <summary>The channel fraction where a tier (1..3) is reached (the HUD draws its tick there).</summary>
    public static float TierAt(int tier) { Load(); return _tiers[Mathf.Clamp(tier, 1, 3) - 1]; }
    /// <summary>The words shown when a tier is reached.</summary>
    public static string TierName(int tier) { Load(); return _tierNames[Mathf.Clamp(tier, 0, 3)]; }

    // ---------------------------------------------------------------- the power curve
    /// <summary>The exponential curve: 1 at f = 0, max at f = 1, back-loaded by power.k (the last second is worth the most).</summary>
    public static float Mul(float f, float max)
    {
        Load(); float k = Mathf.Max(.01f, N(_power, "k", 3f)); f = Mathf.Clamp(f, 0, 1);
        return 1f + (max - 1f) * (Mathf.Exp(k * f) - 1f) / (Mathf.Exp(k) - 1f);
    }
    /// <summary>The full-channel multipliers (power section).</summary>
    public static float MaxDmg { get { Load(); return N(_power, "maxDmg", 4f); } }
    public static float MaxRadius { get { Load(); return N(_power, "maxRadius", 1.8f); } }
    public static float MaxHeal { get { Load(); return N(_power, "maxHeal", 3f); } }
    public static float MaxSpeed { get { Load(); return N(_power, "maxSpeed", 1.25f); } }
    public static float MaxDur { get { Load(); return N(_power, "maxDur", 1.5f); } }

    // ---------------------------------------------------------------- levitation
    public static float LevitateAfter { get { Load(); return N(_lev, "after", .35f); } }
    public static float RiseTime { get { Load(); return Mathf.Max(.05f, N(_lev, "riseTime", .9f)); } }
    public static float Height { get { Load(); return N(_lev, "height", .7f); } }
    public static float Bob { get { Load(); return N(_lev, "bob", .06f); } }
    public static float LandTime { get { Load(); return Mathf.Max(.05f, N(_lev, "landTime", .35f)); } }
    public static float MoveMul { get { Load(); return N(_lev, "moveMul", .35f); } }

    // ---------------------------------------------------------------- tier variants
    /// <summary>What the tiers reached change in a spell (every tier up to the one reached, summed or multiplied).</summary>
    public sealed class Changes
    {
        public float Dmg = 1, Radius = 1, Speed = 1, Dur = 1, Heal = 1, Delay = 1, MinRadius, Scale = 1, SecondRing; public int Count, Pierce, Chain; public bool StrikeEach, Bless; public string Note = "";
        public readonly List<(string id, float chance, float durMul, float pow)> Status = new();
        /// <summary>Applies the numbers to a skill about to go off (flags like StrikeEach are read by the caller).</summary>
        public void Apply(SkillCalc c)
        {
            c.Dmg *= Dmg; c.Speed *= Speed; c.Dur *= Dur; c.Heal *= Heal; c.Delay *= Delay; c.Count += Count; c.Pierce += Pierce; c.Chain += Chain;
            c.Radius = Mathf.Max(c.Radius * Radius, MinRadius);
            foreach (var s in Status) { c.Status.RemoveAll(x => x.id == s.id); c.Status.Add(s); }
        }
    }
    /// <summary>The variant changes for this skill at this tier: data/channel.json "variants" by skill id (or its crafted base), then "kind.type", then kind.</summary>
    public static Changes Variant(SkillDef k, string type, int tier)
    {
        Load(); var ch = new Changes(); if (tier <= 0 || _variants.ValueKind != JsonValueKind.Object) return ch;
        var v = Sub(_variants, k.Id);
        if (v.ValueKind != JsonValueKind.Object && k.Crafted) v = Sub(_variants, Spellcraft.Base(k.Id));
        if (v.ValueKind != JsonValueKind.Object) v = Sub(_variants, k.Kind + "." + type);
        if (v.ValueKind != JsonValueKind.Object) v = Sub(_variants, k.Kind);
        if (v.ValueKind != JsonValueKind.Object) return ch;
        for (int t = 1; t <= Mathf.Min(3, tier); t++)
        {
            var o = Sub(v, t.ToString()); if (o.ValueKind != JsonValueKind.Object) continue;
            ch.Dmg *= N(o, "dmg", 1); ch.Radius *= N(o, "radius", 1); ch.Speed *= N(o, "speed", 1); ch.Dur *= N(o, "dur", 1); ch.Heal *= N(o, "heal", 1); ch.Delay *= N(o, "delay", 1);
            ch.MinRadius = Mathf.Max(ch.MinRadius, N(o, "minRadius", 0)); ch.Scale = Mathf.Max(ch.Scale, N(o, "scale", 1)); ch.SecondRing = Mathf.Max(ch.SecondRing, N(o, "secondRing", 0));
            ch.Count += (int)N(o, "count", 0); ch.Pierce += (int)N(o, "pierce", 0); ch.Chain += (int)N(o, "chain", 0);
            ch.StrikeEach |= Flag(o, "strikeEach") ?? false; ch.Bless |= Flag(o, "bless") ?? false;
            var note = JsonUtil.S(o, "note"); if (note != "") ch.Note = note;
            if (o.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.Object)
                foreach (var s in st.EnumerateObject())
                {
                    if (s.Value.ValueKind != JsonValueKind.Array || s.Value.GetArrayLength() < 1) continue; var a = s.Value; float At(int i, float d) => a.GetArrayLength() > i && a[i].ValueKind == JsonValueKind.Number ? a[i].GetSingle() : d;
                    ch.Status.RemoveAll(x => x.id == s.Name); ch.Status.Add((s.Name, At(0, 1), At(1, 1), At(2, 0)));
                }
        }
        return ch;
    }

    // ---------------------------------------------------------------- strike each / second ring / bless
    public static float StrikeShare { get { Load(); return N(_strike, "dmgShare", .6f); } }
    public static float StrikeRadius { get { Load(); return N(_strike, "radius", 2.5f); } }
    public static float StrikeDelay { get { Load(); return N(_strike, "delay", .35f); } }
    public static float StrikeGap { get { Load(); return N(_strike, "gap", .1f); } }
    public static float RingDelay { get { Load(); return N(_ring, "delay", .45f); } }
    public static float RingShare { get { Load(); return N(_ring, "dmgShare", .8f); } }
    public static string BlessName { get { Load(); return _bless.ValueKind == JsonValueKind.Object ? JsonUtil.S(_bless, "name", "Blessed") : "Blessed"; } }
    public static float BlessDur { get { Load(); return N(_bless, "dur", 30f); } }
    public static float BlessRadius { get { Load(); return N(_bless, "radius", 12f); } }
    /// <summary>The blessing's stat mods (a fresh copy each call: it goes into Player.Buffs).</summary>
    public static Dictionary<string, float> BlessMods()
    {
        Load(); var d = new Dictionary<string, float>(); var m = Sub(_bless, "mods");
        if (m.ValueKind == JsonValueKind.Object) { foreach (var p in m.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Number) d[p.Name] = p.Value.GetSingle(); }
        else { d["allP"] = 20; d["move"] = 15; d["regenHp"] = 4; }
        return d;
    }

    // ---------------------------------------------------------------- terrain blasts
    /// <summary>Metres of terrain a full channel of this kind destroys (0 = none), from its own radius: blast.radius[kind] + radiusShare x radius, clamped to min..max.</summary>
    public static float BlastFor(string kind, float spellRadius)
    {
        Load(); float b = N(Sub(_blast, "radius"), kind, _blast.ValueKind == JsonValueKind.Object ? 0f : kind switch { "projectile" => 2.2f, "strike" => 2.6f, "nova" => 3.2f, "beam" => 1.6f, "chain" => 1.4f, _ => 0f });
        if (b <= 0) return 0;
        return Mathf.Clamp(b + N(_blast, "radiusShare", .35f) * Mathf.Max(0, spellRadius), N(_blast, "min", 1f), N(_blast, "max", 6f));
    }
    public static bool SpareBuilt { get { Load(); return Flag(_blast, "spareBuilt") ?? true; } }
    public static float DropShare { get { Load(); return Mathf.Clamp(N(_blast, "dropShare", 0f), 0, 1); } }
    public static bool FellTrees { get { Load(); return Flag(_blast, "trees") ?? true; } }
    public static int CellsPerFrame { get { Load(); return Mathf.Clamp((int)N(_blast, "cellsPerFrame", 600), 50, 20000); } }
    public static float Guard { get { Load(); return N(_blast, "guard", .9f); } }
    /// <summary>Layers of blocks a blast may take below the surface it hits (the owner: "only break up 2 two layers deep").</summary>
    public static int BlastDepth { get { Load(); return Mathf.Clamp((int)N(_blast, "depth", 2), 1, 16); } }
    public static float BeamEvery { get { Load(); return Mathf.Max(.2f, N(_blast, "beamEvery", .6f)); } }
}
