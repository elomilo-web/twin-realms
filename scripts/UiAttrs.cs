using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// A-14: the data-driven attributes (Wisdom, Agility, Luck, Endurance; data/stats.json "attributes") in the Character window:
/// a compact two-column grid under the four classic attribute rows, each cell with its value, a tooltip (what a point gives) and a
/// +1 button while attribute points are unspent (Shift+click spends up to 5).
/// </summary>
public partial class Ui
{
    /// <summary>What this hero's race and class start an attribute at (5 + their bonuses).</summary>
    static int BaseAttr(PlayerStats d, string id) => StatPipeline.AttrBase + Classes.Get(d.Class).Attr.GetValueOrDefault(id) + Races.Get(d.Race).Attr.GetValueOrDefault(id);

    void ExtraAttrRows(Control mid)
    {
        var d = Game.D; var attrs = StatPipeline.Attrs; if (attrs.Count == 0) return;
        var g = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; g.AddThemeConstantOverride("h_separation", 4); g.AddThemeConstantOverride("v_separation", 4); mid.AddChild(g);
        foreach (var a0 in attrs)
        {
            var a = a0; int val = d.AttrOf(a.Id);
            string per = string.Join(", ", a.Keys.Select(kv => TreeDb.StatText(kv.Key, kv.Value)));
            var pc = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, TooltipText = $"{a.Name}: {a.Desc}\nEach point past {StatPipeline.AttrBase}: {per}" + (d.AttrPts > 0 ? "\nShift+click +1 to spend up to 5 points" : "") };
            pc.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(.03f, .025f, .02f, .7f), a.Col with { A = .45f }, 1, 8, 3, 0)); g.AddChild(pc);
            var h = new HBoxContainer(); h.AddThemeConstantOverride("separation", 6); pc.AddChild(h);
            var ic = new Control { CustomMinimumSize = new Vector2(22, 22), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, MouseFilter = Control.MouseFilterEnum.Ignore }; string icon = a.Icon;
            ic.Draw += () => Icons.Draw(ic, icon, new Vector2(11, 11), 20); h.AddChild(ic);
            var nl = Lbl(a.Name, 14, a.Col.Lightened(.3f), h); nl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;   // (no ClipText: the name keeps its full width; "Endurance" was cut to 55 px)
            var vl = Lbl(val.ToString(), 18, Colors.White, h); vl.CustomMinimumSize = new Vector2(26, 0); vl.HorizontalAlignment = HorizontalAlignment.Right;
            if (d.AttrPts < 1) continue;
            var b = Btn("+1", () =>
            {
                int n = Math.Min(Input.IsKeyPressed(Key.Shift) ? 5 : 1, d.AttrPts); if (n <= 0) return;
                d.AttrPts -= n; d.AddAttr(a.Id, n); Game.Notify();
            }, true);
            b.CustomMinimumSize = new Vector2(34, 0); b.AddThemeColorOverride("font_color", UiTheme.Highlight); h.AddChild(b);
        }
    }

    /// <summary>The Character window's Reset: the data attributes go back to what the race and class start with; returns the points freed.</summary>
    static int ResetExtraAttrs(PlayerStats d)
    {
        int back = 0;
        foreach (var a in StatPipeline.Attrs)
        {
            int cur = d.AttrOf(a.Id), b0 = BaseAttr(d, a.Id); if (cur <= b0) continue;
            back += cur - b0; d.AddAttr(a.Id, b0 - cur);
        }
        return back;
    }

    // ---- the Character window's combat numbers (2026-12-05 stat math audit, DamageMath.cs): what a stat turns into, and how, on hover
    /// <summary>Weapon hit as a range ("11-13"): the pipeline's hit x the type bonus, +-10% (the swing's random spread).</summary>
    static string CombatHitRange(PlayerStats d) { float h = DamageMath.Hit(d); return $"{h * .9f:0}-{h * 1.1f:0}"; }
    /// <summary>Armor with the share of physical damage it stops from foes of the hero's level: "12 (-35%)".</summary>
    // (2026-12-06: the bracket says what it is: "0% (-35%)" on a resistance read like a penalty, not the damage cut it is)
    static string CombatArmor(PlayerStats d) => $"{d.Defense()} (-{DamageMath.ArmorCut(d.Defense(), d.Level) * 100:0}% dmg)";
    static string CombatMr(PlayerStats d) { float mr = DamageMath.HeroMagicResist(d); return $"{mr:0} (-{DamageMath.ArmorCut(mr, d.Level) * 100:0}% dmg)"; }
    /// <summary>A resistance with the whole cut of that damage type (magic resist, then the resistance): "15% (-38%)".</summary>
    static string CombatRes(PlayerStats d, string type) => $"{Mathf.Clamp(StatPipeline.Key("res_" + type), -100, 75):0.#}% (-{(1 - DamageMath.HeroTakenMul(d, type, d.Level)) * 100:0}% dmg)";
    /// <summary>The hover text of a Character window row: the formula in words with this hero's numbers, and the stat pipeline's steps.</summary>
    static string CombatTip(PlayerStats d, string row)
    {
        string id = row switch
        {
            "Weapon hit" => "wpnDmg", "Weapon DPS" => "dps", "Spell power" => "spellPow", "Crit chance" => "critChance", "Crit damage" => "critMult",
            "Attack speed" => "atkSpeed", "Health" => "maxHp", "Armor" => "defense", "Magic resist" => "mr", _ => ""
        };
        if (id == "" && row is "Fire" or "Frost" or "Lightning" or "Poison" or "Shadow" or "Holy")
        {
            string t = row.ToLower(); float mr = DamageMath.HeroMagicResist(d);
            return $"{row} blows from foes of your level: magic resist {mr:0} stops {DamageMath.ArmorCut(mr, d.Level) * 100:0}%, then {row.ToLower()} resistance {DamageMath.HeroResPct(t):0.#}% (at most 75%).\n" +
                $"You take {DamageMath.HeroTakenMul(d, t, d.Level) * 100:0}% of the blow.";
        }
        if (id == "") return "";
        var s = DamageMath.Explain(d, id);
        if (id == "dps") { var w = Weapons.Get(d.WType()); var (ps, am) = DamageMath.Chain(d, w, d.Weapon); s += $"\nYou: {DamageMath.Hit(d):0} x {am:0.##} x {1 + DamageMath.CritChance(d, w) * (d.CritMult() - 1):0.##} x {ps:0.##} per second."; }
        if (StatPipeline.Line(d, id) is { } line)
        {
            var parts = line.Steps.Where(st => st.Kind == "flat").Select(st => $"{st.Src} {st.V:+0.##;-0.##}").Take(8).ToList();
            if (parts.Count > 0) s += "\n" + string.Join("\n", parts);
            foreach (var (k, sum, f) in line.Groups) s += $"\nx{f:0.##} ({k} {sum:+0.#;-0.#}%)";
            if (line.Mul != 1) s += $"\nx{line.Mul:0.##}";
            s += $"\n= {line.Value:0.##}";
        }
        return s;
    }
    /// <summary>Puts a row's hover text on its labels (labels ignore the mouse by default).</summary>
    static void CombatTipOn(Label l, string tip) { if (tip == "") return; l.TooltipText = tip; l.MouseFilter = Control.MouseFilterEnum.Pass; }
}
