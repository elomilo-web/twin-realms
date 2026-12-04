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
/// The block types (data/blocks.json) and the numbers of the block world. Blocks are 1 m cubes on whole-metre coordinates:
/// block (x, y, z) fills [x, x+1) x [y, y+1) x [z, z+1). Adding a block type needs only the data file.
/// </summary>
public static class Blocks
{
    public static readonly List<BlockDef> Defs = new();          // index = id; 0 = air
    static readonly Dictionary<string, byte> _ids = new();
    static JsonDocument? _doc; static JsonElement _root;
    public static JsonElement Root { get { Load(); return _root; } }
    public static byte Water, Lava, Bedrock, Stone, Dirt, Ice, Obsidian;
    public static bool HasLights;
    public static int Chunk = 16, Radius = 5, MinY = -24, MaxY = 160;

    public static void Load()
    {
        if (_doc != null) return;
        _doc = JsonUtil.Load("res://data/blocks.json"); _root = _doc.RootElement;
        Defs.Add(new BlockDef { Id = 0, Key = "air", Name = "Air", Solid = false, See = true, Hardness = -1 });
        _ids["air"] = 0; _ids[""] = 0;
        foreach (var p in _root.GetProperty("blocks").EnumerateObject())
        {
            if (Defs.Count >= 255) { GD.PushWarning("[BLOCKS] more than 254 block types; the rest are ignored"); break; }
            var e = p.Value; var d = new BlockDef
            {
                Id = (byte)Defs.Count, Key = p.Name, Name = JsonUtil.S(e, "n", p.Name),
                Solid = !e.TryGetProperty("solid", out var so) || so.ValueKind != JsonValueKind.False,
                See = B(e, "see"), Slippery = B(e, "slippery"), Shatter = B(e, "shatter"),
                Fluid = JsonUtil.S(e, "fluid"), Hardness = JsonUtil.F(e, "hardness", 1f), Burn = JsonUtil.F(e, "burn"), Tufts = JsonUtil.F(e, "tufts"), Light = JsonUtil.F(e, "light"), Shape = JsonUtil.S(e, "shape"),
                Tool = JsonUtil.S(e, "tool"), Drops = e.TryGetProperty("drops", out var dr) ? dr.GetString() ?? "" : p.Name, DropChance = JsonUtil.F(e, "dropChance", 1f),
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
        RegisterMaterials();
    }
    static bool B(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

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
    public static float DigTime(BlockDef b, string weaponType, int pick = 0)
    {
        if (!b.Breakable) return float.PositiveInfinity;
        float speed = 1f;
        if (b.Tool != "" && Node("dig.tools." + b.Tool) is { } arr && arr.ValueKind == JsonValueKind.Array)
            foreach (var x in arr.EnumerateArray()) if (x.GetString() == weaponType) { speed = F("dig.toolSpeed", 4f); break; }
        if (pick > 0 && PickTier(pick) is { } pt)
        {
            if (b.Tool == "pickaxe") { if (b.Hardness > JsonUtil.F(pt, "maxHardness", 2.5f)) return float.PositiveInfinity; speed = Mathf.Max(speed, JsonUtil.F(pt, "speed", 2f)); }
            else if (b.Tool is "shovel" or "") speed = Mathf.Max(speed, 1f + (JsonUtil.F(pt, "speed", 2f) - 1f) * .5f);
        }
        return Mathf.Max(.05f, b.Hardness / speed);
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
    public static bool KkHas(BlockDef b) => KkSpec(b) != null;
    /// <summary>The material slot of a block's accent surface (lip band or ore flecks), after the three face slots of every block.</summary>
    public static int AccentSlot(byte id) => Defs.Count * 3 + id;
    /// <summary>Colour factor at the foot of a side face for this slot (white = no fade). Read by the mesher on worker threads.</summary>
    public static Color KkFoot(int slot) { var f = _foot; return f != null && slot >= 0 && slot < f.Length ? f[slot] : Colors.White; }
    /// <summary>"lip" or "fleck" when the block has a KayKit accent, else "".</summary>
    static string KkAccent(BlockDef b) => KkSpec(b) is { } s ? s.TryGetProperty("lip", out _) ? "lip" : s.TryGetProperty("fleck", out _) ? "fleck" : "" : "";
    static (byte kind, Color col)[]? _accent;
    /// <summary>The block's KayKit accent for the mesher (worker threads): kind 0 none (or the old look), 1 lip band, 2 ore flecks; and its colour
    /// (grass tufts take the lip colour). Filled by <see cref="AccentMaterial"/> when BlockWorld makes its materials.</summary>
    public static (byte kind, Color col) KkAccentOf(byte id) { var a = _accent; return a != null && id < a.Length ? a[id] : ((byte)0, Colors.White); }
    /// <summary>Material of the accent surface (null: none, or the old look). Main thread.</summary>
    public static Material? AccentMaterial(BlockDef b)
    {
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
}
