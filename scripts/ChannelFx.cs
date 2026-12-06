using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// The look of spell channelling (the rules, levitation, network and terrain blasts live in PlayerChannel / SpellChannel / ChannelBlast / NetChannel,
/// which call this): energy motes, streaks and arcs drawn in to the caster, the hero's pulsing rim glow and chest light, procedurally drawn magic
/// circles (under, around and over the caster; under and over the target, with a pillar between at high tiers) that grow and gain layers each tier,
/// the made-up script (RuneScript.cs) writing itself stroke by stroke in the air in front of the caster and lingering after the release,
/// impact frames (ImpactFrame.cs), camera shake and pad rumble by distance from the local camera, and sounds.
/// One state per caster (by instance id), ticked by one driver node under Game.Root; a caster that disappears ends its state. Every machine plays
/// this for every caster it hears about, which is why shake and impact frames scale by distance. Numbers: data/channel_fx.json.
/// </summary>
public static partial class ChannelFx
{
    // ------------------------------------------------------------------ data/channel_fx.json
    static bool _loaded;
    static float ChestY = 1.15f, HeadY = 1.9f, WaistY = .85f;
    static float GR = 4.5f, GLife = .9f, MoteSize = .16f, StreakLen = .6f, SpMin = .7f, SpMax = 1.9f, Swirl = 1.5f, ArcEvery = .07f, ArcW = .035f;
    static int Motes = 40, Streaks = 24, Dense = 28, ArcTier = 1, Arcs = 3; static string MoteSet = "light";
    static float LightE = 3.5f, LightR = 6f, RimAmt = 1.4f, RimPow = 2.2f, PulseHz = 2.2f;
    static float CGround = 1.7f, CWaist = .95f, CHead = .6f, CTarget = 2.6f, CSky = 2.2f, SkyH = 7f, Spin = .6f, CAlpha = .85f, Grow = .45f, TierGrow = .18f, PillarA = .22f, RelTime = .6f, RelScale = 1.8f, CanTime = .35f;
    static int PillarTier = 2, Shards = 14;
    static float SDist = 1.35f, SH = .45f, Em = .14f, SMaxW = 1.9f, LineGap = 1.6f, SW = .075f, WSpeed = 10f, Hot = 1.2f, Linger = 3.5f, Drift = .18f, SAlpha = .9f, Flicker = .12f;
    static int MaxLines = 4; static float[] LineAt = { 0f, .18f, .42f, .7f }; static bool RimGlyphs = true;
    static float ShRange = 40f, ShTier = .08f, ShRel = .45f, ShImp = .7f, HitStopT = .06f, FrTier = .3f, FrRel = 1f, FrImp = 1f; static bool RumbleOn = true;
    static string SBegin = "portal", SHum = "shift", SCancel = "wand_fizzle", SImpact = "thunder"; static string[] STier = { "zap", "ice", "heal" };
    static float SRange = 45f, SVol = .8f, HumEvery = 1.6f, VigMax = .5f, FarDist = 70f, Stale = 1.5f;
    static int MaxCasters = 8;
    static readonly Dictionary<string, string> SRel = new() { ["fire"] = "fire", ["frost"] = "ice", ["lightning"] = "zap", ["holy"] = "heal", ["shadow"] = "roar", ["poison"] = "orb_hit", ["physical"] = "hit", ["default"] = "zap" };

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        try
        {
            using var doc = JsonUtil.Load("res://data/channel_fx.json"); var r = doc.RootElement;
            static float F(JsonElement e, string k, float d) => JsonUtil.F(e, k, d);
            static int I(JsonElement e, string k, int d) => (int)JsonUtil.F(e, k, d);
            static bool B(JsonElement e, string k, bool d) => e.TryGetProperty(k, out var v) ? v.ValueKind == JsonValueKind.True || (v.ValueKind != JsonValueKind.False && d) : d;
            if (r.TryGetProperty("body", out var b)) { ChestY = F(b, "chestY", ChestY); HeadY = F(b, "headY", HeadY); WaistY = F(b, "waistY", WaistY); }
            if (r.TryGetProperty("gather", out var g))
            {
                GR = F(g, "radius", GR); GLife = F(g, "life", GLife); MoteSize = F(g, "moteSize", MoteSize); StreakLen = F(g, "streakLen", StreakLen); SpMin = F(g, "speedMin", SpMin); SpMax = F(g, "speedMax", SpMax);
                Swirl = F(g, "swirl", Swirl); Motes = I(g, "motes", Motes); Streaks = I(g, "streaks", Streaks); Dense = I(g, "dense", Dense); MoteSet = JsonUtil.S(g, "moteSet", MoteSet);
                ArcTier = I(g, "arcsFromTier", ArcTier); Arcs = I(g, "arcs", Arcs); ArcEvery = F(g, "arcEvery", ArcEvery); ArcW = F(g, "arcWidth", ArcW);
            }
            if (r.TryGetProperty("glow", out var gl)) { LightE = F(gl, "light", LightE); LightR = F(gl, "range", LightR); RimAmt = F(gl, "rim", RimAmt); RimPow = F(gl, "rimPower", RimPow); PulseHz = F(gl, "pulseHz", PulseHz); }
            if (r.TryGetProperty("circles", out var c))
            {
                CGround = F(c, "ground", CGround); CWaist = F(c, "waist", CWaist); CHead = F(c, "head", CHead); CTarget = F(c, "target", CTarget); CSky = F(c, "sky", CSky); SkyH = F(c, "skyHeight", SkyH);
                Spin = F(c, "spin", Spin); CAlpha = F(c, "alpha", CAlpha); Grow = F(c, "grow", Grow); TierGrow = F(c, "tierGrow", TierGrow); PillarTier = I(c, "pillarFromTier", PillarTier); PillarA = F(c, "pillarAlpha", PillarA);
                RelTime = F(c, "releaseTime", RelTime); RelScale = F(c, "releaseScale", RelScale); CanTime = F(c, "cancelTime", CanTime); Shards = I(c, "shards", Shards);
            }
            if (r.TryGetProperty("script", out var s))
            {
                SDist = F(s, "distance", SDist); SH = F(s, "height", SH); Em = F(s, "em", Em); SMaxW = F(s, "maxWidth", SMaxW); LineGap = F(s, "lineGap", LineGap); SW = F(s, "width", SW);
                WSpeed = F(s, "writeSpeed", WSpeed); Hot = F(s, "hot", Hot); Linger = F(s, "linger", Linger); Drift = F(s, "drift", Drift); SAlpha = F(s, "alpha", SAlpha); Flicker = F(s, "flicker", Flicker);
                MaxLines = I(s, "maxLines", MaxLines); RimGlyphs = B(s, "rimGlyphs", RimGlyphs);
                if (s.TryGetProperty("lineAt", out var la) && la.ValueKind == JsonValueKind.Array) { var l = new List<float>(); foreach (var x in la.EnumerateArray()) if (x.ValueKind == JsonValueKind.Number) l.Add(x.GetSingle()); if (l.Count > 0) LineAt = l.ToArray(); }
            }
            if (r.TryGetProperty("shake", out var sh))
            {
                ShRange = F(sh, "range", ShRange); ShTier = F(sh, "tier", ShTier); ShRel = F(sh, "release", ShRel); ShImp = F(sh, "impact", ShImp); HitStopT = F(sh, "hitStop", HitStopT);
                FrTier = F(sh, "frameTier", FrTier); FrRel = F(sh, "frameRelease", FrRel); FrImp = F(sh, "frameImpact", FrImp); RumbleOn = B(sh, "rumble", RumbleOn);
            }
            if (r.TryGetProperty("sound", out var so))
            {
                SBegin = JsonUtil.S(so, "begin", SBegin); SHum = JsonUtil.S(so, "hum", SHum); SCancel = JsonUtil.S(so, "cancel", SCancel); SImpact = JsonUtil.S(so, "impact", SImpact);
                SRange = F(so, "range", SRange); SVol = F(so, "volume", SVol); HumEvery = F(so, "humEvery", HumEvery);
                if (so.TryGetProperty("tier", out var t) && t.ValueKind == JsonValueKind.Array) { var l = new List<string>(); foreach (var x in t.EnumerateArray()) l.Add(x.GetString() ?? ""); if (l.Count > 0) STier = l.ToArray(); }
                if (so.TryGetProperty("release", out var rl) && rl.ValueKind == JsonValueKind.Object) foreach (var p in rl.EnumerateObject()) if (!p.Name.StartsWith("_")) SRel[p.Name] = p.Value.GetString() ?? "";
            }
            if (r.TryGetProperty("vignette", out var v)) VigMax = F(v, "max", VigMax);
            if (r.TryGetProperty("perf", out var pf)) { MaxCasters = I(pf, "maxCasters", MaxCasters); FarDist = F(pf, "farDist", FarDist); Stale = F(pf, "staleCancel", Stale); }
        }
        catch (Exception e) { GD.PushError("data/channel_fx.json: " + e.Message); }
    }

    // ------------------------------------------------------------------ state
    sealed class Layer { public MeshInstance3D M = null!; public float Spin, Show, Ang; public int Tier; }
    /// <summary>One magic circle: stacked ring layers (unit radius, XZ plane) sharing one additive material; Base is its size in metres.</summary>
    sealed class Circle
    {
        public Node3D Node = new(); public StandardMaterial3D Mat = null!; public readonly List<Layer> L = new(); public float Base = 1f, Dir = 1f, Fade = 1f;
        public Circle(Node parent, string skill, string type, string[] layers, float dir)
        {
            Dir = dir; parent.AddChild(Node);
            Mat = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add, VertexColorUseAsAlbedo = true, CullMode = BaseMaterial3D.CullModeEnum.Disabled, AlbedoColor = new Color(1, 1, 1, 0) };
            float sp = 1f;
            foreach (var n in layers)
            {
                var m = new MeshInstance3D { Mesh = LayerMesh(n, skill, type), MaterialOverride = Mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Visible = false };
                Node.AddChild(m); L.Add(new Layer { M = m, Tier = TierOf(n), Spin = sp * SpinOf(n) }); sp = -sp;   // neighbours turn opposite ways
            }
        }
        /// <summary>Layers fade/scale in when the tier reaches theirs, and turn.</summary>
        public void Tick(float dt, int tier, float spin)
        {
            foreach (var l in L)
            {
                l.Show = Mathf.MoveToward(l.Show, tier >= l.Tier ? 1f : 0f, dt * 2.5f); l.Ang += l.Spin * spin * Dir * dt;
                bool vis = l.Show > .01f; if (l.M.Visible != vis) l.M.Visible = vis; if (!vis) continue;
                float k = l.Show >= 1f ? 1f : 1f + 2.70158f * Mathf.Pow(l.Show - 1f, 3) + 1.70158f * Mathf.Pow(l.Show - 1f, 2);   // ease out back: a little overshoot as it snaps in
                l.M.Transform = new Transform3D(new Basis(Vector3.Up, l.Ang).Scaled(Vector3.One * Mathf.Max(.001f, k)), Vector3.Zero);
            }
        }
        public void Set(Color col, float a) => Mat.AlbedoColor = new Color(col.R, col.G, col.B, Mathf.Clamp(a, 0f, 1f));
    }
    /// <summary>The rune script in front of the caster: lines written stroke by stroke into an ImmediateMesh.</summary>
    sealed class Writer
    {
        public MeshInstance3D Node = null!; public ImmediateMesh Im = new(); public StandardMaterial3D Mat = null!;
        public readonly List<RuneScript.Laid> Lines = new(); public readonly List<float> Ink = new();
        public string Skill = "", Type = ""; public Color Col; public float Speed = 1f; bool _dirty;
        public void AddLine() { if (Lines.Count >= Math.Max(1, MaxLines)) return; Lines.Add(RuneScript.Lay(RuneScript.Line(Skill, Type, Lines.Count))); Ink.Add(0f); _dirty = true; }
        /// <summary>Advances the pen on the first unfinished line (later lines wait their turn; a backlog writes faster) and redraws if anything changed.</summary>
        public void Tick(float dt)
        {
            for (int i = 0; i < Lines.Count; i++)
            {
                if (Ink[i] >= Lines[i].Length) continue;
                int queued = Lines.Count - i;
                Ink[i] = Mathf.Min(Lines[i].Length, Ink[i] + dt * WSpeed * Speed * (1f + .6f * (queued - 1))); _dirty = true; break;
            }
            if (_dirty) { Rebuild(); _dirty = false; }
        }
        public bool Done { get { for (int i = 0; i < Lines.Count; i++) if (Ink[i] < Lines[i].Length) return false; return true; } }
        static readonly InkMesh _m = new(); static readonly List<Vector3> _p = new(); static readonly List<Color> _c = new();
        void Rebuild()
        {
            _m.Clear(); var white = Colors.White;
            for (int i = 0; i < Lines.Count; i++)
            {
                var ln = Lines[i]; float ink = Ink[i]; if (ink <= 0) continue;
                float em = Em * Mathf.Min(1f, SMaxW / Mathf.Max(.01f, ln.Width * Em)), y0 = -i * LineGap * Em, x0 = -ln.Width * .5f;
                Vector3 P(Vector2 q) => new((q.X + x0) * em, q.Y * em + y0, 0);
                Vector3 tip = Vector3.Zero; bool writing = ink < ln.Length;
                for (int j = 0; j < ln.Strokes.Count; j++)
                {
                    float st = ln.Start[j]; if (st >= ink) break;
                    var pts = ln.Strokes[j]; _p.Clear(); _c.Clear(); float s = st;
                    for (int k = 0; k < pts.Length; k++)
                    {
                        if (k > 0)
                        {
                            float seg = pts[k].DistanceTo(pts[k - 1]);
                            if (s + seg > ink) { var e = pts[k - 1].Lerp(pts[k], (ink - s) / Mathf.Max(1e-5f, seg)); _p.Add(P(e)); _c.Add(Heat(ink, ink)); tip = P(e); break; }
                            s += seg;
                        }
                        _p.Add(P(pts[k])); _c.Add(Heat(ink, s)); tip = P(pts[k]);
                    }
                    if (_p.Count == 1) { _p.Add(_p[0] + new Vector3(.004f, 0, 0)); _c.Add(_c[0]); }   // a dot just begun
                    _m.Strip(_p, _p.Count, Vector3.Back, SW * em, white, false, _c);
                }
                if (writing) { var h = new Vector3(0, .05f, 0); _m.Seg(tip - new Vector3(.05f, 0, 0), tip + new Vector3(.05f, 0, 0), h * .2f, h * .2f, white, white); _m.Seg(tip - h, tip + h, new Vector3(.01f, 0, 0), new Vector3(.01f, 0, 0), white, white); }   // the pen's spark
            }
            _m.To(Im);
        }
        // fresh ink is white-hot and cools to the spell colour
        Color Heat(float ink, float s) { float h = Mathf.Clamp(1f - (ink - s) / Mathf.Max(.01f, Hot), 0f, 1f); var c = Col.Lerp(Colors.White, h * .85f); c.A = 1f; return c; }
    }
    sealed class St
    {
        public Node3D Caster = null!; public ulong Id; public string Skill = "", Type = ""; public Color Col; public bool Local;
        public float Frac, Shown, T, Since, Flash, ArcT, HumT, EndT, EndDur, Power; public int Tier, Phase;   // phase 0 channelling, 1 released, 2 cancelled
        public Vector3 Target, Aim = Vector3.Forward, Pos; public bool HasTarget; public float GroundY;
        public Node3D Root = null!; public OmniLight3D Light = null!; public CpuParticles3D Motes = null!, Streaks = null!, Dense = null!;
        public MeshInstance3D ArcNode = null!; public ImmediateMesh ArcMesh = new();
        public Circle Ground = null!, Waist = null!, Head = null!; public Circle? TGround, TSky; public MeshInstance3D? Pillar; public StandardMaterial3D? PillarMat;
        public Writer Script = null!;
        public ShaderMaterial Rim = null!; public readonly List<(GeometryInstance3D g, Material? prev)> Over = new(); public bool Glowing;
        public IEnumerable<Circle> Circles() { yield return Ground; yield return Waist; yield return Head; if (TGround != null) yield return TGround; if (TSky != null) yield return TSky; }
    }
    static readonly Dictionary<ulong, St> _act = new();
    static readonly List<St> _end = new(), _tmp = new();
    static Driver? _drv;

    /// <summary>Ticks every state once per frame; freed with the scene, which drops every state (their nodes went with it).</summary>
    sealed partial class Driver : Node
    {
        public override void _Process(double delta) { using var _prof = Prof.Scope(Prof.ChannelFx); Tick((float)Mathf.Min(delta, .1)); }
        public override void _ExitTree() { if (_drv == this) { _act.Clear(); _end.Clear(); _drv = null; } }
    }
    static bool Ready()
    {
        var root = Game.Root; if (root == null || !GodotObject.IsInstanceValid(root) || !root.IsInsideTree()) return false;
        if (_drv == null || !GodotObject.IsInstanceValid(_drv)) { _act.Clear(); _end.Clear(); _drv = new Driver { Name = "ChannelFx" }; root.AddChild(_drv); }
        Load(); return true;
    }

    // ------------------------------------------------------------------ public API
    /// <summary>A channel started: builds the circles, the gatherers, the light, the glow and the first line of script for this caster.</summary>
    public static void Begin(Node3D caster, string skillId, string type, Color col, bool local)
    {
        if (!Ready() || caster == null || !GodotObject.IsInstanceValid(caster)) return;
        ulong id = caster.GetInstanceId();
        if (_act.TryGetValue(id, out var old)) End(old, 2, 0f);
        if (_act.Count >= Math.Max(1, MaxCasters)) return;   // a crowd of casters: the extra ones go without (the rules still run)
        col.A = 1f;
        var s = new St { Caster = caster, Id = id, Skill = skillId ?? "", Type = type ?? "arcane", Col = col, Local = local, Pos = BodyPos(caster), GroundY = caster.GlobalPosition.Y };
        s.Aim = Flat(FacingOf(caster), Vector3.Forward);
        s.Root = new Node3D { Name = "Channel_" + id, TopLevel = true }; Game.Root!.AddChild(s.Root); s.Root.GlobalTransform = Transform3D.Identity;
        var chest = s.Pos + Vector3.Up * ChestY;
        s.Light = new OmniLight3D { LightColor = col, LightEnergy = 0f, OmniRange = LightR * .5f, ShadowEnabled = false }; s.Root.AddChild(s.Light); s.Light.GlobalPosition = chest;
        s.Motes = Gatherer(s.Root, col, Motes, MoteMesh(), GLife, GR, false);
        s.Streaks = Gatherer(s.Root, col, Streaks, StreakMesh(), GLife * .8f, GR * .85f, true);
        s.Dense = Gatherer(s.Root, col, Dense, MoteMesh(), GLife * .6f, GR * .55f, false);
        s.Motes.Emitting = true;
        s.ArcNode = new MeshInstance3D { Mesh = s.ArcMesh, MaterialOverride = AddMat(), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off }; s.Root.AddChild(s.ArcNode);
        string[] full = { "ring", "glyphs", "star", "inner", "outer" };
        s.Ground = new Circle(s.Root, s.Skill, s.Type, RimGlyphs ? full : new[] { "ring", "star", "inner", "outer" }, 1f);
        s.Waist = new Circle(s.Root, s.Skill, s.Type, new[] { "ring", "glyphs" }, -1f);
        s.Head = new Circle(s.Root, s.Skill, s.Type, new[] { "ring", "star" }, 1f);
        s.Script = new Writer { Skill = s.Skill, Type = s.Type, Col = col };
        s.Script.Mat = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add, VertexColorUseAsAlbedo = true, CullMode = BaseMaterial3D.CullModeEnum.Disabled, AlbedoColor = new Color(1, 1, 1, SAlpha) };
        s.Script.Node = new MeshInstance3D { Mesh = s.Script.Im, MaterialOverride = s.Script.Mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off }; s.Root.AddChild(s.Script.Node);
        s.Script.AddLine();
        _rimShader ??= new Shader { Code = RimCode };
        s.Rim = new ShaderMaterial { Shader = _rimShader }; s.Rim.SetShaderParameter("col", col); s.Rim.SetShaderParameter("power", RimPow); s.Rim.SetShaderParameter("amount", 0f);
        GlowOn(s);
        _act[id] = s;
        Place(s, 0f);
        Sound(SBegin, s.Pos, .7f, 1f);
        Vfx.Sparks(chest, Vfx.Ramp((0f, Colors.White), (.3f, col), (1f, new Color(col, 0f))), 10, 2.5f, .5f, .3f, 0f, true, 180f, null, .2f, "magic");
    }

    /// <summary>Every frame while channelling: frac 0..1 of the full channel, tier 0..3, where the spell will land.</summary>
    public static void Progress(Node3D caster, float frac, int tier, Vector3 target, bool hasTarget)
    {
        if (caster == null || !GodotObject.IsInstanceValid(caster) || !_act.TryGetValue(caster.GetInstanceId(), out var s)) return;
        s.Frac = Mathf.Clamp(frac, 0f, 1f); s.Tier = Mathf.Clamp(tier, 0, 3); s.Target = target; s.HasTarget = hasTarget; s.Since = 0f;
    }

    /// <summary>A new tier (1, 2 or 3 = full): a burst at the chest, the circles flare, a new line of script, a small impact frame and a shake.</summary>
    public static void TierUp(Node3D caster, int tier)
    {
        if (caster == null || !GodotObject.IsInstanceValid(caster) || !_act.TryGetValue(caster.GetInstanceId(), out var s)) return;
        s.Tier = Mathf.Max(s.Tier, Mathf.Clamp(tier, 0, 3)); s.Flash = 1f; s.Since = 0f; s.Script.AddLine();
        var chest = s.Pos + Vector3.Up * ChestY; float k = tier / 3f;
        Vfx.Sparks(chest, Vfx.Ramp((0f, Colors.White), (.25f, s.Col), (1f, new Color(s.Col, 0f))), 14 + 8 * tier, 5f + 2f * tier, .55f, .3f, 0f, true, 180f, null, .3f, "star");
        Ring(new Vector3(s.Pos.X, s.GroundY + .1f, s.Pos.Z), CGround * (1.4f + .5f * tier), s.Col, .5f);
        Vfx.Flash(chest, s.Col, 2f + 2f * tier, LightR, .35f);
        float near = Near(chest);
        ImpactFrame.Play(chest, FrTier * (.5f + .5f * k) * near);
        Shake(ShTier * (1f + tier * .5f) * near);
        if (s.Local) Rumble(.3f + .1f * tier, .15f * tier, .12f);
        if (STier.Length > 0) Sound(STier[Mathf.Clamp(tier - 1, 0, STier.Length - 1)], chest, .8f, 1f + .06f * tier);
    }

    /// <summary>The spell went off: power 0..1 says how grand the finish is (circles flash, expand and shatter; impact frame; shake by distance). The script lingers then fades.</summary>
    public static void Release(Node3D caster, int tier, Vector3 target, bool hasTarget, float power)
    {
        if (caster == null || !GodotObject.IsInstanceValid(caster) || !_act.TryGetValue(caster.GetInstanceId(), out var s)) return;
        power = Mathf.Clamp(power, 0f, 1f); s.Tier = Mathf.Max(s.Tier, Mathf.Clamp(tier, 0, 3)); s.Target = target; s.HasTarget = hasTarget;
        var chest = s.Pos + Vector3.Up * ChestY; var focus = hasTarget ? target + Vector3.Up * .5f : chest;
        var ramp = Vfx.Ramp((0f, Colors.White), (.2f, s.Col), (1f, new Color(s.Col, 0f)));
        foreach (var c in s.Circles())
        {   // shards fly off each circle's rim
            if (!c.Node.Visible) continue;
            int n = Mathf.RoundToInt(Shards * (.3f + .7f * power)); if (n <= 0) continue;
            var p = Vfx.Sparks(c.Node.GlobalPosition, ramp, n, 4f + 6f * power, .6f + .3f * power, .28f, -3f, true, 90f, Vector3.Up, c.Base * .9f, "magic");
            p.EmissionShape = CpuParticles3D.EmissionShapeEnum.Ring; p.EmissionRingAxis = c.Node.GlobalBasis.Y.Normalized(); p.EmissionRingRadius = c.Base * .95f; p.EmissionRingInnerRadius = c.Base * .7f; p.EmissionRingHeight = .05f;
        }
        Vfx.Sparks(chest, ramp, 16 + Mathf.RoundToInt(30 * power), 5f + 5f * power, .6f, .3f, 0f, true, 180f, null, .3f, "star");
        if (hasTarget) { Vfx.Sparks(focus, ramp, 12 + Mathf.RoundToInt(28 * power), 4f + 6f * power, .7f, .35f, -4f, true, 180f, null, .5f, "magic"); Ring(target + Vector3.Up * .1f, CTarget * (1.2f + 1.3f * power), s.Col, .55f); }
        Ring(new Vector3(s.Pos.X, s.GroundY + .1f, s.Pos.Z), CGround * (1.2f + 1.3f * power), s.Col, .5f);
        Vfx.Flash(focus, s.Col, 3f + 6f * power, LightR * (1f + power), .45f);
        float near = Near(focus);
        if (power >= .15f) ImpactFrame.Play(focus, FrRel * power * near);
        Shake(ShRel * (.25f + .75f * power) * near);
        if (near > .3f) Rumble(.4f + .4f * power, .6f * power, .15f + .2f * power);
        if (s.Local && power >= .99f) Feel.HitStop(HitStopT);
        if (!SRel.TryGetValue(s.Type, out var snd) && !SRel.TryGetValue("default", out snd)) snd = "zap";
        Sound(snd, focus, .7f + .3f * power, 1.05f - .15f * power);
        if (power >= .99f) Sound("roar", focus, .45f, 1.4f);
        End(s, 1, power);
    }

    /// <summary>Failed or cancelled: a fizzle; the circles crack and everything fades out quickly.</summary>
    public static void Cancel(Node3D caster)
    {
        if (caster == null || !_act.TryGetValue(caster.GetInstanceId(), out var s)) return;
        End(s, 2, 0f);
    }

    /// <summary>A full-channel blast landed (terrain destruction): a shockwave ring, debris and dust, a flash, an impact frame and a shake for everyone near pos.</summary>
    public static void Impact(Vector3 pos, float radius, Color col)
    {
        if (!Ready()) return; col.A = 1f; radius = Mathf.Max(.5f, radius);
        Ring(pos + Vector3.Up * .15f, radius * 1.8f, col, .5f); Ring(pos + Vector3.Up * .3f, radius * 2.6f, Colors.White.Lerp(col, .5f), .8f);
        Vfx.Sparks(pos + Vector3.Up * .3f, Vfx.Ramp((0f, new Color(.55f, .45f, .35f)), (1f, new Color(.4f, .32f, .25f, 0f))), 26, 7f + radius, 1.1f, .35f, -16f, false, 60f, Vector3.Up, radius * .5f, "dirt");
        Vfx.Sparks(pos + Vector3.Up * .5f, Vfx.Ramp((0f, Colors.White), (.25f, col), (1f, new Color(col, 0f))), 30, 9f, .7f, .35f, -2f, true, 180f, null, radius * .3f, "star");
        Fx.Dust(pos, Mathf.Clamp(radius * .4f, .6f, 1.6f));
        Vfx.Flash(pos + Vector3.Up * 1.5f, col, 8f, radius * 4f, .5f);
        float near = Near(pos), big = Mathf.Clamp(radius / 4f, .6f, 1.4f);
        ImpactFrame.Play(pos, FrImp * near);
        Shake(ShImp * big * near);
        if (near > .2f) Rumble(.6f * near, .9f * near, .35f);
        Sound(SImpact, pos, 1f, .9f); Sound("roar", pos, .6f, .7f);
    }

    // ------------------------------------------------------------------ ticking
    static void Tick(float dt)
    {
        _tmp.Clear(); _tmp.AddRange(_act.Values);
        var cam = Cam();
        foreach (var s in _tmp)
        {
            if (!GodotObject.IsInstanceValid(s.Caster) || !s.Caster.IsInsideTree() || !GodotObject.IsInstanceValid(s.Root)) { End(s, 2, 0f); continue; }
            s.Since += dt; if (s.Since > Stale) { End(s, 2, 0f); continue; }   // nobody fed it: the caster's channel was lost without a Cancel
            s.T += dt; s.Pos = BodyPos(s.Caster); s.GroundY = s.Caster.GlobalPosition.Y;   // the levitation lifts only the model, so the body stays on the ground
            Place(s, dt);
            bool far = cam != null && cam.GlobalPosition.DistanceSquaredTo(s.Pos) > FarDist * FarDist;
            Channel(s, dt, far, cam);
        }
        for (int i = _end.Count - 1; i >= 0; i--)
        {
            var s = _end[i];
            if (!GodotObject.IsInstanceValid(s.Root)) { _end.RemoveAt(i); continue; }
            s.EndT += dt; s.T += dt;
            if (s.EndT >= s.EndDur) { GlowOff(s); s.Root.QueueFree(); _end.RemoveAt(i); continue; }
            Ending(s, dt);
        }
    }

    /// <summary>Moves everything to the caster (who may be levitating) and the target; the aim follows the target or the hero's facing.</summary>
    static void Place(St s, float dt)
    {
        var want = Flat(s.HasTarget ? s.Target - s.Pos : FacingOf(s.Caster), s.Aim);
        s.Aim = dt <= 0 ? want : Flat(s.Aim.Lerp(want, 1f - Mathf.Exp(-6f * dt)), want);
        float f = s.Shown, size = (Grow + (1f - Grow) * f) * (1f + TierGrow * s.Tier);
        var chest = s.Pos + Vector3.Up * ChestY;
        s.Ground.Base = CGround * size; s.Ground.Node.GlobalTransform = new Transform3D(Basis.Identity.Scaled(Vector3.One * s.Ground.Base), new Vector3(s.Pos.X, s.GroundY + .08f, s.Pos.Z));
        s.Waist.Base = CWaist * size; s.Waist.Node.GlobalTransform = new Transform3D(new Basis(new Vector3(1, 0, 0), .35f * Mathf.Sin(s.T * .9f)).Rotated(new Vector3(0, 0, 1), .25f * Mathf.Cos(s.T * .7f)).Scaled(Vector3.One * s.Waist.Base), s.Pos + Vector3.Up * WaistY);
        s.Head.Base = CHead * size; s.Head.Node.GlobalTransform = new Transform3D(Basis.Identity.Scaled(Vector3.One * s.Head.Base), s.Pos + Vector3.Up * (HeadY + .25f + .1f * Mathf.Sin(s.T * 1.3f)));
        if (s.HasTarget)
        {
            s.TGround ??= new Circle(s.Root, s.Skill, s.Type, new[] { "ring", "glyphs", "star", "inner", "outer" }, -1f);
            s.TSky ??= new Circle(s.Root, s.Skill, s.Type, new[] { "ring", "star", "inner", "outer" }, 1f);
            s.TGround.Base = CTarget * size; s.TGround.Node.GlobalTransform = new Transform3D(Basis.Identity.Scaled(Vector3.One * s.TGround.Base), s.Target + Vector3.Up * .1f);
            s.TSky.Base = CSky * size; s.TSky.Node.GlobalTransform = new Transform3D(Basis.Identity.Scaled(Vector3.One * s.TSky.Base), s.Target + Vector3.Up * SkyH);
            if (s.Pillar == null)
            {
                s.PillarMat = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add, CullMode = BaseMaterial3D.CullModeEnum.Disabled, AlbedoColor = new Color(s.Col, 0f), AlbedoTexture = PillarTex() };
                s.Pillar = new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 1f, BottomRadius = 1f, Height = 1f, RadialSegments = 24, Rings = 1, CapTop = false, CapBottom = false }, MaterialOverride = s.PillarMat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Visible = false };
                s.Root.AddChild(s.Pillar);
            }
            float pr = s.TGround.Base * .45f;
            s.Pillar.GlobalTransform = new Transform3D(new Basis(Vector3.Up, s.T * .8f).Scaled(new Vector3(pr, SkyH, pr)), s.Target + Vector3.Up * (SkyH * .5f));
        }
        foreach (var c in new[] { s.TGround, s.TSky }) if (c != null && c.Node.Visible != s.HasTarget) c.Node.Visible = s.HasTarget;
        // the script hangs in the air in front of the caster at about head height, facing back at them (and the camera behind them)
        var right = s.Aim.Cross(Vector3.Up).Normalized(); if (right.LengthSquared() < .5f) right = Vector3.Right;
        s.Script.Node.GlobalTransform = new Transform3D(new Basis(right, Vector3.Up, right.Cross(Vector3.Up)), chest + s.Aim * SDist + Vector3.Up * SH);
        s.Light.GlobalPosition = chest + s.Aim * .25f;
        foreach (var p in new[] { s.Motes, s.Streaks, s.Dense }) p.GlobalPosition = chest;
    }

    static void Channel(St s, float dt, bool far, Camera3D? cam)
    {
        s.Shown = Mathf.MoveToward(s.Shown, s.Frac, dt * 1.5f); s.Flash = Mathf.MoveToward(s.Flash, 0f, dt * 2.5f);
        float f = s.Shown, pulse = 1f + .25f * Mathf.Sin(s.T * Mathf.Tau * PulseHz * (1f + .3f * s.Tier));
        s.Light.LightEnergy = LightE * (.15f + .85f * f) * pulse + s.Flash * LightE; s.Light.OmniRange = LightR * (.5f + .5f * f);
        s.Rim.SetShaderParameter("amount", RimAmt * (.25f + .75f * f) * pulse + s.Flash);
        // energy: motes always, streaks from a quarter in or tier 1, the dense swarm from tier 2; all faster as it fills
        Want(s.Motes, !far); Want(s.Streaks, !far && (s.Tier >= 1 || f > .25f)); Want(s.Dense, !far && s.Tier >= 2);
        float sp = Mathf.Lerp(SpMin, SpMax, f); s.Motes.SpeedScale = sp; s.Streaks.SpeedScale = sp; s.Dense.SpeedScale = sp;
        if (!far && s.Tier >= ArcTier && Arcs > 0) { s.ArcT -= dt; if (s.ArcT <= 0) { s.ArcT = ArcEvery; DrawArcs(s, cam); } }
        else if (s.ArcMesh.GetSurfaceCount() > 0) s.ArcMesh.ClearSurfaces();
        float spin = Spin * (1f + 1.5f * f + .3f * s.Tier), a = CAlpha * (.35f + .65f * f) + s.Flash * .6f;
        foreach (var c in s.Circles()) { c.Tick(dt, s.Tier, spin); c.Set(s.Col, a); }
        if (s.Pillar != null && s.PillarMat != null)
        {
            float pa = s.HasTarget && s.Tier >= PillarTier ? PillarA * (.6f + .4f * pulse) + s.Flash * .2f : 0f;
            s.PillarMat.AlbedoColor = new Color(s.Col, Mathf.MoveToward(s.PillarMat.AlbedoColor.A, pa, dt * 1.5f)); s.Pillar.Visible = s.PillarMat.AlbedoColor.A > .005f;
        }
        // script: a line per tier, more as the channel fills (data "lineAt"), written one after another
        int lines = 1; for (int i = 1; i < LineAt.Length; i++) if (f >= LineAt[i]) lines = i + 1;
        lines = Math.Min(Math.Max(lines, s.Tier + 1), Math.Max(1, MaxLines));
        while (s.Script.Lines.Count < lines) s.Script.AddLine();
        s.Script.Node.Visible = !far; if (!far) s.Script.Tick(dt);
        s.Script.Mat.AlbedoColor = new Color(1, 1, 1, SAlpha * (1f - Flicker * GD.Randf()));
        // a hum every so often, rising with the tier
        s.HumT -= dt; if (s.HumT <= 0) { s.HumT = HumEvery; Sound(SHum, s.Pos, .25f + .35f * f, .85f + .12f * s.Tier); }
        if (s.Local) ImpactFrame.Tint(s.Col, VigMax * f);
    }

    /// <summary>Released (phase 1): the circles flash, swell and fade, the light flares out, the script finishes, drifts and fades. Cancelled (phase 2): crack, flicker, gone.</summary>
    static void Ending(St s, float dt)
    {
        if (GodotObject.IsInstanceValid(s.Caster) && s.Caster.IsInsideTree() && s.Phase == 1) s.Pos = BodyPos(s.Caster);
        if (s.Phase == 1)
        {
            float e = Mathf.Clamp(s.EndT / Mathf.Max(.05f, RelTime), 0f, 1f), grow = 1f + (RelScale - 1f) * (.4f + .6f * s.Power) * (1f - Mathf.Pow(1f - e, 3));
            float a = e < .12f ? 1f : (1f - e) * (CAlpha + .3f);
            foreach (var c in s.Circles())
            {
                if (!c.Node.Visible) continue;
                if (e >= 1f) { c.Node.Visible = false; continue; }
                c.Tick(dt, 3, Spin * 3f); c.Set(e < .12f ? Colors.White.Lerp(s.Col, e / .12f) : s.Col, a);
                c.Node.GlobalTransform = new Transform3D(c.Node.GlobalBasis.Orthonormalized().Scaled(Vector3.One * c.Base * grow), c.Node.GlobalPosition);
            }
            if (s.Pillar != null && s.PillarMat != null) { s.PillarMat.AlbedoColor = new Color(s.Col, Mathf.Max(0f, (1f - e) * (PillarA + .4f * s.Power))); s.Pillar.Visible = e < 1f && s.HasTarget; }
            s.Light.LightEnergy = LightE * (1f + 2f * s.Power) * Mathf.Max(0f, 1f - s.EndT / .4f);
            s.Rim.SetShaderParameter("amount", (RimAmt + 1.5f * s.Power) * Mathf.Max(0f, 1f - s.EndT / .45f));
            if (s.EndT > .45f) GlowOff(s);
            // the script: finish writing fast, then linger, drift up and away, flicker, fade
            s.Script.Speed = 4f; s.Script.Tick(dt);
            var t = s.Script.Node.GlobalTransform; t.Origin += (Vector3.Up * Drift + s.Aim * Drift * .5f) * dt; s.Script.Node.GlobalTransform = t;
            float left = s.EndDur - s.EndT, fade = Mathf.Clamp(left / 1.2f, 0f, 1f);
            s.Script.Mat.AlbedoColor = new Color(1, 1, 1, SAlpha * fade * (1f - Flicker * 1.5f * GD.Randf()));
        }
        else
        {
            float e = Mathf.Clamp(s.EndT / Mathf.Max(.05f, CanTime), 0f, 1f), a = (1f - e) * CAlpha * (GD.Randf() < .3f ? .2f : 1f);   // the crack: a stutter of flickers
            foreach (var c in s.Circles())
            {
                if (!c.Node.Visible) continue;
                c.Tick(dt, -1, Spin * .3f); c.Set(s.Col.Lerp(new Color(.5f, .5f, .55f), e), a);
                var j = new Vector3(GD.Randf() - .5f, 0, GD.Randf() - .5f) * .06f * (1f - e);
                c.Node.GlobalTransform = new Transform3D(c.Node.GlobalBasis.Orthonormalized().Scaled(Vector3.One * c.Base * (1f - .25f * e)), c.Node.GlobalPosition + j);
            }
            if (s.PillarMat != null) s.PillarMat.AlbedoColor = new Color(s.Col, s.PillarMat.AlbedoColor.A * (1f - e));
            s.Light.LightEnergy = Mathf.Max(0f, s.Light.LightEnergy - dt * LightE * 4f);
            s.Rim.SetShaderParameter("amount", RimAmt * (1f - e) * .5f); if (e >= 1f) GlowOff(s);
            var t = s.Script.Node.GlobalTransform; t.Origin += new Vector3(GD.Randf() - .5f, -.5f, GD.Randf() - .5f) * dt * .6f; s.Script.Node.GlobalTransform = t;
            s.Script.Mat.AlbedoColor = new Color(1, 1, 1, SAlpha * Mathf.Clamp(1f - s.EndT / .5f, 0f, 1f) * (GD.Randf() < .25f ? .3f : 1f));
        }
    }

    /// <summary>Moves a state from channelling to ending (phase 1 released, 2 cancelled) and stops its emitters.</summary>
    static void End(St s, int phase, float power)
    {
        if (_act.TryGetValue(s.Id, out var cur) && cur == s) _act.Remove(s.Id);
        if (s.Phase != 0 || !GodotObject.IsInstanceValid(s.Root)) { if (!GodotObject.IsInstanceValid(s.Root)) GlowOff(s); return; }
        s.Phase = phase; s.Power = power; s.EndT = 0f;
        s.EndDur = phase == 1 ? Mathf.Max(Linger, RelTime + .5f) : Mathf.Max(CanTime, .5f) + .05f;
        foreach (var p in new[] { s.Motes, s.Streaks, s.Dense }) if (GodotObject.IsInstanceValid(p)) p.Emitting = false;
        if (s.ArcMesh.GetSurfaceCount() > 0) s.ArcMesh.ClearSurfaces();
        if (s.Local) ImpactFrame.Tint(s.Col, 0f);
        if (phase == 2)
        {
            var chest = s.Pos + Vector3.Up * ChestY;
            Vfx.Sparks(chest, Vfx.Ramp((0f, s.Col.Lerp(Colors.White, .3f)), (1f, new Color(.4f, .4f, .45f, 0f))), 12, 2.5f, .5f, .22f, -3f, true, 180f, null, .3f, "spark");
            Fx.Dust(new Vector3(s.Pos.X, s.GroundY, s.Pos.Z), .5f);
            Sound(SCancel, chest, .8f, 1f);
        }
        _end.Add(s);
    }

    // ------------------------------------------------------------------ helpers
    static Camera3D? Cam() => Game.Root != null && GodotObject.IsInstanceValid(Game.Root) && Game.Root.IsInsideTree() ? Game.Root.GetViewport()?.GetCamera3D() : null;
    /// <summary>1 at the local camera, easing to 0 at the shake range ("shake.range", about 40 m).</summary>
    static float Near(Vector3 pos)
    {
        var cam = Cam(); if (cam == null) return 1f;
        float k = Mathf.Clamp(1f - cam.GlobalPosition.DistanceTo(pos) / Mathf.Max(1f, ShRange), 0f, 1f); return k * k * (3f - 2f * k);
    }
    static void Shake(float a) { if (a <= .002f) return; Player.Instance?.Rig?.Shake(a); CineCam.Shake(a); }
    static void Rumble(float weak, float strong, float secs) { if (RumbleOn) Inputs.Rumble(Mathf.Clamp(weak, 0f, 1f), Mathf.Clamp(strong, 0f, 1f), secs); }
    /// <summary>A sound heard by distance from the local camera (Sfx.Play is not positional, so far casters are quieter, then silent).</summary>
    static void Sound(string id, Vector3 at, float vol, float pitch)
    {
        if (string.IsNullOrEmpty(id)) return;
        var cam = Cam(); float k = cam == null ? 1f : Mathf.Clamp(1f - cam.GlobalPosition.DistanceTo(at) / Mathf.Max(1f, SRange), 0f, 1f);
        if (k <= .02f) return; Sfx.Play(id, vol * SVol * k, pitch);
    }
    static Vector3 Flat(Vector3 v, Vector3 fallback) { v.Y = 0; return v.LengthSquared() < 1e-4f ? fallback : v.Normalized(); }
    /// <summary>Which way the hero faces: the local Player's model yaw, a remote hero's model (HeroRig child), else the node itself.</summary>
    static Vector3 FacingOf(Node3D c)
    {
        if (c is Player p) return p.Facing();
        foreach (var ch in c.GetChildren()) if (ch is HeroRig r && r.Visible) return -r.GlobalBasis.Z;
        return -c.GlobalBasis.Z;
    }
    /// <summary>
    /// The hero's body origin including the levitation, which lifts only the model (PlayerChannel's ChannelLift; on a RemoteHero the
    /// HeroRig child's height, NetChannel.cs), so the light, energy, script and upper circles rise with the hero while the ground circle stays down.
    /// </summary>
    static Vector3 BodyPos(Node3D c)
    {
        float lift = 0f;
        if (c is Player p) lift = p.ChannelLift;
        else if (c is RemoteHero) foreach (var ch in c.GetChildren()) if (ch is HeroRig r && r.Visible) { lift = Mathf.Clamp(r.Position.Y, 0f, 3f); break; }
        return c.GlobalPosition + Vector3.Up * lift;
    }
    static void Want(CpuParticles3D p, bool on) { if (p.Emitting != on) p.Emitting = on; }

    static void Ring(Vector3 pos, float radius, Color col, float time)
    {
        var root = Game.Root; if (root == null) return;
        var mat = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add, VertexColorUseAsAlbedo = true, CullMode = BaseMaterial3D.CullModeEnum.Disabled, AlbedoColor = new Color(col, 1f) };
        var m = new MeshInstance3D { Mesh = LayerMesh("shock", "", ""), MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Scale = Vector3.One * .2f };
        root.AddChild(m); m.GlobalPosition = pos;
        var tw = m.CreateTween(); tw.SetParallel(true);
        tw.TweenProperty(m, "scale", Vector3.One * radius, time).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        tw.TweenProperty(mat, "albedo_color:a", 0f, time).SetEase(Tween.EaseType.In);
        tw.Chain().TweenCallback(Callable.From(m.QueueFree));
    }

    /// <summary>Jagged energy arcs from points around the caster into the chest, redrawn a few times a second; ribbons face the camera.</summary>
    static readonly InkMesh _arcInk = new(); static readonly List<Vector3> _ap = new();
    static void DrawArcs(St s, Camera3D? cam)
    {
        _arcInk.Clear(); var chest = s.Pos + Vector3.Up * ChestY; var eye = cam?.GlobalPosition ?? chest + Vector3.Back * 5f;
        int n = Math.Min(Arcs + s.Tier, Arcs * 2);
        for (int a = 0; a < n; a++)
        {
            if (GD.Randf() < .35f) continue;   // flicker: not every arc every time
            var dir = new Vector3(GD.Randf() * 2 - 1, GD.Randf() * 1.4f - .4f, GD.Randf() * 2 - 1).Normalized();
            var from = chest + dir * (1.2f + GD.Randf() * 1.6f * (1f + .3f * s.Tier));
            var side = dir.Cross(Vector3.Up); if (side.LengthSquared() < .01f) side = Vector3.Right; side = side.Normalized();
            var up = dir.Cross(side).Normalized();
            _ap.Clear(); const int seg = 7;
            for (int i = 0; i <= seg; i++)
            {
                float k = i / (float)seg, j = Mathf.Sin(Mathf.Pi * k) * .28f;
                _ap.Add(from.Lerp(chest, k) + (side * (GD.Randf() - .5f) + up * (GD.Randf() - .5f)) * j * 2f);
            }
            var view = (eye - from.Lerp(chest, .5f)).Normalized();
            var c = s.Col.Lerp(Colors.White, .4f); c.A = .6f + .4f * GD.Randf();
            _arcInk.Strip(_ap, _ap.Count, view, ArcW * (1f + .3f * s.Tier), c);
        }
        _arcInk.To(s.ArcMesh);
    }

    static StandardMaterial3D? _addMat;
    static StandardMaterial3D AddMat() => _addMat ??= new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add, VertexColorUseAsAlbedo = true, CullMode = BaseMaterial3D.CullModeEnum.Disabled };

    static GradientTexture2D? _pillarTex;
    /// <summary>The pillar's fade: bright at both ends where the circles are, thin in the middle, soft at the very ends.</summary>
    static GradientTexture2D PillarTex()
    {
        if (_pillarTex != null) return _pillarTex;
        var g = Vfx.Ramp((0f, new Color(1, 1, 1, 0)), (.08f, Colors.White), (.5f, new Color(1, 1, 1, .35f)), (.92f, Colors.White), (1f, new Color(1, 1, 1, 0)));
        return _pillarTex = new GradientTexture2D { Gradient = g, FillFrom = new Vector2(0, 0), FillTo = new Vector2(0, 1), Width = 4, Height = 64 };
    }

    // ------------------------------------------------------------------ particles: energy drawn inward
    static QuadMesh? _moteMesh; static ArrayMesh? _streakMesh;
    static Mesh MoteMesh() => _moteMesh ??= new QuadMesh { Size = new Vector2(MoteSize, MoteSize), Material = Vfx.SpriteMat(true, MoteSet) };
    /// <summary>Two crossed quads, long along Y (the particles align Y to their velocity): a streak from any side.</summary>
    static Mesh StreakMesh()
    {
        if (_streakMesh != null) return _streakMesh;
        float w = .035f, h = StreakLen * .5f; var v = new List<Vector3>(); var uv = new List<Vector2>();
        void Q(Vector3 side) { Vector3 a = -side * w + Vector3.Down * h, b = side * w + Vector3.Down * h, c = side * w + Vector3.Up * h, d = -side * w + Vector3.Up * h; v.AddRange(new[] { a, b, c, a, c, d }); uv.AddRange(new[] { new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 0), new Vector2(0, 0) }); }
        Q(Vector3.Right); Q(Vector3.Back);
        var arr = new Godot.Collections.Array(); arr.Resize((int)Mesh.ArrayType.Max); arr[(int)Mesh.ArrayType.Vertex] = v.ToArray(); arr[(int)Mesh.ArrayType.TexUV] = uv.ToArray();
        _streakMesh = new ArrayMesh(); _streakMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arr);
        _streakMesh.SurfaceSetMaterial(0, new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add, VertexColorUseAsAlbedo = true, CullMode = BaseMaterial3D.CullModeEnum.Disabled, AlbedoTexture = Vfx.Soft });
        return _streakMesh;
    }
    /// <summary>
    /// Particles born at rest on a sphere of the given radius and pulled to its centre by a constant inward (radial) acceleration timed so they
    /// arrive just as they die (r = a t^2 / 2), with a little swirl; local coordinates, so they keep converging on a hero who rises.
    /// </summary>
    static CpuParticles3D Gatherer(Node parent, Color col, int amount, Mesh mesh, float life, float radius, bool align)
    {
        float acc = 2f * radius / Mathf.Max(.05f, life * life);
        var p = new CpuParticles3D
        {
            Amount = Math.Max(1, amount), Lifetime = life, Emitting = false, LocalCoords = true, Mesh = mesh, EmissionShape = CpuParticles3D.EmissionShapeEnum.SphereSurface, EmissionSphereRadius = radius,
            Gravity = Vector3.Zero, InitialVelocityMin = 0f, InitialVelocityMax = .2f, RadialAccelMin = -acc * 1.05f, RadialAccelMax = -acc * .95f, TangentialAccelMin = -Swirl, TangentialAccelMax = Swirl,
            ParticleFlagAlignY = align, ScaleAmountMin = .6f, ScaleAmountMax = 1.3f, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            ColorRamp = Vfx.Ramp((0f, new Color(col, 0f)), (.25f, new Color(col, .9f)), (.85f, col.Lerp(Colors.White, .5f)), (1f, new Color(1, 1, 1, 0f))),
        };
        var curve = new Curve(); curve.AddPoint(new Vector2(0, .3f)); curve.AddPoint(new Vector2(.7f, 1f)); curve.AddPoint(new Vector2(1, .2f)); p.ScaleAmountCurve = curve;
        if (!align) Vfx.Spin(p, MoteSet, 120f);
        parent.AddChild(p); return p;
    }

    // ------------------------------------------------------------------ the hero's glow (a fresnel rim overlay, removed after)
    static Shader? _rimShader;
    const string RimCode = @"
shader_type spatial;
render_mode unshaded, blend_add, depth_draw_never, cull_back, shadows_disabled;
uniform vec4 col : source_color = vec4(1.0);
uniform float amount = 0.0;
uniform float power = 2.2;
void fragment() {
	float f = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), power);
	ALBEDO = col.rgb * (f * 1.5 + 0.1) * amount;
}";
    /// <summary>Lays the rim overlay on the hero's meshes that have none (or only the shared character rim); alpha-cut cards are skipped (the overlay has no alpha test).</summary>
    static void GlowOn(St s)
    {
        void Walk(Node n)
        {
            foreach (var c in n.GetChildren())
            {
                if (c is MeshInstance3D g && g.Mesh != null && (g.MaterialOverlay == null || g.MaterialOverlay == CharRim.Mat) && !g.HasMeta("norim") && !Cut(g)) { s.Over.Add((g, g.MaterialOverlay)); g.MaterialOverlay = s.Rim; }
                Walk(c);
            }
        }
        Walk(s.Caster); s.Glowing = true;
    }
    static bool Cut(MeshInstance3D mi)
    {
        for (int i = 0; i < mi.Mesh.GetSurfaceCount(); i++) if (mi.GetActiveMaterial(i) is BaseMaterial3D b && b.Transparency != BaseMaterial3D.TransparencyEnum.Disabled) return true;
        return false;
    }
    /// <summary>Puts back what was there, only where our overlay is still on (something else may have changed it since).</summary>
    static void GlowOff(St s)
    {
        if (!s.Glowing) return; s.Glowing = false;
        foreach (var (g, prev) in s.Over) if (GodotObject.IsInstanceValid(g) && g.MaterialOverlay == s.Rim) g.MaterialOverlay = prev;
        s.Over.Clear();
    }

    // ------------------------------------------------------------------ circle geometry (unit radius, XZ plane, white: the material tints)
    static readonly Dictionary<string, ArrayMesh> _meshes = new();
    static int TierOf(string n) => n switch { "star" => 1, "inner" => 2, "outer" => 3, _ => 0 };
    static float SpinOf(string n) => n switch { "ring" => .5f, "glyphs" => .35f, "star" => .8f, "inner" => 1.4f, "outer" => .25f, _ => .5f };
    static ArrayMesh LayerMesh(string name, string skill, string type)
    {
        uint h = RuneScript.Hash(skill);
        string key = name switch { "glyphs" => "glyphs|" + skill + "|" + type, "star" => "star|" + (h % 4), _ => name };
        if (_meshes.TryGetValue(key, out var cached)) return cached;
        var m = new InkMesh(); var buf = new List<Vector3>(); var w = Colors.White;
        void RingAt(float r, float wd, int seg = 72) { buf.Clear(); for (int i = 0; i < seg; i++) { float a = Mathf.Tau * i / seg; buf.Add(new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * r); } m.Strip(buf, seg, Vector3.Up, wd, w, true); }
        void Small(Vector3 c, float r, float wd) { buf.Clear(); for (int i = 0; i < 14; i++) { float a = Mathf.Tau * i / 14; buf.Add(c + new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * r); } m.Strip(buf, 14, Vector3.Up, wd, w, true); }
        void Seg2(Vector3 a, Vector3 b, float wd) { buf.Clear(); buf.Add(a); buf.Add(b); m.Strip(buf, 2, Vector3.Up, wd, w); }
        Vector3 Pol(float a, float r) => new(Mathf.Cos(a) * r, 0, Mathf.Sin(a) * r);
        switch (name)
        {
            case "ring":
                RingAt(1f, .035f); RingAt(.93f, .014f);
                for (int i = 0; i < 36; i++) { float a = Mathf.Tau * i / 36; Seg2(Pol(a, .935f), Pol(a, i % 3 == 0 ? .995f : .965f), .012f); }
                break;
            case "glyphs":
            {   // the incantation's own glyphs around the rim (the spell name and the element word, repeated)
                RingAt(.72f, .012f); RingAt(.96f, .008f);
                var seq = new List<int>(); seq.AddRange(RuneScript.Word(RuneScript.Hash("s:" + skill))); seq.Add(-1); seq.AddRange(RuneScript.Word(RuneScript.Hash("t:" + type))); seq.Add(-1);
                const float em = .13f, r0 = .84f; float adv = (RuneScript.GlyphW + RuneScript.Gap) * em / r0, ang = 0f; int k = 0;
                while (ang < Mathf.Tau - adv)
                {
                    int g = seq[k++ % seq.Count];
                    if (g < 0) { Small(Pol(ang + adv * .3f, r0), .018f, .01f); ang += adv * .6f; continue; }   // a dot between words
                    foreach (var st in RuneScript.Glyph(g))
                    {
                        buf.Clear(); foreach (var q in st) buf.Add(Pol(ang + q.X * em / r0, r0 + (q.Y - .5f) * em));
                        if (buf.Count >= 2) m.Strip(buf, buf.Count, Vector3.Up, .014f, w);
                    }
                    ang += adv;
                }
                break;
            }
            case "star":
            {   // a star polygon {n/k}: pentagram, hexagram (two triangles), heptagram or octagram, picked by the skill
                int n = 5 + (int)(h % 4), step = n <= 6 ? 2 : 3, gcd = n % step == 0 ? step : 1; float off = -Mathf.Pi / 2f;
                for (int s0 = 0; s0 < gcd; s0++)
                {
                    buf.Clear(); int cnt = n / gcd;
                    for (int i = 0; i < cnt; i++) buf.Add(Pol(off + Mathf.Tau * ((s0 + i * step) % n) / n, .72f));
                    m.Strip(buf, cnt, Vector3.Up, .02f, w, true);
                }
                for (int i = 0; i < n; i++) Small(Pol(off + Mathf.Tau * i / n, .72f), .055f, .012f);
                RingAt(.5f, .01f, 48);
                break;
            }
            case "inner":
                RingAt(.38f, .022f, 48); RingAt(.3f, .01f, 40);
                buf.Clear(); for (int i = 0; i < 4; i++) buf.Add(Pol(Mathf.Pi / 4f + Mathf.Tau * i / 4, .3f)); m.Strip(buf, 4, Vector3.Up, .014f, w, true);
                buf.Clear(); for (int i = 0; i < 3; i++) buf.Add(Pol(-Mathf.Pi / 2f + Mathf.Tau * i / 3, .22f)); m.Strip(buf, 3, Vector3.Up, .012f, w, true);
                Small(Vector3.Zero, .06f, .014f);
                break;
            case "outer":
                RingAt(1.22f, .02f, 96);
                for (int d = 0; d < 24; d++) { buf.Clear(); for (int i = 0; i <= 4; i++) buf.Add(Pol(Mathf.Tau * (d + i * .15f) / 24, 1.1f)); m.Strip(buf, 5, Vector3.Up, .016f, w); }   // dashes
                for (int i = 0; i < 8; i++) { Small(Pol(Mathf.Tau * i / 8, 1.22f), .085f, .014f); Small(Pol(Mathf.Tau * i / 8, 1.22f), .04f, .01f); }
                break;
            case "shock":
                RingAt(1f, .06f, 64); RingAt(.9f, .02f, 64);
                break;
        }
        return _meshes[key] = m.ToMesh();
    }
}
