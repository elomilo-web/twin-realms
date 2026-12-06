using System.Runtime.InteropServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace TwinRealms;

/// <summary>
/// The block world (data/blocks.json, docs/DESIGN.md "Block world"). Around the player the ground is made of blocks (Blocks.Size, 0.5 m) in chunks of world.chunk blocks a side
/// (generated and meshed on worker threads, a few meshes put in the scene per frame); farther out the smooth heightfield is drawn as the
/// low-detail far ground. Where the blocks are ready, the smooth ground is cut away (a shader rectangle, global uniform vox_rect) and its
/// collision tiles are switched off, so the two never overlap. Dungeon floors are block areas of their own.
/// Changes are kept per area as a diff from the generated world and saved with the hero (PlayerStats.BlockDiffs).
/// The online server has no block world (it never draws and keeps no ground near players).
/// </summary>
public partial class BlockWorld : Node3D
{
    static int _tuftTotal, _tuftChunks;
    static ShaderMaterial? TuftMat;   // grass tufts on block tops (Flora.GrassMat copy with vox_cut = 0)
    public static BlockWorld? I;
    public static bool Enabled => I != null && !Net.Dedicated;
    public BlockArea? Area;                         // the area the player is in (null in a raid lair)
    BlockArea? _over;                               // the overworld, kept while in a dungeon so its changes are not lost
    Material?[] _slots = Array.Empty<Material?>();
    int _radius, _perFrame; float _tick;
    readonly List<BlockChunk> _todo = new();   // (the streaming's per-frame candidate list, nearest first)
    (int cx, int cz) _center = (int.MinValue, 0);
    int _cut = -1;                                  // chunks around the centre that are all shown (the cut-out square), -1 none
    readonly HashSet<BlockChunk> _dirty = new();
    /// <summary>A bot or a test can wait for the ground around a point to be ready.</summary>
    public bool ReadyAround(Vector3 p, int ring = 1)
    {
        if (Area == null) return false;
        int cx = Area.CFloor(Blocks.Cell(p.X)), cz = Area.CFloor(Blocks.Cell(p.Z));
        for (int dz = -ring; dz <= ring; dz++) for (int dx = -ring; dx <= ring; dx++)
        {
            if (!Area.Gen.InBounds(cx + dx, cz + dz)) continue;   // (past the world's edge no chunk is ever made)
            if (!Area.Chunks.TryGetValue(BlockArea.CKey(cx + dx, cz + dz), out var c) || c.State < 5) return false;
        }
        return true;
    }

    // ---------------------------------------------------------------- the smooth ground the blocks replace
    /// <summary>Collision tiles of the smooth terrain (World.BuildTerrain, Lands.Terrain): switched off where blocks are ready.</summary>
    public static readonly List<(Rect2 r, CollisionShape3D s)> GroundTiles = new();
    public static void RegisterGroundTile(Rect2 r, CollisionShape3D s) => GroundTiles.Add((r, s));

    /// <summary>Global shader values the terrain, water and grass shaders read (must exist before those shaders compile).</summary>
    static bool _globals;
    public static void InitGlobals()
    {
        if (_globals) return; _globals = true;
        // (asking RenderingServer which globals exist is editor-only and slow; remember it ourselves)
        
            RenderingServer.GlobalShaderParameterAdd("vox_rect", RenderingServer.GlobalShaderParameterType.Vec4, new Vector4(1e9f, 1e9f, -1e9f, -1e9f));
    }

    public override void _Ready()
    {
        I = this; Name = "BlockWorld"; Blocks.Load(); Blocks.ResetLooks(); GroundTiles.RemoveAll(t => !IsInstanceValid(t.s));
        _radius = Blocks.Radius; _perFrame = (int)Blocks.F("world.meshPerFrame", 2);
        MakeSlots();
        StatusReady();
    }
    /// <summary>Every face material, made once on the main thread (the mesher on worker threads only looks them up).</summary>
    void MakeSlots()
    {
        _slots = new Material?[Blocks.Defs.Count * 4];   // id * 3 + face, then one accent slot per block (KayKit lip band / ore flecks, Blocks.AccentSlot)
        foreach (var d in Blocks.Defs)
        {
            if (d.Id == 0) continue;
            if (d.IsFluid) { _slots[d.Id * 3] = d.Fluid == "lava" && Blocks.F("lavaShader", 1) > 0 ? LavaLook.Mat() : Blocks.Material(d, Blocks.Face.Side); continue; }   // lava: the molten shader (LavaLook, look.json "lava"), not the white-washed glowing tile
            _slots[d.Id * 3] = Blocks.Material(d, Blocks.Face.Top); _slots[d.Id * 3 + 1] = Blocks.Material(d, Blocks.Face.Side); _slots[d.Id * 3 + 2] = Blocks.Material(d, Blocks.Face.Bottom);
            _slots[Blocks.AccentSlot(d.Id)] = Blocks.AccentMaterial(d);
        }
        Blocks.RefreshTints();
        BlockAtlas.Build();   // every tile face into one texture array + 2 shared materials (data/perf.json blocks.atlas; the per-face materials above stay for icons, previews, falling blocks)
    }
    public override void _ExitTree() { if (I == this) I = null; SetCut(null); }

    /// <summary>The overworld area (made on first use; the hero's saved changes laid over it).</summary>
    public BlockArea Overworld()
    {
        if (_over != null) return _over;
        _over = new BlockArea("overworld", new OverworldGen());
        if ((Game.D.BlockDiffs ??= new()).TryGetValue("overworld", out var s)) _over.Decode(s);
        return _over;
    }

    // ---------------------------------------------------------------- area switches (Dungeon.cs calls these)
    public void UseOverworld() { if (Area == _over && Area != null) return; Store(Game.D); DropArea(); Area = Overworld(); _center = (int.MinValue, 0); }
    public void UseDungeon(BlockArea a)
    {
        Store(Game.D); DropArea(); Area = a;
        if ((Game.D.BlockDiffs ??= new()).TryGetValue(a.Key, out var s)) a.Decode(s);
        // a dungeon floor is small: make it all now, so the player lands on solid blocks
        var g = a.Gen; var list = new List<BlockChunk>();
        int S = a.S, ocx = a.CFloor(Blocks.Cell(Dungeon.Origin.X)), ocz = a.CFloor(Blocks.Cell(Dungeon.Origin.Z));
        for (int cz = ocz - 2; cz <= ocz + 40; cz++) for (int cx = ocx - 2; cx <= ocx + 40; cx++)
        {
            if (!g.InBounds(cx, cz)) continue;
            var c = new BlockChunk(cx, cz, S, g.MinY, g.MaxY); g.Fill(c); a.ApplyDiff(c); c.State = 2; a.Chunks[BlockArea.CKey(cx, cz)] = c; list.Add(c);
        }
        foreach (var c in list) { var md = BlockMesher.Build(a, c); Show(a, c, md); }
        _center = (int.MinValue, 0);
    }
    /// <summary>A raid lair (no blocks) or leaving the game: drop the area's chunks.</summary>
    public void UseNone() { Store(Game.D); DropArea(); Area = null; }
    void DropArea()
    {
        if (Area == null) return;
        LandFalling();   // falling sand in the air lands now (FallingBlock.cs)
        foreach (var c in Area.Chunks.Values) FreeNodes(c);
        Area.Chunks.Clear(); _dirty.Clear(); ClearLights(); ClearStatus(); FluidReset();
        SetCut(null); _cut = -1;
    }
    static void FreeNodes(BlockChunk c) { if (c.Node != null && IsInstanceValid(c.Node)) c.Node.QueueFree(); if (c.Body != null && IsInstanceValid(c.Body)) c.Body.QueueFree(); c.Node = null; c.Body = null; c.Shape = null; }

    // ---------------------------------------------------------------- saving
    /// <summary>Writes the areas' changes into the hero (Game.Save calls this). Not while visiting a friend's world: that is theirs.</summary>
    public static void Store(PlayerStats d)
    {
        var w = I; if (w == null || w._foreign) return;
        d.BlockDiffs ??= new();
        if (w._over != null) { if (w._over.Diff.Count > 0) d.BlockDiffs["overworld"] = w._over.Encode(); else d.BlockDiffs.Remove("overworld"); }
        if (w.Area != null && w.Area != w._over && w.Area.Diff.Count > 0)
        {
            d.BlockDiffs[w.Area.Key] = w.Area.Encode();
            // keep the last few dungeon floors only (a floor is new every visit, so old ones are never used again)
            var old = d.BlockDiffs.Keys.Where(k => k.StartsWith("dun:") && k != w.Area.Key).ToList();
            while (old.Count > 5) { d.BlockDiffs.Remove(old[0]); old.RemoveAt(0); }
        }
    }
    /// <summary>
    /// A hero saved on another block size (0 = before half-size blocks: 1 m): their block changes, door/chest owners and placed chests are on
    /// the old grid, so they are dropped (the owner accepted that placed blocks reset); what the placed chests held goes to the home storage.
    /// </summary>
    public static void CheckGrid(PlayerStats d)
    {
        Blocks.Load(); float was = d.BlockGrid <= 0 ? 1f : d.BlockGrid;
        if (Mathf.IsEqualApprox(was, Blocks.Size)) { d.BlockGrid = Blocks.Size; return; }
        int n = d.BlockDiffs?.Count ?? 0, items = 0;
        if (d.Chests != null) { foreach (var l in d.Chests.Values) { d.Stash.AddRange(l); items += l.Count; } d.Chests.Clear(); }
        d.BlockDiffs?.Clear(); d.BlockOwners?.Clear(); d.BlockGrid = Blocks.Size;
        if (d.Stead != null)
        {
            // planted crops and forges are block cells too: the crops go (their blocks reset), what the forges held goes into the pack
            foreach (var f in d.Stead.Forges.Values) { if (f == null) continue; foreach (var (k, nn) in new[] { (f.In, f.InN), (f.Fuel, f.FuelN), (f.Out, f.OutN) }) if (k != "" && nn > 0) d.Mats[k] = d.Mats.GetValueOrDefault(k) + nn; }
            d.Stead.Crops.Clear(); d.Stead.Forges.Clear();
        }
        GD.Print($"[BLOCKS] save was on {was} m blocks, the world is now {Blocks.Size} m: dropped {n} areas of block changes (placed blocks reset); {items} chest items moved to the home storage");
    }    /// <summary>True while a chunk is being made or meshed on a worker thread (the World Lab waits for that before it reloads blocks.json).</summary>
    public bool Busy
    {
        get { var a = Area; if (a == null) return false; foreach (var c in a.Chunks.Values) if (c.State == 1 || c.State == 3) return true; return false; }
    }
    /// <summary>True while the hero is in a dungeon floor's block area (not the overworld).</summary>
    public bool InDungeonArea => Area != null && Area != _over;
    /// <summary>
    /// World Lab: re-reads data/blocks.json, makes every face material again and drops the overworld's chunks; they are made again around
    /// the hero over the next frames, with the hero's own changes (placed and dug blocks) laid over them as before (kept in Game.D first).
    /// Not in a dungeon. Call only when <see cref="Busy"/> is false.
    /// </summary>
    public bool RebuildAll()
    {
        if (InDungeonArea || _foreign) return false;
        Store(Game.D); DropArea(); _over = null; Area = null; _center = (int.MinValue, 0);
        Blocks.Reload(); Blocks.ResetLooks(); LavaLook.Reset(); _lavaGrid = -1; TuftMat = null; _gravN = -1; _fallMesh.Clear();
        _radius = Blocks.Radius; _perFrame = (int)Blocks.F("world.meshPerFrame", 2);
        MakeSlots();
        return true;
    }
    /// <summary>World Lab: the cut-out square laid again over the ground tiles (a rebuilt terrain brings new collision tiles, all switched on).</summary>
    public static void ReapplyCut() => SetCut(Cut);
    /// <summary>Tests: forget the loaded overworld and make it again from the hero's saved changes.</summary>
    public void ReloadOverworld() { bool cur = Area == _over; if (cur) DropArea(); _over = null; if (cur) { Area = Overworld(); _center = (int.MinValue, 0); } }

    // ---------------------------------------------------------------- streaming
    public override void _Process(double delta)
    {
        using var _prof = Prof.Scope(Prof.Blocks);   // frame profiler (Prof.cs): streaming, commits, fluids, lights
        if (Net.Dedicated) return;
        if (!Structures.Ready) return;   // the world build is still stamping its block structures (F-19)
        if (Area == null && !Dungeon.Active && World.I != null) UseOverworld();
        var a = Area; var p = Player.Instance; if (a == null || p == null || !IsInstanceValid(p)) return;
        int S = a.S, pcx = a.CFloor(Blocks.Cell(p.GlobalPosition.X)), pcz = a.CFloor(Blocks.Cell(p.GlobalPosition.Z));
        bool overworld = a == _over;
        if (overworld && (pcx, pcz) != _center)
        {
            _center = (pcx, pcz);
            // make (radius + 1) so every meshed chunk has its neighbours; drop chunks beyond radius + 2
            for (int r = 0; r <= _radius + 1; r++)
                for (int dz = -r; dz <= r; dz++) for (int dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != r) continue;
                    int cx = pcx + dx, cz = pcz + dz; long k = BlockArea.CKey(cx, cz);
                    if (a.Chunks.ContainsKey(k) || !a.Gen.InBounds(cx, cz)) continue;
                    var c = new BlockChunk(cx, cz, S, a.Gen.MinY, a.Gen.MaxY); c.State = 1; a.Chunks[k] = c;
                    Task.Run(() => { try { a.Gen.Fill(c); a.ApplyDiff(c); c.State = 2; } catch (Exception e) { GD.PrintErr("[BLOCKS] chunk " + cx + "," + cz + ": " + e.Message); } });
                }
            foreach (var (k, c) in a.Chunks)
                if (Math.Max(Math.Abs(c.Cx - pcx), Math.Abs(c.Cz - pcz)) > _radius + 2 && c.State != 1 && c.State != 3) { FreeNodes(c); a.Chunks.TryRemove(k, out _); _dirty.Remove(c); }
            RecalcCut();
        }
        // mesh chunks within the radius once they and their neighbours are made, nearest the hero first (2026-12-06 load time: the chunks
        // came in dictionary order, so the ones under the hero, which the load screen waits for, often came last)
        int Ring(BlockChunk c) => Math.Max(Math.Abs(c.Cx - pcx), Math.Abs(c.Cz - pcz));
        // the hero's own 3 x 3 chunks not all in (after a teleport, a fast hop, a fall into new ground): stream at the load-screen pace
        // until they are (round 18: 15 s for the ground round a hop's target to come in at the normal few-a-frame pace)
        bool urgent = overworld && !ReadyAround(p.GlobalPosition, 1);
        if (urgent) { if (_urgentT < 0) _urgentT = 0; _urgentT += (float)delta; }
        else if (_urgentT >= 0) { if (_urgentT > 2f) GD.Print($"[BLOCKS] the ground round the hero took {_urgentT:0.0} s to come in"); _urgentT = -1; _urgentLog = 0; }
        if (urgent && _urgentT > 3f && _urgentT - _urgentLog > 3f) { _urgentLog = _urgentT; GD.Print($"[BLOCKS] still waiting for the ground round the hero after {_urgentT:0.0} s: {RingStates(a, pcx, pcz)}"); }
        bool loading = LoadScreen.Busy || urgent;
        _todo.Clear();
        foreach (var c in a.Chunks.Values) if (c.State == 2 && (!overworld || Ring(c) <= _radius)) _todo.Add(c);
        if (_todo.Count > 1) _todo.Sort((x, y) => Ring(x).CompareTo(Ring(y)));
        int started = 0;
        foreach (var c in _todo)
        {
            if (started >= (loading ? 12 : 6)) break;
            if (!NeighboursMade(a, c)) continue;
            c.State = 3; started++; var cc = c;
            Task.Run(() => { try { cc.Pending = BlockMesher.Build(a, cc); cc.State = 4; } catch (Exception e) { GD.PrintErr("[BLOCKS] mesh: " + e.Message); cc.State = 2; } });
        }
        // put finished meshes in the scene, a few per frame, nearest first; more while the load screen hides the frames
        // (and within data/perf.json blocks.commitBudgetMs: a second chunk waits for the next frame when the first took the budget)
        int shown = 0, cap = loading ? Math.Max(_perFrame, (int)Blocks.F("world.meshPerFrameLoading", 8)) : _perFrame;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); double budget = loading ? 0 : PerfCfg.F("blocks.commitBudgetMs", 0);
        _todo.Clear();
        foreach (var c in a.Chunks.Values) if (c.State == 4 && c.Pending != null) _todo.Add(c);
        if (_todo.Count > 1) _todo.Sort((x, y) => Ring(x).CompareTo(Ring(y)));
        foreach (var c in _todo)
        {
            if (shown >= cap || (shown > 0 && budget > 0 && (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency > budget)) break;
            if (c.State != 4 || c.Pending is not { } md) continue;
            c.Pending = null; Show(a, c, md); shown++;
            if (c.Version != md.Version) _dirty.Add(c);
        }
        _todo.Clear();
        if (shown > 0 && overworld) RecalcCut();
        // edited chunks: rebuild at once (a dug block should vanish this frame)
        if (_dirty.Count > 0)
        {
            using var _pr = Prof.Scope(Prof.BlocksRemesh);   // main-thread re-mesh of edited chunks (includes their commit)
            int n = 0; foreach (var c in _dirty.ToList()) { if (n++ >= 4) break; _dirty.Remove(c); if (c.State < 5) continue; Show(a, c, BlockMesher.Build(a, c)); }
        }
        if (Blocks.HasLights) LightTick(a, p.GlobalPosition, (float)delta);
        LavaLightTick(a, p.GlobalPosition, (float)delta);
        MineSites.Tick(a, (float)delta, overworld);   // 2026-12-05: monster spawners near a hero (host / single player)
        _tick -= (float)delta;
        if (_tick <= 0) { _tick = Blocks.F("world.tick", .25f); if (!Net.IsClient) { FluidTick(a); FireTick(a, Blocks.F("world.tick", .25f)); GrassTick(a, p.GlobalPosition, Blocks.F("world.tick", .25f)); } else GravityTick(a); StatusTick(Blocks.F("world.tick", .25f)); FlushNet(a); }
        StatusFx();
    }
    float _urgentT = -1, _urgentLog;
    /// <summary>The states of the chunks within 2 of (cx, cz), for the slow-ground log: missing, 1 filling, 2 made, 3 meshing, 4 meshed, 5 shown.</summary>
    static string RingStates(BlockArea a, int cx, int cz)
    {
        var n = new int[7];
        for (int dz = -2; dz <= 2; dz++) for (int dx = -2; dx <= 2; dx++)
        {
            if (!a.Gen.InBounds(cx + dx, cz + dz)) { n[6]++; continue; }
            n[a.Chunks.TryGetValue(BlockArea.CKey(cx + dx, cz + dz), out var c) ? Math.Clamp(c.State, 1, 5) : 0]++;
        }
        return $"missing {n[0]}, filling {n[1]}, made {n[2]}, meshing {n[3]}, meshed {n[4]}, shown {n[5]}, out of bounds {n[6]}; structures ready {Structures.Ready}";
    }
    static readonly (int, int)[] _sides = { (1, 0), (-1, 0), (0, 1), (0, -1) };
    static bool NeighboursMade(BlockArea a, BlockChunk c)
    {
        foreach (var (dx, dz) in _sides)   // (a static array: this runs for every waiting chunk every frame; round 23 allocation cut)
        {
            if (!a.Gen.InBounds(c.Cx + dx, c.Cz + dz)) continue;
            if (!a.Chunks.TryGetValue(BlockArea.CKey(c.Cx + dx, c.Cz + dz), out var n) || n.State < 2) return false;
        }
        return true;
    }
    public void MarkDirty(BlockArea a, BlockChunk c) { if (a == Area && c.State >= 5) _dirty.Add(c); }

    /// <summary>Puts a chunk's mesh and collision in the scene (main thread).</summary>
    void Show(BlockArea a, BlockChunk c, BlockMeshData md)
    {
        using var _prof = Prof.Scope(Prof.BlocksCommit);   // frame profiler: mesh arrays, collision shape, tufts (main thread)
        var mesh = new ArrayMesh();
        foreach (var (slot, s) in md.Surfs)
        {
            if (s.I.Count == 0) continue;
            var arr = new Godot.Collections.Array(); arr.Resize((int)Mesh.ArrayType.Max);
            // the lists' own storage straight into the engine's packed arrays (no ToArray copy: round 24, blocks.commit 49 MB/min)
            arr[(int)Mesh.ArrayType.Vertex] = Variant.CreateFrom(CollectionsMarshal.AsSpan(s.V)); arr[(int)Mesh.ArrayType.Normal] = Variant.CreateFrom(CollectionsMarshal.AsSpan(s.N));
            arr[(int)Mesh.ArrayType.Color] = Variant.CreateFrom(CollectionsMarshal.AsSpan(s.C)); arr[(int)Mesh.ArrayType.Index] = Variant.CreateFrom(CollectionsMarshal.AsSpan(s.I));
            if (s.Atlas) arr[(int)Mesh.ArrayType.TexUV2] = Variant.CreateFrom(CollectionsMarshal.AsSpan(s.U2));   // the face's look in the block texture array (BlockAtlas)
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arr);
            Material? m = slot == BlockAtlas.KeyOpaque ? BlockAtlas.Opaque : slot == BlockAtlas.KeyBlend ? BlockAtlas.Blend : slot >= 0 && slot < _slots.Length ? _slots[slot] : null;
            if (m != null) mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, m);
        }
        if (c.Node == null || !IsInstanceValid(c.Node)) { c.Node = new MeshInstance3D { Name = $"C{c.Cx}_{c.Cz}" }; AddChild(c.Node); }
        c.Node.Mesh = mesh.GetSurfaceCount() > 0 ? mesh : null;
        if (c.Body == null || !IsInstanceValid(c.Body)) { c.Body = new StaticBody3D { CollisionLayer = 1 }; c.Shape = new CollisionShape3D(); c.Body.AddChild(c.Shape); AddChild(c.Body); c.Body.SetMeta("blocks", true); }
        foreach (var ch in c.Node.GetChildren()) if (ch is MultiMeshInstance3D) ch.QueueFree();
        // (TuftMat: a copy of Flora.GrassMat with vox_cut = 0, made on first use)
        if (md.Tufts.Count > 0 && Flora.GrassMesh != null && Flora.GrassMat != null && Game.Set.Grass > 0f)
        {
            float gs = Game.Set.Grass; var ts = new List<Transform3D>(); var tcs = new List<Color>();
            var cam = GetViewport().GetCamera3D();   // full density within ~2 chunks of the camera, half beyond, capped per chunk
            if (cam != null) { var cc = c.Node.ToGlobal(new Vector3((c.Cx + .5f) * c.S * Blocks.Size, cam.GlobalPosition.Y, (c.Cz + .5f) * c.S * Blocks.Size)); if (cc.DistanceTo(cam.GlobalPosition) > Tune.F("blocks.tuftFullM", 40f)) gs *= .5f; }
            for (int i = 0; i < md.Tufts.Count && ts.Count < 600; i++) if (md.TuftKeep[i] < gs) { ts.Add(md.Tufts[i]); tcs.Add(md.TuftCols[i]); }
            _tuftTotal += ts.Count; if (++_tuftChunks % 40 == 0) GD.Print($"[tufts] {_tuftTotal} instances built over {_tuftChunks} chunk builds");
            if (ts.Count > 0)
            {
                var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, Mesh = Flora.GrassMesh, InstanceCount = ts.Count };
                // one buffer for all instances (12 transform floats by rows + 4 colour floats each): two engine calls per tuft made a chunk
                // with 600 tufts cost 1200 crossings into the engine
                var buf = new float[ts.Count * 16];
                for (int i = 0; i < ts.Count; i++)
                {
                    var t = ts[i]; var b = t.Basis; int o = i * 16; Color cl = tcs[i];
                    buf[o] = b.Row0.X; buf[o + 1] = b.Row0.Y; buf[o + 2] = b.Row0.Z; buf[o + 3] = t.Origin.X;
                    buf[o + 4] = b.Row1.X; buf[o + 5] = b.Row1.Y; buf[o + 6] = b.Row1.Z; buf[o + 7] = t.Origin.Y;
                    buf[o + 8] = b.Row2.X; buf[o + 9] = b.Row2.Y; buf[o + 10] = b.Row2.Z; buf[o + 11] = t.Origin.Z;
                    buf[o + 12] = cl.R; buf[o + 13] = cl.G; buf[o + 14] = cl.B; buf[o + 15] = cl.A;
                }
                mm.Buffer = buf;
                if (TuftMat == null)
                {
                    TuftMat = (ShaderMaterial)Flora.GrassMat.Duplicate(); TuftMat.SetShaderParameter("vox_cut", 0f);   // the field grass hides itself inside the block square; tufts must not
                    // 2026-12-06: the roots take the painted grass block's colour (blocks.json grass.tuft, darkened by grass.tuftRoot) instead of
                    // the photo ground texture times look.json grass_tint, so tufts match the block they stand on
                    var (ak, ac) = Blocks.KkAccentOf(Blocks.Id("grass"));
                    var root = (ak == 3 ? ac : new Color("4cb838")) * Blocks.F("grass.tuftRoot", .7f);
                    var white = Image.CreateEmpty(1, 1, false, Image.Format.Rgb8); white.Fill(Colors.White);
                    TuftMat.SetShaderParameter("ground_tex", ImageTexture.CreateFromImage(white)); TuftMat.SetShaderParameter("ground_tint", new Color(root.R, root.G, root.B));
                }
                c.Node.AddChild(new MultiMeshInstance3D { Multimesh = mm, MaterialOverride = TuftMat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, VisibilityRangeEnd = 45f, VisibilityRangeEndMargin = 6f });
            }
        }
        c.Shape!.Shape = md.Faces.Length > 0 ? new ConcavePolygonShape3D { Data = md.Faces, BackfaceCollision = true } : null;   // block walls are only their faces: solid from both sides, so nothing slips through from behind
        c.MeshedVersion = md.Version; c.State = 5;
        ScanLights(c);
        MineSites.Shown(a, c);   // 2026-12-05: generated loot chests (boats, mineshafts, spawner rooms) fill for this hero
    }

    // ---------------------------------------------------------------- light blocks (data "light": torch): real OmniLight3Ds, the nearest few
    readonly Dictionary<long, List<Vector3I>> _lightBlocks = new();     // chunk key -> light block cells, made when the chunk is meshed
    readonly Dictionary<Vector3I, Torch> _lightNodes = new();
    float _lightT; const int MaxLights = 24;
    void ScanLights(BlockChunk c)
    {
        long key = BlockArea.CKey(c.Cx, c.Cz); _lightBlocks.Remove(key);
        ScanLava(c, key);
        if (!Blocks.HasLights) return;
        List<Vector3I>? list = null; int S = c.S, x0 = c.Cx * S, z0 = c.Cz * S, top = Math.Min(c.Top + 1, c.MinY + c.H);
        for (int y = c.MinY; y < top; y++)
            for (int lz = 0; lz < S; lz++) for (int lx = 0; lx < S; lx++)
            {
                byte id = c.Id[c.Index(lx, y, lz)]; if (id == 0) continue;
                if (Blocks.Def(id).LightRange > 0) (list ??= new()).Add(new Vector3I(x0 + lx, y, z0 + lz));
            }
        if (list != null) _lightBlocks[key] = list;
    }
    // ---------------------------------------------------------------- lava light (2026-12-06): a warm orange glow on the walls round lava
    // Lava surfaces (lava with air above) are sampled on a grid of look.json lava.lightGrid blocks when a chunk is meshed; the nearest
    // lava.lights of them carry a plain shadowless OmniLight3D (lightColor, lightRange metres, lightEnergy), so a lake lights its cave
    // with a handful of lights instead of one per block. lights 0 = off.
    readonly Dictionary<long, List<Vector3I>> _lavaBlocks = new();
    readonly Dictionary<Vector3I, OmniLight3D> _lavaNodes = new();
    readonly List<(Vector3I p, float d)> _lvWant = new(); readonly HashSet<Vector3I> _lvKeep = new(); readonly List<Vector3I> _lvGone = new(); readonly List<long> _lvKeys = new();
    float _lavaT; int _lavaGrid = -1, _lavaMax; Color _lavaCol; float _lavaRange, _lavaEnergy;
    void LavaCfg()
    {
        if (_lavaGrid > 0) return;
        _lavaGrid = 4; _lavaMax = 6; _lavaCol = new Color(1f, .45f, .15f); _lavaRange = 9f; _lavaEnergy = 1.6f;
        try
        {
            using var d = JsonUtil.Load("res://data/look.json");
            if (d.RootElement.TryGetProperty("lava", out var l))
            {
                _lavaGrid = Math.Max(1, (int)JsonUtil.F(l, "lightGrid", 4)); _lavaMax = (int)JsonUtil.F(l, "lights", 6);
                string c = JsonUtil.S(l, "lightColor"); if (c != "") _lavaCol = Color.FromHtml(c);
                _lavaRange = JsonUtil.F(l, "lightRange", 9f); _lavaEnergy = JsonUtil.F(l, "lightEnergy", 1.6f);
            }
        }
        catch { }
    }
    void ScanLava(BlockChunk c, long key)
    {
        _lavaBlocks.Remove(key); LavaCfg(); if (_lavaMax <= 0 || Blocks.Lava == 0) return;
        List<Vector3I>? list = null; int S = c.S, x0 = c.Cx * S, z0 = c.Cz * S, top = Math.Min(c.Top + 1, c.MinY + c.H - 1), g = _lavaGrid;
        for (int lz = 0; lz < S; lz++)
        {
            int wz = z0 + lz; if (((wz % g) + g) % g != 0) continue;
            for (int lx = 0; lx < S; lx++)
            {
                int wx = x0 + lx; if (((wx % g) + g) % g != 0) continue;
                for (int y = c.MinY; y < top; y++)
                    if (c.Id[c.Index(lx, y, lz)] == Blocks.Lava && c.Id[c.Index(lx, y + 1, lz)] == 0) (list ??= new()).Add(new Vector3I(wx, y, wz));
            }
        }
        if (list != null) _lavaBlocks[key] = list;
    }
    void LavaLightTick(BlockArea a, Vector3 pp, float dt)
    {
        _lavaT -= dt; if (_lavaT > 0) return; _lavaT = .5f;
        var want = _lvWant; want.Clear(); _lvKeys.Clear();
        foreach (var (k, list) in _lavaBlocks)
        {
            if (!a.Chunks.TryGetValue(k, out var ch) || ch.State < 5) { _lvKeys.Add(k); continue; }
            foreach (var p in list) if (a.Get(p.X, p.Y, p.Z) == Blocks.Lava) want.Add((p, pp.DistanceSquaredTo(Blocks.W(p.X + .5f, p.Y, p.Z + .5f))));
        }
        foreach (var k in _lvKeys) _lavaBlocks.Remove(k);
        want.Sort(_byD);
        if (want.Count > _lavaMax) want.RemoveRange(_lavaMax, want.Count - _lavaMax);
        _lvKeep.Clear(); foreach (var w in want) _lvKeep.Add(w.p);
        _lvGone.Clear(); foreach (var p in _lavaNodes.Keys) if (!_lvKeep.Contains(p)) _lvGone.Add(p);
        foreach (var p in _lvGone) { if (IsInstanceValid(_lavaNodes[p])) _lavaNodes[p].QueueFree(); _lavaNodes.Remove(p); }
        foreach (var w in want)
        {
            if (_lavaNodes.ContainsKey(w.p)) continue;
            var l = new OmniLight3D { LightColor = _lavaCol, OmniRange = _lavaRange, LightEnergy = _lavaEnergy, ShadowEnabled = false, Position = Blocks.W(w.p.X + .5f, w.p.Y + 1.6f, w.p.Z + .5f) };
            AddChild(l); _lavaNodes[w.p] = l;
        }
    }
    void ClearLavaLights() { foreach (var l in _lavaNodes.Values) if (IsInstanceValid(l)) l.QueueFree(); _lavaNodes.Clear(); _lavaBlocks.Clear(); }

    readonly List<(Vector3I p, float d)> _lWant = new(); readonly List<long> _lKeys = new(); readonly HashSet<Vector3I> _lKeep = new(); readonly List<Vector3I> _lGone = new();
    static readonly Comparison<(Vector3I p, float d)> _byD = (m, n) => m.d.CompareTo(n.d);
    void LightTick(BlockArea a, Vector3 pp, float dt)
    {
        _lightT -= dt; if (_lightT > 0) return; _lightT = .3f;
        using var _prof = Prof.Scope(Prof.BlocksLights);
        // (cleared scratch lists, not new ones every look: round 23 allocation cut)
        var want = _lWant; want.Clear(); _lKeys.Clear();
        foreach (var (k, list) in _lightBlocks)
        {
            if (!a.Chunks.TryGetValue(k, out var ch) || ch.State < 5) { _lKeys.Add(k); continue; }
            foreach (var p in list) { if (Blocks.Def(a.Get(p.X, p.Y, p.Z)).LightRange <= 0) continue; want.Add((p, pp.DistanceSquaredTo(Blocks.W(p.X + .5f, p.Y, p.Z + .5f)))); }
        }
        foreach (var k in _lKeys) _lightBlocks.Remove(k);
        want.Sort(_byD);
        if (want.Count > MaxLights) want.RemoveRange(MaxLights, want.Count - MaxLights);
        var keep = _lKeep; keep.Clear(); foreach (var w in want) keep.Add(w.p);
        _lGone.Clear(); foreach (var p in _lightNodes.Keys) if (!keep.Contains(p)) _lGone.Add(p);
        foreach (var p in _lGone) { if (IsInstanceValid(_lightNodes[p])) _lightNodes[p].QueueFree(); _lightNodes.Remove(p); }
        // each light flickers in energy and colour (Torch); only the nearest few also carry the small flame and smoke particles
        // new lights are made a few a look (data/perf.json lights.newPerLook), nearest first, and the next look comes sooner while some wait:
        // making all 24 torches (light, materials, particles) in one frame after a teleport or into a town was a 40 ms hitch
        int flames = (int)Blocks.F("world.torchFlames", 8), made = 0, cap = (int)PerfCfg.F("lights.newPerLook", 4);
        for (int i = 0; i < want.Count; i++)
        {
            var p = want[i].p; bool fl = i < flames;
            if (_lightNodes.TryGetValue(p, out var have)) { if (IsInstanceValid(have)) have.SetFlames(fl); continue; }
            if (cap > 0 && made++ >= cap) { _lightT = PerfCfg.F("lights.soonAfter", .05f); continue; }
            var d = Blocks.Def(a.Get(p.X, p.Y, p.Z));
            var pos = d.Shape == "post" ? BlockMesher.TorchFlame(p.X, p.Y, p.Z, a.GetMeta(p.X, p.Y, p.Z)) - new Vector3(0, .04f, 0) : Blocks.W(p.X + .5f, p.Y + .62f, p.Z + .5f);
            var t = new Torch { Col = d.LightCol, Range = d.LightRange, Energy = d.LightEnergy, Size = .5f * Blocks.Size, Position = pos, HueFlicker = true, Flames = fl };
            AddChild(t); _lightNodes[p] = t;
        }
    }
    void ClearLights()
    {
        foreach (var t in _lightNodes.Values) if (IsInstanceValid(t)) t.QueueFree();
        _lightNodes.Clear(); _lightBlocks.Clear(); ClearLavaLights();
    }

    // ---------------------------------------------------------------- the cut-out square
    void RecalcCut()
    {
        var a = Area; if (a == null || a != _over) { SetCut(null); return; }
        int r = -1;
        for (int k = 0; k <= _radius; k++)
        {
            bool all = true;
            for (int dz = -k; dz <= k && all; dz++) for (int dx = -k; dx <= k; dx++)
            {
                if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != k) continue;
                int cx = _center.cx + dx, cz = _center.cz + dz;
                if (!a.Gen.InBounds(cx, cz)) continue;
                if (!a.Chunks.TryGetValue(BlockArea.CKey(cx, cz), out var c) || c.State < 5) { all = false; break; }
            }
            if (!all) break; r = k;
        }
        if (r == _cut) return; _cut = r;
        if (r < 0) { SetCut(null); return; }
        float S = a.S * Blocks.Size; float x0 = (_center.cx - r) * S, z0 = (_center.cz - r) * S, x1 = (_center.cx + r + 1) * S, z1 = (_center.cz + r + 1) * S;
        SetCut(new Rect2(x0, z0, x1 - x0, z1 - z0));
    }
    /// <summary>The square where the smooth ground is hidden and its collision off (null: none).</summary>
    public static Rect2? Cut { get; private set; }
    static void SetCut(Rect2? r)
    {
        Cut = r;
        var v = r is { } q ? new Vector4(q.Position.X, q.Position.Y, q.End.X, q.End.Y) : new Vector4(1e9f, 1e9f, -1e9f, -1e9f);
        if (_globals) RenderingServer.GlobalShaderParameterSet("vox_rect", v);
        foreach (var (tr, s) in GroundTiles)
            if (IsInstanceValid(s)) s.SetDeferred(CollisionShape3D.PropertyName.Disabled, r is { } q2 && q2.Encloses(tr));
    }

    // ---------------------------------------------------------------- questions the rest of the game asks
    static (int, int, int) B(Vector3 p) { var c = Blocks.Cell(p); return (c.X, c.Y, c.Z); }
    /// <summary>The block at a world point (0 air; 255 not loaded or no block world).</summary>
    public static byte At(Vector3 p) { var a = I?.Area; if (a == null) return 255; var (x, y, z) = B(p); return a.Get(x, y, z); }
    /// <summary>
    /// Standing height on the loaded overworld blocks in column (x, z) near block row y: the first free row above the solid ground there
    /// (scans up to 4 rows up out of the ground, or 4 rows down to it). Null when the column is not made yet, not the overworld, or no ground is near.
    /// </summary>
    /// <remarks>Takes and returns world metres (column holding (mx, mz), near height my; the answer is the top of the solid block in metres).</remarks>
    public static float? StandTop(float mx, float mz, float my) => StandTopB(Blocks.Cell(mx), Blocks.Cell(mz), Blocks.Cell(my)) is int t ? Blocks.M(t) : null;
    static int? StandTopB(int x, int z, int y)
    {
        var w = I; var a = w?.Area; if (a == null || a != w!._over) return null; int n = 4 * Blocks.Per;
        static bool Solid(byte b) { if (b == 0 || b == 255) return false; var d = Blocks.Def(b); return d.Solid && !d.IsFluid; }
        byte b0 = a.Get(x, y, z); if (b0 == 255) return null;
        if (Solid(b0)) { for (int k = 1; k <= n; k++) if (!Solid(a.Get(x, y + k, z))) return y + k; return null; }
        for (int k = 1; k <= n; k++) { byte b = a.Get(x, y - k, z); if (b == 255) return null; if (Solid(b)) return y - k + 1; }
        return null;
    }
    /// <summary>True when the blocks are drawn at (x, z) (inside the cut-out square of the overworld).</summary>
    public static bool Drawn(float x, float z) => Cut is { } r && r.HasPoint(new Vector2(x, z));
    /// <summary>"water", "lava" or "" at a point.</summary>
    public static string FluidAt(Vector3 p) { var b = At(p); return b == 255 || b == 0 ? "" : Blocks.Def(b).Fluid; }
    /// <summary>Ice, packed ice or a frozen block under the feet.</summary>
    public static bool SlipperyAt(Vector3 feet)
    {
        var a = I?.Area; if (a == null) return false; var (x, y, z) = B(feet + Vector3.Down * .1f);
        byte b = a.Get(x, y, z); if (b == 255 || b == 0) return false;
        return Blocks.Def(b).Slippery || (I!._frozen.ContainsKey(BlockArea.BKey(x, y, z)));
    }
}
