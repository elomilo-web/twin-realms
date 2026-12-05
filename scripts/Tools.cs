using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// What the hero holds in mining mode (PlayerStats.HeldTool resolved): a tool (Kind + Tier), a weapon (Wt, the equipped one or one from the pack:
/// Item) or bare hands (neither). Key is the belt key it came from ("pickaxe:3", "axe:1", "hand", "wpn", "item:&lt;name&gt;").
/// </summary>
public readonly record struct HeldTool(string Key, string Name, string Kind, int Tier, string Wt, Item? Item)
{
    public bool IsTool => Kind != "";
    public bool IsWeapon => Wt != "" && Wt != "unarmed";
}

/// <summary>
/// Tools and toughness (data/blocks.json "dig"; 2026-12-04, the owner: "switch the mining tools ... different items should have different
/// toughness, right tool makes it easier to gather, add variants of mining tools"). Four kinds (pickaxe, axe, shovel, hoe), each with tiers
/// (wood, stone, iron, runed, gilded) in dig.&lt;kind&gt;s.tiers: speed, maxHardness, model, recipes, price. The first tier of each kind is the
/// hero's from the start; the rest are crafted (Crafting > Blocks, group Tools) or bought (the shop). Weapons count as tools at their
/// dig.weaponTools speed. One rule for blocks, gather nodes (data/gather.json "tool"/"hardness") and trees (TreeChop.cs).
/// </summary>
public static class ToolDb
{
    public static readonly string[] Kinds = { "pickaxe", "axe", "shovel", "hoe" };
    public static string KindName(string k) => k switch { "pickaxe" => "Pickaxe", "axe" => "Axe", "shovel" => "Shovel", "hoe" => "Hoe", _ => k };
    static float F(string path, float d) => Blocks.F(path, d);

    // ---------------------------------------------------------------- the tiers (data/blocks.json dig.<kind>s.tiers)
    public static int Tiers(string kind) => Blocks.Node("dig." + kind + "s.tiers") is { ValueKind: JsonValueKind.Array } a ? a.GetArrayLength() : 0;
    public static JsonElement? Tier(string kind, int t)
    {
        if (Blocks.Node("dig." + kind + "s.tiers") is not { ValueKind: JsonValueKind.Array } a || t < 1 || t > a.GetArrayLength()) return null;
        return a[t - 1];
    }
    public static string Name(string kind, int t) => Tier(kind, t) is { } e ? JsonUtil.S(e, "n", KindName(kind)) : KindName(kind);
    public static string Model(string kind, int t) => Tier(kind, t) is { } e ? JsonUtil.S(e, "model") : "";
    public static float Speed(string kind, int t) => Tier(kind, t) is { } e ? JsonUtil.F(e, "speed", 2f) : 1f;
    public static float MaxHard(string kind, int t) => Tier(kind, t) is { } e ? JsonUtil.F(e, "maxHardness", 2.5f) : HandMax;
    /// <summary>The tier that must be owned before this one can be made or bought (default: the one before).</summary>
    public static int After(string kind, int t) => Tier(kind, t) is { } e ? (int)JsonUtil.F(e, "after", t - 1) : t - 1;
    /// <summary>On the pickaxe's main line (no "after"): PlayerStats.Pick counts it.</summary>
    static bool MainLine(string kind, int t) => Tier(kind, t) is { } e && !e.TryGetProperty("after", out _);
    public static int Price(string kind, int t) => Tier(kind, t) is { } e ? (int)JsonUtil.F(e, "price") : 0;

    public static bool Owns(PlayerStats d, string kind, int t)
    {
        if (t < 1 || t > Tiers(kind)) return false;
        if (t == 1) return true;
        if (kind == "pickaxe" && t <= d.Pick && MainLine(kind, t)) return true;
        return d.Tools != null && d.Tools.Contains(kind + ":" + t);
    }
    public static void Give(PlayerStats d, string kind, int t)
    {
        d.Tools ??= new(); string k = kind + ":" + t; if (!d.Tools.Contains(k)) d.Tools.Add(k);
        if (kind == "pickaxe" && MainLine(kind, t)) d.Pick = Math.Max(d.Pick, t);
    }
    /// <summary>Whether a tier can be made or bought now: not owned, its "after" tier owned.</summary>
    public static bool Unlocked(PlayerStats d, string kind, int t) => t > 1 && !Owns(d, kind, t) && Owns(d, kind, Math.Max(1, After(kind, t)));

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
    public static HeldTool Tool(string kind, int t) => new(kind + ":" + t, Name(kind, t), kind, t, "", null);
    public static HeldTool Weapon(string wt, Item? it = null, string key = "wpn") => wt is "" or "unarmed" ? Hand : new(key, it?.Name ?? Weapons.Get(wt).Name, "", 0, wt, it);

    /// <summary>The belt the hero switches through in mining mode: bare hands, every tool tier owned, the equipped weapon, other weapons in the pack.</summary>
    public static List<string> Belt(PlayerStats d)
    {
        var l = new List<string> { "hand" };
        foreach (var k in Kinds) for (int t = 1; t <= Tiers(k); t++) if (Owns(d, k, t)) l.Add(k + ":" + t);
        if (d.Weapon is { Wt: { } w } && w != "unarmed") l.Add("wpn");
        var seen = new HashSet<string>(); if (d.Weapon != null) seen.Add(d.Weapon.Name);
        foreach (var it in d.Inv) if (it.Slot == "weapon" && it.Wt is { } iw && iw != "unarmed" && seen.Add(it.Name) && seen.Count <= 7) l.Add("item:" + it.Name);
        return l;
    }
    /// <summary>The belt key for what is held now ("" = the best pickaxe on the main line, as before 2026-12-04).</summary>
    public static string KeyOf(PlayerStats d) => Resolve(d, d.HeldTool ?? "").Key;
    public static HeldTool Resolve(PlayerStats d, string key)
    {
        HeldTool BestPick() => Tool("pickaxe", Math.Clamp(d.Pick, 1, Math.Max(1, Tiers("pickaxe"))));
        if (key == "hand") return Hand;
        if (key == "wpn") return d.Weapon is { } w && w.Wt is { } wt ? Weapon(wt, w) : Hand;
        if (key.StartsWith("item:"))
        {
            string n = key[5..]; var it = d.Inv.FirstOrDefault(x => x.Slot == "weapon" && x.Name == n && x.Wt != null);
            if (it == null && d.Weapon is { } ew && ew.Name == n) it = ew;
            return it != null ? Weapon(it.Wt!, it, key) : BestPick();
        }
        int c = key.IndexOf(':');
        if (c > 0 && int.TryParse(key[(c + 1)..], out int t) && Kinds.Contains(key[..c]) && Owns(d, key[..c], t)) return Tool(key[..c], t);
        return BestPick();
    }

    // ---------------------------------------------------------------- toughness
    /// <summary>How fast the held thing works a block (or node) of tool kind 'tool', the hardest it can break, and whether it is the right tool.</summary>
    public static (float speed, float maxHard, bool right) Power(HeldTool h, string tool)
    {
        if (h.IsTool)
            return h.Kind == tool && tool != "" ? (Speed(h.Kind, h.Tier), MaxHard(h.Kind, h.Tier), true) : (F("dig.wrongToolSpeed", 1f), HandMax, false);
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
    /// <summary>The weakest tier of a kind that breaks this hardness (0 = none).</summary>
    public static int Needed(string kind, float hardness) { for (int t = 1; t <= Tiers(kind); t++) if (MaxHard(kind, t) >= hardness && MainLine(kind, t)) return t; for (int t = 1; t <= Tiers(kind); t++) if (MaxHard(kind, t) >= hardness) return t; return 0; }
    /// <summary>Why a block cannot be broken with what is held ("" = it can).</summary>
    public static string Why(BlockDef b, HeldTool h, PlayerStats d)
    {
        if (!b.Breakable) return b.Name + " cannot be broken";
        if (!float.IsInfinity(DigTime(b, h))) return "";
        int t = Needed(b.Tool, b.Hardness); if (t == 0) return b.Name + " is too hard for any " + KindName(b.Tool).ToLowerInvariant();
        string need = Name(b.Tool, t);
        // an owned tool that can do it: say so (and how to switch)
        for (int k = 1; k <= Tiers(b.Tool); k++) if (Owns(d, b.Tool, k) && MaxHard(b.Tool, k) >= b.Hardness) return $"{b.Name} needs a {KindName(b.Tool).ToLowerInvariant()}: hold your {Name(b.Tool, k)} (Q / Alt+wheel switch)";
        return $"{b.Name} needs a {need} or better";
    }

    /// <summary>
    /// A gather node's time multiplier (data/gather.json "tool" / "hardness"): toolRef / the best speed the hero has for it (owned tools of that
    /// kind, the equipped weapon, bare hands), infinity when nothing they have is hard enough. Nodes without a tool: 1.
    /// </summary>
    public static float GatherMul(PlayerStats d, string tool, float hardness, out string need)
    {
        need = ""; if (tool == "") return 1f;
        float best = hardness <= HandMax ? F("dig.handSpeed", 1f) : 0f;
        for (int t = 1; t <= Tiers(tool); t++) if (Owns(d, tool, t) && MaxHard(tool, t) >= hardness) best = Mathf.Max(best, Speed(tool, t));
        if (d.Weapon?.Wt is { } wt && WeaponSpeed(wt, tool) > 0 && F("dig.weaponMaxHardness", 4f) >= hardness) best = Mathf.Max(best, WeaponSpeed(wt, tool));
        if (best <= 0) { int n = Needed(tool, hardness); need = n > 0 ? Name(tool, n) : KindName(tool); return float.PositiveInfinity; }
        float rf = 2f; GatherDb.Load(); rf = GatherDb.ToolRef;
        return rf / best;
    }

    /// <summary>A blow at a tree: an axe's speed, a weapon's axe speed (else trees.weaponPower), anything else bare-hand power (data/gather.json trees).</summary>
    public static float ChopPower(HeldTool h)
    {
        if (h.IsTool) return h.Kind == "axe" ? Speed("axe", h.Tier) : TreeChop.Cfg("handPower", 1f);
        if (h.IsWeapon) { float s = WeaponSpeed(h.Wt, "axe"); return s > 0 ? s : TreeChop.Cfg("weaponPower", .6f); }
        return TreeChop.Cfg("handPower", 1f);
    }

    // ---------------------------------------------------------------- the held model (Avatar.ShowTool)
    /// <summary>
    /// What Avatar.ShowTool gets for the held thing: a "code:" tool built here (KayKit tool models, bare hands = nothing in the hand, a pack
    /// weapon), a kit model name, or null for the equipped weapon (the avatar's own weapon shows).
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
        string m = h.IsTool ? Model(h.Kind, h.Tier) : "";
        if (m == "") return h.IsTool ? Blocks.PickModel(Math.Max(1, h.Tier)) : null;
        if (!m.StartsWith("kk_made/")) return m;   // an old kit model (assets/models/kit/weapons)
        string key = "code:" + m;
        Avatar.CodeTools.TryAdd(key, () => KkTool(m));
        return key;
    }
    /// <summary>A KayKit tool model (grip at the origin, haft along +Y) turned to point -Z like the kit models (Weapons.BuildKit).</summary>
    static Node3D KkTool(string model)
    {
        var root = new Node3D { Name = "Tool_" + model.Replace('/', '_') };
        if (Kit.Get(model) is { } p)
        {
            var turn = new Node3D { Rotation = new Vector3(-Mathf.Pi / 2, 0, 0) }; root.AddChild(turn);
            turn.AddChild(new MeshInstance3D { Mesh = p.Mesh, Transform = p.Xf });
        }
        return root;
    }
}
