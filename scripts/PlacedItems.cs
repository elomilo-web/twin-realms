using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// One thing set down in the world (saved with the hero in PlayerStats.Placed). Kind "pl" = a placeable (data/placeables.json, Pl = its id;
/// Mat = the pack material it came from), "mat" = a stack of a material (N of Mat), "item" = one pack item (Item, exactly as it was).
/// World: "" the hero's own world (also what a host keeps for its friends), "guest" records live only in memory on a visiting friend.
/// Area: the block area key ("overworld"). X/Y/Z: the bottom centre in metres; Yaw radians; Wall: hung on a wall.
/// V: the record format (PlacedItems.Ver); newer records than this build knows are kept as they are and still shown.
/// </summary>
public class PlacedSave
{
    public int V = 1;
    public string Id = "", World = "", Area = "overworld", Kind = "mat", Mat = "", Pl = "", Owner = "";
    public int N = 1; public Item? Item;
    public float X, Y, Z, Yaw; public bool Wall;
}

/// <summary>A placeable from data/placeables.json (format in its "_help").</summary>
public sealed class PlDef
{
    public sealed class Part { public string M = ""; public Vector3 At; public float Yaw, H, S = 1f; public Vector2 Tilt; }
    public sealed class Box { public Vector3 Size = Vector3.One * .3f, At; public Color Col = Colors.White; }
    public string Id = "", Name = "", Item = "", Station = "", Mount = "floor"; public int Capacity = 27, Hits = 2, Out = 1, Price, Value = 5;
    public float WallYaw, FireSize = 1f; public bool Solid, Hand; public Vector3? Fire; public Color Col = new(.6f, .45f, .3f);
    public (Color col, float range, float energy, Vector3 at)? Light;
    public readonly List<Part> Parts = new(); public readonly List<Box> Boxes = new(); public readonly Dictionary<string, int> Cost = new();
    /// <summary>The footprint (2026-12-05): X = across, Y = deep (blocks; small things: quarter blocks), Z = tall (blocks); 0 = free.
    /// Fit "stretch" fills it exactly, else a uniform scale fits the model inside. Scale: an extra multiplier. Small: the 4 x 4 sub-grid.</summary>
    public Vector3 Fp; public bool Small; public string Fit = ""; public float Scale = 1f;
    public bool HasFp => Fp.X > 0 || Fp.Y > 0 || Fp.Z > 0;
    /// <summary>The grid cell this thing snaps to: a block, or a quarter block for small things.</summary>
    public float Unit => Small ? Blocks.Size / 4f : Blocks.Size;
    /// <summary>The footprint in metres in the model's space: x across, y tall, z deep (0 = free).</summary>
    public Vector3 FootM => new(Fp.X * Unit, Fp.Z * Blocks.Size, Fp.Y * Unit);
    public int CellsX => Math.Max(1, Mathf.CeilToInt(Fp.X - .01f));
    public int CellsZ => Math.Max(1, Mathf.CeilToInt(Fp.Y - .01f));
    public int CellsH => Math.Max(1, Mathf.CeilToInt(Fp.Z - .01f));
}

/// <summary>
/// Placed things: the data (data/placeables.json), the world objects (PlacedNode), streaming them in and out around the hero per world and
/// area, taking them back, stations among them (Stations.Near), and the multiplayer side (the host keeps them; NetPlaced.cs carries them).
/// Holding and placing is in ItemPlace.cs.
/// </summary>
public static class PlacedItems
{
    public const int Ver = 1;
    public static readonly Dictionary<string, PlDef> Defs = new();
    static readonly Dictionary<string, PlDef> _byItem = new();
    static JsonDocument? _doc; static JsonElement _root;
    public static JsonElement Root { get { Load(); return _root; } }

    public static void Load()
    {
        if (_doc != null) return;
        _doc = JsonUtil.Load("res://data/placeables.json"); _root = _doc.RootElement;
        if (!_root.TryGetProperty("placeables", out var ps) || ps.ValueKind != JsonValueKind.Object) return;
        foreach (var p in ps.EnumerateObject())
        {
            if (p.Name.StartsWith("_") || p.Value.ValueKind != JsonValueKind.Object) continue; var e = p.Value;
            var d = new PlDef
            {
                Id = p.Name, Name = JsonUtil.S(e, "n", p.Name), Item = JsonUtil.S(e, "item", "pl_" + p.Name), Station = JsonUtil.S(e, "station"), Mount = JsonUtil.S(e, "mount", "floor"),
                Capacity = Math.Max(1, (int)JsonUtil.F(e, "capacity", 27)), Hits = (int)JsonUtil.F(e, "hits", 2), Out = Math.Max(1, (int)JsonUtil.F(e, "out", 1)), Price = (int)JsonUtil.F(e, "price"),
                Value = (int)JsonUtil.F(e, "value", 5), WallYaw = JsonUtil.F(e, "wallYaw"), FireSize = JsonUtil.F(e, "fireSize", 1f),
                Solid = e.TryGetProperty("solid", out var so) && so.ValueKind == JsonValueKind.True, Hand = e.TryGetProperty("hand", out var ha) && ha.ValueKind == JsonValueKind.True,
            };
            if (Color.HtmlIsValid(JsonUtil.S(e, "color"))) d.Col = Color.FromHtml(JsonUtil.S(e, "color"));
            if (e.TryGetProperty("fp", out var fpe) && fpe.ValueKind == JsonValueKind.Array && fpe.GetArrayLength() >= 2)
                d.Fp = new Vector3(fpe[0].GetSingle(), fpe[1].GetSingle(), fpe.GetArrayLength() >= 3 ? fpe[2].GetSingle() : 0f);
            d.Small = e.TryGetProperty("small", out var sm) && sm.ValueKind == JsonValueKind.True;
            d.Fit = JsonUtil.S(e, "fit"); d.Scale = JsonUtil.F(e, "scale", 1f);
            if (V3(e, "fire") is { } fv) d.Fire = fv;
            if (e.TryGetProperty("light", out var li) && li.ValueKind == JsonValueKind.Object)
                d.Light = (Color.HtmlIsValid(JsonUtil.S(li, "color")) ? Color.FromHtml(JsonUtil.S(li, "color")) : new Color(1f, .7f, .4f), JsonUtil.F(li, "range", 6), JsonUtil.F(li, "energy", 1), V3(li, "at") ?? new Vector3(0, .5f, 0));
            string model = JsonUtil.S(e, "model");
            if (model != "") d.Parts.Add(new PlDef.Part { M = model, H = JsonUtil.F(e, "h"), S = JsonUtil.F(e, "s", 1f) });
            if (e.TryGetProperty("parts", out var pa) && pa.ValueKind == JsonValueKind.Array)
                foreach (var x in pa.EnumerateArray())
                {
                    if (x.ValueKind != JsonValueKind.Object) continue; var t = V3(x, "tilt");
                    d.Parts.Add(new PlDef.Part { M = JsonUtil.S(x, "m"), At = V3(x, "at") ?? Vector3.Zero, Yaw = JsonUtil.F(x, "yaw"), H = JsonUtil.F(x, "h"), S = JsonUtil.F(x, "s", 1f), Tilt = x.TryGetProperty("tilt", out var tl) && tl.ValueKind == JsonValueKind.Array && tl.GetArrayLength() >= 2 ? new Vector2(tl[0].GetSingle(), tl[1].GetSingle()) : Vector2.Zero });
                }
            if (e.TryGetProperty("boxes", out var bx) && bx.ValueKind == JsonValueKind.Array)
                foreach (var x in bx.EnumerateArray())
                    if (x.ValueKind == JsonValueKind.Object)
                        d.Boxes.Add(new PlDef.Box { Size = V3(x, "size") ?? Vector3.One * .3f, At = V3(x, "at") ?? Vector3.Zero, Col = Color.HtmlIsValid(JsonUtil.S(x, "color")) ? Color.FromHtml(JsonUtil.S(x, "color")) : Colors.White });
            if (e.TryGetProperty("cost", out var c) && c.ValueKind == JsonValueKind.Object)
                foreach (var k in c.EnumerateObject()) if (k.Value.ValueKind == JsonValueKind.Number) d.Cost[Blocks.DropItem(k.Name)] = k.Value.GetInt32();
            Defs[d.Id] = d; _byItem.TryAdd(d.Item, d);
        }
    }
    static Vector3? V3(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() >= 3 ? new Vector3(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle()) : null;
    public static float F(string k, float d) { Load(); return JsonUtil.F(_root, k, d); }
    /// <summary>The placeable a pack material places as (furniture "pl_*", or a station / chest block item), or null.</summary>
    public static PlDef? ForItem(string mat) { Load(); return _byItem.TryGetValue(mat, out var d) ? d : null; }
    public static PlDef? Def(string id) { Load(); return Defs.TryGetValue(id, out var d) ? d : null; }
    /// <summary>GatherDb.Load: the furniture materials ("pl_<id>") with their names, gold values and colours.</summary>
    public static void AddMats(Dictionary<string, MatDef> mats)
    {
        Load();
        foreach (var d in Defs.Values) if (d.Item.StartsWith("pl_") && !mats.ContainsKey(d.Item)) mats[d.Item] = new MatDef { Id = d.Item, Name = d.Name, Value = d.Value, Col = d.Col };
    }

    // ---------------------------------------------------------------- where we are
    /// <summary>Which world's records show: "" the hero's own (also when hosting), "guest" a friend's world, "online" the online server (none).</summary>
    public static string WorldTag => Stead.WorldTag;
    public static string AreaNow => Dungeon.Active ? "dungeon" : Arenas.Active ? "arena" : BlockWorld.Enabled && BlockWorld.I?.Area is { } a ? a.Key : "overworld";
    static readonly List<PlacedSave> _guest = new();
    /// <summary>The records of the world we are in (the hero's save, or what the host sent while visiting).</summary>
    public static IEnumerable<PlacedSave> Here()
    {
        string tag = WorldTag, area = AreaNow;
        if (tag == "guest") { foreach (var r in _guest) if (r.Area == area) yield return r; yield break; }
        if (tag != "") yield break;
        foreach (var r in Game.D.Placed ??= new()) if (r != null && r.World == "" && r.Area == area) yield return r;
    }
    static List<PlacedSave> Own => Game.D.Placed ??= new();
    public static string NewId() => Guid.NewGuid().ToString("N")[..12];
    public static string Me => BlockUse.Me;

    // ---------------------------------------------------------------- what a record is
    public static string NameOf(PlacedSave r) => r.Kind switch
    {
        "pl" => Def(r.Pl)?.Name ?? GatherDb.Mat(r.Mat).Name,
        "item" => r.Item?.Name ?? "Item",
        _ => (r.N > 1 ? r.N + " " : "") + GatherDb.Mat(r.Mat).Name,
    };
    public static Color ColOf(PlacedSave r) => r.Kind == "item" && r.Item != null ? r.Item.Color : r.Kind == "pl" ? Def(r.Pl)?.Col ?? Colors.White : GatherDb.Mat(r.Mat).Col;
    public static string ChestKey(PlacedSave r) => "placed:" + r.Id;

    // ---------------------------------------------------------------- the world objects
    static readonly Dictionary<string, PlacedNode> _live = new();
    static float _streamT, _settleT; static string _sig = "";
    public static IEnumerable<PlacedNode> Live => _live.Values.Where(n => GodotObject.IsInstanceValid(n) && !n.Gone);
    /// <summary>The placed thing Interact is on (aimed at, else the nearest at the hero's feet); null = none.</summary>
    public static PlacedNode? Focus;

    /// <summary>Every physics frame (ItemPlace.Tick): stream the records near the hero in and out, keep things on their floor, pick the focus, hits and the Interact hold.</summary>
    public static void Tick(Player p, float dt, bool captured)
    {
        if (Game.Root == null || !GodotObject.IsInstanceValid(Game.Root)) return;
        Load();
        string sig = WorldTag + "|" + AreaNow;
        if (sig != _sig) { _sig = sig; DespawnAll(); _streamT = 0; }
        _streamT -= dt; if (_streamT <= 0) { _streamT = .5f; Stream(p.GlobalPosition); }
        _settleT -= dt; if (_settleT <= 0) { _settleT = 1f; Settle(p.GlobalPosition); }
        FocusTick(p, captured);
        HitTick(p, dt);
        PressTick(p, dt);
    }
    static void DespawnAll() { foreach (var n in _live.Values) if (GodotObject.IsInstanceValid(n)) n.QueueFree(); _live.Clear(); Focus = null; }
    static void Stream(Vector3 hero)
    {
        float r = F("streamRadius", 140f), r2 = r * r, out2 = (r + 20) * (r + 20);
        var want = new HashSet<string>(); int made = 0;
        foreach (var rec in Here())
        {
            var at = new Vector3(rec.X, rec.Y, rec.Z); float d2 = new Vector2(at.X - hero.X, at.Z - hero.Z).LengthSquared();
            if (d2 > (_live.ContainsKey(rec.Id) ? out2 : r2)) continue;
            want.Add(rec.Id);
            if (_live.TryGetValue(rec.Id, out var have) && GodotObject.IsInstanceValid(have) && have.R == rec) continue;
            if (made++ > 40) continue;   // a big batch over a few ticks
            Spawn(rec);
        }
        foreach (var k in _live.Keys.ToList()) if (!want.Contains(k)) { if (GodotObject.IsInstanceValid(_live[k])) _live[k].QueueFree(); _live.Remove(k); }
    }
    public static PlacedNode? Spawn(PlacedSave rec)
    {
        if (Game.Root == null || !GodotObject.IsInstanceValid(Game.Root)) return null;
        if (_live.TryGetValue(rec.Id, out var old) && GodotObject.IsInstanceValid(old)) old.QueueFree();
        var n = new PlacedNode { R = rec, Def = rec.Kind == "pl" ? Def(rec.Pl) : null, Name = "Placed_" + rec.Id };
        Game.Root.AddChild(n); n.GlobalPosition = new Vector3(rec.X, rec.Y, rec.Z); n.Rotation = new Vector3(0, rec.Yaw, 0);
        _live[rec.Id] = n; return n;
    }
    static void Despawn(string id) { if (_live.Remove(id, out var n) && GodotObject.IsInstanceValid(n)) { n.Gone = true; n.QueueFree(); } if (Focus != null && Focus.R.Id == id) Focus = null; }

    /// <summary>A floor dug out from under a placed thing (block world): it drops to the floor below. Only where the cell under it is loaded air.</summary>
    static void Settle(Vector3 hero)
    {
        if (!BlockWorld.Enabled || BlockWorld.I?.Area == null) return;
        foreach (var n in Live.ToList())
        {
            if (n.R.Wall || n.Age < 5f || n.GlobalPosition.DistanceSquaredTo(hero) > 50f * 50f) continue;
            var at = n.GlobalPosition; byte under = BlockWorld.At(at + Vector3.Down * .08f);
            if (under != 0) continue;   // a block (or not loaded: 255) still holds it up
            if (RestsOnPlaced(n, at)) continue;   // a candle on a table, a mug on a crate
            var q = PhysicsRayQueryParameters3D.Create(at + Vector3.Up * .25f, at + Vector3.Down * 30f, 1u | 2u); q.Exclude = new Godot.Collections.Array<Rid> { n.GetRid() };
            if (Player.Instance is { } pl) q.Exclude.Add(pl.GetRid());
            var hit = n.GetWorld3D().DirectSpaceState.IntersectRay(q); if (hit.Count == 0) continue;
            float y = ((Vector3)hit["position"]).Y; if (y > at.Y - .06f) continue;
            n.GlobalPosition = new Vector3(at.X, y, at.Z); n.R.Y = y;
        }
    }

    /// <summary>Whether a placed thing stands on the top of another one (a candle on a table: that one holds it up, body or not).</summary>
    static bool RestsOnPlaced(PlacedNode n, Vector3 at)
    {
        foreach (var o in _live.Values)
        {
            if (o == n || !GodotObject.IsInstanceValid(o) || o.Gone) continue;
            var b = o.WorldBox; if (Mathf.Abs(b.End.Y - at.Y) > .06f) continue;
            if (at.X >= b.Position.X - .01f && at.X <= b.End.X + .01f && at.Z >= b.Position.Z - .01f && at.Z <= b.End.Z + .01f) return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- focus, hits, Interact
    static void FocusTick(Player p, bool captured)
    {
        Focus = null; if (!captured || p.Dead) return;
        float reach = F("pickReach", 3.4f); var eye = p.GlobalPosition + Vector3.Up * 1.5f; PlacedNode? best = null; float bt = float.MaxValue;
        if (BlockAim.Ray(p.GetViewport()) is { } ray)
            foreach (var n in Live)
            {
                var box = n.WorldBox.Grow(n.Def?.Small == true ? .02f : .08f);   // small things sit close together: aim at the one under the reticle
                if (RayBox(ray.o, ray.d, box) is not float tb) continue; var h = ray.o + ray.d * tb;
                if (h.DistanceTo(eye) > reach + .3f || (h - eye).Dot(ray.d) < -1f) continue;
                float t = (h - ray.o).Length(); if (t < bt) { bt = t; best = n; }
            }
        if (best == null)
        {   // nothing under the reticle: the nearest small thing at the hero's feet
            float bd = 1.7f;
            foreach (var n in Live) { float d = n.GlobalPosition.DistanceTo(p.GlobalPosition); if (d < bd) { bd = d; best = n; } }
        }
        Focus = best;
    }
    /// <summary>Where a ray (origin, unit direction) enters a box: the distance along it, or null (slab test).</summary>
    internal static float? RayBox(Vector3 o, Vector3 d, Aabb b)
    {
        float t0 = 0, t1 = float.MaxValue; var lo = b.Position; var hi = b.End;
        for (int i = 0; i < 3; i++)
        {
            float oi = o[i], di = d[i];
            if (Mathf.Abs(di) < 1e-6f) { if (oi < lo[i] || oi > hi[i]) return null; continue; }
            float a = (lo[i] - oi) / di, c = (hi[i] - oi) / di; if (a > c) (a, c) = (c, a);
            t0 = Mathf.Max(t0, a); t1 = Mathf.Min(t1, c); if (t0 > t1) return null;
        }
        return t0;
    }
    // swings that hit placed things (the same rule as breakable props: Breakables.SwingTick)
    static bool _wasAtk; static string _clip = ""; static float _swingT; static readonly HashSet<PlacedNode> _swingHit = new();
    static void HitTick(Player p, float dt)
    {
        bool atk = p.Attacking && !p.Dead; string clip = p.AvClip;
        if (atk && (!_wasAtk || clip != _clip)) { _swingT = 0; _swingHit.Clear(); }
        _wasAtk = atk; _clip = clip;
        if (!atk || Weapons.Get(Game.D.WType()).Ranged) return;
        _swingT += dt; float delay = F("hitDelay", .1f); if (_swingT < delay || _swingT > delay + F("hitWindow", .4f)) return;
        var hp = p.GlobalPosition; var f = p.Facing(); float reach = F("hitReach", 2.8f), cone = F("hitCone", .3f);
        foreach (var n in Live.ToList())
        {
            if (_swingHit.Contains(n)) continue; int need = n.Def?.Hits ?? (int)F("itemHits", 1); if (need <= 0) continue;
            if (n.Def?.Small == true && Focus != n) continue;   // a swing knocks loose only the small thing aimed at, not the whole table top
            var d = n.GlobalPosition - hp; float dy = d.Y; d.Y = 0; float r = Mathf.Max(n.Local.Size.X, n.Local.Size.Z) * .5f;
            if (d.Length() - r > reach || dy < -1.6f || dy > 1.8f) continue;
            if (d.Length() > .3f && d.Normalized().Dot(f) < cone) continue;
            _swingHit.Add(n); n.Hits++; n.Wobble(); Sfx.Play("wood_hit", .7f, 1f + GD.Randf() * .2f);
            Fx.Burst(n.GlobalPosition + Vector3.Up * Mathf.Min(1f, n.Local.Size.Y * .6f), ColOf(n.R).Darkened(.2f), 5, 2.2f, .3f, .05f, -8f);
            if (n.Hits >= need) { n.Hits = 0; Take(n); }
        }
    }
    static PlacedNode? _press; static float _pressT;
    /// <summary>Interact on a placed thing (PlacedNode.Interact): plain things come back at once; stations, chests and beds wait to see a tap (use) or a hold (pick up).</summary>
    public static void Press(PlacedNode n)
    {
        if (n.Def is { Station.Length: > 0 }) { _press = n; _pressT = 0; return; }
        Take(n);
    }
    static void PressTick(Player p, float dt)
    {
        if (_press == null) return;
        if (!GodotObject.IsInstanceValid(_press) || _press.Gone || p.Dead) { _press = null; return; }
        if (Input.IsActionPressed(Inputs.Use))
        {
            _pressT += dt; p.Prompt = $"Picking up the {_press.Def?.Name ?? "thing"}... {Mathf.RoundToInt(Mathf.Clamp(_pressT / F("useHold", .45f), 0, 1) * 100)}%";
            if (_pressT >= F("useHold", .45f)) { var n = _press; _press = null; Take(n); }
            return;
        }
        var u = _press; _press = null; Use(u);
    }
    public static string PromptFor(PlacedNode n)
    {
        var d = n.Def; string name = NameOf(n.R);
        if (d == null || d.Station == "") return "Pick up " + name;
        string use = d.Station switch { "table" or "smith" or "alchemy" or "forge" or "jeweler" => "Use the " + d.Name, "cook" => "Cook", "chest" => "Open the " + d.Name, "stash" => "Open home storage", "party" => "Open the party chest", "builder" => "Open the Builder's Box", "bed" => "Sleep", _ => "Use" };
        return $"{use}   (hold: pick it up)";
    }
    /// <summary>A tap of Interact on a station, chest or bed.</summary>
    static void Use(PlacedNode n)
    {
        var d = n.Def; if (d == null) return; var r = n.R; bool mine = r.Owner == "" || r.Owner == Me || !Net.IsClient;
        switch (d.Station)
        {
            case "table": case "smith": case "alchemy": case "jeweler": Ui.I?.OpenStation(d.Station); break;
            case "forge":
                if (!mine) { Ui.Note($"{r.Owner}'s forge: only they can use it", new Color(1f, .6f, .5f)); return; }
                Ui.I?.OpenForge(ChestKey(r)); break;
            case "cook": Ui.I?.OpenCooking(); break;
            case "builder": Sfx.Play("chest_open", .8f); Ui.I?.OpenBuilderBox(); break;
            case "chest":
                if (!mine) { Sfx.Play("lock", .6f, .7f); Ui.Note($"{r.Owner}'s chest: only they can open it", new Color(1f, .6f, .5f)); return; }
                Sfx.Play("chest_open", .8f); Ui.I?.OpenChest(ChestKey(r), d.Name, d.Capacity); break;
            case "stash": Sfx.Play("chest_open", .8f); Ui.I?.OpenStash(); break;
            case "party": Sfx.Play("chest_open", .8f); if (Net.I != null && Net.Active) Net.I.OpenChest(); else Ui.I?.OpenPartyChest(); break;
            case "bed":
                if (World.Clock < _bedNext) { Ui.Note("You have only just slept", new Color(.8f, .85f, 1f)); return; }
                // the hero's own bed out in the overworld becomes the respawn point (a friend's world or a dungeon's bed does not)
                if (WorldTag == "" && r.Area == "overworld" && mine) Respawner.SetBed(r.Id, n.GlobalPosition);
                else Ui.Note("You can rest here, but you will not wake here", new Color(.8f, .85f, 1f));
                _bedNext = World.Clock + 5f; Threat.Sleep(); break;
        }
    }
    static float _bedNext;

    // ---------------------------------------------------------------- taking back
    /// <summary>Why this hero may not take it back (null = may): someone else's in a friend's world, a full pack, a chest with things in it.</summary>
    public static string? CannotTake(PlacedSave r)
    {
        if (Net.IsClient && r.Owner != "" && r.Owner != Me) return $"Placed by {r.Owner}: only they or the host can take it";
        if (r.Kind == "item" && Game.D.Inv.Count >= 28) return "Pack is full";
        if (r.Kind == "pl" && Def(r.Pl)?.Station == "chest" && Game.D.Chests != null && Game.D.Chests.TryGetValue(ChestKey(r), out var l) && l.Count > 0) return "Empty the chest first";
        return null;
    }
    public static void Take(PlacedNode n)
    {
        var r = n.R; if (n.Gone) return;
        if (CannotTake(r) is { } why) { Ui.Note(why, new Color(1f, .6f, .5f)); Sfx.UiError(); return; }
        if (Net.IsClient)
        {   // the host decides; it sends the record back (R_PlacedGive) and tells everyone it is gone
            if (Game.Online) return;
            n.Gone = true; n.Visible = false; Net.I!.PlacedTakeAsk(r.Id); return;
        }
        if (!Own.Remove(r)) return;
        Despawn(r.Id); GiveBack(r, n.GlobalPosition);
        if (Net.IsHost) Net.I!.PlacedGoneBroadcast(r.Id);
    }
    /// <summary>The record's contents back into the pack (and a forge's furnace contents), with the pickup sound and puff.</summary>
    public static void GiveBack(PlacedSave r, Vector3 at)
    {
        var d = Game.D;
        if (r.Kind == "item" && r.Item != null)
        {
            if (d.Inv.Count < 28) d.Inv.Add(r.Item); else Loot.Drop(at, item: r.Item, hold: false);   // (a full pack: it lies there as loot)
            Ui.Note("Picked up " + r.Item.Name, r.Item.Color);
        }
        else if (r.Mat != "" && r.N > 0) GatherDb.Give(r.Mat, r.N, at);
        if (r.Kind == "pl" && Def(r.Pl)?.Station == "forge") Stations.ForgeGone(ChestKey(r), at);
        if (r.Kind == "pl" && Def(r.Pl)?.Station == "chest") Game.D.Chests?.Remove(ChestKey(r));
        Sfx.Play("pickup"); Fx.Burst(at + Vector3.Up * .3f, ColOf(r), 8, 2f, .35f, .06f, -6f); Game.Notify();
    }

    // ---------------------------------------------------------------- putting down
    /// <summary>A new record goes into the world: kept here (own world, hosting) or sent to the host (visiting). The pack was already paid.</summary>
    public static void Add(PlacedSave r)
    {
        r.V = Ver; r.Owner = Me; if (r.Id == "") r.Id = NewId();
        if (Net.IsClient) { r.World = "guest"; Net.I!.PlacedUp(Net.ToJson(r)); return; }
        r.World = ""; Own.Add(r); Spawn(r);
        if (Net.IsHost) Net.I!.PlacedBroadcast(Net.ToJson(r));
    }
    /// <summary>How many things stand in this area of this world (the maxPerArea cap).</summary>
    public static int CountHere() => Here().Count();

    // ---------------------------------------------------------------- stations among the placed things
    /// <summary>Stations.Near: a placed station of this kind within range (metres) of the hero.</summary>
    public static bool StationNear(string station, float range)
    {
        if (Player.Instance is not { } pl) return false; Load(); var p = pl.GlobalPosition + Vector3.Up;
        foreach (var r in Here())
        {
            if (r.Kind != "pl" || Def(r.Pl) is not { } d || d.Station != station) continue;
            if (new Vector3(r.X, r.Y + .5f, r.Z).DistanceTo(p) <= range + .8f) return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- multiplayer (NetPlaced.cs)
    /// <summary>Host: everything placed in its world, for a friend who joins.</summary>
    public static string SyncJson() => Net.ToJson(Own.Where(r => r != null && r.World == "").ToList());
    /// <summary>Host: a friend's placed thing. Null = taken in (rec is what everyone gets), else why not.</summary>
    public static string? HostAccept(string json, string owner, out PlacedSave? rec)
    {
        rec = null; var r = Net.FromJson<PlacedSave>(json); if (r == null) return "That could not be placed";
        if (r.Area.StartsWith("dun:") || r.Area is "dungeon" or "arena") return "Nothing can be set down here";
        if (TownZones.Deny(Blocks.Cell(r.X), Blocks.Cell(r.Z)) is { } town) return town;
        if (Own.Count(x => x != null && x.World == "" && x.Area == r.Area) >= (int)F("maxPerArea", 800)) return "Too many things are set down here already";
        if (Own.Any(x => x.Id == r.Id)) r.Id = NewId();
        r.World = ""; r.Owner = owner; r.V = Ver; Own.Add(r);
        if (WorldTag == "" && AreaNow == r.Area) Spawn(r);
        rec = r; return null;
    }
    /// <summary>Host: a friend takes a placed thing back. The record (to give them), or null and why not.</summary>
    public static PlacedSave? HostTake(string id, string who, out string why)
    {
        why = ""; var r = Own.FirstOrDefault(x => x != null && x.Id == id && x.World == "");
        if (r == null) { why = "It is gone already"; return null; }
        if (r.Owner != "" && r.Owner != who && r.Owner != Me) { why = $"Placed by {r.Owner}: only they or the host can take it"; return null; }
        Own.Remove(r); Despawn(r.Id); return r;
    }
    /// <summary>Visiting: the host's whole list.</summary>
    public static void RemoteSync(string json)
    {
        var l = Net.FromJson<List<PlacedSave>>(json) ?? new(); _guest.Clear();
        foreach (var r in l) if (r != null) { r.World = "guest"; _guest.Add(r); }
        _sig = ""; Game.Notify();
    }
    public static void RemoteAdd(string json)
    {
        var r = Net.FromJson<PlacedSave>(json); if (r == null) return; r.World = "guest";
        _guest.RemoveAll(x => x.Id == r.Id); _guest.Add(r);
        if (WorldTag == "guest" && AreaNow == r.Area) Spawn(r);
    }
    public static void RemoteGone(string id) { _guest.RemoveAll(x => x.Id == id); Despawn(id); }
    /// <summary>Visiting: the host refused what we set down; it comes back to the pack.</summary>
    public static void RemoteRefused(string json, string why)
    {
        if (Net.FromJson<PlacedSave>(json) is { } r) GiveBack(r, Player.Instance?.GlobalPosition ?? Vector3.Zero);
        if (why != "") Ui.Note(why, new Color(1f, .6f, .5f));
    }
    /// <summary>Visiting: the host let us take it back.</summary>
    public static void RemoteGiven(string json)
    {
        if (Net.FromJson<PlacedSave>(json) is not { } r) return;
        var at = _live.TryGetValue(r.Id, out var n) && GodotObject.IsInstanceValid(n) ? n.GlobalPosition : Player.Instance?.GlobalPosition ?? Vector3.Zero;
        RemoteGone(r.Id); GiveBack(r, at);
    }
    public static void RemoteTakeRefused(string id, string why)
    {
        if (_live.TryGetValue(id, out var n) && GodotObject.IsInstanceValid(n)) { n.Gone = false; n.Visible = true; }
        if (why != "") Ui.Note(why, new Color(1f, .6f, .5f));
    }

    // ---------------------------------------------------------------- looks (shared by the placed node and the ghost)
    /// <summary>
    /// The model of a record: a Node3D whose origin is the bottom centre (floor things) or the middle of the back (wall things), front +Z.
    /// Lights and flames only when not a ghost. Local = its bounds in that space.
    /// </summary>
    public static Node3D Look(PlacedSave r, bool ghost, out Aabb local)
    {
        Load(); var root = new Node3D { Name = "Look" }; var inner = new Node3D { Name = "Inner" }; root.AddChild(inner);
        var d = r.Kind == "pl" ? Def(r.Pl) : null; var k = Vector3.One;
        if (d != null)
        {
            foreach (var p in d.Parts) AddModel(inner, p.M, p.At, p.Yaw, p.Tilt, p.H, p.S);
            foreach (var b in d.Boxes)
                inner.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = b.Size }, Position = b.At + Vector3.Up * b.Size.Y * .5f, MaterialOverride = new StandardMaterial3D { AlbedoColor = b.Col, Roughness = .95f }, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
            if (inner.GetChildCount() == 0) AddCrate(inner, .6f);
            if (Mathf.Abs(d.WallYaw) > .01f) inner.RotationDegrees = new Vector3(0, d.WallYaw, 0);
            // 2026-12-05: measured and scaled to its footprint in blocks (fp), so every model matches the block grid and the hero
            if (Bounds(inner, inner.Transform) is { } raw) { k = FitK(d, raw.Size); inner.Scale = k; }
        }
        else if (r.Kind == "item" && r.Item != null) ItemLook(inner, r.Item);
        else MatLook(inner, r.Mat);
        // origin: bottom centre (floor) or back centre middle (wall)
        var bb = Bounds(inner, inner.Transform) ?? new Aabb(new Vector3(-.2f, 0, -.2f), new Vector3(.4f, .4f, .4f)); var c = bb.GetCenter();
        var off = r.Wall ? new Vector3(-c.X, -c.Y, -bb.Position.Z) : new Vector3(-c.X, -bb.Position.Y, -c.Z);
        inner.Position += off; local = new Aabb(bb.Position + off, bb.Size);
        if (!ghost && d != null)
        {
            float ks = (k.X + k.Y + k.Z) / 3f;   // flames and lights move and grow with the fit
            if (d.Fire is { } fp) root.AddChild(new Torch { Position = fp * k, Size = d.FireSize * ks, Light = d.Light == null, Range = 8f, Energy = 1.2f });
            if (d.Light is { } li) root.AddChild(new OmniLight3D { LightColor = li.col, OmniRange = li.range, LightEnergy = li.energy, Position = li.at * k, ShadowEnabled = false, DistanceFadeEnabled = true, DistanceFadeBegin = 50f, DistanceFadeLength = 12f });
        }
        return root;
    }
    /// <summary>
    /// The scale that fits a model of this authored size into its footprint (data/placeables.json fp): uniform, the largest that fits inside
    /// w x d x h (free sides ignored); "stretch" fills w and d exactly (and h when given, else keeps the height). Times the item's "scale".
    /// </summary>
    public static Vector3 FitK(PlDef d, Vector3 size)
    {
        if (!d.HasFp) return Vector3.One * d.Scale;
        var t = d.FootM;
        float rx = t.X > 0 && size.X > .001f ? t.X / size.X : 0, ry = t.Y > 0 && size.Y > .001f ? t.Y / size.Y : 0, rz = t.Z > 0 && size.Z > .001f ? t.Z / size.Z : 0;
        if (d.Fit == "stretch")
        {
            float u = rx > 0 && rz > 0 ? Mathf.Min(rx, rz) : rx > 0 ? rx : rz > 0 ? rz : 1f;
            return new Vector3(rx > 0 ? rx : u, ry > 0 ? ry : 1f, rz > 0 ? rz : u) * d.Scale;
        }
        float k = float.MaxValue; foreach (var x in new[] { rx, ry, rz }) if (x > 0) k = Mathf.Min(k, x);
        return Vector3.One * (k == float.MaxValue ? 1f : k) * d.Scale;
    }
    /// <summary>
    /// The space a record takes (its own space, origin as Look): the footprint cells for placeables with fp (w x d blocks, as tall as the
    /// model; wall things: w x h on the wall), else the model's bounds. Placing checks overlaps with it; blocks may not go into it.
    /// </summary>
    public static Aabb FootOf(PlacedSave r, Aabb local)
    {
        var d = r.Kind == "pl" ? Def(r.Pl) : null;
        if (d == null || !d.HasFp) return local;
        var f = d.FootM; float w = f.X > 0 ? f.X : local.Size.X;
        if (r.Wall)
        {
            float hh = f.Y > 0 ? Mathf.Max(f.Y, local.Size.Y) : local.Size.Y;
            return new Aabb(new Vector3(-w / 2, -hh / 2, 0), new Vector3(w, hh, Mathf.Max(.05f, local.Size.Z)));
        }
        float dd = f.Z > 0 ? f.Z : local.Size.Z;
        return new Aabb(new Vector3(-w / 2, 0, -dd / 2), new Vector3(w, Mathf.Max(.03f, local.Size.Y), dd));
    }
    /// <summary>Flat things (rugs, carpets) lie under the rest: they only clash with each other.</summary>
    public static bool IsFlat(Aabb foot) => foot.Size.Y < .06f;

    /// <summary>Why a block may not go into cell b (null = it may): something set down takes that space (not rugs).</summary>
    public static string? InCell(Vector3I b)
    {
        var cell = new Aabb(new Vector3(b.X, b.Y, b.Z) * Blocks.Size, Vector3.One * Blocks.Size).Grow(-.02f);
        foreach (var n in Live) { var f = n.WorldFoot; if (!IsFlat(f) && f.Intersects(cell)) return (n.Def?.Name ?? NameOf(n.R)) + " is in the way"; }
        return null;
    }
    /// <summary>Whether a solid block (not a fluid) is anywhere inside this world box (every cell it touches; loaded cells only).</summary>
    public static bool BlockIn(Aabb box)
    {
        if (!BlockWorld.Enabled || BlockWorld.I?.Area == null) return false;
        int x0 = Blocks.Cell(box.Position.X), x1 = Blocks.Cell(box.End.X), y0 = Blocks.Cell(box.Position.Y), y1 = Blocks.Cell(box.End.Y), z0 = Blocks.Cell(box.Position.Z), z1 = Blocks.Cell(box.End.Z);
        if ((x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > 4000) return false;
        for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
        {
            byte b = BlockWorld.At(Blocks.Centre(x, y, z)); if (b != 0 && b != 255 && !Blocks.Def(b).IsFluid) return true;
        }
        return false;
    }
    /// <summary>The placed thing under the camera ray within dist metres of the ray origin (and its distance), or null.</summary>
    public static (PlacedNode n, float t)? RayPick(Vector3 o, Vector3 d, float dist)
    {
        PlacedNode? best = null; float bt = dist;
        foreach (var n in Live) if (RayBox(o, d, n.WorldBox.Grow(n.Def?.Small == true ? .015f : .03f)) is float t && t < bt) { bt = t; best = n; }
        return best == null ? null : (best, bt);
    }
    /// <summary>An env model scaled to h metres tall (or by s), its bottom centre at `at`, turned yaw degrees (and tilted).</summary>
    public static bool AddModel(Node3D parent, string model, Vector3 at, float yawDeg, Vector2 tiltDeg, float h, float s, float? longest = null)
    {
        if (model == "" || Kit.Get(model) is not { } kp || kp.Box.Size.Length() < .0001f) return false;
        float sc = longest is float L ? L / Mathf.Max(.001f, Mathf.Max(kp.Box.Size.X, Mathf.Max(kp.Box.Size.Y, kp.Box.Size.Z))) : h > 0 ? h / Mathf.Max(.001f, kp.Box.Size.Y) : s;
        var c = kp.Box.GetCenter();
        var t = new Transform3D(Basis.Identity.Scaled(Vector3.One * sc), new Vector3(-c.X * sc, -kp.Box.Position.Y * sc, -c.Z * sc)) * kp.Xf;
        var pivot = new Node3D { Position = at, RotationDegrees = new Vector3(tiltDeg.X, yawDeg, tiltDeg.Y) }; parent.AddChild(pivot);
        pivot.AddChild(new MeshInstance3D { Mesh = kp.Mesh, Transform = t });
        return true;
    }
    static void AddCrate(Node3D parent, float size)
    {
        var m = new StandardMaterial3D { AlbedoColor = new Color(.45f, .32f, .2f), Roughness = .9f }; Gfx.Tex(m, "planks", 1f);
        parent.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = Vector3.One * size }, MaterialOverride = m, Position = Vector3.Up * size * .5f });
    }
    static (string model, float size) LookOf(string key, string defModel, float defSize)
    {
        if (Root.TryGetProperty("itemLook", out var il) && il.TryGetProperty(key, out var e) && e.ValueKind == JsonValueKind.Array && e.GetArrayLength() >= 2)
            return (e[0].GetString() ?? "", e[1].GetSingle());
        return (defModel, defSize);
    }
    static void ItemLook(Node3D inner, Item it)
    {
        bool lie = !(Root.TryGetProperty("itemLook", out var il) && il.TryGetProperty("weaponLie", out var wl) && wl.ValueKind == JsonValueKind.False);
        if (it.Slot == "weapon")
        {
            // its own model: the KayKit stand-in (blade along +Y from the grip) or the kit model, laid on its side
            string kit = Weapons.KitModelFor(it.Wt ?? "sword", it).Model; Node3D? w = kit != "" ? KayKitWeapons.Make(kit) : null;
            if (w == null && kit != "" && Kit.Get("kit/weapons/" + kit) is { } kp) { w = new Node3D(); w.AddChild(new MeshInstance3D { Mesh = kp.Mesh, Transform = kp.Xf }); }
            if (w != null)
            {
                w.Scale = Vector3.One * Mathf.Clamp(it.Size, .5f, 2f);
                var hold = new Node3D { RotationDegrees = lie ? new Vector3(0, 0, -90) : Vector3.Zero }; hold.AddChild(w); inner.AddChild(hold); return;
            }
        }
        if (it.Slot == "shield")
        {
            string path = KayKitWeapons.ShieldPath(it.Name, "");
            string m = path.StartsWith("res://assets/models/env/") && path.EndsWith(".gltf") ? path["res://assets/models/env/".Length..^".gltf".Length] : "";
            var (dm, ds) = LookOf("shield", "kk_adv/shield_round", .6f);
            var hold = new Node3D { RotationDegrees = lie ? new Vector3(-90, 0, 0) : Vector3.Zero }; inner.AddChild(hold);
            if (AddModel(hold, m != "" ? m : dm, Vector3.Zero, 0, Vector2.Zero, 0, 1, ds)) return;
            hold.QueueFree();
        }
        var (mod, size) = LookOf(it.Slot, "", .4f);
        if (!AddModel(inner, mod, Vector3.Zero, 0, Vector2.Zero, 0, 1, size))
        {
            var (fm, fs) = LookOf("fallback", "kk_dungeon/box_small", .4f);
            if (!AddModel(inner, fm, Vector3.Zero, 0, Vector2.Zero, 0, 1, fs)) AddCrate(inner, .35f);
        }
    }
    static void MatLook(Node3D inner, string mat)
    {
        if (GatherDb.DropModel(mat) is { Length: > 0 } dm)
        {
            var (_, ms) = LookOf("material", "", .42f);
            if (AddModel(inner, dm, Vector3.Zero, 0, Vector2.Zero, 0, 1, ms)) return;
        }
        if (mat.StartsWith("blk_") && Blocks.Exists(mat[4..]))
        {
            var (_, bs) = LookOf("block", "", .36f); var def = Blocks.Def(Blocks.Id(mat[4..]));
            inner.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = Vector3.One * bs }, Position = Vector3.Up * bs * .5f, MaterialOverride = Blocks.Material(def, Blocks.Face.Side) ?? new StandardMaterial3D { AlbedoColor = Blocks.Tint(def) } });
            return;
        }
        string kind = mat.StartsWith("pot_") ? "potion" : mat.StartsWith("food_") ? "food" : mat.StartsWith("fish_") ? "fish" : "material";
        var (m, s) = LookOf(kind, "kk_made/bag", .42f);
        if (!AddModel(inner, m, Vector3.Zero, 0, Vector2.Zero, 0, 1, s)) AddCrate(inner, .3f);
    }
    /// <summary>The bounds of every mesh under n (n's own transform excluded), in n's space.</summary>
    public static Aabb? Bounds(Node3D n, Transform3D xf)
    {
        Aabb? r = null;
        foreach (var ch in n.GetChildren())
        {
            if (ch is not Node3D c) continue; var t = xf * c.Transform;
            if (c is MeshInstance3D mi && mi.Mesh != null) { var b = t * mi.Mesh.GetAabb(); r = r is { } a ? a.Merge(b) : b; }
            if (Bounds(c, t) is { } sub) r = r is { } a2 ? a2.Merge(sub) : sub;
        }
        return r;
    }
    /// <summary>Every mesh under n drawn with one material (the ghost).</summary>
    public static void Tint(Node n, Material m)
    {
        foreach (var ch in n.GetChildren())
        {
            if (ch is MeshInstance3D mi) { mi.MaterialOverride = m; mi.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off; }
            Tint(ch, m);
        }
    }
}

/// <summary>A placed thing in the world: its model, a box body if solid (layer 2, like breakable props), Interact to take it back or use it.</summary>
public partial class PlacedNode : StaticBody3D, IInteractable
{
    public PlacedSave R = null!; public PlDef? Def; public Aabb Local; public int Hits; public bool Gone; public float Age;
    Node3D? _look; float _wob, _t;
    public string Prompt => PlacedItems.PromptFor(this);
    public bool CanInteract => !Gone && PlacedItems.Focus == this && !ItemPlace.Busy;
    public void Interact() => PlacedItems.Press(this);
    /// <summary>The bounds in the world (for aiming at it and for overlaps).</summary>
    public Aabb WorldBox => GlobalTransform * Local;
    /// <summary>The space it takes on the block grid (PlacedItems.FootOf): its footprint cells, as tall as the model.</summary>
    public Aabb Foot;
    public Aabb WorldFoot => GlobalTransform * Foot;

    public override void _Ready()
    {
        AddToGroup("interact"); AddToGroup("placed");
        _look = PlacedItems.Look(R, false, out Local); AddChild(_look); Foot = PlacedItems.FootOf(R, Local);
        bool solid = Def?.Solid ?? false;
        CollisionLayer = solid ? 2u : 0u; CollisionMask = 0;
        if (solid) AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(Mathf.Max(.1f, Local.Size.X), Mathf.Max(.1f, Local.Size.Y), Mathf.Max(.1f, Local.Size.Z)) }, Position = Local.GetCenter() });
        if (Local.Size.Y < 1.2f) foreach (var mi in FindChildren("*", "MeshInstance3D", true, false)) if (mi is MeshInstance3D m) m.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
    }
    public void Wobble() { _wob = .35f; }
    public override void _Process(double delta)
    {
        using var _prof = Prof.Scope(Prof.Placed);   // frame profiler (Prof.cs)
        float dt = (float)delta; Age += dt; _t += dt;
        if (_look == null) return;
        if (_wob > 0) { _wob -= dt; float k = Mathf.Max(0, _wob / .35f); _look.Rotation = new Vector3(Mathf.Sin(_t * 40f) * .07f * k, 0, Mathf.Cos(_t * 37f) * .05f * k); if (_wob <= 0) _look.Rotation = Vector3.Zero; }
    }
}
