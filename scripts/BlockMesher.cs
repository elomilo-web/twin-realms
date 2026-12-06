using System;
using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>A chunk's finished mesh: one surface per material, plus the faces for its collision shape. Built off the main thread.</summary>
public sealed class BlockMeshData
{
    public sealed class Surf
    {
        public readonly List<Vector3> V = new(), N = new(); public readonly List<Color> C = new(); public readonly List<int> I = new();
        // a shared texture-array surface (BlockAtlas): UV2.x = each vertex's look index; Cur = the look of the vertices being added now
        public bool Atlas; public float Cur; public readonly List<Vector2> U2 = new();
        public void Pad() { while (U2.Count < V.Count) U2.Add(new Vector2(Cur, 0)); }
    }
    public readonly Dictionary<int, Surf> Surfs = new();   // key = material slot (BlockMesher.Slot), or BlockAtlas.KeyOpaque / KeyBlend
    public Vector3[] Faces = Array.Empty<Vector3>();
    public int Version;
    public readonly List<Transform3D> Tufts = new(); public readonly List<Color> TuftCols = new(); public readonly List<float> TuftKeep = new();   // grass tufts on top faces (keep = 0..1 hash, compared with Game.Set.Grass)
}

/// <summary>
/// Builds chunk meshes: a face is drawn only where a block meets air or a see-through neighbour of another kind (hidden faces culled);
/// each corner gets ambient occlusion from the three blocks around it, faces get a fixed light by direction. Fluids get their own
/// surfaces with the top lowered by flow level; they have no collision. Unknown neighbours (chunks not made yet) count as solid.
/// </summary>
public static class BlockMesher
{
    // face order: +Y, -Y, +X, -X, +Z, -Z ; each with the unit-cube origin p, axes u and v (u x v = normal, so p, p+u, p+u+v, p+v run anticlockwise seen from outside)
    static readonly Vector3I[] Nrm = { new(0, 1, 0), new(0, -1, 0), new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1) };
    static readonly Vector3I[] P0 = { new(0, 1, 0), new(0, 0, 0), new(1, 0, 0), new(0, 0, 0), new(0, 0, 1), new(0, 0, 0) };
    static readonly Vector3I[] U = { new(0, 0, 1), new(1, 0, 0), new(0, 1, 0), new(0, 0, 1), new(1, 0, 0), new(0, 1, 0) };
    static readonly Vector3I[] Vv = { new(1, 0, 0), new(0, 0, 1), new(0, 0, 1), new(0, 1, 0), new(0, 1, 0), new(1, 0, 0) };
    static readonly float[] Shade = { 1f, .58f, .82f, .82f, .9f, .9f };
    static readonly float[] Ao = { .38f, .58f, .8f, 1f };   // stronger creases

    // clockwise seen from outside = Godot's front face
    static void Tri(BlockMeshData.Surf s, int b0) { s.I.Add(b0); s.I.Add(b0 + 2); s.I.Add(b0 + 1); s.I.Add(b0); s.I.Add(b0 + 3); s.I.Add(b0 + 2); }
    /// <summary>
    /// A face with corner shade: split along the diagonal whose two corners are most alike. Always splitting 0-2 smeared one dark
    /// (or one bright) corner along the diagonal into a long streak, and those streaks lined up block after block into diagonal bands.
    /// </summary>
    static void TriAo(BlockMeshData.Surf s, int b0, Color[] lc)
    {
        float d02 = Mathf.Abs(lc[0].G - lc[2].G), d13 = Mathf.Abs(lc[1].G - lc[3].G);
        if (d02 <= d13 + 1e-4f) { Tri(s, b0); return; }
        s.I.Add(b0); s.I.Add(b0 + 3); s.I.Add(b0 + 1); s.I.Add(b0 + 1); s.I.Add(b0 + 3); s.I.Add(b0 + 2);   // the 1-3 diagonal, same winding
    }
    static void Face6(List<Vector3> f,Vector3 a, Vector3 b, Vector3 c, Vector3 d) { f.Add(a); f.Add(c); f.Add(b); f.Add(a); f.Add(d); f.Add(c); }

    /// <summary>Material slot of a block face: id * 3 + (0 top, 1 side, 2 bottom). Fluids: their own id * 3.</summary>
    public static int Slot(byte id, int face, byte meta)
    {
        int f = face == 0 ? 0 : face == 1 ? 2 : 1;
        int axis = meta & 3;   // logs lying along x or z show their end grain on those faces
        if (axis == 1) f = face is 2 or 3 ? 0 : 1; else if (axis == 2) f = face is 4 or 5 ? 0 : 1;
        return id * 3 + f;
    }

    /// <summary>Blocks drawn by a node of their own for a moment (a door swinging, DoorSwing): the chunk mesh leaves them out. Key = BlockArea.BKey.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<long, byte> Hidden = new();

    /// <summary>A torch's lean for its meta: identity standing (meta 0), tilted away from the wall it hangs on (meta 1 + wall side 0 +X, 1 -X, 2 +Z, 3 -Z).</summary>
    public static (Vector3 foot, Basis b) TorchPose(int x, int y, int z, byte meta)
    {
        int m = meta & 7;
        if (m < 1 || m > 4) return (new Vector3(x + .5f, y, z + .5f), Basis.Identity);
        var wall = (m - 1) switch { 0 => Vector3.Right, 1 => Vector3.Left, 2 => Vector3.Back, _ => Vector3.Forward };   // +X, -X, +Z, -Z
        var axis = wall.Cross(Vector3.Up).Normalized();
        return (new Vector3(x + .5f, y + .22f, z + .5f) + wall * .4f, new Basis(axis, .42f));   // the foot against the wall, the flame leaning out
    }
    /// <summary>Where a torch block's flame burns (the light and the flame particles sit here).</summary>
    public static Vector3 TorchFlame(int x, int y, int z, byte meta) { var (f, b) = TorchPose(x, y, z, meta); return (f + b * new Vector3(0, .66f, 0)) * Blocks.Size; }   // world metres (TorchPose is in block units)

    public static BlockMeshData Build(BlockArea a, BlockChunk c)
    {
        var d = new BlockMeshData { Version = c.Version }; var faces = new List<Vector3>();
        int S = c.S, x0 = c.Cx * S, z0 = c.Cz * S, yTop = Math.Min(c.Top + 1, c.MinY + c.H);
        var defs = Blocks.Defs; var lips = new Dictionary<byte, Color?>();
        byte At(int x, int y, int z)
        {
            if (y < c.MinY) return Blocks.Bedrock; if (y >= c.MinY + c.H) return 0;
            int lx = x - x0, lz = z - z0;
            if (lx >= 0 && lz >= 0 && lx < S && lz < S) return c.Id[c.Index(lx, y, lz)];
            byte b = a.Get(x, y, z); return b == 255 ? Blocks.Bedrock : b;   // a neighbour not made yet: treat as solid rock (no face)
        }
        byte MetaAt(int x, int y, int z) { int lx = x - x0, lz = z - z0; return lx >= 0 && lz >= 0 && lx < S && lz < S && y >= c.MinY && y < c.MinY + c.H ? c.Meta[c.Index(lx, y, lz)] : a.GetMeta(x, y, z); }
        bool Opaque(int x, int y, int z) { var b = At(x, y, z); return b < defs.Count && defs[b].Opaque; }
        var slotLook = BlockAtlas.SlotLook; var slotBlend = BlockAtlas.SlotBlend;   // texture array on (data/perf.json blocks.atlas): tile faces share 1-2 surfaces
        BlockMeshData.Surf Surf(int slot)
        {
            int look = slotLook != null && slotBlend != null && slot >= 0 && slot < slotLook.Length ? slotLook[slot] : -1;
            int key = look < 0 ? slot : slotBlend![slot] ? BlockAtlas.KeyBlend : BlockAtlas.KeyOpaque;
            if (!d.Surfs.TryGetValue(key, out var s)) d.Surfs[key] = s = new BlockMeshData.Surf { Atlas = look >= 0 };
            if (s.Atlas) { s.Pad(); s.Cur = look; }   // the vertices so far keep their look; the ones added next take this one
            return s;
        }

        for (int y = c.MinY; y < yTop; y++)
            for (int lz = 0; lz < S; lz++)
                for (int lx = 0; lx < S; lx++)
                {
                    byte id = c.Id[c.Index(lx, y, lz)]; if (id == 0 || id >= defs.Count) continue;
                    var def = defs[id]; int x = x0 + lx, z = z0 + lz;
                    if (def.IsFluid) { Fluid(def, id, x, y, z); continue; }
                    if (def.Opaque && lx > 0 && lz > 0 && lx < S - 1 && lz < S - 1 && y > c.MinY && y < yTop - 1 && def.Shape.Length == 0)
                    {   // 2026-12-05 (75-deep world): a plain cube shut in by opaque blocks on all six sides has no face to draw; skip it fast
                        int ci = c.Index(lx, y, lz), sy = S * S; byte n0 = c.Id[ci - 1], n1 = c.Id[ci + 1], n2 = c.Id[ci - S], n3 = c.Id[ci + S], n4 = c.Id[ci - sy], n5 = c.Id[ci + sy];
                        if (n0 < defs.Count && defs[n0].Opaque && n1 < defs.Count && defs[n1].Opaque && n2 < defs.Count && defs[n2].Opaque && n3 < defs.Count && defs[n3].Opaque
                            && n4 < defs.Count && defs[n4].Opaque && n5 < defs.Count && defs[n5].Opaque) continue;
                    }
                    if (!Hidden.IsEmpty && Hidden.ContainsKey(BlockArea.BKey(x, y, z))) continue;
                    byte meta = c.Meta[c.Index(lx, y, lz)];
                    // per-block hash: brightness +-9% and a slight warm/cool hue shift, same on every face of the block
                    uint h = (uint)(x * 73856093 ^ y * 19349663 ^ z * 83492791); h ^= h >> 13; h *= 1274126177u; h ^= h >> 16;
                    float r1 = (h & 255) / 255f, r2 = ((h >> 8) & 255) / 255f, r3 = ((h >> 16) & 255) / 255f;
                    float bright = 1f + (r1 - .5f) * .18f;
                    var jit = new Color(bright * (1f + (r2 - .5f) * .10f), bright, bright * (1f + (r3 - .5f) * .10f));
                    if (def.Shape == "post")
                    {
                        // a torch: a thin stick (side material) with a flame block on top (top material, glowing), no collision;
                        // on a wall (meta 1-4) the same torch leans out from the face it was put on, with a small iron bracket at its foot
                        var (foot, tb) = TorchPose(x, y, z, meta);
                        OBox(id, foot, tb, 0f, new Vector3(.1f, .55f, .1f), jit.G, 1);
                        OBox(id, foot, tb, .53f, new Vector3(.14f, .07f, .14f), jit.G * .8f, 2);   // charred wrap
                        OBox(id, foot, tb, .6f, new Vector3(.13f, .16f, .13f), 1.4f, 0);
                        OBox(id, foot, tb, .76f, new Vector3(.07f, .07f, .07f), 1.4f, 0);
                        if ((meta & 7) is >= 1 and <= 4)
                        {
                            var wn = (foot - new Vector3(x + .5f, y + .22f, z + .5f)).Normalized();   // towards the wall
                            var bc = new Vector3(x + .5f, y + .2f, z + .5f) + wn * .45f;
                            var bs = new Vector3(Mathf.Abs(wn.X) > .5f ? .1f : .16f, .1f, Mathf.Abs(wn.Z) > .5f ? .1f : .16f);
                            Box(id, bc - bs * .5f, bs, jit.G * .6f, false, 2);
                        }
                        continue;
                    }
                    if (def.Shape == "chest")
                    {
                        // a block-style crate chest: body and lid (planks), two iron bands over the lid (bottom material) and an iron latch on the front (meta & 3 = side it faces)
                        float l0 = jit.G; int fdir = meta & 3; bool alongX = fdir >= 2;   // front on +Z/-Z: the bands run front to back (along z)
                        Box(id, new Vector3(x + .06f, y, z + .06f), new Vector3(.88f, .6f, .88f), l0, true);
                        Box(id, new Vector3(x + .05f, y + .6f, z + .05f), new Vector3(.9f, .26f, .9f), l0 * 1.05f, true);
                        Box(id, new Vector3(x + .06f, y + .58f, z + .06f), new Vector3(.88f, .04f, .88f), l0 * .5f, false, 2);   // the dark seam under the lid
                        foreach (float bo in new[] { .2f, .72f })
                        {
                            if (alongX) Box(id, new Vector3(x + bo, y + .02f, z + .04f), new Vector3(.08f, .86f, .92f), l0 * .9f, false, 2);
                            else Box(id, new Vector3(x + .04f, y + .02f, z + bo), new Vector3(.92f, .86f, .08f), l0 * .9f, false, 2);
                        }
                        Vector3 lmn = fdir switch { 0 => new(x + .93f, y + .48f, z + .44f), 1 => new(x + .02f, y + .48f, z + .44f), 2 => new(x + .44f, y + .48f, z + .93f), _ => new(x + .44f, y + .48f, z + .02f) };
                        Vector3 lsz = fdir < 2 ? new(.05f, .2f, .12f) : new(.12f, .2f, .05f);
                        Box(id, lmn, lsz, l0 * 1.1f, false, 2);
                        continue;
                    }
                    if (def.Shape is "stairs" or "slab" or "fence")
                    {
                        float l0 = jit.G;
                        if (def.Shape == "slab")
                        {
                            float sy = (meta & 4) != 0 ? .5f : 0f;   // meta & 4 = the upper half of the cell
                            Box(id, new Vector3(x, y + sy, z), new Vector3(1, .5f, 1), l0, true);
                        }
                        else if (def.Shape == "stairs")
                        {
                            // a half-height step plus the upper half on the side it rises towards (meta & 3: 0 +X, 1 -X, 2 +Z, 3 -Z);
                            // meta & 4 = upside down (hung from a ceiling): the full half on top, the step below it
                            bool inv = (meta & 4) != 0; float sy = inv ? .5f : 0f, ky = inv ? 0f : .5f;
                            Box(id, new Vector3(x, y + sy, z), new Vector3(1, .5f, 1), l0, true);
                            var (mn, sz) = (meta & 3) switch { 0 => (new Vector3(.5f, ky, 0), new Vector3(.5f, .5f, 1)), 1 => (new Vector3(0, ky, 0), new Vector3(.5f, .5f, 1)),
                                                              2 => (new Vector3(0, ky, .5f), new Vector3(1, .5f, .5f)), _ => (new Vector3(0, ky, 0), new Vector3(1, .5f, .5f)) };
                            Box(id, new Vector3(x, y, z) + mn, sz, l0, true);
                        }
                        else
                        {
                            // fence: a post with two rails to each neighbouring fence or solid block
                            // A-25: the collision is its own shape, 1.5 blocks high (post and a wall under each rail run), so neither the hero nor animals hop over it
                            Box(id, new Vector3(x + .375f, y, z + .375f), new Vector3(.25f, 1f, .25f), l0, false);
                            Coll(new Vector3(x + .375f, y, z + .375f), new Vector3(.25f, 1.5f * Blocks.Inv, .25f));   // 1.5 m high to walkers at any block size
                            for (int f = 2; f < 6; f++)
                            {
                                var n = Nrm[f]; byte nb = At(x + n.X, y, z + n.Z);
                                if (nb == 0 || nb >= defs.Count || !(defs[nb].Shape is "fence" or "gate" || defs[nb].Opaque)) continue;
                                for (int r = 0; r < 2; r++)
                                {
                                    float ry = r == 0 ? .3f : .7f;
                                    Vector3 mn = n.X > 0 ? new(.625f, ry, .44f) : n.X < 0 ? new(0, ry, .44f) : n.Z > 0 ? new(.44f, ry, .625f) : new(.44f, ry, 0);
                                    Vector3 sz = n.X != 0 ? new(.375f, .12f, .12f) : new(.12f, .12f, .375f);
                                    Box(id, new Vector3(x, y, z) + mn, sz, l0 * .95f, false);
                                }
                                Vector3 cm = n.X > 0 ? new(.625f, 0, .44f) : n.X < 0 ? new(0, 0, .44f) : n.Z > 0 ? new(.44f, 0, .625f) : new(.44f, 0, 0);
                                Coll(new Vector3(x, y, z) + cm, n.X != 0 ? new Vector3(.375f, 1.5f * Blocks.Inv, .12f) : new Vector3(.12f, 1.5f * Blocks.Inv, .375f));
                            }
                        }
                        continue;
                    }
                    if (def.Shape == "gate")
                    {
                        // A-25 a fence gate: meta & 3 = the side it faces (0 +X, 1 -X: the gate bars the way along x and spans z; 2 +Z, 3 -Z: spans x).
                        // Closed: two posts, two rails and a board between them, collision 1.5 high. Open (X_open, not solid): the leaves stand along the way.
                        float l0 = jit.G; bool spanZ = (meta & 3) < 2, gopen = def.Key.EndsWith("_open"); var go = new Vector3(x, y, z);
                        Vector3 GP(float along, float h, float across) => spanZ ? new Vector3(across, h, along) : new Vector3(along, h, across);
                        Box(id, go + GP(0f, 0, .4f), GP(.14f, 1f, .2f), l0, false); Box(id, go + GP(.86f, 0, .4f), GP(.14f, 1f, .2f), l0, false);
                        if (!gopen)
                        {
                            foreach (float ry in new[] { .3f, .7f }) Box(id, go + GP(.14f, ry, .44f), GP(.72f, .12f, .12f), l0 * .95f, false);
                            Box(id, go + GP(.42f, .3f, .45f), GP(.16f, .52f, .1f), l0 * .9f, false);
                            Coll(go + GP(0f, 0, .4f), GP(1f, 1.5f * Blocks.Inv, .2f));
                        }
                        else
                        {
                            float dirS = (meta & 3) is 0 or 2 ? 0f : -.36f;   // the leaves swing towards the side the gate faces
                            foreach (float al in new[] { .02f, .88f })
                                foreach (float ry in new[] { .3f, .7f }) Box(id, go + GP(al, ry, .5f + dirS), GP(.1f, .12f, .36f), l0 * .95f, false);
                        }
                        continue;
                    }
                    if (def.Shape == "crop")
                    {
                        // A-24 a crop: two crossed blades growing with the stage (meta & 3: 0 seedling .. 3 ripe), leaf colour (side material);
                        // ripe: ears on the stalks or a fruit (top material), sized by the block's cropH / cropFruit. No collision.
                        int stage = meta & 3; float hgt = Mathf.Max(.12f, def.CropH * (stage + 1) / 4f), l0 = jit.G, cw = .5f + stage * .1f;
                        var c0 = new Vector3(x + .5f + (r1 - .5f) * .16f, y, z + .5f + (r2 - .5f) * .16f);
                        Box(id, c0 + new Vector3(-cw / 2, 0, -.03f), new Vector3(cw, hgt, .06f), l0, false, 1);
                        Box(id, c0 + new Vector3(-.03f, 0, -cw / 2), new Vector3(.06f, hgt, cw), l0 * .92f, false, 1);
                        if (stage >= 3)
                        {
                            float fs = def.CropFruit;
                            if (fs >= .4f) Box(id, c0 + new Vector3(-fs / 2, 0, -fs / 2), new Vector3(fs, fs * .8f, fs), l0, false, 0);
                            else if (fs > 0)
                            {
                                foreach (var (fx, fz, fy) in new[] { (.2f, .1f, .75f), (-.18f, -.12f, .55f), (.05f, -.22f, .9f), (-.1f, .2f, .68f) })
                                    Box(id, c0 + new Vector3(fx - fs / 2, hgt * fy - fs / 2, fz - fs / 2), new Vector3(fs, fs, fs), l0 * 1.1f, false, 0);
                            }
                            else
                            {   // ears: the top quarter of the stalks in the ripe colour
                                Box(id, c0 + new Vector3(-cw / 2, hgt * .72f, -.045f), new Vector3(cw, hgt * .28f, .09f), l0 * 1.1f, false, 0);
                                Box(id, c0 + new Vector3(-.045f, hgt * .72f, -cw / 2), new Vector3(.09f, hgt * .28f, cw), l0, false, 0);
                            }
                        }
                        continue;
                    }
                    if (def.Shape is "ladder" or "door")
                    {
                        // thin boxes against one side of the cell; meta & 3 = which side the wall/panel is on (0 +X, 1 -X, 2 +Z, 3 -Z), meta & 4 = upper half of a door
                        int dir = meta & 3; float l0 = jit.G;
                        void Part(float d0, float d1, float t0, float t1, float y0, float y1, bool coll)
                        {
                            Vector3 mn, mx;
                            switch (dir)
                            {
                                case 0: mn = new(1 - d1, y0, t0); mx = new(1 - d0, y1, t1); break;
                                case 1: mn = new(d0, y0, t0); mx = new(d1, y1, t1); break;
                                case 2: mn = new(t0, y0, 1 - d1); mx = new(t1, y1, 1 - d0); break;
                                default: mn = new(t0, y0, d0); mx = new(t1, y1, d1); break;
                            }
                            Box(id, new Vector3(x, y, z) + mn, mx - mn, l0, coll);
                        }
                        if (def.Shape == "ladder")
                        {
                            Part(0f, .08f, .1f, .2f, 0f, 1f, false); Part(0f, .08f, .8f, .9f, 0f, 1f, false);
                            for (int r = 0; r < 4; r++) { float ry = .08f + r * .25f; Part(.02f, .1f, .2f, .8f, ry, ry + .07f, false); }
                        }
                        else
                        {
                            if (def.Key.EndsWith("_open")) dir = dir switch { 0 => 2, 2 => 1, 1 => 3, _ => 0 };   // swung 90 degrees about the corner
                            Part(0f, .12f, 0f, 1f, 0f, 1f, def.Solid);
                            int cd = meta & 3; bool hingeAt1 = def.Key.EndsWith("_open") ? cd is 0 or 2 : cd is 0 or 3;   // where DoorSwing's hinge is along the panel
                            float h0 = hingeAt1 ? .12f : .8f;   // the handle sits away from the hinge
                            // the door's row: a door is 2 * Blocks.Per cells tall (2 m); the handle sits in row Per - 1 (about 1 m up), the cross-boards in the upper half
                            int row = 0; while (row < 2 * Blocks.Per && (MetaAt(x, y - row, z) & 4) != 0 && At(x, y - row - 1, z) == id) row++;
                            if (row == Blocks.Per - 1) { Part(.12f, .17f, h0, h0 + .08f, .9f, .98f, false); Part(-.05f, 0f, h0, h0 + .08f, .9f, .98f, false); }   // the handle, both faces, at hand height
                            if (row >= Blocks.Per && row == Blocks.Per) Part(-.005f, .125f, .1f, .9f, .1f, .16f, false);
                            if (row >= Blocks.Per && row == 2 * Blocks.Per - 1) Part(-.005f, .125f, .1f, .9f, .84f, .9f, false);   // two cross-boards on the upper half
                        }
                        continue;
                    }
                    var lip = Lip(id); var acc = Blocks.KkAccentOf(id); bool kkLip = acc.kind == 1;
                    if (def.Tufts > 0f && At(x, y + 1, z) == 0 && r3 < Blocks.Size * Blocks.Size * 1.0001f)   // tufts are metre-sized clumps: about the same count per square metre at any block size
                    {
                        var tc = lip ?? (acc.kind == 3 ? acc.col : new Color(.5f, .8f, .35f)); uint th = h;   // KayKit tile look: kind 3 = tuft colour only
                        float Tf() { th = th * 1664525u + 1013904223u; return (th >> 8 & 0xffff) / 65535f; }
                        int cnt = Mathf.Max(1, Mathf.RoundToInt(def.Tufts * (1 + (int)(r1 * 1.99f))));   // GrassMesh is a multi-blade clump: 1-2 per block is plenty
                        for (int t = 0; t < cnt; t++)
                        {
                            float sc = .6f + Tf() * .5f;
                            var basis = Basis.FromEuler(new Vector3(0, Tf() * Mathf.Tau, 0)).Scaled(new Vector3(sc, sc * (.85f + Tf() * .3f), sc));
                            d.Tufts.Add(new Transform3D(basis, new Vector3(x + .1f + Tf() * .8f, y + 1f - .02f, z + .1f + Tf() * .8f)));
                            float v = .85f + Tf() * .3f; d.TuftCols.Add(new Color(tc.R * v, tc.G * v, tc.B * v)); d.TuftKeep.Add(Tf());
                        }
                    }
                    int open = 0;   // faces drawn (KayKit ore flecks sit on these)
                    for (int f = 0; f < 6; f++)
                    {
                        var n = Nrm[f]; byte nb = At(x + n.X, y + n.Y, z + n.Z);
                        if (nb != 0 && nb < defs.Count) { var nd = defs[nb]; if (nd.Opaque || (nb == id && !nd.IsFluid)) continue; }
                        open |= 1 << f;
                        int slot = Slot(id, f, meta); var s = Surf(slot); int b0 = s.V.Count;
                        var foot = f >= 2 ? Blocks.KkFoot(slot) : Colors.White;   // KayKit look: side faces fade down the palette cell (white = no fade)
                        var pos = new Vector3[4]; var lc = new Color[4]; bool[] hi = new bool[4];
                        for (int k = 0; k < 4; k++)
                        {
                            int su = k == 1 || k == 2 ? 1 : -1, sv = k >= 2 ? 1 : -1;
                            var u = U[f]; var v = Vv[f];
                            pos[k] = new Vector3(x + P0[f].X + (su > 0 ? u.X : 0) + (sv > 0 ? v.X : 0), y + P0[f].Y + (su > 0 ? u.Y : 0) + (sv > 0 ? v.Y : 0), z + P0[f].Z + (su > 0 ? u.Z : 0) + (sv > 0 ? v.Z : 0));
                            hi[k] = f >= 2 && (u.Y != 0 ? su > 0 : sv > 0);   // top edge of a side face
                            int bx = x + n.X, by = y + n.Y, bz = z + n.Z;
                            bool s1 = Opaque(bx + su * u.X, by + su * u.Y, bz + su * u.Z), s2 = Opaque(bx + sv * v.X, by + sv * v.Y, bz + sv * v.Z);
                            bool cc = Opaque(bx + su * u.X + sv * v.X, by + su * u.Y + sv * v.Y, bz + su * u.Z + sv * v.Z);
                            int ao = s1 && s2 ? 0 : 3 - ((s1 ? 1 : 0) + (s2 ? 1 : 0) + (cc ? 1 : 0));
                            float l = Shade[f] * Ao[ao];
                            lc[k] = new Color(l * jit.R, l * jit.G, l * jit.B);
                        }
                        if (lip is Color lp && f >= 2)
                        {
                            // side of a grass-like block: dark earthy body fading darker toward the foot, plus a thin lip band under the top edge
                            const float band = .2f;
                            var mid = new Vector3[4]; var midLc = new Color[4];
                            for (int k = 0; k < 4; k++)
                            {
                                int o = U[f].Y != 0 ? (k == 0 ? 1 : k == 1 ? 0 : k == 2 ? 3 : 2) : (k == 0 ? 3 : k == 3 ? 0 : k == 1 ? 2 : 1);   // same horizontal spot, other height
                                mid[k] = hi[k] ? pos[k].Lerp(pos[o], band) : pos[o].Lerp(pos[k], band);
                                midLc[k] = hi[k] ? lc[k].Lerp(lc[o], band) : lc[o].Lerp(lc[k], band);
                            }
                            var nrm = new Vector3(n.X, n.Y, n.Z);
                            if (kkLip)
                            {
                                // KayKit look: the body in the side material fading down its palette cell, the band in the accent material (the grass/snow cap)
                                var bandTop = Colors.White.Lerp(foot, band);
                                for (int k = 0; k < 4; k++) { var bc = hi[k] ? midLc[k] * bandTop : lc[k] * foot; s.V.Add(hi[k] ? mid[k] : pos[k]); s.N.Add(nrm); s.C.Add(new Color(bc.R, bc.G, bc.B)); }
                                Tri(s, b0); if (def.Solid) Face6(faces, pos[0], pos[1], pos[2], pos[3]);
                                var ls = Surf(Blocks.AccentSlot(id)); int lb = ls.V.Count; var lfoot = Blocks.KkFoot(Blocks.AccentSlot(id));
                                for (int k = 0; k < 4; k++) { var lcol = hi[k] ? lc[k] : midLc[k] * lfoot; ls.V.Add(hi[k] ? pos[k] : mid[k]); ls.N.Add(nrm); ls.C.Add(new Color(lcol.R, lcol.G, lcol.B)); }
                                Tri(ls, lb);
                                continue;
                            }
                            for (int k = 0; k < 4; k++)   // body: from just under the lip down to the foot, darker toward the bottom
                            {
                                var bc = hi[k] ? midLc[k] : lc[k]; float fall = hi[k] ? 1f : .72f;
                                s.V.Add(hi[k] ? mid[k] : pos[k]); s.N.Add(nrm); s.C.Add(new Color(bc.R * .86f * fall, bc.G * .82f * fall, bc.B * .8f * fall));
                            }
                            Tri(s, b0); if (def.Solid) Face6(faces, pos[0], pos[1], pos[2], pos[3]);
                            int b1 = s.V.Count;
                            for (int k = 0; k < 4; k++)   // lip band: tinted green-ish at the top edge
                            {
                                var lcol = hi[k] ? lc[k] : midLc[k];
                                s.V.Add(hi[k] ? pos[k] : mid[k]); s.N.Add(nrm); s.C.Add(new Color(lcol.R * lp.R, lcol.G * lp.G, lcol.B * lp.B));
                            }
                            Tri(s, b1);
                            continue;
                        }
                        for (int k = 0; k < 4; k++) { s.V.Add(pos[k]); s.N.Add(new Vector3(n.X, n.Y, n.Z)); var vc = hi[k] || f < 2 ? lc[k] : lc[k] * foot; s.C.Add(new Color(vc.R, vc.G, vc.B)); }
                        TriAo(s, b0, lc);
                        if (def.Solid) Face6(faces, pos[0], pos[1], pos[2], pos[3]);
                    }
                    if (acc.kind == 2 && open != 0)
                    {
                        // KayKit look, ore blocks (stone_with_copper/gold/silver): two or three chunky nuggets standing out of every open face
                        uint fh = h;
                        float Rf() { fh = fh * 1664525u + 1013904223u; return (fh >> 8 & 0xffff) / 65535f; }
                        for (int f = 0; f < 6; f++)
                        {
                            if ((open & (1 << f)) == 0) continue;
                            int cnt = 2 + (Rf() > .6f ? 1 : 0);
                            for (int t = 0; t < cnt; t++)
                            {
                                float sz = .14f + Rf() * .1f, a0 = .12f + Rf() * (.76f - sz), b0f = .12f + Rf() * (.76f - sz), up = .04f + Rf() * .03f;
                                var u = new Vector3(U[f].X, U[f].Y, U[f].Z); var v = new Vector3(Vv[f].X, Vv[f].Y, Vv[f].Z); var nn = new Vector3(Nrm[f].X, Nrm[f].Y, Nrm[f].Z);
                                var c0 = new Vector3(x + P0[f].X, y + P0[f].Y, z + P0[f].Z) + u * a0 + v * b0f;   // min corner on the face plane
                                var ext = (u + v) * sz + nn.Abs() * (up + .01f);
                                var mn = c0 + (nn.X + nn.Y + nn.Z < 0 ? nn * up : -nn * .01f);   // out of the face, sunk a hair into the block
                                Box(id, new Vector3(Mathf.Min(mn.X, mn.X + ext.X), Mathf.Min(mn.Y, mn.Y + ext.Y), Mathf.Min(mn.Z, mn.Z + ext.Z)), ext.Abs(), jit.G, false, -1, Blocks.AccentSlot(id));
                            }
                        }
                    }
                }
        foreach (var sf in d.Surfs.Values) if (sf.Atlas) sf.Pad();
        // everything above is built in block units; the world is Blocks.Size metres per block
        float bsz = Blocks.Size;
        if (bsz != 1f)
        {
            foreach (var sf in d.Surfs.Values) for (int i = 0; i < sf.V.Count; i++) sf.V[i] *= bsz;
            for (int i = 0; i < faces.Count; i++) faces[i] *= bsz;
            for (int i = 0; i < d.Tufts.Count; i++) { var tt = d.Tufts[i]; d.Tufts[i] = new Transform3D(tt.Basis, tt.Origin * bsz); }   // tufts keep their size in metres
        }
        d.Faces = faces.ToArray();
        return d;

        // an axis-aligned box (min corner + size) as 6 faces; coll adds it to the collision faces; face >= 0 = every face uses that material (0 top, 1 side, 2 bottom)
        // slot >= 0 = every face uses that material slot (the KayKit accent); side faces fade by the slot's KayKit foot colour over the box height
        void Box(byte id, Vector3 bas, Vector3 size, float lit, bool coll, int face = -1, int slot = -1)
        {
            for (int f = 0; f < 6; f++)
            {
                int sl = slot >= 0 ? slot : face >= 0 ? id * 3 + face : Slot(id, f, 0);
                var ps = Surf(sl); int pb = ps.V.Count; float l = Shade[f] * lit; var q = new Vector3[4];
                var bf = f >= 2 ? Colors.White.Lerp(Blocks.KkFoot(sl), Mathf.Min(1f, size.Y)) : Colors.White;
                for (int k = 0; k < 4; k++)
                {
                    int su = k == 1 || k == 2 ? 1 : 0, sv = k >= 2 ? 1 : 0; var u = U[f]; var v = Vv[f];
                    var o = new Vector3(P0[f].X + su * u.X + sv * v.X, P0[f].Y + su * u.Y + sv * v.Y, P0[f].Z + su * u.Z + sv * v.Z);
                    q[k] = bas + o * size; ps.V.Add(q[k]); ps.N.Add(new Vector3(Nrm[f].X, Nrm[f].Y, Nrm[f].Z));
                    ps.C.Add(o.Y > .5f || f < 2 ? new Color(l, l, l) : new Color(l * bf.R, l * bf.G, l * bf.B));
                }
                Tri(ps, pb);
                if (coll) Face6(faces, q[0], q[1], q[2], q[3]);
            }
        }

        // collision only: an axis-aligned box (min corner + size) in the chunk's collision faces, drawn by nothing (fences and gates are 1.5 high to walkers)
        void Coll(Vector3 bas, Vector3 size)
        {
            for (int f = 0; f < 6; f++)
            {
                var q = new Vector3[4];
                for (int k = 0; k < 4; k++)
                {
                    int su = k == 1 || k == 2 ? 1 : 0, sv = k >= 2 ? 1 : 0; var u = U[f]; var v = Vv[f];
                    q[k] = bas + new Vector3(P0[f].X + su * u.X + sv * v.X, P0[f].Y + su * u.Y + sv * v.Y, P0[f].Z + su * u.Z + sv * v.Z) * size;
                }
                Face6(faces, q[0], q[1], q[2], q[3]);
            }
        }

        // a box standing on a tilted axis: its bottom centre at foot + b * (0, up, 0), size in the box's own axes (wall torches); no collision
        void OBox(byte id, Vector3 foot, Basis b, float up, Vector3 size, float lit, int face)
        {
            var bas = new Vector3(-size.X * .5f, up, -size.Z * .5f);
            for (int f = 0; f < 6; f++)
            {
                var ps = Surf(id * 3 + face); int pb = ps.V.Count; var nn = b * new Vector3(Nrm[f].X, Nrm[f].Y, Nrm[f].Z);
                float l = (nn.Y > .5f ? Shade[0] : nn.Y < -.5f ? Shade[1] : .86f) * lit;
                for (int k = 0; k < 4; k++)
                {
                    int su = k == 1 || k == 2 ? 1 : 0, sv = k >= 2 ? 1 : 0; var u = U[f]; var v = Vv[f];
                    var o = new Vector3(P0[f].X + su * u.X + sv * v.X, P0[f].Y + su * u.Y + sv * v.Y, P0[f].Z + su * u.Z + sv * v.Z);
                    ps.V.Add(foot + b * (bas + o * size)); ps.N.Add(nn); ps.C.Add(new Color(l, l, l));
                }
                Tri(ps, pb);
            }
        }

        // lip tint of a block's side material ("lip" colour in data/blocks.json), cached per mesh build
        Color? Lip(byte id)
        {
            if (lips.TryGetValue(id, out var have)) return have;
            Color? r = null; var m = defs[id].Mat;
            if (Blocks.KkHas(defs[id])) { var ac = Blocks.KkAccentOf(id); lips[id] = r = ac.kind == 1 ? ac.col : null; return r; }   // KayKit look: the lip is its accent region
            if (m.ValueKind == System.Text.Json.JsonValueKind.Object && m.TryGetProperty("side", out var sd) && sd.ValueKind == System.Text.Json.JsonValueKind.Object && sd.TryGetProperty("lip", out var lv) && lv.ValueKind == System.Text.Json.JsonValueKind.String)
                r = Color.FromHtml(lv.GetString() ?? "#ffffff");
            lips[id] = r; return r;
        }

        void Fluid(BlockDef def, byte id, int x, int y, int z)
        {
            int lvl = MetaAt(x, y, z) & 7; bool covered = At(x, y + 1, z) == id;
            float top = covered ? 1f : Mathf.Max(.15f, .88f - lvl * .1f);
            var s = Surf(id * 3);
            void Quad(Vector3 a0, Vector3 a1, Vector3 a2, Vector3 a3, Vector3 nn, float l, bool side = false)
            {
                // COLOR.b = 0 marks a vertical face (the water shader turns it into falling water); the sea plane has no colours (white)
                int b0 = s.V.Count; s.V.Add(a0); s.V.Add(a1); s.V.Add(a2); s.V.Add(a3); for (int k = 0; k < 4; k++) { s.N.Add(nn); s.C.Add(new Color(l, l, side ? 0f : l)); }
                s.I.Add(b0); s.I.Add(b0 + 2); s.I.Add(b0 + 1); s.I.Add(b0); s.I.Add(b0 + 3); s.I.Add(b0 + 2);
            }
            if (!covered) { byte up = At(x, y + 1, z); if (up == 0 || !defs[up].Opaque) Quad(new(x, y + top, z), new(x, y + top, z + 1), new(x + 1, y + top, z + 1), new(x + 1, y + top, z), Vector3.Up, 1f); }
            for (int f = 2; f < 6; f++)
            {
                var n = Nrm[f]; byte nb = At(x + n.X, y, z + n.Z);
                if (nb == id || (nb != 0 && nb < defs.Count && defs[nb].Opaque)) continue;
                var u = U[f]; var v = Vv[f]; var p = new Vector3(x + P0[f].X, y, z + P0[f].Z);
                // side faces: v is "up" for +X/-X? use the axis that is vertical
                Vector3 uu = new(u.X, u.Y, u.Z), vv = new(v.X, v.Y, v.Z);
                if (uu.Y > 0) uu *= top; else vv *= top;
                Quad(p, p + uu, p + uu + vv, p + vv, new Vector3(n.X, 0, n.Z), .85f, true);
            }
            byte dn = At(x, y - 1, z); if (dn == 0) Quad(new(x, y, z), new(x + 1, y, z), new(x + 1, y, z + 1), new(x, y, z + 1), Vector3.Down, .6f);
        }
    }
}
