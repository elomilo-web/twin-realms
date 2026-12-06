using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// Holding something from the pack and setting it down (data/placeables.json; the world side is PlacedItems.cs). Started from the pack:
/// a placeable (furniture "pl_*", a station or chest block item) by clicking it under Materials, anything else with "Hold to place" on.
/// While holding: a ghost where it would go (snapped to the grid; Sprint held = free), green or red with the reason, Attack sets it down,
/// Heavy attack puts it away, Rotate block / Shift realm / the mouse wheel turn it. Build mode is put away while holding and comes back
/// after. Other systems may start it too (the hotbar): Hold(mat), HoldItem(item), Stop(), Busy.
/// 2026-12-05: furniture snaps to the block grid (Blocks.Size) by its footprint (data/placeables.json fp; a frame shows the cells it takes), small
/// things to a 4 x 4 sub-grid on any block or furniture top (the nudge keys move them a quarter block). Build mode holds the furniture of
/// the chosen build hotbar slot without leaving build mode (BarHold: Heavy sets it down, Attack still digs, the rotate key turns it) and
/// takes it from the pack or the Builder's Box (BuilderBox.cs).
/// </summary>
public static class ItemPlace
{
    sealed class Held { public string Mat = ""; public Item? Item; public PlDef? Def; public int N = 1; public bool Bar; }
    static Held? _h; static bool _wasBuild; static ulong _busyFrame, _startMs;
    static float _rotDeg, _baseDeg; static string? _why; static Vector3 _at; static bool _wall, _show; static float _yaw;
    static Node3D? _ghost; static Aabb _gLocal, _gFoot; static string _gKey = ""; static StandardMaterial3D? _gMat; static BlockFrame? _gFrame;
    static PlaceHud? _hud;
    static Vector2I _nudge; static Vector3I _nudgeCell;

    /// <summary>True while something is held (and for the frame after it is set down, so that click is not also a swing). Not for the build
    /// hotbar's furniture (build mode itself owns the buttons then).</summary>
    public static bool Busy => (_h != null && !_h.Bar) || Engine.GetPhysicsFrames() <= _busyFrame + 1;
    /// <summary>Build mode is holding the chosen hotbar slot's furniture.</summary>
    public static bool BarHolding => _h?.Bar == true;
    /// <summary>Build mode: why the hotbar furniture cannot go where it is aimed (null = it can, or nothing held).</summary>
    public static string? BarWhy => _h?.Bar == true ? (_show ? _why : "Point at a floor, wall or table top within reach") : null;
    public static string HeldName => _h == null ? "" : _h.Item?.Name ?? (_h.Def?.Name ?? GatherDb.Mat(_h.Mat).Name);

    /// <summary>Build mode (PlayerBlocks): hold the furniture of the chosen hotbar slot until another slot is chosen. Cheap every frame.</summary>
    public static void BarHold(string mat)
    {
        if (_h != null && (!_h.Bar || _h.Mat == mat)) return;   // already held (or something picked from the pack wins)
        var p = Player.Instance; if (p == null || p.Dead || p.Mounted || Game.Online) return;
        if (_h != null) HideGhost();
        _h = new Held { Mat = mat, Def = PlacedItems.ForItem(mat), N = 1, Bar = true };
        _rotDeg = 0; _baseDeg = Mathf.RadToDeg(p.Rig?.Yaw ?? 0f); _startMs = Time.GetTicksMsec(); _nudge = Vector2I.Zero;
    }
    public static void BarRelease() { if (_h?.Bar == true) Stop(true); }

    /// <summary>Hold a pack material: a placeable one at a time (keeps holding while more are left), any other the whole stack.</summary>
    public static bool Hold(string mat)
    {
        var d = Game.D; int have = d.Mats.GetValueOrDefault(mat); if (have <= 0) return false;
        var def = PlacedItems.ForItem(mat);
        return Start(new Held { Mat = mat, Def = def, N = def != null ? 1 : have });
    }
    /// <summary>Hold one item of the pack (it stays in the pack until it is set down).</summary>
    public static bool HoldItem(Item it) => Game.D.Inv.Contains(it) && Start(new Held { Item = it });
    static bool Start(Held h)
    {
        var p = Player.Instance; if (p == null || p.Dead) return false;
        if (Game.Online) { Ui.Note("Setting things down is not open on the online server yet", new Color(1f, .6f, .5f)); return false; }
        if (p.Mounted) { Ui.Note("Get off your mount first", new Color(1f, .6f, .5f)); return false; }
        if (_h?.Bar == true) { HideGhost(); _h = null; }   // the build hotbar's furniture gives way to what was picked in the pack
        if (_h == null) { _wasBuild = Player.BuildMode; Player.BuildMode = false; }
        _h = h; _nudge = Vector2I.Zero; _rotDeg = 0; _baseDeg = Mathf.RadToDeg(p.Rig?.Yaw ?? 0f); _startMs = Time.GetTicksMsec();
        if (Ui.AnyOpen) Ui.I?.Close();
        Ui.Note($"Holding {HeldName}: {Inputs.KeyOf(Inputs.Attack)} set it down, {Inputs.KeyOf(Inputs.Heavy)} put it away", UiTheme.Highlight);
        Sfx.Play("click"); return true;
    }
    public static void Stop(bool quiet = false)
    {
        if (_h == null) return; _h = null; HideGhost();
        if (_wasBuild) Player.BuildMode = true; _wasBuild = false;
        if (!quiet) Sfx.Play("click", .6f, .8f);
    }

    /// <summary>Every physics frame from Player (before Interact and attacks): the placed things' upkeep, then the held thing.</summary>
    public static void Tick(Player p, float dt, bool captured)
    {
        EnsureHud(p);
        PlacedItems.Tick(p, dt, captured);
        var h = _h; if (h == null) { HideGhost(); return; }
        if (h.Bar)
        {   // build mode's hotbar furniture: it stays while build mode does (none left: the ghost shows red and says so)
            if (!Player.BuildMode || !BlockWorld.Enabled || p.Dead || p.Mounted || p.InBoat != null) { Stop(true); return; }
            bool fr = captured && Input.IsActionPressed(Inputs.Sprint);
            if (captured && Input.IsActionJustPressed(Inputs.BlockRotate)) Turn(1, fr);
            NudgeInput(p, captured);
            Solve(p, fr);
            if (_why == null && _show && BuilderBox.Have(h.Mat) <= 0) _why = "None left in your pack" + (BuilderBox.AccessCached ? " or the Builder's Box" : "");
            ShowGhost();
            if (captured && Input.IsActionJustPressed(Inputs.Heavy) && Time.GetTicksMsec() - _startMs > 120)
            {
                if (_why != null || !_show) { Ui.Note(_why ?? "Point at the ground within reach", new Color(1f, .6f, .5f)); Sfx.UiError(); return; }
                Put(p);
            }
            return;
        }
        // still ours? (eaten, sold, traded, dropped meanwhile; build mode taken out; a mount, a boat)
        bool have = h.Item != null ? Game.D.Inv.Contains(h.Item) : BuilderBox.Have(h.Mat) >= 1;
        if (!have || p.Dead || p.Mounted || p.InBoat != null || Player.BuildMode || Fishing.Busy || Instruments.Busy) { if (Player.BuildMode) _wasBuild = false; Stop(true); return; }
        if (h.Item == null && h.Def == null) h.N = Game.D.Mats.GetValueOrDefault(h.Mat);
        _busyFrame = Engine.GetPhysicsFrames();
        bool free = captured && Input.IsActionPressed(Inputs.Sprint);
        if (captured && (Input.IsActionJustPressed(Inputs.BlockRotate) || Input.IsActionJustPressed(Inputs.Realm))) Turn(1, free);
        NudgeInput(p, captured);
        Solve(p, free);
        ShowGhost();
        if (!captured || Time.GetTicksMsec() - _startMs < 250) return;   // (the click that picked it in the pack is not also a placing click)
        if (Input.IsActionJustPressed(Inputs.Heavy)) { Stop(); Ui.Note("Put away", Ui.Dim); return; }
        if (Input.IsActionJustPressed(Inputs.Attack))
        {
            if (_why != null || !_show) { Ui.Note(_why ?? "Point at the ground within reach", new Color(1f, .6f, .5f)); Sfx.UiError(); return; }
            Put(p);
        }
    }
    /// <summary>The mouse wheel (PlaceHud._Input) or the rotate keys: a step on the grid, a small one in free placement.</summary>
    public static void Turn(int dir, bool free) { _rotDeg += dir * (free ? PlacedItems.F("freeRotStep", 15) : PlacedItems.F("rotStep", 90)); }
    /// <summary>Small things: the nudge keys (Inputs.NudgeL/R/F/B; pad LT + D-pad, keyboard arrows) move the spot a quarter block, the way
    /// the camera looks (forward = away from you). Back to 0 when the aim moves to another block.</summary>
    static void NudgeInput(Player p, bool captured)
    {
        if (!captured || _h?.Def?.Small != true) return;
        int fx = 0, fz = 0;
        if (Input.IsActionJustPressed(Inputs.NudgeR)) fx++; if (Input.IsActionJustPressed(Inputs.NudgeL)) fx--;
        if (Input.IsActionJustPressed(Inputs.NudgeF)) fz++; if (Input.IsActionJustPressed(Inputs.NudgeB)) fz--;
        if (fx == 0 && fz == 0) return;
        var cam = p.GetViewport().GetCamera3D(); var f = -(cam?.GlobalTransform.Basis.Z ?? Vector3.Forward); f.Y = 0;
        Vector2I fwd = Mathf.Abs(f.X) > Mathf.Abs(f.Z) ? new(Math.Sign(f.X), 0) : new(0, Math.Sign(f.Z)), right = new(-fwd.Y, fwd.X);
        int lim = (int)PlacedItems.F("smallNudge", 3);
        _nudge = new Vector2I(Math.Clamp(_nudge.X + fwd.X * fz + right.X * fx, -lim, lim), Math.Clamp(_nudge.Y + fwd.Y * fz + right.Y * fx, -lim, lim));
        Sfx.Play("click", .35f, 1.4f);
    }

    static PlacedSave Draft()
    {
        var h = _h!;
        if (h.Item != null) return new PlacedSave { Kind = "item", Item = h.Item, N = 1 };
        if (h.Def != null) return new PlacedSave { Kind = "pl", Pl = h.Def.Id, Mat = h.Mat, N = 1 };
        return new PlacedSave { Kind = "mat", Mat = h.Mat, N = Math.Max(1, h.N) };
    }
    static string Key() { var h = _h!; return h.Item != null ? "i:" + h.Item.GetHashCode() : h.Def != null ? "p:" + h.Def.Id : "m:" + h.Mat; }

    /// <summary>Where the held thing would go this frame (_at, _yaw, _wall) and why not (_why; null = fine). _show = there is a spot to show.</summary>
    static void Solve(Player p, bool free)
    {
        _why = null; _show = false; var h = _h!; var def = h.Def; string mount = def?.Mount ?? "floor"; bool small = def?.Small == true;
        if (BlockAim.Ray(p.GetViewport()) is not { } ray) return;
        float reach = PlacedItems.F("reach", 6.5f); var eye = p.GlobalPosition + Vector3.Up * 1.5f;
        float far = (eye - ray.o).Length() + reach + 1f;
        var space = p.GetWorld3D().DirectSpaceState;
        var q = PhysicsRayQueryParameters3D.Create(ray.o, ray.o + ray.d * far, 1u | 2u); q.Exclude = new Godot.Collections.Array<Rid> { p.GetRid() };
        var hit = space.IntersectRay(q);
        Vector3 hp = Vector3.Zero, n = Vector3.Up; float th = float.MaxValue;
        if (hit.Count > 0) { hp = (Vector3)hit["position"]; n = ((Vector3)hit["normal"]).Normalized(); th = (hp - ray.o).Length(); }
        // the tops of placed things count as floor too (a candle on a stool or a crate that has no body); their sides stop the ray
        foreach (var o in PlacedItems.Live)
        {
            var b = o.WorldBox; if (PlacedItems.IsFlat(b) || PlacedItems.RayBox(ray.o, ray.d, b) is not float t || t >= th) continue;
            var pt = ray.o + ray.d * t; th = t; hp = pt;
            n = Mathf.Abs(pt.Y - b.End.Y) < .01f ? Vector3.Up : Mathf.Abs(pt.Y - b.Position.Y) < .01f ? Vector3.Down : Vector3.Zero;
            if (n == Vector3.Zero) { var c = b.GetCenter(); var dlt = pt - c; n = Mathf.Abs(dlt.X) / b.Size.X > Mathf.Abs(dlt.Z) / b.Size.Z ? new Vector3(Mathf.Sign(dlt.X), 0, 0) : new Vector3(0, 0, Mathf.Sign(dlt.Z)); }
        }
        if (th == float.MaxValue) return;
        if ((hp - eye).Dot(ray.d) < -1f) return;   // between the camera and the hero
        if (hp.DistanceTo(eye) > reach) return;
        _show = true;
        bool wall = mount == "wall" || (mount == "any" && Mathf.Abs(n.Y) < .5f);
        if (_gKey == "" || _ghost == null) BuildGhost(wall);
        else if (wall != _wall) BuildGhost(wall);
        _wall = wall;
        bool fp = def?.HasFp == true; float g = def?.Unit ?? Blocks.Size;
        if (wall)
        {
            if (Mathf.Abs(n.Y) > .5f) { _why = "Hang it on a wall"; _at = hp; _yaw = 0; return; }
            var flat = new Vector3(n.X, 0, n.Z).Normalized(); _yaw = Mathf.Atan2(flat.X, flat.Z);
            _at = hp + flat * .01f;
            if (!free)
            {   // across the wall by its width in cells, up by its height in cells (odd: the middle of a cell, even: on a line)
                int nw = fp ? def!.CellsX : Math.Max(1, Mathf.RoundToInt(_gFoot.Size.X / g)), nh = fp && def!.Fp.Z > 0 ? def.CellsH : Math.Max(1, Mathf.RoundToInt(_gFoot.Size.Y / Blocks.Size));
                bool alongX = Mathf.Abs(flat.Z) > .5f;   // a wall facing +-Z runs along X
                _at = new Vector3(alongX ? Snap(_at.X, g, nw % 2 == 1) : _at.X, Snap(_at.Y, Blocks.Size, nh % 2 == 1), alongX ? _at.Z : Snap(_at.Z, g, nw % 2 == 1));
            }
        }
        else
        {
            if (n.Y < .6f) { _why = "Needs level ground"; _at = hp; _yaw = Mathf.DegToRad(_baseDeg + _rotDeg); return; }
            float deg = _baseDeg + _rotDeg; if (!free) deg = Mathf.Round(deg / 90f) * 90f; _yaw = Mathf.DegToRad(deg);
            _at = hp;
            if (!free)
            {
                bool turned = Mathf.Abs(Mathf.Sin(_yaw)) > .7f;
                int cx = fp ? def!.CellsX : Math.Max(1, Mathf.RoundToInt(_gFoot.Size.X / g)), cz = fp ? def!.CellsZ : Math.Max(1, Mathf.RoundToInt(_gFoot.Size.Z / g));
                int nx = turned ? cz : cx, nz = turned ? cx : cz;
                float x = Snap(hp.X, g, nx % 2 == 1), z = Snap(hp.Z, g, nz % 2 == 1);
                if (small)
                {   // the nudge keys move the spot a quarter block (reset when the aim moves to another block)
                    var cell = new Vector3I(Blocks.Cell(hp.X), Blocks.Cell(hp.Y - .01f), Blocks.Cell(hp.Z));
                    if (cell != _nudgeCell) { _nudgeCell = cell; _nudge = Vector2I.Zero; }
                    x += _nudge.X * g; z += _nudge.Y * g;
                }
                if (Floor(space, q.Exclude, x, z, hp.Y) is not float fy) { _at = new Vector3(x, hp.Y, z); _why = small ? "Needs a level top to stand on" : "Needs level ground"; return; }
                _at = new Vector3(x, fy, z);
            }
        }
        _why = Why(p, wall);
    }
    static float Snap(float v, float g, bool mid) => mid ? (Mathf.Floor(v / g) + .5f) * g : Mathf.Round(v / g) * g;
    /// <summary>The level floor under (x, z) near height y: a block or body top, or the top of a placed thing; null = none or a slope.</summary>
    static float? Floor(PhysicsDirectSpaceState3D space, Godot.Collections.Array<Rid> exclude, float x, float z, float y)
    {
        float? best = null;
        var dq = PhysicsRayQueryParameters3D.Create(new Vector3(x, y + .3f, z), new Vector3(x, y - 1.5f, z), 1u | 2u); dq.Exclude = exclude;
        var dh = space.IntersectRay(dq);
        if (dh.Count > 0 && ((Vector3)dh["normal"]).Y >= .6f) best = ((Vector3)dh["position"]).Y;
        foreach (var o in PlacedItems.Live)
        {
            var b = o.WorldBox; float top = b.End.Y; if (PlacedItems.IsFlat(b) || top > y + .3f || top < y - 1.5f || (best is float bb && top <= bb)) continue;
            if (x > b.Position.X + .005f && x < b.End.X - .005f && z > b.Position.Z + .005f && z < b.End.Z - .005f) best = top;
        }
        return best;
    }

    /// <summary>Why the held thing may not go at _at (null = it may).</summary>
    static string? Why(Player p, bool wall)
    {
        if (BlockFx.NoEdit() is { } no) return "Nothing can be set down here";
        if (Game.Online) return "Not on the online server";
        if (TownZones.Deny(Blocks.Cell(_at.X), Blocks.Cell(_at.Z)) is { } town) return town;
        if (PlacedItems.CountHere() >= (int)PlacedItems.F("maxPerArea", 800)) return "Too many things are set down here already";
        bool small = _h?.Def?.Small == true;
        var box = WorldFoot(); var inner = Shrink(box, small ? .01f : .03f); bool flat = PlacedItems.IsFlat(box);
        foreach (var n in PlacedItems.Live)
        {
            var nf = n.WorldFoot; if (PlacedItems.IsFlat(nf) != flat) continue;   // rugs lie under furniture
            if (Shrink(nf, .01f).Intersects(inner)) return "Something is already there";
        }
        if (PlacedItems.BlockIn(inner)) return "A block is in the way";
        if (_h?.Def?.Solid == true)
        {
            var me = p.GlobalPosition; var body = new Aabb(new Vector3(me.X - .3f, me.Y, me.Z - .3f), new Vector3(.6f, 1.8f, .6f));
            if (body.Intersects(inner)) return "You are standing there";
        }
        return null;
    }
    /// <summary>A box made smaller by s on every side, but never thinner than a third of itself (flat rugs keep a body).</summary>
    static Aabb Shrink(Aabb b, float s)
    {
        var d = new Vector3(Mathf.Min(s, b.Size.X * .3f), Mathf.Min(s, b.Size.Y * .3f), Mathf.Min(s, b.Size.Z * .3f));
        return new Aabb(b.Position + d, b.Size - d * 2);
    }
    /// <summary>The held thing's footprint in the world where the ghost is.</summary>
    static Aabb WorldFoot() => new Transform3D(new Basis(Vector3.Up, _yaw), _at) * _gFoot;

    /// <summary>Sets the held thing down where the ghost is: out of the pack (or the Builder's Box), into the world (or to the host).</summary>
    static void Put(Player p)
    {
        var h = _h!; var r = Draft(); r.X = _at.X; r.Y = _at.Y; r.Z = _at.Z; r.Yaw = _yaw; r.Wall = _wall; r.Area = PlacedItems.AreaNow;
        var d = Game.D;
        if (h.Item != null) { if (!d.Inv.Remove(h.Item)) { Stop(true); return; } }
        else if (h.Def != null) { if (!BuilderBox.Take(h.Mat, 1)) { if (!h.Bar) Stop(true); return; } r.N = 1; }
        else
        {
            int have = d.Mats.GetValueOrDefault(h.Mat); if (have < r.N) r.N = have; if (r.N <= 0) { Stop(true); return; }
            d.Mats[h.Mat] = have - r.N; if (d.Mats[h.Mat] <= 0) d.Mats.Remove(h.Mat);
        }
        PlacedItems.Add(r); if (h.Def != null) LifeSkills.Furnished();   // carpentry XP for furniture (LifeSkillsHooks.cs)
        Sfx.Play("wood_hit", .7f, .9f); Fx.Burst(_at + Vector3.Up * .1f, new Color(.7f, .62f, .5f), 8, 1.6f, .35f, .06f, -5f);
        if (!h.Bar) _busyFrame = Engine.GetPhysicsFrames();
        Game.Notify();
        if (h.Bar) return;   // the build hotbar keeps it in hand (none left: the ghost turns red)
        // a placeable: keep holding while more are left (set out a row of chairs); anything else is done
        if (h.Item != null || h.Def == null || BuilderBox.Have(h.Mat) <= 0) Stop(true);
    }

    // ---------------------------------------------------------------- the ghost
    static void BuildGhost(bool wall)
    {
        HideGhost(); if (_h == null || Game.Root == null || !GodotObject.IsInstanceValid(Game.Root)) return;
        var r = Draft(); r.Wall = wall;
        _ghost = PlacedItems.Look(r, true, out _gLocal); _ghost.Name = "PlaceGhost"; _ghost.TopLevel = true; _gFoot = PlacedItems.FootOf(r, _gLocal);
        _gMat ??= new StandardMaterial3D { Transparency = BaseMaterial3D.TransparencyEnum.Alpha, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, CullMode = BaseMaterial3D.CullModeEnum.Back };
        PlacedItems.Tint(_ghost, _gMat); Game.Root.AddChild(_ghost); _gKey = Key();
    }
    static void ShowGhost()
    {
        if (_h == null) { HideGhost(); return; }
        if (_ghost == null || !GodotObject.IsInstanceValid(_ghost) || _gKey != Key()) { BuildGhost(_wall); if (_ghost == null) return; }
        _ghost.Visible = _show;
        if (_gFrame != null && GodotObject.IsInstanceValid(_gFrame)) _gFrame.Visible = _show;
        if (!_show) return;
        _ghost.GlobalTransform = new Transform3D(new Basis(Vector3.Up, _yaw), _at);
        var root = PlacedItems.Root; var g = root.TryGetProperty("ghost", out var ge) ? ge : default;
        string ok = g.ValueKind == System.Text.Json.JsonValueKind.Object ? JsonUtil.S(g, "ok", "7dffa0") : "7dffa0", bad = g.ValueKind == System.Text.Json.JsonValueKind.Object ? JsonUtil.S(g, "bad", "ff5040") : "ff5040";
        float a = g.ValueKind == System.Text.Json.JsonValueKind.Object ? JsonUtil.F(g, "alpha", .45f) : .45f;
        var col = Color.FromHtml(_why == null ? ok : bad); _gMat!.AlbedoColor = new Color(col, a);
        // the cells it takes: an edge frame around the footprint (a flat square for rugs)
        if (_gFrame == null || !GodotObject.IsInstanceValid(_gFrame)) { _gFrame = new BlockFrame(-.01f) { Name = "PlaceFoot", TopLevel = true }; Game.Root?.AddChild(_gFrame); }
        var wf = WorldFoot(); _gFrame.Visible = true; _gFrame.Set(wf.GetCenter(), wf.Size, col.Lerp(Colors.White, .4f));
    }
    static void HideGhost()
    {
        if (_ghost != null && GodotObject.IsInstanceValid(_ghost)) _ghost.QueueFree();
        if (_gFrame != null && GodotObject.IsInstanceValid(_gFrame)) _gFrame.Visible = false;
        _ghost = null; _gKey = ""; _show = false;
    }

    // ---------------------------------------------------------------- the hint line and the wheel
    static void EnsureHud(Player p)
    {
        if (_hud != null && GodotObject.IsInstanceValid(_hud)) return;
        var layer = new CanvasLayer { Layer = 6, Name = "PlaceHudLayer" }; p.AddChild(layer);
        _hud = new PlaceHud { MouseFilter = Control.MouseFilterEnum.Ignore }; _hud.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect); layer.AddChild(_hud);
    }
    internal static string HintLine()
    {
        if (_h == null) return "";
        string why = _show ? (_why ?? "") : "Point at the ground within reach";
        return $"Holding {HeldName}" + (why != "" ? "   ·   " + why : "") +
               $"\n{Inputs.KeyOf(Inputs.Attack)} set down   ·   {Inputs.KeyOf(Inputs.Heavy)} put away   ·   {Inputs.KeyOf(Inputs.Realm)} / {Inputs.KeyOf(Inputs.BlockRotate)} / wheel turn   ·   hold {Inputs.KeyOf(Inputs.Sprint)}: free placement";
    }
    internal static bool HintBad => _h != null && (_why != null || !_show);
}

/// <summary>The holding hint over the hotbar, and the mouse wheel turning the held thing (before the camera zooms with it).</summary>
public partial class PlaceHud : Control
{
    public override void _Process(double delta) { Visible = ItemPlace.Busy; if (Visible) QueueRedraw(); }
    public override void _Input(InputEvent e)
    {
        if (!ItemPlace.Busy || Input.MouseMode != Input.MouseModeEnum.Captured || e is not InputEventMouseButton { Pressed: true } mb) return;
        if (mb.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
        {
            ItemPlace.Turn(mb.ButtonIndex == MouseButton.WheelUp ? 1 : -1, Input.IsActionPressed(Inputs.Sprint));
            GetViewport().SetInputAsHandled();
        }
    }
    public override void _Draw()
    {
        string t = ItemPlace.HintLine(); if (t == "") return;
        var sz = Size; var font = ThemeDB.FallbackFont; int fs = Mathf.Max(13, (int)(sz.X / 100f * 1.05f));
        var lines = t.Split('\n'); float y = sz.Y * .74f;
        for (int i = 0; i < lines.Length; i++)
        {
            var c = i == 0 ? (ItemPlace.HintBad ? new Color(1f, .62f, .5f) : UiTheme.Highlight) : UiTheme.Dim.Lightened(.3f); int s = i == 0 ? fs + 3 : fs;
            DrawStringOutline(font, new Vector2(0, y), lines[i], HorizontalAlignment.Center, sz.X, s, 5, new Color(0, 0, 0, .9f));
            DrawString(font, new Vector2(0, y), lines[i], HorizontalAlignment.Center, sz.X, s, c);
            y += s * 1.5f;
        }
    }
}

/// <summary>The pack, crafting and shop sides of placing things.</summary>
public partial class Ui
{
    static bool _holdMode;
    /// <summary>Pack Materials: a placeable is held to place by a click; with "Hold to place" on any material is. True = the cell is taken care of.</summary>
    bool PackHoldCell(ItemSlot cell, string mat)
    {
        bool placeable = PlacedItems.ForItem(mat) != null; string m = mat;
        // 2026-12-05: blocks and furniture go on the build hotbar with a right-click (pad: Y)
        bool build = BuilderBox.IsBuildMat(mat);
        if (build) { cell.TooltipText += "\nRight-click: put it on the build hotbar"; cell.Clicked += right => { if (!right) return; HideTip(); BuilderBox.Assign(m); }; }
        if (!placeable && !_holdMode) return false;
        cell.TooltipText += placeable ? "\nClick: hold it to set it down (furniture)" : "\nClick: hold the stack to set it down";
        cell.Clicked += right => { if (right && build) return; HideTip(); _holdMode = false; ItemPlace.Hold(m); };
        return true;
    }
    /// <summary>Pack Items with "Hold to place" on: the clicked item is held to set down.</summary>
    bool PackHoldItem(Item it) { if (!_holdMode) return false; _holdMode = false; ItemPlace.HoldItem(it); return true; }
    /// <summary>The pack toolbar's "Hold to place" toggle.</summary>
    Control PackHoldTab()
    {
        var b = GoldTab(_holdMode ? "Hold to place: ON" : "Hold to place", () => { _holdMode = !_holdMode; if (_holdMode) _scrapMode = false; OpenPack(); }, _holdMode);
        b.TooltipText = "Then click any item or material: you hold it and set it down on the ground (Attack), where it stays until you pick it up again (Interact, or hit it).\nFurniture and station blocks under Materials are held with a plain click.";
        // 2026-12-05: the Builder's Box window (BuilderBox.cs) beside it: build storage and the build hotbar
        var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 4); row.AddChild(b);
        var bb = GoldTab("Builder's Box", () => OpenBuilderBox());
        bb.TooltipText = "Blocks and furniture: store them in the Builder's Box (with a Builder's Bag in the pack it goes everywhere) and put any of them on the build hotbar.";
        row.AddChild(bb); return row;
    }

    /// <summary>Crafting > Blocks: the furniture of data/placeables.json that has a cost (hand: true ones also by hand).</summary>
    void PlaceRecipes(List<CraftRec> recs)
    {
        PlacedItems.Load(); var d = Game.D;
        foreach (var def in PlacedItems.Defs.Values)
        {
            if (def.Cost.Count == 0 || !def.Item.StartsWith("pl_")) continue; var pd = def; var cost = new Dictionary<string, int>(def.Cost);
            recs.Add(new CraftRec
            {
                Group = "Furniture   click it in the pack (Materials) to hold it, then set it down", Title = pd.Name, Hand = pd.Hand,
                Sub = (pd.Station != "" ? StationWord(pd.Station) + ". " : "") + $"You have {d.Mats.GetValueOrDefault(pd.Item)}", Cost = cost, Out = pd.Out, Cube = pd.Col, Col = Colors.White, Repeat = true,
                Do = () =>
                {
                    if (!CanPay(cost)) { Note("Not enough materials", new Color(1, .5f, .5f)); return false; }
                    Pay(cost); d.Mats[pd.Item] = d.Mats.GetValueOrDefault(pd.Item) + pd.Out;
                    Note($"Crafted {pd.Out} {pd.Name}: click it in the pack (Materials) to set it down", UiTheme.Highlight); Sfx.Play("level"); Game.Notify(); return true;
                },
            });
        }
    }
    static string StationWord(string st) => st switch { "cook" => "Cook at it", "bed" => "Sleep in it", "chest" => "Keeps things", "stash" => "Opens home storage", "party" => "The party chest", _ => "A crafting station" };

    /// <summary>Brynn's wares: furniture with a price in data/placeables.json.</summary>
    void PlaceShopRows(VBoxContainer list, string tab)
    {
        PlacedItems.Load(); var d = Game.D;
        foreach (var def in PlacedItems.Defs.Values)
        {
            if (def.Price <= 0 || !def.Item.StartsWith("pl_")) continue; var pd = def; int c = Cost(def.Price);
            AddRow(list, $"{pd.Name}  (furniture, have {d.Mats.GetValueOrDefault(pd.Item)})", pd.Col.Lightened(.35f), $"Buy {c}g", () =>
            {
                if (d.Gold < c) { Sfx.UiError(); Note("Not enough gold", new Color(1, .5f, .5f)); return; }
                d.Gold -= c; d.Mats[pd.Item] = d.Mats.GetValueOrDefault(pd.Item) + 1; Traded(); Sfx.Play("coin");
                Note($"Bought a {pd.Name}: click it in the pack (Materials) to set it down", Gold); Game.Notify(); OpenShop(tab);
            }, d.Gold >= c);
        }
    }
}
