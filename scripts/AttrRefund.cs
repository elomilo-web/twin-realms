using System;
using System.Collections.Generic;
using System.Text.Json;

namespace TwinRealms;

/// <summary>
/// 2026-12-06 (the owner's play tests): 3 free attribute points a level (data/progression.json levelUp.attr), class growth (every
/// data/stats.json classGrowth.every levels the class's main attribute rises by itself), and the attributes Willpower, Perception,
/// Charisma and Faith. Older heroes are refunded once on load: every attribute goes back to 5 + race + class + class growth for
/// their level, and AttrPts = (level - 1) x points per level, to spend again.
/// </summary>
public static class AttrRefund
{
    public const int Version = 2;   // 1: 3 points a level; 2: new attributes and class growth
    public static readonly string[] Ids = { "str", "dex", "vit", "mag", "wis", "agi", "lck", "end", "wil", "per", "cha", "fth" };
    /// <summary>Heroes refunded this session.</summary>
    public static readonly HashSet<string> Done = new();

    static int _every = 2; static Dictionary<string, Dictionary<string, int>>? _grow;
    static void Load()
    {
        if (_grow != null) return; _grow = new();
        using var doc = JsonUtil.Load("res://data/stats.json");
        if (!doc.RootElement.TryGetProperty("classGrowth", out var g) || g.ValueKind != JsonValueKind.Object) return;
        _every = Math.Max(1, (int)JsonUtil.F(g, "every", 2));
        if (g.TryGetProperty("classes", out var cs) && cs.ValueKind == JsonValueKind.Object)
            foreach (var c in cs.EnumerateObject())
            {
                if (c.Value.ValueKind != JsonValueKind.Object) continue; var m = new Dictionary<string, int>();
                foreach (var x in c.Value.EnumerateObject()) if (x.Value.ValueKind == JsonValueKind.Number) m[x.Name] = x.Value.GetInt32();
                _grow[c.Name] = m;
            }
    }
    /// <summary>What a class's growth step adds: data/stats.json classGrowth.classes, else +1 to its highest starting attribute.</summary>
    public static Dictionary<string, int> Growth(string cls)
    {
        Load(); if (_grow!.TryGetValue(cls, out var m)) return m;
        var c = Classes.Get(cls); string best = "str"; int bv = int.MinValue;
        foreach (var kv in c.Attr) if (kv.Value > bv) { bv = kv.Value; best = kv.Key; }
        m = new Dictionary<string, int> { [best] = 1 }; _grow[cls] = m; return m;
    }
    public static int Every { get { Load(); return _every; } }
    /// <summary>Growth steps a hero of this level has had (one at every 'every'-th level gained).</summary>
    public static int Steps(int level) => Math.Max(0, level - 1) / Every;
    /// <summary>Stats.GainXp, after Level++: the class's growth step when this level is one.</summary>
    public static void Grow(PlayerStats d) { if (d.Level > 1 && (d.Level - 1) % Every == 0) foreach (var kv in Growth(d.Class)) d.AddAttr(kv.Key, kv.Value); }

    /// <summary>What this hero's attribute is before any spent point: 5 + race + class + class growth so far.</summary>
    public static int Base(PlayerStats d, string id) => 5 + Classes.Get(d.Class).Attr.GetValueOrDefault(id) + Races.Get(d.Race).Attr.GetValueOrDefault(id) + Growth(d.Class).GetValueOrDefault(id) * Steps(d.Level);

    public static void Migrate(PlayerStats d)
    {
        if (d.AttrVer >= Version) return;
        d.AttrVer = Version;
        try
        {
            foreach (var id in Ids) d.AddAttr(id, Base(d, id) - d.AttrOf(id));
            Progression.Load(); d.AttrPts = Math.Max(0, d.Level - 1) * Progression.AttrPerLevel;
            Done.Add(d.Name);
        }
        catch (Exception e) { Godot.GD.PushWarning("attribute refund: " + e.Message); }
    }
}
