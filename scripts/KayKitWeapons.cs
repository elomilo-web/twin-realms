using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// KayKit, made darker (docs/KAYKIT.md): held weapons and shields drawn with the KayKit Adventurers models (assets/models/env/kk_adv)
/// in place of the Twin Realms kit models, from data/weapons.json "kaykit". An item still picks its kit model by name (Weapons.KitModelFor),
/// so holds, sizes and caps keep working; Make gives a stand-in laid out exactly like that kit model (grip at the origin, blade along +Y,
/// as long as the kit model). "use": false brings the old models back.
/// </summary>
public static class KayKitWeapons
{
    static bool _loaded, _use; static string _folder = "kk_adv"; static float _elemTint = .18f;
    static readonly Dictionary<string, (float guard, Vector3 rot)> _models = new();
    static readonly Dictionary<string, (string kk, float scale)> _weapons = new();
    static readonly Dictionary<string, string> _shields = new();
    static readonly List<(string word, string kk)> _shieldWords = new();

    /// <summary>True when data/weapons.json kaykit.use is on.</summary>
    public static bool Use { get { Load(); return _use; } }
    /// <summary>How much an item's element colours a KayKit weapon (one atlas material, so the whole model).</summary>
    public static float ElementTint { get { Load(); return _elemTint; } }

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        using var doc = JsonUtil.Load("res://data/weapons.json");
        if (!doc.RootElement.TryGetProperty("kaykit", out var k) || k.ValueKind != JsonValueKind.Object) return;
        _use = !k.TryGetProperty("use", out var u) || u.ValueKind != JsonValueKind.False;
        _folder = JsonUtil.S(k, "folder", _folder); _elemTint = JsonUtil.F(k, "elementTint", _elemTint);
        if (k.TryGetProperty("models", out var ms) && ms.ValueKind == JsonValueKind.Object)
            foreach (var m in ms.EnumerateObject())
            {
                if (m.Value.ValueKind != JsonValueKind.Object) continue;
                var r = Vector3.Zero;
                if (m.Value.TryGetProperty("rot", out var rv) && rv.ValueKind == JsonValueKind.Array && rv.GetArrayLength() >= 3) r = new Vector3(rv[0].GetSingle(), rv[1].GetSingle(), rv[2].GetSingle());
                _models[m.Name] = (JsonUtil.F(m.Value, "guard"), r);
            }
        if (k.TryGetProperty("weapons", out var ws) && ws.ValueKind == JsonValueKind.Object)
            foreach (var w in ws.EnumerateObject())
                if (w.Value.ValueKind == JsonValueKind.Array && w.Value.GetArrayLength() > 0)
                    _weapons[w.Name] = (w.Value[0].GetString() ?? "", w.Value.GetArrayLength() > 1 ? w.Value[1].GetSingle() : 1f);
                else if (w.Value.ValueKind == JsonValueKind.String) _weapons[w.Name] = (w.Value.GetString() ?? "", 1f);
        if (k.TryGetProperty("shields", out var ss) && ss.ValueKind == JsonValueKind.Object)
            foreach (var s in ss.EnumerateObject()) if (s.Value.ValueKind == JsonValueKind.String) _shields[s.Name] = s.Value.GetString() ?? "";
        if (k.TryGetProperty("shieldWords", out var sw) && sw.ValueKind == JsonValueKind.Object)
            foreach (var s in sw.EnumerateObject()) if (s.Value.ValueKind == JsonValueKind.String) _shieldWords.Add((s.Name, s.Value.GetString() ?? ""));
    }

    /// <summary>The KayKit model a kit weapon model is drawn with ("" = its own).</summary>
    public static string For(string kitName) { Load(); return _use && _weapons.TryGetValue(kitName, out var w) ? w.kk : ""; }

    /// <summary>
    /// The KayKit stand-in for a kit weapon model: a plain Node3D holding the mesh, laid out like the kit model (its origin at the guard,
    /// blade along +Y, as long as the kit model). Meta "kkHand" = how far below the origin the hand closes (the KayKit model's own origin,
    /// its authored grip). Null when KayKit is off, the kit model is not mapped or the file is missing.
    /// </summary>
    public static Node3D? Make(string kitName)
    {
        Load();
        if (!_use || !_weapons.TryGetValue(kitName, out var w) || w.kk == "") return null;
        var p = Kit.Get(w.kk.Contains('/') ? w.kk : _folder + "/" + w.kk); if (p == null) return null;   // "kk_made/x": a model from another env folder
        var (guard, rot) = _models.TryGetValue(w.kk, out var m) ? m : (0f, Vector3.Zero);
        var basis = Basis.FromEuler(rot * (Mathf.Pi / 180f)).Scaled(Vector3.One * w.scale);
        var root = new Node3D { Name = "KK_" + w.kk };
        root.AddChild(new MeshInstance3D { Name = w.kk, Mesh = p.Mesh, Transform = new Transform3D(basis, basis * new Vector3(0, -guard, 0)) * p.Xf });
        if (guard > 0) root.SetMeta("kkHand", guard * w.scale);
        return root;
    }

    /// <summary>
    /// The KayKit shield (res:// path) for a shield item: an item-name word in kaykit.shieldWords first, else the kit shield it would show
    /// (avatar.json kitShields) through kaykit.shields. "" = keep the kit shield.
    /// </summary>
    public static string ShieldPath(string itemName, string kitShield)
    {
        Load(); if (!_use) return "";
        string kk = "";
        foreach (var (word, model) in _shieldWords) if (itemName.Contains(word)) { kk = model; break; }
        if (kk == "" && !_shields.TryGetValue(kitShield, out kk!)) kk = "";
        if (kk == "") return "";
        var path = "res://assets/models/env/" + (kk.Contains('/') ? kk : _folder + "/" + kk) + ".gltf";   // "kk_made/x": a model from another env folder
        return ResourceLoader.Exists(path) ? path : "";
    }
}
