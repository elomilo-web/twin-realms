using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>All menus and overlays, built in code: notes, banners, dialogue, shop, smith, pack, character, skill tree, journal, map, settings, pause and title.</summary>
public partial class Ui : CanvasLayer
{
    public static Ui? I;
    public static bool AnyOpen => I != null && I._panel != null;
    public string PanelName => _panelName;
    public static Action<string, string, string>? OnNew; public static Action? OnContinue;
    public static bool InGame;

    VBoxContainer _notes = null!; Label _banner = null!, _bannerSub = null!; ColorRect _flash = null!;
    Control? _panel; string _panelName = ""; Action? _rebuild;
    // "Gold" is the menu highlight colour (now the system-window cyan); names kept so existing call sites read the same
    public static readonly Color Gold = UiTheme.Accent, Dim = UiTheme.Dim, PanelBg = UiTheme.Panel, Line = UiTheme.AccentSoft, Panel2 = UiTheme.Button, Fg = UiTheme.Text;
    static Theme? _theme;
    static Theme MakeTheme()
    {
        if (_theme != null && _themeText == UiScale.Text) return _theme; _themeText = UiScale.Text; var t = new Theme();   // built again when Settings > Interface > Text size changes
        var B = UiTheme.Box; const int bx = UiTheme.BtnPadX, by = UiTheme.BtnPadY;   // F-41: spacing and font sizes come from UiTheme
        t.SetStylebox("normal", "Button", B(UiTheme.Button, UiTheme.AccentSoft, 1, bx, by, 0)); t.SetStylebox("hover", "Button", B(UiTheme.ButtonHover, UiTheme.Accent, 1, bx, by, 6));
        t.SetStylebox("pressed", "Button", B(UiTheme.ButtonPressed, UiTheme.ButtonPressed, 1, bx, by, 8)); t.SetStylebox("focus", "Button", PadFocusBox()); t.SetStylebox("focus", "CheckButton", PadFocusBox()); t.SetStylebox("focus", "HSlider", PadFocusBox());   // gold outline: only controller navigation gives buttons focus (UiPad.cs)
        t.SetStylebox("disabled", "Button", B(UiTheme.Button with { A = .4f }, UiTheme.AccentSoft with { A = .2f }, 1, bx, by, 0));
        t.SetColor("font_color", "Button", UiTheme.Text); t.SetColor("font_hover_color", "Button", Colors.White); t.SetColor("font_pressed_color", "Button", new Color("04111f")); t.SetColor("font_color", "Label", UiTheme.Text);
        t.SetStylebox("normal", "LineEdit", B(new Color(0.01f, 0.05f, 0.1f, 0.85f), UiTheme.AccentSoft, 1, 10, 4, 0)); t.SetStylebox("focus", "LineEdit", B(new Color(0.01f, 0.05f, 0.1f, 0.85f), UiTheme.Accent, 1, 10, 4, 6)); t.SetColor("font_color", "LineEdit", UiTheme.Text);
        // thin cyan scrollbars and sliders
        t.SetStylebox("scroll", "VScrollBar", B(new Color(0, 0, 0, .25f), new Color(0, 0, 0, 0), 0, 3, 0, 0)); t.SetStylebox("grabber", "VScrollBar", B(UiTheme.AccentSoft, UiTheme.AccentSoft, 0, 3, 0, 0));
        t.SetStylebox("grabber_highlight", "VScrollBar", B(UiTheme.Accent, UiTheme.Accent, 0, 3, 0, 0)); t.SetStylebox("grabber_pressed", "VScrollBar", B(UiTheme.Accent, UiTheme.Accent, 0, 3, 0, 0));
        t.SetStylebox("slider", "HSlider", B(new Color(0, 0, 0, .4f), UiTheme.AccentSoft, 1, 0, 2, 0)); t.SetStylebox("grabber_area", "HSlider", B(UiTheme.AccentSoft, UiTheme.AccentSoft, 0, 0, 2, 0)); t.SetStylebox("grabber_area_highlight", "HSlider", B(UiTheme.Accent, UiTheme.Accent, 0, 0, 2, 0));
        t.SetColor("font_color", "CheckBox", UiTheme.Text); t.SetColor("font_hover_color", "CheckBox", Colors.White);
        t.SetFontSize("font_size", "Button", UiScale.Tx(UiTheme.Body)); t.SetFontSize("font_size", "Label", UiScale.Tx(UiTheme.Body));
        if (Mathf.Abs(_themeText - 1f) > .001f) t.DefaultFontSize = UiScale.Tx(16);   // every other control (line edits, check buttons, lists): Godot's 16 px times the text size
        UiTheme.Dress(t);   // depth: raised toy buttons, inset text boxes and tracks (data/ui_theme.json "depth")
        _theme = t; return t;
    }
    static float _themeText = 1f;

    // ---------------------------------------------------------------- static helpers (safe before the UI exists)
    public static void Note(string text, Color? col = null) { Flag.Event("note: " + text); LastNote = text; LastNoteMs = Time.GetTicksMsec(); I?.AddNote(text, col ?? Colors.White); }
    /// <summary>The last note shown and when (ms): the test bots check that a refused action told the player why.</summary>
    public static string LastNote = ""; public static ulong LastNoteMs;
    public static void Banner(string title, string sub = "") => I?.ShowBanner(title, sub);
    public static void Flash(Color c) => I?.DoFlash(c);

    public override void _Ready()
    {
        I = this; Layer = 20; ProcessMode = ProcessModeEnum.Always;
        _notes = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore }; _notes.Position = new Vector2(22, 120); _notes.CustomMinimumSize = new Vector2(420, 0); _notes.AddThemeConstantOverride("separation", 3); AddChild(_notes);
        _banner = Lbl("", 52, UiTheme.Title); _banner.AddThemeColorOverride("font_outline_color", new Color(0f, 0f, 0f, .85f)); _banner.AddThemeConstantOverride("outline_size", 10); _banner.HorizontalAlignment = HorizontalAlignment.Center; _banner.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop); _banner.OffsetTop = 130; _banner.OffsetLeft = -400; _banner.OffsetRight = 400; _banner.Modulate = new Color(1, 1, 1, 0);
        _bannerSub = Lbl("", 20, UiTheme.Accent); _bannerSub.HorizontalAlignment = HorizontalAlignment.Center; _bannerSub.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop); _bannerSub.OffsetTop = 200; _bannerSub.OffsetLeft = -400; _bannerSub.OffsetRight = 400; _bannerSub.Modulate = new Color(1, 1, 1, 0);
        _flash = new ColorRect { Color = new Color(1, 1, 1, 0), MouseFilter = Control.MouseFilterEnum.Ignore }; _flash.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect); AddChild(_flash);
        Game.Changed += OnChanged; Net.OnlineChanged += OnOnlineChanged;
    }
    void OnChanged() { if (_rebuild != null && _panel != null) _rebuild(); }
    public override void _ExitTree() { Game.Changed -= OnChanged; Net.OnlineChanged -= OnOnlineChanged; if (I == this) I = null; }

    public override void _Process(double delta) { using var _prof = Prof.Scope(Prof.Ui); Feel.Tick(); UpdateTick(); PadTick(delta); WarmIcons(); LaterTick(); WarmHeroTick(); }

    // ---------------------------------------------------------------- one-off work timings (for the autoplay's slow-frame lines)
    // Window builds and other one-off work note their time here (2 ms and up); the autoplay reads and clears the list each frame, so a
    // slow frame names what was built in it (round 8: a 181 ms frame on the title/creator that no per-frame profiler scope covered).
    static readonly System.Text.StringBuilder _work = new();
    public readonly struct WorkScope : IDisposable
    {
        readonly string _n; readonly long _t0;
        internal WorkScope(string n) { _n = n; _t0 = System.Diagnostics.Stopwatch.GetTimestamp(); }
        public void Dispose()
        {
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - _t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (ms >= 2 && _work.Length < 600) _work.Append(_work.Length > 0 ? ", " : "").Append(_n).Append(' ').Append(ms.ToString("0")).Append(" ms");
        }
    }
    public static WorkScope Work(string name) => new(name);
    /// <summary>The one-off work noted since the last call (and clears it).</summary>
    public static string TakeWork() { var s = _work.ToString(); _work.Clear(); return s; }

    // long lists built over a few frames: the first rows now, the rest queued and made ~4 ms a frame in order (a long shop list built in one
    // frame made a 192 ms frame, autoplay round 6). A queued row whose list was freed (the window rebuilt or closed) is dropped.
    readonly System.Collections.Generic.Queue<(Node box, Action make)> _later = new();
    void Later(Node box, Action make) => _later.Enqueue((box, make));
    void LaterTick()
    {
        if (_later.Count == 0) return; ulong t0 = Time.GetTicksUsec();
        while (_later.Count > 0 && Time.GetTicksUsec() - t0 < 4000)
        {
            var (b, m) = _later.Dequeue();
            if (IsInstanceValid(b) && b.IsInsideTree() && !b.IsQueuedForDeletion()) { try { m(); } catch (Exception e) { GD.PushWarning("[UI] a deferred row failed: " + e.Message); } }
        }
    }

    // the Skills window draws ~100 skill icons; loading every PNG on its first open stalled one frame for ~0.5 s (autoplay 2026-12-06).
    // In the world, idle frames load two icons each (and look up the missing ones once) so the first open finds them cached.
    System.Collections.Generic.Queue<SkillDef>? _iconWarm;
    void WarmIcons()
    {
        if (!InGame || _iconWarm is { Count: 0 }) return;
        _iconWarm ??= new(Skills.All.Where(k => !k.Crafted));
        for (int n = 0; n < 2 && _iconWarm.Count > 0; n++) { var ic = Icons.ForSkill(_iconWarm.Dequeue()); if (ic.StartsWith("skill:")) SpellIcon.Tex(ic); }
    }   // PadTick: controller focus upkeep (UiPad.cs) // Ui always processes, so hit-stop always ends; UpdateTick: download progress (Updater.cs)

    Label Lbl(string t, int size, Color? c = null, Node? parent = null)
    {
        var l = new Label { Text = t, MouseFilter = Control.MouseFilterEnum.Ignore };
        l.AddThemeFontSizeOverride("font_size", size); l.AddThemeColorOverride("font_color", c ?? Colors.White); l.AddThemeColorOverride("font_outline_color", Colors.Black); l.AddThemeConstantOverride("outline_size", 5);
        (parent ?? this).AddChild(l); return l;
    }

    void AddNote(string t, Color c)
    {
        var pc = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        // 2026-12-06 (the owner: "remove black banner behind looting alerts, make looting alerts smaller"): no dark box, just the
        // outlined text, a size smaller
        pc.AddThemeStyleboxOverride("panel", new StyleBoxEmpty { ContentMarginLeft = 4, ContentMarginRight = 4, ContentMarginTop = 0, ContentMarginBottom = 0 });
        var l = Lbl(t, 13, c, pc); l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(260, 0); l.AddThemeConstantOverride("outline_size", 4);
        while (_notes.GetChildCount() >= 6) { var old = _notes.GetChild(0); _notes.RemoveChild(old); old.QueueFree(); }
        float nk = UiScale.Hud("notes"); _notes.Scale = new Vector2(nk, nk); _notes.Position = new Vector2(22, 120 + (UiScale.Hud("bars") - 1f) * 110f);   // Settings > Interface: notes size; kept under the player bars however big they are
        _notes.AddChild(pc);
        var tw = pc.CreateTween(); tw.TweenInterval(3.2); tw.TweenProperty(pc, "modulate:a", 0f, 0.8); tw.TweenCallback(Callable.From(pc.QueueFree));
    }
    void ShowBanner(string t, string s)
    {
        string spaced = string.Join(" ", t.ToUpper().Select(ch => ch == ' ' ? "  " : ch.ToString()));
        _banner.Text = spaced; _bannerSub.Text = s.ToUpper(); _banner.AddThemeColorOverride("font_color", UiTheme.Title); _bannerSub.AddThemeColorOverride("font_color", Parch);
        if (_bannerRules == null)
        {
            _bannerRules = new Control[2];
            for (int i = 0; i < 2; i++) { var r = new ColorRect { Color = new Color(1f, 1f, 1f, .7f), MouseFilter = Control.MouseFilterEnum.Ignore }; r.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop); AddChild(r); _bannerRules[i] = r; }
        }
        // Settings > Interface "Notes and banners": sizes and gaps times bk, from the same top line
        float bk = UiScale.Hud("notes"); int bf = Mathf.RoundToInt(52 * bk);
        _banner.AddThemeFontSizeOverride("font_size", bf); _banner.AddThemeConstantOverride("outline_size", Mathf.RoundToInt(10 * bk)); _banner.OffsetLeft = -400 * Mathf.Max(1f, bk); _banner.OffsetRight = 400 * Mathf.Max(1f, bk);
        _bannerSub.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(20 * bk)); _bannerSub.OffsetTop = 130 + 70 * bk; _bannerSub.OffsetLeft = _banner.OffsetLeft; _bannerSub.OffsetRight = _banner.OffsetRight;
        float w = ThemeDB.FallbackFont.GetStringSize(spaced, HorizontalAlignment.Left, -1, bf).X / 2 + 24 * bk; float y = 130 + 34 * bk;
        _bannerRules[0].OffsetLeft = -w - 160 * bk; _bannerRules[0].OffsetRight = -w; _bannerRules[1].OffsetLeft = w; _bannerRules[1].OffsetRight = w + 160 * bk;
        foreach (var r in _bannerRules) { r.OffsetTop = y; r.OffsetBottom = y + 1; }
        _bannerTw?.Kill(); // a new banner restarts the fade instead of fighting the old one
        var clear = new Color(1, 1, 1, 0); _banner.Modulate = clear; _bannerSub.Modulate = clear; foreach (var r in _bannerRules) r.Modulate = clear;
        var tw = _bannerTw = CreateTween().SetParallel();
        foreach (CanvasItem ci in new CanvasItem[] { _banner, _bannerSub, _bannerRules[0], _bannerRules[1] }) { tw.TweenProperty(ci, "modulate:a", 1f, 0.4); tw.TweenProperty(ci, "modulate:a", 0f, 1.2).SetDelay(2.4); }
    }
    Tween? _bannerTw; Control[]? _bannerRules;
    public static void ClearBanner() { if (I == null) return; I._bannerTw?.Kill(); I._banner.Modulate = new Color(1, 1, 1, 0); I._bannerSub.Modulate = new Color(1, 1, 1, 0); if (I._bannerRules != null) foreach (var r in I._bannerRules) r.Modulate = new Color(1, 1, 1, 0); }
    void DoFlash(Color c) { _flash.Color = new Color(c, 0.85f); CreateTween().TweenProperty(_flash, "color:a", 0f, 0.7); }

    // ---------------------------------------------------------------- input
    public override void _UnhandledInput(InputEvent e)
    {
        if (PadMenuInput(e)) { GetViewport().SetInputAsHandled(); return; }   // B backs out, LB / RB switch settings tabs (UiPad.cs)
        if (!InGame) return;
        if (e.IsActionPressed(Inputs.Pause)) { if (_panel != null) { if (!GoBack()) Close(); } else OpenPause(); GetViewport().SetInputAsHandled(); return; }   // Esc: a sub-window goes back to the window that opened it, anything else closes
        if (e.IsActionPressed(Inputs.Pack)) { Toggle("pack", OpenPack); } else if (e.IsActionPressed(Inputs.Journal)) Toggle("journal", OpenJournal);
        else if (e.IsActionPressed(Inputs.Map)) Toggle("map", OpenMap); else if (e.IsActionPressed(Inputs.Tree)) Toggle("tree", OpenTree);
        else if (e.IsActionPressed(Inputs.SkillsUi)) Toggle("skills", OpenSkills);
        else if (e.IsActionPressed(Inputs.AttacksUi)) Toggle("attacks", () => OpenAttacks(null));
        else if (e.IsActionPressed(Inputs.ModsUi)) Toggle("mods", OpenMods);
        else if (e.IsActionPressed(Inputs.SpellcraftUi)) { if (_panelName == "spellcraft") Close(); else Note(SkillTableHint, new Color(1f, .85f, .55f)); }   // spells are crafted only at a Skill Crafting Table (UiStations.cs)
        else if (e.IsActionPressed(Inputs.PetsUi)) Toggle("pets", () => OpenPets(null));
    }
    /// <summary>A menu hotkey: closes that menu (or any window of its menu-bar tab) when it is open, otherwise opens it in place of the
    /// window that is open (no stacking), except over windows that must be finished first (talks, trades, lockpicking).</summary>
    void Toggle(string name, Action open)
    {
        if (_panelName == name || (_panel != null && UiTheme.NavOf(_panelName) is { } cur && cur == UiTheme.NavOf(name))) { Close(); return; }
        if (Player.Instance == null || Player.Instance.Dead || (_panel != null && NoReplace(_panelName))) return;
        open();
    }
    static bool NoReplace(string panel) => panel is "title" or "dialog" or "lockpick" or "ask" or "trade" or "pettrade";

    // ---------------------------------------------------------------- going back (Esc / pad B)
    // A window opened from inside another one (Macros from Skills, Settings from the pause menu, Repair from a smithing table...) notes
    // the window it came from; Esc goes back there. A main menu (a menu-bar tab) starts afresh, so Esc closes it. Close() forgets all.
    readonly List<(string name, Action open)> _back = new(); bool _goingBack;
    void NoteBack(string name)
    {
        if (!InGame) { _back.Clear(); return; }
        if (_goingBack || _panel == null || _panelName == "" || _panelName == name) return;   // going back, a fresh open, or a rebuild
        int i = _back.FindIndex(b => b.name == name);
        if (i >= 0) { _back.RemoveRange(i, _back.Count - i); return; }   // back up by a button: forget what was above it
        if (UiTheme.NavOf(name) != null) { _back.Clear(); return; }
        static int Family(string p) => p is "settings" or "controls" or "pad" ? 1 : p is "cooking_fire" or "cooking_book" ? 2 : 0;
        if (Family(name) != 0 && Family(name) == Family(_panelName)) return;   // tabs of one window (Settings pages, the cooking tabs): a switch, not a step deeper
        if (_rebuild == null || _panelName is "title" or "dialog" or "lockpick" or "ask") return;   // those cannot be rebuilt
        _back.Add((_panelName, _rebuild)); if (_back.Count > 12) _back.RemoveAt(0);
    }
    /// <summary>Opens the window the current one was opened from. False when there is none.</summary>
    bool GoBack()
    {
        if (_back.Count == 0) return false;
        var (_, open) = _back[^1]; _back.RemoveAt(_back.Count - 1);
        _goingBack = true; try { open(); } finally { _goingBack = false; }
        Sfx.UiClosed(); return true;
    }

    // ---------------------------------------------------------------- the menu bar (data/ui_theme.json "nav")
    /// <summary>The row of main-menu tabs under the title of every main menu: the open one lit, each with its key.</summary>
    void NavBar(VBoxContainer parent, string cur)
    {
        var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 3); parent.AddChild(row);
        foreach (var t in UiTheme.Nav)
        {
            var tab = t; bool on = t.Id == cur;
            string key = t.Key != "" && InputMap.HasAction(t.Key) ? Inputs.KeyOf(t.Key) : "";
            var b = Btn(key != "" && key != "-" ? $"{t.Name}  {key}" : t.Name, () => { if (!on) OpenNav(tab.Id); }, true);
            b.SetMeta("navtab", true); b.AddThemeFontSizeOverride("font_size", UiTheme.NavTabSize);
            b.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; b.ClipText = true; b.CustomMinimumSize = new Vector2(40, UiTheme.CtlH);
            b.TooltipText = key != "" && key != "-" ? $"{t.Name}  (key: {key})" : t.Name;
            var norm = on ? UiTheme.Box(UiTheme.ButtonHover, UiTheme.Highlight, 1, 6, 2, 0) : UiTheme.Box(UiTheme.Button with { A = UiTheme.Button.A * .7f }, UiTheme.AccentSoft with { A = .3f }, 1, 6, 2, 0);
            b.AddThemeStyleboxOverride("normal", norm); if (on) { b.AddThemeStyleboxOverride("hover", norm); b.AddThemeStyleboxOverride("pressed", norm); }
            b.AddThemeColorOverride("font_color", on ? UiTheme.Highlight : UiTheme.Dim);
            row.AddChild(b);
        }
    }
    /// <summary>Opens a main menu by its menu-bar id (data/ui_theme.json nav.tabs), in place of the open window.</summary>
    public void OpenNav(string id)
    {
        switch (id)
        {
            case "pack": OpenPack(); break;
            case "char": OpenCharacterPanel(); break;
            case "skills": OpenSkills(); break;
            case "attacks": OpenAttacks(null); break;
            case "tree": OpenTree(); break;
            case "mods": OpenMods(); break;
            case "pets": OpenPets(null); break;
            case "craft": OpenCraftNav(); break;   // UiStations.cs
            case "journal": OpenJournal(); break;
            case "map": OpenMap(); break;
        }
    }

    // ---------------------------------------------------------------- panel frame
    /// <summary>Slim left column over a darkened, desaturated live world (pause menu). Returns the column's content box.</summary>
    VBoxContainer FrameSlim(string name, Action rebuild)
    {
        bool again = _panelName == name && _panel != null;   // a rebuild of the open window (after a click): no open animation, scroll kept
        NoteBack(name); _scrapMode = false; RememberFocus(); CloseNoUnpause(); _panelName = name; _rebuild = rebuild; Sfx.UiPanel(name); _focusPending = true; Callable.From(PadFocus).CallDeferred(); _padTabs.Clear();
        var root = new Control { MouseFilter = Control.MouseFilterEnum.Stop, Theme = MakeTheme() }; root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var sh = new Shader { Code = "shader_type canvas_item;\nuniform sampler2D screen_tex : hint_screen_texture, filter_linear_mipmap;\nvoid fragment() {\n vec3 c = textureLod(screen_tex, SCREEN_UV, 0.0).rgb;\n float g = dot(c, vec3(0.299, 0.587, 0.114));\n c = mix(c, vec3(g), 0.6) * 0.65;\n COLOR = vec4(c, 1.0);\n}\n" };
        var dim = new ColorRect { Color = Colors.White, Material = new ShaderMaterial { Shader = sh }, MouseFilter = Control.MouseFilterEnum.Ignore }; dim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect); root.AddChild(dim);
        const float W = 360;
        var pc = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Stop, AnchorBottom = 1, OffsetRight = W };
        pc.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(0f, 0f, 0f, .72f), BorderColor = UiTheme.AccentSoft, BorderWidthRight = 1, ContentMarginLeft = 34, ContentMarginRight = 26, ContentMarginTop = 28, ContentMarginBottom = 26 });
        root.AddChild(pc);
        // soft right-edge fade
        var gr = new Gradient { Colors = new[] { new Color(0f, 0f, 0f, .5f), new Color(0f, 0f, 0f, 0f) } };
        var fade = new TextureRect { Texture = new GradientTexture2D { Gradient = gr, FillFrom = new Vector2(0, 0), FillTo = new Vector2(1, 0), Width = 64, Height = 4 }, StretchMode = TextureRect.StretchModeEnum.Scale, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore, AnchorBottom = 1, OffsetLeft = W, OffsetRight = W + 64 };
        root.AddChild(fade);
        var v = new VBoxContainer(); v.AddThemeConstantOverride("separation", 2); pc.AddChild(v);
        AddChild(root); _panel = root; KeepScroll(root, name);
        if (!again) { root.Modulate = new Color(1, 1, 1, 0); root.CreateTween().TweenProperty(root, "modulate:a", 1f, UiTheme.OpenTime); }
        GetTree().Paused = !Net.Active; Input.MouseMode = Input.MouseModeEnum.Visible;
        return v;
    }

    /// <summary>Settings > Interface > Menu size: scales a window's root (UiScale.FitRoot) and returns its room (the screen / the scale).
    /// At 100% the root stays a plain full-screen Control and this is just the visible screen size.</summary>
    Vector2 MenuArea(Control root)
    {
        var scr = GetViewport().GetVisibleRect().Size; float k = UiScale.Menu;
        if (k != 1f || root.Scale != Vector2.One) UiScale.FitRoot(root, scr, k);
        return scr / k;
    }

    VBoxContainer Frame(string name, string title, Vector2 size, Action rebuild)
    {
        if (name != "pack") _scrapMode = false;   // Disassemble stays on only while you stay in the pack
        bool again = _panelName == name && _panel != null;   // a rebuild of the open window (after a click): no open animation, scroll and focus kept
        var navTab = InGame ? UiTheme.NavOf(name) : null;   // a main menu: the shared menu bar under its title, and (nav.uniform) the shared size
        if (navTab != null && UiTheme.NavUniform) size = UiTheme.NavSize;
        NoteBack(name); RememberFocus(); CloseNoUnpause(); _panelName = name; _rebuild = rebuild; Sfx.UiPanel(name); _focusPending = true; Callable.From(PadFocus).CallDeferred(); _padTabs.Clear();   // controller: focus the first button (or the one focused before a rebuild); LB / RB tab rows register again
        var root = new Control { MouseFilter = Control.MouseFilterEnum.Stop, Theme = MakeTheme() }; root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        bool create = name == "title" && title.StartsWith("NEW HERO"), cine = name == "dialog";
        bool left = name == "title" && (title == "TWIN REALMS" || create);   // title screen: narrow translucent panel on the left, 3D backdrop visible on the right
        if (name == "title" && !left) root.AddChild(new ColorRect { Color = new Color(.005f, .02f, .05f, 0.85f), MouseFilter = Control.MouseFilterEnum.Ignore, AnchorRight = 1, AnchorBottom = 1 });
        if (!left && !cine) { var bd = new TechBackdrop(); bd.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect); root.AddChild(bd); }
        bool slim = !left && !cine;   // F-41: ordinary windows use the compact UiTheme spacing; the title column and the dialogue box keep their roomy look
        int padX = slim ? UiTheme.PadX : 22, padY = slim ? UiTheme.PadY : 14, gap = slim ? UiTheme.Gap : 8;
        var pc = new TechPanel(); var ps = UiTheme.Box(left ? UiTheme.Panel with { A = 0.72f } : UiTheme.Panel, UiTheme.AccentSoft, 1, padX, padY, UiTheme.GlowSize); pc.AddThemeStyleboxOverride("panel", ps);
        var vp = MenuArea(root); // never ask for more than the window has (Settings > Interface > Menu size: the root is scaled, its room is the screen / scale)
        if (UiScale.Menu != 1f) { Action fit = () => MenuArea(root); GetViewport().SizeChanged += fit; root.TreeExiting += () => GetViewport().SizeChanged -= fit; }
        if (left)
        {
            pc.CustomMinimumSize = new Vector2(Mathf.Min(create ? 460 : 620, vp.X - 80), 0);
            pc.AnchorLeft = 0; pc.AnchorRight = 0; pc.AnchorTop = 0; pc.AnchorBottom = 1;
            pc.OffsetLeft = 40; pc.OffsetRight = 40 + pc.CustomMinimumSize.X; pc.OffsetTop = 24; pc.OffsetBottom = -24;
            root.AddChild(pc);
        }
        else if (cine)
        {
            // cinematic dialogue: dark parchment box bottom-centre, world visible above
            ps.BgColor = new Color(0f, 0f, 0f, .74f);
            Vector2 CineSize() { var s = MenuArea(root); return new Vector2(Mathf.Min(904, s.X - 48), Mathf.Min(200, s.Y - 48)); }
            void Place() { var cs = CineSize(); pc.CustomMinimumSize = cs; pc.AnchorLeft = .5f; pc.AnchorRight = .5f; pc.AnchorTop = 1; pc.AnchorBottom = 1; pc.OffsetLeft = -cs.X / 2; pc.OffsetRight = cs.X / 2; pc.OffsetTop = -cs.Y - 36; pc.OffsetBottom = -36; pc.GrowVertical = Control.GrowDirection.Begin; }
            Place(); root.AddChild(pc);
            Action onSz = Place; GetViewport().SizeChanged += onSz; root.TreeExiting += () => GetViewport().SizeChanged -= onSz;
        }
        else
        {
            // clamp to the visible viewport minus UiTheme.ScreenMargin each side, centred; re-clamp on resize
            void Clamp() { var s = MenuArea(root); const float sm = UiTheme.ScreenMargin * 2; var m = new Vector2(Mathf.Min(size.X, s.X - sm), Mathf.Min(size.Y, s.Y - sm)); pc.CustomMinimumSize = m; pc.AnchorLeft = .5f; pc.AnchorRight = .5f; pc.AnchorTop = .5f; pc.AnchorBottom = .5f; pc.OffsetLeft = -m.X / 2; pc.OffsetRight = m.X / 2; pc.OffsetTop = -m.Y / 2; pc.OffsetBottom = m.Y / 2; }   // centred: offsets are half the size each way
            Clamp(); pc.GrowHorizontal = Control.GrowDirection.Both; pc.GrowVertical = Control.GrowDirection.Both; root.AddChild(pc);
            Action onSz = Clamp; GetViewport().SizeChanged += onSz; root.TreeExiting += () => GetViewport().SizeChanged -= onSz;
            // content wider/taller than the requested size (e.g. the pack's tab row) makes the panel grow one way from stale offsets: re-centre on the real size
            void Recentre() { if (!GodotObject.IsInstanceValid(pc)) return; var sz = pc.Size; float l = -sz.X / 2, t2 = -sz.Y / 2; if (Mathf.Abs(pc.OffsetLeft - l) > .5f || Mathf.Abs(pc.OffsetTop - t2) > .5f) { pc.OffsetLeft = l; pc.OffsetRight = l + sz.X; pc.OffsetTop = t2; pc.OffsetBottom = t2 + sz.Y; } }
            pc.Resized += () => Callable.From(Recentre).CallDeferred();
        }
        var v = new VBoxContainer(); v.AddThemeConstantOverride("separation", gap); pc.AddChild(v);
        var hb = new HBoxContainer(); v.AddChild(hb);
        if (slim) hb.AddChild(new Control { CustomMinimumSize = new Vector2(6, 0), MouseFilter = Control.MouseFilterEnum.Ignore });   // room for the panel's diamond marker, which the wider padding used to give
        var t = Lbl(title.ToUpper(), slim ? UiTheme.TitleSize : 24, UiTheme.Title, hb); t.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        t.AddThemeColorOverride("font_outline_color", new Color(0f, 0f, 0f, .85f)); t.AddThemeConstantOverride("outline_size", 6);
        if (left)
        {
            t.AddThemeFontSizeOverride("font_size", 44); t.AddThemeColorOverride("font_color", new Color(.96f, .96f, .95f)); t.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, .8f));
            t.AddThemeFontOverride("font", new FontVariation { BaseFont = ThemeDB.FallbackFont, SpacingGlyph = 6 });
        }
        if (create) t.AddThemeFontSizeOverride("font_size", 26);
        if (cine) { t.AddThemeFontSizeOverride("font_size", 20); t.AddThemeColorOverride("font_color", Gold); t.AddThemeColorOverride("font_outline_color", new Color(.08f, .04f, .02f)); t.AddThemeFontOverride("font", new FontVariation { BaseFont = ThemeDB.FallbackFont, SpacingGlyph = 3 }); }
        _titleRow = hb; _titleLabel = t;   // windows can add to their title row (TitleExtra)
        if (name != "title") { var cb = Btn("X", Close, slim); cb.CustomMinimumSize = slim ? new Vector2(UiTheme.CloseW, UiTheme.CloseH) : new Vector2(38, 34); cb.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter; hb.AddChild(cb); }
        // decoration overlay sized to the panel; the header rule sits just under the title row
        pc.Resized += () => { pc.HeaderY = padY + hb.Size.Y + (slim ? gap / 2f : 5); pc.PivotOffset = pc.Size / 2; pc.QueueRedraw(); };
        AddChild(root); _panel = root; KeepScroll(root, name);   // every scroll box of a rebuilt window goes back to where it was (below)
        // system-window pop: fade in and grow from the centre (only when the window opens, not on the rebuild after every click)
        if (!again)
        {
            root.Modulate = new Color(1, 1, 1, 0); pc.PivotOffset = pc.Size / 2; pc.Scale = new Vector2(1f, 0.92f);
            var tw = root.CreateTween().SetParallel(); tw.TweenProperty(root, "modulate:a", 1f, UiTheme.OpenTime); tw.TweenProperty(pc, "scale", Vector2.One, UiTheme.OpenTime).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        }
        if (name != "title") { GetTree().Paused = !Net.Active; /* a shared world never pauses */ Input.MouseMode = Input.MouseModeEnum.Visible; }
        if (left || cine) return v;
        if (navTab != null) NavBar(v, navTab.Id);   // pinned above the scrolling body like the title row
        // RULE (user, 2026-11-25): a window never stretches. CustomMinimumSize is only a minimum and a PanelContainer grows to its
        // content, so long skill lists / descriptions pushed windows off screen. The body lives in a ScrollContainer (its min size
        // does not follow its content): the window stays at the requested size (clamped to the screen) and extra content scrolls.
        // The title row stays pinned above it. Rebuilds of the same window (after a click) keep the scroll position (KeepScroll).
        var sc = new ScrollContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Auto, VerticalScrollMode = ScrollContainer.ScrollMode.Auto, FollowFocus = true };
        v.AddChild(sc);
        var body = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", gap); sc.AddChild(body);
        return body;
    }
    HBoxContainer? _titleRow; Label? _titleLabel;
    /// <summary>Puts a control into the open window's title row, between the title and the X (mockup 2026-12-07: gold and hero info
    /// sit in the header of the Pack and Character windows). The title then takes only its own width; a spacer before the X keeps it right.</summary>
    T TitleExtra<T>(T c, bool right = false) where T : Control
    {
        if (_titleRow == null || !GodotObject.IsInstanceValid(_titleRow)) return c;
        if (_titleLabel != null && GodotObject.IsInstanceValid(_titleLabel) && _titleLabel.SizeFlagsHorizontal == Control.SizeFlags.ExpandFill)
        {
            _titleLabel.SizeFlagsHorizontal = Control.SizeFlags.Fill;
            var sp = new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore, Name = "TitleSpace" };
            _titleRow.AddChild(sp); _titleRow.MoveChild(sp, _titleLabel.GetIndex() + 1);
        }
        _titleRow.AddChild(c);
        var space = _titleRow.GetNodeOrNull("TitleSpace"); int x = _titleRow.GetChildCount() - 1;   // the X is the last child before this one
        if (right) _titleRow.MoveChild(c, x - 1);
        else if (space != null) _titleRow.MoveChild(c, space.GetIndex());
        c.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter; return c;
    }
    // leaving the menus turns Disassemble back off; a window opened again later starts at the top
    public void Close() { Sfx.UiClosed(); _back.Clear(); _confirmQuit = false; _confirmUnstuck = false; _scrapMode = false; CloseNoUnpause(); _keptScroll = null; if (InGame) { GetTree().Paused = false; Input.MouseMode = Input.MouseModeEnum.Captured; } }
    void CloseNoUnpause() { HideTip(); SaveScroll(); if (_panel != null) { _panel.QueueFree(); _panel = null; _panelName = ""; _rebuild = null; } }

    // ---------------------------------------------------------------- scroll positions across rebuilds
    // Almost every window rebuilds itself completely after a click (and whenever the game data changes: Game.Changed > _rebuild), so
    // every ScrollContainer in it was new and started at the top: the list jumped back up under the mouse. Now SaveScroll notes the
    // offsets of all scroll boxes of the closing window (in tree order) and KeepScroll puts them back on the rebuilt one: the same
    // window, the same tab (the LB / RB tab row, the settings page). The offset is applied again whenever the content's size settles
    // (a rebuild lays out over a frame or two) until the player scrolls that box. Controller focus comes back the same way (UiPad.cs).
    List<Vector2I>? _keptScroll; string _keptScrollSig = "", _panelSig = ""; int _scrollPending;
    /// <summary>Which window and page is shown: taken once the window is filled (its tab row registered), so a tab switch starts at the top.</summary>
    string ScrollSig(string name) => name + "|" + _padTabs.FindIndex(t => t.on) + "|" + (name == "settings" ? _setTab : "");
    static void ScrollBoxes(Node n, List<ScrollContainer> list)
    {
        foreach (var ch in n.GetChildren()) { if (ch is ScrollContainer s) list.Add(s); ScrollBoxes(ch, list); }
    }
    void SaveScroll()
    {
        if (_panel == null || !GodotObject.IsInstanceValid(_panel)) return;
        string sig = _panelSig != "" ? _panelSig : ScrollSig(_panelName);
        if (_scrollPending > 0 && _keptScroll != null && _keptScrollSig.StartsWith(_panelName + "|")) return;   // rebuilt twice before the first rebuild got its offsets back: keep those
        var l = new List<ScrollContainer>(); ScrollBoxes(_panel, l);
        _keptScroll = new List<Vector2I>(l.Count); _keptScrollSig = sig;
        foreach (var s in l)
        {   // a box still waiting for its old offset (content not laid out yet) reports the wanted one, not its clamped value
            var want = s.HasMeta("keep_scroll") ? (Vector2I)s.GetMeta("keep_scroll") : new Vector2I(-1, -1);
            _keptScroll.Add(new Vector2I(want.X >= 0 ? want.X : s.ScrollHorizontal, want.Y >= 0 ? want.Y : s.ScrollVertical));
        }
    }
    void KeepScroll(Control root, string name)
    {
        _panelSig = "";
        var vals = _keptScroll; string sig = _keptScrollSig; _scrollPending++;
        Callable.From(() =>
        {   // after the caller has filled the window (and registered its tabs)
            _scrollPending = Math.Max(0, _scrollPending - 1);
            if (!GodotObject.IsInstanceValid(root) || root != _panel) return;
            _panelSig = ScrollSig(name);
            if (vals == null || _panelSig != sig) return;
            var l = new List<ScrollContainer>(); ScrollBoxes(root, l);
            for (int i = 0; i < l.Count && i < vals.Count; i++) HoldScroll(l[i], vals[i]);
        }).CallDeferred();
    }
    /// <summary>Scrolls sc to want (x, y) now and again each time its range changes, until the player scrolls it themselves.</summary>
    public static void HoldScroll(ScrollContainer sc, Vector2I want)
    {
        if (want.X <= 0 && want.Y <= 0) return;
        var vb = sc.GetVScrollBar(); var hb = sc.GetHScrollBar();
        int wx = want.X > 0 ? want.X : -1, wy = want.Y > 0 ? want.Y : -1;
        void Meta() { if (!GodotObject.IsInstanceValid(sc)) return; if (wx < 0 && wy < 0) { if (sc.HasMeta("keep_scroll")) sc.RemoveMeta("keep_scroll"); } else sc.SetMeta("keep_scroll", new Vector2I(wx, wy)); }
        void Apply() { if (!GodotObject.IsInstanceValid(sc)) return; if (wy >= 0) sc.ScrollVertical = wy; if (wx >= 0) sc.ScrollHorizontal = wx; }
        vb.Changed += Apply; hb.Changed += Apply;
        // the player (or controller focus) moved it somewhere the range allowed us to be: stop holding that axis
        vb.ValueChanged += v => { if (wy >= 0 && Mathf.Abs((float)v - wy) > 1 && vb.MaxValue - vb.Page >= wy) { wy = -1; Meta(); } };
        hb.ValueChanged += v => { if (wx >= 0 && Mathf.Abs((float)v - wx) > 1 && hb.MaxValue - hb.Page >= wx) { wx = -1; Meta(); } };
        Meta(); Apply();
    }

    static Button Btn(string t, Action a, bool small = false)
    {
        var b = new Button { Text = t, FocusMode = Control.FocusModeEnum.None }; if (small) b.AddThemeFontSizeOverride("font_size", 14);
        b.MouseEntered += Sfx.UiHover; b.Pressed += () => { Sfx.Play("click"); a(); }; return b;
    }
    Label Row(Node parent, string t, Color? c = null, int size = 16) { var l = Lbl(t, size, c ?? Colors.White, parent); l.AutowrapMode = TextServer.AutowrapMode.WordSmart; return l; }
    ScrollContainer Scroll(Node parent, float h) { var s = new ScrollContainer { CustomMinimumSize = new Vector2(0, h), SizeFlagsVertical = Control.SizeFlags.ExpandFill }; parent.AddChild(s); var v = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; s.AddChild(v); return s; }
    static VBoxContainer Inner(ScrollContainer s) => (VBoxContainer)s.GetChild(0);

    // ---------------------------------------------------------------- dialogue
    public static void OpenDialogue(Npc n) => I?.Talk(n);
    void Talk(Npc n)
    {
        if (n.Role == "arrest") { Crime.Confront(); return; }
        var nr = NpcDb.Get(n.Id);   // F-27/F-28: its record (personality, memory); null for NPCs outside data/npcs.json
        _shopNpc = nr != null ? n.Id : ""; _shopName = n.NpcName;
        if (nr == null)
        {
            if (n.Role == "shop") { OpenShop("buy"); return; }
            if (n.Role == "smith") { OpenSmith(); return; }
            if (n.Role == "valor") { OpenValor("gacha"); return; }
        }
        var v = Frame("dialog", n.NpcName, new Vector2(900, 220), () => { });
        var d = Game.D; int k = 0;
        // F-28: the opening line comes from what the NPC remembers of the hero; below it, the standing with it and its town
        string own = Story.NpcLine(n.Id) is { Length: > 0 } sl ? sl : n.NextLine();   // F-31: a quest can change what an NPC has to say
        string hello = nr != null ? NpcMemory.Greet(nr, n.Role == "arena" ? "" : own) : own;
        bool refuses = nr != null && NpcMemory.Refuses(nr);
        if (n.Role == "arena" && !refuses) hello = (nr != null ? hello + " " : "") + $"Welcome to the Crimson Arena. Best wave: {d.BestWave}. Best duel streak: {d.BestDuel}. Waves pay valor (first at wave {Valor.NextMilestone(0)}), spent with Sera in Oakhaven; leave by the gate whenever you like.";
        Row(v, hello, Parch, 18);
        if (nr != null) Row(v, NpcMemory.Summary(nr), Dim, 13);
        if (refuses)
        {   // hated: no quests, trade or services until the standing is mended (gifts still work)
            DlgOpt(v, ++k, "Offer a gift", () => GiftPick(n, nr!));
            DlgOpt(v, ++k, "Farewell", Close);
            return;
        }
        if (n.Role == "shop") DlgOpt(v, ++k, "Show me your wares", () => OpenShop("buy"));
        if (n.Role == "smith") DlgOpt(v, ++k, "I need some smithing done", OpenSmith);
        if (n.Role == "valor") DlgOpt(v, ++k, "Spend valor", () => OpenValor("gacha"));
        foreach (var id in n.QuestIds)
        {
            var q = Quests.ById(id); if (q == null) continue; var s = Game.Q(id);
            if (s.S == 2) DlgOpt(v, ++k, "Report: " + q.Name, () => Say(n, q.Done, ("Claim reward", () => { Quests.Reward(q); NpcMemory.QuestDone(n.Id); Talk(n); })));
            else if (s.S == 1) DlgOpt(v, ++k, q.Name + " (in progress)", () => Say(n, q.Goal + (q.Need > 1 ? $" ({s.N}/{q.Need})" : "") + ".", ("Back", () => Talk(n))));
            else if (Quests.Available(q)) DlgOpt(v, ++k, "Quest: " + q.Name + (q.Lvl > 0 ? $" (lvl {q.Lvl}+)" : ""), () => Say(n, q.Offer, ("Accept", () => { Quests.Accept(q); Close(); }), ("Not now", () => Talk(n))));
        }
        foreach (var (label, sq, talk) in Story.For(n.Id))
        {   // F-31: story quests (data/story.json): the ones this NPC offers and the conversations of active ones
            var q2 = sq; var t2 = talk;
            if (t2 == null) DlgOpt(v, ++k, label, () => Say(n, Story.Fill(q2.Offer), ("Accept", () => { Story.Accept(q2); Close(); }), ("Not now", () => Talk(n))));
            else DlgOpt(v, ++k, label, () => StoryTalk(n, q2, t2));
        }
        if (n.Role == "arena")
        {
            DlgOpt(v, ++k, "Wave Survival", () => { Close(); Arenas.Start("waves"); });
            DlgOpt(v, ++k, "Shadow Duel (fight your own double)", () => { Close(); Arenas.Start("duel"); });
            if (!Arenas.Active) DlgOpt(v, ++k, $"Soul Duels (your pets against the Duelists of the Pit; next: {DuelDb.RankTitle(d.DuelRank)})", () => { if (d.Pets.Count == 0) Say(n, "No bound souls? Catch a monster in a Soul Cube first, then come back.", ("Back", () => Talk(n))); else OpenSoulTeam(); });
        }
        if (n.Role == "pettrader")
        {
            DlgOpt(v, ++k, "Trade a pet", () => { PetTrade.StartNpc(); OpenPetTrade(); });
        }
        if (n.Role == "auctioneer")
        {   // F-37: the auction house (UiAuction.cs)
            DlgOpt(v, ++k, "Show me the auction house", () => OpenAuction("browse"));
            DlgOpt(v, ++k, "I have something to sell", () => OpenAuction("sell"));
            DlgOpt(v, ++k, "Is anything waiting for me?", () => OpenAuction("collect"));
        }
        if (nr != null)
        {   // F-27: the role's own options and a word about themselves (data/npcs.json personality); F-28: gifts and insults are remembered
            if (n.Role == "talk" && NpcDb.Trades(nr)) DlgOpt(v, ++k, "Show me your wares", () => OpenShop("buy"));
            if (n.Role == "talk" && NpcDb.Smiths(nr)) DlgOpt(v, ++k, "I need some smithing done", OpenSmith);
            DlgOpt(v, ++k, "Tell me about yourself", () => Say(n, NpcDb.About(nr), ("Back", () => Talk(n))));
            DlgOpt(v, ++k, "Offer a gift", () => GiftPick(n, nr));
            DlgOpt(v, ++k, "Insult them", () => Say(n, NpcMemory.Insult(nr), ("Leave", Close)));
        }
        TavernOpts(v, ref k, n);   // A-33: the tavern's maids: menu, tip, song request (Tavern.cs)
        DlgOpt(v, ++k, "Farewell", Close);
    }
    /// <summary>F-32: the watch has stopped the hero: pay the fine, resist or run (Crime.cs).</summary>
    public void Arrest(string town, int bounty, string say)
    {
        var v = Frame("dialog", "Town Guard of " + town, new Vector2(900, 240), () => { }); var d = Game.D; int k = 0;
        Row(v, say, Parch, 18); Row(v, $"You carry {d.Gold} gold.", Dim, 13);
        if (d.Gold >= bounty) DlgOpt(v, ++k, $"Pay the fine ({bounty} gold)", () => { Crime.Pay(); Close(); });
        else DlgOpt(v, ++k, "I cannot pay. (they take all your gold and throw you out of town)", () => { Crime.Pay(); Close(); });
        DlgOpt(v, ++k, "Resist arrest (fight the guards; the bounty grows)", () => { Close(); if (Player.Instance is { } p) Crime.Resist(p); });
        DlgOpt(v, ++k, "Run for it", () => { Close(); Crime.Run(); });
    }
    /// <summary>Dev captures: this NPC's first quest conversation, opened directly.</summary>
    public static void DevStoryTalk(Npc n) { foreach (var (_, q, t) in Story.For(n.Id)) if (t != null && I != null) { I.StoryTalk(n, q, t); return; } }
    /// <summary>F-31: a quest conversation: what the NPC says, the choices open to this hero, and (greyed) the ones that need something more.</summary>
    void StoryTalk(Npc n, Story.Quest q, Story.Talk t)
    {
        var v = Frame("dialog", n.NpcName, new Vector2(900, 300), () => { }); Row(v, Story.Fill(t.Say), Parch, 18); int k = 0;
        for (int i = 0; i < t.Choices.Count; i++)
        {
            int ci = i; var c = t.Choices[i];
            if (!Story.Cond(c.If, out string why)) { Row(v, $"      {c.Text}   (needs {why})", Dim, 15); continue; }
            DlgOpt(v, ++k, c.Text, () => { string reply = Story.Pick(q, t, ci); if (reply != "") Say(n, Story.Fill(reply), ("Farewell", Close)); else Close(); });
        }
        if (t.Choices.Count == 0) DlgOpt(v, ++k, "Continue", () => { Story.Pick(q, t, -1); Close(); });
        DlgOpt(v, ++k, "Not now", () => Talk(n));
    }
    /// <summary>F-28: pick one pack material to hand to the NPC (one gift per NPC per game day); what it thinks of it is remembered.</summary>
    void GiftPick(Npc n, NpcRec nr)
    {
        var d = Game.D; var mats = d.Mats.Where(kv => kv.Value > 0).OrderBy(kv => GatherDb.Mat(kv.Key).Name).ToList();
        if (!NpcMemory.CanGift(nr)) { Say(n, NpcMemory.Gift(nr, mats.Count > 0 ? mats[0].Key : ""), ("Back", () => Talk(n))); return; }
        if (mats.Count == 0) { Say(n, "(You have nothing in your pack to give. Gathered materials, fish and cooked food can be gifts.)", ("Back", () => Talk(n))); return; }
        var v = Frame("dialog", n.NpcName, new Vector2(900, 420), () => { });
        Row(v, $"What will you give {nr.Name}? (one gift a day; they remember what they are given)", Parch, 17);
        var sc = Scroll(v, 280); sc.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled; var list = Inner(sc); int k = 0;
        foreach (var kv in mats) { string id = kv.Key; DlgOpt(list, ++k, $"{GatherDb.Mat(id).Name}  (have {kv.Value})", () => Say(n, NpcMemory.Gift(nr, id), ("Back", () => Talk(n)))); }
        DlgOpt(v, 0, "Never mind", () => Talk(n));
    }
    void Say(Npc n, string text, params (string, Action)[] opts)
    {
        var v = Frame("dialog", n.NpcName, new Vector2(900, 220), () => { }); Row(v, text, Parch, 18); int k = 0;
        foreach (var (l, a) in opts) DlgOpt(v, ++k, l, a);
    }
    /// <summary>Numbered dialogue response: text row that gets a gold marker and gold text on hover.</summary>
    void DlgOpt(Node parent, int num, string text, Action a)
    {
        var b = new Button { Text = $"{num}.  {text}", Flat = true, Alignment = HorizontalAlignment.Left, FocusMode = Control.FocusModeEnum.None, MouseDefaultCursorShape = Control.CursorShape.PointingHand };
        b.AddThemeFontSizeOverride("font_size", 17);
        foreach (var s in new[] { "normal", "hover", "pressed", "focus", "disabled" }) b.AddThemeStyleboxOverride(s, new StyleBoxEmpty());
        b.AddThemeColorOverride("font_color", Parch with { A = .85f }); b.AddThemeColorOverride("font_hover_color", Gold); b.AddThemeColorOverride("font_pressed_color", Gold);
        string plain = b.Text;
        b.MouseEntered += () => b.Text = "▸ " + plain; b.MouseExited += () => b.Text = plain;
        b.Pressed += () => { Sfx.Play("click"); a(); };
        parent.AddChild(b);
    }
    /// <summary>Flat text row with a gold marker when selected (character creation lists).</summary>
    Button PickRow(Node parent, string text, bool sel, Action a, int size = 18)
    {
        var b = new Button { Text = (sel ? "◆  " : "     ") + text, Flat = true, Alignment = HorizontalAlignment.Left, FocusMode = Control.FocusModeEnum.None, MouseDefaultCursorShape = Control.CursorShape.PointingHand };
        b.AddThemeFontSizeOverride("font_size", size);
        foreach (var s in new[] { "normal", "hover", "pressed", "focus", "disabled" }) b.AddThemeStyleboxOverride(s, new StyleBoxEmpty());
        var c = sel ? new Color(1f, .96f, .82f) : Parch with { A = .6f };
        b.AddThemeColorOverride("font_color", c); b.AddThemeColorOverride("font_hover_color", sel ? c : Gold); b.AddThemeColorOverride("font_pressed_color", Gold);
        if (sel) b.AddThemeColorOverride("icon_normal_color", Gold);
        b.Pressed += () => { Sfx.Play("click"); a(); };
        parent.AddChild(b); return b;
    }

    /// <summary>An item as a shop row: its icon in a rarity frame, its name and stats, a button; hovering compares it with what you wear.</summary>
    void ItemRow(Node parent, Item it, string btn, Action? a, bool ok = true)
    {
        var d = Game.D; var h = new HBoxContainer(); h.AddThemeConstantOverride("separation", 8); var card = CardBox(parent); card.AddChild(h); Tag(card, it.Describe(), ok);   // (UiCats.cs)
        var cell = new ItemSlot { Item = it, CustomMinimumSize = new Vector2(40, 40) }; h.AddChild(cell);
        cell.Hover += on => ShowTip(on ? it : null, cell, d.Eq.GetValueOrDefault(it.Slot));
        var l = Lbl(it.Describe(), UiTheme.Body, it.Color, h); l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.VerticalAlignment = VerticalAlignment.Center;
        if (a != null) { var b = Btn(btn, () => { HideTip(); a(); }, true); PriceStyle(b, ok); h.AddChild(b); }
    }
    /// <summary>Gold-underlined text tabs; the current one is gold with an underline.</summary>
    void Tabs(Node parent, string cur, params (string id, string label, Action open)[] tabs)
    {
        PadTabs(tabs.Select(t => (t.open, t.id == cur)));   // LB / RB switch them (UiPad.cs)
        foreach (var (id, label, open) in tabs)
        {
            var b = Btn(label, open); bool on = id == cur; b.AddThemeFontSizeOverride("font_size", UiTheme.TabSize);
            StyleBoxFlat Sb(Color ul, int w) => new() { BgColor = new Color(0, 0, 0, 0), BorderColor = ul, BorderWidthBottom = w, ContentMarginLeft = 10, ContentMarginRight = 10, ContentMarginTop = 2, ContentMarginBottom = 3 };
            var line = on ? Sb(Gold, 2) : Sb(new Color(0, 0, 0, 0), 2);
            foreach (var s in new[] { "normal", "pressed", "focus", "disabled" }) b.AddThemeStyleboxOverride(s, line);
            b.AddThemeStyleboxOverride("hover", Sb(Gold with { A = .5f }, 2));
            var col = on ? Gold : Parch; b.AddThemeColorOverride("font_color", col); b.AddThemeColorOverride("font_pressed_color", col); b.AddThemeColorOverride("font_hover_color", Gold.Lightened(.2f));
            parent.AddChild(b);
        }
    }

    static readonly Color Muted = new(.72f, .34f, .30f), Parch = new(.90f, .90f, .88f);   // (2026-12-07 Skyrim look: was parchment .89 .83 .70)
    /// <summary>Framed list row / card with a hover highlight. Returns the box to fill.</summary>
    PanelContainer CardBox(Node parent, bool selected = false)
    {
        var pc = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Pass, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        StyleBoxFlat Sb(float a, Color b) => new() { BgColor = new Color(.05f, .045f, .04f, a), BorderColor = b, BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1, ContentMarginLeft = UiTheme.CardPadX, ContentMarginRight = UiTheme.CardPadX, ContentMarginTop = UiTheme.CardPadY, ContentMarginBottom = UiTheme.CardPadY, CornerRadiusTopLeft = 2, CornerRadiusTopRight = 2, CornerRadiusBottomLeft = 2, CornerRadiusBottomRight = 2 };
        var norm = Sb(.7f, selected ? Gold : Line with { A = .5f }); var hov = Sb(.9f, Gold);
        pc.AddThemeStyleboxOverride("panel", norm);
        pc.MouseEntered += () => pc.AddThemeStyleboxOverride("panel", hov); pc.MouseExited += () => pc.AddThemeStyleboxOverride("panel", norm);
        parent.AddChild(pc); return pc;
    }
    /// <summary>Italic-ish dim hint shown instead of blank space.</summary>
    void Empty(Node parent, string t) { var l = Row(parent, t, Dim, 14); l.HorizontalAlignment = HorizontalAlignment.Center; l.CustomMinimumSize = new Vector2(0, 40); l.VerticalAlignment = VerticalAlignment.Center; }
    /// <summary>Price/action button: gold when affordable, muted red when not.</summary>
    static void PriceStyle(Button b, bool ok)
    {
        var c = ok ? UiTheme.Accent : Muted; b.AddThemeColorOverride("font_color", c); b.AddThemeColorOverride("font_hover_color", ok ? c.Lightened(.25f) : c); b.CustomMinimumSize = new Vector2(88, UiTheme.CtlH); b.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter; b.AddThemeFontSizeOverride("font_size", 14);
    }

    /// <param name="pv">an item picture key shown at the start of the row (ItemPreview.cs: "mat:&lt;id&gt;", "pot:hp", "cube:&lt;id&gt;"...); "" = none</param>
    void AddRow(Node parent, string text, Color col, string btn, Action a, bool ok = true, string pv = "")
    {
        var h = new HBoxContainer(); h.AddThemeConstantOverride("separation", 8); var card = CardBox(parent); card.AddChild(h); Tag(card, text, ok); if (pv != "") h.AddChild(PreviewIcon.Make(pv, 34)); var l = Lbl(text, UiTheme.Body, col, h); l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.VerticalAlignment = VerticalAlignment.Center;
        var b = Btn(btn, a, true); PriceStyle(b, ok); h.AddChild(b);
    }

    // ---------------------------------------------------------------- pack
    // grid pack: paper-doll slots on the left, a 7x4 icon grid on the right, a hover tooltip with comparison arrows.
    // Click an item to equip it, right-click to drop it; click an equipped slot to take it off.
    ItemTip? _tip;
    public void OpenPack()
    {
        // Fixed-size window: every zone has a fixed footprint and the grids scroll, so item / material counts never resize or shift it.
        // F-41: one window for the pack: Items | Materials | Gems | Filter (the pickup filter used to be its own window); the help line is a tooltip.
        var d = Game.D; BuilderBox.SweepTools(d, false);   // 2026-12-06: tools are never shown in the pack: they live in the Builder's Box
        // 2026-12-07 (the owner's menu mockup, .devloop/ui_mockup.json): the hero's name, class and level as the title, gold and the how-to
        // in the header; a tall paper doll on the left; Items / Materials / Gems as a column of tabs; Filter, Sort, Disassemble and Scrap
        // commons in a toolbar over a bigger 7 x 4 grid, with the pack count at its right. (Potions, the stat lines, Hold to place and
        // Crafting left the window.)
        var v = Frame("pack", $"{d.Name}   {Classes.Get(d.Class).Name}  ·  Level {d.Level}", new Vector2(PackW, PackH), OpenPack);
        const int Cell = 84, Gap = 6; const float GridW = 7 * Cell + 6 * Gap, GridH = 4 * Cell + 3 * Gap;
        TitleExtra(Lbl($"{d.Gold} G", 16, Gold));
        var how = TitleExtra(Lbl(_scrapMode ? "Disassemble ON" : "[?] How to", 13, _scrapMode ? new Color(1, .7f, .45f) : Dim), true); how.MouseFilter = Control.MouseFilterEnum.Stop; how.MouseDefaultCursorShape = Control.CursorShape.Help;
        how.TooltipText = "Click an item: equip it (with Disassemble on: scrap it)\nRight-click: drop it on the ground\nHover: compare with what you wear\nClick a worn slot: take it off\nGems: drag a gem onto a socket or a worn item (or click a gem, then a socket); click a filled socket to take the gem out\nMaterials: click cooked food to eat it";
        var cols = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill }; cols.AddThemeConstantOverride("separation", 12); v.AddChild(cols);
        // ---- left: the paper doll, the whole height of the window
        var doll = new PaperDoll { CustomMinimumSize = new Vector2(DollW, DollH), SizeFlagsVertical = Control.SizeFlags.ShrinkBegin }; cols.AddChild(doll);
        // slot centres on the 320 x 344 reference layout, scaled to the doll's size
        var dollPos = new Dictionary<string, Vector2> { ["head"] = new(160, 28), ["armor"] = new(160, 136), ["hands"] = new(50, 206), ["feet"] = new(160, 314), ["weapon"] = new(270, 178), ["shield"] = new(50, 134), ["trinket"] = new(270, 106), ["cape"] = new(50, 62) };
        const float Ds = 60;
        foreach (var slot in PlayerStats.Slots)
        {
            var it = d.Eq.GetValueOrDefault(slot); string sl = slot;
            var c0 = PaperDoll.Place(dollPos.GetValueOrDefault(slot, new Vector2(Ds / 2, Ds / 2)), new Vector2(DollW, DollH));   // one scale both ways, centred: the figure keeps its shape
            var pos = new Vector2(Mathf.Clamp(c0.X - Ds / 2, 0, DollW - Ds), Mathf.Clamp(c0.Y - Ds / 2, 0, DollH - Ds));
            var cell = new ItemSlot { Item = it, Empty = slot, CustomMinimumSize = new Vector2(Ds, Ds), Size = new Vector2(Ds, Ds), Position = pos, TooltipText = it == null ? Cap(slot) : "" }; doll.AddChild(cell);
            cell.Hover += on => ShowTip(on ? it : null, cell, null);
            if (it != null) cell.DropGem = key => SocketGem(it, -1, key);   // drop a gem on worn gear: its first empty socket (F-10)
            cell.Clicked += right => { if (it == null) return; if (_packTab == 2 && _gemSel != "" && !right) { SocketGem(it, -1, _gemSel); return; } if (d.Inv.Count >= 28) { Note("Pack is full", new Color(1, .5f, .5f)); return; } d.Eq[sl] = null; d.Inv.Add(it); Sfx.Play("click"); Game.Notify(); OpenPack(); };
        }
        // ---- middle: the tab column
        int kinds = 0; foreach (var kv in d.Mats) if (kv.Value > 0) kinds++;
        var tabs = new VBoxContainer { CustomMinimumSize = new Vector2(PackTabW, 0) }; tabs.AddThemeConstantOverride("separation", 4); cols.AddChild(tabs);
        tabs.AddChild(new Control { CustomMinimumSize = new Vector2(0, UiTheme.CtlH + 6), MouseFilter = Control.MouseFilterEnum.Ignore });   // level with the grid's top, under the toolbar
        foreach (var (label, k) in new[] { ("Items", 0), ($"Materials ({kinds})", 1), ($"Gems ({GemDb.Total(d)})", 2) })
        { int kk = k; var tb = GoldTab(label, () => { if (_packTab == kk) return; _packTab = kk; OpenPack(); }, _packTab == kk); tb.Alignment = HorizontalAlignment.Left; tb.CustomMinimumSize = new Vector2(PackTabW, UiTheme.CtlH + 4); tabs.AddChild(tb); }
        PadTabs(new (Action, bool)[] { (() => { _packTab = 0; OpenPack(); }, _packTab == 0), (() => { _packTab = 1; OpenPack(); }, _packTab == 1), (() => { _packTab = 2; OpenPack(); }, _packTab == 2), (() => { _packTab = 3; OpenPack(); }, _packTab == 3) });
        int tab = _packTab;
        // ---- right: toolbar, then the grid
        var right = new VBoxContainer { CustomMinimumSize = new Vector2(GridW, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; right.AddThemeConstantOverride("separation", 6); cols.AddChild(right);
        var hdr = new HBoxContainer { CustomMinimumSize = new Vector2(0, UiTheme.CtlH) }; hdr.AddThemeConstantOverride("separation", 4); right.AddChild(hdr);
        string filt = d.PickRar > 0 || d.PickSkip.Count > 0 ? $"Pickup filter: {Items.RarityName(d.PickRar)} and better" + (d.PickSkip.Count > 0 ? $", skipping {string.Join(", ", d.PickSkip)}" : "") + (d.PickScrap ? " (the rest is scrapped)" : " (the rest stays on the ground)") : "Pickup filter: everything is picked up";
        var ftab = GoldTab(d.PickRar > 0 || d.PickSkip.Count > 0 ? "Filter (on)" : "Filter", () => { _packTab = _packTab == 3 ? 0 : 3; OpenPack(); }, _packTab == 3); ftab.TooltipText = filt; hdr.AddChild(ftab);
        hdr.AddChild(GoldTab("Sort", () => { d.Inv.Sort((a, b) => b.Rar != a.Rar ? b.Rar.CompareTo(a.Rar) : string.Compare(a.Slot, b.Slot, StringComparison.Ordinal)); Sfx.Play("click"); OpenPack(); }));
        hdr.AddChild(GoldTab("Disassemble", () => { _scrapMode = !_scrapMode; if (_scrapMode) _holdMode = false; OpenPack(); }, _scrapMode));
        hdr.AddChild(GoldTab("Scrap commons", () =>
        {
            int n = 0; var parts = new Dictionary<string, int>();
            foreach (var it in d.Inv.FindAll(x => x.Rar == 0 && x.Set == null && !x.Unique && x.Tool == null)) { GemDb.ReturnAll(d, it); foreach (var (id, c) in LootTables.Scraps(it)) { d.Mats[id] = d.Mats.GetValueOrDefault(id) + c; parts[id] = parts.GetValueOrDefault(id) + c; } d.Inv.Remove(it); n++; }
            if (n > 0) { Note($"Scrapped {n} common items: " + string.Join(", ", parts.Select(kv => $"+{kv.Value} {GatherDb.Mat(kv.Key).Name}")), Dim); Sfx.Play("hit"); }
            Game.Notify(); OpenPack();
        }));
        if (tab == 2) hdr.AddChild(GoldTab("Fuse gems", () => OpenCraft("gems")));   // fusing lives with the gems
        hdr.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore });
        var cap = Lbl($"Pack {d.Inv.Count}/28", 13, d.Inv.Count >= 26 ? new Color(1, .6f, .5f) : Dim, hdr); cap.VerticalAlignment = VerticalAlignment.Center;
        var sc = new ScrollContainer { CustomMinimumSize = new Vector2(GridW + 10, GridH + 2), SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }; right.AddChild(sc);
        var grid = new GridContainer { Columns = 7 }; grid.AddThemeConstantOverride("h_separation", Gap); grid.AddThemeConstantOverride("v_separation", Gap); sc.AddChild(grid);
        // keep the scroll position across the rebuild that follows every click
        int want = _packScroll[tab]; var vbar = sc.GetVScrollBar();
        void Restore() { if (GodotObject.IsInstanceValid(sc) && want > 0) sc.ScrollVertical = want; }
        vbar.Changed += Restore; vbar.ValueChanged += val => { _packScroll[tab] = (int)val; if (Mathf.Abs((float)val - want) > 1 && vbar.MaxValue - vbar.Page >= want) want = -1; };
        Callable.From(Restore).CallDeferred();
        if (tab == 2) { grid.Columns = 1; GemsPane(grid, 56, Gap, GridW); }   // UiGems.cs
        else if (tab == 3) { grid.Columns = 1; PickFilterPane(grid, GridW); }   // UiCraft.cs
        else if (tab == 1)
        {
            foreach (var kv in d.Mats) if (kv.Value > 0)
            {
                var m = GatherDb.Mat(kv.Key); var cell = new ItemSlot { IconId = m.Name, Count = kv.Value, Tint = m.Col, CustomMinimumSize = new Vector2(Cell, Cell), TooltipText = $"{m.Name} x{kv.Value}  ({m.Value}g each)" }; grid.AddChild(cell);
                if (PackHoldCell(cell, kv.Key)) continue;   // furniture and station blocks: click holds it to set down (ItemPlace.cs)
                if (SkillRunes.IsRune(kv.Key)) RunePackCell(cell, kv.Key);   // Skill / Attack Runes: what they do; click opens where they go (UiMods.cs)
                if (Inscriptions.Parse(kv.Key, out var insId, out int insLv)) cell.TooltipText += $"\n{Inscriptions.EffectText(insId, insLv)}\n{(Inscriptions.Get(insId)?.Trigger == true ? "Trigger rune" : "Inscription rune")}: inscribe it on {string.Join(", ", Inscriptions.Get(insId)!.On.Select(o => o == "armor" ? "armour" : o + "s"))} at a Rune Table.";   // what an inscription or trigger rune does (Inscriptions.cs, TriggerRunes.cs)
                if (Cooking.ByFood(kv.Key) is { } food)
                {   // F-24: cooked food is eaten from the pack (click)
                    string fk = kv.Key; cell.TooltipText += $"\nClick: eat ({Cooking.BuffText(food)})";
                    cell.Clicked += _ => { if (Cooking.Eat(fk)) OpenPack(); };
                }
                SteadPackCell(cell, kv.Key);   // A-26: potions are drunk from the pack (UiStations.cs)
            }
            if (kinds == 0) { grid.Columns = 1; var l = Row(grid, $"Nothing gathered yet. Press {Inputs.KeyOf(Inputs.Use)} near herbs, mushrooms, berries, ore, crystals and fallen logs.", Dim, 13); l.CustomMinimumSize = new Vector2(GridW, 0); }
        }
        else for (int i = 0; i < Math.Max(28, (d.Inv.Count + 6) / 7 * 7); i++)
        {
            int k = i; var it = i < d.Inv.Count ? d.Inv[i] : null;
            var cell = new ItemSlot { Item = it, CustomMinimumSize = new Vector2(Cell, Cell) }; grid.AddChild(cell);
            if (it == null) continue;
            cell.Hover += on => ShowTip(on ? it : null, cell, d.Eq.GetValueOrDefault(it.Slot));
            cell.Clicked += rightBtn =>
            {
                HideTip();
                // right-click: drop it on the ground in front of you (a friend can take it, or walk away and back to pick it up again)
                if (rightBtn) { d.Inv.RemoveAt(k); Loot.DropFromPack(it); Game.Notify(); OpenPack(); }
                else if (PackHoldItem(it)) { }   // Hold to place on: hold it to set it down (ItemPlace.cs)
                else if (_scrapMode) { d.Inv.RemoveAt(k); Note($"Scrapped {it.Name}: {LootTables.Disassemble(it)}", Dim); OpenPack(); }
                else Equip(k);
            };
        }

    }
    const float PackW = 1120, PackH = 640, DollW = 320, DollH = 500, PackTabW = 110;   // 2026-12-07 mockup: the full main-menu size with a tall doll (F-41 had 708 x 416, a 260 px doll)
    static int _packTab;                         // 0 = Items, 1 = Materials, 2 = Gems, 3 = Filter; kept across the reopen after every click
    static readonly int[] _packScroll = new int[4];
    static bool _scrapMode;
    /// <summary>Flat gold text tab with an underline (brighter when active or hovered).</summary>
    static Button GoldTab(string t, Action a, bool active = false)
    {
        var b = Btn(t, a, true); b.Flat = true;
        StyleBoxFlat Sb(Color ul) { var s = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0), BorderColor = ul, ContentMarginLeft = 6, ContentMarginRight = 6, ContentMarginTop = 2, ContentMarginBottom = 2 }; s.BorderWidthBottom = 2; return s; }
        var dimU = new Color(GoldC, .35f); var hot = GoldC;
        b.AddThemeStyleboxOverride("normal", Sb(active ? hot : dimU)); b.AddThemeStyleboxOverride("hover", Sb(hot)); b.AddThemeStyleboxOverride("pressed", Sb(hot)); b.AddThemeStyleboxOverride("focus", Sb(hot));
        foreach (var n in new[] { "font_color", "font_hover_color", "font_pressed_color" }) b.AddThemeColorOverride(n, active ? GoldC.Lightened(.25f) : GoldC);
        return b;
    }
    /// <summary>Dim iron silhouette of a standing figure with a faint gold outline; equipment slots are placed over it.</summary>
    sealed partial class PaperDoll : Control
    {
        /// <summary>Reference layout the silhouette is authored in; drawing scales to the real Size.</summary>
        public const float RefW = 320, RefH = 344;
        /// <summary>A point of the reference layout on a doll of this size: one scale for both axes (the smaller), centred.</summary>
        public static Vector2 Place(Vector2 p, Vector2 size) { float k = Mathf.Min(size.X / RefW, size.Y / RefH); return new Vector2((size.X - RefW * k) / 2, (size.Y - RefH * k) / 2) + p * k; }
        public override void _Draw()
        {
            var iron = new Color(.1f, .1f, .11f, .7f); var edge = new Color(1f, 1f, 1f, .3f);
            float sx = Mathf.Min(Size.X / RefW, Size.Y / RefH), sy = sx, cx = Size.X / 2, oy = (Size.Y - RefH * sy) / 2;   // one scale both ways, centred
            Vector2 P(float dx, float y) => new(cx + dx * sx, oy + y * sy);   // dx: offset from the centre line, y: reference height
            void Shape(params Vector2[] p) { DrawColoredPolygon(p, iron); var l = new Vector2[p.Length + 1]; p.CopyTo(l, 0); l[^1] = p[0]; DrawPolyline(l, edge, 1.5f, true); }
            float r = 17 * Mathf.Min(sx, sy);
            DrawCircle(P(0, 80), r, iron); DrawArc(P(0, 80), r, 0, Mathf.Tau, 32, edge, 1.5f, true);
            Shape(P(-12, 94), P(12, 94), P(14, 106), P(-14, 106));   // neck
            Shape(P(-44, 106), P(44, 106), P(34, 200), P(-34, 200));   // torso
            Shape(P(-46, 108), P(-66, 112), P(-80, 210), P(-66, 214), P(-50, 140));   // arms
            Shape(P(46, 108), P(66, 112), P(80, 210), P(66, 214), P(50, 140));
            Shape(P(-34, 200), P(-2, 200), P(-6, 290), P(-26, 290));   // legs
            Shape(P(2, 200), P(34, 200), P(26, 290), P(6, 290));
        }
    }
    void ShowTip(Item? it, Control anchor, Item? worn)
    {
        if (it == null) { HideTip(); return; }
        if (_tip == null || !IsInstanceValid(_tip)) { _tip = new ItemTip(); AddChild(_tip); }
        _tip.Show(it, worn, anchor.GetGlobalRect(), GetViewport().GetVisibleRect().Size);
    }
    void HideTip() { if (_tip != null && IsInstanceValid(_tip)) _tip.Visible = false; HideInfo(); }
    static string Cap(string s) => char.ToUpper(s[0]) + s.Substring(1);
    void Equip(int idx)
    {
        var d = Game.D; var it = d.Inv[idx]; var slot = it.Slot;
        if (PetDb.IsGear(slot)) { OpenPets(null, "gear"); return; }   // pet gear goes on a pet (Pets menu > Gear)
        if (it.Tool != null) { ToolDb.Hold(d, it); OpenPack(); return; }   // a tool stays in the pack and goes on the build hotbar (Tools.cs)
        if (Proficiency.Why(d, it) is { } noProf) { Note($"{noProf}: your class cannot use {it.Name}", new Color(1, .45f, .4f)); Sfx.UiError(); return; }   // class gear proficiency (Proficiency.cs)
        if (DualWield.TryEquipOff(d, idx)) { Sfx.Play("click"); Game.Notify(); OpenPack(); return; }   // A-12: Shift+click a one-handed weapon = off hand (DualWield.cs)
        if (slot == "shield" && d.Weapon?.Two == true) { Note("Your weapon needs both hands", new Color(1, .6f, .5f)); return; }
        var old = d.Eq.GetValueOrDefault(slot); d.Inv.RemoveAt(idx); d.Eq[slot] = it; if (old != null) d.Inv.Add(old);
        if (slot == "weapon" && it.Two && d.Eq.GetValueOrDefault("shield") is Item sh) { d.Eq["shield"] = null; d.Inv.Add(sh); }
        Sfx.Play("click"); Game.Notify(); OpenPack();
    }

    // ---------------------------------------------------------------- character
    public void OpenCharacter() => OpenCharacterPanel();
    const float CharW = 1060, CharH = 636;   // 2026-12-07 mockup (was 1440 x 580)   // (2026-12-06: wider for the attribute preview column and taller for the regen rows, UiAttrs.cs)   // F-41: the Character window's three tabs share one size (was 1120 x 620, and All bonuses a 620 x 600 window of its own)
    /// <summary>What one attribute point gives, measured: the derived stats before and after ten extra points, divided by ten.</summary>
    static string PerPoint(Action<int> add)
    {
        var d = Game.D; float[] S() => new[] { d.MaxHp(), d.MaxMp(), d.MaxSt(), d.WpnDmg(), d.SpellPow() * 100, d.Defense(), d.CritChance() * 100, d.AtkSpeed() * 100 };
        var a = S(); add(10); var b = S(); add(-10);
        string[] names = { "health", "mana", "stamina", "weapon damage", "% spell power", "armor", "% crit chance", "% attack speed" };
        var parts = new List<string>(); for (int i = 0; i < a.Length; i++) { float dv = (b[i] - a[i]) / 10f; if (Mathf.Abs(dv) > .005f) parts.Add($"+{dv:0.##} {names[i]}".Replace(" %", "% ").Replace("%  ", "% ")); }
        return parts.Count > 0 ? "Each point: " + string.Join(", ", parts) : "";
    }
    /// <summary>Attributes a new hero of this race and class starts with (Game.NewGame): 5 each plus the class's and race's bonuses.</summary>
    static (int str, int dex, int vit, int mag) BaseAttributes(PlayerStats d)
    {
        return (AttrRefund.Base(d, "str"), AttrRefund.Base(d, "dex"), AttrRefund.Base(d, "vit"), AttrRefund.Base(d, "mag"));   // (2026-12-06: 5 + class + race + class growth so far)
    }
    void OpenCharacterPanel()
    {
        // F-41: one Character window, three tabs (Attributes | Life skills | All bonuses), all the same size; the point chips sit in
        // the tab row, Reset sits by the attributes and the shortcuts under the hero's summary, so the old second strip is gone.
        // 2026-12-07 (the owner's menu mockup): who you are moved into the header (name, race and class, level with its XP bar, the worn
        // title, kills and valor, the class guide); the body is three columns: attributes (with the unspent points and Reset), the attribute
        // preview, and the derived stats in two narrow columns. Gold and the Skills / Skill tree / Skill runes shortcuts left the window.
        var d = Game.D; var TS = Game.TS; var v = Frame("char", "Character", new Vector2(CharW, CharH), OpenCharacterPanel); HideInfo();
        var gold = UiTheme.Highlight;
        // ---- header: who you are
        var who = new VBoxContainer(); who.AddThemeConstantOverride("separation", -3); TitleExtra(who);
        Lbl(d.Name, 18, UiTheme.Title, who); Lbl($"{Races.Get(d.Race).Name} {Classes.Get(d.Class).Name}", 12, Dim, who);
        TitleExtra(new Control { CustomMinimumSize = new Vector2(18, 0), MouseFilter = Control.MouseFilterEnum.Ignore });
        var lvb = new VBoxContainer { CustomMinimumSize = new Vector2(150, 0) }; lvb.AddThemeConstantOverride("separation", 1); TitleExtra(lvb);
        var lvr = new HBoxContainer(); lvr.AddThemeConstantOverride("separation", 8); lvb.AddChild(lvr);
        Lbl($"Level {d.Level}", 16, gold, lvr); Lbl($"XP {d.Xp} / {d.XpNeed()}", 11, Dim, lvr).VerticalAlignment = VerticalAlignment.Center;
        var xpBar = new ProgressBar { MinValue = 0, MaxValue = Math.Max(1, d.XpNeed()), Value = Math.Min(d.Xp, d.XpNeed()), ShowPercentage = false, CustomMinimumSize = new Vector2(0, 4), MouseFilter = Control.MouseFilterEnum.Ignore };
        xpBar.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = gold, ShadowColor = new Color(1, 1, 1, .35f), ShadowSize = 3 }); xpBar.AddThemeStyleboxOverride("background", new StyleBoxFlat { BgColor = new Color(1, 1, 1, .12f) });
        lvb.AddChild(xpBar);
        if (d.Titles.Count > 0)
        {
            // earned titles: wear one (it shows by your name and gives its bonus); the worn title's passive is the tooltip
            var tb = new OptionButton { CustomMinimumSize = new Vector2(190, UiTheme.CtlH) }; tb.AddItem("No title"); int sel = 0, idx = 1;
            foreach (var t in Titles.All) if (d.Titles.Contains(t.Id)) { tb.AddItem(t.Name + Titles.Summary(t)); tb.SetItemMetadata(idx, t.Id); if (d.Title == t.Id) sel = idx; idx++; }
            tb.Select(sel); tb.ItemSelected += i => { Titles.Wear(i == 0 ? "" : tb.GetItemMetadata((int)i).AsString()); Sfx.Play("click"); OpenCharacterPanel(); };
            tb.TooltipText = "Your title shows beside your name and gives its bonus" + (Titles.Get(d.Title) is { PassiveText: not "" } wt ? $"\n{wt.PassiveName}: {wt.PassiveText}" : "");
            TitleExtra(new Control { CustomMinimumSize = new Vector2(12, 0), MouseFilter = Control.MouseFilterEnum.Ignore }); TitleExtra(tb);
        }
        var kv2 = new VBoxContainer(); kv2.AddThemeConstantOverride("separation", -2); TitleExtra(kv2, true);
        Lbl($"Kills   {d.Kills}", 12, Dim, kv2); Lbl($"Valor   {d.Valor}", 12, UiTheme.Text, kv2);
        var guide = new HBoxContainer(); ClassGuideButton(guide); if (guide.GetChildCount() > 0) { TitleExtra(guide, true); } else guide.QueueFree();   // A-17: "How a <class> plays" (UiClassGuide.cs)
        CharTabs(v, "char");   // Attributes | Life skills | All bonuses (UiLife.cs)

        var cols = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill }; cols.AddThemeConstantOverride("separation", 16); v.AddChild(cols);
        // ---- derived stats on the right (built first so the attribute previews can reach their delta labels)
        float[] Snap() => new[] { d.MaxHp(), d.MaxMp(), d.MaxSt(), d.WpnDmg(), d.SpellPow(), d.Defense(), d.CritChance() * 100, d.AtkSpeed() };
        var deltas = new Dictionary<int, Label>();
        var fmts = new Dictionary<int, string> { [0] = "0", [1] = "0", [2] = "0", [3] = "0.#", [4] = "0.00", [5] = "0", [6] = "0.#", [7] = "0.00" };
        var mid = new VBoxContainer { CustomMinimumSize = new Vector2(330, 0) }; mid.AddThemeConstantOverride("separation", UiTheme.Gap); cols.AddChild(mid);
        var right = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; right.AddThemeConstantOverride("separation", 16); cols.AddChild(right);
        string P(float x) => $"{x:0.#}%";
        void Section(Control parent, string title, (string n, string v, Color? c, int di)[] rows)
        {
            var box = new VBoxContainer(); box.AddThemeConstantOverride("separation", 1); parent.AddChild(box);
            Lbl(title.ToUpper(), 13, gold, box); box.AddChild(new HSeparator());
            var g = new GridContainer { Columns = 3 }; g.AddThemeConstantOverride("h_separation", 8); g.AddThemeConstantOverride("v_separation", 1); box.AddChild(g);
            foreach (var (n, val, c, di) in rows)
            {
                var nl = Lbl(n, 13, Dim, g); nl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                var vl = Lbl(val, 14, c ?? Colors.White, g); vl.HorizontalAlignment = HorizontalAlignment.Right; vl.CustomMinimumSize = new Vector2(58, 0);
                string tip = CombatTip(d, n); CombatTipOn(nl, tip); CombatTipOn(vl, tip);   // how it is calculated, on hover (UiAttrs.cs, DamageMath.cs)
                var dl = Lbl("", 12, Colors.White, g); dl.CustomMinimumSize = new Vector2(38, 0); if (di >= 0) deltas[di] = dl;
            }
        }
        var rc1 = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; rc1.AddThemeConstantOverride("separation", UiTheme.Gap); right.AddChild(rc1);
        var rc2 = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; rc2.AddThemeConstantOverride("separation", UiTheme.Gap); right.AddChild(rc2);
        var prev = AttrPreviewColumn(); cols.AddChild(prev); cols.MoveChild(prev, right.GetIndex());   // 2026-12-06: what one more point in the hovered / selected attribute changes (UiAttrs.cs); between the attributes and the stats since the 2026-12-07 mockup
        Section(rc1, "Offense", new (string, string, Color?, int)[] { ("Weapon hit", CombatHitRange(d), null, 3), ("Weapon DPS", $"{DamageMath.Dps(d, d.Weapon):0}", null, -1), ("Spell power", $"x{d.SpellPow():0.00}", null, 4), ("Crit chance", P(d.CritChance() * 100), null, 6),
            ("Crit damage", $"x{d.CritMult():0.0}", null, -1), ("Attack speed", $"x{d.AtkSpeed():0.00}", null, 7), ("Cast speed", "+" + P(TS["castSpd"]), null, -1),
            ("Cooldowns", "-" + P(TS["cdr"]), null, -1), ("Skill damage", "+" + P(TS["skillP"]), null, -1), ("All damage", "+" + P(TS["allP"]), null, -1) });
        Section(rc1, "Other", new (string, string, Color?, int)[] { ("Armor pen", $"{TS["armorPen"]:0} + {TS["armorPenP"]:0}%", null, -1), ("Magic pen", $"{TS["magicPen"]:0} + {TS["magicPenP"]:0}%", null, -1), ("Status time", "+" + P(TS["statusP"]), null, -1),
            ("Move speed", $"{Feel.Run * (1 + TS["move"] / 100f):0.0} m/s (+{TS["move"]:0.#}%)", null, -1), ("XP bonus", "+" + P(TS["xpP"]), null, -1) });
        Section(rc2, "Defense", new (string, string, Color?, int)[] { ("Health", $"{d.MaxHp()}", new Color("ff8a7a"), 0), ("Mana", $"{d.MaxMp()}", new Color("8fb0ff"), 1), ("Stamina", $"{d.MaxSt()}", new Color("7ee08a"), 2),
            ("Armor", CombatArmor(d), null, 5), ("Magic resist", CombatMr(d), null, -1), ("Evade", P(TS["evade"]), null, -1),
            ("Tenacity", P(TS["tenacity"]), null, -1), ("Block", P(TS["block"]), null, -1), ("Life leech", P(TS["leech"]), null, -1) });
        var res = new List<(string, string, Color?, int)>(); foreach (var t in new[] { "fire", "frost", "lightning", "poison", "shadow", "holy" }) res.Add((char.ToUpper(t[0]) + t[1..], CombatRes(d, t), Dmg.TypeColor(t), -1));   // resistance % (whole cut of that type)
        Section(rc2, "Resistances", res.ToArray());

        // ---- middle: attributes as large rows
        var ah = new HBoxContainer(); ah.AddThemeConstantOverride("separation", 10); mid.AddChild(ah); Lbl("ATTRIBUTES", 13, gold, ah).VerticalAlignment = VerticalAlignment.Center;
        Chip(ah, $"Attribute points  {d.AttrPts}", d.AttrPts > 0); ah.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore });
        var reset = Btn("Reset", () =>
        {
            // every spent attribute point comes back: Strength, Dexterity, Vitality and Magic return to what the race and class start with
            var (s0, d0, v0, m0) = BaseAttributes(d); int back = Math.Max(0, d.Str - s0) + Math.Max(0, d.Dex - d0) + Math.Max(0, d.Vit - v0) + Math.Max(0, d.Mag - m0) + ResetExtraAttrs(d);   // (A-14: Wisdom, Agility, Luck, Endurance too; UiAttrs.cs)
            if (back == 0) { Note("No attribute points spent yet", Dim); return; }
            d.Str = Math.Min(d.Str, s0); d.Dex = Math.Min(d.Dex, d0); d.Vit = Math.Min(d.Vit, v0); d.Mag = Math.Min(d.Mag, m0); d.AttrPts += back;
            Note($"Attributes reset: {back} points to spend again", UiTheme.Highlight); Game.Notify(); Game.Save(); OpenCharacterPanel();
        }, true);
        reset.TooltipText = "Reset attributes: every attribute point you spent comes back"; ah.AddChild(reset);
        void Preview(Action<int> add, bool on)
        {
            foreach (var l in deltas.Values) l.Text = "";
            if (!on) return;
            var a = Snap(); add(1); var b = Snap(); add(-1);
            foreach (var kv in deltas) { float dv = b[kv.Key] - a[kv.Key]; if (Mathf.Abs(dv) < .004f) continue; kv.Value.Text = (dv > 0 ? "+" : "") + dv.ToString(fmts[kv.Key]); kv.Value.AddThemeColorOverride("font_color", dv > 0 ? new Color("7ee08a") : new Color("ff6a5a")); }
        }
        void Attr(string id, string name, string desc, string icon, int val, Action<int> add, Color col)
        {
            var pc = new PanelContainer { TooltipText = desc + "\n" + PerPoint(add) }; pc.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(.03f, .025f, .02f, .7f), col with { A = .45f }, 1, UiTheme.CardPadX, UiTheme.CardPadY, 0)); mid.AddChild(pc); AttrHover(pc, id);
            var h = new HBoxContainer(); h.AddThemeConstantOverride("separation", 8); pc.AddChild(h);
            var ic = new Control { CustomMinimumSize = new Vector2(34, 34), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, MouseFilter = Control.MouseFilterEnum.Ignore }; ic.Draw += () => Icons.Draw(ic, icon, new Vector2(17, 17), 30); h.AddChild(ic);
            var nv = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; nv.AddThemeConstantOverride("separation", -2); h.AddChild(nv);
            Lbl(name, 16, col.Lightened(.3f), nv); var dd = Lbl(desc, 12, Dim, nv); dd.CustomMinimumSize = new Vector2(120, 0); dd.AutowrapMode = TextServer.AutowrapMode.WordSmart;   // wraps (it was cut off with an ellipsis in a narrow window)
            var vl = Lbl(val.ToString(), 26, Colors.White, h); vl.CustomMinimumSize = new Vector2(44, 0); vl.HorizontalAlignment = HorizontalAlignment.Right; vl.VerticalAlignment = VerticalAlignment.Center;
            if (d.AttrPts < 1) return;
            var bv = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ShrinkCenter }; bv.AddThemeConstantOverride("separation", 2); h.AddChild(bv);   // side by side: stacked, the two buttons made every card 70 px tall
            foreach (int k in new[] { 1, 5 })
            {
                if (k == 5 && d.AttrPts < 5) continue;
                int kk = k; var b = Btn("+" + k, () => { int n = Math.Min(kk, d.AttrPts); if (n <= 0) return; d.AttrPts -= n; add(n); Game.Notify(); }, true);
                b.CustomMinimumSize = new Vector2(40, UiTheme.CtlH); b.AddThemeColorOverride("font_color", gold); bv.AddChild(b);
                AttrButtonPreview(b, id, kk); if (k == 1) { b.MouseEntered += () => Preview(add, true); b.MouseExited += () => Preview(add, false); var tw = b.CreateTween().SetLoops(); tw.TweenProperty(b, "modulate:a", .65f, .8f); tw.TweenProperty(b, "modulate:a", 1f, .8f); }
            }
        }
        Attr("str", "Strength", "Melee damage and heavy weapons", "sword", d.Str, n => d.Str += n, new Color("ff7a5a")); Attr("dex", "Dexterity", "Bows, attack speed and crits", "bow", d.Dex, n => d.Dex += n, new Color("7ee08a"));
        Attr("vit", "Vitality", "Health, stamina, armor and health regen", "hp", d.Vit, n => d.Vit += n, new Color("ffd36a")); Attr("mag", "Magic", "Mana and spell power", "zap", d.Mag, n => d.Mag += n, new Color("8fb0ff"));
        ExtraAttrRows(mid);   // A-14: Wisdom, Agility, Luck, Endurance as a compact grid (UiAttrs.cs, data/stats.json "attributes")
    }
    // ---------------------------------------------------------------- journal
    static string _jTab = "active";
    public static void DevJournalTab(string t) => _jTab = t is "done" or "failed" ? t : "active";
    public void OpenJournal()
    {
        // F-41: was 700 x 560 with a "Records" header and a two-row grid above the tabs; the records are one line at the right of the tab row now
        var v = Frame("journal", "Journal", new Vector2(680, 500), OpenJournal); var d = Game.D;
        if (d.Bounty != null && d.Bounty.Count > 0) Row(v, "Wanted: " + string.Join(", ", d.Bounty.Select(kv => $"{NpcMemory.TownName(kv.Key)} {kv.Value} gold")) + "  (a bounty falls with time; guards who see you will stop you)", Muted, 14);
        // F-31: active, finished and failed quests (story quests of data/story.json and the old ones of data/quests.json)
        var sAct = Story.With(1).ToList(); var sDone = Story.With(2).ToList(); var sFail = Story.With(3).ToList(); var oldDone = Quests.All.Where(q => Game.Q(q.Id).S == 3).ToList();
        var tabs = new HBoxContainer(); v.AddChild(tabs);
        Tabs(tabs, _jTab, ("active", $"Active ({Quests.Active().Count + sAct.Count})", () => { _jTab = "active"; OpenJournal(); }), ("done", $"Finished ({oldDone.Count + sDone.Count})", () => { _jTab = "done"; OpenJournal(); }), ("failed", $"Failed ({sFail.Count})", () => { _jTab = "failed"; OpenJournal(); }));
        tabs.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore });
        var rec = new HBoxContainer { TooltipText = "Your records: best arena wave, best Shadow Duel streak, deepest dungeon floor, kills, valor" }; rec.AddThemeConstantOverride("separation", 4); tabs.AddChild(rec);
        foreach (var (k, val) in new[] { ("Wave", d.BestWave), ("Duel", d.BestDuel), ("Depth", d.Deepest), ("Kills", d.Kills), ("Valor", d.Valor) })
        { Lbl(k, UiTheme.Small, Dim, rec).VerticalAlignment = VerticalAlignment.Center; var rl = Lbl(val + "  ", UiTheme.Small, Gold, rec); rl.VerticalAlignment = VerticalAlignment.Center; }
        var sc = Scroll(v, 300); var list = Inner(sc); var act = Quests.Active(); list.AddThemeConstantOverride("separation", UiTheme.RowGap); sc.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled;
        if (_jTab != "active")
        {
            var shown = _jTab == "done" ? sDone : sFail;
            if (shown.Count == 0 && (_jTab == "failed" || oldDone.Count == 0)) Empty(list, _jTab == "done" ? "Nothing finished yet." : "No quest has gone wrong. Yet.");
            foreach (var q in shown)
            {
                var s = Story.St(q.Id); var card = CardBox(list); var cv = new VBoxContainer(); cv.AddThemeConstantOverride("separation", 1); card.AddChild(cv);
                Row(cv, q.Name.ToUpperInvariant() + (q.Arc != "" && Story.Arcs.TryGetValue(q.Arc, out var arc) ? "   " + arc.name : ""), _jTab == "done" ? Gold : Muted, 16);
                Row(cv, q.Summary, Parch, 15);
                if (_jTab == "done") { if (s.End != "" && q.Endings.TryGetValue(s.End, out var et)) Row(cv, et, new Color(.75f, .9f, .75f), 15); }
                else Row(cv, s.End != "" ? "Failed: " + s.End + "." : "Failed.", Muted, 15);
            }
            if (_jTab == "done") foreach (var q in oldDone) { var card = CardBox(list); var cv = new VBoxContainer(); cv.AddThemeConstantOverride("separation", 1); card.AddChild(cv); Row(cv, q.Name.ToUpperInvariant(), Gold, 16); Row(cv, q.Goal + ".", Dim, 15); }
            return;
        }
        foreach (var q in sAct)
        {
            if (Story.Now(q) is not { } st) continue; var card = CardBox(list); var cv = new VBoxContainer(); cv.AddThemeConstantOverride("separation", 1); card.AddChild(cv);
            Row(cv, q.Name.ToUpperInvariant() + (q.Arc != "" && Story.Arcs.TryGetValue(q.Arc, out var arc) ? "   " + arc.name : ""), Gold, 16);
            if (q.Motive != "" && NpcDb.Get(q.Giver) is { } gv) Row(cv, $"{gv.Name}: {q.Motive}", Dim, 13);
            Row(cv, st.Text, Parch, 15); bool done = Story.ObjsDone(q, st);
            for (int i = 0; i < st.Objs.Count; i++) { bool ok = Story.Have(q, st, i) >= st.Objs[i].N; Row(cv, (ok ? "[x] " : "[ ] ") + Story.ObjText(q, st, i), ok ? Dim : Parch, 15); }
            foreach (var who in st.Talks.Where(t => (done || t.Early) && Story.Cond(t.If)).Select(t => t.Npc).Distinct()) Row(cv, "Speak to " + (NpcDb.Get(who)?.Name ?? who) + ".", new Color(.55f, 1f, .55f), 15);
            float left = Story.HoursLeft(q); if (left >= 0) Row(cv, $"Time left: {left:0.0} hours", left < 3 ? Muted : Parch, 14);
        }
        if (act.Count == 0 && sAct.Count == 0) Empty(list, "No active quests. People with work for you say so when you talk to them.");
        foreach (var q in act)
        {
            var s = Game.Q(q.Id); bool rdy = s.S == 2; var card = CardBox(list, rdy); var cv = new VBoxContainer(); cv.AddThemeConstantOverride("separation", 1); card.AddChild(cv);
            Row(cv, q.Name.ToUpperInvariant() + (rdy ? "   READY TO TURN IN" : ""), rdy ? new Color(.55f, 1f, .55f) : Gold, 16);
            var ob = Row(cv, (rdy ? "[x] " : "[ ] ") + q.Goal + (q.Need > 1 && s.S == 1 ? $"  ({s.N}/{q.Need})" : ""), rdy ? Dim : Parch, 15);
            if (q.Need > 1) cv.AddChild(new ProgressBar { MinValue = 0, MaxValue = q.Need, Value = rdy ? q.Need : Math.Min(s.N, q.Need), ShowPercentage = false, CustomMinimumSize = new Vector2(0, 5), MouseFilter = Control.MouseFilterEnum.Ignore });
            if (rdy) Row(cv, "Return to " + Quests.GiverName(q.Giver) + ".", Parch, 15);
            if (q.Gold > 0 || q.Xp > 0) Row(cv, $"Reward: {(q.Gold > 0 ? q.Gold + " gold" : "")}{(q.Gold > 0 && q.Xp > 0 ? ", " : "")}{(q.Xp > 0 ? q.Xp + " xp" : "")}", Gold with { A = .8f }, 14);
        }

    }

    // ---------------------------------------------------------------- skill tree
    static string _treeSearch = "";
    public void OpenTree()
    {
        TreeDb.Load(); if (_panelName != "tree") TreeView.HasSaved = false;   // a fresh open centres on your start; rebuilds after taking a node keep the view
        var v = Frame("tree", "Skill Tree", new Vector2(1136, 668), OpenTree);   // 2026-12-07 mockup (was 1120 x 640)
 HideInfo(); var d = Game.D;
        var hb = new HBoxContainer(); v.AddChild(hb); hb.AddThemeConstantOverride("separation", 8);
        Chip(hb, $"Tree points  {d.SkillPts}", d.SkillPts > 0);
        var price = Lbl("Linked 1  /  unlinked 2  /  unlinked end 4", 12, UiTheme.Dim, hb); price.TooltipText = "Any node can be taken. A node touching your tree costs 1 point; one that does not costs 2, or 4 for an end node (keystone, Mastery, or a dead end). Shift+click takes the linked path instead. A refund gives back what you paid."; price.MouseFilter = Control.MouseFilterEnum.Stop;
        var search = new LineEdit { Text = _treeSearch, PlaceholderText = "Find a bonus: crit, fire, mana...", CustomMinimumSize = new Vector2(240, 30), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; hb.AddChild(search);
        var found = Lbl("", 14, Gold, hb); found.CustomMinimumSize = new Vector2(70, 0);
        TreeView? tvRef = null;
        hb.AddChild(Btn("-", () => tvRef?.ZoomBy(1 / 1.3f), true)); hb.AddChild(Btn("+", () => tvRef?.ZoomBy(1.3f), true));
        hb.AddChild(Btn("My start", () => tvRef?.Home(), true)); hb.AddChild(Btn("Whole tree", () => tvRef?.Whole(), true));
        TreeLayerBar(v);   // A-15: Base / Advanced tabs and what the advanced tree still needs (UiTreeAdv.cs)


        var cols = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill }; cols.AddThemeConstantOverride("separation", 12); v.AddChild(cols);
        var vp = GetViewport().GetVisibleRect().Size / UiScale.Menu;
        var tv = new TreeView { CustomMinimumSize = new Vector2(Mathf.Clamp(vp.X - 400, 400, 820), Mathf.Clamp(vp.Y - 170, 240, 600)), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill }; cols.AddChild(tv); tvRef = tv;
        tv.Changed = () => { Game.RecalcTree(); Game.Notify(); };
        void Find(string s) { _treeSearch = s; tv.SetSearch(s); found.Text = s.Trim().Length >= 2 ? $"{tv.Matches} found" : ""; }
        search.TextChanged += Find; Find(_treeSearch);
        tv.HoverAt = (id, at) =>
        {
            if (id < 0) { HideInfo(); return; }
            var n = TreeDb.Nodes[id]; string kind = n.Type switch { "key" => "KEYSTONE", "notable" => "NOTABLE", "start" => "CLASS START", "hub" => "CENTRE", _ => "" };
            var lines = new List<(string, Color, int)>();
            if (kind != "" || n.Arm == "hybrid") lines.Add((kind + (n.Arm == "hybrid" ? "   hybrid path" : ""), n.Col.Lightened(.3f), 12));
            if (n.Desc != "") lines.Add((n.Desc, Colors.White, 13));
            foreach (var kv in n.Mods) lines.Add((TreeDb.StatText(kv.Key, kv.Value), new Color(.75f, .92f, 1f), 14));
            TreeAdvLines(n, lines);   // A-15: gate / capstone headings and what a locked advanced path needs (UiTreeAdv.cs)
            if (TreeView.PathSkillLine(n) is { } psl) lines.Add((psl, new Color(1f, .85f, .5f), 12));   // class skills this path opens (UiTree.cs, data/skill_paths.json)
            bool myStart = n.Id == TreeDb.StartFor(d.Class);
            if (n.Type == "start") lines.Add((myStart ? "You start here" : $"{Classes.Get(n.Arm).Name} start. Costs a point and gives no stats: it lets a hybrid build on through it, and teaches the class's weapons and armour.", UiTheme.Dim, 12));
            if (n.Layer == 0 && (n.Type == "start" ? Proficiency.StartText(n.Arm) : n.Type == "branch" ? Proficiency.NodeText(n.Arm) : "") is { Length: > 0 } prof) lines.Add((prof, new Color(.95f, .8f, .55f), 12));   // gear proficiency (Proficiency.cs, data/classes.json)
            if (myStart) { }
            else { var (cl, cc) = tv.CostLine(id); lines.Add((cl, cc, 12)); }   // 2026-12-06: any node can be taken; linked 1, unlinked 2, unlinked end node 4 (TreeDb.CostOf)
            Info(at, n.Name == "" ? "Passive" : n.Name, n.Type == "key" ? new Color(1f, .85f, .5f) : Colors.White, lines, 270);
        };
        // ---- right: what your tree gives you now
        var side = new PanelContainer { CustomMinimumSize = new Vector2(170, 0) }; side.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(0f, 0f, 0f, .45f), UiTheme.AccentSoft, 1, 10, 8, 0)); cols.AddChild(side);   // narrower since the 2026-12-07 mockup (was 250)
        var sv = new VBoxContainer(); sv.AddThemeConstantOverride("separation", 4); side.AddChild(sv);
        Header($"Your bonuses  -  {d.Tree.Count} nodes", sv);
        var ss = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }; sv.AddChild(ss);
        var sl = new VBoxContainer(); ss.AddChild(sl);
        var keys = new List<string>(); foreach (var k in TreeDb.Known) if (Mathf.Abs(Game.TS[k]) > .001f) keys.Add(k); keys.Sort();
        if (keys.Count == 0) Row(sl, "Nothing yet. Take nodes next to your start.", Dim, 14);
        foreach (var k in keys) { var l = Row(sl, TreeDb.StatText(k, Game.TS[k]), Parch, 13); l.CustomMinimumSize = new Vector2(146, 0); }
        tv.TooltipText = "Click: take a node or the path to it. Right click: refund. Drag: move. Wheel: zoom.";   // (the help line under the list is the view's tooltip since the 2026-12-07 mockup)
    }
    /// <summary>All bonuses you currently get (tree + race + class + buffs), one line each.</summary>
    static string TreeTotals()
    {
        var keys = new List<string>(); foreach (var k in TreeDb.Known) if (Mathf.Abs(Game.TS[k]) > .001f) keys.Add(k); keys.Sort();
        if (keys.Count == 0) return "No bonuses yet.";
        var l = new List<string>(); foreach (var k in keys) l.Add(TreeDb.StatText(k, Game.TS[k])); return string.Join("\n", l);
    }

    // ---------------------------------------------------------------- map and fast travel
    static float _travelAt;
    public void OpenMap()
    {
        // the map is square; size it to the window height left after the title and hint rows
        var vp = GetViewport().GetVisibleRect().Size / UiScale.Menu; float side = Mathf.Clamp(vp.Y - 150, 240, 680);   // (the room a window has at this menu size)
        if (UiTheme.NavOf("map") != null && UiTheme.NavUniform) side = Mathf.Clamp(Mathf.Min(vp.Y - UiTheme.ScreenMargin * 2, UiTheme.NavSize.Y) - 184, 240, 680);   // the shared main-menu size, less the title, the menu bar and the hint rows
        var v = Frame("map", "Map", new Vector2(side + 40, side + 110), OpenMap); var d = Game.D;
        Row(v, Dungeon.Active ? "This floor as far as you have explored it. Scroll to zoom, drag to pan." : "Click a discovered place to fast travel. Scroll to zoom, drag to pan.", Dim, 15);
        var frame = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter };
        frame.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(.03f, .028f, .025f), BorderColor = new Color(1f, 1f, 1f, .35f), BorderWidthLeft = 3, BorderWidthRight = 3, BorderWidthTop = 3, BorderWidthBottom = 3, ContentMarginLeft = 4, ContentMarginRight = 4, ContentMarginTop = 4, ContentMarginBottom = 4, ShadowColor = new Color(0, 0, 0, .5f), ShadowSize = 6 }); v.AddChild(frame);
        var mv = new MapView { CustomMinimumSize = new Vector2(side - 14, side - 14), SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter }; frame.AddChild(mv);
        if (!Dungeon.Active) { var lg = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center }; lg.AddThemeConstantOverride("separation", 10); v.AddChild(lg); Lbl("*", 18, Gold, lg); Lbl("Discovered place - click to travel", 14, Parch, lg); }
        mv.Travel = poi => { if (Dungeon.Active || Arenas.Active) { Note("You cannot travel from here", new Color(1, .6f, .5f)); return; }
            var warn = new Color(1, .6f, .5f); float cr = Tune.F("fastTravel.combatRange", 20f), wait = _travelAt - Time.GetTicksMsec() / 1000f;
            if (wait > 0) { Note($"Fast travel ready in {Mathf.CeilToInt(wait)} s", warn); return; }
            var me = Player.Instance; if (me != null) foreach (var n in me.GetTree().GetNodesInGroup("enemies")) if (n is Enemy ce && ce.Hunting && !ce.Dead && ce.GlobalPosition.DistanceTo(me.GlobalPosition) < cr) { Note("You cannot travel while enemies hunt you", warn); return; }
            _travelAt = Time.GetTicksMsec() / 1000f + Tune.F("fastTravel.cooldown", 30f); Close();
            LoadScreen.Cut(poi.Name, "fast travel", "Raising the land");   // the far place streams its blocks in behind the screen
            World.ForceRealm(0); Player.Instance?.Teleport(World.TravelPoint(poi), 0f);
            LoadScreen.Lift(() => { Ui.Flash(Colors.White); Ui.Note("Travelled to " + poi.Name, Gold); }, .6f, 8f); };
    }

    // ---------------------------------------------------------------- pause and settings live in UiSystem.cs

    // ---------------------------------------------------------------- title
    static string _pickClass = "warrior", _pickRace = "human", _pickName = "Hero", _pickBody = "male";
    static bool _slotInit; static int _confirmDelete = -1;

    /// <summary>
    /// While the title screen is up, the chibi hero models (data/avatar.json kaykit.models and raceParts) load on background threads, so
    /// the creator's first preview and the hero in the world find them loaded: loading them on the spot made a 285 ms frame when the
    /// creator opened (autoplay 2026-12-06). A later GD.Load of the same path waits for (or reuses) the threaded load.
    /// </summary>
    static void WarmHeroModels()
    {
        try
        {
            using var doc = JsonUtil.Load("res://data/avatar.json");
            if (!doc.RootElement.TryGetProperty("kaykit", out var k) || k.ValueKind != System.Text.Json.JsonValueKind.Object) return;
            var paths = new System.Collections.Generic.HashSet<string>();
            if (k.TryGetProperty("models", out var m) && m.ValueKind == System.Text.Json.JsonValueKind.Object)
                foreach (var p in m.EnumerateObject()) if (p.Value.ValueKind == System.Text.Json.JsonValueKind.String) paths.Add(p.Value.GetString() ?? "");
            if (k.TryGetProperty("raceParts", out var rp) && rp.ValueKind == System.Text.Json.JsonValueKind.String) paths.Add(rp.GetString() ?? "");
            // one at a time (WarmHeroTick starts the next once the last is in): requested all at once they finished together and their
            // main-thread wrap-up (scenes, meshes, materials made) landed in one 181 ms frame on the title screen (autoplay round 7)
            _heroWarm.Clear();
            foreach (var path in paths) if (path != "" && ResourceLoader.Exists(path) && !ResourceLoader.HasCached(path)) _heroWarm.Enqueue(path);
            GD.Print($"[UI] warming {_heroWarm.Count} hero models in the background, one at a time");
        }
        catch (System.Exception e) { GD.PushWarning("[UI] hero model warm-up skipped: " + e.Message); }
    }
    static readonly System.Collections.Generic.Queue<string> _heroWarm = new(); static string _heroLoading = ""; static readonly List<Resource> _heroKeep = new();
    /// <summary>Per frame: the hero model loading now, when done, is taken in (its wrap-up costs this frame only) and the next one starts.</summary>
    static void WarmHeroTick()
    {
        if (_heroLoading != "")
        {
            var st = ResourceLoader.LoadThreadedGetStatus(_heroLoading);
            if (st == ResourceLoader.ThreadLoadStatus.InProgress) return;
            using var _w = Work("hero model taken in " + _heroLoading.GetFile());
            if (st == ResourceLoader.ThreadLoadStatus.Loaded && ResourceLoader.LoadThreadedGet(_heroLoading) is { } res) _heroKeep.Add(res);   // held, so the cache keeps it for the creator's GD.Load
            _heroLoading = "";
            return;   // the next one starts on a later frame
        }
        while (_heroWarm.Count > 0)
        {
            var p = _heroWarm.Dequeue();
            if (ResourceLoader.HasCached(p)) continue;
            if (ResourceLoader.LoadThreadedRequest(p, "PackedScene", true) == Error.Ok) { _heroLoading = p; return; }
        }
    }

    /// <summary>Title = character select: three hero slots that live in the same save file. Pick one to play, host or join with; empty slots create a new hero.</summary>
    public void ShowTitle()
    {
        using var _w = Work("ShowTitle");
        InGame = false; Input.MouseMode = Input.MouseModeEnum.Visible;
        if (!_slotInit) { _slotInit = true; Game.Slot = Game.File().Last; WarmHeroModels(); Avatar.WarmClips(this); }
        var v = Frame("title", "TWIN REALMS", new Vector2(1060, 640), ShowTitle);
        Row(v, "Two worlds. One hero. Press R to cross between Light and Shadow.", Dim, 15);
        var top = new HBoxContainer(); v.AddChild(top); top.AddThemeConstantOverride("separation", 8);
        if (Game.Online) top.AddChild(Btn("Log out", () => { Net.I?.Logout(); ShowTitle(); }));
        else
        {
            var po = Btn("Play Online", ShowOnline); po.Disabled = !Updater.OnlineOk; if (!Updater.OnlineOk) po.TooltipText = Updater.OnlineWhy; top.AddChild(po);   // locked until the launch check matched the server (Updater.cs)
            top.AddChild(Btn("Co-op", OpenMultiplayer));   // (named Multiplayer before the 2026-12-07 mockup)
        }
        top.AddChild(Btn("Settings", OpenSettings));
        top.AddChild(Btn("Quit game", () => GetTree().Quit()));
        Lbl("Version " + Game.Version, 13, Dim, v);
        if (Net.LastNote != "") Row(v, Net.LastNote, new Color(1f, .7f, .5f), 15);
        if (!Game.Online && !Updater.OnlineOk) Row(v, "Play Online is locked: " + Updater.OnlineWhy + " Restart the game to try again.", new Color(1f, .7f, .5f), 14);
        if (Game.Online)
        {
            Lbl("ONLINE AS " + Game.OnlineEmail.ToUpper() + " - CHOOSE YOUR HERO", 18, UiTheme.Accent, v);
            Row(v, "These heroes are saved on the server, so you can play them from any computer. Play enters the shared world with everyone else online.", Dim, 14);
            if (Net.AuthMsg != "" && Net.OnlineState == "entering") Row(v, Net.AuthMsg, UiTheme.Highlight, 14);
        }
        else
        {
            Lbl("CHOOSE YOUR HERO", 18, UiTheme.Accent, v);
            Row(v, "Three heroes share this save. Click a hero to select it (Multiplayer brings the selected hero), Play to enter the world, or create a hero in an empty slot.", Dim, 14);
        }
        // 2026-12-07 (the owner's mockup): the hero of the selected slot stands to the right of the list, on a turntable over the dusk backdrop
        if (Game.Peek(Game.Slot) is { } shown && _panel != null)
        {
            var hero = new CreatorPreview { Clear = true, AnchorRight = 1, AnchorBottom = 1, OffsetLeft = 700, OffsetRight = -40, OffsetTop = 40, OffsetBottom = -40, ZoomTo = 0 };
            _panel.AddChild(hero); hero.Request(shown, true);
        }
        var cardScroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }; v.AddChild(cardScroll);
        var cards = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; cards.AddThemeConstantOverride("separation", 10); cardScroll.AddChild(cards);
        for (int i = 0; i < Game.MaxSlots; i++)
        {
            int slot = i; var p = Game.Peek(slot); bool sel = slot == Game.Slot;
            var card = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 0), MouseFilter = Control.MouseFilterEnum.Stop };
            card.AddThemeStyleboxOverride("panel", UiTheme.Box(sel ? UiTheme.ButtonHover : UiTheme.Button, sel ? UiTheme.Highlight : UiTheme.AccentSoft, sel ? 2 : 1, 16, 8, sel ? 8 : 0));
            card.GuiInput += e => { if (e is InputEventMouseButton mb && mb.Pressed && mb.ButtonIndex == MouseButton.Left && Game.Slot != slot) { Game.Slot = slot; _confirmDelete = -1; Sfx.Play("click"); ShowTitle(); } };
            cards.AddChild(card);
            var c = new VBoxContainer(); c.AddThemeConstantOverride("separation", 4); card.AddChild(c);
            Lbl($"SLOT {slot + 1}" + (sel ? "   - selected" : ""), 13, sel ? UiTheme.Highlight : Dim, c);
            if (p == null)
            {
                var er = new HBoxContainer(); er.AddThemeConstantOverride("separation", 10); c.AddChild(er);
                Lbl("Empty", 22, Dim, er).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                var nb = Btn("Create a hero", () => { Game.Slot = slot; _confirmDelete = -1; ShowCreate(); }); nb.CustomMinimumSize = new Vector2(0, 40); er.AddChild(nb);
                continue;
            }
            Lbl(p.Name, 22, UiTheme.Title, c);
            Row(c, $"Level {p.Level} {Races.Get(p.Race).Name} {Classes.Get(p.Class).Name}", Colors.White, 15);
            Row(c, $"Gold {p.Gold}  Kills {p.Kills}  Floor {p.Deepest}  Wave {p.BestWave}  Played {Game.Played(p)}", Dim, 13);
            var br = new HBoxContainer(); br.AddThemeConstantOverride("separation", 10); c.AddChild(br);
            var play = Btn("Play", () => { Game.Slot = slot; _confirmDelete = -1; CloseNoUnpause(); OnContinue?.Invoke(); }); play.CustomMinimumSize = new Vector2(0, 40); play.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; br.AddChild(play);
            var del = Btn(_confirmDelete == slot ? "Really delete " + p.Name + "?" : "Delete", () =>
            {
                if (_confirmDelete != slot) { _confirmDelete = slot; ShowTitle(); return; }
                _confirmDelete = -1; Game.DeleteSlot(slot); Note(p.Name + " was deleted", Dim); ShowTitle();
            }, true);
            if (_confirmDelete == slot) del.AddThemeColorOverride("font_color", new Color(1f, .5f, .45f));
            br.AddChild(del);
        }
    }

    // F-36: the character creator (ShowCreate, DevPick, the live preview) lives in UiCreate.cs
}