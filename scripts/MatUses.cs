using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// What every material is good for, read from the data once (the first tooltip that asks): every "cost" / "need" object and every
/// shaped recipe "key" in data/*.json names materials, and the file (and the part of it) says what kind of use it is: Cooking
/// (cooking.json), Alchemy (stations.json potions), Crafting (blocks*.json), Furniture (placeables.json), Smithing (loot.json crafting,
/// durability.json), Jewelcraft (gems.json), Farming (farm.json, fertilizers), plus Smelting and Fuel (the forge), Eating (raw foods in
/// hunger.json) and Ranching (livestock food), and the merchants' goods that are materials (seeds: Farming, lockpicks: Lockpicking,
/// the tavern's dishes: Eating). ItemSlot shows it as "Used in: ..." under a material's tooltip.
/// </summary>
public static class MatUses
{
    static Dictionary<string, SortedSet<string>>? _uses;
    static Dictionary<string, string>? _byName;

    /// <summary>The kinds of use of a material id ("blk_planks", "wheat", "fish_pike"); empty when nothing uses it.</summary>
    public static IReadOnlyCollection<string> Of(string mat)
    {
        Build(); var set = new SortedSet<string>(StringComparer.Ordinal);
        if (_uses!.TryGetValue(mat, out var s)) set.UnionWith(s);
        if (mat.StartsWith("fish_") && _uses.TryGetValue("fish_*", out var f)) set.UnionWith(f);
        return set;
    }
    /// <summary>"Used in: Cooking, Alchemy" or "" for a material id.</summary>
    public static string Line(string mat) { var u = Of(mat); return u.Count == 0 ? "" : "Used in: " + string.Join(", ", u); }
    /// <summary>ItemSlot: a material cell's tooltip (its icon id is the material's name) with the uses added; other cells unchanged.</summary>
    public static string Tip(string text, string iconId, bool isItem)
    {
        if (isItem || iconId == "" || text == "" || text.Contains("Used in:")) return text;
        try
        {
            Build(); if (!_byName!.TryGetValue(iconId, out var id)) return text;
            string l = Line(id); return l == "" ? text : text + "\n" + l;
        }
        catch (Exception e) { GD.PushWarning("[MATUSES] " + e.Message); return text; }
    }

    static void Add(string mat, string what)
    {
        if (mat == "" || what == "" || mat == "gold") return;
        mat = mat == "fish_*" ? mat : Blocks.DropItem(mat);
        if (!_uses!.TryGetValue(mat, out var s)) _uses[mat] = s = new SortedSet<string>(StringComparer.Ordinal);
        s.Add(what);
    }
    static string Kind(string file, string path)
    {
        string f = file.ToLowerInvariant();
        if (f == "cooking.json") return "Cooking";
        if (f == "stations.json") return path.Contains("potions") ? "Alchemy" : "Crafting";
        if (f == "gems.json") return "Jewelcraft";
        if (f.StartsWith("blocks")) return "Crafting";
        if (f == "placeables.json") return "Furniture";
        if (f == "loot.json") return path.Contains("potions") ? "Alchemy" : "Smithing";
        if (f == "durability.json" || f.StartsWith("smith")) return "Smithing";
        if (f == "farm.json") return "Farming";
        if (f == "fishing.json") return "Fishing";
        string b = f.Replace(".json", ""); return b.Length == 0 ? "" : char.ToUpperInvariant(b[0]) + b[1..];
    }
    static void Walk(JsonElement e, string file, string path, int depth)
    {
        if (depth > 12) return;
        if (e.ValueKind == JsonValueKind.Array) { foreach (var x in e.EnumerateArray()) Walk(x, file, path, depth + 1); return; }
        if (e.ValueKind != JsonValueKind.Object) return;
        foreach (var p in e.EnumerateObject())
        {
            if (p.Name.StartsWith("_")) continue;
            if (p.Name is "cost" or "costs" or "need" or "needs" or "ingredients" or "in" or "craftCost" && p.Value.ValueKind == JsonValueKind.Object)
                foreach (var k in p.Value.EnumerateObject()) { if (k.Value.ValueKind == JsonValueKind.Number) Add(k.Name, Kind(file, path)); }
            else if (p.Name == "key" && p.Value.ValueKind == JsonValueKind.Object)
                foreach (var k in p.Value.EnumerateObject()) { if (k.Value.ValueKind == JsonValueKind.String) Add(k.Value.GetString() ?? "", Kind(file, path)); }
            else Walk(p.Value, file, path + "." + p.Name, depth + 1);
        }
    }
    static void Build()
    {
        if (_uses != null) return;
        _uses = new(); _byName = new();
        GatherDb.Load(); Blocks.Load();
        foreach (var (id, m) in GatherDb.Mats) _byName.TryAdd(m.Name, id);
        string[] files;
        try { files = DirAccess.GetFilesAt("res://data"); } catch { files = Array.Empty<string>(); }
        foreach (var raw in files)
        {
            string f = raw.EndsWith(".remap") ? raw[..^6] : raw; if (!f.EndsWith(".json")) continue;
            try { using var doc = JsonUtil.Load("res://data/" + f); Walk(doc.RootElement, f, "", 0); }
            catch (Exception e) { GD.PushWarning($"[MATUSES] {f}: {e.Message}"); }
        }
        // the parts that are not "cost" objects
        try
        {
            using (var st = JsonUtil.Load("res://data/stations.json"))
                if (st.RootElement.TryGetProperty("forge", out var fo))
                {
                    if (fo.TryGetProperty("smelt", out var sm)) foreach (var p in sm.EnumerateObject()) if (!p.Name.StartsWith("_")) Add(p.Name, "Smelting");
                    if (fo.TryGetProperty("fuel", out var fu)) foreach (var p in fu.EnumerateObject()) if (!p.Name.StartsWith("_")) Add(p.Name, "Fuel");
                }
            using (var h = JsonUtil.Load("res://data/hunger.json"))
                if (h.RootElement.TryGetProperty("raw", out var r)) foreach (var p in r.EnumerateObject()) Add(p.Name, "Eating");
            if (Farm.Node("fertilizers") is { ValueKind: JsonValueKind.Object } fz) foreach (var p in fz.EnumerateObject()) Add(p.Name, "Farming");
            if (Farm.Node("ranch.animals") is { ValueKind: JsonValueKind.Object } an) foreach (var p in an.EnumerateObject()) Add(JsonUtil.S(p.Value, "food"), "Ranching");
            Add(Buckets.Wood, "Water and milk"); Add(Buckets.Iron, "Water, lava and milk");
            foreach (var w in new[] { Buckets.WoodWater, Buckets.Water }) Add(w, "Pouring water");
            Add(Buckets.Lava, "Pouring lava");
            foreach (var food in GatherDb.Mats.Keys.Where(k => k.StartsWith("food_"))) Add(food, "Eating");
            Stations.Load(); foreach (var pot in Stations.Potions.Keys) Add(pot, "Drinking");
            foreach (var pl in GatherDb.Mats.Keys.Where(k => k.StartsWith("pl_"))) Add(pl, "Decorating");
        }
        catch (Exception e) { GD.PushWarning("[MATUSES] extras: " + e.Message); }
        // goods the merchants sell that are pack materials (their price lists are not "cost" objects): what each is for
        try
        {
            if (Farm.Node("shop") is { ValueKind: JsonValueKind.Object } seeds) foreach (var p in seeds.EnumerateObject()) if (Blocks.Exists(p.Name)) Add(p.Name, "Farming");   // seeds (UiStations.FarmShopRows)
            Add(Lockpick.Item, "Lockpicking");   // UiLife.LifeShopRows
            Tavern.Load(); Cooking.Load();       // the tavern's menu (Tavern.cs OpenTavernMenu): dishes eaten from the pack
            if (Tavern.Cfg.TryGetProperty("menu", out var menu) && menu.ValueKind == JsonValueKind.Array)
                foreach (var e in menu.EnumerateArray()) if (Cooking.All.TryGetValue(JsonUtil.S(e, "food"), out var r)) Add(r.Food, "Eating");
            // furniture (ItemPlace.PlaceShopRows) is "pl_" = Decorating above; tools, instruments, cubes and gear are not materials
        }
        catch (Exception e) { GD.PushWarning("[MATUSES] shop goods: " + e.Message); }
    }
    /// <summary>Dev: every material id with no use at all (the audit of "a purpose for every material").</summary>
    public static List<string> Unused() { Build(); return GatherDb.Mats.Keys.Where(k => Of(k).Count == 0).OrderBy(k => k, StringComparer.Ordinal).ToList(); }
}
