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
/// Box key, pad Y) moves stacks between pack and box, filters by name, and puts any block, furniture or life tool on a build hotbar slot.
/// Life tools (pickaxe, axe, shovel, hoe items: PlayerStats.BoxTools; the fishing rod: PlayerStats.BoxRod) live here (2026-12-06, the
/// owner: "mining and life tools are not in player inventory, they are in the builder's box separate inventory"): a separate tool
/// inventory that always goes with the hero (no reach needed). Crafted, forged, bought tools go straight in; any tool that reaches the pack
/// or storage (picked up, a chest, a trade, an older save) is moved in by SweepTools. They sell at a merchant's Sell tab (Tools), repair
/// at a smith, and drop from this window.
/// Hotbar keys (Game.D.BuildBar, PlayerBlocks.cs): "stone" a block, "*stone" a block set there by hand, "pl:pl_chair" a furniture or
/// station, "tool:&lt;uid&gt;" a tool item, "rod" the fishing rod, "bp:file" a blueprint (BuildLibrary.cs). A block or furniture slot is
/// cleared when none is left in the pack and the box; a tool slot stays until the tool is gone (worn-out tools stay: they can be repaired).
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

    /// <summary>How many there are at all (the pack plus the box, reachable or not): the hotbar clears a slot when this is 0.</summary>
    public static int Count(string mat) => mat == "" ? 0 : Game.D.Mats.GetValueOrDefault(mat) + Store.GetValueOrDefault(mat);

    // ---------------------------------------------------------------- life tools (2026-12-05): tool items and the fishing rod
    public const string RodKey = "rod";
    /// <summary>2026-12-06 (the owner: "to collect fluids with buckets they need to be in hand"): the bucket slot. While it is the chosen
    /// build slot the hero holds a bucket: Use / Attack on a water or lava source fills an empty one, on a block face pours a full one
    /// (PlayerBlocks.BucketInput). Buckets stay pack materials (data/gather.json); the slot stands for all of them.</summary>
    public const string BucketKey = "bucket";
    public static List<Item> BoxTools => Game.D.BoxTools ??= new();
    public static bool IsToolKey(string k) => k == RodKey || k == BucketKey || k.StartsWith("tool:");
    public static string ToolKey(Item it) { if (it.Uid == 0) it.Uid = ToolDb.NewUid(Game.D); return "tool:" + it.Uid; }
    /// <summary>The tool item of a "tool:&lt;uid&gt;" key: in the pack, else in the box (inBox; reachable or not); null = gone.</summary>
    public static Item? ToolItem(string k, out bool inBox)
    {
        inBox = false; if (!k.StartsWith("tool:") || !int.TryParse(k[5..], out int uid) || uid == 0) return null;
        var it = Game.D.Inv.FirstOrDefault(x => x.Tool != null && x.Uid == uid); if (it != null) return it;
        it = BoxTools.FirstOrDefault(x => x.Uid == uid); inBox = it != null; return it;
    }
    /// <summary>The tool item usable now. 2026-12-06: tools live in the Builder's Box's own tool inventory, which always goes with the hero
    /// (the owner: "mining and life tools are not in player inventory, they are in the builder's box separate inventory").</summary>
    public static Item? ToolUsable(string k) => ToolItem(k, out _);
    public static bool RodOwned => Game.D.Rod > 0 || Game.D.BoxRod > 0;
    /// <summary>The rod can be used: it is owned (it lives in the Builder's Box's tool inventory, always with the hero).</summary>
    public static bool RodReach => RodOwned;
    /// <summary>A tool slot's thing still exists (broken tools too: they can be repaired).</summary>
    public static bool ToolExists(string k) => k == RodKey ? RodOwned : k == BucketKey ? Buckets.Owned : ToolItem(k, out _) != null;
    /// <summary>Moves a tool item from the pack into the box (tools never go back into the pack).</summary>
    public static bool MoveTool(Item it, bool toBox)
    {
        if (!toBox || !Game.D.Inv.Remove(it)) return false;
        if (!BoxTools.Contains(it)) BoxTools.Add(it);
        Game.Notify(); return true;
    }
    /// <summary>Moves the fishing rod from the pack's count into the box.</summary>
    public static bool MoveRod(bool toBox)
    {
        var d = Game.D; if (!toBox || d.Rod <= 0) return false;
        d.BoxRod += d.Rod; d.Rod = 0; Game.Notify(); return true;
    }
    /// <summary>
    /// 2026-12-06: every tool item in the pack or home storage (and the rod's pack count) moves into the Builder's Box. Runs on load
    /// (ToolDb.Ensure: old saves migrate), when the pack opens and twice a second in the world (PlayerBlocks.BlockInput), so a tool picked
    /// up, taken from a chest or traded lands in the box. No allocation when there is nothing to move. Returns how many moved.
    /// </summary>
    public static int SweepTools(PlayerStats? d, bool notify = true)
    {
        if (d == null) return 0; int n = 0;
        for (int i = d.Inv.Count - 1; i >= 0; i--) if (d.Inv[i].Tool != null) { var it = d.Inv[i]; d.Inv.RemoveAt(i); (d.BoxTools ??= new()).Add(it); n++; }
        if (d.Stash != null) for (int i = d.Stash.Count - 1; i >= 0; i--) if (d.Stash[i].Tool != null) { var it = d.Stash[i]; d.Stash.RemoveAt(i); (d.BoxTools ??= new()).Add(it); n++; }
        if (d.Rod > 0) { d.BoxRod = Math.Max(1, d.BoxRod + d.Rod); d.Rod = 0; n++; }
        if (n > 0 && notify && d == Game.D) Game.Notify();
        return n;
    }
    /// <summary>Takes a tool out of the game's hands (sold, dropped): out of the box (or pack) and off the build hotbar.</summary>
    public static void RemoveTool(Item it)
    {
        var d = Game.D; BoxTools.Remove(it); d.Inv.Remove(it);
        string key = "tool:" + it.Uid; if (d.BuildBar is { } bar) for (int i = 0; i < bar.Count; i++) if (bar[i] == key) bar[i] = "";
    }
    /// <summary>The fishing rod goes (sold): one less; the rod slot clears when none is left.</summary>
    public static void RemoveRod()
    {
        var d = Game.D; if (d.BoxRod > 0) d.BoxRod--; else if (d.Rod > 0) d.Rod--;
        if (!RodOwned && d.BuildBar is { } bar) for (int i = 0; i < bar.Count; i++) if (bar[i] == RodKey) bar[i] = "";
        Fishing.I?.DevReset();
    }
    /// <summary>Puts a tool ("tool:uid" / "rod") on the build hotbar (slot 0-8; -1 = the chosen one, or the slot that has it).</summary>
    public static int AssignTool(string key, int slot = -1)
    {
        if (Player.Instance is not { } p || !ToolExists(key)) return 0;
        int at = p.BarAssign(key, slot);
        if (at > 0) { Ui.Note($"{NameOf(key)} is on build slot {at}", UiTheme.Highlight); Sfx.Play("click"); }
        return at;
    }

    // ---------------------------------------------------------------- hotbar keys
    public static string Unpin(string k) => k.StartsWith("*") ? k[1..] : k;
    public static bool IsPlKey(string k) => k.StartsWith("pl:");
    /// <summary>The pack material a hotbar key builds with ("" = a blueprint or an empty slot).</summary>
    public static string MatOf(string raw)
    {
        string k = Unpin(raw); if (k == "" || BuildLibrary.IsBarKey(k) || IsToolKey(k)) return "";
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
        if (k == RodKey) return "Fishing Rod";
        if (k == BucketKey) return Buckets.Shown is { Length: > 0 } bk ? GatherDb.Mat(bk).Name : "Bucket";
        if (k.StartsWith("tool:")) return ToolItem(k, out _)?.Name ?? "";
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
    static string _bbSearch = "";
    static int _bbTool;   // the tool chosen in the tools row: its uid, -1 the fishing rod, 0 none
    /// <summary>
    /// Builder's Box: the 9 build hotbar slots on top (click one to choose it, right-click to clear it; pad: R1 next slot, R2 the slot
    /// before), a name filter, the life tools (2026-12-06: the box's own tool inventory, always with the hero: tools never go in the pack),
    /// then the pack's building things and the box's. A tool: click (pad: A) chooses it (put it on the build slot, drop it; sell it at a
    /// merchant's Sell tab, repair it at a smith); right-click (pad: Y / Triangle) puts it on the chosen hotbar slot. A block or furniture:
    /// click moves the whole stack across (box only when reachable), right-click puts it on the slot. Opened from the placed box, from build
    /// mode (Builder's Box key) and from the pack toolbar.
    /// </summary>
    public void OpenBuilderBox()
    {
        var d = Game.D; BuilderBox.SweepTools(d, false); bool acc = BuilderBox.Access; var store = BuilderBox.Store; var boxTools = BuilderBox.BoxTools;
        void Re() => OpenBuilderBox();
        var v = Frame("builderbox", "Builder's Box", new Vector2(1060, 680), Re);
        v.AddChild(new BuilderBoxPad { Reopen = Re });   // the pad's R1 / R2 step the chosen hotbar slot
        bool pad = Inputs.UsingPad, ps = Inputs.PadStyle == "playstation";
        string yName = ps ? "Triangle" : "Y", aName = ps ? "Cross" : "A", r1 = ps ? "R1" : "RB", r2 = ps ? "R2" : "RT";
        // the build hotbar
        var bar = new HBoxContainer(); bar.AddThemeConstantOverride("separation", 6); v.AddChild(bar);
        Lbl(pad ? $"Build hotbar   [{r2}] <   > [{r1}]" : "Build hotbar", 15, Gold, bar).VerticalAlignment = VerticalAlignment.Center;
        var keys = Player.Instance?.HotbarKeys; int sel = Player.Instance?.HotbarSel ?? 0;
        for (int i = 0; i < 9; i++)
        {
            int si = i; string raw = keys != null && i < keys.Count ? keys[i] : ""; string mat = BuilderBox.MatOf(raw);
            var cell = new ItemSlot { CustomMinimumSize = new Vector2(52, 52), Selected = i == sel, Label = false, Empty = (i + 1).ToString() };
            if (mat != "") { cell.IconId = "pv:mat:" + mat; cell.Caption = BuilderBox.NameOf(raw); cell.Count = BuilderBox.Have(mat); cell.Tint = GatherDb.Mat(mat).Col; }
            else if (raw == BuilderBox.RodKey) { cell.IconId = "fishing_rod"; cell.Caption = "Fishing Rod"; cell.Count = d.Rod + d.BoxRod; cell.Tint = UiTheme.Highlight; }
            else if (raw == BuilderBox.BucketKey && Buckets.Shown is { Length: > 0 } bk) { cell.IconId = "pv:mat:" + bk; cell.Caption = GatherDb.Mat(bk).Name; cell.Count = Buckets.Count; cell.Tint = GatherDb.Mat(bk).Col; }
            else if (BuilderBox.ToolItem(raw, out _) is { } ti) cell.Item = ti;
            else if (raw != "") cell.Caption = BuilderBox.NameOf(raw);
            cell.TooltipText = $"Slot {i + 1}: " + (raw == "" ? "empty" : BuilderBox.NameOf(raw)) + (pad ? $"\n{aName}: choose this slot   {yName}: clear it" : "\nClick: choose this slot   Right-click: clear it");
            cell.Clicked += right =>
            {
                if (right) { Player.Instance?.BarAssign("", si); Sfx.Play("click", .6f, .8f); }
                else { Player.Instance?.SelectBarSlot(si); Sfx.Play("click"); }
                Re();
            };
            bar.AddChild(cell);
        }
        // the filter and the moves
        var top = new HBoxContainer(); top.AddThemeConstantOverride("separation", 10); v.AddChild(top);
        var search = new LineEdit { Text = _bbSearch, PlaceholderText = "Find: stone, chair, pickaxe...", ClearButtonEnabled = true, MaxLength = 30, CustomMinimumSize = new Vector2(260, 32) }; top.AddChild(search);
        search.TextSubmitted += s => { _bbSearch = s.Trim(); Re(); };
        search.TextChanged += s => { _bbSearch = s.Trim(); _bbTyped = true; Callable.From(() => { if (_panelName == "builderbox") Re(); }).CallDeferred(); };
        string reach = BuilderBox.Carried ? "Bag in your pack: the box goes with you" : BuilderBox.Near ? "At the box" : "Blocks and furniture in the box: out of reach (carry a Builder's Bag or stand near a Builder's Box). Tools always go with you.";
        var rl = Lbl(reach, 13, acc ? Dim : ErrRed, top); rl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; rl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        if (acc)
        {
            top.AddChild(Btn("Store all", () => { foreach (var k in d.Mats.Keys.ToList()) if (BuilderBox.IsBuildMat(k)) BuilderBox.Move(k, true); Sfx.Play("click"); Re(); }, true));
            top.AddChild(Btn("Take all", () => { foreach (var k in store.Keys.ToList()) BuilderBox.Move(k, false); Sfx.Play("click"); Re(); }, true));
        }
        Lbl(pad ? $"[{r1}] / [{r2}] choose the build slot ({sel + 1})   ·   [{yName}] put the focused thing on it   ·   [{aName}] choose a tool / move a stack across   ·   [{(ps ? "Circle" : "B")}] close"
                : $"Right-click anything: put it on build slot {sel + 1}.   Click a tool: choose it (drop it).   Click a block or furniture: move the stack across.", 13, pad ? UiTheme.Highlight : Dim, v);
        const float Cell = 56, Gap = 5; const int Rows = 5;
        bool Match(string name, string id) => _bbSearch == "" || name.Contains(_bbSearch, StringComparison.OrdinalIgnoreCase) || id.Contains(_bbSearch, StringComparison.OrdinalIgnoreCase);

        // ---- the life tools: the box's own tool inventory (2026-12-06)
        var tools = boxTools.Where(x => x.Tool != null).OrderBy(x => Array.IndexOf(ToolDb.Kinds, x.Tool)).ThenByDescending(x => x.Tier).ToList();
        int rods = d.BoxRod + d.Rod;
        Header($"TOOLS  ({tools.Count + (rods > 0 ? 1 : 0)})   pickaxes, axes, shovels, hoes, the fishing rod: kept here, never in the pack, always with you", v);
        var ts = new ScrollContainer { CustomMinimumSize = new Vector2(0, Cell + 6), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true }; v.AddChild(ts);
        var tg = new GridContainer { Columns = 17 }; tg.AddThemeConstantOverride("h_separation", (int)Gap); tg.AddThemeConstantOverride("v_separation", (int)Gap); ts.AddChild(tg);
        Item? chosen = null; bool rodChosen = false; int nt = 0;
        foreach (var it in tools)
        {
            if (!Match(it.Name, it.Tool!)) continue;
            var tool = it; nt++; bool on = _bbTool == tool.Uid && tool.Uid != 0; if (on) chosen = tool;
            var cell = new ItemSlot { Item = tool, Selected = on, CustomMinimumSize = new Vector2(Cell, Cell) };
            int bs = -1; if (keys != null) { string tk = BuilderBox.ToolKey(tool); for (int q = 0; q < keys.Count; q++) if (keys[q] == tk) { bs = q; break; } }
            cell.TooltipText = tool.Name + (Durability.Broken(tool) ? "  (worn out: a smith repairs it)" : "") + (bs >= 0 ? $"\nOn build slot {bs + 1}" : "") + $"\nClick: choose it (drop it; sell at a merchant, repair at a smith)\nRight-click: put it on build slot {sel + 1}";
            cell.Clicked += right =>
            {
                HideTip();
                if (right) { BuilderBox.AssignTool(BuilderBox.ToolKey(tool), sel); Re(); return; }
                _bbTool = _bbTool == tool.Uid ? 0 : tool.Uid; Sfx.Play("click"); Re();
            };
            tg.AddChild(cell);
        }
        if (rods > 0 && Match("Fishing Rod", "rod"))
        {
            nt++; rodChosen = _bbTool == -1;
            var cell = new ItemSlot { IconId = "fishing_rod", Caption = "Fishing Rod", Count = rods, Tint = UiTheme.Highlight, Selected = rodChosen, CustomMinimumSize = new Vector2(Cell, Cell) };
            cell.TooltipText = $"Fishing Rod\nClick: choose it\nRight-click: put it on build slot {sel + 1} (Attack casts while that slot is chosen)";
            cell.Clicked += right =>
            {
                HideTip();
                if (right) { BuilderBox.AssignTool(BuilderBox.RodKey, sel); Re(); return; }
                _bbTool = _bbTool == -1 ? 0 : -1; Sfx.Play("click"); Re();
            };
            tg.AddChild(cell);
        }
        if (Buckets.Shown is { Length: > 0 } bkt && Match("Bucket", "bucket"))
        {   // the buckets (2026-12-06): used only from a build slot (in hand); click or right-click puts them on the chosen slot
            nt++;
            var cell = new ItemSlot { IconId = "pv:mat:" + bkt, Caption = GatherDb.Mat(bkt).Name, Count = Buckets.Count, Tint = GatherDb.Mat(bkt).Col, CustomMinimumSize = new Vector2(Cell, Cell) };
            cell.TooltipText = $"Buckets: {Buckets.Describe}\nClick or right-click: put them on build slot {sel + 1}. With that slot chosen, {Inputs.KeyOf(Inputs.Use)} on a water or lava source fills an empty bucket, on a block pours a full one.";
            cell.Clicked += _ => { HideTip(); BuilderBox.AssignTool(BuilderBox.BucketKey, sel); Re(); };
            tg.AddChild(cell);
        }
        for (; nt < 17; nt++) tg.AddChild(new ItemSlot { CustomMinimumSize = new Vector2(Cell, Cell) });
        // the chosen tool's actions
        var act = new HBoxContainer(); act.AddThemeConstantOverride("separation", 8); act.CustomMinimumSize = new Vector2(0, 32); v.AddChild(act);
        if (chosen != null || rodChosen)
        {
            string nm = chosen?.Name ?? "Fishing Rod";
            string state = chosen != null && Durability.Has(chosen) ? $"   durability {Mathf.RoundToInt(Durability.Frac(chosen) * 100)}%" : "";
            Lbl(nm + state, 14, chosen?.Color ?? UiTheme.Highlight, act).VerticalAlignment = VerticalAlignment.Center;
            var tc = chosen;
            act.AddChild(Btn($"Put on build slot {sel + 1}", () => { BuilderBox.AssignTool(tc != null ? BuilderBox.ToolKey(tc) : BuilderBox.RodKey, sel); Re(); }, true));
            if (tc != null)
                act.AddChild(Btn("Drop", () =>
                {
                    BuilderBox.RemoveTool(tc); Loot.DropFromPack(tc); _bbTool = 0;
                    Note($"Dropped your {tc.Name}", Dim); Sfx.Play("click", .6f, .8f); Game.Notify(); Re();
                }, true));
            var hint = Lbl("Sell: any merchant's Sell tab (Tools).   Repair: a smith's Repair gear.", 12, Dim, act); hint.VerticalAlignment = VerticalAlignment.Center;
        }
        else Lbl(tools.Count + rods == 0 ? "No tools yet: craft them at a Crafting Table, forge them at a smith or buy them from the merchant." : "Click a tool to choose it.", 12, Dim, act).VerticalAlignment = VerticalAlignment.Center;

        // ---- blocks and furniture: the pack's and the box's
        var cols = new HBoxContainer(); cols.AddThemeConstantOverride("separation", 22); v.AddChild(cols);
        GridContainer Grid(string head, int columns)
        {
            var b = new VBoxContainer(); cols.AddChild(b); Header(head, b);
            var s = new ScrollContainer { CustomMinimumSize = new Vector2(columns * Cell + (columns - 1) * Gap + 14, Rows * Cell + (Rows - 1) * Gap + 4), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true }; b.AddChild(s);
            var g = new GridContainer { Columns = columns }; g.AddThemeConstantOverride("h_separation", (int)Gap); g.AddThemeConstantOverride("v_separation", (int)Gap); s.AddChild(g); return g;
        }
        IEnumerable<KeyValuePair<string, int>> Sorted(Dictionary<string, int> src) => src.Where(kv => kv.Value > 0 && BuilderBox.IsBuildMat(kv.Key) && Match(GatherDb.Mat(kv.Key).Name, kv.Key)).OrderBy(kv => kv.Key.StartsWith("blk_") ? 0 : 1).ThenBy(kv => GatherDb.Mat(kv.Key).Name);
        string To(bool inBox) => acc ? $"\nClick: {(inBox ? "take it into the pack" : "store it in the box")}" : "";
        void Fill(GridContainer g, Dictionary<string, int> src, bool inBox)
        {
            int n = 0;
            foreach (var kv in Sorted(src).ToList())
            {
                string mat = kv.Key; var m = GatherDb.Mat(mat); n++;
                var cell = new ItemSlot { IconId = "pv:mat:" + mat, Caption = m.Name, Count = kv.Value, Tint = m.Col, CustomMinimumSize = new Vector2(Cell, Cell) };
                var pd = PlacedItems.ForItem(mat);
                cell.TooltipText = $"{m.Name} x{kv.Value}" + (pd != null ? (pd.Small ? "  (small: 16 fit on one block)" : pd.HasFp ? $"  ({pd.CellsX} x {pd.CellsZ} blocks)" : "") : "") +
                                   To(inBox) + $"\nRight-click: put it on build slot {sel + 1}";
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
        var bg = Grid(acc ? $"BUILDER'S BOX: BLOCKS AND FURNITURE  ({store.Values.Sum()})" : "BUILDER'S BOX: BLOCKS AND FURNITURE  (out of reach)", 9);
        if (acc) Fill(bg, store, true); else for (int i = 0; i < 9 * Rows; i++) bg.AddChild(new ItemSlot { CustomMinimumSize = new Vector2(Cell, Cell) });
        if (_bbTyped) { _bbTyped = false; FocusSearchLater(search); }   // the rebuild after a typed letter keeps the caret in the box
    }
    static bool _bbTyped;
    static void FocusSearchLater(LineEdit e) => Callable.From(() => { if (GodotObject.IsInstanceValid(e)) { e.GrabFocus(); e.CaretColumn = e.Text.Length; } }).CallDeferred();
}

/// <summary>
/// The Builder's Box window's controller keys (2026-12-05): R1 / RB chooses the next build hotbar slot, R2 / RT the one before (L1 / LB
/// too), shown in the hotbar row at the top of the window; Y / Triangle on a focused cell puts it on that slot (ItemSlot's right click).
/// </summary>
public partial class BuilderBoxPad : Control
{
    public Action? Reopen;
    static bool _trig;
    public override void _Ready() { MouseFilter = MouseFilterEnum.Ignore; CustomMinimumSize = Vector2.Zero; }
    public override void _Input(InputEvent e)
    {
        if (!IsVisibleInTree()) return;
        int dir = 0;
        if (e is InputEventJoypadButton { Pressed: true } jb) dir = jb.ButtonIndex == JoyButton.RightShoulder ? 1 : jb.ButtonIndex == JoyButton.LeftShoulder ? -1 : 0;
        else if (e is InputEventJoypadMotion { Axis: JoyAxis.TriggerRight } jm)
        {
            bool was = _trig; _trig = jm.AxisValue > (_trig ? .35f : .6f);
            if (_trig && !was) dir = -1;
        }
        if (dir == 0 || Player.Instance is not { } p) return;
        GetViewport().SetInputAsHandled();
        p.BarStep(dir); Sfx.Play("click");
        var re = Reopen; Callable.From(() => re?.Invoke()).CallDeferred();   // rebuilt after this event (this node goes with the old window)
    }
}
