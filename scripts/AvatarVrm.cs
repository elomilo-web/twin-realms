using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Anime heroes from VRoid / VRM files (tools/vrm/vrm_hero.py -> assets/models/char/VR_*.glb): the VRM meshes re-bound onto the
/// game's own skeleton, so every clip and the held weapons work as on the KayKit bodies (AvatarKay.cs builds them the same way).
/// data/avatar.json kaykit: "hero" = the model key every hero is drawn as ("" = by class, as before); "plain" = model keys drawn
/// with their own proportions (no chibi head / torso / leg changes); "vrmSpring" = how the hair, chest and skirt bones swing.
/// </summary>
public partial class Avatar
{
    static readonly Dictionary<Material, Material> _vrmMat = new();

    /// <summary>kaykit.hero: the model key all heroes use; "" = none set or its file is not listed.</summary>
    static string KayHero => KayCfg is { } k && S(k, "hero") is { Length: > 0 } h && KayPath(h) != "" ? h : "";
    /// <summary>True for models listed in kaykit.plain: they keep their own proportions.</summary>
    static bool KayPlain(string model) => model != "" && KList("plain", model);

    /// <summary>A VRM body after it is built: cut-out materials (the export marks them all see-through) and the swinging bones.</summary>
    void VrmSetup()
    {
        foreach (var c in _sk.GetChildren())
        {
            if (c is not MeshInstance3D mi || mi.Mesh == null) continue;
            for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
                if (mi.Mesh.SurfaceGetMaterial(s) is BaseMaterial3D src) mi.SetSurfaceOverrideMaterial(s, VrmMaterial(src));
        }
        VrmSprings();
        _vrmOutfit.Clear(); _vrmOutfitFile = ""; _vrmBase.Clear();
    }

    readonly List<MeshInstance3D> _vrmOutfit = new(), _vrmBase = new();
    string _vrmOutfitFile = "";

    /// <summary>
    /// Outfits of a VRM hero (kaykit.vrmOutfits, built by tools/vrm/outfit_*.py): the first entry for this model whose slot holds an
    /// item with one of its match words in the name ('' = any item) puts its meshes on the skeleton and hides the hero's own
    /// clothing parts listed in hide (VR_Wear_<part>). No matching item = her own clothes again.
    /// </summary>
    void DressVrm(System.Func<string, Item?> eq)
    {
        // the base layer (kaykit.vrmBase { model: file }): the wrap and shorts she always wears, under any outfit
        if (_vrmBase.Count == 0 && KayCfg is { } kb && kb.TryGetProperty("vrmBase", out var vb) && vb.ValueKind == JsonValueKind.Object
            && S(vb, KayModel) is { Length: > 0 } bf && ResourceLoader.Exists(bf))
            foreach (var t in PartsOf(bf)) _vrmBase.Add(AddPartTpl(t));
        string file = ""; var hide = new List<string>();
        if (KayCfg is { } k && k.TryGetProperty("vrmOutfits", out var os) && os.ValueKind == JsonValueKind.Array)
            foreach (var o in os.EnumerateArray())
            {
                if (S(o, "model") is { Length: > 0 } m && m != KayModel) continue;
                var it = eq(S(o, "slot", "armor"));
                if (it == null) continue;
                bool hit = false;
                foreach (var w in L(o, "match")) if (w == "" || it.Name.Contains(w, System.StringComparison.OrdinalIgnoreCase)) { hit = true; break; }
                if (!hit || !ResourceLoader.Exists(S(o, "file"))) continue;
                file = S(o, "file"); hide.AddRange(L(o, "hide")); break;
            }
        if (file != _vrmOutfitFile || !_vrmOutfit.TrueForAll(mi => IsInstanceValid(mi) && mi.GetParent() == _sk))
        {
            foreach (var mi in _vrmOutfit) if (IsInstanceValid(mi)) mi.QueueFree();
            _vrmOutfit.Clear(); _vrmOutfitFile = file;
            if (file != "") foreach (var t in PartsOf(file)) _vrmOutfit.Add(AddPartTpl(t));
        }
        foreach (var c in _sk.GetChildren())
        {
            if (c is not MeshInstance3D mi) continue;
            string nm = mi.Name.ToString();
            if (nm.StartsWith("VR_Wear")) mi.Visible = !hide.Contains(nm[(nm.LastIndexOf('_') + 1)..]);
        }
    }

    /// <summary>One shared copy per source material: alpha cut-out (sorts and shadows like a solid), eye highlights stay blended on top.</summary>
    static Material VrmMaterial(BaseMaterial3D src)
    {
        if (_vrmMat.TryGetValue(src, out var done) && IsInstanceValid(done)) return done;
        var m = (BaseMaterial3D)src.Duplicate();
        string n = src.ResourceName;
        if (n.Contains("EyeHighlight")) { m.Transparency = BaseMaterial3D.TransparencyEnum.Alpha; m.RenderPriority = 1; }
        else if (m.Transparency != BaseMaterial3D.TransparencyEnum.Disabled)
        {
            m.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor; m.AlphaScissorThreshold = .5f;
        }
        m.Roughness = 1f; m.MetallicSpecular = 0f;
        return _vrmMat[src] = m;
    }

    /// <summary>
    /// Hair, chest and skirt: every chain of J_Sec_* bones gets a spring (Godot's SpringBoneSimulator3D), with round colliders on the
    /// head and body so long hair stays outside them. Numbers: kaykit.vrmSpring { hair | bust | skirt: [stiffness, drag, gravity] }.
    /// </summary>
    void VrmSprings()
    {
        var roots = new List<int>();
        for (int b = 0; b < _sk.GetBoneCount(); b++)
        {
            if (!_sk.GetBoneName(b).StartsWith("J_Sec")) continue;
            int p = _sk.GetBoneParent(b);
            if (p < 0 || !_sk.GetBoneName(p).StartsWith("J_Sec")) roots.Add(b);
        }
        if (roots.Count == 0) return;
        var sim = new SpringBoneSimulator3D { Name = "VrmSprings" };
        _sk.AddChild(sim);
        var chains = new List<(int root, int end, string kind)>();
        foreach (int r in roots)
        {
            int end = r;
            while (true)
            {
                int next = -1;
                foreach (int ch in _sk.GetBoneChildren(end)) if (_sk.GetBoneName(ch).StartsWith("J_Sec")) { next = ch; break; }
                if (next < 0) break;
                end = next;
            }
            if (end == r) continue;   // a lone bone has nothing to swing
            string nm = _sk.GetBoneName(r);
            chains.Add((r, end, nm.Contains("Bust") ? "bust" : nm.Contains("Skirt") ? "skirt" : "hair"));
        }
        sim.SettingCount = chains.Count;
        for (int i = 0; i < chains.Count; i++)
        {
            var (root, end, kind) = chains[i];
            var v = KV("vrmSpring", kind, kind == "bust" ? new Vector3(4f, .5f, 0f) : kind == "skirt" ? new Vector3(1.5f, .4f, .1f) : new Vector3(1f, .4f, .25f));
            sim.SetRootBone(i, root); sim.SetEndBone(i, end);
            sim.SetStiffness(i, v.X); sim.SetDrag(i, v.Y); sim.SetGravity(i, v.Z);
            sim.SetRadius(i, kind == "hair" ? .015f : .02f);
        }
        void Ball(string bone, float r, Vector3 off)
        {
            int b = _sk.FindBone(bone);
            if (b < 0) return;
            sim.AddChild(new SpringBoneCollisionSphere3D { Name = "Col_" + bone, Bone = b, Radius = r, PositionOffset = off });
        }
        Ball("Head", .095f, new Vector3(0, .08f, 0)); Ball("neck_01", .05f, Vector3.Zero);
        Ball("spine_03", .1f, new Vector3(0, .04f, 0)); Ball("spine_02", .095f, Vector3.Zero); Ball("spine_01", .1f, Vector3.Zero);
        Ball("pelvis", .115f, Vector3.Zero);
    }
}
