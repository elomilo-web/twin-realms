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
    /// <summary>"live" (next read uses it), "reload" (applies when the menu reloads that system, done automatically), "world" (the World Lab
    /// rebuilds part <see cref="Part"/> of the running world, scripts/dev/WorldLab.cs), "restart".</summary>
    public string Live = "restart";
    /// <summary>For Live "world": the world part to rebuild ("blocks", "terrain", "vegetation", "flora", "hero", "npcs", "monsters").</summary>
    public string Part = "";
    public string Key => (File == "" ? "game" : File) + ":" + Path;
    /// <summary>The path below the group's own prefix (what a row shows).</summary>
    public string Rel = "";
    /// <summary>Plain-language name ("Fog Height Density"), the parents inside the group ("Variety"), and the group's title ("Light, Colour & Fog").</summary>
    public string Name = "", Context = "", GroupTitle = "";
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
            Suppressed = !args.Contains("--dev-tuning") && !args.Contains("--worldlab") && args.Any(a => a.StartsWith("--") && a != "--no-update" && a != "--log-casts");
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
    // data files: which menu category they belong to ("file:section" wins over "file"). Files not listed land in "Advanced / Other".
    public const string CLook = "Look & Light", CSky = "Sky & Weather", CWorld = "World & Terrain", CBlocks = "Blocks", CPlants = "Plants & Trees", CBody = "Hero Body (chibi)",
        CMove = "Hero Movement", CCombat = "Combat", CMon = "Monsters", CAnimals = "Animals & Pets", CItems = "Items & Economy", CGather = "Gathering & Crafting",
        CProg = "Progression & Skills", CCam = "Camera", CSound = "Sound & Music", COnline = "Online", CFx = "Effects", CUi = "Interface",
        COther = "Advanced / Other", CContent = "Advanced / Content data";
    static readonly Dictionary<string, string> FileCat = new(StringComparer.OrdinalIgnoreCase)
    {
        ["look.json"] = CLook, ["look.json:sky"] = CSky, ["look.json:weather"] = CSky, ["look.json:terrain"] = CWorld, ["look.json:kaykitMonsters"] = CMon, ["ui_theme.json"] = CUi,
        ["feel.json"] = CCombat, ["feel.json:camera"] = CCam, ["feel.json:move"] = CMove, ["feel.json:walk"] = CMove, ["feel.json:footIK"] = CMove, ["feel.json:sound"] = CSound,
        ["attacks.json"] = CCombat, ["durability.json"] = CItems,
        ["ambient.json"] = CSound, ["music.json"] = CSound, ["instruments.json"] = CSound,
        ["blocks.json"] = CBlocks, ["build.json"] = CBlocks, ["buildlib.json"] = CBlocks, ["breakables.json"] = CBlocks, ["blockdrops.json"] = CBlocks,
        ["world.json"] = CWorld, ["towns.json"] = CWorld, ["env.json"] = CWorld,
        ["flora.json"] = CPlants, ["env.json:trees"] = CPlants, ["env.json:bushes"] = CPlants, ["env.json:rocks"] = CPlants, ["env.json:flowers"] = CPlants,
        ["gather.json"] = CGather, ["life.json"] = CGather, ["cooking.json"] = CGather, ["fishing.json"] = CGather, ["farm.json"] = CGather, ["stations.json"] = CGather, ["gems.json"] = CGather,
        ["auction.json"] = CItems, ["valor.json"] = CItems, ["tavern.json"] = CItems, ["loot.json"] = CItems,
        ["avatar.json"] = CBody, ["avatar.json:enemies"] = CMon, ["creator.json"] = CBody, ["fit.json"] = CBody, ["forms.json"] = CBody,
        ["enemies.json"] = CMon, ["dungeons.json"] = CMon, ["creatures.json"] = CAnimals, ["wildlife.json"] = CAnimals,
        ["progression.json"] = CProg, ["stats.json"] = CProg, ["status.json"] = CProg, ["modtree.json"] = CProg,
        ["online.json"] = COnline, ["social.json"] = COnline,
        ["gear_fx.json"] = CFx, ["spellfx.json"] = CFx, ["effekseer.json"] = CFx,
    };
    /// <summary>Big content tables (lists of things, not tuning): only under "Advanced / Content data", read when that box is ticked.</summary>
    static readonly HashSet<string> ContentFiles = new(StringComparer.OrdinalIgnoreCase)
    { "weapons.json", "items.json", "quests.json", "spellcards.json", "skills.json", "pets.json", "uniques.json", "kit.json", "classes.json", "races.json",
      "lands.json", "zones.json", "sites.json", "wayside.json", "weapon_finds.json" };
    /// <summary>Text, story and generated tables: never shown.</summary>
    static readonly HashSet<string> SkipFiles = new(StringComparer.OrdinalIgnoreCase)
    { "tuning.json", "ear_morphs.json", "story.json", "npcs.json", "skilltree.json", "skilltree_adv.json", "spellhelp.json", "tips.json", "observe_scenes.json", "release.json" };
    // tuning.json "game" top-level keys -> category; keys not listed are guessed from their name
    static readonly Dictionary<string, string> GameCat = new(StringComparer.OrdinalIgnoreCase)
    {
        ["hitbox"] = CCombat, ["poise"] = CCombat, ["parry"] = CCombat, ["backstab"] = CCombat, ["guard"] = CCombat,
        ["perfectDodge"] = CCombat, ["attack"] = CCombat, ["melee"] = CCombat, ["feel"] = CCombat, ["arena"] = CCombat, ["duel"] = CCombat,
        ["rm"] = CMove, ["life"] = CMove, ["death"] = CMove, ["roll"] = CMove, ["backstep"] = CMove,
        ["move"] = CMove, ["lock"] = CMove, ["stamina"] = CMove, ["fastTravel"] = CMove,
        ["player"] = CProg, ["enemyAtk"] = CMon, ["monsters"] = CMon, ["pets"] = CAnimals,
        ["world"] = CWorld, ["time"] = CSky, ["items"] = CItems, ["shop"] = CItems, ["blocks"] = CBlocks, ["camera"] = CCam, ["online"] = COnline,
    };
    static string GuessCat(string key)
    {
        string k = key.ToLowerInvariant();
        if (k.Contains("cam")) return CCam; if (k.Contains("block") || k.Contains("dig") || k.Contains("chunk")) return CBlocks; if (k.Contains("world") || k.Contains("terrain")) return CWorld;
        if (k.Contains("look") || k.Contains("light") || k.Contains("fog")) return CLook;
        if (k.Contains("weather") || k.Contains("rain") || k.Contains("sky")) return CSky; if (k.Contains("sound") || k.Contains("music") || k.Contains("audio")) return CSound;
        if (k.Contains("anim") || k.Contains("pose")) return CMove; if (k.Contains("enemy") || k.Contains("monster")) return CMon; if (k.Contains("pet") || k.Contains("creature")) return CAnimals;
        if (k.Contains("net") || k.Contains("online")) return COnline;
        return COther;
    }
    /// <summary>The order of the categories in the menu's tree.</summary>
    public static readonly string[] CatOrder = { CLook, CSky, CWorld, CBlocks, CPlants, CBody, CMove, CCombat, CMon, CAnimals, CItems, CGather, CProg, CCam, CSound, COnline, CFx, CUi, COther, CContent };
    /// <summary>One line per category, shown when it is picked.</summary>
    public static readonly Dictionary<string, string> CatHelp = new()
    {
        [CLook] = "Brightness, colour, exposure, sunlight, shadows, fog, depth blur and water colours. Changes show at once.",
        [CSky] = "Sky colours by time of day, clouds, weather chances and how long a day lasts.",
        [CWorld] = "The shape and look of the land: ground textures and tints, mountains, roads, towns. Shape changes rebuild the terrain.",
        [CBlocks] = "The 0.5 m block world around the hero: block colours and looks, surface layers, ores, how far blocks reach, digging.",
        [CPlants] = "Trees, bushes, rocks, flowers and grass: how many, how big, how far you see them.",
        [CBody] = "The hero's and villagers' bodies: KayKit model, chibi head / torso / leg proportions, height, gait.",
        [CMove] = "Running, sprinting, stamina, rolling, acceleration and how the body moves.",
        [CCombat] = "Hit stop, impact, combos, hit boxes, poise, parry, guarding, attacks and the arena.",
        [CMon] = "Monster stats, sizes, how far they notice you, their look, and dungeons.",
        [CAnimals] = "Wild animals' bodies (creatures.json), herds and pets.",
        [CItems] = "Item numbers, shops, loot, durability, auction and valor.",
        [CGather] = "Gathering, life skills, cooking, fishing, farming, crafting stations and gems.",
        [CProg] = "Hero stats per level, status effects and the stat caps.",
        [CCam] = "Camera shoulder offset and lock-on turning (distance and field of view are in Settings).",
        [CSound] = "Ambient sound, music, instruments, weapon swing whooshes and the landing thud.",
        [COnline] = "Online server and social numbers (chat, friends, parties, trades).",
        [CFx] = "Spell and gear effects.",
        [CUi] = "Interface colours and sizes.",
        [COther] = "Everything else the game can tune, found automatically.",
        [CContent] = "The big content tables (weapons, items, skills, lands ...). Tick 'Content data' to list them.",
    };
    /// <summary>Plain titles of data file sections ("file:section").</summary>
    static readonly Dictionary<string, string> SecTitle = new(StringComparer.OrdinalIgnoreCase)
    {
        ["look.json:env"] = "Light, Colour & Fog", ["look.json:sky"] = "Sky Colours", ["look.json:water"] = "Water Colours", ["look.json:terrain"] = "Ground Textures & Tints",
        ["look.json:weather"] = "Weather", ["look.json:kaykitMonsters"] = "Monster Look (toy colours)", ["look.json:toon"] = "Toon Shading & Outlines", ["look.json:genshin"] = "Character Shader (Genshin)",
        ["avatar.json:kaykit"] = "Chibi Body (KayKit model)", ["avatar.json:enemies"] = "Monsters Drawn as Characters", ["avatar.json:npcs"] = "Villager Outfits",
        ["env.json:trees"] = "Trees", ["env.json:bushes"] = "Bushes", ["env.json:rocks"] = "Rocks", ["env.json:flowers"] = "Flowers",
        ["flora.json:grass"] = "Grass", ["flora.json:grassTall"] = "Tall Grass", ["flora.json:fern"] = "Ferns", ["flora.json:bush"] = "Small Bushes", ["flora.json:stone"] = "Pebbles",
        ["blocks.json:world"] = "Block World", ["blocks.json:kaykit"] = "Block Look (KayKit)", ["blocks.json:surface"] = "Surface Layers", ["blocks.json:blocks"] = "Block Types",
        ["world.json:mountains"] = "Mountains", ["world.json:roads"] = "Roads", ["world.json:zones"] = "Flattened Areas", ["world.json:pois"] = "Places",
        ["feel.json:move"] = "Run & Sprint", ["feel.json:walk"] = "Walk Animation", ["feel.json:camera"] = "Camera", ["feel.json:hitstop"] = "Hit Stop", ["feel.json:impact"] = "Impact", ["feel.json:sound"] = "Swing & Landing Sounds",
        ["enemies.json:enemies"] = "Monster Stats & Sizes", ["creatures.json:creatures"] = "Animal Bodies",
    };

    /// <summary>Which data file edits take effect without a restart (see Reload). Everything in tuning.json "game" is read by Tune.F, mostly at use.
    /// The World Lab's parts (WorldLab.PartOf) are laid over this in Discover.</summary>
    static string LiveOf(string file, string section) => file switch
    {
        "feel.json" => "reload",
        "look.json" => section is "env" or "sky" or "water" or "terrain" ? "reload" : "restart",
        "attacks.json" or "valor.json" or "auction.json" or "social.json" or "dungeons.json" or "enemies.json" => "reload",
        _ => "restart",
    };

    // ---------------------------------------------------------------- plain names
    static readonly Dictionary<string, string> Abbrev = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mp"] = "Mana", ["hp"] = "Health", ["st"] = "Stamina", ["dmg"] = "Damage", ["mul"] = "Multiplier", ["ssao"] = "Ambient Occlusion", ["ssil"] = "Indirect Light",
        ["dof"] = "Depth Blur", ["gi"] = "Bounce Light", ["fov"] = "Field of View", ["cd"] = "Cooldown", ["spd"] = "Speed", ["atk"] = "Attack", ["xp"] = "XP",
        ["lvl"] = "Level", ["rm"] = "Root Motion", ["kb"] = "Knockback", ["dist"] = "Distance", ["vol"] = "Volume", ["sfx"] = "Sound Effects", ["npc"] = "NPC", ["npcs"] = "NPCs",
        ["ui"] = "UI", ["aoe"] = "Area", ["mr"] = "Magic Resist", ["res"] = "Resistance", ["hdr"] = "HDR", ["col"] = "Colour", ["cols"] = "Colours", ["color"] = "Colour",
        ["colors"] = "Colours", ["rot"] = "Rotation", ["pos"] = "Position", ["amt"] = "Amount", ["vis"] = "Visible", ["h"] = "Height", ["r"] = "Radius", ["w"] = "Width",
        ["n"] = "Name", ["str"] = "Strength", ["dex"] = "Dexterity", ["vit"] = "Vitality", ["mag"] = "Magic", ["agi"] = "Agility", ["wis"] = "Wisdom", ["lck"] = "Luck",
        ["pct"] = "Percent", ["sec"] = "Seconds", ["secs"] = "Seconds", ["tex"] = "Texture", ["nrm"] = "Normal Map", ["ao"] = "Ambient Occlusion", ["kaykit"] = "KayKit",
        ["vox"] = "Block Square", ["i"] = "Invincible", ["fx"] = "Effects", ["ik"] = "IK", ["kk"] = "KayKit", ["ms"] = "ms", ["db"] = "dB", ["hz"] = "Hz", ["aniso"] = "Anisotropy",
        ["min"] = "Min", ["max"] = "Max", ["per"] = "Per", ["pvp"] = "PvP", ["id"] = "ID", ["ssr"] = "Reflections", ["lod"] = "Detail Level", ["exp"] = "Exponent",
    };
    static readonly Regex SplitRx = new(@"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])|(?<=[A-Za-z])(?=[0-9])|(?<=[0-9])(?=[A-Za-z])|[_\-\s]+", RegexOptions.Compiled);
    /// <summary>"fogHeightDensity" -> "Fog Height Density", "ssaoIntensity" -> "Ambient Occlusion Intensity", "grass_tint" -> "Grass Tint".</summary>
    public static string Friendly(string key)
    {
        if (key == "") return "";
        var words = SplitRx.Split(key).Where(w => w != "").Select(w => Abbrev.TryGetValue(w, out var a) ? a : char.ToUpperInvariant(w[0]) + w[1..]);
        return string.Join(" ", words);
    }
    /// <summary>A path below a group as (name, parents): "variety.width.0" -> ("Width 1", "Variety").</summary>
    static (string name, string ctx) NameOf(string rel)
    {
        var parts = rel.Split('.'); int last = parts.Length - 1; string idx = "";
        while (last > 0 && int.TryParse(parts[last], out int n)) { idx = " " + (n + 1) + idx; last--; }
        string name = (int.TryParse(parts[last], out int n0) ? "#" + (n0 + 1) : Friendly(parts[last])) + idx;
        var ctx = string.Join(" › ", parts.Take(last).Select(p => int.TryParse(p, out int k) ? "#" + (k + 1) : Friendly(p)));
        return (name, ctx);
    }

    /// <summary>
    /// "Start here": the most useful knobs across the game (key, plain name; "" = the automatic name). Only keys that exist are shown.
    /// </summary>
    public static readonly (string key, string name)[] Favourites =
    {
        ("look.json:env.brightness", "Brightness"), ("look.json:env.exposure", "Exposure"), ("look.json:env.saturation", "Colour Saturation"), ("look.json:env.contrast", "Contrast"),
        ("look.json:env.sunNoon", "Sun Colour (noon)"), ("look.json:env.sunLow", "Sun Colour (morning / evening)"), ("look.json:env.sunDay", "Sun Strength"),
        ("look.json:env.ambientDayColor", "Shadow Fill Colour (day)"), ("look.json:env.ambientDay", "Shadow Fill Strength (day)"), ("look.json:env.sunSoftness", "Soft Shadow Edges"),
        ("look.json:env.ssaoIntensity", "Contact Shadows (ambient occlusion)"), ("look.json:env.glowIntensity", "Glow / Bloom"),
        ("look.json:env.dofAmount", "Tilt-Shift Blur Strength"), ("look.json:env.dofFarStart", "Tilt-Shift Blur Starts (m behind hero)"),
        ("look.json:env.fogDay", "Fog Thickness (day)"), ("look.json:env.fogHeightDensity", "Low Ground Fog"),
        ("look.json:sky.dayTop", "Sky Colour (top)"), ("look.json:sky.dayHorizon", "Sky Colour (horizon)"), ("look.json:sky.cloudCover", "Cloud Cover"),
        ("look.json:weather.clear", "Chance of Clear Weather"), ("look.json:weather.overcast", "Chance of Overcast"),
        ("game:time.dayPace", "Day Length (seconds of daylight pace)"), ("game:time.nightPace", "Night Length (seconds of night pace)"),
        ("look.json:terrain.terrain_kaykit.saturation", "Ground Saturation"), ("look.json:terrain.terrain_kaykit.brightness", "Ground Brightness"), ("look.json:terrain.grass_tile", "Ground Texture Size (m)"),
        ("look.json:water.shallow", "Water Colour (shallow)"), ("look.json:water.deep", "Water Colour (deep)"),
        ("blocks.json:world.size", "Block Size (m)"), ("blocks.json:world.radius", "Block World Reach (chunks)"),
        ("env.json:trees.oakShare", "Leafy Trees vs Pines"), ("env.json:trees.variety.giantShare", "Share of Giant Trees"), ("env.json:trees.visEnd", "Tree Draw Distance (m)"),
        ("env.json:bushes.count", "Number of Bushes"), ("flora.json:grass.per", "Grass Density"), ("flora.json:grass.range", "Grass Draw Distance (m)"), ("flora.json:grass.sway", "Grass Sway in the Wind"),
        ("avatar.json:kaykit.chibi.head", "Chibi Head Size"), ("avatar.json:kaykit.chibi.torso", "Chibi Torso Length"), ("avatar.json:kaykit.chibi.legs", "Chibi Leg Length"), ("avatar.json:kaykit.chibi.shoulders", "Chibi Shoulder Width"), ("avatar.json:kaykit.chibi.arms", "Chibi Arm Size"), ("avatar.json:kaykit.height", "Body Height (m)"),
        ("feel.json:move.run", "Run Speed"), ("feel.json:move.sprint", "Sprint Speed"), ("game:move.accel", "Acceleration"), ("game:roll.dist", "Roll Distance"),
        ("feel.json:camera.shoulder", "Camera Shoulder Offset"), ("feel.json:camera.shoulderUp", "Camera Height Offset"),
        ("enemies.json:enemies.slime.h", "Slime Size (m)"), ("enemies.json:enemies.wolf.h", "Wolf Size (m)"), ("enemies.json:enemies.bear.h", "Bear Size (m)"), ("enemies.json:enemies.fox.h", "Fox Size (m)"),
        ("enemies.json:enemies.wolf.aggro", "Wolf Notice Range (m)"), ("look.json:kaykitMonsters.roughness", "Monster Surface Roughness"),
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
                string cat = isContent ? CContent : FileCat.TryGetValue(fn + ":" + sec, out var c1) ? c1 : FileCat.TryGetValue(fn, out var c2) ? c2 : COther;
                string live = LiveOf(fn, sec), file = fn;
                bool leaf = node is JsonValue;
                try { Walk(node, sec, leaf ? fileHelp : "", "", 0, list, t => { t.File = file; t.Category = cat; t.Group = leaf ? file : file + " > " + sec; t.Live = live; }, numOnly: false, fileHelp: fileHelp); }
                catch (Exception e) { GD.PushWarning($"[DEV] {fn} > {sec} skipped: {e.Message}"); }   // one odd section (e.g. a duplicated key) must not empty the whole menu
                if (list.Count - before > 6000) break;   // a runaway table: enough
            }
        }
        foreach (var t in list)
        {
            if (t.Rel == "") t.Rel = t.Path.Contains('.') && t.Group != "tuning: (top)" && !t.Group.EndsWith(".json") ? t.Path[(t.Path.IndexOf('.') + 1)..] : t.Path;
            (t.Name, t.Context) = NameOf(t.Rel);
            string sec = t.Path.Split('.')[0];
            t.GroupTitle = t.File == "" ? (t.Group == "tuning: (top)" ? "General" : Friendly(sec))
                : t.Group.EndsWith(".json") ? Friendly(t.File[..^5]) + " (general)"
                : SecTitle.TryGetValue(t.File + ":" + sec, out var st) ? st : Friendly(sec);
            // the World Lab rebuilds these parts of the running world (scripts/dev/WorldLab.cs)
            if (t.File != "" && WorldLab.PartOf(t.File, t.Path) is { } part)
            {
                if (part == "restart") t.Live = "restart";
                else { t.Live = "world"; t.Part = part; }
            }
        }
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
                ReapplyEnv();
                try { if (World.I is { } wl && GodotObject.IsInstanceValid(wl)) wl.ApplyTerrainLook(); } catch (Exception e) { GD.PushError("dev menu: terrain look: " + e.Message); }
                return "sky, light, fog, water and ground look re-applied";
            case "attacks.json":
                SetStatic("Attacks", "_doc", null); ClearStatic("Attacks", "_styles"); ClearStatic("Attacks", "_mods"); ClearStatic("Attacks", "_modOrder"); return "attacks re-read";
            case "valor.json": return SetStatic("Valor", "_doc", null) ? "valor re-read" : "";
            case "auction.json": return SetStatic("Auction", "_loaded", false) ? "auction re-read" : "";
            case "social.json": return SetStatic("SocialCfg", "_loaded", false) ? "social re-read" : "";
            case "dungeons.json": return SetStatic("Dungeon", "_doc", null) ? "dungeon numbers re-read" : "";
            case "enemies.json": EnemyDb.Reset(); return "monster stats re-read (new spawns)";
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
