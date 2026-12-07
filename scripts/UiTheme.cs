using Godot;
using D = TwinRealms.UiTheme.Depth;

namespace TwinRealms;

/// <summary>Menu colours and sizes (since 2026-12-07 the see-through black and white Skyrim look). Loaded from data/ui_theme.json.</summary>
public static class UiTheme
{
    public static Color Panel = new("071a33dd"), PanelHeader = new("0c2b52ee"), Button = new("0b2a4ccc"), ButtonHover = new("1a5a8ccc"), ButtonPressed = new("5fe1ff");
    public static Color Accent = new("45d6ff"), AccentSoft = new("45d6ff66"), Glow = new("2fb8ff55"), Title = new("bff4ff"), Text = new("e6f5ff"), Dim = new("7fa6c8");
    public static Color Highlight = new("ffd36a"), Backdrop = new("020812a0"), Grid = new("45d6ff10");
    public static int Corner = 3, GlowSize = 14; public static float OpenTime = 0.16f;

    // ---- F-41 compact menus: the ONE place for menu spacing and font sizes. All values are logical pixels: the project stretches the
    // canvas (project.godot: stretch mode canvas_items, aspect expand, base 1152 x 648), so a 15 px font is about 17 px on a 1280 x 720
    // window and 50 px on a 4K screen; nothing here needs a per-resolution scale. Do not go under Tiny for text people must read.
    public const int PadX = 14, PadY = 10;        // window padding left/right, top/bottom (was 22 / 14)
    public const int ScreenMargin = 12;           // gap kept between a window and the screen edge (was 24)
    public const int Gap = 6;                     // between the sections of a window: title, tab row, body blocks (was 8)
    public const int RowGap = 4;                  // between the rows of a list (was 6 to 10)
    public const int CardPadX = 8, CardPadY = 4;  // inside a list card (was 10 / 6)
    public const int BtnPadX = 10, BtnPadY = 3;   // inside a button (was 14 / 5)
    public const int TitleSize = 20;              // window title (was 24)
    public const int CloseW = 28, CloseH = 24;    // the title bar's X (was 38 x 34)
    public const int TabSize = 16;                // tab labels (was 18)
    public const int Body = 15, Small = 13, Tiny = 12;   // body text (theme default, was 16), secondary text, the smallest allowed
    public const int CtlH = 26;                   // height of a one-line control in a row: small buttons, arrows, search boxes (was 30 to 36)

    static UiTheme()
    {
        using var doc = JsonUtil.Load("res://data/ui_theme.json"); var r = doc.RootElement;
        Color C(string k, Color d) { var s = JsonUtil.S(r, k); return s == "" ? d : Color.FromHtml(s); }
        Panel = C("panel", Panel); PanelHeader = C("panelHeader", PanelHeader); Button = C("button", Button); ButtonHover = C("buttonHover", ButtonHover); ButtonPressed = C("buttonPressed", ButtonPressed);
        Accent = C("accent", Accent); AccentSoft = C("accentSoft", AccentSoft); Glow = C("glow", Glow); Title = C("title", Title); Text = C("text", Text); Dim = C("dim", Dim);
        Highlight = C("highlight", Highlight); Backdrop = C("backdrop", Backdrop); Grid = C("grid", Grid);
        Corner = (int)JsonUtil.F(r, "corner", Corner); GlowSize = (int)JsonUtil.F(r, "glowSize", GlowSize); OpenTime = JsonUtil.F(r, "openTime", OpenTime);
        if (r.TryGetProperty("nav", out var nv) && nv.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            NavUniform = !nv.TryGetProperty("uniform", out var un) || un.ValueKind != System.Text.Json.JsonValueKind.False;
            if (nv.TryGetProperty("size", out var sz) && sz.ValueKind == System.Text.Json.JsonValueKind.Array && sz.GetArrayLength() >= 2) NavSize = new Vector2(sz[0].GetSingle(), sz[1].GetSingle());
            NavTabSize = (int)JsonUtil.F(nv, "fontSize", NavTabSize);
            if (nv.TryGetProperty("tabs", out var tb) && tb.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var t in tb.EnumerateArray())
                {
                    var n = new NavTab { Id = JsonUtil.S(t, "id"), Name = JsonUtil.S(t, "n"), Key = JsonUtil.S(t, "key") };
                    if (t.TryGetProperty("panels", out var ps) && ps.ValueKind == System.Text.Json.JsonValueKind.Array) foreach (var p in ps.EnumerateArray()) n.Panels.Add(p.GetString() ?? "");
                    if (n.Panels.Count == 0) n.Panels.Add(n.Id);
                    if (n.Id != "") Nav.Add(n);
                }
        }
        if (r.TryGetProperty("depth", out var dp) && dp.ValueKind == System.Text.Json.JsonValueKind.Object) Depth.Load(dp);
        if (r.TryGetProperty("scale", out var scl) && scl.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            Vector3 V3(string k, Vector3 d) => scl.TryGetProperty(k, out var a) && a.ValueKind == System.Text.Json.JsonValueKind.Array && a.GetArrayLength() >= 3 ? new Vector3(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle()) : d;
            ScaleMaster = V3("master", ScaleMaster); ScaleMenu = V3("menu", ScaleMenu); ScaleText = V3("text", ScaleText); ScaleHud = V3("hud", ScaleHud);
            if (scl.TryGetProperty("minScreen", out var ms) && ms.ValueKind == System.Text.Json.JsonValueKind.Array && ms.GetArrayLength() >= 2) ScaleMinScreen = new Vector2(ms[0].GetSingle(), ms[1].GetSingle());
            if (scl.TryGetProperty("hudParts", out var hp) && hp.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var t in hp.EnumerateArray()) { var p = new HudPart { Id = JsonUtil.S(t, "id"), Name = JsonUtil.S(t, "n"), Hint = JsonUtil.S(t, "hint") }; if (p.Id != "") HudParts.Add(p); }
        }
    }

    // ---- Settings > Interface (data/ui_theme.json "scale"): slider ranges [min, max, step] and the HUD pieces with their own size
    public static Vector3 ScaleMaster = new(.5f, 2f, .05f), ScaleMenu = new(.6f, 1.6f, .05f), ScaleText = new(.8f, 1.6f, .05f), ScaleHud = new(.5f, 2f, .05f);
    public static Vector2 ScaleMinScreen = new(640, 360);
    public sealed class HudPart { public string Id = "", Name = "", Hint = ""; }
    public static readonly System.Collections.Generic.List<HudPart> HudParts = new();

    // ---- the shared menu bar (data/ui_theme.json "nav"): one tab per main menu, shown at the top of each of them
    public sealed class NavTab { public string Id = "", Name = "", Key = ""; public readonly System.Collections.Generic.List<string> Panels = new(); }
    public static readonly System.Collections.Generic.List<NavTab> Nav = new();
    public static bool NavUniform = true; public static Vector2 NavSize = new(1120, 640); public static int NavTabSize = 14;
    /// <summary>The menu-bar tab a window belongs to (by its panel name), or null when it is not a main menu.</summary>
    public static NavTab? NavOf(string panel) { foreach (var t in Nav) if (t.Panels.Contains(panel)) return t; return null; }

    public static StyleBoxFlat Box(Color bg, Color border, int borderW = 1, int padX = 14, int padY = 6, int glow = 0)
    {
        var s = new StyleBoxFlat { BgColor = bg, BorderColor = border, ContentMarginLeft = padX, ContentMarginRight = padX, ContentMarginTop = padY, ContentMarginBottom = padY };
        s.SetBorderWidthAll(borderW); s.SetCornerRadiusAll(Corner);
        if (glow > 0) { s.ShadowColor = Glow; s.ShadowSize = glow; }
        // depth (data/ui_theme.json "depth"): a chunky darker bottom edge and a soft drop shadow under bordered cards and buttons
        if (Depth.On && borderW > 0 && bg.A > .2f)
        {
            s.BorderWidthBottom = borderW + Depth.CardLip;
            if (glow > 0) s.ShadowOffset = new Vector2(0, Mathf.Max(1, glow / 2));
            else if (Depth.CardShadowSize > 0) { s.ShadowColor = Depth.Shadow; s.ShadowSize = Depth.CardShadowSize; s.ShadowOffset = new Vector2(0, Depth.CardShadowY); }
            s.AntiAliasing = true;
        }
        return s;
    }

    /// <summary>
    /// Menu depth (data/ui_theme.json "depth"): chunky toy buttons (a darker side under the face, a sheen, a top highlight line, lifted on
    /// hover, pushed in when pressed), inset wells for text boxes and item slots, bevelled windows with an inner shadow, a soft drop shadow
    /// and a header highlight line, and a vignette behind open menus.
    /// </summary>
    public static class Depth
    {
        public static bool On = true;
        public static int Lip = 3, HoverLift = 2, PressDepth = 2, ShadowSize = 4, ShadowY = 3, CardLip = 1, CardShadowSize = 3, CardShadowY = 2, PanelLip = 4, PanelShadowSize = 18, PanelShadowY = 8;
        public static float Sheen = .16f, SideDarken = .45f, TopLine = .28f, InnerShadow = .35f, WellShadow = .45f, WellLight = .18f, PanelSheen = .1f, PanelBevel = .3f, PanelInner = .3f, HeaderLine = .5f, Vignette = .45f;
        public static Color Shadow = new("1e100666"), VignetteColor = new("140a04");
        public static void Load(System.Text.Json.JsonElement d)
        {
            On = !(d.TryGetProperty("on", out var o) && o.ValueKind == System.Text.Json.JsonValueKind.False);
            int I(string k, int v) => (int)JsonUtil.F(d, k, v); float F(string k, float v) => JsonUtil.F(d, k, v);
            Color C(string k, Color v) { var s = JsonUtil.S(d, k); return s != "" && Color.HtmlIsValid(s) ? Color.FromHtml(s) : v; }
            Lip = I("lip", Lip); HoverLift = I("hoverLift", HoverLift); PressDepth = Mathf.Min(I("pressDepth", PressDepth), Lip); ShadowSize = I("shadowSize", ShadowSize); ShadowY = I("shadowY", ShadowY);
            CardLip = I("cardLip", CardLip); CardShadowSize = I("cardShadowSize", CardShadowSize); CardShadowY = I("cardShadowY", CardShadowY);
            PanelLip = I("panelLip", PanelLip); PanelShadowSize = I("panelShadowSize", PanelShadowSize); PanelShadowY = I("panelShadowY", PanelShadowY);
            Sheen = F("sheen", Sheen); SideDarken = F("sideDarken", SideDarken); TopLine = F("topLine", TopLine); InnerShadow = F("innerShadow", InnerShadow);
            WellShadow = F("wellShadow", WellShadow); WellLight = F("wellLight", WellLight); PanelSheen = F("panelSheen", PanelSheen); PanelBevel = F("panelBevel", PanelBevel);
            PanelInner = F("panelInner", PanelInner); HeaderLine = F("headerLine", HeaderLine); Vignette = F("vignette", Vignette);
            Shadow = C("shadow", Shadow); VignetteColor = C("vignetteColor", VignetteColor);
        }
    }

    /// <summary>A chunky toy button face for a state (ToyBox). padX / padY = the text padding on the face.</summary>
    public static StyleBox Toy(Color bg, Color border, ToyBox.Kind kind, int padX, int padY, int borderW = 1)
        => Depth.On ? new ToyBox(bg, border, kind, padX, padY, borderW) : Box(bg, border, borderW, padX, padY, kind == ToyBox.Kind.Hover ? 6 : kind == ToyBox.Kind.Pressed ? 8 : 0);

    /// <summary>Ui.MakeTheme's last step: buttons become raised toy buttons, text boxes and scroll tracks inset wells.</summary>
    public static void Dress(Theme t)
    {
        if (!Depth.On) return;
        const int bx = BtnPadX, by = BtnPadY;
        t.SetStylebox("normal", "Button", Toy(Button, AccentSoft, ToyBox.Kind.Raised, bx, by));
        t.SetStylebox("hover", "Button", Toy(ButtonHover, Accent, ToyBox.Kind.Hover, bx, by));
        t.SetStylebox("pressed", "Button", Toy(ButtonPressed, ButtonPressed, ToyBox.Kind.Pressed, bx, by));
        t.SetStylebox("hover_pressed", "Button", Toy(ButtonPressed, ButtonPressed, ToyBox.Kind.Pressed, bx, by));
        t.SetStylebox("disabled", "Button", Toy(Button with { A = .4f }, AccentSoft with { A = .2f }, ToyBox.Kind.Flat, bx, by));
        var well = new Color(.06f, .035f, .02f, .85f);
        t.SetStylebox("normal", "LineEdit", Toy(well, AccentSoft, ToyBox.Kind.Well, 10, 4)); t.SetStylebox("focus", "LineEdit", Toy(well, Accent, ToyBox.Kind.Well, 10, 4));
        t.SetStylebox("scroll", "VScrollBar", Toy(new Color(0, 0, 0, .3f), new Color(0, 0, 0, 0), ToyBox.Kind.Well, 3, 0, 0));
        t.SetStylebox("slider", "HSlider", Toy(new Color(0, 0, 0, .4f), AccentSoft, ToyBox.Kind.Well, 0, 2));
    }

    /// <summary>An item slot or other drawn cell as an inset well: a soft shadow along the top and left inside edge, a light line along the bottom.</summary>
    public static void DrawWell(CanvasItem ci, Rect2 r)
    {
        if (!Depth.On || Depth.WellShadow <= 0) return;
        for (int i = 0; i < 4; i++)
        {
            float a = Depth.WellShadow * (1f - i / 4f) * .6f;
            ci.DrawRect(new Rect2(r.Position.X + 1, r.Position.Y + 1 + i, r.Size.X - 2, 1), new Color(0, 0, 0, a));
            ci.DrawRect(new Rect2(r.Position.X + 1 + i, r.Position.Y + 1, 1, r.Size.Y - 2), new Color(0, 0, 0, a * .6f));
        }
        if (Depth.WellLight > 0)
        {
            ci.DrawRect(new Rect2(r.Position.X + 2, r.End.Y - 1.5f, r.Size.X - 4, 1), new Color(1, .95f, .85f, Depth.WellLight));
            ci.DrawRect(new Rect2(r.End.X - 1.5f, r.Position.Y + 2, 1, r.Size.Y - 4), new Color(1, .95f, .85f, Depth.WellLight * .5f));
        }
    }
}

/// <summary>
/// A chunky toy button (UiTheme.Depth): a darker side under the face, the face with a soft top sheen and a light top line, a drop shadow.
/// Hover lifts the face; pressed pushes it down into the side with a shadow along its top; Well is an inset (text boxes, tracks).
/// Drawn from a few StyleBoxFlat layers, so corners stay round.
/// </summary>
public partial class ToyBox : StyleBox
{
    public enum Kind { Raised, Hover, Pressed, Flat, Well }
    readonly Kind _k; readonly int _pad; readonly StyleBoxFlat _side, _face; readonly StyleBoxFlat? _line, _inner; readonly StyleBoxFlat[] _sheen;
    public ToyBox() : this(UiTheme.Button, UiTheme.AccentSoft, Kind.Raised, UiTheme.BtnPadX, UiTheme.BtnPadY, 1) { }
    public ToyBox(Color bg, Color border, Kind k, int padX, int padY, int borderW)
    {
        int rad = UiTheme.Corner; _k = k;   // (touching UiTheme first loads data/ui_theme.json, depth included)
        int lip = k is Kind.Well ? 0 : D.Lip, lift = k == Kind.Hover ? D.HoverLift : k == Kind.Pressed ? -D.PressDepth : 0;
        _pad = lip;
        ContentMarginLeft = padX; ContentMarginRight = padX;
        // the face is the control's rect less the lip at the bottom; the text sits on the face, moving with it
        ContentMarginTop = Mathf.Max(0, padY - lift); ContentMarginBottom = padY + lip + lift;
        StyleBoxFlat Flat(Color c) { var s = new StyleBoxFlat { BgColor = c, AntiAliasing = true }; s.SetCornerRadiusAll(rad); return s; }
        _side = Flat(k == Kind.Well ? new Color(0, 0, 0, 0) : bg.Darkened(D.SideDarken) with { A = Mathf.Max(bg.A, .85f) });
        if (k is Kind.Raised or Kind.Hover && D.ShadowSize > 0) { _side.ShadowColor = D.Shadow; _side.ShadowSize = D.ShadowSize + (k == Kind.Hover ? 2 : 0); _side.ShadowOffset = new Vector2(0, D.ShadowY + (k == Kind.Hover ? 1 : 0)); }
        _face = Flat(bg); _face.BorderColor = border; _face.SetBorderWidthAll(borderW);
        // sheen: three stacked white bands over the top of the face = a soft vertical gradient (none on wells and pressed faces)
        _sheen = new StyleBoxFlat[k is Kind.Well or Kind.Pressed || D.Sheen <= 0 ? 0 : 3];
        for (int i = 0; i < _sheen.Length; i++) { var s = Flat(new Color(1, 1, 1, D.Sheen / 3f)); s.CornerRadiusBottomLeft = 0; s.CornerRadiusBottomRight = 0; _sheen[i] = s; }
        if (k is not Kind.Well and not Kind.Pressed && D.TopLine > 0) { _line = Flat(new Color(0, 0, 0, 0)); _line.BorderWidthTop = 1; _line.BorderColor = new Color(1, 1, 1, D.TopLine); }
        // pressed and wells: a soft shadow inside along the top (and the sides, fainter), blended into the face
        if (k is Kind.Pressed or Kind.Well && D.InnerShadow > 0)
        {
            _inner = Flat(new Color(0, 0, 0, 0)); _inner.BorderBlend = true; _inner.BorderColor = new Color(0, 0, 0, k == Kind.Well ? D.WellShadow : D.InnerShadow);
            _inner.BorderWidthTop = 4; _inner.BorderWidthLeft = 2; _inner.BorderWidthRight = 1;
        }
        if (k == Kind.Well && D.WellLight > 0) { _line = Flat(new Color(0, 0, 0, 0)); _line.BorderWidthBottom = 1; _line.BorderColor = new Color(1, .95f, .85f, D.WellLight); }
        _lift = lift;
    }
    readonly int _lift;

    public override void _Draw(Rid ci, Rect2 rect)
    {
        if (_k == Kind.Well)
        {
            _face.Draw(ci, rect); _inner?.Draw(ci, rect.Grow(-1)); _line?.Draw(ci, rect); return;
        }
        float lip = _pad;
        // the side: the full rect (and up to the lifted face), darker, with the drop shadow
        var side = new Rect2(rect.Position.X, rect.Position.Y - Mathf.Max(0, _lift), rect.Size.X, rect.Size.Y + Mathf.Max(0, _lift));
        if (lip > 0 && _k != Kind.Flat) _side.Draw(ci, side);
        // the face: lip px shorter, lifted on hover, pushed down when pressed
        var face = new Rect2(rect.Position.X, rect.Position.Y - _lift, rect.Size.X, Mathf.Max(4, rect.Size.Y - lip));
        if (_k == Kind.Flat) face = new Rect2(rect.Position.X, rect.Position.Y, rect.Size.X, rect.Size.Y - lip);
        _face.Draw(ci, face);
        var inner = face.Grow(-1);
        float[] hs = { .55f, .32f, .14f };
        for (int i = 0; i < _sheen.Length; i++) _sheen[i].Draw(ci, new Rect2(inner.Position, new Vector2(inner.Size.X, Mathf.Max(2, inner.Size.Y * hs[i]))));
        _line?.Draw(ci, inner);
        _inner?.Draw(ci, inner);
    }
}

/// <summary>Faint tech grid over the dimmed game behind an open menu.</summary>
public partial class TechBackdrop : Control
{
    public override void _Ready() { MouseFilter = MouseFilterEnum.Ignore; }
    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), UiTheme.Backdrop);
        // depth: a soft vignette darkening the screen edges, so the open window reads as standing in front of the world
        if (D.Vignette > 0) DrawTextureRect(Vig(), new Rect2(Vector2.Zero, Size), false, new Color(D.VignetteColor, D.Vignette));
        for (float x = 0; x < Size.X; x += 48) DrawLine(new Vector2(x, 0), new Vector2(x, Size.Y), UiTheme.Grid, 1f);
        for (float y = 0; y < Size.Y; y += 48) DrawLine(new Vector2(0, y), new Vector2(Size.X, y), UiTheme.Grid, 1f);
    }
    static GradientTexture2D? _vig;
    static GradientTexture2D Vig()
    {
        if (_vig != null) return _vig;
        var g = new Gradient { Offsets = new[] { 0f, .55f, 1f }, Colors = new[] { new Color(1, 1, 1, 0), new Color(1, 1, 1, .25f), new Color(1, 1, 1, 1) } };
        return _vig = new GradientTexture2D { Gradient = g, Fill = GradientTexture2D.FillEnum.Radial, FillFrom = new Vector2(.5f, .5f), FillTo = new Vector2(1.05f, 1.05f), Width = 128, Height = 128 };
    }
}

/// <summary>Menu panel that draws its own decoration on top of the glass box (and under its children):
/// bright corner brackets, a header band and rule with a fading tail, a diamond marker and tick marks.</summary>
public partial class TechPanel : PanelContainer
{
    public float HeaderY = 52f;
    StyleBoxFlat? _band, _bevel, _lipBox, _innerBox; StyleBoxFlat[]? _sheen;
    public override void _Ready()
    {
        // depth: a big soft drop shadow under the window
        if (D.On && GetThemeStylebox("panel") is StyleBoxFlat f && D.PanelShadowSize > 0) { f.ShadowColor = D.Shadow; f.ShadowSize = D.PanelShadowSize; f.ShadowOffset = new Vector2(0, D.PanelShadowY); }
    }
    /// <summary>Depth layers over the panel's box: the header band, a sheen down from the top, a light bevel on the top and left edges, a
    /// darker lip on the bottom and right, an inner shadow, and a light line under the header rule.</summary>
    void DrawDepth(Vector2 s)
    {
        int rad = UiTheme.Corner;
        StyleBoxFlat Flat(Color c) { var b = new StyleBoxFlat { BgColor = c, AntiAliasing = true }; b.SetCornerRadiusAll(rad); return b; }
        if (_band == null)
        {
            _band = Flat(UiTheme.PanelHeader with { A = UiTheme.PanelHeader.A * .55f }); _band.CornerRadiusBottomLeft = 0; _band.CornerRadiusBottomRight = 0;
            _sheen = new StyleBoxFlat[D.PanelSheen > 0 ? 3 : 0];
            for (int i = 0; i < _sheen.Length; i++) { _sheen[i] = Flat(new Color(1, 1, 1, D.PanelSheen / 3f)); _sheen[i].CornerRadiusBottomLeft = 0; _sheen[i].CornerRadiusBottomRight = 0; }
            _bevel = Flat(new Color(0, 0, 0, 0)); _bevel.BorderColor = new Color(1, .96f, .86f, D.PanelBevel); _bevel.BorderWidthTop = 2; _bevel.BorderWidthLeft = 1; _bevel.BorderBlend = true;
            _lipBox = Flat(new Color(0, 0, 0, 0)); _lipBox.BorderColor = new Color(0, 0, 0, D.PanelBevel * 1.3f); _lipBox.BorderWidthBottom = D.PanelLip; _lipBox.BorderWidthRight = 1;
            _innerBox = Flat(new Color(0, 0, 0, 0)); _innerBox.BorderColor = new Color(0, 0, 0, D.PanelInner); _innerBox.SetBorderWidthAll(8); _innerBox.BorderBlend = true;
        }
        var all = new Rect2(Vector2.Zero, s);
        _band.Draw(GetCanvasItem(), new Rect2(1, 1, s.X - 2, HeaderY - 1));
        float[] hs = { .45f, .25f, .1f };
        for (int i = 0; i < _sheen!.Length; i++) _sheen[i].Draw(GetCanvasItem(), new Rect2(1, 1, s.X - 2, Mathf.Max(4, (s.Y - 2) * hs[i])));
        _innerBox!.Draw(GetCanvasItem(), all.Grow(-1));
        _bevel!.Draw(GetCanvasItem(), all.Grow(-1));
        _lipBox!.Draw(GetCanvasItem(), all);
        if (D.HeaderLine > 0) DrawLine(new Vector2(14, HeaderY + 1.5f), new Vector2(s.X - 14, HeaderY + 1.5f), new Color(1, .96f, .86f, D.HeaderLine * .45f), 1f);
    }
    public override void _Draw()
    {
        if (D.On) { DrawDepth(Size); DrawTech(Size); return; }
        // 2026-12-07 Skyrim look (data/ui_theme.json _skyrim): a faint header band, thin white rules that glow in the middle and fade out
        // at both ends along the top, under the header and along the bottom, small diamonds at their centres, a diamond by the title
        var s = Size; var a = UiTheme.Accent;
        DrawRect(new Rect2(1, 1, s.X - 2, HeaderY - 1), UiTheme.PanelHeader);
        FadeLine(1, s.X, .7f, 1.5f); FadeLine(HeaderY, s.X, .4f, 1f); FadeLine(s.Y - 1, s.X, .7f, 1.5f);
        Diamond(new Vector2(s.X / 2, 1), 4, a with { A = .85f }); Diamond(new Vector2(s.X / 2, s.Y - 1), 4, a with { A = .85f });
        Diamond(new Vector2(10, HeaderY / 2 + 2), 4, a with { A = .9f });
    }
    /// <summary>A horizontal rule across the panel, brightest in the middle and fading to nothing at both ends, with a soft glow under it.</summary>
    void FadeLine(float y, float w, float peak, float width)
    {
        var a = UiTheme.Accent; const int seg = 32;
        for (int i = 0; i < seg; i++)
        {
            float t0 = i / (float)seg, t1 = (i + 1) / (float)seg, k = Mathf.Pow(Mathf.Sin(Mathf.Pi * (t0 + t1) / 2), .7f);
            var p0 = new Vector2(w * t0, y); var p1 = new Vector2(w * t1, y);
            DrawLine(p0, p1, a with { A = peak * k * .18f }, width + 4);   // glow
            DrawLine(p0, p1, a with { A = peak * k }, width);
        }
    }
    void Diamond(Vector2 c, float r, Color col) => DrawColoredPolygon(new[] { c + new Vector2(0, -r), c + new Vector2(r, 0), c + new Vector2(0, r), c + new Vector2(-r, 0) }, col);
    /// <summary>The old toy / sci-fi decoration (depth on): corner brackets, header rule fading right, diamond, tick marks.</summary>
    void DrawTech(Vector2 s)
    {
        var a = UiTheme.Accent; float L = Mathf.Min(26f, s.X * .1f), w = 2.5f;
        void Corner(Vector2 p, Vector2 dx, Vector2 dy) { DrawLine(p, p + dx * L, a, w); DrawLine(p, p + dy * L, a, w); }
        Corner(new Vector2(0, 0), Vector2.Right, Vector2.Down); Corner(new Vector2(s.X, 0), Vector2.Left, Vector2.Down);
        Corner(new Vector2(0, s.Y), Vector2.Right, Vector2.Up); Corner(new Vector2(s.X, s.Y), Vector2.Left, Vector2.Up);
        int seg = 24; for (int i = 0; i < seg; i++) { float t0 = i / (float)seg, t1 = (i + 1) / (float)seg; DrawLine(new Vector2(18 + (s.X - 36) * t0, HeaderY), new Vector2(18 + (s.X - 36) * t1, HeaderY), a with { A = 0.9f * (1 - t0) + 0.08f }, 1.5f); }
        Diamond(new Vector2(10, HeaderY / 2 + 2), 5, a);
        for (int i = 0; i < 6; i++) DrawLine(new Vector2(s.X - 30 - i * 7, s.Y - 7), new Vector2(s.X - 30 - i * 7, s.Y - 3), a with { A = 0.6f }, 1f);
    }
}