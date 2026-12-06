using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// What E (Use) works on (data/interact.json): the target must be in range and in front of the hero, looked at. The thing under the
/// crosshair wins outright; otherwise every "interact" node in range is scored by its angle from the view direction (the camera's centre
/// ray, from the hero's head in third person) plus a little per metre, and the lowest score inside the cone wins. In third person the
/// hero must also roughly face it; with a controller the hero's facing counts as a view direction too, with a slight snap to the thing
/// already picked. The pick is lit (a pulsing rim glow and a toy outline as a material overlay, or a ground ring for things without a
/// mesh) until another is picked or the view moves off it. Used for NPCs, chests, stations, doors, gather nodes, furniture, lore stones,
/// raid gates: everything in the "interact" group (Player.ScanInteract).
/// </summary>
public static class InteractFocus
{
    // ---------------------------------------------------------------- settings
    static bool _cfg, _ray = true, _hlOn = true, _ringOn = true;
    static float _range = 3.4f, _maxAng = 40, _faceMax = 100, _close = 1f, _distW = 4, _stick = 6, _padAng = 45, _padSnap = 10; static bool _los = true;
    static Color _col = new("ffd44a"); static float _rim = 1.1f, _rimPow = 2.2f, _outline = .022f, _outlineA = .9f, _pulse = 3f, _maxSize = 9; static int _maxMeshes = 48;
    static void Cfg()
    {
        if (_cfg) return; _cfg = true;
        if (!FileAccess.FileExists("res://data/interact.json")) return;
        using var doc = JsonUtil.Load("res://data/interact.json"); var r = doc.RootElement;
        _range = JsonUtil.F(r, "range", _range); _maxAng = JsonUtil.F(r, "maxAngle", _maxAng); _faceMax = JsonUtil.F(r, "facingMax", _faceMax);
        _close = JsonUtil.F(r, "closeRange", _close); _los = !r.TryGetProperty("lineOfSight", out var lo) || lo.ValueKind != JsonValueKind.False; _distW = JsonUtil.F(r, "distWeight", _distW); _stick = JsonUtil.F(r, "stick", _stick);
        _padAng = JsonUtil.F(r, "padAngle", _padAng); _padSnap = JsonUtil.F(r, "padSnap", _padSnap); _npcFace = JsonUtil.F(r, "npcFaceAngle", _npcFace);
        _nearLook = JsonUtil.F(r, "nearLookRange", _nearLook); _nearLookAng = JsonUtil.F(r, "nearLookAngle", _nearLookAng);
        _ray = !(r.TryGetProperty("crosshairRay", out var cr) && cr.ValueKind == JsonValueKind.False);
        if (r.TryGetProperty("highlight", out var h) && h.ValueKind == JsonValueKind.Object)
        {
            _hlOn = !(h.TryGetProperty("on", out var o) && o.ValueKind == JsonValueKind.False);
            _ringOn = !(h.TryGetProperty("ring", out var rg) && rg.ValueKind == JsonValueKind.False);
            var cs = JsonUtil.S(h, "color"); if (cs != "" && Color.HtmlIsValid(cs)) _col = Color.FromHtml(cs);
            _rim = JsonUtil.F(h, "rim", _rim); _rimPow = JsonUtil.F(h, "rimPower", _rimPow); _outline = JsonUtil.F(h, "outline", _outline); _outlineA = JsonUtil.F(h, "outlineAlpha", _outlineA);
            _pulse = JsonUtil.F(h, "pulse", _pulse); _maxMeshes = (int)JsonUtil.F(h, "maxMeshes", _maxMeshes); _maxSize = JsonUtil.F(h, "maxMeshSize", _maxSize);
        }
    }

    /// <summary>The node picked last frame (null: nothing in front of the hero).</summary>
    public static Node3D? Current => _cur != null && GodotObject.IsInstanceValid(_cur) ? _cur : null;
    static Node3D? _cur;

    // ---------------------------------------------------------------- picking
    /// <summary>The interactable in front of the hero that E should use, or null. Also lights it (Highlight).</summary>
    public static IInteractable? Pick(Player p)
    {
        Cfg();
        var tree = p.GetTree(); var hero = p.GlobalPosition; var head = hero + new Vector3(0, 1.35f, 0);
        bool pad = Inputs.UsingPad; var face = p.Facing();
        // the view: the camera's centre ray (through the crosshair); first person from the camera, third person from the hero's head
        Vector3 camFrom = head, dir = face; bool fp = true;
        if (p.Rig != null && GodotObject.IsInstanceValid(p.Rig))
        {
            var cam = p.Rig.Camera; var vp = cam.GetViewport();
            if (vp != null) { var mid = BlockAim.Reticle(vp); camFrom = cam.ProjectRayOrigin(mid); dir = cam.ProjectRayNormal(mid).Normalized(); fp = p.Rig.FirstPerson; }
        }
        var eye = camFrom;   // angles from the crosshair ray's own origin (it was the hero's head in third person: a different viewpoint from the ray, so things off to one side read as "looked at")

        // 1. the thing under the crosshair wins
        Node3D? best = null; IInteractable? bestIt = null;
        if (_ray) (best, bestIt) = UnderCrosshair(p, camFrom, dir, hero);
        ByCrosshair = best != null;

        // 1b. a person the hero faces, close by, wins over a thing (a stall's table, a crate, a gather node) that the crosshair lands on:
        // talking to the merchant behind her counter must not pick the counter (autoplay round 3, 2026-12-06)
        if (best is not Npc && FacedNpc(p, head, face, new Vector3(dir.X, 0, dir.Z), hero) is { } np) { best = np; bestIt = (IInteractable)np; ByCrosshair = false; }

        // 2. otherwise the smallest angle from the view direction (distance second)
        if (best == null)
        {
            float bs = float.MaxValue; var cur = Current;
            foreach (var n in tree.GetNodesInGroup("interact"))
            {
                if (n is not Node3D n3 || n is not IInteractable it || !n3.IsVisibleInTree() || !it.CanInteract) continue;
                var at = n3.GlobalPosition; float d = at.DistanceTo(hero);
                if (d >= _range) continue;
                bool mine = n3 == cur;
                var flat = new Vector3(at.X - hero.X, 0, at.Z - hero.Z); float fd = flat.Length();
                // the flat angle between the hero's facing and the thing (0 when standing on it)
                float faceAng = fd < .05f ? 0f : Mathf.RadToDeg(face.AngleTo(flat));
                float viewAng = ViewAngle(eye, dir, at, hero, fd);
                float ang, lim;
                if (pad) { ang = Mathf.Min(viewAng, faceAng); lim = _padAng + (mine ? _padSnap : 0f); }
                else
                {
                    ang = viewAng; lim = _maxAng + (mine ? _stick * .5f : 0f);
                    // third person: not behind the hero's back, unless it is close and the camera looks right at it: a hero standing still
                    // keeps its last step's facing while the player turns the camera to the chest beside it (autoplay round 20: a chest
                    // 1.3 m away, 28 degrees off the view, body facing 150 degrees away: nothing was picked)
                    if (!fp && faceAng > _faceMax && !(fd <= _nearLook && viewAng <= _nearLookAng)) continue;
                }
                if (ang > lim) continue;
                if (_los && Blocked(p, head, n3)) continue;   // not through walls: something solid stands between the hero and it
                float score = ang + d * _distW - (mine ? _stick : 0f);
                if (score < bs) { bs = score; best = n3; bestIt = it; }
            }
        }
        Highlight(best);
        return bestIt;
    }

    /// <summary>True when the last pick came from the crosshair ray (the thing under the reticle), not from the angle scoring.</summary>
    public static bool ByCrosshair { get; private set; }

    /// <summary>The nearest talkable person within range that the hero faces or looks at (within 35 degrees, data/interact.json npcFaceAngle;
    /// wider when close: at 1.6 m a body is a wide target) and can see. Either the hero's facing or the camera's flat view direction counts:
    /// a hero standing still keeps the facing of its last step while the camera turns to the person (autoplay round 7: a guard faced at
    /// 1.6 m was never picked).</summary>
    static Node3D? FacedNpc(Player p, Vector3 head, Vector3 face, Vector3 view, Vector3 hero)
    {
        Node3D? best = null; float bd = float.MaxValue;
        foreach (var n in p.GetTree().GetNodesInGroup("interact"))
        {
            if (n is not Npc npc || !npc.IsVisibleInTree() || !npc.CanInteract) continue;
            var at = npc.GlobalPosition; float d = at.DistanceTo(hero); if (d >= _range) continue;
            var flat = new Vector3(at.X - hero.X, 0, at.Z - hero.Z); float fd = flat.Length();
            float lim = _npcFace + (fd < 2.2f ? 20f : 0f), a = 0f;
            if (fd > .05f)
            {
                a = Mathf.RadToDeg(face.AngleTo(flat));
                if (view.LengthSquared() > 1e-4f) a = Mathf.Min(a, Mathf.RadToDeg(view.AngleTo(flat)));
                if (a > lim) continue;
            }
            // line of sight: within 1.6 m no wall fits between two bodies (a block is 1 m, plus both bodies' radii), and a door frame,
            // a counter edge or a sign there blocked the rays to a guard the hero faced at 1.5 m (autoplay round 14); up to 2.2 m a hit
            // in the far half of the way still counts as her
            if (_los && fd > 1.6f && Blocked(p, head, npc, Mathf.Max(.7f, fd * .5f))) continue;
            // in a crowd the one looked at most directly wins, distance second (autoplay round 24: eight villagers within 3.6 m at the
            // market; the nearest faced one, 2.4 m off at 34 degrees, beat the merchant 2.8 m away 12 degrees off the view)
            float score = a + d * _distW;
            if (score < bd) { bd = score; best = npc; }
        }
        return best;
    }

    /// <summary>For the autoplay report when Interact misses a thing: the hero's and camera's yaw, the flat angles to it, what the
    /// crosshair ray hit, and every candidate in range with its angles, line of sight and whether it would pass.</summary>
    public static string Explain(Player p, Node3D target)
    {
        Cfg();
        var hero = p.GlobalPosition; var head = hero + new Vector3(0, 1.35f, 0); var face = p.Facing();
        Vector3 camFrom = head, dir = face; bool fp = true;
        if (p.Rig != null && GodotObject.IsInstanceValid(p.Rig))
        {
            var cam = p.Rig.Camera; var vp = cam.GetViewport();
            if (vp != null) { var mid = BlockAim.Reticle(vp); camFrom = cam.ProjectRayOrigin(mid); dir = cam.ProjectRayNormal(mid).Normalized(); fp = p.Rig.FirstPerson; }
        }
        static float Yaw(Vector3 v) => Mathf.RadToDeg(Mathf.Atan2(v.X, v.Z));
        var sb = new System.Text.StringBuilder();
        var tf = new Vector3(target.GlobalPosition.X - hero.X, 0, target.GlobalPosition.Z - hero.Z);
        sb.Append($"hero yaw {Yaw(face):0}, camera yaw {Yaw(dir):0} (pitch {Mathf.RadToDeg(Mathf.Asin(Mathf.Clamp(dir.Y, -1, 1))):0}), to it {Yaw(tf):0} at {tf.Length():0.0} m flat; ");
        // the crosshair ray
        var q = PhysicsRayQueryParameters3D.Create(camFrom, camFrom + dir * (camFrom.DistanceTo(hero) + _range + 1f));
        q.Exclude = new Godot.Collections.Array<Rid> { p.GetRid() }; q.CollideWithAreas = true;
        var hit = p.GetWorld3D().DirectSpaceState.IntersectRay(q);
        if (hit.Count == 0) sb.Append("crosshair: nothing; ");
        else { var hn = hit["collider"].As<GodotObject>() as Node; var hp = (Vector3)hit["position"]; sb.Append($"crosshair: {hn?.GetType().Name} '{hn?.Name}' under '{hn?.GetParent()?.Name}' {hp.DistanceTo(hero):0.0} m from the hero; "); }
        sb.Append("candidates:");
        int n = 0;
        foreach (var node in p.GetTree().GetNodesInGroup("interact"))
        {
            if (node is not Node3D n3 || node is not IInteractable it) continue;
            var at = n3.GlobalPosition; float d = at.DistanceTo(hero); if (d >= _range + 1f) continue;
            var flat = new Vector3(at.X - hero.X, 0, at.Z - hero.Z); float fd = flat.Length();
            float faceAng = fd < .05f ? 0f : Mathf.RadToDeg(face.AngleTo(flat));
            var vflat = new Vector3(dir.X, 0, dir.Z); float viewFlat = fd < .05f || vflat.LengthSquared() < 1e-4f ? 0f : Mathf.RadToDeg(vflat.AngleTo(flat));
            float viewAng = ViewAngle(camFrom, dir, at, hero, fd);
            bool blocked = _los && Blocked(p, head, n3, n3 is Npc ? .7f : .35f);
            sb.Append($" [{Readable(n3, it)}{(n3 == target ? "*" : "")} {d:0.0} m, face {faceAng:0}, view {viewAng:0} (flat {viewFlat:0}), {(blocked ? "blocked" : "seen")}{(n3.IsVisibleInTree() ? "" : ", hidden")}{(it.CanInteract ? "" : ", cannot")}{(d >= _range ? ", out of range" : "")}]");
            if (++n >= 8) break;
        }
        sb.Append($"; picked: {(Current is { } cn ? (cn is IInteractable ci ? Readable(cn, ci) : cn.Name.ToString()) : "nothing")}{(ByCrosshair ? " (crosshair)" : "")}; first person {fp}");
        return sb.ToString();
    }
    static float _npcFace = 35f, _nearLook = 2.2f, _nearLookAng = 35f;

    /// <summary>A readable name for the report: the node's own name, or (a generated '@Node3D@123') its type and prompt.</summary>
    static string Readable(Node3D n, IInteractable it)
    {
        string nm = n.Name; if (!nm.StartsWith("@")) return nm;
        string pr = it.Prompt ?? ""; if (pr.Length > 36) pr = pr[..36];
        return pr != "" ? $"{n.GetType().Name} '{pr}'" : n.GetType().Name;
    }

    /// <summary>Degrees between the view direction and the nearest of a few points up the thing (feet to head height). Close by only the
    /// flat left/right angle counts, so a chest at your feet is still "looked at".</summary>
    static float ViewAngle(Vector3 eye, Vector3 dir, Vector3 at, Vector3 hero, float flatDist)
    {
        if (flatDist < _close)
        {
            var fdir = new Vector3(dir.X, 0, dir.Z); var to = new Vector3(at.X - hero.X, 0, at.Z - hero.Z);
            if (fdir.LengthSquared() < 1e-4f || to.LengthSquared() < 1e-4f) return 0f;
            return Mathf.RadToDeg(fdir.AngleTo(to)) * Mathf.Clamp(flatDist / Mathf.Max(_close, .01f), .35f, 1f);
        }
        float best = 180f;
        foreach (float h in new[] { .25f, .8f, 1.4f })
        {
            var to = at + new Vector3(0, h, 0) - eye; if (to.LengthSquared() < 1e-4f) return 0f;
            best = Mathf.Min(best, Mathf.RadToDeg(dir.AngleTo(to)));
        }
        return best;
    }

    /// <summary>True when a wall, block or other solid thing stands between the hero's head and the thing (two rays, low and high:
    /// either clear counts as seen, so a chest behind a low ledge still works). data/interact.json lineOfSight false turns it off.</summary>
    /// <param name="near">how far short of the thing's middle a hit still counts as the thing (a person's body is wider than a chest's lid)</param>
    static bool Blocked(Player p, Vector3 head, Node3D target, float near = .35f)
    {
        var space = p.GetWorld3D().DirectSpaceState; var ex = new Godot.Collections.Array<Rid> { p.GetRid() };
        foreach (float h in new[] { .5f, 1.1f })
        {
            var to = target.GlobalPosition + new Vector3(0, h, 0);
            var q = PhysicsRayQueryParameters3D.Create(head, to); q.Exclude = ex;
            var hit = space.IntersectRay(q);
            if (hit.Count == 0) return false;
            if (head.DistanceTo((Vector3)hit["position"]) >= head.DistanceTo(to) - near) return false;   // stopped at (or just short of) the thing itself
            for (Node? n = hit["collider"].As<GodotObject>() as Node; n != null; n = n.GetParent()) if (n == target) return false;   // the ray hit the thing
        }
        return true;
    }

    /// <summary>A ray along the crosshair: the first collider hit, walked up to its "interact" owner, if it is one in range.</summary>
    static (Node3D?, IInteractable?) UnderCrosshair(Player p, Vector3 from, Vector3 dir, Vector3 hero)
    {
        float len = from.DistanceTo(hero) + _range + 1f;
        var q = PhysicsRayQueryParameters3D.Create(from, from + dir * len);
        q.Exclude = new Godot.Collections.Array<Rid> { p.GetRid() }; q.CollideWithAreas = true;
        var hit = p.GetWorld3D().DirectSpaceState.IntersectRay(q);
        if (hit.Count == 0) return (null, null);
        Node? n = hit["collider"].As<GodotObject>() as Node;
        for (int k = 0; k < 6 && n != null; k++, n = n.GetParent())
            if (n is Node3D n3 && n is IInteractable it && n.IsInGroup("interact"))
            {
                if (!n3.IsVisibleInTree() || !it.CanInteract || n3.GlobalPosition.DistanceTo(hero) >= _range) return (null, null);
                return (n3, it);
            }
        return (null, null);
    }

    // ---------------------------------------------------------------- highlight
    static ShaderMaterial? _mat; static MeshInstance3D? _ring; static StandardMaterial3D? _ringMat;
    static readonly List<(GeometryInstance3D g, Material? prev)> _lit = new();

    /// <summary>Nothing picked (a menu opened, the hero died): the light goes off.</summary>
    public static void Clear() => Highlight(null);

    static void Highlight(Node3D? n)
    {
        if (n == _cur && (n == null || GodotObject.IsInstanceValid(n))) { Tick(); return; }
        // off the old one: give back what each mesh had (the character rim, a boss tint) unless something changed it meanwhile
        foreach (var (g, prev) in _lit) if (GodotObject.IsInstanceValid(g) && g.MaterialOverlay == _mat) g.MaterialOverlay = prev;
        _lit.Clear(); _cur = n;
        if (_ring != null && GodotObject.IsInstanceValid(_ring)) _ring.Visible = false;
        if (n == null || !_hlOn) return;
        var m = Mat();
        void Walk(Node x)
        {
            foreach (var c in x.GetChildren())
            {
                if (_lit.Count >= _maxMeshes) return;
                if (c is MeshInstance3D mi && mi.Mesh != null && mi.IsVisibleInTree() && !AlphaCut(mi) && mi.Mesh.GetAabb().Size.Length() * mi.GlobalBasis.Scale.X < _maxSize)
                { _lit.Add((mi, mi.MaterialOverlay)); mi.MaterialOverlay = m; }
                if (c is Node3D && c is not Enemy) Walk(c);
            }
        }
        Walk(n);
        if (_lit.Count == 0 && _ringOn) ShowRing(n);
        Tick();
    }

    /// <summary>A mesh with alpha-tested or blended surfaces (leaf cards, hair, glass): the overlay would light the whole card.</summary>
    static bool AlphaCut(MeshInstance3D mi)
    {
        for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
            if (mi.GetActiveMaterial(s) is BaseMaterial3D b && b.Transparency != BaseMaterial3D.TransparencyEnum.Disabled) return true;
        return false;
    }

    static ShaderMaterial Mat()
    {
        if (_mat != null) return _mat;
        var rim = new Shader { Code = "shader_type spatial;\nrender_mode unshaded, blend_add, depth_draw_never, cull_back, shadows_disabled;\nuniform vec4 col : source_color = vec4(1.0, 0.83, 0.29, 1.0);\nuniform float strength = 1.1; uniform float power = 2.2; uniform float pulse = 3.0;\nvoid fragment() {\n float f = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), power);\n float p = 0.78 + 0.22 * sin(TIME * pulse);\n ALBEDO = col.rgb;\n ALPHA = clamp((f * strength + 0.07) * p, 0.0, 1.0);\n}\n" };
        var line = new Shader { Code = "shader_type spatial;\nrender_mode unshaded, cull_front, depth_draw_never, shadows_disabled;\nuniform vec4 col : source_color = vec4(1.0, 0.83, 0.29, 1.0);\nuniform float width = 0.022; uniform float alpha = 0.9; uniform float pulse = 3.0;\nvoid vertex() {\n float s = max(length(MODEL_MATRIX[0].xyz), 0.001);\n VERTEX += NORMAL * width / s;\n}\nvoid fragment() {\n ALBEDO = col.rgb;\n ALPHA = alpha * (0.85 + 0.15 * sin(TIME * pulse));\n}\n" };
        var outline = new ShaderMaterial { Shader = line };
        outline.SetShaderParameter("col", _col); outline.SetShaderParameter("width", _outline); outline.SetShaderParameter("alpha", _outlineA); outline.SetShaderParameter("pulse", _pulse);
        _mat = new ShaderMaterial { Shader = rim, NextPass = _outline > 0 ? outline : null };
        _mat.SetShaderParameter("col", _col); _mat.SetShaderParameter("strength", _rim); _mat.SetShaderParameter("power", _rimPow); _mat.SetShaderParameter("pulse", _pulse);
        return _mat;
    }

    static void ShowRing(Node3D n)
    {
        if (_ring == null || !GodotObject.IsInstanceValid(_ring))
        {
            _ringMat = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add, AlbedoColor = _col with { A = .8f }, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
            _ring = new MeshInstance3D { Mesh = new TorusMesh { InnerRadius = .42f, OuterRadius = .5f, Rings = 32, RingSegments = 6 }, MaterialOverride = _ringMat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Scale = new Vector3(1, .25f, 1) };
            Node? host = Game.Root != null && GodotObject.IsInstanceValid(Game.Root) ? Game.Root : n.GetTree().CurrentScene; host?.AddChild(_ring);
        }
        if (_ring == null || !_ring.IsInsideTree()) return;
        _ring.GlobalPosition = n.GlobalPosition + new Vector3(0, .05f, 0); _ring.Visible = true;
    }

    /// <summary>Per frame: the ground ring follows and pulses.</summary>
    static void Tick()
    {
        if (_ring == null || !GodotObject.IsInstanceValid(_ring) || !_ring.Visible || _cur == null || !GodotObject.IsInstanceValid(_cur)) return;
        float t = Time.GetTicksMsec() / 1000f;
        _ring.GlobalPosition = _cur.GlobalPosition + new Vector3(0, .05f, 0); _ring.RotateY(.01f);
        if (_ringMat != null) _ringMat.AlbedoColor = _col with { A = .55f + .3f * Mathf.Sin(t * _pulse) };
    }
}
