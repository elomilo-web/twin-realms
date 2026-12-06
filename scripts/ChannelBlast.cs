using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// A full-channel damage spell tearing the land where it lands (the owner, 2026-12-05: "fully charged damage spells will have the ability to
/// destroy terrain, blocks and trees"). This is the one exception to A-08 ("spells don't destroy blocks"), and only for a FULL channel.
/// A sphere (data/channel.json "blast") is carved out from the middle outwards over a few frames; trees in it are felled. Every block goes
/// through the same rules as digging by hand (BlockFx.Dig): nothing in a dungeon or the arena, never bedrock, protected ground, a town zone, a
/// locked door or chest; blocks a player placed are spared (blast.spareBuilt); online each change goes to the server through
/// BlockWorld.Change like a mined block, and the server judges it (BlockAudit.Judge). The floor under every hero is kept (blast.guard).
/// The impact frame and shake are ChannelFx.Impact, here and (NetChannel) on every friend's game nearby.
/// </summary>
public partial class ChannelBlast : Node
{
    Vector3 _c; float _r; readonly List<Vector3I> _cells = new(); int _i, _removed;

    /// <summary>A blast at pos of radius r metres in the spell's colour: the impact for everyone near, then the land and trees.</summary>
    public static void At(Vector3 pos, float r, Color col)
    {
        if (r <= 0 || Game.Root == null) return;
        ChannelFx.Impact(pos, r, col);
        if (Net.Active) Net.I?.ChanImpact(pos, r, col);
        if (BlockFx.NoEdit() != null) return;   // A-07: dungeons and the arena are never torn up
        if (SpellChannel.FellTrees) Fell(pos, r);
        if (BlockWorld.I?.Area == null) return;
        var b = new ChannelBlast { Name = "ChannelBlast", _c = pos, _r = r }; b.Gather(); if (b._cells.Count > 0) Game.Root.AddChild(b); else b.Free();
    }

    /// <summary>The cells inside the sphere, nearest first (the hole opens outwards), with a ragged rim.</summary>
    void Gather()
    {
        float s = Blocks.Size, r = _r; var lo = Blocks.Cell(_c - Vector3.One * r); var hi = Blocks.Cell(_c + Vector3.One * r);
        var l = new List<(float d, Vector3I c)>();
        for (int x = lo.X; x <= hi.X; x++) for (int y = lo.Y; y <= hi.Y; y++) for (int z = lo.Z; z <= hi.Z; z++)
        {
            float d = Blocks.Centre(x, y, z).DistanceTo(_c);
            float rim = r * (.86f + .14f * Hash(x, y, z));   // a ragged edge, the same every time for the same cell
            if (d <= rim + s * .25f) l.Add((d, new Vector3I(x, y, z)));
        }
        l.Sort((a, b) => a.d.CompareTo(b.d));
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
