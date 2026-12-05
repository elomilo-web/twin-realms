using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Godot;

namespace TwinRealms;

public enum TKind { Num, Bool, Color }

/// <summary>One tunable value the dev menu shows: a leaf of data/tuning.json "game" (or a Tune.F path only the code knows), or a leaf of a data file.</summary>
public sealed class Tunable
{
    /// <summary>"" = data/tuning.json "game" (read by Tune.F); otherwise the data file name ("look.json").</summary>
    public string File = "";
    /// <summary>Dotted path inside "game" or inside the file; a number part indexes a list ("items.weapon.dmg.1").</summary>
    public string Path = "";
    public TKind Kind;
    /// <summary>The value without the owner's edits (data file + data/tuning.json "files"; or tuning.json "game"; or the code default).</summary>
    public double BaseNum; public bool BaseBool; public string BaseText = "";
    /// <summary>The help of the enclosing section (its "_help" and other "_...Help" notes), and the sentences of it that name this key.</summary>
    public string SectionHelp = "", Help = "";
    public string Category = "", Group = "";
    /// <summary>Tune.F path that is not in data/tuning.json: its value is the default written in the code.</summary>
    public bool CodeOnly; public float? CodeDefault;
    /// <summary>"live" (next read uses it), "reload" (applies when the menu reloads that system, done automatically), "restart".</summary>
    public string Live = "restart";
    public string Key => (File == "" ? "game" : File) + ":" + Path;
    /// <summary>The path below the group's own prefix (what a row shows).</summary>
    public string Rel = "";
}

/// <summary>
/// Dev menu backend (scripts/dev/DevMenu.cs is the panel): finds every tunable value automatically, keeps the owner's edits in an override
/// layer, saves them to user://dev_tuning.json (laid over data/tuning.json and the data files at every start), reloads the systems that can
/// take a change live, and exports the changed values in the exact data/tuning.json shape. Edits are local to this computer only: they are
/// never sent anywhere, the menu does not open as a client in someone else's world, and automated runs (captures, bots, --server) ignore them.
/// Hooks: Tune.F asks TryGame first; JsonUtil.Load lays ApplyFile over a file after data/tuning.json "files".
/// </summary>
public static class DevTunables
{
    public const string SavePath = "user://dev_tuning.json", ExportPath = "user://dev_tuning_export.json", BackupPath = "user://dev_tuning_backup.json";
    static readonly JsonDocumentOptions Opts = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    // copy-on-write snapshots: read lock-free from any thread (JsonUtil.Load can run on worker threads), replaced on the main thread
    static volatile Dictionary<string, object> _game = new();
    static volatile Dictionary<string, Dictionary<string, object>> _files = new();
    static readonly Dictionary<string, (double lo, double hi)> _bounds = new();
    static bool _enabled = true;
    /// <summary>Automated runs (captures, bots, the dedicated server, picture tools) never use the owner's edits, so they stay reproducible.</summary>
    public static readonly bool Suppressed;
    /// <summary>Number of game edits in force (0 when off): Tune.F's fast check.</summary>
    public static volatile int GameEdits;
    public static bool Dirty;

    static DevTunables()
    {
        try
        {
            var args = OS.GetCmdlineUserArgs();
            Suppressed = !args.Contains("--dev-tuning") && args.Any(a => a.StartsWith("--") && a != "--no-update" && a != "--log-casts");
        }
        catch { }
        Load();
    }

    public static bool Enabled { get => _enabled; set { _enabled = value; Refresh(); Dirty = true; } }
    static bool On => _enabled && !Suppressed;
    static void Refresh() => GameEdits = On ? _game.Count : 0;

    // ---------------------------------------------------------------- hooks (Tune.F, JsonUtil.Load)
    public static bool TryGame(string path, out float v)
    {
        v = 0; if (!On) return false;
        if (_game.TryGetValue(path, out var o) && o is double d) { v = (float)d; return true; }
        return false;
    }
    public static bool HasFileEdits(string file) => On && _files.TryGetValue(file, out var m) && m.Count > 0;
    public static void ApplyFile(string file, JsonObject root)
    {
        if (!On || !_files.TryGetValue(file, out var m)) return;
        foreach (var (path, val) in m) SetPath(root, path.Split('.'), ToNode(val));
    }

    // ---------------------------------------------------------------- edits
    public static object? Edit(Tunable t) => Edit(t.File, t.Path);
    public static object? Edit(string file, string path)
    {
        if (file == "") return _game.TryGetValue(path, out var g) ? g : null;
        return _files.TryGetValue(file, out var m) && m.TryGetValue(path, out var f) ? f : null;
    }
    public static bool Changed(Tunable t) => Edit(t) != null;
    /// <summary>The value in force: the owner's edit, else the base value.</summary>
    public static object Value(Tunable t) => Edit(t) ?? Base(t);
    public static object Base(Tunable t) => t.Kind switch { TKind.Bool => t.BaseBool, TKind.Color => t.BaseText, _ => t.BaseNum };
    public static int Count => _game.Count + _files.Values.Sum(m => m.Count);
    public static IEnumerable<(string file, string path, object val)> AllEdits()
    {
        foreach (var (p, v) in _game.OrderBy(k => k.Key, StringComparer.Ordinal)) yield return ("", p, v);
        foreach (var (f, m) in _files.OrderBy(k => k.Key, StringComparer.Ordinal)) foreach (var (p, v) in m.OrderBy(k => k.Key, StringComparer.Ordinal)) yield return (f, p, v);
    }

    /// <summary>Sets (or with null removes) the owner's edit of a value. A value equal to the base removes the edit.</summary>
    public static void Set(Tunable t, object? v)
    {
        if (v != null && Same(v, Base(t))) v = null;
        Set(t.File, t.Path, v);
    }
    public static void Set(string file, string path, object? v)
    {
        if (v is float f) v = (double)f; if (v is int i) v = (double)i;
        if (file == "")
        {
            var g = new Dictionary<string, object>(_game);
            if (v == null) g.Remove(path); else g[path] = v;
            _game = g;
        }
        else
        {
            var all = new Dictionary<string, Dictionary<string, object>>(_files);
            var m = all.TryGetValue(file, out var old) ? new Dictionary<string, object>(old) : new Dictionary<string, object>();
            if (v == null) m.Remove(path); else m[path] = v;
            if (m.Count == 0) all.Remove(file); else all[file] = m;
            _files = all;
        }
        Refresh(); Dirty = true;
    }
    public static void ResetAll()
    {
        if (Count > 0) Save(BackupPath);
        _game = new(); _files = new(); Refresh(); Dirty = true;
    }
    static bool Same(object a, object b) => a switch
    {
        double x when b is double y => Math.Abs(x - y) <= 1e-9 * Math.Max(1, Math.Abs(y)),
        bool x when b is bool y => x == y,
        string x when b is string y => string.Equals(x.TrimStart('#'), y.TrimStart('#'), StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    public static (double lo, double hi) Bounds(Tunable t)
    {
        if (_bounds.TryGetValue(t.Key, out var b)) return b;
        double v = t.BaseNum;
        if (v == 0) return (0, 1);
        return v > 0 ? (0, v * 2) : (v * 2, -v * 2);
    }
    public static void SetBounds(Tunable t, double lo, double hi) { if (hi > lo) { _bounds[t.Key] = (lo, hi); Dirty = true; } }

    // ---------------------------------------------------------------- persistence (user://dev_tuning.json)
    static void Load()
    {
        try
        {
            if (!Godot.FileAccess.FileExists(SavePath)) return;
            using var f = Godot.FileAccess.Open(SavePath, Godot.FileAccess.ModeFlags.Read); if (f == null) return;
            if (JsonNode.Parse(f.GetAsText(), null, Opts) is not JsonObject r) return;
            _enabled = r["enabled"] is not JsonValue ev || !ev.TryGetValue<bool>(out var en) || en;
            var g = new Dictionary<string, object>();
            if (r["game"] is JsonObject go) foreach (var (k, v) in go) if (FromNode(v) is { } o) g[k] = o;
            var fs = new Dictionary<string, Dictionary<string, object>>();
            if (r["files"] is JsonObject fo)
                foreach (var (file, m) in fo)
                    if (m is JsonObject mo) { var d = new Dictionary<string, object>(); foreach (var (k, v) in mo) if (FromNode(v) is { } o) d[k] = o; if (d.Count > 0) fs[file] = d; }
            if (r["bounds"] is JsonObject bo)
                foreach (var (k, v) in bo) if (v is JsonArray a && a.Count == 2 && a[0] is JsonValue a0 && a[1] is JsonValue a1 && a0.TryGetValue<double>(out var lo) && a1.TryGetValue<double>(out var hi)) _bounds[k] = (lo, hi);
            _game = g; _files = fs; Refresh();
            if (Count > 0) GD.Print($"[DEV] {Count} dev menu edit(s) from {SavePath}" + (On ? "" : Suppressed ? " (ignored: automated run)" : " (switched off)"));
        }
        catch (Exception e) { GD.PushError("dev_tuning.json could not be read: " + e.Message); }
    }
    public static void Save() => Save(SavePath);
    static void Save(string path)
    {
        try
        {
            var r = new JsonObject { ["_note"] = "Twin Realms dev menu edits (/dev). Laid over data/tuning.json and the data files at every start. /dev export writes them in the tuning.json shape.", ["enabled"] = _enabled };
            var g = new JsonObject(); foreach (var (k, v) in _game.OrderBy(k => k.Key, StringComparer.Ordinal)) g[k] = ToNode(v); r["game"] = g;
            var fs = new JsonObject();
            foreach (var (file, m) in _files.OrderBy(k => k.Key, StringComparer.Ordinal)) { var mo = new JsonObject(); foreach (var (k, v) in m.OrderBy(k => k.Key, StringComparer.Ordinal)) mo[k] = ToNode(v); fs[file] = mo; }
            r["files"] = fs;
            var bo = new JsonObject(); foreach (var (k, (lo, hi)) in _bounds) bo[k] = new JsonArray(Num(lo), Num(hi)); r["bounds"] = bo;
            using var f = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Write);
            f?.StoreString(r.ToJsonString(Pretty));
            if (path == SavePath) Dirty = false;
        }
        catch (Exception e) { GD.PushError("dev_tuning.json could not be written: " + e.Message); }
    }
    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // ---------------------------------------------------------------- JSON helpers
    static readonly Regex HexRx = new("^#?([0-9a-fA-F]{6}|[0-9a-fA-F]{8})$", RegexOptions.Compiled);
    public static bool IsHex(string s) => HexRx.IsMatch(s);
    static JsonNode Num(double d) => Math.Abs(d - Math.Round(d)) < 1e-9 && Math.Abs(d) < 1e15 ? JsonValue.Create((long)Math.Round(d)) : JsonValue.Create(d);
    public static JsonNode ToNode(object v) => v switch { double d => Num(d), bool b => JsonValue.Create(b), string s => JsonValue.Create(s), _ => JsonValue.Create(v.ToString() ?? "") };
    static object? FromNode(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        var k = v.GetValueKind();
        if (k == JsonValueKind.Number && v.TryGetValue<double>(out var d)) return d;
        if (k is JsonValueKind.True or JsonValueKind.False) return k == JsonValueKind.True;
        if (k == JsonValueKind.String && v.TryGetValue<string>(out var s)) return s;
        return null;
    }
    /// <summary>Sets a dotted path in a JSON tree: objects are created on the way, list indexes must exist.</summary>
    public static void SetPath(JsonNode root, string[] parts, JsonNode val)
    {
        JsonNode cur = root;
        for (int i = 0; i < parts.Length; i++)
        {
            string p = parts[i]; bool last = i == parts.Length - 1;
            if (cur is JsonObject o)
            {
                if (last) { o[p] = val; return; }
                if (o[p] is not JsonNode next) { next = new JsonObject(); o[p] = next; }
                cur = next;
            }
            else if (cur is JsonArray a && int.TryParse(p, out int idx) && idx >= 0 && idx < a.Count)
            {
                if (last) { a[idx] = val; return; }
                if (a[idx] is not JsonNode next) return;
                cur = next;
            }
            else return;
        }
    }
    public static JsonNode? GetPath(JsonNode? n, string path)
    {
        foreach (var p in path.Split('.')) { n = n is JsonObject o ? o[p] : n is JsonArray a && int.TryParse(p, out int i) && i >= 0 && i < a.Count ? a[i] : null; if (n == null) return null; }
        return n;
    }
    public static string Show(object v) => v switch { double d => d.ToString("0.######", CultureInfo.InvariantCulture), bool b => b ? "true" : "false", _ => v.ToString() ?? "" };

    // ---------------------------------------------------------------- discovery
    // data files: which menu category they belong to ("file:section" wins over "file"). Files not listed land in "Other data".
    static readonly Dictionary<string, string> FileCat = new(StringComparer.OrdinalIgnoreCase)
    {
        ["look.json"] = "Look & Lighting", ["look.json:weather"] = "Weather", ["ui_theme.json"] = "Interface",
        ["feel.json"] = "Combat", ["feel.json:camera"] = "Camera", ["feel.json:move"] = "Movement", ["feel.json:walk"] = "Animation",
        ["attacks.json"] = "Combat", ["durability.json"] = "Economy & Items",
        ["ambient.json"] = "Audio", ["music.json"] = "Audio", ["instruments.json"] = "Audio",
        ["blocks.json"] = "World & Blocks", ["world.json"] = "World & Blocks", ["build.json"] = "World & Blocks", ["buildlib.json"] = "World & Blocks",
        ["flora.json"] = "World & Blocks", ["env.json"] = "World & Blocks", ["towns.json"] = "World & Blocks", ["breakables.json"] = "World & Blocks", ["blockdrops.json"] = "World & Blocks",
        ["gather.json"] = "Gathering & Crafting", ["life.json"] = "Gathering & Crafting", ["cooking.json"] = "Gathering & Crafting", ["fishing.json"] = "Gathering & Crafting",
        ["farm.json"] = "Gathering & Crafting", ["stations.json"] = "Gathering & Crafting", ["gems.json"] = "Gathering & Crafting",
        ["auction.json"] = "Economy & Items", ["valor.json"] = "Economy & Items", ["tavern.json"] = "Economy & Items", ["loot.json"] = "Economy & Items",
        ["avatar.json"] = "Avatar & Animation", ["creator.json"] = "Avatar & Animation", ["fit.json"] = "Avatar & Animation", ["forms.json"] = "Avatar & Animation",
        ["enemies.json"] = "Monsters", ["creatures.json"] = "Monsters", ["wildlife.json"] = "Monsters", ["dungeons.json"] = "Monsters",
        ["progression.json"] = "Progression", ["stats.json"] = "Progression", ["status.json"] = "Progression", ["modtree.json"] = "Progression",
        ["online.json"] = "Online & Social", ["social.json"] = "Online & Social",
        ["gear_fx.json"] = "Effects", ["spellfx.json"] = "Effects", ["effekseer.json"] = "Effects",
    };
    /// <summary>Big content tables (lists of things, not tuning): only under "Content data", read when that box is ticked.</summary>
    static readonly HashSet<string> ContentFiles = new(StringComparer.OrdinalIgnoreCase)
    { "weapons.json", "items.json", "quests.json", "spellcards.json", "skills.json", "pets.json", "uniques.json", "kit.json", "classes.json", "races.json",
      "lands.json", "zones.json", "sites.json", "wayside.json", "weapon_finds.json" };
    /// <summary>Text, story and generated tables: never shown.</summary>
    static readonly HashSet<string> SkipFiles = new(StringComparer.OrdinalIgnoreCase)
    { "tuning.json", "ear_morphs.json", "story.json", "npcs.json", "skilltree.json", "skilltree_adv.json", "spellhelp.json", "tips.json", "observe_scenes.json", "release.json" };
    // tuning.json "game" top-level keys -> category; keys not listed are guessed from their name
    static readonly Dictionary<string, string> GameCat = new(StringComparer.OrdinalIgnoreCase)
    {
        ["hitbox"] = "Combat", ["poise"] = "Combat", ["roll"] = "Combat", ["backstep"] = "Combat", ["parry"] = "Combat", ["backstab"] = "Combat", ["guard"] = "Combat",
        ["perfectDodge"] = "Combat", ["attack"] = "Combat", ["melee"] = "Combat", ["feel"] = "Combat",
        ["rm"] = "Animation", ["life"] = "Animation", ["death"] = "Animation",
        ["move"] = "Movement", ["lock"] = "Movement", ["stamina"] = "Movement", ["fastTravel"] = "Movement",
        ["player"] = "Player stats", ["enemyAtk"] = "Monsters", ["monsters"] = "Monsters",
        ["world"] = "World & Blocks", ["time"] = "World & Blocks", ["items"] = "Economy & Items", ["shop"] = "Economy & Items",
        ["arena"] = "Arena & Duel", ["duel"] = "Arena & Duel",
    };
    static string GuessCat(string key)
    {
        string k = key.ToLowerInvariant();
        if (k.Contains("cam")) return "Camera"; if (k.Contains("block") || k.Contains("dig") || k.Contains("world") || k.Contains("chunk")) return "World & Blocks";
        if (k.Contains("look") || k.Contains("light") || k.Contains("sky") || k.Contains("fog")) return "Look & Lighting";
        if (k.Contains("weather") || k.Contains("rain")) return "Weather"; if (k.Contains("sound") || k.Contains("music") || k.Contains("audio")) return "Audio";
        if (k.Contains("anim") || k.Contains("pose")) return "Animation"; if (k.Contains("enemy") || k.Contains("monster") || k.Contains("creature")) return "Monsters";
        if (k.Contains("net") || k.Contains("online")) return "Online & Social";
        return "Other (code)";
    }
    /// <summary>The order of the categories in the menu's tree.</summary>
    public static readonly string[] CatOrder = { "Combat", "Movement", "Camera", "Player stats", "Monsters", "Animation", "Avatar & Animation", "World & Blocks", "Look & Lighting",
        "Weather", "Effects", "Audio", "Economy & Items", "Gathering & Crafting", "Progression", "Arena & Duel", "Online & Social", "Interface", "Other (code)", "Other data", "Content data" };

    /// <summary>Which data file edits take effect without a restart (see Reload). Everything in tuning.json "game" is read by Tune.F, mostly at use.</summary>
    static string LiveOf(string file, string section) => file switch
    {
        "feel.json" => "reload",
        "look.json" => section is "env" or "sky" or "water" ? "reload" : "restart",
        "attacks.json" or "valor.json" or "auction.json" or "social.json" or "dungeons.json" or "enemies.json" => "reload",
        _ => "restart",
    };

    static List<Tunable>? _cache; static bool _cacheContent;
    static Dictionary<string, float>? _srcScan;
    static readonly Dictionary<string, JsonNode?> _baseFiles = new();

    /// <summary>Every tunable, found fresh (new keys in the data files and new Tune.F calls show up). Content tables only when asked.</summary>
    public static List<Tunable> Discover(bool content, bool fresh = false)
    {
        if (!fresh && _cache != null && _cacheContent == content) return _cache;
        var list = new List<Tunable>(); _baseFiles.Clear();
        // 1. data/tuning.json "game"
        var game = JsonUtil.Tuning()?["game"] as JsonObject;
        if (game != null)
            foreach (var (top, node) in game)
            {
                if (top.StartsWith("_") || node == null) continue;
                string cat = GameCat.TryGetValue(top, out var c) ? c : GuessCat(top);
                if (node is JsonObject) Walk(node, top, "", "", 0, list, t => { t.Category = cat; t.Group = "tuning: " + top; t.Live = "live"; }, numOnly: true);
                else Walk(node, top, "", "", 0, list, t => { t.Category = cat; t.Group = "tuning: (top)"; t.Live = "live"; }, numOnly: true);
            }
        // 2. Tune.F paths the code uses that tuning.json does not have (seen this session, or found in the scripts)
        var known = new HashSet<string>(list.Select(t => t.Path));
        var code = new Dictionary<string, float>(SourceScan());
        foreach (var (p, d) in Tune.Seen) code[p] = d;
        foreach (var (p, d) in code.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var hit = list.FirstOrDefault(t => t.File == "" && t.Path == p);
            if (hit != null) { hit.CodeDefault = d; continue; }
            if (!known.Add(p)) continue;
            string top = p.Split('.')[0]; string cat = GameCat.TryGetValue(top, out var c) ? c : GuessCat(top);
            list.Add(new Tunable { File = "", Path = p, Kind = TKind.Num, BaseNum = d, CodeOnly = true, CodeDefault = d, Category = cat, Group = "tuning: " + top, Live = "live",
                Rel = p.Contains('.') ? p[(p.IndexOf('.') + 1)..] : p, Help = "Only in the code (not in data/tuning.json yet): exporting it adds it there." });
        }
        // 3. the data files
        foreach (var fn in DataFiles())
        {
            if (SkipFiles.Contains(fn)) continue;
            bool isContent = ContentFiles.Contains(fn);
            JsonNode? root;
            if (isContent && !content) continue;
            try { using var doc = JsonUtil.Load("res://data/" + fn, false); root = JsonNode.Parse(doc.RootElement.GetRawText(), null, Opts); }
            catch (Exception e) { GD.PushError($"dev menu: {fn}: {e.Message}"); continue; }
            if (root is not JsonObject ro) continue;
            if (!isContent && fn.Length > 0 && !FileCat.ContainsKey(fn) && ro.ToJsonString().Length > 60000) { if (!content) continue; isContent = true; }
            _baseFiles[fn] = root;
            string fileHelp; try { fileHelp = HelpOf(ro); } catch (Exception e) { GD.PushWarning($"[DEV] {fn} skipped: {e.Message}"); continue; }
            int before = list.Count;
            foreach (var (sec, node) in ro)
            {
                if (sec.StartsWith("_") || node == null) continue;
                string cat = isContent ? "Content data" : FileCat.TryGetValue(fn + ":" + sec, out var c1) ? c1 : FileCat.TryGetValue(fn, out var c2) ? c2 : "Other data";
                string live = LiveOf(fn, sec), file = fn;
                bool leaf = node is JsonValue;
                try { Walk(node, sec, leaf ? fileHelp : "", "", 0, list, t => { t.File = file; t.Category = cat; t.Group = leaf ? file : file + " > " + sec; t.Live = live; }, numOnly: false, fileHelp: fileHelp); }
                catch (Exception e) { GD.PushWarning($"[DEV] {fn} > {sec} skipped: {e.Message}"); }   // one odd section (e.g. a duplicated key) must not empty the whole menu
                if (list.Count - before > 6000) break;   // a runaway table: enough
            }
        }
        foreach (var t in list) if (t.Rel == "") t.Rel = t.Path.Contains('.') && t.Group != "tuning: (top)" && !t.Group.EndsWith(".json") ? t.Path[(t.Path.IndexOf('.') + 1)..] : t.Path;
        _cache = list; _cacheContent = content;
        return list;
    }

    static IEnumerable<string> DataFiles()
    {
        string[] files; try { files = DirAccess.GetFilesAt("res://data"); } catch { files = Array.Empty<string>(); }
        return files.Select(f => f.EndsWith(".remap") ? f[..^6] : f).Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).Distinct().OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The notes of a JSON object: "_help" first, then any other "_..." text (or list of texts).</summary>
    static string HelpOf(JsonObject o)
    {
        var parts = new List<string>();
        if (o["_help"] is JsonValue h && h.TryGetValue<string>(out var hs)) parts.Add(hs);
        foreach (var (k, v) in o)
        {
            if (!k.StartsWith("_") || k == "_help") continue;
            if (v is JsonValue jv && jv.TryGetValue<string>(out var s) && s.Contains(' ')) parts.Add(s);
            else if (v is JsonArray a && a.All(x => x is JsonValue xv && xv.GetValueKind() == JsonValueKind.String)) parts.Add(string.Join(" ", a.Select(x => x!.GetValue<string>())));
        }
        return string.Join("\n", parts);
    }

    static void Walk(JsonNode node, string path, string help, string fileHelp0, int depth, List<Tunable> list, Action<Tunable> init, bool numOnly, string fileHelp = "")
    {
        if (depth > 12) return;
        switch (node)
        {
            case JsonObject o:
            {
                string h = HelpOf(o); string sh = h != "" ? h : help;
                foreach (var (k, v) in o) { if (k.StartsWith("_") || v == null) continue; Walk(v, path + "." + k, sh, fileHelp0, depth + 1, list, init, numOnly, fileHelp); }
                break;
            }
            case JsonArray a:
                for (int i = 0; i < a.Count && i < 400; i++) if (a[i] is { } v) Walk(v, path + "." + i, help, fileHelp0, depth + 1, list, init, numOnly, fileHelp);
                break;
            case JsonValue v:
            {
                var kind = v.GetValueKind(); Tunable? t = null;
                if (kind == JsonValueKind.Number && v.TryGetValue<double>(out var d)) t = new Tunable { Kind = TKind.Num, BaseNum = d };
                else if (!numOnly && kind is JsonValueKind.True or JsonValueKind.False) t = new Tunable { Kind = TKind.Bool, BaseBool = kind == JsonValueKind.True };
                else if (!numOnly && kind == JsonValueKind.String && v.TryGetValue<string>(out var s) && IsHex(s)) t = new Tunable { Kind = TKind.Color, BaseText = s };
                if (t == null) return;
                t.Path = path; t.SectionHelp = help != "" ? help : fileHelp; t.Help = KeyHelp(t.SectionHelp, LastWord(path));
                init(t); list.Add(t);
                break;
            }
        }
    }
    static string LastWord(string path) { var parts = path.Split('.'); for (int i = parts.Length - 1; i >= 0; i--) if (!int.TryParse(parts[i], out _)) return parts[i]; return path; }
    /// <summary>The sentences of a section's help that name this key.</summary>
    static string KeyHelp(string help, string key)
    {
        if (help == "" || key.Length < 2) return "";
        var rx = new Regex(@"(?<![A-Za-z0-9_])" + Regex.Escape(key) + @"(?![A-Za-z0-9_])");
        var hits = Regex.Split(help, @"(?<=[.;])\s+|\n").Where(s => rx.IsMatch(s)).Take(2).ToList();
        return string.Join(" ", hits).Trim();
    }

    /// <summary>Tune.F / Tune.I calls with a plain number default, read from the C# sources (editor runs only: exported games have no .cs files).</summary>
    static Dictionary<string, float> SourceScan()
    {
        if (_srcScan != null) return _srcScan;
        var res = new Dictionary<string, float>();
        var rx = new Regex(@"Tune\.(?:F|I)\(\s*""([A-Za-z0-9_.]+)""\s*,\s*(-?[0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?)[fFdD]?\s*\)", RegexOptions.Compiled);
        void Scan(string dir, int depth)
        {
            if (depth > 6) return;
            try
            {
                foreach (var f in DirAccess.GetFilesAt(dir))
                {
                    if (!f.EndsWith(".cs")) continue;
                    using var fa = Godot.FileAccess.Open(dir + "/" + f, Godot.FileAccess.ModeFlags.Read); if (fa == null) continue;
                    foreach (Match m in rx.Matches(fa.GetAsText()))
                        if (float.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) res.TryAdd(m.Groups[1].Value, d);
                }
                foreach (var d in DirAccess.GetDirectoriesAt(dir)) Scan(dir + "/" + d, depth + 1);
            }
            catch { }
        }
        if (DirAccess.DirExistsAbsolute("res://scripts")) Scan("res://scripts", 0);
        return _srcScan = res;
    }

    // ---------------------------------------------------------------- live reload
    static readonly System.Reflection.BindingFlags SF = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
    static Type? T(string name) => typeof(DevTunables).Assembly.GetType("TwinRealms." + name);
    static bool SetStatic(string type, string field, object? v) { try { var f = T(type)?.GetField(field, SF); if (f == null) return false; f.SetValue(null, v); return true; } catch { return false; } }
    static bool ClearStatic(string type, string field)
    {
        try { var o = T(type)?.GetField(field, SF)?.GetValue(null); if (o is System.Collections.IDictionary d) { d.Clear(); return true; } if (o is System.Collections.IList l) { l.Clear(); return true; } } catch { }
        return false;
    }
    static bool CallStatic(string type, string method) { try { var m = T(type)?.GetMethod(method, SF, null, Type.EmptyTypes, null); if (m == null) return false; m.Invoke(null, null); return true; } catch (Exception e) { GD.PushError($"dev menu reload {type}.{method}: {e.InnerException?.Message ?? e.Message}"); return false; } }

    /// <summary>Makes the systems that read this data file read it again (with the edits). Returns what was done ("" = needs a restart).</summary>
    public static string Reload(string file)
    {
        bool ok;
        switch (file)
        {
            case "feel.json":
                ok = SetStatic("Feel", "_loaded", false) & SetStatic("Feel", "_impLoaded", false) & SetStatic("Feel", "_comboEl", null);
                return ok && CallStatic("Feel", "Load") ? "feel reloaded" : "";
            case "look.json":
                ok = ClearStatic("World", "LookF") & ClearStatic("World", "LookC");
                if (!ok || !CallStatic("World", "LoadLook")) return "";
                ReapplyEnv(); return "sky, light, fog and water re-applied";
            case "attacks.json":
                SetStatic("Attacks", "_doc", null); ClearStatic("Attacks", "_styles"); ClearStatic("Attacks", "_mods"); ClearStatic("Attacks", "_modOrder"); return "attacks re-read";
            case "valor.json": return SetStatic("Valor", "_doc", null) ? "valor re-read" : "";
            case "auction.json": return SetStatic("Auction", "_loaded", false) ? "auction re-read" : "";
            case "social.json": return SetStatic("SocialCfg", "_loaded", false) ? "social re-read" : "";
            case "dungeons.json": return SetStatic("Dungeon", "_doc", null) ? "dungeon numbers re-read" : "";
            case "enemies.json": return SetStatic("EnemyDb", "_defs", null) ? "monster stats re-read (new spawns)" : "";
        }
        return "";
    }

    /// <summary>The look.json env values that World.BuildEnvironment sets only once (the rest it reads every frame).</summary>
    static void ReapplyEnv()
    {
        if (World.I is not { } w || !GodotObject.IsInstanceValid(w) || w.Env?.Environment is not { } env) return;
        using var doc = JsonUtil.Load("res://data/look.json");
        if (!doc.RootElement.TryGetProperty("env", out var e)) return;
        float F(string k, float d) => JsonUtil.F(e, k, d);
        env.TonemapMode = (Godot.Environment.ToneMapper)(int)F("tonemapMode", 3); env.TonemapExposure = F("exposure", 1f); env.TonemapWhite = F("white", 7f);
        env.FogAerialPerspective = F("aerial", .55f); env.FogSkyAffect = F("skyAffect", .45f); env.FogHeight = F("fogHeight", 30f); env.FogHeightDensity = F("fogHeightDensity", .0035f);
        env.GlowBloom = F("glowBloom", .04f); env.SsaoIntensity = F("ssaoIntensity", 1.8f); env.SsaoRadius = F("ssaoRadius", 1.3f);
        env.AdjustmentContrast = F("contrast", 1.12f); env.AdjustmentBrightness = F("brightness", 1f);
        env.SdfgiEnergy = F("giEnergy", .9f); env.SsilIntensity = F("ssil", 1f);
        if (w.Sun != null && GodotObject.IsInstanceValid(w.Sun)) w.Sun.LightAngularDistance = F("sunSoftness", 0f);
        try { w.ApplyQuality(); } catch { }
    }

    // ---------------------------------------------------------------- export
    /// <summary>The changed values in the exact data/tuning.json shape ({"game": {...}, "files": {"look.json": {...}}}) plus "_changes" (old -> new).</summary>
    public static string ExportJson(out List<string> changes)
    {
        changes = new List<string>();
        var r = new JsonObject
        {
            ["_README"] = new JsonArray(
                "Twin Realms dev menu export, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + ". Only the values the owner changed.",
                "Same shape as data/tuning.json: merge 'game' into its 'game' and 'files' into its 'files' (objects key by key; a list replaces the whole list). See docs/DEVMENU.md.",
                "Keys starting with _ are notes; '_changes' lists every change as old -> new."),
        };
        var game = new JsonObject(); var gameBase = JsonUtil.Tuning()?["game"];
        foreach (var (p, v) in _game.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var old = GetPath(gameBase, p); string oldS = old is JsonValue ov ? ov.ToJsonString() : Tune.Seen.TryGetValue(p, out var cd) ? Show((double)cd) + " (code default)" : "(not set)";
            Nest(game, gameBase, p, v); changes.Add($"game {p}: {oldS} -> {Show(v)}");
        }
        r["game"] = game;
        var files = new JsonObject();
        foreach (var (f, m) in _files.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var fb = BaseFile(f); var fo = new JsonObject();
            foreach (var (p, v) in m.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                var old = GetPath(fb, p); Nest(fo, fb, p, v);
                changes.Add($"{f} {p}: {(old is JsonValue ov ? ov.ToJsonString() : "(not set)")} -> {Show(v)}");
            }
            files[f] = fo;
        }
        r["files"] = files;
        var ch = new JsonArray(); foreach (var c in changes) ch.Add(c); r["_changes"] = ch;
        return r.ToJsonString(Pretty);
    }
    static JsonNode? BaseFile(string f)
    {
        if (_baseFiles.TryGetValue(f, out var n)) return n;
        try { using var doc = JsonUtil.Load("res://data/" + f, false); n = JsonNode.Parse(doc.RootElement.GetRawText()); } catch { n = null; }
        return _baseFiles[f] = n;
    }
    /// <summary>Puts one change into the nested export object; a path through a list writes the whole list (tuning.json replaces lists whole).</summary>
    static void Nest(JsonObject outRoot, JsonNode? baseRoot, string path, object v)
    {
        var parts = path.Split('.'); JsonObject o = outRoot; JsonNode? b = baseRoot;
        for (int i = 0; i < parts.Length; i++)
        {
            string k = parts[i];
            if (i == parts.Length - 1) { o[k] = ToNode(v); return; }
            var bc = b is JsonObject bo ? bo[k] : null;
            if (bc is JsonArray arr)
            {
                if (o[k] is not JsonArray oa) { oa = (JsonArray)arr.DeepClone(); o[k] = oa; }
                SetPath(oa, parts[(i + 1)..], ToNode(v)); return;
            }
            if (o[k] is not JsonObject child) { child = new JsonObject(); o[k] = child; }
            o = child; b = bc;
        }
    }

    /// <summary>Writes the export to user://dev_tuning_export.json, a copy to exports/ next to the game (the project folder in the editor) and the clipboard. Returns the lines to print.</summary>
    public static string Export()
    {
        if (Count == 0) return "nothing to export: no values changed (the dev menu marks changed rows with *)";
        Discover(_cacheContent);   // base values for old -> new
        string json = ExportJson(out var changes);
        var lines = new List<string> { $"exported {changes.Count} change(s):" };
        lines.AddRange(changes.Take(25).Select(c => "  " + c)); if (changes.Count > 25) lines.Add($"  ... and {changes.Count - 25} more (see the file)");
        try { using var f = Godot.FileAccess.Open(ExportPath, Godot.FileAccess.ModeFlags.Write); f?.StoreString(json); lines.Add("saved: " + ProjectSettings.GlobalizePath(ExportPath)); }
        catch (Exception e) { lines.Add("could not write " + ExportPath + ": " + e.Message); }
        try
        {
            string dir = OS.HasFeature("editor") ? ProjectSettings.GlobalizePath("res://") : OS.GetExecutablePath().GetBaseDir();
            dir = System.IO.Path.Combine(dir, "exports"); System.IO.Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string a = System.IO.Path.Combine(dir, $"dev_tuning_export_{stamp}.json"), b = System.IO.Path.Combine(dir, "dev_tuning_export.json");
            System.IO.File.WriteAllText(a, json); System.IO.File.WriteAllText(b, json);
            lines.Add("copy: " + System.IO.Path.GetFullPath(a));
        }
        catch (Exception e) { lines.Add("(no copy next to the game: " + e.Message + ")"); }
        try { DisplayServer.ClipboardSet(json); lines.Add("the JSON is on the clipboard: paste it to send it"); } catch { }
        return string.Join("\n", lines);
    }
}
