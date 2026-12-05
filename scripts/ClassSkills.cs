using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Class skills (data/skill_paths.json): every hotbar skill belongs to a class and a path of the skill tree (a tree arm). A skill
/// opens for learning once the hero holds enough skill tree points in its path (tiers, e.g. 0 / 5 / 10 / 20). Tier 0 is open to the
/// class itself, and to other heroes after crossOpen points in the path. General skills (and anything not listed: crafted spells,
/// forms) only keep their level requirement. Skills a hero already knows are never taken away.
/// </summary>
public static class ClassSkills
{
    public sealed class Place { public string Skill = "", Class = "", Path = ""; public int Tier; }
    public sealed class Group { public string Class = "", Path = ""; public List<List<string>> Tiers = new(); }

    static bool _loaded;
    static readonly Dictionary<string, Place> _of = new();
    public static readonly List<Group> Groups = new();
    public static int[] Tiers = { 0, 5, 10, 20 };
    public static int CrossOpen = 1;
    public static string GeneralName = "General";
    public static readonly List<string> General = new();

    public static void Load()
    {
        if (_loaded) return; _loaded = true;
        if (!FileAccess.FileExists("res://data/skill_paths.json")) return;
        using var doc = JsonUtil.Load("res://data/skill_paths.json"); var r = doc.RootElement;
        if (r.TryGetProperty("tiers", out var t) && t.ValueKind == JsonValueKind.Array) Tiers = t.EnumerateArray().Select(x => x.GetInt32()).ToArray();
        if (Tiers.Length == 0) Tiers = new[] { 0 };
        CrossOpen = (int)JsonUtil.F(r, "crossOpen", 1); GeneralName = JsonUtil.S(r, "generalName", "General");
        if (r.TryGetProperty("general", out var g)) foreach (var x in g.EnumerateArray()) General.Add(x.GetString() ?? "");
        if (r.TryGetProperty("classes", out var cs)) foreach (var c in cs.EnumerateObject())
        {
            if (c.Name.StartsWith("_")) continue;
            var grp = new Group { Class = c.Name, Path = JsonUtil.S(c.Value, "path", c.Name) };
            if (c.Value.TryGetProperty("skills", out var sk) && sk.ValueKind == JsonValueKind.Array)
            {
                int tier = 0;
                foreach (var row in sk.EnumerateArray())
                {
                    var l = new List<string>();
                    if (row.ValueKind == JsonValueKind.Array) foreach (var x in row.EnumerateArray()) { string id = x.GetString() ?? ""; if (id == "") continue; l.Add(id); _of[id] = new Place { Skill = id, Class = grp.Class, Path = grp.Path, Tier = Math.Min(tier, Tiers.Length - 1) }; }
                    grp.Tiers.Add(l); tier++;
                }
            }
            Groups.Add(grp);
        }
        // the hero's own class first is done by the menu; here the groups follow data/classes.json order
        var order = Classes.Order.ToList(); Groups.Sort((a, b) => Idx(order, a.Class).CompareTo(Idx(order, b.Class)));
    }
    static int Idx(List<string> l, string s) { int i = l.IndexOf(s); return i < 0 ? 999 : i; }

    /// <summary>Where a skill belongs; null = a general skill.</summary>
    public static Place? Of(string skill) { Load(); return _of.GetValueOrDefault(skill); }
    public static int TierPoints(int tier) { Load(); return Tiers[Math.Clamp(tier, 0, Tiers.Length - 1)]; }

    /// <summary>Skill tree points a hero holds in a path: its base-tree nodes plus the nodes of its advanced path (the free class start is not in the list).</summary>
    public static int PathPoints(PlayerStats d, string path)
    {
        TreeDb.Load(); int n = 0;
        foreach (var id in d.Tree)
        {
            if (TreeDb.Get(id) is not { } t) continue;
            if (t.Layer == 0 ? t.Arm == path : TreeDb.Paths.TryGetValue(t.Arm, out var ap) && ap.Base == path) n++;
        }
        return n;
    }
    /// <summary>The path's display name: the name of its start (or first) node in the tree ("Ranger" for rogue).</summary>
    public static string PathName(string path)
    {
        TreeDb.Load();
        foreach (var t in TreeDb.Nodes) if (t.Layer == 0 && t.Arm == path && t.Type is "start" or "branch") return t.Name;
        return path.Length > 0 ? char.ToUpperInvariant(path[0]) + path[1..] : path;
    }
    public static Color PathColor(string path)
    {
        TreeDb.Load(); foreach (var t in TreeDb.Nodes) if (t.Layer == 0 && t.Arm == path && t.Type is "start" or "branch") return t.Col;
        return UiTheme.Accent;
    }
    /// <summary>Points the hero needs in the skill's path to learn it (0 when it is open already or a general skill).</summary>
    public static int Need(PlayerStats d, string skill)
    {
        var p = Of(skill); if (p == null) return 0;
        int have = PathPoints(d, p.Path), want = TierPoints(p.Tier);
        if (p.Tier == 0 && d.Class != p.Class && Classes.Get(d.Class).Start != p.Class) want = Math.Max(want, CrossOpen);
        return Math.Max(0, want - have);
    }
    /// <summary>Why a skill cannot be learned yet because of its path, or null.</summary>
    public static string? LockWhy(PlayerStats d, string skill)
    {
        int n = Need(d, skill); if (n <= 0) return null; var p = Of(skill)!;
        return $"Spend {n} more point{(n > 1 ? "s" : "")} in {PathName(p.Path)}";
    }
}
