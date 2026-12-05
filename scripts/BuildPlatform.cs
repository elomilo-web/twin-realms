using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Build platforms (data/blocks_build.json). The crafted kit (block "build_platform", Crafting > Blocks) is chosen on the build-mode hotbar:
/// a ghost shows a size x size slab in front of the hero, flush with the aimed ground (red cubes = cells it cannot take), and Heavy attack
/// sets it: "platform" blocks with a "platform_console" at the low (min x, min z) corner, through BlockWorld.Change (so in multiplayer the
/// edits go to the host in one batch, and the host refuses town zones). The ground it replaced is remembered (user://platforms.json) and put
/// back when the platform is picked up; a player without that record (a friend's platform, a lost file) gets the generated ground back
/// instead (Generated: the chunk made again from the world generator). Interact on any platform block opens its menu (Ui.OpenPlatform): save what stands on it, up to
/// "height" blocks, as a Build Library design (BuildLibrary.cs: the blueprints are placed from there, ghost, quarter turns, paid from the
/// pack), clear it, or pick it up when empty.
/// </summary>
public static class BuildPlatform
{
    public const string KitKey = "build_platform", FloorKey = "platform", ConsoleKey = "platform_console";
    static JsonDocument? _doc;
    static JsonElement Cfg { get { _doc ??= JsonUtil.Load("res://data/blocks_build.json"); return _doc.RootElement.TryGetProperty("platform", out var p) ? p : default; } }
    public static JsonElement? Recipes { get { _doc ??= JsonUtil.Load("res://data/blocks_build.json"); return _doc.RootElement.TryGetProperty("recipes", out var r) && r.ValueKind == JsonValueKind.Object ? r : null; } }
    static float C(string k, float d) => Cfg.ValueKind == JsonValueKind.Object ? JsonUtil.F(Cfg, k, d) : d;
    public static int Size => Math.Clamp((int)C("size", 60), 4, 128);
    public static int Height => Math.Clamp((int)C("height", 64), 4, 160);
    public static int MaxBlocks => Math.Max(1000, (int)C("maxBlocks", 60000));
    static bool Replace => Cfg.ValueKind != JsonValueKind.Object || !(Cfg.TryGetProperty("replace", out var r) && r.ValueKind == JsonValueKind.False);
    public static byte Floor => Blocks.Id(FloorKey);
    public static byte Console => Blocks.Id(ConsoleKey);
    public static bool IsPlatform(byte id) => id != 0 && id != 255 && (id == Floor || id == Console);
    public static string KitItem => Blocks.Item(KitKey);

    // ---------------------------------------------------------------- placing
    /// <summary>The platform rectangle for an aimed block and the camera yaw: its low corner (x, y = the platform layer, z). Flush with the
    /// aimed ground when the top face is aimed; the near edge is centred on the aimed column and it runs away from the hero.</summary>
    public static Vector3I Plan(Vector3I b, Vector3I n, float camYaw)
    {
        int S = Size; var at = b + n; int y = n.Y > 0 ? b.Y : at.Y;
        float fx = -Mathf.Sin(camYaw), fz = -Mathf.Cos(camYaw);
        int dx = Mathf.Abs(fx) >= Mathf.Abs(fz) ? Math.Sign(fx) : 0, dz = dx == 0 ? Math.Sign(fz) : 0; if (dx == 0 && dz == 0) dz = -1;
        int rx = -dz, rz = dx;   // to the side
        var c1 = new Vector2I(at.X + rx * (-S / 2), at.Z + rz * (-S / 2));
        var c2 = new Vector2I(at.X + dx * (S - 1) + rx * (S / 2 - 1), at.Z + dz * (S - 1) + rz * (S / 2 - 1));
        return new Vector3I(Math.Min(c1.X, c2.X), y, Math.Min(c1.Y, c2.Y));
    }

    /// <summary>Why one platform cell cannot go here (null = it can: air, a fluid, or natural ground and plants when "replace" is on).</summary>
    public static string? CellRule(BlockArea a, int x, int y, int z)
    {
        byte cur = a.Get(x, y, z); if (cur == 255) return "Part of it is too far away: walk closer";
        if (TownZones.Deny(x, z) is { } town) return town;
        if (a.Gen.KeepClear(x, y, z)) return "This way must stay clear";
        if (a.Gen.Protected(x, y, z)) return "This ground is protected";
        if (cur == 0) return null; var d = Blocks.Def(cur);
        if (d.IsFluid) return null;
        if (!d.Breakable) return d.Name + " cannot be built over";
        if (IsPlatform(cur)) return "Another platform is there";
        if (d.Shape is "door" or "chest" || Stations.Of(cur) != null) return d.Name + " is in the way";
        return Replace ? null : "Something is there";
    }

    /// <summary>Every cell of the rectangle checked: how many cannot be used, the first reason, and those cells (for the ghost).</summary>
    public static (int bad, string first, List<Vector3I> cells) Check(BlockArea a, Vector3I min, int S)
    {
        var bad = new List<Vector3I>(); string first = BlockFx.NoEdit() ?? "";
        if (first != "") return (S * S, first, bad);
        for (int z = 0; z < S; z++) for (int x = 0; x < S; x++)
        {
            var p = new Vector3I(min.X + x, min.Y, min.Z + z);
            if (CellRule(a, p.X, p.Y, p.Z) is { } why) { bad.Add(p); if (first == "") first = why; }
        }
        return (bad.Count, first, bad);
    }

    /// <summary>Sets the platform (null = done, else why not): the kit from the pack, the ground it replaces remembered, every block through BlockWorld.Change.</summary>
    public static string? Place(BlockArea a, Vector3I min)
    {
        var w = BlockWorld.I; if (w == null) return "No block world here";
        if (Game.D.Mats.GetValueOrDefault(KitItem) <= 0) return "You have no Build Platform";
        if (Floor == 0 || Console == 0) return "The platform blocks are missing (data/blocks_build.json)";
        int S = Size; var (bad, first, _) = Check(a, min, S);
        if (bad > 0) return bad >= S * S && first != "" ? first : $"{bad} of {S * S} cells cannot take the platform: {first}";
        var rec = new PlatRec { S = S };
        var pal = new Dictionary<string, int>(); var under = new byte[S * S * 2];
        for (int z = 0; z < S; z++) for (int x = 0; x < S; x++)
        {
            int px = min.X + x, pz = min.Z + z; byte cur = a.Get(px, min.Y, pz), meta = a.GetMeta(px, min.Y, pz);
            string key = cur == 0 ? "" : Blocks.Def(cur).Key;
            if (!pal.TryGetValue(key, out int pi)) { pal[key] = pi = rec.Pal.Count; rec.Pal.Add(key); }
            int i = (z * S + x) * 2; under[i] = (byte)Math.Min(pi, 255); under[i + 1] = meta;
        }
        rec.Under = Convert.ToBase64String(under);
        byte fl = Floor, co = Console;
        for (int z = 0; z < S; z++) for (int x = 0; x < S; x++) w.Change(min.X + x, min.Y, min.Z + z, x == 0 && z == 0 ? co : fl, 0);
        var m = Game.D.Mats; m[KitItem] = m.GetValueOrDefault(KitItem) - 1; if (m[KitItem] <= 0) m.Remove(KitItem);
        Records()[RecKey(a, min)] = rec; SaveRecords();
        Sfx.Play("click", .8f); Sfx.Play("hit", .5f, .7f); Game.Notify();
        return null;
    }

    // ---------------------------------------------------------------- finding a platform
    static Vector3I _findAt = new(int.MinValue, 0, 0); static Vector3I? _found; static ulong _findFrame;
    /// <summary>The console of the platform a platform block belongs to (the console within one platform size towards -x / -z on its layer).</summary>
    public static Vector3I? FindConsole(BlockArea a, Vector3I cell)
    {
        ulong f = Engine.GetPhysicsFrames();
        if (cell == _findAt && f - _findFrame < 30) return _found;
        _findAt = cell; _findFrame = f; _found = null;
        byte co = Console; if (a.Get(cell.X, cell.Y, cell.Z) == co) return _found = cell;
        int S = Size; float best = float.MaxValue;
        for (int dz = 0; dz < S; dz++) for (int dx = 0; dx < S; dx++)
            if (a.Get(cell.X - dx, cell.Y, cell.Z - dz) == co)
            {
                var c = new Vector3I(cell.X - dx, cell.Y, cell.Z - dz); var (sx, sz) = Extent(a, c);
                if (dx < sx && dz < sz && dx + dz < best) { best = dx + dz; _found = c; }
            }
        return _found;
    }
    /// <summary>How far the platform runs from its console along +x and +z (platform blocks in a row, at most one platform size).</summary>
    public static (int sx, int sz) Extent(BlockArea a, Vector3I c)
    {
        int S = Size, sx = 1, sz = 1;
        while (sx < S && IsPlatform(a.Get(c.X + sx, c.Y, c.Z))) sx++;
        while (sz < S && IsPlatform(a.Get(c.X, c.Y, c.Z + sz))) sz++;
        return (sx, sz);
    }
    /// <summary>The build volume above a platform: from the layer over it up to Height blocks.</summary>
    public static (Vector3I mn, Vector3I mx) Volume(BlockArea a, Vector3I c)
    {
        var (sx, sz) = Extent(a, c);
        return (new Vector3I(c.X, c.Y + 1, c.Z), new Vector3I(c.X + sx - 1, c.Y + Height, c.Z + sz - 1));
    }

    /// <summary>What stands on the platform: blocks a design keeps (count), any block at all, the tight box round the kept ones, and unloaded cells.</summary>
    public static (int keep, int any, Vector3I mn, Vector3I mx, bool unloaded) Survey(BlockArea a, Vector3I c)
    {
        var (vmn, vmx) = Volume(a, c); int keep = 0, any = 0; bool unl = false;
        var mn = new Vector3I(int.MaxValue, int.MaxValue, int.MaxValue); var mx = new Vector3I(int.MinValue, int.MinValue, int.MinValue);
        for (int y = vmn.Y; y <= vmx.Y; y++) for (int z = vmn.Z; z <= vmx.Z; z++) for (int x = vmn.X; x <= vmx.X; x++)
        {
            byte id = a.Get(x, y, z); if (id == 0) continue; if (id == 255) { unl = true; continue; }
            var d = Blocks.Def(id); if (d.IsFluid) continue; any++;
            if (d.Shape == "crop" || !d.Breakable) continue;
            keep++; mn = new Vector3I(Math.Min(mn.X, x), Math.Min(mn.Y, y), Math.Min(mn.Z, z)); mx = new Vector3I(Math.Max(mx.X, x), Math.Max(mx.Y, y), Math.Max(mx.Z, z));
        }
        return (keep, any, mn, mx, unl);
    }

    /// <summary>Saves what stands on the platform as a Build Library design (null = done; message = why not).</summary>
    public static string Save(BlockArea a, Vector3I c, string name, out Design? saved)
    {
        saved = null; var s = Survey(a, c);
        if (s.unloaded) return "Part of the build is not loaded: stand on the platform and try again";
        if (s.keep == 0) return "Nothing stands on the platform yet";
        if (s.keep > MaxBlocks) return $"The build has {s.keep} blocks: at most {MaxBlocks} fit in one blueprint";
        // the design's low corner is the platform's own corner at floor level, so it keeps its place on the platform
        var mn = new Vector3I(c.X, c.Y + 1, c.Z); var mx = s.mx;
        var d = BuildLibrary.Capture(a, mn, mx, name == "" ? "blueprint" : name, MaxBlocks);
        if (d == null) return "Nothing could be saved";
        if (BuildLibrary.Save(d) == null) return "The blueprint could not be written";
        saved = d; return "";
    }

    /// <summary>Takes every block off the platform (they go to the pack as when dug; locked doors and chests of others stay). Count removed.</summary>
    public static int Clear(BlockArea a, Vector3I c)
    {
        var w = BlockWorld.I; if (w == null) return 0;
        var (vmn, vmx) = Volume(a, c); int n = 0; var m = Game.D.Mats;
        for (int y = vmx.Y; y >= vmn.Y; y--) for (int z = vmn.Z; z <= vmx.Z; z++) for (int x = vmn.X; x <= vmx.X; x++)
        {
            byte id = a.Get(x, y, z); if (id == 0 || id == 255) continue; var d = Blocks.Def(id);
            if (!d.IsFluid && (!d.Breakable || IsPlatform(id))) continue;
            if (a.Gen.Protected(x, y, z) || TownZones.Deny(x, z) != null) continue;
            if (BlockUse.Protects(a, x, y, z) && !BlockUse.MayOpen(a, BlockUse.Anchor(a, x, y, z), BlockUse.Me, BlockUse.Admin)) continue;
            byte meta = a.GetMeta(x, y, z);
            if (!w.Change(x, y, z, 0)) continue; n++;
            if (d.IsFluid) continue;
            string item = d.Shape == "crop" ? "" : BuildLibrary.ItemOf(id, meta);
            if (item != "") m[item] = m.GetValueOrDefault(item) + 1;
        }
        if (n > 0) { Sfx.Play("hit", .5f); Game.Notify(); }
        return n;
    }

    /// <summary>Picks up an empty platform: the ground under it back as it was (the record, else the generated ground), the kit back to the pack. Null = done.</summary>
    public static string? PickUp(BlockArea a, Vector3I c)
    {
        var w = BlockWorld.I; if (w == null) return "No block world here";
        if (BlockFx.NoEdit() is { } no) return no;
        var s = Survey(a, c); if (s.unloaded) return "Part of the platform is not loaded: stand on it and try again";
        if (s.any > 0) return "Clear the platform first";
        var (sx, sz) = Extent(a, c); string key = RecKey(a, c);
        Records().TryGetValue(key, out var rec);
        byte[]? under = null; try { if (rec != null && rec.S >= sx && rec.S >= sz) under = Convert.FromBase64String(rec.Under); } catch { under = null; }
        var made = new Dictionary<long, BlockChunk>();
        for (int z = 0; z < sz; z++) for (int x = 0; x < sx; x++)
        {
            int px = c.X + x, pz = c.Z + z; if (!IsPlatform(a.Get(px, c.Y, pz))) continue;
            byte id = 0, meta = 0; bool known = false;
            // the placer's own record first (it also keeps blocks a player had set there); else the ground the world generator makes
            // there (a friend's platform, or a record that was lost), so picking it up never leaves a hole of air
            if (under != null && rec != null) { int i = (z * rec.S + x) * 2; if (i + 1 < under.Length && under[i] < rec.Pal.Count) { id = rec.Pal[under[i]] == "" ? (byte)0 : Blocks.Id(rec.Pal[under[i]]); meta = under[i + 1]; known = true; } }
            if (!known) (id, meta) = Generated(a, px, c.Y, pz, made);
            if (IsPlatform(id)) { id = 0; meta = 0; }
            w.Change(px, c.Y, pz, id, meta);
        }
        if (rec != null) { Records().Remove(key); SaveRecords(); }
        var m = Game.D.Mats; m[KitItem] = m.GetValueOrDefault(KitItem) + 1;
        Sfx.Play("click", .8f); Game.Notify();
        return null;
    }

    /// <summary>The block the world generator puts at a cell (before any player edit): its chunk made again from the area's generator
    /// (deterministic: same seed and structures on every machine), cached in made for the rest of the call.</summary>
    public static (byte id, byte meta) Generated(BlockArea a, int x, int y, int z, Dictionary<long, BlockChunk> made)
    {
        int cx = a.CFloor(x), cz = a.CFloor(z); long ck = BlockArea.CKey(cx, cz);
        if (!made.TryGetValue(ck, out var ch))
        {
            ch = new BlockChunk(cx, cz, a.S, a.Gen.MinY, a.Gen.MaxY);
            try { a.Gen.Fill(ch); } catch (Exception e) { GD.PushWarning("[PLATFORM] could not regenerate the ground: " + e.Message); }
            made[ck] = ch;
        }
        if (!ch.Has(y)) return (0, 0);
        int i = ch.Index(x - cx * a.S, y, z - cz * a.S); return (ch.Id[i], ch.Meta[i]);
    }

    // ---------------------------------------------------------------- the ground under each platform (user://platforms.json; without it the generated ground, Generated)
    public sealed class PlatRec { public int S; public List<string> Pal = new(); public string Under = ""; }
    static Dictionary<string, PlatRec>? _recs;
    static readonly JsonSerializerOptions Opt = new() { IncludeFields = true };
    static string RecFile => ProjectSettings.GlobalizePath("user://platforms.json");
    static string RecKey(BlockArea a, Vector3I c) => $"{Game.D.Name}|{PlacedItems.WorldTag}|{a.Key}|{c.X},{c.Y},{c.Z}";
    static Dictionary<string, PlatRec> Records()
    {
        if (_recs != null) return _recs;
        try { _recs = File.Exists(RecFile) ? JsonSerializer.Deserialize<Dictionary<string, PlatRec>>(File.ReadAllText(RecFile), Opt) : null; }
        catch (Exception e) { GD.PushWarning("[PLATFORM] platforms.json: " + e.Message); }
        return _recs ??= new();
    }
    static void SaveRecords() { try { File.WriteAllText(RecFile, JsonSerializer.Serialize(Records(), Opt)); } catch (Exception e) { GD.PushWarning("[PLATFORM] save: " + e.Message); } }
}

public partial class Player
{
    MeshInstance3D? _pGhost; StandardMaterial3D? _pGhostMat; MultiMeshInstance3D? _pBad; string _pKey = ""; float _pT; int _pBadN; string _pWhy = ""; bool _pHinted;

    void PlatformGhostHide()
    {
        if (_pGhost != null && IsInstanceValid(_pGhost)) _pGhost.Visible = false;
        if (_pBad != null && IsInstanceValid(_pBad)) _pBad.Visible = false;
    }

    /// <summary>Build mode with the Build Platform kit on the hotbar: the ghost slab and Heavy attack to set it (true = normal dig / place skipped).</summary>
    bool PlatformInput(float dt, bool captured)
    {
        if (_sel != BuildPlatform.KitKey || BuildLibrary.Placing != null) { PlatformGhostHide(); _pHinted = false; return false; }
        HideBlockFx();
        if (!_pHinted) { _pHinted = true; Ui.Note($"Build Platform: aim at the ground, {Inputs.KeyOf(Inputs.Heavy)} sets a {BuildPlatform.Size} x {BuildPlatform.Size} platform in front of you", UiTheme.Highlight); }
        if (BlockWorld.I?.Area is not { } a || AimNow() is not { } aim) { PlatformGhostHide(); return true; }
        int S = BuildPlatform.Size; var min = BuildPlatform.Plan(aim.b, aim.n, Rig?.Yaw ?? _modelYaw);
        _pT -= dt; string key = $"{min}";
        if (key != _pKey || _pT <= 0)
        {
            _pKey = key; _pT = .6f; var (bad, why, cells) = BuildPlatform.Check(a, min, S); _pBadN = bad; _pWhy = why;
            if (_pGhost == null || !IsInstanceValid(_pGhost))
            {
                _pGhostMat = new StandardMaterial3D { Transparency = BaseMaterial3D.TransparencyEnum.Alpha, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
                _pGhost = new MeshInstance3D { Mesh = new BoxMesh { Size = Vector3.One }, MaterialOverride = _pGhostMat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, TopLevel = true, Name = "PlatformGhost" }; AddChild(_pGhost);
                var bm = new StandardMaterial3D { Transparency = BaseMaterial3D.TransparencyEnum.Alpha, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(1f, .22f, .18f, .55f) };
                _pBad = new MultiMeshInstance3D { MaterialOverride = bm, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, TopLevel = true, Name = "PlatformGhostBad" }; AddChild(_pBad);
            }
            var size = new Vector3(S, 1, S);
            _pGhost.GlobalTransform = new Transform3D(Basis.Identity.Scaled(size * Blocks.Size + new Vector3(.04f, .04f, .04f)), Blocks.W(new Vector3(min.X, min.Y, min.Z) + size * .5f));
            _pGhostMat!.AlbedoColor = bad == 0 ? new Color(.45f, .8f, 1f, .32f) : new Color(1f, .5f, .35f, .28f);
            int show = Math.Min(cells.Count, 4096);
            var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = new BoxMesh { Size = Vector3.One * 1.04f * Blocks.Size }, InstanceCount = show };
            for (int i = 0; i < show; i++) mm.SetInstanceTransform(i, new Transform3D(Basis.Identity, Blocks.Centre(cells[i])));
            _pBad!.Multimesh = mm; _pBad.GlobalTransform = Transform3D.Identity;
        }
        _pGhost!.Visible = true; _pBad!.Visible = _pBadN > 0;
        if (Prompt == "") Prompt = _pBadN == 0 ? $"[{Inputs.KeyOf(Inputs.Heavy)}] Set the Build Platform ({S} x {S})" : $"Cannot set the platform here: {_pWhy}";
        if (captured && Input.IsActionJustPressed(Inputs.Heavy))
        {
            string? why = BuildPlatform.Place(a, min); _pKey = "";
            if (why != null) { Ui.Note(why, new Color(1, .6f, .5f)); Sfx.UiError(); }
            else { Ui.Note($"Platform set. Build on it, then press {Inputs.KeyOf(Inputs.Use)} on the yellow console (or any platform block) to save it as a blueprint", UiTheme.Highlight); _swingT = .28f; _swingSerial++; _barRefresh = 0; }
        }
        return true;
    }

    /// <summary>Interact on a platform block (PlayerBlocks.BlockUseInput): the platform menu. Null = not a platform block.</summary>
    bool? PlatformBlockUse(BlockArea a, Vector3I b, byte id)
    {
        if (!BuildPlatform.IsPlatform(id)) return null;
        if (BuildPlatform.FindConsole(a, b) is not { } c) { if (Prompt == "") Prompt = "A platform without its console"; return false; }
        if (Prompt == "") Prompt = $"[{Inputs.KeyOf(Inputs.Use)}] Build Platform: save as blueprint, clear, pick up";
        if (Input.IsActionJustPressed(Inputs.Use)) Ui.I?.OpenPlatform(c);
        return false;
    }
}

public partial class Ui
{
    static string _platName = ""; static bool _platClearArm;
    /// <summary>The menu of one build platform (its console cell): save the build as a blueprint, clear it, pick the platform up.</summary>
    public void OpenPlatform(Vector3I c)
    {
        var a = BlockWorld.I?.Area; if (a == null) return;
        if (!BuildPlatform.IsPlatform(a.Get(c.X, c.Y, c.Z))) { Note("The platform is gone", ErrRedP); return; }
        var v = Frame("platform", "Build Platform", new Vector2(720, 460), () => OpenPlatform(c));
        var (sx, sz) = BuildPlatform.Extent(a, c); var s = BuildPlatform.Survey(a, c);
        Row(v, $"{sx} x {sz} platform. Build on it with the normal block placing, then save what stands on it (up to {BuildPlatform.Height} blocks high) as a blueprint. Blueprints are placed from the Build Library ({BuildLibrary.KeyLib} in build mode): a ghost, quarter turns, the blocks paid from your pack.", Dim, 13);
        Row(v, s.unloaded ? "Part of the build is not loaded: stand on the platform." : s.any == 0 ? "Nothing stands on it yet." : s.keep == 0 ? "Only plants or fixed blocks stand on it (a blueprint keeps neither)." : $"On it: {s.keep} blocks, {s.mx.X - s.mn.X + 1} x {s.mx.Y - s.mn.Y + 1} x {s.mx.Z - s.mn.Z + 1}.", Parch, 15);
        Header("Save build as blueprint", v);
        var nameRow = new HBoxContainer(); nameRow.AddThemeConstantOverride("separation", 8); v.AddChild(nameRow);
        Lbl("Name", 14, Parch, nameRow);
        var name = new LineEdit { Text = _platName, PlaceholderText = "name of the blueprint", MaxLength = 40, CustomMinimumSize = new Vector2(280, 0) }; name.TextChanged += t => _platName = t; nameRow.AddChild(name);
        nameRow.AddChild(Btn("Save blueprint", () =>
        {
            string msg = BuildPlatform.Save(a, c, _platName.Trim(), out var d);
            if (d == null) { Note(msg, ErrRedP); Sfx.UiError(); return; }
            Note($"Saved the blueprint {d.Name}: {d.Cells.Count} blocks ({d.W} x {d.H} x {d.D})", UiTheme.Highlight); Sfx.UiConfirm(); OpenPlatform(c);
        }));
        Header("The platform", v);
        var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 8); v.AddChild(row);
        row.AddChild(Btn(_platClearArm ? "Really clear it? Click again" : "Clear the build", () =>
        {
            if (!_platClearArm) { _platClearArm = true; OpenPlatform(c); return; }
            _platClearArm = false; int n = BuildPlatform.Clear(a, c);
            Note(n > 0 ? $"Cleared {n} blocks (they are in your pack)" : "Nothing to clear", n > 0 ? UiTheme.Highlight : Dim); OpenPlatform(c);
        }, true));
        row.AddChild(Btn("Pick up the platform", () =>
        {
            _platClearArm = false;
            if (BuildPlatform.PickUp(a, c) is { } why) { Note(why, ErrRedP); Sfx.UiError(); return; }
            Note("Platform picked up: the Build Platform is back in your pack", UiTheme.Highlight); Close();
        }, true));
        row.AddChild(Btn("Build Library", () => { _platClearArm = false; OpenDesigns(); }, true));
        if (s.any > 0) CraftHint(v, "Pick up needs an empty platform: save the build first if you want it, then clear it.", 12);
    }
    static readonly Color ErrRedP = new(.95f, .5f, .45f);

    /// <summary>Crafting > Blocks: the Build Platform kit (data/blocks_build.json "recipes").</summary>
    void PlatformRecipes(List<CraftRec> recs)
    {
        if (BuildPlatform.Recipes is not { } rj) return; var d = Game.D;
        foreach (var p in rj.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.Object || !Blocks.Exists(p.Name)) continue;
            string outId = p.Name; int n = (int)JsonUtil.F(p.Value, "out", 1); var cost = new Dictionary<string, int>();
            if (p.Value.TryGetProperty("cost", out var cj)) foreach (var k in cj.EnumerateObject()) cost[Blocks.DropItem(k.Name)] = k.Value.GetInt32();
            if (cost.Count == 0) continue;
            string bn = Blocks.Def(Blocks.Id(outId)).Name, item = Blocks.Item(outId);
            recs.Add(new CraftRec
            {
                Group = "Building", Title = bn, Sub = $"A {BuildPlatform.Size} x {BuildPlatform.Size} base to build on and save as a blueprint. Choose it on the build hotbar. You have {d.Mats.GetValueOrDefault(item)}",
                Cost = cost, Out = n, Cube = Blocks.Tint(Blocks.Def(Blocks.Id(outId))), Col = Colors.White, Repeat = true,
                Do = () =>
                {
                    if (!CanPay(cost)) { Note("Not enough materials", new Color(1, .5f, .5f)); return false; }
                    Pay(cost); d.Mats[item] = d.Mats.GetValueOrDefault(item) + n;
                    Note($"Crafted {n} {bn}: choose it on the build-mode hotbar and set it down", UiTheme.Highlight); Sfx.Play("level"); Game.Notify(); return true;
                },
            });
        }
    }
}
