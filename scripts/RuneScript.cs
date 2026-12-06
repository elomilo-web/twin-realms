using System;
using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// The made-up script that spell channelling writes in the air (ChannelFx): a constructed alphabet of <see cref="Count"/> glyphs, each a few
/// pen strokes (stems, bowls, hooks, bars, loops, dots) generated once from a fixed seed so the whole alphabet shares one hand: every glyph
/// leans forward a little, hangs from a headline at the cap height, and keeps to a 3-column grid. A tiny "language" makes words from glyphs and
/// lines from words, deterministic per skill id: line 0 is always the element's word then the spell's own name, later lines repeat the name
/// or the element word as a refrain, so a spell always writes the same incantation and spells of one element share a word.
/// Coordinates are in em: x to the right from 0, y up, baseline 0, headline at 1.
/// </summary>
public static class RuneScript
{
    /// <summary>Glyphs in the alphabet.</summary>
    public const int Count = 32;
    /// <summary>Glyph cell width, the gap between glyphs and the gap between words, in em.</summary>
    public const float GlyphW = .62f, Gap = .2f, WordGap = .55f;
    const int Seed = 0x5EA1;   // change it and the whole alphabet changes (every player sees the same glyphs, so it is a constant)
    static List<Vector2[]>[]? _g;
    // romanised names: 8 consonants x 4 vowels = the 32 glyphs, so an incantation can be printed ("thavo kirne ...")
    static readonly string[] Cons = { "k", "r", "th", "v", "s", "n", "m", "z" }, Vow = { "a", "e", "i", "o" };

    /// <summary>The strokes of glyph i (any int, wrapped into the alphabet); each stroke is a polyline in pen order.</summary>
    public static IReadOnlyList<Vector2[]> Glyph(int i) { Build(); return _g![Mod(i)]; }
    /// <summary>The spoken syllable of glyph i.</summary>
    public static string Name(int i) { i = Mod(i); return Cons[i % 8] + Vow[i / 8]; }
    static int Mod(int i) => ((i % Count) + Count) % Count;

    static void Build()
    {
        if (_g != null) return;
        var g = new List<Vector2[]>[Count];
        for (int i = 0; i < Count; i++) g[i] = Make(new Random(Seed + i * 7919));
        _g = g;
    }

    /// <summary>One glyph: a main stroke hanging from the headline (the family look), one or two smaller marks, sometimes a dot.</summary>
    static List<Vector2[]> Make(Random r)
    {
        var s = new List<Vector2[]>();
        float R(float a, float b) => a + (float)r.NextDouble() * (b - a);
        float cx = new[] { .1f, .3f, .5f }[r.Next(3)];
        switch (r.Next(4))
        {
            case 0: s.Add(Slant(new[] { new Vector2(cx, 1f), new Vector2(cx, r.Next(2) == 0 ? 0f : .3f) })); break;   // stem
            case 1:
            {   // bowl open at the top, joined to the headline by a short stem
                var b = Arc(new Vector2(.3f, .45f), R(.2f, .28f), R(.8f, .95f) * Mathf.Pi, R(1.1f, 1.35f) * Mathf.Pi, 9);
                var p = new Vector2[b.Length + 1]; p[0] = new Vector2(b[0].X, 1f); Array.Copy(b, 0, p, 1, b.Length); s.Add(Slant(p)); break;
            }
            case 2: s.Add(Slant(r.Next(2) == 0 ? new[] { new Vector2(.05f, 1f), new Vector2(.55f, 0f) } : new[] { new Vector2(.55f, 1f), new Vector2(.05f, 0f) })); break;   // diagonal
            default:
            {   // hooked stem: down, then a curl to the right
                var c = Arc(new Vector2(cx + .11f, .25f), .11f, Mathf.Pi, Mathf.Pi, 6);
                var p = new Vector2[c.Length + 1]; p[0] = new Vector2(cx, 1f); Array.Copy(c, 0, p, 1, c.Length); s.Add(Slant(p)); break;
            }
        }
        int extras = 1 + r.Next(2);
        for (int e = 0; e < extras; e++)
            switch (r.Next(5))
            {
                case 0: { float y = r.Next(2) == 0 ? .33f : .66f; s.Add(Slant(new[] { new Vector2(R(0f, .15f), y), new Vector2(R(.35f, .58f), y) })); break; }   // crossbar
                case 1: s.Add(Slant(Arc(new Vector2(R(.15f, .45f), R(.25f, .75f)), R(.12f, .2f), r.Next(8) * Mathf.Pi / 4f, (r.Next(2) == 0 ? 1 : -1) * R(.5f, 1.2f) * Mathf.Pi, 6))); break;   // small arc
                case 2: s.Add(Slant(Arc(new Vector2(R(.15f, .45f), R(.2f, .7f)), R(.07f, .11f), R(0f, Mathf.Tau), Mathf.Tau, 8))); break;   // loop
                case 3: { int a = r.Next(3), b = (a + 1 + r.Next(2)) % 3; s.Add(Slant(new[] { new Vector2(a * .27f + .05f, R(.5f, .8f)), new Vector2(b * .27f + .05f, R(.1f, .4f)) })); break; }   // slash
                default: { float x = R(.08f, .55f); s.Add(Slant(new[] { new Vector2(x, .7f), new Vector2(x, .4f) })); break; }   // tick
            }
        if (r.NextDouble() < .35) s.Add(Slant(Arc(new Vector2(R(.1f, .5f), r.Next(2) == 0 ? R(1.15f, 1.25f) : -.18f), .035f, 0f, Mathf.Tau, 5)));   // a dot above the headline or under the line
        return s;
    }
    /// <summary>n+1 points of a circular arc (Y up), from angle a0 through sweep radians.</summary>
    static Vector2[] Arc(Vector2 c, float rad, float a0, float sweep, int n)
    {
        var p = new Vector2[n + 1];
        for (int i = 0; i <= n; i++) { float a = a0 + sweep * i / n; p[i] = c + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * rad; }
        return p;
    }
    // the hand leans forward: higher points shift right
    static Vector2[] Slant(Vector2[] p) { for (int i = 0; i < p.Length; i++) p[i].X += p[i].Y * .08f; return p; }

    // ------------------------------------------------------------------ the language
    /// <summary>Stable string hash (FNV-1a); string.GetHashCode differs between runs, and every machine must write the same words.</summary>
    public static uint Hash(string s) { uint h = 2166136261; foreach (char ch in s) { h ^= ch; h *= 16777619; } return h; }
    /// <summary>A word of 2 to 4 glyphs from a seed.</summary>
    public static List<int> Word(uint seed)
    {
        var r = new Random((int)(seed & 0x7FFFFFFF)); int n = 2 + r.Next(3); var w = new List<int>(n);
        for (int i = 0; i < n; i++) w.Add(r.Next(Count));
        return w;
    }
    /// <summary>Line k of a spell's incantation: line 0 = element word + spell name; later lines = one or two words + a refrain (name or element).</summary>
    public static List<List<int>> Line(string skill, string type, int k)
    {
        var name = Word(Hash("s:" + skill)); var elem = Word(Hash("t:" + type));
        var line = new List<List<int>>();
        if (k == 0) { line.Add(elem); line.Add(name); return line; }
        var r = new Random((int)((Hash(skill) + (uint)k * 2654435761u) & 0x7FFFFFFF));
        int n = 1 + r.Next(2); for (int i = 0; i < n; i++) line.Add(Word((uint)r.Next()));
        line.Add(k % 2 == 1 ? name : elem); return line;
    }
    /// <summary>The incantation read aloud (romanised), for logs and tooltips: "Thavo kirne. ..."</summary>
    public static string Spoken(string skill, string type, int lines)
    {
        var sb = new System.Text.StringBuilder();
        for (int k = 0; k < lines; k++)
        {
            var words = new List<string>();
            foreach (var w in Line(skill, type, k)) { var t = ""; foreach (int g in w) t += Name(g); words.Add(t); }
            var l = string.Join(" ", words); if (l.Length > 0) sb.Append(char.ToUpper(l[0])).Append(l, 1, l.Length - 1).Append(k < lines - 1 ? ". " : ".");
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ layout
    /// <summary>A laid-out line: strokes in pen order (em, x from 0), each stroke's start along the total ink length, its length, the line width.</summary>
    public sealed class Laid { public readonly List<Vector2[]> Strokes = new(); public readonly List<float> Start = new(), Len = new(); public float Width, Length; }
    /// <summary>Lays out words left to right; each word gets its headline drawn after its glyphs, as the pen would.</summary>
    public static Laid Lay(List<List<int>> words)
    {
        var o = new Laid(); float x = 0;
        foreach (var w in words)
        {
            float x0 = x;
            foreach (int g in w) { foreach (var st in Glyph(g)) Add(o, st, x); x += GlyphW + Gap; }
            x -= Gap;
            Add(o, new[] { new Vector2(x0 - .06f, 1f), new Vector2(x + .1f, 1f) }, 0f);
            x += WordGap;
        }
        o.Width = Mathf.Max(.1f, x - WordGap); return o;
    }
    static void Add(Laid o, Vector2[] st, float dx)
    {
        var p = new Vector2[st.Length]; float len = 0;
        for (int i = 0; i < st.Length; i++) { p[i] = st[i] + new Vector2(dx, 0); if (i > 0) len += p[i].DistanceTo(p[i - 1]); }
        o.Strokes.Add(p); o.Start.Add(o.Length); o.Len.Add(len); o.Length += len + .12f;   // a short pen lift between strokes
    }
}

/// <summary>
/// Ribbon geometry for glowing lines (magic circles, the rune script, energy arcs): flat quads along a polyline, widened sideways
/// in the plane whose normal is given (or toward the camera for world-space arcs). Fills an ArrayMesh once or an ImmediateMesh per frame.
/// </summary>
public sealed class InkMesh
{
    public readonly List<Vector3> V = new(); public readonly List<Color> C = new();
    public int Count => V.Count;
    public void Clear() { V.Clear(); C.Clear(); }
    /// <summary>One quad from a to b; sa / sb are the half-width side vectors at each end.</summary>
    public void Seg(Vector3 a, Vector3 b, Vector3 sa, Vector3 sb, Color ca, Color cb)
    {
        V.Add(a - sa); C.Add(ca); V.Add(a + sa); C.Add(ca); V.Add(b + sb); C.Add(cb);
        V.Add(a - sa); C.Add(ca); V.Add(b + sb); C.Add(cb); V.Add(b - sb); C.Add(cb);
    }
    /// <summary>A ribbon through the first n points, w wide, widened in the plane with this normal; cols (per point) or one colour.</summary>
    public void Strip(IReadOnlyList<Vector3> p, int n, Vector3 normal, float w, Color c, bool closed = false, IReadOnlyList<Color>? cols = null)
    {
        if (n < 2) return;
        Vector3 Side(int i)
        {
            var t = closed ? p[(i + 1) % n] - p[(i - 1 + n) % n] : p[Math.Min(i + 1, n - 1)] - p[Math.Max(i - 1, 0)];
            var s = normal.Cross(t); float l = s.Length(); return l < 1e-6f ? Vector3.Zero : s * (w * .5f / l);
        }
        Color Col(int i) => cols != null ? cols[i] : c;
        var prev = Side(0);
        for (int i = 1; i < n; i++) { var cur = Side(i); Seg(p[i - 1], p[i], prev, cur, Col(i - 1), Col(i)); prev = cur; }
        if (closed) Seg(p[n - 1], p[0], prev, Side(0), Col(n - 1), Col(0));
    }
    /// <summary>A static mesh of everything added (vertex colours, no normals: drawn unshaded).</summary>
    public ArrayMesh ToMesh()
    {
        var m = new ArrayMesh(); if (V.Count == 0) return m;
        var a = new Godot.Collections.Array(); a.Resize((int)Mesh.ArrayType.Max);
        a[(int)Mesh.ArrayType.Vertex] = V.ToArray(); a[(int)Mesh.ArrayType.Color] = C.ToArray();
        m.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, a); return m;
    }
    /// <summary>Rewrites an ImmediateMesh with everything added (an empty surface is an error, so nothing is begun when empty).</summary>
    public void To(ImmediateMesh im)
    {
        im.ClearSurfaces(); if (V.Count == 0) return;
        im.SurfaceBegin(Mesh.PrimitiveType.Triangles);
        for (int i = 0; i < V.Count; i++) { im.SurfaceSetColor(C[i]); im.SurfaceAddVertex(V[i]); }
        im.SurfaceEnd();
    }
}
