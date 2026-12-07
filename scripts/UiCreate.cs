using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// The character creator (focus F-36): the title screen's "new hero" page. Left: tabs, the name and Begin. Right: the hero on a turntable
/// (CreatorPreview) in its starting class outfit (or plain clothes), with Random / Reset / Gear. The choices are one HeroLook that goes
/// into the new hero's save (Main: Ui.PickedLook) and travels to other players packed (HeroLook.Pack).
/// Chibi heroes (data/avatar.json kaykit on, docs/KAYKIT.md): Origin (race, class), Body (male / female, height, build, head size, legs,
/// voice), Face (head shape, eyes, eye size and colour, brows, mouth, cheeks and their colour), Hair and skin (style, colour, the race's
/// skin tones). The lists come from data/creator.json kc* (applied by AvatarFace.KcFace / AvatarHead.KcHair / BodyShape); the realistic
/// bodies keep their own tabs (sculpted face, MakeHuman hair, markings).
/// Keys: PageUp / PageDown tabs, Q / E turn, + / - zoom, R random look (Shift: everything), G gear, Enter begin, Esc back.
/// Pad: LB / RB tabs, right stick turn, triggers zoom, Y random look, X gear, Start begin, B back.
/// Picking an option restyles its buttons and rebuilds the preview only; the window itself is rebuilt on a tab change, Random or Reset
/// (the preview node is carried over, so the turntable keeps its angle and zoom).
/// </summary>
public partial class Ui
{
    static HeroLook _pickLook = new() { V = 1, Hair = 0 };
    static string _crTab = "origin"; static bool _crGear = true, _crNameAuto = true;
    static readonly (string id, string label)[] RealTabs = { ("origin", "Origin"), ("body", "Body"), ("face", "Face"), ("hair", "Hair"), ("marks", "Marks") };
    static readonly (string id, string label)[] KcTabs = { ("origin", "Origin"), ("body", "Body"), ("face", "Face"), ("hair", "Hair & skin") };
    static (string id, string label)[] CrTabs => Creator.Kc ? KcTabs : RealTabs;
    CreatorPreview? _crPrev;
    /// <summary>The look chosen in the creator (a copy; Main puts it on the new hero).</summary>
    public static HeroLook PickedLook => _pickLook.Copy();

    /// <summary>Dev captures: preselect a race and class on the create screen.</summary>
    public static void DevPick(string race, string cls) { if (race != "") _pickRace = race; if (cls != "") _pickClass = cls; }
    bool CreateOpen => _panel != null && _crPrev != null && IsInstanceValid(_crPrev) && _crPrev.IsInsideTree();
    /// <summary>Dev ("/look set|random|reset"): puts a look into the open creator. False when the creator is not open.</summary>
    public static bool DevLook(HeroLook l) { if (I == null || !I.CreateOpen) return false; _pickLook = l.Copy(); if (_pickLook.V == 0) _pickLook = Creator.Fresh(); I.ShowCreate(); return true; }
    /// <summary>Dev ("/look tab|zoom|yaw|gear"): drives the open creator for pictures.</summary>
    public static bool DevCreate(string what, string val)
    {
        if (I == null || !I.CreateOpen) return false; var pv = I._crPrev!;
        float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f);
        switch (what)
        {
            case "tab": if (!CrTabs.Any(t => t.id == val)) return false; _crTab = val; I.ShowCreate(); return true;
            case "zoom": pv.ZoomTo = pv.Zoom = Mathf.Clamp(f, 0, 1); return true;
            case "yaw": pv.Yaw = Mathf.DegToRad(f); return true;
            case "gear": _crGear = val != "off"; I.ShowCreate(); return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- name
    /// <summary>Why a hero name is not allowed (null = fine): 2 to 16 characters, starting with a letter; letters, spaces, ' and - only.</summary>
    public static string? NameProblem(string? raw)
    {
        string n = CleanHeroName(raw);
        if (n.Length < 2) return "A name needs at least 2 letters.";
        if (n.Length > 16) return "A name can be at most 16 characters.";
        if (!char.IsLetter(n[0])) return "A name starts with a letter.";
        foreach (char ch in n) if (!(char.IsLetter(ch) || ch == ' ' || ch == '\'' || ch == '-')) return "Use letters, spaces, ' and - only.";
        if (n.Contains("''") || n.Contains("--") || n.Contains("'-") || n.Contains("-'")) return "No doubled marks.";
        return null;
    }
    /// <summary>The name as saved: trimmed, runs of spaces made one.</summary>
    public static string CleanHeroName(string? raw) => string.Join(' ', (raw ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
    static readonly string[] NmA = { "Ae", "Bel", "Cor", "Da", "El", "Fen", "Gar", "Hal", "Ira", "Jor", "Ka", "Lir", "Mor", "Nyx", "Or", "Pel", "Quin", "Ro", "Syl", "Tor", "Ul", "Vey", "Wren", "Yor", "Zan", "Bri", "Thal", "Mae" };
    static readonly string[] NmB = { "", "", "a", "e", "i", "o", "an", "el", "ir", "or", "ae" };
    static readonly string[] NmC = { "dor", "wyn", "ra", "th", "las", "mir", "na", "ric", "sa", "ven", "ia", "rin", "gar", "lyn", "dra", "bel", "ion", "ka" };
    /// <summary>A random fantasy name (3 to 12 letters).</summary>
    public static string RandomHeroName(Random rng)
    {
        for (int tries = 0; ; tries++)
        {
            string n = NmA[rng.Next(NmA.Length)] + NmB[rng.Next(NmB.Length)] + NmC[rng.Next(NmC.Length)];
            n = char.ToUpperInvariant(n[0]) + n[1..].ToLowerInvariant();
            if (n.Length is >= 3 and <= 12 || tries > 20) return n;
        }
    }

    // ---------------------------------------------------------------- helpers
    static void CrStyle(Button b, bool on)
    {
        var sbn = UiTheme.Box(on ? new Color(.20f, .15f, .06f, .9f) : new Color(.05f, .045f, .04f, .7f), on ? Gold : Line with { A = .5f }, 1, 8, 3, 0);
        b.AddThemeStyleboxOverride("normal", sbn); b.AddThemeStyleboxOverride("pressed", sbn);
        b.AddThemeStyleboxOverride("hover", UiTheme.Box(new Color(.14f, .11f, .06f, .9f), Gold, 1, 8, 3, 0));
        b.AddThemeStyleboxOverride("focus", UiTheme.Box(new Color(0, 0, 0, 0), UiTheme.Highlight, 2, 8, 3, 0));
        b.AddThemeColorOverride("font_color", on ? Gold : Parch with { A = .75f });
    }
    PlayerStats CrStats()
    {
        var ps = new PlayerStats { Name = _pickName, Race = _pickRace, Class = _pickClass, Body = _pickBody, Look = _pickLook.Copy() };
        ps.Eq = _crGear ? Classes.StartGear(Classes.Get(_pickClass)) : new Dictionary<string, Item?>();
        if (_crTab is "face" or "hair" or "marks") ps.Eq["head"] = null;   // helmets and hoods off while the head is being worked on
        return ps;
    }
    void CrDirty() { if (_crPrev != null && IsInstanceValid(_crPrev)) _crPrev.Request(CrStats()); }
    static float CrZoomFor(string tab) => tab switch { "face" or "marks" => 1f, "hair" => .6f, _ => 0f };   // head work: the camera goes to the face
    void CrTab(string t) { _crTab = t; if (_crPrev != null && IsInstanceValid(_crPrev)) _crPrev.ZoomTo = CrZoomFor(t); ShowCreate(); }
    void CrTabStep(int d)
    {
        var tabs = CrTabs; int i = Array.FindIndex(tabs, t => t.id == _crTab); if (i < 0) i = 0;
        Sfx.Play("click"); CrTab(tabs[(i + d + tabs.Length) % tabs.Length].id);
    }
    void CrRandomLook() { _pickLook = Creator.Random(_pickRace, _pickBody == "female", _crRng); ShowCreate(); }
    void CrRandomAll()
    {
        var rs = Races.All.ToList(); var cs = Classes.All.ToList();
        _pickRace = rs[_crRng.Next(rs.Count)].Id; _pickClass = cs[_crRng.Next(cs.Count)].Id; _pickBody = _crRng.Next(2) == 0 ? "male" : "female";
        _pickLook = Creator.Random(_pickRace, _pickBody == "female", _crRng);
        if (_crNameAuto || NameProblem(_pickName) != null) { _pickName = RandomHeroName(_crRng); _crNameAuto = true; }
        ShowCreate();
    }
    void CrGear() { _crGear = !_crGear; ShowCreate(); }
    /// <summary>Begin: a valid name makes the hero (Main: OnNew, then the look and body from PickedLook / PickedBody).</summary>
    void CrBegin()
    {
        var why = NameProblem(_pickName);
        if (why != null) { Note(why, new Color(1f, .7f, .5f)); return; }
        _pickName = CleanHeroName(_pickName); _pickLook.V = 1; _pickLook.Clean();
        CloseNoUnpause(); OnNew?.Invoke(_pickClass, _pickName, _pickRace);
    }
    static readonly Random _crRng = new();

    /// <summary>Creator keys and pad buttons (from CreatorPreview._UnhandledInput, so a focused button or the name box gets them first).</summary>
    bool CrKey(InputEvent e)
    {
        if (!CreateOpen) return false;
        bool typing = GetViewport().GuiGetFocusOwner() is LineEdit;
        if (e is InputEventJoypadButton { Pressed: true } jb)
            switch (jb.ButtonIndex)
            {
                case JoyButton.B: ShowTitle(); return true;
                case JoyButton.Y: Sfx.Play("click"); CrRandomLook(); return true;
                case JoyButton.X: Sfx.Play("click"); CrGear(); return true;
                case JoyButton.Start: CrBegin(); return true;
            }
        if (e is not InputEventKey { Pressed: true, Echo: false } k) return false;
        if (k.Keycode == Key.Escape) { if (typing) GetViewport().GuiReleaseFocus(); else ShowTitle(); return true; }
        if (k.Keycode is Key.Enter or Key.KpEnter) { CrBegin(); return true; }
        if (typing) return false;
        switch (k.Keycode)
        {
            case Key.Pageup: case Key.Bracketleft: CrTabStep(-1); return true;
            case Key.Pagedown: case Key.Bracketright: CrTabStep(1); return true;
            case Key.R: Sfx.Play("click"); if (k.ShiftPressed) CrRandomAll(); else CrRandomLook(); return true;
            case Key.G: Sfx.Play("click"); CrGear(); return true;
        }
        return false;
    }

    /// <summary>New hero for the selected slot: race, class, body, face, hair, skin and name, with a live preview.</summary>
    static FontVariation? _crCapFont, _crHeadFont;
    public void ShowCreate()
    {
        using var _w = Work("ShowCreate");
        InGame = false; Input.MouseMode = Input.MouseModeEnum.Visible; { using var _ci = Work("Creator.Init"); Creator.Init(); }
        if (_pickLook.V == 0) _pickLook = Creator.Fresh();
        bool kc = Creator.Kc;
        if (!CrTabs.Any(t => t.id == _crTab)) _crTab = "origin";
        if (kc && !Creator.SkinFits(_pickRace, _pickLook.Skin)) _pickLook.Skin = "";
        // the preview outlives the window rebuild: taken out before Frame frees the old window, put back into the new one
        var keep = _crPrev != null && IsInstanceValid(_crPrev) && !_crPrev.IsQueuedForDeletion() ? _crPrev : null;
        keep?.GetParent()?.RemoveChild(keep);
        var v = Frame("title", $"NEW HERO - SLOT {Game.Slot + 1}", new Vector2(1060, 640), ShowCreate);
        var look = _pickLook; bool female = _pickBody == "female";

        void Cap(Node p, string t) { var l = Lbl(t, 13, Gold, p); l.AddThemeFontOverride("font", _crCapFont ??= new FontVariation { BaseFont = ThemeDB.FallbackFont, SpacingGlyph = 3 }); p.AddChild(new ColorRect { Color = Line with { A = .6f }, CustomMinimumSize = new Vector2(0, 1), MouseFilter = Control.MouseFilterEnum.Ignore }); }
        // a set of buttons where one is chosen: picking restyles them in place and refreshes the preview
        void Group(Node parent, IReadOnlyList<string> labels, int cur, Action<int> set, int columns = 0, int font = 14, IReadOnlyList<string>? tips = null)
        {
            Container box;
            if (columns > 0) { var g = new GridContainer { Columns = columns, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; g.AddThemeConstantOverride("h_separation", 4); g.AddThemeConstantOverride("v_separation", 3); box = g; }
            else { var f = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; f.AddThemeConstantOverride("h_separation", 4); f.AddThemeConstantOverride("v_separation", 4); box = f; }
            parent.AddChild(box);
            var btns = new List<Button>();
            for (int i = 0; i < labels.Count; i++)
            {
                int k = i; Button b = null!;
                b = Btn(labels[i], () => { set(k); for (int j = 0; j < btns.Count; j++) CrStyle(btns[j], j == k); CrDirty(); });
                b.FocusMode = Control.FocusModeEnum.All;   // Tab / arrows + Enter, and the pad's D-pad + A
                b.AddThemeFontSizeOverride("font_size", font); b.CustomMinimumSize = new Vector2(columns > 0 ? 0 : 64, 28); if (columns > 0) b.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                if (tips != null && i < tips.Count && tips[i] != "") b.TooltipText = tips[i];
                b.ClipText = columns > 0; CrStyle(b, i == cur); box.AddChild(b); btns.Add(b);
            }
        }
        void Slider(Node parent, string name, int val, Action<int> set, string tip = "")
        {
            var h = new HBoxContainer(); h.AddThemeConstantOverride("separation", 8); parent.AddChild(h);
            var nl = Lbl(name, 15, Parch, h); nl.CustomMinimumSize = new Vector2(96, 0); nl.VerticalAlignment = VerticalAlignment.Center;
            var sl = new HSlider { MinValue = -100, MaxValue = 100, Step = 5, Value = val, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, CustomMinimumSize = new Vector2(160, 24), FocusMode = Control.FocusModeEnum.All, TooltipText = tip };
            StyleSlider(sl); h.AddChild(sl);
            var vl = Lbl(val.ToString("+0;-0;0"), 14, GoldC, h); vl.CustomMinimumSize = new Vector2(40, 0); vl.HorizontalAlignment = HorizontalAlignment.Right; vl.VerticalAlignment = VerticalAlignment.Center;
            sl.ValueChanged += x => { int n = (int)Math.Round(x); set(n); vl.Text = n.ToString("+0;-0;0"); CrDirty(); };
        }
        // colour swatches: the own colour first ("" in the look), the data swatches, then (pick) a free colour picker
        void Colours(Node parent, Color own, IEnumerable<string> swatches, string cur, Action<string> set, bool pick = true, string ownTip = "The race's own colour")
        {
            var f = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; f.AddThemeConstantOverride("h_separation", 4); f.AddThemeConstantOverride("v_separation", 4); parent.AddChild(f);
            var list = new List<(string hex, Color c)> { ("", own) };
            foreach (var s in swatches) if (Creator.TryHex(s, out var c) && !list.Any(x => x.hex == s) && !c.IsEqualApprox(own)) list.Add((s, c));
            var btns = new List<Button>(); ColorPickerButton? picker = null;
            void Mark(string now)
            {
                for (int j = 0; j < btns.Count; j++)
                {
                    bool on = list[j].hex == now; var c = list[j].c;
                    StyleBoxFlat Sb(Color border, int w) => new() { BgColor = c, BorderColor = border, BorderWidthLeft = w, BorderWidthRight = w, BorderWidthTop = w, BorderWidthBottom = w, CornerRadiusTopLeft = 3, CornerRadiusTopRight = 3, CornerRadiusBottomLeft = 3, CornerRadiusBottomRight = 3 };
                    var n = Sb(on ? Colors.White : new Color(0, 0, 0, .7f), on ? 3 : 1);
                    btns[j].AddThemeStyleboxOverride("normal", n); btns[j].AddThemeStyleboxOverride("pressed", n); btns[j].AddThemeStyleboxOverride("hover", Sb(Gold, 2)); btns[j].AddThemeStyleboxOverride("focus", Sb(UiTheme.Highlight, 3));
                }
            }
            for (int i = 0; i < list.Count; i++)
            {
                int k = i; var b = Btn(i == 0 ? "D" : "", () => { set(list[k].hex); Mark(list[k].hex); if (picker != null) picker.Color = list[k].c; CrDirty(); }, true);
                b.FocusMode = Control.FocusModeEnum.All;
                b.CustomMinimumSize = new Vector2(28, 26); b.TooltipText = i == 0 ? ownTip : "#" + list[i].hex;
                b.AddThemeColorOverride("font_color", list[i].c.Luminance > .5f ? Colors.Black : Colors.White); f.AddChild(b); btns.Add(b);
            }
            if (pick)
            {
                picker = new ColorPickerButton { Color = Creator.TryHex(cur, out var cc) ? cc : own, EditAlpha = false, CustomMinimumSize = new Vector2(64, 26), FocusMode = Control.FocusModeEnum.None, TooltipText = "Any colour" };
                picker.ColorChanged += c => { string hex = Creator.ToHex(c); set(hex); Mark(hex); CrDirty(); };
                f.AddChild(picker);
            }
            Mark(cur);
        }
        List<string> Names(IEnumerable<Creator.KcPart> l) => l.Select(p => p.Name).ToList();

        // ---- top: tabs, then back (the first focus goes to a tab, not to Back)
        var top = new HBoxContainer(); top.AddThemeConstantOverride("separation", 4); v.AddChild(top);
        foreach (var (id, label) in CrTabs)
        {
            string t = id; var tb = Btn(label, () => CrTab(t), true); tb.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; tb.CustomMinimumSize = new Vector2(0, 30);
            tb.FocusMode = Control.FocusModeEnum.All; CrStyle(tb, id == _crTab); top.AddChild(tb);
        }
        var back = Btn("Back", ShowTitle, true); back.TooltipText = "Back to heroes (Esc / B)"; back.FocusMode = Control.FocusModeEnum.All; top.AddChild(back);
        PadTabs(CrTabs.Select(t => ((Action)(() => CrTab(t.id)), t.id == _crTab)));   // LB / RB step through the tabs

        var sc = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true }; v.AddChild(sc);
        var body = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; body.AddThemeConstantOverride("separation", 6); sc.AddChild(body);
        Label? head = null;   // the big "RACE CLASS" line over the preview
        var rr = Races.Get(_pickRace);
        string sample = Creator.Root.TryGetProperty("voiceSample", out var vs) && vs.ValueKind == System.Text.Json.JsonValueKind.String ? vs.GetString() ?? "hurt" : "hurt";
        void Voice(Node p)
        {
            Cap(p, "VOICE");
            Group(p, Creator.Voices.Select(x => x.name).ToList(), Math.Clamp(look.Voice, 0, Creator.Voices.Count - 1), i => { look.Voice = i; Sfx.Voice(sample, .8f, Creator.Voices[i].pitch); });
            Row(p, "The voice sets the pitch of your hero's grunts and cries. Picking one plays a sample.", Dim, 13);
        }

        switch (_crTab)
        {
            case "origin":
            {
                var info = new VBoxContainer(); info.AddThemeConstantOverride("separation", 4);
                void Info()
                {
                    foreach (var c in info.GetChildren()) { info.RemoveChild(c); c.QueueFree(); }
                    var rd = Races.Get(_pickRace); var cd = Classes.Get(_pickClass);
                    if (head != null) head.Text = $"{rd.Name.ToUpper()}  {cd.Name.ToUpper()}";
                    void Stats(string title, Dictionary<string, int> attr, Dictionary<string, float> mods, string extra)
                    {
                        Cap(info, title);
                        var fl = new HFlowContainer(); fl.AddThemeConstantOverride("h_separation", 12); fl.AddThemeConstantOverride("v_separation", 2); info.AddChild(fl);
                        foreach (var kv in attr) { var h = new HBoxContainer(); h.AddThemeConstantOverride("separation", 4); fl.AddChild(h); Lbl((kv.Value > 0 ? "+" : "") + kv.Value, 13, Gold, h); Lbl(kv.Key, 13, Parch, h); }
                        if (extra != "") Lbl(extra, 13, Parch, fl);
                        foreach (var kv in mods) Lbl(TreeDb.StatText(kv.Key, kv.Value), 13, Dim, fl);
                    }
                    Cap(info, rd.Name.ToUpper()); Row(info, rd.Desc, Parch, 14);
                    Stats("RACE BONUSES", rd.Attr, rd.Mods, rd.Pts > 0 ? $"+{rd.Pts} skill point" : "");
                    foreach (var p in rd.Passives) Row(info, $"Racial passive - {p.Name}: {(p.Desc != "" ? p.Desc + " " : "")}({string.Join(", ", p.Mods.Select(kv => TreeDb.StatText(kv.Key, kv.Value)))})", Parch, 13);
                    Cap(info, cd.Name.ToUpper()); Row(info, cd.Desc, Parch, 14);
                    ClassGuideRows(info, cd, 13);   // A-17: role, weapon, resource, signature skills (data/classes.json "guide")
                    Stats("CLASS BONUSES", cd.Attr, cd.Mods, "");
                    foreach (var p in cd.Passives) Row(info, $"{p.Name}: {string.Join(", ", p.Mods.Select(kv => TreeDb.StatText(kv.Key, kv.Value)))}", Parch, 13);
                    Row(info, $"Weapon: {(cd.Wt == "unarmed" ? "bare fists" : $"{cd.WName} ({Weapons.Get(cd.Wt).Name}{(cd.Shield ? " and shield" : "")})")}" + (cd.Gear.Count > 0 ? "   Outfit: " + string.Join(", ", cd.Gear.Values.Select(g => g.n)) : ""), Parch, 13);
                    Row(info, "Starting skills: " + string.Join(", ", cd.Skills.Select(s => Skills.Get(s)?.Name ?? s)), Parch, 13);
                }
                var races = Races.All.ToList(); var classes = Classes.All.ToList();
                Cap(body, "RACE");
                Group(body, races.Select(r => r.Name).ToList(), races.FindIndex(r => r.Id == _pickRace), i =>
                {
                    _pickRace = races[i].Id;
                    if (!Creator.SkinFits(_pickRace, look.Skin)) look.Skin = "";   // a skin from the old race's palette goes back to the new race's own
                    Info();
                }, 3, 14, races.Select(r => r.Desc).ToList());
                Cap(body, "CLASS");
                Group(body, classes.Select(c => c.Name).ToList(), classes.FindIndex(c => c.Id == _pickClass), i => { _pickClass = classes[i].Id; Info(); }, 4, 14, classes.Select(c => c.Desc).ToList());
                body.AddChild(info); Later(info, Info);   // (the race and class texts on the next frame: the creator opens a frame sooner)
                break;
            }
            case "body":
            {
                Cap(body, "BODY TYPE");
                var ids = new[] { "male", "female" };
                Group(body, new[] { "Male", "Female" }, female ? 1 : 0, i =>
                {
                    _pickBody = ids[i];
                    if (!kc && look.Hair != HeroLook.Bald && look.Hair >= Avatar.HairFiles(i == 1).Count) look.Hair = 0;   // realistic: the other body has its own hair list
                }, 2, 15, kc ? new[] { "Short tufted hair by default", "Long hair with a ponytail by default" } : null);
                Cap(body, "PROPORTIONS");
                Slider(body, "Height", look.Height, x => look.Height = x, "Taller or shorter (the whole body)");
                Slider(body, "Build", look.Build, x => look.Build = x, "Slimmer or stockier (the whole body)");
                if (!kc) Slider(body, "Shoulders", look.Shoulders, x => look.Shoulders = x);
                Slider(body, "Legs", look.Legs, x => look.Legs = x, "Shorter or longer legs");
                Slider(body, "Head size", look.Head, x => look.Head = x, "A smaller or bigger head");
                Row(body, kc ? $"0 is the {rr.Name}'s own build. Gear follows every slider." : $"0 is the {rr.Name}'s own build. Height and build scale the whole body; shoulders and legs move bones; gear follows all of them.", Dim, 13);
                if (kc) Voice(body);
                break;
            }
            case "face" when kc:
            {
                Cap(body, "HEAD SHAPE"); Group(body, Names(Creator.KcFace), Math.Clamp(look.Face, 0, Creator.KcFace.Count - 1), i => look.Face = i);
                Cap(body, "EYES"); Group(body, Names(Creator.KcEyes), Math.Clamp(look.Eyes, 0, Creator.KcEyes.Count - 1), i => look.Eyes = i);
                Slider(body, "Eye size", look.EyeSize, x => look.EyeSize = x);
                Cap(body, "EYE COLOUR"); Colours(body, rr.Look.Eyes, Creator.Swatches("eyes"), look.EyeCol, s => look.EyeCol = s);
                Cap(body, "BROWS"); Group(body, Names(Creator.KcBrows), Math.Clamp(look.Brows, 0, Creator.KcBrows.Count - 1), i => look.Brows = i);
                Cap(body, "MOUTH"); Group(body, Names(Creator.KcMouth), Math.Clamp(look.Mouth, 0, Creator.KcMouth.Count - 1), i => look.Mouth = i);
                Cap(body, "CHEEKS"); Group(body, Names(Creator.KcCheeks), Math.Clamp(look.Mark, 0, Creator.KcCheeks.Count - 1), i => look.Mark = i);
                Cap(body, "CHEEK COLOUR"); Colours(body, Color.FromHtml("f29486"), Creator.KcCheekSwatches(), look.MarkCol, s => look.MarkCol = s, true, "The usual rosy cheeks");
                Row(body, "D is the race's own colour. The last button opens a free colour picker.", Dim, 13);
                break;
            }
            case "face":
            {
                Cap(body, "FACE SHAPE"); Group(body, Creator.Face.Select(p => p.Name).ToList(), Math.Clamp(look.Face, 0, Creator.Face.Count - 1), i => look.Face = i);
                Cap(body, "EYES"); Group(body, Creator.Eyes.Select(p => p.Name).ToList(), Math.Clamp(look.Eyes, 0, Creator.Eyes.Count - 1), i => look.Eyes = i);
                Slider(body, "Eye size", look.EyeSize, x => look.EyeSize = x);
                Cap(body, "EYE COLOUR"); Colours(body, rr.Look.Eyes, Creator.Swatches("eyes"), look.EyeCol, s => look.EyeCol = s);
                Cap(body, "BROWS"); Group(body, Creator.Brows.Select(p => p.Name).ToList(), Math.Clamp(look.Brows, 0, Creator.Brows.Count - 1), i => look.Brows = i);
                Cap(body, "MOUTH"); Group(body, Creator.Mouth.Select(p => p.Name).ToList(), Math.Clamp(look.Mouth, 0, Creator.Mouth.Count - 1), i => look.Mouth = i);
                break;
            }
            case "hair" when kc:
            {
                var labels = Creator.KcHair.Select(h => h.Name).ToList(); if (Creator.BaldAllowed) labels.Add("Bald");
                int cur = Creator.KcHairIndex(look.Hair); if (cur >= Creator.KcHair.Count && !Creator.BaldAllowed) cur = 0;
                Cap(body, "HAIR STYLE");
                Group(body, labels, cur, i => look.Hair = i >= Creator.KcHair.Count ? HeroLook.Bald : i, 0, 14,
                    labels.Select((_, i) => i == 0 ? "The body's own hair: short tufts (male) or long with a ponytail (female)" : "").ToList());
                Cap(body, "HAIR COLOUR"); Colours(body, rr.Look.Hair, Creator.Swatches("hair"), look.HairCol, s => look.HairCol = s);
                Cap(body, "SKIN TONE"); Colours(body, rr.Look.Skin, Creator.SkinTones(_pickRace), look.Skin, s => look.Skin = s, false);
                Row(body, $"D is the {rr.Name}'s own colour. Skin tones are the {rr.Name}'s own; hair colour has a free colour picker (the last button). Helmets and hoods hide the hair in game.", Dim, 13);
                break;
            }
            case "hair":
            {
                var hairs = Creator.HairList(female); var labels = hairs.Select(h => h.label).ToList(); if (Creator.BaldAllowed) labels.Add("Bald");
                int cur = look.Hair >= hairs.Count ? (Creator.BaldAllowed ? hairs.Count : 0) : Math.Max(0, look.Hair);
                Cap(body, "HAIR STYLE");
                if (labels.Count > 0) Group(body, labels, cur, i => look.Hair = i >= hairs.Count ? HeroLook.Bald : i);
                Cap(body, "HAIR COLOUR"); Colours(body, rr.Look.Hair, Creator.Swatches("hair"), look.HairCol, s => look.HairCol = s);
                Cap(body, "SKIN TONE"); Colours(body, rr.Look.Skin, Creator.SkinTones(_pickRace), look.Skin, s => look.Skin = s, false);
                Row(body, "D is the race's own colour. Hair colour has a free colour picker (the last button).", Dim, 13);
                break;
            }
            default:
            {
                Cap(body, "MARKINGS"); Group(body, Creator.Marks.Select(m => m.Name).ToList(), Math.Clamp(look.Mark, 0, Creator.Marks.Count - 1), i => look.Mark = i);
                Cap(body, "MARKING COLOUR"); Colours(body, Creator.MarkColor(new HeroLook { V = 1, Mark = look.Mark }), Creator.Swatches("mark"), look.MarkCol, s => look.MarkCol = s);
                Voice(body);
                break;
            }
        }

        // ---- name and begin
        var foot = new VBoxContainer(); foot.AddThemeConstantOverride("separation", 6); v.AddChild(foot); Cap(foot, "NAME");
        var nameRow = new HBoxContainer(); nameRow.AddThemeConstantOverride("separation", 6); foot.AddChild(nameRow);
        var name = new LineEdit { Text = _pickName, PlaceholderText = "Name your hero", CustomMinimumSize = new Vector2(0, 34), MaxLength = 16, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        name.AddThemeStyleboxOverride("normal", UiTheme.Box(new Color(.02f, .018f, .015f, .95f), Line with { A = .5f }, 1, 10, 4, 0));
        name.AddThemeStyleboxOverride("focus", UiTheme.Box(new Color(.03f, .025f, .02f, .98f), Gold, 2, 10, 4, 0));
        name.AddThemeColorOverride("font_color", Parch); nameRow.AddChild(name);
        var dice = Btn("Random name", () => { }, true); dice.FocusMode = Control.FocusModeEnum.All; dice.TooltipText = "A random fantasy name"; dice.CustomMinimumSize = new Vector2(0, 34); nameRow.AddChild(dice);
        var why = Lbl("", 13, new Color(1f, .7f, .5f), foot); why.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        var go = Btn("Begin the journey", CrBegin); go.FocusMode = Control.FocusModeEnum.All; go.CustomMinimumSize = new Vector2(0, 46); go.AddThemeFontSizeOverride("font_size", 20); foot.AddChild(go);
        var gn = UiTheme.Box(new Color(1f, 1f, 1f, .16f), Gold, 1, 12, 6, 6); var gh = UiTheme.Box(new Color(1f, 1f, 1f, .3f), Colors.White, 1, 12, 6, 12);
        var gd = UiTheme.Box(new Color(.25f, .22f, .18f, .9f), Line with { A = .5f }, 1, 12, 6, 0);
        go.AddThemeStyleboxOverride("normal", gn); go.AddThemeStyleboxOverride("hover", gh); go.AddThemeStyleboxOverride("pressed", gn); go.AddThemeStyleboxOverride("focus", gh); go.AddThemeStyleboxOverride("disabled", gd);
        foreach (var cn in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_focus_color" }) go.AddThemeColorOverride(cn, new Color(.08f, .05f, .02f));
        go.AddThemeColorOverride("font_disabled_color", Dim);
        void CheckName()
        {
            var problem = NameProblem(_pickName); string clean = CleanHeroName(_pickName);
            string dup = "";
            for (int i = 0; i < Game.MaxSlots && problem == null; i++)
                if (i != Game.Slot && Game.Peek(i) is { } other && string.Equals(other.Name, clean, StringComparison.OrdinalIgnoreCase)) dup = $"Another hero in this save is already called {other.Name} (allowed, but easy to mix up).";
            why.Text = problem ?? dup; why.Visible = why.Text != "";
            go.Disabled = problem != null; go.TooltipText = problem ?? "Make this hero and enter the world (Enter / Start)";
        }
        name.TextChanged += s => { _pickName = s; _crNameAuto = false; CheckName(); };
        name.TextSubmitted += _ => CrBegin();
        dice.Pressed += () => { _pickName = RandomHeroName(_crRng); _crNameAuto = true; name.Text = _pickName; CheckName(); CrDirty(); };
        CheckName();

        // ---- right: the live preview, its title, Random / Reset / Gear
        var vp = GetViewport().GetVisibleRect().Size; float leftW = Mathf.Min(460, vp.X - 80);
        var area = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, AnchorRight = 1, AnchorBottom = 1, OffsetLeft = 40 + leftW + 16, OffsetRight = -24, OffsetTop = 24, OffsetBottom = -24 };
        _panel?.AddChild(area);
        var frame = new Panel { MouseFilter = Control.MouseFilterEnum.Ignore }; frame.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        frame.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(.03f, .03f, .04f, .9f), Line with { A = .7f }, 1, 0, 0, 0)); area.AddChild(frame);
        _crPrev = keep ?? new CreatorPreview { Name = "CreatorPreview" };
        _crPrev.AnchorRight = 1; _crPrev.AnchorBottom = 1; _crPrev.OffsetLeft = 2; _crPrev.OffsetTop = 2; _crPrev.OffsetRight = -2; _crPrev.OffsetBottom = -2;
        _crPrev.Keys = CrKey;
        area.AddChild(_crPrev);
        head = Lbl($"{rr.Name.ToUpper()}  {Classes.Get(_pickClass).Name.ToUpper()}", 22, Gold, area); head.Position = new Vector2(16, 10); head.MouseFilter = Control.MouseFilterEnum.Ignore;
        head.AddThemeFontOverride("font", _crHeadFont ??= new FontVariation { BaseFont = ThemeDB.FallbackFont, SpacingGlyph = 4 }); head.AddThemeColorOverride("font_outline_color", new Color(.08f, .04f, .02f)); head.AddThemeConstantOverride("outline_size", 5);
        var bar = new HBoxContainer { AnchorTop = 1, AnchorBottom = 1, AnchorRight = 1, OffsetLeft = 12, OffsetRight = -12, OffsetTop = -44, OffsetBottom = -10 }; bar.AddThemeConstantOverride("separation", 6); area.AddChild(bar);
        Button Bar(string text, string tip, Action a) { var b = Btn(text, a, true); b.TooltipText = tip; b.FocusMode = Control.FocusModeEnum.All; b.CustomMinimumSize = new Vector2(0, 32); bar.AddChild(b); return b; }
        bool pad = Inputs.UsingPad;
        Bar("Random look", $"A random body, face, hair and colours; keeps the race and class ({(pad ? "Y" : "R")})", CrRandomLook);
        Bar("Random all", $"A random race, class, body type and look too{(pad ? "" : " (Shift+R)")}", CrRandomAll);
        Bar("Reset", "Back to the race's own look", () => { _pickLook = Creator.Fresh(); ShowCreate(); });
        Bar(_crGear ? "Outfit: class" : "Outfit: none", $"Show the class's starting outfit and weapon, or plain clothes ({(pad ? "X" : "G")})", CrGear);
        bar.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore });
        // the key hint sits on its own line just above the buttons, right-aligned: at the end of the button row it ran off the right edge
        var hint = Lbl(pad ? "RS turn  LT/RT zoom  LB/RB tabs  Start begin" : "Drag or Q/E turn  Wheel or +/- zoom  PgUp/PgDn tabs", 13, Dim, area);
        hint.AnchorLeft = 0; hint.AnchorRight = 1; hint.AnchorTop = 1; hint.AnchorBottom = 1; hint.OffsetLeft = 12; hint.OffsetRight = -14; hint.OffsetTop = -66; hint.OffsetBottom = -46;
        hint.HorizontalAlignment = HorizontalAlignment.Right; hint.MouseFilter = Control.MouseFilterEnum.Ignore;
        _crPrev.Request(CrStats());   // (never in the frame the window is built: the hero is made over the next frames, CreatorPreview.Rebuild)
        if (keep == null) _crPrev.ZoomTo = CrZoomFor(_crTab);
    }
}

/// <summary>
/// The creator's live preview: the hero (a real Avatar, dressed) on a turntable in its own small 3D world, drawn into the window.
/// Drag with the mouse, push the right stick or hold Q / E to turn it; the wheel, the triggers or + / - zoom between the whole body
/// and the face. Request() asks for a new hero; it is rebuilt at most every 70 ms, so a slider drag stays smooth. Keys: the creator's
/// own key and pad handler (Ui.CrKey), called for input nothing else in the window used.
/// </summary>
public partial class CreatorPreview : Control
{
    SubViewport _vp = null!; Node3D _turn = null!; Camera3D _cam = null!; Avatar? _av; Label? _msg;
    PlayerStats? _want; bool _dirty, _drag, _kay; float _wait, _headY = 1.6f, _scale = 1f, _crown = 1.8f; int _headBone = -1;
    public float Yaw, Zoom, ZoomTo;
    public Func<InputEvent, bool>? Keys;
    /// <summary>See-through background (set before it enters the tree): the title screen shows the selected hero over its dusk backdrop.</summary>
    public bool Clear;
    static float P(string k, float d) => Creator.Num("preview", k, d);

    public override void _Ready()
    {
        using var _w = Ui.Work("CreatorPreview setup");
        Modulate = Colors.Transparent;   // faded in when the first hero stands (FinishBuild)
        MouseFilter = MouseFilterEnum.Stop; ClipContents = true; MouseDefaultCursorShape = CursorShape.Drag;
        Yaw = P("startYaw", .35f);
        var c = new SubViewportContainer { Stretch = true, MouseFilter = MouseFilterEnum.Ignore }; c.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect); AddChild(c);
        _vp = new SubViewport { OwnWorld3D = true, TransparentBg = false, Msaa3D = Viewport.Msaa.Msaa4X, RenderTargetUpdateMode = SubViewport.UpdateMode.Always, GuiDisableInput = true, Size = new Vector2I(640, 640) };
        c.AddChild(_vp);
        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Creator.Col("preview", "back", "0b0c10"),
            AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Creator.Col("preview", "ambient", "8a8fa0"), AmbientLightEnergy = P("ambientEnergy", .55f),
            TonemapMode = Godot.Environment.ToneMapper.Filmic,
        };
        if (Clear) { _vp.TransparentBg = true; env.BackgroundMode = Godot.Environment.BGMode.ClearColor; }
        _vp.AddChild(new WorldEnvironment { Environment = env });
        // the camera stands at -Z looking +Z (the hero faces -Z): key light from the camera's side and above, a cool fill, a rim from behind
        _vp.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-38, 150, 0), LightColor = Creator.Col("preview", "key", "fff0dc"), LightEnergy = P("keyEnergy", 1.35f), ShadowEnabled = true });
        _vp.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-12, -145, 0), LightColor = Creator.Col("preview", "fill", "9ab4e0"), LightEnergy = P("fillEnergy", .45f) });
        _vp.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-28, 25, 0), LightColor = Creator.Col("preview", "rim", "c8d8ff"), LightEnergy = P("rimEnergy", .8f) });
        _vp.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = .85f, BottomRadius = .9f, Height = .06f, RadialSegments = 40 }, Position = new Vector3(0, -.03f, 0), MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(.09f, .085f, .08f), Roughness = .9f } });
        _turn = new Node3D { Name = "Turntable" }; _vp.AddChild(_turn);
        _cam = new Camera3D { Fov = Mathf.Clamp(P("fov", 30f), 10f, 70f), Near = .05f, Far = 40f, Rotation = new Vector3(0, Mathf.Pi, 0), Position = new Vector3(0, 1f, -4.5f), Current = true };
        _vp.AddChild(_cam);
        if (!Avatar.Available)
        {
            Modulate = Colors.White;
            _msg = new Label { Text = "The character models are not installed.", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
            _msg.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect); AddChild(_msg);
        }
    }

    /// <summary>Show this hero (race, class, body, look and worn gear). now: build it this frame instead of after the short wait.</summary>
    public void Request(PlayerStats ps, bool now = false) { _want = ps; _dirty = true; if (now) _wait = 0; else if (_av == null) _wait = Mathf.Max(_wait, .05f); }   // (the first hero: a frame after the window)

    // the new hero is made over two frames (body this frame, hidden; clothes and the swap the next), so one rebuild never costs a whole
    // stutter: building and dressing in one frame made 239 ms frames while the creator's tabs and random looks were clicked (autoplay round 6)
    Avatar? _building; PlayerStats? _buildPs; Appearance? _buildAp;
    void Rebuild()
    {
        if (_want == null || !Avatar.Available || _turn == null) return;
        var ps = _want; using var _w = Ui.Work("preview hero build");
        try
        {
            if (_building != null && IsInstanceValid(_building)) { _building.GetParent()?.RemoveChild(_building); _building.QueueFree(); }
            var ap = Races.Look(ps);
            var av = new Avatar { Name = "Avatar", Visible = false }; _turn.AddChild(av);
            av.Build(ap, ps.Name);
            _building = av; _buildPs = ps; _buildAp = ap;
        }
        catch (Exception e) { GD.PrintErr("[CREATOR] preview: " + e.Message); _building = null; }
    }
    void FinishBuild()
    {
        var av = _building; var ps = _buildPs; var ap = _buildAp; _building = null;
        if (av == null || !IsInstanceValid(av) || ps == null || ap == null) return;
        using var _w = Ui.Work("preview hero dress");
        try
        {
            av.Dress(s => ps.Eq.GetValueOrDefault(s), ps.WType(), Classes.Get(ps.Class).Tunic);
            if (_av != null && IsInstanceValid(_av)) { _av.GetParent()?.RemoveChild(_av); _av.QueueFree(); }   // the old one goes only once the new one stands
            av.Visible = true;
            if (Modulate.A < .99f) { var tw = CreateTween(); tw.TweenProperty(this, "modulate", Colors.White, .25f); }
            _av = av; _scale = ap.Height * ap.HeadScale; _headBone = av.Skel?.FindBone("Head") ?? -1; _headY = 1.56f * ap.Height;
            // chibi heroes: the head top is kaykit.height (x race and creator height; a bigger head adds a little), the face sits well below it
            _kay = av.IsKay; _crown = Avatar.KayHeight * ap.Height * (1f + (ap.HeadScale - 1f) * .35f);
        }
        catch (Exception e) { GD.PrintErr("[CREATOR] preview: " + e.Message); }
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is InputEventMouseButton mb)
        {
            if (mb.ButtonIndex is MouseButton.Left or MouseButton.Right) { _drag = mb.Pressed; AcceptEvent(); }
            else if (mb.Pressed && mb.ButtonIndex == MouseButton.WheelUp) { ZoomTo = Mathf.Clamp(ZoomTo + P("wheelZoom", .2f), 0, 1); AcceptEvent(); }
            else if (mb.Pressed && mb.ButtonIndex == MouseButton.WheelDown) { ZoomTo = Mathf.Clamp(ZoomTo - P("wheelZoom", .2f), 0, 1); AcceptEvent(); }
        }
        else if (e is InputEventMouseMotion mm && _drag) { Yaw += mm.Relative.X * P("dragTurn", .01f); AcceptEvent(); }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!IsVisibleInTree() || Keys == null) return;
        if (Keys(e)) GetViewport().SetInputAsHandled();
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        if (_building != null) FinishBuild();   // (the frame after Rebuild)
        else if (_dirty) { _wait -= dt; if (_wait <= 0) { _dirty = false; _wait = .07f; Rebuild(); } }
        if (!IsVisibleInTree() || _cam == null) return;
        if (Inputs.UsingPad)
        {
            float rx = Inputs.PadAxis(JoyAxis.RightX); if (Mathf.Abs(rx) > .25f) Yaw += rx * P("stickTurn", 2.6f) * dt;
            float z = Inputs.PadAxis(JoyAxis.TriggerRight) - Inputs.PadAxis(JoyAxis.TriggerLeft);
            if (Mathf.Abs(z) > .15f) ZoomTo = Mathf.Clamp(ZoomTo + z * P("triggerZoom", 1.4f) * dt, 0, 1);
        }
        if (GetViewport().GuiGetFocusOwner() is not LineEdit && DisplayServer.WindowIsFocused())
        {   // keyboard: Q / E turn, + / - zoom (not while typing the name)
            float turn = (Input.IsKeyPressed(Key.E) ? 1f : 0f) - (Input.IsKeyPressed(Key.Q) ? 1f : 0f);
            if (turn != 0) Yaw += turn * P("keyTurn", 2.2f) * dt;
            float zm = (Input.IsKeyPressed(Key.Equal) || Input.IsKeyPressed(Key.KpAdd) ? 1f : 0f) - (Input.IsKeyPressed(Key.Minus) || Input.IsKeyPressed(Key.KpSubtract) ? 1f : 0f);
            if (zm != 0) ZoomTo = Mathf.Clamp(ZoomTo + zm * P("keyZoom", 1.2f) * dt, 0, 1);
        }
        Zoom = Mathf.Lerp(Zoom, ZoomTo, 1f - Mathf.Exp(-10f * dt));
        _turn.Rotation = new Vector3(0, Yaw, 0);
        // the head's real height (it moves with the race, the height slider and the idle sway), smoothed
        if (_av != null && IsInstanceValid(_av) && _av.Skel is { } sk && _headBone >= 0 && sk.IsInsideTree())
            _headY = Mathf.Lerp(_headY, (sk.GlobalTransform * sk.GetBoneGlobalPose(_headBone).Origin).Y, 1f - Mathf.Exp(-6f * dt));
        float half = Mathf.Tan(Mathf.DegToRad(_cam.Fov) * .5f), aspect = Size.Y > 1 ? Size.X / Size.Y : 1f;
        float top, faceD, faceY;
        if (_kay)
        {   // chibi: the big head sits on top; frame from the head top, look at the face well below it
            float h = _crown / Mathf.Max(.1f, Avatar.KayHeight);   // the hero's height factor
            top = _crown + P("kcCrownPad", .12f) * h;
            faceY = _crown - P("kcFaceDown", .33f) * h; faceD = Mathf.Max(.5f, P("kcFaceDist", 1.75f) * h);
        }
        else
        {
            top = _headY + .3f * _scale;                                   // crown of the head, with hair
            faceD = Mathf.Max(.3f, P("faceDist", .72f) * _scale); faceY = _headY + P("faceUp", .045f) * _scale;
        }
        float fullD = (top * .5f + P("margin", .16f)) / half; if (aspect < .62f) fullD *= .62f / aspect;   // a narrow window: step back so the arms fit
        faceD = Mathf.Min(faceD, fullD);
        float d = fullD * Mathf.Pow(faceD / fullD, Zoom), y = Mathf.Lerp(top * .5f, faceY, Zoom);
        _cam.Position = new Vector3(0, y, -d);
    }
}
