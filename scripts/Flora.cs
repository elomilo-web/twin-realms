using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>Scenery ground cover: wind-swept grass, ferns, bushes and pebbles. Scattered per chunk from data/flora.json,
/// drawn as MultiMeshes that only render near the camera (visibility range), no collisions.</summary>
public static class Flora
{
    const string GrassShader = @"
shader_type spatial;
render_mode cull_disabled;
uniform float realm_t = 0.0;
uniform float wind = 1.0;
uniform float sway = 0.22;
varying float h;
global uniform float wind_strength;
global uniform float wind_wave;   // travelling gust front strength (look.json env windWave; WorldEnv sets it)
global uniform vec4 vox_rect;   // the block world's square: no grass over the blocks (it would float over dug holes)
void vertex(){
  h = UV.y;
  vec3 o0 = MODEL_MATRIX[3].xyz; if (o0.x > vox_rect.x && o0.z > vox_rect.y && o0.x < vox_rect.z && o0.z < vox_rect.w) VERTEX *= 0.0;
  vec3 wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
  float t = TIME * 1.7;
  float gust = sin(t * 0.37 + wp.x * 0.045 + wp.z * 0.03) * 0.5 + 0.5;
  float s = sin(t + wp.x * 0.35 + wp.z * 0.22) * 0.6 + sin(t * 2.3 + wp.x * 1.1 + wp.z * 0.7) * 0.25;
  float wave = pow(sin((dot(wp.xz, vec2(0.89, 0.46)) - TIME * 3.0) * 0.2513) * 0.5 + 0.5, 3.0) * wind_wave;
  vec3 off = vec3(s * 0.8 + 0.35, 0.0, s * 0.45) * h * h * sway * wind * wind_strength * (0.5 + gust + wave * 0.8);
  mat3 im = inverse(mat3(MODEL_MATRIX));
  VERTEX += im * off;
  NORMAL = normalize(im * vec3(0.0, 1.0, 0.0));
}
void fragment(){
  vec3 base = COLOR.rgb * mix(0.45, 1.0, h);   // dark roots, tips no brighter than the colour (brighter tips burned out to pale yellow in sunlight)
  float l = dot(base, vec3(0.33));
  vec3 sh = vec3(l * 0.45, l * 0.32, l * 0.9) + vec3(0.02, 0.0, 0.06);
  ALBEDO = mix(base, sh, realm_t);
  EMISSION = realm_t * vec3(0.25, 0.75, 0.85) * h * h * 0.35;
  ROUGHNESS = 0.95; SPECULAR = 0.05;   // matte blades (the default highlight made the tips look pale and glossy)
  BACKLIGHT = vec3(0.1, 0.16, 0.04) * h * (1.0 - realm_t);
}";

    // Grass blades: curved, tapered blades whose roots take the colour of the ground texture under them (so a meadow reads as one
    // surface from afar), darker at the base, lit through from behind, with travelling wind gusts. Far blades shrink into the ground
    // instead of popping out.
    // Procedural bush: the grass shader, but the sway height comes from the vertex height above the instance origin (the sphere UVs are no use), faster flutter
    static readonly string BushShader = GrassShader.Replace("h = UV.y;", "h = clamp(VERTEX.y / 1.1, 0.0, 1.0);").Replace("float s = sin(t + ", "float s = sin(t * 1.6 + ");

    const string BladeShader = @"
shader_type spatial;
render_mode cull_disabled;
uniform float realm_t = 0.0;
uniform float wind = 1.0;
uniform float sway = 0.3;
uniform float range = 100.0;
uniform sampler2D ground_tex : source_color, filter_linear_mipmap, repeat_enable;
uniform float ground_tile = 3.5;
uniform vec3 ground_tint : source_color = vec3(1.0);
uniform float root_blend = 0.75;
varying float h;
varying vec3 root_col;
global uniform float wind_strength;
global uniform float wind_wave;   // travelling gust front strength (look.json env windWave; WorldEnv sets it)
global uniform vec4 vox_rect;   // the block world's square: no grass over the blocks
uniform float vox_cut = 1.0;    // 0 on the block world's own tufts (BlockWorld.TuftMat), which live inside the square
float h21(vec2 p){ return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
float vn(vec2 p){ vec2 i = floor(p); vec2 f = fract(p); f = f*f*(3.0-2.0*f); return mix(mix(h21(i), h21(i+vec2(1.0,0.0)), f.x), mix(h21(i+vec2(0.0,1.0)), h21(i+vec2(1.0,1.0)), f.x), f.y); }
void vertex(){
  h = UV.y;
  vec3 origin = MODEL_MATRIX[3].xyz;
  float d = distance(origin, CAMERA_POSITION_WORLD);
  float keep = 1.0 - smoothstep(range * 0.55, range, d);
  if (vox_cut > 0.5 && origin.x > vox_rect.x && origin.z > vox_rect.y && origin.x < vox_rect.z && origin.z < vox_rect.w) keep = 0.0;
  VERTEX.y *= keep;
  vec3 wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
  float t = TIME;
  // big slow gusts rolling across the field + small fast flutter per blade
  float gust = vn(wp.xz * 0.05 + vec2(t * 0.35, t * 0.12));
  float flutter = sin(t * 3.1 + wp.x * 1.7 + wp.z * 1.3 + UV.x * 6.0) * 0.18;
  vec2 dir = normalize(vec2(1.0, 0.45));
  float wave = pow(sin((dot(wp.xz, vec2(0.89, 0.46)) - TIME * 3.0) * 0.2513) * 0.5 + 0.5, 3.0) * wind_wave;   // travelling gust front: ~25 m long, ~3 m/s
  float bend = (0.25 + gust * 1.1 + flutter + wave * 0.9) * sway * wind * wind_strength;
  vec3 off = vec3(dir.x, 0.0, dir.y) * bend * h * h;
  off.y = -bend * bend * h * h * 0.35;
  VERTEX += inverse(mat3(MODEL_MATRIX)) * off;
  // soft normals: mostly up, a little of the blade's own facing (no harsh per-blade facets)
  vec3 up = normalize(inverse(mat3(MODEL_MATRIX)) * vec3(0.0, 1.0, 0.0));
  NORMAL = normalize(mix(NORMAL, up, 0.7));
  root_col = textureLod(ground_tex, origin.xz / ground_tile, 7.0).rgb * ground_tint;
}
void fragment(){
  vec3 tip = COLOR.rgb;
  vec3 base = mix(root_col, tip, smoothstep(0.0, 1.0, h) * (1.0 - root_blend * (1.0 - h)));
  base *= mix(0.62, 1.0, smoothstep(0.0, 0.6, h));                       // self-shadow deep in the clump
  float l = dot(base, vec3(0.33));
  vec3 sh = vec3(l * 0.45, l * 0.32, l * 0.9) + vec3(0.02, 0.0, 0.06);
  ALBEDO = mix(base, sh, realm_t);
  EMISSION = realm_t * vec3(0.25, 0.75, 0.85) * h * h * 0.35;
  ROUGHNESS = 0.85; SPECULAR = 0.12;
  BACKLIGHT = base * 0.55 * h * (1.0 - realm_t);                          // sun shining through the blades
  AO = mix(0.5, 1.0, h); AO_LIGHT_AFFECT = 0.4;
}";

    public static readonly List<ShaderMaterial> Materials = new();

    static bool _windReg;
    /// <summary>Registers the global shader uniform wind_strength (default 1); Ambient drives it. Safe to call repeatedly.</summary>
    public static void EnsureWind()
    {
        if (_windReg) return; _windReg = true;
        RenderingServer.GlobalShaderParameterAdd("wind_strength", RenderingServer.GlobalShaderParameterType.Float, 1.0f);
        // the travelling gust front (a sharp band every 25 m rolling over every blade, bush and tree at once) read as a light ripple
        // sweeping the whole world (2026-12-05); its strength is look.json env windWave (0.35; 1 = the old full front)
        RenderingServer.GlobalShaderParameterAdd("wind_wave", RenderingServer.GlobalShaderParameterType.Float, 0.35f);
    }

    const string LeafShader = @"
shader_type spatial;
render_mode CULLMODE;
uniform sampler2D albedo_tex : source_color, filter_linear_mipmap, repeat_enable;
uniform vec4 albedo : source_color = vec4(1.0);
uniform vec2 uv_scale = vec2(1.0);
uniform vec2 uv_off = vec2(0.0);
uniform float scissor = 0.5;
uniform float use_vcol = 0.0;
uniform float rough = 0.9;
uniform float spec = 0.3;
uniform float tree_h = 8.0;
uniform float amp = 0.12;
uniform float lean_amp = 0.2;
uniform float flut = 1.0;
global uniform float wind_strength;
global uniform float wind_wave;   // travelling gust front strength (look.json env windWave; WorldEnv sets it)
void vertex(){
  vec3 o = MODEL_MATRIX[3].xyz;
  float ph = o.x * 0.37 + o.z * 0.53;
  float hh = clamp(VERTEX.y / tree_h, 0.0, 1.0);
  vec3 wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
  float t = TIME;
  float wave = pow(sin((dot(wp.xz, vec2(0.89, 0.46)) - t * 3.0) * 0.2513) * 0.5 + 0.5, 3.0) * wind_wave;
  float lean = sin(t * 0.45 + ph) * 0.6 + 0.4 + wave * 0.9;   // slow whole-canopy lean, pushed by gust fronts
  vec3 off = vec3(0.89, 0.0, 0.46) * lean * lean_amp * hh * hh;
  off += vec3(sin(t * 1.9 * flut + ph + wp.x * 0.8 + wp.y * 0.6), sin(t * 1.4 * flut + ph * 1.3 + wp.z * 0.7) * 0.4, sin(t * 2.3 * flut + ph * 0.7 + wp.z * 0.9 + wp.y * 0.5)) * amp * hh * (0.6 + wave * 0.8);
  off *= wind_strength;
  VERTEX += inverse(mat3(MODEL_MATRIX)) * off;
}
void fragment(){
  vec4 a = texture(albedo_tex, UV * uv_scale + uv_off) * albedo;
  vec3 c = a.rgb; if (use_vcol > 0.5) c *= COLOR.rgb;
  ALBEDO = c; ALPHA = a.a; ALPHA_SCISSOR_THRESHOLD = scissor;
  ROUGHNESS = rough; SPECULAR = spec;
}";
    static readonly Dictionary<Mesh, Mesh> _windy = new();
    static readonly Dictionary<Material, ShaderMaterial> _leafMats = new();
    /// <summary>Dev (World Lab pick): the source mesh a swaying copy was made from (itself when it is not one).</summary>
    public static Mesh WindySource(Mesh m) { foreach (var (s, w) in _windy) if (w == m) return s; return m; }

    /// <summary>A copy of a tree mesh whose leaf surfaces use the swaying leaf shader (trunks untouched). Cached per source mesh.</summary>
    public static Mesh Windy(Mesh src)
    {
        if (_windy.TryGetValue(src, out var done)) return done;
        if (src is not ArrayMesh am) return _windy[src] = src;
        EnsureWind();
        var copy = (ArrayMesh)am.Duplicate(); float th = Mathf.Max(am.GetAabb().End.Y, 1f);
        for (int i = 0; i < copy.GetSurfaceCount(); i++)
        {
            if (copy.SurfaceGetMaterial(i) is not StandardMaterial3D sm) continue;
            string n = sm.ResourceName.ToLowerInvariant();
            if (!(n.Contains("lea") || n.Contains("foliage") || n.Contains("needle") || n.Contains("canopy") || n.Contains("bush") || n.Contains("shrub") || n.Contains("atlas"))) continue;
            if (!_leafMats.TryGetValue(sm, out var m))
            {
                m = new ShaderMaterial { Shader = new Shader { Code = LeafShader.Replace("CULLMODE", sm.CullMode == BaseMaterial3D.CullModeEnum.Back ? "cull_back" : "cull_disabled") } };
                if (sm.AlbedoTexture != null) m.SetShaderParameter("albedo_tex", sm.AlbedoTexture);
                m.SetShaderParameter("albedo", sm.AlbedoColor);
                m.SetShaderParameter("uv_scale", new Vector2(sm.Uv1Scale.X, sm.Uv1Scale.Y)); m.SetShaderParameter("uv_off", new Vector2(sm.Uv1Offset.X, sm.Uv1Offset.Y));
                m.SetShaderParameter("scissor", sm.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor ? sm.AlphaScissorThreshold : 0.001f);
                m.SetShaderParameter("use_vcol", sm.VertexColorUseAsAlbedo ? 1f : 0f);
                m.SetShaderParameter("rough", sm.Roughness); m.SetShaderParameter("spec", sm.MetallicSpecular);
                _leafMats[sm] = m;
            }
            var mm = (ShaderMaterial)m.Duplicate(); mm.SetShaderParameter("tree_h", th); bool small = th < 3.5f;   // bushes and shrubs: gentler, quicker flutter
            mm.SetShaderParameter("amp", small ? .06f : Mathf.Clamp(th * 0.012f, .08f, .15f)); mm.SetShaderParameter("lean_amp", small ? .05f : .2f); mm.SetShaderParameter("flut", small ? 1.6f : 1f);
            copy.SurfaceSetMaterial(i, mm);
        }
        return _windy[src] = copy;
    }

    static ShaderMaterial BladeMat(JsonElement e)
    {
        EnsureWind();
        var m = new ShaderMaterial { Shader = new Shader { Code = BladeShader } };
        m.SetShaderParameter("sway", JsonUtil.F(e, "sway", .3f)); m.SetShaderParameter("wind", JsonUtil.F(e, "wind", 1f)); m.SetShaderParameter("range", JsonUtil.F(e, "range", 100f));
        const string tex = "res://assets/textures/terrain/grass_col.jpg";
        if (ResourceLoader.Exists(tex)) m.SetShaderParameter("ground_tex", GD.Load<Texture2D>(tex));
        // match the terrain: same tile size and tint as data/look.json terrain.grass_*
        using (var ld = JsonUtil.Load("res://data/look.json"))
            if (ld.RootElement.TryGetProperty("terrain", out var tc))
            {
                m.SetShaderParameter("ground_tile", JsonUtil.F(tc, "grass_tile", 3.5f));
                string tint = JsonUtil.S(tc, "grass_tint"); if (tint != "") m.SetShaderParameter("ground_tint", Color.FromHtml(tint));
            }
        Materials.Add(m); return m;
    }

    /// <summary>Dev menu / World Lab: the grass roots take look.json terrain.grass_tile / grass_tint again (no rebuild).</summary>
    public static void ApplyGroundLook(Dictionary<string, Variant> terrain)
    {
        foreach (var l in Layers)
        {
            if (!l.Grass || l.Mat is not ShaderMaterial m) continue;
            if (terrain.TryGetValue("grass_tile", out var t)) m.SetShaderParameter("ground_tile", t);
            if (terrain.TryGetValue("grass_tint", out var c)) m.SetShaderParameter("ground_tint", c);
        }
    }

    /// <summary>A clump of curved, tapered blades (segments bend more toward the tip). UV.y = 0 root .. 1 tip, UV.x = a per-blade random.</summary>
    static ArrayMesh Blades(int blades, float h0, float h1, float radius, System.Random r)
    {
        var st = new SurfaceTool(); st.Begin(Mesh.PrimitiveType.Triangles);
        const int Seg = 5;
        float F() => (float)r.NextDouble();
        for (int i = 0; i < blades; i++)
        {
            float a = F() * Mathf.Tau, rr = Mathf.Sqrt(F()) * radius, face = F() * Mathf.Tau, id = F();
            float ht = Mathf.Lerp(h0, h1, F() * F() * .6f + F() * .4f), w = .012f + F() * .014f, lean = .15f + F() * .45f;
            var root = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * rr;
            var dir = new Vector3(Mathf.Cos(face), 0, Mathf.Sin(face)); var side = new Vector3(-dir.Z, 0, dir.X);
            Vector3 P(float t) => root + dir * lean * ht * t * t + Vector3.Up * ht * (t - lean * lean * t * t * .3f);
            float W(float t) => w * Mathf.Pow(1 - t, .7f);
            for (int s = 0; s < Seg; s++)
            {
                float t0 = s / (float)Seg, t1 = (s + 1) / (float)Seg;
                Vector3 a0 = P(t0) - side * W(t0), b0 = P(t0) + side * W(t0), a1 = P(t1) - side * W(t1), b1 = P(t1) + side * W(t1);
                void V(Vector3 v, float t) { st.SetUV(new Vector2(id, t)); st.AddVertex(v); }
                if (s == Seg - 1) { V(a0, t0); V(b0, t0); V(P(1), 1); }
                else { V(a0, t0); V(b0, t0); V(a1, t1); V(b0, t0); V(b1, t1); V(a1, t1); }
            }
        }
        st.GenerateNormals(); return st.Commit();
    }

    static ShaderMaterial Mat(float sway, float wind, string code = GrassShader)
    {
        EnsureWind();
        var m = new ShaderMaterial { Shader = new Shader { Code = code } };
        m.SetShaderParameter("sway", sway); m.SetShaderParameter("wind", wind); Materials.Add(m); return m;
    }

    // ---------------------------------------------------------------- meshes (UV.y = 0 at the root, 1 at the tip, for sway and shading)
    static ArrayMesh GrassClump(int blades, System.Random r)
    {
        var st = new SurfaceTool(); st.Begin(Mesh.PrimitiveType.Triangles);
        for (int i = 0; i < blades; i++)
        {
            float a = (float)(r.NextDouble() * Mathf.Tau), off = (float)r.NextDouble() * 0.22f, w = 0.022f + (float)r.NextDouble() * 0.02f, ht = 0.7f + (float)r.NextDouble() * 0.5f, lean = 0.12f + (float)r.NextDouble() * 0.25f;
            var dir = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)); var side = new Vector3(-dir.Z, 0, dir.X);
            var root = dir * off; var tip = root + dir * lean * ht + Vector3.Up * ht;
            st.SetUV(new Vector2(0, 0)); st.AddVertex(root - side * w);
            st.SetUV(new Vector2(1, 0)); st.AddVertex(root + side * w);
            st.SetUV(new Vector2(.5f, 1)); st.AddVertex(tip);
        }
        st.GenerateNormals(); return st.Commit();
    }
    static ArrayMesh Fern(int leaves, System.Random r)
    {
        var st = new SurfaceTool(); st.Begin(Mesh.PrimitiveType.Triangles);
        for (int i = 0; i < leaves; i++)
        {
            float a = i / (float)leaves * Mathf.Tau + (float)r.NextDouble() * 0.4f; var dir = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)); var side = new Vector3(-dir.Z, 0, dir.X);
            float len = 0.8f + (float)r.NextDouble() * 0.3f;
            var p0 = Vector3.Zero; var p1 = dir * len * 0.45f + Vector3.Up * 0.45f; var p2 = dir * len + Vector3.Up * 0.2f;
            // a frond: two triangles that widen in the middle and arch down at the tip
            st.SetUV(new Vector2(0, 0)); st.AddVertex(p0); st.SetUV(new Vector2(0, .6f)); st.AddVertex(p1 - side * 0.13f); st.SetUV(new Vector2(0, 1)); st.AddVertex(p2);
            st.SetUV(new Vector2(0, 0)); st.AddVertex(p0); st.SetUV(new Vector2(0, 1)); st.AddVertex(p2); st.SetUV(new Vector2(0, .6f)); st.AddVertex(p1 + side * 0.13f);
        }
        st.GenerateNormals(); return st.Commit();
    }
    static ArrayMesh Bush()
    {
        var st = new SurfaceTool(); st.Begin(Mesh.PrimitiveType.Triangles);
        void Ball(Vector3 c, float rad) { var s = new SphereMesh { Radius = rad, Height = rad * 1.6f, RadialSegments = 7, Rings = 4 }; st.AppendFrom(s, 0, new Transform3D(Basis.Identity, c)); }
        Ball(new Vector3(0, .45f, 0), .6f); Ball(new Vector3(.45f, .35f, .15f), .42f); Ball(new Vector3(-.4f, .33f, -.1f), .45f); Ball(new Vector3(.05f, .7f, -.2f), .38f);
        return st.Commit();
    }

    // ---------------------------------------------------------------- build
    public class Layer { public string Key = ""; public int Per; public float Range, MinH, MaxH, S0 = 1, S1 = 1; public Color[] Cols = { Colors.Green }; public bool ForestOnly, Shadows, Flat, Grass; public int BasePer; public float BaseRange; public JsonElement E; public Mesh Mesh = null!; public Material Mat = null!; }
    public static readonly List<Layer> Layers = new();
    public static float Chunk = 32f; static int _seed = 4242;
    /// <summary>The grass clump and its material (sky islands scatter the same grass).</summary>
    public static Mesh? GrassMesh; public static ShaderMaterial? GrassMat;

    /// <summary>Loads the layers and adds the streamer: ground cover is built in 32 m chunks around the camera and dropped behind it,
    /// so it covers every land without holding the whole world in memory.</summary>
    public static void Build(Node3D parent)
    {
        Layers.Clear();
        using var doc = JsonUtil.Load("res://data/flora.json"); var root = doc.RootElement;
        Chunk = JsonUtil.F(root, "chunk", 32); _seed = (int)JsonUtil.F(root, "seed", 4242); var rnd = new System.Random(_seed);
        Layer L(string k, string sizeKey)
        {
            var e = root.GetProperty(k); var l = new Layer { Key = k, Per = (int)JsonUtil.F(e, "per"), Range = JsonUtil.F(e, "range", 60), MinH = JsonUtil.F(e, "minH", 1.5f), MaxH = JsonUtil.F(e, "maxH", 30), ForestOnly = e.TryGetProperty("forestOnly", out var fo) && fo.GetBoolean(), E = e.Clone() };
            if (e.TryGetProperty(sizeKey, out var sz)) { l.S0 = sz[0].GetSingle(); l.S1 = sz[1].GetSingle(); }
            var cl = new List<Color>(); if (e.TryGetProperty("colors", out var cs)) foreach (var c in cs.EnumerateArray()) cl.Add(Color.FromHtml(c.GetString()!)); if (cl.Count > 0) l.Cols = cl.ToArray();
            return l;
        }
        var grass = L("grass", "height");
        grass.Mesh = Blades((int)JsonUtil.F(grass.E, "blades", 24), grass.S0, grass.S1, JsonUtil.F(grass.E, "radius", .3f), rnd); grass.S0 = grass.S1 = 1f;   // heights are built into the blades
        grass.Mat = GrassMat = BladeMat(grass.E); GrassMesh = grass.Mesh; grass.Grass = true; Layers.Add(grass);
        if (root.TryGetProperty("grassTall", out _))
        {
            var tall = L("grassTall", "height"); tall.Mesh = Blades((int)JsonUtil.F(tall.E, "blades", 14), tall.S0, tall.S1, JsonUtil.F(tall.E, "radius", .22f), rnd); tall.S0 = tall.S1 = 1f;
            tall.Mat = BladeMat(tall.E); tall.Grass = true; Layers.Add(tall);
        }
        var fern = L("fern", "size"); fern.Mesh = Fern((int)JsonUtil.F(fern.E, "leaves", 7), rnd); fern.Mat = Mat(0.12f, 1f); if (fern.Per > 0) Layers.Add(fern);
        var bush = L("bush", "size"); bush.Mesh = Bush(); bush.Mat = Mat(0.06f, 1f, BushShader); bush.Shadows = true; if (bush.Per > 0) Layers.Add(bush);
        var stone = L("stone", "size"); stone.Mesh = new SphereMesh { Radius = 1, Height = 1.3f, RadialSegments = 6, Rings = 3 }; stone.Flat = true;
        var sMat = World.Mat(new Color(.55f, .54f, .52f), new Color(.2f, .17f, .26f), 1f); sMat.VertexColorUseAsAlbedo = true; stone.Mat = sMat; if (stone.Per > 0) Layers.Add(stone);
        foreach (var l in Layers) { l.BasePer = l.Per; l.BaseRange = l.Range; }
        parent.AddChild(new FloraField { Name = "Flora" });
        ApplyQuality();
    }

    /// <summary>Settings > Display: grass amount and the quality preset thin the grass and pull its draw distance in; the field rebuilds around the camera.</summary>
    public static void ApplyQuality()
    {
        if (Layers.Count == 0) return;
        int q = Game.Set.Quality; float amt = Game.Set.Grass, dens = q switch { 0 => .3f, 1 => .55f, 2 => .85f, _ => 1f }, reach = q switch { 0 => .5f, 1 => .65f, 2 => .85f, _ => 1f };
        float other = q switch { 0 => .55f, 1 => .8f, _ => 1f };   // ferns, bushes and stones thin out on the low presets too
        foreach (var l in Layers)
        {
            l.Per = l.Grass ? (int)(l.BasePer * amt * dens) : (int)(l.BasePer * other); l.Range = l.BaseRange * (l.Grass ? reach : Mathf.Max(reach, other));
            if (l.Mat is ShaderMaterial sm && l.Grass) sm.SetShaderParameter("range", l.Range);
        }
        FloraField.I?.Reset();
    }

    /// <summary>One chunk of ground cover: every layer scattered with a seed of its own (the same on every machine and every visit).</summary>
    public static Node3D BuildChunk(int cx, int cz)
    {
        var holder = new Node3D { Name = $"c{cx}_{cz}" };
        float x0 = cx * Chunk, z0 = cz * Chunk;
        if (World.GroundAt(x0 + Chunk / 2, z0 + Chunk / 2) < -2f && World.GroundAt(x0, z0) < -2f && World.GroundAt(x0 + Chunk, z0 + Chunk) < -2f) return holder;   // open sea
        var r = new System.Random(unchecked(_seed * 73856093 ^ cx * 19349663 ^ cz * 83492791));
        foreach (var l in Layers) Scatter(holder, l, x0, z0, Chunk, r);
        return holder;
    }

    static readonly List<Transform3D> _xs = new(); static readonly List<Color> _cs = new();
    static void Scatter(Node3D holder, Layer l, float x0, float z0, float chunk, System.Random r)
    {
        // (cleared scratch lists, main thread only, and one buffer set instead of two engine calls per plant: round 24 allocation cut;
        // flora led 36 GC-paused frames, the collections landing in its scope)
        var xs = _xs; var cs = _cs; xs.Clear(); cs.Clear(); float F() => (float)r.NextDouble();
        bool home = Mathf.Abs(x0) < World.Half && Mathf.Abs(z0) < World.Half;
        for (int i = 0; i < l.Per; i++)
        {
            float x = x0 + F() * chunk, z = z0 + F() * chunk, keep = F(), h = World.GroundAt(x, z);
            if (h < l.MinH || h > l.MaxH) continue;
            if (Mathf.Abs(World.GroundAt(x + 1, z) - World.GroundAt(x - 1, z)) > 1.3f || Mathf.Abs(World.GroundAt(x, z + 1) - World.GroundAt(x, z - 1)) > 1.3f) continue; // cliffs
            var tint = Colors.White;
            if (home) { if (World.RoadDist(x, z) < 2.6f || InPlaza(x, z)) continue; }
            else { float dens = Lands.CoverAt(x, z, h, l.Grass, out tint); if (keep > dens) continue; }
            if (l.ForestOnly && World.Fbm(x * .02f + 3, z * .02f + 9, 3) < .42f) continue;          // same noise that places the trees
            float s = Mathf.Lerp(l.S0, l.S1, F());
            var sc = l.Flat ? new Vector3(s * (0.8f + F() * 0.6f), s * 0.6f, s * (0.8f + F() * 0.6f)) : new Vector3(s, s * (0.85f + F() * 0.3f), s);
            xs.Add(new Transform3D(Basis.FromEuler(new Vector3(0, F() * Mathf.Tau, 0)).Scaled(sc), new Vector3(x, h - 0.03f, z)));
            var c = l.Cols[r.Next(l.Cols.Length)]; float v = 0.9f + F() * 0.2f; cs.Add(new Color(c.R * v * tint.R, c.G * v * tint.G, c.B * v * tint.B));
        }
        if (xs.Count == 0) return;
        var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, Mesh = l.Mesh, InstanceCount = xs.Count };
        var buf = new float[xs.Count * 16];   // 12 transform floats by rows + 4 colour floats each
        for (int i = 0; i < xs.Count; i++)
        {
            var t = xs[i]; var b = t.Basis; int o = i * 16; var cl = cs[i];
            buf[o] = b.Row0.X; buf[o + 1] = b.Row0.Y; buf[o + 2] = b.Row0.Z; buf[o + 3] = t.Origin.X;
            buf[o + 4] = b.Row1.X; buf[o + 5] = b.Row1.Y; buf[o + 6] = b.Row1.Z; buf[o + 7] = t.Origin.Y;
            buf[o + 8] = b.Row2.X; buf[o + 9] = b.Row2.Y; buf[o + 10] = b.Row2.Z; buf[o + 11] = t.Origin.Z;
            buf[o + 12] = cl.R; buf[o + 13] = cl.G; buf[o + 14] = cl.B; buf[o + 15] = cl.A;
        }
        mm.Buffer = buf;
        holder.AddChild(new MultiMeshInstance3D
        {
            Multimesh = mm, MaterialOverride = l.Mat, CastShadow = l.Shadows ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off,
            VisibilityRangeEnd = l.Range, VisibilityRangeEndMargin = l.Range * 0.15f, VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self,
        });
    }
    /// <summary>Keep the village plaza and the arena floor clear.</summary>
    static bool InPlaza(float x, float z)
    {
        foreach (var p in World.Pois) if ((p.Id == "village" || p.Id == "arena") && new Vector2(x - p.X, z - p.Z).Length() < p.R * 0.45f) return true;
        return false;
    }
}

/// <summary>Streams the ground cover: keeps the chunks within reach of the camera built, nearest first, and frees the ones left behind.</summary>
public partial class FloraField : Node3D
{
    public static FloraField? I; public static double MaxMs;   // longest frame spent building grass (diagnostics)
    readonly Dictionary<(int, int), Node3D> _chunks = new();
    readonly List<(int, int)> _want = new();
    float _reach;
    public override void _Ready() { I = this; Reset(); }
    public override void _ExitTree() { if (I == this) I = null; }
    /// <summary>Drops every chunk and works out the reach again (after a quality change).</summary>
    public void Reset()
    {
        foreach (var c in _chunks.Values) c.QueueFree(); _chunks.Clear();
        _reach = 0; foreach (var l in Flora.Layers) if (l.Per > 0) _reach = Mathf.Max(_reach, l.Range); _reach += Flora.Chunk * .75f;
    }

    double _chunkMs = 2;   // a chunk's usual build time (smoothed), for the budget
    public override void _Process(double delta)
    {
        if (Dungeon.Active) return;
        using var _prof = Prof.Scope(Prof.Flora);   // frame profiler (Prof.cs)
        var cam = GetViewport()?.GetCamera3D(); if (cam == null) return;
        var p = cam.GlobalPosition; float C = Flora.Chunk;
        int pcx = Mathf.FloorToInt(p.X / C), pcz = Mathf.FloorToInt(p.Z / C), rad = Mathf.CeilToInt(_reach / C);
        _want.Clear();
        for (int dz = -rad; dz <= rad; dz++) for (int dx = -rad; dx <= rad; dx++)
        {
            int cx = pcx + dx, cz = pcz + dz; if (_chunks.ContainsKey((cx, cz))) continue;
            float ddx = (cx + .5f) * C - p.X, ddz = (cz + .5f) * C - p.Z; if (ddx * ddx + ddz * ddz > _reach * _reach) continue;
            _want.Add((cx, cz));
        }
        if (_want.Count > 0)
        {
            _sortP = p; _sortC = C; _want.Sort(_byNear);   // (a cached comparer: no closure a frame)
            // a few per frame; many at once after a teleport (nothing built near the camera yet)
            // a time budget per frame, not a count: one chunk of dense grass can take several milliseconds, and a long stall
            // (dozens of chunks after a teleport) froze the game long enough to drop multiplayer connections
            // (data/perf.json flora: the budgets; a chunk is not started when the usual chunk's cost would overrun them, so a frame ends near its
            // budget instead of a whole chunk past it: the bench saw 37 ms frames from a 12 ms budget)
            double budgetMs = D2(_want[0], p, C) < (C * 1.5f) * (C * 1.5f) ? PerfCfg.F("flora.nearBudgetMs", 12) : PerfCfg.F("flora.budgetMs", 4);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < _want.Count && (i == 0 || sw.Elapsed.TotalMilliseconds + _chunkMs * .8 < budgetMs); i++)
            {
                double t0 = sw.Elapsed.TotalMilliseconds; var k = _want[i]; var n = Flora.BuildChunk(k.Item1, k.Item2); AddChild(n); _chunks[k] = n;
                _chunkMs = Mathf.Lerp((float)_chunkMs, (float)(sw.Elapsed.TotalMilliseconds - t0), .25f);
            }
            if (sw.Elapsed.TotalMilliseconds > MaxMs) MaxMs = sw.Elapsed.TotalMilliseconds;
        }
        // drop chunks well behind the reach
        float drop = (_reach + C * 1.5f) * (_reach + C * 1.5f);
        List<(int, int)>? gone = null;
        foreach (var kv in _chunks) if (D2(kv.Key, p, C) > drop) (gone ??= new()).Add(kv.Key);
        if (gone != null) foreach (var k in gone) { _chunks[k].QueueFree(); _chunks.Remove(k); }
    }
    static Vector3 _sortP; static float _sortC;
    static readonly System.Comparison<(int, int)> _byNear = (a, b) => D2(a, _sortP, _sortC).CompareTo(D2(b, _sortP, _sortC));
    static float D2((int, int) k, Vector3 p, float C) { float dx = (k.Item1 + .5f) * C - p.X, dz = (k.Item2 + .5f) * C - p.Z; return dx * dx + dz * dz; }
}