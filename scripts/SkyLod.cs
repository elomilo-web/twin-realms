using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// Distance detail for one sky island (Lands.cs builds it; knobs in data/perf.json "sky"). The islands' grass and tree MultiMeshes were
/// the biggest triangle source in the bench (2-4 M each, ~16 M for all islands, more than the whole terrain), drawn from kilometres away
/// and cast into the sun's shadow splits. From the camera's distance to the island (beyond its rim):
///   - grass: drawn only within grassFar (a blade is under a pixel beyond it);
///   - trees: cast shadows only within shadowFar; past it the island's trees swap to Far, one merged mesh of every tree decimated at load
///     (SceneryLod.cs, perf.json scenery.skyFar; one draw call, no wind, no shadows). Without it: past thinFar only a share (thinShare) of
///     them is drawn (they are placed at random, so the first part of the list is an even thinning, and the silhouette keeps its trees).
/// Checked a few times a second; changes only when a band is crossed.
/// </summary>
public partial class SkyLod : Node
{
    public Vector3 Centre; public float Radius;
    public readonly List<MultiMeshInstance3D> Trees = new(); public MultiMeshInstance3D? Grass;
    /// <summary>The far version of all the island's trees (null = none: the thinning is used).</summary>
    public MeshInstance3D? Far;
    float _t; int _band = -1;
    /// <summary>The far trees arrived (built after the world is shown, SceneryLod.MergeMeshesLater): re-pick the band now.</summary>
    public void SetFar(MeshInstance3D f) { Far = f; _band = -1; _t = 0; }

    public override void _Ready() { _t = GD.Randf() * .5f; }

    public override void _Process(double delta)
    {
        if ((_t -= (float)delta) > 0) return; _t = .4f;
        var cam = GetViewport()?.GetCamera3D(); if (cam == null) return;
        float d = Mathf.Max(0, cam.GlobalPosition.DistanceTo(Centre) - Radius);   // from the island's rim
        int band = d < PerfCfg.F("sky.grassFar", 90f) ? 0 : d < PerfCfg.F("sky.shadowFar", 160f) ? 1 : d < PerfCfg.F("sky.thinFar", 450f) ? 2 : 3;
        if (band == _band) return; _band = band;
        if (Grass != null && IsInstanceValid(Grass)) Grass.Visible = band == 0;
        bool far = Far != null && IsInstanceValid(Far) && band >= 2;
        if (Far != null && IsInstanceValid(Far)) Far.Visible = far;
        float share = band >= 3 ? Mathf.Clamp(PerfCfg.F("sky.thinShare", .5f), .05f, 1f) : 1f;
        foreach (var t in Trees)
        {
            if (!IsInstanceValid(t) || t.Multimesh == null) continue;
            t.Visible = !far;
            t.CastShadow = band <= 1 ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off;
            int n = t.Multimesh.InstanceCount; t.Multimesh.VisibleInstanceCount = share >= 1f ? -1 : Mathf.Max(1, Mathf.CeilToInt(n * share));
        }
    }
}
