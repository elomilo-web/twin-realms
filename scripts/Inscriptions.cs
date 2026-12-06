using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Inscription runes (2026-12-05, the owner: "items can be inscribed at Rune Table that allows for magical enchantments onto tools,
/// weapons and armors"). Data: data/runes_inscribe.json. A rune is a pack material "irune_&lt;id&gt;_&lt;level&gt;" (levels I-III) crafted
/// at the Rune Table (station "rune"); inscribing it (UiRuneTable.cs) writes id -> level into Item.Ins. Slots: the item's rarity (gear)
/// or tool tier (data/tools.json); some runes conflict. Effects:
///  - weapon and armour runes are stat-table keys added by the stat pipeline's gear stage while the item is worn (StatPipeline.Rebuild:
///    Mods below), so combat, statuses, damage taken and movement use them as they use any other bonus; featherFall caps falling (Player.cs);
///  - tool runes are read by the held tool (Tools.cs): dig (Efficiency), fortune, silk, vein; unbreak (Unbreaking) saves wear on anything (Durability.Wear).
/// </summary>
public static class Inscriptions
{
    public sealed class RuneDef
    {
        public string Id = "", Name = "", Desc = ""; public string[] On = Array.Empty<string>(); public Color Col = Colors.White;
        /// <summary>A trigger rune (data/runes_trigger.json, TriggerRunes.cs): no stat keys; it casts a skill when its condition happens.</summary>
        public bool Trigger;
        public readonly List<Dictionary<string, float>> Levels = new(); public readonly List<Dictionary<string, int>> Cost = new();
        public int MaxLv => Math.Max(1, Levels.Count);
    }
    public const string Prefix = "irune_";
    static readonly Dictionary<string, RuneDef> _r = new(); static readonly List<(string a, string b)> _conf = new();
    static int[] _slotsRar = { 1, 1, 2, 2, 3 }, _insGold = { 20, 60, 150 }, _fortuneMax = { 1, 2, 3 }, _value = { 30, 90, 250 };
    static float[] _fallCap = { 9f, 6.5f, 4.5f }; static string[] _lvNames = { "I", "II", "III" }; static int _eraseGold = 25;
    /// <summary>Keys read by the held tool (Tools.cs) or Durability, never added to the stat table.</summary>
    static readonly HashSet<string> ToolKeys = new() { "dig", "unbreak", "fortune", "silk", "vein" };
    static bool _loaded;

    public static void Load()
    {
        if (_loaded) return; _loaded = true;
        using var doc = JsonUtil.Load("res://data/runes_inscribe.json"); var r = doc.RootElement;
        static int[] Ia(JsonElement e, string k, int[] d) => e.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() > 0 ? a.EnumerateArray().Select(x => (int)x.GetSingle()).ToArray() : d;
        if (r.TryGetProperty("slots", out var sl)) _slotsRar = Ia(sl, "byRarity", _slotsRar);
        _insGold = Ia(r, "inscribeGold", _insGold); _fortuneMax = Ia(r, "fortuneMax", _fortuneMax); _value = Ia(r, "value", _value);
        _eraseGold = (int)JsonUtil.F(r, "eraseGold", _eraseGold);
        if (r.TryGetProperty("fallCap", out var fc) && fc.ValueKind == JsonValueKind.Array && fc.GetArrayLength() > 0) _fallCap = fc.EnumerateArray().Select(x => x.GetSingle()).ToArray();
        if (r.TryGetProperty("levelNames", out var ln) && ln.ValueKind == JsonValueKind.Array && ln.GetArrayLength() > 0) _lvNames = ln.EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
        if (r.TryGetProperty("conflicts", out var cf)) foreach (var p in cf.EnumerateArray()) if (p.ValueKind == JsonValueKind.Array && p.GetArrayLength() == 2) _conf.Add((p[0].GetString() ?? "", p[1].GetString() ?? ""));
        if (r.TryGetProperty("runes", out var rs)) foreach (var p in rs.EnumerateObject())
        {
            if (p.Name.StartsWith("_") || p.Value.ValueKind != JsonValueKind.Object) continue; var e = p.Value;
            var d = new RuneDef { Id = p.Name, Name = JsonUtil.S(e, "n", p.Name), Desc = JsonUtil.S(e, "d") };
            string c = JsonUtil.S(e, "color", "#ffffff"); if (Color.HtmlIsValid(c)) d.Col = Color.FromHtml(c);
            if (e.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.Array) d.On = on.EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
            if (e.TryGetProperty("levels", out var lv)) foreach (var l in lv.EnumerateArray())
            {
                var m = new Dictionary<string, float>(); if (l.ValueKind == JsonValueKind.Object) foreach (var x in l.EnumerateObject()) if (x.Value.ValueKind == JsonValueKind.Number) m[x.Name] = x.Value.GetSingle();
                d.Levels.Add(m); foreach (var k in m.Keys) if (!ToolKeys.Contains(k)) TreeDb.Known.Add(k);   // featherFall is a new stat key (Player.cs reads it)
            }
            if (e.TryGetProperty("cost", out var co)) foreach (var l in co.EnumerateArray())
            {
                var m = new Dictionary<string, int>(); if (l.ValueKind == JsonValueKind.Object) foreach (var x in l.EnumerateObject()) if (x.Value.ValueKind == JsonValueKind.Number) m[x.Name] = x.Value.GetInt32();   // gather material ids (not block keys: Blocks.Load would come back here through GatherDb)
                d.Cost.Add(m);
            }
            _r[d.Id] = d;
        }
        TriggerRunes.AddTo(_r);   // trigger runes are inscribed the same way (data/runes_trigger.json)
    }
    public static IReadOnlyDictionary<string, RuneDef> All { get { Load(); return _r; } }
    public static RuneDef? Get(string id) { Load(); return _r.TryGetValue(id, out var d) ? d : null; }
    static T At<T>(T[] a, int i) => a[Math.Clamp(i, 0, a.Length - 1)];
    public static string LvName(int lv) { Load(); return At(_lvNames, lv - 1); }
    public static int InscribeGold(int lv) { Load(); return At(_insGold, lv - 1); }
    public static int EraseGold { get { Load(); return _eraseGold; } }

    // ---------------------------------------------------------------- the rune materials ("irune_<id>_<level>")
    public static string MatId(string id, int lv) => Prefix + id + "_" + lv;
    public static bool Parse(string mat, out string id, out int lv)
    {
        id = ""; lv = 0; if (!mat.StartsWith(Prefix)) return false;
        int u = mat.LastIndexOf('_'); if (u <= Prefix.Length || !int.TryParse(mat[(u + 1)..], out lv)) return false;
        id = mat[Prefix.Length..u]; return Get(id) != null && lv >= 1;
    }
    public static string RuneName(string id, int lv) => $"{Get(id)?.Name ?? id} Rune {LvName(lv)}";
    /// <summary>GatherDb.Load: every rune at every level is a pack material (name, value, colour).</summary>
    public static void AddMats(Dictionary<string, MatDef> mats)
    {
        Load();
        foreach (var d in _r.Values) for (int lv = 1; lv <= d.MaxLv; lv++) mats[MatId(d.Id, lv)] = new MatDef { Id = MatId(d.Id, lv), Name = RuneName(d.Id, lv), Value = At(_value, lv - 1), Col = d.Col };
    }

    // ---------------------------------------------------------------- items
    /// <summary>Which runes an item takes: "tool", "weapon", "armor" (armour pieces and shields), "" = none (trinkets, pet gear).</summary>
    public static string Cat(Item it) => it.Tool != null ? "tool" : it.Slot == "weapon" ? "weapon" : it.Slot is "armor" or "head" or "hands" or "feet" or "cape" or "shield" ? "armor" : "";
    public static int Slots(Item it) { Load(); return Cat(it) == "" ? 0 : it.Tool != null ? ToolDb.Slots(it) : At(_slotsRar, it.Rar); }
    public static int Used(Item it) => it.Ins?.Count ?? 0;
    public static int Level(Item? it, string id) => it?.Ins != null && it.Ins.TryGetValue(id, out var l) ? l : 0;
    /// <summary>The sum of one effect key over an item's runes (0 = none).</summary>
    public static float Key(Item? it, string key)
    {
        if (it?.Ins == null) return 0; Load(); float s = 0;
        foreach (var (id, lv) in it.Ins) if (_r.TryGetValue(id, out var d) && d.Levels.Count > 0 && d.Levels[Math.Clamp(lv, 1, d.Levels.Count) - 1].TryGetValue(key, out var v)) s += v;
        return s;
    }
    public static float DigMul(Item? it) => 1f + Key(it, "dig") / 100f;
    public static int FortuneMax(Item? it) { Load(); return At(_fortuneMax, Level(it, "fortune") - 1); }
    /// <summary>The Unbreaking rune: true = this wear is skipped (Durability.Wear).</summary>
    public static bool SkipWear(Item it) { float u = Key(it, "unbreak"); return u > 0 && GD.Randf() * 100f < u; }
    /// <summary>Feather Fall: the fastest fall (m/s) for the worn featherFall total (0 = none).</summary>
    public static float FallCap(float ff) { Load(); return ff <= 0 ? float.PositiveInfinity : At(_fallCap, Mathf.RoundToInt(ff) - 1); }
    /// <summary>The stat-table keys of an item's runes for the stat pipeline (tool-only keys left out); null = none.</summary>
    public static Dictionary<string, float>? Mods(Item it)
    {
        if (it.Ins is not { Count: > 0 } || it.Tool != null) return null; Load(); Dictionary<string, float>? m = null;
        foreach (var (id, lv) in it.Ins)
            if (_r.TryGetValue(id, out var d) && d.Levels.Count > 0)
                foreach (var (k, v) in d.Levels[Math.Clamp(lv, 1, d.Levels.Count) - 1]) if (!ToolKeys.Contains(k) && v != 0) { m ??= new(); m[k] = m.GetValueOrDefault(k) + v; }
        return m;
    }
    public static int ValueOf(Item it) { if (it.Ins == null) return 0; Load(); int v = 0; foreach (var lv in it.Ins.Values) v += At(_value, lv - 1) / 2; return v; }
    /// <summary>The glow of an inscribed item: its strongest rune's colour (GearFx); null = not inscribed.</summary>
    public static Color? ColorOf(Item it)
    {
        if (it.Ins is not { Count: > 0 }) return null; Load();
        var best = it.Ins.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).First(); return Get(best.Key)?.Col;
    }

    /// <summary>Why this rune cannot go on the item (null = it can): wrong kind of item, a lower or equal level already there, no free slot, a conflict.</summary>
    public static string? CanInscribe(Item it, string id, int lv)
    {
        var d = Get(id); if (d == null) return "Unknown rune"; string cat = Cat(it);
        if (cat == "" || !d.On.Contains(cat)) return $"{d.Name} goes on {string.Join(", ", d.On.Select(o => o == "armor" ? "armour" : o + "s"))} only";
        int have = Level(it, id);
        if (have >= lv) return $"It already bears {d.Name} {LvName(have)}";
        if (have == 0 && Used(it) >= Slots(it)) return $"No free rune slot ({Used(it)}/{Slots(it)}): erase a rune first";
        foreach (var (a, b) in _conf) { string o = a == id ? b : b == id ? a : ""; if (o != "" && Level(it, o) > 0) return $"{d.Name} cannot share an item with {Get(o)?.Name ?? o}"; }
        if (d.Trigger && have == 0 && it.Ins != null && it.Ins.Keys.Count(o => Get(o)?.Trigger == true) >= TriggerRunes.PerItem) return $"An item holds {TriggerRunes.PerItem} trigger rune{(TriggerRunes.PerItem == 1 ? "" : "s")} at most: erase the other first";
        return null;
    }
    public static void Inscribe(Item it, string id, int lv) { it.Ins ??= new(); it.Ins[id] = lv; }
    public static void Erase(Item it, string id) { if (it.Ins == null) return; it.Ins.Remove(id); if (it.Ins.Count == 0) it.Ins = null; }

    // ---------------------------------------------------------------- text
    static string KeyText(string k, float v, int lv) => k switch
    {
        "dig" => $"+{v:0}% dig, chop and till speed",
        "unbreak" => $"{v:0}% chance a use costs no durability",
        "fortune" => $"{v:0}% chance of up to {At(_fortuneMax, lv - 1)} extra ore or logs",
        "silk" => "blocks drop themselves",
        "vein" => $"breaks up to {v:0} touching blocks of the same ore or log with it",
        "featherFall" => $"you fall at most {At(_fallCap, Mathf.RoundToInt(v) - 1):0.#} m/s",
        _ => TreeDb.StatText(k, v),
    };
    /// <summary>What a rune does at a level, in words.</summary>
    public static string EffectText(string id, int lv)
    {
        var d = Get(id); if (d == null || d.Levels.Count == 0) return ""; if (d.Trigger) return TriggerRunes.Text(id, lv);
        var m = d.Levels[Math.Clamp(lv, 1, d.Levels.Count) - 1];
        return string.Join(", ", m.Select(kv => KeyText(kv.Key, kv.Value, lv)));
    }
    /// <summary>Extra tooltip lines (ItemTip): a tool's tier, speed and harvest level, then the rune slots and each inscription.</summary>
    public static List<(string text, int size, Color col)> TipLines(Item it)
    {
        var l = ToolDb.TipLines(it); int slots = Slots(it); if (slots <= 0) return l;
        l.Add(($"Rune slots  {Used(it)}/{slots}" + (Used(it) == 0 ? "   (inscribe at a Rune Table)" : ""), 12, new Color(.78f, .7f, 1f)));
        if (it.Ins != null) foreach (var (id, lv) in it.Ins) if (Get(id) is { } d) l.Add(($"  * {d.Name} {LvName(lv)}: {EffectText(id, lv)}", 12, d.Col.Lightened(.25f)));
        return l;
    }

    // ---------------------------------------------------------------- the rune stone picture (ItemPreview "mat:irune_*")
    static StandardMaterial3D M(Color c, float rough, float metal = 0, float emit = 0) => new() { AlbedoColor = c, Roughness = rough, Metallic = metal, EmissionEnabled = emit > 0, Emission = c, EmissionEnergyMultiplier = emit };
    static MeshInstance3D Mi(Mesh m, Material mat, Vector3 pos, Vector3? rot = null, Vector3? scale = null) => new() { Mesh = m, MaterialOverride = mat, Position = pos, RotationDegrees = rot ?? Vector3.Zero, Scale = scale ?? Vector3.One };
    /// <summary>
    /// A stylised rune stone: a rounded slate tablet with a glowing glyph cut into its face in the rune's colour (the strokes are picked from
    /// the rune id, so every rune has its own sign), and one to three glowing studs along the top for its level.
    /// </summary>
    public static Node3D? RuneStone(string mat)
    {
        if (!Parse(mat, out var id, out int lv)) return null; var d = Get(id)!; var col = d.Col;
        var root = new Node3D(); var tilt = new Node3D { RotationDegrees = new Vector3(-12, 18, 0) }; root.AddChild(tilt);
        var stone = M(new Color(.32f, .3f, .36f).Lerp(col, .12f), .85f);
        tilt.AddChild(Mi(new BoxMesh { Size = new Vector3(.62f, .82f, .16f) }, stone, Vector3.Zero));
        foreach (float y in new[] { -.41f, .41f }) tilt.AddChild(Mi(new CylinderMesh { TopRadius = .08f, BottomRadius = .08f, Height = .62f, RadialSegments = 10 }, stone, new Vector3(0, y, 0), new Vector3(0, 0, 90), new Vector3(1, 1, 1)));
        tilt.AddChild(Mi(new BoxMesh { Size = new Vector3(.5f, .7f, .02f) }, M(new Color(.16f, .15f, .2f), .9f), new Vector3(0, 0, .081f)));
        // the glyph: a stave and two to four branches picked from the id
        var glow = M(col.Lightened(.2f), .3f, 0, 2.2f); uint h = 2166136261; foreach (char ch in id) { h ^= ch; h *= 16777619; }
        const float z = .095f;
        tilt.AddChild(Mi(new BoxMesh { Size = new Vector3(.045f, .56f, .02f) }, glow, new Vector3(0, 0, z)));
        int n = 2 + (int)(h % 3);
        for (int i = 0; i < n; i++)
        {
            uint b = h >> (i * 5); float y = -.2f + .4f * ((b & 7) / 7f); float ang = ((b >> 3) & 1) == 0 ? 40 : -40; float side = (i % 2 == 0) ? 1 : -1;
            tilt.AddChild(Mi(new BoxMesh { Size = new Vector3(.2f, .04f, .02f) }, glow, new Vector3(side * .085f, y, z), new Vector3(0, 0, ang * side)));
        }
        if ((h & 64) != 0) tilt.AddChild(Mi(new TorusMesh { InnerRadius = .14f, OuterRadius = .17f, Rings = 20, RingSegments = 4 }, glow, new Vector3(0, 0, z), new Vector3(90, 0, 0), new Vector3(1, .3f, 1)));
        // the level: studs along the top edge
        for (int i = 0; i < lv; i++) tilt.AddChild(Mi(new SphereMesh { Radius = .045f, Height = .09f }, M(col, .2f, .2f, 1.6f), new Vector3((i - (lv - 1) / 2f) * .13f, .36f, .1f)));
        return root;
    }
}
