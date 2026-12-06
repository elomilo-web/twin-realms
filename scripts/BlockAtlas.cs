using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// The block texture array (data/perf.json blocks.atlas). Every KayKit tile face (Blocks.TileFaceOf) is laid into one Texture2DArray
/// (one layer per tile, each with its own mipmaps: no bleeding), and every look (tile + tint + alpha + roughness + glow) gets a column in a
/// small float texture. The mesher puts a face's look index in UV2.x and sends it to one of two shared surfaces (opaque, see-through), so a
/// chunk draws in 1-2 surfaces plus water instead of one per block face kind. The shader repeats exactly what the per-face
/// StandardMaterial3D did (Blocks.KkTile: world triplanar at one tile per block, sharpness 40, nearest-with-mipmaps (anisotropic, as
/// WorldEnv makes them when look.json env.anisoTiles), vertex colour times tint, emission = tint * tile * glow), the Shadow realm tint
/// World.Track gives (realm_t) and the toon look Toon.Apply gives (look.json "toon"; perf.json blocks.atlasToon false = plain lit).
/// Faces that are not tiles (water, the flat or old look) keep their own materials. Built on the main thread when BlockWorld makes its slots.
/// </summary>
public static class BlockAtlas
{
    /// <summary>Surface keys of the two shared surfaces in BlockMeshData.Surfs (material slots are all >= 0).</summary>
    public const int KeyOpaque = -1, KeyBlend = -2;
    /// <summary>Material slot -> look index (-1 = own material). Null = the atlas is off. Read by the mesher on worker threads.</summary>
    public static int[]? SlotLook { get; private set; }
    /// <summary>Material slot -> the look is see-through (the blend surface).</summary>
    public static bool[]? SlotBlend { get; private set; }
    public static ShaderMaterial? Opaque { get; private set; }
    public static ShaderMaterial? Blend { get; private set; }
    public static int Layers { get; private set; }
    public static int Looks { get; private set; }

    /// <summary>Makes (or makes again, World Lab) the texture array and the look table for the current block data. Main thread.</summary>
    public static void Build()
    {
        SlotLook = null; SlotBlend = null; Layers = 0; Looks = 0;
        if (!PerfCfg.On("blocks.atlas", true)) return;
        try { Make(); }
        catch (Exception e) { SlotLook = null; SlotBlend = null; GD.PushWarning("[BLOCKS] block texture array not made (one material per face instead): " + e.Message); }
    }

    static void Make()
    {
        var defs = Blocks.Defs; int nSlots = defs.Count * 4;
        var look = new int[nSlots]; var blend = new bool[nSlots]; Array.Fill(look, -1);
        var layerOf = new Dictionary<string, int>(); var imgs = new List<Image>();
        var lookOf = new Dictionary<(int, Color, float, float, float, bool), int>(); var looks = new List<(int layer, Color tint, float alpha, float rough, float glow)>();
        LoadToon(out bool toon, out float soft, out float rim, out float rimTint);
        int cell = 0;
        foreach (var d in defs)
        {
            if (d.Id == 0 || d.Fluid is "water" or "lava") continue;   // water keeps its shader, lava its own (LavaLook)
            foreach (var f in new[] { Blocks.Face.Top, Blocks.Face.Side, Blocks.Face.Bottom })
            {
                if (d.IsFluid && f != Blocks.Face.Side) continue;   // a fluid's one slot (id * 3) is made from its side face (BlockWorld.MakeSlots)
                if (Blocks.TileFaceOf(d, f) is not { } tf) continue;
                if (!layerOf.TryGetValue(tf.Tile, out int layer))
                {
                    var img = tf.Img;
                    if (cell == 0) cell = img.GetWidth();
                    if (img.GetWidth() != cell || img.GetHeight() != cell || img.GetFormat() != Image.Format.Rgba8 || !img.HasMipmaps())
                    {   // every layer must match (the tiles are all one cell of the same atlas, so this is only a guard)
                        img = (Image)img.Duplicate(); if (img.IsCompressed()) img.Decompress(); img.ClearMipmaps();
                        if (img.GetFormat() != Image.Format.Rgba8) img.Convert(Image.Format.Rgba8);
                        if (img.GetWidth() != cell || img.GetHeight() != cell) img.Resize(cell, cell, Image.Interpolation.Nearest);
                        img.GenerateMipmaps();
                    }
                    layerOf[tf.Tile] = layer = imgs.Count; imgs.Add(img);
                }
                float rough = toon ? Mathf.Max(tf.Rough, soft) : tf.Rough;
                var key = (layer, tf.Tint, tf.Alpha, rough, tf.Glow, tf.Blend);
                if (!lookOf.TryGetValue(key, out int li)) { lookOf[key] = li = looks.Count; looks.Add((layer, tf.Tint, tf.Alpha, rough, tf.Glow)); }
                int slot = d.IsFluid ? d.Id * 3 : d.Id * 3 + (int)f;
                look[slot] = li; blend[slot] = tf.Blend;
            }
        }
        if (imgs.Count == 0 || looks.Count == 0) return;   // no tiles (flat look, headless): the old path

        var arr = new Texture2DArray();
        var err = arr.CreateFromImages(new Godot.Collections.Array<Image>(imgs));
        if (err != Error.Ok) throw new Exception("Texture2DArray " + err);
        // the look table: row 0 = tint (sRGB, as the material's albedo colour) + alpha, row 1 = layer, roughness, glow
        var tab = Image.CreateEmpty(looks.Count, 2, false, Image.Format.Rgbaf);
        for (int i = 0; i < looks.Count; i++)
        {
            var l = looks[i];
            tab.SetPixel(i, 0, new Color(l.tint.R, l.tint.G, l.tint.B, l.alpha));
            tab.SetPixel(i, 1, new Color(l.layer, l.rough, l.glow, 0f));
        }
        var tabTex = ImageTexture.CreateFromImage(tab);

        bool aniso = true;
        try { using var lj = JsonUtil.Load("res://data/look.json"); if (lj.RootElement.TryGetProperty("env", out var env)) aniso = JsonUtil.F(env, "anisoTiles", 1f) > 0; } catch { }
        float inv = 1f / Mathf.Max(.01f, Blocks.Size);
        Opaque = Mat(Opaque, false, toon, rim, rimTint, aniso);
        Blend = Mat(Blend, true, toon, rim, rimTint, aniso);
        foreach (var m in new[] { Opaque, Blend })
        {
            m.SetShaderParameter("tiles", arr); m.SetShaderParameter("looks", tabTex);
            m.SetShaderParameter("uv1_scale", new Vector3(inv, inv, inv)); m.SetShaderParameter("realm_t", World.RealmT);
        }
        Layers = imgs.Count; Looks = looks.Count;
        SlotBlend = blend; SlotLook = look;   // last: the mesher reads SlotLook first
        GD.Print($"[BLOCKS] block texture array: {imgs.Count} tiles of {cell} px, {looks.Count} looks");
    }

    /// <summary>The shared material (kept across rebuilds so World.RealmShaders holds it once); its shader is made again if the toon or filter choice changed.</summary>
    static ShaderMaterial Mat(ShaderMaterial? have, bool blend, bool toon, float rim, float rimTint, bool aniso)
    {
        var code = Code(blend, toon, rim, rimTint, aniso);
        if (have != null) { if (have.Shader?.Code != code) have.Shader = new Shader { Code = code }; return have; }
        var m = new ShaderMaterial { Shader = new Shader { Code = code } };
        World.RealmShaders.Add(m);
        return m;
    }

    /// <summary>Toon.cs's settings (look.json "toon"), read the same way.</summary>
    static void LoadToon(out bool on, out float soft, out float rim, out float rimTint)
    {
        on = true; soft = .55f; rim = .3f; rimTint = .6f;
        if (!PerfCfg.On("blocks.atlasToon", true)) { on = false; return; }
        try
        {
            using var doc = JsonUtil.Load("res://data/look.json");
            if (!doc.RootElement.TryGetProperty("toon", out var t)) return;
            on = !t.TryGetProperty("enabled", out var en) || en.ValueKind != JsonValueKind.False;
            soft = JsonUtil.F(t, "bandSoftness", soft); rim = JsonUtil.F(t, "rim", rim); rimTint = JsonUtil.F(t, "rimTint", rimTint);
        }
        catch { }
    }

    static string F(float v) => v.ToString("0.0#####", System.Globalization.CultureInfo.InvariantCulture);

    static string Code(bool blend, bool toon, float rim, float rimTint, bool aniso)
    {
        // as StandardMaterial3D writes it: blend_mix, depth_draw_opaque; see-through faces draw both sides (CullMode Disabled)
        string modes = "blend_mix, depth_draw_opaque, " + (blend ? "cull_disabled" : "cull_back") + ", "
                     + (toon ? "diffuse_toon, specular_disabled" : "diffuse_burley, specular_schlick_ggx");
        bool useRim = toon && rim > 0 && !blend;   // Toon.Apply: rim only on opaque materials
        return @"
shader_type spatial;
render_mode " + modes + @";
uniform sampler2DArray tiles : source_color, " + (aniso ? "filter_nearest_mipmap_anisotropic" : "filter_nearest_mipmap") + @", repeat_enable;
uniform sampler2D looks : filter_nearest, repeat_disable;
uniform vec3 uv1_scale = vec3(1.0);
uniform float uv1_blend_sharpness = 40.0;
uniform float realm_t = 0.0;
varying vec3 uv1_triplanar_pos;
varying vec3 uv1_power_normal;
varying flat vec4 v_tint;
varying flat vec4 v_par;

vec3 to_linear(vec3 c) { return mix(c * (1.0 / 12.92), pow((max(c, vec3(0.0)) + 0.055) * (1.0 / 1.055), vec3(2.4)), step(vec3(0.04045), c)); }

void vertex() {
	int look = int(UV2.x + 0.5);
	v_tint = texelFetch(looks, ivec2(look, 0), 0);
	v_par = texelFetch(looks, ivec2(look, 1), 0);
	vec3 normal = MODEL_NORMAL_MATRIX * NORMAL;
	uv1_power_normal = pow(abs(normal), vec3(uv1_blend_sharpness));
	uv1_triplanar_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz * uv1_scale;
	uv1_power_normal /= dot(uv1_power_normal, vec3(1.0));
	uv1_triplanar_pos *= vec3(1.0, -1.0, 1.0);
}

void fragment() {
	float layer = v_par.x;
	vec4 samp = vec4(0.0);
	samp += texture(tiles, vec3(uv1_triplanar_pos.xy, layer)) * uv1_power_normal.z;
	samp += texture(tiles, vec3(uv1_triplanar_pos.xz, layer)) * uv1_power_normal.y;
	samp += texture(tiles, vec3(uv1_triplanar_pos.zy * vec2(-1.0, 1.0), layer)) * uv1_power_normal.x;
	vec4 albedo_tex = samp * COLOR;
	// World.Track's Shadow realm tint, on the albedo colour in sRGB like the material's AlbedoColor
	vec3 tint = v_tint.rgb;
	vec3 albedo = to_linear(mix(tint, tint * vec3(0.55, 0.45, 0.7) + vec3(0.06, 0.04, 0.13), realm_t));
	ALBEDO = albedo * albedo_tex.rgb;
	METALLIC = 0.0;
	SPECULAR = 0.5;
	ROUGHNESS = v_par.y;
" + (blend ? "	ALPHA = mix(v_tint.a, 1.0, realm_t) * albedo_tex.a;\n" : "")
  + (useRim ? "	RIM = " + F(rim) + ";\n	RIM_TINT = " + F(rimTint) + ";\n" : "") + @"	EMISSION = to_linear(tint) * samp.rgb * v_par.z;   // tint TIMES tile (2026-12-06: tint + tile added a white floor, so glowing blocks read white)
}
";
    }
}
