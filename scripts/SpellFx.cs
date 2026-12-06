using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Plays the hand-drawn-style spell and skill animations in assets/vfx/flipbooks (4x4 sprite sheets made by tools/kit_gen/fx_gen.py).
/// data/spellfx.json lists every animation (frames, speed, loop, kind, size) and which ones each skill uses.
///   SpellFx.Play("fire_burst", pos)            one animation at a point (billboard or ground, as the data says)
///   SpellFx.Attach("fire_orb", projectileNode) a looping animation that follows a node and is freed with it
///   SpellFx.Beam("lightning_bolt", a, b)       a strip stretched between two points
///   SpellFx.Skill("fire", "hit", pos)          whatever animation data/spellfx.json gives that skill for that moment (cast, travel, hit, ground, beam, after, finisher)
/// </summary>
public static class SpellFx
{
    record Def(int Frames, float Fps, bool Loop, string Kind, float Size);
    static readonly Dictionary<string, Def> _defs = new();
    static readonly Dictionary<string, Dictionary<string, string>> _skills = new();
    static readonly Dictionary<string, Texture2D?> _tex = new();
    static Shader? _shader;
    static bool _loaded;

    const string ShaderCode = @"
shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, shadows_disabled, blend_mix;
uniform sampler2D sheet : source_color, filter_linear, repeat_enable;
uniform float frame = 0.0;        // which of the 16 frames (4 x 4)
uniform float glow = 1.6;         // brightness, above 1 so the bloom picks it up
uniform float fade = 1.0;
uniform float tile = 1.0;         // strips: how many times the picture repeats along the length
uniform bool billboard = true;
void vertex() {
	if (billboard) {
		vec3 sc = vec3(length(MODEL_MATRIX[0].xyz), length(MODEL_MATRIX[1].xyz), length(MODEL_MATRIX[2].xyz));
		MODELVIEW_MATRIX = VIEW_MATRIX * mat4(INV_VIEW_MATRIX[0] * sc.x, INV_VIEW_MATRIX[1] * sc.y, INV_VIEW_MATRIX[2] * sc.z, MODEL_MATRIX[3]);
		MODELVIEW_NORMAL_MATRIX = mat3(MODELVIEW_MATRIX);
	}
}
void fragment() {
	float f = floor(frame + 0.001);
	vec2 cell = vec2(mod(f, 4.0), floor(f / 4.0));
	vec2 uv = vec2(UV.x, fract(UV.y * tile));
	uv = clamp(uv, 0.004, 0.996);
	vec4 c = texture(sheet, (cell + uv) / 4.0);
	ALBEDO = c.rgb * glow;
	ALPHA = c.a * fade;
}";

    static void Load()
    {
        if (_loaded) return; _loaded = true; Effekseer.Init();   // the Effekseer layer and its "/efk" command
        _shader = new Shader { Code = ShaderCode };
        using var doc = JsonUtil.Load("res://data/spellfx.json");
        if (doc.RootElement.TryGetProperty("fx", out var fx))
            foreach (var p in fx.EnumerateObject())
                _defs[p.Name] = new Def((int)JsonUtil.F(p.Value, "frames", 16), JsonUtil.F(p.Value, "fps", 24), p.Value.TryGetProperty("loop", out var lp) && lp.ValueKind == JsonValueKind.True,
                                        JsonUtil.S(p.Value, "kind", "billboard"), JsonUtil.F(p.Value, "size", 2f));
        // bright chibi look (2026-12-05): the hand-drawn gothic sheets and the Effekseer anime effects are off; every moment plays the toy
        // effect library instead (toyFx: sheet -> "shape:element:size", see ToyPlay). "flipbooks": true / "effekseer": true bring them back.
        var root = doc.RootElement;
        _flip = !root.TryGetProperty("flipbooks", out var fb) || fb.ValueKind != JsonValueKind.False;
        _efk = !root.TryGetProperty("effekseer", out var ef) || ef.ValueKind != JsonValueKind.False;
        if (root.TryGetProperty("toyFx", out var tf) && tf.ValueKind == JsonValueKind.Object)
            foreach (var p in tf.EnumerateObject())
            {
                if (p.Name.StartsWith("_") || p.Value.GetString() is not { } spec) continue;
                var a = spec.Split(':');
                _toy[p.Name] = (a[0], a.Length > 1 ? a[1] : "", a.Length > 2 && float.TryParse(a[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sm) ? sm : 1f);
            }
        if (doc.RootElement.TryGetProperty("banned", out var bn) && bn.ValueKind == JsonValueKind.Array)
            foreach (var x in bn.EnumerateArray()) if (x.GetString() is { Length: > 0 } s) _banned.Add(s);
        if (doc.RootElement.TryGetProperty("skills", out var sk))
            foreach (var p in sk.EnumerateObject())
            {
                var d = new Dictionary<string, string>();
                foreach (var q in p.Value.EnumerateObject()) if (q.Value.ValueKind == JsonValueKind.String) d[q.Name] = q.Value.GetString() ?? "";
                _skills[p.Name] = d;
            }
        Audit();
    }

    // sheets no spell may use (data/spellfx.json "banned": the upright orb blobs that read as a flying bottle, FOCUS F-08)
    static readonly HashSet<string> _banned = new();
    static bool _flip = true, _efk = true;
    static readonly Dictionary<string, (string shape, string el, float size)> _toy = new();
    /// <summary>False: the flipbook sheets are not drawn; each plays its toy effect (data/spellfx.json flipbooks / toyFx).</summary>
    public static bool Flipbooks { get { Load(); return _flip; } }
    /// <summary>False: no Effekseer effects on spells (data/spellfx.json effekseer).</summary>
    public static bool UseEffekseer { get { Load(); return _efk; } }

    /// <summary>
    /// The toy look of one flipbook moment (flipbooks off): data/spellfx.json toyFx gives the sheet's shape, element ("" = the skill's)
    /// and size. Shapes: impact, nova, aoe, linger, buff, heal, rays, cast, puff, none. r = the sheet's drawn radius at this scale.
    /// moment "hit": the library impact already played (SpellFx.Skill), so plain impacts are not doubled.
    /// </summary>
    static void ToyPlay(string name, Vector3 pos, float scale, float life, Node3D? follow, string moment, string type, string kind = "")
    {
        if (!_toy.TryGetValue(name, out var t) || t.shape == "none") return;
        if (moment == "hit" && t.shape == "impact") return;
        // the skill kind's own code already draws this shape (SpellStyles.KindShapes: zones their linger circle, novas their ring...): not twice
        if (kind != "" && SpellStyles.KindShapes.TryGetValue(kind, out var ks) && System.Array.IndexOf(ks, t.shape) >= 0) return;
        string el = t.el != "" ? t.el : type != "" ? type : "arcane";
        float r = Mathf.Max(.6f, SizeOf(name) * scale * .5f * t.size), pw = Mathf.Clamp(scale * t.size, .6f, 2f);
        var at = follow != null && GodotObject.IsInstanceValid(follow) ? follow.GlobalPosition : pos;
        switch (t.shape)
        {
            case "impact": SpellStyles.Impact(pos, el, pw); break;
            case "nova": SpellStyles.Nova(pos, r, el, pw); break;
            case "aoe": SpellStyles.Aoe(pos, r, el, pw, life > 0 ? Mathf.Min(life, 2f) : .3f); break;
            case "linger":
                if (follow != null && GodotObject.IsInstanceValid(follow)) SpellStyles.Linger(Vector3.Zero, r, life > 0 ? life : 2f, el, pw, follow);
                else SpellStyles.Linger(pos, r, life > 0 ? life : 2f, el, pw);
                break;
            case "buff": if (follow != null && GodotObject.IsInstanceValid(follow)) SpellStyles.Buff(follow, el, pw); else SpellStyles.Impact(pos, el, pw); break;
            case "heal": if (follow != null && GodotObject.IsInstanceValid(follow)) SpellStyles.Heal(follow, pw); else SpellStyles.Heal(pos, pw); break;
            case "rays": { var g = SpellStyles.Get(el, "aoe"); SpellStyles.Rays(new Vector3(at.X, SpellStyles.FloorY(at), at.Z), g.Core, g.Glow, Mathf.Max(.5f, r * .45f), 5.5f * t.size, .6f, .25f, 10); SpellStyles.Impact(pos, el, pw); break; }
            case "cast": SpellStyles.Cast(follow != null && GodotObject.IsInstanceValid(follow) ? at + Vector3.Up * 1.1f : pos, el, pw); break;
            case "puff":
            {
                var g = SpellStyles.Get(el, "impact"); var c = el == "physical" ? new Color(.95f, .92f, .86f) : g.Glow.Lerp(Colors.White, .3f);
                Vfx.Sparks(pos, Vfx.Ramp((0, new Color(c, .9f)), (.6f, new Color(c, .6f)), (1, new Color(c, 0))), 10, 2.6f, .55f, .42f * Mathf.Sqrt(pw), .6f, false, 180f, null, .3f, "toy_puff");
                break;
            }
        }
    }
    public static bool Banned(string name) { Load(); return _banned.Contains(name); }

    /// <summary>
    /// Checked once when the effects load: every skill's effects, as they resolve. Logs (as errors) any skill whose data names a banned
    /// (bottle) sheet or a sheet that does not exist, and any skill whose effects resolve to nothing at all (no flipbook moment and no
    /// built-in look). Projectile skills always fly as Projectile.cs draws them (Projectile.TravelFx), never as a flipbook.
    /// </summary>
    static void Audit()
    {
        int bad = 0, n = 0;
        foreach (var (id, d) in _skills)
            foreach (var (moment, name) in d)
            {
                if (_banned.Contains(name)) { bad++; GD.PrintErr($"[SPELLFX] audit: skill {id} {moment} uses the banned sheet {name} (the flying bottle); it is not played"); }
                else if (name != "" && !_defs.ContainsKey(name)) { bad++; GD.PrintErr($"[SPELLFX] audit: skill {id} {moment} names unknown sheet {name}"); }
            }
        foreach (var k in Skills.All)
        {
            n++;
            string fx = Describe(k.Id);
            if (fx == "") { bad++; GD.PrintErr($"[SPELLFX] audit: skill {k.Id} ({k.Kind}, {k.Type}) resolves to no effect at all"); }
        }
        GD.Print($"[SPELLFX] audit: {n} skills checked, {_banned.Count} banned sheets, {bad} problems");
        SpellStyles.Audit();   // F-12: every element x shape has a style, every skill kind has its shapes
    }

    /// <summary>
    /// Every effect a skill plays, as "moment=id" pairs: its flipbooks (banned ones dropped) plus the built-in looks: a projectile's travel
    /// (Projectile.TravelFx) and the element impact (Vfx.ElementImpact). "" means nothing at all.
    /// </summary>
    public static string Describe(string skillId)
    {
        Load(); var parts = new List<string>();
        string fid = Spellcraft.FxOf(skillId);
        if (_skills.TryGetValue(fid, out var d)) foreach (var (m, name) in d) if (!_banned.Contains(name) && _defs.ContainsKey(name)) parts.Add(m + "=" + name);
        if (Skills.Get(fid) is { } k)
        {
            if (k.Kind == "projectile") parts.Add("travel=" + Projectile.TravelFx(k.Arrow || (k.Scale == "weapon" && k.Type == "physical") ? "arrow" : k.Type == "fire" ? "fire" : "bolt", k.Type));
            else if (BuiltInKinds.Contains(k.Kind)) parts.Add("look=kind:" + k.Kind);
            if (d != null && (d.ContainsKey("hit") || d.ContainsKey("ground")) && Vfx.HasElementImpact(k.Type)) parts.Add("impact=vfx:" + k.Type);
            if (SpellStyles.Describe(k.Kind, k.Type) is { Length: > 0 } st) parts.Add(st);
        }
        return string.Join(" ", parts);
    }
    /// <summary>Skill kinds whose code draws their own look (rings, beams, walls, orbiting blades: PlayerSkills*.cs with Vfx/Fx).</summary>
    static readonly HashSet<string> BuiltInKinds = new() { "beam", "blinkto", "boomerang", "buff", "chain", "dash", "enchant", "heal", "hook", "leap", "mark", "melee", "nova", "orbit", "rush", "spin", "strike", "trap", "turret", "vortex", "wall", "ward", "zone", "resurrect" };

    /// <summary>Flipbooks started since the last ClearRecent (DevCapture logs which effects a cast really played).</summary>
    public static readonly List<string> Recent = new();
    public static void ClearRecent() => Recent.Clear();

    static Texture2D? Sheet(string name)
    {
        if (_tex.TryGetValue(name, out var t)) return t;
        string path = $"res://assets/vfx/flipbooks/{name}.png";
        t = ResourceLoader.Exists(path) ? GD.Load<Texture2D>(path) : null;
        if (t == null) GD.PrintErr($"[SPELLFX] missing sheet {path}");
        return _tex[name] = t;
    }

    /// <summary>The animation a skill uses at a given moment, or "" if it has none.</summary>
    public static string For(string skillId, string moment)
    {
        Load(); skillId = Spellcraft.FxOf(skillId);   // crafted spells play the animations of the skill they are built on
        return _skills.TryGetValue(skillId, out var d) && d.TryGetValue(moment, out var n) && !_banned.Contains(n) ? n : "";
    }

    /// <summary>Play the animation data/spellfx.json gives this skill for this moment. Does nothing if there is none.</summary>
    /// <summary>True while playing an effect a friend sent us (so it is not sent on again).</summary>
    public static bool Remote;
    public static SpellFxSprite? Skill(string skillId, string moment, Vector3 pos, float scale = 1f, float life = 0f)
    {
        // F-12: every skill hit gets the library's element impact, scaled by the skill's power (zone ticks, with a life, a little smaller)
        if (moment == "hit" && Skills.Get(Spellcraft.FxOf(skillId)) is { } hk) SpellStyles.Impact(pos, hk.Type, SpellStyles.PowerOf(skillId) * (life > 0 ? .7f : 1f));
        string n = For(skillId, moment); if (n == "") return null;
        if (!Remote) Net.I?.Fx(Spellcraft.FxOf(skillId), moment, pos, scale, life, false);   // (friends do not know our crafted spells, only what they look like)   // multiplayer: friends nearby see our skills (Settings > Game)
        var sd = Skills.Get(Spellcraft.FxOf(skillId));
        if (moment is "hit" or "ground" && sd != null) Vfx.ElementImpact(sd.Type, pos, scale * 1.5f);   // holy / shadow / poison impact extras (no-op for other elements)
        if (_efk && Effekseer.Skill(skillId, moment, pos, scale, life) && Effekseer.Replace) return null;   // Effekseer effect for this moment (data/effekseer.json) instead of the flipbook
        if (!_flip) { ToyPlay(n, pos, scale, life, null, moment, sd?.Type ?? "", sd?.Kind ?? ""); return null; }   // the bright toy look
        return Play(n, pos, scale, life);
    }

    /// <summary>Like Skill, but the animation follows a node (see Attach).</summary>
    public static SpellFxSprite? SkillAttach(string skillId, string moment, Node3D to, Vector3? offset = null, float scale = 1f, float life = 0f)
    {
        string n = For(skillId, moment); if (n == "") return null;
        // effects on our own hero follow our drawn hero on friends' screens (projectile trails are drawn by the shared projectile itself)
        if (!Remote && to is Player) Net.I?.Fx(Spellcraft.FxOf(skillId), moment, offset ?? Vector3.Zero, scale, life, true);
        if (_efk && Effekseer.Skill(skillId, moment, to.GlobalPosition, scale, life, to, offset) && Effekseer.Replace) return null;   // Effekseer effect on the node instead of the flipbook
        if (!_flip) { var ak = Skills.Get(Spellcraft.FxOf(skillId)); ToyPlay(n, to.GlobalTransform * (offset ?? Vector3.Zero), scale, life, to, moment, ak?.Type ?? "", ak?.Kind ?? ""); return null; }
        return Attach(n, to, offset, scale, life);
    }

    /// <summary>The drawn size in metres of an animation (0 if unknown); divide a radius by half of it to get a scale.</summary>
    public static float SizeOf(string name) { Load(); return _defs.TryGetValue(name, out var d) ? d.Size : 0f; }

    /// <summary>
    /// One animation at a world position. Ground kinds lie flat just above the floor; the rest face the camera.
    /// life > 0 fades it out after that many seconds. A looping animation with nothing to free it gets 2 s, so it cannot loop forever.
    /// </summary>
    public static SpellFxSprite? Play(string name, Vector3 pos, float scale = 1f, float life = 0f)
    {
        Load(); if (!_flip) { ToyPlay(name, pos, scale, life, null, "", ""); return null; }   // toy look (melee hit sparks and the like)
        var s = Make(name, scale); if (s == null) return null;
        var root = Game.Root; if (root == null) { s.Free(); return null; }
        s.Life = life > 0 ? life : s.Loop ? 2f : 0f;
        root.AddChild(s); s.GlobalPosition = pos + (s.Ground ? new Vector3(0, .06f, 0) : Vector3.Zero);
        return s;
    }

    /// <summary>An animation that follows a node (a projectile, the hero) and is freed with it. offset is in the node's own space. life > 0 fades it out sooner.</summary>
    public static SpellFxSprite? Attach(string name, Node3D to, Vector3? offset = null, float scale = 1f, float life = 0f)
    {
        Load(); if (!_flip) { ToyPlay(name, to.GlobalTransform * (offset ?? Vector3.Zero), scale, life, to, "", ""); return null; }
        var s = Make(name, scale); if (s == null) return null;
        s.Life = life; to.AddChild(s); s.Position = offset ?? Vector3.Zero;
        return s;
    }

    /// <summary>A strip animation stretched from a to b (lightning, drain beam). Non-looping strips free themselves; looping ones need Free().</summary>
    public static SpellFxSprite? Beam(string name, Vector3 a, Vector3 b)
    {
        Load(); if (!_defs.TryGetValue(name, out var d)) return null;
        if (!_flip) return null;   // toy look: the callers draw the element ribbon (SpellStyles.Beam) themselves
        var s = Make(name, 1f); if (s == null) return null;
        var root = Game.Root; if (root == null) { s.Free(); return null; }
        root.AddChild(s); s.Stretch(a, b, d.Size);
        return s;
    }

    static SpellFxSprite? Make(string name, float scale)
    {
        Load();
        if (_banned.Contains(name)) { GD.PrintErr($"[SPELLFX] {name} is banned (reads as a flying bottle): not played"); return null; }
        if (!_defs.TryGetValue(name, out var d)) { GD.PrintErr($"[SPELLFX] unknown animation {name}"); return null; }
        if (Recent.Count < 64) Recent.Add(name);
        var tex = Sheet(name); if (tex == null) return null;
        bool ground = d.Kind == "ground", strip = d.Kind == "strip";
        var mat = new ShaderMaterial { Shader = _shader };
        mat.SetShaderParameter("sheet", tex); mat.SetShaderParameter("billboard", !ground && !strip);
        var quad = new QuadMesh { Size = Vector2.One * d.Size * scale };
        if (ground) quad.Orientation = PlaneMesh.OrientationEnum.Y;
        return new SpellFxSprite { Mesh = quad, MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Frames = d.Frames, Fps = d.Fps, Loop = d.Loop, Ground = ground, Mat = mat };
    }
}

/// <summary>One playing flipbook. Steps through the frames, then frees itself (unless it loops).</summary>
public partial class SpellFxSprite : MeshInstance3D
{
    public int Frames = 16; public float Fps = 24; public bool Loop, Ground; public ShaderMaterial? Mat;
    public static bool NoHug; public float Life;   // > 0: fade out and free after this many seconds (ends looping animations)
    double _t; bool _fading;

    /// <summary>Lay the quad between two points, as wide as `width`, turned to face the camera as well as it can.</summary>
    public void Stretch(Vector3 a, Vector3 b, float width)
    {
        Vector3 d = b - a; float len = d.Length(); if (len < .01f) { QueueFree(); return; }
        Vector3 y = d / len, toCam = (GetViewport().GetCamera3D()?.GlobalPosition ?? a + Vector3.Back) - (a + b) / 2;
        Vector3 x = y.Cross(toCam).Normalized(); if (x.LengthSquared() < .5f) x = y.Cross(Vector3.Right).Normalized();
        Vector3 z = x.Cross(y);
        if (Mesh is QuadMesh q) q.Size = new Vector2(width, len);
        GlobalTransform = new Transform3D(new Basis(x, y, z), (a + b) / 2);
        Mat?.SetShaderParameter("tile", Mathf.Max(1f, Mathf.Round(len / (width * 2.5f))));
    }

    /// <summary>Fade out over `time` seconds and free (use to end a looping animation gently).</summary>
    public void FadeOut(float time = .2f)
    {
        if (_fading) return; _fading = true;
        if (Mat == null) { QueueFree(); return; }
        var tw = CreateTween(); tw.TweenMethod(Callable.From<float>(v => Mat.SetShaderParameter("fade", v)), 1f, 0f, time); tw.TweenCallback(Callable.From(QueueFree));
    }

    /// <summary>
    /// Ground animations are flat quads: on a slope half of one would sink into the hill. Tilt it to the ground under it
    /// (world layer 1, like projectiles) and set its height above the ground. It stays at its own spot on its parent:
    /// only height and tilt change, so it moves exactly as much as the zone (or hero) it belongs to.
    /// (The first version set the world position from the hit every frame and crept sideways by metres.)
    /// </summary>
    void HugGround()
    {
        var par = GetParent<Node3D>(); if (par == null) return;
        if (!_anchored) { _anchor = Position; _anchored = true; }   // the spot it was placed at, in the parent's space
        var pg = par.GlobalTransform; var at = pg * _anchor;
        var space = GetWorld3D()?.DirectSpaceState; if (space == null) return;
        var q = PhysicsRayQueryParameters3D.Create(at + Vector3.Up * 1.5f, at + Vector3.Down * 2.5f, 1);
        if (Player.Instance is { } pl && IsInstanceValid(pl)) q.Exclude = new Godot.Collections.Array<Rid> { pl.GetRid() };   // the hero is on layer 1 too
        var hit = space.IntersectRay(q);
        if (hit.Count == 0) { Position = _anchor; return; }
        var n = ((Vector3)hit["normal"]).Normalized(); if (n.Y < .5f) { Position = _anchor; return; }   // a wall, not a floor
        var fwd = Vector3.Back - n * n.Z; fwd = fwd.LengthSquared() < 1e-4f ? Vector3.Right : fwd.Normalized();
        var tilt = new Basis(n.Cross(fwd), n, fwd);
        float y = ((Vector3)hit["position"]).Y + .06f;
        var local = pg.AffineInverse() * new Vector3(at.X, y, at.Z);   // same x/z as the anchor, new height
        Transform = new Transform3D(pg.Basis.Orthonormalized().Inverse() * tilt, local);
    }
    Vector3 _anchor; bool _anchored;

    public override void _Process(double delta)
    {
        using var _prof = Prof.Scope(Prof.SpellFx);   // frame profiler (Prof.cs): all spell effects summed
        if (Ground && !NoHug) HugGround();
        _t += delta; if (Life > 0 && _t >= Life) FadeOut();
        int f = (int)(_t * Fps);
        if (f >= Frames) { if (!Loop) { QueueFree(); return; } f %= Frames; }
        Mat?.SetShaderParameter("frame", (float)f);
    }
}
