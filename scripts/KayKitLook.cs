using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// KayKit-style colours for the Blender-built monsters (tools/blender_gothic/creatures.py): their gothic surfaces (G_Fur, G_Scales,
/// G_Rock ...) are drawn as flat KayKit-style colours instead of scanned textures (bright chibi toy look since 2026-12-04: friendly
/// saturated colours with a soft satin finish). data/look.json "kaykitMonsters": use (false = the realistic materials again),
/// colors (G_ name -> hex), other (hex for an unlisted G_ name), roughness, metalRoughness (G_Metal_*); the old dark set is in _dark.
/// </summary>
public static class KayKitLook
{
    static JsonElement? _cfg;
    static readonly Dictionary<string, StandardMaterial3D?> _mats = new();
    /// <summary>World Lab: read look.json kaykitMonsters again (models made after this use the new colours).</summary>
    public static void Reset() { _cfg = null; _mats.Clear(); }

    static JsonElement Cfg
    {
        get
        {
            if (_cfg == null)
            {
                var root = JsonUtil.Load("res://data/look.json").RootElement;
                _cfg = root.TryGetProperty("kaykitMonsters", out var k) ? k.Clone() : default;
            }
            return _cfg.Value;
        }
    }

    /// <summary>look.json kaykitMonsters.flatSurfaces: procedural buildings, walls and plazas (Gfx.cs) use the generated patterns, not the scanned sets.</summary>
    public static bool FlatSurfaces => Use && !(Cfg.TryGetProperty("flatSurfaces", out var f) && f.ValueKind == JsonValueKind.False);

    /// <summary>
    /// look.json kaykitMonsters.chibi: the chibi toy remakes of the clip-animated monsters (assets/models/creatures_kk/&lt;model&gt;.glb, same
    /// bones and clips, built by tools/kaykit/kk_creatures.py) instead of assets/models/monsters. chibiSkip = models that keep the old
    /// mesh. Null = use the old model.
    /// </summary>
    public static string? ChibiMonster(string model)
    {
        if (!Chibi || model == "") return null;
        if (Cfg.TryGetProperty("chibiSkip", out var sk) && sk.ValueKind == JsonValueKind.Array)
            foreach (var e in sk.EnumerateArray()) if (e.ValueKind == JsonValueKind.String && e.GetString() == model) return null;
        string p = $"res://assets/models/creatures_kk/{model}.glb";
        return ResourceLoader.Exists(p) ? p : null;
    }
    /// <summary>look.json kaykitMonsters.chibi (off when missing): chibi toy monster and animal models (creatures_kk).</summary>
    public static bool Chibi => Cfg.ValueKind == JsonValueKind.Object && Cfg.TryGetProperty("chibi", out var c) && c.ValueKind == JsonValueKind.True;

    public static bool Use =>Cfg.ValueKind == JsonValueKind.Object && !(Cfg.TryGetProperty("use", out var u) && u.ValueKind == JsonValueKind.False);

    /// <summary>The flat KayKit-style material for a gothic material name (G_*), or null when the look is off or the name is not a G_ one.</summary>
    public static StandardMaterial3D? Monster(string name)
    {
        if (!Use || !name.StartsWith("G_") || name.StartsWith("G_Glow_")) return null;   // glowing eyes and cores keep their emission
        if (_mats.TryGetValue(name, out var m)) return m;
        string hex = JsonUtil.S(Cfg, "other", "6a6460");
        if (Cfg.TryGetProperty("colors", out var cs) && cs.TryGetProperty(name, out var cv) && cv.ValueKind == JsonValueKind.String) hex = cv.GetString()!;
        m = new StandardMaterial3D { ResourceName = name, AlbedoColor = Color.FromHtml(hex), Roughness = JsonUtil.F(Cfg, "roughness", .9f), MetallicSpecular = .3f };
        if (name.StartsWith("G_Metal")) { m.Metallic = .35f; m.Roughness = JsonUtil.F(Cfg, "metalRoughness", .6f); }
        _mats[name] = m; return m;
    }
}
