using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// The day/night light as keyframes on the clock (data/lighting.json), so the whole day can be tuned without code. WorldEnv.UpdateVisuals
/// still works out its own sun, fill, fog and sky from data/look.json (dusk, golden hour, realm blend); this layer then pulls those values
/// toward the keyframes by "mix" (1 = keyframes rule). Why keyframes: the owner found the sun "too white" and wanted every hour judged and
/// tuned on its own (tools/scenery.ps1 photographs each one); one formula with a few colours could not give a warm-white noon, a gold
/// morning, a deep orange-pink sunset and a readable blue moonlit night at the same time.
/// </summary>
public static class Lighting
{
    /// <summary>One sample of the day: colours are linear Godot Colors from hex, numbers as in the json.</summary>
    public struct Key
    {
        public float T, SunEnergy, AmbientEnergy, GiEnergy, Exposure, White, Contrast, Saturation, Brightness;
        public Color Sun, Ambient, Fog, SkyTop, SkyHorizon;
    }
    static readonly List<Key> Keys = new();
    public static float Mix = 1f, SkyMix = 1f; public static int Tonemap = 3;
    static bool _loaded;

    public static bool On { get { Load(); return Keys.Count > 0 && Mix > 0; } }

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        if (!FileAccess.FileExists("res://data/lighting.json")) return;
        using var doc = JsonUtil.Load("res://data/lighting.json"); var r = doc.RootElement;
        Mix = JsonUtil.F(r, "mix", 1f); SkyMix = JsonUtil.F(r, "skyMix", 1f); Tonemap = (int)JsonUtil.F(r, "tonemapMode", 3f);
        if (!r.TryGetProperty("keys", out var ks) || ks.ValueKind != JsonValueKind.Array) return;
        static Color C(JsonElement e, string k, string d) => Color.FromHtml(JsonUtil.S(e, k, d));
        foreach (var e in ks.EnumerateArray())
            Keys.Add(new Key
            {
                T = Mathf.PosMod(JsonUtil.F(e, "t"), 1f), Sun = C(e, "sun", "ffe6bc"), SunEnergy = JsonUtil.F(e, "sunEnergy", 1.8f),
                Ambient = C(e, "ambient", "5c9cf4"), AmbientEnergy = JsonUtil.F(e, "ambientEnergy", .45f), GiEnergy = JsonUtil.F(e, "giEnergy", -1f), Fog = C(e, "fog", "a0c4ec"),
                SkyTop = C(e, "skyTop", "2864c8"), SkyHorizon = C(e, "skyHorizon", "a6cff0"),
                Exposure = JsonUtil.F(e, "exposure", 1f), White = JsonUtil.F(e, "white", 5f), Contrast = JsonUtil.F(e, "contrast", 1.2f),
                Saturation = JsonUtil.F(e, "saturation", 1.4f), Brightness = JsonUtil.F(e, "brightness", 1f),
            });
        Keys.Sort((a, b) => a.T.CompareTo(b.T));
    }

    /// <summary>The light at this time of day (0 midnight, .25 sunrise, .5 noon, .75 sunset): the two keys around it, smoothly blended, wrapping past midnight.</summary>
    public static Key At(float tod)
    {
        Load(); int n = Keys.Count; tod = Mathf.PosMod(tod, 1f);
        int i = n - 1; for (int k = 0; k < n; k++) if (Keys[k].T <= tod) i = k;
        var a = Keys[i]; var b = Keys[(i + 1) % n];
        float span = Mathf.PosMod(b.T - a.T, 1f); if (span <= 0f) span = 1f;
        float f = Mathf.Clamp(Mathf.PosMod(tod - a.T, 1f) / span, 0f, 1f); f = f * f * (3 - 2 * f);
        return new Key
        {
            T = tod, Sun = a.Sun.Lerp(b.Sun, f), SunEnergy = Mathf.Lerp(a.SunEnergy, b.SunEnergy, f), Ambient = a.Ambient.Lerp(b.Ambient, f),
            AmbientEnergy = Mathf.Lerp(a.AmbientEnergy, b.AmbientEnergy, f), GiEnergy = a.GiEnergy < 0 || b.GiEnergy < 0 ? -1 : Mathf.Lerp(a.GiEnergy, b.GiEnergy, f), Fog = a.Fog.Lerp(b.Fog, f), SkyTop = a.SkyTop.Lerp(b.SkyTop, f), SkyHorizon = a.SkyHorizon.Lerp(b.SkyHorizon, f),
            Exposure = Mathf.Lerp(a.Exposure, b.Exposure, f), White = Mathf.Lerp(a.White, b.White, f), Contrast = Mathf.Lerp(a.Contrast, b.Contrast, f),
            Saturation = Mathf.Lerp(a.Saturation, b.Saturation, f), Brightness = Mathf.Lerp(a.Brightness, b.Brightness, f),
        };
    }
}
