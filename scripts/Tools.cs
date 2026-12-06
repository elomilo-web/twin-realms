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
/// the pack (or the Builder's Box), is held by choosing its build hotbar slot (a click in the pack puts it there) and wears per use (Durability.cs: at 0 it works like bare hands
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
    internal static int NewUid(PlayerStats d) { int u; do u = (int)(GD.Randi() & 0x3fffffff) + 1; while (d.Inv.Any(x => x.Uid == u) || d.Stash.Any(x => x.Uid == u) || (d.BoxTools?.Any(x => x.Uid == u) ?? false)); return u; }
    /// <summary>A new tool item of this kind and tier (full durability, no runes).</summary>
    public static Item Make(PlayerStats d, string kind, int t)
    {
        t = Math.Clamp(t, 1, Tiers(kind));
        return new Item { Slot = "tool", Tool = kind, Tier = t, Uid = NewUid(d), Rar = T(t).Rar, Lvl = t, Name = Name(kind, t) };
    }
    /// <summary>Puts a new tool in the Builder's Box (2026-12-06: tools live there, not in the pack) and returns it.</summary>
    public static Item Give(PlayerStats d, string kind, int t) { var it = Make(d, kind, t); (d.BoxTools ??= new()).Add(it); return it; }
    /// <summary>The hero's tools: the Builder's Box tool inventory (and any still in the pack until the next sweep, BuilderBox.SweepTools).</summary>
    static IEnumerable<Item> Owned(PlayerStats d) => (d.BoxTools ?? new()).Concat(d.Inv.Where(x => x.Tool != null));
    /// <summary>A tool of this kind at this tier or better, not worn out, is in the pack.</summary>
    public static bool Owns(PlayerStats d, string kind, int t) => Owned(d).Any(x => x.Tool == kind && x.Tier >= t && !Durability.Broken(x));
    /// <summary>The best tool of a kind in the pack (whole ones first), or null.</summary>
    public static Item? Best(PlayerStats d, string kind) => Owned(d).Where(x => x.Tool == kind).OrderBy(x => Durability.Broken(x) ? 1 : 0).ThenByDescending(x => x.Tier).ThenByDescending(Durability.Frac).FirstOrDefault();
    /// <summary>A click on a tool in the pack (2026-12-05): it goes on the build hotbar (the chosen slot, or the slot that has it); choosing
    /// that slot in build mode puts it in the hand. There is no separate tool selector any more.</summary>
    public static void Hold(PlayerStats d, Item it)
    {
        if (it.Tool == null) return; if (Durability.Broken(it)) { Break(it); return; } if (it.Uid == 0) it.Uid = NewUid(d);
        int at = Player.Instance?.BarAssign(BuilderBox.ToolKey(it)) ?? 0; Sfx.Play("click", .5f, 1.25f);
        string where = at > 0 ? $"on build slot {at}: choose that slot in build mode ({Inputs.KeyOf(Inputs.BuildMode)}) to hold it" : "not on the build hotbar";
        Ui.Note($"{it.Name} is {where}", UiTheme.Highlight);
    }
    /// <summary>A new tool (forged, bought): onto an empty build hotbar slot if there is one.</summary>
    public static void ToBar(Item it) { if (it.Tool != null) Player.Instance?.BarAddTool(BuilderBox.ToolKey(it)); }

    /// <summary>
    /// Once per hero (PlayerStats.ToolsVer): the tools of before 2026-12-05 (owned tiers, PlayerStats.Pick / Tools) become pack items, the
    /// best of each kind (data/tools.json migrate maps the old tiers); a new hero gets the wooden pickaxe, axe, shovel and hoe.
    /// </summary>
    public static void Ensure(PlayerStats d)
    {
        PurgeBroken(d);   // 2026-12-05: worn-out tools of older saves break now (nothing at 0 durability is ever held)
        BuilderBox.SweepTools(d, false);   // 2026-12-06: tools (and the rod) in the pack or storage of older saves move into the Builder's Box
        if (d.ToolsVer >= 1) return; Load(); d.ToolsVer = 1;
        if (Owned(d).Any()) return;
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
    /// <summary>A held tool item at 0 durability: it works like bare hands (since 2026-12-05 such a tool breaks and is gone: <see cref="Break"/>; kept as a guard).</summary>
    public static bool Worn(HeldTool h) => h.IsTool && h.Item != null && Durability.Broken(h.Item);

    /// <summary>
    /// A tool item at 0 durability breaks (2026-12-05, the owner: "zero durability tools break and are deleted"): it leaves the pack, the
    /// stash, the Builder's Box and the build hotbar, with a note and a sound. Durability.Wear calls it the moment a tool reaches 0;
    /// <see cref="PurgeBroken"/> clears worn-out tools of older saves, so no 0-durability tool is ever held.
    /// </summary>
    public static void Break(Item it, bool quiet = false)
    {
        var d = Game.D; if (d == null || it.Tool == null) return;
        d.Inv.Remove(it); d.Stash.Remove(it); d.BoxTools?.Remove(it);
        string key = "tool:" + it.Uid; if (d.BuildBar is { } bar) for (int i = 0; i < bar.Count; i++) if (bar[i] == key) bar[i] = "";
        if (!quiet) { Ui.Note($"Your {it.Name} broke", new Color(1f, .45f, .35f)); Sfx.Play("wood_hit", 1f, .55f); Sfx.Play("block", .7f, .6f); }
        Game.Notify();
    }
    /// <summary>Saves from before tools broke: a tool already at 0 durability breaks now (Ensure, on load).</summary>
    public static void PurgeBroken(PlayerStats d)
    {
        foreach (var it in d.Inv.Concat(d.Stash).Concat(d.BoxTools ?? new()).Where(x => x.Tool != null && Durability.Broken(x)).ToList()) Break(it);
    }

    // ---------------------------------------------------------------- block tiers (2026-12-05, docs/MINING.md)
    // the owner: "some blocks cost more durability to mine and higher grade block must have higher tier tool or else no yield and very long
    // gather times". Every block has a tier (0 = bare hands .. 7 = adamant, data/tools.json tiers) and a wear cost per block dug.
    /// <summary>The highest tier of a kind whose harvest hardness stays at or under 'hard' (0 = none): what a weapon counts as.</summary>
    static int TierAt(string kind, float hard) { int best = 0; for (int t = 1; t <= Tiers(kind); t++) if (MaxHard(kind, t) <= hard + .001f) best = t; return best; }
    /// <summary>
    /// A block's mining tier: its data "tier", else 0 for soft blocks (hardness at or under dig.handMaxHardness), blocks of no tool and
    /// non-gated blocks the first tier already covers (logs, planks, dirt: bare hands still gather them), else the weakest tier of its
    /// tool kind whose maxHardness reaches its hardness (one above the best tier when none does).
    /// </summary>
    public static int TierOf(BlockDef b)
    {
        if (!b.Breakable) return 0; if (b.Tier >= 0) return b.Tier;
        if (b.Tool == "" || b.Hardness <= HandMax) return 0;
        int n = Needed(b.Tool, b.Hardness);
        if (!Gated(b.Tool) && n == 1) return 0;
        return n == 0 ? Tiers(b.Tool) + 1 : n;
    }
    /// <summary>The tier what is held counts as on a block of tool kind 'tool': a whole tool of that kind its own tier, a weapon that works
    /// as that kind (dig.weaponTools) the tier its weaponMaxHardness reaches, anything else (bare hands, a wrong tool, an item) 0.</summary>
    public static int TierFor(HeldTool h, string tool)
    {
        if (tool == "") return 0;
        if (h.IsTool) return !Worn(h) && h.Kind == tool ? h.Tier : 0;
        if (h.IsWeapon && WeaponSpeed(h.Wt, tool) > 0) return TierAt(tool, F("dig.weaponMaxHardness", 4f));
        return 0;
    }
    /// <summary>The block gives its drop when dug with what is held: the held tier reaches the block's tier.</summary>
    public static bool Yields(BlockDef b, HeldTool h) => TierFor(h, b.Tool) >= TierOf(b);
    /// <summary>Tool durability one dug block costs: its data "wear", else dig.wearByTier[its tier] (x data/tools.json wear.dig).</summary>
    public static float WearOf(BlockDef b)
    {
        if (b.Wear >= 0) return b.Wear;
        int t = TierOf(b);
        if (Blocks.Node("dig.wearByTier") is { ValueKind: JsonValueKind.Array } a && a.GetArrayLength() > 0) return a[Math.Clamp(t, 0, a.GetArrayLength() - 1)].GetSingle();
        return 1f + t * .5f;
    }
    /// <summary>The tool a block needs for its yield, by name ("Iron Pickaxe"), or "" when bare hands do.</summary>
    public static string NeedName(BlockDef b) { int t = TierOf(b); return t <= 0 || b.Tool == "" ? "" : t > Tiers(b.Tool) ? "a better " + KindName(b.Tool).ToLowerInvariant() + " than any forged yet" : Name(b.Tool, t); }
    static string AnA(string s) => s.StartsWith("a ") ? s : s.Length > 0 && "AEIOUaeiou".Contains(s[0]) ? "an " + s : "a " + s;
    /// <summary>The cue while aiming at a block the held thing is below the tier of ("" = it yields).</summary>
    public static string UnderCue(BlockDef b, HeldTool h) => !b.Breakable || Yields(b, h) ? "" : $"{b.Name} needs {AnA(NeedName(b).ToLowerInvariant())} or better   ·   dug with this it yields nothing (x{F("dig.underTierTimeMul", 6f):0.#} slower)";
    static ulong _noYieldMs;
    /// <summary>True while ToolDb.Dig breaks a block the held thing is below the tier of: BlockFx.Dig drops nothing.</summary>
    public static bool NoYield { get; private set; }

    // (2026-12-05: the tool belt and its selector are gone: what is held is the chosen build hotbar slot, Player.Held in PlayerTools.cs)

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
    /// <summary>Seconds to break a block with what is held; infinity = it cannot (unbreakable). Below the block's tier (2026-12-05) it still
    /// breaks, dig.underTierTimeMul times slower, and yields nothing (<see cref="Yields"/>); before, it could not be broken at all.</summary>
    public static float DigTime(BlockDef b, HeldTool h)
    {
        if (!b.Breakable) return float.PositiveInfinity;
        var (sp, _, _) = Power(h, b.Tool);
        float t = Mathf.Max(.05f, b.Hardness / Mathf.Max(.05f, sp) * F("dig.sizeTimeMul", 1f));
        return Yields(b, h) ? t : t * F("dig.underTierTimeMul", 6f);
    }
    /// <summary>The weakest tier of a kind that breaks this hardness (0 = none): its harvest level.</summary>
    public static int Needed(string kind, float hardness) { for (int t = 1; t <= Tiers(kind); t++) if (MaxHard(kind, t) >= hardness) return t; return 0; }
    /// <summary>Why a block cannot be broken with what is held ("" = it can).</summary>
    public static string Why(BlockDef b, HeldTool h, PlayerStats d)
    {
        if (!b.Breakable) return b.Name + " cannot be broken";
        if (Yields(b, h)) return "";
        int t = TierOf(b);
        // a tool in the pack that can do it: say so (and how to switch)
        if (Owned(d).FirstOrDefault(x => x.Tool == b.Tool && !Durability.Broken(x) && x.Tier >= t) is { } own)
            return $"{b.Name} needs {AnA(NeedName(b).ToLowerInvariant())} or better: choose your {own.Name} on the build hotbar (this yields nothing)";
        return UnderCue(b, h);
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
    /// <param name="mul">the work's own cost: a dug block's <see cref="WearOf"/> (stone more than dirt, ore more again).</param>
    public static void Use(HeldTool h, string what, float mul = 1f) { if (h.IsTool && h.Item is { } it && !Durability.Broken(it)) Durability.Wear(it, W(what) * mul); }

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
        var it = h.IsTool ? h.Item : null; bool yields = Yields(def, h), right = it != null && h.Kind == def.Tool && !Worn(h) && yields;
        _silk = right && Inscriptions.Key(it, "silk") > 0; NoYield = !yields;
        bool dug; try { dug = BlockFx.Dig(b.X, b.Y, b.Z); } finally { _silk = false; NoYield = false; }
        if (!dug) return false;
        if (!yields && Time.GetTicksMsec() - _noYieldMs > 4000) { _noYieldMs = Time.GetTicksMsec(); Ui.Note($"Nothing gathered: {def.Name} needs {AnA(NeedName(def).ToLowerInvariant())} or better", new Color(1f, .62f, .5f)); }
        if (h.IsTool) Use(h, "dig", WearOf(def));   // may break the tool (Durability.Wear -> Break)
        if (!right || it == null || Durability.Broken(it)) return true;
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
                    if (Durability.Broken(it) || !Yields(def, h)) { q.Clear(); done = vein; break; }
                    _silk = Inscriptions.Key(it, "silk") > 0; bool ok; try { ok = BlockFx.Dig(n.X, n.Y, n.Z); } finally { _silk = false; }
                    if (!ok) continue;
                    done++; q.Enqueue(n); Use(h, "vein", WearOf(def)); p.MinedBlock(n, def); Fortune(it, def, n);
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
        int slot = Game.D?.BuildBar?.IndexOf("tool:" + it.Uid) ?? -1;
        l.Add((slot >= 0 ? $"On build slot {slot + 1}: choose it in build mode to hold it" : "Kept in the Builder's Box: right-click it there to put it on the build hotbar", 12, slot >= 0 ? UiTheme.Highlight : UiTheme.Dim));
        return l;
    }
    /// <summary>The mining-mode HUD line for what is held (ToolHud).</summary>
    public static string HeldLine(HeldTool h)
    {
        string dur = h.Item is { } it && Durability.Has(it) ? $"   ·   {Mathf.RoundToInt(Durability.Frac(it) * 100)}% durability (breaks at 0)" : "";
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
    /// <summary>Makes a tool: pays, puts it in the Builder's Box and on the build hotbar. False (nothing paid) when the materials are short.</summary>
    static bool ForgeTool(string kind, int t)
    {
        var d = Game.D; var cost = ToolDb.Cost(kind, t);
        if (!CanPay(cost)) { Note("Not enough materials: " + BarCostText(cost), new Color(1, .5f, .5f)); Sfx.UiError(); return false; }
        Pay(cost); var it = ToolDb.Give(d, kind, t); ToolDb.ToBar(it); LifeSkills.Award("smithing", 2 + 2 * t);
        Note($"Forged a {it.Name}: it is in the Builder's Box (right-click it there to put it on a build hotbar slot)", UiTheme.Highlight); Sfx.Play("hit"); Sfx.Play("level"); Game.Notify(); return true;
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
                    Group = "Tools   kept in the Builder's Box: put them on the build hotbar to use them; better tiers are forged at a smith", Title = ToolDb.Name(kind, ti), Hand = ToolDb.ByHand(ti),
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
                    d.Gold -= c; var it = ToolDb.Give(d, k, tier); ToolDb.ToBar(it); Traded(); Sfx.Play("coin"); Note($"You bought a {nm}: it is in the Builder's Box.", Gold); Game.Notify(); OpenShop(tab);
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
        CraftHint(top, "Tools live in the Builder's Box: the better the metal, the faster they dig, the harder the ore they mine and the longer they last. Worn tools are repaired here too.", 13).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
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
