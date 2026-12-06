using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>Procedural dungeons: three themes, descending depth, boss in the farthest room. Raid lairs (DungeonLair.cs) reuse the same instances.</summary>
public static partial class Dungeon
{
    public static bool Active;
    public static string Key = ""; public static int Depth = 1;
    public static Node3D? Root; static Enemy? _boss; static int _bossRoom; static List<Room> _rooms = new(); static float _baseLvl; static Vector3 _ret;
    static JsonDocument? _doc;
    /// <summary>Grid size in cells. A raid lair has a finer, larger grid: a kilometre-wide boss room behind modest halls.</summary>
    /// (An ordinary floor's square side comes from Generate: 40, or the smaller vertical floor's, DungeonShape.cs GridFor.)
    public static int GW => InLair ? 150 : _gn;
    public static int GH => InLair ? 190 : _gn;
    static int _gn = 40;
    /// <summary>Metres per grid cell (4 in dungeons, 8 in a raid lair).</summary>
    public static float Tile => InLair ? 8f : 4f;
    /// <summary>Wall height: a raid lair has a vault high enough for a giant boss who flies.</summary>
    public static float WallH => InLair ? 44f : 6f;
    static bool InLair => Active && IsLair(Key);
    public static readonly Vector3 Origin = new Vector3(3000, 0, 3000);
    /// <summary>A room's cells (X, Z, W x H) and centre. Ordinary floors (DungeonShape.cs) add: Kind 0 main, 1 side room, 2 secret room,
    /// 3 alcove; Shape rect / L / cross / circle (Corner = which corner an L loses); Lv = its level; Ceil = extra vault (blocks);
    /// Feat = its feature (ledge, pit, chasm, dais, channel) over cells FX, FZ, FW x FH, with FDir / FS the stair's way or side.
    /// Vertical floors: Base = its floor (blocks above y 0, its layer's), Atrium = a well open up to the top layer (flat high ceiling).</summary>
    public class Room { public int X, Z, W, H, Cx, Cz; public int Kind, Lv, Ceil, Corner, FX, FZ, FW, FH, FDir, FS, Base; public bool Atrium; public string Shape = "rect", Feat = ""; }

    // ---- the floor map: uncovered as you explore (the minimap and the map screen draw it)
    static bool[] _grid = new bool[0], _seen = new bool[0];
    static readonly List<(Vector3 pos, bool down)> _pads = new(); static readonly HashSet<Room> _roomsSeen = new();
    static bool In(int x, int z) => x >= 0 && z >= 0 && x < GW && z < GH && _grid.Length == GW * GH;
    public static bool Floor(int x, int z) => In(x, z) && _grid[z * GW + x];
    public static bool Seen(int x, int z) => In(x, z) && _seen[z * GW + x];
    /// <summary>A wall cell worth drawing: solid rock next to floor.</summary>
    public static bool Wall(int x, int z) { if (!In(x, z) || _grid[z * GW + x]) return false; for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++) if (Floor(x + dx, z + dz)) return true; return false; }
    /// <summary>World X/Z of a cell's centre.</summary>
    public static Vector2 CellCentre(int x, int z) => new(Origin.X + (x + .5f) * Tile, Origin.Z + (z + .5f) * Tile);
    /// <summary>The exit and (after the boss) descend pads, in world space.</summary>
    public static IReadOnlyList<(Vector3 pos, bool down)> Pads => _pads;
    /// <summary>Uncovers the cells around a position: the whole room you stand in (with its walls), or a short reach down a corridor.</summary>
    public static void Reveal(Vector3 pos)
    {
        if (!Active || _seen.Length != GW * GH) return;
        int cx = Mathf.FloorToInt((pos.X - Origin.X) / Tile), cz = Mathf.FloorToInt((pos.Z - Origin.Z) / Tile);
        void See(int x, int z) { if (In(x, z)) _seen[z * GW + x] = true; }
        foreach (var r in _rooms)
            if (!_roomsSeen.Contains(r) && cx >= r.X - 1 && cx <= r.X + r.W && cz >= r.Z - 1 && cz <= r.Z + r.H)
            {
                _roomsSeen.Add(r);   // once per room (the lair's boss room is 17,000 cells)
                for (int z = r.Z - 1; z <= r.Z + r.H; z++) for (int x = r.X - 1; x <= r.X + r.W; x++) See(x, z);
            }
        for (int dz = -2; dz <= 2; dz++) for (int dx = -2; dx <= 2; dx++) if (dx * dx + dz * dz <= 5) See(cx + dx, cz + dz);
    }

    static float DL(string k, float d)
    {
        _doc ??= JsonUtil.Load("res://data/dungeons.json");
        return _doc.RootElement.TryGetProperty("light", out var l) && l.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : d;
    }
    static JsonElement Theme(string key)
    {
        _doc ??= JsonUtil.Load("res://data/dungeons.json");
        return _doc.RootElement.GetProperty("themes").GetProperty(key);
    }

    // ---- party dungeons: everyone in a party shares one instance. Same seed and level on every machine build the same rooms and
    // monsters; the "owner" (whoever opened that floor, or the next member inside if they leave) runs the monsters, the others mirror them.
    public static int Inst, Seed; public static long Owner;
    public static readonly List<Enemy?> NetList = new();   // this floor's monsters in spawn order (same order on every machine)
    public static bool Shared => Active && Inst != 0 && Net.Active;
    public static bool IsOwner => Shared && Owner == Net.MyId;
    static int _forceLvl;

    /// <summary>A dungeon door or the descend pad. In a party the host hands out the party's shared instance; solo it is private.</summary>
    public static void Enter(string key, int depth)
    {
        if (Net.Active && Net.I!.MyParty is { } pt && pt.Members.Count >= 2) { Net.I.DunRequest(key, depth, Active); return; }
        Go(key, depth, 0, 0, 0, 0);
    }
    /// <summary>Joins (or opens) the party's instance: the seed and monster level come from the host.</summary>
    public static void EnterShared(string key, int depth, int seed, int lvl, long owner, int inst) => Go(key, depth, seed, lvl, owner, inst);

    /// <summary>The member running the monsters left: the new owner's mirrored monsters come to life where they stand.</summary>
    public static void SetOwner(int seed, long owner)
    {
        if (!Active || seed != Seed) return; Owner = owner; bool me = owner == Net.MyId;
        foreach (var e in NetList) if (e != null && GodotObject.IsInstanceValid(e)) e.Puppet = !me;
        if (me) Ui.Note("You now lead the dungeon's monsters (your friend left)", Ui.Dim);
    }
    /// <summary>The connection ended while inside a party dungeon: keep playing it alone (our copies of the monsters come to life).</summary>
    public static void Detach()
    {
        if (Inst == 0) return; Inst = 0; Owner = 0;
        foreach (var e in NetList) if (e != null && GodotObject.IsInstanceValid(e)) e.Puppet = false;
    }
    /// <summary>Owner: a boss called adds; give them the next index so everyone's copy matches.</summary>
    public static void Register(Enemy e)
    {
        if (!IsOwner) return; e.NetIdx = NetList.Count; NetList.Add(e);
        Net.I?.DunSpawn(e.NetIdx, e.Type, e.Level, e.GlobalPosition);
    }
    /// <summary>Member: the owner's boss called adds; make our mirrored copy.</summary>
    public static void SpawnPuppet(int idx, string type, int lvl, Vector3 pos)
    {
        if (Root == null || !GodotObject.IsInstanceValid(Root)) return;
        var e = new Enemy { Type = type, Level = lvl, Summoned = true, FromDungeon = true, NoLeash = true, AnyRealm = true, Puppet = true, NetIdx = idx };
        Root.AddChild(e); e.GlobalPosition = pos;
        while (NetList.Count <= idx) NetList.Add(null); NetList[idx] = e;
    }

    static void Go(string key, int depth, int seed, int lvl, long owner, int inst)
    {
        var w = World.I; if (w == null || Player.Instance == null) return;
        var poi = World.GetPoi(key);
        var th0 = Theme(key); string thName = th0.GetProperty("name").GetString() ?? (IsLair(key) ? "Lair" : "Dungeon");
        // the loading screen in place of the old black flash: up (and drawn) before the floor is generated, lifted when its blocks are in
        LoadScreen.Cut(thName, IsLair(key) ? "a raid boss waits within" : "depth " + depth, IsLair(key) ? "Waking the dead" : Active ? "Descending" : "Laying the stones");
        if (!Active) { if (!Net.Active) World.ForceRealm(0); if (Player.Instance.Mounted) Player.Instance.ToggleMount(true); if (IsLair(key)) _ret = LairReturn(key); else if (poi != null) { var dir = new Vector2(-poi.Door.X, -poi.Door.Z).Normalized(); _ret = World.OnGround(poi.Door.X + dir.X * 7f, poi.Door.Z + dir.Y * 7f, 0.6f); } else _ret = new Vector3(0, 3, 9); }
        else Teardown();
        Key = key; Depth = depth; Active = true;
        Inst = inst; Owner = owner; _forceLvl = lvl; Seed = seed != 0 ? seed : (int)(GD.Randi() & 0x3fffffff) + 1;
        if (IsLair(key)) { Enemy.ShadeMat(); LoadScreen.SetProgress(.05f, "Gathering the shades"); LoadScreen.Draw(); }   // the shared shade overlay made up front, on the loading screen
        Generate(key, depth, poi?.Lvl ?? 3);
        if (inst != 0) Ui.Note(owner == Net.MyId ? "Party dungeon: your party can follow you in through any dungeon door" : $"You joined your party's dungeon (monster level {lvl})", Ui.Gold);
        w.SetOverworldActive(false);
        var th = Theme(key);
        w.SetDungeonLook(true, JsonUtil.Hex(th.GetProperty("torch").GetInt32()).Darkened(0.55f).Lerp(new Color(.35f, .38f, .45f), .35f));
        float sx0 = (_rooms[0].Cx + .5f) * Tile, sz0 = (_rooms[0].Cz + .5f) * Tile + 3f;
        var start = Origin + new Vector3(sx0, GroundY(sx0, sz0) + 1f, sz0);
        Player.Instance.Teleport(start, 0f);
        int tier = Progression.Tier(depth);
        if (IsLair(key)) { LoadScreen.Lift(() => Ui.Banner(thName, "a raid boss waits within"), .6f, 6f); Game.Save(); return; }
        LoadScreen.Lift(() =>
        {   // the banner and notes once the screen lifts (under it they would be lost)
            Ui.Banner(thName, "depth " + depth + (tier > 0 ? $"  -  tier {tier + 1}" : ""));
            if (tier > 0 && (depth - 1) % 5 == 0) Ui.Note($"Tier {tier + 1}: the monsters here are far stronger, and so is their loot", new Color(1f, .5f, .35f));
            if (LootTables.SetMinDepth(key) is int sd && depth >= sd) Ui.Note($"Set gear of {LootTables.SetName(key)} can drop on this floor", LootTables.SetColor(key));
        }, .6f, 6f);
        Game.D.Deepest = Math.Max(Game.D.Deepest, depth - 1);
        Game.Save();
    }

    public static void Leave(bool died)
    {
        if (!Active) return;
        LoadScreen.Cut(World.GetPoi(Key)?.Name ?? "The Overworld", died ? "dragged back to the surface" : "back to the surface", "Raising the land");
        Teardown(); Active = false; Inst = 0; Owner = 0;
        BlockWorld.I?.UseOverworld();   // back to the overworld's blocks (the floor's changes are kept with the hero)
        var w = World.I; w?.SetDungeonLook(false); w?.SetOverworldActive(true);
        if (Net.Active && World.Realm != Net.I!.Realm) World.ForceRealm(Net.I.Realm);   // the lobby may have shifted while we were below
        if (Player.Instance != null) { if (died) Player.Instance.Revive(_ret); else Player.Instance.Teleport(_ret, 0f); }
        LoadScreen.Lift(() => { if (!died) { Ui.Flash(Colors.White); Ui.Note("You emerge into daylight", new Color(.8f, .75f, .65f)); } }, .6f, 8f);   // the overworld blocks restream around the door first
        Game.Save();
    }

    static void Teardown()
    {
        if (Root != null && GodotObject.IsInstanceValid(Root)) Root.QueueFree();
        Root = null; _boss = null; Enemy.CurrentBoss = null; NetList.Clear();
        foreach (var n in Game.Root!.GetTree().GetNodesInGroup("projectiles")) n.QueueFree();
        // the floor's decor, monsters and shades go with Root; the kept (pooled) monster bodies and the shared-material cache of the area
        // left go too (also without a loading screen: bots); the loading screen collects the garbage before it lifts (LoadScreen.LiftLoop)
        Enemy.PoolFlush(); MatCache.Clear();
    }

    static Func<int, int, int> Rng(int seed) { var r = new Random(seed); return (a, b) => r.Next(a, b + 1); }

    static void Generate(string key, int depth, int poiLvl)
    {
        var th = Theme(key); int seed = Seed;   // shared floors use the host's seed so every machine builds the same rooms
        var ri = Rng(seed); var rf = new Random(seed + 1); float rnd() => (float)rf.NextDouble();
        // the block world: floors, walls and ceiling as blocks of the theme (data/dungeons.json "blocks"); a raid lair keeps its built halls
        bool blocks = BlockWorld.Enabled && !IsLair(key) && th.TryGetProperty("blocks", out var bt) && bt.ValueKind == JsonValueKind.Object;
        _gn = GridFor(blocks);   // a vertical floor is a smaller square (DungeonShape.cs)
        var grid = new bool[GW * GH]; _rooms = new(); _shaped = false; _ways.Clear();
        int bi;
        // an ordinary floor: shaped rooms, loops, side rooms, alcoves; on blocks also levels, stairs, vaults and features (DungeonShape.cs)
        if (!IsLair(key)) bi = Layout(th, ri, rnd, grid, blocks, seed);
        else
        {
            LairRooms();   // a raid lair: an entry hall and one great chamber (DungeonLair.cs)
            if (_rooms.Count < 3) { _rooms.Clear(); _rooms.Add(new Room { X = 3, Z = 3, W = 7, H = 7, Cx = 6, Cz = 6 }); _rooms.Add(new Room { X = 20, Z = 5, W = 7, H = 7, Cx = 23, Cz = 8 }); _rooms.Add(new Room { X = 20, Z = 24, W = 8, H = 8, Cx = 24, Cz = 28 }); }
            foreach (var r in _rooms) for (int z = r.Z; z < r.Z + r.H; z++) for (int x = r.X; x < r.X + r.W; x++) grid[z * GW + x] = true;
            void Carve(int x, int z) { if (x >= 1 && z >= 1 && x < GW - 1 && z < GH - 1) grid[z * GW + x] = true; }
            for (int i = 1; i < _rooms.Count; i++)
            {
                var a = _rooms[i - 1]; var b = _rooms[i]; int x = a.Cx, z = a.Cz;
                while (x != b.Cx) { Carve(x, z); x += Math.Sign(b.Cx - x); }
                while (z != b.Cz) { Carve(x, z); z += Math.Sign(b.Cz - z); }
                Carve(x, z);
            }
            bi = 0; float bd = -1; for (int i = 0; i < _rooms.Count; i++) { float d = new Vector2(_rooms[i].Cx - _rooms[0].Cx, _rooms[i].Cz - _rooms[0].Cz).Length(); if (d > bd) { bd = d; bi = i; } }
        }
        _bossRoom = bi;
        _grid = grid; _seen = new bool[GW * GH]; _pads.Clear(); _roomsSeen.Clear();   // a new floor starts unexplored

        Root = new Node3D { Name = "Dungeon", Position = Origin }; Game.Root!.AddChild(Root);
        bool kk = DungeonKit.Begin(th, _doc!.RootElement, Tile, seed);   // the KayKit look (DungeonKit.cs, data/dungeons.json themes.*.kaykit): visual only
        var cF = JsonUtil.Hex(th.GetProperty("floor").GetInt32()); var cW = JsonUtil.Hex(th.GetProperty("wall").GetInt32());
        // textured surfaces (scripts/Gfx.cs): per-instance colour multiplies a procedural stone/rock/cobble texture with a normal map
        string S(string k, string d) => th.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? d : d;
        StandardMaterial3D TexMat(string kind, float tile, float bump) => Gfx.Tex(new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = .95f }, kind, tile, true, bump);
        var mat = TexMat(S("floorTex", "cobble"), JsonUtil.F(th, "floorTile", 3.5f), 1.5f);
        var wallMat = TexMat(S("wallTex", "stone"), JsonUtil.F(th, "wallTile", 3.2f), 1.6f);
        var ceilMat = TexMat(S("ceilTex", "rock"), 4f, 1.2f);
        var floors = new List<(int, int)>(); var walls = new List<(int, int)>();
        for (int z = 0; z < GH; z++) for (int x = 0; x < GW; x++)
        {
            if (grid[z * GW + x]) { floors.Add((x, z)); continue; }
            bool adj = false; for (int dz = -1; dz <= 1 && !adj; dz++) for (int dx = -1; dx <= 1; dx++) { int nx = x + dx, nz = z + dz; if (nx >= 0 && nz >= 0 && nx < GW && nz < GH && grid[nz * GW + nx]) { adj = true; break; } }
            if (adj) walls.Add((x, z));
        }
        bool[]? lava = null;
        if (blocks)
        {
            var bt2 = th.GetProperty("blocks"); string B(string k, string d) => JsonUtil.S(bt2, k, d);
            if (_lavaT.Length == GW * GH) lava = _lavaT;   // Ashen Depths: lava pools in room corners (DungeonShape.cs Kinds)
            var gen = new ShapeGen(grid, B("floor", "cobblestone"), B("wall", "stone"), B("ceiling", "dark_stone"), B("bridge", "stone_bricks"));
            BlockWorld.I!.UseDungeon(new BlockArea($"dun2:{key}:{depth}:{seed}", gen));   // (dun2: the shaped floors; saved changes of old flat floors do not apply)
        }
        else BlockWorld.I?.UseNone();
        // KayKit: tiles over the floor, wall pieces in front of the wall faces (the blocks, or the old boxes, stay behind them as the colliders)
        if (kk) DungeonKit.Build(grid, lava, _rooms, GW, GH, WallH);
        MultiMeshInstance3D Inst(int n, Vector3 size, Material m) => new MultiMeshInstance3D { Multimesh = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, Mesh = new BoxMesh { Size = size }, InstanceCount = n }, MaterialOverride = m };
        var fl = Inst(floors.Count, new Vector3(Tile, .6f, Tile), mat); var ce = Inst(floors.Count, new Vector3(Tile, .6f, Tile), ceilMat); var wl = Inst(walls.Count, new Vector3(Tile, WallH + .6f, Tile), wallMat);
        for (int i = 0; i < floors.Count; i++)
        {
            var (x, z) = floors[i]; float v = .85f + rnd() * .3f;
            fl.Multimesh.SetInstanceTransform(i, new Transform3D(Basis.Identity, new Vector3((x + .5f) * Tile, -.3f, (z + .5f) * Tile))); fl.Multimesh.SetInstanceColor(i, cF * v);
            ce.Multimesh.SetInstanceTransform(i, new Transform3D(Basis.Identity, new Vector3((x + .5f) * Tile, WallH + .3f, (z + .5f) * Tile))); ce.Multimesh.SetInstanceColor(i, cW * .55f);
        }
        for (int i = 0; i < walls.Count; i++)
        {
            var (x, z) = walls[i]; wl.Multimesh.SetInstanceTransform(i, new Transform3D(Basis.Identity, new Vector3((x + .5f) * Tile, (WallH + .6f) / 2 - .3f, (z + .5f) * Tile))); wl.Multimesh.SetInstanceColor(i, cW * (.8f + rnd() * .35f));
        }
        var wallSet = new HashSet<(int, int)>(walls);
        if (!blocks)
        {
        if (kk) fl.QueueFree(); else Root.AddChild(fl);   // KayKit floor tiles cover the floor; the old walls stay as a backing behind the wall pieces
        Root.AddChild(ce); Root.AddChild(wl);
        // collision: floor slab, ceiling slab, merged wall runs
        var body = new StaticBody3D { CollisionLayer = 1 }; Root.AddChild(body);
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(GW * Tile, 1f, GH * Tile) }, Position = new Vector3(GW * Tile / 2, -.5f, GH * Tile / 2) });
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(GW * Tile, 1f, GH * Tile) }, Position = new Vector3(GW * Tile / 2, WallH + .5f, GH * Tile / 2) });
        for (int z = 0; z < GH; z++)
        {
            int x = 0; while (x < GW)
            {
                if (!wallSet.Contains((x, z))) { x++; continue; }
                int x0 = x; while (x < GW && wallSet.Contains((x, z))) x++;
                body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3((x - x0) * Tile, WallH + 1f, Tile) }, Position = new Vector3((x0 + x) * Tile / 2, (WallH + 1f) / 2, (z + .5f) * Tile) });
            }
        }
        }
        else { fl.QueueFree(); ce.QueueFree(); wl.QueueFree(); }
        // sealed border so nothing walks off the grid
        // braziers + decor
        var stone = Gfx.Tex(DMat(cW.Lightened(.25f)), "stone", 2.5f); var flame = JsonUtil.Hex(th.GetProperty("flame").GetInt32());
        Dress(th, grid, wallSet, cF, cW, flame, seed);
        for (int ri_ = 0; ri_ < _rooms.Count; ri_++)
        {
            var r = _rooms[ri_]; var cs = new[] { (r.X + .8f, r.Z + .8f), (r.X + r.W - .8f, r.Z + .8f), (r.X + .8f, r.Z + r.H - .8f), (r.X + r.W - .8f, r.Z + r.H - .8f) };
            if (r.Kind == 3) continue;   // alcoves: no braziers, lights or pillars
            for (int k = 0; k < 4; k++)
            {
                if ((k + ri_) % 2 != 0) continue; float x = cs[k].Item1 * Tile, z = cs[k].Item2 * Tile;
                if (!PlainAt(x, z)) continue;   // a cut corner, a pit, a ledge, a stair or water: no brazier there
                float gy = GroundY(x, z);
                var g = new StaticBody3D { Position = new Vector3(x, gy, z), CollisionLayer = 1 }; Root.AddChild(g);
                if (!DungeonKit.Fit("brazier", new Vector3(x, gy, z), new Vector3(.9f, 1.1f, .9f)))
                    g.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(.9f, 1.1f, .9f) }, MaterialOverride = stone, Position = new Vector3(0, .55f, 0) });
                g.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(.9f, 1.1f, .9f) }, Position = new Vector3(0, .55f, 0) });
                g.AddChild(new Torch { Position = new Vector3(0, 1.5f, 0), Size = 2f, Range = 24f, Col = flame, Light = ((k + ri_) % 4 == 0) });
            }
            if (DL("roomFill", 0f) > 0f)   // soft shadowless warm fill at the room centre so floors and far walls read
            {   // (shaped floors: at the room's own level, half way up its vault, in the room's mood colour: data/dungeons.json themes.*.moods)
                float fy = (_shaped ? RoomBase(r) * Blocks.Size : 0f) + 3f + r.Ceil * Blocks.Size * .5f;
                Root.AddChild(new OmniLight3D { LightColor = RoomMood(th, ri_), OmniRange = DL("roomFillRange", 11f) + r.Ceil * Blocks.Size * .5f, LightEnergy = DL("roomFill", 1.1f), ShadowEnabled = false, Position = new Vector3((r.X + r.W / 2f) * Tile, fy, (r.Z + r.H / 2f) * Tile) });
            }
            var rr = new Random(ri_ * 77 + depth * 13 + 5);
            if (r.W >= 6 && r.H >= 6) foreach (var c in new[] { (.28, .28), (.72, .28), (.28, .72), (.72, .72) })
            {
                if (rr.NextDouble() < .45) continue; float px = (float)(r.X + r.W * c.Item1) * Tile, pz = (float)(r.Z + r.H * c.Item2) * Tile;
                if (!PlainAt(px, pz)) continue;
                float py = GroundY(px, pz), ph = Mathf.Max(2f, CeilY(px, pz) - py);   // up to the (vaulted) ceiling
                var pb = new StaticBody3D { Position = new Vector3(px, py, pz), CollisionLayer = 1 }; Root.AddChild(pb);
                if (!DungeonKit.RoomPillar(new Vector3(px, py, pz), ph))
                {
                pb.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = .5f, BottomRadius = .55f, Height = ph, RadialSegments = 12 }, MaterialOverride = stone, Position = new Vector3(0, ph / 2, 0) });
                pb.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(1.4f, .45f, 1.4f) }, MaterialOverride = stone, Position = new Vector3(0, .22f, 0) });
                pb.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = .85f, BottomRadius = .55f, Height = .5f, RadialSegments = 12 }, MaterialOverride = stone, Position = new Vector3(0, ph - .45f, 0) });
                }
                pb.AddChild(new CollisionShape3D { Shape = new CylinderShape3D { Radius = .6f, Height = ph }, Position = new Vector3(0, ph / 2, 0) });
            }
        }
        DungeonKit.Flush(Root);   // all KayKit pieces of this floor, instanced per model and chunk
        // exit pad
        var er = _rooms[0]; MakePad(new Vector3((er.Cx + .5f) * Tile, GroundY((er.Cx + .5f) * Tile, (er.Cz + .5f) * Tile), (er.Cz + .5f) * Tile), false, new Color(.5f, .88f, 1f));
        // enemies and chests
        // monsters scale to the hero: your level + 2 on the first floor, +1 per floor below (data/progression.json); poiLvl is kept for older callers
        // party: average party level + 3 (from the host); solo: your level + 2
        _baseLvl = _forceLvl > 0 ? _forceLvl : Progression.DungeonLevel(Game.D.Level, depth); _depth = depth; _mrng = new Random(seed + 7);
        if (IsLair(key)) { LairBuild(th, bi); return; }   // no monster rooms: the lair's decor and its boss
        var mobs = new List<string>(); foreach (var m in th.GetProperty("mobs").EnumerateArray()) mobs.Add(m.GetString() ?? "skeleton");
        string bossType = th.GetProperty("boss").GetString() ?? "golem";
        for (int i = 1; i < _rooms.Count; i++)
        {
            var r = _rooms[i]; float cx = (r.Cx + .5f) * Tile, cz = (r.Cz + .5f) * Tile;
            if (r.Kind != 0) { SideContent(r, mobs, ri, rnd, depth); continue; }   // side rooms, the secret room, alcoves (DungeonShape.cs)
            if (i == bi)
            {
                _boss = Spawn(bossType, cx, cz, (int)_baseLvl + Progression.DunBoss);
                // the boss's guard grows with the dungeon's monster count (data/progression.json dungeon.mobMul)
                if (bossType != "golem") for (int k = 0; k < 2 * Progression.DunMobMul; k++) { var mt = mobs.FindAll(m => m != "brute"); float ga = k / (2f * Progression.DunMobMul) * Mathf.Tau; Spawn(mt[ri(0, mt.Count - 1)], cx + Mathf.Cos(ga) * 6.5f, cz + Mathf.Sin(ga) * 6.5f, (int)_baseLvl); }
                continue;
            }
            // monsters per room: the old count times mobMul, spread over two rings so they do not stack
            int n = (ri(2, 4) + (depth > 2 ? 1 : 0)) * Progression.DunMobMul;
            float roomR = Mathf.Max(3f, (Math.Min(r.W, r.H) * .5f - 1f) * Tile);
            for (int k = 0; k < n; k++) { float a = k / (float)n * Mathf.Tau + (k % 2) * .4f, rr2 = Mathf.Min(roomR, (k % 2 == 0 ? 2.5f : 5.5f) + ri(0, 2)); Spawn(mobs[ri(0, mobs.Count - 1)], cx + Mathf.Cos(a) * rr2, cz + Mathf.Sin(a) * rr2, (int)_baseLvl + (rnd() < .3f ? 1 : 0)); }
            if (rnd() < .55f) MakeChest((r.X + r.W - 1.2f) * Tile, (r.Z + r.H - 1.2f) * Tile, depth > 1 ? 2 : 1, (int)_baseLvl);
        }
    }

    /// <summary>
    /// Architectural and floor detail, per theme (data/dungeons.json): plinths and cornices along every wall, pilasters, iron sconces with torches,
    /// banners, stone ribs or wooden beams across rooms, glowing ember cracks, and floor clutter (bones, rubble, urns, coffins, mushrooms, crates, crystals).
    /// Static pieces are merged per material, so all of it costs a few dozen draw calls.
    /// </summary>
    static void Dress(JsonElement th, bool[] grid, HashSet<(int, int)> wallSet, Color cF, Color cW, Color flame, int seed)
    {
        var rnd = new Random(seed + 7); float R() => (float)rnd.NextDouble();
        bool Floor(int x, int z) => x >= 0 && z >= 0 && x < GW && z < GH && grid[z * GW + x];
        string S(string k) => th.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        bool B(string k) => th.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
        var deco = new Node3D { Name = "Decor" }; Root!.AddChild(deco);
        bool kk = DungeonKit.On, mute = false;   // KayKit: the old trim, ribs and sconces give way to the kit's pieces; mute = this clutter is drawn by the kit
        void Put(Mesh m, Material mt, Vector3 p, Vector3? rot = null, Vector3? scl = null) { if (!mute) deco.AddChild(new MeshInstance3D { Mesh = m, MaterialOverride = mt, Position = p, Rotation = rot ?? Vector3.Zero, Scale = scl ?? Vector3.One }); }
        var trim = Gfx.Tex(DMat(cW.Darkened(.15f)), "stone", 1.6f, true, 1.4f);
        var mossHex = S("moss"); var plinthMat = mossHex != "" ? Gfx.Tex(DMat(cW.Darkened(.2f).Lerp(Color.FromHtml(mossHex), .45f)), "rock", 1.5f, true, 1.2f) : trim;
        var iron = DMat(new Color(.18f, .17f, .17f), null, .5f, .7f); var wood = Gfx.Tex(DMat(new Color(.35f, .24f, .14f)), "planks", 1.4f);
        // ---- wall faces that look into a room or corridor
        var faces = new List<(Vector3 p, Vector3 n, float yaw, int h)>();
        foreach (var (x, z) in wallSet)
            foreach (var (dx, dz) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                if (Floor(x + dx, z + dz))
                {   // (shaped floors: the face stands on the floor in front of it; a stair or water in front gets no torch or banner: h = -1)
                    int fh = Math.Abs(x * 73856093 ^ z * 19349663 ^ (dx + 2) * 83492791 ^ (dz + 2) * 297); if (!TileFlat(x + dx, z + dz, out _)) fh = -1;
                    faces.Add((new Vector3((x + .5f + dx * .5f) * Tile, EdgeSpan(x + dx, z + dz, dx, dz).lo, (z + .5f + dz * .5f) * Tile), new Vector3(dx, 0, dz), Util.YawTo(dx, dz), fh));
                }
        int torches = 0, lit = 0;
        // entry room: force 3 evenly spaced lit torches on its walls so the first room always reads
        var entry = new HashSet<int>();
        if (_rooms.Count > 0)
        {
            var r0 = _rooms[0]; var cand = new List<int>();
            for (int i = 0; i < faces.Count; i++)
            {
                int fx = (int)Mathf.Floor(faces[i].p.X / Tile + faces[i].n.X * .5f), fz = (int)Mathf.Floor(faces[i].p.Z / Tile + faces[i].n.Z * .5f);
                if (fx >= r0.X && fx < r0.X + r0.W && fz >= r0.Z && fz < r0.Z + r0.H) cand.Add(i);
            }
            for (int k = 0; k < 3 && cand.Count > 0; k++) entry.Add(cand[(int)((k + .5f) * cand.Count / 3f) % cand.Count]);
        }
        for (int fi = 0; fi < faces.Count; fi++)
        {
            var f = faces[fi]; bool forced = entry.Contains(fi);
            var rot = new Vector3(0, f.yaw, 0);
            bool bare = kk && DungeonKit.NoDecoAt(f.p, f.n);   // beside a KayKit doorway: its posts stand here
            if (!kk)
            {
                Put(new BoxMesh { Size = new Vector3(Tile, .5f, .35f) }, plinthMat, f.p + f.n * .17f + Vector3.Up * .25f, rot);
                Put(new BoxMesh { Size = new Vector3(Tile, .32f, .4f) }, trim, f.p + f.n * .2f + Vector3.Up * (WallH - .3f), rot);
            }
            if (f.h % 3 == 0 && !forced)
            {
                if (kk) continue;   // the kit's wall variants carry the relief
                Put(new BoxMesh { Size = new Vector3(.62f, WallH - .6f, .3f) }, trim, f.p + f.n * .15f + Vector3.Up * (WallH / 2), rot);
                Put(new BoxMesh { Size = new Vector3(.82f, .25f, .45f) }, trim, f.p + f.n * .22f + Vector3.Up * (WallH - .58f), rot);
            }
            else if (forced || (f.h % 5 == 1 && torches < 46 && !bare))
            {
                // iron sconce: wall plate, arm, cup, flame (only some cast light, to keep it fast); KayKit: a mounted torch
                torches++; var at = f.p + f.n * .5f + Vector3.Up * 2.7f;
                if (kk) at = DungeonKit.Torch(f.p, f.n);
                else
                {
                    Put(new BoxMesh { Size = new Vector3(.22f, .4f, .05f) }, iron, f.p + f.n * .03f + Vector3.Up * 2.55f, rot);
                    Put(new BoxMesh { Size = new Vector3(.06f, .06f, .5f) }, iron, f.p + f.n * .28f + Vector3.Up * 2.5f, rot);
                    Put(new CylinderMesh { TopRadius = .14f, BottomRadius = .06f, Height = .16f, RadialSegments = 8 }, iron, at - Vector3.Up * .12f);
                }
                bool on = forced || lit < DL("litTorches", 34); if (on) lit++;
                Root.AddChild(new Torch { Position = at, Size = 1.1f, Range = DL("torchRange", 10f), Col = new Color(1f, .55f, .25f), Energy = DL("torchEnergy", 2.6f), Light = on });
            }
            else if (kk) { if (f.h % 7 == 2 && !bare) DungeonKit.WallDeco(f.p, f.n, f.h); }
            else if (S("banner") != "" && f.h % 7 == 2)
            {
                var cloth = Gfx.Tex(DMat(Color.FromHtml(S("banner"))), "cloth", .6f);
                Put(new BoxMesh { Size = new Vector3(1.1f, 2.3f, .03f) }, cloth, f.p + f.n * .08f + Vector3.Up * 3.5f, rot);
                Put(new PrismMesh { Size = new Vector3(1.1f, .35f, .03f) }, cloth, f.p + f.n * .08f + Vector3.Up * 2.18f, rot + new Vector3(0, 0, Mathf.Pi));
                Put(new CylinderMesh { TopRadius = .03f, BottomRadius = .03f, Height = 1.3f, RadialSegments = 6 }, DMat(new Color(.8f, .65f, .3f), null, .35f, .8f), f.p + f.n * .12f + Vector3.Up * 4.65f, rot + new Vector3(0, 0, Mathf.Pi / 2));
            }
        }
        // ---- ribs or beams across each room
        if (!kk) foreach (var r in _rooms)
        {
            bool alongX = r.W >= r.H; int len = alongX ? r.W : r.H, span = alongX ? r.H : r.W;
            for (int k = 1; k < len; k += 2)
            {
                float a = (alongX ? r.X : r.Z) + k, mid = (alongX ? r.Z : r.X) + span / 2f;
                var pos = alongX ? new Vector3(a * Tile, WallH - .35f, mid * Tile) : new Vector3(mid * Tile, WallH - .35f, a * Tile);
                var size = alongX ? new Vector3(.55f, .55f, span * Tile) : new Vector3(span * Tile, .55f, .55f);
                if (B("arches")) Put(new BoxMesh { Size = size }, trim, pos);
                if (B("beams"))
                {
                    Put(new BoxMesh { Size = size * new Vector3(alongX ? .75f : 1, .75f, alongX ? 1 : .75f) }, wood, pos);
                    foreach (float sgn in new[] { -1f, 1f }) { var post = alongX ? new Vector3(a * Tile, WallH / 2, (mid + sgn * (span / 2f - .25f)) * Tile) : new Vector3((mid + sgn * (span / 2f - .25f)) * Tile, WallH / 2, a * Tile); Put(new BoxMesh { Size = new Vector3(.4f, WallH, .4f) }, wood, post); }
                }
            }
        }
        // ---- floor: ember cracks and clutter
        var props = new List<string>(); if (th.TryGetProperty("props", out var pj)) foreach (var p in pj.EnumerateArray()) props.Add(p.GetString() ?? "");
        var bone = DMat(new Color(.86f, .82f, .72f)); var dirt = Gfx.Tex(DMat(cF.Lightened(.15f)), "rock", 2f);
        var ember = new StandardMaterial3D { AlbedoColor = new Color(1f, .45f, .1f), EmissionEnabled = true, Emission = new Color(1f, .35f, .05f), EmissionEnergyMultiplier = 3f };
        var clay = Gfx.Tex(DMat(new Color(.55f, .34f, .22f)), "noise", .8f); var shroom = new StandardMaterial3D { AlbedoColor = new Color(.5f, .85f, .7f), EmissionEnabled = true, Emission = new Color(.3f, .9f, .7f), EmissionEnergyMultiplier = 1.2f };
        var crys = new StandardMaterial3D { AlbedoColor = new Color(1f, .4f, .25f), EmissionEnabled = true, Emission = new Color(1f, .3f, .15f), EmissionEnergyMultiplier = 2f, Roughness = .2f };
        if (B("embers"))
            for (int z = 0; z < GH; z++) for (int x = 0; x < GW; x++)
                if (Floor(x, z) && R() < .3f) for (int k = 0; k < 3; k++) { float ex = (x + .2f + R() * .6f) * Tile, ez = (z + .2f + R() * .6f) * Tile; Put(new BoxMesh { Size = new Vector3(.9f + R() * 1.6f, .03f, .07f + R() * .06f) }, ember, new Vector3(ex, GroundY(ex, ez) + .01f, ez), new Vector3(0, R() * Mathf.Tau, 0)); }
        foreach (var r in _rooms)
        {
            int n = 6 + (int)(R() * 6);
            if (r.Kind == 3) n = 0; else if (r.Kind != 0) n = 2 + n / 4;   // alcoves hold their chest; side rooms a little clutter
            for (int i = 0; i < n && props.Count > 0; i++)
            {
                // hug the walls: clutter collects at the edges of rooms
                bool edgeX = R() < .5f; float u = R(), side = R() < .5f ? .12f : .88f;
                float fx = r.X + (edgeX ? side : .1f + u * .8f) * r.W, fz = r.Z + (edgeX ? .1f + u * .8f : side) * r.H; var p = new Vector3(fx * Tile, 0, fz * Tile); float yaw = R() * Mathf.Tau;
                var kind = props[(int)(R() * props.Count) % props.Count];
                if (_shaped && !PlainAt(p.X, p.Z)) continue;   // a cut corner, a chasm, a stair or water
                p.Y = GroundY(p.X, p.Z);
                mute = kk && DungeonKit.Prop(kind, p, yaw);   // the same random rolls either way, so the breakables land where they always did
                switch (kind)
                {
                    case "bones":
                        Put(new SphereMesh { Radius = .14f, Height = .26f, RadialSegments = 8, Rings = 4 }, bone, p + Vector3.Up * .12f);
                        for (int k = 0; k < 3; k++) Put(new CapsuleMesh { Radius = .04f, Height = .5f, RadialSegments = 6, Rings = 1 }, bone, p + new Vector3(R() - .5f, .04f, R() - .5f), new Vector3(Mathf.Pi / 2, R() * Mathf.Tau, 0)); break;
                    case "rubble":
                        for (int k = 0; k < 4; k++) { float s = .2f + R() * .45f; Put(Gfx.Boulder(k), dirt, p + new Vector3(R() * 1.4f - .7f, s * .3f, R() * 1.4f - .7f), new Vector3(R(), R() * 6, R()), new Vector3(s, s * .7f, s)); } break;
                    case "urn":   // A-36: breakable pots (Breakables.cs), loot at the floor's level
                        Breakables.Dungeon(Root!, p, "pot", yaw, (int)_baseLvl);
                        Breakables.Dungeon(Root!, p + new Vector3(.55f, 0, .3f), "urn", yaw + 1f, (int)_baseLvl); break;
                    case "coffin":
                        Put(new BoxMesh { Size = new Vector3(.8f, .45f, 2f) }, wood, p + Vector3.Up * .23f, new Vector3(0, yaw, 0));
                        Put(new BoxMesh { Size = new Vector3(.9f, .08f, 2.1f) }, wood, p + Vector3.Up * .5f, new Vector3(.05f, yaw, .08f)); break;
                    case "mushroom":
                        for (int k = 0; k < 4; k++) { var q = p + new Vector3(R() - .5f, 0, R() - .5f); float s = .5f + R(); Put(new CylinderMesh { TopRadius = .03f * s, BottomRadius = .05f * s, Height = .3f * s, RadialSegments = 6 }, bone, q + Vector3.Up * .15f * s); Put(new SphereMesh { Radius = .14f * s, Height = .14f * s, RadialSegments = 8, Rings = 3, IsHemisphere = true }, shroom, q + Vector3.Up * .3f * s); } break;
                    case "crate":
                        Breakables.Dungeon(Root!, p, "crate", yaw, (int)_baseLvl);   // A-36: breakable
                        if (R() < .5f) Breakables.Dungeon(Root!, p + new Vector3(.8f, 0, .25f), R() < .5f ? "barrel" : "crate_small", yaw + .4f, (int)_baseLvl); break;
                    case "crystal":
                        for (int k = 0; k < 4; k++) { float s = .4f + R() * .8f; Put(new CylinderMesh { TopRadius = 0, BottomRadius = .12f * s, Height = .9f * s, RadialSegments = 5 }, crys, p + new Vector3(R() * .6f - .3f, .4f * s, R() * .6f - .3f), new Vector3(R() * .6f - .3f, R() * 6, R() * .6f - .3f)); } break;
                }
                if (kind is "bones" or "coffin" or "mushroom" or "crystal" or "rubble") DungeonProp.Clutter(Root!, kind, p, yaw);   // 2026-12-06: search, open, pick, chip (DungeonProps.cs)
                mute = false;
            }
            if (kk && r.Kind < 2) DungeonKit.RoomDeco(r);   // barrels, boxes, candles against the walls (visual only, own random numbers)
        }
        Furnish(seed);   // 2026-12-06: bookshelves, cauldrons, weapon racks to use, and the lever that opens the secret room (DungeonProps.cs)
        DressDepth(th, deco, flame, seed);   // chains and hanging braziers in tall vaults, chasm and pit glow (DungeonShape.cs)
        Gfx.MergeChildren(deco);
    }

    /// <summary>Dungeon material: not registered for the realm colour shift (dungeons are always in the Light), so it does not pile up in World's list.</summary>
    static StandardMaterial3D DMat(Color c, Color? _ = null, float rough = .9f, float metal = 0f) => new() { AlbedoColor = c, Roughness = rough, Metallic = metal };

    static int _depth = 1; static Random _mrng = new();
    /// <summary>Every dungeon monster wears the gear tier of this depth and rolls upgrades (more the deeper you go, extra on the boss).</summary>
    static Enemy Spawn(string type, float x, float z, int lvl)
    {
        var mods = new List<MobMod>(); var gear = Progression.GearFor(_depth); if (gear != null) mods.Add(gear);
        mods.AddRange(Progression.RollUpgrades(_depth, EnemyDb.Get(type).Boss, _mrng));
        var at = Snap(x, z);   // shaped rooms: off cut corners, chasms and water, standing on its floor
        var e = new Enemy { Type = type, Level = Math.Max(1, lvl), FromDungeon = true, NoLeash = true, AnyRealm = true, Mods = mods, Position = new Vector3(at.X, GroundY(at.X, at.Y) + 0.4f, at.Y), TierHp = Progression.TierHp(_depth), TierDmg = Progression.TierDmg(_depth) };
        if (Inst != 0) { e.NetIdx = NetList.Count; e.Puppet = Owner != Net.MyId; NetList.Add(e); }
        Root!.AddChild(e); return e;
    }
    static void MakeChest(float x, float z, float bonus, int lvl, bool lockable = true) { var at = Snap(x, z); Root!.AddChild(new Chest { Id = "dc" + GD.Randi(), Level = lvl, Bonus = bonus, NoLock = !lockable, Position = new Vector3(at.X, GroundY(at.X, at.Y), at.Y) }); }   // A-10: room chests may be locked, the boss's never

    static Pad MakePad(Vector3 pos, bool down, Color col)
    {
        var p = new Pad { Down = down, Position = pos }; Root!.AddChild(p); _pads.Add((Origin + pos, down));
        // gothic rune circle: thin emissive outer ring, counter-rotating inner ring with sigil strokes, rising motes
        var cc = down ? col : new Color(.62f, .78f, 1f);
        var glow = new StandardMaterial3D { AlbedoColor = cc, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, EmissionEnabled = true, Emission = cc, EmissionEnergyMultiplier = 1.6f };
        var dim = new StandardMaterial3D { AlbedoColor = new Color(cc, .55f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };
        var outer = new Node3D { Position = new Vector3(0, .07f, 0) }; var inner = new Node3D { Position = new Vector3(0, .08f, 0) };
        outer.AddChild(new MeshInstance3D { Mesh = new TorusMesh { InnerRadius = 1.32f, OuterRadius = 1.4f, Rings = 48, RingSegments = 6 }, MaterialOverride = glow, Scale = new Vector3(1, .12f, 1) });
        for (int i = 0; i < 12; i++)   // tick marks between the rings
        {
            float a = i * Mathf.Tau / 12f; var r = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
            outer.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(.2f, .01f, .04f) }, MaterialOverride = dim, Position = r * 1.15f, Rotation = new Vector3(0, -a, 0) });
        }
        inner.AddChild(new MeshInstance3D { Mesh = new TorusMesh { InnerRadius = .82f, OuterRadius = .86f, Rings = 40, RingSegments = 6 }, MaterialOverride = dim, Scale = new Vector3(1, .1f, 1) });
        for (int i = 0; i < 3; i++)   // triangular sigil strokes
        {
            float a = i * Mathf.Tau / 3f + Mathf.Pi / 6f, b = a + Mathf.Tau / 3f;
            var pa = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * .82f; var pb = new Vector3(Mathf.Cos(b), 0, Mathf.Sin(b)) * .82f;
            inner.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3((pb - pa).Length(), .01f, .035f) }, MaterialOverride = glow, Position = (pa + pb) / 2, Rotation = new Vector3(0, -Mathf.Atan2(pb.Z - pa.Z, pb.X - pa.X), 0) });
            inner.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(.035f, .01f, .22f) }, MaterialOverride = dim, Position = pa * .45f, Rotation = new Vector3(0, -a, 0) });
        }
        p.AddChild(outer); p.AddChild(inner);
        var mote = new SphereMesh { Radius = .035f, Height = .07f, RadialSegments = 6, Rings = 3 };
        p.AddChild(new CpuParticles3D
        {
            Amount = 10, Lifetime = 2.8f, Mesh = mote, MaterialOverride = glow, Position = new Vector3(0, .1f, 0),
            EmissionShape = CpuParticles3D.EmissionShapeEnum.Sphere, EmissionSphereRadius = 1.1f, Direction = Vector3.Up, Spread = 8f,
            Gravity = Vector3.Zero, InitialVelocityMin = .35f, InitialVelocityMax = .7f, ScaleAmountMin = .6f, ScaleAmountMax = 1.4f
        });
        var lamp = new OmniLight3D { LightColor = cc, OmniRange = 7, LightEnergy = .7f, Position = new Vector3(0, 1f, 0) };
        p.AddChild(lamp); p.Outer = outer; p.Inner = inner; p.Lamp = lamp;
        return p;
    }

    public static void OnBossDown(Enemy e)
    {
        if (!Active || e != _boss) return;
        if (IsLair(Key)) { LairBossDown(e); return; }   // a chest for every challenger, no way down
        Game.D.Deepest = Math.Max(Game.D.Deepest, Depth);
        var b = _rooms[_bossRoom]; float bx = (b.Cx + .5f) * Tile, bz = (b.Cz + .5f) * Tile;
        MakePad(new Vector3(bx, GroundY(bx, bz + 4f), bz + 4f), true, new Color(1f, .75f, .38f));
        MakeChest(bx - 5, bz - 4, 2, (int)_baseLvl + 1, false); MakeChest(bx + 5, bz - 4, 2, (int)_baseLvl + 1, false);
        Ui.Note("A way down has opened. Descend for better loot and tougher foes.", new Color(1f, .75f, .38f));
        Game.Save();
    }
}

/// <summary>Glowing floor pad: leave dungeon (up) or descend (down).</summary>
public partial class Pad : Node3D, IInteractable
{
    public bool Down;
    public string Prompt => Down ? "Descend deeper" : "Leave dungeon";
    public bool CanInteract => true;
    public Node3D? Outer, Inner; public OmniLight3D? Lamp; float _t;
    public override void _Ready() { AddToGroup("interact"); }
    public override void _Process(double d)
    {
        _t += (float)d;
        if (Outer != null) Outer.Rotation = new Vector3(0, _t * .12f, 0);
        if (Inner != null) Inner.Rotation = new Vector3(0, -_t * .3f, 0);
        if (Lamp != null) Lamp.LightEnergy = .7f + .2f * Mathf.Sin(_t * 1.6f);
    }
    public void Interact() { if (Down) Dungeon.Enter(Dungeon.Key, Dungeon.Depth + 1); else Dungeon.Leave(false); }
}
