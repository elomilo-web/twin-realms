using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// Category tabs for long lists (2026-12-06, the owner: "crafting and buying things needs categories for items, not long lists"). Every
/// crafting station's recipe book, the cooking window and book, the merchant's Buy and Sell tabs and the tavern menu put their rows in one
/// box per category. Over the list: a row of category chips with how many each shows, a search box and the "Only craftable / affordable"
/// switch (UiPrefs.CraftableOnly, shared) with its count. The chosen category is remembered per list (the station and its tab, the shop
/// tab...) for the session, and so is the search. Typing searches every category at once (each shows its name over its matches).
/// Choosing a chip, typing and the switch only show and hide rows: the window is not rebuilt, so the caret stays in the search box.
/// A row is a Control tagged with <see cref="Tag"/> (AddRow and ItemRow tag theirs): meta "find" (lower-case text the search looks in) and
/// "ok" (it can be made / afforded now). Untagged children (headers, "Sell all" buttons) stay with their category.
/// </summary>
public partial class Ui
{
    static readonly Dictionary<string, string> _catLast = new(), _catFind = new();
    /// <summary>The id of the All chip (every category at once).</summary>
    const string AllCat = "*all";
    CatView? _catView;

    sealed class CatView
    {
        public string Key = "", Word = "";
        public readonly List<(string Id, string Name, VBoxContainer Box, Label Head)> Cats = new();
        public readonly Dictionary<string, Button> Chips = new();
        public HFlowContainer? Flow; public Label? Count, Empty;
    }

    /// <summary>Marks a list row for the category list: the text the search looks in, and whether it can be made / afforded now.</summary>
    static void Tag(Control row, string find, bool ok = true) { row.SetMeta("find", find.ToLowerInvariant()); row.SetMeta("ok", ok); }

    /// <summary>
    /// Builds a category list: the chips, the search box and (word != "") the Only switch go into head; one box per category goes into
    /// list (fill them with <see cref="CatBox"/>, then call <see cref="CatDone"/>). key: what is remembered ("craft:table/blocks", "shop:buy").
    /// </summary>
    CatView CatList(Node head, VBoxContainer list, string key, IEnumerable<(string id, string name)> cats, string word = "craftable",
        string tip = "Hide what you cannot make right now (missing materials, level or station).")
    {
        var cv = new CatView { Key = key, Word = word }; _catView = cv;
        var flow = new HFlowContainer(); flow.AddThemeConstantOverride("h_separation", 4); flow.AddThemeConstantOverride("v_separation", 4); head.AddChild(flow); cv.Flow = flow;
        // 2026-12-06 (the owner: "an option for show all as well as categories"): the All chip comes first and is what a list opens on
        // the first time; it shows every category, each under its name
        var allB = Btn("All", () => { _catLast[key] = AllCat; CatRefresh(cv); }, true); allB.FocusMode = Control.FocusModeEnum.None; allB.TooltipText = "Show everything";
        flow.AddChild(allB); cv.Chips[AllCat] = allB;
        foreach (var (id, name) in cats)
        {
            if (cv.Chips.ContainsKey(id) || id == AllCat) continue;
            var box = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; box.AddThemeConstantOverride("separation", 6); box.SetMeta("cat", id); list.AddChild(box);
            var hl = Lbl(name.ToUpperInvariant(), 12, UiTheme.Highlight, box); hl.Visible = false;
            cv.Cats.Add((id, name, box, hl));
            string cid = id;
            var b = Btn(name, () => { _catLast[key] = cid; CatRefresh(cv); }, true); b.FocusMode = Control.FocusModeEnum.None; b.TooltipText = "Show " + name;
            flow.AddChild(b); cv.Chips[id] = b;
        }
        var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 8); head.AddChild(row);
        var find = new LineEdit { Text = _catFind.GetValueOrDefault(key, ""), PlaceholderText = "Search...", ClearButtonEnabled = true, MaxLength = 30, CustomMinimumSize = new Vector2(220, 30) };
        find.TextChanged += s => { _catFind[key] = s.Trim(); CatRefresh(cv); };
        row.AddChild(find);
        if (word != "")
        {
            var cb = new CheckBox { Text = "Only " + word, ButtonPressed = UiPrefs.CraftableOnly, FocusMode = Control.FocusModeEnum.None, TooltipText = tip + " Remembered between sessions." };
            cb.AddThemeFontSizeOverride("font_size", UiTheme.Small);
            cb.Toggled += on => { Sfx.Play("click"); UiPrefs.CraftableOnly = on; CatRefresh(cv); };
            row.AddChild(cb);
            cv.Count = Lbl("", UiTheme.Small, Dim, row); cv.Count.VerticalAlignment = VerticalAlignment.Center;
        }
        cv.Empty = CraftHint(list, "", 13); cv.Empty.Visible = false;
        return cv;
    }

    /// <summary>The box of a category (the first one when the id is unknown).</summary>
    static VBoxContainer CatBox(CatView cv, string id) { foreach (var c in cv.Cats) if (c.Id == id) return c.Box; return cv.Cats[0].Box; }

    /// <summary>After the rows are added: shows the chosen category now and again once the rows queued with Later are built.</summary>
    void CatDone(VBoxContainer list, CatView cv) { CatRefresh(cv); Later(list, () => CatRefresh(cv)); }

    static void CatRows(Node n, int depth, Action<Control> row)
    {
        foreach (var ch in n.GetChildren())
        {
            if (ch is not Control c) continue;
            if (c.HasMeta("find")) row(c);
            else if (depth < 2 && c is Container && c is not PanelContainer) CatRows(c, depth + 1, row);
        }
    }

    /// <summary>Shows the chosen category (or every category's matches while searching), hides rows the switch or the search leaves out,
    /// and writes the counts on the chips.</summary>
    void CatRefresh(CatView cv)
    {
        if (cv.Cats.Count == 0 || !IsInstanceValid(cv.Cats[0].Box)) return;
        string f = _catFind.GetValueOrDefault(cv.Key, "").ToLowerInvariant(); bool only = cv.Word != "" && UiPrefs.CraftableOnly;
        var counts = new Dictionary<string, int>(); int all = 0, okAll = 0;
        foreach (var (id, _, box, _) in cv.Cats)
        {
            int n = 0;
            CatRows(box, 0, r =>
            {
                bool ok = !r.HasMeta("ok") || r.GetMeta("ok").AsBool(); all++; if (ok) okAll++;
                bool show = (f == "" || r.GetMeta("find").AsString().Contains(f)) && (!only || ok);
                r.Visible = show; if (show) n++;
            });
            counts[id] = n;
        }
        string cur = _catLast.GetValueOrDefault(cv.Key, AllCat);   // (first time: All)
        if (cur != AllCat && !counts.ContainsKey(cur)) cur = AllCat;
        bool every = f != "" || cur == AllCat; int shown = 0, sum = 0;
        foreach (var (id, name, box, head) in cv.Cats)
        {
            bool vis = every ? counts[id] > 0 : id == cur; box.Visible = vis; head.Visible = every && vis && cv.Cats.Count > 1; if (vis) shown += counts[id]; sum += counts[id];
            if (cv.Chips.TryGetValue(id, out var b))
            {
                b.Text = $"{name}  {counts[id]}"; Mark(b, f == "" && id == cur);
                b.Modulate = counts[id] > 0 || (f == "" && id == cur) ? Colors.White : new Color(1, 1, 1, .5f);
            }
        }
        if (cv.Chips.TryGetValue(AllCat, out var ab)) { ab.Text = $"All  {sum}"; Mark(ab, f == "" && cur == AllCat); }
        if (cv.Flow != null) cv.Flow.Visible = cv.Cats.Count > 1 || f != "";
        if (cv.Count != null) { cv.Count.Text = $"{okAll} of {all} {cv.Word}"; cv.Count.AddThemeColorOverride("font_color", okAll > 0 ? Good : Dim); }
        if (cv.Empty != null)
        {
            cv.Empty.Visible = shown == 0;
            cv.Empty.Text = f != "" ? $"Nothing matches \"{f}\"." : only ? $"Nothing {cv.Word} here right now. Untick Only {cv.Word} to see everything." : "Nothing here.";
        }
    }

    /// <summary>For the autoplay bot: shows the category holding a control (a row in a hidden category cannot be clicked). True when it was hidden.</summary>
    public bool DevReveal(Control? c)
    {
        if (c == null || _catView is not { } cv) return false;
        for (Node? n = c; n != null; n = n.GetParent())
            if (n is Control k && k.HasMeta("cat"))
            {
                string id = k.GetMeta("cat").AsString(); bool was = k.Visible && c.IsVisibleInTree();
                if (_catLast.GetValueOrDefault(cv.Key, AllCat) != AllCat) _catLast[cv.Key] = id; _catFind[cv.Key] = ""; UiPrefs.CraftableOnly = UiPrefs.CraftableOnly && c.GetMeta("ok", true).AsBool();   // (All already shows every category)
                CatRefresh(cv); return !was;
            }
        return false;
    }

    // ---------------------------------------------------------------- dish categories (cooking, the cooking book, the tavern)
    static readonly string[] FoodCats = { "Drinks", "Soups & stews", "Fish", "Meat", "Baking", "Garden" };
    /// <summary>The category of a dish: drinks, soups and stews, fish, meat, baking (wheat, corn bread, pies), the rest from the garden.</summary>
    static string FoodCat(Cooking.Recipe r)
    {
        string n = r.Name.ToLowerInvariant();
        if (n.Contains("tea") || n.Contains("cider") || n.Contains("ale") && !n.Contains("kale") || n.Contains("juice") || n.Contains("wine") || n.Contains("milk tea")) return "Drinks";
        if (n.Contains("stew") || n.Contains("soup") || n.Contains("broth") || n.Contains("chowder")) return "Soups & stews";
        if (r.Cost.Keys.Any(k => k.StartsWith("fish_"))) return "Fish";
        if (r.Cost.ContainsKey("meat") || r.Cost.ContainsKey("antler")) return "Meat";
        if (r.Cost.ContainsKey("wheat") || n.Contains("bread") || n.Contains("pie") || n.Contains("cake") || n.Contains("tart")) return "Baking";
        return "Garden";
    }
    static IEnumerable<(string, string)> FoodCatList() => FoodCats.Select(c => (c, c));
}
