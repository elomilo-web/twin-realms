using Godot;

namespace TwinRealms;

/// <summary>
/// The corgi's revenge (2026-12-06, CorgiWorld.Harm after its one warning): about eight seconds played only on the victim's own game.
/// All input stops (Player.CorgiCutTick holds the hero), the HUD steps aside, letterbox bars come in and a cinematic camera takes over:
/// the corgi grows and looms (a low shot from behind the hero), lunges and grabs the hero in its jaws, shakes them, throws them down,
/// then devours them in a comedic dust cloud of chomps ("CHOMP!", stars, no blood), licks its lips and shrinks back. Then the hero dies,
/// loses the corgi if it was theirs, half their gold, and gets Navi Chow (CorgiWorld.Devoured).
/// </summary>
public partial class CorgiCutscene : CanvasLayer
{
    public static bool Active => _i != null && IsInstanceValid(_i);
    /// <summary>Where the hero is held this frame, whether it is drawn, and its clip (Player.CorgiCutTick).</summary>
    public static Vector3 HeroAt; public static bool HeroHidden; public static string HeroClip = "hit"; public static float HeroYaw;
    static CorgiCutscene? _i;
    const float Len = 8.2f;
    Corgi _c = null!; Player _p = null!; float _t, _grow = 6f, _chompAt = -1, _dustT; int _chomps; bool _landed, _ate, _said;
    Camera3D _cam = null!; Camera3D? _prev; ColorRect _top = null!, _bot = null!, _fade = null!; Label _txt = null!;
    Vector3 _c0, _h0, _f, _s, _land, _camPos; bool _camSet;

    public static void Play(Corgi c, Player p)
    {
        if (Active || Game.Root == null) return;
        _i = new CorgiCutscene { Name = "CorgiCutscene", _c = c, _p = p }; Game.Root.AddChild(_i);
    }

    public override void _Ready()
    {
        Layer = 60;
        _top = new ColorRect { Color = Colors.Black }; _bot = new ColorRect { Color = Colors.Black }; _fade = new ColorRect { Color = new Color(0, 0, 0, 0) };
        foreach (var r in new[] { _top, _bot, _fade }) { r.MouseFilter = Control.MouseFilterEnum.Ignore; AddChild(r); }
        _fade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _txt = new Label { HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore, Modulate = new Color(1, 1, 1, 0) };
        _txt.AddThemeFontSizeOverride("font_size", 44); _txt.AddThemeColorOverride("font_color", new Color(1f, .9f, .95f));
        _txt.AddThemeColorOverride("font_outline_color", new Color(.25f, .05f, .15f)); _txt.AddThemeConstantOverride("outline_size", 12); AddChild(_txt);
        _grow = Mathf.Max(2f, CorgiWorld.F("harm", "growTo", 6f));
        _c.Cut = true; _c.CutGrow = 1; _c.Velocity = Vector3.Zero;
        _c0 = _c.GlobalPosition; _h0 = _p.GlobalPosition;
        var d = _h0 - _c0; d.Y = 0; if (d.LengthSquared() < .01f) d = -_p.Facing();
        // the corgi steps back so the grown body has room, facing the hero
        _f = d.Normalized(); _s = _f.Cross(Vector3.Up);
        // (grown, its head reaches about 0.75 x its height in front of it: the hero stands just beyond, and lands where the chomps reach)
        float want = Mathf.Max(d.Length(), CorgiWorld.Height * .85f * _grow + .4f); _c0 = new Vector3(_h0.X, _c0.Y, _h0.Z) - _f * want;
        _c.Teleport(_c0); _c.FaceYaw(Util.YawTo(_f.X, _f.Z));
        _land = new Vector3(_c0.X, _h0.Y, _c0.Z) + _f * (CorgiWorld.Height * .7f * _grow);
        HeroAt = _h0; HeroHidden = false; HeroClip = "hit"; HeroYaw = Util.YawTo(-_f.X, -_f.Z);
        _prev = GetViewport().GetCamera3D();
        _cam = new Camera3D { Fov = 58f, Far = 3000f }; Game.Root!.AddChild(_cam); _cam.Current = true;
        Sfx.Play("roar", .5f, 1.4f); Say(CorgiWorld.Line("warn") is { Length: > 0 } w ? w.Replace("Be careful", "I said be careful") : "I said be careful...");
    }

    void Say(string s) { _txt.Text = s; _txt.Modulate = new Color(1, 1, 1, 1); _sayT = 2.2f; }
    float _sayT;
    static float Ease(float k) { k = Mathf.Clamp(k, 0, 1); return k * k * (3 - 2 * k); }
    static float Seg(float t, float a, float b) => Mathf.Clamp((t - a) / (b - a), 0, 1);

    public override void _Process(double delta)
    {
        float dt = Mathf.Min((float)delta, .1f); _t += dt;
        if (!IsInstanceValid(_c) || !IsInstanceValid(_p)) { End(); return; }
        var sz = GetViewport().GetVisibleRect().Size; float bar = sz.Y * .11f * Mathf.Clamp(Mathf.Min(_t / .5f, (Len - _t) / .5f), 0, 1);
        _top.Position = Vector2.Zero; _top.Size = new Vector2(sz.X, bar); _bot.Position = new Vector2(0, sz.Y - bar); _bot.Size = new Vector2(sz.X, bar);
        _txt.Position = new Vector2(0, sz.Y * .74f); _txt.Size = new Vector2(sz.X, 60);
        if (_sayT > 0) { _sayT -= dt; if (_sayT < .5f) _txt.Modulate = new Color(1, 1, 1, Mathf.Max(0, _sayT / .5f)); }
        _fade.Color = new Color(0, 0, 0, Mathf.Clamp((_t - (Len - .6f)) / .6f, 0, 1));

        float t = _t, G = _grow;
        // ---- the corgi: grow and loom (0-1.4), grab (1.4-2.0), shake (2.0-3.4), throw (3.4-4.0), devour (4.0-6.4), burp and shrink (6.4-8)
        float grow = 1 + (G - 1) * Ease(Seg(t, .2f, 1.4f)) - (G - 1) * Ease(Seg(t, 6.7f, 7.7f));
        _c.CutGrow = grow;
        float lunge = Mathf.Sin(Mathf.Pi * Seg(t, 1.35f, 2.05f));
        float jaw = t < 1.4f ? .15f + .1f * Mathf.Sin(t * 9f) : t < 1.85f ? .9f * Seg(t, 1.4f, 1.6f) : t < 3.4f ? .08f : t < 3.6f ? .7f : t < 4.0f ? .2f : 0;
        float neck = t < 1.4f ? .12f : t < 2.05f ? -.55f * lunge : t < 3.4f ? .35f * Seg(t, 2.0f, 2.3f) : t < 4.0f ? .35f - .5f * Seg(t, 3.4f, 3.7f) : -.15f;
        float shake = t >= 2.0f && t < 3.4f ? Mathf.Sin((t - 2f) * 44f) * .55f * Mathf.Sin(Mathf.Pi * Seg(t, 2f, 3.4f)) : 0;
        // the chomps: the head dives onto the hero every half second
        if (t >= 4.0f && t < 6.4f)
        {
            float ph = (t - 4f) / .5f, c = ph - Mathf.Floor(ph);
            neck = -.75f * Mathf.Sin(Mathf.Pi * Mathf.Min(1, c * 1.6f)); jaw = c < .35f ? .8f * (c / .35f) : c < .5f ? .8f * (1 - (c - .35f) / .15f) : 0;
            int n = (int)ph; if (n != _chomps && c > .45f) { _chomps = n; Chomp(); }
        }
        if (t >= 6.4f) { jaw = t < 6.9f ? .5f * Mathf.Sin(Mathf.Pi * Seg(t, 6.4f, 6.9f)) : 0; neck = .2f * Mathf.Sin(Mathf.Pi * Seg(t, 6.4f, 7.4f)); }
        _c.CutLunge = lunge * 1.2f; _c.CutJaw = jaw; _c.CutNeck = neck; _c.CutShake = shake; _c.CutSit = Seg(t, 6.3f, 6.8f);
        _c.Teleport(_c0); _c.FaceYaw(Util.YawTo(_f.X, _f.Z));
        if (t < 1.4f && (_dustT -= dt) <= 0) { _dustT = .25f; Fx.Burst(_c0, new Color(.6f, .52f, .44f), 5, 2f * grow, .5f, .1f * grow, -4f, "dirt"); _p.Rig?.Shake(.05f); }

        // ---- the hero
        var bite = _c.BiteAt;
        if (t < 1.85f) { HeroAt = _h0; HeroClip = "hit"; }
        else if (t < 3.4f)
        {
            HeroAt = bite + Vector3.Down * .55f; HeroClip = "fall";   // held at the waist in its jaws
            if (!_said) { _said = true; Sfx.Play("blunt_hit", .6f, .7f); _p.Rig?.Shake(.4f); }
            if (shake != 0 && (_dustT -= dt) <= 0) { _dustT = .12f; Fx.Burst(bite, new Color(1f, .95f, .6f), 3, 3f, .3f, .08f, 0f); }
        }
        else if (t < 3.95f)
        {
            float k = Seg(t, 3.4f, 3.95f); var from = bite + Vector3.Down * .55f; var to = World.OnGround(_land.X, _land.Z, 0f);
            if (Dungeon.Active || BlockWorld.Enabled) to = new Vector3(_land.X, _h0.Y, _land.Z);
            HeroAt = from.Lerp(to, k * k) + Vector3.Up * Mathf.Sin(k * Mathf.Pi) * 1.5f; HeroClip = "fall";
        }
        else
        {
            if (!_landed) { _landed = true; _land = HeroAt; Fx.Dust(_land, 2.2f); Sfx.Play("land_thud", .8f, .8f); Sfx.Play("blunt_hit", .7f, .6f); _p.Rig?.Shake(.6f); }
            HeroAt = _land; HeroClip = "fall";
            if (!_ate && t > 4.55f) { _ate = true; HeroHidden = true; }   // gulp: into the dust cloud
            if (t > 4f && t < 6.6f && (_dustT -= dt) <= 0)
            {   // the cartoon fight cloud: dust puffs and stars, no blood
                _dustT = .09f; var cc = _land + Vector3.Up * .6f;
                Fx.Burst(cc + new Vector3((float)GD.RandRange(-.8, .8), (float)GD.RandRange(0, .8), (float)GD.RandRange(-.8, .8)), new Color(.72f, .66f, .58f), 6, 3f, .55f, .3f, 1f, "dirt");
                if (GD.Randf() < .35f) Fx.Burst(cc + Vector3.Up * .8f, new Color(1f, .92f, .4f), 3, 4f, .5f, .1f, -2f);
            }
        }
        HeroYaw = Util.YawTo(_c0.X - HeroAt.X, _c0.Z - HeroAt.Z);

        // ---- the camera
        var head = _c0 + Vector3.Up * CorgiWorld.Height * grow * .85f;
        Vector3 want, look;
        if (t < 1.4f) { want = _h0 + _f * 2.6f + _s * 1.3f + Vector3.Up * .5f; look = head; }                                         // low behind the hero: it towers
        else if (t < 3.4f) { want = _c0 + _f * G * 1.3f + _s * G * 1.1f + Vector3.Up * G * .55f; look = bite + Vector3.Down * .3f; }      // the grab and the shake
        else if (t < 6.4f) { want = _land + _s * (G * .9f + 2f) - _f * G * .2f + Vector3.Up * (G * .45f + 1f); look = (_land + head) * .5f; } // the throw and the feast
        else { want = _c0 + _f * (G * .9f + 1.5f) + _s * .8f + Vector3.Up * (CorgiWorld.Height * grow * .8f + .3f); look = _c0 + Vector3.Up * CorgiWorld.Height * grow * .6f; }   // its face: burp
        if (!_camSet) { _camSet = true; _camPos = want; } else _camPos = _camPos.Lerp(want, 1f - Mathf.Exp(-3.5f * dt));
        var shk = t >= 2f && t < 3.4f ? new Vector3(Mathf.Sin(t * 61f), Mathf.Sin(t * 47f), 0) * .08f : Vector3.Zero;
        if ((look - _camPos).LengthSquared() > .01f) _cam.LookAtFromPosition(_camPos + shk, look, Vector3.Up);

        // ---- words
        if (t > 1.5f && t - dt <= 1.5f) Say("*GRAB*");
        if (t > 2.1f && t - dt <= 2.1f) Say("*shake shake shake*");
        if (t > 3.5f && t - dt <= 3.5f) Say("*yeet*");
        if (t > 6.5f && t - dt <= 6.5f) { string l = CorgiWorld.Line("devour"); Say(l != "" ? l : "*burp*"); _c.Say("*burp*", 2f); Sfx.Play("roar", .25f, 2.4f); }
        if (_t >= Len) End();
    }

    void Chomp()
    {
        var at = _land + Vector3.Up * .5f;
        FloatText.Spawn(_c, at + Vector3.Up * 1.2f, _chomps % 2 == 0 ? "CHOMP!" : "NOM!", new Color(1f, .85f, .3f), 1.6f);
        Sfx.Play("blunt_hit", .7f, 1.1f + GD.Randf() * .3f); _p.Rig?.Shake(.2f);
        Fx.Dust(_land, 1.4f);
    }

    void End()
    {
        if (_prev != null && IsInstanceValid(_prev)) _prev.Current = true;
        if (IsInstanceValid(_cam)) _cam.QueueFree();
        _i = null; QueueFree();
        HeroHidden = false;
        if (IsInstanceValid(_c)) { _c.Cut = false; _c.CutGrow = 1; _c.CutLunge = _c.CutJaw = _c.CutNeck = _c.CutShake = _c.CutSit = 0; }
        if (IsInstanceValid(_p)) CorgiWorld.Devoured(IsInstanceValid(_c) ? _c : null, _p);
        if (IsInstanceValid(_c)) { _c.Affection = 0; _c.Say("*licks lips*", 3f); }
    }
}
