using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// The Builder's Box (2026-12-05): one storage for building things (blocks "blk_*" and furniture / station placeables) with no stack limit,
/// kept in PlayerStats.BoxMats. Two ways to reach it: a placed Builder's Box (station "builder", data/placeables.json builders_box; Interact
/// opens it, building nearby draws from it) and the Builder's Bag carried in the pack (builders_bag: reaches it anywhere). Build mode takes
/// blocks and furniture from the pack first, then from the box (Have / Take). The window (Ui.OpenBuilderBox; build mode: the Builder's
/// Box key, pad Y) moves stacks between pack and box, filters by name, and puts any block or furniture on a build hotbar slot.
/// Hotbar keys (Game.D.BuildBar, PlayerBlocks.cs): "stone" a block, "*stone" a block pinned there by hand (kept at 0), "pl:pl_chair" a
/// furniture or station (always pinned), "bp:file" a blueprint (BuildLibrary.cs).
/// </summary>
public static class BuilderBox
{
    public const string BagMat = "pl_builders_bag";
    public static Dictionary<string, int> Store => Game.D.BoxMats ??= new();
    /// <summary>The Builder's Bag is in the pack: the box is reachable anywhere.</summary>
    public static bool Carried => Game.D.Mats.GetValueOrDefault(BagMat) > 0;
    /// <summary>A placed Builder's Box (or set-down bag) within data/placeables.json builderRange metres.</summary>
    public static bool Near => PlacedItems.StationNear("builder", PlacedItems.F("builderRange", 8f));
    public static bool Access => !Game.Online && (Carried || Near);
    static float _accT; static bool _acc;
    /// <summary>Access, re-checked at most 4 times a second (the hotbar asks every frame).</summary>
    public static bool AccessCached { get { float now = Time.GetTicksMsec() / 1000f; if (now - _accT > .25f) { _accT = now; _acc = Access; } return _acc; } }

    /// <summary>A building thing: a block's pack item or a placeable's material (not the bag itself, which is how the box is carried).</summary>
    public static bool IsBuildMat(string mat) => mat != BagMat && ((mat.StartsWith("blk_") && Blocks.Exists(mat[4..])) || PlacedItems.ForItem(mat) != null);
    /// <summary>How many the hero can build with: the pack, plus the box when it is reachable.</summary>
    public static int Have(string mat) => mat == "" ? 0 : Game.D.Mats.GetValueOrDefault(mat) + (AccessCached ? Store.GetValueOrDefault(mat) : 0);
    /// <summary>Uses n: from the pack first, then the box (if reachable). False (nothing taken) if there are not enough.</summary>
    public static bool Take(string mat, int n = 1)
    {
        var m = Game.D.Mats; int p = m.GetValueOrDefault(mat), b = Access ? Store.GetValueOrDefault(mat) : 0;
        if (p + b < n) return false;
        int fromPack = Math.Min(p, n); if (fromPack > 0) { m[mat] = p - fromPack; if (m[mat] <= 0) m.Remove(mat); }
        int rest = n - fromPack; if (rest > 0) { Store[mat] = b - rest; if (Store[mat] <= 0) Store.Remove(mat); }
        return true;
    }
    /// <summary>Moves n (all when n &lt;= 0) of a material between the pack and the box.</summary>
    public static int Move(string mat, bool toBox, int n = 0)
    {
        var from = toBox ? Game.D.Mats : Store; var to = toBox ? Store : Game.D.Mats;
        int have = from.GetValueOrDefault(mat); if (n <= 0 || n > have) n = have; if (n <= 0) return 0;
        from[mat] = have - n; if (from[mat] <= 0) from.Remove(mat);
        to[mat] = to.GetValueOrDefault(mat) + n; Game.Notify(); return n;
    }

    // ---------------------------------------------------------------- hotbar keys
    public static string Unpin(string k) => k.StartsWith("*") ? k[1..] : k;
    public static bool IsPlKey(string k) => k.StartsWith("pl:");
    /// <summary>The pack material a hotbar key builds with ("" = a blueprint or an empty slot).</summary>
    public static string MatOf(string raw)
    {
        string k = Unpin(raw); if (k == "" || BuildLibrary.IsBarKey(k)) return "";
        if (IsPlKey(k)) return k[3..];
        return Blocks.Exists(k) ? Blocks.Item(k) : "";
    }
    /// <summary>The placeable a hotbar key sets down as a model (furniture, or a station / chest block), or null for a plain block.</summary>
    public static PlDef? PlOf(string raw) { string m = MatOf(raw); return m == "" ? null : PlacedItems.ForItem(m); }
    /// <summary>The hotbar key for a material: a block key (pinned) or "pl:" + the material.</summary>
    public static string KeyFor(string mat)
    {
        if (mat.StartsWith("blk_") && Blocks.Exists(mat[4..]) && PlacedItems.ForItem(mat) == null) return "*" + mat[4..];
        return "pl:" + mat;
    }
    /// <summary>The name of what a hotbar key holds.</summary>
    public static string NameOf(string raw)
    {
        string k = Unpin(raw);
        if (IsPlKey(k)) return PlacedItems.ForItem(k[3..])?.Name ?? GatherDb.Mat(k[3..]).Name;
        if (Blocks.Exists(k)) return Blocks.Def(Blocks.Id(k)).Name;
        if (BuildLibrary.IsBarKey(k) && BuildLibrary.FromBar(k) is { } d) return "Blueprint: " + d.Name;
        return "";
    }
    /// <summary>Puts a material on the build hotbar (slot 0-8; -1 = the chosen slot of the build hotbar). Returns the slot (1-9) or 0.</summary>
    public static int Assign(string mat, int slot = -1)
    {
        if (!IsBuildMat(mat)) { Ui.Note("Only blocks and furniture go on the build hotbar", new Color(1f, .6f, .5f)); return 0; }
        if (Player.Instance is not { } p) return 0;
        int at = p.BarAssign(KeyFor(mat), slot);
        if (at > 0) { Ui.Note($"{GatherDb.Mat(mat).Name} is on build slot {at}", UiTheme.Highlight); Sfx.Play("click"); }
        return at;
    }
}

/// <summary>The Builder's Box window.</summary>
public partial class Ui
{
    static string _bbSearch = ""; static int _bbSlot = -1;
    /// <summary>
    /// Builder's Box: the 9 build hotbar slots on top (click one to choose it, right-click to clear it), a name filter, then the pack's
    /// building things and the box's. Click moves a whole stack across (box only when reachable); right-click (pad: Y) puts it on the
    /// chosen hotbar slot. Opened from the placed box, from build mode (Builder's Box key) and from the pack toolbar.
    /// </summary>
    public void OpenBuilderBox()
    {
        var d = Game.D; bool acc = BuilderBox.Access; var store = BuilderBox.Store;
        void Re() => OpenBuilderBox();
        var v = Frame("builderbox", "Builder's Box", new Vector2(1060, 640), Re);
        // the build hotbar
        var bar = new HBoxContainer(); bar.AddThemeConstantOverride("separation", 6); v.AddChild(bar);
        Lbl("Build hotbar", 15, Gold, bar).VerticalAlignment = VerticalAlignment.Center;
        var keys = Player.Instance?.HotbarKeys; int sel = _bbSlot >= 0 ? _bbSlot : Player.Instance?.HotbarSel ?? 0;
        for (int i = 0; i < 9; i++)
        {
            int si = i; string raw = keys != null && i < keys.Count ? keys[i] : ""; string mat = BuilderBox.MatOf(raw);
            var cell = new ItemSlot { CustomMinimumSize = new Vector2(52, 52), Selected = i == sel, Label = false, Empty = (i + 1).ToString() };
            if (mat != "") { cell.IconId = "pv:mat:" + mat; cell.Caption = BuilderBox.NameOf(raw); cell.Count = BuilderBox.Have(mat); cell.Tint = GatherDb.Mat(mat).Col; }
            else if (raw != "") cell.Caption = BuilderBox.NameOf(raw);
            cell.TooltipText = $"Slot {i + 1}: " + (raw == "" ? "empty" : BuilderBox.NameOf(raw)) + "\nClick: choose this slot   Right-click: clear it";
            cell.Clicked += right =>
            {
                if (right) { Player.Instance?.BarAssign("", si); Sfx.Play("click", .6f, .8f); }
                else { _bbSlot = si; Sfx.Play("click"); }
                Re();
            };
            bar.AddChild(cell);
        }
        // the filter and the moves
        var top = new HBoxContainer(); top.AddThemeConstantOverride("separation", 10); v.AddChild(top);
        var search = new LineEdit { Text = _bbSearch, PlaceholderText = "Find: stone, chair, candle...", ClearButtonEnabled = true, MaxLength = 30, CustomMinimumSize = new Vector2(260, 32) }; top.AddChild(search);
        search.TextSubmitted += s => { _bbSearch = s.Trim(); Re(); };
        search.TextChanged += s => { _bbSearch = s.Trim(); _bbTyped = true; Callable.From(() => { if (_panelName == "builderbox") Re(); }).CallDeferred(); };
        string reach = BuilderBox.Carried ? "Bag in your pack: the box goes with you" : BuilderBox.Near ? "At the box" : "Out of reach: carry a Builder's Bag or stand near a Builder's Box";
        Lbl(reach, 14, acc ? Dim : ErrRed, top).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        if (acc)
        {
            top.AddChild(Btn("Store all", () => { foreach (var k in d.Mats.Keys.ToList()) if (BuilderBox.IsBuildMat(k)) BuilderBox.Move(k, true); Sfx.Play("click"); Re(); }, true));
            top.AddChild(Btn("Take all", () => { foreach (var k in store.Keys.ToList()) BuilderBox.Move(k, false); Sfx.Play("click"); Re(); }, true));
        }
        Lbl($"Click: move the stack across.   Right-click ({(Inputs.PadStyle == "playstation" ? "Triangle" : "Y")}): put it on build slot {sel + 1}.", 13, Dim, v);
        var cols = new HBoxContainer(); cols.AddThemeConstantOverride("separation", 22); v.AddChild(cols);
        const float Cell = 56, Gap = 5; const int Rows = 6;
        GridContainer Grid(string head, int columns)
        {
            var b = new VBoxContainer(); cols.AddChild(b); Header(head, b);
            var s = new ScrollContainer { CustomMinimumSize = new Vector2(columns * Cell + (columns - 1) * Gap + 14, Rows * Cell + (Rows - 1) * Gap + 4), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true }; b.AddChild(s);
            var g = new GridContainer { Columns = columns }; g.AddThemeConstantOverride("h_separation", (int)Gap); g.AddThemeConstantOverride("v_separation", (int)Gap); s.AddChild(g); return g;
        }
        bool Match(string mat) => _bbSearch == "" || GatherDb.Mat(mat).Name.Contains(_bbSearch, StringComparison.OrdinalIgnoreCase) || mat.Contains(_bbSearch, StringComparison.OrdinalIgnoreCase);
        IEnumerable<KeyValuePair<string, int>> Sorted(Dictionary<string, int> src) => src.Where(kv => kv.Value > 0 && BuilderBox.IsBuildMat(kv.Key) && Match(kv.Key)).OrderBy(kv => kv.Key.StartsWith("blk_") ? 0 : 1).ThenBy(kv => GatherDb.Mat(kv.Key).Name);
        void Fill(GridContainer g, Dictionary<string, int> src, bool inBox)
        {
            int n = 0;
            foreach (var kv in Sorted(src).ToList())
            {
                string mat = kv.Key; var m = GatherDb.Mat(mat); n++;
                var cell = new ItemSlot { IconId = "pv:mat:" + mat, Caption = m.Name, Count = kv.Value, Tint = m.Col, CustomMinimumSize = new Vector2(Cell, Cell) };
                var pd = PlacedItems.ForItem(mat);
                cell.TooltipText = $"{m.Name} x{kv.Value}" + (pd != null ? (pd.Small ? "  (small: 16 fit on one block)" : pd.HasFp ? $"  ({pd.CellsX} x {pd.CellsZ} blocks)" : "") : "") +
                                   (acc ? $"\nClick: {(inBox ? "take it into the pack" : "store it in the box")}" : "") + $"\nRight-click: put it on build slot {sel + 1}";
                cell.Clicked += right =>
                {
                    HideTip();
                    if (right) { BuilderBox.Assign(mat, sel); Re(); return; }
                    if (!acc) { Note("The box is out of reach", ErrRed); Sfx.UiError(); return; }
                    BuilderBox.Move(mat, !inBox); Sfx.Play("click"); Re();
                };
                g.AddChild(cell);
            }
            for (; n < g.Columns * Rows; n++) g.AddChild(new ItemSlot { CustomMinimumSize = new Vector2(Cell, Cell) });
        }
        var pg = Grid("PACK: BLOCKS AND FURNITURE", 7); Fill(pg, d.Mats, false);
        var bg = Grid(acc ? $"BUILDER'S BOX  ({store.Values.Sum()} things)" : "BUILDER'S BOX  (out of reach)", 9);
        if (acc) Fill(bg, store, true); else for (int i = 0; i < 9 * Rows; i++) bg.AddChild(new ItemSlot { CustomMinimumSize = new Vector2(Cell, Cell) });
        if (_bbTyped) { _bbTyped = false; FocusSearchLater(search); }   // the rebuild after a typed letter keeps the caret in the box
    }
    static bool _bbTyped;
    static void FocusSearchLater(LineEdit e) => Callable.From(() => { if (GodotObject.IsInstanceValid(e)) { e.GrabFocus(); e.CaretColumn = e.Text.Length; } }).CallDeferred();
}
