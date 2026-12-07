using System;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// Basic attacks menu (O, or Skills > Basic attacks): build the chain of swings each weapon class runs on the attack button,
/// place Attack Runes in its rune slots (SkillRunes.cs; slots open with the attack's mastery rank), learn new steps, rank it up.
/// Spends skill points (shared with spells). Left: weapon classes. Middle: the chain with live numbers and the rune slots.
/// Right: steps to learn or add, and the Attack Runes (carved at a Rune Table; taking one out puts it back in the pack).
/// </summary>
public partial class Ui
{
    static string _atkWt = "";

    public void OpenAttacks(string? wt)
    {
        var d = Game.D;
        if (wt != null) _atkWt = wt; if (_atkWt == "" || !Attacks.HasStyle(_atkWt)) _atkWt = Attacks.HasStyle(d.WType()) ? d.WType() : "sword";
        string w = _atkWt; var b = Attacks.Build(w); var wd = Weapons.Get(w);
        var v = Frame("attacks", "Basic Attacks", new Vector2(936, 560), () => OpenAttacks(null));   // 2026-12-07 mockup (was 1100 x 660)
        var top = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; v.AddChild(top); top.AddThemeConstantOverride("separation", 20);
        Lbl($"Skill points: {d.RankPts}", 18, d.RankPts > 0 ? Gold : Dim, top);
        var tip = Lbl($"The equipped weapon's attack runs on {Inputs.KeyOf(Inputs.Attack)}: taps walk the chain left to right, holding keeps it going. {Inputs.KeyOf(Inputs.Heavy)} is the heavy attack.", 14, Dim, top); tip.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; tip.AutowrapMode = TextServer.AutowrapMode.WordSmart; tip.CustomMinimumSize = new Vector2(200, 0);
        void Did(string? err) { if (err != null) Note(err, new Color(1, .55f, .5f)); else { Sfx.Play("click"); Game.Notify(); } OpenAttacks(null); }
        var cols = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill }; cols.AddThemeConstantOverride("separation", 16); v.AddChild(cols);

        // ---- left: weapon classes
        var leftCol = new VBoxContainer { CustomMinimumSize = new Vector2(250, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1f }; cols.AddChild(leftCol);   // (250: "Colossal Hammer Forms  r5  (equipped)" fits; was 140 and cut them off)
        Header("Weapons", leftCol);
        // the weapon classes scroll: two dozen of them ran past the window's bottom, where a click could not reach them (autoplay: 'Lash Forms', 'Carve')
        var leftScroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }; leftCol.AddChild(leftScroll);
        var left = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; leftScroll.AddChild(left);
        foreach (var t in Weapons.Types.Where(Attacks.HasStyle))
        {
            string tt = t; var bt = Attacks.Build(t);
            string full = $"{Attacks.StyleName(t)}  r{bt.Rank}" + (d.WType() == t ? "  (equipped)" : "");
            var btn = Btn(full, () => OpenAttacks(tt), true);
            btn.Alignment = HorizontalAlignment.Left; btn.CustomMinimumSize = new Vector2(0, 34); btn.TooltipText = full;
            btn.AutowrapMode = TextServer.AutowrapMode.WordSmart;   // a long name wraps to a second line instead of being cut off
            btn.AddThemeColorOverride("font_color", t == w ? UiTheme.Highlight : d.WType() == t ? Colors.White : Dim);
            if (t == w) btn.AddThemeStyleboxOverride("normal", UiTheme.Box(UiTheme.ButtonHover, UiTheme.Highlight, 2, 10, 4, 0));
            left.AddChild(btn);
        }

        // ---- middle: the chain
        var mid = new VBoxContainer { CustomMinimumSize = new Vector2(250, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsStretchRatio = 3f }; mid.AddThemeConstantOverride("separation", 6); cols.AddChild(mid);
        var hdr = new HBoxContainer(); mid.AddChild(hdr);
        var tl = Lbl($"{Attacks.StyleName(w).ToUpper()}   " + string.Concat(Enumerable.Range(0, Attacks.MaxRank).Select(i => i < b.Rank ? "◆" : "◇")) + $"  {b.Rank}/{Attacks.MaxRank}", 20, UiTheme.Title, hdr); tl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        if (b.Rank < Attacks.MaxRank) hdr.AddChild(Btn($"Mastery up (1 point): chain {Attacks.ChainLen(b.Rank + 1)}, rune slots {Attacks.Sockets(b.Rank + 1)}", () => Did(Attacks.RankUp(w)), true));
        Header($"Chain  {b.Chain.Count}/{Attacks.ChainCap(w, b.Rank)}", mid);
        var chainScroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, CustomMinimumSize = new Vector2(0, 120) }; mid.AddChild(chainScroll);
        var chainBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; chainBox.AddThemeConstantOverride("separation", 5); chainScroll.AddChild(chainBox);
        if (b.Chain.Count == 0) Lbl("No swings yet. Add a step from the right.", 14, Dim, chainBox);
        for (int i = 0; i < b.Chain.Count; i++)
        {
            int pos = i; var st = Attacks.Resolve(wd, i, false); var a = st.Def;
            var row = CardRow(chainBox, UiTheme.Accent);
            Lbl($"{i + 1}.", 18, UiTheme.Accent, row);
            string extra = (a.Finisher ? "  finisher" : "") + (st.Shots > 1 ? $"  {st.Shots} shots" : "") + (st.Pierce ? "  pierce" : "") + (st.Aoe > 0 ? $"  blast {st.Aoe:0.#}m" : "")
                + (a.Stun > 0 ? $"  stun {a.Stun:0.##}s" : "") + (a.Up > 0 ? "  launch" : "") + string.Concat(st.Status.Select(s => $"  {Dmg.Status(s.id)?.Name ?? s.id} {s.chance * 100:0}%"));
            var l = Lbl($"{st.Name}\n" + $"x{a.Dmg:0.00} dmg  ·  speed x{st.Speed:0.00}" + (wd.Ranged ? "" : $"  ·  arc {a.Arc:0}°  ·  reach {a.Range:0.0} m") + extra.Replace("  ", "  ·  "), 15, Colors.White, row);
            l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            if (pos > 0) row.AddChild(Btn("<", () => { (b.Chain[pos - 1], b.Chain[pos]) = (b.Chain[pos], b.Chain[pos - 1]); Did(null); }, true));
            if (pos < b.Chain.Count - 1) row.AddChild(Btn(">", () => { (b.Chain[pos + 1], b.Chain[pos]) = (b.Chain[pos], b.Chain[pos + 1]); Did(null); }, true));
            row.AddChild(Btn("Remove", () => Did(Attacks.SetChain(w, pos, null)), true));
        }
        var pw = Attacks.Resolve(wd, 0, true);
        Lbl($"Heavy attack ({Inputs.KeyOf(Inputs.Heavy)}): x{pw.Def.Dmg:0.00} dmg" + (pw.Def.Stun > 0 ? $", stun {pw.Def.Stun:0.##}s" : ""), 14, Dim, mid);
        // rune slots (Attack Runes, SkillRunes.cs): how many open with the attack's mastery rank (data/attacks.json socketsByRank)
        int slots = Attacks.Sockets(b.Rank), maxSlots = Enumerable.Range(1, Attacks.MaxRank).Max(Attacks.Sockets);
        Header($"Rune slots  {b.Mods.Count}/{slots}", mid);
        var slotRow = new HBoxContainer(); slotRow.AddThemeConstantOverride("separation", 8); mid.AddChild(slotRow);
        for (int i = 0; i < maxSlots; i++)
        {
            bool locked = i >= slots; string? mm = !locked && i < b.Mods.Count ? b.Mods[i] : null; var m = mm != null ? Attacks.Mod(mm) : null;
            var ru = mm != null ? SkillRunes.Get(SkillRunes.AtkIdFor(mm)) : null;
            int opensAt = Enumerable.Range(1, Attacks.MaxRank).FirstOrDefault(r => Attacks.Sockets(r) > i);
            var cell = new RuneSlot { IconId = ru?.Name ?? "", Tint = ru?.Col ?? UiTheme.Accent, CustomMinimumSize = new Vector2(46, 46) };
            cell.TooltipText = locked ? $"Opens at mastery rank {opensAt}" : m != null ? $"{ru?.Name ?? m.Name}\n{m.Desc}\nClick: take it out (back to your pack)" : "Empty rune slot\nClick an Attack Rune on the right, or drag one here";
            if (m != null) { string id = mm!; cell.Clicked += _ => Did(SkillRunes.SocketAtk(w, id)); }
            if (!locked) cell.DropRune = rid =>
            {
                var r = SkillRunes.Get(rid); if (r == null || !r.Attack) { Note("Only Attack Runes fit a basic attack (Skill Runes go in a skill's slots)", new Color(1, .55f, .5f)); return; }
                if (b.Mods.Contains(r.Mod)) { Note("That rune is already in this attack", new Color(1, .55f, .5f)); return; }
                Did(SkillRunes.SocketAtk(w, r.Mod));
            };
            if (locked) cell.Modulate = new Color(1, 1, 1, .35f);
            slotRow.AddChild(cell);
        }
        foreach (var mid2 in b.Mods.ToList())
        {
            var m = Attacks.Mod(mid2); if (m == null) continue; string mm = mid2;
            var row = CardRow(mid, Gold); var l = Lbl($"{SkillRunes.NameOf(SkillRunes.AtkIdFor(mm))}: {m.Desc}", 15, Gold, row); l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            row.AddChild(Btn("Take out", () => Did(SkillRunes.SocketAtk(w, mm)), true));
        }
        if (b.Mods.Count == 0) Lbl("Empty: place an Attack Rune from the right. Taking one out puts it back in your pack.", 14, Dim, mid);

        // ---- right: steps and modifiers
        var right = new VBoxContainer { CustomMinimumSize = new Vector2(240, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsStretchRatio = 2.4f }; cols.AddChild(right);
        var sc = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }; right.AddChild(sc);
        var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; list.AddThemeConstantOverride("separation", 5); sc.AddChild(list);
        Header("Swing steps", list);
        foreach (var s in Attacks.Steps(w))
        {
            string sid = s.Id; bool known = Attacks.StepKnown(w, sid);
            var row = CardRow(list, known ? UiTheme.Accent : UiTheme.AccentSoft);
            var l = Lbl($"{s.Name}: {s.Desc}", 14, known ? Colors.White : d.Level < s.Req ? Dim.Darkened(.3f) : Dim, row); l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(120, 0);
            if (known) row.AddChild(Btn("Add", () => Did(Attacks.SetChain(w, b.Chain.Count, sid)), true));
            else row.AddChild(Btn(d.Level < s.Req ? $"Lv {s.Req}" : $"Learn {s.Cost}", () => Did(Attacks.UnlockStep(w, sid)), true));
        }
        Header("Attack Runes", list);
        Lbl("Carved at a Rune Table. Click Place, or drag the stone onto a slot.", 12, Dim, list).AutowrapMode = TextServer.AutowrapMode.WordSmart;
        foreach (var m in Attacks.Mods)
        {
            if (!m.Fits(w)) continue; string mmid = m.Id, rid = SkillRunes.AtkIdFor(mmid); int have = SkillRunes.Have(rid); bool legacy = d.AtkMods.Contains(mmid), on = b.Mods.Contains(mmid);
            var row = CardRow(list, on ? Gold : have > 0 ? UiTheme.Accent : UiTheme.AccentSoft, on);
            row.AddChild(RuneCell(rid, 40));
            var l = Lbl($"{SkillRunes.NameOf(rid)}  (x{have}): {m.Desc}", 14, on ? Gold : have > 0 || legacy ? Colors.White : Dim, row); l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(120, 0);
            if (on) row.AddChild(Btn("Take out", () => Did(SkillRunes.SocketAtk(w, mmid)), true));
            else if (have > 0 || legacy) row.AddChild(Btn("Place", () => Did(SkillRunes.SocketAtk(w, mmid)), true));
            else { var ub = Btn("Carve", OpenMods, true); ub.TooltipText = "Carve it at a Rune Table: " + string.Join(", ", (SkillRunes.Get(rid)?.Cost ?? new()).Select(kv => $"{kv.Value} {GatherDb.Mat(kv.Key).Name}")); row.AddChild(ub); }
        }
    }
}
