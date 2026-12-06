using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// The KayKit look for dungeons and raid lairs (docs/KAYKIT.md): wall pieces tiled along every wall run, pillars at the corners,
/// doorway arches where a corridor meets a room, floor tiles, mounted torches, banners and floor dressing, all from the KayKit
/// dungeon pack (assets/models/env/kk_dungeon). Per-theme piece lists live in data/dungeons.json themes.*.kaykit; the top-level
/// "kaykit": false (or a theme without a kaykit section) brings back the old procedural look.
/// Visual only: colliders, rooms, spawns and every gameplay random roll are unchanged (this uses its own random numbers).
/// Pieces are drawn as one MultiMesh per model per chunk of the floor, so a floor costs a few dozen draw calls and far chunks cull.
/// </summary>
public static class DungeonKit
{
    /// <summary>This floor is dressed with KayKit pieces.</summary>
    public static bool On;
    static JsonElement _th;
    /// <summary>Placement scale of structural pieces: a wall spans one dungeon cell.</summary>
    static float _s = 1f;
    /// <summary>Pack metres to dungeon metres (the pack's wall is 4 m wide; a cell is Dungeon.Tile).</summary>
    static float _k = 1f;
    static float _chunk = 40f, _tile = 4f;
    static Random _r = new(1);
    static readonly Dictionary<(Mesh mesh, int cx, int cz, bool shadow), List<Transform3D>> _inst = new();
    static readonly Dictionary<string, Kit.Piece?> _stripped = new();
    /// <summary>Wall faces right beside a doorway (its posts stand in front of them): no torches or banners there.</summary>
    static readonly HashSet<(int x, int z, int dx, int dz)> _noDeco = new();

    // ---------------------------------------------------------------- data
    static string Str(string k, string d) => JsonUtil.S(_th, k, d);
    static float Num(string k, float d) => JsonUtil.F(_th, k, d);
    static Vector3 Vec(string k, Vector3 d) => _th.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() >= 3 ? new Vector3(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle()) : d;
    /// <summary>A weighted pick from [[name, weight], ...] (or plain names, weight 1).</summary>
    static string Pick(string k, string d)
    {
        if (!_th.TryGetProperty(k, out var a) || a.ValueKind != JsonValueKind.Array || a.GetArrayLength() == 0) return d;
        float sum = 0; foreach (var e in a.EnumerateArray()) sum += W(e);
        float x = (float)_r.NextDouble() * sum;
        foreach (var e in a.EnumerateArray()) { float w = W(e); if (x < w) return N(e); x -= w; }
        return N(a[a.GetArrayLength() - 1]);
        static float W(JsonElement e) => e.ValueKind == JsonValueKind.Array && e.GetArrayLength() > 1 ? Math.Max(0f, e[1].GetSingle()) : 1f;
        static string N(JsonElement e) => e.ValueKind == JsonValueKind.Array ? e[0].GetString() ?? "" : e.GetString() ?? "";
    }
    static float Yaw(Vector3 n) => Mathf.Atan2(n.X, n.Z);   // KayKit pieces face +Z: turn +Z onto n
    static float Inset => Num("wallInset", .35f) * _k;      // how far a wall piece's face stands out into the room
    static float Half => .5f * _k;                           // half the depth of a wall piece

    /// <summary>Starts a floor: true when this theme has a kaykit section, the switch is on and the pack is present.</summary>
    public static bool Begin(JsonElement theme, JsonElement root, float tile, int seed)
    {
        On = false; _inst.Clear(); _noDeco.Clear(); _usable.Clear();
        if (Net.Dedicated) return false;   // the online server draws nothing
        if (root.TryGetProperty("kaykit", out var g) && g.ValueKind == JsonValueKind.False) return false;
        if (!theme.TryGetProperty("kaykit", out var kk) || kk.ValueKind != JsonValueKind.Object) return false;
        _th = kk;
        var wall = Kit.Get(Str("wallUpper", "kk_dungeon/wall")); if (wall == null || wall.Box.Size.X <= 0.01f) return false;
        _tile = tile; _s = tile / wall.Box.Size.X; _k = tile / 4f; _chunk = tile * Math.Max(2f, Num("chunkCells", 10f));
        _r = new Random(seed ^ 0x4b4b4b);
        return On = true;
    }

    // ---------------------------------------------------------------- placing
    static Transform3D T(Vector3 pos, float yaw, Vector3 scl) => new(new Basis(Vector3.Up, yaw) * Basis.FromScale(scl), pos);
    static void Add(Kit.Piece p, Transform3D t, bool shadow)
    {
        var key = (p.Mesh, Mathf.FloorToInt(t.Origin.X / _chunk), Mathf.FloorToInt(t.Origin.Z / _chunk), shadow);
        if (!_inst.TryGetValue(key, out var l)) _inst[key] = l = new List<Transform3D>();
        l.Add(t * p.Xf);
    }
    /// <summary>A structural piece at the walls' scale (scl multiplies it, per axis).</summary>
    static void Put(string name, Vector3 pos, float yaw, Vector3 scl, bool shadow = true)
    {
        var p = name.Contains('|') ? Stripped(name) : Kit.Get(name); if (p == null) return;
        Add(p, T(pos, yaw, scl * _s), shadow);
    }
    /// <summary>A prop at the kit's normal game scale (env.json folderScale) times scale.</summary>
    static void PutProp(string name, Vector3 pos, float yaw, float scale)
    {
        var p = Kit.Get(name); if (p == null) return;
        bool sh = Mathf.Max(p.Box.Size.X, Mathf.Max(p.Box.Size.Y, p.Box.Size.Z)) * scale > 1.8f;
        Add(p, T(pos, yaw, Vector3.One * scale), sh);
        Usable(name, p, pos, yaw, sh);
    }
    // ---- 2026-12-06: props you can use (DungeonProps.cs): barrels, crates, trunks, kegs, coins and shelves keep their MultiMesh look;
    // their instance is remembered so the prop node made in Flush can hide it (smashed, taken)
    static readonly List<(string kind, Vector3 pos, float yaw, (Mesh mesh, int cx, int cz, bool shadow) key, int idx)> _usable = new();
    static void Usable(string name, Kit.Piece p, Vector3 pos, float yaw, bool shadow)
    {
        if (DungeonProp.KindOfModel(name) is not { } kind) return;
        var t = T(pos, yaw, Vector3.One);
        var key = (p.Mesh, Mathf.FloorToInt(t.Origin.X / _chunk), Mathf.FloorToInt(t.Origin.Z / _chunk), shadow);
        if (_inst.TryGetValue(key, out var l)) _usable.Add((kind, pos, yaw, key, l.Count - 1));
    }

    /// <summary>
    /// "model|suffix": the model without its parts whose node name ends in suffix (the doorway without its closed door leaf, so the
    /// opening reads as the open passage it is). Shares the kit's material.
    /// </summary>
    static Kit.Piece? Stripped(string key)
    {
        if (_stripped.TryGetValue(key, out var c)) return c;
        var parts = key.Split('|'); string name = parts[0], drop = parts[1];
        var basePiece = Kit.Get(name); Kit.Piece? res = basePiece;
        var path = "res://assets/models/env/" + name + ".gltf";
        if (basePiece != null && drop != "" && basePiece.Mesh.GetSurfaceCount() > 0 && ResourceLoader.Exists(path) && GD.Load<PackedScene>(path)?.Instantiate() is Node root)
        {
            var mat = basePiece.Mesh.SurfaceGetMaterial(0); var st = new SurfaceTool(); int n = 0;
            void Walk(Node nd, Transform3D t)
            {
                foreach (var ch in nd.GetChildren())
                {
                    var ct = ch is Node3D c3 ? t * c3.Transform : t;
                    if (ch.Name.ToString().EndsWith(drop)) continue;
                    if (ch is MeshInstance3D mi && mi.Mesh != null) for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++) { st.AppendFrom(mi.Mesh, s, ct); n++; }
                    Walk(ch, ct);
                }
            }
            Walk(root, Transform3D.Identity); root.Free();
            if (n > 0)
            {
                st.SetMaterial(mat); var am = st.Commit();
                float f = basePiece.Box.Size.X / Mathf.Max(.01f, am.GetAabb().Size.X);   // the folder scale (env.json folderScale), from the full model's width
                var xf = new Transform3D(Basis.Identity.Scaled(Vector3.One * f), Vector3.Zero);
                res = new Kit.Piece { Mesh = am, Xf = xf, Box = xf * am.GetAabb() };
            }
        }
        _stripped[key] = res; return res;
    }

    // ---------------------------------------------------------------- the structure
    /// <summary>Floors, walls, corner pillars and doorways of a floor (grid = floor cells; lava cells get no tile).</summary>
    public static void Build(bool[] grid, bool[]? lava, IList<Dungeon.Room> rooms, int gw, int gh, float wallH)
    {
        if (!On) return;
        float tile = _tile;
        bool Fl(int x, int z) => x >= 0 && z >= 0 && x < gw && z < gh && grid[z * gw + x];
        bool Lava(int x, int z) => lava != null && x >= 0 && z >= 0 && x < gw && z < gh && lava[z * gw + x];
        int wr = (int)Num("wallRows", 0); float rowH = wr > 0 ? wallH / wr : 4f * _k; int rows = wr > 0 ? wr : Mathf.CeilToInt(wallH / rowH - .01f);
        float ys = rowH / (4f * _k); string upper = Str("wallUpper", "kk_dungeon/wall");

        // ---- floor tiles (a raid lair lays bigger ones: floorSpan cells each)
        int span = Math.Max(1, (int)Num("floorSpan", 1)); var used = new bool[gw * gh]; float fy = Num("floorY", 0f) * _k, small = Num("smallChance", 0f);
        float Turn() => _r.Next(4) * Mathf.Pi / 2;
        for (int z = 0; z < gh; z++) for (int x = 0; x < gw; x++)
        {
            if (!Fl(x, z) || used[z * gw + x] || Lava(x, z)) continue;
            if (!Dungeon.TileFlat(x, z, out float ty)) continue;   // stairs, ledge ends, pits' steps, chasms, water: the blocks show (DungeonShape.cs)
            if (span > 1 && x % span == 0 && z % span == 0)
            {
                bool all = true;
                for (int dz = 0; dz < span && all; dz++) for (int dx = 0; dx < span && all; dx++) all = Fl(x + dx, z + dz) && !Lava(x + dx, z + dz) && !used[(z + dz) * gw + x + dx];
                if (all)
                {
                    for (int dz = 0; dz < span; dz++) for (int dx = 0; dx < span; dx++) used[(z + dz) * gw + x + dx] = true;
                    Put(Pick("floors", "kk_dungeon/floor_tile_large"), new Vector3((x + span / 2f) * tile, fy, (z + span / 2f) * tile), Turn(), Vector3.One * span, false);
                    continue;
                }
            }
            used[z * gw + x] = true;
            if (small > 0 && _r.NextDouble() < small && _th.TryGetProperty("floorSmall", out _))
                foreach (var (qx, qz) in new[] { (.25f, .25f), (.75f, .25f), (.25f, .75f), (.75f, .75f) })
                    Put(Pick("floorSmall", "kk_dungeon/floor_tile_small"), new Vector3((x + qx) * tile, fy + ty, (z + qz) * tile), Turn(), Vector3.One, false);
            else Put(Pick("floors", "kk_dungeon/floor_tile_large"), new Vector3((x + .5f) * tile, fy + ty, (z + .5f) * tile), Turn(), Vector3.One, false);
        }

        // ---- doorways: a single-cell corridor opening in a room's side gets an arch (its closed door left out)
        var doorEdges = new HashSet<(int, int)>();
        string door = Str("door", ""); float ds = Num("doorScale", 2f);
        if (door != "")
            foreach (var r in rooms)
            {
                var sides = new List<(int cx, int cz, int nx, int nz)>();
                for (int x = r.X; x < r.X + r.W; x++) { sides.Add((x, r.Z - 1, 0, 1)); sides.Add((x, r.Z + r.H, 0, -1)); }
                for (int z = r.Z; z < r.Z + r.H; z++) { sides.Add((r.X - 1, z, 1, 0)); sides.Add((r.X + r.W, z, -1, 0)); }
                foreach (var (cx, cz, nx, nz) in sides)
                {
                    int tx = -nz, tz = nx;   // along the side
                    if (!Fl(cx, cz) || Fl(cx + tx, cz + tz) || Fl(cx - tx, cz - tz) || !Fl(cx + nx, cz + nz)) continue;   // (a shaped room's cut corner: no arch into the rock)
                    var n = new Vector3(nx, 0, nz); float yaw = Yaw(n);
                    var (dLo, dTop) = Dungeon.EdgeSpan(cx + nx, cz + nz, nx, nz);   // the room's floor and ceiling at the opening
                    var bc = new Vector3((cx + .5f + nx * .5f) * tile, dLo, (cz + .5f + nz * .5f) * tile);
                    var at = bc + n * (Inset + .05f * _k - Half);
                    Put(door + "|" + Str("doorDrop", "_door"), at, yaw, new Vector3(ds, ds, 1f));
                    for (float y = 4f * _k * ds; y < dTop - dLo; y += rowH) Put(upper, at + Vector3.Up * y, yaw, new Vector3(ds, ys, 1f));   // a tall vault: wall over the arch
                    _noDeco.Add((cx + tx, cz + tz, nx, nz)); _noDeco.Add((cx - tx, cz - tz, nx, nz));
                    var v = bc / tile;
                    doorEdges.Add((Mathf.RoundToInt(v.X + tx * .5f), Mathf.RoundToInt(v.Z + tz * .5f))); doorEdges.Add((Mathf.RoundToInt(v.X - tx * .5f), Mathf.RoundToInt(v.Z - tz * .5f)));
                }
            }

        // ---- walls: one piece per wall face (stacked rows up to the vault), a pillar wherever a straight run ends
        var corners = new Dictionary<(int, int), (float lo, float top)>();
        for (int z = 0; z < gh; z++) for (int x = 0; x < gw; x++)
        {
            if (Fl(x, z)) continue;
            foreach (var (dx, dz) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                if (!Fl(x + dx, z + dz)) continue;
                var n = new Vector3(dx, 0, dz); float yaw = Yaw(n);
                var (lo, top) = Dungeon.EdgeSpan(x + dx, z + dz, dx, dz);   // shaped floors: from the floor in front up to its ceiling (flat floors: 0 to the wall height)
                int rws = Math.Max(1, Mathf.CeilToInt((top - lo) / rowH - .01f));
                var bc = new Vector3((x + .5f + dx * .5f) * tile, lo, (z + .5f + dz * .5f) * tile);
                var at = bc + n * (Inset - Half);
                bool plain = _noDeco.Contains((x, z, dx, dz));
                for (int row = 0; row < rws; row++)
                    Put(row == 0 && !plain ? Pick("walls", upper) : upper, at + Vector3.Up * (row * rowH), yaw, new Vector3(1f, ys, 1f));
                foreach (int sg in new[] { 1, -1 })
                {
                    int tx = -dz * sg, tz = dx * sg;
                    if (!Fl(x + tx, z + tz) && Fl(x + tx + dx, z + tz + dz)) continue;   // the run goes on straight
                    var v = bc / tile; var key = (Mathf.RoundToInt(v.X + tx * .5f), Mathf.RoundToInt(v.Z + tz * .5f));
                    if (doorEdges.Contains(key)) continue;
                    corners[key] = corners.TryGetValue(key, out var c0) ? (Mathf.Min(c0.lo, lo), Mathf.Max(c0.top, top)) : (lo, top);
                }
            }
        }
        string pillar = Str("pillar", ""); float cs = Num("cornerScale", .7f);
        if (pillar != "")
            foreach (var ((vx, vz), (lo, top)) in corners)
            {
                int rws = Math.Max(1, Mathf.CeilToInt((top - lo) / rowH - .01f));
                for (int row = 0; row < rws; row++) Put(pillar, new Vector3(vx * tile, lo + row * rowH, vz * tile), 0f, new Vector3(cs, ys, cs));
            }
    }

    /// <summary>A free-standing room pillar (its collider stays the old cylinder): stacked to the vault.</summary>
    public static bool RoomPillar(Vector3 pos, float wallH)
    {
        string m = Str("roomPillar", ""); if (!On || m == "") return false;
        int wr = (int)Num("wallRows", 0); float rowH = wr > 0 ? wallH / wr : 4f * _k; float ys = rowH / (4f * _k), sc = Num("roomPillarScale", .9f);
        for (float y = 0; y < wallH; y += rowH) Put(m, pos + Vector3.Up * y, 0f, new Vector3(sc, ys, sc));
        return true;
    }
    /// <summary>A model stretched to fill a box of this size standing on pos (the room braziers keep their box colliders).</summary>
    public static bool Fit(string key, Vector3 pos, Vector3 size)
    {
        string m = Str(key, ""); if (!On || m == "") return false;
        var p = Kit.Get(m); if (p == null) return false;
        var sc = new Vector3(size.X / Mathf.Max(.01f, p.Box.Size.X), size.Y / Mathf.Max(.01f, p.Box.Size.Y), size.Z / Mathf.Max(.01f, p.Box.Size.Z));
        Add(p, T(pos - Vector3.Up * p.Box.Position.Y * sc.Y, 0f, sc), true);
        return true;
    }

    // ---------------------------------------------------------------- dressing (Dungeon.Dress)
    /// <summary>A wall face beside a doorway (no dressing there).</summary>
    public static bool NoDecoAt(Vector3 faceP, Vector3 n) => _noDeco.Contains((Mathf.FloorToInt(faceP.X / _tile - n.X * .5f), Mathf.FloorToInt(faceP.Z / _tile - n.Z * .5f), (int)n.X, (int)n.Z));
    /// <summary>A mounted torch on a wall face; returns where its flame burns (the Torch light and fire go there).</summary>
    public static Vector3 Torch(Vector3 faceP, Vector3 n)
    {
        float yaw = Yaw(n); var at = faceP + n * Inset + Vector3.Up * Num("torchY", 2.2f) * _k;
        Put(Str("torch", "kk_dungeon/torch_mounted"), at, yaw, Vector3.One, false);
        return at + new Basis(Vector3.Up, yaw) * (Vec("flame", new Vector3(0, .6f, .32f)) * _k);
    }
    public static bool HasWallDeco => On && _th.TryGetProperty("wallDeco", out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() > 0;
    /// <summary>
    /// A banner, shield or shelf on a wall face: wallDeco entries are [model, height, mount], mount "wall" = placed like a wall piece
    /// (banners and shelves are modelled to hang on one), "face" = on the wall's face at height (pack metres).
    /// </summary>
    public static void WallDeco(Vector3 faceP, Vector3 n, int h)
    {
        if (!HasWallDeco) return; var a = _th.GetProperty("wallDeco"); var e = a[(h / 7) % a.GetArrayLength()];
        if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() == 0) return;
        string m = e[0].GetString() ?? ""; float y = e.GetArrayLength() > 1 ? e[1].GetSingle() * _k : 0f; bool face = e.GetArrayLength() > 2 && e[2].GetString() == "face";
        Put(m, faceP + n * (face ? Inset : Inset - Half) + Vector3.Up * y, Yaw(n), Vector3.One, false);
    }
    /// <summary>
    /// A floor clutter kind (bones, rubble, coffin...) as KayKit props: themes.*.kaykit.props.kind = a list of groups, each a list of
    /// [model, scale]. False when the kind has no KayKit version (it keeps its old look, e.g. mushrooms, crystals, the breakable urns).
    /// </summary>
    public static bool Prop(string kind, Vector3 p, float yaw)
    {
        if (!On || !_th.TryGetProperty("props", out var ps) || !ps.TryGetProperty(kind, out var groups) || groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0) return false;
        Group(groups[_r.Next(groups.GetArrayLength())], p, yaw, Vector3.Zero);
        return true;
    }
    /// <summary>One group: the first model at p, the rest spread round it (along tangent, if given; otherwise scattered).</summary>
    static void Group(JsonElement g, Vector3 p, float yaw, Vector3 tangent)
    {
        if (g.ValueKind != JsonValueKind.Array) return; int i = 0;
        foreach (var e in g.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() == 0) continue;
            string m = e[0].GetString() ?? ""; float sc = e.GetArrayLength() > 1 ? e[1].GetSingle() : 1f;
            var off = i == 0 ? Vector3.Zero : tangent != Vector3.Zero ? tangent * (i * 1.1f * (i % 2 == 0 ? 1 : -1)) + new Vector3((float)_r.NextDouble() - .5f, 0, (float)_r.NextDouble() - .5f) * .3f
                                                                        : new Vector3((float)_r.NextDouble() * 1.6f - .8f, 0, (float)_r.NextDouble() * 1.6f - .8f);
            PutProp(m, p + off, yaw + ((float)_r.NextDouble() - .5f) * .8f, sc); i++;
        }
    }
    /// <summary>Barrels, boxes, candles and the like set against a room's walls (roomDeco groups, roomDecoCount per room), never in front of an opening.</summary>
    public static void RoomDeco(Dungeon.Room r)
    {
        if (!On || !_th.TryGetProperty("roomDeco", out var groups) || groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0) return;
        int n = (int)Num("roomDecoCount", 3); float gap = Inset + Num("roomDecoGap", .9f);
        for (int i = 0, t = 0; i < n && t < n * 6; t++)
        {
            int side = _r.Next(4); float u = .15f + (float)_r.NextDouble() * .7f;
            // the wall cell behind the spot, and the normal into the room
            (int wx, int wz, Vector3 nn) = side switch
            {
                0 => (r.X + (int)(u * r.W), r.Z - 1, new Vector3(0, 0, 1)),
                1 => (r.X + (int)(u * r.W), r.Z + r.H, new Vector3(0, 0, -1)),
                2 => (r.X - 1, r.Z + (int)(u * r.H), new Vector3(1, 0, 0)),
                _ => (r.X + r.W, r.Z + (int)(u * r.H), new Vector3(-1, 0, 0)),
            };
            if (Dungeon.Floor(wx, wz) || Dungeon.Floor(wx - (int)nn.Z, wz + (int)nn.X) || Dungeon.Floor(wx + (int)nn.Z, wz - (int)nn.X)) continue;   // an opening: keep it clear
            if (!Dungeon.TilePlain(wx + (int)nn.X, wz + (int)nn.Z)) continue;   // a shaped room: a cut corner, a ledge, stairs or water in front
            var bc = new Vector3((wx + .5f + nn.X * .5f) * _tile, Dungeon.EdgeSpan(wx + (int)nn.X, wz + (int)nn.Z, (int)nn.X, (int)nn.Z).lo, (wz + .5f + nn.Z * .5f) * _tile);
            Group(groups[_r.Next(groups.GetArrayLength())], bc + nn * gap, Yaw(nn), new Vector3(-nn.Z, 0, nn.X)); i++;
        }
    }

    /// <summary>Draws everything placed on this floor: one MultiMesh per model per chunk.</summary>
    public static void Flush(Node3D root)
    {
        if (!On || _inst.Count == 0) return;
        var holder = new Node3D { Name = "KayKit" }; root.AddChild(holder);
        var made = _usable.Count > 0 ? new Dictionary<(Mesh, int, int, bool), MultiMesh>() : null;
        foreach (var (k, l) in _inst)
        {
            var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = k.mesh, InstanceCount = l.Count };
            for (int i = 0; i < l.Count; i++) mm.SetInstanceTransform(i, l[i]);
            holder.AddChild(new MultiMeshInstance3D { Multimesh = mm, CastShadow = k.shadow ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off });
            if (made != null) made[k] = mm;
        }
        if (made != null) foreach (var u in _usable) if (made.TryGetValue(u.key, out var mm)) DungeonProp.FromKit(root, u.kind, u.pos, u.yaw, mm, u.idx);
        _usable.Clear();
        _inst.Clear();
    }
}
