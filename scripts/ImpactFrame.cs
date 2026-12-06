using Godot;

namespace TwinRealms;

/// <summary>
/// Anime-style impact frames over the 3D view (under the HUD): for one to three 24 fps frames the picture turns into a two-tone ink frame
/// (a near-white flash with the bright parts inked dark, then flipped) with radial speed lines aimed at the event's screen position,
/// then a short chromatic split and zoom kick that fades out. Also the soft vignette tint of our own channel (ChannelFx).
/// Respects Settings > camera shake (Game.Set.Shake): it scales the strength, and 0 (no screen motion) turns the flashes and kicks off;
/// the gentle tint stays. A minimum gap between frames stops strobing when several players release at once. Numbers: data/channel_fx.json "impactFrame".
/// </summary>
public static partial class ImpactFrame
{
    static bool _loaded, _on = true;
    static int _small = 1, _big = 3;
    static float _frameT = .042f, _kickT = .28f, _chroma = 1f, _zoom = 1f, _gap = .3f, _minStr = .25f, _bigAt = .7f;
    static Color _flash = new(1f, .98f, .94f);
    static Overlay? _l;

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        try
        {
            using var doc = JsonUtil.Load("res://data/channel_fx.json");
            if (!doc.RootElement.TryGetProperty("impactFrame", out var e)) return;
            _on = !e.TryGetProperty("on", out var on) || on.ValueKind != System.Text.Json.JsonValueKind.False;
            _small = (int)JsonUtil.F(e, "framesSmall", _small); _big = (int)JsonUtil.F(e, "framesBig", _big); _frameT = JsonUtil.F(e, "frameTime", _frameT);
            _kickT = JsonUtil.F(e, "kickTime", _kickT); _chroma = JsonUtil.F(e, "chroma", _chroma); _zoom = JsonUtil.F(e, "zoom", _zoom); _gap = JsonUtil.F(e, "minGap", _gap);
            _minStr = JsonUtil.F(e, "minStrength", _minStr); _bigAt = JsonUtil.F(e, "bigAt", _bigAt);
            var fc = JsonUtil.S(e, "flash", ""); if (fc != "") _flash = Color.FromHtml(fc);
        }
        catch (System.Exception ex) { GD.PushError("data/channel_fx.json impactFrame: " + ex.Message); }
    }

    static Overlay? Get()
    {
        if (_l != null && GodotObject.IsInstanceValid(_l) && _l.IsInsideTree()) return _l;
        var root = Game.Root; if (root == null || !GodotObject.IsInstanceValid(root) || !root.IsInsideTree()) return null;
        _l = new Overlay(); root.AddChild(_l); return _l;   // under the scene root, so "Quit to title" frees it with the scene
    }

    /// <summary>
    /// An impact frame aimed at a world position. strength 0..1 (already scaled by distance): below "minStrength" only the kick plays;
    /// at "bigAt" and above it holds "framesBig" frames, else "framesSmall".
    /// </summary>
    public static void Play(Vector3 world, float strength)
    {
        Load(); float set = Mathf.Min(1f, Game.Set.Shake); strength *= set;
        if (!_on || set <= 0f || strength <= .02f) return;
        var l = Get(); if (l == null) return;
        var cam = l.GetViewport()?.GetCamera3D(); var size = l.GetViewport()?.GetVisibleRect().Size ?? Vector2.One;
        var c = new Vector2(.5f, .5f);
        if (cam != null && !cam.IsPositionBehind(world)) { var sp = cam.UnprojectPosition(world); c = new Vector2(Mathf.Clamp(sp.X / Mathf.Max(1f, size.X), -.2f, 1.2f), Mathf.Clamp(sp.Y / Mathf.Max(1f, size.Y), -.2f, 1.2f)); }
        else strength *= .5f;   // behind us: a weaker frame from the middle of the screen
        l.Fire(c, Mathf.Clamp(strength, 0f, 1f));
    }

    /// <summary>Our own channel's vignette tint toward the spell colour; amount 0 = none. Called every frame while channelling.</summary>
    public static void Tint(Color c, float amount)
    {
        Load(); if (amount <= .001f && (_l == null || !GodotObject.IsInstanceValid(_l))) return;
        Get()?.SetTint(c, Mathf.Clamp(amount, 0f, 1f));
    }

    const string Code = @"
shader_type canvas_item;
uniform sampler2D screen_tex : hint_screen_texture, filter_linear;
uniform float inv = 0.0;      // the ink frame 0..1
uniform float pol = 0.0;      // 0: light frame with dark ink, 1: dark frame with light ink
uniform float lines = 0.0;    // radial speed lines 0..1
uniform vec2 center = vec2(0.5);
uniform float chroma = 0.0;
uniform float zoom = 0.0;
uniform vec4 flash : source_color = vec4(1.0, 0.98, 0.94, 1.0);
uniform vec4 tint : source_color = vec4(1.0);
uniform float vign = 0.0;
uniform float seed = 0.0;
uniform float aspect = 1.7778;
float h1(float n) { return fract(sin(n * 127.1 + seed * 311.7) * 43758.5453); }
void fragment() {
	vec2 d = SCREEN_UV - center;
	vec2 suv = center + d * (1.0 - zoom * 0.08);
	vec2 off = d * chroma * 0.025;
	vec3 c = vec3(texture(screen_tex, suv + off).r, texture(screen_tex, suv).g, texture(screen_tex, suv - off).b);
	vec2 dd = d * vec2(aspect, 1.0);
	float r = length(dd);
	float k = (atan(dd.y, dd.x) / 6.2831853 + 0.5) * 110.0;
	float id = floor(k);
	float f = abs(fract(k) - 0.5) * 2.0;
	float th = mix(0.12, 0.55, h1(id + 3.0));
	float r0 = 0.14 + 0.32 * h1(id + 7.0);
	float ln = step(0.5, h1(id)) * (1.0 - smoothstep(th * 0.7, th, f)) * smoothstep(r0, r0 + 0.12, r);
	float l = dot(c, vec3(0.299, 0.587, 0.114));
	float ink = smoothstep(0.38, 0.55, l);
	float tone = mix(ink, 1.0 - ink, pol);
	tone = mix(tone, 1.0 - tone, ln * lines);
	vec3 fr = mix(flash.rgb, vec3(0.05, 0.03, 0.08), tone);
	vec3 o = mix(c, fr, inv);
	o = mix(o, flash.rgb, ln * lines * (1.0 - inv) * 0.35 * smoothstep(0.25, 0.7, r));
	float v = smoothstep(0.35, 1.0, length(d * vec2(1.3, 1.0)) * 1.3);
	o = mix(o, o * 0.6 + tint.rgb * 0.5, v * vign);
	COLOR = vec4(o, 1.0);
}";

    /// <summary>The overlay: one full-screen rect with the shader, hidden whenever nothing shows (the screen copy is not free).</summary>
    sealed partial class Overlay : CanvasLayer
    {
        ColorRect _r = null!; ShaderMaterial _m = null!;
        float _str, _kick, _kickMax, _tintA, _frameLeft; int _frames, _shown; ulong _last, _lastFire; Color _tint;
        public override void _Ready()
        {
            Layer = -1; ProcessMode = ProcessModeEnum.Always;   // over the 3D view, under the HUD and menus; real time, so a hit-stop does not stretch it
            _m = new ShaderMaterial { Shader = new Shader { Code = Code } };
            _r = new ColorRect { Material = _m, MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
            _r.SetAnchorsPreset(Control.LayoutPreset.FullRect); AddChild(_r);
            _m.SetShaderParameter("flash", _flash); _last = Time.GetTicksMsec();
        }
        public void Fire(Vector2 c, float s)
        {
            ulong now = Time.GetTicksMsec();
            bool frame = s >= _minStr && now - _lastFire >= (ulong)(_gap * 1000f);
            if (frame) { _lastFire = now; _frames = s >= _bigAt ? _big : _small; _shown = 0; _frameLeft = _frameT; _str = s; _m.SetShaderParameter("seed", GD.Randf() * 100f); }
            _m.SetShaderParameter("center", c);
            _kickMax = Mathf.Max(_kick, s); _kick = _kickMax;
        }
        public void SetTint(Color c, float a) { _tint = c; _tintA = a; }
        public override void _Process(double delta)
        {
            ulong now = Time.GetTicksMsec(); float dt = Mathf.Min(.1f, (now - _last) / 1000f); _last = now;
            float inv = 0f, lines = 0f, pol = 0f;
            if (_frames > 0)
            {
                inv = Mathf.Clamp(_str * 1.2f, 0f, 1f); lines = 1f; pol = _shown % 2 == 1 ? 1f : 0f;   // alternate the two tones frame by frame
                _frameLeft -= dt; if (_frameLeft <= 0) { _frames--; _shown++; _frameLeft = _frameT; }
            }
            else if (_kick > 0) { _kick = Mathf.Max(0f, _kick - dt / Mathf.Max(.01f, _kickT) * Mathf.Max(.01f, _kickMax)); lines = _kick * .8f; }
            float k = _frames > 0 ? _kickMax : _kick;
            bool show = inv > 0 || k > .005f || _tintA > .005f;
            if (_r.Visible != show) _r.Visible = show;
            if (!show) return;
            var size = GetViewport().GetVisibleRect().Size;
            _m.SetShaderParameter("inv", inv); _m.SetShaderParameter("pol", pol); _m.SetShaderParameter("lines", lines);
            _m.SetShaderParameter("chroma", k * _chroma); _m.SetShaderParameter("zoom", k * _zoom);
            _m.SetShaderParameter("tint", _tint); _m.SetShaderParameter("vign", _tintA); _m.SetShaderParameter("aspect", size.X / Mathf.Max(1f, size.Y));
        }
    }
}
