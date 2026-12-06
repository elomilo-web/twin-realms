using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;

namespace TwinRealms;

/// <summary>
/// AutoPlay's hands: input actions pressed and released as events (Input.ParseInputEvent with an InputEventAction, the path a key or a pad
/// button takes once it is mapped), key events for the screens that read raw keys (the character creator, the build hotbar 1-9), mouse
/// clicks on menu buttons, mouse wheel for zoom, and the camera turned with CameraRig's own mouse-look math (a quiet run never captures the
/// mouse, and the rig only reads mouse motion while it is captured).
/// </summary>
public partial class AutoPlay
{
    readonly HashSet<string> _held = new();
    public int Presses, Clicks;

    /// <summary>Holds or lets go of an input action. Re-presses when something (a menu opening: Inputs.ForceRelease) dropped it.</summary>
    public void Hold(string action, bool on)
    {
        if (!InputMap.HasAction(action)) return;
        if (on)
        {
            if (_held.Add(action) || !Input.IsActionPressed(action)) { Input.ParseInputEvent(new InputEventAction { Action = action, Pressed = true, Strength = 1f }); Presses++; }
        }
        else if (_held.Remove(action) || Input.IsActionPressed(action)) Input.ParseInputEvent(new InputEventAction { Action = action, Pressed = false });
    }
    /// <summary>Press, hold for secs (at least two physics frames), let go.</summary>
    public async Task TapA(string action, float secs = .07f) { Hold(action, true); try { await Wait(secs); } finally { Hold(action, false); } }
    public void ReleaseAll()
    {
        foreach (var a in _held.ToList()) Hold(a, false);
        foreach (var a in new[] { Inputs.Forward, Inputs.Back, Inputs.Left, Inputs.Right, Inputs.Sprint, Inputs.Attack, Inputs.Heavy, Inputs.Guard, Inputs.Jump, Inputs.Roll, Inputs.Dive, "spell1", "spell2", "spell3", "spell4", "spell5", "spell6" })
            if (InputMap.HasAction(a) && Input.IsActionPressed(a)) Input.ParseInputEvent(new InputEventAction { Action = a, Pressed = false });
    }

    /// <summary>A key press and release as the keyboard sends it (Keycode and physical code; Shift as a modifier).</summary>
    public async Task Key(Key k, bool shift = false, float hold = .06f)
    {
        Input.ParseInputEvent(new InputEventKey { Keycode = k, PhysicalKeycode = k, Pressed = true, ShiftPressed = shift }); Presses++;
        await Wait(hold);
        Input.ParseInputEvent(new InputEventKey { Keycode = k, PhysicalKeycode = k, Pressed = false, ShiftPressed = shift });
    }

    // ---------------------------------------------------------------- the camera
    static readonly FieldInfo? _pitchF = typeof(CameraRig).GetField("_pitch", BindingFlags.NonPublic | BindingFlags.Instance);
    static readonly FieldInfo? _pivotF = typeof(CameraRig).GetField("_pivot", BindingFlags.NonPublic | BindingFlags.Instance);
    /// <summary>Mouse look as CameraRig._UnhandledInput does it for a captured mouse: yaw by -dx, pitch by -dy, times the sensitivity.
    /// (Also sent as a real motion event, which the rig ignores while the mouse is free; locked on, the lock steers the camera.)</summary>
    public void MouseLook(float dx, float dy)
    {
        if (!HasHero || P.Rig is not { } rig) return;
        Input.ParseInputEvent(new InputEventMouseMotion { Relative = new Vector2(dx, dy), Position = new Vector2(W / 2f, H / 2f) });
        if (Input.MouseMode == Input.MouseModeEnum.Captured) return;   // the rig did it itself
        rig.RotateY(-dx * rig.Sensitivity);
        SetPitch(Pitch - dy * rig.Sensitivity * (Game.Set.InvertY ? -1f : 1f));
    }
    public float Pitch => HasHero && P.Rig != null && _pitchF?.GetValue(P.Rig) is float f ? f : -.25f;
    public void SetPitch(float p)
    {
        if (!HasHero || P.Rig is not { } rig || _pitchF == null) return;
        p = Mathf.Clamp(p, rig.MinPitch, rig.MaxPitch); _pitchF.SetValue(rig, p);
        if (_pivotF?.GetValue(rig) is Node3D pv) pv.Rotation = new Vector3(p, 0, 0);
    }
    public float Yaw => HasHero && P.Rig != null ? P.Rig.Rotation.Y : 0f;
    /// <summary>The fastest the bot turns the camera, rad/s (about 290 degrees a second: brisk, but a person's turn, never a snap).
    /// Loops that must end facing something turn until TurnTo returns a small angle left, not a fixed number of steps.</summary>
    public const float TurnRate = 5f;
    ulong _lastTurnMs;
    /// <summary>Turns the camera toward a yaw at most maxStep radians (a hand on the mouse turns, it does not snap). Returns the angle left.</summary>
    public float TurnTo(float yaw, float maxStep = 10f)
    {
        if (!HasHero || P.Rig is not { } rig) return 0;
        // 2026-12-06 (the user: "the camera rotation is odd"): calls asked for up to 10 rad in one go, so the view snapped round in a
        // frame. A hand on the mouse turns at most TurnRate rad/s: the step is capped by the time since the last turn (at least one frame's worth)
        ulong now = Time.GetTicksMsec(); float since = Mathf.Clamp((now - _lastTurnMs) / 1000f, 1f / 60f, .1f); _lastTurnMs = now;
        maxStep = Mathf.Min(maxStep, TurnRate * since);
        float d = Mathf.AngleDifference(rig.Rotation.Y, yaw), step = Mathf.Clamp(d, -maxStep, maxStep);
        if (Mathf.Abs(step) > 1e-4f) MouseLook(-step / Mathf.Max(1e-5f, rig.Sensitivity), 0);
        return Mathf.Abs(d - step);
    }
    /// <summary>Turns so the crosshair's ray (the camera ray through the reticle, BlockAim.Ray: what digging, chopping and spell aim use)
    /// points at a spot. Aiming from the hero's eye missed by ~1 m: the over-the-shoulder offset (and the lock-on side offset) move the
    /// crosshair off the hero's line. Far targets (or no camera) fall back to the hero's own line.</summary>
    public float TurnToward(Vector3 at, float maxStep = 10f)
    {
        if (CrossRay() is { } r && Flat(at - r.o) > .6f)
        {
            var w = at - r.o; float err = Mathf.AngleDifference(Util.YawTo(r.d.X, r.d.Z), Util.YawTo(w.X, w.Z));
            return TurnTo(P.Rig!.Rotation.Y + err, maxStep);
        }
        var d = at - P.GlobalPosition; return TurnTo(Util.YawTo(d.X, d.Z), maxStep);
    }
    /// <summary>Pitch (and a small yaw fix) so the crosshair's ray goes through a point.</summary>
    public void LookAtPoint(Vector3 at)
    {
        if (CrossRay() is not null)
        {
            TurnToward(at, .5f);
            for (int i = 0; i < 3 && CrossRay() is { } r; i++)   // the camera sits on a boom: pitching moves the ray's origin, so a few passes
            {
                var w = at - r.o; float fw = new Vector2(w.X, w.Z).Length(), fd = new Vector2(r.d.X, r.d.Z).Length();
                float dp = Mathf.Atan2(w.Y, Mathf.Max(.1f, fw)) - Mathf.Atan2(r.d.Y, Mathf.Max(1e-3f, fd));
                if (Mathf.Abs(dp) < .005f) break;
                SetPitch(Pitch + dp);
            }
            return;
        }
        var from = P.GlobalPosition + Vector3.Up * 1.6f; var d = at - from; float flat = new Vector2(d.X, d.Z).Length();
        SetPitch(Mathf.Atan2(d.Y, Mathf.Max(.1f, flat)));
    }
    /// <summary>The camera ray through the reticle (origin, unit direction), as the game aims; null without a hero camera.</summary>
    (Vector3 o, Vector3 d)? CrossRay()
    {
        if (!HasHero || P.Rig?.Camera is not { } cam || !IsInstanceValid(cam) || !cam.IsInsideTree()) return null;
        var mid = BlockAim.Reticle(cam.GetViewport());
        return (cam.ProjectRayOrigin(mid), cam.ProjectRayNormal(mid).Normalized());
    }
    public async Task Wheel(bool up, int n = 1)
    {
        for (int i = 0; i < n; i++)
        {
            var b = up ? MouseButton.WheelUp : MouseButton.WheelDown;
            Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = b, Pressed = true, Position = new Vector2(W / 2f, H / 2f) });
            Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = b, Pressed = false, Position = new Vector2(W / 2f, H / 2f) });
            await Wait(.05f);
        }
    }

    // ---------------------------------------------------------------- clicking menu controls
    /// <summary>
    /// Clicks a control the way the mouse does (a move there, press, release in window coordinates). A button that did not report the
    /// press is pressed by its signal instead and the miss is noted. Never clicks outside a menu: an in-game click with no menu open would
    /// make the camera take the mouse.
    /// </summary>
    public async Task<bool> Click(Control c, string why = "", bool right = false)
    {
        if (!IsInstanceValid(c) || !c.IsVisibleInTree()) return false;
        LastClick = (c is Button cb ? $"'{cb.Text}'" : c.Name.ToString()) + $" at {Now:0.0} s";   // (named in slow-frame lines)
        // a player scrolls a list to the entry before clicking it: bring the control into view in every scroll box above it
        bool scrolled = false;
        for (var n = c.GetParent(); n != null; n = n.GetParent()) if (n is ScrollContainer sc) { sc.EnsureControlVisible(c); scrolled = true; }
        if (scrolled) { await Wait(.06f); if (!IsInstanceValid(c) || !c.IsVisibleInTree()) return false; }
        bool fired = false, down = false; Action onPress = () => fired = true, onDown = () => down = true; string hovered = "";
        var b = c as BaseButton; if (b != null) { b.Pressed += onPress; b.ButtonDown += onDown; }
        try
        {
            var vpPos = c.GetGlobalTransformWithCanvas() * (c.Size / 2f);
            var win = GetTree().Root.GetFinalTransform() * vpPos;
            Input.ParseInputEvent(new InputEventMouseMotion { Position = win, GlobalPosition = win });
            await Wait(.03f);
            // what the pointer is over (named when the click misses: the cover, or the button itself when the press got lost elsewhere)
            if (GetViewport().GuiGetHoveredControl() is { } hc) hovered = hc == c ? "the button itself" : $"{hc.GetType().Name} '{hc.Name}'{(hc is Button hb && hb.Text != "" ? $" ('{hb.Text}')" : "")} under {hc.GetParent()?.GetType().Name}";
            var btn = right ? MouseButton.Right : MouseButton.Left;   // (right: the pack's drop click on an item cell)
            Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = btn, Pressed = true, Position = win, GlobalPosition = win, ButtonMask = right ? MouseButtonMask.Right : MouseButtonMask.Left });
            await Wait(.05f);
            Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = btn, Pressed = false, Position = win, GlobalPosition = win });
            Clicks++;
            await Wait(.08f);
        }
        finally { if (b != null && IsInstanceValid(b)) { b.Pressed -= onPress; b.ButtonDown -= onDown; } }
        // the press reached the button (button_down) but no 'pressed' came: a toggle already on in a group, or the button rebuilt in its
        // own press (round 24: 'pets: 0' and 'skills: All'); the click landed, so it is not a miss
        if (b != null && !fired && down) { fired = true; Timeline($"click {ButtonText(b)}{(why != "" ? " (" + why + ")" : "")}: it went down but sent no 'pressed' (toggle already on, or rebuilt)"); }
        if (b != null && !fired && IsInstanceValid(b) && b.IsVisibleInTree() && !b.Disabled)
        {
            Issue("low", "ui_click_missed", $"a click on '{ButtonText(b)}'{(why != "" ? " (" + why + ")" : "")} did not press it; the pointer was over {(hovered == "" ? "nothing (off screen?)" : hovered)}; pressed by its signal", shotOk: true);
            b.EmitSignal(BaseButton.SignalName.Pressed); fired = true;
            await Wait(.08f);
        }
        return b == null || fired;
    }
    /// <summary>A button's words; "" for a button already freed (menus rebuild their buttons when one is pressed).</summary>
    public static string ButtonText(BaseButton? b) => b == null || !IsInstanceValid(b) ? "" : b is Button bt ? (bt.Text ?? "").Replace("\n", " ").Trim() : b.Name.ToString();

    /// <summary>Visible, enabled buttons under a node (the open menu), in tree order.</summary>
    public static List<Button> Buttons(Node? root)
    {
        var l = new List<Button>(); if (root == null) return l;
        void Walk(Node n) { foreach (var c in n.GetChildren()) { if (c is Button b && b.IsVisibleInTree() && !b.Disabled) l.Add(b); Walk(c); } }
        Walk(root); return l;
    }
    /// <summary>The open menu's root control (Ui keeps it as its last full-rect child).</summary>
    public static Control? OpenPanel()
    {
        if (Ui.I == null || !Ui.AnyOpen) return null;
        for (int i = Ui.I.GetChildCount() - 1; i >= 0; i--) if (Ui.I.GetChild(i) is Control c && c.IsVisibleInTree() && c.MouseFilter == Control.MouseFilterEnum.Stop && !c.IsQueuedForDeletion()) return c;
        return null;
    }
    /// <summary>Words on buttons the bot never presses while exploring (they end the run, throw things away or change the window).</summary>
    static readonly string[] Unsafe = { "quit", "exit", "title", "delete", "log out", "logout", "disassemble", "scrap", "salvage", "drop", "sell", "destroy", "dismantle",
        "reset", "refund", "respec", "unlearn", "default", "fullscreen", "window", "resolution", "vsync", "unstuck", "online", "host", "join", "multiplayer", "release", "abandon", "discard", "trash", "x",
        // crimes from a random dialog answer (round 18: a resisted arrest set town guards on the hero for the rest of the run; each one
        // killed grew the bounty, and every walk stopped to fight them)
        "resist", "insult", "steal", "pickpocket", "threaten" };
    public static bool SafeButton(Button b)
    {
        string t = ButtonText(b).ToLowerInvariant(); if (t == "") return false;
        foreach (var u in Unsafe) if (u == "x" ? t == "x" : t.Contains(u)) return false;
        return true;
    }
    public static Button? FindButton(Node? root, string text) => Buttons(root).FirstOrDefault(b => ButtonText(b).StartsWith(text, StringComparison.OrdinalIgnoreCase));
}
