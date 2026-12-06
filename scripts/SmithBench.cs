using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// The Smithing Bench (2026-12-06, the owner: "combine all the smithing armor making into one gui and Smithing Bench"): one window with
/// tabs over every smithing job. Forge (the smith station's recipe book: gear, elemental gear, sets), Design weapon (UiForge.cs: draw a
/// weapon on a grid), Design armour (ArmorDesigner.cs), Reforge (load an owned weapon or armour piece into its designer and change it,
/// keeping its runes, gems, bonus stats and hone), Upgrade (the anvil: hone, reroll, rename, glow; UiSmith.cs), Repair (UiSmithRepair.cs),
/// Salvage (break gear into scraps), Tools (Tools.cs). Every tab is the same size and has the same tab row (SmithTabs). The old ways in
/// still work: the smithing table block (station "smith"), Dorrin's dialog (OpenSmith), the Forge block's bench row and dev calls all land
/// on a tab of this window. Crafting, forging, reforging and honing go through the smithing minigame (SmithMinigame.cs).
/// </summary>
public partial class Ui
{
    public static readonly Vector2 BenchSize = new(1240, 720);
    /// <summary>The quality tier (SmithGame) of the craft being made at the bench's Forge tab, -1 = none (UiCraft.cs Give applies it).</summary>
    static int _smithQ = -1;
    static readonly (string id, string name)[] BenchTabs =
    {
        ("forge", "Forge"), ("weapon", "Design weapon"), ("armor", "Design armour"), ("reforge", "Reforge"), ("upgrade", "Upgrade"),
        ("repair", "Repair"), ("salvage", "Salvage"), ("tools", "Tools"),
    };

    /// <summary>Opens the Smithing Bench on a tab (forge, weapon, armor, reforge, upgrade, repair, salvage, tools).</summary>
    public void OpenSmithBench(string tab = "forge")
    {
        switch (tab)
        {
            case "weapon": OpenForgeDesigner(); break;
            case "armor": OpenArmorDesigner(); break;
            case "reforge": OpenReforge(); break;
            case "upgrade": OpenSmith(); break;
            case "repair": OpenRepair(); break;
            case "salvage": OpenSalvage(); break;
            case "tools": OpenToolForge(); break;
            default: OpenStation("smith"); break;
        }
    }

    /// <summary>The bench's tab row, on top of every bench tab.</summary>
    void SmithTabs(Node v, string cur)
    {
        var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 2); v.AddChild(row);
        Lbl("SMITHING BENCH", 13, UiTheme.Highlight, row).VerticalAlignment = VerticalAlignment.Center;
        Tabs(row, cur, BenchTabs.Select(t => (t.id, t.name, (Action)(() => OpenSmithBench(t.id)))).ToArray());
        row.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore });
        Lbl($"Smithing {SmithGame.SmithLevel}   {Game.D.Gold} G", 14, Gold, row).VerticalAlignment = VerticalAlignment.Center;
    }

    // ---------------------------------------------------------------- reforge
    /// <summary>Gear that can be reforged: worn first, then the pack; weapons the weapon designer draws, armour the armour designer makes.</summary>
    static IEnumerable<Item> Reforgeable(PlayerStats d) =>
        d.Eq.Values.Where(x => x != null).Cast<Item>().Distinct().Concat(d.Inv)
            .Where(it => it.Tool == null && ((it.Slot == "weapon" && ForgeDesign.Types().Contains(it.Wt ?? "")) || ArmorDesign.Slots.Contains(it.Slot)));

    /// <summary>The Reforge tab: pick a piece; it opens in its designer with its own shape (a forged / designed one) or its type's template.</summary>
    public void OpenReforge()
    {
        var d = Game.D; var v = Frame("reforge", "Smithing Bench", BenchSize, OpenReforge); HideTip(); SmithTabs(v, "reforge");
        CraftHint(v, "Reforge: put a weapon or armour piece in its designer, reshape it and change its materials, then reforge it at the anvil (the smithing minigame). It keeps its runes, gems, bonus stats, hone and name; the reforge costs 40% of a new piece's materials and gold.", 13);
        var sc = Scroll(v, 560); sc.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled; var g = new GridContainer { Columns = 2 }; g.AddThemeConstantOverride("h_separation", 12); g.AddThemeConstantOverride("v_separation", 6); Inner(sc).AddChild(g);
        int n = 0;
        foreach (var it0 in Reforgeable(d))
        {
            var it = it0; n++; bool worn = d.Eq.Values.Contains(it);
            var card = CardBox(g); card.CustomMinimumSize = new Vector2(580, 0); var h = new HBoxContainer(); h.AddThemeConstantOverride("separation", 8); card.AddChild(h);
            var cell = new ItemSlot { Item = it, CustomMinimumSize = new Vector2(48, 48) }; cell.Hover += on => ShowTip(on ? it : null, cell, null); h.AddChild(cell);
            var l = Lbl(it.Name + (worn ? "   (worn)" : "") + "\n" + (it.Slot == "weapon" ? (ForgeDesign.Has(it) ? "Designed at the bench" : "Starts from its type's template") : (ArmorDesign.Has(it) ? "Designed at the bench" : "Starts from its slot's template")), 13, it.Color, h);
            l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            h.AddChild(Btn("Reforge", () => StartReforge(it), true));
        }
        if (n == 0) CraftHint(v, "Nothing to reforge: weapons (melee, staves, wands) and armour (body, head, hands, feet, cape) can be.", 14);
    }
    void StartReforge(Item it)
    {
        HideTip(); Sfx.Play("click");
        if (it.Slot == "weapon")
        {
            ForgeEdit.Design = ForgeDesign.Of(it)?.Copy() ?? ForgeDesign.For(it.Wt ?? "sword"); ForgeEdit.Design.Wt = it.Wt ?? ForgeEdit.Design.Wt;
            ForgeEdit.Reforge = it; ForgeEdit.Name = BareName(SmithGame.StripQuality(it.Name)); ForgeEdit.Dirty = true; OpenForgeDesigner();
        }
        else
        {
            ArmorEdit.Design = ArmorDesign.Of(it)?.Copy() ?? ArmorDesign.For(it.Slot); ArmorEdit.Reforge = it; ArmorEdit.Name = ArmorDesign.UserName(it); OpenArmorDesigner();
        }
    }
    /// <summary>A reforge's price: 40% of the design's gold and materials (rounded up).</summary>
    static (int gold, Dictionary<string, int> mats) ReforgeCost((int gold, Dictionary<string, int> mats) full)
        => (Mathf.CeilToInt(full.gold * .4f), full.mats.ToDictionary(kv => kv.Key, kv => Math.Max(1, Mathf.CeilToInt(kv.Value * .4f))));
    /// <summary>A failed piece: half its materials (rounded down) are lost; the gold is kept.</summary>
    static void LoseHalf(Dictionary<string, int> mats) { var half = mats.Where(kv => kv.Value / 2 > 0).ToDictionary(kv => kv.Key, kv => kv.Value / 2); if (CanPay(half)) Pay(half); }
    /// <summary>Is the piece still the hero's (worn, in the pack)?</summary>
    static bool OwnsPiece(Item? it) => it != null && (Game.D.Inv.Contains(it) || Game.D.Eq.Values.Contains(it));

    /// <summary>Puts a reforged weapon's new shape into the old item: type, size, design and base damage change; its identity stays.</summary>
    static void ReforgeWeapon(Item it, ForgeDesign fd, string name, int quality)
    {
        var fresh = fd.MakeItem(it.Lvl, name);
        float hone = Mathf.Pow(1 + Affixes.HonePer, it.Up);
        it.Wt = fresh.Wt; it.Two = fresh.Two; it.Size = fresh.Size; it.Forge = fresh.Forge; it.Model = null;
        it.Rar = Math.Max(it.Rar, fresh.Rar); it.Elem = fresh.Elem ?? it.Elem;
        it.Dmg = Math.Max(1, Mathf.RoundToInt(fresh.Dmg * hone)); if (fresh.Mp > it.Mp) it.Mp = fresh.Mp;
        string up = it.Up > 0 ? $" +{it.Up}" : "";
        var tmp = new Item { Dmg = it.Dmg, Mp = it.Mp, Rar = it.Rar, Name = fresh.Name }; SmithGame.Apply(tmp, quality);
        it.Dmg = tmp.Dmg; it.Mp = tmp.Mp; it.Rar = tmp.Rar; it.Name = tmp.Name + up;
    }

    // ---------------------------------------------------------------- salvage
    /// <summary>The Salvage tab: break pack gear into scraps (data/loot.json scraps), socketed gems come back.</summary>
    public void OpenSalvage()
    {
        var d = Game.D; var v = Frame("salvage", "Smithing Bench", BenchSize, OpenSalvage); HideTip(); SmithTabs(v, "salvage");
        CraftHint(v, "Salvage breaks a piece from your pack into scraps for crafting and honing; gems in it come back. Worn gear is not listed: take it off first.", 13);
        var list = d.Inv.Where(x => x.Tool == null && !x.Unique).ToList();
        var top = new HBoxContainer(); top.AddThemeConstantOverride("separation", 10); v.AddChild(top);
        void Salvage(Item it)
        {
            GemDb.ReturnAll(d, it); foreach (var (id, c) in LootTables.Scraps(it)) d.Mats[id] = d.Mats.GetValueOrDefault(id) + c;
            d.Inv.Remove(it); LifeSkills.Award("smithing", 2 + it.Rar);
        }
        int commons = list.Count(x => x.Rar == 0 && x.Set == null);
        var all = Btn($"Salvage every Common piece ({commons})", () =>
        {
            int n = 0; foreach (var it in list.Where(x => x.Rar == 0 && x.Set == null).ToList()) { Salvage(it); n++; }
            if (n > 0) { Sfx.Play("hit"); Note($"Salvaged {n} pieces", UiTheme.Highlight); Game.Notify(); Game.Save(); }
            OpenSalvage();
        }, true); all.Disabled = commons == 0; top.AddChild(all);
        var sc = Scroll(v, 520); sc.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled; var box = Inner(sc); box.AddThemeConstantOverride("separation", 6);
        if (list.Count == 0) CraftHint(box, "Nothing in your pack to salvage.", 14);
        foreach (var it0 in list)
        {
            var it = it0; var scr = LootTables.Scraps(it);
            ItemRow(box, it, "Salvage", () =>
            {
                Salvage(it); Sfx.Play("hit"); Note($"Salvaged {it.Name}: " + string.Join(", ", scr.Select(kv => $"{kv.Value} {GatherDb.Mat(kv.Key).Name}")), UiTheme.Highlight);
                Game.Notify(); Game.Save(); OpenSalvage();
            });
        }
    }

    // ---------------------------------------------------------------- named designs (PlayerStats.SmithDesigns)
    /// <summary>The save / load row of a designer: a list of the saved designs of this kind ("F1;" weapons, "A1;" armour), Load, Save, Delete.</summary>
    void DesignLibrary(Node parent, string prefix, string curName, Func<string> encode, Action<string> load)
    {
        var d = Game.D; d.SmithDesigns ??= new();
        var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 6); parent.AddChild(row);
        var names = d.SmithDesigns.Where(kv => kv.Value.StartsWith(prefix)).Select(kv => kv.Key).OrderBy(x => x).ToList();
        var ob = new OptionButton { FocusMode = Control.FocusModeEnum.None, CustomMinimumSize = new Vector2(180, 0), ClipText = true };
        ob.AddItem(names.Count == 0 ? "(no saved designs)" : "Saved designs..."); ob.SetItemMetadata(0, "");
        for (int i = 0; i < names.Count; i++) { ob.AddItem(names[i]); ob.SetItemMetadata(i + 1, names[i]); }
        ob.ItemSelected += i => { string nm = ob.GetItemMetadata((int)i).AsString(); if (nm != "" && d.SmithDesigns.TryGetValue(nm, out var code)) { Sfx.Play("click"); load(code); Note($"Loaded the design {nm}", UiTheme.Highlight); } };
        row.AddChild(ob);
        row.AddChild(Btn("Save design", () =>
        {
            string nm = (curName ?? "").Trim(); if (nm == "") { Note("Type a name first", new Color(1, .6f, .5f)); Sfx.UiError(); return; }
            if (!d.SmithDesigns.ContainsKey(nm) && d.SmithDesigns.Count >= 60) { Note("60 designs saved: delete one first", new Color(1, .6f, .5f)); Sfx.UiError(); return; }
            d.SmithDesigns[nm] = encode(); Sfx.Play("click"); Note($"Design saved: {nm}", UiTheme.Highlight); Game.Save();
        }, true));
        var del = Btn("Delete", () => { string nm = (curName ?? "").Trim(); if (d.SmithDesigns.Remove(nm)) { Note($"Deleted the design {nm}", Dim); Game.Save(); } }, true);
        del.TooltipText = "Deletes the saved design with the name typed in the name box"; row.AddChild(del);
    }
}
