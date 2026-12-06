using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// The lava block look (2026-12-06, the owner: "lava is not white"). One shared ShaderMaterial for every lava face: a deep red-orange
/// molten body, brighter yellow-orange cracks between slowly drifting dark crust plates, a slow flow across the top and a faster one down
/// falling sides, a gentle pulse. The emission is kept under the glow threshold except in the cracks (look.json env glowThreshold 1.8),
/// so ACES and the glow keep it orange instead of blowing it to white. All numbers: data/look.json "lava".
/// </summary>
public static class LavaLook
{
    static ShaderMaterial? _mat;

    public static ShaderMaterial Mat()
    {
        if (_mat != null) return _mat;
        var m = new ShaderMaterial { Shader = new Shader { Code = Code } };
        JsonElement l = default; bool has = false;
        try { using var d = JsonUtil.Load("res://data/look.json"); if (d.RootElement.TryGetProperty("lava", out var e)) { l = e.Clone(); has = true; } } catch { }
        float F(string k, float v) => has ? JsonUtil.F(l, k, v) : v;
        Color C(string k, string v) { string s = has ? JsonUtil.S(l, k) : ""; return Color.FromHtml(s != "" ? s : v); }
        m.SetShaderParameter("col_body", C("body", "d8400c")); m.SetShaderParameter("col_crack", C("crack", "ffb02a")); m.SetShaderParameter("col_crust", C("crust", "2a1610"));
        m.SetShaderParameter("body_energy", F("bodyEnergy", 1.3f)); m.SetShaderParameter("crack_energy", F("crackEnergy", 2.4f));
        m.SetShaderParameter("crust_amount", F("crustAmount", .85f)); m.SetShaderParameter("scale", F("scale", .55f));
        m.SetShaderParameter("flow", F("flow", .06f)); m.SetShaderParameter("fall", F("fall", .5f)); m.SetShaderParameter("pulse", F("pulse", .15f));
        m.SetShaderParameter("block_size", Blocks.Size);
        return _mat = m;
    }
    /// <summary>Block size or look.json changed (World Lab): made again on next use.</summary>
    public static void Reset() => _mat = null;

    const string Code = @"shader_type spatial;
render_mode cull_disabled;
uniform vec3 col_body : source_color = vec3(0.85, 0.25, 0.05);
uniform vec3 col_crack : source_color = vec3(1.0, 0.69, 0.16);
uniform vec3 col_crust : source_color = vec3(0.16, 0.09, 0.06);
uniform float body_energy = 1.3;
uniform float crack_energy = 2.4;
uniform float crust_amount = 0.85;
uniform float scale = 0.55;
uniform float flow = 0.06;
uniform float fall = 0.5;
uniform float pulse = 0.15;
uniform float block_size = 1.0;
varying vec3 wp;
varying vec3 wn;

vec2 h2(vec2 p) { p = vec2(dot(p, vec2(127.1, 311.7)), dot(p, vec2(269.5, 183.3))); return fract(sin(p) * 43758.5453); }
float vn(vec2 p) {
	vec2 i = floor(p), f = fract(p); vec2 u = f * f * (3.0 - 2.0 * f);
	float a = h2(i).x, b = h2(i + vec2(1.0, 0.0)).x, c = h2(i + vec2(0.0, 1.0)).x, d = h2(i + vec2(1.0, 1.0)).x;
	return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
}
// distance to the nearest and second-nearest drifting cell centre (crust plates; the gap between them is a crack)
vec2 cells(vec2 p, float t) {
	vec2 n = floor(p), f = fract(p); float d1 = 8.0, d2 = 8.0;
	for (int j = -1; j <= 1; j++) for (int i = -1; i <= 1; i++) {
		vec2 g = vec2(float(i), float(j)); vec2 o = h2(n + g); o = 0.5 + 0.38 * sin(t + 6.2831 * o);
		vec2 r = g + o - f; float d = dot(r, r);
		if (d < d1) { d2 = d1; d1 = d; } else if (d < d2) { d2 = d; }
	}
	return vec2(sqrt(d1), sqrt(d2));
}

void vertex() {
	wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	wn = normalize(MODEL_NORMAL_MATRIX * NORMAL);
}

void fragment() {
	vec3 p = wp / block_size;
	vec3 an = abs(wn);
	bool top = an.y > 0.5;
	vec2 q = top ? p.xz : (an.x > an.z ? p.zy : p.xy);
	if (top) q += vec2(TIME * flow, TIME * flow * 0.6); else q.y += TIME * fall;   // slow drift on top, falling down the sides
	q *= scale;
	float w = vn(q * 0.7 + TIME * 0.04);
	vec2 c = cells(q + (w - 0.5) * 0.9, TIME * 0.25);
	float edge = c.y - c.x;
	float crack = 1.0 - smoothstep(0.03, 0.2, edge);                   // bright seams between plates
	float molten = smoothstep(0.4, 0.75, vn(q * 0.45 - TIME * 0.03));  // patches where the crust has melted
	float plate = smoothstep(0.05, 0.35, edge) * (1.0 - molten) * crust_amount;
	plate *= 0.75 + 0.25 * vn(q * 3.0);                                // rough, uneven crust
	float pl = 1.0 + pulse * sin(TIME * 1.3 + w * 6.2831);
	vec3 hot = mix(col_body * body_energy, col_crack * crack_energy, crack);
	ALBEDO = mix(col_body * 0.35, col_crust, plate);
	EMISSION = hot * (1.0 - plate) * pl + col_body * plate * 0.06;
	ROUGHNESS = mix(0.45, 0.95, plate);
	SPECULAR = 0.25;
}
";
}
