using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>World: environment, sky, fog, sun/moon light, day/night and realm-blend look, water.</summary>
public partial class World
{
    public WorldEnvironment Env = null!;
    public DirectionalLight3D Sun = null!;
    ShaderMaterial _sky = null!, _water = null!;
    Godot.Environment _env = null!;
    // data/look.json
    static readonly Dictionary<string, float> LookF = new(); static readonly Dictionary<string, Color> LookC = new();
    static float LF(string k, float d) => LookF.TryGetValue(k, out var v) ? v : d;
    static Color LC(string k, string d) => LookC.TryGetValue(k, out var v) ? v : Color.FromHtml(d);
    float _cloudT;
    static void LoadLook()
    {
        if (LookF.Count > 0) return;
        using var doc = JsonUtil.Load("res://data/look.json");
        foreach (var sec in new[] { "env", "sky", "water" })
            if (doc.RootElement.TryGetProperty(sec, out var o))
                foreach (var p in o.EnumerateObject())
                {
                    if (p.Name.StartsWith("_")) continue;   // _help notes
                    if (p.Value.ValueKind == JsonValueKind.Number) LookF[p.Name] = p.Value.GetSingle();
                    else if (p.Value.ValueKind == JsonValueKind.String) LookC[p.Name] = Color.FromHtml(p.Value.GetString() ?? "#ffffff");
                }
    }

    void BuildEnvironment()
    {
        LoadLook();
        _sky = new ShaderMaterial { Shader = new Shader { Code = SkyShader } }; RealmShaders.Add(_sky);
        _sky.SetShaderParameter("cover", LF("cloudCover", .48f));
        _env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Sky, Sky = new Sky { SkyMaterial = _sky, ProcessMode = Sky.ProcessModeEnum.Incremental, RadianceSize = Sky.RadianceSizeEnum.Size64 },
            AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = new Color(0.55f, 0.6f, 0.7f), AmbientLightEnergy = 0.8f,
            TonemapMode = (Godot.Environment.ToneMapper)(int)LF("tonemapMode", 3), TonemapExposure = LF("exposure", 1f), TonemapWhite = LF("white", 7f),
            FogEnabled = true, FogDensity = LF("fogDay", .0017f), FogAerialPerspective = LF("aerial", .55f), FogSkyAffect = LF("skyAffect", .45f),
            FogHeight = LF("fogHeight", 30f), FogHeightDensity = LF("fogHeightDensity", .0035f),
            GlowEnabled = true, GlowIntensity = LF("glowIntensity", .7f), GlowBloom = LF("glowBloom", .04f),
            SsaoEnabled = true, SsaoIntensity = LF("ssaoIntensity", 1.8f), SsaoRadius = LF("ssaoRadius", 1.3f),
            AdjustmentEnabled = true, AdjustmentContrast = LF("contrast", 1.12f), AdjustmentSaturation = LF("saturation", 1.2f), AdjustmentBrightness = LF("brightness", 1f),
        };
        // high-end lighting (data/look.json env): bounce light (SDFGI), screen-space indirect light, light shafts in a thin haze, sharper sky light
        ((Sky)_env.Sky).RadianceSize = Sky.RadianceSizeEnum.Size256;
        // ripple fix (2026-12-05): SDFGI occlusion and the tiny 0.2 m cells drew soft light/dark bands that slid over the ground as the
        // cascades scrolled with the camera; now off / 0.4 m by default (look.json env giOcclusion, giCellSize, giBounce)
        _env.SdfgiEnabled = LF("gi", 1f) > 0; _env.SdfgiUseOcclusion = LF("giOcclusion", 0f) > 0; _env.SdfgiEnergy = LF("giEnergy", .9f); _env.SdfgiBounceFeedback = LF("giBounce", .3f);
        _env.SdfgiCascades = 6; _env.SdfgiMinCellSize = LF("giCellSize", .4f);
        _env.SsilEnabled = LF("ssil", 1f) > 0; _env.SsilIntensity = LF("ssil", 1f); _env.SsilRadius = LF("ssilRadius", 3f);
        _env.SsaoDetail = .6f; _env.SsaoHorizon = .06f; _env.SsaoLightAffect = .15f;
        _env.VolumetricFogEnabled = LF("volFog", .004f) > 0; _env.VolumetricFogDensity = LF("volFog", .004f); _env.VolumetricFogAnisotropy = .6f;
        _env.VolumetricFogLength = 160f; _env.VolumetricFogGIInject = LF("volFogGI", 0f); _env.VolumetricFogSkyAffect = 0f; _env.VolumetricFogTemporalReprojectionEnabled = true;
        _env.VolumetricFogDetailSpread = LF("volFogSpread", 1.2f);   // (2 = Godot's default: froxel slices bunched near the camera; banding rings further out)
        Env = new WorldEnvironment { Environment = _env }; AddChild(Env);
        Flora.EnsureWind(); RenderingServer.GlobalShaderParameterSet("wind_wave", LF("windWave", .35f));   // ripple fix: the gust front over grass and trees
        // bright chibi toy look: gentle tilt-shift depth of field (look.json env dof*), focused on the hero, off in first person (UpdateDof)
        _dof = new CameraAttributesPractical { DofBlurAmount = LF("dofAmount", .05f), DofBlurFarEnabled = false, DofBlurNearEnabled = false };
        Env.CameraAttributes = _dof;
        // crisp shadows suit the toon look; soft (PCSS) shadows add sampling noise that toon banding turns into a checker pattern.
        // Ripple fix (2026-12-05): bias 0.03 was too low for the flat 0.5 m block tops: self-shadowing ("shadow acne") drew moire stripes
        // across every lit face that crawled as the sun moved. Bias / normal bias now from look.json env shadowBias / shadowNormalBias.
        Sun = new DirectionalLight3D { ShadowEnabled = true, DirectionalShadowMaxDistance = LF("shadowDistance", 260f), LightEnergy = 1.2f, LightAngularDistance = LF("sunSoftness", 0f),
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel4Splits, DirectionalShadowBlendSplits = true, DirectionalShadowSplit1 = .04f, DirectionalShadowSplit2 = .12f, DirectionalShadowSplit3 = .35f,
            ShadowBias = LF("shadowBias", .1f), ShadowNormalBias = LF("shadowNormalBias", 2f), LightVolumetricFogEnergy = LF("sunShafts", 1.2f) };
        AddChild(Sun);
    }

    const string SkyShader = @"
shader_type sky;
render_mode use_debanding;
uniform vec3 top_col : source_color = vec3(0.2, 0.4, 0.8);
uniform vec3 hor_col : source_color = vec3(0.7, 0.8, 0.9);
uniform vec3 ground_col : source_color = vec3(0.3, 0.3, 0.3);
uniform vec3 dusk_col : source_color = vec3(1.0, 0.5, 0.3);
uniform vec3 sun_col : source_color = vec3(1.0);
uniform float dusk = 0.0;
uniform float night = 0.0;
uniform float realm_t = 0.0;
uniform float cover = 0.48;
uniform vec2 wind = vec2(0.0);
uniform float gold = 0.0;
uniform float below_rate = 5.0;
float h21(vec2 p){ vec3 q = fract(vec3(p.xyx) * 0.1031); q += dot(q, q.yzx + 33.33); return fract((q.x + q.y) * q.z); }
float vn(vec2 p){ vec2 i = floor(p); vec2 f = fract(p); f = f*f*(3.0-2.0*f); return mix(mix(h21(i), h21(i+vec2(1.0,0.0)), f.x), mix(h21(i+vec2(0.0,1.0)), h21(i+vec2(1.0,1.0)), f.x), f.y); }
float fbm(vec2 p){ float s = 0.0; float a = 0.5; mat2 r = mat2(vec2(0.8, 0.6), vec2(-0.6, 0.8)); for (int i = 0; i < 5; i++){ s += a * vn(p); p = r * p * 2.03 + vec2(1.7, 9.2); a *= 0.5; } return s; }
float fbm3(vec2 p){ float s = 0.0; float a = 0.5; mat2 r = mat2(vec2(0.8, 0.6), vec2(-0.6, 0.8)); for (int i = 0; i < 3; i++){ s += a * vn(p); p = r * p * 2.03 + vec2(1.7, 9.2); a *= 0.5; } return s / 0.875; }
void sky(){
  vec3 d = EYEDIR; float y = d.y;
  vec3 col = mix(hor_col, top_col, pow(clamp(y, 0.0, 1.0), 0.45));
  vec3 sd = LIGHT0_DIRECTION;
  vec2 sh = normalize(sd.xz + vec2(1e-4, 0.0));
  float az = dot(normalize(d.xz + vec2(1e-4, 0.0)), sh) * 0.5 + 0.5;
  col = mix(col, dusk_col, clamp(dusk * (0.25 + 0.75 * pow(az, 3.0)) * exp(-max(y, 0.0) * 5.0), 0.0, 1.0));
  if (y < 0.0) col = mix(col, ground_col, clamp(-y * below_rate, 0.0, 1.0));   // under the horizon: the colour of fogged far ground (A-05), reached quickly
  float sdot = max(dot(d, sd), 0.0);
  float halo = pow(sdot, mix(12.0, 80.0, night)) * mix(0.35, 0.12, night) + pow(sdot, 400.0) * mix(1.0, 0.25, night);
  col += mix(sun_col, vec3(0.6, 0.7, 1.0), night) * halo * (1.0 - realm_t * 0.2) + vec3(0.62, 0.58, 0.9) * (pow(sdot, 30.0) * 0.5 + pow(sdot, 220.0) * 0.8) * realm_t;
  float cl = 0.0;
  if (!AT_CUBEMAP_PASS) {
    if (y > 0.0 && night > 0.02) {
      vec3 g = floor(d * 520.0); float r = h21(g.xy + g.z * 17.31);
      float tw = 0.6 + 0.4 * sin(r * 600.0 + wind.x * 900.0);
      col += vec3(0.85, 0.9, 1.0) * step(0.9975, r) * night * tw * smoothstep(0.0, 0.25, y) * 1.6;
    }
    vec2 uv = d.xz / (y + 0.15) * 0.5 + wind;
    uv += (vec2(vn(uv * 0.9 + 4.0), vn(uv * 0.9 + 9.0)) - 0.5) * 0.9;   // domain warp
    float n = fbm3(uv * 1.3);
    float thr = 1.0 - cover;
    float hfade = smoothstep(0.0, 0.22, y);
    cl = smoothstep(thr - 0.06, thr + 0.2, n) * hfade;
    float n2 = fbm3(uv * 1.3 + sh * 0.14);
    float lit = clamp(0.5 + (n - n2) * 6.0 + (n - thr) * 0.8, 0.0, 1.0);
    float thin = (1.0 - smoothstep(thr, thr + 0.28, n));
    float sdc = max(dot(d, sd), 0.0);
    vec3 cbase = vec3(0.36, 0.40, 0.50);
    vec3 cday = mix(cbase, vec3(1.0, 0.98, 0.95), lit);
    cday += sun_col * pow(sdc, 5.0) * thin * 1.2 + sun_col * pow(sdc, 24.0) * thin * 1.4;   // silver lining
    cday += dusk_col * dusk * (0.3 + 0.7 * az) * 0.8;
    cday = mix(cday, cday * vec3(1.15, 0.8, 0.55) + vec3(1.0, 0.5, 0.15) * (0.15 + 0.5 * az) * lit * thin, gold * 0.8);
    vec3 cnight = vec3(0.2, 0.25, 0.36) * (0.55 + lit * 0.5);   // dusty blue night clouds
    vec3 ccol = mix(cday, cnight, night);
    vec3 cshadow = vec3(0.03, 0.025, 0.05) * (0.6 + lit) + vec3(0.5, 0.2, 0.75) * pow(thin, 2.0) * (0.25 + lit * 0.5);
    ccol = mix(ccol, cshadow, realm_t);
    ccol = mix(ccol, hor_col, (1.0 - smoothstep(0.0, 0.35, y)) * 0.7);   // fade into the haze
    col = mix(col, ccol, cl * mix(0.95, 0.97, realm_t));
    float neb = fbm(d.xz / (y + 0.35) * 0.45 - wind * 0.4);
    col += mix(vec3(0.2, 0.12, 0.3), vec3(0.08, 0.2, 0.26), neb) * neb * realm_t * smoothstep(0.0, 0.45, y) * 0.5;
    float rift = 1.0 - smoothstep(0.0, 0.01, abs(fbm(d.xz / (y + 0.5) * 0.7 + 3.0) - 0.5));
    col += vec3(0.95, 0.45, 1.0) * rift * realm_t * smoothstep(0.15, 0.5, y) * 0.9;
  }
  float disc = smoothstep(mix(0.99955, 0.9997, night), mix(0.9998, 0.99985, night), sdot);
  col += mix(sun_col * 14.0, vec3(0.85, 0.9, 1.0) * 2.5, night) * disc * (1.0 - cl) * (1.0 - realm_t * 0.5);
  COLOR = col;
}";

    void BuildWater()
    {
        // animated waves, fresnel, depth-tinted shallows and shore foam (reads the depth buffer)
        _water = new ShaderMaterial { Shader = new Shader { Code = WaterShader } }; RealmShaders.Add(_water);
        foreach (var k in new[] { "shallow", "deep", "foam", "shadowShallow", "shadowDeep" })
            _water.SetShaderParameter(k switch { "shallow" => "shallow", "deep" => "deep", "foam" => "foam", "shadowShallow" => "s_shallow", _ => "s_deep" }, LC(k, "#3080a0"));
        _water.SetShaderParameter("sky_tint", LC("horizon", "#4d5659"));
        // A-05: the far sea is drawn at the height of the block sea's surface (data/look.json water.seaDrawY). The sea level is 0.25, but the block
        // world fills water to round(0.25) = 0 with a source top at 0.88 of the block: -0.12. Drawn at 0.25 the far sea stood 0.37 m above the
        // block sea all along the edge of the block square, and the pale sea bed showed through that step as a thin bright line.
        Over.AddChild(new MeshInstance3D { Mesh = new PlaneMesh { Size = new Vector2(30000, 30000) }, MaterialOverride = _water, Position = new Vector3(0, LF("seaDrawY", -.12f), 0), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
    }

    const string WaterShader = @"
shader_type spatial;
render_mode blend_mix, depth_draw_opaque, cull_disabled, specular_schlick_ggx;
uniform vec3 shallow : source_color; uniform vec3 deep : source_color; uniform vec3 foam : source_color;
uniform vec3 s_shallow : source_color; uniform vec3 s_deep : source_color;
uniform float realm_t = 0.0;
uniform vec3 sky_tint : source_color = vec3(0.30, 0.34, 0.36);
uniform sampler2D depth_tex : hint_depth_texture, filter_linear_mipmap;
varying vec3 wp;
global uniform vec4 vox_rect;   // the block world's square: water blocks are drawn there instead
uniform float vox_cut = 1.0;    // 0 on the water blocks' own material
uniform float dbg_foam = 1.0;   // test switches (SceneryShots --water): foam and the specular reflection on/off
uniform float dbg_spec = 1.0;
uniform float dbg_hide = 0.0;   // 1 = the water is not drawn at all (what lies under it)
uniform float dbg_flat = 0.0;   // 1 = flat normals (no wave shading)
// an exact integer hash (2026-12-06): the old fract(sin(dot(p, ...)) * 43758) took sin of numbers near 600 000 out at sea (world x/z ~ 800
// times the wave scales), where the GPU's sin is coarse; the noise came apart along its cell edges and the wave normals lit those seams as
// thin bright straight lines across the water (SceneryShots --water: gone with flat normals, unchanged by a smoother fade).
float h21(vec2 p){ uvec2 q = uvec2(ivec2(floor(p)) + ivec2(65536)); q = q * uvec2(1597334673u, 3812015801u); uint n = (q.x ^ q.y) * 1597334673u; return float(n >> 8u) * (1.0 / 16777216.0); }
// quintic fade (2026-12-06): the cubic one bends sharply at every noise cell edge; the wave normals are its slope, so each cell edge lit
// as a crisp straight line across the water (at the rotated grids' angles). The quintic's slope changes smoothly: no creases.
float vn(vec2 p){ vec2 i = floor(p); vec2 f = fract(p); f = f*f*f*(f*(f*6.0-15.0)+10.0); return mix(mix(h21(i), h21(i+vec2(1.0,0.0)), f.x), mix(h21(i+vec2(0.0,1.0)), h21(i+vec2(1.0,1.0)), f.x), f.y); }
const mat2 R1 = mat2(vec2(0.8660, 0.5), vec2(-0.5, 0.8660)); const mat2 R2 = mat2(vec2(0.3624, 0.9320), vec2(-0.9320, 0.3624));
float waves(vec2 p, float t){
  return sin(p.x * 0.42 + t * 1.1) * 0.35 + sin(dot(p, vec2(0.23, 0.31)) - t * 0.8) * 0.4 + sin(dot(p, vec2(-0.5, 0.17)) * 1.3 + t * 1.4) * 0.18
       + vn(R1 * p * 0.9137 + vec2(t * 0.35, t * 0.2) + 17.3) * 0.5 + vn(R2 * p * 2.6483 - vec2(t * 0.6, 0.0) + 41.7) * 0.18;
}
void vertex(){ wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz; }
void fragment(){
  float t = TIME; vec2 p = wp.xz; float e = 0.12;
  if (dbg_hide > 0.5) discard;
  if (vox_cut > 0.5 && p.x > vox_rect.x && p.y > vox_rect.y && p.x < vox_rect.z && p.y < vox_rect.w) discard;
  // block water outside the square (the loaded ring around it ends in chunk steps): sea-level water leaves it to the far sea, which is drawn
  // there at the same height. Its edge blocks' side faces (the white 'falling water' look) showed through the far sea as a bright stair
  // line along the shore, and the two tops fought (autoplay 2026-12-06, fishing shot). Lakes and rivers stand higher and stay.
  if (vox_cut < 0.5 && vox_rect.x < vox_rect.z && wp.y < 0.05 && !(p.x > vox_rect.x && p.y > vox_rect.y && p.x < vox_rect.z && p.y < vox_rect.w)) discard;
  float dist = length(VERTEX);
  float calm = 1.0 / (1.0 + dist / 140.0); calm *= calm * (1.0 - smoothstep(250.0, 1200.0, dist));   // far water is calm and flat: no tiling glints
  vec2 pa = p + vec2(t * 0.6, t * 0.25);
  vec2 pb = vec2(p.x * 0.8 - p.y * 0.6, p.x * 0.6 + p.y * 0.8) * 0.3713 + 5.9 + vec2(-t * 0.18, t * 0.11);   // rotated, larger, other direction
  float w0 = waves(pa, t) + vn(pb) * 0.7, wx = waves(pa + vec2(e, 0.0), t) + vn(pb + vec2(e * 0.3, 0.0)) * 0.7, wz = waves(pa + vec2(0.0, e), t) + vn(pb + vec2(0.0, e * 0.3)) * 0.7;
  vec3 nw = normalize(vec3((w0 - wx) / e * 0.35 * calm, 1.0, (w0 - wz) / e * 0.35 * calm));
  if (dbg_flat > 0.5) nw = vec3(0.0, 1.0, 0.0);
  NORMAL = normalize((VIEW_MATRIX * vec4(nw, 0.0)).xyz);
  float dr = textureLod(depth_tex, SCREEN_UV, 0.0).r;
  vec4 up = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, dr, 1.0); up.xyz /= up.w;
  float thick = clamp(VERTEX.z - up.z, 0.0, 50.0);
  vec3 sh = mix(shallow, s_shallow, realm_t), dp = mix(deep, s_deep, realm_t);
  vec3 c = mix(sh, dp, smoothstep(0.0, 6.0, thick));
  float fr = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 4.0);
  float fn = vn(p * 3.0 + vec2(t * 0.5, -t * 0.3));
  // shore foam: a band where the water is under ~0.5 m deep (it was 0.9-1.5 m: white blotches over every shallow), and fainter crest foam
  float fo = (1.0 - smoothstep(0.0, 0.32 + fn * 0.25, thick)) * (0.55 + 0.45 * sin(thick * 14.0 - t * 2.5 + fn * 4.0));
  fo = clamp(fo + smoothstep(0.86, 0.97, w0 * 0.55 + fn * 0.4) * 0.18 * calm, 0.0, 1.0) * dbg_foam;
  c *= mix(1.0, 0.7, clamp(1.0 - fr * 2.0, 0.0, 1.0));   // darker looking straight down
  c = mix(c, sky_tint, clamp(fr * 1.3, 0.0, 0.85));       // reflect the horizon at grazing angles
  ALBEDO = mix(c, foam, fo);
  float macro = vn(p * 0.0061 + 3.1) * 0.6 + vn(R1 * p * 0.0173) * 0.4;
  ALBEDO *= 0.88 + 0.24 * macro;
  // 2026-12-06 (the owner: water is odd): a near-mirror (roughness .08, specular .9) reflected the bounce light's coarse, blocky picture
  // of the world as pale shards and long bright straight lines across the surface; the horizon tint above (sky_tint, fresnel) already gives
  // the reflection. Now a soft sheen: rougher, much less specular (SceneryShots --water: base vs nospec).
  ROUGHNESS = mix(mix(0.32, 0.45, smoothstep(150.0, 900.0, dist)) + (macro - 0.5) * 0.06, 0.6, fo); SPECULAR = mix(0.22, 0.15, smoothstep(150.0, 900.0, dist)) * dbg_spec; METALLIC = 0.0;
  EMISSION = mix(vec3(0.0), vec3(0.25, 0.05, 0.35), realm_t * 0.4 * (1.0 - fo));
  ALPHA = clamp(mix(0.55, 0.95, smoothstep(0.0, 3.0, thick)) + fr * 0.3 + fo, 0.0, 1.0);
  if (COLOR.b < 0.5) {   // block-water side face: falling water, lighter, streaks scrolling down
    float st = vn(vec2((wp.x + wp.z) * 5.0, wp.y * 2.5 + t * 3.0)) * 0.6 + vn(vec2((wp.x - wp.z) * 11.0, wp.y * 5.0 + t * 5.0)) * 0.4;
    ALBEDO = mix(ALBEDO, foam, 0.25 + 0.5 * st);
    ALPHA = 0.3 + 0.35 * st;
    ROUGHNESS = 0.3;
  }
}";

    /// <summary>
    /// Settings > Display: graphics quality preset and view distance. Low: no bounce light, haze or SSAO, short soft shadows, FXAA;
    /// Medium: SSAO, 4K shadows, 2x MSAA; High: bounce light, haze, TAA; Ultra: also screen-space indirect light, 8K shadows to 260 m, 4x MSAA.
    /// </summary>
    public void ApplyQuality()
    {
        var s = Game.Set; int q = s.Quality; float dist = s.ViewDist;
        _env.SdfgiEnabled = q >= 2 && LF("gi", 1f) > 0; _env.SsilEnabled = q >= 3 && LF("ssil", 1f) > 0; _env.SsaoEnabled = q >= 1;
        _env.VolumetricFogEnabled = q >= 2 && LF("volFog", .004f) > 0; _env.GlowEnabled = q >= 1;
        // screen-space effects: half resolution below Ultra (project.godot sets the Ultra quality), volumetric fog froxels smaller on High
        RenderingServer.EnvironmentSetSsaoQuality(q switch { <= 1 => RenderingServer.EnvironmentSsaoQuality.Low, 2 => RenderingServer.EnvironmentSsaoQuality.High, _ => RenderingServer.EnvironmentSsaoQuality.Ultra }, q <= 1, .5f, 2, 50f, 300f);
        RenderingServer.EnvironmentSetSsilQuality(RenderingServer.EnvironmentSsilQuality.Ultra, false, .5f, 4, 50f, 300f);   // (SSIL is on Ultra only)
        // (volumetric fog is High/Ultra only.) High: a coarser froxel grid and fewer GI probe rays (data/perf.json quality); with the fog's
        // temporal reprojection and the GI's convergence over frames the picture is the same, the GPU's fog and GI passes about half
        int fogN = q >= 3 ? 128 : (int)PerfCfg.F("quality.fogSizeHigh", 128);
        RenderingServer.EnvironmentSetVolumetricFogVolumeSize(fogN, fogN);
        int rays = (int)ProjectSettings.GetSetting("rendering/global_illumination/sdfgi/probe_ray_count", 3);   // (project.godot: 3 = 32 rays)
        RenderingServer.EnvironmentSetSdfgiRayCount((RenderingServer.EnvironmentSdfgiRayCount)(q >= 3 ? rays : (int)PerfCfg.F("quality.giRaysHigh", rays)));
        Sun.DirectionalShadowMaxDistance = Mathf.Min(dist, q switch { 0 => 60f, 1 => 110f, 2 => 200f, _ => LF("shadowDistance", 260f) });
        Sun.DirectionalShadowMode = q == 0 ? DirectionalLight3D.ShadowMode.Parallel2Splits : DirectionalLight3D.ShadowMode.Parallel4Splits;
        Sun.DirectionalShadowSplit1 = q <= 1 ? .08f : .1f; Sun.DirectionalShadowSplit2 = q <= 1 ? .22f : .2f; Sun.DirectionalShadowSplit3 = q <= 1 ? .45f : .5f;
        RenderingServer.DirectionalShadowAtlasSetSize(q switch { 0 => 2048, 1 => 2048, 2 => (int)PerfCfg.F("quality.sunAtlasHigh", 8192), _ => 8192 }, true);
        RenderingServer.DirectionalSoftShadowFilterSetQuality(q switch { 0 => RenderingServer.ShadowQuality.Hard, 1 => RenderingServer.ShadowQuality.SoftVeryLow, 2 => RenderingServer.ShadowQuality.SoftMedium, _ => RenderingServer.ShadowQuality.SoftHigh });
        RenderingServer.PositionalSoftShadowFilterSetQuality(q switch { 0 => RenderingServer.ShadowQuality.Hard, 1 => RenderingServer.ShadowQuality.SoftVeryLow, 2 => RenderingServer.ShadowQuality.SoftMedium, _ => RenderingServer.ShadowQuality.SoftHigh });
        var vp = GetViewport();
        vp.PositionalShadowAtlasSize = q switch { 0 => 1024, 1 => 2048, 2 => (int)PerfCfg.F("quality.lampAtlasHigh", 8192), _ => 8192 };
        // upscaling (Game.ApplyDisplay): FSR 2 does its own temporal smoothing, so no MSAA or TAA on top; FSR 1 keeps FXAA only
        bool fsr = GetTree().Root.Scaling3DMode is Viewport.Scaling3DModeEnum.Fsr or Viewport.Scaling3DModeEnum.Fsr2 && GetTree().Root.Scaling3DScale < .99f;
        bool fsr2 = fsr && GetTree().Root.Scaling3DMode == Viewport.Scaling3DModeEnum.Fsr2;
        vp.Msaa3D = fsr ? Viewport.Msaa.Disabled : q switch { 0 => Viewport.Msaa.Disabled, 1 => Viewport.Msaa.Msaa2X, 2 => PerfCfg.On("quality.msaaHigh", true) ? Viewport.Msaa.Msaa2X : Viewport.Msaa.Disabled, _ => Viewport.Msaa.Msaa4X };
        vp.UseTaa = q >= 2 && !fsr2; vp.ScreenSpaceAA = q <= 1 ? Viewport.ScreenSpaceAAEnum.Fxaa : Viewport.ScreenSpaceAAEnum.Disabled;
        // Settings > Display > Anti-aliasing (Settings.Aa): 0 = by the preset (above), 1 = TAA (smooth edges and foliage, a touch soft),
        // 2 = MSAA 2x (crisp geometry edges, no smoothing of textures), 3 = FXAA (cheapest). An upscaler (FSR) keeps its own.
        if (!fsr && Game.Set.Aa > 0)
        {
            vp.UseTaa = Game.Set.Aa == 1; vp.Msaa3D = Game.Set.Aa == 2 ? Viewport.Msaa.Msaa2X : Viewport.Msaa.Disabled;
            vp.ScreenSpaceAA = Game.Set.Aa == 3 ? Viewport.ScreenSpaceAAEnum.Fxaa : Viewport.ScreenSpaceAAEnum.Disabled;
        }
        vp.MeshLodThreshold = q switch { 0 => 8f, 1 => 3f, 2 => 1f, _ => .5f };
        // view distance: the camera far plane, and tree/rock patches fade out before it (scaled from their own range)
        foreach (var c in GetTree().Root.FindChildren("*", "Camera3D", true, false)) if (c is Camera3D cam) cam.Far = FarPlane;
        float k = dist / 1200f * (q switch { 0 => .6f, 1 => .8f, _ => 1f });   // low presets pull scenery in too
        for (int i = Scenery.Count - 1; i >= 0; i--)
        {
            var (n, end) = Scenery[i]; if (!IsInstanceValid(n)) { Scenery.RemoveAt(i); continue; }
            n.VisibilityRangeEnd = Mathf.Max(Mathf.Min(end * Mathf.Clamp(k, .3f, 1.6f), dist), n.VisibilityRangeBegin > 0 ? n.VisibilityRangeBegin + 1f : 0f);   // far versions (SceneryLod) start at their begin
        }
    }

    /// <summary>The camera far plane for the view distance setting (metres).</summary>
    static float FarPlane => Mathf.Max(Game.Set.ViewDist + 200f, 600f);
    float _lastRealmT = -1f, _lastNight = -1f; Vector3 _sunRot = new(999, 999, 0); int _filterFixed;
    CameraAttributesPractical? _dof; float _dofFocus = -1f; bool _dofOn;
    /// <summary>
    /// Tilt-shift depth of field (data/look.json env): dof 1/0 on/off; the far blur starts dofFarStart metres behind the hero (focus =
    /// the camera's distance to the hero) and is full dofFarTransition metres later; dofNear 1/0 blurs things closer than dofNearDist to
    /// the camera (over dofNearTransition); dofAmount = blur strength; dofDungeon 0 = off in dungeons. Off in first person and on Low quality.
    /// </summary>
    void UpdateDof()
    {
        if (_dof == null) return;
        var pl = Player.Instance;
        bool on = LF("dof", 1f) > 0 && Game.Set.Quality >= 1 && !(pl?.Rig?.FirstPerson ?? false) && !(Dungeon.Active && LF("dofDungeon", 1f) <= 0);
        float focus = 6f;
        if (pl != null && GetViewport()?.GetCamera3D() is { } cam) focus = Mathf.Clamp(cam.GlobalPosition.DistanceTo(pl.GlobalPosition), 1f, 60f);
        if (on == _dofOn && Mathf.Abs(focus - _dofFocus) < .25f) return;
        _dofOn = on; _dofFocus = focus;
        _dof.DofBlurFarEnabled = on; _dof.DofBlurNearEnabled = on && LF("dofNear", 1f) > 0;
        _dof.DofBlurFarDistance = focus + LF("dofFarStart", 18f); _dof.DofBlurFarTransition = LF("dofFarTransition", 60f);
        _dof.DofBlurNearDistance = Mathf.Min(LF("dofNearDist", 1.2f), focus * .5f); _dof.DofBlurNearTransition = LF("dofNearTransition", 1f);
        _dof.DofBlurAmount = LF("dofAmount", .05f);
    }

    void UpdateVisuals(float dt, bool force)
    {
        using var _prof = Prof.Scope(Prof.WorldEnv);   // frame profiler (Prof.cs)
        UpdateDof();
        // ripple fix: the KayKit block tiles (Blocks.KkTile) and the pixel creature atlas use nearest-with-mipmaps filtering. Seen at a
        // grazing angle across a flat field of 0.5 m blocks, the plain (isotropic) mip choice drew moire waves and hard mip-step rings
        // round the camera that swam as it moved. Anisotropic filtering keeps the crisp pixels without them (look.json env anisoTiles).
        if (_filterFixed > Mats.Count) _filterFixed = 0;   // the list was cleared (looks reloaded)
        if (_filterFixed < Mats.Count && LF("anisoTiles", 1f) > 0)
        {
            for (; _filterFixed < Mats.Count; _filterFixed++)
            {
                var fm = Mats[_filterFixed].m;
                if (fm.TextureFilter == BaseMaterial3D.TextureFilterEnum.NearestWithMipmaps) fm.TextureFilter = BaseMaterial3D.TextureFilterEnum.NearestWithMipmapsAnisotropic;
                else if (fm.TextureFilter == BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps) fm.TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic;
            }
        }
        if (_suspend) return;
        // sun angle: noon at 0.5, midnight 0.0/1.0
        float ang = (TimeOfDay - 0.25f) * Mathf.Tau; float elev = Mathf.Sin(ang);
        // day fades out over a long twilight (sun from +0.25 to -0.12 elevation); dusk peaks as the sun touches the horizon
        float day = Smooth(-0.12f, 0.25f, elev), dusk = 1f - Smooth(0f, 0.3f, Mathf.Abs(elev - 0.02f));
        Night = (1 - day) * (1 - RealmT) + RealmT * 0.7f;
        CharRim.Set(Night, RealmT);
        Genshin.SetNight(Night);   // characters switch to their cooler night shadow colours
        // golden hour: bell over low-sun elevations (dawn/dusk bands only; zero at midday, night and in the shadow realm)
        float gold = (1f - Smooth(0f, .42f, Mathf.Abs(elev - .1f))) * (1f - RealmT);
        float sunS = Mathf.Clamp(Mathf.Abs(elev) * 0.9f + 0.1f, 0.06f, 1f) * (1f - gold * LF("goldLowSun", .3f));
        // ripple fix: the sun turned a hair every frame, so the shadow map was re-rasterised at a new angle every frame and every shadow edge
        // (and any leftover acne) shimmered and crawled across the world; now it only moves in steps of look.json env sunStep degrees
        var sunRot = new Vector3(-Mathf.RadToDeg(Mathf.Asin(Mathf.Clamp(sunS, 0.05f, 1f))), Mathf.RadToDeg(ang) + 90f, 0);
        float sunStep = LF("sunStep", .25f);
        if (force || sunStep <= 0 || Mathf.Max(Mathf.Abs(sunRot.X - _sunRot.X), Mathf.Abs(sunRot.Y - _sunRot.Y)) >= sunStep) { _sunRot = sunRot; Sun.RotationDegrees = sunRot; }
        // warm sunlight, more golden while the sun is low (morning and evening), orange at dusk (data/look.json sunNoon / sunLow / sunDusk)
        var dayCol = LC("sunNoon", "fff1dc").Lerp(LC("sunLow", "ffc98a"), 1f - Smooth(.12f, .6f, elev)).Lerp(LC("sunDusk", "ff8c4a"), dusk).Lerp(LC("goldSun", "ff9a40"), gold * day * .85f); var moon = LC("moonColor", "9fb2dc"); var shadowCol = LC("sunShadow", "b8b0ec");
        Sun.LightColor = dayCol.Lerp(moon, Smooth(.35f, 0f, day)).Lerp(shadowCol, RealmT);
        Sun.LightEnergy = Mathf.Lerp(LF("sunNight", .22f), LF("sunDay", 1.55f), day) * Mathf.Lerp(1f, LF("sunShadowMul", 1.05f), RealmT) * (1f - dusk * .25f * day) * Mathf.Lerp(1f, LF("goldSunMul", 1.45f), gold * day);
        var top = LC("nightTop", "02040d").Lerp(LC("dayTop", "2a64b8"), day).Lerp(LC("duskTop", "2d2f6e"), dusk * .55f).Lerp(LC("goldTop", "1e3a82"), gold * day * .6f).Lerp(LC("shadowTop", "0d0318"), RealmT);
        var hor = LC("nightHorizon", "0b1430").Lerp(LC("dayHorizon", "b5d3ec"), day).Lerp(LC("duskHorizon", "ff8048"), dusk * .5f).Lerp(LC("goldHorizon", "ff9a5c"), gold * day * .6f).Lerp(LC("shadowHorizon", "4a1450"), RealmT);
        float skyNight = Mathf.Clamp(1 - day, 0, 1) * (1 - RealmT);
        _sky.SetShaderParameter("top_col", top); _sky.SetShaderParameter("hor_col", hor);   // (ground_col: set below, once the fog colour is known)
        _sky.SetShaderParameter("dusk_col", LC("duskGlow", "ff6a3a")); _sky.SetShaderParameter("dusk", dusk * (1 - RealmT)); _sky.SetShaderParameter("night", skyNight);
        _sky.SetShaderParameter("sun_col", dayCol); _sky.SetShaderParameter("gold", gold * day);
        _cloudT += dt * LF("cloudSpeed", .006f); _sky.SetShaderParameter("wind", new Vector2(_cloudT, _cloudT * .35f));
        _env.FogLightColor = hor.Lerp(top, .25f).Lerp(new Color(.52f, .6f, .72f), .4f * day * (1 - RealmT)).Lerp(LC("goldFog", "f0a070"), gold * day * .55f).Lerp(LC("fogShadowColor", "5f5c7e"), RealmT);
        _env.FogSunScatter = LF("goldFogScatter", .55f) * gold * day;
        _env.GlowIntensity = LF("glowIntensity", .7f) + LF("goldGlow", .35f) * gold * day; _env.GlowHdrThreshold = Mathf.Lerp(LF("glowThreshold", 1f), LF("goldHdrThreshold", .9f), gold * day);   // (glowThreshold: only lights and the sun disc glow, not sunlit sand; 2026-12-06)
        _env.FogDensity = Mathf.Lerp(LF("fogDay", .0017f), LF("fogShadow", .0045f), RealmT);
        _env.AmbientLightColor = LC("ambientDayColor", "9eafc8").Lerp(LC("ambientNightColor", "38426f"), 1 - day).Lerp(new Color(.9f, .55f, .5f), dusk * .45f * (1f - gold * .7f)).Lerp(LC("goldAmbient", "7f93c4"), gold * day * .6f).Lerp(LC("ambientShadowColor", "8088b0"), RealmT);
        _env.AmbientLightEnergy = Mathf.Lerp(LF("ambientNight", .45f), LF("ambientDay", .62f), day) * Mathf.Lerp(1f, Mathf.Max(LF("ambientShadow", 1.25f), 0.6f * LF("ambientDay", .62f) / Mathf.Max(.01f, Mathf.Lerp(LF("ambientNight", .45f), LF("ambientDay", .62f), day))), RealmT);
        _env.AdjustmentSaturation = Mathf.Lerp(LF("saturation", 1.2f), LF("saturationShadow", .9f), RealmT);
        if (Lighting.On)
        {   // the day as keyframes (data/lighting.json, Lighting.cs): a warm, never-white sun, blue shadow fill, readable moonlit night.
            // Pulls the formula above toward the keys; fades out in the Shadow Realm (ShadowRealm.Look below has its own look). Rain still
            // dims and greys it after this, and the sun keeps turning in sunStep steps (the ripple fix is untouched).
            var k = Lighting.At(TimeOfDay); float w = Lighting.Mix * (1f - RealmT), ws = w * Lighting.SkyMix;
            Sun.LightColor = Sun.LightColor.Lerp(k.Sun, w); Sun.LightEnergy = Mathf.Lerp(Sun.LightEnergy, k.SunEnergy, w);
            _env.AmbientLightColor = _env.AmbientLightColor.Lerp(k.Ambient, w); _env.AmbientLightEnergy = Mathf.Lerp(_env.AmbientLightEnergy, k.AmbientEnergy, w);
            _env.FogLightColor = _env.FogLightColor.Lerp(k.Fog, w);
            // with SDFGI on (look.json gi) the shadowed ground is lit by the GI, not the ambient colour: the night keys raise it too (scenery bot 2026-12-05: night fill 1.1 -> 2.8 only lifted dark views from luma 14 to 20)
            if (k.GiEnergy >= 0) _env.SdfgiEnergy = Mathf.Lerp(LF("giEnergy", .9f), k.GiEnergy, w);
            _env.TonemapMode = (Godot.Environment.ToneMapper)Lighting.Tonemap;
            _env.TonemapExposure = Mathf.Lerp(LF("exposure", 1f), k.Exposure, w); _env.TonemapWhite = Mathf.Lerp(LF("white", 7f), k.White, w);
            _env.AdjustmentContrast = Mathf.Lerp(LF("contrast", 1.12f), k.Contrast, w); _env.AdjustmentBrightness = Mathf.Lerp(LF("brightness", 1f), k.Brightness, w);
            _env.AdjustmentSaturation = Mathf.Lerp(_env.AdjustmentSaturation, k.Saturation, w);
            top = top.Lerp(k.SkyTop, ws); hor = hor.Lerp(k.SkyHorizon, ws);
            _sky.SetShaderParameter("top_col", top); _sky.SetShaderParameter("hor_col", hor); _sky.SetShaderParameter("sun_col", dayCol.Lerp(k.Sun, w));
        }
        { float wr = Weather.Rain, wc = Weather.Cloud, wg = Mathf.Max(wr, wc * .5f);   // weather mood (Weather.cs): heavier cloud, dimmer cooler light, thicker fog
          // (look.json env rain*: how much rain dims the sun / fill light, thickens the fog and greys the colours; defaults = the old mood)
          _sky.SetShaderParameter("cover", Mathf.Lerp(LF("cloudCover", .48f), LF("rainCover", .95f), wc)); Sun.LightEnergy *= 1f - LF("rainSunDim", .25f) * wg; Sun.LightColor = Sun.LightColor.Lerp(LC("rainSunColor", "9eadc2"), .3f * wg);
          _env.AmbientLightEnergy *= 1f - LF("rainAmbientDim", .2f) * wg; _env.AmbientLightColor = _env.AmbientLightColor.Lerp(LC("rainAmbientColor", "808c9e"), .3f * wg); _env.FogDensity *= 1f + LF("rainFog", .8f) * wg;
          _env.FogLightColor = _env.FogLightColor.Lerp(LC("rainFogColor", "66758a"), .45f * wg); _env.AdjustmentSaturation *= 1f - LF("rainDesaturate", .15f) * wg;
          // lightning before thunder (Weather.Flash 0..1, decays): a brief cold-white wash over the ambient light
          if (Weather.Flash > .01f) { _env.AmbientLightEnergy += 1.6f * Weather.Flash; _env.AmbientLightColor = _env.AmbientLightColor.Lerp(new Color(.85f, .9f, 1f), Weather.Flash); } }
        {   // A-05, the pale band where the view distance ends: the camera's far plane cuts the ground and the sea off, and what showed behind the
            // cut was the sky just under the horizon, which was the bright horizon colour (it only darkened 5% per 0.01 of slope). Now the sky
            // under the horizon is the colour far ground has once the fog has taken it (fog colour mixed with the horizon, as aerial perspective
            // does), reached within belowRate (data/look.json sky), and the fog is at least farFog thick at the far plane (env; no change at the
            // default 1200 m view distance, thicker only at short view distances), so the cut edge and what is behind it look the same.
            _env.FogDensity = Mathf.Max(_env.FogDensity, LF("farFog", 1.2f) / FarPlane);
            _sky.SetShaderParameter("ground_col", _env.FogLightColor.Lerp(hor, LF("belowSkyMix", .5f))); _sky.SetShaderParameter("below_rate", LF("belowRate", 40f));
        }
        { // god rays: forward-scattering volumetric haze + stronger sun volumetric energy in the gold band (quality >= 2, fades with rain)
          float baseVol = LF("volFog", .004f);
          float gr = (Game.Set.Quality >= 2 && baseVol > 0 && LF("godrays", 1f) > 0) ? gold * day * (TimeOfDay < .5f ? LF("godraysMorning", .6f) : 1f) * (1f - Mathf.Clamp(Weather.Rain, 0f, 1f) * .8f) : 0f;
          _env.VolumetricFogDensity = baseVol + LF("godraysDensity", .004f) * gr;
          _env.VolumetricFogAnisotropy = Mathf.Lerp(.6f, LF("godraysAniso", .7f), gr);
          _env.VolumetricFogLength = Mathf.Lerp(160f, LF("godraysLength", 120f), gr);
          Sun.LightVolumetricFogEnergy = LF("sunShafts", 1.2f) + LF("godraysEnergy", 2f) * gr; }
        ShadowRealm.Look(_env, _sky, Sun, RealmT);   // 2026-12-05: the Shadow Realm's own sky, fog and light (data/shadow.json look)
        Underwater.Env(_env);   // the camera under water: thick blue fog (Water.cs, F-20)
        DevLook.Apply(_env, Sun);   // 2026-12-06: the dev colour panel's grade (/look, F7; data/look.json "grade") over the finished look
        if (force || Mathf.Abs(RealmT - _lastRealmT) > 0.001f)
        {
            _lastRealmT = RealmT; _terrMat.SetShaderParameter("realm_t", RealmT);
            foreach (var fm in Flora.Materials) fm.SetShaderParameter("realm_t", RealmT);
            foreach (var sm in RealmShaders) sm.SetShaderParameter("realm_t", RealmT);
            foreach (var (m, l, d) in Mats) m.AlbedoColor = l.Lerp(d, RealmT);
        }
        if (force || Mathf.Abs(Night - _lastNight) > 0.002f)
        {
            _lastNight = Night;
            WindowMat.EmissionEnergyMultiplier = Night * 3.4f; WindowMat.Emission = new Color(1, .75f, .4f).Lerp(new Color(.7f, .45f, 1f), RealmT);
            LampMat.EmissionEnergyMultiplier = .15f + Night * 3f; LampMat.Emission = WindowMat.Emission;
        }
        // lamps light the volumetric fog (their halo) only within torches.fogNear of the camera (data/perf.json): the night had ~75 lamps and
        // torches all injected into the fog froxels, most too far off for the halo to show
        var camL = GetViewport()?.GetCamera3D(); float fogN = PerfCfg.F("torches.fogNear", 30f);
        foreach (var (lt, e, realm) in Lamps)
        {
            bool realmOk = realm < 0 || (realm == 1 && RealmT > .5f) || (realm == 0 && RealmT < .5f);
            float en = !realmOk ? 0f : e >= 0 ? e * Mathf.Clamp(Night * 1.6f, 0, 1) : -e;
            bool vis = en > 0.01f;
            if (lt.Visible != vis) lt.Visible = vis;   // hidden lights drop out of the light clusters entirely
            if (vis && Mathf.Abs(lt.LightEnergy - en) > 0.005f) lt.LightEnergy = en;
            if (vis && camL != null && fogN > 0) { float fe = lt.GlobalPosition.DistanceSquaredTo(camL.GlobalPosition) < fogN * fogN ? 1f : 0f; if (lt.LightVolumetricFogEnergy != fe) lt.LightVolumetricFogEnergy = fe; }
        }
    }

    public void SetDungeonLook(bool on, Color? ambient = null)
    {
        CharRim.Set(1f, 0f, on);
        if (on)
        {
            if (!_dungSaved)
            {
                _dungSaved = true;
                _sv = (_env.VolumetricFogEnabled, _env.VolumetricFogDensity, _env.VolumetricFogAlbedo, _env.VolumetricFogEmission, _env.VolumetricFogLength, _env.VolumetricFogDetailSpread, _env.VolumetricFogGIInject, _env.FogHeight, _env.FogHeightDensity);
            }
            _env.BackgroundMode = Godot.Environment.BGMode.Color; _env.BackgroundColor = LC("dungeonBackground", "050408"); _env.AmbientLightSource = Godot.Environment.AmbientSource.Color; _env.AmbientLightColor = LC("dungeonAmbientColor", "8fa0d0").Lerp((ambient ?? new Color(.5f, .5f, .6f)).Lightened(.5f), .2f); _env.AmbientLightEnergy = LF("dungeonAmbient", 3.2f);
            _env.FogDensity = LF("dungeonFogDensity", .004f); _env.FogLightColor = LC("dungeonFogColor", "3a3a52"); _suspend = true;
            if (!_ssaoSaved) { _ssaoSaved = true; _ssaoSv = _env.SsaoIntensity; }
            _env.SsaoIntensity = LF("dungeonSsao", .5f);
            if (Game.Set.Quality >= 2)   // volumetric fog is costly: only on medium+ quality
            {
                _env.VolumetricFogEnabled = true; _env.VolumetricFogDensity = LF("dungeonVolDensity", .008f); _env.VolumetricFogAlbedo = new Color(.75f, .75f, .85f); _env.VolumetricFogEmission = new Color(0, 0, 0);
                _env.VolumetricFogLength = 40f; _env.VolumetricFogDetailSpread = .8f; _env.VolumetricFogGIInject = 0f;
            }
            _env.FogHeight = 1.2f; _env.FogHeightDensity = .08f;   // ground-hugging mist
        }
        else
        {
            _env.BackgroundMode = Godot.Environment.BGMode.Sky; _suspend = false;
            if (_ssaoSaved) { _ssaoSaved = false; _env.SsaoIntensity = _ssaoSv; }
            if (_dungSaved)
            {
                _dungSaved = false;
                _env.VolumetricFogEnabled = _sv.en; _env.VolumetricFogDensity = _sv.dens; _env.VolumetricFogAlbedo = _sv.alb; _env.VolumetricFogEmission = _sv.emi; _env.VolumetricFogLength = _sv.len;
                _env.VolumetricFogDetailSpread = _sv.det; _env.VolumetricFogGIInject = _sv.gi; _env.FogHeight = _sv.fh; _env.FogHeightDensity = _sv.fhd;
            }
        }
    }
    bool _dungSaved, _ssaoSaved; float _ssaoSv;
    (bool en, float dens, Color alb, Color emi, float len, float det, float gi, float fh, float fhd) _sv;
    bool _suspend;
}
