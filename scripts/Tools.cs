using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// What the hero holds in mining mode (PlayerStats.HeldTool resolved): a tool (Kind + Tier; Item = the pack item, null for bots and old
/// callers), a weapon (Wt, the equipped one or one from the pack: Item) or bare hands (neither). Key is the belt key it came from
/// ("tool:&lt;uid&gt;", "hand", "wpn", "item:&lt;name&gt;").
/// </summary>
public readonly record struct HeldTool(string Key, string Name, string Kind, int Tier, string Wt, Item? Item)
{
    public bool IsTool => Kind != "";
    public bool IsWeapon => Wt != "" && Wt != "unarmed";
}

/// <summary>
/// Tools as real pack items (2026-12-05, the owner: "building and mining tools need to be real items with durability that can be forged at
/// smith and inscribed with Runes"). Data: data/tools.json (kinds pickaxe / axe / shovel / hoe, seven tiers wood .. adamant with speed,
/// harvest hardness, durability, rarity, rune slots, forge costs). A tool is an Item with Slot "tool", Tool = kind, Tier, Uid; it lives in
/// the pack, is held through the mining-mode belt (or a click in the pack) and wears per use (Durability.cs: at 0 it works like bare hands
/// until the smith repairs it). Inscription runes on it (Inscriptions.cs) raise its speed (Efficiency), save wear (Unbreaking), add drops
/// (Fortune), keep blocks whole (Silk Touch) and break whole veins (Vein Miner). One rule for blocks, gather nodes (data/gather.json
/// "tool"/"hardness") and trees (TreeChop.cs); weapons count as tools at data/blocks.json dig.weaponTools.
/// </summary>
public static class ToolDb
{
    public static readonly string[] Kinds = { "pickaxe", "axe", "shovel", "hoe" };
    static float F(string path, float d) => Blocks.F(path, d);

    // ---------------------------------------------------------------- data (data/tools.json)
    sealed class TierDef
    {
        public string Id = "", N = "", Model = "", Head = "", RepairBar = ""; public float Speed = 2, MaxHard = 2.5f, Dur = 60; public int Rar, Slots = 1, Price, Value = 1;
        public Color? Tint; public bool Table, Hand; public readonly Dictionary<string, int> Handle = new();
    }
    sealed class KindDef { public string N = ""; public int Head = 3; public float SpeedMul = 1, HardMul = 1, DurMul = 1; }
    static readonly List<TierDef> _tiers = new(); static readonly Dictionary<string, KindDef> _kinds = new();
    static readonly Dictionary<int, int> _migrate = new(); static readonly Dictionary<string, float> _wear = new(); static readonly List<string> _start = new();
    static bool _loaded;
    static void Load()
    {
        if (_loaded) return; _loaded = true;
        using var doc = JsonUtil.Load("res://data/tools.json"); var r = doc.RootElement;
        if (r.TryGetProperty("kinds", out var ks)) foreach (var p in ks.EnumerateObject())
            if (!p.Name.StartsWith("_")) _kinds[p.Name] = new KindDef { N = JsonUtil.S(p.Value, "n", p.Name), Head = (int)JsonUtil.F(p.Value, "head", 3), SpeedMul = JsonUtil.F(p.Value, "speedMul", 1), HardMul = JsonUtil.F(p.Value, "hardMul", 1), DurMul = JsonUtil.F(p.Value, "durMul", 1) };
        if (r.TryGetProperty("tiers", out var ts)) foreach (var e in ts.EnumerateArray())
        {
            var t = new TierDef
            {
                Id = JsonUtil.S(e, "id"), N = JsonUtil.S(e, "n"), Model = JsonUtil.S(e, "model", "wood"), Head = JsonUtil.S(e, "head", "planks"), RepairBar = JsonUtil.S(e, "repairBar"),
                Speed = JsonUtil.F(e, "speed", 2), MaxHard = JsonUtil.F(e, "maxHardness", 2.5f), Dur = JsonUtil.F(e, "dur", 60), Rar = (int)JsonUtil.F(e, "rar"), Slots = (int)JsonUtil.F(e, "slots", 1),
                Price = (int)JsonUtil.F(e, "price"), Value = (int)JsonUtil.F(e, "value", 1),
                Table = e.TryGetProperty("table", out var tb) && tb.ValueKind == JsonValueKind.True, Hand = e.TryGetProperty("hand", out var hb) && hb.ValueKind == JsonValueKind.True,
            };
            string tint = JsonUtil.S(e, "tint"); if (tint != "" && Color.HtmlIsValid(tint)) t.Tint = Color.FromHtml(tint);
            if (e.TryGetProperty("handle", out var h) && h.ValueKind == JsonValueKind.Object) foreach (var x in h.EnumerateObject()) if (x.Value.ValueKind == JsonValueKind.Number) t.Handle[x.Name] = x.Value.GetInt32();
            _tiers.Add(t);
        }
        if (r.TryGetProperty("migrate", out var mg)) foreach (var p in mg.EnumerateObject()) if (int.TryParse(p.Name, out int o) && p.Value.ValueKind == JsonValueKind.Number) _migrate[o] = p.Value.GetInt32();
        if (r.TryGetProperty("wear", out var w)) foreach (var p in w.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Number) _wear[p.Name] = p.Value.GetSingle();
        if (r.TryGetProperty("start", out var st)) foreach (var x in st.EnumerateArray()) _start.Add(x.GetString() ?? "");
        if (_tiers.Count == 0) _tiers.Add(new TierDef { Id = "wood", N = "Wooden", Model = "wood" });
    }
    static TierDef T(int t) { Load(); return _tiers[Math.Clamp(t, 1, _tiers.Count) - 1]; }
    static KindDef K(string k) { Load(); return _kinds.TryGetValue(k, out var d) ? d : new KindDef { N = k }; }

    public static string KindName(string k) => k == "" ? "" : K(k).N;
    public static int Tiers(string kind) { Load(); return _tiers.Count; }
    public static string TierName(int t) => T(t).N;
    public static string Name(string kind, int t) => T(t).N + " " + KindName(kind);
    public static string Model(string kind, int t) => "kk_made/tool_" + kind + "_" + T(t).Model;
    public static float Speed(string kind, int t) => T(t).Speed * K(kind).SpeedMul;
    public static float MaxHard(string kind, int t) => T(t).MaxHard * K(kind).HardMul;
    public static int Price(string kind, int t) => Mathf.RoundToInt(T(t).Price * (2 + K(kind).Head) / 5f);
    public static int Slots(Item it) => T(it.Tier).Slots;
    /// <summary>The durability pool of a tool before hone (Durability.Max multiplies the slot and hone in).</summary>
    public static float BaseDur(Item it) => T(it.Tier).Dur * K(it.Tool ?? "").DurMul;
    public static string RepairBar(Item it) => T(it.Tier).RepairBar;
    public static int ValueOf(Item it) => Math.Max(1, Mathf.RoundToInt(T(it.Tier).Value * (2 + K(it.Tool ?? "").Head) / 5f * (Durability.Broken(it) ? .5f : 1f))) + Inscriptions.ValueOf(it);
    static float W(string k) { Load(); return _wear.GetValueOrDefault(k, 1f); }

    // ---------------------------------------------------------------- tool items
    static int NewUid(PlayerStats d) { int u; do u = (int)(GD.Randi() & 0x3fffffff) + 1; while (d.Inv.Any(x => x.Uid == u) || d.Stash.Any(x => x.Uid == u)); return u; }
    /// <summary>A new tool item of this kind and tier (full durability, no runes).</summary>
    public static Item Make(PlayerStats d, string kind, int t)
    {
        t = Math.Clamp(t, 1, Tiers(kind));
        return new Item { Slot = "tool", Tool = kind, Tier = t, Uid = NewUid(d), Rar = T(t).Rar, Lvl = t, Name = Name(kind, t) };
    }
    /// <summary>Puts a new tool in the pack and returns it.</summary>
    public static Item Give(PlayerStats d, string kind, int t) { var it = Make(d, kind, t); d.Inv.Add(it); return it; }
    static IEnumerable<Item> Owned(PlayerStats d) => d.Inv.Where(x => x.Tool != null);
    /// <summary>A tool of this kind at this tier or better, not worn out, is in the pack.</summary>
    public static bool Owns(PlayerStats d, string kind, int t) => Owned(d).Any(x => x.Tool == kind && x.Tier >= t && !Durability.Broken(x));
    /// <summary>The best tool of a kind in the pack (whole ones first), or null.</summary>
    public static Item? Best(PlayerStats d, string kind) => Owned(d).Where(x => x.Tool == kind).OrderBy(x => Durability.Broken(x) ? 1 : 0).ThenByDescending(x => x.Tier).ThenByDescending(Durability.Frac).FirstOrDefault();
    /// <summary>Holds this tool in mining mode (a click on it in the pack).</summary>
    public static void Hold(PlayerStats d, Item it)
    {
        if (it.Tool == null) return; if (it.Uid == 0) it.Uid = NewUid(d);
        d.HeldTool = "tool:" + it.Uid; Sfx.Play("click", .5f, 1.25f);
        Ui.Note(Durability.Broken(it) ? $"{it.Name} is worn out: it works like bare hands until a smith repairs it" : $"In hand in mining mode ({Inputs.KeyOf(Inputs.BuildMode)}): {it.Name}", Durability.Broken(it) ? new Color(1f, .6f, .5f) : UiTheme.Highlight);
    }

    /// <summary>
    /// Once per hero (PlayerStats.ToolsVer): the tools of before 2026-12-05 (owned tiers, PlayerStats.Pick / Tools) become pack items, the
    /// best of each kind (data/tools.json migrate maps the old tiers); a new hero gets the wooden pickaxe, axe, shovel and hoe.
    /// </summary>
    public static void Ensure(PlayerStats d)
    {
        if (d.ToolsVer >= 1) return; Load(); d.ToolsVer = 1;
        if (d.Inv.Any(x => x.Tool != null)) return;
        string held = d.HeldTool ?? "";
        foreach (var kind in _start)
        {
            if (!Kinds.Contains(kind)) continue;
            int best = 1, heldT = 0;
            for (int o = 1; o <= 5; o++)
            {
                bool had = o == 1 || (kind == "pickaxe" && o <= 4 && o <= d.Pick) || (d.Tools != null && d.Tools.Contains(kind + ":" + o));
                int nt = _migrate.GetValueOrDefault(o, o);
                if (had && MaxHard(kind, nt) > MaxHard(kind, best)) best = nt;
                if (held == kind + ":" + o) heldT = nt;
            }
            var it = Give(d, kind, best);
            if (held == kind + ":" + heldT || (heldT > 0 && held.StartsWith(kind + ":")) || (held == "" && kind == "pickaxe")) d.HeldTool = "tool:" + it.Uid;
        }
    }

    // ---------------------------------------------------------------- weapons as tools
    public static float WeaponSpeed(string wt, string kind) => wt == "" || kind == "" ? 0f : F("dig.weaponTools." + wt + "." + kind, 0f);
    static float HandMax => F("dig.handMaxHardness", 1f);
    static bool Gated(string tool)
    {
        if (tool == "" || Blocks.Node("dig.gated") is not { ValueKind: JsonValueKind.Array } a) return false;
        foreach (var x in a.EnumerateArray()) if (x.GetString() == tool) return true;
        return false;
    }

    // ---------------------------------------------------------------- what is held
    public static HeldTool Hand => new("hand", "Bare hands", "", 0, "", null);
    /// <summary>A tool of a kind and tier with no item behind it (bots, Blocks.DigTime): no wear, no runes.</summary>
    public static HeldTool Tool(string kind, int t) => new(kind + ":" + t, Name(kind, t), kind, t, "", null);
    public static HeldTool Of(Item it) => new("tool:" + it.Uid, it.Name, it.Tool ?? "", it.Tier, "", it);
    public static HeldTool Weapon(string wt, Item? it = null, string key = "wpn") => wt is "" or "unarmed" ? Hand : new(key, it?.Name ?? Weapons.Get(wt).Name, "", 0, wt, it);
    /// <summary>A held tool item at 0 durability: it works like bare hands.</summary>
    public static bool Worn(HeldTool h) => h.IsTool && h.Item != null && Durability.Broken(h.Item);

    /// <summary>The belt the hero switches through in mining mode: bare hands, every tool in the pack, the equipped weapon, other weapons in the pack.</summary>
    public static List<string> Belt(PlayerStats d)
    {
        Ensure(d);
        var l = new List<string> { "hand" };
        foreach (var it in Owned(d).OrderBy(x => Array.IndexOf(Kinds, x.Tool)).ThenByDescending(x => x.Tier)) { if (it.Uid == 0) it.Uid = NewUid(d); l.Add("tool:" + it.Uid); }
        if (d.Weapon is { Wt: { } w } && w != "unarmed") l.Add("wpn");
        var seen = new HashSet<string>(); if (d.Weapon != null) seen.Add(d.Weapon.Name);
        foreach (var it in d.Inv) if (it.Slot == "weapon" && it.Wt is { } iw && iw != "unarmed" && seen.Add(it.Name) && seen.Count <= 7) l.Add("item:" + it.Name);
        return l;
    }
    /// <summary>The belt key for what is held now.</summary>
    public static string KeyOf(PlayerStats d) => Resolve(d, d.HeldTool ?? "").Key;
    public static HeldTool Resolve(PlayerStats d, string key)
    {
        Ensure(d);
        HeldTool BestOf(string kind) => Best(d, kind) is { } b ? Of(b) : Hand;
        if (key == "hand") return Hand;
        if (key == "wpn") return d.Weapon is { } w && w.Wt is { } wt ? Weapon(wt, w) : Hand;
        if (key.StartsWith("tool:"))
        {
            if (int.TryParse(key[5..], out int uid) && d.Inv.FirstOrDefault(x => x.Tool != null && x.Uid == uid) is { } ti) return Of(ti);
            return BestOf("pickaxe");   // sold, stored or scrapped since
        }
        if (key.StartsWith("item:"))
        {
            string n = key[5..]; var it = d.Inv.FirstOrDefault(x => x.Slot == "weapon" && x.Name == n && x.Wt != null);
            if (it == null && d.Weapon is { } ew && ew.Name == n) it = ew;
            return it != null ? Weapon(it.Wt!, it, key) : BestOf("pickaxe");
        }
        int c = key.IndexOf(':');
        if (c > 0 && Kinds.Contains(key[..c])) return BestOf(key[..c]);   // an old "kind:tier" key
        return BestOf("pickaxe");
    }

    // ---------------------------------------------------------------- toughness
    /// <summary>A held tool's working speed on its own kind: the tier's speed x its Efficiency rune (0 when worn out).</summary>
    public static float SpeedOf(HeldTool h) => !h.IsTool || Worn(h) ? 0f : Speed(h.Kind, h.Tier) * Inscriptions.DigMul(h.Item);
    /// <summary>How fast the held thing works a block (or node) of tool kind 'tool', the hardest it can break, and whether it is the right tool.</summary>
    public static (float speed, float maxHard, bool right) Power(HeldTool h, string tool)
    {
        if (h.IsTool && !Worn(h))
            return h.Kind == tool && tool != "" ? (SpeedOf(h), MaxHard(h.Kind, h.Tier), true) : (F("dig.wrongToolSpeed", 1f), HandMax, false);
        if (h.IsWeapon)
        {
            float s = WeaponSpeed(h.Wt, tool);
            return s > 0 ? (s, F("dig.weaponMaxHardness", 4f), true) : (F("dig.weaponSpeed", 1f), HandMax, false);
        }
        return (F("dig.handSpeed", 1f), HandMax, false);
    }
    /// <summary>Seconds to break a block with what is held; infinity = it cannot (unbreakable, too hard for this tier, or needs a kind not held).</summary>
    public static float DigTime(BlockDef b, HeldTool h)
    {
        if (!b.Breakable) return float.PositiveInfinity;
        var (sp, mh, right) = Power(h, b.Tool);
        if (right && b.Hardness > mh) return float.PositiveInfinity;
        if (!right && Gated(b.Tool) && b.Hardness > HandMax) return float.PositiveInfinity;
        return Mathf.Max(.05f, b.Hardness / Mathf.Max(.05f, sp) * F("dig.sizeTimeMul", 1f));
    }
    /// <summary>The weakest tier of a kind that breaks this hardness (0 = none): its harvest level.</summary>
    public static int Needed(string kind, float hardness) { for (int t = 1; t <= Tiers(kind); t++) if (MaxHard(kind, t) >= hardness) return t; return 0; }
    /// <summary>Why a block cannot be broken with what is held ("" = it can).</summary>
    public static string Why(BlockDef b, HeldTool h, PlayerStats d)
    {
        if (!b.Breakable) return b.Name + " cannot be broken";
        if (!float.IsInfinity(DigTime(b, h))) return "";
        if (Worn(h)) return $"Your {h.Name} is worn out: have a smith repair it";
        int t = Needed(b.Tool, b.Hardness); if (t == 0) return b.Name + " is too hard for any " + KindName(b.Tool).ToLowerInvariant();
        // a tool in the pack that can do it: say so (and how to switch)
        if (Owned(d).FirstOrDefault(x => x.Tool == b.Tool && !Durability.Broken(x) && MaxHard(b.Tool, x.Tier) >= b.Hardness) is { } own)
            return $"{b.Name} needs a {KindName(b.Tool).ToLowerInvariant()}: hold your {own.Name} (Q / Alt+wheel switch)";
        return $"{b.Name} needs a {Name(b.Tool, t)} or better (harvest level {t}; forge one at a smith)";
    }

    /// <summary>
    /// A gather node's time multiplier (data/gather.json "tool" / "hardness"): toolRef / the best speed the hero has for it (whole tools of
    /// that kind in the pack, the equipped weapon, bare hands), infinity when nothing they have is hard enough. Nodes without a tool: 1.
    /// </summary>
    public static float GatherMul(PlayerStats d, string tool, float hardness, out string need)
    {
        need = ""; if (tool == "") return 1f;
        float best = hardness <= HandMax ? F("dig.handSpeed", 1f) : 0f;
        foreach (var it in Owned(d)) if (it.Tool == tool && !Durability.Broken(it) && MaxHard(tool, it.Tier) >= hardness) best = Mathf.Max(best, Speed(tool, it.Tier) * Inscriptions.DigMul(it));
        if (d.Weapon?.Wt is { } wt && WeaponSpeed(wt, tool) > 0 && F("dig.weaponMaxHardness", 4f) >= hardness) best = Mathf.Max(best, WeaponSpeed(wt, tool));
        if (best <= 0) { int n = Needed(tool, hardness); need = n > 0 ? Name(tool, n) : KindName(tool); return float.PositiveInfinity; }
        GatherDb.Load(); return GatherDb.ToolRef / best;
    }

    /// <summary>A blow at a tree: an axe's speed (x Efficiency), a weapon's axe speed (else trees.weaponPower), anything else bare-hand power (data/gather.json trees).</summary>
    public static float ChopPower(HeldTool h)
    {
        if (h.IsTool && !Worn(h)) return h.Kind == "axe" ? SpeedOf(h) : TreeChop.Cfg("handPower", 1f);
        if (h.IsWeapon) { float s = WeaponSpeed(h.Wt, "axe"); return s > 0 ? s : TreeChop.Cfg("weaponPower", .6f); }
        return TreeChop.Cfg("handPower", 1f);
    }

    // ---------------------------------------------------------------- use: wear, and the tool runes
    /// <summary>One use of the held tool item ("dig", "chop", "till", "vein": data/tools.json wear): durability off (Unbreaking may save it).</summary>
    public static void Use(HeldTool h, string what) { if (h.IsTool && h.Item is { } it && !Durability.Broken(it)) Durability.Wear(it, W(what)); }

    static bool _silk;
    /// <summary>BlockFx.Dig's drop while a Silk Touch tool digs: the block itself (plain blocks whose drop is something else, ore above all); null = the usual drop.</summary>
    public static string? SilkItem(BlockDef def) => _silk && def.Breakable && def.Shape == "" && def.Fluid == "" && def.Drops != "" && Blocks.DropItem(def.Drops) != Blocks.Item(def.Key) ? Blocks.Item(def.Key) : null;
    static bool Veined(BlockDef def) => def.Key.EndsWith("_ore") || (def.Tool == "axe" && def.Key.Contains("log"));

    /// <summary>
    /// The hero digs a block out with what is held (PlayerBlocks): BlockFx.Dig with Silk Touch, then the wear, Fortune's extra drops and
    /// Vein Miner's touching blocks of the same ore or log (each one wears the tool and gives its mining XP).
    /// </summary>
    public static bool Dig(Player p, HeldTool h, Vector3I b, BlockDef def)
    {
        var it = h.IsTool ? h.Item : null; bool right = it != null && h.Kind == def.Tool && !Worn(h);
        _silk = right && Inscriptions.Key(it, "silk") > 0;
        bool dug; try { dug = BlockFx.Dig(b.X, b.Y, b.Z); } finally { _silk = false; }
        if (!dug) return false;
        if (h.IsTool) Use(h, "dig");
        if (!right || it == null) return true;
        Fortune(it, def, b);
        int vein = Mathf.RoundToInt(Inscriptions.Key(it, "vein"));
        if (vein > 0 && Veined(def) && BlockWorld.I?.Area is { } a)
        {
            byte id = Blocks.Id(def.Key); var seen = new HashSet<Vector3I> { b }; var q = new Queue<Vector3I>(); q.Enqueue(b); int done = 0;
            while (q.Count > 0 && done < vein)
            {
                var c = q.Dequeue();
                for (int dx = -1; dx <= 1 && done < vein; dx++) for (int dy = -1; dy <= 1 && done < vein; dy++) for (int dz = -1; dz <= 1 && done < vein; dz++)
                {
                    var n = c + new Vector3I(dx, dy, dz); if (!seen.Add(n) || a.Get(n.X, n.Y, n.Z) != id) continue;
                    if (Durability.Broken(it) || float.IsInfinity(DigTime(def, h))) { q.Clear(); done = vein; break; }
                    _silk = Inscriptions.Key(it, "silk") > 0; bool ok; try { ok = BlockFx.Dig(n.X, n.Y, n.Z); } finally { _silk = false; }
                    if (!ok) continue;
                    done++; q.Enqueue(n); Use(h, "vein"); p.MinedBlock(n, def); Fortune(it, def, n);
                }
            }
        }
        return true;
    }
    static void Fortune(Item it, BlockDef def, Vector3I b)
    {
        float ch = Inscriptions.Key(it, "fortune"); if (ch <= 0 || !Veined(def) || Inscriptions.Key(it, "silk") > 0) return;
        string item = Blocks.DropItem(def.Drops); if (item == "" || GD.Randf() * 100f >= ch) return;
        int n = 1 + (int)(GD.Randi() % (uint)Math.Max(1, Inscriptions.FortuneMax(it)));
        GatherDb.Give(item, n, Blocks.Centre(b));
    }

    // ---------------------------------------------------------------- the held model (Avatar.ShowTool) and the item picture
    /// <summary>
    /// What Avatar.ShowTool gets for the held thing: a "code:" tool built here (KayKit tool models in the tier's tint, the rune glow; bare
    /// hands = nothing in the hand, a pack weapon), a kit model name, or null for the equipped weapon (the avatar's own weapon shows).
    /// </summary>
    public static string? HeldModel(HeldTool h)
    {
        if (h.Key == "wpn") return null;
        if (h.Key == "hand") { Avatar.CodeTools.TryAdd("code:hand", () => new Node3D { Name = "EmptyHand" }); return "code:hand"; }
        if (h.Item != null && h.Key.StartsWith("item:"))
        {
            var it = h.Item; string k = "code:" + h.Key;
            Avatar.CodeTools[k] = () => { var n = new Node3D { Name = "PackWeapon" }; Weapons.Build(n, it.Wt!, it); return n; };
            return k;
        }
        if (!h.IsTool) return null;
        string m = Model(h.Kind, h.Tier);
        if (h.Item is { } ti)
        {
            string key = "code:" + m + "|" + h.Tier + "|" + (ti.Ins == null ? "" : string.Join(",", ti.Ins.Select(kv => kv.Key + kv.Value)));
            Avatar.CodeTools.TryAdd(key, () => BuildModel(ti) ?? new Node3D());
            return key;
        }
        string bk = "code:" + m + "|" + h.Tier;
        int tier = h.Tier; string kind = h.Kind;
        Avatar.CodeTools.TryAdd(bk, () => KkTool(Model(kind, tier), T(tier).Tint));
        return bk;
    }
    /// <summary>A tool item's model (grip at the origin, pointing -Z like the kit weapons): its tier's model and tint, the rune glow.</summary>
    public static Node3D? BuildModel(Item it)
    {
        if (it.Tool == null) return null;
        var n = KkTool(Model(it.Tool, it.Tier), T(it.Tier).Tint);
        if (it.Ins is { Count: > 0 }) GearFx.Apply(n, it, true, 0f, .5f);
        return n;
    }
    /// <summary>A KayKit tool model (grip at the origin, haft along +Y) turned to point -Z like the kit models (Weapons.BuildKit), tinted.</summary>
    static Node3D KkTool(string model, Color? tint)
    {
        var root = new Node3D { Name = "Tool_" + model.Replace('/', '_') };
        if (Kit.Get(model) is { } p)
        {
            var turn = new Node3D { Rotation = new Vector3(-Mathf.Pi / 2, 0, 0) }; root.AddChild(turn);
            var mi = new MeshInstance3D { Mesh = p.Mesh, Transform = p.Xf }; turn.AddChild(mi);
            if (tint is Color tc && p.Mesh != null)
                for (int s = 0; s < p.Mesh.GetSurfaceCount(); s++)
                    if (p.Mesh.SurfaceGetMaterial(s) is BaseMaterial3D bm) { var d = (BaseMaterial3D)bm.Duplicate(); d.AlbedoColor = d.AlbedoColor.Lerp(d.AlbedoColor * tc, .85f); d.Metallic = Mathf.Max(d.Metallic, .35f); mi.SetSurfaceOverrideMaterial(s, d); }
        }
        return root;
    }

    // ---------------------------------------------------------------- text
    /// <summary>The ore blocks a pickaxe tier mines (its harvest level), by hardness.</summary>
    public static string Mines(string kind, int t)
    {
        if (kind != "pickaxe") return kind == "axe" ? "logs, planks and trees" : kind == "shovel" ? "dirt, sand, gravel and snow" : "tills soil into farmland";
        float mh = MaxHard(kind, t); Blocks.Load();
        var ores = Blocks.Defs.Where(b => b.Key.EndsWith("_ore") && b.Tool == "pickaxe" && b.Breakable && b.Hardness <= mh).OrderBy(b => b.Hardness).Select(b => b.Name.Replace(" Ore", "").ToLowerInvariant()).Distinct().ToList();
        if (Blocks.Exists("obsidian") && Blocks.Def(Blocks.Id("obsidian")).Hardness <= mh) ores.Add("obsidian");
        return ores.Count > 0 ? "mines " + string.Join(", ", ores) : "stone only (no ore)";
    }
    /// <summary>Tooltip lines of a tool item (ItemTip through Inscriptions.TipLines).</summary>
    public static List<(string text, int size, Color col)> TipLines(Item it)
    {
        var l = new List<(string, int, Color)>(); if (it.Tool == null) return l;
        string k = it.Tool; int t = it.Tier; var dim = new Color(.8f, .86f, .95f);
        l.Add(($"{KindName(k)}, tier {t} of {Tiers(k)} ({TierName(t)})", 13, UiTheme.Highlight));
        float dm = Inscriptions.DigMul(it);
        l.Add((k == "hoe" ? $"Tills x{Speed(k, t) * dm:0.#}" : $"Works x{Speed(k, t) * dm:0.#} on its blocks, breaks hardness up to {MaxHard(k, t):0.#}", 12, dim));
        if (k == "pickaxe") l.Add(($"Harvest level {t}: {Mines(k, t)}", 12, dim)); else l.Add(($"For {Mines(k, t)}", 12, dim));
        bool held = Game.D?.HeldTool == "tool:" + it.Uid;
        l.Add((held ? "In your hand in mining mode" : "Click it in the pack to hold it in mining mode", 12, held ? UiTheme.Highlight : UiTheme.Dim));
        return l;
    }
    /// <summary>The mining-mode HUD line for what is held (ToolHud).</summary>
    public static string HeldLine(HeldTool h)
    {
        string dur = h.Item is { } it && Durability.Has(it) ? (Durability.Broken(it) ? "   ·   WORN OUT: repair at a smith" : $"   ·   {Mathf.RoundToInt(Durability.Frac(it) * 100)}% durability") : "";
        return $"{h.Name}   ·   harvest level {h.Tier}   ·   speed x{SpeedOf(h):0.#}, breaks hardness {MaxHard(h.Kind, h.Tier):0.#}" + dur;
    }

    // ---------------------------------------------------------------- forging
    /// <summary>What forging a tool of this kind and tier takes (pack material ids): the tier's head material x the kind's head count, and the handle.</summary>
    public static Dictionary<string, int> Cost(string kind, int t)
    {
        var tr = T(t); var c = new Dictionary<string, int>();
        c[Blocks.DropItem(tr.Head)] = Math.Max(1, K(kind).Head);
        foreach (var (id, n) in tr.Handle) { string m = Blocks.DropItem(id); c[m] = c.GetValueOrDefault(m) + n; }
        return c;
    }
    public static bool AtTable(int t) => T(t).Table;
    public static bool ByHand(int t) => T(t).Hand;
}

/// <summary>Tools in the menus: the Crafting Table's tool recipes, the shop, and the smith's "Forge tools" window.</summary>
public partial class Ui
{
    /// <summary>Makes a tool: pays, puts it in the pack and in the hand. False (nothing paid) when the materials are short.</summary>
    static bool ForgeTool(string kind, int t)
    {
        var d = Game.D; var cost = ToolDb.Cost(kind, t);
        if (d.Inv.Count >= 28) { Note("Pack is full", new Color(1, .5f, .5f)); Sfx.UiError(); return false; }
        if (!CanPay(cost)) { Note("Not enough materials: " + BarCostText(cost), new Color(1, .5f, .5f)); Sfx.UiError(); return false; }
        Pay(cost); var it = ToolDb.Give(d, kind, t); d.HeldTool = "tool:" + it.Uid; LifeSkills.Award("smithing", 2 + 2 * t);
        Note($"Forged a {it.Name}: it is in your pack and in your hand in mining mode", UiTheme.Highlight); Sfx.Play("hit"); Sfx.Play("level"); Game.Notify(); return true;
    }

    /// <summary>Crafting Table (and the 2x2 hand grid for 'hand' tiers): the tool tiers marked 'table' in data/tools.json; the rest are forged at a smith.</summary>
    static void ToolCraftRows(List<CraftRec> recs, PlayerStats d)
    {
        foreach (var kind in ToolDb.Kinds)
            for (int ti = 1; ti <= ToolDb.Tiers(kind); ti++)
            {
                if (!ToolDb.AtTable(ti)) continue;
                string k = kind; int tier = ti; var cost = ToolDb.Cost(kind, ti);
                recs.Add(new CraftRec
                {
                    Group = "Tools   pack items held in mining mode (Q / Alt+wheel switch); better tiers are forged at a smith", Title = ToolDb.Name(kind, ti), Hand = ToolDb.ByHand(ti),
                    Sub = $"{ToolDb.KindName(kind)}, tier {ti}: works x{ToolDb.Speed(kind, ti):0.#}, {ToolDb.Mines(kind, ti)}", Preview = "tool:" + ToolDb.Model(kind, ti),
                    Cost = cost, Col = UiTheme.Highlight, Btn = "Craft", Icon = Icons.ForItem("weapon", kind == "shovel" ? "spade" : kind == "hoe" ? "scythe" : "axe"),
                    Do = () => ForgeTool(k, tier),
                });
            }
    }

    /// <summary>The shop's Buy tab: tools with a price (data/tools.json tiers price).</summary>
    void ToolShopRows(Node list, string tab)
    {
        var d = Game.D;
        foreach (var kind in ToolDb.Kinds)
            for (int ti = 1; ti <= ToolDb.Tiers(kind); ti++)
            {
                int price = ToolDb.Price(kind, ti); if (price <= 0) continue;
                int c = Cost(price); string k = kind; int tier = ti; string nm = ToolDb.Name(kind, ti);
                AddRow(list, $"{nm}  (x{ToolDb.Speed(kind, ti):0.#}, {ToolDb.Mines(kind, ti)})", Colors.White, $"Buy {c}g", () =>
                {
                    if (d.Gold < c) { Sfx.UiError(); Note("Not enough gold", new Color(1, .5f, .5f)); return; }
                    d.Gold -= c; var it = ToolDb.Give(d, k, tier); d.HeldTool = "tool:" + it.Uid; Traded(); Sfx.Play("coin"); Note($"You bought a {nm}: it is in your pack.", Gold); Game.Notify(); OpenShop(tab);
                }, d.Gold >= c, "tool:" + ToolDb.Model(kind, ti));
            }
    }

    /// <summary>
    /// The smith's "Forge tools" window (Dorrin, the Smithing Table, the Forge): every tier of every tool kind with what it mines, its
    /// durability and rune slots, and the bars and handle it takes. Bars are smelted at the forge or the smith's bench.
    /// </summary>
    public void OpenToolForge()
    {
        var d = Game.D; var v = Frame("toolforge", "Forge tools", new Vector2(980, 620), OpenToolForge); HideTip();
        var top = new HBoxContainer(); top.AddThemeConstantOverride("separation", 12); v.AddChild(top);
        CraftHint(top, "Tools are pack items: the better the metal, the faster they dig, the harder the ore they mine and the longer they last. Worn tools are repaired here too.", 13).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        int nd = Damaged().Count; top.AddChild(Btn(nd > 0 ? $"Repair ({nd} damaged)" : "Repair", OpenRepair, true));
        top.AddChild(Btn("Smith's bench", OpenSmith, true));
        var sc = Scroll(v, 500); sc.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled; var box = Inner(sc); box.AddThemeConstantOverride("separation", 6);
        for (int t = 1; t <= ToolDb.Tiers("pickaxe"); t++)
        {
            int tier = t; var probe = ToolDb.Make(d, "pickaxe", t); var rc = Items.RarityColor(probe.Rar);
            var pc = new PanelContainer(); pc.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(.08f, .07f, .06f, .85f), rc with { A = .7f }, 1, 8, 4)); box.AddChild(pc);
            var col = new VBoxContainer(); col.AddThemeConstantOverride("separation", 3); pc.AddChild(col);
            var hr = new HBoxContainer(); hr.AddThemeConstantOverride("separation", 10); col.AddChild(hr);
            Lbl($"{ToolDb.TierName(t)}   tier {t}", 16, rc.Lightened(.2f), hr);
            Lbl($"speed x{ToolDb.Speed("pickaxe", t):0.#}   ·   harvest level {t}: {ToolDb.Mines("pickaxe", t)}   ·   durability {Durability.Max(probe):0}   ·   rune slots {ToolDb.Slots(probe)}", 12, Dim, hr).VerticalAlignment = VerticalAlignment.Center;
            var kr = new HBoxContainer(); kr.AddThemeConstantOverride("separation", 8); col.AddChild(kr);
            foreach (var kind in ToolDb.Kinds)
            {
                string k = kind; var cost = ToolDb.Cost(kind, t); bool can = CanPay(cost);
                var cell = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; cell.AddThemeConstantOverride("separation", 4); kr.AddChild(cell);
                cell.AddChild(PreviewIcon.Make("tool:" + ToolDb.Model(kind, t), 36, "axe"));
                var cv = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; cv.AddThemeConstantOverride("separation", 0); cell.AddChild(cv);
                var b = Btn("Forge " + ToolDb.KindName(kind), () => { if (ForgeTool(k, tier)) OpenToolForge(); }, true);
                b.AddThemeColorOverride("font_color", can ? UiTheme.Highlight : Dim); b.TooltipText = ToolDb.Name(kind, t) + ": " + BarCostText(cost); cv.AddChild(b);
                var cl = Lbl(string.Join(", ", cost.Select(kv => $"{d.Mats.GetValueOrDefault(kv.Key)}/{kv.Value} {GatherDb.Mat(kv.Key).Name}")), 11, can ? Good : Bad, cv); cl.ClipText = true; cl.CustomMinimumSize = new Vector2(150, 0); cl.TooltipText = cl.Text; cl.MouseFilter = Control.MouseFilterEnum.Pass;
            }
        }
        v.AddChild(Btn("Leave", Close));
    }
}
