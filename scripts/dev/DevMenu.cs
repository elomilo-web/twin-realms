using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// The dev menu (/dev or /tune in the command bar; admins, own world only): every tunable value of the game in one panel, found automatically
/// (scripts/dev/DevTunables.cs). Left: categories and groups; right: one row per value (slider + number box + min / max for numbers,
/// a tick box for switches, a colour picker for colours), * = changed, "reset" puts the row back. The search box filters every row.
/// Edits save to user://dev_tuning.json and apply live where the game can take them ("live", "reload"); "restart" rows apply next start.
/// Export writes only the changed values in the data/tuning.json shape (docs/DEVMENU.md). Esc (or the controller's B) closes.
/// </summary>
public partial class DevMenu : CanvasLayer
{
    static DevMenu? _i;
    public static bool IsOpen => _i != null && IsInstanceValid(_i);
    const int MaxRows = 300;

    List<Tunable> _all = new();
    Control _root = null!; PanelContainer _panel = null!; ColorRect _shade = null!;
    Tree _tree = null!; VBoxContainer _rows = null!; ScrollContainer _scroll = null!;
    LineEdit _search = null!; Label _head = null!, _headHelp = null!, _status = null!;
    CheckBox _changedOnly = null!, _content = null!, _pause = null!, _dock = null!, _off = null!;
    string _selCat = "", _selGroup = "";
    float _searchT = -1, _saveT = -1, _reloadT = -1; bool _sync;
    readonly HashSet<string> _reloadFiles = new();
    string _pendingSearch = "";
    bool _wasPaused;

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
                    DevTunables.Set(f, p, null); DevTunables.Save(); ReloadNow(f); _i?.Rebuild(); return $"{a[1]} back to its default";
                }
                {
                    int n = DevTunables.Count; var files = DevTunables.AllEdits().Select(x => x.file).Distinct().ToList();
                    DevTunables.ResetAll(); DevTunables.Save(); foreach (var f in files) ReloadNow(f); _i?.Rebuild();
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
                DevTunables.Save(); ReloadNow(f); _i?.Rebuild();
                return $"{a[1]} = {DevTunables.Show(v)}" + (t == null ? " (not a known key: kept anyway)" : t.Live == "restart" ? " (applies after a restart)" : "");
            }
            case "reload": { var files = DevTunables.AllEdits().Select(x => x.file).Where(f => f != "").Distinct().ToList(); var done = files.Select(f => DevTunables.Reload(f)).Where(s => s != "").ToList(); return done.Count == 0 ? "nothing live to reload" : string.Join("; ", done); }
            case "on": case "off":
                DevTunables.Enabled = sub == "on"; DevTunables.Save(); foreach (var f in DevTunables.AllEdits().Select(x => x.file).Distinct()) ReloadNow(f); _i?.Rebuild();
                return sub == "on" ? "dev menu edits ON" : "dev menu edits OFF (the game's own values; data-file values that are not live need a restart)";
        }
        return "usage: /dev [export|reset [key]|search <text>|list|set <key> <value>|reload|on|off]";
    }
    static (string file, string path) SplitKey(string key)
    {
        int c = key.IndexOf(':'); if (c < 0) return ("", key);
        string f = key[..c]; return (f == "game" || f == "tuning.json" ? "" : f, key[(c + 1)..]);
    }
    static void ReloadNow(string file) { if (file != "") DevTunables.Reload(file); }

    // ---------------------------------------------------------------- open / close
    public static void Open(string search)
    {
        Callable.From(() =>
        {
            if (Net.IsClient && !DevCapture.Wanted()) { CommandBar.Print("the dev menu only works in your own world"); return; }
            CommandBar.CloseBar();
            if (IsOpen) { _i!._search.Text = search; _i._searchT = 0; _i._search.GrabFocus(); return; }
            if (Engine.GetMainLoop() is not SceneTree st) return;
            var m = new DevMenu { Name = "DevMenu", _pendingSearch = search }; st.Root.AddChild(m);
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
        _root.AddChild(_panel); Place(false);
        var v = new VBoxContainer(); v.AddThemeConstantOverride("separation", UiTheme.Gap); _panel.AddChild(v);

        // title row
        var top = new HBoxContainer(); top.AddThemeConstantOverride("separation", 8); v.AddChild(top);
        var title = new Label { Text = "DEV MENU" }; title.AddThemeFontSizeOverride("font_size", UiTheme.TitleSize); title.AddThemeColorOverride("font_color", UiTheme.Title); top.AddChild(title);
        _search = new LineEdit { PlaceholderText = "search every setting (name, path, help) ...", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(220, UiTheme.CtlH), ClearButtonEnabled = true };
        _search.TextChanged += _ => _searchT = .2f; top.AddChild(_search);
        top.AddChild(Btn("Reload", "Re-read the data files whose systems can reload (feel, look/sky/fog/water, attacks, monsters, valor, auction, social, dungeons), and rescan for new settings", () => { ReloadAll(); Rebuild(true); }));
        top.AddChild(Btn("Export", "Write only the changed values in the data/tuning.json shape to user://dev_tuning_export.json, exports/ next to the game, and the clipboard", DoExport));
        top.AddChild(Btn("Reset all", "Clear every edit (a backup goes to user://dev_tuning_backup.json)", () => { SetStatus(Command(new[] { "reset" })); }));
        top.AddChild(Btn("Close", "Esc", Close));

        // options row
        var opts = new HBoxContainer(); opts.AddThemeConstantOverride("separation", 14); v.AddChild(opts);
        _changedOnly = Check("Changed only", "Show only the values you changed", false, _ => Rebuild()); opts.AddChild(_changedOnly);
        _content = Check("Content data", "Also list the big content tables (weapons, items, skills, pets, quests, lands ...). Slower to open.", false, _ => Rebuild(true)); opts.AddChild(_content);
        _pause = Check("Pause game", "Pause the world while the menu is open (not in multiplayer). Off: watch changes happen live.", false, on => { if (!Net.Active) GetTree().Paused = on || _wasPaused; }); opts.AddChild(_pause);
        _dock = Check("Dock right", "Shrink the menu to the right side so you can see the world while you tune", false, on => Place(on)); opts.AddChild(_dock);
        _off = Check("Disable all my edits", "Play with the game's own values (your edits are kept; untick to bring them back). Data-file values that are not live need a restart.", !DevTunables.Enabled, on =>
        {
            if (_sync) return; DevTunables.Enabled = !on; DevTunables.Save(); ReloadAll(); Rebuild();
        }); opts.AddChild(_off);

        // body: tree | rows
        var split = new HSplitContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, SplitOffset = 0 }; v.AddChild(split);
        _tree = new Tree { HideRoot = true, CustomMinimumSize = new Vector2(250, 0), SelectMode = Tree.SelectModeEnum.Single, FocusMode = Control.FocusModeEnum.All };
        _tree.AddThemeFontSizeOverride("font_size", UiTheme.Small);
        _tree.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(0, 0, 0, .35f), UiTheme.AccentSoft, 1, 4, 4));
        _tree.AddThemeColorOverride("font_color", UiTheme.Text); _tree.AddThemeColorOverride("font_selected_color", Colors.White);
        _tree.ItemSelected += OnTreeSelect; split.AddChild(_tree);
        var right = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; right.AddThemeConstantOverride("separation", 4); split.AddChild(right);
        _head = new Label(); _head.AddThemeFontSizeOverride("font_size", UiTheme.TabSize); _head.AddThemeColorOverride("font_color", UiTheme.Accent); right.AddChild(_head);
        _headHelp = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, MaxLinesVisible = 5, CustomMinimumSize = new Vector2(200, 0) }; _headHelp.AddThemeFontSizeOverride("font_size", UiTheme.Small); _headHelp.AddThemeColorOverride("font_color", UiTheme.Dim); right.AddChild(_headHelp);
        _scroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }; right.AddChild(_scroll);
        _rows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; _rows.AddThemeConstantOverride("separation", UiTheme.RowGap); _scroll.AddChild(_rows);

        _status = new Label { ClipText = true }; _status.AddThemeFontSizeOverride("font_size", UiTheme.Small); _status.AddThemeColorOverride("font_color", UiTheme.Dim); v.AddChild(_status);

        _search.Text = _pendingSearch;
        Rebuild(true);
        if (_pendingSearch != "") _search.GrabFocus(); else _tree.GrabFocus();
        SetStatus("");
    }

    void Place(bool dock)
    {
        _shade.Visible = !dock;
        _panel.AnchorLeft = dock ? .5f : 0; _panel.AnchorRight = 1; _panel.AnchorTop = 0; _panel.AnchorBottom = 1;
        _panel.OffsetLeft = UiTheme.ScreenMargin * 2; _panel.OffsetRight = -UiTheme.ScreenMargin * 2; _panel.OffsetTop = UiTheme.ScreenMargin * 2; _panel.OffsetBottom = -UiTheme.ScreenMargin * 2;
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
        t.SetFontSize("font_size", "Button", UiTheme.Small); t.SetFontSize("font_size", "Label", UiTheme.Body); t.SetFontSize("font_size", "CheckBox", UiTheme.Small); t.SetFontSize("font_size", "LineEdit", UiTheme.Small);
        return t;
    }
    static Button Btn(string text, string tip, Action a) { var b = new Button { Text = text, TooltipText = tip, FocusMode = Control.FocusModeEnum.All, CustomMinimumSize = new Vector2(0, UiTheme.CtlH) }; b.Pressed += a; return b; }
    static CheckBox Check(string text, string tip, bool on, Action<bool> a) { var c = new CheckBox { Text = text, TooltipText = tip, ButtonPressed = on, FocusMode = Control.FocusModeEnum.All }; c.Toggled += v => a(v); return c; }

    // ---------------------------------------------------------------- tree
    void Rebuild(bool fresh = false)
    {
        if (!IsInstanceValid(this) || _tree == null) return;
        _sync = true; _off.ButtonPressed = !DevTunables.Enabled; _sync = false;
        _all = DevTunables.Discover(_content.ButtonPressed, fresh);
        string selCat = _selCat, selGroup = _selGroup;
        _tree.Clear(); var root = _tree.CreateItem();
        var all = _tree.CreateItem(root); all.SetText(0, $"All ({_all.Count})"); all.SetMetadata(0, "|");
        var ch = _tree.CreateItem(root); ch.SetText(0, $"Changed ({DevTunables.Count})"); ch.SetMetadata(0, "*|"); ch.SetCustomColor(0, UiTheme.Highlight);
        TreeItem? sel = null;
        var cats = _all.GroupBy(t => t.Category).OrderBy(g => { int i = Array.IndexOf(DevTunables.CatOrder, g.Key); return i < 0 ? 999 : i; }).ThenBy(g => g.Key);
        foreach (var cg in cats)
        {
            var ci = _tree.CreateItem(root); int nc = cg.Count(DevTunables.Changed);
            ci.SetText(0, $"{cg.Key} ({cg.Count()})" + (nc > 0 ? $"  *{nc}" : "")); ci.SetMetadata(0, cg.Key + "|"); ci.Collapsed = cg.Key == "Content data" || cg.Key != selCat;
            if (nc > 0) ci.SetCustomColor(0, UiTheme.Highlight);
            if (cg.Key == selCat && selGroup == "") sel = ci;
            foreach (var gg in cg.GroupBy(t => t.Group).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var gi = _tree.CreateItem(ci); int ng = gg.Count(DevTunables.Changed);
                gi.SetText(0, $"{gg.Key} ({gg.Count()})" + (ng > 0 ? $"  *{ng}" : "")); gi.SetMetadata(0, cg.Key + "|" + gg.Key);
                if (ng > 0) gi.SetCustomColor(0, UiTheme.Highlight);
                if (cg.Key == selCat && gg.Key == selGroup) sel = gi;
            }
        }
        if (selCat == "*") sel = ch;
        (sel ?? all).Select(0); _tree.ScrollToItem(sel ?? all);
        ShowRows();
    }
    void OnTreeSelect()
    {
        var it = _tree.GetSelected(); if (it == null) return;
        var meta = it.GetMetadata(0).AsString(); int bar = meta.IndexOf('|');
        string cat = meta[..bar], grp = meta[(bar + 1)..];
        if (cat == _selCat && grp == _selGroup && _rows.GetChildCount() > 0) return;
        _selCat = cat; _selGroup = grp; ShowRows();
        if (cat != "" && cat != "*" && grp == "") it.Collapsed = false;
    }

    // ---------------------------------------------------------------- rows
    void ShowRows()
    {
        foreach (var c in _rows.GetChildren()) { _rows.RemoveChild(c); c.QueueFree(); }
        string q = _search.Text.Trim();
        IEnumerable<Tunable> list;
        if (q != "")
        {
            var words = q.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            list = _all.Where(t => { string hay = (t.Key + " " + t.Category + " " + t.Group + " " + t.Help).ToLowerInvariant(); return words.All(hay.Contains); });
            _head.Text = $"Search: {q}"; _headHelp.Text = "Every category. Clear the search box to browse the tree.";
        }
        else if (_selCat == "*") { list = _all.Where(DevTunables.Changed); _head.Text = "Changed values"; _headHelp.Text = "Everything you changed. Export (or /dev export) writes these in the data/tuning.json shape."; }
        else if (_selCat == "") { list = _all; _head.Text = "All settings"; _headHelp.Text = "Pick a category on the left, or search. Rows: * = changed by you; live = applies at once; reload = applied by reloading that system (automatic); restart = applies the next time the game starts."; }
        else
        {
            list = _all.Where(t => t.Category == _selCat && (_selGroup == "" || t.Group == _selGroup));
            _head.Text = _selGroup == "" ? _selCat : $"{_selCat} > {_selGroup}";
            _headHelp.Text = _selGroup == "" ? "" : list.Select(t => t.SectionHelp).FirstOrDefault(h => h != "") ?? "";
            _headHelp.TooltipText = _headHelp.Text;
        }
        if (_changedOnly.ButtonPressed) list = list.Where(DevTunables.Changed);
        var rows = list.ToList(); bool many = q != "" || _selGroup == "" ;
        int n = 0;
        string lastGroup = "";
        foreach (var t in rows)
        {
            if (n >= MaxRows) break;
            if (many && t.Group != lastGroup)
            {
                lastGroup = t.Group;
                var gl = new Label { Text = $"{t.Category} > {t.Group}" }; gl.AddThemeFontSizeOverride("font_size", UiTheme.Small); gl.AddThemeColorOverride("font_color", UiTheme.Accent); _rows.AddChild(gl);
            }
            _rows.AddChild(Row(t, many)); n++;
        }
        if (rows.Count > MaxRows) { var more = new Label { Text = $"showing {MaxRows} of {rows.Count}: pick a group on the left or search to narrow it" }; more.AddThemeColorOverride("font_color", UiTheme.Highlight); _rows.AddChild(more); }
        if (rows.Count == 0) { var none = new Label { Text = q != "" ? "nothing matches" : "nothing here" }; none.AddThemeColorOverride("font_color", UiTheme.Dim); _rows.AddChild(none); }
        _scroll.ScrollVertical = 0;
        SetStatus("");
    }

    Control Row(Tunable t, bool full)
    {
        var box = new VBoxContainer(); box.AddThemeConstantOverride("separation", 0);
        var line = new HBoxContainer(); line.AddThemeConstantOverride("separation", 6); box.AddChild(line);
        var mark = new Label { Text = " ", CustomMinimumSize = new Vector2(12, 0) }; mark.AddThemeColorOverride("font_color", UiTheme.Highlight); line.AddChild(mark);
        string label = full ? t.Path : t.Rel;
        var name = new Label { Text = label, CustomMinimumSize = new Vector2(230, 0), ClipText = true, MouseFilter = Control.MouseFilterEnum.Pass };
        name.AddThemeFontSizeOverride("font_size", UiTheme.Small);
        string baseS = DevTunables.Show(DevTunables.Base(t));
        name.TooltipText = $"{t.Key}\ndefault: {baseS}" + (t.CodeDefault is { } cd && t.Kind == TKind.Num && Math.Abs(cd - t.BaseNum) > 1e-6 ? $" (code default {DevTunables.Show((double)cd)})" : "") + (t.CodeOnly ? " (only in the code)" : "")
            + $"\napplies: {LiveText(t.Live)}" + (t.SectionHelp != "" ? "\n\n" + Wrap(t.SectionHelp) : "");
        line.AddChild(name);
        var tag = new Label { Text = t.Live, CustomMinimumSize = new Vector2(48, 0), TooltipText = LiveText(t.Live), MouseFilter = Control.MouseFilterEnum.Pass };
        tag.AddThemeFontSizeOverride("font_size", UiTheme.Tiny); tag.AddThemeColorOverride("font_color", t.Live == "restart" ? new Color("c8a070") : t.Live == "live" ? new Color("7fe0a0") : UiTheme.Accent); line.AddChild(tag);
        Action refreshMark = () => { bool c = DevTunables.Changed(t); mark.Text = c ? "*" : " "; name.AddThemeColorOverride("font_color", c ? UiTheme.Highlight : UiTheme.Text); };
        Action<object?> setV = v => { DevTunables.Set(t, v); refreshMark(); Changed(t); };
        Action? resetUi = null;

        switch (t.Kind)
        {
            case TKind.Bool:
            {
                var cb = new CheckBox { ButtonPressed = DevTunables.Value(t) is true, FocusMode = Control.FocusModeEnum.All, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                cb.Toggled += on => { if (!_sync) setV(on); }; line.AddChild(cb);
                resetUi = () => { _sync = true; cb.ButtonPressed = t.BaseBool; _sync = false; };
                break;
            }
            case TKind.Color:
            {
                string cur = DevTunables.Value(t) as string ?? t.BaseText;
                var cp = new ColorPickerButton { Color = ToColor(cur), EditAlpha = cur.TrimStart('#').Length == 8, CustomMinimumSize = new Vector2(90, UiTheme.CtlH - 4), FocusMode = Control.FocusModeEnum.All };
                var hex = new LineEdit { Text = cur, CustomMinimumSize = new Vector2(90, 0), SelectAllOnFocus = true };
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
                var sl = new HSlider { MinValue = lo, MaxValue = hi, Step = 0, Value = cur, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(160, UiTheme.CtlH - 6), FocusMode = Control.FocusModeEnum.All, AllowGreater = true, AllowLesser = true,
                    TooltipText = "drag; hold Shift for fine steps (mouse and arrow keys)" };
                sl.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
                var num = new LineEdit { Text = Fmt(cur), CustomMinimumSize = new Vector2(84, 0), SelectAllOnFocus = true, TooltipText = "type a value, Enter" };
                var mn = new LineEdit { Text = Fmt(lo), CustomMinimumSize = new Vector2(56, 0), TooltipText = "slider minimum", SelectAllOnFocus = true }; mn.AddThemeColorOverride("font_color", UiTheme.Dim);
                var mx = new LineEdit { Text = Fmt(hi), CustomMinimumSize = new Vector2(56, 0), TooltipText = "slider maximum", SelectAllOnFocus = true }; mx.AddThemeColorOverride("font_color", UiTheme.Dim);
                bool whole = t.BaseNum == Math.Round(t.BaseNum) && Math.Abs(t.BaseNum) >= 2;
                void Apply(double v, bool fromSlider)
                {
                    v = Round(v); if (whole && !Input.IsKeyPressed(Key.Shift) && fromSlider) v = Math.Round(v);
                    _sync = true; if (!fromSlider) { if (v < sl.MinValue) { sl.MinValue = v; mn.Text = Fmt(v); } if (v > sl.MaxValue) { sl.MaxValue = v; mx.Text = Fmt(v); } sl.Value = v; } num.Text = Fmt(v); _sync = false;
                    setV(v);
                }
                sl.ValueChanged += v => { if (!_sync) Apply(v, true); };
                sl.GuiInput += e =>
                {
                    double range = sl.MaxValue - sl.MinValue; if (range <= 0) return;
                    bool shift = Input.IsKeyPressed(Key.Shift);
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
                line.AddChild(sl); line.AddChild(num); line.AddChild(mn); line.AddChild(mx);
                resetUi = () => { _sync = true; sl.Value = t.BaseNum; num.Text = Fmt(t.BaseNum); _sync = false; };
                break;
            }
        }
        var rb = new Button { Text = "reset", TooltipText = "back to " + baseS, FocusMode = Control.FocusModeEnum.All };
        rb.Pressed += () => { resetUi?.Invoke(); setV(null); };
        line.AddChild(rb);
        if (t.Help != "")
        {
            var h = new Label { Text = t.Help, ClipText = true, TooltipText = Wrap(t.Help), MouseFilter = Control.MouseFilterEnum.Pass, CustomMinimumSize = new Vector2(100, 0) };
            h.AddThemeFontSizeOverride("font_size", UiTheme.Tiny); h.AddThemeColorOverride("font_color", UiTheme.Dim);
            var pad = new MarginContainer(); pad.AddThemeConstantOverride("margin_left", 18); pad.AddChild(h); box.AddChild(pad);
        }
        refreshMark();
        return box;
    }

    static string LiveText(string live) => live switch
    {
        "live" => "at once wherever the code reads it at use (most Tune values); a value read once at start needs a restart",
        "reload" => "the menu reloads that system right after a change (automatic)",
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
        if (t.File != "" && t.Live == "reload") { _reloadFiles.Add(t.File); _reloadT = .12f; }
        SetStatus(t.Live == "restart" ? $"{t.Key}: saved, applies after a restart" : "");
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
        _status.Text = (s != "" ? s + "   |   " : "") + $"{DevTunables.Count} edit(s), {state}, saved in {ProjectSettings.GlobalizePath(DevTunables.SavePath)}   |   Esc closes, Shift = fine slider";
    }

    // ---------------------------------------------------------------- per frame / input
    public override void _Process(double delta)
    {
        float dt = (float)delta;
        if (Input.MouseMode != Input.MouseModeEnum.Visible) Input.MouseMode = Input.MouseModeEnum.Visible;
        if (_searchT >= 0 && (_searchT -= dt) < 0) { _searchT = -1; ShowRows(); }
        if (_saveT > 0 && (_saveT -= dt) <= 0 && DevTunables.Dirty) DevTunables.Save();
        if (_reloadT > 0 && (_reloadT -= dt) <= 0)
        {
            var done = _reloadFiles.Select(DevTunables.Reload).Where(s => s != "").ToList(); _reloadFiles.Clear();
            if (done.Count > 0) SetStatus(string.Join("; ", done));
        }
        if (!Ui.InGame && !DevCapture.Wanted()) Close();   // back to the title screen
    }
    public override void _Input(InputEvent e)
    {
        if (e.IsActionPressed("ui_cancel") || e is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            GetViewport().SetInputAsHandled(); Close();
        }
    }
    /// <summary>Nothing the menu does not use reaches the game (hotkeys, the camera taking the mouse on a click).</summary>
    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventKey or InputEventMouseButton or InputEventJoypadButton) GetViewport().SetInputAsHandled();
    }
}
