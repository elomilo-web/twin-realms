using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;

namespace TwinRealms;

public class Item : IJsonOnDeserializing, IJsonOnDeserialized
{
    // The number scale (DamageMath.cs, 2026-12-05): a new item is made on the current scale (Sv = DamageMath.Version). An item read from
    // JSON without "Sv" was saved before the rescale (saves, account saves, auction books, chests, trades): its damage, defense, health and
    // absolute bonus stats are multiplied by DamageMath.Scale once as it is read, and it is marked. Every JSON path goes through here.
    public int Sv { get; set; } = DamageMath.Version;
    void IJsonOnDeserializing.OnDeserializing() => Sv = 0;
    void IJsonOnDeserialized.OnDeserialized() => DamageMath.MigrateItem(this);
    public string Name { get; set; } = "";
    public string Slot { get; set; } = "weapon";     // weapon, armor, shield, trinket
    public string? Wt { get; set; }                  // sword, bow, wand, staff
    public int Rar { get; set; }
    public int Lvl { get; set; } = 1;
    public int Dmg { get; set; }
    public int Def { get; set; }
    public int Hp { get; set; }
    public int Mp { get; set; }
    public float Sp { get; set; }                    // spell power bonus
    public float Mc { get; set; }                    // mana cost reduction
    public bool Two { get; set; }                    // two-handed
    public int Up { get; set; }                      // smith upgrades
    public string? Elem { get; set; }                // element (data/gear_fx.json): colours the glow; weapons can inflict its status
    public string? Model { get; set; }               // weapons: a kit model name (data/weapons.json "kitModels"), e.g. "sword_azure"; null = picked from the type's list
    public string? Set { get; set; }                 // set id (data/loot.json "sets"): pieces worn together give set bonuses
    public bool Unique { get; set; }                 // a named dungeon unique (data/loot.json dungeons.<key>.uniques)
    public bool Wings { get; set; }                  // Golden Wings (cape slot): the hero can fly (Wings.cs)
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? WingKind { get; set; }   // a raid boss's wings (data/raids.json wings.kind): colours and an ability; null = Golden Wings
    public Dictionary<string, float>? Mods { get; set; }   // bonus stats in tree stat keys (TreeDb.Known), added to the stat table while worn (Affixes.cs)
    public string? Glow { get; set; }                // the smith's glow colour (hex); null = the element's or rarity's own
    // Gem sockets (focus F-10, Gems.cs): 1-4 rolled when the item drops or is crafted (0 on items from older saves).
    // Socketed = the gem key in each socket ("" = empty); saved with the item, not written when null.
    public int Sockets { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? Socketed { get; set; }
    // A-11: weapons roll a size factor (data/weapons.json "size", 0.85..1.2): it scales the model and the swing's reach (and a little arc)
    // together; longer = slightly slower. 1 = the plain size (items from older saves).
    public float Size { get; set; } = 1f;
    // A-13: durability points left (Durability.cs, data/durability.json). -1 = full (new items and items from older saves); 0 = worn out:
    // the item stays equipped but gives no stats until the smith repairs it.
    public float Dur { get; set; } = -1f;
    // Weapons drawn in the forge designer (ForgeDesign.cs, UiForge.cs): the packed design (grid cells, materials per region, stamps).
    // Weapons.Build draws it instead of a kit model; it travels with the item (save, roster, trade). null = an ordinary weapon.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Forge { get; set; }
    // Tools as pack items (Tools.cs, data/tools.json): Slot "tool", Tool = the kind (pickaxe, axe, shovel, hoe), Tier = 1 wood .. 7 adamant,
    // Uid = which one is held in mining mode (PlayerStats.HeldTool "tool:<uid>"). null / 0 on every other item.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Tool { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Tier { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Uid { get; set; }
    // Inscription runes (Inscriptions.cs, data/runes_inscribe.json, the Rune Table): rune id -> level 1..3. null = none.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, int>? Ins { get; set; }
    // The socketed gems as stat tables (one per gem, in tree stat keys): the stat pipeline's "gems" stage (StatPipeline.cs)
    // adds them after gear and before passives. Derived from Socketed, never saved.
    [JsonIgnore] public List<Dictionary<string, float>>? Gems => GemDb.Tables(this);
    [JsonIgnore] public int GemVer = -1; [JsonIgnore] public List<Dictionary<string, float>>? GemCache;

    [JsonIgnore] public int Value => Tool != null ? ToolDb.ValueOf(this) : Math.Max(1, (int)Math.Round(((Dmg * 4 + Def * 4 + Hp * 0.6) / DamageMath.Scale + Mp * 0.6) * (1 + Rar * 0.8) * (Set != null ? 1.5 : 1) * (1 + .15 * (Mods?.Count ?? 0)) * (1 + .1 * Up)));
    [JsonIgnore] public Color Color => Set != null ? LootTables.SetColorOf(Set) : Items.RarityColor(Rar);
    public string Describe()
    {
        var p = new List<string>();
        if (Sp > 0) p.Add("+" + Mathf.RoundToInt(Sp * 100) + "% spell");
        if (Dmg > 0) p.Add("+" + Dmg + " dmg");
        if (Def > 0) p.Add("+" + Def + " def");
        if (Hp > 0) p.Add("+" + Hp + " hp");
        if (Mp > 0) p.Add("+" + Mp + " mp");
        if (GearFx.Get(Elem) is { } el) p.Add(Slot == "weapon" ? $"{Mathf.RoundToInt(el.Proc * 100)}% {el.Status}" : el.Word.ToLower() + " glow");
        if (Slot == "weapon" && Weapons.SizeName(Size) is { Length: > 0 } sn) p.Add(sn.ToLower());   // A-11: "short", "long", "great"
        if (Durability.Has(this)) p.Add(Durability.Broken(this) ? "worn out" : $"{Mathf.RoundToInt(Durability.Frac(this) * 100)}% durability");   // A-13
        return $"{Name} (L{Lvl}) {string.Join(", ", p)}";
    }
}

public static class Items
{
    static float[] _mult = { 1, 1.3f, 1.7f, 2.3f, 3.2f };
    static string[] _rc = { "#cfcfcf", "#4fd06a", "#5b86ff", "#b866f5", "#ff9a1f" };
    static string[] _pre = { "Rusty", "Sturdy", "Fine", "Runed", "Mythic" };
    static Dictionary<string, string[]> _wn = new(), _in = new();
    static bool _loaded;

    public static Color RarityColor(int r) { Load(); return Color.FromHtml(_rc[Mathf.Clamp(r, 0, 4)]); }
    public static string RarityName(int r) => new[] { "Common", "Fine", "Rare", "Epic", "Legendary" }[Mathf.Clamp(r, 0, 4)];

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        using var doc = JsonUtil.Load("res://data/items.json");
        var r = doc.RootElement;
        if (r.TryGetProperty("rarityMult", out var m)) { int i = 0; foreach (var x in m.EnumerateArray()) if (i < 5) _mult[i++] = x.GetSingle(); }
        if (r.TryGetProperty("rarityColors", out var c)) { int i = 0; foreach (var x in c.EnumerateArray()) if (i < 5) _rc[i++] = x.GetString() ?? "#ffffff"; }
        if (r.TryGetProperty("prefixes", out var p)) { int i = 0; foreach (var x in p.EnumerateArray()) if (i < 5) _pre[i++] = x.GetString() ?? ""; }
        if (r.TryGetProperty("weaponNames", out var wn)) foreach (var o in wn.EnumerateObject()) { var l = new List<string>(); foreach (var x in o.Value.EnumerateArray()) l.Add(x.GetString() ?? ""); _wn[o.Name] = l.ToArray(); }
        if (r.TryGetProperty("itemNames", out var inn)) foreach (var o in inn.EnumerateObject()) { var l = new List<string>(); foreach (var x in o.Value.EnumerateArray()) l.Add(x.GetString() ?? ""); _in[o.Name] = l.ToArray(); }
    }

    /// <param name="rarity">-1 = roll it; 0..4 = this rarity (valor vendor, gacha)</param>
    /// <param name="elem">null = roll an element by rarity; "" = none; otherwise this element (crafting, uniques)</param>
    /// <param name="wt">weapons only: this weapon type instead of a random one</param>
    public static Item Roll(int level, float bonus = 0, string? slot = null, int rarity = -1, string? elem = null, string? wt = null)
    {
        Load();
        // rarity weights from data/loot.json; loot bonus (deeper floors, upgraded monsters, bosses) shifts the weight toward rarer items
        int idx = LootTables.RollRarity(bonus);
        if (rarity >= 0) idx = Math.Clamp(rarity, 0, 4);
        level = Math.Max(1, level); _lvl = level;
        if (slot == null) { float q = GD.Randf(); slot = q < .28f ? "weapon" : q < .44f ? "armor" : q < .55f ? "shield" : q < .67f ? "head" : q < .78f ? "hands" : q < .89f ? "feet" : q < .95f ? "cape" : "trinket"; }
        float m = _mult[idx];
        var it = new Item { Slot = slot, Rar = idx, Lvl = level };
        if (slot == "weapon")
        {
            // any weapon type from data/weapons.json; damage factors live there, so item damage rolls the same for all
            // katanas drop only where asked for (Scarletta's Hollow): ordinary loot never picks them
            var types = new List<string>(Weapons.Types); types.Remove("unarmed");   // fists are not an item
            if (wt == null || !types.Contains(wt)) { types.Remove("katana"); wt = Weapons.RollType(types); }   // A-11: by each type's "drop" weight (data/weapons.json)
            it.Wt = wt; var wd = Weapons.Get(wt); it.Size = Weapons.RollSize();   // A-11: Short .. Great
            float dm = wt == "wand" ? Tune.F("items.weapon.wandDamageMul", .62f) : wt == "staff" ? Tune.F("items.weapon.staffDamageMul", .8f) : 1f;
            it.Dmg = Fl(St("weapon", "dmg", 1.2f, .88f) * m * dm);
            if (wt == "wand") it.Sp = (float)Math.Round(St("weapon", "wandSpell", .06f, .006f) * m, 2);
            if (wt == "staff") { it.Sp = (float)Math.Round(St("weapon", "staffSpell", .12f, .01f) * m, 2); it.Mc = Tune.F("items.weapon.staffManaCost", .1f); }
            it.Two = wd.Hands > 1;
        }
        // stat = (base + level x perLevel) x rarity multiplier; every base/perLevel is in data/tuning.json "game.items.<slot>"
        // (2026-12-05 number scale: damage, defense and health x0.4, mana unchanged; whole numbers rounded, never below 1, Fl)
        else if (slot == "armor") { it.Def = Fl(St(slot, "def", .4f, .44f) * m); it.Hp = Fl(St(slot, "hp", 0, .8f) * m); }
        else if (slot == "shield") { it.Def = Fl(St(slot, "def", .4f, .36f) * m); it.Hp = Fl(St(slot, "hp", 0, .4f) * m); }
        else if (slot == "head") { it.Def = Fl(St(slot, "def", .4f, .24f) * m); it.Mp = Fl(St(slot, "mp", 0, 1.5f) * m); }
        else if (slot == "hands") { it.Def = Fl(St(slot, "def", .4f, .16f) * m); it.Dmg = idx >= 2 ? Fl(St(slot, "dmg", 0, .16f) * m) : 0; }
        else if (slot == "feet") { it.Def = Fl(St(slot, "def", .4f, .2f) * m); it.Hp = Fl(St(slot, "hp", 0, .48f) * m); }
        else if (slot == "cape") { it.Def = Fl(St(slot, "def", .4f, .14f) * m); it.Mp = Fl(St(slot, "mp", 0, 1.2f) * m); }
        else { it.Hp = Fl(St("trinket", "hp", 2.4f, 1.2f) * m); it.Mp = Fl(St("trinket", "mp", 4, 2) * m); it.Def = idx >= 2 ? Fl(St("trinket", "def", 0, .2f) * m) : 0; }
        string baseName;
        if (slot == "weapon") { var names = _wn.GetValueOrDefault(it.Wt!, new[] { "Weapon" }); baseName = names[Math.Min(names.Length - 1, (int)(GD.Randf() * names.Length))]; }
        else { var names = _in.GetValueOrDefault(slot, new[] { "Item" }); baseName = names[GD.RandRange(0, names.Length - 1)]; }
        if (slot != "trinket") it.Elem = elem == null ? GearFx.Roll(idx) : elem == "" ? null : elem;
        it.Name = _pre[idx] + " " + (GearFx.Get(it.Elem) is { } el ? el.Word + " " : "") + baseName + (idx == 4 ? " of the Rift" : "");
        Affixes.Roll(it);   // epic: 2-4 bonus stats, legendary: 3-5 (Affixes.cs)
        it.Sockets = GemDb.RollSockets(idx);   // 1-4 gem sockets, more on rarer gear (data/gems.json)
        return it;
    }

    /// <summary>A rolled stat as a whole number: rounded (it was floored before the 2026-12-05 number scale, which cost small numbers up to a
    /// whole point), at least 1 when the roll gave anything.</summary>
    static int Fl(float x) => x <= 0 ? 0 : Math.Max(1, (int)Math.Round(x));
    /// <summary>base + level x perLevel for one item stat, from data/tuning.json "game.items.slot.stat" = [base, perLevel] (the defaults are the old built-in numbers).</summary>
    static float St(string slot, string stat, float b, float perLevel) => Tune.F($"items.{slot}.{stat}.0", b) + _lvl * Tune.F($"items.{slot}.{stat}.1", perLevel);
    static int _lvl;

    /// <summary>Multiplies every stat of an item (uniques and set pieces are stronger than rolled gear of their rarity).</summary>
    public static void Boost(Item it, float k)
    {
        it.Dmg = (int)Math.Round(it.Dmg * k); it.Def = (int)Math.Round(it.Def * k); it.Hp = (int)Math.Round(it.Hp * k); it.Mp = (int)Math.Round(it.Mp * k);
        it.Sp = (float)Math.Round(it.Sp * k, 2);
    }
    /// <summary>A base name for an item of this slot or weapon type (keeps weapon models matching, data/weapons.json byName).</summary>
    public static string BaseName(Item it)
    {
        Load();
        var names = it.Slot == "weapon" ? _wn.GetValueOrDefault(it.Wt ?? "sword", new[] { "Weapon" }) : _in.GetValueOrDefault(it.Slot, new[] { "Item" });
        return names[GD.RandRange(0, names.Length - 1)];
    }
}
