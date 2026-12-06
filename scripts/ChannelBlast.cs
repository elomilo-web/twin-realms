using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// A full-channel damage spell tearing the land where it lands (the owner, 2026-12-05: "fully charged damage spells will have the ability to
/// destroy terrain, blocks and trees"). This is the one exception to A-08 ("spells don't destroy blocks"), and only for a FULL channel.
/// A crater (data/channel.json "blast": a ragged sphere, but only blast.depth layers deep from the surface it hits, see Gather) is carved out
/// from the middle outwards over a few frames; trees in it are felled. Every block goes
/// through the same rules as digging by hand (BlockFx.Dig): nothing in a dungeon or the arena, never bedrock, protected ground, a town zone, a
/// locked door or chest; blocks a player placed are spared (blast.spareBuilt); online each change goes to the server through
/// BlockWorld.Change like a mined block, and the server judges it (BlockAudit.Judge). The floor under every hero is kept (blast.guard).
/// The impact frame and shake are ChannelFx.Impact, here and (NetChannel) on every friend's game nearby.
/// </summary>
public partial class ChannelBlast : Node
{
    Vector3 _c, _dir = Vector3.Down; float _r; readonly List<Vector3I> _cells = new(); int _i, _removed;

    /// <summary>A blast at pos of radius r metres in the spell's colour: the impact for everyone near, then the land and trees. dir = the way
    /// the blast travels into the land (a missile's flight, a beam's line); left out it is straight down, as for strikes and novas on the ground.</summary>
    public static void At(Vector3 pos, float r, Color col, Vector3 dir = default)
    {
        if (r <= 0 || Game.Root == null) return;
        ChannelFx.Impact(pos, r, col);
        if (Net.Active) Net.I?.ChanImpact(pos, r, col);
        if (BlockFx.NoEdit() != null) return;   // A-07: dungeons and the arena are never torn up
        if (SpellChannel.FellTrees) Fell(pos, r);
        if (BlockWorld.I?.Area == null) return;
        var b = new ChannelBlast { Name = "ChannelBlast", _c = pos, _r = r, _dir = dir.LengthSquared() > 1e-4f ? dir.Normalized() : Vector3.Down };
        b.Gather(BlockWorld.I!.Area!); if (b._cells.Count > 0) Game.Root.AddChild(b); else b.Free();
    }

    /// <summary>The cells to remove, nearest first (the hole opens outwards), with a ragged rim. The owner (2026-12-05): "fully channled spells
    /// can only break up 2 two layers deep of blocks", so this is a crater, not a sphere: the blast's direction is snapped to its main axis and
    /// every line of cells along it is walked from the blast's side; from the first solid cell met (the exposed surface) only blast.depth cells
    /// are taken, and only those inside the ragged sphere. Air and fluid are walked through; anything else (bedrock, unloaded) is a surface too.</summary>
    void Gather(BlockArea a)
    {
        float s = Blocks.Size, r = _r; var lo = Blocks.Cell(_c - Vector3.One * r); var hi = Blocks.Cell(_c + Vector3.One * r);
        int depth = SpellChannel.BlastDepth;
        var ad = new Vector3(Mathf.Abs(_dir.X), Mathf.Abs(_dir.Y), Mathf.Abs(_dir.Z));
        int ax = ad.Y >= ad.X && ad.Y >= ad.Z ? 1 : ad.X >= ad.Z ? 0 : 2, step = _dir[ax] >= 0 ? 1 : -1;
        int u = ax == 0 ? 1 : 0, v = ax == 2 ? 1 : 2;   // the two axes across the march
        var l = new List<(float d, Vector3I c)>();
        for (int i = lo[u]; i <= hi[u]; i++) for (int j = lo[v]; j <= hi[v]; j++)
        {
            int taken = -1;   // -1 = no surface met yet; then the count of layers walked since it
            for (int k = step > 0 ? lo[ax] : hi[ax]; k >= lo[ax] && k <= hi[ax] && taken < depth; k += step)
            {
                var c = new Vector3I(); c[ax] = k; c[u] = i; c[v] = j;
                if (taken < 0)
                {
                    byte id = a.Get(c.X, c.Y, c.Z); if (id == 0 || (id != 255 && Blocks.Def(id).IsFluid)) continue;
                    taken = 0;
                }
                taken++;
                float d = Blocks.Centre(c.X, c.Y, c.Z).DistanceTo(_c);
                float rim = r * (.86f + .14f * Hash(c.X, c.Y, c.Z));   // a ragged edge, the same every time for the same cell
                if (d <= rim + s * .25f) l.Add((d, c));
            }
        }
        l.Sort((x, y) => x.d.CompareTo(y.d));
        foreach (var (_, c) in l) _cells.Add(c);
    }
    static float Hash(int x, int y, int z) { uint h = (uint)(x * 73856093) ^ (uint)(y * 19349663) ^ (uint)(z * 83492791); h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15; return (h & 1023) / 1023f; }

    public override void _Process(double delta)
    {
        var w = BlockWorld.I; var a = w?.Area;
        if (w == null || a == null || BlockFx.NoEdit() != null) { QueueFree(); return; }
        var heroes = HeroFeet(); bool spare = SpellChannel.SpareBuilt; float drop = SpellChannel.DropShare, guard = SpellChannel.Guard + Blocks.Size * .5f;
        int bedTop = Blocks.MinY + Mathf.Max(1, (int)Blocks.F("world.bedrock", 2));
        for (int n = SpellChannel.CellsPerFrame; n > 0 && _i < _cells.Count; n--)
        {
            var c = _cells[_i++]; int x = c.X, y = c.Y, z = c.Z;
            byte id = a.Get(x, y, z); if (id == 0 || id == 255) continue;
            var def = Blocks.Def(id);
            // the rules of digging by hand (BlockFx.Dig), plus: never a door or chest, never what a player built
            if (!def.Breakable || def.IsFluid || a.Gen.Protected(x, y, z)) continue;
            if (id == Blocks.Bedrock || a.BedrockRow(y) || y < bedTop) continue;
            if (TownZones.Blocks(x, z) || OnlineRules.DenyDig(a, x, y, z) != null) continue;
            if (def.Shape is "door" or "chest" || BlockUse.Protects(a, x, y, z)) continue;
            if (spare && a.Diff.TryGetValue(BlockArea.BKey(x, y, z), out ushort v) && (v & 255) != 0) continue;
            var cc = Blocks.Centre(x, y, z); bool under = false;
            foreach (var f in heroes) if (cc.Y < f.Y + .2f && new Vector2(cc.X - f.X, cc.Z - f.Z).Length() < guard) { under = true; break; }
            if (under) continue;
            if (!w.Change(x, y, z, 0)) continue;
            _removed++;
            if (drop > 0 && GD.Randf() < drop) { string item = Blocks.DropItem(def.Drops); if (item != "") GatherDb.Give(item, 1, cc); }
            if (_removed % 6 == 1)
            {   // rubble flies from a share of the blocks (all of them would be thousands of particles)
                var col = Blocks.Tint(def); var g = new Gradient(); g.SetColor(0, col); g.SetColor(1, new Color(col, 0));
                Vfx.Sparks(cc, g, 6, 5f, .5f, .5f, -12f, false, 180f, null, .14f, "dirt");
            }
        }
        if (_i >= _cells.Count) { if (_removed > 0) Fx.Dust(_c, Mathf.Min(3f, _r * .5f)); QueueFree(); }
    }

    /// <summary>The feet of every hero here (ours and our friends'): the blocks they stand on are kept.</summary>
    static List<Vector3> HeroFeet()
    {
        var l = new List<Vector3>(); if (Player.Instance is { } p && IsInstanceValid(p)) l.Add(p.GlobalPosition);
        if (Net.I != null) foreach (var h in Net.I.Heroes.Values) if (IsInstanceValid(h) && h.Visible) l.Add(h.GlobalPosition);
        return l;
    }

    /// <summary>Fells every standing world tree whose trunk is in the blast (TreeChop: it topples, breaks into logs, regrows later).</summary>
    static void Fell(Vector3 pos, float r)
    {
        var hit = new List<ChopTree>();
        foreach (var t in TreeChop.ById.Values)
        {
            if (t.Down || !t.Valid) continue;
            if (new Vector2(t.Base.X - pos.X, t.Base.Z - pos.Z).Length() > r + t.Radius) continue;
            if (pos.Y < t.Base.Y - r || pos.Y > t.Base.Y + t.Height + r) continue;
            if (TownZones.Blocks(Blocks.Cell(t.Base.X), Blocks.Cell(t.Base.Z))) continue;
            hit.Add(t);
        }
        foreach (var t in hit) TreeChop.Hit(t, 1e6f, pos, t.Base + Vector3.Up * Mathf.Min(1.2f, t.Height * .3f));
    }
}
