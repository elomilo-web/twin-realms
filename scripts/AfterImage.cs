using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// After-images of a dodge (the owner, 2026-12-05: "side step needs after images"; data/tuning.json game.afterImage). Over a side step
/// (and on a perfect dodge) a few fading ghost copies of the hero are left along the path: each one is the avatar's meshes frozen in the
/// pose of that moment (skinned meshes baked with MeshInstance3D.BakeMeshFromCurrentSkeletonPose, the rest as they are), drawn with one
/// shared unshaded additive fresnel material in a cool tint whose fade is an instance uniform, so every ghost shares it. Cheap by design:
/// ghost meshes and their baked ArrayMeshes are pooled and reused (at most afterImage.pool live at once), and one node runs them all.
/// Works for any Avatar: our hero (Player.StartHop / PerfectDodge) and a friend's (RemoteHero.DodgeShow, pose packet move codes 2 / 3).
/// </summary>
public partial class AfterImage : Node
{
    sealed class Ghost { public MeshInstance3D Mi = null!; public ArrayMesh? Baked; public float T, Life; }
    sealed class Run { public Avatar Av = null!; public int Left; public float Gap, Next; }
    static AfterImage? _i; static ShaderMaterial? _mat;
    static readonly Stack<Ghost> _free = new(); static readonly List<Ghost> _live = new(); static readonly List<Run> _trails = new();
    static readonly List<MeshInstance3D> _scratch = new();

    static AfterImage? I()
    {
        if (_i != null && IsInstanceValid(_i)) return _i;
        if (Game.Root == null) return null;
        _free.Clear(); _live.Clear(); _trails.Clear();   // (a new world: the old pool went with the old root)
        _i = new AfterImage { Name = "AfterImages" }; Game.Root.AddChild(_i); return _i;
    }

    /// <summary>Leaves afterImage.count ghosts of this avatar spread over dur seconds (the first at once).</summary>
    public static void Trail(Avatar? av, float dur, int count = -1)
    {
        if (av == null || !IsInstanceValid(av) || Tune.F("afterImage.on", 1) < .5f || I() == null) return;
        int n = count > 0 ? count : Mathf.Clamp((int)Tune.F("afterImage.count", 4), 1, 8);
        var t = new Run { Av = av, Left = n, Gap = Mathf.Max(.02f, dur) / n, Next = 0 };
        _trails.Add(t);
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        for (int i = _trails.Count - 1; i >= 0; i--)
        {
            var t = _trails[i]; t.Next -= dt;
            if (!IsInstanceValid(t.Av)) { _trails.RemoveAt(i); continue; }
            if (t.Next > 0) continue;
            Snap(t.Av); t.Left--; t.Next += t.Gap;
            if (t.Left <= 0) _trails.RemoveAt(i);
        }
        float a0 = Tune.F("afterImage.alpha", 1f);
        for (int i = _live.Count - 1; i >= 0; i--)
        {
            var g = _live[i]; g.T += dt;
            if (g.T >= g.Life || !IsInstanceValid(g.Mi)) { Release(g); _live.RemoveAt(i); continue; }
            float u = g.T / g.Life;
            g.Mi.SetInstanceShaderParameter("fade", a0 * (1f - u) * (1f - u));   // eased out: bright at first, gone softly
        }
    }

    /// <summary>One ghost: every visible mesh of the avatar in its pose now, where it is now.</summary>
    void Snap(Avatar av)
    {
        _scratch.Clear(); Gather(av, _scratch);
        int cap = Mathf.Clamp((int)Tune.F("afterImage.pool", 160), 16, 2000); float life = Mathf.Max(.05f, Tune.F("afterImage.life", .3f));
        foreach (var src in _scratch)
        {
            if (_live.Count >= cap) break;
            var g = Take(); var mi = g.Mi;
            if (src.Skin != null && src.GetNodeOrNull<Skeleton3D>(src.Skeleton) is { } sk)
            {   // the skinned mesh in this frame's pose (vertices in the skeleton's space)
                g.Baked = src.BakeMeshFromCurrentSkeletonPose(g.Baked); mi.Mesh = g.Baked; mi.GlobalTransform = sk.GlobalTransform;
            }
            else { mi.Mesh = src.Mesh; mi.GlobalTransform = src.GlobalTransform; }
            mi.Layers = src.Layers; mi.Visible = true; g.T = 0; g.Life = life;
            mi.SetInstanceShaderParameter("fade", Tune.F("afterImage.alpha", 1f));
            _live.Add(g);
        }
    }

    static void Gather(Node n, List<MeshInstance3D> into)
    {
        foreach (var c in n.GetChildren())
        {
            if (c is MeshInstance3D mi && mi.Mesh != null && mi.IsVisibleInTree() && mi.CastShadow != GeometryInstance3D.ShadowCastingSetting.ShadowsOnly) into.Add(mi);
            if (c.GetChildCount() > 0) Gather(c, into);
        }
    }

    Ghost Take()
    {
        while (_free.Count > 0) { var f = _free.Pop(); if (IsInstanceValid(f.Mi)) return f; }
        var mi = new MeshInstance3D { Name = "Ghost", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, MaterialOverride = Mat(), TopLevel = true };
        mi.GIMode = GeometryInstance3D.GIModeEnum.Disabled; AddChild(mi);
        return new Ghost { Mi = mi };
    }
    static void Release(Ghost g)
    {
        if (!IsInstanceValid(g.Mi)) return;
        g.Mi.Visible = false; g.Mi.Mesh = null; _free.Push(g);   // (the baked ArrayMesh stays with the ghost and is baked into again)
    }

    /// <summary>The shared ghost material: unshaded, additive, a fresnel rim brighter than the body, tint from game.afterImage.</summary>
    static ShaderMaterial Mat()
    {
        if (_mat != null) return _mat;
        var sh = new Shader
        {
            Code = @"shader_type spatial;
render_mode unshaded, blend_add, depth_draw_never, cull_back, shadows_disabled;
uniform vec4 tint : source_color = vec4(0.45, 0.75, 1.0, 1.0);
uniform float rim_pow = 2.0;
uniform float body = 0.25;
instance uniform float fade = 1.0;
void fragment() {
    float f = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), rim_pow);
    ALBEDO = tint.rgb;
    ALPHA = clamp((body + (1.0 - body) * f) * tint.a * fade, 0.0, 1.0);
}"
        };
        _mat = new ShaderMaterial { Shader = sh };
        _mat.SetShaderParameter("tint", new Color(Tune.F("afterImage.r", .45f), Tune.F("afterImage.g", .75f), Tune.F("afterImage.b", 1f), Tune.F("afterImage.a", .7f)));
        _mat.SetShaderParameter("rim_pow", Tune.F("afterImage.rimPow", 2f));
        _mat.SetShaderParameter("body", Tune.F("afterImage.body", .25f));
        return _mat;
    }
}
