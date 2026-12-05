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
/// </summary>
public static class ItemPlace
{
    sealed class Held { public string Mat = ""; public Item? Item; public PlDef? Def; public int N = 1; }
    static Held? _h; static bool _wasBuild; static ulong _busyFrame, _startMs;
    static float _rotDeg, _baseDeg; static string? _why; static Vector3 _at; static bool _wall, _show; static float _yaw;
    static Node3D? _ghost; static Aabb _gLocal; static string _gKey = ""; static StandardMaterial3D? _gMat;
    static PlaceHud? _hud;

    /// <summary>True while something is held (and for the frame after it is set down, so that click is not also a swing).</summary>
    public static bool Busy => _h != null || Engine.GetPhysicsFrames() <= _busyFrame + 1;
    public static string HeldName => _h == null ? "" : _h.Item?.Name ?? (_h.Def?.Name ?? GatherDb.Mat(_h.Mat).Name);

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
        if (_h == null) { _wasBuild = Player.BuildMode; Player.BuildMode = false; }
        _h = h; _rotDeg = 0; _baseDeg = Mathf.RadToDeg(p.Rig?.Yaw ?? 0f); _startMs = Time.GetTicksMsec();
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
        // still ours? (eaten, sold, traded, dropped meanwhile; build mode taken out; a mount, a boat)
        bool have = h.Item != null ? Game.D.Inv.Contains(h.Item) : Game.D.Mats.GetValueOrDefault(h.Mat) >= 1;
        if (!have || p.Dead || p.Mounted || p.InBoat != null || Player.BuildMode || Fishing.Busy || Instruments.Busy) { if (Player.BuildMode) _wasBuild = false; Stop(true); return; }
        if (h.Item == null && h.Def == null) h.N = Game.D.Mats.GetValueOrDefault(h.Mat);
        _busyFrame = Engine.GetPhysicsFrames();
        bool free = captured && Input.IsActionPressed(Inputs.Sprint);
        if (captured && (Input.IsActionJustPressed(Inputs.BlockRotate) || Input.IsActionJustPressed(Inputs.Realm))) Turn(1, free);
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
        _why = null; _show = false; var h = _h!; var def = h.Def; string mount = def?.Mount ?? "floor";
        if (BlockAim.Ray(p.GetViewport()) is not { } ray) return;
        float reach = PlacedItems.F("reach", 6.5f); var eye = p.GlobalPosition + Vector3.Up * 1.5f;
        float far = (eye - ray.o).Length() + reach + 1f;
        var space = p.GetWorld3D().DirectSpaceState;
        var q = PhysicsRayQueryParameters3D.Create(ray.o, ray.o + ray.d * far, 1u | 2u); q.Exclude = new Godot.Collections.Array<Rid> { p.GetRid() };
        var hit = space.IntersectRay(q); if (hit.Count == 0) return;
        var hp = (Vector3)hit["position"]; var n = ((Vector3)hit["normal"]).Normalized();
        if ((hp - eye).Dot(ray.d) < -1f) return;   // between the camera and the hero
        if (hp.DistanceTo(eye) > reach) return;
        _show = true;
        bool wall = mount == "wall" || (mount == "any" && Mathf.Abs(n.Y) < .5f);
        if (_gKey == "" || _ghost == null) BuildGhost(wall);
        else if (wall != _wall) BuildGhost(wall);
        _wall = wall;
        if (wall)
        {
            if (Mathf.Abs(n.Y) > .5f) { _why = "Hang it on a wall"; _at = hp; _yaw = 0; return; }
            var flat = new Vector3(n.X, 0, n.Z).Normalized(); _yaw = Mathf.Atan2(flat.X, flat.Z);
            _at = hp + flat * .01f;
            if (!free) { float g = PlacedItems.F("grid", 1f) * .5f; _at = new Vector3(Mathf.Abs(flat.X) > .5f ? _at.X : Snap(_at.X, g, true), Snap(_at.Y, g, true), Mathf.Abs(flat.Z) > .5f ? _at.Z : Snap(_at.Z, g, true)); }
        }
        else
        {
            if (n.Y < .6f) { _why = "Needs level ground"; _at = hp; _yaw = Mathf.DegToRad(_baseDeg + _rotDeg); return; }
            float deg = _baseDeg + _rotDeg; if (!free) deg = Mathf.Round(deg / 90f) * 90f; _yaw = Mathf.DegToRad(deg);
            _at = hp;
            if (!free)
            {
                float g = PlacedItems.F("grid", 1f); bool turned = Mathf.Abs(Mathf.Sin(_yaw)) > .7f;
                float sx = turned ? _gLocal.Size.Z : _gLocal.Size.X, sz = turned ? _gLocal.Size.X : _gLocal.Size.Z;
                int nx = Math.Max(1, Mathf.RoundToInt(sx / g)), nz = Math.Max(1, Mathf.RoundToInt(sz / g));
                float x = nx % 2 == 1 ? (Mathf.Floor(hp.X / g) + .5f) * g : Mathf.Round(hp.X / g) * g, z = nz % 2 == 1 ? (Mathf.Floor(hp.Z / g) + .5f) * g : Mathf.Round(hp.Z / g) * g;
                var dq = PhysicsRayQueryParameters3D.Create(new Vector3(x, hp.Y + .6f, z), new Vector3(x, hp.Y - 1.5f, z), 1u | 2u); dq.Exclude = q.Exclude;
                var dh = space.IntersectRay(dq);
                if (dh.Count == 0 || ((Vector3)dh["normal"]).Y < .6f) { _at = new Vector3(x, hp.Y, z); _why = "Needs level ground"; return; }
                _at = new Vector3(x, ((Vector3)dh["position"]).Y, z);
            }
        }
        _why = Why(p, wall);
    }
    static float Snap(float v, float g, bool mid) => mid ? (Mathf.Floor(v / g) + .5f) * g : Mathf.Round(v / g) * g;

    /// <summary>Why the held thing may not go at _at (null = it may).</summary>
    static string? Why(Player p, bool wall)
    {
        if (BlockFx.NoEdit() is { } no) return "Nothing can be set down here";
        if (Game.Online) return "Not on the online server";
        if (TownZones.Deny(Blocks.Cell(_at.X), Blocks.Cell(_at.Z)) is { } town) return town;
        if (PlacedItems.CountHere() >= (int)PlacedItems.F("maxPerArea", 800)) return "Too many things are set down here already";
        var box = new Transform3D(new Basis(Vector3.Up, _yaw), _at) * _gLocal; var inner = box.Grow(-.04f);
        foreach (var n in PlacedItems.Live) if (n.WorldBox.Grow(-.04f).Intersects(inner)) return "Something is already there";
        if (BlockWorld.Enabled && BlockWorld.I?.Area != null)
        {
            var c = inner.GetCenter(); var e = inner.Size * .5f;
            for (int i = 0; i < 9; i++)
            {
                var pt = c + new Vector3(i == 0 ? 0 : (i & 1) == 0 ? -e.X : e.X, i == 0 ? 0 : (i & 4) == 0 ? -e.Y : e.Y, i == 0 ? 0 : (i & 2) == 0 ? -e.Z : e.Z) * (i == 0 ? 0 : .9f);
                byte b = BlockWorld.At(pt); if (b != 0 && b != 255 && !Blocks.Def(b).IsFluid) return "A block is in the way";
            }
        }
        if (_h?.Def?.Solid == true)
        {
            var me = p.GlobalPosition; var body = new Aabb(new Vector3(me.X - .3f, me.Y, me.Z - .3f), new Vector3(.6f, 1.8f, .6f));
            if (body.Intersects(inner)) return "You are standing there";
        }
        return null;
    }

    /// <summary>Sets the held thing down where the ghost is: out of the pack, into the world (or to the host).</summary>
    static void Put(Player p)
    {
        var h = _h!; var r = Draft(); r.X = _at.X; r.Y = _at.Y; r.Z = _at.Z; r.Yaw = _yaw; r.Wall = _wall; r.Area = PlacedItems.AreaNow;
        var d = Game.D;
        if (h.Item != null) { if (!d.Inv.Remove(h.Item)) { Stop(true); return; } }
        else
        {
            int have = d.Mats.GetValueOrDefault(h.Mat); if (have < r.N) r.N = have; if (r.N <= 0) { Stop(true); return; }
            d.Mats[h.Mat] = have - r.N; if (d.Mats[h.Mat] <= 0) d.Mats.Remove(h.Mat);
        }
        PlacedItems.Add(r);
        Sfx.Play("wood_hit", .7f, .9f); Fx.Burst(_at + Vector3.Up * .1f, new Color(.7f, .62f, .5f), 8, 1.6f, .35f, .06f, -5f);
        _busyFrame = Engine.GetPhysicsFrames(); Game.Notify();
        // a placeable: keep holding while more are left (set out a row of chairs); anything else is done
        if (h.Item != null || h.Def == null || d.Mats.GetValueOrDefault(h.Mat) <= 0) Stop(true);
    }

    // ---------------------------------------------------------------- the ghost
    static void BuildGhost(bool wall)
    {
        HideGhost(); if (_h == null || Game.Root == null || !GodotObject.IsInstanceValid(Game.Root)) return;
        var r = Draft(); r.Wall = wall;
        _ghost = PlacedItems.Look(r, true, out _gLocal); _ghost.Name = "PlaceGhost"; _ghost.TopLevel = true;
        _gMat ??= new StandardMaterial3D { Transparency = BaseMaterial3D.TransparencyEnum.Alpha, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, CullMode = BaseMaterial3D.CullModeEnum.Back };
        PlacedItems.Tint(_ghost, _gMat); Game.Root.AddChild(_ghost); _gKey = Key();
    }
    static void ShowGhost()
    {
        if (_h == null) { HideGhost(); return; }
        if (_ghost == null || !GodotObject.IsInstanceValid(_ghost) || _gKey != Key()) { BuildGhost(_wall); if (_ghost == null) return; }
        _ghost.Visible = _show;
        if (!_show) return;
        _ghost.GlobalTransform = new Transform3D(new Basis(Vector3.Up, _yaw), _at);
        var root = PlacedItems.Root; var g = root.TryGetProperty("ghost", out var ge) ? ge : default;
        string ok = g.ValueKind == System.Text.Json.JsonValueKind.Object ? JsonUtil.S(g, "ok", "7dffa0") : "7dffa0", bad = g.ValueKind == System.Text.Json.JsonValueKind.Object ? JsonUtil.S(g, "bad", "ff5040") : "ff5040";
        float a = g.ValueKind == System.Text.Json.JsonValueKind.Object ? JsonUtil.F(g, "alpha", .45f) : .45f;
        var col = Color.FromHtml(_why == null ? ok : bad); _gMat!.AlbedoColor = new Color(col, a);
    }
    static void HideGhost()
    {
        if (_ghost != null && GodotObject.IsInstanceValid(_ghost)) _ghost.QueueFree();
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
        bool placeable = PlacedItems.ForItem(mat) != null;
        if (!placeable && !_holdMode) return false;
        cell.TooltipText += placeable ? "\nClick: hold it to set it down (furniture)" : "\nClick: hold the stack to set it down";
        string m = mat; cell.Clicked += _ => { HideTip(); _holdMode = false; ItemPlace.Hold(m); };
        return true;
    }
    /// <summary>Pack Items with "Hold to place" on: the clicked item is held to set down.</summary>
    bool PackHoldItem(Item it) { if (!_holdMode) return false; _holdMode = false; ItemPlace.HoldItem(it); return true; }
    /// <summary>The pack toolbar's "Hold to place" toggle.</summary>
    Control PackHoldTab()
    {
        var b = GoldTab(_holdMode ? "Hold to place: ON" : "Hold to place", () => { _holdMode = !_holdMode; if (_holdMode) _scrapMode = false; OpenPack(); }, _holdMode);
        b.TooltipText = "Then click any item or material: you hold it and set it down on the ground (Attack), where it stays until you pick it up again (Interact, or hit it).\nFurniture and station blocks under Materials are held with a plain click.";
        return b;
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
