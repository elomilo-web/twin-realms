using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// Settings > Interface: how big the interface is drawn (ranges in data/ui_theme.json "scale").
/// Master: the root window's ContentScaleFactor, so every 2D layer (menus, HUD, tooltips, chat, map) grows together and the mouse
/// still lines up (Godot maps input through the same transform); it is capped so the screen keeps UiTheme.ScaleMinScreen of room.
/// Menu: each window's root Control is scaled (Ui.Frame via FitRoot) and sized to the screen divided by it, so windows clamp to the
/// screen as before. Text: a deferred pass multiplies the font size overrides of new controls on the Ui layer (and the Ui theme's
/// default sizes, Ui.MakeTheme). HUD pieces: Hud.cs, UiChat.cs, FloatText and the nameplates read Hud(id) themselves.
/// </summary>
public static class UiScale
{
    static float Clamp(float v, Vector3 r) => float.IsFinite(v) ? Mathf.Clamp(v, r.X, r.Y) : 1f;
    /// <summary>The size of one HUD piece (data/ui_theme.json scale.hudParts id), 1 = normal.</summary>
    public static float Hud(string id) => Game.Set.HudScale != null && Game.Set.HudScale.TryGetValue(id, out var v) ? Clamp(v, UiTheme.ScaleHud) : 1f;
    public static float Menu => Clamp(Game.Set.MenuScale, UiTheme.ScaleMenu);
    public static float Text => Clamp(Game.Set.TextScale, UiTheme.ScaleText);
    public static float Master => Clamp(Game.Set.UiScale, UiTheme.ScaleMaster);
    /// <summary>The master scale really in use (the slider value, capped on a small screen).</summary>
    public static float MasterNow { get; private set; } = 1f;
    /// <summary>The largest master scale this screen allows.</summary>
    public static float MasterCap { get; private set; } = 2f;
    /// <summary>A font size times the text size setting.</summary>
    public static int Tx(int size) => Mathf.Max(8, Mathf.RoundToInt(size * Text));

    static bool _hooked, _busy;
    /// <summary>Applies the settings (Game.ApplyDisplay calls it): the master scale now, and again whenever the window is resized.</summary>
    public static void Apply()
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return;
        if (!_hooked) { _hooked = true; tree.Root.SizeChanged += Refit; }
        Refit(); TextHook(tree);
    }
    static void Refit()
    {
        if (_busy || Engine.GetMainLoop() is not SceneTree tree) return;
        _busy = true;
        try
        {
            var root = tree.Root; float cur = root.ContentScaleFactor;
            var room = root.GetVisibleRect().Size * cur;   // the logical room at factor 1
            var min = UiTheme.ScaleMinScreen;
            MasterCap = room.X > 0 && room.Y > 0 ? Mathf.Min(room.X / Mathf.Max(1, min.X), room.Y / Mathf.Max(1, min.Y)) : 1f;
            float want = Master, k = want > 1f ? Mathf.Max(1f, Mathf.Min(want, MasterCap)) : want;
            MasterNow = k;
            if (Mathf.Abs(cur - k) > .001f) root.ContentScaleFactor = k;
        }
        finally { _busy = false; }
    }

    /// <summary>Scales a full-screen root Control by k and sizes it to the screen divided by k, so its anchored children (a centred
    /// window, a chat box in the corner) stay on screen. Anchors become top-left; call again after a resize.</summary>
    public static void FitRoot(Control root, Vector2 screen, float k)
    {
        root.AnchorLeft = 0; root.AnchorTop = 0; root.AnchorRight = 0; root.AnchorBottom = 0;
        root.Scale = new Vector2(k, k); root.Position = Vector2.Zero; root.Size = screen / k;
    }

    // ---- text size: new controls on the Ui layer get their font size overrides multiplied once (end of the frame they were added in,
    // after the window code has set them). Only hooked while the text size is not 100%.
    static bool _textOn, _queued; static readonly List<Control> _pending = new();
    static readonly string[] SizeNames = { "font_size", "normal_font_size", "bold_font_size", "italics_font_size", "bold_italics_font_size", "mono_font_size" };
    static readonly StringName Done = "tx_done";
    static void TextHook(SceneTree tree)
    {
        bool want = Mathf.Abs(Text - 1f) > .001f;
        if (want == _textOn) return;
        _textOn = want;
        if (want) tree.NodeAdded += OnAdded; else tree.NodeAdded -= OnAdded;
    }
    static void OnAdded(Node n)
    {
        if (n is not Control c) return;
        _pending.Add(c);
        if (!_queued) { _queued = true; Callable.From(Flush).CallDeferred(); }
    }
    static void Flush()
    {
        _queued = false; float k = Text;
        foreach (var c in _pending)
        {
            if (!GodotObject.IsInstanceValid(c) || !c.IsInsideTree() || c.HasMeta(Done) || c.GetCanvasLayerNode() is not Ui) continue;
            c.SetMeta(Done, true);
            foreach (var s in SizeNames) if (c.HasThemeFontSizeOverride(s)) c.AddThemeFontSizeOverride(s, Mathf.Max(8, Mathf.RoundToInt(c.GetThemeFontSize(s) * k)));
        }
        _pending.Clear();
    }
}
