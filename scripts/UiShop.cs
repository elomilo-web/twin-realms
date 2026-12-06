using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

public partial class Ui
{
    // ---------------------------------------------------------------- shop and smith
    static int _stockLvl = -1; static List<Item> _stock = new();
    static int BuyPrice(Item it) => Cost(Mathf.RoundToInt(it.Value * Tune.F("shop.buyMul", 3) + Tune.F("shop.buyAdd", 12)));   // data/tuning.json "game.shop"
    // F-28: the NPC whose shop / forge is open ("" = none: plain prices). Standing with it and its town moves every price (NpcMemory).
    static string _shopNpc = "", _shopName = "";
    public static void DevShopNpc(string id) { _shopNpc = id; _shopName = NpcDb.Get(id)?.Name ?? ""; }
    /// <summary>What the open shop asks for something of this base price / pays for something of this value.</summary>
    static int Cost(int g) => Math.Max(1, Mathf.RoundToInt(g * NpcMemory.BuyMul(_shopNpc) * LifeSkills.BuyMul));   // (x the trading perk, LifeSkillsHooks.cs)
    static int Pays(int g) => g <= 0 ? 0 : Math.Max(1, Mathf.RoundToInt(g * NpcMemory.SellMul(_shopNpc) * LifeSkills.SellMul));
    static void Traded() { NpcMemory.Trade(_shopNpc); LifeSkills.Traded(); }
    public void OpenShop(string tab)
    {
        var d = Game.D; if (_stockLvl != d.Level) { _stockLvl = d.Level; _stock.Clear(); for (int i = 0; i < 6; i++) _stock.Add(Items.Roll(d.Level + 1, .2f)); }
        var v = Frame("shop", NpcDb.Get(_shopNpc) != null ? _shopName + ": wares" : "Brynn's Wares", new Vector2(720, 560), () => OpenShop(tab));
        if (NpcDb.Get(_shopNpc) is { } keeper && Mathf.Abs(NpcMemory.BuyMul(_shopNpc) - 1f) > .004f)
        { float bm = NpcMemory.BuyMul(_shopNpc); Row(v, $"{NpcMemory.Summary(keeper)}   (you pay {(bm < 1 ? "less" : "more")}, your goods fetch {(bm < 1 ? "more" : "less")})", bm < 1 ? new Color(.6f, .9f, .6f) : new Color(1f, .6f, .5f), 13); }
        var top = new HBoxContainer(); v.AddChild(top); Tabs(top, tab, ("buy", "Buy", () => OpenShop("buy")), ("sell", "Sell", () => OpenShop("sell"))); top.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }); Lbl($"{d.Gold} gold", 20, Gold, top);
        // 2026-12-06 (the owner: "crafting and buying things needs categories for items, not long lists"): both tabs are split into
        // categories (UiCats.cs: chips with counts, a search box, "Only affordable" on Buy); the category is remembered per tab
        var head = new VBoxContainer(); head.AddThemeConstantOverride("separation", 4); v.AddChild(head);
        var sc = Scroll(v, 330); var list = Inner(sc); list.AddThemeConstantOverride("separation", 6); sc.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled;
        if (tab == "buy")
        {
            var cv = CatList(head, list, "shop:buy", new[] { ("use", "Consumables"), ("gear", "Gear"), ("tools", "Tools"), ("furn", "Furniture"), ("seeds", "Seeds"), ("music", "Instruments"), ("books", "Recipe books"), ("mount", "Mounts") },
                "affordable", "Hide what you cannot pay for right now.");
            VBoxContainer use = CatBox(cv, "use"), gear = CatBox(cv, "gear"), tools = CatBox(cv, "tools"), furn = CatBox(cv, "furn"), seeds = CatBox(cv, "seeds"), music = CatBox(cv, "music"), books = CatBox(cv, "books"), mount = CatBox(cv, "mount");
            int hpc = Cost(Tune.I("shop.healthPotion", 30)), mpc = Cost(Tune.I("shop.manaPotion", 35)), hc = Cost(Tune.I("shop.horse", 350));
            AddRow(use, "Health potion  (have " + d.HpPot + ")", Colors.White, $"Buy {hpc}g", () => { if (d.Gold < hpc) { Sfx.UiError(); Note("Not enough gold", new Color(1, .5f, .5f)); return; } d.Gold -= hpc; d.HpPot++; Traded(); Sfx.Play("coin"); OpenShop(tab); }, d.Gold >= hpc, "pot:hp");
            AddRow(use, "Mana potion  (have " + d.MpPot + ")", Colors.White, $"Buy {mpc}g", () => { if (d.Gold < mpc) { Sfx.UiError(); Note("Not enough gold", new Color(1, .5f, .5f)); return; } d.Gold -= mpc; d.MpPot++; Traded(); Sfx.Play("coin"); OpenShop(tab); }, d.Gold >= mpc, "pot:mp");
            if (!d.Horse) AddRow(mount, "Horse (ride with T)", Colors.White, $"Buy {hc}g", () => { if (d.Gold < hc) { Sfx.UiError(); Note("Not enough gold", new Color(1, .5f, .5f)); return; } d.Gold -= hc; d.Horse = true; Traded(); Sfx.Play("coin"); Note("You bought a horse. Press T to ride.", Gold); OpenShop(tab); }, d.Gold >= hc);
            else Row(mount, "You have a horse. Press T to ride.", Dim, 14);
            int rodc = Cost((int)JsonUtil.F(FishDb.RodData(), "price", 120));   // the fishing rod (Fishing.cs, data/fishing.json "rod"): it goes into the Builder's Box
            if (!BuilderBox.RodOwned) AddRow(tools, $"Fishing rod (Builder's Box; take out with {Fishing.HowToTakeOut()}, attack casts)", Colors.White, $"Buy {rodc}g", () => { if (d.Gold < rodc) { Sfx.UiError(); Note("Not enough gold", new Color(1, .5f, .5f)); return; } d.Gold -= rodc; d.BoxRod = 1; Traded(); Sfx.Play("coin"); Note($"You bought a fishing rod (in the Builder's Box). Take it out with {Fishing.HowToTakeOut()}.", Gold); OpenShop(tab); }, d.Gold >= rodc);
            foreach (var cb in PetDb.Cubes)
            {   // Soul Cubes (data/pets.json "cubes"): bind a weakened monster as a pet
                var cd = cb; int cc = Cost(cd.Cost); AddRow(use, $"{cd.Name}  (have {Cubes.Count(cd.Id)})  x{cd.Mul:0.#} catch", cd.Col.Lightened(.2f), $"Buy {cc}g",
                    () => { if (d.Gold < cc) { Sfx.UiError(); Note("Not enough gold", new Color(1, .5f, .5f)); return; } d.Gold -= cc; Cubes.Give(cd.Id, 1, false); Traded(); Sfx.Play("coin"); OpenShop(tab); }, d.Gold >= cc, "cube:" + cd.Id);
            }
            Later(list, () => LifeShopRows(use, books, tab));   // (the rest over the next frames: Ui.Later) F-24/F-25: lockpicks and cooking recipe books (UiLife.cs)
            Later(list, () => InstrumentShopRows(music, tab));   // F-40: lute, flute, drum, harp (Instruments.cs, data/instruments.json)
            Later(list, () => FarmShopRows(seeds, tab));   // A-24: seeds (UiStations.cs, data/farm.json "shop")
            Later(list, () => ToolShopRows(tools, tab));   // pickaxes, axes, shovels, hoes (Tools.cs): bought into the Builder's Box
            Later(list, () => PlaceShopRows(furn, tab));  // furniture to set down (ItemPlace.cs, data/placeables.json "price")
            for (int i = 0; i < _stock.Count; i++) { int k = i; var it = _stock[i]; Later(list, () => ItemRow(gear, it, BuyPrice(it) + "g", () => { int c = BuyPrice(it); if (d.Gold < c) { Sfx.UiError(); Note("Not enough gold", new Color(1, .5f, .5f)); return; } if (d.Inv.Count >= 28) { Note("Pack is full", new Color(1, .5f, .5f)); return; } d.Gold -= c; d.Inv.Add(it); _stock.RemoveAt(k); Traded(); Sfx.Play("coin"); OpenShop(tab); }, d.Gold >= BuyPrice(it))); }
            Later(list, () => CurioRows(gear, tab));   // A-35: a pedlar's curios, now and then a named piece (UiWeaponFinds.cs, data/weapon_finds.json)
            CatDone(list, cv);
        }
        else
        {
            var cv = CatList(head, list, "shop:sell", new[] { ("gear", "Gear"), ("mats", "Materials"), ("food", "Food"), ("tools", "Tools") }, "");
            VBoxContainer gear = CatBox(cv, "gear"), mats = CatBox(cv, "mats"), food = CatBox(cv, "food"), tools = CatBox(cv, "tools");
            // gathered materials sell by the stack
            // "sell all" keeps crafting scraps (sell those one stack at a time below)
            int matGold = 0; foreach (var kv in d.Mats) if (!GatherDb.Mat(kv.Key).Scrap && !kv.Key.StartsWith("food_")) matGold += Pays(kv.Value * GatherDb.Mat(kv.Key).Value);
            if (matGold > 0) mats.AddChild(Btn($"Sell all gathered materials ({matGold}g, keeps scraps and food)", () => { d.Gold += matGold; foreach (var k in d.Mats.Keys.ToList()) if (!GatherDb.Mat(k).Scrap && !k.StartsWith("food_")) d.Mats.Remove(k); Traded(); Sfx.Play("coin"); Game.Notify(); OpenShop(tab); }, true));
            int nMat = 0;
            foreach (var kv in new List<KeyValuePair<string, int>>(d.Mats))
            {
                if (kv.Value <= 0) continue; var m = GatherDb.Mat(kv.Key); string id = kv.Key; int n = kv.Value; var box = id.StartsWith("food_") ? food : mats;
                void MatRow() => AddRow(box, $"{m.Name}  x{n}", m.Col.Lightened(0.25f), $"Sell {Pays(n * m.Value)}g", () => { d.Gold += Pays(n * m.Value); d.Mats.Remove(id); Traded(); Sfx.Play("coin"); Game.Notify(); OpenShop(tab); }, true, "mat:" + id);
                if (nMat++ < 12) MatRow(); else Later(list, MatRow);
            }
            if (d.Inv.Count > 0) gear.AddChild(Btn("Sell all Common", () => { int g = 0; d.Inv.RemoveAll(it => { if (it.Rar == 0) { g += Pays(it.Value); GemDb.ReturnAll(d, it); return true; } return false; }); d.Gold += g; if (g > 0) { Traded(); Sfx.Play("coin"); } OpenShop(tab); }, true));
            for (int i = 0; i < d.Inv.Count; i++) { var it = d.Inv[i]; void Row1() => ItemRow(gear, it, "Sell " + Pays(it.Value) + "g", () => { d.Gold += Pays(it.Value); GemDb.ReturnAll(d, it); d.Inv.Remove(it); Traded(); Sfx.Play("coin"); OpenShop(tab); }); if (i < 8) Row1(); else Later(list, Row1); }
            // 2026-12-06: life tools live in the Builder's Box (BuilderBox.cs): they sell from here, wherever the box is
            foreach (var t in BuilderBox.BoxTools.ToList())
            {
                var it = t; ItemRow(tools, it, "Sell " + Pays(it.Value) + "g", () => { d.Gold += Pays(it.Value); BuilderBox.RemoveTool(it); Traded(); Sfx.Play("coin"); Game.Notify(); OpenShop(tab); });
            }
            if (BuilderBox.RodOwned)
            {
                int rv = Pays(Mathf.Max(1, (int)JsonUtil.F(FishDb.RodData(), "price", 120) / 3));
                AddRow(tools, "Fishing Rod  (Builder's Box)", Colors.White, $"Sell {rv}g", () => { d.Gold += rv; BuilderBox.RemoveRod(); Traded(); Sfx.Play("coin"); Game.Notify(); OpenShop(tab); });
            }
            CatDone(list, cv);
        }
    }

    // ---------------------------------------------------------------- valor quartermaster (data/valor.json)
    static readonly List<Item> _lastPulls = new();
    public void OpenValor(string tab)
    {
        var d = Game.D; var v = Frame("valor", "Sera, Valor Quartermaster", new Vector2(760, 580), () => OpenValor(tab));
        var top = new HBoxContainer(); v.AddChild(top);
        Tabs(top, tab, ("gacha", "Pulls", () => OpenValor("gacha")), ("gear", "Gear", () => OpenValor("gear")), ("gold", "Gold", () => OpenValor("gold")));
        top.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }); Lbl($"{d.Valor} valor", 20, new Color(1f, .78f, .35f), top); Lbl($"   {d.Gold} gold", 18, Gold, top);
        var sc = Scroll(v, 430); var list = Inner(sc); list.AddThemeConstantOverride("separation", 6); sc.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled;
        bool Pay(int c) { if (d.Valor < c) { Sfx.UiError(); Note("Not enough valor", new Color(1, .5f, .5f)); return false; } d.Valor -= c; return true; }
        bool Room(int n) { if (d.Inv.Count + n > 28) { Note("Pack is full", new Color(1, .5f, .5f)); return false; } return true; }
        if (tab == "gacha")
        {
            Row(list, $"A sealed cache of arena spoils: one random item at your level. Every {Valor.Pity} pulls without an epic, the next is at least epic ({d.GachaPity}/{Valor.Pity}).", Parch, 16); Header("Pulls", list);
            AddRow(list, "One pull", Colors.White, $"{Valor.PullCost} valor", () => { if (!Room(1) || !Pay(Valor.PullCost)) return; _lastPulls.Clear(); var it = Valor.Pull(); d.Inv.Add(it); _lastPulls.Add(it); Sfx.Play("level"); Game.Notify(); OpenValor(tab); }, d.Valor >= Valor.PullCost);
            AddRow(list, "Ten pulls", Colors.White, $"{Valor.PullTenCost} valor", () => { if (!Room(10) || !Pay(Valor.PullTenCost)) return; _lastPulls.Clear(); for (int i = 0; i < 10; i++) { var it = Valor.Pull(); d.Inv.Add(it); _lastPulls.Add(it); } Sfx.Play("level"); Game.Notify(); OpenValor(tab); }, d.Valor >= Valor.PullTenCost);
            if (_lastPulls.Count > 0) { Header("You received", list); foreach (var it in _lastPulls) ItemRow(list, it, "", null); }
        }
        else if (tab == "gear")
        {
            Row(list, "Pick a slot and a rarity: a new item at your level.", Parch, 16); Header("Gear", list);
            foreach (var slot in Valor.GearSlots)
                for (int rar = 2; rar <= 4; rar++)
                {
                    int c = Valor.GearCost(rar); if (c <= 0) continue; string s = slot; int r = rar;
                    AddRow(list, $"{Items.RarityName(rar)} {slot}", Items.RarityColor(rar), $"{c} valor", () => { if (!Room(1) || !Pay(c)) return; var it = Valor.Gear(s, r); d.Inv.Add(it); Note("Received " + it.Name, it.Color); Sfx.Play("coin"); Game.Notify(); OpenValor(tab); }, d.Valor >= c);
                }
        }
        else
        {
            Row(list, "Trade valor for gold.", Parch, 16); Header("Gold", list); int nTr = 0;
            foreach (var (val, gold) in Valor.GoldTrades())
            { nTr++; AddRow(list, $"{gold} gold", Gold, $"{val} valor", () => { if (!Pay(val)) return; d.Gold += gold; Sfx.Play("coin"); Game.Notify(); OpenValor(tab); }, d.Valor >= val); }
            if (nTr == 0) Empty(list, "No trades on offer.");
        }
        v.AddChild(Btn("Leave", Close));
    }

    /// <summary>Panel listing every bonus you currently have, with where the numbers come from.</summary>
    public void OpenTotals()
    {
        // F-41: the third tab of the Character window (was a 620 x 600 window of its own with one framed card per bonus): one info line,
        // then the bonuses as a three-column grid of plain lines. The panel name stays "totals".
        var v = Frame("totals", "Character", new Vector2(CharW, CharH), OpenTotals); HideInfo();
        CharTabs(v, "totals");
        var dd = Game.D; int rk = Math.Clamp(dd.DuelRank, 0, DuelDb.RankCount - 1);
        var info = new HBoxContainer(); info.AddThemeConstantOverride("separation", 14); v.AddChild(info);
        Lbl($"{Races.Get(dd.Race).Name} {Classes.Get(dd.Class).Name}", UiTheme.Small, UiTheme.Accent, info);
        Lbl($"Skill tree ({dd.Tree.Count} nodes) + race + class + active buffs", UiTheme.Small, Dim, info);
        var duel = Lbl($"Soul Duels: rank {rk + 1}/{DuelDb.RankCount}, next a {DuelDb.RankTitle(rk)} (won {dd.SoulWins}, lost {dd.SoulLosses})", UiTheme.Small, GoldC, info);
        duel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; duel.HorizontalAlignment = HorizontalAlignment.Right; duel.ClipText = true; duel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        var sc = Scroll(v, 300); sc.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled; var tl = Inner(sc);
        var keys = new List<string>(); foreach (var k in TreeDb.Known) if (Mathf.Abs(Game.TS[k]) > .001f) keys.Add(k); keys.Sort();
        if (keys.Count == 0) Empty(tl, "No bonuses yet. Spend points in the skill tree.");
        var grid = new GridContainer { Columns = 3, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; grid.AddThemeConstantOverride("h_separation", 16); grid.AddThemeConstantOverride("v_separation", 1); tl.AddChild(grid);
        foreach (var k in keys) { var l = Row(grid, TreeDb.StatText(k, Game.TS[k]), Parch, 14); l.CustomMinimumSize = new Vector2(300, 0); l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; }
    }
}
