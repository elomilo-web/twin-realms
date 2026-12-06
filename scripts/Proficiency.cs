using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Gear proficiency and the caster rule (2026-12-05, the owner: "lock weapon types behind classes, the beginning skill tree node gives what
/// type of weapons you can hold and armor you can wear, also unless gear is enchanted with a Magica Attunement you must have a magic caster
/// weapon to do magic unless skill or rune overrides that"). Data: data/classes.json (classes.&lt;id&gt;.weapons / armor, "proficiency"),
/// data/weapons.json "caster", data/skills.json "anyWeapon", the "attune" stat key. docs/CLASSES_RUNES.md.
///  - Proficiency: the class's start node grants its weapon types and armour weights; the themed paths' branch nodes and other classes'
///    start nodes (the hybrid's toll) grant more. Gear outside them cannot be equipped (Ui.Equip); worn gear that falls outside them (an old
///    save, a refunded node) goes to the pack, or home storage when the pack is full (Settle).
///  - Caster rule: spells (tag "spell", crafted spells) need a caster weapon in either hand, unless the stat table holds "attune" (Magica
///    Attunement inscriptions, class mods), the skill has anyWeapon, or a socketed rune carries anyWeapon (Unbound Casting). Checked in
///    Player.WeaponTagOk, so the hotbar, macros, auto-casts and channels all share it. Trigger runes skip it (the rune is the magic).
/// God mode (/god) and the dev / bot launches bypass both, so the self-tests keep their test gear.
/// </summary>
public static class Proficiency
{
    sealed class Grant { public readonly HashSet<string> W = new(), A = new(); public bool AllW = true, AllA = true; }
    static readonly Dictionary<string, Grant> _cls = new(), _nodes = new();
    static readonly HashSet<string> _anyone = new();
    static readonly List<(string word, string weight)> _words = new();
    static readonly Dictionary<int, List<string>> _startOf = new();   // tree node -> the classes that start there
    static string[] _bypassArgs = { "--bot", "--fit", "--observe", "--online-test", "--shots", "--showcase", "--animetool", "--devcapture", "--worldlab", "--dev-" };
    static bool _cross = true, _loaded;
    public static readonly string[] Weights = { "cloth", "light", "heavy" };
    static readonly HashSet<string> ArmorSlots = new() { "armor", "head", "hands", "feet" };

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        using var doc = JsonUtil.Load("res://data/classes.json"); var r = doc.RootElement;
        static Grant Read(JsonElement e)
        {
            var g = new Grant();
            if (e.TryGetProperty("weapons", out var w) && w.ValueKind == JsonValueKind.Array) { g.AllW = false; foreach (var x in w.EnumerateArray()) g.W.Add(x.GetString() ?? ""); }
            if (e.TryGetProperty("armor", out var a) && a.ValueKind == JsonValueKind.Array) { g.AllA = false; foreach (var x in a.EnumerateArray()) g.A.Add(x.GetString() ?? ""); }
            return g;
        }
        if (r.TryGetProperty("classes", out var cs)) foreach (var p in cs.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Object) _cls[p.Name] = Read(p.Value);
        if (!r.TryGetProperty("proficiency", out var pr)) return;
        if (pr.TryGetProperty("anyone", out var an) && an.ValueKind == JsonValueKind.Array) foreach (var x in an.EnumerateArray()) _anyone.Add(x.GetString() ?? "");
        _cross = !(pr.TryGetProperty("crossStart", out var cr) && cr.ValueKind == JsonValueKind.False);
        if (pr.TryGetProperty("nodes", out var ns)) foreach (var p in ns.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Object)
        {   // a node grant adds only what it lists (a missing key is "nothing more", not "everything")
            var g = Read(p.Value); g.AllW = false; g.AllA = false; _nodes[p.Name] = g;
        }
        if (pr.TryGetProperty("words", out var wd)) foreach (var wt in Weights)
            if (wd.TryGetProperty(wt, out var l) && l.ValueKind == JsonValueKind.Array) foreach (var x in l.EnumerateArray()) _words.Add(((x.GetString() ?? "").ToLowerInvariant(), wt));
        if (pr.TryGetProperty("bypassArgs", out var ba) && ba.ValueKind == JsonValueKind.Array) _bypassArgs = ba.EnumerateArray().Select(x => x.GetString() ?? "").Where(s => s != "").ToArray();
    }

    static bool? _devLaunch;
    /// <summary>God mode or a dev / test-bot launch: every weapon, every armour, spells with anything.</summary>
    public static bool Bypass
    {
        get
        {
            if (Admin.God) return true;
            if (_devLaunch == null) { Load(); var args = OS.GetCmdlineUserArgs(); _devLaunch = args.Any(a => _bypassArgs.Any(b => a.StartsWith(b))); }
            return _devLaunch.Value;
        }
    }

    // ---------------------------------------------------------------- what an item needs
    /// <summary>An armour piece's weight from its name (data/classes.json proficiency.words): the first word of the name that is a listed
    /// word (or its plural) decides; none = cloth.</summary>
    public static string Weight(Item it)
    {
        Load();
        foreach (var raw in it.Name.ToLowerInvariant().Split(new[] { ' ', '-', ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string w = raw.EndsWith("'s") ? raw[..^2] : raw;
            foreach (var (word, wt) in _words) if (w == word || w == word + "s" || w == word + "es") return wt;
        }
        return "cloth";
    }
    /// <summary>The proficiency an item needs: ("w", weapon type or "shield") or ("a", armour weight); ("", "") = open to everyone
    /// (capes, trinkets, tools, pet gear, fists).</summary>
    public static (string kind, string id) Need(Item it)
    {
        if (it.Tool != null || PetDb.IsGear(it.Slot)) return ("", "");
        if (it.Slot == "weapon") return it.Wt is null or "unarmed" ? ("", "") : ("w", it.Wt);
        if (it.Slot == "shield") return ("w", "shield");
        if (ArmorSlots.Contains(it.Slot)) return ("a", Weight(it));
        return ("", "");
    }
    public static string Label(string kind, string id) => kind == "a" ? char.ToUpper(id[0]) + id[1..] + " armour" : id == "shield" ? "Shield" : Weapons.Get(id).Name;

    // ---------------------------------------------------------------- what a hero may use
    static (string cls, int tree) _key = ("", int.MinValue); static Grant _have = new();
    /// <summary>The hero's proficiencies: the class's own, the improvised weapons, and what taken tree nodes grant. Cached on class + tree
    /// (a hash, no allocation: item cells ask every frame).</summary>
    static Grant Of(PlayerStats d)
    {
        Load(); TreeDb.Load();
        int h = d.Tree.Count; foreach (var id in d.Tree) h = unchecked(h * 31 + id);
        var key = (d.Class ?? "", h);
        if (key == _key) return _have;
        var g = new Grant(); var own = _cls.GetValueOrDefault(d.Class);
        void Add(Grant? s) { if (s == null) return; g.AllW &= s.AllW; g.AllA &= s.AllA; g.W.UnionWith(s.W); g.A.UnionWith(s.A); }
        if (own != null) Add(own);   // (a class missing from the file keeps everything: an unknown or future class is never locked out)
        g.W.UnionWith(_anyone);
        if (_startOf.Count == 0) foreach (var c in Classes.All) { int s = TreeDb.StartFor(c.Id); if (!_startOf.TryGetValue(s, out var l)) _startOf[s] = l = new(); l.Add(c.Id); }
        foreach (var id in d.Tree)
        {
            if (TreeDb.Get(id) is not { Layer: 0 } n) continue;
            if (n.Type == "branch" && _nodes.TryGetValue(n.Arm, out var ng)) { g.W.UnionWith(ng.W); g.A.UnionWith(ng.A); }
            else if (n.Type == "start" && _cross && _startOf.TryGetValue(id, out var cl)) foreach (var c in cl) if (_cls.TryGetValue(c, out var cg)) { g.W.UnionWith(cg.W); g.A.UnionWith(cg.A); g.AllW |= cg.AllW; g.AllA |= cg.AllA; }
        }
        _key = key; _have = g; return g;
    }
    public static bool Has(PlayerStats d, string kind, string id) { var g = Of(d); return kind == "w" ? g.AllW || g.W.Contains(id) : kind == "a" ? g.AllA || g.A.Contains(id) : true; }
    /// <summary>Why this hero may not equip the item ("Requires: Heavy armour proficiency"), null = it may.</summary>
    public static string? Why(PlayerStats? d, Item? it)
    {
        if (d == null || it == null || Bypass) return null;
        var (kind, id) = Need(it); if (kind == "" || Has(d, kind, id)) return null;
        return $"Requires: {Label(kind, id)} proficiency";
    }
    /// <summary>The classes that start with a proficiency, for the tooltip ("Warrior, Paladin and Lancer").</summary>
    public static string WhoCan(string kind, string id)
    {
        Load(); var l = new List<string>();
        foreach (var c in Classes.All) if (_cls.TryGetValue(c.Id, out var g) && (kind == "w" ? g.AllW || g.W.Contains(id) : g.AllA || g.A.Contains(id))) l.Add(c.Name);
        var paths = _nodes.Where(kv => (kind == "w" ? kv.Value.W : kv.Value.A).Contains(id)).Select(kv => TreeDb.Nodes.FirstOrDefault(n => n.Type == "branch" && n.Arm == kv.Key)?.Name ?? kv.Key).ToList();
        string s = l.Count == 0 ? "" : l.Count == 1 ? l[0] : string.Join(", ", l.Take(l.Count - 1)) + " and " + l[^1];
        if (paths.Count > 0) s += (s == "" ? "" : "; ") + "or the " + string.Join(" / ", paths) + " path";
        return s;
    }
    /// <summary>What a class's start node grants, for the skill tree window (one line each).</summary>
    public static string StartText(string cls)
    {
        Load(); if (!_cls.TryGetValue(cls, out var g)) return "";
        string w = g.AllW ? "every weapon" : string.Join(", ", g.W.Select(x => Label("w", x)));
        string a = g.AllA ? "every armour" : string.Join(", ", Weights.Where(g.A.Contains).Select(x => x)) + " armour";
        return $"Wields: {w}\nWears: {a}";
    }
    /// <summary>What a branch node grants ("" = nothing).</summary>
    public static string NodeText(string arm)
    {
        Load(); if (!_nodes.TryGetValue(arm, out var g) || (g.W.Count == 0 && g.A.Count == 0)) return "";
        var p = new List<string>(); if (g.W.Count > 0) p.Add("wield " + string.Join(", ", g.W.Select(x => Label("w", x)))); if (g.A.Count > 0) p.Add("wear " + string.Join(", ", g.A) + " armour");
        return "Proficiency: " + string.Join("; ", p);
    }

    // ---------------------------------------------------------------- settling worn gear
    /// <summary>Set by Settle during Game.Load: shown once the world is up (Main), since no window exists yet.</summary>
    public static string? LoadNote;
    static (string cls, int tree) _settled = ("", int.MinValue);
    /// <summary>
    /// Worn gear the hero is not proficient in comes off: into the pack, or home storage when the pack is full (nothing is ever dropped or
    /// lost). Runs on load (old saves made before proficiency, the server's raw save JSON included) and whenever the hero's proficiencies
    /// change (Check: a refunded branch node). Returns the note, or null when nothing moved.
    /// </summary>
    public static string? Settle(PlayerStats d)
    {
        if (Bypass) return null;
        Of(d); var moved = new List<string>(); int toStash = 0;
        foreach (var slot in PlayerStats.Slots)
        {
            var it = d.Eq.GetValueOrDefault(slot); if (it == null || Why(d, it) == null) continue;
            d.Eq[slot] = null;
            if (d.Inv.Count < 28) d.Inv.Add(it); else { (d.Stash ??= new()).Add(it); toStash++; }   // (28 = the pack's size, as everywhere)
            moved.Add($"{it.Name} ({Label(Need(it).kind, Need(it).id)})");
        }
        _settled = _key;
        if (moved.Count == 0) return null;
        return $"Your class cannot use {string.Join(", ", moved)}: taken off and put in your {(toStash == moved.Count ? "home storage" : toStash > 0 ? "pack and home storage" : "pack")}. Your class's start node in the skill tree ({Inputs.KeyOf(Inputs.Tree)}) shows what it can use; some tree paths teach more.";
    }
    /// <summary>Game.Notify: when the proficiencies changed since the last settle (tree nodes refunded), settle again and say so.</summary>
    public static void Check(PlayerStats d)
    {
        if (Bypass) return;
        Of(d); if (_key == _settled) return;
        if (Settle(d) is { } note) Ui.Note(note, new Color(1f, .7f, .45f));
    }

    // ---------------------------------------------------------------- the caster rule
    /// <summary>A spell for the caster rule: tagged "spell", or a crafted spell.</summary>
    public static bool IsSpell(SkillDef k) => k.Crafted || k.Tags.Contains("spell");
    /// <summary>A magic-caster weapon in either hand (data/weapons.json "caster").</summary>
    public static bool HoldsCaster(PlayerStats d) => (d.Weapon?.Wt is { } w && Weapons.Get(w).Caster) || (DualWield.Off(d)?.Wt is { } o && Weapons.Get(o).Caster);
    /// <summary>Why this skill cannot be cast with what the hero holds (null = it can): only spells, and only without a caster weapon,
    /// Magica Attunement ("attune" in the stat table), the skill's anyWeapon flag, or an anyWeapon rune in its slots.</summary>
    public static string? SpellBlock(SkillDef k)
    {
        if (!IsSpell(k) || k.AnyWeapon || Bypass) return null;
        var d = Game.D; if (HoldsCaster(d) || StatPipeline.Key("attune") > 0) return null;
        static bool Unbound(IEnumerable<string> sups) => sups.Any(s => Skills.Sup(s) is { } sp && sp.Num.GetValueOrDefault("anyWeapon") > 0);
        if ((d.Skills.TryGetValue(k.Id, out var st) && st.Sup != null && Unbound(st.Sup)) || Unbound(k.CardMods)) return null;   // Unbound Casting (a Skill Rune, or a crafted spell's card)
        return $"{k.Name} is a spell: it needs a {CasterNames()} in hand (or Magica Attunement)";
    }
    static string? _casterNames;
    /// <summary>The caster weapon names from data/weapons.json ("staff, wand or lute"), for the caster-rule message.</summary>
    public static string CasterNames()
    {
        if (_casterNames != null) return _casterNames;
        var n = Weapons.Types.Select(Weapons.Get).Where(w => w.Caster).Select(w => w.Name.ToLowerInvariant()).Distinct().ToList();
        _casterNames = n.Count == 0 ? "caster weapon" : n.Count == 1 ? n[0] : string.Join(", ", n.Take(n.Count - 1)) + " or " + n[^1];
        return _casterNames;
    }
}
