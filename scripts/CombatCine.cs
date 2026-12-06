using Godot;

namespace TwinRealms;

/// <summary>
/// The cinematic layer of melee (2026-12-06, the owner: "immersive and cinematic, like the anime fighting games"): one full-screen
/// overlay (a canvas layer with one shader rect) that draws an impact frame (a short white flash) and radial speed lines, plus a camera
/// tilt and a quick FOV dolly on finishers. One node, built once, its uniforms written only while something plays; hidden otherwise.
/// Tuning: data/tuning.json game.cine.* (flash 0 / lines 0 / tilt 0 / dolly 0 turn each part off). The camera parts follow the
/// screen-shake setting (0 = none).
/// </summary>
public partial class CombatCine : CanvasLayer
{
    static CombatCine? _i;
    ColorRect _rect = null!; ShaderMaterial _mat = null!;
    float _flash, _flashT, _flashDur = .08f, _lines, _linesT, _linesDur = .3f, _tiltT, _tiltDur, _tiltAmt, _dolly, _roll;
    CameraRig? _rig; bool _rolled;
    static readonly StringName UFlash = "flash", ULines = "lines";

    static CombatCine? I()
    {
        if (_i != null && IsInstanceValid(_i)) return _i;
        if (Game.Root == null) return null;
        _i = new CombatCine { Name = "CombatCine", Layer = 60, ProcessMode = ProcessModeEnum.Always, ProcessPriority = 100 };
        Game.Root.AddChild(_i); return _i;
    }

    public override void _Ready()
    {
        _mat = new ShaderMaterial { Shader = new Shader { Code = @"shader_type canvas_item;
uniform float flash = 0.0;
uniform float lines = 0.0;
float h1(float n) { return fract(sin(n * 12.9898) * 43758.5453); }
void fragment() {
    vec2 px = SCREEN_PIXEL_SIZE;
    vec2 p = SCREEN_UV - vec2(0.5); p.x *= px.y > 0.0 ? px.y / px.x : 1.0;
    float r = length(p), a = atan(p.y, p.x) / 6.28318 + 0.5;
    float k = a * 140.0, id = floor(k), f = fract(k);
    float frame = floor(TIME * 20.0);
    float rnd = h1(id + frame * 37.0);
    float w = 0.08 + 0.22 * h1(id * 3.1 + frame);
    float line = step(0.62, rnd) * (1.0 - smoothstep(w * 0.5, w, abs(f - 0.5)));
    float mask = smoothstep(0.22 + 0.18 * h1(id + 7.0), 0.75, r);
    float L = lines * line * mask;
    COLOR = vec4(vec3(1.0), clamp(max(flash, L * 0.6), 0.0, 1.0));
}" } };
        _rect = new ColorRect { Material = _mat, MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        _rect.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_rect);
    }

    /// <summary>An impact frame: the screen flashes white at this strength (0..1) for game.cine.flashTime seconds.</summary>
    public static void Flash(float a)
    {
        a *= Tune.F("cine.flash", 1f); if (a <= .001f || I() is not { } c) return;
        c._flash = Mathf.Max(c._flash, Mathf.Clamp(a, 0, 1)); c._flashDur = Mathf.Max(.02f, Tune.F("cine.flashTime", .08f)); c._flashT = c._flashDur;
    }
    /// <summary>Radial speed lines at this strength for t seconds (fading over the last third).</summary>
    public static void Lines(float k, float t)
    {
        k *= Tune.F("cine.lines", 1f); if (k <= .001f || t <= 0 || I() is not { } c) return;
        c._lines = Mathf.Max(c._lines, k); c._linesDur = Mathf.Max(c._linesT, t); c._linesT = c._linesDur;
    }
    /// <summary>A finisher landed: impact frame, speed lines, the camera tilts into the blow (side: +1 forehand, -1 backhand) and dollies in.</summary>
    public static void Finisher(CameraRig? rig, Vector3 dir, float side)
    {
        Flash(Tune.F("cine.finisherFlash", .32f)); Lines(Tune.F("cine.finisherLines", 1f), Tune.F("cine.finisherLinesTime", .35f));
        if (I() is not { } c || rig == null || Game.Set.Shake <= 0) return;
        c._rig = rig; c._tiltDur = Mathf.Max(.05f, Tune.F("cine.tiltTime", .45f)); c._tiltT = c._tiltDur;
        float s = side;
        if (dir.LengthSquared() > .0001f) { var right = rig.GlobalTransform.Basis.X; float rd = right.Dot(dir.Normalized()); if (Mathf.Abs(rd) > .2f) s = Mathf.Sign(rd); }
        c._tiltAmt = Mathf.DegToRad(Tune.F("cine.tilt", 4f)) * s * Game.Set.Shake; c._dolly = Tune.F("cine.dolly", 7f) * Game.Set.Shake;
    }

    public override void _Process(double delta)
    {
        float dt = (float)Mathf.Min(delta / Mathf.Max(.05, Engine.TimeScale), .1);   // real time: a slow-motion does not stretch the effects
        bool any = false;
        if (_flashT > 0) { _flashT = Mathf.Max(0, _flashT - dt); any = true; }
        if (_linesT > 0) { _linesT = Mathf.Max(0, _linesT - dt); any = true; }
        float fl = _flashT > 0 ? _flash * (_flashT / _flashDur) : 0f;
        float ln = _linesT > 0 ? _lines * Mathf.Clamp(_linesT / (_linesDur * .35f), 0, 1) : 0f;
        if (_flashT <= 0) _flash = 0; if (_linesT <= 0) _lines = 0;
        if (any) { _mat.SetShaderParameter(UFlash, fl); _mat.SetShaderParameter(ULines, ln); }
        if (_rect.Visible != any) _rect.Visible = any;
        // the camera: tilt in fast, ease back; the FOV narrows with it (the rig writes the FOV every frame before us)
        var cam = _rig != null && IsInstanceValid(_rig) ? _rig.Camera : null;
        if (cam == null || !IsInstanceValid(cam)) return;
        if (_tiltT > 0)
        {
            _tiltT = Mathf.Max(0, _tiltT - dt); float u = 1f - _tiltT / _tiltDur;
            float env = u < .15f ? u / .15f : 1f - (u - .15f) / .85f; env = env * env * (3 - 2 * env);
            _roll = _tiltAmt * env; var r = cam.Rotation; cam.Rotation = new Vector3(r.X, r.Y, _roll); _rolled = true;
            cam.Fov = Mathf.Max(20f, cam.Fov - _dolly * env);
        }
        else if (_rolled) { _rolled = false; _roll = 0; var r = cam.Rotation; cam.Rotation = new Vector3(r.X, r.Y, 0); }
    }
}
