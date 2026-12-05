using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

// ---- saved with the hero (PlayerStats.Stead): plain public fields
public class CropSave { public int X, Y, Z; public string K = "", World = ""; public float T, P; public bool W; }
public class ForgeSave { public string In = "", Fuel = "", Out = ""; public int InN, FuelN, OutN; public float T, Prog, Burn, Xp; }
public class AnimalSave { public string Id = "", Kind = "", World = ""; public float X, Y, Z, Hx, Hy, Hz; public bool Baby; public float Born, ProdT, BreedT, LoveT; }
public class SoilSave { public int X, Y, Z; public string World = ""; public float T; }   // tilled farmland; T = when it was last wet or held a crop
public class SteadSave
{
    public Dictionary<string, CropSave> Crops = new();
    public Dictionary<string, SoilSave> Soil = new();
    public float Hunger = -1;   // PlayerHunger.cs: the hunger meter; -1 = full (a new hero or an older save)
    public Dictionary<string, ForgeSave> Forges = new();
    public List<AnimalSave> Animals = new();
    public int AnimalSeq;
}

/// <summary>
/// The homestead blocks of after-focus A-24..A-27 seen from the block world: what a block needs to be placed (seeds on farmland),
/// what happens when one is placed or dug (crop records, forge contents), and the Interact uses of the new blocks (PlayerBlocks.cs
/// calls <see cref="Player.SteadBlockUse"/>): harvest a ripe crop, till soil in build mode, open and close a fence gate, use a
/// crafting station, the forge, a home chest (the hero's home storage, wherever the block stands) or a party chest.
/// </summary>
public static class Stead
{
    public static SteadSave S => Game.D.Stead ??= new SteadSave();
    /// <summary>Which world the records belong to: "" the hero's own, "online" the shared online server, "guest" a friend's world (nothing is recorded there).</summary>
    public static string WorldTag => Game.Online ? "online" : Net.IsClient ? "guest" : "";
    public static string CellKey(int x, int y, int z) => $"{x},{y},{z}";

    /// <summary>Why the chosen block may not go here by the homestead rules (null = fine): seeds need farmland under them.</summary>
    public static string? PlaceRule(string key, int x, int y, int z) => key == "" ? null : Farm.PlaceRule(key, x, y, z);
    /// <summary>A block was set by hand (or by a design): crops start growing.</summary>
    public static void Placed(Vector3I at, byte id) { if (Farm.Of(id) != null) Farm.Planted(at, id); }
    /// <summary>A block was dug out by hand: a crop gives its seed (and harvest) back, a forge what it held.</summary>
    public static void Dug(Vector3I b, BlockDef def, byte meta)
    {
        if (def.Shape == "crop") Farm.DugCrop(b, def, meta);
        else if (def.Key == "forge" && BlockWorld.I?.Area is { } a) Stations.ForgeGone(BlockUse.Key(a, b.X, b.Y, b.Z), Blocks.Centre(b));
    }
}

/// <summary>Fence gates (shape "gate"): X and X_open twins like doors, one block, toggled with Interact.</summary>
public static class Gates
{
    public static bool Is(byte id) => id != 0 && id != 255 && Blocks.Def(id).Shape == "gate";
    public static void Toggle(BlockArea a, Vector3I b)
    {
        byte id = a.Get(b.X, b.Y, b.Z); if (!Is(id)) return; byte twin = BlockUse.Twin(id); if (twin == 0) return;
        // a gate is a few blocks at half-size blocks (Structures lays a 1 m gate as a line Per wide and Per tall): all the joined ones of the same kind turn
        int side = a.GetMeta(b.X, b.Y, b.Z) & 3, max = 2 * Blocks.Per * Blocks.Per; var along = side < 2 ? new Vector3I(0, 0, 1) : new Vector3I(1, 0, 0);
        var seen = new HashSet<Vector3I> { b }; var q = new Queue<Vector3I>(); q.Enqueue(b); var all = new List<Vector3I>();
        while (q.Count > 0 && all.Count < max)
        {
            var c = q.Dequeue(); all.Add(c);
            foreach (var d in new[] { along, -along, Vector3I.Up, Vector3I.Down })
            { var n = c + d; if (seen.Add(n) && a.Get(n.X, n.Y, n.Z) == id && (a.GetMeta(n.X, n.Y, n.Z) & 3) == side) q.Enqueue(n); }
        }
        foreach (var c in all) BlockWorld.I?.Change(c.X, c.Y, c.Z, twin, a.GetMeta(c.X, c.Y, c.Z));
        Sfx.Play(BlockUse.IsOpen(twin) ? "door_open" : "door_close", .7f, 1.2f);
    }
}

/// <summary>
/// A-24 farming (data/farm.json; format in its "_help"). Tilled soil, seeds (the pack items of the crop blocks), growth by the hero's
/// played clock (so crops grow while their chunk is not loaded), water and rain, harvest, the farming life skill, seed sources.
/// </summary>
public static class Farm
{
    public sealed class Crop { public string Key = "", Produce = ""; public byte Id; public float Grow = 480; public int Y0 = 1, Y1 = 2, S0 = 1, S1 = 1, RegrowStage = 1; public bool Regrow; }
    static readonly Dictionary<byte, Crop> _crops = new(); static readonly HashSet<byte> _till = new();
    static JsonDocument? _doc; static JsonElement _root; static float _t;
    public static byte Farmland, Wet; static byte _spr;
    public const string Skill = "farming";

    public static void Load()
    {
        if (_doc != null) return; Blocks.Load();
        _doc = JsonUtil.Load("res://data/farm.json"); _root = _doc.RootElement;
        Farmland = Blocks.Id("farmland"); Wet = Blocks.Id("farmland_wet");
        if (_root.TryGetProperty("till", out var tl)) foreach (var x in tl.EnumerateArray()) { byte id = Blocks.Id(x.GetString() ?? ""); if (id != 0) _till.Add(id); }
        if (_root.TryGetProperty("crops", out var cs)) foreach (var p in cs.EnumerateObject())
        {
            byte id = Blocks.Id(p.Name); if (id == 0) continue; var e = p.Value;
            var c = new Crop { Key = p.Name, Id = id, Produce = JsonUtil.S(e, "produce"), Grow = Mathf.Max(1f, JsonUtil.F(e, "grow", 480)), RegrowStage = (int)JsonUtil.F(e, "regrowStage", 1), Regrow = e.TryGetProperty("regrow", out var rg) && rg.ValueKind == JsonValueKind.True };
            if (e.TryGetProperty("yield", out var y) && y.GetArrayLength() >= 2) { c.Y0 = y[0].GetInt32(); c.Y1 = Math.Max(c.Y0, y[1].GetInt32()); }
            if (e.TryGetProperty("seeds", out var s) && s.GetArrayLength() >= 2) { c.S0 = s[0].GetInt32(); c.S1 = Math.Max(c.S0, s[1].GetInt32()); }
            _crops[id] = c;
        }
    }
    /// <summary>A number from data/farm.json by path ("water.mul").</summary>
    public static float N(string path, float d)
    {
        Load(); var e = _root;
        foreach (var part in path.Split('.')) { if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(part, out var n)) return d; e = n; }
        return e.ValueKind == JsonValueKind.Number ? e.GetSingle() : e.ValueKind == JsonValueKind.True ? 1 : e.ValueKind == JsonValueKind.False ? 0 : d;
    }
    /// <summary>A string from data/farm.json by path ("soil.revertTo").</summary>
    public static string NS(string path, string d) => Node(path) is { ValueKind: JsonValueKind.String } e ? e.GetString() ?? d : d;
    public static JsonElement? Node(string path)
    {
        Load(); var e = _root;
        foreach (var part in path.Split('.')) { if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(part, out var n)) return null; e = n; }
        return e;
    }
    public static Crop? Of(byte id) { Load(); return _crops.TryGetValue(id, out var c) ? c : null; }
    static int Rand(int lo, int hi) => hi <= lo ? lo : lo + (int)(GD.Randi() % (uint)(hi - lo + 1));
    static Vector3 Mid(int x, int y, int z) => Blocks.W(x + .5f, y + .4f, z + .5f);

    // ---------------------------------------------------------------- tilling and planting
    public static bool CanTill(BlockArea a, Vector3I b) { Load(); return a.Key == "overworld" && _till.Contains(a.Get(b.X, b.Y, b.Z)) && a.Get(b.X, b.Y + 1, b.Z) == 0; }
    public static void Till(BlockArea a, Vector3I b)
    {
        if (!CanTill(a, b) || BlockWorld.I is not { } w) return;
        if (BlockFx.NoEdit() is { } no) { Ui.Note(no, new Color(1, .6f, .5f)); return; }
        if (TownZones.Deny(b.X, b.Z) is { } town) { TownZones.Notify(town); return; }
        if (a.Gen.Protected(b.X, b.Y, b.Z)) return;
        w.Change(b.X, b.Y, b.Z, Farmland); BlockFx.PlacePuff(b.X, b.Y + 1, b.Z, Farmland);
        string tag = Stead.WorldTag; var soil = Stead.S.Soil;
        if (tag != "guest" && soil.Count < (int)N("soil.max", 600)) soil[Stead.CellKey(b.X, b.Y, b.Z)] = new SoilSave { X = b.X, Y = b.Y, Z = b.Z, World = tag, T = Game.D.Played };
        LifeSkills.Award(Skill, N("xp.till", 1));
    }
    public static string? PlaceRule(string key, int x, int y, int z)
    {
        Load(); byte id = Blocks.Id(key); if (!_crops.ContainsKey(id)) return null;
        var a = BlockWorld.I?.Area; if (a == null) return null;
        if (a.Key != "overworld") return "Crops only grow under the open sky";
        byte below = a.Get(x, y - 1, z);
        return below == Farmland || below == Wet ? null : $"Seeds need farmland: in build mode press {Inputs.KeyOf(Inputs.Use)} on dirt or grass";
    }
    public static void Planted(Vector3I at, byte id)
    {
        var c = Of(id); string tag = Stead.WorldTag; if (c == null || tag == "guest") return;
        Stead.S.Crops[Stead.CellKey(at.X, at.Y, at.Z)] = new CropSave { X = at.X, Y = at.Y, Z = at.Z, K = c.Key, World = tag, T = Game.D.Played };
        LifeSkills.Award(Skill, N("xp.plant", 1.5f));
    }
    public static void DugCrop(Vector3I b, BlockDef def, byte meta)
    {
        Stead.S.Crops.Remove(Stead.CellKey(b.X, b.Y, b.Z));
        var c = Of(def.Id); if (c == null) return; var at = Mid(b.X, b.Y, b.Z);
        GatherDb.Give(Blocks.Item(c.Key), 1, at);
        if ((meta & 3) >= 3 && c.Produce != "") GatherDb.Give(c.Produce, Rand(c.Y0, c.Y1), at);
    }

    // ---------------------------------------------------------------- harvest
    public static int Stage(BlockArea a, Vector3I b) => a.GetMeta(b.X, b.Y, b.Z) & 3;
    public static void Harvest(BlockArea a, Vector3I b)
    {
        byte id = a.Get(b.X, b.Y, b.Z); var c = Of(id); var w = BlockWorld.I; if (c == null || w == null || Stage(a, b) < 3) return;
        var at = Mid(b.X, b.Y, b.Z); int n = Rand(c.Y0, c.Y1); if (GD.Randf() * 100f < StatPipeline.Key("farmYieldChance")) n++;
        if (c.Produce != "") GatherDb.Give(c.Produce, n, at);
        int seeds = Rand(c.S0, c.S1); string key = Stead.CellKey(b.X, b.Y, b.Z); Stead.S.Crops.TryGetValue(key, out var st);
        if (c.Regrow)
        {
            int rs = Math.Clamp(c.RegrowStage, 0, 2); w.Change(b.X, b.Y, b.Z, id, (byte)rs);
            if (st != null) { st.P = c.Grow * rs / 3f; st.T = Game.D.Played; }
        }
        else if (N("replant", 1) > .5f && seeds > 0 && st != null)
        {
            seeds--; w.Change(b.X, b.Y, b.Z, id, 0); st.P = 0; st.T = Game.D.Played;
        }
        else { w.Change(b.X, b.Y, b.Z, 0); Stead.S.Crops.Remove(key); }
        if (seeds > 0) GatherDb.Give(Blocks.Item(c.Key), seeds, at);
        LifeSkills.Award(Skill, N("xp.harvest", 6)); Sfx.Play("pickup", .7f, 1.1f);
        var col = Blocks.Tint(Blocks.Def(id)); var g = new Gradient(); g.SetColor(0, col); g.SetColor(1, new Color(col, 0));
        Vfx.Sparks(at, g, 10, 2.2f, .5f, .3f, -5f, false, 180f, null, .2f, "dirt");
    }

    // ---------------------------------------------------------------- growth
    /// <summary>Water (a water block, flowing or not) or a sprinkler within r blocks sideways, at the soil's level or one above.</summary>
    static bool WaterNear(BlockArea a, int x, int y, int z, int r)
    {
        if (_spr == 0) { _spr = Blocks.Id(NS("sprinkler.block", "sprinkler")); if (_spr == 0) _spr = 255; } byte spr = _spr;   // 255 = none found (never matches: unloaded cells are skipped)
        for (int dz = -r; dz <= r; dz++) for (int dx = -r; dx <= r; dx++) for (int dy = 0; dy <= 1; dy++)
        {
            byte b = a.Get(x + dx, y + dy, z + dz); if (b == 0 || b == 255) continue;
            if (b == spr || Blocks.Def(b).Fluid == "water") return true;
        }
        return false;
    }
    /// <summary>Scarecrows set down nearby (data/placeables.json "scarecrow"; farm.json scarecrow): where they stand, read once per tick.</summary>
    static List<Vector3> Scarecrows()
    {
        var l = new List<Vector3>(); string pl = NS("scarecrow.placeable", "scarecrow");
        foreach (var r in PlacedItems.Here()) if (r.Kind == "pl" && r.Pl == pl) l.Add(new Vector3(r.X, r.Y, r.Z));
        return l;
    }
    static float ScareMul(List<Vector3> sc, int x, int y, int z)
    {
        if (sc.Count == 0) return 1f; float rr = N("scarecrow.range", 9f); var p = Blocks.Centre(x, y, z);
        foreach (var s in sc) if (s.DistanceTo(p) <= rr) return N("scarecrow.mul", 1.2f);
        return 1f;
    }
    /// <summary>
    /// Every few seconds: each of the hero's crops gains growth for the time passed (wet soil water.mul, dry soil water.dryMul, a scarecrow
    /// nearby scarecrow.mul); the loaded ones show their stage and wet soil. Bare tilled soil turns wet or dry too and goes back to dirt
    /// after soil.dryRevert seconds dry without a crop.
    /// </summary>
    public static void Tick(float dt)
    {
        _t -= dt; if (_t > 0) return; Load(); _t = Mathf.Max(.5f, N("tick", 2f));
        string tag = Stead.WorldTag; if (tag == "guest") return;
        var crops = Stead.S.Crops; var soil = Stead.S.Soil; if (crops.Count == 0 && soil.Count == 0) return;
        var w = BlockWorld.I; var a = w?.Area; bool over = w != null && a != null && a.Key == "overworld" && BlockWorld.Enabled;
        float now = Game.D.Played, mul = N("water.mul", 1.6f), dryMul = Mathf.Max(0f, N("water.dryMul", .45f)), skill = 1 + StatPipeline.Key("farmGrowP") / 100f;
        int range = (int)Mathf.Max(N("water.range", 4), N("sprinkler.range", 4)) * Blocks.Per;   // ranges in metres (1 m blocks), the scan in blocks
        bool rain = Weather.Rain > N("water.rainAt", .25f); List<string>? gone = null; var sc = Scarecrows();
        foreach (var (k, c) in crops)
        {
            if (c.World != tag) continue;
            var def = Of(Blocks.Id(c.K)); if (def == null) { (gone ??= new()).Add(k); continue; }
            byte cur = over ? a!.Get(c.X, c.Y, c.Z) : (byte)255;
            if (cur != 255)
            {
                if (cur != def.Id) { (gone ??= new()).Add(k); continue; }
                byte below = a!.Get(c.X, c.Y - 1, c.Z);
                if (below != Farmland && below != Wet)
                {   // the soil went from under it: the plant comes out as its seed
                    w!.Change(c.X, c.Y, c.Z, 0); GatherDb.Give(Blocks.Item(c.K), 1, Mid(c.X, c.Y, c.Z)); (gone ??= new()).Add(k); continue;
                }
                bool wet = rain || WaterNear(a, c.X, c.Y - 1, c.Z, range); c.W = wet;
                if ((below == Wet) != wet && Wet != 0) w!.Change(c.X, c.Y - 1, c.Z, wet ? Wet : Farmland);
                if (soil.TryGetValue(Stead.CellKey(c.X, c.Y - 1, c.Z), out var sl)) sl.T = now;   // soil with a crop on it never goes back to dirt
            }
            float d = Mathf.Clamp(now - c.T, 0f, 86400f); c.T = now; c.P += d * (c.W ? mul : dryMul) * skill * (cur != 255 ? ScareMul(sc, c.X, c.Y, c.Z) : 1f);
            if (cur != 255)
            {
                int stage = Math.Min(3, (int)(c.P / def.Grow * 3f));
                if (stage != (a!.GetMeta(c.X, c.Y, c.Z) & 3)) w!.Change(c.X, c.Y, c.Z, def.Id, (byte)stage);
            }
        }
        if (gone != null) foreach (var k in gone) crops.Remove(k);
        // bare tilled soil: wet or dry, and back to dirt when it stays dry too long
        if (!over || soil.Count == 0) return;
        float revert = N("soil.dryRevert", 600f); byte dirt = Blocks.Id(NS("soil.revertTo", "dirt")); gone = null;
        foreach (var (k, s) in soil)
        {
            if (s.World != tag) continue;
            byte cur = a!.Get(s.X, s.Y, s.Z); if (cur == 255) continue;
            if (cur != Farmland && cur != Wet) { (gone ??= new()).Add(k); continue; }
            byte up = a.Get(s.X, s.Y + 1, s.Z); if (up != 0 && up != 255 && Of(up) != null) continue;   // a crop: the crop loop keeps it
            bool wet = rain || WaterNear(a, s.X, s.Y, s.Z, range);
            if (wet) { s.T = now; if (cur != Wet && Wet != 0) w!.Change(s.X, s.Y, s.Z, Wet); continue; }
            if (cur == Wet) w!.Change(s.X, s.Y, s.Z, Farmland);
            if (revert > 0 && dirt != 0 && now - s.T > revert) { w!.Change(s.X, s.Y, s.Z, dirt); (gone ??= new()).Add(k); }
        }
        if (gone != null) foreach (var k in gone) soil.Remove(k);
    }
    public static string Describe(BlockArea a, Vector3I b)
    {
        var c = Of(a.Get(b.X, b.Y, b.Z)); if (c == null) return "";
        string name = GatherDb.Mat(c.Produce).Name; int st = Stage(a, b);
        bool wet = Stead.S.Crops.TryGetValue(Stead.CellKey(b.X, b.Y, b.Z), out var s) && s.W;
        return st >= 3 ? name + ": ripe" : $"{name}: growing ({st + 1}/4){(wet ? ", watered" : N("water.dryMul", .45f) <= 0 ? ", dry soil: it needs water" : ", dry soil (slow)")}";
    }

    // ---------------------------------------------------------------- fertilizer and trampling
    /// <summary>The first fertilizer material the pack holds (data/farm.json "fertilizers"), or "".</summary>
    public static string FertilizerHeld()
    {
        if (Node("fertilizers") is not { ValueKind: JsonValueKind.Object } f) return "";
        foreach (var p in f.EnumerateObject()) if (Game.D.Mats.GetValueOrDefault(p.Name) > 0) return p.Name;
        return "";
    }
    /// <summary>Uses one fertilizer on a growing crop: it gains that share of its whole growth time at once.</summary>
    public static void Fertilize(BlockArea a, Vector3I b, string mat)
    {
        byte id = a.Get(b.X, b.Y, b.Z); var c = Of(id); var w = BlockWorld.I; var m = Game.D.Mats;
        if (c == null || w == null || Stage(a, b) >= 3 || m.GetValueOrDefault(mat) <= 0) return;
        if (!Stead.S.Crops.TryGetValue(Stead.CellKey(b.X, b.Y, b.Z), out var st)) return;
        m[mat]--; if (m[mat] <= 0) m.Remove(mat);
        st.P = Mathf.Min(c.Grow, st.P + c.Grow * N("fertilizers." + mat, .35f));
        int stage = Math.Min(3, (int)(st.P / c.Grow * 3f)); if (stage != Stage(a, b)) w.Change(b.X, b.Y, b.Z, id, (byte)stage);
        LifeSkills.Award(Skill, N("xp.fertilize", 1)); Sfx.Play("heal", .5f, 1.4f);
        var g = new Gradient(); g.SetColor(0, new Color(.5f, 1f, .4f)); g.SetColor(1, new Color(.5f, 1f, .4f, 0));
        Vfx.Sparks(Mid(b.X, b.Y, b.Z), g, 10, 1.6f, .6f, .3f, -2f, false, 180f, null, .1f, "dirt"); Game.Notify();
    }
    /// <summary>The hero landed hard (fall speed in m/s) standing on cell (x, y, z): bare farmland may be trampled back to dirt.</summary>
    public static void Landed(BlockArea a, int x, int y, int z, float speed)
    {
        Load(); if (speed < N("trample.speed", 7.5f) || GD.Randf() >= N("trample.chance", .5f)) return;
        byte cur = a.Get(x, y, z); if (cur != Farmland && cur != Wet) return;
        byte up = a.Get(x, y + 1, z); if (up != 0 && up != 255 && Of(up) != null) return;   // crops protect their soil
        if (TownZones.Deny(x, z) != null || BlockFx.NoEdit() != null || BlockWorld.I is not { } w) return;
        byte dirt = Blocks.Id(NS("soil.revertTo", "dirt")); if (dirt == 0) return;
        w.Change(x, y, z, dirt); Stead.S.Soil.Remove(Stead.CellKey(x, y, z)); BlockFx.PlacePuff(x, y + 1, z, dirt);
        Ui.Note("You trampled the farmland", Ui.Dim);
    }

    // ---------------------------------------------------------------- where seeds come from
    static string? PickSeed(JsonElement e)
    {
        if (!e.TryGetProperty("seeds", out var s) || s.ValueKind != JsonValueKind.Array || s.GetArrayLength() == 0) return null;
        string k = s[(int)(GD.Randi() % (uint)s.GetArrayLength())].GetString() ?? ""; return Blocks.Exists(k) ? k : null;
    }
    /// <summary>Gather.cs: a wild plant was gathered; it may give a seed of itself, or any herb a field seed.</summary>
    public static void WildSeeds(string mat, string skill, Vector3 at)
    {
        if (skill != "herbalism") return;
        if (Node("seedDrops.wild." + mat) is { ValueKind: JsonValueKind.Object } w && Blocks.Exists(JsonUtil.S(w, "seed")) && GD.Randf() < JsonUtil.F(w, "chance", .2f))
        { GatherDb.Give(Blocks.Item(JsonUtil.S(w, "seed")), 1, at); return; }
        if (Node("seedDrops.any") is { ValueKind: JsonValueKind.Object } any && GD.Randf() < JsonUtil.F(any, "chance", .1f) && PickSeed(any) is { } k) GatherDb.Give(Blocks.Item(k), 1, at);
    }
    /// <summary>Enemy.Die (a kill of this machine's hero): a small chance of a seed.</summary>
    public static void MobSeeds(Vector3 at)
    {
        if (Net.Dedicated) return;
        if (Node("seedDrops.mobs") is { ValueKind: JsonValueKind.Object } m && GD.Randf() < JsonUtil.F(m, "chance", .05f) && PickSeed(m) is { } k) GatherDb.Give(Blocks.Item(k), 1, at);
    }
    /// <summary>A treasure chest was opened: sometimes a few seeds lie in it.</summary>
    public static void ChestSeeds(Vector3 at)
    {
        if (Node("seedDrops.chests") is not { ValueKind: JsonValueKind.Object } c || GD.Randf() >= JsonUtil.F(c, "chance", .5f) || PickSeed(c) is not { } k) return;
        int lo = 1, hi = 2; if (c.TryGetProperty("n", out var n) && n.GetArrayLength() >= 2) { lo = n[0].GetInt32(); hi = n[1].GetInt32(); }
        GatherDb.Give(Blocks.Item(k), Rand(lo, hi), at);
    }
}

public partial class Player
{
    OmniLight3D? _nsLight; float _nsT;
    /// <summary>The Owl's Eye potion: a soft light that follows the hero for a while.</summary>
    public void NightSight(float range, float secs)
    {
        if (_nsLight == null || !IsInstanceValid(_nsLight)) { _nsLight = new OmniLight3D { LightColor = new Color(.78f, .84f, 1f), LightEnergy = .9f, ShadowEnabled = false, Position = new Vector3(0, 2.3f, 0) }; AddChild(_nsLight); }
        _nsLight.OmniRange = range; _nsLight.Visible = true; _nsT = secs;
    }

    /// <summary>Every physics frame (PlayerBlocks.BlockInput): crops grow, the ranch runs, the potion light fades, the design tools hide outside build mode.</summary>
    void SteadTick(float dt, bool captured)
    {
        if (_nsT > 0 && (_nsT -= dt) <= 0 && _nsLight != null && IsInstanceValid(_nsLight)) _nsLight.Visible = false;
        Farm.Tick(dt); Ranch.Tick(this, dt);
        HungerTick(dt);   // PlayerHunger.cs
        TrampleTick(); BucketFillInput(captured);
        DesignTick(dt, captured);
    }
    float _fallVy; bool _wasFloorT;
    /// <summary>Landing hard on bare farmland may trample it (Farm.Landed; data/farm.json trample).</summary>
    void TrampleTick()
    {
        bool floor = IsOnFloor();
        if (!floor) _fallVy = Mathf.Min(_fallVy, Velocity.Y);
        else if (!_wasFloorT && _fallVy < 0 && BlockWorld.Enabled && BlockWorld.I?.Area is { } a && a.Key == "overworld" && !Dead)
        { var f = GlobalPosition + Vector3.Down * .1f; Farm.Landed(a, Blocks.Cell(f.X), Blocks.Cell(f.Y), Blocks.Cell(f.Z), -_fallVy); }
        if (floor) _fallVy = 0; _wasFloorT = floor;
    }
    /// <summary>An empty bucket and a water or lava source under the reticle: Interact fills it (Buckets in BlockUse.cs).</summary>
    void BucketFillInput(bool captured)
    {
        if (!captured || Dead || Prompt != "" || !Buckets.HasEmpty || !BlockWorld.Enabled || BlockWorld.I?.Area is not { } a) return;
        if (Buckets.SourceAim(this) is not { } c || Buckets.FillPrompt(a, c) is not { } p) return;
        bool can = p.StartsWith("Fill"); Prompt = can ? "[" + Inputs.KeyOf(Inputs.Use) + "] " + p : p;
        if (can && Input.IsActionJustPressed(Inputs.Use)) Buckets.Fill(a, c);
    }

    /// <summary>
    /// Interact on the homestead blocks (called by BlockUseInput with the aimed block in reach). Null = not one of ours (doors and
    /// chests go on); otherwise the value BlockUseInput returns.
    /// </summary>
    bool? SteadBlockUse(BlockArea a, Vector3I b, Vector3I n, byte id)
    {
        if (id == 0 || id == 255) return null; var def = Blocks.Def(id);
        string key = "[" + Inputs.KeyOf(Inputs.Use) + "] "; string p = ""; Action? act = null;
        if (def.Shape == "crop")
        {
            if (Farm.Stage(a, b) >= 3) { p = key + "Harvest " + GatherDb.Mat(Farm.Of(id)?.Produce ?? "").Name; act = () => Farm.Harvest(a, b); }
            else if (Farm.FertilizerHeld() is { Length: > 0 } fz) { p = Farm.Describe(a, b) + "   " + key + "Use " + GatherDb.Mat(fz).Name; act = () => Farm.Fertilize(a, b, fz); }
            else p = Farm.Describe(a, b);
        }
        else if (def.Shape == "gate") { p = key + (BlockUse.IsOpen(id) ? "Close gate" : "Open gate"); act = () => Gates.Toggle(a, b); }
        else if (def.Key == "home_chest") { p = key + "Open home storage"; act = () => { Sfx.Play("chest_open", .8f); Ui.I?.OpenStash(); }; }
        else if (def.Key == "party_chest") { p = key + (Net.Active ? "Open the party chest (shared)" : "Open the party chest"); act = () => { Sfx.Play("chest_open", .8f); if (Net.I != null) Net.I.OpenChest(); else Ui.I?.OpenPartyChest(); }; }
        else if (Stations.Of(id) is { } st)
        {
            p = key + "Use " + def.Name;
            if (st == "forge") { string fk = BlockUse.Key(a, b.X, b.Y, b.Z); act = () => Ui.I?.OpenForge(fk); }
            else act = () => Ui.I?.OpenStation(st);
        }
        else if (BuildMode && Farm.CanTill(a, b)) { p = key + "Till the soil"; act = () => Farm.Till(a, b); }
        else if (BuildMode && !BlockUse.IsDoor(id) && !BlockUse.IsChest(id) && Buckets.PourPrompt(a, b, n) is { } pour) { p = key + pour; act = () => Buckets.Pour(a, b, n); }   // a full bucket (BlockUse.cs Buckets)
        else return null;
        bool mine = Prompt == ""; if (mine) Prompt = p;
        if (mine && act != null && Input.IsActionJustPressed(Inputs.Use)) act();
        return false;
    }
}
