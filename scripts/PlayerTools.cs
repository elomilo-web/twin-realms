using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Mining mode: what is in the hero's hand (2026-12-04, the owner: "there is no way to change items when mining tool is out ... in mining
/// mode you can switch the mining tools you are using like to an axe, to chop tree"). The tool belt (ToolDb.Belt: bare hands, every tool
/// tier owned, the equipped weapon, other weapons in the pack) is switched with Q (the release-lock key, next), Alt + mouse wheel, Alt + 1-9
/// and the D-pad up / down; the number keys and the wheel alone still choose the block to place. What is held sets the dig speed and what
/// can be broken (ToolDb.DigTime), a hoe tills soil with the attack, and the crosshair on a tree trunk chops it (TreeChop.cs).
/// </summary>
public partial class Player
{
    float _toolNameT; string _toolShown = ""; bool _treeAim; ChopTree? _treeTarget;
    /// <summary>What the hero holds in mining mode.</summary>
    internal HeldTool Held => ToolDb.Resolve(Game.D, Game.D.HeldTool ?? "");
    internal float ToolNameT => _toolNameT;
    /// <summary>The tree under the crosshair in mining mode (null: none).</summary>
    internal ChopTree? TreeTarget => BuildMode && _treeAim ? _treeTarget : null;

    void ToolBeltInput(bool captured, float dt)
    {
        _toolNameT = Mathf.Max(0, _toolNameT - dt);
        string k = ToolDb.KeyOf(Game.D); if (k != _toolShown) { if (_toolShown != "") _toolNameT = 2.5f; _toolShown = k; }
        if (!captured) return;
        if (Input.IsActionJustPressed(Inputs.Unlock)) CycleTool(1);
        if (InputMap.HasAction("ui_up") && Input.IsActionJustPressed("ui_up")) CycleTool(-1);   // D-pad (left / right choose the block)
        if (InputMap.HasAction("ui_down") && Input.IsActionJustPressed("ui_down")) CycleTool(1);
    }
    /// <summary>Alt + wheel, Q, the D-pad: the next thing on the tool belt.</summary>
    public void CycleTool(int dir)
    {
        var belt = ToolDb.Belt(Game.D); if (belt.Count == 0) return;
        int i = belt.IndexOf(ToolDb.KeyOf(Game.D)); if (i < 0) i = 0; else i = ((i + dir) % belt.Count + belt.Count) % belt.Count;
        SetHeld(belt[i]);
    }
    /// <summary>Alt + 1-9: belt slot i.</summary>
    void SelectTool(int i) { var belt = ToolDb.Belt(Game.D); if (i >= 0 && i < belt.Count) SetHeld(belt[i]); }
    void SetHeld(string key)
    {
        if (Game.D.HeldTool == key) return;
        Game.D.HeldTool = key; _toolNameT = 2.5f; _toolShown = ToolDb.KeyOf(Game.D); _digT = 0; _swingCd = 0;
        Sfx.Play("click", .5f, 1.25f);
    }
    static bool AltHeld => Input.IsKeyPressed(Key.Alt);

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

/// <summary>The mining-mode tool belt drawn over the block hotbar (BuildHotbar calls it): what is held, the belt, what the aimed block or tree needs.</summary>
public static class ToolHud
{
    static readonly Color Gold = new(.96f, .78f, .36f);
    public static void Draw(Control c, Player p, Font font, int fs, float x0, float y0, float s)
    {
        var d = Game.D; var belt = ToolDb.Belt(d); var held = p.Held; int cur = Math.Max(0, belt.IndexOf(held.Key));
        // the belt: a column of names left of the block bar, the held one gold; at most 9 around the held one
        float w = Mathf.Clamp(s * 2.9f, 130, 230), rh = Mathf.Max(18, fs + 7), bx = x0 - w - s * .55f;
        int first = Math.Clamp(cur - 4, 0, Math.Max(0, belt.Count - 9)), last = Math.Min(belt.Count, first + 9);
        float by = y0 + s - (last - first) * rh;
        for (int i = first; i < last; i++)
        {
            var key = belt[i]; var t = ToolDb.Resolve(d, key); bool on = i == cur;
            var r = new Rect2(bx, by + (i - first) * rh, w, rh - 2);
            c.DrawRect(r, UiTheme.Panel with { A = on ? .88f : .62f }); c.DrawRect(r, on ? Gold : UiTheme.AccentSoft with { A = .6f }, false, on ? 2f : 1f);
            string label = (i < 9 ? $"{i + 1} " : "  ") + Short(t);
            Txt(c, font, new Vector2(r.Position.X + 6, r.End.Y - 5), label, Mathf.Max(10, fs - 1), on ? Gold : UiTheme.Dim.Lightened(.3f), HorizontalAlignment.Left, w - 8);
        }
        Txt(c, font, new Vector2(bx, by - 6), "Alt+1-9 / Alt+wheel / Q", Mathf.Max(9, fs - 3), UiTheme.Dim, HorizontalAlignment.Left, w);
        // what is held, and how it does on what the crosshair is on
        string what = HeldLine(held);
        string aim = AimLine(p, held);
        float ny = y0 - s * .32f - fs * 4.6f;   // above the keys line (BuildHotbar: name at y0 - .32 s, keys 1.9 font sizes above it)
        Txt(c, font, new Vector2(0, ny), what, fs + 2, p.ToolNameT > 0 ? Gold : Gold with { A = .85f }, HorizontalAlignment.Center, c.Size.X);
        if (aim != "") Txt(c, font, new Vector2(0, ny + fs * 1.45f), aim, fs, aim.Contains("needs") || aim.Contains("cannot") || aim.Contains("too hard") ? new Color(1f, .62f, .5f) : UiTheme.Dim.Lightened(.35f), HorizontalAlignment.Center, c.Size.X);
    }
    static string Short(HeldTool t) => t.Key == "hand" ? "Bare hands" : t.Key == "wpn" ? t.Name + " (worn)" : t.Name;
    static string HeldLine(HeldTool h)
    {
        if (h.IsTool) return ToolDb.HeldLine(h);   // tier, speed (runes included), durability (Tools.cs)
        if (h.IsWeapon)
        {
            var uses = ToolDb.Kinds.Select(k => (k, s: ToolDb.WeaponSpeed(h.Wt, k))).Where(x => x.s > 0).Select(x => $"{ToolDb.KindName(x.k).ToLowerInvariant()} x{x.s:0.#}").ToList();
            return $"{h.Name}   ·   weapon as a tool: " + (uses.Count > 0 ? string.Join(", ", uses) : "digs like bare hands");
        }
        return "Bare hands   ·   digs soft blocks slowly";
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
        return $"{def.Name}   ·   hardness {def.Hardness:0.#}   ·   {tool}   ·   {tm:0.0#} s";
    }
    static void Txt(Control c, Font f, Vector2 at, string t, int size, Color col, HorizontalAlignment al, float width)
    {
        c.DrawStringOutline(f, at, t, al, width, size, 5, new Color(0, 0, 0, col.A * .9f));
        c.DrawString(f, at, t, al, width, size, col);
    }
}

// (2026-12-05: the tool recipes, the shop's tools and the smith's Forge tools window moved to Tools.cs: tools are pack items now)
