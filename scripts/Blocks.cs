using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>One block type from data/blocks.json. Id 0 is always air.</summary>
public class BlockDef
{
    public byte Id; public string Key = "", Name = "";
    public bool Solid = true, See, Slippery, Shatter;
    public string Fluid = "";            // "water", "lava" or ""
    public string Step = "";             // footstep surface: grass/dirt/stone/wood/sand/snow/gravel/ice/water (data "step"; default by tool family)
    public float Tufts;                  // grass tuft density on top faces 0..1 (data "tufts")
    public float Hardness = 1f, Burn, Light, DropChance = 1f;
    /// <summary>Mining tier and tool wear per block dug (data "tier", "wear"; -1 = from hardness / dig.wearByTier: ToolDb.TierOf, WearOf).</summary>
    public int Tier = -1; public float Wear = -1f;
    public string Shape = "";            // "" = full cube, "post" = torch (meta 0 standing, 1-4 on a wall: 1 + wall side), stairs, slab, fence, ladder, door, chest
    public string Sound = "";            // "iron": doors clang instead of creaking (data "sound")
    public int Capacity;                 // chests: item slots (data "capacity")
    public float CropH = .8f, CropFruit; // shape "crop" (A-24): height of the ripe plant and size of its ripe fruit (data "cropH", "cropFruit")
    public Color LightCol = new Color(1f, .63f, .31f); public float LightRange, LightEnergy;   // "light": { color, range, energy } makes a real OmniLight3D (BlockWorld)
    public string Tool = "", Drops = "", BurnsTo = "", MeltsTo = "?", FreezesTo = "", RotsTo = "?", WithersTo = "?", BlessTo = "?", PacksTo = "";
    public JsonElement Mat;              // how it looks (see Blocks.Material)
    public bool Breakable => Hardness >= 0;
    public bool Opaque => Solid && !See;
    public bool IsFluid => Fluid != "";
}

/// <summary>
/// The block types (data/blocks.json) and the numbers of the block world. Blocks are cubes of <see cref="Size"/> metres (0.5 m) on a grid:
/// block (x, y, z) fills [x, x+1) x [y, y+1) x [z, z+1) times Size. Use Cell / Min / Centre / M to convert between metres and blocks. Adding a block type needs only the data file.
/// </summary>
public static class Blocks
{
    public static readonly List<BlockDef> Defs = new();          // index = id; 0 = air
    static readonly Dictionary<string, byte> _ids = new();
    static JsonDocument? _doc; static JsonElement _root;
    public static JsonElement Root { get { Load(); return _root; } }
    /// <summary>One section ("recipes", "items") of data/blocks.json and then of every data/blocks_*.json: the extra block files bring their own recipes.</summary>
    public static IEnumerable<JsonProperty> Section(string name)
    {
        Load();
        if (_root.TryGetProperty(name, out var s) && s.ValueKind == JsonValueKind.Object) foreach (var p in s.EnumerateObject()) yield return p;
        foreach (var xd in _extraDocs) if (xd.RootElement.TryGetProperty(name, out var x) && x.ValueKind == JsonValueKind.Object) foreach (var p in x.EnumerateObject()) yield return p;
    }
    public static byte Water, Lava, Bedrock, Stone, Dirt, Ice, Obsidian;
    public static bool HasLights;
    public static int Chunk = 16, Radius = 5, MinY = -24, MaxY = 160;

    // ---------------------------------------------------------------- the block grid in metres (data/blocks.json world.size; restart to change)
    /// <summary>Metres per block edge (world.size, default 0.5). Block (x, y, z) fills [x, x+1) * Size on each axis.</summary>
    public static float Size = .5f, Inv = 2f;
    /// <summary>Blocks per metre, whole (2 at 0.5 m): a 1 m blueprint cell becomes Per x Per x Per blocks; depths given in old 1 m blocks scale by it.</summary>
    public static int Per = 2;
    /// <summary>The block index holding a world coordinate (metres).</summary>
    public static int Cell(float m) => Mathf.FloorToInt(m * Inv);
    /// <summary>The block holding a world point.</summary>
    public static Vector3I Cell(Vector3 p) => new(Mathf.FloorToInt(p.X * Inv), Mathf.FloorToInt(p.Y * Inv), Mathf.FloorToInt(p.Z * Inv));
    /// <summary>Block units (whole or fractional) to metres.</summary>
    public static float M(float blocks) => blocks * Size;
    /// <summary>A point in block units (e.g. x + .5f) to world metres.</summary>
    public static Vector3 W(float x, float y, float z) => new(x * Size, y * Size, z * Size);
    public static Vector3 W(Vector3 b) => b * Size;
    /// <summary>World metres to block units (not floored).</summary>
    public static Vector3 B(Vector3 p) => p * Inv;
    /// <summary>World min corner of block (x, y, z).</summary>
    public static Vector3 Min(int x, int y, int z) => new(x * Size, y * Size, z * Size);
    public static Vector3 Min(Vector3I b) => Min(b.X, b.Y, b.Z);
    /// <summary>World centre of block (x, y, z).</summary>
    public static Vector3 Centre(int x, int y, int z) => new((x + .5f) * Size, (y + .5f) * Size, (z + .5f) * Size);
    public static Vector3 Centre(Vector3I b) => Centre(b.X, b.Y, b.Z);
    /// <summary>World centre of the top face of block (x, y, z) (where something standing on it has its feet).</summary>
    public static Vector3 TopCentre(int x, int y, int z) => new((x + .5f) * Size, (y + 1) * Size, (z + .5f) * Size);

    public static void Load()
    {
        if (_doc != null) return;
        _doc = JsonUtil.Load("res://data/blocks.json"); _root = _doc.RootElement;
        Defs.Add(new BlockDef { Id = 0, Key = "air", Name = "Air", Solid = false, See = true, Hardness = -1 });
        _ids["air"] = 0; _ids[""] = 0;
        // data/blocks.json, then every data/blocks_*.json (more block kinds from other systems: homes, farming, mining...)
        var entries = new List<JsonProperty>(); foreach (var p in _root.GetProperty("blocks").EnumerateObject()) entries.Add(p);
        foreach (var extra in ExtraFiles())
        {
            var xd = JsonUtil.Load(extra); if (xd == null) continue; _extraDocs.Add(xd);
            if (xd.RootElement.TryGetProperty("blocks", out var xb)) foreach (var p in xb.EnumerateObject()) if (!p.Name.StartsWith("_") && !_ids.ContainsKey(p.Name)) entries.Add(p);
        }
        foreach (var p in entries)
        {
            if (p.Name.StartsWith("_")) continue;
            if (Defs.Count >= 255) { GD.PushWarning("[BLOCKS] more than 254 block types; the rest are ignored"); break; }
            var e = p.Value; var d = new BlockDef
            {
                Id = (byte)Defs.Count, Key = p.Name, Name = JsonUtil.S(e, "n", p.Name),
                Solid = !e.TryGetProperty("solid", out var so) || so.ValueKind != JsonValueKind.False,
                See = B(e, "see"), Slippery = B(e, "slippery"), Shatter = B(e, "shatter"),
                Fluid = JsonUtil.S(e, "fluid"), Hardness = JsonUtil.F(e, "hardness", 1f), Burn = JsonUtil.F(e, "burn"), Tufts = JsonUtil.F(e, "tufts"), Light = JsonUtil.F(e, "light"), Shape = JsonUtil.S(e, "shape"),
                Tool = JsonUtil.S(e, "tool"), Drops = e.TryGetProperty("drops", out var dr) ? dr.GetString() ?? "" : p.Name, DropChance = JsonUtil.F(e, "dropChance", 1f),
                Tier = (int)JsonUtil.F(e, "tier", -1f), Wear = JsonUtil.F(e, "wear", -1f),
                BurnsTo = JsonUtil.S(e, "burnsTo"), MeltsTo = JsonUtil.S(e, "meltsTo", "?"), FreezesTo = JsonUtil.S(e, "freezesTo"), RotsTo = JsonUtil.S(e, "rotsTo", "?"),
                WithersTo = JsonUtil.S(e, "withersTo", "?"), BlessTo = JsonUtil.S(e, "blessTo", "?"), PacksTo = JsonUtil.S(e, "packsTo"),
                Mat = e.TryGetProperty("mat", out var m) ? m.Clone() : default,
                Sound = JsonUtil.S(e, "sound"), Capacity = (int)JsonUtil.F(e, "capacity", 27f),
                CropH = JsonUtil.F(e, "cropH", .8f), CropFruit = JsonUtil.F(e, "cropFruit"),
            };
            if (e.TryGetProperty("light", out var lj) && lj.ValueKind == JsonValueKind.Object)
            {
                d.LightCol = Color.FromHtml(JsonUtil.S(lj, "color", "ffa050")); d.LightRange = JsonUtil.F(lj, "range", 8f); d.LightEnergy = JsonUtil.F(lj, "energy", 1.6f); d.Light = d.LightEnergy;
                HasLights = true;
            }
            d.Step = JsonUtil.S(e, "step", d.Fluid == "water" ? "water" : d.Tool == "pickaxe" ? "stone" : d.Tool == "axe" ? "wood" : d.Tool == "shovel" ? "dirt" : "stone");
            Defs.Add(d); _ids[p.Name] = d.Id;
        }
        Water = Id("water"); Lava = Id("lava"); Bedrock = Id("bedrock"); Stone = Id("stone"); Dirt = Id("dirt"); Ice = Id("ice"); Obsidian = Id("obsidian");
        var w = _root.GetProperty("world");
        Chunk = (int)JsonUtil.F(w, "chunk", 16); Radius = (int)JsonUtil.F(w, "radius", 5); MinY = (int)JsonUtil.F(w, "minY", -24); MaxY = (int)JsonUtil.F(w, "maxY", 160);
        Size = Mathf.Clamp(JsonUtil.F(w, "size", .5f), .125f, 1f); Inv = 1f / Size; Per = Math.Max(1, Mathf.RoundToInt(Inv));
        RegisterMaterials();
    }
    static bool B(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
    static readonly List<JsonDocument> _extraDocs = new();   // kept alive: block defs hold JsonElements from them
    /// <summary>The extra block files (data/blocks_*.json), sorted so block ids are the same on every machine. Saved block changes keep
    /// ids, so a NEW file must sort AFTER every existing one (name it blocks_zz..., blocks_zzz...) or older saves change block types.</summary>
    static List<string> ExtraFiles()
    {
        var l = new List<string>();
        foreach (var f in DirAccess.GetFilesAt("res://data")) { var n = f.EndsWith(".remap") ? f[..^6] : f; if (n.StartsWith("blocks_") && n.EndsWith(".json") && !l.Contains("res://data/" + n)) l.Add("res://data/" + n); }
        l.Sort(StringComparer.Ordinal); return l;
    }

    public static byte Id(string key) { Load(); return _ids.TryGetValue(key, out var i) ? i : (byte)0; }
    /// <summary>A block id for a "turns into" name: "" = air, "?" = no change (returns -1).</summary>
    public static int To(string key) => key == "?" ? -1 : Id(key);
    public static BlockDef Def(byte id) { Load(); return id < Defs.Count ? Defs[id] : Defs[0]; }
    public static bool Exists(string key) { Load(); return _ids.ContainsKey(key) && key != "" && key != "air"; }

    /// <summary>A number from data/blocks.json by path ("power.mul").</summary>
    public static float F(string path, float d)
    {
        Load(); var e = _root;
        foreach (var part in path.Split('.')) { if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(part, out var n)) return d; e = n; }
        return e.ValueKind == JsonValueKind.Number ? e.GetSingle() : e.ValueKind == JsonValueKind.True ? 1 : e.ValueKind == JsonValueKind.False ? 0 : d;
    }
    public static JsonElement? Node(string path)
    {
        Load(); var e = _root;
        foreach (var part in path.Split('.')) { if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(part, out var n)) return null; e = n; }
        return e;
    }

    // ---------------------------------------------------------------- pack items: blocks stack in the pack as materials (Game.D.Mats)
    /// <summary>The material id a block is kept under in the pack ("blk_stone").</summary>
    public static string Item(string key) => "blk_" + key;
    public static string Item(byte id) => Item(Def(id).Key);
    /// <summary>What a drop name means: a block id becomes its pack item, anything else is a material from data/gather.json.</summary>
    public static string DropItem(string drop) => drop == "" ? "" : Exists(drop) ? Item(drop) : drop;
    static void RegisterMaterials()
    {
        GatherDb.Load();
        foreach (var d in Defs)
        {
            if (d.Id == 0 || d.IsFluid) continue;
            GatherDb.Mats[Item(d.Key)] = new MatDef { Id = Item(d.Key), Name = d.Name, Value = 1, Col = Tint(d) };
        }
        // drops that are not block types but are also not in gather.json (e.g. "gold_ore" kept as its block)
    }
    /// <summary>Pack colours of the block items again, once the face materials exist (the KayKit look reads its colours from the atlas on the main thread).</summary>
    public static void RefreshTints()
    {
        foreach (var d in Defs)
            if (d.Id != 0 && !d.IsFluid && GatherDb.Mats.TryGetValue(Item(d.Key), out var md)) md.Col = Tint(d);
    }
    /// <summary>A block's main colour (icons, particles, the build-mode label).</summary>
    public static Color Tint(BlockDef d)
    {
        // KayKit tile look: the side tile's average colour (once the tiles are read on the main thread)
        if (_tileAvg.TryGetValue(d.Key, out var ta)) return ta;
        // KayKit look: the side face's material colour (only once the atlas is read on the main thread; before that the old colour)
        if (_atlas != null && d.Fluid != "water" && Material(d, Face.Side) is BaseMaterial3D km && _mats.ContainsKey("kk|" + d.Key + "|side")) return new Color(km.AlbedoColor, 1f);
        var m = d.Mat; if (m.ValueKind != JsonValueKind.Object) return d.Fluid == "water" ? new Color(.3f, .5f, .7f) : Colors.Gray;
        if (m.TryGetProperty("side", out var s)) m = s;
        return Color.FromHtml(JsonUtil.S(m, "color", "#808080"));
    }

    // ---------------------------------------------------------------- digging
    /// <summary>Seconds to break a block with the hero's current weapon (its type counts as a tool, data/blocks.json "dig").</summary>
    /// <param name="pick">pickaxe tier in hand (0 = none; build mode passes Game.D.Pick): pickaxe blocks dig at its speed and only up to
    /// its max hardness (infinite = too hard for it, see <see cref="PickCanMine"/>); shovel blocks get half its bonus.</param>
    /// 2026-12-04: the one rule is ToolDb.DigTime (what is held: a tool kind and tier, a weapon, or hands); this keeps the old callers (bots,
    /// tests): a pickaxe tier when given, else the weapon as a tool.
    public static float DigTime(BlockDef b, string weaponType, int pick = 0)
    {
        if (pick <= 0) return ToolDb.DigTime(b, ToolDb.Weapon(weaponType));
        float t = ToolDb.DigTime(b, ToolDb.Tool("pickaxe", pick));
        return Mathf.Min(t, ToolDb.DigTime(b, ToolDb.Weapon(weaponType)));   // as before: the better of the pickaxe and the weapon
    }

    // ---------------------------------------------------------------- the pickaxe (data/blocks.json dig.pickaxes.tiers; Game.D.Pick = 1-based tier)
    public static int PickTiers => Node("dig.pickaxes.tiers") is { ValueKind: JsonValueKind.Array } a ? a.GetArrayLength() : 0;
    public static JsonElement? PickTier(int tier)
    {
        if (Node("dig.pickaxes.tiers") is not { ValueKind: JsonValueKind.Array } a || a.GetArrayLength() == 0) return null;
        return a[Math.Clamp(tier, 1, a.GetArrayLength()) - 1];
    }
    public static string PickName(int tier) => PickTier(tier) is { } t ? JsonUtil.S(t, "n", "Pickaxe") : "Pickaxe";
    public static string PickModel(int tier) => PickTier(tier) is { } t ? JsonUtil.S(t, "model", "pickaxe_wood") : "pickaxe_wood";
    /// <summary>Whether a pickaxe of this tier can break the block (only pickaxe blocks have a limit).</summary>
    public static bool PickCanMine(BlockDef b, int tier) => b.Breakable && (b.Tool != "pickaxe" || PickTier(tier) is not { } t || b.Hardness <= JsonUtil.F(t, "maxHardness", 2.5f));
    /// <summary>The weakest pickaxe tier that can break a block (0 = none can).</summary>
    public static int PickNeeded(BlockDef b) { for (int i = 1; i <= PickTiers; i++) if (PickCanMine(b, i)) return i; return 0; }

    // ---------------------------------------------------------------- looks
    static readonly Dictionary<string, Material> _mats = new();
    public enum Face { Top, Side, Bottom }
    /// <summary>The material for one face of a block (cached; shared by every chunk).</summary>
    public static Material? Material(BlockDef b, Face f)
    {
        if (b.Fluid == "water") return WaterMat;
        var m = b.Mat; if (m.ValueKind != JsonValueKind.Object) return null;
        string fk = f == Face.Top ? "top" : f == Face.Bottom ? "bottom" : "side";
        if (m.TryGetProperty(fk, out var sub) || (f != Face.Side && m.TryGetProperty("side", out sub))) m = sub;
        if (KkTileSpec(b) is { } ts && KkTile(b, ts, fk, m) is { } tm) return tm;   // KayKit tile look (kaykit.mode "atlas")
        if (KkSpec(b) is { } ks && KkMat(b, ks, fk, m, b.Id * 3 + (int)f) is { } km) return km;
        string key = m.GetRawText();
        if (_mats.TryGetValue(key, out var have)) return have;
        var mat = Build(m); _mats[key] = mat; return mat;
    }

    // ---------------------------------------------------------------- KayKit look (blocks.json "kaykit"; "on": false = the old textured look)
    // Every face takes its colour from a region of the darkened KayKit Block Bits palette atlas (kk_blocks/block_bits_texture.png):
    // the colour at the region's top edge (v0) is the material colour; side faces fade to the colour at its bottom edge (v1) at their foot
    // (KkFoot, applied by the mesher in the vertex colours). Regions were read from the kk_blocks glTFs' own UVs per face.
    // Accent slot (AccentSlot): the grass/snow lip band on side faces, or the ore flecks on a stone_with_* style block.
    static JsonElement? _kk; static bool _kkRead; static Image? _atlas; static bool _atlasTried; static Color[]? _foot;
    static readonly object _kkLock = new();
    /// <summary>True when the KayKit block look is switched on (blocks.json kaykit.on).</summary>
    public static bool Kk { get { KkInit(); return _kk != null; } }
    static void KkInit()
    {
        if (_kkRead) return;
        lock (_kkLock)
        {
            if (_kkRead) return;
            if (Node("kaykit") is { ValueKind: JsonValueKind.Object } k && !(k.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.False)) _kk = k;
            _foot = new Color[Defs.Count * 4]; Array.Fill(_foot, Colors.White);
            _kkRead = true;
        }
    }
    /// <summary>The block's KayKit entry (kaykit.blocks.&lt;key&gt;), or null (old look for that block).</summary>
    static JsonElement? KkSpec(BlockDef b)
    {
        KkInit(); if (_atlasTried && _atlas == null) return null;   // atlas not readable (headless server): the old look
        if (_kk is not { } k || !k.TryGetProperty("blocks", out var bl) || !bl.TryGetProperty(b.Key, out var s) || s.ValueKind != JsonValueKind.Object) return null;
        return s;
    }
    /// <summary>Whether this block is drawn in the KayKit look (the old "lip" colour in its mat is then ignored).</summary>
    public static bool KkHas(BlockDef b) => KkTileSpec(b) != null || KkSpec(b) != null;
    /// <summary>The material slot of a block's accent surface (lip band or ore flecks), after the three face slots of every block.</summary>
    public static int AccentSlot(byte id) => Defs.Count * 3 + id;
    /// <summary>Colour factor at the foot of a side face for this slot (white = no fade). Read by the mesher on worker threads.</summary>
    public static Color KkFoot(int slot) { var f = _foot; return f != null && slot >= 0 && slot < f.Length ? f[slot] : Colors.White; }
    /// <summary>"lip" or "fleck" when the block has a KayKit accent, else "".</summary>
    static string KkAccent(BlockDef b) => KkTileSpec(b) != null ? "" : KkSpec(b) is { } s ? s.TryGetProperty("lip", out _) ? "lip" : s.TryGetProperty("fleck", out _) ? "fleck" : "" : "";
    static (byte kind, Color col)[]? _accent;
    /// <summary>The block's KayKit accent for the mesher (worker threads): kind 0 none (or the old look), 1 lip band, 2 ore flecks, 3 tufts colour only (tile look); and its colour
    /// (grass tufts take the lip colour). Filled by <see cref="AccentMaterial"/> when BlockWorld makes its materials.</summary>
    public static (byte kind, Color col) KkAccentOf(byte id) { var a = _accent; return a != null && id < a.Length ? a[id] : ((byte)0, Colors.White); }
    /// <summary>Material of the accent surface (null: none, or the old look). Main thread.</summary>
    public static Material? AccentMaterial(BlockDef b)
    {
        if (KkTileSpec(b) is { } ts) { KkTuft(b, ts); return null; }   // tile look: no lip band, no flecks (the tiles have them); tufts get a matching green
        var a = KkAccent(b); if (a == "" || KkSpec(b) is not { } s) return null;
        var m = b.Mat; if (m.ValueKind == JsonValueKind.Object && m.TryGetProperty("side", out var sd)) m = sd;
        var mat = KkMat(b, s, a, m, AccentSlot(b.Id));
        if (mat != null)
        {
            var (r, tint) = KkRegion(s.GetProperty(a));
            var arr = _accent ??= new (byte, Color)[Defs.Count];
            arr[b.Id] = ((byte)(a == "lip" ? 1 : 2), (KkSample(r, true) ?? Colors.White) * tint);
        }
        return mat;
    }
    /// <summary>A face spec: a region name from kaykit.regions, an inline [u0, v0, u1, v1], or { "r": name or array, "tint": "#rrggbb" }.</summary>
    static (float[]? r, Color tint) KkRegion(JsonElement spec)
    {
        var tint = Colors.White;
        if (spec.ValueKind == JsonValueKind.Object)
        {
            if (spec.TryGetProperty("tint", out var t) && t.ValueKind == JsonValueKind.String) tint = Color.FromHtml(t.GetString() ?? "#ffffff");
            spec = spec.TryGetProperty("r", out var rr) ? rr : default;
        }
        if (spec.ValueKind == JsonValueKind.String && _kk is { } k && k.TryGetProperty("regions", out var regs) && regs.TryGetProperty(spec.GetString() ?? "", out var rg)) spec = rg;
        if (spec.ValueKind != JsonValueKind.Array || spec.GetArrayLength() < 4) return (null, tint);
        var r = new float[4]; for (int i = 0; i < 4; i++) r[i] = spec[i].GetSingle();
        return (r, tint);
    }
    /// <summary>The atlas colour at the top (v0) or bottom (v1) edge of a region, in the region's middle column. Null if the atlas cannot be read.</summary>
    static Color? KkSample(float[]? r, bool top)
    {
        if (r == null) return null;
        if (!_atlasTried)
        {
            _atlasTried = true;
            string p = _kk is { } k ? JsonUtil.S(k, "atlas", "res://assets/models/env/kk_blocks/block_bits_texture.png") : "";
            if (p != "" && ResourceLoader.Exists(p) && GD.Load<Texture2D>(p)?.GetImage() is Image img) { if (img.IsCompressed()) img.Decompress(); _atlas = img; }
            if (_atlas == null) GD.PushWarning("[BLOCKS] KayKit atlas not readable: " + p + " (old block look)");
        }
        var a = _atlas; if (a == null) return null;
        int w = a.GetWidth(), h = a.GetHeight();
        int x = Math.Clamp((int)((r[0] + r[2]) * .5f * w), 0, w - 1), y = Math.Clamp((int)((top ? r[1] : r[3]) * h), 0, h - 1);
        // average a few pixels across the cell row (the palette is flat across, so this only smooths the odd pixel)
        Color s = new(0, 0, 0); int n = 0;
        for (int dx = -3; dx <= 3; dx++) { s += a.GetPixel(Math.Clamp(x + dx * 2, 0, w - 1), y); n++; }
        return new Color(s.R / n, s.G / n, s.B / n);
    }
    /// <summary>The KayKit material for one face kind ("top", "side", "bottom", "lip", "fleck"); alpha, glow, rough keep the old face's values.</summary>
    static Material? KkMat(BlockDef b, JsonElement s, string fk, JsonElement old, int slot)
    {
        // face spec: its own key, else "all", else the "from" KayKit block's region ("<from>.<face>", top/bottom fall back to "<from>.side"), else "side"
        if (!s.TryGetProperty(fk, out var spec) && !(fk is "top" or "bottom" or "side" && s.TryGetProperty("all", out spec)))
        {
            string from = JsonUtil.S(s, "from");
            bool Has(string n) => _kk is { } kr && kr.TryGetProperty("regions", out var rr) && rr.TryGetProperty(n, out _);
            if (from != "" && fk is "top" or "bottom" or "side" && (Has(from + "." + fk) || Has(from + ".side")))
                spec = JsonDocument.Parse("\"" + (Has(from + "." + fk) ? from + "." + fk : from + ".side") + "\"").RootElement.Clone();
            else if (!(fk is "top" or "bottom" && s.TryGetProperty("side", out spec))) return null;
        }
        string key = "kk|" + b.Key + "|" + fk;
        var (r, tint) = KkRegion(spec);
        if (s.TryGetProperty("tint", out var bt) && bt.ValueKind == JsonValueKind.String) tint *= Color.FromHtml(bt.GetString() ?? "#ffffff");
        var c0 = KkSample(r, true); var c1 = KkSample(r, false); if (c0 is not { } top || c1 is not { } foot) return null;
        float Div(float a, float d) => d < .004f ? 1f : Mathf.Clamp(a / d, 0f, 1f);
        if (_foot != null && slot < _foot.Length) _foot[slot] = fk is "top" or "bottom" ? Colors.White : new Color(Div(foot.R, top.R), Div(foot.G, top.G), Div(foot.B, top.B));
        if (_mats.TryGetValue(key, out var have)) return have;
        float bright = _kk is { } k ? JsonUtil.F(k, "bright", 1f) : 1f;
        var col = top * tint; col = new Color(Mathf.Min(1f, col.R * bright), Mathf.Min(1f, col.G * bright), Mathf.Min(1f, col.B * bright));
        float alpha = old.ValueKind == JsonValueKind.Object ? JsonUtil.F(old, "alpha", 1f) : 1f;
        var mat = new StandardMaterial3D { Roughness = _kk is { } k2 ? JsonUtil.F(k2, "rough", .85f) : .85f, VertexColorUseAsAlbedo = true, AlbedoColor = new Color(col, alpha) };
        if (old.ValueKind == JsonValueKind.Object && old.TryGetProperty("rough", out var ro) && ro.ValueKind == JsonValueKind.Number) mat.Roughness = ro.GetSingle();
        if (alpha < .999f) { mat.Transparency = BaseMaterial3D.TransparencyEnum.Alpha; mat.CullMode = BaseMaterial3D.CullModeEnum.Disabled; }
        float glow = old.ValueKind == JsonValueKind.Object ? JsonUtil.F(old, "glow", 0f) : 0f;
        if (glow > 0 && fk != "lip" && fk != "fleck") { mat.EmissionEnabled = true; mat.Emission = Color.FromHtml(JsonUtil.S(old, "color", "#ffffff")); mat.EmissionEnergyMultiplier = glow; }
        World.Track(mat);
        _mats[key] = mat; return mat;
    }
    // ---------------------------------------------------------------- KayKit tile look (blocks.json kaykit.mode "atlas"; "flat" = the flat-colour look above)
    // Every face shows one tile of assets/textures/blocks_kaykit/atlas.png (made by tools/kaykit/block_atlas.py: the Block Bits blocks rendered
    // face-on, plus faces painted in the same style for what the pack lacks; data/block_atlas.json = tile name -> cell). Each tile is cut out as its own
    // small texture (no bleeding between tiles, mipmaps safe) and laid on the faces by world-space triplanar mapping at one tile per block
    // (scale 1 / Size), so full blocks, slabs, stairs and fences all get whole tiles without mesh UVs. kaykit.tiles.<block> =
    // { "top" / "side" / "bottom" / "all": tile name, "from": a pack block (its "<from>.<face>" tiles), "tint", "alpha", "glow", "tuft": tuft colour }.
    static bool _tilesTried; static Image? _tileImg; static JsonElement _tileMap; static int _tileCell = 64;
    static readonly Dictionary<string, ImageTexture?> _tileTex = new();
    static readonly Dictionary<string, Image> _tileImgs = new();
    static readonly Dictionary<string, Color> _tileAvg = new();
    static bool KkAtlasMode => _kk is { } k && JsonUtil.S(k, "mode", "flat") == "atlas";
    /// <summary>The block's tile entry (kaykit.tiles.&lt;key&gt;) in the tile look, else null. Safe on worker threads (reads data only).</summary>
    static JsonElement? KkTileSpec(BlockDef b)
    {
        KkInit(); if (!KkAtlasMode || (_tilesTried && _tileImg == null)) return null;   // tiles not readable: the flat look
        if (b.Mat.ValueKind == JsonValueKind.Object && b.Mat.TryGetProperty("kk", out var own) && own.ValueKind == JsonValueKind.Object) return own;   // a block of a data/blocks_*.json names its tiles in its own "mat": { "kk": { ... } }
        if (_kk is not { } k || !k.TryGetProperty("tiles", out var tl) || tl.ValueKind != JsonValueKind.Object || !tl.TryGetProperty(b.Key, out var s) || s.ValueKind != JsonValueKind.Object) return null;
        return s;
    }
    /// <summary>Reads the tile atlas and its map once (main thread).</summary>
    static bool KkTilesLoad()
    {
        if (_tilesTried) return _tileImg != null;
        _tilesTried = true;
        if (_kk is not { } k) return false;
        string p = JsonUtil.S(k, "tileAtlas", "res://assets/textures/blocks_kaykit/atlas.png"), mp = JsonUtil.S(k, "tileMap", "res://data/block_atlas.json");
        Image? img = null;
        if (ResourceLoader.Exists(p) && GD.Load<Texture2D>(p)?.GetImage() is Image li) img = li;
        else if (FileAccess.FileExists(p)) img = Image.LoadFromFile(p);   // not imported yet (the editor imports it once opened): read the PNG itself
        string txt = FileAccess.FileExists(mp) ? FileAccess.GetFileAsString(mp) : "";
        if (img == null || img.IsEmpty() || txt == "") { GD.PushWarning("[BLOCKS] KayKit block tiles not readable: " + p + " / " + mp + " (flat look)"); return false; }
        if (img.IsCompressed()) img.Decompress();
        img.ClearMipmaps(); if (img.GetFormat() != Image.Format.Rgba8) img.Convert(Image.Format.Rgba8);
        _tileMap = JsonDocument.Parse(txt).RootElement.Clone(); _tileCell = (int)JsonUtil.F(_tileMap, "cell", 64);
        _tileImg = img; return true;
    }
    /// <summary>One tile as its own texture (cached; null if the atlas has no such tile).</summary>
    static ImageTexture? KkTileTex(string name, out Color avg)
    {
        avg = Colors.White;
        if (_tileTex.TryGetValue(name, out var have)) { if (have != null && _tileAvg.TryGetValue("|" + name, out var a0)) avg = a0; return have; }
        ImageTexture? t = null;
        if (_tileImg is { } img && _tileMap.TryGetProperty("tiles", out var tiles) && tiles.TryGetProperty(name, out var cr) && cr.ValueKind == JsonValueKind.Array && cr.GetArrayLength() >= 2)
        {
            int c = _tileCell; var reg = img.GetRegion(new Rect2I(cr[0].GetInt32() * c, cr[1].GetInt32() * c, c, c));
            float r = 0, g = 0, bl = 0; int n = 0;
            for (int y = 0; y < c; y += 4) for (int x = 0; x < c; x += 4) { var px = reg.GetPixel(x, y); r += px.R; g += px.G; bl += px.B; n++; }
            avg = n > 0 ? new Color(r / n, g / n, bl / n) : Colors.White; _tileAvg["|" + name] = avg;
            reg.GenerateMipmaps();
            t = ImageTexture.CreateFromImage(reg); _tileImgs[name] = reg;   // the image too: BlockAtlas lays the same tiles into one texture array
        }
        else GD.PushWarning("[BLOCKS] no KayKit block tile '" + name + "' in the atlas");
        _tileTex[name] = t; return t;
    }
    /// <summary>The tile name for one face: its own key, else "all", else "&lt;from&gt;.&lt;face&gt;", else the side's.</summary>
    /// <summary>A KayKit tile face for the block texture array (BlockAtlas): the tile's image (with mipmaps) and the numbers its own
    /// material (KkTile) is made from. Null where Material() would not give a tile material (water, the flat or old look, a missing tile).</summary>
    public sealed record TileFace(string Tile, Image Img, Color Tint, float Alpha, float Rough, float Glow, bool Blend);
    public static TileFace? TileFaceOf(BlockDef b, Face f)
    {
        if (b.Fluid == "water") return null;
        var m = b.Mat; if (m.ValueKind != JsonValueKind.Object) return null;
        string fk = f == Face.Top ? "top" : f == Face.Bottom ? "bottom" : "side";
        if (m.TryGetProperty(fk, out var sub) || (f != Face.Side && m.TryGetProperty("side", out sub))) m = sub;
        if (KkTileSpec(b) is not { } s || !KkTilesLoad() || _kk is not { } k) return null;
        if (!KkTileParams(k, s, fk, m, out var name, out var tint, out var alpha, out var rough, out var glow, out var blend)) return null;
        if (KkTileTex(name, out _) == null || !_tileImgs.TryGetValue(name, out var img)) return null;
        return new TileFace(name, img, tint, alpha, rough, glow, blend);
    }
    /// <summary>The numbers of one tile face (shared by KkTile and TileFaceOf, so the texture array draws exactly what the material did).</summary>
    static bool KkTileParams(JsonElement k, JsonElement s, string fk, JsonElement old, out string name, out Color tint, out float alpha, out float rough, out float glow, out bool blend)
    {
        name = KkTileName(s, fk);
        bool hasOld = old.ValueKind == JsonValueKind.Object;
        float oldAlpha = hasOld ? JsonUtil.F(old, "alpha", 1f) : 1f;
        alpha = s.TryGetProperty("alpha", out var al) && al.ValueKind == JsonValueKind.Number ? al.GetSingle() : oldAlpha;
        tint = s.TryGetProperty("tint", out var ti) && ti.ValueKind == JsonValueKind.String ? Color.FromHtml(ti.GetString() ?? "#ffffff") : Colors.White;
        rough = JsonUtil.F(k, "rough", .85f);
        if (hasOld && old.TryGetProperty("rough", out var ro) && ro.ValueKind == JsonValueKind.Number) rough = ro.GetSingle();
        blend = alpha < .999f || oldAlpha < .999f;
        glow = s.TryGetProperty("glow", out var gl) && gl.ValueKind == JsonValueKind.Number ? gl.GetSingle() : (hasOld ? JsonUtil.F(old, "glow", 0f) : 0f) * JsonUtil.F(k, "glowMul", .5f);
        return name != "";
    }
    static string KkTileName(JsonElement s, string fk)
    {
        if (s.TryGetProperty(fk, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString() ?? "";
        if (s.TryGetProperty("all", out v) && v.ValueKind == JsonValueKind.String) return v.GetString() ?? "";
        string from = JsonUtil.S(s, "from"); if (from != "") return from + "." + fk;
        if (fk != "side" && s.TryGetProperty("side", out v) && v.ValueKind == JsonValueKind.String) return v.GetString() ?? "";
        return "";
    }
    /// <summary>The tile material for one face ("top", "side", "bottom"); alpha, glow and rough come from the tile entry, else the old face's "mat".</summary>
    static Material? KkTile(BlockDef b, JsonElement s, string fk, JsonElement old)
    {
        if (!KkTilesLoad() || _kk is not { } k) return null;
        string key = "kt|" + b.Key + "|" + fk;
        if (_mats.TryGetValue(key, out var have)) return have;
        if (!KkTileParams(k, s, fk, old, out var name, out var tint, out var alpha, out var rough, out var glow, out var blend) || KkTileTex(name, out var avg) is not { } tex) return null;
        float inv = 1f / Mathf.Max(.01f, Size);
        var mat = new StandardMaterial3D
        {
            AlbedoTexture = tex, AlbedoColor = new Color(tint, alpha), VertexColorUseAsAlbedo = true,   // vertex colours = the mesher's face light and corner shade
            TextureFilter = BaseMaterial3D.TextureFilterEnum.NearestWithMipmaps,
            Uv1Triplanar = true, Uv1WorldTriplanar = true, Uv1TriplanarSharpness = 40f, Uv1Scale = new Vector3(inv, inv, inv),
            Roughness = rough,
        };
        if (blend) { mat.Transparency = BaseMaterial3D.TransparencyEnum.Alpha; mat.CullMode = BaseMaterial3D.CullModeEnum.Disabled; }
        if (glow > 0) { mat.EmissionEnabled = true; mat.EmissionTexture = tex; mat.Emission = tint; mat.EmissionOperator = BaseMaterial3D.EmissionOperatorEnum.Multiply; mat.EmissionEnergyMultiplier = glow; }   // the tile glows itself (bright parts most): tint TIMES tile (2026-12-06: the default Add gave every glowing block a white floor)
        World.Track(mat);
        if (fk == "side") _tileAvg[b.Key] = new Color(avg * tint, 1f);
        _mats[key] = mat; return mat;
    }
    /// <summary>Tile look: the grass tufts' colour for the mesher (accent kind 3, no accent surface).</summary>
    static void KkTuft(BlockDef b, JsonElement s)
    {
        if (b.Tufts <= 0 || !s.TryGetProperty("tuft", out var t) || t.ValueKind != JsonValueKind.String) return;
        var arr = _accent ??= new (byte, Color)[Defs.Count];
        arr[b.Id] = (3, Color.FromHtml(t.GetString() ?? "#40c060"));
    }

    static StandardMaterial3D Build(JsonElement m)
    {
        StandardMaterial3D mat;
        string g = JsonUtil.S(m, "gothic"), tex = JsonUtil.S(m, "tex"), gfx = JsonUtil.S(m, "gfx");
        if (g != "" && GothicMats.For(g) is StandardMaterial3D gm) mat = (StandardMaterial3D)gm.Duplicate();
        else mat = new StandardMaterial3D { Roughness = .9f };
        if (tex != "")
        {
            string p = $"res://assets/textures/{tex}_col.jpg", n = $"res://assets/textures/{tex}_nrm.jpg";
            if (ResourceLoader.Exists(p)) mat.AlbedoTexture = GD.Load<Texture2D>(p);
            if (ResourceLoader.Exists(n)) { mat.NormalEnabled = true; mat.NormalTexture = GD.Load<Texture2D>(n); }
        }
        else if (gfx != "") { var (a, nn) = Gfx.Get(gfx); mat.AlbedoTexture = a; mat.NormalEnabled = true; mat.NormalTexture = nn; }
        float tile = JsonUtil.F(m, "tile", 2f); float s = 1f / Mathf.Max(.1f, tile);
        mat.Uv1Triplanar = true; mat.Uv1WorldTriplanar = true; mat.Uv1TriplanarSharpness = 8f; mat.Uv1Scale = new Vector3(s, s, s);
        mat.TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic;
        if (mat.NormalEnabled) mat.NormalScale = .6f;   // subtle surface relief on block tops
        mat.VertexColorUseAsAlbedo = true;   // per-vertex light: face shading and ambient occlusion baked by the mesher
        var col = Color.FromHtml(JsonUtil.S(m, "color", "#ffffff"));
        float alpha = JsonUtil.F(m, "alpha", 1f);
        mat.AlbedoColor = new Color(col, alpha);
        if (m.TryGetProperty("rough", out var r)) mat.Roughness = r.GetSingle();
        if (alpha < .999f) { mat.Transparency = BaseMaterial3D.TransparencyEnum.Alpha; mat.CullMode = BaseMaterial3D.CullModeEnum.Disabled; }
        float glow = JsonUtil.F(m, "glow", 0f);
        if (glow > 0) { mat.EmissionEnabled = true; mat.Emission = col; mat.EmissionEnergyMultiplier = glow; }
        World.Track(mat);   // Shadow realm tint like every other surface
        return mat;
    }
    static Material? _water;
    /// <summary>Water blocks use the overworld water shader (waves, depth tint, foam) without the cut-out around the player.</summary>
    public static Material? WaterMat
    {
        get
        {
            if (_water != null) return _water;
            if (World.WaterMaterial is ShaderMaterial w) { var d = (ShaderMaterial)w.Duplicate(); d.SetShaderParameter("vox_cut", 0f); World.RealmShaders.Add(d); _water = d; }
            else _water = new StandardMaterial3D { AlbedoColor = new Color(.2f, .4f, .55f, .7f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Roughness = .05f };
            return _water;
        }
    }
    /// <summary>Forget cached materials (a new world: the water material belongs to the old one).</summary>
    public static void ResetLooks() { _water = null; }

    /// <summary>
    /// World Lab (scripts/dev/WorldLab.cs): forget data/blocks.json and every face material made from it, and read it again with the dev menu
    /// edits. The block grid (world.size, chunk, minY, maxY) keeps its current values: the structures, saved block changes and chunk keys
    /// depend on it, so a grid change still needs a restart. The caller makes sure no chunk is being made or meshed on a worker thread.
    /// </summary>
    public static void Reload()
    {
        float size = Size, inv = Inv; int per = Per, chunk = Chunk, minY = MinY, maxY = MaxY;
        lock (_kkLock)
        {
            _doc = null; Defs.Clear(); _ids.Clear(); _mats.Clear();
            _kk = null; _kkRead = false; _foot = null; _accent = null; HasLights = false;
        }
        var stale = new List<string>(); foreach (var k in _tileAvg.Keys) if (!k.StartsWith("|")) stale.Add(k);
        foreach (var k in stale) _tileAvg.Remove(k);
        _water = null;
        Load();
        Size = size; Inv = inv; Per = per; Chunk = chunk; MinY = minY; MaxY = maxY;
    }
}
