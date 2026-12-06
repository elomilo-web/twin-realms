using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Mining mode: what is in the hero's hand (2026-12-05, the owner: "blocks that are placed/used are the ones currently in hand or the tool
/// used"). The build hotbar is the one source: the chosen slot is what is held and what Attack / Heavy do. A tool slot ("tool:&lt;uid&gt;",
/// the tool item in the pack or the Builder's Box) digs with that item's speed, harvest level, durability and runes, tills with a hoe and
/// chops trees; the fishing rod slot ("rod") casts (Fishing.cs); a block or furniture slot places it and digs bare-handed (decided: the hand
/// always shows the slot, so the dig uses the hand too); an empty or blueprint slot is bare hands. (The old tool belt and its Q / Alt
/// selector are gone.) The crosshair on a tree trunk chops it (TreeChop.cs).
/// </summary>
public partial class Player
{
    bool _treeAim; ChopTree? _treeTarget;
    /// <summary>What the hero holds in mining mode: the chosen hotbar slot's tool item (in the pack, or in the Builder's Box while it is in
    /// reach), else bare hands.</summary>
    internal HeldTool Held => SlotKey.StartsWith("tool:") && BuilderBox.ToolUsable(SlotKey) is { } it ? ToolDb.Of(it) : ToolDb.Hand;
    /// <summary>The chosen build hotbar slot's key ("" = empty).</summary>
    internal string SlotKey => Bar[Math.Clamp(_barSel, 0, 8)];
    internal float ToolNameT => _nameT;
    /// <summary>The tree under the crosshair in mining mode (null: none).</summary>
    internal ChopTree? TreeTarget => BuildMode && _treeAim ? _treeTarget : null;

    /// <summary>
    /// The crosshair on a tree trunk nearer than any block within reach: the swing chops the tree (TreeChop.Hit with the held tool's chop
    /// power, once per swing at the moment the blow lands). True when a tree is aimed at (the block dig / place is skipped this frame).
    /// </summary>
    bool TreeInput(float dt, bool dig)
    {
        _treeAim = false; _treeTarget = null;
        if (TreeChop.ById.Count == 0 || ForcedTarget != null || BlockAim.Ray(GetViewport()) is not { } r) return false;
        if (TreeChop.Aim(r.o, r.d, BlockEye, Blocks.F("world.reach", 6f)) is not { } th) return false;
        if (_bTarget != null && (_bHit - r.o).Dot(r.d) < th.dist) return false;   // a block stands in front of the trunk
        _treeAim = true; _treeTarget = th.t; _bHit = th.at;
        HideBlockFx(); _digT = 0;
        if (!dig) { _swingCd = 0; return true; }
        FaceBlockAim();
        _swingCd -= dt;
        if (_swingCd <= 0) { _swingCd = SwingTime; _swingT = SwingTime; _swingSerial++; _swingHit = SwingTime * .45f; }
        if (_swingHit > 0) { _swingHit -= dt; if (_swingHit <= 0) { var hh = Held; TreeChop.Hit(th.t, ToolDb.ChopPower(hh), GlobalPosition, th.at - r.d * .05f); ToolDb.Use(hh, "chop"); } }   // each blow wears the held tool (Tools.cs)
        return true;
    }

    /// <summary>A hoe in hand on soil that can be tilled: the dig tills it instead (seconds, infinity = not this block).</summary>
    float TillTime(BlockArea a, Vector3I b)
    {
        var h = Held; if (h.Kind != "hoe" || ToolDb.Worn(h) || !Farm.CanTill(a, b)) return float.PositiveInfinity;
        return Blocks.F("dig.tillTime", .8f) / Mathf.Max(.1f, ToolDb.SpeedOf(h));   // the hoe's tier x its Efficiency rune (Tools.cs)
    }
}

/// <summary>The mining-mode lines over the build hotbar (BuildHotbar calls it): what the chosen slot puts in the hand, what the aimed block or tree needs.</summary>
public static class ToolHud
{
    static readonly Color Gold = new(.96f, .78f, .36f);
    public static void Draw(Control c, Player p, Font font, int fs, float x0, float y0, float s)
    {
        var held = p.Held; string slot = p.SlotKey;
        // what is held, and how it does on what the crosshair is on
        string what = HeldLine(held, slot);
        string aim = slot == BuilderBox.RodKey ? "" : AimLine(p, held);
        float ny = y0 - s * .32f - fs * 4.6f;   // above the keys line (BuildHotbar: name at y0 - .32 s, keys 1.9 font sizes above it)
        Txt(c, font, new Vector2(0, ny), what, fs + 2, p.ToolNameT > 0 ? Gold : Gold with { A = .85f }, HorizontalAlignment.Center, c.Size.X);
        if (aim != "") Txt(c, font, new Vector2(0, ny + fs * 1.45f), aim, fs, aim.Contains("needs") || aim.Contains("cannot") || aim.Contains("too hard") || aim.Contains("worn out") ? new Color(1f, .62f, .5f) : UiTheme.Dim.Lightened(.35f), HorizontalAlignment.Center, c.Size.X);
    }
    static string HeldLine(HeldTool h, string slot)
    {
        if (h.IsTool) return ToolDb.HeldLine(h);   // tier, speed (runes included), durability (Tools.cs)
        if (slot == BuilderBox.RodKey) return BuilderBox.RodReach ? $"Fishing Rod   ·   {Inputs.KeyOf(Inputs.Attack)} casts into water, strikes and reels" : "Fishing Rod   ·   in the Builder's Box, out of reach";
        if (slot.StartsWith("tool:")) return BuilderBox.NameOf(slot) + "   ·   in the Builder's Box, out of reach: bare hands";
        string n = BuilderBox.NameOf(slot);
        return (n != "" && !BuildLibrary.IsBarKey(slot) ? n + " in hand   ·   digs bare-handed" : "Bare hands") + "   ·   put a pickaxe, axe or shovel on a slot to dig faster";
    }
    static string AimLine(Player p, HeldTool h)
    {
        if (p.TreeTarget is { } tr) return $"Tree   ·   {Mathf.RoundToInt(TreeChop.HpShare(tr) * 100)}%   ·   {ToolDb.ChopPower(h):0.#} a blow (an axe chops best)";
        if (p.BlockTarget is not { } bt || BlockWorld.I?.Area is not { } a) return "";
        byte id = a.Get(bt.b.X, bt.b.Y, bt.b.Z); if (id == 0 || id == 255) return "";
        var def = Blocks.Def(id);
        string why = ToolDb.Why(def, h, Game.D); if (why != "") return why;
        float tm = ToolDb.DigTime(def, h); var (_, _, right) = ToolDb.Power(h, def.Tool);
        string tool = def.Tool == "" ? "any tool" : (right ? "right tool" : "best with a " + ToolDb.KindName(def.Tool).ToLowerInvariant());
        int tier = ToolDb.TierOf(def);   // 2026-12-05 block tiers (docs/MINING.md): what it needs and what it costs the tool
        return $"{def.Name}   ·   {(tier > 0 ? "tier " + tier : "any tier")}   ·   {tool}   ·   {tm:0.0#} s" + (h.Item != null ? $"   ·   -{ToolDb.WearOf(def):0.#} durability" : "");
    }
    static void Txt(Control c, Font f, Vector2 at, string t, int size, Color col, HorizontalAlignment al, float width)
    {
        c.DrawStringOutline(f, at, t, al, width, size, 5, new Color(0, 0, 0, col.A * .9f));
        c.DrawString(f, at, t, al, width, size, col);
    }
}

// (2026-12-05: the tool recipes, the shop's tools and the smith's Forge tools window moved to Tools.cs: tools are pack items now)
