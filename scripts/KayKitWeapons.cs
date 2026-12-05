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
        // the chibi weapons (data/kc_weapons.json): grip at the origin, blade up, real size (tools/kaykit/kc_weapons.py)
        if (FileAccess.FileExists("res://data/kc_weapons.json"))
        {
            using var kc = JsonUtil.Load("res://data/kc_weapons.json");
            if (kc.RootElement.TryGetProperty("weapons", out var kw) && kw.ValueKind == JsonValueKind.Array)
                foreach (var w in kw.EnumerateArray())
                    if (JsonUtil.S(w, "name") is { Length: > 0 } n && !_weapons.ContainsKey(n)) _weapons[n] = ("kk_made/" + n, 1f);
        }
        if (k.TryGetProperty("shields", out var ss) && ss.ValueKind == JsonValueKind.Object)
            foreach (var s in ss.EnumerateObject()) if (s.Value.ValueKind == JsonValueKind.String) _shields[s.Name] = s.Value.GetString() ?? "";
        if (k.TryGetProperty("shieldWords", out var sw) && sw.ValueKind == JsonValueKind.Object)
            foreach (var s in sw.EnumerateObject()) if (s.Value.ValueKind == JsonValueKind.String) _shieldWords.Add((s.Name, s.Value.GetString() ?? ""));
        // fit: kit model -> { scale, x, y, z (metres), rx, ry, rz (degrees) }, turned and scaled about the hand (World Lab pick & edit); none = as before
        if (k.TryGetProperty("fit", out var fs) && fs.ValueKind == JsonValueKind.Object)
            foreach (var f in fs.EnumerateObject())
                if (f.Value.ValueKind == JsonValueKind.Object)
                    _fit[f.Name] = (JsonUtil.F(f.Value, "scale", 1f), new Vector3(JsonUtil.F(f.Value, "x"), JsonUtil.F(f.Value, "y"), JsonUtil.F(f.Value, "z")), new Vector3(JsonUtil.F(f.Value, "rx"), JsonUtil.F(f.Value, "ry"), JsonUtil.F(f.Value, "rz")));
    }
    static readonly Dictionary<string, (float scale, Vector3 off, Vector3 rot)> _fit = new();

    /// <summary>Dev (World Lab): data/weapons.json "kaykit" is read again on the next use.</summary>
    public static void Reload() { _loaded = false; _models.Clear(); _weapons.Clear(); _shields.Clear(); _shieldWords.Clear(); _fit.Clear(); }
    /// <summary>Every mapped kit weapon model with its KayKit model (the asset gallery).</summary>
    public static IEnumerable<(string kit, string kk)> Mapped() { Load(); foreach (var (n, w) in _weapons) if (w.kk != "") yield return (n, w.kk); }
    /// <summary>Every KayKit shield model in use (res:// paths, the asset gallery).</summary>
    public static IEnumerable<string> ShieldModels()
    {
        Load(); var seen = new HashSet<string>();
        foreach (var kk in System.Linq.Enumerable.Concat(_shields.Values, System.Linq.Enumerable.Select(_shieldWords, s => s.kk)))
        {
            if (kk == "" || !seen.Add(kk)) continue;
            var path = "res://assets/models/env/" + (kk.Contains('/') ? kk : _folder + "/" + kk) + ".gltf";
            if (ResourceLoader.Exists(path)) yield return path;
        }
    }

    /// <summary>
    /// The mesh transform inside a Make root for a kit model: the KayKit model laid out like the kit model, then the "fit" (scale and turn
    /// about the hand, then the offset). Null when it is not mapped.
    /// </summary>
    public static Transform3D? MeshXf(string kitName)
    {
        Load();
        if (!_weapons.TryGetValue(kitName, out var w) || w.kk == "" || Kit.Get(w.kk.Contains('/') ? w.kk : _folder + "/" + w.kk) is not { } p) return null;
        var (guard, rot) = _models.TryGetValue(w.kk, out var m) ? m : (0f, Vector3.Zero);
        var basis = Basis.FromEuler(rot * (Mathf.Pi / 180f)).Scaled(Vector3.One * w.scale);
        var xf = new Transform3D(basis, basis * new Vector3(0, -guard, 0)) * p.Xf;
        if (_fit.TryGetValue(kitName, out var f))
        {
            var grip = new Vector3(0, -guard * w.scale, 0);   // the hand closes here (Make's kkHand): scale and turn about it
            var fb = Basis.FromEuler(f.rot * (Mathf.Pi / 180f)).Scaled(Vector3.One * Mathf.Max(.01f, f.scale));
            xf = new Transform3D(fb, grip - fb * grip + f.off) * xf;
        }
        return xf;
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
        var (guard, _) = _models.TryGetValue(w.kk, out var m) ? m : (0f, Vector3.Zero);
        var root = new Node3D { Name = "KK_" + w.kk };
        root.AddChild(new MeshInstance3D { Name = w.kk, Mesh = p.Mesh, Transform = MeshXf(kitName) ?? p.Xf });
        if (guard > 0) root.SetMeta("kkHand", guard * w.scale);
        root.SetMeta("kkKit", kitName);   // World Lab pick & edit: which weapons.json kaykit entry this is (LabInspector re-fits it live)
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
