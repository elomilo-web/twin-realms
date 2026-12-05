using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// The dev menu (/dev or /tune in the command bar; admins, own world only): every tunable value of the game in one panel, found automatically
/// (scripts/dev/DevTunables.cs), in plain words. Left: "Start here" (the most useful knobs), "Changed", then the categories (Look &amp; Light,
/// Sky &amp; Weather, World &amp; Terrain ...) and their groups; right: one row per value with its plain name, a coloured dot (green = instant,
/// blue = rebuilds part of the world, amber = after a restart), the control (slider + number box, a tick box, a colour picker), "range"
/// (the slider's min / max), the default and "reset". The help sentence sits under the name; a group's own notes are in "About this section".
/// The search box filters every row. Edits save to user://dev_tuning.json. Export writes only the changed values in the data/tuning.json shape.
/// The world row: "Rebuild world now", "Auto rebuild" (scripts/dev/WorldLab.cs rebuilds blocks, terrain, trees, grass, hero, villagers and
/// monsters live), monsters calm, time of day, freeze time, fly, no-clip. "Dock right" keeps the world visible; F1 switches between playing
/// (mouse to the game, the menu stays) and the menu. Esc (or the controller's B) closes. docs/DEVMENU.md.
/// </summary>
public partial class DevMenu : CanvasLayer
{
    static DevMenu? _i;
    public static bool IsOpen => _i != null && IsInstanceValid(_i);
    /// <summary>The menu has the mouse and keys (open and not in play mode, F1): the game's own hotkeys wait.</summary>
    public static bool Blocking => IsOpen && !_i!._play;
    /// <summary>
    /// The docked menu's tool row: other dev tools add their buttons here when the menu is built (e.g. "Pick (click objects)", "Asset gallery").
    /// Called once per menu with the row to add to.
    /// </summary>
    public static Action<HBoxContainer>? LabToolbar;
    const int MaxRows = 300;
    // sizes (a little bigger than the game's windows: this menu is read a lot)
    const int FName = 17, FHelp = 14, FHead = 21, FTree = 15, FCtl = 15, FTiny = 13;
    static readonly Color CInstant = new("6fdc8c"), CWorld = new("6fb4ff"), CRestart = new("e0a64a");
    static bool _dockPref;

    List<Tunable> _all = new();
    Control _root = null!; PanelContainer _panel = null!; ColorRect _shade = null!;
    Tree _tree = null!; VBoxContainer _rows = null!; ScrollContainer _scroll = null!;
    LineEdit _search = null!; Label _head = null!, _headHelp = null!, _status = null!, _labStatus = null!, _timeLbl = null!;
    Button _aboutBtn = null!; Label _about = null!; Button _playBtn = null!;
    CheckBox _changedOnly = null!, _content = null!, _pause = null!, _dock = null!, _off = null!;
    CheckBox _auto = null!, _calm = null!, _freeze = null!, _fly = null!, _noclip = null!;
    HSlider _time = null!;
    string _selCat = "!", _selGroup = "";
    float _searchT = -1, _saveT = -1, _reloadT = -1, _labT; bool _sync, _play, _aboutOpen;
    readonly HashSet<string> _reloadFiles = new();
    readonly HashSet<string> _worldPending = new();
    string _pendingSearch = "";
    bool _wasPaused, _startDocked;

    // ---------------------------------------------------------------- command
    public static void RegisterCommands()
    {
        var cmd = new Cmd
        {
            Name = "dev", Usage = "/dev [export|reset [key]|search <text>|list|set <key> <value>|reload|on|off]", Perm = CmdPerm.Dev,
            Help = "dev menu: every tunable value of the game (sliders, live where possible). /dev export writes the changed values in the data/tuning.json shape; /dev reset clears your edits (a backup is kept); keys look like game:player.hpBase or look.json:env.exposure",
            Complete = (i, a) => i == 0 ? new[] { "export", "reset", "search", "list", "set", "reload", "on", "off" } : i == 1 && a.Length > 0 && a[0] is "set" or "reset" ? DevTunables.AllEdits().Select(e => (e.file == "" ? "game" : e.file) + ":" + e.path) : Array.Empty<string>(),
            Run = (_, a) => Command(a),
        };
        Commands.Add(cmd);
        Commands.Add(new Cmd { Name = "tune", Usage = "/tune [same as /dev]", Perm = CmdPerm.Dev, Help = "the dev menu (same as /dev)", Complete = cmd.Complete, Run = cmd.Run });
    }

    static string Command(string[] a)
    {
        string sub = a.Length > 0 ? a[0].ToLowerInvariant() : "";
        switch (sub)
        {
            case "": case "open": Open(""); return "dev menu open (Esc closes). /dev export writes your changes.";
            case "search": Open(string.Join(" ", a.Skip(1))); return "";
            case "export": DevTunables.Save(); return DevTunables.Export();
            case "list":
            {
                var e = DevTunables.AllEdits().ToList(); if (e.Count == 0) return "no dev menu edits";
                return $"{e.Count} edit(s){(DevTunables.Enabled ? "" : " (switched off)")}:\n" + string.Join("\n", e.Select(x => $"  {(x.file == "" ? "game" : x.file)}:{x.path} = {DevTunables.Show(x.val)}"));
            }
            case "reset":
                if (a.Length > 1 && a[1] != "all")
                {
                    var (f, p) = SplitKey(a[1]); if (DevTunables.Edit(f, p) == null) return $"no edit for {a[1]} (see /dev list)";
                    DevTunables.Set(f, p, null); DevTunables.Save(); ReloadNow(f); WorldFor(f, p); _i?.Rebuild(); return $"{a[1]} back to its default";
                }
                {
                    int n = DevTunables.Count; var edits = DevTunables.AllEdits().ToList(); var files = edits.Select(x => x.file).Distinct().ToList();
                    DevTunables.ResetAll(); DevTunables.Save(); foreach (var f in files) ReloadNow(f); foreach (var e in edits) WorldFor(e.file, e.path); _i?.Rebuild();
                    return n == 0 ? "no edits to reset" : $"{n} edit(s) cleared (backup: {ProjectSettings.GlobalizePath(DevTunables.BackupPath)}); data-file values that are not live need a restart";
                }
            case "set":
            {
                if (a.Length < 3) return "usage: /dev set <game:path | file.json:path> <value>";
                var (f, p) = SplitKey(a[1]); string raw = a[2];
                var t = DevTunables.Discover(false).FirstOrDefault(x => x.File == f && x.Path == p);
                object? v = raw.ToLowerInvariant() switch { "true" => true, "false" => false, _ => null };
                if (v == null && double.TryParse(raw.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) v = d;
                if (v == null && DevTunables.IsHex(raw)) v = raw;
                if (v == null) return "not a number, true/false or hex colour: " + raw;
                if (t != null) DevTunables.Set(t, v); else DevTunables.Set(f, p, v);
                DevTunables.Save(); ReloadNow(f); WorldFor(f, p); _i?.Rebuild();
                return $"{a[1]} = {DevTunables.Show(v)}" + (t == null ? " (not a known key: kept anyway)" : t.Live == "restart" ? " (applies after a restart)" : t.Live == "world" ? $" (rebuilding {WorldLab.PartName(t.Part)})" : "");
            }
            case "reload": { var files = DevTunables.AllEdits().Select(x => x.file).Where(f => f != "").Distinct().ToList(); var done = files.Select(f => DevTunables.Reload(f)).Where(s => s != "").ToList(); return done.Count == 0 ? "nothing live to reload" : string.Join("; ", done); }
            case "on": case "off":
            {
                DevTunables.Enabled = sub == "on"; DevTunables.Save(); var edits = DevTunables.AllEdits().ToList();
                foreach (var f in edits.Select(x => x.file).Distinct()) ReloadNow(f); foreach (var e in edits) WorldFor(e.file, e.path); _i?.Rebuild();
                return sub == "on" ? "dev menu edits ON" : "dev menu edits OFF (the game's own values; data-file values that are not live need a restart)";
            }
        }
        return "usage: /dev [export|reset [key]|search <text>|list|set <key> <value>|reload|on|off]";
    }
    static (string file, string path) SplitKey(string key)
    {
        int c = key.IndexOf(':'); if (c < 0) return ("", key);
        string f = key[..c]; return (f == "game" || f == "tuning.json" ? "" : f, key[(c + 1)..]);
    }
    static void ReloadNow(string file) { if (file != "") DevTunables.Reload(file); }
    /// <summary>A command changed a world value: the World Lab rebuilds that part (when auto rebuild is on).</summary>
    static void WorldFor(string file, string path)
    {
        if (file == "" || WorldLab.PartOf(file, path) is not { } part || part == "restart") return;
        if (WorldLab.AutoRebuild) WorldLab.Request(part); else _i?._worldPending.Add(part);
    }

    // ---------------------------------------------------------------- open / close
    public static void Open(string search) => Open(search, false);
    /// <summary>The World Lab: open docked on "Start here".</summary>
    public static void OpenLab() => Open("", true);
    static void Open(string search, bool lab)
    {
        Callable.From(() =>
        {
            if (Net.IsClient && !DevCapture.Wanted()) { CommandBar.Print("the dev menu only works in your own world"); return; }
            CommandBar.CloseBar();
            if (IsOpen)
            {
                if (lab) { _i!._dock.ButtonPressed = true; _i._selCat = "!"; _i._selGroup = ""; _i.Rebuild(); return; }
                _i!.SetPlay(false); _i._search.Text = search; _i._searchT = 0; _i._search.GrabFocus(); return;
            }
            if (Engine.GetMainLoop() is not SceneTree st) return;
            var m = new DevMenu { Name = "DevMenu", _pendingSearch = search, _startDocked = lab || _dockPref || WorldLab.Active }; st.Root.AddChild(m);
        }).CallDeferred();
    }
    void Close()
    {
        if (DevTunables.Dirty) DevTunables.Save();
        if (_pause.ButtonPressed && !_wasPaused) GetTree().Paused = false;
        if (Ui.InGame && !Ui.AnyOpen && !GetTree().Paused && !CommandBar.IsOpen) Input.MouseMode = Input.MouseModeEnum.Captured;
        QueueFree(); _i = null;
    }
    public override void _ExitTree() { if (_i == this) _i = null; if (DevTunables.Dirty) DevTunables.Save(); }

    // ---------------------------------------------------------------- build
    public override void _Ready()
    {
        _i = this; Layer = 70; ProcessMode = ProcessModeEnum.Always; _wasPaused = GetTree().Paused;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        _root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, Theme = MakeTheme() }; _root.SetAnchorsPreset(Control.LayoutPreset.FullRect); AddChild(_root);
        _shade = new ColorRect { Color = UiTheme.Backdrop, MouseFilter = Control.MouseFilterEnum.Stop }; _shade.SetAnchorsPreset(Control.LayoutPreset.FullRect); _root.AddChild(_shade);
        _panel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Stop }; _panel.AddThemeStyleboxOverride("panel", UiTheme.Box(UiTheme.Panel, UiTheme.AccentSoft, 1, UiTheme.PadX, UiTheme.PadY, UiTheme.GlowSize));
        _root.AddChild(_panel); Place(_startDocked);
        var v = new VBoxContainer(); v.AddThemeConstantOverride("separation", 8); _panel.AddChild(v);

        // title row
        var top = new HBoxContainer(); top.AddThemeConstantOverride("separation", 8); v.AddChild(top);
        var title = new Label { Text = WorldLab.Active ? "WORLD LAB" : "DEV MENU" }; title.AddThemeFontSizeOverride("font_size", FHead + 1); title.AddThemeColorOverride("font_color", UiTheme.Title); top.AddChild(title);
        _search = new LineEdit { PlaceholderText = "search every setting (e.g. fog, grass, head, run speed) ...", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(200, UiTheme.CtlH + 4), ClearButtonEnabled = true };
        _search.TextChanged += _ => _searchT = .2f; top.AddChild(_search);
        top.AddChild(Btn("Reload", "Re-read the data files whose systems can reload (feel, look/sky/fog/water/ground, attacks, monsters, valor, auction, social, dungeons), and look for new settings", () => { ReloadAll(); Rebuild(true); }));
        top.AddChild(Btn("Export", "Write only the changed values in the data/tuning.json shape to user://dev_tuning_export.json, exports/ next to the game, and the clipboard", DoExport));
        top.AddChild(Btn("Reset all", "Clear every edit (a backup goes to user://dev_tuning_backup.json)", () => { SetStatus(Command(new[] { "reset" })); }));
        top.AddChild(Btn("Close", "Esc", Close));

        // options row
        var opts = new HFlowContainer(); opts.AddThemeConstantOverride("h_separation", 14); v.AddChild(opts);
        _changedOnly = Check("Changed only", "Show only the values you changed", false, _ => Rebuild()); opts.AddChild(_changedOnly);
        _content = Check("Content data", "Also list the big content tables (weapons, items, skills, pets, quests, lands ...). Slower to open.", false, _ => Rebuild(true)); opts.AddChild(_content);
        _pause = Check("Pause game", "Pause the world while the menu is open (not in multiplayer). Off: watch changes happen live.", false, on => { if (!Net.Active) GetTree().Paused = on || _wasPaused; }); opts.AddChild(_pause);
        _dock = Check("Dock right", "Shrink the menu to the right side so you can see the world while you tune (F1: play with the menu still showing)", _startDocked, on => { Place(on); _dockPref = on; if (!on) SetPlay(false); }); opts.AddChild(_dock);
        _off = Check("Disable all my edits", "Play with the game's own values (your edits are kept; untick to bring them back). Data-file values that are not live need a restart.", !DevTunables.Enabled, on =>
        {
            if (_sync) return; DevTunables.Enabled = !on; DevTunables.Save(); ReloadAll(); Rebuild();
            foreach (var e in DevTunables.AllEdits()) WorldFor(e.file, e.path);
        }); opts.AddChild(_off);

        // legend
        var legend = new HBoxContainer(); legend.AddThemeConstantOverride("separation", 6); v.AddChild(legend);
        void Key(Color c, string text, string tip)
        {
            var d = new Label { Text = "●", TooltipText = tip, MouseFilter = Control.MouseFilterEnum.Pass }; d.AddThemeColorOverride("font_color", c); d.AddThemeFontSizeOverride("font_size", FHelp); legend.AddChild(d);
            var l = new Label { Text = text + "    ", TooltipText = tip, MouseFilter = Control.MouseFilterEnum.Pass }; l.AddThemeFontSizeOverride("font_size", FHelp); l.AddThemeColorOverride("font_color", UiTheme.Dim); legend.AddChild(l);
        }
        Key(CInstant, "instant", LiveText("live")); Key(CWorld, "rebuilds world", LiveText("world")); Key(CRestart, "after restart", LiveText("restart"));
        var lg = new Label { Text = "tinted row = changed by you   ·   F1 = play / back to the menu", ClipText = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; lg.AddThemeFontSizeOverride("font_size", FHelp); lg.AddThemeColorOverride("font_color", UiTheme.Dim); legend.AddChild(lg);

        BuildWorldRow(v);

        // body: tree | rows
        var split = new HSplitContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, SplitOffset = 0 }; v.AddChild(split);
        _tree = new Tree { HideRoot = true, CustomMinimumSize = new Vector2(240, 0), SelectMode = Tree.SelectModeEnum.Single, FocusMode = Control.FocusModeEnum.All };
        _tree.AddThemeFontSizeOverride("font_size", FTree); _tree.AddThemeConstantOverride("v_separation", 6);
        _tree.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(0, 0, 0, .35f), UiTheme.AccentSoft, 1, 4, 4));
        _tree.AddThemeColorOverride("font_color", UiTheme.Text); _tree.AddThemeColorOverride("font_selected_color", Colors.White);
        _tree.ItemSelected += OnTreeSelect; split.AddChild(_tree);
        var right = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; right.AddThemeConstantOverride("separation", 6); split.AddChild(right);
        _head = new Label { ClipText = true }; _head.AddThemeFontSizeOverride("font_size", FHead); _head.AddThemeColorOverride("font_color", UiTheme.Accent); right.AddChild(_head);
        _headHelp = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, MaxLinesVisible = 3, CustomMinimumSize = new Vector2(200, 0) }; _headHelp.AddThemeFontSizeOverride("font_size", FHelp); _headHelp.AddThemeColorOverride("font_color", UiTheme.Dim); right.AddChild(_headHelp);
        _aboutBtn = new Button { Text = "▸ About this section", Flat = true, Alignment = HorizontalAlignment.Left, FocusMode = Control.FocusModeEnum.All, TooltipText = "The notes written for this part of the data file" };
        _aboutBtn.AddThemeFontSizeOverride("font_size", FHelp); _aboutBtn.AddThemeColorOverride("font_color", UiTheme.Accent);
        _aboutBtn.Pressed += () => { _aboutOpen = !_aboutOpen; ShowAbout(); }; right.AddChild(_aboutBtn);
        _about = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(200, 0), Visible = false }; _about.AddThemeFontSizeOverride("font_size", FHelp); _about.AddThemeColorOverride("font_color", UiTheme.Text);
        var aboutBox = new MarginContainer(); aboutBox.AddThemeConstantOverride("margin_left", 14); aboutBox.AddChild(_about); right.AddChild(aboutBox);
        _scroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }; right.AddChild(_scroll);
        _rows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; _rows.AddThemeConstantOverride("separation", 6); _scroll.AddChild(_rows);

        _status = new Label { ClipText = true }; _status.AddThemeFontSizeOverride("font_size", FTiny); _status.AddThemeColorOverride("font_color", UiTheme.Dim); v.AddChild(_status);

        _search.Text = _pendingSearch;
        Rebuild(true);
        if (_pendingSearch != "") _search.GrabFocus(); else _tree.GrabFocus();
        SetStatus("");
    }

    /// <summary>The world row: rebuild now / auto rebuild, monsters calm, time of day, freeze time, fly, no-clip, other tools, and the World Lab's status.</summary>
    void BuildWorldRow(VBoxContainer v)
    {
        var box = new PanelContainer(); box.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(.05f, .12f, .22f, .55f), UiTheme.AccentSoft, 1, 8, 4)); v.AddChild(box);
        var col = new VBoxContainer(); col.AddThemeConstantOverride("separation", 4); box.AddChild(col);
        var row = new HFlowContainer(); row.AddThemeConstantOverride("h_separation", 12); row.AddThemeConstantOverride("v_separation", 4); col.AddChild(row);
        row.AddChild(Btn("Rebuild world now", "Rebuild the parts of the world your changes touch (or everything: terrain, trees, grass, blocks, hero, monsters). Own world only; blocks and terrain wait while you are in a dungeon.", () =>
        {
            if (_worldPending.Count > 0) { WorldLab.RebuildNow(_worldPending.ToList()); _worldPending.Clear(); } else WorldLab.RebuildNow();
        }));
        _auto = Check("Auto rebuild", "Rebuild the affected part of the world by itself, 0.4 s after you stop changing a blue-dot value", WorldLab.AutoRebuild, on =>
        {
            WorldLab.AutoRebuild = on; if (on && _worldPending.Count > 0) { foreach (var p in _worldPending) WorldLab.Request(p); _worldPending.Clear(); }
        }); row.AddChild(_auto);
        _calm = Check("Monsters calm", "Monsters and animals do not notice or chase anyone (the ones hunting walk home)", WorldLab.Calm, on => { if (!_sync) WorldLab.Calm = on; }); row.AddChild(_calm);
        var tb = new HBoxContainer(); tb.AddThemeConstantOverride("separation", 6); row.AddChild(tb);
        _timeLbl = new Label { Text = "Time 08:00", CustomMinimumSize = new Vector2(92, 0), TooltipText = "Time of day (drag the slider)" }; _timeLbl.AddThemeFontSizeOverride("font_size", FCtl); tb.AddChild(_timeLbl);
        _time = new HSlider { MinValue = 0, MaxValue = 1, Step = 0, Value = World.TimeOfDay, CustomMinimumSize = new Vector2(150, UiTheme.CtlH - 6), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, FocusMode = Control.FocusModeEnum.All, TooltipText = "Time of day: midnight, morning, noon, evening, midnight" };
        _time.ValueChanged += t => { if (_sync) return; World.TimeOfDay = (float)t % 1f; _timeLbl.Text = "Time " + Clock((float)t); }; tb.AddChild(_time);
        _freeze = Check("Freeze time", "The clock stands still (set the time with the slider)", World.FreezeTime, on => World.FreezeTime = on); row.AddChild(_freeze);
        _fly = Check("Fly", "Fly (jump in the air to take off, hold Jump to climb, Roll to dive)", Admin.Fly, on => { if (!_sync) Admin.ApplyLocal("fly", on ? "on" : "off"); }); row.AddChild(_fly);
        _noclip = Check("No-clip", "Pass through everything, flying", Admin.Noclip, on => { if (!_sync) Admin.ApplyLocal("noclip", on ? "on" : "off"); }); row.AddChild(_noclip);
        _playBtn = Btn("Play (F1)", "Give the mouse and keys back to the game with the menu still showing (docks it). F1 again comes back.", () => SetPlay(!_play)); row.AddChild(_playBtn);
        var tools = new HBoxContainer { Name = "LabTools" }; tools.AddThemeConstantOverride("separation", 8); row.AddChild(tools);
        try { LabToolbar?.Invoke(tools); } catch (Exception e) { GD.PushError("dev menu: lab toolbar: " + e.Message); }
        _labStatus = new Label { ClipText = true, Text = "" }; _labStatus.AddThemeFontSizeOverride("font_size", FHelp); _labStatus.AddThemeColorOverride("font_color", CWorld); col.AddChild(_labStatus);
    }
    static string Clock(float t) { int m = (int)(((t % 1f) + 1f) % 1f * 1440f); return $"{m / 60:00}:{m % 60:00}"; }

    void Place(bool dock)
    {
        _shade.Visible = !dock;
        _panel.AnchorLeft = dock ? .52f : 0; _panel.AnchorRight = 1; _panel.AnchorTop = 0; _panel.AnchorBottom = 1;
        _panel.OffsetLeft = dock ? 0 : UiTheme.ScreenMargin * 2; _panel.OffsetRight = -UiTheme.ScreenMargin * (dock ? 1 : 2); _panel.OffsetTop = UiTheme.ScreenMargin * (dock ? 1 : 2); _panel.OffsetBottom = -UiTheme.ScreenMargin * (dock ? 1 : 2);
    }
    /// <summary>Play mode (F1, docked): the game gets the mouse and keys, the menu stays on screen (faded) until F1 again.</summary>
    void SetPlay(bool on)
    {
        if (on == _play) return;
        if (on && !_dock.ButtonPressed) _dock.ButtonPressed = true;
        _play = on;
        _panel.Modulate = new Color(1, 1, 1, on ? .72f : 1f);
        _panel.MouseFilter = on ? Control.MouseFilterEnum.Ignore : Control.MouseFilterEnum.Stop;
        if (_playBtn != null) _playBtn.Text = on ? "Back to menu (F1)" : "Play (F1)";
        if (on)
        {
            GetViewport().GuiReleaseFocus();
            if (_pause.ButtonPressed) _pause.ButtonPressed = false;
            if (Ui.InGame && !Ui.AnyOpen && !CommandBar.IsOpen) Input.MouseMode = Input.MouseModeEnum.Captured;
            SetStatus("playing: F1 brings the menu back");
        }
        else { Input.MouseMode = Input.MouseModeEnum.Visible; SetStatus(""); }
    }

    static Theme MakeTheme()
    {
        var t = new Theme(); var B = UiTheme.Box;
        t.SetStylebox("normal", "Button", B(UiTheme.Button, UiTheme.AccentSoft, 1, UiTheme.BtnPadX, UiTheme.BtnPadY));
        t.SetStylebox("hover", "Button", B(UiTheme.ButtonHover, UiTheme.Accent, 1, UiTheme.BtnPadX, UiTheme.BtnPadY));
        t.SetStylebox("pressed", "Button", B(UiTheme.ButtonPressed, UiTheme.ButtonPressed, 1, UiTheme.BtnPadX, UiTheme.BtnPadY));
        t.SetStylebox("focus", "Button", B(new Color(0, 0, 0, 0), UiTheme.Highlight, 2, UiTheme.BtnPadX, UiTheme.BtnPadY));
        t.SetColor("font_color", "Button", UiTheme.Text); t.SetColor("font_hover_color", "Button", Colors.White); t.SetColor("font_pressed_color", "Button", new Color("04111f"));
        t.SetColor("font_color", "Label", UiTheme.Text); t.SetColor("font_color", "CheckBox", UiTheme.Text); t.SetColor("font_hover_color", "CheckBox", Colors.White);
        var le = B(new Color(0.01f, 0.05f, 0.1f, 0.85f), UiTheme.AccentSoft, 1, 6, 2); var lef = B(new Color(0.01f, 0.05f, 0.1f, 0.85f), UiTheme.Accent, 1, 6, 2);
        t.SetStylebox("normal", "LineEdit", le); t.SetStylebox("focus", "LineEdit", lef); t.SetColor("font_color", "LineEdit", UiTheme.Text);
        t.SetStylebox("slider", "HSlider", B(new Color(0, 0, 0, .4f), UiTheme.AccentSoft, 1, 0, 2)); t.SetStylebox("grabber_area", "HSlider", B(UiTheme.AccentSoft, UiTheme.AccentSoft, 0, 0, 2));
        t.SetStylebox("grabber_area_highlight", "HSlider", B(UiTheme.Accent, UiTheme.Accent, 0, 0, 2)); t.SetStylebox("focus", "HSlider", B(new Color(0, 0, 0, 0), UiTheme.Highlight, 1, 0, 0));
        t.SetStylebox("scroll", "VScrollBar", B(new Color(0, 0, 0, .25f), new Color(0, 0, 0, 0), 0, 3, 0)); t.SetStylebox("grabber", "VScrollBar", B(UiTheme.AccentSoft, UiTheme.AccentSoft, 0, 3, 0));
        t.SetStylebox("grabber_highlight", "VScrollBar", B(UiTheme.Accent, UiTheme.Accent, 0, 3, 0));
        t.SetFontSize("font_size", "Button", FCtl); t.SetFontSize("font_size", "Label", FName); t.SetFontSize("font_size", "CheckBox", FCtl); t.SetFontSize("font_size", "LineEdit", FCtl);
        t.SetFontSize("font_size", "TooltipLabel", FHelp);
        return t;
    }
    static Button Btn(string text, string tip, Action a) { var b = new Button { Text = text, TooltipText = tip, FocusMode = Control.FocusModeEnum.All, CustomMinimumSize = new Vector2(0, UiTheme.CtlH + 2) }; b.Pressed += a; return b; }
    static CheckBox Check(string text, string tip, bool on, Action<bool> a) { var c = new CheckBox { Text = text, TooltipText = tip, ButtonPressed = on, FocusMode = Control.FocusModeEnum.All }; c.Toggled += v => a(v); return c; }

    // ---------------------------------------------------------------- start here
    /// <summary>The "Start here" rows: the favourites that exist (with their plain names), in the list's order.</summary>
    List<(Tunable t, string name)> Favourites()
    {
        var by = new Dictionary<string, Tunable>(); foreach (var t in _all) by.TryAdd(t.Key, t);
        var r = new List<(Tunable, string)>();
        foreach (var (key, name) in DevTunables.Favourites) if (by.TryGetValue(key, out var t)) r.Add((t, name == "" ? t.Name : name));
        return r;
    }

    // ---------------------------------------------------------------- tree
    void Rebuild(bool fresh = false)
    {
        if (!IsInstanceValid(this) || _tree == null) return;
        _sync = true; _off.ButtonPressed = !DevTunables.Enabled; _sync = false;
        _all = DevTunables.Discover(_content.ButtonPressed, fresh);
        string selCat = _selCat, selGroup = _selGroup;
        _tree.Clear(); var root = _tree.CreateItem();
        var fav = _tree.CreateItem(root); fav.SetText(0, $"★ Start here ({Favourites().Count})"); fav.SetMetadata(0, "!|"); fav.SetCustomColor(0, UiTheme.Title);
        var ch = _tree.CreateItem(root); ch.SetText(0, $"Changed by you ({DevTunables.Count})"); ch.SetMetadata(0, "*|"); ch.SetCustomColor(0, UiTheme.Highlight);
        TreeItem? sel = null;
        var cats = _all.GroupBy(t => t.Category).OrderBy(g => { int i = Array.IndexOf(DevTunables.CatOrder, g.Key); return i < 0 ? 999 : i; }).ThenBy(g => g.Key);
        foreach (var cg in cats)
        {
            var ci = _tree.CreateItem(root); int nc = cg.Count(DevTunables.Changed);
            ci.SetText(0, $"{cg.Key}  ({cg.Count()})" + (nc > 0 ? $"  • {nc} changed" : "")); ci.SetMetadata(0, cg.Key + "|"); ci.Collapsed = cg.Key != selCat;
            if (DevTunables.CatHelp.TryGetValue(cg.Key, out var h)) ci.SetTooltipText(0, h);
            if (nc > 0) ci.SetCustomColor(0, UiTheme.Highlight);
            if (cg.Key == selCat && selGroup == "") sel = ci;
            var groups = cg.GroupBy(t => t.Group).ToList();
            if (groups.Count < 2) { if (cg.Key == selCat) sel = ci; continue; }   // one group: the category is enough
            foreach (var gg in groups.OrderBy(g => g.First().GroupTitle, StringComparer.OrdinalIgnoreCase))
            {
                var gi = _tree.CreateItem(ci); int ng = gg.Count(DevTunables.Changed);
                gi.SetText(0, $"{gg.First().GroupTitle}  ({gg.Count()})" + (ng > 0 ? $"  • {ng}" : "")); gi.SetMetadata(0, cg.Key + "|" + gg.Key);
                gi.SetTooltipText(0, GroupSource(gg.First()));
                if (ng > 0) gi.SetCustomColor(0, UiTheme.Highlight);
                if (cg.Key == selCat && gg.Key == selGroup) sel = gi;
            }
        }
        var all = _tree.CreateItem(root); all.SetText(0, $"All settings ({_all.Count})"); all.SetMetadata(0, "|"); all.SetCustomColor(0, UiTheme.Dim);
        if (selCat == "*") sel = ch; else if (selCat == "!") sel = fav; else if (selCat == "") sel ??= all;
        (sel ?? fav).Select(0); _tree.ScrollToItem(sel ?? fav);
        if (sel == null) { _selCat = "!"; _selGroup = ""; }
        ShowRows();
    }
    static string GroupSource(Tunable t) => t.File == "" ? "data/tuning.json \"game\" > " + t.Path.Split('.')[0] : "data/" + t.File + (t.Group.EndsWith(".json") ? "" : " > " + t.Path.Split('.')[0]);
    void OnTreeSelect()
    {
        var it = _tree.GetSelected(); if (it == null) return;
        var meta = it.GetMetadata(0).AsString(); int bar = meta.IndexOf('|');
        string cat = meta[..bar], grp = meta[(bar + 1)..];
        if (cat == _selCat && grp == _selGroup && _rows.GetChildCount() > 0) return;
        _selCat = cat; _selGroup = grp; _aboutOpen = false; ShowRows();
        if (cat != "" && cat != "*" && cat != "!" && grp == "") it.Collapsed = false;
    }

    // ---------------------------------------------------------------- rows
    void ShowRows()
    {
        foreach (var c in _rows.GetChildren()) { _rows.RemoveChild(c); c.QueueFree(); }
        string q = _search.Text.Trim();
        IEnumerable<Tunable> list; var names = new Dictionary<Tunable, string>(); string about = "";
        _headHelp.TooltipText = "";
        if (q != "")
        {
            var words = q.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            list = _all.Where(t => { string hay = (t.Key + " " + t.Name + " " + t.Context + " " + t.Category + " " + t.GroupTitle + " " + t.Help).ToLowerInvariant(); return words.All(hay.Contains); });
            _head.Text = $"Search: {q}"; _headHelp.Text = "Every category. Clear the search box to browse.";
        }
        else if (_selCat == "!")
        {
            var favs = Favourites(); foreach (var (ft, fname) in favs) names[ft] = fname; list = favs.Select(f => f.t);
            _head.Text = "Start here"; _headHelp.Text = "The knobs people reach for most: light, sky, ground, trees, grass, the chibi body, speed, camera and monster sizes. Everything else is in the categories on the left, or search.";
        }
        else if (_selCat == "*") { list = _all.Where(DevTunables.Changed); _head.Text = "Changed by you"; _headHelp.Text = "Everything you changed. Export (or /dev export) writes these in the data/tuning.json shape."; }
        else if (_selCat == "") { list = _all; _head.Text = "All settings"; _headHelp.Text = "Pick a category on the left, or search."; }
        else
        {
            list = _all.Where(t => t.Category == _selCat && (_selGroup == "" || t.Group == _selGroup)).ToList();
            var first = list.FirstOrDefault();
            _head.Text = _selGroup == "" || first == null ? _selCat : $"{_selCat}  ›  {first.GroupTitle}";
            _headHelp.Text = DevTunables.CatHelp.TryGetValue(_selCat, out var ch) ? ch : "";
            if (first != null) _headHelp.TooltipText = GroupSource(first);
            bool oneGroup = _selGroup != "" || list.Select(t => t.Group).Distinct().Count() == 1;
            if (oneGroup) about = list.Select(t => t.SectionHelp).FirstOrDefault(h => h != "") ?? "";
        }
        _about.Text = about; _aboutBtn.Visible = about != ""; ShowAbout();
        if (_changedOnly.ButtonPressed) list = list.Where(DevTunables.Changed);
        var rows = list.ToList(); bool many = q != "" || _selCat is "" or "*" || (_selCat != "!" && _selGroup == "" && rows.Select(t => t.Group).Distinct().Count() > 1);
        int n = 0;
        string lastGroup = "";
        foreach (var t in rows)
        {
            if (n >= MaxRows) break;
            if (many && t.Group != lastGroup)
            {
                lastGroup = t.Group;
                var gh = new HBoxContainer(); gh.AddThemeConstantOverride("separation", 8);
                var gl = new Label { Text = t.GroupTitle, TooltipText = GroupSource(t), MouseFilter = Control.MouseFilterEnum.Pass }; gl.AddThemeFontSizeOverride("font_size", FName + 1); gl.AddThemeColorOverride("font_color", UiTheme.Accent); gh.AddChild(gl);
                if (q != "" || _selCat is "" or "*") { var gc = new Label { Text = t.Category }; gc.AddThemeFontSizeOverride("font_size", FTiny); gc.AddThemeColorOverride("font_color", UiTheme.Dim); gc.SizeFlagsVertical = Control.SizeFlags.ShrinkEnd; gh.AddChild(gc); }
                var gm = new MarginContainer(); gm.AddThemeConstantOverride("margin_top", n == 0 ? 0 : 8); gm.AddChild(gh); _rows.AddChild(gm);
            }
            _rows.AddChild(Row(t, names.TryGetValue(t, out var nm) ? nm : null)); n++;
        }
        if (rows.Count > MaxRows) { var more = new Label { Text = $"showing {MaxRows} of {rows.Count}: pick a group on the left or search to narrow it" }; more.AddThemeColorOverride("font_color", UiTheme.Highlight); _rows.AddChild(more); }
        if (rows.Count == 0) { var none = new Label { Text = q != "" ? "nothing matches" : "nothing here" }; none.AddThemeColorOverride("font_color", UiTheme.Dim); _rows.AddChild(none); }
        _scroll.ScrollVertical = 0;
        SetStatus("");
    }
    void ShowAbout() { _about.Visible = _aboutOpen && _about.Text != ""; _aboutBtn.Text = (_aboutOpen ? "▾" : "▸") + " About this section"; }

    static Color DotColor(string live) => live switch { "restart" => CRestart, "world" => CWorld, _ => CInstant };
    static string DotWord(string live) => live switch { "restart" => "after restart", "world" => "rebuilds world", _ => "instant" };

    Control Row(Tunable t, string? nameOverride)
    {
        var frame = new PanelContainer();
        var plain = UiTheme.Box(new Color(1, 1, 1, .025f), new Color(0, 0, 0, 0), 0, 8, 5);
        var changed = UiTheme.Box(new Color(UiTheme.Highlight.R, UiTheme.Highlight.G, UiTheme.Highlight.B, .13f), new Color(UiTheme.Highlight.R, UiTheme.Highlight.G, UiTheme.Highlight.B, .55f), 1, 8, 5);
        var box = new VBoxContainer(); box.AddThemeConstantOverride("separation", 2); frame.AddChild(box);
        var line = new HBoxContainer(); line.AddThemeConstantOverride("separation", 8); box.AddChild(line);
        var dot = new Label { Text = "●", TooltipText = DotWord(t.Live) + ": " + LiveText(t.Live, t.Part), MouseFilter = Control.MouseFilterEnum.Pass, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        dot.AddThemeColorOverride("font_color", DotColor(t.Live)); dot.AddThemeFontSizeOverride("font_size", FHelp); line.AddChild(dot);
        string baseS = DevTunables.Show(DevTunables.Base(t));
        string nameText = nameOverride ?? (t.Context != "" ? t.Context + " › " + t.Name : t.Name);
        var name = new Label { Text = nameText, CustomMinimumSize = new Vector2(210, 0), ClipText = true, MouseFilter = Control.MouseFilterEnum.Pass, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        name.AddThemeFontSizeOverride("font_size", FName);
        name.TooltipText = nameText + "\n" + t.Key + $"\ndefault: {baseS}" + (t.CodeDefault is { } cd && t.Kind == TKind.Num && Math.Abs(cd - t.BaseNum) > 1e-6 ? $" (code default {DevTunables.Show((double)cd)})" : "") + (t.CodeOnly ? " (only in the code)" : "")
            + $"\napplies: {LiveText(t.Live, t.Part)}" + (t.Help != "" ? "\n\n" + Wrap(t.Help) : "");
        line.AddChild(name);
        var def = new Label { Text = "default " + Short(baseS), TooltipText = "the game's own value: " + baseS, MouseFilter = Control.MouseFilterEnum.Pass, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        def.AddThemeFontSizeOverride("font_size", FTiny); def.AddThemeColorOverride("font_color", UiTheme.Dim);
        Action refreshMark = () => { bool c = DevTunables.Changed(t); frame.AddThemeStyleboxOverride("panel", c ? changed : plain); name.AddThemeColorOverride("font_color", c ? UiTheme.Highlight : UiTheme.Text); };
        Action<object?> setV = v => { DevTunables.Set(t, v); refreshMark(); Changed(t); };
        Action? resetUi = null;
        HBoxContainer? rangeRow = null;

        switch (t.Kind)
        {
            case TKind.Bool:
            {
                var cb = new CheckBox { Text = DevTunables.Value(t) is true ? "on" : "off", ButtonPressed = DevTunables.Value(t) is true, FocusMode = Control.FocusModeEnum.All, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                cb.Toggled += on => { cb.Text = on ? "on" : "off"; if (!_sync) setV(on); }; line.AddChild(cb);
                resetUi = () => { _sync = true; cb.ButtonPressed = t.BaseBool; _sync = false; };
                break;
            }
            case TKind.Color:
            {
                string cur = DevTunables.Value(t) as string ?? t.BaseText;
                var cp = new ColorPickerButton { Color = ToColor(cur), EditAlpha = cur.TrimStart('#').Length == 8, CustomMinimumSize = new Vector2(96, UiTheme.CtlH), FocusMode = Control.FocusModeEnum.All };
                var hex = new LineEdit { Text = cur, CustomMinimumSize = new Vector2(96, 0), SelectAllOnFocus = true, TooltipText = "hex colour, Enter" };
                cp.ColorChanged += c => { if (_sync) return; string s = FromColor(c, t.BaseText); _sync = true; hex.Text = s; _sync = false; setV(s); };
                hex.TextSubmitted += s => { s = s.Trim(); if (!DevTunables.IsHex(s)) { hex.Text = DevTunables.Value(t) as string ?? t.BaseText; return; } _sync = true; cp.Color = ToColor(s); _sync = false; setV(s); };
                hex.FocusExited += () => hex.EmitSignal(LineEdit.SignalName.TextSubmitted, hex.Text);
                line.AddChild(cp); line.AddChild(hex); line.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
                resetUi = () => { _sync = true; cp.Color = ToColor(t.BaseText); hex.Text = t.BaseText; _sync = false; };
                break;
            }
            default:
            {
                double cur = DevTunables.Value(t) is double d ? d : t.BaseNum;
                var (lo, hi) = DevTunables.Bounds(t); if (cur < lo) lo = cur; if (cur > hi) hi = cur;
                var sl = new HSlider { MinValue = lo, MaxValue = hi, Step = 0, Value = cur, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(140, UiTheme.CtlH - 4), FocusMode = Control.FocusModeEnum.All, AllowGreater = true, AllowLesser = true,
                    TooltipText = "drag; hold Shift for fine steps (mouse and arrow keys)" };
                sl.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
                var num = new LineEdit { Text = Fmt(cur), CustomMinimumSize = new Vector2(88, 0), SelectAllOnFocus = true, TooltipText = "type a value, Enter" };
                var mn = new LineEdit { Text = Fmt(lo), CustomMinimumSize = new Vector2(80, 0), TooltipText = "slider minimum", SelectAllOnFocus = true }; mn.AddThemeColorOverride("font_color", UiTheme.Dim);
                var mx = new LineEdit { Text = Fmt(hi), CustomMinimumSize = new Vector2(80, 0), TooltipText = "slider maximum", SelectAllOnFocus = true }; mx.AddThemeColorOverride("font_color", UiTheme.Dim);
                bool whole = t.BaseNum == Math.Round(t.BaseNum) && Math.Abs(t.BaseNum) >= 2;
                void Apply(double v, bool fromSlider)
                {
                    v = Round(v); if (whole && !Input.IsKeyPressed(Godot.Key.Shift) && fromSlider) v = Math.Round(v);
                    _sync = true; if (!fromSlider) { if (v < sl.MinValue) { sl.MinValue = v; mn.Text = Fmt(v); } if (v > sl.MaxValue) { sl.MaxValue = v; mx.Text = Fmt(v); } sl.Value = v; } num.Text = Fmt(v); _sync = false;
                    setV(v);
                }
                sl.ValueChanged += v => { if (!_sync) Apply(v, true); };
                sl.GuiInput += e =>
                {
                    double range = sl.MaxValue - sl.MinValue; if (range <= 0) return;
                    bool shift = Input.IsKeyPressed(Godot.Key.Shift);
                    if (e is InputEventMouseMotion mm && (mm.ButtonMask & MouseButtonMask.Left) != 0 && shift) { sl.Value += mm.Relative.X * range / 4000.0; sl.AcceptEvent(); }
                    else if (e.IsActionPressed("ui_left", true) || e.IsActionPressed("ui_right", true))   // arrow keys and the d-pad
                    { sl.Value += (e.IsActionPressed("ui_right", true) ? 1 : -1) * range * (shift ? .002 : .02); sl.AcceptEvent(); }
                };
                num.TextSubmitted += s => { if (TryNum(s, out var v)) Apply(v, false); else num.Text = Fmt(sl.Value); };
                num.FocusExited += () => { if (TryNum(num.Text, out var v) && Math.Abs(v - sl.Value) > 1e-12) Apply(v, false); else num.Text = Fmt(sl.Value); };
                void Bounds()
                {
                    if (!TryNum(mn.Text, out var a) || !TryNum(mx.Text, out var b) || b <= a) { mn.Text = Fmt(sl.MinValue); mx.Text = Fmt(sl.MaxValue); return; }
                    _sync = true; sl.MinValue = a; sl.MaxValue = b; _sync = false; DevTunables.SetBounds(t, a, b); _saveT = .5f;
                }
                mn.TextSubmitted += _ => Bounds(); mx.TextSubmitted += _ => Bounds(); mn.FocusExited += Bounds; mx.FocusExited += Bounds;
                line.AddChild(sl); line.AddChild(num);
                // the slider's range, behind the "range" toggle
                rangeRow = new HBoxContainer { Visible = false }; rangeRow.AddThemeConstantOverride("separation", 6);
                var rl = new Label { Text = "slider from" }; rl.AddThemeFontSizeOverride("font_size", FTiny); rl.AddThemeColorOverride("font_color", UiTheme.Dim); rangeRow.AddChild(rl); rangeRow.AddChild(mn);
                var rl2 = new Label { Text = "to" }; rl2.AddThemeFontSizeOverride("font_size", FTiny); rl2.AddThemeColorOverride("font_color", UiTheme.Dim); rangeRow.AddChild(rl2); rangeRow.AddChild(mx);
                resetUi = () => { _sync = true; sl.Value = t.BaseNum; num.Text = Fmt(t.BaseNum); _sync = false; };
                break;
            }
        }
        if (rangeRow != null)
        {
            var rg = new Button { Text = "range", ToggleMode = true, TooltipText = "show the slider's minimum and maximum", FocusMode = Control.FocusModeEnum.All };
            rg.AddThemeFontSizeOverride("font_size", FTiny); var rr = rangeRow; rg.Toggled += on => rr.Visible = on; line.AddChild(rg);
        }
        line.AddChild(def);
        var rb = new Button { Text = "reset", TooltipText = "back to " + baseS, FocusMode = Control.FocusModeEnum.All };
        rb.Pressed += () => { resetUi?.Invoke(); setV(null); };
        line.AddChild(rb);
        if (rangeRow != null) { var rp = new MarginContainer(); rp.AddThemeConstantOverride("margin_left", 22); rp.AddChild(rangeRow); box.AddChild(rp); rangeRow.VisibilityChanged += () => rp.Visible = rangeRow.Visible; rp.Visible = false; }
        if (t.Help != "")
        {
            var h = new Label { Text = t.Help, AutowrapMode = TextServer.AutowrapMode.WordSmart, MaxLinesVisible = 2, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                TooltipText = Wrap(t.Help), MouseFilter = Control.MouseFilterEnum.Pass, CustomMinimumSize = new Vector2(100, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            h.AddThemeFontSizeOverride("font_size", FHelp); h.AddThemeColorOverride("font_color", UiTheme.Dim);
            var pad = new MarginContainer(); pad.AddThemeConstantOverride("margin_left", 22); pad.AddChild(h); box.AddChild(pad);
        }
        refreshMark();
        return frame;
    }
    static string Short(string s) => s.Length > 14 ? s[..13] + "…" : s;

    static string LiveText(string live, string part = "") => live switch
    {
        "live" => "at once wherever the code reads it at use (most Tune values); a value read once at start needs a restart",
        "reload" => "at once: the menu reloads that system right after a change",
        "world" => "the World Lab rebuilds " + (part != "" ? "the " + WorldLab.PartName(part) : "that part of the world") + " a moment after you stop changing it (own world; Auto rebuild, or the Rebuild world now button)",
        _ => "the next time the game starts (saved in user://dev_tuning.json)",
    };
    static string Wrap(string s) { var sb = new System.Text.StringBuilder(); int col = 0; foreach (var w in s.Split(' ')) { if (col + w.Length > 90) { sb.Append('\n'); col = 0; } else if (col > 0) { sb.Append(' '); col++; } sb.Append(w); col += w.Length; if (w.Contains('\n')) col = 0; } return sb.ToString(); }
    static string Fmt(double v) => Math.Abs(v) >= 1e6 ? v.ToString("0.###", CultureInfo.InvariantCulture) : v.ToString("0.######", CultureInfo.InvariantCulture);
    static double Round(double v) => v == 0 ? 0 : double.Parse(v.ToString("G6", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    static bool TryNum(string s, out double v) => double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
    static Color ToColor(string s) { try { return Color.FromHtml(s.StartsWith('#') ? s : "#" + s); } catch { return Colors.Magenta; } }
    /// <summary>A picked colour in the same form as the file's ("2a1c1f" or "#2a1c1f", alpha only if the original had it).</summary>
    static string FromColor(Color c, string like) { bool alpha = like.TrimStart('#').Length == 8; string h = c.ToHtml(alpha); return like.StartsWith('#') ? "#" + h : h; }

    void Changed(Tunable t)
    {
        _saveT = .4f;
        if (t.File != "" && (t.Live == "reload" || t.Live == "world")) { _reloadFiles.Add(t.File); _reloadT = .12f; }
        if (t.Live == "world" && t.Part != "")
        {
            if (WorldLab.AutoRebuild) WorldLab.Request(t.Part);
            else { _worldPending.Add(t.Part); SetStatus($"{t.Name}: press Rebuild world now to see it ({WorldLab.PartName(t.Part)})"); return; }
        }
        SetStatus(t.Live == "restart" ? $"{t.Name}: saved, applies after a restart" : "");
    }
    void ReloadAll()
    {
        var files = DevTunables.AllEdits().Select(x => x.file).Concat(_reloadFiles).Concat(new[] { "feel.json", "look.json" }).Where(f => f != "").Distinct().ToList();
        var done = files.Select(DevTunables.Reload).Where(s => s != "").ToList(); _reloadFiles.Clear();
        SetStatus(done.Count > 0 ? "reloaded: " + string.Join("; ", done) : "nothing to reload");
    }
    void DoExport()
    {
        DevTunables.Save(); string r = DevTunables.Export();
        foreach (var l in r.Split('\n')) GD.Print("[DEV] " + l);
        CommandBar.Print(r);
        SetStatus(r.Split('\n').FirstOrDefault(l => l.StartsWith("copy:")) is { } c ? "exported. " + c + " (also on the clipboard)" : r.Split('\n')[0]);
    }
    void SetStatus(string s)
    {
        if (!IsInstanceValid(_status)) return;
        string state = DevTunables.Suppressed ? "edits IGNORED in this automated run" : DevTunables.Enabled ? "edits on" : "edits OFF";
        _status.Text = (s != "" ? s + "   |   " : "") + $"{DevTunables.Count} edit(s), {state}" + (WorldLab.Active ? ", lab: hero not saved" : "") + $", saved in {ProjectSettings.GlobalizePath(DevTunables.SavePath)}   |   Esc closes, F1 plays, Shift = fine slider";
        _status.TooltipText = _status.Text;
    }

    // ---------------------------------------------------------------- per frame / input
    public override void _Process(double delta)
    {
        float dt = (float)delta;
        if (!_play && Input.MouseMode != Input.MouseModeEnum.Visible) Input.MouseMode = Input.MouseModeEnum.Visible;
        if (_searchT >= 0 && (_searchT -= dt) < 0) { _searchT = -1; ShowRows(); }
        if (_saveT > 0 && (_saveT -= dt) <= 0 && DevTunables.Dirty) DevTunables.Save();
        if (_reloadT > 0 && (_reloadT -= dt) <= 0)
        {
            var done = _reloadFiles.Select(DevTunables.Reload).Where(s => s != "").ToList(); _reloadFiles.Clear();
            if (done.Count > 0) SetStatus(string.Join("; ", done));
        }
        if ((_labT -= dt) <= 0) { _labT = .25f; SyncWorldRow(); }
        if (!Ui.InGame && !DevCapture.Wanted()) Close();   // back to the title screen
    }
    /// <summary>The world row follows the game (time moving, /fly typed, the lab's progress).</summary>
    void SyncWorldRow()
    {
        if (_labStatus == null) return;
        _sync = true;
        if (!_time.HasFocus() || !Input.IsMouseButtonPressed(MouseButton.Left)) { _time.Value = World.TimeOfDay; _timeLbl.Text = "Time " + Clock(World.TimeOfDay); }
        _calm.ButtonPressed = WorldLab.Calm; _freeze.ButtonPressed = World.FreezeTime; _fly.ButtonPressed = Admin.Fly; _noclip.ButtonPressed = Admin.Noclip;
        _sync = false;
        string why = WorldLab.Blocked();
        _labStatus.Text = _worldPending.Count > 0 ? "changed, not rebuilt yet: " + string.Join(", ", _worldPending.Select(WorldLab.PartName)) + " (press Rebuild world now)"
            : WorldLab.Status != "" ? "World: " + WorldLab.Status
            : why != "" ? "World rebuilds: " + why
            : "World: blue-dot values rebuild that part of the world" + (WorldLab.AutoRebuild ? " by themselves" : " when you press Rebuild world now");
    }
    public override void _Input(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Godot.Key.F1 })
        {
            GetViewport().SetInputAsHandled(); SetPlay(!_play); return;
        }
        if (e.IsActionPressed("ui_cancel") || e is InputEventKey { Pressed: true, Keycode: Godot.Key.Escape })
        {
            if (_play) { if (e is InputEventKey { Keycode: Godot.Key.Escape }) { GetViewport().SetInputAsHandled(); SetPlay(false); } return; }   // the pad's B is the game's own in play mode
            GetViewport().SetInputAsHandled(); Close();
        }
    }
    /// <summary>Nothing the menu does not use reaches the game (hotkeys, the camera taking the mouse on a click); in play mode (F1) everything does.</summary>
    public override void _UnhandledInput(InputEvent e)
    {
        if (_play) return;
        if (e is InputEventKey or InputEventMouseButton or InputEventJoypadButton) GetViewport().SetInputAsHandled();
    }
}
