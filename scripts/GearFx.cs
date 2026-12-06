using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Elemental and rarity glow on worn gear and held weapons, so one model can read as many different items.
/// Colour: the item's element (fire, frost, storm, venom, holy, shadow) or, without one, its rarity colour.
/// Strength grows with rarity: a thin fresnel rim (breathing on higher tiers) over the item's real material, brighter gems
/// (only surfaces that already glow), and on epic/legendary weapons a small light and drifting sparks. All numbers in
/// data/gear_fx.json; the rim is capped (EdgeCap*) so metal, leather and cloth always read as themselves.
/// </summary>
public static class GearFx
{
    public class Elem { public string Id = "", Word = "", Status = ""; public Color Col; public float Proc; }
    struct Tier { public float Edge, Emit, Pulse, Light; public int Sparks; }

    static float _upEdge = .12f, _upEmit = .1f; static int _upSparksAt = 4, _upPulseAt = 2;   // smith upgrades (Item.Up) strengthen the glow
    static Tier[] _tiers = new Tier[5]; static float[] _chance = { 0, .12f, .35f, .65f, 1f }; static float _armorScale = .45f;
    static readonly Dictionary<string, Elem> _el = new(); static readonly List<string> _order = new();
    static readonly Dictionary<string, ShaderMaterial> _edge = new();

    static void Load()
    {
        if (_el.Count > 0) return;
        using var doc = JsonUtil.Load("res://data/gear_fx.json"); var r = doc.RootElement;
        if (r.TryGetProperty("rarity", out var ra)) { int i = 0; foreach (var t in ra.EnumerateArray()) if (i < 5) _tiers[i++] = new Tier { Edge = JsonUtil.F(t, "edge"), Emit = JsonUtil.F(t, "emit"), Pulse = JsonUtil.F(t, "pulse"), Light = JsonUtil.F(t, "light"), Sparks = (int)JsonUtil.F(t, "sparks") }; }
        if (r.TryGetProperty("elementChance", out var ec)) { int i = 0; foreach (var x in ec.EnumerateArray()) if (i < 5) _chance[i++] = x.GetSingle(); }
        _armorScale = JsonUtil.F(r, "armorScale", .45f);
        if (r.TryGetProperty("upgrade", out var up)) { _upEdge = JsonUtil.F(up, "edge", _upEdge); _upEmit = JsonUtil.F(up, "emit", _upEmit); _upSparksAt = (int)JsonUtil.F(up, "sparksAt", _upSparksAt); _upPulseAt = (int)JsonUtil.F(up, "pulseAt", _upPulseAt); }
        foreach (var p in r.GetProperty("elements").EnumerateObject())
        {
            var e = p.Value; _el[p.Name] = new Elem { Id = p.Name, Word = JsonUtil.S(e, "word", p.Name), Status = JsonUtil.S(e, "status"), Col = Color.FromHtml(JsonUtil.S(e, "color", "ffffff")), Proc = JsonUtil.F(e, "proc", .1f) };
            _order.Add(p.Name);
        }
    }

    public static Elem? Get(string? id) { Load(); return id != null && _el.TryGetValue(id, out var e) ? e : null; }
    /// <summary>Rolls an element for a new item of this rarity (or none).</summary>
    public static string? Roll(int rar) { Load(); return GD.Randf() < _chance[Mathf.Clamp(rar, 0, 4)] ? _order[(int)(GD.Randi() % (uint)_order.Count)] : null; }
    /// <summary>The glow colour: the smith's choice, else the element's, else the rarity's.</summary>
    public static Color ColorOf(Item it) => !string.IsNullOrEmpty(it.Glow) && Color.HtmlIsValid(it.Glow) ? Color.FromHtml(it.Glow) : Inscriptions.ColorOf(it) ?? Get(it.Elem)?.Col ?? Items.RarityColor(it.Rar);   // (2026-12-05: an inscribed item glows in its strongest rune's colour)

    /// <summary>Applies the glow to every mesh under root. weapon = full strength plus light and sparks (length = blade length along +Z, from 'from').</summary>
    public static void Apply(Node3D root, Item? it, bool weapon, float from = 0f, float length = 0f)
    {
        if (it == null) return; Load();
        var t = _tiers[Mathf.Clamp(it.Rar, 0, 4)]; var col = ColorOf(it); bool elem = it.Elem != null;
        if (it.Up > 0)
        {   // each upgrade adds glow; a few upgrades make it breathe, more make it spark
            t.Edge += _upEdge * it.Up; if (weapon) t.Emit += _upEmit * it.Up;
            if (it.Up >= _upPulseAt) t.Pulse = Mathf.Max(t.Pulse, .25f);
            if (weapon && it.Up >= _upSparksAt) t.Sparks = Mathf.Max(t.Sparks, 3 + it.Up);
        }
        // every bonus stat slot (Affixes) adds to the effect: brighter, breathing from 3, sparks from 2 (on armour too, from 4)
        int slots = it.Mods?.Count ?? 0;
        if (slots > 0)
        {
            t.Edge += .04f * slots; if (weapon) t.Emit += .05f * slots;
            if (slots >= 3) t.Pulse = Mathf.Max(t.Pulse, .15f + .03f * slots);
            if (weapon && slots >= 2) t.Sparks = Mathf.Max(t.Sparks, 2 * slots);
            if (weapon && it.Rar >= 4) t.Light = Mathf.Max(t.Light, .25f + .05f * slots);
        }
        bool custom = !string.IsNullOrEmpty(it.Glow); if (custom) t.Edge = Mathf.Max(t.Edge, .25f);   // a chosen colour always shows a little
        if (it.Ins is { Count: > 0 } ins)
        {   // inscription runes (Inscriptions.cs): a breathing rim in the rune's colour, sparks on weapons and tools with two or more
            t.Edge = Mathf.Max(t.Edge, .3f + .08f * ins.Count); t.Pulse = Mathf.Max(t.Pulse, .3f);
            if (weapon) { t.Emit += .1f * ins.Count; if (ins.Count >= 2) t.Sparks = Mathf.Max(t.Sparks, 3 + 2 * ins.Count); }
        }
        float edge = t.Edge * (weapon ? 1f : _armorScale); if (elem) edge = Mathf.Max(edge, weapon ? .35f : .15f);
        // the accent is a thin rim on top of the real material, never a coat of paint: capped so the steel, leather and cloth stay visible
        edge = Mathf.Min(edge, weapon ? EdgeCapWeapon : EdgeCapArmor);
        t.Pulse = Mathf.Min(t.Pulse, .35f);
        bool noEdge = edge <= 0.001f;
        if (noEdge && t.Emit <= 0 && weapon) return;
        var edgeMat = noEdge ? null : EdgeMat(col, edge, t.Pulse);
        foreach (var mi in Meshes(root))
        {
            for (int s = 0; s < (mi.Mesh?.GetSurfaceCount() ?? 0); s++)
            {
                if (mi.GetActiveMaterial(s) is ShaderMaterial gm && Genshin.Is(gm))
                {   // character parts already use the Genshin shader: keep it, add the glow on top
                    if (edgeMat == null) continue;
                    var g = Genshin.WithPass(gm, edgeMat);
                    if (mi.MaterialOverride != null) { mi.MaterialOverride = g; break; }
                    mi.SetSurfaceOverrideMaterial(s, g); continue;
                }
                if (mi.GetActiveMaterial(s) is not BaseMaterial3D b) continue;
                float emit = t.Emit;
                // shared (MatCache) per (source, weapon / armour, glow, edge pass): was a copy per surface per piece of gear worn
                var gd = MatCache.Variant(b, "gearfx|" + (weapon ? 1 : 0) + "|" + emit.ToString("0.###") + "|" + (edgeMat?.GetInstanceId() ?? 0), x =>
                {
                    Toon.Apply(x);
                    // only parts that already glow (gems, runes: TR_Glow_* / emissive) get brighter; metal, wood and cloth keep their own colour
                    if (weapon && emit > 0 && b.EmissionEnabled) x.EmissionEnergyMultiplier = b.EmissionEnergyMultiplier * (1f + emit * 2f);
                    // worn gems (crown, circlet) are tiny HDR emitters: in daylight the world glow blooms them into an orange blob, so keep them at a glint
                    if (!weapon && b.EmissionEnabled) x.EmissionEnergyMultiplier = Mathf.Min(b.EmissionEnergyMultiplier, ArmorGemCap);
                    if (edgeMat != null) x.NextPass = edgeMat;
                });
                if (mi.MaterialOverride != null) { mi.MaterialOverride = gd; break; } else mi.SetSurfaceOverrideMaterial(s, gd);
            }
        }
        // high-tier armour with many bonus stats sheds a few motes of its colour
        if (!weapon && it.Rar >= 3 && slots >= 4) root.AddChild(Sparks(col, slots + (it.Rar >= 4 ? 3 : 0) + it.Up / 2, -.15f, .3f));
        if (!weapon || length <= 0) return;
        var mid = new Vector3(0, 0, from + length * .6f);
        // a small, short-range glow: it must not wash the wielder's legs and armour in the rarity colour
        if (t.Light > 0) root.AddChild(new OmniLight3D { LightColor = col, LightEnergy = Mathf.Min(t.Light, .6f), OmniRange = .7f, OmniAttenuation = 2f, ShadowEnabled = false, Position = mid, LightSpecular = 0 });
        if (t.Sparks > 0) root.AddChild(Sparks(col, t.Sparks, from, length));
    }

    static IEnumerable<MeshInstance3D> Meshes(Node n) { if (n is MeshInstance3D m) yield return m; foreach (var c in n.GetChildren()) foreach (var x in Meshes(c)) yield return x; }

    static ShaderMaterial EdgeMat(Color c, float strength, float pulse)
    {
        string key = c.ToHtml() + strength.ToString("0.00") + pulse.ToString("0.00");
        if (_edge.TryGetValue(key, out var m)) return m;
        m = new ShaderMaterial { Shader = EdgeShader, RenderPriority = 1 };
        m.SetShaderParameter("col", c); m.SetShaderParameter("strength", strength); m.SetShaderParameter("pulse", pulse);
        _edge[key] = m; return m;
    }
    static Shader? _edgeShader;
    static Shader EdgeShader => _edgeShader ??= new Shader { Code = @"
shader_type spatial;
render_mode unshaded, blend_add, depth_draw_never, cull_back, shadows_disabled, fog_disabled;
uniform vec4 col : source_color;
uniform float strength = 1.0;
uniform float pulse = 0.0;
void fragment() {
    // thin silhouette rim only: steep fresnel, faded in so faces toward the camera get nothing
    float f = pow(1.0 - clamp(dot(normalize(NORMAL), normalize(VIEW)), 0.0, 1.0), 4.0);
    f *= smoothstep(0.08, 0.5, f);
    float p = 1.0 + pulse * sin(TIME * 2.4);
    ALBEDO = col.rgb * f * strength * p;
}" };
    const float ArmorGemCap = .35f;
    const float EdgeCapWeapon = .75f, EdgeCapArmor = .35f;

    static GpuParticles3D Sparks(Color c, int rate, float from, float length)
    {
        var pm = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box, EmissionBoxExtents = new Vector3(.03f, .03f, length * .45f),
            Direction = Vector3.Up, Spread = 40f, InitialVelocityMin = .05f, InitialVelocityMax = .25f, Gravity = new Vector3(0, .35f, 0),
            ScaleMin = .5f, ScaleMax = 1f, Color = c,
        };
        var fade = new Gradient(); fade.SetColor(0, new Color(1, 1, 1, 0)); fade.SetColor(1, new Color(1, 1, 1, 0)); fade.AddPoint(.25f, Colors.White);
        pm.ColorRamp = new GradientTexture1D { Gradient = fade };
        pm = MatCache.Get("gearfx.sparkpm|" + MatCache.Hex(c) + "|" + length.ToString("0.###"), () => pm);   // shared per colour and blade length
        var mat = MatCache.Get("gearfx.spark", () => new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, BlendMode = BaseMaterial3D.BlendModeEnum.Add, Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles, VertexColorUseAsAlbedo = true, AlbedoColor = new Color(1, 1, 1, 1),
            // first person: the held weapon is a hand's length from the camera, where these flat squares would fill the view; fade them out up close
            DistanceFadeMode = BaseMaterial3D.DistanceFadeModeEnum.PixelAlpha, DistanceFadeMinDistance = .7f, DistanceFadeMaxDistance = 1.3f });
        return new GpuParticles3D
        {
            Amount = Mathf.Max(2, rate * 2), Lifetime = 1.4, ProcessMaterial = pm, LocalCoords = false, Position = new Vector3(0, 0, from + length * .5f),
            DrawPass1 = new QuadMesh { Size = new Vector2(.035f, .035f), Material = mat }, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            VisibilityAabb = new Aabb(new Vector3(-1, -1, -length), new Vector3(2, 3, length * 2)),
        };
    }
}
