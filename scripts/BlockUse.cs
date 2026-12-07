using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// Placed blocks you use (focus F-14, F-15): doors (2 tall, open/close with a swing, lockable by the one who placed them) and chests
/// (their own storage window, contents saved with the hero in PlayerStats.Chests, lockable the same way). Owners live in
/// PlayerStats.BlockOwners under "area|x,y,z" (a door under its lower half); the lock itself is meta bit 8 of the block, so it syncs in
/// multiplayer with the block. Locked blocks open only for their owner or the world's owner (admin = playing alone or hosting).
/// A visiting friend without the owner entry counts as a stranger. Lockpicking is focus F-25: <see cref="CanLockpick"/> is its hook.
/// </summary>
public static class BlockUse
{
    public const byte LockBit = 8;
    public static string Key(BlockArea a, int x, int y, int z) => $"{a.Key}|{x},{y},{z}";
    static BlockArea? A => BlockWorld.I?.Area;
    /// <summary>The world's owner may open anything: playing alone or hosting.</summary>
    public static bool Admin => !Net.IsClient;
    public static string Me => Game.D.Name;

    // ---------------------------------------------------------------- owners and locks
    public static bool IsDoor(byte id) => id != 0 && id != 255 && Blocks.Def(id).Shape == "door";
    public static bool IsChest(byte id) => id != 0 && id != 255 && Blocks.Def(id).Shape == "chest";
    /// <summary>The cell that carries a door's or chest's owner and lock (a door's lowest cell, the lowest x then z of its cells).</summary>
    public static Vector3I Anchor(BlockArea a, int x, int y, int z)
    {
        if (!IsDoor(a.Get(x, y, z))) return new Vector3I(x, y, z);
        var best = new Vector3I(x, y, z);
        foreach (var c in DoorCells(a, x, y, z)) if (c.Y < best.Y || (c.Y == best.Y && (c.X < best.X || (c.X == best.X && c.Z < best.Z)))) best = c;
        return best;
    }
    static string Family(byte id) { var k = Blocks.Def(id).Key; return k.EndsWith("_open") ? k[..^5] : k; }
    static readonly Vector3I[] Six = { Vector3I.Up, Vector3I.Down, Vector3I.Left, Vector3I.Right, Vector3I.Forward, Vector3I.Back };
    /// <summary>
    /// Every cell of the door at (x, y, z): a door is Blocks.Per cells wide and 2 * Per tall (1 m by 2 m at any block size; 1 x 2 cells at 1 m
    /// blocks); its cells are the joined door cells of the same kind and wall side (meta &amp; 3), at most 2 * Per * Per. Meta &amp; 4 = not the bottom row.
    /// </summary>
    public static List<Vector3I> DoorCells(BlockArea a, int x, int y, int z)
    {
        var l = new List<Vector3I>(); byte id0 = a.Get(x, y, z); if (!IsDoor(id0)) return l;
        int side = a.GetMeta(x, y, z) & 3, max = 2 * Blocks.Per * Blocks.Per; string fam = Family(id0);
        var s0 = new Vector3I(x, y, z); var q = new Queue<Vector3I>(); var seen = new HashSet<Vector3I> { s0 }; q.Enqueue(s0);
        while (q.Count > 0 && l.Count < max)
        {
            var c = q.Dequeue(); l.Add(c);
            foreach (var d in Six)
            {
                var n = c + d; if (!seen.Add(n)) continue;
                if (d.Y == 0 && ((side < 2 && d.X != 0) || (side >= 2 && d.Z != 0))) continue;   // only along the panel and up/down
                byte b = a.Get(n.X, n.Y, n.Z); if (IsDoor(b) && Family(b) == fam && (a.GetMeta(n.X, n.Y, n.Z) & 3) == side) q.Enqueue(n);
            }
        }
        return l;
    }
    /// <summary>The cells a new door placed at (x, y, z) with wall side dir fills: Per wide along its panel, 2 * Per tall (meta &amp; 4 above the bottom row).</summary>
    public static IEnumerable<(Vector3I c, bool upper)> NewDoorCells(Vector3I at, int dir)
    {
        var along = (dir & 3) < 2 ? new Vector3I(0, 0, 1) : new Vector3I(1, 0, 0);
        for (int h = 0; h < 2 * Blocks.Per; h++) for (int w = 0; w < Blocks.Per; w++) yield return (at + along * w + Vector3I.Up * h, h > 0);
    }
    public static string Owner(BlockArea a, Vector3I c) => (Game.D.BlockOwners ??= new()).GetValueOrDefault(Key(a, c.X, c.Y, c.Z), "");
    public static void SetOwner(BlockArea a, Vector3I c, string who) { if (who == "") (Game.D.BlockOwners ??= new()).Remove(Key(a, c.X, c.Y, c.Z)); else (Game.D.BlockOwners ??= new())[Key(a, c.X, c.Y, c.Z)] = who; }
    public static bool Locked(BlockArea a, Vector3I c) => (a.GetMeta(c.X, c.Y, c.Z) & LockBit) != 0;
    /// <summary>May this one open (or break) the door/chest at c? Unlocked: anyone. Locked: its owner, or an admin.</summary>
    public static bool MayOpen(BlockArea a, Vector3I c, string who, bool admin) => !Locked(a, c) || admin || (who != "" && Owner(a, c) == who);
    /// <summary>Only its owner (or an admin) may lock or unlock it; a block nobody owns (built before F-14) can be claimed by locking it.</summary>
    public static bool MayLock(BlockArea a, Vector3I c, string who, bool admin) { string o = Owner(a, c); return admin || o == "" || o == who; }
    /// <summary>F-25: whether this hero must pick the lock at c: it is locked and not theirs (even the world's owner picks other people's
    /// locks, or unlocks them in build mode). The minigame needs a lockpick in the pack (Lockpick.cs).</summary>
    public static bool CanLockpick(Vector3I c, Node3D who) => who is Player && A is { } a && Locked(a, c) && Owner(a, c) != Me;
    /// <summary>F-25: a successful pick opens the lock (it stays unlocked until its owner locks it again).</summary>
    public static void Lockpicked(Vector3I c) { if (A is { } a) SetLock(a, c, false); }
    /// <summary>Locked blocks cannot be broken by blows, spells or monsters (only their owner digs them out by hand).</summary>
    public static bool Protects(BlockArea a, int x, int y, int z) { byte id = a.Get(x, y, z); return (IsDoor(id) || IsChest(id)) && Locked(a, Anchor(a, x, y, z)); }

    /// <summary>Sets or clears the lock on a door (both halves) or a chest.</summary>
    public static void SetLock(BlockArea a, Vector3I c, bool on)
    {
        var w = BlockWorld.I; if (w == null) return;
        void One(Vector3I p) { byte id = a.Get(p.X, p.Y, p.Z); if (!IsDoor(id) && !IsChest(id)) return; byte m = a.GetMeta(p.X, p.Y, p.Z); w.Change(p.X, p.Y, p.Z, id, (byte)(on ? m | LockBit : m & ~LockBit)); }
        if (IsDoor(a.Get(c.X, c.Y, c.Z))) foreach (var p in DoorCells(a, c.X, c.Y, c.Z)) One(p); else One(c);
        Sfx.Play("lock", .8f, on ? .9f : 1.15f);
    }

    /// <summary>Just placed by this hero: they own it.</summary>
    public static void Placed(BlockArea a, int x, int y, int z, string who) { byte id = a.Get(x, y, z); if (IsDoor(id) || IsChest(id)) SetOwner(a, Anchor(a, x, y, z), who); }
    /// <summary>A door or chest went away (dug, blown up, burnt): forget its owner; a chest spills what it held.</summary>
    public static void Gone(BlockArea a, int x, int y, int z, byte oldId, byte oldMeta)
    {
        var d = Game.D; string k = Key(a, x, y, z);
        if ((oldMeta & 4) == 0) d.BlockOwners?.Remove(k);
        if (Blocks.Def(oldId).Shape != "chest" || d.Chests == null || !d.Chests.TryGetValue(k, out var items)) return;
        d.Chests.Remove(k); var at = Blocks.W(x + .5f, y + .6f, z + .5f);
        foreach (var it in items) Loot.Drop(at, item: it);
        if (items.Count > 0) Ui.Note($"The chest spills {items.Count} item{(items.Count == 1 ? "" : "s")}", Ui.Dim);
    }

    // ---------------------------------------------------------------- doors
    public static bool IsOpen(byte id) => Blocks.Def(id).Key.EndsWith("_open");
    /// <summary>The same door in the other state (door &lt;-&gt; door_open), 0 if the data has no twin.</summary>
    public static byte Twin(byte id) { var k = Blocks.Def(id).Key; return Blocks.Id(k.EndsWith("_open") ? k[..^5] : k + "_open"); }

    /// <summary>Opens or closes the door at (x, y, z), both halves, with the swing and its sound. False when there is nothing to change.</summary>
    public static bool SetDoor(BlockArea a, int x, int y, int z, bool open)
    {
        var w = BlockWorld.I; if (w == null) return false;
        var c = Anchor(a, x, y, z); byte lid = a.Get(c.X, c.Y, c.Z);
        if (!IsDoor(lid) || IsOpen(lid) == open) return false;
        byte nid = Twin(lid); if (nid == 0) return false;
        foreach (var p in DoorCells(a, c.X, c.Y, c.Z))
        {
            byte id = a.Get(p.X, p.Y, p.Z); if (!IsDoor(id)) continue; byte m = a.GetMeta(p.X, p.Y, p.Z);
            DoorSwing.Start(a, p.X, p.Y, p.Z, nid, m);
            w.Change(p.X, p.Y, p.Z, nid, m);
        }
        bool iron = Blocks.Def(lid).Sound == "iron";
        Sfx.Play(iron ? "door_iron" : open ? "door_open" : "door_close", .8f, iron ? (open ? 1f : .85f) : 1f);
        return true;
    }
    /// <summary>The hero (or anyone named who) uses a door: null when it opened/closed, else why not.</summary>
    public static string? UseDoor(BlockArea a, int x, int y, int z, string who, bool admin)
    {
        var c = Anchor(a, x, y, z);
        if (!MayOpen(a, c, who, admin)) { Sfx.Play("lock", .6f, .7f); return $"Locked{(Owner(a, c) is { Length: > 0 } o ? " by " + o : "")}"; }
        SetDoor(a, x, y, z, !IsOpen(a.Get(c.X, c.Y, c.Z)));
        return null;
    }
    /// <summary>A closed door in a walker's way (the cell ahead at its feet or knees), or null.</summary>
    public static Vector3I? DoorAhead(Vector3 feet, Vector3 dir, float reach = .65f)
    {
        var a = A; if (a == null) return null; var p = feet + dir * reach;
        foreach (float h in new[] { .3f, 1.2f })
        {
            int x = Blocks.Cell(p.X), y = Blocks.Cell(feet.Y + h), z = Blocks.Cell(p.Z); byte id = a.Get(x, y, z);
            if (IsDoor(id) && !IsOpen(id)) return Anchor(a, x, y, z);
        }
        return null;
    }

    // ---------------------------------------------------------------- chests
    public static List<Item> ChestItems(string key) { var d = Game.D.Chests ??= new(); if (!d.TryGetValue(key, out var l)) d[key] = l = new List<Item>(); return l; }
    /// <summary>The hero opens the chest at c: its window, or a note why not.</summary>
    public static void OpenChest(BlockArea a, Vector3I c)
    {
        if (!MayOpen(a, c, Me, Admin)) { Sfx.Play("lock", .6f, .7f); Ui.Note($"Locked{(Owner(a, c) is { Length: > 0 } o ? " by " + o : "")}", new Color(1f, .6f, .5f)); return; }
        Sfx.Play("chest_open", .8f);
        var def = Blocks.Def(a.Get(c.X, c.Y, c.Z));
        Wayside.FillChest(Key(a, c.X, c.Y, c.Z));   // F-33: a roadside loot chest fills the first time it is opened
        Ui.I?.OpenChest(Key(a, c.X, c.Y, c.Z), def.Name, Math.Max(1, def.Capacity));
    }
}

/// <summary>A door half swinging open or shut over a quarter second (the chunk mesh leaves that cell out meanwhile, BlockMesher.Hidden).</summary>
public partial class DoorSwing : Node3D
{
    public const float Dur = .25f;
    /// <summary>Captures: every swing holds at this fraction (0..1) instead of finishing; below 0 = normal.</summary>
    public static float Hold = -1f;
    static readonly Dictionary<long, DoorSwing> _live = new();
    public static int LiveCount => _live.Count;
    BlockArea _a = null!; int _x, _z; long _key; float _t, _from, _delta;

    // the panel's line in the cell for a wall side (0 +X, 1 -X, 2 +Z, 3 -Z): x or z of its middle
    static float Line(int dir) => dir switch { 0 => .94f, 1 => .06f, 2 => .94f, _ => .06f };
    static int OpenDir(int dir) => dir switch { 0 => 2, 2 => 1, 1 => 3, _ => 0 };   // the same 90 degree turn as BlockMesher
    static Vector2 Mid(int dir) => dir < 2 ? new Vector2(Line(dir), .5f) : new Vector2(.5f, Line(dir));

    /// <summary>Starts the swing of the half at (x, y, z) that becomes block toId (meta keeps the wall side).</summary>
    public static void Start(BlockArea a, int x, int y, int z, byte toId, byte meta)
    {
        var w = BlockWorld.I; if (w == null || !BlockWorld.Enabled) return;
        long key = BlockArea.BKey(x, y, z);
        if (_live.TryGetValue(key, out var old) && IsInstanceValid(old)) old.Finish();
        int dc = meta & 3, dop = OpenDir(dc); bool opening = BlockUse.IsOpen(toId);
        var hinge = new Vector2(dc < 2 ? Line(dc) : Line(dop), dc < 2 ? Line(dop) : Line(dc));
        float Yaw(Vector2 m) { var d = m - hinge; return Mathf.Atan2(-d.X, -d.Y); }
        float aC = Yaw(Mid(dc)), aO = Yaw(Mid(dop));
        var s = new DoorSwing { _a = a, _x = x, _z = z, _key = key, Position = Blocks.W(x + hinge.X, y, z + hinge.Y), Scale = Vector3.One * Blocks.Size, Name = "DoorSwing" };   // built in block units, scaled to the block size
        s._from = opening ? aC : aO; s._delta = Mathf.Wrap((opening ? aO : aC) - s._from, -Mathf.Pi, Mathf.Pi);
        s.Rotation = new Vector3(0, s._from, 0);
        var def = Blocks.Def(toId); var mat = PanelMat(toId);
        s.AddChild(new MeshInstance3D { Mesh = Box(new Vector3(.12f, 1f, 1f)), MaterialOverride = mat, Position = new Vector3(0, .5f, -.44f) });
        if ((meta & 4) == 0) s.AddChild(new MeshInstance3D { Mesh = Box(new Vector3(.22f, .08f, .08f)), MaterialOverride = mat, Position = new Vector3(0, .94f, -.78f) });   // the handle
        w.AddChild(s); _live[key] = s;
        BlockMesher.Hidden[key] = 1;
    }
    // the door's own side material (as in the chunk mesh, which multiplies per-vertex light): the boxes carry a vertex colour like the mesher's faces
    static Material? PanelMat(byte id) => Blocks.Material(Blocks.Def(id), Blocks.Face.Side);
    static ArrayMesh Box(Vector3 size)   // made per swing (24 vertices; a static cache would outlive the renderer at exit)
    {
        var arr = new BoxMesh { Size = size }.SurfaceGetArrays(0);
        var nrm = (Vector3[])arr[(int)Mesh.ArrayType.Normal]; var cols = new Color[nrm.Length];
        for (int i = 0; i < cols.Length; i++) { float l = nrm[i].Y > .5f ? 1f : nrm[i].Y < -.5f ? .58f : .86f; cols[i] = new Color(l, l, l); }
        arr[(int)Mesh.ArrayType.Color] = cols;
        var m = new ArrayMesh(); m.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arr); return m;
    }
    public override void _Process(double delta)
    {
        _t += (float)delta / Dur;
        float k = Hold >= 0 ? Hold : Mathf.Min(1f, _t), e = 1f - (1f - k) * (1f - k);   // eases out: a push, then it settles
        Rotation = new Vector3(0, _from + _delta * e, 0);
        if (Hold < 0 && _t >= 1f) Finish();
    }
    void Finish()
    {
        BlockMesher.Hidden.TryRemove(_key, out _); _live.Remove(_key);
        if (_a.ChunkAt(_x, _z) is { } c) BlockWorld.I?.MarkDirty(_a, c);
        QueueFree();
    }
    /// <summary>Captures: ends every swing at once (after a held frame).</summary>
    public static void FinishAll() { foreach (var s in _live.Values.ToList()) if (IsInstanceValid(s)) s.Finish(); _live.Clear(); }
}

/// <summary>
/// Walking over the blocks without jumping (focus F-16; 2026-12-04: a whole 1 m block): the hero, monsters and pets step up ledges up to
/// game.move.stepMax (stairs, slabs, whole blocks) in <see cref="StepUp"/> and follow drops up to stepDownMax down (floor snap) without
/// falling; villagers walk the block surface (<see cref="GroundY"/>), stairs and slabs included.
/// </summary>
public static class BlockStep
{
    /// <summary>Top (metres) of what one can stand on in block (x, y, z) at the world point (px, pz), or null (air, fluid, doors, fences, torches).</summary>
    public static float? TopAt(BlockArea a, int x, int y, int z, float px, float pz)
    {
        byte id = a.Get(x, y, z); if (id == 0 || id == 255) return null; var d = Blocks.Def(id); if (!d.Solid || d.IsFluid) return null;
        byte m = a.GetMeta(x, y, z); float bs = Blocks.Size;   // the answer is in metres; px, pz are metres
        switch (d.Shape)
        {
            case "slab": return (y + ((m & 4) != 0 ? 1f : .5f)) * bs;
            case "stairs":
            {
                if ((m & 4) != 0) return (y + 1f) * bs;   // upside down: flat on top
                float lx = px * Blocks.Inv - x, lz = pz * Blocks.Inv - z;
                bool high = (m & 3) switch { 0 => lx >= .5f, 1 => lx < .5f, 2 => lz >= .5f, _ => lz < .5f };
                return (y + (high ? 1f : .5f)) * bs;
            }
            case "chest": return (y + .86f) * bs;
            case "": return (y + 1f) * bs;
            default: return null;
        }
    }
    static bool Blocks_(BlockArea a, int x, int y, int z) { byte b = a.Get(x, y, z); if (b == 0 || b == 255) return false; var d = Blocks.Def(b); return d.Solid && !d.IsFluid; }

    /// <summary>Highest ledge (m) walked up without a jump, like a stair (data/tuning.json game.move.stepMax): one whole 1 m block.</summary>
    public static float Max => Tune.F("move.stepMax", 1.05f);
    /// <summary>Seconds the drawn body takes to rise over a step (or sink after a step down); the physics body moves at once.</summary>
    public static float Time => Mathf.Max(.02f, Tune.F("move.stepTime", .22f));
    /// <summary>Seconds the drawn body takes to settle after a walk down a ledge (game.move.stepDownTime).</summary>
    public static float DownTime => Mathf.Max(.02f, Tune.F("move.stepDownTime", .18f));
    /// <summary>Deepest drop (m) the feet follow down while walking (floor snap) instead of falling: no fall clip, no landing for one block.</summary>
    public static float DownMax => Mathf.Max(.1f, Tune.F("move.stepDownMax", 1.05f));

    static readonly Dictionary<ulong, float> _radius = new();
    /// <summary>The body's capsule radius (cached): the probe has to reach past the capsule's side to find the ledge it is pressed against.</summary>
    static float RadiusOf(CharacterBody3D b)
    {
        ulong id = b.GetInstanceId(); if (_radius.TryGetValue(id, out var r)) return r;
        r = .4f; foreach (var c in b.GetChildren()) if (c is CollisionShape3D { Shape: CapsuleShape3D cap }) { r = cap.Radius; break; }
        if (_radius.Count > 4096) _radius.Clear(); _radius[id] = r; return r;
    }

    /// <summary>
    /// Walking into a ledge up to <see cref="Max"/> high (a whole block, a stair, a slab) with headroom over it: the body is put on top at once,
    /// like climbing a stair, no jump (the caller eases its drawn model up over <see cref="Time"/> with a <see cref="StepEase"/>). Probes the
    /// way it moves just past the capsule's side, at its middle and both shoulders; a wall higher than a step straight ahead stops it.
    /// Returns the rise (0 = none).
    /// </summary>
    public static float StepUp(CharacterBody3D body, Vector3 v, float reach = .42f, float height = 1.75f)
    {
        if (!body.IsOnFloor() || v.Y > .1f || BlockWorld.I?.Area is not { } a) return 0;
        var hv = new Vector3(v.X, 0, v.Z); if (hv.LengthSquared() < .25f) return 0;
        var fwd = hv.Normalized(); var side = new Vector3(-fwd.Z, 0, fwd.X);
        float rad = RadiusOf(body), feet = body.GlobalPosition.Y, max = Max; reach = Mathf.Max(reach, rad + .14f);
        // the body's own column needs the headroom for the rise too (no lifting the head into a ceiling)
        var o = body.GlobalPosition;
        float? Probe(Vector3 p, out bool wall)
        {
            wall = false;
            int cx = Blocks.Cell(p.X), cy = Blocks.Cell(feet + .05f), cz = Blocks.Cell(p.Z);
            if (TopAt(a, cx, cy, cz, p.X, p.Z) is not float top) { wall = Blocks_(a, cx, cy, cz); return null; }
            float rise = top - feet; if (rise < .04f) return null;
            if (rise > max) { wall = true; return null; }
            for (int y = Mathf.CeilToInt((top - .01f) * Blocks.Inv); y <= Blocks.Cell(top + height); y++) if (Blocks_(a, cx, y, cz)) { wall = true; return null; }
            return rise;
        }
        float? got = Probe(o + fwd * reach, out bool wallAhead);
        if (got == null && !wallAhead)
            foreach (float s in new[] { .7f, -.7f }) if (Probe(o + fwd * reach + side * rad * s, out _) is float r2) { got = r2; break; }
        if (got is not float up) return 0;
        for (int y = Blocks.Cell(feet + height); y <= Blocks.Cell(feet + height + up); y++) if (Blocks_(a, Blocks.Cell(o.X), y, Blocks.Cell(o.Z))) return 0;
        body.GlobalPosition += Vector3.Up * (up + .01f);
        return up + .01f;
    }

    /// <summary>
    /// A step up ahead, not reached yet: the rise of the first ledge between the step reach and <paramref name="look"/> metres past it (with
    /// headroom), and in <paramref name="frac"/> how close it is (0 at the far end, 1 at the point StepUp fires). The hero's drawn model starts
    /// rising before the body steps (Player.StepLift), so its legs never sink into the block it climbs (2026-12-06, the owner: "the player is
    /// slipping through blocks"). 0 = no step ahead.
    /// </summary>
    public static float Ahead(CharacterBody3D body, Vector3 v, float reach, float look, float height, out float frac)
    {
        frac = 0;
        if (look < .02f || !body.IsOnFloor() || v.Y > .1f || BlockWorld.I?.Area is not { } a) return 0;
        var hv = new Vector3(v.X, 0, v.Z); if (hv.LengthSquared() < .25f) return 0;
        var fwd = hv.Normalized(); float rad = RadiusOf(body), feet = body.GlobalPosition.Y, max = Max; reach = Mathf.Max(reach, rad + .14f);
        var o = body.GlobalPosition; var side = new Vector3(-fwd.Z, 0, fwd.X);
        // along the middle and both shoulders, like StepUp (a diagonal approach steps from a shoulder first)
        float best = 0; frac = 0;
        foreach (float sOff in new[] { 0f, .7f, -.7f })
        {
            float r1 = Lane(o + side * rad * sOff, out float f1);
            if (r1 > 0 && f1 > frac) { best = r1; frac = f1; }
        }
        return best;
        float Lane(Vector3 o2, out float fr)
        {
        fr = 0;
        for (float s = reach; s <= reach + look; s += .08f)
        {
            var p = o2 + fwd * s; int cx = Blocks.Cell(p.X), cy = Blocks.Cell(feet + .05f), cz = Blocks.Cell(p.Z);
            if (TopAt(a, cx, cy, cz, p.X, p.Z) is not float top) { if (Blocks_(a, cx, cy, cz)) return 0; continue; }
            float rise = top - feet; if (rise < .04f) continue;
            if (rise > max) return 0;
            for (int y = Mathf.CeilToInt((top - .01f) * Blocks.Inv); y <= Blocks.Cell(top + height); y++) if (Blocks_(a, cx, y, cz)) return 0;
            for (int y = Blocks.Cell(feet + height); y <= Blocks.Cell(feet + height + rise); y++) if (Blocks_(a, Blocks.Cell(o.X), y, Blocks.Cell(o.Z))) return 0;
            fr = 1f - (s - reach) / look; return rise;
        }
        return 0;
        }
    }

    /// <summary>
    /// After a move: the body just walked off a ledge (on the floor before, not now, not going up) and the block ground under it is at most
    /// <see cref="DownMax"/> below: it is sent down at game.move.stepDownSpeed like the next stair, instead of a slow fall that plays the fall
    /// clip (the capsule's round bottom rolls off a block edge, so the floor snap alone cannot follow it). Returns the drop (0 = none).
    /// </summary>
    public static float StickDown(CharacterBody3D b, bool wasFloor)
    {
        if (!wasFloor || b.IsOnFloor() || b.Velocity.Y > .1f || BlockWorld.I?.Area is not { } a) return 0;
        var p = b.GlobalPosition; int cx = Blocks.Cell(p.X), cz = Blocks.Cell(p.Z); float max = DownMax;
        for (int y = Blocks.Cell(p.Y - .02f); y >= Blocks.Cell(p.Y - max - .05f); y--)
        {
            if (TopAt(a, cx, y, cz, p.X, p.Z) is float top)
            {
                float d = p.Y - top; if (d < .03f || d > max + .05f) return 0;
                b.Velocity = b.Velocity with { Y = -Mathf.Max(2f, Tune.F("move.stepDownSpeed", 9f)) };
                return d;
            }
            if (Blocks_(a, cx, y, cz)) return 0;
        }
        return 0;
    }

    /// <summary>
    /// Where a walker whose feet are at height feet stands at (x, z): the block surface there within a step up of <see cref="Max"/> (or any drop down to
    /// 3 blocks), or the smooth ground outside the block square. Null when the way is blocked (a wall, a closed door, no headroom).
    /// </summary>
    public static float? GroundY(float x, float z, float feet, float height = 1.7f)
    {
        var a = BlockWorld.I?.Area;
        if (a == null || !BlockWorld.Drawn(x, z)) return World.GroundAt(x, z);
        float max = Max; int bx = Blocks.Cell(x), bz = Blocks.Cell(z), start = Blocks.Cell(feet + max);
        for (int y = start; y >= start - 4 * Blocks.Per; y--)
        {
            byte b = a.Get(bx, y, bz); if (b == 255) return World.GroundAt(x, z);
            if (TopAt(a, bx, y, bz, x, z) is float top)
            {
                if (top - feet > max + .02f) return null;   // too high a step (game.move.stepMax: one whole block)
                for (int hy = Math.Max(y + 1, Blocks.Cell(top + .01f)); hy <= Blocks.Cell(top + height); hy++) if (Blocks_(a, bx, hy, bz)) return null;
                return top;
            }
            if (Blocks_(a, bx, y, bz)) return null;   // a fence, a closed door: in the way
        }
        return null;
    }
}

/// <summary>
/// Buckets (data/blocks_farm.json items; materials in data/gather.json): an empty bucket in the pack (wooden: water only, iron: water and
/// lava) takes a water or lava source block under the reticle (Interact; the block goes, the bucket is full: "bucket_wood_water",
/// "bucket_water", "bucket_lava"); a full one pours its source back onto the face of an aimed block (Interact in mining mode where the
/// block has no other use), and the bucket is empty again. Cows and goats fill nothing: milking keeps the bucket and gives milk (Ranch.cs).
/// 2026-12-06: used only in hand, from the build hotbar's bucket slot (BuilderBox.BucketKey, PlayerBlocks.BucketInput); never from the pack.
/// The usual edit rules apply (dungeons, arena, town zones, the online server's no-dig rule).
/// </summary>
public static class Buckets
{
    public const string Wood = "bucket_wood", Iron = "bucket_iron", WoodWater = "bucket_wood_water", Water = "bucket_water", Lava = "bucket_lava";
    static Dictionary<string, int> M => Game.D.Mats;
    public static bool HasEmpty => M.GetValueOrDefault(Wood) > 0 || M.GetValueOrDefault(Iron) > 0;
    static readonly string[] All = { Wood, Iron, WoodWater, Water, Lava };
    /// <summary>Any bucket at all, empty or full (the build hotbar's bucket slot stays while true).</summary>
    public static bool Owned => All.Any(k => M.GetValueOrDefault(k) > 0);
    /// <summary>A bucket is in hand: build mode with the build hotbar's bucket slot chosen (filling, pouring and milking need it).</summary>
    public static bool InHand => Player.BuildMode && Player.Instance is { } p && p.HotbarKeys is { } ks && p.HotbarSel >= 0 && p.HotbarSel < ks.Count && ks[p.HotbarSel] == BuilderBox.BucketKey;
    /// <summary>How many buckets, empty and full.</summary>
    public static int Count => All.Sum(k => M.GetValueOrDefault(k));
    /// <summary>The bucket the slot shows in hand: a full one first (what Use pours), else an empty one (iron before wood); "" = none.</summary>
    public static string Shown => Full != "" ? Full : M.GetValueOrDefault(Iron) > 0 ? Iron : M.GetValueOrDefault(Wood) > 0 ? Wood : "";
    /// <summary>"2 Iron Bucket, 1 Bucket of Water" for tooltips.</summary>
    public static string Describe => string.Join(", ", All.Where(k => M.GetValueOrDefault(k) > 0).Select(k => $"{M[k]} {GatherDb.Mat(k).Name}"));
    /// <summary>The full bucket that would be poured (water before lava), or "".</summary>
    public static string Full => M.GetValueOrDefault(WoodWater) > 0 ? WoodWater : M.GetValueOrDefault(Water) > 0 ? Water : M.GetValueOrDefault(Lava) > 0 ? Lava : "";
    static void Swap(string from, string to) { var m = M; m[from] = m.GetValueOrDefault(from) - 1; if (m[from] <= 0) m.Remove(from); m[to] = m.GetValueOrDefault(to) + 1; }

    /// <summary>The first fluid source cell under the reticle before anything solid, within reach (block units), or null.</summary>
    public static Vector3I? SourceAim(Player p, float reach = 4.2f)
    {
        var a = BlockWorld.I?.Area; if (a == null || BlockAim.Ray(p.GetViewport()) is not { } r) return null;
        var eye = p.GlobalPosition + Vector3.Up * 1.5f; float start = Mathf.Max(0, (eye - r.o).Dot(r.d) - .5f);   // from about the hero on, not from the camera
        for (float t = start; t < start + reach + .6f; t += .08f)
        {
            var w = r.o + r.d * t; if (w.DistanceTo(eye) > reach) { if (t > start + 1f) break; continue; }
            int x = Blocks.Cell(w.X), y = Blocks.Cell(w.Y), z = Blocks.Cell(w.Z); byte id = a.Get(x, y, z);
            if (id == 0) continue; if (id == 255) return null;
            var d = Blocks.Def(id);
            if (d.IsFluid) { byte m = a.GetMeta(x, y, z); if ((m & 7) == 0 && (m & BlockWorld.Falling) == 0) return new Vector3I(x, y, z); continue; }
            if (d.Solid) return null;
        }
        return null;
    }
    /// <summary>The prompt text for filling at this source, or null when no bucket in the pack can take it.</summary>
    public static string? FillPrompt(BlockArea a, Vector3I c)
    {
        byte id = a.Get(c.X, c.Y, c.Z); var m = M;
        if (id == Blocks.Water) return m.GetValueOrDefault(Wood) > 0 || m.GetValueOrDefault(Iron) > 0 ? "Fill a bucket with water" : null;
        if (id == Blocks.Lava) return m.GetValueOrDefault(Iron) > 0 ? "Fill the iron bucket with lava" : m.GetValueOrDefault(Wood) > 0 ? "A wooden bucket would burn: lava needs an iron bucket" : null;
        return null;
    }
    static string? Why(BlockArea a, int x, int y, int z)
    {
        if (BlockFx.NoEdit() is { } no) return no;
        if (TownZones.Deny(x, z) is { } town) return town;
        if (OnlineRules.DenyDig(a, x, y, z) is { } on) return on;
        return a.Gen.Protected(x, y, z) ? "This ground is protected" : null;
    }
    public static void Fill(BlockArea a, Vector3I c)
    {
        byte id = a.Get(c.X, c.Y, c.Z); var w = BlockWorld.I; if (w == null) return; var m = M;
        bool water = id == Blocks.Water, lava = id == Blocks.Lava; if (!water && !lava) return;
        if (lava && m.GetValueOrDefault(Iron) <= 0) { Ui.Note("Lava needs an iron bucket", new Color(1f, .6f, .5f)); return; }
        if (Why(a, c.X, c.Y, c.Z) is { } no) { Ui.Note(no, new Color(1f, .6f, .5f)); return; }
        string from = lava || m.GetValueOrDefault(Wood) <= 0 ? Iron : Wood, to = lava ? Lava : from == Wood ? WoodWater : Water;
        if (!w.Change(c.X, c.Y, c.Z, 0)) return;
        Swap(from, to); Sfx.Play("splash", .6f, lava ? .7f : 1.1f);
        Ui.Note($"Filled: {GatherDb.Mat(to).Name}", GatherDb.Mat(to).Col.Lightened(.3f)); Game.Notify();
    }
    /// <summary>The prompt for pouring the carried bucket into the cell in front of face n of block b, or null when there is none to pour or no room.</summary>
    public static string? PourPrompt(BlockArea a, Vector3I b, Vector3I n)
    {
        string f = Full; if (f == "") return null; var c = b + n; byte cur = a.Get(c.X, c.Y, c.Z);
        if (cur != 0) return null;
        return f == Lava ? "Pour out the lava" : "Pour out the water";
    }
    public static void Pour(BlockArea a, Vector3I b, Vector3I n)
    {
        string f = Full; var w = BlockWorld.I; if (f == "" || w == null) return; var c = b + n;
        if (BlockFx.CanPlace(c.X, c.Y, c.Z) is { } why) { Ui.Note(why, new Color(1f, .6f, .5f)); return; }
        if (Why(a, c.X, c.Y, c.Z) is { } no) { Ui.Note(no, new Color(1f, .6f, .5f)); return; }
        byte id = f == Lava ? Blocks.Lava : Blocks.Water; if (id == 0 || !w.Change(c.X, c.Y, c.Z, id, 0)) return;
        Swap(f, f == WoodWater ? Wood : Iron); Sfx.Play("splash", .6f, f == Lava ? .7f : 1f);
        Game.Notify();
    }
}

/// <summary>
/// The drawn body over a step (<see cref="BlockStep"/>): the physics body moves up (or snaps down) at once, the model is drawn Off metres lower
/// (higher after a step down) and catches up over game.move.stepTime with an ease-out, so the model and camera climb instead of popping.
/// </summary>
public struct StepEase
{
    float _from, _t, _dur;
    /// <summary>Metres the model is drawn below the body right now (negative after a step down).</summary>
    public float Off;
    /// <summary>0..1 over a step up (a sine bump: 0 at both ends, 1 half way), 0 otherwise: the knee and hip flex (HeroPose.StepDip).</summary>
    public float Dip;
    public void Add(float d)
    {
        Off = Mathf.Clamp(Off + d, -1.6f, 1.6f); _from = Off; _t = 0;
        _dur = Off > 0 ? BlockStep.Time : BlockStep.DownTime;
    }
    public float Tick(float dt)
    {
        if (_from == 0) { Dip = 0; return Off = 0; }
        // 2026-12-06 (the owner: "moving up blocks is too snappy and quick, should be more fluid and natural"): longer (stepTime 0.22) and
        // half smoothstep, half ease-out: the rise starts gently instead of at full speed, and settles softly at the top
        _t += dt; float k = Mathf.Clamp(_t / Mathf.Max(.02f, _dur), 0, 1);
        float e = .5f * k * k * (3f - 2f * k) + .5f * (1f - (1f - k) * (1f - k));
        Off = _from * (1f - e); Dip = _from > 0 ? Mathf.Sin(k * Mathf.Pi) : 0f;
        if (k >= 1) { _from = 0; Off = 0; Dip = 0; }
        return Off;
    }
}
