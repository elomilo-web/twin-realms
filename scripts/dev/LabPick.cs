using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;

namespace TwinRealms;

/// <summary>
/// The World Lab (scripts/dev/WorldLab.cs) seen from here: called through reflection so this file builds with or without it.
/// Active = the game was started with --worldlab; Request(part) rebuilds a part of the running world ("blocks", "terrain", "vegetation",
/// "hero", "monsters", "npcs", "weapons", "props").
/// </summary>
public static class LabHook
{
    const BindingFlags SF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    static Type? _t; static bool _looked;
    static Type? T { get { if (!_looked) { _looked = true; _t = Type.GetType("TwinRealms.WorldLab"); } return _t; } }
    public static bool Active
    {
        get
        {
            try
            {
                if (T == null) return false;
                object? v = T.GetProperty("Active", SF)?.GetValue(null) ?? T.GetField("Active", SF)?.GetValue(null);
                return v is bool b && b;
            }
            catch { return false; }
        }
    }
    /// <summary>Asks the World Lab to rebuild a part; false when there is no World Lab (the edit then shows on the next start or rebuild).</summary>
    public static bool Request(string part)
    {
        if (part == "" || T?.GetMethod("Request", SF, null, new[] { typeof(string) }, null) is not { } m) return false;
        try { m.Invoke(null, new object[] { part }); return true; }
        catch (Exception e) { GD.PushError("World Lab request " + part + ": " + (e.InnerException?.Message ?? e.Message)); return false; }
    }
}

/// <summary>F2 toggles pick &amp; edit in the World Lab, or after any /lab command this session (added by CommandKey).</summary>
public partial class LabKeys : Node
{
    public static bool Armed;
    public override void _Ready() => ProcessMode = ProcessModeEnum.Always;
    public override void _Input(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true, Echo: false } k || k.Keycode != Key.F2 || !Ui.InGame || CommandBar.IsOpen) return;
        if (!Armed && !LabHook.Active) return;
        GetViewport().SetInputAsHandled();
        if (LabPick.On) LabPick.Stop(); else Ui.Note(LabPick.Start());
    }
}

/// <summary>What a click in the world resolved to: the thing, the data that draws it, and where it is (for the outline).</summary>
public sealed class LabTarget
{
    /// <summary>hero, npc, monster, avatar (a gallery character), weapon, shield, prop, block, gather, break, terrain, node.</summary>
    public string Kind = "", Key = "", Title = "", Source = "";
    public Node3D? Node; public Avatar? Av; public string Bone = "", BodyPart = "";
    public MultiMeshInstance3D? Mmi; public int Inst = -1;
    public Vector3I Cell; public Vector3 Hit;
    /// <summary>Same thing (the inspector keeps its rows when the same target is picked again).</summary>
    public string Id => $"{Kind}|{Key}|{BodyPart}|{(Node != null && GodotObject.IsInstanceValid(Node) ? Node.GetInstanceId() : 0)}|{Inst}|{Cell}";
    public bool Generic => Kind is "node" or "terrain";

    /// <summary>World bounds of the target now (null: gone).</summary>
    public Aabb? Box()
    {
        if (Kind == "block" && Node == null) return new Aabb(Blocks.Min(Cell), Vector3.One * Blocks.Size);
        if (Mmi != null)
        {
            if (!GodotObject.IsInstanceValid(Mmi) || Mmi.Multimesh is not { } mm || mm.Mesh == null || Inst < 0 || Inst >= mm.InstanceCount) return null;
            return (Mmi.GlobalTransform * mm.GetInstanceTransform(Inst)) * mm.Mesh.GetAabb();
        }
        if (Node == null || !GodotObject.IsInstanceValid(Node) || !Node.IsInsideTree()) return null;
        return LabPick.BoundsOf(Node);
    }
    /// <summary>The picked body part (a small box around its bone), or null.</summary>
    public Aabb? PartBox()
    {
        if (Av == null || !GodotObject.IsInstanceValid(Av) || Av.Skel is not { } sk || !GodotObject.IsInstanceValid(sk) || Bone == "") return null;
        int b = sk.FindBone(Bone); if (b < 0) return null;
        var p = sk.GlobalTransform * sk.GetBoneGlobalPose(b).Origin; float r = BodyPart == "torso" ? .22f : BodyPart == "head" ? .2f : .12f;
        return new Aabb(p - Vector3.One * r, Vector3.One * r * 2);
    }
}

/// <summary>
/// World Lab pick &amp; edit (docs/DEVMENU.md "Pick &amp; edit"): /lab pick or F2 in the World Lab. The mouse is free; hovering outlines the
/// thing under it with its name, a click selects it and opens the inspector (scripts/dev/LabInspector.cs) with the knobs of the data that
/// draws it. Wheel over the selection = its size (Shift = fine), right mouse held = look around, Ctrl+Z = undo, Esc deselects then
/// closes. Own world only; nothing here writes the save. Picks physics bodies first, then visual meshes and MultiMesh instances by their
/// bounds (most scenery has no collider).
/// </summary>
public partial class LabPick : CanvasLayer
{
    static LabPick? _i;
    public static bool On => _i != null && IsInstanceValid(_i);
    public static LabPick? I => On ? _i : null;
    const float MaxDist = 320f;

    Control _catch = null!; Label _hoverLbl = null!, _hint = null!;
    LabInspector _insp = null!;
    MeshInstance3D _overlay = null!; ImmediateMesh _im = null!;
    LabTarget? _hover, _sel;
    float _hoverT, _visT = 99f; Vector2 _mouse, _lastPick = new(-1, -1); bool _look;
    readonly List<GeometryInstance3D> _vis = new();
    readonly Dictionary<Mesh, bool> _kitMesh = new();

    // ---------------------------------------------------------------- command
    public static void RegisterCommands()
    {
        // buttons on the dev menu's World Lab row
        DevMenu.LabToolbar = tools =>
        {
            var pick = new Button { Text = "Pick (click objects)", TooltipText = "F2: hover and click anything in the world (weapon, NPC, body part, monster, prop, block) and change it live" };
            pick.Pressed += () => CommandBar.Print(On ? "pick & edit is already on (F2 or Esc turns it off)" : Start()); tools.AddChild(pick);
            var gal = new Button { Text = "Asset gallery", TooltipText = "/lab gallery: every asset of the game laid out on a platform in the sky (/lab back returns)" };
            gal.Pressed += () => CommandBar.Print(AssetGallery.IsOpen ? AssetGallery.Back() : AssetGallery.Open()); tools.AddChild(gal);
        };
        Commands.Add(new Cmd
        {
            Name = "lab", Usage = "/lab [pick|gallery|back|off]", Perm = CmdPerm.Dev,
            Help = "World Lab tools: /lab pick (or F2) = click a weapon, NPC, body part, monster, prop, block... in the world and change it live (saved as dev menu edits); /lab gallery = every asset of the game laid out on a platform in the sky; /lab back = home again",
            Complete = (i, _) => i == 0 ? new[] { "pick", "gallery", "back", "off" } : Array.Empty<string>(),
            Run = (_, a) => Command(a),
        });
    }
    static string Command(string[] a)
    {
        LabKeys.Armed = true;
        string sub = a.Length > 0 ? a[0].ToLowerInvariant() : "pick";
        switch (sub)
        {
            case "pick": case "on": return On ? "pick & edit is already on (F2 or Esc turns it off)" : Start();
            case "off": Stop(); return "pick & edit off";
            case "gallery": return AssetGallery.Open();
            case "back": return AssetGallery.Back();
        }
        return "usage: /lab [pick|gallery|back|off]";
    }

    public static string Start()
    {
        if (Net.IsClient) return "pick & edit only works in your own world";
        if (On) return "";
        LabKeys.Armed = true;
        Callable.From(() =>
        {
            if (On || Engine.GetMainLoop() is not SceneTree st) return;
            CommandBar.CloseBar();
            st.Root.AddChild(new LabPick { Name = "LabPick" });
        }).CallDeferred();
        return "pick & edit: hover and click anything (wheel = size, right mouse = look, Ctrl+Z = undo, Esc = deselect / close, F2 = off)";
    }
    public static void Stop()
    {
        if (!On) return;
        var p = _i!; _i = null;
        p._insp.Flush();
        p.QueueFree();
        if (Ui.InGame && !Ui.AnyOpen && !CommandBar.IsOpen && !DevMenu.IsOpen) Input.MouseMode = Input.MouseModeEnum.Captured;
    }
    public override void _ExitTree() { if (_i == this) _i = null; _insp?.Flush(); }

    // ---------------------------------------------------------------- build
    public override void _Ready()
    {
        _i = this; Layer = 60; ProcessMode = ProcessModeEnum.Always;
        _catch = new Control { MouseFilter = Control.MouseFilterEnum.Stop, FocusMode = Control.FocusModeEnum.None }; _catch.SetAnchorsPreset(Control.LayoutPreset.FullRect); AddChild(_catch);
        _catch.GuiInput += OnCatch;
        _hoverLbl = new Label { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        _hoverLbl.AddThemeFontSizeOverride("font_size", 15); _hoverLbl.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, .9f)); _hoverLbl.AddThemeConstantOverride("outline_size", 5);
        AddChild(_hoverLbl);
        _hint = new Label { MouseFilter = Control.MouseFilterEnum.Ignore, Text = "PICK & EDIT   click = select   wheel = size (Shift fine)   right mouse = look   Ctrl+Z = undo   Esc = deselect / close   F2 = off", HorizontalAlignment = HorizontalAlignment.Center };
        _hint.SetAnchorsPreset(Control.LayoutPreset.CenterTop); _hint.Position = new Vector2(-360, 6); _hint.Size = new Vector2(720, 22);
        _hint.AddThemeFontSizeOverride("font_size", 13); _hint.AddThemeColorOverride("font_color", new Color(1f, .9f, .55f)); _hint.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, .9f)); _hint.AddThemeConstantOverride("outline_size", 4);
        AddChild(_hint);
        _insp = new LabInspector(); AddChild(_insp);
        _im = new ImmediateMesh();
        var mat = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, VertexColorUseAsAlbedo = true, NoDepthTest = true, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, RenderPriority = 10 };
        _overlay = new MeshInstance3D { Name = "LabOutline", Mesh = _im, MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, TopLevel = true };
        _overlay.SetMeta("labSkip", true);
        AddChild(_overlay);
        Input.MouseMode = Input.MouseModeEnum.Visible;
    }

    // ---------------------------------------------------------------- input
    public override void _Input(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true } k)
        {
            if (CommandBar.IsOpen) return;
            bool typing = GetViewport().GuiGetFocusOwner() is LineEdit;
            if (k.Keycode == Key.Escape && !k.Echo)
            {
                if (typing) { GetViewport().GuiGetFocusOwner()?.ReleaseFocus(); GetViewport().SetInputAsHandled(); return; }
                if (DevMenu.IsOpen && !LabHook.Active) return;   // the dev menu closes first
                GetViewport().SetInputAsHandled();
                if (_sel != null) Select(null); else Stop();
                return;
            }
            if (k.Keycode == Key.Z && k.CtrlPressed && !typing) { GetViewport().SetInputAsHandled(); Ui.Note(_insp.Undo()); return; }
        }
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Right } rb)
        {
            // right mouse held: look around with the game camera (the cursor comes back on release)
            if (rb.Pressed && !OverUi(rb.Position)) { _look = true; _catch.MouseFilter = Control.MouseFilterEnum.Ignore; Input.MouseMode = Input.MouseModeEnum.Captured; GetViewport().SetInputAsHandled(); }
            else if (!rb.Pressed && _look) { _look = false; _catch.MouseFilter = Control.MouseFilterEnum.Stop; Input.MouseMode = Input.MouseModeEnum.Visible; GetViewport().SetInputAsHandled(); }
        }
    }
    bool OverUi(Vector2 at) => _insp.Visible && _insp.GetGlobalRect().HasPoint(at);

    void OnCatch(InputEvent e)
    {
        if (e is InputEventMouseMotion mm) { _mouse = mm.Position; return; }
        if (e is not InputEventMouseButton { Pressed: true } b) return;
        _mouse = b.Position;
        if (b.ButtonIndex == MouseButton.Left)
        {
            var t = PickAt(b.Position);
            Select(t);
            _catch.AcceptEvent();
        }
        else if (b.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
        {
            if (_sel != null && (OverSelection(b.Position) || (_hover != null && _hover.Id == _sel.Id)))
            {
                float step = b.ShiftPressed ? 1.01f : 1.05f;
                Ui.Note(_insp.Wheel(b.ButtonIndex == MouseButton.WheelUp ? step : 1f / step));
            }
            _catch.AcceptEvent();
        }
    }

    public void Deselect() => Select(null);
    void Select(LabTarget? t)
    {
        _sel = t;
        _insp.Show(t);
    }

    bool OverSelection(Vector2 at)
    {
        if (_sel == null || GetViewport().GetCamera3D() is not { } cam) return false;
        if ((_sel.PartBox() ?? _sel.Box()) is not { } box) return false;
        var r = ScreenRect(cam, box); return r is { } rr && rr.Grow(12).HasPoint(at);
    }
    static Rect2? ScreenRect(Camera3D cam, Aabb box)
    {
        Rect2? r = null;
        for (int i = 0; i < 8; i++)
        {
            var c = box.GetEndpoint(i); if (cam.IsPositionBehind(c)) continue;
            var p = cam.UnprojectPosition(c);
            r = r is { } q ? q.Expand(p) : new Rect2(p, Vector2.Zero);
        }
        return r;
    }

    // ---------------------------------------------------------------- every frame: hover, outline, label
    public override void _Process(double delta)
    {
        float dt = (float)delta;
        if (!_look && Input.MouseMode != Input.MouseModeEnum.Visible && !CommandBar.IsOpen) Input.MouseMode = Input.MouseModeEnum.Visible;
        _visT += dt; _hoverT -= dt;
        if (!_look && _hoverT <= 0 && _mouse.DistanceSquaredTo(_lastPick) > 4 && !OverUi(_mouse))
        {
            _hoverT = .07f; _lastPick = _mouse;
            _hover = PickAt(_mouse);
        }
        if (_sel != null && _sel.Box() == null && _sel.Kind != "block") Select(null);   // gone (died, streamed out, rebuilt)
        _insp.Tick(dt);
        DrawOutlines();
        // hover label beside the cursor
        if (_hover != null && !_look && !OverUi(_mouse))
        {
            _hoverLbl.Visible = true;
            _hoverLbl.Text = _hover.Title + (_hover.BodyPart != "" ? "  [" + _hover.BodyPart + "]" : "") + (_hover.Source != "" ? "\n" + _hover.Source : "");
            _hoverLbl.Position = _mouse + new Vector2(18, 14);
            _hoverLbl.AddThemeColorOverride("font_color", _hover.Generic ? new Color(.8f, .8f, .8f) : new Color(1f, .93f, .6f));
        }
        else _hoverLbl.Visible = false;
    }

    void DrawOutlines()
    {
        _im.ClearSurfaces();
        bool any = false;
        void Box(Aabb b, Color c)
        {
            if (!any) { _im.SurfaceBegin(Mesh.PrimitiveType.Lines); any = true; }
            b = b.Grow(.02f);
            for (int i = 0; i < 12; i++)
            {
                var (a, z) = Edge(b, i);
                _im.SurfaceSetColor(c); _im.SurfaceAddVertex(a); _im.SurfaceSetColor(c); _im.SurfaceAddVertex(z);
            }
        }
        if (_hover != null && (_sel == null || _hover.Id != _sel.Id))
        {
            if (_hover.Box() is { } hb) Box(hb, _hover.Generic ? new Color(.7f, .7f, .7f, .6f) : new Color(1f, .85f, .3f, .85f));
            if (_hover.PartBox() is { } hp) Box(hp, new Color(1f, .6f, .2f, .9f));
        }
        if (_sel != null)
        {
            if (_sel.Box() is { } sb) Box(sb, new Color(.3f, .9f, 1f, _sel.Av != null && _sel.Bone != "" ? .45f : .95f));
            if (_sel.PartBox() is { } sp) Box(sp, new Color(.3f, 1f, .6f, 1f));
        }
        if (any) _im.SurfaceEnd();
    }
    static (Vector3, Vector3) Edge(Aabb b, int i)
    {
        Vector3 p = b.Position, s = b.Size;
        Vector3 C(int x, int y, int z) => p + new Vector3(x * s.X, y * s.Y, z * s.Z);
        return i switch
        {
            0 => (C(0, 0, 0), C(1, 0, 0)), 1 => (C(1, 0, 0), C(1, 0, 1)), 2 => (C(1, 0, 1), C(0, 0, 1)), 3 => (C(0, 0, 1), C(0, 0, 0)),
            4 => (C(0, 1, 0), C(1, 1, 0)), 5 => (C(1, 1, 0), C(1, 1, 1)), 6 => (C(1, 1, 1), C(0, 1, 1)), 7 => (C(0, 1, 1), C(0, 1, 0)),
            8 => (C(0, 0, 0), C(0, 1, 0)), 9 => (C(1, 0, 0), C(1, 1, 0)), 10 => (C(1, 0, 1), C(1, 1, 1)), _ => (C(0, 0, 1), C(0, 1, 1)),
        };
    }

    /// <summary>World bounds of a node's drawn parts (meshes and MultiMeshes below it; labels and lights not counted).</summary>
    public static Aabb? BoundsOf(Node3D n)
    {
        Aabb? box = null; int seen = 0;
        void Add(Aabb b) { box = box is { } q ? q.Merge(b) : b; }
        void Walk(Node x, int depth)
        {
            if (seen > 400 || depth > 14) return;
            if (x is MeshInstance3D mi && mi.Mesh != null && mi.IsVisibleInTree() && !mi.HasMeta("labSkip")) { Add(mi.GlobalTransform * mi.GetAabb()); seen++; }
            else if (x is MultiMeshInstance3D mm && mm.Multimesh?.Mesh != null && mm.IsVisibleInTree()) { Add(mm.GlobalTransform * mm.GetAabb()); seen++; }
            foreach (var c in x.GetChildren()) Walk(c, depth + 1);
        }
        Walk(n, 0);
        return box ?? new Aabb(n.GlobalPosition - Vector3.One * .25f, Vector3.One * .5f);
    }

    // ---------------------------------------------------------------- picking
    struct Hit { public Node? Node; public Vector3 Pos, Normal; public float T; public MultiMeshInstance3D? Mmi; public int Inst; public bool Phys; }

    /// <summary>What is under the screen point (null: nothing within reach).</summary>
    public LabTarget? PickAt(Vector2 at)
    {
        if (GetViewport().GetCamera3D() is not { } cam) return null;
        Vector3 o = cam.ProjectRayOrigin(at), d = cam.ProjectRayNormal(at);
        var hits = new List<Hit>();
        // physics: everything with a collider (bodies, NPCs, the hero, the block world, crates)
        var q = PhysicsRayQueryParameters3D.Create(o, o + d * MaxDist); q.CollideWithAreas = false;
        var r = cam.GetWorld3D().DirectSpaceState.IntersectRay(q);
        if (r.Count > 0)
        {
            var pos = r["position"].AsVector3();
            hits.Add(new Hit { Node = r["collider"].AsGodotObject() as Node, Pos = pos, Normal = r["normal"].AsVector3(), T = o.DistanceTo(pos), Inst = -1, Phys = true });
        }
        // visuals by their bounds (scenery, MultiMesh trees and rocks, gallery pieces, bodies without colliders)
        if (_visT > 1.5f) RefreshVisuals(cam.GlobalPosition);
        float limit = (hits.Count > 0 ? hits[0].T : MaxDist) + 1.5f;
        Hit? best = null; float bestVol = float.MaxValue;
        void Consider(Node node, MultiMeshInstance3D? mmi, int inst, Aabb ab)
        {
            if (!RayBox(o, d, ab, out float t) || t > limit) return;
            float vol = ab.Volume;
            // the nearest entry wins; a much smaller box just behind it (a sword before the body that holds it) wins too
            if (best is { } b && !(t < b.T - .25f || (t < b.T + .6f && vol < bestVol * .35f))) return;
            best = new Hit { Node = node, Mmi = mmi, Inst = inst, Pos = o + d * t, T = t }; bestVol = vol;
        }
        foreach (var gi in _vis)
        {
            if (!IsInstanceValid(gi) || !gi.IsVisibleInTree()) continue;
            if (gi is MeshInstance3D mi)
            {
                if (mi.Mesh == null) continue;
                var ab = mi.GlobalTransform * mi.GetAabb(); if (Big(ab)) continue;
                Consider(mi, null, -1, ab);
            }
            else if (gi is MultiMeshInstance3D mmi && mmi.Multimesh is { } mm && mm.Mesh != null)
            {
                var gab = mmi.GlobalTransform * mmi.GetAabb();
                if (!RayBox(o, d, gab, out float t0) && !gab.HasPoint(o)) continue;
                if (t0 > limit) continue;
                int n = mm.VisibleInstanceCount >= 0 ? Math.Min(mm.VisibleInstanceCount, mm.InstanceCount) : mm.InstanceCount;
                var mab = mm.Mesh.GetAabb(); var gt = mmi.GlobalTransform;
                for (int i = 0; i < n; i++) { var ab = (gt * mm.GetInstanceTransform(i)) * mab; if (!Big(ab)) Consider(mmi, mmi, i, ab); }
            }
        }
        if (best is { } bv)
        {
            hits.Add(bv);
            // a held weapon or shield a little behind the body's capsule still wins (it is what the cursor is on)
            if (hits.Count == 2 && bv.T < hits[0].T + .8f && Resolve(bv, o, d) is { Kind: "weapon" or "shield" } held) return held;
        }
        hits.Sort((a, b) => a.T.CompareTo(b.T));
        // the nearest thing that means something; plain bodies and ground only when nothing better is close behind
        LabTarget? first = null;
        foreach (var h in hits)
        {
            var t = Resolve(h, o, d); if (t == null) continue;
            first ??= t;
            if (!t.Generic) return t;
        }
        return first;
    }

    static bool Big(Aabb ab) => Mathf.Max(ab.Size.X, Mathf.Max(ab.Size.Y, ab.Size.Z)) > 60f;
    /// <summary>Ray against a box: the entry distance (false when it misses or starts inside).</summary>
    static bool RayBox(Vector3 o, Vector3 d, Aabb b, out float t)
    {
        t = 0; float tmin = 0, tmax = float.MaxValue;
        Vector3 lo = b.Position, hi = b.End;
        for (int a = 0; a < 3; a++)
        {
            float oa = o[a], da = d[a];
            if (Mathf.Abs(da) < 1e-7f) { if (oa < lo[a] || oa > hi[a]) return false; continue; }
            float t1 = (lo[a] - oa) / da, t2 = (hi[a] - oa) / da; if (t1 > t2) (t1, t2) = (t2, t1);
            tmin = Mathf.Max(tmin, t1); tmax = Mathf.Min(tmax, t2); if (tmin > tmax) return false;
        }
        if (tmin <= 0) return false;
        t = tmin; return true;
    }

    void RefreshVisuals(Vector3 camPos)
    {
        _visT = 0; _vis.Clear();
        foreach (var n in GetTree().Root.FindChildren("*", "GeometryInstance3D", true, false))
        {
            if (n is not (MeshInstance3D or MultiMeshInstance3D) || n is not GeometryInstance3D gi || gi.HasMeta("labSkip")) continue;
            if (Under<BlockWorld>(gi, 6)) continue;   // block chunks: the physics ray finds the exact block
            Aabb ab;
            if (gi is MultiMeshInstance3D mmi)
            {
                if (mmi.Multimesh is not { } mm || mm.Mesh == null) continue;
                if (mm.InstanceCount > 200 && !IsKitMesh(mm.Mesh)) continue;   // grass, fish, flowers in thousands: not assets to pick
                if (mm.InstanceCount > 8000) continue;
                ab = mmi.GlobalTransform * mmi.GetAabb();
            }
            else ab = gi.GlobalTransform * ((MeshInstance3D)gi).GetAabb();
            if (ab.GetCenter().DistanceTo(camPos) - ab.Size.Length() * .5f > MaxDist) continue;
            _vis.Add(gi);
        }
    }
    bool IsKitMesh(Mesh m)
    {
        if (_kitMesh.TryGetValue(m, out var k)) return k;
        return _kitMesh[m] = Kit.NameOf(Flora.WindySource(m)) != "";
    }
    static bool Under<T>(Node n, int depth) where T : class
    {
        for (Node? a = n.GetParent(); a != null && depth-- > 0; a = a.GetParent()) if (a is T) return true;
        return false;
    }

    // ---------------------------------------------------------------- what was clicked
    LabTarget? Resolve(Hit h, Vector3 o, Vector3 d)
    {
        if (h.Node is not { } n || !IsInstanceValid(n) || n.HasMeta("labSkip")) return null;
        Avatar? av = null;
        for (Node? a = n; a != null; a = a.GetParent())
        {
            if (a == GetTree().Root) break;
            if (a.HasMeta("lab") && a is Node3D tn) return Tagged(tn, a.GetMeta("lab").AsString(), av, o, d);
            if (a.HasMeta("kkKit") && a is Node3D wk) return new LabTarget { Kind = "weapon", Key = wk.GetMeta("kkKit").AsString(), Node = wk, Title = "Weapon: " + wk.GetMeta("kkKit").AsString(), Source = "weapons.json kaykit (" + KayKitWeapons.For(wk.GetMeta("kkKit").AsString()) + ")" };
            if (a is Node3D hs && a.Name.ToString().StartsWith("Hold_shield") && hs.GetChildCount() > 0) return new LabTarget { Kind = "shield", Key = "shield", Node = hs, Title = "Shield", Source = "avatar.json shieldSize / kaykit.holdNudge.shield" };
            if (a is Avatar a2 && av == null) av = a2;
            if (a is Player pl) return Body(new LabTarget { Kind = "hero", Key = "hero", Node = pl, Title = "Hero (" + (Game.D.Name ?? "") + ")", Source = "avatar.json kaykit" }, av ?? pl.Av, o, d);
            if (a is Npc np) return Body(new LabTarget { Kind = "npc", Key = np.Id, Node = np, Title = "NPC: " + np.NpcName, Source = "npcs.json " + np.Id + " / avatar.json kaykit.npcs" }, av, o, d);
            if (a is Enemy en) return Body(new LabTarget { Kind = "monster", Key = en.Type, Node = en, Title = "Monster: " + en.Def.N + " (" + en.Type + ")", Source = "enemies.json enemies." + en.Type }, av, o, d);
            if (a is Gatherable g) return new LabTarget { Kind = "gather", Key = g.Def.Id, Node = g, Title = "Gather node: " + g.Def.Id, Source = "gather.json nodes." + g.Def.Id };
            if (a is Breakable br) return new LabTarget { Kind = "break", Key = br.R.Def.Key, Node = br, Title = "Breakable: " + br.R.Def.Name, Source = "breakables.json types." + br.R.Def.Key };
            if (a is BlockWorld && h.Phys)
            {
                var cell = Blocks.Cell(h.Pos - h.Normal * (Blocks.Size * .25f)); byte id = BlockWorld.At(Blocks.Centre(cell));
                if (id == 0 || id == 255) return null;
                var bd = Blocks.Def(id);
                return new LabTarget { Kind = "block", Key = bd.Key, Cell = cell, Hit = h.Pos, Title = "Block: " + bd.Name, Source = "blocks.json blocks." + bd.Key };
            }
        }
        if (av != null && IsInstanceValid(av)) return Body(new LabTarget { Kind = "avatar", Key = av.KayModel, Node = av, Title = "Character: " + (av.KayModel != "" ? av.KayModel : "body"), Source = "avatar.json kaykit" }, av, o, d);
        // a kit model by its mesh (props, houses, trees, rocks, flowers, KayKit pieces)
        Mesh? mesh = h.Mmi?.Multimesh?.Mesh ?? (n as MeshInstance3D)?.Mesh;
        if (mesh != null && Kit.NameOf(Flora.WindySource(mesh)) is { Length: > 0 } name)
            return new LabTarget { Kind = "prop", Key = name, Node = h.Mmi == null ? n as Node3D : null, Mmi = h.Mmi, Inst = h.Inst, Hit = h.Pos, Title = "Model: " + name, Source = "env.json modelScale." + name };
        if (h.Phys && n is CollisionObject3D co && co.GetChildren().Any(c => c is CollisionShape3D { Shape: HeightMapShape3D }))
            return new LabTarget { Kind = "terrain", Key = "terrain", Node = co as Node3D, Hit = h.Pos, Title = "Ground", Source = "look.json terrain" };
        if (n is Node3D n3) return new LabTarget { Kind = "node", Key = n3.Name, Node = h.Mmi == null ? n3 : null, Mmi = h.Mmi, Inst = h.Inst, Title = n3.Name + " (" + n3.GetClass() + ")", Source = "no data entry: live only" };
        return null;
    }

    /// <summary>A gallery piece (AssetGallery tags them "kind:key").</summary>
    LabTarget? Tagged(Node3D n, string tag, Avatar? av, Vector3 o, Vector3 d)
    {
        int c = tag.IndexOf(':'); string kind = c > 0 ? tag[..c] : tag, key = c > 0 ? tag[(c + 1)..] : "";
        return kind switch
        {
            "block" => new LabTarget { Kind = "block", Key = key, Node = n, Cell = new Vector3I(int.MinValue, 0, 0), Title = "Block: " + key, Source = "blocks.json blocks." + key },
            "break" => new LabTarget { Kind = "break", Key = key, Node = n, Title = "Breakable: " + key, Source = "breakables.json types." + key },
            "creature" => new LabTarget { Kind = "creature", Key = key, Node = n, Title = "Animal body: " + key, Source = "creatures.json creatures." + key },
            "shield" => new LabTarget { Kind = "shield", Key = key, Node = n, Title = "Shield: " + key.Replace("res://assets/models/env/", ""), Source = "avatar.json shieldSize / kaykit.holdNudge.shield" },
            "avatar" => Body(new LabTarget { Kind = "avatar", Key = key, Node = n, Title = "Character: " + key, Source = "avatar.json kaykit" }, av ?? n as Avatar ?? n.FindChild("Avatar", true, false) as Avatar, o, d),
            _ => null,
        };
    }

    /// <summary>Adds the body part under the ray (the nearest bone of a character model) to a target.</summary>
    static LabTarget Body(LabTarget t, Avatar? av, Vector3 o, Vector3 d)
    {
        if (av == null || !IsInstanceValid(av) || av.Skel is not { } sk || !IsInstanceValid(sk)) return t;
        t.Av = av; float best = float.MaxValue;
        for (int i = 0; i < sk.GetBoneCount(); i++)
        {
            string bn = sk.GetBoneName(i); if (PartOf(bn) == "") continue;
            var p = sk.GlobalTransform * sk.GetBoneGlobalPose(i).Origin;
            var v = p - o; float along = v.Dot(d); if (along < 0) continue;
            float dist = (v - d * along).Length();
            if (dist < best) { best = dist; t.Bone = bn; }
        }
        if (best > .6f) { t.Bone = ""; return t; }
        t.BodyPart = PartOf(t.Bone);
        return t;
    }
    /// <summary>A bone's body part: head, torso, arms, hands, legs, feet ("" = not one to pick: roots, twist and IK helpers).</summary>
    public static string PartOf(string bone)
    {
        string b = bone.ToLowerInvariant();
        if (b.Contains("root") || b.Contains("ik") || b.Contains("twist") || b.Contains("prop") || b.Contains("weapon")) return "";
        if (b.Contains("head") || b.Contains("neck")) return "head";
        if (b.Contains("hand") || b.Contains("thumb") || b.Contains("index") || b.Contains("middle") || b.Contains("ring") || b.Contains("pinky") || b.Contains("finger")) return "hands";
        if (b.Contains("arm") || b.Contains("clavicle") || b.Contains("shoulder")) return "arms";
        if (b.Contains("foot") || b.Contains("ball") || b.Contains("toe")) return "feet";
        if (b.Contains("thigh") || b.Contains("calf") || b.Contains("leg") || b.Contains("knee") || b.Contains("shin")) return "legs";
        if (b.Contains("spine") || b.Contains("pelvis") || b.Contains("hip") || b.Contains("chest")) return "torso";
        return "";
    }
}
