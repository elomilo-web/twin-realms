using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// Spell and combat visuals made in code: soft glowing particles, sword trails, fire explosions, frost novas with ice shards,
/// healing pillars and jagged lightning. All effects free themselves.
/// </summary>
public static class Vfx
{
    static GradientTexture2D? _soft;
    /// <summary>Round soft-edged sprite texture (white centre fading to clear), generated once.</summary>
    public static GradientTexture2D Soft
    {
        get
        {
            if (_soft != null) return _soft;
            var g = new Gradient(); g.SetColor(0, new Color(1, 1, 1, 1)); g.SetColor(1, new Color(1, 1, 1, 0)); g.AddPoint(0.35f, new Color(1, 1, 1, .55f));
            return _soft = new GradientTexture2D { Gradient = g, Fill = GradientTexture2D.FillEnum.Radial, FillFrom = new Vector2(.5f, .5f), FillTo = new Vector2(1f, .5f), Width = 64, Height = 64 };
        }
    }
    /// <summary>
    /// Particle looks: sets of white-on-clear textures from Kenney's Particle Pack (CC0, assets/vfx/particles/), tinted by each effect's colours.
    /// "" = the plain soft dot made in code. A set picks one of its textures at random per effect, so repeated bursts do not look stamped.
    /// </summary>
    public static readonly Dictionary<string, string[]> Sets = new()
    {
        ["fire"] = new[] { "flame_01", "flame_02", "flame_03", "flame_04", "fire_01", "fire_02" },
        ["smoke"] = new[] { "smoke_01", "smoke_02", "smoke_03", "smoke_04", "smoke_05" },
        ["spark"] = new[] { "spark_01", "spark_02", "spark_03", "spark_04" },
        ["star"] = new[] { "star_01", "star_02", "star_04", "star_06" },
        ["magic"] = new[] { "magic_01", "magic_02", "magic_03", "magic_04", "magic_05" },
        ["twirl"] = new[] { "twirl_01", "twirl_02", "twirl_03" },
        ["light"] = new[] { "light_01", "light_02", "light_03" },
        ["scorch"] = new[] { "scorch_01", "scorch_02", "scorch_03" },
        ["dirt"] = new[] { "dirt_01", "dirt_02", "dirt_03" },
        ["circle"] = new[] { "circle_02", "circle_03", "circle_05" },
        ["slash"] = new[] { "slash_01", "slash_02", "slash_03" },
    };
    static readonly Dictionary<string, Texture2D?> _texCache = new();
    /// <summary>A random texture of a set (or Soft when the set is "" or its files are missing). With the toy look on
    /// (data/spellfx.json "toy"), the old soft sets are swapped for the chunky toy shapes first (toy.sets).</summary>
    public static Texture2D Tex(string set)
    {
        set = ToySet(set);
        if (set == "" || !Sets.TryGetValue(set, out var names)) return Soft;
        string n = names[(int)(GD.Randi() % (uint)names.Length)];
        if (!_texCache.TryGetValue(n, out var t))
        {
            if (n.StartsWith("g_")) _texCache[n] = t = ToyTex(n);
            else { string p = $"res://assets/vfx/particles/{n}.png"; _texCache[n] = t = ResourceLoader.Exists(p) ? GD.Load<Texture2D>(p) : null; }
        }
        return t ?? Soft;
    }

    // ---- bright chibi toy look (2026-12-05): chunky particle shapes made in code, white so each effect tints them by element ----
    /// <summary>The toy sets: flame blobs, ice shards, leaf swirls, lightning zigzags, shadow wisps, holy twinkles, bubbles, cubes, puffs.</summary>
    static readonly Dictionary<string, string[]> ToySets = new()
    {
        ["toy_spark"] = new[] { "g_cube", "g_dot", "g_twinkle" }, ["toy_cube"] = new[] { "g_cube" }, ["toy_star"] = new[] { "g_star", "g_twinkle" },
        ["toy_magic"] = new[] { "g_star", "g_dot", "g_twinkle" }, ["toy_fire"] = new[] { "g_flame" }, ["toy_frost"] = new[] { "g_shard", "g_twinkle" },
        ["toy_bolt"] = new[] { "g_bolt", "g_twinkle" }, ["toy_poison"] = new[] { "g_bubble", "g_dot" }, ["toy_shadow"] = new[] { "g_wisp", "g_dot" },
        ["toy_holy"] = new[] { "g_twinkle", "g_star" }, ["toy_heal"] = new[] { "g_plus", "g_leaf" }, ["toy_leaf"] = new[] { "g_leaf" }, ["toy_puff"] = new[] { "g_puff" },
    };
    static Dictionary<string, string>? _toyMap;
    /// <summary>data/spellfx.json "toy": on, sets { old set -> toy set }. Read once.</summary>
    static string ToySet(string set)
    {
        if (_toyMap == null)
        {
            _toyMap = new();
            foreach (var (k, v) in ToySets) Sets[k] = v;
            try
            {
                using var doc = JsonUtil.Load("res://data/spellfx.json");
                if (doc.RootElement.TryGetProperty("toy", out var toy) && !(toy.TryGetProperty("on", out var on) && on.ValueKind == System.Text.Json.JsonValueKind.False)
                    && toy.TryGetProperty("sets", out var ss) && ss.ValueKind == System.Text.Json.JsonValueKind.Object)
                    foreach (var p in ss.EnumerateObject()) if (p.Value.GetString() is { Length: > 0 } to) _toyMap[p.Name] = to;
            }
            catch (System.Exception e) { GD.PrintErr("[VFX] spellfx.json toy: " + e.Message); }
        }
        return set != "" && _toyMap.TryGetValue(set, out var m) ? m : set;
    }

    /// <summary>One chunky toy sprite (64 px, white with a darker rim and a soft top-left light), drawn from a signed distance shape.</summary>
    static Texture2D ToyTex(string name)
    {
        const int N = 64; float px = 2f / N;
        var img = Image.CreateEmpty(N, N, false, Image.Format.Rgba8);
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                var p = new Vector2((x + .5f) / N * 2f - 1f, 1f - (y + .5f) / N * 2f);
                float d = ToySd(name, p, out float shade);
                float a = Mathf.Clamp(.5f - d / px, 0f, 1f);
                if (a <= 0f) { img.SetPixel(x, y, new Color(1, 1, 1, 0)); continue; }
                float light = Mathf.Lerp(.84f, 1f, Mathf.Clamp(.5f + .55f * (-p.X * .6f + p.Y * .8f), 0f, 1f));   // lit from the top left
                float rim = d > -2.4f * px ? .7f : 1f;                                                            // a darker toy outline
                float v = Mathf.Clamp(shade * light * rim, 0f, 1f);
                img.SetPixel(x, y, new Color(v, v, v, a));
            }
        img.GenerateMipmaps();
        return ImageTexture.CreateFromImage(img);
    }
    static float Circ(Vector2 p, Vector2 c, float r) => (p - c).Length() - r;
    static float BoxSd(Vector2 p, Vector2 b) { var q = new Vector2(Mathf.Abs(p.X) - b.X, Mathf.Abs(p.Y) - b.Y); return new Vector2(Mathf.Max(q.X, 0), Mathf.Max(q.Y, 0)).Length() + Mathf.Min(Mathf.Max(q.X, q.Y), 0f); }
    /// <summary>Signed distance to a closed polygon (negative inside).</summary>
    static float PolySd(Vector2 p, Vector2[] v)
    {
        float d = (p - v[0]).LengthSquared(), s = 1f;
        for (int i = 0, j = v.Length - 1; i < v.Length; j = i, i++)
        {
            var e = v[j] - v[i]; var w = p - v[i];
            var b = w - e * Mathf.Clamp(w.Dot(e) / e.Dot(e), 0f, 1f); d = Mathf.Min(d, b.LengthSquared());
            bool c1 = p.Y >= v[i].Y, c2 = p.Y < v[j].Y, c3 = e.X * w.Y > e.Y * w.X;
            if ((c1 && c2 && c3) || (!c1 && !c2 && !c3)) s = -s;
        }
        return s * Mathf.Sqrt(d);
    }
    static Vector2[] StarPts(int n, float ro, float ri, float rot = 0f)
    {
        var v = new Vector2[n * 2];
        for (int i = 0; i < n * 2; i++) { float a = rot + Mathf.Pi / 2 + i * Mathf.Pi / n, r = i % 2 == 0 ? ro : ri; v[i] = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r; }
        return v;
    }
    static Vector2[]? _star5, _twinkle, _bolt, _shard, _flame;
    static float ToySd(string name, Vector2 p, out float shade)
    {
        shade = 1f;
        switch (name)
        {
            case "g_dot": return Circ(p, Vector2.Zero, .78f);
            case "g_puff": return Mathf.Min(Mathf.Min(Circ(p, new Vector2(0, -.18f), .55f), Circ(p, new Vector2(-.4f, .08f), .42f)), Mathf.Min(Circ(p, new Vector2(.4f, .06f), .44f), Circ(p, new Vector2(.02f, .34f), .42f)));
            case "g_cube":
            {   // a little iso cube: lit top, mid left, dark right face (a Minecraft block bit)
                var hex = new Vector2[6]; for (int i = 0; i < 6; i++) { float a = Mathf.Pi / 2 + i * Mathf.Pi / 3; hex[i] = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * .86f; }
                shade = p.Y - .577f * Mathf.Abs(p.X) > 0f ? 1f : p.X < 0 ? .8f : .63f;
                return PolySd(p, hex) + .03f;
            }
            case "g_star": return PolySd(p, _star5 ??= StarPts(5, .92f, .44f)) - .05f;
            case "g_twinkle": return PolySd(p, _twinkle ??= StarPts(4, .95f, .2f)) - .02f;
            case "g_flame":
            {   // a teardrop flame with a brighter inner tongue (two-tone toy fire)
                _flame ??= new[] { new Vector2(0, .95f), new Vector2(-.47f, -.12f), new Vector2(.47f, -.12f) };
                float outer = Mathf.Min(Circ(p, new Vector2(0, -.32f), .55f), PolySd(p, _flame));
                float inner = Mathf.Min(Circ(p, new Vector2(0, -.42f), .3f), PolySd(p, new[] { new Vector2(0, .35f), new Vector2(-.26f, -.38f), new Vector2(.26f, -.38f) }));
                shade = inner < 0 ? 1f : .78f; return outer;
            }
            case "g_shard":
                _shard ??= new[] { new Vector2(0, .96f), new Vector2(.34f, .12f), new Vector2(0, -.96f), new Vector2(-.34f, .12f) };
                shade = p.X > 0 ? .76f : 1f; return PolySd(p, _shard);
            case "g_bolt":
                _bolt ??= new[] { new Vector2(.28f, .96f), new Vector2(-.46f, -.06f), new Vector2(-.04f, -.06f), new Vector2(-.26f, -.96f), new Vector2(.48f, .12f), new Vector2(.06f, .12f) };
                return PolySd(p, _bolt) - .02f;
            case "g_leaf":
            {   // a lens-shaped leaf, turned, with a darker midrib
                float c = Mathf.Cos(.6f), s = Mathf.Sin(.6f); var q = new Vector2(c * p.X - s * p.Y, s * p.X + c * p.Y);
                float d = Mathf.Max(Circ(q, new Vector2(.5f, 0), .92f), Circ(q, new Vector2(-.5f, 0), .92f));
                if (Mathf.Abs(q.X) < .05f && Mathf.Abs(q.Y) < .62f) shade = .72f;
                return d;
            }
            case "g_wisp": return Mathf.Max(Circ(p, new Vector2(-.05f, -.05f), .78f), -Circ(p, new Vector2(.3f, .28f), .62f));   // a crescent curl
            case "g_plus": return Mathf.Min(BoxSd(p, new Vector2(.27f, .78f)), BoxSd(p, new Vector2(.78f, .27f))) - .08f;
            case "g_bubble":
            {
                float ring = Mathf.Abs((p).Length() - .7f) - .13f, hl = Circ(p, new Vector2(-.3f, .3f), .14f);
                if (hl < 0) shade = 1f; else if (ring < 0) shade = .85f;
                return Mathf.Min(ring, hl);
            }
        }
        return Circ(p, Vector2.Zero, .7f);
    }

    static ImageTexture? _comet;
    /// <summary>A comet tail (wide at the head, UV.x = 1, tapering to a point at the tail): spell bolt streaks. The old streak used the
    /// round soft dot stretched 4:1, which with the orb at its end read as a flying bottle.</summary>
    public static ImageTexture Comet
    {
        get
        {
            if (_comet != null) return _comet;
            const int W = 128, H = 32; var img = Image.CreateEmpty(W, H, false, Image.Format.Rgba8);
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float u = (x + .5f) / W, dv = Mathf.Abs((y + .5f) / H * 2f - 1f);
                    float hw = .06f + .7f * Mathf.Pow(u, 1.6f);
                    float a = Mathf.Clamp((hw - dv) / Mathf.Max(.02f, hw * .45f), 0f, 1f) * Mathf.Pow(u, 1.2f) * (1f - Mathf.SmoothStep(.9f, 1f, u));
                    img.SetPixel(x, y, new Color(1, 1, 1, a));
                }
            img.GenerateMipmaps();
            return _comet = ImageTexture.CreateFromImage(img);
        }
    }
    static readonly Dictionary<(Texture2D, bool), StandardMaterial3D> _mats = new();
    /// <summary>Billboard particle material: additive glow, or normal alpha for smoke. set = a texture set (see Sets). Shared per texture.</summary>
    public static StandardMaterial3D SpriteMat(bool additive = true, string set = "")
    {
        var tex = Tex(set);
        if (_mats.TryGetValue((tex, additive), out var m)) return m;
        return _mats[(tex, additive)] = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = additive ? BaseMaterial3D.BlendModeEnum.Add : BaseMaterial3D.BlendModeEnum.Mix,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles, VertexColorUseAsAlbedo = true, AlbedoTexture = tex, NoDepthTest = false,
        };
    }
    /// <summary>Particles drawn with a texture set turn each sprite a random way (a field of identical flames looks fake).</summary>
    public static void Spin(CpuParticles3D p, string set, float spin = 0f)
    {
        if (set == "") return;
        p.AngleMin = 0; p.AngleMax = 360; if (spin != 0) { p.AngularVelocityMin = -spin; p.AngularVelocityMax = spin; }
    }

    /// <summary>A texture lying flat on the ground (scorch mark, frost rime, rune circle) that fades out. Lit like the ground around it.</summary>
    public static void GroundMark(Vector3 pos, string set, float size, Color c, float hold, float fade, bool glow = false)
    {
        bool under = !Dungeon.Active && pos.Y < World.GroundAt(pos.X, pos.Z) - 1.5f;   // a cave or mine: the land's surface is overhead, not underfoot
        if (!Dungeon.Active) pos.Y = under ? SkillGround.Y(pos + Vector3.Up * .3f) : Mathf.Max(pos.Y, SkillGround.Y(pos + Vector3.Up * .3f));
        var tex = Tex(set);   // shared per (texture, colour, glow) (MatCache); the fade is the mesh's own Transparency
        var mat = MatCache.Get("vfx.mark|" + tex.GetInstanceId() + "|" + MatCache.Hex(c) + (glow ? "|g" : ""), () => new StandardMaterial3D
        {
            AlbedoTexture = tex, AlbedoColor = c, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Roughness = 1f, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            ShadingMode = glow ? BaseMaterial3D.ShadingModeEnum.Unshaded : BaseMaterial3D.ShadingModeEnum.PerPixel, BlendMode = glow ? BaseMaterial3D.BlendModeEnum.Add : BaseMaterial3D.BlendModeEnum.Mix,
        });
        // tilted to the slope (sampled across the mark) and lifted over the grass, so hillsides and meadows do not swallow it
        var up = Vector3.Up; float lift = .06f;
        if (!Dungeon.Active && !under && World.GroundAt(pos.X, pos.Z) > -50f)
        {
            float e = size * .4f, hx = World.GroundAt(pos.X + e, pos.Z) - World.GroundAt(pos.X - e, pos.Z), hz = World.GroundAt(pos.X, pos.Z + e) - World.GroundAt(pos.X, pos.Z - e);
            up = new Vector3(-hx, 2 * e, -hz).Normalized(); lift = .18f;
        }
        var m = Add(new MeshInstance3D { Mesh = new PlaneMesh { Size = new Vector2(size, size) }, MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off }, pos + up * lift);
        float spin = GD.Randf() * Mathf.Tau; var fwd = up.Cross(new Vector3(Mathf.Cos(spin), 0, Mathf.Sin(spin))).Normalized();
        if (fwd.LengthSquared() > .5f) m.Basis = Basis.LookingAt(fwd, up);
        m.CreateTween().TweenProperty(m, "transparency", 1f, fade).SetDelay(hold); Later(m, hold + fade + .1f);
    }
    /// <summary>A shared glow material per (colour, alpha, blend) (MatCache): fades are the mesh's own Transparency, never the material's alpha.</summary>
    static StandardMaterial3D Glow(Color c, float alpha = 1f, bool add = true) => MatCache.Get("vfx.glow|" + MatCache.Hex(new Color(c, alpha)) + (add ? "|a" : ""), () => new StandardMaterial3D
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = add ? BaseMaterial3D.BlendModeEnum.Add : BaseMaterial3D.BlendModeEnum.Mix,
        AlbedoColor = new Color(c, alpha), CullMode = BaseMaterial3D.CullModeEnum.Disabled,
    });
    public static Gradient Ramp(params (float t, Color c)[] pts)
    {
        var g = new Gradient(); g.SetColor(0, pts[0].c); g.SetOffset(0, pts[0].t); g.SetColor(1, pts[^1].c); g.SetOffset(1, pts[^1].t);
        for (int i = 1; i < pts.Length - 1; i++) g.AddPoint(pts[i].t, pts[i].c); return g;
    }
    // (shared, never changed after: a new Curve per burst made the engine bake a new curve texture each time)
    static Curve? _shrink, _grow;
    static Curve Shrink() { if (_shrink != null) return _shrink; var c = new Curve(); c.AddPoint(new Vector2(0, 1)); c.AddPoint(new Vector2(1, 0)); return _shrink = c; }
    static Curve Grow() { if (_grow != null) return _grow; var c = new Curve(); c.AddPoint(new Vector2(0, .4f)); c.AddPoint(new Vector2(1, 1)); return _grow = c; }

    // ---- budgets for one-shot effects (data/perf.json vfx): bursts share their quad meshes; past sparkBudget live sprites a new burst is
    // thinned (and one far from the camera is thinner still); at most flashLights flashes light the scene at once, the nearest to the camera
    static readonly Dictionary<(int, StandardMaterial3D), QuadMesh> _quads = new();
    static QuadMesh Quad(float size, StandardMaterial3D mat)
    {
        var k = (Mathf.RoundToInt(size * 100f), mat);
        if (!_quads.TryGetValue(k, out var q)) _quads[k] = q = new QuadMesh { Size = new Vector2(k.Item1 / 100f, k.Item1 / 100f), Material = mat };
        return q;
    }
    static int _liveSparks;
    static int Thin(Vector3 pos, int count)
    {
        float k = 1f;
        if (Game.Root?.GetViewport()?.GetCamera3D() is { } cam) { float d = cam.GlobalPosition.DistanceTo(pos); float far = PerfCfg.F("vfx.sparkFar", 45f); if (d > far) k = Mathf.Max(.25f, far / d); }
        float budget = PerfCfg.F("vfx.sparkBudget", 1500f);
        if (budget > 0 && _liveSparks > budget * .5f) k *= Mathf.Clamp(1.5f - _liveSparks / budget, .15f, 1f);
        return Mathf.Max(Mathf.Min(2, count), Mathf.RoundToInt(count * k));
    }
    static readonly List<OmniLight3D> _flashes = new();
    /// <summary>Room for a new flash light at pos: under the cap, or by putting out the flash farthest from the camera (false: this one is farther).</summary>
    static bool FlashRoom(Vector3 pos)
    {
        _flashes.RemoveAll(l => !GodotObject.IsInstanceValid(l) || !l.IsInsideTree());
        int cap = (int)PerfCfg.F("vfx.flashLights", 6); if (cap <= 0 || _flashes.Count < cap) return true;
        var cam = Game.Root?.GetViewport()?.GetCamera3D(); if (cam == null) return false;
        var cp = cam.GlobalPosition; OmniLight3D? far = null; float fd = cp.DistanceSquaredTo(pos);
        foreach (var l in _flashes) { float d = cp.DistanceSquaredTo(l.GlobalPosition); if (d > fd) { fd = d; far = l; } }
        if (far == null) return false;
        _flashes.Remove(far); far.QueueFree(); return true;
    }

    static void Later(Node n, float t) { var root = Game.Root; if (root == null) return; root.GetTree().CreateTimer(t, false).Timeout += () => { if (GodotObject.IsInstanceValid(n)) n.QueueFree(); }; }
    static T Add<T>(T n, Vector3 pos) where T : Node3D { Game.Root?.AddChild(n); n.GlobalPosition = pos; return n; }

    /// <summary>One-shot burst of soft glowing sprites.</summary>
    public static CpuParticles3D Sparks(Vector3 pos, Gradient ramp, int count, float speed, float life, float size, float gravity = -4f, bool additive = true, float spread = 180f, Vector3? dir = null, float emitR = 0.1f, string set = "")
    {
        using var _prof = Prof.Scope(Prof.VfxMake);
        count = Thin(pos, count); _liveSparks += count;
        var p = new CpuParticles3D
        {
            Amount = count, Lifetime = life, OneShot = true, Explosiveness = .95f, Emitting = true, Direction = dir ?? Vector3.Up, Spread = spread,
            InitialVelocityMin = speed * .35f, InitialVelocityMax = speed, Gravity = new Vector3(0, gravity, 0), DampingMin = 1f, DampingMax = 3f,
            Mesh = Quad(size, SpriteMat(additive, set)), ColorRamp = ramp, ScaleAmountMin = .5f, ScaleAmountMax = 1.3f, ScaleAmountCurve = set is "smoke" or "fire" || (set == "" && !additive) ? Grow() : Shrink(),   // smoke and flames swell; sparks, stars and wisps shrink away
            EmissionShape = CpuParticles3D.EmissionShapeEnum.Sphere, EmissionSphereRadius = emitR, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        Spin(p, set, set is "smoke" or "fire" ? 90f : 0f);
        Add(p, pos); Later(p, life + .4f);
        int n = count; Game.Root?.GetTree().CreateTimer(life + .4f, false).Connect(Timer.SignalName.Timeout, Callable.From(() => _liveSparks = Mathf.Max(0, _liveSparks - n)));
        return p;
    }

    /// <summary>A light that flashes and fades.</summary>
    public static void Flash(Vector3 pos, Color c, float energy, float range, float time)
    {
        if (!FlashRoom(pos)) return;
        var l = Add(new OmniLight3D { LightColor = c, LightEnergy = energy, OmniRange = range, ShadowEnabled = false }, pos); _flashes.Add(l);
        l.CreateTween().TweenProperty(l, "light_energy", 0f, time).SetEase(Tween.EaseType.Out); Later(l, time + .05f);
    }

    /// <summary>Fireball impact: flash, expanding fire core, embers, rising smoke and a scorch ring.</summary>
    public static void Explosion(Vector3 pos, float radius)
    {
        Flash(pos + Vector3.Up * .5f, new Color(1f, .55f, .2f), 7f, radius * 3.5f, .45f);
        var core = Add(new MeshInstance3D { Mesh = new SphereMesh { Radius = 1, Height = 2, RadialSegments = 16, Rings = 8 }, MaterialOverride = Glow(new Color(1f, .6f, .2f), .25f), Scale = Vector3.One * .3f, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off }, pos);
        var tw = core.CreateTween().SetParallel(); tw.TweenProperty(core, "scale", Vector3.One * radius * .75f, .22f).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        tw.TweenProperty(core, "transparency", 1f, .4f); Later(core, .45f);   // (shared material: the mesh fades)
        Sparks(pos, Ramp((0, new Color(1, .82f, .4f)), (.3f, new Color(1, .5f, .12f)), (1, new Color(.5f, .08f, .02f, 0))), 30, 7f, .7f, radius * .45f + .4f, 1.5f, false, 180f, null, radius * .25f, "fire");   // rolling flames (unshaded, normal blend: they read on bright ground too)
        Sparks(pos, Ramp((0, new Color(1, .95f, .7f)), (.4f, new Color(1, .6f, .2f)), (1, new Color(.6f, .1f, .02f, 0))), 26, 13f, .55f, .35f, -9f, true, 180f, null, .1f, "spark");   // flying embers
        Sparks(pos + Vector3.Up * .4f, Ramp((0, new Color(.25f, .22f, .2f, 0)), (.2f, new Color(.2f, .18f, .17f, .55f)), (1, new Color(.3f, .3f, .3f, 0))), 12, 2.2f, 1.8f, 2.2f, 1.2f, false, 60f, null, radius * .3f, "smoke");
        Ring(pos + Vector3.Up * .08f, radius, new Color(1f, .5f, .15f), .5f);
        GroundMark(pos, "scorch", radius * 1.6f, new Color(.08f, .06f, .05f, .85f), 4f, 3f);   // a burnt patch that lingers
        Aftermath(pos, radius);
    }

    // ---- fire aftermath: scorch decal, heat shimmer, lingering embers and smoke ----
    static ImageTexture? _scorchTex;
    static Shader? _shimmerShader;
    static QuadMesh? _shimmerMesh;
    static readonly Queue<Decal> _scorches = new();
    const int MaxScorches = 12;

    static ImageTexture ScorchTex()
    {
        if (_scorchTex != null) return _scorchTex;
        const int N = 128; var img = Image.CreateEmpty(N, N, false, Image.Format.Rgba8);
        var noise = new FastNoiseLite { Frequency = .05f, Seed = 7 };
        for (int y = 0; y < N; y++) for (int x = 0; x < N; x++)
        {
            float dx = (x + .5f) / N * 2 - 1, dy = (y + .5f) / N * 2 - 1, d = Mathf.Sqrt(dx * dx + dy * dy);
            float edge = .72f + noise.GetNoise2D(x * 2.2f, y * 2.2f) * .28f;   // ragged rim
            float a = Mathf.Clamp((edge - d) / .35f, 0f, 1f); a *= a * (.75f + .25f * noise.GetNoise2D(x * 5f + 40, y * 5f));
            float soot = .02f + .05f * (noise.GetNoise2D(x * 3f, y * 3f) * .5f + .5f);
            img.SetPixel(x, y, new Color(soot, soot * .85f, soot * .75f, Mathf.Clamp(a, 0f, 1f)));
        }
        return _scorchTex = ImageTexture.CreateFromImage(img);
    }

    /// <summary>Burn mark on the ground that fades over ~6 s. At most 12 alive; the oldest is recycled.</summary>
    public static void ScorchDecal(Vector3 pos, float radius)
    {
        while (_scorches.Count > 0 && (!GodotObject.IsInstanceValid(_scorches.Peek()) || _scorches.Count >= MaxScorches))
        { var old = _scorches.Dequeue(); if (GodotObject.IsInstanceValid(old)) old.QueueFree(); }
        if (!Dungeon.Active) pos.Y = SkillGround.Y(pos + Vector3.Up * .3f);   // (blocks, caves: not the land's surface overhead)
        float d = Mathf.Max(1.5f, radius * 2.2f);
        var dec = new Decal { TextureAlbedo = ScorchTex(), Size = new Vector3(d, 3f, d), CullMask = 1, LowerFade = .3f, UpperFade = .3f };
        Add(dec, pos); dec.Rotation = new Vector3(0, GD.Randf() * Mathf.Tau, 0); _scorches.Enqueue(dec);
        dec.CreateTween().TweenProperty(dec, "modulate:a", 0f, 6f).SetDelay(.5f).SetEase(Tween.EaseType.In);
        Later(dec, 6.8f);
    }

    /// <summary>Short heat haze above an impact (screen-distortion quad, ~0.6 s).</summary>
    public static void HeatShimmer(Vector3 pos, float radius)
    {
        _shimmerShader ??= GD.Load<Shader>("res://assets/shaders/heat_shimmer.gdshader");
        if (_shimmerShader == null) return;
        _shimmerMesh ??= new QuadMesh { Size = Vector2.One, Material = new ShaderMaterial { Shader = _shimmerShader } };
        float s = Mathf.Max(2f, radius * 2.4f);
        var q = Add(new MeshInstance3D { Mesh = _shimmerMesh, Scale = new Vector3(s, s, s), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, ExtraCullMargin = 2f }, pos + Vector3.Up * (radius * .5f + .4f));
        q.SetInstanceShaderParameter("life", 1f);
        q.CreateTween().TweenMethod(Callable.From<float>(v => { if (GodotObject.IsInstanceValid(q)) q.SetInstanceShaderParameter("life", v); }), 1f, 0f, .6f);
        Later(q, .65f);
    }

    /// <summary>Everything that lingers after a fire blast: scorch decal, heat haze, drifting embers, a puff of black smoke.</summary>
    public static void Aftermath(Vector3 pos, float radius)
    {
        ScorchDecal(pos, radius);
        HeatShimmer(pos, radius);
        Sparks(pos + Vector3.Up * .2f, Ramp((0, new Color(1, .6f, .2f)), (.5f, new Color(1, .3f, .06f)), (1, new Color(.4f, .06f, .02f, 0))), 14, 1.6f, 1.5f, .12f, 1.2f, true, 40f, null, radius * .4f, "spark");
        Sparks(pos + Vector3.Up * .3f, Ramp((0, new Color(.03f, .03f, .03f, 0)), (.2f, new Color(.04f, .035f, .035f, .6f)), (1, new Color(.08f, .08f, .08f, 0))), 6, 1.8f, 2.2f, radius * .9f + .8f, 1.4f, false, 25f, null, radius * .25f, "smoke");
    }

    /// <summary>Flat ring on the ground that expands and fades.</summary>
    public static void Ring(Vector3 pos, float radius, Color c, float time)
    {
        var m = Add(new MeshInstance3D { Mesh = new TorusMesh { InnerRadius = .82f, OuterRadius = 1f, Rings = 40, RingSegments = 4 }, MaterialOverride = Glow(c, .85f), Scale = new Vector3(.2f, .05f, .2f), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off }, pos);
        var tw = m.CreateTween().SetParallel(); tw.TweenProperty(m, "scale", new Vector3(radius, .08f, radius), time).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Quart);
        tw.TweenProperty(m, "transparency", 1f, time).SetDelay(time * .3f); Later(m, time + .05f);   // (shared material: the mesh fades)
    }

    /// <summary>Frost nova: ice shards burst out of the ground in a ring, frost disc, snow motes and a cold flash.</summary>
    public static void FrostNova(Vector3 pos, float radius)
    {
        Flash(pos + Vector3.Up, new Color(.5f, .85f, 1f), 5f, radius * 2.5f, .6f);
        Ring(pos + Vector3.Up * .1f, radius, new Color(.55f, .9f, 1f), .45f);
        var disc = Add(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 1, BottomRadius = 1, Height = .02f, RadialSegments = 40 }, MaterialOverride = Glow(new Color(.45f, .75f, 1f), .1f), Scale = new Vector3(radius, 1, radius), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off }, pos + Vector3.Up * .05f);
        disc.CreateTween().TweenProperty(disc, "transparency", 1f, 1.4f).SetDelay(.4f); Later(disc, 1.9f);   // (shared material: the mesh fades)
        var ice = MatCache.Get("vfx.novaIce", () => new StandardMaterial3D { AlbedoColor = new Color(.7f, .92f, 1f, .85f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Roughness = .1f, Metallic = .1f, EmissionEnabled = true, Emission = new Color(.35f, .75f, 1f), EmissionEnergyMultiplier = 1.4f, RimEnabled = true, Rim = 1f });   // shared (MatCache)
        var shard = new CylinderMesh { TopRadius = 0, BottomRadius = .3f, Height = 1.7f, RadialSegments = 4, Rings = 1 };
        var rg = new RandomNumberGenerator();
        for (int i = 0; i < 22; i++)
        {
            float a = i / 22f * Mathf.Tau + rg.RandfRange(-.1f, .1f), r = radius * rg.RandfRange(.45f, .95f), s = rg.RandfRange(.6f, 1.5f);
            var p = pos + new Vector3(Mathf.Cos(a) * r, 0, Mathf.Sin(a) * r); p.Y = !Dungeon.Active ? SkillGround.Y(p + Vector3.Up * .5f) : pos.Y;
            var m = Add(new MeshInstance3D { Mesh = shard, MaterialOverride = ice, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off }, p);
            m.Rotation = new Vector3(Mathf.Sin(a) * .45f, 0, -Mathf.Cos(a) * .45f); // lean outward from the centre
            m.Scale = new Vector3(s, .01f, s);
            var tw = m.CreateTween(); tw.TweenProperty(m, "scale", new Vector3(s, s, s), .12f + i % 3 * .03f).SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
            tw.TweenInterval(.55f); tw.TweenProperty(m, "scale", new Vector3(s * .6f, .01f, s * .6f), .35f).SetEase(Tween.EaseType.In); Later(m, 1.2f);
        }
        Sparks(pos + Vector3.Up * .5f, Ramp((0, new Color(1, 1, 1, .7f)), (1, new Color(.5f, .85f, 1f, 0))), 30, 7f, .9f, .3f, -1f, true, 70f, Vector3.Up, radius * .4f, "star");
        Sparks(pos + Vector3.Up * .3f, Ramp((0, new Color(.8f, .95f, 1f, 0)), (.2f, new Color(.75f, .9f, 1f, .4f)), (1, new Color(.6f, .8f, 1f, 0))), 14, radius * 1.4f, 1.1f, 1.8f, 0f, false, 180f, Vector3.Right, .3f, "smoke").Flatness = 1f;   // cold mist rolling outward along the ground
        GroundMark(pos, "circle", radius * 2.1f, new Color(.6f, .9f, 1f, .7f), .6f, 1.2f, true);   // frost rime on the ground
        FrostAftermath(pos, radius);
    }

    // ---- frost aftermath: lingering ice shard ring, frost decal, cold mist ----
    static ImageTexture? _frostTex;
    static StandardMaterial3D? _iceMat;
    static CylinderMesh[]? _iceMeshes;
    static readonly Queue<Decal> _frosts = new();
    const int MaxFrosts = 8, MaxShardRings = 4;
    static int _shardRings;

    static ImageTexture FrostTex()
    {
        if (_frostTex != null) return _frostTex;
        const int N = 128; var img = Image.CreateEmpty(N, N, false, Image.Format.Rgba8);
        var noise = new FastNoiseLite { Frequency = .06f, Seed = 21 };
        for (int y = 0; y < N; y++) for (int x = 0; x < N; x++)
        {
            float dx = (x + .5f) / N * 2 - 1, dy = (y + .5f) / N * 2 - 1, d = Mathf.Sqrt(dx * dx + dy * dy);
            float n = noise.GetNoise2D(x * 2f, y * 2f), edge = .8f + n * .18f;
            float ring = Mathf.Clamp(1f - Mathf.Abs(d - edge * .75f) / .28f, 0f, 1f) * .8f + Mathf.Clamp((edge - d) / .6f, 0f, 1f) * .3f;   // crusted rim over a thin rime disc
            float a = Mathf.Clamp(ring * (.65f + .35f * noise.GetNoise2D(x * 6f + 30, y * 6f)), 0f, 1f); if (d > 1f) a = 0;
            img.SetPixel(x, y, new Color(.8f, .93f, 1f, a));
        }
        return _frostTex = ImageTexture.CreateFromImage(img);
    }

    /// <summary>Pale frost rime on the ground, fading over ~6 s. At most 8 alive.</summary>
    public static void FrostDecal(Vector3 pos, float radius)
    {
        while (_frosts.Count > 0 && (!GodotObject.IsInstanceValid(_frosts.Peek()) || _frosts.Count >= MaxFrosts))
        { var old = _frosts.Dequeue(); if (GodotObject.IsInstanceValid(old)) old.QueueFree(); }
        if (!Dungeon.Active) pos.Y = SkillGround.Y(pos + Vector3.Up * .3f);   // (blocks, caves: not the land's surface overhead)
        float d = Mathf.Max(2f, radius * 2.2f);
        var dec = new Decal { TextureAlbedo = FrostTex(), Size = new Vector3(d, 3f, d), CullMask = 1, LowerFade = .3f, UpperFade = .3f };
        Add(dec, pos); dec.Rotation = new Vector3(0, GD.Randf() * Mathf.Tau, 0); _frosts.Enqueue(dec);
        dec.CreateTween().TweenProperty(dec, "modulate:a", 0f, 6f).SetDelay(.5f).SetEase(Tween.EaseType.In);
        Later(dec, 6.8f);
    }

    /// <summary>6-10 jagged ice shards bursting up in a ring (0.15 s), standing 2 s, then shrinking away. At most 4 rings alive.</summary>
    public static void IceShardRing(Vector3 pos, float radius)
    {
        if (_shardRings >= MaxShardRings) return;
        _shardRings++;
        _iceMat ??= new StandardMaterial3D { AlbedoColor = new Color(.78f, .94f, 1f), Roughness = .75f, EmissionEnabled = true, Emission = new Color(.45f, .8f, 1f), EmissionEnergyMultiplier = .6f };
        _iceMeshes ??= new[] { new CylinderMesh { TopRadius = .01f, BottomRadius = .16f, Height = 1f, RadialSegments = 4, Rings = 1 }, new CylinderMesh { TopRadius = .03f, BottomRadius = .1f, Height = 1f, RadialSegments = 3, Rings = 1 } };
        var rg = new RandomNumberGenerator(); int n = rg.RandiRange(6, 10);
        var holder = Add(new Node3D(), pos);
        for (int i = 0; i < n; i++)
        {
            float a = i / (float)n * Mathf.Tau + rg.RandfRange(-.2f, .2f), r = radius * rg.RandfRange(.55f, .95f), h = rg.RandfRange(.9f, 2.0f);
            var p = new Vector3(Mathf.Cos(a) * r, 0, Mathf.Sin(a) * r);
            if (!Dungeon.Active) p.Y = SkillGround.Y(new Vector3(pos.X + p.X, pos.Y + .5f, pos.Z + p.Z)) - pos.Y;
            var m = new MeshInstance3D { Mesh = _iceMeshes[i % 2], MaterialOverride = _iceMat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Position = p + Vector3.Up * h * .5f };
            holder.AddChild(m);
            float tilt = rg.RandfRange(.25f, .6f); m.Rotation = new Vector3(Mathf.Sin(a) * tilt, rg.Randf() * Mathf.Tau, -Mathf.Cos(a) * tilt);
            var full = new Vector3(rg.RandfRange(.7f, 1.3f), h, rg.RandfRange(.7f, 1.3f)); m.Scale = new Vector3(full.X, .01f, full.Z);
            var tw = m.CreateTween(); tw.TweenProperty(m, "scale", full, .15f).SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
            tw.TweenInterval(2f); tw.TweenProperty(m, "scale", new Vector3(full.X * .3f, .01f, full.Z * .3f), .5f).SetEase(Tween.EaseType.In);
        }
        Root3Release(holder, 2.8f);
    }
    static void Root3Release(Node3D n, float t)
    {
        var root = Game.Root; if (root == null) { _shardRings--; return; }
        root.GetTree().CreateTimer(t, false).Timeout += () => { _shardRings = Mathf.Max(0, _shardRings - 1); if (GodotObject.IsInstanceValid(n)) n.QueueFree(); };
    }

    /// <summary>Everything that lingers after a frost blast: ice shard ring, frost decal, slow cold mist.</summary>
    public static void FrostAftermath(Vector3 pos, float radius)
    {
        IceShardRing(pos, radius);
        FrostDecal(pos, radius);
        Sparks(pos + Vector3.Up * .3f, Ramp((0, new Color(.85f, .95f, 1f, 0)), (.25f, new Color(.8f, .93f, 1f, .35f)), (1, new Color(.7f, .85f, 1f, 0))), 8, .8f, 2.4f, radius * .8f + .6f, .1f, false, 60f, null, radius * .4f, "smoke");
    }

    // ---- holy / shadow / poison impacts: shared meshes + materials, capped decals and live effects ----
    static ImageTexture? _sigilTex, _crackTex, _puddleTex;
    static StandardMaterial3D? _voidMat, _wispMat, _bubbleMat;
    static SphereMesh? _ballMesh, _bubbleMesh;
    static readonly Queue<Decal> _sigils = new(), _cracks = new(), _puddles = new();
    const int MaxGroundMarks = 6, MaxColumns = 4, MaxVoids = 4;
    static int _columns, _voids;

    static ImageTexture MarkTex(ref ImageTexture? slot, System.Func<int, int, float, float, FastNoiseLite, Color> px, int seed, float freq)
    {
        if (slot != null) return slot;
        const int N = 128; var img = Image.CreateEmpty(N, N, false, Image.Format.Rgba8); var noise = new FastNoiseLite { Frequency = freq, Seed = seed };
        for (int y = 0; y < N; y++) for (int x = 0; x < N; x++) img.SetPixel(x, y, px(x, y, (x + .5f) / N * 2 - 1, (y + .5f) / N * 2 - 1, noise));
        return slot = ImageTexture.CreateFromImage(img);
    }
    static void MarkDecal(Queue<Decal> q, ImageTexture tex, Vector3 pos, float d, float fade)
    {
        while (q.Count > 0 && (!GodotObject.IsInstanceValid(q.Peek()) || q.Count >= MaxGroundMarks)) { var old = q.Dequeue(); if (GodotObject.IsInstanceValid(old)) old.QueueFree(); }
        if (!Dungeon.Active) pos.Y = SkillGround.Y(pos + Vector3.Up * .3f);   // (blocks, caves: not the land's surface overhead)
        var dec = new Decal { TextureAlbedo = tex, Size = new Vector3(d, 3f, d), CullMask = 1, LowerFade = .3f, UpperFade = .3f };
        Add(dec, pos); dec.Rotation = new Vector3(0, GD.Randf() * Mathf.Tau, 0); q.Enqueue(dec);
        dec.CreateTween().TweenProperty(dec, "modulate:a", 0f, fade).SetDelay(.4f).SetEase(Tween.EaseType.In); Later(dec, fade + .6f);
    }

    /// <summary>Holy impact: tall pale-gold light column (0.6 s), rising gold motes, a warm flash and a faint sigil on the ground (4 s). Max 4 columns alive.</summary>
    public static void HolyImpact(Vector3 pos, float radius)
    {
        radius = Mathf.Clamp(radius, 1f, 5f);
        Flash(pos + Vector3.Up * 1.2f, new Color(1f, .88f, .55f), 3f, radius * 3f, .3f);
        MarkDecal(_sigils, MarkTex(ref _sigilTex, (x, y, dx, dy, n) =>
        {
            float d = Mathf.Sqrt(dx * dx + dy * dy), ring = Mathf.Clamp(1f - Mathf.Abs(d - .78f) / .05f, 0f, 1f), ring2 = Mathf.Clamp(1f - Mathf.Abs(d - .55f) / .03f, 0f, 1f);
            float cross = Mathf.Max(Mathf.Clamp(1f - Mathf.Abs(dx) / .035f, 0f, 1f) * (Mathf.Abs(dy) < .78f ? 1f : 0f), Mathf.Clamp(1f - Mathf.Abs(dy) / .035f, 0f, 1f) * (Mathf.Abs(dx) < .78f ? 1f : 0f));
            float a = Mathf.Clamp(Mathf.Max(ring, Mathf.Max(ring2 * .7f, cross)) * (.75f + .25f * n.GetNoise2D(x * 4f, y * 4f)), 0f, 1f) * .55f;
            return new Color(1f, .88f, .5f, a);
        }, 5, .05f), pos, radius * 2f, 4f);
        if (_columns >= MaxColumns) return;
        _columns++;
        // holy rays (was a glowing open cylinder, which read as a bottle): streaks of gold light rising out of the spot
        float w = Mathf.Max(.8f, radius * .45f);
        SpellStyles.Rays(pos, new Color(1f, .98f, .85f), new Color(1f, .82f, .35f), w * .8f, 5f, .6f, .25f, 9);
        var root = Game.Root; if (root != null) root.GetTree().CreateTimer(.6f, false).Timeout += () => _columns = Mathf.Max(0, _columns - 1); else _columns--;
        Sparks(pos + Vector3.Up * .2f, Ramp((0, new Color(1f, .95f, .7f, 0)), (.2f, new Color(1f, .9f, .55f, .9f)), (1, new Color(1f, .8f, .35f, 0))), 18, 2.6f, 1.3f, .22f, 1.2f, true, 12f, Vector3.Up, radius * .6f, "toy_holy");
    }

    /// <summary>Shadow impact: a violet-black sphere collapsing 1.4 -> .2 (0.4 s), wisps spiralling in, a dark crack on the ground (5 s), a dim violet pulse. Max 4 alive.</summary>
    public static void ShadowImpact(Vector3 pos, float radius)
    {
        radius = Mathf.Clamp(radius, 1f, 5f);
        Flash(pos + Vector3.Up * .8f, new Color(.4f, .15f, .65f), .6f, radius * 2.5f, .4f);
        MarkDecal(_cracks, MarkTex(ref _crackTex, (x, y, dx, dy, n) =>
        {
            float d = Mathf.Sqrt(dx * dx + dy * dy), ang = Mathf.Atan2(dy, dx), arms = Mathf.Abs(Mathf.Sin(ang * 3.5f + n.GetNoise2D(x * 2f, y * 2f) * 3f));
            float a = Mathf.Clamp(1f - arms * 7f * (.4f + d), 0f, 1f) * Mathf.Clamp((.95f - d) / .5f, 0f, 1f) + Mathf.Clamp((.22f - d) / .12f, 0f, 1f);
            return new Color(.02f, 0f, .04f, Mathf.Clamp(a * (.7f + .3f * n.GetNoise2D(x * 5f, y * 5f)), 0f, 1f) * .9f);
        }, 33, .06f), pos, radius * 2.2f, 5f);
        if (_voids >= MaxVoids) return;
        _voids++;
        _ballMesh ??= new SphereMesh { Radius = 1, Height = 2, RadialSegments = 14, Rings = 7 };
        _voidMat ??= new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, AlbedoColor = new Color(.1f, .03f, .17f, .8f), CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        float r0 = Mathf.Max(.7f, radius * .5f);
        var ball = Add(new MeshInstance3D { Mesh = _ballMesh, MaterialOverride = _voidMat, Scale = Vector3.One * r0 * 1.4f, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off }, pos + Vector3.Up * .8f);
        var tw = ball.CreateTween().SetParallel();
        tw.TweenProperty(ball, "scale", Vector3.One * r0 * .2f, .4f).SetEase(Tween.EaseType.In).SetTrans(Tween.TransitionType.Cubic);
        tw.TweenProperty(ball, "transparency", 1f, .4f).SetDelay(.15f);
        tw.Chain().TweenCallback(Callable.From(() => { _voids = Mathf.Max(0, _voids - 1); if (GodotObject.IsInstanceValid(ball)) ball.QueueFree(); }));
        _wispMat ??= new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add, AlbedoColor = new Color(.45f, .2f, .8f, .8f) };
        _bubbleMesh ??= new SphereMesh { Radius = .5f, Height = 1f, RadialSegments = 8, Rings = 4 };
        for (int i = 0; i < 6; i++)
        {
            float a0 = i / 6f * Mathf.Tau + GD.Randf() * .5f, rr = radius * (1.1f + GD.Randf() * .4f), y0 = .3f + GD.Randf() * 1.2f, ay = .8f;
            var wp = Add(new MeshInstance3D { Mesh = _bubbleMesh, MaterialOverride = _wispMat, Scale = Vector3.One * .22f, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off }, pos);
            var c0 = pos;
            wp.CreateTween().TweenMethod(Callable.From<float>(t =>
            {
                if (!GodotObject.IsInstanceValid(wp)) return;
                float a = a0 + t * 3.2f, r = rr * (1f - t);
                wp.GlobalPosition = c0 + new Vector3(Mathf.Cos(a) * r, Mathf.Lerp(y0, ay, t), Mathf.Sin(a) * r); wp.Transparency = t * t;
            }), 0f, 1f, .4f);
            Later(wp, .45f);
        }
    }

    /// <summary>Poison impact: green bubbling puddle decal (5 s), a few rising bubbles that pop, and a low drifting green mist.</summary>
    public static void PoisonImpact(Vector3 pos, float radius)
    {
        radius = Mathf.Clamp(radius, 1f, 5f);
        MarkDecal(_puddles, MarkTex(ref _puddleTex, (x, y, dx, dy, n) =>
        {
            float d = Mathf.Sqrt(dx * dx + dy * dy), edge = .78f + n.GetNoise2D(x * 2.5f, y * 2.5f) * .22f, a = Mathf.Clamp((edge - d) / .2f, 0f, 1f);
            float bub = Mathf.Clamp(n.GetNoise2D(x * 7f + 90, y * 7f) * 3f - 1.1f, 0f, 1f);   // lighter bubble blotches
            return new Color(.35f + bub * .3f, .62f + bub * .25f, .12f + bub * .1f, a * (.7f + bub * .25f));
        }, 61, .05f), pos, radius * 2f, 5f);
        _bubbleMesh ??= new SphereMesh { Radius = .5f, Height = 1f, RadialSegments = 8, Rings = 4 };
        _bubbleMat ??= new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, AlbedoColor = new Color(.5f, .85f, .2f, .65f) };
        if (!Dungeon.Active) pos.Y = SkillGround.Y(pos + Vector3.Up * .3f);   // (blocks, caves: not the land's surface overhead)
        for (int i = 0; i < 5; i++)
        {
            float a = GD.Randf() * Mathf.Tau, r = radius * .7f * Mathf.Sqrt(GD.Randf()), s = .12f + GD.Randf() * .12f, rise = .5f + GD.Randf() * .6f, dl = i * .12f;
            var b = Add(new MeshInstance3D { Mesh = _bubbleMesh, MaterialOverride = _bubbleMat, Scale = Vector3.One * .01f, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off }, pos + new Vector3(Mathf.Cos(a) * r, .05f, Mathf.Sin(a) * r));
            var tw = b.CreateTween(); tw.TweenInterval(dl);
            tw.SetParallel().TweenProperty(b, "scale", Vector3.One * s, .5f); tw.TweenProperty(b, "position:y", b.Position.Y + rise, .5f);
            tw.Chain().TweenProperty(b, "scale", Vector3.One * s * 1.5f, .06f); tw.TweenProperty(b, "transparency", 1f, .06f);   // pop
            Later(b, dl + .7f);
        }
        Sparks(pos + Vector3.Up * .25f, Ramp((0, new Color(.4f, .7f, .2f, 0)), (.25f, new Color(.4f, .7f, .15f, .4f)), (1, new Color(.3f, .5f, .1f, 0))), 8, .7f, 2.2f, radius * .8f + .5f, .05f, false, 70f, null, radius * .4f, "smoke");
    }

    /// <summary>One entry point for element impacts without a dedicated effect of their own (fire/frost/lightning have theirs).</summary>
    /// <summary>True when ElementImpact draws something for this damage type.</summary>
    public static bool HasElementImpact(string type) => type is "holy" or "shadow" or "poison";
    public static void ElementImpact(string type, Vector3 pos, float radius)
    {
        switch (type) { case "holy": HolyImpact(pos, radius); break; case "shadow": ShadowImpact(pos, radius); break; case "poison": PoisonImpact(pos, radius); break; }
    }

    // ---- lightning strike impact: sky bolt, flash, small scorch ----
    static StandardMaterial3D? _boltMat;
    static int _strikes; static ulong _lastStrikeMs;
    const int MaxStrikes = 3;

    /// <summary>Forked bolt falling from ~12 m with a bright flash, small scorch and sparks. Lives 0.12 s, flickers twice. Capped at 3 alive.</summary>
    public static void StormStrike(Vector3 pos, float radius = 1.5f)
    {
        ulong now = Time.GetTicksMsec(); if (_strikes >= MaxStrikes || now - _lastStrikeMs < 60) return;
        _lastStrikeMs = now; _strikes++;
        _boltMat ??= new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add, VertexColorUseAsAlbedo = true, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        var rg = new RandomNumberGenerator(); var im = new ImmediateMesh();
        var top = new Vector3(0, 12f, 0); var main = new List<Vector3> { Vector3.Zero };
        for (int i = 1; i < 9; i++) { float t = i / 9f; main.Add(Vector3.Zero.Lerp(top, t) + (i < 8 ? new Vector3(rg.RandfRange(-.8f, .8f), 0, rg.RandfRange(-.8f, .8f)) * (1f - t * .3f) : Vector3.Zero)); }
        main.Add(top);
        Bolt(im, main, .22f, new Color(.85f, .75f, 1f, 1f), new Color(1f, 1f, 1f, 1f));
        for (int b = 0; b < 2; b++)
        {
            int s = rg.RandiRange(3, 6); var start = main[s]; var br = new List<Vector3> { start }; var dir = new Vector3(rg.RandfRange(-1, 1), -.6f, rg.RandfRange(-1, 1)).Normalized();
            for (int k = 1; k <= 3; k++) br.Add(start + dir * k * 1.3f + new Vector3(rg.RandfRange(-.4f, .4f), 0, rg.RandfRange(-.4f, .4f)));
            Bolt(im, br, .1f, new Color(.6f, .45f, 1f, .8f), new Color(.9f, .85f, 1f, .8f));
        }
        var m = Add(new MeshInstance3D { Mesh = im, MaterialOverride = _boltMat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, ExtraCullMargin = 14f }, pos);
        var tw = m.CreateTween();
        tw.TweenInterval(.04f); tw.TweenCallback(Callable.From(() => m.Visible = false));
        tw.TweenInterval(.015f); tw.TweenCallback(Callable.From(() => m.Visible = true));
        tw.TweenInterval(.03f); tw.TweenCallback(Callable.From(() => m.Visible = false));
        tw.TweenInterval(.01f); tw.TweenCallback(Callable.From(() => m.Visible = true));
        tw.TweenInterval(.025f); tw.TweenCallback(Callable.From(() => { if (GodotObject.IsInstanceValid(m)) m.QueueFree(); _strikes = Mathf.Max(0, _strikes - 1); }));
        Flash(pos + Vector3.Up * .8f, new Color(.75f, .65f, 1f), 6f, 12f, .1f);
        ScorchDecal(pos, radius * .6f);
        Sparks(pos + Vector3.Up * .1f, Ramp((0, Colors.White), (.4f, new Color(.7f, .6f, 1f)), (1, new Color(.4f, .3f, 1f, 0))), 16, 8f, .4f, .3f, -8f, true, 90f, Vector3.Up, .1f, "spark");
    }
    static void Bolt(ImmediateMesh im, List<Vector3> pts, float w, Color outer, Color core)
    {
        // crossed pair of ribbons per segment so the bolt reads from any side; wide violet halo plus a thin white core
        for (int pass = 0; pass < 2; pass++)
        {
            float hw = pass == 0 ? w : w * .35f; var col = pass == 0 ? new Color(outer, outer.A * .55f) : core;
            im.SurfaceBegin(Mesh.PrimitiveType.Triangles);
            for (int i = 0; i + 1 < pts.Count; i++)
                foreach (var off in new[] { Vector3.Right * hw, Vector3.Back * hw })
                {
                    Vector3 a = pts[i], b = pts[i + 1];
                    im.SurfaceSetColor(col); im.SurfaceAddVertex(a - off); im.SurfaceSetColor(col); im.SurfaceAddVertex(a + off); im.SurfaceSetColor(col); im.SurfaceAddVertex(b + off);
                    im.SurfaceSetColor(col); im.SurfaceAddVertex(a - off); im.SurfaceSetColor(col); im.SurfaceAddVertex(b + off); im.SurfaceSetColor(col); im.SurfaceAddVertex(b - off);
                }
            im.SurfaceEnd();
        }
    }

    /// <summary>Healing: a rising pillar of green-gold light with motes spiralling up.</summary>
    public static void HealPillar(Node3D follow)
    {
        var pos = follow.GlobalPosition;
        Flash(pos + Vector3.Up * 1.5f, new Color(.6f, 1f, .5f), 2.2f, 7f, .6f);
        // rays of green-gold light rising round the hero (was two glowing open cylinders, which read as a bottle over the hero)
        SpellStyles.Rays(Vector3.Up * .05f, new Color(1f, 1f, .8f), new Color(.45f, 1f, .5f), .7f, 3.2f, .9f, .6f, 9, follow);
        Ring(pos + Vector3.Up * .1f, 2.2f, new Color(1f, .9f, .45f), .6f);
        Sparks(pos + Vector3.Up * .3f, Ramp((0, new Color(1, 1, .7f)), (.5f, new Color(.5f, 1f, .5f)), (1, new Color(.4f, 1f, .4f, 0))), 30, 4f, 1.2f, .26f, 2.5f, true, 25f, Vector3.Up, .8f, "toy_heal");   // chunky crosses and leaves floating up
    }

    /// <summary>A column of light striking down at a point (Smite), with a ground ring.</summary>
    public static void HealPillarAt(Vector3 pos, Color c, float radius)
    {
        Flash(pos + Vector3.Up * 2f, c, 5f, radius * 4, .5f);
        // a burst of light rays (was a 9 m tapered glowing cylinder: a giant bottle; also the duel potion's heal)
        SpellStyles.Rays(pos, c.Lerp(Colors.White, .7f), c, Mathf.Max(.5f, radius * .5f), 6f, .6f, .2f, 10);
        Ring(pos + Vector3.Up * .1f, radius, c, .4f);
        Sparks(pos + Vector3.Up * .3f, Ramp((0, Colors.White), (1, new Color(c, 0))), 30, 6f, .6f, .3f, -2f, true, 180f, null, .1f, "toy_star");
        GroundMark(pos, "circle", radius * 2.2f, new Color(c, .8f), .3f, .8f, true);
    }

    /// <summary>Jagged lightning between two points (core and glow), re-forking a few times before it fades.</summary>
    public static void Lightning(Vector3 a, Vector3 b, Color c, float time = .25f)
    {
        var bolt = new LightningBolt { A = a, B = b, Col = c, Life = time }; Game.Root?.AddChild(bolt);
        Flash(b, c, 3f, 6f, time); Sparks(b, Ramp((0, Colors.White), (1, new Color(c, 0))), 12, 6f, .3f, .45f, -3f, true, 180f, null, .1f, "spark");
        if (time >= .2f) StormStrike(b);   // sky bolt + scorch at the impact point (beams/short zaps skip it)
    }
}

/// <summary>Ribbon of light that follows a blade (base and tip markers) while Emit is on, fading over Life seconds.</summary>
public partial class SwordTrail : MeshInstance3D
{
    public Node3D? Base, Tip; public bool Emit; public Color Col = new(.6f, .9f, 1f); public float Life = .22f;
    readonly List<(Vector3 a, Vector3 b, float t)> _pts = new(); readonly ImmediateMesh _im = new(); float _now;
    static ShaderMaterial? _mat; static StandardMaterial3D? _sparkMat; static QuadMesh? _sparkMesh;
    CpuParticles3D? _sparks; Vector3 _lastTip; bool _hasTip;
    static Vector3 Cr(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t) { float t2 = t * t, t3 = t2 * t; return .5f * (2f * p1 + (p2 - p0) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (3f * p1 - p0 - 3f * p2 + p3) * t3); }
    public override void _Ready()
    {
        Mesh = _im; TopLevel = true; GlobalTransform = Transform3D.Identity; CastShadow = ShadowCastingSetting.Off;
        // one shared material for every trail; the element tint rides in vertex colour
        _mat ??= new ShaderMaterial { Shader = GD.Load<Shader>("res://assets/shaders/sword_trail.gdshader") };
        MaterialOverride = _mat;
        _sparkMat ??= new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add, VertexColorUseAsAlbedo = true, BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        _sparkMesh ??= new QuadMesh { Size = new Vector2(.045f, .045f), Material = _sparkMat };
        _sparks = new CpuParticles3D
        {
            Emitting = false, Amount = 20, Lifetime = .35, Mesh = _sparkMesh, TopLevel = true, LocalCoords = false,
            Direction = Vector3.Up, Spread = 70f, InitialVelocityMin = .8f, InitialVelocityMax = 3f, Gravity = new Vector3(0, -7f, 0),
            ScaleAmountMin = .5f, ScaleAmountMax = 1.4f, CastShadow = ShadowCastingSetting.Off,
            ColorRamp = new Gradient { Colors = new[] { new Color(1f, .95f, .8f, 1f), new Color(1f, .6f, .25f, .8f), new Color(.4f, .2f, .1f, 0f) }, Offsets = new[] { 0f, .35f, 1f } },
        };
        AddChild(_sparks);
    }
    public override void _EnterTree() => RenderingServer.FramePreDraw += Draw;
    public override void _ExitTree() => RenderingServer.FramePreDraw -= Draw;
    float _dt;
    public override void _Process(double delta) { _dt = (float)delta; _now += _dt; }
    /// <summary>Sampled just before the frame is drawn, when the skeleton (and every pose layer on it) has placed the blade for this frame:
    /// sampled in _Process the ribbon's newest edge was the last frame's blade, a whole frame behind (far off the sword in a fast swing).</summary>
    void Draw()
    {
        if (!IsInsideTree()) return;
        using var _prof = Prof.Scope(Prof.Vfx);   // frame profiler (Prof.cs)
        float dt = _dt;
        if (Emit && Base != null && Tip != null && IsInstanceValid(Base) && IsInstanceValid(Tip)) { var bp = Base.GlobalPosition; var tp = Tip.GlobalPosition; if (_pts.Count == 0 || _pts[^1].t < _now || _pts[^1].b != tp) { if (_pts.Count > 0 && _pts[^1].t >= _now) _pts.RemoveAt(_pts.Count - 1); _pts.Add((bp, tp, _now)); } }
        while (_pts.Count > 0 && _now - _pts[0].t > Life) _pts.RemoveAt(0);
        // sparks only on fast swings, at the blade tip
        if (_sparks != null)
        {
            bool fast = false;
            if (Emit && Tip != null && IsInstanceValid(Tip))
            {
                var tp = Tip.GlobalPosition;
                fast = _hasTip && dt > 0f && tp.DistanceTo(_lastTip) / dt > 8f; _lastTip = tp; _hasTip = true; _sparks.GlobalPosition = tp;
            }
            else _hasTip = false;
            _sparks.Emitting = fast;
        }
        _im.ClearSurfaces(); if (_pts.Count < 2) return;
        var edgeCol = Col.Lerp(Colors.White, .35f);
        _im.SurfaceBegin(Mesh.PrimitiveType.TriangleStrip);
        // one sample a frame is far apart in a fast swing: straight lines between them made hooks, triangles and crossed corners.
        // Catmull-Rom through the samples (base and tip each), 6 steps a gap, so the ribbon follows the blade's arc.
        int n = _pts.Count;
        for (int i = 0; i < n - 1; i++)
        {
            var p0 = _pts[Mathf.Max(0, i - 1)]; var p1 = _pts[i]; var p2 = _pts[i + 1]; var p3 = _pts[Mathf.Min(n - 1, i + 2)];
            int steps = i == n - 2 ? 6 : 5;
            for (int k = 0; k <= steps; k++)
            {
                if (k == steps && i < n - 2) break;
                float s = k / 6f;
                var a = Cr(p0.a, p1.a, p2.a, p3.a, s); var b = Cr(p0.b, p1.b, p2.b, p3.b, s);
                // keep the ribbon the blade's own length (a curve through far samples can bulge past the tip)
                float len = Mathf.Lerp(p1.b.DistanceTo(p1.a), p2.b.DistanceTo(p2.a), s); var d = b - a; if (d.LengthSquared() > 1e-6f) b = a + d.Normalized() * len;
                float t = Mathf.Lerp(p1.t, p2.t, s), age = Mathf.Clamp((_now - t) / Life, 0f, 1f);
                _im.SurfaceSetColor(new Color(edgeCol, 1f)); _im.SurfaceSetUV(new Vector2(age, 0f)); _im.SurfaceAddVertex(a);
                _im.SurfaceSetColor(new Color(edgeCol, 1f)); _im.SurfaceSetUV(new Vector2(age, 1f)); _im.SurfaceAddVertex(b + (b - a) * .04f);
            }
        }
        _im.SurfaceEnd();
    }
}

/// <summary>Camera-facing jagged bolt; re-randomises its path every 50 ms, then fades.</summary>
public partial class LightningBolt : MeshInstance3D
{
    public Vector3 A, B; public Color Col; public float Life = .25f;
    readonly ImmediateMesh _im = new(); float _t, _next; readonly RandomNumberGenerator _rg = new();
    public override void _Ready()
    {
        Mesh = _im; TopLevel = true; GlobalTransform = Transform3D.Identity; CastShadow = ShadowCastingSetting.Off;
        MaterialOverride = MatCache.Get("vfx.bolt", () => new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add, VertexColorUseAsAlbedo = true, CullMode = BaseMaterial3D.CullModeEnum.Disabled });   // shared (MatCache): the fade is in the vertex colours
        Build();
    }
    public override void _Process(double delta)
    {
        using var _prof = Prof.Scope(Prof.Vfx);
        _t += (float)delta; if (_t > Life) { QueueFree(); return; }
        if (_t > _next) Build();
    }
    void Build()
    {
        _next = _t + .05f; float fade = 1f - _t / Life;
        var cam = GetViewport()?.GetCamera3D(); var eye = cam?.GlobalPosition ?? A + Vector3.Up * 5;
        var d = B - A; float len = d.Length(); if (len < .05f) return; int n = Mathf.Clamp((int)(len / .55f), 3, 40);
        var pts = new Vector3[n + 1]; var side0 = d.Cross(Vector3.Up).Normalized(); if (side0 == Vector3.Zero) side0 = Vector3.Right; var up0 = side0.Cross(d / len);
        for (int i = 0; i <= n; i++)
        {
            float f = i / (float)n, env = Mathf.Sin(f * Mathf.Pi);
            pts[i] = A + d * f + (side0 * _rg.RandfRange(-1, 1) + up0 * _rg.RandfRange(-1, 1)) * .45f * env;
        }
        _im.ClearSurfaces();
        foreach (var (w, a) in new[] { (.32f, .35f), (.07f, 1f) })
        {
            _im.SurfaceBegin(Mesh.PrimitiveType.TriangleStrip);
            for (int i = 0; i <= n; i++)
            {
                var dir = (pts[Mathf.Min(i + 1, n)] - pts[Mathf.Max(i - 1, 0)]).Normalized(); var side = dir.Cross(eye - pts[i]).Normalized() * w;
                var c = a > .5f ? new Color(Colors.White.Lerp(Col, .2f), a * fade) : new Color(Col, a * fade);
                _im.SurfaceSetColor(c); _im.SurfaceAddVertex(pts[i] - side); _im.SurfaceSetColor(c); _im.SurfaceAddVertex(pts[i] + side);
            }
            _im.SurfaceEnd();
        }
    }
}
