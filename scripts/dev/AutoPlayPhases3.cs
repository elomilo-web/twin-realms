using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;

namespace TwinRealms;

/// <summary>
/// AutoPlay round 16: what players do that the bot never touched. inventory (the pack by its own clicks), craft (every station and
/// cooking), quest (accept, do, turn in at the giver), fish (rod and boat), pet (catch with a Soul Cube, follow, fight) and save (save,
/// quit to title, play the slot again and compare everything). Each step that cannot run says why in the report's COVERAGE list.
/// </summary>
public partial class AutoPlay
{
    // ================================================================ shared helpers
    static IEnumerable<Node> Descendants(Node? root)
    {
        if (root == null || !IsInstanceValid(root)) yield break;
        foreach (var c in root.GetChildren()) { yield return c; foreach (var g in Descendants(c)) yield return g; }
    }
    /// <summary>Every word a window shows (labels, rich labels, buttons), joined.</summary>
    static string AllText(Node? root) => string.Join(" | ", Descendants(root).Select(n => n switch { Label l => l.Text, RichTextLabel r => r.GetParsedText(), Button b => b.Text, _ => "" }).Where(s => s != ""));
    static readonly JsonSerializerOptions _snapOpt = new() { IncludeFields = true };
    static string J(object? o) => JsonSerializer.Serialize(o, _snapOpt);
    /// <summary>A multiset of items as sorted JSON (order does not count, every number does).</summary>
    static string Bag(IEnumerable<Item?> items) => string.Join(" | ", items.Where(i => i != null).Select(i => J(i)).OrderBy(s => s, StringComparer.Ordinal));
    static string Dict<T>(IEnumerable<KeyValuePair<string, T>>? m) => m == null ? "" : string.Join(", ", m.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + J(k.Value)));
    /// <summary>The hero's numbers the pack shows: what equipping must change.</summary>
    static string StatSig(PlayerStats d) => $"dmg {d.WpnDmg():0.0} def {d.Defense()} crit {d.CritChance() * 100:0.0}% sp {d.SpellPow():0.00} hp {d.MaxHp()} mp {d.MaxMp()}";
    /// <summary>Every item the hero holds (pack, worn, home storage) by reference: nothing may duplicate or vanish.</summary>
    static List<Item> AllItems(PlayerStats d) => d.Inv.Concat(d.Eq.Values.Where(i => i != null).Select(i => i!)).Concat(d.Stash ?? new()).Concat(d.BoxTools ?? new()).ToList();
    /// <summary>What a recipe or a catch can give: the pack, materials (minus some), gems, cubes, potions, tools, boxes, cards.</summary>
    static string Goods(PlayerStats d, ICollection<string>? skip = null) =>
        $"inv {d.Inv.Count} [{string.Join(",", d.Inv.Select(i => i.Name))}] mats {Dict(d.Mats.Where(k => k.Value > 0 && (skip == null || !skip.Contains(k.Key))))} gems {Dict(d.Gems)} cubes {Dict(d.Cubes)} pots {d.HpPot}/{d.MpPot} gold {d.Gold} box {Dict(d.BoxMats)} tools {string.Join(",", d.Tools)} cards {Dict(d.Cards)} rod {d.Rod} pick {d.Pick} pets {d.Pets.Count} recipes {d.Recipes?.Count ?? 0}";
    /// <summary>An item the class can use (proficiency), for this slot; null after a dozen rolls that it cannot.</summary>
    static Item? RollUsable(PlayerStats d, string slot, string? wt = null, bool? two = null)
    {
        for (int i = 0; i < 16; i++)
        {
            var it = Items.Roll(Math.Max(1, d.Level), 0, slot, rarity: Math.Max(d.PickRar, 1), wt: wt);
            if (Proficiency.Why(d, it) != null || it.Tool != null) continue;
            if (two != null && it.Two != two && i < 12) continue;
            return it;
        }
        return null;
    }
    /// <summary>A visible dialog option or button whose words contain this (option buttons are numbered: "1.  Show me your wares").</summary>
    static Button? ButtonWith(Node? root, string words, string? not = null) =>
        Buttons(root).FirstOrDefault(b => ButtonText(b).Contains(words, StringComparison.OrdinalIgnoreCase) && (not == null || !ButtonText(b).Contains(not, StringComparison.OrdinalIgnoreCase)));

    // ================================================================ inventory
    async Task PhaseInventory()
    {
        var d = Game.D;
        if (Dungeon.Active || !HasHero) { Cover("inventory", "skipped: in a dungeon or no hero"); return; }
        if (P.InBoat != null || P.Mounted) await TapA(P.InBoat != null ? Inputs.Use : Inputs.Mount);
        // room in the pack for the unequips (a full pack is its own rule: "Pack is full")
        while (d.Inv.Count > 20) { var x = d.Inv[^1]; d.Inv.RemoveAt(d.Inv.Count - 1); d.Stash.Add(x); }
        // gear in every slot the class can wear (a fresh hero wears little): granted as worn, as found loot would be
        var given = new List<string>();
        foreach (var slot in PlayerStats.Slots)
        {
            if (d.Eq.GetValueOrDefault(slot) != null) continue;
            if (slot == "shield" && d.Eq.GetValueOrDefault("weapon")?.Two == true) continue;
            if (RollUsable(d, slot, two: slot == "weapon" ? false : null) is { } it) { d.Eq[slot] = it; given.Add($"{slot}: {it.Name}"); }
        }
        Game.Notify(); if (given.Count > 0) Timeline("dev: gear given as worn: " + string.Join(", ", given));
        if (!await OpenByKey("pack", Inputs.Pack)) { Cover("inventory", "skipped: the pack key did not open the pack"); return; }
        await PackReady();
        int all0 = AllItems(d).Count;

        // ---- unequip and re-equip every worn slot by clicking it (the worn cell, then the item's cell in the pack)
        int okSlots = 0; var badSlots = new List<string>();
        foreach (var slot in PlayerStats.Slots)
        {
            if (Left < 60) { Timeline("inventory: the slots cut short for time"); break; }
            var it = d.Eq.GetValueOrDefault(slot); if (it == null) continue;
            if (Proficiency.Why(d, it) is { } noUse) { Timeline($"inventory: {slot} holds {it.Name}, which the class cannot use ({noUse}): not taken off (it could not go back on)"); continue; }
            if (it.Slot != slot) { Timeline($"inventory: {slot} holds {it.Name} (a {it.Slot}: an off-hand weapon), not clicked"); continue; }
            string sig0 = StatSig(d);
            var cell = Descendants(OpenPanel()).OfType<ItemSlot>().FirstOrDefault(c => c.Empty == slot);
            if (cell == null) { Issue("medium", "pack_slot_missing", $"the pack shows no worn cell for '{slot}'"); continue; }
            await Click(cell, "pack: take off " + slot);
            if (!await Until(() => d.Eq.GetValueOrDefault(slot) == null, 1.5f, .05f)) { Issue("high", "unequip_failed", $"clicking the worn {slot} ({it.Name}) did not take it off"); badSlots.Add(slot); continue; }
            await Wait(.15f);
            int inPack = d.Inv.Count(x => ReferenceEquals(x, it));
            if (inPack != 1) Issue("high", inPack == 0 ? "item_vanished" : "item_duplicated", $"taking off {it.Name} ({slot}) put it in the pack {inPack} times");
            string sigOff = StatSig(d);
            // (a worn-out item gives no stats while worn, A-13: taking it off changes nothing; round 17's dmg 2 katana was one)
            if (Durability.Broken(it)) Timeline($"inventory: {it.Name} is worn out (no stats while worn): the stat change is not judged");
            else if (sigOff == sig0 && (it.Dmg != 0 || it.Def != 0 || it.Hp != 0 || it.Mp != 0)) Issue("medium", "gear_no_stat_change", $"taking off {it.Name} ({slot}: dmg {it.Dmg} def {it.Def} hp {it.Hp} mp {it.Mp}) did not change the hero's numbers ({sig0})");
            var back = Descendants(OpenPanel()).OfType<ItemSlot>().FirstOrDefault(c => ReferenceEquals(c.Item, it) && c.Empty == "");
            if (back == null) { Issue("high", "pack_item_not_shown", $"{it.Name} is in the pack but no pack cell shows it"); d.Eq[slot] = it; d.Inv.Remove(it); badSlots.Add(slot); continue; }
            await Click(back, "pack: wear " + it.Name);
            if (!await Until(() => ReferenceEquals(d.Eq.GetValueOrDefault(slot), it), 1.5f, .05f)) { Issue("high", "equip_failed", $"clicking {it.Name} in the pack did not put it back on ({slot}); last note '{Ui.LastNote}'"); d.Inv.Remove(it); d.Eq[slot] = it; Game.Notify(); badSlots.Add(slot); await Ui0Refresh(); continue; }
            await Wait(.15f);
            if (d.Inv.Any(x => ReferenceEquals(x, it))) Issue("high", "item_duplicated", $"{it.Name} is worn ({slot}) and still in the pack");
            if (StatSig(d) != sig0) Issue("medium", "gear_stats_not_restored", $"taking off and putting back {it.Name} ({slot}) left the numbers at {StatSig(d)} (were {sig0})");
            okSlots++;
        }
        if (AllItems(d).Count != all0) Issue("high", AllItems(d).Count > all0 ? "item_duplicated" : "item_vanished", $"the hero held {all0} items before the slot clicks and {AllItems(d).Count} after");
        Did($"pack: {okSlots} worn slots taken off and put back by clicks{(badSlots.Count > 0 ? ", failed: " + string.Join(", ", badSlots) : "")}");
        Cover("equip / unequip each slot", $"ran: {okSlots} slots" + (badSlots.Count > 0 ? $", {badSlots.Count} failed" : ""));

        // ---- swap weapons: a second weapon of the same kind, worn by a click, then the first again
        Item? spare = null;
        var w0 = d.Eq.GetValueOrDefault("weapon");
        if (w0 != null && Left > 45 && d.Inv.Count < 27)
        {
            spare = RollUsable(d, "weapon", w0.Wt, w0.Two);
            if (spare != null)
            {
                d.Inv.Insert(0, spare); Game.Notify(); await Ui0Refresh();   // (a weapon found: first in the pack, as the sort keeps nothing in order)
                string sig0 = StatSig(d);
                var c1 = Descendants(OpenPanel()).OfType<ItemSlot>().FirstOrDefault(c => ReferenceEquals(c.Item, spare) && c.Empty == "");
                if (c1 != null) await Click(c1, "pack: wear the spare weapon");
                bool swapped = await Until(() => ReferenceEquals(d.Eq.GetValueOrDefault("weapon"), spare), 1.5f, .05f);
                if (!swapped) Issue("high", "weapon_swap_failed", $"clicking {spare.Name} in the pack did not wear it (still {d.Eq.GetValueOrDefault("weapon")?.Name}); last note '{Ui.LastNote}'");
                else
                {
                    await Wait(.15f);
                    if (d.Inv.Count(x => ReferenceEquals(x, w0)) != 1) Issue("high", "item_vanished", $"swapping weapons: {w0.Name} is not in the pack once ({d.Inv.Count(x => ReferenceEquals(x, w0))})");
                    if (StatSig(d) == sig0 && spare.Dmg != w0.Dmg) Issue("medium", "gear_no_stat_change", $"swapping {w0.Name} (dmg {w0.Dmg}) for {spare.Name} (dmg {spare.Dmg}) did not change the numbers");
                    var c2 = Descendants(OpenPanel()).OfType<ItemSlot>().FirstOrDefault(c => ReferenceEquals(c.Item, w0) && c.Empty == "");
                    if (c2 != null) await Click(c2, "pack: wear the first weapon again");
                    if (!await Until(() => ReferenceEquals(d.Eq.GetValueOrDefault("weapon"), w0), 1.5f, .05f)) { Issue("high", "weapon_swap_failed", $"clicking {w0.Name} did not wear it again"); d.Inv.Remove(w0); if (d.Eq["weapon"] is { } cur) d.Inv.Add(cur); d.Eq["weapon"] = w0; Game.Notify(); await Ui0Refresh(); }
                    else Did($"swapped weapons {w0.Name} -> {spare.Name} -> back");
                }
                Cover("swap weapons", swapped ? "ran" : "ran: failed");
            }
            else Cover("swap weapons", "skipped: no second weapon of the class's kind rolled");
        }
        else Cover("swap weapons", w0 == null ? "skipped: no weapon worn" : "skipped: time or a full pack");

        // ---- sort: the same items after, in the game's order (rarity, then slot)
        if (Left > 35 && FindButton(OpenPanel(), "Sort") is { } sortB)
        {
            var before = d.Inv.ToList();
            await Click(sortB, "pack: sort"); await Wait(.3f);
            bool same = before.Count == d.Inv.Count && before.All(x => d.Inv.Count(y => ReferenceEquals(x, y)) == before.Count(y => ReferenceEquals(x, y)));
            if (!same) Issue("high", before.Count > d.Inv.Count ? "item_vanished" : "item_duplicated", $"Sort changed the pack's items ({before.Count} -> {d.Inv.Count})");
            bool ordered = true; for (int i = 1; i < d.Inv.Count; i++) { var a = d.Inv[i - 1]; var b = d.Inv[i]; if (a.Rar < b.Rar || (a.Rar == b.Rar && string.Compare(a.Slot, b.Slot, StringComparison.Ordinal) > 0)) ordered = false; }
            if (!ordered) Issue("low", "sort_unordered", "after Sort the pack is not in rarity-then-slot order");
            Did($"sorted the pack ({d.Inv.Count} items)"); Cover("sort", "ran");
        }
        else Cover("sort", "skipped: time or no Sort button");
        Cover("split a stack", "skipped: items do not stack in this game (materials stack by count and have no split)");

        // ---- drop by right-click, step away, come back and pick it up
        if (spare != null && d.Inv.Any(x => ReferenceEquals(x, spare)) && Left > 30)
        {
            var c3 = Descendants(OpenPanel()).OfType<ItemSlot>().FirstOrDefault(c => ReferenceEquals(c.Item, spare) && c.Empty == "");
            if (c3 != null) await Click(c3, "pack: drop the spare weapon", right: true);
            bool dropped = await Until(() => !d.Inv.Any(x => ReferenceEquals(x, spare)), 1.5f, .05f);
            await CloseMenu("pack");
            Loot? lo = dropped ? GetTree().GetNodesInGroup("loot").OfType<Loot>().FirstOrDefault(l => IsInstanceValid(l) && ReferenceEquals(l.Item, spare)) : null;
            if (!dropped) Issue("high", "drop_failed", $"right-clicking {spare.Name} in the pack did not drop it");
            else if (lo == null) Issue("high", "item_vanished", $"{spare.Name} left the pack by a drop but no drop lies on the ground");
            else
            {
                var at = lo.GlobalPosition; var away = P.GlobalPosition - P.Facing() * 5f;
                await MoveTo(away, 1.2f, 8f, sprint: false, shortcut: false, label: "away from the drop", report: false);
                await MoveTo(() => IsInstanceValid(lo) ? lo.GlobalPosition : at, 1.2f, 10f, sprint: false, shortcut: false, label: "the dropped weapon");
                bool back = await Until(() => d.Inv.Any(x => ReferenceEquals(x, spare)), 3f);
                if (!back) Issue("high", "drop_not_picked_up", $"walking away from the dropped {spare.Name} and back did not pick it up (hold {(IsInstanceValid(lo) ? lo.Hold.ToString() : "gone")}, {Flat(at - P.GlobalPosition):0.0} m away, pickup filter {(Loot.Wanted(spare) ? "takes it" : "skips it")})", shotOk: true);
                else Did($"dropped {spare.Name}, stepped away, picked it up again");
                Cover("drop and pick up", back ? "ran" : "ran: not picked up");
            }
        }
        else { Cover("drop and pick up", "skipped: no spare item or no time"); if (Ui.AnyOpen) await CloseMenu("pack"); }

        // ---- sell one item at the merchant
        await SellOne(spare != null && d.Inv.Any(x => ReferenceEquals(x, spare)) ? spare : d.Inv.FirstOrDefault(x => x.Tool == null));
        if (Ui.AnyOpen) await CloseMenu("inventory");
    }
    /// <summary>The pack's Items tab with neither Disassemble nor Hold to place switched on (both are kept between openings).</summary>
    async Task PackReady()
    {
        for (int k = 0; k < 3; k++)
        {
            var p = OpenPanel(); if (p == null) return;
            if (Descendants(p).OfType<Label>().Any(l => l.Text == "Disassemble ON") && FindButton(p, "Disassemble") is { } dis) { await Click(dis, "pack: Disassemble off"); await Wait(.3f); continue; }
            if (Buttons(p).FirstOrDefault(b => ButtonText(b) == "Hold to place: ON") is { } hold) { await Click(hold, "pack: Hold to place off"); await Wait(.3f); continue; }
            if (Buttons(p).FirstOrDefault(b => ButtonText(b) == "Items") is { } items) { await Click(items, "pack: Items tab"); await Wait(.3f); }
            return;
        }
    }
    /// <summary>The pack rebuilt after the bot changed the hero's items by code (a player's pack is always current).</summary>
    async Task Ui0Refresh() { if (Ui.AnyOpen && Ui.I!.PanelName == "pack") { Ui.I.OpenPack(); await Wait(.2f); } }

    async Task SellOne(Item? it)
    {
        var d = Game.D;
        if (it == null || Left < 25) { Cover("sell an item", it == null ? "skipped: nothing to sell" : "skipped: time"); return; }
        var shop = GetTree().GetNodesInGroup("npcs").OfType<Npc>().Where(n => IsInstanceValid(n) && n.CanInteract && n.Role == "shop").OrderBy(n => Flat(n.GlobalPosition - P.GlobalPosition)).FirstOrDefault();
        if (shop == null) { Cover("sell an item", "skipped: no merchant (role shop) in the world"); return; }
        if (P.Sneaking) await TapA(Inputs.Sneak);
        if (!await UseThing(shop, shop.NpcName + " (shop)", () => Ui.AnyOpen && Ui.I!.PanelName == "dialog", arrive: 2.2f, timeout: Mathf.Min(40f, Left - 12f))) { Cover("sell an item", "skipped: could not reach the merchant"); return; }
        await Wait(.4f);
        if (ButtonWith(OpenPanel(), "wares") is not { } wares) { Issue("medium", "shop_no_wares", $"{shop.NpcName} (shop) offers no 'Show me your wares'"); await CloseMenu("shop"); return; }
        await Click(wares, "shop: wares"); await Wait(.4f);
        if (Buttons(OpenPanel()).FirstOrDefault(b => ButtonText(b) == "Sell") is not { } sellTab) { Issue("medium", "shop_no_sell_tab", "the shop has no Sell tab"); await CloseMenu("shop"); return; }
        d.Inv.Remove(it); d.Inv.Insert(0, it);   // (the first rows are built at once, the rest a frame later)
        await Click(sellTab, "shop: Sell tab"); await Wait(.5f);
        // the row of this item: a "Sell Ng" button beside its name
        Button? sb = null;
        // (round 17: climbing three parents reached the whole list, so the first material row "matched" and a material was sold: the row
        // is the nearest parent holding exactly one Sell button)
        static bool IsSell(Button b) => ButtonText(b).StartsWith("Sell ") && ButtonText(b).EndsWith("g") && !ButtonText(b).StartsWith("Sell all");
        foreach (var b in Buttons(OpenPanel()).Where(IsSell))
        {
            Node? row = b.GetParent();
            while (row != null && Descendants(row).OfType<Button>().Count(IsSell) == 1)
            {
                if (Descendants(row).OfType<Label>().Any(l => l.Text.Contains(it.Name))) { sb = b; break; }
                row = row.GetParent();
            }
            if (sb != null) break;
        }
        if (sb == null) { Issue("medium", "shop_item_not_listed", $"the shop's Sell tab shows no row for {it.Name} (pack {d.Inv.Count})", shotOk: true); await CloseMenu("shop"); Cover("sell an item", "ran: the item was not listed"); return; }
        int price = int.TryParse(new string(ButtonText(sb).Where(char.IsDigit).ToArray()), out int pr) ? pr : -1;
        if (Ui.I!.DevReveal(sb)) { Timeline($"shop: showed the category of {it.Name}"); await Wait(.2f); }   // (the Sell tab is in categories, UiCats.cs)
        int gold0 = d.Gold, all0 = AllItems(d).Count;
        await Click(sb, "shop: sell " + it.Name); await Wait(.4f);
        await Shot("shop_sold");
        bool gone = !AllItems(d).Any(x => ReferenceEquals(x, it));
        if (!gone) Issue("high", "sell_failed", $"selling {it.Name} for {price}g left it with the hero");
        if (price >= 0 && d.Gold != gold0 + price) Issue("high", "sell_wrong_gold", $"selling {it.Name} for {price}g changed gold {gold0} -> {d.Gold}");
        if (AllItems(d).Count != all0 - 1) Issue("high", "item_vanished", $"selling one item changed the hero's item count {all0} -> {AllItems(d).Count}");
        Did($"sold {it.Name} for {price}g at {shop.NpcName}: gold {gold0} -> {d.Gold}");
        Cover("sell an item", "ran");
        await CloseMenu("shop");
    }

    // ================================================================ craft
    async Task PhaseCraft()
    {
        var d = Game.D;
        if (Dungeon.Active || !HasHero || BlockWorld.I?.Area is null) { Cover("craft", "skipped: in a dungeon or no block world"); return; }
        var (spot, spotT) = await WalkableOpenGround(0, 9, 30f, "a crafting spot"); await MoveTo(spot, 3f, spotT, label: "a crafting spot");
        await Until(() => P.IsOnFloor(), 2f);
        while (d.Inv.Count > 24) { var x = d.Inv[^1]; d.Inv.RemoveAt(d.Inv.Count - 1); d.Stash.Add(x); }   // room for crafted gear
        Stations.Load();
        var order = new[] { "hand", "table", "smith", "jeweler", "alchemy", "rune" };
        foreach (var st in order)
        {
            if (Left < 15) { Cover("craft at " + st, "skipped: time"); continue; }
            if (!Stations.All.TryGetValue(st, out var def)) { Cover("craft at " + st, "skipped: no such station"); continue; }
            if (def.Tabs.Length == 0) { Cover("craft at " + st, "skipped: no recipe list"); continue; }
            // the Smithing Bench smiths every craft through its minigame (SmithMinigame.cs): the bot's dev path finishes it at once with a
            // good score (a success), so the crafted piece arrives as the click lands
            SmithGame.DevAuto = true;
            try { await CraftAt(def); }
            catch (ObjectDisposedException e) { Timeline($"craft {st}: a node was freed ({e.Message}); next station"); }
            finally { SmithGame.DevAuto = false; }
        }
        Cover("forge", "skipped: the forge is the weapon designer, not a recipe list");
        Cover("skill crafting table", "skipped: Spellcraft (tested by the menus phase), not a recipe list");
        if (Left > 12) await CookOne(); else Cover("cooking", "skipped: time");
        if (Ui.AnyOpen) await CloseMenu("craft");
    }

    /// <summary>Sets a block on the free cell about 2 m in front of the hero (on the ground); null when no free cell.</summary>
    Vector3I? PutBlockAhead(byte id)
    {
        if (BlockWorld.I?.Area is not { } a || id == 0) return null;
        // ahead of the camera, not the body (round 17: the block went where the hero faced, the crosshair looked elsewhere, and one
        // 0.5 rad turn per try was too little to bring it round)
        var fwd = new Vector3(-Mathf.Sin(Yaw), 0, -Mathf.Cos(Yaw));
        foreach (float dist in new[] { 2f, 2.6f, 1.6f })
        {
            var at = P.GlobalPosition + fwd * dist; int x = Blocks.Cell(at.X), z = Blocks.Cell(at.Z), y0 = Blocks.Cell(P.GlobalPosition.Y + .2f);
            // the hero's own level first (round 23: the Jeweler's Table went one down into a dip at 2.6 m, and the crosshair never found it)
            foreach (int dy in new[] { 0, 1, -1, 2 })
            {
                int y = y0 + dy; if (a.Get(x, y, z) != 0 || a.Get(x, y - 1, z) == 0) continue;
                BlockWorld.I.Change(x, y, z, id); return new Vector3I(x, y, z);
            }
        }
        return null;
    }

    async Task CraftAt(Stations.Def def)
    {
        var d = Game.D; string st = def.Id;
        // a recipe to make: the first one the list allows, its materials granted (gathering is the loot phase's)
        string? tab = null; (string Title, Dictionary<string, int> Cost, string Btn, string? Blocked) rec = default;
        int grid = Math.Clamp(def.Grid, 2, 3);
        foreach (var t in def.Tabs)
        {
            var list = Ui.I!.DevRecipes(t).Where(r => r.Blocked == null && r.Cost.Count > 0 && r.Cost.Count <= grid * grid).ToList();
            if (list.Count == 0) continue;
            tab = t; rec = list[Rng.Next(Math.Min(3, list.Count))]; break;
        }
        if (tab == null) { Cover("craft at " + st, "skipped: no recipe the hero may make (all blocked)"); return; }
        foreach (var (m, n) in rec.Cost) d.Mats[m] = d.Mats.GetValueOrDefault(m) + n;
        Game.Notify();
        Timeline($"craft {st}: dev: granted {string.Join(", ", rec.Cost.Select(kv => $"{kv.Value} {kv.Key}"))} for '{rec.Title}' ({Stations.TabName(tab)})");
        // open the station as a player does: hand crafting from the pack's Crafting button, a station by Interact on its block
        Vector3I? cell = null; bool byPlayer = false;
        try
        {
            if (st == "hand")
            {
                if (await OpenByKey("pack", Inputs.Pack) && FindButton(OpenPanel(), "Crafting") is { } cb) { await Click(cb, "pack: Crafting"); await Wait(.4f); }
                if (Ui.AnyOpen && Ui.I!.PanelName == "craft" && AllText(OpenPanel()).Contains(def.Name)) byPlayer = true;
                else if (Ui.AnyOpen && Ui.I!.PanelName == "craft" && FindButton(OpenPanel(), "Hand crafting") is { } hb) { await Click(hb, "craft: Hand crafting"); await Wait(.4f); byPlayer = AllText(OpenPanel()).Contains(def.Name); }
            }
            else
            {
                if (Ui.AnyOpen) await CloseMenu("before " + st);
                cell = PutBlockAhead(Blocks.Id(def.Block));
                if (cell == null) { Cover("craft at " + st, "skipped: no free cell for its block"); return; }
                Timeline($"craft {st}: dev: set a {def.Block} block at {cell} (as a placed station)"); await Wait(.3f);
                await AimAtBlock(cell.Value, def.Name);
                await TapA(Inputs.Use);
                byPlayer = await Until(() => Ui.AnyOpen && Ui.I!.PanelName == "craft", 1.5f, .05f);
                if (!byPlayer) Issue("medium", "station_use_failed", $"Interact facing the {def.Name} block ({Flat(Blocks.Centre(cell.Value.X, cell.Value.Y, cell.Value.Z) - P.GlobalPosition):0.0} m) did not open it; prompt '{P.Prompt}'", shotOk: true);
            }
            if (!byPlayer) { if (Ui.AnyOpen) Ui.I!.Close(); Ui.I!.OpenStation(st, tab); await Wait(.4f); Timeline($"craft {st}: opened by code"); }
            if (!Ui.AnyOpen || Ui.I!.PanelName != "craft") { Issue("high", "station_window_failed", $"the {def.Name} window did not open"); return; }
            // its recipe list (a station with several)
            if (def.Tabs.Length > 1 && FindButton(OpenPanel(), Stations.TabName(tab)) is { } tb) { await Click(tb, "craft tab " + tab); await Wait(.35f); }
            await Shot("craft_" + st); if (OpenPanel() is { } cp) CheckText(cp, "craft " + st);
            // pick it in the book: the grid fills itself
            var lbl = Descendants(OpenPanel()).OfType<Label>().FirstOrDefault(l => l.Text == rec.Title || l.Text == rec.Title + "   (shaped)");
            Control? entry = null; for (Node? n = lbl; n != null; n = n.GetParent()) if (n is PanelContainer pc) { entry = pc; break; }
            if (entry == null) { Issue("medium", "recipe_not_in_book", $"'{rec.Title}' is not in the {def.Name} recipe book ({Stations.TabName(tab)})", shotOk: true); return; }
            // the book is in categories (UiCats.cs, 2026-12-06): its category is shown first, as a player clicks its chip
            if (Ui.I!.DevReveal(entry)) { Timeline($"craft {st}: showed the category of '{rec.Title}'"); await Wait(.2f); }
            await Click(entry, "recipe book: " + rec.Title); await Wait(.35f);
            var go = Descendants(OpenPanel()).OfType<Button>().FirstOrDefault(b => b.IsVisibleInTree() && ButtonText(b) == rec.Btn);
            if (go == null) { Issue("high", "craft_button_missing", $"after picking '{rec.Title}' the {def.Name} shows no '{rec.Btn}' button (grid not filled?); text: {Trim(AllText(OpenPanel()), 240)}", shotOk: true); return; }
            if (go.Disabled) { Issue("high", "craft_button_disabled", $"'{rec.Btn}' for {rec.Title} at the {def.Name} is greyed out with its materials in the pack ({string.Join(", ", rec.Cost.Select(kv => $"{kv.Key} {d.Mats.GetValueOrDefault(kv.Key)}/{kv.Value}"))}); text: {Trim(AllText(OpenPanel()), 240)}", shotOk: true); return; }
            var mats0 = rec.Cost.ToDictionary(kv => kv.Key, kv => d.Mats.GetValueOrDefault(kv.Key));
            string goods0 = Goods(d, rec.Cost.Keys);
            await Click(go, $"{def.Name}: {rec.Btn} {rec.Title}"); await Wait(.4f);
            var spent = rec.Cost.Where(kv => d.Mats.GetValueOrDefault(kv.Key) != mats0[kv.Key] - kv.Value).Select(kv => $"{kv.Key} {mats0[kv.Key]} -> {d.Mats.GetValueOrDefault(kv.Key)} (cost {kv.Value})").ToList();
            bool got = Goods(d, rec.Cost.Keys) != goods0;
            if (!got && spent.Count == rec.Cost.Count) Issue("medium", "craft_did_nothing", $"'{rec.Btn}' on {rec.Title} at the {def.Name} did nothing; last note '{Ui.LastNote}'", shotOk: true);
            else
            {
                if (spent.Count > 0) Issue("high", "craft_cost_wrong", $"crafting {rec.Title} at the {def.Name}: {string.Join("; ", spent)}");
                if (!got) Issue("high", "craft_no_result", $"crafting {rec.Title} at the {def.Name} took the materials but nothing arrived");
            }
            await Shot("crafted_" + st);
            Did($"{def.Name}: crafted {rec.Title}{(byPlayer ? "" : " (window opened by code)")}");
            Cover("craft at " + st, got && spent.Count == 0 ? $"ran: {rec.Title}" : $"ran: {rec.Title} failed");
        }
        finally
        {
            if (Ui.AnyOpen) await CloseMenu(def.Name);
            if (cell is { } c && BlockWorld.I != null) BlockWorld.I.Change(c.X, c.Y, c.Z, 0);
        }
    }
    /// <summary>Turns the crosshair onto a block a few frames, as a hand on the mouse does, until the game shows its Interact prompt.</summary>
    async Task AimAtBlock(Vector3I c, string what)
    {
        var at = Blocks.Centre(c.X, c.Y, c.Z);
        // a few points on the block (its middle, its top, a low one: a short table's middle can sit above its model), then a step closer
        var pts = new[] { at, at + Vector3.Up * Blocks.Size * .35f, at - Vector3.Up * Blocks.Size * .3f };
        bool On() => P.Prompt.Contains("Use") || P.BlockTarget is { } bt && bt.b == c;
        for (int k = 0; k < 2; k++)
        {
            foreach (var pt in pts)
            {
                for (int i = 0; i < 10; i++) { LookAtPoint(pt); await Frame(); if (i >= 3 && On()) break; }
                if (On()) break;
            }
            if (On()) break;
            Timeline($"aim at the {what} block: the crosshair is not on it from {Flat(at - P.GlobalPosition):0.0} m ({(P.BlockTarget is { } t0 ? $"on block {t0.b}" : "on nothing")}); a step closer");
            await StepToward(at, .5f, false);
        }
        await Wait(.1f);
        Timeline($"aim at the {what} block: prompt '{P.Prompt}'");
    }
    static string Trim(string s, int n) => s.Length <= n ? s : s[..n] + "...";

    async Task CookOne()
    {
        var d = Game.D; Cooking.Ensure(d);
        var r = Cooking.Order.Select(id => Cooking.All[id]).Where(x => Cooking.Knows(d, x.Id)).OrderBy(x => x.Cost.ContainsKey("fish_*") ? 1 : 0).FirstOrDefault();
        if (r == null) { Cover("cooking", "skipped: no known recipe"); return; }
        foreach (var (k, n) in r.Cost) { string m = k == "fish_*" ? (FishDb.Fish.Keys.FirstOrDefault() is { } fk ? "fish_" + fk : "fish_trout") : k; d.Mats[m] = d.Mats.GetValueOrDefault(m) + n; }
        Game.Notify();
        Vector3I? cell = PutBlockAhead(Blocks.Id("cooking_station"));
        try
        {
            if (cell == null) { Cover("cooking", "skipped: no free cell for a cooking station"); return; }
            await Wait(.4f);
            await TapA(Inputs.Use);
            bool byPlayer = await Until(() => Ui.AnyOpen && Ui.I!.PanelName == "cooking_fire", 1.5f, .05f);
            if (!byPlayer)
            {
                await AimAtBlock(cell.Value, "cooking station"); await TapA(Inputs.Use);
                byPlayer = await Until(() => Ui.AnyOpen && Ui.I!.PanelName == "cooking_fire", 1.5f, .05f);
            }
            if (!byPlayer)
            {
                Issue("medium", "cook_use_failed", $"Interact beside a cooking station did not open cooking (at fire {P.AtFire}, prompt '{P.Prompt}'{(Ui.AnyOpen ? ", opened " + Ui.I!.PanelName : "")})", shotOk: true);
                if (Ui.AnyOpen) Ui.I!.Close(); Ui.I!.OpenCooking(); await Wait(.4f);
            }
            await Shot("cooking");
            var title = Descendants(OpenPanel()).OfType<Label>().FirstOrDefault(l => l.Text == r.Name);
            Node? card = title; while (card != null && card is not PanelContainer) card = card.GetParent();   // (the dish's card)
            if (card is Control cc && Ui.I!.DevReveal(cc)) { Timeline($"cooking: showed the category of {r.Name}"); await Wait(.2f); }   // (categories, UiCats.cs)
            var cook = card == null ? null : Descendants(card).OfType<Button>().FirstOrDefault(b => ButtonText(b) == "Cook");
            if (cook == null) { Issue("medium", "cook_button_missing", $"the cooking window shows no Cook button for {r.Name} (at fire {P.AtFire})", shotOk: true); Cover("cooking", "ran: no Cook button"); return; }
            if (cook.Disabled) { Issue("high", "cook_button_disabled", $"Cook for {r.Name} is greyed out beside a cooking station with its ingredients ({string.Join(", ", r.Cost.Select(kv => $"{kv.Key} x{kv.Value}"))}; at fire {P.AtFire})", shotOk: true); Cover("cooking", "ran: Cook greyed out"); return; }
            int food0 = d.Mats.GetValueOrDefault(r.Food); var pay = Cooking.Resolve(d, r) ?? new();
            var mats0 = pay.ToDictionary(kv => kv.Key, kv => d.Mats.GetValueOrDefault(kv.Key));
            await Click(cook, "cook " + r.Name); await Wait(.4f);
            int food1 = d.Mats.GetValueOrDefault(r.Food);
            var wrong = pay.Where(kv => d.Mats.GetValueOrDefault(kv.Key) != mats0[kv.Key] - kv.Value).Select(kv => $"{kv.Key} {mats0[kv.Key]} -> {d.Mats.GetValueOrDefault(kv.Key)} (cost {kv.Value})").ToList();
            if (food1 <= food0) Issue("high", "cook_no_result", $"cooking {r.Name} gave no {r.Food} ({food0} -> {food1}); last note '{Ui.LastNote}'", shotOk: true);
            if (wrong.Count > 0 && food1 > food0) Issue("high", "cook_cost_wrong", $"cooking {r.Name}: {string.Join("; ", wrong)}");
            Did($"cooked {r.Name}: {r.Food} {food0} -> {food1}{(byPlayer ? "" : " (window opened by code)")}");
            Cover("cooking", food1 > food0 ? "ran: " + r.Name : "ran: failed");
        }
        finally
        {
            if (Ui.AnyOpen) await CloseMenu("cooking");
            if (cell is { } c && BlockWorld.I != null) BlockWorld.I.Change(c.X, c.Y, c.Z, 0);
        }
    }

    // ================================================================ quest
    async Task PhaseQuest()
    {
        var d = Game.D;
        if (Dungeon.Active || !HasHero) { Cover("quest", "skipped: in a dungeon"); return; }
        World.TimeOfDay = .42f; Timeline("dev: the clock set to day (.42) so the givers are about");
        var npcs = GetTree().GetNodesInGroup("npcs").OfType<Npc>().Where(n => IsInstanceValid(n)).ToList();
        QuestDef? q = null; Npc? giver = null; int best = int.MaxValue;
        foreach (var qd in Quests.All.Where(x => x.Kind == "kill" && (x.MatchRealm < 0 || x.MatchRealm == World.Realm)))
        {
            int s = Game.Q(qd.Id).S; bool avail = Quests.Available(qd);
            if (!avail && s != 1 && s != 2) continue;
            var n = npcs.Where(x => x.QuestIds.Contains(qd.Id)).OrderBy(x => Flat(x.GlobalPosition - P.GlobalPosition)).FirstOrDefault(); if (n == null) continue;
            int score = (avail ? 0 : 1000) + (qd.Lvl > d.Level ? 500 : 0) + Math.Max(0, qd.Need - Game.Q(qd.Id).N) * 10 + (int)(Flat(n.GlobalPosition - P.GlobalPosition) / 20);
            if (score < best) { best = score; q = qd; giver = n; }
        }
        if (q == null || giver == null) { Cover("quest", "skipped: no kill quest open with a giver in this realm"); return; }
        Timeline($"quest: {q.Name} ({q.Id}) from {giver.NpcName}, kill {q.Need} {(q.MatchType == "" ? "of anything" : q.MatchType)}, state {Game.Q(q.Id).S}");
        var st = Game.Q(q.Id);
        // ---- accept from the giver
        if (st.S == 0)
        {
            if (!await TalkTo(giver)) { Cover("quest", "ran: could not reach the giver"); return; }
            var opt = ButtonWith(OpenPanel(), "Quest: " + q.Name);
            if (opt == null) { Issue("high", "quest_not_offered", $"{giver.NpcName} does not offer '{q.Name}' though it is open (options: {string.Join(" / ", Buttons(OpenPanel()).Select(ButtonText))})", shotOk: true); await CloseMenu("quest"); return; }
            await Click(opt, "talk: quest " + q.Name); await Wait(.4f);
            var acc = ButtonWith(OpenPanel(), "Accept");
            if (acc == null) { Issue("high", "quest_no_accept", $"'{q.Name}' offer has no Accept"); await CloseMenu("quest"); return; }
            await Click(acc, "accept " + q.Name); await Wait(.4f);
            if (Game.Q(q.Id).S != 1) { Issue("high", "quest_accept_failed", $"Accept on '{q.Name}' left it at state {Game.Q(q.Id).S}"); await CloseMenu("quest"); return; }
            if (Ui.AnyOpen) await CloseMenu("quest");
            Did($"accepted '{q.Name}' from {giver.NpcName}");
        }
        else Timeline($"quest: '{q.Name}' already {(st.S == 1 ? "active" : "ready")} (from the melee phase): no accept step");
        // ---- the journal shows it; the tracker lists it
        if (Game.Q(q.Id).S == 1 && Left > 30)
        {
            if (await OpenByKey("journal", Inputs.Journal))
            {
                // the Active tab (the journal keeps the tab last looked at; the menus phase may have left it on Finished), and the card's
                // title is in capitals (round 17 read it case-sensitively)
                if (Buttons(OpenPanel()).FirstOrDefault(b => ButtonText(b).StartsWith("Active")) is { } actTab) { await Click(actTab, "journal: Active"); await Wait(.3f); }
                await Wait(.3f); string jt = AllText(OpenPanel());
                if (!jt.Contains(q.Name, StringComparison.OrdinalIgnoreCase)) Issue("medium", "quest_not_in_journal", $"the journal does not show the active quest '{q.Name}'", shotOk: true);
                await CloseMenu("journal");
            }
            if (!Quests.Active().Contains(q)) Issue("high", "quest_not_tracked", $"'{q.Name}' is active but not in Quests.Active (the tracker's list)");
            string hud = AllText(Game.Root?.GetNodeOrNull("Hud"));
            Timeline($"quest tracker: the HUD {(hud.Contains(q.Name) ? "shows" : "has no label with")} '{q.Name}' (it may draw its text)");
        }
        // ---- the objective: kill what it asks
        // (round 17: a level 58 Warchief with 14 447 hp, among the village's training dummies, against a worn-out blade: never killed. The
        // quest counts the kind, not the level: low-level foes, on open ground, with the weapon mended)
        string type = q.MatchType != "" ? q.MatchType : "wolf"; int kills = 0;
        if (Game.Q(q.Id).S == 1)
        {
            var (fs, fsT) = await WalkableOpenGround(P.GlobalPosition.X, P.GlobalPosition.Z, 25f, "open ground for the quest fight"); await MoveTo(fs, 3f, fsT, label: "open ground for the quest fight");
            if (d.Weapon is { } wq && Durability.Broken(wq)) { wq.Dur = -1; Game.Notify(); Timeline($"dev: {wq.Name} mended (it was worn out)"); }
        }
        while (Game.Q(q.Id).S == 1 && Left > 25)
        {
            int n0 = Game.Q(q.Id).N;
            var e = SpawnFoe(type, Math.Clamp(d.Level - 2, 1, 5), 7f, wake: true); await Wait(.3f);
            await Fight(e, Mathf.Min(25f, Left - 20f));
            if (!IsInstanceValid(e) || e.Dead)
            {
                kills++; await Wait(.3f);
                if (Game.Q(q.Id).N <= n0 && Game.Q(q.Id).S == 1) { Issue("high", "quest_not_progressing", $"killing a {type} for '{q.Name}' left it at {Game.Q(q.Id).N}/{q.Need}"); break; }
            }
            if (P.Dead) { await Until(() => !P.Dead, 15f); break; }
        }
        Timeline($"quest: {kills} kills, {Game.Q(q.Id).N}/{q.Need}, state {Game.Q(q.Id).S}");
        if (Game.Q(q.Id).S != 2) { Cover("quest", $"ran: '{q.Name}' not finished in time ({Game.Q(q.Id).N}/{q.Need})"); return; }
        // ---- turn in
        int gold0 = d.Gold, lv0 = d.Level, xp0 = d.Xp, inv0 = d.Inv.Count;
        if (!await TalkTo(giver)) { Cover("quest", "ran: done, but could not reach the giver to turn it in"); return; }
        var rep = ButtonWith(OpenPanel(), "Report: " + q.Name);
        if (rep == null) { Issue("high", "quest_no_report", $"{giver.NpcName} offers no 'Report: {q.Name}' for the finished quest (options: {string.Join(" / ", Buttons(OpenPanel()).Select(ButtonText))})", shotOk: true); await CloseMenu("quest"); return; }
        await Click(rep, "report " + q.Name); await Wait(.4f);
        var claim = ButtonWith(OpenPanel(), "Claim reward");
        if (claim == null) { Issue("high", "quest_no_claim", $"'{q.Name}' report has no 'Claim reward'"); await CloseMenu("quest"); return; }
        await Click(claim, "claim " + q.Name); await Wait(.5f); await Shot("quest_reward");
        if (Game.Q(q.Id).S != 3) Issue("high", "quest_turn_in_failed", $"claiming '{q.Name}' left it at state {Game.Q(q.Id).S}");
        if (d.Gold < gold0 + q.Gold) Issue("high", "quest_reward_gold", $"'{q.Name}' pays {q.Gold} gold: {gold0} -> {d.Gold}");
        if (q.Xp > 0 && d.Level == lv0 && d.Xp <= xp0) Issue("high", "quest_reward_xp", $"'{q.Name}' gives {q.Xp} xp: level {lv0} xp {xp0} -> level {d.Level} xp {d.Xp}");
        if (inv0 < 28 && d.Inv.Count <= inv0 && Uniques.ForOldQuest(q.Id) == null) Issue("medium", "quest_reward_item", $"'{q.Name}' gave no item though the pack had room ({inv0} -> {d.Inv.Count})");
        if (Ui.AnyOpen) await CloseMenu("quest");
        Did($"quest '{q.Name}': {kills} kills, turned in: gold {gold0} -> {d.Gold}, level {lv0} xp {xp0} -> level {d.Level} xp {d.Xp}, pack {inv0} -> {d.Inv.Count}");
        Cover("quest", $"ran: {q.Name} accepted, done, turned in");
    }
    async Task<bool> TalkTo(Npc n)
    {
        if (Ui.AnyOpen) await CloseMenu("before talking");
        if (P.Sneaking) await TapA(Inputs.Sneak);
        bool ok = await UseThing(n, n.NpcName, () => Ui.AnyOpen && Ui.I!.PanelName == "dialog", arrive: 2.2f, timeout: Mathf.Max(10f, Mathf.Min(45f, Left - 15f)));
        if (ok) await Wait(.4f);
        return ok;
    }

    // ================================================================ fishing and the boat
    /// <summary>A dry spot on a lake's shore near the hero, and the lake's middle (to face).</summary>
    (Vector3 stand, Vector3 mid)? LakeShore()
    {
        var here = P.GlobalPosition; (Vector3, Vector3)? best = null; float bd = float.MaxValue;
        foreach (var lk in Lands.All.SelectMany(l => l.Lakes).Where(l => !l.Name.Contains("Frost")).OrderBy(l => new Vector2(l.X - here.X, l.Z - here.Z).Length()).Take(3))
            for (int k = 0; k < 12; k++)
            {
                float a = k * Mathf.Tau / 12f; var dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                for (float f = .3f; f < 1.6f; f += .02f)
                {
                    float x = lk.X + dir.X * lk.R * f, z = lk.Z + dir.Y * lk.R * f;
                    if (World.GroundAt(x, z) <= Lands.WaterAt(x, z) + .15f) continue;
                    var stand = World.OnGround(x + dir.X * 1.2f, z + dir.Y * 1.2f, .3f);
                    float dist = new Vector2(stand.X - here.X, stand.Z - here.Z).Length();
                    if (dist < bd) { bd = dist; best = (stand, new Vector3(lk.X, Lands.WaterAt(lk.X, lk.Z), lk.Z)); }
                    break;
                }
            }
        return best;
    }
    async Task FaceFlat(Vector3 at)
    {
        for (int i = 0; i < 40; i++) { var w = at - P.GlobalPosition; if (TurnTo(Util.YawTo(w.X, w.Z), .25f) < .03f) break; await Frame(); }
        SetPitch(-.2f); await Wait(.15f);
    }

    async Task PhaseFishBoat()
    {
        var d = Game.D;
        if (Dungeon.Active || !HasHero) { Cover("fishing", "skipped: in a dungeon"); Cover("boat", "skipped: in a dungeon"); return; }
        if (LakeShore() is not { } sh) { Cover("fishing", "skipped: no lake"); Cover("boat", "skipped: no lake"); return; }
        var (len, _) = await WayLength(sh.stand);
        await MoveTo(sh.stand, 1.8f, Mathf.Min(WalkBudget(len, 15f), Left * .35f), label: "the lake shore");
        await Landed("the lake shore"); await GroundReady(P.GlobalPosition, 8f);
        await FaceFlat(sh.mid);
        await Fish(d);
        if (Left > 30) await Boating(d, sh.mid); else Cover("boat", "skipped: time");
    }

    async Task Fish(PlayerStats d)
    {
        var fi = Fishing.I; if (fi == null) { Cover("fishing", "skipped: no Fishing node"); return; }
        if (!BuilderBox.RodOwned) { d.BoxRod = 1; Game.Notify(); Timeline("dev: a fishing rod given (Builder's Box)"); }
        fi.DevReset();
        // the rod key, as a player takes it out (and Interact facing water, the pad's way)
        await TapA(Inputs.Rod); await Wait(.3f);
        bool keys = fi.Holding;
        if (!keys) { await TapA(Inputs.Use); await Wait(.3f); keys = fi.Holding; }
        if (!keys)
        {
            Timeline($"fishing: the rod key ({Inputs.KeyOf(Inputs.Rod)}) and Interact did not take the rod out with the mouse free (Fishing.cs reads the mouse capture, not Player.InPlay / BotKeys): driven by code");
            fi.Toggle();
        }
        if (!fi.Holding) { Issue("high", "rod_not_out", $"the fishing rod would not come out (rod {d.Rod}+{d.BoxRod} in the box, note '{Ui.LastNote}')"); Cover("fishing", "ran: no rod out"); return; }
        string goods0 = Goods(d); int tries = 0; bool caught = false;
        try
        {
            while (!caught && tries < 3 && Left > 25)
            {
                tries++;
                if (keys) await TapA(Inputs.Attack); else fi.Cast();
                await Until(() => fi.State != Fishing.St.Ready && fi.State != Fishing.St.Cast, 4f, .05f);
                if (fi.State == Fishing.St.Show && !fi.InWaterCast) { Timeline("fishing: the cast landed on dry ground; turning a little"); await Until(() => fi.State == Fishing.St.Ready, 2f); TurnTo(Yaw + .5f, .5f); await Wait(.2f); continue; }
                if (!await Until(() => fi.State == Fishing.St.Bite, 16f, .03f)) { Timeline($"fishing: no bite within 16 s (state {fi.State})"); continue; }
                if (keys) await TapA(Inputs.Attack, .04f); else fi.StartReel();
                await Until(() => fi.State == Fishing.St.Reel, 1f, .02f);
                // the reel: hold while the fish is right of the zone's middle, let go when it is left
                double t0 = Now;
                while (fi.State == Fishing.St.Reel && Now - t0 < 25 && Left > 10)
                {
                    bool want = fi.FishAt > fi.Zone + fi.ZoneW * .5f;
                    if (keys) Hold(Inputs.Attack, want); else fi.DevHold = want;
                    await Frame();
                }
                if (keys) Hold(Inputs.Attack, false); fi.DevHold = false;
                caught = fi.LastCatch != "";
                Timeline($"fishing: try {tries}: {(caught ? "caught " + fi.LastCatch : "it got away")} (progress {fi.Progress:0.00})");
                await Until(() => fi.State == Fishing.St.Ready, 3.5f);
            }
        }
        finally { if (keys) Hold(Inputs.Attack, false); fi.DevHold = false; }
        await Shot("fishing");
        if (caught && Goods(d) == goods0) Issue("high", "fish_catch_nothing", $"the catch '{fi.LastCatch}' added nothing to the hero (materials, gold, pack, gems)");
        if (caught) Did($"fishing: caught {fi.LastCatch} in {tries} cast(s){(keys ? "" : " (rod driven by code)")}");
        Cover("fishing", caught ? $"ran: caught {fi.LastCatch}{(keys ? "" : " (by code: the rod ignores keys without a captured mouse)")}" : $"ran: nothing caught in {tries} casts");
        if (fi.Holding) { fi.Toggle(); await Wait(.2f); }
    }

    async Task Boating(PlayerStats d, Vector3 mid)
    {
        d.Mats["boat"] = d.Mats.GetValueOrDefault("boat") + 1; Game.Notify(); Timeline("dev: a boat given");
        int n0 = Boat.All.Count; Boat? boat = null;
        for (int k = 0; k < 4 && boat == null; k++)
        {
            await FaceFlat(mid); await Wait(.2f);
            string prompt = P.Prompt;
            await TapA(Inputs.Use);
            if (await Until(() => Boat.All.Count > n0, 1.5f, .05f)) boat = Boat.All[^1];
            else
            {
                Timeline($"boat: Interact facing the water did not put the boat on it (prompt '{prompt}'); a step closer");
                var w = mid - P.GlobalPosition; w.Y = 0; await MoveTo(P.GlobalPosition + w.Normalized() * 1.2f, .5f, 3f, sprint: false, shortcut: false, report: false);
            }
        }
        if (boat == null) { Issue("medium", "boat_place_failed", $"four tries of Interact facing the lake (from {Fmt(P.GlobalPosition)}) did not put the boat on the water; prompt '{P.Prompt}'", shotOk: true); Cover("boat", "ran: could not place"); return; }
        Did($"put a boat on the water at {Fmt(boat.GlobalPosition)}");
        if (!await UseThing(boat, "the boat", () => P.InBoat != null, arrive: 2.6f, timeout: 15f)) { Issue("high", "boat_board_failed", $"could not get into the boat at {Fmt(boat.GlobalPosition)} ({Flat(boat.GlobalPosition - P.GlobalPosition):0.0} m)", shotOk: true); Cover("boat", "ran: could not board"); return; }
        // row: forward, and turn when the bow meets the shore
        float path = 0; var last = boat.GlobalPosition; double t0 = Now, stall = Now;
        try
        {
            Hold(Inputs.Forward, true);
            while (path < 30f && Now - t0 < 25 && Left > 12 && IsInstanceValid(boat) && P.InBoat == boat)
            {
                await Wait(.25f);
                float step = Flat(boat.GlobalPosition - last); path += step; last = boat.GlobalPosition;
                if (step > .15f) stall = Now;
                else if (Now - stall > 1f) { Hold(Inputs.Left, true); await Wait(.7f); Hold(Inputs.Left, false); stall = Now; }
            }
        }
        finally { Hold(Inputs.Forward, false); Hold(Inputs.Left, false); }
        await Shot("boat");
        if (path < 30f) Issue(path < 8f ? "medium" : "low", "boat_short_row", $"rowing for {Now - t0:0} s moved the boat {path:0.0} m (wanted 30)", shotOk: true);
        Did($"rowed {path:0.0} m in {Now - t0:0.0} s");
        await TapA(Inputs.Use);
        if (!await Until(() => P.InBoat == null, 2f)) { Issue("high", "boat_leave_failed", "Interact in the boat did not get the hero out"); P.LeaveBoat(); }
        await Landed("out of the boat");
        Cover("boat", $"ran: placed, boarded, rowed {path:0} m, left");
    }

    // ================================================================ pets
    async Task PhasePet()
    {
        var d = Game.D;
        if (Dungeon.Active || Arenas.Active || !HasHero) { Cover("pet", "skipped: in a dungeon or the arena"); return; }
        var (spot, spotT) = await WalkableOpenGround(0, 9, 60f, "a field for the pet"); await MoveTo(spot, 4f, spotT, label: "a field for the pet");
        var cube = PetDb.Cubes.LastOrDefault();
        if (cube == null) { Cover("pet", "skipped: no Soul Cube tiers"); return; }
        d.Cubes[cube.Id] = d.Cubes.GetValueOrDefault(cube.Id) + 4; d.CubeSel = cube.Id; Game.Notify();
        Timeline($"dev: 4 {cube.Name}s given");
        int pets0 = d.Pets.Count; bool keyThrow = false, caught = false;
        for (int t = 0; t < 4 && !caught && Left > 30; t++)
        {
            var e = SpawnFoe("wolf", Math.Max(1, d.Level - 2), 6f); await Wait(.5f);
            if (!PetDb.Species(e.Type).Catchable) { Cover("pet", "skipped: a wolf cannot be caught"); return; }
            e.Hp = Mathf.Max(1, e.MaxHp * .15f);   // (weakened first, as a player does before a throw)
            e.Stun(6f); Targeting.Set(e);
            for (int k = 0; k < 15; k++) { TurnToward(e.GlobalPosition, .4f); await Wait(.02f); }
            int c0 = Cubes.Count(cube.Id);
            await TapA(Inputs.ThrowCube); await Wait(.4f);
            if (Cubes.Count(cube.Id) < c0) keyThrow = true;
            else
            {
                Timeline($"pet: the throw key ({Inputs.KeyOf(Inputs.ThrowCube)}) threw nothing (note '{Ui.LastNote}'): thrown by code");
                if (!Cubes.Throw(P, cube.Id, e)) { Issue("medium", "cube_throw_failed", $"a {cube.Name} could not be thrown at a weakened wolf {Flat(e.GlobalPosition - P.GlobalPosition):0.0} m ahead: '{Ui.LastNote}'"); continue; }
            }
            caught = await Until(() => d.Pets.Count > pets0, 10f);
            Timeline($"pet: throw {t + 1}: {(caught ? "bound" : "broke free")}");
            if (!caught && IsInstanceValid(e) && !e.Dead) { e.Hp = 0; e.QueueFree(); }
        }
        if (!caught) { Cover("pet", "ran: nothing caught in four throws"); return; }
        var pet = d.Pets[^1];
        if (d.ActivePet != pet.Id) { PetWorld.SetActive(pet.Id); Timeline($"pet: {pet.Name()} made the active pet"); }
        Did($"caught a {pet.Species} ({pet.Name()}) with {(keyThrow ? "the throw key" : "a coded throw")}");
        if (!await Until(() => PetWorld.Out != null && IsInstanceValid(PetWorld.Out), 5f)) { Issue("high", "pet_not_out", $"the new pet {pet.Name()} did not come out"); Cover("pet", "ran: caught, not out"); return; }
        await Shot("pet_out");
        // ---- it follows: a 15 m walk
        var dir = P.Facing(); var goal = P.GlobalPosition + new Vector3(dir.X, 0, dir.Z).Normalized() * 15f;
        await MoveTo(goal, 1.5f, 10f, sprint: false, shortcut: false, label: "a walk with the pet", report: false);
        bool follows = await Until(() => PetWorld.Out is { } o && IsInstanceValid(o) && o.GlobalPosition.DistanceTo(P.GlobalPosition) < 8f, 6f);
        if (HeroUnderLand() is { } und) { Cover("pet", $"ran: caught; the hero ended {und:0} m under the land, follow and fight not judged"); return; }
        if (!follows) Issue("high", "pet_not_following", $"after a {Flat(goal - spot):0} m walk the pet is {(PetWorld.Out is { } o2 && IsInstanceValid(o2) ? Flat(o2.GlobalPosition - P.GlobalPosition).ToString("0.0") + " m" : "not")} away", shotOk: true);
        // ---- it fights: a foe on the hero, the hero idle (and unhurt)
        bool fought = false; bool god = Admin.God;
        if (Left > 20)
        {
            Admin.God = true;
            try
            {
                var foe = SpawnFoe("wolf", Math.Max(1, d.Level - 1), 4f, wake: true); await Wait(.4f); float hp0 = foe.Hp;
                fought = await Until(() => !IsInstanceValid(foe) || foe.Dead || foe.Hp < hp0 - .5f, 14f);
                await Shot("pet_fight");
                string petAt = PetWorld.Out is { } o3 && IsInstanceValid(o3) && IsInstanceValid(foe) ? $"{o3.GlobalPosition.DistanceTo(foe.GlobalPosition):0.0} m from it ({foe.GlobalPosition.Y - o3.GlobalPosition.Y:+0.0;-0.0} m up)" : "not out";
                if (!fought && (HeroUnderLand() != null || (IsInstanceValid(foe) && Mathf.Abs(foe.GlobalPosition.Y - P.GlobalPosition.Y) > 3f))) Timeline($"pet: no damage in 14 s, but the hero is under the land or the wolf far above/below (pet {petAt}): not judged");
                else if (!fought) Issue("high", "pet_not_fighting", $"the pet did not hurt a wolf attacking the idle hero in 14 s (pet {petAt})", shotOk: true);
                if (IsInstanceValid(foe) && !foe.Dead) await Fight(foe, Mathf.Min(15f, Left - 5f));
            }
            finally { Admin.God = god; }
        }
        Did($"pet {pet.Name()}: follows {follows}, fights {fought}");
        Cover("pet", $"ran: caught ({(keyThrow ? "key" : "code")}), follows {(follows ? "yes" : "no")}, fights {(fought ? "yes" : Left > 20 ? "no" : "not tested")}");
    }

    // ================================================================ save, quit to title, load
    Dictionary<string, string> SaveSnap(PlayerStats d, List<Item> inv, List<Item> stash, Dictionary<string, Item?> eq)
    {
        var s = new Dictionary<string, string>
        {
            ["name / class / race"] = $"{d.Name} {d.Class} {d.Race}",
            ["level"] = $"{d.Level}", ["xp"] = $"{d.Xp}", ["gold"] = $"{d.Gold}", ["kills"] = $"{d.Kills}",
            ["inventory"] = Bag(inv), ["home storage"] = Bag(stash),
            ["skills"] = Dict(d.Skills), ["hotbar"] = string.Join(",", d.Bar.Select(b => b ?? "")),
            ["quests"] = Dict(d.Quests.Where(kv => kv.Value.S != 0 || kv.Value.N != 0)),
            ["materials"] = Dict(d.Mats.Where(kv => kv.Value > 0)), ["gems"] = Dict(d.Gems.Where(kv => kv.Value > 0)),
            ["soul cubes"] = Dict(d.Cubes.Where(kv => kv.Value > 0)), ["pets"] = string.Join(",", d.Pets.Select(p => $"{p.Id}:{p.Species}:{p.Level}")), ["active pet"] = d.ActivePet,
            ["potions"] = $"{d.HpPot}/{d.MpPot}", ["rod / horse"] = $"{d.Rod + d.BoxRod}/{d.Horse}", ["recipes"] = string.Join(",", (d.Recipes ?? new()).OrderBy(x => x, StringComparer.Ordinal)),
            ["skill tree"] = J(d.Tree), ["attributes"] = $"{d.Str} {d.Dex} {d.Vit} {d.Mag} {d.Wis} {d.Agi} {d.Lck} {d.End}", ["points"] = $"{d.AttrPts} {d.SkillPts} {d.RankPts}",
            ["titles"] = string.Join(",", d.Titles) + " / " + d.Title, ["spells"] = string.Join(",", d.Spells.Select(x => J(x))), ["discovered"] = string.Join(",", d.Disc.OrderBy(x => x, StringComparer.Ordinal)),
        };
        foreach (var slot in PlayerStats.Slots.Union(eq.Keys)) s["worn " + slot] = eq.GetValueOrDefault(slot) is { } it ? J(it) : "(empty)";
        return s;
    }

    async Task PhaseSave()
    {
        if (Dungeon.Active || Arenas.Active || !HasHero) { Cover("save / load", "skipped: in a dungeon or the arena"); return; }
        if (Ui.AnyOpen) await CloseMenu("before saving");
        if (P.InBoat != null) { await TapA(Inputs.Use); await Wait(.5f); }
        if (P.Mounted) { await TapA(Inputs.Mount); await Wait(.6f); }
        await Until(() => P.IsOnFloor() && !P.Dead, 5f); await Wait(.5f);
        var d = Game.D;
        // what the load will do on purpose: worn gear the class cannot use comes off into the pack (Proficiency.Settle)
        var inv = d.Inv.ToList(); var stash = d.Stash.ToList(); var eq = PlayerStats.Slots.ToDictionary(s => s, s => d.Eq.GetValueOrDefault(s));
        foreach (var slot in PlayerStats.Slots)
            if (eq[slot] is { } it && Proficiency.Why(d, it) != null) { eq[slot] = null; if (inv.Count < 28) inv.Add(it); else stash.Add(it); Timeline($"save: {it.Name} ({slot}) should come off on load (proficiency)"); }
        var before = SaveSnap(d, inv, stash, eq); var pos0 = P.GlobalPosition; string name = d.Name; int slot0 = Game.Slot;
        // ---- the pause menu: Save game, then Quit to title (asks once)
        await TapA(Inputs.Pause); await Wait(.4f);
        if (!Ui.AnyOpen) { Issue("high", "menu_failed_open", "Esc did not open the pause menu (save phase)"); return; }
        if (FindButton(OpenPanel(), "Save game") is not { } save) { Issue("high", "ui_missing_button", "the pause menu has no 'Save game'"); await CloseMenu("pause"); return; }
        await Click(save, "pause: save game"); await Wait(.4f);
        if (!AllText(OpenPanel()).Contains("Saved at")) Issue("low", "save_no_feedback", "'Save game' showed no 'Saved at' line");
        var oldHero = P;
        if (FindButton(OpenPanel(), "Quit to title") is not { } quit) { Issue("high", "ui_missing_button", "the pause menu has no 'Quit to title'"); await CloseMenu("pause"); return; }
        await Click(quit, "pause: quit to title"); await Wait(.3f);
        if (FindButton(OpenPanel(), "Really quit") is not { } really) { Issue("high", "quit_no_confirm", "'Quit to title' did not ask to confirm"); await CloseMenu("pause"); return; }
        Quiet(900);   // the scene reload and the second world build are loading frames
        double tq = Now;
        await Click(really, "pause: really quit");
        // ---- the title screen of the reloaded scene, then Play on the hero's card
        bool title = await Until(() => Ui.I != null && IsInstanceValid(Ui.I) && Ui.AnyOpen && Ui.I.PanelName == "title" && !HasHeroAlive(oldHero), 30f, .1f);
        if (!title) { Issue("critical", "quit_to_title_failed", $"'Really quit to title?' did not bring the title screen in 30 s (window '{(Ui.AnyOpen ? Ui.I!.PanelName : "none")}')", shotOk: true); return; }
        Timeline($"save: title screen after {Now - tq:0.0} s"); await Wait(.6f); await Shot("title_again");
        Button? play = null;
        foreach (var b in Buttons(OpenPanel()).Where(b => ButtonText(b) == "Play"))
        {
            Node? card = b; while (card != null && card is not PanelContainer) card = card.GetParent();
            if (card != null && Descendants(card).OfType<Label>().Any(l => l.Text == name)) { play = b; break; }
        }
        if (play == null) { Issue("critical", "save_slot_missing", $"the title screen shows no hero card for {name} (slot {slot0 + 1}) after quitting", shotOk: true); return; }
        double tl = Now;
        await Click(play, "title: play " + name);
        if (!await Until(() => HasHero && !ReferenceEquals(Player.Instance, oldHero), 60f)) { Issue("critical", "load_never_built", $"no hero 60 s after Play on {name}"); return; }
        await Until(() => !LoadScreen.Busy, 60f);
        await GroundReady(P.GlobalPosition, 15f); await Landed("after loading"); await Wait(.5f);
        float load = (float)(Now - tl); Timeline($"save: back in the world in {load:0.0} s"); await Shot("loaded");
        if (load > 30) Issue("medium", "slow_load", $"loading the saved hero took {load:0} s");
        // ---- compare
        var after = SaveSnap(Game.D, Game.D.Inv, Game.D.Stash, PlayerStats.Slots.ToDictionary(s => s, s => Game.D.Eq.GetValueOrDefault(s)));
        var diff = before.Keys.Where(k => after.GetValueOrDefault(k) != before[k]).ToList();
        foreach (var k in diff) Issue("high", "save_load_mismatch", $"after save, quit and load the hero's {k} differs: before [{Trim(before[k], 300)}] after [{Trim(after.GetValueOrDefault(k) ?? "", 300)}]");
        float moved = Flat(P.GlobalPosition - pos0);
        if (moved > 4f) Issue("high", "save_load_position", $"the hero was saved at {Fmt(pos0)} and loaded at {Fmt(P.GlobalPosition)} ({moved:0.0} m away)");
        Did($"saved, quit to title, played {name} again: {before.Count - diff.Count}/{before.Count} things the same, {moved:0.0} m from where saved");
        Cover("save / load", diff.Count == 0 && moved <= 4f ? "ran: everything back" : $"ran: {diff.Count} differences{(moved > 4f ? ", moved " + moved.ToString("0") + " m" : "")}");
    }
    static bool HasHeroAlive(Player? p) => p != null && IsInstanceValid(p) && p.IsInsideTree();
}
