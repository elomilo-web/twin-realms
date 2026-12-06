using System;
using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>One inventory cell: rarity frame, the item's rendered picture (ItemPreview.cs; the vector icon until it is ready), level or
/// count, its name caption along the bottom (data/ui_theme.json itemLabels), hover glow. Raises Hover(on) and Clicked(rightButton).</summary>
public partial class ItemSlot : Control
{
    public Item? Item; public string Empty = ""; public bool Wide; public string IconId = ""; public int Count; public Color Tint = Colors.White;
    public event Action<bool>? Hover; public event Action<bool>? Clicked;
    // gems (F-10, Gems.cs): Gem = a loose gem key drawn in the cell (Count = stack size); Socket = an empty gem socket ring;
    // Selected = picked for the click flow (gamepad: pick a gem, then a socket). Drag: DragGem makes the cell a drag source;
    // DropGem makes it a drop target for a dragged gem key.
    public string Gem = ""; public bool Socket, Selected; public string DragGem = ""; public Action<string>? DropGem;
    bool _over;
    /// <summary>A material cell's tooltip says what the material is used for (MatUses.cs: "Used in: Cooking, Alchemy, Crafting").</summary>
    public override string _GetTooltip(Vector2 atPosition) => MatUses.Tip(TooltipText, Gem == "" ? IconId : "", Item != null);
    /// <summary>A material cell's tooltip: its picture (larger, data/item_preview.json tooltipMatSize) over the text.</summary>
    public override GodotObject _MakeCustomTooltip(string forText)
    {
        string key = Item == null && Gem == "" && IconId != "" ? PreviewKey : "";
        if (key == "" || forText == "") return null!;
        var v = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore }; v.AddThemeConstantOverride("separation", 4);
        var cc = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore }; cc.AddChild(PreviewIcon.Make(key, ItemPreview.TipMatSize, IconId, Tint)); v.AddChild(cc);
        var l = new Label { Text = forText, MouseFilter = MouseFilterEnum.Ignore }; l.AddThemeFontSizeOverride("font_size", 14); l.AddThemeColorOverride("font_color", UiTheme.Text); v.AddChild(l);
        return v;
    }
    public override Variant _GetDragData(Vector2 atPosition)
    {
        if (DragGem == "") return default;
        var pv = new ItemSlot { Gem = DragGem, Size = new Vector2(48, 48), CustomMinimumSize = new Vector2(48, 48), Modulate = new Color(1, 1, 1, .85f) };
        SetDragPreview(pv); return "gem|" + DragGem;
    }
    public override bool _CanDropData(Vector2 atPosition, Variant data) => DropGem != null && data.VariantType == Variant.Type.String && data.AsString().StartsWith("gem|");
    public override void _DropData(Vector2 atPosition, Variant data) { if (DropGem != null && data.VariantType == Variant.Type.String) DropGem(data.AsString()[4..]); }
    static Font F => ThemeDB.FallbackFont;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        MouseEntered += () => { _over = true; QueueRedraw(); Hover?.Invoke(true); };
        MouseExited += () => { _over = false; QueueRedraw(); Hover?.Invoke(false); };
        // controller: the cell takes focus (UiPad makes it focusable while playing on a pad); focus shows the tooltip like hovering
        FocusEntered += () => { QueueRedraw(); if (!_over) Hover?.Invoke(true); };
        FocusExited += () => { QueueRedraw(); if (!_over) Hover?.Invoke(false); };
    }
    /// <summary>Used by the observer to show the tooltip without a mouse.</summary>
    public void SimulateHover() { _over = true; QueueRedraw(); Hover?.Invoke(true); }
    public override void _GuiInput(InputEvent e)
    {
        if (e is InputEventMouseButton b && b.Pressed && (b.ButtonIndex == MouseButton.Left || b.ButtonIndex == MouseButton.Right)) { Clicked?.Invoke(b.ButtonIndex == MouseButton.Right); AcceptEvent(); }
        else if (HasFocus() && e is InputEventJoypadButton { Pressed: true } jb && jb.ButtonIndex == JoyButton.Y) { Clicked?.Invoke(true); AcceptEvent(); }   // Y / Triangle = right click (drop)
        else if (HasFocus() && e.IsActionPressed("ui_accept") && !e.IsEcho()) { Clicked?.Invoke(false); AcceptEvent(); }
    }

    // item pictures and name captions (ItemPreview.cs): Label forces the caption on or off (null = when the cell is tall enough,
    // data/ui_theme.json itemLabels); Caption replaces the name shown (e.g. "???" for an unknown dish)
    public bool? Label; public string? Caption;
    /// <summary>The picture key of what the cell shows ("" = none).</summary>
    public string PreviewKey => Item != null ? ItemPreview.ForItem(Item) : Gem != "" ? "gem:" + Gem : IconId != "" ? ItemPreview.KeyForIcon(IconId) : "";
    string NameText => Caption ?? (Item != null ? Item.Name : Gem != "" ? GemDb.Name(Gem) : IconId != "" ? IconId : Empty != "" && !Wide ? char.ToUpper(Empty[0]) + Empty[1..] : "");
    void Num(Vector2 at, string t, HorizontalAlignment al, float w, int size, Color c) { DrawStringOutline(F, at, t, al, w, size, 3, Colors.Black); DrawString(F, at, t, al, w, size, c); }
    /// <summary>The item's picture in box (a glow of its element / rarity behind gear); the vector icon until the picture is ready.</summary>
    void Pic(Rect2 box, string fallback, float vec, Color? glow = null)
    {
        var c = box.GetCenter(); float s = Mathf.Min(box.Size.X, box.Size.Y);
        if (glow is Color g) for (int i = 4; i >= 1; i--) DrawCircle(c, s * (.16f + i * .08f), g with { A = ItemPreview.GlowK * .3f });
        var t = ItemPreview.Tex(PreviewKey, this);
        if (t != null) DrawTextureRect(t, new Rect2(c - new Vector2(s, s) / 2f, new Vector2(s, s)), false);
        else if (Gem != "") GemDb.Draw(this, Gem, c, s * vec);
        else Icons.Draw(this, fallback, c, s * vec);
    }

    public override void _Draw()
    {
        var r = new Rect2(Vector2.Zero, Size);
        string nm = NameText; bool cap = !Wide && nm != "" && !Socket && (Label ?? ItemPreview.LabelFits(r.Size.Y)) && ItemPreview.LabelsOn;
        int capSize = ItemPreview.LabelSize(r.Size.Y); float capH = cap ? capSize + 5 : 0;
        var body = new Rect2(0, 0, r.Size.X, r.Size.Y - capH);   // the part above the caption
        Color capCol = UiTheme.Dim;
        if (Item != null)
        {
            var rc = Item.Color; var fc = Items.RarityColor(Item.Rar); Inset(r, fc, Item.Rar, true); capCol = rc.Lightened(.3f);
            if (Item.Rar >= 3) DrawRect(r.Grow(-2), rc with { A = .07f + .04f * Mathf.Sin(Time.GetTicksMsec() / 300f) }); // epic and legendary shimmer
            bool glowy = Item.Rar >= 2 || !string.IsNullOrEmpty(Item.Elem) || !string.IsNullOrEmpty(Item.Glow);
            if (Item.Ins != null) { glowy = true; DrawRect(r.Grow(-1.5f), GearFx.ColorOf(Item) with { A = .75f }, false, 2f); }   // inscribed: a frame and a glow in its rune's colour (Inscriptions.cs)
            var box = Wide ? new Rect2(3, 3, r.Size.Y - 6, r.Size.Y - 6) : body.Grow(-3);
            Pic(box, Icons.ForItem(Item.Slot, Item.Wt ?? ""), .75f, glowy ? GearFx.ColorOf(Item) : null);
            if (Wide)
            {
                float tx = r.Size.Y + 6, tw = r.Size.X - tx - 4;
                float lh = r.Size.Y / 3.2f;
                DrawString(F, new Vector2(tx, lh * 1.25f), Fit(Item.Name, tw, 13), HorizontalAlignment.Left, tw, 13, rc.Lightened(.2f));
                DrawString(F, new Vector2(tx, lh * 2.55f), Stat(Item), HorizontalAlignment.Left, tw, 12, UiTheme.Text);
                DrawString(F, new Vector2(tx, lh * 2.55f), $"Lv {Item.Lvl}", HorizontalAlignment.Right, tw, 11, UiTheme.Dim);
            }
            else
            {
                Num(new Vector2(4, body.End.Y - 4), $"{Item.Lvl}", HorizontalAlignment.Left, -1, 11, UiTheme.Dim.Lightened(.3f));
                if (Item.Up > 0) Num(new Vector2(0, 14), $"+{Item.Up}", HorizontalAlignment.Right, r.Size.X - 4, 11, UiTheme.Highlight);
            }
            Durability.DrawBar(this, Item, body);   // A-13: the durability bar (hidden at full; a red slash when worn out), above the caption
            if (Proficiency.Why(Game.D, Item) != null) { DrawRect(r.Grow(-1), new Color(1f, .2f, .15f, .14f)); DrawRect(r.Grow(-1), new Color(1f, .3f, .25f, .8f), false, 1.5f); Num(new Vector2(4, 14), "✕", HorizontalAlignment.Left, -1, 12, new Color(1f, .4f, .35f)); }   // the class cannot use it (Proficiency.cs)
            // gem sockets: a dot per socket down the right edge, filled in the gem's colour
            float sy = Wide ? 8 : 20, sstep = Item.Sockets > 0 ? Mathf.Min(8, (body.Size.Y - sy - 4) / Item.Sockets) : 8;
            for (int i = 0; i < Item.Sockets; i++)
            {
                var p = new Vector2(r.Size.X - 6, sy + i * sstep); var g = GemDb.At(Item, i);
                DrawCircle(p, 3.2f, new Color(0, 0, 0, .85f));
                if (g != "") DrawCircle(p, 2.4f, GemDb.Col(g)); else DrawArc(p, 2.4f, 0, Mathf.Tau, 10, new Color(.75f, .65f, .45f, .8f), 1f, true);
            }
        }
        else if (Gem != "")
        {
            var gc = GemDb.Col(Gem); Inset(r, gc, GemDb.Tier(Gem), true); capCol = gc.Lightened(.35f);
            Pic(body.Grow(-3), "gem:" + Gem, .85f);
            if (Count > 1) Num(new Vector2(0, body.End.Y - 3), $"{Count}", HorizontalAlignment.Right, r.Size.X - 4, 12, Colors.White);
            string tn = GemDb.TierNames[GemDb.Tier(Gem)]; if (r.Size.Y >= 50) Num(new Vector2(3, 12), tn[..Math.Min(4, tn.Length)], HorizontalAlignment.Left, -1, 10, UiTheme.Dim.Lightened(.3f));
        }
        else if (Socket)
        {
            Inset(r, new Color(.55f, .46f, .3f), 0, false);
            var c = r.GetCenter(); float rr = Mathf.Min(r.Size.X, r.Size.Y) * .28f;
            DrawCircle(c, rr, new Color(0, 0, 0, .75f)); DrawArc(c, rr, 0, Mathf.Tau, 24, new Color(.75f, .62f, .38f, .8f), 2f, true);
            DrawArc(c, rr * .6f, 0, Mathf.Tau, 18, new Color(.75f, .62f, .38f, .3f), 1f, true);
        }
        else if (IconId != "")
        {
            Inset(r, Tint, 0, true); capCol = Tint.Lerp(Colors.White, .55f);
            Pic(body.Grow(-3), IconId, .75f);
            Num(new Vector2(0, body.End.Y - 3), $"{Count}", HorizontalAlignment.Right, r.Size.X - 4, 12, Colors.White);
        }
        else
        {
            Inset(r, new Color(.55f, .46f, .3f), 0, false);
            if (Empty != "")
            {
                Icons.Draw(this, Icons.ForItem(Empty, "sword"), Wide ? new Vector2(r.Size.Y * .5f + 4, r.Size.Y * .5f) : body.GetCenter(), Mathf.Min(body.Size.X, body.Size.Y) * .6f, .18f);
                if (Wide) DrawString(F, new Vector2(r.Size.Y + 6, r.Size.Y * .5f + 5), char.ToUpper(Empty[0]) + Empty[1..], HorizontalAlignment.Left, -1, 13, UiTheme.Dim);
            }
        }
        if (cap) ItemPreview.DrawCaption(this, r, nm, Item == null && Gem == "" && IconId == "" ? UiTheme.Dim with { A = .7f } : capCol, capSize);
        if (HasFocus())
        {
            var gold = UiTheme.Highlight; DrawRect(r.Grow(1), gold, false, 3f); DrawRect(r.Grow(-2), gold with { A = .5f }, false, 1f); DrawRect(r, gold with { A = .1f });
        }
        if (Selected) { DrawRect(r.Grow(1), new Color("e07ad0"), false, 3f); DrawRect(r, new Color(.88f, .48f, .82f, .12f)); }
        if (_over) { DrawRect(r, UiTheme.Accent, false, 2f); DrawRect(r.Grow(-2), new Color(1f, .9f, .6f, .35f), false, 1f); DrawRect(r, UiTheme.Accent with { A = .08f }); }
    }

    /// <summary>Framed inset: dark well with vignette, 1px frame (rarity colour for items, tarnished gold when empty), corner accents, inner glow for rare+.</summary>
    void Inset(Rect2 r, Color rc, int tier, bool filled)
    {
        float k = filled ? 1f : .55f;
        DrawRect(r, new Color(.035f, .03f, .03f, filled ? .92f : .8f));
        for (int i = 0; i < 4; i++) DrawRect(r.Grow(-i * 2f), new Color(0, 0, 0, .22f - i * .05f), false, 2f); // inner vignette
        UiTheme.DrawWell(this, r);   // depth: an inset well (shadow along the top and left, a light bottom edge)
        if (filled && tier >= 2) for (int i = 0; i < 3; i++) DrawRect(r.Grow(-1 - i * 2), rc with { A = (.07f + .04f * tier) * (1f - i * .3f) }, false, 2f); // soft glow
        var fr = filled ? new Color(rc.R * .5f + .3f * rc.R, rc.G * .8f, rc.B * .8f).Lerp(rc, .6f) with { A = .75f } : rc with { A = .35f };
        if (filled && tier == 0) fr = new Color(.5f, .48f, .45f, .7f);
        DrawRect(r.Grow(-.5f), fr, false, 1f);
        var ca = (filled ? rc.Lightened(.2f) : rc) with { A = .85f * k }; float l = Mathf.Min(6, r.Size.Y * .2f);
        foreach (var (p, dx, dy) in new[] { (r.Position, 1, 1), (new Vector2(r.End.X, r.Position.Y), -1, 1), (new Vector2(r.Position.X, r.End.Y), 1, -1), (r.End, -1, -1) })
        {
            var q = p + new Vector2(dx * .5f, dy * .5f);
            DrawLine(q, q + new Vector2(dx * l, 0), ca, 1f); DrawLine(q, q + new Vector2(0, dy * l), ca, 1f);
        }
    }
    public override void _Process(double delta) { if (Item != null && Item.Rar >= 3) QueueRedraw(); }

    static string Fit(string s, float w, int size) { while (s.Length > 4 && F.GetStringSize(s, HorizontalAlignment.Left, -1, size).X > w) s = s[..^2] + "…"; return s.Replace("……", "…"); }
    public static string Stat(Item it) => it.Slot == "weapon" ? (it.Sp > 0 && it.Dmg <= 0 ? $"+{it.Sp * 100:0}% spell" : $"{it.Dmg} damage") : it.Def > 0 ? $"{it.Def} defense" : $"+{it.Hp} health";
}

/// <summary>Item tooltip in the system-window style: name in rarity colour, type, stats with green/red arrows against the worn item.</summary>
public partial class ItemTip : PanelContainer
{
    VBoxContainer _v = null!;
    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore; ZIndex = 50; TopLevel = true;
        AddThemeStyleboxOverride("panel", UiTheme.Box(UiTheme.Panel with { A = .96f }, UiTheme.Accent, 1, 12, 10, 10));
        _v = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore }; _v.AddThemeConstantOverride("separation", 2); AddChild(_v);
    }
    void Rule() { _v.AddChild(new ColorRect { Color = UiTheme.Accent with { A = .45f }, CustomMinimumSize = new Vector2(0, 1), MouseFilter = MouseFilterEnum.Ignore }); }
    Label L(string t, int size, Color c) { var l = new Label { Text = t, MouseFilter = MouseFilterEnum.Ignore }; l.AddThemeFontSizeOverride("font_size", size); l.AddThemeColorOverride("font_color", c); _v.AddChild(l); return l; }
    /// <summary>The big picture at the top of the card (ItemPreview.cs, data/item_preview.json tooltipSize); nothing when pictures are off.</summary>
    void Pic(string key, string fallback, Color? glow)
    {
        if (!ItemPreview.Enabled || key == "") return;
        var cc = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore }; cc.AddChild(PreviewIcon.Make(key, ItemPreview.TipSize, fallback, glow)); _v.AddChild(cc);
    }

    /// <summary>A loose gem: name, tier, what it raises, how many you have, what fusing and breaking it give.</summary>
    public void ShowGem(string key, int have, Rect2 anchor, Vector2 screen)
    {
        foreach (var c in _v.GetChildren()) { _v.RemoveChild(c); c.QueueFree(); }
        var col = GemDb.Col(key); int t = GemDb.Tier(key);
        Pic("gem:" + key, "gem:" + key, col);
        L(GemDb.Name(key), 17, col.Lightened(.25f));
        L($"{GemDb.TierNames[t]} gem   tier {t + 1} of {GemDb.MaxTier + 1}" + (have > 0 ? $"   x{have}" : ""), 13, col.Lerp(UiTheme.Dim, .45f));
        Rule();
        foreach (var kv in GemDb.Stats(key)) L(TreeDb.StatText(kv.Key, kv.Value), 14, new Color(.85f, .95f, 1f));
        Rule();
        if (t < GemDb.MaxTier) L($"Fuse 3 + {GemDb.FuseDust(key)} Gem Dust: {GemDb.Name(GemDb.Next(key))} ({GemDb.StatText(GemDb.Next(key))})", 12, UiTheme.Dim);
        L($"Breaks into {GemDb.DustOf(key)} Gem Dust.  Taking it out of a socket costs {GemDb.RemoveGold(key)} G", 12, UiTheme.Dim);
        L("Drag it onto a socket, or click it and then a socket", 12, new Color("e3b04b"));
        Place(anchor, screen);
    }
    void Place(Rect2 anchor, Vector2 screen)
    {
        Visible = true; ResetSize();
        var sz = GetCombinedMinimumSize(); var pos = new Vector2(anchor.End.X + 10, anchor.Position.Y);
        if (pos.X + sz.X > screen.X - 8) pos.X = anchor.Position.X - sz.X - 10;
        pos.Y = Mathf.Clamp(pos.Y, 8, screen.Y - sz.Y - 8); Position = pos;
    }
    public void Show(Item it, Item? worn, Rect2 anchor, Vector2 screen)
    {
        foreach (var c in _v.GetChildren()) { _v.RemoveChild(c); c.QueueFree(); }
        Pic(ItemPreview.ForItem(it), Icons.ForItem(it.Slot, it.Wt ?? ""), it.Rar >= 2 || !string.IsNullOrEmpty(it.Elem) || !string.IsNullOrEmpty(it.Glow) || it.Ins != null ? GearFx.ColorOf(it) : null);
        L(it.Name, 17, it.Color.Lightened(.15f));
        string kind = it.Slot == "weapon" ? char.ToUpper((it.Wt ?? "weapon")[0]) + (it.Wt ?? "weapon")[1..] + (it.Two ? ", two-handed" : "") : char.ToUpper(it.Slot[0]) + it.Slot[1..];
        L($"{Items.RarityName(it.Rar)} {kind}{(Proficiency.Need(it) is ("a", var aw) ? $" ({aw})" : "")}   Lv {it.Lvl}" + (it.Up > 0 ? $"   +{it.Up}" : ""), 13, it.Color.Lerp(UiTheme.Dim, .45f));
        if (Proficiency.Why(Game.D, it) is { } req)
        {   // class gear proficiency (Proficiency.cs): who can use it instead
            L(req, 14, new Color("ff5a4f")); var (pk, pid) = Proficiency.Need(it);
            if (Proficiency.WhoCan(pk, pid) is { Length: > 0 } who) { var wl = L(who, 11, new Color(1f, .62f, .55f)); wl.AutowrapMode = TextServer.AutowrapMode.WordSmart; wl.CustomMinimumSize = new Vector2(240, 0); }
        }
        Rule();
        var rows = new List<(string n, float a, float b, string fmt)>
        {
            ("Damage", it.Dmg, worn?.Dmg ?? 0, "0"), ("Defense", it.Def, worn?.Def ?? 0, "0"), ("Health", it.Hp, worn?.Hp ?? 0, "0"),
            ("Mana", it.Mp, worn?.Mp ?? 0, "0"), ("Spell power", it.Sp * 100, (worn?.Sp ?? 0) * 100, "0'%'"), ("Mana cost", -it.Mc * 100, -(worn?.Mc ?? 0) * 100, "0'%'"),
        };
        foreach (var (n, a, b, fmt) in rows)
        {
            if (a == 0 && b == 0) continue;
            var h = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore }; _v.AddChild(h);
            var nl = new Label { Text = n, CustomMinimumSize = new Vector2(110, 0), MouseFilter = MouseFilterEnum.Ignore }; nl.AddThemeFontSizeOverride("font_size", 14); nl.AddThemeColorOverride("font_color", UiTheme.Text); h.AddChild(nl);
            var vl = new Label { Text = a.ToString(fmt), CustomMinimumSize = new Vector2(50, 0), MouseFilter = MouseFilterEnum.Ignore }; vl.AddThemeFontSizeOverride("font_size", 14); vl.AddThemeColorOverride("font_color", UiTheme.Title); h.AddChild(vl);
            h.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
            if (worn != null && worn != it && Mathf.Abs(a - b) > .001f)
            {
                bool up = a > b; var dl = new Label { Text = (up ? "▲ +" : "▼ ") + (a - b).ToString(fmt), HorizontalAlignment = HorizontalAlignment.Right, MouseFilter = MouseFilterEnum.Ignore };
                dl.AddThemeFontSizeOverride("font_size", 13); dl.AddThemeColorOverride("font_color", up ? new Color("5be37d") : new Color("ff6a5f")); h.AddChild(dl);
            }
        }
        if (Game.D != null) { var cl = DamageMath.TipLines(Game.D, it, worn); if (cl.Count > 0) { Rule(); foreach (var (tx, ts, tc) in cl) L(tx, ts, tc); } }   // what it does in combat (DamageMath.cs: the formulas combat uses)
        foreach (var (tx, ts, tc) in Durability.TipLines(it)) L(tx, ts, tc);   // A-11 size, A-12 off-hand hint, A-13 durability
        foreach (var (tx, ts, tc) in Inscriptions.TipLines(it)) L(tx, ts, tc);   // a tool's tier and harvest level (Tools.cs), rune slots and inscriptions (Inscriptions.cs)
        if (it.Mods != null || it.Wings || it.Unique || LootTables.SetOf(it.Set) != null) Rule();
        if (it.Mods != null) foreach (var kv in it.Mods) L(TreeDb.StatText(kv.Key, kv.Value), 13, new Color(.75f, .92f, 1f));
        if (it.Wings) L($"Flight: press {Inputs.KeyOf(Inputs.Jump)} in the air to fly. Hold it to climb, {Inputs.KeyOf(Inputs.Roll)} to dive. Drains stamina; 3x running speed.", 12, new Color("ffd27a"));
        if (it.Wings && Wings.Ability(it) is { Length: > 0 } wab) L(wab, 12, new Color("9fe8ff"));   // a raid boss's wings: their ability
        if (it.Unique) L("Unique", 13, new Color("ffd27a"));
        if (Uniques.Tip(it) is { flavour: not "" } ut) { L("\"" + ut.flavour + "\"", 12, new Color("c9bfa6")); if (ut.from != "") L("Quest reward: " + ut.from, 11, UiTheme.Dim); }   // A-18: a quest unique's flavour text
        else if (WeaponFinds.Tip(it) is { Length: > 0 } wf) L("\"" + wf + "\"", 12, new Color("c9bfa6"));   // A-35: a named or odd weapon's flavour
        if (LootTables.SetOf(it.Set) is { } set)
        {
            // set bonuses: lit when you wear enough pieces
            int n = LootTables.Worn(Game.D, set.Id);
            L($"{set.Name}  ({n}/{set.Pieces.Count} worn)", 14, set.Col);
            foreach (var (need, mods) in set.Bonuses)
                L($"  {need}: " + string.Join(", ", System.Linq.Enumerable.Select(mods, kv => TreeDb.StatText(kv.Key, kv.Value))), 12, n >= need ? set.Col.Lightened(.3f) : UiTheme.Dim);
        }
        if (it.Sockets > 0)
        {
            // gem sockets (F-10): each gem's stats, then the item's whole bonus with its gems
            Rule(); var pink = new Color("e07ad0");
            L($"Sockets  {GemDb.Filled(it)}/{it.Sockets}", 13, pink);
            for (int i = 0; i < it.Sockets; i++) { var g = GemDb.At(it, i); L(g == "" ? "  o  empty socket" : $"  *  {GemDb.Name(g)}: {GemDb.StatText(g)}", 12, g == "" ? UiTheme.Dim : GemDb.Col(g).Lightened(.35f)); }
            if (GemDb.Filled(it) > 0)
            {
                var tot = new Dictionary<string, float>();
                if (it.Mods != null) foreach (var kv in it.Mods) tot[kv.Key] = tot.GetValueOrDefault(kv.Key) + kv.Value;
                foreach (var gt in it.Gems ?? new()) foreach (var kv in gt) tot[kv.Key] = tot.GetValueOrDefault(kv.Key) + kv.Value;
                L("Item total with gems", 13, UiTheme.Title);
                var bs = new List<string>(); if (it.Dmg > 0) bs.Add($"{it.Dmg} damage"); if (it.Def > 0) bs.Add($"{it.Def} defense"); if (it.Hp > 0) bs.Add($"{it.Hp} health"); if (it.Mp > 0) bs.Add($"{it.Mp} mana"); if (it.Sp > 0) bs.Add($"{it.Sp * 100:0}% spell power");
                if (bs.Count > 0) L("  " + string.Join(", ", bs), 12, UiTheme.Text);
                foreach (var kv in tot) L("  " + TreeDb.StatText(kv.Key, kv.Value), 12, new Color(.85f, .95f, 1f));
            }
        }
        Rule();
        if (worn == null && it.Slot != "") L("Nothing worn in this slot", 12, UiTheme.Dim);
        else if (worn != null && worn != it) L($"vs worn: {worn.Name}", 12, UiTheme.Dim);
        L($"Sells for {it.Value} G", 12, new Color("e3b04b"));
        Visible = true; ResetSize();
        var sz = GetCombinedMinimumSize(); var pos = new Vector2(anchor.End.X + 10, anchor.Position.Y);
        if (pos.X + sz.X > screen.X - 8) pos.X = anchor.Position.X - sz.X - 10;
        pos.Y = Mathf.Clamp(pos.Y, 8, screen.Y - sz.Y - 8); Position = pos;
    }
}
