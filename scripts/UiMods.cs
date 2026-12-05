using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// Skill Runes menu (U; it replaced the modifier tree on 2026-12-05): every Skill Rune and Attack Rune by family, how many the pack
/// holds, where each one sits, and what carving one at a Rune Table costs. Runes are placed in the Skills menu (L, a skill's rune
/// slots) and the Basic attacks menu (O, a weapon class's rune slots): click a slot then a rune, or drag a rune onto a slot.
/// Also here: the runes' recipes for the Rune Table (UiCraft.CraftRecs tab "srunes") and their tooltip in the pack.
/// </summary>
public partial class Ui
{
    static string _modSel = "", _runeKind = "skill";

    public void OpenMods()
    {
        SkillRunes.Load(); var d = Game.D;
        var v = Frame("mods", "Skill Runes", new Vector2(1120, 640), OpenMods); HideInfo();
        var list = SkillRunes.All.Where(r => r.Attack == (_runeKind == "attack")).ToList();
        if (_modSel == "" || SkillRunes.Get(_modSel) is not { } cur || cur.Attack != (_runeKind == "attack"))
            _modSel = list.FirstOrDefault(r => SkillRunes.Have(r.Id) > 0)?.Id ?? list.FirstOrDefault()?.Id ?? "";

        var top = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; v.AddChild(top); top.AddThemeConstantOverride("h_separation", 8);
        int owned = SkillRunes.All.Sum(r => SkillRunes.Have(r.Id));
        Chip(top, $"Runes in your pack  {owned}", owned > 0);
        PadTabs(new (Action, bool)[] { (() => { _runeKind = "skill"; OpenMods(); }, _runeKind == "skill"), (() => { _runeKind = "attack"; OpenMods(); }, _runeKind == "attack") });
        foreach (var (id, label) in new[] { ("skill", "Skill Runes"), ("attack", "Attack Runes") })
        {
            string k = id; var b = Btn(label, () => { _runeKind = k; _modSel = ""; OpenMods(); }, true); b.CustomMinimumSize = new Vector2(0, UiTheme.CtlH);
            if (_runeKind == id) { b.AddThemeColorOverride("font_color", UiTheme.Highlight); b.AddThemeStyleboxOverride("normal", UiTheme.Box(UiTheme.ButtonHover, UiTheme.Highlight, 1, 10, 4, 0)); }
            top.AddChild(b);
        }
        top.AddChild(Btn($"Skills ({Inputs.KeyOf(Inputs.SkillsUi)})", OpenSkills, true));
        top.AddChild(Btn($"Basic attacks ({Inputs.KeyOf(Inputs.AttacksUi)})", () => OpenAttacks(null), true));
        var hint = Lbl("Carve runes at a Rune Table. Taking a rune out of a slot puts it back in your pack.", 13, Dim, top); hint.VerticalAlignment = VerticalAlignment.Center; hint.CustomMinimumSize = new Vector2(0, UiTheme.CtlH);

        var cols = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill }; cols.AddThemeConstantOverride("separation", 14); v.AddChild(cols);
        var sc = new ScrollContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(620, 300), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }; cols.AddChild(sc);
        var lv = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; lv.AddThemeConstantOverride("separation", 4); sc.AddChild(lv);
        foreach (var fam in list.GroupBy(r => r.FamilyName))
        {
            var col = ModTree.Branches.Find(b => b.Name == fam.Key)?.Col ?? UiTheme.Accent;
            Lbl(fam.Key.ToUpper() + $"   {fam.Sum(r => SkillRunes.Have(r.Id))} in pack", 14, col, lv);
            var flow = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; flow.AddThemeConstantOverride("h_separation", 6); flow.AddThemeConstantOverride("v_separation", 6); lv.AddChild(flow);
            foreach (var ru in fam)
            {
                string rid = ru.Id; int have = SkillRunes.Have(rid);
                var cell = RuneCell(rid, 58); cell.Selected = rid == _modSel; if (have <= 0) cell.Modulate = new Color(1, 1, 1, .45f);
                cell.Clicked += _ => { _modSel = rid; OpenMods(); };
                flow.AddChild(cell);
            }
        }

        // ---- right: the selected rune
        var sel = SkillRunes.Get(_modSel);
        var right = new PanelContainer { CustomMinimumSize = new Vector2(320, 0) }; right.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(.05f, .045f, .04f, .9f), (sel?.Col ?? UiTheme.AccentSoft) with { A = .7f }, 1, 14, 10, 0)); cols.AddChild(right);
        var rv = new VBoxContainer(); rv.AddThemeConstantOverride("separation", 6); right.AddChild(rv);
        if (sel == null) { Row(rv, "No runes.", Dim, 14); return; }
        var head = new HBoxContainer(); head.AddThemeConstantOverride("separation", 10); rv.AddChild(head);
        head.AddChild(RuneCell(sel.Id, 72));
        var hv = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; head.AddChild(hv);
        Lbl(sel.FamilyName.ToUpper() + (sel.Attack ? "   ·   ATTACK RUNE" : "   ·   SKILL RUNE"), 13, sel.Col, hv);
        Row(hv, sel.Name, UiTheme.Title, 18).CustomMinimumSize = new Vector2(200, 0);
        Lbl($"In your pack: {SkillRunes.Have(sel.Id)}", 14, SkillRunes.Have(sel.Id) > 0 ? UiTheme.Highlight : Dim, hv);
        Row(rv, sel.Desc, Colors.White, 15).CustomMinimumSize = new Vector2(290, 0);
        Row(rv, sel.Attack ? "Fits " + (Attacks.Mod(sel.Mod)?.Types is { } ts ? string.Join(", ", ts.Select(Attacks.StyleName)) : "every weapon") + "." : "Fits every skill and combines with every other rune.", UiTheme.Dim, 13).CustomMinimumSize = new Vector2(290, 0);
        Header("Carve one at a Rune Table", rv);
        Row(rv, string.Join(",  ", sel.Cost.Select(kv => $"{kv.Value} {GatherDb.Mat(kv.Key).Name} ({d.Mats.GetValueOrDefault(kv.Key)})")) + (sel.Req > 1 ? $"   ·   level {sel.Req}" : ""), UiTheme.Text, 13).CustomMinimumSize = new Vector2(290, 0);
        Header(sel.Attack ? "Placed in" : "Placed in your skills", rv);
        var uses = new List<string>();
        if (sel.Attack) { foreach (var kv in d.Attacks) if (kv.Value != null && kv.Value.Mods.Contains(sel.Mod)) uses.Add(Attacks.StyleName(kv.Key)); }
        else foreach (var kv in d.Skills) if (kv.Value.Sup.Contains(sel.Mod)) uses.Add(Skills.Get(kv.Key)?.Name ?? kv.Key);
        if (uses.Count == 0) Row(rv, "Nowhere yet.", Dim, 14);
        foreach (var u in uses) Lbl("•  " + u, 14, UiTheme.Highlight, rv);
        rv.AddChild(Btn(sel.Attack ? $"Place it: Basic attacks ({Inputs.KeyOf(Inputs.AttacksUi)})" : $"Place it: Skills ({Inputs.KeyOf(Inputs.SkillsUi)})", () => { if (sel.Attack) OpenAttacks(null); else OpenSkills(); }, true));
    }

    /// <summary>A rune as a pack cell: its stone picture, the count in the pack, its tooltip; drag it onto a rune slot.</summary>
    internal static RuneSlot RuneCell(string runeId, float size)
    {
        var ru = SkillRunes.Get(runeId); int have = SkillRunes.Have(runeId);
        var c = new RuneSlot { IconId = ru?.Name ?? runeId, Count = have, Tint = ru?.Col ?? Colors.White, CustomMinimumSize = new Vector2(size, size), DragRune = have > 0 ? runeId : "" };
        c.TooltipText = (ru?.Name ?? runeId) + (have > 0 ? $" x{have}" : "  (none in your pack)") + "\n" + SkillRunes.Tip(runeId);
        return c;
    }

    /// <summary>The pack's materials tab: a rune cell says what the rune does; click opens the menu where it is placed.</summary>
    void RunePackCell(ItemSlot cell, string id)
    {
        var ru = SkillRunes.Get(id); if (ru == null) return;
        cell.TooltipText += "\n" + SkillRunes.Tip(id) + $"\nClick: open {(ru.Attack ? "Basic attacks" : "Skills")}";
        cell.Clicked += right => { if (right) return; if (ru.Attack) OpenAttacks(null); else OpenSkills(); };
    }

    /// <summary>The Rune Table's "Skill runes" recipe list (UiCraft.CraftRecs tab "srunes"): one recipe per rune, shapeless.</summary>
    string SkillRuneRecipes(List<CraftRec> recs)
    {
        var d = Game.D;
        foreach (var ru in SkillRunes.All)
        {
            var r = ru; var cost = new Dictionary<string, int>(r.Cost); if (cost.Count == 0) continue;
            recs.Add(new CraftRec
            {
                Group = (r.Attack ? "Attack Runes   " : "Skill Runes   ") + r.FamilyName, Title = r.Name, Sub = $"{r.Desc} You have {SkillRunes.Have(r.Id)}.", Btn = "Carve", Cost = cost, Out = 1,
                Col = r.Col, Tier = r.Tier, Repeat = true, Preview = "mat:" + r.Id, Icon = r.Name, Blocked = d.Level < r.Req ? $"Requires level {r.Req}" : null,
                Do = () =>
                {
                    if (d.Level < r.Req) { Note($"Requires level {r.Req}", new Color(1, .6f, .5f)); return false; }
                    if (!CanPay(cost)) { Note("Not enough materials", new Color(1, .5f, .5f)); return false; }
                    Pay(cost); SkillRunes.Give(r.Id, 1); Note($"Carved {r.Name} (you have {SkillRunes.Have(r.Id)})", r.Col.Lightened(.3f)); Sfx.Play("level"); Game.Notify(); return true;
                },
            });
        }
        return $"Carve Skill Runes (placed in a skill's rune slots, Skills {Inputs.KeyOf(Inputs.SkillsUi)}) and Attack Runes (a basic attack's rune slots, {Inputs.KeyOf(Inputs.AttacksUi)}). Taking a rune out of a slot puts it back in your pack.";
    }
}

/// <summary>A pack cell for a rune that can be dragged onto a rune slot (DragRune), or a rune slot a rune can be dropped on (DropRune).</summary>
public partial class RuneSlot : ItemSlot
{
    public string DragRune = ""; public Action<string>? DropRune;
    public override Variant _GetDragData(Vector2 atPosition)
    {
        if (DragRune == "") return base._GetDragData(atPosition);
        var ru = SkillRunes.Get(DragRune);
        var pv = new ItemSlot { IconId = ru?.Name ?? DragRune, Tint = ru?.Col ?? Colors.White, Size = new Vector2(48, 48), CustomMinimumSize = new Vector2(48, 48), Modulate = new Color(1, 1, 1, .85f) };
        SetDragPreview(pv); return "srune|" + DragRune;
    }
    public override bool _CanDropData(Vector2 atPosition, Variant data) =>
        DropRune != null && data.VariantType == Variant.Type.String && data.AsString().StartsWith("srune|") || base._CanDropData(atPosition, data);
    public override void _DropData(Vector2 atPosition, Variant data)
    {
        if (DropRune != null && data.VariantType == Variant.Type.String && data.AsString().StartsWith("srune|")) { DropRune(data.AsString()[6..]); return; }
        base._DropData(atPosition, data);
    }
}
