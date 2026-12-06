using System;
using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// The life skills' hooks into play (2026-12-06, data/life.json "track"): each is called by one line in the file that owns the action, and
/// does the XP and the perk here. All of it is for this hero only (Game.D, the local player's own kills, finds and crafts).
///  - Hunted (Enemy.Die): hunting XP for wildlife and beasts, perks: one more skin or meat, trophies.
///  - Dug (Player.MinedBlock) and Found (Breakables.Reward): archaeology XP for soil, ruins, deep blocks and searched props; relic finds.
///  - Built (PlayerBlocks place) and Furnished (ItemPlace.Put): carpentry XP; perk: a placed block for free.
///  - Crafted (UiLife CraftedLife, every crafting-window recipe): alchemy, jewelcrafting, enchanting, smithing, armorsmithing, tailoring,
///    carpentry XP by station list; perks: a material back, one more made.
///  - Tamed (Cube.Bind) and TameMul (Cube.Throw): taming XP; perk: catch chance.
///  - Traded, BuyMul, SellMul (UiShop): trading XP; perks: prices.  - BoatMul (Boat.Steer): sailing perk (XP: Player.LifeTick).
///  - Played, Applause (Instruments): music XP; perk: tips.  - Explored (Hud POI discovery, Breakables vista): exploration XP and gold.
///  - Enchanted (Rune Table inscribe), Socketed (pack gems): enchanting and jewelcrafting XP; perk: the rune kept.
///  - Smithed, SmithQuality, SmithLevel: the API for the Smithing Bench (weapon designer and minigame).
/// No allocations on per-frame paths (Moved is the only per-frame one, in LifeSkills.cs).
/// </summary>
public static partial class LifeSkills
{
    static readonly HashSet<string> _skins = new(), _ruins = new(), _tailorMats = new();
    static string[] _trophies = Array.Empty<string>();
    static string[][] _relics = Array.Empty<string[]>();
    static void LoadHooks()
    {
        foreach (var s in TList("hunting.skins")) _skins.Add(s);
        _trophies = TList("hunting.trophies");
        foreach (var s in TList("archaeology.ruins")) _ruins.Add(s);
        foreach (var s in TList("craftSkills.tailorMats")) _tailorMats.Add(s);
        var tr = _root.GetProperty("track");
        if (tr.TryGetProperty("archaeology", out var ar) && ar.TryGetProperty("relics", out var rl) && rl.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            var l = new List<string[]>();
            foreach (var tier in rl.EnumerateArray()) { var t = new List<string>(); if (tier.ValueKind == System.Text.Json.JsonValueKind.Array) foreach (var x in tier.EnumerateArray()) t.Add(x.GetString() ?? ""); l.Add(t.ToArray()); }
            _relics = l.ToArray();
        }
    }
    /// <summary>A percent roll against a stat-table key (the perks).</summary>
    static bool Roll(string key, float extra = 0) { float p = StatPipeline.Key(key) + extra; return p > 0 && GD.Randf() * 100f < p; }
    static readonly Color PerkCol = new(.7f, .9f, .7f);

    // ---------------------------------------------------------------- hunting
    /// <summary>Enemy.Die, for a kill by this hero's own hand: hunting XP for wildlife and beasts; one more skin or meat; a trophy.</summary>
    public static void Hunted(Enemy e)
    {
        Load(); if (e.Summoned || e.Arena || Net.Dedicated) return;
        bool beast = false; var drops = e.Def.Drops;
        if (drops != null) foreach (var k in drops.Keys) if (_skins.Contains(k)) { beast = true; break; }
        if (!e.Def.Flee && !beast) return;
        Award("hunting", (e.Def.Flee ? T("hunting.wild", 6) : T("hunting.beast", 3)) + T("hunting.perLevel", .25f) * e.Level);
        var at = e.GlobalPosition;
        if (drops != null) foreach (var k in drops.Keys)
            if (_skins.Contains(k) && Roll("huntExtraChance")) { GatherDb.Give(k, 1, at); Ui.Note($"Hunting: a clean cut, +1 {GatherDb.Mat(k).Name}", PerkCol); }
        if (_trophies.Length > 0 && Roll("huntTrophy"))
        {
            string t = _trophies[(int)(GD.Randi() % (uint)_trophies.Length)]; GatherDb.Give(t, 1, at);
            Ui.Note($"Hunting: a trophy, {GatherDb.Mat(t).Name}", UiTheme.Highlight); Sfx.Play("coin", .6f, 1.3f);
        }
    }

    // ---------------------------------------------------------------- archaeology
    /// <summary>Player.MinedBlock (a block dug that you did not place): archaeology XP for soft ground, old masonry and deep blocks; a relic now and then.</summary>
    public static void Dug(Vector3I b, BlockDef def)
    {
        Load(); bool soil = def.Tool == "shovel", ruin = _ruins.Contains(def.Key), deep = b.Y < -T("archaeology.deep", 10);
        if (!soil && !ruin && !deep) return;
        float xp = ruin ? T("archaeology.ruin", 2.5f) : soil ? T("archaeology.soil", .8f) : .4f; if (deep) xp *= T("archaeology.deepMul", 1.6f);
        Award("archaeology", xp);
        float chance = T("archaeology.base", .4f) + StatPipeline.Key("relicChance");
        if (ruin) chance *= T("archaeology.ruinMul", 3); if (deep) chance *= T("archaeology.deepMul", 1.6f);
        if (GD.Randf() * 100f < chance) Relic(Blocks.Centre(b));
    }
    /// <summary>Breakables.Reward: graves, urns, relics, altars and corpses searched or broken by this hero: archaeology XP and a relic roll.</summary>
    public static void Found(string key, string interact, Vector3 at)
    {
        if (interact is not ("dig" or "search" or "take") && key != "urn") return;
        Load(); Award("archaeology", T("archaeology.prop", 6));
        if (GD.Randf() * 100f < T("archaeology.base", .4f) * 4 + StatPipeline.Key("relicChance") * 2) Relic(at);
    }
    static void Relic(Vector3 at)
    {
        if (_relics.Length == 0) return;
        int top = Mathf.Clamp((int)StatPipeline.Key("relicTier"), 0, _relics.Length - 1), tier = 0;
        if (top >= 1 && GD.Randf() < .35f) tier = 1; if (top >= 2 && tier == 1 && GD.Randf() < .4f) tier = 2;
        var pool = _relics[tier]; if (pool.Length == 0) return;
        string id = pool[(int)(GD.Randi() % (uint)pool.Length)]; GatherDb.Give(id, 1, at);
        Award("archaeology", T("archaeology.findXp", 18) * (1 + tier));
        Ui.Note($"Archaeology: you unearth a {GatherDb.Mat(id).Name}!", UiTheme.Highlight); Sfx.Play("coin", .8f, .9f);
    }

    // ---------------------------------------------------------------- carpentry
    static readonly HashSet<long> _built = new();
    /// <summary>PlayerBlocks (a block set down from the pack): carpentry XP, once per cell (placing and digging one spot again teaches
    /// nothing); seeds and farmland are farming. Perk: the block costs nothing (one more is put in the pack before it is taken).</summary>
    public static void Built(Vector3I c, BlockDef def)
    {
        Load(); string k = def.Key;
        if (k.Contains("seed") || k.Contains("crop") || k.Contains("farmland") || k.Contains("sapling")) return;
        if (_built.Count > 8192) _built.Clear();
        if (_built.Add(BlockArea.BKey(c.X, c.Y, c.Z))) Award("carpentry", T("carpentry.block", .6f));
        if (Roll("buildSaveChance")) { string item = Blocks.Item(k); var m = Game.D.Mats; m[item] = m.GetValueOrDefault(item) + 1; }
    }
    /// <summary>ItemPlace.Put: a piece of furniture set down.</summary>
    public static void Furnished() => Award("carpentry", T("carpentry.furniture", 4));

    // ---------------------------------------------------------------- crafting-window recipes by station list
    static readonly Dictionary<string, string> _matByName = new(); static int _matByNameN = -1;
    static string MatByName(string name)
    {
        GatherDb.Load();
        if (_matByNameN != GatherDb.Mats.Count) { _matByName.Clear(); _matByNameN = GatherDb.Mats.Count; foreach (var m in GatherDb.Mats.Values) if (m.Name != "") _matByName.TryAdd(m.Name, m.Id); }
        return _matByName.TryGetValue(name, out var id) ? id : "";
    }
    /// <summary>Which life skill a crafting-window recipe trains (besides crafting): by the station list (tab), the gear slot / icon and the cost.</summary>
    public static string CraftSkill(string tab, string slot, string group, string preview, IReadOnlyDictionary<string, int> cost)
    {
        Load();
        switch (tab)
        {
            case "pots": return group.StartsWith("Pet gear") ? "tailoring" : "alchemy";   // potions, tonics and Soul Cubes
            case "gems": return "jewelcrafting";
            case "irunes": case "srunes": return "enchanting";
            case "gear": case "elem": case "sets":
                return slot switch
                {
                    "cape" => "tailoring", "trinket" => "jewelcrafting", "armor" or "head" or "hands" or "feet" or "shield" => "armorsmithing", _ => "smithing",
                };
            case "blocks": case "hand":
                if (group == "Tools" || preview.StartsWith("tool:")) return "";   // tools give weaponsmithing XP themselves (Tools.cs)
                foreach (var k in cost.Keys) if (_tailorMats.Contains(k)) return "tailoring";
                return "carpentry";
        }
        return "";
    }
    /// <summary>A crafting-window recipe was made once (UiLife CraftedLife): XP for the skill; perks: one material back (&lt;skill&gt;SaveChance)
    /// and one more of what was made (&lt;skill&gt;ExtraChance: materials, potions, soul cubes, fused gems). Returns the skill.</summary>
    public static string Crafted(string skill, IReadOnlyDictionary<string, int> cost, string preview, string icon, string btn, string title)
    {
        if (skill == "") return ""; Load(); var d = Game.D;
        int total = 0; foreach (var n in cost.Values) total += n;
        Award(skill, Mathf.Min(T("craftSkills.max", 16), T("craftSkills.base", 2) + total * (skill == "carpentry" ? T("carpentry.craft", .4f) : T("craftSkills.perMat", .6f))));
        if (total > 0 && cost.Count > 0 && Roll(skill + "SaveChance"))
        {
            int i = (int)(GD.Randi() % (uint)cost.Count); string back = "";
            foreach (var k in cost.Keys) { if (i-- == 0) { back = k; break; } }
            if (back != "") { d.Mats[back] = d.Mats.GetValueOrDefault(back) + 1; Ui.Note($"{Title(skill)}: you saved 1 {GatherDb.Mat(back).Name}", PerkCol); }
        }
        if (Roll(skill + "ExtraChance"))
        {
            string made = "";
            if (preview == "pot:hp") { d.HpPot++; made = "health potion"; }
            else if (preview == "pot:mp") { d.MpPot++; made = "mana potion"; }
            else if (preview.StartsWith("cube:")) { Cubes.Give(preview[5..], 1); made = "Soul Cube"; }
            else if (icon.StartsWith("gem:") && btn == "Fuse") { GemDb.Give(d, icon[4..]); made = GemDb.Name(icon[4..]); }
            else
            {
                string id = preview.StartsWith("mat:") ? preview[4..] : MatByName(title);
                if (id != "") { d.Mats[id] = d.Mats.GetValueOrDefault(id) + 1; made = GatherDb.Mat(id).Name; }
            }
            if (made != "") { Ui.Note($"{Title(skill)}: one more {made}!", UiTheme.Highlight); Game.Notify(); }
        }
        return skill;
    }

    // ---------------------------------------------------------------- taming
    /// <summary>Cube.Bind: a monster bound as a pet.</summary>
    public static void Tamed(Enemy e)
    {
        Load(); float xp = T("taming.base", 25) + T("taming.perLevel", 2) * e.Level; if (e.Def.Boss) xp *= T("taming.boss", 3);
        Award("taming", xp);
    }
    /// <summary>The taming perk: a multiplier for a Soul Cube's catch chance.</summary>
    public static float TameMul => 1f + Mathf.Clamp(StatPipeline.Key("tameP"), 0, T("taming.capP", 60)) / 100f;

    // ---------------------------------------------------------------- trading
    /// <summary>UiShop.Traded: a buy or a sell.</summary>
    public static void Traded() => Award("trading", T("trading.trade", 3));
    /// <summary>Trading perks: what a shop asks (x, below 1) and pays (x, above 1).</summary>
    public static float BuyMul => 1f + Mathf.Clamp(StatPipeline.Key("buyCost"), -T("trading.cap", 30), 0) / 100f;
    public static float SellMul => 1f + Mathf.Clamp(StatPipeline.Key("sellP"), 0, T("trading.cap", 30)) / 100f;

    // ---------------------------------------------------------------- sailing
    /// <summary>Sailing perk: the boat's top speed multiplier.</summary>
    public static float BoatMul => 1f + Mathf.Clamp(StatPipeline.Key("boatP"), 0, 60) / 100f;

    // ---------------------------------------------------------------- music
    static int _lastNote = -1;
    /// <summary>Instruments.PlayNote: a note that differs from the last one is music practice (one key held down is not).</summary>
    public static void Played(int note) { if (note == _lastNote) return; _lastNote = note; Award("music", T("music.note", .35f)); }
    /// <summary>Instruments: a listener reacted. A cheer gives more XP and, with the musicTip perk, a tip.</summary>
    public static void Applause(bool happy)
    {
        Award("music", happy ? T("music.cheer", 8) : T("music.grumble", 2));
        if (!happy || !Roll("musicTip")) return;
        int lo = Mathf.Max(0, (int)T("music.tipMin", 1)), hi = Mathf.Max(lo, (int)T("music.tipMax", 3));
        int n = lo + (int)(GD.Randi() % (uint)(hi - lo + 1)) + Effective("music") / Mathf.Max(1, (int)T("music.tipPerLevels", 10));
        Game.D.Gold += n; Sfx.Play("coin"); Ui.Note($"Music: a listener tips you {n} gold", new Color(1f, .85f, .3f)); Game.Notify();
    }

    // ---------------------------------------------------------------- exploration
    /// <summary>Hud (a place discovered, place = true) and Breakables (a vista): exploration XP and gold for the map.</summary>
    public static void Explored(bool place)
    {
        Load(); Award("exploration", place ? T("exploration.place", 30) : T("exploration.vista", 12));
        int g = Mathf.RoundToInt(T("exploration.gold", 4) + StatPipeline.Key("exploreGold"));
        if (g > 0) { Game.D.Gold += g; Ui.Note($"Exploration: +{g} gold for your map", new Color(1f, .85f, .3f)); Game.Notify(); }
    }

    // ---------------------------------------------------------------- enchanting and jewelcrafting
    /// <summary>The Rune Table's Inscribe (the rune material already taken): enchanting XP; perk: the rune is kept.</summary>
    public static void Enchanted(string runeMat, int lv)
    {
        Award("enchanting", 4 + 3 * lv);
        if (Roll("enchantingSaveChance")) { var m = Game.D.Mats; m[runeMat] = m.GetValueOrDefault(runeMat) + 1; Ui.Note("Enchanting: the rune was not used up", PerkCol); }
    }
    /// <summary>A gem set into a socket (the pack's Gems tab).</summary>
    public static void Socketed() => Award("jewelcrafting", 3);

    // ---------------------------------------------------------------- the Smithing Bench API (weapon designer and minigame)
    /// <summary>XP for smith work: weapons (and tools) train smithing (shown as Weaponsmithing), armour pieces and shields armorsmithing.
    /// Goes through Award (diminishing returns). Returns the whole XP added.</summary>
    public static int Smithed(bool armor, float xp) => Award(armor ? "armorsmithing" : "smithing", xp);
    /// <summary>The smith's quality bonus as a fraction (0.12 = +12%): weaponSmithQ / armorSmithQ from levels and milestones, capped (life.json track.smithApi.cap).</summary>
    public static float SmithQuality(bool armor) => Mathf.Clamp(StatPipeline.Key(armor ? "armorSmithQ" : "weaponSmithQ"), 0, T("smithApi.cap", 40)) / 100f;
    /// <summary>The smith's effective level (earned + gem levels).</summary>
    public static int SmithLevel(bool armor) => Effective(armor ? "armorsmithing" : "smithing");
}
