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
    static int BaseAttr(PlayerStats d, string id) => AttrRefund.Base(d, id);   // (2026-12-06: + class growth so far)

    void ExtraAttrRows(Control mid)
    {
        var d = Game.D; var attrs = StatPipeline.Attrs; if (attrs.Count == 0) return;
        var g = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; g.AddThemeConstantOverride("h_separation", 4); g.AddThemeConstantOverride("v_separation", 4); mid.AddChild(g);
        foreach (var a0 in attrs)
        {
            var a = a0; int val = d.AttrOf(a.Id);
            string per = string.Join(", ", a.Keys.Select(kv => TreeDb.StatText(kv.Key, kv.Value)));
            var pc = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, TooltipText = $"{a.Name}: {a.Desc}\nEach point past {StatPipeline.AttrBase}: {per}" + (d.AttrPts > 0 ? "\nShift+click +1 to spend up to 5 points" : "") };
            pc.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(.03f, .025f, .02f, .7f), a.Col with { A = .45f }, 1, 8, 3, 0)); g.AddChild(pc); AttrHover(pc, a.Id);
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
            b.CustomMinimumSize = new Vector2(34, 0); b.AddThemeColorOverride("font_color", UiTheme.Highlight); h.AddChild(b); AttrButtonPreview(b, a.Id, 1);
            if (d.AttrPts >= 5)
            {
                var b5 = Btn("+5", () => { int n = Math.Min(5, d.AttrPts); if (n <= 0) return; d.AttrPts -= n; d.AddAttr(a.Id, n); Game.Notify(); }, true);
                b5.CustomMinimumSize = new Vector2(34, 0); b5.AddThemeColorOverride("font_color", UiTheme.Highlight); h.AddChild(b5); AttrButtonPreview(b5, a.Id, 5);
            }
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

    // ---- 2026-12-06 (the owner's play test): the attribute preview column. Hover an attribute (or click it to keep it) and the right
    // column lists exactly which derived stats one more point changes, before -> after, measured on the real stat pipeline.
    static string _attrSel = "", _attrLast = "str"; static int _attrLastN = 1;
    VBoxContainer? _attrPrevBox;
    /// <summary>The +1 / +5 buttons preview what they would do (hover or keyboard focus); the row under them never sees that hover.</summary>
    void AttrButtonPreview(Button b, string id, int n)
    {
        b.MouseEntered += () => ShowAttrPreview(id, n);
        b.FocusEntered += () => ShowAttrPreview(id, n);
        b.TooltipText = $"Spend {n} point{(n == 1 ? "" : "s")}: the column on the right shows what changes";
    }
    static readonly (string n, Func<PlayerStats, float> f, string fmt)[] PrevStats =
    {
        ("Health", d => d.MaxHp(), "0"), ("Mana", d => d.MaxMp(), "0"), ("Stamina", d => d.MaxSt(), "0"),
        ("Weapon hit", d => DamageMath.Hit(d), "0.0"), ("Spell power", d => d.SpellPow(), "0.00"), ("Armor", d => d.Defense(), "0.0"),
        ("Magic resist", d => DamageMath.HeroMagicResist(d), "0.0"), ("Crit chance %", d => d.CritChance() * 100, "0.0"), ("Crit damage", d => d.CritMult(), "0.00"),
        ("Attack speed", d => d.AtkSpeed(), "0.000"), ("Move speed m/s", d => Feel.Run * (1 + Game.TS["move"] / 100f), "0.00"), ("Evade %", d => Game.TS["evade"], "0.0"),
        ("Health regen /s (bonus)", d => Player.BonusRegen(d, StatPipeline.Key("stRegenP")).hp, "0.00"), ("Mana regen /s (bonus)", d => Player.BonusRegen(d, StatPipeline.Key("stRegenP")).mp, "0.00"),
        ("Stamina regen /s (bonus)", d => Player.BonusRegen(d, StatPipeline.Key("stRegenP")).st, "0.0"),
        ("Healing done %", d => Game.TS["healP"], "0.0"), ("Healing received %", d => Game.TS["healIn"], "0.0"), ("Block %", d => Game.TS["block"], "0.0"),
        ("Tenacity %", d => Game.TS["tenacity"], "0.0"), ("Luck", d => Game.TS["luck"], "0.0"), ("Gold found %", d => Game.TS["goldP"], "0.0"),
        ("Buff duration %", d => Game.TS["buffDurP"], "0.0"), ("Roll stamina cost %", d => Game.TS["rollCostP"], "0.0"), ("Gear wear %", d => Game.TS["wearP"], "0.0"),
        ("Cast speed %", d => Game.TS["castSpd"], "0.0"), ("Ranged damage %", d => Game.TS["rangedP"], "0.0"), ("Armor pen %", d => Game.TS["armorPenP"], "0.0"),
        ("Holy damage %", d => Game.TS["holyP"], "0.0"), ("Shadow resist %", d => Game.TS["res_shadow"], "0.0"), ("Shop prices %", d => Game.TS["buyCost"], "0.0"),
        ("Sell prices %", d => Game.TS["sellP"], "0.0"), ("Pet and summon damage %", d => Game.TS["cls_minionP"], "0.0"), ("Taming chance %", d => Game.TS["tameP"], "0.0"),
    };
    static readonly Dictionary<string, (string n, string d, Color c)> ClassicAttrs = new()
    {
        ["str"] = ("Strength", "Melee damage and heavy weapons", new Color("ff7a5a")), ["dex"] = ("Dexterity", "Bows, attack speed and crits", new Color("7ee08a")),
        ["vit"] = ("Vitality", "Health, stamina, armor and health regen", new Color("ffd36a")), ["mag"] = ("Magic", "Mana and spell power", new Color("8fb0ff")),
    };
    static (string n, string d, Color c) AttrInfo(string id)
    {
        if (ClassicAttrs.TryGetValue(id, out var c)) return c;
        foreach (var a in StatPipeline.Attrs) if (a.Id == id) return (a.Name, a.Desc, a.Col);
        return (id, "", Colors.White);
    }

    /// <summary>The derived stats that change with n more points in attribute id: (name, before, after, format). Measured, then put back.</summary>
    public static List<(string n, float a, float b, string fmt)> AttrDelta(PlayerStats d, string id, int n = 1)
    {
        var before = new float[PrevStats.Length]; var after = new float[PrevStats.Length];
        for (int i = 0; i < PrevStats.Length; i++) before[i] = PrevStats[i].f(d);
        d.AddAttr(id, n); Game.RecalcTree();
        try { for (int i = 0; i < PrevStats.Length; i++) after[i] = PrevStats[i].f(d); }
        finally { d.AddAttr(id, -n); Game.RecalcTree(); }
        var res = new List<(string, float, float, string)>();
        for (int i = 0; i < PrevStats.Length; i++) if (Mathf.Abs(after[i] - before[i]) > .0004f) res.Add((PrevStats[i].n, before[i], after[i], PrevStats[i].fmt));
        return res;
    }

    /// <summary>The Character window's right-hand preview column (filled by ShowAttrPreview).</summary>
    Control AttrPreviewColumn()
    {
        var col = new VBoxContainer { CustomMinimumSize = new Vector2(280, 0) }; col.AddThemeConstantOverride("separation", 1);
        Lbl("ATTRIBUTE PREVIEW", 13, UiTheme.Highlight, col); col.AddChild(new HSeparator());
        _attrPrevBox = new VBoxContainer(); _attrPrevBox.AddThemeConstantOverride("separation", 0); col.AddChild(_attrPrevBox);
        ShowAttrPreview(_attrSel != "" ? _attrSel : _attrLast, _attrSel != "" ? 1 : _attrLastN);   // the last preview stays up (also after spending reopens the window)
        return col;
    }
    /// <summary>Hovering a row previews it; a click keeps it selected (shown when the mouse leaves).</summary>
    void AttrHover(Control pc, string id)
    {
        pc.MouseFilter = Control.MouseFilterEnum.Pass;
        pc.MouseEntered += () => ShowAttrPreview(id);
        pc.MouseExited += () => { if (_attrSel != "" && _attrSel != id) ShowAttrPreview(_attrSel); };   // otherwise the last preview stays
        pc.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) { _attrSel = id; ShowAttrPreview(id); } };
    }
    void ShowAttrPreview(string id, int n = 1)
    {
        var box = _attrPrevBox; if (box == null || !IsInstanceValid(box) || Game.D == null) return;
        string key = $"{id}:{n}:{Game.D.AttrOf(id)}:{Game.D.AttrPts}:{_attrSel}";
        if (box.GetChildCount() > 0 && box.HasMeta("shown") && box.GetMeta("shown").AsString() == key) return;   // already showing this
        _attrLast = id; _attrLastN = n; box.SetMeta("shown", key);
        foreach (var c in box.GetChildren()) { box.RemoveChild(c); c.QueueFree(); }
        var d = Game.D; var (name, desc, col) = AttrInfo(id); int cur = d.AttrOf(id);
        Lbl($"{name}  {cur} -> {cur + n}  (+{n})" + (_attrSel == id ? "  selected" : ""), 15, col.Lightened(.3f), box);
        var dl = Lbl(desc, 11, Dim, box); dl.AutowrapMode = TextServer.AutowrapMode.WordSmart; dl.CustomMinimumSize = new Vector2(270, 0);
        var rows = AttrDelta(d, id, n);
        if (rows.Count == 0) { Lbl("No change to your stats", 12, Dim, box); return; }
        var g = new GridContainer { Columns = 2 }; g.AddThemeConstantOverride("h_separation", 8); g.AddThemeConstantOverride("v_separation", 0); box.AddChild(g);
        foreach (var (rn, a, b, fmt) in rows)
        {
            Lbl(rn, 12, Dim, g).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            float dv = b - a; var l = Lbl($"{a.ToString(fmt)} -> {b.ToString(fmt)} ({(dv > 0 ? "+" : "")}{dv.ToString(fmt)})", 12, dv > 0 ? new Color("7ee08a") : new Color("ff6a5a"), g);
            l.HorizontalAlignment = HorizontalAlignment.Right;
        }
        if (d.AttrPts > 0) Lbl($"{d.AttrPts} point{(d.AttrPts == 1 ? "" : "s")} to spend", 12, UiTheme.Highlight, box);
    }

    /// <summary>Regeneration on the sheet: the race's natural rate (costs food; x the food state now) + the bonus (free).</summary>
    static string RegenText(float nat, float bonus, string fmt) => $"{(nat * Player.NaturalMul()).ToString(fmt)} + {bonus.ToString(fmt)}/s";
    static string RegenTip(PlayerStats d)
    {
        var (nh, nm, ns) = Player.NaturalBase(d); float m = Player.NaturalMul();
        return $"Natural regeneration ({Races.Get(d.Race).Name}, fixed): {nh:0.##} health, {nm:0.##} mana, {ns:0.#} stamina per second.\n" +
               $"It eats food for what it restores. Food now: x{m:0.##}" + (Player.Starving ? " - STARVING: no natural regeneration, health and mana drain" : m > 1 ? " (well fed)" : m < 1 ? " (hungry)" : "") +
               "\nBonus regeneration (gear, passives, skills, attributes, buffs) costs no food and is the second number.";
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
