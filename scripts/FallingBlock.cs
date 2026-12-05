using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Gravity on blocks (2026-12-05; data/blocks.json "sim", a block's "gravity": true). A gravity block (sand, gravel) with nothing solid under
/// it falls: when it or a neighbour changes (digging, placing, water, fire, the network) the block sim (BlockSim.FluidStep) wakes it, and on the
/// host or the single player it leaves its cell and a <see cref="FallingBlock"/> drops down the column, speeding up, and becomes a block again
/// on the first solid block under it (in a torch's or a crop's cell it breaks). Both changes go out through <see cref="Change"/>, so friends get
/// the real blocks; their games draw a matching falling block of their own when the host's "gone" arrives (a ghost that never edits).
/// Also: <see cref="PuppetGround"/> (monsters sent by a host that stood them on ground dug away here) and <see cref="Open"/>.
/// </summary>
public partial class BlockWorld
{
    static bool[] _grav = Array.Empty<bool>(); static int _gravN = -1;
    /// <summary>True for a block with "gravity": true in its data (blocks.json or blocks_*.json).</summary>
    public static bool Gravity(byte id)
    {
        if (id == 0 || id == 255) return false;
        if (_gravN != Blocks.Defs.Count) GravityFlags();
        return id < _grav.Length && _grav[id];
    }
    static void GravityFlags()
    {
        Blocks.Load(); var g = new bool[Blocks.Defs.Count];
        foreach (var p in Blocks.Section("blocks"))
            if (!p.Name.StartsWith("_") && p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("gravity", out var v) && v.ValueKind == JsonValueKind.True)
            { byte id = Blocks.Id(p.Name); if (id != 0 && id < g.Length) g[id] = true; }
        _grav = g; _gravN = Blocks.Defs.Count;
    }
    /// <summary>Holds up a falling block: anything solid that is not a fluid. An unknown cell (255, not loaded) holds too: wait for it.</summary>
    public static bool Holds(byte b) { if (b == 255) return true; if (b == 0) return false; var d = Blocks.Def(b); return d.Solid && !d.IsFluid; }

    readonly List<FallingBlock> _falling = new();
    readonly Dictionary<byte, ArrayMesh> _fallMesh = new();
    internal float FallAccel = 20f, FallMax = 30f;
    ulong _ghostFrame; int _ghostN;

    /// <summary>Host / single player: one woken gravity block. Unsupported: it leaves its cell and falls (BlockSim calls this).</summary>
    bool FallStep(BlockArea a, int x, int y, int z, byte id)
    {
        if (a.Gen.Protected(x, y, z) || a.BedrockRow(y)) return true;
        if (Holds(a.Get(x, y - 1, z))) return true;
        byte meta = a.GetMeta(x, y, z);
        if (!Change(x, y, z, 0)) return true;
        _falling.RemoveAll(f => !IsInstanceValid(f));
        if (_falling.Count >= (int)Blocks.F("sim.maxFalling", 48)) { int s = y - 1; while (!Holds(a.Get(x, s, z))) s--; Land(a, x, s + 1, z, id, meta); return true; }   // too many in the air: straight into place
        SpawnFall(a, x, y, z, id, meta, false);
        return true;
    }
    // ---- online (the server has no block world and runs no block sim): each player's game drops the gravity blocks its own edits loosen
    readonly Queue<long> _gq = new(); readonly HashSet<long> _gset = new();
    static bool OwnGravity => Net.IsClient && Game.Online;
    void GravityWake(int x, int y, int z)
    {
        if (!OwnGravity) return;
        long k = BlockArea.BKey(x, y, z); if (_gset.Add(k)) _gq.Enqueue(k);
        k = BlockArea.BKey(x, y + 1, z); if (_gset.Add(k)) _gq.Enqueue(k);
    }
    void GravityTick(BlockArea a)
    {
        if (!OwnGravity) { _gq.Clear(); _gset.Clear(); return; }
        int budget = (int)Blocks.F("world.maxFluid", 500);
        while (budget-- > 0 && _gq.Count > 0)
        {
            long k = _gq.Dequeue(); _gset.Remove(k); var (x, y, z) = BlockArea.Unkey(k);
            byte id = a.Get(x, y, z); if (Gravity(id)) FallStep(a, x, y, z, id);
        }
    }
    void SpawnFall(BlockArea a, int x, int y, int z, byte id, byte meta, bool ghost)
    {
        FallAccel = Blocks.F("sim.fallAccel", 20f); FallMax = Blocks.F("sim.fallMax", 30f);
        var f = new FallingBlock { X = x, Z = z, Y = y, Id = id, Meta = meta, Ghost = ghost, W = this, A = a };
        AddChild(f); _falling.Add(f);
    }
    /// <summary>Client: the host emptied a gravity block's cell with air under it. Draw it falling too (the real block arrives from the host).</summary>
    void GhostFall(BlockArea a, int x, int y, int z, byte old)
    {
        if (!Gravity(old) || Holds(a.Get(x, y - 1, z))) return;
        // a few per frame: a big batch of changes (joining a world) is old digging, not sand falling now
        ulong fr = Engine.GetProcessFrames(); if (fr != _ghostFrame) { _ghostFrame = fr; _ghostN = 0; } if (++_ghostN > 6) return;
        if (Player.Instance is { } pl && pl.GlobalPosition.DistanceTo(Blocks.Centre(x, y, z)) > 60f) return;
        _falling.RemoveAll(f => !IsInstanceValid(f));
        if (_falling.Count >= (int)Blocks.F("sim.maxFalling", 48)) return;
        SpawnFall(a, x, y, z, old, 0, true);
    }
    /// <summary>A falling block comes down in cell (x, y, z): into air or a fluid it becomes a block; a solid block there (one placed or landed meanwhile) puts it on top; a torch or a crop breaks it.</summary>
    internal void Land(BlockArea a, int x, int y, int z, byte id, byte meta)
    {
        if (a != Area) return;
        int l = y;
        for (int k = 0; k < 4; k++, l++)
        {
            byte c = a.Get(x, l, z);
            if (c == 0 || c == 255 || Blocks.Def(c).IsFluid) { Change(x, l, z, id, meta); FallFx(x, l, z, id, false); return; }
            if (!Blocks.Def(c).Solid) break;
        }
        FallFx(x, y, z, id, true);
    }
    static void FallFx(int x, int y, int z, byte id, bool broke)
    {
        var col = Blocks.Tint(Blocks.Def(id)); var g = new Gradient(); g.SetColor(0, new Color(col, broke ? .9f : .55f)); g.SetColor(1, new Color(col, 0));
        Vfx.Sparks(Blocks.W(x + .5f, y + (broke ? .5f : .08f), z + .5f), g, broke ? 14 : 8, broke ? 2.4f : 1.1f, .45f, .4f, broke ? -9f : -1f, false, 180f, null, broke ? .12f : .22f, "dirt");
        Sfx.Play("hit", .3f, broke ? 1.2f : .7f);
    }
    /// <summary>Leaving an area: every falling block in the air lands at once (the host's are real changes), the ghosts just go.</summary>
    void LandFalling()
    {
        var a = Area;
        foreach (var f in _falling)
        {
            if (!IsInstanceValid(f)) continue;
            if (!f.Ghost && !f.Done && a != null && f.A == a) { int s = Mathf.FloorToInt(f.Y) - 1; while (!Holds(a.Get(f.X, s, f.Z))) s--; Land(a, f.X, s + 1, f.Z, f.Id, f.Meta); }
            f.Done = true; f.QueueFree();
        }
        _falling.Clear();
    }
    /// <summary>The cube a falling block is drawn with: the block's own face materials, lit like the mesher's faces (top 1, sides .86, bottom .58).</summary>
    internal ArrayMesh FallMesh(byte id)
    {
        if (_fallMesh.TryGetValue(id, out var m)) return m;
        m = new ArrayMesh(); float s = Blocks.Size;
        var faces = new (Vector3 n, int slot, float light)[] { (Vector3.Up, 0, 1f), (Vector3.Down, 2, .58f), (Vector3.Right, 1, .86f), (Vector3.Left, 1, .86f), (Vector3.Back, 1, .86f), (Vector3.Forward, 1, .86f) };
        foreach (int slot in new[] { 0, 1, 2 })
        {
            var V = new List<Vector3>(); var N = new List<Vector3>(); var C = new List<Color>(); var I = new List<int>();
            foreach (var (n, sl, li) in faces)
            {
                if (sl != slot) continue;
                // the face's four corners on the unit cube, then wound clockwise seen from outside (Godot's front faces)
                Vector3 u = Mathf.Abs(n.Y) > .5f ? Vector3.Right : Vector3.Up, w = n.Cross(u), c0 = new Vector3(.5f, .5f, .5f) + n * .5f;
                var q = new[] { c0 - u * .5f - w * .5f, c0 + u * .5f - w * .5f, c0 + u * .5f + w * .5f, c0 - u * .5f + w * .5f };
                bool ccw = (q[1] - q[0]).Cross(q[2] - q[0]).Dot(n) > 0; int b0 = V.Count;
                foreach (var p in q) { V.Add(p * s); N.Add(n); C.Add(new Color(li, li, li)); }
                if (ccw) { I.Add(b0); I.Add(b0 + 2); I.Add(b0 + 1); I.Add(b0); I.Add(b0 + 3); I.Add(b0 + 2); }
                else { I.Add(b0); I.Add(b0 + 1); I.Add(b0 + 2); I.Add(b0); I.Add(b0 + 2); I.Add(b0 + 3); }
            }
            if (I.Count == 0) continue;
            var arr = new Godot.Collections.Array(); arr.Resize((int)Mesh.ArrayType.Max);
            arr[(int)Mesh.ArrayType.Vertex] = V.ToArray(); arr[(int)Mesh.ArrayType.Normal] = N.ToArray(); arr[(int)Mesh.ArrayType.Color] = C.ToArray(); arr[(int)Mesh.ArrayType.Index] = I.ToArray();
            m.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arr);
            int si = id * 3 + slot; var mat = si < _slots.Length ? _slots[si] : null;
            if (mat != null) m.SurfaceSetMaterial(m.GetSurfaceCount() - 1, mat);
        }
        _fallMesh[id] = m; return m;
    }

    // ---------------------------------------------------------------- bodies on the blocks
    /// <summary>
    /// A monster puppet (the host's position) put on this game's blocks: a host that has no blocks there (the online server, or a host far
    /// away) stands monsters on the smooth ground, so over a hole dug here they would float and over placed blocks sink. When the host's
    /// height is on (or just above) the smooth ground, the puppet stands on the first solid block of the column under it instead (up to
    /// sim.puppetSnap rows down), keeping any height it has in the air. Fliers, puppets the host has under the ground (its own blocks: a cave
    /// or a dug hole) and columns not drawn here are left as sent.
    /// </summary>
    public static Vector3 PuppetGround(Vector3 net, bool flier)
    {
        var w = I; var a = w?.Area;
        if (flier || w == null || a == null || a != w._over || Net.Dedicated || !Drawn(net.X, net.Z)) return net;
        float smooth = World.GroundAt(net.X, net.Z), air = net.Y - smooth;
        if (air < -.6f || air > 6f) return net;
        int x = Blocks.Cell(net.X), z = Blocks.Cell(net.Z), y = Blocks.Cell(smooth + .01f), n = (int)Blocks.F("sim.puppetSnap", 64);
        static bool Stand(byte b) { if (b == 0) return false; var d = Blocks.Def(b); return d.Solid && !d.IsFluid; }
        for (int k = 0; k < 4 * Blocks.Per; k++) { byte b = a.Get(x, y, z); if (b == 255) return net; if (!Stand(b)) break; y++; }   // up out of a block placed here
        for (int d = 0; ; d++) { if (d >= n) return net; byte b = a.Get(x, y - 1, z); if (b == 255) return net; if (Stand(b)) break; y--; }   // down a dug hole
        return new Vector3(net.X, Blocks.M(y) + (air < .6f ? 0 : air), net.Z);
    }
    /// <summary>A body of height h (metres) fits with its feet at p: no solid block in the cells it would fill (true where there are no blocks).</summary>
    public static bool Open(Vector3 p, float h = 1.6f)
    {
        var a = I?.Area; if (a == null) return true;
        int x = Blocks.Cell(p.X), z = Blocks.Cell(p.Z), y0 = Blocks.Cell(p.Y + .05f), y1 = Blocks.Cell(p.Y + h);
        for (int y = y0; y <= y1; y++) { byte b = a.Get(x, y, z); if (b != 0 && b != 255 && Blocks.Def(b).Solid && !Blocks.Def(b).IsFluid) return false; }
        return true;
    }
}

/// <summary>One falling gravity block (see BlockWorld's FallingBlock.cs part): drops down its column and lands on the first solid block.</summary>
public partial class FallingBlock : Node3D
{
    public int X, Z; public float Y; public byte Id, Meta; public bool Ghost, Done;
    internal BlockWorld W = null!; internal BlockArea A = null!;
    float _v, _wait;
    int _landY = int.MinValue;

    public override void _Ready()
    {
        AddChild(new MeshInstance3D { Mesh = W.FallMesh(Id) });
        Position = Blocks.Min(X, 0, Z) + Vector3.Up * (Y * Blocks.Size);
    }
    public override void _PhysicsProcess(double delta)
    {
        if (Done) return;
        if (W.Area != A) { Done = true; QueueFree(); return; }
        float dt = (float)delta;
        if (_landY != int.MinValue)
        {   // a ghost at rest: stays drawn until the host's block shows up in its place (or a short while)
            _wait += dt; byte c = A.Get(X, _landY, Z);
            if (c == Id || _wait > 2f) { Done = true; QueueFree(); }
            return;
        }
        _v = Mathf.Min(_v + W.FallAccel * dt, W.FallMax);
        float ny = Y - _v * dt * Blocks.Inv;
        // every top face crossed this frame, highest first: the first one that holds it is where it lands
        for (int s = Mathf.FloorToInt(Y) - 1; s >= Mathf.CeilToInt(ny) - 1; s--)
        {
            if (!BlockWorld.Holds(A.Get(X, s, Z))) continue;
            Y = s + 1; Position = Blocks.Min(X, s + 1, Z);
            if (Ghost) { _landY = s + 1; return; }
            Done = true; W.Land(A, X, s + 1, Z, Id, Meta); QueueFree(); return;
        }
        Y = ny; Position = Blocks.Min(X, 0, Z) + Vector3.Up * (Y * Blocks.Size);
    }
}
