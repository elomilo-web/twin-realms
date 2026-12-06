using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Godot;

namespace TwinRealms;

/// <summary>
/// The world colour panel (2026-12-06, the owner: "create dev mode command for me to change colours in real time of the world like
/// contrast, brightness, vibrance"). Open with /look or F7 (dev / admin). Every slider is a live multiplier (or shift) laid over the
/// finished day look (World.UpdateVisuals: look.json env + lighting.json keys + weather), so it works at any time of day:
/// brightness, contrast, saturation, vibrance (a colour LUT: boosts dull colours more than vivid ones), exposure, tonemap white, sun
/// strength, sun warmth, sky fill (ambient), fog, glow strength, glow threshold, grass plant tint (warmth / brightness).
/// Save writes them into data/look.json "grade" (loaded at start, so they stay) and user://dev_look.json; Reset goes back to the last
/// saved values; Defaults sets every slider to neutral.
/// </summary>
public static class DevLook
{
    public sealed class Knob { public string Key = "", Label = ""; public float Min, Max, Def, Val; }
    public static readonly List<Knob> Knobs = new()
    {
        K("brightness", "Brightness", .5f, 1.6f, 1f), K("contrast", "Contrast", .5f, 1.8f, 1f), K("saturation", "Saturation", 0f, 2f, 1f),
        K("vibrance", "Vibrance", -1f, 1f, 0f), K("exposure", "Exposure", .3f, 2f, 1f), K("white", "Tonemap white", .3f, 3f, 1f),
        K("sun", "Sun strength", 0f, 2f, 1f), K("sunWarmth", "Sun warmth (cool .. warm)", -1f, 1f, 0f), K("ambient", "Sky fill (ambient)", 0f, 3f, 1f),
        K("fog", "Fog", 0f, 3f, 1f), K("glow", "Glow strength", 0f, 3f, 1f), K("glowThreshold", "Glow threshold", .3f, 3f, 1f),
        K("grassWarmth", "Grass tint (blue .. yellow)", -1f, 1f, 0f), K("grassBright", "Grass brightness", .5f, 1.5f, 1f),
    };
    static Knob K(string k, string l, float a, float b, float d) => new() { Key = k, Label = l, Min = a, Max = b, Def = d, Val = d };
    static bool _loaded; static float _lutVib = 0f; static ImageTexture3D? _lut;

    public static float V(string k) { Load(); foreach (var n in Knobs) if (n.Key == k) return n.Val; return 0f; }
    public static void Set(string k, float v) { foreach (var n in Knobs) if (n.Key == k) n.Val = Mathf.Clamp(v, n.Min, n.Max); }

    /// <summary>The saved grade: data/look.json "grade".</summary>
    public static void Load()
    {
        if (_loaded) return; _loaded = true;
        try
        {
            using var d = JsonUtil.Load("res://data/look.json");
            if (d.RootElement.TryGetProperty("grade", out var g)) foreach (var n in Knobs) n.Val = Mathf.Clamp(JsonUtil.F(g, n.Key, n.Def), n.Min, n.Max);
        }
        catch { }
    }
    public static void Reload() { _loaded = false; foreach (var n in Knobs) n.Val = n.Def; Load(); }
    public static void Defaults() { foreach (var n in Knobs) n.Val = n.Def; }

    /// <summary>Lays the grade over the finished look (called at the end of World.UpdateVisuals and every frame while the panel is open).</summary>
    public static void Apply(Godot.Environment env, DirectionalLight3D sun)
    {
        Load();
        env.AdjustmentBrightness *= V("brightness"); env.AdjustmentContrast *= V("contrast"); env.AdjustmentSaturation *= V("saturation");
        env.TonemapExposure *= V("exposure"); env.TonemapWhite *= V("white");
        sun.LightEnergy *= V("sun");
        float wm = V("sunWarmth"); if (Mathf.Abs(wm) > .001f) { var c = sun.LightColor; sun.LightColor = wm > 0 ? new Color(c.R, c.G * (1 - .12f * wm), c.B * (1 - .4f * wm)) : new Color(c.R * (1 + .3f * wm), c.G * (1 + .08f * wm), c.B); }
        env.AmbientLightEnergy *= V("ambient"); env.FogDensity *= V("fog");
        env.GlowIntensity *= V("glow"); env.GlowHdrThreshold *= V("glowThreshold");
        float vib = V("vibrance");
        if (Mathf.Abs(vib) < .005f) { if (env.AdjustmentColorCorrection == _lut && _lut != null) env.AdjustmentColorCorrection = null; }
        else { if (_lut == null || Mathf.Abs(_lutVib - vib) > .004f) { _lut = VibranceLut(vib); _lutVib = vib; } env.AdjustmentColorCorrection = _lut; }
        if (BlockPlants.Mat is { } pm)
        {
            float gw = V("grassWarmth"), gb = V("grassBright");
            pm.SetShaderParameter("tint", new Color(gb * (1 + .12f * gw), gb, gb * (1 - .3f * gw)));
        }
    }

    /// <summary>A 3D colour LUT: dull colours get more saturation than vivid ones (vibrance), lightness kept.</summary>
    static ImageTexture3D VibranceLut(float v)
    {
        const int N = 17; var imgs = new Godot.Collections.Array<Image>();
        for (int b = 0; b < N; b++)
        {
            var img = Image.CreateEmpty(N, N, false, Image.Format.Rgb8);
            for (int g = 0; g < N; g++)
                for (int r = 0; r < N; r++)
                {
                    float R = r / (N - 1f), G = g / (N - 1f), B = b / (N - 1f);
                    float mx = Mathf.Max(R, Mathf.Max(G, B)), mn = Mathf.Min(R, Mathf.Min(G, B)), sat = mx - mn, l = R * .3f + G * .59f + B * .11f;
                    float k = 1f + v * (1f - sat) * 1.2f;
                    img.SetPixel(r, g, new Color(Mathf.Clamp(l + (R - l) * k, 0, 1), Mathf.Clamp(l + (G - l) * k, 0, 1), Mathf.Clamp(l + (B - l) * k, 0, 1)));
                }
            imgs.Add(img);
        }
        var t = new ImageTexture3D(); t.Create(Image.Format.Rgb8, N, N, N, false, imgs); return t;
    }

    /// <summary>Writes the grade into data/look.json "grade" (one line, the rest of the file untouched) and user://dev_look.json.</summary>
    public static string Save()
    {
        var sb = new StringBuilder("{ ");
        for (int i = 0; i < Knobs.Count; i++) sb.Append(i > 0 ? ", " : "").Append('"').Append(Knobs[i].Key).Append("\": ").Append(Knobs[i].Val.ToString("0.###", CultureInfo.InvariantCulture));
        sb.Append(" }"); string obj = sb.ToString();
        try { using var f = FileAccess.Open("user://dev_look.json", FileAccess.ModeFlags.Write); f?.StoreString(obj); } catch { }
        string path = ProjectSettings.GlobalizePath("res://data/look.json");
        try
        {
            if (!System.IO.File.Exists(path)) return "saved to user://dev_look.json only (data/look.json is not writable here)";
            string t = System.IO.File.ReadAllText(path);
            const string help = "\"_gradeHelp\": \"the dev colour panel (/look or F7, scripts/dev/LookPanel.cs): multipliers over the finished look (1 = as is; vibrance / warmth 0 = as is)\",";
            var rx = new Regex("\"grade\"\\s*:\\s*\\{[^{}]*\\}");
            if (rx.IsMatch(t)) t = rx.Replace(t, "\"grade\": " + obj, 1);
            else { int i = t.IndexOf('{'); t = t.Insert(i + 1, "\n " + help + "\n \"grade\": " + obj + ","); }
            using (JsonDocument.Parse(t)) { }   // never write a broken file
            System.IO.File.WriteAllText(path, t, new UTF8Encoding(false));
            return "saved to data/look.json \"grade\"";
        }
        catch (Exception e) { return "save failed: " + e.Message; }
    }
}

/// <summary>The panel itself: a slider per knob, Save / Reset / Defaults / Close. F7 or /look toggles it.</summary>
public partial class LookPanel : CanvasLayer
{
    static LookPanel? _i;
    public static bool IsOpen => _i != null && IsInstanceValid(_i);
    readonly Dictionary<string, (HSlider s, Label v)> _rows = new();
    Label _status = null!;

    public static void RegisterCommands()
    {
        Commands.Add(new Cmd { Name = "look", Usage = "/look [save|reset|defaults]", Perm = CmdPerm.Dev, Help = "world colour panel: live brightness, contrast, saturation, vibrance, exposure, sun, sky fill, fog, glow, grass tint (also F7)",
            Run = (_, a) => a.Length > 0 && a[0] == "save" ? DevLook.Save() : a.Length > 0 && a[0] == "reset" ? Do(DevLook.Reload, "reset to the saved grade") : a.Length > 0 && a[0] == "defaults" ? Do(DevLook.Defaults, "all neutral") : Toggle() });
        Callable.From(() => { if (Engine.GetMainLoop() is SceneTree st && st.Root.GetNodeOrNull("LookKey") == null) st.Root.AddChild(new LookKey { Name = "LookKey" }); }).CallDeferred();
    }
    static string Do(Action a, string msg) { a(); World.I?.RefreshLook(); if (IsOpen) _i!.Sync(); return msg; }
    public static string Toggle()
    {
        Callable.From(() =>
        {
            if (IsOpen) { _i!.Close(); return; }
            CommandBar.CloseBar();
            if (Engine.GetMainLoop() is SceneTree st) st.Root.AddChild(new LookPanel { Name = "LookPanel" });
        }).CallDeferred();
        return "colour panel";
    }

    public override void _Ready()
    {
        _i = this; Layer = 72; ProcessMode = ProcessModeEnum.Always; DevLook.Load();
        Input.MouseMode = Input.MouseModeEnum.Visible;
        var panel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Stop, Position = new Vector2(16, 70) };
        panel.AddThemeStyleboxOverride("panel", UiTheme.Box(UiTheme.Panel, UiTheme.AccentSoft, 1, UiTheme.PadX, UiTheme.PadY, UiTheme.GlowSize));
        AddChild(panel);
        var v = new VBoxContainer(); v.AddThemeConstantOverride("separation", 4); panel.AddChild(v);
        v.AddChild(new Label { Text = "World colours (live)  -  F7 / Esc closes" });
        foreach (var k in DevLook.Knobs)
        {
            var row = new HBoxContainer(); v.AddChild(row);
            row.AddChild(new Label { Text = k.Label, CustomMinimumSize = new Vector2(230, 0) });
            var s = new HSlider { MinValue = k.Min, MaxValue = k.Max, Step = .01, Value = k.Val, CustomMinimumSize = new Vector2(240, 22), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            var val = new Label { Text = k.Val.ToString("0.00", CultureInfo.InvariantCulture), CustomMinimumSize = new Vector2(48, 0) };
            string key = k.Key;
            s.ValueChanged += x => { DevLook.Set(key, (float)x); val.Text = ((float)x).ToString("0.00", CultureInfo.InvariantCulture); World.I?.RefreshLook(); };
            row.AddChild(s); row.AddChild(val); _rows[key] = (s, val);
        }
        var b = new HBoxContainer(); b.AddThemeConstantOverride("separation", 8); v.AddChild(b);
        Btn(b, "Save", () => _status.Text = DevLook.Save());
        Btn(b, "Reset", () => { DevLook.Reload(); Sync(); World.I?.RefreshLook(); _status.Text = "back to the saved grade"; });
        Btn(b, "Defaults", () => { DevLook.Defaults(); Sync(); World.I?.RefreshLook(); _status.Text = "all neutral (Save to keep)"; });
        Btn(b, "Close", Close);
        _status = new Label { Text = "" }; v.AddChild(_status);
    }
    static void Btn(HBoxContainer box, string t, Action a) { var x = new Button { Text = t }; x.Pressed += a; box.AddChild(x); }
    void Sync() { foreach (var k in DevLook.Knobs) if (_rows.TryGetValue(k.Key, out var r)) { r.s.SetValueNoSignal(k.Val); r.v.Text = k.Val.ToString("0.00", CultureInfo.InvariantCulture); } }
    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }) { Close(); GetViewport().SetInputAsHandled(); }
    }
    void Close()
    {
        if (Ui.InGame && !Ui.AnyOpen && !GetTree().Paused && !CommandBar.IsOpen && !DevMenu.IsOpen) Input.MouseMode = Input.MouseModeEnum.Captured;
        QueueFree(); _i = null;
    }
    public override void _ExitTree() { if (_i == this) _i = null; }
}

/// <summary>F7: the colour panel (dev / admin, in game).</summary>
public partial class LookKey : Node
{
    public override void _Ready() => ProcessMode = ProcessModeEnum.Always;
    public override void _Input(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.F7 } || !Ui.InGame || CommandBar.IsOpen) return;
        if (!Admin.IsAdmin && !DevCapture.Wanted() && !OS.IsDebugBuild()) return;
        LookPanel.Toggle(); GetViewport().SetInputAsHandled();
    }
}

public partial class World
{
    /// <summary>The colour panel moved a slider: redo the look now (UpdateVisuals lays DevLook over it at its end).</summary>
    public void RefreshLook() { if (_built) UpdateVisuals(0, true); }
}
