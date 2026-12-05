using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// First person (CameraRig.FirstPerson) view of the local hero's own body. Called every frame by the local hero's HeadLook (Avatar.cs).
/// - The whole hero (body, head, hair, clothes, cape, race parts, name plate) moves to CameraRig.HeadLayer, which the first-person camera
///   does not draw: the camera no longer sees the inside of the torso, neck or head. Lights still see that layer, so the hero's shadow stays,
///   and every other camera still sees the hero. Back in third person every piece gets its own layers back.
/// - What stays in view is the view model: the arms and what the hands hold. Items on a hand or forearm bone (weapon, shield, tool, rod,
///   spell glow) keep their layers. The arms are FpArms meshes: copies of the hero's skinned meshes that keep only the triangles weighted to
///   the upper arms, forearms and hands, on the same skeleton and skin, so every animation (swings, digs, casts, the raised first-person
///   arm, the sway) moves them. They sit on CameraRig.FpLayer, which only the first-person camera draws, and cast no shadow of their own.
/// - data/tuning.json game.fpGear.hide = 1 brings back the old behaviour of hiding the weapon and shield while the hero only stands or walks
///   (they show for fpGear.after seconds around a swing, block or cast); default 0, the weapon is always in the hand.
/// </summary>
public static class FpGear
{
    static float _showT, _reT; static bool _gearHidden, _bodyHidden; static ulong _av;
    static readonly StringName GearMeta = "fpGearLayers", BodyMeta = "fpBodyLayers", ArmsMeta = "fpArms", BoneMeta = "bone";
    static readonly List<MeshInstance3D> _arms = new();
    static string _armsSig = "";
    static readonly Dictionary<(ulong, ulong), ArrayMesh?> _cache = new();

    /// <summary>True while hiding the idle weapon is wanted (game.fpGear.hide, default off).</summary>
    public static bool On => Tune.F("fpGear.hide", 0f) > 0;
    /// <summary>A tool or rod is in the right hand instead of the weapon (build mode, fishing).</summary>
    public static bool ToolHeld(Avatar av) => av.SlotNodes("tool").Count > 0;

    /// <summary>One frame for the local hero's body. Returns true when the weapon and shield are drawn in this view.</summary>
    public static bool Tick(Avatar av, bool fp, float dt)
    {
        ulong id = av.GetInstanceId(); _reT -= dt;
        if (id != _av)
        {   // a rebuilt hero: the old body's pieces (and its arm copies) went with it
            _av = id; _gearHidden = _bodyHidden = false; _armsSig = "";
            foreach (var a in _arms) if (GodotObject.IsInstanceValid(a)) a.QueueFree();
            _arms.Clear();
        }
        // the whole body off the first-person camera, the arm copies on; re-applied now and then (a re-dress makes new meshes)
        if (fp != _bodyHidden || (fp && _reT <= 0)) { _reT = .3f; _bodyHidden = fp; ApplyBody(av, fp); }

        var me = Player.Instance;
        bool act = me != null && (me.Busy || me.Attacking || me.Blocking || me.Casting || av.Busy
                                  || (!Player.BuildMode && (Input.IsActionPressed(Inputs.Attack) || Input.IsActionPressed(Inputs.Heavy) || Input.IsActionPressed(Inputs.Guard))));
        if (act) _showT = Mathf.Max(.01f, Tune.F("fpGear.after", .45f)); else _showT = Mathf.Max(0, _showT - dt);
        bool hide = fp && On && _showT <= 0 && !ToolHeld(av);
        if (hide != _gearHidden || (hide && _reT >= .29f)) { _gearHidden = hide; ApplyGear(av, hide); }
        return !hide;
    }

    // ------------------------------------------------------------------ the idle weapon (optional, game.fpGear.hide)
    static void ApplyGear(Avatar av, bool hide)
    {
        foreach (var s in new[] { "weapon", "shield" })
            foreach (var n in av.SlotNodes(s)) if (GodotObject.IsInstanceValid(n)) WalkGear(n, hide);
    }
    static void WalkGear(Node n, bool hide)
    {
        if (n is VisualInstance3D v)
        {
            if (hide) { if (!v.HasMeta(GearMeta)) v.SetMeta(GearMeta, (long)v.Layers); v.Layers = CameraRig.HeadLayer; }
            else if (v.HasMeta(GearMeta)) { v.Layers = (uint)(long)v.GetMeta(GearMeta); v.RemoveMeta(GearMeta); }
        }
        foreach (var c in n.GetChildren()) WalkGear(c, hide);
    }

    // ------------------------------------------------------------------ the body
    /// <summary>Skeleton bones of both arms: upperarm_l / upperarm_r and every bone under them (forearms, hands, fingers).</summary>
    static HashSet<int> ArmBones(Skeleton3D sk)
    {
        var set = new HashSet<int>();
        foreach (var root in new[] { "upperarm_l", "upperarm_r" })
        {
            int r = sk.FindBone(root); if (r < 0) continue;
            var stack = new Stack<int>(); stack.Push(r);
            while (stack.Count > 0) { int b = stack.Pop(); if (!set.Add(b)) continue; foreach (int c in sk.GetBoneChildren(b)) stack.Push(c); }
        }
        return set;
    }

    static void ApplyBody(Avatar av, bool hide)
    {
        var sk = av.Skel; var arm = sk != null && GodotObject.IsInstanceValid(sk) ? ArmBones(sk) : new HashSet<int>();
        bool IsArm(string bone) => sk != null && bone != "" && arm.Contains(sk.FindBone(bone));
        var sources = new List<MeshInstance3D>();
        void Walk(Node n)
        {
            if (n.HasMeta(ArmsMeta)) { if (n is MeshInstance3D am) am.Visible = hide; return; }
            // held things on a hand or forearm stay in view (weapon, shield, tool, rod, a spell in the hand)
            if (n is BoneAttachment3D ba && IsArm(ba.BoneName)) return;
            if (n.HasMeta(BoneMeta) && IsArm(n.GetMeta(BoneMeta).AsString())) return;
            if (n is VisualInstance3D v)
            {
                if (hide)
                {
                    if (!v.HasMeta(BodyMeta)) v.SetMeta(BodyMeta, (long)v.Layers);
                    v.Layers = CameraRig.HeadLayer;
                    // a skinned body or clothing mesh that was drawn in third person (not a head piece) lends its arms to the view model
                    if (sk != null && v is MeshInstance3D mi && mi.Mesh is ArrayMesh && mi.IsVisibleInTree() && (uint)(long)v.GetMeta(BodyMeta) != CameraRig.HeadLayer
                        && mi.GetNodeOrNull(mi.Skeleton) == sk) sources.Add(mi);
                }
                else if (v.HasMeta(BodyMeta)) { v.Layers = (uint)(long)v.GetMeta(BodyMeta); v.RemoveMeta(BodyMeta); }
            }
            foreach (var c in n.GetChildren()) Walk(c);
        }
        Walk(av);
        if (hide && sk != null) Arms(sk, arm, sources);
        foreach (var a in _arms) if (GodotObject.IsInstanceValid(a)) a.Visible = hide;
    }

    /// <summary>(Re)builds the arm copies when the set of body meshes changed.</summary>
    static void Arms(Skeleton3D sk, HashSet<int> armBones, List<MeshInstance3D> sources)
    {
        var sig = new System.Text.StringBuilder();
        foreach (var s in sources) sig.Append(s.GetInstanceId()).Append(':').Append(s.Mesh.GetRid().Id).Append(';');
        string sg = sig.ToString();
        if (sg == _armsSig && _arms.TrueForAll(GodotObject.IsInstanceValid)) return;
        _armsSig = sg;
        foreach (var a in _arms) if (GodotObject.IsInstanceValid(a)) a.QueueFree();
        _arms.Clear();
        if (armBones.Count == 0) return;
        int i = 0;
        foreach (var src in sources)
        {
            if (src.Mesh is not ArrayMesh m || src.GetParent() is not Node par) continue;
            var key = (m.GetInstanceId(), src.Skin?.GetInstanceId() ?? 0ul);
            if (!_cache.TryGetValue(key, out var am)) { if (_cache.Count > 48) _cache.Clear(); _cache[key] = am = Build(m, src.Skin, sk, armBones, out _); }
            if (am == null) continue;
            var mi = new MeshInstance3D
            {
                Name = $"FpArms{i++}", Mesh = am, Skin = src.Skin, Skeleton = src.Skeleton, Layers = CameraRig.FpLayer,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, MaterialOverlay = src.MaterialOverlay,
            };
            mi.SetMeta(ArmsMeta, true);
            // the surfaces keep the source's own colours (race skin, class cloth: surface override materials)
            if (am.HasMeta("src")) { var map = am.GetMeta("src").AsInt32Array(); for (int s = 0; s < map.Length && s < am.GetSurfaceCount(); s++) if (src.GetSurfaceOverrideMaterial(map[s]) is { } om) mi.SetSurfaceOverrideMaterial(s, om); }
            par.AddChild(mi);
            _arms.Add(mi);
        }
    }

    /// <summary>
    /// A copy of a skinned mesh with only the triangles whose three corners are mostly (half or more of their weight) on arm bones.
    /// The vertex arrays are kept whole (the index list picks the arm triangles), so skinning is exactly the body's. Null: no arm in it.
    /// </summary>
    static ArrayMesh? Build(ArrayMesh m, Skin? skin, Skeleton3D sk, HashSet<int> armBones, out int kept)
    {
        kept = 0;
        // mesh bone indices are skin binds (by name, else by skeleton index); without a skin they are skeleton bones
        int nb = skin != null ? skin.GetBindCount() : sk.GetBoneCount(); var armBind = new bool[nb];
        for (int b = 0; b < nb; b++)
        {
            int bone = b;
            if (skin != null) { var nm = skin.GetBindName(b).ToString(); bone = nm != "" ? sk.FindBone(nm) : skin.GetBindBone(b); }
            armBind[b] = armBones.Contains(bone);
        }
        var outM = new ArrayMesh(); var map = new List<int>();
        for (int s = 0; s < m.GetSurfaceCount(); s++)
        {
            if (m.SurfaceGetPrimitiveType(s) != Mesh.PrimitiveType.Triangles) continue;
            var arr = m.SurfaceGetArrays(s);
            if (arr.Count <= (int)Mesh.ArrayType.Index) continue;
            var bv = arr[(int)Mesh.ArrayType.Bones]; var wv = arr[(int)Mesh.ArrayType.Weights];
            if (bv.VariantType == Variant.Type.Nil || wv.VariantType == Variant.Type.Nil) continue;
            var verts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array(); int nv = verts.Length; if (nv == 0) continue;
            int[] bones = bv.AsInt32Array(); float[] w = wv.AsFloat32Array();
            int stride = bones.Length / nv; if (stride <= 0 || w.Length < nv * stride) continue;
            var isArm = new bool[nv];
            for (int v = 0; v < nv; v++)
            {
                float a = 0, tot = 0;
                for (int k = 0; k < stride; k++) { int bi = bones[v * stride + k]; float ww = w[v * stride + k]; tot += ww; if (ww > 0 && bi >= 0 && bi < nb && armBind[bi]) a += ww; }
                isArm[v] = tot > 0 && a >= .5f * tot;
            }
            var iv = arr[(int)Mesh.ArrayType.Index];
            int[] idx;
            if (iv.VariantType == Variant.Type.Nil) { idx = new int[nv - nv % 3]; for (int k = 0; k < idx.Length; k++) idx[k] = k; }
            else idx = iv.AsInt32Array();
            var keep = new List<int>();
            for (int t = 0; t + 2 < idx.Length; t += 3)
                if (isArm[idx[t]] && isArm[idx[t + 1]] && isArm[idx[t + 2]]) { keep.Add(idx[t]); keep.Add(idx[t + 1]); keep.Add(idx[t + 2]); }
            if (keep.Count == 0) continue;
            arr[(int)Mesh.ArrayType.Index] = keep.ToArray();
            // custom channels need their format flags; the arm copy does not use them
            arr[(int)Mesh.ArrayType.Custom0] = default; arr[(int)Mesh.ArrayType.Custom1] = default; arr[(int)Mesh.ArrayType.Custom2] = default; arr[(int)Mesh.ArrayType.Custom3] = default;
            var flags = m.SurfaceGetFormat(s) & Mesh.ArrayFormat.FlagUse8BoneWeights;
            outM.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arr, null, null, flags);
            outM.SurfaceSetMaterial(outM.GetSurfaceCount() - 1, m.SurfaceGetMaterial(s));
            map.Add(s); kept += keep.Count / 3;
        }
        if (outM.GetSurfaceCount() == 0) return null;
        outM.SetMeta("src", map.ToArray());
        return outM;
    }
}
