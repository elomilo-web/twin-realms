using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// Windows for life and action skills (focus F-24/F-25): the character screen's Life skills tab (every skill with its level, a
/// progress bar and what its level gives), the cooking window at a fire, the cooking book (learned recipes, unknown ones and how to
/// learn them, food you carry with Eat), the lockpicking minigame window, the merchant's lockpicks and recipe books, crafting XP.
/// Every window is a fixed-size Ui.Frame whose body scrolls (the UI rule: windows never stretch).
/// </summary>
public partial class Ui
{
    /// <summary>Character window tabs (F-41: one window, three tabs of the same size): Attributes | Life skills | All bonuses, with the
    /// unspent point chips at the right of the same row. Returns the row.</summary>
    HBoxContainer CharTabs(Node parent, string cur)
    {
        var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 4); parent.AddChild(row);
        Tabs(row, cur, ("char", "Attributes", OpenCharacterPanel), ("life", "Life skills", OpenLifeSkills), ("totals", "All bonuses", OpenTotals));
        row.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore });
        var d = Game.D; Chip(row, $"Attribute points  {d.AttrPts}", d.AttrPts > 0); Chip(row, $"Skill points  {d.RankPts}", d.RankPts > 0); Chip(row, $"Tree points  {d.SkillPts}", d.SkillPts > 0);
        return row;
    }

    // ---------------------------------------------------------------- the Life skills tab
    public void OpenLifeSkills()
    {
        LifeSkills.Load(); var d = Game.D;
        var v = Frame("life", "Character", new Vector2(CharW, CharH), OpenLifeSkills); HideInfo();
        CharTabs(v, "life");
        // (F-41: the three-line explanation that sat here is the tooltip of the two column titles; every row's tooltip has its skill's own text)
        const string about = "Everything you do trains a skill. Each level gives a small bonus. Skills grow from real progress: distance moved, jumps that go somewhere, blocks dug, dishes cooked, locks picked.";
        var cols = new HBoxContainer(); cols.AddThemeConstantOverride("separation", 16); v.AddChild(cols);
        foreach (var (grp, title) in new[] { ("life", "LIFE SKILLS  [?]"), ("action", "ACTIONS  [?]") })
        {
            var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(480, 0) }; col.AddThemeConstantOverride("separation", 3); cols.AddChild(col);
            var tl = Lbl(title, 13, UiTheme.Highlight, col); tl.MouseFilter = Control.MouseFilterEnum.Stop; tl.TooltipText = about;
            foreach (var id in LifeSkills.Order.Where(i => LifeSkills.Defs[i].Group == grp)) SkillRow(col, d, id);
        }
    }
    /// <summary>One skill as a two-line card: level, name, what the level gives (clipped; whole text in the tooltip) and xp on one line, the bar under it.</summary>
    void SkillRow(Node parent, PlayerStats d, string id)
    {
        var def = LifeSkills.Defs[id]; int lv = LifeSkills.Level(d, id), gem = Math.Max(0, (int)Game.TS["life_" + id]); var (into, need) = LifeSkills.Into(d, id);
        var m = LifeSkills.Mods(id, lv + gem); string bonus = m.Count == 0 ? def.Perk + " (from level 2)" : string.Join(", ", m.Select(kv => BonusText(kv.Key, kv.Value)));
        var card = CardBox(parent); var h = new HBoxContainer(); h.AddThemeConstantOverride("separation", 8); card.AddChild(h);
        card.TooltipText = def.Desc + "\nPerk: " + def.Perk + "\nNow: " + bonus;
        var badge = Lbl(lv.ToString(), 18, GoldC, h); badge.CustomMinimumSize = new Vector2(28, 0); badge.HorizontalAlignment = HorizontalAlignment.Center; badge.VerticalAlignment = VerticalAlignment.Center;
        var mid = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; mid.AddThemeConstantOverride("separation", 0); h.AddChild(mid);
        var top = new HBoxContainer(); top.AddThemeConstantOverride("separation", 8); mid.AddChild(top);
        Lbl(def.Name + (gem > 0 ? $" (+{gem} gems)" : ""), 14, Parch, top);
        var bl = Lbl(bonus, 12, m.Count == 0 ? Dim : new Color(.7f, .9f, .7f), top);
        bl.ClipText = true; bl.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis; bl.CustomMinimumSize = new Vector2(120, 0); bl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; bl.VerticalAlignment = VerticalAlignment.Center;
        Lbl(need > 0 ? $"{into} / {need} xp" : "max level", 12, Dim, top).VerticalAlignment = VerticalAlignment.Center;
        var bar = new ProgressBar { MinValue = 0, MaxValue = Math.Max(1, need), Value = need > 0 ? into : 1, ShowPercentage = false, CustomMinimumSize = new Vector2(0, 5), MouseFilter = Control.MouseFilterEnum.Ignore };
        bar.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = def.Group == "life" ? GoldC : new Color(.55f, .8f, .95f) }); bar.AddThemeStyleboxOverride("background", new StyleBoxFlat { BgColor = new Color(0, 0, 0, .55f) });
        mid.AddChild(bar);
    }
    /// <summary>A life-stage key as a short readable bonus.</summary>
    static string BonusText(string k, float v) => k switch
    {
        "digP" => $"+{v:0.#}% dig speed", "chopP" => $"+{v:0.#}% chop speed", "gatherSpeedP" => $"+{v:0.#}% gather speed",
        "mineDropChance" or "chopExtraChance" or "gatherExtraChance" => $"{v:0.#}% chance of one more", "mineGemChance" => $"{v:0.##}% gem chance",
        "fishEase" => $"+{v:0.#}% reel zone", "fishLuck" => $"+{v:0.##} catch levels (whole ones count)", "foodP" => $"+{v:0.#}% food strength", "foodDurP" => $"+{v:0.#}% food duration",
        "foodDoubleChance" => $"{v:0.#}% double portion", "craftSaveChance" => $"{v:0.#}% material back", "smithCost" => $"{v:0.#}% honing price",
        "lockW" => $"+{v:0.#}% sweet spot", "lockStrainP" => $"+{v:0.#}% pick strength", "jumpP" => $"+{v:0.#}% jump height", "move" => $"+{v:0.##}% move speed",
        "stRegenP" => $"+{v:0.#}% stamina regen", "sprintCost" => $"{v:0.#}% sprint stamina", "st" => $"+{v:0.#} stamina", "swimP" => $"+{v:0.#}% swim speed",
        "breathP" => $"+{v:0.#}% breath", "sneakP" => $"+{v:0.#}% sneak speed", "stealthP" => $"-{100 - 100 / (1 + v / 100f):0.#}% notice range", "climbP" => $"+{v:0.#}% climb speed",
        "rideP" => $"+{v:0.#}% mount speed", "block" => $"+{v:0.#}% block", _ => $"{k} {v:+0.##;-0.##}",
    };

    // ---------------------------------------------------------------- cooking at a fire
    public void OpenCooking()
    {
        var d = Game.D; Cooking.Ensure(d);
        var v = Frame("cooking_fire", "Cooking", new Vector2(960, 600), OpenCooking); HideInfo();
        CookHeader(v, d, "fire");
        bool fire = Player.Instance?.AtFire ?? false;
        if (!fire) Row(v, "You need a fire: a campfire or a cooking station (Crafting > Blocks) within a few steps.", new Color(1f, .6f, .5f), 14);
        // 2026-12-06: the dishes in categories (UiCats.cs: drinks, soups, fish, meat, baking, garden), a search box and "Only craftable"
        // (hides dishes that cannot be cooked right now: missing ingredients or no fire); the category is remembered
        var head = new VBoxContainer(); head.AddThemeConstantOverride("separation", 4); v.AddChild(head);
        var sc = Scroll(v, 380); sc.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled; var list = Inner(sc);
        var cats = CatList(head, list, "cook:fire", FoodCatList());
        var grids = new Dictionary<string, GridContainer>();
        GridContainer GridOf(string cat)
        {
            if (grids.TryGetValue(cat, out var g)) return g;
            g = new GridContainer { Columns = 2 }; g.AddThemeConstantOverride("h_separation", 10); g.AddThemeConstantOverride("v_separation", 8); CatBox(cats, cat).AddChild(g); return grids[cat] = g;
        }
        foreach (var id in Cooking.Order)
        {
            var r = Cooking.All[id]; bool known = Cooking.Knows(d, id);
            if (!known && r.Kind != "discover") continue;   // level and book recipes show in the cooking book until learned
            var pay = Cooking.Resolve(d, r);
            var card = CardBox(GridOf(FoodCat(r))); card.CustomMinimumSize = new Vector2(450, 0); var cv = new VBoxContainer(); cv.AddThemeConstantOverride("separation", 3); card.AddChild(cv);
            Tag(card, (known ? r.Name : "unknown dish") + " " + string.Join(" ", r.Cost.Keys.Select(k => k == "fish_*" ? "fish" : GatherDb.Mat(k).Name)), pay != null && fire);
            var top = new HBoxContainer(); top.AddThemeConstantOverride("separation", 8); cv.AddChild(top);
            top.AddChild(new ItemSlot { IconId = r.Name, Tint = r.Col, CustomMinimumSize = new Vector2(40, 40), Count = d.Mats.GetValueOrDefault(r.Food), Label = false });   // (its name is beside it)
            var tv = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; top.AddChild(tv);
            Lbl(known ? r.Name : "Unknown dish", 16, known ? r.Col.Lightened(.35f) : Dim, tv);
            var ef = Lbl(known ? Cooking.BuffText(r) : "Cook it once to learn what it does", 12, known ? new Color(.7f, .9f, .7f) : Dim, tv); ef.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            var ing = new HBoxContainer(); ing.AddThemeConstantOverride("separation", 10); cv.AddChild(ing);
            foreach (var (k, n) in r.Cost)
            {
                int have = k == "fish_*" ? d.Mats.Where(kv => kv.Key.StartsWith("fish_")).Sum(kv => kv.Value) : d.Mats.GetValueOrDefault(k);
                var ih = new HBoxContainer(); ih.AddThemeConstantOverride("separation", 4); ing.AddChild(ih);   // the ingredient's picture, name and have / need
                if (k != "fish_*") ih.AddChild(PreviewIcon.Make("mat:" + k, 22));
                Lbl($"{(k == "fish_*" ? "any fish" : GatherDb.Mat(k).Name)} {have}/{n}", 13, have >= n ? new Color(.6f, 1f, .6f) : Muted, ih).VerticalAlignment = VerticalAlignment.Center;
            }
            var br = new HBoxContainer(); br.AddThemeConstantOverride("separation", 8); cv.AddChild(br);
            var rr = r; int bp = Cost(r.Price);
            var cb = Btn(known ? "Cook" : "Try it", () => { if (Player.Instance?.AtFire != true) { Note("You need a fire to cook", new Color(1, .6f, .5f)); return; } if (Cooking.Cook(Game.D, rr) is { } why) { Note(why, new Color(1, .6f, .5f)); Sfx.UiError(); } OpenCooking(); }, true);
            cb.Disabled = pay == null || !fire; PriceStyle(cb, pay != null && fire); br.AddChild(cb);
            if (known)
            {
                var c5 = Btn("Cook x5", () => { if (Player.Instance?.AtFire != true) return; for (int i = 0; i < 5; i++) if (Cooking.Cook(Game.D, rr) != null) break; OpenCooking(); }, true);
                c5.Disabled = pay == null || !fire; PriceStyle(c5, pay != null && fire); br.AddChild(c5);
            }
            Lbl($"+{r.Xp} xp", 12, Dim, br).VerticalAlignment = VerticalAlignment.Center;
        }
        CatDone(list, cats);
    }
    void CookHeader(Node v, PlayerStats d, string cur)
    {
        var top = new HBoxContainer(); top.AddThemeConstantOverride("separation", 10); v.AddChild(top);
        Tabs(top, cur, ("fire", "At the fire", OpenCooking), ("book", "Cooking book", OpenCookbook));
        top.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        int lv = LifeSkills.Level(d, Cooking.Skill); var (into, need) = LifeSkills.Into(d, Cooking.Skill);
        Lbl($"Cooking level {lv}   {into}/{need} xp", 15, GoldC, top);
        var m = LifeSkills.Mods(Cooking.Skill, LifeSkills.Effective(Cooking.Skill));
        if (m.Count > 0) Row(v, "Your cooking: " + string.Join(", ", m.Select(kv => BonusText(kv.Key, kv.Value))), new Color(.7f, .9f, .7f), 13);
    }

    // ---------------------------------------------------------------- the cooking book
    public void OpenCookbook()
    {
        var d = Game.D; Cooking.Ensure(d);
        var v = Frame("cooking_book", "Cooking Book", new Vector2(960, 600), OpenCookbook); HideInfo();
        CookHeader(v, d, "book");
        int known = Cooking.Order.Count(id => Cooking.Knows(d, id));
        Row(v, $"{known} of {Cooking.Order.Count} recipes learned. Cook at a campfire or a cooking station; click food in your pack (Materials) or Eat here.", Dim, 13);
        // 2026-12-06: in categories (UiCats.cs), learned first in each; a search box (no switch: the book lists what you know and what you do not)
        var head = new VBoxContainer(); head.AddThemeConstantOverride("separation", 4); v.AddChild(head);
        var sc = Scroll(v, 400); sc.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled; var host = Inner(sc); host.AddThemeConstantOverride("separation", 6);
        var cats = CatList(head, host, "cook:book", FoodCatList(), "");
        foreach (var (title, filter) in new (string, Func<Cooking.Recipe, bool>)[] { ("LEARNED", r => Cooking.Knows(d, r.Id)), ("NOT YET LEARNED", r => !Cooking.Knows(d, r.Id)) })
        {
            var list = Cooking.Order.Select(i => Cooking.All[i]).Where(filter).ToList(); if (list.Count == 0) continue;
            var heads = new HashSet<string>();
            foreach (var r in list)
            {
                var box = CatBox(cats, FoodCat(r)); if (heads.Add(FoodCat(r))) Header(title, box);
                bool kn = Cooking.Knows(d, r.Id); var card = CardBox(box); var h = new HBoxContainer(); h.AddThemeConstantOverride("separation", 10); card.AddChild(h);
                Tag(card, (kn || r.Kind != "discover" ? r.Name : "unknown dish") + " " + Cooking.CostText(r));
                int have = d.Mats.GetValueOrDefault(r.Food);
                h.AddChild(new ItemSlot { IconId = r.Name, Tint = r.Col, CustomMinimumSize = new Vector2(44, 44), Count = have, Label = false });   // (its name is beside it)
                var tv = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; tv.AddThemeConstantOverride("separation", 1); h.AddChild(tv);
                Lbl(kn ? r.Name : "???  " + (r.Kind == "discover" ? "an unknown dish" : r.Name), 16, kn ? r.Col.Lightened(.35f) : Dim, tv);
                Lbl("Ingredients: " + Cooking.CostText(r), 12, Parch, tv);
                string how = r.Kind switch { "level" => $"Learned at cooking level {r.Level}", "book" => $"Recipe book sold by the merchant ({r.Price}g)", "discover" => "Discover it: cook these ingredients together at a fire", _ => "" };
                var ef = Lbl(kn ? Cooking.BuffText(r) : how, 12, kn ? new Color(.7f, .9f, .7f) : Dim, tv); ef.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                if (kn && have > 0) { string fk = r.Food; var eb = Btn($"Eat ({have})", () => { Cooking.Eat(fk); OpenCookbook(); }, true); PriceStyle(eb, true); h.AddChild(eb); }
            }
        }
        CatDone(host, cats);
    }

    // ---------------------------------------------------------------- lockpicking
    public void OpenLockpick(Vector3I c, bool door)
    {
        var a = BlockWorld.I?.Area; if (a == null) return;
        var def = Blocks.Def(a.Get(c.X, c.Y, c.Z)); string nm = def.Name;
        var v = Frame("lockpick", "Pick the Lock", new Vector2(640, 560), () => { }); HideInfo();
        int picks = Game.D.Mats.GetValueOrDefault(Lockpick.Item);
        Row(v, $"{nm}{(BlockUse.Owner(a, c) is { Length: > 0 } o ? " of " + o : "")}   ·   {picks} lockpick{(picks == 1 ? "" : "s")}   ·   lockpicking level {LifeSkills.Level("lockpicking")}", Parch, 15);
        var lp = new Lockpick { Cell = c, Door = door, LockName = nm, Diff = def.Sound == "iron" ? .6f : def.Key.Contains("dark") ? .45f : .3f, CustomMinimumSize = new Vector2(580, 360) };
        lp.Finished = () =>
        {
            if (!IsInstanceValid(lp) || _panelName != "lockpick") return;
            if (!lp.Solved || lp.Turn < .999f) { Close(); return; }
            if (door) { BlockUse.SetDoor(a, c.X, c.Y, c.Z, true); Close(); }
            else BlockUse.OpenChest(a, c);
        };
        v.AddChild(lp);
        Row(v, $"{Inputs.KeyOf(Inputs.Left)} / {Inputs.KeyOf(Inputs.Right)} or the left stick: move the pick.   Hold {Inputs.KeyOf(Inputs.Jump)} or {Inputs.KeyOf(Inputs.Use)} (pad A / RT): turn the lock.   Off the sweet spot the lock stops and the pick strains, then snaps.", Dim, 13);
    }
    /// <summary>A-10: the same minigame for a lock that is not a block (a locked treasure chest, Props.cs): picked calls back and the window closes.</summary>
    public void OpenLockpickFor(string name, float diff, string key, Action picked)
    {
        var v = Frame("lockpick", "Pick the Lock", new Vector2(640, 560), () => { }); HideInfo();
        int picks = Game.D.Mats.GetValueOrDefault(Lockpick.Item);
        Row(v, $"{name}   ·   {picks} lockpick{(picks == 1 ? "" : "s")}   ·   lockpicking level {LifeSkills.Level("lockpicking")}", Parch, 15);
        var lp = new Lockpick { LockName = name, LockKey = key, Diff = Mathf.Clamp(diff, 0f, 1f), CustomMinimumSize = new Vector2(580, 360) };
        lp.Finished = () =>
        {
            if (!IsInstanceValid(lp) || _panelName != "lockpick") return;
            bool ok = lp.Solved && lp.Turn >= .999f; Close();
            if (ok) picked();
        };
        v.AddChild(lp);
        Row(v, $"{Inputs.KeyOf(Inputs.Left)} / {Inputs.KeyOf(Inputs.Right)} or the left stick: move the pick.   Hold {Inputs.KeyOf(Inputs.Jump)} or {Inputs.KeyOf(Inputs.Use)} (pad A / RT): turn the lock.   Off the sweet spot the lock stops and the pick strains, then snaps.", Dim, 13);
    }
    public static Lockpick? LockpickGame => Lockpick.Cur;

    // ---------------------------------------------------------------- the merchant: lockpicks and recipe books
    void LifeShopRows(VBoxContainer picks, VBoxContainer list, string tab)
    {
        var d = Game.D; int lpc = Cost((int)LifeSkills.T("lockpickPrice", 25));   // Cost: by standing with the shopkeeper (F-28, UiShop.cs)
        AddRow(picks, $"Lockpicks x2  (have {d.Mats.GetValueOrDefault(Lockpick.Item)})", Colors.White, $"Buy {lpc}g", () => { if (d.Gold < lpc) { Sfx.UiError(); Note("Not enough gold", new Color(1, .5f, .5f)); return; } d.Gold -= lpc; d.Mats[Lockpick.Item] = d.Mats.GetValueOrDefault(Lockpick.Item) + 2; Traded(); Sfx.Play("coin"); Game.Notify(); OpenShop(tab); }, d.Gold >= lpc, "mat:" + Lockpick.Item);
        Cooking.Ensure(d);
        foreach (var r in Cooking.All.Values.Where(r => r.Kind == "book" && !Cooking.Knows(d, r.Id)))
        {
            var rr = r; int bp = Cost(r.Price);
            AddRow(list, $"Recipe book: {r.Name}  ({Cooking.CostText(r)})", r.Col.Lightened(.3f), $"Buy {bp}g", () => { if (d.Gold < bp) { Sfx.UiError(); Note("Not enough gold", new Color(1, .5f, .5f)); return; } d.Gold -= bp; Cooking.Learn(d, rr.Id); Traded(); Sfx.Play("coin"); Note($"New recipe: {rr.Name} (Cooking book)", UiTheme.Highlight); Game.Notify(); OpenShop(tab); }, d.Gold >= bp, "mat:" + rr.Food);
        }
    }

    // ---------------------------------------------------------------- crafting XP (UiCraft Go) and its perk
    static void CraftedLife(Dictionary<string, int> cost)
    {
        int total = cost.Values.Sum(); LifeSkills.Award("crafting", Mathf.Min(12f, 1.5f + total * .5f));
        if (total > 0 && GD.Randf() * 100f < StatPipeline.Key("craftSaveChance"))
        {
            var k = cost.Keys.ElementAt((int)(GD.Randi() % (uint)cost.Count)); Game.D.Mats[k] = Game.D.Mats.GetValueOrDefault(k) + 1;
            Note($"Crafting: you saved 1 {GatherDb.Mat(k).Name}", new Color(.7f, .9f, .7f));
        }
    }
}
