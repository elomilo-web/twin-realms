using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Custom armour (2026-12-06, the owner: "can also make custom armor"): a piece drawn at the Smithing Bench's Design armour tab. Pick the
/// slot (body, head, hands, feet, cape), a style (the armour kind the hero wears: Plate, Chainmail, Leather, Robe, Helm, Hood, Gauntlets,
/// Boots, Cloak...: data/kc_gear.json "slots"), a look (that style's model variant) and a finish (the tint words of kc_gear.json
/// "prefixTint": Rusty, Mythic, Runed, Shadow, Ember, Frost); then paint the piece's silhouette on a 16 x 16 grid in three parts (plate,
/// trim, padding), each of a forge material. Coverage and materials give its defence, rarity and weight. The worn piece is drawn by the
/// existing gear attach (AvatarKay.DressKayGear), which picks the model from the item's name: the name is built so its style word, look
/// (the name's hash) and finish word come out as chosen (NameFor). The design is kept on the item (Item.Forge, "A1;..."), so it can be
/// reforged later.
/// </summary>
public sealed class ArmorDesign
{
    public const int W = 16, H = 16;
    public const byte Empty = 0, Plate = 1, Trim = 2, Pad = 3;
    public static readonly string[] PartNames = { "", "Plate", "Trim", "Padding" };
    public static readonly Color[] PartCol = { new(0, 0, 0, 0), new("e8f0ff"), new("ffd24a"), new("b07a48") };
    public static readonly string[] Slots = { "armor", "head", "hands", "feet", "cape" };
    public static string SlotName(string s) => s switch { "armor" => "Body", "head" => "Head", "hands" => "Hands", "feet" => "Feet", "cape" => "Cape", _ => s };

    public string Slot = "armor", Style = "Plate", Finish = "", User = ""; public int Look;
    public byte[] Cells = new byte[W * H];
    public string[] PartMat = { "iron", "gold", "leather" };

    public static bool In(int x, int y) => x >= 0 && y >= 0 && x < W && y < H;
    public byte this[int x, int y] { get => In(x, y) ? Cells[y * W + x] : Empty; set { if (In(x, y)) Cells[y * W + x] = value; } }
    public string MatOf(int part) => part >= 1 && part <= 3 ? PartMat[part - 1] : "iron";
    public int Count(byte p) { int n = 0; foreach (var c in Cells) if (c == p) n++; return n; }
    public ArmorDesign Copy() => new() { Slot = Slot, Style = Style, Finish = Finish, User = User, Look = Look, Cells = (byte[])Cells.Clone(), PartMat = (string[])PartMat.Clone() };

    // ---------------------------------------------------------------- styles, looks and finishes (data/kc_gear.json)
    sealed class Rule { public string[] Words = Array.Empty<string>(); public int Variants; }
    static Dictionary<string, List<Rule>>? _rules; static List<string> _tints = new();
    static void Load()
    {
        if (_rules != null) return; _rules = new();
        try
        {
            using var doc = JsonUtil.Load("res://data/kc_gear.json"); var r = doc.RootElement;
            if (r.TryGetProperty("slots", out var sl))
                foreach (var s in sl.EnumerateObject())
                {
                    var list = new List<Rule>();
                    foreach (var e in s.Value.EnumerateArray())
                        list.Add(new Rule
                        {
                            Words = e.TryGetProperty("match", out var m) && m.ValueKind == JsonValueKind.Array ? m.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : Array.Empty<string>(),
                            Variants = e.TryGetProperty("variants", out var v) && v.ValueKind == JsonValueKind.Array ? v.GetArrayLength() : 0,
                        });
                    _rules[s.Name] = list;
                }
            if (r.TryGetProperty("prefixTint", out var pt) && pt.ValueKind == JsonValueKind.Object) _tints = pt.EnumerateObject().Select(p => p.Name).ToList();
        }
        catch (Exception e) { GD.PushWarning("[ArmorDesign] kc_gear.json: " + e.Message); }
    }
    /// <summary>The styles of a slot: each gear rule's first word (the catch-all rule is "Plain"), with its number of looks.</summary>
    public static List<(string style, int looks)> Styles(string slot)
    {
        Load(); var l = new List<(string, int)>();
        if (_rules!.TryGetValue(slot, out var rs)) foreach (var r in rs) { string w = r.Words.FirstOrDefault(x => x != "") ?? ""; if (r.Variants > 0 && !l.Any(x => x.Item1 == (w == "" ? "Plain" : w))) l.Add((w == "" ? "Plain" : w, r.Variants)); }
        if (l.Count == 0) l.Add(("Plain", 1));
        return l;
    }
    public static List<string> Finishes() { Load(); var l = new List<string> { "" }; foreach (var t in _tints) if (t is not ("Umbral")) l.Add(t); return l; }
    static uint Hash(string s) { uint h = 2166136261; foreach (char c in s) { h ^= c; h *= 16777619; } return h; }   // as AvatarKay.NameHash
    /// <summary>The style, look and finish the gear attach would give this name (the same rules as AvatarKay.GearPiece and its tint).</summary>
    public static (string style, int look, string finish) Reads(string slot, string name)
    {
        Load(); string style = "", fin = ""; int look = -1;
        if (_rules!.TryGetValue(slot, out var rs))
            foreach (var r in rs)
            {
                if (!r.Words.Any(w => w == "" || name.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
                string w0 = r.Words.FirstOrDefault(x => x != "") ?? ""; style = w0 == "" ? "Plain" : w0; look = r.Variants > 0 ? (int)(Hash(name) % (uint)r.Variants) : 0; break;
            }
        foreach (var t in _tints) if (name.Contains(t, StringComparison.OrdinalIgnoreCase)) { fin = t; break; }
        return (style, look, fin);
    }
    static readonly string[] Epithets =
    {
        "", " of the Forge", " of Oakhaven", " of the Vale", " of Embers", " of the Watch", " of Dawn", " of Dusk", " of the March", " of Valor",
        " of the Wolf", " of the Oak", " of Iron Will", " of the Pass", " of Stars", " of the Keep", " of the Bear", " of Storms", " of the Hunt",
        " of the Tide", " of the Crown", " of Ash", " of the North", " of the Hearth", " of the Bastion", " of the Lion", " of Thorns", " of the Moor",
        " of the Raven", " of Glory", " of the Anvil", " of the Hills",
    };
    /// <summary>
    /// The item name that makes the gear attach draw this design's style, look and finish: "[quality] [finish] [your name] [style][epithet]",
    /// the epithet picked so the name's hash gives the chosen look. Words in your name that would change the style or finish are dropped.
    /// </summary>
    public string NameFor(string qualityWord)
    {
        string styleWord = Style == "Plain" ? SlotName(Slot) switch { "Body" => "Armor", "Head" => "Cap", "Hands" => "Gloves", "Feet" => "Boots", _ => "Cape" } : Style;
        string user = (User ?? "").Trim(); if (user.Length > 24) user = user[..24];
        string Make(string u, string e) => string.Join(" ", new[] { qualityWord, Finish, u, styleWord + e }.Where(x => x != ""));
        foreach (var u in new[] { user, "" })
            foreach (var e in Epithets)
            {
                string n = Make(u, e); var (st, lk, fi) = Reads(Slot, n);
                if (st == Style && lk == Look && fi == Finish) return n;
            }
        foreach (var e in Epithets) { string n = Make("", e); if (Reads(Slot, n).style == Style) return n; }   // (the look cannot be hit: the style at least)
        return Make(user, "");
    }

    // ---------------------------------------------------------------- shapes
    void Box(byte p, int x0, int x1, int y0, int y1) { for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) this[x, y] = p; }
    /// <summary>The starting silhouette of a slot (row 0 at the bottom).</summary>
    public void Template()
    {
        Array.Clear(Cells);
        switch (Slot)
        {
            case "head": Box(Pad, 4, 11, 4, 5); Box(Plate, 4, 11, 6, 12); Box(Plate, 5, 10, 13, 13); Box(Trim, 4, 11, 8, 8); Box(Empty, 6, 9, 6, 7); break;
            case "hands": Box(Pad, 3, 12, 2, 4); Box(Plate, 3, 12, 5, 10); Box(Plate, 4, 11, 11, 12); Box(Trim, 3, 12, 5, 5); break;
            case "feet": Box(Pad, 4, 11, 12, 13); Box(Plate, 4, 11, 4, 11); Box(Plate, 4, 14, 2, 3); Box(Trim, 4, 11, 11, 11); break;
            case "cape": Box(Trim, 3, 12, 14, 14); Box(Pad, 3, 12, 3, 13); Box(Pad, 2, 13, 1, 6); Box(Trim, 2, 13, 1, 1); break;
            default: Box(Pad, 4, 11, 1, 2); Box(Plate, 3, 12, 3, 11); Box(Plate, 1, 14, 12, 14); Box(Trim, 7, 8, 3, 13); Box(Trim, 3, 12, 3, 3); Box(Empty, 6, 9, 14, 14); break;
        }
    }
    public static ArmorDesign For(string slot)
    {
        var d = new ArmorDesign { Slot = Slots.Contains(slot) ? slot : "armor" };
        var st = Styles(d.Slot); d.Style = d.Slot switch { "armor" => "Plate", "head" => "Helm", "hands" => "Gauntlets", "feet" => "Boots", _ => "Cloak" };
        if (!st.Any(s => s.style == d.Style)) d.Style = st[0].style;
        if (d.Slot == "cape") d.PartMat = new[] { "leather", "gold", "leather" };
        d.Template(); return d;
    }

    // ---------------------------------------------------------------- packing (Item.Forge "A1;...")
    public string Encode()
    {
        var b = new byte[W * H / 2]; for (int i = 0; i < b.Length; i++) b[i] = (byte)((Cells[2 * i] & 15) | ((Cells[2 * i + 1] & 15) << 4));
        return $"A1;{Slot};{Style};{Look};{Finish};{string.Join(",", PartMat)};{Convert.ToBase64String(b)};{Convert.ToBase64String(Encoding.UTF8.GetBytes(User ?? ""))}";
    }
    public static ArmorDesign? Decode(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.StartsWith("A1;")) return null;
        try
        {
            var p = text.Split(';'); if (p.Length < 7) return null;
            var d = new ArmorDesign { Slot = Slots.Contains(p[1]) ? p[1] : "armor", Style = p[2], Look = int.TryParse(p[3], out int lk) ? lk : 0, Finish = p[4] };
            var m = p[5].Split(','); for (int i = 0; i < 3 && i < m.Length; i++) d.PartMat[i] = ForgeDesign.Mats.Exists(x => x.Key == m[i]) ? m[i] : "iron";
            var b = Convert.FromBase64String(p[6]);
            for (int i = 0; i < b.Length && 2 * i + 1 < d.Cells.Length; i++) { d.Cells[2 * i] = (byte)Math.Min(3, b[i] & 15); d.Cells[2 * i + 1] = (byte)Math.Min(3, (b[i] >> 4) & 15); }
            if (p.Length > 7) d.User = Encoding.UTF8.GetString(Convert.FromBase64String(p[7]));
            return d;
        }
        catch { return null; }
    }
    public static bool Has(Item? it) => it != null && Slots.Contains(it.Slot) && (it.Forge?.StartsWith("A1;") ?? false);
    public static ArmorDesign? Of(Item? it) => Has(it) ? Decode(it!.Forge) : null;
    /// <summary>The player's own words in a piece's name (for a reforge): the design's, else the name without quality and hone.</summary>
    public static string UserName(Item it) => Of(it)?.User ?? Regex(SmithGame.StripQuality(it.Name));
    static string Regex(string n) => System.Text.RegularExpressions.Regex.Replace(n, @" \+\d+$", "");

    // ---------------------------------------------------------------- stats and cost
    static int RefCells(string slot) => slot switch { "head" => 60, "hands" => 55, "feet" => 55, "cape" => 110, _ => 130 };
    static readonly float[] RarRef = { 1f, 1.25f, 1.55f, 1.95f, 2.45f };
    public int Painted { get { int n = 0; foreach (var c in Cells) if (c != Empty) n++; return n; } }
    public string? Problem() => Count(Plate) + Count(Pad) < 6 ? "Paint at least 6 cells of plate or padding." : null;
    /// <summary>The main material: the plate's (the padding's for a piece with no plate). It sets the rarity.</summary>
    public string MainMat => Count(Plate) > 0 ? MatOf(Plate) : MatOf(Pad);
    public int Rarity() => ForgeDesign.Mat(MainMat).Rar;
    public string? Element() { foreach (var k in new[] { MatOf(Plate), MatOf(Trim), MatOf(Pad) }) if (ForgeDesign.Mat(k).Elem is { } e) return e; return null; }
    public float Cover() => (Count(Plate) + .6f * Count(Trim) + .45f * Count(Pad)) / RefCells(Slot);
    /// <summary>Defence against an ordinary piece of the same rarity: how much it covers and how strong its materials are.</summary>
    public float DefMul()
    {
        int rar = Rarity(); float mt = ForgeDesign.Mat(MainMat).Tier / RarRef[Math.Clamp(rar, 0, 4)];
        return Mathf.Clamp(.55f + .5f * Cover(), .5f, 1.25f) * Mathf.Clamp(mt, .7f, 1.3f);
    }
    /// <summary>The piece's weight (kg): every cell's material, plates thicker than trims and padding.</summary>
    public float Weight()
    {
        float w = 0; for (byte p = 1; p <= 3; p++) w += Count(p) * ForgeDesign.Dens(MatOf(p)) * (p == Plate ? .022f : p == Trim ? .01f : .012f);
        return w;
    }
    public (int gold, Dictionary<string, int> mats) Cost(int level)
    {
        var mats = new Dictionary<string, int>();
        for (byte p = 1; p <= 3; p++) { int n = Count(p); if (n == 0) continue; var fm = ForgeDesign.Mat(MatOf(p)); mats[fm.MatId] = mats.GetValueOrDefault(fm.MatId) + Math.Max(1, Mathf.CeilToInt(n / (float)fm.PerUnit)); }
        int gold = (int)((30 + level * 7 + Painted / 2) * Math.Max(.5f, 1 + StatPipeline.Key("smithCost") / 100f));
        return (gold, mats);
    }
    /// <summary>A new piece from this design at this level and quality (SmithGame quality tier 0-4).</summary>
    public Item MakeItem(int level, int quality)
    {
        int rar = Rarity(); var it = Items.Roll(level, 0, Slot, rar, Element() ?? "");
        it.Def = Math.Max(1, Mathf.RoundToInt(it.Def * DefMul()));
        SmithGame.Apply(it, quality, rename: false);
        it.Name = NameFor(quality == 1 ? "" : SmithGame.QualityNames[Math.Clamp(quality, 0, 4)]);
        it.Forge = Encode(); return it;
    }
}

/// <summary>The armour designer's editing state.</summary>
public static class ArmorEdit
{
    public static ArmorDesign? Design; public static int Tool = 1; public static bool Mirror = true; public static string Name = ""; public static Item? Reforge;
}

/// <summary>The armour designer's 16 x 16 grid: left-drag paints the chosen part, right-drag erases (mirrored when Mirror is on).</summary>
public partial class ArmorCanvas : Control
{
    public const float Px = 24f;
    public event Action? Changed;
    Vector2I _hover = new(-1, -1); int _drag;
    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(ArmorDesign.W * Px + 4, ArmorDesign.H * Px + 4); MouseFilter = MouseFilterEnum.Stop; FocusMode = FocusModeEnum.None;
        MouseExited += () => { _hover = new(-1, -1); _drag = 0; QueueRedraw(); };
    }
    static Vector2I CellAt(Vector2 p) => new(Mathf.FloorToInt(p.X / Px), ArmorDesign.H - 1 - Mathf.FloorToInt(p.Y / Px));
    public override void _GuiInput(InputEvent e)
    {
        var d = ArmorEdit.Design; if (d == null) return;
        if (e is InputEventMouseButton mb)
        {
            if (!mb.Pressed) { _drag = 0; AcceptEvent(); return; }
            if (mb.ButtonIndex is not (MouseButton.Left or MouseButton.Right)) return;
            var c = CellAt(mb.Position); if (!ArmorDesign.In(c.X, c.Y)) return;
            bool erase = mb.ButtonIndex == MouseButton.Right || ArmorEdit.Tool == 0; _drag = erase ? 2 : 1; Paint(d, c, erase); AcceptEvent();
        }
        else if (e is InputEventMouseMotion mm)
        {
            var c = CellAt(mm.Position); if (c != _hover) { _hover = c; QueueRedraw(); }
            if (_drag > 0 && ArmorDesign.In(c.X, c.Y)) { if ((mm.ButtonMask & (MouseButtonMask.Left | MouseButtonMask.Right)) != 0) Paint(d, c, _drag == 2); else _drag = 0; }
            AcceptEvent();
        }
    }
    void Paint(ArmorDesign d, Vector2I c, bool erase)
    {
        byte v = erase ? ArmorDesign.Empty : (byte)Mathf.Clamp(ArmorEdit.Tool, 1, 3); bool ch = false;
        void Set(int x, int y) { if (d[x, y] != v) { d[x, y] = v; ch = true; } }
        Set(c.X, c.Y); if (ArmorEdit.Mirror) Set(ArmorDesign.W - 1 - c.X, c.Y);
        if (ch) { QueueRedraw(); Changed?.Invoke(); }
    }
    public override void _Draw()
    {
        var d = ArmorEdit.Design; if (d == null) return; const int W = ArmorDesign.W, H = ArmorDesign.H;
        DrawRect(new Rect2(-2, -2, W * Px + 4, H * Px + 4), new Color(.03f, .04f, .06f, .95f));
        Rect2 R(int x, int y) => new(x * Px, (H - 1 - y) * Px, Px, Px);
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
        {
            byte p = d[x, y]; var r = R(x, y);
            if (p == ArmorDesign.Empty) { DrawRect(r, (x + y) % 2 == 0 ? new Color(.1f, .11f, .14f) : new Color(.13f, .14f, .17f)); continue; }
            DrawRect(r, ForgeDesign.Mat(d.MatOf(p)).Col.Darkened(.1f)); DrawRect(r.Grow(-1.5f), ArmorDesign.PartCol[p] with { A = .85f }, false, 1.5f);
        }
        DrawLine(new Vector2(W / 2 * Px, 0), new Vector2(W / 2 * Px, H * Px), new Color(1, 1, 1, .18f), 1f);
        if (ArmorDesign.In(_hover.X, _hover.Y)) { DrawRect(R(_hover.X, _hover.Y), Colors.White, false, 1.5f); if (ArmorEdit.Mirror) DrawRect(R(W - 1 - _hover.X, _hover.Y), new Color(1, 1, 1, .45f), false, 1f); }
    }
}

public partial class Ui
{
    /// <summary>The Smithing Bench's Design armour tab (and the armour Reforge).</summary>
    public void OpenArmorDesigner()
    {
        var d = Game.D; var ad = ArmorEdit.Design ??= ArmorDesign.For("armor");
        if (ArmorEdit.Reforge != null && !OwnsPiece(ArmorEdit.Reforge)) ArmorEdit.Reforge = null;
        var rf = ArmorEdit.Reforge;
        var v = Frame("armordesign", "Smithing Bench", BenchSize, OpenArmorDesigner); HideTip(); SmithTabs(v, "armor");
        if (rf != null)
        {
            var rb = new HBoxContainer(); rb.AddThemeConstantOverride("separation", 10); v.AddChild(rb);
            Lbl($"Reforging {rf.Name}: its runes, gems, bonus stats, hone and level stay.", 14, rf.Color.Lightened(.2f), rb).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            rb.AddChild(Btn("Stop reforging (new piece)", () => { ArmorEdit.Reforge = null; OpenArmorDesigner(); }, true));
        }
        // ---- slot (a reforge keeps its slot)
        var top = new HBoxContainer(); top.AddThemeConstantOverride("separation", 6); v.AddChild(top);
        Lbl("Slot", 14, Dim, top);
        foreach (var s in ArmorDesign.Slots)
        {
            string sl = s; var b = Btn(ArmorDesign.SlotName(s), () => { if (rf != null) return; var keep = ArmorEdit.Design; ArmorEdit.Design = ArmorDesign.For(sl); ArmorEdit.Design.User = keep?.User ?? ""; OpenArmorDesigner(); }, true);
            Mark(b, ad.Slot == s); b.Disabled = rf != null && ad.Slot != s; top.AddChild(b);
        }
        top.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        top.AddChild(Btn("Reset the shape", () => { ad.Template(); OpenArmorDesigner(); }, true));
        var cols = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill }; cols.AddThemeConstantOverride("separation", 16); v.AddChild(cols);

        // ---- left: paint, style, look, finish
        var left = new VBoxContainer { CustomMinimumSize = new Vector2(300, 0) }; left.AddThemeConstantOverride("separation", 5); cols.AddChild(left);
        Header("Paint", left);
        var tg = new GridContainer { Columns = 3 }; tg.AddThemeConstantOverride("h_separation", 4); tg.AddThemeConstantOverride("v_separation", 4); left.AddChild(tg);
        for (int p = 0; p <= 3; p++)
        {
            int t = p; var b = Btn(p == 0 ? "Erase" : ArmorDesign.PartNames[p], () => { ArmorEdit.Tool = t; OpenArmorDesigner(); }, true);
            b.AddThemeColorOverride("font_color", p == 0 ? Dim : ArmorDesign.PartCol[p]); Mark(b, ArmorEdit.Tool == t); b.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; tg.AddChild(b);
        }
        var mb = Btn((ArmorEdit.Mirror ? "[x]" : "[  ]") + " Mirror", () => { ArmorEdit.Mirror = !ArmorEdit.Mirror; OpenArmorDesigner(); }, true); Mark(mb, ArmorEdit.Mirror); tg.AddChild(mb);
        tg.AddChild(Btn("Clear all", () => { Array.Clear(ad.Cells); OpenArmorDesigner(); }, true));
        Header("Style (what you wear)", left);
        var styles = ArmorDesign.Styles(ad.Slot); if (!styles.Any(s => s.style == ad.Style)) ad.Style = styles[0].style;
        var so = new OptionButton { FocusMode = Control.FocusModeEnum.None };
        for (int i = 0; i < styles.Count; i++) { so.AddItem($"{styles[i].style}  ({styles[i].looks} looks)"); so.SetItemMetadata(i, styles[i].style); if (styles[i].style == ad.Style) so.Select(i); }
        so.ItemSelected += i => { ad.Style = so.GetItemMetadata((int)i).AsString(); ad.Look = 0; Sfx.Play("click"); OpenArmorDesigner(); };
        left.AddChild(so);
        int looks = styles.First(s => s.style == ad.Style).looks; ad.Look = Math.Clamp(ad.Look, 0, Math.Max(0, looks - 1));
        Lbl("Look", 13, Dim, left);
        var lg = new GridContainer { Columns = 6 }; lg.AddThemeConstantOverride("h_separation", 3); lg.AddThemeConstantOverride("v_separation", 3); left.AddChild(lg);
        for (int i = 0; i < looks; i++) { int k = i; var b = Btn((i + 1).ToString(), () => { ad.Look = k; Sfx.Play("click"); OpenArmorDesigner(); }, true); Mark(b, ad.Look == i); lg.AddChild(b); }
        Lbl("Finish (tint on the model)", 13, Dim, left);
        var fg = new GridContainer { Columns = 4 }; fg.AddThemeConstantOverride("h_separation", 3); fg.AddThemeConstantOverride("v_separation", 3); left.AddChild(fg);
        foreach (var f in ArmorDesign.Finishes()) { string ff = f; var b = Btn(f == "" ? "None" : f, () => { ad.Finish = ff; Sfx.Play("click"); OpenArmorDesigner(); }, true); Mark(b, ad.Finish == f); fg.AddChild(b); }
        CraftHint(left, "The style, look and finish choose the model the hero wears (the item's name carries them). The grid's coverage and materials set the defence and weight.", 12);

        // ---- middle: the grid
        var mid = new VBoxContainer(); mid.AddThemeConstantOverride("separation", 4); cols.AddChild(mid);
        Header($"{ArmorDesign.SlotName(ad.Slot)} silhouette   {ArmorDesign.W} x {ArmorDesign.H}", mid);
        var canvas = new ArmorCanvas(); mid.AddChild(canvas);
        Lbl("Left-click / drag paints, right-click erases.", 12, Dim, mid);

        // ---- right: materials, stats, cost, name, forge
        var right = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; right.AddThemeConstantOverride("separation", 6); cols.AddChild(right);
        Header("Materials", right); Action? refresh = null;
        for (int p = 1; p <= 3; p++)
        {
            int part = p; var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 6); right.AddChild(row);
            var nl = Lbl(ArmorDesign.PartNames[p], 13, ArmorDesign.PartCol[p], row); nl.CustomMinimumSize = new Vector2(80, 0);
            var pk = MatPicker(ad.PartMat[p - 1], k => { ad.PartMat[part - 1] = k; canvas.QueueRedraw(); refresh?.Invoke(); }); pk.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; row.AddChild(pk);
        }
        var stats = new VBoxContainer(); stats.AddThemeConstantOverride("separation", 1); right.AddChild(stats);
        Header("Cost", right);
        var costRow = new HBoxContainer(); costRow.AddThemeConstantOverride("separation", 10); right.AddChild(costRow);
        var nr = new HBoxContainer(); nr.AddThemeConstantOverride("separation", 6); right.AddChild(nr); Lbl("Name", 13, Dim, nr);
        var name = new LineEdit { Text = ArmorEdit.Name, MaxLength = 24, PlaceholderText = "(your words in its name)", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; nr.AddChild(name);
        name.TextChanged += t => { ArmorEdit.Name = t; ad.User = t; refresh?.Invoke(); };
        ad.User = ArmorEdit.Name;
        DesignLibrary(right, "A1;", ArmorEdit.Name, ad.Encode, code => { if (ArmorDesign.Decode(code) is { } ld) { if (rf != null) ld.Slot = ad.Slot; ArmorEdit.Design = ld; ArmorEdit.Name = ld.User; OpenArmorDesigner(); } });
        var problem = Row(right, "", new Color(1f, .6f, .5f), 13);
        var forge = Btn(rf != null ? "Reforge it" : "Forge it", () => ForgeArmor(ad)); forge.CustomMinimumSize = new Vector2(150, 38); right.AddChild(forge);
        void Refresh()
        {
            foreach (var c in stats.GetChildren()) c.QueueFree(); foreach (var c in costRow.GetChildren()) c.QueueFree();
            var it = ad.MakeItem(rf?.Lvl ?? d.Level, 1);
            Lbl(it.Name, 15, it.Color.Lightened(.15f), stats);
            Lbl($"{Items.RarityName(it.Rar)} {ArmorDesign.SlotName(ad.Slot).ToLowerInvariant()}   Lv {it.Lvl}   Defense {it.Def}   ({ad.DefMul() * 100:0}% of a usual one)", 13, Colors.White, stats);
            Lbl($"Coverage {ad.Cover() * 100:0}%   weight {ad.Weight():0.0} kg" + (GearFx.Get(it.Elem) is { } el ? $"   {el.Word}" : ""), 12, Dim, stats);
            var (rs, rl, rfn) = ArmorDesign.Reads(ad.Slot, it.Name);
            Lbl($"Worn as: {rs}, look {rl + 1}" + (rfn != "" ? $", {rfn} finish" : ""), 12, rs == ad.Style && rl == ad.Look ? Good : new Color(1f, .8f, .45f), stats);
            var (gold, cost) = rf != null ? ReforgeCost(ad.Cost(d.Level)) : ad.Cost(d.Level);
            Lbl($"{gold} G", 15, d.Gold >= gold ? UiTheme.Highlight : Bad, costRow);
            foreach (var (id, need) in cost)
            {
                int got = d.Mats.GetValueOrDefault(id); var cell = new VBoxContainer { TooltipText = GatherDb.Mat(id).Name }; cell.AddThemeConstantOverride("separation", 0); costRow.AddChild(cell);
                var w = new CenterContainer(); w.AddChild(IngSlot(id, 36)); cell.AddChild(w); var cl = Lbl($"{got}/{need}", 12, got >= need ? Good : Bad, cell); cl.HorizontalAlignment = HorizontalAlignment.Center;
            }
            string? why = ad.Problem(); if (why == null && d.Gold < gold) why = "Not enough gold."; if (why == null && !CanPay(cost)) why = "Not enough materials (smelt bars at the forge).";
            problem.Text = why ?? ""; forge.Disabled = why != null; forge.AddThemeColorOverride("font_color", why == null ? UiTheme.Highlight : Dim);
        }
        refresh = Refresh; canvas.Changed += Refresh; Refresh();
    }

    void ForgeArmor(ArmorDesign ad)
    {
        var d = Game.D; if (ad.Problem() is { } why) { Note(why, new Color(1, .5f, .5f)); Sfx.UiError(); return; }
        var rf = ArmorEdit.Reforge != null && OwnsPiece(ArmorEdit.Reforge) ? ArmorEdit.Reforge : null;
        var (gold, cost) = rf != null ? ReforgeCost(ad.Cost(d.Level)) : ad.Cost(d.Level);
        if (d.Gold < gold || !CanPay(cost)) { Note("Not enough gold or materials", new Color(1, .5f, .5f)); Sfx.UiError(); return; }
        if (rf == null && d.Inv.Count >= 28) { Note("Pack is full", new Color(1, .5f, .5f)); Sfx.UiError(); return; }
        var design = ad.Copy();
        SmithGame.Run(rf != null ? "reforge " + rf.Name : "forge " + ArmorDesign.SlotName(design.Slot).ToLowerInvariant() + " armour", (score, ok, q) =>
        {
            if (d.Gold < gold || !CanPay(cost)) { Note("Not enough gold or materials any more", new Color(1, .5f, .5f)); OpenArmorDesigner(); return; }
            if (!ok) { LoseHalf(cost); Sfx.Play("hit", .6f, .6f); Note("The plates warped in the quench: half the materials are lost (the gold is kept)", new Color(1f, .55f, .45f)); Game.Notify(); Game.Save(); OpenArmorDesigner(); return; }
            d.Gold -= gold; Pay(cost);
            Item it;
            if (rf != null)
            {
                var fresh = design.MakeItem(rf.Lvl, q); float hone = Mathf.Pow(1 + Affixes.HonePer, rf.Up);
                rf.Def = Math.Max(1, Mathf.RoundToInt(fresh.Def * hone)); rf.Rar = Math.Max(rf.Rar, fresh.Rar); rf.Elem = fresh.Elem ?? rf.Elem; rf.Forge = fresh.Forge;
                rf.Name = fresh.Name + (rf.Up > 0 ? $" +{rf.Up}" : ""); it = rf; ArmorEdit.Reforge = null;
            }
            else { it = design.MakeItem(d.Level, q); d.Inv.Add(it); }
            LifeSkills.Award("smithing", (rf != null ? 8 : 14) + design.Painted / 10 + q * 4);
            Sfx.Play("hit"); Sfx.Play("level"); Sfx.UiConfirm();
            Note(rf != null ? $"Reforged {it.Name}" : $"Forged {it.Name}: it is in your pack", it.Color.Lightened(.2f));
            Game.Notify(); Game.Save(); OpenArmorDesigner();
        });
    }
}
