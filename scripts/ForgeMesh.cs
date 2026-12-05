using System;
using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// The mesh of a forged weapon (ForgeDesign): every painted cell an extruded block, neighbours merged (inner faces dropped), the outer
/// edges given softly bent normals for a bevelled chibi-toy look, blade edges thinner than the spine; stamps (gems, spikes, rings,
/// crescents, wings, fuller inlays, rivets) are generated shapes added to it. One surface per material, flat colours. Laid out like
/// Weapons.Build: the hand at the origin, the weapon along -Z, its flat side facing +Y. Meshes are cached per packed design.
/// </summary>
public static class ForgeMesh
{
    public sealed class Built { public ArrayMesh Mesh = null!; public float Tip, Tail; }
    static readonly Dictionary<string, Built> _cache = new();
    static readonly Dictionary<string, StandardMaterial3D> _mats = new();

    /// <summary>Draws a forged item under parent (as Weapons.Build does); null if its design cannot be read.</summary>
    public static (Node3D? baseN, Node3D? tipN)? Build(Node3D parent, string wt, Item it)
    {
        var d = ForgeDesign.Of(it); if (d == null) return null;
        var b = Get(d, it.Forge!);
        parent.AddChild(new MeshInstance3D { Mesh = b.Mesh, Name = "Forged" });
        var wd = Weapons.Get(d.Wt);
        if (!wd.Ranged)
        {   // where a second hand holds: further back down the grip (HeroPose.TwoHands)
            float room = b.Tail, back = room > .6f ? Mathf.Min(.45f, room - .08f) : Mathf.Clamp(room - .03f, .075f, .11f);
            parent.AddChild(new Node3D { Name = "OffGrip", Position = new Vector3(0, 0, back) });
        }
        if (wd.Ranged || b.Tip < .1f) return (null, null);
        var bn = new Node3D { Position = new Vector3(0, 0, -b.Tip * .3f) }; parent.AddChild(bn);
        var tn = new Node3D { Position = new Vector3(0, 0, -b.Tip) }; parent.AddChild(tn);
        return (bn, tn);
    }

    /// <summary>The mesh of a design (cached by key; pass null to build without caching, as the designer's live preview does).</summary>
    public static Built Get(ForgeDesign d, string? key)
    {
        if (key != null && _cache.TryGetValue(key, out var c)) return c;
        var b = Make(d);
        if (key != null) { if (_cache.Count > 64) _cache.Clear(); _cache[key] = b; }
        return b;
    }

    public static StandardMaterial3D MatFor(string key)
    {
        if (_mats.TryGetValue(key, out var m)) return m;
        var f = ForgeDesign.Mat(key);
        m = new StandardMaterial3D { AlbedoColor = f.Col, Metallic = f.Metal, Roughness = f.Rough, CullMode = BaseMaterial3D.CullModeEnum.Disabled, ResourceName = "Forge_" + key + (f.Emit > 0 ? "_Glow" : "_Metal") };
        if (f.Emit > 0) { m.EmissionEnabled = true; m.Emission = f.Col; m.EmissionEnergyMultiplier = f.Emit; }
        Toon.Apply(m); _mats[key] = m; return m;
    }

    // ---------------------------------------------------------------- building
    const float Bend = .45f;
    static Built Make(ForgeDesign d)
    {
        var (cs, cw) = ForgeDesign.CellSize(d.Wt);
        var tools = new Dictionary<string, SurfaceTool>();
        SurfaceTool St(string key) { if (!tools.TryGetValue(key, out var st)) { st = new SurfaceTool(); st.Begin(Mesh.PrimitiveType.Triangles); tools[key] = st; } return st; }
        bool edged = d.Edged;
        // thickness of each cell in metres (0 = empty)
        float Thick(int x, int y)
        {
            byte p = d[x, y]; if (p == ForgeDesign.Empty) return 0;
            float k = p switch { ForgeDesign.Blade => edged ? .55f : 1.6f, ForgeDesign.Guard => 1.3f, ForgeDesign.Grip => 1.6f, _ => 1.8f };
            if (p == ForgeDesign.Blade && edged && (d[x - 1, y] == ForgeDesign.Empty || d[x + 1, y] == ForgeDesign.Empty || d[x, y + 1] == ForgeDesign.Empty)) k *= .55f;   // the cutting edge and the point
            return k * cw;
        }
        Vector3 Centre(float x, float y) => new((x - ForgeDesign.W / 2f) * cw, 0, -(y - ForgeDesign.HandRow) * cs);
        var th = new float[ForgeDesign.W, ForgeDesign.H];
        for (int y = 0; y < ForgeDesign.H; y++) for (int x = 0; x < ForgeDesign.W; x++) th[x, y] = Thick(x, y);
        float T(int x, int y) => ForgeDesign.In(x, y) ? th[x, y] : 0;

        for (int y = 0; y < ForgeDesign.H; y++)
            for (int x = 0; x < ForgeDesign.W; x++)
            {
                float t = th[x, y]; if (t <= 0) continue;
                var st = St(d.MatOf(d[x, y]));
                var c = Centre(x + .5f, y + .5f); float hx = cw / 2, hy = t / 2, hz = cs / 2;
                // a side is open where the neighbour is missing or thinner (its face shows, its edge is bevelled)
                bool oxN = T(x - 1, y) < t - .0001f, oxP = T(x + 1, y) < t - .0001f, ozP = T(x, y - 1) < t - .0001f, ozN = T(x, y + 1) < t - .0001f;   // +Z is down the grid (row y-1)
                Vector3 V(int sx, int sy, int sz) => c + new Vector3(sx * hx, sy * hy, sz * hz);
                Vector3 N(Vector3 n, int sx, int sy, int sz)
                {
                    var o = n;
                    if (n.Y == 0) o.Y += sy * Bend;                                   // sides lean toward the top and bottom faces
                    if (n.X == 0 && (sx < 0 ? oxN : oxP)) o.X += sx * Bend;
                    if (n.Z == 0 && (sz < 0 ? ozN : ozP)) o.Z += sz * Bend;
                    return o.Normalized();
                }
                void Face(Vector3 n, (int, int, int) a, (int, int, int) b, (int, int, int) cc, (int, int, int) dd)
                {
                    var pts = new[] { a, b, cc, dd };
                    var p = new Vector3[4]; var nn = new Vector3[4];
                    for (int i = 0; i < 4; i++) { var (sx, sy, sz) = pts[i]; p[i] = V(sx, sy, sz); nn[i] = N(n, sx, sy, sz); }
                    Quad(st, p, nn, n);
                }
                // top and bottom always show (thicker parts poke through thinner ones)
                Face(Vector3.Up, (-1, 1, -1), (1, 1, -1), (1, 1, 1), (-1, 1, 1));
                Face(Vector3.Down, (-1, -1, -1), (1, -1, -1), (1, -1, 1), (-1, -1, 1));
                if (oxN) Face(Vector3.Left, (-1, -1, -1), (-1, 1, -1), (-1, 1, 1), (-1, -1, 1));
                if (oxP) Face(Vector3.Right, (1, -1, -1), (1, 1, -1), (1, 1, 1), (1, -1, 1));
                if (ozN) Face(Vector3.Forward, (-1, -1, -1), (1, -1, -1), (1, 1, -1), (-1, 1, -1));
                if (ozP) Face(Vector3.Back, (-1, -1, 1), (1, -1, 1), (1, 1, 1), (-1, 1, 1));
            }

        // ---- stamps
        foreach (var s in d.Stamps)
        {
            var st = St(s.Mat); float u = cw * s.Size; var p = Centre(s.X, s.Y + .5f);
            int cx = Mathf.Clamp(Mathf.FloorToInt(s.X), 0, ForgeDesign.W - 1);
            float t = Mathf.Max(T(cx, s.Y), T(Math.Max(0, cx - 1), s.Y)); if (t <= 0) t = .55f * cw;
            int rot = s.Rot & 3; var dir = rot switch { 0 => Vector3.Forward, 1 => Vector3.Right, 2 => Vector3.Back, _ => Vector3.Left };
            if (s.Flip) dir.X = -dir.X;
            var side = new Vector3(-dir.Z, 0, dir.X);   // in the weapon's plane, a quarter turn from dir
            switch (s.Kind)
            {
                case "gem":
                    {   // a cut stone: as wide as the stamp, deep enough to stand proud of both faces
                        float ry = Mathf.Max(.55f * u, t / 2 + .22f * cw);
                        Prim(st, new SphereMesh { Radius = .55f, Height = 1.1f, RadialSegments = 6, Rings = 3 }, new Transform3D(Basis.FromScale(new Vector3(u, ry / .55f, u)), p), true);
                    }
                    break;
                case "orb":
                    Prim(st, new SphereMesh { Radius = .9f * u, Height = 1.8f * u, RadialSegments = 16, Rings = 8 }, new Transform3D(Basis.Identity, p), false);
                    break;
                case "spike":
                    {
                        var basis = new Basis(side, dir, side.Cross(dir).Normalized());   // local Y along dir
                        Prim(st, new CylinderMesh { TopRadius = 0, BottomRadius = .42f * u, Height = 1.5f * u, RadialSegments = 8, Rings = 1 }, new Transform3D(basis, p + dir * .75f * u), false);
                    }
                    break;
                case "ring":
                    Prim(st, new TorusMesh { InnerRadius = .45f * u, OuterRadius = .85f * u, Rings = 16, RingSegments = 6 }, new Transform3D(Basis.Identity, p), false);
                    break;
                case "crescent":
                    {
                        var pts = new List<Vector2>(); float R = 1.7f * u;
                        for (int i = 0; i <= 10; i++) { float a = Mathf.DegToRad(15 + 15 * i); pts.Add(new Vector2(R * Mathf.Cos(a), R * Mathf.Sin(a) - .45f * R)); }
                        for (int i = 10; i >= 0; i--) { float a = Mathf.DegToRad(15 + 15 * i); pts.Add(new Vector2(R * .9f * Mathf.Cos(a), R * .45f * Mathf.Sin(a) - .45f * R)); }
                        Extrude(st, pts.ToArray(), p, dir, side, s.Flip, Mathf.Max(.4f * cw, t * .8f));
                    }
                    break;
                case "wing":
                    {
                        var w = new[] { new Vector2(0, 0), new Vector2(.5f, -.1f), new Vector2(1.9f, 1.3f), new Vector2(1.45f, 1.25f), new Vector2(1.6f, 1.75f), new Vector2(1.1f, 1.45f), new Vector2(1.15f, 1.95f), new Vector2(.7f, 1.4f), new Vector2(.6f, 1.8f), new Vector2(.2f, 1f) };
                        for (int i = 0; i < w.Length; i++) w[i] *= u;
                        Extrude(st, w, p, dir, side, s.Flip, Mathf.Max(.35f * cw, t * .6f));
                    }
                    break;
                case "fuller":
                    {
                        float len = (1 + 2 * s.Size) * (rot % 2 == 0 ? cs : cw), wid = .45f * cw;
                        var size = rot % 2 == 0 ? new Vector3(wid, t + .05f * cw, len) : new Vector3(len, t + .05f * cw, wid);
                        Prim(st, new BoxMesh { Size = size }, new Transform3D(Basis.Identity, p), false);
                    }
                    break;
                case "rivets":
                    foreach (float k in new[] { -1f, 1f })
                        Prim(st, new CylinderMesh { TopRadius = .2f * u, BottomRadius = .2f * u, Height = t + .16f * cw, RadialSegments = 8, Rings = 1 }, new Transform3D(Basis.Identity, p + side * k * .4f * cw * s.Size), false);
                    break;
            }
        }

        var mesh = new ArrayMesh();
        foreach (var (key, st) in tools)
        {
            var arr = st.CommitToArrays(); if (arr == null || arr.Count == 0) continue;
            var verts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array(); if (verts.Length == 0) continue;
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arr);
            mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, MatFor(key));
        }
        int top = d.TopRow, bottom = d.BottomRow;
        return new Built { Mesh = mesh, Tip = top < 0 ? 0 : (top - ForgeDesign.HandRow + .5f) * cs, Tail = bottom < 0 ? 0 : (ForgeDesign.HandRow - bottom + .5f) * cs };
    }

    /// <summary>One quad (four corners in order around it), wound so its front faces along n.</summary>
    static void Quad(SurfaceTool st, Vector3[] p, Vector3[] nn, Vector3 n)
    {
        // Godot's front faces are clockwise seen from the front: (b - a) x (c - a) points away from n
        bool flip = (p[1] - p[0]).Cross(p[2] - p[0]).Dot(n) > 0;
        int[] order = flip ? new[] { 0, 2, 1, 0, 3, 2 } : new[] { 0, 1, 2, 0, 2, 3 };
        foreach (int i in order) { st.SetNormal(nn[i]); st.SetUV(new Vector2(p[i].X, p[i].Z)); st.AddVertex(p[i]); }
    }
    static void Tri(SurfaceTool st, Vector3 a, Vector3 b, Vector3 c, Vector3 na, Vector3 nb, Vector3 nc, Vector3 n)
    {
        bool flip = (b - a).Cross(c - a).Dot(n) > 0;
        if (flip) { (b, c) = (c, b); (nb, nc) = (nc, nb); }
        st.SetNormal(na); st.SetUV(new Vector2(a.X, a.Z)); st.AddVertex(a);
        st.SetNormal(nb); st.SetUV(new Vector2(b.X, b.Z)); st.AddVertex(b);
        st.SetNormal(nc); st.SetUV(new Vector2(c.X, c.Z)); st.AddVertex(c);
    }

    /// <summary>Copies a primitive mesh's triangles into the surface, moved by xf (facet = flat normals, for cut gems).</summary>
    static void Prim(SurfaceTool st, Mesh m, Transform3D xf, bool facet)
    {
        var a = m.SurfaceGetArrays(0);
        var v = a[(int)Mesh.ArrayType.Vertex].AsVector3Array(); var n = a[(int)Mesh.ArrayType.Normal].AsVector3Array();
        var idx = a[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil ? null : a[(int)Mesh.ArrayType.Index].AsInt32Array();
        int count = idx?.Length ?? v.Length;
        var nb = xf.Basis.Inverse().Transposed();
        for (int k = 0; k + 2 < count; k += 3)
        {
            int i0 = idx?[k] ?? k, i1 = idx?[k + 1] ?? k + 1, i2 = idx?[k + 2] ?? k + 2;
            var p0 = xf * v[i0]; var p1 = xf * v[i1]; var p2 = xf * v[i2];
            Vector3 n0, n1, n2;
            if (facet) { var fn = (p1 - p0).Cross(p2 - p0).Normalized(); var mid = (p0 + p1 + p2) / 3 - xf.Origin; if (fn.Dot(mid) < 0) fn = -fn; n0 = n1 = n2 = fn; }
            else { n0 = (nb * n[i0]).Normalized(); n1 = (nb * n[i1]).Normalized(); n2 = (nb * n[i2]).Normalized(); }
            // keep the primitive's own winding
            st.SetNormal(n0); st.SetUV(Vector2.Zero); st.AddVertex(p0);
            st.SetNormal(n1); st.SetUV(Vector2.Zero); st.AddVertex(p1);
            st.SetNormal(n2); st.SetUV(Vector2.Zero); st.AddVertex(p2);
        }
    }

    /// <summary>A flat shape (points in the weapon's plane: x across = side, y along = dir) extruded through the thickness, bevelled at the rim.</summary>
    static void Extrude(SurfaceTool st, Vector2[] pts, Vector3 at, Vector3 dir, Vector3 side, bool flip, float thick)
    {
        if (pts.Length < 3) return;
        var p2 = (Vector2[])pts.Clone(); if (flip) { for (int i = 0; i < p2.Length; i++) p2[i].X = -p2[i].X; Array.Reverse(p2); }
        var tri = Geometry2D.TriangulatePolygon(p2); if (tri.Length < 3) return;
        Vector3 P(Vector2 q, float y) => at + side * q.X + dir * q.Y + new Vector3(0, y, 0);
        float h = thick / 2;
        for (int k = 0; k + 2 < tri.Length; k += 3)
            foreach (float sy in new[] { 1f, -1f })
            {
                var n = new Vector3(0, sy, 0);
                Tri(st, P(p2[tri[k]], sy * h), P(p2[tri[k + 1]], sy * h), P(p2[tri[k + 2]], sy * h), n, n, n, n);
            }
        // the rim: outward normal from the polygon's winding (checked against the centre)
        var centre = Vector2.Zero; foreach (var q in p2) centre += q; centre /= p2.Length;
        for (int i = 0; i < p2.Length; i++)
        {
            var a = p2[i]; var b = p2[(i + 1) % p2.Length]; var e = b - a; if (e.LengthSquared() < 1e-10f) continue;
            var o2 = new Vector2(e.Y, -e.X).Normalized(); if (o2.Dot((a + b) / 2 - centre) < 0) o2 = -o2;
            var on = (side * o2.X + dir * o2.Y).Normalized();
            var pts4 = new[] { P(a, -h), P(b, -h), P(b, h), P(a, h) };
            var nn = new[] { (on + Vector3.Down * Bend).Normalized(), (on + Vector3.Down * Bend).Normalized(), (on + Vector3.Up * Bend).Normalized(), (on + Vector3.Up * Bend).Normalized() };
            Quad(st, pts4, nn, on);
        }
    }
}
