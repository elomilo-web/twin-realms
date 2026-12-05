using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Mining mode in first person (2026-12-05): the held tool as a small view model tucked into the lower right of the screen, like the
/// classic block games, instead of the full-size tool in the hand bone hanging over the view. A copy of what the hand holds (the tool
/// holder, or the worn weapon when that is the tool) rides the camera on CameraRig.FpLayer (only the first-person camera draws it, no
/// shadow), scaled so its longest side is fpTool.len metres, at fpTool.pos / rot (camera space: +X right, +Y up, -Z ahead). It swings
/// gently down and in with each blow (the dig timer in PlayerBlocks), lags a little behind turning (sway) and bobs while walking. While it
/// shows, the real held tool and the arm copies (FpGear) move to CameraRig.HeadLayer, which the first-person camera does not draw, so the
/// shadow and every other view are unchanged. Everything goes back as soon as mining mode, first person or the block world ends.
/// Tunables: data/blocks.json "fpTool".
/// </summary>
public static class FpTool
{
    static Node3D? _root, _model, _arm; static ulong _src, _cam, _av; static float _reT, _t;
    static Vector2 _sway; static float _lastYaw, _lastPitch; static bool _hidden, _look;
    static readonly StringName Meta = "fpToolLayers";

    // tunables (data/blocks.json fpTool), read when a model is made
    static bool _on = true, _armOn = true; static Vector3 _pos = new(.135f, -.118f, -.235f), _rot = new(62, 24, -8);
    static float _len = .15f, _swDeg = 58, _swDip = .025f, _swIn = .03f, _swayK = .06f, _bob = .006f;
    static Color _armCol = new(.94f, .78f, .63f), _sleeve = new(.35f, .42f, .54f);
    static void Read()
    {
        if (Blocks.Node("fpTool") is not { } n || n.ValueKind != JsonValueKind.Object) return;
        _on = !(n.TryGetProperty("on", out var o) && o.ValueKind == JsonValueKind.False);
        _armOn = !(n.TryGetProperty("arm", out var a) && a.ValueKind == JsonValueKind.False);
        Vector3 V(string k, Vector3 d) => n.TryGetProperty(k, out var e) && e.ValueKind == JsonValueKind.Array && e.GetArrayLength() >= 3 ? new Vector3(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle()) : d;
        _pos = V("pos", _pos); _rot = V("rot", _rot);
        _len = Mathf.Max(.02f, JsonUtil.F(n, "len", _len)); _swDeg = JsonUtil.F(n, "swingDeg", _swDeg); _swDip = JsonUtil.F(n, "swingDip", _swDip); _swIn = JsonUtil.F(n, "swingIn", _swIn);
        _swayK = JsonUtil.F(n, "sway", _swayK); _bob = JsonUtil.F(n, "bob", _bob);
        _armCol = Color.FromString(JsonUtil.S(n, "armColor", "#f0c8a0"), _armCol); _sleeve = Color.FromString(JsonUtil.S(n, "sleeveColor", "#5a6a8a"), _sleeve);
    }

    /// <summary>Every physics frame from PlayerBlocks.BlockInput. want = mining mode is on in the block world; swing = 0..1 through a blow (0 = none).</summary>
    public static void Tick(Player p, Avatar? av, bool want, float swing, float dt)
    {
        var cam = p.Rig?.Camera;
        bool active = want && av != null && cam != null && GodotObject.IsInstanceValid(av) && (p.Rig?.FirstPerson ?? false) && !p.Mounted && !p.Dead;
        if (active && _src == 0) Read();
        Node? src = null;
        if (active)
        {
            foreach (var s in new[] { "tool", "weapon" }) { foreach (var n in av!.SlotNodes(s)) if (GodotObject.IsInstanceValid(n) && n is Node3D n3 && n3.Visible) { src = n; break; } if (src != null) break; }
            active = _on && src != null;
        }
        if (!active) { Off(av); return; }
        // a new tool in the hand, a new camera or a new hero: copy the model again
        ulong sid = src!.GetInstanceId();
        if (_root == null || !GodotObject.IsInstanceValid(_root) || sid != _src || cam!.GetInstanceId() != _cam || av!.GetInstanceId() != _av)
        {
            Off(av); Build(cam!, (Node3D)src); _src = sid; _cam = cam!.GetInstanceId(); _av = av!.GetInstanceId();
            _lastYaw = cam.GlobalRotation.Y; _lastPitch = cam.GlobalRotation.X; _sway = Vector2.Zero;
        }
        // the real tool and the arm copies off the first-person camera (again now and then: a re-dress makes new meshes)
        _reT -= dt; if (!_hidden || _reT <= 0) { _reT = .25f; _hidden = true; Hide(av!, (Node3D)src); }
        Pose(p, cam!, swing, dt);
    }

    static void Build(Camera3D cam, Node3D src)
    {
        _root = new Node3D { Name = "FpTool" }; cam.AddChild(_root);
        var pivot = new Node3D { Name = "Pivot" }; _root.AddChild(pivot);
        _model = new Node3D { Name = "Model" }; pivot.AddChild(_model);
        if (src.Duplicate() is Node3D copy)
        {
            copy.Transform = Transform3D.Identity; copy.Visible = true; copy.RemoveMeta("bone");
            _model.AddChild(copy);
            // size: the longest side to fpTool.len, the grip (the holder's origin) stays at the pivot
            var box = new Aabb(); bool any = false;
            void Walk(Node n, Transform3D t)
            {
                if (n is VisualInstance3D v)
                {
                    Unhide(v); v.Layers = CameraRig.FpLayer;
                    if (v is GeometryInstance3D g) g.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                    if (v is MeshInstance3D mi && mi.Mesh != null) { var ab = t * mi.GetAabb(); box = any ? box.Merge(ab) : ab; any = true; }
                }
                foreach (var c in n.GetChildren()) Walk(c, c is Node3D n3 ? t * n3.Transform : t);
            }
            Walk(copy, Transform3D.Identity);
            float longest = any ? Mathf.Max(box.Size.X, Mathf.Max(box.Size.Y, box.Size.Z)) : 1f;
            // 2026-12-05: a held block or furniture (HeldLook.cs) shows at its own small size and turn, centred on the pivot
            _look = copy.FindChildren("HeldLook", "", true, false).Count > 0 || copy.HasMeta("heldLook");
            float len = _look ? HeldLook.FpLen : _len;
            copy.Scale = Vector3.One * (len / Mathf.Max(.001f, longest));
            if (_look && any) copy.Position = -box.GetCenter() * copy.Scale.X;
        }
        if (_armOn)
        {
            // a small hand at the grip and a sleeve running out of the bottom right corner of the view
            _arm = new Node3D { Name = "Arm" }; pivot.AddChild(_arm);
            MeshInstance3D Box(Vector3 size, Vector3 at, Color col)
            {
                var m = new MeshInstance3D { Mesh = new BoxMesh { Size = size }, Position = at, Layers = CameraRig.FpLayer, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
                m.MaterialOverride = new StandardMaterial3D { AlbedoColor = col, Roughness = .85f };
                _arm.AddChild(m); return m;
            }
            Box(new Vector3(.034f, .036f, .04f), new Vector3(0, 0, .004f), _armCol);
            Box(new Vector3(.042f, .044f, .16f), new Vector3(.006f, -.004f, .1f), _sleeve);
        }
    }

    static void Pose(Player p, Camera3D cam, float swing, float dt)
    {
        _t += dt;
        // sway: lags behind the view's turn, settles back
        var r = cam.GlobalRotation; float dy = Mathf.Wrap(r.Y - _lastYaw, -Mathf.Pi, Mathf.Pi), dp = r.X - _lastPitch; _lastYaw = r.Y; _lastPitch = r.X;
        _sway = _sway.Lerp(new Vector2(Mathf.Clamp(dy * 3f, -1, 1), Mathf.Clamp(dp * 3f, -1, 1)), 1 - Mathf.Exp(-12 * dt));
        _sway = _sway.Lerp(Vector2.Zero, 1 - Mathf.Exp(-6 * dt));
        // bob while walking
        var v = p.Velocity; float speed = new Vector2(v.X, v.Z).Length(), walk = Mathf.Clamp(speed / 4f, 0, 1);
        float bx = Mathf.Sin(_t * 7f) * _bob * walk, by = -Mathf.Abs(Mathf.Cos(_t * 7f)) * _bob * walk;
        // the blow: down and in, quick out and a softer return
        float k = Mathf.Clamp(swing, 0, 1), s = k <= 0 ? 0 : k < .35f ? Mathf.Sin(k / .35f * Mathf.Pi * .5f) : Mathf.Cos((k - .35f) / .65f * Mathf.Pi * .5f);
        var pos = _pos + new Vector3(bx + _sway.X * _swayK - s * _swIn, by - _sway.Y * _swayK * .5f - s * _swDip, s * -_swIn * .5f);
        var r0 = _look ? HeldLook.FpBlockRot : _rot;
        var rot = new Vector3(Mathf.DegToRad(r0.X - s * _swDeg), Mathf.DegToRad(r0.Y + s * _swDeg * .25f), Mathf.DegToRad(r0.Z));
        _root!.Transform = new Transform3D(Basis.Identity, pos);
        if (_root.GetChildOrNull<Node3D>(0) is { } pivot) pivot.Transform = new Transform3D(Basis.FromEuler(rot), Vector3.Zero);
    }

    // ------------------------------------------------------------------ the real tool and the arms off the first-person camera
    static void Hide(Avatar av, Node3D src)
    {
        void Walk(Node n)
        {
            if (n is VisualInstance3D v) { if (!v.HasMeta(Meta)) v.SetMeta(Meta, (long)v.Layers); v.Layers = CameraRig.HeadLayer; }
            foreach (var c in n.GetChildren()) Walk(c);
        }
        Walk(src);
        if (_armOn) WalkArms(av, true);
    }
    static void WalkArms(Node n, bool hide)
    {
        if (n.HasMeta("fpArms") && n is VisualInstance3D v)
        {
            if (hide) { if (!v.HasMeta(Meta)) v.SetMeta(Meta, (long)v.Layers); v.Layers = CameraRig.HeadLayer; }
            else Unhide(v);
            return;
        }
        foreach (var c in n.GetChildren()) WalkArms(c, hide);
    }
    static void Unhide(VisualInstance3D v) { if (v.HasMeta(Meta)) { v.Layers = (uint)(long)v.GetMeta(Meta); v.RemoveMeta(Meta); } }

    static void Off(Avatar? av)
    {
        if (_root != null && GodotObject.IsInstanceValid(_root)) _root.QueueFree();
        _root = _model = _arm = null; _src = 0; _cam = 0;
        if (!_hidden) return; _hidden = false;
        if (av == null || !GodotObject.IsInstanceValid(av)) return;
        void Walk(Node n) { if (n is VisualInstance3D v) Unhide(v); foreach (var c in n.GetChildren()) Walk(c); }
        foreach (var s in new[] { "tool", "weapon" }) foreach (var n in av.SlotNodes(s)) if (GodotObject.IsInstanceValid(n)) Walk(n);
        WalkArms(av, false);
    }
}
