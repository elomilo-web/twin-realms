using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// The Rune Table (data/stations.json "rune", block rune_table in data/blocks_zz_runes.json): its crafting grid makes the inscription runes
/// (tab "irunes": InscribeRuneRows, from data/runes_inscribe.json costs), and its Inscribe bench (OpenRuneTable) puts a tool, weapon or
/// armour piece on the table and inscribes runes from the pack into its free slots, or erases them. Inscriptions.cs holds the rules.
/// Trigger runes (TriggerRunes.cs) are inscription runes too: their own recipe group, inscribed and erased here like the rest.
/// </summary>
public partial class Ui
{
    static Item? _runeItem;

    /// <summary>The Rune Table's crafting window: the Inscribe bench row (UiStations.OpenStation calls it for the "rune" station).</summary>
    void RuneBenchRow(VBoxContainer v)
    {
        var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 8); v.AddChild(row);
        var b = Btn("Inscribe runes into gear and tools", OpenRuneTable, true); b.AddThemeColorOverride("font_color", UiTheme.Highlight);
        b.TooltipText = "Put a tool, weapon or armour piece on the table and inscribe the runes you made into its rune slots"; row.AddChild(b);
    }

    /// <summary>Recipe list "irunes": every inscription rune at every level, grouped by what it goes on.</summary>
    static void InscribeRuneRows(List<CraftRec> recs)
    {
        Inscriptions.Load(); var d = Game.D;
        foreach (var cat in new[] { "tool", "weapon", "armor", "trigger" })
            foreach (var rd in Inscriptions.All.Values.Where(x => cat == "trigger" ? x.Trigger : !x.Trigger && x.On.FirstOrDefault() == cat))   // trigger runes: their own group (TriggerRunes.cs)
                for (int lv = 1; lv <= rd.MaxLv && lv <= rd.Cost.Count; lv++)
                {
                    var r = rd; int l = lv; string mat = Inscriptions.MatId(r.Id, lv); var cost = new Dictionary<string, int>(r.Cost[lv - 1]);
                    recs.Add(new CraftRec
                    {
                        Group = cat switch { "tool" => "Tool runes   inscribe on pickaxes, axes, shovels and hoes", "weapon" => "Weapon runes", "trigger" => "Trigger runes   cast a skill by themselves when something happens (you need not know the skill)", _ => "Armour runes   helmets, armour, gloves, boots, capes and shields" },
                        Title = Inscriptions.RuneName(r.Id, lv), Sub = $"{Inscriptions.EffectText(r.Id, lv).TrimEnd('.')}. You carry {d.Mats.GetValueOrDefault(mat)}" + (r.On.Length > 1 ? $"  (goes on {string.Join(", ", r.On)})" : ""),
                        Cost = cost, Col = r.Col, Tier = lv, Preview = "mat:" + mat, Icon = "trinket", Btn = "Carve", Repeat = true,
                        Do = () =>
                        {
                            if (!CanPay(cost)) { Note("Not enough materials", new Color(1, .5f, .5f)); return false; }
                            Pay(cost); d.Mats[mat] = d.Mats.GetValueOrDefault(mat) + 1; Note($"Carved {Inscriptions.RuneName(r.Id, l)}", r.Col.Lightened(.3f)); Sfx.Play("level"); Game.Notify(); return true;
                        },
                    });
                }
    }

    /// <summary>
    /// The Inscribe bench: left, every tool, weapon and armour piece (worn first, then the pack); middle, the one on the table with its rune
    /// slots (erase a rune for gold; it is lost); right, the runes in the pack, each with Inscribe or the reason it cannot go on.
    /// </summary>
    public void OpenRuneTable()
    {
        var d = Game.D; Inscriptions.Load(); ToolDb.Ensure(d);
        var v = Frame("runetable", "Rune Table", new Vector2(1100, 640), OpenRuneTable); HideTip();
        if (_runeItem != null && !d.Inv.Contains(_runeItem) && !d.Eq.Values.Contains(_runeItem) && !BuilderBox.BoxTools.Contains(_runeItem)) _runeItem = null;
        var top = new HBoxContainer(); top.AddThemeConstantOverride("separation", 14); v.AddChild(top);
        Lbl($"{d.Gold} G", 18, Gold, top);
        CraftHint(top, "Put a piece on the table, then inscribe runes into its slots. Rarer gear and better tools have more slots; some runes cannot share an item.", 13).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        top.AddChild(Btn("Carve runes", () => OpenStation("rune", "irunes"), true));
        var cols = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill }; cols.AddThemeConstantOverride("separation", 16); v.AddChild(cols);

        // ---- left: what can take runes
        var left = new VBoxContainer { CustomMinimumSize = new Vector2(320, 0) }; left.AddThemeConstantOverride("separation", 6); cols.AddChild(left);
        Header("Your gear and tools", left); Lbl("Click a piece to put it on the table.", 12, Dim, left);
        var gs = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(320, 450), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }; left.AddChild(gs);
        var grid = new GridContainer { Columns = 5 }; grid.AddThemeConstantOverride("h_separation", 5); grid.AddThemeConstantOverride("v_separation", 5); gs.AddChild(grid);
        foreach (var it in d.Eq.Values.Where(x => x != null).Cast<Item>().Distinct().Concat(d.Inv).Concat(BuilderBox.BoxTools).Where(x => Inscriptions.Slots(x) > 0))   // (tools: from the Builder's Box)
        {
            var item = it; var cell = new ItemSlot { Item = item, CustomMinimumSize = new Vector2(58, 58) }; grid.AddChild(cell);
            if (item == _runeItem) cell.Modulate = new Color(1.15f, 1.05f, 1.3f);
            cell.Hover += on => ShowTip(on ? item : null, cell, null);
            cell.Clicked += _ => { _runeItem = item; Sfx.Play("click"); OpenRuneTable(); };
        }

        // ---- middle: the piece on the table
        var mid = new VBoxContainer { CustomMinimumSize = new Vector2(330, 0) }; mid.AddThemeConstantOverride("separation", 8); cols.AddChild(mid);
        Header("On the table", mid);
        var it0 = _runeItem;
        if (it0 == null) CraftHint(mid, "Nothing on the table yet: pick a piece on the left.", 15);
        else
        {
            var head = new HBoxContainer(); head.AddThemeConstantOverride("separation", 10); mid.AddChild(head);
            var big = new ItemSlot { Item = it0, CustomMinimumSize = new Vector2(88, 88) }; big.Hover += on => ShowTip(on ? it0 : null, big, null); head.AddChild(big);
            var hv = new VBoxContainer(); hv.AddThemeConstantOverride("separation", 2); head.AddChild(hv);
            Lbl(it0.Name, 17, it0.Color.Lightened(.2f), hv);
            string cat = Inscriptions.Cat(it0);
            Lbl($"{(cat == "armor" ? "Armour" : char.ToUpper(cat[0]) + cat[1..])}   ·   rune slots {Inscriptions.Used(it0)}/{Inscriptions.Slots(it0)}", 13, new Color(.78f, .7f, 1f), hv);
            Lbl(it0.Tool != null ? "Slots come from the tool's metal tier" : "Slots come from the rarity", 11, Dim, hv);
            mid.AddChild(new HSeparator());
            if (it0.Ins is not { Count: > 0 }) CraftHint(mid, "No runes yet.", 13);
            else foreach (var (id, lv) in it0.Ins.ToList())
            {
                var rd = Inscriptions.Get(id); if (rd == null) continue; string rid = id;
                var pc = new PanelContainer(); pc.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(.08f, .07f, .1f, .9f), rd.Col with { A = .8f }, 1, 6, 4)); mid.AddChild(pc);
                var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 8); pc.AddChild(row);
                row.AddChild(PreviewIcon.Make("mat:" + Inscriptions.MatId(id, lv), 40, "trinket", rd.Col));
                var tv = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; tv.AddThemeConstantOverride("separation", 0); row.AddChild(tv);
                Lbl($"{rd.Name} {Inscriptions.LvName(lv)}", 14, rd.Col.Lightened(.25f), tv);
                var el = Lbl(Inscriptions.EffectText(id, lv), 11, Dim, tv); el.AutowrapMode = TextServer.AutowrapMode.WordSmart; el.CustomMinimumSize = new Vector2(180, 0);
                int eg = Inscriptions.EraseGold;
                var eb = Btn($"Erase ({eg} G)", () =>
                {
                    if (d.Gold < eg) { Note("Not enough gold", new Color(1, .5f, .5f)); Sfx.UiError(); return; }
                    d.Gold -= eg; Inscriptions.Erase(it0, rid); Note($"{rd.Name} is scoured from {it0.Name}", Dim); Sfx.Play("hit", .6f, .8f);
                    Changed(it0); OpenRuneTable();
                }, true);
                eb.TooltipText = "The rune is destroyed; the slot is free again"; eb.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter; row.AddChild(eb);
            }
        }

        // ---- right: the runes in the pack
        var right = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; right.AddThemeConstantOverride("separation", 6); cols.AddChild(right);
        Header("Your runes", right);
        var rs = Scroll(right, 470); rs.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled; var list = Inner(rs); list.AddThemeConstantOverride("separation", 4);
        var have = d.Mats.Where(kv => kv.Value > 0 && Inscriptions.Parse(kv.Key, out _, out _)).Select(kv => { Inscriptions.Parse(kv.Key, out var id, out int lv); return (mat: kv.Key, id, lv, n: kv.Value); })
            .OrderBy(x => it0 == null || Inscriptions.CanInscribe(it0, x.id, x.lv) != null ? 1 : 0).ThenBy(x => x.id).ThenByDescending(x => x.lv).ToList();
        if (have.Count == 0) CraftHint(list, "You carry no runes. Carve them on this table's crafting grid (Carve runes): rune shards, arcane dust and a material of the rune's kind.", 13);
        foreach (var (mat, id, lv, n) in have)
        {
            var rd = Inscriptions.Get(id)!; string why = it0 == null ? "Put a piece on the table first" : Inscriptions.CanInscribe(it0, id, lv) ?? ""; int g = Inscriptions.InscribeGold(lv);
            if (why == "" && d.Gold < g) why = $"Needs {g} G";
            var pc = new PanelContainer(); pc.AddThemeStyleboxOverride("panel", UiTheme.Box(why == "" ? new Color(.12f, .1f, .16f, .92f) : new Color(.07f, .06f, .07f, .85f), why == "" ? rd.Col with { A = .8f } : new Color(.3f, .26f, .3f, .6f), 1, 6, 4)); list.AddChild(pc);
            var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 8); pc.AddChild(row);
            row.AddChild(PreviewIcon.Make("mat:" + mat, 40, "trinket", why == "" ? rd.Col : null));
            var tv = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; tv.AddThemeConstantOverride("separation", 0); row.AddChild(tv);
            Lbl($"{Inscriptions.RuneName(id, lv)}   x{n}", 14, why == "" ? rd.Col.Lightened(.25f) : Dim, tv);
            var el = Lbl(Inscriptions.EffectText(id, lv) + $"   (on {string.Join(", ", rd.On.Select(o => o == "armor" ? "armour" : o + "s"))})", 11, Dim, tv); el.AutowrapMode = TextServer.AutowrapMode.WordSmart; el.CustomMinimumSize = new Vector2(220, 0);
            if (why != "" && it0 != null) Lbl(why, 11, new Color(1f, .65f, .5f), tv);
            string m = mat, rid = id; int l = lv;
            var ib = Btn($"Inscribe ({g} G)", () =>
            {
                var it = _runeItem; if (it == null) return;
                string? no = Inscriptions.CanInscribe(it, rid, l); if (no != null) { Note(no, new Color(1, .6f, .5f)); Sfx.UiError(); return; }
                if (d.Gold < g) { Note("Not enough gold", new Color(1, .5f, .5f)); Sfx.UiError(); return; }
                if (d.Mats.GetValueOrDefault(m) <= 0) return;
                d.Gold -= g; d.Mats[m]--; if (d.Mats[m] <= 0) d.Mats.Remove(m);
                Inscriptions.Inscribe(it, rid, l); LifeSkills.Enchanted(m, l); Sfx.Play("level"); Sfx.Play("heal", .5f, 1.4f);   // enchanting XP; the rune may be kept (LifeSkillsHooks.cs)
                Note($"{it.Name} now bears {Inscriptions.Get(rid)?.Name} {Inscriptions.LvName(l)}", (Inscriptions.Get(rid)?.Col ?? UiTheme.Highlight).Lightened(.3f));
                Changed(it); OpenRuneTable();
            }, true);
            ib.Disabled = why != ""; ib.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter; ib.AddThemeColorOverride("font_color", why == "" ? UiTheme.Highlight : Dim); row.AddChild(ib);
        }
        v.AddChild(Btn("Leave", Close));

        // the item changed: its stats (worn), its look in the hand and on the hero, the save
        static void Changed(Item it)
        {
            _ = it; Game.RecalcTree(); Game.Notify(); Game.Save();   // (a worn piece's stats come back through the stat pipeline's gear stage)
        }
    }
}
