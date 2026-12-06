using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Shadow Portals (data/shadow.json "portal"; 2026-12-05), Nether style. The hero builds an upright frame of Shadow Frame blocks round an
/// empty rectangle (inside at least minW x minH blocks) and lights it with a Shadow Igniter (Interact on the frame): the inside fills with
/// shadow_portal blocks and a swirling surface. Standing in it for travelTime seconds takes the hero to its linked portal. The first trip
/// from the lands makes a return portal in the Shadow Realm at the hero's place divided by scale (on solid ground, with a small brick
/// landing); the two stay linked, so going back uses the same portal. Breaking a frame block puts the portal out.
/// Lit portals and links are kept with the hero (PlayerStats.ShadowPortals). In multiplayer the host keeps the list: a friend gets it on
/// joining and every change goes through the host to everyone (Net R_Portal*); the blocks themselves travel with the other block changes.
/// </summary>
public static class ShadowPortal
{
    /// <summary>One lit portal: the inside's lowest corner (block coordinates), its size in blocks, the axis it spans (0 = along x, 1 = along z),
    /// whether it stands in the Shadow Realm, and the inside corner of the portal it leads to.</summary>
    public sealed class Rec
    {
        public int X, Y, Z, W, H, Axis; public bool Shadow, Linked; public int LX, LY, LZ;
        public string Key => $"{X},{Y},{Z}";
        public string LKey => $"{LX},{LY},{LZ}";
        public override string ToString() => $"{X},{Y},{Z},{W},{H},{Axis},{(Shadow ? 1 : 0)}" + (Linked ? $"|{LX},{LY},{LZ}" : "");
        public static Rec? Parse(string s)
        {
            var parts = s.Split('|'); var a = parts[0].Split(','); if (a.Length < 7) return null;
            var r = new Rec();
            if (!int.TryParse(a[0], out r.X) || !int.TryParse(a[1], out r.Y) || !int.TryParse(a[2], out r.Z) || !int.TryParse(a[3], out r.W) || !int.TryParse(a[4], out r.H) || !int.TryParse(a[5], out r.Axis)) return null;
            r.Shadow = a[6] == "1";
            if (parts.Length > 1) { var l = parts[1].Split(','); if (l.Length >= 3 && int.TryParse(l[0], out r.LX) && int.TryParse(l[1], out r.LY) && int.TryParse(l[2], out r.LZ)) r.Linked = true; }
            return r;
        }
        public Vector3I U => Axis == 0 ? new Vector3I(1, 0, 0) : new Vector3I(0, 0, 1);
        public Vector3I N => Axis == 0 ? new Vector3I(0, 0, 1) : new Vector3I(1, 0, 0);
        public bool Holds(Vector3I c) => Axis == 0 ? c.Z == Z && c.X >= X && c.X < X + W && c.Y >= Y && c.Y < Y + H : c.X == X && c.Z >= Z && c.Z < Z + W && c.Y >= Y && c.Y < Y + H;
        /// <summary>The middle of the inside (metres).</summary>
        public Vector3 Mid => new Vector3(X, Y, Z) * Blocks.Size + (new Vector3(U.X, 0, U.Z) * W * .5f + Vector3.Up * H * .5f + new Vector3(N.X, 0, N.Z) * .5f) * Blocks.Size;
    }

    static bool _loaded;
    static string _igniter = "shadow_igniter"; static int _minW = 2, _minH = 3, _maxW = 12, _maxH = 12; static float _travel = 2f, _cool = 4f, _scale = 8f, _check = 48f, _search = 60f, _speed = .6f;
    static Color _c1 = new(.6f, .3f, 1f), _c2 = new(.3f, .48f, 1f);   // (violet to blue: the old pink mixed to magenta, which the autoplay's broken-shader check reads as an error)
    static void Load()
    {
        ShadowGen.Load();
        if (_loaded) return; _loaded = true;
        using var doc = JsonUtil.Load("res://data/shadow.json");
        if (!doc.RootElement.TryGetProperty("portal", out var p)) return;
        _igniter = JsonUtil.S(p, "igniter", _igniter); _minW = (int)JsonUtil.F(p, "minW", 2); _minH = (int)JsonUtil.F(p, "minH", 3); _maxW = (int)JsonUtil.F(p, "maxW", 12); _maxH = (int)JsonUtil.F(p, "maxH", 12);
        _travel = JsonUtil.F(p, "travelTime", 2); _cool = JsonUtil.F(p, "cooldown", 4); _scale = Mathf.Max(1, JsonUtil.F(p, "scale", 8)); _check = JsonUtil.F(p, "checkRange", 48); _search = JsonUtil.F(p, "searchR", 60);
        _speed = JsonUtil.F(p, "speed", .6f); _c1 = Color.FromHtml(JsonUtil.S(p, "surface", "#9a4dff")); _c2 = Color.FromHtml(JsonUtil.S(p, "surface2", "#4d7bff"));
    }
    public static string Igniter { get { Load(); return _igniter; } }

    // ---------------------------------------------------------------- the list of lit portals
    static readonly Dictionary<string, Rec> _all = new();
    static PlayerStats? _for; static bool _asked;
    /// <summary>The host (or a game alone) keeps the list with the hero; a friend in someone's world only holds the host's copy.</summary>
    static bool Keeper => !Net.Active || Net.IsHost;
    /// <summary>A new world (Builder.BuildAll): the list is read again from the hero or asked of the host.</summary>
    public static void Reset() { _all.Clear(); _for = null; _asked = false; _inT = 0; _cd = _cool; _pending.Clear(); _going = false; }
    static void Ensure()
    {
        if (Keeper)
        {
            var d = Game.D; if (d == null || ReferenceEquals(d, _for)) return;
            _for = d; _all.Clear(); d.ShadowPortals ??= new();
            foreach (var s in d.ShadowPortals) if (Rec.Parse(s) is { } r) _all[r.Key] = r;
        }
        else if (!_asked && Net.I != null) { _asked = true; _all.Clear(); Net.I.PortalAsk(); }
    }
    static void Save()
    {
        if (!Keeper || Game.D == null) return;
        Game.D.ShadowPortals ??= new(); Game.D.ShadowPortals.Clear();
        foreach (var r in _all.Values) Game.D.ShadowPortals.Add(r.ToString());
    }
    /// <summary>Puts a portal in the list (here and, through the host, for everyone).</summary>
    static void Put(Rec r) { _all[r.Key] = r; Save(); Net.I?.PortalSend(r.ToString(), false); }
    static void Drop(Rec r) { _all.Remove(r.Key); DropVisual(r.Key); Save(); Net.I?.PortalSend(r.Key, true); }
    /// <summary>Net: the host's word on one portal (set, or removed when del), or the whole list (a friend joining).</summary>
    internal static void Apply(string s, bool del)
    {
        if (del) { _all.Remove(s); DropVisual(s); Save(); return; }
        if (Rec.Parse(s) is { } r) { _all[r.Key] = r; Save(); }
    }
    internal static void ApplyList(string all) { _all.Clear(); foreach (var s in all.Split(';', StringSplitOptions.RemoveEmptyEntries)) Apply(s, false); }
    internal static string ListText() { Ensure(); return string.Join(";", Values()); }
    static IEnumerable<string> Values() { foreach (var r in _all.Values) yield return r.ToString(); }
    static Rec? Holding(Vector3I c) { foreach (var r in _all.Values) if (r.Holds(c)) return r; return null; }

    // ---------------------------------------------------------------- finding a frame
    /// <summary>The empty (or portal-filled) rectangle in the frame's plane next to block b: its corner, size and axis, or null.</summary>
    static Rec? Detect(BlockArea a, Vector3I b, byte inside)
    {
        Load(); byte frame = ShadowGen.Frame;
        for (int axis = 0; axis < 2; axis++)
        {
            var u = axis == 0 ? new Vector3I(1, 0, 0) : new Vector3I(0, 0, 1);
            foreach (var s in new[] { b, b + u, b - u, b + Vector3I.Up, b + Vector3I.Down })
            {
                if (a.Get(s.X, s.Y, s.Z) != inside) continue;
                var seen = new HashSet<Vector3I> { s }; var q = new Queue<Vector3I>(); q.Enqueue(s); bool ok = true;
                int lim = _maxW * _maxH;
                while (q.Count > 0 && ok)
                {
                    var c = q.Dequeue();
                    foreach (var d in new[] { u, -u, Vector3I.Up, Vector3I.Down })
                    {
                        var n = c + d; if (seen.Contains(n)) continue;
                        byte id = a.Get(n.X, n.Y, n.Z);
                        if (id == inside) { seen.Add(n); q.Enqueue(n); if (seen.Count > lim) { ok = false; break; } }
                        else if (id != frame) { ok = false; break; }   // open to the world, or walled with something else
                    }
                }
                if (!ok) continue;
                int x0 = int.MaxValue, y0 = int.MaxValue, z0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue, z1 = int.MinValue;
                foreach (var c in seen) { x0 = Math.Min(x0, c.X); y0 = Math.Min(y0, c.Y); z0 = Math.Min(z0, c.Z); x1 = Math.Max(x1, c.X); y1 = Math.Max(y1, c.Y); z1 = Math.Max(z1, c.Z); }
                int w = axis == 0 ? x1 - x0 + 1 : z1 - z0 + 1, h = y1 - y0 + 1;
                if (w * h != seen.Count || w < _minW || h < _minH || w > _maxW || h > _maxH) continue;   // not a full rectangle, or the wrong size
                var r = new Rec { X = x0, Y = y0, Z = z0, W = w, H = h, Axis = axis };
                if (FrameWhole(a, r) == true) return r;
            }
        }
        return null;
    }
    /// <summary>Every frame block round the inside is there (corners optional): true; one gone: false; not loaded: null.</summary>
    static bool? FrameWhole(BlockArea a, Rec r)
    {
        byte frame = ShadowGen.Frame; var u = r.U; var o = new Vector3I(r.X, r.Y, r.Z);
        bool? Is(Vector3I c) { byte id = a.Get(c.X, c.Y, c.Z); return id == 255 ? null : id == frame; }
        for (int i = 0; i < r.W; i++)
        {
            if (Is(o + u * i + Vector3I.Down) is not { } b1) return null; if (!b1) return false;
            if (Is(o + u * i + Vector3I.Up * r.H) is not { } b2) return null; if (!b2) return false;
        }
        for (int j = 0; j < r.H; j++)
        {
            if (Is(o - u + Vector3I.Up * j) is not { } b1) return null; if (!b1) return false;
            if (Is(o + u * r.W + Vector3I.Up * j) is not { } b2) return null; if (!b2) return false;
        }
        return true;
    }
    static void FillInside(Rec r, byte id)
    {
        var w = BlockWorld.I; if (w == null) return; var u = r.U;
        for (int j = 0; j < r.H; j++) for (int i = 0; i < r.W; i++)
        {
            var c = new Vector3I(r.X, r.Y, r.Z) + u * i + Vector3I.Up * j;
            if (id == 0 && w.Area?.Get(c.X, c.Y, c.Z) != ShadowGen.Portal) continue;   // putting out: only the portal's own blocks go
            w.Change(c.X, c.Y, c.Z, id, (byte)r.Axis, true);
        }
    }

    // ---------------------------------------------------------------- lighting (Player.BlockUseInput)
    /// <summary>Interact on a Shadow Frame: the prompt, and lighting the frame with an igniter. Null when the block is not a frame.</summary>
    public static bool? BlockUse(Player p, BlockArea a, Vector3I b, byte id)
    {
        Load();
        if (id == 0 || id == 255 || id != ShadowGen.Frame || ShadowGen.Frame == 0) return null;
        int have = Game.D.Mats.GetValueOrDefault(_igniter);
        string key = "[" + Inputs.KeyOf(Inputs.Use) + "] ";
        if (p.Prompt == "") p.Prompt = have > 0 ? key + "Light the Shadow Portal  (" + have + " Shadow Igniter" + (have == 1 ? ")" : "s)") : "Shadow Frame: light it with a Shadow Igniter (Crafting > Blocks)";
        if (!Input.IsActionJustPressed(Inputs.Use)) return false;
        if (have <= 0) { Ui.Note("You need a Shadow Igniter (Crafting > Blocks) to light the frame.", new Color(1, .6f, .5f)); return true; }
        if (Detect(a, b, 0) is not { } r)
        {
            if (Detect(a, b, ShadowGen.Portal) != null) { Ui.Note("This portal is already lit. Stand in it to cross.", new Color(.8f, .6f, 1f)); return true; }
            Ui.Note($"The frame must stand upright round an empty space at least {_minW} wide and {_minH} tall (at most {_maxW} x {_maxH}).", new Color(1, .6f, .5f));
            Sfx.Play("fizzle", .7f); return true;
        }
        Ensure();
        r.Shadow = ShadowGen.Inside(r.Mid.X, r.Mid.Z);
        FillInside(r, ShadowGen.Portal);
        Game.D.Mats[_igniter] = have - 1; if (have - 1 <= 0) Game.D.Mats.Remove(_igniter);
        Put(r); Game.Notify();
        Ui.Note(r.Shadow ? "The portal opens. Where it leads is not yet known." : "The Shadow Portal opens. Stand in it to cross into the Shadow Realm.", new Color(.8f, .6f, 1f));
        Sfx.Play("portal", .9f, .8f);
        return true;
    }

    // ---------------------------------------------------------------- the tick (ShadowRealmNode)
    static float _inT, _cd, _chkT, _whyT; static bool _going;
    /// <summary>A return portal waiting for its blocks to be loaded: (inside, the portal it leads back to).</summary>
    static readonly List<(Rec r, float wait)> _pending = new();
    internal static void Tick(float dt)
    {
        Load(); Ensure();
        var pl = Player.Instance; var w = BlockWorld.I;
        if (pl == null || !GodotObject.IsInstanceValid(pl) || w?.Area is not { } a || Dungeon.Active || Arenas.Active) { _inT = 0; return; }
        _cd = Mathf.Max(0, _cd - dt);
        // waiting return portals: built once their ground is here
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            var (r, wait) = _pending[i];
            if (Shown(w, r.Mid) || wait > 20f) { _pending.RemoveAt(i); BuildReturn(r); }
            else _pending[i] = (r, wait + dt);
        }
        // standing in a portal
        _whyT -= dt;
        if ((_going || _cd > 0) && _whyT <= 0 && Holding(Blocks.Cell(pl.GlobalPosition + Vector3.Up * .2f)) != null)
        { _whyT = 1f; GD.Print($"[PORTAL] in a portal but held: going {_going}, cooldown {_cd:0.0}, load screen {LoadScreen.Busy}"); }
        if (!_going && _cd <= 0 && !LoadScreen.Busy)
        {
            // the body, not only the feet's cell: any portal block the hero's body overlaps (its centre and its rim, at the feet and the chest)
            Vector3I? hitCell = null; var pp = pl.GlobalPosition;
            foreach (var o in new[] { Vector3.Zero, new Vector3(.3f, 0, 0), new Vector3(-.3f, 0, 0), new Vector3(0, 0, .3f), new Vector3(0, 0, -.3f) })
                foreach (float h in new[] { .2f, 1.1f })
                {
                    var c = Blocks.Cell(pp + o + Vector3.Up * h);
                    if (a.Get(c.X, c.Y, c.Z) == ShadowGen.Portal) { hitCell = c; goto found; }
                }
            // or standing right at a known lit portal's opening (within 0.9 m of its plane, inside its width and height): a hero held at the
            // threshold (the floor's edge, a step, the frame's rim) never got his body's points into the portal's cells (round 5: the return
            // portal in the Shadow Realm, "1.3 m from the spot inside")
            foreach (var r in _all.Values)
            {
                if ((r.Mid - pp).LengthSquared() > 36f || a.Get(r.X, r.Y, r.Z) != ShadowGen.Portal) continue;
                var u = new Vector3(r.U.X, 0, r.U.Z); var nn = new Vector3(r.N.X, 0, r.N.Z);
                var l = pp - new Vector3(r.X, r.Y, r.Z) * Blocks.Size;
                float along = l.Dot(u), across = l.Dot(nn) - .5f * Blocks.Size, up = l.Y;
                if (along > .1f && along < r.W * Blocks.Size - .1f && Mathf.Abs(across) < 1f && up > -1.2f && up < r.H * Blocks.Size - 1f)
                { hitCell = new Vector3I(r.X, r.Y, r.Z); break; }
                // near but not counted: say why, once a second (autoplay rounds 5-6: "1.1 m from the spot inside" and no crossing)
                if (Mathf.Abs(across) < 3f && _whyT <= 0)
                { _whyT = 1f; GD.Print($"[PORTAL] near {r.Key} but not in it: along {along:0.00} of {r.W * Blocks.Size:0.0}, across {across:0.00}, up {up:0.00}, hero {pp}"); }
            }
            found:
            if (hitCell is { } f)
            {
                if (_inT == 0) Ui.Note("The portal pulls at you...", new Color(.8f, .6f, 1f));
                _inT += dt;
                if (_inT >= _travel) { _inT = 0; Go(a, f); }
            }
            else _inT = 0;
        }
        // broken frames put their portals out (checked near the hero, where the blocks are loaded)
        _chkT -= dt;
        if (_chkT <= 0 && !_going && _pending.Count == 0)
        {
            _chkT = 1f;
            foreach (var r in new List<Rec>(_all.Values))
            {
                if ((r.Mid - pl.GlobalPosition).Length() > _check || !w.ReadyAround(r.Mid, 0)) continue;
                if (FrameWhole(a, r) != false) continue;
                FillInside(r, 0); Drop(r);
                if (r.Linked && _all.TryGetValue(r.LKey, out var o)) { o.Linked = false; Put(o); }
                Ui.Note("A Shadow Portal went out: its frame is broken.", new Color(.8f, .6f, 1f));
            }
        }
        Visuals(pl.GlobalPosition, dt);
    }

    // ---------------------------------------------------------------- travel
    static void Go(BlockArea a, Vector3I cell)
    {
        var r = Holding(cell) ?? Detect(a, cell, ShadowGen.Portal);
        if (r == null) return;
        if (!_all.ContainsKey(r.Key)) { r.Shadow = ShadowGen.Inside(r.Mid.X, r.Mid.Z); Put(r); }   // portal blocks from before the list knew them
        var pl = Player.Instance!;
        Rec? dest = null; bool build = false;
        if (r.Linked) dest = _all.GetValueOrDefault(r.LKey) ?? new Rec { X = r.LX, Y = r.LY, Z = r.LZ, W = 2, H = 3, Axis = r.Axis, Shadow = !r.Shadow, Linked = true, LX = r.X, LY = r.Y, LZ = r.Z };
        if (dest == null && !r.Shadow) { dest = FindLanding(r); build = true; }
        if (dest == null)
        {   // a portal lit in the Shadow Realm that leads nowhere: back to the hero's home
            Ui.Note("This portal is linked to nothing. The Shadow spits you out at home.", new Color(.8f, .6f, 1f));
            Travel(Ui.SpawnPoint + Vector3.Up * .3f, pl.Rotation.Y, "The Lands", "The portal had no other side", null);
            return;
        }
        if (build) { dest.Linked = true; dest.LX = r.X; dest.LY = r.Y; dest.LZ = r.Z; r.Linked = true; r.LX = dest.X; r.LY = dest.Y; r.LZ = dest.Z; Put(r); Put(dest); }
        bool toShadow = dest.Shadow;
        var n = new Vector3(dest.N.X, 0, dest.N.Z);
        var at = new Vector3(dest.Mid.X, Blocks.M(dest.Y) + .1f, dest.Mid.Z) + n * 2f * Blocks.Size;
        float yaw = Mathf.Atan2(n.X, n.Z);
        // the far side's blocks are checked (and made, if missing) once its ground is loaded
        Travel(at, yaw, toShadow ? ShadowRealm.Name : "The Lands", toShadow ? "Through the Shadow Portal" : "Back through the Shadow Portal", dest);
    }
    static void Travel(Vector3 at, float yaw, string title, string sub, Rec? ensure)
    {
        var pl = Player.Instance; if (pl == null) return;
        _going = true; _cd = _cool;
        LoadScreen.Cut(title, sub, "Crossing over");
        if (pl.Mounted) pl.ToggleMount();
        pl.Teleport(at, yaw);
        World.ForceRealm(ShadowRealm.RealmAt(at));
        Sfx.Play("portal", 1f, .7f);
        ArriveBehindScreen(at, ensure);
    }
    /// <summary>
    /// Behind the load screen: waits (10 s at most) for the hero's 3 x 3 chunks and the far portal's own chunk (BlockWorld streams at the
    /// load-screen pace while the hero's ring is missing), builds or relights the far portal, then lifts the screen. The crossing used to lift
    /// at once and the return portal came up to 20 s later, so a hero stepped out onto ground still streaming in (round 18).
    /// </summary>
    /// <summary>The chunk holding p is made and shown (not skipped as out of bounds, as ReadyAround does: an edit there would go nowhere).</summary>
    static bool Shown(BlockWorld w, Vector3 p)
    {
        var a = w.Area; if (a == null) return false;
        return a.Chunks.TryGetValue(BlockArea.CKey(a.CFloor(Blocks.Cell(p.X)), a.CFloor(Blocks.Cell(p.Z))), out var c) && c.State >= 5;
    }
    static async void ArriveBehindScreen(Vector3 at, Rec? ensure)
    {
        try
        {
            var w = BlockWorld.I; ulong t0 = Time.GetTicksMsec();
            while (w != null && GodotObject.IsInstanceValid(w) && w.IsInsideTree() && (Time.GetTicksMsec() - t0) < 10000)
            {
                var pl = Player.Instance; var here = pl != null && GodotObject.IsInstanceValid(pl) ? pl.GlobalPosition : at;
                if (w.ReadyAround(here, 1) && (ensure == null || Shown(w, ensure.Mid))) break;
                await w.ToSignal(w.GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            if (ensure != null)
            {
                if (w != null && GodotObject.IsInstanceValid(w) && Shown(w, ensure.Mid) && w.Area is { } a)
                {
                    BuildReturn(ensure);
                    // the hero stands on the landing right in front of the lit portal (round 19: "no return portal within 14 blocks"): two
                    // cells out from the opening's middle, on the brick landing BuildReturn laid, wherever the crossing put him
                    var pl = Player.Instance;
                    var n = new Vector3(ensure.N.X, 0, ensure.N.Z);
                    var front = new Vector3(ensure.Mid.X, Blocks.M(ensure.Y) + .05f, ensure.Mid.Z) + n * 2f * Blocks.Size;
                    bool lit = a.Get(ensure.X, ensure.Y, ensure.Z) == ShadowGen.Portal;
                    if (pl != null && GodotObject.IsInstanceValid(pl))
                    {
                        float off = pl.GlobalPosition.DistanceTo(front);
                        bool inside = ensure.Holds(Blocks.Cell(pl.GlobalPosition + Vector3.Up * .2f));
                        if ((off > .5f || inside) && pl.Fits(front)) pl.Teleport(front, Mathf.Atan2(n.X, n.Z));
                        GD.Print($"[PORTAL] far portal {ensure.Key} at {ensure.Mid} lit {lit}, frame whole {FrameWhole(a, ensure)}; hero was {off:0.0} m from its landing{(inside ? " (inside the opening)" : "")}, now {pl.GlobalPosition.DistanceTo(ensure.Mid):0.0} m from the portal");
                    }
                    if (!lit) _pending.Add((ensure, 0f));
                }
                else _pending.Add((ensure, 0f));   // (not in after 10 s: built by Tick once it is)
            }
            GD.Print($"[PORTAL] arrived: ground in after {(Time.GetTicksMsec() - t0) / 1000f:0.0} s");
        }
        catch (Exception e) { GD.PushWarning("[PORTAL] arrival: " + e.Message); if (ensure != null) _pending.Add((ensure, 0f)); }
        await LoadScreen.Lift(() => { _going = false; _cd = _cool; }, .6f, 8f);
    }
    /// <summary>Builds a portal's frame and lights it if its blocks are not there (the first trip, or a broken return portal), with a brick
    /// landing in front and behind and the air cleared round it.</summary>
    static void BuildReturn(Rec r)
    {
        var w = BlockWorld.I; var a = w?.Area; if (w == null || a == null) return;
        if (FrameWhole(a, r) == true) { if (a.Get(r.X, r.Y, r.Z) != ShadowGen.Portal) FillInside(r, ShadowGen.Portal); if (!_all.ContainsKey(r.Key)) Put(r); return; }
        var u = r.U; var n = r.N; var o = new Vector3I(r.X, r.Y, r.Z);
        for (int i = -2; i <= r.W + 1; i++)
            for (int k = -2; k <= 2; k++)
            {
                var c = o + u * i + n * k;
                byte below = a.Get(c.X, c.Y - 1, c.Z);
                if (below == 0 || below == ShadowGen.LavaId || (below != 255 && Blocks.Def(below).IsFluid)) w.Change(c.X, c.Y - 1, c.Z, ShadowGen.Bricks, 0, true);   // a landing over air or lava
                if (Mathf.Abs(k) <= 2 && i >= -1 && i <= r.W) w.Change(c.X, c.Y - 1, c.Z, ShadowGen.Bricks, 0, true);
                for (int j = 0; j <= r.H + 1; j++)
                {
                    bool frameCell = k == 0 && (i == -1 || i == r.W || j == r.H) && i >= -1 && i <= r.W;
                    if (frameCell || k == 0 && i >= 0 && i < r.W && j < r.H) continue;
                    byte id = a.Get(c.X, c.Y + j, c.Z); if (id != 0 && id != 255) w.Change(c.X, c.Y + j, c.Z, 0, 0, true);
                }
            }
        for (int i = -1; i <= r.W; i++) { w.Change(o.X + u.X * i, r.Y - 1, o.Z + u.Z * i, ShadowGen.Frame, 0, true); w.Change(o.X + u.X * i, r.Y + r.H, o.Z + u.Z * i, ShadowGen.Frame, 0, true); }
        for (int j = 0; j < r.H; j++) { w.Change(o.X - u.X, r.Y + j, o.Z - u.Z, ShadowGen.Frame, 0, true); w.Change(o.X + u.X * r.W, r.Y + j, o.Z + u.Z * r.W, ShadowGen.Frame, 0, true); }
        for (int j = 0; j < r.H; j++) for (int i = 0; i < r.W; i++) w.Change(o.X + u.X * i, r.Y + j, o.Z + u.Z * i, ShadowGen.Portal, (byte)r.Axis, true);
        if (!_all.ContainsKey(r.Key)) Put(r);
        Sfx.Play("portal", .8f, .6f);
    }
    /// <summary>Where a new portal from the lands comes out: the source's place divided by scale, then the nearest flat, solid, open ground.</summary>
    static Rec? FindLanding(Rec src)
    {
        ShadowGen.Load(); var o = ShadowGen.Outpost;
        var m = src.Mid; float lim = ShadowGen.Radius - 50f;
        float tx = ShadowGen.Cx + Mathf.Clamp(m.X / _scale, -lim, lim), tz = ShadowGen.Cz + Mathf.Clamp(m.Z / _scale, -lim, lim);
        bool Good(float x, float z, out int top)
        {
            top = 0; int bx = Blocks.Cell(x), bz = Blocks.Cell(z); var c = ShadowGen.Column(bx, bz);
            if (c.Lava || c.Wall || c.SpTop > c.Top || c.At != null || c.Crystal) return false;
            if (c.IsTop > c.IsBot && c.IsBot < c.Top + 8) return false;   // (a floating island low overhead: the portal half inside it)
            if (o != null && new Vector2(x - o.X, z - o.Z).Length() < 34f) return false;   // not in Duskwatch itself
            top = c.Top;
            for (int dz = -3; dz <= 3; dz += 3) for (int dx = -3; dx <= 3; dx += 3)
            {
                var e = ShadowGen.Column(bx + dx, bz + dz);
                if (e.Lava || e.Wall || e.SpTop > e.Top || Math.Abs(e.Top - c.Top) > 1 || e.At != null || e.IsTop > e.IsBot && e.IsBot < c.Top + 8) return false;
            }
            return true;
        }
        int found = int.MinValue; float fx = tx, fz = tz;
        for (float rad = 0; rad <= _search && found == int.MinValue; rad += 3f)
        {
            int steps = rad == 0 ? 1 : Mathf.CeilToInt(Mathf.Tau * rad / 3f);
            for (int s = 0; s < steps; s++)
            {
                float ang = s * Mathf.Tau / steps, x = tx + Mathf.Cos(ang) * rad, z = tz + Mathf.Sin(ang) * rad;
                if (Good(x, z, out int top)) { found = top; fx = x; fz = z; break; }
            }
        }
        if (found == int.MinValue && o != null)   // nothing flat near: just outside Duskwatch's wall
        { fx = o.X + 38f; fz = o.Z; found = ShadowGen.Column(Blocks.Cell(fx), Blocks.Cell(fz)).Top; }
        if (found == int.MinValue) return null;
        var r = new Rec { W = 2, H = 3, Axis = src.Axis, Shadow = true, Y = found };
        int cx = Blocks.Cell(fx), cz = Blocks.Cell(fz);
        if (r.Axis == 0) { r.X = cx - 1; r.Z = cz; } else { r.X = cx; r.Z = cz - 1; }
        return r;
    }

    // ---------------------------------------------------------------- the swirling surface
    static Node3D? _vis; static ShaderMaterial? _mat;
    static readonly Dictionary<string, MeshInstance3D> _shown = new();
    internal static void ClearVisuals() { _shown.Clear(); if (_vis != null && GodotObject.IsInstanceValid(_vis)) _vis.QueueFree(); _vis = null; }
    static void DropVisual(string key) { if (_shown.Remove(key, out var m) && GodotObject.IsInstanceValid(m)) m.QueueFree(); }
    static void Visuals(Vector3 me, float dt)
    {
        if (Net.Dedicated || Game.Root == null) return;
        if (_vis == null || !GodotObject.IsInstanceValid(_vis)) { _vis = new Node3D { Name = "ShadowPortals" }; Game.Root.AddChild(_vis); _shown.Clear(); }
        _mat ??= new ShaderMaterial { Shader = new Shader { Code = Swirl } };
        _mat.SetShaderParameter("c1", _c1); _mat.SetShaderParameter("c2", _c2); _mat.SetShaderParameter("speed", _speed);
        var a = BlockWorld.I?.Area;
        foreach (var r in _all.Values)
        {
            bool near = (r.Mid - me).Length() < 100f && a != null && a.Get(r.X, r.Y, r.Z) == ShadowGen.Portal;
            if (!near) { DropVisual(r.Key); continue; }
            if (_shown.ContainsKey(r.Key)) continue;
            var q = new MeshInstance3D { Name = "Portal", Mesh = new QuadMesh { Size = new Vector2(r.W, r.H) * Blocks.Size }, MaterialOverride = _mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            _vis.AddChild(q); q.GlobalPosition = r.Mid; q.Rotation = new Vector3(0, r.Axis == 0 ? 0 : Mathf.Pi / 2, 0);
            _shown[r.Key] = q;
        }
        foreach (var k in new List<string>(_shown.Keys)) if (!_all.ContainsKey(k)) DropVisual(k);
    }
    const string Swirl = @"
shader_type spatial;
render_mode unshaded, cull_disabled, blend_mix, depth_draw_never;
uniform vec4 c1 : source_color = vec4(0.6, 0.3, 1.0, 1.0);
uniform vec4 c2 : source_color = vec4(1.0, 0.23, 0.48, 1.0);
uniform float speed = 0.6;
void fragment(){
  vec2 p = UV * 2.0 - 1.0; float r = length(p), a = atan(p.y, p.x);
  float t = TIME * speed;
  float sw = sin(a * 3.0 + r * 9.0 - t * 4.0) * 0.5 + 0.5;
  float n = sin(p.x * 7.0 + t * 2.3) * sin(p.y * 5.0 - t * 1.7) * 0.5 + 0.5;
  vec3 col = mix(c1.rgb, c2.rgb, sw * 0.6 + n * 0.4);
  float edge = 1.0 - smoothstep(0.6, 1.05, max(abs(p.x), abs(p.y)));   // (smoothstep with edge0 > edge1 is undefined in GLSL: on Vulkan it gave 0, an invisible portal)
  // mixed, not added: added light on a sunny grass-and-stone scene was all but invisible (autoplay round 3: an empty frame)
  ALBEDO = col * (0.55 + 0.6 * sw);
  ALPHA = clamp(0.82 * edge, 0.0, 1.0);
}";
}

/// <summary>Shadow Portals in multiplayer (ShadowPortal.cs): the host keeps the list of lit portals; changes go through it to everyone.</summary>
public partial class Net
{
    /// <summary>A portal lit, linked or put out here: to the host, which tells everyone (the host tells everyone itself).</summary>
    public void PortalSend(string rec, bool del)
    {
        if (!Active) return;
        if (_server) Broadcast(MethodName.R_PortalSet, rec, del); else RpcId(1, MethodName.R_PortalUp, rec, del);
    }
    /// <summary>A friend: the host's list, once, on entering its world.</summary>
    public void PortalAsk() { if (Active && !_server) RpcId(1, MethodName.R_PortalAsk); }
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void R_PortalUp(string rec, bool del) { if (!_server) return; ShadowPortal.Apply(rec, del); Broadcast(MethodName.R_PortalSet, rec, del); }
    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void R_PortalSet(string rec, bool del) { if (!_server) ShadowPortal.Apply(rec, del); }
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void R_PortalAsk() { if (_server) RpcId(Sender, MethodName.R_PortalList, ShadowPortal.ListText()); }
    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void R_PortalList(string all) => ShadowPortal.ApplyList(all);
}
